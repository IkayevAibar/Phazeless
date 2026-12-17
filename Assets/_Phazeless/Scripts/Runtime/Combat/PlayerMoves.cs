using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// The numbers of the dash and the kick (the Committed combat mode). Each is a default chosen by
    /// Claude, kept here by name and listed in STATUS.md.
    /// </summary>
    public static partial class MoveTuning
    {
        // ------------------------------------------------------------------ dash
        /// <summary>m/s the legs drive the body at during a dash.</summary>
        public const float DashSpeed = 11.5f;
        /// <summary>Seconds of that drive; with the first push and the brake about 2.7 m on a bare floor.</summary>
        public const float DashSeconds = 0.22f;
        /// <summary>Seconds of hard braking after it (back to walking speed).</summary>
        public const float DashBrakeSeconds = 0.12f;
        /// <summary>Seconds from the press in which blows mostly pass.</summary>
        public const float DashProtectedSeconds = 0.2f;
        /// <summary>What a blow in that moment still does: damage, poise and force times this.</summary>
        public const float DashProtectedTakes = 0.15f;
        /// <summary>Dashes that may be made one after another; each comes back by itself.</summary>
        public const int DashCharges = 2;
        /// <summary>Seconds for one spent charge to come back (one at a time).</summary>
        public const float DashRechargeSeconds = 1.8f;
        /// <summary>Seconds at least between two dashes, charges or not.</summary>
        public const float DashMinGap = 0.35f;
        /// <summary>Seconds a press is kept when the dash cannot be made at once (a blow in flight, the last dash still going).</summary>
        public const float BufferSeconds = 0.2f;
        /// <summary>Seconds after a dash begins before an attack may begin (the dash's cost: no blow out of it at once).</summary>
        public const float DashNoAttackSeconds = 0.25f;
        /// <summary>Least body strength (ActiveRagdoll.Strength) for a dash or a kick: not while staggered hard or getting up.</summary>
        public const float MinStrength = 0.5f;
        /// <summary>Move input shorter than this is "standing": the dash goes backwards.</summary>
        public const float StandingMove = 0.2f;
    }

    /// <summary>
    /// The dash (Space) and the kick (RMB) of a character, the Committed combat mode only. Fed by
    /// <see cref="CharacterIntentDriver.Apply"/> with each intent, so the local player, a co-op
    /// client's body on the host, the autopilot and the tests all go one way; made there the first
    /// time an intent asks for either, so a body that never does carries none of this.
    ///
    /// A press is taken at once if it can be (the dash: the body is pushed in the same frame), else
    /// kept for <see cref="MoveTuning.BufferSeconds"/> and taken as soon as it can.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed partial class PlayerMoves : MonoBehaviour
    {
        ActiveRagdoll _ragdoll;
        Health _health;
        SwordArmController _arm;

        float _charge = MoveTuning.DashCharges;
        float _lastDash = float.NegativeInfinity;
        float _dashAskedAt = float.NegativeInfinity;
        Vector2 _move;

        /// <summary>Dashes made.</summary>
        public int Dashes { get; private set; }
        /// <summary>Dashes there are now (whole charges).</summary>
        public int Charges => Mathf.FloorToInt(_charge + 1e-4f);
        /// <summary>0..1: how far the next charge is back (1 when all are there).</summary>
        public float NextCharge => _charge >= MoveTuning.DashCharges ? 1f : _charge - Mathf.Floor(_charge);
        /// <summary>The dash under way.</summary>
        public bool Dashing => _ragdoll != null && _ragdoll.Bursting && Time.time - _lastDash < MoveTuning.DashSeconds + 0.05f;
        /// <summary>A dash was made: who, which way (level, unit).</summary>
        public event System.Action<PlayerMoves, Vector3> Dashed;
        /// <summary>Upgrades of a run (PlayerUpgrades): charges, and what a dash does to whom it goes through.</summary>
        [System.NonSerialized] public int ExtraCharges;

        int MaxCharges => MoveTuning.DashCharges + Mathf.Max(0, ExtraCharges);

        public ActiveRagdoll Ragdoll => _ragdoll;
        public Health Health => _health;

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            _health = GetComponent<Health>();
        }

        SwordArmController Arm => _arm != null ? _arm : (_arm = GetComponent<SwordArmController>());

        /// <summary>One frame's intent (from the driver): the presses in it are taken or kept.</summary>
        public void Take(in CharacterIntent intent)
        {
            _move = intent.Move;
            if (intent.Dash) _dashAskedAt = Time.time;
            if (intent.Kick) _kickAskedAt = Time.time;
            TryPending();
        }

        void Update() => TryPending();

        void FixedUpdate()
        {
            float max = MaxCharges;
            if (_charge < max) _charge = Mathf.Min(max, _charge + Time.fixedDeltaTime / MoveTuning.DashRechargeSeconds);
            RunLater();
            StepKick();
            TryPending();
        }

        void TryPending()
        {
            if (Time.time - _dashAskedAt <= MoveTuning.BufferSeconds && TryDash()) _dashAskedAt = float.NegativeInfinity;
            if (Time.time - _kickAskedAt <= MoveTuning.BufferSeconds && TryKick()) _kickAskedAt = float.NegativeInfinity;
        }

        /// <summary>Standing, steady, alive, in the Committed mode: may it do anything at all?</summary>
        bool Able()
        {
            if (_ragdoll == null || _ragdoll.Parts == null || _ragdoll.IsPuppet || _ragdoll.IsLimp) return false;
            if (_health == null || _health.IsDead || _health.IsReplica || _health.Mode != CombatMode.Committed) return false;
            if (_ragdoll.Strength < MoveTuning.MinStrength) return false;
            return _ragdoll.IsGrounded || _ragdoll.TimeSinceContact < 0.15f;
        }

        /// <summary>
        /// A blow of its own in the way: a swing whose blade is live, or past it (follow-through) is
        /// not called off: the press waits. One still winding up is called off, and true.
        /// </summary>
        bool OwnSwingAllows()
        {
            var arm = Arm;
            if (arm == null || arm.Swing == null || !arm.Swing.IsSwinging) return true;
            if (!arm.Swing.WindingUp) return false;
            arm.Swing.Break();
            return true;
        }

        bool TryDash()
        {
            if (!Able() || _charge < 1f || Time.time - _lastDash < MoveTuning.DashMinGap || Kicking) return false;
            if (!OwnSwingAllows()) return false;

            var dir = new Vector3(_move.x, 0f, _move.y);
            if (dir.magnitude < MoveTuning.StandingMove)
            {
                dir = -_ragdoll.FacingDirection;
                dir.y = 0f;
            }
            if (dir.sqrMagnitude < 1e-4f) dir = -(_ragdoll.Pelvis.rotation * Vector3.forward);
            dir.y = 0f;
            dir.Normalize();

            _charge -= 1f;
            _lastDash = Time.time;
            Dashes++;
            _ragdoll.Burst(dir * MoveTuning.DashSpeed, MoveTuning.DashSeconds, MoveTuning.DashBrakeSeconds);
            _health.ProtectedUntil = Time.time + MoveTuning.DashProtectedSeconds;
            _health.ProtectedTakes = MoveTuning.DashProtectedTakes;
            if (Arm != null && Arm.Swing != null) Arm.Swing.Hold(MoveTuning.DashNoAttackSeconds);
            OnDashBegan(dir);
            Dashed?.Invoke(this, dir);
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Dash, Point = _ragdoll.Pelvis.position, Way = dir, Strength = 0.5f, By = _health });
            return true;
        }

        /// <summary>For the HUD of a body that has never dashed (no component yet): all charges there.</summary>
        public static void ChargesOf(Component body, out int charges, out int max, out float next)
        {
            var m = body != null ? body.GetComponent<PlayerMoves>() : null;
            if (m == null)
            {
                charges = max = MoveTuning.DashCharges;
                next = 1f;
                return;
            }
            charges = m.Charges;
            max = m.MaxCharges;
            next = m.NextCharge;
        }

        partial void OnDashBegan(Vector3 dir);
    }

    public enum MoveCueKind { Dash, Kick, KickLanded, Slam, BodyHit, CrateHit, Spikes, Fire, Burst }

    /// <summary>Something a move did that is to be heard and seen (FeedbackHub listens), on the peer that simulates it.</summary>
    public struct MoveCue
    {
        public MoveCueKind Kind;
        public Vector3 Point, Way;
        /// <summary>0..1.</summary>
        public float Strength;
        /// <summary>Who did it (may be null), and to whom.</summary>
        public Health By, On;
    }

    /// <summary>Where the moves, slams and hazards tell what happened (static: the feedback of whichever scene listens).</summary>
    public static class MoveCues
    {
        public static event System.Action<MoveCue> Happened;
        public static void Tell(in MoveCue cue) => Happened?.Invoke(cue);
    }
}

