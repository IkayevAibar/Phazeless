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
        /// <summary>
        /// Weights of the draw for the cards after a forced healing card: each card that changes the
        /// fight (a path's), each plain number upgrade not at its limit, each piece of gear, the healing
        /// card. (Before 18 December: no behaviour cards, upgrades 4, gear 2. Since 19 December every
        /// upgrade changes the fight; the plain number ones are gone.)
        /// </summary>
        public const int BehaviourWeight = 6, UpgradeWeight = 2, GearWeight = 1, HealWeight = 10;
        /// <summary>At least this many cards of an offer change the fight, as long as there are such cards left to offer.</summary>
        public const int MinBehaviourCards = 2;
        /// <summary>
        /// Which rooms give a reward: the second room with enemies and the last one before the way down
        /// (on the boss's floor: before the boss's hall), so about two a floor, ten a run. The other
        /// rooms with enemies give back <see cref="SmallHealFraction"/> of health to everybody alive.
        /// Tests of the rule before 18 December (a reward after every room with enemies) set
        /// <see cref="EveryEnemyRoom"/>.
        /// </summary>
        public const int RewardAfterFight = 2;
        public static bool EveryEnemyRoom = false;
        /// <summary>Share of full health given back when a room without a reward is cleared.</summary>
        public const float SmallHealFraction = 0.15f;

        /// <summary>Does this room of this floor give a reward when it is cleared? (See <see cref="RewardAfterFight"/>.)</summary>
        public static bool IsRewardRoom(DungeonLayout layout, int room)
        {
            if (layout == null || room < 0 || room >= layout.Rooms.Count) return false;
            if (room == layout.BossRoom && !RewardAfterBoss) return false;
            if (layout.Rooms[room].EnemySpawns.Count == 0) return false;
            if (EveryEnemyRoom) return true;
            int nth = 0, last = -1, second = -1;
            for (int r = 0; r < layout.Rooms.Count; r++)
            {
                if (layout.Rooms[r].EnemySpawns.Count == 0 || r == layout.BossRoom) continue;
                nth++;
                if (nth == RewardAfterFight) second = r;
                last = r;
            }
            return room == second || room == last;
        }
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

    /// <summary>
    /// The upgrades. The numbers go over the wire: never reuse one. Retired on 19 December (flat
    /// numbers, and every card of the kick, the dash and the walls): 1-7, 9-12, 15-22, 24.
    /// </summary>
    public enum UpgradeId : byte
    {
        Bloodthirst = 8,
        /// <summary>The block's answer (until 19 December: +60 % damage; since then a sure critical blow).</summary>
        Riposte = 13,
        Sweep = 14,
        Fury = 23,
        // 19 December: cards that change how a blow goes.
        FollowUp = 25,
        Crit = 26,
        Lightning = 27,
        Smite = 28,
        /// <summary>The cleave; since the paths (protocol 16) the brute's top, «Палач», which also steadies.</summary>
        Cleave = 29,
        SecondWind = 30,
        // 19 December, the paths (protocol 16).
        StanceQuick = 31,
        Flourish = 32,
        StanceHeavy = 33,
        StanceStorm = 34,
        ChainLightning = 35,
        ThunderGuard = 36,
        Tempest = 37,
        Spark = 38,
        Thunderclap = 39,
        BladeMaster = 40,
    }

    /// <summary>
    /// The path a card belongs to (a tag on the card, a column of the path screen). A path's first
    /// step is its stance; its later steps need the stance, its top needs one of them as well.
    /// </summary>
    public enum UpgradePath : byte
    {
        None = 0,
        /// <summary>Quick and precise: the quick stance, critical blows, the return cut.</summary>
        Duelist = 1,
        /// <summary>Heavy and wide: the heavy stance, the sweep, the smite, the executioner.</summary>
        Brute = 2,
        /// <summary>Charge and discharge: the storm stance, lightning.</summary>
        Storm = 3,
        /// <summary>Health and rage, open to all: health for kills, second wind, fury.</summary>
        Blood = 4,
        /// <summary>Two paths at once (both their stances): the cards between the columns.</summary>
        Duo = 5,
    }

    public static class UpgradePaths
    {
        public static string Word(UpgradePath p) =>
            p == UpgradePath.Duelist ? "дуэлянт" : p == UpgradePath.Brute ? "громила" : p == UpgradePath.Storm ? "гроза"
            : p == UpgradePath.Blood ? "кровь" : p == UpgradePath.Duo ? "связка" : "свойство";

        /// <summary>The column's heading on the path screen.</summary>
        public static string Title(UpgradePath p) =>
            p == UpgradePath.Duelist ? "Дуэлянт" : p == UpgradePath.Brute ? "Громила" : p == UpgradePath.Storm ? "Гроза"
            : p == UpgradePath.Blood ? "Кровь" : p == UpgradePath.Duo ? "Связки" : "";

        /// <summary>One line under the heading: what the path is about.</summary>
        public static string Motto(UpgradePath p) =>
            p == UpgradePath.Duelist ? "быстро и точно" : p == UpgradePath.Brute ? "тяжело и широко" : p == UpgradePath.Storm ? "заряд и разряд"
            : p == UpgradePath.Blood ? "открыта всем" : p == UpgradePath.Duo ? "две стойки сразу" : "";

        public static Color Colour(UpgradePath p) =>
            p == UpgradePath.Duelist ? new Color(0.85f, 0.9f, 1f) : p == UpgradePath.Brute ? new Color(1f, 0.6f, 0.25f)
            : p == UpgradePath.Storm ? new Color(0.45f, 0.75f, 1f)
            : p == UpgradePath.Blood ? new Color(0.95f, 0.3f, 0.3f) : p == UpgradePath.Duo ? new Color(0.8f, 0.55f, 1f) : new Color(0.6f, 0.6f, 0.6f);

        /// <summary>The paths with a stance, in the screen's order.</summary>
        public static readonly UpgradePath[] WithStance = { UpgradePath.Duelist, UpgradePath.Brute, UpgradePath.Storm };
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
        /// <summary>The way it changes the fight (None: a plain number, a minority of the cards).</summary>
        public UpgradePath Path;
        /// <summary>A card it does not go with: whoever has one is not offered the other (choose a path). 0: none.</summary>
        public UpgradeId Excludes;
        /// <summary>The step of its path: 1 (the stance, or open to all), 2 (needs the stance), 3 (the top: needs the stance and one step 2).</summary>
        public int Tier = 1;
        /// <summary>Cards it needs, every one (null: none).</summary>
        public UpgradeId[] Needs;
        /// <summary>Cards of which it needs at least one (null: none).</summary>
        public UpgradeId[] NeedsOneOf;
        /// <summary>The stance this card opens (Normal: none).</summary>
        public Stance Opens;
        /// <summary>A card of a path: what it changes is how one fights, not a number.</summary>
        public bool Behaviour => Path != UpgradePath.None;
        /// <summary>What it does: (the body's upgrades, Per times the cards taken).</summary>
        public System.Action<PlayerUpgrades, float> Apply;

        // (A no-break space: a card's line must not break between the number and its sign.)
        public string Number(float value) =>
            Percent ? Mathf.RoundToInt(value * 100f).ToString(CultureInfo.InvariantCulture) + "\u00A0%"
            : Mathf.Approximately(value, Mathf.Round(value)) ? Mathf.RoundToInt(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.#", CultureInfo.InvariantCulture).Replace('.', ','); // 1,5 (Russian), not 2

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
        // Numbers: PerkTuning (Combat). A card whose Per is only shown says so; what it does is the perk.
        public static readonly UpgradeSpec[] All =
        {
            // ---------------------------------------------------------------- the duelist
            new UpgradeSpec { Id = UpgradeId.StanceQuick, Name = "Быстрая стойка", LogName = "stance-quick", Path = UpgradePath.Duelist, Tier = 1, Opens = Stance.Quick,
                Per = StanceTuning.QuickSpeed - 1f, Max = 1, CommittedOnly = true,
                Line = "стойка (Tab): удары сбоку на {0} быстрее, и каждый сразу возвращается ударом с другой стороны; урон −20\u00A0%, тяжёлого удара нет",
                Apply = (u, v) => u.Moves.Paths.Stances |= PathPerks.Bit(Stance.Quick) },
            new UpgradeSpec { Id = UpgradeId.Crit, Name = "Верный глаз", LogName = "crit", Path = UpgradePath.Duelist, Tier = 2, Needs = new[] { UpgradeId.StanceQuick },
                Per = 0.15f, Max = 2, CommittedOnly = true,
                Line = "в любой стойке: шанс {0}, что удар критический — вдвое больше урона",
                Apply = (u, v) => u.Moves.Perks.CritChance = v },
            new UpgradeSpec { Id = UpgradeId.Riposte, Name = "Ответный удар", LogName = "riposte", Path = UpgradePath.Duelist, Tier = 2, Needs = new[] { UpgradeId.StanceQuick },
                Per = PerkTuning.CritFactor, Percent = false, Max = 1, CommittedOnly = true,
                Line = "щит или клинок остановил удар врага — ваш следующий удар в ближайшие 1,5 с критический: урон ×{0}",
                Apply = (u, v) => u.Moves.Perks.Riposte = true },
            new UpgradeSpec { Id = UpgradeId.FollowUp, Name = "Возвратный удар", LogName = "follow-up", Path = UpgradePath.Duelist, Tier = 2, Needs = new[] { UpgradeId.StanceQuick },
                Per = CommittedSwing.FollowUpSpeed - 1f, Max = 1, CommittedOnly = true,
                Line = "и в обычной и грозовой стойке удар сбоку, доведённый до конца, сразу продолжается ударом с другой стороны, на {0} быстрее (держите кнопку)",
                Apply = (u, v) => u.Moves.Perks.FollowUp = true },
            new UpgradeSpec { Id = UpgradeId.Flourish, Name = "Росчерк", LogName = "flourish", Path = UpgradePath.Duelist, Tier = 3,
                Needs = new[] { UpgradeId.StanceQuick }, NeedsOneOf = new[] { UpgradeId.Crit, UpgradeId.Riposte, UpgradeId.FollowUp },
                Per = PathTuning.FlourishSpeed - 1f, Max = 1, CommittedOnly = true,
                Line = "вершина дуэлянта: после критического удара следующий начинается сразу, без паузы, и идёт на {0} быстрее",
                Apply = (u, v) => u.Moves.Paths.Flourish = true },
            // ---------------------------------------------------------------- the brute
            new UpgradeSpec { Id = UpgradeId.StanceHeavy, Name = "Тяжёлая стойка", LogName = "stance-heavy", Path = UpgradePath.Brute, Tier = 1, Opens = Stance.Heavy,
                Per = StanceTuning.HeavyGuardBreak, Percent = false, Max = 1, CommittedOnly = true,
                Line = "стойка (Tab): каждый удар — тяжёлый, сверху, без двойного щелчка, на 15\u00A0% медленнее; по защите и равновесию за ней бьёт ×{0} (медленный удар слабее, так что выходит примерно в полтора раза)",
                Apply = (u, v) => u.Moves.Paths.Stances |= PathPerks.Bit(Stance.Heavy) },
            new UpgradeSpec { Id = UpgradeId.Sweep, Name = "Размах", LogName = "sweep", Path = UpgradePath.Brute, Tier = 2, Needs = new[] { UpgradeId.StanceHeavy },
                Per = 0.5f, Max = 1, CommittedOnly = true,
                Line = "тяжёлый удар задевает всех врагов в 2 м от цели: каждому {0} его урона",
                Apply = (u, v) => u.Moves.Perks.Sweep = v },
            new UpgradeSpec { Id = UpgradeId.Smite, Name = "Кара", LogName = "smite", Path = UpgradePath.Brute, Tier = 2, Needs = new[] { UpgradeId.StanceHeavy },
                Per = PerkTuning.SmiteFactor - 1f, Max = 1, CommittedOnly = true,
                Line = "первый удар по ещё не раненому врагу: +{0} урона",
                Apply = (u, v) => u.Moves.Perks.Smite = true },
            new UpgradeSpec { Id = UpgradeId.Cleave, Name = "Палач", LogName = "executioner", Path = UpgradePath.Brute, Tier = 3,
                Needs = new[] { UpgradeId.StanceHeavy }, NeedsOneOf = new[] { UpgradeId.Sweep, UpgradeId.Smite },
                Per = PerkTuning.CleaveShare, Max = 1, CommittedOnly = true,
                Line = "вершина громилы: добивающий удар идёт дальше — ближайший враг в 2,5 м получает {0} его урона, а ваше равновесие сразу целое",
                Apply = (u, v) => { u.Moves.Perks.Cleave = true; u.Moves.Paths.Executioner = true; } },
            // ---------------------------------------------------------------- the storm
            new UpgradeSpec { Id = UpgradeId.StanceStorm, Name = "Грозовая стойка", LogName = "stance-storm", Path = UpgradePath.Storm, Tier = 1, Opens = Stance.Storm,
                Per = StanceTuning.StormCharges, Percent = false, Max = 1, CommittedOnly = true,
                Line = "стойка (Tab): каждый удар, что достал, — заряд (искры на клинке); {0}-й вызывает молнию: +12 урона сквозь доспех, враг шатается; сам клинок бьёт на 15\u00A0% слабее",
                Apply = (u, v) => u.Moves.Paths.Stances |= PathPerks.Bit(Stance.Storm) },
            new UpgradeSpec { Id = UpgradeId.Lightning, Name = "Гроза", LogName = "lightning", Path = UpgradePath.Storm, Tier = 2, Needs = new[] { UpgradeId.StanceStorm },
                Per = 0.12f, Max = 2, CommittedOnly = true,
                Line = "в любой стойке: шанс {0}, что удар сразу вызовет молнию",
                Apply = (u, v) => u.Moves.Perks.LightningChance = v },
            new UpgradeSpec { Id = UpgradeId.ChainLightning, Name = "Цепная молния", LogName = "chain-lightning", Path = UpgradePath.Storm, Tier = 2, Needs = new[] { UpgradeId.StanceStorm },
                Per = PathTuning.ChainShare, Max = 1, CommittedOnly = true,
                Line = "молния грозовой стойки перескакивает на ближайшего врага в 3 м: ему {0} её урона",
                Apply = (u, v) => u.Moves.Paths.Chain = true },
            new UpgradeSpec { Id = UpgradeId.ThunderGuard, Name = "Громовой отклик", LogName = "thunder-guard", Path = UpgradePath.Storm, Tier = 2, Needs = new[] { UpgradeId.StanceStorm },
                Per = 1f, Percent = false, Max = 1, CommittedOnly = true,
                Line = "в грозовой стойке щит или клинок, остановив удар врага, дают +{0} заряд",
                Apply = (u, v) => u.Moves.Paths.ThunderGuard = true },
            new UpgradeSpec { Id = UpgradeId.Tempest, Name = "Буря", LogName = "tempest", Path = UpgradePath.Storm, Tier = 3,
                Needs = new[] { UpgradeId.StanceStorm }, NeedsOneOf = new[] { UpgradeId.Lightning, UpgradeId.ChainLightning, UpgradeId.ThunderGuard },
                Per = PathTuning.TempestShare, Max = 1, CommittedOnly = true,
                Line = "вершина грозы: молния стойки сбивает с ног, а всех врагов в 2 м вокруг бьёт волной: {0} её урона",
                Apply = (u, v) => u.Moves.Paths.Tempest = true },
            // ---------------------------------------------------------------- blood (no stance; open to all)
            new UpgradeSpec { Id = UpgradeId.Bloodthirst, Name = "Жажда крови", LogName = "bloodthirst", Path = UpgradePath.Blood, Line = "+{0} здоровья за каждого убитого врага", Per = 8f, Percent = false, Max = 2,
                Apply = (u, v) => u.HealPerKill = v },
            new UpgradeSpec { Id = UpgradeId.SecondWind, Name = "Второе дыхание", LogName = "second-wind", Path = UpgradePath.Blood, Per = PerkTuning.SecondWindHeals, Max = 1, CommittedOnly = true,
                Line = "раз за этаж, когда здоровья меньше 25\u00A0%: +{0} здоровья и равновесие сразу",
                Apply = (u, v) => u.Moves.Perks.SecondWind = true },
            new UpgradeSpec { Id = UpgradeId.Fury, Name = "Ярость", LogName = "fury", Path = UpgradePath.Blood, Per = 0.25f, Max = 1, CommittedOnly = true,
                Line = "ниже 35\u00A0% здоровья вы бьёте сильнее и ходите быстрее на {0}",
                Apply = (u, v) => u.Moves.Perks.Fury = v },
            // ---------------------------------------------------------------- two paths (both stances)
            new UpgradeSpec { Id = UpgradeId.Spark, Name = "Искра", LogName = "spark", Path = UpgradePath.Duo, Tier = 2, Needs = new[] { UpgradeId.StanceQuick, UpgradeId.StanceStorm },
                Per = 1f, Percent = false, Max = 1, CommittedOnly = true,
                Line = "дуэлянт и гроза: критический удар в любой стойке — +{0} заряд, а полный заряд бьёт молнией в любой стойке",
                Apply = (u, v) => u.Moves.Paths.Spark = true },
            new UpgradeSpec { Id = UpgradeId.Thunderclap, Name = "Раскат", LogName = "thunderclap", Path = UpgradePath.Duo, Tier = 2, Needs = new[] { UpgradeId.StanceHeavy, UpgradeId.StanceStorm },
                Per = PathTuning.ThunderclapEvery, Percent = false, Max = 1, CommittedOnly = true,
                Line = "громила и гроза: тяжёлый удар, сбивший защиту, вызывает молнию на её хозяина (не чаще раза в {0} с)",
                Apply = (u, v) => u.Moves.Paths.Thunderclap = true },
            new UpgradeSpec { Id = UpgradeId.BladeMaster, Name = "Мастер клинка", LogName = "blade-master", Path = UpgradePath.Duo, Tier = 2, Needs = new[] { UpgradeId.StanceQuick, UpgradeId.StanceHeavy },
                Per = PerkTuning.CritFactor, Percent = false, Max = 1, CommittedOnly = true,
                Line = "дуэлянт и громила: стойка меняется мгновенно, и первый удар после смены — критический: урон ×{0}",
                Apply = (u, v) => u.Moves.Paths.BladeMaster = true },
        };

        public static UpgradeSpec Of(UpgradeId id)
        {
            foreach (var u in All) if (u.Id == id) return u;
            return null;
        }

        /// <summary>The largest id in the table (for the size of a <see cref="UpgradeSet"/>).</summary>
        public const int MaxId = 47;

        /// <summary>Does the player have what this card needs (its path's stance, one of the steps before a top)?</summary>
        public static bool Open(UpgradeSpec u, UpgradeSet have)
        {
            if (u.Needs != null)
                foreach (var id in u.Needs) if (have == null || have.Count(id) == 0) return false;
            if (u.NeedsOneOf != null && u.NeedsOneOf.Length > 0)
            {
                bool any = false;
                foreach (var id in u.NeedsOneOf) if (have != null && have.Count(id) > 0) { any = true; break; }
                if (!any) return false;
            }
            return true;
        }

        /// <summary>What a card still needs, in words for the path screen ("" if nothing).</summary>
        public static string NeedsText(UpgradeSpec u, UpgradeSet have)
        {
            var parts = new List<string>();
            if (u.Needs != null)
                foreach (var id in u.Needs) if (have == null || have.Count(id) == 0) parts.Add("«" + Of(id).Name + "»");
            if (u.NeedsOneOf != null && u.NeedsOneOf.Length > 0)
            {
                bool any = false;
                foreach (var id in u.NeedsOneOf) if (have != null && have.Count(id) > 0) any = true;
                if (!any)
                {
                    var names = new List<string>();
                    foreach (var id in u.NeedsOneOf) names.Add("«" + Of(id).Name + "»");
                    parts.Add("одна из: " + string.Join(", ", names));
                }
            }
            return parts.Count == 0 ? "" : "нужно: " + string.Join("; ", parts);
        }

        /// <summary>The stances a set of cards opens (a bit per Stance, Normal always).</summary>
        public static int StancesOf(UpgradeSet have)
        {
            int bits = PathPerks.Bit(Stance.Normal);
            foreach (var u in All) if (u.Opens != Stance.Normal && have != null && have.Count(u.Id) > 0) bits |= PathPerks.Bit(u.Opens);
            return bits;
        }

        /// <summary>May this upgrade be offered in this game at all?</summary>
        public static bool Fits(UpgradeSpec u, bool committed, bool coop) => (!u.CommittedOnly || committed) && (!u.CoopOnly || coop);

        /// <summary>The card <paramref name="u"/> does not go with, either way round (null: none).</summary>
        public static UpgradeSpec RivalOf(UpgradeSpec u)
        {
            if (u.Excludes != 0) return Of(u.Excludes);
            foreach (var o in All) if (o.Excludes == u.Id) return o;
            return null;
        }

        /// <summary>Is <paramref name="u"/> shut out by a card the player has (or does it shut out one the player has)?</summary>
        public static bool ShutOut(UpgradeSpec u, UpgradeSet have)
        {
            if (have == null) return false;
            if (u.Excludes != 0 && have.Count(u.Excludes) > 0) return true;
            foreach (var o in All) if (o.Excludes == u.Id && have.Count(o.Id) > 0) return true;
            return false;
        }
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

        /// <summary>The stance its player fights in (taken with Tab; a new floor's body takes it up again). Not a card.</summary>
        public Stance Stance;

        public void Clear() { System.Array.Clear(_count, 0, _count.Length); Stance = Stance.Normal; }
        public void CopyFrom(UpgradeSet o) { System.Array.Copy(o._count, _count, _count.Length); Stance = o.Stance; }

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
        /// <summary>Cards this player was already offered in this run (RewardCard.GetHashCode); may be null.</summary>
        public HashSet<int> Seen;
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

            // What may be offered, and how likely: a card already seen in this run hardly, while others are left.
            var behaviour = new List<(RewardCard Card, int Weight)>();
            var bag = new List<(RewardCard Card, int Weight)>();
            var seenAll = c.Seen;
            foreach (var u in Upgrades.All)
            {
                if (!Upgrades.Fits(u, c.Committed, c.Coop)) continue;
                if (c.Have != null && c.Have.Count(u.Id) >= u.Max) continue;
                if (Upgrades.ShutOut(u, c.Have)) continue;
                if (!Upgrades.Open(u, c.Have)) continue; // a path's later steps after its stance
                var card = RewardCard.Of(u.Id);
                if (u.Behaviour) behaviour.Add((card, RewardDefaults.BehaviourWeight));
                else bag.Add((card, RewardDefaults.UpgradeWeight));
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

            // A card already seen in this run comes back only once every other of its kind has been seen.
            DropSeen(behaviour, seenAll);
            DropSeen(bag, seenAll);

            // Without a stance yet, one card of the offer is a stance (the first step of a path).
            // It is one of the offer's cards that change the fight, so the last card may still be gear or a number.
            int stancesOffered = 0;
            if (c.Committed && !HasStance(c.Have) && cards.Count < RewardDefaults.CardsPerOffer)
            {
                var stances = new List<(RewardCard Card, int Weight)>();
                foreach (var b in behaviour)
                    if (Upgrades.Of(b.Card.Upgrade) is UpgradeSpec u && u.Opens != Stance.Normal) stances.Add(b);
                if (stances.Count == 0)
                    foreach (var u in Upgrades.All) // (seen before, all of them: offered again all the same)
                        if (u.Opens != Stance.Normal && Upgrades.Fits(u, c.Committed, c.Coop)) stances.Add((RewardCard.Of(u.Id), 1));
                if (stances.Count > 0)
                {
                    var stance = Draw(stances, ref rng);
                    cards.Add(stance);
                    stancesOffered++;
                    behaviour.RemoveAll(b => b.Card.Equals(stance));
                }
            }

            // First the cards that change the fight, then one from everything (them included).
            int gear = 0;
            int wantBehaviour = Mathf.Min(RewardDefaults.MinBehaviourCards - stancesOffered, RewardDefaults.CardsPerOffer - cards.Count);
            int got = 0;
            while (got < wantBehaviour && behaviour.Count > 0)
            {
                var card = Draw(behaviour, ref rng);
                if (OffersItsRival(cards, card.Upgrade)) continue; // two cards that shut each other out are not offered together
                cards.Add(card);
                got++;
            }
            bag.AddRange(behaviour);
            while (cards.Count < RewardDefaults.CardsPerOffer && bag.Count > 0)
            {
                var card = Draw(bag, ref rng);
                if (card.Kind == RewardKind.Gear)
                {
                    if (gear >= RewardDefaults.MaxGearCards) continue;
                    gear++;
                }
                if (card.Kind == RewardKind.Upgrade && OffersItsRival(cards, card.Upgrade)) continue;
                cards.Add(card);
            }
            return cards;
        }

        static bool HasStance(UpgradeSet have)
        {
            if (have == null) return false;
            foreach (var u in Upgrades.All) if (u.Opens != Stance.Normal && have.Count(u.Id) > 0) return true;
            return false;
        }

        /// <summary>Upgrades this player was offered before go out of the draw, as long as some it has not seen are left in it.</summary>
        static void DropSeen(List<(RewardCard Card, int Weight)> bag, HashSet<int> seen)
        {
            if (seen == null) return;
            bool unseen = false;
            foreach (var b in bag) if (b.Card.Kind == RewardKind.Upgrade && !seen.Contains(b.Card.GetHashCode())) { unseen = true; break; }
            if (!unseen) return;
            bag.RemoveAll(b => b.Card.Kind == RewardKind.Upgrade && seen.Contains(b.Card.GetHashCode()));
        }

        static bool OffersItsRival(List<RewardCard> cards, UpgradeId id)
        {
            var mine = Upgrades.Of(id);
            if (mine == null || Upgrades.RivalOf(mine) is not UpgradeSpec rival) return false;
            return cards.Contains(RewardCard.Of(rival.Id));
        }

        static RewardCard Draw(List<(RewardCard Card, int Weight)> bag, ref DungeonRandom rng)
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
            return card;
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
                    if (Upgrades.RivalOf(u) is UpgradeSpec rival) line += $" (не вместе с «{rival.Name}»)";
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
