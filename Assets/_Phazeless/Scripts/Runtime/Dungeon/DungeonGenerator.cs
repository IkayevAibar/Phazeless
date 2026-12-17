using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Decides a floor of the dungeon: a pure function of (seed, parameters) that returns plain
    /// data. No GameObjects, no UnityEngine.Random, no clock: the same seed and parameters give
    /// the same <see cref="DungeonLayout"/> (and <see cref="DungeonLayout.Signature"/>) in every
    /// run and on every machine, so a co-op client can build the host's dungeon from its seed.
    ///
    /// What it makes: a chain of rooms (whole-metre rectangles of varied size), each joined to
    /// the next by a doorway <see cref="DungeonLayout.DoorWidth"/> wide and a corridor 1 to 4 m
    /// long, turning left, right or straight on from room to room (never back), with no room or
    /// corridor overlapping another. In the rooms: pillars, in the bigger ones sometimes an
    /// inner wall that has to be walked round, loose crates, and the enemies' spawn points.
    /// The first room is the players' start and has no enemies; the last has the exit. The
    /// number of enemies grows along the chain (1, 1, 2, 2, 3 for six rooms) and with the floor.
    /// Every layout is checked with <see cref="DungeonNavGrid"/> before it is returned: every
    /// door, spawn point and the exit can be walked to from the start.
    /// </summary>
    public static class DungeonGenerator
    {
        /// <summary>
        /// Raise whenever the same (seed, parameters) would give a different layout: co-op peers
        /// with different generators refuse each other at connect (DungeonNetwork).
        /// </summary>
        public const int Version = 2; // 2: the boss floor (DungeonParameters.Floors)

        /// <summary>Metres: the boss's room is this square, whatever the parameters say of rooms.</summary>
        public const int BossRoomSize = 16;

        const int Attempts = 60;
        const int PlacementTries = 40;
        /// <summary>Metres between the middle of a doorway and the end of its room's wall: half the door, a door post's worth of wall, and a metre.</summary>
        const int DoorMargin = 3;
        /// <summary>Metres kept free between the interiors of two rooms that are not joined to each other.</summary>
        const float RoomSeparation = 2f;
        public const int MaxEnemiesPerRoom = 4;

        /// <summary>
        /// Enemies in room <paramref name="room"/> (0 is the start) of floor <paramref name="floor"/>
        /// (0 is the first): none in the first room, then 1, 1, 2, 2, 3, ... and one more every
        /// second floor, at most <see cref="MaxEnemiesPerRoom"/>.
        /// </summary>
        public static int EnemiesFor(int room, int floor) =>
            room <= 0 ? 0 : Mathf.Min(MaxEnemiesPerRoom, 1 + (room - 1) / 2 + Mathf.Max(0, floor) / 2);

        /// <summary>The boss stands alone in its room.</summary>
        public const int EnemiesInTheBossRoom = 1;

        /// <summary>For tests: when it says so for a seed, <see cref="Generate"/> fails for it as if no layout could be found.</summary>
        internal static System.Func<int, bool> FailForTests;

        public static DungeonLayout Generate(int seed, DungeonParameters parameters)
        {
            if (FailForTests != null && FailForTests(seed))
                throw new System.InvalidOperationException($"DungeonGenerator: no valid layout for seed {seed} (made to fail by a test)");
            var p = parameters.Clamped();
            var rng = new DungeonRandom(seed);
            for (int attempt = 0; attempt < Attempts; attempt++)
            {
                // Late attempts ask for less: smaller rooms, then nothing in the way.
                bool plain = attempt >= Attempts - 20;
                var layout = TryGenerate(seed, p, ref rng, obstacles: !plain, smallRooms: attempt >= Attempts - 10);
                if (layout == null) continue;
                layout.Signature = layout.ComputeSignature();
                return layout;
            }
            throw new System.InvalidOperationException($"DungeonGenerator: no valid layout for seed {seed} with {p.RoomCount} rooms");
        }

        struct RectI
        {
            public int X0, Z0, X1, Z1;
            public RectI(int x0, int z0, int x1, int z1) { X0 = x0; Z0 = z0; X1 = x1; Z1 = z1; }
            public Box2 Box => new Box2(X0, Z0, X1, Z1);
        }

        struct Link
        {
            public Direction Dir;
            public int Center; // the doorway's middle along the wall
            public Box2 Corridor;
        }

        static DungeonLayout TryGenerate(int seed, DungeonParameters p, ref DungeonRandom rng, bool obstacles, bool smallRooms)
        {
            int minSize = p.MinRoomSize, maxSize = smallRooms ? p.MinRoomSize : p.MaxRoomSize;
            var rooms = new List<RectI>();
            var links = new List<Link>();

            int w0 = rng.Range(minSize, maxSize), d0 = rng.Range(minSize, maxSize);
            rooms.Add(new RectI(-w0 / 2, -d0 / 2, -w0 / 2 + w0, -d0 / 2 + d0));
            bool hasPrev = false;
            Direction prev = Direction.North;
            var dirs = new List<Direction>(4);

            for (int i = 1; i < p.RoomCount; i++)
            {
                var a = rooms[i - 1];
                bool placed = false;
                for (int t = 0; t < PlacementTries && !placed; t++)
                {
                    int w = rng.Range(minSize, maxSize), d = rng.Range(minSize, maxSize);
                    // The boss's room: always the same large square (the dice are thrown all the same,
                    // so that every other room of the floor is what it would have been).
                    if (p.IsBossFloor && i == p.RoomCount - 1) w = d = BossRoomSize;
                    dirs.Clear();
                    for (int k = 0; k < 4; k++)
                        if (!hasPrev || (Direction)k != Directions.Opposite(prev)) dirs.Add((Direction)k);
                    var dir = dirs[rng.Range(0, dirs.Count - 1)];
                    int gap = rng.Range(1, 4);
                    RectI b;
                    int c;
                    Box2 corridor;
                    float half = DungeonLayout.DoorWidth * 0.5f;
                    if (Directions.AlongZ(dir))
                    {
                        c = rng.Range(a.X0 + DoorMargin, a.X1 - DoorMargin);
                        int bx0 = rng.Range(c + DoorMargin - w, c - DoorMargin);
                        if (dir == Direction.North)
                        {
                            b = new RectI(bx0, a.Z1 + gap, bx0 + w, a.Z1 + gap + d);
                            corridor = new Box2(c - half, a.Z1, c + half, b.Z0);
                        }
                        else
                        {
                            b = new RectI(bx0, a.Z0 - gap - d, bx0 + w, a.Z0 - gap);
                            corridor = new Box2(c - half, b.Z1, c + half, a.Z0);
                        }
                    }
                    else
                    {
                        c = rng.Range(a.Z0 + DoorMargin, a.Z1 - DoorMargin);
                        int bz0 = rng.Range(c + DoorMargin - d, c - DoorMargin);
                        if (dir == Direction.East)
                        {
                            b = new RectI(a.X1 + gap, bz0, a.X1 + gap + w, bz0 + d);
                            corridor = new Box2(a.X1, c - half, b.X0, c + half);
                        }
                        else
                        {
                            b = new RectI(a.X0 - gap - w, bz0, a.X0 - gap, bz0 + d);
                            corridor = new Box2(b.X1, c - half, a.X0, c + half);
                        }
                    }

                    // Nothing on top of anything: the new room keeps its distance from every room
                    // but the one it is joined to, and from every corridor; its corridor (with
                    // its side walls) keeps clear of every other room.
                    var bBox = b.Box;
                    bool clash = false;
                    for (int k = 0; k < rooms.Count && !clash; k++)
                    {
                        if (k == i - 1) continue;
                        if (bBox.Inflated(RoomSeparation).Overlaps(rooms[k].Box)) clash = true;
                        if (corridor.Inflated(DungeonLayout.WallThickness + 1f).Overlaps(rooms[k].Box)) clash = true;
                    }
                    foreach (var l in links)
                        if (!clash && bBox.Inflated(RoomSeparation).Overlaps(l.Corridor.Inflated(DungeonLayout.WallThickness))) clash = true;
                    if (clash) continue;

                    rooms.Add(b);
                    links.Add(new Link { Dir = dir, Center = c, Corridor = corridor });
                    prev = dir;
                    hasPrev = true;
                    placed = true;
                }
                if (!placed) return null;
            }

            var layout = new DungeonLayout { Seed = seed, Parameters = p, BossRoom = p.IsBossFloor ? rooms.Count - 1 : -1 };
            for (int i = 0; i < rooms.Count; i++)
                layout.Rooms.Add(new RoomLayout { Index = i, Interior = rooms[i].Box });
            for (int i = 0; i < links.Count; i++)
            {
                var door = MakeDoor(i, rooms[i], rooms[i + 1], links[i]);
                layout.Doors.Add(door);
                layout.Rooms[i].ExitDoor = i;
                layout.Rooms[i + 1].EntryDoor = i;
            }
            AddWalls(layout);

            for (int i = 0; i < layout.Rooms.Count; i++)
                if (!FurnishRoom(layout, layout.Rooms[i], ref rng, obstacles)) return null;

            return Valid(layout) ? layout : null;
        }

        static DoorLayout MakeDoor(int index, RectI a, RectI b, Link link)
        {
            float half = DungeonLayout.DoorWidth * 0.5f;
            float t = DungeonLayout.LeafThickness, wall = DungeonLayout.WallThickness;
            float inset = (wall - t) * 0.5f;
            float c = link.Center;
            var door = new DoorLayout { Index = index, FromRoom = index, ToRoom = index + 1, Direction = link.Dir, Corridor = link.Corridor };
            switch (link.Dir)
            {
                case Direction.North:
                    door.Leaf = new Box2(c - half, a.Z1 + inset, c + half, a.Z1 + inset + t);
                    door.InFrontOf = new Vector2(c, a.Z1 - 1.5f);
                    door.Beyond = new Vector2(c, b.Z0 + 2f);
                    break;
                case Direction.South:
                    door.Leaf = new Box2(c - half, a.Z0 - inset - t, c + half, a.Z0 - inset);
                    door.InFrontOf = new Vector2(c, a.Z0 + 1.5f);
                    door.Beyond = new Vector2(c, b.Z1 - 2f);
                    break;
                case Direction.East:
                    door.Leaf = new Box2(a.X1 + inset, c - half, a.X1 + inset + t, c + half);
                    door.InFrontOf = new Vector2(a.X1 - 1.5f, c);
                    door.Beyond = new Vector2(b.X0 + 2f, c);
                    break;
                default:
                    door.Leaf = new Box2(a.X0 - inset - t, c - half, a.X0 - inset, c + half);
                    door.InFrontOf = new Vector2(a.X0 + 1.5f, c);
                    door.Beyond = new Vector2(b.X1 - 2f, c);
                    break;
            }
            return door;
        }

        /// <summary>
        /// For a layout made by hand (tests, tools): a doorway from room <paramref name="from"/>
        /// to room <paramref name="to"/>, which must lie whole metres beyond it in direction
        /// <paramref name="dir"/>, with its middle at <paramref name="center"/> along the wall.
        /// Call <see cref="AddWalls"/> once every door is in.
        /// </summary>
        public static DoorLayout Join(DungeonLayout layout, int from, int to, Direction dir, int center)
        {
            var a = layout.Rooms[from].Interior;
            var b = layout.Rooms[to].Interior;
            var ra = new RectI(Mathf.RoundToInt(a.MinX), Mathf.RoundToInt(a.MinZ), Mathf.RoundToInt(a.MaxX), Mathf.RoundToInt(a.MaxZ));
            var rb = new RectI(Mathf.RoundToInt(b.MinX), Mathf.RoundToInt(b.MinZ), Mathf.RoundToInt(b.MaxX), Mathf.RoundToInt(b.MaxZ));
            float half = DungeonLayout.DoorWidth * 0.5f;
            Box2 corridor;
            switch (dir)
            {
                case Direction.North: corridor = new Box2(center - half, ra.Z1, center + half, rb.Z0); break;
                case Direction.South: corridor = new Box2(center - half, rb.Z1, center + half, ra.Z0); break;
                case Direction.East: corridor = new Box2(ra.X1, center - half, rb.X0, center + half); break;
                default: corridor = new Box2(rb.X1, center - half, ra.X0, center + half); break;
            }
            var door = MakeDoor(layout.Doors.Count, ra, rb, new Link { Dir = dir, Center = center, Corridor = corridor });
            door.FromRoom = from;
            door.ToRoom = to;
            layout.Doors.Add(door);
            layout.Rooms[from].ExitDoor = door.Index;
            layout.Rooms[to].EntryDoor = door.Index;
            return door;
        }

        /// <summary>Every room's four walls, with a gap where a doorway is, and every corridor's two side walls.</summary>
        public static void AddWalls(DungeonLayout layout)
        {
            float wall = DungeonLayout.WallThickness, half = DungeonLayout.DoorWidth * 0.5f;
            var gaps = new List<float>();
            foreach (var room in layout.Rooms)
            {
                var r = room.Interior;
                for (int s = 0; s < 4; s++)
                {
                    var side = (Direction)s;
                    gaps.Clear();
                    foreach (var door in layout.Doors)
                    {
                        if (door.FromRoom == room.Index && door.Direction == side) gaps.Add(Directions.AlongZ(side) ? door.Center.x : door.Center.y);
                        if (door.ToRoom == room.Index && Directions.Opposite(door.Direction) == side) gaps.Add(Directions.AlongZ(side) ? door.Center.x : door.Center.y);
                    }
                    gaps.Sort();
                    // The north and south walls run over the corners; east and west fit between them.
                    float from, to;
                    if (Directions.AlongZ(side)) { from = r.MinX - wall; to = r.MaxX + wall; }
                    else { from = r.MinZ; to = r.MaxZ; }
                    float at = from;
                    foreach (float g in gaps)
                    {
                        AddWallPiece(layout, room.Index, side, r, at, g - half);
                        at = g + half;
                    }
                    AddWallPiece(layout, room.Index, side, r, at, to);
                }
            }
            foreach (var door in layout.Doors)
            {
                var c = door.Corridor;
                if (Directions.AlongZ(door.Direction))
                {
                    AddSolid(layout, SolidKind.Wall, -1, new Box2(c.MinX - wall, c.MinZ, c.MinX, c.MaxZ));
                    AddSolid(layout, SolidKind.Wall, -1, new Box2(c.MaxX, c.MinZ, c.MaxX + wall, c.MaxZ));
                }
                else
                {
                    AddSolid(layout, SolidKind.Wall, -1, new Box2(c.MinX, c.MinZ - wall, c.MaxX, c.MinZ));
                    AddSolid(layout, SolidKind.Wall, -1, new Box2(c.MinX, c.MaxZ, c.MaxX, c.MaxZ + wall));
                }
            }
        }

        static void AddWallPiece(DungeonLayout layout, int room, Direction side, Box2 r, float from, float to)
        {
            if (to - from < 0.01f) return;
            float wall = DungeonLayout.WallThickness;
            Box2 box;
            switch (side)
            {
                case Direction.North: box = new Box2(from, r.MaxZ, to, r.MaxZ + wall); break;
                case Direction.South: box = new Box2(from, r.MinZ - wall, to, r.MinZ); break;
                case Direction.East: box = new Box2(r.MaxX, from, r.MaxX + wall, to); break;
                default: box = new Box2(r.MinX - wall, from, r.MinX, to); break;
            }
            AddSolid(layout, SolidKind.Wall, room, box);
        }

        static void AddSolid(DungeonLayout layout, SolidKind kind, int room, Box2 area) =>
            layout.Solids.Add(new Solid { Kind = kind, Room = room, Area = area });

        /// <summary>The floor in front of each of the room's doorways, on its side: kept free of everything.</summary>
        static List<Box2> KeepOuts(DungeonLayout layout, RoomLayout room)
        {
            var list = new List<Box2>();
            var r = room.Interior;
            foreach (var door in layout.Doors)
            {
                Direction side;
                if (door.FromRoom == room.Index) side = door.Direction;
                else if (door.ToRoom == room.Index) side = Directions.Opposite(door.Direction);
                else continue;
                float c = Directions.AlongZ(side) ? door.Center.x : door.Center.y;
                float w = DungeonLayout.DoorWidth * 0.5f + 1f, depth = 3.5f;
                switch (side)
                {
                    case Direction.North: list.Add(new Box2(c - w, r.MaxZ - depth, c + w, r.MaxZ)); break;
                    case Direction.South: list.Add(new Box2(c - w, r.MinZ, c + w, r.MinZ + depth)); break;
                    case Direction.East: list.Add(new Box2(r.MaxX - depth, c - w, r.MaxX, c + w)); break;
                    default: list.Add(new Box2(r.MinX, c - w, r.MinX + depth, c + w)); break;
                }
            }
            return list;
        }

        static bool InAny(List<Box2> boxes, Vector2 p, float margin)
        {
            foreach (var b in boxes)
                if (b.DistanceTo(p) < margin) return true;
            return false;
        }

        static bool OverlapsAny(List<Box2> boxes, Box2 box, float margin)
        {
            var grown = box.Inflated(margin);
            foreach (var b in boxes)
                if (grown.Overlaps(b)) return true;
            return false;
        }

        static float NearestDistance(List<Vector2> points, Vector2 p)
        {
            float best = float.MaxValue;
            foreach (var q in points) best = Mathf.Min(best, Vector2.Distance(p, q));
            return best;
        }

        /// <summary>Points on a half-metre lattice inside the room, at least <paramref name="margin"/> from its walls, in a fixed order.</summary>
        static List<Vector2> Lattice(Box2 r, float margin)
        {
            var list = new List<Vector2>();
            for (float z = r.MinZ + margin; z <= r.MaxZ - margin + 1e-3f; z += 0.5f)
                for (float x = r.MinX + margin; x <= r.MaxX - margin + 1e-3f; x += 0.5f)
                    list.Add(new Vector2(x, z));
            return list;
        }

        static bool FurnishRoom(DungeonLayout layout, RoomLayout room, ref DungeonRandom rng, bool obstacles)
        {
            var r = room.Interior;
            var keepOuts = KeepOuts(layout, room);
            var solids = new List<Box2>();     // this room's pillars and inner wall
            var center = new Vector2(Mathf.Round(r.Center.x * 2f) * 0.5f, Mathf.Round(r.Center.y * 2f) * 0.5f);
            bool first = room.Index == 0, last = room.Index == layout.Rooms.Count - 1;
            bool boss = room.Index == layout.BossRoom;
            Vector2 entry = room.EntryDoor >= 0 ? layout.Doors[room.EntryDoor].Center : center;

            if (first)
            {
                layout.PlayerStarts.Clear();
                layout.PlayerStarts.Add(center + new Vector2(-0.9f, -0.9f));
                layout.PlayerStarts.Add(center + new Vector2(0.9f, -0.9f));
                layout.PlayerStarts.Add(center + new Vector2(-0.9f, 0.9f));
                layout.PlayerStarts.Add(center + new Vector2(0.9f, 0.9f));
                var toExit = room.ExitDoor >= 0 ? layout.Doors[room.ExitDoor].Center - center : Vector2.up;
                layout.PlayersFace = toExit.sqrMagnitude > 1e-4f ? toExit.normalized : Vector2.up;
            }

            // The boss's room is bare: room to fight in and to get out of the way.
            if (obstacles && !boss)
            {
                // An inner wall in a big room: joined to one of its walls and reaching a little
                // over half way across, so it has to be walked round.
                if (!first && Mathf.Max(r.Width, r.Depth) >= 11f && rng.Chance(60))
                {
                    for (int t = 0; t < 6; t++)
                    {
                        if (TryInnerWall(r, (Direction)rng.Range(0, 3), ref rng, out var box) && !OverlapsAny(keepOuts, box, 0.5f))
                        {
                            solids.Add(box);
                            layout.Solids.Add(new Solid { Kind = SolidKind.InnerWall, Room = room.Index, Area = box });
                            break;
                        }
                    }
                }

                // Pillars, a metre square, two metres or more from the walls and each other.
                int maxPillars = r.Area >= 120f ? 3 : r.Area >= 80f ? 2 : 1;
                int pillars = rng.Range(0, maxPillars);
                var spots = new List<Vector2>();
                for (float z = r.MinZ + 2.5f; z <= r.MaxZ - 2.5f + 1e-3f; z += 1f)
                    for (float x = r.MinX + 2.5f; x <= r.MaxX - 2.5f + 1e-3f; x += 1f)
                        spots.Add(new Vector2(x, z));
                rng.Shuffle(spots);
                foreach (var s in spots)
                {
                    if (pillars <= 0) break;
                    var box = new Box2(s.x - 0.5f, s.y - 0.5f, s.x + 0.5f, s.y + 0.5f);
                    if (OverlapsAny(keepOuts, box, 0.5f) || OverlapsAny(solids, box, 2f)) continue;
                    if (first && Vector2.Distance(s, center) < 3.5f) continue;
                    if (last && room.EntryDoor >= 0 && Vector2.Distance(s, entry) < 3f) continue;
                    solids.Add(box);
                    layout.Solids.Add(new Solid { Kind = SolidKind.Pillar, Room = room.Index, Area = box });
                    pillars--;
                }
            }

            // The exit: the free place furthest from the way in.
            if (last)
            {
                float best = -1f;
                foreach (var q in Lattice(r, 2f))
                {
                    if (InAny(keepOuts, q, 0.5f) || InAny(solids, q, 2f)) continue;
                    float d = Vector2.Distance(q, entry);
                    if (d > best + 1e-4f) { best = d; layout.Exit = q; }
                }
                if (best < 0f) return false;
            }

            // Enemies: away from the way in, from the walls and from each other.
            int enemies = layout.Parameters.NoEnemies ? 0 : boss ? EnemiesInTheBossRoom : EnemiesFor(room.Index, layout.Parameters.Floor);
            room.EnemiesFace = room.EntryDoor >= 0 ? layout.Doors[room.EntryDoor].Beyond : center;
            if (boss && enemies > 0)
            {
                // In the middle, facing whoever comes in.
                var at = center;
                if (Vector2.Distance(at, entry) < 6f) at += (center - entry).normalized * (6f - Vector2.Distance(at, entry));
                at = new Vector2(Mathf.Round(at.x * 2f) * 0.5f, Mathf.Round(at.y * 2f) * 0.5f);
                room.EnemySpawns.Add(at);
                enemies = 0;
            }
            if (enemies > 0)
            {
                var candidates = Lattice(r, 1.25f);
                rng.Shuffle(candidates);
                foreach (var q in candidates)
                {
                    if (room.EnemySpawns.Count >= enemies) break;
                    if (InAny(keepOuts, q, 0.3f) || InAny(solids, q, 1.3f)) continue;
                    if (Vector2.Distance(q, entry) < 4.5f) continue;
                    if (last && Vector2.Distance(q, layout.Exit) < 2.5f) continue;
                    if (NearestDistance(room.EnemySpawns, q) < 1.8f) continue;
                    room.EnemySpawns.Add(q);
                }
                if (room.EnemySpawns.Count < enemies) return false;
            }

            // Loose crates, out of everybody's way.
            int crates = boss ? 0 : rng.Range(2, 4);
            var crateSpots = Lattice(r, 0.9f);
            rng.Shuffle(crateSpots);
            var placed = new List<Vector2>();
            foreach (var q in crateSpots)
            {
                if (placed.Count >= crates) break;
                if (InAny(keepOuts, q, 0.3f) || InAny(solids, q, 1.1f)) continue;
                if (NearestDistance(room.EnemySpawns, q) < 1.6f) continue;
                if (first && NearestDistance(layout.PlayerStarts, q) < 2f) continue;
                if (last && Vector2.Distance(q, layout.Exit) < 2.5f) continue;
                if (NearestDistance(placed, q) < 1.5f) continue;
                placed.Add(q);
                room.Crates.Add(new CrateLayout { Position = q, Size = 0.4f + 0.1f * rng.Range(0, 4), Yaw = 15f * rng.Range(0, 5) });
            }
            return true;
        }

        /// <summary>An inner wall joined to the room's <paramref name="side"/> wall, reaching 55% across, half a metre thick.</summary>
        static bool TryInnerWall(Box2 r, Direction side, ref DungeonRandom rng, out Box2 box)
        {
            box = default;
            float half = DungeonLayout.WallThickness * 0.5f;
            if (side == Direction.West || side == Direction.East)
            {
                // Runs along x, so it needs a wide room, and room on both sides of it.
                if (r.Width < 11f || r.Depth < 8f) return false;
                float length = Mathf.Floor(r.Width * 0.55f);
                float z = rng.Range((int)r.MinZ + 4, (int)r.MaxZ - 4);
                box = side == Direction.West
                    ? new Box2(r.MinX, z - half, r.MinX + length, z + half)
                    : new Box2(r.MaxX - length, z - half, r.MaxX, z + half);
            }
            else
            {
                if (r.Depth < 11f || r.Width < 8f) return false;
                float length = Mathf.Floor(r.Depth * 0.55f);
                float x = rng.Range((int)r.MinX + 4, (int)r.MaxX - 4);
                box = side == Direction.South
                    ? new Box2(x - half, r.MinZ, x + half, r.MinZ + length)
                    : new Box2(x - half, r.MaxZ - length, x + half, r.MaxZ);
            }
            return true;
        }

        /// <summary>
        /// Everything that must be reached can be, with every door open: from the first start,
        /// the other starts, both sides of every door, every enemy spawn and the exit. Starts,
        /// spawns and the exit must be on walkable cells themselves.
        /// </summary>
        public static bool Valid(DungeonLayout layout) => Problems(layout, null) == 0;

        /// <summary>The number of problems <see cref="Valid"/> would find, each described in <paramref name="report"/> if given.</summary>
        public static int Problems(DungeonLayout layout, List<string> report)
        {
            int problems = 0;
            void Problem(string what)
            {
                problems++;
                report?.Add(what);
            }
            if (layout.Rooms.Count < 2 || layout.Doors.Count != layout.Rooms.Count - 1) Problem("not a chain of rooms");
            if (layout.PlayerStarts.Count == 0) { Problem("no player start"); return problems; }

            var nav = new DungeonNavGrid(layout, doorsClosed: false);
            var start = layout.PlayerStarts[0];
            void MustReach(Vector2 p, bool onAWalkableCell, string what)
            {
                if (onAWalkableCell && !nav.IsWalkableAt(p)) Problem(what + " is not on a walkable cell");
                else if (!nav.Reachable(start, p)) Problem(what + " cannot be reached from the start");
            }
            for (int i = 0; i < layout.PlayerStarts.Count; i++) MustReach(layout.PlayerStarts[i], true, "player start " + i);
            foreach (var d in layout.Doors)
            {
                MustReach(d.InFrontOf, false, $"the near side of door {d.Index}");
                MustReach(d.Beyond, false, $"the far side of door {d.Index}");
            }
            foreach (var r in layout.Rooms)
                for (int i = 0; i < r.EnemySpawns.Count; i++) MustReach(r.EnemySpawns[i], true, $"enemy spawn {i} of room {r.Index}");
            MustReach(layout.Exit, true, "the exit");
            return problems;
        }
    }
}
