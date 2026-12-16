using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Corners of the Committed combat mode that a review found open. Each of these failed before its fix.</summary>
    public partial class SkeletonPlayModeTests
    {
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Revive_MakesTheGuardWholeToo()
        {
            var a = MakeCharacter("Fallen", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.5f);
            a.Arm.AbsorbBlow(1000f);
            Assert.IsTrue(a.Arm.GuardBroken);
            Hit(a, 0f, 1000f);
            Assert.IsTrue(a.Health.IsDead);
            yield return Run(0.3f);
            a.Health.Revive();
            Assert.AreEqual(1f, a.Arm.GuardStability);
            Assert.IsFalse(a.Arm.GuardBroken);
            Assert.AreEqual(0f, a.Arm.Swing.LockLeft);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Committed_OneSwing_HurtsACharacterOnce_HoweverLongItLasts()
        {
            // Slow swings through a body that does not give way, and a blade that could hurt again after a
            // twentieth of a second: only the rule keeps it to one blow a swing.
            int swings = 0, hitting = 0, most = 0;
            foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy, SwingKind.Thrust })
                foreach (float distance in new[] { 1.1f, 1.25f, 1.4f })
                {
                    var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead);
                    var d = MakeCharacter("Target", new Vector3(0f, 0f, distance), 180f, Faction.Players, false);
                    d.Health.MaxHealth = 100000f;
                    a.Arm.SwingSpeed = 0.55f;
                    a.Arm.Sword.HitCooldown = 0.05f;
                    a.Arm.Sword.DamageRules.MinCountedDamage = 0.2f;
                    yield return Run(0.7f);
                    int hits = 0;
                    a.Arm.Sword.Hit += (h, t, final) => hits++;
                    a.Feed.Source = OneSwing(a, () => d.Position, kind);
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 5f);
                    swings++;
                    if (hits > 0) hitting++;
                    most = Mathf.Max(most, hits);
                    Object.Destroy(a.Go);
                    Object.Destroy(d.Go);
                    yield return null;
                }
            Debug.Log($"[TEST] review: {hitting} of {swings} slow swings hit, at most {most} time(s) each");
            Assert.That(hitting, Is.GreaterThan(swings / 2));
            Assert.AreEqual(1, most);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_TheNextSwing_HurtsAgain()
        {
            var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead);
            var d = MakeCharacter("Target", new Vector3(0f, 0f, 1.35f), 180f, Faction.Players, false);
            d.Health.MaxHealth = 100000f;
            d.Health.PoiseRules.CollapsePoise = 0f;
            yield return Run(0.7f);
            var at = new List<int>();
            a.Arm.Sword.Hit += (h, t, final) => at.Add(a.Arm.Swing.Count);
            a.Feed.Source = _ => new CharacterIntent { Attack = true, HasAim = true, AimPoint = d.Position };
            yield return RunUntil(() => a.Arm.Swing.Count >= 5, 10f);
            Assert.That(at.Count, Is.GreaterThanOrEqualTo(3));
            CollectionAssert.AllItemsAreUnique(at);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_AutoParry_AnswersEnemies_NotAFriendsSwing()
        {
            foreach (var side in new[] { Faction.Undead, Faction.Players })
            {
                var a = MakeCharacter("Attacker", Vector3.zero, 0f, side);
                var d = MakeCharacter("Defender", new Vector3(0f, 0f, 1.45f), 180f, Faction.Players);
                d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
                yield return Run(0.7f);
                a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Forehand);
                yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
                Assert.AreEqual(side == Faction.Undead ? 1 : 0, d.Arm.Parries, $"a swing of {side}");
                Object.Destroy(a.Go);
                Object.Destroy(d.Go);
                yield return null;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_AShove_BreaksASwingOff()
        {
            foreach (bool shoved in new[] { true, false })
            {
                var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Players);
                yield return Run(0.7f);
                a.Feed.Source = OneSwing(a, () => new Vector3(0f, 0f, 4f), SwingKind.Forehand);
                yield return RunUntil(() => a.Arm.IsSwinging && a.Arm.Swing.Progress > 0.35f, 2f);
                Assert.IsTrue(a.Arm.Sword.CanDamage);
                if (shoved) a.Ragdoll.ApplyImpact(BodyPartId.Chest, Vector3.right * 3f);
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
                Assert.AreEqual(!shoved, a.Arm.IsSwinging);
                Assert.AreEqual(!shoved, a.Arm.Sword.CanDamage);
                Assert.AreEqual(1f, a.Health.Poise, "a shove takes no poise");
                Object.Destroy(a.Go);
                yield return null;
            }
        }

        /// <summary>The n-th number of the parry's dice for a seed (the generator of SwordArmController.NextParryRandom).</summary>
        static float ParryDice(int seed, int n)
        {
            uint x = unchecked((uint)seed * 2654435761u + 0x9E3779B9u) | 1u;
            for (int i = 0; i < n; i++)
            {
                x ^= x << 13;
                x ^= x >> 17;
                x ^= x << 5;
            }
            return (x & 0xFFFFFF) / 16777216f;
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Committed_ParryChance_IsThrownOncePerSwing_AlsoWhenTwoSwingAtOnce()
        {
            // Seeds whose first two throws decline one swing and accept the other: whichever is nearer,
            // one of the two has to be answered, and no third throw may change it.
            var seeds = new List<int>();
            for (int s = 1; seeds.Count < 4; s++)
                if (ParryDice(s, 1) >= 0.5f && ParryDice(s, 2) < 0.5f) seeds.Add(s);
            // And seeds that decline both, but would accept at the third throw.
            var never = new List<int>();
            for (int s = 1; never.Count < 4; s++)
                if (ParryDice(s, 1) >= 0.5f && ParryDice(s, 2) >= 0.5f && ParryDice(s, 3) < 0.5f && ParryDice(s, 4) < 0.5f) never.Add(s);

            foreach (bool one in new[] { true, false })
                foreach (int seed in one ? seeds : never)
                {
                    var d = MakeCharacter("Defender", Vector3.zero, 0f, Faction.Players);
                    d.Health.MaxHealth = 100000f;
                    d.Health.PoiseRules.AttackPoise = 0f; // blows do not stop it from parrying
                    var l = MakeCharacter("Left", new Vector3(-0.75f, 0f, 1.35f), 151f, Faction.Undead);
                    var r = MakeCharacter("Right", new Vector3(0.75f, 0f, 1.35f), 209f, Faction.Undead);
                    d.Arm.ParryChance = 0.5f;
                    d.Arm.SeedParry(seed);
                    // It sways, so that now the one and now the other is the nearer.
                    int frame = 0;
                    d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = new Vector3(0f, 0f, 5f), Move = new Vector2(++frame / 4 % 2 == 0 ? 1f : -1f, 0f) };
                    yield return Run(0.7f);
                    l.Arm.Sword.AppliesDamage = r.Arm.Sword.AppliesDamage = false;
                    l.Feed.Source = OneSwing(l, () => d.Position, SwingKind.Forehand);
                    r.Feed.Source = OneSwing(r, () => d.Position, SwingKind.Forehand);
                    yield return RunUntil(() => l.Arm.Swing.Count > 0 && r.Arm.Swing.Count > 0 && !l.Arm.IsSwinging && !r.Arm.IsSwinging, 3f);
                    Assert.AreEqual(one ? 1 : 0, d.Arm.Parries, $"seed {seed}: {(one ? "one swing accepted" : "both declined")}");
                    foreach (var f in new[] { d, l, r }) Object.Destroy(f.Go);
                    yield return null;
                }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_HitWhileItLiesThere_ItStaysDownUntilItIsSteady()
        {
            var a = MakeCharacter("Down", Vector3.zero, 0f, Faction.Players, false);
            a.Health.MaxHealth = 10000f;
            yield return Run(0.5f);
            Hit(a, 40f, 0f);
            Assert.IsTrue(a.Ragdoll.IsLimp);
            yield return Run(0.8f);
            Hit(a, 15f, 0f);
            Assert.That(a.Health.Poise, Is.GreaterThan(a.Health.PoiseRules.CollapsePoise), "a blow that does not knock down by itself");
            Assert.AreEqual(1, a.Health.PoiseCollapses);
            yield return RunUntil(() => !a.Ragdoll.IsLimp, 5f);
            Assert.That(a.Health.Poise, Is.EqualTo(a.Health.PoiseRules.GetUpPoise).Within(0.05f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_AParryThatTurnsToAnotherKindOfSwing_DoesNotJump()
        {
            // A forehand from one, and as it ends an overhead from another.
            var d = MakeCharacter("Defender", Vector3.zero, 0f, Faction.Players);
            d.Health.MaxHealth = 100000f;
            var l = MakeCharacter("Left", new Vector3(-0.6f, 0f, 1.5f), 158f, Faction.Undead);
            var r = MakeCharacter("Right", new Vector3(0.45f, 0f, 1.3f), 199f, Faction.Undead);
            d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = new Vector3(0f, 0f, 5f) };
            yield return Run(0.7f);
            l.Arm.Sword.AppliesDamage = r.Arm.Sword.AppliesDamage = false;
            l.Feed.Source = OneSwing(l, () => d.Position, SwingKind.Forehand);
            r.Feed.Source = _ => l.Arm.Swing.Count == 0 || l.Arm.Swing.Progress < 0.2f && l.Arm.IsSwinging
                ? new CharacterIntent { HasAim = true, AimPoint = d.Position }
                : SwingAt(r, d.Position, SwingKind.Heavy);
            var seen = new List<SwingKind>();
            var last = Vector3.zero;
            float furthest = 0f;
            var probe = d.Go.AddComponent<StepProbe>();
            probe.Step = () =>
            {
                if (d.Arm.Parrying != SwingKind.None && (seen.Count == 0 || seen[seen.Count - 1] != d.Arm.Parrying)) seen.Add(d.Arm.Parrying);
                var blade = d.Arm.HandTarget + d.Arm.BladeTarget * d.Arm.Sword.Length;
                if (last != Vector3.zero && seen.Count > 1) furthest = Mathf.Max(furthest, Vector3.Distance(last, blade));
                last = blade;
            };
            yield return RunUntil(() => seen.Count > 1 && d.Arm.Parrying == SwingKind.None, 4f);
            Debug.Log($"[TEST] review: parried {string.Join(", then ", seen)}; the blade's target moved at most {N(furthest)} m in one step");
            Assert.That(seen.Count, Is.GreaterThan(1), "the parry never changed: the test shows nothing");
            Assert.That(furthest, Is.LessThan(0.13f)); // it was 0.21
        }

        [DefaultExecutionOrder(150)]
        sealed class StepProbe : MonoBehaviour
        {
            public System.Action Step;
            void FixedUpdate() => Step?.Invoke();
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_TheFreeAimModesReboundSwitch_DoesNotTouchIt()
        {
            var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead);
            var d = MakeCharacter("Defender", new Vector3(0f, 0f, 1.45f), 180f, Faction.Players);
            d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
            a.Arm.Sword.ReboundMaxSeconds = 0f;
            yield return Run(0.7f);
            int rebounds = 0;
            a.Arm.Sword.Rebounded += (o, v, s) => rebounds++;
            a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Forehand);
            yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
            Assert.AreEqual(1, rebounds);
            Assert.That(d.Arm.GuardStability, Is.LessThan(1f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Hud_NamesTheModeOfTheCharactersItShows_TheHostsOnAClient()
        {
            var a = MakeCharacter("Copy", Vector3.zero, 0f, Faction.Players, false);
            yield return null;
            var scene = a.Go.scene;
            Assert.AreEqual(CombatMode.Committed, DungeonHud.ModeShownIn(scene));
            a.Health.SetReplicaState(80f, 100f, false); // the host's character has one pool
            Assert.AreEqual(CombatMode.FreeAim, DungeonHud.ModeShownIn(scene));
            a.Health.SetReplicaState(80f, 100f, false, 70f);
            CombatSettings.CurrentMode = CombatMode.FreeAim;
            Assert.AreEqual(CombatMode.Committed, DungeonHud.ModeShownIn(scene));
        }

        [Test]
        public void InCombatMode_PutsBackTheModeThereWasBefore()
        {
            var before = CombatSettings.CurrentMode;
            try
            {
                foreach (var was in new[] { CombatMode.FreeAim, CombatMode.Committed })
                {
                    CombatSettings.CurrentMode = was;
                    var outer = new InCombatModeAttribute(CombatMode.Committed);
                    var inner = new InCombatModeAttribute(CombatMode.FreeAim);
                    outer.BeforeTest(null).MoveNext();
                    Assert.AreEqual(CombatMode.Committed, CombatSettings.CurrentMode);
                    inner.BeforeTest(null).MoveNext();
                    Assert.AreEqual(CombatMode.FreeAim, CombatSettings.CurrentMode);
                    inner.AfterTest(null).MoveNext();
                    Assert.AreEqual(CombatMode.Committed, CombatSettings.CurrentMode);
                    outer.AfterTest(null).MoveNext();
                    Assert.AreEqual(was, CombatSettings.CurrentMode);
                }
            }
            finally
            {
                CombatSettings.CurrentMode = before;
            }
        }
    }
}
