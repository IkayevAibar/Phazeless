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
    ///  - pose providers (ProceduralGait now, weapon/arm control in step 2) call SetTargetPose;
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
        public bool IsLimp { get; private set; }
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

        /// <summary>Go limp for <paramref name="seconds"/> (or until SetLimp(false) if seconds &lt;= 0).</summary>
        public void SetLimp(bool limp, float seconds = 0f)
        {
            IsLimp = limp;
            _limpTimer = limp && seconds > 0f ? seconds : 0f;
        }

        /// <summary>Instant velocity kick to one bone, e.g. a hit. Strong hits may knock down.</summary>
        public void ApplyImpact(BodyPartId id, Vector3 velocityChange, float knockdownThreshold = 6f)
        {
            Part(id).Body.AddForce(velocityChange, ForceMode.VelocityChange);
            if (velocityChange.magnitude >= knockdownThreshold) SetLimp(true, 1.5f);
            else Strength = Mathf.Min(Strength, 0.35f); // stagger: briefly weak, recovers in FixedUpdate
        }

        void FixedUpdate()
        {
            float dt = Time.fixedDeltaTime;

            if (IsLimp && _limpTimer > 0f)
            {
                _limpTimer -= dt;
                if (_limpTimer <= 0f) IsLimp = false;
            }
            float targetStrength = IsLimp ? 0f : 1f;
            Strength = Mathf.MoveTowards(Strength, targetStrength, dt / (IsLimp ? 0.15f : RecoverTime));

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
                if (IsOwnCollider(h.collider)) continue;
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
            return rb != null && rb.transform.parent == transform;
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
        }

        static void ApplyRotationPD(Rigidbody rb, Quaternion desired, float spring, float damper)
        {
            var delta = desired * Quaternion.Inverse(rb.rotation);
            if (delta.w < 0f) // shortest path
            {
                delta.x = -delta.x; delta.y = -delta.y; delta.z = -delta.z; delta.w = -delta.w;
            }
            delta.ToAngleAxis(out float angleDeg, out Vector3 axis);
            if (float.IsNaN(axis.x) || angleDeg < 0.01f) axis = Vector3.zero;
            var torque = axis.normalized * (angleDeg * Mathf.Deg2Rad * spring) - rb.angularVelocity * damper;
            rb.AddTorque(torque, ForceMode.Acceleration);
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
