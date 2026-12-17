using System;
using System.Collections.Generic;
using Phazeless.Combat;
using Phazeless.Core;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

namespace Phazeless.Net
{
    public enum NetSessionState
    {
        /// <summary>Not started, or over (the session object is then on its way out).</summary>
        Offline,
        Hosting,
        /// <summary>Client: waiting for the host to answer and approve.</summary>
        Connecting,
        /// <summary>Client: in the host's session.</summary>
        Connected,
        /// <summary>Shutdown asked for; waiting for Netcode to finish it.</summary>
        Stopping,
    }

    /// <summary>
    /// One co-op session, as host or as client, built from code: a root GameObject with a
    /// NetworkManager, a UnityTransport and this component. Make one with <see cref="Create"/>,
    /// then <see cref="StartHost"/> or <see cref="StartClient"/>; it removes itself when the
    /// session ends (<see cref="Stopped"/>), so a new session is a new object.
    ///
    /// The host simulates everything. Every second physics step it sends each character's pose
    /// and the poses of the world's loose bodies to the clients, unreliably; clients keep the
    /// last few and show the world InterpolationDelay behind the host's clock. Each client
    /// sends the intent for its own character; the host applies it to that body.
    ///
    /// Nothing here uses NetworkManager.Singleton or looks objects up globally: several
    /// sessions can live in one process (the PlayMode tests run a host and clients side by side).
    /// </summary>
    [DefaultExecutionOrder(-50)]
    [DisallowMultipleComponent]
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // the statics are reset in ResetStatics
    public sealed class NetSession : MonoBehaviour
    {
        static readonly Dictionary<NetworkManager, NetSession> s_sessions = new Dictionary<NetworkManager, NetSession>();
        static GameObject s_characterPrefab;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_sessions.Clear();
            s_characterPrefab = null;
        }

        /// <summary>The session that owns <paramref name="manager"/>, or null.</summary>
        public static NetSession Find(NetworkManager manager) =>
            manager != null && s_sessions.TryGetValue(manager, out var session) ? session : null;

        public NetWorld World { get; private set; }
        public NetworkManager Manager { get; private set; }
        public UnityTransport Transport { get; private set; }
        public NetSessionState State { get; private set; } = NetSessionState.Offline;
        /// <summary>Why the session failed to start or ended; empty if it was asked to stop.</summary>
        public string LastError { get; private set; } = "";
        public string Address { get; private set; } = "";
        public ushort Port { get; private set; }
        /// <summary>For log lines, to tell sessions in one process apart.</summary>
        public string Label = "";

        /// <summary>
        /// Set before starting: this peer's own player is driven by the script instead of the
        /// keyboard and mouse.
        /// </summary>
        public BotScript? LocalBot { get; set; }

        public bool IsHost => State == NetSessionState.Hosting;
        public bool IsClientOnline => State == NetSessionState.Connected;
        /// <summary>Every character this peer knows of, players and others.</summary>
        public IReadOnlyList<NetCharacter> Characters => _characters;
        /// <summary>This peer's own player character, once it exists.</summary>
        public NetCharacter LocalPlayer { get; private set; }

        /// <summary>Players in the session as this peer sees it (characters of kind Player).</summary>
        public int PlayerCount
        {
            get
            {
                int n = 0;
                foreach (var c in _characters)
                    if (c != null && c.Info.Kind == NetCharacterKind.Player) n++;
                return n;
            }
        }

        /// <summary>Hosting began, or (client) the host let us in. The world's offline characters should go now.</summary>
        public event Action<NetSession> Started;
        /// <summary>
        /// The session is over, with the reason ("" when <see cref="Shutdown"/> was called). Raised
        /// once, after a successful start or a failed connection attempt; not for a failed StartHost.
        /// </summary>
        public event Action<NetSession, string> Stopped;
        public event Action<NetCharacter> CharacterSpawned;
        public event Action<NetCharacter> CharacterDespawned;
        /// <summary>Host: a remote client is in (its player has been spawned).</summary>
        public event Action<NetSession, ulong> ClientJoined;
        /// <summary>Host: a remote client has gone.</summary>
        public event Action<NetSession, ulong> ClientLeft;

        /// <summary>
        /// Host: which remote clients get the loose bodies' snapshots (phz.world). Null: all. The
        /// dungeon sends them only to clients that have built the floor they belong to.
        /// </summary>
        public Func<ulong, bool> WorldSnapshotFilter;
        /// <summary>
        /// Client: false while this peer cannot show the world yet (the dungeon: its floor is not
        /// built): the characters stay hidden and unposed. True by default (the sandbox).
        /// </summary>
        public bool ShowWorld { get; set; } = true;
        /// <summary>
        /// Set before starting: makes what drives this peer's own player instead of the keyboard
        /// and mouse (the body, and whether to apply the intent to it directly: true on the host).
        /// Takes precedence over <see cref="LocalBot"/>. Null: the devices (or the bot).
        /// </summary>
        public Func<GameObject, bool, Phazeless.Character.ICharacterIntentSource> LocalControlFactory { get; set; }
        /// <summary>Host: stamped into every character it spawns from now on (NetCharacterInfo.Epoch): the dungeon's floor count.</summary>
        public uint SpawnEpoch { get; set; }
        /// <summary>
        /// Client: characters of a later epoch than this are not shown (nor posed) yet: they belong
        /// to a floor this peer has not built. The default shows everything (the sandbox).
        /// </summary>
        public uint ShownEpoch { get; set; } = uint.MaxValue;

        /// <summary>Host: the clients in the session other than the host's own.</summary>
        public IReadOnlyList<ulong> RemoteClients => _remoteClients;
        /// <summary>Client: loose-body snapshots thrown away because they were older than the present set of bodies.</summary>
        public int StaleWorldMessages { get; private set; }

