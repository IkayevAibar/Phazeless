using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Writes a procedural walk cycle into the ActiveRagdoll's target pose. No animation
    /// clips: each foot follows a path relative to its hip and the hip and knee targets come
    /// from two-bone IK, so strafing and walking backwards while facing the mouse work.
    ///
    /// The legs do not hold the body up (ActiveRagdoll's support force does). Their job is
    /// to reach the ground under the hips:
    ///  - Standing, each ankle is asked to be straight below its hip at the height the
    ///    support force holds the pelvis at, plus FootPress. The legs are far stiffer than
    ///    the support spring, so FootPress (millimetres) is what decides how much weight
    ///    rests on the feet. Legs that are a centimetre too long carry the body like stilts;
    ///    that was the cause of the slow topple and of the turn that stalled.
    ///  - If the pelvis is lower than StandHeight (stagger, landing, getting up) the legs
    ///    fold with it instead of propping it up.
    ///  - Walking, a foot on the ground moves backwards under the hip at the speed the body
    ///    moves forwards, so it stands still on the ground instead of being dragged; then it
    ///    is lifted and swung to the front. Where the path is further than the leg can reach
    ///    the leg stays almost straight and the foot leaves the ground a little early.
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
        [Header("Steps")]
        [Tooltip("Metres travelled per full step cycle (left + right) at a crawl.")]
        public float StrideLength = 1.1f;
        [Tooltip("Metres per full step cycle at RunSpeed. In between, the stride grows with speed.")]
        public float RunStrideLength = 2.0f;
        public float RunSpeed = 5f;
        [Tooltip("Metres the swinging foot is lifted at a walk; 1.6x this at RunSpeed.")]
        public float StepHeight = 0.10f;
        [Tooltip("Sideways steps are this fraction of forward ones, so the legs do not cross far when strafing.")]
        [Range(0f, 1f)] public float SideStepScale = 0.6f;
        [Tooltip("Metres per radian: turning on the spot counts as moving this fast per rad/s of turn, so the feet step " +
                 "instead of being twisted on the ground. 0 = feet stay down while turning.")]
        public float TurnStepRadius = 0.25f;

        [Header("Legs")]
        [Tooltip("Metres the feet are asked to reach below the ground. Decides how much weight rests on the feet: " +
                 "roughly 2% of body weight per millimetre with the default support spring. 0 = feet only touch.")]
        public float FootPress = 0.003f;
        [Tooltip("Metres the pelvis is lowered at RunSpeed (half of it at a walk) so the legs can reach a longer step.")]
        public float StrideCrouch = 0.03f;
        [Tooltip("Longest the leg may be asked to stretch, as a fraction of its full length. A fully straight leg " +
                 "has no way to give.")]
        [Range(0.9f, 1f)] public float MaxLegStretch = 0.985f;

        [Header("Upper body")]
        [Tooltip("Degrees the upper arms swing at a walk; 1.6x this at RunSpeed.")]
        public float ArmSwing = 16f;
        [Tooltip("Degrees the chest leans into a run at RunSpeed.")]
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
        float _phase;       // 0..1 over one cycle; the right leg is half a cycle behind the left
        float _gaitWeight;

        // Leg measurements, taken once from the bones.
        bool _measured;
        float _hipDrop;     // hip joint below the pelvis pivot
        float _thigh, _shin;
        float _ankleHeight; // ankle joint above the sole

        void Awake() => _ragdoll = GetComponent<ActiveRagdoll>();

        void OnDisable()
        {
            if (_ragdoll != null) _ragdoll.HeightOffset = 0f;
        }

        void FixedUpdate()
        {
            if (_ragdoll.Parts == null) return;
            if (!_measured) MeasureLegs();
            float dt = Time.fixedDeltaTime;

            var pelvis = _ragdoll.Pelvis;
            var vel = _ragdoll.HorizontalVelocity;
            float speed = vel.magnitude;
            var pelvisRot = Quaternion.LookRotation(Flat(pelvis.transform.forward), Vector3.up);
            var local = Quaternion.Inverse(pelvisRot) * vel;
            float fwd = speed > 0.05f ? local.z / speed : 0f;
            float side = speed > 0.05f ? local.x / speed : 0f;
            float speed01 = Mathf.Clamp01(speed / Mathf.Max(0.1f, RunSpeed));

            // Turning on the spot also makes the feet step.
            float cadenceSpeed = speed + Mathf.Abs(pelvis.angularVelocity.y) * Mathf.Max(0f, TurnStepRadius);
            _gaitWeight = Mathf.MoveTowards(_gaitWeight, cadenceSpeed > 0.2f && _ragdoll.IsGrounded ? 1f : 0f, dt * 4f);
            float stride = Mathf.Max(0.1f, Mathf.Lerp(StrideLength, RunStrideLength, speed01));
            _phase = Mathf.Repeat(_phase + cadenceSpeed / stride * dt, 1f);

            // A foot is on the ground for half the cycle; in that time the body travels speed * period / 2.
            float halfStep = cadenceSpeed > 1e-3f ? 0.25f * stride * speed / cadenceSpeed : 0f;
            var stepDir = new Vector3(side * SideStepScale, 0f, fwd);
            float lift = StepHeight * Mathf.Lerp(1f, 1.6f, speed01);

            // Lower the pelvis a little while striding; the support force follows.
            float crouch = StrideCrouch * Mathf.Lerp(0.5f, 1f, speed01) * _gaitWeight * Mathf.Clamp01(speed / 0.5f);
            _ragdoll.HeightOffset = -crouch;

            // Vertical distance from hip to ankle: down to the ground from where the pelvis is held,
            // or from where it really is if that is lower.
            float pelvisHeight = _ragdoll.StandHeight - crouch;
            if (_ragdoll.IsGrounded) pelvisHeight = Mathf.Min(pelvisHeight, pelvis.position.y - _ragdoll.GroundPoint.y);
            float reach = pelvisHeight - _hipDrop - _ankleHeight + FootPress;

            float alongL = FootPath(_phase, out float liftL);
            float alongR = FootPath(Mathf.Repeat(_phase + 0.5f, 1f), out float liftR);
            SetLeg(BodyPartId.ThighL, BodyPartId.ShinL, BodyPartId.FootL,
                stepDir * (alongL * halfStep * _gaitWeight), reach - liftL * lift * _gaitWeight, pelvisRot);
            SetLeg(BodyPartId.ThighR, BodyPartId.ShinR, BodyPartId.FootR,
                stepDir * (alongR * halfStep * _gaitWeight), reach - liftR * lift * _gaitWeight, pelvisRot);

            // Upper body: lean into a run, twist against the legs.
            float swingL = alongL * _gaitWeight * fwd; // + = left foot in front
            float swingR = alongR * _gaitWeight * fwd;
            float lean = ChestLean * speed01 * Mathf.Max(0f, fwd);
            float twist = swingL * 6f * speed01;
            _ragdoll.SetTargetPose(BodyPartId.Chest, Quaternion.Euler(lean, twist, 0f));
            _ragdoll.SetTargetPose(BodyPartId.Head, Quaternion.Euler(-lean, -twist, 0f));

            // Arms swing opposite to the legs. Each arm can be taken over separately.
            float armSwing = ArmSwing * Mathf.Lerp(1f, 1.6f, speed01);
            float elbow = -15f - 20f * speed01;
            if (!LeftArmOverridden)
            {
                _ragdoll.SetTargetPose(BodyPartId.UpperArmL, Quaternion.Euler(-swingR * armSwing, 0f, -8f));
                _ragdoll.SetTargetPose(BodyPartId.LowerArmL, Quaternion.Euler(elbow, 0f, 0f));
            }
            if (!RightArmOverridden)
            {
                _ragdoll.SetTargetPose(BodyPartId.UpperArmR, Quaternion.Euler(-swingL * armSwing, 0f, 8f));
                _ragdoll.SetTargetPose(BodyPartId.LowerArmR, Quaternion.Euler(elbow, 0f, 0f));
            }
        }

        /// <summary>
        /// Where a foot is along the step for a cycle position u in [0, 1): returns +1 (front) to -1
        /// (back). First half: on the ground, moving back at constant speed. Second half: lifted
        /// (<paramref name="lift"/> 0..1) and swung to the front again.
        /// </summary>
        static float FootPath(float u, out float lift)
        {
            if (u < 0.5f)
            {
                lift = 0f;
                return 1f - 4f * u;
            }
            float s = (u - 0.5f) * 2f;
            lift = Mathf.Sin(s * Mathf.PI);
            return -Mathf.Cos(s * Mathf.PI);
        }

        /// <summary>
        /// Targets for one leg so that its ankle is at <paramref name="offset"/> (pelvis space, on the
        /// ground plane) from the point <paramref name="reach"/> metres straight below the hip.
        /// </summary>
        void SetLeg(BodyPartId thighId, BodyPartId shinId, BodyPartId footId, Vector3 offset, float reach, Quaternion heading)
        {
            var ankle = new Vector3(offset.x, -reach, offset.z);

            // The hip drive needs time to swing the leg, so at a run the leg is not yet where it is
            // asked to be. Its length is therefore worked out for the angle it really has: a leg that
            // is still near vertical but already as long as the far end of the step needs it would
            // dig into the ground and vault the pelvis.
            var pelvis = _ragdoll.Pelvis.transform;
            var real = pelvis.InverseTransformPoint(_ragdoll.Part(footId).transform.position)
                       - pelvis.InverseTransformPoint(_ragdoll.Part(thighId).transform.position);
            float length = Mathf.Sqrt(real.x * real.x + real.z * real.z + reach * reach);
            if (length < ankle.magnitude) ankle = ankle.normalized * length;

            SolveLeg(ankle, _thigh, _shin, MaxLegStretch, out var thighRot, out float knee);
            _ragdoll.SetTargetPose(thighId, thighRot);
            _ragdoll.SetTargetPose(shinId, Quaternion.Euler(knee, 0f, 0f));
            // Sole flat and toes where the pelvis points, whatever angle the shin really has (as far as
            // the ankle joint goes). Worked out from the shin as it is, not as it was asked to be: a foot
            // that is a few degrees off level stands on its edge and rattles against the ankle drive.
            var level = Quaternion.Inverse(_ragdoll.Part(shinId).Body.rotation) * heading;
            _ragdoll.SetTargetPose(footId, Quaternion.RotateTowards(Quaternion.identity, level, 40f));
        }

        /// <summary>
        /// Analytic two-bone IK for a leg whose bones point along their local -Y and whose knee is a
        /// hinge about local X that bends the shin backwards. <paramref name="ankle"/> is relative to
        /// the hip in the pelvis' frame. Returns the thigh's rotation in that frame and the knee
        /// bend in degrees; the thigh rotated by them puts the ankle on the line to the target, at
        /// the target if it is within reach. The knee points along the pelvis' forward.
        /// </summary>
        public static void SolveLeg(Vector3 ankle, float thighLength, float shinLength, float maxStretch,
            out Quaternion thighRot, out float kneeDegrees)
        {
            float full = thighLength + shinLength;
            float d = Mathf.Clamp(ankle.magnitude, Mathf.Max(Mathf.Abs(thighLength - shinLength) + 0.01f, full * 0.4f), full * maxStretch);
            var toAnkle = ankle.sqrMagnitude > 1e-8f ? ankle.normalized : Vector3.down;

            float cosHip = (thighLength * thighLength + d * d - shinLength * shinLength) / (2f * thighLength * d);
            float cosKnee = (thighLength * thighLength + shinLength * shinLength - d * d) / (2f * thighLength * shinLength);
            float a = Mathf.Acos(Mathf.Clamp(cosHip, -1f, 1f));
            kneeDegrees = 180f - Mathf.Acos(Mathf.Clamp(cosKnee, -1f, 1f)) * Mathf.Rad2Deg;

            // The knee goes towards "forward", as seen across the hip-ankle line.
            var kneeDir = Vector3.forward - toAnkle * toAnkle.z;
            if (kneeDir.sqrMagnitude < 1e-6f) kneeDir = Vector3.up - toAnkle * toAnkle.y;
            kneeDir.Normalize();

            var thighDir = toAnkle * Mathf.Cos(a) + kneeDir * Mathf.Sin(a);
            var hinge = Vector3.Cross(kneeDir, toAnkle);            // the thigh's local X
            thighRot = Quaternion.LookRotation(Vector3.Cross(hinge, -thighDir), -thighDir);
        }

        void MeasureLegs()
        {
            var pelvis = _ragdoll.Part(BodyPartId.Pelvis).transform;
            var thigh = _ragdoll.Part(BodyPartId.ThighL).transform;
            var shin = _ragdoll.Part(BodyPartId.ShinL).transform;
            var foot = _ragdoll.Part(BodyPartId.FootL).transform;
            // Distances between joint pivots do not depend on the pose the body is in right now.
            _hipDrop = -pelvis.InverseTransformPoint(thigh.position).y;
            _thigh = Vector3.Distance(thigh.position, shin.position);
            _shin = Vector3.Distance(shin.position, foot.position);

            // Lowest point of the foot's colliders in the foot's own frame.
            float lowest = 0f;
            foreach (var c in foot.GetComponentsInChildren<Collider>())
            {
                if (c is BoxCollider box)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = box.center + Vector3.Scale(box.size * 0.5f,
                            new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                        lowest = Mathf.Min(lowest, foot.InverseTransformPoint(box.transform.TransformPoint(corner)).y);
                    }
                }
                else
                {
                    // Good enough while the foot is level, which it is when the body is built.
                    lowest = Mathf.Min(lowest, c.bounds.min.y - foot.position.y);
                }
            }
            _ankleHeight = -lowest;
            _measured = true;
        }

        static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude > 1e-4f ? v.normalized : Vector3.forward;
        }
    }
}
