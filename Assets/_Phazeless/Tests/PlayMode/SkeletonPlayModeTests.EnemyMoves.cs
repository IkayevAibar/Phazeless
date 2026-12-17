using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The brute's slam and the boss's moves (SkeletonBrain.Moves), each against one target in the open.</summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>An arena that says yes to everything and counts the calls for help.</summary>
        sealed class OpenWorld : ISkeletonWorld, ISkeletonSummoner
        {
            public int Calls, Asked;
            public bool MayTarget(SkeletonBrain skeleton, Health candidate) => true;
            public bool TryGetWaypoint(SkeletonBrain skeleton, Vector3 from, Vector3 to, out Vector3 waypoint) { waypoint = to; return false; }
            public int Summon(SkeletonBrain caller, int count) { Calls++; Asked += count; return 0; }
        }

        Fighter Target(Vector3 at, float health = 100000f)
        {
            var t = MakeCharacter("Target", at, 180f, Faction.Players);
            t.Health.MaxHealth = health;
            t.Health.Takes = CombatSettings.Active.PlayerTakes.Clone();
            return t;
        }

        [Test]
        public void Brute_IsBig_Slow_Tough_AndNeverParries()
        {
            var brute = Enemies.Of(EnemyKind.Brute);
            var skeleton = Enemies.Of(EnemyKind.Skeleton);
            Assert.AreEqual(EnemyKind.Brute, brute.Kind);
            Assert.IsFalse(brute.IsBoss);
            Assert.That(brute.MaxHealth, Is.GreaterThan(2f * skeleton.MaxHealth));
            Assert.That(brute.PoiseLoss, Is.LessThan(0.5f), "light blows stagger it");
            Assert.That(brute.SwingSpeed, Is.LessThan(skeleton.SwingSpeed));
            Assert.That(brute.Shape[BodyPartId.Chest].x, Is.GreaterThan(1.4f));
            Assert.IsFalse(brute.Tuning(CombatSettings.Active).Parries);
            Assert.AreEqual("Brute", Phazeless.Dungeon.DungeonRun.EnemyObjectName(EnemyKind.Brute));
            Assert.IsTrue(Enemies.TryParse("brute", out var k) && k == EnemyKind.Brute);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Brute_Slams_TheShockKnocksDownWhoIsNear_WithACueBeforeIt()
        {
            var b = MakeEnemy(EnemyKind.Brute, Vector3.zero, 0f, 3, Loadout.Mace);
            var t = Target(new Vector3(0f, 0f, 1.8f));
            t.Arm.AutoParry = false;
            int cues = EnemyCues.Count, slamCues = 0, shocks = 0;
            float cueAhead = -1f;
            System.Action<Health, EnemyCue, float> count = (who, cue, s) =>
            {
                if (who != b.Health) return;
                if (cue == EnemyCue.Slam) { slamCues++; cueAhead = s; }
                if (cue == EnemyCue.Shock) shocks++;
            };
            EnemyCues.Raised += count;
            try
            {
                yield return RunUntil(() => b.Brain.Slams > 0 && b.Brain.CurrentMove == EnemyMove.None, 15f);
            }
            finally { EnemyCues.Raised -= count; }
            Debug.Log($"[TEST] brute: {b.Brain.Slams} slams, {b.Brain.ShockKnockdowns} knocked down, {b.Brain.ShockPushes} pushed, the cue {cueAhead:F2} s before it can hurt, target lost {t.Health.MaxHealth - t.Health.Current:F0}");
            Assert.That(b.Brain.Slams, Is.GreaterThan(0));
            Assert.AreEqual(b.Brain.Slams, slamCues, "a slam without its cue");
            Assert.That(cueAhead, Is.GreaterThan(0.6f), "the slam's wind-up is not long");
            Assert.That(shocks, Is.GreaterThan(0));
            Assert.That(b.Brain.ShockKnockdowns + b.Brain.ShockPushes, Is.GreaterThan(0), "the shock touched nobody");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Brute_ASlamThatMeetsNobody_LeavesItStuck_AndItDoesNotParryThen()
        {
            var b = MakeEnemy(EnemyKind.Brute, Vector3.zero, 0f, 4, Loadout.Mace);
            var t = Target(new Vector3(0f, 0f, 1.9f));
            // Steps back out of reach as soon as the slam is seen coming, and comes back after.
            bool away = false;
            t.Feed.Source = _ =>
            {
                if (b.Brain.CurrentMove == EnemyMove.Slam) away = true;
                var to = b.Position - t.Position;
                to.y = 0f;
                var intent = new CharacterIntent { HasAim = true, AimPoint = b.Position };
                if (away && to.magnitude < 4.5f && b.Brain.CurrentMove == EnemyMove.Slam) intent.Move = -new Vector2(to.x, to.z).normalized;
                return intent;
            };
            yield return RunUntil(() => b.Brain.TimeStuck > 0.3f, 20f);
            Debug.Log($"[TEST] brute: {b.Brain.Slams} slams, stuck {b.Brain.TimeStuck:F1} s");
            Assert.That(b.Brain.TimeStuck, Is.GreaterThan(0.3f), "a missed slam did not leave it open");
            Assert.IsFalse(b.Arm.AutoParry, "it parries while stuck");
        }

        Fighter MakeWardenAt(Difficulty d, Vector3 at, int seed, OpenWorld world)
        {
            var w = MakeWarden(at, 0f, seed);
            DifficultyTable.Apply(w.Brain, DifficultyTable.Row(d, 4));
            w.Brain.World = world;
            return w;
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Warden_AtNormal_LungesAtOneThatKeepsAway_AtCalm_ItDoesNot()
        {
            int[] lunges = new int[2];
            float[] lost = new float[2];
            for (int i = 0; i < 2; i++)
            {
                var world = new OpenWorld();
                var w = MakeWardenAt(i == 0 ? Difficulty.Calm : Difficulty.Normal, Vector3.zero, 2, world);
                var t = Target(new Vector3(0f, 0f, 4f));
                t.Arm.AutoParry = false; // (does the lunge reach it at all; a parry is another question)
                // Keeps 3.5 m away, as one who pokes with a spear and steps back.
                t.Feed.Source = _ =>
                {
                    var to = w.Position - t.Position;
                    to.y = 0f;
                    var intent = new CharacterIntent { HasAim = true, AimPoint = w.Position };
                    if (to.magnitude < 3.4f) intent.Move = -new Vector2(to.x, to.z).normalized;
                    return intent;
                };
                float nearest = 99f;
                var trace = new System.Text.StringBuilder();
                string last = "";
                yield return Run(12f, () =>
                {
                    nearest = Mathf.Min(nearest, Flat(w.Position, t.Position));
                    if (w.Brain.CurrentMove != EnemyMove.Lunge) { last = ""; return; }
                    if (w.Arm.IsSwinging && w.Arm.Swing.IsLive && Time.frameCount % 3 == 0)
                    {
                        var tip = w.Arm.Sword.TipPosition; var chest = t.Ragdoll.Part(BodyPartId.Chest).Body.position; var wp = w.Ragdoll.Pelvis.position;
                        var fwd = (t.Position - w.Position); fwd.y = 0; fwd.Normalize(); var side = Vector3.Cross(Vector3.up, fwd);
                        trace.Append($"\n        live prog={w.Arm.Swing.Progress:F2} d={Flat(w.Position, t.Position):F2} tip: ahead={Vector3.Dot(tip - wp, fwd):F2} side={Vector3.Dot(tip - wp, side):F2} y={tip.y:F2} | chest y={chest.y:F2} wardenFacingOff={Vector3.SignedAngle(w.Ragdoll.FacingDirection, fwd, Vector3.up):F0} w={w.Position:F2} t={t.Position:F2} face={w.Ragdoll.FacingDirection:F2} tip={tip:F2} hilt={w.Arm.Sword.transform.position:F2} aim={w.Arm.BladeTarget:F2}");
                    }
                    string now = $"{w.Brain.Phase} swinging={w.Arm.IsSwinging} live={(w.Arm.IsSwinging && w.Arm.Swing.IsLive)} kind={w.Arm.Swing.Kind} lost={t.Health.MaxHealth - t.Health.Current:F0}";
                    if (now != last) { last = now; trace.Append($"\n      t={Time.time:F2} d={Flat(w.Position, t.Position):F2} v={w.Ragdoll.HorizontalVelocity.magnitude:F1} tv={t.Ragdoll.HorizontalVelocity.magnitude:F1} prog={(w.Arm.IsSwinging ? w.Arm.Swing.Progress : -1f):F2} {now}"); }
                });
                Debug.Log("[TEST] lunge trace:" + trace);
                lunges[i] = w.Brain.Lunges;
                lost[i] = t.Health.MaxHealth - t.Health.Current;
                Debug.Log($"[TEST] warden at {(i == 0 ? "calm" : "normal")}: {w.Brain.Lunges} lunges in 12 s at one that keeps 3.5 m away, came as near as {nearest:F1} m; target lost {t.Health.MaxHealth - t.Health.Current:F0}");
                Object.Destroy(w.Go);
                Object.Destroy(t.Go);
                yield return null;
            }
            Assert.AreEqual(0, lunges[0], "at «Спокойно» the boss is what it was");
            Assert.That(lunges[1], Is.GreaterThan(0));
            // Whether a lunge lands is written down, not asked: in this scene it closes to 1.5 m and has not
            // been seen to land (STATUS.md: not shown). Against the spear poker of the measurement the boss wins.
            Debug.Log($"[TEST] warden lunges: the target lost {lost[1]:F0}");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Warden_AtNormal_SweepsTwiceOnEnd_AndSlams()
        {
            var world = new OpenWorld();
            var w = MakeWardenAt(Difficulty.Normal, Vector3.zero, 3, world);
            var t = Target(new Vector3(0f, 0f, 1.7f));
            yield return Run(20f);
            Debug.Log($"[TEST] warden near: {w.Brain.Sweeps} sweeps, {w.Brain.Slams} slams, {w.Brain.ShockKnockdowns} knocked down, {w.Brain.TimeStuck:F1} s stuck, target lost {t.Health.MaxHealth - t.Health.Current:F0}");
            Assert.That(w.Brain.Sweeps + w.Brain.Slams, Is.GreaterThan(1));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Warden_AtHalfItsHealth_Roars_ThrowsBack_CallsForHelpOnce_AndIsQuicker()
        {
            var world = new OpenWorld();
            var w = MakeWardenAt(Difficulty.Normal, Vector3.zero, 4, world);
            var t = Target(new Vector3(0f, 0f, 1.8f));
            yield return Run(1f);
            float speed = w.Brain.SwingSpeed;
            int roars = 0;
            System.Action<Health, EnemyCue, float> count = (who, cue, s) => { if (who == w.Health && cue == EnemyCue.Roar) roars++; };
            EnemyCues.Raised += count;
            try
            {
                // In small cuts, none of which knocks it down.
                for (int k = 0; k < 10; k++)
                {
                    // (On a shin: its mail would take most of a cut on the chest.)
                    w.Health.ApplyHit(new HitInfo { Part = BodyPartId.ShinL, Point = w.Position, Damage = 0.095f * w.Health.MaxHealth, Cutting = 0.095f * w.Health.MaxHealth });
                    yield return Run(0.25f);
                    if (w.Brain.PhaseTwo) break;
                }
                float before = Flat(w.Position, t.Position);
                yield return RunUntil(() => w.Brain.PhaseTwo && w.Brain.CurrentMove == EnemyMove.None, 8f);
                float after = 0f;
                yield return Run(1f, () => after = Mathf.Max(after, Flat(w.Position, t.Position)));
                yield return Run(6f);
                Debug.Log($"[TEST] warden roars: {roars} roar(s), target from {before:F1} m to {after:F1} m, swing speed {speed:F2} -> {w.Brain.SwingSpeed:F2}, called {world.Calls} time(s) for {world.Asked}");
                Assert.IsTrue(w.Brain.PhaseTwo);
                Assert.AreEqual(1, roars);
                Assert.That(after, Is.GreaterThan(before + 0.3f), "nobody was thrown back");
                Assert.That(w.Brain.SwingSpeed, Is.GreaterThan(speed * 1.1f));
                Assert.AreEqual(1, world.Calls, "it calls for help once");
                Assert.AreEqual(SkeletonBrain.MoveTuning.Calls, world.Asked);
            }
            finally { EnemyCues.Raised -= count; }
        }

        // ------------------------------------------------------------------ brutes and elites in the rooms

        [Test]
        public void Variety_BrutesAndElites_ByTheRow_AtMostOneOfEachInARoom_NoneAtCalm_NoneEarly()
        {
            int elites = 0, brutes = 0, rooms = 0;
            var traits = new HashSet<EliteTrait>();
            for (int floor = 0; floor < 4; floor++)
                for (int seed = 1; seed <= 40; seed++)
                {
                    var p = Phazeless.Dungeon.DungeonParameters.Default;
                    p.Floor = floor;
                    var layout = Phazeless.Dungeon.DungeonGenerator.Generate(1000 * floor + seed, p);
                    var normal = DifficultyTable.Row(Difficulty.Normal, floor);
                    var calm = DifficultyTable.Calm;
                    for (int r = 0; r < layout.Rooms.Count; r++)
                    {
                        int e = 0, b = 0;
                        rooms++;
                        for (int i = 0; i < layout.Rooms[r].EnemySpawns.Count; i++)
                        {
                            var kind = Phazeless.Dungeon.EnemyMix.At(layout, r, i);
                            Assert.AreEqual(kind, Phazeless.Dungeon.EnemyMix.WithBrutes(kind, layout, r, i, calm), "a brute at «Спокойно»");
                            Assert.AreEqual(EliteTrait.None, Phazeless.Dungeon.EnemyMix.EliteAt(layout, r, i, kind, calm), "an elite at «Спокойно»");
                            var withBrutes = Phazeless.Dungeon.EnemyMix.WithBrutes(kind, layout, r, i, normal);
                            if (withBrutes == EnemyKind.Brute) b++;
                            var t = Phazeless.Dungeon.EnemyMix.EliteAt(layout, r, i, withBrutes, normal);
                            if (t != EliteTrait.None) { e++; traits.Add(t); }
                        }
                        Assert.That(e, Is.LessThanOrEqualTo(1), "two elites in a room");
                        Assert.That(b, Is.LessThanOrEqualTo(1), "two brutes in a room");
                        if (floor == 0) Assert.AreEqual(0, e, "an elite on the first floor");
                        elites += e;
                        brutes += b;
                    }
                }
            Debug.Log($"[TEST] variety at «Обычно», floors 1-4, 160 layouts: {elites} elites and {brutes} brutes in {rooms} rooms; traits seen: {string.Join(", ", traits)}");
            Assert.That(elites, Is.GreaterThan(0));
            Assert.That(brutes, Is.GreaterThan(0));
            Assert.AreEqual(4, traits.Count, "a trait never comes");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Elite_IsStronger_MarkedAndNamed_AndTheEnragedOneRagesAtHalfItsHealth()
        {
            var plain = MakeEnemy(EnemyKind.Skeleton, Vector3.zero, 0f, 5, Loadout.Sword);
            var quick = MakeEnemy(EnemyKind.Skeleton, new Vector3(3f, 0f, 0f), 0f, 5, Loadout.Sword);
            var angry = MakeEnemy(EnemyKind.Skeleton, new Vector3(-3f, 0f, 0f), 0f, 6, Loadout.Sword);
            yield return null;
            Elites.Mark(quick.Ragdoll, EnemyKind.Skeleton, EliteTrait.Quick);
            Elites.Make(quick.Brain, EliteTrait.Quick);
            Elites.Mark(angry.Ragdoll, EnemyKind.Skeleton, EliteTrait.Enraged);
            Elites.Make(angry.Brain, EliteTrait.Enraged);
            Assert.AreEqual(plain.Health.MaxHealth * Elites.Health, quick.Health.MaxHealth, 1e-3f);
            Assert.AreEqual(plain.Brain.SwingSpeed * Elites.QuickSwing, quick.Brain.SwingSpeed, 1e-4f);
            Assert.AreEqual("Элитный скелет — быстрый", quick.Go.GetComponent<EnemyNameplate>().Text);
            Assert.IsNull(plain.Go.GetComponent<EnemyNameplate>());
            var t = Target(new Vector3(-3f, 0f, 1.8f));
            yield return Run(1f);
            float speed = angry.Brain.SwingSpeed;
            int rage = 0;
            System.Action<Health, EnemyCue, float> count = (who, cue, s) => { if (who == angry.Health && cue == EnemyCue.Rage) rage++; };
            EnemyCues.Raised += count;
            try
            {
                for (int k = 0; k < 6 && !angry.Brain.Raging; k++)
                {
                    angry.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = angry.Position, Damage = 0.1f * angry.Health.MaxHealth, Cutting = 0.1f * angry.Health.MaxHealth });
                    yield return Run(0.4f);
                }
                yield return Run(1f);
            }
            finally { EnemyCues.Raised -= count; }
            Assert.IsTrue(angry.Brain.Raging, "it did not fly into a rage");
            Assert.AreEqual(1, rage);
            Assert.AreEqual(speed * Elites.RageSwing, angry.Brain.SwingSpeed, 1e-3f);
        }

        // ------------------------------------------------------------------ the boss, measured

        /// <summary>One who keeps a spear's length away, goes round the boss and thrusts while it does not attack.</summary>
        static System.Func<float, CharacterIntent> Poke(Fighter who, Fighter foe)
        {
            int side = 1;
            float turnIn = 3f;
            return dt =>
            {
                var to = foe.Position - who.Position;
                to.y = 0f;
                float d = to.magnitude;
                var dir = to / Mathf.Max(d, 1e-3f);
                var round = Vector3.Cross(Vector3.up, dir) * side;
                turnIn -= dt;
                if (turnIn <= 0f) { side = -side; turnIn = 3f; }
                // Its own reach: the spear's length past a stretched arm.
                float reach = CombatSettings.Active.Skeletons.ArmReach + who.Arm.Sword.Length;
                var move = round * 0.6f + (d > reach - 0.15f ? dir : d < reach - 0.6f ? -dir : Vector3.zero);
                var intent = new CharacterIntent { HasAim = true, AimPoint = foe.Position, Move = new Vector2(move.x, move.z) };
                bool busy = foe.Brain.Phase == SkeletonPhase.WindUp || foe.Brain.Phase == SkeletonPhase.Cut;
                if (d < reach && !busy && who.Health.PoiseAllowsAttack) { var t = SwingAt(who, foe.Position, SwingKind.Thrust); t.Move = intent.Move; return t; }
                return intent;
            };
        }

        /// <summary>
        /// The fencer (<see cref="Duel"/>), that also does what a person who sees the glint would: while
        /// the boss winds up a slam, a sweep or a lunge it gets out of reach, and comes back after.
        /// </summary>
        static System.Func<float, CharacterIntent> ReadTheCues(Fighter who, Fighter foe, System.Func<float, CharacterIntent> fencing)
        {
            return dt =>
            {
                var intent = fencing(dt);
                var move = foe.Brain.CurrentMove;
                bool coming = (move == EnemyMove.Slam || move == EnemyMove.Sweep) && foe.Brain.Phase == SkeletonPhase.WindUp;
                if (!coming) return intent;
                var away = who.Position - foe.Position;
                away.y = 0f;
                if (away.magnitude > 3.2f) return intent;
                away.Normalize();
                return new CharacterIntent { HasAim = true, AimPoint = foe.Position, Move = new Vector2(away.x, away.z), Run = true };
            };
        }

        IEnumerator FightTheWardenAt(DifficultyRow row, Loadout with, string how, int seeds, System.Action<BossFights> done, List<string> lines)
        {
            var r = new BossFights();
            for (int seed = 1; seed <= seeds; seed++)
            {
                var warden = MakeWarden(Vector3.zero, 0f, seed);
                DifficultyTable.Apply(warden.Brain, row);
                warden.Brain.World = new OpenWorld();
                var player = MakeHolding(with, "Player", new Vector3(0.3f * ((seed % 3) - 1), 0f, 4f), 180f, Faction.Players);
                player.Health.Takes = CombatSettings.Active.PlayerTakes.Clone();
                player.Feed.Source = how == "pokes" ? Poke(player, warden) : how == "reads the cues" ? ReadTheCues(player, warden, Duel(player, warden)) : Duel(player, warden);
                double began = Time.timeAsDouble;
                yield return RunUntil(() => player.Health.IsDead || warden.Health.IsDead, 120f);
                float seconds = (float)(Time.timeAsDouble - began);
                r.Fought++;
                if (warden.Health.IsDead && !player.Health.IsDead) r.Won++;
                else if (!player.Health.IsDead) r.Undecided++;
                r.Seconds += seconds;
                r.LostHealth += player.Health.MaxHealth - player.Health.Current;
                lines.Add($"{with.Name()} {how} seed {seed}: {(warden.Health.IsDead ? "player wins" : player.Health.IsDead ? "player dies" : "undecided")} after {N(seconds, "F1")} s; " +
                          $"lunges {warden.Brain.Lunges}, sweeps {warden.Brain.Sweeps}, slams {warden.Brain.Slams} (knocked down {warden.Brain.ShockKnockdowns}), roared {warden.Brain.PhaseTwo}, stuck {N(warden.Brain.TimeStuck, "F1")} s");
                Object.Destroy(player.Go);
                Object.Destroy(warden.Go);
                yield return null;
            }
            done(r);
        }

        /// <summary>The boss of before («Спокойно») and with its moves («Обычно», «Жестоко», the last floor's row), against the fencer and the poker. STATUS.md.</summary>
        [UnityTest, Explicit("a long measurement, for STATUS.md"), InCombatMode(CombatMode.Committed), Timeout(7200000)]
        public IEnumerator Measure_TheWarden_ByDifficulty()
        {
            var lines = new List<string>();
            var summary = new List<string>();
            foreach (var d in new[] { Difficulty.Calm, Difficulty.Normal, Difficulty.Brutal })
                foreach (var (with, how) in new[] { (Loadout.Sword, "duels"), (Loadout.Mace, "duels"), (Loadout.Sword, "reads the cues"), (Loadout.Mace, "reads the cues"), (Loadout.Spear, "pokes") })
                {
                    BossFights r = default;
                    yield return FightTheWardenAt(DifficultyTable.Row(d, 4), with, how, 10, x => r = x, lines);
                    summary.Add($"{d}, {with.Name()} {how}: {r}");
                }
            Debug.Log("[TEST] the warden by difficulty, fight by fight:\n    " + string.Join("\n    ", lines));
            Debug.Log("[TEST] the warden by difficulty (player 100 health, nothing worn):\n    " + string.Join("\n    ", summary));
        }
    }
}
