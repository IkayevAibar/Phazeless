using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Duel;
using Phazeless.Dungeon;
using Phazeless.Feedback;
using Phazeless.Menu;
using Phazeless.Net;
using Phazeless.Sandbox;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The main menu, the pause menu and the settings (<see cref="GameShell"/>): which starts skip
    /// the menu, start / pause / leave / start again offline and as a co-op host with nothing left
    /// over, Esc and a text field, the settings file and the command line over it. Batch mode draws
    /// no IMGUI, so these drive the menu's model (what a key or a click would call).
    /// </summary>
    public class MenuPlayModeTests
    {
        const float Dt = 1f / 60f;
        // Ports of their own (the other co-op tests use 47811... and 48411...).
        const ushort HostPort = 48921;
        const ushort NobodyPort = 48929;

        float _savedFixedDt, _savedCaptureDt, _savedVolume, _savedMaster, _savedKick;
        bool _savedEffects, _savedRunInBackground;
        int _savedFrameRate, _savedVSync, _savedSolverIterations, _savedVelocityIterations;
        string _settingsPath;
        readonly List<string> _errors = new List<string>();

        void OnLog(string message, string stackTrace, LogType type)
        {
            // Netcode's own error for a join nobody answers (the failed-join test wants exactly that).
            bool expected = _joinMayFail && message.StartsWith("Failed to connect to server");
            if (!expected && (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)) _errors.Add($"{type}: {message}");
            if (message.Contains("NetworkManager was still there")) _forcedCleanups++;
        }
        int _forcedCleanups;
        bool _joinMayFail;

        void AssertNoErrors(string test) => Assert.IsEmpty(_errors, test + ": errors were logged:\n" + string.Join("\n", _errors));

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedCaptureDt = Time.captureDeltaTime;
            _savedRunInBackground = Application.runInBackground;
            // The duel's show caps a batch run at 60 frames a second: every test after it would run in real time.
            _savedFrameRate = Application.targetFrameRate;
            _savedSolverIterations = Physics.defaultSolverIterations;
            _savedVelocityIterations = Physics.defaultSolverVelocityIterations;
            _savedVSync = QualitySettings.vSyncCount;
            _savedVolume = AudioListener.volume;
            var feedback = FeedbackSettings.Active;
            _savedMaster = feedback.MasterVolume;
            _savedEffects = feedback.Effects;
            _savedKick = feedback.KickStrength;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            _settingsPath = System.IO.Path.Combine(Application.temporaryCachePath, "phazeless-menu-test-" + System.Guid.NewGuid().ToString("N") + ".txt");
            GameSettings.PathOverride = _settingsPath; // never the player's own file
            MenuStart.ArgsOverrideForTests = new string[0]; // a plain start
            MenuBootstrap.ForgetStartForTests();
            DungeonBootstrap.SeedOverrideForTests = 12;
            _errors.Clear();
            _forcedCleanups = 0;
            _joinMayFail = false;
            Application.logMessageReceived += OnLog;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            Application.logMessageReceived -= OnLog;
            GameShell.DestroyForTests();
            // A run begun from the menu sets the difficulty the menu remembers: the next test is at «Спокойно» again.
            Phazeless.AI.DifficultyTable.Current = Phazeless.AI.Difficulty.Calm;
            // Whatever a failed test left stopped goes again, or every test after it would hang.
            Time.timeScale = 1f;
            AudioListener.pause = false;
            foreach (var manager in Object.FindObjectsByType<NetworkManager>()) Object.Destroy(manager.gameObject);
            yield return null;
            var empty = SceneManager.CreateScene("After Menu Test " + System.Guid.NewGuid().ToString("N"));
            SceneManager.SetActiveScene(empty);
            for (int i = SceneManager.sceneCount - 1; i >= 0; i--)
            {
                var s = SceneManager.GetSceneAt(i);
                if (s != empty && s.isLoaded) yield return SceneManager.UnloadSceneAsync(s);
            }
            yield return null;
            Assert.AreEqual(0, Object.FindObjectsByType<NetworkManager>().Length, "a NetworkManager outlived the test");
            PlayerInputReader.ReleaseClaims();
            DungeonBootstrap.SeedOverrideForTests = null;
            MenuStart.ArgsOverrideForTests = null;
            GameSettings.PathOverride = null;
            MenuBootstrap.ForgetStartForTests();
            Loadouts.Choice = Loadout.Sword;
            ArmourSettings.SandboxPlayer = default;
            ArmourSettings.SandboxSkeleton = default;
            SandboxBootstrap.SkeletonLoadout = Loadout.Sword;
            var feedback = FeedbackSettings.Active;
            feedback.MasterVolume = _savedMaster;
            feedback.Effects = _savedEffects;
            feedback.KickStrength = _savedKick;
            AudioListener.volume = _savedVolume;
            if (System.IO.File.Exists(_settingsPath)) System.IO.File.Delete(_settingsPath);
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Application.runInBackground = _savedRunInBackground;
            Application.targetFrameRate = _savedFrameRate;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
            QualitySettings.vSyncCount = _savedVSync;
        }

        // ------------------------------------------------------------------ helpers

        static IEnumerator Until(System.Func<bool> done, float realSeconds, string what)
        {
            float until = Time.realtimeSinceStartup + realSeconds;
            while (!done())
            {
                if (Time.realtimeSinceStartup > until) Assert.Fail($"{what}: not within {realSeconds} s");
                yield return null;
            }
        }

        static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        static GameShell Shell => GameShell.Instance;
        static bool InMainMenu => Shell != null && MenuStart.InMenuScene && Shell.Page == MenuPage.Main && !Shell.Busy;

        IEnumerator OpenMenuScene()
        {
            SceneManager.LoadScene(MenuStart.MenuScenePath, LoadSceneMode.Single);
            yield return Until(() => InMainMenu, 10f, $"the main menu ({MenuStart.MenuScenePath}, is it in the build settings?)");
        }

        IEnumerator InDungeon()
        {
            yield return Until(() => Shell != null && !Shell.Busy && SceneManager.GetActiveScene().path == MenuStart.DungeonScenePath &&
                                     Object.FindAnyObjectByType<DungeonBootstrap>() is DungeonBootstrap b && b.Run != null && b.Run.Layout != null, 15f, "the dungeon");
        }

        IEnumerator LeaveAndCheck(string test)
        {
            Shell.LeaveToMenu();
            yield return Until(() => InMainMenu, 15f, test + ": back in the main menu");
            yield return Frames(8); // the click that left holds the pointer for a few frames
            AssertNothingLeftOver(test);
        }

        void AssertNothingLeftOver(string test)
        {
            Assert.AreEqual(0, _forcedCleanups, test + ": the session did not end by itself: the menu had to destroy its NetworkManager");
            Assert.AreEqual(1f, Time.timeScale, test + ": time scale after leaving");
            Assert.IsFalse(AudioListener.pause, test + ": sounds still paused after leaving");
            Assert.AreEqual(0, Object.FindObjectsByType<NetworkManager>().Length, test + ": a NetworkManager outlived the session");
            Assert.IsNull(Object.FindAnyObjectByType<DungeonBootstrap>(), test + ": the dungeon is still there");
            Assert.IsNull(Object.FindAnyObjectByType<SandboxBootstrap>(), test + ": the arena is still there");
            Assert.IsNull(Object.FindAnyObjectByType<AiDuelShow>(), test + ": the duel is still there");
            Assert.AreEqual(0, CharacterRegistry.All.Count(h => h != null), test + ": characters are still registered");
            Assert.AreEqual(1, Object.FindObjectsByType<GameShell>().Length, test + ": shells");
            Assert.IsFalse(PlayerInputReader.KeyboardClaimed || PlayerInputReader.PointerClaimed, test + ": input still claimed");
            Assert.AreEqual(CursorLockMode.None, Cursor.lockState, test + ": cursor locked");
            Assert.IsTrue(Cursor.visible, test + ": cursor hidden");
            Assert.AreEqual(Loadout.Sword, Loadouts.Choice, test + ": what the player holds was not put back");
            Assert.AreEqual(Loadout.Sword, SandboxBootstrap.SkeletonLoadout, test + ": what the arena's skeleton holds was not put back");
            Assert.IsTrue(ArmourSettings.SandboxPlayer.Nothing && ArmourSettings.SandboxSkeleton.Nothing, test + ": what the arena's fighters wear was not put back");
            Assert.IsNull(Shell.Joining, test + ": a join is still watched");
        }

        // ------------------------------------------------------------------ which starts show the menu

        /// <summary>Every -phazeless... option in the game's code (constants of the runtime and network assemblies).</summary>
        static List<string> OptionsInCode()
        {
            var found = new HashSet<string>();
            foreach (var asm in new[] { typeof(DungeonCommandLine).Assembly, typeof(NetSession).Assembly })
                foreach (var type in asm.GetTypes())
                    foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                        if (f.IsLiteral && f.FieldType == typeof(string) && f.GetRawConstantValue() is string v && v.StartsWith("-phazeless")) found.Add(v);
            return found.OrderBy(v => v).ToList();
        }

        [Test]
        public void CommandLine_AnyOptionThatStartsSomething_SkipsTheMenu()
        {
            var options = OptionsInCode();
            Debug.Log("[TEST] menu options found in code: " + string.Join(" ", options));
            Assert.Greater(options.Count, 15, "the options were not found in the code");
            foreach (var must in new[] { "-phazelessSandbox", "-phazelessHost", "-phazelessJoin", "-phazelessScreenshot", "-phazelessQuitAfter", "-phazelessDuel", "-phazelessAutopilot", "-phazelessBot", "-phazelessDungeonSeed" })
                Assert.Contains(must, options, "an option was not found in the code");
            foreach (var option in options)
            {
                bool preference = System.Array.IndexOf(MenuStart.PreferenceOnlyOptions, option) >= 0;
                bool skips = MenuStart.SkipsMenu(new[] { "Phazeless.exe", option, "1" }, false, out string why);
                Assert.AreEqual(!preference, skips, $"{option}: {why}");
            }
            Assert.IsFalse(MenuStart.SkipsMenu(new[] { "Phazeless.exe" }, false, out _), "a plain start skipped the menu");
            Assert.IsFalse(MenuStart.SkipsMenu(new string[0], false, out _));
            Assert.IsFalse(MenuStart.SkipsMenu(new[] { "Phazeless.exe", "-phazelessMute", "-phazelessNoEffects", "-screen-fullscreen", "0" }, false, out _),
                "options that only set the sound and the screen skipped the menu");
            Assert.IsTrue(MenuStart.SkipsMenu(new[] { "Phazeless.exe" }, true, out _), "batch mode showed the menu");
            Assert.IsTrue(MenuStart.SkipsMenu(new[] { "Phazeless.exe", "-phazelessMute", "-phazelessSandbox" }, false, out _));
            Assert.IsFalse(MenuStart.SkipsMenu(new[] { "Phazeless.exe", MenuStart.TourOption, "shots" }, true, out _), "the menu tour skipped the menu");
        }

        /// <summary>A start with an option goes on into the Dungeon scene exactly as before (the Menu scene does nothing else).</summary>
        [UnityTest]
        public IEnumerator MenuScene_WithAnOption_GoesStraightIntoTheDungeon()
        {
            MenuStart.ArgsOverrideForTests = new[] { "Phazeless.exe", "-phazelessDungeonSeed", "12" };
            SceneManager.LoadScene(MenuStart.MenuScenePath, LoadSceneMode.Single);
            yield return InDungeon();
            Assert.IsNull(Shell.Page, "a menu is open over the game");
            Assert.IsNotNull(Object.FindAnyObjectByType<DungeonBootstrap>().Player, "no player");
            // Esc gives the pause menu there too.
            Assert.IsTrue(Shell.HandleEscape());
            Assert.IsTrue(Shell.PauseOpen);
            yield return LeaveAndCheck("option start");
            AssertNoErrors("option start");
        }

        // ------------------------------------------------------------------ settings

        [Test]
        public void Settings_AreSavedReadAndApplied_AndTheCommandLineWins()
        {
            var s = new GameSettings { Volume = 0.3f, Effects = false, CameraKick = 1.5f, Fullscreen = false };
            s.Save();
            var back = GameSettings.Load();
            Assert.AreEqual(0.3f, back.Volume, 1e-4f);
            Assert.IsFalse(back.Effects);
            Assert.AreEqual(1.5f, back.CameraKick, 1e-4f);
            Assert.IsFalse(back.Fullscreen);
            StringAssert.Contains("volume=0.3", System.IO.File.ReadAllText(_settingsPath), "the file is not the one the test asked for");

            var junk = GameSettings.Read("volume=7\nkick=-2\neffects=abc\nnonsense\n=1");
            Assert.AreEqual(1f, junk.Volume, "the volume was not clamped");
            Assert.AreEqual(0f, junk.CameraKick, "the kick was not clamped");
            Assert.IsTrue(junk.Effects, "an unreadable value did not keep its default");

            var asset = Resources.Load<FeedbackSettings>(FeedbackSettings.ResourcePath);
            float assetKick = asset != null ? asset.KickStrength : 1f;
            float master = FeedbackSettings.Active.MasterVolume;
            back.Apply(new string[0]);
            Assert.AreEqual(0.3f, AudioListener.volume, 1e-4f, "the volume");
            Assert.IsFalse(FeedbackSettings.Active.Effects, "effects");
            Assert.AreEqual(assetKick * 1.5f, FeedbackSettings.Active.KickStrength, 1e-4f, "the camera's kick");
            Assert.AreEqual(master, FeedbackSettings.Active.MasterVolume, "the settings changed the feedback's own volume");

            back.Effects = true;
            back.Apply(new[] { "Phazeless.exe", FeedbackSettings.NoEffectsOption });
            Assert.IsFalse(FeedbackSettings.Active.Effects, "-phazelessNoEffects lost to the settings");
            back.Apply(new[] { "Phazeless.exe", FeedbackSettings.MuteOption });
            Assert.IsTrue(FeedbackSettings.Active.Effects);
            Assert.AreEqual(0f, FeedbackSettings.Active.MasterVolume, "-phazelessMute lost to the settings");

            // The player's own: the network code knows nothing of them.
            var netRefs = typeof(NetSession).Assembly.GetReferencedAssemblies().Select(a => a.Name).ToList();
            CollectionAssert.DoesNotContain(netRefs, typeof(GameSettings).Assembly.GetName().Name, "the network code can see the settings");
            Assert.IsTrue(GameSettings.ScreenIsCommandLines(new string[0]), "the screen is set in the editor or in batch mode");
        }

        [UnityTest]
        public IEnumerator SettingsPage_ChangesApplyAtOnce_AndAreKeptForTheNextStart()
        {
            new GameSettings { Volume = 0.5f, Effects = true, CameraKick = 1f }.Save();
            yield return OpenMenuScene();
            Assert.AreEqual(0.5f, AudioListener.volume, 1e-4f, "the saved volume was not applied at the start");
            Shell.SelectRow("Настройки");
            Shell.ActivateSelected();
            Assert.AreEqual(MenuPage.Settings, Shell.Page);
            Assert.IsNotNull(Shell.SelectRow("Громкость"));
            Shell.ChangeSelected(-1);
            Shell.ChangeSelected(-1);
            Assert.AreEqual(0.3f, AudioListener.volume, 1e-4f, "the volume did not change at once");
            Assert.IsNotNull(Shell.SelectRow("Эффекты"));
            Shell.ActivateSelected();
            Assert.IsFalse(FeedbackSettings.Active.Effects);
            Shell.SelectRow("Тряска камеры");
            Shell.ChangeSelected(1);
            Assert.AreEqual(1.25f, Shell.Settings.CameraKick, 1e-4f);
            for (int i = 0; i < 20; i++) Shell.ChangeSelected(1);
            Assert.AreEqual(GameSettings.MaxKick, Shell.Settings.CameraKick, 1e-4f, "the kick went past its most");
            var saved = GameSettings.Load();
            Assert.AreEqual(0.3f, saved.Volume, 1e-4f, "not saved");
            Assert.IsFalse(saved.Effects, "not saved");
            Assert.IsTrue(Shell.HandleEscape());
            Assert.AreEqual(MenuPage.Main, Shell.Page, "Esc did not go back from the settings");
            Assert.IsFalse(Shell.HandleEscape() && Shell.Page != MenuPage.Main, "Esc left the main menu");

            // The controls page is the code's bindings.
            Shell.SelectRow("Управление");
            Shell.ActivateSelected();
            var rows = Shell.Rows(MenuPage.Controls);
            var lines = GameShell.Controls(CombatSettings.CurrentMode);
            Assert.AreEqual(lines.Count + 1, rows.Count);
            for (int i = 0; i < lines.Count; i++)
            {
                Assert.AreEqual(lines[i].Keys, rows[i].Label);
                Assert.AreEqual(lines[i].Action, rows[i].Value());
            }
            Assert.IsTrue(rows.Any(r => r.Label == "Esc"), "Esc is not on the controls page");
            // What a key does follows the combat mode: in Committed the right button kicks (defence is automatic). No dash, no run (19 December).
            var committed = GameShell.Controls(CombatMode.Committed);
            var free = GameShell.Controls(CombatMode.FreeAim);
            StringAssert.StartsWith("пинок", committed.First(l => l.Keys == "Правая кнопка мыши").Action);
            Assert.IsFalse(committed.Any(l => l.Keys == "Пробел") || free.Any(l => l.Keys == "Пробел"), "a dash is still on the controls page");
            Assert.IsFalse(committed.Any(l => l.Keys == "Shift") || free.Any(l => l.Keys == "Shift"), "a run is still on the controls page");
            Assert.AreEqual("блок", free.First(l => l.Keys == "Правая кнопка мыши").Action);
            // The stances and the path screen (protocol 16): the Committed mode's only.
            Assert.IsTrue(committed.Any(l => l.Keys == "Tab") && !free.Any(l => l.Keys == "Tab"), "Tab (the stance) is not the Committed mode's");
            Assert.IsTrue(committed.Any(l => l.Keys == "P"), "P (the path screen) is not on the controls page");
            Assert.IsTrue(committed.Any(l => l.Keys.StartsWith("Левый Alt")) && !free.Any(l => l.Keys.StartsWith("Левый Alt")), "the thrust is the Committed mode's only");
            foreach (var b in PlayerInputReader.Bindings)
                Assert.IsTrue(committed.Any(l => l.Keys == b.Keys) || free.Any(l => l.Keys == b.Keys), b.Keys + " is on no controls page");
            Shell.Back();
            // Every page builds, and Back leads to the main menu from each.
            foreach (MenuPage page in System.Enum.GetValues(typeof(MenuPage)))
            {
                if (page == MenuPage.Main || page == MenuPage.Pause) continue;
                Shell.Open(page);
                Assert.IsTrue(Shell.Rows(page).All(r => r.Info || r.Label.Length > 0));
                Shell.Back();
                Assert.AreEqual(MenuPage.Main, Shell.Page, page + ": Back");
            }
            AssertNoErrors("settings page");
        }

        // ------------------------------------------------------------------ the rewards' cards and the pause menu

        /// <summary>
        /// With a reward's cards open Esc is theirs (it closes them: the pause menu does not open
        /// over them); the pause menu lists what was taken in the run; leaving with the cards open
        /// leaves nothing stopped.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_EscWithTheCardsOpen_IsNotThePause_ThePauseListsWhatWasTaken()
        {
            yield return OpenMenuScene();
            Shell.SelectRow("Новый забег");
            Shell.ActivateSelected();
            Shell.SelectRow("Спокойно");
            Shell.ActivateSelected();
            yield return InDungeon();
            yield return Frames(10);
            var boot = Object.FindAnyObjectByType<DungeonBootstrap>();
            var rewards = boot.Rewards;
            int room = -1;
            for (int r = 0; r < boot.Run.Layout.Rooms.Count && room < 0; r++) if (rewards.HasReward(r)) room = r;
            Assert.That(room, Is.GreaterThan(0));
            foreach (var s in boot.Run.Skeletons[room])
            {
                var h = s.GetComponent<Health>();
                h.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = boot.Player });
            }
            yield return Frames(3);
            var offer = rewards.Mine.In(room);
            Assert.IsNotNull(offer);
            offer.Cards[0] = RewardCard.Of(UpgradeId.Crit);
            boot.RewardScreen.ReadKeys = false;
            Assert.IsTrue(boot.RewardScreen.Open(room));
            yield return Frames(2);
            Assert.IsFalse(Shell.HandleEscape(), "Esc under the cards went to the pause menu");
            Assert.IsFalse(Shell.PauseOpen);
            Assert.AreEqual(0f, Time.timeScale, "the cards do not stop the game alone");
            boot.RewardScreen.Close();
            Assert.AreEqual(1f, Time.timeScale);
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, room, 0, boot.Player.GetComponent<Health>(), 100f));
            yield return Frames(4);
            var taken = GameShell.TakenThisRun();
            Assert.AreEqual(1, taken.Count, string.Join("|", taken));
            StringAssert.StartsWith("Верный глаз", taken[0]);
            StringAssert.Contains("15\u00A0%", taken[0]);
            Assert.IsTrue(Shell.HandleEscape(), "Esc did not open the pause menu");
            Assert.IsTrue(Shell.PauseOpen);
            yield return Frames(2);
            Shell.Resume();
            yield return Frames(4);

            // Leaving to the menu with the cards open (from the pause there is no way, but the end of a co-op session can):
            // nothing stays stopped.
            int next = room + 1;
            while (next < boot.Run.Layout.Rooms.Count && !rewards.HasReward(next)) next++;
            if (next < boot.Run.Layout.Rooms.Count)
            {
                foreach (var s in boot.Run.Skeletons[next])
                {
                    var h = s.GetComponent<Health>();
                    h.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = boot.Player });
                }
                yield return Frames(3);
                Assert.IsTrue(boot.RewardScreen.Open(next));
            }
            yield return LeaveAndCheck("cards");
            Assert.IsEmpty(GameShell.TakenThisRun(), "a list outside a run");
            AssertNoErrors("cards and pause");
        }

        // ------------------------------------------------------------------ offline: start, pause, leave, start again

        [UnityTest]
        public IEnumerator Offline_StartPauseLeaveAndStartAgain_LeavesNothingOver()
        {
            yield return OpenMenuScene();
            Assert.IsNull(Object.FindAnyObjectByType<DungeonBootstrap>(), "the dungeon started under the menu");
            for (int round = 1; round <= 2; round++)
            {
                string test = "offline round " + round;
                Shell.SelectRow("Новый забег");
                Shell.ActivateSelected();
                // (Then the difficulty: the page opens on the one chosen last; «Спокойно», as these tests were written for.)
                Assert.AreEqual(MenuPage.NewRun, Shell.Page, test + ": «Новый забег» did not ask for the difficulty");
                Shell.SelectRow("Спокойно");
                Shell.ActivateSelected();
                Assert.IsTrue(PlayerInputReader.PointerClaimed, test + ": the click that started the run is not the menu's");
                yield return InDungeon();
                // The mouse button of that click, still down in the new scene's first frames, is no sword blow.
                Assert.IsFalse(PlayerInputReader.ApplyClaims(new PlayerInputFrame { AttackHeld = true }).AttackHeld, test + ": the menu's click became a blow");
                var boot = Object.FindAnyObjectByType<DungeonBootstrap>();
                Assert.IsNotNull(boot.Player, test + ": no player");
                Assert.AreEqual(Loadout.Sword, boot.Held, test + ": the run did not begin with the sword");
                yield return Frames(20);

                Assert.IsTrue(Shell.HandleEscape(), test + ": Esc did nothing");
                Assert.IsTrue(Shell.PauseOpen && Shell.StoppedTheWorld, test + ": the pause did not stop the game offline");
                Assert.AreEqual(0f, Time.timeScale);
                Assert.IsTrue(AudioListener.pause);
                float fixedTime = Time.fixedTime;
                var pelvis = boot.Player.GetComponent<ActiveRagdoll>().Pelvis;
                var at = pelvis.position;
                yield return Frames(20);
                Assert.AreEqual(fixedTime, Time.fixedTime, test + ": physics went on under the pause");
                Assert.AreEqual(at, pelvis.position, test + ": the player moved under the pause");
                Assert.IsTrue(PlayerInputReader.EverythingClaimed, test + ": the pause did not take the input");

                // Settings from the pause menu, and back into it.
                Shell.SelectRow("Настройки");
                Shell.ActivateSelected();
                Assert.AreEqual(MenuPage.Settings, Shell.Page);
                Assert.IsTrue(Shell.HandleEscape());
                Assert.AreEqual(MenuPage.Pause, Shell.Page, test + ": Esc in the settings left the pause menu");
                Assert.AreEqual(0f, Time.timeScale, test + ": the game ran in the pause's settings");

                Assert.IsTrue(Shell.HandleEscape(), test + ": Esc did not resume");
                Assert.IsFalse(Shell.PauseOpen);
                yield return null;
                Assert.IsFalse(PlayerInputReader.ApplyClaims(new PlayerInputFrame { AttackHeld = true }).AttackHeld, test + ": a press that came with the resume became a blow");
                Assert.AreEqual(1f, Time.timeScale);
                Assert.IsFalse(AudioListener.pause);
                yield return Frames(10);
                Assert.Greater(Time.fixedTime, fixedTime, test + ": physics did not go on after the pause");

                Shell.OpenPause();
                Shell.SelectRow("Выйти в главное меню");
                Shell.ActivateSelected();
                yield return Until(() => InMainMenu, 15f, test + ": back in the main menu");
                yield return Frames(8);
                AssertNothingLeftOver(test);
            }
            AssertNoErrors("offline");
        }

        /// <summary>Esc while a text field has the keyboard (the co-op panel's address) is the field's, not the pause menu's.</summary>
        [UnityTest]
        public IEnumerator Escape_WhileATextFieldHasTheKeyboard_DoesNotPause()
        {
            yield return OpenMenuScene();
            Shell.StartNewRun();
            yield return InDungeon();
            PlayerInputReader.ClaimKeyboard(); // what CoopPanel does while its field has the focus
            Assert.IsFalse(Shell.HandleEscape(), "Esc paused while a text field had the keyboard");
            Assert.IsFalse(Shell.PauseOpen);
            yield return Frames(3); // the claim runs out
            Assert.IsTrue(Shell.HandleEscape());
            Assert.IsTrue(Shell.PauseOpen);
            yield return LeaveAndCheck("text field");
            AssertNoErrors("text field");
        }

        // ------------------------------------------------------------------ co-op

        [UnityTest]
        public IEnumerator CoopHost_PauseKeepsTheWorldGoing_LeaveEndsTheSession_AndHostsAgain()
        {
            yield return OpenMenuScene();
            for (int round = 1; round <= 2; round++)
            {
                string test = "host round " + round;
                Shell.SelectRow("Совместная игра");
                Shell.ActivateSelected();
                Assert.AreEqual(MenuPage.Coop, Shell.Page);
                Shell.Port = HostPort.ToString();
                Shell.SelectRow("Создать игру (хост)");
                Shell.ActivateSelected();
                yield return InDungeon();
                var net = Object.FindAnyObjectByType<DungeonNetwork>();
                yield return Until(() => net.State == NetSessionState.Hosting, 10f, test + ": hosting (is the port free?)");
                Assert.AreEqual(HostPort, net.Session.Port);
                Assert.IsNotNull(net.LocalPlayerBody, test + ": no player in the session");
                yield return Frames(10);

                Assert.IsTrue(Shell.HandleEscape());
                Assert.IsTrue(Shell.PauseOpen, test + ": no pause menu");
                Assert.IsFalse(Shell.StoppedTheWorld, test + ": the pause stopped a co-op session");
                Assert.AreEqual(1f, Time.timeScale, test + ": time stopped in co-op");
                Assert.IsFalse(AudioListener.pause);
                float fixedTime = Time.fixedTime;
                yield return Frames(15);
                Assert.Greater(Time.fixedTime, fixedTime, test + ": the world stopped under the co-op pause");
                Assert.AreEqual(NetSessionState.Hosting, net.State, test + ": the session ended under the pause");
                Assert.IsTrue(PlayerInputReader.EverythingClaimed, test + ": the pause did not take the player's input");
                var claimed = PlayerInputReader.ApplyClaims(new PlayerInputFrame
                {
                    Move = Vector2.right, AttackHeld = true, BlockHeld = true, MouseScreen = new Vector2(400f, 300f), MouseDelta = new Vector2(5f, 5f), TakePressed = true, LoadoutPressed = 3,
                });
                Assert.AreEqual(Vector2.zero, claimed.Move, test + ": movement reached the game");
                Assert.IsFalse(claimed.AttackHeld || claimed.BlockHeld || claimed.TakePressed, test + ": a key or button reached the game");
                Assert.AreEqual(0, claimed.LoadoutPressed);
                Assert.AreEqual(Vector2.zero, claimed.MouseDelta, test + ": the mouse moved the aim");

                yield return LeaveAndCheck(test);
            }
            AssertNoErrors("co-op host");
        }

        [UnityTest]
        public IEnumerator CoopJoin_ThatFails_ComesBackToTheCoopPageWithTheReason()
        {
            yield return OpenMenuScene();
            Shell.Open(MenuPage.Coop);
            Shell.Port = "0";
            Shell.SelectRow("Подключиться");
            Shell.ActivateSelected();
            Assert.IsTrue(MenuStart.InMenuScene, "a bad port started a game");
            Assert.IsNotEmpty(Shell.Error, "a bad port gave no error");

            Shell.Address = "127.0.0.1";
            Shell.Port = NobodyPort.ToString();
            _joinMayFail = true;
            LogAssert.ignoreFailingMessages = true; // checked by OnLog instead: only Netcode's "Failed to connect" is let through
            Shell.ActivateSelected();
            yield return InDungeon();
            yield return Until(() => MenuStart.InMenuScene && Shell.Page == MenuPage.Coop && !Shell.Busy, 30f, "back on the co-op page after a join nobody answered");
            Debug.Log("[TEST] menu join failed with: " + Shell.Error);
            Assert.IsNotEmpty(Shell.Error, "no reason was shown");
            yield return Frames(8);
            Shell.Back();
            AssertNothingLeftOver("failed join");
            AssertNoErrors("failed join");
        }

        // ------------------------------------------------------------------ the arena and the duel

        [UnityTest]
        public IEnumerator Arena_StartsWithWhatWasChosen_AndLeavesNothingOver()
        {
            yield return OpenMenuScene();
            Shell.ArenaPlayerHolds = Loadout.Spear;
            Shell.ArenaPlayerWears = Outfit.Of(ItemKind.Mail);
            Shell.ArenaSkeletonHolds = Loadout.MaceShield;
            Shell.ArenaSkeletonWears = Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet);
            Shell.Open(MenuPage.Arena);
            Shell.SelectRow("Начать");
            Shell.ActivateSelected();
            yield return Until(() => !Shell.Busy && Object.FindAnyObjectByType<SandboxBootstrap>() is SandboxBootstrap b && b.Player != null && b.Skeletons.Count > 0, 15f, "the arena");
            yield return Frames(5);
            var boot = Object.FindAnyObjectByType<SandboxBootstrap>();
            var skeleton = boot.Skeletons[0];
            Assert.AreEqual(Loadout.Spear, boot.Player.GetComponent<SwordArmController>().Wanted, "what the player holds");
            Assert.AreEqual(Loadout.MaceShield, skeleton.GetComponent<SwordArmController>().Wanted, "what the skeleton holds");
            if (ArmourSettings.InUse)
            {
                Assert.AreEqual(Outfit.Of(ItemKind.Mail), Armour.WornBy(boot.Player.transform), "what the player wears");
                Assert.AreEqual(Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet), Armour.WornBy(skeleton.transform), "what the skeleton wears");
            }
            Assert.IsTrue(Shell.HandleEscape());
            Assert.IsTrue(Shell.StoppedTheWorld, "the pause did not stop the arena");
            yield return LeaveAndCheck("arena");
            AssertNoErrors("arena");
        }

        [UnityTest]
        public IEnumerator Duel_StartsFromTheMenu_PausesAndLeaves()
        {
            yield return OpenMenuScene();
            Shell.DuelLeft = DuelFighter.Ghoul;
            Shell.DuelRight = DuelFighter.Skeleton;
            Shell.DuelLeftHolds = Loadout.Dagger;
            Shell.Open(MenuPage.Duel);
            Shell.SelectRow("Начать");
            Shell.ActivateSelected();
            yield return Until(() => Object.FindAnyObjectByType<AiDuelShow>() is AiDuelShow s && s.Duel != null, 15f, "the duel");
            Assert.IsNull(Shell.Page);
            yield return Frames(10);
            Assert.IsTrue(Shell.HandleEscape());
            Assert.IsTrue(Shell.StoppedTheWorld, "the pause did not stop the duel");
            yield return LeaveAndCheck("duel");
            AssertNoErrors("duel");
        }
    }
}
