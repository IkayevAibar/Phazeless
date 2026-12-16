using System.Threading.Tasks;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// The sounds at once: so many sources, made beforehand and used over and over. When all are
    /// busy a new sound takes the place of the faintest, or is not heard if it is fainter still.
    /// </summary>
    public sealed class FeedbackVoices
    {
        /// <summary>Metres from the ear (it is on the camera, 4 to 16 m up) within which nothing gets fainter: zoom does not change the sound.</summary>
        public const float FullWithin = 14f;
        public const float Furthest = 45f;

        struct Voice
        {
            public AudioSource Source;
            public float Loud;
            public double From, Until;
            public float Left(double now) => now >= Until ? 0f : Loud * (float)((Until - now) / (Until - From));
        }

        readonly Voice[] _voices;
        public int Count => _voices.Length;
        public int Played { get; private set; }
        public int Refused { get; private set; }

        public FeedbackVoices(Transform parent, int count)
        {
            _voices = new Voice[Mathf.Clamp(count, 1, 32)];
            for (int i = 0; i < _voices.Length; i++)
            {
                var go = new GameObject("Voice");
                go.transform.SetParent(parent, false);
                var s = go.AddComponent<AudioSource>();
                s.playOnAwake = false;
                s.spatialBlend = 0.85f; // a little of it everywhere: the camera is far above
                s.dopplerLevel = 0f;
                s.rolloffMode = AudioRolloffMode.Linear;
                s.minDistance = FullWithin;
                s.maxDistance = Furthest;
                _voices[i].Source = s;
            }
        }

        public int Busy
        {
            get
            {
                int n = 0;
                double now = Time.timeAsDouble;
                foreach (var v in _voices) if (now < v.Until) n++;
                return n;
            }
        }

        /// <summary>False if there was no room for it.</summary>
        public bool Play(SoundKind kind, int variant, Vector3 at, float loud, float pitch)
        {
            double now = Time.timeAsDouble;
            int best = 0;
            float least = float.MaxValue;
            for (int i = 0; i < _voices.Length; i++)
            {
                float left = _voices[i].Left(now);
                if (left < least) { least = left; best = i; }
            }
            if (least > 0f && least >= loud) { Refused++; return false; }
            var clip = SoundBank.Clip(kind, variant);
            ref var v = ref _voices[best];
            v.Source.Stop();
            v.Source.transform.position = at;
            v.Source.clip = clip;
            v.Source.volume = loud;
            v.Source.pitch = pitch;
            v.Source.Play();
            v.Loud = loud;
            v.From = now;
            v.Until = now + clip.length / pitch;
            Played++;
            return true;
        }
    }

    /// <summary>The clips, made once for the whole process; the samples are worked out on another thread beforehand.</summary>
    public static class SoundBank
    {
        static readonly int s_kinds = System.Enum.GetValues(typeof(SoundKind)).Length;
        static AudioClip[] s_clips;
        static Task<float[][]> s_samples;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_clips = null;

        /// <summary>Begin working them out, if nobody has.</summary>
        public static void Prepare()
        {
            if (s_samples != null) return;
            s_samples = Task.Run(() =>
            {
                var all = new float[s_kinds * SoundSynth.Variants][];
                for (int i = 0; i < all.Length; i++) all[i] = SoundSynth.Make((SoundKind)(i / SoundSynth.Variants), i % SoundSynth.Variants);
                return all;
            });
        }

        public static AudioClip Clip(SoundKind kind, int variant)
        {
            if (s_clips == null) s_clips = new AudioClip[s_kinds * SoundSynth.Variants];
            int i = (int)kind * SoundSynth.Variants + variant;
            if (s_clips[i] != null) return s_clips[i];
            var samples = s_samples != null && s_samples.Status == TaskStatus.RanToCompletion ? s_samples.Result[i] : SoundSynth.Make(kind, variant);
            var clip = AudioClip.Create($"{kind} {variant}", samples.Length, 1, SoundSynth.Rate, false);
            clip.hideFlags = HideFlags.DontSave;
            clip.SetData(samples, 0);
            return s_clips[i] = clip;
        }
    }
}
