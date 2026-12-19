using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Net;
using Phazeless.Sandbox;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Co-op end to end, in one process: a host and up to four clients, each a complete sandbox
    /// arena (SandboxBootstrap + SandboxNetwork) with its own NetworkManager, talking over real
    /// UDP on 127.0.0.1.
    ///
    /// Every arena lives in its own scene. One of them is in the default physics world, which
    /// Unity simulates: normally the host's. The others get a physics world of their own
    /// (LocalPhysicsMode.Physics3D) that nobody simulates, so that a second copy of the floor,
    /// the crates and the characters cannot touch the host's simulation. That is fine for
    /// clients, whose bodies are puppets, with one caveat: the game's ground probes are
    /// Physics.Raycast, which looks at the default world. A simulating character in such a
    /// scene would stand on the other arena's floor, so the offline player and dummy of those
    /// arenas are switched off as soon as they are made (SandboxNetwork still has to remove
    /// them on connect). The test of going back to offline play turns the arrangement round:
    /// there the client is the one in the default world.
    /// </summary>
    public partial class NetCoopPlayModeTests
    {
        const float Dt = 1f / 60f;
        int _nextPort = 47811;
        int _sceneCounter;

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        bool _savedRunInBackground;
        Scene _originalScene;
        readonly List<Peer> _peers = new List<Peer>();
        readonly List<string> _errors = new List<string>();

        static string N(float v, string format = "F3") => v.ToString(format, CultureInfo.InvariantCulture);
        static string N(double v, string format = "F3") => v.ToString(format, CultureInfo.InvariantCulture);

        sealed class Peer
        {
            public string Name;
            public Scene Scene;
            public SandboxBootstrap Bootstrap;
            public SandboxNetwork Net;
            public FollowCamera Camera;
            public ushort Port;
            public NetSession Session => Net.Session;
            public override string ToString() => Name;
        }

        /// <summary>Where a host body was at every physics step (the state the snapshots carry).</summary>
        sealed class Trail : MonoBehaviour
        {
            public Rigidbody Body;
            readonly List<double> _times = new List<double>();
            readonly List<Vector3> _positions = new List<Vector3>();
            readonly List<Quaternion> _rotations = new List<Quaternion>();

            void FixedUpdate()
            {
                if (Body == null) return;
                _times.Add(Time.fixedTimeAsDouble);
                _positions.Add(Body.position);
                _rotations.Add(Body.rotation);
            }

            public bool TryAt(double time, out Vector3 position, out Quaternion rotation)
            {
                position = default;
                rotation = Quaternion.identity;
                int n = _times.Count;
                if (n < 2 || time < _times[0] || time > _times[n - 1]) return false;
                int i = n - 2;
                while (i > 0 && _times[i] > time) i--;
                float t = (float)((time - _times[i]) / (_times[i + 1] - _times[i]));
                position = Vector3.Lerp(_positions[i], _positions[i + 1], t);
                rotation = Quaternion.Slerp(_rotations[i], _rotations[i + 1], t);
                return true;
            }
        }

        /// <summary>
        /// Frame by frame: what a client shows against what the host simulated at the host time
        /// the client says it is showing.
        /// </summary>
        sealed class ViewCheck
        {
            readonly Peer _host, _client;
            readonly Dictionary<ulong, Trail> _pelvis = new Dictionary<ulong, Trail>();
            readonly Dictionary<ulong, Trail> _sword = new Dictionary<ulong, Trail>();
            Trail _crate;
            readonly int _crateIndex;
            public int Frames, CharacterSamples, CrateSamples, FramesWithoutSync;
            public float MaxPelvis, MaxSword, MaxPelvisAngle, MaxCrate;
            public double MinLag = double.MaxValue, MaxLag = double.MinValue;

            public ViewCheck(Peer host, Peer client, int crateIndex = 0)
            {
                _host = host;
                _client = client;
                _crateIndex = crateIndex;
            }

            Trail TrailFor(Dictionary<ulong, Trail> trails, ulong id, Rigidbody body)
            {
                if (trails.TryGetValue(id, out var trail)) return trail;
                trail = NewTrail(_host, body);
                trails[id] = trail;
                return trail;
            }

            public void Frame()
            {
                var session = _client.Session;
                if (session == null || !session.IsClientOnline) return;
                if (double.IsNegativeInfinity(session.RenderTime)) { FramesWithoutSync++; return; }
                Frames++;
                double lag = Time.timeAsDouble - session.RenderTime;
                MinLag = System.Math.Min(MinLag, lag);
                MaxLag = System.Math.Max(MaxLag, lag);

                foreach (var shown in session.Characters)
                {
                    if (shown == null || !shown.HasPose) continue;
                    var real = _host.Session != null ? _host.Session.FindCharacter(shown.NetworkObjectId) : null;
                    if (real == null) continue;
                    var trail = TrailFor(_pelvis, shown.NetworkObjectId, real.Ragdoll.Pelvis);
                    if (!trail.TryAt(session.RenderTime, out var position, out var rotation)) continue;
                    CharacterSamples++;
                    var pelvis = shown.Ragdoll.Pelvis.transform;
                    MaxPelvis = Mathf.Max(MaxPelvis, Vector3.Distance(pelvis.position, position));
                    MaxPelvisAngle = Mathf.Max(MaxPelvisAngle, Quaternion.Angle(pelvis.rotation, rotation));
                    if (real.SwordArm != null && real.SwordArm.Sword != null && shown.SwordArm != null && shown.SwordArm.Sword != null)
                    {
                        var swordTrail = TrailFor(_sword, shown.NetworkObjectId, real.SwordArm.Sword.Body);
                        if (swordTrail.TryAt(session.RenderTime, out position, out _))
                            MaxSword = Mathf.Max(MaxSword, Vector3.Distance(shown.SwordArm.Sword.transform.position, position));
                    }
                }

                if (_crateIndex < _host.Bootstrap.Crates.Count)
                {
                    if (_crate == null) _crate = NewTrail(_host, _host.Bootstrap.Crates[_crateIndex]);
                    if (_crate.TryAt(session.RenderTime, out var cratePosition, out _))
                    {
                        CrateSamples++;
                        MaxCrate = Mathf.Max(MaxCrate, Vector3.Distance(_client.Bootstrap.Crates[_crateIndex].transform.position, cratePosition));
                    }
                }
            }

            public override string ToString() =>
                $"{_client} view vs {_host} simulation over {Frames} frames ({CharacterSamples} character samples, {CrateSamples} crate samples): " +
                $"max pelvis error {N(MaxPelvis, "F4")} m / {N(MaxPelvisAngle, "F2")} deg, max sword error {N(MaxSword, "F4")} m, max crate error {N(MaxCrate, "F4")} m; " +
                $"shown {N(MinLag)} .. {N(MaxLag)} s behind the host's present";
        }

        static Trail NewTrail(Peer host, Rigidbody body)
        {
            var go = new GameObject("Trail of " + body.name);
            if (go.scene != host.Scene) SceneManager.MoveGameObjectToScene(go, host.Scene);
            var trail = go.AddComponent<Trail>();
            trail.Body = body;
            return trail;
        }

        void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) _errors.Add($"{type}: {message}");
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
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
            LogAssert.ignoreFailingMessages = false;
            Application.logMessageReceived -= OnLog;
            // Whatever state a failed test left behind: no NetworkManager may outlive it.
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

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// A complete arena in a scene of its own. <paramref name="ownPhysics"/>: the scene gets
        /// a physics world of its own that is never simulated (see the class comment).
        /// </summary>
        Peer MakePeer(string name, bool ownPhysics, BotScript? bot, int seed = 1)
        {
            var scene = SceneManager.CreateScene($"Net Test {++_sceneCounter} {name}",
                new CreateSceneParameters(ownPhysics ? LocalPhysicsMode.Physics3D : LocalPhysicsMode.None));
            SceneManager.SetActiveScene(scene); // what the bootstrap creates lands here

            // Only FollowCamera's logic matters here; the picture is the shared main camera's.
            var follow = new GameObject(name + " Follow Camera").AddComponent<FollowCamera>();

            var go = new GameObject("Sandbox " + name);
            go.SetActive(false); // set the fields before Awake builds the arena
            var bootstrap = go.AddComponent<SandboxBootstrap>();
            bootstrap.RandomSeed = seed;
            var net = go.AddComponent<SandboxNetwork>();
            net.ShowPanel = false;
            net.ReadCommandLine = false;
            net.CameraOverride = follow;
            net.Label = name;
            net.Bot = bot;
            go.SetActive(true);

            var peer = new Peer { Name = name, Scene = scene, Bootstrap = bootstrap, Net = net, Camera = follow };
            _peers.Add(peer);
            Assert.AreEqual(scene, bootstrap.Player.scene, "the offline player was not created in its arena's scene");
            Assert.AreEqual(14, bootstrap.Crates.Count);
            if (ownPhysics) SwitchOffOfflineCharacters(peer);
            return peer;
        }

        /// <summary>See the class comment: nothing may simulate in a scene whose physics world is not stepped.</summary>
        static void SwitchOffOfflineCharacters(Peer peer)
        {
            if (peer.Bootstrap.Player != null) peer.Bootstrap.Player.SetActive(false);
            if (peer.Bootstrap.Dummy != null) peer.Bootstrap.Dummy.SetActive(false);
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

        /// <summary>Let the game run for this long (game time), calling <paramref name="eachFrame"/> after every frame's Update.</summary>
        static IEnumerator Run(float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (Time.timeAsDouble < end)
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
            yield return WaitUntil(() => client.Net.State == NetSessionState.Connected && client.Session.LocalPlayer != null &&
                                         client.Session.Characters.Count == host.Session.Characters.Count && AllHavePose(client),
                15f, $"{client} to be in {host}'s session with every character shown ({client.Net.StatusText}; {client.Net.LastError})");
        }

        static bool AllHavePose(Peer client)
        {
            foreach (var c in client.Session.Characters)
                if (c == null || !c.HasPose) return false;
            return true;
        }

        static NetCharacter PlayerOfSlot(Peer peer, int slot)
        {
            foreach (var c in peer.Session.Characters)
                if (c != null && c.Info.Kind == NetCharacterKind.Player && c.Info.Slot == slot) return c;
            return null;
        }

        static NetCharacter DummyOf(Peer peer)
        {
            foreach (var c in peer.Session.Characters)
                if (c != null && c.Info.Kind == NetCharacterKind.Dummy) return c;
            return null;
        }

        /// <summary>The same character on another peer.</summary>
        static NetCharacter On(Peer peer, NetCharacter character) => peer.Session.FindCharacter(character.NetworkObjectId);

        static void AssertOfflineCharactersGone(Peer peer)
        {
            Assert.IsTrue(peer.Bootstrap.Player == null, $"{peer}: the offline player is still there");
            Assert.IsTrue(peer.Bootstrap.Dummy == null, $"{peer}: the offline dummy is still there");
            foreach (var root in peer.Scene.GetRootGameObjects())
                Assert.That(root.name, Is.Not.EqualTo("Player").And.Not.EqualTo("Training Dummy"), $"{peer}: an offline character is still in the scene");
        }

        /// <summary>A client's copies are in its own scene, simulate nothing and touch nothing.</summary>
        static void AssertClientWorldIsPuppets(Peer host, Peer client)
        {
            foreach (var c in client.Session.Characters)
            {
                Assert.AreEqual(client.Scene, c.gameObject.scene, $"{client}: {c.name} is in scene '{c.gameObject.scene.name}'");
                Assert.AreEqual(client.Scene, c.Body.scene);
                Assert.IsTrue(c.Ragdoll.IsPuppet, $"{client}: {c.name} is not a puppet");
                Assert.IsTrue(c.Health.IsReplica, $"{client}: {c.name}'s health is not a replica");
                Assert.IsNull(c.Body.GetComponent<ProceduralGait>(), $"{client}: {c.name} has a gait");
                if (c.SwordArm != null)
                {
                    Assert.IsFalse(c.SwordArm.enabled, $"{client}: {c.name}'s sword arm is driven");
                    Assert.IsFalse(c.SwordArm.Sword.AppliesDamage, $"{client}: {c.name}'s sword can do damage");
                }
            }
            int clientBodies = 0, hostBodies = 0;
            foreach (var body in Object.FindObjectsByType<Rigidbody>())
            {
                var scene = body.gameObject.scene;
                if (scene == client.Scene)
                {
                    clientBodies++;
                    Assert.IsTrue(body.isKinematic, $"{client}: {body.name} is not kinematic");
                    Assert.IsFalse(body.detectCollisions, $"{client}: {body.name} detects collisions");
                }
                else if (scene == host.Scene)
                {
                    hostBodies++;
                    Assert.IsFalse(body.isKinematic, $"{host}: {body.name} is kinematic");
                }
                // Nothing but the arena that simulates may be in the world Unity steps.
                if (scene.GetPhysicsScene() == Physics.defaultPhysicsScene)
                    Assert.AreEqual(host.Scene, scene, $"{body.name} of scene '{scene.name}' is in the default physics world");
            }
            Assert.AreEqual(hostBodies, clientBodies, $"{client} has {clientBodies} bodies, {host} has {hostBodies}");
        }

        static float Tilt(ActiveRagdoll r) => Vector3.Angle(r.Pelvis.transform.up, Vector3.up);

        void LogErrorsSeen(string test)
        {
            Debug.Log($"[TEST] {test}: {_errors.Count} error log(s) during the test" + (_errors.Count > 0 ? ": " + string.Join(" | ", _errors) : ""));
        }

        // ------------------------------------------------------------------ the tests

        [UnityTest]
        public IEnumerator Coop_ClientJoins_ItsIntentMovesItsHostBody_AndItsViewFollowsTheHost()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            // The client's player waits a second, walks 3 s towards -x (away from everybody), then stands.
            var client = MakePeer("Client", ownPhysics: true, bot: new BotScript { Direction = new Vector2(-1f, 0f), StartDelay = 1f, WalkSeconds = 3f });

            yield return StartHost(host);
            yield return null;
            AssertOfflineCharactersGone(host);
            Assert.AreEqual(2, host.Session.Characters.Count, "host: its player and the dummy");
            var hostPlayer = host.Session.LocalPlayer;
            Assert.IsNotNull(hostPlayer, "the host has no player of its own");
            Assert.AreEqual(host.Scene, hostPlayer.gameObject.scene);
            Assert.AreEqual(hostPlayer.Ragdoll.Pelvis.transform, host.Camera.Target, "the host's camera does not follow the host's player");
            Assert.That(host.Net.StatusText, Does.Contain("Hosting on port " + host.Port).And.Contain("1 player"));

            yield return Join(host, client);
            yield return null;
            AssertOfflineCharactersGone(client);
            Assert.AreEqual(3, host.Session.Characters.Count, "host: two players and the dummy");
            Assert.AreEqual(3, client.Session.Characters.Count, "client: two players and the dummy");
            Assert.That(host.Net.StatusText, Does.Contain("2 players"));
            Assert.That(client.Net.StatusText, Does.Contain("Connected to 127.0.0.1:" + host.Port));

            var mineOnHost = PlayerOfSlot(host, 1);
            var mine = client.Session.LocalPlayer;
            Assert.IsNotNull(mineOnHost, "the host spawned no player for the client");
            Assert.AreEqual(mineOnHost.NetworkObjectId, mine.NetworkObjectId, "the client's own character is not the one the host made for it");
            Assert.AreEqual(1, mine.Info.Slot);
            Assert.IsTrue(mine.IsLocalCharacter);
            Assert.IsFalse(On(client, hostPlayer).IsLocalCharacter, "the client thinks the host's player is its own");
            Assert.IsFalse(mineOnHost.IsLocalCharacter);
            Assert.AreEqual(mine.Ragdoll.Pelvis.transform, client.Camera.Target, "the client's camera does not follow the client's player");
            Assert.AreEqual(hostPlayer.Ragdoll.Pelvis.transform, host.Camera.Target, "the host's camera was taken away from the host's player");

            // Only the owner captures input for a character; the host drives the client's body from packets.
            Assert.IsNotNull(mine.Bot, "the client does not capture input for its own character");
            Assert.IsNull(On(client, hostPlayer).Bot);
            Assert.IsNull(On(client, hostPlayer).Controller);
            Assert.IsNull(mineOnHost.Bot);
            Assert.IsNull(mineOnHost.Controller);
            Assert.IsNotNull(mineOnHost.Driver);

            // Who is who can be seen: clothes differ, and are the same on both peers.
            var dummy = DummyOf(host);
            Assert.IsNotNull(dummy);
            Assert.AreNotEqual(hostPlayer.Ragdoll.ClothesColor, mineOnHost.Ragdoll.ClothesColor);
            Assert.AreNotEqual(dummy.Ragdoll.ClothesColor, mineOnHost.Ragdoll.ClothesColor);
            Assert.AreNotEqual(dummy.Ragdoll.ClothesColor, hostPlayer.Ragdoll.ClothesColor);
            foreach (var c in host.Session.Characters)
                Assert.AreEqual(c.Ragdoll.ClothesColor, On(client, c).Ragdoll.ClothesColor, $"{c.name} is dressed differently on the client");
            Assert.AreEqual(new Color(0.35f, 0.28f, 0.22f), hostPlayer.Ragdoll.ClothesColor, "the host's player lost the offline look");

            // Spawned apart, on the floor, not inside anything.
            Assert.That(Vector3.Distance(hostPlayer.Ragdoll.Pelvis.position, mineOnHost.Ragdoll.Pelvis.position), Is.GreaterThan(1.2f));
            AssertClientWorldIsPuppets(host, client);
            Assert.IsFalse(hostPlayer.Ragdoll.IsPuppet);
            Assert.IsNotNull(mineOnHost.Body.GetComponent<ProceduralGait>());

            var start = mineOnHost.Ragdoll.Pelvis.position;
            var hostStart = hostPlayer.Ragdoll.Pelvis.position;
            var view = new ViewCheck(host, client);
            float maxHostSpeed = 0f;
            yield return Run(6.5f, () =>
            {
                view.Frame();
                maxHostSpeed = Mathf.Max(maxHostSpeed, mineOnHost.Ragdoll.HorizontalVelocity.magnitude);
            });

            var end = mineOnHost.Ragdoll.Pelvis.position;
            Debug.Log($"[TEST] coop walk: client's body on the host went {start} -> {end} (max speed {N(maxHostSpeed, "F2")} m/s); " +
                      $"host got {mineOnHost.IntentsReceived} intent packets (dropped {mineOnHost.IntentsDropped}), client sent {mine.IntentsSent}; " +
                      $"client got {mine.PosesReceived} poses of its own character (dropped {mine.PosesDropped}, starved frames {mine.StarvedFrames}); " +
                      $"pose message {host.Session.LastPoseBytes} bytes, world message {host.Session.LastWorldBytes} bytes, {host.Session.SnapshotsSent} snapshots");
            Debug.Log($"[TEST] coop walk: {view}");

            // The client's intent moved the body the host simulates, and nobody else's.
            Assert.That(end.x - start.x, Is.LessThan(-3f), "the client's body did not walk where its owner sent it");
            Assert.That(Mathf.Abs(end.z - start.z), Is.LessThan(1.5f));
            Assert.That(maxHostSpeed, Is.GreaterThan(1.5f));
            Assert.That(mineOnHost.Ragdoll.HorizontalVelocity.magnitude, Is.LessThan(0.3f), "the body did not stop when the walk was over");
            Assert.That(Vector3.Distance(hostStart, hostPlayer.Ragdoll.Pelvis.position), Is.LessThan(0.3f), "the host's own player was moved");
            Assert.That(mineOnHost.IntentsReceived, Is.GreaterThan(150), "intent packets did not keep coming");
            Assert.IsTrue(mineOnHost.IntentLive);
            Assert.AreEqual(0, host.Session.IntentsRefused);
            Assert.That(mineOnHost.Ragdoll.Pelvis.position.y, Is.EqualTo(mineOnHost.Ragdoll.StandHeight).Within(0.06f), "the client's body is not standing");
            Assert.IsTrue(mineOnHost.Ragdoll.IsGrounded);

            // What the client shows is what the host simulated a moment ago.
            Assert.That(view.CharacterSamples, Is.GreaterThan(400), "too few frames compared");
            Assert.That(view.MaxPelvis, Is.LessThan(0.02f), "the client's view of a pelvis strayed from the host's simulation");
            Assert.That(view.MaxPelvisAngle, Is.LessThan(3f));
            Assert.That(view.MaxSword, Is.LessThan(0.05f), "the client's view of a sword strayed from the host's simulation");
            Assert.That(view.MaxCrate, Is.LessThan(0.01f));
            Assert.That(view.MinLag, Is.GreaterThan(0.08), "shown less than the interpolation delay behind");
            Assert.That(view.MaxLag, Is.LessThan(0.3), "shown too far behind the host");
            Assert.AreEqual(0, client.Session.Clock.Resyncs, "the client's clock estimate jumped");
            Assert.AreEqual(0, client.Session.MalformedMessages);
            Assert.That(mine.StarvedFrames, Is.LessThan(view.Frames / 20), "too many frames without a fresh snapshot");
            Assert.That(host.Session.LastPoseBytes, Is.LessThan(200), "pose message size");
            Assert.That(host.Session.LastWorldBytes, Is.LessThan(300), "world message size");

            // At rest the two agree to the centimetre, puppet state included.
            foreach (var c in host.Session.Characters)
            {
                var shown = On(client, c);
                Assert.That(Vector3.Distance(c.Ragdoll.Pelvis.position, shown.Ragdoll.Pelvis.transform.position), Is.LessThan(0.02f), $"{c.name} at rest");
                Assert.AreEqual(c.Ragdoll.IsGrounded, shown.Ragdoll.IsGrounded, $"{c.name}: grounded");
                Assert.AreEqual(c.Ragdoll.IsLimp, shown.Ragdoll.IsLimp, $"{c.name}: limp");
                Assert.AreEqual(c.Health.Current, shown.Health.Current, $"{c.name}: health");
            }
            AssertClientWorldIsPuppets(host, client);
            LogErrorsSeen("coop walk");
        }

        [UnityTest]
        public IEnumerator Coop_CratesHitsDeathAndRevive_ReachTheClient()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            // No script here: the client captures with PlayerController, as a real player does.
            var client = MakePeer("Client", ownPhysics: true, bot: null);
            yield return StartHost(host);
            yield return Join(host, client);
            Assert.IsNotNull(client.Session.LocalPlayer.Controller, "the client's own character has no PlayerController");
            Assert.IsFalse(client.Session.LocalPlayer.Controller.ApplyLocally, "the client applies its own intent");
            Assert.IsTrue(host.Session.LocalPlayer.Bot.ApplyLocally);

            // --- a crate
            var crate = host.Bootstrap.Crates[0];
            var shownCrate = client.Bootstrap.Crates[0];
            var crateStart = crate.position;
            Assert.That(Vector3.Distance(crateStart, shownCrate.position), Is.LessThan(0.02f), "crate 0 is somewhere else on the client before anything happened");
            var view = new ViewCheck(host, client);
            yield return Run(0.5f, view.Frame);
            crate.AddForce(new Vector3(4f, 4f, 3f), ForceMode.VelocityChange);
            yield return Run(3f, view.Frame);
            Debug.Log($"[TEST] coop crate: host crate 0 went {crateStart} -> {crate.position}, client shows {shownCrate.transform.position}; {view}");
            Assert.That(Vector3.Distance(crateStart, crate.position), Is.GreaterThan(1f), "the crate did not go anywhere on the host");
            Assert.That(view.CrateSamples, Is.GreaterThan(150));
            Assert.That(view.MaxCrate, Is.LessThan(0.08f), "the client's view of the flying crate strayed from the host's simulation");
            Assert.That(Vector3.Distance(crate.position, shownCrate.transform.position), Is.LessThan(0.01f), "crate 0 at rest");
            Assert.That(Quaternion.Angle(crate.rotation, shownCrate.transform.rotation), Is.LessThan(1f), "crate 0's rotation at rest");
            for (int i = 0; i < host.Bootstrap.Crates.Count; i++)
                Assert.That(Vector3.Distance(host.Bootstrap.Crates[i].position, client.Bootstrap.Crates[i].transform.position), Is.LessThan(0.01f), $"crate {i}");

            // --- a hit
            var dummy = DummyOf(host);
            var shownDummy = On(client, dummy);
            var seen = new List<(HitInfo hit, float damage)>();
            int died = 0, revived = 0;
            shownDummy.Health.Damaged += (hit, damage) => seen.Add((hit, damage));
            shownDummy.Health.Died += () => died++;
            shownDummy.Health.Revived += () => revived++;
            Assert.AreEqual(100f, shownDummy.Health.Current);
            Assert.AreEqual(100f, shownDummy.Health.MaxHealth);

            var point = dummy.Ragdoll.Part(BodyPartId.Chest).Body.position;
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = point, Damage = 25f };
            float dealt = dummy.Health.ApplyHit(in blow);
            Assert.That(dealt, Is.GreaterThan(0f));
            yield return WaitUntil(() => seen.Count > 0 && shownDummy.Health.Current == dummy.Health.Current, 5f, "the hit to reach the client");
            Assert.AreEqual(1, seen.Count);
            Assert.AreEqual(dealt, seen[0].damage, "the damage number on the client");
            Assert.AreEqual(BodyPartId.Chest, seen[0].hit.Part);
            Assert.That(Vector3.Distance(point, seen[0].hit.Point), Is.LessThan(1e-4f), "where the damage number appears");
            Assert.AreEqual(100f - dealt, shownDummy.Health.Current);
            Assert.IsFalse(shownDummy.Health.IsDead);

            // A hit on the client's copy is nobody's hit.
            Assert.AreEqual(0f, shownDummy.Health.ApplyHit(in blow));

            // --- death and, three seconds later, the dummy gets up again
            var kill = new HitInfo { Part = BodyPartId.Head, Point = point, Damage = 1000f };
            dummy.Health.ApplyHit(in kill);
            Assert.IsTrue(dummy.Health.IsDead);
            yield return WaitUntil(() => shownDummy.Health.IsDead, 5f, "the death to reach the client");
            Assert.AreEqual(1, died);
            Assert.AreEqual(0f, shownDummy.Health.Current);
            yield return Run(1.5f, view.Frame);
            Assert.IsTrue(dummy.Ragdoll.IsLimp);
            Assert.IsTrue(shownDummy.Ragdoll.IsLimp, "the dead dummy is not limp on the client");
            Assert.That(dummy.Ragdoll.Pelvis.position.y, Is.LessThan(0.6f), "the dead dummy did not fall on the host");
            // The host's present against a view shown about 0.1 s late: a body that still rolls is
            // that much further on. (The like-for-like comparison, same host time on both sides, is
            // view.MaxPelvis below.)
            float stillMoving = dummy.Ragdoll.Pelvis.linearVelocity.magnitude * 0.2f;
            Assert.That(Vector3.Distance(dummy.Ragdoll.Pelvis.position, shownDummy.Ragdoll.Pelvis.transform.position), Is.LessThan(0.03f + stillMoving), "the fallen dummy");

            yield return WaitUntil(() => !dummy.Health.IsDead, 20f, "the dummy to revive on the host");
            yield return WaitUntil(() => !shownDummy.Health.IsDead && shownDummy.Health.Current == 100f, 5f, "the revival to reach the client");
            Assert.AreEqual(1, revived);
            yield return Run(4f, view.Frame);
            Assert.That(dummy.Ragdoll.Pelvis.position.y, Is.GreaterThan(0.85f), "the dummy did not get up on the host");
            Assert.That(shownDummy.Ragdoll.Pelvis.transform.position.y, Is.GreaterThan(0.85f), "the dummy did not get up on the client");
            Assert.IsFalse(shownDummy.Ragdoll.IsLimp);
            Debug.Log($"[TEST] coop hits: dealt {N(dealt, "F1")}, client saw {seen.Count} damage event(s), died {died}, revived {revived}; {view}");
            Assert.That(view.MaxPelvis, Is.LessThan(0.06f), "pelvis error while falling and getting up");
            LogErrorsSeen("coop crate and hits");
        }

        [UnityTest]
        public IEnumerator Coop_LateJoiner_SeesTheWorldAsItIs()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var first = MakePeer("Client A", ownPhysics: true, bot: new BotScript { Direction = new Vector2(-1f, 0.3f), StartDelay = 0.2f, WalkSeconds = 2f });
            yield return StartHost(host);
            yield return Join(host, first);

            // Things happen before the second client is there.
            var dummy = DummyOf(host);
            dummy.Health.RespawnDelay = 100000f; // stays dead until told otherwise
            var crate = host.Bootstrap.Crates[3];
            var crateStart = crate.position;
            crate.AddForce(new Vector3(-2f, 3f, 2f), ForceMode.VelocityChange);
            yield return Run(3.5f);
            var kill = new HitInfo { Part = BodyPartId.Head, Point = dummy.Ragdoll.Pelvis.position, Damage = 1000f };
            dummy.Health.ApplyHit(in kill);
            var firstOnHost = PlayerOfSlot(host, 1);
            var hostPlayer = host.Session.LocalPlayer;
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = hostPlayer.Ragdoll.Pelvis.position, Damage = 20f };
            float dealt = hostPlayer.Health.ApplyHit(in blow);
            yield return Run(2f);
            Assert.That(Vector3.Distance(crateStart, crate.position), Is.GreaterThan(1f));
            Assert.That(Vector3.Distance(firstOnHost.Ragdoll.Pelvis.position, new Vector3(-1.6f, firstOnHost.Ragdoll.Pelvis.position.y, -0.8f)), Is.GreaterThan(2f),
                "client A's body did not walk away from its spawn point");

            var late = MakePeer("Client B", ownPhysics: true, bot: new BotScript());
            yield return Join(host, late);
            yield return Run(0.5f);

            Assert.AreEqual(4, host.Session.Characters.Count);
            Assert.AreEqual(4, late.Session.Characters.Count, "the late joiner does not see everybody");
            Assert.AreEqual(4, first.Session.Characters.Count, "the first client does not see the late joiner");
            Assert.AreEqual(2, late.Session.LocalPlayer.Info.Slot);
            AssertOfflineCharactersGone(late);
            AssertClientWorldIsPuppets(host, late);

            var colours = new HashSet<Color>();
            foreach (var c in host.Session.Characters)
            {
                var shown = On(late, c);
                Assert.IsNotNull(shown, $"{c.name} is missing on the late joiner");
                Assert.AreEqual(c.Info.Kind, shown.Info.Kind);
                Assert.AreEqual(c.Info.Slot, shown.Info.Slot);
                Assert.AreEqual(c.OwnerClientId, shown.OwnerClientId);
                Assert.AreEqual(c.Ragdoll.ClothesColor, shown.Ragdoll.ClothesColor);
                Assert.IsTrue(colours.Add(c.Ragdoll.ClothesColor), $"{c.name} wears the same as somebody else");
                // The host's present against a view shown about 0.1 s late: a body that still moves
                // (the dead dummy settling) is that much further on.
                float stillMoving = c.Ragdoll.Pelvis.linearVelocity.magnitude * 0.2f;
                Assert.That(Vector3.Distance(c.Ragdoll.Pelvis.position, shown.Ragdoll.Pelvis.transform.position), Is.LessThan(0.03f + stillMoving), $"{c.name} is somewhere else for the late joiner");
                Assert.AreEqual(c.Health.Current, shown.Health.Current, $"{c.name}: health for the late joiner");
                Assert.AreEqual(c.Health.IsDead, shown.Health.IsDead, $"{c.name}: dead for the late joiner");
                Assert.AreEqual(c.Ragdoll.IsLimp, shown.Ragdoll.IsLimp, $"{c.name}: limp for the late joiner");
            }
            Assert.IsTrue(On(late, dummy).Health.IsDead, "the dummy that died before the late joiner came is alive for it");
            Assert.AreEqual(100f - dealt, On(late, hostPlayer).Health.Current);
            for (int i = 0; i < host.Bootstrap.Crates.Count; i++)
                Assert.That(Vector3.Distance(host.Bootstrap.Crates[i].position, late.Bootstrap.Crates[i].transform.position), Is.LessThan(0.01f), $"crate {i} for the late joiner");

            // And the session goes on for it.
            dummy.Health.Revive();
            yield return WaitUntil(() => !On(late, dummy).Health.IsDead && !On(first, dummy).Health.IsDead, 5f, "the revival to reach both clients");
            Debug.Log($"[TEST] coop late joiner: 4 characters on all three peers; crate 3 moved {N(Vector3.Distance(crateStart, crate.position), "F2")} m before the join");
            LogErrorsSeen("coop late joiner");
        }

        [UnityTest]
        public IEnumerator Coop_ClientLeaves_ItsCharacterGoesEverywhere_AndItIsBackOffline()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var stays = MakePeer("Client A", ownPhysics: true, bot: new BotScript());
            var leaves = MakePeer("Client B", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            yield return Join(host, stays);
            yield return Join(host, leaves);
            yield return WaitUntil(() => stays.Session.Characters.Count == 4, 5f, "client A to see client B");
            yield return Run(0.5f);

            ulong leaverId = leaves.Session.LocalPlayer.NetworkObjectId;
            var leaverOnHost = host.Session.FindCharacter(leaverId).gameObject;
            var leaverOnStays = stays.Session.FindCharacter(leaverId).gameObject;
            int despawnedOnStays = 0;
            stays.Session.CharacterDespawned += c => despawnedOnStays++;

            leaves.Net.Disconnect();
            yield return WaitUntil(() => leaves.Net.Session == null, 5f, "client B to be offline again");
            SwitchOffOfflineCharacters(leaves); // its physics world is not stepped (see the class comment)
            Assert.AreEqual("", leaves.Net.LastError, "leaving on purpose is not an error");
            Assert.AreEqual(1, leaves.Net.ReturnsToOffline);
            Assert.That(leaves.Net.StatusText, Is.EqualTo("Offline"));
            Assert.IsNotNull(leaves.Bootstrap.Player, "client B got no offline player back");
            Assert.IsNotNull(leaves.Bootstrap.Dummy, "client B got no offline dummy back");
            Assert.AreEqual(leaves.Scene, leaves.Bootstrap.Player.scene);
            Assert.AreEqual(leaves.Bootstrap.Player.GetComponent<ActiveRagdoll>().Pelvis.transform, leaves.Camera.Target, "client B's camera does not follow its offline player");
            foreach (var crateBody in leaves.Bootstrap.Crates)
            {
                Assert.IsFalse(crateBody.isKinematic, "a crate of client B stayed a puppet");
                Assert.IsTrue(crateBody.detectCollisions);
            }

            yield return WaitUntil(() => host.Session.Characters.Count == 3 && stays.Session.Characters.Count == 3, 10f,
                "client B's character to go on the host and on client A");
            yield return null;
            Assert.IsNull(host.Session.FindCharacter(leaverId));
            Assert.IsNull(stays.Session.FindCharacter(leaverId));
            Assert.IsTrue(leaverOnHost == null, "client B's body is still on the host");
            Assert.IsTrue(leaverOnStays == null, "client B's body is still on client A");
            Assert.AreEqual(1, despawnedOnStays);
            Assert.AreEqual(2, host.Session.PlayerCount);
            Assert.That(host.Net.StatusText, Does.Contain("2 players"));
            int leftovers = 0;
            foreach (var c in Object.FindObjectsByType<NetCharacter>())
                if (c.gameObject.scene == leaves.Scene) leftovers++;
            Assert.AreEqual(0, leftovers, "networked characters were left in client B's arena");

            // The others play on, and the place is free for the next one.
            yield return Run(1f);
            Assert.AreEqual(NetSessionState.Connected, stays.Net.State);
            Assert.IsTrue(AllHavePose(stays));
            yield return Join(host, leaves);
            Assert.AreEqual(2, leaves.Session.LocalPlayer.Info.Slot, "the slot client B left was not used again");
            Assert.AreEqual(4, host.Session.Characters.Count);
            yield return WaitUntil(() => stays.Session.Characters.Count == 4, 5f, "client A to see client B again");
            AssertOfflineCharactersGone(leaves);
            LogErrorsSeen("coop client leaves");
        }

        [UnityTest]
        public IEnumerator Coop_HostShutsDown_ClientIsBackOffline_AndItsSandboxStands()
        {
            // Turned round (see the class comment): the client's arena is the one Unity simulates,
            // because the point is what it is like after the session. The host's is never stepped.
            var client = MakePeer("Client", ownPhysics: false, bot: null);
            var host = MakePeer("Host", ownPhysics: true, bot: new BotScript());
            yield return StartHost(host);
            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate(); // offline play before joining
            var offlineBefore = client.Bootstrap.Player;
            yield return Join(host, client);
            yield return Run(1f);
            Assert.IsTrue(offlineBefore == null, "the offline player was not removed on connect");
            foreach (var crateBody in client.Bootstrap.Crates)
                Assert.IsTrue(crateBody.isKinematic && !crateBody.detectCollisions, "a crate of the connected client is not a puppet");

            host.Net.Disconnect();
            yield return WaitUntil(() => client.Net.Session == null && host.Net.Session == null, 15f, "both to be offline after the host closed the session");
            Debug.Log($"[TEST] coop host shutdown: client says '{client.Net.StatusText}'");
            Assert.That(client.Net.LastError, Does.Contain("host").IgnoreCase, "the client does not say why it is offline");
            Assert.AreEqual(1, client.Net.ReturnsToOffline);
            Assert.AreEqual("", host.Net.LastError);

            // The host's arena goes; what is left is the client's, offline.
            _peers.Remove(host);
            SceneManager.SetActiveScene(client.Scene);
            yield return SceneManager.UnloadSceneAsync(host.Scene);
            yield return null;
            Assert.AreEqual(0, Object.FindObjectsByType<NetworkManager>().Length, "a NetworkManager is left after the session");
            Assert.AreEqual(0, Object.FindObjectsByType<NetCharacter>().Length, "networked characters are left after the session");

            var playerGo = client.Bootstrap.Player;
            var dummyGo = client.Bootstrap.Dummy;
            Assert.IsNotNull(playerGo, "no offline player after the session");
            Assert.IsNotNull(dummyGo, "no offline dummy after the session");
            Assert.AreEqual("Player", playerGo.name);
            Assert.AreEqual(client.Scene, playerGo.scene);
            Assert.IsNotNull(playerGo.GetComponent<PlayerController>());
            Assert.IsTrue(playerGo.GetComponent<PlayerController>().ApplyLocally);
            Assert.IsNotNull(playerGo.GetComponent<SwordArmController>());
            var player = playerGo.GetComponent<ActiveRagdoll>();
            var dummy = dummyGo.GetComponent<ActiveRagdoll>();
            Assert.AreEqual(player.Pelvis.transform, client.Camera.Target, "the camera does not follow the offline player");
            foreach (var crateBody in client.Bootstrap.Crates)
            {
                Assert.IsFalse(crateBody.isKinematic, "a crate stayed a puppet after the session");
                Assert.IsTrue(crateBody.detectCollisions);
            }

            // The same checks as the sandbox smoke test: everyone stands, unhurt, for 5 seconds.
            var damage = new List<string>();
            playerGo.GetComponent<Health>().Damaged += (hit, final) => damage.Add($"player {hit.Part} {N(final, "F1")}");
            dummyGo.GetComponent<Health>().Damaged += (hit, final) => damage.Add($"dummy {hit.Part} {N(final, "F1")}");
            var bodies = new[] { player, dummy };
            var minHeight = new[] { float.MaxValue, float.MaxValue };
            var maxHeight = new[] { float.MinValue, float.MinValue };
            var maxEver = new[] { float.MinValue, float.MinValue };
            var maxTilt = new float[2];
            var grounded = new int[2];
            int steps = 0;
            for (int i = 0; i < 300; i++)
            {
                yield return new WaitForFixedUpdate();
                for (int k = 0; k < 2; k++)
                {
                    float h = bodies[k].Pelvis.position.y;
                    maxEver[k] = Mathf.Max(maxEver[k], h);
                    if (i < 60) continue;
                    minHeight[k] = Mathf.Min(minHeight[k], h);
                    maxHeight[k] = Mathf.Max(maxHeight[k], h);
                    maxTilt[k] = Mathf.Max(maxTilt[k], Tilt(bodies[k]));
                    if (bodies[k].IsGrounded) grounded[k]++;
                }
                if (i >= 60) steps++;
            }
            for (int k = 0; k < 2; k++)
            {
                string who = k == 0 ? "offline player" : "offline dummy";
                Debug.Log($"[TEST] coop host shutdown, {who} after the session: height [{N(minHeight[k])}, {N(maxHeight[k])}] (max ever {N(maxEver[k])}), " +
                          $"max tilt {N(maxTilt[k], "F1")} deg, grounded {grounded[k]}/{steps}, at {bodies[k].Pelvis.position}");
                Assert.That(maxEver[k], Is.LessThan(bodies[k].StandHeight + 0.06f), $"{who}: launched when it appeared");
                Assert.AreEqual(steps, grounded[k], $"{who}: not grounded on every step");
                Assert.That(minHeight[k], Is.GreaterThan(bodies[k].StandHeight - 0.05f), $"{who}: sank");
                Assert.That(maxHeight[k], Is.LessThan(bodies[k].StandHeight + 0.05f), $"{who}: rose");
                Assert.That(maxTilt[k], Is.LessThan(5f), $"{who}: tilted");
                Assert.IsFalse(bodies[k].IsLimp, $"{who}: limp");
            }
            Assert.AreEqual(SwordArmState.Guard, playerGo.GetComponent<SwordArmController>().State);
            Assert.IsEmpty(damage, "damage while nobody attacked");
            Assert.AreEqual(100f, playerGo.GetComponent<Health>().Current);
            foreach (var crateBody in client.Bootstrap.Crates)
                Assert.That(crateBody.position.y, Is.GreaterThan(0.15f).And.LessThan(1f), "a crate fell through the floor or flew off");
            LogErrorsSeen("coop host shutdown");
        }

        [UnityTest]
        public IEnumerator Coop_FifthPlayer_IsRefused_UntilSomeoneLeaves()
        {
            LogAssert.ignoreFailingMessages = true; // Netcode logs a refusal on the refused side
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var clients = new List<Peer>();
            yield return StartHost(host);
            for (int i = 0; i < 3; i++)
            {
                var c = MakePeer("Client " + (char)('A' + i), ownPhysics: true, bot: new BotScript());
                clients.Add(c);
                yield return Join(host, c);
            }
            yield return Run(0.5f);
            Assert.AreEqual(4, host.Session.PlayerCount);
            var slots = new HashSet<int>();
            var colours = new HashSet<Color>();
            var places = new List<Vector3>();
            foreach (var c in host.Session.Characters)
            {
                if (c.Info.Kind != NetCharacterKind.Player) continue;
                Assert.IsTrue(slots.Add(c.Info.Slot), "two players in slot " + c.Info.Slot);
                Assert.IsTrue(colours.Add(c.Ragdoll.ClothesColor), "two players dressed the same");
                foreach (var p in places)
                    Assert.That(Vector3.Distance(p, c.Ragdoll.Pelvis.position), Is.GreaterThan(1.2f), "two players spawned on top of each other");
                places.Add(c.Ragdoll.Pelvis.position);
                Assert.That(c.Ragdoll.Pelvis.position.y, Is.EqualTo(c.Ragdoll.StandHeight).Within(0.06f), $"{c.name} is not standing");
            }

            var fifth = MakePeer("Client D", ownPhysics: true, bot: new BotScript());
            Assert.IsTrue(fifth.Net.Join("127.0.0.1", host.Port));
            yield return WaitUntil(() => fifth.Net.Session == null, 15f, "the fifth player to be turned away");
            Debug.Log($"[TEST] coop full: the fifth player was told '{fifth.Net.LastError}'");
            Assert.That(fifth.Net.LastError, Does.Contain("full"));
            Assert.AreEqual(0, fifth.Net.ReturnsToOffline, "the fifth player's arena was touched");
            Assert.IsNotNull(fifth.Bootstrap.Player, "the fifth player lost its offline player");
            foreach (var crateBody in fifth.Bootstrap.Crates) Assert.IsFalse(crateBody.isKinematic);
            yield return Run(0.5f);
            Assert.AreEqual(4, host.Session.PlayerCount);
            Assert.AreEqual(5, host.Session.Characters.Count);
            foreach (var c in clients) Assert.AreEqual(NetSessionState.Connected, c.Net.State, $"{c} was thrown out");

            // One leaves: now there is room.
            clients[1].Net.Disconnect();
            yield return WaitUntil(() => clients[1].Net.Session == null && host.Session.PlayerCount == 3, 10f, "client B to leave");
            SwitchOffOfflineCharacters(clients[1]);
            yield return Join(host, fifth);
            Assert.AreEqual(2, fifth.Session.LocalPlayer.Info.Slot);
            Assert.AreEqual(4, host.Session.PlayerCount);
            LogErrorsSeen("coop full");
        }

        [UnityTest]
        public IEnumerator Coop_DifferentArena_IsRefused_WithTheReason()
        {
            LogAssert.ignoreFailingMessages = true;
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var other = MakePeer("Client", ownPhysics: true, bot: new BotScript(), seed: 2);
            Assert.That(Vector3.Distance(host.Bootstrap.Crates[0].position, other.Bootstrap.Crates[0].position), Is.GreaterThan(0.1f), "seed 2 built the same arena");
            yield return StartHost(host);
            Assert.IsTrue(other.Net.Join("127.0.0.1", host.Port));
            yield return WaitUntil(() => other.Net.Session == null, 15f, "the client with another arena to be turned away");
            Debug.Log($"[TEST] coop mismatch: the client was told '{other.Net.LastError}'");
            Assert.That(other.Net.LastError, Does.Contain("Different arenas").And.Contain("seed 1"));
            Assert.AreEqual(0, other.Net.ReturnsToOffline);
            Assert.IsNotNull(other.Bootstrap.Player);
            Assert.AreEqual(2, host.Session.Characters.Count);
            Assert.AreEqual(1, host.Session.PlayerCount);
            LogErrorsSeen("coop mismatch");
        }

        [UnityTest]
        public IEnumerator Coop_JoinWithNobodyThere_FailsWithinSeconds_AndStaysOffline()
        {
            LogAssert.ignoreFailingMessages = true;
            var lonely = MakePeer("Client", ownPhysics: false, bot: null);
            float began = Time.realtimeSinceStartup;
            Assert.IsTrue(lonely.Net.Join("127.0.0.1", (ushort)_nextPort++));
            Assert.AreEqual(NetSessionState.Connecting, lonely.Net.State);
            Assert.That(lonely.Net.StatusText, Does.StartWith("Connecting to 127.0.0.1:"));
            var player = lonely.Bootstrap.Player;
            yield return WaitUntil(() => lonely.Net.Session == null, 20f, "the attempt to give up");
            float took = Time.realtimeSinceStartup - began;
            Debug.Log($"[TEST] coop nobody there: gave up after {N(took, "F1")} s with '{lonely.Net.LastError}'");
            Assert.That(lonely.Net.LastError, Does.Contain("No answer"));
            Assert.That(took, Is.LessThan(12f));
            Assert.AreEqual(0, lonely.Net.ReturnsToOffline);
            Assert.AreEqual(player, lonely.Bootstrap.Player, "the offline player was replaced although nothing happened");
            Assert.IsTrue(player != null && player.activeInHierarchy);
            yield return null;
            Assert.AreEqual(0, Object.FindObjectsByType<NetworkManager>().Length, "the failed attempt left a NetworkManager");

            // And it can simply try again.
            Assert.IsTrue(lonely.Net.Join("127.0.0.1", (ushort)_nextPort++));
            lonely.Net.Disconnect();
            yield return WaitUntil(() => lonely.Net.Session == null, 10f, "the cancelled attempt to end");
            Assert.AreEqual("", lonely.Net.LastError);
            LogErrorsSeen("coop nobody there");
        }

        [UnityTest]
        public IEnumerator Coop_HostOnABusyPort_FailsAtOnce_AndStaysOffline()
        {
            LogAssert.ignoreFailingMessages = true;
            var first = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var second = MakePeer("Second Host", ownPhysics: true, bot: new BotScript());
            yield return StartHost(first);
            bool started = second.Net.Host(first.Port);
            Debug.Log($"[TEST] coop busy port: second Host() returned {started}, '{second.Net.LastError}'");
            Assert.IsFalse(started, "two hosts on one port");
            Assert.That(second.Net.LastError, Does.Contain("port " + first.Port));
            Assert.IsNull(second.Net.Session);
            Assert.IsNotNull(second.Bootstrap.Player, "the failed host lost its offline player");
            yield return Run(0.3f);
            Assert.AreEqual(NetSessionState.Hosting, first.Net.State);
            Assert.AreEqual(1, Object.FindObjectsByType<NetworkManager>().Length);
            LogErrorsSeen("coop busy port");
        }

        [UnityTest]
        public IEnumerator Coop_WithEveryFifthPacketLost_IntentsStillArriveWhole_AndTheViewStillFollows()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            // Walks 2.7 s while sweeping the sword: the sweep ends a whole aim unit to one side.
            var client = MakePeer("Client", ownPhysics: true,
                bot: new BotScript { Direction = new Vector2(-1f, 0f), StartDelay = 1f, WalkSeconds = 2.7f, Swing = true });
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            var dummy = DummyOf(host);

            // From here on a fifth of the snapshots and a fifth of the intent packets never arrive.
            var random = new System.Random(4242);
            host.Session.DropIncomingForTests = () => random.NextDouble() < 0.2;
            client.Session.DropIncomingForTests = () => random.NextDouble() < 0.2;

            var start = body.Ragdoll.Pelvis.position;
            var view = new ViewCheck(host, client);
            bool attacked = false;
            yield return Run(3f, () => { view.Frame(); attacked |= body.SwordArm.State == SwordArmState.Attack; });
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = dummy.Ragdoll.Pelvis.position, Damage = 25f };
            float dealt = dummy.Health.ApplyHit(in blow); // reliable: not subject to the losses above
            yield return Run(3f, () => { view.Frame(); attacked |= body.SwordArm.State == SwordArmState.Attack; });

            var end = body.Ragdoll.Pelvis.position;
            Debug.Log($"[TEST] coop loss: host lost {host.Session.MessagesDroppedForTests} of {host.Session.MessagesDroppedForTests + body.IntentsReceived + body.IntentsDropped} intent packets, " +
                      $"client lost {client.Session.MessagesDroppedForTests} of {client.Session.MessagesDroppedForTests + client.Session.PoseMessagesReceived + client.Session.WorldMessagesReceived} snapshot messages; " +
                      $"body went {start} -> {end}; swing sent {mine.SwingSent.x.ToString("F4", CultureInfo.InvariantCulture)}, received {body.SwingReceived.x.ToString("F4", CultureInfo.InvariantCulture)}; " +
                      $"starved frames {mine.StarvedFrames} of {view.Frames}, clock resyncs {client.Session.Clock.Resyncs}");
            Debug.Log($"[TEST] coop loss: {view}");

            Assert.That(host.Session.MessagesDroppedForTests, Is.GreaterThan(30), "the test lost too few intent packets to mean anything");
            Assert.That(client.Session.MessagesDroppedForTests, Is.GreaterThan(50), "the test lost too few snapshots to mean anything");

            // Client -> host: the walk happened, and every bit of the swing arrived although a fifth of the packets did not.
            Assert.That(end.x - start.x, Is.LessThan(-3f), "the client's body did not walk where its owner sent it");
            Assert.IsTrue(attacked, "the attack never reached the sword arm on the host");
            Assert.That(Mathf.Abs(mine.SwingSent.x), Is.GreaterThan(0.9f), "the bot's sweep did not end to one side: the next check would mean nothing");
            Assert.That(Vector2.Distance(mine.SwingSent, body.SwingReceived), Is.LessThan(0.002f), "swing movement was lost with the lost packets");
            Assert.AreEqual(SwordArmState.Guard, body.SwordArm.State, "attack is still held after the bot let go");
            Assert.That(body.Ragdoll.HorizontalVelocity.magnitude, Is.LessThan(0.3f), "the body did not stop when the walk was over");

            // Host -> client: gaps are bridged; only a run of lost snapshots longer than the buffer shows.
            Assert.That(view.MaxPelvis, Is.LessThan(0.12f), "the client's view strayed from the host's simulation");
            Assert.That(mine.StarvedFrames, Is.LessThan(view.Frames * 15 / 100), "too many frames without a fresh snapshot");
            Assert.That(view.MaxLag, Is.LessThan(0.3));
            foreach (var c in host.Session.Characters)
                Assert.That(Vector3.Distance(c.Ragdoll.Pelvis.position, On(client, c).Ragdoll.Pelvis.transform.position), Is.LessThan(0.02f), $"{c.name} at rest");
            for (int i = 0; i < host.Bootstrap.Crates.Count; i++)
                Assert.That(Vector3.Distance(host.Bootstrap.Crates[i].position, client.Bootstrap.Crates[i].transform.position), Is.LessThan(0.01f), $"crate {i}");
            Assert.AreEqual(100f - dealt, On(client, dummy).Health.Current, "the reliable channel lost a health update");
            LogErrorsSeen("coop loss");
        }

        static void Feed(NetCharacter onHost, ushort seq, byte flags, short moveX, short moveZ, Vector3 aim, int swingX, int swingY, byte limp = 0, byte shove = 0, byte loadout = 0, byte kick = 0, byte stance = 0)
        {
            using (var writer = new FastBufferWriter(64, Allocator.Temp))
            {
                writer.WriteValueSafe(seq);
                writer.WriteValueSafe(flags);
                writer.WriteValueSafe(moveX);
                writer.WriteValueSafe(moveZ);
                writer.WriteValueSafe(aim);
                writer.WriteValueSafe(swingX);
                writer.WriteValueSafe(swingY);
                writer.WriteValueSafe(limp);
                writer.WriteValueSafe(shove);
                writer.WriteValueSafe(loadout);
                writer.WriteValueSafe(kick);
                writer.WriteValueSafe(stance); // (protocol 16: Tab presses)
                Assert.AreEqual(32, writer.Length, "the intent packet is not the documented size");
                using (var reader = new FastBufferReader(writer, Allocator.Temp))
                    onHost.ReceiveIntent(reader);
            }
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Coop_IntentsStop_TheBodyStopsAndLetsGo_AndTheHostTrustsNoPacket()
        {
            var host = MakePeer("Host", ownPhysics: false, bot: new BotScript());
            var client = MakePeer("Client", ownPhysics: true,
                bot: new BotScript { Direction = new Vector2(-1f, 0f), StartDelay = 0.2f, WalkSeconds = 1000f, Swing = true });
            yield return StartHost(host);
            yield return Join(host, client);
            var mine = client.Session.LocalPlayer;
            var body = On(host, mine);
            yield return Run(1.5f);

            Assert.IsTrue(body.IntentLive);
            Assert.That(body.Ragdoll.DesiredVelocity.magnitude, Is.GreaterThan(2f), "the client's body is not walking on the host");
            Assert.IsTrue(body.LastReceivedIntent.Attack);
            Assert.IsTrue(body.Driver.LastIntent.Attack);
            Assert.AreEqual(SwordArmState.Attack, body.SwordArm.State, "the client's attack did not reach the sword arm on the host");

            // --- the client falls silent (as when its packets stop arriving)
            mine.enabled = false;
            int sentBefore = mine.IntentsSent;
            yield return Run(NetProtocol.IntentTimeout + 0.2f);
            Assert.AreEqual(sentBefore, mine.IntentsSent);
            Assert.IsFalse(body.IntentLive, "the host still takes the old intent for live");
            Assert.AreEqual(Vector3.zero, body.Ragdoll.DesiredVelocity, "the body keeps walking without its owner");
            Assert.IsFalse(body.Driver.LastIntent.Attack, "attack is still held");
            Assert.IsFalse(body.Driver.LastIntent.Block);
            Assert.AreEqual(Time.frameCount, body.Driver.LastApplyFrame, "the host stopped driving the body altogether");
            yield return Run(1.5f);
            Assert.AreEqual(SwordArmState.Guard, body.SwordArm.State, "the sword arm did not go back to guard");
            Assert.That(body.Ragdoll.HorizontalVelocity.magnitude, Is.LessThan(0.3f), "the body did not come to rest");
            Assert.IsTrue(body.Ragdoll.IsGrounded);

            // --- packets the game's own client would never send
            ushort seq = (ushort)(mine.IntentsSent + 100);
            int received = body.IntentsReceived, dropped = body.IntentsDropped;
            byte attackAim = (byte)(NetProtocol.IntentAttack | NetProtocol.IntentHasAim);

            // Not a number for an aim point, and a move vector longer than 1.
            Feed(body, seq, attackAim, short.MaxValue, short.MaxValue, new Vector3(float.NaN, 0f, 0f), 0, 0);
            Assert.AreEqual(received + 1, body.IntentsReceived);
            Assert.IsFalse(body.LastReceivedIntent.HasAim, "a NaN aim point was accepted");
            Assert.That(body.LastReceivedIntent.Move.magnitude, Is.EqualTo(1f).Within(1e-3f), "the move vector was not clamped");
            Assert.IsTrue(body.LastReceivedIntent.Attack);
            yield return null;
            Assert.That(body.Ragdoll.DesiredVelocity.magnitude, Is.EqualTo(body.Driver.WalkSpeed).Within(0.01f), "faster than walking speed without Run");
            Assert.AreEqual(Vector2.zero, body.Driver.LastIntent.SwingDelta, "the swing made during the silence was replayed");

            // An aim point light years away.
            Feed(body, ++seq, attackAim, 0, 0, new Vector3(1e9f, 0f, 0f), 0, 0);
            Assert.IsFalse(body.LastReceivedIntent.HasAim, "an absurd aim point was accepted");
            // A sane one is taken.
            Feed(body, ++seq, attackAim, 0, 0, new Vector3(3f, 0f, 4f), 0, 0);
            Assert.IsTrue(body.LastReceivedIntent.HasAim);
            Assert.AreEqual(new Vector3(3f, 0f, 4f), body.LastReceivedIntent.AimPoint);

            // The same packet again, and an older one: dropped.
            received = body.IntentsReceived;
            Feed(body, seq, 0, 0, 0, Vector3.zero, 0, 0);
            Feed(body, (ushort)(seq - 5), 0, 0, 0, Vector3.zero, 0, 0);
            Assert.AreEqual(received, body.IntentsReceived);
            Assert.AreEqual(dropped + 2, body.IntentsDropped);
            Assert.IsTrue(body.LastReceivedIntent.Attack, "a dropped packet changed the intent");

            // A swing of a hundred aim squares in one packet is cut down to what a frame may carry.
            yield return null;
            Feed(body, ++seq, attackAim, 0, 0, new Vector3(3f, 0f, 4f), 1000000, 0);
            yield return null;
            Assert.That(body.Driver.LastIntent.SwingDelta.magnitude, Is.EqualTo(NetProtocol.MaxSwingPerPacket).Within(0.01f), "an absurd swing was not clamped");
            yield return null;
            Assert.AreEqual(Vector2.zero, body.Driver.LastIntent.SwingDelta, "a swing was applied twice");

            // One-shot commands travel as counters: a press whose packet was lost arrives with the next one.
            Assert.IsFalse(body.Ragdoll.IsLimp);
            Feed(body, ++seq, 0, 0, 0, Vector3.zero, 1000000, 0, limp: 1);
            yield return null;
            Assert.IsTrue(body.Ragdoll.IsLimp, "a ToggleLimp press did not arrive");
            Feed(body, ++seq, 0, 0, 0, Vector3.zero, 1000000, 0, limp: 3); // two more presses (one of the packets was lost): they cancel out
            yield return null;
            Assert.IsTrue(body.Ragdoll.IsLimp, "two presses did not cancel out");
            Feed(body, ++seq, 0, 0, 0, Vector3.zero, 1000000, 0, limp: 4);
            yield return null;
            Assert.IsFalse(body.Ragdoll.IsLimp, "the body did not get up on the next press");

            // A short packet.
            dropped = body.IntentsDropped;
            using (var writer = new FastBufferWriter(8, Allocator.Temp))
            {
                writer.WriteValueSafe((ushort)(seq + 1));
                using (var reader = new FastBufferReader(writer, Allocator.Temp))
                    body.ReceiveIntent(reader);
            }
            Assert.AreEqual(dropped + 1, body.IntentsDropped);

            // Silence again: the body lets go again.
            yield return Run(NetProtocol.IntentTimeout + 0.2f);
            Assert.IsFalse(body.IntentLive);
            Assert.AreEqual(Vector3.zero, body.Ragdoll.DesiredVelocity);
            Assert.IsFalse(body.Driver.LastIntent.Attack);

            // --- the owner is back: the body walks again (once its packets are newer than the forged ones)
            mine.enabled = true;
            yield return WaitUntil(() => body.IntentLive && body.Ragdoll.DesiredVelocity.magnitude > 2f, 20f, "the body to walk again when intents resume");
            Assert.AreEqual(0, host.Session.IntentsRefused);
            Assert.AreEqual(0, host.Session.MalformedMessages);
            Debug.Log($"[TEST] coop intents: host received {body.IntentsReceived}, dropped {body.IntentsDropped}; client sent {mine.IntentsSent}");
            LogErrorsSeen("coop intents");
        }
    }
}
