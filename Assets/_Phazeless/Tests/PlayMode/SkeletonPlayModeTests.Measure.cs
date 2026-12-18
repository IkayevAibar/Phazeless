using System.Collections;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The kick must not beat the weapon on its own: the time to kill a guarding body of a skeleton's
    /// health (60) by kicks only, on a bare floor and against a long wall, and with the sword.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        IEnumerator TimeToKill(string how, bool wall, System.Action<float, float> done)
        {
            var off = new Vector3(how == "sword" ? -20f : wall ? 20f : 0f, 0f, -10f);
            if (wall) MakeBox("Long Wall", off + new Vector3(0f, 1.25f, 2.45f), new Vector3(20f, 2.5f, 0.5f), loose: false);
            var p = MakeCharacter("Attacker " + how, off, 0f, Faction.Players);
            var t = MakeCharacter("Target " + how, off + new Vector3(0f, 0f, 1.1f), 180f, Faction.Undead);
            t.Health.MaxHealth = 60f;
            yield return Wait(1f);
            var walk = WalkInto(p, t);
            var hunt = Hunt(p, t);
            bool kickNow = false;
            p.Feed.Source = dt =>
            {
                if (how == "sword") return hunt(dt);
                var i = walk(dt);
                var to = t.Position - p.Position; to.y = 0f;
                if (to.magnitude < 1.2f) i.Move = Vector2.zero;
                i.Kick = kickNow;
                kickNow = false;
                return i;
            };
            float began = Time.time;
            while (!t.Health.IsDead && Time.time - began < 45f)
            {
                var to = t.Position - p.Position; to.y = 0f;
                if (how == "kick" && to.magnitude < MoveTuning.KickReach - 0.1f) kickNow = true;
                yield return null;
            }
            done(t.Health.IsDead ? Time.time - began : float.PositiveInfinity, t.Health.Current);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(300000)]
        public IEnumerator Measure_KicksAlone_DoNotBeatTheSword_WithoutAWall()
        {
            float bare = 0f, bareLeft = 0f, walled = 0f, walledLeft = 0f, sword = 0f, swordLeft = 0f;
            yield return TimeToKill("kick", false, (s, l) => { bare = s; bareLeft = l; });
            yield return TimeToKill("kick", true, (s, l) => { walled = s; walledLeft = l; });
            yield return TimeToKill("sword", false, (s, l) => { sword = s; swordLeft = l; });
            Debug.Log($"[Moves] time to kill 60 health: kicks on a bare floor {N(bare)} s (left {N(bareLeft)}), kicks against a wall {N(walled)} s (left {N(walledLeft)}), the sword {N(sword)} s (left {N(swordLeft)})");
            Assert.That(sword, Is.LessThan(45f), "the sword did not kill in 45 s");
            Assert.That(bare, Is.GreaterThan(sword), "kicks alone on a bare floor beat the sword");
        }

        /// <summary>
        /// No stun-lock: a player who only kicks, every time it may, against a skeleton that fights back, still takes blows.
        /// (With a kick every 1.1 s the skeleton struck 0-2 times in 20 s; with one every 2.2 s, 1-9 times, mostly 4-8.)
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