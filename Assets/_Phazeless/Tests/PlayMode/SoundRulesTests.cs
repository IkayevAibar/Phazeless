using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Duel;
using Phazeless.Feedback;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// What the sounds are made of, by their numbers (nobody listens here): what meets what is told
    /// apart, a harder blow is not only louder, recordings stand in for a kind, many at once never
    /// pass full scale, clashes that come together are one, walls muffle.
    /// </summary>
    public class SoundRulesTests
    {
        // ------------------------------------------------------------------ measuring

        /// <summary>Power spectrum (Hann window) of a stretch, by a radix-2 FFT of <paramref name="size"/> points.</summary>
        static double[] Spectrum(float[] s, float from, float seconds, int size = 16384)
        {
            int a = Mathf.RoundToInt(from * SoundSynth.Rate), n = Mathf.Min(s.Length - a, Mathf.RoundToInt(seconds * SoundSynth.Rate));
            var re = new double[size];
            var im = new double[size];
            for (int i = 0; i < n && i < size; i++) re[i] = s[a + i] * (0.5 - 0.5 * System.Math.Cos(2 * System.Math.PI * i / (n - 1)));
            for (int i = 1, j = 0; i < size; i++)
            {
                int bit = size >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int len = 2; len <= size; len <<= 1)
            {
                double ang = -2 * System.Math.PI / len;
                for (int i = 0; i < size; i += len)
                    for (int k = 0; k < len / 2; k++)
                    {
                        double c = System.Math.Cos(ang * k), sn = System.Math.Sin(ang * k);
                        double xr = re[i + k + len / 2] * c - im[i + k + len / 2] * sn, xi = re[i + k + len / 2] * sn + im[i + k + len / 2] * c;
                        re[i + k + len / 2] = re[i + k] - xr; im[i + k + len / 2] = im[i + k] - xi;
                        re[i + k] += xr; im[i + k] += xi;
                    }
            }
            var p = new double[size / 2 + 1];
            for (int i = 0; i < p.Length; i++) p[i] = re[i] * re[i] + im[i] * im[i];
            return p;
        }

        static double Band(double[] p, float low, float high, int size = 16384)
        {
            double sum = 0;
            for (int i = 0; i < p.Length; i++)
            {
                float f = (float)i * SoundSynth.Rate / size;
                if (f >= low && f < high) sum += p[i];
            }
            return sum;
        }

        /// <summary>Above 3 kHz against 0.5 to 3 kHz, in the first 60 ms: how bright the meeting is.</summary>
        static double Top(float[] s) { var p = Spectrum(s, 0f, 0.06f); return Band(p, 3000f, 22050f) / Band(p, 500f, 3000f); }
        /// <summary>Below 250 Hz against 0.5 to 3 kHz, in the first 100 ms: how much weight is in it.</summary>
        static double Weight(float[] s) { var p = Spectrum(s, 0f, 0.1f); return Band(p, 0f, 250f) / Band(p, 500f, 3000f); }

        /// <summary>Is 3 to 10 kHz noise (1: flat) or a few tones (near 0)? Geometric over arithmetic mean of the power, first 100 ms.</summary>
        static double Flatness(float[] s)
        {
            var p = Spectrum(s, 0f, 0.1f, 8192);
            double logs = 0, sum = 0;
            int n = 0;
            for (int i = 0; i < p.Length; i++)
            {
                float f = (float)i * SoundSynth.Rate / 8192;
                if (f < 3000f || f >= 10000f) continue;
                logs += System.Math.Log(p[i] + 1e-20);
                sum += p[i];
                n++;
            }
            return System.Math.Exp(logs / n) / (sum / n);
        }

        /// <summary>Milliseconds from the loudest moment of what rings (1 to 8 kHz) until it is 30 dB down.</summary>
        static float Ring(float[] s)
        {
            // The band by two-pole filters both ways round (enough for a decay).
            var y = (float[])s.Clone();
            HighPass(y, 1000f); HighPass(y, 1000f); LowPass(y, 8000f); LowPass(y, 8000f);
            int h = SoundSynth.Rate / 500;
            var e = new float[y.Length];
            double sum = 0;
            for (int i = 0; i < y.Length; i++)
            {
                sum += y[i] * y[i];
                if (i >= h) sum -= y[i - h] * y[i - h];
                e[i] = (float)System.Math.Sqrt(System.Math.Max(0, sum) / h);
            }
            int top = 0;
            for (int i = 1; i < e.Length; i++) if (e[i] > e[top]) top = i;
            for (int i = top; i < e.Length; i++) if (e[i] < e[top] * 0.0316f) return 1000f * (i - top) / SoundSynth.Rate;
            return float.PositiveInfinity;
        }

        static void LowPass(float[] y, float hz)
        {
            float a = 1f - Mathf.Exp(-2f * Mathf.PI * hz / SoundSynth.Rate), v = 0f;
            for (int i = 0; i < y.Length; i++) y[i] = v += a * (y[i] - v);
        }

        static void HighPass(float[] y, float hz)
        {
            float a = 1f - Mathf.Exp(-2f * Mathf.PI * hz / SoundSynth.Rate), v = 0f;
            for (int i = 0; i < y.Length; i++) { v += a * (y[i] - v); y[i] -= v; }
        }

        /// <summary>Peaks per kHz from 0.2 to 10 kHz in the first 200 ms, within 40 dB of the strongest and 6 dB over what is around them: how many modes ring.</summary>
        static float ModesPerKilohertz(float[] s)
        {
            var p = Spectrum(s, 0f, 0.2f);
            var db = p.Select(x => 10 * System.Math.Log10(x + 1e-30)).ToArray();
            double most = db.Max();
            int n = 0;
            for (int i = 7; i < db.Length - 7; i++)
            {
                float f = (float)i * SoundSynth.Rate / 16384;
                if (f < 200f || f >= 10000f || db[i] < most - 40 || db[i] <= db[i - 1] || db[i] < db[i + 1]) continue;
                double around = double.MaxValue;
                for (int k = -6; k <= 6; k++) around = System.Math.Min(around, db[i + k]);
                if (db[i] - around > 6) n++;
            }
            return n / 9.8f;
        }

        static float[] Of(SoundKind kind, Force force, int variant) => SoundSynth.Make(kind, variant, force);

        // ------------------------------------------------------------------ the sounds themselves

        [Test]
        public void Sounds_EveryForceOfEveryBlow_IsSound_TheSameTwice_AndNotClipped()
        {
            string log = "";
            foreach (SoundKind kind in System.Enum.GetValues(typeof(SoundKind)))
            {
                if (!SoundSynth.IsStruck(kind))
                {
                    CollectionAssert.AreEqual(SoundSynth.Make(kind, 1), SoundSynth.Make(kind, 1, Force.Heavy), $"{kind} has no force, and is the same at every one");
                    continue;
                }
                for (int f = 0; f < SoundSynth.Forces; f++)
                    for (int v = 0; v < SoundSynth.Variants; v++)
                    {
                        var force = (Force)f;
                        var s = Of(kind, force, v);
                        string what = $"{kind} {force} {v}";
                        CollectionAssert.AreEqual(s, Of(kind, force, v), what + " is not the same twice");
                        float peak = s.Max(Mathf.Abs);
                        Assert.IsFalse(s.Any(x => float.IsNaN(x) || float.IsInfinity(x)), what);
                        Assert.That(peak, Is.InRange(0.8f, 0.9f), what);
                        Assert.That(Mathf.Abs(s[0]), Is.LessThan(1e-3f), what + " clicks at its beginning");
                        Assert.That(Mathf.Abs(s[s.Length - 1]), Is.LessThan(1e-3f), what + " clicks at its end");
                    }
                log += $" {kind}";
            }
            Debug.Log("[TEST] sounds, every force of:" + log);
        }

        /// <summary>
        /// A light touch ticks: it rings shorter and is duller; a hard blow has more top and more
        /// weight; a heavy weapon's has more weight still. The same variant is the same object struck
        /// harder. (Padding and a shield are left out of weight: their low end is themselves.)
        /// </summary>
        [Test]
        public void Sounds_AHarderBlow_HasMoreTopAndMoreWeight_ALightOneTicks()
        {
            string log = "", wrong = "";
            foreach (var kind in new[] { SoundKind.BladeOnBlade, SoundKind.OnPlate, SoundKind.OnMail, SoundKind.OnShield, SoundKind.Wood })
                for (int v = 0; v < SoundSynth.Variants; v++)
                {
                    float[] light = Of(kind, Force.Light, v), hard = Of(kind, Force.Hard, v), heavy = Of(kind, Force.Heavy, v);
                    double topL = Top(light), topH = Top(hard), wL = Weight(light), wH = Weight(hard), wV = Weight(heavy);
                    float ringL = Ring(light), ringH = Ring(hard);
                    log += $"\n    {kind} {v}: top {topL:F3} -> {topH:F3}, weight {wL:F3} -> {wH:F3} -> heavy {wV:F3}, rings {ringL:F0} -> {ringH:F0} ms";
                    if (topH <= 1.2 * topL) wrong += $" {kind} {v}: no more top;";
                    if (ringL >= ringH) wrong += $" {kind} {v}: a touch rings as long;";
                    if (kind == SoundKind.OnShield) continue;
                    if (wH <= 1.3 * wL) wrong += $" {kind} {v}: no more weight;";
                    if (wV <= 1.1 * wH) wrong += $" {kind} {v}: a heavy weapon has no more weight;";
                }
            Debug.Log("[TEST] sounds, light against hard:" + log);
            Assert.IsEmpty(wrong);
        }

        /// <summary>
        /// What meets what is heard: plate is a short knock and not a bell (its ring is gone in well
        /// under the blade's time, and it is darker); mail is many small links (noise up high, where
        /// blades ring in tones); padding and a shield are mostly low; a shaft is dull; the blade rings in
        /// many modes (the old one had five).
        /// </summary>
        [Test]
        public void Sounds_WhatMeetsWhat_IsToldApart()
        {
            string log = "", wrong = "";
            foreach (var force in new[] { Force.Light, Force.Hard, Force.Heavy })
                for (int v = 0; v < SoundSynth.Variants; v++)
                {
                    var blade = Of(SoundKind.BladeOnBlade, force, v);
                    var plate = Of(SoundKind.OnPlate, force, v);
                    var mail = Of(SoundKind.OnMail, force, v);
                    var padding = Of(SoundKind.OnPadding, force, v);
                    var shield = Of(SoundKind.OnShield, force, v);
                    var wood = Of(SoundKind.Wood, force, v);
                    float ringB = Ring(blade), ringP = Ring(plate);
                    double flatB = Flatness(blade), flatP = Flatness(plate), flatM = Flatness(mail);
                    double topB = Top(blade), topP = Top(plate), topW = Top(wood), topM = Top(mail);
                    double lowS = Weight(shield), lowPad = Weight(padding), lowB = Weight(blade);
                    float modes = ModesPerKilohertz(blade);
                    log += $"\n    {force} {v}: blade rings {ringB:F0} ms, plate {ringP:F0}; flatness up high blade {flatB:F3} plate {flatP:F3} mail {flatM:F3}; " +
                           $"top blade {topB:F3} plate {topP:F3} mail {topM:F3} shaft {topW:F3}; weight shield {lowS:F1} padding {lowPad:F1} blade {lowB:F2}; blade modes {modes:F1}/kHz";
                    if (ringP > 0.7f * ringB) wrong += $" {force} {v}: plate rings like a blade;";
                    if (topP >= topB) wrong += $" {force} {v}: plate as bright as blades;";
                    if (flatM < 0.3 || flatM < 3 * flatB || flatM < 1.5 * flatP) wrong += $" {force} {v}: mail is not many links;";
                    if (topM < 1) wrong += $" {force} {v}: mail is not bright;";
                    if (lowPad < 10 || Top(padding) > 0.6) wrong += $" {force} {v}: padding rings;";
                    if (lowS < 5 || lowS < 5 * lowB) wrong += $" {force} {v}: a shield does not boom;";
                    if (topW >= 0.1 || topW >= topB) wrong += $" {force} {v}: a shaft rings like steel;";
                    if (modes < 8f) wrong += $" {force} {v}: the blade rings in few modes;";
                }
            Debug.Log("[TEST] sounds, what meets what:" + log);
            Assert.IsEmpty(wrong);
        }

        [Test]
        public void Sounds_ForceOf_GoesByStrength_AndAHeavyWeaponIsOneMore()
        {
            Assert.AreEqual(Force.Light, SoundSynth.ForceOf(0.1f, false));
            Assert.AreEqual(Force.Firm, SoundSynth.ForceOf(0.5f, false));
            Assert.AreEqual(Force.Hard, SoundSynth.ForceOf(0.9f, false));
            Assert.AreEqual(Force.Firm, SoundSynth.ForceOf(0.1f, true));
            Assert.AreEqual(Force.Heavy, SoundSynth.ForceOf(0.9f, true));
            foreach (var heavy in new[] { ItemKind.Mace, ItemKind.Axe, ItemKind.Greatsword, ItemKind.Halberd })
                Assert.IsTrue(SoundRules.IsHeavy(Weapons.Of(heavy)), heavy.ToString());
            foreach (var light in new[] { ItemKind.Sword, ItemKind.Dagger })
                Assert.IsFalse(SoundRules.IsHeavy(Weapons.Of(light)), light.ToString());
            Assert.IsFalse(SoundRules.IsHeavy(null));
        }

        [Test]
        public void Sounds_ArmourIsHeardForWhatItIs_AndAFistMakesNothingRing()
        {
            Assert.AreEqual(SoundKind.OnMail, SoundRules.OnArmour(Armours.Of(ItemKind.Mail), false));
            Assert.AreEqual(SoundKind.OnPlate, SoundRules.OnArmour(Armours.Of(ItemKind.Breastplate), false));
            Assert.AreEqual(SoundKind.OnPlate, SoundRules.OnArmour(Armours.Of(ItemKind.Helmet), false));
            Assert.AreEqual(SoundKind.OnPadding, SoundRules.OnArmour(Armours.Of(ItemKind.PaddedCoat), false));
            foreach (var piece in Armours.All) Assert.AreEqual(SoundKind.OnPadding, SoundRules.OnArmour(piece, true), piece.Name);
        }

        // ------------------------------------------------------------------ recordings

        static float[] FakeRecording(int channels, int rate, float offset)
        {
            // Half a second of near nothing, a decaying burst, near nothing again; an offset on it.
            var dice = new Dice(5);
            int n = rate * 2;
            var s = new float[n * channels];
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / rate - 0.5f;
                float x = t < 0f ? 0.0002f * dice.Noise() : 0.4f * Mathf.Exp(-t / 0.05f) * dice.Noise() + 0.0002f * dice.Noise();
                for (int c = 0; c < channels; c++) s[i * channels + c] = x + offset;
            }
            return s;
        }

        [Test]
        public void Sounds_ARecording_IsTrimmed_OneChannel_Faded_AndAsLoudAsTheMadeOne()
        {
            float target = SoundMix.Loudness(Of(SoundKind.BladeOnBlade, Force.Hard, 0));
            var s = SoundMix.Import(FakeRecording(2, 48000, 0.05f), 2, 48000, target);
            float seconds = (float)s.Length / SoundSynth.Rate;
            Debug.Log($"[TEST] sounds, a recording: 2.0 s of it kept as {seconds:F2} s, loudness {SoundMix.Loudness(s):F3} for {target:F3}, peak {s.Max(Mathf.Abs):F2}");
            Assert.That(seconds, Is.InRange(0.3f, 0.8f), "the silence around it is not cut away");
            Assert.That(SoundMix.Loudness(s), Is.EqualTo(target).Within(0.02f * target).Or.LessThan(target), "not levelled");
            Assert.That(s.Max(Mathf.Abs), Is.LessThanOrEqualTo(SoundSynth.Peak + 1e-4f));
            Assert.That(Mathf.Abs(s.Average()), Is.LessThan(0.01f), "the offset stayed");
            Assert.That(Mathf.Abs(s[0]), Is.LessThan(1e-3f));
            Assert.That(Mathf.Abs(s[s.Length - 1]), Is.LessThan(1e-3f));
            Assert.IsNull(SoundMix.Import(new float[1000], 1, 44100, target), "nothing in it");
        }

        [Test]
        public void Sounds_ARecordingForAKind_IsUsed_ForItsForceOnly_IfItsNameSays_AndTheRestIsMade()
        {
            try
            {
                SoundBank.Forget(folders: false);
                SoundBank.Record(SoundKind.OnMail, null, FakeRecording(1, 44100, 0f), 1, 44100, "OnMail/test_a");
                SoundBank.Record(SoundKind.OnMail, null, FakeRecording(2, 22050, 0f), 2, 22050, "OnMail/test_b");
                SoundBank.Record(SoundKind.OnPlate, Force.Heavy, FakeRecording(1, 44100, 0f), 1, 44100, "OnPlate/heavy_test");
                for (int f = 0; f < SoundSynth.Forces; f++) Assert.AreEqual(2, SoundBank.RecordedCount(SoundKind.OnMail, (Force)f));
                Assert.AreEqual("OnMail/test_a", SoundBank.Get(SoundKind.OnMail, Force.Hard, 0).Recording);
                Assert.AreEqual("OnMail/test_b", SoundBank.Get(SoundKind.OnMail, Force.Hard, 1).Recording);
                Assert.AreEqual("OnMail/test_a", SoundBank.Get(SoundKind.OnMail, Force.Light, 2).Recording, "the variants go round");
                Assert.AreEqual("OnPlate/heavy_test", SoundBank.Get(SoundKind.OnPlate, Force.Heavy, 3).Recording);
                Assert.IsNull(SoundBank.Get(SoundKind.OnPlate, Force.Hard, 3).Recording, "another force is made");
                Assert.IsNull(SoundBank.Get(SoundKind.BladeOnBlade, Force.Hard, 0).Recording, "another kind is made");
                var mail = SoundBank.Get(SoundKind.OnMail, Force.Firm, 0);
                Assert.AreEqual(1, mail.Clip.channels);
                Assert.AreEqual(SoundSynth.Rate, mail.Clip.frequency);
                Assert.That(mail.Audible, Is.GreaterThan(0.05f).And.LessThan(mail.Clip.length + 1e-3f));
            }
            finally { SoundBank.Forget(folders: false); }
            Assert.IsNull(SoundBank.Get(SoundKind.OnMail, Force.Hard, 0).Recording, "forgotten");
            SoundBank.Forget();
        }

        /// <summary>
        /// Every clip bank.txt lists is in the build, credited, and plays for its kind and force, as it is
        /// said to (alone, or on the made sound); a light blow plays a light take, a hard one a hard take
        /// (the tool files them so, by how loud each was in its recording).
        /// </summary>
        [Test]
        public void Sounds_EveryListedRecording_IsInTheBuild_Credited_AndPlaysForItsKindAndForce()
        {
            SoundBank.Forget();
            try
            {
                var list = SoundBank.ReadList();
                var credits = Resources.Load<TextAsset>(SoundBank.Credits).text;
                string log = "";
                Assert.That(list.Count, Is.GreaterThanOrEqualTo(40), "bank.txt is missing or nearly empty");
                CollectionAssert.IsEmpty(SoundBank.Missing, "listed, and not in the build");
                foreach (var l in list)
                {
                    string name = $"{l.Kind}/{System.IO.Path.GetFileNameWithoutExtension(l.File)}";
                    StringAssert.Contains(name, credits, "not credited");
                    for (int f = 0; f < SoundSynth.Forces; f++)
                    {
                        if ((l.Force >= 0 && l.Force != f) || (!SoundSynth.IsStruck(l.Kind) && f != (int)Force.Firm)) continue;
                        var sounds = Enumerable.Range(0, SoundSynth.Variants).Select(v => SoundBank.Get(l.Kind, (Force)f, v)).ToList();
                        Assert.IsTrue(sounds.Any(x => x.Recording == name), $"{name} is never played for a {(Force)f} {l.Kind}");
                        Assert.IsTrue(sounds.Where(x => x.Recording == name).All(x => x.Layered == l.Layer), $"{name}: {(l.Layer ? "layered" : "alone")} is what bank.txt says");
                    }
                }
                foreach (SoundKind kind in System.Enum.GetValues(typeof(SoundKind)))
                {
                    var from = SoundBank.Get(kind, Force.Hard, 0);
                    log += $" {kind}: {(from.Recording == null ? "made" : from.Layered ? "layered" : "recorded")};";
                }
                Debug.Log($"[TEST] sounds, the bank: {list.Count} recordings;" + log);
                foreach (var kind in new[] { SoundKind.BladeOnBlade, SoundKind.Wood })
                {
                    float Peak(Force f)
                    {
                        float most = 0f;
                        for (int v = 0; v < SoundSynth.Variants; v++)
                        {
                            var sound = SoundBank.Get(kind, f, v);
                            StringAssert.StartsWith($"{kind}/{f.ToString().ToLowerInvariant()}_", sound.Recording, $"a {f} blow plays another force's take");
                            var data = new float[sound.Clip.samples];
                            sound.Clip.GetData(data, 0);
                            most += data.Max(Mathf.Abs) / SoundSynth.Variants;
                        }
                        return most;
                    }
                    float light = Peak(Force.Light), hard = Peak(Force.Hard);
                    var loudness = new List<float>();
                    for (int f = 0; f < SoundSynth.Forces; f++)
                        for (int v = 0; v < SoundSynth.Variants; v++)
                        {
                            var clip = SoundBank.Get(kind, (Force)f, v).Clip;
                            var data = new float[clip.samples];
                            clip.GetData(data, 0);
                            loudness.Add(SoundMix.Loudness(data));
                        }
                    Assert.That(loudness.Max() / loudness.Min(), Is.LessThan(1.05f), $"{kind}: its takes are not all as loud (the force must be heard by how the hub plays it)");
                    // (Which take is light was decided by the tool from how loud it was in its recording; evened, their peaks say only how sharp they are.)
                    Debug.Log($"[TEST] sounds, {kind}: light takes peak at {light:F2}, hard ones at {hard:F2}, all as loud");
                }
            }
            finally { SoundBank.Forget(); }
        }

        /// <summary>What the bank plays from a recording: no click at either end, never past the peak, in the room.</summary>
        [Test]
        public void Sounds_FromRecordings_BeginAndEndQuietly_AndNeverPassThePeak()
        {
            SoundBank.Forget();
            try
            {
                int n = 0;
                foreach (SoundKind kind in System.Enum.GetValues(typeof(SoundKind)))
                    for (int f = 0; f < SoundSynth.Forces; f++)
                        for (int v = 0; v < SoundSynth.Variants; v++)
                        {
                            var sound = SoundBank.Get(kind, (Force)f, v);
                            if (sound.Recording == null) continue;
                            var s = new float[sound.Clip.samples];
                            sound.Clip.GetData(s, 0);
                            string what = $"{kind} {(Force)f} {v} ({sound.Recording})";
                            Assert.That(s.Max(Mathf.Abs), Is.LessThanOrEqualTo(SoundSynth.Peak + 1e-4f), what);
                            Assert.That(Mathf.Abs(s[0]), Is.LessThan(0.01f), what + " clicks at its beginning");
                            Assert.That(Mathf.Abs(s[s.Length - 1]), Is.LessThan(1e-3f), what + " clicks at its end");
                            Assert.That((float)s.Length / SoundSynth.Rate, Is.GreaterThan(SoundSynth.Tail), what + ": no room after it");
                            n++;
                        }
                Debug.Log($"[TEST] sounds: {n} clips from recordings, all quiet at both ends");
                Assert.That(n, Is.GreaterThan(50));
            }
            finally { SoundBank.Forget(); }
        }

        /// <summary>Every recording in the project is in a kind's folder and named in CREDITS (none yet, but when there are).</summary>
        [Test]
        public void Sounds_EveryRecordingInTheProject_IsInAKindsFolder_AndCredited()
        {
            var credits = Resources.Load<TextAsset>(SoundBank.Credits);
            Assert.IsNotNull(credits, "Resources/Sounds/CREDITS.txt is missing");
            var all = Resources.LoadAll<AudioClip>(SoundBank.Folder);
            int inKinds = 0;
            foreach (SoundKind kind in System.Enum.GetValues(typeof(SoundKind)))
                foreach (var clip in Resources.LoadAll<AudioClip>(SoundBank.Folder + "/" + kind))
                {
                    inKinds++;
                    StringAssert.Contains($"{kind}/{clip.name}", credits.text, "a recording that nobody is credited for");
                }
            Debug.Log($"[TEST] sounds: {all.Length} recordings in the project, {inKinds} in a kind's folder");
            Assert.AreEqual(all.Length, inKinds, "a recording outside every kind's folder is never used");
        }

        // ------------------------------------------------------------------ many at once

        /// <summary>
        /// Sixty hard blows and clangs within half a second, mixed sample by sample as the voices would
        /// play them: with the pool never past full scale, without it far past (so the test can fail).
        /// </summary>
        [Test]
        public void Sounds_ManyAtOnce_NeverPassFullScale()
        {
            var kinds = new[] { SoundKind.BladeOnBlade, SoundKind.OnPlate, SoundKind.GuardBroken, SoundKind.FleshBlunt, SoundKind.OnShield };
            var clips = kinds.SelectMany(k => Enumerable.Range(0, SoundSynth.Variants).Select(v => Of(k, Force.Heavy, v))).ToArray();
            var envelopes = clips.Select(SoundMix.Envelope).ToArray();
            var pool = new VoicePool(24);
            var dice = new Dice(11);
            int length = SoundSynth.Rate * 2;
            var mixed = new double[length];
            var naive = new double[length];
            var blows = Enumerable.Range(0, 60).Select(_ => (At: Mathf.RoundToInt(0.5f * dice.Unit() * SoundSynth.Rate), Clip: dice.Below(clips.Length))).OrderBy(b => b.At).ToList();
            var playing = new (int Clip, int From)?[pool.Count];
            int done = 0;
            void Until(int end)
            {
                for (int i = done; i < end; i++)
                    for (int v = 0; v < playing.Length; v++)
                    {
                        if (!playing[v].HasValue) continue;
                        var (c, from) = playing[v].Value;
                        if (i - from < clips[c].Length) mixed[i] += pool.Loud(v) * clips[c][i - from];
                    }
                done = end;
            }
            foreach (var (at, c) in blows)
            {
                Until(at);
                float loud = 1f;
                int slot = pool.Take((double)at / SoundSynth.Rate, envelopes[c], 1f, ref loud, out _);
                if (slot >= 0) playing[slot] = (c, at);
                for (int i = 0; i < clips[c].Length && at + i < length; i++) naive[at + i] += clips[c][i];
            }
            Until(length);
            double most = mixed.Max(System.Math.Abs), mostNaive = naive.Max(System.Math.Abs);
            Debug.Log($"[TEST] sounds, 60 heavy blows in half a second: peak {most:F3} with the pool ({pool.Played} played, {pool.Refused} refused, turned down {pool.Squeezed} times, to {pool.LeastShare:F2} at least); {mostNaive:F2} without it");
            Assert.That(mostNaive, Is.GreaterThan(1.5), "the test does not hold: they would not clip anyway");
            Assert.That(most, Is.LessThanOrEqualTo(SoundMix.Headroom + 1e-4));
            Assert.That(pool.Squeezed, Is.GreaterThan(0));
        }

        [Test]
        public void Sounds_TheVoices_CountWhatIsStillHeard_NotTheWholeClip()
        {
            var clip = Of(SoundKind.BladeOnBlade, Force.Hard, 0);
            var envelope = SoundMix.Envelope(clip);
            float audible = SoundMix.Audible(envelope), whole = (float)clip.Length / SoundSynth.Rate;
            Debug.Log($"[TEST] sounds: a hard clang is heard for {audible:F2} s of its {whole:F2} s");
            Assert.That(audible, Is.InRange(0.2f, whole));
            var pool = new VoicePool(1);
            float loud = 0.8f;
            Assert.AreEqual(0, pool.Take(0, envelope, 1f, ref loud, out _));
            Assert.AreEqual(1, pool.Busy(0.01));
            Assert.AreEqual(0, pool.Busy(audible + 0.02), "still busy after it is no longer heard");
            float quiet = 0.1f;
            Assert.AreEqual(-1, pool.Take(0.02, envelope, 1f, ref quiet, out _), "a quiet one cut off a loud one");
            Assert.AreEqual(0, pool.Take(audible * 0.9, envelope, 1f, ref quiet, out _), "the end of a loud one kept a new one out");
            float same = 0.1f;
            Assert.AreEqual(0, pool.Take(audible * 0.9 + 0.001, envelope, 1f, ref same, out _), "as loud as the one that just began: the newer wins");
        }

        // ------------------------------------------------------------------ clashes, walls

        [Test]
        public void Sounds_OneMeetingToldByBothBlades_IsOneSound_AndBladesThatKeepGrinding_Scrape_NotRing()
        {
            var chain = new ClashChain();
            var here = new Vector3(1f, 1f, 1f);
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(10.0, here));
            Assert.AreEqual(ClashChain.Outcome.Merged, chain.Next(10.0, here + 0.1f * Vector3.up), "the other blade's word for it");
            var outcomes = new List<ClashChain.Outcome>();
            for (int k = 1; k <= 12; k++) outcomes.Add(chain.Next(10.0 + 0.1 * k, here + 0.02f * k * Vector3.right));
            Debug.Log("[TEST] sounds, a blade grinding on another for 1.2 s: " + string.Join(" ", outcomes));
            Assert.IsFalse(outcomes.Contains(ClashChain.Outcome.Sound), "it rang again while grinding");
            Assert.That(outcomes.Count(o => o == ClashChain.Outcome.Scrape), Is.InRange(3, 5), "a scrape every 0.3 s");
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(13.0, here), "a new blow after a pause rings");
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(13.0, here + 5f * Vector3.right), "a clash elsewhere is another");
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(20.0, here, true, 12f));
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(20.2, here, true, 12f), "a fast blow soon after another rings, it does not grind");
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(30.0, here, false, 3f));
            Assert.AreEqual(ClashChain.Outcome.Sound, chain.Next(30.2, here, false, 3f), "a shield, a shaft or a fist does not grind");
            Assert.AreEqual(ClashChain.Outcome.Merged, chain.Next(30.2, here, false, 3f), "but one meeting told twice is one");
        }

        // ------------------------------------------------------------------ in the hub

        /// <summary>Two armed bodies a metre and a half apart, the striker's weapon ready, and a hub that tells all.</summary>
        static (Health striker, Health victim, FeedbackHub hub, List<FeedbackEvent> told, List<Object> made) Stage(Loadout strikes)
        {
            var made = new List<Object>();
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(20f, 1f, 20f);
            made.Add(floor);
            Health Body(string name, Vector3 at, Loadout loadout)
            {
                var go = new GameObject(name);
                made.Add(go);
                go.transform.position = at;
                go.AddComponent<Phazeless.Character.ActiveRagdoll>();
                go.AddComponent<Phazeless.Character.ProceduralGait>();
                var h = go.AddComponent<Health>();
                h.MaxHealth = 1e6f;
                go.AddComponent<SwordArmController>().Equip(loadout);
                return h;
            }
            var striker = Body("Sound Striker", new Vector3(0f, 0f, 1.5f), strikes);
            var victim = Body("Sound Victim", Vector3.zero, Loadout.Sword);
            Physics.SyncTransforms();
            var hub = FeedbackHub.Make(SceneManager.GetActiveScene(), null);
            made.Add(hub.gameObject);
            hub.Settings = ScriptableObject.CreateInstance<FeedbackSettings>();
            made.Add(hub.Settings);
            var told = new List<FeedbackEvent>();
            hub.Happened += told.Add;
            return (striker, victim, hub, told, made);
        }

        /// <summary>Strike the victim's chest from where the striker's weapon is (so that it is the weapon nearest).</summary>
        static void StrikeWith(Health striker, Health victim, float cutting)
        {
            var sword = striker.GetComponent<SwordArmController>().Sword;
            var hit = new HitInfo { Part = Phazeless.Character.BodyPartId.Chest, Point = sword.TipPosition, Damage = cutting, Cutting = cutting, Attacker = striker.gameObject };
            victim.ApplyHit(in hit);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Sounds_InTheHub_OneClashToldByBothBlades_IsHeardOnce_AMaceStrikesHeavily_AndACutOnMailIsAHardBlow()
        {
            FeedbackHub.PresentInBatchMode = true;
            var made = new List<Object>();
            try
            {
                string log = "";
                foreach (var weapon in new[] { Loadout.Sword, Loadout.Mace })
                {
                    var (striker, victim, hub, told, stage) = Stage(weapon);
                    made.AddRange(stage);
                    for (int i = 0; i < 20; i++) yield return null;
                    StrikeWith(striker, victim, 32f);
                    for (int i = 0; i < 3; i++) yield return null;
                    var blow = told.Single(e => e.Sound == SoundKind.FleshCut);
                    log += $"\n    {weapon}: a cut of 32 is {blow.Force}";
                    Assert.AreEqual(weapon == Loadout.Mace ? Force.Heavy : Force.Hard, blow.Force, $"{weapon}: a hard blow");

                    // One meeting, told by both blades.
                    told.Clear();
                    var point = striker.GetComponent<SwordArmController>().Sword.TipPosition; // (where the striker's weapon met the other)
                    striker.GetComponent<SwordArmController>().Sword.NotifyReplicaClash(new ClashInfo { Point = point, Speed = 14f });
                    victim.GetComponent<SwordArmController>().Sword.NotifyReplicaClash(new ClashInfo { Point = point, Speed = 14f });
                    for (int i = 0; i < 3; i++) yield return null;
                    log += $"; one clash told twice: {string.Join(", ", told.Select(e => $"{e.Sound} {e.Force} heard {e.Heard} merged {e.Merged}"))}";
                    Assert.AreEqual(2, told.Count);
                    Assert.AreEqual(1, told.Count(e => e.Heard), "heard twice");
                    Assert.AreEqual(1, told.Count(e => e.Merged));
                    Assert.That(told.Single(e => e.Heard).Emitted, Is.GreaterThan(0), "no sparks where they met");
                    Assert.AreEqual(0, told.Single(e => e.Merged).Emitted, "the other blade's word for it threw sparks of its own");
                    Assert.IsTrue(told.All(e => e.Force == (weapon == Loadout.Mace ? Force.Heavy : Force.Hard)), "a blade against a mace is a heavy clash, for both blades");

                    // On mail, a full cut is a hard blow, though little gets through.
                    if (weapon == Loadout.Sword)
                    {
                        Armour.On(victim.gameObject).Wear(Outfit.Of(ItemKind.Mail));
                        yield return null;
                        told.Clear();
                        StrikeWith(striker, victim, 32f);
                        for (int i = 0; i < 3; i++) yield return null;
                        var onMail = told.Single(e => e.Sound == SoundKind.OnMail);
                        log += $"; a cut of 32 on mail is {onMail.Force} (strength {onMail.Strength:F2})";
                        Assert.AreEqual(Force.Hard, onMail.Force, "a full cut on mail sounds like a touch");
                    }

                    // Many at once: the voices are turned down together, and what plays is what the book says.
                    for (int k = 0; k < 30; k++) StrikeWith(striker, victim, 30f);
                    for (int i = 0; i < 2; i++) yield return null;
                    var voices = hub.Voices;
                    float sum = 0f;
                    for (int i = 0; i < voices.Count; i++)
                    {
                        if (voices.Pool.Bound(i, Time.timeAsDouble) <= 0f) continue; // (not playing)
                        Assert.AreEqual(voices.Pool.Loud(i), voices.VolumeOf(i), 1e-5f, "a voice plays at another volume than was counted");
                        sum += voices.Pool.Bound(i, Time.timeAsDouble);
                    }
                    log += $"; 30 blows at once: turned down {voices.Pool.Squeezed} times, at most {sum:F2} together";
                    Assert.That(voices.Pool.Squeezed, Is.GreaterThan(0));
                    Assert.That(sum, Is.LessThanOrEqualTo(SoundMix.Headroom + 1e-3f));
                    foreach (var o in stage) if (o != null) Object.Destroy(o);
                    yield return null;
                }
                Debug.Log("[TEST] sounds in the hub:" + log);
            }
            finally
            {
                FeedbackHub.PresentInBatchMode = false;
                foreach (var o in made) if (o != null) Object.Destroy(o);
            }
        }

        [Test]
        public void Sounds_AWallOrAClosedDoorBetween_Muffles_AnOpenWayDoesNot()
        {
            var layout = new DungeonLayout();
            layout.Solids.Add(new Solid { Kind = SolidKind.Wall, Area = new Box2(-0.25f, -5f, 0.25f, 5f), Room = 0 });
            layout.Doors.Add(new DoorLayout { Index = 0, Leaf = new Box2(4.8f, -1.5f, 5.2f, 1.5f) });
            var ear = new Vector3(-2f, 1f, 0f);
            Assert.IsTrue(SoundRules.WallBetween(layout, (DungeonWorld)null, ear, new Vector3(2f, 1f, 0f)), "through a wall");
            Assert.IsFalse(SoundRules.WallBetween(layout, (DungeonWorld)null, ear, new Vector3(-2f, 1f, 4f)), "the same side");
            Assert.IsFalse(SoundRules.WallBetween(layout, (DungeonWorld)null, ear, new Vector3(-6f, 1f, 7f)), "round the end of it");
            Assert.IsTrue(SoundRules.WallBetween(layout, (DungeonWorld)null, new Vector3(3f, 1f, 0f), new Vector3(7f, 1f, 0f)), "through a closed door");
            Assert.IsFalse(SoundRules.WallBetween(layout, (DungeonWorld)null, new Vector3(3f, 1f, 2f), new Vector3(7f, 1f, 2f)), "beside the door");
            Assert.IsFalse(SoundRules.WallBetween((DungeonLayout)null, (DungeonWorld)null, ear, new Vector3(2f, 1f, 0f)), "no floor, no walls");
            layout.Solids.Add(new Solid { Kind = SolidKind.Pillar, Area = new Box2(-4.5f, 2.5f, -3.5f, 3.5f), Room = 0 });
            Assert.IsFalse(SoundRules.WallBetween(layout, (DungeonWorld)null, new Vector3(-4f, 1f, 1f), new Vector3(-4f, 1f, 5f)), "a fight round a pillar is in the same room");
        }

        [DefaultExecutionOrder(10000)]
        sealed class Stepper : MonoBehaviour
        {
            void FixedUpdate() => gameObject.scene.GetPhysicsScene().Simulate(Time.fixedDeltaTime);
        }

        /// <summary>
        /// In a seeded duel (a mace against a sword, where the arms run here): every whoosh is a swing
        /// whose blade is live, none a wind-up or a parry; most live swings are heard, the slow mace's too.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Sounds_OnlyRealAttacks_AreHeardInTheAir_TheMaceToo()
        {
            float savedFixed = Time.fixedDeltaTime, savedCapture = Time.captureDeltaTime;
            Time.fixedDeltaTime = 1f / 60f;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = 1f / 60f;
            FeedbackHub.PresentInBatchMode = true;
            var home = SceneManager.GetActiveScene();
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            Physics.SyncTransforms();
            var scenes = new List<Scene>();
            try
            {
                int whooshes = 0, wrong = 0, live = 0, maceHeard = 0;
                string log = "";
                foreach (int seed in new[] { 2, 5 })
                {
                    var scene = SceneManager.CreateScene($"Sounds whoosh {seed}", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
                    scenes.Add(scene);
                    SceneManager.SetActiveScene(scene);
                    var duel = AiDuel.Create(Vector3.zero, DuelFighter.Skeleton, DuelFighter.Autopilot, seed, 25f, Loadout.Sword, Loadout.Mace);
                    new GameObject("Stepper").AddComponent<Stepper>();
                    var hub = FeedbackHub.Make(scene, null);
                    hub.Settings = ScriptableObject.CreateInstance<FeedbackSettings>();
                    SceneManager.SetActiveScene(home);
                    var sides = new[] { duel.Left, duel.Right };
                    var liveSwings = new HashSet<(int, int)>();
                    hub.Happened += e =>
                    {
                        if (e.Sound > SoundKind.SwingHeavy) return;
                        whooshes++;
                        var side = sides.OrderBy(x => x.Arm.Sword == null ? float.MaxValue : Vector3.Distance(x.Arm.Sword.TipPosition, e.Point)).First();
                        var swing = side.Arm.Swing;
                        if (swing == null || !swing.IsLive || side.Arm.Parrying != SwingKind.None) wrong++;
                        if (side.Loadout == Loadout.Mace) maceHeard++;
                    };
                    while (!duel.IsOver)
                    {
                        yield return null;
                        for (int k = 0; k < 2; k++)
                            if (sides[k].Arm.Swing != null && sides[k].Arm.Swing.IsLive) liveSwings.Add((k, sides[k].Arm.Swing.Count));
                    }
                    live += liveSwings.Count;
                    log += $"\n    seed {seed}: {duel.Summary()}";
                    Object.Destroy(duel.gameObject);
                    Object.Destroy(hub.gameObject);
                    yield return null;
                }
                Debug.Log($"[TEST] sounds in the air: {whooshes} whooshes, {wrong} not on a live blade, for {live} live swings; the mace's {maceHeard}" + log);
                Assert.AreEqual(0, wrong, "a wind-up, a parry or a guard was heard in the air");
                Assert.That(whooshes, Is.InRange(0.6f * live, live), "most live swings are heard, once");
                Assert.That(maceHeard, Is.GreaterThan(0), "the mace is never heard");
            }
            finally
            {
                FeedbackHub.PresentInBatchMode = false;
                Object.Destroy(floor);
                foreach (var scene in scenes) if (scene.isLoaded) SceneManager.UnloadSceneAsync(scene);
                Time.fixedDeltaTime = savedFixed;
                Time.captureDeltaTime = savedCapture;
            }
        }

        /// <summary>
        /// On real floors: wherever a body could walk straight to, nothing is between (no false
        /// muffling inside a room, round a pillar or along a corridor); through every doorway, the
        /// closed door is between and the open one is not.
        /// </summary>
        [Test]
        public void Sounds_OnRealFloors_WhatOneCanWalkStraightTo_IsNotMuffled_AndADoorwayIsWhileTheDoorIsShut()
        {
            int clear = 0, doors = 0;
            string wrong = "";
            for (int seed = 1; seed <= 6; seed++)
            {
                var layout = DungeonGenerator.Generate(seed, DungeonParameters.Default);
                var nav = new DungeonNavGrid(layout, doorsClosed: true);
                var dice = new Dice((uint)seed);
                foreach (var room in layout.Rooms)
                    for (int k = 0; k < 120; k++)
                    {
                        var box = room.Interior;
                        var a = new Vector2(Mathf.Lerp(box.MinX, box.MaxX, dice.Unit()), Mathf.Lerp(box.MinZ, box.MaxZ, dice.Unit()));
                        var other = layout.Rooms[dice.Below(layout.Rooms.Count)].Interior;
                        var b = new Vector2(Mathf.Lerp(other.MinX, other.MaxX, dice.Unit()), Mathf.Lerp(other.MinZ, other.MaxZ, dice.Unit()));
                        if (!nav.LineClear(a, b)) continue;
                        clear++;
                        if (SoundRules.WallBetween(layout, (DungeonWorld)null, new Vector3(a.x, 1f, a.y), new Vector3(b.x, 1f, b.y)))
                            wrong += $" seed {seed}: {a} to {b} can be walked, and is muffled;";
                    }
                foreach (var door in layout.Doors)
                {
                    doors++;
                    var from = new Vector3(door.InFrontOf.x, 1f, door.InFrontOf.y);
                    var to = new Vector3(door.Beyond.x, 1f, door.Beyond.y);
                    if (!SoundRules.WallBetween(layout, i => i != door.Index, from, to)) wrong += $" seed {seed}: door {door.Index} shut, and not muffled;";
                    if (SoundRules.WallBetween(layout, i => true, from, to)) wrong += $" seed {seed}: door {door.Index} open, and muffled;";
                }
            }
            Debug.Log($"[TEST] sounds, walls on six floors: {clear} straight walks, {doors} doorways");
            Assert.That(clear, Is.GreaterThan(300), "the test does not hold: hardly any straight walks");
            Assert.IsEmpty(wrong);
        }

        /// <summary>The hub: a blow in the next room is muffled for the player while the door between is shut, not once it is open.</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Sounds_InTheHub_ABlowBehindAShutDoor_IsMuffled_ThroughAnOpenOne_Not()
        {
            FeedbackHub.PresentInBatchMode = true;
            var made = new List<Object>();
            try
            {
                // Two rooms by hand, one skeleton in the first; the player stands just beyond the door.
                var layout = new DungeonLayout { Seed = 0, Parameters = DungeonParameters.Default };
                layout.Rooms.Add(new RoomLayout { Index = 0, Interior = new Box2(0f, 0f, 14f, 12f) });
                layout.Rooms.Add(new RoomLayout { Index = 1, Interior = new Box2(0f, 13f, 14f, 23f) });
                DungeonGenerator.Join(layout, 0, 1, Direction.North, 11);
                DungeonGenerator.AddWalls(layout);
                layout.Rooms[0].EnemySpawns.Add(new Vector2(11f, 5f));
                layout.Rooms[0].EnemiesFace = new Vector2(11f, 10f);
                layout.PlayerStarts.Add(new Vector2(2.5f, 17f));
                layout.PlayersFace = Vector2.down;
                layout.Exit = new Vector2(11.5f, 20.5f);
                layout.Signature = layout.ComputeSignature();
                var go = new GameObject("Sound Floor");
                made.Add(go);
                var run = go.AddComponent<DungeonRun>();
                run.StartOnItsOwn = false;
                run.StartWithLayout(layout);
                var victim = run.Skeletons[0][0].GetComponent<Health>();
                var beyond = layout.Doors[0].Beyond;
                var player = new GameObject("Sound Listener");
                made.Add(player);
                player.transform.position = new Vector3(beyond.x, 0f, beyond.y + 1f);
                player.AddComponent<Phazeless.Character.ActiveRagdoll>();
                var listener = player.AddComponent<Health>();
                listener.MaxHealth = 1e6f;
                var cameraGo = new GameObject("Sound Camera");
                made.Add(cameraGo);
                cameraGo.AddComponent<Camera>();
                var follow = cameraGo.AddComponent<Phazeless.CameraRig.FollowCamera>();
                follow.Target = listener.Ragdoll != null ? listener.Ragdoll.Pelvis.transform : player.transform;
                var hub = FeedbackHub.Make(SceneManager.GetActiveScene(), follow, run);
                made.Add(hub.gameObject);
                hub.Settings = ScriptableObject.CreateInstance<FeedbackSettings>();
                made.Add(hub.Settings);
                var told = new List<FeedbackEvent>();
                hub.Happened += told.Add;
                for (int i = 0; i < 10; i++) yield return null;
                follow.Target = listener.Ragdoll.Pelvis.transform;
                string log = "";
                foreach (bool open in new[] { false, true })
                {
                    run.World.Doors[0].SetOpen(open, immediately: true);
                    for (int i = 0; i < 3; i++) yield return null;
                    told.Clear();
                    // A blow on the skeleton, where it stands now, seen from the doorway.
                    var at = victim.Ragdoll.Part(Phazeless.Character.BodyPartId.Chest).transform.position;
                    var hit = new HitInfo { Part = Phazeless.Character.BodyPartId.Chest, Point = at, Damage = 20f, Cutting = 20f };
                    victim.ApplyHit(in hit);
                    for (int i = 0; i < 3; i++) yield return null;
                    var e = told.First(x => x.Sound == SoundKind.BoneCut);
                    log += $"\n    door {(open ? "open" : "shut")}: the blow at {at} heard muffled {e.Muffled}";
                    Assert.AreEqual(!open, e.Muffled, open ? "muffled through an open door" : "not muffled behind a shut one");
                    Assert.IsTrue(e.Heard);
                }
                Debug.Log("[TEST] sounds in the hub, through a door:" + log);
            }
            finally
            {
                FeedbackHub.PresentInBatchMode = false;
                foreach (var o in made) if (o != null) Object.Destroy(o);
            }
        }

        [UnityTest]
        public IEnumerator Sounds_AMuffledVoice_IsQuieterAndDuller()
        {
            var root = new GameObject("Sound Voices");
            try
            {
                var voices = new FeedbackVoices(root.transform, 4);
                Assert.IsTrue(voices.Play(SoundKind.OnPlate, 0, Force.Hard, Vector3.zero, 0.5f, 1f, false, out int clear));
                Assert.IsTrue(voices.Play(SoundKind.OnPlate, 1, Force.Hard, Vector3.zero, 0.5f, 1f, true, out int muffled));
                yield return null;
                Debug.Log($"[TEST] sounds, in the open: volume {voices.VolumeOf(clear):F2} up to {voices.CutoffOf(clear):F0} Hz; behind a wall {voices.VolumeOf(muffled):F2} up to {voices.CutoffOf(muffled):F0} Hz");
                Assert.That(voices.VolumeOf(muffled), Is.EqualTo(FeedbackVoices.MuffledVolume * voices.VolumeOf(clear)).Within(0.02f));
                Assert.AreEqual(FeedbackVoices.MuffledHertz, voices.CutoffOf(muffled), 1f);
                Assert.That(voices.CutoffOf(clear), Is.GreaterThan(20000f));
            }
            finally { Object.Destroy(root); }
        }
    }
}
