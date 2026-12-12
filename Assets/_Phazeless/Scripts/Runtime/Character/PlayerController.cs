using Phazeless.CameraRig;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Local player: WASD moves relative to the camera, the body turns to face the mouse
    /// cursor (Exanima-style), Shift runs. Debug keys: R = go limp / get up, F = shove self.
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

        public PlayerInputFrame LastInput { get; private set; }
        /// <summary>World point under the mouse cursor on the ground plane.</summary>
        public Vector3 AimPoint { get; private set; }

        ActiveRagdoll _ragdoll;
        Camera _cam;

        void Awake() => _ragdoll = GetComponent<ActiveRagdoll>();

        void Start()
        {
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

            // Face the mouse cursor.
            float groundY = _ragdoll.IsGrounded ? _ragdoll.GroundPoint.y : _ragdoll.Pelvis.position.y - _ragdoll.StandHeight;
            var plane = new Plane(Vector3.up, new Vector3(0f, groundY, 0f));
            var ray = _cam.ScreenPointToRay(input.MouseScreen);
            if (plane.Raycast(ray, out float enter))
            {
                AimPoint = ray.GetPoint(enter);
                var toAim = AimPoint - _ragdoll.Pelvis.position;
                toAim.y = 0f;
                if (toAim.magnitude > AimDeadZone) _ragdoll.FacingDirection = toAim.normalized;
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
