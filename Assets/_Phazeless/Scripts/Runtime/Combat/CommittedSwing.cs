using UnityEngine;

namespace Phazeless.Combat
{
    public enum SwingKind
    {
        None,
        /// <summary>From the wielder's right across to the left.</summary>
        Forehand,
        /// <summary>From the left across to the right.</summary>
        Backhand,
        Thrust,
        /// <summary>Overhead, slower, hits harder.</summary>
        Heavy,
    }

    public enum SwingEvent
    {
        None,
        Began,
        /// <summary>Let go early: the swing is called off.</summary>
        Feinted,
        /// <summary>Broken off by a blow (too little poise) or by <see cref="CommittedSwing.Break"/>.</summary>
        Broken,
        Finished,
    }

    /// <summary>What the wielder asks for and how it is doing, for one step of <see cref="CommittedSwing"/>.</summary>
    public struct SwingRequest
    {
        /// <summary>Held state, not presses: Attack, and with it the thrust modifier and the double-click.</summary>
        public bool Attack, Thrust, Heavy;
        /// <summary>Degrees from where the body points to the cursor, + to the right.</summary>
        public float CursorAngle;
        /// <summary>Standing, armed, not thrown back: a swing may begin.</summary>
        public bool CanBegin;
        /// <summary>0..1.</summary>
        public float Poise;
        /// <summary>Poise below which no attack begins and a swing breaks off.</summary>
        public float AttackPoise;
    }

    /// <summary>
    /// The rules of a committed swing, without any body: which swing begins when, how far it is
    /// (<see cref="Progress"/> 0..1), when its blade is live, when it can still be steered or
    /// called off, and what it costs in time. SwordArmController steps it once per physics step
    /// and turns the progress into a pose.
    /// </summary>
    public sealed class CommittedSwing
    {
        readonly SwingTuning _rules;
        WeaponStats _weapon;
        bool _heavyHeld;        // in the last step
        bool _heavyDue;         // a double-click that has not become a swing yet
        bool _lockedByFeint;

        public CommittedSwing(SwingTuning rules, WeaponStats weapon)
        {
            _rules = rules;
            _weapon = weapon;
        }

        /// <summary>Another weapon in hand: a swing under way is over, and the next may begin after this long.</summary>
        public void Rearm(WeaponStats weapon, float lockSeconds)
        {
            Break();
            _weapon = weapon;
            LockLeft = Mathf.Max(LockLeft, lockSeconds);
            _lockedByFeint = false;
        }

        /// <summary>The swing under way; None between swings.</summary>
        public SwingKind Kind { get; private set; }
        public bool IsSwinging => Kind != SwingKind.None;
        public float Progress { get; private set; }
        /// <summary>Swings begun so far.</summary>
        public int Count { get; private set; }
        /// <summary>Seconds until the next attack may begin.</summary>
        public float LockLeft { get; private set; }
        /// <summary>Seconds since the last swing ended, however it ended.</summary>
        public float SinceAttack { get; private set; } = float.PositiveInfinity;

        // ------------------------------------------------------------------ a run's card: the return cut
        /// <summary>
        /// A run's card (PlayerMoves sets it): a cut from one side that is finished (not called off,
        /// not broken) may be answered at once by the cut from the other side, with no pause between
        /// and faster: right to left, then left to right. It is a swing like any other (the blade has
        /// to meet a body); the return cut does not itself make another. Off for everybody else.
        /// </summary>
        public bool FollowUp;
        /// <summary>How this wielder holds itself (a player's path; Normal for everybody else): see <see cref="Stance"/> and <see cref="StanceTuning"/>.</summary>
        public Stance Stance;
        /// <summary>Swings begun in each stance (tests).</summary>
        public readonly int[] BegunIn = new int[StanceTuning.Count];
        float _hastenBy = 1f, _hasteReady = 1f, _haste = 1f;
        /// <summary>Times the speed of a return cut; seconds after the first cut ended in which the button may still be pressed for it.</summary>
        public const float FollowUpSpeed = 1.5f, FollowUpWindow = 0.35f;
        /// <summary>The swing under way is a return cut.</summary>
        public bool IsFollowUp { get; private set; }
        /// <summary>Return cuts begun so far.</summary>
        public int FollowUps { get; private set; }
        SwingKind _followUpKind;
        float _followUpLeft;

