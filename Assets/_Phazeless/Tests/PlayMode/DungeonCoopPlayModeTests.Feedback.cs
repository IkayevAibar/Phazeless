using System.Collections;
using System.Collections.Generic;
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
    /// <summary>Every kind of event is heard and seen: offline, on the host, and on a client at the moment it shows it.</summary>
    public partial class DungeonCoopPlayModeTests
    {
        sealed class Heard
        {
            public readonly List<(FeedbackEvent What, double At)> All = new List<(FeedbackEvent, double)>();
            public readonly FeedbackHub Hub;
            public Heard(Peer peer)
            {
                // Its own world's hub: there is one for each peer in this process.
                Hub = Object.FindObjectsByType<FeedbackHub>().Single(h => h.gameObject.scene == peer.Scene);
                Hub.Settings = ScriptableObject.CreateInstance<FeedbackSettings>();
                Hub.Happened += e => All.Add((e, Time.timeAsDouble));
            }
            public List<(FeedbackEvent What, double At)> Of(SoundKind kind) => All.Where(e => e.What.Sound == kind).ToList();
            public int Loud => All.Count(e => e.What.Sound != SoundKind.Footstep);
            public override string ToString() => string.Join(" ", All.GroupBy(e => e.What.Sound).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count()}"));
        }

        // (Blows on armour are heard on both peers in DungeonCoopPlayModeTests.Armour and told apart in SoundRulesTests: nobody here wears any.)
        static readonly SoundKind[] EverySound = ((SoundKind[])System.Enum.GetValues(typeof(SoundKind))).Where(k => k != SoundKind.OnMail && k != SoundKind.OnPlate && k != SoundKind.OnPadding).ToArray();

        /// <summary>
        /// Everything that makes an effect, done for real where it can be ordered: the player walks,
        /// swings three weapons, two of them off the floor; enemies are struck, die and drop what
        /// they hold; doors open. Only weapon on weapon is said, not fought for.
        /// </summary>
        static IEnumerator DoEverything(Peer peer, GameObject player, System.Action<System.Func<float, CharacterIntent>> drive)
        {
            var arm = player.GetComponent<SwordArmController>();
            var body = player.GetComponent<ActiveRagdoll>();
            var enemies = peer.Run.Skeletons.SelectMany(r => r).ToList();
            var skeleton = enemies.First(s => s.GetComponent<ActiveRagdoll>().Enemy == EnemyKind.Skeleton);
            var ghoul = enemies.First(s => s.GetComponent<ActiveRagdoll>().Enemy == EnemyKind.Ghoul);

            drive(dt => new CharacterIntent { Move = new Vector2(0.7f, 0f) });
            yield return RunFor(1f);
            drive(dt => new CharacterIntent { Move = new Vector2(-0.7f, 0f) });
            yield return RunFor(1f);
            drive(null);

            foreach (var kind in new[] { ItemKind.Sword, ItemKind.Dagger, ItemKind.Greatsword })
            {
                if (arm.Loadout.Weapon() != kind)
                {
                    ushort id = 0;
                    yield return Lay(peer, kind, body.Pelvis.position + Vector3.right * 0.4f, made => id = made);
                    string why = "not answered";
                    Field(peer).AskToTake(arm, id, 1f, r => why = r.ToString());
                    yield return RunUntil(() => arm.Loadout.Weapon() == kind, 3f);
                    Assert.AreEqual(kind, arm.Loadout.Weapon(), $"the player did not get the {kind}: {why}");
                    yield return RunFor(0.8f);
                }
                int begun = arm.Swing.Count;
                float t = 0f;
                drive(dt =>
                {
                    t += dt;
                    return new CharacterIntent { Attack = t % 1f < 0.5f, HasAim = true, AimPoint = body.Pelvis.position + body.Heading * Vector3.forward * 4f };
                });
                yield return RunUntil(() => arm.Swing.Count >= begun + 3 && !arm.IsSwinging, 12f);
                drive(null);
                yield return RunFor(0.6f);
            }

            foreach (var victim in new[] { skeleton, ghoul })
                for (int type = 0; type < 3; type++)
                {
                    var hit = new HitInfo { Part = BodyPartId.Chest, Point = victim.GetComponent<ActiveRagdoll>().Part(BodyPartId.Chest).transform.position, Damage = 6f, Attacker = player };
                    if (type == 0) hit.Blunt = 6f;
                    else if (type == 1) hit.Cutting = 6f;
                    else hit.Piercing = 6f;
                    Assert.That(victim.GetComponent<Health>().ApplyHit(in hit), Is.GreaterThan(0f));
                    yield return RunFor(0.1f);
                }
            var blade = skeleton.GetComponent<SwordArmController>().Sword;
            var point = blade.transform.position;
            // (Apart in time: a clash at the same moment and place is the same one, ClashChain; one soon after it grinds.)
            blade.NotifyReplicaClash(new ClashInfo { Point = point, Speed = 9f });
            yield return RunFor(0.2f);
            blade.NotifyReplicaClash(new ClashInfo { Point = point, Speed = 6f });
            yield return RunFor(0.6f);
            blade.NotifyReplicaClash(new ClashInfo { Point = point, Speed = 9f, Wood = true });
            yield return RunFor(0.6f);
            blade.NotifyReplicaClash(new ClashInfo { Point = point, Speed = 9f, OnShield = true, BrokeGuard = true });
            yield return RunFor(0.3f);

            // The end of them all: they fall, what they held falls, the doors open.
            foreach (var e in enemies)
            {
                var hit = new HitInfo { Part = BodyPartId.Chest, Point = e.GetComponent<ActiveRagdoll>().Pelvis.position, Damage = 1e5f };
                e.GetComponent<Health>().ApplyHit(in hit);
            }
            yield return RunFor(3.5f);
        }

        /// <summary>Skeletons and ghouls by turns.</summary>
        static void Mix(Peer peer)
        {
            int n = 0;
            peer.Run.EnemyAt = (_, __, ___) => n++ % 2 == 0 ? EnemyKind.Skeleton : EnemyKind.Ghoul;
        }

        static void AssertEverythingShown(Heard heard, string who)
        {
            Debug.Log($"[TEST] feedback, {who}: {heard}");
            foreach (var kind in EverySound)
                Assert.That(heard.Of(kind).Count, Is.GreaterThan(0), $"{who}: no {kind}");
            foreach (var (e, _) in heard.All)
            {
                if (e.Sound != SoundKind.Footstep && !e.Merged) Assert.IsTrue(e.Heard, $"{who}: {e.Sound} got no voice");
                Assert.IsFalse(e.Merged, $"{who}: {e.Sound} merged into another (nothing here comes together)");
                var expected = e.Sound == SoundKind.BladeOnBlade || e.Sound == SoundKind.Scrape ? ParticleKind.Sparks
                    : e.Sound == SoundKind.OnShield ? e.Particles // (a shield that is struck, or one that falls)
                    : e.Sound >= SoundKind.BoneBlunt && e.Sound <= SoundKind.BonePierce ? ParticleKind.Chips
                    : e.Sound >= SoundKind.FleshBlunt && e.Sound <= SoundKind.FleshPierce ? ParticleKind.Drops
                    : e.Sound == SoundKind.Fall ? ParticleKind.Dust : ParticleKind.None;
                Assert.AreEqual(expected, e.Particles, $"{who}: {e.Sound}");
                if (expected != ParticleKind.None) Assert.That(e.Emitted, Is.GreaterThan(0), $"{who}: {e.Sound} with nothing to see");
            }
            Assert.IsTrue(heard.Of(SoundKind.OnShield).Any(e => e.What.Particles == ParticleKind.Sparks), $"{who}: no sparks off a shield");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonFeedback_Offline_EveryKindOfEvent_IsHeardAndSeen()
        {
            FeedbackHub.PresentInBatchMode = true;
            try
            {
                var peer = MakePeer("Offline", ownPhysics: false, seed: 21, rooms: 3);
                Mix(peer);
                peer.Run.StartFloor(0);
                yield return null;
                var player = peer.Bootstrap.Player;
                player.GetComponent<PlayerController>().enabled = false;
                var source = player.AddComponent<ScriptedSource>();
                source.ApplyLocally = true;
                var heard = new Heard(peer);
                yield return RunFor(0.7f);
                Assert.AreEqual(0, heard.Loud, "a floor that begins is not quiet: " + heard);
                yield return DoEverything(peer, player, s => source.Source = s);
                AssertEverythingShown(heard, "offline");
                Assert.AreEqual(2, heard.Of(SoundKind.PickUp).Count, "two weapons were taken");
                AssertNoErrors("feedback offline");
            }
            finally { FeedbackHub.PresentInBatchMode = false; }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonFeedback_Coop_EveryKindOfEvent_IsHeardAndSeen_OnTheHostAndOnAClient()
        {
            Assert.AreEqual(NetProtocol.InterpolationDelay, FeedbackHub.ReplicaDelay, "a client's effects and its picture do not go together");
            FeedbackHub.PresentInBatchMode = true;
            try
            {
                var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
                var client = MakePeer("Client", ownPhysics: true, seed: 3);
                Mix(host);
                System.Func<float, CharacterIntent> act = null;
                Drive(host, _ => dt => act != null ? act(dt) : new CharacterIntent());
                Drive(client, null);
                yield return StartHost(host);
                // (Something lies there already when the client comes: it fell before its time.)
                yield return Lay(host, ItemKind.Axe, host.Session.LocalPlayer.Ragdoll.Pelvis.position + Vector3.left, _ => { });
                var onHost = new Heard(host);
                var onClient = new Heard(client);
                yield return Join(host, client);
                yield return RunFor(1f);
                Assert.AreEqual(1, Field(client).Items.Count(i => i.Shown), "the client does not show what lies there");
                Assert.AreEqual(0, onClient.Loud, "joining is not quiet: " + onClient);
                yield return DoEverything(host, host.Session.LocalPlayer.Body, s => act = s);
                AssertEverythingShown(onHost, "host");
                AssertEverythingShown(onClient, "client");

                // The same things, at the same places, when the client shows them. (Sped up, the game's
                // clock runs away from the packets, which take as long as ever.)
                float latest = Time.captureDeltaTime > 0f ? 1f : 0.35f;
                foreach (var kind in EverySound)
                {
                    var a = onHost.Of(kind);
                    var b = onClient.Of(kind);
                    // (What is read off the movement may be a step or a feint more or less, seen at 30 Hz.)
                    if (kind <= SoundKind.SwingHeavy || kind == SoundKind.Footstep)
                    {
                        Assert.That(b.Count, Is.InRange(0.6f * a.Count - 1f, 1.5f * a.Count + 1f), $"{kind}: {a.Count} on the host");
                        continue;
                    }
                    Assert.AreEqual(a.Count, b.Count, $"{kind}: the host had another number");
                    bool died = kind == SoundKind.SkeletonDeath || kind == SoundKind.GhoulDeath; // it sounds where the body is by then, and that is falling
                    foreach (var real in a)
                    {
                        var shown = b.OrderBy(e => Vector3.Distance(e.What.Point, real.What.Point)).First();
                        Assert.That(Vector3.Distance(shown.What.Point, real.What.Point), Is.LessThan(died && latest > 0.35f ? 1.5f : 0.5f), $"{kind}: elsewhere on the client");
                    }
                    for (int i = 0; i < a.Count; i++)
                        Assert.That(b[i].At - a[i].At, Is.InRange(0.0, latest), $"{kind} {i}: at another time than the picture");
                }
                AssertNoErrors("feedback in co-op");
            }
            finally { FeedbackHub.PresentInBatchMode = false; }
        }

        /// <summary>A client knows of its own hard blows: it is told who struck.</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator DungeonFeedback_Coop_TheCameraOfWhoeverStrikesOrIsStruck_IsKicked_AndNobodyElses()
        {
            FeedbackHub.PresentInBatchMode = true;
            try
            {
                var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
                var client = MakePeer("Client", ownPhysics: true, seed: 3);
                Drive(host, null);
                Drive(client, null);
                yield return StartHost(host);
                yield return Join(host, client);
                yield return RunFor(0.5f);
                var onHost = new Heard(host);
                var onClient = new Heard(client);
                var his = OnHost(host, client);
                var hosts = host.Session.LocalPlayer;
                var skeleton = Kind(host, NetCharacterKind.Skeleton)[0];
                // It is told of a blow before it shows it: what is heard waits for the picture.
                double told = 0;
                var waited = new List<double>();
                foreach (var c in client.Session.Characters) c.Health.Damaged += (_, __) => told = Time.timeAsDouble;
                onClient.Hub.Happened += e => { if (e.Sound == SoundKind.BoneCut || e.Sound == SoundKind.FleshCut) waited.Add(Time.timeAsDouble - told); };
                IEnumerator Blow(NetCharacter victim, GameObject by)
                {
                    var hit = new HitInfo { Part = BodyPartId.Chest, Point = victim.Ragdoll.Part(BodyPartId.Chest).transform.position, Damage = 15f, Cutting = 15f, Attacker = by };
                    Assert.That(victim.Health.ApplyHit(in hit), Is.GreaterThanOrEqualTo(FeedbackHub.HardDamage), "the blow is not a hard one");
                    yield return RunFor(0.5f);
                }
                (int, int) Kicks() => (onHost.Hub.Kick != null ? onHost.Hub.Kick.Kicks : 0, onClient.Hub.Kick != null ? onClient.Hub.Kick.Kicks : 0);

                yield return Blow(skeleton, his.Body);
                Assert.AreEqual((0, 1), Kicks(), "the client's player struck");
                yield return Blow(his, skeleton.Body);
                Assert.AreEqual((0, 2), Kicks(), "the client's player was struck");
                yield return Blow(skeleton, hosts.Body);
                Assert.AreEqual((1, 2), Kicks(), "the host's player struck");
                yield return Blow(hosts, skeleton.Body);
                Assert.AreEqual((2, 2), Kicks(), "the host's player was struck");
                Assert.AreEqual(4, waited.Count);
                foreach (double w in waited) Assert.That(w, Is.InRange(NetProtocol.InterpolationDelay - 1e-3, NetProtocol.InterpolationDelay + 0.1), "the blow is not heard when it is seen");
                AssertNoErrors("kicks in co-op");
            }
            finally { FeedbackHub.PresentInBatchMode = false; }
        }
    }
}
