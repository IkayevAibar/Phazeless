using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// Where each sound comes from: a recording in the project if there is one for its kind, made
    /// (<see cref="SoundSynth"/>) if not. Kind by kind: put clips into
    /// Resources/Sounds/&lt;kind&gt;/ (BladeOnBlade, OnMail, ...) and they are used from then on,
    /// every one a variant; a name that begins with light_, firm_, hard_ or heavy_ is used only for
    /// blows of that force (the others for all of them). Each is made to fit on the way in
    /// (<see cref="SoundMix.Import"/>: one channel, trimmed, faded, as loud as the made one of its
    /// kind and force). Resources/Sounds/CREDITS.txt names where every one came from.
    ///
    /// The clips are made once for the whole process; the samples are worked out on another thread
    /// beforehand (<see cref="Prepare"/>), what has to be read from Unity on the main thread first.
    /// </summary>
    public static class SoundBank
    {
        public const string Folder = "Sounds";
        public const string Credits = "Sounds/CREDITS";
        public static readonly string[] ForcePrefixes = { "light_", "firm_", "hard_", "heavy_" };

        /// <summary>A clip and what is known of it.</summary>
        public sealed class Sound
        {
            public AudioClip Clip;
            /// <summary><see cref="SoundMix.Envelope"/>.</summary>
            public float[] Envelope;
            /// <summary>Seconds that are heard.</summary>
            public float Audible;
            /// <summary>From a recording (its name), or null: made.</summary>
            public string Recording;
        }

        struct Raw
        {
            public SoundKind Kind;
            public int Force; // -1: every force
            public float[] Data;
            public int Channels, Rate;
            public string Name;
        }

        sealed class Prepared
        {
            public float[][] Made;
            public Dictionary<int, List<(float[] Samples, string Name)>> Recorded;
        }

        static readonly int s_kinds = System.Enum.GetValues(typeof(SoundKind)).Length;
        static Sound[] s_made;
        static Dictionary<int, List<Sound>> s_recorded;
        static Task<Prepared> s_samples;
        static List<Raw> s_raw;
        static bool s_gathered;

        // Domain reload may be off: clips do not outlive a Play session, the samples do.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_made = null;
            s_recorded = null;
        }

        static int Key(SoundKind kind, Force force) => (int)kind * SoundSynth.Forces + (int)(SoundSynth.IsStruck(kind) ? force : Force.Firm);
        static int Index(SoundKind kind, Force force, int variant) => Key(kind, force) * SoundSynth.Variants + variant;

        /// <summary>Begin working them out, if nobody has.</summary>
        public static void Prepare()
        {
            if (s_samples != null) return;
            Gather();
            var raw = s_raw.ToArray();
            s_samples = Task.Run(() => Work(raw));
        }

        /// <summary>
        /// Use this recording for a kind (for every force, or one): what a clip in its folder does. For
        /// tests; before <see cref="Prepare"/> or after <see cref="Forget"/>.
        /// </summary>
        public static void Record(SoundKind kind, Force? force, float[] data, int channels, int rate, string name)
        {
            if (s_raw == null) s_raw = new List<Raw>();
            s_raw.Add(new Raw { Kind = kind, Force = force.HasValue ? (int)force.Value : -1, Data = data, Channels = channels, Rate = rate, Name = name });
            s_made = null;
            s_recorded = null;
            s_samples = null;
        }

        /// <summary>Forget everything, recordings handed over by <see cref="Record"/> too; the folders are read again.</summary>
        public static void Forget()
        {
            s_raw = null;
            s_gathered = false;
            s_made = null;
            s_recorded = null;
            s_samples = null;
        }

        /// <summary>The recordings in Resources/Sounds (read on the main thread: Unity's audio data is nowhere else).</summary>
        static void Gather()
        {
            if (s_gathered) return;
            s_gathered = true;
            if (s_raw == null) s_raw = new List<Raw>();
            for (int k = 0; k < s_kinds; k++)
            {
                var kind = (SoundKind)k;
                foreach (var clip in Resources.LoadAll<AudioClip>(Folder + "/" + kind))
                {
                    if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();
                    var data = new float[clip.samples * clip.channels];
                    if (data.Length == 0 || !clip.GetData(data, 0))
                    {
                        Debug.LogWarning($"[PhazelessFeedback] {Folder}/{kind}/{clip.name}: its samples cannot be read (Load Type must be Decompress On Load); the made sound is used");
                        continue;
                    }
                    int force = -1;
                    for (int f = 0; f < ForcePrefixes.Length; f++)
                        if (clip.name.ToLowerInvariant().StartsWith(ForcePrefixes[f])) force = f;
                    s_raw.Add(new Raw { Kind = kind, Force = force, Data = data, Channels = clip.channels, Rate = clip.frequency, Name = $"{kind}/{clip.name}" });
                }
            }
        }

        static Prepared Work(Raw[] raw)
        {
            var made = new float[s_kinds * SoundSynth.Forces * SoundSynth.Variants][];
            System.Threading.Tasks.Parallel.For(0, s_kinds * SoundSynth.Forces, key =>
            {
                var kind = (SoundKind)(key / SoundSynth.Forces);
                var force = (Force)(key % SoundSynth.Forces);
                if (!SoundSynth.IsStruck(kind) && force != Force.Firm) return;
                for (int v = 0; v < SoundSynth.Variants; v++) made[key * SoundSynth.Variants + v] = SoundSynth.Make(kind, v, force);
            });
            return new Prepared { Made = made, Recorded = Import(raw) };
        }

        static Dictionary<int, List<(float[], string)>> Import(Raw[] raw)
        {
            var all = new Dictionary<int, List<(float[], string)>>();
            var target = new Dictionary<int, float>();
            foreach (var r in raw)
                for (int f = 0; f < SoundSynth.Forces; f++)
                {
                    if (r.Force >= 0 && r.Force != f) continue;
                    if (!SoundSynth.IsStruck(r.Kind) && f != (int)Force.Firm) continue;
                    int key = Key(r.Kind, (Force)f);
                    if (!target.TryGetValue(key, out float loud)) target[key] = loud = SoundMix.Loudness(SoundSynth.Make(r.Kind, 0, (Force)f));
                    var s = SoundMix.Import(r.Data, r.Channels, r.Rate, loud);
                    if (s == null) continue;
                    if (!all.TryGetValue(key, out var list)) all[key] = list = new List<(float[], string)>();
                    list.Add((s, r.Name));
                }
            // (In the order of their names: the same variant is the same recording on every machine.)
            foreach (var list in all.Values) list.Sort((a, b) => string.CompareOrdinal(a.Item2, b.Item2));
            return all;
        }

        /// <summary>The recordings that stand for this kind and force (none: it is made).</summary>
        public static int RecordedCount(SoundKind kind, Force force)
        {
            Recorded();
            return s_recorded.TryGetValue(Key(kind, force), out var list) ? list.Count : 0;
        }

        static Dictionary<int, List<Sound>> Recorded()
        {
            if (s_recorded != null) return s_recorded;
            Dictionary<int, List<(float[] Samples, string Name)>> samples;
            if (s_samples != null && s_samples.Status == TaskStatus.RanToCompletion) samples = s_samples.Result.Recorded;
            else
            {
                Gather();
                samples = Import(s_raw.ToArray());
            }
            s_recorded = new Dictionary<int, List<Sound>>();
            foreach (var pair in samples)
            {
                var list = new List<Sound>();
                foreach (var (s, name) in pair.Value) list.Add(Make(s, name, name));
                s_recorded[pair.Key] = list;
            }
            return s_recorded;
        }

        public static Sound Get(SoundKind kind, Force force, int variant)
        {
            if (Recorded().TryGetValue(Key(kind, force), out var recorded) && recorded.Count > 0) return recorded[variant % recorded.Count];
            if (s_made == null) s_made = new Sound[s_kinds * SoundSynth.Forces * SoundSynth.Variants];
            int i = Index(kind, force, variant);
            if (s_made[i] != null && s_made[i].Clip != null) return s_made[i];
            float[] samples = null;
            if (s_samples != null && s_samples.Status == TaskStatus.RanToCompletion)
            {
                samples = s_samples.Result.Made[i];
                s_samples.Result.Made[i] = null; // the clip has them now
            }
            if (samples == null) samples = SoundSynth.Make(kind, variant, SoundSynth.IsStruck(kind) ? force : Force.Firm);
            return s_made[i] = Make(samples, $"{kind} {force} {variant}", null);
        }

        /// <summary>The clip of a variant of a firm blow (or of a kind that has no force).</summary>
        public static AudioClip Clip(SoundKind kind, int variant) => Get(kind, Force.Firm, variant).Clip;

        static Sound Make(float[] samples, string name, string recording)
        {
            var clip = AudioClip.Create(name, samples.Length, 1, SoundSynth.Rate, false);
            clip.hideFlags = HideFlags.DontSave;
            clip.SetData(samples, 0);
            var envelope = SoundMix.Envelope(samples);
            return new Sound { Clip = clip, Envelope = envelope, Audible = SoundMix.Audible(envelope), Recording = recording };
        }
    }
}
