using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// Co-op for the dungeon: sits next to <see cref="DungeonBootstrap"/> and offers Host, Join
    /// and Disconnect (the debug panel, the methods below, or the command line, see
    /// <see cref="DungeonNetworkCli"/>). Until one of them is used the dungeon is the offline one.
    ///
    /// The host owns the run. Hosting starts the floor it is on afresh (same seed, same floor)
    /// with networked skeletons (NetCharacterKind.Skeleton, brains and path finding on the host
    /// only); its <see cref="DungeonRun"/> keeps the rules: rooms wake when any player walks in,
    /// doors open when their room is clear, any player on the open exit takes everybody down.
    /// Everything a client needs besides the characters and crates is in one reliable message,
    /// phz.dstate (seed, floor, parameters, doors, rooms, exit; see <see cref="NetProtocol"/>),
    /// sent to a client when it joins and to all whenever something changes.
    ///
    /// A client does not need the host's seed beforehand. Told it, the client builds the same
    /// floor from the generator (its own run follows the host's: no skeletons, no rules), checks
    /// the layout's signature against the host's and says so with phz.dready; the host puts a
    /// client whose signature differs out of the session, and sends a client the crates' poses
    /// only once it has built the floor they belong to. A new floor (the exit) is a new layout
    /// for everybody: the host's old skeletons and players are despawned, new players stand at
    /// the new start (as offline, made anew: full health), and every client builds the new floor
    /// when the state message for it arrives. A late joiner appears at the start of the floor
    /// the others are on: the first room is always clear and every door behind the others is
    /// open, so the way to them is safe, whereas next to them may be the middle of a fight.
    ///
    /// When the session ends (Disconnect, the host leaving, a failed Join) the peer is in a
    /// working offline dungeon again: the floor it was on, from its start (a client keeps the
    /// host's seed and floor), with its own offline player and skeletons.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DungeonNetwork : MonoBehaviour
    {
        /// <summary>The hello signature of a dungeon session: the mode and the generator's version (the layout itself is checked later).</summary>
        public static readonly uint WorldSignature = NetWorld.ComputeSignature(0x44554E47, DungeonGenerator.Version, 0f); // "DUNG"
        const int StateBytes = 41;
        const int ReadyBytes = 8;
        const int MaxFloor = 100000;

        [Tooltip("The dungeon. Empty: the DungeonBootstrap on this object, else any in the scene.")]
        public DungeonBootstrap Bootstrap;
        [Tooltip("Draw the Host / Join panel (IMGUI, debug).")]
        public bool ShowPanel = true;
        [Tooltip("Read -phazelessHost / -phazelessJoin and friends from the command line at start.")]
        public bool ReadCommandLine = true;
        [Tooltip("Prefix for this peer's log lines (to tell several in one process apart).")]
        public string Label = "";
        /// <summary>This peer's own player plays by itself (<see cref="DungeonAutopilot"/>) in a session.</summary>
        public bool UseAutopilot { get; set; }
        /// <summary>For tests: what drives this peer's own player in a session (overrides <see cref="UseAutopilot"/>).</summary>
        public System.Func<GameObject, bool, ICharacterIntentSource> LocalControl { get; set; }
        /// <summary>For tests: a client changes the parameters it was told before building (a generator that disagrees with the host's).</summary>
        internal System.Func<DungeonParameters, DungeonParameters> ClientParametersForTests;

        public NetSession Session { get; private set; }
        public NetSessionState State => Session != null ? Session.State : NetSessionState.Offline;
        public string LastError { get; private set; } = "";
        public int ReturnsToOffline { get; private set; }
        public DungeonRun Run => Bootstrap != null ? Bootstrap.Run : null;
        /// <summary>Floors this session has built (host) / the last one built from the host's state (client). 0: none yet.</summary>
        public uint Epoch { get; private set; }
        /// <summary>Client: the host's layout signature in its last state message.</summary>
        public uint HostSignature { get; private set; }
        /// <summary>Client: state messages applied; the last state applied.</summary>
        public int StatesApplied { get; private set; }
        public DungeonState LastState { get; private set; }
        /// <summary>Host: phz.dstate messages that came from a client (nobody but the host may send one): thrown away.</summary>
        public int ForgedStateMessages { get; private set; }
        /// <summary>Host: clients put out because they built a different floor. Messages that could not be read.</summary>
        public int SignatureRefusals { get; private set; }
        public int MalformedMessages { get; private set; }
        /// <summary>Host: the stamp the present floor began at (the last physics step before it was built).</summary>
        public uint FloorStartStamp => _floorStartStamp;
        /// <summary>The local player's body while online (the offline one is the bootstrap's).</summary>
        public GameObject LocalPlayerBody => Session != null && Session.LocalPlayer != null ? Session.LocalPlayer.Body : null;
        /// <summary>Host: the networked skeletons of the present floor.</summary>
        public IReadOnlyList<NetCharacter> Skeletons => _skeletons;

        /// <summary>The session's weapons and shields on the floor, as messages.</summary>
        public NetItems Items => _items ?? (_items = new NetItems(this));
        NetItems _items;

        readonly CoopPanel _panel = new CoopPanel();
        readonly List<NetCharacter> _skeletons = new List<NetCharacter>();
        readonly Dictionary<ulong, uint> _readyEpoch = new Dictionary<ulong, uint>();
        bool _online;
        uint _stateSeq, _lastSeqApplied;
        uint _floorStartStamp;
        bool _anyStateApplied;
        uint _clientBuiltEpoch;

        void Awake()
        {
            if (Bootstrap == null) Bootstrap = GetComponent<DungeonBootstrap>();
            if (Bootstrap == null) Bootstrap = FindAnyObjectByType<DungeonBootstrap>();
            HookRun();
        }

        /// <summary>Listen to the run (once). In Awake, and again before a session starts, in case the run came later.</summary>
        void HookRun()
        {
            var run = Run;
            if (run == null || _hookedRun == run) return;
            _hookedRun = run;
            run.FloorStarted += OnFloorStarted;
            run.FloorStarting += OnFloorStarting;
            run.StateChanged += OnRunStateChanged;
            run.PlayerOutOfBounds += OnPlayerOutOfBounds;
            run.ItemsMade += Items.Watch;
            if (run.Items != null) Items.Watch(run.Items);
        }

        /// <summary>Host: a new floor begins: what is spawned for it from now on (skeletons, then players) carries its epoch.</summary>
        void OnFloorStarting(DungeonRun run, int floor)
        {
            var session = Session;
            if (session == null || !session.IsHost) return;
            Epoch++;
            session.SpawnEpoch = Epoch;
        }

        /// <summary>Host: a player fell out of the dungeon: a new character at the floor's start, as on a new floor.</summary>
        void OnPlayerOutOfBounds(Phazeless.Combat.Health who)
        {
            var session = Session;
            if (session == null || !session.IsHost || who == null) return;
            var character = who.GetComponentInParent<NetCharacter>();
            if (character == null || character.Info.Kind != NetCharacterKind.Player) return;
            var fresh = session.RespawnPlayer(character.OwnerClientId);
            Log($"player of client id={character.OwnerClientId} fell out of the dungeon: back at the start net={(fresh != null ? fresh.NetworkObjectId : 0)}");
        }
        DungeonRun _hookedRun;

        void Start()
        {
            // The bootstrap went to the sandbox instead (-phazelessSandbox): nothing to do here.
            if (Bootstrap == null || !Bootstrap.enabled || Run == null) return;
            HookRun();
            if (ReadCommandLine && DungeonNetworkCli.HasOptions(System.Environment.GetCommandLineArgs()))
                gameObject.AddComponent<DungeonNetworkCli>();
        }

        void OnDestroy()
        {
            if (_hookedRun != null)
            {
                _hookedRun.FloorStarted -= OnFloorStarted;
                _hookedRun.FloorStarting -= OnFloorStarting;
                _hookedRun.StateChanged -= OnRunStateChanged;
                _hookedRun.PlayerOutOfBounds -= OnPlayerOutOfBounds;
                _hookedRun.ItemsMade -= Items.Watch;
            }
            if (Session != null)
            {
                Session.Started -= OnSessionStarted;
                Session.Stopped -= OnSessionStopped;
                Destroy(Session.gameObject);
                Session = null;
            }
        }

        public string StatusText => CoopPanel.StatusText(Session, LastError);

        // ------------------------------------------------------------------ starting and ending

        NetWorld BuildWorld()
        {
            var world = new NetWorld
            {
                Scene = gameObject.scene,
                LooseBodies = System.Array.Empty<Rigidbody>(),
                Signature = WorldSignature,
                Description = $"the dungeon (generator {DungeonGenerator.Version})",
                Camera = Bootstrap.FollowCamera,
                PlayerRespawnDelay = DungeonBootstrap.PlayerRespawnDelay,
            };
            world.WeaponKeys = CombatSettings.DungeonWeaponKeys;
            world.HostHolds = () => Bootstrap.Held;
            world.PlayersWear = hosts => hosts ? Bootstrap.Worn : default;
            world.MayStand = feet => Run != null && Run.Nav != null && Run.Nav.IsWalkableAt(new Vector2(feet.x, feet.z));
            SetSpawns(world);
            return world;
        }

        void SetSpawns(NetWorld world)
        {
            var layout = Run != null ? Run.Layout : null;
            if (layout == null) return;
            var spawns = new Vector3[layout.PlayerStarts.Count];
            for (int i = 0; i < spawns.Length; i++) spawns[i] = new Vector3(layout.PlayerStarts[i].x, 0f, layout.PlayerStarts[i].y);
            world.PlayerSpawns = spawns;
            var face = layout.PlayersFace;
            world.PlayerRotation = Quaternion.LookRotation(new Vector3(face.x, 0f, face.y));
        }

        NetSession NewSession()
        {
            if (Bootstrap == null || Run == null)
            {
                LastError = "There is no dungeon (DungeonBootstrap) to play in.";
                return null;
            }
            HookRun();
            var session = NetSession.Create(BuildWorld());
            if (session == null)
            {
                LastError = "The network prefab is missing from this build.";
                return null;
            }
            session.Label = Label;
            if (LocalControl != null) session.LocalControlFactory = LocalControl;
            else if (UseAutopilot) session.LocalControlFactory = Autopilot;
            session.Started += OnSessionStarted;
            session.Stopped += OnSessionStopped;
            session.CharacterSpawned += OnCharacterSpawned;
            session.CharacterDespawned += OnCharacterDespawned;
            return session;
        }

        ICharacterIntentSource Autopilot(GameObject body, bool applyLocally)
        {
            var pilot = body.AddComponent<DungeonAutopilot>();
            pilot.Run = Run;
            pilot.ApplyLocally = applyLocally;
            pilot.TakesItems = Bootstrap.CommandLine != null && Bootstrap.CommandLine.AutoTake;
            return pilot;
        }

        /// <summary>Start hosting: the present floor starts afresh with networked skeletons. False (see <see cref="LastError"/>) if that is not possible.</summary>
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
                Session = null; // nothing was touched: Started was not raised
                return false;
            }
            var messaging = session.Manager.CustomMessagingManager;
            messaging.RegisterNamedMessageHandler(NetProtocol.DungeonReadyMessage, OnReadyMessage);
            messaging.RegisterNamedMessageHandler(NetProtocol.DungeonStateMessage, OnForgedState);
            Items.Begin(session);
            session.ClientJoined += OnClientJoined;
            session.ClientLeft += OnClientLeft;
            session.WorldSnapshotFilter = id => _readyEpoch.TryGetValue(id, out uint e) && e == Epoch;
            return true;
        }

        /// <summary>Start joining a host. The dungeon stays offline until the host lets us in.</summary>
        public bool Join(string address, ushort port = NetProtocol.DefaultPort)
        {
            if (Session != null) return false;
            LastError = "";
            var session = NewSession();
            if (session == null) return false;
            Session = session;
            session.ShowWorld = false; // until the host's floor is built here
            session.ShownEpoch = 0;    // and none of its characters before that
            if (!session.StartClient(address, port))
            {
                LastError = session.LastError;
                Session = null;
                return false;
            }
            _clientBuiltEpoch = 0;
            _anyStateApplied = false;
            _lastSeqApplied = 0;
            session.Manager.CustomMessagingManager.RegisterNamedMessageHandler(NetProtocol.DungeonStateMessage, OnStateMessage);
            Items.Begin(session);
            return true;
        }

        public void Disconnect()
        {
            if (Session != null) Session.Shutdown();
        }

        void OnSessionStarted(NetSession session)
        {
            _online = true;
            Bootstrap.Online = true; // the offline player goes; the session's come
            var run = Run;
            if (session.IsHost)
            {
                Epoch = 0;
                _readyEpoch.Clear();
                run.FollowsHost = false;
                run.SkeletonFactory = SpawnSkeleton;
                run.SkeletonRemover = DespawnSkeleton;
                // The present floor afresh, with networked skeletons; OnFloorStarted sets the spawn
                // points before the session spawns the host's own player.
                if (!run.StartFloor(Mathf.Max(0, run.Floor)))
                {
                    LastError = "The dungeon could not be built.";
                    session.Shutdown();
                }
            }
            else if (_clientBuiltEpoch == 0)
            {
                // The offline floor (its skeletons, its crates) goes until the host says which to build.
                run.SkeletonFactory = null;
                run.SkeletonRemover = null;
                run.FollowsHost = true;
                run.ClearFloorNow();
            }
        }

        void OnSessionStopped(NetSession session, string reason)
        {
            session.Started -= OnSessionStarted;
            session.Stopped -= OnSessionStopped;
            session.ClientJoined -= OnClientJoined;
            session.ClientLeft -= OnClientLeft;
            session.CharacterSpawned -= OnCharacterSpawned;
            session.CharacterDespawned -= OnCharacterDespawned;
            Items.End();
            bool wasOnline = _online;
            _online = false;
            if (Session == session) Session = null;
            _skeletons.Clear();
            _readyEpoch.Clear();
            // A session this peer ended because of a failure of its own says so, not "asked to stop".
            LastError = _failure ?? reason;
            _failure = null;
            if (this == null || !gameObject.scene.isLoaded) return;
            var run = Run;
            if (run == null) return;
            run.SkeletonFactory = null;
            run.SkeletonRemover = null;
            Bootstrap.Online = false;
            if (!wasOnline && !run.FollowsHost && run.Layout != null) return; // a failed join: nothing was touched
            // Back to an offline dungeon: the floor this peer was on, from its start.
            run.FollowsHost = false;
            // The bootstrap puts its offline player at the start. Should that floor not be
            // buildable, another seed's first floor: never left with no floor and no player.
            if (!run.StartFloor(Mathf.Max(0, run.Floor)))
            {
                for (int k = 1; k <= 5; k++)
                {
                    run.Seed = unchecked(run.Seed + 7919 * k);
                    if (run.StartFloor(0)) break;
                }
            }
            ReturnsToOffline++;
            Epoch = 0;
            _clientBuiltEpoch = 0;
            Log($"offline again floor={run.Floor + 1} seed={run.Seed} signature={(run.Layout != null ? run.Layout.Signature.ToString("X8") : "none")}");
        }

        // ------------------------------------------------------------------ host

        NetCharacter SpawnSkeletonCharacter(Vector3 feet, Quaternion rotation, int number, EnemyKind kind, Loadout loadout, Outfit wears)
        {
            var info = new NetCharacterInfo { Kind = NetCharacterKind.Skeleton, Slot = (byte)Mathf.Clamp(number, 0, 255), Armed = true, Loadout = loadout, Enemy = kind, Worn = wears };
            return Session != null ? Session.SpawnCharacter(info, feet, rotation) : null;
        }

        SkeletonBrain SpawnSkeleton(RoomLayout room, int index, Vector3 feet, Quaternion rotation, int seed, EnemyKind kind)
        {
            var character = SpawnSkeletonCharacter(feet, rotation, _skeletons.Count, kind, Run.LoadoutFor(room.Index, kind, seed), Run.OutfitFor(room.Index, kind, seed));
            if (character == null || character.Brain == null) return null;
            character.name = $"Net {(kind == EnemyKind.Ghoul ? "Ghoul" : "Skeleton")} {room.Index}.{index + 1}";
            _skeletons.Add(character);
            return character.Brain;
        }

        void DespawnSkeleton(SkeletonBrain brain)
        {
            var character = brain != null ? brain.GetComponentInParent<NetCharacter>() : null;
            if (character == null) return;
            _skeletons.Remove(character);
            if (character.IsSpawned && Session != null && Session.IsHost && !Session.Manager.ShutdownInProgress)
                character.NetworkObject.Despawn(true);
        }

        void OnFloorStarted(DungeonRun run)
        {
            var session = Session;
            if (session == null) return;
            if (session.IsHost)
            {
                // The time of the last physics step: the old floor's last crate snapshot may carry
                // this very stamp, so a client takes only snapshots stamped after it.
                _floorStartStamp = NetProtocol.PackStamp(Time.fixedTimeAsDouble);
                SetSpawns(session.World);
                session.SetLooseBodies(run.World.Crates, Time.fixedTimeAsDouble);
                session.RespawnPlayers(); // none yet when hosting begins: the session spawns the host's next
                Log($"floor epoch={Epoch} floor={run.Floor + 1} seed={run.Layout.Seed} signature={run.Layout.Signature:X8} crates={run.World.Crates.Count} skeletons={_skeletons.Count}");
                Broadcast();
            }
        }

        void OnRunStateChanged(DungeonRun run)
        {
            if (Session != null && Session.IsHost) Broadcast();
        }

        void OnClientJoined(NetSession session, ulong clientId) => Send(clientId);

        void OnClientLeft(NetSession session, ulong clientId)
        {
            _readyEpoch.Remove(clientId);
            Items.DropWhatItHeld(clientId);
        }

        /// <summary>This peer's own player can reach for what lies about.</summary>
        void OnCharacterSpawned(NetCharacter character)
        {
            if (!character.IsLocalCharacter || character.Body == null) return;
            var hands = character.Body.AddComponent<ItemHands>();
            hands.Field = () => character.IsServer || character.HasPose ? Run.Items : null;
            if (!character.IsServer) hands.Send = Items.Ask;
        }

        void OnCharacterDespawned(NetCharacter character)
        {
            if (character.Info.Kind != NetCharacterKind.Player || character.SwordArm == null || !character.IsServer) return;
            // The host goes on with what it holds, on the next floor and offline again. (A client
            // goes back to what it had before it joined: what it held here stays here.)
            if (character.IsOwner)
            {
                Bootstrap.Held = character.SwordArm.Wanted;
                Bootstrap.Worn = character.Info.Worn;
            }
            else Items.Remember(character);
        }

        /// <summary>The clients that have built the floor being played.</summary>
        internal IEnumerable<ulong> ReadyClients()
        {
            if (Session == null) yield break;
            foreach (var id in Session.RemoteClients)
                if (_readyEpoch.TryGetValue(id, out uint e) && e == Epoch) yield return id;
        }
        internal uint BuiltEpoch => Session != null && Session.IsHost ? Epoch : _clientBuiltEpoch;

        void FixedUpdate() => Items.Step();

        void Broadcast()
        {
            var session = Session;
            if (session == null || !session.IsHost) return;
            foreach (var id in session.RemoteClients) Send(id);
        }

        void Send(ulong clientId)
        {
            var session = Session;
            var run = Run;
            if (session == null || !session.IsHost || run == null || run.Layout == null || session.Manager == null) return;
            var p = run.Parameters.Clamped(); // what the host's generator used
            var state = run.State;
            _stateSeq++;
            using (var writer = new FastBufferWriter(StateBytes, Allocator.Temp))
            {
                writer.WriteValueSafe(run.Layout.Signature);
                writer.WriteValueSafe(run.Seed);
                writer.WriteValueSafe(run.Floor);
                writer.WriteValueSafe((byte)p.RoomCount);
                writer.WriteValueSafe((byte)p.MinRoomSize);
                writer.WriteValueSafe((byte)p.MaxRoomSize);
                writer.WriteValueSafe((byte)(p.NoEnemies ? 1 : 0));
                writer.WriteValueSafe(_floorStartStamp);
                writer.WriteValueSafe(state.DoorsOpen);
                writer.WriteValueSafe(state.Awake);
                writer.WriteValueSafe(state.Cleared);
                writer.WriteValueSafe((byte)(state.ExitOpen ? 1 : 0));
                writer.WriteValueSafe(_stateSeq);
                writer.WriteValueSafe(Epoch);
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.DungeonStateMessage, clientId, writer, NetworkDelivery.ReliableSequenced);
            }
        }

        /// <summary>Host: a client has built a floor. One that built another than ours is put out.</summary>
        void OnReadyMessage(ulong sender, FastBufferReader reader)
        {
            var session = Session;
            if (session == null || !session.IsHost || sender == session.Manager.LocalClientId) return;
            if (reader.Length - reader.Position < ReadyBytes) { MalformedMessages++; return; }
            reader.ReadValueSafe(out uint epoch);
            reader.ReadValueSafe(out uint signature);
            if (epoch != Epoch) return; // about a floor that is no more
            uint ours = Run.Layout.Signature;
            if (signature != ours)
            {
                SignatureRefusals++;
                session.DisconnectClient(sender, $"Different dungeons: the host built floor {Run.Floor + 1} of seed {Run.Seed} with signature {ours:X8}, " +
                                                 $"this game built {signature:X8} from the same seed. Both sides must run the same build.");
                return;
            }
            // Logged once per client and floor: a client repeating its message does not fill the log.
            if (_readyEpoch.TryGetValue(sender, out uint known) && known == epoch) return;
            _readyEpoch[sender] = epoch;
            Items.SendAll(sender);
            Log($"client id={sender} built floor epoch={epoch} signature={signature:X8}");
        }

        /// <summary>Host: only the host sends the dungeon's state. Whatever a client sends under that name is counted and dropped.</summary>
        void OnForgedState(ulong sender, FastBufferReader reader)
        {
            ForgedStateMessages++;
            if (_forgers.Add(sender)) Log($"dropped a dungeon state message from client id={sender} (and will drop any more, unlogged)");
        }
        readonly HashSet<ulong> _forgers = new HashSet<ulong>();

        // ------------------------------------------------------------------ client

        /// <summary>For tests: a client handles each state message this many frames after it arrived (as if it had come late).</summary>
        internal int DelayStateFramesForTests;
        readonly List<(int Frame, ulong Sender, byte[] Bytes)> _delayedStates = new List<(int, ulong, byte[])>();
        bool _replaying;
        string _failure;

        void Update()
        {
            Items.Show();
            for (int i = 0; i < _delayedStates.Count; i++)
            {
                var d = _delayedStates[i];
                if (Time.frameCount < d.Frame) continue;
                _delayedStates.RemoveAt(i--);
                using (var reader = new FastBufferReader(d.Bytes, Allocator.Temp))
                {
                    _replaying = true;
                    try { OnStateMessage(d.Sender, reader); }
                    finally { _replaying = false; }
                }
            }
        }

        void OnStateMessage(ulong sender, FastBufferReader reader)
        {
            if (DelayStateFramesForTests > 0 && !_replaying)
            {
                var bytes = new byte[reader.Length - reader.Position];
                reader.ReadBytesSafe(ref bytes, bytes.Length);
                _delayedStates.Add((Time.frameCount + DelayStateFramesForTests, sender, bytes));
                return;
            }
            var session = Session;
            if (session == null || session.IsHost || session.Manager == null || sender != NetworkManager.ServerClientId) return;
            if (reader.Length - reader.Position < StateBytes) { MalformedMessages++; return; }
            reader.ReadValueSafe(out uint signature);
            reader.ReadValueSafe(out int seed);
            reader.ReadValueSafe(out int floor);
            reader.ReadValueSafe(out byte rooms);
            reader.ReadValueSafe(out byte minSize);
            reader.ReadValueSafe(out byte maxSize);
            reader.ReadValueSafe(out byte flags);
            reader.ReadValueSafe(out uint floorStart);
            var state = new DungeonState();
            reader.ReadValueSafe(out state.DoorsOpen);
            reader.ReadValueSafe(out state.Awake);
            reader.ReadValueSafe(out state.Cleared);
            reader.ReadValueSafe(out byte exit);
            state.ExitOpen = exit != 0;
            reader.ReadValueSafe(out uint seq);
            reader.ReadValueSafe(out uint epoch);
            if (floor < 0 || floor > MaxFloor || epoch == 0) { MalformedMessages++; return; }
            if (_anyStateApplied && unchecked((int)(seq - _lastSeqApplied)) <= 0) return; // an older one
            _anyStateApplied = true;
            _lastSeqApplied = seq;
            HostSignature = signature;

            var run = Run;
            bool newFloor = epoch != _clientBuiltEpoch;
            if (newFloor)
            {
                var p = new DungeonParameters { RoomCount = rooms, MinRoomSize = minSize, MaxRoomSize = maxSize, NoEnemies = (flags & 1) != 0 };
                if (ClientParametersForTests != null) p = ClientParametersForTests(p);
                p = p.Clamped(); // whatever a host sends, the generator works within its bounds
                int previousSeed = run.Seed;
                var previousParameters = run.Parameters;
                run.Seed = seed;
                run.Parameters = p;
                run.SkeletonFactory = null;
                run.SkeletonRemover = null;
                run.FollowsHost = true;
                session.ShowWorld = false;
                if (!run.StartFloor(floor))
                {
                    // What this peer had before, for the offline floor it goes back to.
                    run.Seed = previousSeed;
                    run.Parameters = previousParameters;
                    LastError = _failure = $"Could not build floor {floor + 1} of seed {seed}.";
                    session.Shutdown();
                    return;
                }
                _clientBuiltEpoch = epoch;
                Epoch = epoch;
                uint ours = run.Layout.Signature;
                if (ours != signature)
                    Debug.LogError($"[PhazelessNet] {Label}: built a different dungeon from the host's seed {seed}: signature {ours:X8}, the host's {signature:X8}. The host will refuse it.");
                // Snapshots of the old floor's crates still on their way are older than this.
                // Snapshots stamped at the floor's start or before are the old floor's.
                session.SetLooseBodies(run.World.Crates, floorStart * NetProtocol.StampUnit);
                session.ShownEpoch = epoch; // its characters may be shown now
                SendReady(epoch, ours);
                Log($"built floor epoch={epoch} floor={floor + 1} seed={run.Layout.Seed} signature={ours:X8} host={signature:X8} crates={run.World.Crates.Count}");
            }
            run.ApplyState(state, immediately: newFloor);
            LastState = state;
            StatesApplied++;
            session.ShowWorld = true;
        }

        void SendReady(uint epoch, uint signature)
        {
            var session = Session;
            if (session == null || session.Manager == null || !session.Manager.IsListening) return;
            using (var writer = new FastBufferWriter(ReadyBytes, Allocator.Temp))
            {
                writer.WriteValueSafe(epoch);
                writer.WriteValueSafe(signature);
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.DungeonReadyMessage, NetworkManager.ServerClientId, writer, NetworkDelivery.Reliable);
            }
        }

        void Log(string message) =>
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}",
                string.IsNullOrEmpty(Label) ? "[PhazelessNet] " + message : $"[PhazelessNet] {Label}: {message}");

        // ------------------------------------------------------------------ debug panel

        void OnGUI()
        {
            if (!ShowPanel) return;
            string error = LastError;
            var action = _panel.Draw(Session == null, "Co-op (debug)", StatusText, ref error, out ushort port);
            LastError = error;
            if (action == CoopPanelAction.Host) Host(port);
            else if (action == CoopPanelAction.Join) Join(_panel.Address, port);
            else if (action == CoopPanelAction.Disconnect) Disconnect();
        }
    }
}