        // Client statistics, for logs and tests.
        public PlayoutClock Clock { get; } = new PlayoutClock();
        /// <summary>Client: host time of what is on screen now.</summary>
        public double RenderTime { get; private set; } = double.NegativeInfinity;
        public int PoseMessagesReceived { get; private set; }
        public int WorldMessagesReceived { get; private set; }
        public int MalformedMessages { get; private set; }
        /// <summary>Client: the loose bodies are on screen (they are hidden from connecting until their first snapshot).</summary>
        public bool LooseBodiesShown { get; private set; } = true;
        // Host statistics.
        public int SnapshotsSent { get; private set; }
        public int LastPoseBytes { get; private set; }
        public int LastWorldBytes { get; private set; }
        public int IntentsRefused { get; private set; }

        /// <summary>
        /// For tests: called for every unreliable message that arrives (snapshots on a client,
        /// intents on the host); true throws the message away, as if the network had lost it.
        /// </summary>
        internal Func<bool> DropIncomingForTests;
        public int MessagesDroppedForTests { get; private set; }

        readonly List<NetCharacter> _characters = new List<NetCharacter>();
        readonly Dictionary<ulong, NetCharacter> _byNetworkId = new Dictionary<ulong, NetCharacter>();

        // Host.
        readonly Dictionary<ulong, NetCharacter> _playerByClient = new Dictionary<ulong, NetCharacter>();
        readonly Dictionary<ulong, int> _slotByClient = new Dictionary<ulong, int>();
        readonly List<ulong> _remoteClients = new List<ulong>();
        readonly Dictionary<ulong, float> _approvedPending = new Dictionary<ulong, float>(); // client -> realtime of approval
        readonly List<ulong> _scratchIds = new List<ulong>();
        int _fixedStep;

        // Client.
        bool _clientOnline;
        StampUnwrapper _stamps;
        RigidbodyPuppetState[] _loosePuppets;
        PoseTimeline _worldTimeline;
        double _worldNotBefore = double.NegativeInfinity;
        readonly List<ulong> _worldRecipients = new List<ulong>();
        Vector3[] _worldPositions;
        Quaternion[] _worldRotations;
        readonly List<Renderer> _hiddenLooseRenderers = new List<Renderer>();

        NetCharacter.IntentCounters? _savedLocalCounters;
        bool _stopRequested;
        bool _finished;
        bool _restoreRunInBackground;

        static GameObject CharacterPrefab
        {
            get
            {
                if (s_characterPrefab == null) s_characterPrefab = Resources.Load<GameObject>(NetCharacter.ResourcePath);
                return s_characterPrefab;
            }
        }

        // ------------------------------------------------------------------ setup

        /// <summary>
        /// A new, idle session for <paramref name="world"/>. Null if the network prefab is missing
        /// (run Phazeless > Generate Network Prefabs).
        /// </summary>
        public static NetSession Create(NetWorld world, string name = "Phazeless Network")
        {
            if (world == null) throw new ArgumentNullException(nameof(world));
            var prefab = CharacterPrefab;
            if (prefab == null)
            {
                Debug.LogError($"[PhazelessNet] Resources/{NetCharacter.ResourcePath}.prefab is missing. Run Phazeless > Generate Network Prefabs.");
                return null;
            }

            // NetworkManager turns Application.runInBackground on; put it back when the session ends.
            bool runInBackground = Application.runInBackground;

            var go = new GameObject(name); // a root object: a nested NetworkManager refuses to start
            var manager = go.AddComponent<NetworkManager>();
            var transport = go.AddComponent<UnityTransport>();
            if (manager.NetworkConfig == null) manager.NetworkConfig = new NetworkConfig();
            var config = manager.NetworkConfig;
            config.NetworkTransport = transport;
            // The arena is built from code on every peer; Netcode must not load or unload scenes.
            config.EnableSceneManagement = false;
            config.ConnectionApproval = true;
            config.PlayerPrefab = null; // players are spawned by the session
            config.Prefabs.NetworkPrefabsLists.Clear(); // the same prefab list in the editor and in a build
            manager.AddNetworkPrefab(prefab);

            var session = go.AddComponent<NetSession>();
            session.World = world;
            session.Manager = manager;
            session.Transport = transport;
            session._restoreRunInBackground = runInBackground;
            s_sessions[manager] = session;
            Phazeless.Feedback.HitStop.Forbidden = () => s_sessions.Count > 0; // co-op keeps in step: no hit-stop
            return session;
        }

        /// <summary>
        /// The one place the transport is set up: direct UDP. For Unity Relay, give the transport
        /// the allocation here (UnityTransport.SetRelayServerData) instead of an address and port.
        /// </summary>
        void ConfigureTransport(string address, ushort port, bool listen)
        {
            // One second per attempt: a wrong address fails in 5 s instead of a minute.
            Transport.ConnectTimeoutMS = 1000;
            Transport.MaxConnectAttempts = 5;
            // A peer that vanished without saying goodbye (crash, cable) is given up on after this long.
            Transport.DisconnectTimeoutMS = 8000;
            // true: ignore -port / -ip on the command line, the game has its own options.
            if (listen) Transport.SetConnectionData(true, "127.0.0.1", port, "0.0.0.0"); // all interfaces: LAN friends can join
            else Transport.SetConnectionData(true, address, port);
        }

        byte[] BuildHello()
        {
            var hello = new byte[10];
            WriteUInt32(hello, 0, NetProtocol.Magic);
            hello[4] = (byte)NetProtocol.Version;
            hello[5] = (byte)(NetProtocol.Version >> 8);
            WriteUInt32(hello, 6, World.Signature);
            return hello;
        }

