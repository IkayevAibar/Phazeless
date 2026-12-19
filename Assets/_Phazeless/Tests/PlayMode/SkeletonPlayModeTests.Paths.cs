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
    /// <summary>
    /// The paths (19 December, night): the three stances in the swing itself, Tab, and every later
    /// step of a path, each in a fight or on the swing it changes. The dice are fixed where a card
    /// has a chance (PlayerMoves.Roll). The offers and the path screen: DungeonPlayModeTests.Paths.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>The cards, laid on the body as a run does, and the body in <paramref name="stance"/>.</summary>
        static PlayerMoves InStance(Fighter f, Stance stance, params UpgradeId[] cards)
        {
            var set = new UpgradeSet { Stance = stance };
            foreach (var c in cards) set.Add(c);
            var u = PlayerUpgrades.Apply(f.Go, set);
            Assert.IsNotNull(u);
            Assert.AreEqual(stance, f.Arm.Stance, "the body did not take up the stance of its cards");
            return u.Moves;
        }

        /// <summary>A swing of its own, outside any body: steps of 1/50 s with Attack held until <paramref name="until"/> says so; how many steps it took.</summary>
        static int StepSwing(CommittedSwing s, System.Func<CommittedSwing, SwingEvent, bool> until, bool heavy = false, int max = 2000)
        {
            for (int i = 1; i <= max; i++)
            {
                var ev = s.Step(new SwingRequest { Attack = true, Heavy = heavy, CanBegin = true, Poise = 1f, AttackPoise = 0f }, 1f, 0.02f);
                if (until(s, ev)) return i;
            }
            return -1;
        }

        static int StepsOfOneCut(Fighter f, Stance stance, out SwingKind kind, bool heavy = false)
        {
            var s = new CommittedSwing(f.Arm.SwingRules, f.Arm.Sword.Stats) { Stance = stance };
            SwingKind k = SwingKind.None;
            int began = StepSwing(s, (sw, ev) => { if (ev == SwingEvent.Began) k = sw.Kind; return ev == SwingEvent.Began; }, heavy);
            int finished = StepSwing(s, (sw, ev) => ev == SwingEvent.Finished, heavy);
            Assert.That(began, Is.GreaterThan(0));
            Assert.That(finished, Is.GreaterThan(0));
            kind = k;
            return finished;
        }

        // ------------------------------------------------------------------ the stances

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_QuickStance_FasterCuts_EachAnsweredFromTheOtherSide_NoHeavy_LessDamage()
        {
            var p = MakeCharacter("Duelist", Vector3.zero, 0f, Faction.Players);
            yield return Wait(0.3f);
            int normal = StepsOfOneCut(p, Stance.Normal, out var nk);
            int quick = StepsOfOneCut(p, Stance.Quick, out var qk);
            StepsOfOneCut(p, Stance.Quick, out var qHeavy, heavy: true);
            Debug.Log($"[Paths] quick stance: one cut {quick} steps against {normal} ({nk} / {qk}); a double-click in it makes {qHeavy}");
            Assert.AreEqual(normal / StanceTuning.QuickSpeed, quick, 2f, "the quick stance's cut is not 25 % faster");
            Assert.AreNotEqual(SwingKind.Heavy, qHeavy, "a heavy blow in the quick stance");
            var s = new CommittedSwing(p.Arm.SwingRules, p.Arm.Sword.Stats) { Stance = Stance.Quick };
            StepSwing(s, (sw, ev) => ev == SwingEvent.Began);
            var first = s.Kind;
            Assert.AreEqual(StanceTuning.QuickDamage, s.DamageMultiplier, 1e-4f, "the quick stance's cut does full damage");
            StepSwing(s, (sw, ev) => ev == SwingEvent.Finished);
            StepSwing(s, (sw, ev) => ev == SwingEvent.Began, max: 1);
            Assert.IsTrue(s.IsFollowUp, "the quick stance's cut was not answered at once without the card");
            Assert.AreNotEqual(first, s.Kind, "the answer came from the same side");

            // In a fight: the body in the quick stance, its blade lands, and only quick swings began.
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            InStance(p, Stance.Quick, UpgradeId.StanceQuick);
            int landed = 0;
            target.Health.Damaged += (hit, d) => { if (hit.Attacker == p.Go) landed++; };
            p.Feed.Source = HuntWith(p, target, heavy: true);
            double end = EndOf(12f);
            while (Time.timeAsDouble < end && landed < 3) yield return null;
            Debug.Log($"[Paths] quick stance in a fight: {landed} blows landed, swings begun in it {p.Arm.Swing.BegunIn[(int)Stance.Quick]}, return cuts {p.Arm.Swing.FollowUps}");
            Assert.That(landed, Is.GreaterThan(0), "no blow landed in the quick stance");
            Assert.That(p.Arm.Swing.FollowUps, Is.GreaterThan(0), "no return cut in the quick stance");
            AssertNoErrors(nameof(Path_QuickStance_FasterCuts_EachAnsweredFromTheOtherSide_NoHeavy_LessDamage));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_HeavyStance_EveryBlowIsTheHeavyOne_Slower_AndItBreaksGuardsMore()
        {
            var p = MakeCharacter("Brute", Vector3.zero, 0f, Faction.Players);
            yield return Wait(0.3f);
            int heavy = StepsOfOneCut(p, Stance.Normal, out var nk, heavy: true);
            int stance = StepsOfOneCut(p, Stance.Heavy, out var hk);
            Debug.Log($"[Paths] heavy stance: a plain press makes {hk} in {stance} steps; a double-click's heavy blow in Normal {nk} in {heavy}");
            Assert.AreEqual(SwingKind.Heavy, nk);
            Assert.AreEqual(SwingKind.Heavy, hk, "a plain press in the heavy stance was not the heavy blow");
            Assert.AreEqual(heavy / StanceTuning.HeavySpeed, stance, 2f, "the heavy stance's blow is not 15 % slower");

            // On a guard: the same blow takes more of it in the heavy stance (as much as Sword reckons the impact times the stance).
            float plainDrop = 0f, stanceDrop = 0f;
            for (int pass = 0; pass < 2; pass++)
            {
                var a = MakeCharacter("Striker " + pass, new Vector3(10f + pass * 10f, 0f, 0f), 0f, Faction.Players);
                var g = MakeCharacter("Guard " + pass, new Vector3(10f + pass * 10f, 0f, 1.4f), 180f, Faction.Undead);
                g.Health.MaxHealth = 100000f;
                g.Arm.GuardWearFactor = 0.3f; // so that no heavy blow takes the whole guard (the drop stops at nothing, and the stance's share would not show)
                if (pass == 1) InStance(a, Stance.Heavy, UpgradeId.StanceHeavy);
                yield return Wait(0.5f);
                float before = g.Arm.GuardStability;
                int absorbed = g.Arm.BlowsAbsorbed;
                float drop = 0f;
                int clashes = 0;
                a.Feed.Source = HuntWith(a, g, heavy: true);
                double end = EndOf(20f);
                while (Time.timeAsDouble < end && clashes < 3)
                {
                    float was = g.Arm.GuardStability;
                    yield return null;
                    if (g.Arm.BlowsAbsorbed > absorbed && g.Arm.GuardStability < was)
                    {
                        drop += was - g.Arm.GuardStability;
                        clashes++;
                    }
                    absorbed = g.Arm.BlowsAbsorbed;
                }
                a.Feed.Source = null;
                Assert.That(clashes, Is.GreaterThan(0), $"pass {pass}: no heavy blow met the guard in 20 s");
                if (pass == 0) plainDrop = drop / clashes; else stanceDrop = drop / clashes;
            }
            Debug.Log($"[Paths] heavy stance on a guard: a heavy blow takes {N(plainDrop, "F3")} of the guard per clash in Normal, {N(stanceDrop, "F3")} in the heavy stance");
            Assert.That(stanceDrop, Is.GreaterThan(plainDrop * 1.15f), "the heavy stance did not break the guard more");
            AssertNoErrors(nameof(Path_HeavyStance_EveryBlowIsTheHeavyOne_Slower_AndItBreaksGuardsMore));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_StormStance_EveryThirdBlowThatLands_CallsTheBolt()
        {
            var p = MakeCharacter("Stormblade", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = InStance(p, Stance.Storm, UpgradeId.StanceStorm);
            PlayerMoves.Roll = () => 1f;
            yield return Wait(0.5f);
            int blade = 0, bolts = 0;
            target.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Lightning) bolts++; else if (hit.Attacker == p.Go) blade++; };
            int charges = PerkCues.Told[(int)PerkCueKind.Charge];
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(20f);
            while (Time.timeAsDouble < end && bolts < 2) yield return null;
            Debug.Log($"[Paths] storm stance: {blade} blade blows landed, {bolts} bolts, charges told {PerkCues.Told[(int)PerkCueKind.Charge] - charges}, charges now {moves.Charges}");
            Assert.That(bolts, Is.GreaterThanOrEqualTo(1), "no bolt in 20 s in the storm stance");
            Assert.AreEqual(blade / StanceTuning.StormCharges, moves.StormBolts, 1, "the bolt does not come every third blow");
            Assert.That(PerkCues.Told[(int)PerkCueKind.Charge] - charges, Is.GreaterThanOrEqualTo(2 * bolts), "the charges were not shown");
            var s = new CommittedSwing(p.Arm.SwingRules, p.Arm.Sword.Stats) { Stance = Stance.Storm };
            StepSwing(s, (sw, ev) => ev == SwingEvent.Began);
            Assert.AreEqual(StanceTuning.StormDamage, s.DamageMultiplier, 1e-4f, "the storm stance's blade does full damage");
            AssertNoErrors(nameof(Path_StormStance_EveryThirdBlowThatLands_CallsTheBolt));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_Tab_GoesRoundTheStancesOneHas_HoldsBlowsBack_AndIsShown()
        {
            var p = MakeCharacter("Switcher", Vector3.zero, 0f, Faction.Players);
            var plain = MakeCharacter("Plain", new Vector3(5f, 0f, 0f), 0f, Faction.Players);
            var moves = InStance(p, Stance.Normal, UpgradeId.StanceQuick, UpgradeId.StanceStorm);
            var none = WithCards(plain, UpgradeId.Bloodthirst);
            yield return Wait(0.5f);
            var seen = new List<Stance>();
            int told = PerkCues.Told[(int)PerkCueKind.StanceChanged];
            for (int i = 0; i < 3; i++)
            {
                p.Feed.Source = dt => new CharacterIntent { NextStance = true };
                yield return null;
                p.Feed.Source = null;
                seen.Add(p.Arm.Stance);
                Assert.That(p.Arm.Swing.LockLeft, Is.GreaterThan(StanceTuning.SwitchSeconds - 0.1f), "a change of stance did not hold the next blow back");
                yield return Wait(0.6f);
            }
            Debug.Log($"[Paths] Tab: {string.Join(" -> ", seen)}");
            CollectionAssert.AreEqual(new[] { Stance.Quick, Stance.Storm, Stance.Normal }, seen, "Tab did not go round the stances one has");
            Assert.AreEqual(told + 3, PerkCues.Told[(int)PerkCueKind.StanceChanged], "a change of stance was not shown");
            Assert.AreEqual(3, moves.StanceChanges);
            plain.Feed.Source = dt => new CharacterIntent { NextStance = true };
            yield return null;
            plain.Feed.Source = null;
            Assert.AreEqual(Stance.Normal, plain.Arm.Stance, "Tab without a stance's card changed something");
            Assert.AreEqual(0, none.StanceChanges);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_TheStance_IsTakenUpAgainByTheNextFloorsBody_AndLostWithItsCard()
        {
            var set = new UpgradeSet();
            set.Add(UpgradeId.StanceHeavy);
            var first = MakeCharacter("First body", Vector3.zero, 0f, Faction.Players);
            PlayerUpgrades.Apply(first.Go, set);
            Assert.AreEqual(Stance.Normal, first.Arm.Stance);
            first.Go.GetComponent<PlayerMoves>().TakeStance(Stance.Heavy);
            Assert.AreEqual(Stance.Heavy, set.Stance, "the run did not keep the stance taken");
            yield return null;
            var next = MakeCharacter("Next floor's body", new Vector3(5f, 0f, 0f), 0f, Faction.Players);
            PlayerUpgrades.Apply(next.Go, set);
            Assert.AreEqual(Stance.Heavy, next.Arm.Stance, "the next floor's body did not take up the stance");
            Assert.AreEqual(Stance.Heavy, next.Arm.Swing.Stance);
            Assert.AreEqual(0f, next.Arm.Swing.LockLeft, "taking it up again held blows back");
            set.Set(UpgradeId.StanceHeavy, 0);
            PlayerUpgrades.Apply(next.Go, set);
            Assert.AreEqual(Stance.Normal, next.Arm.Stance, "a stance stayed without its card");
        }

        // ------------------------------------------------------------------ the later steps

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_Flourish_AfterACrit_TheNextSwingBeginsAtOnce_AndFaster()
        {
            var p = MakeCharacter("Flourisher", Vector3.zero, 0f, Faction.Players);
            yield return Wait(0.3f);
            var s = new CommittedSwing(p.Arm.SwingRules, p.Arm.Sword.Stats);
            int plain = StepsOfOneCut(p, Stance.Normal, out _);
            StepSwing(s, (sw, ev) => ev == SwingEvent.Began);
            s.Hasten(PathTuning.FlourishSpeed);
            StepSwing(s, (sw, ev) => ev == SwingEvent.Finished);
            Assert.AreEqual(0f, s.LockLeft, "after a hastened swing there was a pause");
            Assert.IsTrue(s.Hastened);
            int hastened = StepSwing(s, (sw, ev) => ev == SwingEvent.Finished);
            Debug.Log($"[Paths] flourish: a cut {plain} steps, the one after a crit {hastened}");
            Assert.AreEqual(plain / PathTuning.FlourishSpeed, hastened, 3f, "the swing after a crit was not faster");

            // In a fight, with every blow a crit.
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = InStance(p, Stance.Quick, UpgradeId.StanceQuick, UpgradeId.Crit, UpgradeId.Flourish);
            PlayerMoves.Roll = () => 0f;
            int told = PerkCues.Told[(int)PerkCueKind.Flourish];
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(12f);
            while (Time.timeAsDouble < end && moves.Flourishes < 2) yield return null;
            Debug.Log($"[Paths] flourish in a fight: crits {moves.Crits}, flourishes {moves.Flourishes}");
            Assert.That(moves.Flourishes, Is.GreaterThan(0), "no flourish after a crit in 12 s");
            Assert.That(PerkCues.Told[(int)PerkCueKind.Flourish], Is.GreaterThan(told), "the flourish was not shown");
            AssertNoErrors(nameof(Path_Flourish_AfterACrit_TheNextSwingBeginsAtOnce_AndFaster));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_Executioner_AKillingBlowCleavesOn_AndSteadiesTheOneWhoStruck()
        {
            var p = MakeCharacter("Executioner", Vector3.zero, 0f, Faction.Players);
            var victim = MakeCharacter("Victim", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            var next = MakeCharacter("Next", new Vector3(1.2f, 0f, 2.3f), 180f, Faction.Undead, armed: false);
            victim.Health.MaxHealth = 3f;
            next.Health.MaxHealth = 1000f;
            var moves = InStance(p, Stance.Heavy, UpgradeId.StanceHeavy, UpgradeId.Smite, UpgradeId.Cleave);
            yield return Wait(0.5f);
            float cleft = 0f, poiseAtKill = 1f;
            bool shook = false;
            next.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Cleave) cleft += d; };
            victim.Health.Damaged += (hit, d) => { if (victim.Health.IsDead) poiseAtKill = p.Health.Poise; };
            p.Feed.Source = Hunt(p, victim);
            double end = EndOf(12f);
            while (Time.timeAsDouble < end && !victim.Health.IsDead)
            {
                // Shaken a little once per swing, late in it (not below the poise a swing needs), so that being steadied shows.
                float progress = p.Arm.Swing.Progress;
                if (progress < 0.3f) shook = false;
                else if (progress > 0.6f && !shook) { p.Health.TakePoise(0.15f); shook = true; }
                yield return null;
            }
            yield return null;
            Debug.Log($"[Paths] executioner: victim dead {victim.Health.IsDead}, executions {moves.Executions}, cleft {N(cleft)}, poise at the kill {N(poiseAtKill)} -> {N(p.Health.Poise)}");
            Assert.IsTrue(victim.Health.IsDead, "the victim did not die in 12 s");
            Assert.AreEqual(1, moves.Executions);
            Assert.That(cleft, Is.GreaterThan(0f), "the killing blow did not cleave on");
            Assert.That(p.Health.Poise, Is.GreaterThan(0.95f), "the executioner was not steadied");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_ChainLightning_TheStancesBoltJumpsToTheNextEnemy()
        {
            var p = MakeCharacter("Chainer", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            var near = MakeCharacter("Near", new Vector3(1.8f, 0f, 2.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = near.Health.MaxHealth = 1000f;
            var moves = InStance(p, Stance.Storm, UpgradeId.StanceStorm, UpgradeId.ChainLightning);
            PlayerMoves.Roll = () => 1f;
            yield return Wait(0.5f);
            float jumped = 0f;
            near.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Lightning) jumped += d; };
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(20f);
            while (Time.timeAsDouble < end && moves.Chains == 0) yield return null;
            Debug.Log($"[Paths] chain lightning: storm bolts {moves.StormBolts}, jumps {moves.Chains}, the near one took {N(jumped)}");
            Assert.That(moves.Chains, Is.GreaterThan(0), "no bolt jumped in 20 s");
            Assert.AreEqual(PerkTuning.LightningDamage * PathTuning.ChainShare, jumped, 0.5f * PerkTuning.LightningDamage, "the jump did not do its share");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_ThunderGuard_AStoppedBlowIsACharge_InTheStormStanceOnly()
        {
            var p = MakeCharacter("Guardian", Vector3.zero, 0f, Faction.Players);
            var moves = InStance(p, Stance.Normal, UpgradeId.StanceStorm, UpgradeId.ThunderGuard);
            yield return Wait(0.5f);
            p.Arm.AbsorbBlow(4f);
            yield return null;
            Assert.AreEqual(0, moves.Charges, "a stopped blow was a charge outside the storm stance");
            moves.TakeStance(Stance.Storm, quiet: true);
            p.Arm.AbsorbBlow(4f);
            yield return null;
            p.Arm.AbsorbBlow(4f);
            yield return null;
            Debug.Log($"[Paths] thunder guard: charges after two stopped blows {moves.Charges}");
            Assert.AreEqual(2, moves.Charges, "a stopped blow in the storm stance was not a charge");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_Tempest_TheBoltFellsTheOneStruck_AndAWaveHitsThoseRoundIt()
        {
            var p = MakeCharacter("Tempest", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            var round = MakeCharacter("Round", new Vector3(1.2f, 0f, 2.1f), 180f, Faction.Undead, armed: false);
            var far = MakeCharacter("Far", new Vector3(6f, 0f, 6f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = round.Health.MaxHealth = far.Health.MaxHealth = 1000f;
            var moves = InStance(p, Stance.Storm, UpgradeId.StanceStorm, UpgradeId.Lightning, UpgradeId.Tempest);
            PlayerMoves.Roll = () => 1f;
            yield return Wait(0.5f);
            float wave = 0f, farTook = 0f, poise = 1f;
            round.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Lightning) wave += d; };
            far.Health.Damaged += (hit, d) => farTook += d;
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(20f);
            while (Time.timeAsDouble < end && moves.Tempests == 0) yield return null;
            poise = target.Health.Poise;
            Debug.Log($"[Paths] tempest: {moves.Tempests}, the one struck has poise {N(poise)}, the one beside took {N(wave)}, the far one {N(farTook)}");
            Assert.That(moves.Tempests, Is.GreaterThan(0), "no tempest in 20 s");
            Assert.That(poise, Is.LessThan(0.1f), "the bolt did not fell the one struck");
            Assert.That(wave, Is.GreaterThan(0f), "the wave did not reach the one beside");
            Assert.AreEqual(0f, farTook, "the wave reached one 8 m off");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_Spark_ACritIsAChargeInAnyStance_AndAFullChargeComesDown()
        {
            var p = MakeCharacter("Sparker", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = InStance(p, Stance.Normal, UpgradeId.StanceQuick, UpgradeId.StanceStorm, UpgradeId.Crit, UpgradeId.Spark);
            PlayerMoves.Roll = () => 0f; // every blow a crit (and no Lightning card: the bolt can only be the charge's)
            yield return Wait(0.5f);
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(15f);
            while (Time.timeAsDouble < end && moves.StormBolts == 0) yield return null;
            Debug.Log($"[Paths] spark: in {p.Arm.Stance}, crits {moves.Crits}, bolts of the charge {moves.StormBolts}");
            Assert.AreEqual(Stance.Normal, p.Arm.Stance);
            Assert.That(moves.StormBolts, Is.GreaterThan(0), "crits in the normal stance did not charge a bolt in 15 s");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_Thunderclap_AHeavyBlowThatBreaksAGuard_CallsABoltOnItsHolder()
        {
            var p = MakeCharacter("Thunderer", Vector3.zero, 0f, Faction.Players);
            var g = MakeCharacter("Guard", new Vector3(0f, 0f, 1.4f), 180f, Faction.Undead);
            g.Health.MaxHealth = 100000f;
            var moves = InStance(p, Stance.Heavy, UpgradeId.StanceHeavy, UpgradeId.StanceStorm, UpgradeId.Thunderclap);
            PlayerMoves.Roll = () => 1f;
            yield return Wait(0.5f);
            float bolt = 0f;
            g.Health.Damaged += (hit, d) => { if (hit.Source == HitSource.Lightning) bolt += d; };
            p.Feed.Source = HuntWith(p, g, heavy: true);
            double end = EndOf(30f);
            while (Time.timeAsDouble < end && moves.Thunderclaps == 0) yield return null;
            yield return Wait(0.1f);
            Debug.Log($"[Paths] thunderclap: {moves.Thunderclaps}, the guard's holder took {N(bolt)} of lightning; guard broken {g.Arm.GuardBroken}");
            Assert.That(moves.Thunderclaps, Is.GreaterThan(0), "no heavy blow broke the guard and called a bolt in 30 s");
            Assert.That(bolt, Is.GreaterThan(0f), "the bolt did not fall on the guard's holder");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Path_BladeMaster_TheStanceChangesAtOnce_AndTheFirstBlowAfterIsACrit()
        {
            var p = MakeCharacter("Master", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            var moves = InStance(p, Stance.Normal, UpgradeId.StanceQuick, UpgradeId.StanceHeavy, UpgradeId.BladeMaster);
            PlayerMoves.Roll = () => 1f;
            yield return Wait(0.5f);
            Assert.AreEqual(HitMark.None, Shaped(p, target, 10f).Mark);
            Assert.IsTrue(moves.TakeStance(Stance.Quick));
            Assert.AreEqual(0f, p.Arm.Swing.LockLeft, "the blade master's change held blows back");
            var first = Shaped(p, target, 10f);
            Assert.AreEqual(HitMark.Crit, first.Mark, "the first blow after the change was not a crit");
            Assert.AreEqual(20f, first.Damage, 1e-4f);
            Assert.AreEqual(HitMark.None, Shaped(p, target, 10f).Mark, "the second blow after the change was a crit as well");
        }
    }
}
