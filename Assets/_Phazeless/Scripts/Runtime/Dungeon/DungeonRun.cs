using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Plays a dungeon: builds a floor from (seed, parameters), puts a skeleton on every enemy
    /// spawn point, and runs the rules of the rooms.
    ///  - A room's skeletons stay idle until a player walks into the room (or one of them is hurt);
    ///    then they fight whoever of the players is in the same part of the dungeon, that is in
    ///    rooms joined to theirs by open doors, and never anyone behind a closed door or a wall
    ///    (<see cref="MayTarget"/>).
    ///  - Door i, between room i and room i + 1, opens once every skeleton of room i is dead
    ///    (at once for a room without any: the first). Skeletons here stay dead.
    ///  - Once the last room is clear its exit is open; a player who steps onto it starts the
    ///    next floor: a new layout from the next seed. The old floor goes.
    ///  - Skeletons find their way round walls and through open doors on a
    ///    <see cref="DungeonNavGrid"/> (<see cref="TryGetWaypoint"/>).
    /// Who the players are is not its business: it reads them from <see cref="CharacterRegistry"/>
    /// (living characters of the players' side in this scene), and whoever made them moves them
    /// when a floor starts (<see cref="FloorStarted"/>).
    /// </summary>
    public sealed class DungeonRun : MonoBehaviour, ISkeletonWorld
    {
        [Tooltip("Seed of the first floor; floor n uses Seed + n.")]
        public int Seed = 1;
        public DungeonParameters Parameters = DungeonParameters.Default;
        [Tooltip("Off: skeletons walk straight at their targets with their own steering only, as in the sandbox (for comparison).")]
        public bool PathFinding = true;
        [Tooltip("Metres. A dungeon skeleton's aggro and leash ranges: the rooms decide whom it fights, not the distance.")]
        public float SkeletonRange = 60f;
        [Tooltip("Health of a dungeon skeleton.")]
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
        /// <summary>The furthest room a player has walked into on this floor.</summary>
        public int FurthestRoom { get; private set; }
        public bool ExitOpen => World != null && World.ExitActive;

        public event System.Action<DungeonRun> FloorStarted;
        public event System.Action<int> RoomWoke;
        public event System.Action<int> RoomCleared;
        public event System.Action<int, bool> DoorChanged;
        public event System.Action<SkeletonBrain> SkeletonDied;

        readonly List<List<SkeletonBrain>> _skeletons = new List<List<SkeletonBrain>>();
        readonly Dictionary<SkeletonBrain, int> _homeRoom = new Dictionary<SkeletonBrain, int>();
        readonly Dictionary<SkeletonBrain, Waypoint> _ways = new Dictionary<SkeletonBrain, Waypoint>();
        bool[] _awake = new bool[0];
        bool[] _cleared = new bool[0];
        int[] _region = new int[0];
        bool _regionsDirty = true;
        bool _leaving;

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

        /// <summary>Throw away the present floor (if any) and build floor <paramref name="floor"/>.</summary>
        public void StartFloor(int floor)
        {
            ClearFloor();
            var p = Parameters;
            p.Floor = floor;
            Begin(floor, DungeonGenerator.Generate(SeedOf(floor), p));
        }

        /// <summary>Throw away the present floor (if any) and play this layout as floor <paramref name="floor"/> (for layouts made by hand: tests, tools).</summary>
        public void StartWithLayout(DungeonLayout layout, int floor = 0)
        {
            ClearFloor();
            Begin(floor, layout);
        }

        void Begin(int floor, DungeonLayout layout)
        {
            Floor = floor;
            Layout = layout;
            if (Modules == null) Modules = new PrimitiveDungeonModules();
            World = DungeonBuilder.Build(Layout, Modules, transform);
            Nav = new DungeonNavGrid(Layout, doorsClosed: true);
            int rooms = Layout.Rooms.Count;
            _awake = new bool[rooms];
            _cleared = new bool[rooms];
            _region = new int[rooms];
            _regionsDirty = true;
            FurthestRoom = 0;
            _leaving = false;
            foreach (var door in World.Doors) door.Changed += OnDoorChanged;

            for (int r = 0; r < rooms; r++)
            {
                var list = new List<SkeletonBrain>();
                _skeletons.Add(list);
                var room = Layout.Rooms[r];
                for (int i = 0; i < room.EnemySpawns.Count; i++) list.Add(MakeSkeleton(room, i));
            }
            Physics.SyncTransforms();
            // A room without enemies is clear from the start: its door is open at once.
            for (int r = 0; r < rooms; r++)
                if (_skeletons[r].Count == 0) Clear(r, immediately: true);
            Log($"floor={floor + 1} seed={Layout.Seed} rooms={rooms} enemies={Layout.EnemyCount} signature={Layout.Signature:X8}");
            FloorStarted?.Invoke(this);
        }

        /// <summary>The next floor, from the next seed.</summary>
        public void NextFloor() => StartFloor(Floor + 1);

        void ClearFloor()
        {
            foreach (var list in _skeletons)
                foreach (var s in list)
                    if (s != null) s.World = null;
            _skeletons.Clear();
            _homeRoom.Clear();
            _ways.Clear();
            if (World != null)
            {
                // Out of the physics world at once (Destroy acts at the end of the frame).
                World.gameObject.SetActive(false);
                Destroy(World.gameObject);
                World = null;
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

        SkeletonBrain MakeSkeleton(RoomLayout room, int index)
        {
            var at = room.EnemySpawns[index];
            var feet = new Vector3(at.x, 0f, at.y);
            var face = room.EnemiesFace - at;
            var go = new GameObject($"Skeleton {room.Index}.{index + 1}");
            go.transform.SetParent(World.transform, false);
            go.transform.SetPositionAndRotation(feet, face.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(new Vector3(face.x, 0f, face.y)) : Quaternion.identity);
            var brain = SkeletonBuilder.Build(go, DungeonRandom.Derive(Layout.Seed, room.Index, index), SkeletonHealth);
            brain.AggroRange = SkeletonRange;
            brain.LeashRange = SkeletonRange;
            brain.World = this;
            var health = go.GetComponent<Health>();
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
            Log($"died skeleton={brain.name} room={room}");
            SkeletonDied?.Invoke(brain);
            foreach (var s in _skeletons[room])
                if (s != null && !s.GetComponent<Health>().IsDead) return;
            Clear(room, immediately: false);
        }

        void Clear(int room, bool immediately)
        {
            if (_cleared[room]) return;
            _cleared[room] = true;
            if (!immediately) Log($"cleared room={room}");
            RoomCleared?.Invoke(room);
            var r = Layout.Rooms[room];
            if (r.ExitDoor >= 0) World.Doors[r.ExitDoor].SetOpen(true, immediately);
            else if (room == Layout.Rooms.Count - 1) World.SetExitActive(true);
        }

        public bool IsCleared(int room) => room >= 0 && room < _cleared.Length && _cleared[room];
        public bool IsAwake(int room) => room >= 0 && room < _awake.Length && _awake[room];

        /// <summary>Wake a room's skeletons (a player walked in, or one of them was hurt).</summary>
        public void Wake(int room)
        {
            if (room < 0 || room >= _awake.Length || _awake[room]) return;
            _awake[room] = true;
            Log($"woke room={room}");
            RoomWoke?.Invoke(room);
        }

        void OnDoorChanged(DungeonDoor door, bool open)
        {
            Nav?.SetDoorOpen(door.Index, open);
            _regionsDirty = true;
            foreach (var key in new List<SkeletonBrain>(_ways.Keys)) _ways[key] = default;
            Log($"door={door.Index} open={open}");
            DoorChanged?.Invoke(door.Index, open);
        }

        void Update()
        {
            if (Layout == null) return;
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
                if (!_leaving && World.ExitActive && Vector2.Distance(flat, Layout.Exit) <= DungeonLayout.ExitRadius)
                {
                    _leaving = true;
                    Log($"exit floor={Floor + 1} by={h.name}");
                }
            }
            if (_leaving) NextFloor();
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
                    if (World.Doors[d].IsOpen) _region[door.ToRoom] = _region[door.FromRoom];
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

        public bool MayTarget(SkeletonBrain skeleton, Health candidate)
        {
            if (Layout == null || skeleton == null || candidate == null) return false;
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
        public static void Log(string message) =>
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", "[PhazelessDungeon] " + message);
    }
}
