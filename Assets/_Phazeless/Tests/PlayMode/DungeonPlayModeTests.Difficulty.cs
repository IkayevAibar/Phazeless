using System.Collections;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Menu;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The run's difficulty: what its enemies are made, what a new floor gives back, what the menu remembers.</summary>
    public partial class DungeonPlayModeTests
    {
        static void Wound(GameObject player, float damage)
        {
            var health = player.GetComponent<Health>();
            health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = player.transform.position, Damage = damage, Cutting = damage });
        }

        /// <summary>
        /// What the stairs give back: «Спокойно» all (a new body, as before), «Обычно» a third of what
        /// was lost, «Жестоко» nothing.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Difficulty_ANewFloor_GivesBackItsShareOfTheHealthLost()
        {
            foreach (var d in new[] { Difficulty.Calm, Difficulty.Normal, Difficulty.Brutal })
            {
                DifficultyTable.Current = d;
                var boot = MakeBootstrap(7);
                yield return Run(1f);
                Assert.AreEqual(d, boot.Run.Level, "the run is not at the difficulty it was begun at");
                Wound(boot.Player, 45f);
                yield return Run(0.5f);
                var before = boot.Player.GetComponent<Health>();
                float had = before.Current / before.MaxHealth;
                Assert.That(had, Is.LessThan(0.8f));
                Assert.IsTrue(boot.Run.NextFloor());
                yield return Run(1f);
                var after = boot.Player.GetComponent<Health>();
                Assert.AreNotSame(before, after, "the player is made anew on a new floor");
                float share = DifficultyTable.Row(d, 0).FloorHeal;
                float expected = Mathf.Min(1f, had + share * (1f - had));
                Debug.Log($"[TEST] difficulty {d}: had {had:F2} of its health, after the stairs {after.Current / after.MaxHealth:F2} (expected {expected:F2})");
                Assert.AreEqual(expected, after.Current / after.MaxHealth, 0.02f, d.ToString());
                // ... and the enemies of the new floor are made by its row.
                var row = DifficultyTable.Row(d, 1);
                foreach (var list in boot.Run.Skeletons)
                    foreach (var s in list)
                        Assert.AreEqual(row.Presses, s.Pressure.Presses, $"{d}: {s.name}");
                Object.Destroy(boot.Player);
                Object.Destroy(boot.gameObject);
                yield return null;
            }
            DifficultyTable.Current = Difficulty.Calm;
            AssertNoErrors("floor heal");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Difficulty_TheEnemiesOfARoom_AreMadeByTheRowOfTheirFloor()
        {
            DifficultyTable.Current = Difficulty.Brutal;
            var boot = MakeBootstrap(11, noEnemies: false);
            yield return Run(0.5f);
            var row = DifficultyTable.Row(Difficulty.Brutal, 0);
            int n = 0;
            foreach (var list in boot.Run.Skeletons)
                foreach (var s in list)
                {
                    n++;
                    Assert.IsTrue(s.Pressure.Presses);
                    Assert.AreEqual(row.Attackers, s.Pressure.Attackers);
                    if (s.Kind == EnemyKind.Skeleton)
                    {
                        Assert.AreEqual(row.Skill, s.Skill, 1e-4f);
                        Assert.AreEqual(row.Damage, s.GetComponent<SwordArmController>().StrikeBonus, 1e-4f);
                    }
                }
            Assert.That(n, Is.GreaterThan(0));
            Object.Destroy(boot.Player);
            Object.Destroy(boot.gameObject);
            DifficultyTable.Current = Difficulty.Calm;
            yield return null;
        }

        [Test]
        public void Difficulty_TheMenuRemembersIt_InTheSettingsFile()
        {
            Assert.AreEqual(Difficulty.Normal, new GameSettings().Difficulty, "the default");
            Assert.AreEqual(Difficulty.Normal, GameSettings.Read("volume=0.5").Difficulty, "a file from before");
            var s = new GameSettings { Difficulty = Difficulty.Brutal };
            StringAssert.Contains("difficulty=2", s.Write());
            Assert.AreEqual(Difficulty.Brutal, GameSettings.Read(s.Write()).Difficulty);
            Assert.AreEqual(Difficulty.Calm, GameSettings.Read("difficulty=0").Difficulty);
            Assert.AreEqual(Difficulty.Normal, GameSettings.Read("difficulty=7").Difficulty, "nonsense");
            Assert.AreEqual("Спокойно", DifficultyTable.Title(Difficulty.Calm));
            Assert.AreEqual("Обычно", DifficultyTable.Title(Difficulty.Normal));
            Assert.AreEqual("Жестоко", DifficultyTable.Title(Difficulty.Brutal));
        }
    }
}