namespace Phazeless.Combat
{
    /// <summary>
    /// A co-op client's own count of its dash charges, for its HUD: its body is the host's, so it
    /// counts its presses by the same rules (it cannot know of a press the host refused: limp,
    /// mid-blow; then the count is a charge low until it fills again).
    /// </summary>
    public sealed class DashGauge
    {
        public static readonly DashGauge Local = new DashGauge();
        float _charge = MoveTuning.DashCharges, _at, _last = float.NegativeInfinity;
        public int Max = MoveTuning.DashCharges;

        void Catch()
        {
            float now = Time.time;
            _charge = Mathf.Min(Max, _charge + Mathf.Max(0f, now - _at) / MoveTuning.DashRechargeSeconds);
            _at = now;
        }

        public void Pressed()
        {
            Catch();
            if (_charge < 1f || Time.time - _last < MoveTuning.DashMinGap) return;
            _charge -= 1f;
            _last = Time.time;
        }

        public void Read(out int charges, out int max, out float next)
        {
            Catch();
            charges = Mathf.FloorToInt(_charge + 1e-4f);
            max = Max;
            next = _charge >= Max ? 1f : _charge - Mathf.Floor(_charge);
        }

        public void Reset()
        {
            _charge = Max;
            _at = Time.time;
        }
    }
}
