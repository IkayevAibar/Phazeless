using Phazeless.AI;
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

        [Tooltip("Seed of the first floor. 0 (with RandomSeedWhenZero): a new one every run, from the clock (shown on screen, so a run can be played again).")]
        public int Seed = 0;
        [Tooltip("On: a Seed of 0 means a new seed every run. Off: 0 is a seed like any other. A seed from the command line is always used as given.")]
        public bool RandomSeedWhenZero = true;
        [Range(DungeonParameters.MinRooms, DungeonParameters.MaxRooms)]
        public int RoomCount = 6;
        [Tooltip("Read the -phazeless... options of the command line (off in tests).")]
        public bool ReadCommandLine = true;
        [Tooltip("Health of the offline player (and of every player while this game hosts).")]
        public float PlayerHealth = 100f;
        [Tooltip("Floors in a run; the last is the boss's. 0: no end, no boss (the old endless dungeon).")]
        public int Floors = RunDefaults.Floors;
        [Tooltip("The floor every run begins on, 0 for the first (to try the boss: Floors - 1).")]
        public int StartFloor;
        /// <summary>No enemies at all (for tests and trying the rooms out).</summary>
        public bool NoEnemies;
        [Tooltip("Camera that follows the player. Empty: the main camera (made if there is none).")]
        public FollowCamera CameraOverride;

        /// <summary>
        /// For tests that load the real scene: when set, the seed every DungeonBootstrap that
        /// wakes up uses instead of its own (and of the clock). Null in the game.
        /// </summary>
        public static int? SeedOverrideForTests;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => SeedOverrideForTests = null;

        /// <summary>
        /// True while a co-op session has the players (set by the dungeon's network component):
        /// no offline player is made for a new floor, and the one there is goes.
        /// </summary>
        public bool Online
        {
            get => _online;
            set
            {
                _online = value;
                if (value) RemovePlayer();
            }
        }
        bool _online;

        /// <summary>
        /// The dungeon's players never get up by themselves: alone, death ends the run; in co-op one
        /// who is down is raised by a friend (<see cref="RunRules"/>). (It was 5 s, as in the sandbox.)
        /// </summary>
        public const float PlayerRespawnDelay = 0f;

        /// <summary>
        /// What this game's own player holds, from body to body: the next floor, a fall out of the
        /// dungeon and hosting begin with it. At the start of the game: the sword, or -phazelessLoadout.
        /// </summary>
        public Loadout Held
        {
            get => _held ?? Loadouts.Choice;
            set => _held = value;
        }
        Loadout? _held;
        /// <summary>The same for what it wears; nothing at the start of the game.</summary>
        public Outfit Worn { get; set; }

        public DungeonRun Run { get; private set; }
        /// <summary>The run's end and what is counted on the way.</summary>
        public RunRules Rules { get; private set; }
        /// <summary>The rewards between rooms: the offers, what each player took.</summary>
        public RunRewards Rewards { get; private set; }
        public RewardScreen RewardScreen { get; private set; }
        /// <summary>The path screen (P): the run's build.</summary>
        public PathScreen PathScreen { get; private set; }
        [Tooltip("Rewards between rooms (off: -phazelessNoRewards, to compare with the game without them).")]
        public bool RewardsOn = true;
        /// <summary>The seed was given (command line, test, the scene's own non-zero one): every new run keeps it.</summary>
        public bool SeedPinned { get; private set; }
        /// <summary>What a run begins with: the sword, or -phazelessLoadout (the menu's choice).</summary>
        public Loadout StartHeld { get; private set; } = Loadout.Sword;
        /// <summary>Runs begun in this scene (the first is 1).</summary>
        public int Runs { get; private set; }
        /// <summary>The offline player; a new one is made at the start of every floor.</summary>
        public GameObject Player { get; private set; }
        public FollowCamera FollowCamera { get; private set; }
        public DungeonCommandLine CommandLine { get; private set; }
        /// <summary>Writes every run to a file (null: no log, see <see cref="RunLogSettings"/>).</summary>
        public RunLog RunLog { get; private set; }

        System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, string>> RunFacts()
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            yield return new System.Collections.Generic.KeyValuePair<string, string>("player_health", PlayerHealth.ToString(inv));
            yield return new System.Collections.Generic.KeyValuePair<string, string>("starts_with", StartHeld.Name().Replace(' ', '-'));
            yield return new System.Collections.Generic.KeyValuePair<string, string>("drop_all", LootRules.DropAll ? "yes" : "no");
            yield return new System.Collections.Generic.KeyValuePair<string, string>("autopilot", CommandLine != null && CommandLine.Autopilot ? "yes" : "no");
        }

        /// <summary>Called with every new offline player (one per floor).</summary>
        public event System.Action<GameObject> PlayerCreated;

        void Awake()
        {
            CommandLine = ReadCommandLine ? DungeonCommandLine.Parse(System.Environment.GetCommandLineArgs()) : new DungeonCommandLine();
            if (CommandLine.Duel.HasValue)
            {
                enabled = false;
                var show = Phazeless.Duel.AiDuelShow.OpenInstead(gameObject);
                (show.LeftFighter, show.RightFighter) = CommandLine.Duel.Value;
                (show.LeftLoadout, show.RightLoadout) = CommandLine.DuelLoadouts;
                (show.LeftOutfit, show.RightOutfit) = CommandLine.DuelOutfits;
                show.Seed = CommandLine.DuelSeed;
                show.Rounds = CommandLine.DuelRounds;
                show.TimeLimit = CommandLine.DuelTimeLimit;
                show.ScreenshotDir = CommandLine.ScreenshotDir;
                show.ScreenshotEvery = CommandLine.ScreenshotEvery;
                show.QuitAfter = CommandLine.QuitAfter;
                show.gameObject.SetActive(true);
                return;
            }
            if (ReadCommandLine) Debug.Log("[PhazelessDungeon] scene=" + (CommandLine.GoToSandbox ? "Sandbox" : "Dungeon") + " because " + CommandLine.SceneReason);
            if (CommandLine.GoToSandbox)
            {
                enabled = false;
                SceneManager.LoadScene(SandboxScenePath, LoadSceneMode.Single);
                return;
            }
            // A seed given (on the command line or by a test) is used as it is, 0 included; only
            // the scene's own 0 means "a new one every run".
            bool explicitSeed = false;
            if (CommandLine.Seed.HasValue) { Seed = CommandLine.Seed.Value; explicitSeed = true; }
            if (CommandLine.Rooms.HasValue) RoomCount = CommandLine.Rooms.Value;
            if (CommandLine.PlayerHealth.HasValue) PlayerHealth = CommandLine.PlayerHealth.Value;
            if (SeedOverrideForTests.HasValue) { Seed = SeedOverrideForTests.Value; explicitSeed = true; }
            SeedPinned = explicitSeed || Seed != 0 || !RandomSeedWhenZero;
            if (Seed == 0 && !explicitSeed && RandomSeedWhenZero) Seed = NewSeed(0);
            if (CommandLine.Floors.HasValue) Floors = CommandLine.Floors.Value;
            if (CommandLine.StartFloor.HasValue) StartFloor = CommandLine.StartFloor.Value;
            if (CommandLine.NoRewards) RewardsOn = false;
            if (CommandLine.NoHazards) DungeonHazards.Enabled = false;
            if (CommandLine.Autopilot) DungeonAutopilot.MovesByDefault = true;
            StartHeld = Loadouts.Choice;

            Time.fixedDeltaTime = 1f / 60f;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;

            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.32f, 0.31f, 0.34f);
            if (Phazeless.Looks.Look.DarkOn) Phazeless.Looks.DarkAtmosphere.Scene();
            else if (FindAnyObjectByType<Light>() == null)
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 0.55f;
                sun.color = new Color(0.85f, 0.88f, 1f);
                sun.shadows = LightShadows.Soft;
                sun.transform.rotation = Quaternion.Euler(60f, -30f, 0f);
            }

            if (CameraOverride != null) FollowCamera = CameraOverride;
            else
            {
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
            }
            if (Phazeless.Looks.Look.DarkOn) Phazeless.Looks.DarkAtmosphere.Camera(FollowCamera.GetComponent<Camera>());
            var cutaway = FollowCamera.GetComponent<WallCutaway>();
            if (cutaway == null) cutaway = FollowCamera.gameObject.AddComponent<WallCutaway>();

            Run = gameObject.AddComponent<DungeonRun>();
            Run.StartOnItsOwn = false;
            Run.Seed = Seed;
            var p = DungeonParameters.Default;
            p.RoomCount = RoomCount;
            p.NoEnemies = NoEnemies;
            p.Floors = Mathf.Clamp(Floors, 0, DungeonParameters.MaxFloors);
            Run.Parameters = p;
            Rules = gameObject.AddComponent<RunRules>();
            Rules.Run = Run;
            Rules.Floors = p.Floors;
            Rules.NewRunAsked += OnNewRunAsked;
            // What a new floor gives back of the health lost (the difficulty's; «Спокойно»: all of it, as before).
            var heal = gameObject.AddComponent<FloorHeal>();
            heal.Run = Run;
            heal.Rules = Rules;
            heal.Hook();
            Rules.Restarted += _ => Run.ForgetWhatWasHeld(); // (on a co-op host too: its rules restart the run)
            Run.FloorStarted += OnFloorStarted;
            Run.PlayerOutOfBounds += OnPlayerOutOfBounds;
            if (CommandLine.Enemies.HasValue)
            {
                var only = CommandLine.Enemies.Value;
                Run.EnemyAt = (_, __, ___) => only;
            }
            // The characters in the followed one's part of the dungeon (a networked player's body too).
            var follow = FollowCamera;
            cutaway.KeepInView = h => h != null && follow.Target != null && Run.SamePart(h.Ragdoll.Pelvis.position, follow.Target.position);

            new GameObject("Health HUD").AddComponent<HealthDebugHud>();
            Phazeless.Feedback.FeedbackHub.Make(gameObject.scene, FollowCamera, Run);
            var hud = gameObject.AddComponent<DungeonHud>();
            hud.Run = Run;
            gameObject.AddComponent<MoveHints>().Run = Run;
            if (CommandLine.MovesTourDir != null)
            {
                var tour = gameObject.AddComponent<MovesTour>();
                tour.Dir = CommandLine.MovesTourDir;
                tour.Boot = this;
            }
            if (CommandLine.PathsTourDir != null)
            {
                var paths = gameObject.AddComponent<PathsTour>();
                paths.Dir = CommandLine.PathsTourDir;
                paths.Boot = this;
            }
            hud.Holder = () => follow.Target != null ? follow.Target.GetComponentInParent<SwordArmController>() : null;
            var screen = gameObject.AddComponent<RunScreen>();
            screen.Rules = Rules;
            screen.Me = () => follow.Target != null ? follow.Target.GetComponentInParent<Health>() : null;
            Rewards = gameObject.AddComponent<RunRewards>();
            Rewards.Run = Run;
            Rewards.Rules = Rules;
            Rewards.RewardsOn = RewardsOn;
            Rewards.Me = screen.Me;
            Rewards.Hook();
            screen.Rewards = Rewards;
            RewardScreen = gameObject.AddComponent<RewardScreen>();
            RewardScreen.Rewards = Rewards;
            PathScreen = gameObject.AddComponent<PathScreen>();
            PathScreen.Rewards = Rewards;
            PathScreen.StanceNow = () =>
            {
                var me = screen.Me();
                return me != null && me.TryGetComponent<SwordArmController>(out var arm) ? arm.Stance : Stance.Normal;
            };
            PlayerCreated += body => { if (!Online) Rewards.ApplyTo(body, 0); };
            if (CommandLine.Any) gameObject.AddComponent<DungeonCli>().Init(this);
            // A test's bootstrap (no command line, or a pinned test seed) writes only into a test's folder:
            // the editor's test runner is not in batch mode and would fill the player's own.
            bool forTests = !ReadCommandLine || SeedOverrideForTests.HasValue;
            if (RunLogSettings.Folder != null && (!forTests || !string.IsNullOrEmpty(RunLogSettings.DirectoryForTests)))
            {
                // Hooked before the first run begins: its first line is written as it does.
                RunLog = gameObject.AddComponent<RunLog>();
                RunLog.Run = Run;
                RunLog.Rules = Rules;
                RunLog.Rewards = Rewards;
                RunLog.RewardScreen = RewardScreen;
                RunLog.Me = screen.Me;
                RunLog.Switches = RunLog.SwitchesOf(ReadCommandLine ? System.Environment.GetCommandLineArgs() : null);
                RunLog.Facts = RunFacts;
                RunLog.Hook();
                var log = RunLog;
                screen.LogPath = () => log.FilePath;
            }

            BeginRun(); // builds the floor; OnFloorStarted puts the player at its start
        }

        /// <summary>A seed from the clock, other than <paramref name="not"/>.</summary>
        static int NewSeed(int not)
        {
            int seed = Mathf.Max(1, (int)(System.DateTime.Now.Ticks % 1000000));
            return seed == not ? seed + 1 : seed;
        }

        int ClampedStartFloor => Mathf.Clamp(StartFloor, 0, Floors > 0 ? Floors - 1 : DungeonParameters.MaxFloors);

        /// <summary>
        /// A run begins (the numbers from nothing) on the floor runs begin on, from <see cref="Seed"/>
        /// as it is now (see <see cref="PrepareNewRun"/>). Offline the player stands at its start; in
        /// a session the network side puts the players there.
        /// </summary>
        public void BeginRun()
        {
            Runs++;
            Run.Level = DifficultyTable.Current; // the menu's, the command line's (DifficultyTable)
            DungeonRun.Log($"difficulty={DifficultyTable.Name(Run.Level)}");
            Rules.Restart(Seed);
            Run.Halted = false;
            if (!Run.StartFloor(ClampedStartFloor))
                for (int k = 1; k <= 5 && Run.Layout == null; k++)
                {
                    // Should that floor not be buildable (never seen), another seed: never left without a floor.
                    Seed = unchecked(Seed + 7919 * k);
                    Run.Seed = Seed;
                    Rules.Record.Seed = Seed;
                    Run.StartFloor(ClampedStartFloor);
                }
        }

        /// <summary>
        /// The next run's beginning, without building anything: a new seed (unless it is pinned),
        /// what the run begins with in hand and nothing worn. The co-op host uses it too.
        /// </summary>
        public void PrepareNewRun()
        {
            if (!SeedPinned) Seed = NewSeed(Seed);
            Run.Seed = Seed;
            Held = StartHeld;
            Worn = default;
        }

        void OnNewRunAsked(RunRules rules)
        {
            if (Online) return; // the session's (the host's DungeonNetwork) to begin
            NewRun();
        }

        /// <summary>
        /// Alone: a new run in this scene. Everything of the old one goes (the floor, what lay on it,
        /// what the player had found, the numbers); the player begins as at the start of the game.
        /// </summary>
        public void NewRun()
        {
            if (Online) return;
            RemovePlayer(); // (it would keep what it held otherwise)
            PrepareNewRun();
            BeginRun();
            DungeonRun.Log($"new run seed={Seed} holds={Held.Name()} run={Runs}");
        }

        /// <summary>The offline player fell out of the dungeon: a new one at the floor's start (as on a new floor).</summary>
        void OnPlayerOutOfBounds(Health who)
        {
            if (Online || Player == null || who == null || who.gameObject != Player) return;
            OnFloorStarted(Run);
        }

        void OnFloorStarted(DungeonRun run)
        {
            if (Online)
            {
                RemovePlayer(); // the session puts the players at the start
                return;
            }
            var layout = run.Layout;
            var start = layout.PlayerStarts[0];
            var face = layout.PlayersFace;
            CreatePlayer(new Vector3(start.x, 0f, start.y), Quaternion.LookRotation(new Vector3(face.x, 0f, face.y)));
        }

        /// <summary>
        /// The offline player at the start of a floor: the one before (if any) goes, and a new
        /// one stands there (full health: a new floor is a fresh start for now) with what the old one held.
        /// </summary>
        void RemovePlayer()
        {
            if (Player == null) return;
            if (Player.TryGetComponent<SwordArmController>(out var arm) && arm.Sword != null) Held = arm.Wanted;
            if (Player.TryGetComponent<Armour>(out var armour)) Worn = armour.Worn;
            // Out of the physics world at once (Destroy only acts at the end of the frame).
            Player.SetActive(false);
            Destroy(Player);
            Player = null;
        }

        GameObject CreatePlayer(Vector3 feet, Quaternion rotation)
        {
            RemovePlayer();
            var player = new GameObject("Player");
            if (player.scene != gameObject.scene) SceneManager.MoveGameObjectToScene(player, gameObject.scene);
            player.transform.SetPositionAndRotation(feet, rotation);
            player.AddComponent<ActiveRagdoll>();
            player.AddComponent<ProceduralGait>();
            var health = player.AddComponent<Health>();
            health.Faction = Faction.Players;
            health.MaxHealth = Mathf.Max(1f, PlayerHealth);
            health.RespawnDelay = PlayerRespawnDelay;
            player.AddComponent<SwordArmController>().Equip(Held); // it builds that when it starts
            player.AddComponent<PlayerController>().WeaponKeys = CombatSettings.DungeonWeaponKeys;
            if (!Worn.Nothing) Armour.On(player).Wear(Worn);
            player.AddComponent<ItemHands>().Field = () => Run.Items;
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
