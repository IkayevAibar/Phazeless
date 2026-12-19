using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// Where each sound comes from, kind by kind and force by force:
    ///  - recorded: clips in Resources/Sounds/&lt;kind&gt;/ stand for the kind, alone;
    ///  - layered: the clip is the sharp, real part on top of the made sound (<see cref="SoundSynth"/>),
    ///    which gives the weight and the body;
    ///  - made: no clip, the synthesis.
    /// Resources/Sounds/bank.txt (written by Tools/sound-bank/cut_sounds.py) lists the clips and how
    /// each is used: kind, file, force (light, firm, hard, heavy, or all), recorded or layer, gain. A clip
    /// put into a kind's folder by hand and not listed is recorded, for every force unless its name
    /// begins with light_, firm_, hard_ or heavy_. Every variant is one of the clips (in turn), made fit
    /// on the way in (<see cref="SoundMix.Combine"/>: one channel, trimmed, faded, in the same room, as
    /// loud as the made sound of its kind and force). Resources/Sounds/CREDITS.txt names where every
    /// one came from.
    ///
    /// The clips are made once for the whole process; the samples are worked out on another thread
    /// beforehand (<see cref="Prepare"/>), what has to be read from Unity on the main thread first.
    /// </summary>
    public static class SoundBank
    {
        public const string Folder = "Sounds";
        public const string Credits = "Sounds/CREDITS";
        public const string List = "Sounds/bank";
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
            /// <summary>The recording is laid on the made sound.</summary>
            public bool Layered;
        }

        /// <summary>A line of bank.txt.</summary>
        public struct Listed
        {
            public SoundKind Kind;
            public string File;
            /// <summary>-1: every force.</summary>
            public int Force;
            public bool Layer;
            public float Gain;
        }

        struct Raw
        {
            public SoundKind Kind;
            public int Force; // -1: every force
            public bool Layer;
            public float Gain;
            public float[] Data;
            public int Channels, Rate;
            public string Name;
        }

        sealed class Prepared
        {
            public float[][] Made;
            /// <summary>By key: for every variant its samples, and the recording's name.</summary>
            public Dictionary<int, (float[] Samples, string Name, bool Layered)[]> Recorded;
        }

        static readonly int s_kinds = System.Enum.GetValues(typeof(SoundKind)).Length;
        static Sound[] s_made;
        static Dictionary<int, Sound[]> s_recorded;
        static Task<Prepared> s_samples;
        static List<Raw> s_raw;
        static bool s_gathered;
        static readonly List<string> s_missing = new List<string>();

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
            if (!Application.isEditor)
            {
                var kinds = new SortedSet<string>();
                foreach (var r in raw) kinds.Add(r.Kind.ToString());
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null, "{0}", $"[PhazelessFeedback] recordings: {raw.Length} clips for {string.Join(", ", kinds)}; {s_missing.Count} listed and missing");
            }
            s_samples = Task.Run(() => Work(raw));
        }

        /// <summary>
        /// Use this recording for a kind (for every force, or one), as a clip in its folder is used. For
        /// tests; before <see cref="Prepare"/> or after <see cref="Forget"/>.
        /// </summary>
        public static void Record(SoundKind kind, Force? force, float[] data, int channels, int rate, string name, bool layer = false, float gain = 1f)
        {
            if (s_raw == null) s_raw = new List<Raw>();
            s_raw.Add(new Raw { Kind = kind, Force = force.HasValue ? (int)force.Value : -1, Layer = layer, Gain = gain, Data = data, Channels = channels, Rate = rate, Name = name });
            s_made = null;
            s_recorded = null;
            s_samples = null;
        }

        /// <summary>Forget everything, recordings handed over by <see cref="Record"/> too. <paramref name="folders"/>: read the project's recordings again (false: as if there were none).</summary>
        public static void Forget(bool folders = true)
        {
            s_raw = folders ? null : new List<Raw>();
            s_gathered = !folders;
            s_made = null;
            s_recorded = null;
            s_samples = null;
        }

        /// <summary>The lines of bank.txt (none if it is not there).</summary>
        public static List<Listed> ReadList()
        {
            var list = new List<Listed>();
            var text = Resources.Load<TextAsset>(List);
            if (text == null) return list;
            foreach (var line in text.text.Split('\n'))
            {
                var l = line.Trim();
                if (l.Length == 0 || l[0] == '#') continue;
                var f = l.Split('\t');
                if (f.Length < 5 || !System.Enum.TryParse<SoundKind>(f[0], out var kind)) { Debug.LogWarning($"[PhazelessFeedback] {List}: cannot read \"{l}\""); continue; }
                int force = System.Array.IndexOf(ForcePrefixes, f[2] + "_");
                float.TryParse(f[4], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float gain);
                list.Add(new Listed { Kind = kind, File = f[1], Force = force, Layer = f[3] == "layer", Gain = gain });
            }
            return list;
        }

        /// <summary>Listed clips that are not in the build (by <see cref="Gather"/>; for tests).</summary>
        public static IReadOnlyList<string> Missing { get { Gather(); return s_missing; } }

        /// <summary>The recordings in Resources/Sounds (read on the main thread: Unity's audio data is nowhere else).</summary>
        static void Gather()
        {
            if (s_gathered) return;
            s_gathered = true;
            s_missing.Clear();
            if (s_raw == null) s_raw = new List<Raw>();
            var listed = new HashSet<string>();
            foreach (var l in ReadList())
            {
                string name = $"{l.Kind}/{System.IO.Path.GetFileNameWithoutExtension(l.File)}";
                listed.Add(name);
                var clip = Resources.Load<AudioClip>(Folder + "/" + name);
                if (clip == null) { s_missing.Add(name); Debug.LogWarning($"[PhazelessFeedback] {Folder}/{name} is listed in bank.txt and is not in the build: the made sound is used"); continue; }
                if (Read(clip, out var data)) s_raw.Add(new Raw { Kind = l.Kind, Force = l.Force, Layer = l.Layer, Gain = l.Gain, Data = data, Channels = clip.channels, Rate = clip.frequency, Name = name });
            }
            for (int k = 0; k < s_kinds; k++)
            {
                var kind = (SoundKind)k;
                foreach (var clip in Resources.LoadAll<AudioClip>(Folder + "/" + kind))
                {
                    string name = $"{kind}/{clip.name}";
                    if (listed.Contains(name) || !Read(clip, out var data)) continue;
                    int force = -1;
                    for (int f = 0; f < ForcePrefixes.Length; f++)
                        if (clip.name.ToLowerInvariant().StartsWith(ForcePrefixes[f])) force = f;
                    s_raw.Add(new Raw { Kind = kind, Force = force, Gain = 1f, Data = data, Channels = clip.channels, Rate = clip.frequency, Name = name });
                }
            }
        }

        static bool Read(AudioClip clip, out float[] data)
        {
            if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();
            data = new float[clip.samples * clip.channels];
            if (data.Length > 0 && clip.GetData(data, 0)) return true;
            Debug.LogWarning($"[PhazelessFeedback] {Folder}/{clip.name}: its samples cannot be read (Load Type must be Decompress On Load); the made sound is used");
            return false;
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
            return new Prepared { Made = made, Recorded = Combine(raw, made) };
        }

        static Dictionary<int, (float[], string, bool)[]> Combine(Raw[] raw, float[][] made)
        {
            // Which recordings stand for each kind and force, in the order of their names (the same
            // variant is the same recording on every machine).
            var byKey = new Dictionary<int, List<Raw>>();
            foreach (var r in raw)
                for (int f = 0; f < SoundSynth.Forces; f++)
                {
                    if (r.Force >= 0 && r.Force != f) continue;
                    if (!SoundSynth.IsStruck(r.Kind) && f != (int)Force.Firm) continue;
                    int key = Key(r.Kind, (Force)f);
                    if (!byKey.TryGetValue(key, out var list)) byKey[key] = list = new List<Raw>();
                    list.Add(r);
                }
            var all = new Dictionary<int, (float[], string, bool)[]>();
            foreach (var pair in byKey)
            {
                pair.Value.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
                var kind = (SoundKind)(pair.Key / SoundSynth.Forces);
                var force = (Force)(pair.Key % SoundSynth.Forces);
                var variants = new (float[], string, bool)[SoundSynth.Variants];
                bool any = false;
                for (int v = 0; v < SoundSynth.Variants; v++)
                {
                    var r = pair.Value[v % pair.Value.Count];
                    var m = made != null && made[pair.Key * SoundSynth.Variants + v] != null ? made[pair.Key * SoundSynth.Variants + v] : SoundSynth.Make(kind, v, force);
                    var s = SoundMix.Combine(kind, m, r.Data, r.Channels, r.Rate, r.Layer, r.Gain);
                    if (s == null) continue;
                    variants[v] = (s, r.Name, r.Layer);
                    any = true;
                }
                if (any) all[pair.Key] = variants;
            }
            for (int k = 0; k < s_kinds; k++)
            {
                var clips = new List<float[]>();
                for (int f = 0; f < SoundSynth.Forces; f++)
                    if (all.TryGetValue(k * SoundSynth.Forces + f, out var vs)) foreach (var v in vs) clips.Add(v.Item1);
                SoundMix.Even(clips);
            }
            return all;
        }

        /// <summary>The recordings that stand for this kind and force (none: it is made).</summary>
        public static int RecordedCount(SoundKind kind, Force force)
        {
            Gather();
            var names = new HashSet<string>();
            foreach (var r in s_raw)
                if (r.Kind == kind && (r.Force < 0 || Key(kind, (Force)r.Force) == Key(kind, force))) names.Add(r.Name);
            return names.Count;
        }

        /// <summary>
        /// The prepared samples, waiting for <see cref="Prepare"/>'s work if it is still running: what
        /// is left of it is shorter than doing it all again here, on the main thread (about 3 s in the
        /// built game, at the first sound of a run). False: there is none (not prepared, or it failed).
        /// </summary>
        static bool WorkDone()
        {
            if (s_samples == null) return false;
            if (!s_samples.IsCompleted)
            {
                try { s_samples.Wait(); }
                catch (System.AggregateException) { return false; }
            }
            return s_samples.Status == TaskStatus.RanToCompletion;
        }

        static Dictionary<int, Sound[]> Recorded()
        {
            if (s_recorded != null) return s_recorded;
            Dictionary<int, (float[] Samples, string Name, bool Layered)[]> samples;
            if (WorkDone()) samples = s_samples.Result.Recorded;
            else
            {
                Gather();
                samples = Combine(s_raw.ToArray(), null);
            }
            s_recorded = new Dictionary<int, Sound[]>();
            foreach (var pair in samples)
            {
                var sounds = new Sound[SoundSynth.Variants];
                for (int v = 0; v < sounds.Length; v++)
                {
                    var (s, name, layered) = pair.Value[v];
                    if (s == null) continue;
                    sounds[v] = Make(s, $"{name} {v}", name);
                    sounds[v].Layered = layered;
                }
                s_recorded[pair.Key] = sounds;
            }
            return s_recorded;
        }

        public static Sound Get(SoundKind kind, Force force, int variant)
        {
            if (Recorded().TryGetValue(Key(kind, force), out var recorded) && recorded[variant] != null && recorded[variant].Clip != null) return recorded[variant];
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
