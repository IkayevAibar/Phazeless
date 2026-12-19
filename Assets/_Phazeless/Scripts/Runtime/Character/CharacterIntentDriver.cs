using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// The "apply" half of character control: turns a <see cref="CharacterIntent"/> into
    /// ActiveRagdoll.DesiredVelocity / FacingDirection, a <see cref="SwordArmInput"/> for the
    /// SwordArmController (if there is one and it is enabled) and the debug commands. Reads no
    /// input and never touches a camera, so the local player (<see cref="PlayerController"/>),
    /// the network host replaying a client's intent and AI all drive a body the same way.
    /// Call <see cref="Apply"/> once per frame (from Update).
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    public class CharacterIntentDriver : MonoBehaviour
    {
        public float WalkSpeed = 2.2f;
        public float RunSpeed = 4.5f;
        [Tooltip("Cursor closer than this to the body does not change facing (prevents spinning).")]
        public float AimDeadZone = 0.4f;
        [Tooltip("FreeAim combat mode: degrees per second the body may still turn towards the cursor while attacking. 0 = facing frozen.")]
        public float AttackTurnRate = 90f;
        /// <summary>A factor on walking and running for this moment only (a run's card: fury; PlayerMoves sets it). 1 without it.</summary>
        [System.NonSerialized] public float SpeedFactor = 1f;

        /// <summary>The intent most recently passed to <see cref="Apply"/> (for debugging).</summary>
        public CharacterIntent LastIntent { get; private set; }
        /// <summary>Time.frameCount of the last <see cref="Apply"/> (-1: never).</summary>
        public int LastApplyFrame { get; private set; } = -1;

        ActiveRagdoll _ragdoll;
        SwordArmController _swordArm;
        Armour _armour;
        PlayerMoves _moves;

        ActiveRagdoll Ragdoll => _ragdoll != null ? _ragdoll : (_ragdoll = GetComponent<ActiveRagdoll>());

        // Committed combat mode: the body turns at a limited rate also when it is not attacking.
        bool _committed;
        float _idleTurnRate;

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            _committed = CombatSettings.CurrentMode == CombatMode.Committed;
            _idleTurnRate = CombatSettings.Active.Swings.IdleTurnRate;
        }

        /// <summary>
        /// Apply one frame of intent to the body. Order: DesiredVelocity, sword arm (its
        /// SwingIsWorld projection uses the facing from before this call), facing, debug commands.
        /// </summary>
        public void Apply(in CharacterIntent intent, float deltaTime)
        {
            var ragdoll = Ragdoll;
            LastIntent = intent;
            LastApplyFrame = Time.frameCount;

            var move = new Vector3(intent.Move.x, 0f, intent.Move.y);
            float speed = intent.Run ? RunSpeed : WalkSpeed;
            if (_armour != null || TryGetComponent(out _armour)) speed *= _armour.Speed; // may be put on later
            speed *= SpeedFactor;
            ragdoll.DesiredVelocity = move * speed;

            if (_swordArm == null) _swordArm = GetComponent<SwordArmController>(); // may be added later
            bool armed = _swordArm != null && _swordArm.isActiveAndEnabled;
            if (armed)
            {
                var aimDelta = intent.SwingDelta;
                if (intent.SwingIsWorld)
                {
                    // The delta lies on the ground as the camera saw it; read it in the
                    // character's own right/forward.
                    var onGround = new Vector3(aimDelta.x, 0f, aimDelta.y);
                    var forward = ragdoll.FacingDirection; forward.y = 0f; forward.Normalize();
                    var right = Vector3.Cross(Vector3.up, forward);
                    aimDelta = new Vector2(Vector3.Dot(onGround, right), Vector3.Dot(onGround, forward));
                }
                // The controller accumulates the delta and consumes it in FixedUpdate.
                _swordArm.Submit(new SwordArmInput
                {
                    Attack = intent.Attack,
                    Block = intent.Block,
                    AimDelta = aimDelta,
                    Thrust = intent.Thrust,
                    Heavy = intent.Heavy,
                    HasAim = intent.HasAim,
                    AimPoint = intent.AimPoint,
                });
            }
            bool attacking = armed && intent.Attack && !intent.Block;

            // Face the aim point.
            if (intent.HasAim)
            {
                var toAim = intent.AimPoint - ragdoll.Pelvis.position;
                toAim.y = 0f;
                if (toAim.magnitude > AimDeadZone)
                {
                    var wanted = toAim.normalized;
                    if (_committed || attacking)
                    {
                        // FreeAim: the mouse is busy swinging: only drift towards the cursor (as yaw, so the
                        // direction stays on the ground plane even for a half turn).
                        var current = ragdoll.FacingDirection;
                        if (current.x * current.x + current.z * current.z < 1e-4f) current = wanted;
                        float yaw = Mathf.MoveTowardsAngle(
                            Mathf.Atan2(current.x, current.z) * Mathf.Rad2Deg,
                            Mathf.Atan2(wanted.x, wanted.z) * Mathf.Rad2Deg,
                            (!_committed ? AttackTurnRate : armed ? _swordArm.TurnRate : _idleTurnRate) * deltaTime);
                        wanted = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                    }
                    ragdoll.FacingDirection = wanted;
                }
            }

            // The kick and the stances: the Committed mode's, made the first time one is asked for.
            if (_committed && (intent.Kick || intent.NextStance || _moves != null))
            {
                if (_moves == null && !TryGetComponent(out _moves)) _moves = gameObject.AddComponent<PlayerMoves>();
                _moves.Take(in intent);
            }

            if (intent.ToggleLimp) ragdoll.SetLimp(!ragdoll.IsLimp);
            if (intent.Shove)
            {
                var dir = Random.insideUnitCircle.normalized;
                ragdoll.ApplyImpact(BodyPartId.Chest, new Vector3(dir.x, 0.1f, dir.y) * 4f);
            }
        }
    }
}
