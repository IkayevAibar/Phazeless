using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// For measuring what the look costs, nothing else: <c>-phazelessProbeOff a,b,...</c> switches
    /// parts of it off in the built game so their frame time can be compared (docs/STATUS.md,
    /// «Лаги»). Without the option nothing here changes anything.
    ///   shadows    no torch casts shadows
    ///   torches    the torches' lights are off (their flames still show)
    ///   grade      no full-screen grade (GrimGrade)
    ///   rig        KayKit bodies instead of the realistic models (RigBody)
    ///   offscreen  skinned models are not skinned while off screen
    ///   vsync      no vsync and no frame rate cap
    ///   hitstop    no hit-stop
    /// And <c>-phazelessProbeSilentSound</c>: every sound is made and played as with the volume up,
    /// but the listener's volume is 0 (an automatic run stays silent and still pays for its sound).
    /// And <c>-phazelessProbeProfile dir</c> (a development build only): the profiler records
    /// <see cref="ProbeRecorder.Seconds"/> s into dir/spike_N.raw from every frame over 40 ms that
    /// ran 3 or more physics steps (at most 4 of them), and into dir/fight.raw from the first
    /// second of a fight after 30 s of play (allocations and time of an ordinary fight).
    /// </summary>
    public static class LookProbe
    {
        public const string Option = "-phazelessProbeOff";
        public const string SilentSoundOption = "-phazelessProbeSilentSound";

        /// <summary>Sounds are made and played, nothing is heard (see <see cref="SilentSoundOption"/>).</summary>
        public static bool SilentSound => System.Array.IndexOf(System.Environment.GetCommandLineArgs(), SilentSoundOption) >= 0;
        static string[] s_off;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_off = null;

        static string[] OffList
        {
            get
            {
                if (s_off != null) return s_off;
                s_off = new string[0];
                var args = System.Environment.GetCommandLineArgs();
                int i = System.Array.IndexOf(args, Option);
                if (i >= 0 && i + 1 < args.Length) s_off = args[i + 1].ToLowerInvariant().Split(',');
                return s_off;
            }
        }

        /// <summary>Whether <paramref name="part"/> was switched off for a measurement.</summary>
        public static bool Off(string part) => System.Array.IndexOf(OffList, part) >= 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Apply()
        {
            if (OffList.Length == 0) return;
            Debug.Log("[PhazelessProbe] off: " + string.Join(",", OffList));
            if (Off("rig")) RigBody.Off = true;
            if (Off("hitstop")) Phazeless.Feedback.HitStop.Off = true;
            if (Off("vsync")) { QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1; }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Recorder()
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, ProbeRecorder.Option);
            if (i < 0 || i + 1 >= args.Length || !Debug.isDebugBuild) return;
            var go = new GameObject("Phazeless Probe Recorder") { hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave };
            Object.DontDestroyOnLoad(go);
            go.AddComponent<ProbeRecorder>().Dir = args[i + 1];
        }
    }

    /// <summary>Records the profiler around frame spikes and once in an ordinary fight (see <see cref="LookProbe"/>).</summary>
    [DefaultExecutionOrder(-29000)]
    public sealed class ProbeRecorder : MonoBehaviour
    {
        public const string Option = "-phazelessProbeProfile";
        public const float Seconds = 4f;
        public string Dir;
        float _until = -1f, _playedFor;
        int _spikes;
        bool _fightDone;

        void Update()
        {
            float now = Time.realtimeSinceStartup;
            if (_until >= 0f)
            {
                if (now < _until) return;
                UnityEngine.Profiling.Profiler.enabled = false;
                UnityEngine.Profiling.Profiler.logFile = "";
                _until = -1f;
                Debug.Log("[PhazelessProbe] profiler stopped");
                return;
            }
            float dt = Phazeless.Core.FrameMeter.LastSeconds;
            _playedFor += dt;
            if (_playedFor < 10f) return; // (not the loading)
            if (dt > 0.04f && Phazeless.Core.FrameMeter.LastSteps >= 3 && _spikes < 4) Begin("spike_" + (++_spikes));
            else if (!_fightDone && _playedFor > 30f && Time.timeScale == 1f && Phazeless.Combat.CharacterRegistry.All.Count > 3 && IsFight()) { _fightDone = true; Begin("fight"); }
        }

        static bool IsFight()
        {
            // An awake enemy within 6 m of a player.
            var all = Phazeless.Combat.CharacterRegistry.All;
            for (int a = 0; a < all.Count; a++)
            {
                var p = all[a];
                if (p == null || p.IsDead || p.Ragdoll == null || p.GetComponent<Phazeless.Character.PlayerController>() == null) continue;
                for (int b = 0; b < all.Count; b++)
                {
                    var e = all[b];
                    if (e == null || e == p || e.IsDead || e.Ragdoll == null || e.GetComponent<Phazeless.Character.PlayerController>() != null) continue;
                    if ((e.Ragdoll.Pelvis.position - p.Ragdoll.Pelvis.position).sqrMagnitude < 36f) return true;
                }
            }
            return false;
        }

        void Begin(string name)
        {
            System.IO.Directory.CreateDirectory(Dir);
            UnityEngine.Profiling.Profiler.logFile = System.IO.Path.Combine(Dir, name + ".raw");
            UnityEngine.Profiling.Profiler.enableBinaryLog = true;
            UnityEngine.Profiling.Profiler.maxUsedMemory = 256 * 1024 * 1024;
            UnityEngine.Profiling.Profiler.enabled = true;
            _until = Time.realtimeSinceStartup + Seconds;
            Debug.Log("[PhazelessProbe] profiler recording " + name);
        }
    }
}
