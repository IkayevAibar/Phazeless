using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// What a character holds, in a byte: twice the weapon (its <see cref="ItemKind"/>) and one more
    /// for a shield on the left arm. Which of them exist is in <see cref="Loadouts.All"/>; the
    /// names here are for convenience. The numbers go over the wire.
    /// </summary>
    public enum Loadout : byte
    {
        Sword = 0,
        SwordShield = 1,
        Mace = 2,
        MaceShield = 3,
        Dagger = 4,
        DaggerShield = 5,
        Spear = 6,
        Greatsword = 8,
        Halberd = 10,
        Axe = 12,
        AxeShield = 13,
        Fists = 14,
        FistsShield = 15,
    }

    /// <summary>
    /// Everything there is to know about a <see cref="Loadout"/> without a body.
    ///
    /// All but the sword belong to <see cref="CombatMode.Committed"/>: the FreeAim mode has
    /// the sword only (<see cref="InMode"/>). Whoever simulates a character decides that, so in
    /// co-op it is the host; a client builds what it is told.
    /// </summary>
    public static class Loadouts
    {
        /// <summary>The player's choice from the start: <see cref="CommandLineOption"/> and one of <see cref="Names"/>.</summary>
        public const string CommandLineOption = "-phazelessLoadout";
        const string AndShield = "+shield";

        /// <summary>Every one to choose from: each weapon, and each one-handed one with a shield. (Bare hands are not a choice, but see <see cref="With"/>.)</summary>
        public static readonly Loadout[] All = MakeAll();
        public static readonly string Names = string.Join(", ", System.Array.ConvertAll(All, l => l.Name()));
        /// <summary>What the number keys take in hand, from 1 on; the tenth is the 0 key.</summary>
        public static readonly Loadout[] Keys = { Loadout.Sword, Loadout.SwordShield, Loadout.Mace, Loadout.MaceShield, Loadout.Dagger, Loadout.Spear, Loadout.Greatsword, Loadout.Halberd, Loadout.Axe, Loadout.AxeShield };

        static Loadout[] MakeAll()
        {
            var all = new System.Collections.Generic.List<Loadout>();
            foreach (var w in Weapons.All)
            {
                if (w.Nothing) continue;
                all.Add(Of(w.Kind, false));
                if (w.TwoHanded == null) all.Add(Of(w.Kind, true));
            }
            return all.ToArray();
        }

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

        public static bool HasShield(this Loadout loadout) => ((byte)loadout & 1) != 0;
        public static Loadout Of(ItemKind weapon, bool shield) => (Loadout)((byte)weapon * 2 + (shield ? 1 : 0));
        /// <summary>The weapon in the right hand.</summary>
        public static ItemKind Weapon(this Loadout loadout) => (ItemKind)((byte)loadout >> 1);
        public static bool IsTwoHanded(this Loadout loadout) => Weapons.Of(loadout.Weapon()).TwoHanded != null;
        /// <summary>
        /// The same with this taken up: a shield is added, a weapon takes the place of the one held.
        /// A two-handed weapon leaves no arm for a shield: taking one up, the shield goes; taking
        /// up a shield, the weapon goes, and the right hand is empty (<see cref="ItemKind.Fists"/>).
        /// What goes lies on the floor afterwards (<see cref="LeftOver"/>).
        /// </summary>
        public static Loadout With(this Loadout loadout, ItemKind item) =>
            Armours.IsArmour(item) ? loadout // not for the hands
            : item == ItemKind.Shield ? Of(loadout.IsTwoHanded() ? ItemKind.Fists : loadout.Weapon(), true)
            : Of(item, loadout.HasShield() && Weapons.Of(item).TwoHanded == null);

        /// <summary>Going over from one to the other: does this one's weapon, its shield, have to be put somewhere?</summary>
        public static void LeftOver(Loadout from, Loadout to, out bool weapon, out bool shield)
        {
            weapon = from.Weapon() != to.Weapon() && !Weapons.Of(from.Weapon()).Nothing;
            shield = from.HasShield() && !to.HasShield();
        }
        public static Loadout WithoutShield(this Loadout loadout) => Of(loadout.Weapon(), false);
        public static bool IsKnownItem(byte value) => (ItemKind)value == ItemKind.Shield || Armours.IsArmour((ItemKind)value) || (Weapons.IsWeapon((ItemKind)value) && !Weapons.Of((ItemKind)value).Nothing);
        public static string Name(this ItemKind item) => item == ItemKind.Shield ? "shield" : Armours.Of(item)?.Name ?? Weapons.Of(item).Name;
        /// <summary>In one word, for the log.</summary>
        public static string LogName(this ItemKind item) => item.Name().Replace(' ', '-');
        public static bool IsKnown(byte value) => System.Array.IndexOf(All, (Loadout)value) >= 0;

        /// <summary>What a character that asks for this gets in this combat mode.</summary>
        public static Loadout InMode(Loadout loadout, CombatMode mode) => mode == CombatMode.Committed ? loadout : Loadout.Sword;

        public static string Name(this Loadout loadout) => loadout.Weapon().Name() + (loadout.HasShield() ? AndShield : "");

        public static bool TryParse(string name, out Loadout loadout)
        {
            foreach (var l in All)
            {
                loadout = l;
                if (loadout.Name() == name) return true;
            }
            loadout = Loadout.Sword;
            return false;
        }

        /// <summary>
        /// The one of these that goes with a seed, each as likely as the others. A function of the
        /// seed alone: it takes nothing from anybody's sequence of random numbers.
        /// </summary>
        public static Loadout FromSeed(int seed, Loadout[] from)
        {
            unchecked
            {
                uint h = (uint)seed * 2654435761u;
                h = (h ^ (h >> 15)) * 2246822519u;
                h = (h ^ (h >> 13)) * 3266489917u;
                return from[(h ^ (h >> 16)) % (uint)from.Length];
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
