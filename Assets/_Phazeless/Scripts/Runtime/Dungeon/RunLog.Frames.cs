using System;
using System.Collections.Generic;
using Phazeless.Core;
using Phazeless.Feedback;
using UnityEngine;

namespace Phazeless.Dungeon
{
    // Frame times in the run log: a "frame" object in every "sample" line (the frames since the
    // previous sample), a "display" line once at the start (vsync, target frame rate, refresh rate),
    // a "hitch" line for every frame over HitchSeconds outside the menus, and the per-floor line of
    // the summary (RunLogTotals.Frames). Real time throughout: a hit-stop slows the game, not the frames.
    public sealed partial class RunLog
    {
        /// <summary>A frame longer than this (real seconds, outside the menus) gets a "hitch" line of its own.</summary>
        public const float HitchSeconds = 0.05f;

        static RunLog()
        {
            OwnEvents.Add("display");
            OwnEvents.Add("hitch");
        }

        sealed class FrameWindow
        {
            public readonly List<float> Times = new List<float>(1024);
            public float Sum, Worst;
            public int WorstSteps = -1, Over25, Over50, HitStops, Missed;
            public float HitStopSeconds;
            public int Gc;
            public double Cpu, Render, Gpu, Alloc;
            public int CpuN, RenderN, GpuN, AllocN;
            public float[] Sorted = new float[1024];

            public void Clear()
            {
                Times.Clear();
                Sum = Worst = HitStopSeconds = 0f;
                WorstSteps = -1;
                Over25 = Over50 = HitStops = Gc = Missed = 0;
                Cpu = Render = Gpu = Alloc = 0;
                CpuN = RenderN = GpuN = AllocN = 0;
            }
        }

        readonly FrameWindow _frames = new FrameWindow();
        int _lastGcCount = -1, _lastHitStops = -1, _frameRead = -1;
        /// <summary>A frame longer than this missed at least one refresh of the screen (1.5 of its periods).</summary>
        float _missedOver = 1.5f / 60f;
        /// <summary>The floor whose frames are counted, and until when (real time) its frames are its loading.</summary>
        int _framesFloor = -1;
        float _loadingUntil;
        /// <summary>Real seconds after a floor begins whose frames count as its loading, not its play.</summary>
        public const float LoadingSeconds = 1f;
        /// <summary>At most this many "hitch" lines a second (a slow machine would write one every frame).</summary>
        public const int HitchesPerSecond = 4;
        int _hitchesThisSecond;
        float _hitchSecond;

        void FramesOpen()
        {
            _frames.Clear();
            _lastGcCount = GC.CollectionCount(0);
            _lastHitStops = HitStop.Count;
            _frameRead = Time.frameCount;
            _framesFloor = -1;
            _hitchesThisSecond = 0;
            FrameMeter.Ensure();
            var l = Line("display");
            var rate = Screen.currentResolution.refreshRateRatio;
            _missedOver = 1.5f / (rate.value > 1.0 ? (float)rate.value : 60f);
            l.Int("vsync", QualitySettings.vSyncCount).Int("target_fps", Application.targetFrameRate).Num("refresh_hz", (float)rate.value, 1)
             .Str("quality", QualitySettings.names.Length > QualitySettings.GetQualityLevel() ? QualitySettings.names[QualitySettings.GetQualityLevel()] : null)
             .Num("fixed_dt", Time.fixedDeltaTime, 4).Int("w", Screen.width).Int("h", Screen.height).Str("mode", Screen.fullScreenMode.ToString())
             .Str("gpu", SystemInfo.graphicsDeviceName).Str("api", SystemInfo.graphicsDeviceType.ToString());
            Write();
        }

