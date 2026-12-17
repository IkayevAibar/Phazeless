using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>
    /// What a world can do for an enemy that calls for help (the boss's second phase): make more of
    /// them, there and then, in its room. The dungeon does; an arena does not.
    /// </summary>
    public interface ISkeletonSummoner
    {
        /// <summary>Makes up to <paramref name="count"/> weak skeletons near <paramref name="caller"/>, after the same target. Returns how many.</summary>
        int Summon(SkeletonBrain caller, int count);
    }

    /// <summary>The moves of the brute and of the boss, beyond the swings everybody has.</summary>
    public enum EnemyMove : byte { None, Slam, Lunge, Sweep, Roar }

    /// <summary>
    /// The brute's and the boss's own moves, each with a wind-up one can see and hear (EnemyCues),
    /// and a moment afterwards in which it can be punished:
    ///  - the slam (the brute always, the boss when near): an overhead blow with a long wind-up;
    ///    where it strikes the floor a shock knocks down whoever is within reach of it and pushes
    ///    those a little further away; one that meets nobody leaves it stuck for a moment;
    ///  - the lunge (the boss): it crouches, then runs at a target that keeps its distance and
    ///    thrusts as it arrives, and stands a moment afterwards;
    ///  - the sweep (the boss): two wide cuts, one after the other, then a breath;
    ///  - the roar (the boss, once, at half its health): it stands and roars, everybody near is
    ///    thrown back, two skeletons come (<see cref="ISkeletonSummoner"/>), and from then on it is
    ///    quicker and goes from a sweep straight into a slam.
    /// The boss has these only where the enemies press («Обычно», «Жестоко»); at «Спокойно» it is
    /// what it was. The brute always has its slam (there are no brutes at «Спокойно»).
    /// All of it is intent and the swings of the arm, but for the shock and the roar's push, which
    /// are kicks to the bodies near, as a blow is (ActiveRagdoll.ApplyImpact).
    /// </summary>
    public partial class SkeletonBrain
    {
        /// <summary>The move under way, if any.</summary>
        public EnemyMove CurrentMove { get; private set; }
        /// <summary>Moves made so far, by kind (tests, the log).</summary>
        public int Slams { get; private set; }
        public int Lunges { get; private set; }
        public int Sweeps { get; private set; }
        /// <summary>Bodies the slams' shocks have knocked down, and pushed.</summary>
        public int ShockKnockdowns { get; private set; }
        public int ShockPushes { get; private set; }
        /// <summary>Seconds it has spent stuck after a slam that met nobody.</summary>
        public float TimeStuck { get; private set; }
        /// <summary>The boss is in its second phase (it has roared).</summary>
        public bool PhaseTwo { get; private set; }
        /// <summary>How many it called.</summary>
        public int Summoned { get; private set; }

        /// <summary>The boss's numbers for its moves, the brute's slam: chosen by Claude.</summary>
        public static class MoveTuning
        {
            /// <summary>Metres in front of it where the slam strikes, the shock's reach, and within how much of that it knocks a body down.</summary>
            public const float ShockAhead = 1.0f, ShockReach = 2.3f, KnockWithin = 1.35f;
            /// <summary>m/s of the kick: at the middle (6 and more knocks down: ActiveRagdoll.ApplyImpact) and at the edge.</summary>
            public const float ShockKick = 7f, ShockEdgeKick = 2.5f;
            /// <summary>What the shock does to one knocked down (blunt; times the enemy's damage factor).</summary>
            public const float ShockDamage = 7f;
            /// <summary>Seconds stuck after a slam that met nobody: the brute's, the boss's.</summary>
            public const float BruteStuck = 1.7f, WardenStuck = 1.2f;
            /// <summary>Seconds between two slams of the boss, two sweeps, two lunges.</summary>
            public const float SlamEvery = 5f, SweepEvery = 4f, LungeEvery = 4.5f;
            /// <summary>The lunge: from how far (metres), the crouch before it (s), how long it runs at most, the breath after it.</summary>
            public const float LungeFrom = 2.4f, LungeTo = 6f, LungeCrouch = 0.55f, LungeRun = 1.1f, LungeBreath = 1f;
            /// <summary>The leap as the lunge's thrust begins: seconds, and metres at most.</summary>
            public const float LeapSeconds = 0.22f, LeapMost = 1.8f;
            /// <summary>Metres from the target the leap means to end at, and the most it may go at (m/s; the player's dash: 11).</summary>
            public const float LeapTo = 1.1f, LeapSpeedMost = 8f;
            /// <summary>Seconds a target may keep out of reach (poking from a spear's length, circling) before the lunge answers it.</summary>
            public const float KeptAwayFor = 1.2f;
            /// <summary>The breath after a sweep.</summary>
            public const float SweepBreath = 0.8f;
            /// <summary>The roar: at what share of its health, how long it stands, its reach and push (m/s), and how much quicker it is after.</summary>
            public const float RoarAt = 0.5f, RoarSeconds = 1.1f, RoarReach = 4.5f, RoarPush = 4.5f, PhaseTwoSpeed = 1.25f;
            /// <summary>How many it calls, once.</summary>
            public const int Calls = 2;
            /// <summary>Times what a blow takes of its poise while a move is under way: a light cut does not break a slam off.</summary>
            public const float SteadyInAMove = 0.35f;
        }

        float _moveTime;
        int _moveStage;
        float _slamIn, _sweepIn, _lungeIn;
        float _keptAway;
        float _stuck;
        bool _shocked, _landed, _hitHooked;
        Sword _hookedSword;

        float _blunt = -1f, _penetrating;

        /// <summary>Set in its footing while a move goes on (<see cref="MoveTuning.SteadyInAMove"/>), and as it was after.</summary>
        void Steady(bool steady)
        {
            if (_health == null) return;
            _health.Braced = steady;
            var rules = _health.PoiseRules;
            if (steady && _blunt < 0f)
            {
                _blunt = rules.LossPerBlunt;
                _penetrating = rules.LossPerPenetrating;
                rules.LossPerBlunt *= MoveTuning.SteadyInAMove;
                rules.LossPerPenetrating *= MoveTuning.SteadyInAMove;
            }
            else if (!steady && _blunt >= 0f)
            {
                rules.LossPerBlunt = _blunt;
                rules.LossPerPenetrating = _penetrating;
                _blunt = -1f;
            }
        }

        void ForgetMoves()
        {
            Steady(false);
            CurrentMove = EnemyMove.None;
            _stuck = 0f;
            if (_arm != null && HasMoves) _arm.AutoParry = true;
        }

        bool HasMoves => Tactical && (Kind == EnemyKind.Brute || (Kind == EnemyKind.Warden && Presses));

        /// <summary>
        /// The moves, each frame before the ordinary fight (<see cref="Decide"/>). True while a
        /// move (or being stuck) has the body: the intent is the move's.
        /// </summary>
        bool RunMoves(ref CharacterIntent intent, Vector3 dir, float distance, float dt)
        {
            if (!HasMoves || _arm == null || _arm.Swing == null) return false;
            HookHits();
            _slamIn -= dt;
            _sweepIn -= dt;
            _lungeIn -= dt;
            ReachOf(_arm, out float best, out float furthest);
            _keptAway = distance > furthest + 0.3f && distance < MoveTuning.LungeTo ? _keptAway + dt : 0f;

            // Stuck after a slam that met nobody: it stands there, its weapon down, and does not parry.
            if (_stuck > 0f)
            {
                _stuck -= dt;
                TimeStuck += dt;
                Phase = SkeletonPhase.Recover;
                _arm.AutoParry = _stuck <= 0f;
                intent.HasAim = false;
                return true;
            }
            _arm.AutoParry = true;

            if (CurrentMove != EnemyMove.None)
            {
                ContinueMove(ref intent, dir, distance, best, dt);
                return true;
            }
            if (Phase == SkeletonPhase.WindUp || Phase == SkeletonPhase.Cut) return false; // an ordinary swing under way: it is finished as one
            // Half its health gone: the roar, before anything else (whatever its arm is doing between swings).
            if (Kind == EnemyKind.Warden && !PhaseTwo && _health != null && Mathf.Min(_health.Wounds, _health.Daze) <= MoveTuning.RoarAt * _health.MaxHealth && !_arm.IsSwinging)
                return BeginMove(EnemyMove.Roar, ref intent);
            if (!ArmReady() || _arm.Swing.LockLeft > 0f || (_health != null && !_health.PoiseAllowsAttack)) return false;
            if (IsDown(Target.Ragdoll) || OnItsFeetFor(Target) < GetUpGrace) return false;
            bool facing = Vector3.Angle(Forward(), dir) < 40f;

            if (Kind == EnemyKind.Warden)
            {
                if (_lungeIn <= 0f && distance >= MoveTuning.LungeFrom && distance <= MoveTuning.LungeTo && (_keptAway >= MoveTuning.KeptAwayFor || TargetSwingsFromAfar(distance)))
                    return BeginMove(EnemyMove.Lunge, ref intent);
                if (facing && distance <= furthest + 0.1f)
                {
                    if (_sweepIn <= 0f && (_slamIn > 0f || Random01() < 0.55f)) return BeginMove(EnemyMove.Sweep, ref intent);
                    if (_slamIn <= 0f) return BeginMove(EnemyMove.Slam, ref intent);
                }
                return false;
            }
            // The brute: every blow it strikes is the slam.
            if (facing && distance <= MoveTuning.ShockAhead + MoveTuning.KnockWithin + 0.2f && _cooldown <= 0f) return BeginMove(EnemyMove.Slam, ref intent);
            return false;
        }

        /// <summary>The target swings at it from further than it can reach back (a spear poking it).</summary>
        bool TargetSwingsFromAfar(float distance)
        {
            if (!Target.TryGetComponent<SwordArmController>(out var arm) || !arm.IsSwinging) return false;
            ReachOf(_arm, out _, out float furthest);
            return distance > furthest;
        }

        bool _leapt; // the lunge's leap is made

        bool BeginMove(EnemyMove move, ref CharacterIntent intent)
        {
            CurrentMove = move;
            Steady(true);
            _moveTime = 0f;
            _moveStage = 0;
            _shocked = _landed = _leapt = false;
            _strike = false;
            switch (move)
            {
                case EnemyMove.Slam:
                    Slams++;
                    _slamIn = MoveTuning.SlamEvery;
                    StartSwing(SwingKind.Heavy, ref intent);
                    EnemyCues.Raise(_health, EnemyCue.Slam, WindUpSeconds(SwingKind.Heavy));
                    break;
                case EnemyMove.Sweep:
                    Sweeps++;
                    _sweepIn = MoveTuning.SweepEvery;
                    StartSwing(SwingKind.Forehand, ref intent);
                    EnemyCues.Raise(_health, EnemyCue.Sweep, WindUpSeconds(SwingKind.Forehand));
                    break;
                case EnemyMove.Lunge:
                    Lunges++;
                    _lungeIn = MoveTuning.LungeEvery;
                    _keptAway = 0f;
                    _swingCount = _arm.Swing.Count; // (the last lunge's thrust is not this one's)
                    Phase = SkeletonPhase.WindUp;
                    EnemyCues.Raise(_health, EnemyCue.Lunge, MoveTuning.LungeCrouch + WindUpSeconds(SwingKind.Thrust));
                    break;
                case EnemyMove.Roar:
                    PhaseTwo = true;
                    Phase = SkeletonPhase.WindUp;
                    EnemyCues.Raise(_health, EnemyCue.Roar, MoveTuning.RoarSeconds);
                    break;
            }
            return true;
        }

        void StartSwing(SwingKind kind, ref CharacterIntent intent)
        {
            _swing = kind;
            Phase = SkeletonPhase.WindUp;
            _phaseTime = 0f;
            AttacksStarted++;
            _swingCount = _arm.Swing.Count;
            HoldSwing(ref intent);
        }

        void EndMove(float breath)
        {
            Steady(false);
            CurrentMove = EnemyMove.None;
            Phase = SkeletonPhase.Recover;
            EndAttack(breath);
        }

        void ContinueMove(ref CharacterIntent intent, Vector3 dir, float distance, float best, float dt)
        {
            _moveTime += dt;
            // In a move it keeps its eyes on its target. (Nothing else looks while a move has the body: it
            // aimed at where it had last seen the target before the move, and thrust a lunge at that place.)
            if (Target != null && Target.Ragdoll != null)
            {
                _targetSeenAt = Target.Ragdoll.Pelvis.position;
                _targetSeen = Target;
                if (Presses) SeeMovement();
            }
            var aim = AimAt();
            intent.HasAim = true;
            intent.AimPoint = new Vector3(aim.x, _ragdoll.Pelvis.position.y, aim.z);
            bool begun = _arm.Swing.Count != _swingCount, swinging = begun && _arm.IsSwinging;
            float progress = swinging ? _arm.Swing.Progress : 0f;
            switch (CurrentMove)
            {
                case EnemyMove.Slam:
                    if (swinging && progress >= _arm.Swing.ActiveFrom(SwingKind.Heavy) && Phase == SkeletonPhase.WindUp)
                    {
                        Phase = SkeletonPhase.Cut;
                        CutsMade++;
                    }
                    if (swinging && !_shocked && progress >= ShockProgress) Shock();
                    if ((begun && !swinging) || (!begun && _moveTime > WindUpPatience))
                    {
                        bool missed = _shocked && !_landed && _knockedNow == 0;
                        EndMove(0.2f);
                        if (missed)
                        {
                            _stuck = Kind == EnemyKind.Brute ? MoveTuning.BruteStuck : MoveTuning.WardenStuck;
                            EnemyCues.Raise(_health, EnemyCue.Stuck, 0f);
                        }
                        return;
                    }
                    if (progress < _arm.SwingRules.FeintUntil) HoldSwing(ref intent);
                    // A step into it while it can still be steered: the slam is not stepped back from for free.
                    if (progress < _arm.SwingRules.SteerUntil && distance > MoveTuning.ShockAhead + 0.2f && GroundThatWay(dir, StepBackProbe)) intent.Move = new Vector2(dir.x, dir.z) * 0.6f;
                    return;

                case EnemyMove.Sweep:
                    if ((begun && !swinging) || (!begun && _moveTime > WindUpPatience))
                    {
                        if (_moveStage == 0 && begun)
                        {
                            // The second cut at once, from the other side.
                            _moveStage = 1;
                            _arm.Swing.Reset();
                            StartSwing(SwingKind.Backhand, ref intent);
                            return;
                        }
                        // In its second phase the sweep goes straight into a slam, if the target is still there.
                        if (PhaseTwo && _moveStage == 1 && _slamIn <= 0f && distance <= best + 0.6f)
                        {
                            _arm.Swing.Reset();
                            CurrentMove = EnemyMove.None;
                            BeginMove(EnemyMove.Slam, ref intent);
                            return;
                        }
                        EndMove(MoveTuning.SweepBreath);
                        return;
                    }
                    if (swinging && progress >= _arm.Swing.ActiveFrom(_arm.Swing.Kind)) Phase = SkeletonPhase.Cut;
                    if (progress < _arm.SwingRules.FeintUntil) HoldSwing(ref intent);
                    if (distance > best && GroundThatWay(dir, StepBackProbe)) intent.Move = new Vector2(dir.x, dir.z) * 0.7f;
                    return;

                case EnemyMove.Lunge:
                    if (_moveStage == 0)
                    {
                        // The crouch: it stands, turned to the target.
                        if (_moveTime < MoveTuning.LungeCrouch) return;
                        _moveStage = 1;
                        _moveTime = 0f;
                        _swingCount = _arm.Swing.Count;
                        AttacksStarted++;
                    }
                    if (_moveStage == 1)
                    {
                        // It runs first, and thrusts when the target is nearly in reach (a thrust begun at once was over before it arrived).
                        ReachOf(_arm, out _, out float reach);
                        if (!begun && _arm.Swing.Count == _swingCount && (distance <= reach + 0.6f || _moveTime > 0.6f) && ArmReady())
                        {
                            _swing = SwingKind.Thrust;
                            HoldSwing(ref intent);
                        }
                        if (swinging && !_leapt && progress >= _arm.Swing.ActiveFrom(SwingKind.Thrust) - 0.08f)
                        {
                            // The leap, as the point comes out: the legs throw it at where the target is now. Aside (a dash), not back, is the way out.
                            _leapt = true;
                            // (On top of the speed it runs at: a target that backs away at a walk is still caught.)
                            float gap = Mathf.Clamp(distance - MoveTuning.LeapTo, 0.3f, MoveTuning.LeapMost);
                            float runs = Mathf.Max(0f, Vector3.Dot(_ragdoll.HorizontalVelocity, dir));
                            _ragdoll.Burst(dir * Mathf.Min(runs + gap / MoveTuning.LeapSeconds, MoveTuning.LeapSpeedMost), MoveTuning.LeapSeconds, 0.15f);
                        }
                        if (swinging && progress >= _arm.Swing.ActiveFrom(SwingKind.Thrust)) Phase = SkeletonPhase.Cut;
                        if (begun && progress < _arm.SwingRules.FeintUntil) HoldSwing(ref intent);
                        // Runs at where the target will be, until it is there or the run is over.
                        if (_moveTime < MoveTuning.LungeRun + 0.4f && distance > best - 0.1f && GroundThatWay(dir, StepBackProbe))
                        {
                            intent.Move = new Vector2(dir.x, dir.z);
                            intent.Run = true;
                        }
                        if ((begun && !swinging) || (!begun && _moveTime > WindUpPatience))
                        {
                            _moveStage = 2;
                            _moveTime = 0f;
                            Phase = SkeletonPhase.Recover;
                        }
                        return;
                    }
                    // The breath: it stands where the lunge took it.
                    if (_moveTime >= MoveTuning.LungeBreath) EndMove(0.2f);
                    intent.HasAim = false;
                    return;

                case EnemyMove.Roar:
                    if (_moveTime < MoveTuning.RoarSeconds) return;
                    Roar();
                    EndMove(0.3f);
                    return;
            }
        }

        // When in a heavy swing the blow comes down on the floor (progress, 0..1).
        const float ShockProgress = 0.66f;
        int _knockedNow;

        /// <summary>The slam strikes the floor: whoever is near is knocked down, who is a little further pushed back.</summary>
        void Shock()
        {
            _shocked = true;
            _knockedNow = 0;
            var at = _ragdoll.Pelvis.position + Forward() * MoveTuning.ShockAhead;
            at.y = 0f;
            EnemyCues.Raise(_health, EnemyCue.Shock, 0f);
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var other = all[i];
                if (other == null || other == _health || other.IsDead || other.IsReplica || other.gameObject.scene != gameObject.scene) continue;
                if (_health == null || !Factions.AreHostile(_health.Faction, other.Faction)) continue;
                var body = other.Ragdoll;
                if (body == null || body.IsPuppet || body.Parts == null || body.Parts.Length == 0 || !body.IsGrounded) continue;
                var away = body.Pelvis.position - at;
                away.y = 0f;
                float d = away.magnitude;
                if (d > MoveTuning.ShockReach) continue;
                var way = d > 0.05f ? away / d : Forward();
                bool knock = d <= MoveTuning.KnockWithin;
                float kick = knock ? MoveTuning.ShockKick : Mathf.Lerp(MoveTuning.ShockEdgeKick + 1.5f, MoveTuning.ShockEdgeKick, (d - MoveTuning.KnockWithin) / (MoveTuning.ShockReach - MoveTuning.KnockWithin));
                if (knock) body.ApplyImpact(BodyPartId.Pelvis, way * kick + Vector3.up * 1.5f);
                else
                {
                    body.Shove(way * kick, 0.4f);
                    body.Stagger(0.6f);
                }
                if (knock)
                {
                    float damage = MoveTuning.ShockDamage * (_arm.StrikeBonus > 0f ? _arm.StrikeBonus : 1f);
                    other.ApplyHit(new HitInfo { Part = BodyPartId.Pelvis, Point = body.Pelvis.position, Velocity = way * kick, Damage = damage, Blunt = damage, Attacker = gameObject, Source = HitSource.Shock });
                    ShockKnockdowns++;
                    _knockedNow++;
                }
                else ShockPushes++;
            }
        }

        /// <summary>The roar's end: everybody near is thrown back; it is quicker from now on; and it calls for help, once.</summary>
        void Roar()
        {
            SwingSpeed *= MoveTuning.PhaseTwoSpeed;
            var self = _ragdoll.Pelvis.position;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var other = all[i];
                if (other == null || other == _health || other.IsDead || other.IsReplica || other.gameObject.scene != gameObject.scene) continue;
                if (_health == null || !Factions.AreHostile(_health.Faction, other.Faction)) continue;
                var body = other.Ragdoll;
                if (body == null || body.IsPuppet || body.Parts == null || body.Parts.Length == 0) continue;
                var away = body.Pelvis.position - self;
                away.y = 0f;
                float d = away.magnitude;
                if (d > MoveTuning.RoarReach) continue;
                var way = d > 0.05f ? away / d : -Forward();
                // Thrown back, not down: the whole body slides away, its feet finding little hold for a moment.
                body.Shove(way * Mathf.Lerp(MoveTuning.RoarPush, 2f, d / MoveTuning.RoarReach), 0.6f);
                body.Stagger(0.5f);
            }
            if (World is ISkeletonSummoner summoner) Summoned += summoner.Summon(this, MoveTuning.Calls);
        }

        /// <summary>Its own blade's hits: a slam that lands is not a miss.</summary>
        void HookHits()
        {
            var sword = _arm.Sword;
            if (ReferenceEquals(sword, _hookedSword)) return;
            if (_hookedSword is object) _hookedSword.Hit -= OnOwnHit;
            _hookedSword = sword;
            if (sword != null) sword.Hit += OnOwnHit;
        }

        void OnOwnHit(HitInfo hit, Health target, float final)
        {
            if (CurrentMove == EnemyMove.Slam) _landed = true;
        }
    }
}
