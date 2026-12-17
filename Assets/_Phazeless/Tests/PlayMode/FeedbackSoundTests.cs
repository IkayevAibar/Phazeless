using System.IO;
using NUnit.Framework;
using Phazeless.Feedback;
using UnityEngine;

namespace Phazeless.Tests
{
    /// <summary>The synthesized sounds, by their numbers: nobody listens to them here.</summary>
    public class FeedbackSoundTests
    {
        /// <summary>Seconds a kind may last, and the hertz its middle (half the power below, half above) may lie at.</summary>
        static (float Shortest, float Longest, float Low, float High) Sensible(SoundKind kind)
        {
            switch (kind)
            {
                // (Each with the room's tail: SoundSynth.Tail more than it was.)
                case SoundKind.SwingLight: return (0.4f, 0.55f, 900f, 4500f);
                case SoundKind.SwingMedium: return (0.5f, 0.65f, 600f, 2500f);
                case SoundKind.SwingHeavy: return (0.65f, 0.85f, 300f, 1300f);
                case SoundKind.BoneBlunt: return (0.4f, 0.65f, 400f, 1500f);
                case SoundKind.BoneCut: return (0.4f, 0.65f, 500f, 3000f);
                case SoundKind.BonePierce: return (0.4f, 0.65f, 800f, 4000f);
                case SoundKind.FleshBlunt: return (0.45f, 0.65f, 80f, 400f);
                case SoundKind.FleshCut: return (0.45f, 0.65f, 100f, 800f);
                case SoundKind.FleshPierce: return (0.45f, 0.65f, 100f, 800f);
                case SoundKind.BladeOnBlade: return (0.9f, 1.2f, 1500f, 6000f);
                case SoundKind.OnShield: return (0.7f, 0.9f, 70f, 600f);
                case SoundKind.GuardBroken: return (0.9f, 1.2f, 1000f, 6000f);
                case SoundKind.Fall: return (0.65f, 1f, 40f, 300f);
                case SoundKind.SkeletonDeath: return (1.1f, 1.5f, 300f, 3000f);
                case SoundKind.GhoulDeath: return (1.1f, 1.45f, 80f, 1200f);
                case SoundKind.Footstep: return (0.3f, 0.5f, 60f, 1200f);
                case SoundKind.PickUp: return (0.45f, 0.65f, 500f, 5000f);
                case SoundKind.Wood: return (0.6f, 0.8f, 250f, 1500f);
                case SoundKind.ItemDrop: return (0.75f, 1.05f, 200f, 4000f);
                case SoundKind.OnMail: return (0.6f, 0.8f, 1500f, 6000f);
                case SoundKind.OnPlate: return (0.65f, 0.85f, 300f, 1500f);
                case SoundKind.OnPadding: return (0.5f, 0.7f, 60f, 400f);
                case SoundKind.Scrape: return (0.6f, 0.9f, 1500f, 9000f);
                case SoundKind.Door: return (1.2f, 1.4f, 30f, 400f);
                default: throw new System.ArgumentException(kind.ToString());
            }
        }

        /// <summary>Power between these frequencies, by the sum over frequencies a tone apart (Goertzel).</summary>
        static float MiddleHertz(float[] s)
        {
            const float step = 1.0595f;
            var power = new System.Collections.Generic.List<(float Hertz, double P)>();
            double all = 0;
            for (float f = 25f; f < 16000f; f *= step)
            {
                double w = 2 * System.Math.PI * f / SoundSynth.Rate, c = 2 * System.Math.Cos(w), a = 0, b = 0;
                foreach (float x in s) { double n = x + c * a - b; b = a; a = n; }
                double p = (a * a + b * b - c * a * b) * f; // as wide as the next one is far away
                power.Add((f, p));
                all += p;
            }
            double sum = 0;
            foreach (var (f, p) in power)
            {
                sum += p;
                if (sum >= all / 2) return f;
            }
            return 0f;
        }

        /// <summary>How much of the power lies above this.</summary>
        static float ShareAbove(float[] s, float hertz)
        {
            double all = 0, above = 0;
            for (float f = 25f; f < 16000f; f *= 1.0595f)
            {
                double w = 2 * System.Math.PI * f / SoundSynth.Rate, c = 2 * System.Math.Cos(w), a = 0, b = 0;
                foreach (float x in s) { double n = x + c * a - b; b = a; a = n; }
                double p = (a * a + b * b - c * a * b) * f;
                all += p;
                if (f >= hertz) above += p;
            }
            return (float)(above / all);
        }

