using UnityEngine;
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Phazeless.Core
{
    /// <summary>
    /// Snapshot of one frame of player input. Kept as a plain struct so that later
    /// (step 3, co-op) the same data can be sent to the host as a network message.
    /// </summary>
    public struct PlayerInputFrame
    {
        public Vector2 Move;          // WASD, x = right, y = forward (camera relative)
        public Vector2 MouseScreen;   // cursor position in pixels
        public Vector2 MouseDelta;    // mouse movement since last frame, in pixels
        public float Zoom;            // scroll wheel
        public float Orbit;           // Q/E camera rotation, -1..1
        public bool Run;              // Shift
        public bool AttackHeld;       // LMB: swing the sword with the mouse
        public bool BlockHeld;        // RMB: block
        public bool ToggleLimpPressed;// R — debug: go limp / get up
        public bool ShoveDebugPressed;// F — debug: push yourself to test balance
    }

    /// <summary>
    /// Reads keyboard and mouse through the new Input System when the package is installed
    /// and enabled, otherwise through the legacy Input Manager. Either way the project compiles.
    /// </summary>
    public static class PlayerInputReader
    {
        public static PlayerInputFrame Read()
        {
            var f = new PlayerInputFrame();
#if PHAZELESS_INPUT_SYSTEM && ENABLE_INPUT_SYSTEM
            var kb = Keyboard.current;
            var mouse = Mouse.current;
            if (kb != null)
            {
                float x = (kb.dKey.isPressed ? 1f : 0f) - (kb.aKey.isPressed ? 1f : 0f);
                float y = (kb.wKey.isPressed ? 1f : 0f) - (kb.sKey.isPressed ? 1f : 0f);
                f.Move = Vector2.ClampMagnitude(new Vector2(x, y), 1f);
                f.Orbit = (kb.eKey.isPressed ? 1f : 0f) - (kb.qKey.isPressed ? 1f : 0f);
                f.Run = kb.leftShiftKey.isPressed;
                f.ToggleLimpPressed = kb.rKey.wasPressedThisFrame;
                f.ShoveDebugPressed = kb.fKey.wasPressedThisFrame;
            }
            if (mouse != null)
            {
                f.MouseScreen = mouse.position.ReadValue();
                f.MouseDelta = mouse.delta.ReadValue();
                f.Zoom = Mathf.Clamp(mouse.scroll.ReadValue().y, -1f, 1f);
                f.AttackHeld = mouse.leftButton.isPressed;
                f.BlockHeld = mouse.rightButton.isPressed;
            }
#else
            float x = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
            float y = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
            f.Move = Vector2.ClampMagnitude(new Vector2(x, y), 1f);
            f.Orbit = (Input.GetKey(KeyCode.E) ? 1f : 0f) - (Input.GetKey(KeyCode.Q) ? 1f : 0f);
            f.Run = Input.GetKey(KeyCode.LeftShift);
            f.ToggleLimpPressed = Input.GetKeyDown(KeyCode.R);
            f.ShoveDebugPressed = Input.GetKeyDown(KeyCode.F);
            f.MouseScreen = Input.mousePosition;
            // Pixels, like the Input System path. (The "Mouse X/Y" axes are scaled by their sensitivity setting.)
            f.MouseDelta = Input.mousePositionDelta;
            f.Zoom = Mathf.Clamp(Input.mouseScrollDelta.y, -1f, 1f);
            f.AttackHeld = Input.GetMouseButton(0);
            f.BlockHeld = Input.GetMouseButton(1);
#endif
            return f;
        }
    }
}
