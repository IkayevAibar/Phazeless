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
        public bool ThrustHeld;       // Left Alt: attack with a thrust (Committed combat mode)
        public int LoadoutPressed;    // 1..10 (the last is the 0 key): take that loadout in hand (Committed combat mode); 0: no such key
        public bool TakePressed;      // G: pick up the marked item (dungeon)
        public bool PutDownPressed;   // X: put the shield down (dungeon)
        public bool RaiseHeld;        // V: raise a friend who is down (co-op dungeon)
        public bool ToggleLimpPressed;// R — debug: go limp / get up
        public bool ShoveDebugPressed;// F — debug: push yourself to test balance
        public bool DashPressed;      // Space — dash (Committed combat mode)
        public bool EscapePressed;    // Esc — read by whoever needs it raw (ReadRaw): no claim takes it away
    }

    /// <summary>
    /// Reads keyboard and mouse through the new Input System when the package is installed
    /// and enabled, otherwise through the legacy Input Manager. Either way the project compiles.
    ///
    /// A UI that takes text or clicks says so with <see cref="ClaimKeyboard"/> and
    /// <see cref="ClaimPointer"/>, every frame it wants them (IMGUI: from OnGUI, while one of its
    /// text fields has the keyboard focus / while the cursor is over it). A claim made in one
    /// frame also holds for the next and then runs out by itself, so a UI that disappears takes
    /// nothing with it. While the keyboard is claimed <see cref="Read"/> returns no movement, no
    /// orbit, no run and no debug keys. While the pointer is claimed the wheel does not zoom and
    /// a mouse button that goes down belongs to the UI until it is let go, wherever the cursor
    /// goes meanwhile; a button that went down over the game stays the game's in the same way,
    /// so an attack is not cut short when the cursor crosses a panel. The cursor position and
    /// its movement are always the real ones: the aim does not jump when a claim begins or ends.
    /// Without claims Read returns exactly what the devices say.
    /// </summary>
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // the statics are reset in ResetStatics
    public static class PlayerInputReader
    {
        /// <summary>One mouse button: whose press the current one is.</summary>
        struct ButtonOwner
        {
            bool _held, _uiOwns;
            int _frame;

            /// <summary>True if the button is down and the press is the game's.</summary>
            public bool Filter(bool held, bool pointerClaimed, int frame)
            {
                // Seen down in this frame or the one before: the same press goes on.
                bool samePress = held && _held && frame >= _frame && frame - _frame <= 1;
                if (!held) _uiOwns = false;
                else if (!samePress) _uiOwns = pointerClaimed; // a press belongs to whoever has the pointer when it begins
                _held = held;
                _frame = frame;
                return held && !_uiOwns;
            }
        }

        const int NoClaim = int.MinValue;
        static int s_keyboardClaimFrame = NoClaim, s_pointerClaimFrame = NoClaim, s_allClaimFrame = NoClaim, s_takeClaimFrame = NoClaim;
        static ButtonOwner s_attack, s_block;
        static Vector2 s_lastFreeMouse;
        static bool s_lastFreeMouseKnown;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => ReleaseClaims();

        /// <summary>A UI wants the keyboard for this frame and the next (see the class comment).</summary>
        public static void ClaimKeyboard() => s_keyboardClaimFrame = Time.frameCount;

        /// <summary>A UI wants mouse presses and the wheel for this frame and the next (see the class comment).</summary>
        public static void ClaimPointer() => s_pointerClaimFrame = Time.frameCount;

        /// <summary>
        /// A menu over the game (the pause menu) wants all of it for this frame and the next: the
        /// keyboard and the pointer as above, and on top the aim stays where it was when the claim
        /// began (no movement of the mouse reaches the game) and neither mouse button is held.
        /// </summary>
        public static void ClaimEverything() => s_allClaimFrame = Time.frameCount;

        /// <summary>
        /// Something else in the world answers the pick-up key now (a reward's altar in reach) for
        /// this frame and the next: <see cref="Read"/> returns no <see cref="PlayerInputFrame.TakePressed"/>,
        /// so G does not also pick up the item lying next to it. The rest of the input is untouched.
        /// </summary>
        public static void ClaimTakeKey() => s_takeClaimFrame = Time.frameCount;

        public static bool TakeKeyClaimed => ClaimHolds(s_takeClaimFrame, Time.frameCount);

        public static bool KeyboardClaimed => ClaimHolds(s_keyboardClaimFrame, Time.frameCount) || EverythingClaimed;
        public static bool PointerClaimed => ClaimHolds(s_pointerClaimFrame, Time.frameCount) || EverythingClaimed;
        public static bool EverythingClaimed => ClaimHolds(s_allClaimFrame, Time.frameCount);

        /// <summary>Drop every claim at once, and forget whose the mouse buttons were.</summary>
        public static void ReleaseClaims()
        {
            s_keyboardClaimFrame = s_pointerClaimFrame = s_allClaimFrame = s_takeClaimFrame = NoClaim;
            s_attack = s_block = default;
            s_lastFreeMouseKnown = false;
        }

        // The frame of the claim and the one after it; never a frame count from before the claim.
        static bool ClaimHolds(int claimFrame, int frame) =>
            claimFrame != NoClaim && frame >= claimFrame && frame - claimFrame <= 1;

        /// <summary>This frame's input, less what a UI has claimed.</summary>
        public static PlayerInputFrame Read() => ApplyClaims(ReadDevices());

        /// <summary>
        /// This frame's keys and buttons as the devices have them, claims or not: for the one that
        /// made a claim and so must still hear its own keys (the reward cards: G, 1 2 3, Esc).
        /// </summary>
        public static PlayerInputFrame ReadRaw() => ReadDevices();

        /// <summary>
        /// <paramref name="devices"/> as <see cref="Read"/> would return it under the claims in
        /// force now. Like Read it may be called any number of times per frame.
        /// </summary>
        public static PlayerInputFrame ApplyClaims(PlayerInputFrame devices)
        {
            var f = devices;
            int frame = Time.frameCount;
            bool all = ClaimHolds(s_allClaimFrame, frame);
            if (all || ClaimHolds(s_keyboardClaimFrame, frame))
            {
                f.Move = Vector2.zero;
                f.Orbit = 0f;
                f.Run = false;
                f.ThrustHeld = false;
                f.LoadoutPressed = 0;
                f.TakePressed = f.PutDownPressed = false;
                f.RaiseHeld = false;
                f.ToggleLimpPressed = false;
                f.ShoveDebugPressed = false;
                f.DashPressed = false;
            }
            bool pointer = all || ClaimHolds(s_pointerClaimFrame, frame);
            if (ClaimHolds(s_takeClaimFrame, frame)) f.TakePressed = false;
            if (pointer) f.Zoom = 0f;
            f.AttackHeld = s_attack.Filter(devices.AttackHeld, pointer, frame);
            f.BlockHeld = s_block.Filter(devices.BlockHeld, pointer, frame);
            if (all)
            {
                if (s_lastFreeMouseKnown) f.MouseScreen = s_lastFreeMouse;
                f.MouseDelta = Vector2.zero;
                f.AttackHeld = f.BlockHeld = false;
            }
            else
            {
                s_lastFreeMouse = devices.MouseScreen;
                s_lastFreeMouseKnown = true;
            }
            return f;
        }

        /// <summary>
        /// The keys and buttons <see cref="ReadDevices"/> reads, in words, for the controls page of
        /// the menu: keep it in step with ReadDevices (and Esc with the menu's own key). Russian:
        /// the menu is. What a key does depends on the combat mode: <c>Committed</c> is what it does
        /// in the default mode (the blow goes by itself, defence is automatic), <c>FreeAim</c> in the
        /// old one (null: the same; "": nothing, the line is left out).
        /// </summary>
        public static readonly (string Keys, string Committed, string FreeAim)[] Bindings =
        {
            ("W A S D", "ходьба (относительно камеры)", null),
            ("Shift", "бег", null),
            ("Мышь", "тело поворачивается к курсору", "куда смотрит и где клинок"),
            ("Левая кнопка мыши", "держать — удар идёт сам; отпустить рано — обманка", "держать и вести мышью — удар клинком"),
            ("Курсор правее тела", "в миг нажатия — удар слева направо", ""),
            ("Двойной щелчок", "второй раз держать — тяжёлый удар сверху", ""),
            ("Левый Alt + ЛКМ", "укол", ""),
            ("Пробел", "рывок туда, куда идёте (стоя — назад); в начале рывка удары почти не ранят", ""),
            ("Правая кнопка мыши", "пинок: толкает, сбивает защиту и замах; защищается сам, пока ЛКМ отпущена", "блок"),
            ("Q / E", "повернуть камеру", null),
            ("Колесо мыши", "приблизить / отдалить камеру", null),
            ("G", "поднять подсвеченное оружие, щит или доспех; у алтаря — выбрать награду", null),
            ("1 / 2 / 3", "выбрать награду (когда открыты карточки)", null),
            ("X", "положить щит", null),
            ("V (держать)", "поднять упавшего друга (стоя рядом с ним)", null),
            ("1 ... 9, 0", "взять оружие по номеру (на арене)", ""),
            ("R", "отладка: обмякнуть / встать", null),
            ("F", "отладка: толкнуть себя", null),
            ("Esc", "пауза и меню; в меню — назад", null),
        };

        static PlayerInputFrame ReadDevices()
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
                f.ThrustHeld = kb.leftAltKey.isPressed;
                for (int i = 0; i < 10; i++)
                    if (kb[(Key)((int)Key.Digit1 + i)].wasPressedThisFrame) f.LoadoutPressed = i + 1; // Digit0 comes after Digit9
                f.TakePressed = kb.gKey.wasPressedThisFrame;
                f.PutDownPressed = kb.xKey.wasPressedThisFrame;
                f.RaiseHeld = kb.vKey.isPressed;
                f.ToggleLimpPressed = kb.rKey.wasPressedThisFrame;
                f.ShoveDebugPressed = kb.fKey.wasPressedThisFrame;
                f.DashPressed = kb.spaceKey.wasPressedThisFrame;
                f.EscapePressed = kb.escapeKey.wasPressedThisFrame;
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
            f.ThrustHeld = Input.GetKey(KeyCode.LeftAlt);
            for (int i = 0; i < 10; i++)
                if (Input.GetKeyDown(i < 9 ? KeyCode.Alpha1 + i : KeyCode.Alpha0)) f.LoadoutPressed = i + 1;
            f.TakePressed = Input.GetKeyDown(KeyCode.G);
            f.PutDownPressed = Input.GetKeyDown(KeyCode.X);
            f.RaiseHeld = Input.GetKey(KeyCode.V);
            f.ToggleLimpPressed = Input.GetKeyDown(KeyCode.R);
            f.ShoveDebugPressed = Input.GetKeyDown(KeyCode.F);
            f.DashPressed = Input.GetKeyDown(KeyCode.Space);
            f.EscapePressed = Input.GetKeyDown(KeyCode.Escape);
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
