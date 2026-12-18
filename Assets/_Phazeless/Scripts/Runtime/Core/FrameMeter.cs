using UnityEngine;
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Phazeless.Core
{
    /// <summary>
    /// Times every rendered frame (real time, so a hit-stop or a pause does not hide anything) and
    /// counts the physics steps each frame ran, for the run log's "sample" lines and summary
    /// (<see cref="Phazeless.Dungeon.RunLog"/>), and shows a small counter in the corner when F3 is
    /// pressed (or from the start with <c>-phazelessFrameMeter</c>): frames per second over the last
    /// second and the longest frame of it, in milliseconds. One per game, made on the first scene load.
    /// </summary>
    [DefaultExecutionOrder(-30000)] // its Update before anyone else's: the frame it reports is the one just shown
    public sealed class FrameMeter : MonoBehaviour
    {
        public const string ShowOption = "-phazelessFrameMeter";

        static FrameMeter s_meter;

        /// <summary>Real seconds of the last frame (Time.unscaledDeltaTime as this frame began).</summary>
        public static float LastSeconds { get; private set; }
        /// <summary>Physics steps run in this frame, before its Update.</summary>
        public static int LastSteps { get; private set; }
        /// <summary>Time.frameCount of the frame <see cref="LastSeconds"/> was read in.</summary>
        public static int LastFrame { get; private set; } = -1;
        /// <summary>Whether the counter in the corner shows.</summary>
        public static bool Shown;

        int _steps;
        // The counter: frames and the longest of the second now being counted, and the last whole second's.
        float _secondBegan, _secondWorst;
        int _secondFrames;
        float _shownFps, _shownWorstMs;
        GUIStyle _style;
        readonly GUIContent _text = new GUIContent();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_meter = null;
            LastSeconds = 0f;
            LastSteps = 0;
            LastFrame = -1;
            Shown = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void MakeOnLoad()
        {
            var args = System.Environment.GetCommandLineArgs();
            if (System.Array.IndexOf(args, ShowOption) >= 0) Shown = true;
            Ensure();
        }

        /// <summary>The meter (made if there is none yet).</summary>
        public static FrameMeter Ensure()
        {
            if (s_meter != null) return s_meter;
            var go = new GameObject("Phazeless Frame Meter") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
            DontDestroyOnLoad(go);
            s_meter = go.AddComponent<FrameMeter>();
            return s_meter;
        }

        void Awake() => useGUILayout = false;

        void FixedUpdate() => _steps++;

        void Update()
        {
            LastSeconds = Time.unscaledDeltaTime;
            LastSteps = _steps;
            LastFrame = Time.frameCount;
            _steps = 0;

            if (TogglePressed()) Shown = !Shown;
            float now = Time.unscaledTime;
            _secondFrames++;
            _secondWorst = Mathf.Max(_secondWorst, LastSeconds);
            if (now - _secondBegan >= 1f)
            {
                _shownFps = _secondFrames / Mathf.Max(1e-4f, now - _secondBegan);
                _shownWorstMs = _secondWorst * 1000f;
                _secondFrames = 0;
                _secondWorst = 0f;
                _secondBegan = now;
                if (Shown) _text.text = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:0} fps   worst {1:0.0} ms", _shownFps, _shownWorstMs);
            }
        }

        static bool TogglePressed()
        {
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            return kb != null && kb.f3Key.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.F3);
#endif
        }

        void OnGUI()
        {
            if (!Shown || Event.current.type != EventType.Repaint) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Screen.height / 60), alignment = TextAnchor.UpperRight };
                _style.normal.textColor = new Color(0.85f, 0.95f, 0.7f);
            }
            if (string.IsNullOrEmpty(_text.text)) _text.text = "…";
            float w = _style.fontSize * 16f, h = _style.fontSize * 1.6f;
            var r = new Rect(Screen.width - w - 12f, 8f, w, h);
            var shadow = new Rect(r.x + 1f, r.y + 1f, r.width, r.height);
            var c = _style.normal.textColor;
            _style.normal.textColor = Color.black;
            _style.Draw(shadow, _text, false, false, false, false);
            _style.normal.textColor = c;
            _style.Draw(r, _text, false, false, false, false);
        }
    }
}
