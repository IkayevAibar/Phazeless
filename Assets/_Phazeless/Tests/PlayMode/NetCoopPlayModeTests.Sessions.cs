using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Net;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Co-op sessions coming and going: one after another with the same objects, refused
    /// hellos, a client that vanishes with its arena, broken messages, and what a joining
    /// client shows before its first snapshot.
    /// </summary>
    public partial class NetCoopPlayModeTests
    {
        /// <summary>
        /// Steps the physics world of its own scene, which Unity does not do for a scene made
        /// with LocalPhysicsMode.Physics3D. After every other FixedUpdate, as Unity's own step.
        /// </summary>
        [DefaultExecutionOrder(10000)]
        sealed class PhysicsStepper : MonoBehaviour
        {
            void FixedUpdate() => gameObject.scene.GetPhysicsScene().Simulate(Time.fixedDeltaTime);
        }

        static Vector3 OfflinePlayerAt(Peer peer) => peer.Bootstrap.Player.GetComponent<ActiveRagdoll>().Pelvis.transform.position;

        static IEnumerator WaitJoined(Peer host, Peer client)
        {
            yield return WaitUntil(() => client.Net.State == NetSessionState.Connected && client.Session.LocalPlayer != null &&
                                         host.Session != null && client.Session.Characters.Count == host.Session.Characters.Count && AllHavePose(client),
                20f, $"{client} to be in {host}'s session with every character shown ({client.Net.StatusText}; {client.Net.LastError})");
        }

        /// <summary>
        /// A session of two that does what a session does: both players and the dummy on both
        /// peers, the client's intents walk its body on the host, the client shows what the host
        /// has, the crates are the host's to simulate and the client's to show.
        /// </summary>
        IEnumerator AssertSessionWorks(Peer host, Peer client, string round)
        {
            Assert.AreEqual(NetSessionState.Hosting, host.Net.State, round);
            Assert.AreEqual(NetSessionState.Connected, client.Net.State, round);
            Assert.AreEqual(3, host.Session.Characters.Count, round + ": characters on the host");
            Assert.AreEqual(3, client.Session.Characters.Count, round + ": characters on the client");
            AssertOfflineCharactersGone(host);
            AssertOfflineCharactersGone(client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            Assert.IsNotNull(body, round + ": the host has no body for the client's player");
            Assert.AreEqual(1, mine.Info.Slot, round);
            // Everybody stands where a session puts its first two players: nothing of an earlier
            // session was in the way when the places were given out.
            var spawns = host.Session.World.PlayerSpawns;
            Assert.That(HorizontalDistance(host.Session.LocalPlayer.Ragdoll.Pelvis.position, spawns[0]), Is.LessThan(0.3f), round + ": the host's player is not at the first spawn point");
            Assert.That(HorizontalDistance(body.Ragdoll.Pelvis.position, spawns[1]), Is.LessThan(0.3f), round + ": the client's player is not at the second spawn point");
            Assert.AreEqual(host.Scene, body.gameObject.scene, round);
            Assert.AreEqual(client.Scene, mine.gameObject.scene, round);
            Assert.AreEqual(mine.Ragdoll.Pelvis.transform, client.Camera.Target, round + ": the client's camera");
            Assert.AreEqual(host.Session.LocalPlayer.Ragdoll.Pelvis.transform, host.Camera.Target, round + ": the host's camera");
            Assert.IsNotNull(DummyOf(host), round + ": no dummy");
            for (int i = 0; i < host.Bootstrap.Crates.Count; i++)
            {
                var real = host.Bootstrap.Crates[i];
                var shown = client.Bootstrap.Crates[i];
                Assert.IsTrue(!real.isKinematic && real.detectCollisions, $"{round}: crate {i} of the host is not a simulated body");
                Assert.IsTrue(shown.isKinematic && !shown.detectCollisions, $"{round}: crate {i} of the client is not a puppet");
            }
            foreach (var c in client.Session.Characters)
            {
                Assert.IsTrue(c.Ragdoll.IsPuppet, $"{round}: {c.name} is not a puppet on the client");
                Assert.IsFalse(On(host, c).Ragdoll.IsPuppet, $"{round}: {c.name} is a puppet on the host");
            }

            Assert.IsNotNull(mine.Bot, round + ": the client's player has no bot");
            mine.Bot.Script = new BotScript { Direction = new Vector2(-1f, 0f), StartDelay = mine.Bot.Elapsed, WalkSeconds = 1.5f };
            int intents = body.IntentsReceived, poses = client.Session.PoseMessagesReceived, worlds = client.Session.WorldMessagesReceived;
            var start = body.Ragdoll.Pelvis.position;
            yield return Run(3f);
            var end = body.Ragdoll.Pelvis.position;
            Debug.Log($"[TEST] coop sessions, {round}: the client's body went {start} -> {end} on the host; {body.IntentsReceived - intents} intent packets, " +
                      $"{client.Session.PoseMessagesReceived - poses} pose and {client.Session.WorldMessagesReceived - worlds} world messages in 3 s");
            Assert.That(start.x - end.x, Is.GreaterThan(1.5f), round + ": the client's intents did not walk its body on the host");
            Assert.That(end.y, Is.EqualTo(body.Ragdoll.StandHeight).Within(0.08f), round + ": the client's body is not standing on the host");
            Assert.That(body.IntentsReceived - intents, Is.GreaterThan(100), round + ": intent packets");
            Assert.That(client.Session.PoseMessagesReceived - poses, Is.GreaterThan(150), round + ": pose messages");
            Assert.That(client.Session.WorldMessagesReceived - worlds, Is.GreaterThan(50), round + ": world messages");
            foreach (var c in host.Session.Characters)
                Assert.That(Vector3.Distance(c.Ragdoll.Pelvis.position, On(client, c).Ragdoll.Pelvis.transform.position), Is.LessThan(0.03f), $"{round}: {c.name} at rest");
            for (int i = 0; i < host.Bootstrap.Crates.Count; i++)
                Assert.That(Vector3.Distance(host.Bootstrap.Crates[i].position, client.Bootstrap.Crates[i].transform.position), Is.LessThan(0.01f), $"{round}: crate {i}");
            Assert.AreEqual(0, client.Session.MalformedMessages, round);
            Assert.AreEqual(0, host.Session.IntentsRefused, round);
        }

        // ------------------------------------------------------------------ one session after another

        [UnityTest]
        public IEnumerator Coop_AnotherSessionWithTheSameObjects_InTheFrameTheOldOneEnded_AndWithRolesSwapped_WorksLikeTheFirst()
        {
            var one = MakePeer("One", ownPhysics: false, bot: new BotScript());
            var two = MakePeer("Two", ownPhysics: true, bot: new BotScript());
            ushort port = (ushort)_nextPort++;
            one.Port = two.Port = port;

            // --- the first session
            Assert.IsTrue(one.Net.Host(port), "Host() failed: " + one.Net.LastError);
            yield return null;
            Assert.IsTrue(two.Net.Join("127.0.0.1", port), "Join() failed: " + two.Net.LastError);
            yield return WaitJoined(one, two);
            yield return AssertSessionWorks(one, two, "first session");

            // --- the host closes it, and both start again in the very frame their session ended.
            //     Round 2: the same roles, and One hosts again from inside the Stopped event of its
            //     old session, which is as early as it can be done: the old session object and its
            //     NetworkManager are certain to be still there. Round 3: the other one hosts, in
            //     its own physics world (which the test then has to step, see PhysicsStepper), and
            //     does it a little later in that frame, from here.
            for (int round = 2; round <= 3; round++)
            {
                int thisRound = round;
                var oldOne = one.Session.Manager.gameObject;
                var oldTwo = two.Session.Manager.gameObject;
                var host = round == 2 ? one : two;
                var client = round == 2 ? two : one;
                int oneEndedInFrame = -1, twoEndedInFrame = -1, hostStartedInFrame = -1, managersAtRestart = 0;
                bool hostStarted = false, clientStarted = false, oldManagerThereAtRestart = false, offlineInBetween = false;
                string hostError = null;
                Vector3 hostOfflineAt = Vector3.one * 100f;
                one.Session.Stopped += (session, reason) =>
                {
                    oneEndedInFrame = Time.frameCount;
                    if (thisRound != 2) return;
                    // SandboxNetwork has heard of it first (it subscribed first) and is offline again.
                    offlineInBetween = one.Net.Session == null && one.Net.ReturnsToOffline == 1 && one.Bootstrap.Player != null;
                    if (offlineInBetween) hostOfflineAt = OfflinePlayerAt(one);
                    oldManagerThereAtRestart = oldOne != null && session != null;
                    managersAtRestart = Object.FindObjectsByType<NetworkManager>().Length;
                    hostStarted = one.Net.Host(port);
                    hostError = one.Net.LastError;
                    hostStartedInFrame = Time.frameCount;
                };
                two.Session.Stopped += (session, reason) => twoEndedInFrame = Time.frameCount;
                Assert.AreEqual(NetSessionState.Hosting, one.Net.State, "One hosts the session that is running");
                one.Net.Disconnect();

                float deadline = Time.realtimeSinceStartup + 20f;
                while (!(hostStarted && clientStarted))
                {
                    yield return null;
                    Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), $"round {round}: the old session did not end on both peers, or {host} could not host again: {hostError}");
                    // Whatever comes back offline in the arena nobody steps must not simulate (see the class comment).
                    if (two.Net.Session == null) SwitchOffOfflineCharacters(two);

                    if (!hostStarted && round == 3 && host.Net.Session == null)
                    {
                        Assert.AreEqual(Time.frameCount, twoEndedInFrame, $"round {round}: not the frame in which {host}'s session ended");
                        offlineInBetween = host.Net.ReturnsToOffline == round - 1 && host.Bootstrap.Player != null;
                        if (offlineInBetween) hostOfflineAt = OfflinePlayerAt(host);
                        // Whether the old object is still there at this point of the frame is Unity's
                        // business (it was in fast mode and was not in real time): logged, not asserted.
                        oldManagerThereAtRestart = oldTwo != null;
                        if (Object.FindObjectsByType<PhysicsStepper>().Length == 0)
                        {
                            var stepper = new GameObject("Physics Stepper");
                            SceneManager.MoveGameObjectToScene(stepper, two.Scene);
                            stepper.AddComponent<PhysicsStepper>();
                        }
                        managersAtRestart = Object.FindObjectsByType<NetworkManager>().Length;
                        hostStarted = host.Net.Host(port);
                        hostError = host.Net.LastError;
                        hostStartedInFrame = Time.frameCount;
                        Assert.IsTrue(hostStarted, $"round {round}: {host} could not host on the same port in the frame its session ended: {hostError}");
                    }
                    // The client joins once there is a host again, also in the frame its own session ended if it can.
                    if (!clientStarted && client.Net.Session == null && hostStarted)
                    {
                        int hostEndedInFrame = host == one ? oneEndedInFrame : twoEndedInFrame;
                        Debug.Log($"[TEST] coop sessions, round {round}: {host} hosts again in frame {hostStartedInFrame}{(round == 2 ? ", from inside the Stopped event" : "")} " +
                                  $"(its session ended in frame {hostEndedInFrame}; its old NetworkManager still there: {oldManagerThereAtRestart}, {managersAtRestart} NetworkManager object(s) in all); " +
                                  $"{client} joins in frame {Time.frameCount} (its session ended in frame {(client == one ? oneEndedInFrame : twoEndedInFrame)})");
                        Assert.AreEqual(hostEndedInFrame, hostStartedInFrame, $"round {round}: {host} did not host again in the frame its session ended");
                        Assert.IsTrue(offlineInBetween, $"round {round}: {host} was not offline, with its own player back, in between");
                        // The offline player comes back at the origin if nothing is there: the session's characters must be out of the way by then.
                        Assert.That(HorizontalDistance(hostOfflineAt, Vector3.zero), Is.LessThan(0.3f), $"round {round}: {host}'s offline player came back at {hostOfflineAt}, something of the old session was still at the origin");
                        Assert.IsNotNull(client.Bootstrap.Player, $"round {round}: {client} has no offline player in between");
                        Assert.That(HorizontalDistance(OfflinePlayerAt(client), Vector3.zero), Is.LessThan(0.3f), $"round {round}: {client}'s offline player came back at {OfflinePlayerAt(client)}, something of the old session was still at the origin");
                        if (round == 2)
                        {
                            Assert.IsTrue(oldManagerThereAtRestart, "round 2: the old session and its NetworkManager were gone inside the Stopped event");
                            Assert.AreEqual(2, managersAtRestart, "round 2: NetworkManager objects when One hosted again");
                        }
                        Assert.AreEqual(NetSessionState.Hosting, host.Net.State, $"round {round}: {hostError}");
                        Assert.AreEqual(round - 1, client.Net.ReturnsToOffline);
                        Assert.IsTrue(client.Net.Join("127.0.0.1", port), $"round {round}: {client} could not join again: {client.Net.LastError}");
                        clientStarted = true;
                    }
                }
                yield return WaitJoined(host, client);
                yield return null;
                Assert.IsTrue(oldOne == null && oldTwo == null, $"round {round}: an old NetworkManager object is still there");
                Assert.AreEqual(2, Object.FindObjectsByType<NetworkManager>().Length, $"round {round}: NetworkManager objects");
                Assert.AreEqual(6, Object.FindObjectsByType<NetCharacter>().Length, $"round {round}: characters left over from the old session");
                yield return AssertSessionWorks(host, client, round == 2 ? "second session" : "third session, roles swapped");
            }
            Assert.IsTrue(two.Session.IsHost && one.Session.IsClientOnline);
            LogErrorsSeen("coop sessions");
            Assert.IsEmpty(_errors, "errors were logged while sessions came and went");
        }

        // ------------------------------------------------------------------ a broken hello

        [UnityTest]
        public IEnumerator Coop_ABrokenHello_IsRefusedWithAReason_AndTheHostIsNoWorseForIt()
        {
            LogAssert.ignoreFailingMessages = true; // Netcode logs a refusal on the refused side
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var stranger = MakePeer("Client A", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            var random = new System.Random(99);

            var cases = new (string name, System.Func<byte[], byte[]> broken, string reason)[]
            {
                ("empty", real => new byte[0], "not a Phazeless client"),
                ("cut short after the magic", real => new[] { real[0], real[1], real[2], real[3], real[4] }, "not a Phazeless client"),
                ("magic and version, no arena", real => new[] { real[0], real[1], real[2], real[3], real[4], real[5] }, "not a Phazeless client"),
                ("ten bytes of noise", real => { var b = new byte[10]; random.NextBytes(b); b[0] = (byte)(real[0] ^ 0x55); return b; }, "not a Phazeless client"),
                ("700 bytes of noise", real => { var b = new byte[700]; random.NextBytes(b); b[1] = (byte)(real[1] ^ 0x55); return b; }, "not a Phazeless client"),
                ("another protocol version", real => { var b = (byte[])real.Clone(); b[4]++; return b; }, $"Different game versions: the host speaks protocol {NetProtocol.Version}, you speak {NetProtocol.Version + 1}"),
                ("the right hello for another arena, with 64 bytes after it", real => { var b = new byte[74]; real.CopyTo(b, 0); b[6] ^= 0xFF; return b; }, "Different arenas"),
            };
            foreach (var (name, broken, reason) in cases)
            {
                Assert.IsTrue(stranger.Net.Join("127.0.0.1", host.Port), name + ": Join() failed: " + stranger.Net.LastError);
                // The hello goes out when the transport has connected: until then it can be swapped.
                var config = stranger.Session.Manager.NetworkConfig;
                var real = (byte[])config.ConnectionData.Clone();
                Assert.AreEqual(10, real.Length, "the real hello");
                var sent = broken(real);
                config.ConnectionData = sent;
                yield return WaitUntil(() => stranger.Net.Session == null, 15f, $"the client with a broken hello ({name}) to be turned away");
                Debug.Log($"[TEST] coop broken hello, {name} ({sent.Length} bytes): the client was told '{stranger.Net.LastError}'");
                Assert.That(stranger.Net.LastError, Does.Contain("The host refused").And.Contain(reason), name);
                Assert.AreEqual(0, stranger.Net.ReturnsToOffline, name + ": the refused client's arena was touched");
                Assert.IsNotNull(stranger.Bootstrap.Player, name + ": the refused client lost its offline player");
                yield return Run(0.2f);
                Assert.AreEqual(NetSessionState.Hosting, host.Net.State, name);
                Assert.AreEqual(1, host.Session.PlayerCount, name);
                Assert.AreEqual(2, host.Session.Characters.Count, name);
            }

            // Seven refusals later every place is still there: three clients get in, with the real hello.
            yield return Join(host, stranger);
            Assert.AreEqual(1, stranger.Session.LocalPlayer.Info.Slot, "the first real client did not get slot 1");
            for (int i = 0; i < 2; i++)
            {
                var more = MakePeer("Client " + (char)('B' + i), ownPhysics: true, bot: new BotScript());
                yield return Join(host, more);
                Assert.AreEqual(2 + i, more.Session.LocalPlayer.Info.Slot);
            }
            yield return Run(0.5f);
            Assert.AreEqual(4, host.Session.PlayerCount, "refused clients used up places");
            foreach (var c in host.Session.Characters)
                Assert.That(c.Ragdoll.Pelvis.position.y, Is.EqualTo(c.Ragdoll.StandHeight).Within(0.06f), $"{c.name} is not standing");
            LogErrorsSeen("coop broken hello");
        }

        // ------------------------------------------------------------------ a client that vanishes with its arena

        IEnumerator AClientVanishes(bool byUnloadingItsScene)
        {
            string how = byUnloadingItsScene ? "scene unloaded" : "arena object destroyed";
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var stays = MakePeer("Client A", ownPhysics: true, bot: new BotScript());
            var goes = MakePeer("Client B", ownPhysics: true, bot: new BotScript { Direction = new Vector2(1f, 0f), StartDelay = 0f, WalkSeconds = 1000f });
            yield return StartHost(host);
            yield return Join(host, stays);
            yield return Join(host, goes);
            yield return WaitUntil(() => stays.Session.Characters.Count == 4, 5f, "client A to see client B");
            yield return Run(0.5f);

            ulong id = goes.Session.LocalPlayer.NetworkObjectId;
            var onHost = host.Session.FindCharacter(id).gameObject;
            var onStays = stays.Session.FindCharacter(id).gameObject;
            var manager = goes.Session.Manager.gameObject;
            var goneScene = goes.Scene;
            Assert.IsTrue(On(host, goes.Session.LocalPlayer).IntentLive);
            _errors.Clear();

            // While connected, and with its own character walking: no Disconnect, no goodbye from the game's code.
            float began = Time.realtimeSinceStartup;
            double beganGame = Time.timeAsDouble;
            if (byUnloadingItsScene)
            {
                _peers.Remove(goes);
                SceneManager.SetActiveScene(host.Scene);
                yield return SceneManager.UnloadSceneAsync(goneScene);
            }
            else
            {
                Object.Destroy(goes.Net.gameObject);
            }
            yield return null;
            yield return null;
            Assert.IsTrue(manager == null, how + ": the session's NetworkManager outlived the arena");
            int leftovers = 0;
            foreach (var c in Object.FindObjectsByType<NetCharacter>())
                if (c.gameObject.scene != host.Scene && c.gameObject.scene != stays.Scene) leftovers++;
            Assert.AreEqual(0, leftovers, how + ": networked characters were left behind by the vanished client");

            yield return WaitUntil(() => host.Session.Characters.Count == 3 && stays.Session.Characters.Count == 3, 20f,
                "the vanished client's character to go on the host and on client A");
            float took = Time.realtimeSinceStartup - began;
            yield return null;
            Debug.Log($"[TEST] coop client vanishes ({how}): its character was gone from the host and the other client after {N(took, "F2")} s " +
                      $"({N(Time.timeAsDouble - beganGame, "F2")} s game time); {_errors.Count} error log(s): {string.Join(" | ", _errors)}");
            Assert.IsNull(host.Session.FindCharacter(id));
            Assert.IsNull(stays.Session.FindCharacter(id));
            Assert.IsTrue(onHost == null, how + ": the vanished client's body is still on the host");
            Assert.IsTrue(onStays == null, how + ": the vanished client's body is still on client A");
            Assert.AreEqual(NetSessionState.Hosting, host.Net.State);
            Assert.AreEqual(2, host.Session.PlayerCount);
            Assert.AreEqual(NetSessionState.Connected, stays.Net.State);
            Assert.AreEqual(2, Object.FindObjectsByType<NetworkManager>().Length);
            Assert.IsEmpty(_errors, how + ": errors or exceptions were logged");
            Assert.That(took, Is.LessThan(4f), how + ": the host only noticed by timeout (8 s), the client did not say goodbye");

            // The session goes on, and the place is free.
            var dummy = DummyOf(host);
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = dummy.Ragdoll.Pelvis.position, Damage = 25f };
            float dealt = dummy.Health.ApplyHit(in blow);
            yield return WaitUntil(() => On(stays, dummy).Health.Current == 100f - dealt, 5f, "a hit to reach client A after client B vanished");
            var next = MakePeer("Client C", ownPhysics: true, bot: new BotScript());
            yield return Join(host, next);
            Assert.AreEqual(2, next.Session.LocalPlayer.Info.Slot, "the vanished client's place was not free");
            Assert.AreEqual(4, host.Session.Characters.Count);
            yield return Run(0.5f);
            foreach (var c in host.Session.Characters)
                Assert.That(c.Ragdoll.Pelvis.position.y, Is.EqualTo(c.Ragdoll.StandHeight).Within(0.06f), $"{c.name} is not standing");
            Assert.IsEmpty(_errors, how + ": errors or exceptions were logged afterwards");
        }

        [UnityTest]
        public IEnumerator Coop_AClientWhoseArenaObjectIsDestroyedWhileConnected_IsGoneFromTheHostAtOnce_WithoutAnError()
        {
            yield return AClientVanishes(byUnloadingItsScene: false);
        }

        [UnityTest]
        public IEnumerator Coop_AClientWhoseSceneIsUnloadedWhileConnected_IsGoneFromTheHostAtOnce_WithoutAnError()
        {
            yield return AClientVanishes(byUnloadingItsScene: true);
        }

        // ------------------------------------------------------------------ broken messages

        static void SendBytes(NetSession from, string message, ulong to, byte[] bytes, int length)
        {
            using (var writer = new FastBufferWriter(Mathf.Max(1, length), Allocator.Temp))
            {
                if (length > 0) writer.WriteBytesSafe(bytes, length);
                from.Manager.CustomMessagingManager.SendNamedMessage(message, to, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        [UnityTest]
        public IEnumerator Coop_BrokenMessages_AreCountedAndDropped_NotThrown()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, client);
            yield return Run(0.5f);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var dummy = DummyOf(host);
            var shownDummy = On(client, dummy);
            ulong clientId = client.Session.Manager.LocalClientId;
            _errors.Clear();
            Assert.AreEqual(0, client.Session.MalformedMessages);

            // --- host -> client. A real pose message of the dummy, cut off after every possible length.
            byte[] pose;
            using (var writer = new FastBufferWriter(256, Allocator.Temp))
            {
                Assert.IsTrue(dummy.WritePose(writer, NetProtocol.PackStamp(Time.fixedTimeAsDouble)));
                pose = writer.ToArray();
            }
            int droppedBefore = shownDummy.PosesDropped;
            for (int length = 0; length < pose.Length; length++) SendBytes(host.Session, NetProtocol.PoseMessage, clientId, pose, length);
            int sent = pose.Length;
            yield return RunUntil(() => client.Session.MalformedMessages + shownDummy.PosesDropped - droppedBefore >= sent, 3f);
            int malformedPoses = client.Session.MalformedMessages, droppedPoses = shownDummy.PosesDropped - droppedBefore;
            Assert.AreEqual(sent, malformedPoses + droppedPoses, "not every cut-off pose message was counted as broken");
            Assert.That(malformedPoses, Is.GreaterThan(4), "no pose message was too short to read");
            Assert.That(droppedPoses, Is.GreaterThan(100), "no pose message was cut off inside the bones");

            // A packed id that says it is zero bytes long (the reader throws InvalidOperationException
            // for it, not OverflowException), and one that says it is longer than the message.
            int before = client.Session.MalformedMessages;
            SendBytes(host.Session, NetProtocol.PoseMessage, clientId, new byte[] { 0x00, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }, 12);
            SendBytes(host.Session, NetProtocol.PoseMessage, clientId, new byte[] { 0x0F, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17 }, 18);
            SendBytes(host.Session, NetProtocol.PoseMessage, clientId, new byte[] { 0x09, 1, 2 }, 3);
            yield return RunUntil(() => client.Session.MalformedMessages >= before + 3, 3f);
            Assert.AreEqual(before + 3, client.Session.MalformedMessages, "a pose message with an impossible id was not counted as broken");

            // A world message cut off after every possible length, and one that names crates that do not exist.
            byte[] world;
            int crates = host.Bootstrap.Crates.Count;
            using (var writer = new FastBufferWriter(7 + crates * 16, Allocator.Temp))
            {
                writer.WriteValueSafe(NetProtocol.PackStamp(Time.fixedTimeAsDouble));
                writer.WriteValueSafe((ushort)0);
                writer.WriteValueSafe((byte)crates);
                for (int i = 0; i < crates; i++)
                {
                    writer.WriteValueSafe(host.Bootstrap.Crates[i].position);
                    writer.WriteValueSafe(NetProtocol.PackRotation(host.Bootstrap.Crates[i].rotation));
                }
                world = writer.ToArray();
            }
            before = client.Session.MalformedMessages;
            for (int length = 0; length < world.Length; length++) SendBytes(host.Session, NetProtocol.WorldMessage, clientId, world, length);
            var beyond = (byte[])world.Clone();
            beyond[4] = 200; // first index 200 of 14
            SendBytes(host.Session, NetProtocol.WorldMessage, clientId, beyond, beyond.Length);
            sent = world.Length + 1;
            yield return RunUntil(() => client.Session.MalformedMessages >= before + sent, 3f);
            Assert.AreEqual(before + sent, client.Session.MalformedMessages, "not every broken world message was counted");

            // --- client -> host: an intent packet cut off after every possible length.
            byte[] intent;
            using (var writer = new FastBufferWriter(64, Allocator.Temp))
            {
                writer.WriteValueSafe((ushort)(mine.IntentsSent + 50));
                writer.WriteValueSafe(NetProtocol.IntentAttack);
                writer.WriteValueSafe((short)1000);
                writer.WriteValueSafe((short)1000);
                writer.WriteValueSafe(Vector3.one);
                writer.WriteValueSafe(100000);
                writer.WriteValueSafe(0);
                writer.WriteValueSafe((byte)1);
                writer.WriteValueSafe((byte)1);
                writer.WriteValueSafe((byte)Loadout.Mace);
                writer.WriteValueSafe((byte)0); // kick presses
                writer.WriteValueSafe((byte)0); // Tab presses (protocol 16)
                intent = writer.ToArray();
            }
            Assert.AreEqual(32, intent.Length); // protocol 16: Tab presses
            int intentsDropped = body.IntentsDropped;
            for (int length = 0; length < intent.Length; length++) SendBytes(client.Session, NetProtocol.IntentMessage, NetworkManager.ServerClientId, intent, length);
            yield return RunUntil(() => body.IntentsDropped >= intentsDropped + intent.Length, 3f);
            Assert.AreEqual(intentsDropped + intent.Length, body.IntentsDropped, "not every cut-off intent packet was dropped");
            Assert.IsFalse(body.LastReceivedIntent.Attack, "a cut-off intent packet was taken");
            Assert.IsFalse(body.Ragdoll.IsLimp);

            Debug.Log($"[TEST] coop broken messages: {pose.Length} cut-off pose messages ({malformedPoses} unreadable, {droppedPoses} dropped at the bones), 3 with impossible ids, " +
                      $"{world.Length + 1} broken world messages, {intent.Length} cut-off intent packets; client counts {client.Session.MalformedMessages} malformed, " +
                      $"host {host.Session.MalformedMessages}; {_errors.Count} error log(s): {string.Join(" | ", _errors)}");
            Assert.IsEmpty(_errors, "a broken message surfaced as an error or exception in the log");

            // --- and the session is none the worse for it.
            mine.Bot.Script = new BotScript { Direction = new Vector2(-1f, 0f), StartDelay = mine.Bot.Elapsed, WalkSeconds = 1.5f };
            var start = body.Ragdoll.Pelvis.position;
            yield return Run(3f);
            Assert.That(start.x - body.Ragdoll.Pelvis.position.x, Is.GreaterThan(1.5f), "the client's intents no longer move its body");
            Assert.AreEqual(0, client.Session.Clock.Resyncs, "the client's clock jumped");
            foreach (var c in host.Session.Characters)
                Assert.That(Vector3.Distance(c.Ragdoll.Pelvis.position, On(client, c).Ragdoll.Pelvis.transform.position), Is.LessThan(0.03f), $"{c.name} at rest");
            for (int i = 0; i < crates; i++)
                Assert.That(Vector3.Distance(host.Bootstrap.Crates[i].position, client.Bootstrap.Crates[i].transform.position), Is.LessThan(0.01f), $"crate {i}");
            Assert.IsEmpty(_errors);
        }

        // ------------------------------------------------------------------ before the first snapshot

        [UnityTest]
        public IEnumerator Coop_AJoiningClient_ShowsNothingOfTheSession_UntilItsFirstSnapshot()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            yield return StartHost(host);
            // The host's world is no longer the one every arena starts as.
            host.Bootstrap.Crates[0].AddForce(new Vector3(4f, 4f, 3f), ForceMode.VelocityChange);
            yield return Run(3f);

            // No script: the client captures with PlayerController, which looks for a camera of its own accord.
            var client = MakePeer("Client", ownPhysics: true, bot: null);
            var crateRenderers = new List<Renderer>();
            foreach (var crate in client.Bootstrap.Crates) crateRenderers.AddRange(crate.GetComponentsInChildren<Renderer>());
            Assert.That(crateRenderers.Count, Is.GreaterThanOrEqualTo(client.Bootstrap.Crates.Count));
            Assert.That(Vector3.Distance(host.Bootstrap.Crates[0].position, client.Bootstrap.Crates[0].position), Is.GreaterThan(0.5f), "crate 0 did not move on the host");
            var cameraBefore = Vector3.zero;

            Assert.IsTrue(client.Net.Join("127.0.0.1", host.Port), "Join() failed: " + client.Net.LastError);
            int framesOnline = 0, framesCratesHidden = 0, framesCharacterHidden = 0, framesOwnHidden = 0;
            // The first snapshots are lost, so that there are frames between getting in and seeing
            // anything whatever the timing (on one machine the first snapshot can come with the welcome).
            client.Session.DropIncomingForTests = () => framesOnline < 6;
            float deadline = Time.realtimeSinceStartup + 20f;
            while (true)
            {
                yield return null;
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "the client did not get in");
                var session = client.Session;
                Assert.IsNotNull(session, "the join failed: " + client.Net.LastError);
                if (!session.IsClientOnline) continue;
                framesOnline++;
                if (framesOnline == 1) cameraBefore = client.Camera.transform.position;

                bool cratesShown = session.LooseBodiesShown;
                foreach (var r in crateRenderers)
                    Assert.AreEqual(cratesShown, r.enabled, $"frame {framesOnline} online: crate renderer {r.name}");
                if (!cratesShown) framesCratesHidden++;
                else
                    for (int i = 0; i < host.Bootstrap.Crates.Count; i++)
                        Assert.That(Vector3.Distance(host.Bootstrap.Crates[i].position, client.Bootstrap.Crates[i].transform.position), Is.LessThan(0.02f),
                            $"frame {framesOnline} online: crate {i} is shown where the host does not have it");

                bool allShown = session.Characters.Count == host.Session.Characters.Count;
                foreach (var c in session.Characters)
                {
                    var pelvis = c.Ragdoll.Pelvis.transform;
                    foreach (var r in c.Body.GetComponentsInChildren<Renderer>())
                        Assert.AreEqual(c.HasPose, r.enabled, $"frame {framesOnline} online: {c.name} renderer {r.name}");
                    // The debug HUD draws a bar for every Health that is active and enabled.
                    Assert.AreEqual(c.HasPose, c.Health.isActiveAndEnabled, $"frame {framesOnline} online: {c.name} would have a health bar");
                    if (c.IsLocalCharacter)
                    {
                        Assert.AreEqual(c.HasPose, c.Controller != null, $"frame {framesOnline} online: the client's own character and its controls");
                        Assert.AreEqual(c.HasPose, client.Camera.Target == pelvis, $"frame {framesOnline} online: the camera and the client's own character");
                    }
                    if (c.HasPose)
                    {
                        Assert.That(Vector3.Distance(On(host, c).Ragdoll.Pelvis.position, pelvis.position), Is.LessThan(0.1f),
                            $"frame {framesOnline} online: {c.name} is shown where the host does not have it");
                        continue;
                    }
                    allShown = false;
                    framesCharacterHidden++;
                    if (c.IsLocalCharacter)
                    {
                        framesOwnHidden++;
                        Assert.IsTrue(client.Camera.Target == null, "the camera follows something while the client's own character is not shown yet");
                        Assert.That(Vector3.Distance(cameraBefore, client.Camera.transform.position), Is.LessThan(1e-4f), "the camera moved before the client's own character was shown");
                    }
                }
                if (allShown && cratesShown && session.LocalPlayer != null) break;
            }
            Debug.Log($"[TEST] coop first snapshot: {framesOnline} frame(s) online until everything was shown; crates hidden for {framesCratesHidden}, " +
                      $"some character hidden in {framesCharacterHidden} character-frames, the client's own in {framesOwnHidden}");
            Assert.That(framesCratesHidden, Is.GreaterThan(0), "the test saw no frame before the first world snapshot: it checked nothing");
            Assert.That(framesOwnHidden, Is.GreaterThan(0), "the test saw no frame before the first pose of the client's own character: it checked nothing");
            Assert.AreEqual(100f, client.Session.LocalPlayer.Health.Current);
            Assert.IsTrue(client.Session.LocalPlayer.Health.IsReplica);

            // Leaving before the first snapshot of the crates must not leave them hidden.
            client.Net.Disconnect();
            yield return WaitUntil(() => client.Net.Session == null, 5f, "the client to leave");
            SwitchOffOfflineCharacters(client);
            foreach (var r in crateRenderers) Assert.IsTrue(r.enabled, "a crate stayed hidden after the session");
            yield return WaitUntil(() => host.Session.Characters.Count == 2, 10f, "the host to see the client leave");
            Assert.IsTrue(client.Net.Join("127.0.0.1", host.Port));
            client.Session.DropIncomingForTests = () => true; // no snapshot arrives at all this time
            bool caughtHidden = false;
            deadline = Time.realtimeSinceStartup + 20f;
            while (!caughtHidden)
            {
                yield return null;
                Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "the client did not get in again");
                var session = client.Session;
                Assert.IsNotNull(session, "the second join failed: " + client.Net.LastError);
                if (!session.IsClientOnline) continue;
                Assert.IsFalse(session.LooseBodiesShown, "the crates were already shown in the first frame online: nothing to check");
                foreach (var r in crateRenderers) Assert.IsFalse(r.enabled);
                caughtHidden = true;
                client.Net.Disconnect();
            }
            yield return WaitUntil(() => client.Net.Session == null, 5f, "the client to leave again");
            SwitchOffOfflineCharacters(client);
            foreach (var r in crateRenderers) Assert.IsTrue(r.enabled, "a crate stayed hidden when the session ended before its first snapshot");
            LogErrorsSeen("coop first snapshot");
        }
    }
}
