using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Teaches the kick: in the first two rooms of a run, at the bottom of the screen, «ПКМ — пинок»,
    /// gone for good once it was pressed (the Committed combat mode only; this machine's player's
    /// presses, so a co-op client learns as well). (The dash's line went with the dash, 19 December.)
    /// </summary>
    public sealed class MoveHints : MonoBehaviour
    {
        public DungeonRun Run;
        /// <summary>Pressed once in this game: the hint is not shown again.</summary>
        public static bool KickLearned;
        GUIStyle _style, _shadow;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => KickLearned = false;

        void OnEnable()
        {
            PlayerController.KickPressedHere += OnKick;
        }

        void OnDisable()
        {
            PlayerController.KickPressedHere -= OnKick;
        }

        void OnKick(PlayerController _) => KickLearned = true;

        /// <summary>The lines shown now (empty: none).</summary>
        public string Text
        {
            get
            {
                if (Run == null || Run.Layout == null || CombatSettings.CurrentMode != CombatMode.Committed) return "";
                if (Run.Floor != 0 || Run.FurthestRoom > 1) return "";
                return KickLearned ? "" : "ПКМ — пинок: отталкивает на шаг и сбивает замах (урона не наносит)";
            }
        }

        void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            string text = Text;
            if (text.Length == 0) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = 20, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
                _style.normal.textColor = new Color(1f, 0.85f, 0.45f);
                _shadow = new GUIStyle(_style);
                _shadow.normal.textColor = Color.black;
            }
            var r = new Rect(0f, Screen.height - 110f, Screen.width, 32f);
            GUI.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), text, _shadow);
            GUI.Label(r, text, _style);
        }
    }
}
