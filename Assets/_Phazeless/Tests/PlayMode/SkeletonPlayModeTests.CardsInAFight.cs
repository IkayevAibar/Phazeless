using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The cards that change the fight (19 December), each in a fight: two (or three) bodies, real
    /// swings, and what came of it measured. The dice are fixed (PlayerMoves.Roll: 0 fires every
    /// chance, 1 none). (SkeletonPlayModeTests.Cards has fury.)
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>Hunts <paramref name="prey"/> as the co-op bot does; with <paramref name="heavy"/> every swing is a heavy one (a fresh double-click edge between swings).</summary>
        static System.Func<float, CharacterIntent> HuntWith(Fighter who, Fighter prey, bool heavy)
        {
            var script = new BotScript { Hunt = true, Heavy = heavy };
            var state = new BotScript.State();
            float elapsed = 0f;
            bool flip = false;
            return dt =>
            {
                elapsed += dt;
                var at = prey.Position;
                script.Target = new Vector2(at.x, at.z);
                var i = script.Evaluate(elapsed, dt, who.Position, ref state);
                if (heavy && who.Arm.Swing != null && !who.Arm.Swing.IsSwinging) { flip = !flip; i.Heavy = i.Attack && flip; }
                return i;
            };
        }

        [TearDown]
        public void ForgetTheDice() => PlayerMoves.Roll = null;

        /// <summary>The blow a test makes up to put through a body's cards (Sword.Shape), as the blade would land it.</summary>
        static HitInfo ABlow(Fighter by, Fighter on, float damage) => new HitInfo
        {
            Part = BodyPartId.Chest, Point = on.Position + Vector3.up, Damage = damage, Cutting = damage, Attacker = by.Go,
        };

        /// <summary>Puts a made-up blow through <paramref name="by"/>'s cards as its sword would, and returns what it became.</summary>
        static HitInfo Shaped(Fighter by, Fighter on, float damage)
        {
            var hit = ABlow(by, on, damage);
            Assert.IsNotNull(by.Arm.Sword.Shape, "the cards are not on the sword");
            by.Arm.Sword.Shape(on.Health, ref hit);
            return hit;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Crit_DoublesTheBlow_MarksIt_AndLandsInARealFight()
        {
            var p = MakeCharacter("Critter", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Crit);
            Assert.That(moves.Perks.CritChance, Is.EqualTo(0.15f).Within(1e-5f));
            yield return Wait(0.5f);
            PlayerMoves.Roll = () => 1f;
            var plain = Shaped(p, target, 10f);
            Assert.AreEqual(10f, plain.Damage, 1e-4f, "a blow without the crit changed");
            Assert.AreEqual(HitMark.None, plain.Mark);
            PlayerMoves.Roll = () => 0f;
            int told = PerkCues.Told[(int)PerkCueKind.Crit];
            var crit = Shaped(p, target, 10f);
            Assert.AreEqual(20f, crit.Damage, 1e-4f, "a critical blow is twice the damage");
            Assert.AreEqual(20f, crit.Cutting, 1e-4f);
            Assert.AreEqual(HitMark.Crit, crit.Mark);
            Assert.AreEqual(told + 1, PerkCues.Told[(int)PerkCueKind.Crit], "a critical blow was not told (no sound, no spark)");
            // Through the blade: every blow that lands is a critical one.
            int marked = 0, all = 0;
            target.Health.Damaged += (hit, d) => { if (hit.Attacker == p.Go) { all++; if ((hit.Mark & HitMark.Crit) != 0) marked++; } };
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(10f);
            while (Time.timeAsDouble < end && all < 2) yield return null;
            Debug.Log($"[Cards] crit in a fight: {all} blows landed, {marked} marked critical, crits counted {moves.Crits}");
            Assert.That(all, Is.GreaterThan(0), "no blow landed in 10 s");
            Assert.AreEqual(all, marked, "a blow with the dice at 0 was not critical");
            AssertNoErrors(nameof(CardInAFight_Crit_DoublesTheBlow_MarksIt_AndLandsInARealFight));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Riposte_AfterTheGuardStopsABlow_TheNextBlowIsASureCrit_AndOnlyThatOne()
        {
            var p = MakeCharacter("Riposter", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Riposte);
            PlayerMoves.Roll = () => 1f; // no luck: only the block makes it critical
            yield return Wait(1f);
            Assert.IsFalse(moves.RiposteReady);
            int ready = PerkCues.Told[(int)PerkCueKind.RiposteReady];
            // The guard stops a blow (as Sword does when a blade meets it).
            p.Arm.AbsorbBlow(4f);
            yield return null;
            Assert.IsTrue(moves.RiposteReady, "a stopped blow did not make the answer ready");
            Assert.AreEqual(ready + 1, PerkCues.Told[(int)PerkCueKind.RiposteReady], "the answer's readiness was not shown");
            var first = Shaped(p, target, 10f);
            Assert.AreEqual(HitMark.Crit, first.Mark, "the blow after a block was not critical");
            Assert.AreEqual(20f, first.Damage, 1e-4f);
            var second = Shaped(p, target, 10f);
            Assert.AreEqual(HitMark.None, second.Mark, "the answer lasted past the blow that used it");
            Assert.AreEqual(1, moves.Ripostes);
            // Unused, it runs out.
            p.Arm.AbsorbBlow(4f);
            yield return null;
            Assert.IsTrue(moves.RiposteReady);
            yield return Wait(PerkTuning.RiposteSeconds + 0.1f);
            Assert.IsFalse(moves.RiposteReady, "the answer did not run out");
            Assert.AreEqual(HitMark.None, Shaped(p, target, 10f).Mark);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Smite_TheFirstBlowOnAWholeEnemy_Only()
        {
            var p = MakeCharacter("Smiter", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            var hurt = MakeCharacter("Hurt", new Vector3(3f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            WithCards(p, UpgradeId.Smite);
            PlayerMoves.Roll = () => 1f;
            yield return Wait(0.5f);
            hurt.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = hurt.Position, Damage = 5f, Cutting = 5f });
            var first = Shaped(p, target, 10f);
            Assert.AreEqual(HitMark.Smite, first.Mark);
            Assert.AreEqual(10f * PerkTuning.SmiteFactor, first.Damage, 1e-4f);
            Assert.AreEqual(HitMark.None, Shaped(p, target, 10f).Mark, "a second blow on the same enemy smote");
            Assert.AreEqual(HitMark.None, Shaped(p, hurt, 10f).Mark, "an enemy already hurt was smitten");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_FollowUp_AFinishedCutIsAnsweredAtOnceFromTheOtherSide_AndItsBladeLands()
        {
            // Without the card: between two cuts the pause after a blow. With it: the return cut at once, the other way.
            float plainGap = 0f, cardGap = 0f;
            SwingKind cardFirst = SwingKind.None, cardSecond = SwingKind.None;
            for (int pass = 0; pass < 2; pass++)
            {
                var p = MakeCharacter("Cutter " + pass, new Vector3(pass * 10f, 0f, 0f), 0f, Faction.Players);
                if (pass == 1) WithCards(p, UpgradeId.FollowUp);
                var keys = Drive(p);
                keys.FacePoint = p.Position + new Vector3(0f, 0f, 5f);
                yield return Wait(1f);
                keys.Attack = true;
                var kinds = new System.Collections.Generic.List<(SwingKind Kind, float At)>();
                var last = SwingKind.None;
                double end = EndOf(4f);
                while (Time.timeAsDouble < end && kinds.Count < 4)
                {
                    var k = p.Arm.Swing.Kind;
                    if (k != last) { kinds.Add((k, Time.time)); last = k; }
                    yield return null;
                }
                keys.Attack = false;
                // kinds: first cut, None (its end), second cut.
                Assert.That(kinds.Count, Is.GreaterThanOrEqualTo(3), $"pass {pass}: not two swings in 4 s");
                float gap = kinds[2].At - kinds[1].At;
                if (pass == 0) plainGap = gap;
                else { cardGap = gap; cardFirst = kinds[0].Kind; cardSecond = kinds[2].Kind; Assert.AreEqual(1, p.Arm.Swing.FollowUps > 0 ? 1 : 0, "no return cut counted"); }
            }
            Debug.Log($"[Cards] follow-up: pause between two cuts without the card {N(plainGap)} s, with it {N(cardGap)} s ({cardFirst} then {cardSecond})");
            Assert.That(cardGap, Is.LessThan(0.1f), "the return cut did not come at once");
            Assert.That(plainGap, Is.GreaterThan(cardGap + 0.15f), "without the card the second cut came as soon");
            Assert.AreNotEqual(cardFirst, cardSecond, "the return cut did not come from the other side");
            Assert.IsTrue(cardSecond == SwingKind.Forehand || cardSecond == SwingKind.Backhand);

            // In a fight: a return cut's blade lands on a body (it is a real swing, not a number).
            var c = MakeCharacter("Fighter", new Vector3(30f, 0f, 0f), 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(30f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            WithCards(c, UpgradeId.FollowUp);
            yield return Wait(0.5f);
            int byReturn = 0;
            target.Health.Damaged += (hit, d) => { if (hit.Attacker == c.Go && c.Arm.Swing.IsFollowUp) byReturn++; };
            c.Feed.Source = Hunt(c, target);
            double until = EndOf(15f);
            while (Time.timeAsDouble < until && byReturn == 0) yield return null;
            Debug.Log($"[Cards] follow-up in a fight: return cuts {c.Arm.Swing.FollowUps}, blows of a return cut landed {byReturn}");
            Assert.That(c.Arm.Swing.FollowUps, Is.GreaterThan(0), "no return cut in 15 s of a fight");
            Assert.That(byReturn, Is.GreaterThan(0), "no return cut's blade met the body in 15 s");
            AssertNoErrors(nameof(CardInAFight_FollowUp_AFinishedCutIsAnsweredAtOnceFromTheOtherSide_AndItsBladeLands));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Lightning_ABlowCallsABolt_DamageAndAStagger()
        {
            var p = MakeCharacter("Stormcaller", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Lightning);
            PlayerMoves.Roll = () => 0f;
            yield return Wait(0.5f);
            float bolt = 0f;
            float poiseAfter = 1f;
            target.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Lightning) { bolt += d; Assert.AreEqual(HitMark.Lightning, hit.Mark); } };
            int told = PerkCues.Told[(int)PerkCueKind.Lightning];
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(10f);
            while (Time.timeAsDouble < end && moves.Bolts == 0) yield return null;
            poiseAfter = target.Health.Poise;
            Debug.Log($"[Cards] lightning: bolts {moves.Bolts}, their damage {N(bolt)}, the target's poise just after {N(poiseAfter)}");
            Assert.That(moves.Bolts, Is.GreaterThan(0), "no bolt in 10 s with the dice at 0");
            Assert.That(bolt, Is.GreaterThan(0f), "the bolt did no damage");
            Assert.That(poiseAfter, Is.LessThan(0.8f), "the bolt did not stagger");
            Assert.That(PerkCues.Told[(int)PerkCueKind.Lightning], Is.GreaterThan(told), "the bolt was not told (no flash, no thunder)");
            AssertNoErrors(nameof(CardInAFight_Lightning_ABlowCallsABolt_DamageAndAStagger));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Cleave_AKillingBlowGoesOnIntoTheNextEnemy()
        {
            var p = MakeCharacter("Cleaver", Vector3.zero, 0f, Faction.Players);
            var victim = MakeCharacter("Victim", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            var next = MakeCharacter("Next", new Vector3(1.2f, 0f, 2.3f), 180f, Faction.Undead, armed: false);
            victim.Health.MaxHealth = 3f;
            next.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Cleave);
            yield return Wait(0.5f);
            float cleft = 0f;
            next.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Cleave) cleft += d; };
            p.Feed.Source = Hunt(p, victim);
            double end = EndOf(10f);
            while (Time.timeAsDouble < end && !victim.Health.IsDead) yield return null;
            yield return null;
            Debug.Log($"[Cards] cleave: victim dead {victim.Health.IsDead}, cleaves {moves.Cleaves}, the next one took {N(cleft)}");
            Assert.IsTrue(victim.Health.IsDead, "the victim did not die in 10 s");
            Assert.AreEqual(1, moves.Cleaves, "the killing blow did not go on");
            Assert.That(cleft, Is.GreaterThan(0f), "the next one took nothing");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_SecondWind_OncePerBody_WhenLow()
        {
            var p = MakeCharacter("Survivor", Vector3.zero, 0f, Faction.Players);
            var moves = WithCards(p, UpgradeId.SecondWind);
            yield return Wait(0.5f);
            // Down to just above the line: nothing yet.
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = p.Position, Damage = 4f, Cutting = 4f };
            while (p.Health.Current / p.Health.MaxHealth > PerkTuning.SecondWindBelow + 0.06f) p.Health.ApplyHit(blow);
            yield return Wait(0.1f);
            Assert.AreEqual(0, moves.SecondWinds, "second wind above the line");
            // Over the line: health and poise back after the physics step (not inside the blow).
            float before = p.Health.Current;
            while (p.Health.Current / p.Health.MaxHealth >= PerkTuning.SecondWindBelow) { p.Health.ApplyHit(blow); before = p.Health.Current; }
            yield return Wait(0.2f);
            Debug.Log($"[Cards] second wind: {N(before)} -> {N(p.Health.Current)} health, poise {N(p.Health.Poise)}");
            Assert.AreEqual(1, moves.SecondWinds);
            Assert.That(p.Health.Current, Is.GreaterThan(before + 0.9f * PerkTuning.SecondWindHeals * p.Health.MaxHealth));
            Assert.That(p.Health.Poise, Is.GreaterThan(0.95f), "the poise did not come back whole");
            // Once only on this body.
            float now = p.Health.Current;
            p.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = p.Position, Damage = now - 5f, Cutting = now - 5f });
            yield return Wait(0.2f);
            Assert.AreEqual(1, moves.SecondWinds, "second wind came twice on one floor");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Sweep_AHeavyBlowHurtsTheEnemyBesideTheTarget()
        {
            var p = MakeCharacter("Sweeper", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.4f), 180f, Faction.Undead, armed: false);
            var beside = MakeCharacter("Beside", new Vector3(1.3f, 0f, 2.2f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = beside.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Sweep);
            yield return Wait(1f);
            float hpBeside = beside.Health.Current;
            float bySweep = 0f;
            beside.Health.Damaged += (hit, d) => { if (hit.Attacker == p.Go && hit.Velocity == Vector3.zero) bySweep += d; };
            p.Feed.Source = HuntWith(p, target, heavy: true);
            double end = EndOf(12f);
            while (Time.timeAsDouble < end && moves.Sweeps == 0) yield return null;
            Debug.Log($"[Moves] sweep: sweeps {moves.Sweeps}, the one beside lost {N(hpBeside - beside.Health.Current)} ({N(bySweep)} by the sweep)");
            Assert.That(moves.Sweeps, Is.GreaterThan(0), "no heavy blow swept in 12 s");
            Assert.That(bySweep, Is.GreaterThan(1f), "the sweep did no damage");
        }

    }
}
