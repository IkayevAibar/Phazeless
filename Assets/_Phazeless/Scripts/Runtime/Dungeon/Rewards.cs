using System.Collections.Generic;
using System.Globalization;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The numbers of the rewards between rooms that the players have not decided (Aibar approved:
    /// after a room with enemies is cleared each player chooses one of three rewards, healing, an
    /// upgrade for the run or gear). Each is a default chosen by Claude, kept here by name, and
    /// listed in STATUS.md.
    /// </summary>
    public static class RewardDefaults
    {
        /// <summary>Cards in an offer (fewer only if there are not as many to offer).</summary>
        public const int CardsPerOffer = 3;
        /// <summary>Below this share of full health an offer always has a healing card.</summary>
        public const float HealCardBelow = 0.5f;
        /// <summary>At or above this share of full health no healing card is offered at all (it would give nothing).</summary>
        public const float NoHealCardFrom = 0.9f;
        /// <summary>The healing card gives back this share of full health, in each pool.</summary>
        public const float HealFraction = 0.5f;
        /// <summary>Metres between the pelvis and the altar within which the cards may be opened and a choice counts.</summary>
        public const float AltarReach = 1.8f;
        /// <summary>Metres more the host allows a co-op client (its body is where the host saw it a moment ago).</summary>
        public const float RemoteSlack = 0.6f;
        /// <summary>Weights of the draw for the cards after a forced healing card: each upgrade not at its limit, each piece of gear, the healing card.</summary>
        public const int UpgradeWeight = 4, GearWeight = 2, HealWeight = 10;
        /// <summary>At most this many gear cards in one offer.</summary>
        public const int MaxGearCards = 1;
        /// <summary>Alone the open cards stop the game (as the pause menu does); in co-op the world goes on.</summary>
        public const bool CardsPauseAlone = true;
        /// <summary>No reward after the boss: its death ends the run. (Written here so it is found.)</summary>
        public const bool RewardAfterBoss = false;
        /// <summary>A player who joins a session gets no reward from rooms cleared before it came. (Written here so it is found.)</summary>
        public const bool LateJoinerGetsOldRooms = false;
        /// <summary>The salt of the offers' random numbers (DungeonRandom.Derive), so that they draw nothing from the layout's.</summary>
        public const int Salt = 0x52455744; // "REWD"
    }

    /// <summary>What a card gives. The numbers go over the wire.</summary>
    public enum RewardKind : byte
    {
        None = 0,
        Heal = 1,
        Upgrade = 2,
        Gear = 3,
    }

    /// <summary>
    /// One card of an offer: a kind and what of it (an <see cref="UpgradeId"/>, an <see cref="ItemKind"/>;
    /// nothing for healing). Two bytes on the wire.
    /// </summary>
    public struct RewardCard : System.IEquatable<RewardCard>
    {
        public RewardKind Kind;
        public byte Value;

        public static RewardCard Heal => new RewardCard { Kind = RewardKind.Heal };
        public static RewardCard Of(UpgradeId id) => new RewardCard { Kind = RewardKind.Upgrade, Value = (byte)id };
        public static RewardCard Of(ItemKind item) => new RewardCard { Kind = RewardKind.Gear, Value = (byte)item };

        public UpgradeId Upgrade => (UpgradeId)Value;
        public ItemKind Item => (ItemKind)Value;

        /// <summary>Something a peer could make sense of (a message from elsewhere).</summary>
        public bool IsKnown =>
            Kind == RewardKind.Heal || (Kind == RewardKind.Upgrade && Upgrades.Of(Upgrade) != null) ||
            (Kind == RewardKind.Gear && Loadouts.IsKnownItem(Value));

        public bool Equals(RewardCard o) => Kind == o.Kind && Value == o.Value;
        public override bool Equals(object obj) => obj is RewardCard o && Equals(o);
        public override int GetHashCode() => ((int)Kind << 8) | Value;

        /// <summary>For the log: "heal", "upgrade:quick-hands", "gear:mace".</summary>
        public override string ToString() =>
            Kind == RewardKind.Heal ? "heal" : Kind == RewardKind.Upgrade ? "upgrade:" + (Upgrades.Of(Upgrade)?.LogName ?? Value.ToString(CultureInfo.InvariantCulture))
            : Kind == RewardKind.Gear ? "gear:" + Item.LogName() : "none";
    }

    /// <summary>The upgrades. The numbers go over the wire: never reuse one.</summary>
    public enum UpgradeId : byte
    {
        Vigour = 1,
        QuickHands = 2,
        HeavyHand = 3,
        SureFeet = 4,
        Breaker = 5,
        LightStep = 6,
        SecondWind = 7,
        Bloodthirst = 8,
        SteadyGuard = 9,
        HelpingHand = 10,
        ToughSkin = 11,
        NoRespite = 12,
    }

    /// <summary>
    /// One upgrade: its name and line for the card (Russian), how much one card of it gives
    /// (<see cref="Per"/>), how many may be taken in a run, where it makes sense, and what it does
    /// to a body (<see cref="Apply"/>, given <see cref="Per"/> times the cards taken). The line is
    /// made from the same number, so the card always says what it does.
    /// </summary>
    public sealed class UpgradeSpec
    {
        public UpgradeId Id;
        public string Name;
        /// <summary>For the log.</summary>
        public string LogName;
        /// <summary>What it does, with {0} for the number (formatted by <see cref="Number"/>).</summary>
        public string Line;
        /// <summary>One card's worth: a share (0.15 is 15 %) or an amount, as <see cref="Percent"/> says.</summary>
        public float Per;
        /// <summary>Per is a share, written as a percentage; else a plain number.</summary>
        public bool Percent = true;
        /// <summary>Cards of it a player may take in one run.</summary>
        public int Max;
        /// <summary>Only in the Committed combat mode (it changes poise, the guard, the swings' speed, pauses or damage factor, which FreeAim's mouse-driven blade does not read).</summary>
        public bool CommittedOnly;
        /// <summary>Only in co-op (raising friends).</summary>
        public bool CoopOnly;
        /// <summary>What it does: (the body's upgrades, Per times the cards taken).</summary>
        public System.Action<PlayerUpgrades, float> Apply;

        // (A no-break space: a card's line must not break between the number and its sign.)
        public string Number(float value) =>
            Percent ? Mathf.RoundToInt(value * 100f).ToString(CultureInfo.InvariantCulture) + "\u00A0%" : Mathf.RoundToInt(value).ToString(CultureInfo.InvariantCulture);

        /// <summary>The card's line: what one more card gives.</summary>
        public string CardLine => string.Format(CultureInfo.InvariantCulture, Line, Number(Per));
        /// <summary>What <paramref name="count"/> cards give together (the list of what was taken).</summary>
        public string LineFor(int count) => string.Format(CultureInfo.InvariantCulture, Line, Number(Per * count));
    }

    /// <summary>
    /// The table of upgrades: one entry is one upgrade (another is a matter of one more entry
    /// here and its number in <see cref="UpgradeId"/>). What an entry does is applied on top of
    /// the body as it was made, in <see cref="PlayerUpgrades"/>, the one place where upgrades
    /// touch the fight; the base numbers of weapons, armour and enemies are never changed.
    /// </summary>
    public static class Upgrades
    {
        public static readonly UpgradeSpec[] All =
        {
            new UpgradeSpec { Id = UpgradeId.Vigour, Name = "Крепость", LogName = "vigour", Line = "здоровье +{0}", Per = 0.25f, Max = 3,
                Apply = (u, v) => u.Health.MaxHealth = u.Base.MaxHealth * (1f + v) },
            new UpgradeSpec { Id = UpgradeId.QuickHands, Name = "Быстрые руки", LogName = "quick-hands", Line = "удары быстрее на {0}", Per = 0.1f, Max = 3, CommittedOnly = true,
                Apply = (u, v) => { if (u.Arm != null) u.Arm.SwingSpeed = u.Base.SwingSpeed * (1f + v); } },
            new UpgradeSpec { Id = UpgradeId.HeavyHand, Name = "Тяжёлая рука", LogName = "heavy-hand", Line = "урон ваших ударов +{0}", Per = 0.15f, Max = 3, CommittedOnly = true,
                Apply = (u, v) => { if (u.Arm != null) u.Arm.StrikeBonus = 1f + v; } },
            new UpgradeSpec { Id = UpgradeId.SureFeet, Name = "Твёрдые ноги", LogName = "sure-feet", Line = "пропущенный удар отнимает на {0} меньше равновесия", Per = 0.2f, Max = 2, CommittedOnly = true,
                Apply = (u, v) =>
                {
                    u.Health.PoiseRules.LossPerBlunt = u.Base.LossPerBlunt * (1f - v);
                    u.Health.PoiseRules.LossPerPenetrating = u.Base.LossPerPenetrating * (1f - v);
                } },
            new UpgradeSpec { Id = UpgradeId.Breaker, Name = "Сокрушитель", LogName = "breaker", Line = "удар по оружию или щиту сбивает защиту и равновесие на {0} сильнее", Per = 0.5f, Max = 2, CommittedOnly = true,
                Apply = (u, v) => { if (u.Arm != null) u.Arm.GuardBreakBonus = 1f + v; } },
            new UpgradeSpec { Id = UpgradeId.LightStep, Name = "Лёгкий шаг", LogName = "light-step", Line = "ходьба и бег быстрее на {0}", Per = 0.08f, Max = 2,
                Apply = (u, v) =>
                {
                    if (u.Driver == null) return;
                    u.Driver.WalkSpeed = u.Base.WalkSpeed * (1f + v);
                    u.Driver.RunSpeed = u.Base.RunSpeed * (1f + v);
                } },
            new UpgradeSpec { Id = UpgradeId.SecondWind, Name = "Второе дыхание", LogName = "second-wind", Line = "равновесие возвращается на {0} быстрее", Per = 0.3f, Max = 2, CommittedOnly = true,
                Apply = (u, v) => u.Health.PoiseRules.RegenPerSecond = u.Base.PoiseRegen * (1f + v) },
            new UpgradeSpec { Id = UpgradeId.Bloodthirst, Name = "Жажда крови", LogName = "bloodthirst", Line = "+{0} здоровья за каждого убитого врага", Per = 6f, Percent = false, Max = 3,
                Apply = (u, v) => u.HealPerKill = v },
            new UpgradeSpec { Id = UpgradeId.SteadyGuard, Name = "Стойкая защита", LogName = "steady-guard", Line = "удары по вашему оружию и щиту изнашивают защиту на {0} меньше", Per = 0.25f, Max = 2, CommittedOnly = true,
                Apply = (u, v) => { if (u.Arm != null) u.Arm.GuardWearFactor = Mathf.Max(0.1f, 1f - v); } },
            new UpgradeSpec { Id = UpgradeId.HelpingHand, Name = "Верная рука", LogName = "helping-hand", Line = "друга поднимаете на {0} быстрее", Per = 0.4f, Max = 2, CoopOnly = true,
                Apply = (u, v) => u.RaiseRate = 1f + v },
            new UpgradeSpec { Id = UpgradeId.ToughSkin, Name = "Дублёная кожа", LogName = "tough-skin", Line = "урон по вам −{0}", Per = 0.1f, Max = 2, CommittedOnly = true,
                Apply = (u, v) =>
                {
                    u.Health.Takes.Blunt = u.Base.Takes.Blunt * (1f - v);
                    u.Health.Takes.Cutting = u.Base.Takes.Cutting * (1f - v);
                    u.Health.Takes.Piercing = u.Base.Takes.Piercing * (1f - v);
                } },
            new UpgradeSpec { Id = UpgradeId.NoRespite, Name = "Без передышки", LogName = "no-respite", Line = "пауза после удара короче на {0}", Per = 0.3f, Max = 2, CommittedOnly = true,
                Apply = (u, v) =>
                {
                    if (u.Arm == null) return;
                    u.Arm.SwingRules.CooldownSeconds = u.Base.CooldownSeconds * Mathf.Max(0.1f, 1f - v);
                    u.Arm.SwingRules.CooldownPerRecovery = u.Base.CooldownPerRecovery * Mathf.Max(0.1f, 1f - v);
                } },
        };

        public static UpgradeSpec Of(UpgradeId id)
        {
            foreach (var u in All) if (u.Id == id) return u;
            return null;
        }

        /// <summary>The largest id in the table (for the size of a <see cref="UpgradeSet"/>).</summary>
        public const int MaxId = 31;

        /// <summary>May this upgrade be offered in this game at all?</summary>
        public static bool Fits(UpgradeSpec u, bool committed, bool coop) => (!u.CommittedOnly || committed) && (!u.CoopOnly || coop);
    }

    /// <summary>How many cards of each upgrade one player has taken in this run.</summary>
    public sealed class UpgradeSet
    {
        readonly byte[] _count = new byte[Upgrades.MaxId + 1];

        public int Count(UpgradeId id) => (int)id <= Upgrades.MaxId ? _count[(int)id] : 0;

        /// <summary>Is this card an upgrade of which the player already has all a run allows?</summary>
        public bool AtLimit(RewardCard card) =>
            card.Kind == RewardKind.Upgrade && Upgrades.Of(card.Upgrade) is UpgradeSpec u && Count(u.Id) >= u.Max;

        public int Total
        {
            get
            {
                int n = 0;
                foreach (var c in _count) n += c;
                return n;
            }
        }

        public bool IsEmpty => Total == 0;

        public void Add(UpgradeId id)
        {
            if ((int)id <= Upgrades.MaxId && _count[(int)id] < 255) _count[(int)id]++;
        }

        public void Set(UpgradeId id, int count)
        {
            if ((int)id <= Upgrades.MaxId) _count[(int)id] = (byte)Mathf.Clamp(count, 0, 255);
        }

        public void Clear() => System.Array.Clear(_count, 0, _count.Length);
        public void CopyFrom(UpgradeSet o) => System.Array.Copy(o._count, _count, _count.Length);

        public bool SameAs(UpgradeSet o)
        {
            for (int i = 0; i < _count.Length; i++) if (_count[i] != o._count[i]) return false;
            return true;
        }

        /// <summary>The upgrades taken, in the table's order, each with its count.</summary>
        public IEnumerable<(UpgradeSpec Spec, int Count)> Taken()
        {
            foreach (var u in Upgrades.All)
            {
                int n = Count(u.Id);
                if (n > 0) yield return (u, n);
            }
        }

        /// <summary>For the log: "vigour=2,quick-hands=1" (empty: "none").</summary>
        public override string ToString()
        {
            var parts = new List<string>();
            foreach (var (spec, n) in Taken()) parts.Add(spec.LogName + "=" + n.ToString(CultureInfo.InvariantCulture));
            return parts.Count == 0 ? "none" : string.Join(",", parts);
        }
    }

    /// <summary>What an offer is made for: one player, after one room.</summary>
    public struct OfferContext
    {
        public int RunSeed, Floor, Room, Slot;
        /// <summary>The player's health as a share of full (the lower pool), 0 if it is down.</summary>
        public float Health;
        public UpgradeSet Have;
        public Loadout Holds;
        public Outfit Wears;
        public bool Coop, Committed, Armour;
    }

    /// <summary>The cards one player is offered after one room: made once, when the room is cleared, from the run's seed.</summary>
    public static class RewardOffers
    {
        /// <summary>Weapons a gear card may be (what lies on a floor, less bare hands).</summary>
        public static readonly ItemKind[] GearWeapons = { ItemKind.Sword, ItemKind.Mace, ItemKind.Axe, ItemKind.Spear, ItemKind.Greatsword, ItemKind.Halberd, ItemKind.Dagger };
        public static readonly ItemKind[] GearArmour = { ItemKind.PaddedCoat, ItemKind.Mail, ItemKind.Breastplate, ItemKind.Helmet };

        /// <summary>
        /// The offer: up to <see cref="RewardDefaults.CardsPerOffer"/> different cards. Below
        /// <see cref="RewardDefaults.HealCardBelow"/> of its health the first is healing; the rest
        /// are drawn by weight among the upgrades it may still take, gear it does not have (at most
        /// <see cref="RewardDefaults.MaxGearCards"/>; in the Committed mode only) and healing (not
        /// near full health). The same context gives the same cards.
        /// </summary>
        public static List<RewardCard> Make(in OfferContext c)
        {
            var cards = new List<RewardCard>(RewardDefaults.CardsPerOffer);
            var rng = new DungeonRandom(DungeonRandom.Derive(unchecked(c.RunSeed ^ RewardDefaults.Salt), c.Floor * 64 + c.Room, c.Slot));
            bool healOffered = c.Health < RewardDefaults.HealCardBelow;
            if (healOffered) cards.Add(RewardCard.Heal);

            var bag = new List<(RewardCard Card, int Weight)>();
            foreach (var u in Upgrades.All)
            {
                if (!Upgrades.Fits(u, c.Committed, c.Coop)) continue;
                if (c.Have != null && c.Have.Count(u.Id) >= u.Max) continue;
                bag.Add((RewardCard.Of(u.Id), RewardDefaults.UpgradeWeight));
            }
            if (c.Committed)
            {
                foreach (var w in GearWeapons)
                    if (ItemField.IsUseful(c.Holds, w)) bag.Add((RewardCard.Of(w), RewardDefaults.GearWeight));
                if (ItemField.IsUseful(c.Holds, ItemKind.Shield)) bag.Add((RewardCard.Of(ItemKind.Shield), RewardDefaults.GearWeight));
                if (c.Armour)
                    foreach (var a in GearArmour)
                        if (c.Wears.With(a) != c.Wears) bag.Add((RewardCard.Of(a), RewardDefaults.GearWeight));
            }
            if (!healOffered && c.Health < RewardDefaults.NoHealCardFrom) bag.Add((RewardCard.Heal, RewardDefaults.HealWeight));

            int gear = 0;
            while (cards.Count < RewardDefaults.CardsPerOffer && bag.Count > 0)
            {
                int total = 0;
                foreach (var b in bag) total += b.Weight;
                int pick = rng.Range(0, total - 1), at = 0;
                for (; at < bag.Count - 1; at++)
                {
                    pick -= bag[at].Weight;
                    if (pick < 0) break;
                }
                var card = bag[at].Card;
                bag.RemoveAt(at);
                if (card.Kind == RewardKind.Gear)
                {
                    if (gear >= RewardDefaults.MaxGearCards) continue;
                    gear++;
                }
                cards.Add(card);
            }
            return cards;
        }
    }

    /// <summary>The words of the cards and of the lists of what was taken (Russian: players read them).</summary>
    public static class RewardText
    {
        public static string Title(RewardCard card)
        {
            switch (card.Kind)
            {
                case RewardKind.Heal: return "Перевязка";
                case RewardKind.Upgrade: return Upgrades.Of(card.Upgrade)?.Name ?? "?";
                case RewardKind.Gear: return ItemWords.Title(card.Item);
                default: return "";
            }
        }

        /// <summary>
        /// The card's one plain line, with its number. Gear says what it replaces (given what
        /// the player holds and wears); an upgrade how many of it the player has, if any.
        /// </summary>
        public static string Line(RewardCard card, Loadout holds, Outfit wears, UpgradeSet have)
        {
            switch (card.Kind)
            {
                case RewardKind.Heal:
                    return $"вернуть {Mathf.RoundToInt(RewardDefaults.HealFraction * 100f)}\u00A0% здоровья";
                case RewardKind.Upgrade:
                {
                    var u = Upgrades.Of(card.Upgrade);
                    if (u == null) return "";
                    int n = have != null ? have.Count(u.Id) : 0;
                    string line = Capital(u.CardLine);
                    if (n >= u.Max) return $"{line} (уже {n} из {u.Max}: больше нельзя, выберите другую)";
                    return n > 0 ? $"{line} (уже {n} из {u.Max})" : line;
                }
                case RewardKind.Gear:
                    return GearLine(card.Item, holds, wears);
                default:
                    return "";
            }
        }

        public static string GearLine(ItemKind item, Loadout holds, Outfit wears)
        {
            if (Armours.Of(item) is ArmourSpec armour)
            {
                var worn = wears.In(armour.Slot);
                return worn.HasValue ? "надеть вместо " + ItemWords.Genitive(worn.Value) : "надеть (сейчас ничего не надето)";
            }
            var after = holds.With(item);
            Loadouts.LeftOver(holds, after, out bool weapon, out bool shield);
            if (item == ItemKind.Shield)
                return weapon ? $"в левую руку; {ItemWords.Of(holds.Weapon())} придётся бросить" : "в левую руку";
            string line = "в руки вместо " + ItemWords.Genitive(holds.Weapon());
            if (shield) line += "; щит придётся бросить (двуручное)";
            return line;
        }

        static string Capital(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

        /// <summary>The list of what a player took in this run, one line per kind of card ("Крепость ×2 — здоровье +50 %").</summary>
        public static List<string> TakenLines(UpgradeSet have, int heals, IReadOnlyList<ItemKind> gear)
        {
            var lines = new List<string>();
            if (have != null)
                foreach (var (spec, n) in have.Taken())
                    lines.Add(spec.Name + (n > 1 ? " ×" + n.ToString(CultureInfo.InvariantCulture) : "") + " — " + spec.LineFor(n));
            if (heals > 0) lines.Add("Перевязка" + (heals > 1 ? " ×" + heals.ToString(CultureInfo.InvariantCulture) : ""));
            if (gear != null && gear.Count > 0)
            {
                var names = new List<string>();
                foreach (var g in gear) names.Add(ItemWords.Of(g));
                lines.Add("Снаряжение: " + string.Join(", ", names));
            }
            return lines;
        }
    }
}
