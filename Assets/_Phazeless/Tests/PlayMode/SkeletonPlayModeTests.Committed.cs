using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The Committed combat mode, rule by rule, each with the FreeAim mode (or the rule switched
    /// off) as its control. Damage, poise and guard first; the swings, the parry and the
    /// skeleton's use of them after that.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        static float Hit(Fighter on, float blunt, float penetrating, BodyPartId part = BodyPartId.Chest)
        {
            var hit = new HitInfo { Part = part, Point = on.Ragdoll.Part(part).Body.position, Blunt = blunt, Cutting = penetrating, Damage = blunt + penetrating };
            return on.Health.ApplyHit(in hit);
        }

        // ------------------------------------------------------------------ the numbers of a blow

        [Test]
        public void Committed_Impact_EntersSoftly_JoinsTheStraightLine_AndIsCapped()
        {
            var d = new DamageTuning();
            Assert.AreEqual(0f, d.Impact(0f));
            Assert.That(d.Impact(0.5f * d.LowSpeed), Is.EqualTo(0.375f * d.LowSpeed).Within(1e-4f), "(2 - x) x^2 at x = 1/2");
            Assert.That(d.Impact(d.LowSpeed * 0.9999f), Is.EqualTo(d.LowSpeed).Within(1e-2f), "no step at the threshold");
            Assert.That((d.Impact(d.LowSpeed) - d.Impact(d.LowSpeed * 0.999f)) / (d.LowSpeed * 0.001f), Is.EqualTo(1f).Within(0.01f), "nor a kink");
            Assert.AreEqual(8f, d.Impact(8f), 1e-4f);
            Assert.AreEqual(d.SpeedCap, d.Impact(d.SpeedCap * 3f), 1e-4f);
        }

        [Test]
        public void Committed_PlaceOnTheBlade_NothingAtTheGuard_AllInTheSweetZone_AQuarterAtTheTip_ExceptForAThrust()
        {
            var w = new WeaponStats { SweetStart = 0.4f, SweetEnd = 0.8f };
            Assert.AreEqual(0f, w.PositionFactor(0f, false, 0.75f), 1e-5f);
            Assert.AreEqual(0.5f, w.PositionFactor(0.2f, false, 0.75f), 1e-5f);
            Assert.AreEqual(1f, w.PositionFactor(0.4f, false, 0.75f), 1e-5f);
            Assert.AreEqual(1f, w.PositionFactor(0.8f, false, 0.75f), 1e-5f);
            Assert.AreEqual(1f - 0.25f * 0.75f, w.PositionFactor(0.9f, false, 0.75f), 1e-5f);
            Assert.AreEqual(0.25f, w.PositionFactor(1f, false, 0.75f), 1e-5f);
            Assert.AreEqual(1f, w.PositionFactor(1f, true, 0.75f), 1e-5f);
            Assert.AreEqual(0.5f, w.PositionFactor(0.2f, true, 0.75f), 1e-5f);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_TwoPools_BluntDrainsItsOwnAtItsOwnRate_EitherOneEmptyKills()
        {
            var a = MakeCharacter("Cut", Vector3.zero, 0f, Faction.Players, false);
            var b = MakeCharacter("Beaten", new Vector3(5f, 0f, 0f), 0f, Faction.Players, false);
            yield return null;
            Assert.AreEqual(1f, b.Health.PoiseRules.BluntDrain, "blunt damage counts as much as the rest");
            b.Health.PoiseRules.BluntDrain = 0.5f; // a rate of its own, to tell it from the other's
            Hit(a, 0f, 40f);
            Hit(b, 40f, 0f);
            Assert.AreEqual(60f, a.Health.Wounds, 1e-3f);
            Assert.AreEqual(100f, a.Health.Daze, 1e-3f);
            Assert.AreEqual(60f, a.Health.Current, 1e-3f, "Current is the lower pool");
            Assert.AreEqual(100f, b.Health.Wounds, 1e-3f);
            Assert.AreEqual(80f, b.Health.Daze, 1e-3f);
            Assert.AreEqual(80f, b.Health.Current, 1e-3f);
            Hit(a, 0f, 59f);
            Assert.IsFalse(a.Health.IsDead);
            Hit(a, 0f, 1.5f);
            Assert.IsTrue(a.Health.IsDead, "no wounds left to take");
            for (int i = 0; i < 4; i++) { Assert.IsFalse(b.Health.IsDead); Hit(b, 40f, 0f); }
            Assert.IsTrue(b.Health.IsDead, "beaten down without a wound");
            Assert.AreEqual(100f, b.Health.Wounds, 1e-3f);
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Committed_TwoPools_NotInTheFreeAimMode()
        {
            var b = MakeCharacter("Beaten", Vector3.zero, 0f, Faction.Players, false);
            yield return null;
            Hit(b, 20f, 0f);
            Assert.AreEqual(80f, b.Health.Current, 1e-3f, "one pool, whatever the parts");
            Assert.IsFalse(b.Health.HasTwoPools);
            Assert.AreEqual(1f, b.Health.Poise);
        }

        // ------------------------------------------------------------------ poise

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Poise_ABlowTakesAShare_NeverBelowTheFloor_AndItComesBack_AttacksWaitForIt()
        {
            var a = MakeCharacter("Hit", Vector3.zero, 0f, Faction.Players);
            var rules = a.Health.PoiseRules;
            yield return Run(1f);
            bool attack = false;
            a.Feed.Source = _ => new CharacterIntent { Attack = attack };

            Hit(a, 10f, 10f);
            float expected = 1f - rules.LossShare(10f, 10f);
            Assert.That(expected, Is.InRange(0.2f, rules.AttackPoise - 0.05f), "the blow this test needs");
            Assert.AreEqual(expected, a.Health.Poise, 1e-4f);
            Assert.That(a.Ragdoll.Strength, Is.EqualTo(Mathf.Sqrt(expected)).Within(1e-3f), "strength follows poise");
            attack = true;
            double hitAt = Time.timeAsDouble;
            yield return RunUntil(() => a.Arm.State == SwordArmState.Attack, 3f, () =>
            {
                if (a.Arm.State == SwordArmState.Attack) Assert.That(a.Health.Poise, Is.GreaterThanOrEqualTo(rules.AttackPoise));
            });
            float waited = (float)(Time.timeAsDouble - hitAt);
            Assert.That(waited, Is.EqualTo((rules.AttackPoise - expected) / rules.RegenPerSecond).Within(0.1f), "the attack waited for the poise");

            rules.CollapsePoise = 0f;
            a.Health.MaxHealth = 10000f;
            a.Health.Revive();
            for (int i = 0; i < 3; i++) Hit(a, 20f, 60f);
            Assert.AreEqual(rules.Floor, a.Health.Poise, 1e-4f, "the floor");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Knockdown_ComesFromPoiseCollapsing_NotFromTheSizeOfTheBlow()
        {
            var a = MakeCharacter("Deep cut", Vector3.zero, 0f, Faction.Players, false);
            var b = MakeCharacter("Battered", new Vector3(5f, 0f, 0f), 0f, Faction.Players, false);
            yield return Run(0.5f);
            Hit(a, 0f, 45f);
            yield return Run(0.1f);
            Assert.IsFalse(a.Ragdoll.IsLimp, "45 damage at once, over the FreeAim mode's threshold of 30, does not knock down by itself");

            b.Health.PoiseRules.BluntDrain = 0.5f;
            int blows = 0;
            while (!b.Ragdoll.IsLimp && blows < 10)
            {
                blows++;
                Hit(b, 15f, 0f); // 7.5 of health each
            }
            Assert.That(blows, Is.InRange(2, 5));
            Assert.That(b.Health.Current, Is.GreaterThan(60f), "hardly hurt, but down");
            Assert.AreEqual(1, b.Health.PoiseCollapses);
            yield return RunUntil(() => !b.Ragdoll.IsLimp, 4f);
            Assert.That(b.Health.Poise, Is.EqualTo(b.Health.PoiseRules.GetUpPoise).Within(0.05f), "it gets up when it is steady enough");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Committed_Knockdown_Control_FreeAim_TheSameBigBlowKnocksDown()
        {
            var a = MakeCharacter("Deep cut", Vector3.zero, 0f, Faction.Players, false);
            yield return Run(0.5f);
            Hit(a, 0f, 45f);
            yield return Run(0.1f);
            Assert.IsTrue(a.Ragdoll.IsLimp);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_ALargeBluntPart_PushesTheBody_ASmallOneDoesNot()
        {
            var speeds = new float[2];
            for (int i = 0; i < 2; i++)
            {
                var a = MakeCharacter("Pushed", new Vector3(i * 5f, 0f, 0f), 0f, Faction.Players, false);
                yield return Run(0.5f);
                float blunt = i == 0 ? a.Health.PoiseRules.PushMinBlunt - 1f : a.Health.PoiseRules.PushMinBlunt + 6f;
                var hit = new HitInfo { Part = BodyPartId.Chest, Velocity = Vector3.right * 10f, Blunt = blunt, Damage = blunt };
                a.Health.ApplyHit(in hit);
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
                speeds[i] = a.Ragdoll.Part(BodyPartId.Chest).Body.linearVelocity.x;
            }
            Assert.That(speeds[0], Is.LessThan(0.1f));
            Assert.That(speeds[1], Is.GreaterThan(0.4f));
        }

        // ------------------------------------------------------------------ the guard

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Guard_EveryBlockedBlowTakesStability_UntilTheGuardBreaks_ThenItComesBack()
        {
            var a = MakeCharacter("Blocker", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.5f);
            var rules = a.Arm.Sword.GuardRules;
            a.Arm.AbsorbBlow(10f);
            Assert.AreEqual(1f - 10f * rules.DrainPerImpact, a.Arm.GuardStability, 1e-4f);
            Assert.IsFalse(a.Arm.GuardBroken);
            a.Arm.AbsorbBlow(30f);
            Assert.IsTrue(a.Arm.GuardBroken);
            yield return Run(0.2f);
            Assert.That(a.Ragdoll.Part(BodyPartId.UpperArmR).BaseSpring, Is.LessThan(0.5f * a.Arm.ShoulderSpring), "a broken guard is a weak arm");
            yield return RunUntil(() => !a.Arm.GuardBroken, 10f);
            Assert.That(a.Arm.GuardStability, Is.EqualTo(rules.RestoredAt).Within(0.02f));

            float weak = a.Arm.Sword.ReboundSecondsFor(3f), strong = a.Arm.Sword.ReboundSecondsFor(12f);
            Assert.That(weak, Is.InRange(0.2f, 0.26f));
            Assert.That(strong, Is.GreaterThan(weak + 0.1f), "a harder blow throws the attacker back for longer");
            a.Arm.Sword.Stats.ReboundFactor = 2f;
            Assert.AreEqual(2f * strong, a.Arm.Sword.ReboundSecondsFor(12f), 1e-4f, "the weapon's own factor");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Committed_Guard_Control_FreeAim_BlockedBlowsCostNothing()
        {
            var a = MakeCharacter("Blocker", Vector3.zero, 0f, Faction.Players);
            yield return null;
            a.Arm.AbsorbBlow(100f);
            Assert.AreEqual(1f, a.Arm.GuardStability);
            Assert.IsFalse(a.Arm.GuardBroken);
        }

        [Test]
        public void Committed_TheModeSwitch_OnTheCommandLine()
        {
            Assert.IsFalse(CombatSettings.TryParseCommandLine(new[] { "game.exe" }, out _, out string problem));
            Assert.IsNull(problem);
            Assert.IsTrue(CombatSettings.TryParseCommandLine(new[] { "game.exe", "-phazelessCombat", "free" }, out var mode, out _));
            Assert.AreEqual(CombatMode.FreeAim, mode);
            Assert.IsTrue(CombatSettings.TryParseCommandLine(new[] { "game.exe", "-phazelessCombat", "committed", "-x" }, out mode, out _));
            Assert.AreEqual(CombatMode.Committed, mode);
            Assert.IsFalse(CombatSettings.TryParseCommandLine(new[] { "game.exe", "-phazelessCombat" }, out _, out problem));
            Assert.IsNotNull(problem);
            Assert.IsNotNull(Resources.Load<CombatSettings>(CombatSettings.ResourcePath), "the settings asset");
            Assert.AreEqual(CombatMode.Committed, CombatSettings.Active.Mode, "the game starts in the new mode");
        }
    }
}
