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
    /// What lies on the dungeon's floor (ItemField): what a dead skeleton lets go of, picking it
    /// up, putting the shield down, and what carries over. Skeletons are killed here with one hit
    /// from nowhere: how they die is tested elsewhere.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        static void Kill(Health health)
        {
            var hit = new HitInfo { Part = BodyPartId.Chest, Point = health.Ragdoll.Pelvis.position, Damage = 1e5f };
            health.ApplyHit(in hit);
            Assert.IsTrue(health.IsDead);
        }

        static DungeonBootstrap MakeBootstrap(int seed, bool noEnemies = true)
        {
            var go = new GameObject("Dungeon");
            go.SetActive(false);
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = seed;
            boot.RoomCount = 3;
            boot.NoEnemies = noEnemies;
            go.SetActive(true);
            return boot;
        }

        /// <summary>Every kind of thing that can lie on the floor.</summary>
        static readonly ItemKind[] EveryItem = Weapons.All.Select(w => w.Kind).Append(ItemKind.Shield).ToArray();

        static int CountItems(ItemField field, ItemKind kind)
        {
            int n = 0;
            foreach (var item in field.Items) if (item.Kind == kind) n++;
            return n;
        }

        static bool AllAtRest(ItemField field)
        {
            foreach (var item in field.Items) if (!item.AtRest) return false;
            return true;
        }

        /// <summary>An item at rest this far in front of (and to the right of) the player.</summary>
        static IEnumerator LayBefore(DungeonBootstrap boot, ItemKind kind, float ahead, float right, System.Action<DroppedItem> made)
        {
            var body = boot.Player.GetComponent<ActiveRagdoll>();
            var forward = body.Pelvis.rotation * Vector3.forward;
            forward.y = 0f;
            forward.Normalize();
            var at = body.Pelvis.position + forward * ahead + Vector3.Cross(Vector3.up, forward) * right;
            at.y = 0.4f;
            var rotation = Quaternion.LookRotation(Vector3.Cross(Vector3.up, forward), Vector3.up);
            float center = kind == ItemKind.Shield ? 0f : 0.35f;
            var item = boot.Run.Items.Drop(kind, new ItemPose { Position = at - rotation * Vector3.forward * center, Rotation = rotation });
            yield return RunUntil(() => item.AtRest, 8f);
            Assert.IsTrue(item.AtRest, "the item does not come to rest");
            made(item);
        }

        // ------------------------------------------------------------------ falling

        [UnityTest]
        public IEnumerator Items_ASkeletonThatDies_DropsItsWeaponAndItsShield_TheyFallWithTheSpeedTheyHad_AndStay()
        {
            // How what the dead drop falls, lies and is taken, under the old rule (-phazelessDropAll):
            // since rare loot most of the dead drop nothing, and which do is LootRules' (DungeonPlayModeTests.Loot).
            LootRules.DropAllForTests = true;
            foreach (var loadout in new[] { Loadout.MaceShield, Loadout.Sword })
            {
                var run = MakeRun();
                var p = DungeonParameters.Default;
                p.RoomCount = 3;
                run.Parameters = p;
                run.Seed = 21;
                run.EnemyLoadout = (_, __) => loadout;
                run.StartFloor(0);
                yield return Run(1f);
                Assert.AreEqual(0, run.Items.Items.Count, "something lies about before anybody died");
                var brain = run.Skeletons[1][0];
                var health = brain.GetComponent<Health>();
                var arm = brain.GetComponent<SwordArmController>();
                Assert.IsTrue(brain.GetComponent<ItemHands>() == null, "a skeleton can pick things up");
                arm.Sword.Body.linearVelocity = new Vector3(2f, 1f, 0f);
                var at = arm.Sword.Body.position;
                Kill(health);

                var items = run.Items.Items;
                Assert.AreEqual(loadout.HasShield() ? 2 : 1, items.Count, "what fell");
                Assert.AreEqual(loadout.Weapon(), items[0].Kind);
                Assert.That(Vector3.Distance(items[0].Body.position, at), Is.LessThan(0.01f), "the weapon does not fall from the hand");
                Assert.That(Vector3.Distance(items[0].Body.linearVelocity, new Vector3(2f, 1f, 0f)), Is.LessThan(0.01f), "the weapon lost its motion");
                if (loadout.HasShield())
                {
                    Assert.AreEqual(ItemKind.Shield, items[1].Kind);
                    var forearm = brain.GetComponent<ActiveRagdoll>().Part(BodyPartId.LowerArmL).Body;
                    Assert.That(Vector3.Distance(items[1].Body.position, forearm.position), Is.LessThan(0.4f), "the shield does not fall from the arm");
                }
                // The hands are empty: nothing seen, nothing touched.
                Assert.IsTrue(arm.EmptyHanded);
                foreach (var c in arm.Sword.GetComponentsInChildren<Collider>()) Assert.IsFalse(c.enabled, "the dead hand's weapon can still be touched");
                foreach (var r in arm.Sword.GetComponentsInChildren<Renderer>()) Assert.IsTrue(!r.enabled || r.name == "Hand", r.name + " is still seen in the dead hand");
                if (loadout.HasShield()) Assert.IsFalse(arm.Shield.gameObject.activeInHierarchy);

                double died = Time.timeAsDouble;
                yield return RunUntil(() => AllAtRest(run.Items), 8f);
                string where = "";
                foreach (var item in items)
                {
                    where += $" {item.Kind.Name()} {N(Flat(item.Center, at))} m away, {N(item.Center.y)} m high, rescues {item.Rescues};";
                    Assert.IsTrue(item.AtRest, item.Kind + " does not come to rest");
                    Assert.That(item.Center.y, Is.InRange(-0.02f, 0.6f), item.Kind + " does not lie on the floor");
                    Assert.AreEqual(1, run.Layout.AreaAt(new Vector2(item.Center.x, item.Center.z)), item.Kind + " left the room");
                }
                Debug.Log($"[TEST] dropped {loadout.Name()}: at rest after {N(Time.timeAsDouble - died)} s:{where}");
                Assert.IsTrue(run.IsCleared(1));
                var lying = new List<Vector3>();
                foreach (var item in items) lying.Add(item.Center);
                yield return Run(3f);
                for (int i = 0; i < items.Count; i++) Assert.That(Vector3.Distance(lying[i], items[i].Center), Is.LessThan(1e-3f), "it did not stay where it lay");
                // They go with the floor; numbers go on.
                var first = items[0];
                ushort last = items[items.Count - 1].Id;
                Assert.IsTrue(run.NextFloor());
                yield return null;
                Assert.IsTrue(first == null, "an item of the old floor is still there");
                Assert.AreEqual(0, run.Items.Items.Count);
                Assert.That(run.Items.NextId, Is.GreaterThan(last), "an item's number is used again");
                Object.Destroy(run.gameObject);
                yield return null;
            }
            AssertNoErrors("dropped items");
        }

        // ------------------------------------------------------------------ things for both hands

        /// <summary>Everything there is of weapons and shields: on the floor and in these hands.</summary>
        static List<ItemKind> Everything(ItemField field, SwordArmController arm)
        {
            var all = field.Items.Select(i => i.Kind).ToList();
            if (!Weapons.Of(arm.Loadout.Weapon()).Nothing) all.Add(arm.Loadout.Weapon());
            if (arm.Loadout.HasShield()) all.Add(ItemKind.Shield);
            all.Sort();
            return all;
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator Items_ATwoHandedWeaponAndAShield_TakeTurns_AndNothingIsLostOrDoubled()
        {
            var boot = MakeBootstrap(7);
            yield return Run(1f);
            var field = boot.Run.Items;
            var arm = boot.Player.GetComponent<SwordArmController>();
            var hands = boot.Player.GetComponent<ItemHands>();
            DroppedItem halberd = null, shield = null;
            yield return LayBefore(boot, ItemKind.Shield, 0.9f, 0.3f, i => shield = i);
            yield return LayBefore(boot, ItemKind.Halberd, 0.6f, -0.2f, i => halberd = i);
            var before = Everything(field, arm);

            IEnumerator Take(DroppedItem item, Loadout expected, string prompt)
            {
                // Two things in reach: asked for by name, as a press on the marked one would.
                var held = arm.Loadout;
                Assert.AreEqual(expected, held.With(item.Kind));
                if (hands.Focus == item) StringAssert.Contains(prompt, hands.Prompt);
                field.AskToTake(arm, item.Id);
                yield return Run(1.2f);
                Assert.AreEqual(expected, arm.Loadout);
                CollectionAssert.AreEqual(before, Everything(field, arm), $"{held.Name()} took a {item.Kind.Name()}");
                Assert.AreEqual(expected.HasShield(), arm.Shield != null);
            }
            yield return Take(shield, Loadout.SwordShield, "shield");
            yield return Take(halberd, Loadout.Halberd, "halberd, and drop the shield");
            Assert.AreEqual(1, CountItems(field, ItemKind.Shield), "there is no arm for the shield: it does not lie on the floor");
            Assert.AreEqual(1, CountItems(field, ItemKind.Sword));
            Assert.That(arm.SecondGripOff, Is.LessThan(0.1f), "the left hand is not on it");
            yield return RunUntil(() => AllAtRest(field), 8f);
            yield return Take(field.Items.First(i => i.Kind == ItemKind.Shield), Loadout.FistsShield, "shield, and drop the halberd");
            Assert.AreEqual(1, CountItems(field, ItemKind.Halberd));
            yield return RunUntil(() => AllAtRest(field), 8f);
            yield return Take(field.Items.First(i => i.Kind == ItemKind.Sword), Loadout.SwordShield, "sword");
            Assert.AreEqual(1, field.Items.Count, "bare hands lie on the floor");

            // Any order, many times over.
            var dice = new System.Random(5);
            int taken = 0;
            for (int n = 0; n < 12; n++)
            {
                var item = field.Items[dice.Next(field.Items.Count)];
                var held = arm.Loadout;
                if (!ItemField.IsUseful(held, item.Kind)) continue;
                field.AskToTake(arm, item.Id, 3f);
                yield return Run(1.1f);
                if (arm.Loadout != held) taken++;
                Assert.IsTrue(arm.Loadout == held || arm.Loadout == held.With(item.Kind), $"{held.Name()} -> {arm.Loadout.Name()}");
                CollectionAssert.AreEqual(before, Everything(field, arm), $"after {held.Name()} -> {arm.Loadout.Name()}");
                if (n % 4 == 3 && arm.Shield != null)
                {
                    field.AskToPutDown(arm);
                    yield return Run(1.1f);
                    CollectionAssert.AreEqual(before, Everything(field, arm), "after putting the shield down");
                }
            }
            Assert.That(taken, Is.GreaterThan(4), "hardly anything changed hands: this shows nothing");

            // Bare hands are kept like anything else, and are nothing to drop.
            arm.Equip(Loadout.Fists);
            yield return Run(0.3f);
            int lying = field.Items.Count;
            Kill(boot.Player.GetComponent<Health>());
            yield return Run(0.3f);
            Assert.AreEqual(lying, field.Items.Count);
            Object.Destroy(boot.gameObject);
            AssertNoErrors("both hands");
        }

        // ------------------------------------------------------------------ who is in the rooms

        [Test]
        public void EnemyMix_ComesFromTheSeed_NoneInTheFirstRoom_AndNeverMoreThanHalfOfARoom()
        {
            int enemies = 0, ghouls = 0, floorsWithout = 0;
            const int seeds = 60;
            for (int seed = 1; seed <= seeds; seed++)
                foreach (int floor in new[] { 0, 2 })
                {
                    var p = DungeonParameters.Default;
                    p.Floor = floor;
                    var layout = DungeonGenerator.Generate(seed, p);
                    int here = 0, firstRoom = -1;
                    for (int s = 0; floor == 0 && s < 40; s++)
                        for (int r = 0; r < layout.Rooms.Count; r++)
                            if (layout.Rooms[r].EnemySpawns.Count > 0)
                            {
                                Assert.IsFalse(EnemyMix.HoldsAt(layout, r, EnemyKind.Skeleton, 100 * seed + s).IsTwoHanded(), "a two-handed weapon in the first room with enemies");
                                break;
                            }
                    for (int r = 0; r < layout.Rooms.Count; r++)
                    {
                        int n = layout.Rooms[r].EnemySpawns.Count, inRoom = 0;
                        if (n > 0 && firstRoom < 0) firstRoom = r;
                        for (int i = 0; i < n; i++)
                        {
                            var kind = EnemyMix.At(layout, r, i);
                            Assert.AreEqual(kind, EnemyMix.At(DungeonGenerator.Generate(seed, p), r, i), "not from the seed alone");
                            if (kind == EnemyKind.Ghoul) inRoom++;
                        }
                        enemies += n;
                        here += inRoom;
                        Assert.That(inRoom, Is.LessThanOrEqualTo(n / 2), $"seed {seed}, room {r}");
                        if (floor == 0 && r == firstRoom) Assert.AreEqual(0, inRoom, "a ghoul in the first room with enemies");
                    }
                    ghouls += here;
                    if (here == 0) floorsWithout++;
                }
            Debug.Log($"[TEST] enemy mix: {ghouls} ghouls among {enemies} enemies of {2 * seeds} floors, {floorsWithout} floors without one");
            Assert.That((float)ghouls / enemies, Is.InRange(0.12f, 0.4f));
            Assert.That(floorsWithout, Is.LessThan(seeds / 2));
        }

        [UnityTest]
        public IEnumerator Ghouls_StandWhereTheMixSays_DropTheirDaggers_AndThePlayerFightsWithOne()
        {
            // How what the dead drop falls, lies and is taken, under the old rule (-phazelessDropAll):
            // since rare loot most of the dead drop nothing, and which do is LootRules' (DungeonPlayModeTests.Loot).
            LootRules.DropAllForTests = true;
            var boot = MakeBootstrap(12, noEnemies: false);
            boot.Run.EnemyAt = (_, __, index) => index == 0 ? EnemyKind.Ghoul : EnemyKind.Skeleton;
            boot.Run.StartFloor(0);
            yield return Run(0.6f);
            SkeletonBrain ghoul = null;
            foreach (var room in boot.Run.Skeletons)
                for (int i = 0; i < room.Count; i++)
                {
                    Assert.AreEqual(i == 0 ? EnemyKind.Ghoul : EnemyKind.Skeleton, room[i].Kind);
                    Assert.AreEqual(Enemies.Of(room[i].Kind).MaxHealth, room[i].GetComponent<Health>().MaxHealth, 0.01f);
                    if (i == 0) Assert.AreEqual(Loadout.Dagger, room[i].GetComponent<SwordArmController>().Loadout);
                    if (i == 0 && ghoul == null) ghoul = room[i];
                }
            Assert.IsNotNull(ghoul);
            Kill(ghoul.GetComponent<Health>());
            yield return RunUntil(() => AllAtRest(boot.Run.Items), 8f);
            Assert.AreEqual(1, CountItems(boot.Run.Items, ItemKind.Dagger), "a dead ghoul drops its dagger");

            DroppedItem dagger = null;
            yield return LayBefore(boot, ItemKind.Dagger, 0.9f, 0f, i => dagger = i);
            var hands = boot.Player.GetComponent<ItemHands>();
            yield return RunUntil(() => hands.Focus == dagger, 2f);
            Assert.AreEqual(dagger, hands.Focus);
            StringAssert.Contains("dagger", hands.Prompt);
            Assert.IsTrue(hands.Take());
            yield return Run(0.5f);
            var arm = boot.Player.GetComponent<SwordArmController>();
            Assert.AreEqual(Loadout.Dagger, arm.Loadout);
            Assert.AreEqual(Weapons.Of(ItemKind.Dagger).Length, arm.Sword.Length);
            Assert.AreEqual(1, CountItems(boot.Run.Items, ItemKind.Sword), "its sword does not lie on the floor");
            boot.Run.NextFloor();
            yield return Run(0.6f);
            Assert.AreEqual(Loadout.Dagger, boot.Player.GetComponent<SwordArmController>().Loadout, "the next floor took it away");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("ghouls and daggers");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Items_InTheFreeAimMode_NothingIsDropped_AndTheDeadKeepTheirSwords()
        {
            var run = MakeRun();
            run.Seed = 21;
            run.StartFloor(0);
            yield return Run(0.5f);
            var brain = run.Skeletons[1][0];
            Kill(brain.GetComponent<Health>());
            yield return Run(0.5f);
            Assert.AreEqual(0, run.Items.Items.Count);
            Assert.IsFalse(brain.GetComponent<SwordArmController>().EmptyHanded);
            for (int floor = 0; floor < 4; floor++)
            {
                run.StartFloor(floor);
                foreach (var room in run.Skeletons)
                    foreach (var b in room) Assert.AreEqual(EnemyKind.Skeleton, b.Kind, "a ghoul in the old mode");
                yield return null;
            }
            Object.Destroy(run.gameObject);
            AssertNoErrors("free aim");
        }

        [UnityTest]
        public IEnumerator Items_HurtNobody_PushNobody_StopNoBlade_AndNobodyTripsOverThem()
        {
            var boot = MakeBootstrap(7);
            yield return Run(1f);
            var body = boot.Player.GetComponent<ActiveRagdoll>();
            var health = boot.Player.GetComponent<Health>();
            var arm = boot.Player.GetComponent<SwordArmController>();
            boot.Player.GetComponent<PlayerController>().ApplyLocally = false;
            int damaged = 0, rebounds = 0;
            health.Damaged += (_, __) => damaged++;
            arm.Sword.Rebounded += (_, __, ___) => rebounds++;

            // Each kind flies through the body at the speed it may be dropped with at most. The
            // control: the same with the one thing that keeps it off bodies taken away.
            float[] pushed = new float[2];
            for (int pass = 0; pass < 2; pass++)
            {
                foreach (var kind in EveryItem)
                {
                    yield return Run(1.5f);
                    var chest = body.Part(BodyPartId.Chest).Body;
                    var before = chest.position;
                    var from = before + Vector3.left * 1.2f;
                    var item = boot.Run.Items.Drop(kind, new ItemPose { Position = from, Rotation = Quaternion.LookRotation(Vector3.right), Velocity = new Vector3(6f, 1f, 0f) });
                    item.Body.mass = 20f; // or even a solid one would hardly be noticed
                    if (pass == 1) foreach (var c in item.GetComponentsInChildren<Collider>()) c.excludeLayers = 0;
                    float furthest = 0f;
                    yield return Run(0.5f, () => furthest = Mathf.Max(furthest, Vector3.Distance(chest.position, before)));
                    pushed[pass] = Mathf.Max(pushed[pass], furthest);
                }
            }
            Debug.Log($"[TEST] thrown through a standing body: chest moved {N(pushed[0], "F3")} m at most; with the items made solid to bodies {N(pushed[1], "F3")} m");
            Assert.That(pushed[0], Is.LessThan(0.03f), "an item pushed a body");
            Assert.That(pushed[1], Is.GreaterThan(pushed[0] + 0.02f), "the control moved nothing either: this test shows nothing");
            Assert.AreEqual(0, damaged, "an item hurt somebody");

            // Walking over a heap of them takes as long as over the bare floor.
            boot.Run.StartFloor(0);
            float[] seconds = new float[2];
            for (int pass = 0; pass < 2; pass++)
            {
                boot.Run.StartFloor(0);
                yield return Run(1f);
                var player = boot.Player;
                player.GetComponent<PlayerController>().ApplyLocally = false;
                var ragdoll = player.GetComponent<ActiveRagdoll>();
                var driver = player.GetComponent<CharacterIntentDriver>();
                var start = ragdoll.Pelvis.position;
                var face = boot.Run.Layout.PlayersFace.normalized;
                var ahead = V3(face);
                if (pass == 1)
                {
                    for (int i = 0; i < 9; i++)
                        boot.Run.Items.Drop(EveryItem[i % EveryItem.Length], new ItemPose { Position = start + ahead * (0.6f + 0.2f * i) + Vector3.down * 0.5f, Rotation = Quaternion.Euler(0f, 40f * i, 90f) });
                    yield return RunUntil(() => AllAtRest(boot.Run.Items), 8f);
                }
                double began = Time.timeAsDouble;
                bool fell = false;
                yield return RunUntil(() => Vector3.Dot(ragdoll.Pelvis.position - start, ahead) > 2.5f, 5f, () =>
                {
                    driver.Apply(new CharacterIntent { Move = face, HasAim = true, AimPoint = start + ahead * 10f }, Time.deltaTime);
                    fell |= ragdoll.IsLimp;
                });
                seconds[pass] = (float)(Time.timeAsDouble - began);
                Assert.IsFalse(fell, "somebody fell over an item");
            }
            Debug.Log($"[TEST] 2.5 m walked: bare floor {N(seconds[0])} s, over nine items {N(seconds[1])} s");
            Assert.That(seconds[1], Is.EqualTo(seconds[0]).Within(0.1f), "items hold a walker up");

            // A live swing through an item that hangs in its way meets nothing.
            arm = boot.Player.GetComponent<SwordArmController>();
            arm.Sword.Rebounded += (_, __, ___) => rebounds++;
            yield return Run(1f);
            var facing = boot.Player.GetComponent<ActiveRagdoll>().Pelvis;
            for (int i = 0; i < 60; i++)
            {
                arm.Submit(new SwordArmInput { Attack = true });
                if (i % 6 == 0)
                    boot.Run.Items.Drop(ItemKind.Shield, new ItemPose { Position = facing.position + facing.rotation * new Vector3(0f, 0.4f, 0.8f), Rotation = facing.rotation });
                yield return null;
            }
            Assert.That(arm.Swing.Count, Is.GreaterThan(0), "it did not swing: this shows nothing");
            Assert.AreEqual(0, rebounds, "an item stopped a blade");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("harmless items");
        }

        [UnityTest]
        public IEnumerator Items_ThereAreNeverTooMany_AndOneLostInAWallOrUnderTheFloor_LiesWhereItCanBeReached()
        {
            var boot = MakeBootstrap(7);
            yield return Run(0.5f);
            var field = boot.Run.Items;
            var layout = boot.Run.Layout;
            // In the middle of a wall, on top of one, far outside, and under the floor.
            var wall = layout.Solids[0].Area.Center;
            var places = new[] { V3(wall, 1f), V3(wall, DungeonLayout.WallHeight + 0.3f), new Vector3(layout.Bounds().MinX - 20f, 1f, layout.Bounds().MinZ - 20f), V3(layout.Rooms[0].Interior.Center, -3f) };
            foreach (var place in places) field.Drop(ItemKind.Mace, new ItemPose { Position = place, Rotation = Quaternion.identity });
            yield return RunUntil(() => AllAtRest(field), 10f);
            string where = "";
            int rescued = 0;
            foreach (var item in field.Items)
            {
                var at = item.Center;
                where += $" ({N(at.x)}, {N(at.y)}, {N(at.z)}) rescues {item.Rescues};";
                rescued += item.Rescues;
                Assert.IsTrue(item.AtRest && field.MayLie(at) && at.y > -0.05f && at.y < 1f, $"item {item.Id} lies out of reach at {at}");
                Assert.IsTrue(boot.Run.Nav.TrySnap(new Vector2(at.x, at.z), out var near) && Flat(V3(near), at) < ItemField.Reach, "nobody can walk up to it");
            }
            Debug.Log("[TEST] lost items:" + where);
            Assert.That(rescued, Is.GreaterThanOrEqualTo(3), "none had to be fetched: this shows nothing");

            var oldest = field.Items[0];
            var centre = V3(layout.Rooms[0].Interior.Center, 0.5f);
            for (int i = 0; i < ItemField.MaxItems + 5; i++) field.Drop(ItemKind.Sword, new ItemPose { Position = centre, Rotation = Quaternion.Euler(0f, 20f * i, 0f) });
            yield return null;
            Assert.AreEqual(ItemField.MaxItems, field.Items.Count);
            Assert.IsTrue(oldest == null, "the oldest was not the one to go");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("bounded items");
        }

        [UnityTest]
        public IEnumerator Items_LyingOnACrate_FallWhenTheCrateIsPushedAway()
        {
            var boot = MakeBootstrap(7);
            yield return Run(0.5f);
            Rigidbody crate = null;
            foreach (var c in boot.Run.World.Crates)
                if (crate == null || c.transform.localScale.x > crate.transform.localScale.x) crate = c;
            Assert.IsNotNull(crate, "no crate on this floor");
            float top = crate.position.y * 2f;
            var item = boot.Run.Items.Drop(ItemKind.Shield, new ItemPose { Position = crate.position + Vector3.up * (top * 0.5f + 0.1f), Rotation = Quaternion.LookRotation(Vector3.up) });
            yield return RunUntil(() => item.AtRest, 8f);
            float high = item.Center.y;
            Assert.That(high, Is.GreaterThan(top - 0.05f), "it does not lie on the crate");
            crate.position += V3(boot.Run.Layout.Rooms[0].Interior.Center - new Vector2(crate.position.x, crate.position.z)).normalized * 1.5f;
            yield return RunUntil(() => item.Center.y < high - 0.2f && item.AtRest, 8f);
            Debug.Log($"[TEST] on a crate {N(high)} m high; the crate gone: {N(item.Center.y)} m");
            Assert.That(item.Center.y, Is.LessThan(0.2f), "it hangs in the air where the crate was");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("crate pushed away");
        }

        // ------------------------------------------------------------------ picking up

        [UnityTest]
        public IEnumerator Items_PickedUp_AWeaponChangesPlaces_AShieldIsAdded_AndCanBePutDown()
        {
            var boot = MakeBootstrap(7);
            yield return Run(1f);
            var field = boot.Run.Items;
            var arm = boot.Player.GetComponent<SwordArmController>();
            var hands = boot.Player.GetComponent<ItemHands>();
            Assert.AreEqual(Loadout.Sword, arm.Loadout);
            Assert.IsNull(hands.Focus);
            Assert.AreEqual("", hands.Prompt);
            Assert.IsFalse(hands.Take(), "it took nothing");

            DroppedItem mace = null, shield = null, behind = null, sword = null;
            yield return LayBefore(boot, ItemKind.Mace, 0.9f, 0.2f, i => mace = i);
            yield return LayBefore(boot, ItemKind.Shield, 1.2f, -0.4f, i => shield = i);
            yield return LayBefore(boot, ItemKind.Mace, -1.1f, 0f, i => behind = i);
            yield return LayBefore(boot, ItemKind.Sword, 0.7f, 0f, i => sword = i);
            yield return null;
            // The nearest, the sword, would change nothing: the mace is marked. The one behind is not looked at.
            Assert.AreSame(mace, hands.Focus, "the wrong item is marked");
            Assert.IsTrue(mace.Marked && !shield.Marked && !behind.Marked && !sword.Marked);
            Assert.AreEqual("[G] mace", hands.Prompt);

            ushort id = mace.Id;
            int count = field.Items.Count;
            Assert.IsTrue(hands.Take());
            yield return Run(0.3f);
            Assert.AreEqual(Loadout.Mace, arm.Loadout, "it did not take the mace");
            Assert.IsNotNull(arm.Sword.Head, "what it holds is not a mace");
            Assert.IsNull(field.Find(id), "the mace is still on the floor too");
            Assert.AreEqual(count, field.Items.Count, "an item too many or too few");
            Assert.AreEqual(2, CountItems(field, ItemKind.Sword), "its sword does not lie on the floor");
            yield return Run(1.5f);

            // Now the shield (a mace in hand: the swords are marked as well, so this one by name).
            field.AskToTake(arm, shield.Id);
            yield return Run(0.3f);
            Assert.AreEqual(Loadout.MaceShield, arm.Loadout);
            Assert.IsNotNull(arm.Shield);
            Assert.AreEqual(0, CountItems(field, ItemKind.Shield));
            yield return Run(1.5f);
            Assert.IsTrue(hands.PutDownShield());
            yield return Run(0.3f);
            Assert.AreEqual(Loadout.Mace, arm.Loadout, "the shield was not put down");
            Assert.IsNull(arm.Shield);
            Assert.AreEqual(1, CountItems(field, ItemKind.Shield), "the shield put down does not lie on the floor");
            Assert.IsFalse(hands.PutDownShield(), "it put down a shield it has not");
            yield return Run(2f);
            var body = boot.Player.GetComponent<ActiveRagdoll>();
            Assert.That(body.Pelvis.position.y, Is.InRange(0.85f, 1.1f), "it does not stand as before");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("picking up");
        }

        [UnityTest]
        public IEnumerator Items_NotInMidSwing_NotLimp_NotDead_NotFromAfar_NotThroughAWall()
        {
            var boot = MakeBootstrap(7);
            yield return Run(1f);
            var field = boot.Run.Items;
            var player = boot.Player;
            player.GetComponent<PlayerController>().ApplyLocally = false;
            var arm = player.GetComponent<SwordArmController>();
            var body = player.GetComponent<ActiveRagdoll>();
            var health = player.GetComponent<Health>();
            var hands = player.GetComponent<ItemHands>();
            DroppedItem mace = null;
            yield return LayBefore(boot, ItemKind.Mace, 0.9f, 0f, i => mace = i);
            ItemRefusal? answer = null;
            void Answer(ItemRefusal why) => answer = why;

            // In mid swing: not given while it lasts, however long it waits...
            yield return RunUntil(() => arm.IsSwinging, 2f, () => arm.Submit(new SwordArmInput { Attack = true }));
            Assert.IsTrue(arm.IsSwinging);
            int swing = arm.Swing.Count;
            field.AskToTake(arm, mace.Id, 0f, Answer);
            // (Taking something in hand would end the swing: so whether it goes on is what tells.)
            yield return Run(0.15f, () => arm.Submit(new SwordArmInput { Attack = true }));
            Assert.IsTrue(arm.IsSwinging && arm.Swing.Count == swing && arm.Loadout == Loadout.Sword, "it changed weapons in the middle of a swing");
            bool changedInSwing = false;
            yield return RunUntil(() => answer.HasValue, 3f, () =>
            {
                arm.Submit(new SwordArmInput { Attack = arm.IsSwinging });
                changedInSwing |= arm.IsSwinging && arm.Loadout != Loadout.Sword;
            });
            Assert.IsFalse(changedInSwing, "it changed weapons in the middle of a swing");
            Assert.IsTrue(answer == ItemRefusal.None || answer == ItemRefusal.Busy, "answered: " + answer);
            Debug.Log($"[TEST] asked in mid swing: answered {answer}, holds {arm.Loadout.Name()}");
            yield return Run(1.5f);
            if (arm.Loadout == Loadout.Sword)
            {
                // ...and after it, at once.
                answer = null;
                field.AskToTake(arm, mace.Id, 0f, Answer);
                yield return Run(0.2f);
                Assert.AreEqual(ItemRefusal.None, answer);
            }
            Assert.AreEqual(Loadout.Mace, arm.Loadout);
            yield return Run(1.5f);

            // Limp.
            DroppedItem sword = null;
            yield return LayBefore(boot, ItemKind.Sword, 0.8f, 0f, i => sword = i);
            body.SetLimp(true);
            yield return null;
            Assert.IsFalse(hands.Take(), "a limp body was offered something");
            answer = null;
            field.AskToTake(arm, sword.Id, 0f, Answer);
            yield return Run(0.1f);
            Assert.AreEqual(ItemRefusal.Down, answer, "limp");
            body.SetLimp(false);
            yield return Run(4f);

            // From afar, and what is not there.
            answer = null;
            DroppedItem far = null;
            yield return LayBefore(boot, ItemKind.Sword, ItemField.Reach + 0.5f, 0f, i => far = i);
            field.AskToTake(arm, far.Id, 0f, Answer);
            yield return Run(0.1f);
            Assert.AreEqual(ItemRefusal.TooFar, answer);
            answer = null;
            field.AskToTake(arm, 60000, 0f, Answer);
            yield return Run(0.1f);
            Assert.AreEqual(ItemRefusal.Gone, answer);

            // A wall between: one made for this, 0.5 m in front of the body.
            var forward = body.Pelvis.rotation * Vector3.forward;
            forward.y = 0f;
            forward.Normalize();
            var self = body.Pelvis.position;
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.SetPositionAndRotation(self + forward * 0.75f, Quaternion.LookRotation(forward));
            wall.transform.localScale = new Vector3(4f, 3f, 0.1f);
            Physics.SyncTransforms();
            var beyond = field.Drop(ItemKind.Sword, new ItemPose { Position = self + forward * 1.1f + Vector3.down * 0.8f - Vector3.Cross(Vector3.up, forward) * 0.35f, Rotation = Quaternion.LookRotation(Vector3.Cross(Vector3.up, forward)) });
            yield return RunUntil(() => beyond.AtRest, 8f);
            answer = null;
            field.AskToTake(arm, beyond.Id, 0.3f, Answer);
            yield return Run(0.1f);
            Assert.AreEqual(ItemRefusal.Blocked, answer, "through a wall");
            Object.Destroy(wall);
            yield return Run(0.2f);

            // Dead.
            Kill(health);
            yield return null;
            answer = null;
            field.AskToTake(arm, sword != null ? sword.Id : beyond.Id, 5f, Answer);
            yield return Run(0.1f);
            Assert.AreEqual(ItemRefusal.Down, answer, "dead");
            Assert.AreEqual(Loadout.Mace, arm.Loadout);
            Object.Destroy(boot.gameObject);
            AssertNoErrors("refusals");
        }

        [UnityTest]
        public IEnumerator Items_WhatThePlayerHolds_IsKeptThroughDeath_AFallOutOfTheDungeon_AndTheNextFloor()
        {
            var boot = MakeBootstrap(7);
            yield return Run(1f);
            DroppedItem mace = null, shield = null;
            yield return LayBefore(boot, ItemKind.Mace, 0.9f, 0f, i => mace = i);
            yield return LayBefore(boot, ItemKind.Shield, 0.9f, 0.3f, i => shield = i);
            var arm = boot.Player.GetComponent<SwordArmController>();
            boot.Run.Items.AskToTake(arm, mace.Id);
            yield return Run(1.5f);
            boot.Run.Items.AskToTake(arm, shield.Id);
            yield return Run(1.5f);
            Assert.AreEqual(Loadout.MaceShield, arm.Loadout);

            // Down and up again (as a friend raises one in co-op; alone nobody gets up): it never let go.
            var health = boot.Player.GetComponent<Health>();
            boot.Rules.LoseDelay = 60f; // not the end of the run yet
            int lying = boot.Run.Items.Items.Count;
            Kill(health);
            yield return Run(0.5f);
            Assert.AreEqual(lying, boot.Run.Items.Items.Count, "a dead player dropped something");
            health.Revive(RunDefaults.RaiseHealthFraction);
            yield return Run(3f);
            Assert.AreEqual(Loadout.MaceShield, arm.Loadout, "after being down");

            // Out of the dungeon and back.
            var old = boot.Player;
            Throw(old, new Vector3(0f, 0f, boot.Run.Layout.Bounds().MinZ - 30f));
            yield return RunUntil(() => boot.Player != old, 10f);
            yield return Run(0.5f);
            Assert.AreEqual(Loadout.MaceShield, boot.Player.GetComponent<SwordArmController>().Loadout, "after a fall out of the dungeon");

            Assert.IsTrue(boot.Run.NextFloor());
            yield return Run(0.5f);
            Assert.AreEqual(Loadout.MaceShield, boot.Player.GetComponent<SwordArmController>().Loadout, "on the next floor");
            Assert.AreEqual(Loadout.Sword, Loadouts.Choice, "what one finds is not what one starts with");
            Assert.AreEqual(0, boot.Run.Items.Items.Count);
            Object.Destroy(boot.gameObject);
            AssertNoErrors("carrying over");
        }

        [UnityTest]
        public IEnumerator WeaponKeys_DoNothingInTheDungeon_UnlessTheSwitchIsOn()
        {
            bool before = CombatSettings.DungeonWeaponKeys;
            var choice = Loadouts.Choice;
            try
            {
                Assert.IsFalse(before, "the keys are on by default");
                var boot = MakeBootstrap(7);
                yield return Run(1f);
                boot.Player.GetComponent<PlayerController>().TakeLoadout(4);
                yield return Run(0.5f);
                Assert.AreEqual(Loadout.Sword, boot.Player.GetComponent<SwordArmController>().Loadout, "key 4 gave a mace and a shield in the dungeon");
                Object.Destroy(boot.gameObject);
                yield return null;

                CombatSettings.DungeonWeaponKeys = true;
                boot = MakeBootstrap(7);
                yield return Run(1f);
                boot.Player.GetComponent<PlayerController>().TakeLoadout(4);
                yield return Run(0.5f);
                Assert.AreEqual(Loadout.MaceShield, boot.Player.GetComponent<SwordArmController>().Loadout, "the switch is on and key 4 does nothing");
                Object.Destroy(boot.gameObject);
            }
            finally
            {
                CombatSettings.DungeonWeaponKeys = before;
                Loadouts.Choice = choice;
            }
            AssertNoErrors("weapon keys");
        }
    }
}
