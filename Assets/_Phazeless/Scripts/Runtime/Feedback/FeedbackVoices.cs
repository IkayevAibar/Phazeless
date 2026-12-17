using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// The sounds at once: so many sources, made beforehand and used over and over. When all are
    /// busy a new sound takes the place of the faintest, or is not heard if it is fainter still;
    /// when together they would pass full scale, all are turned down alike (<see cref="VoicePool"/>).
    /// A sound behind a wall is quieter and duller.
    /// </summary>
    public sealed class FeedbackVoices
    {
        /// <summary>Metres from the ear (it is on the camera, 4 to 16 m up) within which nothing gets fainter: zoom does not change the sound.</summary>
        public const float FullWithin = 14f;
        public const float Furthest = 45f;
        /// <summary>Behind a wall: this share of the volume, and nothing above this many hertz.</summary>
        public const float MuffledVolume = 0.5f;
        public const float MuffledHertz = 900f;

        readonly AudioSource[] _sources;
        readonly AudioLowPassFilter[] _dull;
        readonly VoicePool _pool;
        public int Count => _sources.Length;
        public int Played => _pool.Played;
        public int Refused => _pool.Refused;
        public VoicePool Pool => _pool;

        public FeedbackVoices(Transform parent, int count)
        {
            _pool = new VoicePool(count);
            _sources = new AudioSource[_pool.Count];
            _dull = new AudioLowPassFilter[_pool.Count];
            for (int i = 0; i < _sources.Length; i++)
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
                _sources[i] = s;
                _dull[i] = go.AddComponent<AudioLowPassFilter>();
                _dull[i].cutoffFrequency = 22000f;
            }
        }

        public int Busy => _pool.Busy(Time.timeAsDouble);

        /// <summary>The volume voice <paramref name="i"/> was last given (for tests).</summary>
        public float VolumeOf(int i) => _sources[i].volume;
        public float CutoffOf(int i) => _dull[i].cutoffFrequency;

        /// <summary>False if there was no room for it.</summary>
        public bool Play(SoundKind kind, int variant, Vector3 at, float loud, float pitch) => Play(kind, variant, Force.Firm, at, loud, pitch, false, out _);

        /// <summary>False if there was no room for it. <paramref name="voice"/>: which voice it got.</summary>
        public bool Play(SoundKind kind, int variant, Force force, Vector3 at, float loud, float pitch, bool muffled, out int voice)
        {
            double now = Time.timeAsDouble;
            var sound = SoundBank.Get(kind, force, variant);
            if (muffled) loud *= MuffledVolume;
            voice = _pool.Take(now, sound.Envelope, pitch, ref loud, out float squeeze);
            if (voice < 0) return false;
            if (squeeze < 1f)
                for (int i = 0; i < _sources.Length; i++)
                    if (i != voice) _sources[i].volume = _pool.Loud(i);
            var s = _sources[voice];
            s.Stop();
            s.transform.position = at;
            s.clip = sound.Clip;
            s.volume = loud;
            s.pitch = pitch;
            _dull[voice].cutoffFrequency = muffled ? MuffledHertz : 22000f;
            s.Play();
            return true;
        }
    }
}
