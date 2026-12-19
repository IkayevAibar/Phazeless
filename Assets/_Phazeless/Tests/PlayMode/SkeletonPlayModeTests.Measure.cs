using System.Collections;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The kick is no weapon (since 19 December it does no damage at all): kicking a body for a long
    /// while, on a bare floor and against a long wall, takes nothing from it; and a player who only
    /// kicks does not keep a skeleton from striking.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        IEnumerator KickFor(float seconds, bool wall, System.Action<float, int> done)
        {
            var off = new Vector3(wall ? 20f : 0f, 0f, -10f);
            if (wall) MakeBox("Long Wall", off + new Vector3(0f, 1.25f, 2.45f), new Vector3(20f, 2.5f, 0.5f), loose: false);
            var p = MakeCharacter("Kicker " + (wall ? "wall" : "bare"), off, 0f, Faction.Players);
            var t = MakeCharacter("Target " + (wall ? "wall" : "bare"), off + new Vector3(0f, 0f, 1.1f), 180f, Faction.Undead);
            t.Health.MaxHealth = 60f;
            yield return Wait(1f);
            var walk = WalkInto(p, t);
            bool kickNow = false;
            p.Feed.Source = dt =>
            {
                var i = walk(dt);
                var to = t.Position - p.Position; to.y = 0f;
                if (to.magnitude < 1.2f) i.Move = Vector2.zero;
                i.Kick = kickNow;
                kickNow = false;
                return i;
            };
            double end = EndOf(seconds);
            while (Time.timeAsDouble < end)
            {
                var to = t.Position - p.Position; to.y = 0f;
                if (to.magnitude < MoveTuning.KickReach - 0.1f) kickNow = true;
                yield return null;
            }
            var moves = p.Go.GetComponent<PlayerMoves>();
            done(60f - t.Health.Current, moves != null ? moves.KicksLanded : 0);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(120000)]
        public IEnumerator Kick_NonStopFor15Seconds_BareOrAgainstAWall_TakesNoHealth()
        {
            float bare = 0f, walled = 0f;
            int bareKicks = 0, walledKicks = 0;
            yield return KickFor(15f, false, (lost, n) => { bare = lost; bareKicks = n; });
            yield return KickFor(15f, true, (lost, n) => { walled = lost; walledKicks = n; });
            Debug.Log($"[Moves] kicking for 15 s: on a bare floor {bareKicks} kicks landed, {N(bare)} health lost; against a wall {walledKicks} landed, {N(walled)} lost");
            Assert.That(bareKicks + walledKicks, Is.GreaterThan(6), "hardly a kick landed");
            Assert.AreEqual(0f, bare, "kicks on a bare floor took health");
            Assert.AreEqual(0f, walled, "kicks against a wall took health");
        }

        /// <summary>
        /// No stun-lock: a player who only kicks, every time it may, against a skeleton that fights back, still takes blows.
        /// (With a kick every 1.1 s the skeleton struck 0-2 times in 20 s; with one every 2.2 s, 1-9 times, mostly 4-8.
        /// Kept on 19 December, when the kick lost its damage and most of its push: it still says no kicking alone holds an enemy off.)
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(120000)]
        public IEnumerator Measure_KickingNonStop_DoesNotKeepASkeletonFromStriking([Values(Difficulty.Calm, Difficulty.Normal, Difficulty.Brutal)] Difficulty difficulty, [Values(4, 5)] int seed)
        {
            var skeleton = MakeSkeleton("Skeleton", new Vector3(0f, 0f, 1.6f), 180f, seed: seed);
            DifficultyTable.Apply(skeleton.Brain, DifficultyTable.Row(difficulty, 2));
            skeleton.Health.MaxHealth = 1000f;
            var p = MakeCharacter("Kicker", Vector3.zero, 0f, Faction.Players);
            p.Health.MaxHealth = 1000f;
            int struck = 0, kicks = 0;
            p.Health.Damaged += (hit, d) => { if (hit.Attacker == skeleton.Go) struck++; };
            var walk = WalkInto(p, skeleton);
            bool kickNow = false;
            p.Feed.Source = dt =>
            {
                var i = walk(dt);
                var to = skeleton.Position - p.Position; to.y = 0f;
                if (to.magnitude < 1.2f) i.Move = Vector2.zero;
                i.Kick = kickNow;
                kickNow = false;
                return i;
            };
            // 20 s, and as long again if the skeleton has not struck yet: in 20 s it strikes 1-9 times,
            // so now and then not at all, and that is not a stun-lock. None in 40 s is.
            for (int stretch = 0; stretch < 2 && struck == 0; stretch++)
            {
                double end = EndOf(20f);
                while (Time.timeAsDouble < end)
                {
                    var to = skeleton.Position - p.Position; to.y = 0f;
                    if (to.magnitude < MoveTuning.KickReach - 0.1f) kickNow = true;
                    yield return null;
                }
            }
            var moves = p.Go.GetComponent<PlayerMoves>();
            kicks = moves != null ? moves.KicksLanded : 0;
            Debug.Log($"[Moves] kicking non-stop for 20-40 s at {difficulty}, seed {seed}: {kicks} kicks landed, the skeleton struck {struck} times, player lost {N(1000f - p.Health.Current)}, skeleton lost {N(1000f - skeleton.Health.Current)}");
            Assert.That(kicks, Is.GreaterThan(5), "the kicker hardly kicked");
            Assert.That(struck, Is.GreaterThan(0), "kicks alone keep the skeleton from striking");
        }
    }
}