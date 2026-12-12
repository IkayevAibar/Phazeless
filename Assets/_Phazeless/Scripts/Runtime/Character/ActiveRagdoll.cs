using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Physics-driven humanoid. Nothing here is animated kinematically: every bone is a
    /// Rigidbody pulled towards a target pose by ConfigurableJoint slerp drives, and the
    /// body is kept up and balanced by forces. Getting hit, tripping or going limp is
    /// therefore "free": we only lower <see cref="Strength"/>.
    ///
    /// Balance model (all three scale with Strength):
    ///  - Support: a vertical force on the pelvis that carries the whole weight (gravity
    ///    feed-forward) plus a spring/damper around StandHeight. The legs do not hold the
    ///    body up; ProceduralGait only makes them reach the ground. The centre of mass of the
    ///    standing body is at pelvis height, so this force has no pitching moment of its own.
    ///  - Upright and facing: one angular acceleration for the whole body, computed from the
    ///    pelvis' tilt and yaw error and given to every bone as if the body were rigid
    ///    (torque on each bone plus the force that makes it circle the centre of mass). Net
    ///    force is zero, the net torque is the whole body's inertia times that acceleration,
    ///    and no joint has to transmit it. The gains are therefore frequencies, not N*m.
    ///  - Locomotion: a horizontal force on the pelvis towards DesiredVelocity.
    ///
    /// Who writes what:
    ///  - a controller (player input, AI, network) sets DesiredVelocity and FacingDirection;
    ///  - pose providers (ProceduralGait, then Combat.SwordArmController) call SetTargetPose;
    ///  - this component applies joint targets, support, balance and locomotion in FixedUpdate.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class ActiveRagdoll : MonoBehaviour
    {
        [Header("Look")]
        public Color ClothesColor = new Color(0.35f, 0.28f, 0.22f);
        public Color SkinColor = new Color(0.86f, 0.70f, 0.58f);

        [Header("Balance")]
        [Tooltip("Pelvis height above the ground when standing. The legs bend to fit (ProceduralGait): about 0.98 is " +
                 "straight-legged, lower is a deeper stance, higher and the feet leave the ground.")]
        public float StandHeight = 0.97f;
        [Tooltip("Height spring of the support force: m/s^2 of extra lift per metre the pelvis is below StandHeight " +
                 "(on top of the lift that cancels gravity).")]
        public float HoverSpring = 300f;
        [Tooltip("m/s^2 per m/s of vertical pelvis speed.")]
        public float HoverDamper = 32f;
        [Tooltip("Hz. How stiffly the whole body is pulled upright (as a rigid body: stiffness = whole-body inertia x " +
                 "(2 pi f)^2, about 1900 N*m/rad at 2 Hz). Lower = sways more when hit. Below about 0.7 Hz it can no longer " +
                 "hold the trunk up against gravity; a stagger gets there by lowering Strength.")]
        public float UprightFrequency = 2f;
        [Tooltip("Damping ratio of the upright spring. 1 = no overshoot.")]
        public float UprightDamping = 1f;
        [Tooltip("Degrees. The upright spring saturates beyond this tilt, so getting up from the floor is not a snap.")]
        public float MaxUprightError = 30f;
        [Tooltip("Hz. How stiffly the body holds its facing (about 300 N*m/rad at 2.5 Hz). This is also what the " +
                 "reaction of a sword swing pushes against.")]
        public float TurnFrequency = 2.5f;
        [Tooltip("Damping ratio of the facing spring.")]
        public float TurnDamping = 1f;
        [Tooltip("Degrees per second the body turns at when FacingDirection is far from where it points.")]
        public float MaxTurnRate = 400f;
        public float GroundProbeDistance = 1.6f;

        [Header("Locomotion")]
        public float MoveResponsiveness = 10f;
        public float MaxMoveAcceleration = 30f;

        [Header("Knockdown")]
        [Tooltip("Seconds to go from limp to full strength when getting up.")]
        public float RecoverTime = 1.2f;

        // ---- set by controllers ----
        [HideInInspector] public Vector3 DesiredVelocity;
        [HideInInspector] public Vector3 FacingDirection = Vector3.forward;
        /// <summary>Metres added to StandHeight by a pose provider (the gait lowers the pelvis a little while striding).</summary>
        [HideInInspector] public float HeightOffset;

        // ---- state ----
        public float Strength { get; private set; } = 1f;

        /// <summary>True while SetLimp holds the body limp or while <see cref="Incapacitated"/>.</summary>
        public bool IsLimp => _limp || Incapacitated;

        /// <summary>
        /// Limp no matter what SetLimp is called with (a debug toggle, a timed knockdown running
        /// out, AI, network). Owned by Combat.Health: set when the character dies and cleared only
        /// by Revive, so a dead body cannot stand up again.
        /// </summary>
        public bool Incapacitated { get; set; }

        public bool IsGrounded { get; private set; }
        public Vector3 GroundPoint { get; private set; }
        public float TotalMass { get; private set; }
        /// <summary>Centre of mass of the bones (without attachments), updated every physics step.</summary>
        public Vector3 CenterOfMass { get; private set; }
        /// <summary>Support force of the last physics step as a fraction of the body's weight (1 = carries all of it).</summary>
        public float SupportShare { get; private set; }
        public BodyPart[] Parts { get; private set; }

        public Rigidbody Pelvis => Parts[(int)BodyPartId.Pelvis].Body;
        public BodyPart Part(BodyPartId id) => Parts[(int)id];

        /// <summary>Pelvis velocity on the ground plane.</summary>
        public Vector3 HorizontalVelocity
        {
            get { var v = Pelvis.linearVelocity; v.y = 0f; return v; }
        }

        readonly Quaternion[] _targetPose = new Quaternion[System.Enum.GetValues(typeof(BodyPartId)).Length];
        readonly RaycastHit[] _hits = new RaycastHit[16];
        readonly List<Rigidbody> _attachments = new List<Rigidbody>();
        // Mass each attachment had when registered: a destroyed Rigidbody can no longer be asked.
        readonly List<float> _attachmentMasses = new List<float>();
        bool _limp;
        float _limpTimer;

        void Awake()
        {
            for (int i = 0; i < _targetPose.Length; i++) _targetPose[i] = Quaternion.identity;

            Parts = GetComponentsInChildren<BodyPart>();
            if (Parts.Length == 0)
            {
                var mat = new PhysicsMaterial("RagdollBody")
                {
                    dynamicFriction = 0.6f,
                    staticFriction = 0.6f,
                    bounciness = 0f,
                    frictionCombine = PhysicsMaterialCombine.Average,
                };
                Parts = RagdollBuilder.Build(transform, ClothesColor, SkinColor, mat);
            }
            else
            {
                var sorted = new BodyPart[_targetPose.Length];
                foreach (var p in Parts) sorted[(int)p.Id] = p;
                Parts = sorted;
            }

            TotalMass = 0f;
            foreach (var p in Parts) TotalMass += p.Body.mass;
            FacingDirection = transform.forward;
        }

        /// <summary>Set the desired rotation of a bone relative to its parent bone.</summary>
        public void SetTargetPose(BodyPartId id, Quaternion localRotation) => _targetPose[(int)id] = localRotation;

        /// <summary>
        /// The target last written for a bone. Lets a later pose provider (execution order
        /// between the gait and this component) add to what an earlier one wrote.
        /// </summary>
        public Quaternion GetTargetPose(BodyPartId id) => _targetPose[(int)id];

        /// <summary>
        /// Make an extra rigidbody (a held weapon, a shield) part of this body: it stops colliding
        /// with the bones, the ground probe no longer mistakes it for ground, and its weight is
        /// carried by the hover force. The caller still creates the joint that holds it.
        /// </summary>
        public void RegisterAttachment(Rigidbody body)
        {
            if (body == null || _attachments.Contains(body)) return;
            _attachments.Add(body);
            _attachmentMasses.Add(body.mass);
            TotalMass += body.mass;
            IgnoreBoneCollisions(body, true);
        }

        /// <summary>
        /// Undo <see cref="RegisterAttachment"/>, e.g. when a weapon is dropped. Also works for a
        /// body that has already been destroyed (its registered mass is taken off).
        /// </summary>
        public void UnregisterAttachment(Rigidbody body)
        {
            if (ReferenceEquals(body, null)) return;
            int i = -1;
            for (int k = 0; k < _attachments.Count; k++)
                if (ReferenceEquals(_attachments[k], body)) { i = k; break; }
            if (i < 0) return;
            TotalMass -= _attachmentMasses[i];
            _attachments.RemoveAt(i);
            _attachmentMasses.RemoveAt(i);
            if (body != null) IgnoreBoneCollisions(body, false); // a destroyed body has no colliders left
        }

        void IgnoreBoneCollisions(Rigidbody body, bool ignore)
        {
            var theirs = body.GetComponentsInChildren<Collider>();
            foreach (var p in Parts)
            {
                if (p == null) continue;
                foreach (var mine in p.GetComponentsInChildren<Collider>())
                    foreach (var c in theirs)
                        if (c != null && mine != null && c.enabled && mine.enabled) Physics.IgnoreCollision(mine, c, ignore);
            }
        }

        /// <summary>
        /// Go limp for <paramref name="seconds"/> (or until SetLimp(false) if seconds &lt;= 0).
        /// Has no visible effect while <see cref="Incapacitated"/>: the body stays limp.
        /// </summary>
        public void SetLimp(bool limp, float seconds = 0f)
        {
            _limp = limp;
            _limpTimer = limp && seconds > 0f ? seconds : 0f;
        }

        /// <summary>
        /// Briefly weaken the body without adding any impulse: Strength drops to at most
        /// <paramref name="strengthCap"/> and recovers on its own in FixedUpdate. Use this for
        /// hits whose push already came from a physical collision (e.g. a sword blade).
        /// </summary>
        public void Stagger(float strengthCap) => Strength = Mathf.Min(Strength, Mathf.Clamp01(strengthCap));

        /// <summary>Instant velocity kick to one bone, e.g. a shove. Strong kicks may knock down.</summary>
        public void ApplyImpact(BodyPartId id, Vector3 velocityChange, float knockdownThreshold = 6f)
        {
            Part(id).Body.AddForce(velocityChange, ForceMode.VelocityChange);
            if (velocityChange.magnitude >= knockdownThreshold) SetLimp(true, 1.5f);
            else Stagger(0.35f);
        }

        void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;

            if (_limp && _limpTimer > 0f)
            {
                _limpTimer -= dt;
                if (_limpTimer <= 0f) _limp = false;
            }
            float targetStrength = IsLimp ? 0f : 1f;
            Strength = Mathf.MoveTowards(Strength, targetStrength, dt / (IsLimp ? 0.15f : RecoverTime));

            // Velocities as they are before this step is solved, for hit detection (see BodyPart).
            foreach (var p in Parts) p.SnapshotVelocity();

            ProbeGround();
            UpdateCenterOfMass();
            ApplyJointTargets();
            SupportShare = 0f;
            if (Strength > 0.01f)
            {
                ApplySupport();
                ApplyUprightAndFacing();
                ApplyLocomotion();
            }
        }

        void UpdateCenterOfMass()
        {
            var sum = Vector3.zero;
            float mass = 0f;
            foreach (var p in Parts)
            {
                sum += p.Body.worldCenterOfMass * p.Body.mass;
                mass += p.Body.mass;
            }
            CenterOfMass = mass > 0f ? sum / mass : Pelvis.position;
        }

        void ApplyJointTargets()
        {
            foreach (var p in Parts)
            {
                if (p.Joint == null) continue;
                p.SetStrength(Strength);
                p.SetTargetLocalRotation(_targetPose[(int)p.Id]);
            }
        }

        void ProbeGround()
        {
            var origin = Pelvis.position;
            int n = Physics.SphereCastNonAlloc(origin, 0.15f, Vector3.down, _hits, GroundProbeDistance,
                ~0, QueryTriggerInteraction.Ignore);
            float best = float.MaxValue;
            IsGrounded = false;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.distance <= 0f) continue; // started inside a collider
                if (IsOwnCollider(h.collider) || IsCharacterCollider(h.collider)) continue;
                if (h.distance < best)
                {
                    best = h.distance;
                    GroundPoint = h.point;
                    IsGrounded = true;
                }
            }
        }

        bool IsOwnCollider(Collider c)
        {
            var rb = c.attachedRigidbody;
            return rb != null && (rb.transform.parent == transform || _attachments.Contains(rb));
        }

        /// <summary>
        /// A bone or held weapon of another character (they all hang under an ActiveRagdoll root).
        /// Not ground: an opponent's blade under the pelvis would otherwise make the hover spring
        /// lift this body onto it.
        /// </summary>
        static bool IsCharacterCollider(Collider c)
        {
            var rb = c.attachedRigidbody;
            return rb != null && rb.GetComponentInParent<ActiveRagdoll>() != null;
        }

        /// <summary>
        /// Carry the body: cancel gravity for the whole mass and add a spring/damper around
        /// StandHeight. With only the spring (no gravity term) the pelvis had to sag 3 cm below
        /// StandHeight before the force equalled the weight; the straight legs reached the ground
        /// first, so the body stood on them like on stilts and this force was zero.
        /// </summary>
        void ApplySupport()
        {
            if (!IsGrounded) return;
            float gravity = -Physics.gravity.y;
            float height = Pelvis.position.y - GroundPoint.y;
            float accel = gravity + (StandHeight + HeightOffset - height) * HoverSpring - Pelvis.linearVelocity.y * HoverDamper;
            if (accel <= 0f) return; // never pull down; gravity does that
            accel *= Strength;
            Pelvis.AddForce(Vector3.up * (accel * TotalMass), ForceMode.Force);
            if (gravity > 1e-4f) SupportShare = accel / gravity;
        }

        /// <summary>
        /// Keep the body upright and turn it to FacingDirection. Tilt and yaw are handled
        /// separately (a half turn must not use up the tilt correction), each as a critically
        /// damped spring written as an angular acceleration. That acceleration is then applied
        /// to every bone as a rigid rotation about the centre of mass.
        ///
        /// Why not a torque on the pelvis: the pelvis alone has about 0.07 kg*m^2. A torque big
        /// enough for the whole body (about 12 kg*m^2 in pitch) with a matching damper is far
        /// beyond what explicit integration can take on such a light bone (damper * dt / inertia
        /// would be about 70; the limit is 2), and the pelvis buzzes. Per bone, as an
        /// acceleration, the same damper is 2 * ratio * 2 pi f * dt, about 0.4.
        /// </summary>
        void ApplyUprightAndFacing()
        {
            var pelvis = Pelvis;
            var rotation = pelvis.rotation;

            // Tilt: the rotation that takes the pelvis' up axis to world up.
            var up = rotation * Vector3.up;
            var tiltAxis = Vector3.Cross(up, Vector3.up);
            float sin = tiltAxis.magnitude;
            Vector3 tiltError;
            if (sin > 1e-5f)
                tiltError = tiltAxis / sin * Mathf.Min(Mathf.Atan2(sin, up.y), MaxUprightError * Mathf.Deg2Rad);
            else if (up.y < 0f) // exactly upside down: any horizontal axis will do
                tiltError = rotation * Vector3.right * (MaxUprightError * Mathf.Deg2Rad);
            else
                tiltError = Vector3.zero;

            // Yaw: from where the pelvis points on the ground plane to FacingDirection.
            float yawError = 0f;
            var forward = rotation * Vector3.forward;
            forward.y = 0f;
            var facing = FacingDirection;
            facing.y = 0f;
            float turnOmega = 2f * Mathf.PI * Mathf.Max(0f, TurnFrequency);
            // Lying on the back or the face the pelvis' forward points up or down: no yaw to speak of.
            if (forward.sqrMagnitude > 0.1f && facing.sqrMagnitude > 1e-4f && turnOmega > 1e-3f)
            {
                yawError = Vector3.SignedAngle(forward, facing, Vector3.up) * Mathf.Deg2Rad;
                // Saturate so that a large error turns the body at MaxTurnRate (spring = damper there).
                float maxError = MaxTurnRate * Mathf.Deg2Rad * 2f * TurnDamping / turnOmega;
                yawError = Mathf.Clamp(yawError, -maxError, maxError);
            }

            float uprightOmega = 2f * Mathf.PI * Mathf.Max(0f, UprightFrequency);
            var spin = pelvis.angularVelocity;
            var alpha = tiltError * (uprightOmega * uprightOmega)
                        - new Vector3(spin.x, 0f, spin.z) * (2f * UprightDamping * uprightOmega)
                        + Vector3.up * (yawError * turnOmega * turnOmega - spin.y * (2f * TurnDamping * turnOmega));
            alpha *= Strength;

            var com = CenterOfMass;
            foreach (var p in Parts)
            {
                var body = p.Body;
                body.AddTorque(alpha, ForceMode.Acceleration);
                body.AddForce(Vector3.Cross(alpha, body.worldCenterOfMass - com), ForceMode.Acceleration);
            }
        }

        void ApplyLocomotion()
        {
            if (!IsGrounded) return;
            var desired = DesiredVelocity;
            desired.y = 0f;
            var accel = (desired - HorizontalVelocity) * MoveResponsiveness;
            accel = Vector3.ClampMagnitude(accel, MaxMoveAcceleration);
            // The trunk is driven, the limbs are carried along. The chest gets the share for what hangs
            // from it (itself, head, arms): pushed through the pelvis alone, a hard stop or reversal
            // would have to go through the spine joint and folds the chest 25 - 40 degrees forward.
            float upper = 0f;
            foreach (var part in Parts)
                if (part.Id != BodyPartId.Pelvis && part.Id < BodyPartId.ThighL) upper += part.Body.mass;
            Pelvis.AddForce(accel * ((TotalMass - upper) * Strength), ForceMode.Force);
            Part(BodyPartId.Chest).Body.AddForce(accel * (upper * Strength), ForceMode.Force);
        }

        void OnDrawGizmosSelected()
        {
            if (Parts == null || Parts.Length == 0) return;
            Gizmos.color = IsGrounded ? Color.green : Color.red;
            Gizmos.DrawLine(Pelvis.position, IsGrounded ? GroundPoint : Pelvis.position + Vector3.down * GroundProbeDistance);
            Gizmos.color = Color.cyan;
            Gizmos.DrawRay(Pelvis.position, FacingDirection.normalized);
        }
    }
}
