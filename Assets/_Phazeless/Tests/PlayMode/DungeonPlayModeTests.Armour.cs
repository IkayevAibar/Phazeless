using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Armour in the dungeon: worn by the dead, lying about, put on.</summary>
    public partial class DungeonPlayModeTests
    {
        /// <summary>Everything to wear there is: on the floor and on this body.</summary>
        static List<ItemKind> EverythingWorn(ItemField field, Component body)
        {
            var all = field.Items.Select(i => i.Kind).Where(Armours.IsArmour).ToList();
            var worn = Armour.WornBy(body);
            if (worn.Body.HasValue) all.Add(worn.Body.Value);
            if (worn.Head.HasValue) all.Add(worn.Head.Value);
            all.Sort();
            return all;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonArmour_ASkeletonThatDies_DropsWhatItWore_FromWhereItWas_AndItLiesFlat()
        {
            // How what the dead drop falls, lies and is taken, under the old rule (-phazelessDropAll):
            // since rare loot most of the dead drop nothing, and which do is LootRules' (DungeonPlayModeTests.Loot).
            LootRules.DropAllForTests = true;
            var run = MakeRun();
            var p = DungeonParameters.Default;
            p.RoomCount = 5;
            run.Parameters = p;
            run.Seed = 21;
            run.EnemyLoadout = (_, __) => Loadout.Sword;
            int n = 0;
            var wear = new[] { Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet), Outfit.Of(ItemKind.Mail), Outfit.Of(ItemKind.PaddedCoat) };
            run.EnemyWears = (_, __) => wear[n++ % wear.Length];
            run.StartFloor(0);
            yield return Run(1f);
            var skeletons = run.Skeletons.SelectMany(r => r).ToList();
            Assert.That(skeletons.Count, Is.GreaterThanOrEqualTo(3));
            foreach (var s in skeletons)
            {
                var worn = Armour.WornBy(s);
                Assert.IsFalse(worn.Nothing, "it wears nothing");
                int before = run.Items.Items.Count;
                var armour = s.GetComponent<Armour>();
                var chest = s.GetComponent<ActiveRagdoll>().Part(BodyPartId.Chest).Body.position;
                Kill(s.GetComponent<Health>());
                var fell = run.Items.Items.Skip(before).ToList();
                var expected = new List<ItemKind> { ItemKind.Sword };
                if (worn.Body.HasValue) expected.Add(worn.Body.Value);
                if (worn.Head.HasValue) expected.Add(worn.Head.Value);
                CollectionAssert.AreEquivalent(expected, fell.Select(i => i.Kind), "what fell");
                foreach (var i in fell.Where(i => Armours.IsArmour(i.Kind)))
                    Assert.That(Vector3.Distance(i.Center, chest), Is.LessThan(0.8f), "it does not fall from the body");
                Assert.IsTrue(armour.Worn.Nothing, "it is still worn by the dead");
                Assert.IsFalse(s.GetComponentsInChildren<Transform>().Any(t => Armours.All.Any(a => a.Name == t.name)), "and still seen on it");
            }
            yield return RunUntil(() => AllAtRest(run.Items), 8f);
            foreach (var item in run.Items.Items.Where(i => Armours.IsArmour(i.Kind)))
            {
                float bottom = item.GetComponentsInChildren<Renderer>().Min(r => r.bounds.min.y);
                Debug.Log($"[TEST] {item.Kind.Name()} lies at {N(item.Center.y)} m, its lowest point at {N(bottom)}, rescues {item.Rescues}");
                Assert.IsTrue(item.AtRest);
                Assert.That(item.Center.y, Is.InRange(0.02f, 0.45f), item.Kind + " does not lie on the floor");
                Assert.That(bottom, Is.InRange(-0.12f, 0.15f), item.Kind + " is in the floor or above it");
                // (Laid by the rescue, it lies on its back.)
                var flat = item.FlatAt(Vector3.zero);
                Assert.That(Vector3.Angle(flat.Rotation * Vector3.forward, Vector3.up), Is.LessThan(1f));
            }
            AssertNoErrors("armour of the dead");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonArmour_TheLimitOfThingsLyingAbout_HoldsForArmourToo()
        {
            var run = MakeRun();
            run.Seed = 7;
            var p = DungeonParameters.Default;
            p.NoEnemies = true;
            run.Parameters = p;
            run.StartFloor(0);
            yield return Run(0.3f);
            var at = run.Layout.PlayerStarts[0];
            for (int i = 0; i < ItemField.MaxItems + 6; i++)
                run.Items.Drop(i % 2 == 0 ? ItemKind.Mail : ItemKind.Helmet, new ItemPose { Position = new Vector3(at.x, 1f, at.y), Rotation = Quaternion.identity });
            Assert.AreEqual(ItemField.MaxItems, run.Items.Items.Count);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator DungeonArmour_ThePlayer_PutsItOn_TheOldOneFalls_NothingIsLostOrDoubled_AndItGoesDownWithIt()
        {
            var boot = MakeBootstrap(7);
            yield return Run(1f);
            var field = boot.Run.Items;
            var arm = boot.Player.GetComponent<SwordArmController>();
            var hands = boot.Player.GetComponent<ItemHands>();
            hands.ReadInput = false;
            Assert.IsTrue(Armour.WornBy(arm).Nothing, "the player does not begin with nothing on");

            IEnumerator PutOn(ItemKind kind, Outfit expected, string prompt)
            {
                var held = arm.Loadout;
                DroppedItem item = null;
                yield return LayBefore(boot, kind, 0.7f, 0f, i => item = i);
                yield return RunUntil(() => hands.Focus == item, 2f);
                Assert.AreSame(item, hands.Focus, "it does not see the " + kind.Name());
                Assert.AreEqual(prompt, hands.Prompt);
                var before = EverythingWorn(field, arm);
                Assert.IsTrue(hands.Take());
                yield return Run(0.3f);
                Assert.AreEqual(expected, Armour.WornBy(arm));
                Assert.AreEqual(held, arm.Loadout, "the hands changed too");
                CollectionAssert.AreEqual(before, EverythingWorn(field, arm), "lost or doubled");
                yield return RunUntil(() => AllAtRest(field), 8f);
            }
            void Sweep() { foreach (var i in field.Items.ToList()) field.RemoveDisplay(i); }
            yield return PutOn(ItemKind.PaddedCoat, Outfit.Of(ItemKind.PaddedCoat), "[G] padded coat, put it on");
            yield return PutOn(ItemKind.Helmet, Outfit.Of(ItemKind.PaddedCoat, ItemKind.Helmet), "[G] helmet, put it on");
            yield return PutOn(ItemKind.Breastplate, Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet), "[G] breastplate, instead of the padded coat");
            Assert.AreEqual(1, CountItems(field, ItemKind.PaddedCoat), "the coat does not lie on the floor");
            Sweep();
            yield return PutOn(ItemKind.Mail, Outfit.Of(ItemKind.Mail, ItemKind.Helmet), "[G] mail, instead of the breastplate");
            Sweep();

            // The same again is of no use: no prompt, and a request is refused.
            DroppedItem second = null;
            yield return LayBefore(boot, ItemKind.Mail, 0.7f, 0f, i => second = i);
            yield return Run(0.5f);
            Assert.IsTrue(hands.Focus == null, "a second mail is offered: " + hands.Prompt);
            var why = ItemRefusal.None;
            field.AskToTake(arm, second.Id, 0f, r => why = r);
            yield return Run(0.2f);
            Assert.AreEqual(ItemRefusal.Useless, why);
            // Too far is too far for armour too.
            DroppedItem far = null;
            yield return LayBefore(boot, ItemKind.PaddedCoat, 2.4f, 0f, i => far = i);
            field.AskToTake(arm, far.Id, 0f, r => why = r);
            yield return Run(0.2f);
            Assert.AreEqual(ItemRefusal.TooFar, why);

            StringAssert.Contains("wearing mail+helmet", boot.GetComponent<DungeonHud>().HoldsText());
            Assert.IsTrue(boot.Run.NextFloor());
            yield return Run(0.5f);
            Assert.AreEqual(Outfit.Of(ItemKind.Mail, ItemKind.Helmet), Armour.WornBy(boot.Player.GetComponent<Health>()), "it took it off on the stairs");
            AssertNoErrors("putting armour on");
        }

        /// <summary>The enemies' weapons and kinds are what they were without armour; what they wear is the rule's.</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonArmour_ChangesNothingElseAboutAFloor()
        {
            var seen = new List<string>();
            int dressed = 0;
            foreach (bool on in new[] { true, false })
            {
                ArmourSettings.Active.On = on;
                try
                {
                    string all = "";
                    for (int floor = 2; floor < 5; floor++)
                    {
                        var run = MakeRun();
                        run.Seed = 30;
                        run.StartFloor(floor);
                        for (int r = 0; r < run.Skeletons.Count; r++)
                            foreach (var s in run.Skeletons[r])
                            {
                                var worn = Armour.WornBy(s);
                                Assert.AreEqual(EnemyMix.WearsAt(run.Layout, r, s.Kind, s.Seed), worn);
                                if (!worn.Nothing) dressed++;
                                if (!on) Assert.IsTrue(worn.Nothing);
                                all += $"{s.Kind} {s.Seed} {s.GetComponent<SwordArmController>().Loadout.Name()} {s.GetComponent<Health>().MaxHealth} {s.transform.position:F4};";
                            }
                        run.gameObject.SetActive(false);
                        Object.Destroy(run.gameObject);
                        yield return null;
                    }
                    seen.Add(all);
                }
                finally { ArmourSettings.Active.On = true; }
            }
            Assert.That(dressed, Is.GreaterThan(3));
            Assert.AreEqual(seen[0], seen[1]);
        }
    }
}
