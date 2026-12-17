using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Path finding over a dungeon floor: a grid of half-metre cells laid over the layout (no
    /// physics, no package), and A* on it. A cell is walkable if its middle is on the floor
    /// (a room's interior or a corridor) and at least <see cref="Clearance"/> from every wall,
    /// pillar and closed door: a body with its sword arm fits there. Loose crates and other
    /// characters are not in it: the skeleton's own steering goes round those.
    ///
    /// Deterministic: integer costs, a fixed order of neighbours and a fixed tie-break, so the
    /// same layout and door states give the same path on every machine.
    /// </summary>
    public sealed class DungeonNavGrid
    {
        public const float CellSize = 0.5f;
        /// <summary>Metres from anything solid to the middle of a walkable cell.</summary>
        public const float Clearance = 0.6f;
        /// <summary>
        /// Metres from anything solid to the middle of a cell a line may still cross near its
        /// ends: a body standing against a wall is in no walkable cell, but it can still walk
        /// away from the wall.
        /// </summary>
        const float NearEndClearance = 0.2f;
        const float LineStep = 0.125f;

        readonly int _w, _h;
        readonly float _ox, _oz;
        readonly bool[] _walk;      // walkable with every door open
        readonly bool[] _near;      // passable near a line's ends, every door open
        readonly int[] _door;       // the door whose leaf, closed, takes the cell from _walk (-1: none)
        readonly int[] _doorNear;   // ... from _near
        readonly bool[] _closed;    // per door
        readonly List<Box2> _solids = new List<Box2>();
        readonly List<Box2> _leaves = new List<Box2>();
        readonly List<Box2> _areas = new List<Box2>();

        // A* scratch, reused.
        readonly int[] _g, _came, _stamp;
        readonly bool[] _done;
        int _gen;
        readonly List<Node> _heap = new List<Node>();
        readonly List<int> _path = new List<int>();

        struct Node { public int F, H, Cell; }

        public int Width => _w;
        public int Height => _h;
        public int DoorCount => _closed.Length;

        /// <param name="doorsClosed">Every door starts closed (as in the game) if true, open if false.</param>
        public DungeonNavGrid(DungeonLayout layout, bool doorsClosed = true)
        {
            var bounds = layout.Bounds();
            _ox = Mathf.Floor(bounds.MinX) - 1f;
            _oz = Mathf.Floor(bounds.MinZ) - 1f;
            _w = Mathf.CeilToInt((bounds.MaxX + 1f - _ox) / CellSize);
            _h = Mathf.CeilToInt((bounds.MaxZ + 1f - _oz) / CellSize);
            int n = _w * _h;
            _walk = new bool[n];
            _near = new bool[n];
            _door = new int[n];
            _doorNear = new int[n];
            _g = new int[n];
            _came = new int[n];
            _stamp = new int[n];
            _done = new bool[n];
            _closed = new bool[layout.Doors.Count];
            for (int i = 0; i < _closed.Length; i++) _closed[i] = doorsClosed;

            // On the floor?
            var areas = new List<Box2>(layout.WalkableAreas());
            _areas.AddRange(areas);
            foreach (var solid in layout.Solids) _solids.Add(solid.Area);
            foreach (var door in layout.Doors) _leaves.Add(door.Leaf);
            var dist = new float[n];
            for (int z = 0; z < _h; z++)
                for (int x = 0; x < _w; x++)
                {
                    int c = z * _w + x;
                    var p = CellCenter(x, z);
                    bool inside = false;
                    foreach (var a in areas)
                        if (a.Contains(p)) { inside = true; break; }
                    dist[c] = inside ? float.MaxValue : -1f;
                    _door[c] = -1;
                    _doorNear[c] = -1;
                }

            // How far from the nearest solid (only near ones matter).
            foreach (var s in layout.Solids)
            {
                ForCellsNear(s.Area, Clearance, (c, d) =>
                {
                    if (dist[c] >= 0f && d < dist[c]) dist[c] = d;
                });
            }
            for (int c = 0; c < n; c++)
            {
                _walk[c] = dist[c] >= Clearance;
                _near[c] = dist[c] >= NearEndClearance;
            }
            for (int i = 0; i < layout.Doors.Count; i++)
            {
                int door = i;
                ForCellsNear(layout.Doors[i].Leaf, Clearance, (c, d) =>
                {
                    if (dist[c] < 0f) return;
                    if (_door[c] < 0) _door[c] = door;
                    if (d < NearEndClearance && _doorNear[c] < 0) _doorNear[c] = door;
                });
            }
        }

        void ForCellsNear(Box2 box, float within, System.Action<int, float> visit)
        {
            var grown = box.Inflated(within);
            int x0 = Mathf.Max(0, Mathf.FloorToInt((grown.MinX - _ox) / CellSize));
            int x1 = Mathf.Min(_w - 1, Mathf.FloorToInt((grown.MaxX - _ox) / CellSize));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((grown.MinZ - _oz) / CellSize));
            int z1 = Mathf.Min(_h - 1, Mathf.FloorToInt((grown.MaxZ - _oz) / CellSize));
            for (int z = z0; z <= z1; z++)
                for (int x = x0; x <= x1; x++)
                {
                    float d = box.DistanceTo(CellCenter(x, z));
                    if (d < within) visit(z * _w + x, d);
                }
        }

        // ------------------------------------------------------------------ cells

        public Vector2 CellCenter(int x, int z) => new Vector2(_ox + (x + 0.5f) * CellSize, _oz + (z + 0.5f) * CellSize);
        Vector2 CellCenter(int c) => CellCenter(c % _w, c / _w);

        /// <summary>The cell holding this point; false if it is off the grid.</summary>
        public bool TryCell(Vector2 p, out int cell)
        {
            int x = Mathf.FloorToInt((p.x - _ox) / CellSize);
            int z = Mathf.FloorToInt((p.y - _oz) / CellSize);
            cell = z * _w + x;
            return x >= 0 && z >= 0 && x < _w && z < _h;
        }

        public void SetDoorOpen(int door, bool open)
        {
            if (door >= 0 && door < _closed.Length) _closed[door] = !open;
        }

        public bool IsDoorOpen(int door) => door >= 0 && door < _closed.Length && !_closed[door];

        bool Walkable(int c) => _walk[c] && (_door[c] < 0 || !_closed[_door[c]]);
        bool Near(int c) => _near[c] && (_doorNear[c] < 0 || !_closed[_doorNear[c]]);

        /// <summary>True if a body may stand at this point: on the floor, clear of walls, pillars and closed doors.</summary>
        public bool IsWalkableAt(Vector2 p) => TryCell(p, out int c) && Walkable(c);

        bool[] _hazard; // a hazard's cell: costly to path through, and no straight line crosses it (but near its ends)

        /// <summary>
        /// The floor's hazards: their cells (each area grown by <paramref name="margin"/>) cost
        /// <see cref="HazardDefaults.NavCost"/> to walk through, and <see cref="LineClear"/> does not
        /// cross them away from its ends, so an enemy walks round them unless there is no other way.
        /// </summary>
        public void SetHazards(IEnumerable<Box2> areas, float margin = 0.35f)
        {
            _hazard = null;
            if (areas == null) return;
            foreach (var a in areas)
            {
                if (_hazard == null) _hazard = new bool[_w * _h];
                ForCellsNear(a, margin, (c, d) => _hazard[c] = true);
            }
        }

        public bool IsHazardAt(Vector2 p) => _hazard != null && TryCell(p, out int c) && _hazard[c];

        /// <summary>The walkable cells: for tests and debugging.</summary>
        public int CountWalkable()
        {
            int n = 0;
            for (int c = 0; c < _walk.Length; c++)
                if (Walkable(c)) n++;
            return n;
        }

        /// <summary>
        /// The walkable cell nearest to <paramref name="p"/> within 3 m (the point's own cell
        /// if it is walkable); always the same one for the same point.
        /// </summary>
        public bool Snap(Vector2 p, out int cell)
        {
            if (TryCell(p, out cell) && Walkable(cell)) return true;
            int cx = Mathf.FloorToInt((p.x - _ox) / CellSize);
            int cz = Mathf.FloorToInt((p.y - _oz) / CellSize);
            float best = float.MaxValue;
            int found = -1;
            for (int r = 1; r <= 6 && found < 0; r++)
            {
                for (int dz = -r; dz <= r; dz++)
                    for (int dx = -r; dx <= r; dx++)
                    {
                        if (Mathf.Abs(dx) != r && Mathf.Abs(dz) != r) continue; // the ring only
                        int x = cx + dx, z = cz + dz;
                        if (x < 0 || z < 0 || x >= _w || z >= _h) continue;
                        int c = z * _w + x;
                        if (!Walkable(c)) continue;
                        float d = (CellCenter(x, z) - p).sqrMagnitude;
                        if (d < best) { best = d; found = c; }
                    }
            }
            cell = found;
            return found >= 0;
        }

        /// <summary>The middle of the cell <see cref="Snap"/> finds.</summary>
        public bool TrySnap(Vector2 p, out Vector2 center)
        {
            bool found = Snap(p, out int cell);
            center = found ? CellCenter(cell) : p;
            return found;
        }

        // ------------------------------------------------------------------ lines and paths

        /// <summary>
        /// Can a body walk straight from <paramref name="a"/> to <paramref name="b"/>? Every
        /// point of the line must be in a walkable cell, except near its two ends, where it only
        /// has to stay off walls (see <see cref="NearEndClearance"/>).
        /// </summary>
        public bool LineClear(Vector2 a, Vector2 b)
        {
            float length = Vector2.Distance(a, b);
            int steps = Mathf.Max(1, Mathf.CeilToInt(length / LineStep));
            float lenient = Clearance + 0.15f;
            for (int i = 0; i <= steps; i++)
            {
                float t = (float)i / steps;
                var p = Vector2.Lerp(a, b, t);
                if (!TryCell(p, out int c)) return false;
                bool nearAnEnd = t * length < lenient || (1f - t) * length < lenient;
                if (!(nearAnEnd ? PointFree(p) : Walkable(c))) return false;
                if (!nearAnEnd && _hazard != null && _hazard[c]) return false;
            }
            return true;
        }

        /// <summary>
        /// Near a line's ends: is this very point on the floor and clear of every solid and
        /// closed door (by the geometry itself, not the cell it is in: a body pressed against a
        /// wall whose face runs through cell middles is still somewhere one can walk away from)?
        /// </summary>
        bool PointFree(Vector2 p)
        {
            bool onFloor = false;
            foreach (var area in _areas)
                if (area.Contains(p)) { onFloor = true; break; }
            if (!onFloor) return false;
            foreach (var solid in _solids)
                if (solid.DistanceTo(p) < NearEndClearance) return false;
            for (int d = 0; d < _leaves.Count; d++)
                if (_closed[d] && _leaves[d].DistanceTo(p) < NearEndClearance) return false;
            return true;
        }

        /// <summary>True if a walkable way leads from a to b (both snapped to the nearest walkable cell).</summary>
        public bool Reachable(Vector2 a, Vector2 b) =>
            Snap(a, out int s) && Snap(b, out int g) && FindPath(s, g, _path);

        /// <summary>
        /// The way from <paramref name="from"/> to <paramref name="to"/> as points to walk
        /// through, the last one the goal's cell; empty if there is none.
        /// </summary>
        public bool FindPath(Vector2 from, Vector2 to, List<Vector2> points)
        {
            points.Clear();
            if (!Snap(from, out int s) || !Snap(to, out int g) || !FindPath(s, g, _path)) return false;
            foreach (int c in _path) points.Add(CellCenter(c));
            return true;
        }

        /// <summary>
        /// Where to walk to next, on the way from <paramref name="from"/> to <paramref name="to"/>,
        /// if the straight line is not clear: the furthest point of the path that can be walked
        /// to in a straight line. False if the straight line is clear (walk straight at the goal)
        /// or if there is no way there at all.
        /// </summary>
        public bool TryGetNextWaypoint(Vector2 from, Vector2 to, out Vector2 waypoint)
        {
            waypoint = to;
            if (LineClear(from, to)) return false;
            if (!Snap(from, out int s) || !Snap(to, out int g) || s == g) return false;
            if (!FindPath(s, g, _path) || _path.Count < 2) return false;
            int best = -1;
            for (int j = 1; j < _path.Count; j++)
            {
                if (!LineClear(from, CellCenter(_path[j]))) break;
                best = j;
            }
            waypoint = CellCenter(_path[best >= 0 ? best : 1]);
            return true;
        }

        bool FindPath(int start, int goal, List<int> path)
        {
            path.Clear();
            if (start < 0 || goal < 0) return false;
            if (start == goal) { path.Add(start); return true; }
            _gen++;
            if (_gen == int.MaxValue)
            {
                System.Array.Clear(_stamp, 0, _stamp.Length);
                _gen = 1;
            }
            _heap.Clear();
            int gx = goal % _w, gz = goal / _w;
            Touch(start);
            _g[start] = 0;
            _came[start] = -1;
            Push(new Node { F = Heuristic(start, gx, gz), H = Heuristic(start, gx, gz), Cell = start });
            while (_heap.Count > 0)
            {
                var node = Pop();
                int c = node.Cell;
                if (_done[c]) continue;
                _done[c] = true;
                if (c == goal)
                {
                    for (int k = goal; k >= 0; k = _came[k]) path.Add(k);
                    path.Reverse();
                    return true;
                }
                int x = c % _w, z = c / _w;
                for (int i = 0; i < 8; i++)
                {
                    int dx = NeighbourX[i], dz = NeighbourZ[i];
                    int nx = x + dx, nz = z + dz;
                    if (nx < 0 || nz < 0 || nx >= _w || nz >= _h) continue;
                    int nc = nz * _w + nx;
                    if (!Walkable(nc)) continue;
                    // No cutting corners: a diagonal step needs both straight steps free.
                    if (dx != 0 && dz != 0 && (!Walkable(z * _w + nx) || !Walkable(nz * _w + x))) continue;
                    Touch(nc);
                    if (_done[nc]) continue;
                    int g = _g[c] + (dx != 0 && dz != 0 ? 14 : 10) + (_hazard != null && _hazard[nc] ? HazardDefaults.NavCost : 0);
                    if (g >= _g[nc]) continue;
                    _g[nc] = g;
                    _came[nc] = c;
                    int h = Heuristic(nc, gx, gz);
                    Push(new Node { F = g + h, H = h, Cell = nc });
                }
            }
            return false;
        }

        static readonly int[] NeighbourX = { 1, -1, 0, 0, 1, 1, -1, -1 };
        static readonly int[] NeighbourZ = { 0, 0, 1, -1, 1, -1, 1, -1 };

        void Touch(int c)
        {
            if (_stamp[c] == _gen) return;
            _stamp[c] = _gen;
            _g[c] = int.MaxValue;
            _done[c] = false;
        }

        int Heuristic(int c, int gx, int gz)
        {
            int dx = Mathf.Abs(c % _w - gx), dz = Mathf.Abs(c / _w - gz);
            return 10 * (dx + dz) - 6 * Mathf.Min(dx, dz); // octile
        }

        static bool Less(Node a, Node b) =>
            a.F != b.F ? a.F < b.F : a.H != b.H ? a.H < b.H : a.Cell < b.Cell;

        void Push(Node node)
        {
            _heap.Add(node);
            int i = _heap.Count - 1;
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (!Less(_heap[i], _heap[parent])) break;
                (_heap[i], _heap[parent]) = (_heap[parent], _heap[i]);
                i = parent;
            }
        }

        Node Pop()
        {
            var top = _heap[0];
            int last = _heap.Count - 1;
            _heap[0] = _heap[last];
            _heap.RemoveAt(last);
            int i = 0;
            while (true)
            {
                int l = 2 * i + 1, r = l + 1, m = i;
                if (l < _heap.Count && Less(_heap[l], _heap[m])) m = l;
                if (r < _heap.Count && Less(_heap[r], _heap[m])) m = r;
                if (m == i) break;
                (_heap[i], _heap[m]) = (_heap[m], _heap[i]);
                i = m;
            }
            return top;
        }
    }
}
