using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SmelterDwarf
{
    internal sealed class DwarfConfigSnapshot
    {
        public const int ProtocolVersion = 1;

        public bool Enabled = true;
        public float WorkRadius = 40f;
        public float DropRadius = 8f;
        public int CoalReserve = 40;
        public int CarryMax = 30;
        public int MinBatch = 3;
        public float WalkSpeed = 2.5f;
        public bool CollectOutput = true;
        public bool AdminOnly;
        public List<string> IgnoredItems = new List<string>();
        public List<string> IgnoredStations = new List<string>();
        public Dictionary<string, int> ItemReserves = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Server -> client metadata (not applied when sent back by client).
        public bool CanEdit = true;
        public string StatusText = "";
        public List<string> DiscoveredItems = new List<string>();
        public List<string> DiscoveredStations = new List<string>();

        public DwarfConfigSnapshot Clone()
        {
            return new DwarfConfigSnapshot
            {
                Enabled = Enabled,
                WorkRadius = WorkRadius,
                DropRadius = DropRadius,
                CoalReserve = CoalReserve,
                CarryMax = CarryMax,
                MinBatch = MinBatch,
                WalkSpeed = WalkSpeed,
                CollectOutput = CollectOutput,
                AdminOnly = AdminOnly,
                IgnoredItems = new List<string>(IgnoredItems),
                IgnoredStations = new List<string>(IgnoredStations),
                ItemReserves = new Dictionary<string, int>(ItemReserves, StringComparer.OrdinalIgnoreCase),
                CanEdit = CanEdit,
                StatusText = StatusText,
                DiscoveredItems = new List<string>(DiscoveredItems),
                DiscoveredStations = new List<string>(DiscoveredStations),
            };
        }

        public ZPackage Serialize()
        {
            var pkg = new ZPackage();
            pkg.Write(ProtocolVersion);
            pkg.Write(Enabled);
            pkg.Write(WorkRadius);
            pkg.Write(DropRadius);
            pkg.Write(CoalReserve);
            pkg.Write(CarryMax);
            pkg.Write(MinBatch);
            pkg.Write(WalkSpeed);
            pkg.Write(CollectOutput);
            pkg.Write(AdminOnly);
            WriteStringList(pkg, IgnoredItems);
            WriteStringList(pkg, IgnoredStations);
            pkg.Write(ItemReserves.Count);
            foreach (var kv in ItemReserves)
            {
                pkg.Write(kv.Key);
                pkg.Write(kv.Value);
            }
            pkg.Write(CanEdit);
            pkg.Write(StatusText ?? "");
            WriteStringList(pkg, DiscoveredItems);
            WriteStringList(pkg, DiscoveredStations);
            return pkg;
        }

        public static DwarfConfigSnapshot Deserialize(ZPackage pkg)
        {
            if (pkg == null) return null;
            int version = pkg.ReadInt();
            if (version != ProtocolVersion) return null;

            var snap = new DwarfConfigSnapshot
            {
                Enabled = pkg.ReadBool(),
                WorkRadius = pkg.ReadSingle(),
                DropRadius = pkg.ReadSingle(),
                CoalReserve = pkg.ReadInt(),
                CarryMax = pkg.ReadInt(),
                MinBatch = pkg.ReadInt(),
                WalkSpeed = pkg.ReadSingle(),
                CollectOutput = pkg.ReadBool(),
                AdminOnly = pkg.ReadBool(),
                IgnoredItems = ReadStringList(pkg),
                IgnoredStations = ReadStringList(pkg),
            };

            int reserveCount = pkg.ReadInt();
            for (int i = 0; i < reserveCount; i++)
            {
                string key = pkg.ReadString();
                int value = pkg.ReadInt();
                if (!string.IsNullOrWhiteSpace(key) && value > 0)
                    snap.ItemReserves[key.Trim()] = value;
            }

            snap.CanEdit = pkg.ReadBool();
            snap.StatusText = pkg.ReadString();
            snap.DiscoveredItems = ReadStringList(pkg);
            snap.DiscoveredStations = ReadStringList(pkg);
            return snap;
        }

        private static void WriteStringList(ZPackage pkg, List<string> list)
        {
            pkg.Write(list?.Count ?? 0);
            if (list == null) return;
            foreach (string s in list) pkg.Write(s ?? "");
        }

        private static List<string> ReadStringList(ZPackage pkg)
        {
            int count = pkg.ReadInt();
            var result = new List<string>(Math.Max(0, count));
            for (int i = 0; i < count; i++)
            {
                string s = pkg.ReadString();
                if (!string.IsNullOrWhiteSpace(s)) result.Add(s.Trim());
            }
            return result;
        }
    }

    internal sealed class NamedEntry
    {
        public readonly string Prefab;
        public readonly string Label;
        public readonly string[] Aliases;

        public NamedEntry(string prefab, string label, params string[] aliases)
        {
            Prefab = prefab;
            Label = label;
            Aliases = aliases;
        }
    }

    // Maps friendly Spanish/English names to Valheim prefab names and formats config strings.
    internal static class Aliases
    {
        public static readonly NamedEntry[] KnownItems =
        {
            new NamedEntry("Wood", "Madera", "wood", "madera"),
            new NamedEntry("FineWood", "Madera noble", "finewood", "maderanoble", "maderafina", "noble"),
            new NamedEntry("RoundLog", "Madera de núcleo", "roundlog", "corewood", "maderadenucleo", "maderanucleo", "tronco", "pino"),
            new NamedEntry("Blackwood", "Madera de fresno", "blackwood", "ashwood", "fresno", "maderafresno"),
            new NamedEntry("Flax", "Lino", "flax", "lino"),
            new NamedEntry("Barley", "Cebada", "barley", "cebada"),
            new NamedEntry("Coal", "Carbón", "coal", "carbon"),
            new NamedEntry("CopperOre", "Mena de cobre", "copperore", "copper", "cobre", "menacobre"),
            new NamedEntry("CopperScrap", "Chatarra de cobre", "copperscrap", "chatarracobre"),
            new NamedEntry("TinOre", "Mena de estaño", "tinore", "tin", "estano", "menaestano"),
            new NamedEntry("BronzeScrap", "Chatarra de bronce", "bronzescrap", "chatarrabronce"),
            new NamedEntry("IronScrap", "Chatarra de hierro", "ironscrap", "iron", "hierro", "chatarra", "chatarrahierro"),
            new NamedEntry("SilverOre", "Mena de plata", "silverore", "silver", "plata", "menaplata"),
            new NamedEntry("BlackMetalScrap", "Metal negro", "blackmetalscrap", "blackmetal", "metalnegro"),
            new NamedEntry("FlametalOre", "Flametal (clásico)", "flametalore", "flametalviejo"),
            new NamedEntry("FlametalOreNew", "Flametal", "flametalorenew", "flametal", "flametalnuevo"),
            new NamedEntry("Softtissue", "Tejido blando", "softtissue", "tejido", "tejidoblando"),
            new NamedEntry("Sap", "Savia", "sap", "savia"),
        };

        public static readonly NamedEntry[] KnownStations =
        {
            new NamedEntry("smelter", "Fundición", "smelter", "fundicion", "horno"),
            new NamedEntry("charcoal_kiln", "Carbonera", "charcoal_kiln", "charcoalkiln", "kiln", "carbonera"),
            new NamedEntry("blastfurnace", "Alto horno", "blastfurnace", "altohorno"),
            new NamedEntry("windmill", "Molino", "windmill", "molino"),
            new NamedEntry("piece_spinningwheel", "Rueca", "piece_spinningwheel", "spinningwheel", "rueca", "hiladora"),
            new NamedEntry("eitrrefinery", "Refinería de Eitr", "eitrrefinery", "refineria", "eitr"),
        };

        private static readonly Dictionary<string, string> ItemAliasMap = BuildMap(KnownItems);
        private static readonly Dictionary<string, string> StationAliasMap = BuildMap(KnownStations);
        private static readonly Dictionary<string, string> ItemLabelMap = KnownItems.ToDictionary(e => e.Prefab, e => e.Label, StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> StationLabelMap = KnownStations.ToDictionary(e => e.Prefab, e => e.Label, StringComparer.OrdinalIgnoreCase);

        private static Dictionary<string, string> BuildMap(NamedEntry[] entries)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                map[Normalize(entry.Prefab)] = entry.Prefab;
                map[Normalize(entry.Label)] = entry.Prefab;
                foreach (string alias in entry.Aliases)
                    map[Normalize(alias)] = entry.Prefab;
            }
            return map;
        }

        public static string Normalize(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string formD = raw.Trim().Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(formD.Length);
            foreach (char c in formD)
            {
                var cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark) continue;
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        public static bool TryResolveItem(string input, out string prefabName)
        {
            prefabName = null;
            string norm = Normalize(input);
            if (norm.Length == 0) return false;
            if (ItemAliasMap.TryGetValue(norm, out prefabName)) return true;

            if (ObjectDB.instance != null && ObjectDB.instance.m_items != null)
            {
                string trimmed = input.Trim();
                foreach (var go in ObjectDB.instance.m_items)
                {
                    if (go == null) continue;
                    if (string.Equals(go.name, trimmed, StringComparison.OrdinalIgnoreCase)
                        || Normalize(go.name) == norm)
                    {
                        prefabName = go.name;
                        return true;
                    }
                }
            }
            return false;
        }

        public static bool TryResolveStation(string input, out string prefabName)
        {
            prefabName = null;
            string norm = Normalize(input);
            if (norm.Length == 0) return false;
            if (StationAliasMap.TryGetValue(norm, out prefabName)) return true;

            if (ZNetScene.instance != null && ZNetScene.instance.m_prefabs != null)
            {
                string trimmed = input.Trim();
                foreach (var go in ZNetScene.instance.m_prefabs)
                {
                    if (go == null || go.GetComponent<Smelter>() == null) continue;
                    if (string.Equals(go.name, trimmed, StringComparison.OrdinalIgnoreCase)
                        || Normalize(go.name) == norm)
                    {
                        prefabName = go.name;
                        return true;
                    }
                }
            }
            return false;
        }

        public static string ItemDisplay(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return "";
            return ItemLabelMap.TryGetValue(prefabName, out string label)
                ? $"{label} ({prefabName})"
                : prefabName;
        }

        public static string StationDisplay(string prefabName)
        {
            if (string.IsNullOrEmpty(prefabName)) return "";
            return StationLabelMap.TryGetValue(prefabName, out string label)
                ? $"{label} ({prefabName})"
                : prefabName;
        }

        public static HashSet<string> ParseList(string raw)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return set;
            foreach (string part in raw.Split(','))
            {
                string trimmed = part.Trim();
                if (trimmed.Length > 0) set.Add(trimmed);
            }
            return set;
        }

        public static string FormatList(IEnumerable<string> items)
        {
            return string.Join(",", items.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase));
        }

        public static Dictionary<string, int> ParseReserves(string raw)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return map;
            foreach (string entry in raw.Split(','))
            {
                string trimmed = entry.Trim();
                if (trimmed.Length == 0) continue;
                int sep = trimmed.IndexOf(':');
                if (sep < 0) sep = trimmed.IndexOf('=');
                if (sep <= 0 || sep >= trimmed.Length - 1) continue;
                string name = trimmed.Substring(0, sep).Trim();
                string num = trimmed.Substring(sep + 1).Trim();
                if (name.Length > 0 && int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int amount) && amount > 0)
                    map[name] = amount;
            }
            return map;
        }

        public static string FormatReserves(IDictionary<string, int> reserves)
        {
            if (reserves == null || reserves.Count == 0) return "";
            return string.Join(",", reserves
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) && kv.Value > 0)
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key.Trim()}:{kv.Value}"));
        }
    }
}
