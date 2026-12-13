using UnityEngine;

namespace Phazeless.Core
{
    /// <summary>What a Rigidbody was like before <see cref="RigidbodyPuppet.Enter"/>, for <see cref="RigidbodyPuppet.Exit"/>.</summary>
    public struct RigidbodyPuppetState
    {
        /// <summary>False for a default value: the body was never made a puppet.</summary>
        public bool Valid;
        public bool WasKinematic;
        public bool DetectedCollisions;
        public RigidbodyInterpolation Interpolation;
    }

    /// <summary>
    /// A puppet is a Rigidbody that is shown but not simulated: kinematic, with collision
    /// detection off, placed by whoever knows where it should be (a network client showing the
    /// host's simulation, a cutscene). It pushes nothing, is pushed by nothing and raises no
    /// collision callbacks; its colliders stay in place for when it is released again.
    /// </summary>
    public static class RigidbodyPuppet
    {
        public static RigidbodyPuppetState Enter(Rigidbody body)
        {
            var state = new RigidbodyPuppetState
            {
                Valid = true,
                WasKinematic = body.isKinematic,
                DetectedCollisions = body.detectCollisions,
                Interpolation = body.interpolation,
            };
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
            body.isKinematic = true;
            body.detectCollisions = false;
            // The pose is written every rendered frame; physics interpolation would fight it.
            body.interpolation = RigidbodyInterpolation.None;
            return state;
        }

        /// <summary>Give the body back to the simulation, at rest where it is now.</summary>
        public static void Exit(Rigidbody body, in RigidbodyPuppetState state)
        {
            if (!state.Valid || body == null) return;
            body.detectCollisions = state.DetectedCollisions;
            body.isKinematic = state.WasKinematic;
            body.interpolation = state.Interpolation;
            if (!state.WasKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.WakeUp();
            }
        }

        /// <summary>
        /// Place a puppet. Both the Transform (what is rendered) and the Rigidbody pose (what
        /// code reads as Body.position, and what physics would otherwise only pick up at its next
        /// step) are written, so the two never disagree.
        /// </summary>
        public static void Pose(Rigidbody body, Vector3 position, Quaternion rotation)
        {
            body.transform.SetPositionAndRotation(position, rotation);
            body.position = position;
            body.rotation = rotation;
        }
    }
}
