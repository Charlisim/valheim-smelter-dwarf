using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

[assembly: AssemblyTitle(SmelterDwarf.Plugin.ModName)]
[assembly: AssemblyVersion(SmelterDwarf.Plugin.ModVersion)]

namespace SmelterDwarf
{
    // Dedicated server only. Clients need nothing: the dwarf is a vanilla prefab and every
    // change goes through the game's own network data and smelter orders.
    [BepInPlugin(ModGuid, ModName, ModVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string ModGuid = "com.csimon.smelterdwarf";
        public const string ModName = "SmelterDwarf";
        public const string ModVersion = "0.4.0";

        // Extra places treated as if a player stood there. Only the test rig fills this.
        public static readonly List<Vector3> TestAnchors = new List<Vector3>();

        private static Plugin _instance;
        private readonly List<Vector3> _players = new List<Vector3>();
        private ConfigEntry<bool> _enabled;
        private Dwarf _dwarf;
        private Harmony _harmony;

        private void Awake()
        {
            _instance = this;
            _enabled = Config.Bind("General", "Enabled", true, "Let the dwarf appear and work.");
            var prefab = Config.Bind("General", "Prefab", "Dverger", "Vanilla creature prefab used as the dwarf's body.");
            var speed = Config.Bind("General", "WalkSpeed", 2.5f, "Walking speed in metres per second.");
            var radius = Config.Bind("General", "WorkRadius", 40f, "Stations and chests this far from the station the dwarf appeared at are his to tend.");
            var carry = Config.Bind("Work", "CarryMax", 30, "Most items carried in one trip.");
            var batch = Config.Bind("Work", "MinBatch", 3, "Units a job must add up to before the dwarf sets out, unless a station is stopped waiting for them.");
            var coal = Config.Bind("Work", "CoalReserve", 40, "Wood is only burnt into coal while the chests hold less coal than this.");
            var collect = Config.Bind("Work", "CollectOutput", true, "Pick up what stations drop and take it to a station that needs it, or else to a chest.");
            var dropRadius = Config.Bind("Work", "DropRadius", 8f, "How far from a station its product may lie and still be picked up, in metres.");
            var logStatus = Config.Bind("General", "LogStatus", false, "While the dwarf has nothing to do, log every ten seconds what he sees.");
            var ignoredItems = Config.Bind("Work", "IgnoredItems", "FineWood,RoundLog", "Item prefab names never fed to a station, comma separated.");
            var ignoredStations = Config.Bind("Work", "IgnoredStations", "", "Station prefab names the dwarf leaves alone, comma separated.");

            _dwarf = new Dwarf(new Settings
            {
                Prefab = prefab.Value,
                WalkSpeed = Mathf.Max(0.5f, speed.Value),
                WorkRadius = radius.Value,
                CollectOutput = collect.Value,
                DropRadius = dropRadius.Value,
                LogStatus = logStatus.Value,
                Rules = new Rules
                {
                    CarryMax = Mathf.Max(1, carry.Value),
                    MinBatch = Mathf.Max(1, batch.Value),
                    CoalReserve = coal.Value,
                    IgnoredItems = Names(ignoredItems.Value),
                    IgnoredStations = Names(ignoredStations.Value),
                },
            }, Logger);

            _harmony = new Harmony(ModGuid);
            _harmony.PatchAll(typeof(Patches));
        }

        private void Update()
        {
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return;
            if (ZDOMan.instance == null || ZNetScene.instance == null || ZRoutedRpc.instance == null || ObjectDB.instance == null) return;
            if (!_enabled.Value)
            {
                _dwarf.Dismiss();
                return;
            }

            _players.Clear();
            foreach (ZNetPeer peer in ZNet.instance.GetPeers())
                if (peer.IsReady()) _players.Add(peer.GetRefPos());
            _players.AddRange(TestAnchors);
            _dwarf.Tick(Time.deltaTime, _players);
        }

        private static HashSet<string> Names(string list)
        {
            var names = new HashSet<string>();
            foreach (string part in list.Split(','))
                if (part.Trim().Length > 0) names.Add(part.Trim());
            return names;
        }

        private static class Patches
        {
            // Every save, shutdown included, happens with the carried items back in a chest,
            // so a crash or removing the mod never costs more than nothing.
            [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.PrepareSave))]
            [HarmonyPrefix]
            private static void StoreItemsBeforeSave()
            {
                if (_instance != null) _instance._dwarf.Checkpoint();
            }
        }
    }
}
