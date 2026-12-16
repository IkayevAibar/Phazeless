using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>What a character holds: a weapon in the right hand, perhaps a shield on the left arm. The numbers go over the wire.</summary>
    public enum Loadout : byte
    {
        Sword = 0,
        SwordShield = 1,
        Mace = 2,
        MaceShield = 3,
    }

    /// <summary>What can lie on the floor and be picked up. The numbers go over the wire.</summary>
    public enum ItemKind : byte
    {
        Sword = 0,
        Mace = 1,
        Shield = 2,
    }

    /// <summary>
    /// Everything there is to know about a <see cref="Loadout"/> without a body.
    ///
    /// The mace and the shield belong to <see cref="CombatMode.Committed"/>: the FreeAim mode has
    /// the sword only (<see cref="InMode"/>). Whoever simulates a character decides that, so in
    /// co-op it is the host; a client builds what it is told.
    /// </summary>
    public static class Loadouts
    {
        public const int Count = 4;
        /// <summary>The player's choice from the start: <see cref="CommandLineOption"/> sword | sword+shield | mace | mace+shield.</summary>
        public const string CommandLineOption = "-phazelessLoadout";
        public const string Names = "sword, sword+shield, mace, mace+shield";

        static Loadout? s_choice;

        // Domain reload may be off: every Play session reads the command line anew.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_choice = null;
            Presses = 0;
        }

        /// <summary>How many times a loadout was chosen with a key: choosing the same one again is a choice too.</summary>
        public static int Presses { get; private set; }

        /// <summary>A key was pressed for this loadout.</summary>
        public static void Choose(Loadout loadout)
        {
            Choice = loadout;
            unchecked { Presses++; }
        }

        /// <summary>What the person at this machine wants to hold: the command line's, then whatever key was pressed last.</summary>
        public static Loadout Choice
        {
            get
            {
                if (!s_choice.HasValue)
                {
                    s_choice = TryParseCommandLine(System.Environment.GetCommandLineArgs(), out var loadout, out string problem) ? loadout : Loadout.Sword;
                    if (problem != null) Debug.LogError("[Phazeless] " + problem);
                }
                return s_choice.Value;
            }
            set => s_choice = value;
        }

        public static bool HasShield(this Loadout loadout) => loadout == Loadout.SwordShield || loadout == Loadout.MaceShield;
        public static bool HasMace(this Loadout loadout) => loadout == Loadout.Mace || loadout == Loadout.MaceShield;
        public static Loadout Of(bool mace, bool shield) => mace ? (shield ? Loadout.MaceShield : Loadout.Mace) : shield ? Loadout.SwordShield : Loadout.Sword;
        /// <summary>The weapon in the right hand.</summary>
        public static ItemKind Weapon(this Loadout loadout) => loadout.HasMace() ? ItemKind.Mace : ItemKind.Sword;
        /// <summary>The same with this taken up: a shield is added, a weapon takes the place of the one held.</summary>
        public static Loadout With(this Loadout loadout, ItemKind item) =>
            item == ItemKind.Shield ? Of(loadout.HasMace(), true) : Of(item == ItemKind.Mace, loadout.HasShield());
        public static Loadout WithoutShield(this Loadout loadout) => Of(loadout.HasMace(), false);
        public static bool IsKnownItem(byte value) => value <= (byte)ItemKind.Shield;
        public static string Name(this ItemKind item) => item == ItemKind.Shield ? "shield" : item == ItemKind.Mace ? "mace" : "sword";
        public static bool IsKnown(byte value) => value < Count;

        /// <summary>What a character that asks for this gets in this combat mode.</summary>
        public static Loadout InMode(Loadout loadout, CombatMode mode) => mode == CombatMode.Committed ? loadout : Loadout.Sword;

        public static string Name(this Loadout loadout)
        {
            switch (loadout)
            {
                case Loadout.SwordShield: return "sword+shield";
                case Loadout.Mace: return "mace";
                case Loadout.MaceShield: return "mace+shield";
                default: return "sword";
            }
        }

        public static bool TryParse(string name, out Loadout loadout)
        {
            for (byte i = 0; i < Count; i++)
            {
                loadout = (Loadout)i;
                if (loadout.Name() == name) return true;
            }
            loadout = Loadout.Sword;
            return false;
        }

        /// <summary>
        /// The loadout that goes with a seed, each as likely as the others. A function of the seed
        /// alone: it takes nothing from anybody's sequence of random numbers.
        /// </summary>
        public static Loadout FromSeed(int seed)
        {
            unchecked
            {
                uint h = (uint)seed * 2654435761u;
                h = (h ^ (h >> 15)) * 2246822519u;
                h = (h ^ (h >> 13)) * 3266489917u;
                return (Loadout)((h ^ (h >> 16)) % Count);
            }
        }

        /// <summary>True if the option is there with a loadout it knows; otherwise <paramref name="problem"/> says what is wrong, if anything.</summary>
        public static bool TryParseCommandLine(string[] args, out Loadout loadout, out string problem)
        {
            loadout = Loadout.Sword;
            problem = null;
            int i = System.Array.IndexOf(args, CommandLineOption);
            if (i < 0) return false;
            string value = i + 1 < args.Length ? args[i + 1] : "";
            if (TryParse(value, out loadout)) return true;
            problem = $"{CommandLineOption} wants one of {Names}, not '{value}'";
            return false;
        }
    }
}