        public bool SteeringLocked => IsSwinging && Progress >= _rules.SteerUntil;
        public bool IsLive => IsSwinging && Progress >= ActiveFrom(Kind) && Progress < _rules.FollowThroughFrom;
        public float DamageMultiplier => (Kind == SwingKind.Heavy ? _rules.HeavyMultiplier : Kind == SwingKind.Thrust ? _rules.ThrustMultiplier : 1f) * StanceTuning.Damage(Stance);

        public float ActiveFrom(SwingKind kind) =>
            kind == SwingKind.Thrust ? _rules.ThrustActiveFrom : kind == SwingKind.Heavy ? _rules.HeavyActiveFrom : _rules.ActiveFrom;

        /// <summary>Seconds from the end of an attack to the next.</summary>
        public float Cooldown => _rules.CooldownSeconds + _rules.CooldownPerRecovery * _weapon.RecoveryFactor;

        /// <summary>Seconds without an attack after calling one off at this progress: one to three times the least.</summary>
        public float FeintLock(float progress)
        {
            float t = Mathf.SmoothStep(0f, 1f, progress / Mathf.Max(_rules.FeintUntil, 1e-3f));
            return (1f + 2f * t) * (_rules.FeintLockSeconds + _rules.FeintLockPerRecovery * _weapon.RecoveryFactor);
        }

        /// <summary>Which swing a press makes.</summary>
        public SwingKind Choose(bool thrust, bool heavy, float cursorAngle) =>
            Stance == Stance.Heavy || (heavy && Stance != Stance.Quick) ? SwingKind.Heavy
            : thrust && _weapon.CanThrust ? SwingKind.Thrust
            : cursorAngle > _rules.SideAngle ? SwingKind.Backhand
            : SwingKind.Forehand;

        /// <summary>Progress per second at this progress, for a steady body.</summary>
        public float RateAt(SwingKind kind, float progress)
        {
            float shape;
            if (kind == SwingKind.Thrust)
            {
                shape = progress < 0.4f ? 1.2f * progress + 0.5f : 1.2f;
            }
            else
            {
                float d = Mathf.Abs(progress - 0.5f);
                shape = 1f - _weapon.EndSlowdown * 0.833f * (d + d * d);
            }
            float seconds = kind == SwingKind.Thrust ? _rules.ThrustSeconds : kind == SwingKind.Heavy ? _rules.HeavySeconds : _rules.CutSeconds;
            return _weapon.SwingRate * Mathf.Max(0.05f, shape) / Mathf.Max(0.05f, seconds);
        }

        /// <param name="request">See <see cref="SwingRequest"/>.</param>
        /// <param name="speed">How fast this wielder swings (1 = as the rules say).</param>
        /// <param name="dt">Seconds.</param>
        public SwingEvent Step(in SwingRequest request, float speed, float dt)
        {
            if (request.Heavy && !_heavyHeld) _heavyDue = true;
            else if (!request.Heavy || !request.Attack) _heavyDue = false;
            _heavyHeld = request.Heavy;
            if (Stance == Stance.Quick || Stance == Stance.Heavy) _heavyDue = false; // (Quick has no heavy blow; in Heavy every blow is one)
            LockLeft = Mathf.Max(0f, LockLeft - dt);

            if (IsSwinging)
            {
                if (request.Poise < request.AttackPoise)
                {
                    Break();
                    return SwingEvent.Broken;
                }
                // The second click of a double-click turns the swing the first one began into a heavy one.
                if (_heavyDue && Kind != SwingKind.Heavy && Progress < _rules.FeintUntil && request.CanBegin) return Begin(SwingKind.Heavy);
                if (!request.Attack && Progress < _rules.FeintUntil)
                {
                    End(FeintLock(Progress));
                    _lockedByFeint = true;
                    return SwingEvent.Feinted;
                }
                // A shaken body swings slower.
                float steadiness = request.Poise < 1f ? request.Poise * request.Poise : 1f;
                Progress += RateAt(Kind, Progress) * Mathf.Max(0.01f, speed) * steadiness * (IsFollowUp ? FollowUpSpeed : 1f) * StanceTuning.Speed(Stance) * _haste * dt;
                if (Progress < 1f) return SwingEvent.None;
                bool answerable = (FollowUp || Stance == Stance.Quick) && !IsFollowUp && (Kind == SwingKind.Forehand || Kind == SwingKind.Backhand);
                var finished = Kind;
                End(Cooldown);
                if (answerable)
                {
                    _followUpKind = finished == SwingKind.Forehand ? SwingKind.Backhand : SwingKind.Forehand;
                    _followUpLeft = FollowUpWindow;
                }
                return SwingEvent.Finished;
            }

            SinceAttack += dt;
            if (_followUpLeft > 0f)
            {
                _followUpLeft -= dt;
                if (request.Attack && request.CanBegin && request.Poise >= request.AttackPoise && !_heavyDue && !request.Thrust)
                {
                    _followUpLeft = 0f;
                    var ev = Begin(_followUpKind);
                    IsFollowUp = true;
                    FollowUps++;
                    return ev;
                }
            }
            if (!request.Attack || !request.CanBegin || request.Poise < request.AttackPoise) return SwingEvent.None;
            // The lock of the first click's feint does not hold up the second click of a double-click.
            if (LockLeft > 0f && !(_heavyDue && _lockedByFeint)) return SwingEvent.None;
            return Begin(Choose(request.Thrust, _heavyDue, request.CursorAngle));
        }

