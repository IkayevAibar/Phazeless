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
            public int WorstSteps = -1, Over25, Over50, HitStops;
            public float HitStopSeconds;
            public int Gc;
            public float[] Sorted = new float[1024];

            public void Clear()
            {
                Times.Clear();
                Sum = Worst = HitStopSeconds = 0f;
                WorstSteps = -1;
                Over25 = Over50 = HitStops = Gc = 0;
            }
        }

        readonly FrameWindow _frames = new FrameWindow();
        int _lastGcCount = -1, _lastHitStops = -1, _frameRead = -1;

        void FramesOpen()
        {
            _frames.Clear();
            _lastGcCount = GC.CollectionCount(0);
            _lastHitStops = HitStop.Count;
            _frameRead = Time.frameCount;
            FrameMeter.Ensure();
            var l = Line("display");
            var rate = Screen.currentResolution.refreshRateRatio;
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
            w.Gc += gc;
            w.HitStops += newStops;
            if (HitStop.Holding) w.HitStopSeconds += dt;

            if (menu) return;
            Totals.Frames(Totals.Current != null ? Totals.Current.Number : 0).Add(dt, HitStop.Holding, newStops);
            if (dt > HitchSeconds)
            {
                Line("hitch").Num("ms", dt * 1000f, 1).Int("steps", steps).Int("gc", gc).Bool("hitstop", HitStop.Holding).Str("mode", CombatNow() ? "combat" : "walk");
                Write();
            }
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
                 .Int("over25", w.Over25).Int("over50", w.Over50);
            }
            l.Int("gc", w.Gc).Int("hitstops", w.HitStops).Num("hitstop_s", w.HitStopSeconds, 3).EndObj();
            w.Clear();
        }
    }
}
