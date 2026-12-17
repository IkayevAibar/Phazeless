using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The run in co-op (RunRules on the host, phz.run to the clients): down, raised, a raise
    /// stopped, everybody down, a new run for everybody, and who comes and goes meanwhile.
    /// </summary>
    public partial class DungeonCoopPlayModeTests
    {
        /// <summary>What a scripted player does: walk up to a point (within <see cref="Steer.Near"/>) and hold the raise key or not.</summary>
        sealed class Steer
        {
            public System.Func<Vector3?> Towards = () => null;
            public bool Raise;
            public float Near = 1.0f;

            public System.Func<GameObject, System.Func<float, CharacterIntent>> Make() => body => dt =>
            {
                var intent = new CharacterIntent();
                var at = Towards();
                if (at.HasValue && body != null)
                {
                    var self = body.GetComponent<ActiveRagdoll>().Pelvis.position;
                    var to = at.Value - self;
                    to.y = 0f;
                    if (to.magnitude > Near) intent.Move = new Vector2(to.x, to.z).normalized * 0.7f;
                    intent.HasAim = true;
                    intent.AimPoint = new Vector3(at.Value.x, self.y, at.Value.z);
                }
                intent.Raise = Raise;
                return intent;
            };
        }

        static RunRules RulesOf(Peer peer) => peer.Bootstrap.Rules;
        static RunScreen ScreenOf(Peer peer) => peer.Bootstrap.GetComponent<RunScreen>();
        static float Apart(NetCharacter a, NetCharacter b) => Flat(a.Ragdoll.Pelvis.position, b.Ragdoll.Pelvis.position);

        IEnumerator HostAndClient(Steer hostSteer, Steer clientSteer, System.Action<Peer, Peer> made)
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, hostSteer != null ? hostSteer.Make() : null);
            Drive(client, clientSteer != null ? clientSteer.Make() : null);
            yield return StartHost(host);
            yield return Join(host, client);
            RulesOf(host).LoseDelay = 0.5f;
            yield return RunFor(1f);
            made(host, client);
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Run_APlayerWithoutHealth_IsDown_NotDead_AFriendRaisesIt_WithPartOfItsHealth_KeepingWhatItHad()
        {
            var steer = new Steer();
            Peer host = null, client = null;
            yield return HostAndClient(steer, null, (h, c) => { host = h; client = c; });
            var down = OnHost(host, client);
            var raiser = host.Session.LocalPlayer;
            down.SwordArm.Want(Loadout.Mace); // something it holds, to keep
            yield return RunFor(1.5f);
            Assert.AreEqual(Loadout.Mace, down.SwordArm.Loadout);
            KillOnHost(down);
            yield return RunFor(1f);
            var mineOnClient = client.Session.LocalPlayer;
            Assert.IsTrue(mineOnClient.Health.IsDead, "the client does not see its player down");
            Assert.AreEqual(RunPhase.Playing, RulesOf(host).Phase, "one player down ended the run");
            Assert.AreEqual(1, RulesOf(host).Record.Players[down.Info.Slot].Downs);
            yield return RunUntil(() => RulesOf(client).Record.Players[down.Info.Slot].Downs == 1, 3f);
            Assert.AreEqual(1, RulesOf(client).Record.Players[down.Info.Slot].Downs, "the client was not told");
            Assert.IsTrue(RulesOf(client).Coop);
            // Nobody gets up by themselves.
            yield return RunFor(7f);
            Assert.IsTrue(down.Health.IsDead, "a player who was down got up by itself");

            // The host's player walks up and holds the key.
            steer.Towards = () => down.Ragdoll.Pelvis.position;
            yield return RunUntil(() => Apart(raiser, down) < 1.25f, 10f);
            Assert.That(Apart(raiser, down), Is.LessThan(RunDefaults.RaiseRadius), "the raiser did not get there");
            steer.Raise = true;
            double began = Time.timeAsDouble;
            bool clientSawIt = false;
            yield return RunUntil(() => !down.Health.IsDead, 8f, () =>
            {
                foreach (var r in RulesOf(client).Raises) if (r.DownSlot == down.Info.Slot && r.RaiserSlot == raiser.Info.Slot && r.Progress > 0.2f) clientSawIt = true;
            });
            double took = Time.timeAsDouble - began;
            steer.Raise = false;
            Debug.Log($"[TEST] raise took {N(took)} s; up with {N(down.Health.Current)} of {N(down.Health.MaxHealth)}");
            Assert.IsFalse(down.Health.IsDead, "the raise did not raise");
            Assert.That(took, Is.InRange(RunDefaults.RaiseSeconds - 0.2, RunDefaults.RaiseSeconds + 0.6), "how long a raise takes");
            Assert.AreEqual(down.Health.MaxHealth * RunDefaults.RaiseHealthFraction, down.Health.Current, 0.5f, "the health one gets up with");
            Assert.IsTrue(clientSawIt, "the client was not shown the raise going on");
            Assert.AreEqual(Loadout.Mace, down.SwordArm.Loadout, "the raised player lost what it held");
            Assert.AreEqual(1, RulesOf(host).Record.Players[raiser.Info.Slot].Raises);
            yield return RunUntil(() => !mineOnClient.Health.IsDead && RulesOf(client).Record.Players[raiser.Info.Slot].Raises == 1, 3f);
            Assert.IsFalse(mineOnClient.Health.IsDead, "the client does not see its player up");
            Assert.AreEqual(down.Health.Current, mineOnClient.Health.Current, 0.01f);
            yield return RunFor(3f);
            Assert.That(down.Ragdoll.Pelvis.position.y, Is.InRange(0.7f, 1.2f), "the raised player does not stand");
            AssertNoErrors("raise");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Run_ARaise_IsStoppedByABlowOnTheRaiser_AndByWalkingAway_AndBeginsAgainFromNothing()
        {
            var steer = new Steer();
            Peer host = null, client = null;
            yield return HostAndClient(steer, null, (h, c) => { host = h; client = c; });
            var down = OnHost(host, client);
            var raiser = host.Session.LocalPlayer;
            KillOnHost(down);
            steer.Towards = () => down.Ragdoll.Pelvis.position;
            yield return RunUntil(() => Apart(raiser, down) < 1.25f, 10f);
            var rules = RulesOf(host);

            // A blow on the raiser half-way: it stops, and holding on does nothing until the key is let go.
            steer.Raise = true;
            yield return RunFor(RunDefaults.RaiseSeconds * 0.6f);
            Assert.IsTrue(rules.RaiseOf(down.Health, out _, out float before), "no raise going on");
            var hit = new HitInfo { Part = BodyPartId.LowerArmL, Point = raiser.Ragdoll.Pelvis.position, Damage = 3f };
            raiser.Health.ApplyHit(in hit);
            yield return null;
            Assert.IsFalse(rules.RaiseOf(down.Health, out _, out _), "a blow did not stop the raise");
            Assert.AreEqual(1, rules.RaisesInterrupted);
            yield return RunFor(RunDefaults.RaiseSeconds);
            Assert.IsTrue(down.Health.IsDead, "the raise went on while the key was held through the blow");
            Assert.IsFalse(rules.RaiseOf(down.Health, out _, out _));
            steer.Raise = false;
            yield return RunFor(0.2f);
            steer.Raise = true;
            yield return RunFor(0.5f);
            Assert.IsTrue(rules.RaiseOf(down.Health, out _, out float again), "the key let go and held again did not begin a raise");
            Assert.That(again, Is.LessThan(before * 0.6f), "the raise went on from where it was stopped");

            // Walking away stops it too.
            var away = down.Ragdoll.Pelvis.position + (raiser.Ragdoll.Pelvis.position - down.Ragdoll.Pelvis.position).normalized * 4f;
            steer.Towards = () => away;
            yield return RunUntil(() => Apart(raiser, down) > RunDefaults.RaiseRadius + 0.2f, 6f);
            yield return null;
            Assert.IsFalse(rules.RaiseOf(down.Health, out _, out _), "walking away did not stop the raise");
            Assert.AreEqual(2, rules.RaisesInterrupted);
            yield return RunFor(RunDefaults.RaiseSeconds + 1f);
            Assert.IsTrue(down.Health.IsDead);

            // Back, and the whole time again.
            steer.Towards = () => down.Ragdoll.Pelvis.position;
            yield return RunUntil(() => Apart(raiser, down) < 1.25f, 10f);
            double began = Time.timeAsDouble;
            yield return RunUntil(() => !down.Health.IsDead, 8f);
            Debug.Log($"[TEST] after two stops the raise took {N(Time.timeAsDouble - began)} s");
            Assert.IsFalse(down.Health.IsDead);
            Assert.That(Time.timeAsDouble - began, Is.GreaterThan(RunDefaults.RaiseSeconds - 0.3), "the raise began from where it was stopped");
            Assert.AreEqual(RunPhase.Playing, rules.Phase);
            AssertNoErrors("stopped raise");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Run_EverybodyDown_EndsTheRunForAll_TheHostBeginsANewOne_NothingFoundIsKept_ThreeTimes()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 0, rooms: 3);
            host.Bootstrap.RandomSeedWhenZero = true;
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            var rules = RulesOf(host);
            rules.LoseDelay = 0.5f;
            var seeds = new System.Collections.Generic.List<int>();
            for (int run = 1; run <= 3; run++)
            {
                yield return RunFor(1f);
                Assert.AreEqual(RunPhase.Playing, rules.Phase, $"run {run}");
                Assert.AreEqual(RunPhase.Playing, RulesOf(client).Phase, $"run {run}: the client");
                seeds.Add(host.Run.Seed);
                var mine = OnHost(host, client);
                var hosts = host.Session.LocalPlayer;
                Assert.AreEqual(Loadout.Sword, mine.SwordArm.Loadout, $"run {run}: the client's player begins with what it found");
                Assert.AreEqual(Loadout.Sword, hosts.SwordArm.Loadout, $"run {run}: the host's player begins with what it found");
                Assert.AreEqual(2, Kind(host, NetCharacterKind.Player).Count, $"run {run}: players");
                Assert.AreEqual(2, Kind(client, NetCharacterKind.Player).Count, $"run {run}: players the client sees");
                Assert.AreEqual(Kind(host, NetCharacterKind.Skeleton).Count, Kind(client, NetCharacterKind.Skeleton).Count, $"run {run}: skeletons");
                Assert.AreEqual(host.Run.Layout.EnemyCount, Kind(host, NetCharacterKind.Skeleton).Count, $"run {run}: skeletons of an old run are about");
                Assert.AreEqual(0, host.Run.Items.Items.Count, $"run {run}: items of an old run");
                foreach (var p in rules.Record.Players) Assert.AreEqual(0, p.Downs + p.Kills + p.Raises, $"run {run}: numbers of an old run");
                // Both find something, then both are down.
                mine.SwordArm.Want(Loadout.Mace);
                hosts.SwordArm.Want(Loadout.Axe);
                yield return RunFor(1.5f);
                Assert.AreEqual(Loadout.Mace, mine.SwordArm.Loadout);
                KillOnHost(mine);
                yield return RunFor(1f);
                Assert.AreEqual(RunPhase.Playing, rules.Phase, $"run {run}: one down ended it");
                KillOnHost(hosts);
                yield return RunUntil(() => RulesOf(client).IsOver, 4f);
                Assert.AreEqual(RunPhase.Lost, rules.Phase, $"run {run}: everybody down did not end the run");
                Assert.AreEqual(RunPhase.Lost, RulesOf(client).Phase, $"run {run}: the client was not told the run is over");
                Assert.IsTrue(ScreenOf(client).EndShown);
                Assert.IsTrue(ScreenOf(client).WaitsForHost(), "the client does not wait for the host");
                Assert.IsFalse(ScreenOf(host).WaitsForHost());
                Assert.AreEqual(2, RulesOf(client).Record.Players[0].Downs + RulesOf(client).Record.Players[1].Downs);
                // A client's button begins nothing.
                ScreenOf(client).PressNewRun();
                yield return RunFor(0.5f);
                Assert.AreEqual(RunPhase.Lost, rules.Phase, "a client began a new run");
                uint epoch = host.Net.Epoch;
                ScreenOf(host).PressNewRun();
                yield return WaitUntil(() => client.Net.BuiltEpoch == host.Net.Epoch && host.Net.Epoch > epoch && RulesOf(client).Phase == RunPhase.Playing && AllHavePose(client) &&
                                             Kind(client, NetCharacterKind.Player).Count == 2, 20f, $"run {run + 1} to begin on the client");
                yield return RunFor(1f);
                Assert.AreEqual(1, host.Net.NewRuns - run + 1, "new runs counted");
            }
            Debug.Log($"[TEST] co-op runs, seeds {string.Join(", ", seeds)}");
            Assert.AreEqual(3, new System.Collections.Generic.HashSet<int>(seeds).Count, "a new run got an old seed");
            AssertNoErrors("co-op runs");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Run_ALateJoiner_SeesWhoIsDown_AndOneWhoJoinsOnTheEndScreen_SeesIt_ThenPlaysTheNextRun()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var a = MakePeer("A", ownPhysics: true, seed: 3);
            var b = MakePeer("B", ownPhysics: true, seed: 4);
            var c = MakePeer("C", ownPhysics: true, seed: 5);
            Drive(host, null);
            Drive(a, null);
            Drive(b, null);
            Drive(c, null);
            yield return StartHost(host);
            yield return Join(host, a);
            RulesOf(host).LoseDelay = 0.5f;
            var aOnHost = OnHost(host, a);
            KillOnHost(aOnHost);
            yield return RunFor(1f);

            // B comes while A is down.
            yield return Join(host, b);
            yield return RunFor(1f);
            var aOnB = b.Session.FindCharacter(aOnHost.NetworkObjectId);
            Assert.IsNotNull(aOnB);
            Assert.IsTrue(aOnB.Health.IsDead, "a late joiner does not see a player who is down");
            Assert.AreEqual(RunPhase.Playing, RulesOf(b).Phase);
            Assert.AreEqual(1, RulesOf(b).Record.Players[aOnHost.Info.Slot].Downs, "a late joiner was not told the run");

            // Everybody down: over. C comes on the end screen.
            KillOnHost(host.Session.LocalPlayer);
            KillOnHost(OnHost(host, b));
            yield return RunUntil(() => RulesOf(host).IsOver, 3f);
            Assert.AreEqual(RunPhase.Lost, RulesOf(host).Phase);
            yield return Join(host, c);
            yield return RunFor(1f);
            Assert.AreEqual(RunPhase.Lost, RulesOf(c).Phase, "one who joins on the end screen does not see it");
            Assert.IsTrue(ScreenOf(c).EndShown);
            Assert.IsTrue(ScreenOf(c).WaitsForHost());
            Assert.AreEqual(RunPhase.Lost, RulesOf(host).Phase, "one who joined on the end screen changed the run");
            // The host begins the next run: all four play it.
            ScreenOf(host).PressNewRun();
            yield return WaitUntil(() => RulesOf(a).Phase == RunPhase.Playing && RulesOf(b).Phase == RunPhase.Playing && RulesOf(c).Phase == RunPhase.Playing &&
                                         c.Net.BuiltEpoch == host.Net.Epoch && Kind(c, NetCharacterKind.Player).Count == 4, 20f, "the next run on every peer");
            foreach (var p in Kind(host, NetCharacterKind.Player)) Assert.IsFalse(p.Health.IsDead, "somebody is down in the new run");
            Assert.IsTrue(RulesOf(host).Record.Players[3].Present || Kind(host, NetCharacterKind.Player).Count == 4);
            AssertNoErrors("late joiners");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Run_LeavingWhileDown_AndTheRaiserLeaving_TheLastStandingLeaving_EndsTheRun()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var a = MakePeer("A", ownPhysics: true, seed: 3);
            var b = MakePeer("B", ownPhysics: true, seed: 4);
            var steer = new Steer();
            Drive(host, null);
            Drive(a, null);
            Drive(b, steer.Make());
            yield return StartHost(host);
            yield return Join(host, a);
            yield return Join(host, b);
            var rules = RulesOf(host);
            rules.LoseDelay = 0.5f;

            // A goes down and leaves: the run goes on.
            var aOnHost = OnHost(host, a);
            int aSlot = aOnHost.Info.Slot;
            KillOnHost(aOnHost);
            yield return RunFor(0.5f);
            a.Net.Disconnect();
            yield return WaitUntil(() => Kind(host, NetCharacterKind.Player).Count == 2, 10f, "the host to see A go");
            yield return RunFor(1f);
            Assert.AreEqual(RunPhase.Playing, rules.Phase, "one who was down leaving ended the run");
            Assert.IsTrue(rules.Record.Players[aSlot].Present, "one who left is no longer in the numbers");

            // The host goes down; B comes to raise it and leaves half-way: the last one standing is gone, the run is lost.
            var hosts = host.Session.LocalPlayer;
            KillOnHost(hosts);
            var bOnHost = OnHost(host, b);
            var hostShownOnB = b.Session.FindCharacter(hosts.NetworkObjectId);
            steer.Towards = () => hostShownOnB != null && hostShownOnB.Ragdoll != null ? hostShownOnB.Ragdoll.Pelvis.position : (Vector3?)null;
            yield return RunUntil(() => Apart(bOnHost, hosts) < 1.3f, 12f);
            steer.Raise = true;
            yield return RunUntil(() => rules.RaiseOf(hosts.Health, out _, out float p) && p > 0.3f, 6f);
            Assert.IsTrue(rules.RaiseOf(hosts.Health, out var raiser, out _), "B is not raising the host");
            Assert.AreEqual(bOnHost.Health, raiser);
            Assert.AreEqual(RunPhase.Playing, rules.Phase);
            b.Net.Disconnect();
            yield return WaitUntil(() => Kind(host, NetCharacterKind.Player).Count == 1, 10f, "the host to see B go");
            yield return null;
            Assert.IsFalse(rules.RaiseOf(hosts.Health, out _, out _), "the raise went on after the raiser left");
            yield return RunUntil(() => rules.IsOver, 3f);
            Assert.AreEqual(RunPhase.Lost, rules.Phase, "the last one standing left and the run went on");
            Assert.IsTrue(hosts.Health.IsDead);
            AssertNoErrors("leaving");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_Run_TheHostLeaving_TheClientPlaysOnAlone_WithItsOwnNumbers_OrOnItsEndScreen()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            RulesOf(host).LoseDelay = 0.5f;
            var mine = OnHost(host, client);
            KillOnHost(mine);
            yield return RunUntil(() => RulesOf(client).Record.Players[mine.Info.Slot].Downs == 1, 3f);

            // While playing: the client goes on alone, up, with its own numbers (its one down).
            host.Net.Disconnect();
            yield return WaitUntil(() => client.Net.Session == null && client.Bootstrap.Player != null, 15f, "the client to be offline");
            var rules = RulesOf(client);
            Assert.IsTrue(rules.Authority, "the client still follows a host that is gone");
            Assert.IsFalse(rules.Coop);
            Assert.AreEqual(RunPhase.Playing, rules.Phase);
            Assert.AreEqual(1, rules.Record.Players[0].Downs, "the client's own numbers are lost");
            Assert.IsFalse(client.Bootstrap.Player.GetComponent<Health>().IsDead, "the client is offline and down");
            SwitchOffOfflineCharacters(client);
            if (host.Bootstrap.Player != null) host.Bootstrap.Player.SetActive(false);
            SwitchOffOfflineCharacters(host);

            // On the end screen: the client keeps its end screen, and may begin a run of its own.
            yield return StartHost(host);
            yield return Join(host, client);
            RulesOf(host).LoseDelay = 0.5f;
            KillOnHost(host.Session.LocalPlayer);
            KillOnHost(OnHost(host, client));
            yield return RunUntil(() => RulesOf(client).IsOver, 4f);
            Assert.AreEqual(RunPhase.Lost, RulesOf(client).Phase);
            host.Net.Disconnect();
            yield return WaitUntil(() => client.Net.Session == null && client.Bootstrap.Player != null, 15f, "the client to be offline");
            Assert.AreEqual(RunPhase.Lost, rules.Phase, "the end screen went with the host");
            Assert.IsFalse(ScreenOf(client).WaitsForHost(), "the client waits for a host that is gone");
            ScreenOf(client).PressNewRun();
            yield return null;
            Assert.AreEqual(RunPhase.Playing, rules.Phase, "the client could not begin a run of its own");
            Assert.IsNotNull(client.Bootstrap.Player);
            SwitchOffOfflineCharacters(client);
            AssertNoErrors("host leaves");
        }
    }
}
