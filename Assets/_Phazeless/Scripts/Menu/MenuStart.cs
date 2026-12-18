using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Menu
{
    /// <summary>
    /// When the game shows its main menu: on a plain start. Any -phazeless... option on the
    /// command line skips it and the game starts in the Dungeon scene exactly as before the menu
    /// existed (that scene then reads the options as it always has: the sandbox, co-op, the duel,
    /// screenshots, the autopilot, ...), except the few that only set how the game sounds and
    /// looks (<see cref="PreferenceOnlyOptions"/>) and the menu's own <see cref="TourOption"/>.
    /// Batch mode skips it too (a batch run is a test or a smoke test, and nobody could choose).
    /// </summary>
    public static class MenuStart
    {
        public const string MenuScenePath = "Assets/_Phazeless/Scenes/Menu.unity";
        public const string DungeonScenePath = "Assets/_Phazeless/Scenes/Dungeon.unity";
        public const string SandboxScenePath = "Assets/_Phazeless/Scenes/Sandbox.unity";

        /// <summary>
        /// -phazelessMenuTour dir: the main menu, then a walk through every screen of the menu and
        /// the pause menu with a screenshot of each written to dir (a co-op host on
        /// <see cref="TourPort"/> among them), then quit. For looking at the menus in a built game.
        /// </summary>
        public const string TourOption = "-phazelessMenuTour";
        public const ushort TourPort = 48991;
        /// <summary>
        /// -phazelessRewardTour dir: in the dungeon (with -phazelessAutopilot), screenshots of the
        /// rewards: the prompt at an altar, the cards, the pause menu's list, the end screen (see
        /// GameShell.RewardTour); then quit. A co-op host ends the run for everybody at the end.
        /// </summary>
        public const string RewardTourOption = "-phazelessRewardTour";

        /// <summary>These start nothing: with only these the menu is shown (and they still win over the settings).</summary>
        public static readonly string[] PreferenceOnlyOptions =
        {
            Phazeless.Feedback.FeedbackSettings.MuteOption,
            Phazeless.Feedback.FeedbackSettings.NoEffectsOption,
            Phazeless.Looks.Look.PrimitiveOption,
            Phazeless.Looks.Look.KayKitOption,
            Phazeless.Looks.Look.BrightOption,
        };

        /// <summary>For tests: the command line the Menu scene reads instead of the process's, as if not in batch mode. Null in the game.</summary>
        public static string[] ArgsOverrideForTests;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => ArgsOverrideForTests = null;

        public static bool IsGameOption(string arg) =>
            arg != null && arg.StartsWith("-phazeless", System.StringComparison.Ordinal) &&
            System.Array.IndexOf(PreferenceOnlyOptions, arg) < 0 && arg != TourOption;

        /// <summary>True if this start goes straight into the game; <paramref name="why"/> says why, for the log.</summary>
        public static bool SkipsMenu(string[] args, bool batchMode, out string why)
        {
            if (System.Array.IndexOf(args, TourOption) >= 0)
            {
                why = TourOption + " was given";
                return false;
            }
            foreach (var a in args)
                if (IsGameOption(a))
                {
                    why = a + " was given";
                    return true;
                }
            if (batchMode)
            {
                why = "batch mode";
                return true;
            }
            why = "no -phazeless... option that starts something was given";
            return false;
        }

        public static string[] Args => ArgsOverrideForTests ?? System.Environment.GetCommandLineArgs();
        public static bool BatchMode => ArgsOverrideForTests == null && Application.isBatchMode;

        public static bool InMenuScene => SceneManager.GetActiveScene().path == MenuScenePath;

        /// <summary>The value after <paramref name="option"/>, or null.</summary>
        public static string ValueOf(string[] args, string option)
        {
            int i = System.Array.IndexOf(args, option);
            return i >= 0 && i + 1 < args.Length && !args[i + 1].StartsWith("-") ? args[i + 1] : null;
        }
    }
}