        /// <summary>One can tell them apart: bone is brighter than flesh under the same weapon; and small loudspeakers, which have no deep end, play something of each.</summary>
        [Test]
        public void Sounds_BoneIsBrighterThanFlesh_AndNothingIsOnlyDeep()
        {
            string log = "", wrong = "";
            foreach (var (bone, flesh) in new[] { (SoundKind.BoneBlunt, SoundKind.FleshBlunt), (SoundKind.BoneCut, SoundKind.FleshCut), (SoundKind.BonePierce, SoundKind.FleshPierce) })
                for (int v = 0; v < SoundSynth.Variants; v++)
                {
                    float b = ShareAbove(SoundSynth.Make(bone, v), 800f), f = ShareAbove(SoundSynth.Make(flesh, v), 800f);
                    log += $"\n    {bone} {v}: {b:F2} above 800 Hz, {flesh}: {f:F2}";
                    if (b <= f + 0.1f) wrong += $" {bone} {v} against {flesh};";
                }
            foreach (SoundKind kind in System.Enum.GetValues(typeof(SoundKind)))
            {
                float least = 1f;
                for (int v = 0; v < SoundSynth.Variants; v++) least = Mathf.Min(least, ShareAbove(SoundSynth.Make(kind, v), 200f));
                log += $"\n    {kind}: at least {least:F2} above 200 Hz";
                if (least <= 0.08f) wrong += $" {kind} is only deep, a laptop does not play it;";
            }
            Debug.Log("[TEST] sounds, bright and deep:" + log);
            Assert.IsEmpty(wrong);
        }

        [Test]
        public void Sounds_EveryVariantIsSound_LoudEnough_NotClipped_NoClicks_AndWhereItBelongs()
        {
            string folder = System.Environment.GetEnvironmentVariable("PHZ_WAV_DIR"), log = "";
            foreach (SoundKind kind in System.Enum.GetValues(typeof(SoundKind)))
            {
                var (shortest, longest, low, high) = Sensible(kind);
                float[] first = null;
                for (int v = 0; v < SoundSynth.Variants; v++)
                {
                    var s = SoundSynth.Make(kind, v);
                    string what = $"{kind} {v}";
                    CollectionAssert.AreEqual(s, SoundSynth.Make(kind, v), what + " is not the same twice");
                    float seconds = (float)s.Length / SoundSynth.Rate, peak = 0f, square = 0f, mean = 0f, jump = 0f;
                    for (int i = 0; i < s.Length; i++)
                    {
                        Assert.IsFalse(float.IsNaN(s[i]) || float.IsInfinity(s[i]), what);
                        peak = Mathf.Max(peak, Mathf.Abs(s[i]));
                        square += s[i] * s[i];
                        mean += s[i];
                        if (i > 0) jump = Mathf.Max(jump, Mathf.Abs(s[i] - s[i - 1]));
                    }
                    float rms = Mathf.Sqrt(square / s.Length), middle = MiddleHertz(s);
                    log += $"\n    {what}: {seconds:F2} s, peak {peak:F2}, rms {rms:F3}, middle {middle:F0} Hz, jump {jump:F2}, ends {s[0]:F4} {s[s.Length - 1]:F4}";
                    Assert.That(seconds, Is.InRange(shortest, longest), what);
                    Assert.That(peak, Is.InRange(0.5f, 0.95f), what + ": silent, or clipped");
                    Assert.That(rms, Is.GreaterThan(0.02f), what + " is next to silent");
                    Assert.That(Mathf.Abs(mean / s.Length), Is.LessThan(0.01f), what + " has an offset");
                    Assert.That(Mathf.Abs(s[0]), Is.LessThan(1e-3f), what + " clicks at its beginning");
                    for (int i = s.Length - 20; i < s.Length; i++) Assert.That(Mathf.Abs(s[i]), Is.LessThan(0.01f), what + " clicks at its end");
                    Assert.That(jump, Is.LessThan(1.2f), what + " has a crack in it");
                    Assert.That(middle, Is.InRange(low, high), what + ": not where it belongs");
                    if (first == null) first = s;
                    else CollectionAssert.AreNotEqual(first, s, what + " is the first one again");
                    if (!string.IsNullOrEmpty(folder)) Write(Path.Combine(folder, $"{kind}_{v}.wav"), s);
                }
            }
            Debug.Log("[TEST] sounds:" + log);
            // The three swings go down with the weapon's weight.
            float Of(SoundKind k) => MiddleHertz(SoundSynth.Make(k, 0));
            Assert.That(Of(SoundKind.SwingLight), Is.GreaterThan(1.3f * Of(SoundKind.SwingMedium)));
            Assert.That(Of(SoundKind.SwingMedium), Is.GreaterThan(1.3f * Of(SoundKind.SwingHeavy)));
        }

        static void Write(string path, float[] s)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var w = new BinaryWriter(File.Create(path)))
            {
                void Text(string t) => w.Write(System.Text.Encoding.ASCII.GetBytes(t));
                int bytes = 2 * s.Length;
                Text("RIFF"); w.Write(36 + bytes); Text("WAVEfmt "); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(SoundSynth.Rate); w.Write(2 * SoundSynth.Rate); w.Write((short)2); w.Write((short)16); Text("data"); w.Write(bytes);
                foreach (float x in s) w.Write((short)Mathf.RoundToInt(Mathf.Clamp(x, -1f, 1f) * 32767f));
            }
        }
    }
}
