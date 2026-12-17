using System.Collections;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The run's difficulty in co-op: the host's counts, a client is told it, and the stairs give back the host's share to everybody.</summary>
    public partial class DungeonCoopPlayModeTests
    {
        [UnityTest, AtDifficulty(Difficulty.Normal), InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator DungeonCoop_Difficulty_TheHostsCounts_AndTheStairsGiveBackItsShare_ToEverybody()
        {
            Peer host = null, client = null;
            yield return HostAndClient(null, null, (h, c) => { host = h; client = c; });
            Assert.AreEqual(Difficulty.Normal, host.Run.Level);
            // The client's own choice does not count; the host's does.
            yield return RunUntil(() => client.Run.Level == Difficulty.Normal, 3f);
            Assert.AreEqual(Difficulty.Normal, client.Run.Level, "the client was not told the host's difficulty");

            var mine = host.Session.LocalPlayer;
            var theirs = OnHost(host, client);
            foreach (var c in new[] { mine, theirs })
                c.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = c.Ragdoll.Pelvis.position, Damage = 45f, Cutting = 45f });
            yield return RunFor(0.5f);
            float hadMine = mine.Health.Current / mine.Health.MaxHealth, hadTheirs = theirs.Health.Current / theirs.Health.MaxHealth;
            Assert.That(hadMine, Is.LessThan(0.8f));
            Assert.That(hadTheirs, Is.LessThan(0.8f));
            // (Both peers run in this process and read the same choice: the client's is made another, to see the host's win.)
            client.Run.Level = Difficulty.Brutal;
            Assert.IsTrue(host.Run.NextFloor());
            yield return RunFor(2f);
            float share = DifficultyTable.Row(Difficulty.Normal, 0).FloorHeal;
            var mineNow = host.Session.LocalPlayer;
            var theirsNow = OnHost(host, client);
            Assert.AreNotSame(mine, mineNow);
            Assert.AreEqual(hadMine + share * (1f - hadMine), mineNow.Health.Current / mineNow.Health.MaxHealth, 0.02f, "the host's player");
            Assert.AreEqual(hadTheirs + share * (1f - hadTheirs), theirsNow.Health.Current / theirsNow.Health.MaxHealth, 0.02f, "the client's player, on the host");
            // The client sees its own body's health as the host has it.
            var seen = client.Session.LocalPlayer;
            yield return RunUntil(() => seen != null && Mathf.Abs(seen.Health.Current - theirsNow.Health.Current) < 0.5f, 3f);
            Assert.AreEqual(theirsNow.Health.Current, seen.Health.Current, 0.5f, "the client does not see its health as the host has it");
            Assert.AreEqual(Difficulty.Normal, client.Run.Level, "the client was not told the host's difficulty with the new floor");
            AssertNoErrors("co-op difficulty");
        }

        /// <summary>What an enemy shows of a blow to come (its glint, a slam's shock) is shown on a client too: the host tells it (protocol 14).</summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator DungeonCoop_AnEnemysCue_ReachesTheClient_OnItsCopyOfThatEnemy()
        {
            var host = MakePeer("Host", ownPhysics: false, seed: 40, rooms: 3);
            var client = MakePeer("Client", ownPhysics: true, seed: 3);
            Drive(host, null);
            Drive(client, null);
            yield return StartHost(host);
            yield return Join(host, client);
            yield return RunFor(2f);
            NetCharacter enemy = null, copy = null;
            foreach (var c in host.Session.Characters)
                if (c != null && c.Info.Kind == NetCharacterKind.Skeleton && enemy == null) enemy = c;
            Assert.IsNotNull(enemy, "no enemy on the host");
            yield return RunUntil(() =>
            {
                foreach (var c in client.Session.Characters)
                    if (c != null && c.NetworkObjectId == enemy.NetworkObjectId && c.HasPose) copy = c;
                return copy != null;
            }, 5f);
            Assert.IsNotNull(copy, "the client does not show the enemy");
            int heard = 0;
            float seconds = 0f;
            EnemyCue what = EnemyCue.None;
            System.Action<Health, EnemyCue, float> listen = (who, cue, s) => { if (who == copy.Health) { heard++; what = cue; seconds = s; } };
            EnemyCues.Raised += listen;
            try
            {
                EnemyCues.Raise(enemy.Health, EnemyCue.Slam, 0.84f);
                yield return RunUntil(() => heard > 0, 3f);
            }
            finally { EnemyCues.Raised -= listen; }
            Assert.AreEqual(1, heard, "the client's copy was not told");
            Assert.AreEqual(EnemyCue.Slam, what);
            Assert.AreEqual(0.84f, seconds, 0.011f);
            AssertNoErrors("co-op cue");
        }
    }
}
