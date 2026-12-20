using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using Splatform;
using UnityEngine;

namespace SmelterDwarf
{
    // Server-side chat command handler. Intercepts "!enano ..." and "!dwarf ..." messages from
    // any connected client (vanilla or modded) via ZRoutedRpc.RouteRPC and replies privately
    // to that peer's in-game chat box.
    internal static class ChatCommands
    {
        private static readonly int SayHash = "Say".GetStableHashCode();
        private static readonly int ChatMessageHash = "ChatMessage".GetStableHashCode();

        [HarmonyPatch(typeof(ZRoutedRpc), nameof(ZRoutedRpc.RouteRPC))]
        [HarmonyPrefix]
        private static bool RouteRpcPrefix(ZRoutedRpc.RoutedRPCData rpcData)
        {
            if (ZNet.instance == null || !ZNet.instance.IsDedicated()) return true;
            if (Plugin.Instance == null || rpcData == null) return true;
            if (rpcData.m_senderPeerID == 0L || rpcData.m_parameters == null) return true;
            if (ZRoutedRpc.instance != null && rpcData.m_senderPeerID == ZRoutedRpc.instance.GetServerPeerID()) return true;

            if (rpcData.m_methodHash != SayHash && rpcData.m_methodHash != ChatMessageHash) return true;

            if (!TryExtractChatText(rpcData, out string text)) return true;
            if (!TryStripPrefix(text, out string argsText)) return true;

            string reply = Execute(rpcData.m_senderPeerID, argsText);
            if (!string.IsNullOrEmpty(reply))
                SendChatReply(rpcData.m_senderPeerID, reply);

            // Swallow the command so it does not spam public chat or world speech bubbles.
            return false;
        }

        private static bool TryExtractChatText(ZRoutedRpc.RoutedRPCData rpcData, out string text)
        {
            text = null;
            try
            {
                byte[] raw = rpcData.m_parameters.GetArray();
                if (raw == null || raw.Length == 0) return false;
                var pkg = new ZPackage(raw);

                if (rpcData.m_methodHash == ChatMessageHash)
                    pkg.ReadVector3();

                pkg.ReadInt(); // Talker.Type
                var user = new UserInfo();
                user.Deserialize(ref pkg);
                text = pkg.ReadString();
                return !string.IsNullOrEmpty(text);
            }
            catch
            {
                return false;
            }
        }

