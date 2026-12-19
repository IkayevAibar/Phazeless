using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// One landed hit, as reported by a weapon to <see cref="Health.ApplyHit"/>.
    /// Purely informational: the physical push already happened through the collision.
    /// </summary>
    public struct HitInfo
    {
        /// <summary>Bone that was hit.</summary>
        public BodyPartId Part;
        /// <summary>World contact point.</summary>
        public Vector3 Point;
        /// <summary>Blade velocity relative to the hit bone at the contact, m/s.</summary>
        public Vector3 Velocity;
        /// <summary>Base damage before per-part multipliers.</summary>
        public float Damage;
        /// <summary>
        /// The parts of <see cref="Damage"/> in the Committed combat mode (all 0 in the FreeAim
        /// mode, and for a hit that does not say).
        /// </summary>
        public float Blunt, Cutting, Piercing;
        /// <summary>The parts that open wounds.</summary>
        public float Penetrating => Cutting + Piercing;
        /// <summary>The type most of it is.</summary>
        public DamageType Type =>
            !(Blunt > 0f || Cutting > 0f || Piercing > 0f) ? DamageType.None
            : Blunt >= Cutting && Blunt >= Piercing ? DamageType.Blunt
            : Cutting >= Piercing ? DamageType.Cutting : DamageType.Piercing;
        /// <summary>Root GameObject of the attacking character, may be null.</summary>
        public GameObject Attacker;
        /// <summary>What did it, if not the attacker's weapon (for the run's log; not sent to clients).</summary>
        public HitSource Source;
        /// <summary>What a run's card made of it (a critical blow, a smite...): shown on the number, sent to clients.</summary>
        public HitMark Mark;
    }

    /// <summary>What a run's card made of a blow (PlayerMoves.Perks). Four bits: they go over the wire beside the damage type.</summary>
    [System.Flags]
    public enum HitMark : byte
    {
        None = 0,
        /// <summary>A critical blow: twice the damage.</summary>
        Crit = 1,
        /// <summary>The first blow on an enemy still whole: more damage.</summary>
        Smite = 2,
        /// <summary>A lightning bolt's own damage.</summary>
        Lightning = 4,
        /// <summary>The share of a killing blow that went on to the next enemy.</summary>
        Cleave = 8,
    }

    /// <summary>What a hit came from: the attacker's weapon, or something it set going.</summary>
    public enum HitSource : byte
    {
        Weapon = 0,
        /// <summary>
        /// The kick and what it threw: none of these hurts since 19 December (kept for old logs and
        /// tests that check that none is dealt).
        /// </summary>
        Kick, WallSlam, BodyHit, Crate, Burst,
        /// <summary>A spike bed, floor spikes, burning floor (with whoever drove the body there as the attacker, if anybody).</summary>
        Spikes, FloorSpikes, Fire,
        /// <summary>An enemy's slam on the floor; its shove at close quarters.</summary>
        Shock, Shove,
        /// <summary>A run's cards: a lightning bolt, the share of a killing blow that went on to the next enemy.</summary>
        Lightning, Cleave,
    }

    /// <summary>A blade stopped by a weapon or a shield (<see cref="Sword.Clashed"/>): what there is to show of it.</summary>
    public struct ClashInfo
    {
        public Vector3 Point;
        /// <summary>m/s between the two.</summary>
        public float Speed;
        public bool OnShield;
        /// <summary>It was the blow that broke the guard.</summary>
        public bool BrokeGuard;
        /// <summary>A fist is in it: no steel on steel.</summary>
        public bool Bare;
        /// <summary>It met a wooden shaft, or was one (<see cref="WeaponSpec.WoodTo"/>): no sparks.</summary>
        public bool Wood;
        /// <summary>Whose weapon or shield it met (the one whose guard <see cref="BrokeGuard"/> is about); null on a co-op client.</summary>
        public Health Against;
    }
}
