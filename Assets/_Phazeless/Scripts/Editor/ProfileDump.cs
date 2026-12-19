using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Reads a profiler capture of the built game (started with -profiler-enable -profiler-log-file x.raw)
    /// and writes where the time and the managed allocations went, per marker, averaged over its frames:
    /// -executeMethod Phazeless.EditorTools.ProfileDump.FromCommandLine -phazelessProfile x.raw -phazelessProfileOut out.txt
    /// For measuring only (docs/STATUS.md, «Лаги»).
    /// </summary>
    public static class ProfileDump
    {
        public static void FromCommandLine()
        {
            var args = System.Environment.GetCommandLineArgs();
            string Arg(string name) { int i = System.Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            var input = Arg("-phazelessProfile");
            var output = Arg("-phazelessProfileOut") ?? input + ".txt";
            File.WriteAllText(output, Dump(input));
            EditorApplication.Exit(0);
        }

        sealed class Acc { public double SelfMs, TotalMs, Gc; public long Calls; }

        public static string Dump(string path)
        {
            var sb = new StringBuilder();
            if (!ProfilerDriver.LoadProfile(path, false)) return "could not load " + path;
            int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
            var byName = new Dictionary<string, Acc>();
            var byPath = new Dictionary<string, Acc>();
            int frames = 0;
            double frameMs = 0;
            var slow = new StringBuilder();
            for (int f = first; f <= last; f++)
            {
                using (var view = ProfilerDriver.GetHierarchyFrameDataView(f, 0, HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName, HierarchyFrameDataView.columnGcMemory, false))
                {
                    if (view == null || !view.valid) continue;
                    frames++;
                    frameMs += view.frameTimeMs;
                    if (view.frameTimeMs > 20f) Slow(view, f, slow);
                    var stack = new List<(int id, string path)> { (view.GetRootItemID(), "") };
                    var children = new List<int>();
                    while (stack.Count > 0)
                    {
                        var (id, parentPath) = stack[stack.Count - 1];
                        stack.RemoveAt(stack.Count - 1);
                        view.GetItemChildren(id, children);
                        foreach (var c in children)
                        {
                            string name = view.GetItemName(c);
                            string p = parentPath.Length == 0 ? name : parentPath + " > " + name;
                            float self = view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnSelfTime);
                            float total = view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnTotalTime);
                            float gc = view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnGcMemory);
                            long calls = (long)view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnCalls);
                            Add(byName, name, self, total, gc, calls);
                            if (name == "GC.Alloc") Add(byPath, parentPath, 0, 0, gc, calls);
                            stack.Add((c, p));
                        }
                    }
                }
            }
            sb.AppendFormat(CultureInfo.InvariantCulture, "frames {0} ({1}..{2}), main thread frame {3:F3} ms on average\n", frames, first, last, frames > 0 ? frameMs / frames : 0);
            sb.Append("\n== frames over 20 ms: what took the time\n").Append(slow);
            sb.AppendLine("\n== self time per frame (ms), top 50");
            foreach (var kv in byName.OrderByDescending(k => k.Value.SelfMs).Take(50))
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0,9:F4} self {1,9:F4} total {2,8:F1} calls  {3}\n", kv.Value.SelfMs / frames, kv.Value.TotalMs / frames, (double)kv.Value.Calls / frames, kv.Key);
            sb.AppendLine("\n== managed allocations per frame (bytes) by where they were made, top 60");
            foreach (var kv in byPath.OrderByDescending(k => k.Value.Gc).Take(60))
                sb.AppendFormat(CultureInfo.InvariantCulture, "{0,10:F0} B {1,7:F1} allocs  {2}\n", kv.Value.Gc / frames, (double)kv.Value.Calls / frames, kv.Key);
            return sb.ToString();
        }

        /// <summary>A long frame's items over 2 ms, as a tree (time total, calls).</summary>
        static void Slow(HierarchyFrameDataView view, int frame, StringBuilder sb)
        {
            sb.AppendFormat(CultureInfo.InvariantCulture, "frame {0}: {1:F1} ms\n", frame, view.frameTimeMs);
            var children = new List<int>();
            void Walk(int id, int depth)
            {
                var kids = new List<int>();
                view.GetItemChildren(id, kids);
                foreach (var c in kids.OrderByDescending(k => view.GetItemColumnDataAsFloat(k, HierarchyFrameDataView.columnTotalTime)))
                {
                    float total = view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnTotalTime);
                    if (total < 2f || depth > 9) continue;
                    sb.Append(' ', 2 + depth * 2).AppendFormat(CultureInfo.InvariantCulture, "{0:F1} ms x{1} {2}\n", total,
                        view.GetItemColumnDataAsFloat(c, HierarchyFrameDataView.columnCalls), view.GetItemName(c));
                    Walk(c, depth + 1);
                }
            }
            Walk(view.GetRootItemID(), 0);
        }

        static void Add(Dictionary<string, Acc> d, string key, float self, float total, float gc, long calls)
        {
            if (!d.TryGetValue(key, out var a)) d[key] = a = new Acc();
            a.SelfMs += self; a.TotalMs += total; a.Gc += gc; a.Calls += calls;
        }
    }
}
