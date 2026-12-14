using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// The Host / Join / Disconnect debug panel (IMGUI), shared by the sandbox's
    /// <see cref="SandboxNetwork"/> and the dungeon's <see cref="DungeonNetwork"/>. Draws itself
    /// in <see cref="Rect"/> and keeps the address and port typed into it; what the buttons do
    /// is the owner's.
    /// </summary>
    public sealed class CoopPanel
    {
        const string AddressControl = "Phazeless.Net.Address";
        const string PortControl = "Phazeless.Net.Port";
        /// <summary>Where the panel is on screen (IMGUI coordinates: pixels from the top left).</summary>
        public static readonly Rect Rect = new Rect(10f, 10f, 250f, 170f);

        public string Address = "127.0.0.1";
        public string Port = NetProtocol.DefaultPort.ToString();
        GUIStyle _statusStyle;

        /// <summary>
        /// What the panel takes from the game (see <see cref="PlayerInputReader"/>): the keyboard
        /// while one of its text fields has the focus, or typing an address would walk the
        /// character, and the mouse buttons while the cursor is over it, or a click on Host
        /// would be a sword blow. Called on every OnGUI event; the claims run out by themselves
        /// a frame after the last call.
        /// </summary>
        public static void ClaimInput(bool textFieldHasFocus, bool cursorOverPanel)
        {
            if (textFieldHasFocus) PlayerInputReader.ClaimKeyboard();
            if (cursorOverPanel) PlayerInputReader.ClaimPointer();
        }

        static bool TextFieldHasFocus()
        {
            string focused = GUI.GetNameOfFocusedControl();
            return focused == AddressControl || focused == PortControl;
        }

        /// <summary>
        /// Draw it, from OnGUI. <paramref name="offline"/>: the address, port, Host and Join are
        /// shown, else Disconnect. Returns what was asked for; a bad port is reported through
        /// <paramref name="error"/> and asks for nothing.
        /// </summary>
        public CoopPanelAction Draw(bool offline, string title, string status, ref string error, out ushort port)
        {
            port = 0;
            if (_statusStyle == null) _statusStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
            var action = CoopPanelAction.None;

            var e = Event.current;
            bool cursorOverPanel = Rect.Contains(e.mousePosition);
            // Read before the controls below can use the event up.
            bool leaveKey = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape);
            bool leaveClick = e.type == EventType.MouseDown && !cursorOverPanel;

            GUILayout.BeginArea(Rect, GUI.skin.box);
            GUILayout.Label(title);
            if (offline)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Address", GUILayout.Width(55f));
                GUI.SetNextControlName(AddressControl);
                Address = GUILayout.TextField(Address, 64);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Port", GUILayout.Width(55f));
                GUI.SetNextControlName(PortControl);
                Port = GUILayout.TextField(Port, 5);
                GUILayout.EndHorizontal();
                // The keyboard goes back to the game with a click anywhere else, Enter or Escape.
                // Asked here, after the fields were named in this pass of OnGUI: the name of the
                // focused control is only sure to be known once its control has been drawn.
                if ((leaveKey || leaveClick) && TextFieldHasFocus())
                {
                    GUI.FocusControl(null);
                    if (leaveKey && e.type == EventType.KeyDown) e.Use();
                }
                GUILayout.BeginHorizontal();
                bool host = GUILayout.Button("Host");
                bool join = GUILayout.Button("Join");
                GUILayout.EndHorizontal();
                if (host || join)
                {
                    GUI.FocusControl(null); // or WASD keeps typing into the address field
                    if (!ushort.TryParse(Port, out port) || port == 0) error = "The port must be a number from 1 to 65535.";
                    else action = host ? CoopPanelAction.Host : CoopPanelAction.Join;
                }
            }
            else if (GUILayout.Button("Disconnect"))
            {
                action = CoopPanelAction.Disconnect;
            }
            GUILayout.Label(status, _statusStyle);
            GUILayout.EndArea();

            ClaimInput(TextFieldHasFocus(), cursorOverPanel);
            return action;
        }

        /// <summary>One line for the panel and the logs.</summary>
        public static string StatusText(NetSession session, string lastError)
        {
            switch (session != null ? session.State : NetSessionState.Offline)
            {
                case NetSessionState.Hosting:
                    int players = session.PlayerCount;
                    return $"Hosting on port {session.Port}, {players} player{(players == 1 ? "" : "s")}";
                case NetSessionState.Connecting:
                    return $"Connecting to {session.Address}:{session.Port}...";
                case NetSessionState.Connected:
                    return $"Connected to {session.Address}:{session.Port}, {session.PlayerCount} players";
                case NetSessionState.Stopping:
                    return "Disconnecting...";
                default:
                    return string.IsNullOrEmpty(lastError) ? "Offline" : "Offline. " + lastError;
            }
        }
    }

    public enum CoopPanelAction { None, Host, Join, Disconnect }
}
