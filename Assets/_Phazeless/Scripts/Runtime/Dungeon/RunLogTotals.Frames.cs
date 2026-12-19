using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Phazeless.Dungeon
{
    // Frame times of a run, per floor, for the summary (RunLog.Frames.cs counts them).
    public sealed partial class RunLogTotals
    {
        /// <summary>Every frame of a floor outside the menus, real time.</summary>
        public sealed class FrameTally
        {
            /// <summary>Quarter-millisecond buckets up to 250 ms; the last one holds everything longer.</summary>
            public const float Bucket = 0.00025f;
            readonly int[] _hist = new int[1001];
            public int Count, Over25, Over50, HitStops, Missed;
            public float Seconds, Worst, HitStopSeconds;
            /// <summary>The longest frame of the floor's first second (it is built and shown then: RunLog.LoadingSeconds), kept apart.</summary>
            public float LoadingWorst;

            public void AddLoading(float dt) { if (dt > LoadingWorst) LoadingWorst = dt; }

            public void Add(float dt, bool hitStop, int newHitStops, bool missed = false)
            {
                Count++;
                if (missed) Missed++;
                Seconds += dt;
                if (dt > Worst) Worst = dt;
                if (dt > 0.025f) Over25++;
                if (dt > 0.05f) Over50++;
                if (hitStop) HitStopSeconds += dt;
                HitStops += newHitStops;
                int b = (int)(dt / Bucket);
                _hist[b < 0 ? 0 : b >= _hist.Length ? _hist.Length - 1 : b]++;
            }

            public float Fps => Seconds > 0f ? Count / Seconds : 0f;

            /// <summary>The frame time (seconds) that the longest 1 % of frames reach or pass (top of its bucket).</summary>
            public float WorstPercent
            {
                get
                {
                    if (Count == 0) return 0f;
                    int want = System.Math.Max(1, (int)System.Math.Ceiling(Count * 0.01)), seen = 0;
                    for (int i = _hist.Length - 1; i >= 0; i--)
                    {
                        seen += _hist[i];
                        if (seen >= want) return i == _hist.Length - 1 ? Worst : (i + 1) * Bucket;
                    }
                    return 0f;
                }
            }
        }

        /// <summary>Per floor number (0: before the first floor).</summary>
        public readonly SortedDictionary<int, FrameTally> FramesPerFloor = new SortedDictionary<int, FrameTally>();

        public FrameTally Frames(int floor)
        {
            if (!FramesPerFloor.TryGetValue(floor, out var t)) FramesPerFloor[floor] = t = new FrameTally();
            return t;
        }

        void FramesText(StringBuilder sb)
        {
            if (FramesPerFloor.Count == 0) return;
            sb.Append("\nКадры (вне меню, по часам): этаж | в среднем к/с | худший 1 % кадров, мс | самый долгий, мс | пропустили обновление экрана | дольше 25 мс | дольше 50 мс | стоп-кадров (секунд) | первая секунда этажа: самый долгий кадр, мс\n");
            foreach (var pair in FramesPerFloor)
            {
                var f = pair.Value;
                sb.Append("  ").Append(pair.Key.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(N(f.Fps)).Append(" | ").Append(N(1000f * f.WorstPercent, 1))
                  .Append(" | ").Append(N(1000f * f.Worst, 1)).Append(" | ").Append(f.Missed.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(f.Over25.ToString(CultureInfo.InvariantCulture))
                  .Append(" | ").Append(f.Over50.ToString(CultureInfo.InvariantCulture)).Append(" | ").Append(f.HitStops.ToString(CultureInfo.InvariantCulture))
                  .Append(" (").Append(N(f.HitStopSeconds, 1)).Append(") | ").Append(N(1000f * f.LoadingWorst, 1)).Append('\n');
            }
        }
    }
}
