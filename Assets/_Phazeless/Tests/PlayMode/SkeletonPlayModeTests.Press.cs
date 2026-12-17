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
    /// <summary>
    /// Enemies that press as a group (a row of the difficulty table that has <see cref="DifficultyRow.Attackers"/>):
    /// turns, going round, the close shove, no standing about; and that «Спокойно» is what it was.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        static DifficultyRow NormalFirst => DifficultyTable.Row(Difficulty.Normal, 0);

        [Test]
        public void Difficulty_TheTable_CalmIsAsBefore_AndItGrows()
        {
            var calm = DifficultyTable.Row(Difficulty.Calm, 3);
            Assert.IsFalse(calm.Presses);
            Assert.That(calm.Skill, Is.LessThan(0f), "calm keeps the skill as set");
            Assert.AreEqual(1f, calm.Health);
            Assert.AreEqual(1f, calm.Damage);
            Assert.AreEqual(1f, calm.SwingSpeed);
            Assert.AreEqual(0, calm.ElitePercent);
            Assert.AreEqual(0, calm.BrutePercent);
            Assert.AreEqual(1f, calm.FloorHeal);
            foreach (var d in new[] { Difficulty.Normal, Difficulty.Brutal })
            {
                var first = DifficultyTable.Row(d, 0);
                var last = DifficultyTable.Row(d, 4);
                Assert.IsTrue(first.Presses, d.ToString());
                Assert.That(first.Skill, Is.GreaterThan(CombatSettings.Active.Skeletons.Skill), d + ": floor 1 is no harder than before");
                Assert.That(last.Skill, Is.GreaterThan(first.Skill));
                Assert.That(last.Health, Is.GreaterThan(first.Health));
                Assert.That(last.Damage, Is.GreaterThan(first.Damage));
                Assert.That(last.Attackers, Is.GreaterThanOrEqualTo(first.Attackers));
                Assert.AreEqual(0, first.ElitePercent, d + ": no elites on the first floor");
                Assert.That(last.ElitePercent, Is.GreaterThan(0));
            }
            Assert.That(DifficultyTable.Row(Difficulty.Normal, 0).FloorHeal, Is.InRange(0.01f, 0.99f));
            Assert.AreEqual(0f, DifficultyTable.Row(Difficulty.Brutal, 0).FloorHeal);
            for (int f = 0; f < 5; f++)
            {
                var n = DifficultyTable.Row(Difficulty.Normal, f);
                var b = DifficultyTable.Row(Difficulty.Brutal, f);
                Assert.That(b.Skill, Is.GreaterThan(n.Skill));
                Assert.That(b.Health, Is.GreaterThan(n.Health));
                Assert.That(b.Damage, Is.GreaterThan(n.Damage));
                Assert.That(b.Attackers, Is.GreaterThan(n.Attackers));
            }
            Assert.AreEqual(DifficultyTable.Row(Difficulty.Normal, 4).Skill, DifficultyTable.Row(Difficulty.Normal, 9).Skill, "below the table: its last row");
            // The command line.
            Assert.AreEqual(Difficulty.Brutal, DifficultyTable.FromCommandLine(new[] { "x", "-phazelessDifficulty", "brutal" }, out string problem));
            Assert.IsNull(problem);
            Assert.IsNull(DifficultyTable.FromCommandLine(new[] { "x", "-phazelessDifficulty", "hard" }, out problem));
            Assert.IsNotNull(problem);
            Assert.IsNull(DifficultyTable.FromCommandLine(new[] { "x" }, out problem));
            Assert.IsNull(problem);
            Assert.AreEqual(Difficulty.Calm, DifficultyTable.Current, "tests run at «Спокойно» unless they say otherwise");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Difficulty_Calm_WritesNothing_ARowWritesItsNumbers()
        {
            var a = MakeSkeleton("Calm", Vector3.zero, 0f, 3);
            var b = MakeSkeleton("Normal", new Vector3(4f, 0f, 0f), 0f, 3);
            yield return null;
            float skill = a.Brain.Skill, health = a.Health.MaxHealth, swing = a.Brain.SwingSpeed;
            DifficultyTable.Apply(a.Brain, DifficultyTable.Calm);
            Assert.AreEqual(skill, a.Brain.Skill);
            Assert.AreEqual(health, a.Health.MaxHealth);
            Assert.AreEqual(swing, a.Brain.SwingSpeed);
            Assert.AreEqual(1f, a.Arm.StrikeBonus);
            Assert.IsFalse(a.Brain.Pressure.Presses);
            var row = DifficultyTable.Row(Difficulty.Normal, 4);
            DifficultyTable.Apply(b.Brain, row);
            Assert.AreEqual(row.Skill, b.Brain.Skill);
            Assert.AreEqual(health * row.Health, b.Health.MaxHealth, 1e-3f);
            Assert.AreEqual(swing * row.SwingSpeed, b.Brain.SwingSpeed, 1e-4f);
            Assert.AreEqual(row.Damage, b.Arm.StrikeBonus);
            Assert.IsTrue(b.Brain.Pressure.Presses);
        }

        /// <summary>
        /// Nothing any enemy does can hurt sooner than <see cref="DifficultyTable.ShortestWindUp"/>
        /// after it begins, at the fastest swing speed of the table, with whatever any kind may hold;
        /// a heavy blow takes longer than a cut.
        /// </summary>
        [Test]
        public void Difficulty_EveryWindUp_IsLongEnoughToSee_AtTheFastestRow()
        {
            var settings = CombatSettings.Active;
            float fastest = 0f, slowestHeavy = float.PositiveInfinity;
            var lines = new List<string>();
            foreach (var kind in Enemies.All)
                foreach (var loadout in kind.Holds)
                {
                    var stats = Weapons.Of(loadout.Weapon()).Stats(settings);
                    var swing = new CommittedSwing(settings.Swings, stats);
                    // The fastest it can ever be: the table's fastest row, and an elite's quickness or rage (ordinary enemies), or the boss's second phase.
                    float own = kind.IsBoss ? SkeletonBrain.MoveTuning.PhaseTwoSpeed : kind.Kind == EnemyKind.Skeleton || kind.Kind == EnemyKind.Ghoul ? Mathf.Max(Elites.QuickSwing, Elites.RageSwing) : 1f; // (an elite has one trait)
                    float speed = kind.SwingSpeed * (kind.SwingGrows ? DifficultyTable.FastestSwing : 1f) * own;
                    foreach (var s in new[] { SwingKind.Forehand, SwingKind.Thrust, SwingKind.Heavy })
                    {
                        float t = SkeletonBrain.WindUpOf(swing, s, speed);
                        if (s == SwingKind.Heavy) slowestHeavy = Mathf.Min(slowestHeavy, t);
                        if (fastest == 0f || t < fastest) fastest = t;
                        Assert.That(t, Is.GreaterThanOrEqualTo(DifficultyTable.ShortestWindUp), $"{kind.Name} with {loadout}: a {s} hurts {t:F2} s after it begins");
                        if (s == SwingKind.Heavy) Assert.That(t, Is.GreaterThan(SkeletonBrain.WindUpOf(swing, SwingKind.Forehand, speed)), $"{kind.Name} with {loadout}: the heavy blow is no slower to come");
                    }
                    lines.Add($"{kind.Name} {loadout}: cut {SkeletonBrain.WindUpOf(swing, SwingKind.Forehand, speed):F2} s, thrust {SkeletonBrain.WindUpOf(swing, SwingKind.Thrust, speed):F2} s, heavy {SkeletonBrain.WindUpOf(swing, SwingKind.Heavy, speed):F2} s");
                }
            Debug.Log($"[TEST] wind-ups at the fastest row (x{DifficultyTable.FastestSwing:F2}): shortest {fastest:F2} s, shortest heavy {slowestHeavy:F2} s\n    " + string.Join("\n    ", lines));
        }


        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Press_NoMoreThanItsTurnsAttackAtOnce_AndTheOthersGoRound()
        {
            var row = NormalFirst; // two at once
            var target = MakeCharacter("Target", Vector3.zero, 0f, Faction.Players);
            target.Health.MaxHealth = 100000f;
            target.Feed.Source = _ => new CharacterIntent();
            var foes = new List<Fighter>();
            for (int i = 0; i < 4; i++)
            {
                var at = Quaternion.Euler(0f, -30f + 20f * i, 0f) * Vector3.forward * 3.2f;
                var e = MakeEnemy(EnemyKind.Skeleton, at, 180f - 30f + 20f * i, 11 + i, Loadout.Sword);
                e.Health.MaxHealth = 100000f;
                DifficultyTable.Apply(e.Brain, row);
                foes.Add(e);
            }
            int most = 0, frames = 0, overlap = 0;
            float spread = 0f;
            int spreadSamples = 0;
            yield return Run(2f);
            yield return Run(25f, () =>
            {
                int now = 0;
                foreach (var f in foes)
                    if (f.Brain.Phase == SkeletonPhase.WindUp || f.Brain.Phase == SkeletonPhase.Cut) now++;
                most = Mathf.Max(most, now);
                frames++;
                if (now >= 2) overlap++;
                // How far round the target they stand: the largest gap between two of them, in degrees.
                var angles = new List<float>();
                foreach (var f in foes)
                {
                    var d = f.Position - target.Position;
                    angles.Add(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg);
                }
                angles.Sort();
                float gap = 360f - (angles[angles.Count - 1] - angles[0]);
                for (int i = 1; i < angles.Count; i++) gap = Mathf.Max(gap, angles[i] - angles[i - 1]);
                spread += 360f - gap;
                spreadSamples++;
            });
            int waited = 0;
            foreach (var f in foes) waited += f.Brain.WaitedForATurn;
            Debug.Log($"[TEST] press: at most {most} attacking at once (turns {row.Attackers}), two or more {100f * overlap / frames:F0} % of the time; they stand over {spread / spreadSamples:F0} degrees round the target; {waited} times one waited for a turn");
            Assert.That(most, Is.LessThanOrEqualTo(row.Attackers));
            Assert.That(overlap, Is.GreaterThan(0), "never two at once");
            Assert.That(spread / spreadSamples, Is.GreaterThan(120f), "they queue in front of it");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Press_ATargetInsideALongWeapon_IsShovedOff_AndHurt()
        {
            var lines = new List<string>();
            float[] inside = new float[2], lost = new float[2];
            for (int i = 0; i < 2; i++)
            {
                bool presses = i == 1;
                var e = MakeEnemy(EnemyKind.Skeleton, Vector3.zero, 0f, 5, Loadout.Halberd);
                e.Health.MaxHealth = 100000f;
                if (presses) DifficultyTable.Apply(e.Brain, NormalFirst);
                var walker = MakeCharacter("Walker", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
                walker.Health.MaxHealth = 100000f;
                walker.Feed.Source = WalkInto(walker, e);
                float limit = 0f;
                yield return Run(1f);
                limit = CombatSettings.Active.Skeletons.ArmReach + Mathf.Lerp(e.Arm.Sword.BladeStart, e.Arm.Sword.Length, e.Arm.Sword.Stats.HeadStart) - 0.4f;
                yield return Run(20f, () => { if (Flat(e.Position, walker.Position) < limit) inside[i] += Time.deltaTime; });
                lines.Add($"{(presses ? "presses" : "as before")}: inside its head {inside[i]:F1} s of 20, {e.Brain.CloseShoves} shoves, {e.Brain.AttacksStarted} attacks, walker lost {walker.Health.MaxHealth - walker.Health.Current:F0}");
                lost[i] = walker.Health.MaxHealth - walker.Health.Current;
                if (presses) Assert.That(e.Brain.CloseShoves, Is.GreaterThan(0), "it never shoved");
                Object.Destroy(e.Go);
                Object.Destroy(walker.Go);
                yield return null;
            }
            Debug.Log("[TEST] press, a walker inside a halberd: " + string.Join("; ", lines));
            // Walking into it is not free any more (one that keeps walking in cannot be kept off for long).
            Assert.That(lost[1], Is.GreaterThan(lost[0]));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Press_ItDoesNotStandAboutWithItsTargetInSight()
        {
            var idle = new float[2];
            for (int i = 0; i < 2; i++)
            {
                var foes = new List<Fighter>();
                var target = MakeCharacter("Target", Vector3.zero, 0f, Faction.Players);
                target.Health.MaxHealth = 100000f;
                for (int k = 0; k < 3; k++)
                {
                    var e = MakeEnemy(EnemyKind.Skeleton, Quaternion.Euler(0f, -40f + 40f * k, 0f) * Vector3.forward * 3.5f, 180f - 40f + 40f * k, 21 + k, Loadout.Sword);
                    e.Health.MaxHealth = 100000f;
                    if (i == 1) DifficultyTable.Apply(e.Brain, NormalFirst);
                    foes.Add(e);
                }
                target.Feed.Source = GuardAgainstAll(target, foes);
                yield return Run(2f);
                float before = 0f;
                foreach (var f in foes) before += f.Brain.IdleInSight;
                yield return Run(25f);
                foreach (var f in foes) idle[i] += f.Brain.IdleInSight;
                idle[i] = (idle[i] - before) / (3f * 25f);
                foreach (var f in foes) Object.Destroy(f.Go);
                Object.Destroy(target.Go);
                yield return null;
            }
            Debug.Log($"[TEST] press: three stand idle in sight {100f * idle[0]:F0} % of the time as before, {100f * idle[1]:F0} % pressing");
            Assert.That(idle[1], Is.LessThan(idle[0]));
        }
    }
}
