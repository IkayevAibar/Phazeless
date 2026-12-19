using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// What a run's summary says, counted as the events come (<see cref="RunLog"/>), and the
    /// summary itself in Russian (<see cref="Text"/>). Counts the players' side: everything the
    /// players took and dealt, together; the per-player numbers are in the events.
    /// </summary>
    public sealed partial class RunLogTotals
    {
        public sealed class Floor
        {
            public int Number;
            public float Begin, End = -1f;
            public float Taken, Dealt;
            public int Kills, Swings, SwingHits, Parries, Downs;
            /// <summary>The lowest health of any player on it (points, and of its maximum).</summary>
            public float LowestHealth = float.PositiveInfinity, LowestShare = 1f;
        }

        public string Role = "solo";
        public string Began = "";
        public string Difficulty = "";
        public int Kicks, KicksLanded;
        /// <summary>How often each run's card did something (PerkCueKind in lower case: crit, lightning...).</summary>
        public readonly SortedDictionary<string, int> CardsFired = new SortedDictionary<string, int>(System.StringComparer.Ordinal);
        public int Seed, Floors, Players = 1;
        public string Result = "";
        public int FloorReached;
        public float Seconds;
        public float Taken, Dealt, Healed;
        public int HitsTaken, HitsDealt, Kills, Deaths, Raises;
        public int Swings, SwingHits, SwingsClashed, SwingsParried, SwingsCancelled, SwingsMissed;
        public int Parries, GuardBreaks, Knockdowns, Drops, Pickups, Rewards;
        /// <summary>Unscaled seconds the run was open: in a fight, walking, in a menu (pause, cards, the end screen).</summary>
        public float CombatSeconds, WalkSeconds, MenuSeconds;
        public float BossBegin = -1f, BossEnd = -1f;
        public readonly List<Floor> PerFloor = new List<Floor>();
        public readonly SortedDictionary<string, float> TakenByKind = new SortedDictionary<string, float>(System.StringComparer.Ordinal);
        public readonly SortedDictionary<string, float> TakenByWeapon = new SortedDictionary<string, float>(System.StringComparer.Ordinal);
        public readonly SortedDictionary<string, float> DealtByWeapon = new SortedDictionary<string, float>(System.StringComparer.Ordinal);
        /// <summary>How many of each event of others' (<see cref="RunLog.Record"/>): dash, kick, ...</summary>
        public readonly SortedDictionary<string, float> Custom = new SortedDictionary<string, float>(System.StringComparer.Ordinal);
        /// <summary>Seconds from an enemy's first wound to its death, one per kill.</summary>
        public readonly List<float> KillTimes = new List<float>();

        public Floor Current => PerFloor.Count > 0 ? PerFloor[PerFloor.Count - 1] : null;

        public static void Add(SortedDictionary<string, float> to, string key, float amount)
        {
            key = string.IsNullOrEmpty(key) ? "?" : key;
            to.TryGetValue(key, out float had);
            to[key] = had + amount;
        }

        // ------------------------------------------------------------------ the summary

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>A number the Russian way: a comma before the decimals.</summary>
        public static string N(float v, int decimals = 0) => v.ToString("F" + decimals, Inv).Replace('.', ',');

        public static string Clock(float seconds)
        {
            if (!(seconds >= 0f)) seconds = 0f;
            int s = (int)seconds;
            return s >= 3600 ? string.Format(Inv, "{0}:{1:00}:{2:00}", s / 3600, s / 60 % 60, s % 60) : string.Format(Inv, "{0}:{1:00}", s / 60, s % 60);
        }

        static string Percent(float part, float whole) => whole > 0f ? N(100f * part / whole) + " %" : "—";

        static string ResultText(string r) =>
            r == "won" ? "победа" : r == "lost" ? "поражение" : r == "abandoned" ? "брошен (выход в меню или закрытие игры)" : r;

        static string RoleText(string r) => r == "host" ? "хост" : r == "client" ? "клиент (знает не всё: только то, что видит)" : "один";

        static string KindText(string k)
        {
            switch (k)
            {
                case "skeleton": return "скелет";
                case "ghoul": return "упырь";
                case "brute": return "громила";
                case "warden": return "Страж склепа";
                case "player": return "игрок";
                case "?": return "без удара (падение и прочее)";
                default: return k;
            }
        }

        static string CardText(string k)
        {
            switch (k)
            {
                case "crit": return "критических ударов";
                case "smite": return "кар";
                case "lightning": return "молний";
                case "followup": return "возвратных ударов";
                case "riposteready": return "ответов готово";
                case "cleave": return "рассечений";
                case "heal": return "лечений за убийство";
                case "secondwind": return "вторых дыханий";
                case "sweep": return "размахов";
                case "stancechanged": return "смен стойки";
                case "charge": return "зарядов";
                case "flourish": return "росчерков";
                case "tempest": return "бурь";
                case "execution": return "казней";
                default: return k;
            }
        }

        static string CauseText(string k)
        {
            switch (k)
            {
                case "kick": return "пинок";
                case "wall": return "удар о стену";
                case "body": return "тело в тело";
                case "crate": return "ящик";
                case "burst": return "взрыв карточки";
                case "lightning": return "молния (карточка)";
                case "cleave": return "рассечение (карточка)";
                case "spikes": return "шипы у стены";
                case "floor-spikes": return "плита с шипами";
                case "fire": return "огонь";
                case "slam-shock": return "волна удара о пол";
                case "shove": return "тычок";
                default: return k;
            }
        }

        static void Table(StringBuilder sb, string title, SortedDictionary<string, float> d, bool kinds)
        {
            sb.Append(title).Append(": ");
            if (d.Count == 0) { sb.Append("—\n"); return; }
            var list = new List<KeyValuePair<string, float>>(d);
            list.Sort((a, b) => b.Value.CompareTo(a.Value));
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(kinds ? KindText(list[i].Key) : CauseText(list[i].Key)).Append(' ').Append(N(list[i].Value));
            }
            sb.Append('\n');
        }

        public string Text()
        {
            var sb = new StringBuilder(2048);
            sb.Append("Забег ").Append(Began).Append(", зерно ").Append(Seed.ToString(Inv)).Append(", роль: ").Append(RoleText(Role));
            if (Players > 1) sb.Append(", игроков: ").Append(Players.ToString(Inv));
            sb.Append('\n');
            if (Difficulty != "") sb.Append("Сложность: ").Append(Difficulty).Append('\n');
            sb.Append("Итог: ").Append(ResultText(Result)).Append("; этаж ").Append(FloorReached.ToString(Inv)).Append(" из ").Append(Floors.ToString(Inv))
              .Append("; время ").Append(Clock(Seconds)).Append(" (без пауз)\n\n");

            int counted = Swings - SwingsCancelled;
            sb.Append("Убито врагов: ").Append(Kills.ToString(Inv)).Append(". Смертей и падений без сознания: ").Append(Deaths.ToString(Inv));
            if (Raises > 0) sb.Append(", подъёмов: ").Append(Raises.ToString(Inv));
            sb.Append('\n');
            sb.Append("Урон получен (раны и оглушение вместе): ").Append(N(Taken)).Append(" (ударов ").Append(HitsTaken.ToString(Inv)).Append("); нанесён: ").Append(N(Dealt))
              .Append(" (ударов ").Append(HitsDealt.ToString(Inv)).Append("); вылечено: ").Append(N(Healed)).Append('\n');
            sb.Append("Меткость: ").Append(Percent(SwingHits, counted)).Append(" (попали ").Append(SwingHits.ToString(Inv)).Append(" из ").Append(counted.ToString(Inv))
              .Append(" ударов; встретили оружие или щит ").Append((SwingsClashed + SwingsParried).ToString(Inv)).Append(", из них парированы ").Append(SwingsParried.ToString(Inv))
              .Append("; мимо ").Append(SwingsMissed.ToString(Inv)).Append("; брошены до удара ").Append(SwingsCancelled.ToString(Inv)).Append(")\n");
            sb.Append("Парирований (ваших): ").Append(Parries.ToString(Inv)).Append("; защита сбита: ").Append(GuardBreaks.ToString(Inv))
              .Append("; сбиты с ног: ").Append(Knockdowns.ToString(Inv)).Append('\n');
            if (Role != "client") sb.Append("Пинков: ").Append(Kicks.ToString(Inv)).Append(" (попаданий ").Append(KicksLanded.ToString(Inv)).Append("; урона пинок не наносит)\n");
            if (CardsFired.Count > 0)
            {
                sb.Append("Карточки сработали: ");
                bool first = true;
                foreach (var kv in CardsFired)
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    sb.Append(CardText(kv.Key)).Append(' ').Append(kv.Value.ToString(Inv));
                }
                sb.Append('\n');
            }
            sb.Append("Выпало с убитых: ").Append(Drops.ToString(Inv)).Append(", поднято с пола: ").Append(Pickups.ToString(Inv)).Append("; наград взято: ").Append(Rewards.ToString(Inv)).Append('\n');
            float all = CombatSeconds + WalkSeconds + MenuSeconds;
            sb.Append("Время: в бою ").Append(Percent(CombatSeconds, all)).Append(", в пути ").Append(Percent(WalkSeconds, all)).Append(", в меню ").Append(Percent(MenuSeconds, all))
              .Append(" (всего ").Append(Clock(all)).Append(" по часам)\n\n");

            sb.Append("По этажам:\n");
            sb.Append("  этаж | время | урон получен | нанесён | убито | меньше всего здоровья | меткость | парирований\n");
            foreach (var f in PerFloor)
            {
                float end = f.End >= 0f ? f.End : Seconds;
                sb.Append("  ").Append(f.Number.ToString(Inv)).Append(" | ").Append(Clock(end - f.Begin)).Append(" | ").Append(N(f.Taken)).Append(" | ").Append(N(f.Dealt))
                  .Append(" | ").Append(f.Kills.ToString(Inv)).Append(" | ");
                if (float.IsPositiveInfinity(f.LowestHealth)) sb.Append('—');
                else sb.Append(N(f.LowestHealth)).Append(" (").Append(N(100f * f.LowestShare)).Append(" %)");
                sb.Append(" | ").Append(Percent(f.SwingHits, f.Swings)).Append(" | ").Append(f.Parries.ToString(Inv)).Append('\n');
            }
            sb.Append('\n');
            Table(sb, "Урон по вам — от кого", TakenByKind, kinds: true);
            Table(sb, "Урон по вам — чем", TakenByWeapon, kinds: false);
            Table(sb, "Ваш урон — чем", DealtByWeapon, kinds: false);
            if (KillTimes.Count > 0)
            {
                var sorted = new List<float>(KillTimes);
                sorted.Sort();
                float sum = 0f;
                foreach (var k in sorted) sum += k;
                sb.Append("Убийство (от первой раны до смерти): в среднем ").Append(N(sum / sorted.Count, 1)).Append(" с, медиана ").Append(N(sorted[sorted.Count / 2], 1))
                  .Append(" с, быстрее всего ").Append(N(sorted[0], 1)).Append(" с, дольше всего ").Append(N(sorted[sorted.Count - 1], 1)).Append(" с\n");
            }
            else sb.Append("Убийство (от первой раны до смерти): —\n");
            if (Custom.Count > 0)
            {
                sb.Append("Прочие события: ");
                bool first = true;
                foreach (var pair in Custom)
                {
                    if (!first) sb.Append(", ");
                    first = false;
                    sb.Append(pair.Key).Append(" ×").Append(((int)pair.Value).ToString(Inv));
                }
                sb.Append('\n');
            }
            if (BossBegin >= 0f)
                sb.Append("Бой с боссом: ").Append(Clock((BossEnd >= 0f ? BossEnd : Seconds) - BossBegin)).Append(BossEnd >= 0f ? " (до его смерти)" : " (не убит)").Append('\n');
            FramesText(sb);
            return sb.ToString();
        }
    }
}
