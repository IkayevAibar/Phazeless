using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>The numbers of one piece of armour.</summary>
    [System.Serializable]
    public class ArmourStats
    {
        [Tooltip("How much of each type of damage goes through. 1: all of it. Never less than ArmourSettings.LeastThrough.")]
        [Range(0f, 1f)] public float Cutting = 1f, Piercing = 1f, Blunt = 1f;
        [Tooltip("Times the speed of walking and running.")]
        [Range(0.5f, 1f)] public float Speed = 1f;
        [Tooltip("Times how fast it finds its feet again after a blow (poise per second).")]
        [Range(0.3f, 1f)] public float Recovery = 1f;
        public ArmourStats Clone() => (ArmourStats)MemberwiseClone();
    }

    /// <summary>
    /// Armour: the one switch, what each piece stops and costs, and how often an enemy wears some.
    /// The asset is Resources/Combat/ArmourSettings; what is not set there has the value from the
    /// code. <see cref="OffOption"/> on the command line turns it off as well: nobody wears
    /// anything then and the game is what it was before there was armour. It belongs to the
    /// Committed combat mode. In co-op only the host's settings count.
    /// </summary>
    [CreateAssetMenu(menuName = "Phazeless/Armour Settings")]
    public sealed class ArmourSettings : ScriptableObject
    {
        public const string ResourcePath = "Combat/ArmourSettings";
        public const string OffOption = "-phazelessNoArmour";
        /// <summary>What the player wears in the sandbox, and the skeletons there.</summary>
        public const string PlayerOption = "-phazelessWear", SkeletonOption = "-phazelessSkeletonWears";

        [Tooltip("Off: nobody wears anything, nothing of it is found.")]
        public bool On = true;

        [Header("Pieces")]
        public ArmourStats PaddedCoat = new ArmourStats { Cutting = 0.8f, Piercing = 0.9f, Blunt = 0.7f, Speed = 0.98f, Recovery = 1f };
        public ArmourStats Mail = new ArmourStats { Cutting = 0.35f, Piercing = 0.65f, Blunt = 0.9f, Speed = 0.93f, Recovery = 0.88f };
        public ArmourStats Breastplate = new ArmourStats { Cutting = 0.25f, Piercing = 0.35f, Blunt = 0.8f, Speed = 0.9f, Recovery = 0.8f };
        public ArmourStats Helmet = new ArmourStats { Cutting = 0.35f, Piercing = 0.45f, Blunt = 0.75f, Speed = 0.99f, Recovery = 0.95f };

        [Header("All of them")]
        [Tooltip("Share of the cut and the thrust a piece stops that is felt as a blunt blow: it takes from the stamina pool and the poise.")]
        [Range(0f, 1f)] public float StoppedIsFelt = 0.3f;
        [Tooltip("At least this much of any damage goes through, whatever a piece says: nobody is immune.")]
        [Range(0.05f, 1f)] public float LeastThrough = 0.1f;

        [Header("Who wears it: in 100 skeletons, of each slot")]
        [Tooltip("On the first floor. (None in its first room with enemies.)")]
        [Range(0, 100)] public int FirstFloorPercent = 12;
        [Tooltip("More on every floor after it ...")]
        [Range(0, 100)] public int MorePerFloor = 10;
        [Tooltip("... up to this.")]
        [Range(0, 100)] public int MostPercent = 45;

        static ArmourSettings s_active;
        static Outfit? s_player, s_skeleton;

        // Domain reload may be off: every Play session reads the asset and the command line anew.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_active = null;
            s_player = s_skeleton = null;
        }

        /// <summary>The settings in use: a copy, so nothing at runtime writes into the asset.</summary>
        public static ArmourSettings Active
        {
            get
            {
                if (s_active == null)
                {
                    var asset = Resources.Load<ArmourSettings>(ResourcePath);
                    s_active = asset != null ? Instantiate(asset) : CreateInstance<ArmourSettings>();
                    s_active.hideFlags = HideFlags.DontSave;
                    s_active.Apply(System.Environment.GetCommandLineArgs());
                }
                return s_active;
            }
        }

        /// <summary>What the command line says on top.</summary>
        public void Apply(string[] args)
        {
            if (System.Array.IndexOf(args, OffOption) >= 0) On = false;
        }

        /// <summary>Is there armour in this game: switched on, and the mode that has it?</summary>
        public static bool InUse => Active.On && CombatSettings.CurrentMode == CombatMode.Committed;

        /// <summary>How many in 100 skeletons wear something on the body, and as many on the head, on this floor (from 0).</summary>
        public int PercentOn(int floor) => Mathf.Min(MostPercent, FirstFloorPercent + MorePerFloor * Mathf.Max(0, floor));

        /// <summary>The sandbox: what the command line dresses the player in, and the skeletons.</summary>
        public static Outfit SandboxPlayer
        {
            get => s_player ??= FromCommandLine(PlayerOption);
            set => s_player = value;
        }
        public static Outfit SandboxSkeleton
        {
            get => s_skeleton ??= FromCommandLine(SkeletonOption);
            set => s_skeleton = value;
        }

        static Outfit FromCommandLine(string option)
        {
            if (!TryParseCommandLine(System.Environment.GetCommandLineArgs(), option, out var outfit, out string problem) && problem != null) Debug.LogError("[Phazeless] " + problem);
            return outfit;
        }

        /// <summary>True if the option is there with an outfit it knows; otherwise <paramref name="problem"/> says what is wrong, if anything.</summary>
        public static bool TryParseCommandLine(string[] args, string option, out Outfit outfit, out string problem)
        {
            outfit = default;
            problem = null;
            int i = System.Array.IndexOf(args, option);
            if (i < 0) return false;
            string value = i + 1 < args.Length ? args[i + 1] : "";
            if (Outfit.TryParse(value, out outfit)) return true;
            problem = $"{option} wants {Names}, or a body piece and the helmet with + between, not '{value}'";
            outfit = default;
            return false;
        }

        public static string Names => string.Join(", ", System.Array.ConvertAll(Armours.All, a => a.Name.Replace(' ', '-')));
    }
}
