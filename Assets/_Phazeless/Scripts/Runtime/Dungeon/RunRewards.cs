using System.Collections.Generic;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>Why a choice of a reward was not given. The numbers go over the wire (in the log and the tests).</summary>
    public enum RewardRefusal : byte
    {
        None = 0,
        /// <summary>Rewards are switched off (-phazelessNoRewards).</summary>
        Off,
        /// <summary>The run is over.</summary>
        Over,
        /// <summary>This player has no offer in that room (none was made for it, or the floor is another).</summary>
        NoOffer,
        /// <summary>It took one card of this offer already.</summary>
        Taken,
        /// <summary>No such card in the offer.</summary>
        BadCard,
        NotCleared,
        TooFar,
        /// <summary>The player is down (or limp, or not there at all).</summary>
        Down,
        /// <summary>A gear card of this offer is being handed over.</summary>
        Busy,
        /// <summary>The gear could not be given (the hands were busy too long, or it is of no use any more).</summary>
        Gear,
        /// <summary>The player has as many of this upgrade as a run allows (two open offers may hold its last one): the offer stays, for another card.</summary>
        AtLimit,
    }

    /// <summary>
    /// The rewards between rooms (approved by Aibar on 17 December): after a room with enemies is
    /// cleared, every player there chooses one of three cards at the room's altar: healing, an
    /// upgrade that lasts the run, or gear. This component keeps, per player slot (as
    /// <see cref="RunRules"/>), the upgrades taken in this run, what was healed and given, and the
    /// offers of the present floor; it decides (offline and on a co-op host, see
    /// <see cref="Authority"/>) and is told on a co-op client (<see cref="ApplyShown"/>).
    ///
    ///  - An offer is made once, when the room is cleared, for every player in the run then (a
    ///    player down too: it may choose once it is up again), from the run's seed
    ///    (<see cref="RewardOffers"/>); it is never drawn again. Not for the first room (it has no
    ///    enemies) nor the boss's (its end is the run's). A player who comes later gets nothing of
    ///    the rooms cleared before.
    ///  - A choice is checked here (<see cref="Choose"/>): the room is cleared, the offer is this
    ///    player's and not taken, the card is one of it, the player is up and stands at the altar.
    ///    One card per offer; nobody can take another's.
    ///  - Upgrades belong to the player and the run: they are laid on each new body of the player
    ///    (<see cref="ApplyTo"/>; the bodies are made anew on every floor), they survive being raised
    ///    (the body is the same), and a new run begins without any.
    ///  - The offers go with the floor.
    /// </summary>
    [DefaultExecutionOrder(45)]
    public sealed class RunRewards : MonoBehaviour
    {
        public DungeonRun Run;
        public RunRules Rules;
        [Tooltip("Off: no offers, no altars (to compare with the game before the rewards: -phazelessNoRewards).")]
        public bool RewardsOn = true;
        /// <summary>This peer's own character (the one the camera follows), alive or down.</summary>
        public System.Func<Health> Me;
        /// <summary>A co-op client: takes a choice (room, card) to the host. Null: decided here.</summary>
        public System.Action<int, int> SendChoice;

        /// <summary>This peer decides (offline or a co-op host).</summary>
        public bool Authority => Run != null && !Run.FollowsHost;

        /// <summary>One offer: a room's cards for one player, and which it took (-1: none yet).</summary>
        public sealed class Offer
        {
            public int Room;
            public readonly List<RewardCard> Cards = new List<RewardCard>();
            public int Taken = -1;
            /// <summary>A gear card is being handed over (its answer comes in a physics step).</summary>
            public bool Pending;
            public bool Open => Taken < 0;
        }

        /// <summary>One player's rewards in this run.</summary>
        public sealed class PlayerRewards
        {
            public readonly UpgradeSet Have = new UpgradeSet();
            public int Heals;
            public readonly List<ItemKind> Gear = new List<ItemKind>();
            /// <summary>The offers of the present floor.</summary>
            public readonly List<Offer> Offers = new List<Offer>();
            /// <summary>Cards offered so far in this run (the host's: offers avoid them while there are others).</summary>
            public readonly HashSet<int> Seen = new HashSet<int>();

            public Offer In(int room)
            {
                foreach (var o in Offers) if (o.Room == room) return o;
                return null;
            }

            public void Clear()
            {
                Have.Clear();
                Heals = 0;
                Gear.Clear();
                Offers.Clear();
                Seen.Clear();
            }

            public void CopyFrom(PlayerRewards o)
            {
                Have.CopyFrom(o.Have);
                Heals = o.Heals;
                Gear.Clear();
                Gear.AddRange(o.Gear);
                Offers.Clear();
                Offers.AddRange(o.Offers);
                Seen.Clear();
                Seen.UnionWith(o.Seen);
            }

            public List<string> TakenLines() => RewardText.TakenLines(Have, Heals, Gear);
        }

        readonly PlayerRewards[] _slots = { new PlayerRewards(), new PlayerRewards(), new PlayerRewards(), new PlayerRewards() };
        readonly List<RewardAltar> _altars = new List<RewardAltar>();
        readonly List<Health> _scratch = new List<Health>();

        /// <summary>Something of a slot changed (an offer made or taken, an upgrade): a co-op host tells that player. (slot)</summary>
        public event System.Action<int> Changed;
        /// <summary>A card was given: (slot, room, card).</summary>
        public event System.Action<int, int, RewardCard> Chosen;
        /// <summary>Choices refused here (for tests and the log), and the last reason.</summary>
        public int Refusals { get; private set; }
        public RewardRefusal LastRefusal { get; private set; }
        public int OffersMade { get; private set; }

        public PlayerRewards Of(int slot) => _slots[Mathf.Clamp(slot, 0, RunRecord.Slots - 1)];

        /// <summary>The slot of this peer's own player.</summary>
        public int LocalSlot
        {
            get
            {
                var me = Me?.Invoke();
                return me != null && Rules != null && Rules.SlotOf != null ? Mathf.Clamp(Rules.SlotOf(me), 0, RunRecord.Slots - 1) : _localSlotKnown;
            }
        }
        int _localSlotKnown;
        /// <summary>A co-op client tells which slot it is (its body may be gone between floors).</summary>
        public void KnowLocalSlot(int slot) => _localSlotKnown = Mathf.Clamp(slot, 0, RunRecord.Slots - 1);

        public PlayerRewards Mine => Of(LocalSlot);
        public IReadOnlyList<RewardAltar> Altars => _altars;

        DungeonRun _hookedRun;
        RunRules _hookedRules;

        void Awake()
        {
            if (Run == null) Run = GetComponent<DungeonRun>();
            if (Rules == null) Rules = GetComponent<RunRules>();
        }

        void OnEnable() => Hook();

        /// <summary>Listen to the run and its rules (again, if they came later).</summary>
        public void Hook()
        {
            if (Run == null) Run = GetComponent<DungeonRun>();
            if (Rules == null) Rules = GetComponent<RunRules>();
            if (Run != null && _hookedRun != Run)
            {
                Unhook();
                _hookedRun = Run;
                Run.FloorStarted += OnFloorStarted;
                Run.RoomCleared += OnRoomCleared;
            }
            if (Rules != null && _hookedRules != Rules)
            {
                if (_hookedRules != null)
                {
                    _hookedRules.Restarted -= OnRestarted;
                    _hookedRules.Killed -= OnKilled;
                }
                _hookedRules = Rules;
                Rules.Restarted += OnRestarted;
                Rules.Killed += OnKilled;
                Rules.RaiseRate = h => PlayerUpgrades.Of(h) is PlayerUpgrades u ? u.RaiseRate : 1f;
            }
        }

        void Unhook()
        {
            if (_hookedRun != null)
            {
                _hookedRun.FloorStarted -= OnFloorStarted;
                _hookedRun.RoomCleared -= OnRoomCleared;
                _hookedRun = null;
            }
        }

        void OnDisable()
        {
            Unhook();
            if (_hookedRules != null)
            {
                _hookedRules.Restarted -= OnRestarted;
                _hookedRules.Killed -= OnKilled;
                _hookedRules.RaiseRate = null;
                _hookedRules = null;
            }
        }

        void MarkChanged(int slot)
        {
            ShowAltars();
            Changed?.Invoke(slot);
        }

        static string Inv(System.FormattableString text) => System.FormattableString.Invariant(text);

        // ------------------------------------------------------------------ the run and the floors

        void OnRestarted(RunRules rules) => Restart();

        /// <summary>Nothing for anybody: a new run (or a co-op client that begins to follow a host's).</summary>
        public void Restart()
        {
            for (int s = 0; s < _slots.Length; s++)
            {
                _slots[s].Clear();
                MarkChanged(s);
            }
        }

        void OnFloorStarted(DungeonRun run)
        {
            // The offers go with the floor (and the altars went with its objects).
            _altars.Clear();
            for (int s = 0; s < _slots.Length; s++)
            {
                if (_slots[s].Offers.Count == 0) continue;
                _slots[s].Offers.Clear();
                MarkChanged(s);
            }
        }

        /// <summary>Does this room of the present floor have a reward when it is cleared? (RewardDefaults.IsRewardRoom: about two a floor.)</summary>
        public bool HasReward(int room) => RewardDefaults.IsRewardRoom(Run != null ? Run.Layout : null, room);

        /// <summary>Rooms cleared that gave the small heal instead of a reward.</summary>
        public int SmallHeals { get; private set; }

        bool IsPlayer(Health h) =>
            h != null && h.isActiveAndEnabled && !h.IsReplica && h.Faction == Faction.Players && h.gameObject.scene == gameObject.scene &&
            h.Ragdoll != null && h.Ragdoll.Parts != null && h.Ragdoll.Parts.Length > 0;

        int SlotOf(Health h) => Rules != null && Rules.SlotOf != null ? Mathf.Clamp(Rules.SlotOf(h), 0, RunRecord.Slots - 1) : 0;

        /// <summary>The body of the player in this slot (on the peer that decides), alive or down; null if there is none.</summary>
        public Health BodyOf(int slot)
        {
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
                if (IsPlayer(all[i]) && SlotOf(all[i]) == slot) return all[i];
            return null;
        }

        void OnRoomCleared(int room)
        {
            if (!Authority || !RewardsOn || (Rules != null && Rules.IsOver)) return;
            _scratch.Clear();
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++) if (IsPlayer(all[i])) _scratch.Add(all[i]);
            if (!HasReward(room))
            {
                // A room with enemies but no altar: a breath, a little health back for everybody standing.
                var layout = Run.Layout;
                if (layout == null || room < 0 || room >= layout.Rooms.Count || layout.Rooms[room].EnemySpawns.Count == 0 || room == layout.BossRoom) return;
                SmallHeals++;
                foreach (var h in _scratch)
                {
                    if (h.IsDead) continue;
                    float got = h.Heal(RewardDefaults.SmallHealFraction * h.MaxHealth);
                    DungeonRun.Log(Inv($"small heal slot={SlotOf(h)} room={room} floor={Run.Floor + 1} healed={got:F1} hp={h.Current:F1}"));
                }
                return;
            }
            foreach (var h in _scratch)
            {
                int slot = SlotOf(h);
                var mine = _slots[slot];
                if (mine.In(room) != null) continue;
                var offer = new Offer { Room = room };
                offer.Cards.AddRange(RewardOffers.Make(ContextFor(h, slot, room)));
                if (offer.Cards.Count == 0) continue;
                foreach (var c in offer.Cards) mine.Seen.Add(c.GetHashCode());
                mine.Offers.Add(offer);
                OffersMade++;
                DungeonRun.Log(Inv($"reward offered slot={slot} room={room} floor={Run.Floor + 1} cards={string.Join(",", offer.Cards)} hp={(h.IsDead ? 0f : h.Current):F1}"));
                MarkChanged(slot);
            }
        }

        OfferContext ContextFor(Health h, int slot, int room)
        {
            var arm = h.GetComponent<SwordArmController>();
            return new OfferContext
            {
                RunSeed = Rules != null ? Rules.Record.Seed : Run.Seed,
                Floor = Run.Floor,
                Room = room,
                Slot = slot,
                Health = h.IsDead || h.MaxHealth <= 0f ? 0f : h.Current / h.MaxHealth,
                Have = _slots[slot].Have,
                Holds = arm != null ? arm.Wanted : Loadout.Sword,
                Wears = Armour.WornBy(h),
                Coop = Rules != null && Rules.Coop,
                Committed = CombatSettings.CurrentMode == CombatMode.Committed,
                Armour = ArmourSettings.InUse,
                Seen = _slots[slot].Seen,
            };
        }

        /// <summary>A player's new body (offline: every floor's; on a co-op host: a player character spawned): lay its upgrades on it.</summary>
        public void ApplyTo(GameObject body, int slot)
        {
            var u = PlayerUpgrades.Apply(body, Of(slot).Have);
            if (u != null) DungeonRun.Log(Inv($"upgrades on body={body.name.Replace(' ', '_')} slot={slot} have={u.Applied} max_hp={u.Health.MaxHealth:F0}"));
        }

        void OnKilled(Health killer, Health victim)
        {
            var u = PlayerUpgrades.Of(killer);
            if (u == null || !(u.HealPerKill > 0f) || killer.IsDead) return;
            float got = killer.Heal(u.HealPerKill);
            if (!(got > 0f)) return;
            DungeonRun.Log(Inv($"bloodthirst slot={SlotOf(killer)} healed={got:F1} hp={killer.Current:F1}"));
            var at = killer.Ragdoll != null ? killer.Ragdoll.Part(Phazeless.Character.BodyPartId.Chest).Body.position : killer.transform.position;
            PerkCues.Tell(new PerkCue { Kind = PerkCueKind.Heal, Point = at, Value = got, By = killer, On = victim });
        }

        // ------------------------------------------------------------------ choosing

        /// <summary>Where the altar of a room stands (see <see cref="AltarPosition"/>), at floor height.</summary>
        public Vector3 AltarAt(int room) => AltarPosition(Run.Layout, Run.Nav, room);

        /// <summary>
        /// Where the altar of a room stands: the middle of the room, on a walkable cell; in the last
        /// room never so near the exit that one who goes to the altar steps onto it (which takes
        /// everybody down to the next floor), but towards the way in, as far as it needs.
        /// </summary>
        public static Vector3 AltarPosition(DungeonLayout layout, DungeonNavGrid nav, int room)
        {
            var interior = layout.Rooms[room].Interior;
            var c = interior.Center;
            float keep = RewardDefaults.AltarReach + DungeonLayout.ExitRadius + 0.6f;
            if (room == layout.Rooms.Count - 1 && Vector2.Distance(c, layout.Exit) < keep)
            {
                var away = c - layout.Exit;
                if (away.sqrMagnitude < 1e-4f) away = Vector2.right;
                var to = layout.Exit + away.normalized * keep;
                var r = interior.Inflated(-0.8f);
                c = new Vector2(Mathf.Clamp(to.x, r.MinX, r.MaxX), Mathf.Clamp(to.y, r.MinZ, r.MaxZ));
            }
            if (nav != null && nav.TrySnap(c, out var at)) c = at;
            return new Vector3(c.x, 0f, c.y);
        }

        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        /// <summary>Is this body close enough to the room's altar (with <paramref name="slack"/> metres more)?</summary>
        public bool AtAltar(Health who, int room, float slack = 0f) =>
            who != null && who.Ragdoll != null && Run.Layout != null && HasReward(room) &&
            Flat(who.Ragdoll.Pelvis.position, AltarAt(room)) <= RewardDefaults.AltarReach + slack;

        /// <summary>
        /// The player in <paramref name="slot"/> (its body <paramref name="who"/>) takes card
        /// <paramref name="card"/> of its offer in <paramref name="room"/>. Decided here only (offline
        /// or the host). <paramref name="slack"/>: metres more for a client's body.
        /// </summary>
        public RewardRefusal Choose(int slot, int room, int card, Health who, float slack = 0f)
        {
            var why = Check(slot, room, card, who, slack, out var offer);
            if (why != RewardRefusal.None) return Refuse(slot, room, card, why);
            var c = offer.Cards[card];
            var mine = _slots[slot];
            switch (c.Kind)
            {
                case RewardKind.Heal:
                    who.Heal(RewardDefaults.HealFraction * who.MaxHealth);
                    mine.Heals++;
                    break;
                case RewardKind.Upgrade:
                {
                    float before = who.MaxHealth;
                    mine.Have.Add(c.Upgrade);
                    // A stance's card: one fights in it at once (Tab goes on to the others).
                    if (Upgrades.Of(c.Upgrade) is UpgradeSpec spec && spec.Opens != Stance.Normal) mine.Have.Stance = spec.Opens;
                    ApplyTo(who.gameObject, slot);
                    // More health to have: the more is there at once.
                    if (who.MaxHealth > before) who.Heal(who.MaxHealth - before);
                    break;
                }
                case RewardKind.Gear:
                {
                    var arm = who.GetComponent<SwordArmController>();
                    var field = Run.Items;
                    if (arm == null || field == null) return Refuse(slot, room, card, RewardRefusal.Gear);
                    offer.Pending = true;
                    MarkChanged(slot);
                    var floorItems = field;
                    field.AskToGive(arm, c.Item, answer =>
                    {
                        offer.Pending = false;
                        // The floor changed meanwhile: the offer is gone, and so is what it would have given.
                        if (!_slots[slot].Offers.Contains(offer) || Run.Items != floorItems) return;
                        if (answer != ItemRefusal.None)
                        {
                            Refuse(slot, room, card, RewardRefusal.Gear);
                            DungeonRun.Log(Inv($"reward gear refused slot={slot} room={room} item={c.Item.LogName()} why={answer}"));
                            MarkChanged(slot);
                            return;
                        }
                        Give(slot, offer, card);
                    });
                    return RewardRefusal.None;
                }
            }
            Give(slot, offer, card);
            return RewardRefusal.None;
        }

        void Give(int slot, Offer offer, int card)
        {
            var mine = _slots[slot];
            var c = offer.Cards[card];
            offer.Taken = card;
            if (c.Kind == RewardKind.Gear) mine.Gear.Add(c.Item);
            var who = BodyOf(slot);
            DungeonRun.Log(Inv($"reward taken slot={slot} room={offer.Room} floor={Run.Floor + 1} card={c} have={mine.Have} hp={(who != null ? who.Current : 0f):F1}/{(who != null ? who.MaxHealth : 0f):F0}"));
            Chosen?.Invoke(slot, offer.Room, c);
            MarkChanged(slot);
        }

        RewardRefusal Check(int slot, int room, int card, Health who, float slack, out Offer offer)
        {
            offer = null;
            if (!RewardsOn) return RewardRefusal.Off;
            if (Rules != null && Rules.IsOver) return RewardRefusal.Over;
            if (slot < 0 || slot >= RunRecord.Slots) return RewardRefusal.NoOffer;
            offer = _slots[slot].In(room);
            if (offer == null) return RewardRefusal.NoOffer;
            if (!offer.Open) return RewardRefusal.Taken;
            if (offer.Pending) return RewardRefusal.Busy;
            if (card < 0 || card >= offer.Cards.Count) return RewardRefusal.BadCard;
            if (_slots[slot].Have.AtLimit(offer.Cards[card])) return RewardRefusal.AtLimit;
            if (!Run.IsCleared(room)) return RewardRefusal.NotCleared;
            if (who == null || who.IsDead || who.Ragdoll == null || who.Ragdoll.IsLimp || SlotOf(who) != slot) return RewardRefusal.Down;
            if (!AtAltar(who, room, slack)) return RewardRefusal.TooFar;
            return RewardRefusal.None;
        }

        RewardRefusal Refuse(int slot, int room, int card, RewardRefusal why)
        {
            Refusals++;
            LastRefusal = why;
            DungeonRun.Log(Inv($"reward refused slot={slot} room={room} card={card} why={why}"));
            return why;
        }

        /// <summary>
        /// This peer's player asks for a card: decided here (offline, the host), or sent to the
        /// host (a co-op client; the answer is what it is told next). Returns the refusal here, or
        /// None once it was sent.
        /// </summary>
        public RewardRefusal Ask(int room, int card)
        {
            if (Authority) return Choose(LocalSlot, room, card, Me?.Invoke());
            if (SendChoice == null) return RewardRefusal.Off;
            SendChoice(room, card);
            return RewardRefusal.None;
        }

        /// <summary>The open offer of this peer's player whose altar it stands at, if any (-1: none).</summary>
        public int OfferInReach()
        {
            if (!RewardsOn || Run == null || Run.Layout == null || (Rules != null && Rules.IsOver)) return -1;
            var me = Me?.Invoke();
            if (me == null || me.IsDead) return -1;
            foreach (var o in Mine.Offers)
                if (o.Open && !o.Pending && Run.IsCleared(o.Room) && AtAltar(me, o.Room)) return o.Room;
            return -1;
        }

        // ------------------------------------------------------------------ co-op

        /// <summary>A co-op client: its own rewards as the host has them.</summary>
        public void ApplyShown(int slot, PlayerRewards told)
        {
            KnowLocalSlot(slot);
            Of(slot).CopyFrom(told);
            MarkChanged(slot);
        }

        /// <summary>A session is over and this peer plays on alone: its own rewards (those of <paramref name="slot"/>) become the offline player's, the others go.</summary>
        public void KeepOnly(int slot)
        {
            var mine = new PlayerRewards();
            mine.CopyFrom(Of(slot));
            foreach (var s in _slots) s.Clear();
            _slots[0].CopyFrom(mine);
            _slots[0].Offers.Clear(); // the floor is built afresh: its rooms are not cleared
            _localSlotKnown = 0;
            for (int s = 0; s < _slots.Length; s++) MarkChanged(s);
        }

        /// <summary>A co-op host: the player in this slot left; whoever takes the slot later begins with nothing.</summary>
        public void ForgetSlot(int slot)
        {
            Of(slot).Clear();
            MarkChanged(slot);
        }

        // ------------------------------------------------------------------ the altars

        void Update()
        {
            if (Run == null || Run.Layout == null || Run.World == null) return;
            if (!RewardsOn) return;
            // An altar in every cleared room that has a reward, on every peer (a client sees the
            // host's rooms cleared); lit while this peer's player may take something there.
            for (int r = 0; r < Run.Layout.Rooms.Count; r++)
            {
                if (!Run.IsCleared(r) || !HasReward(r) || AltarIn(r) != null) continue;
                _altars.Add(RewardAltar.Build(Run.World.transform, r, AltarAt(r)));
            }
            ShowAltars();
        }

        /// <summary>Each altar lit while this peer's player has something to take there.</summary>
        void ShowAltars()
        {
            var mine = Mine;
            for (int i = _altars.Count - 1; i >= 0; i--)
            {
                var a = _altars[i];
                if (a == null) { _altars.RemoveAt(i); continue; }
                var o = mine.In(a.Room);
                a.Show(o != null && o.Open);
            }
        }

        public RewardAltar AltarIn(int room)
        {
            foreach (var a in _altars) if (a != null && a.Room == room) return a;
            return null;
        }
    }
}
