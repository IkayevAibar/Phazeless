using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// What is worked out about clips and voices, with nothing of Unity's audio in it (so that a
    /// mix can be made the same way outside the game, and tested).
    /// </summary>
    public static class SoundMix
    {
        /// <summary>Samples in a block of an envelope.</summary>
        public const int Block = 256;
        /// <summary>The most all voices together may reach: a little under full scale.</summary>
        public const float Headroom = 0.95f;
        /// <summary>Below this share of the peak a sound is no longer heard over a fight (-50 dB).</summary>
        public const float Inaudible = 0.003f;

        /// <summary>
        /// For each block, the largest sample from there to the end: how loud the clip can still get.
        /// (Not how loud it is: a clip that rings again later must not be counted as over.)
        /// </summary>
        public static float[] Envelope(float[] s)
        {
            var e = new float[(s.Length + Block - 1) / Block];
            float most = 0f;
            for (int b = e.Length - 1; b >= 0; b--)
            {
                int end = Mathf.Min(s.Length, (b + 1) * Block);
                for (int i = b * Block; i < end; i++) most = Mathf.Max(most, Mathf.Abs(s[i]));
                e[b] = most;
            }
            return e;
        }

        /// <summary>Seconds until nothing more is heard of it.</summary>
        public static float Audible(float[] envelope)
        {
            if (envelope.Length == 0) return 0f;
            float floor = envelope[0] * Inaudible;
            int b = 0;
            while (b < envelope.Length && envelope[b] > floor) b++;
            return (float)b * Block / SoundSynth.Rate;
        }

        /// <summary>The loudest 50 ms (root mean square): how loud a clip sounds, by one measure for recorded and made ones.</summary>
        public static float Loudness(float[] s)
        {
            int w = SoundSynth.Rate / 20;
            double sum = 0, most = 0;
            for (int i = 0; i < s.Length; i++)
            {
                sum += s[i] * s[i];
                if (i >= w) sum -= s[i - w] * s[i - w];
                if (i >= w - 1 || i == s.Length - 1) most = System.Math.Max(most, sum / Mathf.Min(w, i + 1));
            }
            return (float)System.Math.Sqrt(System.Math.Max(0, most));
        }

        /// <summary>
        /// A recorded clip made fit to stand for a kind: one channel at <see cref="SoundSynth.Rate"/>,
        /// no offset, the silence before and after it cut away, faded in and out as the made ones are,
        /// and as loud as <paramref name="loudness"/> (<see cref="Loudness"/>) unless it would then pass
        /// <see cref="SoundSynth.Peak"/>. Null if there is nothing in it.
        /// </summary>
        public static float[] Import(float[] data, int channels, int rate, float loudness)
        {
            if (data == null || channels < 1 || rate < 1000) return null;
            int frames = data.Length / channels;
            var mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float sum = 0f;
                for (int c = 0; c < channels; c++) sum += data[i * channels + c];
                mono[i] = sum / channels;
            }
            if (rate != SoundSynth.Rate)
            {
                int n = (int)((long)frames * SoundSynth.Rate / rate);
                var re = new float[n];
                for (int i = 0; i < n; i++)
                {
                    double at = (double)i * rate / SoundSynth.Rate;
                    int k = (int)at;
                    float t = (float)(at - k);
                    re[i] = k + 1 < frames ? mono[k] * (1f - t) + mono[k + 1] * t : mono[Mathf.Min(k, frames - 1)];
                }
                mono = re;
            }
            if (mono.Length == 0) return null;
            double mean = 0;
            foreach (float x in mono) mean += x;
            mean /= mono.Length;
            float peak = 0f;
            for (int i = 0; i < mono.Length; i++) { mono[i] -= (float)mean; peak = Mathf.Max(peak, Mathf.Abs(mono[i])); }
            if (peak < 1e-5f) return null;
            int first = 0, last = mono.Length - 1;
            while (first < mono.Length && Mathf.Abs(mono[first]) < peak * 0.0056f) first++; // -45 dB
            while (last > first && Mathf.Abs(mono[last]) < peak * 0.001f) last--;      // -60 dB
            first = Mathf.Max(0, first - SoundSynth.Rate / 500);
            last = Mathf.Min(mono.Length - 1, last + SoundSynth.Rate / 50);
            int length = Mathf.Min(last - first + 1, (int)(2.5f * SoundSynth.Rate));
            var s = new float[length];
            System.Array.Copy(mono, first, s, 0, length);
            int fadeIn = Mathf.Min(length / 4, SoundSynth.Rate / 1000), fadeOut = Mathf.Min(length / 3, SoundSynth.Rate / 60);
            for (int i = 0; i < length; i++)
                s[i] *= Mathf.Min(1f, (float)i / Mathf.Max(1, fadeIn)) * Mathf.SmoothStep(0f, 1f, (float)(length - 1 - i) / Mathf.Max(1, fadeOut));
            return Level(s, loudness) ? s : null;
        }

        /// <summary>
        /// All of a kind's clips as loud as the softest of them (only ever turned down): the force of a blow
        /// is heard by how loud the hub plays it and by what is in the take, not by which take happens to be
        /// louder (a light take rings more for its peak than a hard one).
        /// </summary>
        public static void Even(System.Collections.Generic.IList<float[]> clips)
        {
            float least = float.MaxValue;
            foreach (var c in clips) if (c != null) least = Mathf.Min(least, Loudness(c));
            if (least == float.MaxValue || least <= 0f) return;
            foreach (var c in clips)
            {
                if (c == null) continue;
                float gain = least / Loudness(c);
                for (int i = 0; i < c.Length; i++) c[i] *= gain;
            }
        }

        /// <summary>As loud as <paramref name="loudness"/> (<see cref="Loudness"/>), but never past <see cref="SoundSynth.Peak"/>. False if there is nothing in it.</summary>
        public static bool Level(float[] s, float loudness)
        {
            float loud = Loudness(s), most = 0f;
            foreach (float x in s) most = Mathf.Max(most, Mathf.Abs(x));
            if (loud < 1e-6f || most < 1e-6f) return false;
            float gain = Mathf.Min(loudness / loud, SoundSynth.Peak / most);
            for (int i = 0; i < s.Length; i++) s[i] *= gain;
            return true;
        }

        /// <summary>
        /// What the bank plays for a recording of a kind (<see cref="SoundBank"/>), next to the made sound
        /// of the same kind, force and variant: either the recording alone, or (<paramref name="layer"/>)
        /// the recording on top of the made sound at <paramref name="gain"/> of its loudness. It is the
        /// sharp, real part; the made one gives the weight and the body. Either way it is in the same room
        /// (<see cref="SoundSynth.InRoom"/>), ends as softly as the made ones, and peaks where they peak
        /// (<see cref="SoundSynth.Peak"/>; how loud it is played is the hub's business, as for them: a
        /// short sharp take is not turned up to a long ringing one's loudness, which would make a light
        /// take as loud as a hard one). Null if there is nothing in the recording.
        /// </summary>
        public static float[] Combine(SoundKind kind, float[] made, float[] data, int channels, int rate, bool layer, float gain)
        {
            float target = Loudness(made);
            var recording = Import(data, channels, rate, target);
            if (recording == null) return null;
            if (layer) for (int i = 0; i < recording.Length; i++) recording[i] *= gain;
            var wet = SoundSynth.InRoom(recording, kind);
            var s = layer ? new float[Mathf.Max(made.Length, wet.Length)] : wet;
            if (layer)
                for (int i = 0; i < s.Length; i++) s[i] = (i < made.Length ? made[i] : 0f) + (i < wet.Length ? wet[i] : 0f);
            int fadeOut = Mathf.Min(s.Length / 3, SoundSynth.Rate / 60);
            for (int i = 0; i < fadeOut; i++) s[s.Length - 1 - i] *= Mathf.SmoothStep(0f, 1f, (float)i / fadeOut);
            float most = 0f;
            foreach (float x in s) most = Mathf.Max(most, Mathf.Abs(x));
            if (most < 1e-6f) return null;
            for (int i = 0; i < s.Length; i++) s[i] *= SoundSynth.Peak / most;
            return s;
        }
    }

    /// <summary>
    /// The voices' book-keeping: which is free, which may give way, and how loud each may be so that
    /// all together never pass <see cref="SoundMix.Headroom"/>. A voice counts as loud as its clip can
    /// still get from where it is (<see cref="SoundMix.Envelope"/>) times its volume; when one more
    /// would be too much, all of them are turned down alike, the new one with them.
    /// </summary>
    public sealed class VoicePool
    {
        struct Slot
        {
            public float Loud, Wanted, Pitch;
            public double From;
            public float[] Envelope;
        }

        readonly Slot[] _slots;
        public int Count => _slots.Length;
        public int Played { get; private set; }
        public int Refused { get; private set; }
        /// <summary>Times the voices had to be turned down together, and the least share any blow was left with.</summary>
        public int Squeezed { get; private set; }
        public float LeastShare { get; private set; } = 1f;

        public VoicePool(int count) => _slots = new Slot[Mathf.Clamp(count, 1, 32)];

        /// <summary>The most this voice can still give, as a sample (0 when it is done).</summary>
        public float Bound(int i, double now)
        {
            ref var v = ref _slots[i];
            if (v.Envelope == null) return 0f;
            long block = System.Math.Max(0L, (long)((now - v.From) * SoundSynth.Rate * v.Pitch) / SoundMix.Block);
            return block >= v.Envelope.Length ? 0f : v.Loud * v.Envelope[block];
        }

        /// <summary>How loud it was meant to be, as far as it is not over: for choosing whom to cut off (being turned down does not make a blow less important).</summary>
        /// (Two that begin at once: the first keeps its voice. One that has begun gives way to a new one as loud.)
        public float Left(int i, double now) => _slots[i].Loud <= 0f ? 0f : Bound(i, now) / SoundSynth.Peak * _slots[i].Wanted / _slots[i].Loud * (now > _slots[i].From ? 0.999f : 1f);

        public float Loud(int i) => _slots[i].Loud;

        public int Busy(double now)
        {
            int n = 0;
            for (int i = 0; i < _slots.Length; i++) if (Bound(i, now) > _slots[i].Loud * SoundSynth.Peak * SoundMix.Inaudible) n++;
            return n;
        }

        /// <summary>
        /// A voice for a clip with this envelope, at this volume (<paramref name="loud"/>, made smaller if
        /// need be), or -1 if every voice is busy with something louder. <paramref name="squeeze"/>: what
        /// every other voice's volume was multiplied by (1: nothing).
        /// </summary>
        public int Take(double now, float[] envelope, float pitch, ref float loud, out float squeeze)
        {
            squeeze = 1f;
            int best = 0;
            float least = float.MaxValue;
            for (int i = 0; i < _slots.Length; i++)
            {
                float left = Left(i, now);
                if (left < least) { least = left; best = i; }
            }
            if (least > 0f && least >= loud) { Refused++; return -1; }
            _slots[best].Envelope = null;
            float others = 0f;
            for (int i = 0; i < _slots.Length; i++) others += Bound(i, now);
            float wanted = loud, mine = loud * (envelope.Length > 0 ? envelope[0] : 0f);
            if (others + mine > SoundMix.Headroom)
            {
                squeeze = SoundMix.Headroom / (others + mine);
                for (int i = 0; i < _slots.Length; i++) _slots[i].Loud *= squeeze;
                loud *= squeeze;
                Squeezed++;
                LeastShare = Mathf.Min(LeastShare, squeeze);
            }
            _slots[best] = new Slot { Loud = loud, Wanted = wanted, Pitch = pitch, From = now, Envelope = envelope };
            Played++;
            return best;
        }
    }
}