        /// <summary>No attack begins for at least this long (a dash, a kick).</summary>
        public void Hold(float seconds)
        {
            LockLeft = Mathf.Max(LockLeft, seconds);
            _followUpLeft = 0f;
        }

        /// <summary>
        /// The swing under way, once over, lets the next begin at once (no pause after it) and that one
        /// goes this many times faster (Flourish). Kept until the swing ends.
        /// </summary>
        public void Hasten(float factor) => _hastenBy = Mathf.Max(_hastenBy, factor);

        /// <summary>The next swing is a hastened one (Hasten was called on the one before).</summary>
        public bool Hastened => _hasteReady > 1f;

        /// <summary>Is the swing under way still winding up (its blade not live yet)?</summary>
        public bool WindingUp => IsSwinging && Progress < ActiveFrom(Kind);

        /// <summary>As new: no swing, no pause to wait for.</summary>
        public void Reset()
        {
            Break();
            LockLeft = 0f;
            SinceAttack = float.PositiveInfinity;
        }

        /// <summary>The swing is stopped from outside (it met a weapon, the body went down).</summary>
        public void Break()
        {
            if (IsSwinging) End(Cooldown);
            _followUpLeft = 0f; // no return cut after a swing that was stopped
        }

        SwingEvent Begin(SwingKind kind)
        {
            IsFollowUp = false;
            _followUpLeft = 0f;
            Kind = kind;
            Progress = 0f;
            LockLeft = 0f;
            _lockedByFeint = false;
            _heavyDue = false; // one heavy swing per double-click, however long the button stays down
            _haste = _hasteReady;
            _hasteReady = 1f;
            BegunIn[(int)Stance % StanceTuning.Count]++;
            Count++;
            return SwingEvent.Began;
        }

        void End(float lockSeconds)
        {
            if (_hastenBy > 1f)
            {
                lockSeconds = 0f;
                _hasteReady = _hastenBy;
                _hastenBy = 1f;
            }
            _haste = 1f;
            IsFollowUp = false;
            _followUpLeft = 0f;
            Kind = SwingKind.None;
            Progress = 0f;
            SinceAttack = 0f;
            LockLeft = lockSeconds;
            _lockedByFeint = false;
        }
    }

    /// <summary>Tells the second click of a double-click, on the side where the clicks are made.</summary>
    public struct DoubleClick
    {
        bool _held, _second, _armed;
        double _pressedAt;

        /// <summary>Call every frame. True from the second press until it is let go.</summary>
        public bool Step(bool held, double now, float window)
        {
            if (held && !_held)
            {
                _second = _armed && now - _pressedAt <= window;
                _armed = !_second; // a third click begins anew
                _pressedAt = now;
            }
            else if (!held)
            {
                _second = false;
            }
            _held = held;
            return _second;
        }
    }
}