        static void WriteUInt32(byte[] buffer, int at, uint value)
        {
            buffer[at] = (byte)value;
            buffer[at + 1] = (byte)(value >> 8);
            buffer[at + 2] = (byte)(value >> 16);
            buffer[at + 3] = (byte)(value >> 24);
        }

        static uint ReadUInt32(byte[] buffer, int at) =>
            (uint)(buffer[at] | buffer[at + 1] << 8 | buffer[at + 2] << 16 | buffer[at + 3] << 24);

        /// <summary>Null if a client's hello fits this host, else what to tell the client.</summary>
        string CheckHello(byte[] hello)
        {
            if (hello == null || hello.Length < 10 || ReadUInt32(hello, 0) != NetProtocol.Magic)
                return "This is not a Phazeless client.";
            int version = hello[4] | hello[5] << 8;
            if (version != NetProtocol.Version)
                return $"Different game versions: the host speaks protocol {NetProtocol.Version}, you speak {version}.";
            if (ReadUInt32(hello, 6) != World.Signature)
                return $"Different arenas: the host runs {World.Description}. Both sides must build the same one.";
            return null;
        }

        // ------------------------------------------------------------------ start / stop

        /// <summary>
        /// Start hosting on <paramref name="port"/> (UDP, all interfaces). On failure returns
        /// false with <see cref="LastError"/> set and the session gone.
        /// </summary>
        public bool StartHost(ushort port = NetProtocol.DefaultPort)
        {
            if (State != NetSessionState.Offline || _finished) return false;
            Address = "0.0.0.0";
            Port = port;
            ConfigureTransport(Address, port, listen: true);
            Manager.NetworkConfig.ConnectionData = BuildHello();
            Manager.ConnectionApprovalCallback = Approve;
            Manager.OnClientConnectedCallback += OnClientConnected;
            Manager.OnClientDisconnectCallback += OnClientDisconnected;

            bool started;
            try { started = Manager.StartHost(); }
            catch (Exception e) { Debug.LogException(e); started = false; }
            if (!started)
            {
                FailToStart($"Could not host on UDP port {port}. Is it already in use?");
                return false;
            }

            Manager.CustomMessagingManager.RegisterNamedMessageHandler(NetProtocol.IntentMessage, OnIntentMessage);
            State = NetSessionState.Hosting;
            Log($"hosting port={port} world=[{World.Description}] maxPlayers={NetProtocol.MaxPlayers}");
            Started?.Invoke(this); // the offline characters leave before the networked ones arrive
            if (State == NetSessionState.Hosting) SpawnPlayerFor(Manager.LocalClientId);
            return true;
        }

        /// <summary>
        /// Start connecting to a host. Returns false (with <see cref="LastError"/>) only if the
        /// attempt could not even begin; otherwise the outcome arrives as <see cref="Started"/>
        /// or <see cref="Stopped"/>.
        /// </summary>
        public bool StartClient(string address, ushort port = NetProtocol.DefaultPort)
        {
            if (State != NetSessionState.Offline || _finished) return false;
            Address = string.IsNullOrWhiteSpace(address) ? "127.0.0.1" : address.Trim();
            Port = port;
            ConfigureTransport(Address, port, listen: false);
            Manager.NetworkConfig.ConnectionData = BuildHello();
            Manager.OnClientConnectedCallback += OnClientConnected;
            Manager.OnClientDisconnectCallback += OnClientDisconnected;

            bool started;
            try { started = Manager.StartClient(); }
            catch (Exception e) { Debug.LogException(e); started = false; }
            if (!started)
            {
                FailToStart($"Could not start connecting to {Address}:{port}. Is the address right?");
                return false;
            }

            var messaging = Manager.CustomMessagingManager;
            messaging.RegisterNamedMessageHandler(NetProtocol.PoseMessage, OnPoseMessage);
            messaging.RegisterNamedMessageHandler(NetProtocol.WorldMessage, OnWorldMessage);
            State = NetSessionState.Connecting;
            Log($"connecting to {Address}:{port}");
            return true;
        }

        /// <summary>
        /// End the session: as host everyone is disconnected, as client we leave. Netcode needs
        /// a frame to say goodbye; <see cref="Stopped"/> follows when it has.
        /// </summary>
        public void Shutdown()
        {
            if (_finished || State == NetSessionState.Offline || State == NetSessionState.Stopping) return;
            _stopRequested = true;
            State = NetSessionState.Stopping;
            if (Manager != null) Manager.Shutdown();
        }

        void FailToStart(string error)
        {
            LastError = error;
            Log("failed: " + error);
            _finished = true;
            Cleanup();
            Destroy(gameObject);
        }

        /// <summary>The session is over, for whatever reason: undo what it did to the world and go.</summary>
        void Finish(string reason)
        {
            if (_finished) return;
            _finished = true;
            LastError = reason;
            Log(string.IsNullOrEmpty(reason) ? "session ended" : "session ended: " + reason);
            Cleanup();
            try { Stopped?.Invoke(this, reason); }
            catch (Exception e) { Debug.LogException(e); }
            Destroy(gameObject);
        }

