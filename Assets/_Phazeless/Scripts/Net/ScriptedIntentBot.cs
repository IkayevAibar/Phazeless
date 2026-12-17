using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// A fixed little routine instead of a keyboard and mouse. Either: wait, walk in a world
    /// direction for a while (optionally sweeping the sword from side to side), then stand
    /// still. Or (<see cref="Hunt"/>): wait, walk up to a point, stand in front of it and cut
    /// at it until told otherwise. (In the Committed combat mode Attack held is one swing after
    /// another; the sweeps of the aim do nothing there.) For running a player without a UI (-phazelessBot) and for tests.
    /// </summary>
    public struct BotScript
    {
        /// <summary>World direction to walk in (x = world X, y = world Z); zero stands still.</summary>
        public Vector2 Direction;
        /// <summary>Seconds to stand before doing anything.</summary>
        public float StartDelay;
        /// <summary>Seconds to walk.</summary>
        public float WalkSeconds;
        /// <summary>Hold Attack and sweep the aim from side to side while walking.</summary>
        public bool Swing;
        public bool Run;
        /// <summary>Whenever it attacks: with the thrust modifier / as the second press of a double-click (Committed combat mode).</summary>
        public bool Thrust, Heavy;

        /// <summary>
        /// Instead of the walk: go to within <see cref="Reach"/> of <see cref="Target"/>, facing
        /// it, then stand, hold Attack and cut from side to side, for as long as the script runs.
        /// </summary>
        public bool Hunt;
        /// <summary>World point to attack (x = world X, y = world Z).</summary>
        public Vector2 Target;
        /// <summary>Distance from the target at which to stop and cut; 0 means <see cref="DefaultReach"/>.</summary>
        public float Reach;

        /// <summary>From here the blade reaches a standing character (the pelvis is this far from the target's).</summary>
        public const float DefaultReach = 1.5f;

        const float SweepPeriod = 1.2f;
        // Once cutting, the target has to get this much further away before the bot walks again.
        const float ReachSlack = 0.4f;
        // Attack is held this long before the first cut: the blade is harmless until the arm is in the attack pose.
        const float CutWindup = 0.35f;
        // One cut from one side to the other.
        const float CutSeconds = 0.6f;
        // SwordArmController.AttackStartAim: where the aim is when an attack begins.
        static readonly Vector2 CutStartAim = new Vector2(0f, -0.3f);
        static readonly Vector2 CutRight = new Vector2(1f, 0.1f);
        static readonly Vector2 CutLeft = new Vector2(-1f, -0.2f);

        /// <summary>What a script remembers from frame to frame (only <see cref="Hunt"/> needs it).</summary>
        public struct State
        {
            /// <summary>In reach and attacking.</summary>
            public bool Cutting;
            public float CutTime;
            /// <summary>Where the script has moved the sword aim to so far in this attack.</summary>
            public Vector2 Aim;
        }

        /// <summary>
        /// The intent for the frame that ends <paramref name="elapsed"/> seconds after the start
        /// and lasted <paramref name="deltaTime"/>, for a body whose pelvis is at <paramref name="position"/>.
        /// </summary>
        public CharacterIntent Evaluate(float elapsed, float deltaTime, Vector3 position, ref State state)
        {
            var made = Hunt ? EvaluateHunt(elapsed, deltaTime, position, ref state) : EvaluateWalk(elapsed, deltaTime, position);
            made.Thrust = made.Attack && Thrust;
            made.Heavy = made.Attack && Heavy;
            return made;
        }

        CharacterIntent EvaluateWalk(float elapsed, float deltaTime, Vector3 position)
        {
            var intent = new CharacterIntent();
            float t = elapsed - StartDelay;
            if (t < 0f || t >= WalkSeconds || Direction.sqrMagnitude < 1e-6f) return intent;

            var dir = Direction.normalized;
            intent.Move = dir;
            intent.Run = Run;
            // Look where it walks.
            intent.HasAim = true;
            intent.AimPoint = position + new Vector3(dir.x, 0f, dir.y) * 5f;
            if (Swing)
            {
                intent.Attack = true;
                intent.SwingIsWorld = false; // already in the character's own aim axes
                float now = Mathf.Sin(t * 2f * Mathf.PI / SweepPeriod);
                float before = Mathf.Sin(Mathf.Max(0f, t - deltaTime) * 2f * Mathf.PI / SweepPeriod);
                intent.SwingDelta = new Vector2(now - before, 0f);
            }
            return intent;
        }

        CharacterIntent EvaluateHunt(float elapsed, float deltaTime, Vector3 position, ref State state)
        {
            var intent = new CharacterIntent();
            if (elapsed < StartDelay)
            {
                state.Cutting = false;
                return intent;
            }

            var to = Target - new Vector2(position.x, position.z);
            float distance = to.magnitude;
            // Always facing the target (while attacking the body only drifts towards it).
            intent.HasAim = true;
            intent.AimPoint = new Vector3(Target.x, position.y, Target.y);

            float reach = Reach > 0f ? Reach : DefaultReach;
            if (distance > (state.Cutting ? reach + ReachSlack : reach))
            {
                state.Cutting = false;
                intent.Move = to / distance;
                intent.Run = Run;
                return intent;
            }

            if (!state.Cutting)
            {
                state.Cutting = true;
                state.CutTime = 0f;
                state.Aim = CutStartAim;
            }
            else
            {
                state.CutTime += deltaTime;
            }
            intent.Attack = true;
            intent.SwingIsWorld = false; // already in the character's own aim axes
            float t = state.CutTime - CutWindup;
            if (t >= 0f)
            {
                // To the right first, then across to the left, and back: every crossing is a cut.
                var wanted = (int)(t / CutSeconds) % 2 == 0 ? CutRight : CutLeft;
                intent.SwingDelta = wanted - state.Aim;
                state.Aim = wanted;
            }
            return intent;
        }

        /// <summary>
        /// "dx,dz,seconds[,swing][,run]", e.g. "1,0,3" or "0,1,4,swing"; or "hunt,x,z[,run]",
        /// e.g. "hunt,0,3.5" (walk up to world point x, z and cut at it).
        /// </summary>
        public static bool TryParse(string text, out BotScript script)
        {
            script = default;
            if (string.IsNullOrEmpty(text)) return false;
            var parts = text.Split(',');
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var style = System.Globalization.NumberStyles.Float;
            bool hunt = parts[0] == "hunt";
            int first = hunt ? 1 : 0;
            if (parts.Length < 3 ||
                !float.TryParse(parts[first], style, culture, out float a) ||
                !float.TryParse(parts[first + 1], style, culture, out float b))
                return false;
            int options;
            if (hunt)
            {
                script.Hunt = true;
                script.Target = new Vector2(a, b);
                options = 3;
            }
            else
            {
                if (!float.TryParse(parts[2], style, culture, out float seconds)) return false;
                script.Direction = new Vector2(a, b);
                script.WalkSeconds = Mathf.Max(0f, seconds);
                options = 3;
            }
            script.StartDelay = 1f;
            for (int i = options; i < parts.Length; i++)
            {
                if (parts[i] == "swing" && !hunt) script.Swing = true;
                else if (parts[i] == "run") script.Run = true;
                else return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Feeds a <see cref="BotScript"/> to a character the way PlayerController feeds input:
    /// every frame an intent is produced and collected for <see cref="ConsumeIntent"/>; with
    /// <see cref="ApplyLocally"/> it is also applied to this body (host, offline).
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    public sealed class ScriptedIntentBot : MonoBehaviour
    {
        public BotScript Script { get; set; }
        public bool ApplyLocally;

        public float Elapsed { get; private set; }
        /// <summary>The intent of the last frame.</summary>
        public CharacterIntent LastIntent { get; private set; }

        ActiveRagdoll _ragdoll;
        CharacterIntentDriver _driver;
        CharacterIntentAccumulator _pending;
        BotScript.State _state;

        bool _dash, _kick;

        void Awake() => _ragdoll = GetComponent<ActiveRagdoll>();

        /// <summary>The next frame's intent has a dash press (Space) / a kick press (RMB) in it.</summary>
        public void PressDash() => _dash = true;
        public void PressKick() => _kick = true;

        /// <summary>As PlayerController.ConsumeIntent: what was collected since the previous call.</summary>
        public CharacterIntent ConsumeIntent() => _pending.Consume();

        void Update()
        {
            float dt = Time.deltaTime;
            Elapsed += dt;
            var intent = Script.Evaluate(Elapsed, dt, _ragdoll.Pelvis.position, ref _state);
            intent.Dash = _dash;
            intent.Kick = _kick;
            _dash = _kick = false;
            LastIntent = intent;
            _pending.Add(intent);
            if (!ApplyLocally) return;
            if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
            if (_driver == null) _driver = gameObject.AddComponent<CharacterIntentDriver>();
            _driver.Apply(intent, dt);
        }
    }
}
