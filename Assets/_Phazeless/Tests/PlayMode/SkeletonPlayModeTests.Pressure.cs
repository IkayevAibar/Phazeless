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
    /// How much enemies threaten: what a player loses a minute against one, two and three of them,
    /// how long they stand about with their target in sight, and how many of their blows only
    /// graze. Neither side can die here (both have a great deal of health), so a fight goes on as
    /// long as it is measured and its number of enemies stays what it was. Scripts, not people:
    /// these numbers are a direction, not a calibration.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>Below this much a blow that lands only grazes.</summary>
        const float GrazeBelow = 3f;

        public struct Pressure
        {
            public float Seconds, Lost, IdleSeconds, EnemySeconds;
            public int Blows, Grazes;
            public float PerMinute => Seconds > 0f ? 60f * Lost / Seconds : 0f;
            public float IdleShare => EnemySeconds > 0f ? IdleSeconds / EnemySeconds : 0f;
            public float GrazeShare => Blows > 0 ? (float)Grazes / Blows : 0f;
            public override string ToString() => System.FormattableString.Invariant(
                $"{PerMinute:F1} health a minute, {Blows} blows ({100f * GrazeShare:F0} % graze), idle in sight {100f * IdleShare:F0} % of the time");
        }

        /// <summary>
        /// A player who guards as the boss tests' fencer does (<see cref="Duel"/>), always against
        /// the nearest enemy.
        /// </summary>
        static System.Func<float, CharacterIntent> GuardAgainstAll(Fighter who, List<Fighter> foes)
        {
            var duels = new Dictionary<Fighter, System.Func<float, CharacterIntent>>();
            return dt =>
            {
                Fighter nearest = null;
                float best = float.PositiveInfinity;
                foreach (var f in foes)
                {
                    if (f.Health.IsDead) continue;
                    float d = Flat(f.Position, who.Position);
                    if (d < best) { best = d; nearest = f; }
                }
                if (nearest == null) return new CharacterIntent();
                if (!duels.TryGetValue(nearest, out var duel)) duels[nearest] = duel = Duel(who, nearest);
                return duel(dt);
            };
        }

        /// <summary>
        /// One fight of <paramref name="seconds"/>: a player made by <paramref name="how"/> against
        /// enemies holding <paramref name="holds"/>, set out round it at 3.5 m.
        /// <paramref name="prepare"/> is called on every enemy once it is made.
        /// </summary>
        IEnumerator MeasurePressure(string how, Loadout[] holds, int seed, float seconds, System.Action<Fighter> prepare, System.Action<Pressure> done)
        {
            var foes = new List<Fighter>();
            var player = MakeHolding(Loadout.Sword, "Player", Vector3.zero, 0f, Faction.Players);
            player.Health.Takes = CombatSettings.Active.PlayerTakes.Clone();
            player.Health.MaxHealth = 100000f;
            for (int i = 0; i < holds.Length; i++)
            {
                float yaw = (i - (holds.Length - 1) * 0.5f) * 50f;
                var at = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * 3.5f;
                var e = MakeEnemy(EnemyKind.Skeleton, at, yaw + 180f, seed * 7 + i, holds[i]);
                e.Health.MaxHealth = 100000f;
                prepare?.Invoke(e);
                foes.Add(e);
            }
            player.Feed.Source = how == "walks in" ? Hunt(player, foes[0])
                : how == "stands" ? (_ => new CharacterIntent { HasAim = true, AimPoint = foes[0].Position })
                : GuardAgainstAll(player, foes);
            var r = new Pressure();
            player.Health.Damaged += (hit, final) =>
            {
                r.Lost += final;
                r.Blows++;
                if (final < GrazeBelow) r.Grazes++;
            };
            yield return Run(1f); // they notice it, and stand
            r.Lost = 0f;
            r.Blows = r.Grazes = 0;
            yield return Run(seconds, () =>
            {
                r.Seconds += Time.deltaTime;
                foreach (var f in foes)
                {
                    r.EnemySeconds += Time.deltaTime;
                    if (IdleInSight(f, player)) r.IdleSeconds += Time.deltaTime;
                }
            });
            Object.Destroy(player.Go);
            foreach (var f in foes) Object.Destroy(f.Go);
            yield return null;
            done(r);
        }

        /// <summary>Its target in sight and near, and it neither swings nor walks.</summary>
        static bool IdleInSight(Fighter enemy, Fighter target)
        {
            var b = enemy.Brain;
            if (b.Target != target.Health || Flat(enemy.Position, target.Position) > 4f) return false;
            if (b.Phase == SkeletonPhase.Down || b.Phase == SkeletonPhase.WindUp || b.Phase == SkeletonPhase.Cut || enemy.Arm.IsSwinging) return false;
            return enemy.Ragdoll.HorizontalVelocity.magnitude < 0.3f;
        }

        static Pressure Add(Pressure a, Pressure b) => new Pressure
        {
            Seconds = a.Seconds + b.Seconds, Lost = a.Lost + b.Lost, IdleSeconds = a.IdleSeconds + b.IdleSeconds, EnemySeconds = a.EnemySeconds + b.EnemySeconds,
            Blows = a.Blows + b.Blows, Grazes = a.Grazes + b.Grazes,
        };

        /// <summary>The scenes of the measurement: who the player is, and what the enemies hold.</summary>
        static readonly (string how, Loadout[] holds)[] PressureScenes =
        {
            ("guards", new[] { Loadout.Sword }),
            ("guards", new[] { Loadout.Sword, Loadout.Mace }),
            ("guards", new[] { Loadout.Sword, Loadout.MaceShield, Loadout.Halberd }),
            ("walks in", new[] { Loadout.Halberd }),
            ("walks in", new[] { Loadout.Spear }),
            ("walks in", new[] { Loadout.Sword }),
        };

        static string SceneName((string how, Loadout[] holds) scene)
        {
            var names = new List<string>();
            foreach (var l in scene.holds) names.Add(l.Name());
            return $"{scene.how} vs {scene.holds.Length} ({string.Join(", ", names)})";
        }

        IEnumerator MeasureAllPressure(string label, int seeds, float seconds, System.Action<Fighter> prepare)
        {
            var lines = new List<string>();
            foreach (var scene in PressureScenes)
            {
                var sum = new Pressure();
                for (int seed = 1; seed <= seeds; seed++)
                {
                    Pressure one = default;
                    yield return MeasurePressure(scene.how, scene.holds, seed, seconds, prepare, x => one = x);
                    sum = Add(sum, one);
                }
                lines.Add(SceneName(scene) + ": " + sum);
            }
            Debug.Log($"[TEST] pressure, {label} ({seeds} seeds x {seconds:F0} s):\n    " + string.Join("\n    ", lines));
            AssertNoErrors("pressure " + label);
        }

        /// <summary>The numbers in STATUS.md (run by name): «Спокойно» (as it was), and «Обычно» and «Жестоко» on the first and the last floor.</summary>
        [UnityTest, Explicit("a long measurement, for STATUS.md"), InCombatMode(CombatMode.Committed), Timeout(7200000)]
        public IEnumerator Measure_Pressure_AsItWas()
        {
            yield return MeasureAllPressure("as it was", 6, 40f, null);
        }

        [UnityTest, Explicit("a long measurement, for STATUS.md"), InCombatMode(CombatMode.Committed), Timeout(7200000)]
        public IEnumerator Measure_Pressure_ByDifficulty()
        {
            foreach (var (d, floor) in new[] { (Difficulty.Calm, 0), (Difficulty.Normal, 0), (Difficulty.Normal, 4), (Difficulty.Brutal, 0), (Difficulty.Brutal, 4) })
            {
                var row = DifficultyTable.Row(d, floor);
                yield return MeasureAllPressure($"{d}, floor {floor + 1}: {row}", 6, 40f, e => DifficultyTable.Apply(e.Brain, row));
            }
        }
    }
}
