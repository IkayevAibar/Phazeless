using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The dash (Space) and the kick (RMB) of the Committed mode, through the intent as a player's
    /// input reaches the body (CharacterIntentDriver.Apply -> PlayerMoves). Same fixture as
    /// SkeletonPlayModeTests. Distances are measured on the pelvis.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>The intent of a test character whose one-shots go out once, the frame after they are set.</summary>
        sealed class Presses
        {
            public Vector2 Move;
            public bool Attack, Run;
            public Fighter FaceTo;
            public Vector3? FacePoint;
            bool _dash, _kick;
            public void Dash() => _dash = true;
            public void Kick() => _kick = true;

            public System.Func<float, CharacterIntent> Source(Fighter who) => dt =>
            {
                var aim = FaceTo != null ? FaceTo.Position : FacePoint ?? who.Position + who.Ragdoll.FacingDirection * 3f;
                var i = new CharacterIntent { Move = Move, Run = Run, Attack = Attack, HasAim = true, AimPoint = aim, Dash = _dash, Kick = _kick };
                _dash = _kick = false;
                return i;
            };
        }

        static Presses Drive(Fighter who)
        {
            var p = new Presses();
            who.Feed.Source = p.Source(who);
            return p;
        }

        static float Level(Vector3 a, Vector3 b) { a.y = b.y = 0f; return Vector3.Distance(a, b); }

        static IEnumerator Wait(float seconds)
        {
            double end = EndOf(seconds);
            while (Time.timeAsDouble < end) yield return null;
        }

        static float Upright(Fighter f) => Vector3.Dot(f.Ragdoll.Part(BodyPartId.Chest).Body.rotation * Vector3.up, Vector3.up);

        // ------------------------------------------------------------------ dash

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Dash_GoesAbout3Metres_TheWayItWalks_BackwardsWhenStanding_AndStaysOnItsFeet()
        {
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            keys.FacePoint = new Vector3(0f, 0f, 10f);
            yield return Wait(1.5f); // settle

            // Walking right (+x), the dash goes right.
            var from = p.Position;
            keys.Move = new Vector2(1f, 0f);
            yield return null;
            keys.Dash();
            int frame = Time.frameCount;
            yield return null;
            var moves = p.Go.GetComponent<PlayerMoves>();
            Assert.IsNotNull(moves, "no PlayerMoves after a dash press");
            Assert.AreEqual(1, moves.Dashes, "the dash did not begin the frame it was pressed");
            float peak = 0f, lowest = 1f;
            for (int i = 0; i < 30; i++) { peak = Mathf.Max(peak, p.Ragdoll.HorizontalVelocity.magnitude); lowest = Mathf.Min(lowest, Upright(p)); yield return null; }
            keys.Move = Vector2.zero;
            yield return Wait(0.6f);
            var walked = p.Position - from;
            // Walking alone for 0.5 s covers about 1.1 m; the dash adds about 2.7.
            Debug.Log($"[Moves] dash while walking: {N(walked.x)} m along, {N(walked.z)} across, peak {N(peak)} m/s, chest up {N(lowest)}");
            Assert.That(walked.x, Is.InRange(2.8f, 4.6f), "a dash while walking right");
            Assert.That(Mathf.Abs(walked.z), Is.LessThan(0.6f));
            Assert.That(peak, Is.InRange(8f, 13.5f));
            Assert.IsFalse(p.Ragdoll.IsLimp, "it fell");
            Assert.That(lowest, Is.GreaterThan(0.75f), "it tipped over");

            // Standing still: backwards (it faces +z).
            keys.FacePoint = p.Position + new Vector3(0f, 0f, 10f);
            yield return Wait(2f);
            from = p.Position;
            keys.Dash();
            yield return Wait(0.9f);
            var back = p.Position - from;
            Debug.Log($"[Moves] dash standing: {N(back.z)} m along z (back), {N(back.x)} across");
            Assert.That(back.z, Is.InRange(-3.3f, -2.3f), "standing, the dash goes backwards");
            Assert.That(Mathf.Abs(back.x), Is.LessThan(0.5f));
            Assert.IsFalse(p.Ragdoll.IsLimp);
            AssertNoErrors(nameof(Dash_GoesAbout3Metres_TheWayItWalks_BackwardsWhenStanding_AndStaysOnItsFeet));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Dash_IntoAWall_StopsAtTheWall_NotThroughIt()
        {
            MakeBox("Wall", new Vector3(1.5f, 1.25f, 0f), new Vector3(0.5f, 2.5f, 6f), loose: false);
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            keys.FacePoint = new Vector3(0f, 0f, 10f);
            yield return Wait(1f);
            keys.Move = new Vector2(1f, 0f);
            keys.Dash();
            float furthest = 0f;
            for (int i = 0; i < 60; i++) { furthest = Mathf.Max(furthest, p.Position.x); yield return null; }
            keys.Move = Vector2.zero;
            yield return Wait(1f);
            Debug.Log($"[Moves] dash into a wall 1.25 m away (face): furthest pelvis x {N(furthest)}, limp {p.Ragdoll.IsLimp}");
            Assert.That(furthest, Is.LessThan(1.25f), "the body went into the wall");
            Assert.That(p.Position.x, Is.LessThan(1.25f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Dash_TwoCharges_ThenWait_TheyComeBack()
        {
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            yield return Wait(1f);
            for (int i = 0; i < 6; i++)
            {
                keys.Move = new Vector2(i % 2 == 0 ? 1f : -1f, 0f);
                keys.Dash();
                yield return Wait(0.4f);
            }
            var moves = p.Go.GetComponent<PlayerMoves>();
            // 2.4 s of pressing: two at once, then one more once a charge came back (1.8 s).
            Debug.Log($"[Moves] six presses in 2.4 s: {moves.Dashes} dashes, {moves.Charges} left");
            Assert.AreEqual(3, moves.Dashes);
            keys.Move = Vector2.zero;
            yield return Wait(3.7f);
            Assert.AreEqual(MoveTuning.DashCharges, moves.Charges, "the charges did not come back");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Dash_ABlowAtItsStart_MostlyPasses()
        {
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            yield return Wait(1f);
            float before = p.Health.Current;
            p.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 20f, Cutting = 20f, Point = p.Position });
            float plain = before - p.Health.Current;
            p.Health.Revive();
            yield return Wait(0.5f);
            keys.Move = new Vector2(1f, 0f);
            keys.Dash();
            yield return null;
            yield return new WaitForFixedUpdate();
            before = p.Health.Current;
            p.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 20f, Cutting = 20f, Point = p.Position });
            float dodged = before - p.Health.Current;
            yield return Wait(0.5f);
            before = p.Health.Current;
            p.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 20f, Cutting = 20f, Point = p.Position });
            float after = before - p.Health.Current;
            Debug.Log($"[Moves] a cut of 20: standing {N(plain)}, at the dash's start {N(dodged)}, after it {N(after)}");
            Assert.That(dodged, Is.EqualTo(plain * MoveTuning.DashProtectedTakes).Within(0.5f));
            Assert.That(after, Is.EqualTo(plain).Within(0.5f), "the protection lasted too long");
            Assert.AreEqual(1, p.Health.BlowsTurnedAside);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Dash_CallsOffAWindUp_ButWaitsForABlowInFlight()
        {
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            keys.FacePoint = new Vector3(0f, 0f, 10f);
            yield return Wait(1f);

            // Winding up: called off, the dash goes at once.
            keys.Attack = true;
            for (int i = 0; i < 60 && !p.Arm.Swing.IsSwinging; i++) yield return null;
            Assert.IsTrue(p.Arm.Swing.WindingUp, "no wind-up to call off");
            keys.Dash();
            yield return null;
            var moves = p.Go.GetComponent<PlayerMoves>();
            Assert.AreEqual(1, moves.Dashes, "the dash waited for a wind-up");
            Assert.IsFalse(p.Arm.Swing.IsSwinging, "the wind-up went on");
            keys.Attack = false;
            yield return Wait(1.5f);

            // A live blade: the press waits (buffered) and goes when the blow is done, if within the buffer.
            keys.Attack = true;
            for (int i = 0; i < 120 && !p.Arm.Swing.IsLive; i++) yield return null;
            Assert.IsTrue(p.Arm.Swing.IsLive, "no live blow");
            keys.Dash();
            yield return null;
            Assert.AreEqual(1, moves.Dashes, "a dash cut a live blow short");
            Assert.IsTrue(p.Arm.Swing.IsSwinging);
            keys.Attack = false;
            yield return Wait(1f);
            Debug.Log($"[Moves] after the blow: {moves.Dashes} dashes");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Dash_NotInTheFreeAimMode()
        {
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(p);
            yield return Wait(1f);
            var from = p.Position;
            keys.Dash();
            keys.Kick();
            yield return Wait(0.8f);
            Assert.IsNull(p.Go.GetComponent<PlayerMoves>());
            Assert.That(Level(p.Position, from), Is.LessThan(0.3f));
        }
    }
}
