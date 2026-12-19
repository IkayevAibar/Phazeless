using System.Collections.Generic;
using System.Globalization;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Duel;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The Dungeon scene's command-line options (the built game starts in it):
    ///
    ///   -phazelessSandbox                go to the Sandbox scene (the arena with the dummy and
    ///                                    the co-op panel) instead of the dungeon
    ///   -phazelessHost, -phazelessJoin   co-op in the dungeon (DungeonNetworkCli); with
    ///                                    -phazelessSandbox the sandbox's session instead
    ///   -phazelessBot, -phazelessSkeletons, -phazelessTestEvents
    ///                                    the sandbox's own: these go to the sandbox
    ///   -phazelessDungeonSeed N          seed of the first floor (floor n: N + n); without it a
    ///                                    new seed every run, shown at the bottom of the screen
    ///   -phazelessRooms N                rooms per floor (2 to 12, default 6)
    ///   -phazelessScreenshot path [seconds]
    ///                                    write a PNG of the screen this many seconds after start
    ///                                    (default 3); may be given more than once
    ///   -phazelessScreenshotEvery dir seconds
    ///                                    write dir/shot_0001.png ... every that many seconds
    ///   -phazelessQuitAfter seconds      quit after this long
    ///   -phazelessAutopilot              the player plays by itself: fights the awake skeletons
    ///                                    it can reach, walks on into the next room once a door
    ///                                    opens, and down the exit (for screenshots and checks)
    ///   -phazelessAutoTake               with the autopilot: once on every floor it goes and picks
    ///                                    up a weapon or shield it does not hold, then something to wear
    ///   -phazelessWeaponKeys             keys 1 to 4 change weapons in the dungeon too (read by
    ///                                    CombatSettings; the host's counts in co-op)
    ///   -phazelessPlayerHealth N         the players' health (default 100; a co-op host's counts for all)
    ///   -phazelessDifficulty calm|normal|brutal  the run's difficulty (AI.DifficultyTable; a co-op
    ///                                    host's counts for all). Without it: the menu's choice, «Обычно»;
    ///                                    with -phazelessAutopilot «Спокойно». In a duel: its enemies are
    ///                                    made by that difficulty's last row (the boss's moves)
    ///   -phazelessFloors N               floors in a run, the last the boss's (default 5; 1 to 99)
    ///   -phazelessStartFloor N           begin every run on floor N (1 = the first; for trying the
    ///                                    boss: N = the number of floors)
    ///   -phazelessAutoRestart [seconds]  a run that is over begins anew by itself after so many
    ///                                    seconds (default 6), as if the end screen's button were
    ///                                    pressed (alone or as the host; for unattended runs)
    ///   -phazelessDropAll                every dead enemy drops everything it held and wore (the
    ///                                    old rule; LootRules: the host's counts in co-op)
    ///   -phazelessMovesTour dir          photograph the dash, the kick, a slam, the spikes and a brazier
    ///                                    in the first room (MovesTour), then quit
    ///   -phazelessPathsTour dir          photograph the path screen, the storm stance's charges and bolt,
    ///                                    a change of stance (PathsTour), then quit
    ///   -phazelessNoHazards              no hazards in the rooms (every peer of a co-op game must say it)
    ///   -phazelessNoRewards              no rewards between rooms (to compare with the game
    ///                                    without them; the host's counts in co-op)
    ///   -phazelessCareful                with the autopilot: it fights as the careful script of the
    ///                                    boss's tests does (keeps its distance, lets the guard work,
    ///                                    strikes into openings) instead of holding attack
    ///   -phazelessCombat free|committed  the combat mode, in either scene (read by CombatSettings);
    ///                                    without it the one in Resources/Combat/CombatSettings
    ///
    ///   -phazelessLoadout sword|sword+shield|mace|mace+shield
    ///                                    what the player holds at the start, in either scene (Loadouts)
    ///
    ///   -phazelessNoArmour               nobody wears any (ArmourSettings; the host's counts in co-op)
    ///   -phazelessWear padded-coat|mail|breastplate|helmet, or one with +helmet, and
    ///   -phazelessSkeletonWears ...      what the player and the skeletons wear in the sandbox
    ///
    /// And -phazelessDuel left,right with its own options: no dungeon at all but two AI fighters
    /// in an arena (see <see cref="Phazeless.Duel.AiDuelShow"/>).
    ///
    /// Everything that happens is logged as one "[PhazelessDungeon] ..." line (floors, rooms
    /// woken and cleared, doors, deaths; with any of these options also a "tick" line a second).
    /// </summary>
    public sealed class DungeonCommandLine
    {
        public const string SandboxOption = "-phazelessSandbox";
        public const string SeedOption = "-phazelessDungeonSeed";
        public const string RoomsOption = "-phazelessRooms";
        public const string ScreenshotOption = "-phazelessScreenshot";
        public const string ScreenshotEveryOption = "-phazelessScreenshotEvery";
        public const string QuitOption = "-phazelessQuitAfter";
        public const string AutopilotOption = "-phazelessAutopilot";
        public const string AutoTakeOption = "-phazelessAutoTake";
        public const string DuelOption = "-phazelessDuel";
        /// <summary>skeletons | ghouls | mixed (as always): who is in the rooms.</summary>
        public const string EnemiesOption = "-phazelessEnemies";
        public const string DuelSeedOption = "-phazelessDuelSeed";
        public const string DuelRoundsOption = "-phazelessDuelRounds";
        public const string DuelTimeLimitOption = "-phazelessDuelTimeLimit";
        public const string PlayerHealthOption = "-phazelessPlayerHealth";
        public const string FloorsOption = "-phazelessFloors";
        public const string StartFloorOption = "-phazelessStartFloor";
        public const string AutoRestartOption = "-phazelessAutoRestart";
        public const string NoRewardsOption = "-phazelessNoRewards";
        public const string NoHazardsOption = "-phazelessNoHazards";
        public const string MovesTourOption = "-phazelessMovesTour";
        public const string PathsTourOption = "-phazelessPathsTour";
        public const string CarefulOption = "-phazelessCareful";
        // Options only the sandbox has: they mean the sandbox.
        static readonly string[] SandboxOnlyOptions = { "-phazelessBot", "-phazelessSkeletons", "-phazelessTestEvents", ArmourSettings.PlayerOption, ArmourSettings.SkeletonOption };

        public bool GoToSandbox;
        public string SandboxReason;
        /// <summary>Why this scene, in words, for the one log line about it.</summary>
        public string SceneReason => GoToSandbox
            ? SandboxReason
            : "neither -phazelessSandbox nor a sandbox-only option (-phazelessBot, -phazelessSkeletons, -phazelessTestEvents, -phazelessWear, -phazelessSkeletonWears) was given" +
              " (-phazelessHost, -phazelessJoin, -phazelessTrace, -phazelessQuitAfter and -phazelessScreenshot work in both scenes)";
        public int? Seed, Rooms;
        /// <summary>Floors in a run; the floor (0 the first) every run begins on.</summary>
        public int? Floors, StartFloor;
        /// <summary>Seconds after which a run that is over begins anew by itself; below 0: never.</summary>
        public float AutoRestart = -1f;
        public float? PlayerHealth;
        public readonly List<(string Path, float Seconds)> Screenshots = new List<(string, float)>();
        public string ScreenshotDir;
        /// <summary>-phazelessMovesTour dir: photograph the dash, the kick and the hazards (MovesTour) and quit.</summary>
        public string MovesTourDir;
        /// <summary>-phazelessPathsTour dir: photograph the paths (PathsTour) and quit.</summary>
        public string PathsTourDir;
        public float ScreenshotEvery;
        public float QuitAfter = -1f;
        public bool Autopilot;
        public bool AutoTake;
        /// <summary>No rewards between rooms.</summary>
        public bool NoRewards;
        /// <summary>No hazards in the rooms (in co-op every peer must say so: each builds them from the layout).</summary>
        public bool NoHazards;
        /// <summary>The autopilot fights carefully (DungeonAutopilot.Careful).</summary>
        public bool Careful;
        /// <summary>Only this kind of enemy; null: mixed.</summary>
        public EnemyKind? Enemies;
        /// <summary>Two AI fighters in an arena instead of any of the game's scenes.</summary>
        public (DuelFighter Left, DuelFighter Right)? Duel;
        public (Loadout Left, Loadout Right) DuelLoadouts;
        public (Outfit Left, Outfit Right) DuelOutfits;
        public int DuelSeed = 1, DuelRounds;
        public float DuelTimeLimit = AiDuel.DefaultTimeLimit;
        /// <summary>Set by the network side when it takes over -phazelessQuitAfter (it says goodbye to the session first).</summary>
        public bool QuitHandledElsewhere;
        public readonly List<string> Problems = new List<string>();

        /// <summary>True if any option for the dungeon itself was given.</summary>
        public bool Any => Seed.HasValue || Rooms.HasValue || PlayerHealth.HasValue || Floors.HasValue || StartFloor.HasValue || AutoRestart >= 0f ||
                           Screenshots.Count > 0 || ScreenshotDir != null || QuitAfter >= 0f || Autopilot || NoRewards || NoHazards || MovesTourDir != null || PathsTourDir != null || Problems.Count > 0;

        static bool IsOption(string arg) => arg.Length > 1 && arg[0] == '-' && char.IsLetter(arg[1]);
        static bool TryFloat(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        static bool TryInt(string s, out int v) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v);

        static bool TryFighters(string s, out (DuelFighter, DuelFighter) pair, out (Loadout, Loadout) loadouts, out (Outfit, Outfit) outfits)
        {
            pair = default;
            outfits = default;
            loadouts = default;
            var parts = (s ?? "").Split(',');
            if (parts.Length != 2 || !TryFighter(parts[0], out var left, out var holdsLeft, out var wearsLeft) || !TryFighter(parts[1], out var right, out var holdsRight, out var wearsRight)) return false;
            pair = (left, right);
            loadouts = (holdsLeft, holdsRight);
            outfits = (wearsLeft, wearsRight);
            return true;
        }

        static bool TryFighter(string s, out DuelFighter fighter, out Loadout loadout, out Outfit outfit)
        {
            outfit = default;
            int slash = s.IndexOf('/');
            if (slash >= 0 && !Outfit.TryParse(s.Substring(slash + 1), out outfit)) { fighter = default; loadout = default; return false; }
            if (slash >= 0) s = s.Substring(0, slash);
            loadout = s == "ghoul" ? Loadout.Dagger : s == "warden" ? Loadout.Greatsword : s.StartsWith("brute") ? Loadout.Mace : Loadout.Sword;
            int colon = s.IndexOf(':');
            bool known = colon < 0 || Loadouts.TryParse(s.Substring(colon + 1), out loadout);
            if (colon >= 0) s = s.Substring(0, colon);
            fighter = s == "autopilot" ? DuelFighter.Autopilot : s == "ghoul" ? DuelFighter.Ghoul : s == "warden" ? DuelFighter.Warden : s == "brute" ? DuelFighter.Brute : DuelFighter.Skeleton;
            return known && (s == "autopilot" || s == "skeleton" || s == "ghoul" || s == "warden" || s == "brute");
        }

        public static DungeonCommandLine Parse(string[] args)
        {
            var o = new DungeonCommandLine();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string next = i + 1 < args.Length && !IsOption(args[i + 1]) ? args[i + 1] : null;
                string after = next != null && i + 2 < args.Length && !IsOption(args[i + 2]) ? args[i + 2] : null;
                switch (a)
                {
                    case SandboxOption:
                        o.GoToSandbox = true;
                        o.SandboxReason = SandboxOption + " was given";
                        break;
                    case SeedOption:
                        if (next != null && TryInt(next, out int seed)) { o.Seed = seed; i++; }
                        else o.Problems.Add($"{SeedOption} wants a whole number");
                        break;
                    case RoomsOption:
                        if (next != null && TryInt(next, out int rooms)) { o.Rooms = Mathf.Clamp(rooms, DungeonParameters.MinRooms, DungeonParameters.MaxRooms); i++; }
                        else o.Problems.Add($"{RoomsOption} wants a whole number");
                        break;
                    case FloorsOption:
                        if (next != null && TryInt(next, out int floors) && floors >= 1) { o.Floors = Mathf.Min(floors, DungeonParameters.MaxFloors); i++; }
                        else o.Problems.Add($"{FloorsOption} wants a whole number from 1");
                        break;
                    case StartFloorOption:
                        if (next != null && TryInt(next, out int start) && start >= 1) { o.StartFloor = start - 1; i++; }
                        else o.Problems.Add($"{StartFloorOption} wants a whole number from 1");
                        break;
                    case AutoRestartOption:
                        o.AutoRestart = 6f;
                        if (next != null && TryFloat(next, out float restart) && restart >= 0f) { o.AutoRestart = restart; i++; }
                        break;
                    case PlayerHealthOption:
                        if (next != null && TryFloat(next, out float hp) && hp > 0f) { o.PlayerHealth = hp; i++; }
                        else o.Problems.Add($"{PlayerHealthOption} wants a number above 0");
                        break;
                    case ScreenshotOption:
                        if (next == null) { o.Problems.Add($"{ScreenshotOption} wants path [seconds]"); break; }
                        float at = 3f;
                        i++;
                        if (after != null && TryFloat(after, out float s)) { at = s; i++; }
                        o.Screenshots.Add((next, at));
                        break;
                    case PathsTourOption:
                        if (next != null) { o.PathsTourDir = next; i++; }
                        else o.Problems.Add($"{PathsTourOption} wants a folder");
                        break;
                    case MovesTourOption:
                        if (next != null) { o.MovesTourDir = next; i++; }
                        else o.Problems.Add($"{MovesTourOption} wants a folder");
                        break;
                    case ScreenshotEveryOption:
                        if (next != null && after != null && TryFloat(after, out float every) && every > 0f)
                        {
                            o.ScreenshotDir = next;
                            o.ScreenshotEvery = every;
                            i += 2;
                        }
                        else o.Problems.Add($"{ScreenshotEveryOption} wants dir seconds");
                        break;
                    case QuitOption:
                        if (next != null && TryFloat(next, out float q)) { o.QuitAfter = q; i++; }
                        else o.Problems.Add($"{QuitOption} wants seconds");
                        break;
                    case DuelOption:
                        if (TryFighters(next, out var pair, out var holds, out var wear)) { o.Duel = pair; o.DuelLoadouts = holds; o.DuelOutfits = wear; i++; }
                        else o.Problems.Add($"{DuelOption} wants two of skeleton, ghoul, warden, brute, autopilot with a comma between, each perhaps with :loadout ({Loadouts.Names}) and /armour ({ArmourSettings.Names})");
                        break;
                    case EnemiesOption:
                        if (next == "mixed" || next == "skeletons" || next == "ghouls" || next == "brutes")
                        {
                            o.Enemies = next == "mixed" ? (EnemyKind?)null : next == "ghouls" ? EnemyKind.Ghoul : next == "brutes" ? EnemyKind.Brute : EnemyKind.Skeleton;
                            i++;
                        }
                        else o.Problems.Add($"{EnemiesOption} wants mixed, skeletons, ghouls or brutes");
                        break;
                    case DuelSeedOption:
                        if (next != null && TryInt(next, out int duelSeed)) { o.DuelSeed = duelSeed; i++; }
                        else o.Problems.Add($"{DuelSeedOption} wants a whole number");
                        break;
                    case DuelRoundsOption:
                        if (next != null && TryInt(next, out int rounds)) { o.DuelRounds = Mathf.Max(0, rounds); i++; }
                        else o.Problems.Add($"{DuelRoundsOption} wants a whole number");
                        break;
                    case DuelTimeLimitOption:
                        if (next != null && TryFloat(next, out float limit) && limit > 0f) { o.DuelTimeLimit = limit; i++; }
                        else o.Problems.Add($"{DuelTimeLimitOption} wants seconds");
                        break;
                    case AutoTakeOption:
                        o.AutoTake = true;
                        break;
                    case AutopilotOption:
                        o.Autopilot = true;
                        break;
                    case NoHazardsOption:
                        o.NoHazards = true;
                        break;
                    case NoRewardsOption:
                        o.NoRewards = true;
                        break;
                    case CarefulOption:
                        o.Careful = true;
                        break;
                    default:
                        if (!o.GoToSandbox && System.Array.IndexOf(SandboxOnlyOptions, a) >= 0)
                        {
                            o.GoToSandbox = true;
                            o.SandboxReason = a + " (an option of the sandbox's)";
                        }
                        break;
                }
            }
            return o;
        }
    }

    /// <summary>
    /// Carries out the dungeon's command-line options (see <see cref="DungeonCommandLine"/>):
    /// screenshots, quitting, the autopilot, and a log line a second.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class DungeonCli : MonoBehaviour
    {
        DungeonBootstrap _bootstrap;
        DungeonCommandLine _options;
        readonly List<(string Path, float Seconds)> _shots = new List<(string, float)>();
        float _nextEvery;
        int _everyCount;
        float _nextTick;
        bool _quitting;
        float _overFor;
        readonly HashSet<Health> _hooked = new HashSet<Health>();

        static string F(float v) => v.ToString("F2", CultureInfo.InvariantCulture);

        /// <summary>The body this peer plays (for the log lines). Null: the offline player. Set by the network side while online.</summary>
        public System.Func<GameObject> PlayerSource;

        public void Init(DungeonBootstrap bootstrap)
        {
            _bootstrap = bootstrap;
            _options = bootstrap.CommandLine;
            foreach (var p in _options.Problems) DungeonRun.Log("failed: " + p);
            _shots.AddRange(_options.Screenshots);
            _nextEvery = _options.ScreenshotEvery;
            if (Application.isBatchMode)
            {
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = 60;
            }
            Application.runInBackground = true;
            bootstrap.PlayerCreated += OnPlayerCreated;
        }

        void OnPlayerCreated(GameObject player)
        {
            if (!_options.Autopilot || player == null) return;
            var pc = player.GetComponent<PlayerController>();
            if (pc != null) pc.ApplyLocally = false;
            var pilot = player.AddComponent<DungeonAutopilot>();
            pilot.Run = _bootstrap.Run;
            pilot.TakesItems = _options.AutoTake;
            pilot.Careful = _options.Careful;
            pilot.Rewards = _bootstrap.Rewards;
        }

        void Update()
        {
            float t = Time.realtimeSinceStartup;
            HookCharacters();

            for (int i = _shots.Count - 1; i >= 0; i--)
            {
                if (t < _shots[i].Seconds) continue;
                Capture(_shots[i].Path);
                _shots.RemoveAt(i);
            }
            if (_options.ScreenshotDir != null && t >= _nextEvery)
            {
                _nextEvery += _options.ScreenshotEvery;
                _everyCount++;
                Capture(System.IO.Path.Combine(_options.ScreenshotDir, $"shot_{_everyCount:0000}.png"));
            }
            if (t >= _nextTick)
            {
                _nextTick = t + 1f;
                Tick();
            }
            var rules = _bootstrap.Rules;
            if (_options.AutoRestart >= 0f && rules != null && rules.IsOver && rules.Authority)
            {
                _overFor += Time.unscaledDeltaTime;
                if (_overFor >= _options.AutoRestart)
                {
                    _overFor = 0f;
                    DungeonRun.Log("auto restart");
                    rules.AskForNewRun();
                }
            }
            else _overFor = 0f;
            if (_options.QuitAfter >= 0f && !_quitting && !_options.QuitHandledElsewhere && t >= _options.QuitAfter)
            {
                _quitting = true;
                DungeonRun.Log($"quit t={F(t)}");
                Application.Quit(0);
            }
        }

        void Capture(string path)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                DungeonRun.Log($"failed: screenshot {path}: this player renders nothing (-nographics)");
                return;
            }
            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
            ScreenCapture.CaptureScreenshot(path);
            DungeonRun.Log($"screenshot path={path} t={F(Time.realtimeSinceStartup)} {State()}");
        }

        string State()
        {
            var run = _bootstrap.Run;
            if (run == null || run.Layout == null) return "";
            // As any peer sees them (on a co-op client the skeletons are the host's).
            int alive = 0;
            foreach (var h in CharacterRegistry.All)
                if (h != null && h.Faction == Faction.Undead && !h.IsDead && h.gameObject.scene == gameObject.scene) alive++;
            int open = 0;
            foreach (var d in run.World.Doors) if (d.IsOpen) open++;
            var player = PlayerSource != null ? PlayerSource() : _bootstrap.Player;
            string where = "";
            if (player != null)
            {
                var p = player.GetComponent<ActiveRagdoll>().Pelvis.position;
                var h = player.GetComponent<Health>();
                where = $" player={F(p.x)},{F(p.z)} room={run.AreaAt(p)} hp={F(h.Current)}{(h.IsDead ? " dead" : "")}";
            }
            var rules = _bootstrap.Rules;
            string phase = rules != null ? $" run={rules.Phase.ToString().ToLowerInvariant()} run_seconds={F(rules.Record.Seconds)}" : "";
            return $"floor={run.Floor + 1} seed={run.Layout.Seed} furthest={run.FurthestRoom} skeletons_alive={alive} doors_open={open}/{run.World.Doors.Count} exit_open={run.ExitOpen}{phase}{where}";
        }

        void Tick() => DungeonRun.Log($"tick t={F(Time.realtimeSinceStartup)} {State()}");

        void HookCharacters()
        {
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || !_hooked.Add(h)) continue;
                string who = h.name;
                h.Damaged += (hit, dmg) => DungeonRun.Log($"damaged who={who} part={hit.Part} dmg={F(dmg)} hp={F(h != null ? h.Current : 0f)}");
                h.Died += () => DungeonRun.Log($"died who={who}");
                h.Revived += () => DungeonRun.Log($"revived who={who}");
            }
        }
    }
}
