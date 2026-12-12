using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// What a wielder wants its sword arm to do. Plain data so that the local player
    /// (PlayerController), AI (step 4), the network host replaying a client's input (step 3)
    /// and PlayMode tests all drive <see cref="SwordArmController"/> the same way.
    /// </summary>
    public struct SwordArmInput
    {
        /// <summary>Held: leave the guard and let <see cref="AimDelta"/> move the blade (LMB).</summary>
        public bool Attack;

        /// <summary>Held: block pose, blade across the body. Wins over <see cref="Attack"/> (RMB).</summary>
        public bool Block;

        /// <summary>
        /// How far to move the aim since the previous Submit, in aim units: the aim square is
        /// [-1, 1] on both axes, x = towards the wielder's right, y = up. Only used while attacking.
        /// Deltas from several Submit calls add up until the next physics step consumes them,
        /// so the swing does not depend on the caller's frame rate.
        /// </summary>
        public Vector2 AimDelta;
    }
}
