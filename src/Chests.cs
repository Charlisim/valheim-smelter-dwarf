using System.Collections.Generic;

namespace SmelterDwarf
{
    internal sealed class ChestView
    {
        public ZDO Zdo;
        public Inventory Items;
        public uint Revision;
        // False when the server could not decode every item (a mod item it does not know).
        // Writing such a chest back would delete those items, so it is never written.
        public bool Writable;
    }

    // Chests live on clients; the server only holds their serialized contents. This reads and
    // rewrites that blob. A client reloads its chest when the data revision changes.
    internal sealed class Chests
    {
        private readonly Dictionary<ZDOID, ChestView> _cache = new Dictionary<ZDOID, ChestView>();

        public ChestView Read(ZDO zdo, ChestInfo info)
        {
            if (_cache.TryGetValue(zdo.m_uid, out var view) && view.Zdo == zdo && view.Revision == zdo.DataRevision)
                return view;

            view = new ChestView
            {
                Zdo = zdo,
                Revision = zdo.DataRevision,
                Items = new Inventory("chest", null, info.Width, info.Height),
                Writable = true,
            };
            var bytes = zdo.GetByteArray(ZDOVars.s_items);
            if (bytes != null && bytes.Length > 0)
            {
                var header = new ZPackage(bytes);
                header.ReadInt();
                int stored = header.ReadUShort();
                view.Items.Load(new ZPackage(bytes));
                view.Writable = view.Items.GetAllItems().Count == stored;
            }
            _cache[zdo.m_uid] = view;
            return view;
        }

        public static bool InUse(ZDO zdo)
        {
            return zdo.GetInt(ZDOVars.s_inUse) == 1;
        }

        public int Take(ChestView chest, ItemRef item, int amount)
        {
            if (!chest.Writable || InUse(chest.Zdo)) return 0;
            int taken = System.Math.Min(amount, chest.Items.CountItems(item.SharedName));
            if (taken <= 0) return 0;
            chest.Items.RemoveItem(item.SharedName, taken);
            Write(chest);
            return taken;
        }

        public bool Put(ChestView chest, ItemRef item, int amount)
        {
            if (!chest.Writable || InUse(chest.Zdo)) return false;
            if (!chest.Items.CanAddItem(item.Prefab, amount)) return false;
            if (!chest.Items.AddItem(item.Prefab, amount)) return false;
            Write(chest);
            return true;
        }

        private static void Write(ChestView chest)
        {
            var pkg = new ZPackage();
            chest.Items.Save(pkg);
            chest.Zdo.Set(ZDOVars.s_items, pkg.GetArray());
            chest.Revision = chest.Zdo.DataRevision;
        }

        public void Forget()
        {
            _cache.Clear();
        }
    }
}
