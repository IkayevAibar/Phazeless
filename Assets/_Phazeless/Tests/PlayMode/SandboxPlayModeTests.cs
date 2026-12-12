using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Sandbox;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Smoke tests of the real sandbox arena. Not part of ActiveRagdollPlayModeTests because that
    /// fixture's SetUp adds a floor of its own. Two ways in, with the same checks:
    /// - SandboxBootstrap added to an empty GameObject from the test coroutine, so its Awake runs
    ///   in the middle of a frame;
    /// - the Sandbox scene loaded as when pressing Play on it, so Awake runs during the scene load
    ///   and the order of the first Start/FixedUpdate calls is the game's.
    /// </summary>
    public class SandboxPlayModeTests
    {
        const float Dt = 1f / 60f;
        const float HeightTolerance = 0.05f;
        const float MaxStandTiltDeg = 5f;
        const float SettleSeconds = 1f;      // the player may turn towards wherever the (absent) cursor is
        const float SpawnRiseLimit = 0.06f;  // the pelvis spawns 3 cm above StandHeight
        // Over the first 10 physics steps. The bones do not just settle: the player turns towards the
        // (absent) cursor and the sword arm takes guard, so the lower arms reach 2.46 - 2.64 m/s by step
        // 10 on both paths (step 1: 0.61 m/s, a foot). With the material helpers' temporary cubes
        // still live at the first step, the scene-load path measured 5.6 m/s (a lower arm) and the
        // pelvis rose at 4.2 m/s, up to 1.65 m; settling, the pelvis only falls (vy about -0.2 .. -0.07).
        const float SpawnBoneSpeedLimit = 3.5f; // m/s, any player bone
        const float SpawnPelvisVyLimit = 0.5f;  // m/s upwards
        const string SandboxScenePath = "Assets/_Phazeless/Scenes/Sandbox.unity";

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        Scene _scene, _loadedScene;
        readonly List<string> _errors = new List<string>();
        readonly List<string> _warnings = new List<string>();

        static string N(float v, string format = "F3") => v.ToString(format, CultureInfo.InvariantCulture);

        void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                _errors.Add($"{type}: {message}\n{stackTrace}");
            else if (type == LogType.Warning)
                _warnings.Add(message);
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedCaptureDt = Time.captureDeltaTime;
            _savedSolverIterations = Physics.defaultSolverIterations;
            _savedVelocityIterations = Physics.defaultSolverVelocityIterations;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;

            _errors.Clear();
            _warnings.Clear();
            Application.logMessageReceived += OnLog;

            // An empty scene of our own: everything the bootstrap creates lands in it and goes with it.
            _scene = SceneManager.CreateScene("Sandbox Smoke Test");
            SceneManager.SetActiveScene(_scene);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Application.logMessageReceived -= OnLog;
            if (_loadedScene.IsValid() && _loadedScene.isLoaded)
            {
                // The Sandbox scene was loaded in Single mode and may be the only scene left: give
                // the following tests an empty one to be active in before it goes.
                if (SceneManager.sceneCount == 1 || SceneManager.GetActiveScene() == _loadedScene)
                    SceneManager.SetActiveScene(SceneManager.CreateScene("After Sandbox Scene Test"));
                yield return SceneManager.UnloadSceneAsync(_loadedScene);
            }
            _loadedScene = default;
            if (_scene.IsValid() && _scene.isLoaded) yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;

            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
        }

        static float Tilt(ActiveRagdoll r) => Vector3.Angle(r.Pelvis.transform.up, Vector3.up);
        static float Yaw(Vector3 f) => Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;

        static float MaxBoneSpeed(ActiveRagdoll r, out string fastest)
        {
            float best = 0f;
            fastest = "-";
            foreach (var p in r.Parts)
            {
                float v = p.Body.linearVelocity.magnitude;
                if (v > best) { best = v; fastest = p.Id.ToString(); }
            }
            return best;
        }

        sealed class Track
        {
            public readonly string Label;
            public readonly ActiveRagdoll R;
            public float MaxHeightAll = float.MinValue, MaxVyAll = float.MinValue, MaxBone;
            public string FastestBone = "-";
            public float MinH = float.MaxValue, MaxH = float.MinValue, MaxTilt;
            public int Steps, Grounded;
            public readonly StringBuilder Early = new StringBuilder();

            public Track(string label, ActiveRagdoll r) { Label = label; R = r; }

            public void Sample(int step, bool settled)
            {
                float h = R.Pelvis.position.y; // the arena floor's top is y = 0
                MaxHeightAll = Mathf.Max(MaxHeightAll, h);
                MaxVyAll = Mathf.Max(MaxVyAll, R.Pelvis.linearVelocity.y);
                float bone = MaxBoneSpeed(R, out var which);
                if (bone > MaxBone) { MaxBone = bone; FastestBone = which; }
                if (step < 12 || step % 30 == 29)
                    Early.Append($" s{step + 1}:h{N(h)}/gp{N(R.GroundPoint.y, "F2")}/{(R.IsGrounded ? "G" : "-")}/tilt{N(Tilt(R), "F1")}");
                if (!settled) return;
                Steps++;
                if (R.IsGrounded) Grounded++;
                MinH = Mathf.Min(MinH, h);
                MaxH = Mathf.Max(MaxH, h);
                MaxTilt = Mathf.Max(MaxTilt, Tilt(R));
            }

            public override string ToString() =>
                $"{Label}: max pelvis height over the whole run {N(MaxHeightAll)} (StandHeight {N(R.StandHeight, "F2")}), max pelvis vy {N(MaxVyAll, "F2")} m/s, " +
                $"max bone speed {N(MaxBone, "F2")} m/s ({FastestBone}); after settle: height [{N(MinH)}, {N(MaxH)}], max tilt {N(MaxTilt, "F1")} deg, " +
                $"grounded {Grounded}/{Steps}";
        }

        /// <summary>
        /// Records the player's bones over the first physics steps after the arena is built. Added
        /// in the same frame as the bootstrap's Awake, so its Start (and the WaitForFixedUpdate
        /// after it) comes before the first simulation step that sees the new bodies.
        /// </summary>
        sealed class SpawnRecorder : MonoBehaviour
        {
            public const int Steps = 10;
            public float MaxBone, MaxPelvisY = float.MinValue, MaxPelvisVy = float.MinValue;
            public string FastestBone = "-";
            public int StepsSeen, TempCubesAtFirstStep = -1;
            public readonly StringBuilder Trace = new StringBuilder();
            ActiveRagdoll _player;

            // Leftover 1 m cubes ("Cube", the default primitive name) that are still around when
            // physics runs for the first time: the material helpers' temporaries.
            static int CountTempCubes()
            {
                int n = 0;
                foreach (var c in Object.FindObjectsByType<Collider>())
                    if (c.name == "Cube" && c.enabled && c.gameObject.activeInHierarchy) n++;
                return n;
            }

            void FixedUpdate()
            {
                if (TempCubesAtFirstStep < 0) TempCubesAtFirstStep = CountTempCubes();
            }

            IEnumerator Start()
            {
                var go = GameObject.Find("Player");
                _player = go != null ? go.GetComponent<ActiveRagdoll>() : null;
                if (_player == null) yield break;
                while (StepsSeen < Steps)
                {
                    yield return new WaitForFixedUpdate();
                    StepsSeen++;
                    float v = MaxBoneSpeed(_player, out var which);
                    if (v > MaxBone) { MaxBone = v; FastestBone = which; }
                    MaxPelvisY = Mathf.Max(MaxPelvisY, _player.Pelvis.position.y);
                    MaxPelvisVy = Mathf.Max(MaxPelvisVy, _player.Pelvis.linearVelocity.y);
                    Trace.Append($" s{StepsSeen}:bone{N(v, "F2")}({which})/h{N(_player.Pelvis.position.y)}/vy{N(_player.Pelvis.linearVelocity.y, "F2")}");
                }
            }

            public override string ToString() =>
                $"first {StepsSeen} physics steps: max player bone speed {N(MaxBone, "F3")} m/s ({FastestBone}), max pelvis height {N(MaxPelvisY)}, " +
                $"max pelvis vy {N(MaxPelvisVy, "F3")} m/s; temp cubes with an enabled collider at the first FixedUpdate: {TempCubesAtFirstStep}";
        }

        static SpawnRecorder AddSpawnRecorder(Scene scene)
        {
            var go = new GameObject("Spawn Recorder");
            if (scene.IsValid() && go.scene != scene) SceneManager.MoveGameObjectToScene(go, scene);
            return go.AddComponent<SpawnRecorder>();
        }

        [UnityTest]
        public IEnumerator Sandbox_BootsClean_EveryoneStandsUnhurt_For5s()
        {
            var bootstrapGo = new GameObject("Sandbox");
            bootstrapGo.AddComponent<SandboxBootstrap>(); // Awake builds the arena right here
            var rec = AddSpawnRecorder(_scene);
            yield return CheckSandboxFor5s("coroutine path", rec);
        }

        /// <summary>
        /// The way the game is actually started: the Sandbox scene (one GameObject with
        /// SandboxBootstrap) is loaded, so the bootstrap's Awake runs during the scene load and the
        /// first physics step of that frame follows straight after it.
        /// </summary>
        [UnityTest]
        public IEnumerator Sandbox_LoadedFromScene_BootsClean_EveryoneStandsUnhurt_For5s()
        {
            SpawnRecorder rec = null;
            void OnLoaded(Scene s, LoadSceneMode mode)
            {
                if (s.path != SandboxScenePath) return;
                _loadedScene = s;
                rec = AddSpawnRecorder(s);
            }
            SceneManager.sceneLoaded += OnLoaded;
            try
            {
                SceneManager.LoadScene(SandboxScenePath, LoadSceneMode.Single);
                for (int i = 0; i < 300 && rec == null; i++) yield return null;
            }
            finally { SceneManager.sceneLoaded -= OnLoaded; }
            Assert.IsNotNull(rec, $"{SandboxScenePath} did not load (is it in the build settings?)");
            Assert.IsNotNull(Object.FindAnyObjectByType<SandboxBootstrap>(), "The Sandbox scene has no SandboxBootstrap");
            var player = GameObject.Find("Player");
            Assert.IsNotNull(player, "No Player");
            // Everything the bootstrap builds must go with the scene when it is unloaded.
            Assert.AreEqual(_loadedScene, player.scene, $"Player was created in scene '{player.scene.name}', not in the Sandbox scene");
            yield return CheckSandboxFor5s("scene-load path", rec);
        }

        IEnumerator CheckSandboxFor5s(string path, SpawnRecorder rec)
        {
            var playerGo = GameObject.Find("Player");
            var dummyGo = GameObject.Find("Training Dummy");
            Assert.IsNotNull(playerGo, "No Player");
            Assert.IsNotNull(dummyGo, "No Training Dummy");
            var player = playerGo.GetComponent<ActiveRagdoll>();
            var dummy = dummyGo.GetComponent<ActiveRagdoll>();
            var playerHealth = playerGo.GetComponent<Health>();
            var dummyHealth = dummyGo.GetComponent<Health>();
            var arm = playerGo.GetComponent<SwordArmController>();
            var pc = playerGo.GetComponent<PlayerController>();
            Assert.IsNotNull(player, "Player has no ActiveRagdoll");
            Assert.IsNotNull(dummy, "Training Dummy has no ActiveRagdoll");
            Assert.IsNotNull(playerHealth, "Player has no Health");
            Assert.IsNotNull(dummyHealth, "Training Dummy has no Health");
            Assert.IsNotNull(arm, "Player has no SwordArmController");
            Assert.IsNotNull(pc, "Player has no PlayerController");

            // What is near the characters at spawn (crates are placed at random with a fixed seed).
            float nearestPlayer = float.MaxValue, nearestDummy = float.MaxValue;
            int crates = 0;
            foreach (var rb in Object.FindObjectsByType<Rigidbody>())
            {
                if (rb.name != "Crate") continue;
                crates++;
                var c = rb.position; c.y = 0f;
                nearestPlayer = Mathf.Min(nearestPlayer, Vector3.Distance(c, new Vector3(player.Pelvis.position.x, 0f, player.Pelvis.position.z)));
                nearestDummy = Mathf.Min(nearestDummy, Vector3.Distance(c, new Vector3(dummy.Pelvis.position.x, 0f, dummy.Pelvis.position.z)));
            }

            var damage = new List<string>();
            playerHealth.Damaged += (hit, final) => damage.Add($"player {hit.Part} {N(final, "F1")} at t={N(Time.fixedTime, "F2")}");
            dummyHealth.Damaged += (hit, final) => damage.Add($"dummy {hit.Part} {N(final, "F1")} at t={N(Time.fixedTime, "F2")}");

            var tracks = new[] { new Track("player (armed, PlayerController)", player), new Track("dummy (unarmed)", dummy) };
            float playerYaw0 = Yaw(player.Pelvis.transform.forward);
            float maxPlayerYawChange = 0f;
            int n = Mathf.RoundToInt(5f / Dt), settle = Mathf.RoundToInt(SettleSeconds / Dt);
            for (int i = 0; i < n; i++)
            {
                yield return new WaitForFixedUpdate();
                foreach (var t in tracks) t.Sample(i, i >= settle);
                maxPlayerYawChange = Mathf.Max(maxPlayerYawChange, Mathf.Abs(Mathf.DeltaAngle(playerYaw0, Yaw(player.Pelvis.transform.forward))));
            }

            var hud = Object.FindAnyObjectByType<HealthDebugHud>();
            Debug.Log($"[TEST] Sandbox boot ({path}) spawn, {rec}");
            Debug.Log($"[TEST] Sandbox boot ({path}) spawn trace:{rec.Trace}");
            Debug.Log($"[TEST] Sandbox boot ({path}): {crates} crates, nearest crate to player {N(nearestPlayer, "F2")} m, to dummy {N(nearestDummy, "F2")} m; " +
                      $"Screen {Screen.width}x{Screen.height}, cursor {pc.LastInput.MouseScreen}, mouse delta {pc.LastInput.MouseDelta}, " +
                      $"AimPoint {pc.AimPoint}, player FacingDirection {player.FacingDirection}, player yaw {N(playerYaw0, "F1")} -> " +
                      $"{N(Yaw(player.Pelvis.transform.forward), "F1")} (max change {N(maxPlayerYawChange, "F1")} deg), DesiredVelocity {player.DesiredVelocity}");
            foreach (var t in tracks) Debug.Log($"[TEST] Sandbox boot ({path}) {t}");
            foreach (var t in tracks) Debug.Log($"[TEST] Sandbox boot ({path}) early trace {t.Label}:{t.Early}");
            Debug.Log($"[TEST] Sandbox boot ({path}) end: sword {(arm.Sword != null ? "present" : "MISSING")}, arm state {arm.State}, HUD {(hud != null ? "present" : "MISSING")}, " +
                      $"player health {N(playerHealth.Current, "F1")}/{N(playerHealth.MaxHealth, "F1")}, dummy health {N(dummyHealth.Current, "F1")}/{N(dummyHealth.MaxHealth, "F1")}, " +
                      $"damage events {damage.Count}, errors {_errors.Count}, warnings {_warnings.Count}");
            foreach (var d in damage) Debug.Log($"[TEST] Sandbox boot damage: {d}");
            foreach (var w in _warnings) Debug.Log($"[TEST] Sandbox boot warning: {w}");

            Assert.IsEmpty(_errors, "Errors/exceptions were logged:\n" + string.Join("\n", _errors));
            Assert.AreEqual(SpawnRecorder.Steps, rec.StepsSeen, $"Spawn recorder did not see the first physics steps ({rec})");
            Assert.AreEqual(0, rec.TempCubesAtFirstStep, $"Temporary cubes still had live colliders at the first physics step ({rec})");
            Assert.That(rec.MaxBone, Is.LessThan(SpawnBoneSpeedLimit), $"Player's bones kicked at spawn ({rec};{rec.Trace})");
            Assert.That(rec.MaxPelvisVy, Is.LessThan(SpawnPelvisVyLimit), $"Player's pelvis thrown up at spawn ({rec};{rec.Trace})");
            foreach (var t in tracks)
            {
                var r = t.R;
                Assert.That(t.MaxHeightAll, Is.LessThan(r.StandHeight + SpawnRiseLimit), $"{t.Label}: launched at spawn ({t})");
                Assert.AreEqual(t.Steps, t.Grounded, $"{t.Label}: not grounded on every step after settling ({t})");
                Assert.That(t.MinH, Is.GreaterThan(r.StandHeight - HeightTolerance), $"{t.Label}: pelvis sank ({t})");
                Assert.That(t.MaxH, Is.LessThan(r.StandHeight + HeightTolerance), $"{t.Label}: pelvis rose ({t})");
                Assert.That(t.MaxTilt, Is.LessThan(MaxStandTiltDeg), $"{t.Label}: tilted ({t})");
                Assert.IsFalse(r.IsLimp, $"{t.Label}: limp");
            }
            Assert.IsNotNull(arm.Sword, "Player has no sword");
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Player's sword arm not in Guard");
            Assert.IsNotNull(hud, "No HealthDebugHud");
            Assert.AreEqual(playerHealth.MaxHealth, playerHealth.Current, "Player got hurt standing there");
            Assert.AreEqual(dummyHealth.MaxHealth, dummyHealth.Current, "Dummy got hurt standing there");
            Assert.IsEmpty(damage, "Damage events while nobody attacked");
            // (The test framework also fails the test by itself on any logged error or exception.)
        }
    }

    /// <summary>
    /// Loose crates like the sandbox's (cube 0.4 - 0.9 m, Rigidbody of 15 s^3 + 2 kg) against the
    /// active ragdoll. A crate that ends up under the pelvis of a body whose feet are on the floor
    /// must not be taken for ground (the support force used to lift the body onto it); these tests
    /// look for that, for bones or crates being flung, and for characters that do not recover.
    /// Standing on a crate is in SupportPlayModeTests.
    /// </summary>
    public partial class ActiveRagdollPlayModeTests
    {
        const float MaxBoneSpeedLimit = 15f;    // m/s, any bone or the sword
        // m/s upwards. The support force lifts at ActiveRagdoll.MaxRiseSpeed (2 m/s) at most; measured
        // 1.3 - 1.9 getting up from the floor, 1.0 - 1.8 stumbling over a crate. Was 4.5 while getting up from
        // lying flat still rose at 3.7 - 3.8 m/s.
        const float MaxPelvisRiseSpeed = 3f;
        const float MaxCrateSpeedLimit = 5f;    // m/s once something other than gravity acts on it
        const float MaxCrateUpSpeed = 2f;       // m/s upwards
        // A step the gait legitimately climbs is the sandbox's 0.2 m step (WalksUpARamp_AndOverAStep_Upright).
        // Crates of 0.4 m and more are pushed, not climbed: the pelvis must stay below StandHeight + this.
        const float CrateStepAllowance = 0.25f;

        Rigidbody MakeCrate(string name, Vector3 center, float size)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = center;
            go.transform.localScale = Vector3.one * size;
            _created.Add(go);
            var rb = go.AddComponent<Rigidbody>();
            rb.mass = 15f * size * size * size + 2f; // as SandboxBootstrap
            return rb;
        }

        /// <summary>One character and its crate.</summary>
        sealed class CrateLane
        {
            public readonly string Label;
            public readonly Probe P;
            public readonly Rigidbody Crate;
            public readonly float Size;
            public Vector3 CrateStart, PelvisStart;
            public float MaxHeight = float.MinValue, MinHeight = float.MaxValue, MaxPelvisVy = float.MinValue, MaxBone, MaxSupport, MaxGroundY = float.MinValue;
            public string FastestBone = "-";
            public float MaxCrateSpeed, MaxCrateUp, MaxCrateHoriz;
            public float UprightSince = -1f; // event-relative time since when the body has stayed upright
            public float T;
            bool _crateTouched;
            float _prevCrateVy;
            public readonly StringBuilder Trace = new StringBuilder();

            public CrateLane(string label, Probe p, Rigidbody crate, float size)
            {
                Label = label; P = p; Crate = crate; Size = size;
                Begin();
            }

            /// <summary>Start measuring (the event happens now).</summary>
            public void Begin()
            {
                T = 0f;
                CrateStart = Crate != null ? Crate.position : Vector3.zero;
                PelvisStart = P.R.Pelvis.position;
                _prevCrateVy = Crate != null ? Crate.linearVelocity.y : 0f;
            }

            public bool Upright
            {
                get
                {
                    var r = P.R;
                    return !r.IsLimp && r.IsGrounded && Tilt(r.Pelvis) < MaxStandTiltDeg &&
                           Mathf.Abs(r.Pelvis.position.y - r.GroundPoint.y - r.StandHeight) < HeightTolerance;
                }
            }

            public void Sample()
            {
                T += Dt;
                var r = P.R;
                float h = r.Pelvis.position.y;
                float vy = r.Pelvis.linearVelocity.y;
                MaxHeight = Mathf.Max(MaxHeight, h);
                MinHeight = Mathf.Min(MinHeight, h);
                MaxPelvisVy = Mathf.Max(MaxPelvisVy, vy);
                MaxSupport = Mathf.Max(MaxSupport, r.SupportShare);
                if (r.IsGrounded) MaxGroundY = Mathf.Max(MaxGroundY, r.GroundPoint.y);
                foreach (var part in r.Parts)
                {
                    float v = part.Body.linearVelocity.magnitude;
                    if (v > MaxBone) { MaxBone = v; FastestBone = part.Id.ToString(); }
                }
                if (P.Arm != null && P.Arm.Sword != null)
                {
                    float v = P.Arm.Sword.Body.linearVelocity.magnitude;
                    if (v > MaxBone) { MaxBone = v; FastestBone = "Sword"; }
                }

                if (Crate != null)
                {
                    var cv = Crate.linearVelocity;
                    // Free fall loses g*dt of vy per step; anything better means something holds or pushes it.
                    if (!_crateTouched && cv.y > _prevCrateVy - 0.5f * 9.81f * Dt) _crateTouched = true;
                    _prevCrateVy = cv.y;
                    if (_crateTouched) MaxCrateSpeed = Mathf.Max(MaxCrateSpeed, cv.magnitude);
                    MaxCrateUp = Mathf.Max(MaxCrateUp, cv.y);
                    MaxCrateHoriz = Mathf.Max(MaxCrateHoriz, new Vector2(cv.x, cv.z).magnitude);
                }

                if (Upright) { if (UprightSince < 0f) UprightSince = T; }
                else UprightSince = -1f;

                int step = Mathf.RoundToInt(T / Dt);
                if (step % 15 == 0)
                {
                    Trace.Append($" t={N(T)}:h{N(h)}/vy{N(vy)}/tilt{N(Tilt(r.Pelvis), "F0")}/gp{N(r.GroundPoint.y)}/{(r.IsGrounded ? "G" : "-")}" +
                                 $"/sup{N(r.SupportShare)}/s{N(r.Strength)}");
                    if (Crate != null) Trace.Append($"/crate({N(Crate.position.y)},{N(Crate.position.z - CrateStart.z)},v{N(Crate.linearVelocity.magnitude)})");
                }
            }

            public string Summary()
            {
                var r = P.R;
                var moved = r.Pelvis.position - PelvisStart; moved.y = 0f;
                var crateMoved = Crate != null ? Crate.position - CrateStart : Vector3.zero;
                return $"{Label} (crate {N(Size)} m, {N(Crate != null ? Crate.mass : 0f, "F1")} kg): pelvis height [{N(MinHeight, "F3")}, {N(MaxHeight, "F3")}] (StandHeight {N(r.StandHeight)}), " +
                       $"max pelvis vy {N(MaxPelvisVy)} m/s, max support {N(MaxSupport)} of weight, highest ground seen {N(MaxGroundY, "F3")}, " +
                       $"max bone speed {N(MaxBone)} m/s ({FastestBone}); crate max speed after contact {N(MaxCrateSpeed)} (up {N(MaxCrateUp)}, horizontal {N(MaxCrateHoriz)}) m/s, " +
                       $"crate moved ({N(crateMoved.x)}, {N(crateMoved.y)}, {N(crateMoved.z)}); pelvis moved {N(moved.magnitude)} m; " +
                       $"end: height {N(r.Pelvis.position.y, "F3")} above ground {N(r.Pelvis.position.y - r.GroundPoint.y, "F3")}, tilt {N(Tilt(r.Pelvis), "F1")}, " +
                       $"grounded {r.IsGrounded}, limp {r.IsLimp}, upright since t={N(UprightSince)}";
            }
        }

        /// <summary>
        /// Adds every violation of one lane to <paramref name="failures"/> (all lanes are checked
        /// and listed together, not just the first broken number).
        /// </summary>
        static void CheckCrateLane(List<string> failures, CrateLane l, float heightAllowance,
            float crateSpeedLimit = MaxCrateSpeedLimit, float crateUpLimit = MaxCrateUpSpeed)
        {
            var r = l.P.R;
            void Check(bool ok, string what, float value, float limit)
            {
                if (!ok) failures.Add($"{l.Label}: {what} ({N(value, "F3")}, limit {N(limit, "F3")})");
            }
            Check(l.MaxHeight < r.StandHeight + heightAllowance, "pelvis went well above standing height", l.MaxHeight, r.StandHeight + heightAllowance);
            Check(l.MaxPelvisVy < MaxPelvisRiseSpeed, "pelvis launched upwards, m/s", l.MaxPelvisVy, MaxPelvisRiseSpeed);
            Check(l.MaxBone < MaxBoneSpeedLimit, $"a bone ({l.FastestBone}) reached an absurd speed, m/s", l.MaxBone, MaxBoneSpeedLimit);
            Check(l.MaxCrateSpeed < crateSpeedLimit, "crate flung, m/s", l.MaxCrateSpeed, crateSpeedLimit);
            Check(l.MaxCrateUp < crateUpLimit, "crate thrown upwards, m/s", l.MaxCrateUp, crateUpLimit);
            // Ends standing on the floor, upright.
            if (r.IsLimp) failures.Add($"{l.Label}: still limp");
            if (!r.IsGrounded) failures.Add($"{l.Label}: not grounded at the end");
            Check(Tilt(r.Pelvis) < MaxStandTiltDeg, "not upright at the end, deg", Tilt(r.Pelvis), MaxStandTiltDeg);
            Check(Mathf.Abs(r.Pelvis.position.y - r.StandHeight) < HeightTolerance, "not standing on the floor at the end, pelvis height",
                r.Pelvis.position.y, r.StandHeight);
            if (l.UprightSince < 0f) failures.Add($"{l.Label}: not upright at the end");
        }

        static void AssertNoFailures(List<string> failures, List<CrateLane> lanes)
        {
            if (failures.Count == 0) return;
            var sb = new StringBuilder();
            foreach (var f in failures) sb.AppendLine(f);
            sb.AppendLine("Measured:");
            foreach (var l in lanes) sb.AppendLine(l.Summary());
            Assert.Fail(sb.ToString());
        }

        [UnityTest]
        public IEnumerator Crates_WalkingIntoACrate_PushesIt_NoLaunch()
        {
            // (a) 0.5 m and (b) 0.9 m crates, unarmed and armed, each in a lane of its own. The
            // crate's near face starts 1 m in front of the pelvis; walk into it at walk speed for
            // 3.5 s (contact after about 0.4 s, so about 3 s of pushing), then stop for 2 s.
            //
            // Before the support rework the crate ended up under the pelvis, ProbeGround took its top for
            // ground and the support spring lifted the body onto it (pelvis up to 2.0 m with the 0.5 m crate,
            // 2.3 m with the 0.9 m one, support up to 20x body weight, rising at up to 5 m/s), then dropped it
            // again when the crate slid away; the kicked 0.5 m crate left at about 5.1 m/s.
            // Measured now (the armed lanes differ from run to run): the 0.9 m crate is pushed along
            // (4.4 - 5.5 m in the 3.5 s, at up to 2.9 m/s) with the pelvis within [0.84, 1.07] m; the 0.5 m
            // crate is knee high, so the body stumbles over and past it (pelvis within [0.70, 1.14] m, rising
            // at 1.8 m/s at most, crate knocked 1.6 - 2.8 m on at up to 2.9 m/s) and stands again. The floor
            // stays the ground throughout; the support force reaches its bound (4x the weight) for a moment
            // when the body comes down from the stumble.
            var lanes = new List<CrateLane>();
            float x = -7.5f;
            foreach (float size in new[] { 0.5f, 0.9f })
                foreach (bool armed in new[] { false, true })
                {
                    string label = $"walk into {N(size, "F1")} m crate {(armed ? "armed" : "unarmed")}";
                    var p = MakeProbe(label, new Vector3(x, 0f, -10f), 0f, armed);
                    var crate = MakeCrate($"Crate {label}", new Vector3(x, size * 0.5f + 0.01f, -10f + 1f + size * 0.5f), size);
                    lanes.Add(new CrateLane(label, p, crate, size));
                    x += 5f;
                }
            Physics.SyncTransforms();
            var probes = lanes.ConvertAll(l => l.P);

            yield return Run(probes, 1f);
            foreach (var l in lanes)
            {
                l.Begin();
                l.P.R.DesiredVelocity = Vector3.forward * 2.2f;
            }
            yield return Run(probes, 3.5f, _ => { foreach (var l in lanes) l.Sample(); });
            var walked = lanes.ConvertAll(l => l.P.R.Pelvis.position.z - l.PelvisStart.z);
            foreach (var l in lanes) l.P.R.DesiredVelocity = Vector3.zero;
            yield return Run(probes, 2f, _ => { foreach (var l in lanes) l.Sample(); });

            for (int i = 0; i < lanes.Count; i++)
            {
                Debug.Log($"[TEST] Crate {lanes[i].Summary()}; walked {N(walked[i])} m in 3.5 s (free walk would be {N(2.2f * 3.5f, "F1")})");
                Debug.Log($"[TEST] Crate trace {lanes[i].Label}:{lanes[i].Trace}");
            }
            var failures = new List<string>();
            foreach (var l in lanes) CheckCrateLane(failures, l, CrateStepAllowance);
            AssertNoFailures(failures, lanes);
        }

        [UnityTest]
        public IEnumerator Crates_GoingLimpAgainstACrate_ThenGettingUp_NoLaunch()
        {
            // (c) A 0.5 m crate right in front of / behind the character (its face 0.25 m from the
            // pelvis, clear of the feet), then SetLimp(true, 1.5): the body falls onto or against it
            // and gets up again. The no-crate lanes are the reference: the same knockdown on a bare floor.
            //
            // Measured: with the crate in front the body ends lying flat (pelvis 0.10 m); with it behind,
            // or with no crate, it ends half sitting (pelvis 0.19 - 0.45 m). Either way it is supported
            // while down and gets up at 1.3 - 1.9 m/s with 1.5 - 1.6x its weight, overshooting StandHeight
            // by at most 6 cm, and never takes the crate for ground. (Before the support rework a body
            // lying flat was not grounded, the probe sphere started inside the floor, and got up at
            // 3.7 - 3.8 m/s with 5.2 - 5.6x its weight.) Getting up from flat on the back and on the front
            // without a crate is in SupportPlayModeTests.
            var lanes = new List<CrateLane>();
            float x = -12.5f;
            const float size = 0.5f;
            foreach (bool armed in new[] { false, true })
                foreach (float side in new[] { 1f, -1f, 0f })
                {
                    string where = side > 0f ? "with crate in front" : side < 0f ? "with crate behind" : "without crate";
                    string label = $"limp {where} {(armed ? "armed" : "unarmed")}";
                    var p = MakeProbe(label, new Vector3(x, 0f, 8f), 0f, armed);
                    var crate = side == 0f ? null
                        : MakeCrate($"Crate {label}", new Vector3(x, size * 0.5f + 0.01f, 8f + side * (0.25f + size * 0.5f)), size);
                    lanes.Add(new CrateLane(label, p, crate, side == 0f ? 0f : size));
                    x += 5f;
                }
            Physics.SyncTransforms();
            var probes = lanes.ConvertAll(l => l.P);

            yield return Run(probes, 1f);
            foreach (var l in lanes)
            {
                l.Begin();
                l.P.R.SetLimp(true, 1.5f);
            }
            float minHeight = float.MaxValue;
            yield return Run(probes, 6f, _ =>
            {
                foreach (var l in lanes)
                {
                    l.Sample();
                    minHeight = Mathf.Min(minHeight, l.P.R.Pelvis.position.y);
                }
            });

            foreach (var l in lanes)
            {
                Debug.Log($"[TEST] Crate {l.Summary()}");
                Debug.Log($"[TEST] Crate trace {l.Label}:{l.Trace}");
            }
            Assert.That(minHeight, Is.LessThan(0.6f), "Nobody actually fell");
            var failures = new List<string>();
            foreach (var l in lanes)
            {
                CheckCrateLane(failures, l, CrateStepAllowance);
                // Limp for 1.5 s, RecoverTime 1.2 s: up for good within 4.5 s of the knockdown.
                if (l.UprightSince >= 4.5f) failures.Add($"{l.Label}: took too long to get up (upright since {N(l.UprightSince)} s, limit 4.5)");
                // The crate is never taken for ground under a body that lies against it.
                if (l.MaxGroundY > 0.05f) failures.Add($"{l.Label}: stood on the crate (ground seen at {N(l.MaxGroundY, "F3")} m)");
            }
            AssertNoFailures(failures, lanes);
        }

        [UnityTest]
        public IEnumerator Crates_SmallCrateDroppedOnTheHead_NoLaunch()
        {
            // (d) A 0.4 m crate dropped onto the head of a standing character. The head's top is at
            // about 1.85 m, so a crate "at 2 m" barely falls: two heights, its underside 2.0 m above
            // the floor (falls about 0.15 m) and 2.0 m above the top of the head (hits at about 6 m/s).
            // Dropped a little off centre (5 cm forward) so it does not balance on the head.
            var lanes = new List<CrateLane>();
            var probes = new List<Probe>();
            var dropAbove = new List<float>();
            float x = -7.5f;
            foreach (float above in new[] { 0f, 2f })
                foreach (bool armed in new[] { false, true })
                {
                    string label = $"crate dropped {(above > 0f ? "2 m above the head" : "from 2 m")} {(armed ? "armed" : "unarmed")}";
                    probes.Add(MakeProbe(label, new Vector3(x, 0f, 16f), 0f, armed));
                    dropAbove.Add(above);
                    x += 5f;
                }
            yield return Run(probes, 1f);

            const float size = 0.4f;
            for (int i = 0; i < probes.Count; i++)
            {
                var head = probes[i].R.Part(BodyPartId.Head);
                float headTop = float.MinValue;
                foreach (var c in head.GetComponentsInChildren<Collider>()) headTop = Mathf.Max(headTop, c.bounds.max.y);
                float bottom = dropAbove[i] > 0f ? headTop + dropAbove[i] : 2f;
                var hp = head.Body.position;
                var crate = MakeCrate($"Crate {probes[i].Label}", new Vector3(hp.x, bottom + size * 0.5f, hp.z + 0.05f), size);
                Debug.Log($"[TEST] Crate drop setup {probes[i].Label}: head top {N(headTop, "F3")}, crate underside {N(bottom, "F3")}");
                lanes.Add(new CrateLane(probes[i].Label, probes[i], crate, size));
            }
            Physics.SyncTransforms();
            yield return Run(probes, 4f, _ => { foreach (var l in lanes) l.Sample(); });

            foreach (var l in lanes)
            {
                Debug.Log($"[TEST] Crate {l.Summary()}");
                Debug.Log($"[TEST] Crate trace {l.Label}:{l.Trace}");
            }
            // The crate arrives at up to about 6.3 m/s; it may keep that speed going sideways off a
            // shoulder but must not come away faster than it came in, nor bounce high.
            var failures = new List<string>();
            foreach (var l in lanes) CheckCrateLane(failures, l, 0.1f, crateSpeedLimit: 7.5f, crateUpLimit: 3f);
            AssertNoFailures(failures, lanes);
        }
    }
}