        void Cleanup()
        {
            State = NetSessionState.Offline;

            // Client: the crates are ordinary simulated bodies again, where they were last shown.
            if (_loosePuppets != null)
            {
                var bodies = World.LooseBodies;
                for (int i = 0; i < _loosePuppets.Length && i < bodies.Count; i++)
                    if (bodies[i] != null) RigidbodyPuppet.Exit(bodies[i], _loosePuppets[i]);
                _loosePuppets = null;
            }
            ShowLooseBodies(); // in case the session ended before their first snapshot
            _clientOnline = false;

            // Netcode destroys spawned objects when it shuts down; whatever is left goes now, and
            // out of the physics world at once (Destroy only acts at the end of the frame).
            foreach (var c in _characters)
            {
                if (c == null) continue;
                c.gameObject.SetActive(false);
                Destroy(c.gameObject);
            }
            _characters.Clear();
            _byNetworkId.Clear();
            _playerByClient.Clear();
            _slotByClient.Clear();
            _remoteClients.Clear();
            LocalPlayer = null;

            if (Manager != null)
            {
                Manager.OnClientConnectedCallback -= OnClientConnected;
                Manager.OnClientDisconnectCallback -= OnClientDisconnected;
                s_sessions.Remove(Manager);
            }
            Application.runInBackground = _restoreRunInBackground;
        }

        void OnDestroy()
        {
            // Destroyed from outside (scene teardown, tests): Netcode's own OnDestroy shuts the manager down.
            if (_finished) return;
            _finished = true;
            Cleanup();
        }

        string StopReason()
        {
            if (_stopRequested) return "";
            string detail = Manager != null ? Manager.DisconnectReason : null;
            if (!string.IsNullOrEmpty(detail))
            {
                // Netcode prefixes transport events with "[Disconnect Event][Client-n][TransportClientId-n]".
                int cut = detail.IndexOf("[TransportClientId-", StringComparison.Ordinal);
                if (cut >= 0)
                {
                    int end = detail.IndexOf(']', cut);
                    if (end >= 0) detail = detail.Substring(end + 1);
                }
                detail = detail.Trim();
            }
            bool refused = !string.IsNullOrEmpty(detail) && !detail.StartsWith("[", StringComparison.Ordinal);
            if (!_clientOnline && State == NetSessionState.Connecting)
            {
                // A refusal carries the host's own words; anything else is "nobody answered".
                return refused ? "The host refused: " + detail : $"No answer from {Address}:{Port}.";
            }
            if (State == NetSessionState.Hosting) return "Hosting stopped" + (string.IsNullOrEmpty(detail) ? "." : ": " + detail);
            return refused ? "Disconnected by the host: " + detail : "The host closed the session or the connection was lost.";
        }

        // ------------------------------------------------------------------ host: who is in

        void Approve(NetworkManager.ConnectionApprovalRequest request, NetworkManager.ConnectionApprovalResponse response)
        {
            response.CreatePlayerObject = false; // the session spawns the characters itself
            response.Pending = false;
            if (request.ClientNetworkId == NetworkManager.ServerClientId)
            {
                response.Approved = true; // the host's own client
                return;
            }

            string refusal = CheckHello(request.Payload);
            // Clients approved in this frame are not in ConnectedClientsIds yet: count them too.
            if (refusal == null && Manager.ConnectedClientsIds.Count + _approvedPending.Count >= NetProtocol.MaxPlayers)
                refusal = $"The session is full ({NetProtocol.MaxPlayers} players).";
            if (refusal != null)
            {
                response.Approved = false;
                response.Reason = refusal;
                Log($"refused client id={request.ClientNetworkId}: {refusal}");
                return;
            }
            response.Approved = true;
            _approvedPending[request.ClientNetworkId] = Time.realtimeSinceStartup;
        }

        void OnClientConnected(ulong clientId)
        {
            if (_finished || Manager == null) return;
            if (!Manager.IsServer)
            {
                if (clientId == Manager.LocalClientId) EnsureClientOnline();
                return;
            }
            _approvedPending.Remove(clientId);
            // The host's own client connects inside StartHost; its player is spawned there.
            if (clientId == Manager.LocalClientId || State != NetSessionState.Hosting) return;
            if (!_remoteClients.Contains(clientId)) _remoteClients.Add(clientId);
            var character = SpawnPlayerFor(clientId);
            Log($"client connected id={clientId} slot={(character != null ? character.Info.Slot : -1)} players={Manager.ConnectedClientsIds.Count}");
            ClientJoined?.Invoke(this, clientId);
        }

        void OnClientDisconnected(ulong clientId)
        {
            if (_finished || Manager == null || !Manager.IsServer) return; // a client's own end is seen in Update
            _approvedPending.Remove(clientId);
            if (clientId == Manager.LocalClientId) return;
            _remoteClients.Remove(clientId);
            _slotByClient.Remove(clientId);
            _loadoutByClient.Remove(clientId);
            _outfitByClient.Remove(clientId);
            if (_playerByClient.TryGetValue(clientId, out var character))
            {
                _playerByClient.Remove(clientId);
                // Netcode destroys a leaving client's player object itself; make sure of it.
                if (character != null && character.IsSpawned && !Manager.ShutdownInProgress)
                    character.NetworkObject.Despawn(true);
            }
            Log($"client disconnected id={clientId} players={Mathf.Max(0, Manager.ConnectedClientsIds.Count)}");
            ClientLeft?.Invoke(this, clientId);
        }

        /// <summary>Host: put a client out of the session, with the reason it is told.</summary>
        public void DisconnectClient(ulong clientId, string reason)
        {
            if (State != NetSessionState.Hosting || Manager == null || clientId == Manager.LocalClientId) return;
            Log($"disconnecting client id={clientId}: {reason}");
            Manager.DisconnectClient(clientId, reason);
        }

        /// <summary>
        /// Host: every player's character goes and a new one stands at its slot's spawn point
        /// (<see cref="NetWorld.PlayerSpawns"/>), full of health: a new floor. The bodies are
        /// made anew rather than moved: there is no teleport for a ragdoll that walks (its feet
        /// keep places in the world). The new characters have new ids, so nothing of the old
        /// ones (poses on the way, intent counters) is carried over.
        /// </summary>
        public void RespawnPlayers() => RespawnPlayers(freshGear: false);

