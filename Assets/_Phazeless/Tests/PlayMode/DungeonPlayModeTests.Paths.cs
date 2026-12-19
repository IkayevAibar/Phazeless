using System.Collections;
using System.Linq;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The path tree (19 December, night): what an altar may offer as the build grows (a path's later
    /// steps after its stance, its top after one of them, the cards of two paths after both stances),
    /// that the first offers bring a stance, that an offer never comes up short, and the path screen.
    /// The fight of each step: SkeletonPlayModeTests.Paths.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        static UpgradeSet Having(params UpgradeId[] ids)
        {
            var s = new UpgradeSet();
            foreach (var id in ids) s.Add(id);
            return s;
        }

        static System.Collections.Generic.List<UpgradeSpec> Offerable(UpgradeSet have, int seeds = 400)
        {
            var seen = new System.Collections.Generic.HashSet<UpgradeId>();
            for (int seed = 1; seed <= seeds; seed++)
                foreach (var c in RewardOffers.Make(Context(seed, room: seed % 9, have: have, health: 1f)))
                    if (c.Kind == RewardKind.Upgrade) seen.Add(c.Upgrade);
            return seen.Select(Upgrades.Of).ToList();
        }

        [Test]
        public void Paths_TheTree_EveryStepNeedsWhatComesBeforeIt()
        {
            // Every card of a path with a stance needs that stance (but the stance itself); a top needs one step 2; a card of two paths both stances.
            foreach (var u in Upgrades.All)
            {
                Assert.AreNotEqual(UpgradePath.None, u.Path, u.Name + " belongs to no path");
                if (u.Path == UpgradePath.Blood) { Assert.IsTrue(Upgrades.Open(u, new UpgradeSet()), u.Name + ": blood is open to all"); continue; }
                if (u.Opens != Stance.Normal) { Assert.AreEqual(1, u.Tier); Assert.IsTrue(Upgrades.Open(u, new UpgradeSet()), u.Name); continue; }
                Assert.IsFalse(Upgrades.Open(u, new UpgradeSet()), u.Name + " is open with nothing taken");
                if (u.Tier == 3)
                {
                    Assert.IsNotNull(u.NeedsOneOf, u.Name);
                    Assert.IsFalse(Upgrades.Open(u, Having(u.Needs)), u.Name + ": a top open with the stance alone");
                    foreach (var step in u.NeedsOneOf)
                        Assert.IsTrue(Upgrades.Open(u, Having(u.Needs.Append(step).ToArray())), u.Name + " with " + step);
                }
                else Assert.IsTrue(Upgrades.Open(u, Having(u.Needs)), u.Name + " with what it needs");
                if (u.Path == UpgradePath.Duo)
                {
                    Assert.AreEqual(2, u.Needs.Length, u.Name);
                    Assert.IsFalse(Upgrades.Open(u, Having(u.Needs[0])), u.Name + " with one stance");
                }
                StringAssert.StartsWith("нужно:", Upgrades.NeedsText(u, new UpgradeSet()), u.Name);
            }
            // Three paths with a stance, each a stance, steps and one top.
            foreach (var path in UpgradePaths.WithStance)
            {
                var cards = PathScreen.InPath(path).ToList();
                Assert.AreEqual(1, cards.Count(u => u.Opens != Stance.Normal), path + ": stances");
                Assert.AreEqual(1, cards.Count(u => u.Tier == 3), path + ": tops");
                Assert.That(cards.Count(u => u.Tier == 2), Is.GreaterThanOrEqualTo(2), path + ": steps");
            }
            Assert.AreEqual(3, PathScreen.InPath(UpgradePath.Duo).Count(), "the cards of two paths");
        }

        [Test]
        public void Paths_TheAltars_OfferAPathsStepsOnlyAfterItsStance_AndAStanceFirst()
        {
            // Nothing taken: stances and blood only, and every offer has a stance.
            var fresh = Offerable(new UpgradeSet());
            Debug.Log("[Paths] offered with nothing taken: " + string.Join(", ", fresh.Select(u => u.LogName)));
            Assert.IsTrue(fresh.All(u => u.Opens != Stance.Normal || u.Path == UpgradePath.Blood || Upgrades.Open(u, new UpgradeSet())), "a later step before its stance");
            Assert.IsTrue(fresh.All(u => u.Tier == 1), "a later step with nothing taken: " + string.Join(",", fresh.Where(u => u.Tier != 1).Select(u => u.LogName)));
            for (int seed = 1; seed <= 100; seed++)
            {
                var offer = RewardOffers.Make(Context(seed, room: seed % 9, health: 0.3f));
                Assert.AreEqual(RewardDefaults.CardsPerOffer, offer.Count, $"seed {seed}: short");
                Assert.IsTrue(offer.Any(c => c.Kind == RewardKind.Upgrade && Upgrades.Of(c.Upgrade).Opens != Stance.Normal), $"seed {seed}: no stance before one is taken: {string.Join(",", offer)}");
            }
            // The storm's stance: its steps come, not the others', not its top, not a card of two paths.
            var storm = Offerable(Having(UpgradeId.StanceStorm));
            Assert.IsTrue(storm.Any(u => u.Path == UpgradePath.Storm && u.Tier == 2), "no step of the storm after its stance");
            Assert.IsFalse(storm.Any(u => u.Path == UpgradePath.Duelist && u.Tier > 1), "a duelist's step with the storm's stance only");
            Assert.IsFalse(storm.Any(u => u.Tier == 3), "a top with the stance alone");
            Assert.IsFalse(storm.Any(u => u.Path == UpgradePath.Duo), "a card of two paths with one stance");
            // A step taken: the top comes.
            var deeper = Offerable(Having(UpgradeId.StanceStorm, UpgradeId.ChainLightning));
            Assert.IsTrue(deeper.Any(u => u.Id == UpgradeId.Tempest), "the storm's top never offered after a step");
            // Two stances: their card of two paths.
            var two = Offerable(Having(UpgradeId.StanceStorm, UpgradeId.StanceHeavy));
            Assert.IsTrue(two.Any(u => u.Id == UpgradeId.Thunderclap), "no card of two paths with both stances");
            Assert.IsFalse(two.Any(u => u.Id == UpgradeId.Spark || u.Id == UpgradeId.BladeMaster), "a card of two paths without its stances");
            // Every build of a run: three cards, as long as anything is left (the gate never starves an altar).
            var rng = new System.Random(5);
            for (int run = 0; run < 40; run++)
            {
                var have = new UpgradeSet();
                for (int altar = 0; altar < 10; altar++)
                {
                    var offer = RewardOffers.Make(Context(run * 31 + altar, room: altar, have: have, health: 1f));
                    Assert.AreEqual(RewardDefaults.CardsPerOffer, offer.Count, $"run {run} altar {altar}: short with {have}");
                    var ups = offer.Where(c => c.Kind == RewardKind.Upgrade).ToList();
                    foreach (var c in ups) Assert.IsTrue(Upgrades.Open(Upgrades.Of(c.Upgrade), have), $"run {run}: {c} offered before what it needs ({have})");
                    if (ups.Count > 0) have.Add(ups[rng.Next(ups.Count)].Upgrade);
                }
            }
        }

        [UnityTest]
        public IEnumerator Paths_ThePathScreen_OpensWithP_AndSaysWhatIsTaken_WhatIsOpen_WhatIsShut()
        {
            var boot = MakeBootstrap(3);
            yield return null;
            var screen = boot.PathScreen;
            Assert.IsNotNull(screen, "no path screen");
            Assert.IsFalse(screen.Shown);
            screen.Toggle();
            Assert.IsTrue(screen.Shown);
            Assert.AreEqual(1, screen.Opens);
            var have = Having(UpgradeId.StanceQuick, UpgradeId.Crit);
            Assert.AreEqual(PathScreen.NodeState.Taken, PathScreen.StateOf(Upgrades.Of(UpgradeId.StanceQuick), have, false, true));
            Assert.AreEqual(PathScreen.NodeState.Open, PathScreen.StateOf(Upgrades.Of(UpgradeId.Flourish), have, false, true));
            Assert.AreEqual(PathScreen.NodeState.Open, PathScreen.StateOf(Upgrades.Of(UpgradeId.StanceStorm), have, false, true));
            Assert.AreEqual(PathScreen.NodeState.Shut, PathScreen.StateOf(Upgrades.Of(UpgradeId.Tempest), have, false, true));
            Assert.AreEqual(PathScreen.NodeState.Shut, PathScreen.StateOf(Upgrades.Of(UpgradeId.Spark), have, false, true));
            Assert.AreEqual(2, PathScreen.StepsTaken(UpgradePath.Duelist, have));
            StringAssert.Contains("Грозовая стойка", Upgrades.NeedsText(Upgrades.Of(UpgradeId.Spark), have));
            // A node says it in one short line; the panel under the tree says it in full.
            Assert.AreEqual("нужна «Грозовая стойка»", PathScreen.ShortNeeds(Upgrades.Of(UpgradeId.Spark), have));
            Assert.AreEqual("нужны обе стойки", PathScreen.ShortNeeds(Upgrades.Of(UpgradeId.Thunderclap), have));
            Assert.AreEqual("нужен ещё шаг этого пути", PathScreen.ShortNeeds(Upgrades.Of(UpgradeId.Tempest), Having(UpgradeId.StanceStorm)));
            Assert.AreEqual("", PathScreen.ShortNeeds(Upgrades.Of(UpgradeId.Flourish), have));
            yield return null; // drawn once (no exception in OnGUI)
            screen.Toggle();
            Assert.IsFalse(screen.Shown);
            AssertNoErrors(nameof(Paths_ThePathScreen_OpensWithP_AndSaysWhatIsTaken_WhatIsOpen_WhatIsShut));
        }
    }
}
