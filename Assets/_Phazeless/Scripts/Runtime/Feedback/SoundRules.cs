using System.Collections.Generic;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// What is heard, chosen from what every peer knows anyway (so that host and client choose the
    /// same, and nothing goes over the network for it): what met what, how hard, how heavy the
    /// weapon, what is in between.
    /// </summary>
    public static class SoundRules
    {
        /// <summary>A weapon whose weight is this far out (kg m, mass times the balance point) strikes heavily: mace, axe, greatsword, halberd, spear; not a sword or a dagger.</summary>
        public const float HeavyMoment = 0.6f;

        public static bool IsHeavy(WeaponSpec weapon) => weapon != null && weapon.Mass * weapon.Balance >= HeavyMoment;

        /// <summary>A blow on this piece; a fist does not make steel ring (it is a thud, as on cloth).</summary>
        public static SoundKind OnArmour(ArmourSpec piece, bool bareHanded)
        {
            if (bareHanded || !piece.Metal) return SoundKind.OnPadding;
            return piece.Kind == ItemKind.Mail ? SoundKind.OnMail : SoundKind.OnPlate;
        }

        /// <summary>
        /// How hard a blow on this piece was (as damage) from what got through: a cut or a thrust lets
        /// through its share and the stopped rest is felt at <see cref="ArmourSettings.StoppedIsFelt"/>; a
        /// crush its share. Only what every peer knows (the piece, the type, what got through).
        /// </summary>
        public static float Struck(float final, ArmourSpec piece, DamageType type)
        {
            if (piece == null || piece.Stats == null) return final;
            var rules = ArmourSettings.Active;
            var stats = piece.Stats(rules);
            float Through(float share) => Mathf.Clamp(share, rules.LeastThrough, 1f);
            float through = type == DamageType.Blunt ? Through(stats.Blunt)
                : type == DamageType.Piercing ? Through(stats.Piercing) + (1f - Through(stats.Piercing)) * Mathf.Clamp01(rules.StoppedIsFelt)
                : Through(stats.Cutting) + (1f - Through(stats.Cutting)) * Mathf.Clamp01(rules.StoppedIsFelt);
            return final / Mathf.Max(0.05f, through);
        }

        /// <summary>Does a segment on the floor (x, z) pass through this box (not just touch its edge)?</summary>
        public static bool Crosses(Vector2 a, Vector2 b, Box2 box)
        {
            box = box.Inflated(-0.02f);
            if (box.Width <= 0f || box.Depth <= 0f) return false;
            // Slab test.
            float from = 0f, to = 1f;
            var d = b - a;
            for (int axis = 0; axis < 2; axis++)
            {
                float start = axis == 0 ? a.x : a.y, way = axis == 0 ? d.x : d.y;
                float min = axis == 0 ? box.MinX : box.MinZ, max = axis == 0 ? box.MaxX : box.MaxZ;
                if (Mathf.Abs(way) < 1e-6f)
                {
                    if (start <= min || start >= max) return false;
                    continue;
                }
                float t1 = (min - start) / way, t2 = (max - start) / way;
                if (t1 > t2) { float t = t1; t1 = t2; t2 = t; }
                from = Mathf.Max(from, t1);
                to = Mathf.Min(to, t2);
                if (from >= to) return false;
            }
            return true;
        }

        /// <summary>
        /// Is there a wall or a door that is not all the way open between the two, on this floor? (Not a
        /// pillar: a fight round one is still in the same room. From the layout: no physics is asked.)
        /// </summary>
        public static bool WallBetween(DungeonRun run, Vector3 ear, Vector3 point) => run != null && WallBetween(run.Layout, run.World, ear, point);

        /// <summary>The same, on a layout and the doors built from it (no world: every door closed).</summary>
        public static bool WallBetween(DungeonLayout layout, DungeonWorld world, Vector3 ear, Vector3 point) =>
            WallBetween(layout, i => world != null && i < world.Doors.Count && world.Doors[i] != null && world.Doors[i].IsPassable, ear, point);

        /// <summary>The same, with which doors are all the way open (by index).</summary>
        public static bool WallBetween(DungeonLayout layout, System.Func<int, bool> open, Vector3 ear, Vector3 point)
        {
            if (layout == null) return false;
            var a = new Vector2(ear.x, ear.z);
            var b = new Vector2(point.x, point.z);
            if ((a - b).sqrMagnitude < 0.01f) return false;
            foreach (var solid in layout.Solids)
                if (solid.Kind != SolidKind.Pillar && Crosses(a, b, solid.Area)) return true;
            for (int i = 0; i < layout.Doors.Count; i++)
            {
                if (!open(i) && Crosses(a, b, layout.Doors[i].Leaf)) return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Clashes, one after another: the same meeting told by both blades is one sound; steel that stays
    /// on steel and clashes again within <see cref="Binding"/> seconds, slowly (under
    /// <see cref="GrindsBelow"/> m/s), grinds (a scrape, at most one every <see cref="ScrapeEvery"/> s)
    /// instead of ringing again and again. A shield, a shaft or a fist never grinds; a fast blow after
    /// another rings. By the time each was due (the same on host and client), not by when it was told.
    /// </summary>
    public sealed class ClashChain
    {
        public enum Outcome { Sound, Scrape, Merged }

        public const float Same = 0.08f, Binding = 0.35f, ScrapeEvery = 0.3f, Near = 1f, GrindsBelow = 7f;

        struct Seen { public double At; public Vector3 Point; public bool Steel; }
        readonly List<Seen> _recent = new List<Seen>();
        double _lastScrape = double.NegativeInfinity;

        public Outcome Next(double at, Vector3 point, bool steel = true, float speed = 0f)
        {
            _recent.RemoveAll(s => at - s.At > Binding || s.At > at + 1.0);
            var outcome = Outcome.Sound;
            foreach (var s in _recent)
            {
                if (Vector3.Distance(s.Point, point) > Near || s.Steel != steel) continue;
                if (Mathf.Abs((float)(at - s.At)) <= Same) { outcome = Outcome.Merged; break; }
                if (steel && speed < GrindsBelow) outcome = Outcome.Scrape;
            }
            if (outcome == Outcome.Scrape)
            {
                if (at - _lastScrape < ScrapeEvery) outcome = Outcome.Merged;
                else _lastScrape = at;
            }
            _recent.Add(new Seen { At = at, Point = point, Steel = steel }); // (merged too: the blades are still together)
            return outcome;
        }
    }

    /// <summary>
    /// When a weapon is heard in the air. Where the swing is known (offline and on the host: the arm
    /// runs here) only a real attack is heard, once, as its blade goes live: never a wind-up, a parry
    /// or a guard; a slow mace too. A client only sees poses, so it goes by the tip: fast for long
    /// enough (an arc of <see cref="ArcFor"/>) and not rising (a wind-up lifts the weapon, a blow
    /// comes down or across). Fitted on the tips of six seeded duels as the host sees them (where it
    /// is known what each was): 84 % of what the rule hears there are real blows, no wind-up among
    /// them, and it misses some blows. Not measured on a client's copies (known flaw).
    /// </summary>
    public sealed class SwingEar
    {
        /// <summary>Tip speed relative to the body (m/s) below which a weapon is done swinging.</summary>
        public const float Done = 3.5f;
        /// <summary>Seen from outside: metres of arc and the speed it must reach (measured: half of the live parts of swings pass 1.7 m; wind-ups seldom 0.8 m and 9 m/s).</summary>
        public const float ArcFor = 0.8f, FromOutsideAt = 4.5f;
        public static float FastFromOutside(float mass) => mass >= 1.8f ? 7.5f : mass < 0.8f ? 10.5f : 9f; // (a dagger's wind-up reaches 10)

        /// <summary>Seen from outside: seconds after one whoosh before the next (a strike and its follow-through are one).</summary>
        public const float Between = 0.4f;

        int _heardSwing = -1;
        bool _ready = true;
        float _arc, _fastest, _for, _rise, _since = Between;
        int _steps;

        /// <summary>True when a whoosh begins now; <paramref name="strength"/> 0 .. 1. <paramref name="velocity"/>: of the tip, against the body.</summary>
        public bool Hear(SwordArmController arm, Vector3 velocity, float mass, float dt, out float strength)
        {
            strength = 0f;
            float speed = velocity.magnitude;
            _since += dt;
            var swing = arm != null && arm.isActiveAndEnabled ? arm.Swing : null;
            if (swing != null && arm.Sword != null && arm.Mode == CombatMode.Committed)
            {
                // Known: the live part of a swing, once.
                if (!swing.IsLive || swing.Count == _heardSwing || arm.Parrying != SwingKind.None) { _for = 0f; _fastest = 0f; return false; }
                if (speed < Done) return false;
                _for += dt;
                _fastest = Mathf.Max(_fastest, speed);
                if (_for < 0.03f) return false;
                _heardSwing = swing.Count;
                _for = 0f;
                strength = Mathf.InverseLerp(Done, 15f, _fastest);
                _fastest = 0f;
                return true;
            }
            if (speed < (arm != null && arm.isActiveAndEnabled ? Done : FromOutsideAt))
            {
                _ready = true; _arc = 0f; _fastest = 0f; _for = 0f; _rise = 0f; _steps = 0;
                return false;
            }
            if (!_ready) return false;
            _arc += speed * dt;
            _rise += velocity.y / speed;
            _steps++;
            _fastest = Mathf.Max(_fastest, speed);
            if (arm != null && arm.isActiveAndEnabled)
            {
                // FreeAim, here: an attack held, and fast.
                if (arm.State != SwordArmState.Attack || _fastest < FastFromOutside(mass) - 1f) return false;
                _for += dt;
                if (_for < 0.03f) return false;
            }
            else if (_arc < ArcFor || _fastest < FastFromOutside(mass) || _since < Between || _rise / _steps >= 0f) return false;
            _ready = false;
            _since = 0f;
            strength = Mathf.InverseLerp(Done, 15f, _fastest);
            return true;
        }
    }
}