        /// <summary>
        /// As <see cref="RespawnPlayers()"/>; with <paramref name="freshGear"/> (a new run) nobody
        /// keeps what its last body held or wore: the host's player begins with
        /// <see cref="NetWorld.HostHolds"/>, a client's with what its intents say it starts with
        /// (asked for again), and nobody wears anything.
        /// </summary>
        public void RespawnPlayers(bool freshGear)
        {
            if (State != NetSessionState.Hosting) return;
            if (freshGear)
            {
                _loadoutByClient.Clear();
                _outfitByClient.Clear();
            }
            _scratchIds.Clear();
            foreach (var pair in _playerByClient) _scratchIds.Add(pair.Key);
            _scratchIds.Sort(); // the host first, then the clients in the order they came: the same every time
            var counters = new Dictionary<ulong, NetCharacter.IntentCounters>();
            foreach (var clientId in _scratchIds)
            {
                if (_playerByClient.TryGetValue(clientId, out var old) && old != null && old.IsSpawned)
                {
                    var saved = old.SaveIntentCounters(); // the stream goes on into the new one
                    if (freshGear) { saved.WantKnown = false; saved.LastWant = 0; } // what it starts with, asked for again
                    counters[clientId] = saved;
                    if (!freshGear) { _loadoutByClient[clientId] = old.SwordArm != null ? old.SwordArm.Wanted : old.Info.Loadout; _outfitByClient[clientId] = old.Info.Worn; }
                    old.NetworkObject.Despawn(true);
                }
                _playerByClient.Remove(clientId);
            }
            Physics.SyncTransforms();
            foreach (var clientId in _scratchIds)
            {
                if (clientId != Manager.LocalClientId && !_remoteClients.Contains(clientId)) continue;
                var fresh = SpawnPlayerFor(clientId);
                if (fresh != null && counters.TryGetValue(clientId, out var c)) fresh.RestoreIntentCounters(in c);
            }
        }

        /// <summary>
        /// Host: one player's character goes and a new one stands at its slot's spawn point (a
        /// player that fell out of the world). As <see cref="RespawnPlayers"/>, for one.
        /// </summary>
        public NetCharacter RespawnPlayer(ulong clientId)
        {
            if (State != NetSessionState.Hosting) return null;
            if (clientId != Manager.LocalClientId && !_remoteClients.Contains(clientId)) return null;
            NetCharacter.IntentCounters? counters = null;
            if (_playerByClient.TryGetValue(clientId, out var old) && old != null && old.IsSpawned)
            {
                counters = old.SaveIntentCounters();
                _loadoutByClient[clientId] = old.SwordArm != null ? old.SwordArm.Wanted : old.Info.Loadout; _outfitByClient[clientId] = old.Info.Worn;
                old.NetworkObject.Despawn(true);
            }
            _playerByClient.Remove(clientId);
            Physics.SyncTransforms();
            var fresh = SpawnPlayerFor(clientId);
            if (fresh != null && counters.HasValue) fresh.RestoreIntentCounters(counters.Value);
            return fresh;
        }

        /// <summary>
        /// The world's loose bodies are now these (a new floor of the dungeon), in the order every
        /// peer agrees on. Host: the snapshots carry these from now on. Client: the old ones (if
        /// still there) are simulated again, these become puppets, hidden until their first
        /// snapshot; snapshots stamped at or before <paramref name="notBeforeHostTime"/> (still
        /// on their way, for the old bodies) are thrown away.
        /// </summary>
        public void SetLooseBodies(IReadOnlyList<Rigidbody> bodies, double notBeforeHostTime)
        {
            bodies = bodies ?? Array.Empty<Rigidbody>();
            if (State != NetSessionState.Connected || !_clientOnline)
            {
                World.LooseBodies = bodies;
                return;
            }
            if (_loosePuppets != null)
            {
                var old = World.LooseBodies;
                for (int i = 0; i < _loosePuppets.Length && i < old.Count; i++)
                    if (old[i] != null) RigidbodyPuppet.Exit(old[i], _loosePuppets[i]);
            }
            ShowLooseBodies();
            World.LooseBodies = bodies;
            int n = bodies.Count;
            _loosePuppets = new RigidbodyPuppetState[n];
            for (int i = 0; i < n; i++)
                if (bodies[i] != null) _loosePuppets[i] = RigidbodyPuppet.Enter(bodies[i]);
            _worldTimeline = new PoseTimeline(n, 32, carryForward: true);
            _worldPositions = new Vector3[n];
            _worldRotations = new Quaternion[n];
            _worldNotBefore = notBeforeHostTime;
            HideLooseBodies();
        }

        readonly Dictionary<ulong, Loadout> _loadoutByClient = new Dictionary<ulong, Loadout>();
        readonly Dictionary<ulong, Outfit> _outfitByClient = new Dictionary<ulong, Outfit>(); // what the last body wore

        /// <summary>
        /// What a player's new body holds: what its last one held (or was about to). The first:
        /// the host's own player what is chosen here (<see cref="NetWorld.HostHolds"/>), a
        /// client's the sword (its first intent says what it starts with).
        /// </summary>
        Outfit OutfitOf(ulong clientId) =>
            _outfitByClient.TryGetValue(clientId, out var worn) ? worn
            : World.PlayersWear != null ? World.PlayersWear(clientId == Manager.LocalClientId) : default;

