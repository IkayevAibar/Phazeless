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
    }
}
