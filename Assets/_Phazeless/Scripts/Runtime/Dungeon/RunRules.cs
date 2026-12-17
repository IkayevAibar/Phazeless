using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>Where a run stands. The numbers go over the wire.</summary>
    public enum RunPhase : byte
    {
        Playing = 0,
        /// <summary>The boss is dead.</summary>
        Won = 1,
        /// <summary>Every player was down at once (alone: the player died).</summary>
        Lost = 2,
    }

    /// <summary>What put a player down last. The numbers go over the wire.</summary>
    public enum DownCause : byte
    {
        None = 0,
        /// <summary>An enemy's blow (<see cref="PlayerRunStats.KillerKind"/> says which kind).</summary>
        Enemy = 1,
        /// <summary>Another player's blow (<see cref="PlayerRunStats.KillerSlot"/> says whose).</summary>
        Player = 2,
        /// <summary>Anything else: no blow said who.</summary>
        Other = 3,
    }

    /// <summary>
    /// The numbers of a run that the players have not decided (Aibar approved the rules: alone,
    /// death ends the run; in co-op a fallen player is down and can be raised, and the run ends
    /// when all are down at once; a last floor with a boss whose death wins it). Each is a
    /// default chosen by Claude, kept here by name (and on <see cref="RunRules"/> per run, for
    /// tests), and listed in STATUS.md.
    /// </summary>
    public static class RunDefaults
    {
        /// <summary>Floors in a run; the last is the boss's.</summary>
        public const int Floors = 5;
        /// <summary>Seconds a friend must hold the raise key next to one who is down.</summary>
        public const float RaiseSeconds = 4f;
        /// <summary>The share of full health one gets up with when raised (each pool).</summary>
        public const float RaiseHealthFraction = 0.4f;
        /// <summary>Metres between the two pelvises within which a raise goes on.</summary>
        public const float RaiseRadius = 1.6f;
        /// <summary>Raises a player may get in a run; 0: no limit.</summary>
        public const int MaxRaisesPerPlayer = 0;
        /// <summary>Seconds from the moment everybody is down (alone: the death) to the end of the run: the fall is seen.</summary>
        public const float LoseDelay = 2.5f;
        /// <summary>Seconds from the boss's death to the end of the run.</summary>
        public const float WinDelay = 2.5f;
        /// <summary>
        /// Whoever is down gets up with the rest on the next floor (the players are made anew
        /// there, with full health): not a number, but a default all the same, written here so it is found.
        /// </summary>
        public const bool DownGetUpOnTheNextFloor = true;
    }

    /// <summary>One player's numbers in a run. Index: the co-op slot (0 the host; alone 0).</summary>
    public struct PlayerRunStats
    {
        /// <summary>Was in the run at some time.</summary>
        public bool Present;
        public int Kills, Raises, Downs;
        public DownCause Cause;
        public EnemyKind KillerKind;
        public int KillerSlot;
    }

    /// <summary>A raise going on: who is down, who raises, how far it has come (0..1). Slots, for the wire and the screen.</summary>
    public struct RaiseShown
    {
        public int DownSlot, RaiserSlot;
        public float Progress;
    }

    /// <summary>Everything a run's end screen shows, and what a co-op client is told of the run.</summary>
    public sealed class RunRecord
    {
        public const int Slots = 4;
        public RunPhase Phase;
        public int Seed;
        /// <summary>Floors in this run (the last is the boss's).</summary>
        public int Floors;
        /// <summary>The deepest floor reached, 1 for the first.</summary>
        public int FloorReached;
        /// <summary>Seconds played (the pause stops it).</summary>
        public float Seconds;
        public readonly PlayerRunStats[] Players = new PlayerRunStats[Slots];

        public int TotalKills
        {
            get
            {
                int n = 0;
                foreach (var p in Players) n += p.Kills;
                return n;
            }
        }

        public void Reset(int seed, int floors)
        {
            Phase = RunPhase.Playing;
            Seed = seed;
            Floors = floors;
            FloorReached = 0;
            Seconds = 0f;
            for (int i = 0; i < Slots; i++) Players[i] = new PlayerRunStats { KillerSlot = -1 };
        }

        public void CopyFrom(RunRecord o)
        {
            Phase = o.Phase;
            Seed = o.Seed;
            Floors = o.Floors;
            FloorReached = o.FloorReached;
            Seconds = o.Seconds;
            for (int i = 0; i < Slots; i++) Players[i] = o.Players[i];
        }
    }

    /// <summary>
    /// The run: its end and what is counted on the way. Sits next to <see cref="DungeonRun"/> (which
    /// keeps the rules of the rooms) and decides, offline and on a co-op host, while the run is not
    /// only shown for another peer (<see cref="Authority"/>); a co-op client is told the
    /// <see cref="Record"/> and the raises going on (<see cref="ApplyShown"/>), and shows them.
    ///
    ///  - A player whose health is gone is down: it lies there and does not get up by itself (the
    ///    dungeon's players have no respawn delay). When every player is down at once the run is
    ///    lost, <see cref="RunDefaults.LoseDelay"/> later; alone, that is the death of the player.
    ///  - A living player who holds the raise key (<see cref="CharacterIntent.Raise"/>) next to one
    ///    who is down raises it in <see cref="RaiseSeconds"/>; it gets up with
    ///    <see cref="RaiseHealthFraction"/> of its health and keeps what it had. The raiser being hit,
    ///    going down or limp, letting go of the key or moving away stops it, and what was done is
    ///    lost; after a hit the key must be let go before it counts again.
    ///  - The boss's death wins the run (<see cref="RunDefaults.WinDelay"/> later).
    ///  - Once over, the run is over: nothing that happens after changes it, the rooms do nothing
    ///    any more (<see cref="DungeonRun.Halted"/>), and only <see cref="Restart"/> begins another.
    /// Who the players are is the <see cref="CharacterRegistry"/>'s living and dead characters of
    /// the players' side in this scene, as for the rooms; <see cref="SlotOf"/> says which slot
    /// each counts under (co-op: its player slot, set by the network side).
    /// </summary>
    [DefaultExecutionOrder(40)]
    public sealed class RunRules : MonoBehaviour
    {
        public DungeonRun Run;
        public int Floors = RunDefaults.Floors;
        public float RaiseSeconds = RunDefaults.RaiseSeconds;
        public float RaiseHealthFraction = RunDefaults.RaiseHealthFraction;
        public float RaiseRadius = RunDefaults.RaiseRadius;
        public int MaxRaisesPerPlayer = RunDefaults.MaxRaisesPerPlayer;
        public float LoseDelay = RunDefaults.LoseDelay;
        public float WinDelay = RunDefaults.WinDelay;

        /// <summary>The slot a player counts under (0..3). Offline everybody is 0.</summary>
        public System.Func<Health, int> SlotOf = _ => 0;
        /// <summary>How fast this player raises a friend (1: in <see cref="RaiseSeconds"/>). Null: 1 for all. (A run's upgrade, see <see cref="RunRewards"/>.)</summary>
        public System.Func<Health, float> RaiseRate;
        /// <summary>True while a co-op session is on (only what is said changes; the rules do not).</summary>
        public bool Coop { get; set; }

        /// <summary>This peer decides (offline or a co-op host); false while it follows a host.</summary>
        public bool Authority => Run != null && !Run.FollowsHost;
        public RunRecord Record { get; } = new RunRecord();
        public RunPhase Phase => Record.Phase;
        public bool IsOver => Record.Phase != RunPhase.Playing;
        /// <summary>The boss is dead: the run is won, whatever happens before the screen comes.</summary>
        public bool BossDown { get; private set; }
        /// <summary>The raises going on now (on a client: as told).</summary>
        public IReadOnlyList<RaiseShown> Raises => _shown;
        /// <summary>Raises begun and finished in this run, and those that were stopped (for tests and the log).</summary>
        public int RaisesStarted { get; private set; }
        public int RaisesInterrupted { get; private set; }

        /// <summary>Something a client must be told changed (the phase, a number, a raise): see <see cref="Record"/>, <see cref="Raises"/>.</summary>
        public event System.Action<RunRules> Changed;
        /// <summary>The run is over (once per run).</summary>
        public event System.Action<RunRules> Over;
        /// <summary>A new run has begun (<see cref="Restart"/>): its numbers are nothing yet.</summary>
        public event System.Action<RunRules> Restarted;
        /// <summary>A player's blow was the last on an enemy that died: (the player, the enemy). Decided here only (offline, the host).</summary>
        public event System.Action<Health, Health> Killed;
        /// <summary>Somebody who may (alone, or the host) asked for a new run: whoever made the run starts it.</summary>
        public event System.Action<RunRules> NewRunAsked;

        struct Raising
        {
            public Health Raiser;
            public float Progress;
        }

        readonly Dictionary<Health, Raising> _raising = new Dictionary<Health, Raising>();
        readonly HashSet<Health> _mustLetGo = new HashSet<Health>();
        readonly HashSet<Health> _hooked = new HashSet<Health>();
        readonly Dictionary<Health, Health> _lastStruckBy = new Dictionary<Health, Health>();
        readonly List<Health> _players = new List<Health>();
        readonly List<RaiseShown> _shown = new List<RaiseShown>();
        readonly List<Health> _scratch = new List<Health>();
        float _allDownFor, _winIn = -1f;
        bool _changed;

        void Awake()
        {
            if (Run == null) Run = GetComponent<DungeonRun>();
            Record.Reset(Run != null ? Run.Seed : 0, Floors);
        }

        void OnEnable()
        {
            if (Run == null) Run = GetComponent<DungeonRun>();
            if (Run != null) Run.FloorStarted += OnFloorStarted;
        }

        void OnDisable()
        {
            if (Run != null) Run.FloorStarted -= OnFloorStarted;
        }

        void OnFloorStarted(DungeonRun run)
        {
            // A new floor: everybody is made anew (and so up again); what was going on is over.
            _raising.Clear();
            _mustLetGo.Clear();
            _allDownFor = 0f;
            if (!Authority) return;
            int floor = run.Floor + 1;
            if (floor > Record.FloorReached)
            {
                Record.FloorReached = floor;
                MarkChanged();
            }
        }

        /// <summary>A new run from <paramref name="seed"/>: every number back to nothing. The floor is the caller's to build.</summary>
        public void Restart(int seed)
        {
            Record.Reset(seed, Floors);
            BossDown = false;
            _winIn = -1f;
            _allDownFor = 0f;
            _raising.Clear();
            _mustLetGo.Clear();
            _lastStruckBy.Clear();
            _shown.Clear();
            RaisesStarted = RaisesInterrupted = 0;
            if (Run != null) Run.Halted = false;
            DungeonRun.Log($"run begins seed={seed} floors={Floors}");
            MarkChanged();
            Restarted?.Invoke(this);
        }

        /// <summary>
        /// A session is over and this peer plays on alone: its own numbers (those of
        /// <paramref name="slot"/>) become the offline player's, the others go, and no raise goes on.
        /// </summary>
        public void KeepOnly(int slot)
        {
            slot = Mathf.Clamp(slot, 0, RunRecord.Slots - 1);
            var mine = Record.Players[slot];
            for (int i = 0; i < RunRecord.Slots; i++) Record.Players[i] = new PlayerRunStats { KillerSlot = -1 };
            Record.Players[0] = mine;
            _raising.Clear();
            _shown.Clear();
            _mustLetGo.Clear();
            _allDownFor = 0f;
            if (Run != null) Run.Halted = IsOver;
        }

        /// <summary>The end screen's button: alone or as the host, a new run (whoever made the run hears it).</summary>
        public void AskForNewRun()
        {
            if (!IsOver || !Authority) return;
            NewRunAsked?.Invoke(this);
        }

        /// <summary>A co-op client: the run as the host has it.</summary>
        public void ApplyShown(RunRecord record, List<RaiseShown> raises)
        {
            bool ended = !IsOver && record.Phase != RunPhase.Playing;
            Record.CopyFrom(record);
            _shown.Clear();
            if (raises != null) _shown.AddRange(raises);
            if (Run != null) Run.Halted = IsOver;
            if (ended)
            {
                DungeonRun.Log($"run over (as the host says) result={(Record.Phase == RunPhase.Won ? "won" : "lost")} floor={Record.FloorReached} seconds={Record.Seconds:F1}");
                Over?.Invoke(this);
            }
        }

        void MarkChanged() => _changed = true;

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (Run == null) return;
            if (!Authority)
            {
                // A client counts the time between the host's words, for the screen.
                if (!IsOver) Record.Seconds += Time.deltaTime;
                return;
            }
            HookCharacters();
            ListPlayers();
            if (!IsOver)
            {
                Record.Seconds += Time.deltaTime;
                foreach (var p in _players)
                {
                    int slot = Slot(p);
                    if (!Record.Players[slot].Present)
                    {
                        Record.Players[slot].Present = true;
                        MarkChanged();
                    }
                }
                Raise(Time.deltaTime);
                WatchTheEnd(Time.deltaTime);
            }
            if (_changed)
            {
                _changed = false;
                Changed?.Invoke(this);
            }
        }

        int Slot(Health h) => Mathf.Clamp(SlotOf != null ? SlotOf(h) : 0, 0, RunRecord.Slots - 1);

        bool IsPlayer(Health h) =>
            h != null && h.isActiveAndEnabled && !h.IsReplica && h.Faction == Faction.Players && h.gameObject.scene == gameObject.scene &&
            h.Ragdoll != null && h.Ragdoll.Parts != null && h.Ragdoll.Parts.Length > 0;

        void ListPlayers()
        {
            _players.Clear();
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
                if (IsPlayer(all[i])) _players.Add(all[i]);
        }

        void HookCharacters()
        {
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.IsReplica || h.gameObject.scene != gameObject.scene || !_hooked.Add(h)) continue;
                h.Damaged += (hit, dmg) => OnDamaged(h, in hit);
                h.Died += () => OnDied(h);
            }
            if (_hooked.Count > 256)
            {
                _hooked.RemoveWhere(x => x == null);
                _scratch.Clear();
                foreach (var key in _lastStruckBy.Keys) if (key == null) _scratch.Add(key);
                foreach (var key in _scratch) _lastStruckBy.Remove(key);
            }
        }

        void OnDamaged(Health h, in HitInfo hit)
        {
            if (h == null) return;
            var by = hit.Attacker != null ? hit.Attacker.GetComponentInParent<Health>() : null;
            if (by != null && by != h) _lastStruckBy[h] = by;
            else _lastStruckBy.Remove(h);
            // A blow on whoever raises stops the raise, and the key must be let go first.
            Health stopped = null;
            foreach (var pair in _raising)
                if (pair.Value.Raiser == h) { stopped = pair.Key; break; }
            if (stopped != null)
            {
                _raising.Remove(stopped);
                _mustLetGo.Add(h);
                RaisesInterrupted++;
                DungeonRun.Log($"raise stopped down={NameOf(stopped)} by={NameOf(h)}: struck");
                MarkChanged();
            }
        }

        void OnDied(Health h)
        {
            if (h == null || IsOver || !Authority) return;
            _lastStruckBy.TryGetValue(h, out var by);
            if (h.Faction == Faction.Players)
            {
                int slot = Slot(h);
                var stats = Record.Players[slot];
                stats.Present = true;
                stats.Downs++;
                stats.KillerSlot = -1;
                if (by != null && by.Faction == Faction.Players) { stats.Cause = DownCause.Player; stats.KillerSlot = Slot(by); }
                else if (by != null && by.Ragdoll != null && by.Ragdoll.Enemy.HasValue) { stats.Cause = DownCause.Enemy; stats.KillerKind = by.Ragdoll.Enemy.Value; }
                else stats.Cause = DownCause.Other;
                Record.Players[slot] = stats;
                // Whatever it was raising, it raises no more.
                Health stopped = null;
                foreach (var pair in _raising)
                    if (pair.Value.Raiser == h) { stopped = pair.Key; break; }
                if (stopped != null) { _raising.Remove(stopped); RaisesInterrupted++; }
                _raising.Remove(h);
                DungeonRun.Log($"down player={NameOf(h)} slot={slot} cause={stats.Cause}{(stats.Cause == DownCause.Enemy ? " by=" + Enemies.Of(stats.KillerKind).Name : stats.Cause == DownCause.Player ? " by=slot" + stats.KillerSlot : "")}");
                MarkChanged();
                return;
            }
            // An enemy: the player whose blow was the last is its killer.
            if (by != null && by.Faction == Faction.Players && h.Faction != Faction.Players)
            {
                int slot = Slot(by);
                Record.Players[slot].Kills++;
                Record.Players[slot].Present = true;
                MarkChanged();
                Killed?.Invoke(by, h);
            }
            if (h.Ragdoll != null && h.Ragdoll.Enemy.HasValue && Enemies.Of(h.Ragdoll.Enemy.Value).IsBoss && !BossDown)
            {
                BossDown = true;
                _winIn = WinDelay;
                DungeonRun.Log($"boss down kind={Enemies.Of(h.Ragdoll.Enemy.Value).Name}{(by != null && by.Faction == Faction.Players ? " by=" + NameOf(by) : "")}");
            }
        }

        bool HoldsRaise(Health h)
        {
            if (!h.TryGetComponent<CharacterIntentDriver>(out var driver)) return false;
            return driver.LastIntent.Raise && Time.frameCount - driver.LastApplyFrame <= 2;
        }

        bool CanRaise(Health h) => !h.IsDead && h.Ragdoll != null && !h.Ragdoll.IsLimp && HoldsRaise(h) && !_mustLetGo.Contains(h);

        static float Between(Health a, Health b) => Vector3.Distance(a.Ragdoll.Pelvis.position, b.Ragdoll.Pelvis.position);

        void Raise(float dt)
        {
            // Let go of the key: it may raise again.
            _scratch.Clear();
            foreach (var h in _mustLetGo) if (h == null || !HoldsRaise(h)) _scratch.Add(h);
            foreach (var h in _scratch) _mustLetGo.Remove(h);

            bool any = _raising.Count > 0;
            foreach (var down in _players)
            {
                if (!down.IsDead) { _raising.Remove(down); continue; }
                _raising.TryGetValue(down, out var r);
                bool limited = MaxRaisesPerPlayer > 0 && Record.Players[Slot(down)].Downs > MaxRaisesPerPlayer;
                // Whoever raises now goes on, if it still may; else the nearest that would.
                if (r.Raiser == null || !CanRaise(r.Raiser) || Between(r.Raiser, down) > RaiseRadius || limited)
                {
                    if (r.Raiser != null)
                    {
                        RaisesInterrupted++;
                        DungeonRun.Log($"raise stopped down={NameOf(down)} by={NameOf(r.Raiser)} at={r.Progress:F2}");
                    }
                    r = default;
                    if (!limited)
                    {
                        float best = RaiseRadius;
                        foreach (var p in _players)
                        {
                            if (p == down || !CanRaise(p) || IsRaising(p, except: down)) continue;
                            float d = Between(p, down);
                            if (d <= best) { best = d; r.Raiser = p; }
                        }
                    }
                    if (r.Raiser == null) { _raising.Remove(down); continue; }
                    RaisesStarted++;
                    DungeonRun.Log($"raise begins down={NameOf(down)} by={NameOf(r.Raiser)}");
                }
                float rate = RaiseRate != null ? Mathf.Max(0.1f, RaiseRate(r.Raiser)) : 1f;
                r.Progress += dt * rate / Mathf.Max(0.05f, RaiseSeconds);
                if (r.Progress >= 1f)
                {
                    _raising.Remove(down);
                    _mustLetGo.Add(r.Raiser); // one at a time: the key again for the next
                    int by = Slot(r.Raiser);
                    Record.Players[by].Raises++;
                    down.Revive(RaiseHealthFraction);
                    DungeonRun.Log($"raised player={NameOf(down)} by={NameOf(r.Raiser)} hp={down.Current:F1}");
                    MarkChanged();
                    continue;
                }
                _raising[down] = r;
            }
            // Those who are no more (left the session) raise nothing and are raised by nobody.
            _scratch.Clear();
            foreach (var pair in _raising) if (pair.Key == null || !_players.Contains(pair.Key) || pair.Value.Raiser == null || !_players.Contains(pair.Value.Raiser)) _scratch.Add(pair.Key);
            foreach (var k in _scratch) _raising.Remove(k);

            _shown.Clear();
            foreach (var pair in _raising)
                _shown.Add(new RaiseShown { DownSlot = Slot(pair.Key), RaiserSlot = Slot(pair.Value.Raiser), Progress = pair.Value.Progress });
            if (any || _raising.Count > 0) MarkChanged();
        }

        bool IsRaising(Health who, Health except)
        {
            foreach (var pair in _raising)
                if (pair.Key != except && pair.Value.Raiser == who) return true;
            return false;
        }

        /// <summary>How far the raise of <paramref name="down"/> has come (0..1), and by whom; false if nobody raises it.</summary>
        public bool RaiseOf(Health down, out Health raiser, out float progress)
        {
            raiser = null;
            progress = 0f;
            if (down == null || !_raising.TryGetValue(down, out var r)) return false;
            raiser = r.Raiser;
            progress = r.Progress;
            return true;
        }

        void WatchTheEnd(float dt)
        {
            if (BossDown)
            {
                _winIn -= dt;
                if (_winIn <= 0f) End(RunPhase.Won);
                return;
            }
            int alive = 0;
            foreach (var p in _players) if (!p.IsDead) alive++;
            if (_players.Count > 0 && alive == 0)
            {
                _allDownFor += dt;
                if (_allDownFor >= LoseDelay) End(RunPhase.Lost);
            }
            else _allDownFor = 0f;
        }

        /// <summary>Everybody who is here is down, and has been for this long (0: somebody is up).</summary>
        public float AllDownFor => _allDownFor;

        void End(RunPhase phase)
        {
            if (IsOver) return;
            Record.Phase = phase;
            if (Run != null && Run.Floor + 1 > Record.FloorReached) Record.FloorReached = Run.Floor + 1;
            _raising.Clear();
            _shown.Clear();
            if (Run != null) Run.Halted = true;
            DungeonRun.Log($"run over result={(phase == RunPhase.Won ? "won" : "lost")} floor={Record.FloorReached} of={Record.Floors} seconds={Record.Seconds:F1} kills={Record.TotalKills} seed={Record.Seed}");
            MarkChanged();
            Over?.Invoke(this);
        }

        /// <summary>For tests and tools: end the run now.</summary>
        internal void EndForTests(RunPhase phase) => End(phase);

        static string NameOf(Component c)
        {
            if (c == null) return "?";
            var t = c.transform;
            return t.name == "Body" && t.parent != null ? t.parent.name.Replace(' ', '_') : t.name.Replace(' ', '_');
        }
    }
}
