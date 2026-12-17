using System.Collections;
using System.Linq;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Rare loot in co-op: the host decides; a client and a late joiner see the dead holding what they kept, and the remains as remains.</summary>
    public partial class DungeonCoopPlayModeTests
    {
        static void AssertSameLoot(Peer host, Peer client, string what)
        {
            var mine = host.Run.Items.Items.Where(i => i != null).ToList();
            var theirs = client.Run.Items.Items.Where(i => i != null).ToList();
            Assert.AreEqual(mine.Count, theirs.Count, $"{what}: items");
            foreach (var item in mine)
            {
                var shown = theirs.SingleOrDefault(i => i.Id == item.Id);
                Assert.IsNotNull(shown, $"{what}: item {item.Id} missing");
                Assert.AreEqual(item.Kind, shown.Kind, what);
                Assert.AreEqual(item.Remains, shown.Remains, $"{what}: item {item.Id} ({item.Kind}) remains or not");
            }
            foreach (var s in Kind(host, NetCharacterKind.Skeleton))
            {
                if (!s.Health.IsDead) continue;
                var c = client.Session.FindCharacter(s.NetworkObjectId);
                Assert.IsNotNull(c, $"{what}: a dead skeleton is not shown");
                Assert.AreEqual(s.SwordArm.EmptyHanded, c.SwordArm.EmptyHanded, $"{what}: the dead's hands");
                Assert.AreEqual(Armour.WornBy(s.SwordArm), Armour.WornBy(c.SwordArm), $"{what}: what the dead wear");
                if (!c.SwordArm.EmptyHanded)
                    Assert.IsTrue(c.SwordArm.Sword.GetComponentsInChildren<Renderer>().Any(r => r.enabled && r.name != "Hand"), $"{what}: the dead's weapon is not seen");
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Loot_InCoop_TheHostDecides_AClientAndALateJoinerSeeTheDeadAndTheRemainsAlike()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 4);
            host.Run.EnemyLoadout = (_, __) => Loadout.MaceShield; // a weapon dropped leaves the shield as remains
            Drive(host, null);
            yield return StartHost(host);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(client, null);
            yield return Join(host, client);
            int decided = 0, dropped = 0;
            host.Run.LootDecided += (b, item, why) => { decided++; if (item.HasValue) dropped++; };
            var skeletons = Kind(host, NetCharacterKind.Skeleton);
            foreach (var s in skeletons)
            {
                var hit = new HitInfo { Part = BodyPartId.Chest, Point = s.Health.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = host.Session.LocalPlayer.Body };
                s.Health.ApplyHit(in hit);
                yield return null;
            }
            yield return RunFor(4f);
            Debug.Log($"[TEST] co-op loot: {skeletons.Count} dead, {decided} decisions, {dropped} drops, {host.Run.Items.Items.Count(i => i.Remains)} remains; client sees {client.Run.Items.Items.Count} items");
            Assert.AreEqual(skeletons.Count, decided);
            Assert.That(dropped, Is.InRange(1, skeletons.Count - 1), "everybody or nobody dropped");
            Assert.That(skeletons.Count(s => !s.SwordArm.EmptyHanded), Is.GreaterThanOrEqualTo(1), "no dead skeleton kept its weapon");
            AssertSameLoot(host, client, "client");

            var late = MakePeer("Late", ownPhysics: true, seed: 77);
            Drive(late, null);
            yield return Join(host, late);
            yield return RunFor(1.5f);
            AssertSameLoot(host, late, "late joiner");
            AssertNoErrors("co-op loot");
        }
    }
}
