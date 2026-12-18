using System.Globalization;
using Phazeless.Feedback;
using UnityEngine;

namespace Phazeless.Menu
{
    /// <summary>
    /// The player's own settings, kept between starts in a small text file
    /// (Application.persistentDataPath/settings.txt; not PlayerPrefs, which the editor, the tests
    /// and every built copy of the game would share). They are this machine's alone: nothing here
    /// is sent over the network, and nothing here changes a fight.
    ///
    /// How they act: the volume is <see cref="AudioListener.volume"/> (on top of
    /// FeedbackSettings.MasterVolume, so FeedbackHub and the sounds are not touched); effects and
    /// the camera's kick are written into <see cref="FeedbackSettings.Active"/>, and then the
    /// command line is applied on top of them again (-phazelessMute, -phazelessNoEffects win).
    /// Full screen or a window is set only on a plain start or when changed in the menu, never in
    /// batch mode and never when Unity's own -screen-... / -window-mode / -popupwindow options are given.
    /// </summary>
    public sealed class GameSettings
    {
        public const string FileName = "settings.txt";
        public const float MaxKick = 2f;

        /// <summary>0 to 1: how loud everything is.</summary>
        public float Volume = 1f;
        /// <summary>Sparks, chips, drops, dust and the camera's kick.</summary>
        public bool Effects = true;
        /// <summary>0 to <see cref="MaxKick"/>: times the camera kick of Resources/Combat/FeedbackSettings.</summary>
        public float CameraKick = 1f;
        public bool Fullscreen = true;
        /// <summary>The difficulty a new run (and a hosted game) is begun at: what was chosen last (AI.DifficultyTable).</summary>
        public Phazeless.AI.Difficulty Difficulty = Phazeless.AI.Difficulty.Normal;

        /// <summary>For tests: the file read and written instead of the real one. Null in the game.</summary>
        public static string PathOverride;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            PathOverride = null;
            s_assetKick = null;
        }

        public static string FilePath => PathOverride ?? System.IO.Path.Combine(Application.persistentDataPath, FileName);

        static string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        public GameSettings Clone() => (GameSettings)MemberwiseClone();

        public void Clamp()
        {
            Volume = Mathf.Clamp01(float.IsNaN(Volume) ? 1f : Volume);
            CameraKick = Mathf.Clamp(float.IsNaN(CameraKick) ? 1f : CameraKick, 0f, MaxKick);
        }

        public string Write() =>
            $"volume={F(Volume)}\neffects={(Effects ? 1 : 0)}\nkick={F(CameraKick)}\nfullscreen={(Fullscreen ? 1 : 0)}\ndifficulty={(int)Difficulty}\n";

        /// <summary>Lines "name=value"; what is missing or unreadable keeps its default.</summary>
        public static GameSettings Read(string text)
        {
            var s = new GameSettings();
            foreach (var raw in (text ?? "").Split('\n'))
            {
                var line = raw.Trim();
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                bool isNumber = float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v);
                if (!isNumber) continue;
                switch (key)
                {
                    case "volume": s.Volume = v; break;
                    case "effects": s.Effects = v != 0f; break;
                    case "kick": s.CameraKick = v; break;
                    case "fullscreen": s.Fullscreen = v != 0f; break;
                    case "difficulty": if (v >= 0f && v <= 2f) s.Difficulty = (Phazeless.AI.Difficulty)Mathf.RoundToInt(v); break;
                }
            }
            s.Clamp();
            return s;
        }

        /// <summary>The saved settings, or the defaults if there are none (or the file cannot be read).</summary>
        public static GameSettings Load()
        {
            try
            {
                string path = FilePath;
                if (System.IO.File.Exists(path)) return Read(System.IO.File.ReadAllText(path));
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[PhazelessMenu] settings not read: " + e.Message);
            }
            // Nothing saved yet: the screen stays as Unity starts it.
            return new GameSettings { Fullscreen = Screen.fullScreenMode != FullScreenMode.Windowed };
        }

        public void Save()
        {
            try
            {
                string path = FilePath;
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) System.IO.Directory.CreateDirectory(dir);
                // Written next to it and moved over it: a crash halfway leaves the old file whole.
                string temp = path + ".new";
                System.IO.File.WriteAllText(temp, Write());
                if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                System.IO.File.Move(temp, path);
            }
            catch (System.Exception e)
            {
                Debug.LogWarning("[PhazelessMenu] settings not saved: " + e.Message);
            }
        }

        static float? s_assetKick;

        /// <summary>The camera kick of the asset (Resources/Combat/FeedbackSettings): what 100% means.</summary>
        static float AssetKick
        {
            get
            {
                if (!s_assetKick.HasValue)
                {
                    var asset = Resources.Load<FeedbackSettings>(FeedbackSettings.ResourcePath);
                    s_assetKick = asset != null ? asset.KickStrength : 1f;
                }
                return s_assetKick.Value;
            }
        }

        /// <summary>
        /// Into the game: the volume, effects and kick, then the command line on top
        /// (<paramref name="args"/>; the process's own if null). Not the screen: see <see cref="ApplyScreen"/>.
        /// </summary>
        public void Apply(string[] args = null)
        {
            Clamp();
            args = args ?? System.Environment.GetCommandLineArgs();
            AudioListener.volume = Volume;
            var feedback = FeedbackSettings.Active;
            feedback.Effects = Effects;
            feedback.KickStrength = AssetKick * CameraKick;
            feedback.Apply(args); // -phazelessMute and -phazelessNoEffects win
        }

        /// <summary>True if the screen is the command line's or nobody's to set (batch mode, the editor).</summary>
        public static bool ScreenIsCommandLines(string[] args)
        {
            if (Application.isBatchMode || Application.isEditor) return true;
            foreach (var a in args)
                if (a.StartsWith("-screen-", System.StringComparison.OrdinalIgnoreCase) || a == "-window-mode" || a == "-popupwindow") return true;
            return false;
        }

        /// <summary>Full screen or a window, unless the command line has a say (<see cref="ScreenIsCommandLines"/>).</summary>
        public void ApplyScreen(string[] args = null)
        {
            if (ScreenIsCommandLines(args ?? System.Environment.GetCommandLineArgs())) return;
            bool full = Screen.fullScreenMode != FullScreenMode.Windowed;
            if (full == Fullscreen) return;
            if (Fullscreen)
            {
                var r = Screen.currentResolution;
                Screen.SetResolution(r.width, r.height, FullScreenMode.FullScreenWindow);
            }
            else Screen.SetResolution(1280, 720, FullScreenMode.Windowed);
        }
    }
}
