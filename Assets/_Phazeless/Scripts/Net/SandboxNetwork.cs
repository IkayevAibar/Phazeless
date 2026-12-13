using System.Collections.Generic;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Core;
using Phazeless.Sandbox;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// Co-op for the sandbox arena: sits next to <see cref="SandboxBootstrap"/> and offers Host,
    /// Join and Disconnect (a small debug panel, the methods below, or the command line, see
    /// <see cref="SandboxNetworkCli"/>). Until one of them is used it does nothing and the
    /// sandbox is the offline one.
    ///
    /// Going online, the offline player, dummy and skeletons are replaced by networked ones; on
    /// the host the crates stay the simulated bodies they are, on a client they become puppets
    /// of the host's. Both sides build the arena from the same seed, which the host checks when
    /// a client connects. When the session ends (Disconnect, the host leaving, a failed Join)
    /// the offline player, dummy and skeletons come back and the arena is a local simulation
    /// again, with the crates where they were last seen.
    ///
    /// How many skeletons a session has is the host's business alone (its arena's
    /// SandboxBootstrap.SkeletonCount): the host spawns them, simulates them and thinks for
    /// them, and a client is told about each like about any other character. So the number is
    /// not part of the arena signature, and a client whose own arena has a different number
    /// (or none) joins all the same.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SandboxNetwork : MonoBehaviour
    {
        /// <summary>Seconds after which the networked training dummy gets up again (as the offline one).</summary>
        public const float DummyRespawnDelay = 3f;
        /// <summary>
        /// Seconds after which a player killed in a session gets up again, where it fell.
        /// Swords hurt other players, and without this a player killed by a friend would lie
        /// there until the session ends. The same as offline, where a skeleton does the killing.
        /// </summary>
        public const float PlayerRespawnDelay = SandboxBootstrap.PlayerRespawnDelay;

        [Tooltip("The arena. Empty: the SandboxBootstrap on this object, else any in the scene.")]
        public SandboxBootstrap Bootstrap;
        [Tooltip("Draw the Host / Join panel (IMGUI, debug).")]
        public bool ShowPanel = true;
        [Tooltip("Read -phazelessHost / -phazelessJoin and friends from the command line at start.")]
        public bool ReadCommandLine = true;
        [Tooltip("Camera that follows the local player. Empty: the arena's.")]
        public FollowCamera CameraOverride;
        [Tooltip("Prefix for this peer's log lines (to tell several in one process apart).")]
        public string Label = "";

        /// <summary>Set before Host / Join: drive this peer's own player with a script instead of the devices.</summary>
        public BotScript? Bot { get; set; }

        /// <summary>The running session; null while offline.</summary>
        public NetSession Session { get; private set; }
        public NetSessionState State => Session != null ? Session.State : NetSessionState.Offline;
        /// <summary>Why the last session ended or failed to start; empty if it was asked to.</summary>
        public string LastError { get; private set; } = "";
        /// <summary>Host: the networked training dummy.</summary>
        public NetCharacter Dummy { get; private set; }
        /// <summary>Host: the networked skeletons, in spawn order.</summary>
        public IReadOnlyList<NetCharacter> Skeletons => _skeletons;
        /// <summary>How many times the arena went back to offline play.</summary>
        public int ReturnsToOffline { get; private set; }

        readonly List<NetCharacter> _skeletons = new List<NetCharacter>();
        bool _online; // the offline characters are out and the session's are in
        string _addressField = "127.0.0.1";
        string _portField = NetProtocol.DefaultPort.ToString();
        GUIStyle _statusStyle;

        FollowCamera FollowCamera => CameraOverride != null ? CameraOverride : (Bootstrap != null ? Bootstrap.FollowCamera : null);

        void Awake()
        {
            if (Bootstrap == null) Bootstrap = GetComponent<SandboxBootstrap>();
            if (Bootstrap == null) Bootstrap = FindAnyObjectByType<SandboxBootstrap>();
        }

        void Start()
        {
            if (ReadCommandLine && SandboxNetworkCli.HasOptions(System.Environment.GetCommandLineArgs()))
                gameObject.AddComponent<SandboxNetworkCli>();
        }

        void OnDestroy()
        {
            // The arena is going (scene unload, quit): take the session with it, without restoring anything.
            if (Session != null)
            {
                Session.Started -= OnSessionStarted;
                Session.Stopped -= OnSessionStopped;
                Destroy(Session.gameObject);
                Session = null;
            }
        }

        /// <summary>One line for the panel and the logs.</summary>
        public string StatusText
        {
            get
            {
                var session = Session;
                switch (State)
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
                        return string.IsNullOrEmpty(LastError) ? "Offline" : "Offline. " + LastError;
                }
            }
        }

        NetWorld BuildWorld()
        {
            var b = Bootstrap;
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            return new NetWorld
            {
                Scene = gameObject.scene,
                LooseBodies = b.Crates,
                Signature = NetWorld.ComputeSignature(b.RandomSeed, b.Crates.Count, b.ArenaSize),
                Description = $"seed {b.RandomSeed}, {b.Crates.Count} crates, arena {b.ArenaSize.ToString("0.##", culture)} m",
                Camera = FollowCamera,
                PlayerRespawnDelay = PlayerRespawnDelay,
            };
        }

        NetSession NewSession()
        {
            if (Bootstrap == null)
            {
                LastError = "There is no arena (SandboxBootstrap) to play in.";
                return null;
            }
            var session = NetSession.Create(BuildWorld());
            if (session == null)
            {
                LastError = "The network prefab is missing from this build.";
                return null;
            }
            session.Label = Label;
            session.LocalBot = Bot;
            session.Started += OnSessionStarted;
            session.Stopped += OnSessionStopped;
            return session;
        }

        /// <summary>Start hosting. False (see <see cref="LastError"/>) if that is not possible; the arena then stays offline.</summary>
        public bool Host(ushort port = NetProtocol.DefaultPort)
        {
            if (Session != null) return false;
            LastError = "";
            var session = NewSession();
            if (session == null) return false;
            Session = session;
            if (!session.StartHost(port))
            {
                LastError = session.LastError;
                Session = null; // the offline characters were never touched
                return false;
            }
            if (Bootstrap.SpawnDummy)
            {
                Dummy = session.SpawnCharacter(new NetCharacterInfo { Kind = NetCharacterKind.Dummy },
                    SandboxBootstrap.DummyPosition, SandboxBootstrap.DummyRotation);
                if (Dummy != null && Dummy.Health != null) Dummy.Health.RespawnDelay = DummyRespawnDelay;
            }
            SpawnSkeletons(session);
            return true;
        }

        /// <summary>
        /// Host: the session's skeletons, as many as the arena has offline, at the same spawn
        /// points and by the same rule (SandboxBootstrap.TryFindSkeletonSpot: one that has no
        /// place to stand is left out). The offline ones are out by now, and the host's own
        /// player is in.
        /// </summary>
        void SpawnSkeletons(NetSession session)
        {
            var b = Bootstrap;
            int count = Mathf.Clamp(b.SkeletonCount, 0, SandboxBootstrap.MaxSkeletons);
            for (int i = 0; i < count; i++)
            {
                Physics.SyncTransforms(); // the bodies made so far in this frame have to be found in the way
                if (!b.TryFindSkeletonSpot(SandboxBootstrap.SkeletonSpawns[i % SandboxBootstrap.SkeletonSpawns.Length], out var feet))
                {
                    Debug.Log(b.SkeletonLeftOutMessage(i));
                    continue;
                }
                var skeleton = session.SpawnCharacter(new NetCharacterInfo { Kind = NetCharacterKind.Skeleton, Slot = (byte)i, Armed = true },
                    feet, SandboxBootstrap.FacingOrigin(feet));
                if (skeleton == null) continue;
                if (skeleton.Health != null)
                {
                    skeleton.Health.MaxHealth = b.SkeletonHealth;
                    skeleton.Health.RespawnDelay = Mathf.Max(0f, b.SkeletonRespawnDelay);
                }
                if (skeleton.Brain != null) skeleton.Brain.Seed = b.SkeletonSeed(i);
                _skeletons.Add(skeleton);
            }
        }

        /// <summary>
        /// Start joining a host. The arena stays offline until the host lets us in; if it does
        /// not, <see cref="LastError"/> says why.
        /// </summary>
        public bool Join(string address, ushort port = NetProtocol.DefaultPort)
        {
            if (Session != null) return false;
            LastError = "";
            var session = NewSession();
            if (session == null) return false;
            Session = session;
            if (!session.StartClient(address, port))
            {
                LastError = session.LastError;
                Session = null;
                return false;
            }
            return true;
        }

        /// <summary>Leave or close the session; the arena goes back to offline play a frame or two later.</summary>
        public void Disconnect()
        {
            if (Session != null) Session.Shutdown();
        }

        void OnSessionStarted(NetSession session)
        {
            // The networked characters are about to appear: the offline ones go, and out of the
            // physics world at once (Destroy only acts at the end of the frame).
            _online = true;
            RemoveNow(Bootstrap.Player);
            RemoveNow(Bootstrap.Dummy);
            Bootstrap.TakeSkeletonsOut(); // and none is made in their place while the session lasts
            var cam = FollowCamera;
            if (cam != null) cam.Target = null;
        }

        void OnSessionStopped(NetSession session, string reason)
        {
            session.Started -= OnSessionStarted;
            session.Stopped -= OnSessionStopped;
            bool wasOnline = _online;
            _online = false;
            if (Session == session) Session = null;
            Dummy = null;
            _skeletons.Clear();
            LastError = reason;
            if (!wasOnline || this == null || !gameObject.scene.isLoaded) return;

            // Back to the offline sandbox, in place: the session has already taken its characters
            // away and handed the crates back to the local simulation.
            Physics.SyncTransforms();
            var spawn = session.World.FindFreeSpot(Vector3.zero);
            var player = Bootstrap.CreatePlayer(spawn);
            if (Bootstrap.SpawnDummy) Bootstrap.CreateDummy();
            Bootstrap.PutSkeletonsBack(); // at their spawn points, as many as the arena asks for now
            Physics.SyncTransforms(); // as SandboxBootstrap does after building bodies
            var cam = FollowCamera;
            if (cam != null) cam.Target = player.GetComponent<ActiveRagdoll>().Pelvis.transform;
            ReturnsToOffline++;
            Debug.Log($"[PhazelessNet] {(string.IsNullOrEmpty(Label) ? "" : Label + ": ")}offline again player={NetSession.Format(spawn)} dummy={(Bootstrap.SpawnDummy ? 1 : 0)} skeletons={Bootstrap.Skeletons.Count}");
        }

        static void RemoveNow(GameObject go)
        {
            if (go == null) return;
            go.SetActive(false);
            Destroy(go);
        }

        // ------------------------------------------------------------------ debug panel

        const string AddressControl = "Phazeless.Net.Address";
        const string PortControl = "Phazeless.Net.Port";
        /// <summary>Where the panel is on screen (IMGUI coordinates: pixels from the top left).</summary>
        public static readonly Rect PanelRect = new Rect(10f, 10f, 250f, 170f);

        /// <summary>
        /// What the panel takes from the game (see <see cref="PlayerInputReader"/>): the keyboard
        /// while one of its text fields has the focus, or typing an address would walk the
        /// character, and the mouse buttons while the cursor is over it, or a click on Host
        /// would be a sword blow. Called on every OnGUI event; the claims run out by themselves
        /// a frame after the last call.
        /// </summary>
        internal static void ClaimInput(bool textFieldHasFocus, bool cursorOverPanel)
        {
            if (textFieldHasFocus) PlayerInputReader.ClaimKeyboard();
            if (cursorOverPanel) PlayerInputReader.ClaimPointer();
        }

        static bool TextFieldHasFocus()
        {
            string focused = GUI.GetNameOfFocusedControl();
            return focused == AddressControl || focused == PortControl;
        }

        void OnGUI()
        {
            if (!ShowPanel) return;
            if (_statusStyle == null) _statusStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };

            var e = Event.current;
            bool cursorOverPanel = PanelRect.Contains(e.mousePosition);
            // Read before the controls below can use the event up.
            bool leaveKey = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape);
            bool leaveClick = e.type == EventType.MouseDown && !cursorOverPanel;

            GUILayout.BeginArea(PanelRect, GUI.skin.box);
            GUILayout.Label("Co-op (debug)");
            if (Session == null)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Address", GUILayout.Width(55f));
                GUI.SetNextControlName(AddressControl);
                _addressField = GUILayout.TextField(_addressField, 64);
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("Port", GUILayout.Width(55f));
                GUI.SetNextControlName(PortControl);
                _portField = GUILayout.TextField(_portField, 5);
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
                    if (!ushort.TryParse(_portField, out ushort port) || port == 0)
                        LastError = "The port must be a number from 1 to 65535.";
                    else if (host) Host(port);
                    else Join(_addressField, port);
                }
            }
            else if (GUILayout.Button("Disconnect"))
            {
                Disconnect();
            }
            GUILayout.Label(StatusText, _statusStyle);
            GUILayout.EndArea();

            ClaimInput(TextFieldHasFocus(), cursorOverPanel);
        }
    }
}
