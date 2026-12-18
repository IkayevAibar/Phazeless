using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Weapons and shields on the dungeon's floor in co-op: the host's word is the only one (NetItems).</summary>
    public partial class DungeonCoopPlayModeTests
    {
        static ItemField Field(Peer peer) => peer.Run.Items;

        /// <summary>How many of this kind there are on this peer, lying and in the hands of players.</summary>
        static int Everywhere(Peer peer, ItemKind kind)
        {
            int n = 0;
            foreach (var item in Field(peer).Items) if (item.Kind == kind) n++;
            foreach (var c in Kind(peer, NetCharacterKind.Player))
                if (kind == ItemKind.Shield ? c.SwordArm.Loadout.HasShield() : c.SwordArm.Loadout.Weapon() == kind) n++;
            return n;
        }

        static bool AtRest(Peer peer)
        {
            foreach (var item in Field(peer).Items) if (!item.AtRest) return false;
            return true;
        }

        static void AssertSameItems(Peer host, Peer client, string what)
        {
            Assert.AreEqual(Field(host).Items.Count, Field(client).Items.Count, $"{what}: how many items {client} sees");
            float worst = 0f;
            foreach (var item in Field(host).Items)
            {
                var shown = Field(client).Find(item.Id);
                Assert.IsNotNull(shown, $"{what}: {client} does not see item {item.Id}");
                Assert.AreEqual(item.Kind, shown.Kind, what);
                Assert.IsTrue(shown.Shown, $"{what}: item {item.Id} is hidden on {client}");
                worst = Mathf.Max(worst, Vector3.Distance(item.Center, shown.Center));
            }
            Debug.Log($"[TEST] {what}: {client} shows {Field(client).Items.Count} items, at most {N(worst, "F4")} m from where the host has them");
            Assert.That(worst, Is.LessThan(0.02f), $"{what}: {client} shows an item elsewhere");
        }

        static void AssertSameHands(Peer host, Peer client, string what)
        {
            foreach (var c in host.Session.Characters)
            {
                if (c.SwordArm == null) continue;
                var shown = client.Session.FindCharacter(c.NetworkObjectId);
                Assert.IsNotNull(shown, what);
                Assert.AreEqual(c.SwordArm.Loadout, shown.SwordArm.Loadout, $"{what}: what {c.name} holds on {client}");
                Assert.AreEqual(c.SwordArm.EmptyHanded, shown.SwordArm.EmptyHanded, $"{what}: {c.name}'s empty hands on {client}");
            }
        }

        static void KillOnHost(NetCharacter character)
        {
            var hit = new HitInfo { Part = BodyPartId.Chest, Point = character.Ragdoll.Pelvis.position, Damage = 1e5f };
            character.Health.ApplyHit(in hit);
            Assert.IsTrue(character.Health.IsDead);
        }

        static NetCharacter OnHost(Peer host, Peer client) => host.Session.PlayerOf(client.Session.Manager.LocalClientId);

        /// <summary>The host lays an item on the floor here.</summary>
        static IEnumerator Lay(Peer host, ItemKind kind, Vector3 at, System.Action<ushort> made)
        {
            at.y = 0.3f;
            var rotation = Quaternion.identity;
            var item = Field(host).Drop(kind, new ItemPose { Position = at - (kind == ItemKind.Shield ? Vector3.zero : Vector3.forward * 0.35f), Rotation = rotation });
            yield return RunUntil(() => item.AtRest, 8f);
            made(item.Id);
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Items_FallAndLieTheSameForEverybody_ALateJoinerToo_AndAtRestTheySendNothing()
        {
            // How what the dead drop falls, lies and is taken, under the old rule (-phazelessDropAll):
            // since rare loot most of the dead drop nothing, and which do is LootRules' (DungeonPlayModeTests.Loot).
            LootRules.DropAllForTests = true;
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            var late = MakePeer("Late", ownPhysics: true, seed: 4);
            host.Run.EnemyLoadout = (_, __) => Loadout.MaceShield;
            Drive(host, null);
            Drive(client, null);
            Drive(late, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(0.5f);

            var skeleton = Kind(host, NetCharacterKind.Skeleton)[0];
            int damaged = 0;
            foreach (var p in Kind(host, NetCharacterKind.Player)) p.Health.Damaged += (_, __) => damaged++;
            KillOnHost(skeleton);
            int seenMoving = 0;
            yield return RunUntil(() => AtRest(host), 8f, () => { foreach (var i in Field(client).Items) if (i.Shown && !i.AtRest) seenMoving++; });
            yield return RunFor(0.5f);
            Assert.AreEqual(2, Field(host).Items.Count);
            AssertSameItems(host, client, "after a death");
            AssertSameHands(host, client, "after a death");
            Assert.IsTrue(client.Session.FindCharacter(skeleton.NetworkObjectId).SwordArm.EmptyHanded);
            Assert.That(seenMoving, Is.GreaterThan(5), "the client did not see them fall");
            foreach (var item in Field(client).Items) Assert.IsTrue(item.Body.isKinematic, "a client simulates an item");

            int lists = host.Net.Items.ListsSent, motions = host.Net.Items.MotionsSent;
            yield return RunFor(2f);
            Debug.Log($"[TEST] items: {lists} lists (the last {host.Net.Items.LastListBytes} bytes) and {motions} motion messages while two items fell; in 2 s of lying still {host.Net.Items.ListsSent - lists} and {host.Net.Items.MotionsSent - motions}");
            Assert.AreEqual(lists, host.Net.Items.ListsSent, "items at rest send lists");
            Assert.AreEqual(motions, host.Net.Items.MotionsSent, "items at rest send poses");

            // The client takes the shield, then a third player comes.
            ushort shield = 0;
            yield return Lay(host, ItemKind.Shield, OnHost(host, client).Ragdoll.Pelvis.position + Vector3.right * 0.4f, id => shield = id);
            yield return RunFor(0.3f);
            client.Net.Items.Ask(false, shield);
            yield return RunFor(1f);
            Assert.AreEqual(Loadout.SwordShield, OnHost(host, client).SwordArm.Loadout, $"the client got no shield ({host.Net.Items.LastRefusal})");
            yield return Join(host, late);
            yield return RunFor(0.5f);
            AssertSameItems(host, late, "late joiner");
            AssertSameHands(host, late, "late joiner");
            Assert.AreEqual(0, damaged, "an item hurt a player");
            Assert.AreEqual(0, client.Net.Items.Malformed + late.Net.Items.Malformed + host.Net.Items.Malformed);
            AssertNoErrors("items for everybody");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Ghouls_AreTheSameForEverybody_ALateJoinerToo_AndAClientTakesADagger()
        {
            // How what the dead drop falls, lies and is taken, under the old rule (-phazelessDropAll):
            // since rare loot most of the dead drop nothing, and which do is LootRules' (DungeonPlayModeTests.Loot).
            LootRules.DropAllForTests = true;
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            var late = MakePeer("Late", ownPhysics: true, seed: 4);
            host.Run.EnemyAt = (_, __, index) => index == 0 ? EnemyKind.Ghoul : EnemyKind.Skeleton;
            Drive(host, null);
            Drive(client, null);
            Drive(late, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(1f);

            void AssertSameEnemies(Peer peer)
            {
                int ghouls = 0;
                foreach (var real in Kind(host, NetCharacterKind.Skeleton))
                {
                    var shown = peer.Session.FindCharacter(real.NetworkObjectId);
                    Assert.AreEqual(real.Brain.Kind, shown.Info.Enemy, peer.Name);
                    int worn = shown.Body.GetComponentsInChildren<Transform>().Count(t => t.name == "Ornament");
                    Assert.AreEqual(Enemies.Of(real.Brain.Kind).Ornaments.Length, worn, "its look on " + peer.Name);
                    Assert.AreEqual(real.SwordArm.Loadout, shown.SwordArm.Loadout);
                    Assert.AreEqual(real.Health.MaxHealth, shown.Health.MaxHealth, peer.Name);
                    if (real.Brain.Kind != EnemyKind.Ghoul) continue;
                    ghouls++;
                    Assert.AreEqual(Loadout.Dagger, shown.SwordArm.Loadout);
                    var chest = (int)BodyPartId.Chest;
                    Assert.That(Vector3.Angle(shown.Ragdoll.Parts[chest].Body.rotation * Vector3.up, Vector3.up), Is.GreaterThan(20f), "it does not stoop on " + peer.Name);
                }
                Assert.That(ghouls, Is.GreaterThan(0));
            }
            AssertSameEnemies(client);

            var ghoul = Kind(host, NetCharacterKind.Skeleton).First(c => c.Brain.Kind == EnemyKind.Ghoul);
            KillOnHost(ghoul);
            yield return RunUntil(() => AtRest(host), 8f);
            yield return RunFor(0.5f);
            Assert.AreEqual(1, Field(host).Items.Count(i => i.Kind == ItemKind.Dagger));
            AssertSameItems(host, client, "a dagger on the floor");

            ushort dagger = 0;
            yield return Lay(host, ItemKind.Dagger, OnHost(host, client).Ragdoll.Pelvis.position + Vector3.right * 0.4f, id => dagger = id);
            yield return RunFor(0.3f);
            client.Net.Items.Ask(false, dagger);
            yield return RunFor(1f);
            Assert.AreEqual(Loadout.Dagger, OnHost(host, client).SwordArm.Loadout, $"the client got no dagger ({host.Net.Items.LastRefusal})");
            yield return Join(host, late);
            yield return RunFor(0.5f);
            AssertSameEnemies(late);
            AssertSameItems(host, late, "late joiner");
            AssertSameHands(host, late, "late joiner");
            AssertNoErrors("ghouls in co-op");
        }

        [UnityTest, Timeout(600000)]
        public IEnumerator DungeonCoop_TwoHanders_OnEveryScreen_ARaceALateJoinerAndALeaver_NothingLostOrDoubled()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var a = MakePeer("A", ownPhysics: true, seed: 3);
            var b = MakePeer("B", ownPhysics: true, seed: 4);
            var late = MakePeer("Late", ownPhysics: true, seed: 5);
            foreach (var p in new[] { host, a, b, late }) Drive(p, null);
            yield return StartHost(host);
            yield return Join(host, a);
            yield return Join(host, b);
            yield return RunFor(0.5f);
            NetCharacter Of(Peer p) => OnHost(host, p);
            Dictionary<ItemKind, int> Count() => Weapons.All.Where(w => !w.Nothing).Select(w => w.Kind).Append(ItemKind.Shield).ToDictionary(k => k, k => Everywhere(host, k));

            // Both hold a shield and go for the same halberd: whoever gets it lays the shield down.
            Of(a).SwordArm.Equip(Loadout.SwordShield);
            Of(b).SwordArm.Equip(Loadout.MaceShield);
            ushort id = 0;
            yield return Lay(host, ItemKind.Halberd, 0.5f * (Of(a).Ragdoll.Pelvis.position + Of(b).Ragdoll.Pelvis.position), made => id = made);
            yield return RunFor(1f);
            var before = Count();
            a.Net.Items.Ask(false, id);
            b.Net.Items.Ask(false, id);
            yield return RunFor(1.5f);
            bool first = Of(a).SwordArm.Loadout == Loadout.Halberd, second = Of(b).SwordArm.Loadout == Loadout.Halberd;
            Assert.IsTrue(first ^ second, $"{(first ? "both" : "neither")} got it ({host.Net.Items.LastRefusal})");
            CollectionAssert.AreEquivalent(before, Count(), "the race");
            Assert.AreEqual(1, Field(host).Items.Count(i => i.Kind == ItemKind.Shield), "the shield that has no arm any more");
            var has = first ? a : b;
            AssertSameHands(host, has, "the one who got it");
            AssertSameItems(host, has, "the one who got it");
            // On a client's screen the left hand is on it too.
            var shown = has.Session.LocalPlayer;
            yield return RunFor(1f);
            var left = shown.Ragdoll.Part(BodyPartId.LowerArmL).Body;
            var place = shown.SwordArm.Sword.Body.position + shown.SwordArm.Sword.Body.rotation * (Vector3.forward * Weapons.Of(ItemKind.Halberd).TwoHanded.SecondGrip);
            Assert.That(Vector3.Distance(left.position + left.rotation * SwordBuilder.GripOnForearm, place), Is.LessThan(0.12f), "the client sees the left hand beside the halberd");

            // It takes a shield again: the halberd goes, the right hand is empty.
            yield return RunUntil(() => AtRest(host), 8f);
            yield return RunFor(0.3f);
            ushort shield = 0;
            yield return Lay(host, ItemKind.Shield, Of(has).Ragdoll.Pelvis.position + Vector3.right * 0.4f, made => shield = made);
            yield return RunFor(0.3f);
            before = Count();
            has.Net.Items.Ask(false, shield);
            yield return RunFor(1.2f);
            Assert.AreEqual(Loadout.FistsShield, Of(has).SwordArm.Loadout, $"({host.Net.Items.LastRefusal})");
            CollectionAssert.AreEquivalent(before, Count(), "a shield for a halberd");

            yield return Join(host, late);
            yield return RunFor(0.5f);
            AssertSameHands(host, late, "late joiner");
            AssertSameItems(host, late, "late joiner");

            // Whoever leaves with bare hands and a shield leaves a shield.
            before = Count();
            has.Net.Disconnect();
            yield return RunFor(1.5f);
            CollectionAssert.AreEquivalent(before, Count(), "the leaver's things");
            AssertNoErrors("both hands in co-op");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Items_TwoPlayersAskForOneAtOnce_ExactlyOneGetsIt_NothingIsDoubledOrLost()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var a = MakePeer("A", ownPhysics: true, seed: 3);
            var b = MakePeer("B", ownPhysics: true, seed: 4);
            Drive(host, null);
            Drive(a, null);
            Drive(b, null);
            yield return StartHost(host);
            yield return Join(host, a);
            yield return Join(host, b);
            yield return RunFor(0.5f);
            var all = new[] { host, a, b };

            int byHost = 0, byClients = 0;
            for (int round = 0; round < 6; round++)
            {
                // Round by round: both clients, or the host's own player and a client.
                var first = round % 3 == 0 ? a : round % 3 == 1 ? host : b;
                var second = round % 3 == 0 ? b : round % 3 == 1 ? b : a;
                var kind = round % 2 == 0 ? ItemKind.Shield : ItemKind.Mace;
                NetCharacter Of(Peer p) => p == host ? host.Session.LocalPlayer : OnHost(host, p);
                // Nobody has it yet: a fresh one is worth taking for both.
                foreach (var p in all) Of(p).SwordArm.Equip(Loadout.Sword);
                var middle = 0.5f * (Of(first).Ragdoll.Pelvis.position + Of(second).Ragdoll.Pelvis.position);
                ushort id = 0;
                yield return Lay(host, kind, middle, made => id = made);
                yield return RunFor(1f);
                int before = Everywhere(host, kind), swords = Everywhere(host, ItemKind.Sword);
                int refused = host.Net.Items.RequestsRefused;

                void AskFor(Peer p)
                {
                    if (p == host) Field(host).AskToTake(host.Session.LocalPlayer.SwordArm, id);
                    else p.Net.Items.Ask(false, id);
                }
                AskFor(first);
                AskFor(second);
                yield return RunFor(1.2f);

                bool firstHas = Of(first).SwordArm.Loadout == Loadout.Sword.With(kind), secondHas = Of(second).SwordArm.Loadout == Loadout.Sword.With(kind);
                Debug.Log($"[TEST] race {round}: {first} and {second} for a {kind.Name()}: {(firstHas ? first.Name : "")}{(secondHas ? second.Name : "")} got it; there are {Everywhere(host, kind)} (were {before}), swords {Everywhere(host, ItemKind.Sword)} (were {swords})");
                Assert.IsTrue(firstHas ^ secondHas, $"round {round}: {(firstHas ? "both" : "neither")} got it ({host.Net.Items.LastRefusal})");
                if ((firstHas ? first : second) == host) byHost++; else byClients++;
                Assert.IsNull(Field(host).Find(id));
                Assert.AreEqual(before, Everywhere(host, kind), "doubled or lost");
                Assert.AreEqual(swords, Everywhere(host, ItemKind.Sword), "a sword doubled or lost");
                if (round % 3 != 1) Assert.AreEqual(refused + 1, host.Net.Items.RequestsRefused, "the other one was not told no");
                foreach (var p in new[] { a, b })
                {
                    AssertSameItems(host, p, $"race {round}");
                    AssertSameHands(host, p, $"race {round}");
                }
            }
            Assert.That(byClients, Is.GreaterThan(0));
            AssertNoErrors("the race");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Items_WhatAClientPickedUp_ItKeeps_OnTheNextFloorToo_AndItsKeysChangeNothing()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(0.5f);
            Assert.AreEqual(Loadout.Sword, OnHost(host, client).SwordArm.Loadout, "one starts with the sword");
            ushort mace = 0;
            yield return Lay(host, ItemKind.Mace, OnHost(host, client).Ragdoll.Pelvis.position + client.Session.LocalPlayer.Ragdoll.Pelvis.rotation * Vector3.forward * 0.8f, id => mace = id);
            yield return RunFor(0.5f);
            var hands = client.Session.LocalPlayer.Body.GetComponent<ItemHands>();
            Assert.IsNotNull(hands.Focus, "the client's player is not offered the mace");
            Assert.AreEqual(mace, hands.Focus.Id);
            Assert.IsTrue(hands.Take());
            // Its intent packets go on saying "sword" (what it started with) all the while.
            yield return RunFor(2.5f);
            Assert.AreEqual(Loadout.Mace, OnHost(host, client).SwordArm.Loadout, "the host took the mace out of its hands again");
            Assert.AreEqual(Loadout.Mace, client.Session.LocalPlayer.SwordArm.Loadout);
            AssertSameItems(host, client, "a client's pick");

            // A game that asks for other weapons all the same (keys 1 to 4, or a tampered one) gets none.
            client.Session.LocalPlayer.WantedLoadout = Loadout.MaceShield;
            yield return RunFor(1.5f);
            Assert.AreEqual(Loadout.Mace, OnHost(host, client).SwordArm.Loadout, "the host gave a client a shield from nowhere");

            Assert.IsTrue(host.Run.NextFloor());
            yield return WaitUntil(() => client.Run.Floor == 1 && client.Session.LocalPlayer != null && AllHavePose(client), 20f, "the next floor");
            yield return RunFor(1.5f);
            Assert.AreEqual(Loadout.Mace, OnHost(host, client).SwordArm.Loadout, "on the next floor");
            Assert.AreEqual(Loadout.Mace, client.Session.LocalPlayer.SwordArm.Loadout);
            Assert.AreEqual(0, Field(client).Items.Count, "an item of the old floor is still there");
            // A request about the old floor, and the host's own hands through the same change.
            AssertNoErrors("a client's pick stays");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Items_APlayerWhoLeaves_LeavesWhatItHeldOnTheFloor_AndTheHostKeepsItsOwnOffline()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var leaver = MakePeer("Leaver", ownPhysics: true, seed: 3);
            var stays = MakePeer("Stays", ownPhysics: true, seed: 4);
            Drive(host, null);
            Drive(leaver, null);
            Drive(stays, null);
            yield return StartHost(host);
            yield return Join(host, leaver);
            yield return Join(host, stays);
            yield return RunFor(0.5f);
            var at = OnHost(host, leaver).Ragdoll.Pelvis.position;
            ushort mace = 0, shield = 0;
            yield return Lay(host, ItemKind.Mace, at + Vector3.right * 0.5f, id => mace = id);
            yield return Lay(host, ItemKind.Shield, at + Vector3.left * 0.5f, id => shield = id);
            leaver.Net.Items.Ask(false, mace);
            yield return RunFor(1.5f);
            leaver.Net.Items.Ask(false, shield);
            yield return RunFor(1.5f);
            Assert.AreEqual(Loadout.MaceShield, OnHost(host, leaver).SwordArm.Loadout, $"({host.Net.Items.LastRefusal})");
            Assert.AreEqual(1, Field(host).Items.Count, "only its sword lies there");

            leaver.Net.Disconnect();
            yield return WaitUntil(() => host.Session.RemoteClients.Count == 1 && leaver.Net.State == NetSessionState.Offline, 20f, "the player to have left");
            yield return RunUntil(() => AtRest(host), 8f);
            yield return RunFor(0.5f);
            string lies = "";
            foreach (var item in Field(host).Items) lies += " " + item.Kind.Name();
            Debug.Log("[TEST] after a player left there lie:" + lies);
            Assert.AreEqual(3, Field(host).Items.Count, "it took something with it, or left too much:" + lies);
            Assert.AreEqual(1, Everywhere(host, ItemKind.Mace));
            Assert.AreEqual(1, Everywhere(host, ItemKind.Shield));
            foreach (var item in Field(host).Items) Assert.That(Flat(item.Center, at), Is.LessThan(3f), "not where it stood");
            AssertSameItems(host, stays, "after a player left");
            Assert.AreEqual(Loadout.Sword, leaver.Bootstrap.Player.GetComponent<SwordArmController>().Loadout, "at home it holds what it had before it joined");

            // The host's own player: what it picked up it keeps when the session ends.
            foreach (var item in Field(host).Items)
                if (item.Kind == ItemKind.Mace) mace = item.Id;
            Field(host).AskToTake(host.Session.LocalPlayer.SwordArm, mace, 5f);
            yield return RunFor(1f);
            Assert.AreEqual(Loadout.Mace, host.Session.LocalPlayer.SwordArm.Loadout);
            host.Net.Disconnect();
            yield return WaitUntil(() => host.Net.State == NetSessionState.Offline && host.Bootstrap.Player != null, 20f, "the host to be offline");
            yield return null;
            Assert.AreEqual(Loadout.Mace, host.Bootstrap.Player.GetComponent<SwordArmController>().Loadout, "the host lost its mace with the session");
            AssertNoErrors("a player leaves");
        }

        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        [UnityTest]
        public IEnumerator DungeonCoop_Items_TheHostRefusesWhatCannotBe()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(0.5f);
            var items = host.Net.Items;
            var mine = OnHost(host, client);
            var at = mine.Ragdoll.Pelvis.position;
            ushort near = 0, far = 0;
            yield return Lay(host, ItemKind.Mace, at + Vector3.right * 0.5f, id => near = id);
            var centre = host.Run.Layout.Rooms[1].Interior.Center;
            yield return Lay(host, ItemKind.Mace, new Vector3(centre.x, 0f, centre.y), id => far = id);
            yield return RunFor(0.3f);

            IEnumerator Refused(System.Action ask, ItemRefusal why, string what)
            {
                int refused = items.RequestsRefused;
                ask();
                yield return RunFor(1.2f);
                Assert.AreEqual(refused + 1, items.RequestsRefused, what + ": not refused");
                Assert.AreEqual(why, items.LastRefusal, what);
                Assert.AreEqual(Loadout.Sword, mine.SwordArm.Loadout, what);
                Assert.AreEqual(2, Field(host).Items.Count, what);
            }
            byte[] Request(uint epoch, byte kind, ushort id) => new[] { (byte)epoch, (byte)(epoch >> 8), (byte)(epoch >> 16), (byte)(epoch >> 24), kind, (byte)id, (byte)(id >> 8) };
            void Raw(byte[] bytes) => SendBytes(client.Session, NetProtocol.TakeMessage, 0, bytes);

            yield return Refused(() => client.Net.Items.Ask(false, far), ItemRefusal.TooFar, "from another room");
            yield return Refused(() => client.Net.Items.Ask(false, 60000), ItemRefusal.Gone, "an item that never was");
            yield return Refused(() => client.Net.Items.Ask(true, 0), ItemRefusal.Useless, "putting down a shield it has not");
            yield return Refused(() => Raw(Request(host.Net.Epoch + 1, 0, near)), ItemRefusal.Gone, "another floor's");
            mine.Ragdoll.SetLimp(true);
            yield return Refused(() => client.Net.Items.Ask(false, near), ItemRefusal.Down, "limp");
            mine.Ragdoll.SetLimp(false);
            yield return RunFor(4f);
            KillOnHost(mine);
            yield return Refused(() => client.Net.Items.Ask(false, near), ItemRefusal.Down, "down");
            mine.Health.Revive(RunDefaults.RaiseHealthFraction); // as a raise would
            yield return RunUntil(() => !mine.Health.IsDead, 5f);
            yield return RunFor(4f);

            // Rubbish is counted and changes nothing; nor does a list made up by a client.
            int received = items.RequestsReceived;
            Raw(new byte[0]);
            Raw(new byte[] { 1, 2, 3 });
            Raw(new byte[40]);
            Raw(Request(host.Net.Epoch, 7, near));
            SendBytes(client.Session, NetProtocol.ItemsMessage, 0, new byte[9]);
            yield return RunFor(0.5f);
            Assert.AreEqual(4, items.Malformed);
            Assert.AreEqual(received, items.RequestsReceived);
            Assert.AreEqual(2, Field(host).Items.Count);

            // And what may be, is given: the test above refused for the reasons it names.
            client.Net.Items.Ask(false, near);
            yield return RunFor(1f);
            Assert.AreEqual(Loadout.Mace, mine.SwordArm.Loadout, $"({items.LastRefusal})");
            AssertNoErrors("refusals");
        }
    }
}
