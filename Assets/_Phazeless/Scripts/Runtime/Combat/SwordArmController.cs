using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    public enum SwordArmState
    {
        /// <summary>Wielder is limp or too weak: the arm is left to the gait and the wrist goes slack.</summary>
        Disabled,
        /// <summary>Nothing held: sword in front of the body, point towards the opponent.</summary>
        Guard,
        /// <summary>Attack held: the aim (moved by AimDelta) places the hand and the blade.</summary>
        Attack,
        /// <summary>Block held: blade across the body.</summary>
        Block,
    }

    /// <summary>
    /// Pose provider for the sword arm. Gives the ragdoll a sword and, every physics step,
    /// writes joint targets for the right upper arm, forearm, the sword's wrist joint and a
    /// little chest twist. It never moves anything kinematically: the blade is only as fast
    /// as the joint drives can make it.
    ///
    /// It does not read any input device. Whoever controls the character calls
    /// <see cref="Submit"/> (from Update or FixedUpdate, as often as it likes).
    ///
    /// Everything is laid out in the "aim frame": origin at the right shoulder, +Z where the
    /// character is told to face (ActiveRagdoll.FacingDirection), +Y world up, +X to its right.
    ///
    ///  Guard  - hand low in front of the right hip, blade pointing forward and up.
    ///  Block  - same hand, blade turned up and across to the left shoulder.
    ///  Attack - the aim, a point in [-1, 1] x [-1, 1], is turned into an azimuth (x) and an
    ///           elevation (y). The hand sits on a sphere around the shoulder in that direction
    ///           and the blade points the same way but further out (BladeLead), so the tip sweeps
    ///           a wider arc than the hand: a fast change of aim is a fast cut. Aim (0, 0) is a
    ///           straight arm-and-blade thrust at the centre line. The aim moves at most
    ///           MaxAimSpeed, which is what bounds the blade speed and the reaction on the body.
    ///
    /// That is <see cref="CombatMode.FreeAim"/>. In <see cref="CombatMode.Committed"/> Attack
    /// begins a swing that runs by itself (<see cref="Swing"/>; numbers in <see cref="SwingRules"/>):
    /// the state is Attack while it lasts, the mouse only turns it within an arc until it is well
    /// under way, and letting go early calls it off. Nobody blocks by hand: with Attack let go the
    /// arm parries by itself (state Block) when an opponent's swing is coming (FindThreat).
    ///
    /// Runs after ProceduralGait (50) and before ActiveRagdoll (100).
    /// </summary>
    [DefaultExecutionOrder(75)]
    [RequireComponent(typeof(ActiveRagdoll))]
    [DisallowMultipleComponent]
    public class SwordArmController : MonoBehaviour
    {
        [Header("Guard (aim frame, metres from the right shoulder)")]
        public Vector3 GuardHand = new Vector3(-0.05f, -0.35f, 0.33f);
        public Vector3 GuardBlade = new Vector3(-0.2f, 0.55f, 0.8f);

        [Header("Block")]
        public Vector3 BlockHand = new Vector3(-0.05f, -0.28f, 0.36f);
        public Vector3 BlockBlade = new Vector3(-0.62f, 0.77f, 0.12f);

        [Header("Attack")]
        [Tooltip("Distance of the hand from the shoulder while attacking. The arm is 0.60 m long.")]
        public float SwingReach = 0.5f;
        [Tooltip("Degrees of hand azimuth at aim.x = +1 (to the right) and -1 (across the body).")]
        public float AzimuthRight = 80f;
        public float AzimuthLeft = 65f;
        [Tooltip("Degrees of hand elevation at aim.y = +1 and -1.")]
        public float ElevationUp = 75f;
        public float ElevationDown = 40f;
        [Tooltip("Degrees added to the azimuth so that aim (0, 0) points the blade at the body's centre line " +
                 "instead of straight out from the right shoulder.")]
        public float AzimuthBias = -10f;
        [Tooltip("Blade angle = hand angle x this. Above 1 the tip leads the hand and the cut gets a wider arc.")]
        public float BladeLead = 1.3f;
        [Tooltip("Aim the attack starts from when Attack is pressed: a low point forward, close to the guard.")]
        public Vector2 AttackStartAim = new Vector2(0f, -0.3f);
        [Tooltip("Aim units per second. 2 units is a full side-to-side sweep. Caps blade speed.")]
        public float MaxAimSpeed = 6f;
        [Tooltip("Degrees the chest turns with the aim at aim.x = +-1.")]
        public float ChestTwist = 25f;

        [Header("Motion")]
        [Tooltip("Seconds to blend from one state's pose into the next. Shorter makes the change of pose itself a blow.")]
        public float TransitionTime = 0.25f;
        [Tooltip("How quickly the edge turns into the direction the blade is travelling (1/s).")]
        public float EdgeSharpness = 18f;
        [Tooltip("Degrees the arm may aim ahead of where the pelvis really points while the body is still turning.")]
        public float MaxAimLead = 45f;
        [Tooltip("Degrees per second the aim frame may turn. Keeps a flick of the facing direction from being a full-speed cut.")]
        public float AimTurnRate = 240f;
        [Tooltip("After a knockdown the arm first comes back to hanging at the side; give up waiting after this many seconds.")]
        public float RehangTimeout = 2f;
        [Tooltip("Where the elbow goes, in the aim frame: down, out to the right and a little back.")]
        public Vector3 ElbowPole = new Vector3(0.6f, -1f, -0.4f);

        [Header("Drives (N*m/rad and N*m*s/rad at full strength)")]
        public float ShoulderSpring = 1000f;
        public float ShoulderDamper = 45f;
        public float ElbowSpring = 700f;
        public float ElbowDamper = 30f;
        public float WristSpring = 350f;
        public float WristDamper = 10f;

        [Header("Balance")]
        [Tooltip("Below this ragdoll Strength the arm is not driven (state Disabled).")]
        public float MinStrength = 0.15f;
        [Tooltip("When true the blade deals damage only in the Attack state (attack button held), once the " +
                 "blend into the attack pose has finished.")]
        public bool DamageOnlyWhileAttacking = true;
        [Tooltip("Attack gate: below this ragdoll Strength an attack is not possible. Attack held falls back to Guard " +
                 "(the blade harmless), and once Strength is back the attack begins afresh, with the usual harmless blend " +
                 "into the attack pose. A hit staggers (Health), so a hit breaks off an attack for a moment. " +
                 "0 (or anything at or below MinStrength) turns the gate off.")]
        [Range(0f, 1f)] public float AttackMinStrength = 0.8f;

        [Header("Rebound")]
        [Tooltip("While the sword rebounds (Sword.ReboundTimeLeft, after a blow on another sword) the arm's and wrist's " +
                 "drives are multiplied by this. 1: the arm is not weakened (the blade is still harmless).")]
        [Range(0f, 1f)] public float ReboundDriveFactor = 0.25f;

        [Header("Committed combat")]
        [Tooltip("Taken from CombatSettings when the component awakes.")]
        public CombatMode Mode;
        [Tooltip("The swings, pauses, turning and parry. This arm's own copy.")]
        public SwingTuning SwingRules;
        [Tooltip("How fast this wielder swings (1: as SwingRules and the weapon say).")]
        public float SwingSpeed = 1f;
        [Tooltip("Times the damage of this wielder's blows, whatever it holds (1: as the weapon says). A run's upgrade.")]
        public float StrikeBonus = 1f;
        [Tooltip("Times what this wielder's blows on a weapon or a shield take from that guard and from the poise behind it (1: as the weapon says). A run's upgrade.")]
        public float GuardBreakBonus = 1f;
        [Tooltip("Times what a blow on this wielder's own weapon or shield takes from its guard (1: as the weapon says). A run's upgrade.")]
        public float GuardWearFactor = 1f;
        /// <summary>A factor on the blow's damage for this moment only (a run's cards: a riposte, fury; PlayerMoves sets it). 1 without them.</summary>
        [System.NonSerialized] public float MomentBonus = 1f;
        [Tooltip("Parry opponents' swings while Attack is not held.")]
        public bool AutoParry = true;
        [Tooltip("The share of opponents' swings it reacts to.")]
        [Range(0f, 1f)] public float ParryChance = 1f;
        [Tooltip("How much further than SwingRules.ParryFrom (in the opponent's progress) a swing has to be before it is answered, " +
                 "and how much that varies from swing to swing. 0, as for a player: at once.")]
        public float ParryLate, ParryLateSpread;

        [Tooltip("The shield and the arm that carries it. This arm's own copy.")]
        public ShieldTuning ShieldRules;

        [Header("Input")]
        [Tooltip("Seconds without a Submit after which Attack and Block count as released (0 = never). " +
                 "Covers a disabled controller or a dropped input stream. A single long frame never " +
                 "releases them: a frame must also have passed without a Submit.")]
        public float InputTimeout = 0.25f;

        public SwordArmState State { get; private set; } = SwordArmState.Disabled;
        public Sword Sword { get; private set; }
        /// <summary>On the left arm; null without one.</summary>
        public Shield Shield { get; private set; }
        /// <summary>What it holds. Set with <see cref="Equip"/>.</summary>
        public Loadout Loadout { get; private set; }
        /// <summary>Raised after another weapon or shield was taken in hand: <see cref="Sword"/> and <see cref="Shield"/> are new.</summary>
        public event System.Action Rearmed;
        /// <summary>
        /// It has let go of what it held (<see cref="LetGo"/>): <see cref="Sword"/> and
        /// <see cref="Shield"/> are still there, as everything that reads them expects, but
        /// nobody sees or touches them. Ends when the character gets up again or is given something.
        /// </summary>
        public bool EmptyHanded { get; private set; }
        /// <summary>Raised by <see cref="LetGo"/>.</summary>
        public event System.Action HandsEmptied;
        /// <summary>What it holds, or will as soon as it can (<see cref="Want"/>).</summary>
        public Loadout Wanted => _wanted;
        /// <summary>Standing, not in the middle of a swing and with nothing to parry: it may take something else in hand now.</summary>
        public bool CanChangeHands => _initialized && isActiveAndEnabled && !EmptyHanded && !Swing.IsSwinging && Parrying == SwingKind.None && !_rehanging &&
                                      !_ragdoll.IsLimp && _ragdoll.Strength >= AttackMinStrength && (_health == null || !_health.IsDead);

        /// <summary>
        /// True while Attack is held but not allowed: Strength is below <see cref="AttackMinStrength"/>
        /// (the arm is in Guard, or Block if that is held).
        /// </summary>
        public bool AttackGated { get; private set; }

        /// <summary>
        /// Committed mode: how much the guard can still take, 0..1. A blow on this arm's sword
        /// takes some of it (<see cref="AbsorbBlow"/>), it weakens the arm in guard and block, and
        /// comes back with time. At nearly nothing the guard is broken (<see cref="GuardBroken"/>).
        /// </summary>
        public float GuardStability { get; private set; } = 1f;
        /// <summary>Committed mode: the swing under way and the pauses between swings. Null before <see cref="EnsureInitialized"/>.</summary>
        public CommittedSwing Swing { get; private set; }

        Stance _stance;
        /// <summary>How this wielder holds itself (Committed mode; a player's path). Kept across a new weapon; Normal without a swing.</summary>
        public Stance Stance
        {
            get => _stance;
            set { _stance = value; if (Swing != null) Swing.Stance = value; }
        }
        public bool IsSwinging => Swing != null && Swing.IsSwinging;
        /// <summary>The automatic parry is up, against this kind of swing (None: it is not).</summary>
        public SwingKind Parrying { get; private set; }
        /// <summary>Committed mode: swings it has answered with a parry so far.</summary>
        public int Parries { get; private set; }
        /// <summary>Committed mode: blows on this arm's sword so far.</summary>
        public int BlowsAbsorbed { get; private set; }

        /// <summary>Committed mode: degrees per second the body may be turned right now. 0 once a swing can no longer be steered.</summary>
        public float TurnRate
        {
            get
            {
                float carried = Shield != null ? ShieldRules.TurnFactor : 1f;
                if (!IsSwinging) return SwingRules.IdleTurnRate * carried;
                if (Swing.SteeringLocked) return 0f;
                return carried * SwingRules.AttackTurnRate * (1f - SwingRules.AttackTurnFade * Swing.Progress) * Sword.Stats.TurnFactor;
            }
        }

        /// <summary>Committed mode: the world direction (degrees) the swing under way is aimed along.</summary>
        public float SwingYaw => _swingYaw;

        /// <summary>No blocking until the stability is back (GuardTuning.RestoredAt).</summary>
        public bool GuardBroken { get; private set; }

        /// <summary>The aim in use right now (follows <see cref="AimTarget"/> at MaxAimSpeed).</summary>
        public Vector2 Aim { get; private set; }

        /// <summary>
        /// Where the aim is heading, clamped to [-1, 1] on both axes. Submit moves it by AimDelta;
        /// AI and tests may also set it directly. It is reset to AttackStartAim each time an attack
        /// begins, unless it was set since the previous physics step (so Attack can be pressed and
        /// the aim chosen together).
        /// </summary>
        public Vector2 AimTarget
        {
            get => _aimTarget;
            set
            {
                _aimTarget = ClampAim(value);
                _aimTargetSet = true;
            }
        }

        /// <summary>World position the hand is being driven to (for gizmos and tests).</summary>
        public Vector3 HandTarget { get; private set; }

        /// <summary>World direction the blade is being driven to point in.</summary>
        public Vector3 BladeTarget { get; private set; }

        ActiveRagdoll _ragdoll;
        ProceduralGait _gait;
        Health _health;
        BodyPart _chest, _upper, _fore, _upperLeft, _foreLeft;
        float _upperLength, _foreLength;
        float _upperSpring0, _upperDamper0, _foreSpring0, _foreDamper0;
        ConfigurableJoint _secondGrip; // the left hand on a two-handed weapon; null with any other
        float _gripHold;            // 0..1: how firmly it holds
        float _upperLeftSpring0, _upperLeftDamper0, _foreLeftSpring0, _foreLeftDamper0;
        Vector3 _shieldHand;        // in the shield arm's aim frame
        Loadout _wanted;
        bool _initialized;

        bool _attack, _block;
        bool _thrust, _heavy, _hasAim;
        Vector3 _aimPoint;
        float _swingYaw;            // world yaw the swing under way is aimed along
        float _parryHold;           // seconds the parry stays up without a threat
        SwingKind _posedAgainst;    // Parrying in the last step
        readonly Judgement[] _judged = new Judgement[8]; // the opponents' swings it has decided about
        int _nextJudgement;

        struct Judgement
        {
            public SwordArmController Arm;
            public int Swing;
            public bool Parry;
            public float From; // the opponent's progress at which it is answered
        }

        uint _parryRandom = 2463534242u;
        float _sinceSubmit = float.PositiveInfinity; // simulated seconds since the last Submit
        int _submitFrame = -2; // Time.frameCount at the last Submit from outside the fixed step (-2: none)
        Vector2 _pendingAimDelta;
        Vector2 _aimTarget;
        bool _aimTargetSet; // AimTarget written from outside since the last FixedUpdate

        // Current pose in the aim frame, and the pose the running transition started from.
        Vector3 _hand, _blade, _fromHand, _fromBlade;
        Vector3 _edge = Vector3.up;
        Vector3 _lastTip;
        float _blend = 1f;
        float _twist;
        float _frameYaw;
        bool _frameValid;
        // True from leaving Disabled until the arm hangs at the side again (see Rehang in FixedUpdate).
        bool _rehanging = true;
        float _rehangTime;
        bool _wasRebounding;

        bool Committed => Mode == CombatMode.Committed;

        void Awake()
        {
            Mode = CombatSettings.CurrentMode;
            SwingRules = CombatSettings.Active.Swings.Clone();
            ShieldRules = CombatSettings.Active.Shield.Clone();
        }

        /// <summary>
        /// Take this in hand, now. Before <see cref="EnsureInitialized"/>: what it will build.
        /// The FreeAim mode has the sword only (<see cref="Loadouts.InMode"/>), unless
        /// <paramref name="asTold"/>: a network client shows what the host's character holds,
        /// whatever its own mode is.
        /// </summary>
        public void Equip(Loadout loadout, bool asTold = false)
        {
            if (!asTold) loadout = Loadouts.InMode(loadout, Mode);
            _wanted = loadout;
            if (loadout == Loadout) return;
            Loadout = loadout;
            if (_initialized) Rearm();
        }

        /// <summary>
        /// As <see cref="Equip"/>, but as a person would: when it stands, is not in the middle of
        /// a swing and has nothing to parry. May be called every frame. Afterwards it takes a
        /// moment before it can attack (SwingTuning.SwapLockSeconds).
        /// </summary>
        public void Want(Loadout loadout) => _wanted = Loadouts.InMode(loadout, Mode);

        /// <summary>
        /// The hands open (a character that dies and whose weapon is to lie on the floor from now
        /// on): what it held is neither seen nor touched any more. What falls instead is made by
        /// whoever asked (<see cref="ItemField"/>).
        /// </summary>
        public void LetGo()
        {
            if (!EnsureInitialized() || EmptyHanded) return;
            EmptyHanded = true;
            Sword.CanDamage = false;
            KeepHandsEmpty();
            HandsEmptied?.Invoke();
        }

        /// <summary>After somebody switched all the renderers of this body on: what it has let go of stays unseen.</summary>
        public void KeepHandsEmpty()
        {
            if (!EmptyHanded) return;
            foreach (var c in Sword.GetComponentsInChildren<Collider>()) c.enabled = false;
            foreach (var r in Sword.GetComponentsInChildren<Renderer>())
                if (r.name != SwordBuilder.HandName) r.enabled = false;
            if (Shield != null) Shield.gameObject.SetActive(false);
        }

        /// <summary>The weapon's place and motion, and the shield's (if there is one), as bodies that fall from here would begin.</summary>
        public ItemPose WeaponPose => new ItemPose
        {
            Position = Sword.Body.position, Rotation = Sword.Body.rotation, Velocity = Sword.Body.linearVelocity, Spin = Sword.Body.angularVelocity,
        };
        public ItemPose ShieldPose => Shield != null ? Shield.Pose : WeaponPose;

        /// <summary>After <see cref="LetGo"/>: holds the same again, made anew.</summary>
        public void TakeUpAgain()
        {
            if (EmptyHanded) Rearm();
        }

        void Rearm()
        {
            EmptyHanded = false;
            var old = Sword;
            var pointing = old.Body.rotation;
            _ragdoll.UnregisterAttachment(old.Body); // its weight is off at once, not when it is destroyed
            old.Wielder = null;
            old.gameObject.SetActive(false);
            Destroy(old.gameObject);
            if (Shield != null)
            {
                Shield.Remove();
                Shield = null;
                LetGoOfShieldArm();
            }
            if (_secondGrip != null)
            {
                _secondGrip = null; // it was on the old weapon
                LetGoOfShieldArm();
            }
            InAWall = false;
            TakeInHand(pointing);
            Swing.Rearm(Sword.Stats, SwingRules.SwapLockSeconds);
            Parrying = SwingKind.None;
            _parryHold = 0f;
            Rearmed?.Invoke();
        }

        /// <summary>The left arm is the gait's again, as strong as it was.</summary>
        void LetGoOfShieldArm()
        {
            _upperLeft.BaseSpring = _upperLeftSpring0; _upperLeft.BaseDamper = _upperLeftDamper0;
            _foreLeft.BaseSpring = _foreLeftSpring0; _foreLeft.BaseDamper = _foreLeftDamper0;
            if (_gait != null) _gait.LeftArmOverridden = false;
        }

        /// <summary>Makes the weapon and the shield of <see cref="Loadout"/>. The shield first: the weapon then knows to pass it by.</summary>
        void TakeInHand(Quaternion? pointing)
        {
            if (Loadout.HasShield())
            {
                // It is strapped on so that it looks straight ahead when the arm is up in the middle pose.
                SolveArm(ShieldRules.LeftHand, ShieldRules.ElbowPole, _upperLength, _foreLength, out _, out var forearm);
                var normal = Quaternion.Inverse(forearm) * Vector3.forward;
                normal.y = 0f; // across the bone
                Shield = Shield.Build(this, _ragdoll, ShieldRules, normal.normalized);
                _shieldHand = HangingHand;
            }
            // A long weapon made where a short one pointed may go through a wall, and hold its wielder there like a nail.
            float length = Weapons.Of(Loadout.Weapon()).Length;
            var from = pointing ?? _fore.Body.rotation;
            if (length > WeaponSpec.LongFrom && ThroughAWall(_fore.Body.position + _fore.Body.rotation * SwordBuilder.GripOnForearm, from * Vector3.forward, length)) pointing = Upright(from);
            Sword = Weapons.Build(Loadout.Weapon(), _ragdoll, pointing);
            Sword.Arm = this;
            Sword.Mode = Mode;
            if (Handling != null) TakeInBothHands();
        }

        readonly RaycastHit[] _wallHits = new RaycastHit[8];
        int _wallCheck, _throughFor;

        /// <summary>Something that does not move (a wall, a pillar, a closed door) between the hand and nearly the end of a weapon.</summary>
        bool ThroughAWall(Vector3 hand, Vector3 along, float length)
        {
            int bodies = LayerMask.NameToLayer(ActiveRagdoll.BodyLayerName);
            int mask = Physics.DefaultRaycastLayers;
            if (bodies >= 0) mask &= ~(1 << bodies);
            int n = gameObject.scene.GetPhysicsScene().Raycast(hand, along, _wallHits, length - 0.15f, mask, QueryTriggerInteraction.Ignore);
            bool through = false;
            for (int i = 0; i < n; i++)
            {
                var body = _wallHits[i].rigidbody;
                through |= body == null || body.isKinematic;
                _wallHits[i] = default;
            }
            return through;
        }

        /// <summary>Pointing up, and a little the way it points now: there is no ceiling anywhere.</summary>
        static Quaternion Upright(Quaternion now)
        {
            var ahead = now * Vector3.forward;
            ahead.y = 0f;
            return Quaternion.LookRotation(Vector3.up + 0.15f * ahead, -ahead.normalized + 0.01f * Vector3.right);
        }

        /// <summary>
        /// However it came there: a long weapon that is through a wall touches nothing (and hurts
        /// nobody) until the arm has drawn it out again. Solid, it would be pushed out on whichever
        /// side is nearer, and take the hand along.
        /// </summary>
        void KeepOutOfWalls()
        {
            if (Sword.Spec == null || !Sword.Spec.IsLong || EmptyHanded || ++_wallCheck % 4 != 0) return;
            var body = Sword.Body;
            // (From the chest to the hand as well: a ray that begins inside a wall does not see it.)
            var chest = _chest.Body.position;
            var toHand = body.position - chest;
            bool through = ThroughAWall(body.position, body.rotation * Vector3.forward, Sword.Length) || ThroughAWall(chest, toHand.normalized, toHand.magnitude + 0.15f);
            _throughFor = through == InAWall ? 0 : _throughFor + 1;
            if (_throughFor < 2) return;
            _throughFor = 0;
            InAWall = through;
            foreach (var c in Sword.GetComponentsInChildren<Collider>()) c.enabled = !through;
        }
        /// <summary>The long weapon in hand is through a wall just now, and touches nothing.</summary>
        public bool InAWall { get; private set; }

        /// <summary>How the weapon in hand is carried and swung if it takes both hands; null for one hand.</summary>
        WeaponHandling Handling => Sword != null && Sword.Spec != null ? Sword.Spec.TwoHanded : null;

        // The left hand holds like a hand, not like a bolt: pulled towards its place on the shaft
        // with so much a metre and never more than this, and it slides along it rather than tear.
        const float GripSpring = 3500f, GripDamper = 120f, GripSlideSpring = 900f, GripStrongest = 450f;

        void TakeInBothHands()
        {
            var joint = _secondGrip = Sword.gameObject.AddComponent<ConfigurableJoint>();
            joint.connectedBody = _foreLeft.Body;
            joint.autoConfigureConnectedAnchor = false;
            joint.anchor = new Vector3(0f, 0f, Handling.SecondGrip);
            joint.connectedAnchor = SwordBuilder.GripOnForearm;
            joint.axis = Vector3.forward; // its x: along the weapon
            joint.secondaryAxis = Vector3.up;
            joint.xMotion = joint.yMotion = joint.zMotion = ConfigurableJointMotion.Free;
            joint.angularXMotion = joint.angularYMotion = joint.angularZMotion = ConfigurableJointMotion.Free;
            joint.enablePreprocessing = false;
            joint.enableCollision = false;
            _gripHold = 0f;
            HoldSecondGrip();
        }

        void HoldSecondGrip()
        {
            JointDrive Drive(float spring) => new JointDrive { positionSpring = spring * _gripHold, positionDamper = GripDamper * _gripHold, maximumForce = GripStrongest * _gripHold };
            _secondGrip.xDrive = Drive(GripSlideSpring);
            _secondGrip.yDrive = _secondGrip.zDrive = Drive(GripSpring);
        }

        /// <summary>Metres between the left hand and its place on a two-handed weapon; 0 with any other.</summary>
        public float SecondGripOff => _secondGrip == null ? 0f
            : Vector3.Distance(_foreLeft.Body.position + _foreLeft.Body.rotation * SwordBuilder.GripOnForearm, Sword.Body.position + Sword.Body.rotation * _secondGrip.anchor);

        /// <summary>The left arm reaches for its place on the weapon, where the weapon is to be.</summary>
        void PoseSecondHand(Quaternion frame, float dt)
        {
            float drive = Mathf.Lerp(Sword.GuardRules.WeakestDrive, 1f, GuardStability);
            _upperLeft.BaseSpring = ShoulderSpring * drive; _upperLeft.BaseDamper = ShoulderDamper * drive;
            _foreLeft.BaseSpring = ElbowSpring * drive; _foreLeft.BaseDamper = ElbowDamper * drive;

            var across = Quaternion.Inverse(frame) * (_upper.Body.position - _upperLeft.Body.position);
            var goal = _rehanging ? HangingHand : across + _hand + _blade * Handling.SecondGrip;
            SolveArm(goal, new Vector3(-ElbowPole.x, ElbowPole.y, ElbowPole.z), _upperLength, _foreLength, out var upperRot, out var foreRot);
            float bend = Quaternion.Angle(upperRot, foreRot);
            var foreNow = Quaternion.Inverse(_upperLeft.Body.rotation) * _foreLeft.Body.rotation * Vector3.down;
            float elbowNow = Vector3.SignedAngle(Vector3.down, new Vector3(0f, foreNow.y, foreNow.z), Vector3.right);
            _ragdoll.SetTargetPose(BodyPartId.UpperArmL, Quaternion.Inverse(_chest.Body.rotation) * (frame * upperRot));
            _ragdoll.SetTargetPose(BodyPartId.LowerArmL, Quaternion.Euler(-Mathf.Min(bend, 170f - elbowNow), 0f, 0f));
            _gripHold = _rehanging ? 0f : Mathf.MoveTowards(_gripHold, 1f, dt / 0.4f);
            HoldSecondGrip();
        }

        Vector3 GuardHandNow => Handling != null ? Handling.GuardHand : GuardHand;
        Vector3 GuardBladeNow => (Handling != null ? Handling.GuardBlade : GuardBlade).normalized;

        /// <summary>Committed mode: a blow of this impact (m/s, as DamageTuning.Impact) has landed on this arm's sword or shield.</summary>
        public void AbsorbBlow(float impact, bool onShield = false)
        {
            if (!Committed || Sword == null) return;
            BlowsAbsorbed++;
            if (onShield) impact *= ShieldRules.DrainFactor;
            else impact *= Sword.Stats.GuardWear;
            impact *= GuardWearFactor;
            GuardStability = Mathf.Max(0f, GuardStability - impact * Sword.GuardRules.DrainPerImpact);
            if (GuardStability <= Sword.GuardRules.BrokenAt) GuardBroken = true;
        }

        /// <summary>
        /// A kick on whoever holds this: its guard is broken at once, as if worn through (it comes back
        /// as a worn guard does). The Committed mode only. True if it was whole before.
        /// </summary>
        public bool BreakGuard()
        {
            if (!Committed || Sword == null) return false;
            bool was = !GuardBroken;
            GuardStability = 0f;
            GuardBroken = true;
            _parryHold = 0f;
            Parrying = SwingKind.None;
            return was;
        }

        /// <summary>Back to life with everything whole: the guard too.</summary>
        void OnRevived()
        {
            GuardStability = 1f;
            GuardBroken = false;
            _parryHold = 0f;
            if (Swing != null) Swing.Reset();
            TakeUpAgain();
        }

        /// <summary>Committed mode, once per physics step. Returns the factor on the arm's drives.</summary>
        float RecoverGuard(float dt)
        {
            var rules = Sword.GuardRules;
            GuardStability = Mathf.MoveTowards(GuardStability, 1f, rules.RegenPerSecond * dt);
            if (GuardBroken && GuardStability >= rules.RestoredAt) GuardBroken = false;
            return State == SwordArmState.Attack ? 1f : Mathf.Lerp(rules.WeakestDrive, 1f, GuardStability);
        }

        Vector3 HangingHand => new Vector3(0f, -(_upperLength + _foreLength) * 0.97f, 0.03f);

        /// <summary>
        /// Latch the held buttons and add the aim delta. Call from Update or FixedUpdate, any number
        /// of times per physics step: buttons take the latest value, deltas add up until the next
        /// FixedUpdate consumes them. Deltas only count while Attack is held. Without a Submit for
        /// <see cref="InputTimeout"/> seconds of simulation, and for at least one whole frame, both
        /// buttons count as released.
        /// </summary>
        public void Submit(in SwordArmInput input)
        {
            _attack = input.Attack;
            _block = input.Block;
            _thrust = input.Thrust;
            _heavy = input.Heavy;
            _hasAim = input.HasAim;
            _aimPoint = input.AimPoint;
            if (input.Attack) _pendingAimDelta += input.AimDelta;
            _sinceSubmit = 0f;
            // Only a Submit from Update needs the frame guard below; one from the fixed step is
            // repeated by every catch-up step of a long frame anyway.
            _submitFrame = Time.inFixedTimeStep ? -2 : Time.frameCount;
        }

        /// <summary>
        /// Build the sword and take over the right arm. Runs by itself in Start; call it earlier if
        /// you need <see cref="Sword"/> right after AddComponent. False until the ragdoll has its bones.
        /// </summary>
        public bool EnsureInitialized()
        {
            if (_initialized) return true;
            if (_ragdoll == null) _ragdoll = GetComponent<ActiveRagdoll>();
            if (_ragdoll == null || _ragdoll.Parts == null || _ragdoll.Parts.Length == 0) return false;

            _gait = GetComponent<ProceduralGait>();
            _chest = _ragdoll.Part(BodyPartId.Chest);
            _upper = _ragdoll.Part(BodyPartId.UpperArmR);
            _fore = _ragdoll.Part(BodyPartId.LowerArmR);
            _upperLeft = _ragdoll.Part(BodyPartId.UpperArmL);
            _foreLeft = _ragdoll.Part(BodyPartId.LowerArmL);

            _upperLength = Vector3.Distance(_upper.transform.position, _fore.transform.position);
            _foreLength = SwordBuilder.GripOnForearm.magnitude;

            _upperLeftSpring0 = _upperLeft.BaseSpring; _upperLeftDamper0 = _upperLeft.BaseDamper;
            _foreLeftSpring0 = _foreLeft.BaseSpring; _foreLeftDamper0 = _foreLeft.BaseDamper;
            TakeInHand(null);
            Swing = new CommittedSwing(SwingRules, Sword.Stats) { Stance = _stance };

            _upperSpring0 = _upper.BaseSpring; _upperDamper0 = _upper.BaseDamper;
            _foreSpring0 = _fore.BaseSpring; _foreDamper0 = _fore.BaseDamper;

            // The sword is built where the arm is now: hanging, blade forward. The first Enter blends from there.
            _hand = _fromHand = HangingHand;
            _blade = _fromBlade = Vector3.forward;
            _lastTip = _hand + _blade * Sword.Length;
            _aimTarget = Aim = AttackStartAim;
            _initialized = true;
            return true;
        }

        void Start() => EnsureInitialized();

        void OnDisable()
        {
            if (!_initialized) return;
            // Hand the arm back the way step 1 had it.
            _upper.BaseSpring = _upperSpring0; _upper.BaseDamper = _upperDamper0;
            _fore.BaseSpring = _foreSpring0; _fore.BaseDamper = _foreDamper0;
            if (_gait != null) _gait.RightArmOverridden = false;
            if (Shield != null || _secondGrip != null) LetGoOfShieldArm();
            if (_secondGrip != null)
            {
                _gripHold = 0f;
                HoldSecondGrip();
            }
            if (Sword != null)
            {
                Sword.CanDamage = false;
                Sword.SetWristDrive(0f, WristDamper * 0.08f);
            }
            State = SwordArmState.Disabled;
            Swing.Break();
            Parrying = SwingKind.None;
        }

        void OnDestroy()
        {
            // The sword is a separate object under the ragdoll root; it goes with its arm.
            // (Sword.OnDestroy gives the wielder its mass back.)
            if (_health != null) _health.Revived -= OnRevived;
            if (Sword != null) Destroy(Sword.gameObject);
        }

        void FixedUpdate()
        {
            // Only an AimTarget written since the previous step survives the start of an attack.
            bool aimTargetSet = _aimTargetSet;
            _aimTargetSet = false;
            if (!EnsureInitialized()) return;
            float dt = Time.fixedDeltaTime;
            float strength = _ragdoll.Strength;
            if (_gait == null) _gait = GetComponent<ProceduralGait>(); // may have been added later
            if (_wanted != Loadout && CanChangeHands) Equip(_wanted);

            // Input that stopped arriving (controller disabled, control handed over, stream dropped)
            // must not hold the buttons forever. Simulated time alone is not enough: a long frame (a
            // hitch, up to Time.maximumDeltaTime) runs many catch-up steps before the Update that
            // submits again, and must not release a held attack or block. So the timeout also needs
            // a whole frame to have gone by without a Submit (a Submit in frame N's Update is
            // followed by frame N+1's steps; only from frame N+2 on has the controller missed one).
            _sinceSubmit += dt;
            if (InputTimeout > 0f && _sinceSubmit > InputTimeout && Time.frameCount > _submitFrame + 1)
            {
                _attack = _block = _thrust = _heavy = false;
                _pendingAimDelta = Vector2.zero;
            }

            // Rebound (a blow that landed on another sword): the arm goes weak and the blade is
            // harmless while it lasts (Sword also refuses to hurt). When it is over the blade does
            // not come live at once: the arm, pushed off its pose, would whip back into it at
            // cutting speed. In Attack it first goes through the usual harmless blend again (to
            // the pose it is in now, so nothing visibly jumps).
            KeepOutOfWalls();
            bool rebounding = Sword.IsRebounding;
            float drive = rebounding ? Mathf.Clamp01(ReboundDriveFactor) : 1f;
            if (_wasRebounding && !rebounding && State == SwordArmState.Attack)
            {
                _fromHand = _hand;
                _fromBlade = _blade;
                _blend = 0f;
            }
            _wasRebounding = rebounding;
            if (_health == null)
            {
                _health = GetComponent<Health>(); // may have been added later
                if (_health != null) _health.Revived += OnRevived;
            }
            bool steady = _health == null || _health.PoiseAllowsAttack;
            if (Committed) drive *= RecoverGuard(dt);

            // Stronger drives on the arm that carries the sword. (The reaction of a swing is taken by
            // the ragdoll's own facing hold, ActiveRagdoll.TurnFrequency; there is no separate brace.)
            _upper.BaseSpring = ShoulderSpring * drive; _upper.BaseDamper = ShoulderDamper * drive;
            _fore.BaseSpring = ElbowSpring * drive; _fore.BaseDamper = ElbowDamper * drive;
            // The wrist is not one of the ragdoll's bones, so it follows Strength here (same curve as BodyPart).
            float wrist = Handling != null ? Handling.Wrist : 1f;
            Sword.SetWristDrive(WristSpring * strength * drive * wrist, Mathf.Lerp(WristDamper * 0.08f, WristDamper, strength) * drive * wrist);

            bool active = !_ragdoll.IsLimp && strength > MinStrength;
            if (_gait != null) _gait.RightArmOverridden = active;
            if (_gait != null && (Shield != null || _secondGrip != null)) _gait.LeftArmOverridden = active;

            // Attack gate: too shaken to attack (a hit staggered it, or it is still getting up).
            // Attack held then means Guard; the attack begins afresh once Strength is back.
            bool block = _block && !GuardBroken;
            AttackGated = active && _attack && !block && (strength < AttackMinStrength || !steady);
            var next = !active ? SwordArmState.Disabled
                : block ? SwordArmState.Block
                : _attack && !AttackGated ? SwordArmState.Attack
                : SwordArmState.Guard;
            bool began = false;
            if (Committed) next = StepCommitted(active, rebounding, strength, dt, out began);
            // A parry that turns from one swing to another of another kind goes over to the other pose, it does not jump there.
            bool turned = Committed && next == SwordArmState.Block && State == SwordArmState.Block && Parrying != _posedAgainst;
            if (next != State || began || turned) Enter(next, aimTargetSet);
            _posedAgainst = Parrying;
            // Only a deliberate attack hurts: moving between poses (to guard, to block, getting up,
            // and from guard into the attack's start pose) swings the blade fast enough to count as
            // a hit otherwise. So in Attack the blade is harmless until that entry blend is done.
            Sword.CanDamage = active && !rebounding && strength >= AttackMinStrength
                && (!DamageOnlyWhileAttacking || (State == SwordArmState.Attack && _blend >= 1f));
            if (Committed)
            {
                Sword.CanDamage = active && !rebounding && Swing.IsLive;
                Sword.StrikeMultiplier = Swing.DamageMultiplier * Sword.Stats.StrengthOf(Swing.Kind) * StrikeBonus * MomentBonus;
                Sword.StrikeKind = Swing.Kind;
            }

            if (!active)
            {
                _pendingAimDelta = Vector2.zero;
                _frameValid = false;
                if (_secondGrip != null && _gripHold > 0f)
                {
                    _gripHold = 0f; // a limp hand lets go
                    HoldSecondGrip();
                }
                return;
            }

            // --- aim ---
            if (State == SwordArmState.Attack) _aimTarget = ClampAim(_aimTarget + _pendingAimDelta);
            _pendingAimDelta = Vector2.zero;
            if (!Committed) Aim = Vector2.MoveTowards(Aim, _aimTarget, MaxAimSpeed * dt);

            // --- where this state wants the hand and the blade (aim frame) ---
            Vector3 hand, blade, edgeHint;
            switch (State)
            {
                case SwordArmState.Attack:
                    if (Committed) SwingPose(out hand, out blade);
                    else AttackPose(Aim, out hand, out blade);
                    edgeHint = _edge; // follows the motion, below
                    break;
                case SwordArmState.Block:
                    hand = BlockHand;
                    blade = BlockBlade.normalized;
                    edgeHint = Vector3.forward; // edge towards the opponent
                    if (Committed && Shield != null)
                    {
                        // The shield parries; the weapon stays where it is.
                        hand = GuardHandNow;
                        blade = GuardBladeNow;
                        edgeHint = Vector3.up;
                    }
                    else if (Committed) ParryPose(Parrying, out hand, out blade);
                    break;
                default:
                    hand = GuardHandNow;
                    blade = GuardBladeNow;
                    edgeHint = Vector3.up; // edge in the vertical plane
                    break;
            }

            if (InAWall)
            {
                // Up, where there is no wall: the pose it has may well point through this one.
                hand = new Vector3(-0.2f, -0.25f, 0.2f);
                blade = new Vector3(0f, 1f, 0.08f).normalized;
            }

            // Rehang: a joint drive always takes the shortest rotation to its target. After a fall
            // the arm can lie more than half a turn away from a raised pose, and the short way round
            // then runs into the joint limit and stays there. The hanging pose can be reached from
            // anywhere inside the limits, so go there first and only then start the blend.
            if (_rehanging)
            {
                _fromHand = HangingHand;
                _fromBlade = Vector3.forward;
                _blend = 0f;
                _rehangTime += dt;
            }
            else
            {
                float transition = Committed && State == SwordArmState.Block ? SwingRules.ParryBlendSeconds : TransitionTime;
                _blend = Mathf.MoveTowards(_blend, 1f, dt / Mathf.Max(0.01f, transition));
                // A swing's pose already begins where the arm was.
                if (Committed && State == SwordArmState.Attack) _blend = 1f;
            }
            float t = Mathf.SmoothStep(0f, 1f, _blend);
            _hand = Vector3.Lerp(_fromHand, hand, t);
            _blade = Vector3.Slerp(_fromBlade, blade, t).normalized;

            // Edge alignment: while attacking, turn the edge into the direction the tip is travelling
            // across the blade. The sword has two edges, so never flip by more than a quarter turn.
            var tip = _hand + _blade * Sword.Length;
            if (State == SwordArmState.Attack)
            {
                var travel = (tip - _lastTip) / dt;
                travel -= _blade * Vector3.Dot(travel, _blade);
                if (travel.sqrMagnitude > 1f) edgeHint = travel.normalized;
            }
            _lastTip = tip;
            if (Vector3.Dot(edgeHint, _edge) < 0f) edgeHint = -edgeHint;
            _edge = Vector3.Slerp(_edge, edgeHint, 1f - Mathf.Exp(-EdgeSharpness * dt)).normalized;

            // --- aim frame -> joint targets ---
            var frame = IsSwinging
                ? AimFrame(dt, Quaternion.Euler(0f, _swingYaw, 0f) * Vector3.forward, SwingRules.SteerArc)
                : AimFrame(dt, _ragdoll.FacingDirection, MaxAimLead);
            // Rigidbody pose, not Transform: the bones interpolate, so their Transforms lag a step.
            var shoulder = _upper.Body.position;

            SolveArm(_hand, ElbowPole, _upperLength, _foreLength, out var upperRot, out var foreRot);
            var swordRot = BladeRotation(_blade, _edge);

            // Upper arm: through the chest's real rotation, so the aim holds while the chest moves.
            // Forearm and wrist: relative to the pose of the bone above, so lag adds up along the
            // chain and the blade trails the hand like a whip instead of fighting it.
            var upperLocal = Quaternion.Inverse(_chest.Body.rotation) * (frame * upperRot);
            // The elbow is a hinge, so the same shortest-way problem can be solved exactly: never ask
            // for more than 170 degrees from where the forearm is now (it can be bent backwards).
            float bend = Quaternion.Angle(upperRot, foreRot);
            var foreNow = Quaternion.Inverse(_upper.Body.rotation) * _fore.Body.rotation * Vector3.down;
            float elbowNow = Vector3.SignedAngle(Vector3.down, new Vector3(0f, foreNow.y, foreNow.z), Vector3.right); // - = bent forwards
            float elbowGoal = -Mathf.Min(bend, 170f - elbowNow);
            _ragdoll.SetTargetPose(BodyPartId.UpperArmR, upperLocal);
            _ragdoll.SetTargetPose(BodyPartId.LowerArmR, Quaternion.Euler(elbowGoal, 0f, 0f));
            Sword.SetWristTarget(Quaternion.Inverse(foreRot) * swordRot);
            if (Shield != null) PoseShieldArm(frame, dt);
            else if (_secondGrip != null) PoseSecondHand(frame, dt);

            if (_rehanging)
            {
                var upperNow = Quaternion.Inverse(_chest.Body.rotation) * _upper.Body.rotation;
                bool hanging = Quaternion.Angle(upperNow, upperLocal) < 50f && Mathf.Abs(elbowNow - elbowGoal) < 50f;
                if (hanging || _rehangTime > RehangTimeout) _rehanging = false;
            }

            // Chest turns with the cut; the head stays on the opponent.
            float twistGoal = State == SwordArmState.Attack ? Aim.x * ChestTwist : 0f;
            _twist = Mathf.Lerp(_twist, twistGoal, 1f - Mathf.Exp(-12f * dt));
            var twist = Quaternion.Euler(0f, _twist, 0f);
            var untwist = Quaternion.Euler(0f, -_twist * 0.8f, 0f);
            if (_gait != null && _gait.isActiveAndEnabled)
            {
                // The gait rewrote these this step; add to them.
                _ragdoll.SetTargetPose(BodyPartId.Chest, twist * _ragdoll.GetTargetPose(BodyPartId.Chest));
                _ragdoll.SetTargetPose(BodyPartId.Head, untwist * _ragdoll.GetTargetPose(BodyPartId.Head));
            }
            else
            {
                _ragdoll.SetTargetPose(BodyPartId.Chest, twist);
                _ragdoll.SetTargetPose(BodyPartId.Head, untwist);
            }

            HandTarget = shoulder + frame * _hand;
            BladeTarget = frame * _blade;
        }

        /// <summary>The shield arm, posed as the sword arm is: low at the side, or up against the swing it parries.</summary>
        void PoseShieldArm(Quaternion frame, float dt)
        {
            var r = ShieldRules;
            float drive = Mathf.Lerp(Sword.GuardRules.WeakestDrive, 1f, GuardStability);
            _upperLeft.BaseSpring = r.ShoulderSpring * drive; _upperLeft.BaseDamper = r.ShoulderDamper * drive;
            _foreLeft.BaseSpring = r.ElbowSpring * drive; _foreLeft.BaseDamper = r.ElbowDamper * drive;

            // After a fall it hangs first, for the same reason as the other arm (see Rehang in FixedUpdate).
            var goal = _rehanging ? HangingHand : ShieldHand(Parrying);
            _shieldHand = _rehanging ? goal : Vector3.MoveTowards(_shieldHand, goal, r.HandSpeed * dt);
            SolveArm(_shieldHand, r.ElbowPole, _upperLength, _foreLength, out var upperRot, out var foreRot);
            float bend = Quaternion.Angle(upperRot, foreRot);
            var foreNow = Quaternion.Inverse(_upperLeft.Body.rotation) * _foreLeft.Body.rotation * Vector3.down;
            float elbowNow = Vector3.SignedAngle(Vector3.down, new Vector3(0f, foreNow.y, foreNow.z), Vector3.right);
            _ragdoll.SetTargetPose(BodyPartId.UpperArmL, Quaternion.Inverse(_chest.Body.rotation) * (frame * upperRot));
            _ragdoll.SetTargetPose(BodyPartId.LowerArmL, Quaternion.Euler(-Mathf.Min(bend, 170f - elbowNow), 0f, 0f));
        }

        Vector3 ShieldHand(SwingKind against)
        {
            switch (against)
            {
                case SwingKind.None: return ShieldRules.RestHand;
                case SwingKind.Backhand: return ShieldRules.RightHand;
                case SwingKind.Thrust: return ShieldRules.ThrustHand;
                case SwingKind.Heavy: return ShieldRules.HighHand;
                default: return ShieldRules.LeftHand;
            }
        }

        void Enter(SwordArmState next, bool keepAimTarget)
        {
            if (next == SwordArmState.Attack)
            {
                // Deltas submitted together with the press still count (added in FixedUpdate), and so
                // does an AimTarget set together with the press: the aim then heads there from the start.
                Aim = AttackStartAim;
                if (!keepAimTarget) _aimTarget = AttackStartAim;
            }
            if (State == SwordArmState.Disabled)
            {
                _rehanging = true;
                _rehangTime = 0f;
            }
            _fromHand = _hand;
            _fromBlade = _blade;
            _blend = 0f;
            State = next;
        }

        // ------------------------------------------------------------------ committed swings

        /// <summary>Degrees from where the pelvis points to the cursor, + right; 0 without a cursor.</summary>
        float CursorAngle(out float bodyYaw)
        {
            var body = _ragdoll.Pelvis.rotation * Vector3.forward;
            bodyYaw = Mathf.Atan2(body.x, body.z) * Mathf.Rad2Deg;
            if (!_hasAim) return 0f;
            var to = _aimPoint - _ragdoll.Pelvis.position;
            if (to.x * to.x + to.z * to.z < 0.01f) return 0f;
            return Mathf.DeltaAngle(bodyYaw, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg);
        }

        /// <summary>One step of the Committed mode: the swing, the parry, and the state they make.</summary>
        SwordArmState StepCommitted(bool active, bool rebounding, float strength, float dt, out bool began)
        {
            began = false;
            if (!active || rebounding)
            {
                Swing.Break();
                _parryHold = 0f;
                Parrying = SwingKind.None;
                if (!active) return SwordArmState.Disabled;
            }
            // Shaken by something other than a blow (a shove takes strength, not poise): no better than one that was hit.
            else if (strength < AttackMinStrength) Swing.Break();

            float angle = CursorAngle(out float bodyYaw);
            var request = new SwingRequest
            {
                Attack = _attack, Thrust = _thrust, Heavy = _heavy, CursorAngle = angle,
                CanBegin = !rebounding && !_rehanging && strength >= AttackMinStrength,
                Poise = _health != null ? _health.Poise : 1f,
                AttackPoise = _health != null ? _health.PoiseRules.AttackPoise : 0f,
            };
            began = Swing.Step(in request, Shield != null ? SwingSpeed * ShieldRules.SwingFactor : SwingSpeed, dt) == SwingEvent.Began;
            if (Swing.IsSwinging)
            {
                Parrying = SwingKind.None;
                _parryHold = 0f;
                // Steered until it is well under way; from then on it goes where it was aimed.
                if (!Swing.SteeringLocked)
                    _swingYaw = bodyYaw + Mathf.Clamp(angle, -SwingRules.SteerArc, SwingRules.SteerArc);
                return SwordArmState.Attack;
            }

            _parryHold = Mathf.Max(0f, _parryHold - dt);
            if (AutoParry && !_attack && !rebounding && !GuardBroken && !_rehanging && Swing.SinceAttack >= SwingRules.ParryAfterOwnAttack)
            {
                var threat = FindThreat();
                if (threat != null)
                {
                    if (Parrying == SwingKind.None) Parries++;
                    Parrying = threat.Swing.Kind;
                    _parryHold = SwingRules.ParryHoldSeconds;
                }
            }
            else
            {
                _parryHold = 0f;
            }
            if (_parryHold > 0f) return SwordArmState.Block;
            Parrying = SwingKind.None;
            return SwordArmState.Guard;
        }

        /// <summary>
        /// The nearest enemy whose swing has to be parried now: in front of this one, in range,
        /// aiming at it, with its swing in the dangerous part; and one this arm reacts to
        /// (<see cref="ParryChance"/>, decided once per swing). Not a friend's swing, though that
        /// may hurt too: two players fighting side by side would parry each other.
        /// </summary>
        SwordArmController FindThreat()
        {
            if (_health == null) return null;
            var self = _ragdoll.Pelvis.position;
            var forward = _ragdoll.Pelvis.rotation * Vector3.forward;
            SwordArmController nearest = null;
            float best = float.PositiveInfinity;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var other = all[i];
                if (other == null || other == _health || other.IsDead || other.IsReplica) continue;
                if (other.gameObject.scene != gameObject.scene || !Factions.AreHostile(other.Faction, _health.Faction)) continue;
                if (!other.TryGetComponent<SwordArmController>(out var arm) || !arm.IsSwinging) continue;
                if (arm.Swing.Progress < SwingRules.ParryFrom || arm.Swing.Progress > SwingRules.ParryUntil) continue;
                var to = other.Ragdoll.Pelvis.position - self;
                to.y = 0f;
                float d = to.magnitude;
                // A long weapon is answered from as far off as it strikes (an arm's 0.72 m, its length, and a step).
                if (d > best || d > Mathf.Max(SwingRules.ParryRange, 1.07f + arm.Sword.Length) || d < 1e-3f || Vector3.Dot(forward, to) < 0f) continue;
                if (Vector3.Angle(Quaternion.Euler(0f, arm._swingYaw, 0f) * Vector3.forward, -to) > SwingRules.ParryAimedAtMe) continue;
                if (!ReactsTo(arm, out float from) || arm.Swing.Progress < from) continue;
                best = d;
                nearest = arm;
            }
            return nearest;
        }

        /// <summary>One throw of the dice for every swing, however often it is asked about and whoever else is swinging.</summary>
        bool ReactsTo(SwordArmController arm, out float from)
        {
            int swing = arm.Swing.Count;
            for (int i = 0; i < _judged.Length; i++)
                if (_judged[i].Arm == arm && _judged[i].Swing == swing)
                {
                    from = _judged[i].From;
                    return _judged[i].Parry;
                }
            bool parry = NextParryRandom() < ParryChance;
            from = SwingRules.ParryFrom + ParryLate;
            if (ParryLateSpread > 0f) from += ParryLateSpread * (2f * NextParryRandom() - 1f);
            _judged[_nextJudgement] = new Judgement { Arm = arm, Swing = swing, Parry = parry, From = from };
            _nextJudgement = (_nextJudgement + 1) % _judged.Length;
            return parry;
        }

        // xorshift32: its own numbers, the same on every run.
        float NextParryRandom()
        {
            _parryRandom ^= _parryRandom << 13;
            _parryRandom ^= _parryRandom >> 17;
            _parryRandom ^= _parryRandom << 5;
            return (_parryRandom & 0xFFFFFF) / 16777216f;
        }

        /// <summary>Another sequence for the parry's dice (a skeleton's seed).</summary>
        public void SeedParry(int seed) => _parryRandom = unchecked((uint)seed * 2654435761u + 0x9E3779B9u) | 1u;

        /// <summary>
        /// Where the swing under way wants the hand and the blade: from where the arm was to the
        /// start of the swing, through the swing while the blade is live, then back to guard.
        /// </summary>
        void SwingPose(out Vector3 hand, out Vector3 blade)
        {
            var r = SwingRules;
            float p = Swing.Progress, active = Swing.ActiveFrom(Swing.Kind);
            float through = Mathf.InverseLerp(active, r.FollowThroughFrom, p);
            if (Swing.Kind == SwingKind.Thrust)
            {
                Aim = Vector2.zero;
                var h = Handling;
                hand = Vector3.Lerp(h != null ? h.ThrustBackHand : r.ThrustBackHand, h != null ? h.ThrustOutHand : r.ThrustOutHand, through / Mathf.Max(r.ThrustExtension, 0.05f));
                blade = (h != null ? h.ThrustBlade : r.ThrustBlade).normalized;
            }
            else
            {
                bool heavy = Swing.Kind == SwingKind.Heavy, back = Swing.Kind == SwingKind.Backhand;
                Aim = Vector2.Lerp(heavy ? r.HeavyStart : back ? r.BackhandStart : r.ForehandStart,
                    heavy ? r.HeavyEnd : back ? r.BackhandEnd : r.ForehandEnd, through);
                AttackPose(Aim, out hand, out blade);
            }
            if (p < active)
            {
                float part = p / Mathf.Max(active, 1e-3f);
                float t = Mathf.SmoothStep(0f, 1f, part);
                hand = Vector3.Lerp(_fromHand, hand, t);
                blade = Vector3.Slerp(_fromBlade, blade, t).normalized;
                if (Swing.Kind == SwingKind.Forehand || Swing.Kind == SwingKind.Backhand)
                {
                    // In guard the blade often rests on the opponent. Straight to the side it would be
                    // dragged across it and stay caught; drawn back it comes free first. When the blade
                    // comes live the hand is asked to be where the cut begins, as it always was.
                    hand += Vector3.back * (r.DrawBack * Mathf.Sin(Mathf.PI * Mathf.Pow(part, r.DrawBackEarly)));
                }
            }
            else if (p > r.FollowThroughFrom)
            {
                float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(r.FollowThroughFrom, 1f, p));
                hand = Vector3.Lerp(hand, GuardHandNow, t);
                blade = Vector3.Slerp(blade, GuardBladeNow, t).normalized;
            }
        }

        void ParryPose(SwingKind against, out Vector3 hand, out Vector3 blade)
        {
            var r = SwingRules;
            switch (against)
            {
                // Its left is this one's right.
                case SwingKind.Backhand: hand = r.ParryRightHand; blade = r.ParryRightBlade.normalized; break;
                case SwingKind.Thrust: hand = r.ParryThrustHand; blade = r.ParryThrustBlade.normalized; break;
                case SwingKind.Heavy: hand = r.ParryHighHand; blade = r.ParryHighBlade.normalized; break;
                default: hand = r.ParryLeftHand; blade = r.ParryLeftBlade.normalized; break;
            }
        }

        /// <summary>Hand position and blade direction in the aim frame for an aim in [-1, 1]^2.</summary>
        public void AttackPose(Vector2 aim, out Vector3 hand, out Vector3 blade)
        {
            aim = ClampAim(aim);
            var h = Handling;
            float azimuth = AzimuthBias + aim.x * (aim.x >= 0f ? (h != null ? h.AzimuthRight : AzimuthRight) : h != null ? h.AzimuthLeft : AzimuthLeft);
            float lead = h != null ? h.BladeLead : BladeLead;
            float elevation = aim.y * (aim.y >= 0f ? ElevationUp : ElevationDown);
            hand = Direction(azimuth, elevation) * (h != null ? h.SwingReach : SwingReach);
            blade = Direction(
                Mathf.Clamp(azimuth * lead, -120f, 120f),
                Mathf.Clamp(elevation * BladeLead, -70f, 100f) - (h != null ? h.CutLower * Mathf.Clamp01(1f - aim.y) : 0f));
        }

        /// <summary>
        /// Analytic two-bone IK for an arm whose bones point along their local -Y and whose elbow
        /// is a hinge about local X that bends the forearm towards the upper arm's local +Z
        /// (the ragdoll's "-X on elbow = forearm bends forwards").
        /// All vectors are in one frame with the shoulder at the origin; so are the results:
        /// <paramref name="upperRot"/> * (0, -upperLength, 0) is the elbow and adding
        /// <paramref name="foreRot"/> * (0, -foreLength, 0) gives the hand. The forearm's rotation
        /// relative to the upper arm is a pure rotation about X. The hand is pulled inside the
        /// arm's reach if it is too far or too close.
        /// </summary>
        public static void SolveArm(Vector3 hand, Vector3 elbowPole, float upperLength, float foreLength,
            out Quaternion upperRot, out Quaternion foreRot)
        {
            float maxReach = (upperLength + foreLength) * 0.98f;
            // A third of the arm's length: keeps the elbow bend under about 140 degrees (its limit is 150).
            float minReach = Mathf.Max(Mathf.Abs(upperLength - foreLength), (upperLength + foreLength) / 3f);
            float d = Mathf.Clamp(hand.magnitude, minReach, maxReach);
            var toHand = hand.sqrMagnitude > 1e-8f ? hand.normalized : Vector3.forward;

            // Triangle shoulder-elbow-hand: angle at the shoulder, and how far the elbow is bent.
            float cosShoulder = (upperLength * upperLength + d * d - foreLength * foreLength) / (2f * upperLength * d);
            float cosElbow = (upperLength * upperLength + foreLength * foreLength - d * d) / (2f * upperLength * foreLength);
            float a = Mathf.Acos(Mathf.Clamp(cosShoulder, -1f, 1f));
            float bend = 180f - Mathf.Acos(Mathf.Clamp(cosElbow, -1f, 1f)) * Mathf.Rad2Deg;

            // Side of the shoulder-hand line the elbow sticks out to.
            var side = elbowPole - toHand * Vector3.Dot(elbowPole, toHand);
            if (side.sqrMagnitude < 1e-6f) side = Vector3.Cross(toHand, Vector3.forward);
            if (side.sqrMagnitude < 1e-6f) side = Vector3.Cross(toHand, Vector3.right);
            side.Normalize();

            var upperDir = toHand * Mathf.Cos(a) + side * Mathf.Sin(a);
            var bendDir = toHand * Mathf.Sin(a) - side * Mathf.Cos(a); // perpendicular to the upper arm, towards the hand
            upperRot = Quaternion.LookRotation(bendDir, -upperDir);
            foreRot = upperRot * Quaternion.Euler(-bend, 0f, 0f);
        }

        /// <summary>Sword rotation whose +Z is the blade and whose +Y (an edge) is as close to <paramref name="edge"/> as it can be.</summary>
        static Quaternion BladeRotation(Vector3 blade, Vector3 edge)
        {
            var up = edge - blade * Vector3.Dot(edge, blade);
            if (up.sqrMagnitude < 1e-4f) up = Vector3.Cross(blade, Vector3.right);
            if (up.sqrMagnitude < 1e-4f) up = Vector3.Cross(blade, Vector3.up);
            return Quaternion.LookRotation(blade, up.normalized);
        }

        /// <summary>Unit vector at an azimuth (degrees, + = right) and elevation (degrees, + = up) from straight ahead.</summary>
        static Vector3 Direction(float azimuth, float elevation)
        {
            float az = azimuth * Mathf.Deg2Rad, el = elevation * Mathf.Deg2Rad;
            return new Vector3(Mathf.Sin(az) * Mathf.Cos(el), Mathf.Sin(el), Mathf.Cos(az) * Mathf.Cos(el));
        }

        /// <summary>
        /// Upright frame that looks along <paramref name="facing"/> (the ragdoll's FacingDirection,
        /// or where a committed swing is aimed), but at most <paramref name="maxLead"/> degrees
        /// away from where the pelvis really points, so that the arm leads a turning body without
        /// being asked to reach behind its back. It turns at most AimTurnRate.
        /// </summary>
        Quaternion AimFrame(float dt, Vector3 facing, float maxLead)
        {
            facing.y = 0f;
            var body = _ragdoll.Pelvis.rotation * Vector3.forward; // Rigidbody, not the interpolated Transform
            body.y = 0f;
            if (facing.sqrMagnitude < 1e-4f) facing = body;
            if (body.sqrMagnitude < 1e-4f) body = facing;
            if (facing.sqrMagnitude < 1e-4f) return Quaternion.Euler(0f, _frameYaw, 0f);

            float lead = Mathf.Clamp(Vector3.SignedAngle(body, facing, Vector3.up), -maxLead, maxLead);
            float bodyYaw = Mathf.Atan2(body.x, body.z) * Mathf.Rad2Deg;
            if (!_frameValid)
            {
                _frameYaw = bodyYaw;
                _frameValid = true;
            }
            _frameYaw = Mathf.MoveTowardsAngle(_frameYaw, bodyYaw + lead, AimTurnRate * dt);
            return Quaternion.Euler(0f, _frameYaw, 0f);
        }

        static Vector2 ClampAim(Vector2 aim) =>
            new Vector2(Mathf.Clamp(aim.x, -1f, 1f), Mathf.Clamp(aim.y, -1f, 1f));

        void OnDrawGizmosSelected()
        {
            if (!_initialized || State == SwordArmState.Disabled) return;
            Gizmos.color = Color.yellow;
            Gizmos.DrawWireSphere(HandTarget, 0.04f);
            Gizmos.DrawLine(HandTarget, HandTarget + BladeTarget * Sword.Length);
        }
    }
}
