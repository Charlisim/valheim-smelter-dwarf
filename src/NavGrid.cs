using System.Collections.Generic;
using UnityEngine;

namespace SmelterDwarf
{
    // The solid shape of a prefab as boxes in its own space, read from the prefab's colliders.
    internal sealed class Footprint
    {
        public readonly List<Bounds> Boxes = new List<Bounds>();
        public bool IsDoor;
    }

    internal sealed class Footprints
    {
        private static readonly HashSet<string> SolidLayers = new HashSet<string>
        {
            "Default", "static_solid", "Default_small", "piece", "vehicle",
        };

        private readonly Dictionary<int, Footprint> _cache = new Dictionary<int, Footprint>();

        public Footprint Get(int prefabHash)
        {
            if (_cache.TryGetValue(prefabHash, out var footprint)) return footprint;
            footprint = Read(ZNetScene.instance.GetPrefab(prefabHash));
            _cache[prefabHash] = footprint;
            return footprint;
        }

        // Creatures and loose items move or can be walked over, so they are not obstacles.
        private static Footprint Read(GameObject prefab)
        {
            if (prefab == null || prefab.GetComponent<Character>() != null || prefab.GetComponent<ItemDrop>() != null) return null;
            var footprint = new Footprint { IsDoor = prefab.GetComponentInChildren<Door>(true) != null };
            Transform root = prefab.transform;
            foreach (Collider collider in prefab.GetComponentsInChildren<Collider>(true))
            {
                if (collider.isTrigger || !collider.enabled || !ActiveUnder(collider.transform, root)) continue;
                if (!SolidLayers.Contains(LayerMask.LayerToName(collider.gameObject.layer))) continue;
                if (!LocalBox(collider, out Bounds local)) continue;

                var box = new Bounds(root.InverseTransformPoint(collider.transform.TransformPoint(local.center)), Vector3.zero);
                for (int i = 0; i < 8; i++)
                {
                    var corner = local.center + Vector3.Scale(local.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    box.Encapsulate(root.InverseTransformPoint(collider.transform.TransformPoint(corner)));
                }
                footprint.Boxes.Add(box);
            }
            return footprint.Boxes.Count > 0 ? footprint : null;
        }

        private static bool ActiveUnder(Transform t, Transform root)
        {
            for (; t != null && t != root; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private static bool LocalBox(Collider collider, out Bounds box)
        {
            switch (collider)
            {
                case BoxCollider b:
                    box = new Bounds(b.center, b.size);
                    return true;
                case SphereCollider s:
                    box = new Bounds(s.center, Vector3.one * (s.radius * 2f));
                    return true;
                case CapsuleCollider c:
                    Vector3 size = Vector3.one * (c.radius * 2f);
                    size[c.direction] = Mathf.Max(c.height, c.radius * 2f);
                    box = new Bounds(c.center, size);
                    return true;
                case MeshCollider m when m.sharedMesh != null:
                    box = m.sharedMesh.bounds;
                    return true;
                default:
                    box = default;
                    return false;
            }
        }
    }

    // A flat map of where the dwarf cannot stand, drawn from the pieces the server knows about.
    // The server has no physics, but it knows every object's prefab, position and rotation.
    internal sealed class NavGrid
    {
        private const float Cell = 0.5f;
        private const float BodyRadius = 0.3f;

        private int _size;
        private Vector3 _origin;
        private bool[] _blocked;
        private int[] _door;
        private readonly List<ZDO> _doors = new List<ZDO>();

        // Only what overlaps the band between yMin and yMax is an obstacle, so the floor under
        // him and the roof above him are not.
        public void Build(Vector3 center, float radius, float yMin, float yMax, List<ZDO> objects, Footprints footprints, ZDOID self)
        {
            _size = Mathf.CeilToInt(radius * 2f / Cell);
            _origin = new Vector3(center.x - radius, 0f, center.z - radius);
            if (_blocked == null || _blocked.Length != _size * _size)
            {
                _blocked = new bool[_size * _size];
                _door = new int[_size * _size];
            }
            System.Array.Clear(_blocked, 0, _blocked.Length);
            for (int i = 0; i < _door.Length; i++) _door[i] = -1;
            _doors.Clear();

            float midY = (yMin + yMax) * 0.5f;
            float halfBand = (yMax - yMin) * 0.5f;
            foreach (ZDO zdo in objects)
            {
                if (zdo.m_uid == self) continue;
                Footprint footprint = footprints.Get(zdo.GetPrefab());
                if (footprint == null) continue;

                Vector3 pos = zdo.GetPosition();
                Quaternion rot = zdo.GetRotation();
                Quaternion inverse = Quaternion.Inverse(rot);
                Vector3 scale = Scale(zdo);
                int doorIndex = -1;
                if (footprint.IsDoor)
                {
                    doorIndex = _doors.Count;
                    _doors.Add(zdo);
                }

                foreach (Bounds box in footprint.Boxes)
                {
                    Vector3 ext = Vector3.Scale(box.extents, scale);
                    Vector3 mid = Vector3.Scale(box.center, scale);
                    float reach = ext.magnitude + BodyRadius;
                    Vector3 world = pos + rot * mid;
                    if (world.y - reach > yMax || world.y + reach < yMin) continue;

                    int x0 = Mathf.Max(0, CellX(world.x - reach)), x1 = Mathf.Min(_size - 1, CellX(world.x + reach));
                    int z0 = Mathf.Max(0, CellZ(world.z - reach)), z1 = Mathf.Min(_size - 1, CellZ(world.z + reach));
                    for (int z = z0; z <= z1; z++)
                    {
                        for (int x = x0; x <= x1; x++)
                        {
                            Vector3 local = inverse * (Center(x, z, midY) - pos) - mid;
                            if (Mathf.Abs(local.x) > ext.x + BodyRadius || Mathf.Abs(local.z) > ext.z + BodyRadius) continue;
                            if (Mathf.Abs(local.y) > ext.y + halfBand) continue;
                            if (doorIndex >= 0) _door[z * _size + x] = doorIndex;
                            else _blocked[z * _size + x] = true;
                        }
                    }
                }
            }
        }

        // The shortest way to any free spot within reach of the goal, as a few straight legs.
        // Null when the goal is off the map or walled in.
        public List<Vector3> FindPath(Vector3 from, Vector3 goal, float reach, List<ZDO> doorsOnTheWay)
        {
            int sx = CellX(from.x), sz = CellZ(from.z);
            if (!Inside(sx, sz) || !Inside(CellX(goal.x), CellZ(goal.z))) return null;
            // He may be standing against something; where he already is counts as free.
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                    if (Inside(sx + dx, sz + dz)) _blocked[(sz + dz) * _size + sx + dx] = false;

            int start = sz * _size + sx;
            var cost = new float[_blocked.Length];
            var cameFrom = new int[_blocked.Length];
            var done = new bool[_blocked.Length];
            for (int i = 0; i < cost.Length; i++) cost[i] = float.MaxValue;
            var open = new Heap();
            cost[start] = 0f;
            cameFrom[start] = -1;
            open.Push(start, 0f);

            float reachSqr = reach * reach;
            int end = -1;
            while (open.Count > 0)
            {
                int current = open.Pop();
                if (done[current]) continue;
                done[current] = true;
                int cx = current % _size, cz = current / _size;
                if (Utils.DistanceSqr(Center(cx, cz, goal.y), goal) <= reachSqr)
                {
                    end = current;
                    break;
                }
                for (int dz = -1; dz <= 1; dz++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int nx = cx + dx, nz = cz + dz;
                        if (!Inside(nx, nz)) continue;
                        int next = nz * _size + nx;
                        if (_blocked[next] || done[next]) continue;
                        // No squeezing diagonally between two blocked corners.
                        if (dx != 0 && dz != 0 && (_blocked[cz * _size + nx] || _blocked[nz * _size + cx])) continue;
                        float step = (dx != 0 && dz != 0 ? 1.4142f : 1f) * Cell + (_door[next] >= 0 ? 1f : 0f);
                        float total = cost[current] + step;
                        if (total >= cost[next]) continue;
                        cost[next] = total;
                        cameFrom[next] = current;
                        float left = Mathf.Max(0f, Utils.DistanceXZ(Center(nx, nz, 0f), goal) - reach);
                        open.Push(next, total + left);
                    }
                }
            }
            if (end < 0) return null;

            var cells = new List<Vector3>();
            for (int c = end; c != start; c = cameFrom[c]) cells.Add(Center(c % _size, c / _size, 0f));
            cells.Reverse();

            // Keep only the corners: from each point, go straight to the farthest one in sight.
            var path = new List<Vector3>();
            Vector3 at = from;
            int index = 0;
            while (index < cells.Count)
            {
                int far = index;
                for (int i = cells.Count - 1; i > index; i--)
                {
                    if (!Clear(at, cells[i])) continue;
                    far = i;
                    break;
                }
                at = cells[far];
                path.Add(at);
                index = far + 1;
            }

            Vector3 previous = from;
            foreach (Vector3 point in path)
            {
                float length = Utils.DistanceXZ(previous, point);
                for (float d = 0f; d <= length; d += Cell * 0.5f)
                {
                    Vector3 p = Vector3.Lerp(previous, point, length > 0f ? d / length : 0f);
                    int door = _door[CellZ(p.z) * _size + CellX(p.x)];
                    if (door >= 0 && !doorsOnTheWay.Contains(_doors[door])) doorsOnTheWay.Add(_doors[door]);
                }
                previous = point;
            }
            return path;
        }

        // How far the nearest free spot is from a point, or -1 if none within the limit. Pieces
        // block the ground they stand on, so the dwarf stops as near to one as he can get.
        public float NearestFree(Vector3 point, float limit)
        {
            float best = -1f;
            int span = Mathf.CeilToInt(limit / Cell);
            int px = CellX(point.x), pz = CellZ(point.z);
            for (int z = pz - span; z <= pz + span; z++)
            {
                for (int x = px - span; x <= px + span; x++)
                {
                    if (!Inside(x, z) || _blocked[z * _size + x]) continue;
                    float dist = Utils.DistanceXZ(Center(x, z, 0f), point);
                    if (dist <= limit && (best < 0f || dist < best)) best = dist;
                }
            }
            return best;
        }

        private bool Clear(Vector3 a, Vector3 b)
        {
            float length = Utils.DistanceXZ(a, b);
            for (float d = 0f; d <= length; d += Cell * 0.4f)
            {
                Vector3 p = Vector3.Lerp(a, b, length > 0f ? d / length : 0f);
                int x = CellX(p.x), z = CellZ(p.z);
                if (!Inside(x, z) || _blocked[z * _size + x]) return false;
            }
            return true;
        }

        private static Vector3 Scale(ZDO zdo)
        {
            Vector3 scale = zdo.GetVec3(ZDOVars.s_scaleHash, Vector3.zero);
            if (scale != Vector3.zero) return scale;
            float uniform = zdo.GetFloat(ZDOVars.s_scaleScalarHash, 1f);
            return new Vector3(uniform, uniform, uniform);
        }

        private bool Inside(int x, int z) => x >= 0 && z >= 0 && x < _size && z < _size;
        private int CellX(float x) => Mathf.FloorToInt((x - _origin.x) / Cell);
        private int CellZ(float z) => Mathf.FloorToInt((z - _origin.z) / Cell);
        private Vector3 Center(int x, int z, float y) => new Vector3(_origin.x + (x + 0.5f) * Cell, y, _origin.z + (z + 0.5f) * Cell);

        private sealed class Heap
        {
            private readonly List<KeyValuePair<float, int>> _items = new List<KeyValuePair<float, int>>();
            public int Count => _items.Count;

            public void Push(int value, float priority)
            {
                _items.Add(new KeyValuePair<float, int>(priority, value));
                int i = _items.Count - 1;
                while (i > 0)
                {
                    int parent = (i - 1) / 2;
                    if (_items[parent].Key <= _items[i].Key) break;
                    (_items[parent], _items[i]) = (_items[i], _items[parent]);
                    i = parent;
                }
            }

            public int Pop()
            {
                int top = _items[0].Value;
                int last = _items.Count - 1;
                _items[0] = _items[last];
                _items.RemoveAt(last);
                int i = 0;
                while (true)
                {
                    int left = i * 2 + 1, right = left + 1, smallest = i;
                    if (left < last && _items[left].Key < _items[smallest].Key) smallest = left;
                    if (right < last && _items[right].Key < _items[smallest].Key) smallest = right;
                    if (smallest == i) break;
                    (_items[smallest], _items[i]) = (_items[i], _items[smallest]);
                    i = smallest;
                }
                return top;
            }
        }
    }
}
