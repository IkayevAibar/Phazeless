using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// What a character wants to do this frame, with everything that needs the local camera
    /// (camera-relative WASD, the cursor ray, screen-space mouse movement) already resolved to
    /// world space by whoever captured it. Plain data, no Unity object references, so the same
    /// value can be applied locally, replayed by the network host for a client (step 3) or
    /// produced by AI (step 4). Applied by <see cref="CharacterIntentDriver.Apply"/>.
    /// </summary>
    public struct CharacterIntent
    {
        /// <summary>
        /// Where to walk on the ground, in world space: direction times magnitude 0..1
        /// (x = world X, y = world Z). Multiplied by WalkSpeed or RunSpeed.
        /// </summary>
        public Vector2 Move;

        /// <summary>Run instead of walk (Shift).</summary>
        public bool Run;

        /// <summary>
        /// True when <see cref="AimPoint"/> is valid. False when the cursor ray missed the ground
        /// plane; the facing is then left as it is.
        /// </summary>
        public bool HasAim;

        /// <summary>World point on the ground plane the character should face (the cursor).</summary>
        public Vector3 AimPoint;

        /// <summary>Held: attack, the sword follows <see cref="SwingDelta"/> (LMB).</summary>
        public bool Attack;

        /// <summary>Held: block. Wins over <see cref="Attack"/> (RMB).</summary>
        public bool Block;

        /// <summary>
        /// Sword aim movement since the previous intent, in aim units (the aim square is 2 units
        /// wide). How to read it depends on <see cref="SwingIsWorld"/>. Only used while attacking.
        /// </summary>
        public Vector2 SwingDelta;

        /// <summary>
        /// True: <see cref="SwingDelta"/> is laid on the ground as the camera sees it (x = world X,
        /// y = world Z); the applier reads it in the character's own right/forward using the
        /// character's facing at the moment of applying. False: <see cref="SwingDelta"/> is
        /// already in the character's aim axes (x = right, y = up/forward) and is passed through.
        /// </summary>
        public bool SwingIsWorld;

        /// <summary>
        /// Held with <see cref="Attack"/>, in the Committed combat mode: thrust instead of cutting
        /// (the modifier key).
        /// </summary>
        public bool Thrust;

        /// <summary>
        /// Held with <see cref="Attack"/>, in the Committed combat mode: this press is the second of
        /// a double-click, a heavy swing. Held state like the buttons, so that no lost packet and
        /// no merging of frames can lose it.
        /// </summary>
        public bool Heavy;

        /// <summary>
        /// Held: raise a friend who is down (co-op dungeon, V). Held state like Attack: the host
        /// counts how long it has been held next to whom.
        /// </summary>
        public bool Raise;

        /// <summary>One-shot debug command: go limp / get up (R).</summary>
        public bool ToggleLimp;

        /// <summary>One-shot debug command: shove yourself in a random direction (F).</summary>
        public bool Shove;

        /// <summary>
        /// One-shot, the Committed combat mode: a dash the way <see cref="Move"/> points, backwards
        /// if it points nowhere (Space). See <see cref="Phazeless.Combat.PlayerMoves"/>.
        /// </summary>
        public bool Dash;

        /// <summary>One-shot, the Committed combat mode: a kick forward (RMB pressed).</summary>
        public bool Kick;
    }
}
