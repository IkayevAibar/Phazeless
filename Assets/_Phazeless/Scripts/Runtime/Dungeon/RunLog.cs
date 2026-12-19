using System;
using System.Collections.Generic;
using System.Globalization;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Writes every dungeon run to a file of its own, to be sent along with a video of it and read
    /// by a script (<c>Tools/run-stats/summarize_runs.py</c>): JSON Lines, one event per line, each
    /// with <c>t</c> (seconds of the run, the pause left out) and <c>wall</c> (the time of day, to
    /// the millisecond, to line it up with a video); and a short summary in Russian (.txt) when the
    /// run ends, also when it is left (to the menu, the game closed: <c>result=abandoned</c>).
    /// Where: <see cref="RunLogSettings"/>; the newest <see cref="RunLogSettings.KeepRuns"/> runs are kept.
    ///
    /// It only watches, as <see cref="Phazeless.Feedback.FeedbackHub"/> does, and from the same
    /// things every peer has: <see cref="Health.Damaged"/> and <see cref="Health.Died"/>,
    /// <see cref="Sword.Clashed"/>, the arms' swings, parries and guard, the rooms of the
    /// <see cref="DungeonRun"/>, the <see cref="RunRules"/>' phase, the rewards and the items. A
    /// co-op client writes what it knows (<c>role=client</c>): its own swings, the blows it is told
    /// of, but no drops or kills decided by the host. Nothing here throws into the game.
    /// </summary>
    [DefaultExecutionOrder(600)]
    public sealed partial class RunLog : MonoBehaviour
    {
        /// <summary>Seconds of the run between two "sample" lines.</summary>
        public const float SampleEvery = 1f;
        /// <summary>Seconds between flushes of the file (and at every death and the end).</summary>
        public const float FlushEvery = 2f;
        /// <summary>Metres from the local player within which a living, awake enemy means "in a fight" (and counts as "near" in a sample).</summary>
        public const float NearRadius = 8f;

        /// <summary>The network protocol's version, told by the network side (null: no network side in this build).</summary>
        public static int? Protocol;
        /// <summary>The build's commit, if whoever made the build told it (null: unknown).</summary>
        public static string Commit;

        public DungeonRun Run;
        public RunRules Rules;
        public RunRewards Rewards;
        public RewardScreen RewardScreen;
        /// <summary>This machine's own player.</summary>
        public Func<Health> Me;
        /// <summary>The -phazeless options this game was started with, without anything that looks like a path.</summary>
        public string[] Switches = new string[0];
        /// <summary>More facts for the run's first line (name, value), e.g. whether rewards are on.</summary>
        public Func<IEnumerable<KeyValuePair<string, string>>> Facts;

        /// <summary>The present (or last) run's event file, null if none is written.</summary>
        public string FilePath { get; private set; }
        public string SummaryPath { get; private set; }
        public RunLogTotals Totals { get; private set; } = new RunLogTotals();
        public bool RunOpen => _open;
        public float RunSeconds => _t;

        public string Role => Run != null && Run.FollowsHost ? "client" : Rules != null && Rules.Coop ? "host" : "solo";

        // ------------------------------------------------------------------ events of others

        static readonly List<RunLog> s_open = new List<RunLog>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_open.Clear();

        /// <summary>The names the log writes itself: an event of another's by one of these gets "custom_" in front.</summary>
        public static readonly HashSet<string> OwnEvents = new HashSet<string>
        {
            "run_begin", "run_end", "floor_begin", "floor_end", "body", "room_woke", "room_cleared", "boss_begin", "boss_end", "hit", "swing", "clash",
            "parry", "block", "guard_break", "knockdown", "death", "raised", "heal", "loot", "drop", "pickup", "reward_offer", "reward_choice", "sample",
        };

        /// <summary>
        /// Writes one event of the caller's own into the run's file, from anywhere, in one line:
        /// <code>
        /// RunLog.Record("dash", this);                         // who: any component of the character (or null)
        /// RunLog.Record("kick", this, "staggered", 0.4f);      // a word and a number about it
        /// RunLog.Record("wall_slam", victim, "skeleton3", 6.2f);
        /// RunLog.Record("hazard", health, "spikes", 12f);      // (the damage itself is already a "hit" line, by=null)
        /// RunLog.Record("boss_phase", warden, "2");
        /// RunLog.Record("difficulty", null, "hard");
        /// </code>
        /// The line is <c>{"t":..,"wall":..,"ev":"dash","who":"P1","kind":"player","detail":..,"value":..}</c>:
        /// <c>who</c> and <c>kind</c> are the log's own names for the character (as in its "hit" lines),
        /// <c>detail</c> and <c>value</c> are left out when not given. The summary (.txt) counts every
        /// such name ("Прочие события"), and summarize_runs.py prints the counts. Name: lower case with
        /// underscores; one of the log's own names (<see cref="OwnEvents"/>) gets "custom_" in front.
        /// It goes to the run log of the character's scene (null: every open one); with no run open,
        /// or the log off, it does nothing. It never throws. Main thread only.
        /// </summary>
        public static void Record(string name, Component who = null, string detail = null, float value = float.NaN)
        {
            if (string.IsNullOrEmpty(name) || s_open.Count == 0) return;
            for (int i = 0; i < s_open.Count; i++)
            {
                var log = s_open[i];
                if (log == null || (who != null && who.gameObject.scene != log.gameObject.scene)) continue;
                log.Safe(() => log.Custom(name, who, detail, value));
            }
        }

        void Custom(string name, Component who, string detail, float value)
        {
            if (!_open) return;
            if (OwnEvents.Contains(name)) name = "custom_" + name;
            Who w = null;
            if (who != null)
            {
                var h = who.GetComponent<Health>();
                if (h == null) h = who.GetComponentInParent<Health>();
                if (h != null && !_who.TryGetValue(h, out w)) w = TakeUp(h);
            }
            var l = Line(name).Str("who", w?.Id).Str("kind", w?.Kind);
            if (detail != null) l.Str("detail", detail);
            if (!float.IsNaN(value)) l.Num("value", value, 3);
            Write();
            RunLogTotals.Add(Totals.Custom, name, 1f);
        }

        void OnEnable() { if (!s_open.Contains(this)) s_open.Add(this); }
        void OnDisable() => s_open.Remove(this);

        sealed class Swing
        {
            public bool Active;
            public SwingKind Kind;
            public float T0, MaxProgress;
            public bool Hit, Clashed, OnShield, Parried;
            public string Weapon;
        }

        sealed class Who
        {
            public Health H;
            public string Id, Kind;
            public bool Player, Enemy;
            public SwordArmController Arm;
            public Sword Sword;
            public Action<HitInfo, float> OnDamaged;
            public Action OnDied, OnRevived;
            public Action<ClashInfo> OnClashed;
            public float Wounds, Daze, Max;
            public bool Limp, GuardBroken, Dead, Seen;
            public int Parries, Absorbed, SwingCount;
            public PlayerMoves Moves;
            public int Kicks, KicksLanded;
            public readonly Swing Swing = new Swing();
            public float FirstWound = -1f;
            public Who LastBy;
            public float LastByAt = -1f;
            public string LastByWeapon;
        }

        readonly Dictionary<Health, Who> _who = new Dictionary<Health, Who>();
        readonly List<Who> _list = new List<Who>();
        readonly List<Health> _gone = new List<Health>();
        readonly JsonLine _line = new JsonLine();
        readonly Dictionary<string, int> _enemyCount = new Dictionary<string, int>();
        readonly HashSet<long> _offersLogged = new HashSet<long>(), _choicesLogged = new HashSet<long>();
        readonly Dictionary<long, float> _offeredAt = new Dictionary<long, float>();
        bool[] _awake = new bool[0], _cleared = new bool[0];
        float[] _wokeAt = new float[0];

        RunLogFile _file;
        bool _open, _hooked, _wantOpen = true, _dead;
        float _t, _nextSample, _sinceFlush;
        int _floorEpoch;
        RunPhase _lastPhase = RunPhase.Playing;
        ItemField _items;
        DungeonLayout _layout;

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------ hooking up

        /// <summary>Hook the run's events (call before the first run begins).</summary>
        public void Hook()
        {
            if (_hooked || Run == null || Rules == null) return;
            _hooked = true;
            Rules.Restarted += OnRestarted;
            Run.FloorStarted += OnFloorStarted;
            Run.ItemsMade += OnItemsMade;
            Run.LootDecided += OnLoot;
            if (Rewards != null) Rewards.Changed += OnRewardsChanged;
            EnemyCues.Raised += OnCue;
            PerkCues.Happened += OnPerkCue;
        }

        void Unhook()
        {
            if (!_hooked) return;
            _hooked = false;
            EnemyCues.Raised -= OnCue;
            PerkCues.Happened -= OnPerkCue;
            if (Rules != null) Rules.Restarted -= OnRestarted;
            if (Run != null)
            {
                Run.FloorStarted -= OnFloorStarted;
                Run.ItemsMade -= OnItemsMade;
                Run.LootDecided -= OnLoot;
            }
            if (Rewards != null) Rewards.Changed -= OnRewardsChanged;
            WatchItems(null);
        }

        void OnDestroy()
        {
            Safe(() => CloseRun("abandoned"));
            Unhook();
            foreach (var w in _list) LetGo(w);
            _list.Clear();
            _who.Clear();
        }

        void OnApplicationQuit() => Safe(() => CloseRun("abandoned"));

        /// <summary>Anything that goes wrong here is logged once and the log stops: the game goes on.</summary>
        void Safe(Action a)
        {
            if (_dead) return;
            try { a(); }
            catch (Exception e)
            {
                _dead = true; // once: from here on it does nothing
                Debug.LogWarning("[PhazelessRunLog] stopped after an error: " + e);
                _file?.Dispose();
                _file = null;
                enabled = false;
            }
        }

        // ------------------------------------------------------------------ the run

        void OnRestarted(RunRules rules) => Safe(() =>
        {
            CloseRun("abandoned"); // (a new run while one was open: that one was left)
            OpenRun();
        });

        int SeedNow => Rules != null && Rules.Record.Seed != 0 ? Rules.Record.Seed : Run != null ? Run.Seed : 0;

        void OpenRun()
        {
            if (_open) return;
            _open = true;
            _t = 0f;
            _nextSample = 0f;
            _sinceFlush = 0f;
            _layout = null;
            _lastPhase = RunPhase.Playing;
            _enemyCount.Clear();
            _offersLogged.Clear();
            _choicesLogged.Clear();
            _offeredAt.Clear();
            foreach (var w in _list) { w.FirstWound = -1f; w.LastBy = null; }
            var now = DateTime.Now;
            Totals = new RunLogTotals
            {
                Role = Role, Seed = SeedNow, Floors = Rules != null ? Rules.Record.Floors : 0,
                Difficulty = Run != null ? DifficultyTable.Title(Run.Level) : "",
                Began = now.ToString("yyyy-MM-dd HH:mm:ss", Inv),
            };
            _file = RunLogFile.Open(now, SeedNow, Role);
            FilePath = _file?.Path;
            SummaryPath = _file?.SummaryPath;

            var l = Line("run_begin");
            l.Str("date", now.ToString("yyyy-MM-dd", Inv)).Int("seed", SeedNow).Int("floors", Totals.Floors)
             .Int("start_floor", Run != null && Run.Floor >= 0 ? Run.Floor + 1 : 1)
             .Int("rooms", Run != null ? Run.Parameters.RoomCount : 0)
             .Str("role", Role).Str("version", Application.version).Str("unity", Application.unityVersion)
             .Str("build", Application.isEditor ? "editor" : Debug.isDebugBuild ? "development" : "release")
             .Str("build_guid", Application.isEditor ? null : Application.buildGUID).Str("commit", Commit);
            if (Protocol.HasValue) l.Int("protocol", Protocol.Value); else l.Null("protocol");
            l.Str("difficulty", Run != null ? DifficultyTable.Name(Run.Level) : null).Str("combat", CombatSettings.CurrentMode.ToString()).Bool("armour", ArmourSettings.InUse).Bool("rewards", Rewards == null || Rewards.RewardsOn);
            if (Facts != null)
                foreach (var f in Facts()) l.Str(f.Key, f.Value);
            l.Arr("switches");
            foreach (var s in Switches) l.Str(null, s);
            l.EndArr();
            l.Int("players", CountPlayers()).Obj("screen").Int("w", Screen.width).Int("h", Screen.height).Bool("full", Screen.fullScreen).EndObj();
            Write(flush: true);
            FramesOpen();
            _wantOpen = false;
            // The floor: FloorStarted (a run that begins builds one next), or the next frame (a client).
        }

        /// <summary>The run is over (won, lost) or left (abandoned): its last line and its summary.</summary>
        void CloseRun(string result, string reason = null)
        {
            if (!_open) return;
            _open = false;
            PollAllSwings(end: true);
            EndFloor();
            if (Totals.BossBegin >= 0f && Totals.BossEnd < 0f && result == "won") Totals.BossEnd = _t;
            Totals.Result = result;
            Totals.Seconds = _t;
            Totals.Players = Math.Max(Totals.Players, CountPlayers());
            if (Rules != null) Totals.FloorReached = Math.Max(Totals.FloorReached, Rules.Record.FloorReached);
            var l = Line("run_end");
            l.Str("result", result).Str("reason", reason).Int("floor", Totals.FloorReached).Int("floors", Totals.Floors).Num("seconds", _t, 1);
            if (Rules != null) l.Num("record_seconds", Rules.Record.Seconds, 1).Int("record_kills", Rules.Record.TotalKills);
            l.Int("kills", Totals.Kills).Int("deaths", Totals.Deaths).Num("taken", Totals.Taken, 1).Num("dealt", Totals.Dealt, 1).Num("healed", Totals.Healed, 1)
             .Int("hits_taken", Totals.HitsTaken).Int("hits_dealt", Totals.HitsDealt).Int("swings", Totals.Swings).Int("swing_hits", Totals.SwingHits)
             .Int("parries", Totals.Parries).Int("kicks", Totals.Kicks).Int("kicks_landed", Totals.KicksLanded).Int("drops", Totals.Drops).Int("pickups", Totals.Pickups).Int("rewards", Totals.Rewards)
             .Num("combat_s", Totals.CombatSeconds, 1).Num("walk_s", Totals.WalkSeconds, 1).Num("menu_s", Totals.MenuSeconds, 1);
            Write(flush: true);
            int lines = _file != null ? _file.Lines : 0;
            bool failed = _file == null || _file.Failed;
            _file?.WriteSummary(Totals.Text());
            _file?.Dispose();
            _file = null;
            DungeonRun.Log($"run log result={result} lines={lines}" + (failed ? " (not written)" : ""));
        }

        void BeginFloor()
        {
            if (Run == null || Run.Layout == null || Run.Layout == _layout) return;
            EndFloor();
            _floorEpoch++;
            _layout = Run.Layout;
            int rooms = _layout.Rooms.Count;
            _awake = new bool[rooms];
            _cleared = new bool[rooms];
            _wokeAt = new float[rooms];
            Totals.PerFloor.Add(new RunLogTotals.Floor { Number = Run.Floor + 1, Begin = _t });
            Totals.FloorReached = Math.Max(Totals.FloorReached, Run.Floor + 1);
            Line("floor_begin").Int("floor", Run.Floor + 1).Int("seed", _layout.Seed).Int("rooms", rooms).Int("enemies", _layout.EnemyCount).Bool("boss", Run.IsBossFloor);
            Write();
        }

        void EndFloor()
        {
            var f = Totals.Current;
            if (f == null || f.End >= 0f) return;
            f.End = _t;
            Line("floor_end").Int("floor", f.Number).Num("seconds", f.End - f.Begin, 1).Num("taken", f.Taken, 1).Num("dealt", f.Dealt, 1).Int("kills", f.Kills)
                .Num("lowest_hp", float.IsPositiveInfinity(f.LowestHealth) ? float.NaN : f.LowestHealth, 1).Int("swings", f.Swings).Int("swing_hits", f.SwingHits).Int("parries", f.Parries);
            Write(flush: true);
        }

        void OnFloorStarted(DungeonRun run) => Safe(() => { if (_open) BeginFloor(); });

        // ------------------------------------------------------------------ every frame

        void Update()
        {
            if (Run == null || Rules == null) return;
            Safe(Tick);
        }

        void Tick()
        {
            FindCharacters();
            // A client is not told of Restarted: a run begins when it has a floor and the run is played.
            var phase = Rules.Phase;
            if (_open && Role != Totals.Role)
            {
                // Alone → hosting, or joined somebody: from here on another run's file.
                CloseRun("abandoned", "role:" + Role);
                _wantOpen = true;
            }
            if (!_open && phase == RunPhase.Playing && Run.Layout != null && (_lastPhase != RunPhase.Playing || _wantOpen)) OpenRun();
            if (_open && phase != RunPhase.Playing)
            {
                if (phase == RunPhase.Won && Totals.BossEnd < 0f && Totals.BossBegin >= 0f) Totals.BossEnd = _t;
                CloseRun(phase == RunPhase.Won ? "won" : "lost");
            }
            _lastPhase = phase;
            if (!_open) return;
            if (Run.Layout != null && Run.Layout != _layout) BeginFloor();

            float dt = Time.deltaTime;
            _t += dt;
            CountTime(Time.unscaledDeltaTime);
            FramesTick(InAMenu);
            PollRooms();
            foreach (var w in _list) Poll(w);
            if (_t >= _nextSample)
            {
                _nextSample = _t + SampleEvery;
                Sample();
            }
            _sinceFlush += Mathf.Max(Time.unscaledDeltaTime, dt); // (real seconds; run seconds in a test that runs fast)
            if (_sinceFlush >= FlushEvery) Flush();
        }

        void Flush()
        {
            _sinceFlush = 0f;
            _file?.Flush();
        }

        int CountPlayers()
        {
            int n = 0;
            foreach (var w in _list) if (w.Player && w.H != null) n++;
            return Math.Max(1, n);
        }

        bool InAMenu => Time.timeScale == 0f || (RewardScreen != null && RewardScreen.IsOpen) || PlayerInputReader.EverythingClaimed;

        void CountTime(float dt)
        {
            if (InAMenu) { Totals.MenuSeconds += dt; return; }
            var me = Me != null ? Me() : null;
            if (me != null && !me.IsDead && NearEnemies(me.Ragdoll.Pelvis.position, out _) > 0) Totals.CombatSeconds += dt;
            else Totals.WalkSeconds += dt;
        }

        /// <summary>Living enemies in awake rooms within <see cref="NearRadius"/>; <paramref name="awake"/>: all living ones in awake rooms.</summary>
        int NearEnemies(Vector3 at, out int awake)
        {
            int near = 0;
            awake = 0;
            foreach (var w in _list)
            {
                if (!w.Enemy || w.H == null || w.H.IsDead || w.H.Ragdoll == null || w.H.Ragdoll.Parts == null || w.H.Ragdoll.Parts.Length == 0) continue;
                var p = w.H.Ragdoll.Pelvis.position;
                if (!Run.IsAwake(Run.AreaAt(p))) continue;
                awake++;
                if ((p - at).sqrMagnitude <= NearRadius * NearRadius) near++;
            }
            return near;
        }

        // ------------------------------------------------------------------ characters

        void FindCharacters()
        {
            foreach (var w in _list) w.Seen = false;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.gameObject.scene != gameObject.scene || h.Ragdoll == null || h.Ragdoll.Parts == null) continue;
                if (!_who.TryGetValue(h, out var w)) w = TakeUp(h);
                w.Seen = true;
            }
            _gone.Clear();
            foreach (var w in _list) if (!w.Seen) _gone.Add(w.H);
            foreach (var h in _gone)
            {
                if (h is object && _who.TryGetValue(h, out var w))
                {
                    if (w.Swing.Active) EndSwing(w);
                    LetGo(w);
                    _list.Remove(w);
                    _who.Remove(h);
                }
            }
            if (_gone.Count > 0)
                for (int i = _list.Count - 1; i >= 0; i--)
                    if (_list[i].H is null) _list.RemoveAt(i);
        }

        Who TakeUp(Health h)
        {
            var w = new Who { H = h, Player = h.Faction == Faction.Players, Arm = h.GetComponent<SwordArmController>() };
            var kind = h.Ragdoll.Enemy;
            w.Enemy = kind.HasValue;
            w.Kind = kind.HasValue ? Enemies.Of(kind.Value).Name : w.Player ? "player" : "other";
            if (w.Player) w.Id = "P" + ((Rules != null ? Rules.SlotOf(h) : 0) + 1).ToString(Inv);
            else
            {
                _enemyCount.TryGetValue(w.Kind, out int n);
                _enemyCount[w.Kind] = ++n;
                w.Id = w.Kind + n.ToString(Inv);
            }
            w.Wounds = h.Wounds;
            w.Daze = h.Daze;
            w.Max = h.MaxHealth;
            w.Dead = h.IsDead;
            w.Limp = h.Ragdoll.IsLimp;
            if (w.Player && h.TryGetComponent(out w.Moves))
            {
                w.Kicks = w.Moves.Kicks;
                w.KicksLanded = w.Moves.KicksLanded;
            }
            if (w.Arm != null)
            {
                w.Parries = w.Arm.Parries;
                w.Absorbed = w.Arm.BlowsAbsorbed;
                w.GuardBroken = w.Arm.GuardBroken;
                w.SwingCount = w.Arm.Swing != null ? w.Arm.Swing.Count : 0;
            }
            w.OnDamaged = (hit, final) => Safe(() => Damaged(w, in hit, final));
            w.OnDied = () => Safe(() => Died(w));
            w.OnRevived = () => Safe(() => Revived(w));
            w.OnClashed = clash => Safe(() => Clashed(w, in clash));
            h.Damaged += w.OnDamaged;
            h.Died += w.OnDied;
            h.Revived += w.OnRevived;
            _who[h] = w;
            _list.Add(w);
            if (_open && w.Player)
            {
                Line("body").Str("who", w.Id).Num("hp", h.Current, 1).Num("max", h.MaxHealth, 1).Str("holds", Holds(w)).Str("wears", Wears(h));
                Write();
            }
            return w;
        }

        static void LetGo(Who w)
        {
            if (w.H is object)
            {
                w.H.Damaged -= w.OnDamaged;
                w.H.Died -= w.OnDied;
                w.H.Revived -= w.OnRevived;
            }
            if (w.Sword is object) w.Sword.Clashed -= w.OnClashed;
            w.Sword = null;
        }

        static string Holds(Who w) => w.Arm != null ? w.Arm.Loadout.Name().Replace(' ', '-') : "nothing";

        static string Wears(Component body)
        {
            var o = Armour.WornBy(body);
            if (o.Nothing) return "nothing";
            return (o.Body.HasValue ? o.Body.Value.LogName() : "") + (o.Body.HasValue && o.Head.HasValue ? "+" : "") + (o.Head.HasValue ? o.Head.Value.LogName() : "");
        }

        Who Of(GameObject go)
        {
            if (go == null) return null;
            var h = go.GetComponent<Health>();
            if (h == null) h = go.GetComponentInParent<Health>();
            if (h == null) return null;
            if (!_who.TryGetValue(h, out var w)) w = TakeUp(h);
            return w;
        }

        void Poll(Who w)
        {
            var h = w.H;
            if (h == null) return;
            // The sword is made anew with every change of hands.
            var sword = w.Arm != null ? w.Arm.Sword : null;
            if (!ReferenceEquals(sword, w.Sword))
            {
                if (w.Sword is object) w.Sword.Clashed -= w.OnClashed;
                if (sword != null) sword.Clashed += w.OnClashed;
                w.Sword = sword;
            }
            // Health that came back (a reward, a kill's bloodlust, a bigger maximum).
            if (!h.IsDead && (h.Wounds > w.Wounds + 0.05f || h.Daze > w.Daze + 0.05f))
            {
                float gained = Mathf.Max(h.Wounds - w.Wounds, h.Daze - w.Daze);
                if (_open && w.Player)
                {
                    Line("heal").Str("who", w.Id).Num("amount", gained, 1).Num("hp", h.Current, 1).Num("max", h.MaxHealth, 1);
                    Write();
                    Totals.Healed += gained;
                }
            }
            w.Wounds = h.Wounds;
            w.Daze = h.Daze;
            w.Max = h.MaxHealth;
            if (_open && w.Player && Totals.Current is RunLogTotals.Floor f && !h.IsDead)
            {
                float hp = h.Current;
                if (hp < f.LowestHealth) { f.LowestHealth = hp; f.LowestShare = hp / Mathf.Max(1f, h.MaxHealth); }
            }
            bool limp = h.Ragdoll != null && h.Ragdoll.IsLimp;
            if (limp && !w.Limp && !h.IsDead && _open)
            {
                var by = w.LastBy != null && _t - w.LastByAt < 1.5f ? w.LastBy : null;
                Line("knockdown").Str("who", w.Id).Str("kind", w.Kind).Str("by", by?.Id).Num("poise", h.Poise, 2);
                Write();
                if (w.Player) Totals.Knockdowns++;
            }
            w.Limp = limp;
            PollMoves(w);
            if (w.Arm == null) return;
            if (w.Arm.Parries > w.Parries && _open)
            {
                Line("parry").Str("who", w.Id).Str("kind", w.Kind).Str("weapon", Weapon(w));
                Write();
                if (w.Player) { Totals.Parries++; if (Totals.Current != null) Totals.Current.Parries++; }
                else MarkParriedNear(w);
            }
            w.Parries = w.Arm.Parries;
            if (w.Arm.BlowsAbsorbed > w.Absorbed && _open)
            {
                Line("block").Str("who", w.Id).Str("kind", w.Kind).Int("count", w.Arm.BlowsAbsorbed - w.Absorbed);
                Write();
            }
            w.Absorbed = w.Arm.BlowsAbsorbed;
            if (w.Arm.GuardBroken && !w.GuardBroken && _open)
            {
                Line("guard_break").Str("who", w.Id).Str("kind", w.Kind);
                Write();
                if (w.Player) Totals.GuardBreaks++;
            }
            w.GuardBroken = w.Arm.GuardBroken;
            if (w.Arm != null) PollSwing(w);
        }

        /// <summary>A player's kicks (the host's and alone; a client's body is a puppet).</summary>
        void PollMoves(Who w)
        {
            if (!w.Player || w.H == null) return;
            if (w.Moves == null) w.H.TryGetComponent(out w.Moves); // (the driver gives a body its moves with the first intent)
            var m = w.Moves;
            if (m == null) return;
            if (_open && m.Kicks > w.Kicks)
            {
                Line("kick").Str("who", w.Id);
                Write();
                Totals.Kicks += m.Kicks - w.Kicks;
            }
            if (_open && m.KicksLanded > w.KicksLanded)
            {
                Line("kick_landed").Str("who", w.Id).Int("on", m.KicksLanded - w.KicksLanded);
                Write();
                Totals.KicksLanded += m.KicksLanded - w.KicksLanded;
            }
            w.Kicks = m.Kicks;
            w.KicksLanded = m.KicksLanded;
        }

        /// <summary>A brute's or the boss's move, an elite's rage (the ordinary heavy blow and the shove are in the hits).</summary>
        void OnCue(Health who, EnemyCue cue, float seconds) => Safe(() =>
        {
            if (!_open || who == null || cue == EnemyCue.None || cue == EnemyCue.Heavy || cue == EnemyCue.Shove || !_who.TryGetValue(who, out var w)) return;
            Line("enemy_move").Str("who", w.Id).Str("kind", w.Kind).Str("move", cue.ToString().ToLowerInvariant()).Num("warns_s", seconds, 2);
            Write();
        });

        /// <summary>A run's card did something (a critical blow, lightning...): on the host and alone as it is decided, on a client as it is told.</summary>
        void OnPerkCue(PerkCue cue) => Safe(() =>
        {
            if (!_open || cue.Kind == PerkCueKind.None) return;
            string what = cue.Kind.ToString().ToLowerInvariant();
            var l = Line("card_fired").Str("what", what);
            if (cue.By != null && _who.TryGetValue(cue.By, out var by)) l.Str("who", by.Id);
            if (cue.On != null && _who.TryGetValue(cue.On, out var on)) l.Str("on", on.Id);
            if (cue.Value > 0f) l.Num("amount", cue.Value, 1);
            Write();
            Totals.CardsFired.TryGetValue(what, out int n);
            Totals.CardsFired[what] = n + 1;
        });

        static string SourceName(HitSource s)
        {
            switch (s)
            {
                case HitSource.Kick: return "kick";
                case HitSource.WallSlam: return "wall";
                case HitSource.BodyHit: return "body";
                case HitSource.Crate: return "crate";
                case HitSource.Burst: return "burst";
                case HitSource.Spikes: return "spikes";
                case HitSource.FloorSpikes: return "floor-spikes";
                case HitSource.Fire: return "fire";
                case HitSource.Shock: return "slam-shock";
                case HitSource.Shove: return "shove";
                case HitSource.Lightning: return "lightning";
                case HitSource.Cleave: return "cleave";
                default: return null;
            }
        }

        /// <summary>An enemy parried: the swings of players near it that met its weapon were parried.</summary>
        void MarkParriedNear(Who enemy)
        {
            var at = enemy.H.Ragdoll.Pelvis.position;
            foreach (var w in _list)
            {
                if (!w.Player || !w.Swing.Active || w.H == null) continue;
                if ((w.H.Ragdoll.Pelvis.position - at).sqrMagnitude < 4f * 4f) w.Swing.Parried = true;
            }
        }

        // ------------------------------------------------------------------ swings (the players')

        static string AttackOf(SwingKind kind) =>
            kind == SwingKind.Heavy ? "heavy" : kind == SwingKind.Thrust ? "thrust" : kind == SwingKind.None ? "none" : "light";

        static string Weapon(Who w) => w != null && w.Arm != null ? w.Arm.Loadout.Weapon().LogName() : null;

        void PollSwing(Who w)
        {
            var s = w.Arm.Swing;
            if (s == null) return;
            if (s.Count != w.SwingCount)
            {
                if (w.Swing.Active) EndSwing(w);
                w.SwingCount = s.Count;
                if (s.IsSwinging)
                {
                    var r = w.Swing;
                    r.Active = true;
                    r.Kind = s.Kind;
                    r.T0 = _t;
                    r.MaxProgress = s.Progress;
                    r.Hit = r.Clashed = r.OnShield = r.Parried = false;
                    r.Weapon = Weapon(w);
                }
                return;
            }
            if (!w.Swing.Active) return;
            if (s.IsSwinging) w.Swing.MaxProgress = Mathf.Max(w.Swing.MaxProgress, s.Progress);
            else EndSwing(w);
        }

        void PollAllSwings(bool end)
        {
            foreach (var w in _list)
            {
                if (w.Arm == null) continue; // enemies too: their swings are "enemy_swing" lines, outside the totals
                PollSwing(w);
                if (end && w.Swing.Active) EndSwing(w);
            }
        }

        void EndSwing(Who w)
        {
            var r = w.Swing;
            r.Active = false;
            if (!_open) return;
            float liveFrom = w.Arm != null && w.Arm.Swing != null ? w.Arm.Swing.ActiveFrom(r.Kind) : 0f;
            string result = r.Hit ? "hit" : r.Parried && r.Clashed ? "parried" : r.Clashed ? (r.OnShield ? "blocked" : "clashed") : r.MaxProgress < liveFrom ? "cancelled" : "missed";
            if (!w.Player)
            {
                // What the enemies tried, so that a run shows how often they attacked and how it ended.
                Line("enemy_swing").Str("who", w.Id).Str("kind", w.Kind).Str("attack", AttackOf(r.Kind)).Str("weapon", r.Weapon).Num("t0", r.T0, 2).Num("dur", _t - r.T0, 2).Str("result", result);
                Write();
                return;
            }
            Line("swing").Str("who", w.Id).Str("attack", AttackOf(r.Kind)).Str("weapon", r.Weapon).Num("t0", r.T0, 2).Num("dur", _t - r.T0, 2).Str("result", result);
            Write();
            var f = Totals.Current;
            Totals.Swings++;
            if (f != null) f.Swings++;
            switch (result)
            {
                case "hit": Totals.SwingHits++; if (f != null) f.SwingHits++; break;
                case "parried": Totals.SwingsParried++; break;
                case "cancelled": Totals.SwingsCancelled++; if (f != null) f.Swings--; break;
                case "missed": Totals.SwingsMissed++; break;
                default: Totals.SwingsClashed++; break;
            }
        }

        // ------------------------------------------------------------------ blows, clashes, deaths

        // Called within the physics step: written down at once (only text into a buffer).
        void Damaged(Who victim, in HitInfo hit, float final)
        {
            if (!_open) { victim.Wounds = victim.H.Wounds; victim.Daze = victim.H.Daze; return; }
            var by = Of(hit.Attacker);
            if (by != null && by.Arm != null) PollSwing(by);
            var h = victim.H;
            float wound = Mathf.Max(0f, victim.Wounds - h.Wounds), daze = Mathf.Max(0f, victim.Daze - h.Daze);
            victim.Wounds = h.Wounds;
            victim.Daze = h.Daze;
            bool own = hit.Source == HitSource.Weapon;
            string weapon = own ? Weapon(by) : SourceName(hit.Source);
            var swing = own && by != null && by.Arm != null && by.Arm.Swing != null ? by.Arm.Swing.Kind : SwingKind.None;

            var l = Line("hit");
            l.Str("by", by?.Id).Str("by_kind", by?.Kind).Str("weapon", weapon).Str("attack", by != null ? AttackOf(swing) : null)
             .Str("to", victim.Id).Str("to_kind", victim.Kind).Str("part", hit.Part.ToString())
             .Obj("raw").Num("blunt", hit.Blunt).Num("cut", hit.Cutting).Num("pierce", hit.Piercing).EndObj();
            var armour = h.TryGetComponent<Armour>(out var worn) ? worn : null;
            var piece = armour != null ? armour.Over(hit.Part) : null;
            l.Str("armour", piece != null ? piece.Name.Replace(' ', '-') : null);
            if (piece != null && hit.Type != DamageType.None)
            {
                float b = hit.Blunt, c = Mathf.Max(0f, hit.Cutting), p = Mathf.Max(0f, hit.Piercing);
                armour.Soften(hit.Part, ref b, ref c, ref p);
                l.Obj("after_armour").Num("blunt", b).Num("cut", c).Num("pierce", p).EndObj();
            }
            l.Num("final", final).Num("wound", wound).Num("daze", daze)
             .Obj("hp").Num("wounds", h.Wounds, 1).Num("daze", h.Daze, 1).Num("max", h.MaxHealth, 1).EndObj()
             .Num("poise", h.Poise, 2).Bool("kills", h.Current <= 0f).Num("lost", wound + daze > 0f || !h.IsReplica ? wound + daze : final);
            Write();

            // What the health lost, not the blow's nominal damage (a killing blow takes only what was left).
            // A client may be told of a blow before the new health: then the blow's number.
            float lost = wound + daze > 0f || !h.IsReplica ? wound + daze : final;
            if (victim.FirstWound < 0f) victim.FirstWound = _t;
            victim.LastBy = by;
            victim.LastByAt = _t;
            victim.LastByWeapon = weapon;
            var f = Totals.Current;
            if (victim.Player)
            {
                Totals.Taken += lost;
                Totals.HitsTaken++;
                if (f != null) f.Taken += lost;
                RunLogTotals.Add(Totals.TakenByKind, by?.Kind, lost);
                RunLogTotals.Add(Totals.TakenByWeapon, weapon ?? "—", lost);
            }
            if (by != null && by.Player && !victim.Player)
            {
                Totals.Dealt += lost;
                Totals.HitsDealt++;
                if (f != null) f.Dealt += lost;
                RunLogTotals.Add(Totals.DealtByWeapon, weapon, lost);
                if (own && by.Swing.Active) by.Swing.Hit = true;
            }
            if (by != null && !by.Player && own && by.Swing.Active) by.Swing.Hit = true;
        }

        void Clashed(Who w, in ClashInfo clash)
        {
            if (!_open) return;
            if (w.Arm != null) PollSwing(w);
            Line("clash").Str("who", w.Id).Str("kind", w.Kind).Str("weapon", Weapon(w)).Bool("on_shield", clash.OnShield).Bool("broke_guard", clash.BrokeGuard).Num("speed", clash.Speed, 1)
                .Bool("swinging", w.Swing.Active);
            Write();
            if (w.Swing.Active)
            {
                w.Swing.Clashed = true;
                w.Swing.OnShield |= clash.OnShield;
            }
        }

        void Died(Who w)
        {
            if (w.Dead) return;
            w.Dead = true;
            if (!_open) return;
            var by = w.LastBy != null && _t - w.LastByAt < 10f ? w.LastBy : null;
            float fight = w.FirstWound >= 0f ? _t - w.FirstWound : float.NaN;
            int room = Run.AreaAt(w.H.Ragdoll.Pelvis.position);
            Line("death").Str("who", w.Id).Str("kind", w.Kind).Int("room", room).Str("killer", by?.Id).Str("killer_kind", by?.Kind)
                .Str("killer_weapon", by != null ? w.LastByWeapon : null).Num("fight_s", fight, 2);
            Write(flush: true);
            if (w.Player)
            {
                Totals.Deaths++;
                if (Totals.Current != null) Totals.Current.Downs++;
            }
            else if (by != null && by.Player)
            {
                Totals.Kills++;
                if (Totals.Current != null) Totals.Current.Kills++;
                if (!float.IsNaN(fight)) Totals.KillTimes.Add(fight);
            }
            if (w.Enemy && Enemies.Of(w.H.Ragdoll.Enemy.Value).IsBoss)
            {
                if (Totals.BossEnd < 0f) Totals.BossEnd = _t;
                Line("boss_end").Str("who", w.Id).Num("fight_s", Totals.BossBegin >= 0f ? _t - Totals.BossBegin : float.NaN, 1);
                Write();
            }
        }

        void Revived(Who w)
        {
            bool was = w.Dead;
            w.Dead = false;
            w.Wounds = w.H.Wounds;
            w.Daze = w.H.Daze;
            if (!_open || !was) return;
            Line("raised").Str("who", w.Id).Num("hp", w.H.Current, 1).Num("max", w.H.MaxHealth, 1);
            Write();
            if (w.Player) Totals.Raises++;
        }

        // ------------------------------------------------------------------ rooms

        void PollRooms()
        {
            if (Run.Layout == null || Run.Layout != _layout) return;
            for (int r = 0; r < _awake.Length; r++)
            {
                bool awake = Run.IsAwake(r), cleared = Run.IsCleared(r);
                if (awake && !_awake[r])
                {
                    _awake[r] = true;
                    _wokeAt[r] = _t;
                    var l = Line("room_woke").Int("room", r).Arr("enemies");
                    foreach (var w in _list)
                    {
                        if (!w.Enemy || w.H == null || w.H.IsDead || Run.AreaAt(w.H.Ragdoll.Pelvis.position) != r) continue;
                        l.Obj(null).Str("id", w.Id).Str("kind", w.Kind).Str("holds", Holds(w)).Str("wears", Wears(w.H)).Num("hp", w.H.Current, 1).Str("elite", EliteOf(w.H)).EndObj();
                    }
                    l.EndArr().Arr("players");
                    foreach (var w in _list)
                    {
                        if (!w.Player || w.H == null) continue;
                        l.Obj(null).Str("id", w.Id).Str("holds", Holds(w)).Str("wears", Wears(w.H)).Num("hp", w.H.Current, 1).Num("max", w.H.MaxHealth, 1).Bool("down", w.H.IsDead).EndObj();
                    }
                    l.EndArr();
                    Write();
                    if (r == Run.Layout.BossRoom && Totals.BossBegin < 0f)
                    {
                        Totals.BossBegin = _t;
                        Line("boss_begin").Int("room", r);
                        Write();
                    }
                }
                if (cleared && !_cleared[r])
                {
                    _cleared[r] = true;
                    // (A room without enemies is clear from the start: not worth a line.)
                    if (Run.Layout.Rooms[r].EnemySpawns.Count > 0)
                    {
                        Line("room_cleared").Int("room", r).Num("awake_s", _awake[r] ? _t - _wokeAt[r] : float.NaN, 1);
                        Write();
                    }
                }
            }
        }

        static string EliteOf(Health h) => h.TryGetComponent<SkeletonBrain>(out var b) && b.Elite != EliteTrait.None ? b.Elite.ToString().ToLowerInvariant() : null;

        // ------------------------------------------------------------------ samples

        void Sample()
        {
            var l = Line("sample").Arr("players");
            foreach (var w in _list)
            {
                if (!w.Player || w.H == null || w.H.Ragdoll == null || w.H.Ragdoll.Parts == null || w.H.Ragdoll.Parts.Length == 0) continue;
                var h = w.H;
                var p = h.Ragdoll.Pelvis.position;
                int near = NearEnemies(p, out int awake);
                l.Obj(null).Str("id", w.Id).Vec("pos", p).Num("hp", h.Current, 1).Num("wounds", h.Wounds, 1).Num("daze", h.Daze, 1).Num("max", h.MaxHealth, 1)
                 .Num("poise", h.Poise, 2).Bool("limp", h.Ragdoll.IsLimp).Bool("down", h.IsDead).Int("room", Run.AreaAt(p)).Int("awake", awake).Int("near", near).EndObj();
            }
            l.EndArr().Str("mode", InAMenu ? "menu" : CombatNow() ? "combat" : "walk");
            FramesSample(l);
            Write();
        }

        bool CombatNow()
        {
            var me = Me != null ? Me() : null;
            return me != null && !me.IsDead && me.Ragdoll != null && NearEnemies(me.Ragdoll.Pelvis.position, out _) > 0;
        }

        // ------------------------------------------------------------------ items and rewards

        void OnItemsMade(ItemField field) => Safe(() => WatchItems(field));

        void WatchItems(ItemField field)
        {
            if (_items != null)
            {
                _items.Dropped -= OnDropped;
                _items.Taken -= OnTaken;
            }
            _items = field;
            if (field == null) return;
            field.Dropped += OnDropped;
            field.Taken += OnTaken;
        }

        void OnDropped(DroppedItem item) => Safe(() =>
        {
            if (!_open || item == null) return;
            // (Also what a hand let go of for another, and the remains of the dead: "remains". Loot is counted from its "loot" line.)
            Line("drop").Int("id", item.Id).Str("item", item.Kind.LogName()).Bool("remains", item.Remains).Vec("at", item.Center).Int("room", Run.AreaAt(item.Center));
            Write();
        });

        void OnTaken(SwordArmController arm, ItemKind kind, ushort id) => Safe(() =>
        {
            if (!_open || arm == null) return;
            var who = Of(arm.gameObject);
            // (id 0: nothing from the floor, a reward's gear.)
            Line("pickup").Int("id", id).Str("from", id == 0 ? "reward" : "floor").Str("item", kind.LogName()).Str("who", who?.Id).Str("holds", who != null ? Holds(who) : null).Str("wears", Wears(arm));
            Write();
            if (who != null && who.Player && id != 0) Totals.Pickups++;
        });

        void OnLoot(SkeletonBrain brain, ItemKind? item, LootReason why) => Safe(() =>
        {
            if (!_open || brain == null) return;
            var h = brain.GetComponent<Health>();
            var who = h != null && _who.TryGetValue(h, out var w) ? w : null;
            Line("loot").Str("who", who?.Id).Str("kind", who?.Kind).Str("item", item.HasValue ? item.Value.LogName() : null).Str("reason", why.ToString());
            Write();
            if (item.HasValue) Totals.Drops++;
        });

        static string CardName(RewardCard c) =>
            c.Kind == RewardKind.Heal ? "heal" : c.Kind == RewardKind.Upgrade ? "upgrade:" + c.Upgrade : "gear:" + c.Item.LogName();

        void OnRewardsChanged(int slot) => Safe(() =>
        {
            if (!_open || Rewards == null) return;
            var mine = Rewards.Of(slot);
            foreach (var offer in mine.Offers)
            {
                long key = ((long)_floorEpoch << 20) | ((long)slot << 10) | (uint)(offer.Room & 0x3FF);
                if (_offersLogged.Add(key))
                {
                    _offeredAt[key] = Time.unscaledTime;
                    var l = Line("reward_offer").Str("who", "P" + (slot + 1).ToString(Inv)).Int("room", offer.Room).Arr("cards");
                    foreach (var c in offer.Cards) l.Str(null, CardName(c));
                    l.EndArr();
                    Write();
                }
                if (offer.Taken >= 0 && offer.Taken < offer.Cards.Count && _choicesLogged.Add(key))
                {
                    var card = offer.Cards[offer.Taken];
                    float seconds = _offeredAt.TryGetValue(key, out float at) ? Time.unscaledTime - at : float.NaN;
                    // Real seconds from the offer (the room cleared) to the choice: the walk to the altar and any pause included.
                    var l = Line("reward_choice").Str("who", "P" + (slot + 1).ToString(Inv)).Int("room", offer.Room).Int("index", offer.Taken).Str("card", CardName(card))
                        .Num("seconds_since_offer", seconds, 1);
                    if (card.Kind == RewardKind.Upgrade) l.Int("stack", mine.Have.Count(card.Upgrade));
                    Write();
                    Totals.Rewards++;
                }
            }
        });

        // ------------------------------------------------------------------ lines

        JsonLine Line(string ev)
        {
            _line.Begin().Num("t", _t, 2).Str("wall", DateTime.Now.ToString("HH:mm:ss.fff", Inv)).Str("ev", ev);
            return _line;
        }

        void Write(bool flush = false)
        {
            if (_file == null) return;
            _file.Write(_line);
            if (flush) Flush();
        }

        /// <summary>The -phazeless options of a command line, without values that look like paths (no personal data in the file).</summary>
        public static string[] SwitchesOf(string[] args)
        {
            var list = new List<string>();
            if (args == null) return list.ToArray();
            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (a == null || !a.StartsWith("-phazeless", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(a);
                for (int k = i + 1; k < args.Length && k <= i + 2; k++)
                {
                    var v = args[k];
                    if (v == null || v.StartsWith("-") && !float.TryParse(v, NumberStyles.Float, Inv, out _)) break;
                    if (v.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || v.Length > 40) { list.Add("<path>"); i = k; continue; }
                    list.Add(v);
                    i = k;
                }
            }
            return list.ToArray();
        }
    }
}
