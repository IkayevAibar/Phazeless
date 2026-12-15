using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Capture -> intent -> apply: CharacterIntentDriver driven directly with intents (no real
    /// mouse), CharacterIntentAccumulator, and PlayerController as a capture-only component.
    /// </summary>
    public partial class ActiveRagdollPlayModeTests
    {
        static float Yaw(Vector3 v) => Mathf.Atan2(v.x, v.z) * Mathf.Rad2Deg;

        CharacterIntentDriver AddDriver(GameObject go) => go.AddComponent<CharacterIntentDriver>();

        Camera MakeTestCamera()
        {
            var camGo = new GameObject("Test Camera") { tag = "MainCamera" };
            _created.Add(camGo);
            var cam = camGo.AddComponent<Camera>();
            camGo.transform.position = new Vector3(0f, 12f, -10f);
            camGo.transform.LookAt(Vector3.zero);
            return cam;
        }

        static CharacterIntent AimAt(ActiveRagdoll r, Vector3 offsetFromPelvis)
        {
            var p = r.Pelvis.position;
            return new CharacterIntent { HasAim = true, AimPoint = new Vector3(p.x, 0f, p.z) + offsetFromPelvis };
        }

        [UnityTest]
        public IEnumerator Intent_MoveAndRun_SetDesiredVelocity()
        {
            var go = MakeCharacter("Mover", Vector3.zero, 0f, armed: false);
            var r = go.GetComponent<ActiveRagdoll>();
            var d = AddDriver(go);
            yield return null;

            var dir = new Vector2(0.6f, -0.8f); // world X / world Z
            d.Apply(new CharacterIntent { Move = dir }, Dt);
            Debug.Log($"[TEST] Intent walk: DesiredVelocity {r.DesiredVelocity:F4}");
            Assert.That(Vector3.Distance(r.DesiredVelocity, new Vector3(0.6f, 0f, -0.8f) * 2.2f), Is.LessThan(1e-5f), "Walk velocity");

            d.Apply(new CharacterIntent { Move = dir, Run = true }, Dt);
            Debug.Log($"[TEST] Intent run: DesiredVelocity {r.DesiredVelocity:F4}");
            Assert.That(Vector3.Distance(r.DesiredVelocity, new Vector3(0.6f, 0f, -0.8f) * 4.5f), Is.LessThan(1e-5f), "Run velocity");

            d.Apply(new CharacterIntent { Move = dir * 0.5f }, Dt);
            Assert.That(Vector3.Distance(r.DesiredVelocity, new Vector3(0.3f, 0f, -0.4f) * 2.2f), Is.LessThan(1e-5f), "Half-stick walk");

            Assert.AreEqual(dir * 0.5f, d.LastIntent.Move, "LastIntent is not the last applied intent");
            Assert.AreEqual(Time.frameCount, d.LastApplyFrame);

            d.Apply(new CharacterIntent(), Dt);
            Assert.AreEqual(Vector3.zero, r.DesiredVelocity, "No move -> stop");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Intent_AimPoint_TurnsFacing_WithDeadZone()
        {
            var go = MakeCharacter("Aimer", Vector3.zero, 0f, armed: false);
            var r = go.GetComponent<ActiveRagdoll>();
            var d = AddDriver(go);
            yield return null;
            r.FacingDirection = Vector3.forward;

            // Inside the dead zone (0.4 m): no change.
            d.Apply(AimAt(r, new Vector3(0.3f, 0f, 0.1f)), Dt);
            Assert.AreEqual(Vector3.forward, r.FacingDirection, "Aim inside the dead zone changed the facing");

            // No aim (cursor missed the ground): no change, even far away.
            var noAim = AimAt(r, new Vector3(-5f, 0f, 0f)); noAim.HasAim = false;
            d.Apply(noAim, Dt);
            Assert.AreEqual(Vector3.forward, r.FacingDirection, "HasAim == false changed the facing");

            // Outside: faces the point at once (not attacking), on the ground plane.
            d.Apply(AimAt(r, new Vector3(3f, 0f, -3f)), Dt);
            Debug.Log($"[TEST] Intent aim: FacingDirection {r.FacingDirection:F4}");
            Assert.That(Vector3.Angle(r.FacingDirection, new Vector3(1f, 0f, -1f)), Is.LessThan(0.01f), "Facing does not point at the aim");
            Assert.AreEqual(0f, r.FacingDirection.y, 1e-6f, "Facing left the ground plane");

            // Unarmed: Attack does not slow the turn (only an armed character is 'attacking').
            d.Apply(new CharacterIntent { HasAim = true, AimPoint = AimAt(r, new Vector3(-2f, 0f, 0f)).AimPoint, Attack = true }, Dt);
            Assert.That(Vector3.Angle(r.FacingDirection, Vector3.left), Is.LessThan(0.01f), "Unarmed attack slowed the turn");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Intent_Attacking_LimitsTurnToAttackTurnRate_BlockWins()
        {
            var go = MakeCharacter("Attacker", Vector3.zero, 0f, armed: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var arm = go.GetComponent<SwordArmController>();
            var d = AddDriver(go);
            for (int i = 0; i < Steps(SettleSeconds); i++)
            {
                d.Apply(new CharacterIntent(), Dt);
                yield return new WaitForFixedUpdate();
            }
            r.FacingDirection = Vector3.forward;
            var right = AimAt(r, new Vector3(5f, 0f, 0f)); // 90 degrees to the right
            var attack = right; attack.Attack = true;

            float[] yaws = new float[3];
            for (int i = 0; i < 3; i++)
            {
                d.Apply(attack, 0.1f);
                yaws[i] = Yaw(r.FacingDirection);
            }
            Debug.Log($"[TEST] Intent attack drift: yaws {yaws[0]:F3}, {yaws[1]:F3}, {yaws[2]:F3} (AttackTurnRate {d.AttackTurnRate})");
            for (int i = 0; i < 3; i++)
                Assert.AreEqual(d.AttackTurnRate * 0.1f * (i + 1), yaws[i], 1e-3f, $"Drift step {i}");

            // Many steps: stops at the target, does not overshoot.
            for (int i = 0; i < 20; i++) d.Apply(attack, 0.1f);
            Assert.AreEqual(90f, Yaw(r.FacingDirection), 1e-3f, "Drift overshot or stopped short");

            // Block wins over Attack: not attacking, so the facing snaps to the cursor.
            r.FacingDirection = Vector3.forward;
            var both = attack; both.Block = true;
            d.Apply(both, 0.1f);
            Assert.AreEqual(90f, Yaw(r.FacingDirection), 1e-3f, "Attack + Block still drifted");
            for (int i = 0; i < Steps(0.5f); i++)
            {
                d.Apply(both, Dt);
                yield return new WaitForFixedUpdate();
            }
            Debug.Log($"[TEST] Intent attack+block: arm state {arm.State}");
            Assert.AreEqual(SwordArmState.Block, arm.State, "Attack + Block is not a block");
        }

        [UnityTest]
        public IEnumerator Intent_SwingDelta_WorldProjection_MatchesOldFormula_AndLocalPassesThrough()
        {
            var go = MakeCharacter("Swinger", Vector3.zero, 0f, armed: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var arm = go.GetComponent<SwordArmController>();
            var d = AddDriver(go);
            for (int i = 0; i < Steps(SettleSeconds); i++)
            {
                d.Apply(new CharacterIntent(), Dt);
                yield return new WaitForFixedUpdate();
            }
            // A non-trivial facing; HasAim stays false so the driver does not change it.
            r.FacingDirection = Quaternion.Euler(0f, 120f, 0f) * Vector3.forward;
            var hold = new CharacterIntent { Attack = true, SwingIsWorld = true };
            for (int i = 0; i < Steps(0.5f); i++)
            {
                d.Apply(hold, Dt);
                yield return new WaitForFixedUpdate();
            }
            Assert.AreEqual(SwordArmState.Attack, arm.State, "Not attacking");

            // What PlayerController did before the split, for a camera at yaw 30 and this mouse delta.
            var camRot = Quaternion.Euler(0f, 30f, 0f);
            var camRight = camRot * Vector3.right; camRight.y = 0f; camRight.Normalize();
            var camFwd = camRot * Vector3.forward; camFwd.y = 0f; camFwd.Normalize();
            var mouseAim = new Vector2(0.12f, -0.07f);
            var onGround = camRight * mouseAim.x + camFwd * mouseAim.y;
            var forward = r.FacingDirection; forward.y = 0f; forward.Normalize();
            var rightAxis = Vector3.Cross(Vector3.up, forward);
            var expected = new Vector2(Vector3.Dot(onGround, rightAxis), Vector3.Dot(onGround, forward));

            var a0 = arm.AimTarget;
            var world = hold; world.SwingDelta = new Vector2(onGround.x, onGround.z);
            d.Apply(world, Dt);
            yield return new WaitForFixedUpdate();
            var got = arm.AimTarget - a0;
            Debug.Log($"[TEST] Intent world swing: sent {world.SwingDelta:F4}, expected {expected:F4}, aim target moved {got:F4}");
            Assert.That((got - expected).magnitude, Is.LessThan(1e-5f), "World swing delta not projected like before");
            Assert.That((expected - world.SwingDelta).magnitude, Is.GreaterThan(0.05f), "Test is trivial: projection equals the raw delta");

            // Already in aim axes: passed through.
            var local = new CharacterIntent { Attack = true, SwingIsWorld = false, SwingDelta = new Vector2(0.1f, 0.05f) };
            a0 = arm.AimTarget;
            d.Apply(local, Dt);
            yield return new WaitForFixedUpdate();
            got = arm.AimTarget - a0;
            Debug.Log($"[TEST] Intent local swing: sent {local.SwingDelta:F4}, aim target moved {got:F4}");
            Assert.That((got - local.SwingDelta).magnitude, Is.LessThan(1e-5f), "Local swing delta was changed");
        }

        [UnityTest]
        public IEnumerator Intent_ToggleLimpAndShove_ActOnce()
        {
            var go = MakeCharacter("Debugged", Vector3.zero, 0f, armed: false);
            var r = go.GetComponent<ActiveRagdoll>();
            var d = AddDriver(go);
            for (int i = 0; i < Steps(SettleSeconds); i++) yield return new WaitForFixedUpdate();

            // Shove: staggers once (Strength capped at 0.35), then only recovers.
            d.Apply(new CharacterIntent { Shove = true }, Dt);
            float after = r.Strength, prev = after;
            bool dropped = false;
            for (int i = 0; i < 30; i++)
            {
                d.Apply(new CharacterIntent(), Dt);
                yield return new WaitForFixedUpdate();
                if (r.Strength < prev - 1e-6f) dropped = true;
                prev = r.Strength;
            }
            Debug.Log($"[TEST] Intent shove: strength after {after:F3}, 30 steps later {r.Strength:F3}");
            Assert.That(after, Is.LessThanOrEqualTo(0.35f), "Shove did not stagger");
            Assert.IsFalse(dropped, "Strength dropped again without a new Shove");
            Assert.That(r.Strength, Is.GreaterThan(after + 0.1f), "Strength did not recover");

            // ToggleLimp: flips once per intent that carries it.
            Assert.IsFalse(r.IsLimp);
            d.Apply(new CharacterIntent { ToggleLimp = true }, Dt);
            Assert.IsTrue(r.IsLimp, "ToggleLimp did not go limp");
            for (int i = 0; i < 10; i++)
            {
                d.Apply(new CharacterIntent(), Dt);
                yield return new WaitForFixedUpdate();
            }
            Assert.IsTrue(r.IsLimp, "Limp toggled back without a new ToggleLimp");
            d.Apply(new CharacterIntent { ToggleLimp = true }, Dt);
            Assert.IsFalse(r.IsLimp, "Second ToggleLimp did not get up");
        }

        [Test]
        public void IntentAccumulator_SumsDeltas_KeepsOneShots_UntilConsumed()
        {
            var acc = new CharacterIntentAccumulator();
            acc.Add(new CharacterIntent { Move = new Vector2(1f, 0f), SwingDelta = new Vector2(0.1f, 0f), ToggleLimp = true, Attack = true });
            acc.Add(new CharacterIntent { Move = new Vector2(0f, 1f), SwingDelta = new Vector2(0.2f, -0.1f), Shove = true, Attack = true });
            acc.Add(new CharacterIntent { Move = new Vector2(0f, -1f), SwingDelta = new Vector2(-0.05f, 0.3f), Run = true, HasAim = true, AimPoint = new Vector3(1f, 0f, 2f), Attack = true, SwingIsWorld = true });

            var c = acc.Consume();
            Assert.That((c.SwingDelta - new Vector2(0.25f, 0.2f)).magnitude, Is.LessThan(1e-6f), $"Deltas not summed: {c.SwingDelta}");
            Assert.IsTrue(c.ToggleLimp, "ToggleLimp from frame 1 lost");
            Assert.IsTrue(c.Shove, "Shove from frame 2 lost");
            Assert.AreEqual(new Vector2(0f, -1f), c.Move, "Held state is not the latest");
            Assert.IsTrue(c.Run && c.HasAim && c.Attack && c.SwingIsWorld, "Held flags are not the latest");
            Assert.AreEqual(new Vector3(1f, 0f, 2f), c.AimPoint);

            var again = acc.Consume();
            Assert.AreEqual(Vector2.zero, again.SwingDelta, "Delta not cleared by Consume");
            Assert.IsFalse(again.ToggleLimp || again.Shove, "One-shots not cleared by Consume");
            Assert.AreEqual(new Vector2(0f, -1f), again.Move, "Held state lost on Consume");
            Assert.IsTrue(again.Attack, "Held Attack lost on Consume");

            // Cursor travel before the attack press does not count (SwordArmController.Submit ignores it too).
            var acc2 = new CharacterIntentAccumulator();
            acc2.Add(new CharacterIntent { SwingDelta = new Vector2(0.4f, 0.4f) });
            acc2.Add(new CharacterIntent { SwingDelta = new Vector2(-0.3f, 0.2f) });
            acc2.Add(new CharacterIntent { SwingDelta = new Vector2(0.05f, 0.1f), Attack = true });
            var c2 = acc2.Consume();
            Assert.That((c2.SwingDelta - new Vector2(0.05f, 0.1f)).magnitude, Is.LessThan(1e-6f), $"Pre-attack delta carried into the attack: {c2.SwingDelta}");
        }

        [Test]
        public void IntentAccumulator_ThrustAndHeavy_AreHeldStateLikeTheButtons()
        {
            var acc = new CharacterIntentAccumulator();
            acc.Add(new CharacterIntent { Attack = true });
            acc.Add(new CharacterIntent { Attack = true, Thrust = true, Heavy = true });
            var c = acc.Consume();
            Assert.IsTrue(c.Attack && c.Thrust && c.Heavy);
            Assert.IsTrue(acc.Consume().Heavy, "held: still there with nothing added");
            acc.Add(new CharacterIntent());
            c = acc.Consume();
            Assert.IsFalse(c.Attack || c.Thrust || c.Heavy);
        }

        [UnityTest]
        public IEnumerator PlayerController_CaptureOnly_LeavesBodyUntouched()
        {
            MakeTestCamera();
            var go = MakeCharacter("Capturer", Vector3.zero, 0f, armed: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var sentinelVelocity = new Vector3(0.3f, 0f, 0.2f);
            var sentinelFacing = Vector3.right;
            r.DesiredVelocity = sentinelVelocity;
            r.FacingDirection = sentinelFacing;
            var pc = go.AddComponent<PlayerController>();
            pc.ApplyLocally = false;
            var d = go.GetComponent<CharacterIntentDriver>();
            Assert.IsNotNull(d, "PlayerController did not bring a CharacterIntentDriver");

            for (int i = 0; i < 10; i++) yield return null;
            Debug.Log($"[TEST] Capture-only: intent HasAim {pc.Intent.HasAim} AimPoint {pc.Intent.AimPoint:F3} SwingIsWorld {pc.Intent.SwingIsWorld}; " +
                      $"DesiredVelocity {r.DesiredVelocity}, FacingDirection {r.FacingDirection}, driver last frame {d.LastApplyFrame}");
            Assert.IsTrue(pc.Intent.SwingIsWorld, "Nothing was captured (SwingRelativeToCamera is on by default)");
            Assert.AreEqual(sentinelVelocity, r.DesiredVelocity, "Capture-only wrote DesiredVelocity");
            Assert.AreEqual(sentinelFacing, r.FacingDirection, "Capture-only wrote FacingDirection");
            Assert.AreEqual(-1, d.LastApplyFrame, "Capture-only applied the intent");

            var c = pc.ConsumeIntent();
            Assert.AreEqual(Vector2.zero, c.SwingDelta, "No mouse in batch mode: accumulated delta should be zero");
            Assert.IsTrue(c.SwingIsWorld, "ConsumeIntent did not return the captured state");

            // Turning ApplyLocally on applies in the same frame's Update: no input -> stop.
            pc.ApplyLocally = true;
            yield return null;
            Assert.AreEqual(Time.frameCount, d.LastApplyFrame, "ApplyLocally did not apply this frame");
            Assert.AreEqual(Vector3.zero, r.DesiredVelocity, "ApplyLocally did not write DesiredVelocity");
        }

        [UnityTest]
        public IEnumerator PlayerController_Capture_WithoutGround_UsesStandHeightFallback()
        {
            MakeTestCamera();
            var go = MakeCharacter("Floating", new Vector3(0f, 6f, 0f), 0f, armed: false);
            var r = go.GetComponent<ActiveRagdoll>();
            var pc = go.AddComponent<PlayerController>();
            pc.ApplyLocally = false;
            yield return null; // one Update: capture
            yield return null;
            Debug.Log($"[TEST] Capture without ground: HasGround {r.HasGround}, pelvis y {r.Pelvis.position.y:F3}, " +
                      $"intent HasAim {pc.Intent.HasAim} AimPoint {pc.Intent.AimPoint:F3}");
            Assert.IsFalse(r.HasGround, "Test setup: the character should be too high to see ground");
            Assert.IsTrue(pc.Intent.HasAim, "Cursor ray missed the fallback plane");
            Assert.AreEqual(r.Pelvis.position.y - r.StandHeight, pc.Intent.AimPoint.y, 1e-3f, "Aim plane is not at pelvis - StandHeight");
            Assert.AreEqual(pc.AimPoint, pc.Intent.AimPoint, "AimPoint property and intent differ");
        }
    }
}
