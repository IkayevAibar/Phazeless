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
        /// The two parts of <see cref="Damage"/> in the Committed combat mode (both 0 in the
        /// FreeAim mode, and for a hit that does not say).
        /// </summary>
        public float Blunt, Penetrating;
        /// <summary>Root GameObject of the attacking character, may be null.</summary>
        public GameObject Attacker;
    }
}
