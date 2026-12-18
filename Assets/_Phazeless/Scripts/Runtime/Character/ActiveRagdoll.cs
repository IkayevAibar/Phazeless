using System.Collections.Generic;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Physics-driven humanoid. Nothing here is animated kinematically: every bone is a
    /// Rigidbody pulled towards a target pose by ConfigurableJoint slerp drives, and the
    /// body is kept up and balanced by forces. Getting hit, tripping or going limp is
    /// therefore "free": we only lower <see cref="Strength"/>.
    ///
    /// Balance model. The three forces below stand in for what legs do, so they act only while
    /// the body is supported (<see cref="IsGrounded"/>), and all scale with Strength:
    ///  - Support: a vertical force on the pelvis that carries the weight (gravity
    ///    feed-forward) plus a spring/damper around StandHeight above the ground. The legs do
    ///    not hold the body up; they only reach the ground. The force is bounded
    ///    (MaxSupportMultiple, MaxRiseSpeed) and whatever it pushes the body up with, it
    ///    pushes down on the thing the body stands on.
    ///  - Upright and facing: one angular acceleration for the whole body, computed from the
    ///    pelvis' tilt and yaw error and given to every bone as if the body were rigid
    ///    (torque on each bone plus the force that makes it circle the centre of mass). Net
    ///    force is zero, the net torque is the whole body's inertia times that acceleration,
    ///    and no joint has to transmit it. The gains are therefore frequencies, not N*m.
    ///  - Locomotion: a horizontal force on the trunk towards DesiredVelocity (relative to
    ///    the ground it stands on, which gets the opposite push).
    ///
    /// "Supported" (<see cref="IsGrounded"/>) means: the body has touched down and has not
    /// left the ground since.
    ///  - Touched down: one of its bones is pressed on from below by something else (the floor,
    ///    a crate, a body lying there): a contact with an impulse, not a ray that says ground
    ///    is near.
    ///  - Left the ground: nothing is within reach of the legs any more. Within reach is the
    ///    ground straight under the pelvis, no further below it than the legs are long, or
    ///    whatever a foot still stands on (walking off a ledge), or, stepping down, the ground
    ///    it just stood on if the new ground is no more than a step (MaxStepHeight) lower. A
    ///    body that moves up faster than anything of its own can lift it (MaxRiseSpeed and a
    ///    margin) has left the ground at once: it was thrown.
    ///  - The ground under the pelvis is the nearest surface there that is not steeper than
    ///    about 45 degrees and not more than MaxStepHeight above what the feet are over. A crate
    ///    beside the feet is an obstacle to push, not a pedestal: the floor under it stays the
    ///    ground. A step is seen a little ahead of the pelvis.
    /// So a body lying on the floor is supported and can get up (the support force then stands
    /// in for the arms and legs that would push it up); one that was thrown, shoved off its feet
    /// or walked off a ledge is not, however close to the ground it comes, until it lands: it
    /// is not carried, braked, steered, righted or turned in the air.
    ///  - Held up: out of reach of the ground, but hardly moving, so something that is not ground
    ///    holds it (another body that got under it and presses it against a wall). Nothing would
    ///    ever end that: after <see cref="HeldUpSeconds"/> it counts as supported, so that it can
    ///    turn, push itself off and fight. (At that height the support force carries nothing.)
    ///
    /// Who writes what:
    ///  - a controller (player input, AI, network) sets DesiredVelocity and FacingDirection;
    ///  - pose providers (ProceduralGait, then Combat.SwordArmController) call SetTargetPose
    ///    and PoseLeg; if nobody poses the legs they are put in a neutral stance here;
    ///  - this component applies joint targets, support, balance and locomotion in FixedUpdate.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public class ActiveRagdoll : MonoBehaviour
    {
        /// <summary>
        /// Layer of every bone and attachment (held weapons) of every character, if the project has
        /// it (ProjectSettings/TagManager.asset). The ground probes leave that layer out, so no body,
        /// living or dead, and no weapon is ever taken for ground. Without the layer the probes
        /// filter hit by hit instead.
        /// </summary>
        public const string BodyLayerName = "Ragdoll";

        /// <summary>Proportions other than a player's (an enemy's). Read when the bones are built.</summary>
        public BodyShape Shape { get; set; }
        /// <summary>Which enemy's body this is (what it sounds like when struck), on every peer. Null: a person.</summary>
        public Phazeless.AI.EnemyKind? Enemy { get; set; }

        [Header("Look")]
        public Color ClothesColor = new Color(0.35f, 0.28f, 0.22f);
        public Color SkinColor = new Color(0.86f, 0.70f, 0.58f);

        [Header("Balance")]
        [Tooltip("Pelvis height above the ground when standing. The legs bend to fit: about 0.98 is " +
                 "straight-legged, lower is a deeper stance, higher and the feet leave the ground.")]
        public float StandHeight = 0.97f;
        [Tooltip("Height spring of the support force: m/s^2 of extra lift per metre the pelvis is below StandHeight " +
                 "(on top of the lift that cancels gravity).")]
        public float HoverSpring = 300f;
        [Tooltip("m/s^2 per m/s of vertical pelvis speed relative to the ground.")]
        public float HoverDamper = 32f;
        [Tooltip("The support force never exceeds this many times the body's weight (standing still it is about 0.9). " +
                 "Bounds how hard the body is lifted (getting up, stepping up) and how hard a landing is braked.")]
        public float MaxSupportMultiple = 4f;
        [Tooltip("m/s. The height spring saturates so that a pelvis far below StandHeight (getting up from the floor) " +
                 "rises at about this speed instead of being shot up.")]
        public float MaxRiseSpeed = 2f;
        [Tooltip("Metres. A surface under the pelvis counts as ground only if it is no more than this above what the " +
                 "feet are over. Lower things are stepped onto, higher things (crates) are obstacles to push or go round.")]
        public float MaxStepHeight = 0.3f;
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
        [Tooltip("How far below the pelvis ground is looked for (GroundPoint, HasGround). Forces act only within reach " +
                 "of the legs, see IsGrounded; the rest of the distance only tells where the body will land.")]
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
        /// by Revive, so a dead body cannot stand up again. A dead body is a plain ragdoll at once:
        /// support, balance and locomotion stop on the same step (only the joint drives still fade
        /// out with Strength).
        /// </summary>
        public bool Incapacitated { get; set; }

        /// <summary>
        /// Supported: the body has touched down and not left the ground since (see the class
        /// summary). Does not depend on Strength: a limp body lying on the floor is grounded, a
        /// living one in the air is not.
        /// </summary>
        public bool IsGrounded { get; private set; }
        /// <summary>
        /// Ground was found under the pelvis within GroundProbeDistance (the body may still be
        /// high above it). <see cref="GroundPoint"/> and <see cref="GroundBody"/> are valid.
        /// </summary>
        public bool HasGround { get; private set; }
        public Vector3 GroundPoint { get; private set; }
        /// <summary>The rigidbody the ground under the pelvis belongs to; null for static ground or none.</summary>
        public Rigidbody GroundBody { get; private set; }
        /// <summary>Pelvis height above GroundPoint; infinity without ground.</summary>
        public float HeightAboveGround { get; private set; } = float.PositiveInfinity;
        /// <summary>Seconds since a bone was last pressed on from below (0 - one step while standing).</summary>
        public float TimeSinceContact => Time.fixedTime - _lastContactTime;
        public float TotalMass { get; private set; }
        /// <summary>Centre of mass of the bones (without attachments), updated every physics step.</summary>
        public Vector3 CenterOfMass { get; private set; }
        /// <summary>Support force of the last physics step as a fraction of the body's weight (1 = carries all of it).</summary>
        public float SupportShare { get; private set; }
        public BodyPart[] Parts { get; private set; }

        /// <summary>
        /// True while the body is only shown, not simulated (see <see cref="SetPuppet"/>): every bone
        /// and attachment is kinematic with collisions off and this component applies nothing.
        /// </summary>
        public bool IsPuppet { get; private set; }

        public Rigidbody Pelvis => Parts[(int)BodyPartId.Pelvis].Body;
        public BodyPart Part(BodyPartId id) => Parts[(int)id];

        /// <summary>Pelvis velocity on the ground plane.</summary>
        public Vector3 HorizontalVelocity
        {
            get { var v = Pelvis.linearVelocity; v.y = 0f; return v; }
        }

        /// <summary>Where the pelvis points on the ground plane, as a rotation about the vertical.</summary>
        public Quaternion Heading
        {
            get
            {
                var f = Pelvis.rotation * Vector3.forward;
                f.y = 0f;
                return f.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(f, Vector3.up) : Quaternion.identity;
            }
        }

        /// <summary>Pelvis height at which the straight legs just touch the ground.</summary>
        public float LegLength => _hipDrop + _thigh + _shin + _ankleHeight;
        /// <summary>Hip-to-ankle distance when standing at StandHeight.</summary>
        public float StandLegReach => StandHeight - _hipDrop - _ankleHeight;
        /// <summary>Hip-to-ankle distance of a leg folded as far as it goes.</summary>
        public float ShortestLegReach => (_thigh + _shin) * ShortestLeg;

        // A foot stands on what is under it if its sole is no higher than this above it (the stride
        // itself lifts both feet up to 10 cm for a few hundredths of a second).
        const float FootTouch = 0.12f;
        // Metres ahead of the pelvis, the way it moves, that a step up is looked for, and how much
        // higher than the ground under the pelvis it has to be to count as one (a 15 degree slope
        // rises 4 cm over that distance).
        const float StepLookAhead = 0.15f;
        const float MinStepRise = 0.05f;
        // The feet can still touch the ground with the pelvis this far above the straight-legged height.
        const float ReachMargin = 0.05f;
        // m/s over MaxRiseSpeed at which a body counts as thrown off the ground (getting up and
        // stepping up reach 1.2 - 2.1 m/s with MaxRiseSpeed 2).
        const float LiftOffMargin = 1f;
        // A contact presses on the body from below, and a surface is ground, if its normal is within
        // about 60 and 45 degrees of vertical.
        const float MinContactNormalY = 0.5f;
        // Out of reach of the ground and no faster than this (m/s) for this long: something holds it
        // up (in free fall it would be at 4 m/s by then). Until it falls faster than HeldUpFall.
        const float HeldUpSpeed = 0.5f;
        const float HeldUpSeconds = 0.4f;
        const float HeldUpFall = 1f;
        const float MinGroundNormalY = 0.7f;
        const float ShortestLeg = 0.4f;          // of thigh + shin; what SolveLeg can fold a leg to
        const float NeutralFootPress = 0.003f;   // as ProceduralGait.FootPress
        const float NeutralLegStretch = 0.985f;  // as ProceduralGait.MaxLegStretch

        readonly Quaternion[] _targetPose = new Quaternion[System.Enum.GetValues(typeof(BodyPartId)).Length];
        readonly RaycastHit[] _hits = new RaycastHit[32];
        readonly List<Rigidbody> _attachments = new List<Rigidbody>();
        // Mass each attachment had when registered: a destroyed Rigidbody can no longer be asked.
        readonly List<float> _attachmentMasses = new List<float>();
        // What each bone and attachment was like before SetPuppet(true), to put it back.
        RigidbodyPuppetState[] _partPuppets;
        readonly List<RigidbodyPuppetState> _attachmentPuppets = new List<RigidbodyPuppetState>();
        bool _limp;
        float _limpTimer;
        int _bodyLayer = -1;      // -1: the project has no BodyLayerName layer
        int _probeMask;
        float _lastContactTime = float.NegativeInfinity;
        bool _touchedDown;
        float _heldUp;            // seconds it has rested, hardly moving, on something out of reach of the ground
        float _standLevel = float.NegativeInfinity; // height of the ground the pelvis was last within reach of
        float _legsPosedTime = float.NegativeInfinity;
        float _hipDrop, _thigh, _shin, _ankleHeight; // leg measurements, taken once from the bones

        void Awake()
        {
            for (int i = 0; i < _targetPose.Length; i++) _targetPose[i] = Quaternion.identity;

            Parts = GetComponentsInChildren<BodyPart>();
            bool built = Parts.Length == 0;
            if (built)
            {
                var mat = new PhysicsMaterial("RagdollBody")
                {
                    dynamicFriction = 0.6f,
                    staticFriction = 0.6f,
                    bounciness = 0f,
                    frictionCombine = PhysicsMaterialCombine.Average,
                };
                Parts = RagdollBuilder.Build(transform, ClothesColor, SkinColor, mat, Shape);
            }
            else
            {
                var sorted = new BodyPart[_targetPose.Length];
                foreach (var p in Parts) sorted[(int)p.Id] = p;
                Parts = sorted;
            }

            _bodyLayer = LayerMask.NameToLayer(BodyLayerName);
            _probeMask = Physics.DefaultRaycastLayers;
            if (_bodyLayer >= 0) _probeMask &= ~(1 << _bodyLayer);

            TotalMass = 0f;
            foreach (var p in Parts)
            {
                TotalMass += p.Body.mass;
                p.Owner = this;
                if (_bodyLayer >= 0) SetLayer(p.transform, _bodyLayer);
            }
            MeasureLegs();
            FacingDirection = transform.forward;
            // The look only, after the bones (Phazeless.Looks.Look: KayKit or primitives).
            if (built) Phazeless.Looks.KayKitCharacters.Dress(this);
        }

        void OnEnable()
        {
            // A body that appears is taken to stand on something (if there is something in reach).
            _touchedDown = true;
        }

        static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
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
        /// with the bones, the ground probe no longer mistakes it for ground (it is moved to the
        /// body layer and stays there when dropped), and its weight is carried by the support
        /// force. The caller still creates the joint that holds it.
        /// </summary>
        public void RegisterAttachment(Rigidbody body)
        {
            if (body == null || _attachments.Contains(body)) return;
            _attachments.Add(body);
            _attachmentMasses.Add(body.mass);
            _attachmentPuppets.Add(IsPuppet ? RigidbodyPuppet.Enter(body) : default);
            TotalMass += body.mass;
            if (_bodyLayer >= 0) SetLayer(body.transform, _bodyLayer);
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
            if (body != null) RigidbodyPuppet.Exit(body, _attachmentPuppets[i]); // nothing to undo unless it was made a puppet
            _attachments.RemoveAt(i);
            _attachmentMasses.RemoveAt(i);
            _attachmentPuppets.RemoveAt(i);
            if (body != null) IgnoreBoneCollisions(body, false); // a destroyed body has no colliders left
        }

        /// <summary>
        /// Something strapped to a bone (a shield on the forearm): the bone is that much heavier
        /// and the support force carries it. Negative takes it off again.
        /// </summary>
        public void AddWeight(BodyPart bone, float kilograms)
        {
            bone.Body.mass += kilograms;
            TotalMass += kilograms;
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
        /// Puppet on: stop simulating this body. Every bone and attachment (held weapon) becomes
        /// kinematic with collision detection off, so it touches nothing and nothing touches it,
        /// and FixedUpdate applies no joint targets, support, balance or locomotion. Whoever made it
        /// a puppet places the bodies (<see cref="RigidbodyPuppet.Pose"/>) and reports what the real
        /// body is doing (<see cref="SetPuppetState"/>). Pose providers (ProceduralGait,
        /// SwordArmController) should be absent or disabled. Network clients do this to every
        /// character: the host simulates, they show. A cutscene could do the same.
        /// Puppet off: the bodies are simulated again from where they are, at rest.
        /// </summary>
        public void SetPuppet(bool puppet)
        {
            if (IsPuppet == puppet) return;
            IsPuppet = puppet;
            if (puppet)
            {
                if (_partPuppets == null) _partPuppets = new RigidbodyPuppetState[Parts.Length];
                for (int i = 0; i < Parts.Length; i++) _partPuppets[i] = RigidbodyPuppet.Enter(Parts[i].Body);
                for (int i = 0; i < _attachments.Count; i++)
                    if (_attachments[i] != null) _attachmentPuppets[i] = RigidbodyPuppet.Enter(_attachments[i]);
                DesiredVelocity = Vector3.zero;
                SupportShare = 0f;
            }
            else
            {
                for (int i = 0; i < Parts.Length; i++) RigidbodyPuppet.Exit(Parts[i].Body, _partPuppets[i]);
                for (int i = 0; i < _attachments.Count; i++)
                {
                    if (_attachments[i] != null) RigidbodyPuppet.Exit(_attachments[i], _attachmentPuppets[i]);
                    _attachmentPuppets[i] = default;
                }
                // As in OnEnable: a body that appears is taken to stand on something.
                _touchedDown = true;
            }
        }

        /// <summary>
        /// What the real body this puppet shows is doing, for whoever reads Strength, IsLimp,
        /// IsGrounded, HasGround, GroundPoint or HeightAboveGround on it. Ignored unless
        /// <see cref="IsPuppet"/>.
        /// </summary>
        public void SetPuppetState(float strength, bool limp, bool grounded, bool hasGround, float groundHeight)
        {
            if (!IsPuppet) return;
            Strength = Mathf.Clamp01(strength);
            _limp = limp;
            _limpTimer = 0f;
            IsGrounded = grounded;
            HasGround = hasGround;
            GroundBody = null;
            var pelvis = Pelvis.position;
            GroundPoint = new Vector3(pelvis.x, hasGround ? groundHeight : pelvis.y, pelvis.z);
            HeightAboveGround = hasGround ? pelvis.y - groundHeight : float.PositiveInfinity;
        }

        /// <summary>
        /// Briefly weaken the body without adding any impulse: Strength drops to at most
        /// <paramref name="strengthCap"/> and recovers on its own in FixedUpdate. Use this for
        /// hits whose push already came from a physical collision (e.g. a sword blade).
        /// </summary>
        public void Stagger(float strengthCap) => Strength = Mathf.Min(Strength, Mathf.Clamp01(strengthCap));

        /// <summary>
        /// Shove the whole body, whatever it carries included, without turning or bending it. For
        /// <paramref name="seconds"/> its feet find little hold, so it slides and stumbles on
        /// instead of stopping at once. Longer of two shoves counts, they do not add up in time.
        /// </summary>
        public void Shove(Vector3 velocityChange, float seconds)
        {
            if (IsPuppet || Parts == null || velocityChange.sqrMagnitude < 1e-6f) return;
            foreach (var p in Parts) p.Body.AddForce(velocityChange, ForceMode.VelocityChange);
            foreach (var held in _attachments) held.AddForce(velocityChange, ForceMode.VelocityChange);
            _shovedUntil = Mathf.Max(_shovedUntil, Time.fixedTime + seconds);
        }
        const float ShovedFooting = 0.2f;
        float _shovedUntil;

        /// <summary>m/s^2 the legs may push with during a burst and the brake after it (walking: <see cref="MaxMoveAcceleration"/>).</summary>
        public const float BurstAcceleration = 140f;
        /// <summary>How hard the legs chase a burst's velocity (walking: <see cref="MoveResponsiveness"/>).</summary>
        const float BurstResponsiveness = 28f;
        /// <summary>Share of a burst's speed the body has at once, the moment it is asked for (the rest the legs give it).</summary>
        public const float BurstFirstShare = 0.55f;
        float _burstUntil = float.NegativeInfinity, _brakeUntil = float.NegativeInfinity;
        Vector3 _burstVelocity;

        /// <summary>A burst (<see cref="Burst"/>) is under way.</summary>
        public bool Bursting => Time.fixedTime < _burstUntil;
        /// <summary>The way of the burst under way, or of the last one (level, length = its speed).</summary>
        public Vector3 BurstVelocity => _burstVelocity;

        /// <summary>
        /// A dash: for <paramref name="seconds"/> the legs drive the body at <paramref name="velocity"/>
        /// (level) with far more grip than walking has, then for <paramref name="brakeSeconds"/> as hard
        /// back to what it is asked to walk at. Nothing is moved by hand: walls, crates and bodies stop it
        /// as they stop a walk, and a body that has no footing (in the air, limp) gets only the first
        /// push, which is given at once (<see cref="BurstFirstShare"/> of the speed, along the way only).
        /// </summary>
        public void Burst(Vector3 velocity, float seconds, float brakeSeconds)
        {
            if (IsPuppet || Parts == null) return;
            velocity.y = 0f;
            float speed = velocity.magnitude;
            if (speed < 1e-3f) return;
            var dir = velocity / speed;
            _burstVelocity = velocity;
            _burstUntil = Time.fixedTime + seconds;
            _brakeUntil = _burstUntil + brakeSeconds;
            _shovedUntil = 0f; // it chose to go: its feet hold
            float along = Mathf.Max(0f, speed * BurstFirstShare - Vector3.Dot(HorizontalVelocity, dir));
            if (along <= 0f) return;
            foreach (var p in Parts) p.Body.AddForce(dir * along, ForceMode.VelocityChange);
            foreach (var held in _attachments) held.AddForce(dir * along, ForceMode.VelocityChange);
        }

        /// <summary>Instant velocity kick to one bone, e.g. a shove. Strong kicks may knock down.</summary>
        public void ApplyImpact(BodyPartId id, Vector3 velocityChange, float knockdownThreshold = 6f)
        {
            Part(id).Body.AddForce(velocityChange, ForceMode.VelocityChange);
            if (velocityChange.magnitude >= knockdownThreshold) SetLimp(true, 1.5f);
            else Stagger(0.35f);
        }

        /// <summary>
        /// Called by the bones for every collision they are in after a physics step. A contact
        /// that presses on a bone from below is what makes the body "resting on something".
        /// </summary>
        /// <summary>A bone of this body began touching something (the bone, the collision). Raised from within the physics step.</summary>
        public event System.Action<BodyPart, Collision> Collided;

        internal void ReportCollisionEnter(BodyPart part, Collision collision) => Collided?.Invoke(part, collision);

        internal void ReportContact(Collision collision)
        {
            if (_lastContactTime == Time.fixedTime) return; // one is enough
            // A speculative contact that did not touch yet has pushed on nothing.
            if (collision.impulse.sqrMagnitude <= 0f) return;
            int n = collision.contactCount;
            for (int i = 0; i < n; i++)
            {
                if (collision.GetContact(i).normal.y < MinContactNormalY) continue;
                _lastContactTime = Time.fixedTime;
                return;
            }
        }

        void FixedUpdate()
        {
            if (IsPuppet) return; // shown, not simulated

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
            if (_legsPosedTime != Time.fixedTime) PoseNeutralStance();
            ApplyJointTargets();
            SupportShare = 0f;
            if (Strength > 0.01f && IsGrounded && !Incapacitated)
            {
                var push = ApplySupport();
                ApplyUprightAndFacing();
                // A body that is going limp is no longer steered, whatever its controller still asks for.
                if (!IsLimp) push += ApplyLocomotion();
                // What the body pushes itself up and along with, it pushes down and back on what it
                // stands on. Static ground takes it without moving; a loose crate does not.
                if (GroundBody != null && !GroundBody.isKinematic)
                    GroundBody.AddForceAtPosition(-push, GroundPoint, ForceMode.Force);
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

        // ------------------------------------------------------------------ ground

        /// <summary>
        /// Find the ground under the pelvis and decide whether the body is supported.
        ///
        /// Thin rays, not a fat sphere: a sphere takes the edge of a crate beside the pelvis for
        /// ground, and one that starts inside the floor (a body lying down) reports nothing at
        /// all. Every surface under the pelvis is looked at, nearest first, and the first one the
        /// body could be standing on is the ground: one that is not steeper than about 45 degrees
        /// and not more than MaxStepHeight above what the feet are over. With the feet on the
        /// floor and a crate under the pelvis, that is the floor under the crate.
        /// </summary>
        void ProbeGround()
        {
            var origin = Pelvis.position;
            float reach = LegLength + ReachMargin;
            HasGround = false;
            GroundBody = null;
            HeightAboveGround = float.PositiveInfinity;

            // What each foot is over.
            float levelL = SurfaceBelowFoot(BodyPartId.FootL, out float soleL);
            float levelR = SurfaceBelowFoot(BodyPartId.FootR, out float soleR);
            // Either foot will do: one foot on a step is enough to stand on it.
            float footLevel = Mathf.Max(levelL, levelR);

            if (footLevel > float.NegativeInfinity &&
                CastDown(origin, GroundProbeDistance, footLevel + MaxStepHeight, MinGroundNormalY, out var hit))
            {
                // A step up is seen a little before the pelvis is over it, so that the body starts to
                // rise while the leading foot is still on its way there. Slopes are followed under
                // the pelvis itself: only a real step (more than MinStepRise higher) counts.
                var travel = HorizontalVelocity;
                if (travel.sqrMagnitude > 0.25f * 0.25f &&
                    CastDown(origin + travel.normalized * StepLookAhead, GroundProbeDistance, footLevel + MaxStepHeight,
                        MinGroundNormalY, out var ahead) &&
                    ahead.point.y > hit.point.y + MinStepRise)
                    hit = ahead;

                HasGround = true;
                GroundPoint = hit.point;
                GroundBody = hit.rigidbody;
                HeightAboveGround = origin.y - hit.point.y;
            }

            // Touched down, and not left the ground since (see the class summary).
            bool inReach = HeightAboveGround <= reach ||
                           FootIsDown(soleL, levelL, origin.y, reach) || FootIsDown(soleR, levelR, origin.y, reach);
            if (HasGround)
            {
                if (HeightAboveGround <= reach)
                {
                    _standLevel = GroundPoint.y;
                }
                else if (!inReach)
                {
                    // A step down: the ground under the pelvis is now a step lower than the ground it was
                    // standing on, and the pelvis has not risen out of reach of that. (The stride has both
                    // feet in the air when it carries the pelvis over the edge.) The body comes down onto
                    // the lower ground supported, braked and balanced, instead of in a free fall of a fifth
                    // of a second that ends in a 7 cm dip.
                    float drop = _standLevel - GroundPoint.y;
                    inReach = drop > 0f && drop <= MaxStepHeight && HeightAboveGround - drop <= reach;
                }
            }
            // Thrown: neither the legs nor the support force lift the pelvis faster than MaxRiseSpeed,
            // so something else did. It is in the air from this step on, not from two steps later when
            // the pelvis is out of reach (by then a metre per second of its speed had been braked away).
            float leaving = Pelvis.linearVelocity.y;
            if (GroundBody != null) leaving -= GroundBody.GetPointVelocity(GroundPoint).y;
            if (leaving > MaxRiseSpeed + LiftOffMargin) inReach = false;
            if (inReach || Mathf.Abs(leaving) > HeldUpFall) _heldUp = 0f;
            else if (_heldUp < HeldUpSeconds) _heldUp = Pelvis.linearVelocity.magnitude < HeldUpSpeed ? _heldUp + Time.fixedDeltaTime : 0f;
            if (!inReach) _touchedDown = _heldUp >= HeldUpSeconds;
            else if (TimeSinceContact <= 1.5f * Time.fixedDeltaTime) _touchedDown = true;
            IsGrounded = _touchedDown;
        }

        /// <summary>Height of whatever is under a foot (-infinity if nothing within the probe distance) and of its sole.</summary>
        float SurfaceBelowFoot(BodyPartId foot, out float sole)
        {
            var ankle = Part(foot).Body.position;
            sole = ankle.y - _ankleHeight;
            // From a little above the ankle, so a foot that is pressed into the ground still finds it.
            const float lift = 0.1f;
            return CastDown(ankle + Vector3.up * lift, GroundProbeDistance + lift, float.PositiveInfinity, -1f, out var hit)
                ? hit.point.y
                : float.NegativeInfinity;
        }

        /// <summary>
        /// A foot stands on what is under it, and that is within reach below the pelvis. Keeps a
        /// body that walks off a step on its legs until the last foot has left the step: the
        /// ground under the pelvis is the lower floor by then, out of reach.
        /// </summary>
        static bool FootIsDown(float sole, float level, float pelvisY, float reach) =>
            sole - level <= FootTouch && pelvisY - level <= reach;

        /// <summary>
        /// Nearest surface straight below <paramref name="origin"/> that is not part of a character,
        /// not above <paramref name="maxY"/> and whose normal points up at least <paramref name="minNormalY"/>.
        /// </summary>
        bool CastDown(Vector3 origin, float distance, float maxY, float minNormalY, out RaycastHit best)
        {
            best = default;
            int n = Physics.RaycastNonAlloc(origin, Vector3.down, _hits, distance, _probeMask, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            bool found = false;
            for (int i = 0; i < n; i++)
            {
                var h = _hits[i];
                if (h.distance >= nearest || h.point.y > maxY || h.normal.y < minNormalY) continue;
                // With the body layer the mask has already left every character out.
                if (_bodyLayer < 0 && (IsOwnCollider(h.collider) || IsCharacterCollider(h.collider))) continue;
                nearest = h.distance;
                best = h;
                found = true;
            }
            return found;
        }

        bool IsOwnCollider(Collider c)
        {
            var rb = c.attachedRigidbody;
            return rb != null && (rb.transform.parent == transform || _attachments.Contains(rb));
        }

        /// <summary>
        /// A bone or held weapon of another character (they all hang under an ActiveRagdoll root).
        /// Not ground: an opponent's blade under the pelvis would otherwise make the support
        /// force lift this body onto it. Only used when the project has no body layer.
        /// </summary>
        static bool IsCharacterCollider(Collider c)
        {
            var rb = c.attachedRigidbody;
            return rb != null && rb.GetComponentInParent<ActiveRagdoll>() != null;
        }

        /// <summary>
        /// How much of the ground's own velocity a spring/damper of <paramref name="gain"/>
        /// (1/s, an acceleration of this body per m/s) may follow. The opposite force goes to the
        /// ground body; on one much lighter than this body that is a damper far stiffer than a
        /// physics step can integrate (it would reverse the crate's velocity several times over
        /// every step). Kinematic and heavy bodies are followed fully.
        /// </summary>
        float GroundFollow(float gain)
        {
            if (GroundBody == null) return 0f;
            if (GroundBody.isKinematic) return 1f;
            float stiffest = 0.5f * GroundBody.mass / (TotalMass * Time.fixedDeltaTime);
            return gain > stiffest ? stiffest / gain : 1f;
        }

        // ------------------------------------------------------------------ forces

        /// <summary>
        /// Carry the body: cancel gravity for the whole mass and add a spring/damper around
        /// StandHeight above the ground, with the vertical speed taken relative to the ground.
        /// (With only the spring and no gravity term the pelvis had to sag 3 cm before the force
        /// equalled the weight; the straight legs reached the ground first and the body stood on
        /// them like on stilts.)
        ///
        /// Bounded twice: the spring saturates so that a pelvis far below StandHeight rises at
        /// MaxRiseSpeed, and the whole force never exceeds MaxSupportMultiple times the weight.
        /// Returns the force, which the caller also applies to the ground the other way round.
        /// </summary>
        Vector3 ApplySupport()
        {
            if (!HasGround) return Vector3.zero; // on a foot that is still on a ledge, with nothing under the pelvis
            float gravity = -Physics.gravity.y;
            float groundSpeed = 0f;
            if (GroundBody != null)
                groundSpeed = GroundBody.GetPointVelocity(GroundPoint).y * GroundFollow(HoverDamper);

            float error = StandHeight + HeightOffset - HeightAboveGround;
            if (HoverSpring > 1e-4f) error = Mathf.Min(error, MaxRiseSpeed * HoverDamper / HoverSpring);
            float accel = gravity + error * HoverSpring - (Pelvis.linearVelocity.y - groundSpeed) * HoverDamper;
            // Never pull down; gravity does that.
            accel = Mathf.Clamp(accel * Strength, 0f, Mathf.Max(0f, MaxSupportMultiple) * Mathf.Max(0f, gravity));
            if (accel <= 0f) return Vector3.zero;

            var force = Vector3.up * (accel * TotalMass);
            Pelvis.AddForce(force, ForceMode.Force);
            if (gravity > 1e-4f) SupportShare = accel / gravity;
            return force;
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
        ///
        /// The damper is fed the pelvis' own angular velocity although it turns the whole body. A
        /// mass-weighted mean over the trunk (pelvis and chest) was tried instead, so that a blow
        /// which spins only the pelvis is not answered with the opposite spin on every bone; it
        /// made the posture measurably worse (pelvis rocking at a walk and a run about 1.6x, lean
        /// at a run backwards 8 -> 12 degrees, yaw given up to a sword swing 12 -> 18 degrees):
        /// the pelvis is where the legs pull, and damping exactly that is what keeps it still.
        /// The joints share a spin of the 10 kg pelvis with the rest of the body within the same
        /// solver step, so a pelvis that spins on its own is rarely seen here.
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

        /// <summary>
        /// Push the trunk towards DesiredVelocity, measured against the ground it stands on.
        /// Returns the force (the ground gets the opposite one).
        /// </summary>
        Vector3 ApplyLocomotion()
        {
            bool burst = Time.fixedTime < _burstUntil, brake = !burst && Time.fixedTime < _brakeUntil;
            var desired = burst ? _burstVelocity : DesiredVelocity;
            desired.y = 0f;
            if (GroundBody != null)
            {
                var ground = GroundBody.GetPointVelocity(GroundPoint) * GroundFollow(MoveResponsiveness);
                ground.y = 0f;
                desired += ground;
            }
            var accel = (desired - HorizontalVelocity) * (burst || brake ? BurstResponsiveness : MoveResponsiveness);
            accel = Vector3.ClampMagnitude(accel, burst || brake ? BurstAcceleration : MaxMoveAcceleration);
            if (Time.fixedTime < _shovedUntil) accel *= ShovedFooting;
            // The trunk is driven, the limbs are carried along. The chest gets the share for what hangs
            // from it (itself, head, arms): pushed through the pelvis alone, a hard stop or reversal
            // would have to go through the spine joint and folds the chest 25 - 40 degrees forward.
            float upper = 0f;
            foreach (var part in Parts)
                if (part.Id != BodyPartId.Pelvis && part.Id < BodyPartId.ThighL) upper += part.Body.mass;
            Pelvis.AddForce(accel * ((TotalMass - upper) * Strength), ForceMode.Force);
            Part(BodyPartId.Chest).Body.AddForce(accel * (upper * Strength), ForceMode.Force);
            return accel * (TotalMass * Strength);
        }

        // ------------------------------------------------------------------ legs

        /// <summary>
        /// Vertical distance from hip to ankle that puts the soles <paramref name="footPress"/>
        /// metres into the ground with the pelvis where the support force holds it
        /// (StandHeight + HeightOffset), or where it really is if that is lower: a pelvis below
        /// StandHeight (stagger, landing, getting up) folds the legs instead of being propped up.
        /// </summary>
        public float LegReach(float footPress)
        {
            float pelvisHeight = StandHeight + HeightOffset;
            if (HasGround) pelvisHeight = Mathf.Min(pelvisHeight, HeightAboveGround);
            return pelvisHeight - _hipDrop - _ankleHeight + footPress;
        }

        /// <summary>
        /// Targets for one leg so that its ankle is at <paramref name="offset"/> (on the ground
        /// plane, in the frame of <see cref="Heading"/>) from the point <paramref name="reach"/>
        /// metres straight below the hip. Call every physics step; a leg nobody posed is put in a
        /// neutral stance.
        ///
        /// The ankle is never asked to be less than a folded leg's length below the hip. With
        /// the pelvis near the floor (kneeling, getting up) the reach is a few centimetres, and
        /// with a step's lift taken off it went negative: the target flipped to above the hip,
        /// a jump of more than 100 degrees against the hip's limit.
        /// </summary>
        public void PoseLeg(bool left, Vector3 offset, float reach, float maxStretch = NeutralLegStretch)
        {
            _legsPosedTime = Time.fixedTime;
            var thighId = left ? BodyPartId.ThighL : BodyPartId.ThighR;
            var shinId = left ? BodyPartId.ShinL : BodyPartId.ShinR;
            var footId = left ? BodyPartId.FootL : BodyPartId.FootR;

            float down = Mathf.Max(reach, ShortestLegReach);
            var ankle = new Vector3(offset.x, -down, offset.z);

            // The hip drive needs time to swing the leg, so at a run the leg is not yet where it is
            // asked to be. Its length is therefore worked out for the angle it really has: a leg that
            // is still near vertical but already as long as the far end of the step needs it would
            // dig into the ground and vault the pelvis. (Rigidbody poses, not Transforms: with
            // interpolation on, those are up to a step behind in FixedUpdate.)
            var real = Quaternion.Inverse(Pelvis.rotation) * (Part(footId).Body.position - Part(thighId).Body.position);
            float length = Mathf.Sqrt(real.x * real.x + real.z * real.z + down * down);
            if (length < ankle.magnitude) ankle = ankle.normalized * length;

            ProceduralGait.SolveLeg(ankle, _thigh, _shin, maxStretch, out var thighRot, out float knee);
            SetTargetPose(thighId, thighRot);
            SetTargetPose(shinId, Quaternion.Euler(knee, 0f, 0f));
            // Sole flat and toes where the pelvis points, whatever angle the shin really has (as far as
            // the ankle joint goes). Worked out from the shin as it is, not as it was asked to be: a foot
            // that is a few degrees off level stands on its edge and rattles against the ankle drive.
            var level = Quaternion.Inverse(Part(shinId).Body.rotation) * Heading;
            SetTargetPose(footId, Quaternion.RotateTowards(Quaternion.identity, level, 40f));
        }

        /// <summary>
        /// Legs when no pose provider drives them (no ProceduralGait, or it is disabled): each
        /// foot straight under its hip, legs bent to fit StandHeight. Left at the bind pose, the
        /// straight legs are 2 cm longer than StandHeight and the body stands on them like on
        /// stilts, with the support force carrying less than half.
        /// </summary>
        void PoseNeutralStance()
        {
            float reach = LegReach(NeutralFootPress);
            PoseLeg(true, Vector3.zero, reach);
            PoseLeg(false, Vector3.zero, reach);
        }

        void MeasureLegs()
        {
            var pelvis = Part(BodyPartId.Pelvis).transform;
            var thigh = Part(BodyPartId.ThighL).transform;
            var shin = Part(BodyPartId.ShinL).transform;
            var foot = Part(BodyPartId.FootL).transform;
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
        }

        void OnDrawGizmosSelected()
        {
            if (Parts == null || Parts.Length == 0) return;
            Gizmos.color = IsGrounded ? Color.green : HasGround ? Color.yellow : Color.red;
            Gizmos.DrawLine(Pelvis.position, HasGround ? GroundPoint : Pelvis.position + Vector3.down * GroundProbeDistance);
            Gizmos.color = Color.cyan;
            Gizmos.DrawRay(Pelvis.position, FacingDirection.normalized);
        }
    }
}
