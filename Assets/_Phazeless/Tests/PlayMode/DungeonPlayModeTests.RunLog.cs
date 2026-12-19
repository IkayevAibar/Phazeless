using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The run's statistics file (RunLog): one JSON line per event with the run's seconds and the
    /// time of day; a summary in Russian at the end; files of our own name only are pruned; nothing
    /// is written where it should not be.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        internal static string NewLogFolder()
        {
            var dir = Path.Combine(Application.temporaryCachePath, "runlog-test-" + System.Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        internal static void DeleteFolder(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { }
        }

        /// <summary>The lines of a run's file, also while the game still writes it (as anybody may read it).</summary>
        internal static string[] LinesOf(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd().Split('\n').Where(l => l.Length > 0).ToArray();
        }

        internal static IEnumerable<string> Events(string[] lines, string ev) => lines.Where(l => l.Contains("\"ev\":\"" + ev + "\""));

        /// <summary>A number of a line (the first field of that name).</summary>
        internal static float Field(string line, string name)
        {
            var m = Regex.Match(line, "\"" + name + "\":(-?[0-9.]+)");
            Assert.IsTrue(m.Success, $"no {name} in {line}");
            return float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        internal static string Text(string line, string name)
        {
            var m = Regex.Match(line, "\"" + name + "\":(\"([^\"]*)\"|null)");
            return m.Success && m.Groups[2].Success ? m.Groups[2].Value : null;
        }

        /// <summary>Every line: JSON of our shape, the run's seconds never going back, the time of day to the millisecond.</summary>
        internal static void AssertWellFormed(string[] lines)
        {
            float last = -1f;
            foreach (var l in lines)
            {
                StringAssert.StartsWith("{\"t\":", l);
                StringAssert.EndsWith("}", l);
                Assert.IsTrue(Regex.IsMatch(l, "\"wall\":\"[0-9]{2}:[0-9]{2}:[0-9]{2}\\.[0-9]{3}\""), "wall clock: " + l);
                Assert.AreEqual(l.Count(c => c == '{'), l.Count(c => c == '}'), "braces: " + l);
                float t = Field(l, "t");
                Assert.That(t, Is.GreaterThanOrEqualTo(last - 1e-4f), "time went back at " + l);
                last = t;
            }
            Assert.IsFalse(lines.Any(l => l.Contains(System.Environment.UserName) && System.Environment.UserName.Length > 2), "the user's name is in the file");
        }

        /// <summary>
        /// The blows on a player took from its pools what the lines say (as the summarize script
        /// checks), and the run's last line agrees with the sum of the events.
        /// </summary>
        internal static void AssertAddsUp(string[] lines)
        {
            var end = Events(lines, "run_end").Single();
            float taken = 0f, dealt = 0f;
            var pools = new Dictionary<string, (float W, float D)>();
            int checkedBlows = 0;
            foreach (var l in lines)
            {
                string ev = Text(l, "ev");
                if (ev == "body") pools[Text(l, "who")] = (Field(l, "hp"), Field(l, "hp"));
                else if (ev == "heal" || ev == "raised") pools.Remove(Text(l, "who"));
                else if (ev == "sample")
                {
                    foreach (Match m in Regex.Matches(l, "\"id\":\"(P[0-9])\"[^}]*?\"wounds\":(-?[0-9.]+),\"daze\":(-?[0-9.]+)"))
                        pools[m.Groups[1].Value] = (float.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), float.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
                }
                else if (ev == "hit")
                {
                    float final = Field(l, "final"), lost = Field(l, "lost");
                    if (Text(l, "to_kind") == "player")
                    {
                        taken += lost;
                        var to = Text(l, "to");
                        var hp = Regex.Match(l, "\"hp\":\\{\"wounds\":(-?[0-9.]+),\"daze\":(-?[0-9.]+)");
                        float w = float.Parse(hp.Groups[1].Value, CultureInfo.InvariantCulture), d = float.Parse(hp.Groups[2].Value, CultureInfo.InvariantCulture);
                        if (pools.TryGetValue(to, out var before))
                        {
                            checkedBlows++;
                            Assert.AreEqual(before.W - Field(l, "wound"), w, 0.25f, "wounds of a blow do not add up: " + l);
                            Assert.AreEqual(before.D - Field(l, "daze"), d, 0.25f, "daze of a blow does not add up: " + l);
                            // (and the two pools' loss is the blow's damage, as Health counts it)
                            if (w > 0.01f && d > 0.01f) Assert.AreEqual(final, Field(l, "wound") + Field(l, "daze"), 0.05f, "a blow's damage is not its pools' loss: " + l);
                        }
                        pools[to] = (w, d);
                    }
                    else if ((Text(l, "by") ?? "").StartsWith("P")) dealt += lost;
                }
            }
            Assert.AreEqual(Field(end, "taken"), taken, 0.5f + 0.001f * taken, "the last line's damage taken is not the sum of the blows");
            Assert.AreEqual(Field(end, "dealt"), dealt, 0.5f + 0.001f * dealt, "the last line's damage dealt is not the sum of the blows");
            int kills = Events(lines, "death").Count(l => (Text(l, "killer") ?? "").StartsWith("P") && Text(l, "kind") != "player");
            Assert.AreEqual((int)Field(end, "kills"), kills, "kills");
            Assert.AreEqual((int)Field(end, "swings"), Events(lines, "swing").Count(), "swings");
            float lastT = Field(lines[lines.Length - 1], "t");
            Assert.AreEqual(Field(end, "seconds"), lastT, 0.06f, "seconds");
            Debug.Log($"[TEST] run log adds up: {lines.Length} lines, {checkedBlows} blows on players checked against their pools, taken {taken:F1}, dealt {dealt:F1}, kills {kills}");
        }

        [Test]
        public void RunLog_ALine_IsJsonWithAPoint_InAnyLanguage_AndEscapesWhatItMust()
        {
            var saved = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("ru-RU");
                var line = new JsonLine().Begin().Num("t", 1.5f).Num("big", 1234.5678f, 3).Num("nan", float.NaN).Num("neg", -0.001f).Str("s", "a \"b\"\\\n\u0001")
                    .Obj("o").Int("i", -3).Bool("b", true).EndObj().Arr("a").Num(null, 0.25f).Str(null, "x").EndArr().Vec("v", new Vector3(1f, -2.5f, 0f)).End();
                Assert.AreEqual("{\"t\":1.5,\"big\":1234.568,\"nan\":null,\"neg\":0,\"s\":\"a \\\"b\\\"\\\\\\n\\u0001\",\"o\":{\"i\":-3,\"b\":true},\"a\":[0.25,\"x\"],\"v\":[1,-2.5,0]}", line);
            }
            finally { CultureInfo.CurrentCulture = saved; }
        }

        [Test]
        public void RunLog_Pruning_KeepsTheNewestRuns_AndTouchesNothingButItsOwnNames()
        {
            var dir = NewLogFolder();
            try
            {
                var t0 = new System.DateTime(2026, 12, 1, 10, 0, 0);
                for (int i = 0; i < 55; i++)
                {
                    var stem = RunLogSettings.Stem(t0.AddMinutes(i), i % 3 == 0 ? -12 : 754186, i % 5 == 0 ? "host" : "solo");
                    File.WriteAllText(Path.Combine(dir, stem + ".jsonl"), "{}");
                    if (i % 2 == 0) File.WriteAllText(Path.Combine(dir, stem + ".txt"), "x");
                }
                var foreign = new[] { "notes.txt", "2026-12-01_09-00-00_seed1.json", "2026-12-01_09-00-00_seed1.jsonl.bak", "my run 2026-12-01_09-00-00_seed1.jsonl", "2026-12-01_09-00-00_seedX.txt" };
                foreach (var f in foreign) File.WriteAllText(Path.Combine(dir, f), "mine");
                int gone = RunLogSettings.Prune(dir, 50);
                var left = Directory.GetFiles(dir).Select(Path.GetFileName).ToList();
                foreach (var f in foreign) Assert.Contains(f, left, "a file not of our name was touched");
                var stems = left.Select(n => RunLogSettings.OwnName.Match(n)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();
                Assert.AreEqual(50, stems.Count, "runs kept");
                Assert.IsFalse(left.Any(n => n.StartsWith("2026-12-01_10-04-")), "the oldest runs stayed");
                Assert.IsTrue(left.Any(n => n.StartsWith("2026-12-01_10-54-")), "the newest run went");
                Assert.AreEqual(5 + 3, gone, "files deleted (5 runs, 3 of them with a summary)");
                StringAssert.EndsWith("_seed-12_host", RunLogSettings.Stem(t0, -12, "host"));
                Assert.AreEqual("2026-12-01_10-00-00_seed7", RunLogSettings.Stem(t0, 7, "solo"));
            }
            finally { DeleteFolder(dir); }
        }

        [Test]
        public void RunLog_Switches_KeepTheOptions_ButNoPaths()
        {
            var got = RunLog.SwitchesOf(new[] { "C:/game/Phazeless.exe", "-batchmode", "-phazelessAutopilot", "-phazelessPlayerHealth", "400", "-phazelessRunLogDir", "C:\\Users\\someone\\runs",
                                                 "-phazelessScreenshot", "/home/x/shot.png", "3", "-phazelessDungeonSeed", "-5", "-logFile", "D:/x.log" });
            Assert.AreEqual("-phazelessAutopilot -phazelessPlayerHealth 400 -phazelessRunLogDir <path> -phazelessScreenshot <path> 3 -phazelessDungeonSeed -5", string.Join(" ", got));
        }

        [UnityTest]
        public IEnumerator RunLog_Off_InBatchModeWithoutAFolder_AndWithTheSwitch()
        {
            var dir = NewLogFolder();
            try
            {
                RunLogSettings.DirectoryForTests = null;
                if (Application.isBatchMode) Assert.IsNull(RunLogSettings.Folder, "a batch run would write into the player's own folder");
                // A test's bootstrap (no command line) never writes into the player's folder, batch mode or not (the editor's test runner).
                var untold = MakeBootstrap(7, noEnemies: true);
                yield return null;
                Assert.IsNull(untold.RunLog, "a test without a folder of its own has a run log");
                Object.Destroy(untold.gameObject);
                yield return null;
                RunLogSettings.DirectoryForTests = dir;
                RunLogSettings.OffForTests = true;
                Assert.IsNull(RunLogSettings.Folder);
                var boot = MakeBootstrap(7, noEnemies: true);
                yield return Run(0.5f);
                Assert.IsNull(boot.RunLog, "a run log with the log off");
                Object.Destroy(boot.gameObject);
                yield return null;
                Assert.IsEmpty(Directory.GetFiles(dir), "something was written with the log off");
            }
            finally
            {
                RunLogSettings.OffForTests = false;
                RunLogSettings.DirectoryForTests = null;
                DeleteFolder(dir);
            }
            AssertNoErrors("run log off");
        }

        /// <summary>A run left for the menu (the scene goes) or a closed game: the last line says abandoned, and the summary is there.</summary>
        [UnityTest]
        public IEnumerator RunLog_ARunLeftInTheMiddle_IsAbandoned_WithItsSummary()
        {
            var dir = NewLogFolder();
            try
            {
                RunLogSettings.DirectoryForTests = dir;
                var boot = MakeBootstrap(7, noEnemies: true);
                yield return Run(2.2f);
                var path = boot.RunLog.FilePath;
                Assert.IsNotNull(path);
                StringAssert.Contains("_seed7.jsonl", path);
                // Written while it goes on: a crash would lose a couple of seconds at most.
                yield return Run(RunLog.FlushEvery + 0.2f);
                Assert.That(LinesOf(path).Length, Is.GreaterThanOrEqualTo(3), "nothing on disk in the middle of the run");
                Object.Destroy(boot.gameObject);
                yield return null;
                var lines = LinesOf(path);
                AssertWellFormed(lines);
                var end = Events(lines, "run_end").Single();
                Assert.AreEqual("abandoned", Text(end, "result"));
                Assert.That(Events(lines, "sample").Count(), Is.GreaterThanOrEqualTo(3), "a sample a second");
                // Frame times: every sample has its frames, and there is one "display" line.
                Assert.That(Events(lines, "sample").Skip(1).All(l => l.Contains("\"frame\":{\"n\":") && l.Contains("\"p99_ms\":")), "a sample without its frame times");
                Assert.AreEqual(1, Events(lines, "display").Count(), "one display line");
                var summary = File.ReadAllText(Path.ChangeExtension(path, ".txt"));
                StringAssert.Contains("Кадры (вне меню", summary);
                Debug.Log("[TEST] abandoned summary:\n" + summary);
                StringAssert.Contains("Итог: брошен", summary);
                StringAssert.Contains("зерно 7", summary);
            }
            finally
            {
                RunLogSettings.DirectoryForTests = null;
                DeleteFolder(dir);
            }
            AssertNoErrors("run log abandoned");
        }

        /// <summary>
        /// A run alone, fought by the autopilot and lost: every kind of event is there, the
        /// numbers of the last line are the sums of the events, the blows on the player are what
        /// its health lost, and the end screen knows the file.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator RunLog_ASoloRun_WritesItsEvents_TheyAddUp_AndTheSummarySaysTheSame()
        {
            var dir = NewLogFolder();
            try
            {
                RunLogSettings.DirectoryForTests = dir;
                var boot = MakeBootstrap(7, noEnemies: false);
                boot.PlayerHealth = 400f;
                boot.Rules.LoseDelay = 0.5f;
                yield return Run(0.3f);
                boot.Run.NextFloor(); // its player is made anew with the health above
                yield return null;
                boot.Player.GetComponent<PlayerController>().ApplyLocally = false;
                var pilot = boot.Player.AddComponent<DungeonAutopilot>();
                pilot.Run = boot.Run;
                pilot.Rewards = boot.Rewards;
                // (The player's body is made anew on every floor: always the present one.)
                System.Func<Health> me = () => boot.Player != null ? boot.Player.GetComponent<Health>() : null;
                yield return RunUntil(() => me() == null || boot.Rules.Record.TotalKills >= 2 && me().Current < me().MaxHealth - 5f || me().IsDead, 150f);
                yield return RunUntil(() => me() != null, 2f);
                Debug.Log($"[TEST] solo run: kills {boot.Rules.Record.TotalKills}, floor {boot.Run.Floor + 1}, health {me().Current:F0}/{me().MaxHealth:F0}");
                if (!me().IsDead) Kill(me());
                yield return RunUntil(() => boot.Rules.IsOver, 5f);
                Assert.IsTrue(boot.Rules.IsOver);
                yield return null;
                var path = boot.RunLog.FilePath;
                Assert.IsTrue(ScreenOf(boot).LogPath() == path, "the end screen does not know the file");
                var lines = LinesOf(path);
                AssertWellFormed(lines);
                foreach (var ev in new[] { "run_begin", "floor_begin", "floor_end", "body", "room_woke", "room_cleared", "hit", "swing", "death", "sample", "run_end" })
                    Assert.IsTrue(Events(lines, ev).Any(), "no " + ev + " line");
                var begin = lines[0];
                Assert.AreEqual("run_begin", Text(begin, "ev"));
                Assert.AreEqual(7f, Field(begin, "seed"));
                Assert.AreEqual("solo", Text(begin, "role"));
                var end = Events(lines, "run_end").Single();
                Assert.AreEqual("lost", Text(end, "result"));
                Assert.AreEqual(boot.Rules.Record.TotalKills, (int)Field(end, "record_kills"));
                Assert.AreEqual(boot.Rules.Record.TotalKills, (int)Field(end, "kills"), "the log and the run count kills differently");
                Assert.AreEqual(boot.Rules.Record.Seconds, Field(end, "seconds"), 0.2f, "the log's clock is not the run's");
                Assert.IsTrue(Events(lines, "hit").Any(l => (Text(l, "by") ?? "").StartsWith("P") && Text(l, "weapon") != null && Text(l, "attack") != null), "no blow of the player's with its weapon and attack");
                Assert.IsTrue(Events(lines, "swing").Any(l => Text(l, "result") == "hit"), "no swing that hit");
                Assert.IsTrue(Events(lines, "death").Any(l => Text(l, "kind") == "player"), "the player's death");
                Assert.IsTrue(Events(lines, "room_woke").Any(l => l.Contains("\"holds\":") && l.Contains("\"enemies\":[{")), "who was in a room");
                AssertAddsUp(lines);
                var summary = File.ReadAllText(boot.RunLog.SummaryPath);
                Debug.Log("[TEST] summary:\n" + summary);
                StringAssert.Contains("Итог: поражение", summary);
                StringAssert.Contains("Убито врагов: " + boot.Rules.Record.TotalKills.ToString(CultureInfo.InvariantCulture), summary);
                StringAssert.Contains("По этажам", summary);
                StringAssert.Contains("Меткость", summary);
                Object.Destroy(boot.gameObject);
                yield return null;
                Assert.AreEqual(1, Events(LinesOf(path), "run_end").Count(), "the run ended twice in its file");
            }
            finally
            {
                RunLogSettings.DirectoryForTests = null;
                DeleteFolder(dir);
            }
            AssertNoErrors("solo run log");
        }

        /// <summary>Events of the combat code's own (a dash, a kick, a boss's phase...): one call, one line, counted in the summary.</summary>
        [UnityTest]
        public IEnumerator RunLog_Record_WritesAnEventOfAnybodysOwn_InOneLine()
        {
            RunLog.Record("dash"); // no run open anywhere: nothing, and no error
            var dir = NewLogFolder();
            try
            {
                RunLogSettings.DirectoryForTests = dir;
                var boot = MakeBootstrap(7, noEnemies: true);
                yield return Run(0.3f);
                var player = boot.Player.GetComponent<PlayerController>();
                RunLog.Record("dash", player);
                RunLog.Record("dash", player, "left", 2.5f);
                RunLog.Record("difficulty", null, "hard \"x\"");
                RunLog.Record("hit", player); // one of the log's own names
                RunLog.Record("", player);
                RunLog.Record(null, player);
                Object.Destroy(boot.gameObject);
                yield return null;
                var lines = LinesOf(boot.RunLog.FilePath);
                AssertWellFormed(lines);
                var dashes = Events(lines, "dash").ToList();
                Assert.AreEqual(2, dashes.Count);
                Assert.AreEqual("P1", Text(dashes[0], "who"));
                Assert.AreEqual("player", Text(dashes[0], "kind"));
                Assert.IsFalse(dashes[0].Contains("\"detail\""), "a detail that was not given");
                Assert.AreEqual("left", Text(dashes[1], "detail"));
                Assert.AreEqual(2.5f, Field(dashes[1], "value"));
                Assert.AreEqual(1, Events(lines, "difficulty").Count());
                StringAssert.Contains("\"who\":null", Events(lines, "difficulty").Single());
                Assert.AreEqual(1, Events(lines, "custom_hit").Count(), "an own name was not set apart");
                Assert.IsFalse(Events(lines, "hit").Any(), "a custom event passed for a blow");
                var summary = System.IO.File.ReadAllText(boot.RunLog.SummaryPath);
                StringAssert.Contains("Прочие события: custom_hit ×1, dash ×2, difficulty ×1", summary);
            }
            finally
            {
                RunLogSettings.DirectoryForTests = null;
                DeleteFolder(dir);
            }
            AssertNoErrors("run log record");
        }

        /// <summary>A new run after the end: a new file, the old one closed once.</summary>
        [UnityTest]
        public IEnumerator RunLog_ANewRun_IsANewFile()
        {
            var dir = NewLogFolder();
            try
            {
                RunLogSettings.DirectoryForTests = dir;
                var boot = MakeBootstrap(7, noEnemies: true);
                boot.Rules.LoseDelay = 0.2f;
                yield return Run(1.1f); // (a second, or the names would be the same: then "_2")
                var first = boot.RunLog.FilePath;
                Kill(boot.Player.GetComponent<Health>());
                yield return RunUntil(() => boot.Rules.IsOver, 3f);
                yield return null;
                boot.NewRun();
                yield return Run(0.5f);
                var second = boot.RunLog.FilePath;
                Assert.AreNotEqual(first, second);
                Assert.AreEqual("lost", Text(Events(LinesOf(first), "run_end").Single(), "result"));
                Assert.IsTrue(File.Exists(Path.ChangeExtension(first, ".txt")));
                Assert.IsFalse(Events(LinesOf(second), "run_end").Any(), "the new run ended already");
                Assert.AreEqual(2, Directory.GetFiles(dir, "*.jsonl").Length);
                Object.Destroy(boot.gameObject);
                yield return null;
            }
            finally
            {
                RunLogSettings.DirectoryForTests = null;
                DeleteFolder(dir);
            }
            AssertNoErrors("run log new run");
        }
    }
}
