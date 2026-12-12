using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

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
            if (cam.GetComponent<FollowCamera>() == null) cam.gameObject.AddComponent<FollowCamera>();

            var player = new GameObject("Player");
            player.transform.position = Vector3.zero;
            player.AddComponent<ActiveRagdoll>();
            player.AddComponent<ProceduralGait>();
            player.AddComponent<Health>();
            player.AddComponent<SwordArmController>(); // builds the sword in the right hand
            player.AddComponent<PlayerController>();

            if (SpawnDummy)
            {
                var dummy = new GameObject("Training Dummy");
                dummy.transform.SetPositionAndRotation(new Vector3(0, 0, 3.5f), Quaternion.Euler(0, 180f, 0));
                var rd = dummy.AddComponent<ActiveRagdoll>();
                rd.ClothesColor = new Color(0.55f, 0.18f, 0.16f);
                dummy.AddComponent<ProceduralGait>();
                dummy.AddComponent<Health>().RespawnDelay = 3f;
            }

            new GameObject("Health HUD").AddComponent<HealthDebugHud>();

            // Physics.autoSyncTransforms is off: push the floor's position/scale (and everything else
            // created above) into PhysX now. Otherwise ActiveRagdoll's first ground probe, which runs
            // before the next simulation step syncs them, sees the floor as a 1 m cube at the origin
            // and the hover spring launches the characters.
            Physics.SyncTransforms();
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

        static Material MakeMat(Color c)
        {
            var temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mat = new Material(temp.GetComponent<Renderer>().sharedMaterial) { color = c };
            // Destroy is deferred to the end of the frame: take the 1 m cube (and its collider, at
            // the origin where the player spawns) out of the world now: when the scene is loaded, a
            // physics step runs in this frame and a live cube there launched the player.
            temp.SetActive(false);
            Destroy(temp);
            return mat;
        }
    }
}
