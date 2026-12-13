using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Net
{
    /// <summary>
    /// A fixed little routine instead of a keyboard and mouse: wait, walk in a world direction
    /// for a while (optionally sweeping the sword from side to side), then stand still.
    /// For running a player without a UI (-phazelessBot) and for tests.
    /// </summary>
    public struct BotScript
    {
        /// <summary>World direction to walk in (x = world X, y = world Z); zero stands still.</summary>
        public Vector2 Direction;
        /// <summary>Seconds to stand before walking.</summary>
        public float StartDelay;
        /// <summary>Seconds to walk.</summary>
        public float WalkSeconds;
        /// <summary>Hold Attack and sweep the aim from side to side while walking.</summary>
        public bool Swing;
        public bool Run;

        const float SweepPeriod = 1.2f;

        /// <summary>
        /// The intent for the frame that ends <paramref name="elapsed"/> seconds after the start
        /// and lasted <paramref name="deltaTime"/>, for a body whose pelvis is at <paramref name="position"/>.
        /// </summary>
        public CharacterIntent Evaluate(float elapsed, float deltaTime, Vector3 position)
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

        /// <summary>"dx,dz,seconds[,swing][,run]", e.g. "1,0,3" or "0,1,4,swing".</summary>
        public static bool TryParse(string text, out BotScript script)
        {
            script = default;
            if (string.IsNullOrEmpty(text)) return false;
            var parts = text.Split(',');
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var style = System.Globalization.NumberStyles.Float;
            if (parts.Length < 3 ||
                !float.TryParse(parts[0], style, culture, out float dx) ||
                !float.TryParse(parts[1], style, culture, out float dz) ||
                !float.TryParse(parts[2], style, culture, out float seconds))
                return false;
            script.Direction = new Vector2(dx, dz);
            script.WalkSeconds = Mathf.Max(0f, seconds);
            script.StartDelay = 1f;
            for (int i = 3; i < parts.Length; i++)
            {
                if (parts[i] == "swing") script.Swing = true;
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

        ActiveRagdoll _ragdoll;
        CharacterIntentDriver _driver;
        CharacterIntentAccumulator _pending;

        void Awake() => _ragdoll = GetComponent<ActiveRagdoll>();

        /// <summary>As PlayerController.ConsumeIntent: what was collected since the previous call.</summary>
        public CharacterIntent ConsumeIntent() => _pending.Consume();

        void Update()
        {
            float dt = Time.deltaTime;
            Elapsed += dt;
            var intent = Script.Evaluate(Elapsed, dt, _ragdoll.Pelvis.position);
            _pending.Add(intent);
            if (!ApplyLocally) return;
            if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
            if (_driver == null) _driver = gameObject.AddComponent<CharacterIntentDriver>();
            _driver.Apply(intent, dt);
        }
    }
}
