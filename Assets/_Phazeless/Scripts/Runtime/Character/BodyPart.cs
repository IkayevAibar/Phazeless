using UnityEngine;

namespace Phazeless.Character
{
    public enum BodyPartId
    {
        Pelvis,
        Chest,
        Head,
        UpperArmL,
        LowerArmL,
        UpperArmR,
        LowerArmR,
        ThighL,
        ShinL,
        FootL,
        ThighR,
        ShinR,
        FootR,
    }

    /// <summary>
    /// One physical bone of the active ragdoll: a Rigidbody, its collider(s) and the
    /// ConfigurableJoint that connects it to its parent bone (null for the pelvis).
    ///
    /// Every bone is built with identity rotation in the bind pose, so a "target local
    /// rotation" of Quaternion.identity means "stand in the bind pose".
    /// </summary>
    [DisallowMultipleComponent]
    public class BodyPart : MonoBehaviour
    {
        public BodyPartId Id;
        public Rigidbody Body;
        public ConfigurableJoint Joint;
        public BodyPart Parent;

        [Tooltip("Slerp drive spring at full strength.")]
        public float BaseSpring = 1000f;
        [Tooltip("Slerp drive damper at full strength.")]
        public float BaseDamper = 50f;

        /// <summary>Rotation of this bone relative to its parent bone at build time.</summary>
        public Quaternion StartLocalRotation = Quaternion.identity;

        /// <summary>Health hook for later steps (damage per limb, Exanima style).</summary>
        public float DamageMultiplier = 1f;

        /// <summary>The body this bone belongs to; set by ActiveRagdoll.Awake.</summary>
        [System.NonSerialized] public ActiveRagdoll Owner;

        // Everything this bone touches is passed on: the body is "resting on something" while
        // one of its bones is pressed on from below (see ActiveRagdoll.IsGrounded).
        void OnCollisionEnter(Collision collision)
        {
            if (Owner == null) return;
            Owner.ReportContact(collision);
            Owner.ReportCollisionEnter(this, collision);
        }

        void OnCollisionStay(Collision collision)
        {
            if (Owner != null) Owner.ReportContact(collision);
        }

        /// <summary>
        /// Drive the joint so that this bone's rotation relative to its parent becomes
        /// <paramref name="targetLocalRotation"/>. Assumes joint.axis = right, secondaryAxis = up.
        /// </summary>
        public void SetTargetLocalRotation(Quaternion targetLocalRotation)
        {
            if (Joint == null) return;
            Joint.targetRotation = Quaternion.Inverse(targetLocalRotation) * StartLocalRotation;
        }

        Vector3 _stepVelocity, _stepAngularVelocity, _stepCenterOfMass;
        float _stepTime = float.NegativeInfinity;

        /// <summary>
        /// Remember the body's velocity as it is before this physics step is simulated.
        /// Called by ActiveRagdoll every FixedUpdate so that collision callbacks (which run
        /// after the solver has already changed the velocities) can ask how fast the bone
        /// was moving when it was hit.
        /// </summary>
        public void SnapshotVelocity()
        {
            _stepVelocity = Body.linearVelocity;
            _stepAngularVelocity = Body.angularVelocity;
            _stepCenterOfMass = Body.worldCenterOfMass;
            _stepTime = Time.fixedTime;
        }

        /// <summary>
        /// Velocity of a world point on this bone before the current physics step was solved.
        /// Falls back to the live velocity if no snapshot was taken this step.
        /// </summary>
        public Vector3 PointVelocityBeforeStep(Vector3 worldPoint)
        {
            if (Time.fixedTime - _stepTime > Time.fixedDeltaTime * 1.5f) return Body.GetPointVelocity(worldPoint);
            return _stepVelocity + Vector3.Cross(_stepAngularVelocity, worldPoint - _stepCenterOfMass);
        }

        public void SetStrength(float strength01)
        {
            if (Joint == null) return;
            var drive = Joint.slerpDrive;
            drive.positionSpring = BaseSpring * strength01;
            // Keep a little damping even when limp so the body does not flail like jelly.
            drive.positionDamper = Mathf.Lerp(BaseDamper * 0.08f, BaseDamper, strength01);
            drive.maximumForce = float.MaxValue;
            Joint.slerpDrive = drive;
        }
    }
}
