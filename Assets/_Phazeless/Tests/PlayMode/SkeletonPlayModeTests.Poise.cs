using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The attack gate (SwordArmController.AttackMinStrength: no attack while a hit still has the
    /// body shaken) and the rebound (Sword.ReboundMinSeconds / ReboundMaxSeconds: a live blow on
    /// another character's sword leaves the attacker's blade harmless and its arm weak for a
    /// moment). Same fixture as SkeletonPlayModeTests. Every blow on a body or a blade in here is
    /// a real collision; the stagger of an attacker is a real hit through Health.ApplyHit (what
    /// a blade calls), so that it lands at a chosen moment of a swing.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        // ------------------------------------------------------------------ helpers

        /// <summary>Holds Attack (or Block) and faces <paramref name="whom"/>; the test moves the aim (AimTarget) itself.</summary>
        static System.Func<float, CharacterIntent> Hold(Fighter who, Fighter whom, bool attack, bool block = false) =>
            dt => new CharacterIntent { Attack = attack, Block = block, HasAim = true, AimPoint = whom.Position };

        /// <summary>A hit on the chest of <paramref name="who"/> worth this fraction of its health: what a blow does to the body (Health.React).</summary>
        /// Healed first (Revive) if the hit would kill it: the tests hit the same body many times.
        static void HitChest(Fighter who, float fraction)
        {
            float damage = fraction * who.Health.MaxHealth;
            if (who.Health.Current <= damage + 1f) who.Health.Revive();
            who.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = damage, Point = who.Position });
        }

        /// <summary>Strength cap Health gives a hit of this fraction of MaxHealth (below the knockdown).</summary>
        static float CapOf(Health h, float fraction) =>
            Mathf.Lerp(h.LightStaggerCap, h.HeavyStaggerCap, fraction / h.KnockdownFraction);

        /// <summary>Swing the aim to <paramref name="aim"/> and hold it there for <paramref name="seconds"/> (game time).</summary>
        /// <summary>
        /// The time so many seconds from now, less half a physics step. Without that a cut of 0.6 s
        /// lasted 36 steps or 37, as the last digit of the clock would have it, and so on when in the
        /// whole suite the test happened to run; a fight of ten cuts went one of several ways by it.
        /// </summary>
        static double EndOf(float seconds) => Time.timeAsDouble + seconds - 0.5 * Time.fixedDeltaTime;

        static IEnumerator CutTo(Fighter who, Vector2 aim, float seconds, System.Action eachFrame = null)
        {
            double end = EndOf(seconds);
            while (Time.timeAsDouble < end)
            {
                who.Arm.AimTarget = aim;
                yield return null;
                eachFrame?.Invoke();
            }
        }

        /// <summary>
        /// Counts, on one sword, the physics steps in which its live blade met something at the
        /// speed of a blow (MinHitSpeed, with a real impulse): another sword, or anything that is
        /// not a character (a wall, a crate, the floor).
        /// </summary>
        sealed class ClashSpy : MonoBehaviour
        {
            public Sword Sword;
            public int SwordSteps, ThingSteps;
            public float MaxSwordSpeed, MaxThingSpeed;
            public readonly List<double> SwordTimes = new List<double>();
            /// <summary>Clashes and blows in the order they were reported: the number of the last, and those of the clashes.</summary>
            public int Reported;
            public readonly List<int> SwordOrder = new List<int>();
            float _lastSword = -1f, _lastThing = -1f;

            void OnCollisionEnter(Collision c) => Count(c);
            void OnCollisionStay(Collision c) => Count(c);

            void Count(Collision c)
            {
                if (Sword == null || !Sword.CanDamage) return;
                if (c.impulse.sqrMagnitude < Sword.MinHitImpulse * Sword.MinHitImpulse) return;
                var otherBody = c.rigidbody;
                var other = otherBody != null ? otherBody.GetComponent<Sword>() : null;
                float speed = 0f;
                bool character = false;
                for (int i = 0; i < c.contactCount; i++)
                {
                    var contact = c.GetContact(i);
                    var mine = contact.thisCollider;
                    var theirs = contact.otherCollider;
                    if (mine == null || theirs == null) continue;
                    if (mine.attachedRigidbody != Sword.Body) { var t = mine; mine = theirs; theirs = t; }
                    if (mine != Sword.Blade) continue;
                    if (Health.TryFind(theirs, out _, out _)) character = true;
                    var theirVelocity = other != null ? other.PointVelocityBeforeStep(contact.point)
                        : otherBody != null ? otherBody.GetPointVelocity(contact.point) : Vector3.zero;
                    speed = Mathf.Max(speed, (Sword.PointVelocityBeforeStep(contact.point) - theirVelocity).magnitude);
                }
                if (speed < Sword.MinHitSpeed) return;
                if (other != null)
                {
                    MaxSwordSpeed = Mathf.Max(MaxSwordSpeed, speed);
                    if (Time.fixedTime == _lastSword) return;
                    _lastSword = Time.fixedTime;
                    SwordSteps++;
                    SwordTimes.Add(Time.timeAsDouble);
                    SwordOrder.Add(++Reported);
                }
                else if (!character)
                {
                    MaxThingSpeed = Mathf.Max(MaxThingSpeed, speed);
                    if (Time.fixedTime == _lastThing) return;
                    _lastThing = Time.fixedTime;
                    ThingSteps++;
                }
            }
        }

        // ------------------------------------------------------------------ the attack gate

        sealed class StaggeredCutsResult
        {
            public int BlowsWhileShaken, BlowsInStaggeredCuts, BlowsAfterwards, LiveStepsWhileShaken;
            public float LowestStrength = 1f;
            public string Log;
        }

        // What the mechanic promises for the weakest clash: ReboundMinSeconds (0.2) and then the harmless
        // blend (TransitionTime, 0.25). It was 0.5, which a blow after a weak clash may rightly undercut.
        const double SoonAfterAClash = 0.45;

        /// <summary>
        /// An attacker cuts from side to side across a dummy that stands in its reach (the cuts
        /// land). For six cuts it is hit at the start of every cut (a quarter of its health: a
        /// stagger well short of a knockdown) and goes on cutting; then four cuts without being
        /// hit. Counts the blows it lands in each part, and any blow or live step while its
        /// Strength is below the gate.
        /// </summary>
        IEnumerator StaggeredCuts(float gate, StaggeredCutsResult r)
        {
            var attacker = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Players);
            var dummy = MakeCharacter("Dummy", new Vector3(0f, 0f, 1.4f), 180f, Faction.Neutral, armed: false);
            attacker.Arm.AttackMinStrength = gate;
            dummy.Health.MaxHealth = 100000f;    // so that it stands there for every cut
            const float fraction = 0.2f;         // cap 0.38: Strength back at the gate (0.8) 0.5 s later
            var ledger = new Ledger(attacker, dummy);
            attacker.Feed.Source = Hold(attacker, dummy, attack: true);
            float shakenGate = Mathf.Max(gate, attacker.Arm.MinStrength);
            yield return RunUntil(() => attacker.Arm.Sword.CanDamage, 3f);
            Assert.IsTrue(attacker.Arm.Sword.CanDamage, "the attacker never got into its attack");
            yield return CutTo(attacker, new Vector2(1f, 0.1f), 0.6f);

            // The arm decides CanDamage in its FixedUpdate, before the physics step in which the blade
            // could touch anything. A hit dealt from here (between steps) shows in CanDamage from the
            // next step on, so frames before that step are not looked at (in real time there can be
            // several). Once per physics step.
            float hitStep = -1f, seenStep = -1f;
            System.Action watch = () =>
            {
                float s = attacker.Ragdoll.Strength;
                r.LowestStrength = Mathf.Min(r.LowestStrength, s);
                if (Time.fixedTime <= hitStep || Time.fixedTime == seenStep) return;
                seenStep = Time.fixedTime;
                if (s < 0.8f && attacker.Arm.Sword.CanDamage) r.LiveStepsWhileShaken++;
            };
            int blowsAt(Fighter by) => ledger.Count(by, dummy);
            System.Action<HitInfo, Health, float> onBlow = (hit, target, final) =>
            {
                if (attacker.Ragdoll.Strength < 0.8f) r.BlowsWhileShaken++;
            };
            attacker.Arm.Sword.Hit += onBlow;

            int before = blowsAt(attacker);
            for (int cut = 0; cut < 6; cut++)
            {
                HitChest(attacker, fraction);
                hitStep = Time.fixedTime;
                yield return CutTo(attacker, cut % 2 == 0 ? new Vector2(-1f, -0.2f) : new Vector2(1f, 0.1f), 0.6f, watch);
            }
            r.BlowsInStaggeredCuts = blowsAt(attacker) - before;
            yield return Run(1.2f, watch); // Strength comes back (the attack stays held)
            before = blowsAt(attacker);
            for (int cut = 0; cut < 4; cut++)
                yield return CutTo(attacker, cut % 2 == 0 ? new Vector2(-1f, -0.2f) : new Vector2(1f, 0.1f), 0.6f);
            r.BlowsAfterwards = blowsAt(attacker) - before;
            attacker.Arm.Sword.Hit -= onBlow;
            r.Log = $"gate {N(gate)} (cap of each hit {N(CapOf(attacker.Health, fraction))}, shaken below {N(shakenGate)}): lowest strength {N(r.LowestStrength)}; " +
                    $"blows in the 6 cuts it was hit in {r.BlowsInStaggeredCuts}, of them with strength under 0.8 {r.BlowsWhileShaken}, live steps under 0.8 {r.LiveStepsWhileShaken}; " +
                    $"blows in the 4 cuts afterwards {r.BlowsAfterwards}; blows:{ledger.Describe(attacker)}";
            Debug.Log("[TEST] staggered cuts, " + r.Log);
            AssertNoErrors("staggered cuts");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator AttackGate_AnAttackerHitAtTheStartOfEachCut_DealsNoDamageUntilItHasRecovered()
        {
            var r = new StaggeredCutsResult();
            yield return StaggeredCuts(0.8f, r);
            Assert.AreEqual(0, r.LiveStepsWhileShaken, "the blade was live while the attacker was still shaken by a hit: " + r.Log);
            Assert.AreEqual(0, r.BlowsWhileShaken, "a shaken attacker landed a blow: " + r.Log);
            Assert.AreEqual(0, r.BlowsInStaggeredCuts, "an attacker hit at the start of every cut still landed blows: " + r.Log);
            Assert.That(r.BlowsAfterwards, Is.GreaterThanOrEqualTo(1), "the attacker landed nothing once it had recovered: " + r.Log);
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator AttackGate_Off_AnAttackerHitAtTheStartOfEachCut_StillDealsDamage()
        {
            // The control of the test above: without the gate (as before it existed) the same
            // hits do not stop the same cuts.
            var r = new StaggeredCutsResult();
            yield return StaggeredCuts(0f, r);
            Assert.That(r.BlowsWhileShaken, Is.GreaterThanOrEqualTo(1), "without the gate a shaken attacker landed nothing: the test above shows nothing: " + r.Log);
            Assert.That(r.BlowsInStaggeredCuts, Is.GreaterThanOrEqualTo(1), "without the gate the staggered cuts landed nothing: " + r.Log);
        }

        /// <summary>Seconds from a hit of this fraction of health until the held attack's blade is live again (-1: not within 5 s).</summary>
        static IEnumerator LockOut(Fighter who, float fraction, float[] result, int slot)
        {
            yield return RunUntil(() => who.Arm.Sword.CanDamage && who.Ragdoll.Strength >= 0.999f, 5f);
            Assert.IsTrue(who.Arm.Sword.CanDamage, "the attack is not live before the hit");
            double hitAt = Time.timeAsDouble;
            if (fraction > 0f) HitChest(who, fraction);
            else who.Ragdoll.SetLimp(true, who.Health.KnockdownMinSeconds); // a knockdown (what a hit of 30% does)
            // The arm sees the hit in its next FixedUpdate (in real time several frames may come first).
            yield return new WaitForFixedUpdate();
            yield return RunUntil(() => who.Arm.Sword.CanDamage, 6f);
            result[slot] = who.Arm.Sword.CanDamage ? (float)(Time.timeAsDouble - hitAt) : -1f;
            result[slot + 1] = who.Ragdoll.Strength;
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator AttackGate_LockOut_IsShortAfterALightHit_LongerAfterAHeavyOne_AndNothingWithTheGateOff()
        {
            var on = MakeCharacter("Gated", Vector3.zero, 0f, Faction.Players);
            var off = MakeCharacter("Ungated", new Vector3(6f, 0f, 0f), 0f, Faction.Players);
            off.Arm.AttackMinStrength = 0f;
            foreach (var f in new[] { on, off })
            {
                f.Health.MaxHealth = 100000f; // a fraction of this is the hit: never a death
                f.Feed.Source = dt => new CharacterIntent { Attack = true };
                f.Arm.AimTarget = new Vector2(0.3f, 0f);
            }
            const float light = 0.01f, heavy = 0.29f;
            var t = new float[12];
            yield return LockOut(on, light, t, 0);
            yield return LockOut(on, heavy, t, 2);
            yield return LockOut(on, 0f, t, 4);
            yield return LockOut(off, light, t, 6);
            yield return LockOut(off, heavy, t, 8);
            yield return LockOut(off, 0f, t, 10);
            var h = on.Health;
            float lightCap = CapOf(h, light), heavyCap = CapOf(h, heavy);
            float recover = on.Ragdoll.RecoverTime, blend = on.Arm.TransitionTime;
            Debug.Log($"[TEST] attack gate lock-out (gate {N(on.Arm.AttackMinStrength)}, RecoverTime {N(recover)} s, blend {N(blend)} s): " +
                      $"light hit (cap {N(lightCap)}) {N(t[0], "F3")} s, strength then {N(t[1])}; heavy hit (cap {N(heavyCap)}) {N(t[2], "F3")} s, strength then {N(t[3])}; " +
                      $"knockdown of {N(h.KnockdownMinSeconds)} s {N(t[4], "F3")} s from the fall, strength then {N(t[5])}. " +
                      $"Gate off: light {N(t[6], "F3")} s, heavy {N(t[8], "F3")} s, knockdown {N(t[10], "F3")} s (strength then {N(t[11])})");
            // Strength climbs back linearly (RecoverTime from 0 to 1), then the attack begins afresh
            // with the harmless blend into the attack pose.
            float lightExpected = (on.Arm.AttackMinStrength - lightCap) * recover + blend;
            float heavyExpected = (on.Arm.AttackMinStrength - heavyCap) * recover + blend;
            Assert.That(t[0], Is.EqualTo(lightExpected).Within(0.12f), "lock-out after a light hit");
            Assert.That(t[2], Is.EqualTo(heavyExpected).Within(0.12f), "lock-out after a heavy hit");
            Assert.That(t[0], Is.LessThan(0.5f), "a light hit locks the attack out for too long");
            Assert.That(t[2], Is.LessThan(1.2f), "a heavy hit locks the attack out for seconds");
            Assert.That(t[1], Is.GreaterThanOrEqualTo(on.Arm.AttackMinStrength));
            Assert.That(t[3], Is.GreaterThanOrEqualTo(on.Arm.AttackMinStrength));
            Assert.That(t[5], Is.GreaterThanOrEqualTo(on.Arm.AttackMinStrength), "the attack was back after a knockdown before the gate");
            Assert.That(t[4], Is.GreaterThan(t[10] + 0.15f), "after a knockdown the gate added nothing");
            // Without the gate a hit short of a knockdown does not break off the attack at all.
            Assert.That(t[6], Is.LessThan(0.05f), "gate off: a light hit broke off the attack");
            Assert.That(t[8], Is.LessThan(0.05f), "gate off: a heavy hit broke off the attack");
            AssertNoErrors("attack gate lock-out");
        }

        // ------------------------------------------------------------------ the rebound

        sealed class ClashResult
        {
            public int Rebounds, ClashSteps, BlowsOnBody, BlowsSoonAfterAClash, Cuts;
            public float LongestRebound, ShortestRebound = float.MaxValue;
            public bool HarmlessThroughout = true;
            public string Log;
        }

        /// <summary>
        /// An attacker cuts from side to side, at chest height, across a defender that stands
        /// in its reach and holds Block: the attacker's blade meets the blocking blade. Every
        /// time it does, the attacker at once cuts back the other way and low, at the body (the
        /// "following immediate blow"). Counts clashes, rebounds and blows on the body, and the
        /// blows that land within <see cref="SoonAfterAClash"/> of a clash.
        /// </summary>
        IEnumerator ClashCuts(bool rebound, ClashResult r)
        {
            var attacker = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Players);
            var defender = MakeCharacter("Defender", new Vector3(0f, 0f, 1.4f), 180f, Faction.Players);
            if (!rebound) attacker.Arm.Sword.ReboundMaxSeconds = 0f;
            defender.Health.MaxHealth = 100000f;
            var ledger = new Ledger(attacker, defender);
            var sword = attacker.Arm.Sword;
            var spy = sword.gameObject.AddComponent<ClashSpy>();
            spy.Sword = sword;
            // A rebound starts in a collision callback, after the step's FixedUpdate: CanDamage still
            // says true until the arm's next FixedUpdate (the Sword refuses to hurt meanwhile).
            float reboundStep = -1f;
            System.Action check = () => { if (sword.IsRebounding && sword.CanDamage && Time.fixedTime > reboundStep) r.HarmlessThroughout = false; };
            sword.Rebounded += (other, speed, seconds) =>
            {
                r.Rebounds++;
                reboundStep = Time.fixedTime;
                r.LongestRebound = Mathf.Max(r.LongestRebound, seconds);
                r.ShortestRebound = Mathf.Min(r.ShortestRebound, seconds);
            };
            var blowTimes = new List<(double At, int Order)>();
            sword.Hit += (hit, target, final) =>
            {
                blowTimes.Add((Time.timeAsDouble, ++spy.Reported));
                if (sword.IsRebounding) r.HarmlessThroughout = false;
            };
            defender.Feed.Source = Hold(defender, attacker, attack: false, block: true);
            attacker.Feed.Source = Hold(attacker, defender, attack: true);
            yield return RunUntil(() => sword.CanDamage && defender.Arm.State == SwordArmState.Block, 3f);
            yield return CutTo(attacker, new Vector2(1f, 0.3f), 0.6f);

            var high = new[] { new Vector2(-1f, 0.3f), new Vector2(1f, 0.3f) };
            var low = new[] { new Vector2(1f, -0.6f), new Vector2(-1f, -0.6f) };
            for (int cut = 0; cut < 10; cut++)
            {
                r.Cuts++;
                int clashes = spy.SwordSteps;
                // The cut across the blocking blade, until it meets it (or is over).
                double end = EndOf(0.6f);
                while (Time.timeAsDouble < end && spy.SwordSteps == clashes)
                {
                    attacker.Arm.AimTarget = high[cut % 2];
                    yield return null;
                    check();
                }
                if (spy.SwordSteps == clashes) { yield return CutTo(attacker, high[(cut + 1) % 2], 0.6f); continue; }
                // Met it: straight back the other way, low, at the body.
                yield return CutTo(attacker, low[cut % 2], 0.6f, check);
                yield return CutTo(attacker, high[(cut + 1) % 2], 0.5f);
            }
            r.ClashSteps = spy.SwordSteps;
            r.BlowsOnBody = ledger.Count(attacker, defender);
            // In one physics step the blade may meet the body and the other blade both, and Unity reports
            // the two in an order of its own. A blow reported before the clash of its step came before it:
            // nothing had stopped the blade yet. One reported after the clash counts, if no time at all
            // has passed: the rule is that from the clash on the blade is harmless.
            foreach (var b in blowTimes)
                for (int i = 0; i < spy.SwordTimes.Count; i++)
                    if (b.Order > spy.SwordOrder[i] && b.At - spy.SwordTimes[i] <= SoonAfterAClash) { r.BlowsSoonAfterAClash++; break; }
            r.Log = $"rebound {(rebound ? "on" : "off")}: {r.Cuts} cuts, {r.ClashSteps} step(s) with the blade on the blocking blade (up to {N(spy.MaxSwordSpeed, "F1")} m/s), " +
                    $"{r.Rebounds} rebound(s) of {N(r.ShortestRebound == float.MaxValue ? 0f : r.ShortestRebound)}-{N(r.LongestRebound)} s; blows on the defender {r.BlowsOnBody} for {N(ledger.Sum(attacker, defender), "F1")}, " +
                    $"{r.BlowsSoonAfterAClash} of them within {N(SoonAfterAClash)} s of a clash; blade live while rebounding: {!r.HarmlessThroughout}; blows:{ledger.Describe(attacker)}";
            Debug.Log("[TEST] blade on blade, " + r.Log);
            AssertNoErrors("blade on blade");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Rebound_ABlowOnABlockingBlade_LeavesTheAttackerHarmless_ItsNextBlowOnTheBodyDealsNothing()
        {
            var r = new ClashResult();
            yield return ClashCuts(true, r);
            Assert.That(r.ClashSteps, Is.GreaterThanOrEqualTo(3), "the attacker's blade hardly met the blocking blade: the test shows nothing: " + r.Log);
            Assert.That(r.Rebounds, Is.GreaterThanOrEqualTo(3), "a live blow on a blocking blade did not rebound: " + r.Log);
            Assert.IsTrue(r.HarmlessThroughout, "the blade was live while it rebounded: " + r.Log);
            Assert.AreEqual(0, r.BlowsSoonAfterAClash, "a blow right after a blow on the blocking blade still hurt: " + r.Log);
            Assert.That(r.ShortestRebound, Is.GreaterThanOrEqualTo(0.2f - 1e-4f));
            Assert.That(r.LongestRebound, Is.LessThanOrEqualTo(0.5f + 1e-4f));
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Rebound_Off_ABlowOnABlockingBlade_CostsNothing_TheNextBlowOnTheBodyHurts()
        {
            // The control of the test above: as before the rebound existed.
            var r = new ClashResult();
            yield return ClashCuts(false, r);
            Assert.That(r.ClashSteps, Is.GreaterThanOrEqualTo(3), "the attacker's blade hardly met the blocking blade: the test shows nothing: " + r.Log);
            Assert.AreEqual(0, r.Rebounds, "a rebound with the rebound off: " + r.Log);
            Assert.That(r.BlowsSoonAfterAClash, Is.GreaterThanOrEqualTo(1), "without the rebound no blow landed right after a blow on the blade: the test above shows nothing: " + r.Log);
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Rebound_NotFromAWall_ACrate_TheFloor_OrABody()
        {
            // The attacker cuts across a wall, then a loose crate, then a dummy's body, hard
            // enough to count as blows; none of it is another sword, so no rebound, ever.
            var attacker = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Players);
            attacker.Health.MaxHealth = 100000f;
            var sword = attacker.Arm.Sword;
            var spy = sword.gameObject.AddComponent<ClashSpy>();
            spy.Sword = sword;
            int rebounds = 0, reboundingSteps = 0;
            sword.Rebounded += (o, s, t) => rebounds++;
            attacker.Feed.Source = dt => new CharacterIntent { Attack = true, HasAim = true, AimPoint = new Vector3(0f, 0f, 6f) };
            yield return RunUntil(() => sword.CanDamage, 3f);
            System.Action watch = () => { if (sword.IsRebounding) reboundingSteps++; };

            IEnumerator Sweep()
            {
                for (int cut = 0; cut < 4; cut++)
                    yield return CutTo(attacker, cut % 2 == 0 ? new Vector2(-1f, -0.3f) : new Vector2(1f, 0.2f), 0.6f, watch);
                yield return CutTo(attacker, new Vector2(0f, -1f), 0.5f, watch); // down into the floor
                yield return CutTo(attacker, new Vector2(1f, 0.2f), 0.6f, watch);
            }

            var wall = MakeBox("Wall", new Vector3(0f, 1f, 1.05f), new Vector3(4f, 2f, 0.3f), loose: false);
            yield return Sweep();
            int wallSteps = spy.ThingSteps;
            Object.Destroy(wall);
            yield return null;
            Physics.SyncTransforms();
            var crate = MakeBox("Crate", new Vector3(0.1f, 0.45f, 0.95f), new Vector3(0.9f, 0.9f, 0.6f), loose: true);
            yield return Sweep();
            int crateSteps = spy.ThingSteps - wallSteps;
            Object.Destroy(crate);
            yield return null;
            var dummy = MakeCharacter("Dummy", new Vector3(0f, 0f, 1.4f), 180f, Faction.Neutral, armed: false);
            dummy.Health.MaxHealth = 100000f;
            var ledger = new Ledger(attacker, dummy);
            yield return Sweep();
            Debug.Log($"[TEST] rebound from things: steps with the live blade on the wall at blow speed {wallSteps}, on the crate {crateSteps} (up to {N(spy.MaxThingSpeed, "F1")} m/s), " +
                      $"blows on the dummy {ledger.Count(attacker, dummy)}; rebounds {rebounds}, steps rebounding {reboundingSteps}, steps on another sword {spy.SwordSteps}");
            Assert.That(wallSteps, Is.GreaterThanOrEqualTo(1), "the blade never struck the wall: the test shows nothing");
            Assert.That(crateSteps, Is.GreaterThanOrEqualTo(1), "the blade never struck the crate: the test shows nothing");
            Assert.That(ledger.Count(attacker, dummy), Is.GreaterThanOrEqualTo(1), "the blade never struck the dummy: the test shows nothing");
            Assert.AreEqual(0, spy.SwordSteps);
            Assert.AreEqual(0, rebounds, "a blow on a wall, a crate, the floor or a body rebounded");
            Assert.AreEqual(0, reboundingSteps);
            AssertNoErrors("rebound from things");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Rebound_NotFromTwoSwordsResting_OneAgainstTheOther()
        {
            // Two characters face to face, close, both in Block: their blades lie against each
            // other for seconds. Then one holds Attack with the aim still, its blade live against
            // the other's: a touch, not a blow. No rebound.
            var a = MakeCharacter("A", Vector3.zero, 0f, Faction.Players);
            var b = MakeCharacter("B", new Vector3(0.25f, 0f, 1.0f), 180f, Faction.Players);
            var swordA = a.Arm.Sword;
            int rebounds = 0, touchSteps = 0;
            swordA.Rebounded += (o, s, t) => rebounds++;
            b.Arm.Sword.Rebounded += (o, s, t) => rebounds++;
            var touching = swordA.gameObject.AddComponent<TouchCounter>();
            touching.Other = b.Arm.Sword.Body;
            a.Feed.Source = Hold(a, b, attack: false, block: true);
            b.Feed.Source = Hold(b, a, attack: false, block: true);
            yield return Run(2f);
            a.Feed.Source = Hold(a, b, attack: true);
            a.Arm.AimTarget = new Vector2(-0.3f, 0.2f);
            yield return Run(3f, () => { if (touching.Touching) touchSteps++; });
            Debug.Log($"[TEST] resting blades: frames with the blades touching while A's was live {touchSteps}, touches in all {touching.Steps}; rebounds {rebounds}; A live {swordA.CanDamage}");
            Assert.That(touching.Steps, Is.GreaterThanOrEqualTo(10), "the blades never rested against each other: the test shows nothing");
            Assert.AreEqual(0, rebounds, "two blades resting against each other rebounded");
            AssertNoErrors("resting blades");
        }

        /// <summary>Counts physics steps in which this sword touches the given body.</summary>
        sealed class TouchCounter : MonoBehaviour
        {
            public Rigidbody Other;
            public int Steps;
            public bool Touching => Time.fixedTime - _last < 0.05f;
            float _last = -1f;
            void OnCollisionStay(Collision c) => Count(c);
            void OnCollisionEnter(Collision c) => Count(c);
            void Count(Collision c)
            {
                if (c.rigidbody != Other || Time.fixedTime == _last) return;
                _last = Time.fixedTime;
                Steps++;
            }
        }

        // ------------------------------------------------------------------ the skeleton

        sealed class WindUpResult
        {
            public bool CutMade;
            public int BlowsOfThatAttack;
            public string Log;
        }

        /// <summary>
        /// A skeleton walks up to a target that stands still and begins its attack; 0.15 s into
        /// the wind-up it is hit (a quarter of its health: a stagger short of a knockdown).
        /// Records whether that attack's cut was made and whether it landed.
        /// </summary>
        IEnumerator HitInTheWindUp(float brainMinStrength, float gate, WindUpResult r)
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
            target.Health.MaxHealth = 100000f;
            skeleton.Brain.MinStrength = brainMinStrength;
            skeleton.Arm.AttackMinStrength = gate;
            var ledger = new Ledger(skeleton, target);
            var brain = skeleton.Brain;
            target.Feed.Source = dt => new CharacterIntent { HasAim = true, AimPoint = skeleton.Position };
            yield return RunUntil(() => brain.Phase == SkeletonPhase.WindUp, 12f);
            Assert.AreEqual(SkeletonPhase.WindUp, brain.Phase, "the skeleton did not begin an attack");
            yield return Run(0.15f);
            Assert.AreEqual(SkeletonPhase.WindUp, brain.Phase, "the wind-up was over in 0.15 s: this test does not test what it is for");
            int cuts = brain.CutsMade, attacks = brain.AttacksStarted, blows = ledger.Count(skeleton, target);
            HitChest(skeleton, 0.2f);
            float lowest = 1f;
            yield return RunUntil(() => brain.AttacksStarted > attacks, 6f, () => lowest = Mathf.Min(lowest, skeleton.Ragdoll.Strength));
            // (Whatever the next attack does is not this attack's.)
            int nextAttackBlows = ledger.Count(skeleton, target);
            // It stops the moment the next attack begins: that one is still in its wind-up, so every cut counted is this attack's.
            r.CutMade = brain.CutsMade > cuts;
            r.BlowsOfThatAttack = nextAttackBlows - blows;
            r.Log = $"brain MinStrength {N(brainMinStrength)}, gate {N(gate)}: lowest strength {N(lowest)}, cut made {r.CutMade}, blows {r.BlowsOfThatAttack}, next attack begun {brain.AttacksStarted > attacks}, phase {brain.Phase}; blows:{ledger.Describe(skeleton)}";
            Debug.Log("[TEST] skeleton hit in its wind-up, " + r.Log);
            AssertNoErrors("skeleton hit in its wind-up");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Skeleton_HitInItsWindUp_DoesNotMakeThatCut()
        {
            // As it ships: the brain itself does nothing while staggered (MinStrength 0.8), and the arm is gated too.
            var r = new WindUpResult();
            yield return HitInTheWindUp(0.8f, 0.8f, r);
            Assert.IsFalse(r.CutMade, r.Log);
            Assert.AreEqual(0, r.BlowsOfThatAttack, r.Log);
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Skeleton_HitInItsWindUp_DoesNotMakeThatCut_EvenWithABrainThatIgnoresTheStagger_ThanksToTheGate()
        {
            // The arm's gate alone: a brain that goes on attacking while staggered does not get the cut either.
            var r = new WindUpResult();
            yield return HitInTheWindUp(0f, 0.8f, r);
            Assert.IsFalse(r.CutMade, r.Log);
            Assert.AreEqual(0, r.BlowsOfThatAttack, r.Log);
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Skeleton_HitInItsWindUp_WithNeitherTheBrainNorTheGateMinding_StillCuts()
        {
            // The control of the test above: with neither, the staggered skeleton cuts all the same.
            var r = new WindUpResult();
            yield return HitInTheWindUp(0f, 0f, r);
            Assert.IsTrue(r.CutMade, r.Log);
        }

        // ------------------------------------------------------------------ the measurement

        /// <summary>
        /// Not a test of a rule: the before and after of the balance problem in STATUS (a player
        /// who attacks non-stop beats a skeleton untouched; a player who stands still is killed).
        /// Runs both fights with both mechanisms on and with both off, over three skeleton seeds,
        /// and logs what happened. Asserts only that every fight came to an end.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Measure_NonStopAttackerAndStandingPlayer_AgainstOneSkeleton_WithAndWithoutTheGateAndTheRebound()
        {
            var lines = new List<string>();
            foreach (bool on in new[] { true, false })
            {
                for (int seed = 1; seed <= 3; seed++)
                {
                    var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f, seed);
                    var hunter = MakeCharacter("Hunter", new Vector3(0f, 0f, 4f), 180f, Faction.Players);
                    hunter.Health.RespawnDelay = 2f;
                    Configure(skeleton, on);
                    Configure(hunter, on);
                    var ledger = new Ledger(skeleton, hunter);
                    int rebounds = 0, deaths = 0;
                    hunter.Arm.Sword.Rebounded += (o, s, t) => rebounds++;
                    hunter.Health.Died += () => deaths++;
                    hunter.Feed.Source = Hunt(hunter, skeleton);
                    double began = Time.timeAsDouble;
                    yield return RunUntil(() => skeleton.Health.IsDead, 120f);
                    lines.Add($"{(on ? "ON " : "OFF")} duel seed {seed}: skeleton {(skeleton.Health.IsDead ? "dead" : "ALIVE")} after {N(Time.timeAsDouble - began)} s; " +
                              $"hunter hit {ledger.Count(skeleton, hunter)} time(s) for {N(ledger.Sum(skeleton, hunter), "F1")}, died {deaths}; hunter's blows {ledger.Count(hunter, skeleton)} for {N(ledger.Sum(hunter, skeleton), "F1")}; " +
                              $"skeleton attacks {skeleton.Brain.AttacksStarted}, cuts {skeleton.Brain.CutsMade}; hunter's rebounds {rebounds}");
                    Assert.IsTrue(skeleton.Health.IsDead, lines[lines.Count - 1]);
                    Object.Destroy(skeleton.Go);
                    Object.Destroy(hunter.Go);
                    yield return null;
                }
                {
                    var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
                    var player = MakeCharacter("Player", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
                    Configure(skeleton, on);
                    Configure(player, on);
                    var ledger = new Ledger(skeleton, player);
                    player.Feed.Source = dt => new CharacterIntent { HasAim = true, AimPoint = skeleton.Position };
                    double began = Time.timeAsDouble;
                    yield return RunUntil(() => player.Health.IsDead, 60f);
                    lines.Add($"{(on ? "ON " : "OFF")} standing player: {(player.Health.IsDead ? "dead" : "ALIVE")} after {N(Time.timeAsDouble - began)} s, {ledger.Count(skeleton, player)} blow(s)");
                    Assert.IsTrue(player.Health.IsDead, lines[lines.Count - 1]);
                    Object.Destroy(skeleton.Go);
                    Object.Destroy(player.Go);
                    yield return null;
                }
            }
            Debug.Log("[TEST] balance measurement:\n    " + string.Join("\n    ", lines));
            AssertNoErrors("balance measurement");
        }

        static void Configure(Fighter f, bool on)
        {
            if (on) return; // the defaults
            f.Arm.AttackMinStrength = 0f;
            f.Arm.Sword.ReboundMaxSeconds = 0f;
        }
    }
}
