using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The kick, and what a kicked body or crate runs into (Thrown): walls, other bodies, people.</summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>A kicker at the origin facing +z and a target <paramref name="distance"/> in front, both settled.</summary>
        IEnumerator KickSetup(float distance, Faction targetSide, System.Action<Fighter, Fighter, Presses> ready, bool armedTarget = true)
        {
            var kicker = MakeCharacter("Kicker", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, distance), 180f, targetSide, armed: armedTarget);
            var keys = Drive(kicker);
            keys.FaceTo = target;
            yield return Wait(1.2f);
            ready(kicker, target, keys);
        }

        static Health LastAttackerOf(Fighter f, System.Action<Health> got) { f.Health.Damaged += (hit, d) => got(hit.Attacker != null ? hit.Attacker.GetComponent<Health>() : null); return f.Health; }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_PushesWhoIsInFront_TakesPoise_HurtsLittle_AndIsTheKickersBlow()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            Health by = null;
            LastAttackerOf(target, h => by = h);
            var from = target.Position;
            float hp = target.Health.Current;
            keys.Kick();
            int frame = Time.frameCount;
            yield return null;
            var moves = kicker.Go.GetComponent<PlayerMoves>();
            Assert.AreEqual(1, moves.Kicks, "no kick the frame it was pressed");
            yield return Wait(0.3f);
            Assert.AreEqual(1, moves.KicksLanded, "the kick met nobody");
            float poise = target.Health.Poise;
            float lost = hp - target.Health.Current;
            float peakLeg = 0f;
            yield return Wait(1.5f);
            float flew = Level(target.Position, from);
            Debug.Log($"[Moves] kick on a standing body: it went {N(flew)} m, lost {N(lost)} health, poise {N(poise)}");
            Assert.That(lost, Is.InRange(1f, 8f), "a kick hurts little");
            Assert.AreEqual(kicker.Health, by, "the kick is not the kicker's");
            Assert.That(poise, Is.LessThan(0.85f));
            Assert.That(flew, Is.InRange(0.9f, 3.5f), "how far a kick drives a body on a bare floor");
            AssertNoErrors(nameof(Kick_PushesWhoIsInFront_TakesPoise_HurtsLittle_AndIsTheKickersBlow));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_BreaksAGuard_AndCutsAWindUpShort()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            Assert.IsFalse(target.Arm.GuardBroken);
            keys.Kick();
            yield return Wait(0.3f);
            Assert.IsTrue(target.Arm.GuardBroken, "a kick did not break the guard");
            yield return Wait(3f);

            // Winding up: a kick pressed as the swing begins lands (0.14 s) before the blade is live (a cut: about 0.24 s).
            var k2 = MakeCharacter("Kicker 2", new Vector3(10f, 0f, 0f), 0f, Faction.Players);
            var t2 = MakeCharacter("Swinger", new Vector3(10f, 0f, 1.1f), 180f, Faction.Undead);
            var keys2 = Drive(k2);
            keys2.FaceTo = t2;
            var tkeys = Drive(t2);
            tkeys.FaceTo = k2;
            yield return Wait(1.2f);
            tkeys.Attack = true;
            for (int i = 0; i < 90 && !t2.Arm.Swing.IsSwinging; i++) yield return null;
            Assert.IsTrue(t2.Arm.Swing.WindingUp, "no wind-up");
            float dist = Level(t2.Position, k2.Position);
            keys2.Kick();
            bool cut = false;
            for (int i = 0; i < 30; i++) { yield return null; if (!t2.Arm.Swing.IsSwinging) { cut = true; break; } if (t2.Arm.Swing.IsLive) break; }
            Debug.Log($"[Moves] kick on a wind-up at {N(dist)} m: cut short {cut}");
            Assert.IsTrue(cut, "the wind-up went on into a live blow");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_IntoAWall_IsASlam_DamageBySpeed_CreditedToTheKicker()
        {
            // The wall's face 1.1 m behind the target.
            MakeBox("Wall", new Vector3(0f, 1.25f, 1.1f + 1.1f + 0.25f), new Vector3(6f, 2.5f, 0.5f), loose: false);
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            Health by = null;
            LastAttackerOf(target, h => by = h);
            float hp = target.Health.Current;
            keys.Kick();
            yield return Wait(1.5f);
            var thrown = target.Go.GetComponent<Thrown>();
            Assert.IsNotNull(thrown);
            Debug.Log($"[Moves] kick into a wall 1.1 m behind: slams {thrown.Slams} at {N(thrown.LastSlamSpeed)} m/s, slam damage {N(thrown.LastSlamDamage)}, all lost {N(hp - target.Health.Current)}, limp {target.Ragdoll.IsLimp}");
            Assert.AreEqual(1, thrown.Slams, "no slam");
            Assert.That(thrown.LastSlamDamage, Is.GreaterThan(MoveTuning.SlamBaseDamage - 0.5f));
            Assert.That(thrown.LastSlamDamage, Is.LessThanOrEqualTo(MoveTuning.SlamMaxDamage));
            Assert.AreEqual(kicker.Health, by, "the slam is not the kicker's");
            AssertNoErrors(nameof(Kick_IntoAWall_IsASlam_DamageBySpeed_CreditedToTheKicker));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_AFriendIntoAWall_PushesIt_ButDoesNotHurtIt()
        {
            MakeBox("Wall", new Vector3(0f, 1.25f, 1.1f + 1.1f + 0.25f), new Vector3(6f, 2.5f, 0.5f), loose: false);
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Players, (a, b, k) => { kicker = a; target = b; keys = k; });
            float hp = target.Health.Current;
            var from = target.Position;
            keys.Kick();
            yield return Wait(1.5f);
            var thrown = target.Go.GetComponent<Thrown>();
            Debug.Log($"[Moves] kick a friend into a wall: moved {N(Level(target.Position, from))} m, slams {(thrown != null ? thrown.Slams : 0)}, health {N(target.Health.Current)}");
            Assert.AreEqual(hp, target.Health.Current, "a friend was hurt");
            Assert.That(Level(target.Position, from), Is.GreaterThan(0.5f), "a friend is still pushed");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_ABodyIntoAnother_KnocksTheOtherOffBalance()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            var other = MakeCharacter("Behind", new Vector3(0f, 0f, 2.1f), 180f, Faction.Undead);
            yield return Wait(1f);
            Health by = null;
            LastAttackerOf(other, h => by = h);
            float poise = other.Health.Poise;
            var from = other.Position;
            keys.Kick();
            yield return Wait(1.5f);
            Debug.Log($"[Moves] kick one into another: the other moved {N(Level(other.Position, from))} m, poise {N(poise)} -> {N(other.Health.Poise)}, struck by {(by != null ? by.name : "nobody")}");
            Assert.That(Level(other.Position, from), Is.GreaterThan(0.3f), "the other did not move");
            Assert.AreEqual(kicker.Health, by, "the knock is not the kicker's");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_ACrate_FliesAndHurtsWhomItHits_TheKickersBlow()
        {
            var crate = MakeBox("Crate", new Vector3(0f, 0.3f, 0.95f), new Vector3(0.6f, 0.6f, 0.6f), loose: true);
            var kicker = MakeCharacter("Kicker", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 3f), 180f, Faction.Undead);
            var keys = Drive(kicker);
            keys.FacePoint = new Vector3(0f, 0f, 10f);
            yield return Wait(1.2f);
            Health by = null;
            LastAttackerOf(target, h => by = h);
            float hp = target.Health.Current;
            var at = crate.transform.position;
            keys.Kick();
            float fastest = 0f;
            var rb = crate.GetComponent<Rigidbody>();
            for (int i = 0; i < 90; i++) { fastest = Mathf.Max(fastest, rb.linearVelocity.magnitude); yield return null; }
            Debug.Log($"[Moves] kicked crate: fastest {N(fastest)} m/s, went {N(Level(crate.transform.position, at))} m, target lost {N(hp - target.Health.Current)}");
            Assert.That(fastest, Is.InRange(3f, MoveTuning.MaxThrowSpeed + 0.5f));
            Assert.That(hp - target.Health.Current, Is.GreaterThan(MoveTuning.CrateBaseDamage * 0.5f), "the crate did not hurt");
            Assert.AreEqual(kicker.Health, by);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_CannotBeSpammed()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(5f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            for (int i = 0; i < 10; i++) { keys.Kick(); yield return Wait(0.2f); }
            var moves = kicker.Go.GetComponent<PlayerMoves>();
            Debug.Log($"[Moves] ten presses in 2 s: {moves.Kicks} kicks");
            Assert.AreEqual(1, moves.Kicks, "one kick every 2.2 s");
        }
    }
}
