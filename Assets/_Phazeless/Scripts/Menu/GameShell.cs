using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Phazeless.AI;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Duel;
using Phazeless.Net;
using Phazeless.Sandbox;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Phazeless.Menu
{
    public enum MenuPage { Main, Coop, Arena, Duel, Settings, Controls, Pause, NewRun }

    /// <summary>One line of a menu page: a button, a value to change with left / right, or a text field.</summary>
    public sealed class MenuRow
    {
        public string Label;
        public System.Func<string> Value;
        public System.Action Activate;
        public System.Action<int> Change;
        public System.Func<string> GetText;
        public System.Action<string> SetText;
        public int MaxLength = 64;
        /// <summary>Not a control: a line of the controls table.</summary>
        public bool Info;

        public bool IsText => GetText != null;
        public bool Selectable => !Info && (Activate != null || Change != null || IsText);
    }

    /// <summary>
    /// The game around the game: the main menu (in the Menu scene), the pause menu over any other
    /// scene (Esc), the settings and controls pages, starting what the main menu offers and
    /// leaving back to it. One for the whole process (DontDestroyOnLoad), made by the Menu scene;
    /// a scene loaded directly (the editor, the tests) has none, and no Esc menu.
    ///
    /// Pause: offline it stops the game (time scale 0, sounds paused); in a co-op session the
    /// world goes on (the host simulates for everybody) and the menu only takes this player's
    /// input (<see cref="PlayerInputReader.ClaimEverything"/>): the character stands, holds no
    /// button and does not follow the mouse. Esc does not open it while a text field (the co-op
    /// panel's address) has the keyboard: there Esc only leaves the field.
    ///
    /// Leaving to the main menu ends the co-op session first (saying goodbye, waiting for it to
    /// close), then loads the Menu scene; time scale, sounds, input claims, the cursor and what the
    /// menu chose for the arena are put back as at the start of the process.
    ///
    /// The view is IMGUI, drawn on a 720 pixel high canvas scaled to the screen; mouse (hover,
    /// click, the ◄ ► of a value) and keyboard (arrows or W/S, A/D, Enter or Space, Esc).
    /// Tests drive the model through the public methods (batch mode draws no GUI).
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class GameShell : MonoBehaviour
    {
        public static GameShell Instance { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => Instance = null;

        public static void Log(string message) => Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessMenu] " + message);

        public static GameShell Ensure()
        {
            if (Instance != null) return Instance;
            var go = new GameObject("Game Shell");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<GameShell>();
            return Instance;
        }

        /// <summary>For tests: the shell goes at once, and with it whatever it had stopped.</summary>
        public static void DestroyForTests()
        {
            if (Instance == null) return;
            Instance.RestoreWorld();
            DestroyImmediate(Instance.gameObject);
            Instance = null;
        }

        // ------------------------------------------------------------------ state

        public GameSettings Settings { get; private set; } = new GameSettings();
        readonly List<MenuPage> _stack = new List<MenuPage>();
        readonly Dictionary<MenuPage, int> _selected = new Dictionary<MenuPage, int>();
        readonly Dictionary<MenuPage, List<MenuRow>> _rows = new Dictionary<MenuPage, List<MenuRow>>();

        /// <summary>The page shown; null: none (playing).</summary>
        public MenuPage? Page => _stack.Count > 0 ? _stack[_stack.Count - 1] : (MenuPage?)null;
        /// <summary>True while the menu is over a game (not in the Menu scene).</summary>
        public bool PauseOpen => _stack.Count > 0 && _stack[0] == MenuPage.Pause;
        /// <summary>True while the pause menu has stopped the game (offline only).</summary>
        public bool StoppedTheWorld { get; private set; }
        /// <summary>True from a start or a leave until the scene it goes to is there.</summary>
        public bool Busy { get; private set; }
        /// <summary>What went wrong last (a failed host or join), shown on the co-op page.</summary>
        public string Error { get; private set; } = "";
        /// <summary>The co-op session that a Join from the menu started, while it is still connecting.</summary>
        public DungeonNetwork Joining { get; private set; }
        public int Leaves { get; private set; }

        // The co-op page's fields (a CoopPanel's defaults: 127.0.0.1, port 7777).
        public string Address;
        public string Port;
        // The arena's and the duel's choices.
        public Loadout ArenaPlayerHolds = Loadout.Sword, ArenaSkeletonHolds = Loadout.Sword;
        public Outfit ArenaPlayerWears, ArenaSkeletonWears;
        public DuelFighter DuelLeft = DuelFighter.Skeleton, DuelRight = DuelFighter.Autopilot;
        public Loadout DuelLeftHolds = Loadout.Sword, DuelRightHolds = Loadout.Sword;
        public Outfit DuelLeftWears, DuelRightWears;

        string _focusText; // the text field to give the keyboard to in the next OnGUI
        bool _unfocusText;
        bool _textFocused;
        Vector2 _lastMouse;

        void Awake()
        {
            var panel = new CoopPanel();
            Address = panel.Address;
            Port = panel.Port;
            SceneManager.sceneLoaded += OnSceneLoaded;
            // The run's end screen leaves through here: a co-op session is ended first.
            Phazeless.Dungeon.RunScreen.LeaveToMenu = () => LeaveToMenu();
        }

        void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (Instance == this) Instance = null;
            Phazeless.Dungeon.RunScreen.LeaveToMenu = null;
        }

        /// <summary>The saved settings into the game, at the start of the process (the command line on top).</summary>
        public void ApplySettingsAtStart(string[] args)
        {
            Settings = GameSettings.Load();
            Settings.Apply(args);
            Settings.ApplyScreen(args);
            // The sounds' recordings are read once a process, on the main thread (~3 s): here, as the
            // game starts, and not when the first floor has just appeared (FeedbackHub asks again then: nothing to do).
            if (!Application.isBatchMode && Phazeless.Feedback.FeedbackSettings.Active.MasterVolume > 0f) Phazeless.Feedback.SoundBank.Prepare();
            Log(Inv($"settings volume={Settings.Volume:F2} effects={(Settings.Effects ? "on" : "off")} kick={Settings.CameraKick:F2} fullscreen={(Settings.Fullscreen ? "on" : "off")} from {GameSettings.FilePath}"));
        }

        static string Inv(System.FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

        /// <summary>A setting was changed in the menu: into the game at once, and saved.</summary>
        public void SettingsChanged(bool screen = false)
        {
            Settings.Clamp();
            Settings.Apply(MenuStart.Args);
            if (screen) Settings.ApplyScreen(MenuStart.Args);
            Settings.Save();
        }

        // ------------------------------------------------------------------ pages

        public void ShowMainMenu()
        {
            _stack.Clear();
            _stack.Add(MenuPage.Main);
            _selected[MenuPage.Main] = 0;
            Busy = false;
        }

        public void Open(MenuPage page)
        {
            _stack.Add(page);
            _selected[page] = FirstSelectable(page, 0, 1);
        }

        /// <summary>Esc, or the Back row: the page before; from the pause menu, back to the game. The main menu stays.</summary>
        public void Back()
        {
            if (_stack.Count == 0) return;
            if (_stack.Count == 1)
            {
                if (_stack[0] == MenuPage.Pause) Resume();
                return;
            }
            _stack.RemoveAt(_stack.Count - 1);
            _focusText = null;
            _unfocusText = true;
        }

        public void OpenPause()
        {
            if (Busy || MenuStart.InMenuScene || _stack.Count > 0) return;
            _stack.Add(MenuPage.Pause);
            _selected[MenuPage.Pause] = 0;
            Log("pause " + (Online ? "(co-op: the world goes on)" : "(offline: the game stops)"));
            UpdatePause();
        }

        public void Resume()
        {
            if (!PauseOpen) return;
            _stack.Clear();
            _textFocused = false;
            RestoreWorld();
            HoldPointer();
            Log("resume");
        }

        /// <summary>What Esc does now. Returns false if it did nothing.</summary>
        public bool HandleEscape()
        {
            if (Busy) return false;
            if (_textFocused && _stack.Count > 0)
            {
                _unfocusText = true; // Esc leaves the field
                return true;
            }
            if (_stack.Count == 0)
            {
                // Somebody else's text field (the co-op panel's) has the keyboard: the Esc is its.
                if (PlayerInputReader.KeyboardClaimed) return false;
                OpenPause();
                return PauseOpen;
            }
            Back();
            return true;
        }

        public IReadOnlyList<MenuRow> Rows(MenuPage page)
        {
            if (!_rows.TryGetValue(page, out var rows)) _rows[page] = rows = BuildRows(page);
            return rows;
        }

        public int Selected(MenuPage page) => _selected.TryGetValue(page, out int i) ? i : 0;

        int FirstSelectable(MenuPage page, int from, int step)
        {
            var rows = Rows(page);
            for (int k = 0; k < rows.Count; k++)
            {
                int i = ((from + step * k) % rows.Count + rows.Count) % rows.Count;
                if (rows[i].Selectable) return i;
            }
            return 0;
        }

        public void Move(int step)
        {
            if (!(Page is MenuPage page)) return;
            _selected[page] = FirstSelectable(page, Selected(page) + step, step);
            _unfocusText = true;
        }

        public void ActivateSelected()
        {
            if (!(Page is MenuPage page)) return;
            var row = Rows(page)[Selected(page)];
            if (row.IsText) _focusText = TextControl(page, Selected(page));
            else if (row.Activate != null) row.Activate();
            else row.Change?.Invoke(1);
        }

        public void ChangeSelected(int step)
        {
            if (!(Page is MenuPage page)) return;
            Rows(page)[Selected(page)].Change?.Invoke(step);
        }

        /// <summary>The row with this label on the page shown, made the selected one (for tests and the tour).</summary>
        public MenuRow SelectRow(string label)
        {
            if (!(Page is MenuPage page)) return null;
            var rows = Rows(page);
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Label == label)
                {
                    _selected[page] = i;
                    return rows[i];
                }
            return null;
        }

        static T Next<T>(T[] all, T now, int step)
        {
            int i = System.Array.IndexOf(all, now);
            if (i < 0) i = 0;
            return all[((i + step) % all.Length + all.Length) % all.Length];
        }

        /// <summary>What one can hold in the combat mode in use (FreeAim: the sword only).</summary>
        static Loadout[] Holdable => CombatSettings.CurrentMode == CombatMode.Committed ? Loadouts.All : new[] { Loadout.Sword };

        public static readonly Outfit[] Outfits =
        {
            default,
            Outfit.Of(ItemKind.PaddedCoat), Outfit.Of(ItemKind.Mail), Outfit.Of(ItemKind.Breastplate), Outfit.Of(ItemKind.Helmet),
            Outfit.Of(ItemKind.PaddedCoat, ItemKind.Helmet), Outfit.Of(ItemKind.Mail, ItemKind.Helmet), Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet),
        };

        static Outfit[] Wearable => ArmourSettings.InUse ? Outfits : new Outfit[] { default };

        static readonly DuelFighter[] Fighters = { DuelFighter.Skeleton, DuelFighter.Ghoul, DuelFighter.Warden, DuelFighter.Autopilot };

        MenuRow Button(string label, System.Action act) => new MenuRow { Label = label, Activate = act };
        MenuRow Choice(string label, System.Func<string> value, System.Action<int> change) => new MenuRow { Label = label, Value = value, Change = change };
        MenuRow BackRow(string label = "Назад") => Button(label, Back);

        List<MenuRow> BuildRows(MenuPage page)
        {
            switch (page)
            {
                case MenuPage.Main:
                    return new List<MenuRow>
                    {
                        Button("Новый забег", OpenNewRun),
                        Button("Совместная игра", () => { Error = ""; Open(MenuPage.Coop); }),
                        Button("Тренировочная арена", () => Open(MenuPage.Arena)),
                        Button("Бой двух ИИ", () => Open(MenuPage.Duel)),
                        Button("Настройки", () => Open(MenuPage.Settings)),
                        Button("Управление", () => Open(MenuPage.Controls)),
                        Button("Выход", Quit),
                    };
                case MenuPage.Coop:
                    return new List<MenuRow>
                    {
                        new MenuRow { Label = "Адрес", GetText = () => Address, SetText = v => Address = v, MaxLength = 64 },
                        new MenuRow { Label = "Порт", GetText = () => Port, SetText = v => Port = v, MaxLength = 5 },
                        Choice("Сложность (у хоста)", () => DifficultyTable.Title(Settings.Difficulty), s => { Settings.Difficulty = Next(Difficulties, Settings.Difficulty, s); SettingsChanged(); }),
                        Button("Создать игру (хост)", () => CoopFromMenu(true)),
                        Button("Подключиться", () => CoopFromMenu(false)),
                        BackRow(),
                    };
                case MenuPage.Arena:
                    return new List<MenuRow>
                    {
                        Choice("Игрок держит", () => MenuText.Of(ArenaPlayerHolds), s => ArenaPlayerHolds = Next(Holdable, ArenaPlayerHolds, s)),
                        Choice("Игрок носит", () => MenuText.Of(ArenaPlayerWears), s => ArenaPlayerWears = Next(Wearable, ArenaPlayerWears, s)),
                        Choice("Скелет держит", () => MenuText.Of(ArenaSkeletonHolds), s => ArenaSkeletonHolds = Next(Holdable, ArenaSkeletonHolds, s)),
                        Choice("Скелет носит", () => MenuText.Of(ArenaSkeletonWears), s => ArenaSkeletonWears = Next(Wearable, ArenaSkeletonWears, s)),
                        Button("Начать", StartArena),
                        BackRow(),
                    };
                case MenuPage.Duel:
                    return new List<MenuRow>
                    {
                        Choice("Слева", () => MenuText.Of(DuelLeft), s => DuelLeft = Next(Fighters, DuelLeft, s)),
                        Choice("    держит", () => MenuText.Of(DuelLeftHolds), s => DuelLeftHolds = Next(Holdable, DuelLeftHolds, s)),
                        Choice("    носит", () => MenuText.Of(DuelLeftWears), s => DuelLeftWears = Next(Wearable, DuelLeftWears, s)),
                        Choice("Справа", () => MenuText.Of(DuelRight), s => DuelRight = Next(Fighters, DuelRight, s)),
                        Choice("    держит ", () => MenuText.Of(DuelRightHolds), s => DuelRightHolds = Next(Holdable, DuelRightHolds, s)),
                        Choice("    носит ", () => MenuText.Of(DuelRightWears), s => DuelRightWears = Next(Wearable, DuelRightWears, s)),
                        Button("Начать", StartDuel),
                        BackRow(),
                    };
                case MenuPage.Settings:
                    return new List<MenuRow>
                    {
                        Choice("Громкость", () => MenuText.Percent(Settings.Volume), s => { Settings.Volume = Mathf.Round(Settings.Volume * 10f + s) / 10f; SettingsChanged(); }),
                        Choice("Эффекты", () => MenuText.OnOff(Settings.Effects), s => { Settings.Effects = !Settings.Effects; SettingsChanged(); }),
                        Choice("Тряска камеры", () => MenuText.Percent(Settings.CameraKick), s => { Settings.CameraKick = Mathf.Round(Settings.CameraKick * 4f + s) / 4f; SettingsChanged(); }),
                        Choice("Экран", () => Settings.Fullscreen ? "во весь экран" : "в окне", s => { Settings.Fullscreen = !Settings.Fullscreen; SettingsChanged(screen: true); }),
                        BackRow(),
                    };
                case MenuPage.Controls:
                {
                    var rows = new List<MenuRow>();
                    foreach (var (keys, action) in Controls(CombatSettings.CurrentMode)) rows.Add(new MenuRow { Label = keys, Value = () => action, Info = true });
                    rows.Add(BackRow());
                    return rows;
                }
                case MenuPage.NewRun:
                {
                    var rows = new List<MenuRow>();
                    foreach (var d in Difficulties)
                    {
                        var chosen = d;
                        rows.Add(Button(DifficultyTable.Title(d), () => StartNewRun(chosen)));
                    }
                    rows.Add(BackRow());
                    return rows;
                }
                case MenuPage.Pause:
                    return new List<MenuRow>
                    {
                        Button("Продолжить", Resume),
                        Button("Настройки", () => Open(MenuPage.Settings)),
                        Button("Управление", () => Open(MenuPage.Controls)),
                        Button("Выйти в главное меню", () => LeaveToMenu()),
                    };
            }
            return new List<MenuRow>();
        }

        /// <summary>The controls page's lines in this combat mode (see <see cref="PlayerInputReader.Bindings"/>).</summary>
        public static List<(string Keys, string Action)> Controls(CombatMode mode)
        {
            var lines = new List<(string, string)>();
            foreach (var (keys, committed, free) in PlayerInputReader.Bindings)
            {
                string action = mode == CombatMode.Committed ? committed : free ?? committed;
                if (!string.IsNullOrEmpty(action)) lines.Add((keys, action));
            }
            return lines;
        }

        /// <summary>A line under the page: what the command line overrides, a co-op error, ...</summary>
        string Note(MenuPage page)
        {
            switch (page)
            {
                case MenuPage.Coop:
                    if (!string.IsNullOrEmpty(Error)) return "Не вышло: " + Error;
                    return "Хост: другие подключаются к адресу этого компьютера и этому порту (UDP). Игра — подземелье. Сложность выбирает хост.";
                case MenuPage.NewRun:
                {
                    int i = Selected(page);
                    var d = i >= 0 && i < Difficulties.Length ? Difficulties[i] : Settings.Difficulty;
                    return DifficultyTable.Describe(d) + (d == Settings.Difficulty ? "\n(выбрано в прошлый раз)" : "");
                }
                case MenuPage.Settings:
                {
                    var args = MenuStart.Args;
                    var notes = new List<string>();
                    if (System.Array.IndexOf(args, Phazeless.Feedback.FeedbackSettings.MuteOption) >= 0) notes.Add("звук выключен командной строкой (-phazelessMute)");
                    if (System.Array.IndexOf(args, Phazeless.Feedback.FeedbackSettings.NoEffectsOption) >= 0) notes.Add("эффекты выключены командной строкой (-phazelessNoEffects)");
                    if (GameSettings.ScreenIsCommandLines(args) && !Application.isEditor && !Application.isBatchMode) notes.Add("экран задан командной строкой");
                    const string about = "Эффекты — искры, щепки, пыль и толчок камеры. Настройки только этого компьютера, по сети не передаются.";
                    return notes.Count > 0 ? about + "\n" + string.Join("; ", notes) + "." : about;
                }
                case MenuPage.Arena:
                    return "Арена с манекеном, ящиками и одним скелетом. Esc — пауза и выход в меню.";
                case MenuPage.Duel:
                    return "Бои идут один за другим. Q/E и колесо мыши — камера, Esc — выход в меню.";
                case MenuPage.Pause:
                {
                    string state = Online ? "Совместная игра: мир не остановлен, персонаж стоит." : "Игра остановлена.";
                    var taken = TakenThisRun();
                    return taken.Count > 0 ? state + "\n\nВзято за забег:\n" + string.Join("\n", taken) : state;
                }
            }
            return null;
        }

        /// <summary>What this player took in the run so far (the pause menu lists it); empty outside a run or without rewards.</summary>
        public static List<string> TakenThisRun()
        {
            var rewards = FindAnyObjectByType<Phazeless.Dungeon.RunRewards>();
            if (rewards == null || !rewards.RewardsOn) return new List<string>();
            return rewards.Mine.TakenLines();
        }

        static string Title(MenuPage page)
        {
            switch (page)
            {
                case MenuPage.Coop: return "Совместная игра";
                case MenuPage.Arena: return "Тренировочная арена";
                case MenuPage.Duel: return "Бой двух ИИ";
                case MenuPage.Settings: return "Настройки";
                case MenuPage.Controls: return "Управление";
                case MenuPage.Pause: return "Пауза";
                case MenuPage.NewRun: return "Новый забег: сложность";
                default: return "PHAZELESS";
            }
        }

        // ------------------------------------------------------------------ starting things

        /// <summary>Everything a start sets back as it was at the start of the process.</summary>
        void ResetForStart()
        {
            _stack.Clear();
            RestoreWorld();
            PlayerInputReader.ReleaseClaims();
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            var args = MenuStart.Args;
            Loadouts.Choice = Loadouts.TryParseCommandLine(args, out var held, out _) ? held : Loadout.Sword;
            ArmourSettings.SandboxPlayer = ArmourSettings.TryParseCommandLine(args, ArmourSettings.PlayerOption, out var wears, out _) ? wears : default;
            ArmourSettings.SandboxSkeleton = ArmourSettings.TryParseCommandLine(args, ArmourSettings.SkeletonOption, out var skeletonWears, out _) ? skeletonWears : default;
            SandboxBootstrap.SkeletonLoadout = Loadout.Sword;
            Joining = null;
            _pendingNet = null;
            _textFocused = false;
            HoldPointer();
        }

        // A click on the menu goes down on a menu row and comes up in the game: until that button
        // is let go it is the menu's (PlayerInputReader: a press belongs to whoever has the pointer
        // when it begins), or the first thing the new scene sees is a sword blow.
        bool _holdPointer;
        int _holdPointerUntil;

        void HoldPointer()
        {
            _holdPointer = true;
            _holdPointerUntil = Time.frameCount + 3;
            PlayerInputReader.ClaimPointer();
        }

        static bool AnyMouseButtonDown()
        {
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            var mouse = Mouse.current;
            return mouse != null && (mouse.leftButton.isPressed || mouse.rightButton.isPressed);
#else
            return Input.GetMouseButton(0) || Input.GetMouseButton(1);
#endif
        }

        void UpdatePointerHold()
        {
            if (!_holdPointer) return;
            if (Time.frameCount <= _holdPointerUntil || AnyMouseButtonDown()) PlayerInputReader.ClaimPointer();
            else _holdPointer = false;
        }

        void Load(string path, string what)
        {
            Busy = true;
            Log("start " + what);
            SceneManager.LoadScene(path, LoadSceneMode.Single);
        }

        static readonly Difficulty[] Difficulties = { Difficulty.Calm, Difficulty.Normal, Difficulty.Brutal };

        /// <summary>«Новый забег»: the page of difficulties, the one chosen last selected.</summary>
        void OpenNewRun()
        {
            Open(MenuPage.NewRun);
            _selected[MenuPage.NewRun] = Mathf.Max(0, System.Array.IndexOf(Difficulties, Settings.Difficulty));
        }

        /// <summary>A run at this difficulty, which is remembered for the next.</summary>
        public void StartNewRun(Difficulty difficulty)
        {
            if (Busy) return;
            if (Settings.Difficulty != difficulty)
            {
                Settings.Difficulty = difficulty;
                SettingsChanged();
            }
            StartNewRun();
        }

        /// <summary>A run at the difficulty chosen last (or the command line's).</summary>
        public void StartNewRun()
        {
            if (Busy) return;
            UseDifficulty();
            ResetForStart();
            Load(MenuStart.DungeonScenePath, "run");
        }

        /// <summary>What runs begun from the menu are played at: the command line's choice wins over the remembered one.</summary>
        void UseDifficulty()
        {
            DifficultyTable.Current = DifficultyTable.FromCommandLine(MenuStart.Args, out _) ?? Settings.Difficulty;
            Log("difficulty " + DifficultyTable.Name(DifficultyTable.Current));
        }

        (bool Host, string Address, ushort Port)? _pendingNet;

        void CoopFromMenu(bool host)
        {
            if (!ushort.TryParse((Port ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ushort port) || port == 0)
            {
                Error = "порт — это число от 1 до 65535.";
                return;
            }
            if (!host && string.IsNullOrWhiteSpace(Address))
            {
                Error = "нужен адрес.";
                return;
            }
            if (host) StartHost(port);
            else StartJoin(Address.Trim(), port);
        }

        /// <summary>The dungeon, hosted on <paramref name="port"/>.</summary>
        public void StartHost(ushort port)
        {
            if (Busy) return;
            UseDifficulty();
            ResetForStart();
            Error = "";
            _pendingNet = (true, null, port);
            Load(MenuStart.DungeonScenePath, $"host port={port}");
        }

        /// <summary>A host's dungeon. If the join fails, back to the co-op page with the reason.</summary>
        public void StartJoin(string address, ushort port)
        {
            if (Busy) return;
            ResetForStart();
            Error = "";
            _pendingNet = (false, address, port);
            Load(MenuStart.DungeonScenePath, $"join {address}:{port}");
        }

        public void StartArena()
        {
            if (Busy) return;
            ResetForStart();
            Loadouts.Choice = ArenaPlayerHolds;
            ArmourSettings.SandboxPlayer = ArenaPlayerWears;
            ArmourSettings.SandboxSkeleton = ArenaSkeletonWears;
            SandboxBootstrap.SkeletonLoadout = ArenaSkeletonHolds;
            Load(MenuStart.SandboxScenePath, $"arena player={ArenaPlayerHolds.Name()}/{ArenaPlayerWears.Name} skeleton={ArenaSkeletonHolds.Name()}/{ArenaSkeletonWears.Name}");
        }

        public void StartDuel()
        {
            if (Busy) return;
            ResetForStart();
            Busy = true;
            Log($"start duel {DuelLeft}:{DuelLeftHolds.Name()}/{DuelLeftWears.Name} {DuelRight}:{DuelRightHolds.Name()}/{DuelRightWears.Name}");
            var from = new GameObject("Duel From Menu");
            var show = AiDuelShow.OpenInstead(from);
            show.LeftFighter = DuelLeft;
            show.RightFighter = DuelRight;
            show.LeftLoadout = DuelLeftHolds;
            show.RightLoadout = DuelRightHolds;
            show.LeftOutfit = DuelLeftWears;
            show.RightOutfit = DuelRightWears;
            show.Seed = Mathf.Max(1, (int)(System.DateTime.Now.Ticks % 100000));
            show.gameObject.SetActive(true);
            Busy = false;
        }

        public void Quit()
        {
            Log("quit");
            Application.Quit(0);
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return;
            _network = null;
            _sandboxNetwork = null;
            if (_holdPointer) _holdPointerUntil = Time.frameCount + 3; // the new scene's first frames too
            if (scene.path == MenuStart.MenuScenePath) return; // the bootstrap shows the menu
            Busy = false;
            if (_pendingNet.HasValue && scene.path == MenuStart.DungeonScenePath)
            {
                var pending = _pendingNet.Value;
                _pendingNet = null;
                StartCoroutine(StartSession(pending.Host, pending.Address, pending.Port));
            }
        }

        IEnumerator StartSession(bool host, string address, ushort port)
        {
            Busy = true;
            yield return null; // the network component's Start first
            Busy = false;
            var net = FindAnyObjectByType<DungeonNetwork>();
            if (net == null)
            {
                BackToMenuWithError("в сцене подземелья нет совместной игры.");
                yield break;
            }
            bool ok = host ? net.Host(port) : net.Join(address, port);
            if (!ok)
            {
                BackToMenuWithError(net.LastError);
                yield break;
            }
            if (!host) Joining = net;
        }

        void BackToMenuWithError(string error)
        {
            Log("failed: " + error);
            Error = MenuText.NetError(error);
            StartCoroutine(Leave(MenuPage.Coop));
        }

        // ------------------------------------------------------------------ leaving

        /// <summary>To the main menu: ends a co-op session first (see the class comment).</summary>
        public void LeaveToMenu()
        {
            if (Busy) return;
            StartCoroutine(Leave(null));
        }

        IEnumerator Leave(MenuPage? thenOpen)
        {
            Busy = true;
            _stack.Clear();
            RestoreWorld();
            Joining = null;
            Log("leave to the menu");
            var dungeons = FindObjectsByType<DungeonNetwork>();
            var sandboxes = FindObjectsByType<SandboxNetwork>();
            foreach (var d in dungeons) if (d.State != NetSessionState.Offline) d.Disconnect();
            foreach (var s in sandboxes) if (s.State != NetSessionState.Offline) s.Disconnect();
            float until = Time.realtimeSinceStartup + 5f;
            while (Time.realtimeSinceStartup < until)
            {
                bool any = false;
                foreach (var d in dungeons) if (d != null && d.State != NetSessionState.Offline) any = true;
                foreach (var s in sandboxes) if (s != null && s.State != NetSessionState.Offline) any = true;
                if (!any) break;
                yield return null;
            }
            yield return null; // an ended session destroys its object at the end of the frame
            // Whatever is left of a session (NetworkManager keeps itself across scenes) goes now.
            foreach (var manager in FindObjectsByType<NetworkManager>())
            {
                Log("a NetworkManager was still there: destroyed");
                Destroy(manager.gameObject);
            }
            ResetForStart();
            Leaves++;
            SceneManager.LoadScene(MenuStart.MenuScenePath, LoadSceneMode.Single);
            for (int i = 0; i < 600 && !(MenuStart.InMenuScene && Page == MenuPage.Main); i++) yield return null;
            Busy = false;
            if (thenOpen.HasValue && Page == MenuPage.Main) Open(thenOpen.Value);
        }

        // ------------------------------------------------------------------ every frame

        DungeonNetwork _network;
        SandboxNetwork _sandboxNetwork;

        /// <summary>True while this peer is in a co-op session (then the pause menu stops nothing).</summary>
        public bool Online
        {
            get
            {
                if (_network == null && _sandboxNetwork == null)
                {
                    _network = FindAnyObjectByType<DungeonNetwork>();
                    _sandboxNetwork = FindAnyObjectByType<SandboxNetwork>();
                }
                return (_network != null && _network.State != NetSessionState.Offline) ||
                       (_sandboxNetwork != null && _sandboxNetwork.State != NetSessionState.Offline);
            }
        }

        void Update()
        {
            if (EscapePressed()) HandleEscape();
            UpdatePause();
            UpdatePointerHold();

            // A join from the menu that ended before it got in: back to the co-op page.
            if (Joining != null && !Busy)
            {
                if (Joining.State == NetSessionState.Connected) Joining = null;
                else if (Joining.State == NetSessionState.Offline)
                {
                    string error = Joining.LastError;
                    Joining = null;
                    BackToMenuWithError(string.IsNullOrEmpty(error) ? "не удалось подключиться." : error);
                }
            }
        }

        void UpdatePause()
        {
            if (!PauseOpen)
            {
                if (StoppedTheWorld) RestoreWorld();
                return;
            }
            PlayerInputReader.ClaimEverything();
            // Asked every frame: a session may begin or end under the menu.
            bool stop = !Online;
            if (stop != StoppedTheWorld || (stop && Time.timeScale != 0f))
            {
                StoppedTheWorld = stop;
                Time.timeScale = stop ? 0f : 1f;
                AudioListener.pause = stop;
            }
        }

        /// <summary>Time runs and sounds play (what the pause menu stopped).</summary>
        void RestoreWorld()
        {
            if (StoppedTheWorld || Time.timeScale == 0f) Time.timeScale = 1f;
            AudioListener.pause = false;
            StoppedTheWorld = false;
        }

        static bool EscapePressed()
        {
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            return kb != null && kb.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }

        // ------------------------------------------------------------------ the view (IMGUI)

        const float CanvasHeight = 720f;
        const float PanelWidth = 720f;
        const float RowHeight = 44f;
        const string TextPrefix = "Phazeless.Menu.Text.";

        GUIStyle _title, _pageTitle, _subtitle, _row, _rowValue, _note, _info, _infoValue, _field, _hint;
        Texture2D _white;

        static string TextControl(MenuPage page, int row) => TextPrefix + page + "." + row;

        void MakeStyles()
        {
            if (_title != null) return;
            _white = Texture2D.whiteTexture;
            var label = GUI.skin.label;
            _title = new GUIStyle(label) { fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.93f, 0.89f, 0.8f) } };
            _pageTitle = new GUIStyle(_title) { fontSize = 34 };
            _subtitle = new GUIStyle(label) { fontSize = 18, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.65f, 0.63f, 0.6f) } };
            _row = new GUIStyle(label) { fontSize = 24, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.9f, 0.88f, 0.84f) } };
            _rowValue = new GUIStyle(_row) { alignment = TextAnchor.MiddleCenter };
            _info = new GUIStyle(label) { fontSize = 18, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.95f, 0.85f, 0.55f) } };
            _infoValue = new GUIStyle(label) { fontSize = 18, wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.88f, 0.86f, 0.82f) } };
            _note = new GUIStyle(label) { fontSize = 17, wordWrap = true, alignment = TextAnchor.UpperCenter, normal = { textColor = new Color(0.75f, 0.73f, 0.68f) } };
            _hint = new GUIStyle(label) { fontSize = 15, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.55f, 0.54f, 0.52f) } };
            _field = new GUIStyle(GUI.skin.textField) { fontSize = 22, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(8, 8, 4, 4) };
        }

        void Fill(Rect r, Color c)
        {
            var old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, _white);
            GUI.color = old;
        }

        void OnGUI()
        {
            if (!(Page is MenuPage page)) return;
            GUI.depth = -1000; // over every other IMGUI of the game
            MakeStyles();
            float scale = Screen.height / CanvasHeight;
            var oldMatrix = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            float width = Screen.width / scale;
            var e = Event.current;

            if (PauseOpen) Fill(new Rect(0f, 0f, width, CanvasHeight), new Color(0f, 0f, 0f, 0.68f));

            bool main = page == MenuPage.Main;
            float x = Mathf.Round((width - PanelWidth) / 2f);
            float y = main ? 70f : 40f;
            GUI.Label(new Rect(0f, y, width, main ? 64f : 54f), Title(page), main ? _title : _pageTitle);
            y += main ? 64f : 54f;
            if (main) GUI.Label(new Rect(0f, y, width, 26f), "физика ближнего боя · подземелье · до 4 игроков", _subtitle);
            y += main ? 50f : 20f;

            var rows = Rows(page);
            int selected = Selected(page);
            bool mouseMoved = (e.mousePosition - _lastMouse).sqrMagnitude > 0.5f;
            if (e.type == EventType.Repaint) _lastMouse = e.mousePosition;
            bool info = page == MenuPage.Controls;
            float rowH = info ? 28f : RowHeight; // (18 lines and «Назад» above the hint at 720 high)
            float panelH = rows.Count * rowH + 16f;
            Fill(new Rect(x - 12f, y - 8f, PanelWidth + 24f, panelH), new Color(0.09f, 0.085f, 0.09f, 0.92f));

            string focused = GUI.GetNameOfFocusedControl();
            _textFocused = focused != null && focused.StartsWith(TextPrefix, System.StringComparison.Ordinal);
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var r = new Rect(x, y + i * rowH, PanelWidth, rowH - 4f);
                if (row.Info)
                {
                    if (i % 2 == 0) Fill(r, new Color(1f, 1f, 1f, 0.035f));
                    GUI.Label(new Rect(r.x + 10f, r.y, 230f, r.height), row.Label, _info);
                    GUI.Label(new Rect(r.x + 250f, r.y, r.width - 250f, r.height), row.Value(), _infoValue);
                    continue;
                }
                if (row.Selectable && mouseMoved && r.Contains(e.mousePosition) && selected != i)
                {
                    _selected[page] = selected = i;
                    if (!row.IsText) _unfocusText = true;
                }
                if (i == selected) Fill(r, new Color(0.62f, 0.42f, 0.2f, 0.55f));
                if (i == selected) Fill(new Rect(r.x, r.y, 5f, r.height), new Color(0.98f, 0.78f, 0.4f));
                bool valued = row.Value != null || row.IsText;
                GUI.Label(new Rect(r.x + 18f, r.y, valued ? 330f : r.width - 36f, r.height), row.Label, _row);
                var valueRect = new Rect(r.x + 350f, r.y + 3f, r.width - 360f, r.height - 6f);
                if (row.IsText)
                {
                    string name = TextControl(page, i);
                    GUI.SetNextControlName(name);
                    string text = GUI.TextField(valueRect, row.GetText(), row.MaxLength, _field);
                    if (text != row.GetText()) row.SetText(text);
                    if (_textFocused && focused == name) PlayerInputReader.ClaimKeyboard();
                }
                else if (row.Value != null)
                {
                    GUI.Label(valueRect, row.Change != null ? "◄   " + row.Value() + "   ►" : row.Value(), _rowValue);
                    if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition) && row.Change != null)
                    {
                        _selected[page] = selected = i;
                        float third = valueRect.width / 3f;
                        row.Change(e.mousePosition.x < valueRect.x + third ? -1 : 1);
                        e.Use();
                    }
                }
                if (e.type == EventType.MouseDown && e.button == 0 && r.Contains(e.mousePosition) && row.Activate != null)
                {
                    _selected[page] = selected = i;
                    e.Use();
                    row.Activate();
                    if (Page != page) break; // the page changed under us: draw it next time
                }
            }
            y += panelH + 10f;

            string note = Note(page);
            if (!string.IsNullOrEmpty(note))
            {
                float h = _note.CalcHeight(new GUIContent(note), PanelWidth + 24f);
                if (PauseOpen) Fill(new Rect(x - 12f, y - 6f, PanelWidth + 24f, h + 12f), new Color(0.09f, 0.085f, 0.09f, 0.92f));
                GUI.Label(new Rect(x - 12f, y, PanelWidth + 24f, h), note, _note);
            }
            if (Busy) GUI.Label(new Rect(0f, CanvasHeight - 90f, width, 30f), "Загрузка...", _subtitle);
            if (PauseOpen) Fill(new Rect(x - 12f, CanvasHeight - 44f, PanelWidth + 24f, 32f), new Color(0.09f, 0.085f, 0.09f, 0.92f));
            GUI.Label(new Rect(0f, CanvasHeight - 40f, width, 24f),
                "Мышь или клавиши: ↑ ↓ — выбор,  Enter — выбрать,  ← → — изменить" + (page == MenuPage.Pause ? ",  Esc — продолжить" : main ? "" : ",  Esc — назад"), _hint);

            if (_focusText != null)
            {
                GUI.FocusControl(_focusText);
                _focusText = null;
            }
            else if (_unfocusText)
            {
                if (_textFocused) GUI.FocusControl(null);
                _unfocusText = false;
            }

            if (e.type == EventType.KeyDown) HandleKey(e);
            // The menu has the mouse and the keys: nothing under it (the co-op panel) gets them.
            if (e.type == EventType.MouseDown || e.type == EventType.MouseUp || e.type == EventType.ScrollWheel || e.type == EventType.KeyDown)
                e.Use();
            if (PauseOpen || !MenuStart.InMenuScene) PlayerInputReader.ClaimEverything();
            GUI.matrix = oldMatrix;
        }

        void HandleKey(Event e)
        {
            var k = e.keyCode;
            if (k == KeyCode.Escape || k == KeyCode.None) return; // Esc: see Update
            if (_textFocused)
            {
                if (k == KeyCode.Return || k == KeyCode.KeypadEnter) _unfocusText = true;
                else if (k == KeyCode.UpArrow) Move(-1);
                else if (k == KeyCode.DownArrow) Move(1);
                return;
            }
            switch (k)
            {
                case KeyCode.UpArrow: case KeyCode.W: Move(-1); break;
                case KeyCode.DownArrow: case KeyCode.S: Move(1); break;
                case KeyCode.LeftArrow: case KeyCode.A: ChangeSelected(-1); break;
                case KeyCode.RightArrow: case KeyCode.D: ChangeSelected(1); break;
                case KeyCode.Return: case KeyCode.KeypadEnter: case KeyCode.Space: ActivateSelected(); break;
            }
        }

        // ------------------------------------------------------------------ the rewards' tour (-phazelessRewardTour)

        public void StartRewardTour(string dir) => StartCoroutine(RewardTour(dir));

        /// <summary>
        /// Screenshots of the rewards in a built game, with the autopilot playing (it walks to each
        /// altar and waits: the tour opens the cards and takes the first). The prompt at the first
        /// altar, its cards, the pause menu with the list after the second, then (after the third, or
        /// on a timer) the end screen: a host or a lone player ends the run by putting every player
        /// down; a co-op client waits for it. Then quits.
        /// </summary>
        IEnumerator RewardTour(string dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            Application.runInBackground = true;
            Phazeless.Dungeon.DungeonBootstrap boot = null;
            while (boot == null || boot.Run == null || boot.Run.Layout == null)
            {
                yield return new WaitForSecondsRealtime(0.5f);
                boot = FindAnyObjectByType<Phazeless.Dungeon.DungeonBootstrap>();
            }
            var screen = boot.RewardScreen;
            string who = Online && _network != null && _network.Session != null && !_network.Session.IsHost ? "client" : Online ? "host" : "solo";
            int taken = 0;
            float began = Time.realtimeSinceStartup;
            while (taken < 3 && Time.realtimeSinceStartup - began < 240f)
            {
                foreach (var pilot in FindObjectsByType<Phazeless.Dungeon.DungeonAutopilot>()) pilot.AsksForRewards = false;
                who = Online && _network != null && _network.Session != null && !_network.Session.IsHost ? "client" : Online ? "host" : "solo";
                if (screen.InReach < 0 || PauseOpen) { yield return null; continue; }
                int room = screen.InReach;
                if (taken == 0)
                {
                    yield return new WaitForSecondsRealtime(0.5f);
                    yield return Shot(dir, $"{who}-1-altar-prompt");
                }
                if (!screen.Open(room)) { yield return null; continue; }
                if (taken == 0) yield return Shot(dir, $"{who}-2-cards");
                else yield return new WaitForSecondsRealtime(0.5f);
                screen.Pick(0);
                taken++;
                Log($"reward tour took {taken} room={room}");
                yield return new WaitForSecondsRealtime(1f);
                if (taken == 2)
                {
                    OpenPause();
                    yield return Shot(dir, $"{who}-3-pause-list");
                    Resume();
                }
            }
            foreach (var pilot in FindObjectsByType<Phazeless.Dungeon.DungeonAutopilot>()) pilot.AsksForRewards = true;
            var rules = boot.Rules;
            if (who == "host")
            {
                // The clients take theirs too (and photograph them) before the run ends for everybody.
                float since = Time.realtimeSinceStartup;
                while (Time.realtimeSinceStartup - since < 90f)
                {
                    bool all = true;
                    for (int s = 0; s < Phazeless.Dungeon.RunRecord.Slots; s++)
                    {
                        if (!rules.Record.Players[s].Present) continue;
                        var r = boot.Rewards.Of(s);
                        if (r.Have.Total + r.Heals + r.Gear.Count < 3) all = false;
                    }
                    if (all) break;
                    yield return new WaitForSecondsRealtime(0.5f);
                }
                yield return new WaitForSecondsRealtime(6f);
            }
            if (rules.Authority)
            {
                // Everybody down: the run is over.
                foreach (var h in CharacterRegistry.All)
                    if (h != null && h.Faction == Faction.Players && !h.IsDead && !h.IsReplica)
                        h.ApplyHit(new HitInfo { Part = Phazeless.Character.BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 1e6f });
            }
            float waited = Time.realtimeSinceStartup;
            while (!rules.IsOver && Time.realtimeSinceStartup - waited < 60f) yield return null;
            yield return new WaitForSecondsRealtime(1.5f);
            yield return Shot(dir, $"{who}-4-end-screen");
            Log("reward tour done");
            if (who == "client") yield return new WaitForSecondsRealtime(3f);
            Quit();
        }

        // ------------------------------------------------------------------ the tour (-phazelessMenuTour)

        public void StartTour(string dir) => StartCoroutine(Tour(dir));

        IEnumerator Shot(string dir, string name)
        {
            yield return new WaitForSecondsRealtime(0.6f);
            string path = System.IO.Path.Combine(dir, $"{Screen.width}x{Screen.height}-{name}.png");
            ScreenCapture.CaptureScreenshot(path);
            Log("screenshot " + path + " page=" + (Page?.ToString() ?? "none") + " scene=" + SceneManager.GetActiveScene().name);
            yield return new WaitForSecondsRealtime(0.4f);
        }

        IEnumerator WaitWhileBusy()
        {
            yield return null;
            while (Busy) yield return null;
        }

        IEnumerator Tour(string dir)
        {
            System.IO.Directory.CreateDirectory(dir);
            Application.runInBackground = true;
            yield return new WaitForSecondsRealtime(1f);
            yield return Shot(dir, "01-main");
            Open(MenuPage.Coop);
            yield return Shot(dir, "02-coop");
            Error = "порт — это число от 1 до 65535.";
            yield return Shot(dir, "03-coop-error");
            Error = "";
            Back();
            Open(MenuPage.Arena);
            ArenaSkeletonHolds = Loadout.MaceShield;
            ArenaSkeletonWears = Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet);
            ArenaPlayerWears = Outfit.Of(ItemKind.Mail);
            SelectRow("Скелет носит");
            yield return Shot(dir, "04-arena");
            Back();
            Open(MenuPage.Duel);
            yield return Shot(dir, "05-duel");
            Back();
            Open(MenuPage.Settings);
            yield return Shot(dir, "06-settings");
            Back();
            Open(MenuPage.Controls);
            yield return Shot(dir, "07-controls");
            Back();
            OpenNewRun();
            yield return Shot(dir, "07b-new-run");
            Back();

            StartArena();
            yield return WaitWhileBusy();
            yield return new WaitForSecondsRealtime(4f);
            yield return Shot(dir, "08-arena-game");
            LeaveToMenu();
            yield return WaitWhileBusy();

            StartNewRun();
            yield return WaitWhileBusy();
            yield return new WaitForSecondsRealtime(3f);
            yield return Shot(dir, "09-run");
            OpenPause();
            yield return Shot(dir, "10-pause");
            Open(MenuPage.Settings);
            yield return Shot(dir, "11-pause-settings");
            Back();
            Open(MenuPage.Controls);
            yield return Shot(dir, "12-pause-controls");
            Back();
            LeaveToMenu();
            yield return WaitWhileBusy();
            yield return Shot(dir, "13-main-again");

            StartHost(MenuStart.TourPort);
            yield return WaitWhileBusy();
            yield return new WaitForSecondsRealtime(3f);
            OpenPause();
            yield return Shot(dir, "14-pause-coop");
            LeaveToMenu();
            yield return WaitWhileBusy();

            StartDuel();
            yield return new WaitForSecondsRealtime(5f);
            yield return Shot(dir, "15-duel-game");
            OpenPause();
            yield return Shot(dir, "16-duel-pause");
            LeaveToMenu();
            yield return WaitWhileBusy();
            Log("tour done");
            Quit();
        }
    }
}
