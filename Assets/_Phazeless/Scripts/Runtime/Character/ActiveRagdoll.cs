using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Physics-driven humanoid. Nothing here is animated kinematically: every bone is a
    /// Rigidbody pulled towards a target pose by ConfigurableJoint slerp drives, and the
    /// pelvis is kept up and balanced by forces. Getting hit, tripping or going limp is
    /// therefore "free": we only lower <see cref="Strength"/>.
    ///
    /// Who writes what:
    ///  - a controller (player input, AI, network) sets DesiredVelocity and FacingDirection;
    ///  - pose providers (ProceduralGait, then Combat.SwordArmController) call SetTargetPose;
    ///  - this component applies joint targets, balance and locomotion in FixedUpdate.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class ActiveRagdoll : MonoBehaviour
    {
        [Header("Look")]
        public Color ClothesColor = new Color(0.35f, 0.28f, 0.22f);
        public Color SkinColor = new Color(0.86f, 0.70f, 0.58f);

        [Header("Balance")]
        [Tooltip("Pelvis height above the ground when standing.")]
        public float StandHeight = 0.97f;
        public float HoverSpring = 300f;
        public float HoverDamper = 32f;
        public float UprightSpring = 220f;
        public float UprightDamper = 22f;
        [Tooltip("How strongly the chest is kept upright in addition to the waist joint.")]
        public float ChestUprightFactor = 0.6f;
        public float GroundProbeDistance = 1.6f;

        [Header("Brace (off by default; a weapon controller turns it on)")]
        [Tooltip("Extra pelvis upright/facing hold in N*m per radian (a real torque, unlike UprightSpring which is an " +
                 "acceleration on the light pelvis only). Stands in for the feet bracing against the ground: without it " +
                 "the reaction of a sword swing turns the body instead of the blade.")]
        public float BraceSpring = 0f;
        [Tooltip("N*m per rad/s.")]
        public float BraceDamper = 0f;
        [Tooltip("Radians. The brace spring saturates beyond this error, which caps how fast the body turns to a new facing.")]
        public float BraceMaxError = 0.5f;

        [Header("Locomotion")]
        public float MoveResponsiveness = 10f;
        public float MaxMoveAcceleration = 30f;

        [Header("Knockdown")]
        [Tooltip("Seconds to go from limp to full strength when getting up.")]
        public float RecoverTime = 1.2f;

        // ---- set by controllers ----
        [HideInInspector] public Vector3 DesiredVelocity;
        [HideInInspector] public Vector3 FacingDirection = Vector3.forward;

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
            ApplyJointTargets();
            if (Strength > 0.01f)
            {
                ApplyHover();
                ApplyUpright();
                ApplyLocomotion();
            }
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

        void ApplyHover()
        {
            if (!IsGrounded) return;
            float height = Pelvis.position.y - GroundPoint.y;
            float error = StandHeight - height;
            float accel = error * HoverSpring - Pelvis.linearVelocity.y * HoverDamper;
            if (accel <= 0f) return; // never pull down; gravity does that
            // Hold up the whole body's weight through the pelvis.
            Pelvis.AddForce(Vector3.up * (accel * TotalMass * Strength), ForceMode.Force);
        }

        void ApplyUpright()
        {
            var facing = FacingDirection;
            facing.y = 0f;
            if (facing.sqrMagnitude < 1e-4f) facing = Pelvis.transform.forward;
            var desired = Quaternion.LookRotation(facing.normalized, Vector3.up);

            ApplyRotationPD(Pelvis, desired, UprightSpring * Strength, UprightDamper * Strength);
            var chest = Part(BodyPartId.Chest).Body;
            ApplyRotationPD(chest, desired, UprightSpring * ChestUprightFactor * Strength, UprightDamper * ChestUprightFactor * Strength);

            if (IsGrounded && (BraceSpring > 0f || BraceDamper > 0f)) ApplyBrace(desired);
        }

        static void ApplyRotationPD(Rigidbody rb, Quaternion desired, float spring, float damper)
        {
            RotationError(rb, desired, out Vector3 axis, out float angle);
            var torque = axis * (angle * spring) - rb.angularVelocity * damper;
            rb.AddTorque(torque, ForceMode.Acceleration);
        }

        /// <summary>
        /// Same PD as the upright one but as a real torque sized for the whole body, with the
        /// spring saturating at BraceMaxError. Only while grounded: it stands for the feet.
        /// </summary>
        void ApplyBrace(Quaternion desired)
        {
            var rb = Pelvis;
            RotationError(rb, desired, out Vector3 axis, out float angle);
            angle = Mathf.Min(angle, Mathf.Max(0f, BraceMaxError));
            var torque = axis * (angle * BraceSpring) - rb.angularVelocity * BraceDamper;
            rb.AddTorque(torque * Strength, ForceMode.Force);
        }

        /// <summary>Shortest rotation from the body's rotation to <paramref name="desired"/>: unit axis and angle in radians.</summary>
        static void RotationError(Rigidbody rb, Quaternion desired, out Vector3 axis, out float angle)
        {
            var delta = desired * Quaternion.Inverse(rb.rotation);
            if (delta.w < 0f) // shortest path
            {
                delta.x = -delta.x; delta.y = -delta.y; delta.z = -delta.z; delta.w = -delta.w;
            }
            delta.ToAngleAxis(out float angleDeg, out axis);
            if (float.IsNaN(axis.x) || angleDeg < 0.01f)
            {
                axis = Vector3.zero;
                angle = 0f;
                return;
            }
            axis = axis.normalized;
            angle = angleDeg * Mathf.Deg2Rad;
        }

        void ApplyLocomotion()
        {
            if (!IsGrounded) return;
            var desired = DesiredVelocity;
            desired.y = 0f;
            var accel = (desired - HorizontalVelocity) * MoveResponsiveness;
            accel = Vector3.ClampMagnitude(accel, MaxMoveAcceleration);
            Pelvis.AddForce(accel * (TotalMass * Strength), ForceMode.Force);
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
