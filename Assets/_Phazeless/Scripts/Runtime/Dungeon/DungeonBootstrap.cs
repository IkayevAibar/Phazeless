using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The Dungeon scene's one component: light, camera, the offline player, the HUD, and a
    /// <see cref="DungeonRun"/> that builds and plays the floors. Like SandboxBootstrap it
    /// builds everything from code in Awake. Put it on an empty GameObject in an empty scene
    /// and press Play.
    ///
    /// Command line (built game): see <see cref="DungeonCommandLine"/>; among others
    /// -phazelessSandbox goes to the Sandbox scene instead (as do the co-op options, until the
    /// dungeon has co-op), -phazelessDungeonSeed and -phazelessRooms set the dungeon.
    /// </summary>
    public sealed class DungeonBootstrap : MonoBehaviour
    {
        public const string SandboxScenePath = "Assets/_Phazeless/Scenes/Sandbox.unity";

        [Tooltip("Seed of the first floor. 0: a new one every run, from the clock (shown on screen, so a run can be played again).")]
        public int Seed = 0;
        [Range(DungeonParameters.MinRooms, DungeonParameters.MaxRooms)]
        public int RoomCount = 6;
        [Tooltip("Read the -phazeless... options of the command line (off in tests).")]
        public bool ReadCommandLine = true;
        [Tooltip("Health of the offline player.")]
        public float PlayerHealth = 100f;
        /// <summary>No enemies at all (for tests and trying the rooms out).</summary>
        public bool NoEnemies;

        /// <summary>Seconds after which the offline player gets up again where it fell (as in the sandbox).</summary>
        public const float PlayerRespawnDelay = 5f;

        public DungeonRun Run { get; private set; }
        /// <summary>The offline player; a new one is made at the start of every floor.</summary>
        public GameObject Player { get; private set; }
        public FollowCamera FollowCamera { get; private set; }
        public DungeonCommandLine CommandLine { get; private set; }
        /// <summary>Called with every new offline player (one per floor).</summary>
        public event System.Action<GameObject> PlayerCreated;

        void Awake()
        {
            CommandLine = ReadCommandLine ? DungeonCommandLine.Parse(System.Environment.GetCommandLineArgs()) : new DungeonCommandLine();
            if (CommandLine.GoToSandbox)
            {
                Debug.Log("[PhazelessDungeon] going to the sandbox: " + CommandLine.SandboxReason);
                enabled = false;
                SceneManager.LoadScene(SandboxScenePath, LoadSceneMode.Single);
                return;
            }
            if (CommandLine.Seed.HasValue) Seed = CommandLine.Seed.Value;
            if (CommandLine.Rooms.HasValue) RoomCount = CommandLine.Rooms.Value;
            if (CommandLine.PlayerHealth.HasValue) PlayerHealth = CommandLine.PlayerHealth.Value;
            if (Seed == 0) Seed = Mathf.Max(1, (int)(System.DateTime.Now.Ticks % 1000000));

            Time.fixedDeltaTime = 1f / 60f;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.32f, 0.31f, 0.34f);
            if (FindAnyObjectByType<Light>() == null)
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 0.55f;
                sun.color = new Color(0.85f, 0.88f, 1f);
                sun.shadows = LightShadows.Soft;
                sun.transform.rotation = Quaternion.Euler(60f, -30f, 0f);
            }

            var cam = Camera.main;
            if (cam == null)
            {
                var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
                cam = camGo.AddComponent<Camera>();
                camGo.AddComponent<AudioListener>();
            }
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.03f, 0.03f, 0.035f);
            FollowCamera = cam.GetComponent<FollowCamera>();
            if (FollowCamera == null) FollowCamera = cam.gameObject.AddComponent<FollowCamera>();
            var cutaway = cam.GetComponent<WallCutaway>();
            if (cutaway == null) cutaway = cam.gameObject.AddComponent<WallCutaway>();

            Run = gameObject.AddComponent<DungeonRun>();
            Run.StartOnItsOwn = false;
            Run.Seed = Seed;
            var p = DungeonParameters.Default;
            p.RoomCount = RoomCount;
            p.NoEnemies = NoEnemies;
            Run.Parameters = p;
            Run.FloorStarted += OnFloorStarted;
            cutaway.KeepInView = h => Player != null && h != null && Run.SamePart(h.Ragdoll.Pelvis.position, Player.GetComponent<ActiveRagdoll>().Pelvis.position);

            new GameObject("Health HUD").AddComponent<HealthDebugHud>();
            gameObject.AddComponent<DungeonHud>().Run = Run;
            if (CommandLine.Any) gameObject.AddComponent<DungeonCli>().Init(this);

            Run.StartFloor(0); // builds the floor; OnFloorStarted puts the player at its start
        }

        void OnFloorStarted(DungeonRun run)
        {
            var layout = run.Layout;
            var start = layout.PlayerStarts[0];
            var face = layout.PlayersFace;
            CreatePlayer(new Vector3(start.x, 0f, start.y), Quaternion.LookRotation(new Vector3(face.x, 0f, face.y)));
        }

        /// <summary>
        /// The offline player at the start of a floor: the one before (if any) goes, and a new
        /// one stands there (full health: a new floor is a fresh start for now).
        /// </summary>
        GameObject CreatePlayer(Vector3 feet, Quaternion rotation)
        {
            if (Player != null)
            {
                Player.SetActive(false);
                Destroy(Player);
            }
            var player = new GameObject("Player");
            if (player.scene != gameObject.scene) SceneManager.MoveGameObjectToScene(player, gameObject.scene);
            player.transform.SetPositionAndRotation(feet, rotation);
            player.AddComponent<ActiveRagdoll>();
            player.AddComponent<ProceduralGait>();
            var health = player.AddComponent<Health>();
            health.Faction = Faction.Players;
            health.MaxHealth = Mathf.Max(1f, PlayerHealth);
            health.RespawnDelay = PlayerRespawnDelay;
            player.AddComponent<SwordArmController>(); // builds the sword in the right hand
            player.AddComponent<PlayerController>();
            Player = player;
            if (FollowCamera != null)
            {
                FollowCamera.Target = player.GetComponent<ActiveRagdoll>().Pelvis.transform;
                FollowCamera.Yaw = 0f;
                FollowCamera.SnapToTarget();
            }
            Physics.SyncTransforms();
            PlayerCreated?.Invoke(player);
            return player;
        }
    }
}
