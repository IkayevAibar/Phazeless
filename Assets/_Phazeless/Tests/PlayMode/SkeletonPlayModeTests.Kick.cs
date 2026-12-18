using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The kick, and what a kicked body or crate runs into (Thrown): walls, other bodies, people. Since
    /// 19 December none of it does damage (Aibar: a small push, not one more source of damage).
    /// </summary>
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

        /// <summary>Counts every hit that lands on <paramref name="f"/>, whatever did it.</summary>
        static System.Func<int> HitsOn(Fighter f) { int n = 0; f.Health.Damaged += (hit, d) => n++; return () => n; }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_PushesWhoIsInFront_ALittle_TakesSomePoise_AndDoesNoDamage()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            var hits = HitsOn(target);
            var from = target.Position;
            float hp = target.Health.Current;
            keys.Kick();
            yield return null;
            var moves = kicker.Go.GetComponent<PlayerMoves>();
            Assert.AreEqual(1, moves.Kicks, "no kick the frame it was pressed");
            yield return Wait(0.3f);
            Assert.AreEqual(1, moves.KicksLanded, "the kick met nobody");
            float poise = target.Health.Poise;
            yield return Wait(1.5f);
            float flew = Level(target.Position, from);
            Debug.Log($"[Moves] kick on a standing body: it went {N(flew)} m, lost {N(hp - target.Health.Current)} health, {hits()} hit(s), poise {N(poise)}, limp {target.Ragdoll.IsLimp}");
            Assert.AreEqual(hp, target.Health.Current, "a kick hurt");
            Assert.AreEqual(0, hits(), "a kick landed a blow (even one of nothing)");
            Assert.That(poise, Is.LessThan(0.95f), "a kick shakes nobody");
            Assert.IsFalse(target.Ragdoll.IsLimp, "one kick felled a body");
            Assert.That(flew, Is.InRange(0.2f, 1.6f), "a kick is a small push: about a step on a bare floor");
            AssertNoErrors(nameof(Kick_PushesWhoIsInFront_ALittle_TakesSomePoise_AndDoesNoDamage));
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
        public IEnumerator Kick_IntoAWall_HurtsNothing_EvenAtFullSlamSpeed()
        {
            // The wall's face 0.6 m behind the target: the kick itself.
            MakeBox("Wall", new Vector3(0f, 1.25f, 1.1f + 0.6f + 0.25f), new Vector3(6f, 2.5f, 0.5f), loose: false);
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            var hits = HitsOn(target);
            float hp = target.Health.Current;
            keys.Kick();
            yield return Wait(1.5f);
            var thrown = target.Go.GetComponent<Thrown>();
            Debug.Log($"[Moves] kick towards a wall 0.6 m behind: slams {(thrown != null ? thrown.Slams : 0)} at {N(thrown != null ? thrown.LastSlamSpeed : 0f)} m/s, lost {N(hp - target.Health.Current)}");
            Assert.AreEqual(hp, target.Health.Current, "a kick towards a wall hurt");

            // And driven into it as hard as a kick ever drove anything before 19 December (a card's
            // kick did 7 m/s): a slam, a stagger, no damage, not felled; still the kicker's account.
            yield return Wait(2f);
            int slams = thrown != null ? thrown.Slams : 0;
            PlayerMoves.Throw(target.Health, Vector3.forward * MoveTuning.MaxThrowSpeed, MoveTuning.KickShoveSeconds, kicker.Health);
            Assert.AreEqual(kicker.Health, Thrown.ByOf(target.Health), "the throw is not on the kicker's account");
            yield return Wait(1.2f);
            thrown = target.Go.GetComponent<Thrown>();
            Debug.Log($"[Moves] thrown into the wall at {MoveTuning.MaxThrowSpeed} m/s: slams {thrown.Slams - slams} at {N(thrown.LastSlamSpeed)} m/s, lost {N(hp - target.Health.Current)}, {hits()} hit(s), limp {target.Ragdoll.IsLimp}");
            Assert.AreEqual(slams + 1, thrown.Slams, "no slam");
            Assert.That(thrown.LastSlamSpeed, Is.GreaterThan(MoveTuning.SlamMinSpeed));
            Assert.AreEqual(hp, target.Health.Current, "a slam hurt");
            Assert.AreEqual(0, hits(), "a slam landed a blow");
            AssertNoErrors(nameof(Kick_IntoAWall_HurtsNothing_EvenAtFullSlamSpeed));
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
            Assert.That(Level(target.Position, from), Is.GreaterThan(0.15f), "a friend is still pushed");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_ABodyThrownIntoAnother_KnocksTheOtherOffBalance_ButHurtsNeither()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            var other = MakeCharacter("Behind", new Vector3(0f, 0f, 2.1f), 180f, Faction.Undead);
            yield return Wait(1f);
            var hitsOther = HitsOn(other);
            var hitsTarget = HitsOn(target);
            float poise = other.Health.Poise;
            var from = other.Position;
            // Fast enough to knock (a kick alone hardly is any more): as a kick would mark it.
            PlayerMoves.Throw(target.Health, Vector3.forward * 5f, MoveTuning.KickShoveSeconds, kicker.Health);
            yield return Wait(1.5f);
            Debug.Log($"[Moves] one thrown into another: the other moved {N(Level(other.Position, from))} m, poise {N(poise)} -> {N(other.Health.Poise)}, hits on the other {hitsOther()}, on the thrown {hitsTarget()}");
            Assert.That(Level(other.Position, from), Is.GreaterThan(0.3f), "the other did not move");
            Assert.AreEqual(0, hitsOther() + hitsTarget(), "a body into a body hurt");
            Assert.AreEqual(100f, other.Health.Current);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Kick_ACrate_Flies_ButHurtsNobody()
        {
            var crate = MakeBox("Crate", new Vector3(0f, 0.3f, 0.95f), new Vector3(0.6f, 0.6f, 0.6f), loose: true);
            var kicker = MakeCharacter("Kicker", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 2.6f), 180f, Faction.Undead);
            var keys = Drive(kicker);
            keys.FacePoint = new Vector3(0f, 0f, 10f);
            yield return Wait(1.2f);
            var hits = HitsOn(target);
            var at = crate.transform.position;
            keys.Kick();
            float fastest = 0f;
            var rb = crate.GetComponent<Rigidbody>();
            for (int i = 0; i < 90; i++) { fastest = Mathf.Max(fastest, rb.linearVelocity.magnitude); yield return null; }
            Debug.Log($"[Moves] kicked crate: fastest {N(fastest)} m/s, went {N(Level(crate.transform.position, at))} m, target hits {hits()}");
            Assert.That(fastest, Is.InRange(1.5f, MoveTuning.MaxThrowSpeed + 0.5f), "the crate did not fly");
            Assert.AreEqual(0, hits(), "a kicked crate hurt");
            Assert.AreEqual(100f, target.Health.Current);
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
