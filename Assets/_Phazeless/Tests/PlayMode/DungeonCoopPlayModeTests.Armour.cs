using System.Collections;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Feedback;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Armour in co-op: the host's word, on every screen.</summary>
    public partial class DungeonCoopPlayModeTests
    {
        static void AssertSameOutfits(Peer host, Peer client, string what)
        {
            foreach (var c in host.Session.Characters)
            {
                var shown = client.Session.FindCharacter(c.NetworkObjectId);
                Assert.AreEqual(c.Armour.Worn, shown.Armour.Worn, $"{what}: what {c.name} wears on {client}");
                foreach (var a in Armours.All)
                {
                    int there = shown.Body.GetComponentsInChildren<Transform>().Count(t => t.name == a.Name);
                    Assert.AreEqual(c.Armour.Worn.Has(a.Kind) ? a.Worn.Length : 0, there, $"{what}: the {a.Name} of {c.name} as seen on {client}");
                }
                if (shown.HasPose)
                    foreach (var r in shown.Body.GetComponentsInChildren<Renderer>())
                        if (r.transform.parent != null && Armours.All.Any(a => a.Name == r.transform.parent.name)) Assert.IsTrue(r.enabled, $"{what}: {r.name} of {c.name} is hidden on {client}");
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator DungeonCoop_Armour_IsTheSameOnEveryScreen_FallsIsPutOn_AndALateJoinerSeesItToo()
        {
            // How what the dead drop falls, lies and is taken, under the old rule (-phazelessDropAll):
            // since rare loot most of the dead drop nothing, and which do is LootRules' (DungeonPlayModeTests.Loot).
            LootRules.DropAllForTests = true;
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            var late = MakePeer("Late", ownPhysics: true, seed: 4);
            int n = 0;
            host.Run.EnemyWears = (kind, _) => kind == EnemyKind.Ghoul ? default : n++ % 2 == 0 ? Outfit.Of(ItemKind.Mail, ItemKind.Helmet) : Outfit.Of(ItemKind.PaddedCoat);
            Drive(host, null);
            Drive(client, null);
            Drive(late, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(0.5f);
            Assert.That(host.Session.Characters.Count(c => !c.Armour.Worn.Nothing), Is.GreaterThan(1));
            AssertSameOutfits(host, client, "at the start");

            // The dead one's armour falls, for both, and is off both.
            var skeleton = Kind(host, NetCharacterKind.Skeleton).First(c => c.Armour.Worn.Has(ItemKind.Mail));
            KillOnHost(skeleton);
            yield return RunUntil(() => AtRest(host), 8f);
            yield return RunFor(0.6f);
            Assert.AreEqual(1, Field(host).Items.Count(i => i.Kind == ItemKind.Mail));
            Assert.AreEqual(1, Field(host).Items.Count(i => i.Kind == ItemKind.Helmet));
            AssertSameItems(host, client, "armour on the floor");
            AssertSameOutfits(host, client, "after a death");

            // The client puts a breastplate on, then mail: the host decides, the plate falls.
            var his = OnHost(host, client);
            foreach (var kind in new[] { ItemKind.Breastplate, ItemKind.Mail })
            {
                ushort id = 0;
                yield return Lay(host, kind, his.Ragdoll.Pelvis.position + Vector3.right * 0.4f, made => id = made);
                yield return RunFor(0.4f);
                client.Net.Items.Ask(false, id);
                yield return RunFor(1f);
                Assert.AreEqual(Outfit.Of(kind), his.Armour.Worn, $"the client did not get the {kind.Name()} ({host.Net.Items.LastRefusal})");
                Assert.IsNull(Field(host).Find(id));
            }
            Assert.AreEqual(1, Field(host).Items.Count(i => i.Kind == ItemKind.Breastplate), "the plate it took off");
            yield return RunUntil(() => AtRest(host), 8f);
            yield return RunFor(0.5f);
            AssertSameOutfits(host, client, "put on");
            AssertSameItems(host, client, "taken off");

            yield return Join(host, late);
            yield return RunFor(0.6f);
            AssertSameOutfits(host, late, "late joiner");
            AssertSameItems(host, late, "late joiner");

            // It keeps it on the next floor; and if it leaves, it stays here.
            Assert.IsTrue(host.Run.NextFloor());
            yield return RunFor(2f);
            his = OnHost(host, client);
            Assert.AreEqual(Outfit.Of(ItemKind.Mail), his.Armour.Worn, "on the next floor");
            AssertSameOutfits(host, client, "on the next floor");
            int mails = Field(host).Items.Count(i => i.Kind == ItemKind.Mail);
            client.Net.Disconnect();
            yield return RunFor(1.5f);
            Assert.AreEqual(mails + 1, Field(host).Items.Count(i => i.Kind == ItemKind.Mail), "the leaver's mail");
            Assert.IsTrue(client.Bootstrap.Worn.Nothing, "it took the host's mail home");
            Assert.AreEqual(0, client.Net.Items.Malformed + late.Net.Items.Malformed + host.Net.Items.Malformed);
            AssertNoErrors("armour in co-op");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonCoop_AClientCannotGiveItselfArmour()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 3, noEnemies: true);
            Drive(host, null);
            Drive(client, null);
            client.Bootstrap.Worn = Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet); // what it wore offline is of no account here
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(0.5f);
            var his = OnHost(host, client);
            var mine = client.Session.LocalPlayer;
            Assert.IsTrue(his.Armour.Worn.Nothing, "it brought its own");
            Assert.IsTrue(mine.Armour.Worn.Nothing);

            // It dresses its own copy: nobody else knows, and the host's body is hurt as before.
            mine.Armour.Wear(Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet), asTold: true);
            yield return RunFor(0.5f);
            Assert.IsTrue(his.Armour.Worn.Nothing);
            Assert.IsTrue(his.Info.Worn.Nothing);
            var bare = host.Session.LocalPlayer;
            var hit = new HitInfo { Part = BodyPartId.Chest, Damage = 10f, Cutting = 10f };
            Assert.AreEqual(bare.Health.ApplyHit(in hit), his.Health.ApplyHit(in hit));

            // It writes to the host's word about itself: Netcode does not let it, and nobody hears of it.
            LogAssert.ignoreFailingMessages = true;
            var field = typeof(NetCharacter).GetField("_info", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var info = (Unity.Netcode.NetworkVariable<NetCharacterInfo>)field.GetValue(mine);
            Assert.IsFalse(info.CanClientWrite(client.Session.Manager.LocalClientId), "a client may write what it wears");
            var forged = info.Value;
            forged.Worn = Outfit.Of(ItemKind.Breastplate);
            try { info.Value = forged; } catch (System.InvalidOperationException) { }
            yield return RunFor(0.6f);
            Assert.IsTrue(his.Info.Worn.Nothing, "the host believed it");
            Assert.IsTrue(his.Armour.Worn.Nothing);

            // It asks for a piece across the room, and for one that is not there.
            ushort far = 0;
            yield return Lay(host, ItemKind.Mail, his.Ragdoll.Pelvis.position + his.Ragdoll.Heading * Vector3.forward * 4f, made => far = made);
            foreach (ushort id in new[] { far, (ushort)60000 })
            {
                client.Net.Items.Ask(false, id);
                yield return RunFor(0.6f);
                Assert.AreEqual(id == far ? ItemRefusal.TooFar : ItemRefusal.Gone, host.Net.Items.LastRefusal);
                Assert.IsTrue(his.Armour.Worn.Nothing, "it got it all the same");
            }
        }

        /// <summary>The host plays without armour, whatever a client's own settings say; and a client that has it switched off sees the host's.</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonCoop_TheHostsSwitchCounts_AndSteelRingsOnAClientToo()
        {
            FeedbackHub.PresentInBatchMode = true;
            try
            {
                var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
                var client = MakePeer("Client", ownPhysics: true, seed: 3);
                host.Run.EnemyWears = (_, __) => Outfit.Of(ItemKind.Breastplate);
                Drive(host, null);
                Drive(client, null);
                yield return StartHost(host);
                ArmourSettings.Active.On = false; // (one process: from here on this is the client's)
                yield return Join(host, client);
                yield return RunFor(0.5f);
                AssertSameOutfits(host, client, "switched off on the client");
                ArmourSettings.Active.On = true;
                var skeleton = Kind(host, NetCharacterKind.Skeleton).First(c => c.Armour.Worn.Has(ItemKind.Breastplate));
                var onHost = new Heard(host);
                var onClient = new Heard(client);
                foreach (var part in new[] { BodyPartId.Chest, BodyPartId.ThighL })
                {
                    var hit = new HitInfo { Part = part, Point = skeleton.Ragdoll.Part(part).transform.position, Damage = 8f, Cutting = 8f };
                    skeleton.Health.ApplyHit(in hit);
                    yield return RunFor(0.8f);
                }
                foreach (var heard in new[] { onHost, onClient })
                {
                    Assert.AreEqual(1, heard.Of(SoundKind.OnPlate).Count, heard.ToString());
                    Assert.AreEqual(ParticleKind.Sparks, heard.Of(SoundKind.OnPlate)[0].What.Particles);
                    Assert.AreEqual(1, heard.Of(SoundKind.BoneCut).Count, heard.ToString());
                }
                AssertNoErrors("the host's switch");
            }
            finally { ArmourSettings.Active.On = true; FeedbackHub.PresentInBatchMode = false; }
        }
    }
}
