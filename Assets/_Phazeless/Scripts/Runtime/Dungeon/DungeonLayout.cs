using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// An axis-aligned rectangle on the ground (x, z), in metres. Plain data.
    /// </summary>
    [System.Serializable]
    public struct Box2
    {
        public float MinX, MinZ, MaxX, MaxZ;

        public Box2(float minX, float minZ, float maxX, float maxZ)
        {
            MinX = Mathf.Min(minX, maxX);
            MinZ = Mathf.Min(minZ, maxZ);
            MaxX = Mathf.Max(minX, maxX);
            MaxZ = Mathf.Max(minZ, maxZ);
        }

        public float Width => MaxX - MinX;
        public float Depth => MaxZ - MinZ;
        public Vector2 Center => new Vector2((MinX + MaxX) * 0.5f, (MinZ + MaxZ) * 0.5f);
        public float Area => Width * Depth;

        /// <summary>This rectangle grown by <paramref name="by"/> on every side (shrunk if negative).</summary>
        public Box2 Inflated(float by) => new Box2(MinX - by, MinZ - by, MaxX + by, MaxZ + by);

        public bool Contains(Vector2 p, float margin = 0f) =>
            p.x >= MinX + margin && p.x <= MaxX - margin && p.y >= MinZ + margin && p.y <= MaxZ - margin;

        /// <summary>True if the two rectangles share some area (touching edges do not count).</summary>
        public bool Overlaps(Box2 o) => MinX < o.MaxX && o.MinX < MaxX && MinZ < o.MaxZ && o.MinZ < MaxZ;

        /// <summary>Metres from <paramref name="p"/> to the nearest point of this rectangle (0 inside it).</summary>
        public float DistanceTo(Vector2 p)
        {
            float dx = Mathf.Max(MinX - p.x, 0f, p.x - MaxX);
            float dz = Mathf.Max(MinZ - p.y, 0f, p.y - MaxZ);
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        public override string ToString() =>
            System.FormattableString.Invariant($"[{MinX:0.##},{MinZ:0.##} .. {MaxX:0.##},{MaxZ:0.##}]");
    }

    /// <summary>The four ways one room can lie from another.</summary>
    public enum Direction { North, East, South, West }

    public static class Directions
    {
        public static Vector2 Vector(Direction d)
        {
            switch (d)
            {
                case Direction.North: return new Vector2(0f, 1f);
                case Direction.East: return new Vector2(1f, 0f);
                case Direction.South: return new Vector2(0f, -1f);
                default: return new Vector2(-1f, 0f);
            }
        }

        public static Direction Opposite(Direction d) => (Direction)(((int)d + 2) % 4);

        /// <summary>True for North and South: one walks through such a door along z, and it spans x.</summary>
        public static bool AlongZ(Direction d) => d == Direction.North || d == Direction.South;
    }

    public enum SolidKind
    {
        /// <summary>A room's or a corridor's outer wall.</summary>
        Wall,
        /// <summary>A wall standing inside a room, joined to one of its outer walls.</summary>
        InnerWall,
        /// <summary>A free-standing pillar.</summary>
        Pillar,
    }

    /// <summary>Something fixed and solid, from the floor up to <see cref="DungeonLayout.WallHeight"/>.</summary>
    [System.Serializable]
    public struct Solid
    {
        public SolidKind Kind;
        public Box2 Area;
        /// <summary>The room it belongs to (-1: a corridor's).</summary>
        public int Room;
    }

    /// <summary>A loose crate: a cube of this edge, standing on the floor.</summary>
    [System.Serializable]
    public struct CrateLayout
    {
        public Vector2 Position;
        public float Size;
        public float Yaw;
    }

    /// <summary>
    /// The doorway from room <see cref="FromRoom"/> to the next, <see cref="ToRoom"/>, and the
    /// corridor between them. The door itself (the barrier) stands in the From room's wall:
    /// it is closed until every enemy of the From room is dead.
    /// </summary>
    [System.Serializable]
    public sealed class DoorLayout
    {
        public int Index;
        public int FromRoom, ToRoom;
        /// <summary>Which way one walks through it from From to To.</summary>
        public Direction Direction;
        /// <summary>Where the door leaf stands when closed (its footprint).</summary>
        public Box2 Leaf;
        /// <summary>The passage from the From room's floor to the To room's floor: the gaps in both walls and the corridor between, as wide as the door.</summary>
        public Box2 Corridor;
        /// <summary>A point in the From room, in front of the door.</summary>
        public Vector2 InFrontOf;
        /// <summary>A point in the To room, just inside its entrance.</summary>
        public Vector2 Beyond;
        /// <summary>The middle of the doorway.</summary>
        public Vector2 Center => Leaf.Center;
    }

    [System.Serializable]
    public sealed class RoomLayout
    {
        public int Index;
        /// <summary>The floor inside the walls.</summary>
        public Box2 Interior;
        /// <summary>The door that leads into this room (-1 for the first) and the one that leads on (-1 for the last).</summary>
        public int EntryDoor = -1, ExitDoor = -1;
        /// <summary>Where its enemies stand at the start (one skeleton each), facing <see cref="EnemiesFace"/>.</summary>
        public List<Vector2> EnemySpawns = new List<Vector2>();
        public Vector2 EnemiesFace;
        public List<CrateLayout> Crates = new List<CrateLayout>();
    }

    /// <summary>What the generator is asked for. Defaults: what the Dungeon scene plays.</summary>
    [System.Serializable]
    public struct DungeonParameters
    {
        public int RoomCount;
        /// <summary>Interior edges of a room, metres (whole numbers).</summary>
        public int MinRoomSize, MaxRoomSize;
        /// <summary>0 for the first floor: deeper floors have more enemies.</summary>
        public int Floor;
        /// <summary>No enemies at all (for tests and trying things out).</summary>
        public bool NoEnemies;
        /// <summary>
        /// Floors in a run, the last of them the boss's (<see cref="IsBossFloor"/>). 0: no end and
        /// no boss (the floors are what they were before the run had an end; tests and tools).
        /// </summary>
        public int Floors;

        /// <summary>This floor is the last of the run: its last room is the boss's (<see cref="DungeonLayout.BossRoom"/>).</summary>
        public bool IsBossFloor => Floors > 0 && Floor == Floors - 1;

        public const int MinRooms = 2, MaxRooms = 12;
        public const int MaxFloors = 99;

        public static DungeonParameters Default => new DungeonParameters { RoomCount = 6, MinRoomSize = 8, MaxRoomSize = 14 };

        /// <summary>The same parameters within the bounds the generator works with.</summary>
        public DungeonParameters Clamped()
        {
            var p = this;
            p.RoomCount = Mathf.Clamp(p.RoomCount, MinRooms, MaxRooms);
            p.MinRoomSize = Mathf.Clamp(p.MinRoomSize, 7, 30);
            p.MaxRoomSize = Mathf.Clamp(p.MaxRoomSize, p.MinRoomSize, 30);
            p.Floor = Mathf.Max(0, p.Floor);
            p.Floors = Mathf.Clamp(p.Floors, 0, MaxFloors);
            return p;
        }
    }

    /// <summary>
    /// A whole floor of the dungeon as plain data: what <see cref="DungeonGenerator"/> decides
    /// and <see cref="DungeonBuilder"/> builds. Nothing in it refers to the scene, so two
    /// processes given the same seed and parameters hold the same layout (compare
    /// <see cref="Signature"/>).
    /// </summary>
    public sealed class DungeonLayout
    {
        /// <summary>Metres: every wall, pillar and door.</summary>
        public const float WallHeight = 2.5f;
        public const float WallThickness = 0.5f;
        /// <summary>Metres: the width of every doorway and corridor.</summary>
        public const float DoorWidth = 3f;
        /// <summary>Metres: the door leaf's thickness (it stands in the middle of a 0.5 m wall).</summary>
        public const float LeafThickness = 0.4f;
        /// <summary>Metres from the exit's middle within which a player leaves the floor.</summary>
        public const float ExitRadius = 1f;

        public int Seed;
        public DungeonParameters Parameters;
        public readonly List<RoomLayout> Rooms = new List<RoomLayout>();
        public readonly List<DoorLayout> Doors = new List<DoorLayout>();
        public readonly List<Solid> Solids = new List<Solid>();
        /// <summary>Where players stand at the start of the floor (the first room), the first for the offline player.</summary>
        public readonly List<Vector2> PlayerStarts = new List<Vector2>();
        /// <summary>Which way the players face at the start.</summary>
        public Vector2 PlayersFace;
        /// <summary>The middle of the way down to the next floor (in the last room). On the boss floor it is never opened.</summary>
        public Vector2 Exit;
        /// <summary>The boss's room (the last, large and bare, with one enemy: the boss) on the last floor of a run; -1 on every other floor.</summary>
        public int BossRoom = -1;
        /// <summary>A hash of everything above (see <see cref="ComputeSignature"/>).</summary>
        public uint Signature;

        public RoomLayout FirstRoom => Rooms[0];
        public RoomLayout LastRoom => Rooms[Rooms.Count - 1];

        /// <summary>The floor one walks on: every room's interior and every corridor.</summary>
        public IEnumerable<Box2> WalkableAreas()
        {
            foreach (var r in Rooms) yield return r.Interior;
            foreach (var d in Doors) yield return d.Corridor;
        }

        /// <summary>Everything the floor is made of, walls included: each room and corridor grown by a wall's thickness.</summary>
        public IEnumerable<Box2> FloorAreas()
        {
            foreach (var r in Rooms) yield return r.Interior.Inflated(WallThickness);
            foreach (var d in Doors) yield return d.Corridor.Inflated(WallThickness);
        }

        /// <summary>A rectangle that holds the whole floor, walls included.</summary>
        public Box2 Bounds()
        {
            float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
            foreach (var b in FloorAreas())
            {
                minX = Mathf.Min(minX, b.MinX);
                minZ = Mathf.Min(minZ, b.MinZ);
                maxX = Mathf.Max(maxX, b.MaxX);
                maxZ = Mathf.Max(maxZ, b.MaxZ);
            }
            return new Box2(minX, minZ, maxX, maxZ);
        }

        public int EnemyCount
        {
            get
            {
                int n = 0;
                foreach (var r in Rooms) n += r.EnemySpawns.Count;
                return n;
            }
        }

        /// <summary>
        /// The room whose interior (with its walls) holds this point, else the room a corridor
        /// holding it leads to; -1 if neither (outside the dungeon).
        /// </summary>
        public int AreaAt(Vector2 p)
        {
            for (int i = 0; i < Rooms.Count; i++)
                if (Rooms[i].Interior.Contains(p)) return i;
            for (int i = 0; i < Doors.Count; i++)
                if (Doors[i].Corridor.Contains(p)) return Doors[i].ToRoom;
            for (int i = 0; i < Rooms.Count; i++)
                if (Rooms[i].Interior.Inflated(WallThickness).Contains(p)) return i;
            return -1;
        }

        /// <summary>
        /// FNV-1a over every number of the layout, in centimetres: the same seed and parameters
        /// give the same signature on every machine; a co-op client can compare it with its host's.
        /// </summary>
        public uint ComputeSignature()
        {
            uint h = 2166136261u;
            void Add(int v)
            {
                unchecked
                {
                    for (int i = 0; i < 4; i++)
                    {
                        h ^= (uint)(v >> (8 * i)) & 0xFFu;
                        h *= 16777619u;
                    }
                }
            }
            void AddF(float v) => Add(Mathf.RoundToInt(v * 100f));
            void AddV(Vector2 v) { AddF(v.x); AddF(v.y); }
            void AddB(Box2 b) { AddF(b.MinX); AddF(b.MinZ); AddF(b.MaxX); AddF(b.MaxZ); }

            Add(Seed);
            Add(Parameters.RoomCount);
            Add(Parameters.Floor);
            Add(Parameters.NoEnemies ? 1 : 0);
            foreach (var r in Rooms)
            {
                AddB(r.Interior);
                Add(r.EntryDoor);
                Add(r.ExitDoor);
                AddV(r.EnemiesFace);
                foreach (var s in r.EnemySpawns) AddV(s);
                foreach (var c in r.Crates) { AddV(c.Position); AddF(c.Size); AddF(c.Yaw); }
            }
            foreach (var d in Doors)
            {
                Add(d.FromRoom);
                Add(d.ToRoom);
                Add((int)d.Direction);
                AddB(d.Leaf);
                AddB(d.Corridor);
            }
            foreach (var s in Solids) { Add((int)s.Kind); Add(s.Room); AddB(s.Area); }
            foreach (var p in PlayerStarts) AddV(p);
            AddV(PlayersFace);
            AddV(Exit);
            // Only the boss floor has one: every other floor keeps the signature it always had.
            if (BossRoom >= 0) { Add(0x424F5353); Add(BossRoom); Add(Parameters.Floors); } // "BOSS"
            return h;
        }
    }
}
