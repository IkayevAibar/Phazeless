using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// A small line at the bottom left (IMGUI, like the health overlay): floor, room, seed, and
    /// what to do next when it is not obvious (the exit is open).
    /// </summary>
    public sealed class DungeonHud : MonoBehaviour
    {
        public DungeonRun Run;
        /// <summary>The arm of the character this screen follows.</summary>
        public System.Func<SwordArmController> Holder;
        GUIStyle _style, _shadow;

        /// <summary>
        /// The mode the characters in a scene fight by. On a co-op client they are copies of the
        /// host's, and the host's mode is the session's, whatever this game was started with:
        /// two pools of health tell it.
        /// </summary>
        public static CombatMode ModeShownIn(UnityEngine.SceneManagement.Scene scene)
        {
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].IsReplica && all[i].gameObject.scene == scene)
                    return all[i].HasTwoPools ? CombatMode.Committed : CombatMode.FreeAim;
            return CombatSettings.CurrentMode;
        }

        /// <summary>What the player holds, and the keys that change it.</summary>
        public string HoldsText()
        {
            var arm = Holder?.Invoke();
            if (arm == null) return "";
            return (CombatSettings.DungeonWeaponKeys ? $"[1-{Loadouts.Keys.Length}] " : "") + arm.Loadout.Name() + (arm.Loadout.HasShield() ? $"   [{ItemHands.PutDownKey}] put the shield down" : "") + (Armour.WornBy(arm).Nothing ? "" : $"   wearing {Armour.WornBy(arm)}");
        }

        void OnGUI()
        {
            if (Run == null || Run.Layout == null) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(12, Screen.height / 50) };
                _style.normal.textColor = new Color(0.85f, 0.82f, 0.75f, 0.9f);
                _shadow = new GUIStyle(_style);
                _shadow.normal.textColor = new Color(0f, 0f, 0f, 0.8f);
            }
            int room = Run.FurthestRoom + 1, rooms = Run.Layout.Rooms.Count;
            int floors = Run.Parameters.Floors;
            string floor = floors > 0 ? $"Floor {Run.Floor + 1}/{floors}{(Run.IsBossFloor ? " (the boss)" : "")}" : $"Floor {Run.Floor + 1}";
            string text = $"{floor}   Room {room}/{rooms}   seed {Run.Layout.Seed}   combat: {(ModeShownIn(gameObject.scene) == CombatMode.Committed ? $"committed   {HoldsText()}" : "free aim")}";
            if (Run.ExitOpen) text += "   —   the way down is open";
            float h = _style.fontSize * 1.8f;
            var rect = new Rect(12f, Screen.height - h - 8f, Screen.width - 24f, h);
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text, _shadow);
            GUI.Label(rect, text, _style);
        }
    }
}
