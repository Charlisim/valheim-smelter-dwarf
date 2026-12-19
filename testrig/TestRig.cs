using System.Collections.Generic;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace SmelterDwarf.TestRig
{
    // Not shipped. A dedicated server simulates the zones around the world centre by itself,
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

        private void Awake()
        {
            new Harmony("com.csimon.smelterdwarf.testrig").PatchAll(typeof(TestRig));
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
            if (!ZoneSystem.instance.IsActiveAreaLoaded()) return;
            _uptime += Time.deltaTime;
            if (_uptime < 5f) return;
            if (!_built) Build();

            _timer += Time.deltaTime;
            if (_timer < 5f) return;
            _timer = 0f;
            Report();
        }

        private void Build()
        {
            _built = true;
            float y = WorldGenerator.instance.GetHeight(0f, 0f);
            _pieces.Add(Place("smelter", new Vector3(8f, y, 0f)));
            _pieces.Add(Place("charcoal_kiln", new Vector3(-8f, y, 0f)));
            _chest = Place("piece_chest_wood", new Vector3(0f, y, 6f));

            var items = new Inventory("chest", null, 5, 2);
            items.AddItem(ObjectDB.instance.GetItemPrefab("CopperOre"), 20);
            items.AddItem(ObjectDB.instance.GetItemPrefab("Coal"), 15);
            items.AddItem(ObjectDB.instance.GetItemPrefab("Wood"), 30);
            items.AddItem(ObjectDB.instance.GetItemPrefab("FineWood"), 10);
            var pkg = new ZPackage();
            items.Save(pkg);
            _chest.Set(ZDOVars.s_items, pkg.GetArray());

            Plugin.TestAnchors.Add(new Vector3(0f, y, 0f));
            Logger.LogInfo($"RIG built at height {y}.");
        }

        private static ZDO Place(string prefabName, Vector3 pos)
        {
            ZNetView view = ZNetScene.instance.GetPrefab(prefabName).GetComponent<ZNetView>();
            ZDO zdo = ZDOMan.instance.CreateNewZDO(pos, prefabName.GetStableHashCode());
            zdo.SetPrefab(prefabName.GetStableHashCode());
            zdo.Persistent = false;
            zdo.Type = view.m_type;
            zdo.Distant = view.m_distant;
            return zdo;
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
            line.Append($" | ingots={CountDrops("Copper")} coalDrops={CountDrops("Coal")}");
            Logger.LogInfo(line.ToString());
        }
    }
}
