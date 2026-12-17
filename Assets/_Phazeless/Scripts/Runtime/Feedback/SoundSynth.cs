using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>What can be heard. Each has several variants (<see cref="SoundSynth.Variants"/>), a blow also a force (<see cref="Force"/>).</summary>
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
        /// <summary>A blow on mail: many small links, a dull crunch.</summary>
        OnMail,
        /// <summary>A blow on a breastplate or a helmet: a short thick knock, worn on a body.</summary>
        OnPlate,
        /// <summary>A blow on a padded coat: cloth and the body under it.</summary>
        OnPadding,
        /// <summary>Two blades that grind along each other.</summary>
        Scrape,
    }

    /// <summary>
    /// How hard something was struck. Not only louder: a light touch ticks, a hard blow has more top
    /// and more weight, and a heavy weapon's hard blow has the most weight of all.
    /// </summary>
    public enum Force { Light, Firm, Hard, Heavy }

    /// <summary>
    /// The sounds, worked out sample by sample. Nothing is loaded and nothing is random: the same
    /// kind, variant and force give the same samples on every machine (its own numbers, not
    /// UnityEngine.Random, whose sequence the game uses).
    ///
    /// A blow is built in layers, as a struck thing sounds:
    ///  - the contact: a pulse as long as the two touch (a hard blow is shorter, so it reaches
    ///    higher), and for steel a click of noise;
    ///  - what rings: the modes of what was struck, each a damped resonator driven by that pulse.
    ///    A blade has three families (bending flat, bending edgeways, twisting; frequencies from
    ///    the theory of a free bar, its own length and thickness per variant), close pairs that
    ///    beat, and a hand on its grip that damps the low ones most;
    ///  - the weight: what the arms and the bodies behind it put in, low and short;
    ///  - for grinding blades, stick-slip driving the same modes;
    ///  - and the room: early reflections off stone and a short tail.
    ///
    /// Every sound begins and ends at nothing, has no offset, and peaks at <see cref="Peak"/>;
    /// how loud it is played is the hub's business.
    /// </summary>
    public static class SoundSynth
    {
        public const int Rate = 44100;
        public const int Variants = 4;
        public const int Forces = 4;
        public const float Peak = 0.85f;

        /// <summary>A blow: made in every <see cref="Force"/>. The others have one.</summary>
        public static bool IsStruck(SoundKind kind)
        {
            switch (kind)
            {
                case SoundKind.BoneBlunt: case SoundKind.BoneCut: case SoundKind.BonePierce:
                case SoundKind.FleshBlunt: case SoundKind.FleshCut: case SoundKind.FleshPierce:
                case SoundKind.BladeOnBlade: case SoundKind.OnShield: case SoundKind.Wood:
                case SoundKind.OnMail: case SoundKind.OnPlate: case SoundKind.OnPadding:
                    return true;
                default: return false;
            }
        }

        /// <summary>The force of a blow of this strength (0 .. 1); a heavy weapon's is one more.</summary>
        public static Force ForceOf(float strength, bool heavyWeapon)
        {
            int f = strength < 0.3f ? 0 : strength < 0.7f ? 1 : 2;
            if (heavyWeapon) f++;
            return (Force)Mathf.Min(f, 3);
        }

        /// <summary>The samples of one variant (0 .. <see cref="Variants"/> - 1), one channel, of a firm blow.</summary>
        public static float[] Make(SoundKind kind, int variant) => Make(kind, variant, Force.Firm);

        public static float[] Make(SoundKind kind, int variant, Force force)
        {
            if (!IsStruck(kind)) force = Force.Firm;
            // (The same object at every force: a variant struck harder is the same blade struck harder.)
            var d = new Dice((uint)((int)kind * 7919 + variant * 104729 + 17));
            // How much this variant differs from the middle of its kind.
            float tone = d.Around(1f, 0.07f), length = d.Around(1f, 0.1f);
            var b = new Blow(force, variant);
            float[] s;
            switch (kind)
            {
                case SoundKind.SwingLight: s = Swing(ref d, 0.17f * length, 1500f * tone, 2.2f); break;
                case SoundKind.SwingMedium: s = Swing(ref d, 0.27f * length, 900f * tone, 1.9f); break;
                case SoundKind.SwingHeavy: s = Swing(ref d, 0.42f * length, 480f * tone, 1.6f); break;
                case SoundKind.BoneBlunt: s = Bone(ref d, b, tone, cut: 0f, pierce: 0f); break;
                case SoundKind.BoneCut: s = Bone(ref d, b, tone, cut: 1f, pierce: 0f); break;
                case SoundKind.BonePierce: s = Bone(ref d, b, tone, cut: 0f, pierce: 1f); break;
                case SoundKind.FleshBlunt: s = Flesh(ref d, b, tone, thud: 0.9f, wet: 0.9f, slice: 0f); break;
                case SoundKind.FleshCut: s = Flesh(ref d, b, tone, thud: 0.45f, wet: 0.9f, slice: 0.8f); break;
                case SoundKind.FleshPierce: s = Flesh(ref d, b, 1.2f * tone, thud: 0.5f, wet: 1f, slice: 0.45f); break;
                case SoundKind.BladeOnBlade: s = BladeOnBlade(ref d, b); break;
                case SoundKind.OnShield: s = Shield(ref d, b, tone); break;
                case SoundKind.Wood: s = Shaft(ref d, b, tone); break;
                case SoundKind.OnMail: s = Mail(ref d, b); break;
                case SoundKind.OnPlate: s = Plate(ref d, b, tone); break;
                case SoundKind.OnPadding: s = Padding(ref d, b, tone); break;
                case SoundKind.Scrape: s = Scrape(ref d, 0.3f * length, 1f, 0.6f); break;
                case SoundKind.GuardBroken: s = Broken(ref d); break;
                case SoundKind.Fall: s = Fall(ref d, 0.5f * length, tone); break;
                case SoundKind.SkeletonDeath: s = Rattle(ref d, 1f * length, tone); break;
                case SoundKind.GhoulDeath: s = Growl(ref d, 0.95f * length, tone); break;
                case SoundKind.Footstep: s = Step(ref d, 0.1f * length, tone); break;
                case SoundKind.PickUp: s = PickUp(ref d, 0.26f * length, tone); break;
                case SoundKind.ItemDrop: s = Clatter(ref d, 0.6f * length); break;
                default: s = Grind(ref d, 1f, tone); break;
            }
            s = Room(s, WetOf(kind));
            Finish(s);
            return s;
        }

        /// <summary>How much of the room is heard with a kind (<see cref="Room"/>).</summary>
        public static float WetOf(SoundKind kind)
        {
            switch (kind)
            {
                case SoundKind.SwingLight: case SoundKind.SwingMedium: case SoundKind.SwingHeavy: return 0.04f;
                case SoundKind.BoneBlunt: case SoundKind.BoneCut: case SoundKind.BonePierce: case SoundKind.Wood: case SoundKind.OnMail: case SoundKind.Scrape: case SoundKind.Fall: case SoundKind.ItemDrop: return 0.12f;
                case SoundKind.FleshBlunt: case SoundKind.FleshCut: case SoundKind.FleshPierce: return 0.08f;
                case SoundKind.BladeOnBlade: case SoundKind.GuardBroken: return 0.16f;
                case SoundKind.OnShield: return 0.13f;
                case SoundKind.OnPlate: return 0.14f;
                case SoundKind.OnPadding: return 0.07f;
                case SoundKind.SkeletonDeath: case SoundKind.GhoulDeath: return 0.1f;
                case SoundKind.Footstep: case SoundKind.PickUp: return 0.06f;
                default: return 0.1f;
            }
        }

        /// <summary>A recording, or anything else, in the same room as the made sounds of this kind: the tail added, nothing else changed.</summary>
        public static float[] InRoom(float[] dry, SoundKind kind) => Room(dry, WetOf(kind));

        /// <summary>What a force means to the layers.</summary>
        readonly struct Blow
        {
            /// <summary>0.2 (a touch) .. 1.</summary>
            public readonly float Hard;
            public readonly bool Heavy;
            public readonly int Variant;
            public Blow(Force f, int variant)
            {
                Hard = f == Force.Light ? 0.2f : f == Force.Firm ? 0.5f : f == Force.Hard ? 0.85f : 1f;
                Heavy = f == Force.Heavy;
                Variant = variant;
            }
            /// <summary>Seconds steel touches steel: shorter the harder (Hertz: as the speed to the -1/5).</summary>
            public float SteelContact => Mathf.Lerp(0.00028f, 0.00014f, Hard);
            /// <summary>How much of the arms and bodies is in it.</summary>
            public float Weight => Heavy ? 0.5f : Mathf.Lerp(0.04f, 0.55f, Hard * Hard);
            /// <summary>How long what rings rings, against a firm blow (a touch dies under the noise of the rest at once).</summary>
            public float Sustain => Mathf.Lerp(0.45f, 1.1f, Hard);
        }

        // ------------------------------------------------------------------ steel

        /// <summary>A blade: its length and thickness, where it is struck, how hard it is held.</summary>
        struct Blade
        {
            public float Length, Thick, Width, At, Grip;
        }

        static Blade SomeBlade(ref Dice d, float length = 0.78f, float grip = 1f) => new Blade
        {
            Length = d.Around(length, 0.1f), Thick = d.Around(0.0052f, 0.12f), Width = d.Around(0.042f, 0.1f),
            At = 0.35f + 0.5f * d.Unit(), Grip = grip,
        };

        // A free bar's bending modes: beta*L for the first four, then (2n+1)pi/2.
        static float Beta(int n) => n == 0 ? 4.730f : n == 1 ? 7.853f : n == 2 ? 10.996f : n == 3 ? 14.137f : (2 * n + 3) * Mathf.PI / 2f;

        /// <summary>
        /// The modes of a steel blade. Bending flat (f1 = 5243 t / L^2 for steel, c = 5100 m/s) and
        /// edgeways (the same with the width: they ring when edge meets edge), twisting, a little
        /// out of tune (taper, fuller), each loud as its shape is where it is struck and as well
        /// as a thin blade sends it into the air, some with a twin close by that beats with it.
        /// Steel loses little (Q 2500); the hand on the grip takes most from the low ones.
        /// </summary>
        static List<Mode> BladeModes(ref Dice d, Blade b, float edge, float sustain)
        {
            var modes = new List<Mode>(128);
            float l2 = b.Length * b.Length;
            Family(modes, ref d, b, 5243f * b.Thick / l2, 0.6f * (1f - edge), false, sustain);
            Family(modes, ref d, b, 5243f * b.Width / l2, 1.4f * edge, true, sustain);
            // Twisting: c (2 t / w) 3200 m/s along it, not quite in tune with itself.
            float twist = 2f * b.Thick / b.Width * 3200f / (2f * b.Length);
            for (int n = 1; n < 30; n++)
            {
                float f = twist * n * (1f + 0.012f * n) * d.Around(1f, 0.03f);
                if (f > 12000f) break;
                float shape = 0.3f + 0.7f * Mathf.Abs(Mathf.Sin(n * Mathf.PI * b.At));
                Add(modes, ref d, f, 0.3f * shape * Radiates(f), b, sustain, true);
            }
            return modes;
        }

        static void Family(List<Mode> modes, ref Dice d, Blade b, float first, float loud, bool twins, float sustain)
        {
            for (int n = 0; n < 40; n++)
            {
                float ratio = Beta(n) / Beta(0);
                float f = first * ratio * ratio * d.Around(1f, 0.018f);
                if (f > 13000f) break;
                if (f < 60f) continue;
                float shape = 0.25f + 0.75f * Mathf.Abs(Mathf.Sin((n + 0.5f) * Mathf.PI * b.At + 0.4f));
                Add(modes, ref d, f, loud * shape * Radiates(f), b, sustain, twins);
            }
        }

        static void Add(List<Mode> modes, ref Dice d, float f, float loud, Blade b, float sustain, bool twin)
        {
            const float q = 2500f;
            float held = b.Grip > 0f ? 1f / (b.Grip * (0.03f + f / 26000f)) : 0f;
            float tau = sustain / (Mathf.PI * f / q + held);
            modes.Add(new Mode(f, tau, loud * d.Around(1f, 0.25f)));
            if (twin) modes.Add(new Mode(f * (1f + 0.002f + 0.008f * d.Unit()), tau * d.Around(0.9f, 0.1f), loud * (0.35f + 0.45f * d.Unit())));
        }

        /// <summary>A thin blade hardly moves the air at the low ones.</summary>
        static float Radiates(float f) => f / (f + 2000f);

        // Two blades: the one struck rings, the other too, a click where they meet, the weight behind.
        static float[] BladeOnBlade(ref Dice d, Blow b)
        {
            var s = New(0.75f);
            var first = SomeBlade(ref d);
            var second = SomeBlade(ref d, 0.85f);
            float edge = 0.55f + 0.35f * d.Unit();
            var pulse = Pulse(b.SteelContact);
            RingAll(s, 0, pulse, BladeModes(ref d, first, edge, b.Sustain), 1f);
            RingAll(s, 0, pulse, BladeModes(ref d, second, edge * 0.8f, b.Sustain), 0.75f);
            Click(s, ref d, 0, b, 1f);
            Weight(s, ref d, 0, b, 1f);
            return s;
        }

        /// <summary>The contact: noise above 3 kHz as long as it lasts, more and higher the harder.</summary>
        static void Click(float[] s, ref Dice d, int at, Blow b, float loud)
        {
            Burst(s, ref d, (float)at / Rate, 0.0006f + 0.0006f * (1f - b.Hard), Mathf.Lerp(3500f, 7000f, b.Hard), 0.7f, loud * Mathf.Lerp(0.15f, 0.8f, b.Hard));
        }

        /// <summary>The arms and bodies behind a blow: a low thump, lower and longer under a heavy weapon.</summary>
        static void Weight(float[] s, ref Dice d, int at, Blow b, float loud)
        {
            float w = b.Weight * loud;
            if (w <= 0.01f) return;
            float hz = b.Heavy ? 95f : 140f;
            Sweep(s, (float)at / Rate, hz * d.Around(1.25f, 0.05f), hz * 0.6f, b.Heavy ? 0.07f : 0.045f, 1.3f * w);
            Rumble(s, ref d, (float)at / Rate, b.Heavy ? 420f : 600f, b.Heavy ? 0.04f : 0.025f, 1.2f * w);
        }

        // A breastplate or a helmet: a curved shell, stiff below its ring frequency (c / 2 pi R, some
        // 4 kHz), on a padded body that damps it within a tenth of a second. A tonk, not a bell.
        static float[] Plate(ref Dice d, Blow b, float tone)
        {
            var s = New(0.45f);
            var modes = new List<Mode>
            {
                // The shell as a whole, with the body in it.
                new Mode(d.Around(310f, 0.1f) * tone, 0.05f * b.Sustain, 0.55f),
                new Mode(d.Around(520f, 0.1f) * tone, 0.04f * b.Sustain, 0.45f),
            };
            // Then many, closer together further up (a plate's are spread evenly).
            for (int i = 0; i < 46; i++)
            {
                float f = tone * Mathf.Lerp(480f, 9000f, Mathf.Pow(d.Unit(), 1.5f));
                float tau = (0.008f + 0.045f * Mathf.Pow(480f / f, 0.6f)) * b.Sustain;
                modes.Add(new Mode(f, tau, 0.6f * d.Around(1f, 0.5f) * Mathf.Pow(480f / f, 0.15f)));
            }
            RingAll(s, 0, Pulse(b.SteelContact * 1.4f), modes, 1f);
            // The blade that struck it rings a little, held.
            RingAll(s, 0, Pulse(b.SteelContact), BladeModes(ref d, SomeBlade(ref d), 0.6f, 0.35f * b.Sustain), 0.22f);
            Click(s, ref d, 0, b, 0.8f);
            Weight(s, ref d, 0, b, 0.8f);
            return s;
        }

        // Mail: thousands of rings a centimetre wide, each a tiny bell that only clicks (several kHz,
        // a few ms); a blow sets very many going at once and then fewer, over cloth and a body.
        static float[] Mail(ref Dice d, Blow b)
        {
            var s = New(0.4f);
            float spread = 0.02f + 0.03f * b.Hard;
            int links = Mathf.RoundToInt(40f + 260f * b.Hard);
            var tick = Pulse(0.00008f);
            for (int k = 0; k < links; k++)
            {
                float at = -spread * Mathf.Log(1f - 0.98f * d.Unit());
                float loud = (0.15f + 0.85f * d.Unit()) * Mathf.Exp(-at / (2f * spread));
                float f = Mathf.Lerp(2600f, 8000f + 3000f * b.Hard, d.Unit());
                float tau = 0.002f + 0.004f * d.Unit(), upper = d.Around(1.6f, 0.1f), tau2 = 0.0015f + 0.002f * d.Unit();
                if (at > 0.3f) continue;
                int i = Mathf.RoundToInt(at * Rate);
                Ring(s, i, tick, new Mode(f, tau, loud), 0.5f);
                Ring(s, i, tick, new Mode(f * upper, tau2, 0.6f * loud), 0.5f);
            }
            // The crunch: links pressed together and the coat under them.
            Rumble(s, ref d, 0f, 1300f, 0.03f + 0.02f * b.Hard, 1.1f);
            Burst(s, ref d, 0f, 0.012f, 2200f, 0.6f, 0.6f);
            RingAll(s, 0, Pulse(b.SteelContact), BladeModes(ref d, SomeBlade(ref d), 0.6f, 0.3f * b.Sustain), 0.18f);
            Weight(s, ref d, 0, b, 1.2f);
            return s;
        }

        // Quilted cloth: a dull thud and the body under it, a little rustle, nothing that rings.
        static float[] Padding(ref Dice d, Blow b, float tone)
        {
            var s = New(0.3f);
            Sweep(s, 0f, 165f * tone, 85f * tone, 0.04f + 0.02f * b.Hard, 1f);
            Rumble(s, ref d, 0f, 650f * tone, 0.03f + 0.015f * b.Hard, 1.4f);
            Burst(s, ref d, 0.002f, 0.02f, 2600f * tone, 0.5f, 0.12f + 0.12f * b.Hard);
            Weight(s, ref d, 0, b, 1.2f);
            return s;
        }

        // Boards glued edge to edge, an iron rim and boss, on an arm: the boards boom and die (wood,
        // Q some 45), the rim rings when it is near the blow (half the variants), the blade a little.
        static float[] Shield(ref Dice d, Blow b, float tone)
        {
            var s = New(0.5f);
            var modes = new List<Mode> { new Mode(d.Around(115f, 0.1f) * tone, 0.06f, 1.6f), new Mode(d.Around(190f, 0.1f) * tone, 0.045f, 1.1f) };
            for (int i = 0; i < 26; i++)
            {
                float f = tone * Mathf.Lerp(240f, 2400f, Mathf.Pow(d.Unit(), 1.4f));
                modes.Add(new Mode(f, Mathf.Max(0.006f, 45f / (Mathf.PI * f)), 0.7f * d.Around(1f, 0.4f) * Mathf.Sqrt(240f / f)));
            }
            RingAll(s, 0, Pulse(Mathf.Lerp(0.0011f, 0.0005f, b.Hard)), modes, 1f);
            if (b.Variant % 2 == 1)
            {
                // The rim: a ring of iron, in-plane modes as n(n^2-1)/sqrt(n^2+1), held by the wood.
                var rim = new List<Mode>();
                float first = d.Around(170f, 0.1f);
                for (int n = 2; n < 12; n++)
                {
                    float f = first * n * (n * n - 1) / Mathf.Sqrt(n * n + 1) / 2.683f;
                    if (f > 9000f) break;
                    rim.Add(new Mode(f, 0.09f * b.Sustain, Radiates(f) * d.Around(1f, 0.3f)));
                    rim.Add(new Mode(f * 1.004f, 0.08f * b.Sustain, 0.5f * Radiates(f)));
                }
                RingAll(s, 0, Pulse(b.SteelContact), rim, 0.55f);
            }
            RingAll(s, 0, Pulse(b.SteelContact), BladeModes(ref d, SomeBlade(ref d), 0.6f, 0.4f * b.Sustain), 0.16f);
            Burst(s, ref d, 0f, 0.004f, 1500f * tone, 0.8f, 0.4f + 0.3f * b.Hard);
            Weight(s, ref d, 0, b, 1f);
            return s;
        }

        // A long dry shaft (ash, c 4300 m/s, 3 cm thick): bending modes from the same theory, wood's
        // losses, a knock where it is struck; and the steel that struck it, which rings a little.
        static float[] Shaft(ref Dice d, Blow b, float tone)
        {
            var s = New(0.4f);
            float length = d.Around(1.2f, 0.15f), first = 3.561f * 4300f * 0.0075f / (length * length);
            var modes = new List<Mode>();
            for (int n = 0; n < 20; n++)
            {
                float ratio = Beta(n) / Beta(0), f = first * ratio * ratio * d.Around(1f, 0.03f) * tone;
                if (f > 6000f) break;
                float shape = 0.3f + 0.7f * Mathf.Abs(Mathf.Sin((n + 0.5f) * Mathf.PI * (0.3f + 0.4f * d.Unit())));
                modes.Add(new Mode(f, Mathf.Clamp(60f / (Mathf.PI * f), 0.006f, 0.03f) * b.Sustain, shape * f / (f + 600f))); // (held in two hands: the low ones die soon)
            }
            RingAll(s, 0, Pulse(Mathf.Lerp(0.0008f, 0.0004f, b.Hard)), modes, 1f);
            Burst(s, ref d, 0f, 0.006f, 1800f * tone, 0.9f, 0.8f + 0.4f * b.Hard);
            RingAll(s, 0, Pulse(b.SteelContact), BladeModes(ref d, SomeBlade(ref d), 0.5f, 0.3f * b.Sustain), 0.2f);
            Weight(s, ref d, 0, b, 0.8f);
            return s;
        }

        // Blades that bind and slide: stick and slip, some hundreds of times a second and never
        // evenly, drive the blades' modes; grit above it.
        static float[] Scrape(ref Dice d, float seconds, float loud, float edge)
        {
            int n = Mathf.RoundToInt(seconds * Rate);
            var drive = new float[n];
            float next = 0f;
            var slow = new Low();
            slow.Set(18f);
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / n;
                float env = Mathf.Min(1f, t / 0.08f) * Mathf.Pow(1f - t, 0.8f) * Mathf.Clamp(0.6f + 8f * slow.Next(d.Noise()), 0.15f, 1.4f);
                if (i >= next)
                {
                    drive[i] += env * (0.4f + 0.6f * d.Unit());
                    next = i + Rate / Mathf.Lerp(250f, 700f, d.Unit());
                }
                drive[i] += 0.08f * env * d.Noise();
            }
            var s = New(seconds + 0.15f);
            RingAll(s, 0, drive, BladeModes(ref d, SomeBlade(ref d), edge, 0.4f), 0.6f * loud);
            RingAll(s, 0, drive, BladeModes(ref d, SomeBlade(ref d, 0.85f), edge, 0.4f), 0.45f * loud);
            var grit = new Band();
            grit.Set(6000f, 1.2f);
            for (int i = 0; i < n; i++) s[i] += 2f * loud * grit.Next(drive[i] * d.Noise());
            return s;
        }

        // Steel torn aside: a hard clang, the blade sliding off, the weight.
        static float[] Broken(ref Dice d)
        {
            var clang = BladeOnBlade(ref d, new Blow(Force.Hard, 0));
            var slide = Scrape(ref d, 0.32f, 0.9f, 0.7f);
            var s = New(0.75f);
            for (int i = 0; i < s.Length; i++)
            {
                if (i < clang.Length) s[i] += clang[i];
                int j = i - Rate / 25;
                if (j >= 0 && j < slide.Length) s[i] += 0.45f * slide[j];
            }
            Weight(s, ref d, 0, new Blow(Force.Heavy, 0), 1f);
            return s;
        }

        // It lands, and lands again, less each time: a weapon on stone, ringing as nothing holds it.
        static float[] Clatter(ref Dice d, float seconds)
        {
            var s = New(seconds);
            var blade = SomeBlade(ref d, 0.8f, grip: 0f);
            float at = 0f, loud = 1f;
            for (int k = 0; k < 4; k++)
            {
                blade.At = 0.2f + 0.7f * d.Unit();
                RingAll(s, Mathf.RoundToInt(at * Rate), Pulse(0.0003f), BladeModes(ref d, blade, 0.3f, 0.35f), loud);
                Sweep(s, at, 210f, 150f, 0.02f, 0.5f * loud);
                Burst(s, ref d, at, 0.004f, 3600f, 0.8f, 0.4f * loud);
                at += 0.17f * Mathf.Pow(0.62f, k) * d.Around(1f, 0.15f);
                loud *= 0.5f;
            }
            return s;
        }

        // ------------------------------------------------------------------ bone and flesh

        // Hollow and dry: a bone's own few modes (Q some 25), cracks, crumbs; the weapon's steel a little.
        static float[] Bone(ref Dice d, Blow b, float tone, float cut, float pierce)
        {
            var s = New(Mathf.Lerp(0.16f, 0.3f, b.Hard));
            var modes = new List<Mode>();
            float first = d.Around(780f, 0.12f) * tone * (1f + 0.25f * (cut + pierce));
            for (int n = 0; n < 6; n++)
            {
                float ratio = Beta(n) / Beta(0), f = first * ratio * ratio * d.Around(1f, 0.06f);
                if (f > 9000f) break;
                modes.Add(new Mode(f, Mathf.Max(0.003f, 25f / (Mathf.PI * f)), Mathf.Sqrt(first / f)));
            }
            RingAll(s, 0, Pulse(Mathf.Lerp(0.0007f, 0.0003f, b.Hard)), modes, 1.1f);
            Burst(s, ref d, 0f, 0.01f, 3000f * tone, 0.8f, 1.1f + 0.6f * pierce + 0.3f * b.Hard);
            int crunch = Mathf.RoundToInt(1f + 6f * b.Hard + 2f * pierce);
            for (int k = 0; k < crunch; k++)
            {
                float at = 0.004f + 0.08f * d.Unit() * d.Unit();
                Partial(s, at, 2100f * tone * d.Around(1f, 0.35f), 0.006f, 0.35f);
                Burst(s, ref d, at, 0.005f, 3200f * tone, 1f, 0.35f);
            }
            if (cut + pierce > 0f)
                RingAll(s, 0, Pulse(b.SteelContact), BladeModes(ref d, SomeBlade(ref d), 0.6f, 0.2f), 0.12f * (cut + pierce));
            Sweep(s, 0f, 160f, 110f, 0.025f, 0.2f * b.Weight + 0.05f);
            return s;
        }

        // Dull and close: a thump, wet noise under it, and for an edge a short tear; a hard blow goes deeper.
        static float[] Flesh(ref Dice d, Blow b, float tone, float thud, float wet, float slice)
        {
            var s = New(Mathf.Lerp(0.18f, 0.3f, b.Hard));
            float body = thud * Mathf.Lerp(0.6f, 1.3f, b.Hard);
            Sweep(s, 0f, 185f * tone, 70f * tone, 0.06f, body);
            Partial(s, 0f, 270f * tone, 0.03f, 0.45f * body); // what a small loudspeaker plays of it
            if (b.Hard > 0.6f) Sweep(s, 0f, 95f, 55f, 0.08f, 0.7f * b.Weight); // the chest, struck hard
            var low = new Low();
            var tear = new Band();
            float smack = Mathf.Lerp(1.4f, 0.8f, b.Hard);
            for (int i = 0; i < s.Length; i++)
            {
                float t = (float)i / Rate;
                low.Set(620f * tone * smack * (1f + 1.5f * Mathf.Exp(-t / 0.03f)));
                s[i] += 1.6f * wet * low.Next(d.Noise()) * Mathf.Exp(-t / 0.055f) * Mathf.Min(1f, t / 0.004f);
                if (slice <= 0f) continue;
                tear.Set(Mathf.Lerp(2600f, 1100f, Mathf.Clamp01(t / 0.09f)) * tone, 1.1f);
                s[i] += 1.1f * slice * (0.6f + 0.6f * b.Hard) * tear.Next(d.Noise()) * Mathf.Exp(-t / 0.035f) * Mathf.Min(1f, t / 0.006f);
            }
            return s;
        }

        // ------------------------------------------------------------------ the rest (as they were)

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
            RingAll(s, Mathf.RoundToInt(0.045f * Rate), Pulse(0.0005f), BladeModes(ref d, SomeBlade(ref d), 0.4f, 0.25f), 0.5f);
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

        // ------------------------------------------------------------------ the room

        /// <summary>Seconds the room adds to a sound.</summary>
        public const float Tail = 0.3f;

        /// <summary>
        /// A stone room of some 8 by 8 m: early reflections off the floor and the walls (7 to 37 ms,
        /// each a little duller), then a short diffuse tail (four combs and two all-passes, some 0.6 s
        /// to -60 dB, the highs lost first). <paramref name="wet"/>: how much of it.
        /// </summary>
        static float[] Room(float[] dry, float wet)
        {
            int tail = Mathf.RoundToInt(Tail * Rate);
            var s = new float[dry.Length + tail];
            System.Array.Copy(dry, s, dry.Length);
            if (wet <= 0f) return s;
            var early = new float[s.Length];
            int[] taps = { 309, 485, 750, 1014, 1279, 1632 };
            float[] gains = { 0.5f, -0.42f, 0.34f, -0.28f, 0.22f, -0.18f };
            for (int k = 0; k < taps.Length; k++)
            {
                var dull = new Low();
                dull.Set(7000f - 700f * k);
                for (int i = taps[k]; i < s.Length; i++) early[i] += gains[k] * dull.Next(i - taps[k] < dry.Length ? dry[i - taps[k]] : 0f);
            }
            var late = new float[s.Length];
            foreach (int delay in new[] { 1311, 1637, 1813, 1931 })
            {
                float g = Mathf.Pow(10f, -3f * delay / (0.6f * Rate));
                var line = new float[delay];
                float damp = 0f;
                for (int i = 0; i < s.Length; i++)
                {
                    int j = i % delay;
                    float o = line[j];
                    damp = o * 0.55f + damp * 0.45f;
                    line[j] = (i < dry.Length ? dry[i] : 0f) + g * damp;
                    late[i] += 0.25f * o;
                }
            }
            foreach (int delay in new[] { 225, 341 })
            {
                var line = new float[delay];
                for (int i = 0; i < s.Length; i++)
                {
                    int j = i % delay;
                    float b = line[j], x = late[i];
                    line[j] = x + 0.5f * b;
                    late[i] = b - 0.5f * x;
                }
            }
            for (int i = 0; i < s.Length; i++) s[i] += wet * (0.9f * early[i] + 1.4f * late[i]);
            return s;
        }

        // ------------------------------------------------------------------ what they are made of

        /// <summary>A mode: hertz, seconds to a third (1/e), loudness.</summary>
        readonly struct Mode
        {
            public readonly float Hertz, Tau, Loud;
            public Mode(float hertz, float tau, float loud) { Hertz = hertz; Tau = tau; Loud = loud; }
        }

        static float[] New(float seconds) => new float[Mathf.Max(64, Mathf.RoundToInt(seconds * Rate))];

        /// <summary>A contact of so many seconds: half a sine, its area one (so that the low modes are driven alike; a longer one reaches less high).</summary>
        static float[] Pulse(float seconds)
        {
            int n = Mathf.Max(1, Mathf.RoundToInt(seconds * Rate));
            var p = new float[n];
            float sum = 0f;
            for (int i = 0; i < n; i++) sum += p[i] = Mathf.Sin(Mathf.PI * (i + 0.5f) / n);
            for (int i = 0; i < n; i++) p[i] /= sum;
            return p;
        }

        static void RingAll(float[] s, int at, float[] drive, List<Mode> modes, float loud)
        {
            foreach (var m in modes) Ring(s, at, drive, m, loud);
        }

        /// <summary>A two-pole resonator driven from <paramref name="at"/>: its answer to a single sample is Loud e^(-t/Tau) sin(2 pi f t).</summary>
        static void Ring(float[] s, int at, float[] drive, Mode m, float loud)
        {
            if (m.Hertz >= 0.45f * Rate || m.Hertz <= 0f || m.Loud == 0f) return;
            double w = 2.0 * System.Math.PI * m.Hertz / Rate, r = System.Math.Exp(-1.0 / (m.Tau * Rate));
            double a1 = 2.0 * r * System.Math.Cos(w), a2 = r * r, b = loud * m.Loud * System.Math.Sin(w);
            double y1 = 0.0, y2 = 0.0;
            int end = (int)System.Math.Min(s.Length, at + drive.Length + (long)(m.Tau * Rate * 9.3));
            for (int i = System.Math.Max(0, at); i < end; i++)
            {
                int k = i - at;
                double y = a1 * y1 - a2 * y2 + (k < drive.Length ? b * drive[k] : 0.0);
                y2 = y1;
                y1 = y;
                s[i] += (float)y;
            }
        }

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

        /// <summary>Noise below a frequency that dies away.</summary>
        static void Rumble(float[] s, ref Dice d, float at, float below, float decay, float loud)
        {
            int begin = Mathf.RoundToInt(at * Rate);
            var low = new Low();
            low.Set(below);
            for (int i = Mathf.Max(0, begin); i < s.Length; i++)
            {
                float t = (float)(i - begin) / Rate;
                float fade = Mathf.Exp(-t / decay);
                if (fade < 1e-4f) break;
                s[i] += 2f * loud * fade * Mathf.Min(1f, t / 0.002f) * low.Next(d.Noise());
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
