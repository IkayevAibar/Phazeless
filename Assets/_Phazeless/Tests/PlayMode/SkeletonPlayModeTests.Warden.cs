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
    /// The boss (EnemyKind.Warden), one against one player with 100 health and nothing worn, as on
    /// the last floor of a run alone: the script that fights with some sense (keeps its distance,
    /// lets the automatic guard work, strikes into openings: <see cref="Duel"/>) and the one that
    /// only holds attack (<see cref="Hunt"/>, the autopilot's way), each with the weapons one has or
    /// finds. Every fight from a seed.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        Fighter MakeWarden(Vector3 position, float yaw, int seed)
        {
            var w = MakeEnemy(EnemyKind.Warden, position, yaw, seed);
            if (ArmourSettings.InUse) Armour.On(w.Go).Wear(Enemies.Boss.Wears);
            return w;
        }

        public struct BossFights
        {
            public int Fought, Won, Undecided;
            public float Seconds, LostHealth;
            public override string ToString() =>
                $"{Won}/{Fought} won ({Undecided} undecided), {(Fought > 0 ? Seconds / Fought : 0f):F1} s a fight, {(Fought > 0 ? LostHealth / Fought : 0f):F0} health lost a fight";
        }

        IEnumerator FightTheWarden(Loadout with, bool duels, int seeds, float limit, System.Action<BossFights> done, List<string> lines)
        {
            var r = new BossFights();
            for (int seed = 1; seed <= seeds; seed++)
            {
                var warden = MakeWarden(Vector3.zero, 0f, seed);
                var player = MakeHolding(with, "Player", new Vector3(0.3f * ((seed % 3) - 1), 0f, 4f), 180f, Faction.Players);
                player.Health.Takes = CombatSettings.Active.PlayerTakes.Clone();
                player.Feed.Source = duels ? Duel(player, warden) : Hunt(player, warden);
                double began = Time.timeAsDouble;
                yield return RunUntil(() => player.Health.IsDead || warden.Health.IsDead, limit);
                float seconds = (float)(Time.timeAsDouble - began);
                r.Fought++;
                if (warden.Health.IsDead && !player.Health.IsDead) r.Won++;
                else if (!player.Health.IsDead) r.Undecided++;
                r.Seconds += seconds;
                r.LostHealth += player.Health.MaxHealth - player.Health.Current;
                lines.Add($"{with.Name()} {(duels ? "duels" : "holds attack")} seed {seed}: {(warden.Health.IsDead ? "player wins" : player.Health.IsDead ? "player dies" : "undecided")} after {N(seconds, "F1")} s; " +
                          $"player {N(player.Health.Wounds, "F0")}/{N(player.Health.Daze, "F0")}, warden {N(warden.Health.Wounds, "F0")}/{N(warden.Health.Daze, "F0")}; knocked down {player.Health.PoiseCollapses} and {warden.Health.PoiseCollapses}");
                Object.Destroy(player.Go);
                Object.Destroy(warden.Go);
                yield return null;
            }
            done(r);
        }

        [Test]
        public void Warden_IsTheBoss_BiggerThanASkeleton_WithMoreHealth_AndAHeavyWeapon()
        {
            var boss = Enemies.Boss;
            Assert.AreEqual(EnemyKind.Warden, boss.Kind);
            Assert.IsTrue(boss.IsBoss);
            Assert.IsFalse(Enemies.Of(EnemyKind.Skeleton).IsBoss || Enemies.Of(EnemyKind.Ghoul).IsBoss, "more than one boss");
            Assert.That(boss.MaxHealth, Is.GreaterThanOrEqualTo(2f * Enemies.Of(EnemyKind.Skeleton).MaxHealth), "no tougher than two skeletons");
            Assert.That(boss.PoiseLoss, Is.LessThan(1f), "as easily put off balance as a skeleton");
            Assert.That(boss.Shape[BodyPartId.Chest].x, Is.GreaterThan(1.1f), "no broader than a skeleton");
            Assert.AreEqual(1, boss.Holds.Length);
            Assert.IsTrue(boss.Holds[0].IsTwoHanded(), "a light weapon");
            Assert.IsFalse(boss.Wears.Nothing, "no armour");
            Assert.IsFalse(string.IsNullOrEmpty(boss.Title));
        }

        /// <summary>
        /// The gate, in every run of the suite: a player who fights well beats the boss now and then,
        /// with the sword it begins with or with a mace. A seed does not give the same fight in
        /// another place of the suite (what ran before changes the physics a little), and one run of
        /// 8 or 10 fights may be well above or below another (with the sword 1 to 5 of these 10 were
        /// seen): the test asks for 2 wins of the 18 together, far below what was measured
        /// (STATUS.md), so that it fails when the boss cannot be beaten and not by bad luck.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(1800000)]
        public IEnumerator Warden_IsBeatable_ByALonePlayerWhoFightsWell()
        {
            var lines = new List<string>();
            BossFights sword = default, mace = default;
            yield return FightTheWarden(Loadout.Sword, true, 10, 120f, x => sword = x, lines);
            yield return FightTheWarden(Loadout.Mace, true, 8, 120f, x => mace = x, lines);
            string what = $"sword: {sword}; mace: {mace}";
            Debug.Log("[TEST] the warden, the gate: " + what + "\n    " + string.Join("\n    ", lines));
            Assert.That(sword.Won + mace.Won, Is.GreaterThanOrEqualTo(2), "a player who fights well hardly ever beats the boss: " + what);
            AssertNoErrors("the warden's gate");
        }

        /// <summary>The numbers in STATUS.md: run by name (minutes in fast mode, hours in real time).</summary>
        [UnityTest, Explicit("a long measurement, for STATUS.md"), InCombatMode(CombatMode.Committed), Timeout(7200000)]
        public IEnumerator Measure_TheWarden_AgainstALonePlayer_WhoFightsWell_IsBeatable()
        {
            var lines = new List<string>();
            var results = new Dictionary<string, BossFights>();
            const int Seeds = 20;
            foreach (var (with, duels) in new[]
            {
                (Loadout.Sword, true), (Loadout.Mace, true), (Loadout.Axe, true), (Loadout.MaceShield, true), (Loadout.Greatsword, true),
                (Loadout.Sword, false), (Loadout.Mace, false),
            })
            {
                BossFights r = default;
                yield return FightTheWarden(with, duels, Seeds, 120f, x => r = x, lines);
                results[$"{with.Name()} {(duels ? "duels" : "holds attack")}"] = r;
            }
            Debug.Log("[TEST] the warden, fight by fight:\n    " + string.Join("\n    ", lines));
            var summary = new List<string>();
            foreach (var p in results) summary.Add($"{p.Key}: {p.Value}");
            Debug.Log("[TEST] the warden against a lone player (100 health, nothing worn):\n    " + string.Join("\n    ", summary));
            // A lone player who fights well wins with what it begins with at least now and then, and with the best of what it may find more often than not.
            int best = 0;
            foreach (var p in results) if (p.Key.EndsWith("duels")) best = Mathf.Max(best, p.Value.Won);
            Assert.That(best, Is.GreaterThanOrEqualTo(Seeds / 2), "a player who fights well cannot beat the boss with anything:\n" + string.Join("\n", summary));
            Assert.That(results["sword duels"].Won, Is.GreaterThanOrEqualTo(1), "with the sword one begins with, the boss cannot be beaten:\n" + string.Join("\n", summary));
            AssertNoErrors("the warden");
        }
    }
}
