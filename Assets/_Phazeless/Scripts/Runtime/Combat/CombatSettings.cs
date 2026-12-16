using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// The one switch between the two combat models, and the numbers of the second one. The asset
    /// is Resources/Combat/CombatSettings; what is not set there has the value from the code.
    ///
    /// The command line wins over the asset: <see cref="CommandLineOption"/> free | committed. It
    /// is read here, once, so it holds in every scene of a build.
    ///
    /// A character takes the mode, and its own copy of the numbers, when its components awake. In
    /// co-op only the host's characters are simulated, so the host's mode is the session's.
    /// </summary>
    [CreateAssetMenu(menuName = "Phazeless/Combat Settings")]
    public sealed class CombatSettings : ScriptableObject
    {
        public const string ResourcePath = "Combat/CombatSettings";
        public const string CommandLineOption = "-phazelessCombat";

        [Tooltip("Committed: swings, automatic parry, poise, two health pools. FreeAim: the mouse carries the blade, as before.")]
        public CombatMode Mode = CombatMode.Committed;
        public WeaponStats Sword = new WeaponStats();
        public WeaponStats Mace = WeaponStats.NewMace();
        public ShieldTuning Shield = new ShieldTuning();
        public DamageTuning Damage = new DamageTuning();
        public PoiseTuning Poise = new PoiseTuning();
        public GuardTuning Guard = new GuardTuning();
        public SwingTuning Swings = new SwingTuning();
        [Tooltip("What a player, and a skeleton, take of each type of damage.")]
        public DamageResistance PlayerTakes = new DamageResistance();
        public DamageResistance SkeletonTakes = DamageResistance.NewBones();
        public AI.SkeletonTuning Skeletons = new AI.SkeletonTuning();

        static CombatSettings s_active;
        static CombatMode? s_mode;

        // Domain reload may be off: every Play session reads the asset and the command line anew.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_active = null;
            s_mode = null;
        }

        /// <summary>The settings in use: a copy, so nothing at runtime writes into the asset.</summary>
        public static CombatSettings Active
        {
            get
            {
                if (s_active == null)
                {
                    var asset = Resources.Load<CombatSettings>(ResourcePath);
                    s_active = asset != null ? Instantiate(asset) : CreateInstance<CombatSettings>();
                    s_active.hideFlags = HideFlags.DontSave;
                }
                return s_active;
            }
        }

        /// <summary>The mode characters made from now on get. Those that exist keep theirs.</summary>
        public static CombatMode CurrentMode
        {
            get
            {
                if (!s_mode.HasValue)
                {
                    s_mode = TryParseCommandLine(System.Environment.GetCommandLineArgs(), out var mode, out string problem) ? mode : Active.Mode;
                    if (problem != null) Debug.LogError("[Phazeless] " + problem);
                    if (!Application.isEditor) Debug.Log($"[Phazeless] combat mode: {s_mode}");
                }
                return s_mode.Value;
            }
            set => s_mode = value;
        }

        /// <summary>True if the option is there with a mode it knows; otherwise <paramref name="problem"/> says what is wrong, if anything.</summary>
        public static bool TryParseCommandLine(string[] args, out CombatMode mode, out string problem)
        {
            mode = default;
            problem = null;
            int i = System.Array.IndexOf(args, CommandLineOption);
            if (i < 0) return false;
            string value = i + 1 < args.Length ? args[i + 1] : "";
            switch (value)
            {
                case "free": mode = CombatMode.FreeAim; return true;
                case "committed": mode = CombatMode.Committed; return true;
            }
            problem = $"{CommandLineOption} wants free or committed, not '{value}'";
            return false;
        }
    }
}
