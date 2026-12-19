using System.Collections.Generic;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace SmelterDwarf.TestRig
{
    // Not shipped. Two modes, chosen by the SMELTERDWARF_RIG environment variable.
    // "play": when a player joins, places a smelter, a kiln and a stocked chest next to them,
    // so the dwarf can be watched from a real client.
    // Anything else, headless: a dedicated server simulates the zones around the world centre by itself,
    // so stations placed there run with no client connected. This builds a smelter, a kiln and
    // a stocked chest there and logs their state, to exercise the dwarf end to end on a server.
    [BepInPlugin("com.csimon.smelterdwarf.testrig", "SmelterDwarfTestRig", "0.0.0")]
    [BepInDependency(Plugin.ModGuid)]
    public class TestRig : BaseUnityPlugin
    {
        private readonly List<ZDO> _pieces = new List<ZDO>();
        private ZDO _chest;
        private float _timer;
        private float _uptime;
        private bool _built;
        private readonly List<ZDO> _walls = new List<ZDO>();
        private readonly Collider[] _hits = new Collider[16];
        private int _insideWall;
        private int _samples;
        private bool _wallsLogged;
        private ZDO _door;
        private int _doorState;
        private bool _play;

        private void Awake()
        {
            _play = System.Environment.GetEnvironmentVariable("SMELTERDWARF_RIG") == "play";
            if (!_play) new Harmony("com.csimon.smelterdwarf.testrig").PatchAll(typeof(TestRig));
        }

        // The rig makes the server simulate the world centre, which a real dedicated server
        // never does. There the server would also build the dwarf and run its AI and physics,
        // so the rig freezes that copy and leaves only the network object the mod drives.
        [HarmonyPatch(typeof(ZNetScene), nameof(ZNetScene.CreateObject))]
        [HarmonyPostfix]
        private static void FreezeDwarf(ZDO zdo, GameObject __result)
        {
            if (__result == null || zdo.GetPrefab() != "Dverger".GetStableHashCode()) return;
            foreach (MonoBehaviour behaviour in __result.GetComponentsInChildren<MonoBehaviour>())
                if (!(behaviour is ZNetView)) behaviour.enabled = false;
        }

        // Rig pieces stand on nothing, so structural decay would tear them down mid-test.
        [HarmonyPatch(typeof(WearNTear), nameof(WearNTear.UpdateWear))]
        [HarmonyPrefix]
        private static bool NoDecay()
        {
            return false;
        }

        [HarmonyPatch(typeof(ZNet), nameof(ZNet.GetReferencePosition))]
        [HarmonyPostfix]
        private static void SimulateWorldCentre(ref Vector3 __result)
        {
            __result = Vector3.zero;
        }

        private void Update()
        {
            if (ZNet.instance == null || ZDOMan.instance == null || ZNetScene.instance == null || ObjectDB.instance == null) return;
            if (ZoneSystem.instance == null) return;
            if (_play)
            {
                PlayUpdate();
                return;
            }
            if (!ZoneSystem.instance.IsActiveAreaLoaded()) return;
            _uptime += Time.deltaTime;
            if (_uptime < 5f) return;
            if (!_built) Build();

            CheckWalls();
            _timer += Time.deltaTime;
            if (_timer < 5f) return;
            _timer = 0f;
            Report();
        }

        private void PlayUpdate()
        {
            if (_built) return;
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
            {
                if (!peer.IsReady() || peer.m_characterID.IsNone()) continue;
                _uptime += Time.deltaTime;
                if (_uptime < 10f) return;
                _built = true;
                Vector3 at = peer.GetRefPos();
                Place("smelter", at + new Vector3(7f, 0f, 0f), true);
                Place("charcoal_kiln", at + new Vector3(-7f, 0f, 0f), true);
                Stock(Place("piece_chest_wood", at + new Vector3(0f, 0f, 5f), true), 40);
                Logger.LogInfo($"RIG placed a smelter, a kiln and a chest around {at}.");
                return;
            }
        }

        private static void Stock(ZDO chest, int copper)
        {
            var items = new Inventory("chest", null, 5, 2);
            items.AddItem(ObjectDB.instance.GetItemPrefab("CopperOre"), copper);
            items.AddItem(ObjectDB.instance.GetItemPrefab("Coal"), 15);
            items.AddItem(ObjectDB.instance.GetItemPrefab("Wood"), 30);
            items.AddItem(ObjectDB.instance.GetItemPrefab("FineWood"), 10);
            var pkg = new ZPackage();
            items.Save(pkg);
            chest.Set(ZDOVars.s_items, pkg.GetArray());
        }

        private void Build()
        {
            _built = true;
            float y = WorldGenerator.instance.GetHeight(0f, 0f);
            _pieces.Add(Place("smelter", new Vector3(8f, y, 0f)));
            _pieces.Add(Place("charcoal_kiln", new Vector3(-8f, y, 0f)));
            _chest = Place("piece_chest_wood", new Vector3(0f, y, 6f));

            Stock(_chest, 20);

            // A wall across the straight line from the chest to the smelter. With
            // SMELTERDWARF_RIG=door one panel is a closed door, the short way through.
            bool withDoor = System.Environment.GetEnvironmentVariable("SMELTERDWARF_RIG") == "door";
            for (float z = -3f; z <= 9f; z += 2f)
            {
                if (withDoor && z == 3f) _door = Place("wood_door", new Vector3(4f, y, z), false, 90f);
                else _walls.Add(Place("woodwall", new Vector3(4f, y, z), false, 90f));
            }

            Plugin.TestAnchors.Add(new Vector3(0f, y, 0f));
            Logger.LogInfo($"RIG built at height {y}.");
        }

        private static ZDO Place(string prefabName, Vector3 pos, bool persistent = false, float yaw = 0f)
        {
            ZNetView view = ZNetScene.instance.GetPrefab(prefabName).GetComponent<ZNetView>();
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, prefabName.GetStableHashCode());
            zdo.SetPrefab(prefabName.GetStableHashCode());
            // Clients only take over and simulate objects that are persistent.
            zdo.Persistent = persistent;
            zdo.Type = view.m_type;
            zdo.Distant = view.m_distant;
            zdo.SetRotation(Quaternion.Euler(0f, yaw, 0f));
            return zdo;
        }

        // Ground truth from real physics, which only this rig has: the server built the walls
        // here, so their colliders exist. Counts the frames the dwarf's body overlaps one.
        private void CheckWalls()
        {
            if (!_wallsLogged && _walls.Count > 0 && ZNetScene.instance.FindInstance(_walls[0]) != null)
            {
                _wallsLogged = true;
                var all = new Bounds(_walls[0].GetPosition(), Vector3.zero);
                foreach (ZDO wall in _walls)
                {
                    ZNetView view = ZNetScene.instance.FindInstance(wall);
                    if (view == null) continue;
                    foreach (Collider c in view.GetComponentsInChildren<Collider>()) all.Encapsulate(c.bounds);
                }
                Logger.LogInfo($"RIG wall spans {all.min} to {all.max}.");
            }
            if (_door != null && _door.GetInt(ZDOVars.s_state) != _doorState)
            {
                _doorState = _door.GetInt(ZDOVars.s_state);
                Logger.LogInfo($"RIG door state is now {_doorState}.");
            }
            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo.GetPrefab() != "Dverger".GetStableHashCode()) continue;
                _samples++;
                int count = Physics.OverlapSphereNonAlloc(zdo.GetPosition() + Vector3.up, 0.25f, _hits);
                for (int i = 0; i < count; i++)
                {
                    if (!_hits[i].transform.root.name.StartsWith("woodwall")) continue;
                    _insideWall++;
                    break;
                }
            }
        }

        private static int CountDrops(string prefabName)
        {
            int total = 0;
            foreach (ItemDrop drop in FindObjectsOfType<ItemDrop>())
                if (drop.name.StartsWith(prefabName)) total += drop.m_itemData.m_stack;
            return total;
        }

        private void Report()
        {
            var line = new System.Text.StringBuilder("RIG");
            foreach (ZDO zdo in _pieces)
            {
                if (!zdo.IsValid() || zdo.GetPrefab() == 0)
                {
                    line.Append(" | (piece gone)");
                    continue;
                }
                string name = ZNetScene.instance.GetPrefab(zdo.GetPrefab()).name;
                bool live = ZNetScene.instance.FindInstance(zdo) != null;
                line.Append($" | {name} live={live} queued={zdo.GetInt(ZDOVars.s_queued)} fuel={zdo.GetFloat(ZDOVars.s_fuel):0.0}");
            }
            var items = new Inventory("chest", null, 5, 2);
            byte[] bytes = _chest.GetByteArray(ZDOVars.s_items);
            if (bytes != null) items.Load(new ZPackage(bytes));
            line.Append(" | chest");
            foreach (var item in items.GetAllItems()) line.Append($" {item.m_dropPrefab.name}={item.m_stack}");

            foreach (ZDO zdo in ZDOMan.instance.m_objectsByID.Values)
            {
                if (zdo.GetPrefab() != "Dverger".GetStableHashCode()) continue;
                line.Append($" | dwarf pos={zdo.GetPosition()} persistent={zdo.Persistent} live={ZNetScene.instance.FindInstance(zdo) != null}");
            }
            line.Append($" | insideWall={_insideWall}/{_samples}");
            Logger.LogInfo(line.ToString());
        }
    }
}
