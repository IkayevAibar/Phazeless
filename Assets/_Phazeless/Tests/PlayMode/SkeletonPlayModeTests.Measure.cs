using System.Collections;
using NUnit.Framework;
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
    }
}
