using Phazeless.CameraRig;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Local player: WASD moves relative to the camera, the body turns to face the mouse
    /// cursor (Exanima-style), Shift runs. 1 to 4 choose what it holds (Loadout; Committed combat
    /// mode; not in the dungeon unless <see cref="WeaponKeys"/>). Debug keys: R = go limp / get up, F = shove self.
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
    /// That is the FreeAim combat mode. In the Committed one (CombatSettings) LMB held is a swing
    /// that runs by itself: cursor well to the right of where the body points, a backhand, else a
    /// forehand; with Left Alt a thrust; double-click, a heavy swing. Letting go early calls it
    /// off; with LMB up the character parries by itself, and RMB does nothing. Everything both
    /// modes need is captured whichever is on: who applies the intent (the host) decides.
    ///
    /// This component is the "capture" half: it reads input and uses the local camera to build a
    /// <see cref="CharacterIntent"/> (<see cref="Intent"/>). With <see cref="ApplyLocally"/> on
    /// (the default, offline play) it hands the intent to <see cref="CharacterIntentDriver"/> in
    /// the same Update. With it off it only captures: a network client reads the intent
    /// (<see cref="ConsumeIntent"/>) and sends it to the host, which applies it.
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    [RequireComponent(typeof(CharacterIntentDriver))]
    public class PlayerController : MonoBehaviour
    {
        [Tooltip("On: apply the captured intent to this body every frame (offline / host's own player). " +
                 "Off: only capture it; someone else reads Intent / ConsumeIntent.")]
        public bool ApplyLocally = true;

        [Tooltip("Keys 1 to 4 change what it holds. Off in the dungeon (CombatSettings.WeaponKeysInDungeon): there it fights with what it finds.")]
        public bool WeaponKeys = true;

        [Header("Sword")]
        [Tooltip("Aim units per screen height of mouse travel while LMB is held. The aim square is 2 units wide.")]
        public float MouseSwingSensitivity = 3f;
        [Tooltip("On: mouse right is screen right whichever way the character faces. Off: mouse right is always the character's right.")]
        public bool SwingRelativeToCamera = true;

        public PlayerInputFrame LastInput { get; private set; }
        /// <summary>World point under the mouse cursor on the ground plane (last one that hit).</summary>
        public Vector3 AimPoint { get; private set; }

        /// <summary>
        /// The intent captured this frame (deltas and one-shots of this frame only). Not updated
        /// in a frame without a camera.
        /// </summary>
        public CharacterIntent Intent { get; private set; }

        ActiveRagdoll _ragdoll;
        CharacterIntentDriver _driver;
        Camera _cam;
        DoubleClick _doubleClick;
        bool _rightHeld; // RMB in the last frame: a kick is the press, not the hold

        /// <summary>This machine's player pressed dash (Space) / kick (RMB) this frame: for what is heard and seen at once, before the host has done it.</summary>
        public static event System.Action<PlayerController> DashPressedHere, KickPressedHere;
        CharacterIntentAccumulator _pending; // frames since the last ConsumeIntent

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            _driver = GetComponent<CharacterIntentDriver>();
            if (_driver == null) _driver = gameObject.AddComponent<CharacterIntentDriver>();
        }

        void Start()
        {
            _cam = Camera.main;
            if (_cam != null)
            {
                var follow = _cam.GetComponent<FollowCamera>();
                if (follow != null && follow.Target == null) follow.Target = _ragdoll.Pelvis.transform;
            }
        }

        /// <summary>
        /// The intent accumulated since the previous call, for a consumer that reads less often
        /// than every frame (e.g. a network send tick). Held state (Move, Run, aim, Attack, Block,
        /// SwingIsWorld) is the latest captured; SwingDelta is the sum of the deltas of frames with
        /// Attack held, and
        /// ToggleLimp / Shove are true if they were pressed in any of those frames. Clears the
        /// deltas and one-shots; the held state is kept. See <see cref="CharacterIntentAccumulator"/>.
        /// Frames are accumulated whether or not <see cref="ApplyLocally"/> is on.
        /// </summary>
        public CharacterIntent ConsumeIntent() => _pending.Consume();

        void Update()
        {
            var input = PlayerInputReader.Read();
            LastInput = input;
            TakeLoadout(input.LoadoutPressed);
            if (_cam == null) _cam = Camera.main;
            if (_cam == null) return;

            var intent = Capture(input);
            Intent = intent;
            _pending.Add(intent);

            if (ApplyLocally)
            {
                if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
                if (_driver != null) _driver.Apply(intent, Time.deltaTime);
            }
        }

        /// <summary>
        /// The number keys (<see cref="Loadouts.Keys"/>; 0: none was pressed). The choice is this person's and lasts: the next body
        /// (a new floor) begins with it. A network client's goes to the host with its intents.
        /// </summary>
        public void TakeLoadout(int key)
        {
            if (!WeaponKeys || key < 1 || key > Loadouts.Keys.Length) return;
            Loadouts.Choose(Loadouts.Keys[key - 1]);
            if (ApplyLocally && TryGetComponent<SwordArmController>(out var arm)) arm.Want(Loadouts.Choice);
        }

        CharacterIntent Capture(in PlayerInputFrame input)
        {
            var intent = new CharacterIntent
            {
                Run = input.Run,
                Attack = input.AttackHeld,
                Block = input.BlockHeld,
                Thrust = input.ThrustHeld,
                Heavy = _doubleClick.Step(input.AttackHeld, Time.unscaledTimeAsDouble, CombatSettings.Active.Swings.DoubleClickSeconds),
                ToggleLimp = input.ToggleLimpPressed,
                Shove = input.ShoveDebugPressed,
                Raise = input.RaiseHeld,
                Dash = input.DashPressed,
                Kick = input.BlockHeld && !_rightHeld,
            };
            _rightHeld = input.BlockHeld;
            // The cues of a press are the Committed mode's only (RMB is the block in FreeAim).
            bool moves = CombatSettings.CurrentMode == CombatMode.Committed;
            if (intent.Dash && moves)
            {
                Phazeless.Feedback.HitStop.End(); // a dash press never waits on a hit-stop
                if (!ApplyLocally) DashGauge.Local.Pressed(); // a co-op client counts its own charges for its HUD
                DashPressedHere?.Invoke(this);
            }
            if (intent.Kick && moves) KickPressedHere?.Invoke(this);

            // Camera-relative movement, resolved to world.
            var camFwd = _cam.transform.forward; camFwd.y = 0f; camFwd.Normalize();
            var camRight = _cam.transform.right; camRight.y = 0f; camRight.Normalize();
            var move = camRight * input.Move.x + camFwd * input.Move.y;
            intent.Move = new Vector2(move.x, move.z);

            // Mouse travel as a fraction of the screen, so the feel does not depend on resolution.
            var aimDelta = input.MouseDelta / Mathf.Max(1, Screen.height) * MouseSwingSensitivity;
            if (SwingRelativeToCamera)
            {
                // Lay the mouse movement on the ground as the camera sees it; the driver reads it
                // in the character's own right/forward.
                var onGround = camRight * aimDelta.x + camFwd * aimDelta.y;
                intent.SwingDelta = new Vector2(onGround.x, onGround.z);
                intent.SwingIsWorld = true;
            }
            else
            {
                intent.SwingDelta = aimDelta;
                intent.SwingIsWorld = false;
            }

            // The cursor on the ground plane. (No ground under a non-simulating copy: fall back
            // to where the feet would be.)
            float groundY = _ragdoll.HasGround ? _ragdoll.GroundPoint.y : _ragdoll.Pelvis.position.y - _ragdoll.StandHeight;
            var plane = new Plane(Vector3.up, new Vector3(0f, groundY, 0f));
            var ray = _cam.ScreenPointToRay(input.MouseScreen);
            if (plane.Raycast(ray, out float enter))
            {
                AimPoint = ray.GetPoint(enter);
                intent.HasAim = true;
                intent.AimPoint = AimPoint;
            }
            return intent;
        }

    }
}
