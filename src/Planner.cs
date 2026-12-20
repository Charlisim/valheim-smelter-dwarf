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

    // A product lying on the ground next to the station that made it.
    internal sealed class DropView
    {
        public ZDO Zdo;
        public ItemRef Item;
        public int Stack;
        public StationView Maker;
    }

    internal enum StopKind { TakePile, TakeChest, Deliver, Store }

    internal sealed class Stop
    {
        public StopKind Kind;
        // The station whose product is picked up, the chest, or the station fed.
        public ZDOID Target;
        public StationInfo Info;
        public bool IsFuel;
        public int Amount;
    }

    // One outing with a single kind of item: pick it up wherever it is, hand it to every
    // station that wants it, and put the rest away.
    internal sealed class Trip
    {
        public ItemRef Item;
        public readonly List<Stop> Stops = new List<Stop>();
    }

    internal sealed class Rules
    {
        public int CarryMax;
        public int MinBatch;
        public int CoalReserve;
        public HashSet<string> IgnoredItems;
        public HashSet<string> IgnoredStations;
        public Dictionary<string, int> ItemReserves;

        public int ReserveFor(string prefabName)
        {
            if (ItemReserves == null || string.IsNullOrEmpty(prefabName)) return 0;
            return ItemReserves.TryGetValue(prefabName, out int min) && min > 0 ? min : 0;
        }
    }

    internal static class Planner
    {
        private const string Coal = "Coal";

        private sealed class Need
        {
            public StationView Station;
            public bool IsFuel;
            public int Amount;
            // The station is stopped for lack of this item.
            public bool Starved;
        }

        private sealed class Demand
        {
            public ItemRef Item;
            public readonly List<Need> Needs = new List<Need>();
            public int Total;
            public bool Starved;
        }

        public static Trip Plan(Vector3 from, List<StationView> stations, List<ChestView> chests, List<DropView> drops, Rules rules)
        {
            // A stopped station comes first. After that, clearing a finished pile off the ground
            // goes before topping up stations that are still running.
            Trip urgent = Supply(from, stations, chests, drops, rules, true);
            if (urgent != null) return urgent;
            Trip topUp = Supply(from, stations, chests, drops, rules, false);
            return Tidy(from, drops, rules, topUp?.Item) ?? topUp;
        }

        // Feeds stations with the item most wanted overall, among those a stopped station waits
        // for or among the rest. The amount covers every station that wants it, in one trip.
        private static Trip Supply(Vector3 from, List<StationView> stations, List<ChestView> chests, List<DropView> drops, Rules rules, bool starved)
        {
            var demands = new Dictionary<string, Demand>();
            var coal = ItemRef.From(ObjectDB.instance.GetItemPrefab(Coal)?.GetComponent<ItemDrop>());
            int coalAround = coal != null ? TotalStock(coal, chests, drops) : 0;

            foreach (var station in stations)
            {
                if (rules.IgnoredStations.Contains(station.Info.PrefabName)) continue;

                bool oreComing = false;
                if (station.OreSpace > 0)
                {
                    foreach (var conversion in station.Info.Conversions)
                    {
                        if (rules.IgnoredItems.Contains(conversion.Input.PrefabName)) continue;
                        // Burning wood into coal is only worth it while coal is short.
                        if (conversion.Output?.PrefabName == Coal && coalAround >= rules.CoalReserve) continue;
                        if (Available(conversion.Input, chests, drops, rules) <= 0) continue;
                        Add(demands, conversion.Input, new Need { Station = station, Amount = station.OreSpace, Starved = station.Queued == 0 });
                        oreComing = true;
                        break;
                    }
                }

                ItemRef fuel = station.Info.Fuel;
                if (fuel != null && !rules.IgnoredItems.Contains(fuel.PrefabName) && station.FuelSpace > 0 && (station.Queued > 0 || oreComing) && Available(fuel, chests, drops, rules) > 0)
                    Add(demands, fuel, new Need { Station = station, IsFuel = true, Amount = station.FuelSpace, Starved = station.Fuel < 1f });
            }

            Demand best = null;
            foreach (var demand in demands.Values)
            {
                if (demand.Starved != starved) continue;
                // Stations burn slowly and kilns give one coal at a time; a trip for a single
                // unit would never end.
                if (!starved && Mathf.Min(demand.Total, Available(demand.Item, chests, drops, rules)) < rules.MinBatch) continue;
                if (best == null || demand.Total > best.Total) best = demand;
            }
            if (best == null) return null;

            var trip = new Trip { Item = best.Item };
            int want = Mathf.Min(best.Total, rules.CarryMax);
            Vector3 at = from;
            int got = TakePiles(trip, best.Item, drops, want, ref at);
            got += TakeChests(trip, best.Item, chests, want - got, rules, ref at);
            if (got == 0) return null;

            Deliveries(trip, best.Needs, got, at);
            return trip;
        }

        // Product nobody is waiting for goes to a chest once it is a batch or its station is done.
        // A pile of the item the next top-up will use is left for that trip to take directly.
        private static Trip Tidy(Vector3 from, List<DropView> drops, Rules rules, ItemRef reserved)
        {
            DropView first = null;
            float bestDist = float.MaxValue;
            foreach (var drop in drops)
            {
                if (reserved != null && drop.Item.PrefabName == reserved.PrefabName) continue;
                if (drop.Maker.Queued > 0 && PileSize(drop, drops) < rules.MinBatch) continue;
                float dist = Utils.DistanceSqr(from, drop.Zdo.GetPosition());
                if (dist >= bestDist) continue;
                first = drop;
                bestDist = dist;
            }
            if (first == null) return null;

            var trip = new Trip { Item = first.Item };
            Vector3 at = from;
            TakePiles(trip, first.Item, drops, rules.CarryMax, ref at);
            return trip;
        }

        public static bool SamePile(DropView drop, ZDOID maker, ItemRef item)
        {
            return drop.Maker.Zdo.m_uid == maker && drop.Item.PrefabName == item.PrefabName;
        }

        private static void Add(Dictionary<string, Demand> demands, ItemRef item, Need need)
        {
            if (!demands.TryGetValue(item.PrefabName, out var demand))
                demands[item.PrefabName] = demand = new Demand { Item = item };
            demand.Needs.Add(need);
            demand.Total += need.Amount;
            demand.Starved |= need.Starved;
        }

        private static int ChestStock(ItemRef item, List<ChestView> chests)
        {
            int total = 0;
            foreach (var chest in chests)
                if (Usable(chest)) total += chest.Items.CountItems(item.SharedName);
            return total;
        }

        private static int DropStock(ItemRef item, List<DropView> drops)
        {
            int total = 0;
            foreach (var drop in drops)
                if (drop.Item.PrefabName == item.PrefabName) total += drop.Stack;
            return total;
        }

        private static int TotalStock(ItemRef item, List<ChestView> chests, List<DropView> drops)
        {
            return ChestStock(item, chests) + DropStock(item, drops);
        }

        private static int Available(ItemRef item, List<ChestView> chests, List<DropView> drops, Rules rules)
        {
            int spareInChests = Mathf.Max(0, ChestStock(item, chests) - rules.ReserveFor(item.PrefabName));
            return DropStock(item, drops) + spareInChests;
        }

        private static bool Usable(ChestView chest)
        {
            return chest.Writable && !Chests.InUse(chest.Zdo);
        }

        private static int PileSize(DropView drop, List<DropView> drops)
        {
            int total = 0;
            foreach (var other in drops)
                if (SamePile(other, drop.Maker.Zdo.m_uid, drop.Item)) total += other.Stack;
            return total;
        }

        // What a station just made comes before what sits in a chest. Piles are taken whole,
        // nearest first, until the amount is covered.
        private static int TakePiles(Trip trip, ItemRef item, List<DropView> drops, int want, ref Vector3 at)
        {
            var taken = new HashSet<ZDOID>();
            int got = 0;
            while (got < want)
            {
                DropView next = null;
                float bestDist = float.MaxValue;
                foreach (var drop in drops)
                {
                    if (drop.Item.PrefabName != item.PrefabName || taken.Contains(drop.Maker.Zdo.m_uid)) continue;
                    float dist = Utils.DistanceSqr(at, drop.Zdo.GetPosition());
                    if (dist >= bestDist) continue;
                    next = drop;
                    bestDist = dist;
                }
                if (next == null) break;
                taken.Add(next.Maker.Zdo.m_uid);
                trip.Stops.Add(new Stop { Kind = StopKind.TakePile, Target = next.Maker.Zdo.m_uid });
                got += PileSize(next, drops);
                at = next.Zdo.GetPosition();
            }
            return got;
        }

        private static int TakeChests(Trip trip, ItemRef item, List<ChestView> chests, int want, Rules rules, ref Vector3 at)
        {
            int spare = Mathf.Max(0, ChestStock(item, chests) - rules.ReserveFor(item.PrefabName));
            want = Mathf.Min(want, spare);
            if (want <= 0) return 0;

            var visited = new HashSet<ZDOID>();
            int got = 0;
            while (got < want)
            {
                ChestView next = null;
                float bestDist = float.MaxValue;
                foreach (var chest in chests)
                {
                    if (!Usable(chest) || visited.Contains(chest.Zdo.m_uid) || chest.Items.CountItems(item.SharedName) <= 0) continue;
                    float dist = Utils.DistanceSqr(at, chest.Zdo.GetPosition());
                    if (dist >= bestDist) continue;
                    next = chest;
                    bestDist = dist;
                }
                if (next == null) break;
                visited.Add(next.Zdo.m_uid);
                int take = Mathf.Min(want - got, next.Items.CountItems(item.SharedName));
                trip.Stops.Add(new Stop { Kind = StopKind.TakeChest, Target = next.Zdo.m_uid, Amount = take });
                got += take;
                at = next.Zdo.GetPosition();
            }
            return got;
        }

        // Stopped stations are served first, then whichever is nearest to the last stop.
        private static void Deliveries(Trip trip, List<Need> needs, int carried, Vector3 at)
        {
            var pending = new List<Need>(needs);
            while (carried > 0 && pending.Count > 0)
            {
                Need next = null;
                float bestDist = float.MaxValue;
                foreach (var need in pending)
                {
                    float dist = Utils.DistanceSqr(at, need.Station.Zdo.GetPosition());
                    bool better = next == null
                        || (need.Starved && !next.Starved)
                        || (need.Starved == next.Starved && dist < bestDist);
                    if (!better) continue;
                    next = need;
                    bestDist = dist;
                }
                pending.Remove(next);
                int give = Mathf.Min(next.Amount, carried);
                trip.Stops.Add(new Stop
                {
                    Kind = StopKind.Deliver,
                    Target = next.Station.Zdo.m_uid,
                    Info = next.Station.Info,
                    IsFuel = next.IsFuel,
                    Amount = give,
                });
                carried -= give;
                at = next.Station.Zdo.GetPosition();
            }
        }
    }
}
