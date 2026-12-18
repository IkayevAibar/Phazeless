using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Net;
using Phazeless.Sandbox;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Co-op with a skeleton: the host builds, simulates and thinks for it, clients see a puppet.
    /// The blows are real ones, of the host's skeleton's blade on the body the host simulates
    /// for a client's player.
    ///
    /// Why the later tests here are called Coop_WithSkeletons_...: the runner takes the tests
    /// of this class in the order of their names. One of the older co-op tests,
    /// Coop_AClientsSwordBlow_HurtsAnotherPlayer_..., lands its blow with one of several cuts,
    /// 1.7 to 7.5 s into the 15 s it has, differently from run to run; it once landed none,
    /// in a run in which a new test of this file sorted right before it. Eight runs in that
    /// order were too few to tell whether the neighbour had anything to do with it, so the
    /// order was put back: a name that begins with Coop_WithSkeletons_ sorts after every older
    /// co-op test, and they run in the order they always did. Keep new tests here under that
    /// prefix.
    /// </summary>
    public partial class NetCoopPlayModeTests
    {
        /// <summary>
        /// Ask this peer's arena for skeletons, as the Sandbox scene (or -phazelessSkeletons) does;
        /// the offline ones appear at once. In an arena whose physics world nobody steps they are
        /// switched off like its other offline characters (see the class comment).
        /// </summary>
        static void SetSkeletons(Peer peer, int count)
        {
            peer.Bootstrap.SetSkeletonCount(count);
            Assert.AreEqual(count, peer.Bootstrap.Skeletons.Count, $"{peer}: offline skeletons");
            SwitchOffOfflineSkeletonsIfUnstepped(peer);
        }

        static void SwitchOffOfflineSkeletonsIfUnstepped(Peer peer)
        {
            if (peer.Scene.GetPhysicsScene() == Physics.defaultPhysicsScene) return;
            foreach (var skeleton in peer.Bootstrap.Skeletons)
                if (skeleton != null) skeleton.SetActive(false);
        }

        static NetCharacter SkeletonOf(Peer peer)
        {
            foreach (var c in peer.Session.Characters)
                if (c != null && c.Info.Kind == NetCharacterKind.Skeleton) return c;
            return null;
        }

        static int OfflineSkeletonsIn(Peer peer)
        {
            int n = 0;
            foreach (var root in peer.Scene.GetRootGameObjects())
                if (root.name.StartsWith("Skeleton")) n++;
            return n;
        }

        /// <summary>
        /// The owner's bot walks its player towards a point (aimed anew every frame from where the
        /// host has the body), and stands once it is there.
        /// </summary>
        static IEnumerator WalkPlayerTo(NetCharacter onOwner, NetCharacter onHost, Vector3 point, float stopAt, float within, System.Action eachFrame = null)
        {
            yield return RunUntil(() => HorizontalDistance(onHost.Ragdoll.Pelvis.position, point) <= stopAt, within, () =>
            {
                var to = point - onHost.Ragdoll.Pelvis.position;
                onOwner.Bot.Script = new BotScript { Direction = new Vector2(to.x, to.z), WalkSeconds = 1e6f };
                eachFrame?.Invoke();
            });
            onOwner.Bot.Script = new BotScript();
        }

        /// <summary>The host's present against a client's view of it, shown about 0.1 s late.</summary>
        static void AssertShownWhereItIs(NetCharacter real, NetCharacter shown, string what)
        {
            float stillMoving = real.Ragdoll.Pelvis.linearVelocity.magnitude * 0.2f;
            Assert.That(Vector3.Distance(real.Ragdoll.Pelvis.position, shown.Ragdoll.Pelvis.transform.position), Is.LessThan(0.03f + stillMoving), what);
        }

        [Test]
        public void Coop_EveryPeerKnowsACharactersSideFromItsKind_AndTheProtocolIsVersion9()
        {
            Assert.AreEqual(Faction.Players, NetCharacter.FactionOf(NetCharacterKind.Player));
            Assert.AreEqual(Faction.Neutral, NetCharacter.FactionOf(NetCharacterKind.Dummy));
            Assert.AreEqual(Faction.Undead, NetCharacter.FactionOf(NetCharacterKind.Skeleton));
            Assert.AreEqual(2, (int)NetCharacterKind.Skeleton);
            // 2: the skeleton, a new kind of character on the wire; 3: the dungeon's messages (step 5); 4: the second health pool and the intents of the Committed combat mode; 5: loadouts; 6: the type of a hit; 7: items on the floor; 8: the dagger and the ghoul; 9: four more weapons and bare hands; 14: a flags byte for items (the remains of the dead), the dash and the kick in the intent, the difficulty.
            Assert.AreEqual(14, NetProtocol.Version, "a change on the wire needs a new protocol version");
        }

        static void AssertShows(NetCharacter character, Loadout loadout, string who)
        {
            var arm = character.SwordArm;
            Assert.AreEqual(loadout, character.Info.Loadout, who + ": told");
            Assert.AreEqual(loadout, arm.Loadout, who);
            Assert.AreEqual(loadout.HasShield(), arm.Shield != null, who + ": shield");
            Assert.AreEqual(Weapons.Of(loadout.Weapon()).Length, arm.Sword.Length, who + ": another weapon");
            Assert.AreEqual(1, character.Body.GetComponentsInChildren<Sword>().Length, who + ": weapons");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_WhatAClientChooses_TheHostGivesItsBody_AndEveryPeerSeesIt_ALateOneToo()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var real = On(host, mine);
            real.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 10f, Cutting = 10f, Point = real.Ragdoll.Pelvis.position });
            float health = real.Health.Current;
            AssertShows(real, Loadout.Sword, "host, at first");
            AssertShows(mine, Loadout.Sword, "client, at first");
            AssertShows(On(client, host.Session.LocalPlayer), Loadout.Sword, "the host's player");

            foreach (var wanted in new[] { Loadout.MaceShield, Loadout.Mace, Loadout.SwordShield })
            {
                int dropped = mine.PosesDropped, received = mine.PosesReceived;
                mine.WantedLoadout = wanted;
                yield return WaitUntil(() => real.SwordArm.Loadout == wanted && mine.SwordArm.Loadout == wanted, 10f, "the client's character to hold " + wanted.Name());
                yield return Run(0.6f);
                AssertShows(real, wanted, "host");
                AssertShows(mine, wanted, "client");
                Assert.IsFalse(mine.SwordArm.Sword.AppliesDamage, "the client's copy can hurt");
                Assert.IsTrue(mine.SwordArm.Sword.Body.isKinematic, "the client's copy is simulated");
                Assert.That(mine.PosesReceived, Is.GreaterThan(received));
                Assert.AreEqual(dropped, mine.PosesDropped, "snapshots were thrown away over it");
                // In the same place, the weapon and the shield both, as soon as the arm has settled
                // (the client shows it a tenth of a second late).
                yield return WaitUntil(() => Vector3.Distance(mine.SwordArm.Sword.transform.position, real.SwordArm.Sword.Body.position) < 0.05f &&
                                             (!wanted.HasShield() || Vector3.Distance(mine.SwordArm.Shield.transform.position, real.SwordArm.Shield.transform.position) < 0.05f),
                    5f, "the client to show the weapon and the shield where they are: " + wanted.Name());
            }
            Assert.AreEqual(health, real.Health.Current, "changing weapons is no cure");

            // A loadout there is none of: what it holds stays.
            mine.enabled = false;
            Feed(real, (ushort)(mine.IntentsSent + 100), 0, 0, 0, Vector3.zero, 0, 0, loadout: 200);
            yield return Run(0.3f);
            AssertShows(real, Loadout.SwordShield, "after a nonsensical packet");
            mine.enabled = true;

            var late = MakePeer("Late", ownPhysics: true, bot: new BotScript());
            yield return Join(host, late);
            AssertShows(On(late, mine), Loadout.SwordShield, "late joiner");

            // A new body (a new floor) begins with what the last one held.
            host.Session.RespawnPlayers();
            AssertShows(host.Session.PlayerOf(client.Session.Manager.LocalClientId), Loadout.SwordShield, "after a respawn");
            yield return Run(0.3f);
            CollectionAssert.IsEmpty(_errors);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_LateJoiner_SeesBothPoolsOfAFightUnderWay_AndHowItGoesOn()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            SetSkeletons(host, 1);
            yield return StartHost(host);
            var skeleton = SkeletonOf(host);
            var player = host.Session.LocalPlayer;
            void Beat(NetCharacter who, float blunt, float penetrating) => who.Health.ApplyHit(new HitInfo
            {
                Part = BodyPartId.Chest, Blunt = blunt, Cutting = penetrating, Damage = blunt + penetrating, Point = who.Ragdoll.Pelvis.position,
            });
            Beat(skeleton, 20f, 5f);
            Beat(player, 6f, 30f);
            yield return Run(0.3f);

            var late = MakePeer("Late", ownPhysics: true, bot: new BotScript());
            yield return Join(host, late);
            // Netcode may begin with the value before the last change and send the change right after.
            IEnumerator Told(NetCharacter real) => WaitUntil(() => On(late, real).Health.Wounds == real.Health.Wounds, 5f, "the late joiner to be told of " + real.name);
            yield return Told(skeleton);
            yield return Told(player);
            void AssertSame(NetCharacter real, string when)
            {
                var shown = On(late, real);
                Assert.IsTrue(shown.Health.HasTwoPools, when);
                Assert.AreEqual(real.Health.Wounds, shown.Health.Wounds, when);
                Assert.AreEqual(real.Health.Daze, shown.Health.Daze, when);
                Assert.AreNotEqual(shown.Health.Wounds, shown.Health.Daze, when + ": the test shows nothing");
                Assert.That(shown.Health.Daze, Is.LessThan(shown.Health.MaxHealth), when);
            }
            AssertSame(skeleton, "the skeleton, on joining");
            AssertSame(player, "the player, on joining");
            Beat(skeleton, 10f, 2f);
            yield return Told(skeleton);
            AssertSame(skeleton, "the skeleton, later");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Coop_AHitsType_ReachesTheClientWithItsNumber_AndTheHostAloneResists()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            SetSkeletons(host, 1);
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var skeleton = SkeletonOf(host);
            Assert.AreEqual(CombatSettings.Active.SkeletonTakes.Piercing, skeleton.Health.Takes.Piercing, "a skeleton of the host's has a skeleton's bones");
            Assert.AreEqual(1f, host.Session.LocalPlayer.Health.Takes.Piercing);
            skeleton.Health.MaxHealth = 1000f;
            var seen = new List<(DamageType Type, float Damage)>();
            On(client, skeleton).Health.Damaged += (hit, damage) => seen.Add((hit.Type, damage));
            yield return WaitUntil(() => On(client, skeleton).HasPose, 5f, "the client to see the skeleton");
            foreach (var (hit, type) in new[]
            {
                (new HitInfo { Part = BodyPartId.Chest, Damage = 10f, Blunt = 8f, Cutting = 2f }, DamageType.Blunt),
                (new HitInfo { Part = BodyPartId.Chest, Damage = 10f, Blunt = 2f, Cutting = 8f }, DamageType.Cutting),
                (new HitInfo { Part = BodyPartId.Chest, Damage = 10f, Piercing = 10f }, DamageType.Piercing),
                (new HitInfo { Part = BodyPartId.Chest, Damage = 10f }, DamageType.None),
            })
            {
                seen.Clear();
                float final = skeleton.Health.ApplyHit(in hit);
                yield return WaitUntil(() => seen.Count > 0, 5f, "the client to hear of the hit: " + type);
                Assert.AreEqual(1, seen.Count);
                Assert.AreEqual(type, seen[0].Type);
                Assert.AreEqual(final, seen[0].Damage, 1e-3f);
            }
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_WhatAClientChooses_IsTheSwordAllTheSame_InTheFreeAimMode()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            mine.WantedLoadout = Loadout.MaceShield;
            yield return Run(1f);
            AssertShows(On(host, mine), Loadout.Sword, "host");
            AssertShows(mine, Loadout.Sword, "client");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_TheHostsSkeleton_AttacksAClientsPlayer_TheSameBlowsOnTheHostAndTheClient()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            // The host's arena has a skeleton; the client's own arena has none, and joins all the same.
            SetSkeletons(host, 1);
            var offlineSkeleton = host.Bootstrap.Skeletons[0];
            yield return Run(0.5f);

            yield return StartHost(host);
            yield return null;
            Assert.AreEqual(0, host.Bootstrap.Skeletons.Count, "the offline skeleton is still listed in a session");
            Assert.IsTrue(offlineSkeleton == null, "the offline skeleton was not destroyed when the session began");
            Assert.AreEqual(0, OfflineSkeletonsIn(host), "an offline skeleton is still in the host's scene");
            Assert.AreEqual(3, host.Session.Characters.Count, "host: its player, the dummy and the skeleton");
            Assert.AreEqual(1, host.Net.Skeletons.Count);
            var skeleton = SkeletonOf(host);
            Assert.IsNotNull(skeleton, "the host spawned no skeleton");
            Assert.AreSame(skeleton, host.Net.Skeletons[0]);
            Assert.IsTrue(skeleton.IsOwnedByServer);
            Assert.IsNotNull(skeleton.Brain, "the host's skeleton has no brain");
            Assert.IsNotNull(skeleton.Driver);
            Assert.IsNotNull(skeleton.SwordArm);
            Assert.IsFalse(skeleton.Ragdoll.IsPuppet);
            Assert.AreEqual(Faction.Undead, skeleton.Health.Faction);
            Assert.AreEqual(SkeletonBuilder.DefaultMaxHealth, skeleton.Health.MaxHealth);
            Assert.AreEqual(SandboxBootstrap.DefaultSkeletonRespawnDelay, skeleton.Health.RespawnDelay);
            Assert.AreEqual(host.Bootstrap.SkeletonSeed(0), skeleton.Brain.Seed);
            Assert.AreEqual(SkeletonBuilder.BoneColor, skeleton.Ragdoll.ClothesColor);
            Assert.AreEqual(SkeletonBuilder.BoneColor, skeleton.Ragdoll.SkinColor);
            Assert.That(HorizontalDistance(skeleton.Ragdoll.Pelvis.position, SandboxBootstrap.SkeletonSpawns[0]), Is.LessThan(0.5f), "the networked skeleton is not at its spawn point");
            Assert.AreEqual(Faction.Players, host.Session.LocalPlayer.Health.Faction);
            Assert.AreEqual(Faction.Neutral, DummyOf(host).Health.Faction);

            yield return Join(host, client);
            yield return null;
            Assert.AreEqual(4, client.Session.Characters.Count, "client: two players, the dummy and the skeleton");
            AssertClientWorldIsPuppets(host, client);
            var shownSkeleton = On(client, skeleton);
            Assert.IsNotNull(shownSkeleton, "the client does not have the skeleton");
            Assert.AreEqual(NetCharacterKind.Skeleton, shownSkeleton.Info.Kind);
            Assert.IsTrue(shownSkeleton.Info.Armed);
            Assert.IsNull(shownSkeleton.Brain, "the client's copy of the skeleton thinks");
            Assert.IsNull(shownSkeleton.Body.GetComponent<SkeletonBrain>());
            Assert.IsNull(shownSkeleton.Body.GetComponent<CharacterIntentDriver>(), "the client's copy of the skeleton can be driven");
            Assert.AreEqual(1, Object.FindObjectsByType<SkeletonBrain>().Length, "more than the host's one brain exists");
            Assert.IsTrue(shownSkeleton.Ragdoll.IsPuppet);
            Assert.IsTrue(shownSkeleton.Health.IsReplica);
            Assert.AreEqual(Faction.Undead, shownSkeleton.Health.Faction, "the client does not know the skeleton's side");
            Assert.AreEqual(Faction.Players, client.Session.LocalPlayer.Health.Faction, "the client does not know its own player's side");
            Assert.AreEqual(SkeletonBuilder.BoneColor, shownSkeleton.Ragdoll.ClothesColor);
            Assert.AreEqual(SkeletonBuilder.BoneColor, shownSkeleton.Ragdoll.SkinColor);
            Assert.AreEqual(skeleton.Health.MaxHealth, shownSkeleton.Health.MaxHealth, "the skeleton's health on the client");
            Assert.AreEqual(skeleton.Health.Current, shownSkeleton.Health.Current);
            Assert.IsFalse(shownSkeleton.SwordArm.Sword.AppliesDamage);

            var mine = client.Session.LocalPlayer;
            var mineOnHost = On(host, mine);
            var hostPlayer = host.Session.LocalPlayer;
            var blade = skeleton.SwordArm.Sword;
            var bladeBlows = new List<(HitInfo hit, Health target, float final, SkeletonPhase phase)>();
            var hostDamage = new List<(HitInfo hit, float final)>();
            var clientDamage = new List<(HitInfo hit, float final)>();
            blade.Hit += (hit, target, final) => bladeBlows.Add((hit, target, final, skeleton.Brain.Phase));
            mineOnHost.Health.Damaged += (hit, final) => hostDamage.Add((hit, final));
            mine.Health.Damaged += (hit, final) => clientDamage.Add((hit, final));
            int hostPlayerDamaged = 0, dummyDamaged = 0, skeletonDamaged = 0;
            hostPlayer.Health.Damaged += (hit, final) => hostPlayerDamaged++;
            DummyOf(host).Health.Damaged += (hit, final) => dummyDamaged++;
            skeleton.Health.Damaged += (hit, final) => skeletonDamaged++;

            // Nobody is near it: it stands.
            yield return Run(1.5f);
            Assert.AreEqual(SkeletonPhase.Idle, skeleton.Brain.Phase, "the skeleton does something with both players at their spawn points");
            Assert.IsNull(skeleton.Brain.Target);

            // The client walks its player into the skeleton's range, and leaves it standing there.
            var view = new ViewCheck(host, client);
            double setOff = Time.timeAsDouble, noticedAt = -1, firstBlowAt = -1;
            float noticedDistance = -1f, maxSkeletonSpeed = 0f;
            void Watch()
            {
                view.Frame();
                maxSkeletonSpeed = Mathf.Max(maxSkeletonSpeed, skeleton.Ragdoll.HorizontalVelocity.magnitude);
                if (noticedAt < 0 && skeleton.Brain.Target == mineOnHost.Health)
                {
                    noticedAt = Time.timeAsDouble;
                    noticedDistance = HorizontalDistance(skeleton.Ragdoll.Pelvis.position, mineOnHost.Ragdoll.Pelvis.position);
                }
                if (firstBlowAt < 0 && bladeBlows.Count > 0) firstBlowAt = Time.timeAsDouble;
            }
            yield return WalkPlayerTo(mine, mineOnHost, new Vector3(1.5f, 0f, 5.5f), 0.5f, 15f, Watch);
            yield return RunUntil(() => hostDamage.Count >= 2, 30f, Watch);
            Assert.That(noticedAt, Is.GreaterThanOrEqualTo(0), "the host's skeleton never went for the client's player");
            Assert.That(hostDamage.Count, Is.GreaterThanOrEqualTo(2), $"the skeleton did not land two blows on the client's player in 30 s (phase {skeleton.Brain.Phase}, attacks {skeleton.Brain.AttacksStarted})");
            yield return Run(0.3f, Watch);

            // On the host: every loss of health of the client's player was a blow of the skeleton's blade.
            int onMine = 0;
            float byBlade = 0f;
            var lines = new System.Text.StringBuilder();
            foreach (var blow in bladeBlows)
            {
                lines.Append($"\n    {blow.hit.Part} base {N(blow.hit.Damage, "F1")} final {N(blow.final, "F1")} in {blow.phase}");
                Assert.AreSame(mineOnHost.Health, blow.target, "the skeleton's blade hit somebody other than the client's player");
                Assert.AreEqual(skeleton.Body, blow.hit.Attacker, "the hit does not name the skeleton as its attacker");
                onMine++;
                byBlade += blow.final;
            }
            Assert.AreEqual(onMine, hostDamage.Count, "the client's player took damage that was not a blow of the skeleton's blade");
            Assert.That(mineOnHost.Health.Current, Is.EqualTo(Mathf.Max(0f, 100f - byBlade)).Within(1e-3f), "the health of the client's player on the host");

            // On the client: the same blows, the same health, and the Damaged event for each.
            yield return WaitUntil(() => clientDamage.Count == hostDamage.Count && mine.Health.Current == mineOnHost.Health.Current, 5f,
                $"the blows to reach the client (host {hostDamage.Count}, health {mineOnHost.Health.Current}; client {clientDamage.Count}, health {mine.Health.Current})");
            for (int i = 0; i < hostDamage.Count; i++)
            {
                Assert.AreEqual(hostDamage[i].final, clientDamage[i].final, $"the damage of blow {i} on the client");
                Assert.AreEqual(hostDamage[i].hit.Part, clientDamage[i].hit.Part, $"the bone of blow {i} on the client");
                Assert.That(Vector3.Distance(hostDamage[i].hit.Point, clientDamage[i].hit.Point), Is.LessThan(1e-4f), $"where blow {i} landed, on the client");
            }
            Assert.AreEqual(mineOnHost.Health.IsDead, mine.Health.IsDead);
            Assert.AreEqual(mineOnHost.Health.Current, mine.Health.Current, "the client's own health differs from the host's");
            Assert.That(mine.Health.Current, Is.LessThan(100f));

            Debug.Log($"[TEST] coop skeleton: noticed the client's player at {N(noticedDistance, "F2")} m, {N(noticedAt - setOff, "F2")} s after it set off; first blow {N(firstBlowAt - noticedAt, "F2")} s after noticing; " +
                      $"{hostDamage.Count} blow(s) on the host and {clientDamage.Count} on the client in {skeleton.Brain.AttacksStarted} attack(s), health 100 -> {N(mineOnHost.Health.Current, "F1")} on the host and {N(mine.Health.Current, "F1")} on the client; " +
                      $"skeleton's top speed {N(maxSkeletonSpeed, "F2")} m/s; blows:{lines}");
            Debug.Log($"[TEST] coop skeleton: {view}");
            Assert.That(noticedDistance, Is.EqualTo(skeleton.Brain.AggroRange).Within(0.4f), "where the skeleton noticed the client's player");
            Assert.That(firstBlowAt - noticedAt, Is.LessThan(10.0), "from noticing to the first blow");
            Assert.AreEqual(0, hostPlayerDamaged, "the host's player, standing out of range, was hurt");
            Assert.AreEqual(0, dummyDamaged, "the dummy was hurt");
            Assert.AreEqual(0, skeletonDamaged, "the skeleton was hurt");
            Assert.AreEqual(skeleton.Health.MaxHealth, shownSkeleton.Health.Current);

            // What the client shows of the fight is what the host simulated a moment ago.
            Assert.That(view.CharacterSamples, Is.GreaterThan(400), "too few frames compared");
            Assert.That(view.MaxPelvis, Is.LessThan(0.06f), "the client's view of a pelvis strayed from the host's simulation");
            Assert.That(view.MaxSword, Is.LessThan(0.35f), "the client's view of a sword strayed from the host's simulation");
            AssertShownWhereItIs(skeleton, shownSkeleton, "the skeleton is somewhere else on the client");
            AssertShownWhereItIs(mineOnHost, mine, "the client's player is somewhere else on the client");
            Assert.AreEqual(skeleton.Ragdoll.IsLimp, shownSkeleton.Ragdoll.IsLimp);
            AssertClientWorldIsPuppets(host, client);
            LogErrorsSeen("coop skeleton");
            Assert.IsEmpty(_errors, "errors were logged");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_LateJoiner_SeesTheSkeleton_WhereItIsNow_AndTheFightGoesOnForIt()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var first = MakePeer("Client A", ownPhysics: true, bot: new BotScript());
            SetSkeletons(host, 1);
            yield return StartHost(host);
            yield return Join(host, first);
            var skeleton = SkeletonOf(host);
            Assert.IsNotNull(skeleton);
            var spawnedAt = skeleton.Ragdoll.Pelvis.position;

            // Before the second client is there: client A's player draws the skeleton away from
            // its spawn point and takes a blow of its sword.
            var a = first.Session.LocalPlayer;
            var aOnHost = On(host, a);
            int blowsOnA = 0;
            skeleton.SwordArm.Sword.Hit += (hit, target, final) => { if (target == aOnHost.Health) blowsOnA++; };
            yield return WalkPlayerTo(a, aOnHost, new Vector3(1.5f, 0f, 5.5f), 0.5f, 15f);
            yield return RunUntil(() => blowsOnA >= 1, 30f);
            Assert.That(blowsOnA, Is.GreaterThanOrEqualTo(1), "the skeleton did not hit client A's player in 30 s");
            float walked = HorizontalDistance(spawnedAt, skeleton.Ragdoll.Pelvis.position);
            Assert.That(walked, Is.GreaterThan(1f), "the skeleton did not leave its spawn point");

            // The late joiner's own arena asks for two skeletons: that changes nothing, the session has the host's one.
            var late = MakePeer("Client B", ownPhysics: true, bot: new BotScript());
            SetSkeletons(late, 2);
            yield return Join(host, late);
            yield return Run(0.3f);

            Assert.AreEqual(5, host.Session.Characters.Count, "host: three players, the dummy and the skeleton");
            Assert.AreEqual(5, late.Session.Characters.Count, "the late joiner does not see everybody");
            Assert.AreEqual(0, late.Bootstrap.Skeletons.Count, "the late joiner kept its offline skeletons");
            Assert.AreEqual(0, OfflineSkeletonsIn(late), "an offline skeleton is still in the late joiner's scene");
            AssertClientWorldIsPuppets(host, late);
            int skeletonsShown = 0;
            foreach (var c in late.Session.Characters)
                if (c.Info.Kind == NetCharacterKind.Skeleton) skeletonsShown++;
            Assert.AreEqual(1, skeletonsShown, "the late joiner sees a different number of skeletons than the host has");

            var shown = On(late, skeleton);
            Assert.IsNotNull(shown, "the skeleton is missing on the late joiner");
            Assert.IsTrue(shown.HasPose);
            Assert.AreEqual(NetCharacterKind.Skeleton, shown.Info.Kind);
            Assert.AreEqual(skeleton.Info.Slot, shown.Info.Slot);
            Assert.IsTrue(shown.Info.Armed);
            Assert.IsNotNull(shown.SwordArm, "the late joiner's skeleton has no sword");
            Assert.IsNull(shown.Brain);
            Assert.IsTrue(shown.Ragdoll.IsPuppet);
            Assert.AreEqual(Faction.Undead, shown.Health.Faction);
            Assert.AreEqual(SkeletonBuilder.BoneColor, shown.Ragdoll.ClothesColor);
            Assert.AreEqual(SkeletonBuilder.BoneColor, shown.Ragdoll.SkinColor);
            foreach (var r in shown.Body.GetComponentsInChildren<Renderer>())
                Assert.IsTrue(r.enabled, $"the late joiner's skeleton is not shown ({r.name})");
            AssertShownWhereItIs(skeleton, shown, "the skeleton is somewhere else for the late joiner");
            Assert.That(HorizontalDistance(shown.Ragdoll.Pelvis.transform.position, spawnedAt), Is.GreaterThan(1f), "the late joiner sees the skeleton at its spawn point, not where it is");
            Assert.AreEqual(skeleton.Health.Current, shown.Health.Current);
            Assert.AreEqual(skeleton.Health.MaxHealth, shown.Health.MaxHealth);
            Assert.AreEqual(aOnHost.Health.Current, On(late, a).Health.Current, "client A's health for the late joiner");
            Assert.That(On(late, a).Health.Current, Is.LessThan(100f));

            // The fight goes on, and the late joiner gets the next blow like everybody else.
            var hostDamage = new List<float>();
            var lateDamage = new List<float>();
            var firstDamage = new List<float>();
            aOnHost.Health.Damaged += (hit, final) => hostDamage.Add(final);
            On(late, a).Health.Damaged += (hit, final) => lateDamage.Add(final);
            a.Health.Damaged += (hit, final) => firstDamage.Add(final);
            var view = new ViewCheck(host, late);
            yield return RunUntil(() => hostDamage.Count >= 1 || aOnHost.Health.IsDead, 30f, view.Frame);
            Assert.That(hostDamage.Count, Is.GreaterThanOrEqualTo(1), "the skeleton did not hit client A's player again");
            yield return WaitUntil(() => lateDamage.Count == hostDamage.Count && firstDamage.Count == hostDamage.Count &&
                                         On(late, a).Health.Current == aOnHost.Health.Current, 5f, "the blow to reach both clients");
            for (int i = 0; i < hostDamage.Count; i++)
            {
                Assert.AreEqual(hostDamage[i], lateDamage[i], $"the damage of blow {i} on the late joiner");
                Assert.AreEqual(hostDamage[i], firstDamage[i], $"the damage of blow {i} on client A");
            }
            Debug.Log($"[TEST] coop late joiner and skeleton: the skeleton had walked {N(walked, "F2")} m and hit client A {blowsOnA} time(s) before the join; " +
                      $"afterwards {hostDamage.Count} more blow(s), seen by both clients, client A's health {N(aOnHost.Health.Current, "F1")}; {view}");
            Assert.That(view.MaxPelvis, Is.LessThan(0.06f), "the late joiner's view of a pelvis strayed from the host's simulation");
            LogErrorsSeen("coop late joiner and skeleton");
            Assert.IsEmpty(_errors, "errors were logged");
        }

        [UnityTest]
        public IEnumerator Coop_WhenTheSessionEnds_TheOfflineSkeletonIsBack_OnTheHostAndOnAClient()
        {
            var logs = new List<string>();
            void OnLine(string message, string stackTrace, LogType type) { if (message.Contains("offline again")) logs.Add(message); }
            Application.logMessageReceived += OnLine;
            try
            {
                // Both arenas ask for a skeleton, as two copies of the game do.
                var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
                var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
                SetSkeletons(host, 1);
                SetSkeletons(client, 1);
                var hostOffline = host.Bootstrap.Skeletons[0];
                var clientOffline = client.Bootstrap.Skeletons[0];
                yield return Run(0.5f);
                Assert.AreEqual(SkeletonPhase.Idle, hostOffline.GetComponent<SkeletonBrain>().Phase);

                yield return StartHost(host);
                yield return Join(host, client);
                yield return null;
                Assert.IsTrue(hostOffline == null, "the host's offline skeleton outlived the start of the session");
                Assert.IsTrue(clientOffline == null, "the client's offline skeleton outlived the join");
                Assert.AreEqual(0, host.Bootstrap.Skeletons.Count);
                Assert.AreEqual(0, client.Bootstrap.Skeletons.Count);
                Assert.AreEqual(0, OfflineSkeletonsIn(host));
                Assert.AreEqual(0, OfflineSkeletonsIn(client));
                Assert.AreEqual(4, host.Session.Characters.Count, "two players, the dummy and one skeleton: the host's");
                Assert.AreEqual(4, client.Session.Characters.Count);
                Assert.AreEqual(1, Object.FindObjectsByType<SkeletonBrain>().Length, "exactly the host's skeleton thinks");
                var netSkeleton = SkeletonOf(host).gameObject;
                var shownSkeleton = On(client, SkeletonOf(host)).gameObject;
                yield return Run(1f);

                // The host closes the session: both arenas are offline again, each with its skeleton.
                host.Net.Disconnect();
                yield return WaitUntil(() => host.Net.Session == null && client.Net.Session == null, 10f, "the session to end on both peers");
                SwitchOffOfflineCharacters(client); // its physics world is not stepped (see the class comment)
                SwitchOffOfflineSkeletonsIfUnstepped(client);
                yield return null;
                Assert.IsTrue(netSkeleton == null, "the networked skeleton is still on the host");
                Assert.IsTrue(shownSkeleton == null, "the networked skeleton is still on the client");
                Assert.AreEqual(1, host.Net.ReturnsToOffline);
                Assert.AreEqual(1, client.Net.ReturnsToOffline);
                Assert.AreEqual(0, host.Net.Skeletons.Count);

                foreach (var peer in new[] { host, client })
                {
                    Assert.IsNotNull(peer.Bootstrap.Player, $"{peer} got no offline player back");
                    Assert.AreEqual(1, peer.Bootstrap.Skeletons.Count, $"{peer} got no offline skeleton back");
                    Assert.AreEqual(1, OfflineSkeletonsIn(peer), $"{peer}: offline skeletons in its scene");
                    var back = peer.Bootstrap.Skeletons[0];
                    Assert.IsTrue(back != null);
                    Assert.AreEqual(peer.Scene, back.scene, $"{peer}: the skeleton came back in another scene");
                    Assert.AreEqual("Skeleton", back.name);
                    Assert.IsNotNull(back.GetComponent<SkeletonBrain>());
                    Assert.AreEqual(Faction.Undead, back.GetComponent<Health>().Faction);
                    Assert.IsFalse(back.GetComponent<ActiveRagdoll>().IsPuppet, $"{peer}: the offline skeleton is a puppet");
                    Assert.That(HorizontalDistance(back.transform.position, SandboxBootstrap.SkeletonSpawns[0]), Is.LessThan(0.5f), $"{peer}: the skeleton is not back at its spawn point");
                    Assert.AreEqual(Faction.Players, peer.Bootstrap.Player.GetComponent<Health>().Faction);
                    Assert.AreEqual(SandboxBootstrap.PlayerRespawnDelay, peer.Bootstrap.Player.GetComponent<Health>().RespawnDelay);
                }
                Assert.AreEqual(2, logs.Count, "one 'offline again' line per peer");
                foreach (var line in logs) Assert.That(line, Does.Contain(" dummy=1 skeletons=1"), "the log line the smoke test reads");

                // On the host (the arena Unity simulates) it is the game's skeleton again: it stands, and thinks.
                var hostBack = host.Bootstrap.Skeletons[0];
                var brain = hostBack.GetComponent<SkeletonBrain>();
                var body = hostBack.GetComponent<ActiveRagdoll>();
                yield return Run(2f);
                Assert.That(body.Pelvis.position.y, Is.EqualTo(body.StandHeight).Within(0.06f), "the offline skeleton that came back does not stand");
                Assert.AreEqual(SkeletonPhase.Idle, brain.Phase);
                Assert.AreEqual(1, Object.FindObjectsByType<SkeletonBrain>().Length, "only the host's offline skeleton is switched on");
                Debug.Log($"[TEST] coop skeleton back offline: {string.Join(" | ", logs)}");
                LogErrorsSeen("coop skeleton back offline");
                Assert.IsEmpty(_errors, "errors were logged");
            }
            finally { Application.logMessageReceived -= OnLine; }
        }

        // The tests below are named so that they run after every older co-op test: those keep
        // the order, and so the neighbours, they have always had.

        /// <summary>The "left out" lines an arena logs for skeletons it found no place for.</summary>
        sealed class LeftOutLines : System.IDisposable
        {
            public readonly List<string> Lines = new List<string>();
            public LeftOutLines() => Application.logMessageReceived += OnLine;
            public void Dispose() => Application.logMessageReceived -= OnLine;
            void OnLine(string message, string stackTrace, LogType type)
            {
                if (message.StartsWith("[Phazeless] skeleton ") && message.Contains(" left out")) Lines.Add(message);
            }
        }

        [UnityTest]
        public IEnumerator Coop_WithSkeletons_ACountChangedDuringTheSession_MakesNoOfflineSkeleton_AndCountsOnceItIsOver()
        {
            var logs = new List<string>();
            void OnLine(string message, string stackTrace, LogType type) { if (message.Contains("offline again")) logs.Add(message); }
            Application.logMessageReceived += OnLine;
            try
            {
                var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
                var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
                SetSkeletons(host, 1);
                SetSkeletons(client, 1);
                yield return StartHost(host);
                yield return Join(host, client);
                yield return null;
                var netSkeleton = SkeletonOf(host);
                Assert.IsNotNull(netSkeleton);
                Assert.IsTrue(host.Bootstrap.SkeletonsOut, "the host's arena does not know its offline skeletons are out");
                Assert.IsTrue(client.Bootstrap.SkeletonsOut, "the client's arena does not know its offline skeletons are out");

                // What the co-op panel or a script may do at any time: ask the arena for another number.
                host.Bootstrap.SetSkeletonCount(3);
                client.Bootstrap.SetSkeletonCount(2);
                host.Bootstrap.CreateSkeletons();
                client.Bootstrap.CreateSkeletons();
                yield return Run(1f);
                foreach (var peer in new[] { host, client })
                {
                    Assert.AreEqual(0, peer.Bootstrap.Skeletons.Count, $"{peer}: offline skeletons were made in the middle of a session");
                    Assert.AreEqual(0, OfflineSkeletonsIn(peer), $"{peer}: offline skeletons are in its scene in the middle of a session");
                    Assert.AreEqual(4, peer.Session.Characters.Count, $"{peer}: two players, the dummy and the session's one skeleton");
                }
                Assert.AreEqual(3, host.Bootstrap.SkeletonCount, "the number asked for was not kept");
                Assert.AreEqual(2, client.Bootstrap.SkeletonCount);
                Assert.AreEqual(1, Object.FindObjectsByType<SkeletonBrain>().Length, "exactly the session's one skeleton thinks");
                Assert.AreEqual(1, host.Net.Skeletons.Count, "the session's skeletons changed");
                Assert.AreSame(netSkeleton, host.Net.Skeletons[0]);
                Assert.IsTrue(netSkeleton != null && netSkeleton.Health.Current == netSkeleton.Health.MaxHealth);

                // The session ends: each arena has the number it was asked for last.
                host.Net.Disconnect();
                yield return WaitUntil(() => host.Net.Session == null && client.Net.Session == null, 10f, "the session to end on both peers");
                SwitchOffOfflineCharacters(client); // its physics world is not stepped (see the class comment)
                SwitchOffOfflineSkeletonsIfUnstepped(client);
                yield return null;
                foreach (var (peer, count) in new[] { (host, 3), (client, 2) })
                {
                    Assert.IsFalse(peer.Bootstrap.SkeletonsOut, $"{peer}: offline again, and its skeletons are still out");
                    Assert.AreEqual(count, peer.Bootstrap.Skeletons.Count, $"{peer}: offline skeletons after the session");
                    Assert.AreEqual(count, OfflineSkeletonsIn(peer), $"{peer}: offline skeletons in its scene");
                    for (int i = 0; i < count; i++)
                    {
                        var back = peer.Bootstrap.Skeletons[i];
                        Assert.IsNotNull(back.GetComponent<SkeletonBrain>());
                        Assert.That(HorizontalDistance(back.transform.position, SandboxBootstrap.SkeletonSpawns[i]), Is.LessThan(4.1f), $"{peer}: skeleton {i + 1} is nowhere near its spawn point");
                    }
                }
                Assert.AreEqual(2, logs.Count, "one 'offline again' line per peer");
                Assert.That(logs.FindAll(l => l.Contains("skeletons=3")).Count, Is.EqualTo(1), string.Join(" | ", logs));
                Assert.That(logs.FindAll(l => l.Contains("skeletons=2")).Count, Is.EqualTo(1), string.Join(" | ", logs));

                // Offline it is at once again; and the host's three stand and think.
                yield return Run(2f);
                Assert.AreEqual(3, Object.FindObjectsByType<SkeletonBrain>().Length, "the host's three offline skeletons (the client's are switched off)");
                foreach (var back in host.Bootstrap.Skeletons)
                {
                    var body = back.GetComponent<ActiveRagdoll>();
                    Assert.That(body.Pelvis.position.y, Is.EqualTo(body.StandHeight).Within(0.08f), $"{back.name} does not stand");
                    Assert.AreEqual(SkeletonPhase.Idle, back.GetComponent<SkeletonBrain>().Phase);
                }
                host.Bootstrap.SetSkeletonCount(1);
                Assert.AreEqual(1, host.Bootstrap.Skeletons.Count, "offline again, a new number does not count at once");
                Debug.Log($"[TEST] coop skeleton count changed in a session: {string.Join(" | ", logs)}");
                LogErrorsSeen("coop skeleton count changed in a session");
                Assert.IsEmpty(_errors, "errors were logged");
            }
            finally { Application.logMessageReceived -= OnLine; }
        }

        [UnityTest]
        public IEnumerator Coop_WithSkeletons_OneWithNoPlaceToStand_IsNotSpawnedInTheSession()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            // A plate at head height over everything within 4 m of the first spawn point (4, 8)
            // but for (4, 4): free, and 5.7 m from where the host's player appears.
            var plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.name = "Plate";
            plate.transform.position = new Vector3(4f, 1.45f, 8.6f);
            plate.transform.localScale = new Vector3(9.2f, 0.3f, 8f);
            SceneManager.MoveGameObjectToScene(plate, host.Scene);
            Physics.SyncTransforms();
            Assert.IsFalse(host.Bootstrap.IsFree(SandboxBootstrap.SkeletonSpawns[0]), "the spawn point is not taken: this test does not test what it is for");
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());

            using var leftOut = new LeftOutLines();
            host.Bootstrap.SetSkeletonCount(2);
            Assert.AreEqual(1, host.Bootstrap.Skeletons.Count, "offline: the first skeleton has no place to stand, the second has");
            Assert.AreEqual(1, leftOut.Lines.Count, "offline: one line in the log for the skeleton that was left out");
            yield return Run(0.5f);

            yield return StartHost(host);
            yield return null;
            Assert.AreEqual(2, leftOut.Lines.Count, "the session: one line in the log for the skeleton that was left out");
            foreach (var line in leftOut.Lines) StringAssert.Contains("skeleton 1 left out", line);
            Assert.AreEqual(1, host.Net.Skeletons.Count, "the session has a skeleton for which there is no place, or lacks the one for which there is");
            Assert.AreEqual(3, host.Session.Characters.Count, "host: its player, the dummy and one skeleton");
            var skeleton = host.Net.Skeletons[0];
            var feet = skeleton.Ragdoll.Pelvis.position;
            Assert.AreEqual(1, skeleton.Info.Slot, "the skeleton that was spawned is not the second one");
            Assert.AreEqual(host.Bootstrap.SkeletonSeed(1), skeleton.Brain.Seed);
            Assert.That(HorizontalDistance(feet, SandboxBootstrap.SkeletonSpawns[1]), Is.LessThan(4.1f), "the second skeleton is nowhere near its spawn point");
            Assert.That(HorizontalDistance(feet, Vector3.zero), Is.GreaterThan(SandboxBootstrap.SkeletonKeepOut - 0.1f), "the skeleton is nearer to the middle than a skeleton is put");

            yield return Join(host, client);
            yield return Run(1.5f);
            Assert.AreEqual(4, client.Session.Characters.Count, "client: two players, the dummy and one skeleton");
            Assert.AreEqual(1, Object.FindObjectsByType<SkeletonBrain>().Length);
            Assert.AreEqual(SkeletonPhase.Idle, skeleton.Brain.Phase, "the skeleton found somebody in its range");
            Assert.AreEqual(100f, host.Session.LocalPlayer.Health.Current, "the host's player was hurt");
            Assert.AreEqual(2, leftOut.Lines.Count);
            Debug.Log($"[TEST] coop skeleton with no place to stand: {string.Join(" | ", leftOut.Lines)}; the other stands at ({N(feet.x, "F2")}, {N(feet.z, "F2")})");
            LogErrorsSeen("coop skeleton with no place to stand");
            Assert.IsEmpty(_errors, "errors were logged");
        }

        [UnityTest]
        public IEnumerator Coop_WithSkeletons_OneWithOtherHealth_IsKilledByTheHostsPlayer_AndGetsUpAgain_AsTheClientSeesIt()
        {
            const float health = 45f, respawn = 3f;
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            host.Bootstrap.SkeletonHealth = health;
            host.Bootstrap.SkeletonRespawnDelay = respawn;
            SetSkeletons(host, 1);
            Assert.AreEqual(health, host.Bootstrap.Skeletons[0].GetComponent<Health>().MaxHealth, "the offline skeleton's health");
            yield return StartHost(host);
            yield return Join(host, client);
            yield return null;

            var skeleton = SkeletonOf(host);
            skeleton.Brain.Mind = SkeletonMind.Scripted; // it stands still enough to be cut down blow by blow
            var shown = On(client, skeleton);
            Assert.AreEqual(health, skeleton.Health.MaxHealth, "the networked skeleton's health on the host");
            Assert.AreEqual(health, skeleton.Health.Current);
            Assert.AreEqual(respawn, skeleton.Health.RespawnDelay);
            yield return WaitUntil(() => shown.Health.MaxHealth == health && shown.Health.Current == health, 3f,
                $"the skeleton's health to reach the client (it has {shown.Health.Current} of {shown.Health.MaxHealth})");
            Assert.IsFalse(shown.Health.IsDead);

            int hostDied = 0, hostRevived = 0, clientDied = 0, clientRevived = 0;
            double diedAt = -1, revivedAt = -1;
            var hostDamage = new List<float>();
            var clientDamage = new List<float>();
            skeleton.Health.Died += () => { hostDied++; diedAt = Time.timeAsDouble; };
            skeleton.Health.Revived += () => { hostRevived++; revivedAt = Time.timeAsDouble; };
            shown.Health.Died += () => clientDied++;
            shown.Health.Revived += () => clientRevived++;
            skeleton.Health.Damaged += (hit, final) => hostDamage.Add(final);
            shown.Health.Damaged += (hit, final) => clientDamage.Add(final);
            int bladeBlows = 0;
            var hunter = host.Session.LocalPlayer;
            hunter.SwordArm.Sword.Hit += (hit, target, final) => { if (target == skeleton.Health) bladeBlows++; };

            // The host's player goes for it with nothing but intents (the hunt script), until it is dead.
            float lowestShownHealth = health;
            double began = Time.timeAsDouble;
            yield return RunUntil(() => skeleton.Health.IsDead, 120f, () =>
            {
                var at = skeleton.Ragdoll.Pelvis.position;
                hunter.Bot.Script = new BotScript { Hunt = true, Target = new Vector2(at.x, at.z) };
                lowestShownHealth = Mathf.Min(lowestShownHealth, shown.Health.Current);
            });
            hunter.Bot.Script = new BotScript();
            Assert.IsTrue(skeleton.Health.IsDead, $"the host's player did not kill the skeleton in two minutes (it has {skeleton.Health.Current})");
            double killedAfter = Time.timeAsDouble - began;
            Assert.AreEqual(bladeBlows, hostDamage.Count, "the skeleton took damage that was not a blow of the host's blade");
            float lost = 0f;
            foreach (float d in hostDamage) lost += d;
            Assert.That(lost, Is.GreaterThanOrEqualTo(health - 1e-3f));
            Assert.That(hostDamage.Count, Is.GreaterThanOrEqualTo(2), "one blow killed a skeleton with 45 health: the health on the host is not what was asked for");

            // The client: the same blows, then dead, at nothing, on the ground.
            yield return WaitUntil(() => shown.Health.IsDead && clientDamage.Count == hostDamage.Count, 5f,
                $"the death to reach the client (dead {shown.Health.IsDead}, blows {clientDamage.Count} of {hostDamage.Count})");
            for (int i = 0; i < hostDamage.Count; i++) Assert.AreEqual(hostDamage[i], clientDamage[i], $"the damage of blow {i} on the client");
            Assert.AreEqual(0f, shown.Health.Current, "a dead skeleton's health on the client");
            Assert.AreEqual(health, shown.Health.MaxHealth);
            Assert.AreEqual(1, clientDied, "Died on the client");
            Assert.AreEqual(1, hostDied);
            float lowestShown = float.MaxValue, lowestReal = float.MaxValue;
            bool shownLimp = false;
            yield return RunUntil(() => hostRevived > 0, respawn + 3f, () =>
            {
                if (hostRevived > 0) return;
                lowestReal = Mathf.Min(lowestReal, skeleton.Ragdoll.Pelvis.position.y);
                lowestShown = Mathf.Min(lowestShown, shown.Ragdoll.Pelvis.transform.position.y);
                shownLimp |= shown.Ragdoll.IsLimp;
            });
            Assert.AreEqual(1, hostRevived, "the dead skeleton did not get up on the host");
            Assert.That(revivedAt - diedAt, Is.InRange(respawn - 0.05, respawn + 0.75), "how long the skeleton was down");
            Assert.That(lowestReal, Is.LessThan(0.6f), "the dead skeleton did not fall on the host");
            Assert.That(lowestShown, Is.LessThan(0.6f), "the dead skeleton did not fall on the client");
            Assert.IsTrue(shownLimp, "the dead skeleton was never limp on the client");

            // Up again: alive, at its full (other) health and on its feet, on both.
            yield return WaitUntil(() => !shown.Health.IsDead && shown.Health.Current == health, 5f,
                $"the revival to reach the client (dead {shown.Health.IsDead}, health {shown.Health.Current})");
            Assert.AreEqual(1, clientRevived, "Revived on the client");
            Assert.AreEqual(health, skeleton.Health.Current, "the revived skeleton's health on the host");
            Assert.AreEqual(health, shown.Health.MaxHealth);
            double shownUpAt = -1;
            yield return RunUntil(() => shownUpAt >= 0, 8f, () =>
            {
                if (!shown.Ragdoll.IsLimp && !skeleton.Ragdoll.IsLimp && shown.Ragdoll.Pelvis.transform.position.y > 0.85f && skeleton.Ragdoll.Pelvis.position.y > 0.85f)
                    shownUpAt = Time.timeAsDouble;
            });
            Debug.Log($"[TEST] coop skeleton with {N(health, "F0")} health: killed by the host's player in {N(killedAfter, "F2")} s with {hostDamage.Count} blow(s) ({string.Join(", ", hostDamage.ConvertAll(d => N(d, "F1")))}), " +
                      $"the client saw its health go down to {N(lowestShownHealth, "F1")} and then 0; down for {N(revivedAt - diedAt, "F2")} s (pelvis down to {N(lowestReal, "F2")} m on the host, {N(lowestShown, "F2")} m on the client); " +
                      $"on its feet on both {N(shownUpAt - revivedAt, "F2")} s after the revival, health {N(skeleton.Health.Current, "F1")} / {N(shown.Health.Current, "F1")}");
            Assert.That(shownUpAt, Is.GreaterThanOrEqualTo(0), "the revived skeleton did not get on its feet on the host and the client");
            Assert.That(lowestShownHealth, Is.LessThan(health), "the client never saw the skeleton's health go down");
            // Where it is, once it has stopped getting up (the client shows it 0.1 s late: a body
            // that is still picking up speed is not yet where the host has it).
            float still = 0f;
            yield return RunUntil(() => still >= 0.3f, 8f, () =>
                still = !skeleton.Health.IsDead && !skeleton.Ragdoll.IsLimp && !shown.Ragdoll.IsLimp &&
                        skeleton.Ragdoll.Pelvis.linearVelocity.magnitude < 0.2f ? still + Time.deltaTime : 0f);
            Assert.That(still, Is.GreaterThanOrEqualTo(0.3f), "the revived skeleton never stood still");
            AssertShownWhereItIs(skeleton, shown, "the revived skeleton is somewhere else on the client");
            Assert.AreEqual(1, clientDied);
            Assert.AreEqual(1, clientRevived);
            AssertClientWorldIsPuppets(host, client);
            LogErrorsSeen("coop skeleton with other health");
            Assert.IsEmpty(_errors, "errors were logged");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_WithSkeletons_AClientsPlayerKnockedDown_IsLeftItsTimeOnItsFeet_BeforeTheNextBlow()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            SetSkeletons(host, 1);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return null;
            var skeleton = SkeletonOf(host);
            var mine = client.Session.LocalPlayer;
            var mineOnHost = On(host, mine);
            var brain = skeleton.Brain;

            var blows = new List<string>();
            brain.ShoveSpeed = 0f;
            int knockdowns = 0, deaths = 0, limpFramesOnTheClient = 0, attacks = 0, attacksOnTheDowned = 0;
            bool wasLimp = false, attackedSinceItGotUp = false;
            double offTheGroundAt = -1, onItsFeetAt = -1;
            float longestFrame = 0f;
            var afterGettingUp = new List<double>();
            // From the moment the body is on its feet as the brain counts it (not limp, and
            // its strength back) to the beginning of the skeleton's next attack.
            var attackAfterOnItsFeet = new List<double>();
            mineOnHost.Health.Died += () => deaths++;
            skeleton.SwordArm.Sword.Hit += (hit, target, final) =>
            {
                blows.Add($"{hit.Part} {N(final, "F1")}");
                if (target != mineOnHost.Health || offTheGroundAt < 0) return;
                afterGettingUp.Add(Time.timeAsDouble - offTheGroundAt);
                offTheGroundAt = -1;
            };
            void Watch()
            {
                bool limp = mineOnHost.Ragdoll.IsLimp;
                if (limp && !wasLimp) knockdowns++;
                if (!limp && wasLimp) offTheGroundAt = Time.timeAsDouble;
                wasLimp = limp;
                longestFrame = Mathf.Max(longestFrame, Time.deltaTime);
                if (limp || mineOnHost.Health.IsDead)
                {
                    onItsFeetAt = -1;
                    attackedSinceItGotUp = false;
                }
                else if (onItsFeetAt < 0 && knockdowns > 0 && mineOnHost.Ragdoll.Strength >= 0.7f) onItsFeetAt = Time.timeAsDouble;
                if (mine.Ragdoll.IsLimp) limpFramesOnTheClient++;
                if (brain.AttacksStarted > attacks)
                {
                    attacks = brain.AttacksStarted;
                    if (limp) attacksOnTheDowned++;
                    else if (onItsFeetAt >= 0 && !attackedSinceItGotUp)
                    {
                        attackAfterOnItsFeet.Add(Time.timeAsDouble - onItsFeetAt);
                        attackedSinceItGotUp = true; // the first attack after each time it got up
                    }
                }
            }

            // The client's player walks north past the skeleton's place and stands, looking north:
            // the skeleton comes at it from the east, at its right side, and its cut lands on the
            // chest (face to face the left arm is in the way). A blow on the chest knocks a player down.
            yield return WalkPlayerTo(mine, mineOnHost, new Vector3(-1.2f, 0f, 8f), 0.5f, 20f, Watch);
            yield return RunUntil(() => afterGettingUp.Count >= 3, 90f, Watch);
            yield return WaitUntil(() => mine.Health.Current == mineOnHost.Health.Current && mine.Health.IsDead == mineOnHost.Health.IsDead, 5f, "the client's own health to be the host's");
            Debug.Log($"[TEST] coop knockdown: the client's player was on the ground {knockdowns} time(s) ({deaths} of them dead), limp on the client for {limpFramesOnTheClient} frame(s); " +
                      $"from the moment it began to get up to the next blow: {string.Join(", ", afterGettingUp.ConvertAll(g => N(g, "F2")))} s (GetUpGrace {N(brain.GetUpGrace, "F2")} + wind-up {N(brain.WindUp, "F2")}); " +
                      $"from the moment it was on its feet to the beginning of the next attack: {string.Join(", ", attackAfterOnItsFeet.ConvertAll(g => N(g, "F3")))} s (GetUpGrace alone; longest frame {N(longestFrame, "F3")} s); " +
                      $"{attacksOnTheDowned} attack(s) begun on it while it lay there; blows: {string.Join(", ", blows)}");
            Assert.That(afterGettingUp.Count, Is.GreaterThanOrEqualTo(3), "the client's player was not put on the ground and hit again three times in 90 s: this test no longer tests what it is for");
            Assert.That(knockdowns - deaths, Is.GreaterThanOrEqualTo(1), "no blow knocked the client's player down without killing it: this test no longer tests what it is for");
            foreach (double gap in afterGettingUp)
                Assert.That(gap, Is.GreaterThan(brain.GetUpGrace + brain.WindUp), "a player who had just got up was hit before the time the skeleton is to leave it");
            // The whole of the grace, to two frames (the brain's clock and this one are read a
            // frame apart at either end), from the moment the body was on its feet.
            Assert.That(attackAfterOnItsFeet.Count, Is.GreaterThanOrEqualTo(3), "the skeleton did not begin three attacks on a player who had got up: this test no longer tests what it is for");
            Assert.That(longestFrame, Is.LessThan(0.125f), "a frame so long that this run shows nothing");
            foreach (double gap in attackAfterOnItsFeet)
                Assert.That(gap, Is.GreaterThan(brain.GetUpGrace - 2f * longestFrame), "the skeleton began an attack on a player who had not had its time on its feet");
            Assert.AreEqual(0, attacksOnTheDowned, "the skeleton began an attack on a player who lay on the ground");
            Assert.That(limpFramesOnTheClient, Is.GreaterThan(0), "the client never saw its own player on the ground");
            LogErrorsSeen("coop knockdown");
            Assert.IsEmpty(_errors, "errors were logged");
        }

        [UnityTest]
        public IEnumerator Coop_WithSkeletons_TheShoveOfTheHostsSkeleton_ThrowsAClientsPlayerDown_AsTheClientSeesIt_AndDoesNoDamage()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            SetSkeletons(host, 1);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return null;
            var skeleton = SkeletonOf(host);
            var mine = client.Session.LocalPlayer;
            var mineOnHost = On(host, mine);
            var brain = skeleton.Brain;
            // The way of the shove over the network, not when a skeleton shoves (that is what
            // the tests on the bare floor are for): this one never attacks, counts a player at
            // its usual distance as on top of it, and every shove of its is the hard one.
            brain.AttackRange = 0f;
            brain.Tuning.StrikeAt = float.PositiveInfinity; // the same for the Tactical mind, which does not look at AttackRange
            brain.TooClose = 2.5f;
            brain.ShoveRange = 3.5f; // further than TooClose: it gives ground up to that
            brain.CrowdedPatience = 0.2f;
            brain.ShovePatience = 0.3f;
            // (A skeleton has no shove unless it is given one: both speeds are set here.)
            brain.ShoveSpeed = 7f;
            brain.HardShoveSpeed = 7f;

            int damagedOnTheHost = 0, damagedOnTheClient = 0, blows = 0, limpOnTheHost = 0, limpOnTheClient = 0;
            float lowestStrength = 1f, furthest = 0f;
            mineOnHost.Health.Damaged += (hit, final) => damagedOnTheHost++;
            mine.Health.Damaged += (hit, final) => damagedOnTheClient++;
            skeleton.SwordArm.Sword.Hit += (hit, target, final) => blows++;
            Vector3 stoodAt = Vector3.zero;
            void Watch()
            {
                if (mineOnHost.Ragdoll.IsLimp) limpOnTheHost++;
                if (mine.Ragdoll.IsLimp) limpOnTheClient++;
                lowestStrength = Mathf.Min(lowestStrength, mineOnHost.Ragdoll.Strength);
                if (brain.Shoves > 0) furthest = Mathf.Max(furthest, Vector3.Distance(mineOnHost.Ragdoll.Pelvis.position, stoodAt));
                else stoodAt = mineOnHost.Ragdoll.Pelvis.position;
            }

            yield return WalkPlayerTo(mine, mineOnHost, new Vector3(-1.2f, 0f, 8f), 0.5f, 20f, Watch);
            yield return RunUntil(() => brain.Shoves >= 1 && limpOnTheClient > 0, 30f, Watch);
            int shoves = brain.Shoves;
            Assert.That(shoves, Is.GreaterThanOrEqualTo(1), "the host's skeleton did not shove the client's player in 30 s " +
                        $"(target {(brain.Target != null ? brain.Target.name : "none")}, phase {brain.Phase}, crowded {brain.Crowded}, " +
                        $"{N(Vector3.Distance(skeleton.Ragdoll.Pelvis.position, mineOnHost.Ragdoll.Pelvis.position))} m apart, the player a puppet on the host: {mineOnHost.Ragdoll.IsPuppet})");
            // No more of them: the player is to get up and stand, to be compared.
            brain.ShoveSpeed = 0f;
            float still = 0f;
            yield return RunUntil(() => still >= 0.3f, 15f, () =>
            {
                Watch();
                still = !mineOnHost.Ragdoll.IsLimp && !mine.Ragdoll.IsLimp &&
                        mineOnHost.Ragdoll.Pelvis.linearVelocity.magnitude < 0.2f ? still + Time.deltaTime : 0f;
            });
            Debug.Log($"[TEST] coop shove: the host's skeleton shoved the client's player {shoves} time(s); the player was limp for {limpOnTheHost} frame(s) on the host and {limpOnTheClient} on the client, " +
                      $"its strength went down to {N(lowestStrength)}, it was thrown {N(furthest)} m; health {N(mineOnHost.Health.Current, "F1")} on the host, {N(mine.Health.Current, "F1")} on the client; " +
                      $"damage events {damagedOnTheHost} / {damagedOnTheClient}, blade blows {blows}, attacks begun {brain.AttacksStarted}; " +
                      $"afterwards {N(Vector3.Distance(mineOnHost.Ragdoll.Pelvis.position, mine.Ragdoll.Pelvis.transform.position), "F3")} m apart on the two");
            Assert.That(limpOnTheHost, Is.GreaterThan(0), "the shove did not throw the client's player down on the host");
            Assert.That(limpOnTheClient, Is.GreaterThan(0), "the client never saw its own player thrown down");
            Assert.That(furthest, Is.GreaterThan(0.3f), "the shove did not move the client's player");
            Assert.That(still, Is.GreaterThanOrEqualTo(0.3f), "the client's player did not get up and stand again on the host and the client");
            Assert.AreEqual(0, blows, "the skeleton's blade hit something: this test is to show the shove alone");
            Assert.AreEqual(0, damagedOnTheHost, "the shove did damage on the host");
            Assert.AreEqual(0, damagedOnTheClient, "the client saw damage from a shove");
            Assert.AreEqual(mineOnHost.Health.MaxHealth, mineOnHost.Health.Current, "the shoved player's health on the host");
            Assert.AreEqual(mine.Health.MaxHealth, mine.Health.Current, "the shoved player's health on the client");
            AssertShownWhereItIs(mineOnHost, mine, "the shoved player is somewhere else on the client");
            LogErrorsSeen("coop shove");
            Assert.IsEmpty(_errors, "errors were logged");
        }
    }
}
