using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;

namespace SmelterDwarf
{
    internal sealed class Settings
    {
        public string Prefab;
        public float WalkSpeed;
        public float WorkRadius;
        public Rules Rules;
    }

    // The dwarf is a vanilla creature object that the server owns. A dedicated server builds no
    // objects near players, so nothing on it runs the creature's own AI.
    // Clients draw it from the position, rotation and animation values written here, so the
    // server needs no physics and clients need no mod. It is not persistent: it never reaches
    // the world save, and it vanishes when the server stops or the mod is removed.
    internal sealed class Dwarf
    {
        private enum Phase { Idle, ToChest, ToStation, Delivering, Returning }

        private const float ChestStandoff = 1.3f;
        private const float StationStandoff = 2.4f;
        private const float ThinkInterval = 1f;
        private const float HandInterval = 1f;
        private const float AckTimeout = 3f;
        private const float NetInterval = 0.1f;
        private static readonly int ForwardSpeed = 438569 + ZSyncAnimation.GetHash("forward_speed");

        private readonly Settings _settings;
        private readonly ManualLogSource _log;
        private readonly Catalog _catalog = new Catalog();
        private readonly Chests _chests = new Chests();
        private readonly List<ZDO> _nearby = new List<ZDO>();
        private readonly List<StationView> _stations = new List<StationView>();
        private readonly List<ChestView> _chestViews = new List<ChestView>();

        private ZDO _zdo;
        private Vector3 _home;
        private Vector3 _pos;
        private Quaternion _rot = Quaternion.identity;
        private Vector3 _target;
        private Phase _phase = Phase.Idle;
        private Job _job;
        private ItemRef _carriedItem;
        private int _carried;
        private float _timer;
        private float _netTimer;
        private uint _stationRevisionAtSend;
        private float _sinceSend;

        public Dwarf(Settings settings, ManualLogSource log)
        {
            _settings = settings;
            _log = log;
        }

        public void Tick(float dt, List<Vector3> players)
        {
            if (_zdo != null && !_zdo.IsValid()) Lose();

            if (_zdo == null)
            {
                _timer += dt;
                if (_timer < ThinkInterval) return;
                _timer = 0f;
                TrySpawn(players);
                return;
            }

            if (!AnyPlayerSees(players))
            {
                Dismiss();
                return;
            }

            switch (_phase)
            {
                case Phase.Idle: Think(dt); break;
                case Phase.ToChest: if (Walk(dt)) PickUp(); break;
                case Phase.ToStation: if (Walk(dt)) Begin(Phase.Delivering); break;
                case Phase.Delivering: Deliver(dt); break;
                case Phase.Returning: if (Walk(dt)) PutBack(dt); break;
            }
            Publish(dt);
        }

        // Puts carried items back without walking. Runs before each world save.
        public void Checkpoint()
        {
            if (_zdo == null || _carried == 0) return;
            Scan(_home);
            if (StoreCarried())
            {
                _carried = 0;
                _carriedItem = null;
                Begin(Phase.Idle);
            }
            else
            {
                _log.LogWarning($"No chest can take back {_carried} {_carriedItem.PrefabName}.");
            }
        }

        public void Dismiss()
        {
            if (_zdo == null) return;
            Checkpoint();
            if (_zdo.IsValid()) ZDOMan.instance.DestroyZDO(_zdo);
            Lose();
        }

        private void Lose()
        {
            _zdo = null;
            _job = null;
            _carried = 0;
            _carriedItem = null;
            _phase = Phase.Idle;
            _timer = 0f;
            _chests.Forget();
        }