        Loadout LoadoutOf(ulong clientId) =>
            _loadoutByClient.TryGetValue(clientId, out var held) ? held
            : clientId != Manager.LocalClientId ? Loadout.Sword
            : World.HostHolds != null ? World.HostHolds() : Loadouts.Choice;

        NetCharacter SpawnPlayerFor(ulong clientId)
        {
            if (_playerByClient.TryGetValue(clientId, out var existing) && existing != null) return existing;

            // A client keeps its slot (and so its colour) for the whole session, through a new floor too.
            if (!_slotByClient.TryGetValue(clientId, out int slot))
            {
                slot = 0;
                while (slot < NetProtocol.MaxPlayers - 1 && _slotByClient.ContainsValue(slot)) slot++;
                _slotByClient[clientId] = slot;
            }

            // Colliders made or removed earlier in this frame (the offline characters) must be in
            // the physics world as they are now before asking it for a free place.
            Physics.SyncTransforms();
            var spawns = World.PlayerSpawns;
            var preferred = spawns != null && spawns.Length > 0 ? spawns[slot % spawns.Length] : Vector3.zero;
            var position = World.FindFreeSpot(preferred);

            var info = new NetCharacterInfo { Kind = NetCharacterKind.Player, Slot = (byte)slot, Armed = true, Loadout = LoadoutOf(clientId), Worn = OutfitOf(clientId), Epoch = SpawnEpoch };
            var character = NetCharacter.Spawn(Manager, CharacterPrefab, info, clientId, isPlayerObject: true, position, World.PlayerRotation);
            if (character == null)
            {
                Debug.LogError($"[PhazelessNet] Could not spawn the player of client {clientId}.");
                return null;
            }
            _playerByClient[clientId] = character;
            Physics.SyncTransforms(); // as SandboxBootstrap does after building bodies
            Log($"spawned player net={character.NetworkObjectId} owner={clientId} slot={slot} pos={Format(position)}");
            return character;
        }

        /// <summary>
        /// Host: spawn a character that no client owns (the training dummy, later enemies) for
        /// everyone, present and future. The body exists when this returns.
        /// </summary>
        public NetCharacter SpawnCharacter(NetCharacterInfo info, Vector3 position, Quaternion rotation)
        {
            if (State != NetSessionState.Hosting)
            {
                Debug.LogError("[PhazelessNet] Only a running host can spawn characters.");
                return null;
            }
            Physics.SyncTransforms();
            info.Epoch = SpawnEpoch;
            var character = NetCharacter.Spawn(Manager, CharacterPrefab, info, NetworkManager.ServerClientId, isPlayerObject: false, position, rotation);
            if (character == null) return null;
            Physics.SyncTransforms();
            Log($"spawned {info.Kind} net={character.NetworkObjectId} pos={Format(position)}");
            return character;
        }

        // ------------------------------------------------------------------ characters come and go (called by NetCharacter)

        internal void OnCharacterSpawning(NetCharacter character)
        {
            if (Manager != null && !Manager.IsServer) EnsureClientOnline();
        }

        internal void OnCharacterSpawned(NetCharacter character)
        {
            if (!_characters.Contains(character)) _characters.Add(character);
            _byNetworkId[character.NetworkObjectId] = character;
            if (character.IsLocalCharacter)
            {
                // Client: a new character of ours in place of one the host took away (the
                // dungeon's next floor): its intent stream goes on where the old one's stopped.
                if (_savedLocalCounters.HasValue && Manager != null && !Manager.IsServer) character.RestoreIntentCounters(_savedLocalCounters.Value);
                _savedLocalCounters = null;
                LocalPlayer = character;
            }
            if (Manager != null && !Manager.IsServer)
                Log($"sees {character.Info.Kind} net={character.NetworkObjectId} owner={character.OwnerClientId} slot={character.Info.Slot} mine={(character.IsLocalCharacter ? 1 : 0)} chars={_characters.Count}");
            CharacterSpawned?.Invoke(character);
        }

        internal void OnCharacterDespawned(NetCharacter character)
        {
            if (!_characters.Remove(character)) return;
            _byNetworkId.Remove(character.NetworkObjectId);
            if (LocalPlayer == character)
            {
                LocalPlayer = null;
                if (Manager != null && !Manager.IsServer) _savedLocalCounters = character.SaveIntentCounters();
            }
            if (!_finished && Manager != null && !Manager.IsServer && !Manager.ShutdownInProgress)
                Log($"lost {character.Info.Kind} net={character.NetworkObjectId} owner={character.OwnerClientId} chars={_characters.Count}");
            CharacterDespawned?.Invoke(character);
        }

        /// <summary>Client: the host let us in (seen as our connect event or as the first character, whichever comes first).</summary>
        void EnsureClientOnline()
        {
            if (_clientOnline || _finished) return;
            _clientOnline = true;
            State = NetSessionState.Connected;

            // The world's loose bodies are the host's to simulate from now on: ours only show them.
            var bodies = World.LooseBodies;
            int n = bodies.Count;
            _loosePuppets = new RigidbodyPuppetState[n];
            for (int i = 0; i < n; i++)
                if (bodies[i] != null) _loosePuppets[i] = RigidbodyPuppet.Enter(bodies[i]);
            _worldTimeline = new PoseTimeline(n, 32, carryForward: true);
            _worldPositions = new Vector3[n];
            _worldRotations = new Quaternion[n];
            HideLooseBodies();

            Log($"connected to {Address}:{Port} as client {Manager.LocalClientId} world=[{World.Description}]");
            Started?.Invoke(this);
        }

        // ------------------------------------------------------------------ host: snapshots out

