using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// A run's upgrades on one player's body: the one place where they touch the fight. The body
    /// is made anew on every floor (and when hosting begins, and after a fall out of the dungeon),
    /// so the upgrades are kept per player by <see cref="RunRewards"/> and laid on every new body
    /// with <see cref="Apply"/>. Each upgrade is computed from what the body was made with
    /// (<see cref="Base"/>, read the first time), never from what it is now, so applying the same
    /// set twice changes nothing; the base numbers of weapons, armour and enemies are not touched
    /// (what changes is this body's own copies and its arm's factors, all 1 without upgrades). A body
    /// that never had an upgrade gets no component at all: a fight without upgrades is the fight
    /// as it always was.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PlayerUpgrades : MonoBehaviour
    {
        /// <summary>What the body was made with, before any upgrade.</summary>
        public struct Numbers
        {
            public float MaxHealth, SwingSpeed, WalkSpeed, RunSpeed;
            public float LossPerBlunt, LossPerPenetrating, PoiseRegen;
            public float CooldownSeconds, CooldownPerRecovery;
            public DamageResistance Takes;
        }

        public Numbers Base { get; private set; }
        public Health Health { get; private set; }
        public SwordArmController Arm { get; private set; }
        public CharacterIntentDriver Driver { get; private set; }
        /// <summary>The kick and the cards' perks of this body (made for it, the Committed mode only acts on it): the cards that change the fight write here.</summary>
        public PlayerMoves Moves { get; private set; }
        /// <summary>Health given back for each enemy this player kills (RunRewards does it).</summary>
        public float HealPerKill { get; set; }
        /// <summary>How fast it raises a friend (RunRules asks).</summary>
        public float RaiseRate { get; set; } = 1f;
        /// <summary>What is applied now.</summary>
        public UpgradeSet Applied { get; } = new UpgradeSet();

        bool _read;

        void ReadBase()
        {
            if (_read) return;
            _read = true;
            Health = GetComponent<Health>();
            Arm = GetComponent<SwordArmController>();
            Driver = GetComponent<CharacterIntentDriver>();
            Moves = GetComponent<PlayerMoves>();
            if (Moves == null) Moves = gameObject.AddComponent<PlayerMoves>(); // harmless outside the Committed mode: it never acts there
            var b = new Numbers
            {
                MaxHealth = Health.MaxHealth,
                SwingSpeed = Arm != null ? Arm.SwingSpeed : 1f,
                WalkSpeed = Driver != null ? Driver.WalkSpeed : 0f,
                RunSpeed = Driver != null ? Driver.RunSpeed : 0f,
                LossPerBlunt = Health.PoiseRules.LossPerBlunt,
                LossPerPenetrating = Health.PoiseRules.LossPerPenetrating,
                PoiseRegen = Health.PoiseRules.RegenPerSecond,
                CooldownSeconds = Arm != null ? Arm.SwingRules.CooldownSeconds : 0f,
                CooldownPerRecovery = Arm != null ? Arm.SwingRules.CooldownPerRecovery : 0f,
                Takes = Health.Takes.Clone(),
            };
            Base = b;
        }

        /// <summary>Everything back as the body was made.</summary>
        void Restore()
        {
            var b = Base;
            Health.MaxHealth = b.MaxHealth;
            Health.PoiseRules.LossPerBlunt = b.LossPerBlunt;
            Health.PoiseRules.LossPerPenetrating = b.LossPerPenetrating;
            Health.PoiseRules.RegenPerSecond = b.PoiseRegen;
            Health.Takes.Blunt = b.Takes.Blunt;
            Health.Takes.Cutting = b.Takes.Cutting;
            Health.Takes.Piercing = b.Takes.Piercing;
            if (Arm != null)
            {
                Arm.SwingSpeed = b.SwingSpeed;
                Arm.StrikeBonus = 1f;
                Arm.GuardBreakBonus = 1f;
                Arm.GuardWearFactor = 1f;
                Arm.SwingRules.CooldownSeconds = b.CooldownSeconds;
                Arm.SwingRules.CooldownPerRecovery = b.CooldownPerRecovery;
            }
            if (Driver != null)
            {
                Driver.WalkSpeed = b.WalkSpeed;
                Driver.RunSpeed = b.RunSpeed;
            }
            HealPerKill = 0f;
            RaiseRate = 1f;
            if (Moves != null)
            {
                Moves.Perks = default;
                Moves.Paths = default;
                Moves.StanceTaken = null;
            }
        }

        /// <summary>
        /// Lay these upgrades on this body (a player's: it has <see cref="Health"/>). Returns its
        /// component, or null if there was none to make: no upgrades on a body that never had any
        /// writes nothing.
        /// </summary>
        public static PlayerUpgrades Apply(GameObject body, UpgradeSet set)
        {
            if (body == null || !body.TryGetComponent<Health>(out _)) return null;
            var u = body.GetComponent<PlayerUpgrades>();
            if (u == null)
            {
                if (set == null || set.IsEmpty) return null;
                u = body.AddComponent<PlayerUpgrades>();
            }
            u.ReadBase();
            u.Restore();
            u.Applied.Clear();
            if (set == null) return u;
            u.Applied.CopyFrom(set);
            foreach (var (spec, n) in set.Taken())
                spec.Apply?.Invoke(u, spec.Per * Mathf.Min(n, spec.Max));
            // The stance it fought in (kept in the run's set, so the next floor's body takes it up too).
            if (u.Moves != null)
            {
                if (u.Arm != null && !u.Moves.Paths.Has(u.Arm.Stance)) u.Arm.Stance = Stance.Normal;
                if (u.Moves.Paths.Has(set.Stance)) u.Moves.TakeStance(set.Stance, quiet: true);
                u.Moves.StanceTaken = s => set.Stance = s;
            }
            return u;
        }

        /// <summary>The upgrades on this body, if any (null: none ever).</summary>
        public static PlayerUpgrades Of(Component body) => body != null && body.TryGetComponent<PlayerUpgrades>(out var u) ? u : null;
    }
}