        private void TrySpawn(List<Vector3> players)
        {
            GameObject prefab = ZNetScene.instance.GetPrefab(_settings.Prefab);
            ZNetView view = prefab != null ? prefab.GetComponent<ZNetView>() : null;
            if (view == null)
            {
                _log.LogError($"Prefab '{_settings.Prefab}' does not exist; the dwarf cannot appear.");
                return;
            }

            foreach (Vector3 player in players)
            {
                Scan(player);
                if (_stations.Count == 0 || _chestViews.Count == 0) continue;

                StationView nearest = _stations[0];
                foreach (var s in _stations)
                    if (Utils.DistanceSqr(player, s.Zdo.GetPosition()) < Utils.DistanceSqr(player, nearest.Zdo.GetPosition()))
                        nearest = s;

                Vector3 station = nearest.Zdo.GetPosition();
                _home = station;
                _pos = StandPoint(player, station, StationStandoff);
                _rot = Facing(station - _pos);

                _zdo = ZDOMan.instance.CreateNewZDO(_pos, _settings.Prefab.GetStableHashCode());
                _zdo.SetPrefab(_settings.Prefab.GetStableHashCode());
                _zdo.Persistent = false;
                _zdo.Type = view.m_type;
                _zdo.Distant = view.m_distant;
                _zdo.SetRotation(_rot);
                _phase = Phase.Idle;
                _log.LogInfo($"Dwarf appeared next to {nearest.Info.PrefabName} at {_pos}.");
                return;
            }
        }

        private bool AnyPlayerSees(List<Vector3> players)
        {
            foreach (Vector3 player in players)
                if (ZNetScene.InActiveArea(_pos, player)) return true;
            return false;
        }

        private void Scan(Vector3 center)
        {
            _stations.Clear();
            _chestViews.Clear();
            _nearby.Clear();
            ZDOMan.instance.FindSectorObjects(ZoneSystem.GetZone(center), ZNet.instance.GetSyncedSimulationDistance(), _nearby);
            float radiusSqr = _settings.WorkRadius * _settings.WorkRadius;
            foreach (ZDO zdo in _nearby)
            {
                if (Utils.DistanceSqr(center, zdo.GetPosition()) > radiusSqr) continue;
                int prefab = zdo.GetPrefab();
                StationInfo station = _catalog.Station(prefab);
                if (station != null)
                {
                    if (OwnerOnline(zdo)) _stations.Add(new StationView { Zdo = zdo, Info = station });
                    continue;
                }
                ChestInfo chest = _catalog.Chest(prefab);
                if (chest != null) _chestViews.Add(_chests.Read(zdo, chest));
            }
        }

        // A station only reacts while some machine simulates it; an order sent to nobody is lost.
        private static bool OwnerOnline(ZDO zdo)
        {
            long owner = zdo.GetOwner();
            if (owner == 0L) return false;
            if (owner == ZDOMan.GetSessionID()) return ZNetScene.instance.FindInstance(zdo) != null;
            return ZNet.instance.GetPeer(owner) != null;
        }

        private void Think(float dt)
        {
            _timer += dt;
            if (_timer < ThinkInterval) return;
            _timer = 0f;

            Scan(_home);
            _job = Planner.Pick(_pos, _stations, _chestViews, _settings.Rules);
            if (_job == null) return;

            ZDO chest = ZDOMan.instance.GetZDO(_job.Chest);
            _target = StandPoint(_pos, chest.GetPosition(), ChestStandoff);
            Begin(Phase.ToChest);
        }

        private void Begin(Phase phase)
        {
            _phase = phase;
            _timer = 0f;
            _sinceSend = AckTimeout;
            _stationRevisionAtSend = uint.MaxValue;
        }

        private void PickUp()
        {
            ZDO chestZdo = ZDOMan.instance.GetZDO(_job.Chest);
            ZDO stationZdo = ZDOMan.instance.GetZDO(_job.Station);
            ChestInfo info = chestZdo != null ? _catalog.Chest(chestZdo.GetPrefab()) : null;
            if (info == null || stationZdo == null)
            {
                Begin(Phase.Idle);
                return;
            }
            _carried = _chests.Take(_chests.Read(chestZdo, info), _job.Item, _job.Amount);
            if (_carried == 0)
            {
                Begin(Phase.Idle);
                return;
            }
            _carriedItem = _job.Item;
            _log.LogInfo($"Took {_carried} {_carriedItem.PrefabName} for {_job.Info.PrefabName}.");
            _target = StandPoint(_pos, stationZdo.GetPosition(), StationStandoff);
            Begin(Phase.ToStation);
        }

