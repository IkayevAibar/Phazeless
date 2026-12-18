using System;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Phazeless.Net
{
    public enum NetCharacterKind : byte
    {
        /// <summary>Driven by the client that owns it (the host's own included).</summary>
        Player = 0,
        /// <summary>The sandbox training dummy: stands there, owned by the host.</summary>
        Dummy = 1,
        /// <summary>An enemy with a sword, owned by the host and driven there by <see cref="SkeletonBrain"/>.</summary>
        Skeleton = 2,
    }

    /// <summary>What every peer needs to build a character's body. Set once by the host, before the spawn.</summary>
    public struct NetCharacterInfo : INetworkSerializable, IEquatable<NetCharacterInfo>
    {
        public NetCharacterKind Kind;
        /// <summary>Player slot 0..3 (decides the clothes colour); a skeleton's number; 0 for the dummy.</summary>
        public byte Slot;
        /// <summary>Has a sword in the right hand.</summary>
        public bool Armed;
        /// <summary>What it holds, if armed. The host changes it when the character takes something else in hand.</summary>
        public Loadout Loadout;
        /// <summary>Which kind of enemy, if it is one (Kind Skeleton means any of them).</summary>
        public EnemyKind Enemy;
        /// <summary>It has let go of that (a dead skeleton in the dungeon): nothing is seen in its hands.</summary>
        public bool EmptyHanded;
        /// <summary>What it wears. Like the rest the host's word: there is nothing a client could send to change it.</summary>
        public Outfit Worn;
        /// <summary>
        /// The dungeon: which floor (the session's count of floors built) this character belongs
        /// to, set by the host when it spawns it. A client does not show a character of a floor
        /// it has not built yet (NetSession.ShownEpoch). 0 in the sandbox.
        /// </summary>
        public uint Epoch;
        /// <summary>An enemy's elite trait (AI.EliteTrait; 0: none): its look and the name over its bar (protocol 14).</summary>
        public byte Elite;
        /// <summary>A player's stance (protocol 16): every peer shows it.</summary>
        public Stance Stance;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Kind);
            serializer.SerializeValue(ref Slot);
            serializer.SerializeValue(ref Armed);
            serializer.SerializeValue(ref Loadout);
            serializer.SerializeValue(ref Enemy);
            serializer.SerializeValue(ref EmptyHanded);
            serializer.SerializeValue(ref Worn.Code);
            serializer.SerializeValue(ref Epoch);
            serializer.SerializeValue(ref Elite);
            serializer.SerializeValue(ref Stance);
        }

        public bool Equals(NetCharacterInfo other) => Kind == other.Kind && Slot == other.Slot && Armed == other.Armed && Loadout == other.Loadout && Enemy == other.Enemy && EmptyHanded == other.EmptyHanded && Worn == other.Worn && Epoch == other.Epoch && Elite == other.Elite && Stance == other.Stance;
        public override bool Equals(object obj) => obj is NetCharacterInfo other && Equals(other);
        public override int GetHashCode() => ((int)Kind << 16) ^ ((int)Loadout << 12) ^ (Slot << 1) ^ (Armed ? 1 : 0);
    }

    /// <summary>Health as the host has it, for the clients' copies.</summary>
    public struct NetHealthState : INetworkSerializable, IEquatable<NetHealthState>
    {
        /// <summary>Health.Wounds.</summary>
        public float Current;
        public float Max;
        public bool Dead;
        /// <summary>Health.Daze; below 0 if the host's character has one pool only (the FreeAim combat mode).</summary>
        public float Daze;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Current);
            serializer.SerializeValue(ref Max);
            serializer.SerializeValue(ref Dead);
            serializer.SerializeValue(ref Daze);
        }

        public bool Equals(NetHealthState other) => Current == other.Current && Max == other.Max && Dead == other.Dead && Daze == other.Daze;
        public override bool Equals(object obj) => obj is NetHealthState other && Equals(other);
        public override int GetHashCode() => Current.GetHashCode() ^ (Max.GetHashCode() << 1) ^ (Daze.GetHashCode() << 2) ^ (Dead ? 1 : 0);
    }

    /// <summary>
    /// One networked character: a player, the training dummy, a skeleton. The prefab
    /// (Resources/Net/NetCharacter, made by the editor's NetPrefabGenerator) is only this
    /// component and a NetworkObject; the body is built from code when the object spawns, as
    /// a child, in the scene of the session's world.
    ///
    ///  - On the host the body is the real thing: ActiveRagdoll, gait, Health, sword, exactly
    ///    the components an offline character has. The host's own player is driven by
    ///    PlayerController as offline; another player's body is driven here, once per frame,
    ///    from the intent packets its owner sends (<see cref="ReceiveIntent"/>). A skeleton
    ///    has its <see cref="SkeletonBrain"/>, as offline, and only here: nothing about what it
    ///    decides goes over the wire, clients see what its body does.
    ///  - On a client the body is a puppet (ActiveRagdoll.SetPuppet): nothing simulates, hits
    ///    nothing, damages nothing. It is posed every frame from the host's snapshots
    ///    (<see cref="ReadPose"/>, <see cref="ApplyPose"/>) and its Health is a replica of the
    ///    host's. The client that owns it captures input for it and sends the intent.
    /// </summary>
    [DisallowMultipleComponent]
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // s_spawnInfo only holds a value for the length of one call
    public class NetCharacter : NetworkBehaviour
    {
        /// <summary>Path of the generated prefab under a Resources folder.</summary>
        public const string ResourcePath = "Net/NetCharacter";

        /// <summary>Clothes per player slot; slot 0 (the host) keeps the offline look.</summary>
        public static readonly Color[] PlayerColors =
        {
            new Color(0.35f, 0.28f, 0.22f),
            new Color(0.20f, 0.33f, 0.58f),
            new Color(0.22f, 0.47f, 0.26f),
            new Color(0.72f, 0.56f, 0.16f),
        };
        public static readonly Color DummyColor = new Color(0.55f, 0.18f, 0.16f);

        const int IntentBytes = 32;

        NetworkVariable<NetCharacterInfo> _info = new NetworkVariable<NetCharacterInfo>();
        readonly NetworkVariable<NetHealthState> _health = new NetworkVariable<NetHealthState>();

        // Set by Spawn around NetworkObject.InstantiateAndSpawn, which gives no other chance to
        // configure the instance before its spawn message is written; picked up in Awake.
        static NetCharacterInfo? s_spawnInfo;

        public NetSession Session { get; private set; }
        public NetCharacterInfo Info => _info.Value;
        /// <summary>Root of the body (child of this object); null until spawned.</summary>
        public GameObject Body { get; private set; }
        public ActiveRagdoll Ragdoll { get; private set; }
        public Health Health { get; private set; }
        public SwordArmController SwordArm { get; private set; }
        public CharacterIntentDriver Driver { get; private set; }
        public PlayerController Controller { get; private set; }
        public ScriptedIntentBot Bot { get; private set; }
        /// <summary>What drives this peer's own player when the session's LocalControlFactory made it (the dungeon autopilot).</summary>
        public ICharacterIntentSource CustomControl { get; private set; }
        /// <summary>Host: what drives a skeleton; null for other kinds and on clients.</summary>
        public SkeletonBrain Brain { get; private set; }

        /// <summary>Owning client: what it asks the host for, if not <see cref="Loadouts.Choice"/> (tests with several peers in one process).</summary>
        public Loadout? WantedLoadout { get; set; }

        /// <summary>The side a character of this kind is on. Every peer knows it from the kind: it does not travel separately.</summary>
        public static Faction FactionOf(NetCharacterKind kind)
        {
            switch (kind)
            {
                case NetCharacterKind.Player: return Faction.Players;
                case NetCharacterKind.Skeleton: return Faction.Undead;
                default: return Faction.Neutral;
            }
        }

        /// <summary>True on the peer whose player this is.</summary>
        public bool IsLocalCharacter => IsSpawned && IsOwner && Info.Kind == NetCharacterKind.Player;
        /// <summary>Client: a snapshot has been shown (the body is hidden until then).</summary>
        public bool HasPose { get; private set; }

        // Statistics, for logs and tests.
        public int PosesReceived { get; private set; }
        public int PosesDropped { get; private set; }
        /// <summary>Client: frames in which no snapshot newer than the shown time had arrived.</summary>
        public int StarvedFrames { get; private set; }
        public int IntentsSent { get; private set; }
        public int IntentsReceived { get; private set; }
        public int IntentsDropped { get; private set; }
        /// <summary>Owning client: all the swing movement sent so far, in aim units.</summary>
        public Vector2 SwingSent => new Vector2((float)_sentSwingX, (float)_sentSwingY);
        /// <summary>Host: all the swing movement taken from the owner's packets so far, in aim units.</summary>
        public Vector2 SwingReceived { get; private set; }
        /// <summary>Host: true while intent packets of the owner keep arriving.</summary>
        public bool IntentLive => _intentAny && Time.timeAsDouble - _lastIntentTime <= NetProtocol.IntentTimeout;
        /// <summary>Host: the held part of the last intent received from the owner.</summary>
        public CharacterIntent LastReceivedIntent => _held;

        Rigidbody[] _bodies; // bones in BodyPartId order, then the sword
        Renderer[] _renderers;

        // Client: snapshots of this character.
        PoseTimeline _timeline;
        Vector3[] _posePositions;
        Quaternion[] _poseRotations;

        // Owning client: what has been sent so far.
        double _nextIntentSend;
        ushort _sendSeq;
        double _sentSwingX, _sentSwingY;
        byte _sentLimpCount, _sentShoveCount, _sentKickCount, _sentStanceCount;

        // Host: what has been received from the owner.
        bool _intentAny;
        ushort _lastSeq;
        double _lastIntentTime = double.NegativeInfinity;
        int _lastSwingX, _lastSwingY;
        byte _lastLimpCount, _lastShoveCount, _lastKickCount, _lastStanceCount;
        CharacterIntent _held;
        Vector2 _pendingSwing;
        bool _pendingToggleLimp, _pendingShove, _pendingKick, _pendingStance;
        bool _wantKnown; // the owner has said what it starts with
        byte _lastWant;  // the loadout byte of its last packet
        bool _carryingSwing; // Attack is held on for swing that came with its release (see ApplyRemoteIntent)
        double _carryFixedTime;

        /// <summary>
        /// The running counters of a player's intent stream, on either end: when a player's
        /// character is made anew (the dungeon's next floor) the new one takes them over, so the
        /// stream goes on as if nothing had happened. Without that the new character on the host
        /// would count from zero while packets of the old one are still on their way: one of
        /// those would make every packet of the new one look old, for as long as the old one lived.
        /// </summary>
        internal struct IntentCounters
        {
            public ushort SendSeq;
            public double SentSwingX, SentSwingY;
            public byte SentLimp, SentShove, SentKick, SentStance;
            public bool Any;
            public ushort LastSeq;
            public double LastTime;
            public int LastSwingX, LastSwingY;
            public byte LastLimp, LastShove, LastKick, LastStance;
            public bool WantKnown;
            public byte LastWant;
        }

        internal IntentCounters SaveIntentCounters() => new IntentCounters
        {
            SendSeq = _sendSeq, SentSwingX = _sentSwingX, SentSwingY = _sentSwingY, SentLimp = _sentLimpCount, SentShove = _sentShoveCount, SentKick = _sentKickCount, SentStance = _sentStanceCount,
            Any = _intentAny, LastSeq = _lastSeq, LastTime = _lastIntentTime, LastSwingX = _lastSwingX, LastSwingY = _lastSwingY,
            LastLimp = _lastLimpCount, LastShove = _lastShoveCount, LastKick = _lastKickCount, LastStance = _lastStanceCount, WantKnown = _wantKnown, LastWant = _lastWant,
        };

        internal void RestoreIntentCounters(in IntentCounters c)
        {
            _sendSeq = c.SendSeq;
            _sentSwingX = c.SentSwingX;
            _sentSwingY = c.SentSwingY;
            _sentLimpCount = c.SentLimp;
            _sentShoveCount = c.SentShove;
            _sentKickCount = c.SentKick;
            _sentStanceCount = c.SentStance;
            _intentAny = c.Any;
            _lastSeq = c.LastSeq;
            _lastIntentTime = c.LastTime;
            _lastSwingX = c.LastSwingX;
            _lastSwingY = c.LastSwingY;
            _lastLimpCount = c.LastLimp;
            _lastShoveCount = c.LastShove;
            _lastKickCount = c.LastKick;
            _lastStanceCount = c.LastStance;
            _wantKnown = c.WantKnown;
            _lastWant = c.LastWant;
        }

        void Awake()
        {
            // A new variable that starts with the value: writing to one before the spawn is a warning in Netcode.
            if (s_spawnInfo.HasValue) _info = new NetworkVariable<NetCharacterInfo>(s_spawnInfo.Value);
        }

        /// <summary>
        /// Host: instantiate the prefab and spawn it for everyone. The body exists when this
        /// returns (OnNetworkSpawn runs inside).
        /// </summary>
        internal static NetCharacter Spawn(NetworkManager manager, GameObject prefab, NetCharacterInfo info,
            ulong ownerClientId, bool isPlayerObject, Vector3 position, Quaternion rotation)
        {
            info.Loadout = Loadouts.InMode(info.Loadout, CombatSettings.CurrentMode); // the host's mode is the session's
            s_spawnInfo = info;
            try
            {
                var networkObject = NetworkObject.InstantiateAndSpawn(prefab, manager, ownerClientId,
                    destroyWithScene: false, isPlayerObject: isPlayerObject, forceOverride: false, position: position, rotation: rotation);
                return networkObject != null ? networkObject.GetComponent<NetCharacter>() : null;
            }
            finally
            {
                s_spawnInfo = null;
            }
        }

        public override void OnNetworkSpawn()
        {
            Session = NetSession.Find(NetworkManager);
            if (Session == null)
            {
                Debug.LogError("[PhazelessNet] A NetCharacter spawned under a NetworkManager that has no NetSession.", this);
                return;
            }
            // First: a client that sees its first character is online (the offline characters go).
            Session.OnCharacterSpawning(this);

            var world = Session.World;
            if (world.Scene.IsValid() && gameObject.scene != world.Scene)
                SceneManager.MoveGameObjectToScene(gameObject, world.Scene);

            var info = _info.Value;
            name = info.Kind == NetCharacterKind.Player ? $"Net Player {info.Slot} (client {OwnerClientId})" : $"Net {info.Kind}";
            BuildBody(info);
            if (IsServer)
            {
                EnemyCues.Raised += OnHostCue;
                PerkCues.Happened += OnHostPerkCue;
            }
            Session.OnCharacterSpawned(this);
        }

        public override void OnNetworkDespawn()
        {
            _health.OnValueChanged -= OnHealthChanged;
            _info.OnValueChanged -= OnInfoChanged;
            EnemyCues.Raised -= OnHostCue;
            PerkCues.Happened -= OnHostPerkCue;
            if (SwordArm != null)
            {
                SwordArm.Rearmed -= OnHostRearmed;
                SwordArm.HandsEmptied -= OnHostRearmed;
            }
            if (Health != null) Health.Damaged -= OnHostDamaged;
            if (Armour != null) Armour.Changed -= OnHostDressed;
            HearClashesOf(null);
            if (Session != null) Session.OnCharacterDespawned(this);
            // Netcode destroys the object next, but Destroy only acts at the end of the frame, and
            // the session no longer lists this character. The body leaves the physics world now:
            // the place it stands on may be wanted in this very frame (the offline player that
            // comes back when the session ends, the players of a session started right after).
            if (Body != null) Body.SetActive(false);
        }

        void BuildBody(NetCharacterInfo info)
        {
            var world = Session.World;
            // Inactive while the ragdoll is added, so that its colour is set before its Awake builds the bones.
            Body = new GameObject("Body");
            Body.SetActive(false);
            Body.transform.SetParent(transform, false);
            Ragdoll = Body.AddComponent<ActiveRagdoll>();
            if (info.Kind == NetCharacterKind.Skeleton) Enemies.ApplyLook(Ragdoll, info.Enemy, info.Elite != 0 ? Elites.Tint(info.Enemy) : (Color?)null);
            else Ragdoll.ClothesColor = info.Kind == NetCharacterKind.Player
                ? PlayerColors[Mathf.Clamp(info.Slot, 0, PlayerColors.Length - 1)]
                : DummyColor;
            Body.SetActive(true);
            if (info.Kind == NetCharacterKind.Skeleton)
            {
                Enemies.Adorn(Ragdoll, info.Enemy);
                Elites.Mark(Ragdoll, info.Enemy, (EliteTrait)Mathf.Min(info.Elite, (byte)EliteTrait.Rallying));
            }

            bool localPlayer = info.Kind == NetCharacterKind.Player && IsOwner;
            if (IsServer)
            {
                // The real thing, with the components an offline character has, in the same order.
                Body.AddComponent<ProceduralGait>();
                Health = Body.AddComponent<Health>();
                Health.Faction = FactionOf(info.Kind);
                if (info.Armed)
                {
                    SwordArm = Body.AddComponent<SwordArmController>();
                    SwordArm.Equip(info.Loadout);
                    SwordArm.EnsureInitialized(); // builds the weapon now
                    SwordArm.Rearmed += OnHostRearmed;
                    SwordArm.HandsEmptied += OnHostRearmed;
                }
                if (info.Kind == NetCharacterKind.Player)
                {
                    Driver = Body.AddComponent<CharacterIntentDriver>();
                    Health.RespawnDelay = Mathf.Max(0f, world.PlayerRespawnDelay);
                    if (world.PlayerMaxHealth > 0f) Health.MaxHealth = world.PlayerMaxHealth;
                }
                else if (info.Kind == NetCharacterKind.Skeleton)
                {
                    // As SkeletonBuilder.Build makes an offline one. Whoever spawned it sets its
                    // health, respawn delay and seed (SandboxNetwork).
                    Brain = Enemies.Animate(Body, info.Enemy);
                    Driver = Body.GetComponent<CharacterIntentDriver>();
                    Brain.Seed = info.Slot + 1;
                }
                Armour = Combat.Armour.On(Body);
                Armour.Wear(info.Worn);
                Armour.Changed += OnHostDressed;
                if (Armour.Worn != info.Worn) OnHostDressed(); // (no armour in this game)
                Health.Damaged += OnHostDamaged;
                PushHealth();
            }
            else
            {
                Health = Body.AddComponent<Health>();
                Health.Faction = FactionOf(info.Kind);
                if (info.Armed)
                {
                    // Only for the weapon it builds; a puppet's arm is not driven.
                    SwordArm = Body.AddComponent<SwordArmController>();
                    SwordArm.Equip(info.Loadout, asTold: true);
                    SwordArm.EnsureInitialized();
                    SwordArm.enabled = false;
                    if (SwordArm.Sword != null) SwordArm.Sword.AppliesDamage = false;
                    if (info.EmptyHanded) SwordArm.LetGo();
                }
                Armour = Combat.Armour.On(Body);
                Armour.Wear(info.Worn, asTold: true);
                Ragdoll.SetPuppet(true);
                OnHealthChanged(default, _health.Value);
                _health.OnValueChanged += OnHealthChanged;
                _info.OnValueChanged += OnInfoChanged;
            }

            ListBodies();

            if (!IsServer)
            {
                _timeline = new PoseTimeline(_bodies.Length);
                _posePositions = new Vector3[_bodies.Length];
                _poseRotations = new Quaternion[_bodies.Length];
                // Not shown in the build pose at the spawn point: hidden until the first snapshot,
                // and until then nothing treats it as being there. A disabled Health gets no bar
                // from the debug HUD (it still follows the host's values), and this peer's own
                // character gets its controls and the camera only when it can be seen (ApplyPose).
                _renderers = Body.GetComponentsInChildren<Renderer>();
                SetVisible(false);
                Health.enabled = false;
            }
            else if (localPlayer)
            {
                AttachLocalControl();
            }
        }

        void ListBodies()
        {
            var sword = SwordArm != null ? SwordArm.Sword : null;
            int bones = Ragdoll.Parts.Length;
            if (IsServer) HearClashesOf(sword);
            _bodies = new Rigidbody[bones + (sword != null ? 1 : 0)];
            for (int i = 0; i < bones; i++) _bodies[i] = Ragdoll.Parts[i].Body;
            if (sword != null) _bodies[bones] = sword.Body;
        }

        /// <summary>Host: the character has taken something else in hand; every peer is told.</summary>
        void OnHostRearmed()
        {
            ListBodies();
            if (!IsSpawned) return;
            var info = _info.Value;
            info.Loadout = SwordArm.Loadout;
            info.EmptyHanded = SwordArm.EmptyHanded;
            _info.Value = info;
        }

        /// <summary>Client: what the host's character holds has changed. (As many bodies as before: the snapshots go on.)</summary>
        void OnInfoChanged(NetCharacterInfo previous, NetCharacterInfo current)
        {
            // The body is shown a little in the past: what it wears changes when that moment is on the screen.
            if (previous.Worn != current.Worn) _dressAt = Time.timeAsDouble + NetProtocol.InterpolationDelay;
            if (SwordArm == null || Body == null) return;
            SwordArm.Stance = current.Stance; // (shown: the light at the blade, the word under the bar)
            // The body is shown a little in the past: its hands open when that moment is on the screen.
            _handsOpenAt = current.EmptyHanded && !SwordArm.EmptyHanded ? Time.timeAsDouble + NetProtocol.InterpolationDelay : double.PositiveInfinity;
            bool takesUpAgain = SwordArm.EmptyHanded && !current.EmptyHanded;
            if (SwordArm.Loadout == current.Loadout && !takesUpAgain) return;
            if (SwordArm.Loadout == current.Loadout) SwordArm.TakeUpAgain();
            else SwordArm.Equip(current.Loadout, asTold: true);
            SwordArm.Sword.AppliesDamage = false;
            ListBodies();
            _renderers = Body.GetComponentsInChildren<Renderer>();
            if (!HasPose) SetVisible(false);
        }

        double _handsOpenAt = double.PositiveInfinity, _dressAt = double.PositiveInfinity;

        /// <summary>What this character wears, on every peer.</summary>
        public Armour Armour { get; private set; }

        /// <summary>Host: the stance it fights in, for every peer to see.</summary>
        void PushStance()
        {
            if (SwordArm == null || _info.Value.Stance == SwordArm.Stance) return;
            var info = _info.Value;
            info.Stance = SwordArm.Stance;
            _info.Value = info;
        }

        /// <summary>Host: it has put something on or lost it; every peer is told.</summary>
        void OnHostDressed()
        {
            if (!IsSpawned) return;
            var info = _info.Value;
            info.Worn = Armour.Worn;
            _info.Value = info;
        }

        void ShowWorn()
        {
            if (Time.timeAsDouble < _dressAt) return;
            _dressAt = double.PositiveInfinity;
            Armour.Wear(Info.Worn, asTold: true);
            _renderers = Body.GetComponentsInChildren<Renderer>();
            SetVisible(HasPose);
        }

        /// <summary>Input for the character this peer owns: the devices, or the session's bot script.</summary>
        void AttachLocalControl()
        {
            // The host applies its own player's intent directly, as offline; a client only captures.
            bool applyLocally = IsServer;
            if (Session.LocalControlFactory != null) CustomControl = Session.LocalControlFactory(Body, applyLocally);
            if (CustomControl == null && Session.LocalBot.HasValue)
            {
                Bot = Body.AddComponent<ScriptedIntentBot>();
                Bot.Script = Session.LocalBot.Value;
                Bot.ApplyLocally = applyLocally;
            }
            else if (CustomControl == null)
            {
                Controller = Body.AddComponent<PlayerController>(); // brings a CharacterIntentDriver if there is none
                Controller.ApplyLocally = applyLocally;
                Controller.WeaponKeys = Session.World.WeaponKeys;
            }
            if (Driver == null) Driver = Body.GetComponent<CharacterIntentDriver>();
            if (Session.World.Camera != null)
            {
                // A new character of ours may stand far from the last (a new floor): jump there, do not glide.
                Session.World.Camera.Target = Ragdoll.Pelvis.transform;
                Session.World.Camera.SnapToTarget();
            }
        }

        void SetVisible(bool visible)
        {
            if (_renderers == null) return;
            foreach (var r in _renderers)
                if (r != null) r.enabled = visible;
            if (visible && SwordArm != null) SwordArm.KeepHandsEmpty();
        }

        void Update()
        {
            if (!IsSpawned || Session == null || Body == null) return;
            if (Time.timeAsDouble >= _handsOpenAt)
            {
                _handsOpenAt = double.PositiveInfinity;
                if (SwordArm != null) SwordArm.LetGo();
            }
            if (!IsServer) ShowWorn();
            if (IsServer)
            {
                PushHealth();
                PushStance();
                if (Info.Kind == NetCharacterKind.Player && !IsOwner) ApplyRemoteIntent();
            }
            else if (IsLocalCharacter)
            {
                SendIntentIfDue();
            }
        }

        // ------------------------------------------------------------------ health

        void PushHealth()
        {
            if (Health == null) return;
            var state = new NetHealthState
            {
                Current = Health.Wounds, Max = Health.MaxHealth, Dead = Health.IsDead, Daze = Health.HasTwoPools ? Health.Daze : -1f,
            };
            if (!state.Equals(_health.Value)) _health.Value = state;
        }

        void OnHostDamaged(HitInfo hit, float finalDamage)
        {
            if (!IsSpawned) return;
            PushHealth();
            // The type in the low four bits, what a card made of the blow (HitMark: a critical one...) in the high four (protocol 15).
            DamagedRpc((byte)hit.Part, hit.Point, finalDamage, (byte)(((byte)hit.Type & 0x0F) | (((byte)hit.Mark & 0x0F) << 4)), PlayerSlotOf(hit.Attacker));
        }

        /// <summary>
        /// Host -> clients: a hit landed (for floating damage numbers; the health itself is a NetworkVariable).
        /// Only the host may send it: without the permission any client could have the host relay
        /// made-up hits to everybody else (the default is RpcInvokePermission.Everyone).
        /// </summary>
        [Rpc(SendTo.NotServer, InvokePermission = RpcInvokePermission.Server)]
        void DamagedRpc(byte part, Vector3 point, float finalDamage, byte type, byte byPlayer)
        {
            // No damage number in the air over a character this peer does not show yet (no first pose).
            if (Health == null || !HasPose) return;
            var hit = new HitInfo { Part = (BodyPartId)part, Point = point, Damage = finalDamage, Mark = (HitMark)(type >> 4) };
            type &= 0x0F;
            if (byPlayer != NoPlayer)
                foreach (var c in Session.Characters)
                    if (c != null && c.Info.Kind == NetCharacterKind.Player && c.Info.Slot == byPlayer) hit.Attacker = c.Body;
            // For the number's looks: all of it is what most of it was.
            switch ((DamageType)type)
            {
                case DamageType.Blunt: hit.Blunt = finalDamage; break;
                case DamageType.Cutting: hit.Cutting = finalDamage; break;
                case DamageType.Piercing: hit.Piercing = finalDamage; break;
            }
            Health.NotifyReplicaDamaged(in hit, finalDamage);
        }

        const byte NoPlayer = 255;

        static byte PlayerSlotOf(GameObject attacker)
        {
            var c = attacker != null ? attacker.GetComponentInParent<NetCharacter>() : null;
            return c != null && c.Info.Kind == NetCharacterKind.Player ? c.Info.Slot : NoPlayer;
        }

        // ------------------------------------------------------------------ what an enemy shows of a blow to come (protocol 14)

        void OnHostCue(Health who, EnemyCue cue, float seconds)
        {
            if (!IsSpawned || !IsServer || who == null || who != Health) return;
            CueRpc((byte)cue, (byte)Mathf.RoundToInt(Mathf.Clamp(seconds, 0f, 2.55f) * 100f));
        }

        /// <summary>Host -> clients: this enemy shows a blow to come (a glint, a sound), or a slam's shock. Only the host may send it.</summary>
        [Rpc(SendTo.NotServer, InvokePermission = RpcInvokePermission.Server)]
        void CueRpc(byte cue, byte hundredths)
        {
            if (Health == null || !HasPose || cue == 0 || cue > (byte)EnemyCue.Rage) return;
            EnemyCues.Raise(Health, (EnemyCue)cue, 0.01f * hundredths);
        }

        // ------------------------------------------------------------------ what a run's card did (protocol 15)

        void OnHostPerkCue(PerkCue cue)
        {
            if (!IsSpawned || !IsServer || cue.By == null || cue.By != Health || cue.Kind == PerkCueKind.None) return;
            var on = cue.On != null ? cue.On.GetComponentInParent<NetCharacter>() : null;
            PerkRpc((byte)cue.Kind, cue.Point, cue.Value, on != null && on.IsSpawned ? on.NetworkObjectId : 0ul);
        }

        /// <summary>
        /// Host -> clients: a card of this character's did something (a critical blow, lightning, health
        /// back...), to be heard and seen; what it did to health comes as ever (the hit's RPC, the
        /// health NetworkVariable). Only the host may send it.
        /// </summary>
        [Rpc(SendTo.NotServer, InvokePermission = RpcInvokePermission.Server)]
        void PerkRpc(byte kind, Vector3 point, float value, ulong on)
        {
            if (Health == null || !HasPose || kind == 0 || kind > (byte)PerkCues.LastKind || !NetProtocol.IsFinite(point) || float.IsNaN(value)) return;
            Health target = null;
            if (on != 0ul)
                foreach (var c in Session.Characters)
                    if (c != null && c.NetworkObjectId == on) { target = c.Health; break; }
            PerksTold++;
            PerkCues.Tell(new PerkCue { Kind = (PerkCueKind)kind, Point = point, Value = Mathf.Clamp(value, 0f, 10000f), By = Health, On = target });
        }

        /// <summary>Card effects this client was told of for this character (tests).</summary>
        public int PerksTold { get; private set; }

        // ------------------------------------------------------------------ weapon on weapon: only heard and seen

        const byte ClashOnShield = 1, ClashBrokeGuard = 2, ClashBare = 4, ClashWood = 8;
        Sword _heard;

        void HearClashesOf(Sword sword)
        {
            if (ReferenceEquals(_heard, sword)) return;
            if (_heard is object) _heard.Clashed -= OnHostClashed;
            _heard = sword;
            if (sword != null) sword.Clashed += OnHostClashed;
        }

        void OnHostClashed(ClashInfo clash)
        {
            if (!IsSpawned) return;
            byte flags = (byte)((clash.OnShield ? ClashOnShield : 0) | (clash.BrokeGuard ? ClashBrokeGuard : 0) | (clash.Bare ? ClashBare : 0) | (clash.Wood ? ClashWood : 0));
            ClashedRpc(clash.Point, (byte)Mathf.RoundToInt(Mathf.Clamp(clash.Speed, 0f, 25.5f) * 10f), flags);
        }

        /// <summary>Host -> clients: this character's blade was stopped. A lost one is a sound not heard.</summary>
        [Rpc(SendTo.NotServer, InvokePermission = RpcInvokePermission.Server, Delivery = RpcDelivery.Unreliable)]
        void ClashedRpc(Vector3 point, byte speed, byte flags)
        {
            if (!HasPose || SwordArm == null || SwordArm.Sword == null || !NetProtocol.IsFinite(point)) return;
            SwordArm.Sword.NotifyReplicaClash(new ClashInfo
            {
                Point = point, Speed = 0.1f * speed,
                OnShield = (flags & ClashOnShield) != 0, BrokeGuard = (flags & ClashBrokeGuard) != 0, Bare = (flags & ClashBare) != 0, Wood = (flags & ClashWood) != 0,
            });
        }

        void OnHealthChanged(NetHealthState previous, NetHealthState current)
        {
            if (Health == null || IsServer) return;
            // Before the host's first value arrives the variable is all zero: show a full bar instead.
            if (current.Max <= 0f) Health.SetReplicaState(Health.MaxHealth, Health.MaxHealth, false);
            else Health.SetReplicaState(current.Current, current.Max, current.Dead, current.Daze);
        }

        // ------------------------------------------------------------------ pose: host -> clients

        /// <summary>Host: write this character's phz.pose message. False if a body is gone.</summary>
        internal bool WritePose(FastBufferWriter writer, uint stamp)
        {
            if (_bodies == null || Ragdoll == null) return false;
            foreach (var b in _bodies)
                if (b == null) return false;

            bool hasSword = _bodies.Length > Ragdoll.Parts.Length;
            byte flags = 0;
            if (Ragdoll.IsLimp) flags |= NetProtocol.PoseLimp;
            if (Ragdoll.IsGrounded) flags |= NetProtocol.PoseGrounded;
            if (Ragdoll.HasGround) flags |= NetProtocol.PoseHasGround;
            if (hasSword) flags |= NetProtocol.PoseHasSword;

            BytePacker.WriteValuePacked(writer, NetworkObjectId);
            writer.WriteValueSafe(stamp);
            writer.WriteValueSafe(flags);
            writer.WriteValueSafe((byte)Mathf.RoundToInt(Mathf.Clamp01(Ragdoll.Strength) * 255f));
            writer.WriteValueSafe(Ragdoll.HasGround ? Ragdoll.GroundPoint.y : 0f);

            // Rigidbody poses: the state of the simulation at Time.fixedTime (Transforms are interpolated).
            var pelvis = _bodies[0].position;
            writer.WriteValueSafe(pelvis);
            writer.WriteValueSafe(NetProtocol.PackRotation(_bodies[0].rotation));
            for (int i = 1; i < _bodies.Length; i++)
            {
                var offset = _bodies[i].position - pelvis;
                writer.WriteValueSafe(NetProtocol.PackOffset(offset.x));
                writer.WriteValueSafe(NetProtocol.PackOffset(offset.y));
                writer.WriteValueSafe(NetProtocol.PackOffset(offset.z));
                writer.WriteValueSafe(NetProtocol.PackRotation(_bodies[i].rotation));
            }
            return true;
        }

        /// <summary>Client: the rest of a phz.pose message for this character (after the id and the time stamp).</summary>
        internal void ReadPose(FastBufferReader reader, double hostTime)
        {
            if (_timeline == null) return;
            reader.ReadValueSafe(out byte flags);
            reader.ReadValueSafe(out byte strength);
            reader.ReadValueSafe(out float groundHeight);
            int bodies = Ragdoll.Parts.Length + ((flags & NetProtocol.PoseHasSword) != 0 ? 1 : 0);
            if (bodies != _bodies.Length || reader.Length - reader.Position < 16 + (bodies - 1) * 10)
            {
                PosesDropped++;
                return;
            }
            reader.ReadValueSafe(out Vector3 pelvis);
            reader.ReadValueSafe(out uint pelvisRotation);
            int slot = NetProtocol.IsFinite(pelvis) ? _timeline.Begin(hostTime) : -1;
            if (slot < 0)
            {
                PosesDropped++; // arrived after a newer one (or is broken): the newer one stands
                return;
            }
            PosesReceived++;
            var positions = _timeline.Positions(slot);
            var rotations = _timeline.Rotations(slot);
            positions[0] = pelvis;
            rotations[0] = NetProtocol.UnpackRotation(pelvisRotation);
            for (int i = 1; i < bodies; i++)
            {
                reader.ReadValueSafe(out short x);
                reader.ReadValueSafe(out short y);
                reader.ReadValueSafe(out short z);
                reader.ReadValueSafe(out uint rotation);
                positions[i] = pelvis + new Vector3(NetProtocol.UnpackOffset(x), NetProtocol.UnpackOffset(y), NetProtocol.UnpackOffset(z));
                rotations[i] = NetProtocol.UnpackRotation(rotation);
            }
            _timeline.SetState(slot, new PoseState
            {
                Flags = flags,
                Strength = strength / 255f,
                GroundHeight = NetProtocol.IsFinite(groundHeight) ? groundHeight : 0f,
            });
        }

        /// <summary>Client: put the puppet in the pose the host's body had at <paramref name="hostTime"/>.</summary>
        internal void ApplyPose(double hostTime)
        {
            if (_timeline == null || Ragdoll == null) return;
            var result = _timeline.Sample(hostTime, _posePositions, _poseRotations, out var state);
            if (result == PoseSampleResult.None) return;
            if (result == PoseSampleResult.Starved) StarvedFrames++;

            for (int i = 0; i < _bodies.Length; i++)
                if (_bodies[i] != null) RigidbodyPuppet.Pose(_bodies[i], _posePositions[i], _poseRotations[i]);
            Ragdoll.SetPuppetState(state.Strength,
                (state.Flags & NetProtocol.PoseLimp) != 0,
                (state.Flags & NetProtocol.PoseGrounded) != 0,
                (state.Flags & NetProtocol.PoseHasGround) != 0,
                state.GroundHeight);

            if (!HasPose)
            {
                HasPose = true;
                SetVisible(true);
                if (Health != null) Health.enabled = true;
                if (IsLocalCharacter && Controller == null && Bot == null && CustomControl == null) AttachLocalControl();
            }
        }

        /// <summary>
        /// Client: where the pelvis was at <paramref name="hostTime"/> according to the snapshots
        /// kept; false if that time is not between two of them. For logs and tests.
        /// </summary>
        public bool TrySamplePelvis(double hostTime, out Vector3 position)
        {
            position = default;
            if (_timeline == null) return false;
            // The scratch arrays are free between two ApplyPose calls.
            if (_timeline.Sample(hostTime, _posePositions, _poseRotations, out _) != PoseSampleResult.Interpolated) return false;
            position = _posePositions[0];
            return true;
        }

        // ------------------------------------------------------------------ intent: owning client -> host

        void SendIntentIfDue()
        {
            // Every IntentSendInterval of game time on average: every frame at 60 fps, every second or
            // third frame above that, every frame (so less often) below.
            double now = Time.timeAsDouble;
            if (now + 0.002 < _nextIntentSend) return;
            _nextIntentSend = Math.Max(_nextIntentSend + NetProtocol.IntentSendInterval, now - NetProtocol.IntentSendInterval);

            CharacterIntent intent;
            if (CustomControl != null) intent = CustomControl.ConsumeIntent();
            else if (Bot != null) intent = Bot.ConsumeIntent();
            else if (Controller != null) intent = Controller.ConsumeIntent();
            else return;

            // Movement of the sword aim and the one-shot commands go out as running totals: whatever
            // packets are lost, the next one that arrives carries everything up to then.
            _sentSwingX += intent.SwingDelta.x;
            _sentSwingY += intent.SwingDelta.y;
            if (intent.ToggleLimp) _sentLimpCount++;
            if (intent.Shove) _sentShoveCount++;
            if (intent.Kick) _sentKickCount++;
            if (intent.NextStance) _sentStanceCount++;
            _sendSeq++;

            byte flags = 0;
            if (intent.HasAim) flags |= NetProtocol.IntentHasAim;
            if (intent.Attack) flags |= NetProtocol.IntentAttack;
            if (intent.Block) flags |= NetProtocol.IntentBlock;
            if (intent.SwingIsWorld) flags |= NetProtocol.IntentSwingIsWorld;
            if (intent.Thrust) flags |= NetProtocol.IntentThrust;
            if (intent.Heavy) flags |= NetProtocol.IntentHeavy;
            if (intent.Raise) flags |= NetProtocol.IntentRaise;
            var move = Vector2.ClampMagnitude(intent.Move, 1f);

            using (var writer = new FastBufferWriter(IntentBytes, Unity.Collections.Allocator.Temp))
            {
                writer.WriteValueSafe(_sendSeq);
                writer.WriteValueSafe(flags);
                writer.WriteValueSafe((short)Mathf.RoundToInt(move.x * short.MaxValue));
                writer.WriteValueSafe((short)Mathf.RoundToInt(move.y * short.MaxValue));
                writer.WriteValueSafe(intent.HasAim ? intent.AimPoint : Vector3.zero);
                writer.WriteValueSafe(SwingUnits(_sentSwingX));
                writer.WriteValueSafe(SwingUnits(_sentSwingY));
                writer.WriteValueSafe(_sentLimpCount);
                writer.WriteValueSafe(_sentShoveCount);
                writer.WriteValueSafe((byte)((int)(WantedLoadout ?? Loadouts.Choice) | ((Loadouts.Presses & 1) != 0 ? NetProtocol.LoadoutPressed : 0)));
                writer.WriteValueSafe(_sentKickCount);
                writer.WriteValueSafe(_sentStanceCount); // protocol 16
                if (Session.SendIntent(writer)) IntentsSent++;
            }
        }

        static int SwingUnits(double aimUnits) => unchecked((int)(long)Math.Round(aimUnits * NetProtocol.SwingUnitsPerAim));

        /// <summary>
        /// Host: a phz.intent packet from the client that owns this character (the session has
        /// checked who sent it). Nothing in it is trusted: numbers must be finite and in range,
        /// and an older packet than the last one is dropped.
        /// </summary>
        internal void ReceiveIntent(FastBufferReader reader)
        {
            if (reader.Length - reader.Position < IntentBytes)
            {
                IntentsDropped++;
                return;
            }
            reader.ReadValueSafe(out ushort seq);
            reader.ReadValueSafe(out byte flags);
            reader.ReadValueSafe(out short moveX);
            reader.ReadValueSafe(out short moveZ);
            reader.ReadValueSafe(out Vector3 aim);
            reader.ReadValueSafe(out int swingX);
            reader.ReadValueSafe(out int swingY);
            reader.ReadValueSafe(out byte limpCount);
            reader.ReadValueSafe(out byte shoveCount);
            reader.ReadValueSafe(out byte loadout);
            reader.ReadValueSafe(out byte kickCount);
            reader.ReadValueSafe(out byte stanceCount);

            if (_intentAny && unchecked((short)(seq - _lastSeq)) <= 0)
            {
                IntentsDropped++; // older than, or the same as, one already taken
                return;
            }
            double now = Time.timeAsDouble;
            // After a silence the swing made in the meantime is not replayed as one lump.
            bool resumed = _intentAny && now - _lastIntentTime > NetProtocol.IntentTimeout;
            _intentAny = true;
            _lastSeq = seq;
            _lastIntentTime = now;
            IntentsReceived++;

            // Both ends start counting at zero when the character spawns, so the first packet
            // that arrives already carries whatever earlier lost ones had.
            if (!resumed)
            {
                var swing = new Vector2(unchecked(swingX - _lastSwingX), unchecked(swingY - _lastSwingY)) / NetProtocol.SwingUnitsPerAim;
                swing = Vector2.ClampMagnitude(swing, NetProtocol.MaxSwingPerPacket);
                _pendingSwing += swing;
                SwingReceived += swing;
            }
            _lastSwingX = swingX;
            _lastSwingY = swingY;
            // Two presses of the toggle cancel out; any number of shoves is one shove.
            if ((unchecked((byte)(limpCount - _lastLimpCount)) & 1) != 0) _pendingToggleLimp = !_pendingToggleLimp;
            if (shoveCount != _lastShoveCount) _pendingShove = true;
            _lastLimpCount = limpCount;
            _lastShoveCount = shoveCount;
            // As a shove: any number of presses since the last packet is one (the body buffers no more than one anyway).
            if (kickCount != _lastKickCount) _pendingKick = true;
            _lastKickCount = kickCount;
            // The same for Tab: presses that came together are one change of stance.
            if (stanceCount != _lastStanceCount) _pendingStance = true;
            _lastStanceCount = stanceCount;
            // It goes on saying the same, so that no lost packet matters: only a change of it is a
            // key pressed. (Taken for a wish every time, it would undo every weapon picked up.)
            if (Loadouts.IsKnown((byte)(loadout & ~NetProtocol.LoadoutPressed)))
            {
                if (SwordArm != null && (!_wantKnown || (loadout != _lastWant && Session.World.WeaponKeys))) SwordArm.Want((Loadout)(loadout & ~NetProtocol.LoadoutPressed));
                _wantKnown = true;
                _lastWant = loadout;
            }

            bool hasAim = (flags & NetProtocol.IntentHasAim) != 0 && NetProtocol.IsFinite(aim) &&
                          Mathf.Abs(aim.x) <= NetProtocol.MaxAimCoordinate &&
                          Mathf.Abs(aim.y) <= NetProtocol.MaxAimCoordinate &&
                          Mathf.Abs(aim.z) <= NetProtocol.MaxAimCoordinate;
            _held = new CharacterIntent
            {
                Move = Vector2.ClampMagnitude(new Vector2(moveX, moveZ) / short.MaxValue, 1f),
                // (No Run: a player walks. IntentRun is not taken from anybody.)
                HasAim = hasAim,
                AimPoint = hasAim ? aim : Vector3.zero,
                Attack = (flags & NetProtocol.IntentAttack) != 0,
                Block = (flags & NetProtocol.IntentBlock) != 0,
                SwingIsWorld = (flags & NetProtocol.IntentSwingIsWorld) != 0,
                Thrust = (flags & NetProtocol.IntentThrust) != 0,
                Heavy = (flags & NetProtocol.IntentHeavy) != 0,
                Raise = (flags & NetProtocol.IntentRaise) != 0,
            };
        }

        /// <summary>
        /// Host, once per frame, for a body owned by another peer: apply the latest intent with
        /// whatever swing and one-shot commands arrived since the last frame. Without a packet
        /// for IntentTimeout the body stops walking and lets go of attack and block.
        /// </summary>
        void ApplyRemoteIntent()
        {
            if (Driver == null) return;
            var intent = new CharacterIntent();
            if (IntentLive)
            {
                intent = _held;
                intent.SwingDelta = _pendingSwing;
                intent.ToggleLimp = _pendingToggleLimp;
                intent.Shove = _pendingShove;
                intent.Kick = _pendingKick;
                intent.NextStance = _pendingStance;

                // The owner only counts swing in frames with Attack held, so swing that arrives
                // was made under Attack, whatever the packet that brought it says Attack is now:
                // one packet covers several of the owner's frames (and those of lost packets
                // before it), and Attack may have been let go in the last of them. The sword arm
                // throws away movement submitted without Attack, so the body keeps attacking
                // until a physics step has taken the swing, and lets go after that. (A packet
                // made up to look like this gains nothing: its sender may as well set Attack.)
                if (intent.Attack)
                {
                    _carryingSwing = false;
                }
                else
                {
                    if (_pendingSwing != Vector2.zero)
                    {
                        _carryingSwing = true;
                        _carryFixedTime = Time.fixedTimeAsDouble;
                    }
                    else if (_carryingSwing && Time.fixedTimeAsDouble > _carryFixedTime)
                    {
                        _carryingSwing = false; // a physics step has run since the swing was handed over
                    }
                    if (_carryingSwing) intent.Attack = true;
                }
            }
            else
            {
                _carryingSwing = false;
            }
            _pendingSwing = Vector2.zero;
            _pendingToggleLimp = false;
            _pendingShove = false;
            _pendingKick = false;
            _pendingStance = false;
            Driver.Apply(in intent, Time.deltaTime);
        }
    }
}
