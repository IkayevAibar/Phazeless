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

        /// <summary>
        /// Drive the joint so that this bone's rotation relative to its parent becomes
        /// <paramref name="targetLocalRotation"/>. Assumes joint.axis = right, secondaryAxis = up.
        /// </summary>
        public void SetTargetLocalRotation(Quaternion targetLocalRotation)
        {
            if (Joint == null) return;
            Joint.targetRotation = Quaternion.Inverse(targetLocalRotation) * StartLocalRotation;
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
