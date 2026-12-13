using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Net;
using Phazeless.Sandbox;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The skeleton in the real sandbox arena, offline: how many there are and where they stand,
    /// what they look like, the fight with the arena's own player, and who gets up again after
    /// being killed. The player is driven by a script (ScriptedIntentBot) in the place of the
    /// keyboard and mouse; every blow is a real collision of a blade with a body.
    /// </summary>
    public class SkeletonSandboxPlayModeTests
    {
        const float Dt = 1f / 60f;
        const string SandboxScenePath = "Assets/_Phazeless/Scenes/Sandbox.unity";

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        Scene _scene, _loadedScene;
        readonly List<string> _errors = new List<string>();

        static string N(float v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);
        static string N(double v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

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
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            _errors.Clear();
            Application.logMessageReceived += OnLog;

            // An empty scene of our own: everything the bootstrap creates lands in it and goes with it.
            _scene = SceneManager.CreateScene("Skeleton Sandbox Test");
            SceneManager.SetActiveScene(_scene);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Application.logMessageReceived -= OnLog;
            if (_loadedScene.IsValid() && _loadedScene.isLoaded)
            {
                // As SandboxPlayModeTests: the Sandbox scene was loaded in Single mode and may be the only one left.
                if (SceneManager.sceneCount == 1 || SceneManager.GetActiveScene() == _loadedScene)
                    SceneManager.SetActiveScene(SceneManager.CreateScene("After Skeleton Sandbox Test"));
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

        // ------------------------------------------------------------------ helpers

        /// <summary>The arena made from code, as the other tests make it, with this many skeletons asked for before it is built.</summary>
        static SandboxBootstrap MakeArena(int skeletons, System.Action<SandboxBootstrap> configure = null)
        {
            var go = new GameObject("Sandbox");
            go.SetActive(false); // set the fields before Awake builds the arena
            var bootstrap = go.AddComponent<SandboxBootstrap>();
            bootstrap.SkeletonCount = skeletons;
            configure?.Invoke(bootstrap);
            go.SetActive(true);
            return bootstrap;
        }

        static float Flat(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0f;
            return Vector3.Distance(a, b);
        }

        static Vector3 PelvisOf(GameObject character) => character.GetComponent<ActiveRagdoll>().Pelvis.position;

        static IEnumerator Run(float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        static IEnumerator RunUntil(System.Func<bool> condition, float gameSeconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + gameSeconds;
            while (!condition() && Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        /// <summary>
        /// The script in the place of the keyboard and mouse for the arena's own player, the way
        /// -phazelessBot does it offline: PlayerController only captures, the bot's intent is the
        /// one applied each frame.
        /// </summary>
        static ScriptedIntentBot TakeOver(GameObject player)
        {
            player.GetComponent<PlayerController>().ApplyLocally = false;
            var bot = player.AddComponent<ScriptedIntentBot>();
            bot.ApplyLocally = true;
            return bot;
        }

        /// <summary>Walk towards a point until within <paramref name="stopAt"/> of it, then stand.</summary>
        static IEnumerator WalkTo(ScriptedIntentBot bot, GameObject who, Vector3 point, float stopAt = 0.4f, float within = 15f)
        {
            yield return RunUntil(() => Flat(PelvisOf(who), point) <= stopAt, within, () =>
            {
                var to = point - PelvisOf(who);
                bot.Script = new BotScript { Direction = new Vector2(to.x, to.z), WalkSeconds = 1e6f };
            });
            bot.Script = new BotScript();
        }

        sealed class BlowLog
        {
            public readonly List<string> Lines = new List<string>();
            public readonly Dictionary<Health, int> BladeBlows = new Dictionary<Health, int>();
            public readonly Dictionary<Health, int> DamageEvents = new Dictionary<Health, int>();
            public readonly Dictionary<Health, float> Lost = new Dictionary<Health, float>();

            public void Watch(GameObject character)
            {
                var health = character.GetComponent<Health>();
                DamageEvents[health] = 0;
                Lost[health] = 0f;
                if (!BladeBlows.ContainsKey(health)) BladeBlows[health] = 0;
                health.Damaged += (hit, final) =>
                {
                    DamageEvents[health]++;
                    Lost[health] += final;
                };
                var arm = character.GetComponent<SwordArmController>();
                if (arm == null || arm.Sword == null) return;
                var brain = character.GetComponent<SkeletonBrain>();
                arm.Sword.Hit += (hit, target, final) =>
                {
                    BladeBlows[target] = (BladeBlows.TryGetValue(target, out int n) ? n : 0) + 1;
                    Lines.Add($"t={N(Time.timeAsDouble)} {character.name} -> {target.name} {hit.Part} base {N(hit.Damage, "F1")} final {N(final, "F1")}" +
                              (brain != null ? $" in {brain.Phase}" : ""));
                };
            }

            public int Blows(GameObject on) => BladeBlows.TryGetValue(on.GetComponent<Health>(), out int n) ? n : 0;
            public int Events(GameObject on) => DamageEvents[on.GetComponent<Health>()];
            public string Describe() => Lines.Count > 0 ? "\n    " + string.Join("\n    ", Lines) : " none";
        }

        void AssertNoErrors(string test)
        {
            Debug.Log($"[TEST] {test}: {_errors.Count} error log(s) during the test" + (_errors.Count > 0 ? ": " + string.Join(" | ", _errors) : ""));
            Assert.IsEmpty(_errors, "errors were logged");
        }

        // ------------------------------------------------------------------ how many, where, what they look like

        [UnityTest]
        public IEnumerator Arena_MadeFromCode_HasNoSkeleton_AndThePlayerIsOfThePlayersSide_WithARespawn()
        {
            var bootstrapGo = new GameObject("Sandbox");
            var bootstrap = bootstrapGo.AddComponent<SandboxBootstrap>(); // as the other fixtures make it
            yield return null;

            Assert.AreEqual(0, bootstrap.SkeletonCount, "an arena made from code asks for skeletons");
            Assert.AreEqual(0, bootstrap.Skeletons.Count);
            Assert.IsEmpty(Object.FindObjectsByType<SkeletonBrain>(), "there is a skeleton in an arena that asked for none");
            foreach (var health in CharacterRegistry.All)
                Assert.AreNotEqual(Faction.Undead, health.Faction, $"{health.name} is undead");

            var player = bootstrap.Player.GetComponent<Health>();
            Assert.AreEqual(Faction.Players, player.Faction);
            Assert.AreEqual(SandboxBootstrap.PlayerRespawnDelay, player.RespawnDelay);
            Assert.AreEqual(SandboxNetwork.PlayerRespawnDelay, SandboxBootstrap.PlayerRespawnDelay, "the offline player gets up after a different time than a player in a session");
            Assert.AreEqual(Faction.Neutral, bootstrap.Dummy.GetComponent<Health>().Faction);
            Assert.AreEqual(3f, bootstrap.Dummy.GetComponent<Health>().RespawnDelay);
            CollectionAssert.Contains(CharacterRegistry.All, player);
            CollectionAssert.Contains(CharacterRegistry.All, bootstrap.Dummy.GetComponent<Health>());
            AssertNoErrors("arena from code");
        }

        [UnityTest]
        public IEnumerator SandboxScene_HasOneSkeleton_BoneWhite_OutOfRange_AndItLeavesTheIdlePlayerAlone()
        {
            bool loaded = false;
            void OnLoaded(Scene s, LoadSceneMode mode)
            {
                if (s.path != SandboxScenePath) return;
                _loadedScene = s;
                loaded = true;
            }
            SceneManager.sceneLoaded += OnLoaded;
            try
            {
                SceneManager.LoadScene(SandboxScenePath, LoadSceneMode.Single);
                for (int i = 0; i < 300 && !loaded; i++) yield return null;
            }
            finally { SceneManager.sceneLoaded -= OnLoaded; }
            Assert.IsTrue(loaded, $"{SandboxScenePath} did not load");
            var bootstrap = Object.FindAnyObjectByType<SandboxBootstrap>();
            Assert.IsNotNull(bootstrap, "The Sandbox scene has no SandboxBootstrap");
            yield return null; // Start: the swords are built
            yield return null;

            Assert.AreEqual(1, bootstrap.SkeletonCount, "the Sandbox scene does not ask for one skeleton");
            Assert.AreEqual(1, bootstrap.Skeletons.Count);
            var skeleton = bootstrap.Skeletons[0];
            Assert.AreEqual("Skeleton", skeleton.name);
            Assert.AreEqual(_loadedScene, skeleton.scene, "the skeleton was not created in the Sandbox scene");
            var brain = skeleton.GetComponent<SkeletonBrain>();
            var health = skeleton.GetComponent<Health>();
            var ragdoll = skeleton.GetComponent<ActiveRagdoll>();
            var arm = skeleton.GetComponent<SwordArmController>();
            Assert.IsNotNull(brain, "the skeleton has no brain");
            Assert.IsNotNull(arm, "the skeleton has no sword arm");
            Assert.IsNotNull(arm.Sword, "the skeleton has no sword");
            Assert.IsNotNull(skeleton.GetComponent<CharacterIntentDriver>());
            Assert.IsNull(skeleton.GetComponent<PlayerController>(), "the skeleton listens to the keyboard");
            Assert.AreEqual(Faction.Undead, health.Faction);
            Assert.AreEqual(SkeletonBuilder.DefaultMaxHealth, health.MaxHealth);
            Assert.AreEqual(health.MaxHealth, health.Current);
            Assert.AreEqual(SandboxBootstrap.DefaultSkeletonRespawnDelay, health.RespawnDelay);

            // The same body as the player's: only the colours differ.
            var player = bootstrap.Player.GetComponent<ActiveRagdoll>();
            Assert.AreEqual(player.Parts.Length, ragdoll.Parts.Length);
            for (int i = 0; i < ragdoll.Parts.Length; i++)
            {
                Assert.AreEqual(player.Parts[i].Body.mass, ragdoll.Parts[i].Body.mass, $"mass of {ragdoll.Parts[i].Id}");
                Assert.AreEqual(player.Parts[i].transform.localScale, ragdoll.Parts[i].transform.localScale, $"size of {ragdoll.Parts[i].Id}");
            }
            Assert.AreEqual(player.TotalMass, ragdoll.TotalMass, 1e-4f);
            Assert.AreEqual(bootstrap.Player.GetComponent<SwordArmController>().Sword.Body.mass, arm.Sword.Body.mass);

            // Bone white all over, in copies of the lit material asset (which is what a player build has).
            var baseMat = Resources.Load<Material>(RuntimeMaterials.BaseResourcePath);
            Assert.IsNotNull(baseMat);
            Assert.AreEqual(SkeletonBuilder.BoneColor, ragdoll.ClothesColor);
            Assert.AreEqual(SkeletonBuilder.BoneColor, ragdoll.SkinColor);
            int boneRenderers = 0;
            var wrong = new List<string>();
            foreach (var part in ragdoll.Parts)
            {
                foreach (var r in part.GetComponentsInChildren<Renderer>())
                {
                    // The sword hangs under the hand: its blade is steel, the rest of what is there is bone.
                    if (r.transform.IsChildOf(arm.Sword.transform)) continue;
                    boneRenderers++;
                    var m = r.sharedMaterial;
                    if (m == null || m.shader != baseMat.shader || m.name != baseMat.name) wrong.Add($"{r.name}: not the lit material");
                    else if (m.color != SkeletonBuilder.BoneColor) wrong.Add($"{r.name}: colour {m.color}");
                }
            }
            foreach (var r in arm.Sword.GetComponentsInChildren<Renderer>())
            {
                var m = r.sharedMaterial;
                if (m == null || m.shader != baseMat.shader || m.name != baseMat.name) wrong.Add($"sword {r.name}: not the lit material");
            }
            Assert.That(boneRenderers, Is.GreaterThanOrEqualTo(ragdoll.Parts.Length), "too few renderers on the skeleton");
            Assert.IsEmpty(wrong, "skeleton renderers:\n" + string.Join("\n", wrong));
            Assert.AreNotEqual(player.ClothesColor, ragdoll.ClothesColor, "the skeleton wears the player's clothes");

            // Where it stands: its first spawn point, out of range of the player at the origin.
            var at = ragdoll.Pelvis.position;
            float toPlayer = Flat(at, player.Pelvis.position);
            float fromSpawn = Flat(at, SandboxBootstrap.SkeletonSpawns[0]);
            float nearestCrate = float.MaxValue;
            foreach (var crate in bootstrap.Crates) nearestCrate = Mathf.Min(nearestCrate, Flat(crate.position, at));
            Assert.That(toPlayer, Is.GreaterThan(brain.AggroRange + 2f), "the skeleton stands within reach of its aggro range of the player's spawn point");
            Assert.That(Flat(at, SandboxBootstrap.DummyPosition), Is.GreaterThan(3f));
            Assert.That(Vector3.Angle(ragdoll.FacingDirection, -new Vector3(at.x, 0f, at.z)), Is.LessThan(20f), "the skeleton does not face the middle of the arena");

            // The player does nothing: the skeleton does nothing either, and nobody is hurt.
            var blows = new BlowLog();
            blows.Watch(skeleton);
            blows.Watch(bootstrap.Player);
            blows.Watch(bootstrap.Dummy);
            int busy = 0;
            float minHeight = float.MaxValue;
            yield return Run(6f, () =>
            {
                if (brain.Phase != SkeletonPhase.Idle || brain.LastIntent.Attack || brain.LastIntent.Move != Vector2.zero) busy++;
                minHeight = Mathf.Min(minHeight, ragdoll.Pelvis.position.y);
            });
            Debug.Log($"[TEST] sandbox scene skeleton: at {at} ({N(fromSpawn)} m from its spawn point, {N(toPlayer)} m from the player, nearest crate {N(nearestCrate)} m), " +
                      $"{boneRenderers} bone renderers, {busy} busy frame(s) in 6 s, pelvis never below {N(minHeight)} m, moved {N(Flat(at, ragdoll.Pelvis.position))} m");
            Assert.AreEqual(0, busy, "the skeleton did something with the player idle at the spawn point");
            Assert.IsNull(brain.Target);
            Assert.AreEqual(0, blows.Lines.Count, "a blow landed:" + blows.Describe());
            Assert.AreEqual(100f, bootstrap.Player.GetComponent<Health>().Current);
            Assert.AreEqual(health.MaxHealth, health.Current);
            Assert.That(minHeight, Is.GreaterThan(ragdoll.StandHeight - 0.06f), "the skeleton does not stand");
            Assert.That(Flat(at, ragdoll.Pelvis.position), Is.LessThan(0.15f), "the skeleton wandered off");
            AssertNoErrors("sandbox scene skeleton");
        }

        [UnityTest]
        public IEnumerator SetSkeletonCount_MakesAndRemovesThemAtOnce_EachAtAFreeSpotOutOfRange()
        {
            var bootstrap = MakeArena(0);
            yield return null;
            Assert.AreEqual(0, bootstrap.Skeletons.Count);

            bootstrap.SetSkeletonCount(SandboxBootstrap.MaxSkeletons);
            Assert.AreEqual(SandboxBootstrap.MaxSkeletons, bootstrap.Skeletons.Count);
            yield return Run(2f);

            var places = new List<Vector3>();
            var names = new HashSet<string>();
            var seeds = new HashSet<int>();
            var report = new System.Text.StringBuilder();
            for (int i = 0; i < bootstrap.Skeletons.Count; i++)
            {
                var skeleton = bootstrap.Skeletons[i];
                var ragdoll = skeleton.GetComponent<ActiveRagdoll>();
                var at = ragdoll.Pelvis.position;
                float moved = Flat(at, SandboxBootstrap.SkeletonSpawns[i]);
                report.Append($"\n    {skeleton.name}: spawn {SandboxBootstrap.SkeletonSpawns[i]}, stands {N(moved)} m from it, {N(Flat(at, Vector3.zero))} m from the origin, height {N(at.y)}");
                Assert.IsTrue(names.Add(skeleton.name), "two skeletons with one name");
                Assert.IsTrue(seeds.Add(skeleton.GetComponent<SkeletonBrain>().Seed), "two skeletons with one seed");
                Assert.AreEqual(Faction.Undead, skeleton.GetComponent<Health>().Faction);
                Assert.That(at.y, Is.EqualTo(ragdoll.StandHeight).Within(0.08f), $"{skeleton.name} does not stand");
                Assert.That(moved, Is.LessThan(4.5f), $"{skeleton.name} is nowhere near its spawn point");
                foreach (var spawn in new NetWorld().PlayerSpawns)
                    Assert.That(Flat(at, spawn), Is.GreaterThan(skeleton.GetComponent<SkeletonBrain>().AggroRange + 1f), $"{skeleton.name} stands in range of the player spawn point {spawn}");
                foreach (var other in places)
                    Assert.That(Flat(at, other), Is.GreaterThan(1.5f), $"{skeleton.name} stands in another skeleton");
                Assert.AreEqual(SkeletonPhase.Idle, skeleton.GetComponent<SkeletonBrain>().Phase, $"{skeleton.name} found something to do");
                places.Add(at);
            }
            Debug.Log($"[TEST] skeleton spawn points, seed {bootstrap.RandomSeed}:{report}");
            Assert.AreEqual(100f, bootstrap.Player.GetComponent<Health>().Current);

            // Fewer: the old ones go at once, out of the registry too.
            var old = new List<GameObject>(bootstrap.Skeletons);
            bootstrap.SetSkeletonCount(1);
            Assert.AreEqual(1, bootstrap.Skeletons.Count);
            int undead = 0;
            foreach (var health in CharacterRegistry.All)
                if (health.Faction == Faction.Undead) undead++;
            Assert.AreEqual(1, undead, "removed skeletons are still in the registry");
            yield return null;
            foreach (var skeleton in old) Assert.IsTrue(skeleton == null, "a removed skeleton was not destroyed");

            bootstrap.SetSkeletonCount(0);
            Assert.AreEqual(0, bootstrap.Skeletons.Count);
            yield return null;
            Assert.IsEmpty(Object.FindObjectsByType<SkeletonBrain>());

            // The number is clamped, and the command line knows the option.
            bootstrap.SetSkeletonCount(1000, rebuildNow: false);
            Assert.AreEqual(SandboxBootstrap.MaxSkeletons, bootstrap.SkeletonCount);
            Assert.AreEqual(0, bootstrap.Skeletons.Count, "rebuildNow: false made skeletons");
            Assert.IsTrue(SandboxNetworkCli.HasOptions(new[] { "game.exe", "-phazelessSkeletons", "0" }));
            AssertNoErrors("skeleton count");
        }

        // ------------------------------------------------------------------ where a skeleton may be put

        /// <summary>The "left out" lines the arena logs for skeletons it found no place for.</summary>
        sealed class LeftOut : System.IDisposable
        {
            public readonly List<string> Lines = new List<string>();
            public LeftOut() => Application.logMessageReceived += OnLog;
            public void Dispose() => Application.logMessageReceived -= OnLog;
            void OnLog(string message, string stackTrace, LogType type)
            {
                if (message.StartsWith("[Phazeless] skeleton ") && message.Contains(" left out")) Lines.Add(message);
            }
        }

        /// <summary>A thin plate at chest height: nobody can be put under it, and it pushes nothing about.</summary>
        static GameObject MakePlate(float xMin, float xMax, float zMin, float zMax)
        {
            var plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.name = "Plate";
            plate.transform.position = new Vector3((xMin + xMax) * 0.5f, 1.05f, (zMin + zMax) * 0.5f);
            plate.transform.localScale = new Vector3(xMax - xMin, 0.3f, zMax - zMin);
            Physics.SyncTransforms();
            return plate;
        }

        /// <summary>What every skeleton the arena made has to satisfy, wherever it was put.</summary>
        static void AssertStandsWhereASkeletonMay(SandboxBootstrap bootstrap, GameObject skeleton, System.Text.StringBuilder report)
        {
            var ragdoll = skeleton.GetComponent<ActiveRagdoll>();
            var at = ragdoll.Pelvis.position;
            float limit = bootstrap.ArenaSize * 0.5f - 1.5f;
            report.Append($"\n    {skeleton.name}: at ({N(at.x)}, {N(at.z)}), {N(Flat(at, Vector3.zero))} m from the middle, height {N(at.y)}");
            Assert.That(at.y, Is.EqualTo(ragdoll.StandHeight).Within(0.08f), $"{skeleton.name} does not stand (inside something, or over the edge)");
            Assert.That(Mathf.Abs(at.x), Is.LessThan(limit + 0.1f), $"{skeleton.name} is not 1.5 m inside the walls");
            Assert.That(Mathf.Abs(at.z), Is.LessThan(limit + 0.1f), $"{skeleton.name} is not 1.5 m inside the walls");
            Assert.That(Flat(at, Vector3.zero), Is.GreaterThan(SandboxBootstrap.SkeletonKeepOut - 0.1f), $"{skeleton.name} is nearer to the middle than a skeleton is put");
            foreach (var spawn in new NetWorld().PlayerSpawns)
                Assert.That(Flat(at, spawn), Is.GreaterThan(skeleton.GetComponent<SkeletonBrain>().AggroRange + 1f), $"{skeleton.name} stands in range of the player spawn point {spawn}");
            Assert.AreEqual(SkeletonPhase.Idle, skeleton.GetComponent<SkeletonBrain>().Phase, $"{skeleton.name} found something to do");
            Assert.IsNull(skeleton.GetComponent<SkeletonBrain>().Target);
        }

        [UnityTest]
        public IEnumerator Skeleton_WhoseSpawnPointIsTaken_IsPutAtTheNearestPlaceStillOutOfRangeOfThePlayers()
        {
            Assert.That(SandboxBootstrap.SkeletonKeepOut, Is.GreaterThanOrEqualTo(SkeletonBrain.DefaultAggroRange + 2.5f));
            foreach (var spawn in SandboxBootstrap.SkeletonSpawns)
                Assert.That(new Vector2(spawn.x, spawn.z).magnitude, Is.GreaterThan(SandboxBootstrap.SkeletonKeepOut), $"the spawn point {spawn} is itself too near the middle");

            var bootstrap = MakeArena(0, b => b.CrateCount = 0);
            yield return null;
            // Over the first spawn point (4, 8) and everything north and east of it. The free
            // places nearest to it are towards the middle of the arena: (4, 5), 6.4 m from it,
            // is the first of them and inside a skeleton's range of a player who has just appeared.
            MakePlate(1.6f, 12f, 5.7f, 14f);
            Assert.IsFalse(bootstrap.IsFree(SandboxBootstrap.SkeletonSpawns[0]), "the spawn point is not taken: this test does not test what it is for");
            Assert.IsTrue(bootstrap.IsFree(new Vector3(4f, 0f, 5f)), "(4, 5) is not free: this test does not test what it is for");

            using var leftOut = new LeftOut();
            bootstrap.SetSkeletonCount(1);
            Assert.AreEqual(1, bootstrap.Skeletons.Count, "the skeleton was not made");
            var feet = bootstrap.Skeletons[0].transform.position;
            yield return Run(2f);

            var report = new System.Text.StringBuilder();
            AssertStandsWhereASkeletonMay(bootstrap, bootstrap.Skeletons[0], report);
            Debug.Log($"[TEST] skeleton whose spawn point is taken: put at ({N(feet.x)}, {N(feet.z)}), {N(Flat(feet, SandboxBootstrap.SkeletonSpawns[0]))} m from its spawn point;{report}");
            Assert.That(Flat(feet, SandboxBootstrap.SkeletonSpawns[0]), Is.LessThan(4.1f), "it was put nowhere near its spawn point");
            Assert.IsEmpty(leftOut.Lines);
            Assert.AreEqual(100f, bootstrap.Player.GetComponent<Health>().Current);
            AssertNoErrors("skeleton whose spawn point is taken");
        }

        [UnityTest]
        public IEnumerator Skeleton_WithNoPlaceToStand_IsLeftOut_WithOneLineInTheLog()
        {
            var bootstrap = MakeArena(0, b => b.CrateCount = 0);
            yield return null;
            // Over everything within 4 m of the first spawn point (4, 8), but for (4, 4): which
            // is free, and 5.7 m from the middle, where a player appears.
            MakePlate(-0.6f, 8.6f, 4.6f, 12.6f);
            Assert.IsTrue(bootstrap.IsFree(new Vector3(4f, 0f, 4f)), "(4, 4) is not free: this test does not test what it is for");

            using var leftOut = new LeftOut();
            bootstrap.SetSkeletonCount(2);
            yield return Run(2f);
            var report = new System.Text.StringBuilder();
            foreach (var skeleton in bootstrap.Skeletons) AssertStandsWhereASkeletonMay(bootstrap, skeleton, report);
            Debug.Log($"[TEST] skeleton with no place to stand: {bootstrap.Skeletons.Count} skeleton(s) made, log: {string.Join(" | ", leftOut.Lines)};{report}");
            Assert.AreEqual(1, bootstrap.Skeletons.Count, "the first skeleton has no place to stand, the second has");
            Assert.AreEqual(1, Object.FindObjectsByType<SkeletonBrain>().Length);
            Assert.That(Flat(bootstrap.Skeletons[0].transform.position, SandboxBootstrap.SkeletonSpawns[1]), Is.LessThan(0.01f), "the second skeleton is not at its own spawn point");
            Assert.AreEqual("Skeleton 2", bootstrap.Skeletons[0].name);
            Assert.AreEqual(1, leftOut.Lines.Count, "one line in the log for the skeleton that was left out");
            StringAssert.Contains("skeleton 1 left out", leftOut.Lines[0]);
            Assert.AreEqual(100f, bootstrap.Player.GetComponent<Health>().Current, "the player was hurt");
            AssertNoErrors("skeleton with no place to stand");
        }

        IEnumerator SmallerArena(float size, int expected)
        {
            using var leftOut = new LeftOut();
            var bootstrap = MakeArena(SandboxBootstrap.MaxSkeletons, b => { b.ArenaSize = size; b.CrateCount = 0; });
            yield return Run(2f);
            var report = new System.Text.StringBuilder();
            foreach (var skeleton in bootstrap.Skeletons) AssertStandsWhereASkeletonMay(bootstrap, skeleton, report);
            var brains = Object.FindObjectsByType<SkeletonBrain>();
            foreach (var brain in brains)
                Assert.That(brain.GetComponent<ActiveRagdoll>().Pelvis.position.y, Is.GreaterThan(0.5f), $"{brain.name} is falling");
            Debug.Log($"[TEST] arena of {N(size, "F0")} m: {bootstrap.Skeletons.Count} of {SandboxBootstrap.MaxSkeletons} skeletons made, {leftOut.Lines.Count} left out;{report}\n    " + string.Join("\n    ", leftOut.Lines));
            Assert.AreEqual(expected, bootstrap.Skeletons.Count, $"skeletons in an arena of {size} m");
            Assert.AreEqual(expected, brains.Length);
            Assert.AreEqual(SandboxBootstrap.MaxSkeletons - expected, leftOut.Lines.Count, "one line in the log for each skeleton that was left out");
            Assert.AreEqual(100f, bootstrap.Player.GetComponent<Health>().Current, "the player was hurt");
            AssertNoErrors($"arena of {size} m");
        }

        /// <summary>
        /// 20 m: four of the eight spawn points are less than 1.5 m from the walls or beyond
        /// them; two of those have no place near them that is inside and far enough from the middle.
        /// </summary>
        [UnityTest]
        public IEnumerator InASmallerArena_SkeletonsArePutInsideTheWalls_OrLeftOut() => SmallerArena(20f, 6);

        /// <summary>
        /// 16 m: six spawn points are beyond the walls, where there is no floor, and no place
        /// inside is as far from the middle as a skeleton has to be: none is made.
        /// </summary>
        [UnityTest]
        public IEnumerator InAnArenaTooSmallForThem_NoSkeletonIsMade_NoneOutsideTheWalls() => SmallerArena(16f, 0);

        // ------------------------------------------------------------------ the fight in the arena

        [UnityTest]
        public IEnumerator Arena_PlayerWhoComesNear_IsKilledByTheSkeleton_GetsUpAfterTheRespawnDelay_AndIsAttackedAgain()
        {
            var bootstrap = MakeArena(1);
            yield return null;
            yield return null;
            var playerGo = bootstrap.Player;
            var skeletonGo = bootstrap.Skeletons[0];
            var player = playerGo.GetComponent<Health>();
            var playerBody = playerGo.GetComponent<ActiveRagdoll>();
            var brain = skeletonGo.GetComponent<SkeletonBrain>();
            var blows = new BlowLog();
            blows.Watch(skeletonGo);
            blows.Watch(playerGo);
            blows.Watch(bootstrap.Dummy);
            int died = 0, revived = 0;
            double diedAt = -1, revivedAt = -1;
            player.Died += () => { died++; diedAt = Time.timeAsDouble; };
            player.Revived += () => { revived++; revivedAt = Time.timeAsDouble; };

            // Idle at the origin: left alone.
            yield return Run(2f);
            Assert.AreEqual(SkeletonPhase.Idle, brain.Phase);

            // The player walks into the skeleton's range and stops there.
            var bot = TakeOver(playerGo);
            double setOff = Time.timeAsDouble, noticedAt = -1, firstBlowAt = -1;
            float noticedDistance = -1f;
            void Watch()
            {
                if (noticedAt < 0 && brain.Target == player)
                {
                    noticedAt = Time.timeAsDouble;
                    noticedDistance = Flat(PelvisOf(skeletonGo), PelvisOf(playerGo));
                }
                if (firstBlowAt < 0 && blows.Blows(playerGo) > 0) firstBlowAt = Time.timeAsDouble;
            }
            yield return RunUntil(() => Flat(PelvisOf(playerGo), new Vector3(2f, 0f, 4f)) <= 0.4f, 15f, () =>
            {
                var to = new Vector3(2f, 0f, 4f) - PelvisOf(playerGo);
                bot.Script = new BotScript { Direction = new Vector2(to.x, to.z), WalkSeconds = 1e6f };
                Watch();
            });
            bot.Script = new BotScript();
            yield return RunUntil(() => player.IsDead, 60f, Watch);
            Assert.That(noticedAt, Is.GreaterThanOrEqualTo(0), "the skeleton never noticed the player who walked up to it");
            Assert.That(firstBlowAt, Is.GreaterThanOrEqualTo(0), "the skeleton never hit the player");
            Assert.IsTrue(player.IsDead, $"the skeleton did not kill the idle player in 60 s (health {player.Current})");
            Assert.AreEqual(1, died);
            Assert.AreEqual(blows.Blows(playerGo), blows.Events(playerGo), "the player took damage that was not a blow of a blade");
            Assert.AreEqual(skeletonGo.GetComponent<Health>().MaxHealth, skeletonGo.GetComponent<Health>().Current, "the idle player hurt the skeleton");
            int blowsToKill = blows.Blows(playerGo);
            var fellAt = PelvisOf(playerGo);

            // Dead: the skeleton lets it be. Then the player gets up by itself, where it fell.
            int attacksAtDeath = brain.AttacksStarted;
            float lowest = float.MaxValue;
            int attackFramesOnTheDead = 0;
            yield return RunUntil(() => revived > 0, SandboxBootstrap.PlayerRespawnDelay + 3f, () =>
            {
                if (revived > 0) return;
                lowest = Mathf.Min(lowest, PelvisOf(playerGo).y);
                // The cut that killed may still be on its way out; nothing new may begin.
                if (brain.Phase == SkeletonPhase.WindUp) attackFramesOnTheDead++;
            });
            Assert.AreEqual(1, revived, "the dead offline player did not get up");
            double downFor = revivedAt - diedAt;
            Assert.AreEqual(attacksAtDeath, brain.AttacksStarted, "the skeleton began an attack on the dead player");
            Assert.AreEqual(0, attackFramesOnTheDead);
            // Not before the delay is over; and not long after it (the revival is on a frame, in real time some way into it).
            Assert.That(downFor, Is.InRange(SandboxBootstrap.PlayerRespawnDelay - 0.25, SandboxBootstrap.PlayerRespawnDelay + 0.75), "how long the player was down");
            Assert.That(lowest, Is.LessThan(0.6f), "the dead player did not fall");
            Assert.AreEqual(100f, player.Current, "the revived player is not at full health");
            Assert.IsFalse(player.IsDead);
            Assert.That(Flat(fellAt, PelvisOf(playerGo)), Is.LessThan(1.5f), "the player did not get up where it fell");

            // It gets up (still asking for nothing), and the skeleton goes for it again.
            double upAt = -1, nextBlowAt = -1;
            yield return RunUntil(() => nextBlowAt >= 0, 25f, () =>
            {
                if (upAt < 0 && !playerBody.IsLimp && PelvisOf(playerGo).y > 0.85f) upAt = Time.timeAsDouble;
                if (blows.Blows(playerGo) > blowsToKill) nextBlowAt = Time.timeAsDouble;
            });
            Debug.Log($"[TEST] arena kill and respawn: noticed at {N(noticedDistance)} m, {N(noticedAt - setOff)} s after the player set off; first blow {N(firstBlowAt - noticedAt)} s after noticing; " +
                      $"dead {N(diedAt - noticedAt)} s after being noticed, by {blowsToKill} blow(s) in {attacksAtDeath} attack(s); down for {N(downFor)} s (pelvis down to {N(lowest)} m); " +
                      $"standing {N(upAt - revivedAt)} s after the revival, hit again {N(nextBlowAt - revivedAt)} s after it; blows:{blows.Describe()}");
            Assert.That(noticedDistance, Is.EqualTo(brain.AggroRange).Within(0.4f), "where the skeleton noticed the player");
            Assert.That(firstBlowAt - noticedAt, Is.LessThan(10.0), "from noticing to the first blow");
            Assert.That(upAt, Is.GreaterThan(0), "the revived player never stood");
            Assert.That(nextBlowAt, Is.GreaterThanOrEqualTo(0), "the skeleton did not attack the revived player in 25 s");
            Assert.That(nextBlowAt - upAt, Is.GreaterThan(brain.GetUpGrace), "the player who had just got up was hit before the time the skeleton is to leave it (GetUpGrace, then the wind-up)");
            Assert.AreEqual(100f, bootstrap.Dummy.GetComponent<Health>().Current, "the dummy was hurt");
            AssertNoErrors("arena kill and respawn");
        }

        [UnityTest]
        public IEnumerator Arena_SkeletonKilledByThePlayersSword_LiesStill_GetsUpAfterItsRespawnDelay_AndFightsAgain()
        {
            var bootstrap = MakeArena(1);
            yield return null;
            yield return null;
            var playerGo = bootstrap.Player;
            var skeletonGo = bootstrap.Skeletons[0];
            var player = playerGo.GetComponent<Health>();
            var skeleton = skeletonGo.GetComponent<Health>();
            var skeletonBody = skeletonGo.GetComponent<ActiveRagdoll>();
            var brain = skeletonGo.GetComponent<SkeletonBrain>();
            var blows = new BlowLog();
            blows.Watch(skeletonGo);
            blows.Watch(playerGo);
            int died = 0, revived = 0, playerDeaths = 0;
            double diedAt = -1, revivedAt = -1;
            skeleton.Died += () => { died++; if (diedAt < 0) diedAt = Time.timeAsDouble; };
            skeleton.Revived += () => { revived++; if (revivedAt < 0) revivedAt = Time.timeAsDouble; };
            player.Died += () => playerDeaths++;
            Assert.AreEqual(SandboxBootstrap.DefaultSkeletonRespawnDelay, skeleton.RespawnDelay);
            Assert.AreEqual(8f, SandboxBootstrap.DefaultSkeletonRespawnDelay);

            // The player goes for the skeleton, wherever it is, with nothing but intents (the hunt
            // routine of the co-op bot, aimed anew every frame).
            var bot = TakeOver(playerGo);
            double began = Time.timeAsDouble;
            yield return RunUntil(() => died > 0, 90f, () =>
            {
                var at = PelvisOf(skeletonGo);
                var script = bot.Script;
                script.Hunt = true;
                script.Target = new Vector2(at.x, at.z);
                bot.Script = script;
            });
            bot.Script = new BotScript(); // stands, and lets go of the attack
            Assert.AreEqual(1, died, $"the player did not kill the skeleton in 90 s (skeleton health {skeleton.Current}, player deaths {playerDeaths})");
            Assert.AreEqual(blows.Blows(skeletonGo), blows.Events(skeletonGo), "the skeleton took damage that was not a blow of a blade");
            int blowsOnPlayer = blows.Blows(playerGo), attacks = brain.AttacksStarted;
            float playerHealthAtKill = player.Current;

            // Dead for its respawn delay: it lies there and does nothing.
            int badFrames = 0, steps = 0;
            float lastFixed = Time.fixedTime, lowest = float.MaxValue;
            yield return RunUntil(() => revived > 0, skeleton.RespawnDelay + 3f, () =>
            {
                if (revived > 0) return;
                if (Time.fixedTime != lastFixed) steps++;
                lastFixed = Time.fixedTime;
                if (brain.Phase != SkeletonPhase.Down || brain.LastIntent.Attack || brain.LastIntent.Move != Vector2.zero) badFrames++;
                if (steps > 0 && skeletonGo.GetComponent<SwordArmController>().Sword.CanDamage) badFrames++;
                lowest = Mathf.Min(lowest, skeletonBody.Pelvis.position.y);
            });
            Assert.AreEqual(1, revived, "the dead skeleton did not get up");
            double downFor = revivedAt - diedAt;
            Assert.AreEqual(0, badFrames, "the dead skeleton did something");
            Assert.AreEqual(blowsOnPlayer, blows.Blows(playerGo), "the dead skeleton landed a blow");
            Assert.AreEqual(attacks, brain.AttacksStarted);
            Assert.That(lowest, Is.LessThan(0.6f), "the dead skeleton did not fall");
            Assert.That(downFor, Is.InRange(skeleton.RespawnDelay - 0.25, skeleton.RespawnDelay + 0.75), "how long the skeleton was down");
            Assert.AreEqual(skeleton.MaxHealth, skeleton.Current, "the revived skeleton is not at full health");

            // Up again, with the player standing next to it: it fights again.
            double nextBlowAt = -1;
            yield return RunUntil(() => nextBlowAt >= 0, 25f, () =>
            {
                if (blows.Blows(playerGo) > blowsOnPlayer) nextBlowAt = Time.timeAsDouble;
            });
            Debug.Log($"[TEST] arena skeleton killed: dead {N(diedAt - began)} s after the player set off, by {blows.Blows(skeletonGo)} blow(s); the player had {N(playerHealthAtKill, "F1")} left and died {playerDeaths} time(s); " +
                      $"skeleton down for {N(downFor)} s (pelvis down to {N(lowest)} m), landed its next blow {N(nextBlowAt - revivedAt)} s after the revival; blows:{blows.Describe()}");
            Assert.That(nextBlowAt, Is.GreaterThanOrEqualTo(0), "the revived skeleton did not land a blow in 25 s");
            AssertNoErrors("arena skeleton killed");
        }
    }
}
