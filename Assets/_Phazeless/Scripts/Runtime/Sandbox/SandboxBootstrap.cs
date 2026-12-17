using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Sandbox
{
    /// <summary>
    /// Builds the test arena at runtime from primitives so the prototype needs no imported
    /// assets: floor, walls, a ramp, loose crates, a training dummy, light, camera, and a
    /// player with a sword. The dummy has Health and gets back up 3 seconds after it dies.
    /// With <see cref="SkeletonCount"/> above zero there are skeletons too: the same body with
    /// a sword, driven by <see cref="SkeletonBrain"/>, standing far enough away to leave a player
    /// at the spawn point alone until he comes nearer.
    /// Put it on an empty GameObject in an empty scene and press Play.
    /// </summary>
    public class SandboxBootstrap : MonoBehaviour
    {
        public float ArenaSize = 30f;
        public int CrateCount = 14;
        public bool SpawnDummy = true;
        public int RandomSeed = 1;
        [Tooltip("Skeletons in the arena. An arena made from code has none unless asked; the Sandbox scene asks for one.")]
        public int SkeletonCount = 0;
        [Tooltip("Seconds after which a killed skeleton gets up again, where it fell. 0: it stays dead.")]
        public float SkeletonRespawnDelay = DefaultSkeletonRespawnDelay;
        [Tooltip("Health of a skeleton (a player has 100).")]
        public float SkeletonHealth = SkeletonBuilder.DefaultMaxHealth;

        /// <summary>Seconds after which the offline player gets up again where it fell (the same as in a co-op session).</summary>
        public const float PlayerRespawnDelay = 5f;
        public const float DefaultSkeletonRespawnDelay = 8f;
        public const int MaxSkeletons = 8;

        /// <summary>Where the dummy stands, facing the player's spawn point at the origin.</summary>
        public static readonly Vector3 DummyPosition = new Vector3(0, 0, 3.5f);
        public static readonly Quaternion DummyRotation = Quaternion.Euler(0, 180f, 0);

        /// <summary>
        /// Metres from the middle of the arena within which no skeleton is put: a skeleton's
        /// aggro range, the 1.8 m around the middle in which players appear (the offline player
        /// at the origin, the co-op spawn points around it) and a metre to spare. A player who
        /// has just appeared is left alone until he walks towards one.
        /// </summary>
        public const float SkeletonKeepOut = SkeletonBrain.DefaultAggroRange + 2.8f;
        /// <summary>
        /// Where the skeletons stand at the start (feet), in order. All are outside
        /// <see cref="SkeletonKeepOut"/>, and none has the training dummy between it and the
        /// origin. If something is in the way there, see <see cref="TryFindSkeletonSpot"/>.
        /// </summary>
        public static readonly Vector3[] SkeletonSpawns =
        {
            new Vector3(4f, 0f, 8f),
            new Vector3(-4f, 0f, 8f),
            new Vector3(9f, 0f, 1f),
            new Vector3(-9f, 0f, -1f),
            new Vector3(3f, 0f, -9.5f),
            new Vector3(-3f, 0f, -9.5f),
            new Vector3(9f, 0f, 9f),
            new Vector3(-9f, 0f, 9f),
        };

        /// <summary>The loose crates, in the order they were created (the same for the same seed and count).</summary>
        public IReadOnlyList<Rigidbody> Crates => _crates;
        /// <summary>The offline player made by <see cref="CreatePlayer"/>; null before Awake and once it is destroyed.</summary>
        public GameObject Player { get; private set; }
        /// <summary>The offline training dummy made by <see cref="CreateDummy"/>, if any.</summary>
        public GameObject Dummy { get; private set; }
        /// <summary>The offline skeletons made by <see cref="CreateSkeletons"/>, in spawn order; empty while there are none.</summary>
        public IReadOnlyList<GameObject> Skeletons => _skeletons;
        /// <summary>
        /// True while the offline skeletons are out of the arena because somebody else's are in
        /// it (a co-op session's, see <see cref="TakeSkeletonsOut"/>): none is made until
        /// <see cref="PutSkeletonsBack"/>, whatever <see cref="SetSkeletonCount"/> is told.
        /// </summary>
        public bool SkeletonsOut { get; private set; }
        /// <summary>The follow camera this arena uses (the main camera's).</summary>
        public FollowCamera FollowCamera { get; private set; }

        /// <summary>
        /// What the offline skeletons hold (the main menu's training arena chooses it; the sword
        /// unless told). What they wear is <see cref="ArmourSettings.SandboxSkeleton"/>.
        /// </summary>
        public static Loadout SkeletonLoadout = Loadout.Sword;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => SkeletonLoadout = Loadout.Sword;

        readonly List<Rigidbody> _crates = new List<Rigidbody>();
        readonly List<GameObject> _skeletons = new List<GameObject>();
        readonly Collider[] _overlap = new Collider[1];

        void Awake()
        {
            Time.fixedDeltaTime = 1f / 60f;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;

            Random.InitState(RandomSeed);
            var env = new GameObject("Environment").transform;
            var floorMat = MakeMat(new Color(0.42f, 0.40f, 0.37f));
            var wallMat = MakeMat(new Color(0.30f, 0.29f, 0.28f));
            var crateMat = MakeMat(new Color(0.55f, 0.40f, 0.24f));

            // Floor (a thin box: more reliable contacts than a Plane for fast limbs).
            Box(env, "Floor", new Vector3(0, -0.25f, 0), new Vector3(ArenaSize, 0.5f, ArenaSize), floorMat);

            // Walls.
            float h = 2.5f, half = ArenaSize * 0.5f;
            Box(env, "Wall N", new Vector3(0, h * 0.5f, half), new Vector3(ArenaSize, h, 0.5f), wallMat);
            Box(env, "Wall S", new Vector3(0, h * 0.5f, -half), new Vector3(ArenaSize, h, 0.5f), wallMat);
            Box(env, "Wall E", new Vector3(half, h * 0.5f, 0), new Vector3(0.5f, h, ArenaSize), wallMat);
            Box(env, "Wall W", new Vector3(-half, h * 0.5f, 0), new Vector3(0.5f, h, ArenaSize), wallMat);

            // Pillars and a ramp to test balance on slopes and steps.
            Box(env, "Pillar", new Vector3(5, 1.25f, 5), new Vector3(1, 2.5f, 1), wallMat);
            Box(env, "Pillar", new Vector3(-6, 1.25f, 3), new Vector3(1, 2.5f, 1), wallMat);
            var ramp = Box(env, "Ramp", new Vector3(-6, 0.6f, -6), new Vector3(3, 0.3f, 6), wallMat);
            ramp.transform.rotation = Quaternion.Euler(-15f, 0, 0);
            Box(env, "Step", new Vector3(6, 0.1f, -5), new Vector3(3, 0.2f, 3), wallMat);

            // Loose crates to kick around.
            for (int i = 0; i < CrateCount; i++)
            {
                float s = Random.Range(0.4f, 0.9f);
                var pos = new Vector3(Random.Range(-half + 2, half - 2), s * 0.5f + 0.01f, Random.Range(-half + 2, half - 2));
                if (pos.magnitude < 3f) pos += pos.normalized * 3f;
                var crate = Box(env, "Crate", pos, Vector3.one * s, crateMat);
                var rb = crate.AddComponent<Rigidbody>();
                rb.mass = 15f * s * s * s + 2f;
                _crates.Add(rb);
            }

            if (FindAnyObjectByType<Light>() == null)
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.1f;
                sun.shadows = LightShadows.Soft;
                sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            }

            var cam = Camera.main;
            if (cam == null)
            {
                var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
                cam = camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
            }
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.08f, 0.08f, 0.09f);
            FollowCamera = cam.GetComponent<FollowCamera>();
            if (FollowCamera == null) FollowCamera = cam.gameObject.AddComponent<FollowCamera>();

            CreatePlayer();
            if (SpawnDummy) CreateDummy();
            CreateSkeletons(); // after the crates: they stand where there is room (and use no random numbers)

            new GameObject("Health HUD").AddComponent<HealthDebugHud>();
            Phazeless.Feedback.FeedbackHub.Make(gameObject.scene, FollowCamera);

            // Physics.autoSyncTransforms is off: push the floor's position/scale (and everything else
            // created above) into PhysX now. Otherwise ActiveRagdoll's first ground probe, which runs
            // before the next simulation step syncs them, sees the floor as a 1 m cube at the origin
            // and the hover spring launches the characters.
            Physics.SyncTransforms();
        }

        /// <summary>
        /// The offline player: a ragdoll with a sword, driven by the local input devices. Called by
        /// Awake (at the origin); public so that whoever took the offline characters out (going
        /// online) can put them back.
        /// </summary>
        public GameObject CreatePlayer(Vector3 position = default)
        {
            var player = new GameObject("Player");
            MoveToOwnScene(player);
            player.transform.position = position;
            player.AddComponent<ActiveRagdoll>();
            player.AddComponent<ProceduralGait>();
            var health = player.AddComponent<Health>();
            health.Faction = Faction.Players;
            health.RespawnDelay = PlayerRespawnDelay; // or the first skeleton to win ends the game
            player.AddComponent<SwordArmController>().Equip(Loadouts.Choice); // it builds that when it starts
            player.AddComponent<PlayerController>();
            if (!ArmourSettings.SandboxPlayer.Nothing) Armour.On(player).Wear(ArmourSettings.SandboxPlayer);
            Player = player;
            return player;
        }

        /// <summary>The offline training dummy: stands at <see cref="DummyPosition"/> and gets back up 3 seconds after it dies.</summary>
        public GameObject CreateDummy()
        {
            var dummy = new GameObject("Training Dummy");
            MoveToOwnScene(dummy);
            dummy.transform.SetPositionAndRotation(DummyPosition, DummyRotation);
            // Inactive while the ragdoll is added: its Awake builds the bones in ClothesColor, so the
            // colour has to be there first (set afterwards, the dummy came out in the player's brown).
            dummy.SetActive(false);
            var rd = dummy.AddComponent<ActiveRagdoll>();
            rd.ClothesColor = new Color(0.55f, 0.18f, 0.16f);
            dummy.SetActive(true);
            dummy.AddComponent<ProceduralGait>();
            dummy.AddComponent<Health>().RespawnDelay = 3f;
            Dummy = dummy;
            return dummy;
        }

        /// <summary>
        /// The offline skeletons, <see cref="SkeletonCount"/> of them (at most <see cref="MaxSkeletons"/>),
        /// each at its spawn point or the nearest place near it where it may stand
        /// (<see cref="TryFindSkeletonSpot"/>), facing the origin; one for which there is no such
        /// place is left out, with a line in the log. Called by Awake. Does nothing while there
        /// are skeletons already, or while they are out (<see cref="SkeletonsOut"/>).
        /// </summary>
        public void CreateSkeletons()
        {
            RemoveDestroyedSkeletons();
            if (SkeletonsOut || _skeletons.Count > 0) return;
            int count = Mathf.Clamp(SkeletonCount, 0, MaxSkeletons);
            if (count == 0) return;
            // The crates and whatever else was made in this frame have to be in PhysX to be found in the way.
            Physics.SyncTransforms();
            for (int i = 0; i < count; i++)
            {
                if (!TryFindSkeletonSpot(SkeletonSpawns[i % SkeletonSpawns.Length], out var feet))
                {
                    Debug.Log(SkeletonLeftOutMessage(i));
                    continue;
                }
                CreateSkeleton(i, feet, FacingOrigin(feet));
                Physics.SyncTransforms(); // the next one must not be put into this one
            }
        }

        /// <summary>The log line for a skeleton that was not made because there was no place for it.</summary>
        public string SkeletonLeftOutMessage(int index)
        {
            var spawn = SkeletonSpawns[index % SkeletonSpawns.Length];
            // Invariant: the same line on every machine, whatever its decimal separator.
            return System.FormattableString.Invariant(
                $"[Phazeless] skeleton {index + 1} left out: no free place within 4 m of its spawn point ({spawn.x:0.#}, {spawn.z:0.#}) that is inside the arena and at least {SkeletonKeepOut:0.#} m from its middle");
        }

        /// <summary>One offline skeleton. <paramref name="index"/> names it and seeds its brain.</summary>
        public GameObject CreateSkeleton(int index, Vector3 feet, Quaternion rotation)
        {
            var skeleton = new GameObject(index == 0 ? "Skeleton" : "Skeleton " + (index + 1));
            MoveToOwnScene(skeleton);
            skeleton.transform.SetPositionAndRotation(feet, rotation);
            SkeletonBuilder.Build(skeleton, SkeletonSeed(index), SkeletonHealth, loadout: SkeletonLoadout, wears: ArmourSettings.SandboxSkeleton);
            skeleton.GetComponent<Health>().RespawnDelay = Mathf.Max(0f, SkeletonRespawnDelay);
            _skeletons.Add(skeleton);
            return skeleton;
        }

        /// <summary>
        /// Change the number of skeletons and, offline, make it so at once: the ones there go and
        /// new ones are made at the spawn points. While the offline skeletons are out
        /// (<see cref="SkeletonsOut"/>: a co-op session is running) only the number is kept: it
        /// counts when they are put back, and for the next session this arena hosts.
        /// </summary>
        public void SetSkeletonCount(int count, bool rebuildNow = true)
        {
            SkeletonCount = Mathf.Clamp(count, 0, MaxSkeletons);
            if (!rebuildNow || SkeletonsOut) return;
            RemoveSkeletons();
            CreateSkeletons();
            Physics.SyncTransforms();
        }

        /// <summary>
        /// The offline skeletons go, and none is made until <see cref="PutSkeletonsBack"/>: for
        /// whoever puts other characters in their place (SandboxNetwork, when a session starts).
        /// </summary>
        public void TakeSkeletonsOut()
        {
            SkeletonsOut = true;
            RemoveSkeletons();
        }

        /// <summary>
        /// The offline skeletons are back, <see cref="SkeletonCount"/> of them as it is now, at
        /// their spawn points. Does nothing if they were not out.
        /// </summary>
        public void PutSkeletonsBack()
        {
            if (!SkeletonsOut) return;
            SkeletonsOut = false;
            CreateSkeletons(); // there are none: none is made while they are out
        }

        /// <summary>Take the offline skeletons out, and out of the physics world at once (Destroy only acts at the end of the frame).</summary>
        public void RemoveSkeletons()
        {
            foreach (var skeleton in _skeletons)
            {
                if (skeleton == null) continue;
                skeleton.SetActive(false);
                Destroy(skeleton);
            }
            _skeletons.Clear();
        }

        void RemoveDestroyedSkeletons()
        {
            for (int i = _skeletons.Count - 1; i >= 0; i--)
                if (_skeletons[i] == null) _skeletons.RemoveAt(i);
        }

        /// <summary>The seed of skeleton number <paramref name="index"/>'s brain: the same in every run and on every peer.</summary>
        public int SkeletonSeed(int index) => unchecked(RandomSeed * 7919 + index + 1);

        public static Quaternion FacingOrigin(Vector3 feet)
        {
            var to = new Vector3(-feet.x, 0f, -feet.z);
            return to.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(to) : Quaternion.identity;
        }

        /// <summary>
        /// True if a standing character fits at <paramref name="feet"/> without touching anything
        /// but the ground (the same test the co-op session uses for its spawn points).
        /// </summary>
        public bool IsFree(Vector3 feet)
        {
            int hits = gameObject.scene.GetPhysicsScene().OverlapCapsule(feet + Vector3.up * 0.6f, feet + Vector3.up * 1.5f, 0.45f,
                _overlap, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            _overlap[0] = null;
            return hits == 0;
        }

        /// <summary>
        /// Where a skeleton whose spawn point is <paramref name="preferred"/> may stand:
        /// <paramref name="preferred"/> itself if it is a place for a skeleton, else the first
        /// such place on rings around it (1 to 4 m, always tried in the same order: no random
        /// numbers). A place for a skeleton is inside the arena (1.5 m from the walls), at least
        /// <see cref="SkeletonKeepOut"/> from the middle, and free (<see cref="IsFree"/>).
        /// False if there is none: the skeleton is then not made at all, rather than made inside
        /// something, outside the walls or within reach of a player who has just appeared.
        /// Call Physics.SyncTransforms first if colliders were created or moved this frame.
        /// </summary>
        public bool TryFindSkeletonSpot(Vector3 preferred, out Vector3 feet)
        {
            feet = preferred;
            if (SkeletonMayStandAt(preferred)) return true;
            for (float radius = 1f; radius <= 4f; radius += 1f)
            {
                for (int i = 0; i < 12; i++)
                {
                    float a = i * Mathf.PI / 6f;
                    var p = preferred + new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * radius;
                    if (!SkeletonMayStandAt(p)) continue;
                    feet = p;
                    return true;
                }
            }
            return false;
        }

        /// <summary>See <see cref="TryFindSkeletonSpot"/>.</summary>
        public bool SkeletonMayStandAt(Vector3 feet)
        {
            float limit = ArenaSize * 0.5f - 1.5f;
            if (Mathf.Abs(feet.x) > limit || Mathf.Abs(feet.z) > limit) return false;
            if (new Vector2(feet.x, feet.z).magnitude < SkeletonKeepOut) return false;
            return IsFree(feet);
        }

        /// <summary>
        /// New GameObjects land in the active scene. During Awake that is this arena's scene (nothing
        /// to do); later it may not be, and a character belongs with its arena.
        /// </summary>
        void MoveToOwnScene(GameObject go)
        {
            if (go.scene != gameObject.scene) SceneManager.MoveGameObjectToScene(go, gameObject.scene);
        }

        static GameObject Box(Transform parent, string name, Vector3 pos, Vector3 size, Material mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        // A copy of the project's lit material asset, so it is in a player build. This used to make
        // a temporary 1 m cube just to borrow its material; alive until the end of the frame, its
        // collider at the origin where the player spawns launched the player (when the scene is
        // loaded, a physics step runs in this frame). No cube any more.
        static Material MakeMat(Color c) => RuntimeMaterials.Create(c);
    }
}
