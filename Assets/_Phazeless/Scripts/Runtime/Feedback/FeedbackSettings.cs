using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// How loud and how visible blows are. The asset is Resources/Combat/FeedbackSettings; what is
    /// not set there has the value from the code. The command line wins: <see cref="MuteOption"/>
    /// turns the sounds off, <see cref="NoEffectsOption"/> the particles and the camera's kick.
    /// Nothing here changes a fight, and it is this machine's alone (in co-op everybody has their own).
    /// </summary>
    [CreateAssetMenu(menuName = "Phazeless/Feedback Settings")]
    public sealed class FeedbackSettings : ScriptableObject
    {
        public const string ResourcePath = "Combat/FeedbackSettings";
        public const string MuteOption = "-phazelessMute";
        public const string NoEffectsOption = "-phazelessNoEffects";

        [Tooltip("Of every sound. 0: none is played at all.")]
        [Range(0f, 1f)] public float MasterVolume = 0.8f;
        [Tooltip("Sparks, chips, drops and dust, and the camera's kick.")]
        public bool Effects = true;
        [Tooltip("How hard the camera is kicked when the player lands or takes a hard blow. 0: not at all.")]
        [Range(0f, 2f)] public float KickStrength = 1f;
        [Tooltip("Sounds at once. One more takes the place of the quietest, or is not heard.")]
        [Range(4, 32)] public int Voices = 24;

        static FeedbackSettings s_active;

        // Domain reload may be off: every Play session reads the asset and the command line anew.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_active = null;

        /// <summary>The settings in use: a copy, so nothing at runtime writes into the asset.</summary>
        public static FeedbackSettings Active
        {
            get
            {
                if (s_active == null)
                {
                    var asset = Resources.Load<FeedbackSettings>(ResourcePath);
                    s_active = asset != null ? Instantiate(asset) : CreateInstance<FeedbackSettings>();
                    s_active.hideFlags = HideFlags.DontSave;
                    s_active.Apply(System.Environment.GetCommandLineArgs());
                }
                return s_active;
            }
        }

        /// <summary>
        /// A run nobody sits at (it quits by itself after a time, or is a screenshot tour): silent,
        /// as with <see cref="MuteOption"/>, so automatic runs do not make noise at somebody's desk.
        /// </summary>
        public static bool Unattended(string[] args)
        {
            foreach (var a in args)
                if (a == "-phazelessQuitAfter" || (a.StartsWith("-phazeless") && a.EndsWith("Tour"))) return true;
            return false;
        }

        /// <summary>What the command line says on top.</summary>
        public void Apply(string[] args)
        {
            if (Phazeless.Looks.LookProbe.SilentSound) AudioListener.volume = 0f; // measuring the sound's cost: made, played, not heard
            else if (System.Array.IndexOf(args, MuteOption) >= 0 || Unattended(args)) MasterVolume = 0f;
            if (System.Array.IndexOf(args, NoEffectsOption) >= 0) Effects = false;
        }
    }
}
