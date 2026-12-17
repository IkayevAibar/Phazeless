using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Menu
{
    /// <summary>
    /// The Menu scene's one component (the scene is first in the build, so the built game starts
    /// here). Makes the <see cref="GameShell"/> if there is none yet and either goes on into the
    /// Dungeon scene at once (see <see cref="MenuStart"/>) or shows the main menu.
    /// </summary>
    public sealed class MenuBootstrap : MonoBehaviour
    {
        /// <summary>The first start of this process has been decided (leaving to the menu later shows it, whatever the command line).</summary>
        static bool s_startDecided;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_startDecided = false;

        /// <summary>For tests: as if the process had just started.</summary>
        public static void ForgetStartForTests() => s_startDecided = false;

        void Awake()
        {
            var shell = GameShell.Ensure();
            if (!s_startDecided)
            {
                s_startDecided = true;
                var args = MenuStart.Args;
                shell.ApplySettingsAtStart(args);
                bool skip = MenuStart.SkipsMenu(args, MenuStart.BatchMode, out string why);
                GameShell.Log((skip ? "menu skipped: " : "menu shown: ") + why);
                if (skip)
                {
                    string rewardTour = MenuStart.ValueOf(args, MenuStart.RewardTourOption);
                    if (rewardTour != null) shell.StartRewardTour(rewardTour);
                    SceneManager.LoadScene(MenuStart.DungeonScenePath, LoadSceneMode.Single);
                    return;
                }
                string tour = MenuStart.ValueOf(args, MenuStart.TourOption);
                if (tour != null) shell.StartTour(tour);
            }
            MakeCamera();
            shell.ShowMainMenu();
        }

        void MakeCamera()
        {
            if (Camera.main != null) return;
            var go = new GameObject("Menu Camera") { tag = "MainCamera" };
            var cam = go.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.035f, 0.033f, 0.04f);
            cam.cullingMask = 0;
            go.AddComponent<AudioListener>();
        }
    }
}
