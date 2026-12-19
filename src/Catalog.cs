using System.Collections.Generic;
using UnityEngine;

namespace SmelterDwarf
{
    internal sealed class ItemRef
    {
        public GameObject Prefab;
        public string PrefabName;
        public string SharedName;

        public static ItemRef From(ItemDrop drop)
        {
            if (drop == null) return null;
            return new ItemRef
            {
                Prefab = drop.gameObject,
                PrefabName = drop.gameObject.name,
                SharedName = drop.m_itemData.m_shared.m_name,
            };
        }
    }

    internal sealed class Conversion
    {
        public ItemRef Input;
        public string OutputPrefabName;
    }

    internal sealed class StationInfo
    {
        public string PrefabName;
        public ItemRef Fuel;
        public int MaxFuel;
        public int MaxOre;
        public readonly List<Conversion> Conversions = new List<Conversion>();
    }

    internal sealed class ChestInfo
    {
        public int Width;
        public int Height;
    }

    // What each prefab means to the dwarf, read once from the server's own prefabs so that
    // any station built on the Smelter component (kiln, blast furnace, windmill...) works.
    internal sealed class Catalog
    {
        private readonly Dictionary<int, StationInfo> _stations = new Dictionary<int, StationInfo>();
        private readonly Dictionary<int, ChestInfo> _chests = new Dictionary<int, ChestInfo>();

        public StationInfo Station(int prefabHash)
        {
            if (_stations.TryGetValue(prefabHash, out var info)) return info;
            info = ReadStation(ZNetScene.instance.GetPrefab(prefabHash));
            _stations[prefabHash] = info;
            return info;
        }

        public ChestInfo Chest(int prefabHash)
        {
            if (_chests.TryGetValue(prefabHash, out var info)) return info;
            info = ReadChest(ZNetScene.instance.GetPrefab(prefabHash));
            _chests[prefabHash] = info;
            return info;
        }

        private static StationInfo ReadStation(GameObject prefab)
        {
            var smelter = prefab != null ? prefab.GetComponent<Smelter>() : null;
            if (smelter == null) return null;
            var info = new StationInfo
            {
                PrefabName = prefab.name,
                Fuel = smelter.m_maxFuel > 0 ? ItemRef.From(smelter.m_fuelItem) : null,
                MaxFuel = smelter.m_fuelItem != null ? smelter.m_maxFuel : 0,
                MaxOre = smelter.m_maxOre,
            };
            foreach (var c in smelter.m_conversion)
            {
                var input = ItemRef.From(c.m_from);
                if (input == null) continue;
                info.Conversions.Add(new Conversion
                {
                    Input = input,
                    OutputPrefabName = c.m_to != null ? c.m_to.gameObject.name : "",
                });
            }
            return info.Conversions.Count > 0 ? info : null;
        }

        // Only public chests a player built: world loot chests have no Piece, and private
        // chests belong to one player.
        private static ChestInfo ReadChest(GameObject prefab)
        {
            var container = prefab != null ? prefab.GetComponent<Container>() : null;
            if (container == null || prefab.GetComponent<Piece>() == null) return null;
            if (container.m_privacy != Container.PrivacySetting.Public) return null;
            return new ChestInfo { Width = container.m_width, Height = container.m_height };
        }
    }
}
