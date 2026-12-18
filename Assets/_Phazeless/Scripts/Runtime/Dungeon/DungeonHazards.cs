using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The numbers of the hazards in the rooms. Each is a default chosen by Claude, kept here by name
    /// and listed in STATUS.md.
    /// </summary>
    public static class HazardDefaults
    {
        /// <summary>The salt of the hazards' own random numbers (DungeonRandom.Derive): the layout's draw nothing different.</summary>
        public const int Salt = 0x48415A44; // "HAZD"
        /// <summary>Hazards in a room that has them: at least, at most.</summary>
        public const int MinPerRoom = 1, MaxPerRoom = 2;
        /// <summary>Chances (out of 100) of each kind, in order: spike bed, floor spikes, brazier.</summary>
        public const int SpikeBedChance = 40, FloorSpikesChance = 35;

        /// <summary>Spike bed against a wall: length from, to; depth (metres).</summary>
        public const float BedMinLength = 1.6f, BedMaxLength = 2.6f, BedDepth = 0.7f;
        /// <summary>A body thrown or falling onto it: damage at <see cref="BedFastSpeed"/> m/s, more per m/s above, the most; the share of poise it takes.</summary>
        public const float BedFastSpeed = 2f, BedFastDamage = 18f, BedDamagePerSpeed = 5f, BedMaxDamage = 40f, BedPoise = 0.5f;
        /// <summary>Standing or walking on it: damage every <see cref="BedTick"/> seconds.</summary>
        public const float BedSlowDamage = 5f, BedTick = 0.6f;

        /// <summary>Floor spikes: the plate's edge (m); the cycle: down, warning, up (s).</summary>
        public const float PlateSize = 1.6f, PlateDown = 2.2f, PlateWarning = 0.7f, PlateUp = 0.7f;
        public const float PlateCycle = PlateDown + PlateWarning + PlateUp;
        /// <summary>Spikes coming up hurt each body on the plate once: damage, share of poise.</summary>
        public const float PlateDamage = 20f, PlatePoise = 0.45f;

        /// <summary>A brazier knocked over: the radius of the burning floor (m), how long it burns (s), damage every tick.</summary>
        public const float FireRadius = 1.4f, FireSeconds = 6f, FireDamage = 5f, FireTick = 0.5f;
        /// <summary>Degrees from upright past which a brazier has spilled its coals.</summary>
        public const float SpillTilt = 55f;

        /// <summary>Metres a hazard keeps from: the way through the room, a door, the exit, an enemy's place, a crate, the altar, another hazard.</summary>
        public const float FromTheWay = 1.8f, FromDoor = 2.4f, FromExit = 2.6f, FromEnemy = 1.3f, FromCrate = 0.6f, FromAltar = 2.2f, FromOther = 2.4f;
        /// <summary>Hazards in the first room with enemies and the boss's hall.</summary>
        public const bool InFirstFight = false, InBossHall = false;
        /// <summary>Cost of walking through a hazard's cell for the enemies' path finding (10 = a plain step).</summary>
        public const int NavCost = 60;
    }

    public enum HazardKind : byte
    {
        /// <summary>A low bed of spikes against a wall: pushing somebody onto it hurts a lot.</summary>
        SpikeBed = 1,
        /// <summary>A plate whose spikes come up in a visible cycle, with a warning before.</summary>
        FloorSpikes = 2,
        /// <summary>A fire bowl on a stand: kicked over, it leaves burning floor for some seconds.</summary>
        Brazier = 3,
    }

    /// <summary>One hazard of a floor: what, in which room, where (an area on the floor; a brazier's is small, round its foot).</summary>
    public struct HazardLayout
    {
        public HazardKind Kind;
        public int Room;
        public Box2 Area;
        /// <summary>Seconds into its cycle at the floor's start (floor spikes: no two rise together).</summary>
        public float Phase;
        public Vector2 Center => Area.Center;
    }

    /// <summary>
    /// Where a floor's hazards are: drawn from the run's seed with their own random numbers after
    /// the layout is made, so the layout itself (rooms, doors, enemies, crates; its signature) is
    /// what it always was for a seed. Both ends of a co-op game make the same from the same layout.
    /// </summary>
    public static class DungeonHazards
    {
        /// <summary>Off: no floor has hazards (-phazelessNoHazards; tests of what was before them).</summary>
        public static bool Enabled = true;

        public static List<HazardLayout> Make(DungeonLayout layout)
        {
            var list = new List<HazardLayout>();
            if (layout == null || layout.Rooms.Count == 0) return list;
            int firstFight = -1;
            for (int r = 0; r < layout.Rooms.Count; r++)
                if (layout.Rooms[r].EnemySpawns.Count > 0) { firstFight = r; break; }
            DungeonNavGrid nav = null;
            for (int r = 0; r < layout.Rooms.Count; r++)
            {
                var room = layout.Rooms[r];
                if (room.EnemySpawns.Count == 0) continue;
                if (r == firstFight && !HazardDefaults.InFirstFight) continue;
                if (r == layout.BossRoom && !HazardDefaults.InBossHall) continue;
                if (nav == null) nav = new DungeonNavGrid(layout, doorsClosed: false);
                var rng = new DungeonRandom(DungeonRandom.Derive(unchecked(layout.Seed ^ HazardDefaults.Salt), layout.Parameters.Floor * 64 + r));
                int want = rng.Range(HazardDefaults.MinPerRoom, HazardDefaults.MaxPerRoom);
                var altar = RunRewards.AltarPosition(layout, nav, r);
                for (int i = 0; i < want; i++)
                {
                    int roll = rng.Range(0, 99);
                    var kind = roll < HazardDefaults.SpikeBedChance ? HazardKind.SpikeBed
                        : roll < HazardDefaults.SpikeBedChance + HazardDefaults.FloorSpikesChance ? HazardKind.FloorSpikes : HazardKind.Brazier;
                    for (int attempt = 0; attempt < 24; attempt++)
                    {
                        var h = Propose(kind, r, room, ref rng);
                        if (!Fits(h, layout, room, altar, list, nav)) continue;
                        h.Phase = rng.Range(0, 99) / 100f * HazardDefaults.PlateCycle;
                        list.Add(h);
                        break;
                    }
                }
            }
            return list;
        }

        static float Between(ref DungeonRandom rng, float a, float b) => a + (b - a) * rng.Range(0, 1000) / 1000f;

        static HazardLayout Propose(HazardKind kind, int r, RoomLayout room, ref DungeonRandom rng)
        {
            var box = room.Interior;
            var h = new HazardLayout { Kind = kind, Room = r };
            switch (kind)
            {
                case HazardKind.SpikeBed:
                {
                    float len = Between(ref rng, HazardDefaults.BedMinLength, HazardDefaults.BedMaxLength), d = HazardDefaults.BedDepth;
                    int side = rng.Range(0, 3);
                    if (side < 2)
                    {
                        float x = Between(ref rng, box.MinX + 0.3f, box.MaxX - 0.3f - len);
                        h.Area = side == 0 ? new Box2(x, box.MaxZ - d, x + len, box.MaxZ) : new Box2(x, box.MinZ, x + len, box.MinZ + d);
                    }
                    else
                    {
                        float z = Between(ref rng, box.MinZ + 0.3f, box.MaxZ - 0.3f - len);
                        h.Area = side == 2 ? new Box2(box.MaxX - d, z, box.MaxX, z + len) : new Box2(box.MinX, z, box.MinX + d, z + len);
                    }
                    break;
                }
                case HazardKind.FloorSpikes:
                {
                    float s = HazardDefaults.PlateSize;
                    float x = Between(ref rng, box.MinX + 1.2f, box.MaxX - 1.2f - s), z = Between(ref rng, box.MinZ + 1.2f, box.MaxZ - 1.2f - s);
                    h.Area = new Box2(x, z, x + s, z + s);
                    break;
                }
                default:
                {
                    float x = Between(ref rng, box.MinX + 1f, box.MaxX - 1f), z = Between(ref rng, box.MinZ + 1f, box.MaxZ - 1f);
                    h.Area = new Box2(x - 0.3f, z - 0.3f, x + 0.3f, z + 0.3f);
                    break;
                }
            }
            return h;
        }

        static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            float t = ab.sqrMagnitude > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return Vector2.Distance(p, a + t * ab);
        }

        /// <summary>Distance from a box's nearest point to the segment a-b (sampled; boxes are small).</summary>
        static float BoxToSegment(Box2 box, Vector2 a, Vector2 b)
        {
            float best = float.MaxValue;
            for (int i = 0; i <= 4; i++)
                for (int j = 0; j <= 4; j++)
                {
                    var p = new Vector2(Mathf.Lerp(box.MinX, box.MaxX, i / 4f), Mathf.Lerp(box.MinZ, box.MaxZ, j / 4f));
                    best = Mathf.Min(best, SegmentDistance(p, a, b));
                }
            return best;
        }

        static bool Fits(HazardLayout h, DungeonLayout layout, RoomLayout room, Vector3 altar, List<HazardLayout> placed, DungeonNavGrid nav)
        {
            var a = h.Area;
            if (a.Width <= 0f || a.Depth <= 0f || !room.Interior.Inflated(0.01f).Contains(new Vector2(a.MinX, a.MinZ)) || !room.Interior.Inflated(0.01f).Contains(new Vector2(a.MaxX, a.MaxZ))) return false;
            // Off the way through the room: from where one comes in to where one goes on.
            Vector2? entry = room.EntryDoor >= 0 ? layout.Doors[room.EntryDoor].InFrontOf : (Vector2?)null;
            Vector2? exit = room.ExitDoor >= 0 ? layout.Doors[room.ExitDoor].InFrontOf : room == layout.LastRoom ? layout.Exit : (Vector2?)null;
            var mid = room.Interior.Center;
            if (entry.HasValue && exit.HasValue && BoxToSegment(a, entry.Value, exit.Value) < HazardDefaults.FromTheWay) return false;
            if (entry.HasValue && BoxToSegment(a, entry.Value, mid) < HazardDefaults.FromTheWay) return false;
            if (exit.HasValue && BoxToSegment(a, mid, exit.Value) < HazardDefaults.FromTheWay) return false;
            foreach (var d in layout.Doors)
                if (a.DistanceTo(d.InFrontOf) < HazardDefaults.FromDoor || a.DistanceTo(d.Leaf.Center) < HazardDefaults.FromDoor) return false;
            if (room == layout.LastRoom && a.DistanceTo(layout.Exit) < HazardDefaults.FromExit) return false;
            foreach (var e in room.EnemySpawns) if (a.DistanceTo(e) < HazardDefaults.FromEnemy) return false;
            foreach (var c in room.Crates) if (a.DistanceTo(c.Position) < c.Size + HazardDefaults.FromCrate) return false;
            if (a.DistanceTo(new Vector2(altar.x, altar.z)) < HazardDefaults.FromAltar) return false;
            foreach (var o in placed) if (o.Area.Inflated(HazardDefaults.FromOther).Overlaps(a)) return false;
            foreach (var s in layout.Solids)
            {
                if (s.Kind == SolidKind.Wall) continue; // a spike bed stands against the outer wall
                if (s.Area.Inflated(h.Kind == HazardKind.SpikeBed ? 0.2f : 0.9f).Overlaps(a)) return false;
            }
            // A brazier and a plate stand where one can walk round them.
            if (h.Kind != HazardKind.SpikeBed && !nav.IsWalkableAt(a.Center)) return false;
            return true;
        }
    }
}
