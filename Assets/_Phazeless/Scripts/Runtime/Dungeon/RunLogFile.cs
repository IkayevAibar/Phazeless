using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Where the run logs go and whether there are any (<see cref="RunLog"/>):
    ///  - <c>-phazelessNoRunLog</c>: none;
    ///  - <c>-phazelessRunLogDir dir</c>: into that folder;
    ///  - otherwise <c>Application.persistentDataPath/runs</c>, but never in batch mode (tests, the
    ///    smoke test, measurements): there only with a folder given, so that they leave nothing behind.
    /// Tests that read no command line set <see cref="DirectoryForTests"/>.
    /// </summary>
    public static class RunLogSettings
    {
        public const string OffOption = "-phazelessNoRunLog";
        public const string DirOption = "-phazelessRunLogDir";
        /// <summary>The newest so many runs are kept (a run is its .jsonl and its .txt); older files of our own name go.</summary>
        public const int KeepRuns = 50;
        public const string FolderName = "runs";

        /// <summary>Set by tests: the folder to write to (null: as the command line says). Reset when play mode begins.</summary>
        public static string DirectoryForTests;
        /// <summary>Set by tests: no log at all, whatever else says.</summary>
        public static bool OffForTests;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            DirectoryForTests = null;
            OffForTests = false;
            _read = false;
        }

        static bool _read, _off;
        static string _dir;

        static void Read()
        {
            if (_read) return;
            _read = true;
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], OffOption, StringComparison.OrdinalIgnoreCase)) _off = true;
                else if (string.Equals(args[i], DirOption, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) _dir = args[++i];
            }
        }

        /// <summary>The folder for this game's run logs, or null for none.</summary>
        public static string Folder
        {
            get
            {
                if (OffForTests) return null;
                if (!string.IsNullOrEmpty(DirectoryForTests)) return DirectoryForTests;
                Read();
                if (_off) return null;
                if (!string.IsNullOrEmpty(_dir)) return _dir;
                if (Application.isBatchMode) return null;
                return Path.Combine(Application.persistentDataPath, FolderName);
            }
        }

        /// <summary>Our own file names, and nothing else: <c>2026-12-18_00-16-21_seed754186[_host|_client][_2].jsonl|txt</c>.</summary>
        public static readonly Regex OwnName = new Regex(@"^(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}_seed-?\d+(?:_(?:host|client))?(?:_\d+)?)\.(?:jsonl|txt)$", RegexOptions.CultureInvariant);

        /// <summary>The name (without extension) of a run's files begun at this time.</summary>
        public static string Stem(DateTime at, int seed, string role)
        {
            var s = at.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + "_seed" + seed.ToString(CultureInfo.InvariantCulture);
            return role == "host" || role == "client" ? s + "_" + role : s;
        }

        /// <summary>
        /// Deletes the files of our own name in <paramref name="folder"/> beyond the newest
        /// <paramref name="keep"/> runs (the names sort by time). Anything else there is left alone.
        /// Returns how many files went.
        /// </summary>
        public static int Prune(string folder, int keep = KeepRuns)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return 0;
            var byStem = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var path in Directory.GetFiles(folder))
            {
                var m = OwnName.Match(Path.GetFileName(path));
                if (!m.Success) continue;
                var stem = m.Groups[1].Value;
                if (!byStem.TryGetValue(stem, out var list)) byStem[stem] = list = new List<string>();
                list.Add(path);
            }
            int extra = byStem.Count - Mathf.Max(0, keep), gone = 0;
            foreach (var pair in byStem)
            {
                if (extra-- <= 0) break;
                foreach (var path in pair.Value)
                {
                    try { File.Delete(path); gone++; }
                    catch (Exception) { /* in use, read-only: it stays */ }
                }
            }
            return gone;
        }
    }

    /// <summary>
    /// One JSON object on one line, built into a reused buffer: numbers always with a point
    /// (whatever the machine's language), strings escaped. Objects and arrays may nest.
    /// </summary>
    public sealed class JsonLine
    {
        readonly StringBuilder _sb = new StringBuilder(512);
        readonly bool[] _first = new bool[16];
        int _depth;

        public JsonLine Begin()
        {
            _sb.Length = 0;
            _sb.Append('{');
            _depth = 0;
            _first[0] = true;
            return this;
        }

        /// <summary>The line, closed (call once all nested objects and arrays are ended).</summary>
        public string End()
        {
            _sb.Append('}');
            return _sb.ToString();
        }

        public void AppendTo(TextWriter w)
        {
            _sb.Append('}').Append('\n');
            w.Write(_sb); // (no string made: the chunks go into the writer's buffer)
        }

        void Comma()
        {
            if (_first[_depth]) _first[_depth] = false;
            else _sb.Append(',');
        }

        void Key(string key)
        {
            Comma();
            if (key == null) return; // an element of an array
            _sb.Append('"').Append(key).Append("\":");
        }

        public JsonLine Str(string key, string value)
        {
            Key(key);
            if (value == null) { _sb.Append("null"); return this; }
            _sb.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    default:
                        if (c < ' ') _sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else _sb.Append(c);
                        break;
                }
            }
            _sb.Append('"');
            return this;
        }

        /// <summary>A number with at most <paramref name="decimals"/> decimals; NaN and infinities are null.</summary>
        public JsonLine Num(string key, float value, int decimals = 2)
        {
            Key(key);
            if (float.IsNaN(value) || float.IsInfinity(value)) { _sb.Append("null"); return this; }
            double r = Math.Round(value, decimals);
            if (r == 0) r = 0; // no "-0"
            _sb.Append(r.ToString("0.####", CultureInfo.InvariantCulture));
            return this;
        }

        public JsonLine Int(string key, long value)
        {
            Key(key);
            _sb.Append(value.ToString(CultureInfo.InvariantCulture));
            return this;
        }

        public JsonLine Bool(string key, bool value)
        {
            Key(key);
            _sb.Append(value ? "true" : "false");
            return this;
        }

        public JsonLine Null(string key)
        {
            Key(key);
            _sb.Append("null");
            return this;
        }

        public JsonLine Vec(string key, Vector3 v)
        {
            Arr(key);
            Num(null, v.x).Num(null, v.y).Num(null, v.z);
            return EndArr();
        }

        public JsonLine Obj(string key)
        {
            Key(key);
            _sb.Append('{');
            _first[++_depth] = true;
            return this;
        }

        public JsonLine EndObj()
        {
            _sb.Append('}');
            _depth--;
            return this;
        }

        public JsonLine Arr(string key)
        {
            Key(key);
            _sb.Append('[');
            _first[++_depth] = true;
            return this;
        }

        public JsonLine EndArr()
        {
            _sb.Append(']');
            _depth--;
            return this;
        }
    }

    /// <summary>
    /// The files of one run: the events (.jsonl) written as they come, through a buffer that is
    /// flushed every couple of seconds and at every death (a crash loses little), and the summary
    /// (.txt) at the end. It never throws into the game: the first failure is logged once and
    /// everything after it does nothing.
    /// </summary>
    public sealed class RunLogFile : IDisposable
    {
        public string Folder { get; }
        public string Path { get; }
        public string SummaryPath { get; }
        public bool Failed { get; private set; }
        public int Lines { get; private set; }

        StreamWriter _writer;
        static bool s_toldOfFailure;

        RunLogFile(string folder, string path)
        {
            Folder = folder;
            Path = path;
            SummaryPath = System.IO.Path.ChangeExtension(path, ".txt");
        }

        /// <summary>A new run's file, or null if there is to be none or it cannot be made.</summary>
        public static RunLogFile Open(DateTime at, int seed, string role)
        {
            var folder = RunLogSettings.Folder;
            if (string.IsNullOrEmpty(folder)) return null;
            try
            {
                Directory.CreateDirectory(folder);
                RunLogSettings.Prune(folder, RunLogSettings.KeepRuns - 1);
                var stem = RunLogSettings.Stem(at, seed, role);
                var path = System.IO.Path.Combine(folder, stem + ".jsonl");
                for (int k = 2; File.Exists(path) && k < 100; k++) path = System.IO.Path.Combine(folder, stem + "_" + k.ToString(CultureInfo.InvariantCulture) + ".jsonl");
                var file = new RunLogFile(folder, path);
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1 << 16);
                file._writer = new StreamWriter(stream, new UTF8Encoding(false), 1 << 16) { AutoFlush = false, NewLine = "\n" };
                return file;
            }
            catch (Exception e)
            {
                TellOfFailure(e);
                return null;
            }
        }

        static void TellOfFailure(Exception e)
        {
            if (s_toldOfFailure) return;
            s_toldOfFailure = true;
            Debug.LogWarning("[PhazelessRunLog] the run log cannot be written, it is off: " + e.GetType().Name + ": " + e.Message);
        }

        public void Write(JsonLine line)
        {
            if (Failed || _writer == null) return;
            try
            {
                line.AppendTo(_writer);
                Lines++;
            }
            catch (Exception e) { Fail(e); }
        }

        public void Flush()
        {
            if (Failed || _writer == null) return;
            try { _writer.Flush(); }
            catch (Exception e) { Fail(e); }
        }

        public void WriteSummary(string text)
        {
            if (Failed) return;
            try { File.WriteAllText(SummaryPath, text, new UTF8Encoding(false)); }
            catch (Exception e) { Fail(e); }
        }

        void Fail(Exception e)
        {
            Failed = true;
            TellOfFailure(e);
            try { _writer?.Dispose(); } catch (Exception) { }
            _writer = null;
        }

        public void Dispose()
        {
            if (_writer == null) return;
            try { _writer.Flush(); _writer.Dispose(); }
            catch (Exception e) { if (!Failed) Fail(e); }
            _writer = null;
        }
    }
}
