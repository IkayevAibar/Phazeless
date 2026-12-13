using System.Collections.Generic;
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
    /// Put it on an empty GameObject in an empty scene and press Play.
    /// </summary>
    public class SandboxBootstrap : MonoBehaviour
    {
        public float ArenaSize = 30f;
        public int CrateCount = 14;
        public bool SpawnDummy = true;
        public int RandomSeed = 1;

        /// <summary>Where the dummy stands, facing the player's spawn point at the origin.</summary>
        public static readonly Vector3 DummyPosition = new Vector3(0, 0, 3.5f);
        public static readonly Quaternion DummyRotation = Quaternion.Euler(0, 180f, 0);

        /// <summary>The loose crates, in the order they were created (the same for the same seed and count).</summary>
        public IReadOnlyList<Rigidbody> Crates => _crates;
        /// <summary>The offline player made by <see cref="CreatePlayer"/>; null before Awake and once it is destroyed.</summary>
        public GameObject Player { get; private set; }
        /// <summary>The offline training dummy made by <see cref="CreateDummy"/>, if any.</summary>
        public GameObject Dummy { get; private set; }
        /// <summary>The follow camera this arena uses (the main camera's).</summary>
        public FollowCamera FollowCamera { get; private set; }

        readonly List<Rigidbody> _crates = new List<Rigidbody>();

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

            new GameObject("Health HUD").AddComponent<HealthDebugHud>();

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
            player.AddComponent<Health>();
            player.AddComponent<SwordArmController>(); // builds the sword in the right hand
            player.AddComponent<PlayerController>();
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
