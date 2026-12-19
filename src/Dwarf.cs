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
        public bool CollectOutput;
        public float DropRadius;
        public bool LogStatus;
        public Rules Rules;
    }

    // The dwarf is a vanilla creature object that the server owns. A dedicated server builds no
    // objects near players, so nothing on it runs the creature's own AI.
    // Clients draw it from the position, rotation and animation values written here, so the
    // server needs no physics and clients need no mod. It is not persistent: it never reaches
    // the world save, and it vanishes when the server stops or the mod is removed.
    internal sealed class Dwarf
    {
        private enum Phase { Idle, Walking, Acting }

        private const float ChestStandoff = 1.3f;
        private const float StationStandoff = 2.4f;
        private const float DropStandoff = 0.6f;
        private const float ThinkInterval = 1f;
        private const float HandInterval = 0.7f;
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
        private readonly List<DropView> _drops = new List<DropView>();
        private readonly Dictionary<int, ItemRef> _outputs = new Dictionary<int, ItemRef>();

        private ZDO _zdo;
        private Vector3 _home;
        private Vector3 _pos;
        private Quaternion _rot = Quaternion.identity;
        private Vector3 _target;
        private Phase _phase = Phase.Idle;
        private Trip _trip;
        private int _stop;
        private int _given;
        private ItemRef _carriedItem;
        private int _carried;
        private float _timer;
        private float _netTimer;
        private uint _stationRevisionAtSend;
        private float _sinceSend;
        private float _statusTimer;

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
                case Phase.Walking: if (Walk(dt)) StartActing(); break;
                case Phase.Acting: Act(dt); break;
            }
            Publish(dt);
        }

        // Puts carried items back without walking. Runs before each world save.
        public void Checkpoint()
        {
            if (_zdo == null || _carried == 0) return;
            Scan(_home);
            if (StoreCarried())
                EndTrip();
            else
                _log.LogWarning($"No chest can take back {_carried} {_carriedItem.PrefabName}.");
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
            _trip = null;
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
            if (_settings.CollectOutput) FindDrops();
        }

        // Stations throw their product on the ground. Only items a nearby station makes, lying
        // close to one, count; anything else on the floor is somebody's and is left alone.
        private void FindDrops()
        {
            _drops.Clear();
            _outputs.Clear();
            foreach (StationView station in _stations)
                foreach (Conversion conversion in station.Info.Conversions)
                    if (conversion.Output != null)
                        _outputs[conversion.Output.PrefabName.GetStableHashCode()] = conversion.Output;

            foreach (ZDO zdo in _nearby)
            {
                if (!_outputs.TryGetValue(zdo.GetPrefab(), out ItemRef item)) continue;
                StationView maker = null;
                float best = _settings.DropRadius * _settings.DropRadius;
                foreach (StationView station in _stations)
                {
                    float dist = Utils.DistanceSqr(zdo.GetPosition(), station.Zdo.GetPosition());
                    if (dist > best) continue;
                    best = dist;
                    maker = station;
                }
                if (maker == null) continue;
                ItemDrop.ItemData data = item.Prefab.GetComponent<ItemDrop>().m_itemData.Clone();
                ItemDrop.LoadFromZDO(data, zdo);
                if (data.m_stack > 0) _drops.Add(new DropView { Zdo = zdo, Item = item, Stack = data.m_stack, Maker = maker });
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
            _trip = Planner.Plan(_pos, _stations, _chestViews, _drops, _settings.Rules);
            if (_trip == null)
            {
                if (_settings.LogStatus) LogStatus();
                return;
            }
            _carriedItem = _trip.Item;
            _stop = -1;
            NextStop();
        }

        private void LogStatus()
        {
            _statusTimer += ThinkInterval;
            if (_statusTimer < 10f) return;
            _statusTimer = 0f;
            var line = new System.Text.StringBuilder("Idle.");
            foreach (StationView s in _stations)
                line.Append($" [{s.Info.PrefabName} ore {s.Queued}/{s.Info.MaxOre} fuel {s.Fuel:0.0}/{s.Info.MaxFuel}]");
            foreach (ChestView c in _chestViews)
            {
                line.Append($" [chest writable={c.Writable} inUse={Chests.InUse(c.Zdo)}:");
                foreach (var item in c.Items.GetAllItems()) line.Append($" {item.m_dropPrefab.name}x{item.m_stack}");
                line.Append("]");
            }
            foreach (DropView d in _drops)
                line.Append($" [drop {d.Item.PrefabName}x{d.Stack} by {d.Maker.Info.PrefabName}]");
            _log.LogInfo(line.ToString());
        }

        // Moves on to the next stop that still makes sense. Whatever is left in hand when the
        // planned stops run out gets one more stop, at a chest.
        private void NextStop()
        {
            while (true)
            {
                _stop++;
                if (_stop >= _trip.Stops.Count)
                {
                    if (_carried == 0)
                    {
                        EndTrip();
                        return;
                    }
                    _trip.Stops.Add(new Stop { Kind = StopKind.Store });
                }
                if (!Approach(_trip.Stops[_stop])) continue;
                _phase = Phase.Walking;
                return;
            }
        }

        private void EndTrip()
        {
            _trip = null;
            _carried = 0;
            _carriedItem = null;
            _phase = Phase.Idle;
            _timer = 0f;
        }

        // Sets the walking target for a stop from the world as it is now. False if the stop
        // no longer applies: the pile was taken, the chest is gone, there is nothing to hand over.
        private bool Approach(Stop stop)
        {
            Scan(_home);
            switch (stop.Kind)
            {
                case StopKind.TakePile:
                    DropView nearest = null;
                    foreach (DropView drop in _drops)
                    {
                        if (!Planner.SamePile(drop, stop.Target, _carriedItem)) continue;
                        if (nearest == null || Utils.DistanceSqr(_pos, drop.Zdo.GetPosition()) < Utils.DistanceSqr(_pos, nearest.Zdo.GetPosition()))
                            nearest = drop;
                    }
                    if (nearest == null) return false;
                    _target = StandPoint(_pos, nearest.Zdo.GetPosition(), DropStandoff);
                    return true;

                case StopKind.TakeChest:
                    ZDO chestZdo = ZDOMan.instance.GetZDO(stop.Target);
                    if (chestZdo == null) return false;
                    _target = StandPoint(_pos, chestZdo.GetPosition(), ChestStandoff);
                    return true;

                case StopKind.Deliver:
                    ZDO stationZdo = ZDOMan.instance.GetZDO(stop.Target);
                    if (_carried == 0 || stationZdo == null || !OwnerOnline(stationZdo)) return false;
                    _target = StandPoint(_pos, stationZdo.GetPosition(), StationStandoff);
                    return true;

                default:
                    if (_carried == 0) return false;
                    ChestView chest = Destination();
                    _target = chest != null ? StandPoint(_pos, chest.Zdo.GetPosition(), ChestStandoff) : _pos;
                    return true;
            }
        }

        private void StartActing()
        {
            _phase = Phase.Acting;
            _timer = 0f;
            _given = 0;
            _sinceSend = AckTimeout;
            _stationRevisionAtSend = uint.MaxValue;
        }

        private void Act(float dt)
        {
            _timer += dt;
            _sinceSend += dt;
            if (_timer < HandInterval) return;
            _timer = 0f;

            Stop stop = _trip.Stops[_stop];
            switch (stop.Kind)
            {
                case StopKind.TakePile:
                    TakePile(stop);
                    NextStop();
                    break;
                case StopKind.TakeChest:
                    TakeFromChest(stop);
                    NextStop();
                    break;
                case StopKind.Deliver:
                    if (HandOver(stop)) NextStop();
                    break;
                default:
                    Scan(_home);
                    if (StoreCarried())
                    {
                        _log.LogInfo($"Stored {_carried} {_carriedItem.PrefabName} in a chest.");
                        _carried = 0;
                    }
                    else
                    {
                        _stop--;
                    }
                    NextStop();
                    break;
            }
        }

        // The server removes the ground items and the dwarf now carries them.
        private void TakePile(Stop stop)
        {
            Scan(_home);
            int taken = 0;
            foreach (DropView drop in _drops)
            {
                if (!Planner.SamePile(drop, stop.Target, _carriedItem)) continue;
                drop.Zdo.SetOwner(ZDOMan.GetSessionID());
                ZDOMan.instance.DestroyZDO(drop.Zdo);
                taken += drop.Stack;
            }
            _carried += taken;
            if (taken > 0) _log.LogInfo($"Picked up {taken} {_carriedItem.PrefabName} from the ground.");
        }

        private void TakeFromChest(Stop stop)
        {
            ZDO zdo = ZDOMan.instance.GetZDO(stop.Target);
            ChestInfo info = zdo != null ? _catalog.Chest(zdo.GetPrefab()) : null;
            if (info == null) return;
            int taken = _chests.Take(_chests.Read(zdo, info), _carriedItem, stop.Amount);
            _carried += taken;
            if (taken > 0) _log.LogInfo($"Took {taken} {_carriedItem.PrefabName} from a chest.");
        }

        // Hands over one item per call, like a player holding the use key, and waits for the
        // station to report each one before the next so it is never overfilled. True when this
        // station has had its share or cannot take more.
        private bool HandOver(Stop stop)
        {
            ZDO zdo = ZDOMan.instance.GetZDO(stop.Target);
            if (zdo == null || !OwnerOnline(zdo)) return true;
            if (zdo.DataRevision == _stationRevisionAtSend && _sinceSend < AckTimeout) return false;

            var station = new StationView { Zdo = zdo, Info = stop.Info };
            int space = stop.IsFuel ? station.FuelSpace : station.OreSpace;
            if (_carried == 0 || _given >= stop.Amount || space <= 0)
            {
                if (_given > 0) _log.LogInfo($"Delivered {_given} {_carriedItem.PrefabName} to {stop.Info.PrefabName}.");
                return true;
            }

            if (stop.IsFuel)
                ZRoutedRpc.instance.InvokeRoutedRPC(zdo.GetOwner(), zdo.m_uid, "RPC_AddFuel");
            else
                ZRoutedRpc.instance.InvokeRoutedRPC(zdo.GetOwner(), zdo.m_uid, "RPC_AddOre", _carriedItem.PrefabName, false);

            _stationRevisionAtSend = zdo.DataRevision;
            _sinceSend = 0f;
            _given++;
            _carried--;
            return false;
        }

        // Each material keeps to its own chest: the nearest chest that already holds it, else
        // the nearest empty chest, which from then on becomes that material's chest, else the
        // nearest chest with room.
        private ChestView Destination()
        {
            ChestView best = null;
            int bestRank = -1;
            float bestDist = float.MaxValue;
            foreach (ChestView chest in _chestViews)
            {
                if (!chest.Writable || Chests.InUse(chest.Zdo) || !chest.Items.CanAddItem(_carriedItem.Prefab, _carried)) continue;
                int rank = chest.Items.CountItems(_carriedItem.SharedName) > 0 ? 2 : chest.Items.NrOfItems() == 0 ? 1 : 0;
                float dist = Utils.DistanceSqr(_pos, chest.Zdo.GetPosition());
                if (rank < bestRank || (rank == bestRank && dist >= bestDist)) continue;
                best = chest;
                bestRank = rank;
                bestDist = dist;
            }
            return best;
        }

        private bool StoreCarried()
        {
            ChestView chest = Destination();
            return chest != null && _chests.Put(chest, _carriedItem, _carried);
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

            bool walking = _phase == Phase.Walking && (_pos - _target).sqrMagnitude >= 1e-4f;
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