        void FixedUpdate()
        {
            if (State != NetSessionState.Hosting || Manager == null || !Manager.IsListening) return;
            _fixedStep++;
            if (_fixedStep % NetProtocol.SnapshotEveryFixedSteps != 0 || _remoteClients.Count == 0) return;
            var messaging = Manager.CustomMessagingManager;
            if (messaging == null) return;

            // FixedUpdate runs before this step is simulated: the bodies are in the state of Time.fixedTime.
            uint stamp = NetProtocol.PackStamp(Time.fixedTimeAsDouble);

            for (int i = 0; i < _characters.Count; i++)
            {
                var character = _characters[i];
                if (character == null || !character.IsSpawned) continue;
                using (var writer = new FastBufferWriter(256, Allocator.Temp))
                {
                    if (!character.WritePose(writer, stamp)) continue;
                    LastPoseBytes = writer.Length;
                    messaging.SendNamedMessage(NetProtocol.PoseMessage, _remoteClients, writer, NetworkDelivery.Unreliable);
                }
            }

            var bodies = World.LooseBodies;
            var recipients = _remoteClients;
            if (WorldSnapshotFilter != null)
            {
                _worldRecipients.Clear();
                foreach (var id in _remoteClients)
                    if (WorldSnapshotFilter(id)) _worldRecipients.Add(id);
                recipients = _worldRecipients;
            }
            for (int start = 0; recipients.Count > 0 && start < bodies.Count; start += NetProtocol.MaxWorldBodiesPerMessage)
            {
                int count = Mathf.Min(NetProtocol.MaxWorldBodiesPerMessage, bodies.Count - start);
                using (var writer = new FastBufferWriter(7 + count * 16, Allocator.Temp))
                {
                    writer.WriteValueSafe(stamp);
                    writer.WriteValueSafe((ushort)start);
                    writer.WriteValueSafe((byte)count);
                    for (int i = 0; i < count; i++)
                    {
                        var body = bodies[start + i];
                        // A body that is gone keeps its place in the list, far below the arena.
                        var position = body != null ? body.position : new Vector3(0f, -1000f, 0f);
                        var rotation = body != null ? body.rotation : Quaternion.identity;
                        if (!NetProtocol.IsFinite(position)) position = new Vector3(0f, -1000f, 0f);
                        writer.WriteValueSafe(position);
                        writer.WriteValueSafe(NetProtocol.PackRotation(rotation));
                    }
                    LastWorldBytes = writer.Length;
                    messaging.SendNamedMessage(NetProtocol.WorldMessage, recipients, writer, NetworkDelivery.Unreliable);
                }
            }
            SnapshotsSent++;
        }

        // ------------------------------------------------------------------ client: snapshots in

        void OnPoseMessage(ulong senderClientId, FastBufferReader reader)
        {
            if (_finished || Manager == null || Manager.IsServer || senderClientId != NetworkManager.ServerClientId) return;
            if (LostForTests()) return;
            try
            {
                // The low four bits of a packed id say how many bytes it has (1 to 9). Netcode's
                // reader looks at that byte before checking that there is one, and takes any
                // other count for the id 0 without reading anything; what follows would then be
                // read as a time stamp and fed to the clock.
                int idAt = reader.Position;
                reader.ReadByteSafe(out byte first);
                int idBytes = first & 0b1111;
                if (idBytes < 1 || idBytes > 9)
                {
                    MalformedMessages++;
                    return;
                }
                reader.Seek(idAt);
                ByteUnpacker.ReadValuePacked(reader, out ulong networkId);
                reader.ReadValueSafe(out uint stamp);
                double hostTime = _stamps.Unwrap(stamp);
                Clock.AddSample(hostTime, Time.timeAsDouble);
                PoseMessagesReceived++;
                // Not spawned here yet, or already gone: the next snapshot will do.
                if (_byNetworkId.TryGetValue(networkId, out var character) && character != null)
                    character.ReadPose(reader, hostTime);
            }
            catch (Exception e) when (IsReadFailure(e))
            {
                MalformedMessages++;
            }
        }

        void OnWorldMessage(ulong senderClientId, FastBufferReader reader)
        {
            if (_finished || Manager == null || Manager.IsServer || senderClientId != NetworkManager.ServerClientId) return;
            if (LostForTests()) return;
            try
            {
                reader.ReadValueSafe(out uint stamp);
                reader.ReadValueSafe(out ushort start);
                reader.ReadValueSafe(out byte count);
                double hostTime = _stamps.Unwrap(stamp);
                Clock.AddSample(hostTime, Time.timeAsDouble);
                WorldMessagesReceived++;
                if (hostTime <= _worldNotBefore)
                {
                    StaleWorldMessages++; // about bodies that are no more (an earlier floor)
                    return;
                }
                if (_worldTimeline == null || start + count > _worldTimeline.BodyCount ||
                    reader.Length - reader.Position < count * 16)
                {
                    MalformedMessages++;
                    return;
                }
                int slot = _worldTimeline.Begin(hostTime);
                if (slot < 0) return; // older than what we have
                var positions = _worldTimeline.Positions(slot);
                var rotations = _worldTimeline.Rotations(slot);
                for (int i = 0; i < count; i++)
                {
                    reader.ReadValueSafe(out Vector3 position);
                    reader.ReadValueSafe(out uint rotation);
                    if (!NetProtocol.IsFinite(position)) continue;
                    positions[start + i] = position;
                    rotations[start + i] = NetProtocol.UnpackRotation(rotation);
                }
            }
            catch (Exception e) when (IsReadFailure(e))
            {
                MalformedMessages++;
            }
        }