        /// <summary>Once a frame while the run is open: this frame's time into the window and the floor's tally.</summary>
        void FramesTick(bool menu)
        {
            if (_frameRead == Time.frameCount) return; // (the frame the run opened in, or a second call)
            _frameRead = Time.frameCount;
            bool fromMeter = FrameMeter.LastFrame == Time.frameCount;
            float dt = fromMeter ? FrameMeter.LastSeconds : Time.unscaledDeltaTime;
            int steps = fromMeter ? FrameMeter.LastSteps : -1;
            int gcNow = GC.CollectionCount(0);
            int gc = _lastGcCount >= 0 ? gcNow - _lastGcCount : 0;
            _lastGcCount = gcNow;
            int hs = HitStop.Count;
            int newStops = _lastHitStops >= 0 ? Math.Max(0, hs - _lastHitStops) : 0;
            _lastHitStops = hs;

            var w = _frames;
            w.Times.Add(dt);
            w.Sum += dt;
            if (dt > w.Worst) { w.Worst = dt; w.WorstSteps = steps; }
            if (dt > 0.025f) w.Over25++;
            if (dt > 0.05f) w.Over50++;
            if (dt > _missedOver) w.Missed++;
            w.Gc += gc;
            w.HitStops += newStops;
            if (HitStop.Holding) w.HitStopSeconds += dt;
            if (fromMeter)
            {
                if (!float.IsNaN(FrameMeter.LastCpuMs)) { w.Cpu += FrameMeter.LastCpuMs; w.CpuN++; }
                if (!float.IsNaN(FrameMeter.LastRenderMs)) { w.Render += FrameMeter.LastRenderMs; w.RenderN++; }
                if (!float.IsNaN(FrameMeter.LastGpuMs)) { w.Gpu += FrameMeter.LastGpuMs; w.GpuN++; }
                if (FrameMeter.LastAllocBytes >= 0) { w.Alloc += FrameMeter.LastAllocBytes; w.AllocN++; }
            }

            if (menu) return;
            int floor = Totals.Current != null ? Totals.Current.Number : 0;
            if (floor != _framesFloor) { _framesFloor = floor; _loadingUntil = Time.realtimeSinceStartup + LoadingSeconds; }
            bool loading = Time.realtimeSinceStartup < _loadingUntil;
            var tally = Totals.Frames(floor);
            if (loading) tally.AddLoading(dt);
            else tally.Add(dt, HitStop.Holding, newStops, dt > _missedOver);
            if (dt > HitchSeconds && TakeHitchLine())
            {
                Line("hitch").Num("ms", dt * 1000f, 1).Bool("loading", loading).Int("steps", steps).Int("gc", gc).Bool("hitstop", HitStop.Holding).Str("mode", CombatNow() ? "combat" : "walk");
                Write();
            }
        }

        bool TakeHitchLine()
        {
            float now = Time.realtimeSinceStartup;
            if (now - _hitchSecond >= 1f) { _hitchSecond = now; _hitchesThisSecond = 0; }
            return _hitchesThisSecond++ < HitchesPerSecond;
        }

        /// <summary>The "frame" object of a sample: the frames since the previous sample, then a new window.</summary>
        void FramesSample(JsonLine l)
        {
            var w = _frames;
            int n = w.Times.Count;
            l.Obj("frame").Int("n", n);
            if (n > 0)
            {
                if (w.Sorted.Length < n) w.Sorted = new float[Mathf.NextPowerOfTwo(n)];
                w.Times.CopyTo(w.Sorted);
                Array.Sort(w.Sorted, 0, n);
                float p99 = w.Sorted[Mathf.Clamp(Mathf.CeilToInt(0.99f * n) - 1, 0, n - 1)];
                l.Num("avg_ms", 1000f * w.Sum / n, 2).Num("p99_ms", 1000f * p99, 2).Num("worst_ms", 1000f * w.Worst, 2).Int("worst_steps", w.WorstSteps)
                 .Int("missed", w.Missed).Int("over25", w.Over25).Int("over50", w.Over50);
                // Where the time goes (averages over the frames that tell; missing where the platform does not).
                if (w.CpuN > 0) l.Num("cpu_ms", (float)(w.Cpu / w.CpuN), 2);
                if (w.RenderN > 0) l.Num("render_ms", (float)(w.Render / w.RenderN), 2);
                if (w.GpuN > 0) l.Num("gpu_ms", (float)(w.Gpu / w.GpuN), 2);
                if (w.AllocN > 0) l.Num("alloc_kb", (float)(w.Alloc / w.AllocN / 1024.0), 2);
            }
            l.Int("gc", w.Gc).Int("hitstops", w.HitStops).Num("hitstop_s", w.HitStopSeconds, 3).EndObj();
            w.Clear();
        }
    }
}
