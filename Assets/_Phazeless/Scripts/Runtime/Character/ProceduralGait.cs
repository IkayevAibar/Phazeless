using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Writes a simple procedural walk cycle into the ActiveRagdoll's target pose.
    /// No animation clips needed: legs swing along the direction of travel relative to
    /// where the body faces, so strafing and walking backwards while facing the mouse work.
    ///
    /// Sign conventions (bones are built with identity bind pose, Unity is left-handed):
    ///  +X on a hip  = leg swings backwards,  -X = forwards
    ///  +X on a knee = shin bends backwards (normal knee bend)
    ///  -X on elbow  = forearm bends forwards
    ///  +X on chest  = lean forwards
    ///  +Z on a hip  = foot moves to the character's right
    /// </summary>
    [DefaultExecutionOrder(50)]
    [RequireComponent(typeof(ActiveRagdoll))]
    public class ProceduralGait : MonoBehaviour
    {
        [Tooltip("Metres travelled per full step cycle (left + right).")]
        public float StrideLength = 1.3f;
        public float RunSpeed = 5f;
        public float HipSwing = 32f;
        public float KneeLift = 55f;
        public float IdleKneeBend = 6f;
        public float ArmSwing = 0.7f;
        public float ChestLean = 8f;

        /// <summary>When true, the left arm's targets are left to another component (shield, grab, ...).</summary>
        public bool LeftArmOverridden { get; set; }
        /// <summary>When true, the right arm's targets are left to another component (SwordArmController).</summary>
        public bool RightArmOverridden { get; set; }

        /// <summary>Both arms at once: true only if both are overridden; setting it sets both.</summary>
        public bool ArmsOverridden
        {
            get => LeftArmOverridden && RightArmOverridden;
            set { LeftArmOverridden = value; RightArmOverridden = value; }
        }

        ActiveRagdoll _ragdoll;
        float _phase;
        float _gaitWeight;

        void Awake() => _ragdoll = GetComponent<ActiveRagdoll>();

        void FixedUpdate()
        {
            if (_ragdoll.Parts == null) return;
            float dt = Time.fixedDeltaTime;

            var vel = _ragdoll.HorizontalVelocity;
            float speed = vel.magnitude;
            var pelvisRot = Quaternion.LookRotation(Flat(_ragdoll.Pelvis.transform.forward), Vector3.up);
            var local = Quaternion.Inverse(pelvisRot) * vel;
            float fwd = speed > 0.05f ? local.z / speed : 0f;
            float side = speed > 0.05f ? local.x / speed : 0f;

            float speed01 = Mathf.Clamp01(speed / RunSpeed);
            _gaitWeight = Mathf.MoveTowards(_gaitWeight, speed > 0.2f && _ragdoll.IsGrounded ? 1f : 0f, dt * 4f);
            _phase = Mathf.Repeat(_phase + speed / Mathf.Max(0.1f, StrideLength) * Mathf.PI * 2f * dt, Mathf.PI * 2f);

            float swing = Mathf.Sin(_phase) * _gaitWeight;
            float liftL = Mathf.Max(0f, Mathf.Cos(_phase)) * _gaitWeight;
            float liftR = Mathf.Max(0f, -Mathf.Cos(_phase)) * _gaitWeight;
            float amp = HipSwing * Mathf.Lerp(0.6f, 1.2f, speed01);

            float hipLX = -swing * amp * fwd;
            float hipRX = swing * amp * fwd;
            float hipLZ = swing * amp * 0.5f * side;
            float hipRZ = -swing * amp * 0.5f * side;
            float kneeL = IdleKneeBend + liftL * KneeLift * Mathf.Lerp(0.6f, 1.2f, speed01);
            float kneeR = IdleKneeBend + liftR * KneeLift * Mathf.Lerp(0.6f, 1.2f, speed01);
            float hipBend = IdleKneeBend * 0.5f; // knees bent -> hips slightly flexed

            _ragdoll.SetTargetPose(BodyPartId.ThighL, Quaternion.Euler(hipLX - hipBend, 0f, hipLZ));
            _ragdoll.SetTargetPose(BodyPartId.ThighR, Quaternion.Euler(hipRX - hipBend, 0f, hipRZ));
            _ragdoll.SetTargetPose(BodyPartId.ShinL, Quaternion.Euler(kneeL, 0f, 0f));
            _ragdoll.SetTargetPose(BodyPartId.ShinR, Quaternion.Euler(kneeR, 0f, 0f));
            // Keep feet roughly level with the ground.
            _ragdoll.SetTargetPose(BodyPartId.FootL, Quaternion.Euler(-(hipLX - hipBend + kneeL) * 0.8f, 0f, 0f));
            _ragdoll.SetTargetPose(BodyPartId.FootR, Quaternion.Euler(-(hipRX - hipBend + kneeR) * 0.8f, 0f, 0f));

            float lean = ChestLean * speed01 * Mathf.Max(0f, fwd);
            float twist = swing * 6f * speed01;
            _ragdoll.SetTargetPose(BodyPartId.Chest, Quaternion.Euler(lean, twist, 0f));
            _ragdoll.SetTargetPose(BodyPartId.Head, Quaternion.Euler(-lean, -twist, 0f));

            // Arms swing opposite to the legs. Each arm can be taken over separately.
            float elbow = -15f - 20f * speed01;
            if (!LeftArmOverridden)
            {
                _ragdoll.SetTargetPose(BodyPartId.UpperArmL, Quaternion.Euler(hipRX * ArmSwing, 0f, -8f));
                _ragdoll.SetTargetPose(BodyPartId.LowerArmL, Quaternion.Euler(elbow, 0f, 0f));
            }
            if (!RightArmOverridden)
            {
                _ragdoll.SetTargetPose(BodyPartId.UpperArmR, Quaternion.Euler(hipLX * ArmSwing, 0f, 8f));
                _ragdoll.SetTargetPose(BodyPartId.LowerArmR, Quaternion.Euler(elbow, 0f, 0f));
            }
        }

        static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-4f ? v.normalized : Vector3.forward;
        }
    }
}
