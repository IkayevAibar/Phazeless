using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>What can be heard. Each has several variants (<see cref="SoundSynth.Variants"/>).</summary>
    public enum SoundKind
    {
        SwingLight, SwingMedium, SwingHeavy,
        BoneBlunt, BoneCut, BonePierce,
        FleshBlunt, FleshCut, FleshPierce,
        BladeOnBlade, OnShield, GuardBroken,
        Fall, SkeletonDeath, GhoulDeath,
        Footstep, PickUp, ItemDrop, Door,
        /// <summary>A shaft struck, or struck with.</summary>
        Wood,
    }

    /// <summary>
    /// The sounds, worked out sample by sample: noise through filters, damped partials, sweeps.
    /// Nothing is loaded and nothing is random: the same kind and variant give the same samples on
    /// every machine (its own numbers, not UnityEngine.Random, whose sequence the game uses).
    ///
    /// Every sound begins and ends at nothing (a fade of a millisecond in, of several out), has no
    /// offset, and peaks at <see cref="Peak"/>; how loud it is played is the hub's business.
    /// </summary>
    public static class SoundSynth
    {
        public const int Rate = 44100;
        public const int Variants = 4;
        public const float Peak = 0.85f;

        /// <summary>The samples of one variant (0 .. <see cref="Variants"/> - 1), one channel.</summary>
        public static float[] Make(SoundKind kind, int variant)
        {
            var d = new Dice((uint)((int)kind * 7919 + variant * 104729 + 17));
            // How much this variant differs from the middle of its kind.
            float tone = d.Around(1f, 0.07f), length = d.Around(1f, 0.1f);
            float[] s;
            switch (kind)
            {
                case SoundKind.SwingLight: s = Swing(ref d, 0.17f * length, 1500f * tone, 2.2f); break;
                case SoundKind.SwingMedium: s = Swing(ref d, 0.27f * length, 900f * tone, 1.9f); break;
                case SoundKind.SwingHeavy: s = Swing(ref d, 0.42f * length, 480f * tone, 1.6f); break;
                case SoundKind.BoneBlunt: s = Bone(ref d, 0.3f * length, 1.25f * tone, thud: 0.4f, knock: 1.1f, snap: 1f, crunch: 5); break;
                case SoundKind.BoneCut: s = Bone(ref d, 0.2f * length, 1.7f * tone, thud: 0.1f, knock: 0.9f, snap: 1.5f, crunch: 2); break;
                case SoundKind.BonePierce: s = Bone(ref d, 0.16f * length, 1.9f * tone, thud: 0.08f, knock: 0.8f, snap: 1.2f, crunch: 3); break;
                case SoundKind.FleshBlunt: s = Flesh(ref d, 0.28f * length, tone, thud: 0.9f, wet: 0.9f, slice: 0f); break;
                case SoundKind.FleshCut: s = Flesh(ref d, 0.26f * length, tone, thud: 0.45f, wet: 0.9f, slice: 0.8f); break;
                case SoundKind.FleshPierce: s = Flesh(ref d, 0.18f * length, 1.2f * tone, thud: 0.5f, wet: 1f, slice: 0.45f); break;
                case SoundKind.BladeOnBlade: s = Clang(ref d, 0.55f * length, 1900f * tone, 1f); break;
                case SoundKind.OnShield: s = Board(ref d, 0.34f * length, tone); break;
                case SoundKind.GuardBroken: s = Broken(ref d, 0.65f * length, tone); break;
                case SoundKind.Fall: s = Fall(ref d, 0.5f * length, tone); break;
                case SoundKind.SkeletonDeath: s = Rattle(ref d, 1f * length, tone); break;
                case SoundKind.GhoulDeath: s = Growl(ref d, 0.95f * length, tone); break;
                case SoundKind.Footstep: s = Step(ref d, 0.1f * length, tone); break;
                case SoundKind.PickUp: s = PickUp(ref d, 0.26f * length, tone); break;
                case SoundKind.ItemDrop: s = Clatter(ref d, 0.6f * length, tone); break;
                case SoundKind.Wood: s = Shaft(ref d, 0.22f * length, tone); break;
                default: s = Grind(ref d, 1f, tone); break;
            }
            Finish(s);
            return s;
        }

        // ------------------------------------------------------------------ the kinds

        // Air round a blade: noise in a band that rises as the blade comes by and falls behind it.
        static float[] Swing(ref Dice d, float seconds, float band, float spread)
        {
            var s = New(seconds);
            var filter = new Band();
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / s.Length;
                float near = Mathf.Sin(Mathf.PI * Mathf.Pow(t, 0.8f));
                filter.Set(band * (0.6f + (spread - 0.6f) * near * near), 1.3f);
                s[i] = filter.Next(d.Noise()) * near * near;
            }
            return s;
        }

        // Hollow and dry: short partials that do not fit together, a snap, and crumbs after it.
        static float[] Bone(ref Dice d, float seconds, float tone, float thud, float knock, float snap, int crunch)
        {
            var s = New(seconds);
            Partial(s, 0f, 95f * d.Around(1f, 0.05f), 0.05f, thud);
            foreach (float f in new[] { 410f, 690f, 1130f, 1720f })
                Partial(s, 0f, f * tone * d.Around(1f, 0.06f), 0.018f * d.Around(1f, 0.3f), knock * Mathf.Sqrt(410f / f));
            Burst(s, ref d, 0f, 0.012f, 2600f * tone, 0.8f, snap);
            for (int k = 0; k < crunch; k++)
            {
                float at = seconds * (0.12f + 0.5f * d.Unit());
                Partial(s, at, 1500f * tone * d.Around(1f, 0.35f), 0.006f, 0.28f * knock);
                Burst(s, ref d, at, 0.006f, 3000f * tone, 1f, 0.3f * snap);
            }
            return s;
        }

        // Dull and close: a thump, wet noise under it, and for an edge a short tear.
        static float[] Flesh(ref Dice d, float seconds, float tone, float thud, float wet, float slice)
        {
            var s = New(seconds);
            Sweep(s, 0f, 185f * tone, 70f * tone, 0.06f, thud);
            Partial(s, 0f, 270f * tone, 0.03f, 0.45f * thud); // what a small loudspeaker plays of it
            var low = new Low();
            var tear = new Band();
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / Rate;
                low.Set(620f * tone * (1f + 1.5f * Mathf.Exp(-t / 0.03f)));
                s[i] += 1.6f * wet * low.Next(d.Noise()) * Mathf.Exp(-t / 0.055f) * Mathf.Min(1f, t / 0.004f);
                if (slice <= 0f) continue;
                tear.Set(Mathf.Lerp(2600f, 1100f, Mathf.Clamp01(t / 0.09f)) * tone, 1.1f);
                s[i] += 1.1f * slice * tear.Next(d.Noise()) * Mathf.Exp(-t / 0.035f) * Mathf.Min(1f, t / 0.006f);
            }
            return s;
        }

        // A bar of steel struck: partials as far from a chord as a bar's are, the high ones gone first.
        static float[] Clang(ref Dice d, float seconds, float low, float click)
        {
            var s = New(seconds);
            foreach (var (ratio, decay, loud) in new[] { (1f, 0.16f, 1f), (1.46f, 0.12f, 0.8f), (2.07f, 0.09f, 0.7f), (2.81f, 0.06f, 0.55f), (3.64f, 0.035f, 0.45f) })
            {
                float f = low * ratio * d.Around(1f, 0.03f);
                Partial(s, 0f, f, decay, loud);
                Partial(s, 0f, f * 1.006f, decay * 0.8f, 0.6f * loud); // two close together: it shimmers
            }
            Partial(s, 0f, 0.31f * low, 0.02f, 0.5f);
            Burst(s, ref d, 0f, 0.008f, 5200f, 0.7f, click);
            return s;
        }

        // Boards with an iron rim.
        static float[] Board(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Sweep(s, 0f, 190f * tone, 130f * tone, 0.06f, 1f);
            foreach (float f in new[] { 305f, 470f, 760f }) Partial(s, 0f, f * tone * d.Around(1f, 0.05f), 0.035f, 0.6f * Mathf.Sqrt(305f / f));
            Partial(s, 0f, 2350f * tone, 0.07f, 0.16f);
            Partial(s, 0f, 3480f * tone, 0.045f, 0.1f);
            Burst(s, ref d, 0f, 0.015f, 1400f * tone, 0.8f, 0.7f);
            return s;
        }

        // A long dry stick: a knock with a short ring to it, nothing of steel.
        static float[] Shaft(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            foreach (float f in new[] { 340f, 620f, 1050f, 1600f }) Partial(s, 0f, f * tone * d.Around(1f, 0.05f), 0.03f * Mathf.Sqrt(340f / f), Mathf.Sqrt(340f / f));
            Burst(s, ref d, 0f, 0.008f, 1500f * tone, 0.9f, 0.8f);
            Sweep(s, 0f, 170f * tone, 120f * tone, 0.03f, 0.35f);
            return s;
        }

        // Steel torn aside: a lower clang that slides down, with a scrape.
        static float[] Broken(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            foreach (var (f, loud) in new[] { (1180f, 1f), (1730f, 0.8f), (2560f, 0.5f) })
                Sweep(s, 0f, f * tone * d.Around(1f, 0.03f), 0.72f * f * tone, 0.16f, loud);
            Sweep(s, 0f, 150f * tone, 70f * tone, 0.09f, 1.1f);
            var band = new Band();
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / Rate;
                band.Set(Mathf.Lerp(3400f, 1300f, Mathf.Clamp01(t / seconds)) * tone, 2f);
                float teeth = 0.55f + 0.45f * Mathf.Sin(2f * Mathf.PI * 47f * t);
                s[i] += 1.3f * band.Next(d.Noise()) * teeth * Mathf.Exp(-t / 0.2f) * Mathf.Min(1f, t / 0.01f);
            }
            return s;
        }

        // A body on stone: the weight, then what hangs on it.
        static float[] Fall(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Sweep(s, 0f, 88f * tone, 42f * tone, 0.13f, 1f);
            Sweep(s, 0.09f * d.Around(1f, 0.2f), 120f * tone, 60f * tone, 0.06f, 0.45f);
            var low = new Low();
            low.Set(480f * tone);
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / Rate;
                s[i] += 1.5f * low.Next(d.Noise()) * Mathf.Exp(-t / 0.09f) * Mathf.Min(1f, t / 0.005f);
            }
            Partial(s, 0f, 235f * tone, 0.055f, 0.65f);
            Partial(s, 0f, 390f * tone, 0.035f, 0.45f);
            for (int k = 0; k < 4; k++) Burst(s, ref d, 0.03f + 0.25f * d.Unit(), 0.02f, 700f * tone, 0.8f, 0.35f);
            return s;
        }

        // It comes apart: bones on stone, thick at first, then here and there one.
        static float[] Rattle(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Sweep(s, 0f, 140f * tone, 80f * tone, 0.06f, 0.6f);
            float at = 0.01f;
            while (at < seconds - 0.12f)
            {
                float left = 1f - at / seconds;
                float f = 620f * tone * Mathf.Pow(2f, 1.8f * d.Unit());
                Partial(s, at, f, 0.014f, 0.75f * (0.25f + 0.75f * left) * (0.5f + 0.5f * d.Unit()));
                Partial(s, at, 1.83f * f, 0.008f, 0.35f * (0.25f + 0.75f * left));
                Burst(s, ref d, at, 0.005f, 2800f, 1f, 0.25f * left);
                at += 0.018f + 0.1f * (1f - left) * (0.4f + d.Unit()) + 0.02f * d.Unit();
            }
            return s;
        }

        // A throat: a rough low voice that sinks, with breath in it.
        static float[] Growl(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Band first = new Band(), second = new Band();
            var smooth = new Low();
            smooth.Set(14f);
            float turn = 0f;
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / s.Length;
                float shaky = 1f + 0.9f * smooth.Next(d.Noise()) * 8f * 0.1f;
                turn += Mathf.Lerp(128f, 62f, Mathf.Pow(t, 0.7f)) * tone * shaky / Rate;
                float saw = 2f * (turn - Mathf.Floor(turn + 0.5f));
                float source = saw * (0.75f + 0.25f * Mathf.Sin(2f * Mathf.PI * 27f * i / Rate)) + 0.45f * d.Noise();
                first.Set(Mathf.Lerp(620f, 380f, t) * tone, 3f);
                second.Set(Mathf.Lerp(1250f, 850f, t) * tone, 4f);
                float breath = Mathf.Min(1f, t / 0.06f) * Mathf.Pow(1f - t, 1.1f);
                s[i] = (first.Next(source) + 0.55f * second.Next(source) + 0.12f * saw) * breath;
            }
            return s;
        }

        static float[] Step(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Sweep(s, 0f, 150f * tone, 90f * tone, 0.016f, 0.4f);
            var band = new Band();
            band.Set(650f * tone, 0.8f);
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / Rate;
                s[i] += 1.4f * band.Next(d.Noise()) * Mathf.Exp(-t / 0.018f) * Mathf.Min(1f, t / 0.003f);
            }
            return s;
        }

        // A hand closing on a grip, and the steel that stirs.
        static float[] PickUp(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Burst(s, ref d, 0f, 0.03f, 900f * tone, 0.7f, 0.6f);
            foreach (float f in new[] { 2100f, 3350f, 4700f }) Partial(s, 0.045f, f * tone * d.Around(1f, 0.03f), 0.06f, 0.5f * 2100f / f);
            Partial(s, 0.11f, 2600f * tone, 0.03f, 0.2f);
            return s;
        }

        // It lands, and lands again, less each time.
        static float[] Clatter(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            float at = 0f, loud = 1f;
            for (int k = 0; k < 4; k++)
            {
                foreach (var (f, decay) in new[] { (1250f, 0.05f), (2080f, 0.04f), (3300f, 0.025f) })
                    Partial(s, at, f * tone * d.Around(1f, 0.06f), decay, loud * 0.8f * Mathf.Sqrt(1250f / f));
                Sweep(s, at, 210f * tone, 150f * tone, 0.02f, 0.6f * loud);
                Burst(s, ref d, at, 0.007f, 3600f, 0.8f, 0.5f * loud);
                at += 0.17f * Mathf.Pow(0.62f, k) * d.Around(1f, 0.15f);
                loud *= 0.5f;
            }
            return s;
        }

        // A slab that sinks into the floor, and stops.
        static float[] Grind(ref Dice d, float seconds, float tone)
        {
            var s = New(seconds);
            Low low = new Low();
            Band grit = new Band();
            var slow = new Low();
            slow.Set(9f);
            low.Set(150f * tone);
            grit.Set(900f * tone, 0.9f);
            const float stops = 0.86f;
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / Rate;
                float uneven = Mathf.Clamp(0.7f + 6f * slow.Next(d.Noise()), 0.2f, 1.3f);
                float moving = Mathf.Min(1f, t / 0.08f) * Mathf.Clamp01((stops + 0.03f - t) / 0.03f);
                s[i] = (3f * low.Next(d.Noise()) + 0.22f * grit.Next(d.Noise())) * uneven * moving;
            }
            Sweep(s, stops, 85f * tone, 48f * tone, 0.045f, 1f);
            return s;
        }

        // ------------------------------------------------------------------ what they are made of

        static float[] New(float seconds) => new float[Mathf.Max(64, Mathf.RoundToInt(seconds * Rate))];

        /// <summary>A tone struck at <paramref name="at"/> that dies away (<paramref name="decay"/>: seconds to a third).</summary>
        static void Partial(float[] s, float at, float hertz, float decay, float loud) => Sweep(s, at, hertz, hertz, decay, loud);

        static void Sweep(float[] s, float at, float from, float to, float decay, float loud)
        {
            int begin = Mathf.RoundToInt(at * Rate);
            float turn = 0f;
            for (int i = Mathf.Max(0, begin); i < s.Length; i++)
            {
                float t = (float)(i - begin) / Rate;
                float fade = Mathf.Exp(-t / decay);
                if (fade < 1e-4f) break;
                turn += Mathf.Lerp(to, from, fade) / Rate;
                s[i] += loud * fade * Mathf.Min(1f, t / 0.0008f) * Mathf.Sin(2f * Mathf.PI * turn);
            }
        }

        /// <summary>A short burst of noise in a band.</summary>
        static void Burst(float[] s, ref Dice d, float at, float decay, float hertz, float q, float loud)
        {
            int begin = Mathf.RoundToInt(at * Rate);
            var band = new Band();
            band.Set(hertz, q);
            for (int i = Mathf.Max(0, begin); i < s.Length; i++)
            {
                float t = (float)(i - begin) / Rate;
                float fade = Mathf.Exp(-t / decay);
                if (fade < 1e-4f) break;
                s[i] += 1.5f * loud * fade * Mathf.Min(1f, t / 0.0006f) * band.Next(d.Noise());
            }
        }

        static void Finish(float[] s)
        {
            float mean = 0f;
            foreach (float x in s) mean += x;
            mean /= s.Length;
            int fadeIn = Mathf.Min(s.Length / 4, Rate / 1000), fadeOut = Mathf.Min(s.Length / 3, Rate / 60);
            float most = 0f;
            for (int i = 0; i < s.Length; i++)
            {
                float edge = Mathf.Min(1f, (float)i / fadeIn) * Mathf.SmoothStep(0f, 1f, (float)(s.Length - 1 - i) / fadeOut);
                s[i] = (s[i] - mean) * edge;
                most = Mathf.Max(most, Mathf.Abs(s[i]));
            }
            if (most < 1e-6f) return;
            float gain = Peak / most;
            for (int i = 0; i < s.Length; i++) s[i] *= gain;
        }

        /// <summary>One pole: what is above this frequency goes.</summary>
        struct Low
        {
            float _a, _y;
            public void Set(float hertz) => _a = 1f - Mathf.Exp(-2f * Mathf.PI * hertz / Rate);
            public float Next(float x) => _y += _a * (x - _y);
        }

        /// <summary>What is near this frequency stays (a state-variable filter, safe to sweep).</summary>
        struct Band
        {
            float _g, _k, _a1, _a2, _ic1, _ic2;
            public void Set(float hertz, float q)
            {
                _g = Mathf.Tan(Mathf.PI * Mathf.Clamp(hertz, 20f, 0.45f * Rate) / Rate);
                _k = 1f / q;
                _a1 = 1f / (1f + _g * (_g + _k));
                _a2 = _g * _a1;
            }
            public float Next(float x)
            {
                float v3 = x - _ic2;
                float v1 = _a1 * _ic1 + _a2 * v3;
                float v2 = _ic2 + _a2 * _ic1 + _g * _a2 * v3;
                _ic1 = 2f * v1 - _ic1;
                _ic2 = 2f * v2 - _ic2;
                return v1 * _k;
            }
        }
    }

    /// <summary>The effects' own random numbers (xorshift32): nobody else's sequence is touched.</summary>
    public struct Dice
    {
        uint _state;
        public Dice(uint seed) { _state = seed * 2654435761u + 0x9E3779B9u; if (_state == 0) _state = 1; }
        public float Unit()
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;
            return (_state & 0xFFFFFF) / 16777216f;
        }
        public float Noise() => 2f * Unit() - 1f;
        /// <summary>Within this share either way of a value.</summary>
        public float Around(float value, float share) => value * (1f + share * Noise());
        public int Below(int n) => Mathf.Min(n - 1, (int)(Unit() * n));
    }
}
