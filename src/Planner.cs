using System.Collections.Generic;
using UnityEngine;

namespace SmelterDwarf
{
    internal sealed class StationView
    {
        public ZDO Zdo;
        public StationInfo Info;

        public int Queued => Zdo.GetInt(ZDOVars.s_queued);
        public float Fuel => Zdo.GetFloat(ZDOVars.s_fuel);
        public int OreSpace => Info.MaxOre - Queued;
        // The game refuses fuel above max - 1, so a part-burnt unit does not count as room.
        public int FuelSpace => Info.MaxFuel > 0 ? Mathf.FloorToInt(Info.MaxFuel - Fuel) : 0;
    }

    internal sealed class Job
    {
        public ZDOID Chest;
        public ZDOID Station;
        public StationInfo Info;
        public ItemRef Item;
        public bool IsFuel;
        public int Amount;
    }

    internal sealed class Rules
    {
        public int CarryMax;
        public int MinBatch;
        public int CoalReserve;
        public HashSet<string> IgnoredItems;
        public HashSet<string> IgnoredStations;
    }

    internal static class Planner
    {
        private const string Coal = "Coal";

        // One trip for the nearest station that needs something a chest can supply.
        public static Job Pick(Vector3 from, List<StationView> stations, List<ChestView> chests, Rules rules)
        {
            var coal = ItemRef.From(ObjectDB.instance.GetItemPrefab(Coal)?.GetComponent<ItemDrop>());
            int coalStored = coal != null ? Count(chests, coal.SharedName) : 0;
            stations.Sort((a, b) => Utils.DistanceSqr(from, a.Zdo.GetPosition()).CompareTo(Utils.DistanceSqr(from, b.Zdo.GetPosition())));

            foreach (var station in stations)
            {
                if (rules.IgnoredStations.Contains(station.Info.PrefabName)) continue;

                Job ore = OreJob(station, chests, rules, coalStored);
                Job fuel = (station.Queued > 0 || ore != null) ? FuelJob(station, chests, rules) : null;
                if (ore == null && fuel == null) continue;
                if (ore == null) return fuel;
                if (fuel == null) return ore;

                float fuelFill = station.Fuel / station.Info.MaxFuel;
                float oreFill = (float)station.Queued / station.Info.MaxOre;
                return fuelFill <= oreFill ? fuel : ore;
            }
            return null;
        }

        private static Job OreJob(StationView station, List<ChestView> chests, Rules rules, int coalStored)
        {
            int space = station.OreSpace;
            if (!WorthATrip(space, station.Queued == 0, station.Info.MaxOre, rules)) return null;

            foreach (var conversion in station.Info.Conversions)
            {
                if (rules.IgnoredItems.Contains(conversion.Input.PrefabName)) continue;
                // Burning wood into coal is only worth it while coal is short.
                if (conversion.OutputPrefabName == Coal && coalStored >= rules.CoalReserve) continue;
                Job job = Supply(station, conversion.Input, false, space, chests, rules);
                if (job != null) return job;
            }
            return null;
        }

        private static Job FuelJob(StationView station, List<ChestView> chests, Rules rules)
        {
            if (station.Info.Fuel == null) return null;
            int space = station.FuelSpace;
            if (!WorthATrip(space, station.Fuel < 1f, station.Info.MaxFuel, rules)) return null;
            return Supply(station, station.Info.Fuel, true, space, chests, rules);
        }

        // Stations burn slowly; without a minimum batch the dwarf would run for one coal at a time.
        private static bool WorthATrip(int space, bool empty, int max, Rules rules)
        {
            if (space <= 0) return false;
            return empty || space >= Mathf.Min(rules.MinBatch, max);
        }

        private static Job Supply(StationView station, ItemRef item, bool isFuel, int space, List<ChestView> chests, Rules rules)
        {
            ChestView best = null;
            float bestDist = float.MaxValue;
            foreach (var chest in chests)
            {
                if (!chest.Writable || Chests.InUse(chest.Zdo)) continue;
                if (chest.Items.CountItems(item.SharedName) <= 0) continue;
                float dist = Utils.DistanceSqr(station.Zdo.GetPosition(), chest.Zdo.GetPosition());
                if (dist < bestDist)
                {
                    best = chest;
                    bestDist = dist;
                }
            }
            if (best == null) return null;
            return new Job
            {
                Chest = best.Zdo.m_uid,
                Station = station.Zdo.m_uid,
                Info = station.Info,
                Item = item,
                IsFuel = isFuel,
                Amount = Mathf.Min(space, rules.CarryMax, best.Items.CountItems(item.SharedName)),
            };
        }

        private static int Count(List<ChestView> chests, string sharedName)
        {
            int total = 0;
            foreach (var chest in chests) total += chest.Items.CountItems(sharedName);
            return total;
        }
    }
}
