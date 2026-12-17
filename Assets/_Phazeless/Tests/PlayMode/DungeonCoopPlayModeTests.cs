using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The dungeon in co-op (roadmap step 5, part B), in one process: a host and clients, each a
    /// complete Dungeon (DungeonBootstrap + DungeonNetwork) in a scene of its own with its own
    /// NetworkManager, talking over real UDP on 127.0.0.1. As in NetCoopPlayModeTests, one scene
    /// is in the default physics world (normally the host's), the others have a world of their
    /// own that nothing simulates, so their offline player and skeletons are switched off as soon
    /// as they are made. Every blow is a real collision of a blade with a body.
    /// </summary>
    public partial class DungeonCoopPlayModeTests
    {
        const float Dt = 1f / 60f;
        int _nextPort = 48411;
        int _sceneCounter;

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        bool _savedRunInBackground;
        Scene _originalScene;
        readonly List<Peer> _peers = new List<Peer>();
        readonly List<string> _errors = new List<string>();

        static string N(float v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);
        static string N(double v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

        sealed class Peer
        {
            public string Name;
            public Scene Scene;
            public DungeonBootstrap Bootstrap;
            public DungeonNetwork Net;
            public ushort Port;
            public NetSession Session => Net.Session;
            public DungeonRun Run => Net.Run;
            public override string ToString() => Name;
        }

        /// <summary>Drives this peer's own player in a session from a function (or not at all).</summary>
        sealed class ScriptedSource : MonoBehaviour, ICharacterIntentSource
        {
            public System.Func<float, CharacterIntent> Source;
            public bool ApplyLocally;
            CharacterIntentAccumulator _pending;
            CharacterIntentDriver _driver;

            void Update()
            {
                var intent = Source != null ? Source(Time.deltaTime) : new CharacterIntent();
                _pending.Add(intent);
                if (!ApplyLocally) return;
                if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
                if (_driver != null) _driver.Apply(in intent, Time.deltaTime);
            }

            public CharacterIntent ConsumeIntent() => _pending.Consume();
        }

        void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) _errors.Add($"{type}: {message}");
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            RewardDefaults.EveryEnemyRoom = true; // as DungeonPlayModeTests: the tests of the altar keep the rule they were written for
            _savedFixedDt = Time.fixedDeltaTime;
            _savedCaptureDt = Time.captureDeltaTime;
            _savedSolverIterations = Physics.defaultSolverIterations;
            _savedVelocityIterations = Physics.defaultSolverVelocityIterations;
            _savedRunInBackground = Application.runInBackground;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            _originalScene = SceneManager.GetActiveScene();
            _errors.Clear();
            Application.logMessageReceived += OnLog;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LootRules.DropAllForTests = false;
            RunLogSettings.DirectoryForTests = null;
            RewardDefaults.EveryEnemyRoom = false;
            LogAssert.ignoreFailingMessages = false;
            Application.logMessageReceived -= OnLog;
            foreach (var peer in _peers)
                if (peer.Net != null && peer.Net.Session != null) Object.Destroy(peer.Net.Session.gameObject);
            foreach (var manager in Object.FindObjectsByType<NetworkManager>()) Object.Destroy(manager.gameObject);
            yield return null;
            if (_originalScene.IsValid() && _originalScene.isLoaded) SceneManager.SetActiveScene(_originalScene);
            foreach (var peer in _peers)
                if (peer.Scene.IsValid() && peer.Scene.isLoaded) yield return SceneManager.UnloadSceneAsync(peer.Scene);
            _peers.Clear();
            yield return null;
            Assert.AreEqual(0, Object.FindObjectsByType<NetworkManager>().Length, "a NetworkManager outlived the test");
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
            Application.runInBackground = _savedRunInBackground;
        }

        void AssertNoErrors(string test) =>
            Assert.IsEmpty(_errors, test + ": errors were logged:\n" + string.Join("\n", _errors));

        // ------------------------------------------------------------------ helpers

        Peer MakePeer(string name, bool ownPhysics, int seed, int rooms = 6, bool noEnemies = false)
        {
            var scene = SceneManager.CreateScene($"Dungeon Net Test {++_sceneCounter} {name}",
                new CreateSceneParameters(ownPhysics ? LocalPhysicsMode.Physics3D : LocalPhysicsMode.None));
            SceneManager.SetActiveScene(scene);
            var follow = new GameObject(name + " Follow Camera").AddComponent<FollowCamera>();
            var go = new GameObject("Dungeon " + name);
            go.SetActive(false); // the fields first, then Awake builds the floor
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = seed;
            boot.RoomCount = rooms;
            boot.NoEnemies = noEnemies;
            boot.CameraOverride = follow;
            var net = go.AddComponent<DungeonNetwork>();
            net.ShowPanel = false;
            net.ReadCommandLine = false;
            net.Label = name;
            go.SetActive(true);
            var peer = new Peer { Name = name, Scene = scene, Bootstrap = boot, Net = net };
            _peers.Add(peer);
            Assert.AreEqual(scene, boot.Player.scene);
            if (ownPhysics) SwitchOffOfflineCharacters(peer);
            return peer;
        }

        /// <summary>Nothing may simulate in a scene whose physics world is not stepped (see the class comment).</summary>
        static void SwitchOffOfflineCharacters(Peer peer)
        {
            if (peer.Bootstrap.Player != null) peer.Bootstrap.Player.SetActive(false);
            foreach (var list in peer.Run.Skeletons)
                foreach (var s in list)
                    if (s != null) s.gameObject.SetActive(false);
        }

        static void Drive(Peer peer, System.Func<GameObject, System.Func<float, CharacterIntent>> make)
        {
            peer.Net.LocalControl = (body, apply) =>
            {
                var source = body.AddComponent<ScriptedSource>();
                source.ApplyLocally = apply;
                source.Source = make != null ? make(body) : null;
                return source;
            };
        }

        static void Autopilot(Peer peer)
        {
            peer.Net.LocalControl = (body, apply) =>
            {
                var pilot = body.AddComponent<DungeonAutopilot>();
                pilot.Run = peer.Run;
                pilot.ApplyLocally = apply;
                return pilot;
            };
        }

        static IEnumerator WaitUntil(System.Func<bool> condition, float realSeconds, string what)
        {
            float deadline = Time.realtimeSinceStartup + realSeconds;
            while (!condition())
            {
                if (Time.realtimeSinceStartup > deadline) Assert.Fail("Timed out after " + realSeconds + " s waiting for " + what);
                yield return null;
            }
        }

        static IEnumerator RunFor(float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        static IEnumerator RunUntil(System.Func<bool> condition, float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (!condition() && Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        IEnumerator StartHost(Peer host)
        {
            host.Port = (ushort)_nextPort++;
            Assert.IsTrue(host.Net.Host(host.Port), "Host() failed: " + host.Net.LastError);
            Assert.AreEqual(NetSessionState.Hosting, host.Net.State);
            yield return null;
        }

        static IEnumerator Join(Peer host, Peer client)
        {
            Assert.IsTrue(client.Net.Join("127.0.0.1", host.Port), "Join() failed: " + client.Net.LastError);
            yield return WaitUntil(() => client.Net.State == NetSessionState.Connected && client.Net.StatesApplied > 0 &&
                                         client.Session.LocalPlayer != null && client.Session.Characters.Count == host.Session.Characters.Count &&
                                         AllHavePose(client) && client.Run.Layout != null && client.Session.LooseBodiesShown,
                20f, $"{client} to be in {host}'s dungeon with everything shown ({client.Net.StatusText}; {client.Net.LastError})");
        }

        static bool AllHavePose(Peer client)
        {
            foreach (var c in client.Session.Characters)
                if (c == null || !c.HasPose) return false;
            return true;
        }

        static List<NetCharacter> Kind(Peer peer, NetCharacterKind kind)
        {
            var list = new List<NetCharacter>();
            foreach (var c in peer.Session.Characters)
                if (c != null && c.Info.Kind == kind) list.Add(c);
            return list;
        }

        static void AssertSameFloor(Peer host, Peer client, string what)
        {
            var a = host.Run.Layout;
            var b = client.Run.Layout;
            Assert.AreEqual(a.Signature, b.Signature, $"{what}: the client built another floor");
            Assert.AreEqual(a.Seed, b.Seed, what);
            Assert.AreEqual(host.Run.Floor, client.Run.Floor, what);
            Assert.AreEqual(a.Rooms.Count, b.Rooms.Count, what);
            for (int r = 0; r < a.Rooms.Count; r++) Assert.AreEqual(a.Rooms[r].Interior.ToString(), b.Rooms[r].Interior.ToString(), what);
            Assert.AreEqual(a.Solids.Count, b.Solids.Count, what);
            for (int d = 0; d < a.Doors.Count; d++) Assert.AreEqual(a.Doors[d].Leaf.ToString(), b.Doors[d].Leaf.ToString(), what);
            // The built worlds too: the same colliders where the layout says.
            Assert.AreEqual(host.Run.World.SolidColliders.Count, client.Run.World.SolidColliders.Count, what);
            for (int i = 0; i < host.Run.World.SolidColliders.Count; i++)
                Assert.That(Vector3.Distance(host.Run.World.SolidColliders[i].bounds.center, client.Run.World.SolidColliders[i].bounds.center), Is.LessThan(1e-3f), what);
            Assert.AreEqual(host.Run.World.Crates.Count, client.Run.World.Crates.Count, what);
            Assert.AreEqual(client.Run.World.Crates.Count, client.Session.World.LooseBodies.Count, $"{what}: the client's session does not show this floor's crates");
        }

        static void AssertDoorsMatch(Peer host, Peer client, string what)
        {
            for (int d = 0; d < host.Run.World.Doors.Count; d++)
                Assert.AreEqual(host.Run.World.Doors[d].IsOpen, client.Run.World.Doors[d].IsOpen, $"{what}: door {d}");
        }

        /// <summary>
        /// Shove the host's crate <paramref name="index"/> (not the first: the order matters) and
        /// check that the client shows that very crate where the host has it once it has come to rest.
        /// </summary>
        static IEnumerator ShovedCrateMatches(Peer host, Peer client, int index, string what)
        {
            var crate = host.Run.World.Crates[index];
            var start = crate.position;
            crate.AddForce(new Vector3(3f, 2f, 1.5f), ForceMode.VelocityChange);
            yield return RunFor(3f);
            var shown = client.Run.World.Crates[index].transform.position;
            float moved = Vector3.Distance(start, crate.position), off = Vector3.Distance(crate.position, shown);
            int other = index == 0 ? 1 : 0;
            float otherOff = Vector3.Distance(host.Run.World.Crates[other].position, client.Run.World.Crates[other].transform.position);
            Debug.Log($"[TEST] {what}: crate {index} of {host.Run.World.Crates.Count} shoved {N(moved)} m on the host; the client shows it {N(off, "F4")} m from there (crate {other}: {N(otherOff, "F4")} m)");
            Assert.That(moved, Is.GreaterThan(0.3f), $"{what}: the shove did not move the crate: the test shows nothing");
            Assert.That(off, Is.LessThan(0.03f), $"{what}: the client does not show crate {index} where the host has it");
            Assert.That(otherOff, Is.LessThan(0.03f), $"{what}: the client shows crate {other} elsewhere");
        }

        static void SendBytes(NetSession from, string message, ulong to, byte[] bytes)
        {
            using (var writer = new FastBufferWriter(Mathf.Max(1, bytes.Length), Allocator.Temp))
            {
                writer.WriteBytesSafe(bytes, bytes.Length);
                from.Manager.CustomMessagingManager.SendNamedMessage(message, to, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        // ------------------------------------------------------------------ joining

        [UnityTest]
        public IEnumerator DungeonCoop_AClientBuildsTheHostsFloorFromItsSeed_TheSameSignatureAndGeometry_ItsOwnParametersGiveWay()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 31);
            // Another seed and another room count offline: the host's are taken (reconciled).
            var client = MakePeer("Client", ownPhysics: true, seed: 99, rooms: 3);
            Drive(host, null);
            Drive(client, null);
            uint clientOffline = client.Run.Layout.Signature;
            yield return StartHost(host);
            Assert.AreEqual(1u, host.Net.Epoch);
            int enemies = host.Run.Layout.EnemyCount;
            Assert.AreEqual(enemies, Kind(host, NetCharacterKind.Skeleton).Count, "the host's skeletons are not networked");
            yield return Join(host, client);

            Debug.Log($"[TEST] dungeon join: host floor {host.Run.Floor + 1} seed {host.Run.Layout.Seed} signature {host.Run.Layout.Signature:X8}; " +
                      $"client offline signature {clientOffline:X8}, built {client.Run.Layout.Signature:X8} ({client.Run.Layout.Rooms.Count} rooms); " +
                      $"client sees {Kind(client, NetCharacterKind.Skeleton).Count} skeletons, {client.Session.Characters.Count} characters");
            AssertSameFloor(host, client, "join");
            Assert.AreNotEqual(clientOffline, client.Run.Layout.Signature);
            Assert.AreEqual(host.Run.Layout.Signature, client.Net.HostSignature);
            Assert.IsTrue(client.Run.FollowsHost);
            Assert.AreEqual(enemies, Kind(client, NetCharacterKind.Skeleton).Count);
            foreach (var skeleton in Kind(host, NetCharacterKind.Skeleton))
            {
                var shown = client.Session.FindCharacter(skeleton.NetworkObjectId);
                Assert.AreEqual(Loadouts.InMode(host.Run.LoadoutFor(host.Run.Skeletons.ToList().FindIndex(room => room.Contains(skeleton.Brain)), skeleton.Info.Enemy, skeleton.Brain.Seed), CombatSettings.CurrentMode), skeleton.SwordArm.Loadout);
                Assert.AreEqual(skeleton.SwordArm.Loadout, shown.SwordArm.Loadout, "what a skeleton holds");
                Assert.AreEqual(skeleton.Brain.Kind, shown.Info.Enemy, "which kind of enemy it is");
                Assert.AreEqual(skeleton.SwordArm.Shield != null, shown.SwordArm.Shield != null);
            }
            // The client's own skeletons, player and floor of before are gone.
            foreach (var list in client.Run.Skeletons) Assert.IsEmpty(list, "the client's run made skeletons of its own");
            Assert.AreEqual(0, Object.FindObjectsByType<Phazeless.AI.SkeletonBrain>().Length - Kind(host, NetCharacterKind.Skeleton).Count,
                "brains other than the host's are about (the client's offline skeletons)");
            Assert.IsTrue(client.Bootstrap.Player == null, "the client's offline player is still there");
            int worlds = 0;
            foreach (var root in client.Scene.GetRootGameObjects()) worlds += root.GetComponentsInChildren<DungeonWorld>(true).Length;
            Assert.AreEqual(1, worlds, "the client's scene holds more than one floor");
            AssertDoorsMatch(host, client, "join");
            Assert.AreEqual(0, host.Net.SignatureRefusals);
            // The crates are the host's: where the host has them.
            yield return RunFor(1f);
            float worst = 0f;
            for (int i = 0; i < host.Run.World.Crates.Count; i++)
                worst = Mathf.Max(worst, Vector3.Distance(host.Run.World.Crates[i].position, client.Run.World.Crates[i].transform.position));
            Debug.Log($"[TEST] dungeon join: worst crate {N(worst, "F4")} m from the host's");
            Assert.That(worst, Is.LessThan(0.02f), "the client's crates are not where the host's are");
            yield return ShovedCrateMatches(host, client, host.Run.World.Crates.Count - 1, "join");
            AssertNoErrors("dungeon join");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_HostAndClientClearARoom_WithRealBlows_DoorsRoomsAndDeathsMatch()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 5);
            Autopilot(host);
            Autopilot(client);
            yield return StartHost(host);
            yield return Join(host, client);
            AssertSameFloor(host, client, "clear");
            var hostSkeletons = new List<NetCharacter>();
            foreach (var s in Kind(host, NetCharacterKind.Skeleton))
                if (host.Run.AreaAt(s.Ragdoll.Pelvis.position) == 1) hostSkeletons.Add(s);
            Assert.That(hostSkeletons.Count, Is.GreaterThan(0));
            // Every loss of the skeletons' health must be a blow of a blade (whose: logged).
            int blows = 0, damage = 0, byClient = 0;
            var clientPlayerOnHost = host.Session.PlayerOf(client.Session.Manager.LocalClientId);
            foreach (var p in Kind(host, NetCharacterKind.Player))
            {
                bool clients = p == clientPlayerOnHost;
                p.SwordArm.Sword.Hit += (hit, target, dmg) =>
                {
                    foreach (var s in hostSkeletons)
                        if (s.Health == target) { blows++; if (clients) byClient++; }
                };
            }
            foreach (var s in hostSkeletons) s.Health.Damaged += (hit, dmg) => damage++;
            double doorOnHost = -1, doorOnClient = -1;
            double began = Time.timeAsDouble;
            yield return RunUntil(() => doorOnClient >= 0 && Time.timeAsDouble - doorOnClient > 2.0, 150f, () =>
            {
                if (doorOnHost < 0 && host.Run.World.Doors[1].IsOpen) doorOnHost = Time.timeAsDouble;
                if (doorOnClient < 0 && client.Run.World.Doors[1].IsOpen) doorOnClient = Time.timeAsDouble;
            });
            Debug.Log($"[TEST] dungeon clear: room 1 clear after {N(doorOnHost - began)} s on the host, its door open on the client {N((doorOnClient - doorOnHost) * 1000.0, "F0")} ms later; " +
                      $"blows on the skeletons {blows} ({byClient} by the client's player), their damage events {damage}; host state {host.Run.State}, client {client.Run.State}");
            Assert.That(doorOnHost, Is.GreaterThanOrEqualTo(0), "host and client did not clear room 1 in 150 s");
            Assert.That(doorOnClient, Is.GreaterThanOrEqualTo(doorOnHost), "the client's door opened before the host's");
            Assert.That(doorOnClient - doorOnHost, Is.LessThan(1.0), "the client's door opened too late");
            Assert.AreEqual(blows, damage, "a skeleton lost health other than by a blade");
            Assert.IsTrue(host.Run.IsCleared(1));
            Assert.IsTrue(client.Run.IsCleared(1), "the client does not know room 1 is clear");
            Assert.IsTrue(client.Run.IsAwake(1));
            foreach (var s in hostSkeletons)
            {
                Assert.IsTrue(s.Health.IsDead);
                var shown = client.Session.FindCharacter(s.NetworkObjectId);
                Assert.IsNotNull(shown, "the client lost a dead skeleton");
                Assert.IsTrue(shown.Health.IsDead, "a skeleton dead on the host is not dead on the client");
            }
            Assert.That(client.Run.World.Doors[1].transform.position.y, Is.LessThan(-DungeonLayout.WallHeight + 0.05f), "the client's door did not sink");
            AssertDoorsMatch(host, client, "clear");
            // The dead stay dead. Both players stop here (an autopilot without a run asks for
            // nothing): left to play on they may clear the next room and take the exit within
            // these 10 s, and a new floor takes these skeletons away.
            foreach (var body in new[] { host.Session.LocalPlayer.Body, client.Session.LocalPlayer.Body })
                foreach (var pilot in body.GetComponents<DungeonAutopilot>()) pilot.Run = null;
            int floor = host.Run.Floor;
            yield return RunFor(10f);
            Assert.AreEqual(floor, host.Run.Floor, "the floor changed: the check below shows nothing");
            foreach (var s in hostSkeletons)
            {
                Assert.IsTrue(s != null && s.Health.IsDead, "a dungeon skeleton came back on the host");
                var shown = client.Session.FindCharacter(s.NetworkObjectId);
                Assert.IsTrue(shown != null && shown.Health.IsDead, "a dungeon skeleton came back on the client");
            }
            AssertNoErrors("dungeon clear");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_ALateJoiner_GetsTheClearedState_OpenDoors_DeadSkeletons_CratesWhereTheyAre()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            Autopilot(host);
            yield return StartHost(host);
            double began = Time.timeAsDouble;
            yield return WaitUntil(() => host.Run.IsCleared(1), 200f, "the host to clear room 1");
            var dead = new List<ulong>();
            foreach (var s in Kind(host, NetCharacterKind.Skeleton))
                if (s.Health.IsDead) dead.Add(s.NetworkObjectId);
            // The host stands still from now on, so the crates come to rest.
            var hostBody = host.Session.LocalPlayer.Body;
            Object.Destroy(hostBody.GetComponent<DungeonAutopilot>());
            hostBody.AddComponent<ScriptedSource>().ApplyLocally = true; // asks for nothing: stands
            yield return RunFor(2f);

            var late = MakePeer("Late", ownPhysics: true, seed: 77);
            Drive(late, null);
            yield return Join(host, late);
            Debug.Log($"[TEST] late join: room 1 cleared {N(Time.timeAsDouble - began)} s into the session; the late joiner sees state {late.Run.State} (host {host.Run.State}), {dead.Count} dead skeleton(s)");
            AssertSameFloor(host, late, "late join");
            AssertDoorsMatch(host, late, "late join");
            Assert.IsTrue(late.Run.World.Doors[0].IsOpen && late.Run.World.Doors[1].IsOpen);
            Assert.That(late.Run.World.Doors[1].transform.position.y, Is.LessThan(-DungeonLayout.WallHeight + 0.05f), "an open door is shown closed to the late joiner (it must not have to sink first)");
            Assert.IsTrue(late.Run.IsCleared(1));
            Assert.That(dead.Count, Is.GreaterThan(0));
            foreach (var id in dead)
            {
                var shown = late.Session.FindCharacter(id);
                Assert.IsNotNull(shown, "the late joiner does not see a dead skeleton");
                Assert.IsTrue(shown.Health.IsDead, "a dead skeleton is alive to the late joiner");
            }
            float worst = 0f;
            for (int i = 0; i < host.Run.World.Crates.Count; i++)
                worst = Mathf.Max(worst, Vector3.Distance(host.Run.World.Crates[i].position, late.Run.World.Crates[i].transform.position));
            Assert.That(worst, Is.LessThan(0.03f), $"the late joiner's crates are not where the host's are (worst {N(worst, "F3")} m)");
            // It appears at the floor's start: the first room.
            var latePlayer = host.Session.PlayerOf(late.Session.Manager.LocalClientId);
            var at = latePlayer.Ragdoll.Pelvis.position;
            Assert.AreEqual(0, host.Run.Layout.AreaAt(new Vector2(at.x, at.z)), "the late joiner did not appear in the first room");
            AssertNoErrors("late join");
        }

        // ------------------------------------------------------------------ floors

        [UnityTest]
        public IEnumerator DungeonCoop_TheNextFloor_IsBuiltOnEveryPeer_AndNothingOfTheOldOneIsLeft()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            var second = MakePeer("Second", ownPhysics: true, seed: 4);
            Drive(host, null);
            Drive(client, null);
            Drive(second, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return Join(host, second);
            // Doors only ever open in this game: a client that sees one close was told about the wrong floor.
            var closings = new List<string>();
            client.Run.DoorChanged += (door, open) => { if (!open) closings.Add($"door {door} closed on floor {client.Run.Floor + 1}"); };
            // Long enough for the client's intent stream to have counted far (see the end of the test).
            yield return RunFor(4f);
            ulong clientId = client.Session.Manager.LocalClientId;
            int sentBefore = client.Session.LocalPlayer.IntentsSent;
            byte hostSlot = host.Session.LocalPlayer.Info.Slot, clientSlot = host.Session.PlayerOf(clientId).Info.Slot;
            ulong secondId = second.Session.Manager.LocalClientId;
            byte secondSlot = host.Session.PlayerOf(secondId).Info.Slot;
            var oldIds = new HashSet<ulong>();
            foreach (var c in host.Session.Characters) oldIds.Add(c.NetworkObjectId);
            var oldClientWorld = client.Run.World;
            var oldCrates = new List<Rigidbody>(client.Run.World.Crates);
            uint oldSignature = host.Run.Layout.Signature;

            Assert.IsTrue(host.Run.NextFloor(), "the host could not build the next floor");
            Assert.AreEqual(2u, host.Net.Epoch);
            foreach (var peer in new[] { client, second })
                yield return WaitUntil(() => peer.Run.Floor == 1 && peer.Run.Layout != null && peer.Session.LooseBodiesShown &&
                                             peer.Session.LocalPlayer != null && AllHavePose(peer) &&
                                             peer.Session.Characters.Count == host.Session.Characters.Count, 20f, $"{peer} to be on floor 2");
            yield return null;
            Debug.Log($"[TEST] next floor: host floor {host.Run.Floor + 1} seed {host.Run.Layout.Seed} {host.Run.Layout.Signature:X8} (was {oldSignature:X8}); " +
                      $"client {client.Run.Floor + 1} {client.Run.Layout.Signature:X8}; characters host {host.Session.Characters.Count} client {client.Session.Characters.Count}; " +
                      $"stale crate snapshots dropped by the client {client.Session.StaleWorldMessages}");
            AssertSameFloor(host, client, "next floor");
            AssertSameFloor(host, second, "next floor, second client");
            Assert.IsEmpty(closings, "the client saw a door close: " + string.Join(", ", closings));
            Assert.AreEqual(41, host.Run.Layout.Seed);
            foreach (var peer in new[] { host, client, second })
            {
                foreach (var c in peer.Session.Characters) Assert.IsFalse(oldIds.Contains(c.NetworkObjectId), $"{peer}: a character of the old floor is still there");
                int worlds = 0;
                foreach (var root in peer.Scene.GetRootGameObjects()) worlds += root.GetComponentsInChildren<DungeonWorld>(true).Length;
                Assert.AreEqual(1, worlds, $"{peer}: more than one floor");
                // The registry knows the characters of this floor and nothing else in this scene.
                int registered = 0;
                foreach (var h in CharacterRegistry.All)
                    if (h != null && h.gameObject.scene == peer.Scene) registered++;
                Assert.AreEqual(peer.Session.Characters.Count, registered, $"{peer}: the registry holds characters that are gone");
            }
            Assert.IsTrue(oldClientWorld == null, "the client's old floor is still there");
            foreach (var crate in oldCrates) Assert.IsTrue(crate == null, "a crate of the client's old floor is still there");
            Assert.AreEqual(host.Run.Layout.EnemyCount, Kind(client, NetCharacterKind.Skeleton).Count);
            // The players stand at the new start.
            foreach (var p in Kind(host, NetCharacterKind.Player))
            {
                var at = p.Ragdoll.Pelvis.position;
                Assert.AreEqual(0, host.Run.Layout.AreaAt(new Vector2(at.x, at.z)), "a player is not in the new floor's first room");
                Assert.AreEqual(p.Health.MaxHealth, p.Health.Current);
            }
            // Everybody keeps their slot, so their colour.
            Assert.AreEqual(hostSlot, host.Session.LocalPlayer.Info.Slot, "the host's player changed slot (colour) with the floor");
            Assert.AreEqual(clientSlot, host.Session.PlayerOf(clientId).Info.Slot, "the client's player changed slot (colour) with the floor");
            Assert.AreEqual(clientSlot, client.Session.LocalPlayer.Info.Slot);
            Assert.AreEqual(secondSlot, host.Session.PlayerOf(secondId).Info.Slot, "the second client's player changed slot (colour) with the floor");
            Assert.AreEqual(3, new HashSet<byte> { hostSlot, clientSlot, secondSlot }.Count);
            // The client's new character is driven at once: the host takes its intent packets
            // (they go on counting from the old character's, which may still be on their way).
            var newPlayer = host.Session.PlayerOf(clientId);
            int received = newPlayer.IntentsReceived, dropped = newPlayer.IntentsDropped;
            yield return RunFor(1f);
            Debug.Log($"[TEST] next floor: the client sent {sentBefore} intent packets before; its new character on the host took {newPlayer.IntentsReceived - received} in the first second (dropped {newPlayer.IntentsDropped - dropped})");
            Assert.That(sentBefore, Is.GreaterThan(100));
            Assert.That(newPlayer.IntentsReceived - received, Is.GreaterThan(30), "the host does not take the client's intent for its new character");
            yield return RunFor(1f);
            foreach (var p in Kind(host, NetCharacterKind.Player))
                Assert.That(p.Ragdoll.Pelvis.position.y, Is.InRange(0.7f, 1.2f), "a player on the new floor is not standing");

            // A snapshot of the old floor's crates that arrives late changes nothing on the new one.
            int stale = client.Session.StaleWorldMessages;
            var before = client.Run.World.Crates[0].transform.position;
            int n = client.Run.World.Crates.Count;
            using (var writer = new FastBufferWriter(7 + n * 16, Allocator.Temp))
            {
                // Stamped exactly at the floor's start: the old floor's last snapshot can carry this very stamp.
                writer.WriteValueSafe(host.Net.FloorStartStamp);
                writer.WriteValueSafe((ushort)0);
                writer.WriteValueSafe((byte)n);
                for (int i = 0; i < n; i++)
                {
                    writer.WriteValueSafe(new Vector3(100f, 5f, 100f));
                    writer.WriteValueSafe(NetProtocol.PackRotation(Quaternion.identity));
                }
                host.Session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.WorldMessage, clientId, writer, NetworkDelivery.ReliableSequenced);
            }
            yield return WaitUntil(() => client.Session.StaleWorldMessages > stale, 5f, "the client to get the late snapshot");
            yield return RunFor(0.5f);
            Assert.That(Vector3.Distance(before, client.Run.World.Crates[0].transform.position), Is.LessThan(0.01f), "a late snapshot of the old floor moved a crate of the new one");
            yield return ShovedCrateMatches(host, client, n - 1, "next floor");
            AssertNoErrors("next floor");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_TheHostWalksOntoTheExit_AndTheClientGoesDownWithIt()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 5, rooms: 2, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 6);
            Drive(host, body =>
            {
                var ragdoll = body.GetComponent<ActiveRagdoll>();
                return dt =>
                {
                    var intent = new CharacterIntent();
                    var run = host.Run;
                    if (run.Layout == null || run.Floor > 0) return intent;
                    var self = ragdoll.Pelvis.position;
                    var goal = run.Layout.Exit;
                    var next = run.Nav.TryGetNextWaypoint(new Vector2(self.x, self.z), goal, out var wp) ? wp : goal;
                    var to = next - new Vector2(self.x, self.z);
                    if (to.sqrMagnitude > 1e-4f) intent.Move = to.normalized;
                    return intent;
                };
            });
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            Assert.IsTrue(client.Run.ExitOpen, "the client does not show the open exit of a floor without enemies");
            yield return WaitUntil(() => client.Run.Floor == 1 && client.Session.LocalPlayer != null && AllHavePose(client), 60f, "the client to follow the host down");
            Debug.Log($"[TEST] exit: host on floor {host.Run.Floor + 1}, client on floor {client.Run.Floor + 1} (seed {client.Run.Layout.Seed})");
            AssertSameFloor(host, client, "exit");
            AssertNoErrors("exit");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_AClientsPlayerAlone_WakesTheRoomItWalksInto_AndTakesEverybodyDownTheExit()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 5, rooms: 2, noEnemies: true);
            var client = MakePeer("Client", ownPhysics: true, seed: 6);
            Drive(host, null); // the host's player stands at the start
            Drive(client, body =>
            {
                var ragdoll = body.GetComponent<ActiveRagdoll>();
                return dt =>
                {
                    var intent = new CharacterIntent();
                    var run = client.Run;
                    if (run.Layout == null || run.Floor > 0) return intent;
                    var self = ragdoll.Pelvis.position;
                    var goal = run.Layout.Exit;
                    var next = run.Nav.TryGetNextWaypoint(new Vector2(self.x, self.z), goal, out var wp) ? wp : goal;
                    var to = next - new Vector2(self.x, self.z);
                    if (to.sqrMagnitude > 1e-4f) intent.Move = to.normalized;
                    return intent;
                };
            });
            yield return StartHost(host);
            yield return Join(host, client);
            Assert.IsFalse(host.Run.IsAwake(1));
            bool hostInRoom0WhenRoom1Woke = false;
            yield return WaitUntil(() =>
            {
                if (host.Run.Floor == 0 && host.Run.IsAwake(1) && !hostInRoom0WhenRoom1Woke)
                {
                    var at = host.Session.LocalPlayer.Ragdoll.Pelvis.position;
                    hostInRoom0WhenRoom1Woke = host.Run.AreaAt(at) == 0;
                }
                return host.Run.Floor == 1;
            }, 60f, "the client's player to take everybody down the exit");
            yield return WaitUntil(() => client.Run.Floor == 1 && client.Session.LocalPlayer != null && AllHavePose(client), 20f, "the client on floor 2");
            Debug.Log($"[TEST] any player: room 1 woke with the host's player still in room 0: {hostInRoom0WhenRoom1Woke}; both on floor {host.Run.Floor + 1}/{client.Run.Floor + 1}");
            Assert.IsTrue(hostInRoom0WhenRoom1Woke, "room 1 did not wake for the client's player alone");
            AssertSameFloor(host, client, "any player");
            AssertNoErrors("any player");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_ASandboxClient_IsRefusedByADungeonHost_WithAClearReason()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 9);
            Drive(host, null);
            yield return StartHost(host);
            var scene = SceneManager.CreateScene($"Dungeon Net Test {++_sceneCounter} Sandbox", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
            SceneManager.SetActiveScene(scene);
            var go = new GameObject("Sandbox Client");
            go.SetActive(false);
            var bootstrap = go.AddComponent<Phazeless.Sandbox.SandboxBootstrap>();
            var net = go.AddComponent<SandboxNetwork>();
            net.ShowPanel = false;
            net.ReadCommandLine = false;
            net.Label = "SandboxClient";
            go.SetActive(true);
            _peers.Add(new Peer { Name = "Sandbox", Scene = scene });
            if (bootstrap.Player != null) bootstrap.Player.SetActive(false);
            if (bootstrap.Dummy != null) bootstrap.Dummy.SetActive(false);
            Assert.IsTrue(net.Join("127.0.0.1", host.Port));
            yield return WaitUntil(() => net.Session == null, 15f, "the sandbox client to be refused");
            Debug.Log($"[TEST] sandbox client: {net.LastError}");
            StringAssert.Contains("Different arenas", net.LastError);
            StringAssert.Contains("the dungeon", net.LastError);
            Assert.AreEqual(1, Kind(host, NetCharacterKind.Player).Count);
            if (net.Session != null) Object.Destroy(net.Session.gameObject);
            AssertNoErrors("sandbox client");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_AClientsPlayerThatFallsOutOfTheDungeon_IsPutBackAtTheStart()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 23, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 24);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            ulong clientId = client.Session.Manager.LocalClientId;
            var old = host.Session.PlayerOf(clientId);
            ulong oldId = old.NetworkObjectId;
            byte slot = old.Info.Slot;
            // Thrown far off the dungeon on the host, where its body is simulated.
            var bounds = host.Run.Layout.Bounds();
            var offset = new Vector3(bounds.MaxX + 30f - old.Ragdoll.Pelvis.position.x, 0f, 0f);
            foreach (var rb in old.Body.GetComponentsInChildren<Rigidbody>())
            {
                rb.position += offset;
                rb.transform.position += offset;
                rb.linearVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
            yield return WaitUntil(() => host.Session.PlayerOf(clientId) != null && host.Session.PlayerOf(clientId).NetworkObjectId != oldId, 10f, "the host to put the player back");
            yield return WaitUntil(() => client.Session.LocalPlayer != null && client.Session.LocalPlayer.NetworkObjectId != oldId && client.Session.LocalPlayer.HasPose, 10f, "the client to have its new player");
            yield return RunFor(2f);
            var fresh = host.Session.PlayerOf(clientId);
            var at = fresh.Ragdoll.Pelvis.position;
            Debug.Log($"[TEST] lost client player: back in room {host.Run.AreaAt(at)} at {at}, slot {fresh.Info.Slot} (was {slot}), intents taken {fresh.IntentsReceived}");
            Assert.AreEqual(0, host.Run.AreaAt(at), "the player was not put back in the first room");
            Assert.That(at.y, Is.InRange(0.7f, 1.2f), "the player put back does not stand");
            Assert.AreEqual(slot, fresh.Info.Slot);
            Assert.That(fresh.IntentsReceived, Is.GreaterThan(30), "the host does not take the client's intent for its new player");
            AssertNoErrors("lost client player");
        }

        // ------------------------------------------------------------------ what a client may not do

        [UnityTest]
        public IEnumerator DungeonCoop_AClientCannotOpenADoorWakeARoomOrChangeTheFloor()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 2);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            var before = host.Run.State;
            int floor = host.Run.Floor;
            uint epoch = host.Net.Epoch;

            // A client's own copy of the dungeon's state message, everything open and the next floor.
            var forged = new byte[42];
            var bytes = new List<byte>();
            void U(uint v) { bytes.Add((byte)v); bytes.Add((byte)(v >> 8)); bytes.Add((byte)(v >> 16)); bytes.Add((byte)(v >> 24)); }
            U(host.Run.Layout.Signature); U((uint)host.Run.Seed); U((uint)(floor + 1));
            bytes.Add(3); bytes.Add(8); bytes.Add(14); bytes.Add(0); bytes.Add(5);
            U(0); U(0xFFFFFFFF); U(0xFFFFFFFF); U(0xFFFFFFFF); bytes.Add(1); U(1000); U(epoch + 1);
            bytes.CopyTo(forged);
            for (int i = 0; i < 3; i++) SendBytes(client.Session, NetProtocol.DungeonStateMessage, NetworkManager.ServerClientId, forged);
            yield return WaitUntil(() => host.Net.ForgedStateMessages >= 3, 5f, "the host to get the forged messages");
            yield return RunFor(1f);
            Debug.Log($"[TEST] forged state: the host dropped {host.Net.ForgedStateMessages}; its state {host.Run.State} (before {before}), floor {host.Run.Floor + 1}, epoch {host.Net.Epoch}");
            Assert.AreEqual(before, host.Run.State, "a client's message changed the host's doors or rooms");
            Assert.AreEqual(floor, host.Run.Floor);
            Assert.AreEqual(epoch, host.Net.Epoch);
            Assert.IsFalse(host.Run.World.Doors[1].IsOpen);
            Assert.AreEqual(NetSessionState.Connected, client.Net.State, "the client was put out for it");
            AssertNoErrors("forged state");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_AClientThatBuildsAnotherFloor_IsRefused_AndPlaysOfflineAgain()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 13);
            var client = MakePeer("Client", ownPhysics: true, seed: 14);
            Drive(host, null);
            Drive(client, null);
            // As if the client's generator disagreed with the host's.
            client.Net.ClientParametersForTests = p => { p.RoomCount += 1; return p; };
            LogAssert.ignoreFailingMessages = true; // the client logs an error on purpose
            yield return StartHost(host);
            Assert.IsTrue(client.Net.Join("127.0.0.1", host.Port));
            yield return WaitUntil(() => client.Net.Session == null && client.Net.ReturnsToOffline > 0, 20f, "the client to be refused");
            LogAssert.ignoreFailingMessages = false;
            Debug.Log($"[TEST] refused: host refusals {host.Net.SignatureRefusals}; the client says: {client.Net.LastError}");
            yield return WaitUntil(() => Kind(host, NetCharacterKind.Player).Count == 1, 10f, "the host to let the refused client's player go");
            Assert.AreEqual(1, host.Net.SignatureRefusals);
            StringAssert.Contains("Different dungeons", client.Net.LastError);
            Assert.IsFalse(client.Run.FollowsHost);
            Assert.IsNotNull(client.Run.Layout, "the refused client has no floor");
            Assert.IsNotNull(client.Bootstrap.Player, "the refused client has no player");
            Assert.AreEqual(1, Kind(host, NetCharacterKind.Player).Count, "the refused client's player is still in the host's session");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_BrokenStaleAndRepeatedDungeonMessages_AreCountedOrIgnored_NotActedOn()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 2);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            ulong clientId = client.Session.Manager.LocalClientId;
            int readyLines = 0;
            void Count(string message, string stack, LogType type) { if (message.Contains("built floor epoch=")) readyLines++; }
            Application.logMessageReceived += Count;
            try
            {
                var state = client.Run.State;
                int applied = client.Net.StatesApplied;
                // Host -> client: a state message cut short at every length.
                for (int length = 0; length < 42; length++) SendBytes(host.Session, NetProtocol.DungeonStateMessage, clientId, new byte[length]);
                // Client -> host: a ready message cut short, one about a floor long gone, and the right one again and again.
                SendBytes(client.Session, NetProtocol.DungeonReadyMessage, NetworkManager.ServerClientId, new byte[5]);
                var stale = new List<byte>();
                void U(uint v) { stale.Add((byte)v); stale.Add((byte)(v >> 8)); stale.Add((byte)(v >> 16)); stale.Add((byte)(v >> 24)); }
                U(host.Net.Epoch + 7); U(0xDEADBEEF); // a wrong signature, but for another floor: ignored, not a refusal
                SendBytes(client.Session, NetProtocol.DungeonReadyMessage, NetworkManager.ServerClientId, stale.ToArray());
                var good = new List<byte>();
                void G(uint v) { good.Add((byte)v); good.Add((byte)(v >> 8)); good.Add((byte)(v >> 16)); good.Add((byte)(v >> 24)); }
                G(host.Net.Epoch); G(host.Run.Layout.Signature);
                for (int i = 0; i < 20; i++) SendBytes(client.Session, NetProtocol.DungeonReadyMessage, NetworkManager.ServerClientId, good.ToArray());
                yield return WaitUntil(() => client.Net.MalformedMessages >= 42 && host.Net.MalformedMessages >= 1, 5f, "the broken messages to arrive");
                yield return RunFor(1f);
                Debug.Log($"[TEST] broken messages: client malformed {client.Net.MalformedMessages}, host malformed {host.Net.MalformedMessages}, refusals {host.Net.SignatureRefusals}, " +
                          $"ready lines logged {readyLines} for 20 repeats, states applied {client.Net.StatesApplied - applied}");
                Assert.AreEqual(42, client.Net.MalformedMessages, "not every cut-short state message was counted");
                Assert.AreEqual(1, host.Net.MalformedMessages);
                Assert.AreEqual(0, host.Net.SignatureRefusals, "a ready message about another floor put the client out");
                Assert.AreEqual(0, readyLines, "a repeated ready message was logged again");
                Assert.AreEqual(applied, client.Net.StatesApplied);
                Assert.AreEqual(state, client.Run.State);
                Assert.AreEqual(NetSessionState.Connected, client.Net.State);
            }
            finally { Application.logMessageReceived -= Count; }
            AssertNoErrors("broken messages");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_CharactersOfAFloorTheClientHasNotBuilt_StayHidden_TillItHas()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            var oldIds = new HashSet<ulong>();
            foreach (var c in client.Session.Characters) oldIds.Add(c.NetworkObjectId);
            // The state message is late: the new floor's characters arrive first.
            client.Net.DelayStateFramesForTests = 40;
            Assert.IsTrue(host.Run.NextFloor());
            int framesWithNew = 0, shownTooEarly = 0;
            yield return WaitUntil(() =>
            {
                bool built = client.Run.Floor == 1;
                foreach (var c in client.Session.Characters)
                {
                    if (c == null || oldIds.Contains(c.NetworkObjectId)) continue;
                    if (!built) { framesWithNew++; if (c.HasPose) shownTooEarly++; }
                }
                return built;
            }, 20f, "the client to build floor 2 after the late state");
            client.Net.DelayStateFramesForTests = 0;
            yield return WaitUntil(() => AllHavePose(client) && client.Session.LocalPlayer != null, 10f, "the new floor's characters to be shown");
            Debug.Log($"[TEST] late state: {framesWithNew} (character, frame) pairs of the new floor before it was built, shown too early {shownTooEarly}");
            Assert.That(framesWithNew, Is.GreaterThan(0), "the new characters did not come before the state: this test shows nothing");
            Assert.AreEqual(0, shownTooEarly, "a character of the new floor was shown on the old one");
            AssertSameFloor(host, client, "late state");
            AssertNoErrors("late state");
        }

        [UnityTest]
        public IEnumerator DungeonCoop_AClientThatCannotBuildTheHostsFloor_GoesBackToItsOwnDungeon()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 51);
            var client = MakePeer("Client", ownPhysics: true, seed: 52);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            int hostSeed = host.Run.Layout.Seed;
            uint own = client.Run.Layout.Signature;
            LogAssert.ignoreFailingMessages = true; // the client's generator fails on purpose, with an error
            DungeonGenerator.FailForTests = seed => seed == hostSeed;
            try
            {
                Assert.IsTrue(client.Net.Join("127.0.0.1", host.Port));
                yield return WaitUntil(() => client.Net.Session == null && client.Net.ReturnsToOffline > 0, 20f, "the client to give up");
            }
            finally
            {
                DungeonGenerator.FailForTests = null;
                LogAssert.ignoreFailingMessages = false;
            }
            Debug.Log($"[TEST] unbuildable floor: the client says {client.Net.LastError}; its floor seed {client.Run.Layout?.Seed}, signature {client.Run.Layout?.Signature:X8} (its own {own:X8})");
            StringAssert.Contains("Could not build", client.Net.LastError);
            Assert.IsNotNull(client.Run.Layout, "the client has no floor");
            Assert.AreEqual(own, client.Run.Layout.Signature, "the client is not back on its own floor");
            Assert.IsNotNull(client.Bootstrap.Player, "the client has no player");
            Assert.IsFalse(client.Run.FollowsHost);
        }

        // ------------------------------------------------------------------ leaving

        [UnityTest]
        public IEnumerator DungeonCoop_FailedJoin_Disconnect_HostStop_EachLeaveAWorkingOfflineDungeon_AndNewSessionsWork()
        {
            // The client is the one in the default physics world here: its offline dungeon must play.
            var client = MakePeer("Client", ownPhysics: false, seed: 61);
            var host = MakePeer("Host", ownPhysics: true, seed: 62);
            Drive(host, null);
            Drive(client, null);
            uint offline = client.Run.Layout.Signature;

            // A failed join: nobody there. Nothing changes. (Netcode's transport logs the failure as an error.)
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Failed to connect to server"));
            Assert.IsTrue(client.Net.Join("127.0.0.1", (ushort)_nextPort++));
            yield return WaitUntil(() => client.Net.Session == null, 15f, "the failed join to end");
            _errors.RemoveAll(e => e.Contains("Failed to connect to server"));
            Debug.Log($"[TEST] failed join: {client.Net.LastError}");
            StringAssert.Contains("No answer", client.Net.LastError);
            Assert.AreEqual(offline, client.Run.Layout.Signature, "a failed join changed the floor");
            Assert.IsNotNull(client.Bootstrap.Player);

            // Join, then leave: the client plays the host's floor offline.
            yield return StartHost(host);
            for (int round = 1; round <= 2; round++)
            {
                yield return Join(host, client);
                AssertSameFloor(host, client, "round " + round);
                client.Net.Disconnect();
                yield return WaitUntil(() => client.Net.Session == null && client.Bootstrap.Player != null, 10f, "the client to be offline");
                yield return WaitUntil(() => Kind(host, NetCharacterKind.Player).Count == 1, 10f, "the host to see the client go");
                AssertWorkingOffline(client, host.Run.Layout.Signature, "after leaving, round " + round);
                yield return RunFor(2f);
                var body = client.Bootstrap.Player.GetComponent<ActiveRagdoll>();
                Assert.That(body.Pelvis.position.y, Is.InRange(0.7f, 1.2f), "the offline player does not stand");
                Assert.AreEqual(NetSessionState.Hosting, host.Net.State);
            }

            // The host stops: both are offline, and both can start again.
            yield return Join(host, client);
            host.Net.Disconnect();
            yield return WaitUntil(() => client.Net.Session == null && host.Net.Session == null, 15f, "both to be offline");
            Debug.Log($"[TEST] host stop: the client says: {client.Net.LastError}; returns to offline: host {host.Net.ReturnsToOffline}, client {client.Net.ReturnsToOffline}");
            AssertWorkingOffline(client, host.Run.Layout.Signature, "after the host stopped");
            Assert.IsNotNull(host.Bootstrap.Player, "the host has no offline player");
            Assert.IsFalse(host.Run.FollowsHost);
            int hostBrains = 0;
            foreach (var list in host.Run.Skeletons) hostBrains += list.Count;
            Assert.AreEqual(host.Run.Layout.EnemyCount, hostBrains, "the host's offline skeletons are not back");
            if (host.Bootstrap.Player != null) host.Bootstrap.Player.SetActive(false); // its world is not simulated
            SwitchOffOfflineCharacters(host);

            // Host and join again without restarting anything.
            yield return StartHost(host);
            yield return Join(host, client);
            AssertSameFloor(host, client, "again");
            AssertNoErrors("leaving");
        }

        static void AssertWorkingOffline(Peer peer, uint signature, string what)
        {
            Assert.IsFalse(peer.Run.FollowsHost, what);
            Assert.IsNotNull(peer.Run.Layout, what);
            Assert.AreEqual(signature, peer.Run.Layout.Signature, $"{what}: not the floor it was on");
            Assert.IsNotNull(peer.Bootstrap.Player, $"{what}: no offline player");
            int brains = 0;
            foreach (var list in peer.Run.Skeletons)
                foreach (var s in list)
                {
                    Assert.IsNotNull(s, what);
                    Assert.IsNull(s.GetComponentInParent<NetCharacter>(), $"{what}: a networked skeleton offline");
                    brains++;
                }
            Assert.AreEqual(peer.Run.Layout.EnemyCount, brains, $"{what}: the offline skeletons are not there");
            Assert.IsTrue(peer.Run.World.Doors[0].IsOpen, $"{what}: the first door is not open");
        }
    }
}