        void Update()
        {
            if (_finished) return;

            // However it happened (asked for, refused, timed out, host gone): Netcode has stopped.
            if (State != NetSessionState.Offline && (Manager == null || (!Manager.IsListening && !Manager.ShutdownInProgress)))
            {
                Finish(StopReason());
                return;
            }

            if (State == NetSessionState.Hosting && _approvedPending.Count > 0) ForgetStaleApprovals();

            if (_clientOnline && Clock.HasSync && ShowWorld)
            {
                // Show the world a little in the past, where there is a snapshot on either side.
                RenderTime = Clock.HostTime(Time.timeAsDouble) - NetProtocol.InterpolationDelay;
                for (int i = 0; i < _characters.Count; i++)
                    if (_characters[i] != null && _characters[i].Info.Epoch <= ShownEpoch) _characters[i].ApplyPose(RenderTime);

                if (_worldTimeline != null &&
                    _worldTimeline.Sample(RenderTime, _worldPositions, _worldRotations, out _) != PoseSampleResult.None)
                {
                    var bodies = World.LooseBodies;
                    for (int i = 0; i < _worldPositions.Length && i < bodies.Count; i++)
                        if (bodies[i] != null) RigidbodyPuppet.Pose(bodies[i], _worldPositions[i], _worldRotations[i]);
                    ShowLooseBodies(); // they are where the host has them now
                }
            }
        }

        /// <summary>
        /// Client, on connecting: the loose bodies are still where this peer's own arena had
        /// them, which is not where the host's are. Not shown until the first snapshot of them.
        /// </summary>
        void HideLooseBodies()
        {
            _hiddenLooseRenderers.Clear();
            foreach (var body in World.LooseBodies)
            {
                if (body == null) continue;
                foreach (var renderer in body.GetComponentsInChildren<Renderer>())
                {
                    if (!renderer.enabled) continue;
                    renderer.enabled = false;
                    _hiddenLooseRenderers.Add(renderer);
                }
            }
            LooseBodiesShown = _hiddenLooseRenderers.Count == 0;
        }

        void ShowLooseBodies()
        {
            if (LooseBodiesShown) return;
            LooseBodiesShown = true;
            foreach (var renderer in _hiddenLooseRenderers)
                if (renderer != null) renderer.enabled = true;
            _hiddenLooseRenderers.Clear();
        }

        void ForgetStaleApprovals()
        {
            _scratchIds.Clear();
            foreach (var pair in _approvedPending)
                if (Time.realtimeSinceStartup - pair.Value > 5f) _scratchIds.Add(pair.Key);
            foreach (var id in _scratchIds) _approvedPending.Remove(id);
        }

        // ------------------------------------------------------------------ intent: client -> host

        /// <summary>Client: send this peer's intent packet to the host.</summary>
        internal bool SendIntent(FastBufferWriter writer)
        {
            if (!_clientOnline || Manager == null || !Manager.IsListening || Manager.ShutdownInProgress) return false;
            var messaging = Manager.CustomMessagingManager;
            if (messaging == null) return false;
            messaging.SendNamedMessage(NetProtocol.IntentMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.Unreliable);
            return true;
        }

        void OnIntentMessage(ulong senderClientId, FastBufferReader reader)
        {
            if (_finished || State != NetSessionState.Hosting) return;
            if (LostForTests()) return;
            // The sender picks the body: a client can only ever drive the character it owns.
            if (!_playerByClient.TryGetValue(senderClientId, out var character) || character == null ||
                !character.IsSpawned || character.OwnerClientId != senderClientId || senderClientId == Manager.LocalClientId)
            {
                IntentsRefused++;
                return;
            }
            try { character.ReceiveIntent(reader); }
            catch (Exception e) when (IsReadFailure(e)) { MalformedMessages++; }
        }

        /// <summary>
        /// What Netcode's readers throw when a message is shorter than it should be or is not
        /// what it claims to be (FastBufferReader: OverflowException, InvalidCastException;
        /// ByteUnpacker's bit-packed integers: also InvalidOperationException). Such a message is
        /// counted and dropped; it must not surface as an exception in Netcode's message loop.
        /// </summary>
        static bool IsReadFailure(Exception e) =>
            e is OverflowException || e is InvalidOperationException || e is InvalidCastException;

        bool LostForTests()
        {
            if (DropIncomingForTests == null || !DropIncomingForTests()) return false;
            MessagesDroppedForTests++;
            return true;
        }

        // ------------------------------------------------------------------ misc

        /// <summary>
        /// Client: where loose body <paramref name="index"/> was at <paramref name="hostTime"/>
        /// according to the snapshots kept; false if that time is not between two of them.
        /// </summary>
        public bool TrySampleLooseBody(int index, double hostTime, out Vector3 position)
        {
            position = default;
            if (_worldTimeline == null || index < 0 || index >= _worldTimeline.BodyCount) return false;
            // The scratch arrays are free between two Updates.
            if (_worldTimeline.Sample(hostTime, _worldPositions, _worldRotations, out _) != PoseSampleResult.Interpolated) return false;
            position = _worldPositions[index];
            return true;
        }

        /// <summary>The character with this NetworkObjectId on this peer, or null.</summary>
        public NetCharacter FindCharacter(ulong networkObjectId) =>
            _byNetworkId.TryGetValue(networkObjectId, out var character) ? character : null;

        /// <summary>Host: the player character of a client, or null.</summary>
        public NetCharacter PlayerOf(ulong clientId) =>
            _playerByClient.TryGetValue(clientId, out var character) ? character : null;

        void Log(string message) =>
            Debug.Log(string.IsNullOrEmpty(Label) ? "[PhazelessNet] " + message : $"[PhazelessNet] {Label}: {message}");

        public static string Format(Vector3 v)
        {
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return v.x.ToString("F3", c) + "," + v.y.ToString("F3", c) + "," + v.z.ToString("F3", c);
        }
    }
}
