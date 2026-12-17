using System.Collections;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;
using T = Phazeless.Tests.DungeonPlayModeTests;

namespace Phazeless.Tests
{
    /// <summary>The run log in co-op: the host writes everything as "host", a client what it knows as "client", each in a file of its own.</summary>
    public partial class DungeonCoopPlayModeTests
    {
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator RunLog_InCoop_TheHostAndAClient_EachWriteTheirOwn()
        {
            var dir = T.NewLogFolder();
            try
            {
                RunLogSettings.DirectoryForTests = dir;
                var host = MakePeer("Host", ownPhysics: false, seed: 21, rooms: 3);
                host.Bootstrap.PlayerHealth = 2000f;
                Autopilot(host);
                yield return StartHost(host);
                var client = MakePeer("Client", ownPhysics: true, seed: 3);
                Autopilot(client);
                yield return Join(host, client);
                yield return WaitUntil(() => host.Run.IsCleared(1), 200f, "the host and the client to clear room 1");
                yield return RunFor(1.2f);
                var hostFile = host.Bootstrap.RunLog.FilePath;
                var clientFile = client.Bootstrap.RunLog.FilePath;
                // Both leave: the files end there.
                Object.Destroy(client.Bootstrap.gameObject);
                yield return null;
                Object.Destroy(host.Bootstrap.gameObject);
                yield return null;

                StringAssert.EndsWith("_seed21_host.jsonl", hostFile);
                StringAssert.EndsWith("_seed21_client.jsonl", clientFile);
                var h = T.LinesOf(hostFile);
                var c = T.LinesOf(clientFile);
                T.AssertWellFormed(h);
                T.AssertWellFormed(c);
                Assert.AreEqual("host", T.Text(h[0], "role"));
                Assert.AreEqual("client", T.Text(c[0], "role"));
                Assert.AreEqual(21f, T.Field(c[0], "seed"), "the client's file is not of the host's run");
                // The host knows both players and every blow; the client its own swings and the blows it was told of.
                Assert.IsTrue(T.Events(h, "sample").Any(l => l.Contains("\"id\":\"P1\"") && l.Contains("\"id\":\"P2\"")), "the host's samples lack a player");
                Assert.IsTrue(T.Events(h, "death").Any(l => T.Text(l, "kind") != "player" && (T.Text(l, "killer") ?? "").StartsWith("P")), "the host saw no kill");
                Assert.IsTrue(T.Events(h, "room_woke").Any(), "no room woke on the host");
                Assert.IsTrue(T.Events(c, "room_woke").Any(), "no room woke on the client");
                Assert.IsTrue(T.Events(c, "hit").Any(), "the client knows of no blow");
                Assert.IsTrue(T.Events(c, "hit").Any(l => T.Text(l, "by") == "P2" || T.Text(l, "to") == "P2"), "the client knows of no blow of its own player");
                // (A client's own body is the host's to simulate: its arm's swings are not seen here, only the blows.)
                Assert.IsTrue(T.Events(h, "swing").Any(l => T.Text(l, "who") == "P2"), "the host did not log the client's swings");
                Assert.IsTrue(T.Events(c, "death").Any(), "the client knows of no death");
                Assert.AreEqual("abandoned", T.Text(T.Events(h, "run_end").Single(), "result"));
                Assert.AreEqual("abandoned", T.Text(T.Events(c, "run_end").Single(), "result"));
                Assert.IsTrue(File.Exists(Path.ChangeExtension(clientFile, ".txt")));
                T.AssertAddsUp(h);
                Debug.Log($"[TEST] co-op run logs: host {h.Length} lines, client {c.Length} lines; files {string.Join(", ", Directory.GetFiles(dir).Select(Path.GetFileName))}");
            }
            finally
            {
                RunLogSettings.DirectoryForTests = null;
                T.DeleteFolder(dir);
            }
            AssertNoErrors("co-op run log");
        }
    }
}