        public static bool TryStripPrefix(string raw, out string remainder)
        {
            remainder = "";
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            foreach (string prefix in new[] { "!enano", "!dwarf" })
            {
                if (!trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (trimmed.Length == prefix.Length)
                {
                    remainder = "";
                    return true;
                }
                if (char.IsWhiteSpace(trimmed[prefix.Length]))
                {
                    remainder = trimmed.Substring(prefix.Length).Trim();
                    return true;
                }
            }
            return false;
        }

        public static void SendChatReply(long peerId, string message)
        {
            if (ZNet.instance == null || ZRoutedRpc.instance == null || string.IsNullOrEmpty(message)) return;
            ZNetPeer peer = ZNet.instance.GetPeer(peerId);
            if (peer == null) return;

            var senderInfo = new UserInfo
            {
                Name = "Enano",
                UserId = PlatformUserID.None,
            };
            ZRoutedRpc.instance.InvokeRoutedRPC(
                peerId,
                "ChatMessage",
                peer.GetRefPos(),
                (int)Talker.Type.Normal,
                senderInfo,
                message);
        }

        public static string Execute(long senderPeerId, string argsText)
        {
            Plugin plugin = Plugin.Instance;
            if (plugin == null) return "SmelterDwarf no está inicializado.";

            string[] tokens = SplitTokens(argsText);
            if (tokens.Length == 0)
                return HelpText();

            string cmd = tokens[0].ToLowerInvariant();
            switch (cmd)
            {
                case "help":
                case "ayuda":
                case "?":
                    return HelpText();

                case "status":
                case "estado":
                    return FormatStatus(plugin);

                case "list":
                case "lista":
                    return FormatList(plugin);

                case "ui":
                case "menu":
                case "menú":
                    return "El menú gráfico requiere tener SmelterDwarf.dll instalado en tu cliente (tecla F7 o /enano). Sin él puedes configurarlo todo por chat con !enano help.";
            }

            if (!plugin.CanPeerEdit(senderPeerId))
                return "Solo los administradores del servidor pueden modificar la configuración del enano.";

            string actor = PeerLabel(senderPeerId);

            switch (cmd)
            {
                case "on":
                case "activar":
                case "enable":
                    return plugin.SetEnabled(true, actor);

                case "off":
                case "desactivar":
                case "disable":
                    return plugin.SetEnabled(false, actor);

                case "toggle":
                case "alternar":
                    return plugin.SetEnabled(!plugin.IsEnabled, actor);

                case "block":
                case "bloquear":
                case "ignorar":
                case "ignore":
                    return HandleBlock(plugin, tokens, block: true, actor);

                case "unblock":
                case "desbloquear":
                case "allow":
                case "permitir":
                    return HandleBlock(plugin, tokens, block: false, actor);

                case "min":
                case "reserva":
                case "keep":
                case "minimo":
                case "mínimo":
                    return HandleReserve(plugin, tokens, actor);

                case "set":
                case "config":
                    return HandleSet(plugin, senderPeerId, tokens, actor);

                default:
                    return $"Comando desconocido '{tokens[0]}'. Usa !enano help.";
            }
        }

        private static string HandleBlock(Plugin plugin, string[] tokens, bool block, string actor)
        {
            if (tokens.Length < 2)
                return block
                    ? "Uso: !enano block <material|estación> (ej: !enano block lino, !enano block cebada, !enano block molino)"
                    : "Uso: !enano unblock <material|estación> (ej: !enano unblock lino)";

            int start = 1;
            string explicitKind = null;
            string second = tokens[1].ToLowerInvariant();
            if (second == "item" || second == "material")
            {
                explicitKind = "item";
                start = 2;
            }
            else if (second == "station" || second == "estacion" || second == "estación")
            {
                explicitKind = "station";
                start = 2;
            }

            if (start >= tokens.Length)
                return "Indica el nombre del material o estación.";

            string rawTargets = string.Join(" ", tokens, start, tokens.Length - start);
            string[] parts = rawTargets.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var results = new List<string>();

            foreach (string rawPart in parts)
            {
                string target = rawPart.Trim();
                if (target.Length == 0) continue;

                if (explicitKind == "station")
                {
                    if (Aliases.TryResolveStation(target, out string st) || (!block && plugin.HasIgnoredStation(target, out st)))
                        results.Add(plugin.SetStationIgnored(st, block, actor));
                    else
                        results.Add($"Estación desconocida: '{target}'.");
                    continue;
                }

                if (explicitKind == "item")
                {
                    if (Aliases.TryResolveItem(target, out string it) || (!block && plugin.HasIgnoredItem(target, out it)))
                        results.Add(plugin.SetItemIgnored(it, block, actor));
                    else
                        results.Add($"Material desconocido: '{target}'.");
                    continue;
                }

                if (Aliases.TryResolveItem(target, out string itemPrefab))
                    results.Add(plugin.SetItemIgnored(itemPrefab, block, actor));
                else if (Aliases.TryResolveStation(target, out string stationPrefab))
                    results.Add(plugin.SetStationIgnored(stationPrefab, block, actor));
                else if (!block && plugin.HasIgnoredItem(target, out string existingItem))
                    results.Add(plugin.SetItemIgnored(existingItem, false, actor));
                else if (!block && plugin.HasIgnoredStation(target, out string existingStation))
                    results.Add(plugin.SetStationIgnored(existingStation, false, actor));
                else
                    results.Add($"No reconozco '{target}'. Usa !enano list para ver nombres válidos.");
            }

            return string.Join("\n", results);
        }

        private static string HandleReserve(Plugin plugin, string[] tokens, string actor)
        {
            if (tokens.Length == 1)
            {
                var snap = plugin.GetSnapshot(0L);
                if (snap.ItemReserves.Count == 0)
                    return "No hay reservas mínimas configuradas. Ejemplo: !enano min madera 100";
                string entries = string.Join(", ", snap.ItemReserves
                    .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(kv => $"{Aliases.ItemDisplay(kv.Key)} >= {kv.Value}"));
                return $"Reservas mínimas: {entries}";
            }

            if (tokens.Length < 3)
                return "Uso: !enano min <material> <cantidad> (0 para quitar). Ej: !enano min madera 100";

            if (!int.TryParse(tokens[tokens.Length - 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int amount) || amount < 0)
                return "La cantidad debe ser un número entero >= 0 (usa 0 para quitar la reserva).";

            string itemArg = string.Join(" ", tokens, 1, tokens.Length - 2);
            if (!Aliases.TryResolveItem(itemArg, out string prefab))
            {
                if (amount == 0 && plugin.HasItemReserve(itemArg, out string existing))
                    prefab = existing;
                else
                    return $"Material desconocido: '{itemArg}'. Usa !enano list para ver nombres válidos.";
            }

            return plugin.SetItemReserve(prefab, amount, actor);
        }

        private static string HandleSet(Plugin plugin, long senderPeerId, string[] tokens, string actor)
        {
            if (tokens.Length < 3)
                return "Uso: !enano set <radio|dropradio|carbon|carga|lote|velocidad|recoger> <valor>";

            string key = Aliases.Normalize(tokens[1]);
            string val = tokens[2].Trim();

            switch (key)
            {
                case "radio":
                case "workradius":
                case "rango":
                    if (!TryParseFloat(val, out float radius)) return "Valor inválido para radio (ej: 40).";
                    return plugin.SetWorkRadius(radius, actor);

                case "dropradio":
                case "dropradius":
                case "radiodrops":
                    if (!TryParseFloat(val, out float dropRadius)) return "Valor inválido para dropradio (ej: 8).";
                    return plugin.SetDropRadius(dropRadius, actor);

                case "carbon":
                case "coal":
                case "coalreserve":
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int coal)) return "Valor inválido para carbón (ej: 40).";
                    return plugin.SetCoalReserve(coal, actor);

                case "carga":
                case "carry":
                case "carrymax":
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int carry)) return "Valor inválido para carga (ej: 30).";
                    return plugin.SetCarryMax(carry, actor);

