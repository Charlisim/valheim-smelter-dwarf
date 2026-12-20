using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

[assembly: AssemblyTitle(SmelterDwarf.Plugin.ModName)]
[assembly: AssemblyVersion(SmelterDwarf.Plugin.ModVersion)]

namespace SmelterDwarf
{
    // Server-side dwarf simulation; vanilla clients need nothing and can control the dwarf via
    // in-game chat commands (!enano / !dwarf). Clients that also install this DLL get an optional
    // graphical configuration menu (F7 or /enano) synced with the server.
    [BepInPlugin(ModGuid, ModName, ModVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string ModGuid = "com.csimon.smelterdwarf";
        public const string ModName = "SmelterDwarf";
        public const string ModVersion = "0.5.0";

        // Extra places treated as if a player stood there. Only the test rig fills this.
        public static readonly List<Vector3> TestAnchors = new List<Vector3>();

        internal static Plugin Instance { get; private set; }

        private readonly List<Vector3> _players = new List<Vector3>();
        private readonly HashSet<long> _uiSubscribers = new HashSet<long>();

        private ConfigEntry<bool> _enabled;
        private ConfigEntry<string> _prefab;
        private ConfigEntry<float> _walkSpeed;
        private ConfigEntry<float> _workRadius;
        private ConfigEntry<int> _carryMax;
        private ConfigEntry<int> _minBatch;
        private ConfigEntry<int> _coalReserve;
        private ConfigEntry<bool> _collectOutput;
        private ConfigEntry<float> _dropRadius;
        private ConfigEntry<bool> _logStatus;
        private ConfigEntry<string> _ignoredItems;
        private ConfigEntry<string> _ignoredStations;
        private ConfigEntry<string> _itemReserves;
        private ConfigEntry<bool> _adminOnly;
        private ConfigEntry<KeyCode> _menuKey;

        private Dwarf _dwarf;
        private Harmony _harmony;
        private ZRoutedRpc _registeredRpc;

        internal bool IsEnabled => _enabled.Value;
        internal KeyCode MenuKey => _menuKey.Value;

        private void Awake()
        {
            Instance = this;
            _enabled = Config.Bind("General", "Enabled", true, "Let the dwarf appear and work.");
            _prefab = Config.Bind("General", "Prefab", "Dverger", "Vanilla creature prefab used as the dwarf's body.");
            _walkSpeed = Config.Bind("General", "WalkSpeed", 2.5f, "Walking speed in metres per second.");
            _workRadius = Config.Bind("General", "WorkRadius", 40f, "Stations and chests this far from the station the dwarf appeared at are his to tend.");
            _logStatus = Config.Bind("General", "LogStatus", false, "While the dwarf has nothing to do, log every ten seconds what he sees.");

            _carryMax = Config.Bind("Work", "CarryMax", 30, "Most items carried in one trip.");
            _minBatch = Config.Bind("Work", "MinBatch", 3, "Units a job must add up to before the dwarf sets out, unless a station is stopped waiting for them.");
            _coalReserve = Config.Bind("Work", "CoalReserve", 40, "Wood is only burnt into coal while the chests hold less coal than this.");
            _collectOutput = Config.Bind("Work", "CollectOutput", true, "Pick up what stations drop and take it to a station that needs it, or else to a chest.");
            _dropRadius = Config.Bind("Work", "DropRadius", 8f, "How far from a station its product may lie and still be picked up, in metres.");
            _ignoredItems = Config.Bind("Work", "IgnoredItems", "FineWood,RoundLog", "Item prefab names never fed to a station, comma separated.");
            _ignoredStations = Config.Bind("Work", "IgnoredStations", "", "Station prefab names the dwarf leaves alone, comma separated.");
            _itemReserves = Config.Bind("Work", "ItemReserves", "", "Minimum stock left untouched in chests per item, e.g. Wood:100,Barley:50.");

            _adminOnly = Config.Bind("Permissions", "AdminOnly", false, "If true, only server admins (adminlist.txt) may change dwarf settings via chat or UI.");
            _menuKey = Config.Bind("Client", "MenuKey", KeyCode.F7, "Hotkey to toggle the optional client configuration window.");

            _dwarf = new Dwarf(BuildSettings(), Logger);

            _harmony = new Harmony(ModGuid);
            _harmony.PatchAll(typeof(Patches));
            _harmony.PatchAll(typeof(ChatCommands));

            if (!Application.isBatchMode)
            {
                gameObject.AddComponent<ClientUi>();
                _harmony.PatchAll(typeof(ClientUiPatches));
            }
        }

        private void Update()
        {
            if (ZNet.instance == null) return;
            EnsureRpcsRegistered();

            if (!ZNet.instance.IsDedicated()) return;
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

        private void EnsureRpcsRegistered()
        {
            ZRoutedRpc rpc = ZRoutedRpc.instance;
            if (rpc == null || rpc == _registeredRpc) return;

            _registeredRpc = rpc;
            _uiSubscribers.Clear();

            if (ZNet.instance.IsDedicated())
            {
                rpc.Register(RpcNames.RequestState, new Action<long>(OnRpcRequestState));
                rpc.Register<ZPackage>(RpcNames.UpdateConfig, OnRpcUpdateConfig);
                rpc.Register<string>(RpcNames.RunCommand, OnRpcRunCommand);
            }
            else if (!Application.isBatchMode)
            {
                rpc.Register<ZPackage>(RpcNames.SyncState, OnRpcSyncState);
                rpc.Register<string>(RpcNames.Notify, OnRpcNotify);
            }
        }

        private Settings BuildSettings()
        {
            return new Settings
            {
                Prefab = _prefab.Value,
                WalkSpeed = Mathf.Clamp(_walkSpeed.Value, 0.5f, 15f),
                WorkRadius = Mathf.Clamp(_workRadius.Value, 5f, 150f),
                CollectOutput = _collectOutput.Value,
                DropRadius = Mathf.Clamp(_dropRadius.Value, 1f, 30f),
                LogStatus = _logStatus.Value,
                Rules = new Rules
                {
                    CarryMax = Mathf.Clamp(_carryMax.Value, 1, 200),
                    MinBatch = Mathf.Clamp(_minBatch.Value, 1, 100),
                    CoalReserve = Mathf.Max(0, _coalReserve.Value),
                    IgnoredItems = Aliases.ParseList(_ignoredItems.Value),
                    IgnoredStations = Aliases.ParseList(_ignoredStations.Value),
                    ItemReserves = Aliases.ParseReserves(_itemReserves.Value),
                },
            };
        }

        internal bool IsPeerAdmin(long peerId)
        {
            if (ZNet.instance == null) return false;
            ZNetPeer peer = ZNet.instance.GetPeer(peerId);
            if (peer == null || peer.m_socket == null) return false;
            return ZNet.instance.IsAdmin(peer.m_socket.GetHostName());
        }

        internal bool CanPeerEdit(long peerId)
        {
            return !_adminOnly.Value || IsPeerAdmin(peerId);
        }

        internal DwarfConfigSnapshot GetSnapshot(long peerId)
        {
            _dwarf.CollectDiscovered(out List<string> discoveredItems, out List<string> discoveredStations);
            return new DwarfConfigSnapshot
            {
                Enabled = _enabled.Value,
                WorkRadius = Mathf.Clamp(_workRadius.Value, 5f, 150f),
                DropRadius = Mathf.Clamp(_dropRadius.Value, 1f, 30f),
                CoalReserve = Mathf.Max(0, _coalReserve.Value),
                CarryMax = Mathf.Clamp(_carryMax.Value, 1, 200),
                MinBatch = Mathf.Clamp(_minBatch.Value, 1, 100),
                WalkSpeed = Mathf.Clamp(_walkSpeed.Value, 0.5f, 15f),
                CollectOutput = _collectOutput.Value,
                AdminOnly = _adminOnly.Value,
                IgnoredItems = Aliases.ParseList(_ignoredItems.Value).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                IgnoredStations = Aliases.ParseList(_ignoredStations.Value).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
                ItemReserves = Aliases.ParseReserves(_itemReserves.Value),
                CanEdit = peerId == 0L || CanPeerEdit(peerId),
                StatusText = _dwarf.DescribeStatus(_enabled.Value),
                DiscoveredItems = discoveredItems,
                DiscoveredStations = discoveredStations,
            };
        }

        internal bool HasIgnoredItem(string query, out string match)
        {
            return TryFindInSet(Aliases.ParseList(_ignoredItems.Value), query, out match);
        }

        internal bool HasIgnoredStation(string query, out string match)
        {
            return TryFindInSet(Aliases.ParseList(_ignoredStations.Value), query, out match);
        }

        internal bool HasItemReserve(string query, out string match)
        {
            return TryFindInSet(Aliases.ParseReserves(_itemReserves.Value).Keys, query, out match);
        }

        private static bool TryFindInSet(IEnumerable<string> items, string query, out string match)
        {
            string norm = Aliases.Normalize(query);
            foreach (string s in items)
            {
                if (string.Equals(s, query.Trim(), StringComparison.OrdinalIgnoreCase) || Aliases.Normalize(s) == norm)
                {
                    match = s;
                    return true;
                }
            }
            match = null;
            return false;
        }

        internal string SetEnabled(bool enabled, string actor)
        {
            _enabled.Value = enabled;
            CommitChanges($"{actor} set Enabled={enabled}");
            return enabled ? "Enano activado." : "Enano desactivado (si llevaba algo lo ha devuelto a un cofre).";
        }

        internal string SetItemIgnored(string prefab, bool blocked, string actor)
        {
            HashSet<string> set = Aliases.ParseList(_ignoredItems.Value);
            if (blocked) set.Add(prefab);
            else set.Remove(prefab);
            _ignoredItems.Value = Aliases.FormatList(set);
            CommitChanges($"{actor} {(blocked ? "blocked" : "unblocked")} item {prefab}");
            return blocked
                ? $"Material bloqueado: {Aliases.ItemDisplay(prefab)}."
                : $"Material permitido: {Aliases.ItemDisplay(prefab)}.";
        }

        internal string SetStationIgnored(string prefab, bool blocked, string actor)
        {
            HashSet<string> set = Aliases.ParseList(_ignoredStations.Value);
            if (blocked) set.Add(prefab);
            else set.Remove(prefab);
            _ignoredStations.Value = Aliases.FormatList(set);
            CommitChanges($"{actor} {(blocked ? "blocked" : "unblocked")} station {prefab}");
            return blocked
                ? $"Estación bloqueada: {Aliases.StationDisplay(prefab)}."
                : $"Estación permitida: {Aliases.StationDisplay(prefab)}.";
        }

        internal string SetItemReserve(string prefab, int amount, string actor)
        {
            Dictionary<string, int> map = Aliases.ParseReserves(_itemReserves.Value);
            if (amount <= 0) map.Remove(prefab);
            else map[prefab] = amount;
            _itemReserves.Value = Aliases.FormatReserves(map);
            CommitChanges($"{actor} set reserve {prefab}={amount}");
            return amount <= 0
                ? $"Reserva mínima eliminada para {Aliases.ItemDisplay(prefab)}."
                : $"Reserva mínima: dejar al menos {amount} de {Aliases.ItemDisplay(prefab)} en cofres.";
        }

        internal string SetWorkRadius(float radius, string actor)
        {
            float clamped = Mathf.Clamp(radius, 5f, 150f);
            _workRadius.Value = clamped;
            CommitChanges($"{actor} set WorkRadius={clamped:0.#}");
            return $"Radio de trabajo fijado en {clamped:0.#} m.";
        }

        internal string SetDropRadius(float radius, string actor)
        {
            float clamped = Mathf.Clamp(radius, 1f, 30f);
            _dropRadius.Value = clamped;
            CommitChanges($"{actor} set DropRadius={clamped:0.#}");
            return $"Radio de recogida de drops fijado en {clamped:0.#} m.";
        }

        internal string SetCoalReserve(int amount, string actor)
        {
            int clamped = Mathf.Clamp(amount, 0, 5000);
            _coalReserve.Value = clamped;
            CommitChanges($"{actor} set CoalReserve={clamped}");
            return $"Reserva objetivo de carbón fijada en {clamped}.";
        }

        internal string SetCarryMax(int amount, string actor)
        {
            int clamped = Mathf.Clamp(amount, 1, 200);
            _carryMax.Value = clamped;
            CommitChanges($"{actor} set CarryMax={clamped}");
            return $"Carga máxima por viaje fijada en {clamped}.";
        }

        internal string SetMinBatch(int amount, string actor)
        {
            int clamped = Mathf.Clamp(amount, 1, 100);
            _minBatch.Value = clamped;
            CommitChanges($"{actor} set MinBatch={clamped}");
            return $"Lote mínimo fijado en {clamped}.";
        }

        internal string SetWalkSpeed(float speed, string actor)
        {
            float clamped = Mathf.Clamp(speed, 0.5f, 15f);
            _walkSpeed.Value = clamped;
            CommitChanges($"{actor} set WalkSpeed={clamped:0.#}");
            return $"Velocidad del enano fijada en {clamped:0.#} m/s.";
        }

        internal string SetCollectOutput(bool collect, string actor)
        {
            _collectOutput.Value = collect;
            CommitChanges($"{actor} set CollectOutput={collect}");
            return collect ? "El enano recogerá los productos del suelo." : "El enano dejará los productos en el suelo.";
        }

        internal string SetAdminOnly(bool adminOnly, string actor)
        {
            _adminOnly.Value = adminOnly;
            CommitChanges($"{actor} set AdminOnly={adminOnly}");
            return adminOnly ? "Solo los administradores pueden cambiar al enano." : "Cualquier jugador conectado puede configurar al enano.";
        }

        private void CommitChanges(string logMessage)
        {
            Config.Save();
            _dwarf.ApplySettings(BuildSettings());
            if (!_enabled.Value) _dwarf.Dismiss();
            Logger.LogInfo(logMessage);
            BroadcastStateToSubscribers();
        }

        private void OnRpcRequestState(long sender)
        {
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return;
            _uiSubscribers.Add(sender);
            SendStateToPeer(sender);
        }

        private void OnRpcUpdateConfig(long sender, ZPackage pkg)
        {
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return;
            _uiSubscribers.Add(sender);

            if (!CanPeerEdit(sender))
            {
                SendNotifyToPeer(sender, "Solo los administradores del servidor pueden modificar la configuración.");
                SendStateToPeer(sender);
                return;
            }

            DwarfConfigSnapshot incoming = DwarfConfigSnapshot.Deserialize(pkg);
            if (incoming == null)
            {
                SendNotifyToPeer(sender, "Error: paquete de configuración incompatible.");
                return;
            }

            _enabled.Value = incoming.Enabled;
            _workRadius.Value = Mathf.Clamp(incoming.WorkRadius, 5f, 150f);
            _dropRadius.Value = Mathf.Clamp(incoming.DropRadius, 1f, 30f);
            _coalReserve.Value = Mathf.Clamp(incoming.CoalReserve, 0, 5000);
            _carryMax.Value = Mathf.Clamp(incoming.CarryMax, 1, 200);
            _minBatch.Value = Mathf.Clamp(incoming.MinBatch, 1, 100);
            _walkSpeed.Value = Mathf.Clamp(incoming.WalkSpeed, 0.5f, 15f);
            _collectOutput.Value = incoming.CollectOutput;
            _ignoredItems.Value = Aliases.FormatList(incoming.IgnoredItems);
            _ignoredStations.Value = Aliases.FormatList(incoming.IgnoredStations);
            _itemReserves.Value = Aliases.FormatReserves(incoming.ItemReserves);

            ZNetPeer peer = ZNet.instance.GetPeer(sender);
            string actor = peer != null && !string.IsNullOrWhiteSpace(peer.m_playerName) ? peer.m_playerName : $"peer:{sender}";
            CommitChanges($"{actor} updated dwarf config via UI");
            SendNotifyToPeer(sender, "Configuración guardada y aplicada en el servidor.");
        }

        private void OnRpcRunCommand(long sender, string argsText)
        {
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return;
            string reply = ChatCommands.Execute(sender, argsText);
            if (!string.IsNullOrEmpty(reply))
                ChatCommands.SendChatReply(sender, reply);
        }

        private void SendStateToPeer(long peerId)
        {
            if (ZRoutedRpc.instance == null || ZNet.instance == null || ZNet.instance.GetPeer(peerId) == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(peerId, RpcNames.SyncState, GetSnapshot(peerId).Serialize());
        }

        private void SendNotifyToPeer(long peerId, string text)
        {
            if (ZRoutedRpc.instance == null || ZNet.instance == null || ZNet.instance.GetPeer(peerId) == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(peerId, RpcNames.Notify, text);
        }

        private void BroadcastStateToSubscribers()
        {
            if (ZRoutedRpc.instance == null || ZNet.instance == null || _uiSubscribers.Count == 0) return;
            var disconnected = new List<long>();
            foreach (long peerId in _uiSubscribers)
            {
                if (ZNet.instance.GetPeer(peerId) == null)
                {
                    disconnected.Add(peerId);
                    continue;
                }
                SendStateToPeer(peerId);
            }
            foreach (long peerId in disconnected) _uiSubscribers.Remove(peerId);
        }

        private static void OnRpcSyncState(long sender, ZPackage pkg)
        {
            if (ClientUi.Instance != null) ClientUi.Instance.OnReceiveState(pkg);
        }

        private static void OnRpcNotify(long sender, string text)
        {
            if (ClientUi.Instance != null) ClientUi.Instance.OnReceiveNotify(text);
        }

        private static class Patches
        {
            // Every save, shutdown included, happens with the carried items back in a chest,
            // so a crash or removing the mod never costs more than nothing.
            [HarmonyPatch(typeof(ZDOMan), nameof(ZDOMan.PrepareSave))]
            [HarmonyPrefix]
            private static void StoreItemsBeforeSave()
            {
                if (Instance != null) Instance._dwarf.Checkpoint();
            }
        }
    }
}
