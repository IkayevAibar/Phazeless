using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Duel;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The skeleton's Tactical mind. With an AI and physics no two fights are the same, so these
    /// ask for what has to come out of its weighing, each against its counterpart: the Scripted
    /// mind, another skill, or the same scene without the thing the rule is about.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        Fighter MakeMinded(SkeletonMind mind, float skill, Vector3 position, float yaw, int seed = 1, string name = "Skeleton")
        {
            var s = MakeSkeleton(name, position, yaw, seed);
            s.Brain.Mind = mind;
            s.Brain.Skill = skill;
            return s;
        }

        [Test]
        public void Tactics_TheCommandLine()
        {
            SkeletonTuning.Parse(new[] { "game" }, out var mind, out var skill, out string problem);
            Assert.IsNull(mind);
            Assert.IsNull(skill);
            Assert.IsNull(problem);
            SkeletonTuning.Parse(new[] { "game", "-phazelessSkeletonMind", "scripted", "-phazelessSkeletonSkill", "0.75" }, out mind, out skill, out problem);
            Assert.AreEqual(SkeletonMind.Scripted, mind);
            Assert.AreEqual(0.75f, skill);
            Assert.IsNull(problem);
            SkeletonTuning.Parse(new[] { "game", "-phazelessSkeletonMind", "tactical" }, out mind, out _, out _);
            Assert.AreEqual(SkeletonMind.Tactical, mind);
            foreach (var wrong in new[] { new[] { "-phazelessSkeletonMind", "clever" }, new[] { "-phazelessSkeletonSkill", "2" }, new[] { "-phazelessSkeletonSkill" } })
            {
                SkeletonTuning.Parse(wrong, out mind, out skill, out problem);
                Assert.IsNull(mind);
                Assert.IsNull(skill);
                Assert.IsNotNull(problem);
            }
            Assert.AreEqual(SkeletonMind.Tactical, CombatSettings.Active.Skeletons.Mind, "the default");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Tactics_NotInTheFreeAimMode()
        {
            var s = MakeMinded(SkeletonMind.Tactical, 1f, Vector3.zero, 0f);
            yield return Run(0.3f);
            Assert.IsFalse(s.Brain.Tactical);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_ItMovesAboutItsTarget_ToTheSideAndBack_TheScriptedMindStands()
        {
            var walked = new Dictionary<SkeletonMind, float>();
            foreach (var mind in new[] { SkeletonMind.Scripted, SkeletonMind.Tactical })
            {
                var s = MakeMinded(mind, 0.5f, Vector3.zero, 0f);
                var t = MakeCharacter("Target", new Vector3(0f, 0f, 2.5f), 180f, Faction.Players);
                t.Health.MaxHealth = 100000f;
                t.Health.PoiseRules.CollapsePoise = 0f;
                t.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = s.Position };
                yield return Run(2f);
                float path = 0f, side = 0f, back = 0f, nearest = 9f;
                var last = s.Position;
                yield return Run(20f, () =>
                {
                    path += Flat(last, s.Position);
                    last = s.Position;
                    nearest = Mathf.Min(nearest, Flat(s.Position, t.Position));
                    var v = s.Ragdoll.DesiredVelocity;
                    if (v.magnitude < 0.2f) return;
                    float off = Vector3.Angle(v, t.Position - s.Position);
                    if (off > 112f) back += Time.deltaTime;
                    else if (off > 40f) side += Time.deltaTime;
                });
                walked[mind] = path;
                Debug.Log($"[TEST] tactics, {mind}: {N(path, "F1")} m in 20 s, {N(side, "F1")} s to the side, {N(back, "F1")} s back, never nearer than {N(nearest)} m; {s.Brain.AttacksStarted} attacks");
                Assert.That(s.Brain.AttacksStarted, Is.GreaterThan(3));
                if (mind == SkeletonMind.Tactical)
                {
                    Assert.That(side, Is.GreaterThan(0.8f));
                    Assert.That(back, Is.GreaterThan(0.8f));
                    Assert.That(nearest, Is.GreaterThan(0.7f));
                }
                Object.Destroy(s.Go);
                Object.Destroy(t.Go);
                yield return null;
            }
            Assert.That(walked[SkeletonMind.Tactical], Is.GreaterThan(3f * walked[SkeletonMind.Scripted]));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_OutOfTheWayOfASwing_TheSkilledMoreThanTheUnskilled()
        {
            // With its arm kept from parrying, only its feet can save it.
            var hits = new int[2];
            const int swings = 10;
            for (int skill = 0; skill < 2; skill++)
                for (int i = 0; i < swings; i++)
                {
                    var s = MakeMinded(SkeletonMind.Tactical, skill, Vector3.zero, 0f, seed: i + 1);
                    s.Health.MaxHealth = 100000f;
                    s.Arm.AutoParry = false;
                    s.Brain.Tuning.StrikeAt = 99f; // and it does not strike
                    var a = MakeCharacter("Attacker", new Vector3(0f, 0f, 1.45f), 180f, Faction.Players);
                    yield return Run(0.7f);
                    int landed = 0;
                    a.Arm.Sword.Hit += (h, t, f) => landed++;
                    // Steps up to it, then swings.
                    a.Feed.Source = _ =>
                    {
                        var intent = new CharacterIntent { HasAim = true, AimPoint = s.Position };
                        if (a.Arm.Swing.Count == 0 && Flat(a.Position, s.Position) > 1.4f) intent.Move = new Vector2(s.Position.x - a.Position.x, s.Position.z - a.Position.z).normalized;
                        else if (a.Arm.Swing.Count == 0 || a.Arm.IsSwinging) intent = SwingAt(a, s.Position, i % 2 == 0 ? SwingKind.Heavy : SwingKind.Forehand);
                        return intent;
                    };
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 6f);
                    if (landed > 0) hits[skill]++;
                    Object.Destroy(s.Go);
                    Object.Destroy(a.Go);
                    yield return null;
                }
            Debug.Log($"[TEST] tactics, {swings} swings at one that cannot parry: {hits[0]} land at skill 0, {hits[1]} at skill 1");
            Assert.That(hits[1], Is.LessThan(hits[0]));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_AMissIsAnOpening()
        {
            // Kept from pressing, it strikes only when it is given a reason.
            var attacks = new int[2];
            for (int i = 0; i < 2; i++)
            {
                bool misses = i == 1;
                var s = MakeMinded(SkeletonMind.Tactical, 0.5f, Vector3.zero, 0f);
                s.Brain.Tuning.LongestWait = 1000f;
                var t = MakeCharacter("Target", new Vector3(0f, 0f, 2.5f), 180f, Faction.Players);
                t.Health.MaxHealth = 100000f;
                t.Health.PoiseRules.AttackPoise = 0f;
                // Swings again and again at the air beside it, or does nothing.
                t.Arm.Sword.AppliesDamage = false;
                t.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = s.Position, Attack = misses && Time.timeAsDouble % 2.5 < 1.0 };
                yield return Run(25f);
                attacks[i] = s.Brain.AttacksStarted;
                Object.Destroy(s.Go);
                Object.Destroy(t.Go);
                yield return null;
            }
            Debug.Log($"[TEST] tactics, not pressing, 25 s: {attacks[0]} attacks on one that only stands there, {attacks[1]} on one that keeps missing");
            Assert.That(attacks[1], Is.GreaterThan(attacks[0] + 2));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Tactics_ASwingTakesOfItsDrive_AndTimeGivesItBack()
        {
            var s = MakeMinded(SkeletonMind.Tactical, 0.5f, Vector3.zero, 0f);
            var t = MakeCharacter("Target", new Vector3(0f, 0f, 2f), 180f, Faction.Players);
            t.Health.MaxHealth = 100000f;
            t.Arm.AutoParry = false;
            float before = 0f;
            yield return RunUntil(() => s.Brain.AttacksStarted == 1, 15f, () => { if (s.Brain.AttacksStarted == 0) before = s.Brain.Drive; });
            Assert.AreEqual(1, s.Brain.AttacksStarted);
            float after = s.Brain.Drive;
            Assert.That(after, Is.LessThan(before - 0.6f * s.Brain.Tuning.DrivePerSwing));
            s.Brain.Tuning.StrikeAt = 99f;
            yield return Run(1.2f / s.Brain.Tuning.DrivePerSecond + 1.5f);
            Assert.That(s.Brain.Drive, Is.GreaterThan(0.95f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_WithAFriendInTheWay_ItHoldsItsBlow()
        {
            foreach (bool inTheWay in new[] { true, false })
            {
                var s = MakeMinded(SkeletonMind.Tactical, 0.5f, Vector3.zero, 0f);
                var t = MakeCharacter("Target", new Vector3(0f, 0f, 1.4f), 180f, Faction.Players);
                t.Health.MaxHealth = 100000f;
                // Somebody of its own side right between them, without a weapon; or far off.
                var friend = MakeCharacter("Friend", inTheWay ? new Vector3(0f, 0f, 0.7f) : new Vector3(6f, 0f, 0f), 0f, Faction.Undead, false);
                s.Brain.Tuning.FriendSpace = 0f; // it stays where it is
                s.Brain.Tuning.Effort = 99f;
                yield return Run(5f, () => { if (inTheWay) Assert.AreEqual(0, s.Brain.AttacksStarted); });
                if (inTheWay) Assert.That(s.Brain.HeldForAFriend, Is.GreaterThan(0));
                else
                {
                    Assert.AreEqual(0, s.Brain.HeldForAFriend);
                    Assert.That(s.Brain.AttacksStarted, Is.GreaterThan(0));
                }
                foreach (var f in new[] { s, t, friend }) Object.Destroy(f.Go);
                yield return null;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_WhoLiesThereGetsOneMoreBlow_ThenTimeToGetUp()
        {
            foreach (var mind in new[] { SkeletonMind.Tactical, SkeletonMind.Scripted })
            {
                var s = MakeMinded(mind, 0.5f, Vector3.zero, 0f);
                var t = MakeCharacter("Target", new Vector3(0f, 0f, 1.5f), 180f, Faction.Players);
                t.Health.MaxHealth = 100000f;
                yield return Run(0.5f);
                t.Ragdoll.SetLimp(true, 6f);
                int before = s.Brain.AttacksStarted;
                var kinds = new List<SwingKind>();
                int seen = s.Arm.Swing.Count;
                yield return Run(5.5f, () =>
                {
                    if (s.Arm.Swing.Count == seen) return;
                    seen = s.Arm.Swing.Count;
                    kinds.Add(s.Arm.Swing.Kind);
                });
                Assert.AreEqual(mind == SkeletonMind.Tactical ? 1 : 0, s.Brain.AttacksStarted - before, $"{mind}: {string.Join(", ", kinds)}");
                if (mind == SkeletonMind.Tactical) Assert.AreEqual(SwingKind.Heavy, kinds[0], "from above");
                // Up again: not attacked before it has been on its feet for a while.
                yield return RunUntil(() => !t.Ragdoll.IsLimp && t.Ragdoll.Strength > 0.7f, 5f);
                int then = s.Brain.AttacksStarted;
                yield return Run(s.Brain.GetUpGrace - 0.15f);
                Assert.AreEqual(then, s.Brain.AttacksStarted, $"{mind}: struck as it got up");
                Object.Destroy(s.Go);
                Object.Destroy(t.Go);
                yield return null;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_Shaken_ItGivesGround_AndDoesNotStrike()
        {
            var moved = new float[2];
            for (int i = 0; i < 2; i++)
            {
                bool shaken = i == 1;
                var s = MakeMinded(SkeletonMind.Tactical, 0.5f, Vector3.zero, 0f);
                s.Health.MaxHealth = 100000f;
                s.Health.PoiseRules.RegenPerSecond = 0f;
                s.Health.PoiseRules.CollapsePoise = 0f;
                s.Brain.MinStrength = 0f;
                s.Brain.Tuning.StrikeAt = shaken ? s.Brain.Tuning.StrikeAt : 99f;
                var t = MakeCharacter("Target", new Vector3(0f, 0f, 1.5f), 180f, Faction.Players);
                yield return Run(0.4f);
                if (shaken) Hit(s, 12f, 12f);
                if (shaken) Assert.That(s.Health.Poise, Is.InRange(0.3f, 0.7f));
                int attacks = s.Brain.AttacksStarted;
                float sum = 0f;
                int n = 0;
                yield return Run(1f);
                yield return Run(3f, () => { sum += Flat(s.Position, t.Position); n++; });
                moved[i] = sum / n;
                if (shaken) Assert.AreEqual(attacks, s.Brain.AttacksStarted);
                Object.Destroy(s.Go);
                Object.Destroy(t.Go);
                yield return null;
            }
            Debug.Log($"[TEST] tactics: keeps {N(moved[0])} m away when steady, {N(moved[1])} m when shaken");
            Assert.That(moved[1], Is.GreaterThan(moved[0] + 0.15f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Tactics_WhereItStrikesFrom_ComesFromTheWeapon()
        {
            var sword = MakeHolding(Loadout.Sword, "Sword", Vector3.zero, 0f, Faction.Players);
            var mace = MakeHolding(Loadout.Mace, "Mace", new Vector3(4f, 0f, 0f), 0f, Faction.Players);
            yield return null;
            var blade = sword.Arm.Sword;
            Assert.AreEqual(1f, blade.Stats.PositionFactor(Mathf.InverseLerp(blade.BladeStart, blade.Length, blade.BestAt), false, 0.75f));
            var head = mace.Arm.Sword;
            Assert.AreEqual(1f, head.Stats.PositionFactor(Mathf.InverseLerp(head.BladeStart, head.Length, head.BestAt), false, 0.75f));
            Assert.That(head.BestAt, Is.LessThan(blade.BestAt));
            // Another weapon, no other code: the numbers alone move it.
            blade.Stats.SweetStart = 0.1f;
            blade.Stats.SweetEnd = 0.3f;
            Assert.That(blade.BestAt, Is.LessThan(head.BestAt));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Tactics_TheMoreSkilledWinsMoreOften()
        {
            int skilled = 0, fought = 0;
            for (int seed = 1; seed <= 12; seed++)
            {
                bool left = seed % 2 == 0;
                var d = AiDuel.Create(new Vector3(0f, 0f, 0f), DuelFighter.Skeleton, DuelFighter.Skeleton, seed, 120f);
                _created.Add(d.gameObject);
                foreach (var side in new[] { d.Left, d.Right }) side.Brain.Mind = SkeletonMind.Tactical;
                d.Left.Brain.Skill = left ? 1f : 0f;
                d.Right.Brain.Skill = left ? 0f : 1f;
                while (!d.IsOver) yield return null;
                Assert.AreNotEqual(DuelOutcome.DrawOnTime, d.Outcome, d.Summary());
                fought++;
                if (d.Outcome == (left ? DuelOutcome.LeftWins : DuelOutcome.RightWins)) skilled++;
                d.gameObject.SetActive(false);
                Object.Destroy(d.gameObject);
                yield return null;
            }
            Debug.Log($"[TEST] tactics: skill 1 wins {skilled} of {fought} against skill 0");
            Assert.That(skilled, Is.GreaterThanOrEqualTo(8));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Tactics_TakesNothingFromUnitysRandom_AndAllocatesNothing()
        {
            var s = MakeMinded(SkeletonMind.Tactical, 0.5f, Vector3.zero, 0f);
            var friend = MakeMinded(SkeletonMind.Tactical, 0.5f, new Vector3(1.5f, 0f, 0f), 0f, 2, "Friend");
            var t = MakeCharacter("Target", new Vector3(0f, 0f, 2f), 180f, Faction.Players);
            t.Health.MaxHealth = 100000f;
            t.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = s.Position, Attack = Time.timeAsDouble % 3.0 < 1.0 };
            yield return Run(3f);
            var update = (System.Action)System.Delegate.CreateDelegate(typeof(System.Action), s.Brain, typeof(SkeletonBrain).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic));
            update(); // whatever is made once has been made
            var random = JsonUtility.ToJson(Random.state);
            TestDelegate frame = () => update();
            object something = null;
            TestDelegate control = () => something = new byte[64];
            Assert.That(control, new UnityEngine.TestTools.Constraints.AllocatingGCMemoryConstraint(), "nothing is counted here: the test shows nothing");
            Assert.IsNotNull(something);
            yield return Run(6f, () => Assert.That(frame, new NUnit.Framework.Constraints.NotConstraint(new UnityEngine.TestTools.Constraints.AllocatingGCMemoryConstraint())));
            Assert.AreEqual(random, JsonUtility.ToJson(Random.state));
            Assert.That(s.Brain.AttacksStarted + friend.Brain.AttacksStarted, Is.GreaterThan(0));
        }
    }
}
