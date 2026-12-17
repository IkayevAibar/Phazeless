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
    /// The run (<see cref="RunRules"/>) is the host's too: who is down, who raises whom, the end and
    /// the numbers. Its rules run on the host as offline; the players count under their slots; a
    /// client is told the run in phz.run (when it joins, at once when the run ends or begins anew,
    /// and every <see cref="RunMessageEvery"/> seconds while a number or a raise changes) and asks
    /// for nothing but with its intents (the raise key). A new run (the host's end screen) is a new
    /// first floor for everybody, every player made anew with what it begins with
    /// (<see cref="NewRun"/>).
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
        const int StateBytes = 42;
        /// <summary>phz.run up to the count of raises going on (see NetProtocol): 11 bytes, then 10 per slot.</summary>
        const int RunBytes = 11 + 10 * RunRecord.Slots;
        /// <summary>Seconds between two phz.run messages while only numbers and raises change (a new phase goes at once).</summary>
        public const float RunMessageEvery = 0.1f;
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

        /// <summary>The session's rewards between rooms, as messages.</summary>
        public NetRewards Rewards => _rewards ?? (_rewards = new NetRewards(this));
        NetRewards _rewards;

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
            var screen = Bootstrap != null ? Bootstrap.GetComponent<RunScreen>() : null;
            if (screen != null) screen.WaitsForHost = () => Session != null && !Session.IsHost;
            var rules = Rules;
            if (rules != null)
            {
                rules.Changed += OnRulesChanged;
                rules.NewRunAsked += OnNewRunAsked;
                _hookedRules = rules;
            }
        }
        RunRules _hookedRules;
        public RunRules Rules => Bootstrap != null ? Bootstrap.Rules : null;
        /// <summary>Host: phz.run messages sent. Client: applied.</summary>
        public int RunMessages { get; private set; }
        /// <summary>Host: phz.run messages that came from a client (only the host may send one): thrown away.</summary>
        public int ForgedRunMessages { get; private set; }
        /// <summary>Host: runs begun in this session after the first (the end screen's button).</summary>
        public int NewRuns { get; private set; }
        bool _runDirty, _freshGear;
        float _lastRunSend = float.NegativeInfinity;
        RunPhase _lastPhaseSent;

        void OnRulesChanged(RunRules rules) => _runDirty = true;

        /// <summary>The slot a player's character counts under in the run (its player slot); 0 for anything else.</summary>
        static int SlotOfHealth(Phazeless.Combat.Health h)
        {
            var c = h != null ? h.GetComponentInParent<NetCharacter>() : null;
            return c != null && c.Info.Kind == NetCharacterKind.Player ? c.Info.Slot : 0;
        }

        /// <summary>The run is over and the host (or an end screen's button) asked for a new one: begin it, for everybody in the session.</summary>
        void OnNewRunAsked(RunRules rules)
        {
            if (Session == null || !Session.IsHost) return; // alone: the bootstrap's
            NewRun();
        }

        /// <summary>
        /// Host: a new run for the whole session. As alone, everything of the old one goes (the
        /// floor, what lay there, what anybody had found, the numbers); every player begins anew at
        /// the start of the first floor (or -phazelessStartFloor) with what it starts with, on a new
        /// seed unless the seed was given. Clients build the new floor from the state message as
        /// for any new floor.
        /// </summary>
        public bool NewRun()
        {
            var session = Session;
            if (session == null || !session.IsHost || Bootstrap == null || Run == null) return false;
            NewRuns++;
            Bootstrap.PrepareNewRun();
            _freshGear = true;
            try { Bootstrap.BeginRun(); }
            finally { _freshGear = false; }
            Log($"new run seed={Run.Seed} floor={Run.Floor + 1} run={Bootstrap.Runs}");
            return true;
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
            if (_hookedRules != null)
            {
                _hookedRules.Changed -= OnRulesChanged;
                _hookedRules.NewRunAsked -= OnNewRunAsked;
            }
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
                PlayerRespawnDelay = DungeonBootstrap.PlayerRespawnDelay, // none: one who is down is raised by a friend (RunRules)
                PlayerMaxHealth = Bootstrap.PlayerHealth,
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
            pilot.Careful = Bootstrap.CommandLine != null && Bootstrap.CommandLine.Careful;
            pilot.Rewards = Bootstrap.Rewards;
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
            messaging.RegisterNamedMessageHandler(NetProtocol.RunMessage, OnForgedRun);
            Items.Begin(session);
            Rewards.Begin(session);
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
            session.Manager.CustomMessagingManager.RegisterNamedMessageHandler(NetProtocol.RunMessage, OnRunMessage);
            Items.Begin(session);
            Rewards.Begin(session);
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
            Rewards.Started(session);
            var rules = Rules;
            if (rules != null)
            {
                rules.SlotOf = SlotOfHealth;
                rules.Coop = true;
                _runDirty = true;
            }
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
            Rewards.End(_mySlot);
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
            var rules = Rules;
            if (rules != null)
            {
                // Alone again: this peer's own numbers go on as the offline player's (slot 0).
                rules.KeepOnly(_mySlot);
                rules.SlotOf = _ => 0;
                rules.Coop = false;
            }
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

        NetCharacter SpawnSkeletonCharacter(Vector3 feet, Quaternion rotation, int number, EnemyKind kind, Loadout loadout, Outfit wears, EliteTrait elite = EliteTrait.None)
        {
            var info = new NetCharacterInfo { Kind = NetCharacterKind.Skeleton, Slot = (byte)Mathf.Clamp(number, 0, 255), Armed = true, Loadout = loadout, Enemy = kind, Worn = wears, Elite = (byte)elite };
            return Session != null ? Session.SpawnCharacter(info, feet, rotation) : null;
        }

        SkeletonBrain SpawnSkeleton(RoomLayout room, int index, Vector3 feet, Quaternion rotation, int seed, EnemyKind kind)
        {
            var character = SpawnSkeletonCharacter(feet, rotation, _skeletons.Count, kind, Run.LoadoutFor(room.Index, kind, seed), Run.OutfitFor(room.Index, kind, seed), Run.EliteFor(room.Index, index, kind));
            if (character == null || character.Brain == null) return null;
            character.name = $"Net {DungeonRun.EnemyObjectName(kind)} {room.Index}.{index + 1}";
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
                double began = Time.fixedTimeAsDouble;
                run.World.Clock = () => Time.timeAsDouble - began; // the hazards' cycles: the clock the clients are told
                SetSpawns(session.World);
                session.SetLooseBodies(run.World.Crates, Time.fixedTimeAsDouble);
                session.RespawnPlayers(_freshGear); // none yet when hosting begins: the session spawns the host's next
                Log($"floor epoch={Epoch} floor={run.Floor + 1} seed={run.Layout.Seed} signature={run.Layout.Signature:X8} crates={run.World.Crates.Count} skeletons={_skeletons.Count}");
                Broadcast();
            }
        }

        void OnRunStateChanged(DungeonRun run)
        {
            if (Session != null && Session.IsHost) Broadcast();
        }

        void OnClientJoined(NetSession session, ulong clientId)
        {
            Send(clientId);
            SendRun(clientId); // a late joiner: who is down, the end screen if the run is over
            Rewards.Send(clientId); // (nothing of the rooms cleared before it came)
        }

        void OnClientLeft(NetSession session, ulong clientId)
        {
            _readyEpoch.Remove(clientId);
            Items.DropWhatItHeld(clientId);
            Rewards.OnClientLeft(clientId);
        }

        /// <summary>This peer's own player can reach for what lies about.</summary>
        void OnCharacterSpawned(NetCharacter character)
        {
            // Host: a player's new body has its upgrades of the run.
            if (character.IsServer && character.Info.Kind == NetCharacterKind.Player) Rewards.OnPlayerSpawned(character);
            if (!character.IsLocalCharacter || character.Body == null) return;
            var hands = character.Body.AddComponent<ItemHands>();
            hands.Field = () => character.IsServer || character.HasPose ? Run.Items : null;
            if (!character.IsServer) hands.Send = Items.Ask;
        }

        void OnCharacterDespawned(NetCharacter character)
        {
            if (character.Info.Kind != NetCharacterKind.Player || character.SwordArm == null || !character.IsServer) return;
            // The host goes on with what it holds, on the next floor and offline again. (A client
            // goes back to what it had before it joined: what it held here stays here.) Not into a
            // new run: that begins with nothing found.
            if (_freshGear) return;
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

        // ------------------------------------------------------------------ the run: host -> clients

        /// <summary>Host: the run's state to every client, now.</summary>
        void BroadcastRun()
        {
            var session = Session;
            if (session == null || !session.IsHost) return;
            _runDirty = false;
            _lastRunSend = Time.unscaledTime;
            var rules = Rules;
            if (rules != null) _lastPhaseSent = rules.Phase;
            foreach (var id in session.RemoteClients) SendRun(id);
        }

        void SendRun(ulong clientId)
        {
            var session = Session;
            var rules = Rules;
            if (session == null || !session.IsHost || rules == null || session.Manager == null) return;
            var r = rules.Record;
            var raises = rules.Raises;
            int n = Mathf.Min(raises.Count, RunRecord.Slots);
            using (var writer = new FastBufferWriter(RunBytes + 1 + 3 * n, Allocator.Temp))
            {
                writer.WriteValueSafe((byte)r.Phase);
                writer.WriteValueSafe(r.Seed);
                writer.WriteValueSafe((byte)Mathf.Clamp(r.Floors, 0, 255));
                writer.WriteValueSafe((byte)Mathf.Clamp(r.FloorReached, 0, 255));
                writer.WriteValueSafe(r.Seconds);
                for (int s = 0; s < RunRecord.Slots; s++)
                {
                    var p = r.Players[s];
                    writer.WriteValueSafe((byte)(p.Present ? 1 : 0));
                    writer.WriteValueSafe((ushort)Mathf.Clamp(p.Kills, 0, ushort.MaxValue));
                    writer.WriteValueSafe((ushort)Mathf.Clamp(p.Raises, 0, ushort.MaxValue));
                    writer.WriteValueSafe((ushort)Mathf.Clamp(p.Downs, 0, ushort.MaxValue));
                    writer.WriteValueSafe((byte)p.Cause);
                    writer.WriteValueSafe((byte)p.KillerKind);
                    writer.WriteValueSafe((byte)(p.KillerSlot < 0 ? 255 : p.KillerSlot));
                }
                writer.WriteValueSafe((byte)n);
                for (int i = 0; i < n; i++)
                {
                    writer.WriteValueSafe((byte)raises[i].DownSlot);
                    writer.WriteValueSafe((byte)raises[i].RaiserSlot);
                    writer.WriteValueSafe((byte)Mathf.RoundToInt(Mathf.Clamp01(raises[i].Progress) * 255f));
                }
                session.Manager.CustomMessagingManager.SendNamedMessage(NetProtocol.RunMessage, clientId, writer, NetworkDelivery.ReliableSequenced);
                RunMessages++;
            }
        }

        /// <summary>Host: only the host says how the run goes. Whatever a client sends under that name is counted and dropped.</summary>
        void OnForgedRun(ulong sender, FastBufferReader reader)
        {
            ForgedRunMessages++;
            if (_runForgers.Add(sender)) Log($"dropped a run message from client id={sender} (and will drop any more, unlogged)");
        }
        readonly HashSet<ulong> _runForgers = new HashSet<ulong>();

        readonly RunRecord _told = new RunRecord();
        readonly List<RaiseShown> _toldRaises = new List<RaiseShown>();
        int _mySlot;
        RunPhase _lastPhaseTold;

        /// <summary>Client: the host's word on the run.</summary>
        void OnRunMessage(ulong sender, FastBufferReader reader)
        {
            var session = Session;
            if (session == null || session.IsHost || session.Manager == null || sender != NetworkManager.ServerClientId) return;
            if (reader.Length - reader.Position < RunBytes + 1) { MalformedMessages++; return; }
            reader.ReadValueSafe(out byte phase);
            reader.ReadValueSafe(out int seed);
            reader.ReadValueSafe(out byte floors);
            reader.ReadValueSafe(out byte reached);
            reader.ReadValueSafe(out float seconds);
            if (phase > (byte)RunPhase.Lost || !(seconds >= 0f && seconds < 1e7f)) { MalformedMessages++; return; }
            _told.Phase = (RunPhase)phase;
            _told.Seed = seed;
            _told.Floors = floors;
            _told.FloorReached = reached;
            _told.Seconds = seconds;
            for (int s = 0; s < RunRecord.Slots; s++)
            {
                reader.ReadValueSafe(out byte present);
                reader.ReadValueSafe(out ushort kills);
                reader.ReadValueSafe(out ushort raises);
                reader.ReadValueSafe(out ushort downs);
                reader.ReadValueSafe(out byte cause);
                reader.ReadValueSafe(out byte killer);
                reader.ReadValueSafe(out byte killerSlot);
                _told.Players[s] = new PlayerRunStats
                {
                    Present = present != 0, Kills = kills, Raises = raises, Downs = downs,
                    Cause = cause <= (byte)DownCause.Other ? (DownCause)cause : DownCause.Other,
                    KillerKind = (Phazeless.AI.EnemyKind)killer, KillerSlot = killerSlot < RunRecord.Slots ? killerSlot : -1,
                };
            }
            reader.ReadValueSafe(out byte n);
            if (n > RunRecord.Slots || reader.Length - reader.Position < 3 * n) { MalformedMessages++; return; }
            _toldRaises.Clear();
            for (int i = 0; i < n; i++)
            {
                reader.ReadValueSafe(out byte down);
                reader.ReadValueSafe(out byte by);
                reader.ReadValueSafe(out byte progress);
                if (down >= RunRecord.Slots || by >= RunRecord.Slots) continue;
                _toldRaises.Add(new RaiseShown { DownSlot = down, RaiserSlot = by, Progress = progress / 255f });
            }
            RunMessages++;
            var local = session.LocalPlayer;
            if (local != null) _mySlot = local.Info.Slot;
            if (RunMessages == 1 || _told.Phase != _lastPhaseTold)
                Log($"run told phase={_told.Phase.ToString().ToLowerInvariant()} seed={_told.Seed} floor={_told.FloorReached} of={_told.Floors} seconds={_told.Seconds:F1}");
            _lastPhaseTold = _told.Phase;
            Rules?.ApplyShown(_told, _toldRaises);
        }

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
                // flags: 1 no enemies; 2 and 4 the run's difficulty (protocol 14)
                writer.WriteValueSafe((byte)((p.NoEnemies ? 1 : 0) | ((int)run.Level & 3) << 1));
                writer.WriteValueSafe((byte)p.Floors);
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
            Rewards.Send(sender);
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
            var s = Session;
            if (s != null && s.IsHost && Rules != null)
            {
                if (s.LocalPlayer != null) _mySlot = s.LocalPlayer.Info.Slot;
                if (_runDirty && (Time.unscaledTime - _lastRunSend >= RunMessageEvery || Rules.Phase != _lastPhaseSent)) BroadcastRun();
            }
            else if (s != null && s.LocalPlayer != null) _mySlot = s.LocalPlayer.Info.Slot;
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
            reader.ReadValueSafe(out byte floors);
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
                var p = new DungeonParameters { RoomCount = rooms, MinRoomSize = minSize, MaxRoomSize = maxSize, NoEnemies = (flags & 1) != 0, Floors = floors };
                run.Level = (Difficulty)Mathf.Min(2, (flags >> 1) & 3); // the host's (protocol 14)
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
                // The hazards' cycles on the host's clock, as far behind as the world is shown.
                double hostBegan = floorStart * NetProtocol.StampUnit;
                var clockOf = session;
                run.World.Clock = () => clockOf != null && clockOf.Clock.HasSync ? clockOf.Clock.HostTime(Time.timeAsDouble) - NetProtocol.InterpolationDelay - hostBegan : 0.0;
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
