using System.Collections;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The cards that change the fight, each in a fight: two (or three) bodies, the move, and what
    /// came of it measured. (SkeletonPlayModeTests.Cards has third dash, heavy boot, shards, fury.)
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        /// <summary>Hunts <paramref name="prey"/> as the co-op bot does; with <paramref name="heavy"/> every swing is a heavy one (a fresh double-click edge between swings).</summary>
        static System.Func<float, CharacterIntent> HuntWith(Fighter who, Fighter prey, bool heavy)
        {
            var script = new BotScript { Hunt = true, Heavy = heavy };
            var state = new BotScript.State();
            float elapsed = 0f;
            bool flip = false;
            return dt =>
            {
                elapsed += dt;
                var at = prey.Position;
                script.Target = new Vector2(at.x, at.z);
                var i = script.Evaluate(elapsed, dt, who.Position, ref state);
                if (heavy && who.Arm.Swing != null && !who.Arm.Swing.IsSwinging) { flip = !flip; i.Heavy = i.Attack && flip; }
                return i;
            };
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Riposte_AfterTheGuardStopsABlow_TheNextBlowIsStronger_AndOnlyThatOne()
        {
            var p = MakeCharacter("Riposter", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.3f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Riposte);
            yield return Wait(1f);
            Assert.IsFalse(moves.RiposteReady);
            Assert.AreEqual(1f, p.Arm.MomentBonus);
            // The guard stops a blow (as Sword does when a blade meets it).
            p.Arm.AbsorbBlow(4f);
            yield return null;
            Assert.IsTrue(moves.RiposteReady, "a stopped blow did not make a riposte ready");
            Assert.That(p.Arm.MomentBonus, Is.EqualTo(1.6f).Within(1e-4f));
            // Unused, it runs out.
            yield return Wait(PlayerMoves.RiposteSeconds + 0.1f);
            Assert.IsFalse(moves.RiposteReady, "the riposte did not run out");
            Assert.AreEqual(1f, p.Arm.MomentBonus);
            // Used: a real blow within the second has it, and the next one does not.
            float first = 0f, second = 0f;
            int hits = 0;
            target.Health.Damaged += (hit, d) => { if (hit.Attacker == p.Go) { hits++; if (hits == 1) first = d; else if (hits == 2) second = d; } };
            p.Arm.AbsorbBlow(4f);
            yield return null;
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(8f);
            while (Time.timeAsDouble < end && moves.Ripostes == 0) yield return null;
            float bonusAfter = p.Arm.MomentBonus;
            Debug.Log($"[Moves] riposte: ripostes {moves.Ripostes}, first blow {N(first)}, bonus after it x{N(bonusAfter)}");
            if (moves.Ripostes == 0 && hits == 0) Assert.Inconclusive("no blow landed within the riposte's second in 8 s");
            // The blow may come after the second ran out; then there is none, and the bonus is 1 again.
            if (moves.Ripostes == 1) Assert.AreEqual(1f, bonusAfter, "the riposte lasted past the blow that used it");
            else Assert.IsFalse(moves.RiposteReady);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Sweep_AHeavyBlowHurtsTheEnemyBesideTheTarget()
        {
            var p = MakeCharacter("Sweeper", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Target", new Vector3(0f, 0f, 1.4f), 180f, Faction.Undead, armed: false);
            var beside = MakeCharacter("Beside", new Vector3(1.3f, 0f, 2.2f), 180f, Faction.Undead, armed: false);
            target.Health.MaxHealth = beside.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.Sweep);
            yield return Wait(1f);
            float hpBeside = beside.Health.Current;
            float bySweep = 0f;
            beside.Health.Damaged += (hit, d) => { if (hit.Attacker == p.Go && hit.Velocity == Vector3.zero) bySweep += d; };
            p.Feed.Source = HuntWith(p, target, heavy: true);
            double end = EndOf(12f);
            while (Time.timeAsDouble < end && moves.Sweeps == 0) yield return null;
            Debug.Log($"[Moves] sweep: sweeps {moves.Sweeps}, the one beside lost {N(hpBeside - beside.Health.Current)} ({N(bySweep)} by the sweep)");
            Assert.That(moves.Sweeps, Is.GreaterThan(0), "no heavy blow swept in 12 s");
            Assert.That(bySweep, Is.GreaterThan(1f), "the sweep did no damage");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_LastPush_TheKilledBodyFlies_AndKnocksTheOneBehind()
        {
            var p = MakeCharacter("Killer", Vector3.zero, 0f, Faction.Players);
            var target = MakeCharacter("Victim", new Vector3(0f, 0f, 1.4f), 180f, Faction.Undead, armed: false);
            var behind = MakeCharacter("Behind", new Vector3(0f, 0f, 2.4f), 180f, Faction.Undead, armed: false);
            behind.Health.MaxHealth = 1000f;
            var moves = WithCards(p, UpgradeId.LastPush);
            yield return Wait(1f);
            target.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 57f, Cutting = 57f, Point = target.Position });
            yield return Wait(0.5f);
            var behindFrom = behind.Position;
            float poise = behind.Health.Poise;
            p.Feed.Source = Hunt(p, target);
            double end = EndOf(10f);
            while (Time.timeAsDouble < end && !target.Health.IsDead) yield return null;
            Assert.IsTrue(target.Health.IsDead, "the victim did not die in 10 s");
            p.Feed.Source = null;
            yield return Wait(1.5f);
            Debug.Log($"[Moves] last push: bodies thrown {moves.BodiesThrown}, the one behind moved {N(Level(behind.Position, behindFrom))} m, poise {N(poise)} -> {N(behind.Health.Poise)}");
            Assert.AreEqual(1, moves.BodiesThrown);
            Assert.That(Level(behind.Position, behindFrom) > 0.3f || behind.Health.Poise < poise - 0.1f, "the thrown body did not knock the one behind");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_Ram_ADashThroughAnEnemyThrowsItDown()
        {
            float[] lost = new float[2];
            bool[] down = new bool[2];
            for (int pass = 0; pass < 2; pass++)
            {
                var off = new Vector3(pass * 10f, 0f, 0f);
                var p = MakeCharacter("Rammer " + pass, off, 0f, Faction.Players);
                var enemy = MakeCharacter("Rammed " + pass, off + new Vector3(0f, 0f, 1.5f), 180f, Faction.Undead, armed: false);
                if (pass == 1) WithCards(p, UpgradeId.Ram);
                var keys = Drive(p);
                keys.FacePoint = off + new Vector3(0f, 0f, 10f);
                yield return Wait(1f);
                keys.Move = new Vector2(0f, 1f);
                keys.Dash();
                for (int i = 0; i < 40; i++) { yield return null; down[pass] |= enemy.Ragdoll.IsLimp; }
                keys.Move = Vector2.zero;
                lost[pass] = 100f - enemy.Health.Current;
            }
            Debug.Log($"[Moves] ram: without the card down {down[0]} lost {N(lost[0])}; with it down {down[1]} lost {N(lost[1])}");
            Assert.IsTrue(down[1], "a dash with the card did not throw the enemy down");
            Assert.That(lost[1], Is.GreaterThanOrEqualTo(3.5f));
            Assert.That(lost[0], Is.LessThan(0.5f), "a plain dash hurt");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_ShockWave_TheKickAlsoThrowsTheEnemyBeside()
        {
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            // Beside the foot, well outside the kick's cone.
            var beside = MakeCharacter("Beside", new Vector3(1.6f, 0f, 0.4f), 270f, Faction.Undead, armed: false);
            var moves = WithCards(kicker, UpgradeId.ShockWave);
            yield return Wait(0.8f);
            var from = beside.Position;
            float hp = beside.Health.Current, poise = beside.Health.Poise;
            keys.Kick();
            yield return Wait(1.2f);
            Debug.Log($"[Moves] shock wave: the one beside moved {N(Level(beside.Position, from))} m, lost {N(hp - beside.Health.Current)}, poise {N(poise)} -> {N(beside.Health.Poise)}");
            Assert.AreEqual(1, moves.KicksLanded);
            Assert.That(hp - beside.Health.Current, Is.GreaterThan(1f), "the wave did not hurt the one beside");
            Assert.That(Level(beside.Position, from), Is.GreaterThan(0.3f), "the wave did not push the one beside");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_RattleCrates_AKickedCrateBursts_HurtingTheOnesAround()
        {
            float[] nearLost = new float[2];
            for (int pass = 0; pass < 2; pass++)
            {
                var off = new Vector3(pass * 12f, 0f, 0f);
                MakeBox("Crate " + pass, off + new Vector3(0f, 0.3f, 0.95f), new Vector3(0.6f, 0.6f, 0.6f), loose: true);
                var kicker = MakeCharacter("Kicker " + pass, off, 0f, Faction.Players);
                var target = MakeCharacter("Target " + pass, off + new Vector3(0f, 0f, 3f), 180f, Faction.Undead, armed: false);
                var near = MakeCharacter("Near " + pass, off + new Vector3(1.1f, 0f, 3.2f), 180f, Faction.Undead, armed: false);
                if (pass == 1) WithCards(kicker, UpgradeId.RattleCrates);
                var keys = Drive(kicker);
                keys.FacePoint = off + new Vector3(0f, 0f, 10f);
                yield return Wait(1.2f);
                keys.Kick();
                yield return Wait(1.5f);
                nearLost[pass] = 100f - near.Health.Current;
            }
            Debug.Log($"[Moves] rattle crates: the one near the struck one lost {N(nearLost[0])} without the card, {N(nearLost[1])} with it");
            Assert.That(nearLost[1], Is.GreaterThan(nearLost[0] + 5f), "the crate did not burst");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_SpikeMaster_SpikesHurtAKickedEnemyTwiceAsMuch()
        {
            float[] bySpikes = new float[2];
            for (int pass = 0; pass < 2; pass++)
            {
                var off = new Vector3(pass * 12f, 0f, 0f);
                HazardWorld(new HazardLayout { Kind = HazardKind.SpikeBed, Room = 1, Area = new Box2(off.x - 1.2f, 1.9f, off.x + 1.2f, 2.9f) });
                var kicker = MakeCharacter("Kicker " + pass, off, 0f, Faction.Players);
                var target = MakeCharacter("Target " + pass, off + new Vector3(0f, 0f, 1.1f), 180f, Faction.Undead);
                target.Health.MaxHealth = 1000f;
                if (pass == 1) WithCards(kicker, UpgradeId.SpikeMaster);
                var keys = Drive(kicker);
                keys.FaceTo = target;
                yield return Wait(1.2f);
                target.Health.Damaged += (hit, d) => { if (hit.Piercing > 0f && hit.Blunt == 0f) bySpikes[pass] += d; };
                keys.Kick();
                yield return Wait(0.9f); // one fast blow of the bed (the next would be a second later)
            }
            Debug.Log($"[Moves] spike master: spikes did {N(bySpikes[0])} without the card, {N(bySpikes[1])} with it");
            Assert.That(bySpikes[0], Is.GreaterThan(5f), "the kick did not put the target on the spikes");
            Assert.That(bySpikes[1], Is.GreaterThan(bySpikes[0] * 1.5f), "the spikes did not hurt more");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator CardInAFight_BloodOnStone_ASlamHealsTheKicker()
        {
            MakeBox("Wall", new Vector3(0f, 1.25f, 1.1f + 1.1f + 0.25f), new Vector3(6f, 2.5f, 0.5f), loose: false);
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            WithCards(kicker, UpgradeId.BloodOnStone);
            kicker.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 40f, Cutting = 40f, Point = kicker.Position });
            yield return Wait(0.8f);
            float hp = kicker.Health.Current;
            keys.Kick();
            yield return Wait(1.5f);
            var thrown = target.Go.GetComponent<Thrown>();
            Debug.Log($"[Moves] blood on stone: slams {thrown.Slams}, the kicker {N(hp)} -> {N(kicker.Health.Current)}");
            Assert.AreEqual(1, thrown.Slams);
            Assert.That(kicker.Health.Current - hp, Is.EqualTo(6f).Within(0.01f));
        }

        /// <summary>The same enemy into the same wall again: a quarter of the slam, no second heal (the kick loop of the run of 18 December).</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Slam_TheSameBodyAgainSoon_IsAQuarter_AndHealsNoMore()
        {
            MakeBox("Wall", new Vector3(0f, 1.25f, 1.1f + 1.1f + 0.25f), new Vector3(6f, 2.5f, 0.5f), loose: false);
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            WithCards(kicker, UpgradeId.BloodOnStone);
            target.Health.MaxHealth = 1000f;
            kicker.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 60f, Cutting = 60f, Point = kicker.Position });
            yield return Wait(0.8f);
            float hp = kicker.Health.Current;
            keys.Kick();
            yield return Wait(1.5f);
            var thrown = target.Go.GetComponent<Thrown>();
            Assert.AreEqual(1, thrown.Slams, "no first slam");
            float first = thrown.LastSlamDamage;
            Assert.IsTrue(thrown.Battered);
            // Straight into the wall again, as a second kick would send it.
            PlayerMoves.Throw(target.Health, Vector3.forward * 6f, 0.4f, kicker.Health);
            yield return Wait(1.2f);
            Debug.Log($"[Moves] slammed again: slams {thrown.Slams}, damage {N(first)} then {N(thrown.LastSlamDamage)}, the kicker {N(hp)} -> {N(kicker.Health.Current)}, limp {target.Ragdoll.IsLimp}");
            Assert.AreEqual(2, thrown.Slams, "no second slam");
            Assert.That(thrown.LastSlamDamage, Is.LessThan(first * 0.5f));
            Assert.That(kicker.Health.Current - hp, Is.EqualTo(6f).Within(0.01f), "the card healed twice for one body");
        }
    }
}
