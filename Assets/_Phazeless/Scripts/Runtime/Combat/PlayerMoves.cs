using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// The numbers of the kick (the Committed combat mode). Each is a default chosen by Claude, kept
    /// here by name and listed in STATUS.md. (The dash was here until 19 December: Aibar had it taken
    /// out, as he had the run.)
    /// </summary>
    public static partial class MoveTuning
    {
        /// <summary>Seconds a press is kept when the kick cannot be made at once (a blow in flight, the last kick still going).</summary>
        public const float BufferSeconds = 0.2f;
        /// <summary>Least body strength (ActiveRagdoll.Strength) for a kick: not while staggered hard or getting up.</summary>
        public const float MinStrength = 0.5f;
    }

    /// <summary>
    /// The kick (RMB) of a character, the Committed combat mode only, and what a run's cards do in a
    /// fight (PlayerMoves.Perks.cs). Fed by <see cref="CharacterIntentDriver.Apply"/> with each
    /// intent, so the local player, a co-op client's body on the host, the autopilot and the tests
    /// all go one way; made there the first time an intent asks for a kick (or by PlayerUpgrades
    /// for the cards), so a body that never does carries none of this.
    ///
    /// A press is taken at once if it can be, else kept for <see cref="MoveTuning.BufferSeconds"/>
    /// and taken as soon as it can.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed partial class PlayerMoves : MonoBehaviour
    {
        ActiveRagdoll _ragdoll;
        Health _health;
        SwordArmController _arm;

        public ActiveRagdoll Ragdoll => _ragdoll;
        public Health Health => _health;

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            _health = GetComponent<Health>();
        }

        SwordArmController Arm => _arm != null ? _arm : (_arm = GetComponent<SwordArmController>());

        /// <summary>One frame's intent (from the driver): the press in it is taken or kept.</summary>
        public void Take(in CharacterIntent intent)
        {
            if (intent.NextStance && _health != null && !_health.IsDead && !_health.IsReplica && _health.Mode == CombatMode.Committed) TakeStance(NextStance());
            if (intent.Kick) _kickAskedAt = Time.time;
            TryPending();
        }

        void Update() => TryPending();

        void FixedUpdate()
        {
            RunLater();
            StepKick();
            TryPending();
        }

        void TryPending()
        {
            if (Time.time - _kickAskedAt <= MoveTuning.BufferSeconds && TryKick()) _kickAskedAt = float.NegativeInfinity;
        }

        /// <summary>Standing, steady, alive, in the Committed mode: may it do anything at all?</summary>
        bool Able()
        {
            if (_ragdoll == null || _ragdoll.Parts == null || _ragdoll.IsPuppet || _ragdoll.IsLimp) return false;
            if (_health == null || _health.IsDead || _health.IsReplica || _health.Mode != CombatMode.Committed) return false;
            if (_ragdoll.Strength < MoveTuning.MinStrength) return false;
            return _ragdoll.IsGrounded || _ragdoll.TimeSinceContact < 0.15f;
        }

        /// <summary>
        /// A blow of its own in the way: a swing whose blade is live, or past it (follow-through) is
        /// not called off: the press waits. One still winding up is called off, and true.
        /// </summary>
        bool OwnSwingAllows()
        {
            var arm = Arm;
            if (arm == null || arm.Swing == null || !arm.Swing.IsSwinging) return true;
            if (!arm.Swing.WindingUp) return false;
            arm.Swing.Break();
            return true;
        }
    }

    public enum MoveCueKind { Kick, KickLanded, Slam, BodyHit, CrateHit, Spikes, Fire, Burst }

    /// <summary>Something a move did that is to be heard and seen (FeedbackHub listens), on the peer that simulates it.</summary>
    public struct MoveCue
    {
        public MoveCueKind Kind;
        public Vector3 Point, Way;
        /// <summary>0..1.</summary>
        public float Strength;
        /// <summary>Who did it (may be null), and to whom.</summary>
        public Health By, On;
    }

    /// <summary>Where the moves, slams and hazards tell what happened (static: the feedback of whichever scene listens).</summary>
    public static class MoveCues
    {
        public static event System.Action<MoveCue> Happened;
        public static void Tell(in MoveCue cue) => Happened?.Invoke(cue);
    }
}
