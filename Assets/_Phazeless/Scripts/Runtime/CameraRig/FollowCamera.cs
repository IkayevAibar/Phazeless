using Phazeless.Core;
using UnityEngine;

namespace Phazeless.CameraRig
{
    /// <summary>
    /// High-angle follow camera (Exanima-like): looks down at the character,
    /// Q/E rotates around it, the mouse wheel zooms.
    /// </summary>
    public class FollowCamera : MonoBehaviour
    {
        public Transform Target;
        public float Pitch = 55f;
        public float Yaw = 0f;
        public float Distance = 9f;
        public float MinDistance = 4f;
        public float MaxDistance = 16f;
        public float ZoomStep = 1.2f;
        public float OrbitSpeed = 120f;
        public float FollowSharpness = 8f;
        public Vector3 TargetOffset = new Vector3(0f, 0.3f, 0f);

        Vector3 _focus;
        bool _initialized;

        /// <summary>Jump to the target in the next frame instead of gliding there (after the target was moved or replaced far away).</summary>
        public void SnapToTarget() => _initialized = false;

        void LateUpdate()
        {
            if (Target == null) return;
            var input = PlayerInputReader.Read();

            Yaw += input.Orbit * OrbitSpeed * Time.deltaTime;
            Distance = Mathf.Clamp(Distance - input.Zoom * ZoomStep, MinDistance, MaxDistance);

            var goal = Target.position + TargetOffset;
            if (!_initialized) { _focus = goal; _initialized = true; }
            _focus = Vector3.Lerp(_focus, goal, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime));

            var rot = Quaternion.Euler(Pitch, Yaw, 0f);
            transform.SetPositionAndRotation(_focus - rot * Vector3.forward * Distance, rot);
        }
    }
}
