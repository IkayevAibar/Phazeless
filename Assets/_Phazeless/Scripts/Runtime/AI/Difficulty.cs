using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>How hard a run is. The number goes over the wire (protocol 14) and into the settings file.</summary>
    public enum Difficulty : byte
    {
        /// <summary>«Спокойно»: the enemies of before (skill, health, damage, swing speed, mind), the whole of one's health back on a new floor.</summary>
        Calm = 0,
        /// <summary>«Обычно»: the default. Enemies press as a group and grow with the floor.</summary>
        Normal = 1,
        /// <summary>«Жестоко».</summary>
        Brutal = 2,
    }

    /// <summary>
    /// One row of <see cref="DifficultyTable"/>: what the enemies of one floor at one difficulty are
    /// like. Times are factors on what an enemy kind has of itself (<see cref="EnemySpec"/>); 1 is
    /// as before.
    /// </summary>
    public struct DifficultyRow
    {
        /// <summary>The enemies' skill (<see cref="SkeletonTuning.Skill"/>); below 0: as the settings and the command line say (before).</summary>
        public float Skill;
        /// <summary>Times an enemy's health.</summary>
        public float Health;
        /// <summary>Times what an enemy's blow does (<see cref="SwordArmController.StrikeBonus"/>).</summary>
        public float Damage;
        /// <summary>Times how fast an enemy swings. Wind-ups get shorter with it: see <see cref="DifficultyTable.ShortestWindUp"/>.</summary>
        public float SwingSpeed;
        /// <summary>How many enemies attack one player at once; the others go round it. 0: no such rule and none of the group's ways (before).</summary>
        public int Attackers;
        /// <summary>Seconds an enemy stands with its target in sight before it does something about it (0: before: no such rule).</summary>
        public float MostIdle;
        /// <summary>In 100: the chance of a room (from the second floor on) to have one elite.</summary>
        public int ElitePercent;
        /// <summary>In 100: the chance of a room to have a brute in it.</summary>
        public int BrutePercent;
        /// <summary>The share of the health one has lost that a new floor gives back (1: all of it, as before).</summary>
        public float FloorHeal;

        /// <summary>The group's ways (pressing, going round, leading a swing, no standing about, doorways): off for «Спокойно».</summary>
        public bool Presses => Attackers > 0;

        public override string ToString() => System.FormattableString.Invariant(
            $"skill {(Skill < 0f ? "as set" : Skill.ToString("F2"))}, health x{Health:F2}, damage x{Damage:F2}, swing x{SwingSpeed:F2}, attackers {(Attackers > 0 ? Attackers.ToString() : "any")}, elites {ElitePercent} %, brutes {BrutePercent} %, heal {FloorHeal:P0}");
    }

    /// <summary>
    /// The one table of how a run grows harder: by difficulty and by floor (0 is the first). Every
    /// number of it is here; chosen by Claude, not by Aibar (STATUS.md lists them).
    /// </summary>
    public static class DifficultyTable
    {
        public const string Option = "-phazelessDifficulty";

        /// <summary>
        /// Seconds from the start of an enemy's quickest swing to the moment its weapon can hurt, at
        /// the fastest swing speed of the table: nothing an enemy does hurts sooner than this after
        /// it can be seen coming. A test holds the table to it.
        /// </summary>
        public const float ShortestWindUp = 0.25f;

        /// <summary>The share of a row's extra damage the boss gets (its moves are its difficulty; with all of it, a fencer of 100 health lasted 15 s).</summary>
        public const float BossDamageShare = 0.4f;

        // By floor: 1, 2, 3, 4, 5 (the boss's).
        static readonly float[] NormalSkill = { 0.3f, 0.38f, 0.46f, 0.54f, 0.6f };
        static readonly float[] NormalHealth = { 1f, 1.1f, 1.2f, 1.35f, 1.5f };
        static readonly float[] NormalDamage = { 1.05f, 1.15f, 1.25f, 1.35f, 1.45f };
        static readonly float[] NormalSwing = { 1.05f, 1.1f, 1.15f, 1.2f, 1.25f };
        static readonly int[] NormalAttackers = { 2, 2, 2, 3, 3 };
        static readonly int[] NormalElites = { 0, 30, 40, 50, 60 };
        static readonly int[] NormalBrutes = { 0, 20, 25, 30, 35 };

        static readonly float[] BrutalSkill = { 0.45f, 0.55f, 0.65f, 0.75f, 0.85f };
        static readonly float[] BrutalHealth = { 1.2f, 1.35f, 1.5f, 1.7f, 1.9f };
        static readonly float[] BrutalDamage = { 1.25f, 1.35f, 1.5f, 1.65f, 1.8f };
        static readonly float[] BrutalSwing = { 1.1f, 1.15f, 1.2f, 1.25f, 1.3f };
        static readonly int[] BrutalAttackers = { 3, 3, 3, 4, 4 };
        static readonly int[] BrutalElites = { 0, 45, 60, 75, 90 };
        static readonly int[] BrutalBrutes = { 10, 25, 30, 40, 45 };

        /// <summary>The row of this difficulty for this floor (0 the first; deeper than the table: its last row).</summary>
        public static DifficultyRow Row(Difficulty difficulty, int floor)
        {
            int f = Mathf.Clamp(floor, 0, NormalSkill.Length - 1);
            switch (difficulty)
            {
                case Difficulty.Normal:
                    return new DifficultyRow
                    {
                        Skill = NormalSkill[f], Health = NormalHealth[f], Damage = NormalDamage[f], SwingSpeed = NormalSwing[f],
                        Attackers = NormalAttackers[f], MostIdle = 0.8f, ElitePercent = NormalElites[f], BrutePercent = NormalBrutes[f], FloorHeal = 1f / 3f,
                    };
                case Difficulty.Brutal:
                    return new DifficultyRow
                    {
                        Skill = BrutalSkill[f], Health = BrutalHealth[f], Damage = BrutalDamage[f], SwingSpeed = BrutalSwing[f],
                        Attackers = BrutalAttackers[f], MostIdle = 0.5f, ElitePercent = BrutalElites[f], BrutePercent = BrutalBrutes[f], FloorHeal = 0f,
                    };
                default:
                    return Calm;
            }
        }

        /// <summary>«Спокойно», on every floor: everything as it was before the table.</summary>
        public static readonly DifficultyRow Calm = new DifficultyRow { Skill = -1f, Health = 1f, Damage = 1f, SwingSpeed = 1f, Attackers = 0, MostIdle = 0f, FloorHeal = 1f };

        /// <summary>The fastest swing speed of any row: what the wind-up test holds to <see cref="ShortestWindUp"/>.</summary>
        public static float FastestSwing
        {
            get
            {
                float most = 1f;
                foreach (float s in NormalSwing) most = Mathf.Max(most, s);
                foreach (float s in BrutalSwing) most = Mathf.Max(most, s);
                return most;
            }
        }

        /// <summary>What the players see (Russian).</summary>
        public static string Title(Difficulty d) => d == Difficulty.Calm ? "Спокойно" : d == Difficulty.Brutal ? "Жестоко" : "Обычно";

        /// <summary>One line under the title in the menu (Russian).</summary>
        public static string Describe(Difficulty d) =>
            d == Difficulty.Calm ? "Враги как раньше: по одному, не растут с этажами. Новый этаж лечит полностью."
            : d == Difficulty.Brutal ? "Враги умелы с первого этажа, нападают втроём-вчетвером, элиты почти в каждой комнате. Новый этаж не лечит."
            : "Враги нападают вдвоём-втроём, заходят с боков и крепнут с каждым этажом. Новый этаж возвращает треть потерянного.";

        public static string Name(Difficulty d) => d == Difficulty.Calm ? "calm" : d == Difficulty.Brutal ? "brutal" : "normal";

        public static bool TryParse(string name, out Difficulty d)
        {
            switch (name)
            {
                case "calm": d = Difficulty.Calm; return true;
                case "normal": d = Difficulty.Normal; return true;
                case "brutal": d = Difficulty.Brutal; return true;
            }
            d = Difficulty.Normal;
            return false;
        }

        /// <summary>The command line's choice, if it makes one; <paramref name="problem"/> says what is wrong with a wrong one.</summary>
        public static Difficulty? FromCommandLine(string[] args, out string problem)
        {
            problem = null;
            int i = System.Array.IndexOf(args, Option);
            if (i < 0) return null;
            string value = i + 1 < args.Length ? args[i + 1] : "";
            if (TryParse(value, out var d)) return d;
            problem = $"{Option} wants calm, normal or brutal, not '{value}'";
            return null;
        }

        /// <summary>
        /// The difficulty of runs begun from now on, on this machine (in co-op the host's counts: a
        /// client is told it). Unless somebody sets it (the menu, a test, the host): the command
        /// line's, else «Спокойно» for the autopilot (<c>-phazelessAutopilot</c>: measurements and
        /// the smoke test stay what they were), else <see cref="Difficulty.Normal"/>. The menu sets
        /// what the settings file remembers.
        /// </summary>
        public static Difficulty Current
        {
            get
            {
                if (!s_current.HasValue)
                {
                    var args = System.Environment.GetCommandLineArgs();
                    s_current = FromCommandLine(args, out string problem)
                        ?? (System.Array.IndexOf(args, "-phazelessAutopilot") >= 0 ? Difficulty.Calm : Difficulty.Normal);
                    if (problem != null) Debug.LogError("[Phazeless] " + problem);
                }
                return s_current.Value;
            }
            set => s_current = value;
        }

        static Difficulty? s_current;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_current = null;

        /// <summary>The row in force for a floor of this machine's runs. The FreeAim combat mode is always «Спокойно».</summary>
        public static DifficultyRow Now(int floor) => CombatSettings.CurrentMode == CombatMode.Committed ? Row(Current, floor) : Calm;

        /// <summary>
        /// Makes an enemy what its row says: after it is built (<see cref="SkeletonBuilder.Build"/>),
        /// before it moves. For «Спокойно» nothing is written that was not there before.
        /// </summary>
        public static void Apply(SkeletonBrain brain, in DifficultyRow row)
        {
            if (brain == null) return;
            var health = brain.GetComponent<Health>();
            if (row.Skill >= 0f) brain.Skill = row.Skill;
            if (health != null && row.Health != 1f) health.MaxHealth *= row.Health;
            if (row.SwingSpeed != 1f && Enemies.Of(brain.Kind).SwingGrows) brain.SwingSpeed *= row.SwingSpeed;
            // The boss takes only a share of the row's extra damage: its moves are what makes it harder.
            float damage = Enemies.Of(brain.Kind).IsBoss ? 1f + (row.Damage - 1f) * BossDamageShare : row.Damage;
            if (damage != 1f && brain.TryGetComponent<SwordArmController>(out var arm)) arm.StrikeBonus = damage;
            brain.Pressure = row;
        }
    }
}