        // Hands items over one at a time, like a player holding the use key, and waits for the
        // station to report each one before sending the next so it is never overfilled.
        private void Deliver(float dt)
        {
            _timer += dt;
            _sinceSend += dt;
            if (_timer < HandInterval) return;

            ZDO zdo = ZDOMan.instance.GetZDO(_job.Station);
            if (zdo == null || !OwnerOnline(zdo))
            {
                StartReturn();
                return;
            }
            if (zdo.DataRevision == _stationRevisionAtSend && _sinceSend < AckTimeout) return;

            var station = new StationView { Zdo = zdo, Info = _job.Info };
            int space = _job.IsFuel ? station.FuelSpace : station.OreSpace;
            if (space <= 0)
            {
                StartReturn();
                return;
            }

            if (_job.IsFuel)
                ZRoutedRpc.instance.InvokeRoutedRPC(zdo.GetOwner(), zdo.m_uid, "RPC_AddFuel");
            else
                ZRoutedRpc.instance.InvokeRoutedRPC(zdo.GetOwner(), zdo.m_uid, "RPC_AddOre", _carriedItem.PrefabName, false);

            _stationRevisionAtSend = zdo.DataRevision;
            _sinceSend = 0f;
            _timer = 0f;
            _carried--;
            if (_carried == 0)
            {
                _log.LogInfo($"Delivered {_carriedItem.PrefabName} to {_job.Info.PrefabName}.");
                _carriedItem = null;
                Begin(Phase.Idle);
            }
        }

        private void StartReturn()
        {
            ZDO chest = ZDOMan.instance.GetZDO(_job.Chest);
            _target = chest != null ? StandPoint(_pos, chest.GetPosition(), ChestStandoff) : _pos;
            Begin(Phase.Returning);
        }

        private void PutBack(float dt)
        {
            _timer += dt;
            if (_timer < ThinkInterval) return;
            _timer = 0f;
            Scan(_home);
            if (!StoreCarried()) return;
            _carried = 0;
            _carriedItem = null;
            Begin(Phase.Idle);
        }

        private bool StoreCarried()
        {
            _chestViews.Sort((a, b) => Utils.DistanceSqr(_pos, a.Zdo.GetPosition()).CompareTo(Utils.DistanceSqr(_pos, b.Zdo.GetPosition())));
            foreach (ChestView chest in _chestViews)
                if (_chests.Put(chest, _carriedItem, _carried)) return true;
            return false;
        }

        private bool Walk(float dt)
        {
            Vector3 before = _pos;
            _pos = Vector3.MoveTowards(_pos, _target, _settings.WalkSpeed * dt);
            Vector3 step = _pos - before;
            if (step.sqrMagnitude > 1e-8f) _rot = Facing(step);
            return (_pos - _target).sqrMagnitude < 1e-4f;
        }

        // Clients extrapolate with the velocity between updates, so it must be zero when standing.
        private void Publish(float dt)
        {
            _netTimer += dt;
            if (_netTimer < NetInterval) return;
            _netTimer = 0f;

            bool walking = _phase == Phase.ToChest || _phase == Phase.ToStation || _phase == Phase.Returning;
            walking = walking && (_pos - _target).sqrMagnitude >= 1e-4f;
            Vector3 velocity = walking ? (_target - _pos).normalized * _settings.WalkSpeed : Vector3.zero;

            _zdo.SetPosition(_pos);
            _zdo.SetRotation(_rot);
            _zdo.Set(ZDOVars.s_velHash, velocity);
            _zdo.Set(ForwardSpeed, walking ? _settings.WalkSpeed : 0f);
        }

        // The server has no ground to stand on, so the dwarf stands at the height of the piece
        // it visits and stops short of it along the line it arrived by.
        private static Vector3 StandPoint(Vector3 from, Vector3 piece, float standoff)
        {
            Vector3 away = from - piece;
            away.y = 0f;
            if (away.sqrMagnitude < 0.01f) away = Vector3.forward;
            return piece + away.normalized * standoff;
        }

        private static Quaternion Facing(Vector3 direction)
        {
            direction.y = 0f;
            return direction.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(direction) : Quaternion.identity;
        }
    }
}
