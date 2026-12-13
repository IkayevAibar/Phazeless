using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    public enum SkeletonPhase
    {
        /// <summary>Nobody to fight: stands where it is.</summary>
        Idle,
        /// <summary>Has a target and is free to move: walks up to it, keeps its distance, waits for an opening.</summary>
        Chase,
        /// <summary>Attack held, sword raised to the side, feet planted. The blade is not yet moving at the target.</summary>
        WindUp,
        /// <summary>The cut: the raised sword comes across the target.</summary>
        Cut,
        /// <summary>After a cut: back in guard, free to move, not attacking again yet.</summary>
        Recover,
        /// <summary>Dead, limp, knocked down, staggered or getting up: does nothing at all.</summary>
        Down,
    }

    /// <summary>
    /// The mind of a skeleton: the same body and sword as a player, with this component where a
    /// player has PlayerController. Every frame it decides what the body should do, writes that
    /// as a <see cref="CharacterIntent"/> and hands it to <see cref="CharacterIntentDriver"/>,
    /// once, exactly as a player's input is. It knows nothing of the network: on a co-op host it
    /// drives the host's body like any other, on a client there is none.
    ///
    /// What it does, on purpose simple enough for an opponent to read:
    ///  - Idle until a living character of a hostile side (<see cref="Factions.AreHostile"/>)
    ///    comes within <see cref="AggroRange"/>; the nearest one becomes the target. The target is
    ///    dropped when it dies, disappears or gets further away than <see cref="LeashRange"/>.
    ///    Characters are found in <see cref="CharacterRegistry"/>.
    ///  - Walks up to <see cref="PreferredDistance"/> from the target, facing it, steps back if
    ///    the target comes too close, and goes round what is in the way (see Steer). Next to a
    ///    pillar or a wall it first walks round the target to where its cut has room
    ///    (NoRoomForTheCut).
    ///  - A target that stays on top of it all the same (walks after it as it steps back, or
    ///    has it with its back to a wall) is not safe there. Body to body no cut of this arm
    ///    lands (the blade passes behind the target), so after <see cref="CrowdedPatience"/>
    ///    seconds of it the skeleton breaks away at a run, whichever way is open (BreakAway),
    ///    and attacks without waiting to have its full distance or to stand still: the sword
    ///    goes up as it backs off, and the cut meets the target coming after it. It outruns a
    ///    target that walks. One that holds it against a wall, or runs as fast as it does, it
    ///    cannot get away from: a target still on top of it (nearer than
    ///    <see cref="ShoveRange"/>) after <see cref="ShovePatience"/> more seconds is shoved
    ///    off, and thrown down by the next shove if it is back at once. The shove is the one
    ///    thing here that is not an intent: a kick to the target's chest
    ///    (<see cref="ActiveRagdoll.ApplyImpact"/>), which staggers it and does no damage.
    ///  - Attacks in a fixed rhythm, one attack every <see cref="AttackPeriod"/>: plants its feet,
    ///    raises the sword to its right (<see cref="WindUp"/> seconds, the blade is harmless
    ///    until the arm is in the attack pose), cuts across to the lower left
    ///    (<see cref="CutSeconds"/>), goes back to guard and waits out the rest of the period.
    ///    An attack once begun is finished where it stands (unless it is breaking away from a
    ///    target that crowds it): step back in the wind-up and it cuts the air. It does not
    ///    start an attack on a target that is on the ground or getting up, nor in the first <see cref="GetUpGrace"/> seconds after that: a blow that knocks a
    ///    player down is not followed by another before the player can do anything about it.
    ///  - While dead, limp, knocked down, staggered or getting up it asks for nothing: no
    ///    movement, no attack (the sword arm makes the blade harmless without Attack). A blow
    ///    that staggers it during an attack breaks the attack off.
    ///
    /// The swing is made the way a player's mouse makes it: Attack held, and one movement of
    /// the aim (<see cref="CharacterIntent.SwingDelta"/>) for the cut. The wind-up needs none:
    /// the skeleton tells its own sword arm to begin every attack with the sword raised
    /// (SwordArmController.AttackStartAim = <see cref="WindUpAim"/>), so the arm's own change
    /// from guard to the attack pose, during which the blade is harmless, is the raising of
    /// the sword. (A player's attack begins low in front, a thrust: raised from there, the
    /// blade was found to catch on the target and whip free, live, before the cut.)
    ///
    /// Deterministic: no UnityEngine.Random. The little variety it has (the pause between
    /// attacks, which way to sidestep) comes from its own generator, seeded by <see cref="Seed"/>.
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    [RequireComponent(typeof(CharacterIntentDriver))]
    [DisallowMultipleComponent]
    public class SkeletonBrain : MonoBehaviour
    {
        [Header("Senses")]
        [Tooltip("Metres. A living hostile character this close becomes the target.")]
        public float AggroRange = DefaultAggroRange;
        [Tooltip("Metres. A target further away than this is given up.")]
        public float LeashRange = 12f;
        [Tooltip("Metres another hostile has to be nearer than the current target before the skeleton turns to it.")]
        public float SwitchMargin = 1f;

        [Header("Movement")]
        [Tooltip("Metres between its pelvis and the target's that it walks up to: where a cut lands with the far half of the blade.")]
        public float PreferredDistance = 1.45f;
        [Tooltip("Metres. It attacks from up to this far, and only walks again when the target is further away.")]
        public float AttackRange = 1.6f;
        [Tooltip("Metres. A target closer than this is too close for a cut: it steps back.")]
        public float TooClose = 1.05f;
        [Tooltip("Metres. Runs while the target is further away than this, walks otherwise. 0: always walks.")]
        public float RunBeyondDistance = 0f;
        [Tooltip("Seconds a target may stay nearer than TooClose, all in all, before the skeleton stops giving ground step by step: " +
                 "from then on it breaks away at a run, whichever way is open, and attacks as it goes, without waiting for its full distance.")]
        public float CrowdedPatience = 0.6f;

        [Header("Attack")]
        [Tooltip("Seconds from the start of one attack to the start of the next.")]
        public float AttackPeriod = 2.2f;
        [Tooltip("Seconds the sword is raised and held before the cut: the warning.")]
        public float WindUp = 0.6f;
        [Tooltip("Seconds Attack stays held for the cut itself, from the raised sword to the follow-through.")]
        public float CutSeconds = 0.45f;
        [Tooltip("Where the sword is raised to, in the sword arm's aim square (x: -1 left .. 1 right, y: -1 down .. 1 up).")]
        public Vector2 WindUpAim = new Vector2(1f, 0.5f);
        [Tooltip("Where the cut ends, in the aim square.")]
        public Vector2 CutAim = new Vector2(-1f, -0.3f);
        [Tooltip("Degrees. It only starts an attack when it faces the target at least this well.")]
        public float AttackFacingAngle = 30f;
        [Tooltip("Off: it does not start an attack on a target that is knocked down or getting up, and waits in guard instead.")]
        public bool AttackDownedTargets = false;
        [Tooltip("Seconds a target that was knocked down (or has just come back to life) is left on its feet before the skeleton starts an attack on it. Without it a blow that knocks its target down is followed by the next within a second of the target's getting up.")]
        public float GetUpGrace = 1.2f;
        [Tooltip("Body strength (0..1) below which it counts as staggered or getting up and does nothing.")]
        public float MinStrength = 0.8f;

        [Header("Pinned")]
        [Tooltip("Metres. A target that crowds it and is still nearer than this is on top of it: no cut lands there.")]
        public float ShoveRange = 0.6f;
        [Tooltip("Seconds a target that crowds it may stay on top of it before it is shoved off.")]
        public float ShovePatience = 0.8f;
        [Tooltip("m/s. The kick to the chest of the target it shoves off (0: it does not shove). The body is knocked down by a kick of 6 or more.")]
        public float ShoveSpeed = 4.5f;
        [Tooltip("m/s. The kick of the next shove, for a target the first did not get off it.")]
        public float HardShoveSpeed = 7f;
        [Tooltip("Seconds between two shoves.")]
        public float ShovePeriod = 2f;

        [Header("Steering")]
        [Tooltip("Metres ahead that it looks for things in its way.")]
        public float ProbeDistance = 1.5f;
        [Tooltip("Radius of the probe: half the width of the body with its sword arm and room to spare (an arm that brushes a corner catches on it).")]
        public float ProbeRadius = 0.45f;
        [Tooltip("Seconds without getting anywhere, while trying to walk, after which it sidesteps.")]
        public float StuckSeconds = 0.8f;
        [Tooltip("Seconds a sidestep lasts.")]
        public float SidestepSeconds = 0.7f;

        [Header("Variety")]
        [Tooltip("Seed of its own random numbers (pause between attacks, which way to sidestep).")]
        public int Seed = 1;
        [Tooltip("The pause after an attack varies by this fraction either way.")]
        [Range(0f, 0.5f)] public float PauseJitter = 0.15f;

        /// <summary>The aggro range a skeleton has unless it is told otherwise (where they are put depends on it).</summary>
        public const float DefaultAggroRange = 6f;

        /// <summary>What it is doing.</summary>
        public SkeletonPhase Phase { get; private set; } = SkeletonPhase.Idle;
        /// <summary>Whom it is after; null while idle.</summary>
        public Health Target { get; private set; }
        /// <summary>Attacks begun (wind-ups) and cuts made so far.</summary>
        public int AttacksStarted { get; private set; }
        public int CutsMade { get; private set; }
        /// <summary>Times it shoved a target off that it could not get away from.</summary>
        public int Shoves { get; private set; }
        /// <summary>How many of those were the hard shove, which throws the target down.</summary>
        public int HardShoves { get; private set; }
        /// <summary>Times it sidestepped because it was getting nowhere.</summary>
        public int Sidesteps { get; private set; }
        /// <summary>The intent of the last frame.</summary>
        public CharacterIntent LastIntent { get; private set; }

        // Height above the ground of the middle of the steering probes: with their radius they
        // pass over a step the body walks up (0.2 m) and still meet the lowest crate (0.4 m).
        const float ProbeHeight = 0.7f;
        // A surface this flat is walked on, not walked round (as ActiveRagdoll's ground: about 45 degrees).
        const float WalkableNormalY = 0.7f;
        // Seconds it gives the sword arm to get into the attack pose beyond the wind-up before it gives the attack up.
        const float WindUpPatience = 2f;
        // Seconds after getting back on its feet (or losing an attack) before it attacks again.
        const float RegainSeconds = 0.5f;
        // Metres before the preferred distance over which it slows down.
        const float ArriveDistance = 0.8f;
        // m/s. It starts an attack only when it has (nearly) stopped: a body still walking in
        // pushes the blade of its guard into the target before the cut.
        const float SettledSpeed = 0.25f;
        // The room a cut needs (see NoRoomForTheCut). Between the skeleton and its target: a
        // probe this wide, this high above the ground. On the side the sword is raised to:
        // probes at these angles from the line to the target, this far, wide and high (the
        // raised blade's tip is 1.5 m out to the side and 2 m up, and comes down to 1.5 m).
        const float SwordLineRadius = 0.35f;
        const float SwordLineHeight = 1.4f;
        const float SweepReach = 1.25f;
        const float SweepRadius = 0.3f;
        const float SweepHeight = 1.7f;
        static readonly float[] SweepAngles = { 30f, 60f, 90f };
        // Seconds it looks for room for its cut before it cuts anyway.
        const float CirclePatience = 4f;
        static readonly float[] ProbeAngles = { 35f, 70f, 105f };
        // Breaking away from a target that will not keep its distance (see Crowded): how far it
        // looks for a way out, the directions it tries after "straight back" (degrees from that,
        // either side), and the seconds the target has to leave it alone before it is patient again.
        const float WayOutProbe = 0.8f;
        static readonly float[] WayOutAngles = { 45f, 90f, 135f };
        const float CrowdedMemory = 1f;
        // Degrees. Jammed against a wall by its target it cannot always turn to face it squarely.
        const float CrowdedFacingAngle = 75f;

        ActiveRagdoll _ragdoll;
        CharacterIntentDriver _driver;
        Health _health;
        SwordArmController _arm;
        // Room for its own colliders and its target's (which every probe starts inside or meets,
        // and which do not count), a few bystanders and the thing that is in the way.
        readonly RaycastHit[] _hits = new RaycastHit[64];
        uint _rng;
        bool _seeded;

        float _phaseTime;       // seconds in WindUp / Cut
        float _cooldown;        // seconds until the next attack may begin
        Vector2 _aim;           // where this attack's swing deltas have moved the aim to
        bool _holding;          // walked up and standing: stays put until the target leaves AttackRange
        int _avoidSide;         // -1 left, +1 right, 0 none: the way round whatever is in the way
        int _circleSide;        // -1 left, +1 right, 0 none: the way round the target while something is in the way of the cut
        float _circleTime;      // seconds spent looking for room for the cut since the last attack
        float _targetUp;        // seconds _watched has been on its feet since it last lay on the ground
        Health _watched;        // whom _targetUp is about: the target, or the last one while there is none
        int _room;              // what NoRoomForTheCut said in this physics step, for this target
        float _roomAt = -1f;
        Health _roomFor;
        float _crowded;         // seconds the target has been nearer than TooClose (less the seconds it has not), up to CrowdedPatience + CrowdedMemory
        bool _breaking;         // breaking away from a target that crowds it, until it has its distance
        bool _breakingCut;      // this attack was begun while breaking away: the wind-up goes on backing off
        int _wayOutSide;        // -1 left, +1 right, 0 none: the side it found a way out on
        float _pinned;          // seconds its target has been on top of it though it is breaking away
        float _shoveCooldown;
        bool _shovedInVain;     // it has shoved its target off and has not had its distance since
        float _wayOutTime;      // seconds on the present way out, and where it was at their start
        Vector3 _wayOutFrom;
        float _avoidTime;       // seconds the way ahead has been clear since
        float _stuckTime;
        Vector3 _stuckFrom;
        float _sidestepTime;
        int _sidestepSide;

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            _driver = GetComponent<CharacterIntentDriver>();
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (_health == null) _health = GetComponent<Health>();
            if (_arm == null) _arm = GetComponent<SwordArmController>(); // may be added later

            var intent = Decide(dt);
            LastIntent = intent;
            _driver.Apply(in intent, dt); // also when it wants nothing: that lets go of everything
        }

        CharacterIntent Decide(float dt)
        {
            var intent = new CharacterIntent();
            _cooldown = Mathf.Max(0f, _cooldown - dt);
            WatchTheTargetsFeet(dt); // whatever it is doing itself, lying on the ground included

            if (!CanAct())
            {
                if (Phase != SkeletonPhase.Down) EndAttack(RegainSeconds);
                _cooldown = Mathf.Max(_cooldown, RegainSeconds);
                Phase = SkeletonPhase.Down;
                Target = ValidTarget(Target) ? Target : null;
                ResetMovement();
                return intent;
            }

            bool attacking = Phase == SkeletonPhase.WindUp || Phase == SkeletonPhase.Cut;
            UpdateTarget(attacking);
            if (Target == null)
            {
                if (attacking) EndAttack(RegainSeconds);
                Phase = SkeletonPhase.Idle;
                ResetMovement();
                return intent;
            }

            var self = _ragdoll.Pelvis.position;
            var to = Target.Ragdoll.Pelvis.position - self;
            to.y = 0f;
            float distance = to.magnitude;
            var dir = distance > 1e-3f ? to / distance : Forward();

            // Always turned towards the target (while attacking the driver only lets the body drift round).
            intent.HasAim = true;
            intent.AimPoint = new Vector3(self.x + to.x, self.y, self.z + to.z);

            // A target that stays too close for a cut uses its patience up; one that keeps away gets it back.
            if (distance < TooClose) _crowded = Mathf.Min(_crowded + dt, CrowdedPatience + CrowdedMemory);
            else _crowded = Mathf.Max(0f, _crowded - dt);

            // On top of it all the same (it is held against a wall, or the target runs as fast
            // as it does): shoved off; and thrown down, if it is back at once.
            _shoveCooldown = Mathf.Max(0f, _shoveCooldown - dt);
            if (distance >= TooClose) _shovedInVain = false;
            if (Crowded && distance < ShoveRange && !IsDown(Target.Ragdoll)) _pinned += dt;
            else _pinned = 0f;
            if (ShoveSpeed > 0f && _pinned >= ShovePatience && _shoveCooldown <= 0f && !Target.Ragdoll.IsPuppet)
            {
                bool hard = _shovedInVain && HardShoveSpeed > ShoveSpeed;
                Target.Ragdoll.ApplyImpact(BodyPartId.Chest, (dir + Vector3.up * 0.1f) * (hard ? HardShoveSpeed : ShoveSpeed));
                Shoves++;
                if (hard) HardShoves++;
                _shovedInVain = true;
                _pinned = 0f;
                _shoveCooldown = ShovePeriod;
            }

            if (attacking)
            {
                ContinueAttack(ref intent, dir, distance, dt);
                return intent;
            }

            Phase = _cooldown > 0f ? SkeletonPhase.Recover : SkeletonPhase.Chase;
            Move(ref intent, dir, distance, dt);

            // Normally it attacks from its distance and standing still (a body still walking in
            // pushes the blade of its guard into the target before the cut). Crowded, it has
            // neither, and waits for neither: it attacks as it breaks away, though not with
            // the target on top of it, where no cut lands (that is what the shove is for).
            bool crowded = Crowded;
            if (_cooldown <= 0f && _holding && _sidestepTime <= 0f && distance <= AttackRange &&
                ArmReady() && Vector3.Angle(Forward(), dir) <= (crowded ? CrowdedFacingAngle : AttackFacingAngle) &&
                (crowded ? distance >= ShoveRange || ShoveSpeed <= 0f
                         : distance >= TooClose * 0.8f && _ragdoll.HorizontalVelocity.magnitude <= SettledSpeed) &&
                (AttackDownedTargets || (!IsDown(Target.Ragdoll) && _targetUp >= GetUpGrace)))
            {
                BeginAttack(ref intent, crowded);
            }
            return intent;
        }

        /// <summary>
        /// Its target will not keep its distance: it has been nearer than <see cref="TooClose"/>
        /// for <see cref="CrowdedPatience"/> seconds, following the skeleton as it gave ground or
        /// pinning it against something. Stays true until the target has left it alone for a
        /// second or so.
        /// </summary>
        public bool Crowded => _crowded >= CrowdedPatience;

        // ------------------------------------------------------------------ the attack

        void BeginAttack(ref CharacterIntent intent, bool breakingAway)
        {
            Phase = SkeletonPhase.WindUp;
            _phaseTime = 0f;
            AttacksStarted++;
            // The press. This arm begins its attacks with the sword raised, not at the usual low
            // point in front: that point is a thrust, at fighting distance its tip reaches the
            // target's chest, catches there while the hand goes up and then whips free, live, at
            // cutting speed. Raised straight from guard the blade only moves away from the
            // target, and does so within the arm's own harmless change of pose.
            _arm.AttackStartAim = WindUpAim;
            _aim = WindUpAim;
            _circleTime = 0f;
            _breakingCut = breakingAway;
            if (!breakingAway) intent.Move = Vector2.zero; // else: goes on as Move said, away from the target
            intent.Attack = true;
            intent.SwingIsWorld = false; // in the character's own aim axes
        }

        void ContinueAttack(ref CharacterIntent intent, Vector3 dir, float distance, float dt)
        {
            _phaseTime += dt;
            // The arm fell out of the attack (it was too weak for a moment): the swing is lost.
            if (_phaseTime > 0.3f && (_arm == null || _arm.State != SwordArmState.Attack))
            {
                EndAttack(RegainSeconds);
                Phase = SkeletonPhase.Recover;
                return;
            }

            intent.Attack = true;
            intent.SwingIsWorld = false;
            if (Phase == SkeletonPhase.WindUp)
            {
                // The sword goes up and is held there; the cut is one movement of the aim across.
                bool live = _arm != null && _arm.Sword != null && _arm.Sword.CanDamage;
                if (_phaseTime >= WindUp && live)
                {
                    Phase = SkeletonPhase.Cut;
                    _phaseTime = 0f;
                    CutsMade++;
                    intent.SwingDelta = CutAim - _aim;
                    _aim = CutAim;
                }
                else if (_phaseTime >= WindUp + WindUpPatience)
                {
                    intent.Attack = false;
                    EndAttack(RegainSeconds);
                    Phase = SkeletonPhase.Recover;
                }
                else if (_breakingCut && distance < PreferredDistance)
                {
                    // Begun with the target on top of it: the sword goes up while it gets the
                    // distance the cut needs.
                    BreakAway(ref intent, dir, dt);
                }
            }
            else if (_phaseTime >= CutSeconds)
            {
                // Let go: back to guard, and the rest of the period to recover.
                intent.Attack = false;
                float pause = Mathf.Max(0.3f, AttackPeriod - WindUp - CutSeconds);
                EndAttack(pause * (1f + PauseJitter * (2f * Random01() - 1f)));
                Phase = SkeletonPhase.Recover;
            }
            else if (_breakingCut && distance < PreferredDistance)
            {
                // Still on top of it (it runs after the skeleton): the cut is made on the move.
                BreakAway(ref intent, dir, dt);
            }
        }

        void EndAttack(float cooldown)
        {
            _phaseTime = 0f;
            _cooldown = Mathf.Max(_cooldown, cooldown);
        }

        /// <summary>The sword arm is in guard, so pressing Attack begins a new attack from its start aim.</summary>
        bool ArmReady() => _arm != null && _arm.isActiveAndEnabled && _arm.State == SwordArmState.Guard;

        // ------------------------------------------------------------------ whom to fight

        bool CanAct()
        {
            if (_health != null && _health.IsDead) return false;
            return !_ragdoll.IsPuppet && !_ragdoll.IsLimp && _ragdoll.IsGrounded && _ragdoll.Strength >= MinStrength;
        }

        static bool IsDown(ActiveRagdoll body) => body.IsLimp || body.Strength < 0.7f;

        bool ValidTarget(Health candidate)
        {
            if (candidate == null || candidate == _health || !candidate.isActiveAndEnabled) return false;
            if (candidate.IsDead || candidate.IsReplica) return false;
            if (_health == null || !Factions.AreHostile(_health.Faction, candidate.Faction)) return false;
            // Another arena in the same process (a second sandbox, a network peer's copy) is another world.
            if (candidate.gameObject.scene != gameObject.scene) return false;
            var body = candidate.Ragdoll;
            return body != null && !body.IsPuppet && body.Parts != null && body.Parts.Length > 0;
        }

        float DistanceTo(Health other)
        {
            var d = other.Ragdoll.Pelvis.position - _ragdoll.Pelvis.position;
            d.y = 0f;
            return d.magnitude;
        }

        void UpdateTarget(bool attacking)
        {
            float current = float.PositiveInfinity;
            if (Target != null)
            {
                if (ValidTarget(Target)) current = DistanceTo(Target);
                if (current > LeashRange)
                {
                    Target = null;
                    current = float.PositiveInfinity;
                }
            }
            if (attacking && Target != null) return; // an attack is finished on whom it was begun

            Health nearest = null;
            float best = AggroRange;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var candidate = all[i];
                if (candidate == Target || !ValidTarget(candidate)) continue;
                float d = DistanceTo(candidate);
                if (d > best) continue;
                best = d;
                nearest = candidate;
            }
            if (nearest != null && best < current - SwitchMargin)
            {
                Target = nearest;
                _holding = false;
                if (nearest != _watched)
                {
                    // Somebody new. Found on its feet: no waiting. (The one it has been watching
                    // all along, a target that died and came back, keeps its count.)
                    _watched = nearest;
                    _targetUp = IsDown(nearest.Ragdoll) ? 0f : GetUpGrace;
                }
            }
        }

        /// <summary>
        /// How long the one it is after has been on its feet (for <see cref="GetUpGrace"/>).
        /// Counted every frame, also while the skeleton itself is down or dead and while the
        /// target is dead and so not a target: a player who was knocked down, or killed, while
        /// the skeleton lay on the ground gets the same time as any other.
        /// </summary>
        void WatchTheTargetsFeet(float dt)
        {
            if (Target != null) _watched = Target;
            if (_watched == null) return; // nobody yet, or destroyed
            var body = _watched.Ragdoll;
            if (body == null) return;
            if (_watched.IsDead || body.IsLimp) _targetUp = 0f;
            else if (!IsDown(body)) _targetUp += dt;
        }

        // ------------------------------------------------------------------ getting there

        Vector3 Forward()
        {
            var f = _ragdoll.Pelvis.rotation * Vector3.forward;
            f.y = 0f;
            return f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward;
        }

        void ResetMovement()
        {
            _holding = false;
            _crowded = 0f;
            _pinned = 0f;
            _shovedInVain = false;
            _breaking = false;
            _wayOutSide = 0;
            _wayOutTime = 0f;
            _avoidSide = 0;
            _circleSide = 0;
            _circleTime = 0f;
            _stuckTime = 0f;
            _sidestepTime = 0f;
        }

        void Move(ref CharacterIntent intent, Vector3 dir, float distance, float dt)
        {
            // Getting nowhere a moment ago: step aside first.
            if (_sidestepTime > 0f)
            {
                _sidestepTime -= dt;
                var side = Vector3.Cross(Vector3.up, dir) * _sidestepSide;
                var step = (side - dir * 0.35f).normalized;
                intent.Move = new Vector2(step.x, step.z);
                return;
            }

            // Breaking away is kept up until it has its distance (or the target lets it be).
            if (!Crowded || distance >= PreferredDistance) _breaking = false;
            else if (distance < TooClose) _breaking = true;
            if (_breaking)
            {
                _holding = true;
                _stuckTime = 0f;
                BreakAway(ref intent, dir, dt);
                return;
            }
            _wayOutSide = 0;
            _wayOutTime = 0f;

            if (distance < TooClose)
            {
                // Too close for a cut: give ground, slowly, still facing the target.
                _holding = true;
                _stuckTime = 0f;
                intent.Move = new Vector2(-dir.x, -dir.z) * 0.7f;
                return;
            }

            // Walk up to the preferred distance, then stand until the target is out of reach again.
            if (_holding && distance > AttackRange) _holding = false;
            if (distance <= (_holding ? AttackRange : PreferredDistance))
            {
                // Near enough, but is there room for the cut? A pillar or a wall where the sword
                // has to pass stops it: walk round the target, away from the thing, until there
                // is room. Not for ever: in a corner there may be none, and then it cuts anyway.
                int away = _circleTime < CirclePatience ? RoomForTheCut(dir, distance) : 0;
                if (away != 0)
                {
                    _holding = false;
                    _circleTime += dt;
                    if (_circleSide == 0) _circleSide = away;
                    var right = Vector3.Cross(Vector3.up, dir);
                    var round = (right * _circleSide + dir * Mathf.Clamp((distance - PreferredDistance) * 2f, -0.6f, 0.6f)).normalized * 0.8f;
                    intent.Move = new Vector2(round.x, round.z);
                    WatchForBeingStuck(dt);
                    return;
                }
                if (_circleTime < CirclePatience) _circleTime = 0f;
                _circleSide = 0;
                _holding = true;
                _stuckTime = 0f;
                _avoidSide = 0;
                return;
            }
            _circleSide = 0;

            // Slower over the last steps, so that it arrives instead of running into its target
            // (but not while it is going round something: it would crawl along a pillar).
            var way = Steer(dir, distance, dt);
            if (Vector3.Dot(way, dir) > 0.99f) way *= Mathf.Clamp((distance - PreferredDistance) / ArriveDistance, 0.3f, 1f);
            intent.Move = new Vector2(way.x, way.z);
            intent.Run = RunBeyondDistance > 0f && distance > RunBeyondDistance;

            WatchForBeingStuck(dt);
        }

        /// <summary>
        /// Away from a target that crowds it, at a run (a target that walks after it is left
        /// behind; one that runs after it is not), still facing it: straight back if there is
        /// room, else to the side that is open (it keeps to the side it found), so that with its
        /// back to a wall it goes along the wall, and out of a corner by the way that is left.
        /// </summary>
        void BreakAway(ref CharacterIntent intent, Vector3 dir, float dt)
        {
            // Getting nowhere that way (wedged between its target and a wall): the other way.
            if (_wayOutTime <= 0f) _wayOutFrom = _ragdoll.Pelvis.position;
            _wayOutTime += dt;
            if (_wayOutTime >= StuckSeconds)
            {
                var moved = _ragdoll.Pelvis.position - _wayOutFrom;
                moved.y = 0f;
                if (moved.magnitude < 0.35f * StuckSeconds && _wayOutSide != 0) _wayOutSide = -_wayOutSide;
                _wayOutTime = 0f;
            }
            var away = WayOut(dir);
            intent.Move = new Vector2(away.x, away.z);
            intent.Run = true;
        }

        Vector3 WayOut(Vector3 dir)
        {
            var back = -dir;
            if (!Blocked(back, WayOutProbe, out _))
            {
                _wayOutSide = 0;
                return back;
            }
            foreach (float angle in WayOutAngles)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    // The side it is on already; else the left first (the sword is on its right).
                    int side = (_wayOutSide != 0 ? _wayOutSide : -1) * (pass == 0 ? 1 : -1);
                    var turned = Quaternion.Euler(0f, angle * side, 0f) * back;
                    if (Blocked(turned, WayOutProbe, out _)) continue;
                    _wayOutSide = side;
                    return turned;
                }
            }
            return back; // boxed in: it cuts from where it stands
        }

        /// <summary>
        /// <see cref="NoRoomForTheCut"/>, asked once per physics step: between two steps neither
        /// the bodies (their rigidbodies' positions) nor the colliders move, so the four sphere
        /// casts would give the same answer every frame.
        /// </summary>
        int RoomForTheCut(Vector3 dir, float distance)
        {
            if (Time.fixedTime != _roomAt || _roomFor != Target)
            {
                _roomAt = Time.fixedTime;
                _roomFor = Target;
                _room = NoRoomForTheCut(dir, distance);
            }
            return _room;
        }

        /// <summary>
        /// Is something solid where the sword has to pass on its way to the target? 0: no, there
        /// is room. Otherwise the side to walk round the target to get away from it (-1 left,
        /// +1 right). Two places are looked at, at the height the blade travels (above the
        /// crates, so only pillars and walls count; nor do other characters): the line to the
        /// target, and the quarter circle on the side the sword is raised to, which the cut
        /// comes down through.
        /// </summary>
        int NoRoomForTheCut(Vector3 dir, float distance)
        {
            if (Probe(dir, distance, SwordLineHeight, SwordLineRadius, false, out var inTheWay))
            {
                var right = Vector3.Cross(Vector3.up, dir);
                return Vector3.Dot(inTheWay - _ragdoll.Pelvis.position, right) > 0f ? -1 : 1;
            }
            int swordSide = WindUpAim.x >= 0f ? 1 : -1;
            foreach (float angle in SweepAngles)
            {
                var turned = Quaternion.Euler(0f, angle * swordSide, 0f) * dir;
                if (Probe(turned, SweepReach, SweepHeight, SweepRadius, false, out _)) return -swordSide;
            }
            return 0;
        }

        /// <summary>
        /// Trying to walk and not getting anywhere (a corner, another body, a crate that will not
        /// move): step sideways for a moment, the other way each time.
        /// </summary>
        void WatchForBeingStuck(float dt)
        {
            if (_stuckTime <= 0f) _stuckFrom = _ragdoll.Pelvis.position;
            _stuckTime += dt;
            if (_stuckTime >= StuckSeconds)
            {
                var moved = _ragdoll.Pelvis.position - _stuckFrom;
                moved.y = 0f;
                if (moved.magnitude < 0.35f * StuckSeconds) // a walk covers 2.2 m in a second
                {
                    if (_sidestepSide == 0) _sidestepSide = Random01() < 0.5f ? -1 : 1;
                    else _sidestepSide = -_sidestepSide;
                    _sidestepTime = SidestepSeconds;
                    Sidesteps++;
                }
                _stuckTime = 0f;
            }
        }

        /// <summary>
        /// The way to walk towards the target: straight at it if nothing is in the way, else the
        /// first clear direction to one side of it (35, 70, 105 degrees). The side is the one
        /// away from the middle of whatever is in the way (the shorter way round), and is kept
        /// until the straight way has been clear for a moment, so it does not dither in front of
        /// a pillar. No path finding: this gets it round a pillar, a crate or a bystander, not
        /// out of a maze.
        /// </summary>
        Vector3 Steer(Vector3 dir, float distance, float dt)
        {
            float reach = Mathf.Min(ProbeDistance, distance - 0.4f);
            if (reach <= 0.15f) return dir;

            if (!Blocked(dir, reach, out var middle))
            {
                if (_avoidSide != 0)
                {
                    _avoidTime += dt;
                    if (_avoidTime > 0.5f) _avoidSide = 0;
                }
                return dir;
            }
            _avoidTime = 0f;
            if (_avoidSide == 0)
            {
                var right = Vector3.Cross(Vector3.up, dir);
                float offset = Vector3.Dot(middle - _ragdoll.Pelvis.position, right);
                if (Mathf.Abs(offset) > 0.05f) _avoidSide = offset > 0f ? -1 : 1; // its middle is to the right: pass on the left
                else _avoidSide = Random01() < 0.5f ? -1 : 1;
            }
            for (int pass = 0; pass < 2; pass++)
            {
                int side = pass == 0 ? _avoidSide : -_avoidSide;
                foreach (float angle in ProbeAngles)
                {
                    var turned = Quaternion.Euler(0f, angle * side, 0f) * dir;
                    if (Blocked(turned, reach, out _)) continue;
                    _avoidSide = side;
                    return turned;
                }
            }
            // Boxed in: along the obstacle anyway; the sidestep takes over if that leads nowhere.
            return Quaternion.Euler(0f, 90f * _avoidSide, 0f) * dir;
        }

        /// <summary>
        /// Is something in the way within <paramref name="reach"/> metres in this direction, at
        /// knee height? Not its own body, not the target (walking up to it is the point), not a
        /// slope or step it can walk on. <paramref name="middle"/> is the middle of the nearest
        /// such thing.
        /// </summary>
        bool Blocked(Vector3 direction, float reach, out Vector3 middle) =>
            Probe(direction, reach, ProbeHeight, ProbeRadius, true, out middle);

        /// <summary>
        /// A sphere of this radius pushed from above its own feet, this high above the ground, in
        /// this direction: does it meet anything? Other characters only count with
        /// <paramref name="characters"/> (for the cut they do not: a blade is not stopped for
        /// long by a body, and its own kind is not hurt by it).
        /// </summary>
        bool Probe(Vector3 direction, float reach, float height, float radius, bool characters, out Vector3 middle)
        {
            var pelvis = _ragdoll.Pelvis.position;
            middle = pelvis + direction * reach;
            float ground = _ragdoll.HasGround ? _ragdoll.GroundPoint.y : pelvis.y - _ragdoll.StandHeight;
            var origin = new Vector3(pelvis.x, ground + height, pelvis.z);
            int n = gameObject.scene.GetPhysicsScene().SphereCast(origin, radius, direction, _hits, reach,
                Physics.AllLayers, QueryTriggerInteraction.Ignore);
            float nearest = float.PositiveInfinity;
            bool blocked = false;
            for (int i = 0; i < n; i++)
            {
                var hit = _hits[i];
                var collider = hit.collider;
                _hits[i] = default;
                if (collider == null) continue;
                var owner = collider.GetComponentInParent<ActiveRagdoll>();
                if (owner == _ragdoll || (Target != null && owner == Target.Ragdoll)) continue;
                if (owner != null && !characters) continue;
                // Already inside the probe at its start: the cast reports no point and no real
                // normal. Such a thing is in the way only if it is on the side the probe looks to
                // (walking away from a wall it stands at is not walking into it).
                bool touching = hit.distance <= 0f && hit.point == Vector3.zero;
                if (touching)
                {
                    var to = NearestPoint(collider, origin) - origin;
                    to.y = 0f;
                    if (to.sqrMagnitude > 1e-6f && Vector3.Dot(to.normalized, direction) < 0.3f) continue;
                }
                else if (hit.normal.y > WalkableNormalY) continue;
                if (hit.distance >= nearest) continue;
                nearest = hit.distance;
                blocked = true;
                middle = owner != null ? owner.Pelvis.position : collider.bounds.center;
            }
            return blocked;
        }

        static Vector3 NearestPoint(Collider collider, Vector3 point)
        {
            // Collider.ClosestPoint does not take a mesh collider that is not convex.
            if (collider is MeshCollider mesh && !mesh.convex) return collider.bounds.ClosestPoint(point);
            return collider.ClosestPoint(point);
        }

        // xorshift32: its own numbers, the same on every run.
        float Random01()
        {
            if (!_seeded)
            {
                // On first use, so that Seed can be set right after AddComponent.
                _seeded = true;
                _rng = unchecked((uint)Seed * 2654435761u + 0x9E3779B9u);
                if (_rng == 0u) _rng = 1u;
            }
            _rng ^= _rng << 13;
            _rng ^= _rng >> 17;
            _rng ^= _rng << 5;
            return (_rng & 0xFFFFFF) / 16777216f;
        }
    }
}
