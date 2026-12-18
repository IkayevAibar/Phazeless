using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>What a co-op client needs of a floor besides its layout: one bit per door, per room.</summary>
    public struct DungeonState : System.IEquatable<DungeonState>
    {
        public uint DoorsOpen, Awake, Cleared;
        public bool ExitOpen;

        public bool Equals(DungeonState o) => DoorsOpen == o.DoorsOpen && Awake == o.Awake && Cleared == o.Cleared && ExitOpen == o.ExitOpen;
        public override bool Equals(object obj) => obj is DungeonState o && Equals(o);
        public override int GetHashCode() => (int)(DoorsOpen * 31 + Awake * 17 + Cleared * 7) ^ (ExitOpen ? 1 : 0);
        public override string ToString() => $"doors={DoorsOpen:X} awake={Awake:X} cleared={Cleared:X} exit={(ExitOpen ? 1 : 0)}";
    }


    /// <summary>
    /// Plays a dungeon: builds a floor from (seed, parameters), puts a skeleton on every enemy
    /// spawn point, and runs the rules of the rooms.
    ///  - A room's skeletons stay idle until a player walks into the room (or one of them is hurt);
    ///    then they fight whoever of the players is in the same part of the dungeon, that is in
    ///    rooms joined to theirs by open doors, and never anyone behind a closed door or a wall
    ///    (<see cref="MayTarget"/>).
    ///  - Door i, between room i and room i + 1, opens once every skeleton of room i is dead
    ///    (at once for a room without any: the first). Skeletons here stay dead.
    ///  - Once the last room is clear its exit is open; any living player who steps onto it
    ///    starts the next floor for everybody: a new layout from the next seed. The old floor
    ///    goes. (Any one player, not all of them: nobody waits for a friend who is dead,
    ///    lagging or away, and the whole party is put at the next floor's start anyway.)
    ///  - Skeletons find their way round walls and through open doors on a
    ///    <see cref="DungeonNavGrid"/> (<see cref="TryGetWaypoint"/>).
    ///  - A skeleton that dies seldom lets go of anything (Committed combat mode): what
    ///    <see cref="LootRules"/> says it drops lies on the floor for the players to take
    ///    (<see cref="Items"/>) and goes with the floor; the rest stays on its body.
    /// Who the players are is not its business: it reads them from <see cref="CharacterRegistry"/>
    /// (living characters of the players' side in this scene), and whoever made them moves them
    /// when a floor starts (<see cref="FloorStarted"/>).
    /// </summary>
    public sealed class DungeonRun : MonoBehaviour, ISkeletonWorld, ISkeletonDoorways, ISkeletonSummoner
    {
        [Tooltip("Seed of the first floor; floor n uses Seed + n.")]
        public int Seed = 1;
        public DungeonParameters Parameters = DungeonParameters.Default;
        [Tooltip("Off: skeletons walk straight at their targets with their own steering only, as in the sandbox (for comparison).")]
        public bool PathFinding = true;
        [Tooltip("Metres. A dungeon skeleton's aggro and leash ranges: the rooms decide whom it fights, not the distance.")]
        public float SkeletonRange = 60f;
        [Tooltip("Health of a dungeon skeleton; other enemies have more or less in proportion.")]
        public float SkeletonHealth = SkeletonBuilder.DefaultMaxHealth;
        [Tooltip("Start the first floor in Start. Off: whoever made this calls StartFloor.")]
        public bool StartOnItsOwn = true;

        /// <summary>The floor being played, 0 for the first; -1 before the first is built.</summary>
        public int Floor { get; private set; } = -1;
        public DungeonLayout Layout { get; private set; }
        public DungeonWorld World { get; private set; }
        public DungeonNavGrid Nav { get; private set; }
        public IDungeonModules Modules { get; set; }
        /// <summary>The skeletons of each room of the present floor, in spawn order.</summary>
        public IReadOnlyList<List<SkeletonBrain>> Skeletons => _skeletons;
        /// <summary>The weapons and shields lying on the present floor; null without a floor.</summary>
        public ItemField Items { get; private set; }
        /// <summary>The furthest room a player has walked into on this floor.</summary>
        public int FurthestRoom { get; private set; }
        public bool ExitOpen => World != null && World.ExitActive;

        public event System.Action<DungeonRun> FloorStarted;
        /// <summary>A new floor is about to be built (its layout is known, nothing of it exists yet): (run, floor).</summary>
        public event System.Action<DungeonRun, int> FloorStarting;
        public event System.Action<int> RoomWoke;
        public event System.Action<int> RoomCleared;
        public event System.Action<int, bool> DoorChanged;
        public event System.Action<SkeletonBrain> SkeletonDied;
        /// <summary>What a dead enemy dropped (null: nothing) and why (<see cref="LootRules"/>). Decided here only (offline, the host).</summary>
        public event System.Action<SkeletonBrain, ItemKind?, LootReason> LootDecided;
        /// <summary>A floor's <see cref="Items"/> have been made, empty, before anything else can happen on it.</summary>
        public event System.Action<ItemField> ItemsMade;
        /// <summary>
        /// Something a co-op client must be told changed (a door, a room woken or cleared, the
        /// exit): read <see cref="State"/>. Not raised while following a host.
        /// </summary>
        public event System.Action<DungeonRun> StateChanged;

        /// <summary>
        /// True while this run only shows a floor whose rules another peer runs (a co-op client):
        /// it builds the floor it is told to, makes no skeletons, wakes nothing, opens nothing and
        /// starts no floor by itself; doors, rooms and the exit come from <see cref="ApplyState"/>.
        /// Takes effect with the next floor built.
        /// </summary>
        public bool FollowsHost { get; set; }
        /// <summary>
        /// The run is over (<see cref="RunRules"/>): the enemies fight nobody, no room wakes and
        /// nobody goes down the exit until a new run begins. The floor stays as it is, to be seen
        /// behind the end screen.
        /// </summary>
        public bool Halted { get; set; }
        /// <summary>This floor is the run's last: the boss's. Its exit never opens: the boss's death ends the run.</summary>
        public bool IsBossFloor => Layout != null && Layout.BossRoom >= 0;
        /// <summary>
        /// Makes the skeleton for one enemy spawn point (room, index in the room, feet, rotation,
        /// brain seed, kind) and returns its brain, or null. Null (the default): an ordinary skeleton,
        /// a child of the floor. A co-op host makes networked ones.
        /// </summary>
        public System.Func<RoomLayout, int, Vector3, Quaternion, int, EnemyKind, SkeletonBrain> SkeletonFactory;
        /// <summary>What the enemy of this kind with this brain seed holds; tests may pin it. Null: <see cref="EnemyMix.HoldsAt"/>.</summary>
        public System.Func<EnemyKind, int, Loadout> EnemyLoadout;
        /// <summary>The same for an enemy of this room.</summary>
        /// <summary>What the enemies wear. Null: <see cref="EnemyMix.WearsAt"/>.</summary>
        public System.Func<EnemyKind, int, Outfit> EnemyWears;
        /// <summary>What the enemy with this seed in this room wears, on the floor being built.</summary>
        public Outfit OutfitFor(int room, EnemyKind kind, int seed) => EnemyWears != null ? EnemyWears(kind, seed) : EnemyMix.WearsAt(Layout, room, kind, seed);
        public Loadout LoadoutFor(int room, EnemyKind kind, int seed) => EnemyLoadout != null ? EnemyLoadout(kind, seed) : EnemyMix.HoldsAt(Layout, room, kind, seed);
        /// <summary>Who stands on an enemy spawn point (layout, room, index in the room). By default <see cref="EnemyMix"/>; tests and the command line may pin it.</summary>
        public System.Func<DungeonLayout, int, int, EnemyKind> EnemyAt = EnemyMix.At;
        /// <summary>Takes away a skeleton the factory made when its floor goes (it is not the floor's child). Null: nothing to do.</summary>
        public System.Action<SkeletonBrain> SkeletonRemover;

        readonly List<List<SkeletonBrain>> _skeletons = new List<List<SkeletonBrain>>();
        readonly Dictionary<SkeletonBrain, int> _homeRoom = new Dictionary<SkeletonBrain, int>();
        readonly Dictionary<SkeletonBrain, Waypoint> _ways = new Dictionary<SkeletonBrain, Waypoint>();
        bool[] _awake = new bool[0];
        bool[] _cleared = new bool[0];
        int[] _region = new int[0];
        bool _regionsDirty = true;
        bool _leaving;
        bool _building;

        struct Waypoint
        {
            public float At;
            public Vector3 To, Point;
            public bool Has;
        }

        // Seconds between path searches for one skeleton (sooner if it reached its waypoint or its target moved).
        const float RepathSeconds = 0.25f;

        void Start()
        {
            if (StartOnItsOwn && Floor < 0) StartFloor(0);
        }

        /// <summary>The seed floor <paramref name="floor"/> is built from.</summary>
        public int SeedOf(int floor) => unchecked(Seed + floor);

        /// <summary>
        /// Build floor <paramref name="floor"/> in place of the present one (if any). The layout
        /// is generated first: if that fails, the present floor stays as it is and this returns
        /// false (with an error in the log).
        /// </summary>
        public bool StartFloor(int floor)
        {
            var p = Parameters;
            p.Floor = floor;
            DungeonLayout layout;
            try { layout = DungeonGenerator.Generate(SeedOf(floor), p); }
            catch (System.InvalidOperationException e)
            {
                Debug.LogError("[PhazelessDungeon] " + e.Message + "; the present floor stays.");
                return false;
            }
            ClearFloor();
            Begin(floor, layout);
            return true;
        }

        /// <summary>Throw away the present floor (if any) and play this layout as floor <paramref name="floor"/> (for layouts made by hand: tests, tools).</summary>
        public void StartWithLayout(DungeonLayout layout, int floor = 0)
        {
            ClearFloor();
            Begin(floor, layout);
        }

        void Begin(int floor, DungeonLayout layout)
        {
            // While the floor is being made nothing is announced as a change (doors opening,
            // rooms cleared): it is all part of the new floor, which FloorStarted announces.
            _building = true;
            FloorStarting?.Invoke(this, floor);
            Floor = floor;
            Layout = layout;
            if (Modules == null) Modules = Phazeless.Looks.Look.KayKitOn ? new KayKitDungeonModules() : (IDungeonModules)new PrimitiveDungeonModules();
            World = DungeonBuilder.Build(Layout, Modules, transform);
            Nav = new DungeonNavGrid(Layout, doorsClosed: true);
            // The enemies walk round hazards (they can still be shoved onto them).
            var hazardAreas = new List<Box2>();
            foreach (var h in World.Hazards) if (h != null) hazardAreas.Add(h.Layout.Area);
            Nav.SetHazards(hazardAreas);
            World.Simulates = !FollowsHost;
            double began = Time.timeAsDouble;
            if (World.Clock == null) World.Clock = () => Time.timeAsDouble - began;
            MakeItems();
            _loot = new LootRules.FloorState();
            int rooms = Layout.Rooms.Count;
            _awake = new bool[rooms];
            _cleared = new bool[rooms];
            _region = new int[rooms];
            _regionsDirty = true;
            FurthestRoom = 0;
            _leaving = false;
            foreach (var door in World.Doors)
            {
                door.Changed += OnDoorChanged;
                door.PassableChanged += OnDoorPassable;
                door.Display = FollowsHost; // a display of somebody else's door: moved, not simulated
            }

            for (int r = 0; r < rooms; r++)
            {
                var list = new List<SkeletonBrain>();
                _skeletons.Add(list);
                if (FollowsHost) continue; // the host has the skeletons
                var room = Layout.Rooms[r];
                for (int i = 0; i < room.EnemySpawns.Count; i++)
                {
                    var brain = MakeSkeleton(room, i);
                    if (brain != null) list.Add(brain);
                }
            }
            Physics.SyncTransforms();
            // A room without enemies is clear from the start: its door is open at once.
            if (!FollowsHost)
                for (int r = 0; r < rooms; r++)
                    if (_skeletons[r].Count == 0) Clear(r, immediately: true);
            Log($"floor={floor + 1} seed={Layout.Seed} rooms={rooms} enemies={Layout.EnemyCount} signature={Layout.Signature:X8}{(FollowsHost ? " following=host" : "")}");
            _building = false;
            FloorStarted?.Invoke(this);
        }

        /// <summary>The next floor, from the next seed.</summary>
        public bool NextFloor() => StartFloor(Floor + 1);

        /// <summary>Take the present floor away and build none (a co-op client about to be told which floor to build).</summary>
        public void ClearFloorNow()
        {
            ClearFloor();
            _awake = new bool[0];
            _cleared = new bool[0];
            _region = new int[0];
        }

        void ClearFloor()
        {
            foreach (var list in _skeletons)
                foreach (var s in list)
                {
                    if (s == null) continue;
                    s.World = null;
                    SkeletonRemover?.Invoke(s);
                }
            _skeletons.Clear();
            _homeRoom.Clear();
            _summoned = 0;
            _ways.Clear();
            if (World != null)
            {
                // Out of the physics world at once (Destroy acts at the end of the frame).
                World.gameObject.SetActive(false);
                Destroy(World.gameObject);
                World = null;
                if (Items != null) _nextItemId = Items.NextId;
                Items = null; // a child of the floor: gone with it
            }
            Layout = null;
            Nav = null;
        }

        void OnDestroy()
        {
            foreach (var list in _skeletons)
                foreach (var s in list)
                    if (s != null) s.World = null;
        }

        ushort _nextItemId = 1;

        void MakeItems()
        {
            Items = new GameObject("Items").AddComponent<ItemField>();
            Items.transform.SetParent(World.transform, false);
            Items.NextId = _nextItemId; // numbers go on from floor to floor
            Items.Follows = FollowsHost;
            Items.MayLie = p => p.y < 1f && AreaAt(p) >= 0 && !InASolid(p);
            Items.NearestFloor = NearestFloor;
            Items.Dropped += item => Log($"item id={item.Id} kind={item.Kind.LogName()} dropped at={FormatPos(item.Center)}");
            Items.Taken += (arm, kind, id) => Log($"item id={id} kind={kind.LogName()} " + (Armours.IsArmour(kind) ? $"put on by={NameOf(arm)} wears={Armour.WornBy(arm).Name.Replace(' ', '-')}" : $"taken by={NameOf(arm)} holds={arm.Loadout.Name()}"));
            ItemsMade?.Invoke(Items);
        }

        bool InASolid(Vector3 p)
        {
            var flat = new Vector2(p.x, p.z);
            foreach (var s in Layout.Solids)
                if (s.Area.Contains(flat)) return true;
            return false;
        }

        /// <summary>The walkable place nearest to a point; from far outside, the middle of the nearest room.</summary>
        Vector3 NearestFloor(Vector3 p)
        {
            var flat = new Vector2(p.x, p.z);
            if (Nav.TrySnap(flat, out var at)) return new Vector3(at.x, 0f, at.y);
            var best = Layout.Rooms[0].Interior.Center;
            foreach (var room in Layout.Rooms)
                if ((room.Interior.Center - flat).sqrMagnitude < (best - flat).sqrMagnitude) best = room.Interior.Center;
            return Nav.TrySnap(best, out at) ? new Vector3(at.x, 0f, at.y) : new Vector3(best.x, 0f, best.y);
        }

        /// <summary>"Skeleton", "Ghoul", "Warden": the start of an enemy's object name.</summary>
        public static string EnemyObjectName(EnemyKind kind) => kind == EnemyKind.Ghoul ? "Ghoul" : kind == EnemyKind.Warden ? "Warden" : kind == EnemyKind.Brute ? "Brute" : "Skeleton";

        SkeletonBrain MakeSkeleton(RoomLayout room, int index)
        {
            var at = room.EnemySpawns[index];
            var feet = new Vector3(at.x, 0f, at.y);
            var face = room.EnemiesFace - at;
            var rotation = face.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(new Vector3(face.x, 0f, face.y)) : Quaternion.identity;
            int seed = DungeonRandom.Derive(Layout.Seed, room.Index, index);
            var kind = EnemyAt(Layout, room.Index, index);
            // The difficulty's brutes, where who stands where is the floor's own (not pinned by a test or the command line).
            if (EnemyAt.Equals((System.Func<DungeonLayout, int, int, EnemyKind>)EnemyMix.At)) kind = EnemyMix.WithBrutes(kind, Layout, room.Index, index, DifficultyNow);
            return MakeEnemy(room, index, feet, rotation, seed, kind);
        }

        SkeletonBrain MakeEnemy(RoomLayout room, int index, Vector3 feet, Quaternion rotation, int seed, EnemyKind kind)
        {
            SkeletonBrain brain;
            if (SkeletonFactory != null)
            {
                brain = SkeletonFactory(room, index, feet, rotation, seed, kind);
                if (brain == null) return null;
                brain.Seed = seed;
            }
            else
            {
                var go = new GameObject($"{EnemyObjectName(kind)} {room.Index}.{index + 1}");
                go.transform.SetParent(World.transform, false);
                go.transform.SetPositionAndRotation(feet, rotation);
                var trait = EliteFor(room.Index, index, kind);
                brain = SkeletonBuilder.Build(go, seed, look: trait != EliteTrait.None ? Elites.Tint(kind) : (Color?)null,
                    loadout: LoadoutFor(room.Index, kind, seed), kind: kind, wears: OutfitFor(room.Index, kind, seed));
                Elites.Mark(go.GetComponent<Phazeless.Character.ActiveRagdoll>(), kind, trait); // (a co-op host's NetCharacter marks its own)
            }
            brain.AggroRange = SkeletonRange;
            brain.LeashRange = SkeletonRange;
            brain.World = this;
            var health = brain.GetComponent<Health>();
            health.MaxHealth = Enemies.Of(kind).MaxHealth * SkeletonHealth / SkeletonBuilder.DefaultMaxHealth;
            // The difficulty's row for this floor (DifficultyTable; «Спокойно» changes nothing).
            DifficultyTable.Apply(brain, DifficultyNow);
            Elites.Make(brain, EliteFor(room.Index, index, kind));
            health.RespawnDelay = 0f; // in the dungeon the dead stay dead
            int r = room.Index;
            health.Died += () => OnSkeletonDied(brain, r);
            health.Damaged += (hit, dmg) => Wake(r);
            _homeRoom[brain] = r;
            return brain;
        }

        void OnSkeletonDied(SkeletonBrain brain, int room)
        {
            if (Layout == null || room >= _skeletons.Count || !_skeletons[room].Contains(brain)) return;
            Log($"died skeleton={NameOf(brain)} room={room}");
            if (Items != null) DropLoot(brain, room);
            SkeletonDied?.Invoke(brain);
            foreach (var s in _skeletons[room])
                if (s != null && !s.GetComponent<Health>().IsDead) return;
            Clear(room, immediately: false);
        }

        LootRules.FloorState _loot = new LootRules.FloorState();
        /// <summary>The weapons and the shield the players have held in this run (a find of another kind is worth more).</summary>
        readonly HashSet<ItemKind> _heldThisRun = new HashSet<ItemKind>();

        /// <summary>A new run: no weapon has been held in it yet (whoever begins the runs calls it).</summary>
        public void ForgetWhatWasHeld() => _heldThisRun.Clear();
        readonly List<LootRules.Thing> _things = new List<LootRules.Thing>();

        /// <summary>What this dead enemy leaves on the floor (<see cref="LootRules"/>): one thing at most, now and then; the boss everything.</summary>
        void DropLoot(SkeletonBrain brain, int room)
        {
            var arm = brain.GetComponent<SwordArmController>();
            var health = brain.GetComponent<Health>();
            var kind = health != null && health.Ragdoll != null && health.Ragdoll.Enemy.HasValue ? health.Ragdoll.Enemy.Value : EnemyKind.Skeleton;
            if (LootRules.DropAll || Enemies.Of(kind).IsBoss)
            {
                Items.DropAll(arm);
                LootDecided?.Invoke(brain, null, LootReason.Everything);
                return;
            }
            _things.Clear();
            NoteWhatPlayersHold();
            if (arm != null && arm.Mode == CombatMode.Committed && !arm.EmptyHanded && arm.EnsureInitialized())
            {
                var weapon = arm.Loadout.Weapon();
                if (!Weapons.Of(weapon).Nothing) AddThing(weapon);
                if (arm.Shield != null) AddThing(ItemKind.Shield);
                var worn = Armour.WornBy(arm);
                if (worn.Body is ItemKind body) AddThing(body);
                if (worn.Head is ItemKind head) AddThing(head);
            }
            bool last = true;
            foreach (var list in _skeletons)
                foreach (var s in list)
                {
                    if (s == null || s == brain) continue;
                    var h = s.GetComponent<Health>();
                    var other = h != null && h.Ragdoll != null && h.Ragdoll.Enemy.HasValue ? h.Ragdoll.Enemy.Value : EnemyKind.Skeleton;
                    // (Ghouls only roll: the floor's guarantee waits for its last other enemy.)
                    if (h != null && !h.IsDead && other != EnemyKind.Ghoul && !Enemies.Of(other).IsBoss) last = false;
                }
            var pick = LootRules.Decide(brain.Seed, kind, _things, room, last, _loot, out var why);
            var item = pick.HasValue ? Items.DropOne(arm, pick.Value) : null;
            Log($"loot skeleton={NameOf(brain)} reason={why} drops={(pick.HasValue ? pick.Value.LogName() : "nothing")}{(item != null ? " id=" + item.Id : "")} had={_things.Count} floor_drops={_loot.Drops}");
            LootDecided?.Invoke(brain, pick, why);
        }

        void AddThing(ItemKind kind) => _things.Add(new LootRules.Thing { Kind = kind, Unheld = Armours.IsArmour(kind) ? !PlayersHave(kind) : !_heldThisRun.Contains(kind) });

        void NoteWhatPlayersHold()
        {
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.Faction != Faction.Players || h.gameObject.scene != gameObject.scene || !h.TryGetComponent<SwordArmController>(out var arm)) continue;
                var held = arm.Wanted;
                if (!Weapons.Of(held.Weapon()).Nothing) _heldThisRun.Add(held.Weapon());
                if (held.HasShield()) _heldThisRun.Add(ItemKind.Shield);
            }
        }

        /// <summary>Does anybody of the players' side (living or down) hold or wear one of these?</summary>
        bool PlayersHave(ItemKind kind)
        {
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.Faction != Faction.Players || h.gameObject.scene != gameObject.scene) continue;
                if (Armour.WornBy(h).Has(kind)) return true;
                if (!h.TryGetComponent<SwordArmController>(out var arm)) continue;
                var held = arm.Wanted;
                if (kind == ItemKind.Shield ? held.HasShield() : held.Weapon() == kind) return true;
            }
            return false;
        }

        void Clear(int room, bool immediately)
        {
            if (_cleared[room]) return;
            _cleared[room] = true;
            if (!immediately) Log($"cleared room={room}");
            RoomCleared?.Invoke(room);
            var r = Layout.Rooms[room];
            if (r.ExitDoor >= 0) World.Doors[r.ExitDoor].SetOpen(true, immediately);
            else if (room == Layout.Rooms.Count - 1 && !IsBossFloor) World.SetExitActive(true);
            NotifyStateChanged();
        }

        void NotifyStateChanged()
        {
            if (!FollowsHost && !_building) StateChanged?.Invoke(this);
        }

        /// <summary>A name for the log: a networked character's body is called "Body", its owner has the name.</summary>
        static string NameOf(Component c)
        {
            if (c == null) return "?";
            var t = c.transform;
            return t.name == "Body" && t.parent != null ? t.parent.name.Replace(' ', '_') : t.name.Replace(' ', '_');
        }

        /// <summary>The state of the present floor's doors, rooms and exit, as a co-op host sends it.</summary>
        public DungeonState State
        {
            get
            {
                var state = new DungeonState { ExitOpen = ExitOpen };
                if (World == null) return state;
                for (int d = 0; d < World.Doors.Count && d < 32; d++)
                    if (World.Doors[d].IsOpen) state.DoorsOpen |= 1u << d;
                for (int r = 0; r < _awake.Length && r < 32; r++)
                {
                    if (_awake[r]) state.Awake |= 1u << r;
                    if (_cleared[r]) state.Cleared |= 1u << r;
                }
                return state;
            }
        }

        /// <summary>
        /// Following a host: show its state of this floor. <paramref name="immediately"/>: doors
        /// jump to it (the first state of a floor, for a peer that joins late) instead of moving.
        /// </summary>
        public void ApplyState(DungeonState state, bool immediately)
        {
            if (World == null) return;
            // Doors only ever open in a run: a state that has one closed that is open here is
            // about another floor (or out of date) and does not close it on whoever stands there.
            for (int d = 0; d < World.Doors.Count && d < 32; d++)
            {
                bool open = (state.DoorsOpen & (1u << d)) != 0;
                if (open && (!World.Doors[d].IsOpen || immediately)) World.Doors[d].SetOpen(true, immediately);
            }
            for (int r = 0; r < _awake.Length && r < 32; r++)
            {
                bool awake = (state.Awake & (1u << r)) != 0;
                if (awake && !_awake[r]) Log($"woke room={r}");
                _awake[r] = awake;
                bool cleared = (state.Cleared & (1u << r)) != 0;
                if (cleared && !_cleared[r]) Log($"cleared room={r}");
                _cleared[r] = cleared;
                if (awake && r > FurthestRoom) FurthestRoom = r;
            }
            if (state.ExitOpen != World.ExitActive) World.SetExitActive(state.ExitOpen);
        }

        public bool IsCleared(int room) => room >= 0 && room < _cleared.Length && _cleared[room];
        public bool IsAwake(int room) => room >= 0 && room < _awake.Length && _awake[room];

        /// <summary>Wake a room's skeletons (a player walked in, or one of them was hurt).</summary>
        public void Wake(int room)
        {
            if (FollowsHost || Halted || room < 0 || room >= _awake.Length || _awake[room]) return;
            _awake[room] = true;
            Log($"woke room={room}");
            ScaleTheBoss(room);
            RoomWoke?.Invoke(room);
            NotifyStateChanged();
        }

        void OnDoorPassable(DungeonDoor door, bool passable)
        {
            // Only a door that is all the way down joins the rooms for path finding and for who may fight whom.
            Nav?.SetDoorOpen(door.Index, passable);
            _regionsDirty = true;
            foreach (var key in new List<SkeletonBrain>(_ways.Keys)) _ways[key] = default;
        }

        void OnDoorChanged(DungeonDoor door, bool open)
        {
            Log($"door={door.Index} open={open}");
            DoorChanged?.Invoke(door.Index, open);
            NotifyStateChanged();
        }

        /// <summary>
        /// A living player that has fallen out of the dungeon (below the floor, or off every room
        /// and corridor for a second): whoever made the player puts it back at the floor's start.
        /// Raised once per fall. (Offline: DungeonBootstrap; in co-op: the host's DungeonNetwork.)
        /// </summary>
        public event System.Action<Health> PlayerOutOfBounds;

        /// <summary>Metres below the floor at which a body counts as fallen out of the dungeon.</summary>
        public const float KillDepth = -3f;
        /// <summary>Seconds a body may be off every room and corridor (or up on a wall) before it counts as out.</summary>
        public const float OutOfBoundsSeconds = 1f;
        readonly Dictionary<Health, float> _outFor = new Dictionary<Health, float>();
        readonly List<Health> _scratchHealth = new List<Health>();

        /// <summary>Is this body out of the dungeon (counted per body over frames)?</summary>
        bool OutOfBounds(Health h, float dt)
        {
            var p = h.Ragdoll.Pelvis.position;
            if (p.y < KillDepth) return true;
            // In the void, high above every floor (stood on a wall), or lying on top of a wall or pillar.
            bool off = AreaAt(p) < 0 || p.y > DungeonLayout.WallHeight + 0.5f || (p.y > DungeonLayout.WallHeight - 0.3f && OnASolid(p));
            _outFor.TryGetValue(h, out float t);
            t = off ? t + dt : 0f;
            _outFor[h] = t;
            return t >= OutOfBoundsSeconds;
        }

        /// <summary>
        /// Skeletons that have left the dungeon (thrown over a wall, fallen through) die there, and
        /// a room whose skeletons are all dead or gone (destroyed without dying) is clear: no floor
        /// can be left unfinishable. Players who fell out are handed to <see cref="PlayerOutOfBounds"/>.
        /// </summary>
        void WatchTheLost(float dt)
        {
            for (int r = 0; r < _skeletons.Count; r++)
            {
                if (_cleared[r]) continue;
                bool anyLeft = false;
                foreach (var brain in _skeletons[r])
                {
                    if (brain == null) continue; // gone without dying: does not hold the room
                    var health = brain.GetComponent<Health>();
                    if (health == null || health.IsDead) continue;
                    if (OutOfBounds(health, dt))
                    {
                        Log($"lost skeleton={NameOf(brain)} room={r} at={FormatPos(health.Ragdoll.Pelvis.position)}: it dies");
                        var hit = new HitInfo { Part = Phazeless.Character.BodyPartId.Chest, Point = health.Ragdoll.Pelvis.position, Damage = 1e6f };
                        health.ApplyHit(in hit);
                        if (!health.IsDead) anyLeft = true; // (a hit it would not take: it stays counted)
                        continue;
                    }
                    anyLeft = true;
                }
                if (!anyLeft && _skeletons[r].Count > 0) Clear(r, immediately: false);
            }

            _scratchHealth.Clear();
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
                if (IsLivePlayer(all[i])) _scratchHealth.Add(all[i]);
            foreach (var h in _scratchHealth)
            {
                if (!OutOfBounds(h, dt)) continue;
                _outFor.Remove(h);
                Log($"lost player={NameOf(h)} at={FormatPos(h.Ragdoll.Pelvis.position)}: back to the start");
                PlayerOutOfBounds?.Invoke(h);
            }
            if (_outFor.Count > 64)
            {
                var gone = new List<Health>();
                foreach (var key in _outFor.Keys) if (key == null) gone.Add(key);
                foreach (var key in gone) _outFor.Remove(key);
            }
        }

        /// <summary>Is this point over a wall, an inner wall or a pillar (its top, give or take a body's width)?</summary>
        bool OnASolid(Vector3 p)
        {
            var flat = new Vector2(p.x, p.z);
            foreach (var s in Layout.Solids)
                if (s.Area.Inflated(0.3f).Contains(flat)) return true;
            return false;
        }

        static string FormatPos(Vector3 v) => System.FormattableString.Invariant($"{v.x:0.0},{v.y:0.0},{v.z:0.0}");

        void Update()
        {
            if (Layout == null || FollowsHost) return;
            WatchTheLost(Time.deltaTime);
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (!IsLivePlayer(h)) continue;
                var p = h.Ragdoll.Pelvis.position;
                var flat = new Vector2(p.x, p.z);
                for (int r = 0; r < Layout.Rooms.Count; r++)
                {
                    if (!Layout.Rooms[r].Interior.Contains(flat)) continue;
                    Wake(r);
                    if (r > FurthestRoom) FurthestRoom = r;
                }
                if (!_leaving && !Halted && World.ExitActive && Vector2.Distance(flat, Layout.Exit) <= DungeonLayout.ExitRadius)
                {
                    _leaving = true;
                    Log($"exit floor={Floor + 1} by={NameOf(h)}");
                }
            }
            // Any living player on the open exit takes the whole party down (see the class comment).
            if (_leaving && !NextFloor())
            {
                _leaving = false;
                World.SetExitActive(false); // the next floor could not be made: no retrying every frame
                NotifyStateChanged();
            }
        }

        bool IsLivePlayer(Health h) =>
            h != null && h.isActiveAndEnabled && !h.IsDead && !h.IsReplica && h.Faction == Faction.Players &&
            h.gameObject.scene == gameObject.scene && h.Ragdoll != null && h.Ragdoll.Parts != null && h.Ragdoll.Parts.Length > 0;

        // ------------------------------------------------------------------ parts of the dungeon

        /// <summary>The room a point belongs to (see <see cref="DungeonLayout.AreaAt"/>), -1 outside.</summary>
        public int AreaAt(Vector3 p) => Layout == null ? -1 : Layout.AreaAt(new Vector2(p.x, p.z));

        /// <summary>Rooms joined by open doors share a part (a number); -1 for none.</summary>
        public int PartOf(int room)
        {
            if (room < 0 || room >= _region.Length) return -1;
            if (_regionsDirty)
            {
                _regionsDirty = false;
                for (int r = 0; r < _region.Length; r++) _region[r] = r;
                // The doors only join neighbours in the chain: a part is a run of rooms.
                for (int d = 0; d < World.Doors.Count; d++)
                {
                    var door = Layout.Doors[d];
                    if (World.Doors[d].IsPassable) _region[door.ToRoom] = _region[door.FromRoom];
                }
            }
            return _region[room];
        }

        /// <summary>True if both points are in the same part of the dungeon (nothing closed between them).</summary>
        public bool SamePart(Vector3 a, Vector3 b)
        {
            int pa = PartOf(AreaAt(a)), pb = PartOf(AreaAt(b));
            return pa >= 0 && pa == pb;
        }

        // ------------------------------------------------------------------ ISkeletonWorld

        /// <summary>
        /// How hard this run is (DifficultyTable): set when a run begins, from
        /// <see cref="DifficultyTable.Current"/> (the menu, the command line); a co-op client is told
        /// the host's. A run begun another way (a test) is «Спокойно» unless told otherwise.
        /// </summary>
        public Difficulty Level = Difficulty.Calm;

        /// <summary>The difficulty's row for the present floor: what its enemies are made (host and offline). FreeAim: always «Спокойно».</summary>
        public DifficultyRow DifficultyNow => CombatSettings.CurrentMode == CombatMode.Committed ? DifficultyTable.Row(Level, Layout != null ? Layout.Parameters.Floor : 0) : DifficultyTable.Calm;

        /// <summary>
        /// The boss calls for help (its second phase, ISkeletonSummoner): weak skeletons beside it,
        /// in its room, which is awake. They count for the room as the others do. Host and offline only.
        /// </summary>
        public int Summon(SkeletonBrain caller, int count)
        {
            if (FollowsHost || Layout == null || caller == null || !_homeRoom.TryGetValue(caller, out int r) || r < 0 || r >= Layout.Rooms.Count) return 0;
            var room = Layout.Rooms[r];
            var at = caller.GetComponent<Phazeless.Character.ActiveRagdoll>().Pelvis.position;
            var forward = caller.transform.forward;
            int made = 0;
            for (int k = 0; k < count; k++)
            {
                var feet = NearestFloor(at + Quaternion.Euler(0f, k % 2 == 0 ? 100f : -100f, 0f) * forward * SummonApart);
                var face = caller.Target != null ? caller.Target.Ragdoll.Pelvis.position - feet : forward;
                face.y = 0f;
                int index = room.EnemySpawns.Count + _summoned++;
                var brain = MakeEnemy(room, index, feet, face.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(face) : Quaternion.identity,
                    DungeonRandom.Derive(Layout.Seed, r + 300, index), EnemyKind.Skeleton);
                if (brain == null) continue;
                var health = brain.GetComponent<Health>();
                health.MaxHealth *= SummonedHealth;
                _skeletons[r].Add(brain);
                made++;
                Log($"summoned skeleton={NameOf(brain)} room={r}");
            }
            if (made > 0) Physics.SyncTransforms();
            return made;
        }

        /// <summary>Metres from the boss at which its help comes, and its share of a skeleton's health.</summary>
        const float SummonApart = 2.6f, SummonedHealth = 0.5f;
        int _summoned;

        /// <summary>
        /// The boss of a room that wakes is made for the players there are (host and offline): its
        /// health times 1 + this for every player beyond the first. «Спокойно»: as before (not at all).
        /// </summary>
        public const float BossHealthPerPlayer = 0.6f;

        void ScaleTheBoss(int room)
        {
            if (Layout == null || room != Layout.BossRoom || !DifficultyNow.Presses || room >= _skeletons.Count) return;
            int players = 0;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h != null && h.isActiveAndEnabled && !h.IsReplica && h.Faction == Faction.Players && h.gameObject.scene == gameObject.scene) players++;
            }
            if (players <= 1) return;
            foreach (var s in _skeletons[room])
            {
                if (s == null || !Enemies.Of(s.Kind).IsBoss) continue;
                var health = s.GetComponent<Health>();
                if (health.Current < health.MaxHealth) continue; // (already hurt: as it is)
                health.MaxHealth *= 1f + BossHealthPerPlayer * (players - 1);
                Log($"boss health={health.MaxHealth:F0} for players={players}");
            }
        }

        /// <summary>The elite trait of the enemy at this place of this floor (EnemyMix.EliteAt), by the difficulty's row; host and offline.</summary>
        public EliteTrait EliteFor(int room, int index, EnemyKind kind) =>
            Layout == null || room < 0 || room >= Layout.Rooms.Count || index >= Layout.Rooms[room].EnemySpawns.Count ? EliteTrait.None
            : EnemyMix.EliteAt(Layout, room, index, kind, DifficultyNow);

        public bool TargetInDoorway(SkeletonBrain skeleton, Vector3 target, out Vector3 mouth, out Vector3 inward)
        {
            mouth = inward = Vector3.zero;
            if (Layout == null || skeleton == null || !_homeRoom.TryGetValue(skeleton, out int home) || home < 0 || home >= Layout.Rooms.Count) return false;
            var room = Layout.Rooms[home];
            var at = new Vector2(target.x, target.z);
            for (int k = 0; k < 2; k++)
            {
                int index = k == 0 ? room.EntryDoor : room.ExitDoor;
                if (index < 0 || index >= Layout.Doors.Count) continue;
                var door = Layout.Doors[index];
                // In the passage, or a step out of it into the room.
                if (!door.Corridor.Contains(at, -DoorwayMargin)) continue;
                var way = Directions.Vector(door.Direction);
                bool beyond = door.ToRoom == home;
                var m = beyond ? door.Beyond : door.InFrontOf;
                mouth = new Vector3(m.x, 0f, m.y);
                inward = beyond ? new Vector3(way.x, 0f, way.y) : new Vector3(-way.x, 0f, -way.y);
                return true;
            }
            return false;
        }

        /// <summary>Metres beyond a doorway's passage (into the rooms) that still count as standing in it.</summary>
        const float DoorwayMargin = 0.6f;

        public bool MayTarget(SkeletonBrain skeleton, Health candidate)
        {
            if (Layout == null || skeleton == null || candidate == null || Halted) return false;
            var self = skeleton.GetComponent<Phazeless.Character.ActiveRagdoll>().Pelvis.position;
            if (!_homeRoom.TryGetValue(skeleton, out int home)) home = AreaAt(self);
            if (!IsAwake(home)) return false;
            int here = AreaAt(self);
            if (here < 0) here = home;
            int there = AreaAt(candidate.Ragdoll.Pelvis.position);
            return there >= 0 && PartOf(here) == PartOf(there);
        }

        public bool TryGetWaypoint(SkeletonBrain skeleton, Vector3 from, Vector3 to, out Vector3 waypoint)
        {
            waypoint = to;
            if (!PathFinding || Nav == null) return false;
            float now = Time.time;
            _ways.TryGetValue(skeleton, out var way);
            bool stale = now - way.At >= RepathSeconds || (to - way.To).sqrMagnitude > 0.75f * 0.75f ||
                         (way.Has && Flat(way.Point - from) < 0.5f);
            if (stale)
            {
                way.At = now;
                way.To = to;
                way.Has = Nav.TryGetNextWaypoint(new Vector2(from.x, from.z), new Vector2(to.x, to.z), out var p);
                way.Point = new Vector3(p.x, from.y, p.y);
                _ways[skeleton] = way;
            }
            waypoint = new Vector3(way.Point.x, from.y, way.Point.z);
            return way.Has;
        }

        static float Flat(Vector3 v) => new Vector2(v.x, v.z).magnitude;

        /// <summary>One line in the log for each thing that happens in the dungeon (the build's scripts read them).</summary>
        // Kicks and slams say what they did in the same log (the moves live in Combat, which knows no dungeon).
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void LogMoves() => Phazeless.Combat.PlayerMoves.DungeonLog = Log;

        public static void Log(string message) =>
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessDungeon] " + message);
    }
}