                case "lote":
                case "batch":
                case "minbatch":
                    if (!int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int batch)) return "Valor inválido para lote (ej: 3).";
                    return plugin.SetMinBatch(batch, actor);

                case "velocidad":
                case "speed":
                case "walkspeed":
                    if (!TryParseFloat(val, out float speed)) return "Valor inválido para velocidad (ej: 2.5).";
                    return plugin.SetWalkSpeed(speed, actor);

                case "recoger":
                case "collect":
                case "collectoutput":
                    if (!TryParseBool(val, out bool collect)) return "Valor inválido para recoger (usa on/off).";
                    return plugin.SetCollectOutput(collect, actor);

                case "adminonly":
                case "soloadmin":
                    if (!plugin.IsPeerAdmin(senderPeerId))
                        return "Solo un administrador del servidor puede cambiar AdminOnly.";
                    if (!TryParseBool(val, out bool adminOnly)) return "Valor inválido para adminonly (usa on/off).";
                    return plugin.SetAdminOnly(adminOnly, actor);

                default:
                    return $"Parámetro desconocido '{tokens[1]}'. Opciones: radio, dropradio, carbon, carga, lote, velocidad, recoger.";
            }
        }

        private static string FormatStatus(Plugin plugin)
        {
            var snap = plugin.GetSnapshot(0L);
            string blockedItems = snap.IgnoredItems.Count > 0 ? string.Join(", ", snap.IgnoredItems) : "ninguno";
            string blockedStations = snap.IgnoredStations.Count > 0 ? string.Join(", ", snap.IgnoredStations) : "ninguna";
            string reserves = snap.ItemReserves.Count > 0
                ? string.Join(", ", snap.ItemReserves.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"))
                : "ninguna";

            return $"Enano: {(snap.Enabled ? "ACTIVO" : "DESACTIVADO")} ({snap.StatusText})\n"
                 + $"Radio: {snap.WorkRadius:0.#}m | Drops: {snap.DropRadius:0.#}m | Carbón obj.: {snap.CoalReserve} | Carga: {snap.CarryMax} | Lote: {snap.MinBatch}\n"
                 + $"Bloqueados: {blockedItems} | Estaciones bloq.: {blockedStations}\n"
                 + $"Mínimos en cofres: {reserves}";
        }

        private static string FormatList(Plugin plugin)
        {
            var snap = plugin.GetSnapshot(0L);
            var blockedItems = new HashSet<string>(snap.IgnoredItems, StringComparer.OrdinalIgnoreCase);
            var blockedStations = new HashSet<string>(snap.IgnoredStations, StringComparer.OrdinalIgnoreCase);

            var itemParts = new List<string>();
            foreach (var entry in Aliases.KnownItems)
            {
                string tag = "";
                if (blockedItems.Contains(entry.Prefab)) tag += "[BLOQ]";
                if (snap.ItemReserves.TryGetValue(entry.Prefab, out int min) && min > 0) tag += $"[min:{min}]";
                itemParts.Add($"{entry.Label}({entry.Prefab}){tag}");
            }

            var stationParts = new List<string>();
            foreach (var entry in Aliases.KnownStations)
            {
                string tag = blockedStations.Contains(entry.Prefab) ? "[BLOQ]" : "";
                stationParts.Add($"{entry.Label}({entry.Prefab}){tag}");
            }

            return "Materiales: " + string.Join(", ", itemParts) + "\nEstaciones: " + string.Join(", ", stationParts);
        }

        private static string HelpText()
        {
            return "Comandos del Enano (!enano o !dwarf):\n"
                 + "  !enano on | off | toggle | status | list\n"
                 + "  !enano block <material|estación>  (ej: !enano block lino, cebada)\n"
                 + "  !enano unblock <material|estación>\n"
                 + "  !enano min <material> <cantidad>  (ej: !enano min madera 100; 0 quita)\n"
                 + "  !enano set <radio|dropradio|carbon|carga|lote|velocidad|recoger> <valor>\n"
                 + "  !enano ui  (abre el menú si tienes el mod en cliente; también tecla F7)";
        }

        private static string PeerLabel(long peerId)
        {
            ZNetPeer peer = ZNet.instance != null ? ZNet.instance.GetPeer(peerId) : null;
            return peer != null && !string.IsNullOrWhiteSpace(peer.m_playerName) ? peer.m_playerName : $"peer:{peerId}";
        }

        private static string[] SplitTokens(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
            return text.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool TryParseFloat(string s, out float value)
        {
            s = s.Replace(',', '.');
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static bool TryParseBool(string s, out bool value)
        {
            switch (s.ToLowerInvariant())
            {
                case "on":
                case "true":
                case "1":
                case "si":
                case "sí":
                case "yes":
                    value = true;
                    return true;
                case "off":
                case "false":
                case "0":
                case "no":
                    value = false;
                    return true;
                default:
                    value = false;
                    return false;
            }
        }
    }
}
