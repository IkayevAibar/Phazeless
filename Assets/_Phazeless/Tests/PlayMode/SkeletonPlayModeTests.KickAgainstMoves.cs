using System.Collections;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Where the player's kick meets the brute's and the boss's own moves, and walls.</summary>
    public partial class SkeletonPlayModeTests
    {
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Kick_DoesNotCutABrutesSlamShort_ButShakesItWhenItIsStuck()
        {
            var b = MakeEnemy(EnemyKind.Brute, Vector3.zero, 0f, 3, Loadout.Mace);
            var k = MakeCharacter("Kicker", new Vector3(0f, 0f, 1.5f), 180f, Faction.Players);
            k.Health.MaxHealth = 100000f;
            k.Arm.AutoParry = false;
            var keys = Drive(k);
            keys.FaceTo = b;
            yield return RunUntil(() => b.Brain.CurrentMove == EnemyMove.Slam && b.Arm.Swing.WindingUp, 15f);
            Assert.AreEqual(EnemyMove.Slam, b.Brain.CurrentMove, "it never began a slam");
            var moves = k.Go.AddComponent<PlayerMoves>(); // (the driver adds it with the first dash or kick: too late to count from)
            Assert.IsTrue(b.Health.Braced, "not set in its footing in a slam");
            float before = b.Health.Poise;
            int landed = moves.KicksLanded;
            keys.Kick();
            yield return RunUntil(() => moves.KicksLanded > landed || b.Brain.CurrentMove != EnemyMove.Slam, 1f);
            Assert.That(moves.KicksLanded, Is.GreaterThan(landed), "the kick met nobody");
            float braced = before - b.Health.Poise;
            Assert.IsTrue(b.Brain.CurrentMove == EnemyMove.Slam && b.Arm.IsSwinging, "a kick cut the slam short");
            Assert.IsFalse(b.Arm.GuardBroken);
            yield return RunUntil(() => b.Brain.ShockKnockdowns + b.Brain.ShockPushes > 0 || b.Brain.CurrentMove == EnemyMove.None, 5f);
            Assert.That(b.Brain.ShockKnockdowns + b.Brain.ShockPushes, Is.GreaterThan(0), "the kicked slam never struck the floor");
            yield return RunUntil(() => b.Brain.CurrentMove == EnemyMove.None, 5f);
            Assert.IsFalse(b.Health.Braced, "still set in its footing after the slam");
            Debug.Log($"[Moves] a kick into a slam took {N(braced)} of the poise");
            Assert.That(braced, Is.LessThan(0.25f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_DoesNotReachThroughAWall()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.3f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            wall.transform.position = (kicker.Position + target.Position) * 0.5f;
            wall.transform.localScale = new Vector3(4f, 4f, 0.1f);
            Physics.SyncTransforms();
            float hp = target.Health.Current;
            keys.Kick();
            yield return Wait(0.4f);
            var moves = kicker.Go.GetComponent<PlayerMoves>();
            Object.Destroy(wall);
            Assert.AreEqual(1, moves.Kicks);
            Assert.AreEqual(0, moves.KicksLanded, "a kick through a wall");
            Assert.AreEqual(hp, target.Health.Current, 0.01f);
        }
    }
}
