using Phazeless.CameraRig;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Local player: WASD moves relative to the camera, the body turns to face the mouse
    /// cursor (Exanima-style), Shift runs. Debug keys: R = go limp / get up, F = shove self.
    ///
    /// With a SwordArmController on the same object the mouse also works the sword:
    ///  - nothing held: guard; the body faces the cursor.
    ///  - LMB held: attack. Mouse movement no longer steers the body but the blade: moving the
    ///    mouse right/left on screen carries the blade to that side of the screen, moving it the
    ///    way the character faces raises the blade, moving it back brings it down. How fast the
    ///    mouse moves is how fast the cut is. The body only drifts towards the cursor at
    ///    AttackTurnRate, so the hips follow a cut without the mouse doing two jobs at once.
    ///  - RMB held: block (wins over LMB); the body faces the cursor.
    ///
    /// In step 3 (co-op) this becomes the place where input is captured and sent to the host;
    /// ActiveRagdoll itself stays the same.
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    public class PlayerController : MonoBehaviour
    {
        public float WalkSpeed = 2.2f;
        public float RunSpeed = 4.5f;
        [Tooltip("Cursor closer than this to the body does not change facing (prevents spinning).")]
        public float AimDeadZone = 0.4f;

        [Header("Sword")]
        [Tooltip("Aim units per screen height of mouse travel while LMB is held. The aim square is 2 units wide.")]
        public float MouseSwingSensitivity = 3f;
        [Tooltip("Degrees per second the body may still turn towards the cursor while attacking. 0 = facing frozen.")]
        public float AttackTurnRate = 90f;
        [Tooltip("On: mouse right is screen right whichever way the character faces. Off: mouse right is always the character's right.")]
        public bool SwingRelativeToCamera = true;

        public PlayerInputFrame LastInput { get; private set; }
        /// <summary>World point under the mouse cursor on the ground plane.</summary>
        public Vector3 AimPoint { get; private set; }

        ActiveRagdoll _ragdoll;
        SwordArmController _swordArm;
        Camera _cam;

        void Awake() => _ragdoll = GetComponent<ActiveRagdoll>();

        void Start()
        {
            _swordArm = GetComponent<SwordArmController>();
            _cam = Camera.main;
            if (_cam != null)
            {
                var follow = _cam.GetComponent<FollowCamera>();
                if (follow != null && follow.Target == null) follow.Target = _ragdoll.Pelvis.transform;
            }
        }

        void Update()
        {
            var input = PlayerInputReader.Read();
            LastInput = input;
            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;

            // Camera-relative movement.
            var camFwd = _cam.transform.forward; camFwd.y = 0f; camFwd.Normalize();
            var camRight = _cam.transform.right; camRight.y = 0f; camRight.Normalize();
            var move = camRight * input.Move.x + camFwd * input.Move.y;
            float speed = input.Run ? RunSpeed : WalkSpeed;
            _ragdoll.DesiredVelocity = move * speed;

            if (_swordArm == null) _swordArm = GetComponent<SwordArmController>(); // may be added after Start
            bool armed = _swordArm != null && _swordArm.isActiveAndEnabled;
            if (armed)
            {
                // Mouse travel as a fraction of the screen, so the feel does not depend on resolution.
                var aimDelta = input.MouseDelta / Mathf.Max(1, Screen.height) * MouseSwingSensitivity;
                if (SwingRelativeToCamera)
                {
                    // Lay the mouse movement on the ground as the camera sees it, then read it
                    // in the character's own right/forward.
                    var onGround = camRight * aimDelta.x + camFwd * aimDelta.y;
                    var forward = _ragdoll.FacingDirection; forward.y = 0f; forward.Normalize();
                    var right = Vector3.Cross(Vector3.up, forward);
                    aimDelta = new Vector2(Vector3.Dot(onGround, right), Vector3.Dot(onGround, forward));
                }
                // The controller accumulates the delta and consumes it in FixedUpdate.
                _swordArm.Submit(new SwordArmInput
                {
                    Attack = input.AttackHeld,
                    Block = input.BlockHeld,
                    AimDelta = aimDelta,
                });
            }
            bool attacking = armed && input.AttackHeld && !input.BlockHeld;

            // Face the mouse cursor.
            float groundY = _ragdoll.IsGrounded ? _ragdoll.GroundPoint.y : _ragdoll.Pelvis.position.y - _ragdoll.StandHeight;
            var plane = new Plane(Vector3.up, new Vector3(0f, groundY, 0f));
            var ray = _cam.ScreenPointToRay(input.MouseScreen);
            if (plane.Raycast(ray, out float enter))
            {
                AimPoint = ray.GetPoint(enter);
                var toAim = AimPoint - _ragdoll.Pelvis.position;
                toAim.y = 0f;
                if (toAim.magnitude > AimDeadZone)
                {
                    var wanted = toAim.normalized;
                    if (attacking)
                    {
                        // The mouse is busy swinging: only drift towards the cursor (as yaw, so the
                        // direction stays on the ground plane even for a half turn).
                        var current = _ragdoll.FacingDirection;
                        if (current.x * current.x + current.z * current.z < 1e-4f) current = wanted;
                        float yaw = Mathf.MoveTowardsAngle(
                            Mathf.Atan2(current.x, current.z) * Mathf.Rad2Deg,
                            Mathf.Atan2(wanted.x, wanted.z) * Mathf.Rad2Deg,
                            AttackTurnRate * Time.deltaTime);
                        wanted = Quaternion.Euler(0f, yaw, 0f) * Vector3.forward;
                    }
                    _ragdoll.FacingDirection = wanted;
                }
            }

            if (input.ToggleLimpPressed) _ragdoll.SetLimp(!_ragdoll.IsLimp);
            if (input.ShoveDebugPressed)
            {
                var dir = Random.insideUnitCircle.normalized;
                _ragdoll.ApplyImpact(BodyPartId.Chest, new Vector3(dir.x, 0.1f, dir.y) * 4f);
            }
        }
    }
}
