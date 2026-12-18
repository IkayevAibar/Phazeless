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
    /// <summary>
    /// Rare loot (LootRules): most of the dead drop nothing and keep it on them; about one in four
    /// skeletons drops one thing; one a room; a ghoul's dagger almost never; no floor without a
    /// drop; the boss and -phazelessDropAll as before.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        static List<LootRules.Thing> Things(params (ItemKind kind, bool unheld)[] t) =>
            t.Select(x => new LootRules.Thing { Kind = x.kind, Unheld = x.unheld }).ToList();

        [Test]
        public void Loot_Rules_HandsOften_ArmourRarely_OneThingAtMost_WeightedToKindsNotHeldThisRun()
        {
            const int N = 20000;
            int hand = 0, armour = 0, mace = 0, ghoulDrops = 0;
            var gear = Things((ItemKind.Mace, true), (ItemKind.Shield, false), (ItemKind.Mail, true), (ItemKind.Helmet, true));
            var counts = new Dictionary<ItemKind, int>();
            foreach (var k in new[] { ItemKind.PaddedCoat, ItemKind.Mail, ItemKind.Breastplate, ItemKind.Helmet })
            {
                int n = 0;
                for (int i = 0; i < N; i++)
                    if (LootRules.Decide(DungeonRandom.Derive(777, i, (int)k), EnemyKind.Skeleton, Things((k, true)), 1, false, new LootRules.FloorState(), out _).HasValue) n++;
                counts[k] = n;
                Assert.That(n / (float)N, Is.InRange(LootRules.ArmourChanceOf(k) - 0.01f, LootRules.ArmourChanceOf(k) + 0.01f), k + " alone");
            }
            Assert.That(counts[ItemKind.Breastplate], Is.LessThan(counts[ItemKind.Mail]), "the breastplate is not the rarest");
            Assert.That(counts[ItemKind.Breastplate], Is.LessThan(counts[ItemKind.PaddedCoat]), "the breastplate is not the rarest");
            for (int i = 0; i < N; i++)
            {
                int seed = DungeonRandom.Derive(12345, i, 7);
                var pick = LootRules.Decide(seed, EnemyKind.Skeleton, gear, room: 1, lastOrdinary: false, new LootRules.FloorState(), out var why);
                Assert.AreEqual(pick, LootRules.Decide(seed, EnemyKind.Skeleton, gear, 1, false, new LootRules.FloorState(), out _), "the same seed, another answer");
                if (!pick.HasValue) { Assert.AreEqual(LootReason.Nothing, why); continue; }
                if (Armours.IsArmour(pick.Value)) { armour++; Assert.AreEqual(LootReason.RolledArmour, why); }
                else { hand++; Assert.AreEqual(LootReason.Rolled, why); if (pick.Value == ItemKind.Mace) mace++; }
            }
            for (int i = 0; i < N; i++)
                if (LootRules.Decide(DungeonRandom.Derive(4242, i), EnemyKind.Ghoul, Things((ItemKind.Dagger, true)), 1, false, new LootRules.FloorState(), out _).HasValue) ghoulDrops++;
            float handRate = hand / (float)N, armourRate = armour / (float)N, maceShare = mace / (float)hand, ghoulRate = ghoulDrops / (float)N;
            float expectArmour = (1f - LootRules.SkeletonHandChance) * (1f - (1f - LootRules.MailChance) * (1f - LootRules.HelmetChance));
            Debug.Log($"[TEST] loot: a skeleton with a mace, a shield, mail and a helmet drops from its hands {handRate:P1}, armour {armourRate:P1} (expected {expectArmour:P1}); " +
                      $"the mace (a kind not held yet) is {maceShare:P1} of the hands' drops (4 : 1 would be 80 %); armour alone: {string.Join(", ", counts.Select(c => $"{c.Key} {c.Value / (float)N:P1}"))}; ghouls {ghoulRate:P1}");
            Assert.That(handRate, Is.InRange(LootRules.SkeletonHandChance - 0.015f, LootRules.SkeletonHandChance + 0.015f));
            Assert.That(armourRate, Is.InRange(expectArmour - 0.01f, expectArmour + 0.01f));
            Assert.That(maceShare, Is.InRange(0.76f, 0.84f), "not weighted towards kinds not held in this run");
            Assert.That(ghoulRate, Is.InRange(0.01f, 0.05f), "a ghoul's dagger is not 'almost never'");
        }

        [Test]
        public void Loot_Rules_OneDropARoom_PityAfterAStretchWithout_AndTheFloorsLastEnemyIfNoneDropped()
        {
            // Two in a room whose rolls both say yes: the second keeps its things.
            var gear = Things((ItemKind.Mace, true));
            var yes = Enumerable.Range(0, 2000).Select(i => DungeonRandom.Derive(99, i)).Where(s => LootRules.Roll(s, LootRules.RollSalt) < LootRules.SkeletonHandChance).Take(2).ToArray();
            var no = Enumerable.Range(0, 2000).Select(i => DungeonRandom.Derive(98, i)).Where(s => LootRules.Roll(s, LootRules.RollSalt) >= LootRules.SkeletonHandChance).Take(20).ToArray();
            var floor = new LootRules.FloorState();
            Assert.IsTrue(LootRules.Decide(yes[0], EnemyKind.Skeleton, gear, 2, false, floor, out _).HasValue);
            Assert.IsNull(LootRules.Decide(yes[1], EnemyKind.Skeleton, gear, 2, false, floor, out var why));
            Assert.AreEqual(LootReason.RoomHadOne, why);
            Assert.IsTrue(LootRules.Decide(yes[1], EnemyKind.Skeleton, gear, 3, false, floor, out _).HasValue, "another room is another room");

            // A stretch without: after PityAfterKills the next one that has something nobody holds drops it.
            floor = new LootRules.FloorState();
            for (int k = 0; k < LootRules.PityAfterKills; k++)
                Assert.IsNull(LootRules.Decide(no[k], EnemyKind.Skeleton, gear, 1 + k, false, floor, out _), "kill " + k);
            Assert.IsNull(LootRules.Decide(no[10], EnemyKind.Skeleton, Things((ItemKind.Sword, false)), 9, false, floor, out _), "pity for what everybody holds");
            Assert.AreEqual(ItemKind.Mace, LootRules.Decide(no[11], EnemyKind.Skeleton, Things((ItemKind.Sword, false), (ItemKind.Mace, true)), 10, false, floor, out why));
            Assert.AreEqual(LootReason.Pity, why);
            // Pity never gives armour.
            var armourOnly = new LootRules.FloorState { KillsSinceDrop = 50 };
            var noArmour = Enumerable.Range(0, 2000).Select(i => DungeonRandom.Derive(97, i)).First(x => LootRules.Roll(x, LootRules.ArmourSalt + (int)ItemKind.Mail) >= LootRules.MailChance);
            Assert.IsNull(LootRules.Decide(noArmour, EnemyKind.Skeleton, Things((ItemKind.Mail, true)), 1, false, armourOnly, out _), "pity gave armour");

            // The floor's last ordinary enemy, nothing dropped yet: it drops from its hands (never armour by this rule).
            floor = new LootRules.FloorState();
            Assert.IsNull(LootRules.Decide(no[0], EnemyKind.Skeleton, gear, 1, false, floor, out _));
            Assert.AreEqual(ItemKind.Sword, LootRules.Decide(no[1], EnemyKind.Skeleton, Things((ItemKind.Sword, false), (ItemKind.Mail, true)), 1, true, floor, out why));
            Assert.AreEqual(LootReason.FloorGuarantee, why);
            // A ghoul never by pity or the guarantee: its dagger only by its own roll.
            var ghoulNo = no.First(x => LootRules.Roll(x, LootRules.RollSalt) >= LootRules.GhoulChance);
            Assert.IsNull(LootRules.Decide(ghoulNo, EnemyKind.Ghoul, Things((ItemKind.Dagger, true)), 1, true, new LootRules.FloorState { KillsSinceDrop = 50 }, out why));
            Assert.AreEqual(LootReason.Nothing, why);
            // ...and nothing for one that has nothing.
            Assert.IsNull(LootRules.Decide(no[2], EnemyKind.Skeleton, Things(), 1, true, new LootRules.FloorState(), out why));
            Assert.AreEqual(LootReason.HadNothing, why);
        }

        /// <summary>
        /// Played out on whole runs as the dungeon makes them (5 floors, the boss aside; the player
        /// begins with a sword and tries every weapon and shield that drops): weapons and shields come
        /// often, body armour once or twice a run, the breastplate rarest; no floor without a find;
        /// a room has one at most; a ghoul's dagger only by its roll.
        /// </summary>
        [Test]
        public void Loot_OnGeneratedRuns_HandsComeOften_BodyArmourOnceOrTwiceARun_NoFloorIsStarved()
        {
            const int Runs = 200;
            int deaths = 0, hands = 0, pity = 0, guarantee = 0, newKinds = 0;
            var armour = new Dictionary<ItemKind, int> { [ItemKind.PaddedCoat] = 0, [ItemKind.Mail] = 0, [ItemKind.Breastplate] = 0, [ItemKind.Helmet] = 0 };
            for (int seed = 1; seed <= Runs; seed++)
            {
                var held = new HashSet<ItemKind> { ItemKind.Sword };
                for (int f = 0; f < 5; f++)
                {
                    var p = DungeonParameters.Default;
                    p.Floor = f;
                    p.Floors = 5;
                    var layout = DungeonGenerator.Generate(seed * 31 + f, p);
                    var state = new LootRules.FloorState();
                    int dead = 0, here = 0, total = 0;
                    foreach (var room in layout.Rooms)
                        for (int i = 0; i < room.EnemySpawns.Count; i++)
                        {
                            var k = EnemyMix.At(layout, room.Index, i);
                            if (!Enemies.Of(k).IsBoss && k != EnemyKind.Ghoul) total++;
                        }
                    var perRoom = new HashSet<int>();
                    foreach (var room in layout.Rooms)
                        for (int i = 0; i < room.EnemySpawns.Count; i++)
                        {
                            int s = DungeonRandom.Derive(layout.Seed, room.Index, i);
                            var kind = EnemyMix.At(layout, room.Index, i);
                            if (Enemies.Of(kind).IsBoss) continue;
                            var loadout = EnemyMix.HoldsAt(layout, room.Index, kind, s);
                            var worn = EnemyMix.WearsAt(layout, room.Index, kind, s);
                            var things = new List<LootRules.Thing>();
                            if (!Weapons.Of(loadout.Weapon()).Nothing) things.Add(new LootRules.Thing { Kind = loadout.Weapon(), Unheld = !held.Contains(loadout.Weapon()) });
                            if (loadout.HasShield()) things.Add(new LootRules.Thing { Kind = ItemKind.Shield, Unheld = !held.Contains(ItemKind.Shield) });
                            if (worn.Body is ItemKind b) things.Add(new LootRules.Thing { Kind = b, Unheld = true });
                            if (worn.Head is ItemKind h) things.Add(new LootRules.Thing { Kind = h, Unheld = true });
                            if (kind != EnemyKind.Ghoul) dead++;
                            var pick = LootRules.Decide(s, kind, things, room.Index, kind != EnemyKind.Ghoul && dead == total, state, out var why);
                            deaths++;
                            if (!pick.HasValue) continue;
                            here++;
                            Assert.IsTrue(perRoom.Add(room.Index), $"seed {seed} floor {f}: two drops in room {room.Index}");
                            if (kind == EnemyKind.Ghoul) Assert.AreEqual(LootReason.Rolled, why, "a ghoul's dagger other than by its roll");
                            if (why == LootReason.Pity) pity++;
                            if (why == LootReason.FloorGuarantee) guarantee++;
                            if (Armours.IsArmour(pick.Value)) { armour[pick.Value]++; continue; }
                            hands++;
                            if (held.Add(pick.Value)) newKinds++;
                        }
                    if (total > 0) Assert.That(here, Is.GreaterThanOrEqualTo(1), $"seed {seed} floor {f}: nothing dropped on the whole floor");
                }
            }
            float body = (armour[ItemKind.PaddedCoat] + armour[ItemKind.Mail] + armour[ItemKind.Breastplate]) / (float)Runs;
            Debug.Log($"[TEST] loot on {Runs} generated runs: {deaths / (float)Runs:F1} deaths a run; a run gives {hands / (float)Runs:F1} weapons or shields " +
                      $"({newKinds / (float)Runs:F1} of kinds not held before; {pity / (float)Runs:F1} by pity, {guarantee / (float)Runs:F2} by the floor's guarantee), " +
                      $"body armour {body:F2} (padded coat {armour[ItemKind.PaddedCoat] / (float)Runs:F2}, mail {armour[ItemKind.Mail] / (float)Runs:F2}, breastplate {armour[ItemKind.Breastplate] / (float)Runs:F2}), helmets {armour[ItemKind.Helmet] / (float)Runs:F2}");
            Assert.That(body, Is.InRange(0.8f, 2.4f), "body armour is not about one or two pieces a run");
            Assert.That(armour[ItemKind.Breastplate], Is.LessThan(armour[ItemKind.Mail]));
            Assert.That(armour[ItemKind.Breastplate], Is.LessThan(armour[ItemKind.PaddedCoat]));
            Assert.That(hands, Is.GreaterThan(3 * armour.Values.Sum()), "weapons and shields are not clearly more common than armour");
        }

        /// <summary>
        /// In the game: a dead skeleton that drops nothing keeps its weapon, shield and armour on its
        /// body, where they are seen but cannot be taken; one that drops its weapon lets go of its
        /// shield too, as remains nobody can take. The log of the dungeon says why.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Loot_TheDeadKeepWhatTheyDoNotDrop_OnTheirBodies_AndRemainsCannotBeTaken()
        {
            var boot = MakeBootstrap(21, noEnemies: false);
            yield return Run(0.5f);
            var run = boot.Run;
            // Every skeleton of the floor, one by one, by a blow that says the player struck it.
            var decided = new List<(SkeletonBrain brain, ItemKind? item, LootReason why)>();
            run.LootDecided += (b, i, w) => decided.Add((b, i, w));
            var all = run.Skeletons.SelectMany(l => l).Where(s => s != null).ToList();
            var held = all.ToDictionary(s => s, s => (s.GetComponent<SwordArmController>().Loadout, Armour.WornBy(s)));
            foreach (var s in all)
            {
                var h = s.GetComponent<Health>();
                var hit = new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = boot.Player };
                h.ApplyHit(in hit);
                yield return null;
            }
            yield return RunUntil(() => AllAtRest(run.Items), 8f);
            Assert.AreEqual(all.Count, decided.Count, "a death without a decision");
            var takeable = run.Items.Items.Where(i => !i.Remains).ToList();
            Debug.Log($"[TEST] loot in the game: {all.Count} dead, {takeable.Count} drop(s): {string.Join(", ", decided.Select(d => $"{d.brain.name} {d.why} {(d.item.HasValue ? d.item.Value.LogName() : "-")}"))}; remains {run.Items.Items.Count(i => i.Remains)}");
            Assert.AreEqual(decided.Count(d => d.item.HasValue), takeable.Count, "what dropped is not what was decided");
            Assert.That(takeable.Count, Is.GreaterThanOrEqualTo(1), "the floor's guarantee");
            foreach (var d in decided)
            {
                var arm = d.brain.GetComponent<SwordArmController>();
                var before = held[d.brain];
                if (!d.item.HasValue)
                {
                    // Nothing dropped: everything still on it, seen, its hands not empty.
                    Assert.IsFalse(arm.EmptyHanded, d.brain.name + " let go of what it kept");
                    Assert.AreEqual(before.Loadout, arm.Loadout);
                    Assert.AreEqual(before.Item2, Armour.WornBy(d.brain), d.brain.name + " lost its armour");
                    Assert.IsTrue(arm.Sword.GetComponentsInChildren<Renderer>().Any(r => r.enabled && r.name != "Hand"), d.brain.name + "'s weapon is not seen");
                }
                else if (Armours.IsArmour(d.item.Value))
                {
                    Assert.IsFalse(arm.EmptyHanded, "a piece of armour opened the hands");
                    Assert.IsFalse(Armour.WornBy(d.brain).Has(d.item.Value), "the dropped piece is still worn");
                }
                else
                {
                    Assert.IsTrue(arm.EmptyHanded);
                    if (before.Loadout.HasShield() && !Weapons.Of(before.Loadout.Weapon()).Nothing)
                        Assert.AreEqual(1, run.Items.Items.Count(i => i.Remains), "the other hand's piece is not lying there as remains");
                }
            }
            // Nobody can take the remains, or a dead one's weapon: no prompt, no request.
            var me = boot.Player.GetComponent<ActiveRagdoll>();
            var myArm = boot.Player.GetComponent<SwordArmController>();
            var offered = run.Items.NearestFor(me, myArm.Loadout);
            Assert.IsTrue(offered == null || !offered.Remains, "remains are offered");
            foreach (var r in run.Items.Items.Where(i => i.Remains).ToList())
            {
                ItemRefusal answer = ItemRefusal.None;
                run.Items.AskToTake(myArm, r.Id, 100f, a => answer = a);
                yield return new WaitForFixedUpdate();
                yield return new WaitForFixedUpdate();
                Assert.AreEqual(ItemRefusal.Gone, answer, "the remains could be taken");
                Assert.IsTrue(r != null, "the remains went when asked for");
            }
            Object.Destroy(boot.gameObject);
            AssertNoErrors("loot in the game");
        }

        /// <summary>The boss drops everything (its death ends the run); -phazelessDropAll brings the old rule back for everybody.</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Loot_DropAll_AndTheBoss_DropEverything_AsBefore()
        {
            try
            {
                LootRules.DropAllForTests = true;
                var run = MakeRun();
                var p = DungeonParameters.Default;
                p.RoomCount = 3;
                run.Parameters = p;
                run.Seed = 21;
                run.EnemyLoadout = (_, __) => Loadout.MaceShield;
                run.EnemyWears = (_, __) => Outfit.Of(ItemKind.Mail, ItemKind.Helmet);
                run.StartFloor(0);
                yield return Run(0.5f);
                var brain = run.Skeletons[1][0];
                Kill(brain.GetComponent<Health>());
                Assert.AreEqual(4, run.Items.Items.Count(i => !i.Remains), "with -phazelessDropAll the dead drop everything");
                Object.Destroy(run.gameObject);
                yield return null;
            }
            finally { LootRules.DropAllForTests = false; }

            var boss = MakeRun();
            var q = DungeonParameters.Default;
            q.RoomCount = 2;
            q.Floors = 1;
            boss.Parameters = q;
            boss.Seed = 5;
            boss.StartFloor(0);
            yield return Run(0.5f);
            var warden = boss.Skeletons.SelectMany(l => l).Single(s => Enemies.Of(s.GetComponent<ActiveRagdoll>().Enemy.Value).IsBoss);
            var worn = Armour.WornBy(warden);
            int expected = 1 + (warden.GetComponent<SwordArmController>().Shield != null ? 1 : 0) + (worn.Body.HasValue ? 1 : 0) + (worn.Head.HasValue ? 1 : 0);
            Kill(warden.GetComponent<Health>());
            Assert.AreEqual(expected, boss.Items.Items.Count(i => !i.Remains), "the boss dropped less than everything");
            Object.Destroy(boss.gameObject);
            AssertNoErrors("drop all");
        }
    }
}
