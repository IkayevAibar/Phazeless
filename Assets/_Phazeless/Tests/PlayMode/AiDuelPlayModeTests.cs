using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Duel;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Two AIs against each other (AiDuel), in both combat modes: every duel comes to a result,
    /// nobody leaves the arena, both sides attack and are hit. Who wins is written down, not
    /// demanded: that is balance.
    /// </summary>
    public class AiDuelPlayModeTests
    {
        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        readonly List<string> _errors = new List<string>();
        AiDuel _duel;

        static string N(float v, string format = "F1") => v.ToString(format, CultureInfo.InvariantCulture);

        void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) _errors.Add($"{type}: {message}");
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedCaptureDt = Time.captureDeltaTime;
            _savedSolverIterations = Physics.defaultSolverIterations;
            _savedVelocityIterations = Physics.defaultSolverVelocityIterations;
            Time.fixedDeltaTime = 1f / 60f;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = 1f / 60f;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;
            _errors.Clear();
            Application.logMessageReceived += OnLog;
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Application.logMessageReceived -= OnLog;
            yield return Clear();
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
        }

        /// <summary>Duels under way besides <see cref="_duel"/>: gone with the test, however it ends.</summary>
        readonly List<GameObject> _more = new List<GameObject>();

        /// <summary>Seconds a duel may take. With a long weapon on one side the two spend much of it out of each other's reach.</summary>
        static float LimitFor(Loadout a, Loadout b) => Weapons.Of(a.Weapon()).IsLong || Weapons.Of(b.Weapon()).IsLong ? 240f : 120f;

        IEnumerator Clear()
        {
            foreach (var go in _more)
                if (go != null)
                {
                    go.SetActive(false);
                    Object.Destroy(go);
                }
            _more.Clear();
            if (_duel != null)
            {
                _duel.gameObject.SetActive(false);
                Object.Destroy(_duel.gameObject);
            }
            _duel = null;
            yield return null;
        }

        /// <summary>Fights one duel to its result; the bodies are there until Clear.</summary>
        IEnumerator Fight(DuelFighter left, DuelFighter right, int seed, float timeLimit)
        {
            yield return Clear();
            _duel = AiDuel.Create(Vector3.zero, left, right, seed, timeLimit);
            double giveUp = Time.timeAsDouble + timeLimit + 5f;
            while (!_duel.IsOver && Time.timeAsDouble < giveUp) yield return null;
        }

        /// <summary>What has to be true of any duel, whoever wins.</summary>
        static void AssertSound(AiDuel d, float timeLimit)
        {
            string what = d.Summary();
            bool left = d.Left.Health.IsDead, right = d.Right.Health.IsDead;
            switch (d.Outcome)
            {
                case DuelOutcome.LeftWins: Assert.IsTrue(right && !left, what); break;
                case DuelOutcome.RightWins: Assert.IsTrue(left && !right, what); break;
                case DuelOutcome.DrawBothDead: Assert.IsTrue(left && right, what); break;
                case DuelOutcome.DrawOnTime: Assert.IsFalse(left || right, what); break;
                default: Assert.Fail("no result within the time limit: " + what); break;
            }
            Assert.That(d.Seconds, Is.LessThanOrEqualTo(timeLimit + 0.1f), what);
            foreach (var side in new[] { d.Left, d.Right })
            {
                Assert.That(side.LowestPelvis, Is.GreaterThan(0f), $"{side.Body.name} went through the floor: {what}");
                Assert.That(side.HighestPelvis, Is.LessThan(2f), $"{side.Body.name} was thrown into the air: {what}");
                Assert.That(side.FurthestOut, Is.LessThan(AiDuel.ArenaSize * 0.5f), $"{side.Body.name} left the arena: {what}");
            }
            Assert.AreEqual(d.Left.Hits > 0, d.Right.Health.Current < d.Right.Health.MaxHealth, "health lost without a blow, or a blow without a loss: " + what);
            Assert.AreEqual(d.Right.Hits > 0, d.Left.Health.Current < d.Left.Health.MaxHealth, "health lost without a blow, or a blow without a loss: " + what);
        }

        /// <summary>Several duels of a pairing; each has to be sound, and over all of them both sides attack and are hit.</summary>
        IEnumerator Pairing(DuelFighter left, DuelFighter right, int seeds, float timeLimit)
        {
            int leftAttacks = 0, rightAttacks = 0, leftHits = 0, rightHits = 0;
            var lines = new List<string>();
            for (int seed = 1; seed <= seeds; seed++)
            {
                yield return Fight(left, right, seed, timeLimit);
                lines.Add(_duel.Summary());
                AssertSound(_duel, timeLimit);
                Assert.AreNotEqual(DuelOutcome.DrawOnTime, _duel.Outcome, "nobody could win: " + _duel.Summary());
                leftAttacks += _duel.Left.Attacks;
                rightAttacks += _duel.Right.Attacks;
                leftHits += _duel.Left.Hits;
                rightHits += _duel.Right.Hits;
            }
            string all = string.Join("\n    ", lines);
            Debug.Log($"[TEST] AI duels, {CombatSettings.CurrentMode}:\n    {all}");
            Assert.That(leftAttacks, Is.GreaterThan(0), "the left side never attacked:\n" + all);
            Assert.That(rightAttacks, Is.GreaterThan(0), "the right side never attacked:\n" + all);
            Assert.That(rightHits, Is.GreaterThan(0), "the left side was never hit:\n" + all);
            Assert.That(leftHits, Is.GreaterThan(0), "the right side was never hit:\n" + all);
            CollectionAssert.IsEmpty(_errors);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator AiDuel_SkeletonAgainstSkeleton_Committed_AlwaysEnds() => Pairing(DuelFighter.Skeleton, DuelFighter.Skeleton, 4, 120f);

        [UnityTest, InCombatMode(CombatMode.FreeAim), Timeout(900000)]
        public IEnumerator AiDuel_SkeletonAgainstSkeleton_FreeAim_AlwaysEnds() => Pairing(DuelFighter.Skeleton, DuelFighter.Skeleton, 4, 120f);

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator AiDuel_AutopilotAgainstSkeleton_Committed_AlwaysEnds() => Pairing(DuelFighter.Autopilot, DuelFighter.Skeleton, 4, 120f);

        [UnityTest, InCombatMode(CombatMode.FreeAim), Timeout(900000)]
        public IEnumerator AiDuel_AutopilotAgainstSkeleton_FreeAim_AlwaysEnds() => Pairing(DuelFighter.Autopilot, DuelFighter.Skeleton, 4, 120f);

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator AiDuel_AutopilotAgainstAutopilot_Committed_AlwaysEnds() => Pairing(DuelFighter.Autopilot, DuelFighter.Autopilot, 4, 120f);

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(1800000)]
        public IEnumerator AiDuel_EveryLoadoutAgainstEveryOther_AlwaysEnds()
        {
            // (There are too many pairs by now to fight one after another: twelve at a time, each in an arena of its own.)
            var lines = new List<string>();
            var pairs = new Queue<(Loadout L, Loadout R, int Seed)>();
            for (int l = 0; l < Loadouts.All.Length; l++)
                for (int r = l; r < Loadouts.All.Length; r++) pairs.Enqueue((Loadouts.All[l], Loadouts.All[r], 1 + l * 4 + r));
            yield return Clear();
            while (pairs.Count > 0)
            {
                var now = new List<(AiDuel D, Loadout L, Loadout R)>();
                while (pairs.Count > 0 && now.Count < 12)
                {
                    var p = pairs.Dequeue();
                    now.Add((AiDuel.Create(new Vector3(40f * (now.Count % 4), 0f, 40f * (now.Count / 4)), DuelFighter.Skeleton, DuelFighter.Skeleton, p.Seed, LimitFor(p.L, p.R), p.L, p.R), p.L, p.R));
                }
                foreach (var n in now) _more.Add(n.D.gameObject);
                double giveUp = Time.timeAsDouble + 245f;
                while (now.Any(n => !n.D.IsOver) && Time.timeAsDouble < giveUp) yield return null;
                foreach (var n in now)
                {
                    lines.Add(n.D.Summary());
                    Assert.AreEqual((n.L, n.R), (n.D.Left.Loadout, n.D.Right.Loadout));
                    AssertSound(n.D, LimitFor(n.L, n.R));
                    Assert.AreNotEqual(DuelOutcome.DrawOnTime, n.D.Outcome, "nobody could win: " + n.D.Summary());
                    n.D.gameObject.SetActive(false);
                    Object.Destroy(n.D.gameObject);
                }
                yield return null;
            }
            Debug.Log("[TEST] AI duels, loadouts:\n    " + string.Join("\n    ", lines));
            CollectionAssert.IsEmpty(_errors);
        }

        /// <summary>Follows one side's cuts: was the blade where the swing wants it when it came live, or still caught on the opponent?</summary>
        sealed class WindUps
        {
            /// <summary>Degrees between blade and swing from which on it counts as caught. In the open it trails by 12 to 27.</summary>
            const float Caught = 40f;
            readonly DuelSide _side;
            int _judged;
            public int Cuts, Jammed;

            public WindUps(DuelSide side) => _side = side;

            public void Look()
            {
                var swing = _side.Arm.Swing;
                if (!swing.IsLive || swing.Count == _judged) return;
                _judged = swing.Count;
                if (swing.Kind != SwingKind.Forehand && swing.Kind != SwingKind.Backhand) return;
                Cuts++;
                if (Vector3.Angle(_side.Arm.Sword.transform.forward, _side.Arm.BladeTarget) > Caught) Jammed++;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(1800000)]
        public IEnumerator AiDuel_FewCutsComeLiveStillCaughtOnTheOpponent_WithoutTheDrawBackManyDo()
        {
            const float bound = 0.1f;
            var share = new float[2];
            var lines = new List<string>();
            for (int i = 0; i < 2; i++)
            {
                int cuts = 0, jammed = 0;
                foreach (var kind in new[] { DuelFighter.Skeleton, DuelFighter.Autopilot })
                    for (int seed = 1; seed <= 8; seed++)
                    {
                        yield return Clear();
                        _duel = AiDuel.Create(Vector3.zero, kind, kind, seed, 60f);
                        var sides = new[] { new WindUps(_duel.Left), new WindUps(_duel.Right) };
                        foreach (var side in new[] { _duel.Left, _duel.Right })
                            if (i == 1) side.Arm.SwingRules.DrawBack = 0f;
                        while (!_duel.IsOver)
                        {
                            yield return new WaitForFixedUpdate();
                            foreach (var side in sides) side.Look();
                        }
                        foreach (var side in sides)
                        {
                            cuts += side.Cuts;
                            jammed += side.Jammed;
                        }
                    }
                share[i] = jammed / (float)Mathf.Max(1, cuts);
                lines.Add($"{(i == 0 ? "with" : "without")} the draw-back {jammed} of {cuts} cuts caught ({N(100f * share[i], "F0")} %)");
                Assert.That(cuts, Is.GreaterThan(50), lines[i]);
            }
            string all = string.Join(", ", lines);
            Debug.Log("[TEST] AI duels, wind-ups: " + all);
            Assert.That(share[0], Is.LessThan(bound), all);
            Assert.That(share[1], Is.GreaterThan(bound), "the draw-back makes no difference: " + all);
            Assert.That(share[1], Is.GreaterThan(2f * share[0]), "the draw-back makes little difference: " + all);
        }

        /// <summary>The referee's other results: time up with both alive, and both dead in one step.</summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator AiDuel_TheReferee_CallsADrawWhenTheTimeIsUp_AndWhenBothDieAtOnce()
        {
            yield return Fight(DuelFighter.Skeleton, DuelFighter.Skeleton, 1, 0.5f);
            Assert.AreEqual(DuelOutcome.DrawOnTime, _duel.Outcome);
            AssertSound(_duel, 0.5f);

            yield return Clear();
            _duel = AiDuel.Create(Vector3.zero, DuelFighter.Skeleton, DuelFighter.Autopilot, 1, 60f);
            yield return null;
            foreach (var side in new[] { _duel.Left, _duel.Right })
                side.Health.ApplyHit(new HitInfo { Damage = 100000f, Point = side.Ragdoll.Pelvis.position });
            yield return new WaitForFixedUpdate();
            yield return new WaitForFixedUpdate();
            Assert.AreEqual(DuelOutcome.DrawBothDead, _duel.Outcome);
        }

        /// <summary>
        /// What a seed does decide: where the two start and what the skeletons' dice say. (Not the
        /// fight: see Measure_AiDuel_IsTheSameSeedTheSameFight.)
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator AiDuel_ASeed_GivesTheSameStart_AnotherSeedAnother()
        {
            var starts = new List<string>();
            foreach (int seed in new[] { 7, 7, 8 })
            {
                yield return Clear();
                _duel = AiDuel.Create(Vector3.zero, DuelFighter.Skeleton, DuelFighter.Skeleton, seed);
                var l = _duel.Left;
                var r = _duel.Right;
                starts.Add($"{l.Body.transform.position:F5} {l.Body.transform.eulerAngles.y:F3} {l.Brain.Seed} {r.Body.transform.position:F5} {r.Body.transform.eulerAngles.y:F3} {r.Brain.Seed}");
            }
            Assert.AreEqual(starts[0], starts[1]);
            Assert.AreNotEqual(starts[0], starts[2]);
        }

        [Test]
        public void AiDuel_CommandLine()
        {
            var o = DungeonCommandLine.Parse(new[] { "game", "-phazelessDuel", "skeleton,autopilot", "-phazelessDuelSeed", "5", "-phazelessDuelRounds", "3", "-phazelessDuelTimeLimit", "60" });
            CollectionAssert.IsEmpty(o.Problems);
            Assert.IsTrue(o.Duel.HasValue);
            Assert.AreEqual((DuelFighter.Skeleton, DuelFighter.Autopilot), o.Duel.Value);
            Assert.AreEqual(5, o.DuelSeed);
            Assert.AreEqual(3, o.DuelRounds);
            Assert.AreEqual(60f, o.DuelTimeLimit);
            Assert.IsFalse(o.GoToSandbox);
            Assert.IsFalse(DungeonCommandLine.Parse(new[] { "game" }).Duel.HasValue);
            Assert.AreEqual((Loadout.Sword, Loadout.Sword), o.DuelLoadouts);
            o = DungeonCommandLine.Parse(new[] { "game", "-phazelessDuel", "skeleton:mace+shield,autopilot" });
            Assert.AreEqual((DuelFighter.Skeleton, DuelFighter.Autopilot), o.Duel.Value);
            Assert.AreEqual((Loadout.MaceShield, Loadout.Sword), o.DuelLoadouts);
            foreach (string wrong in new[] { "skeleton", "skeleton,ghost", "a,b,c", "skeleton:trident,skeleton" })
            {
                o = DungeonCommandLine.Parse(new[] { "game", "-phazelessDuel", wrong });
                Assert.IsFalse(o.Duel.HasValue, wrong);
                Assert.AreEqual(1, o.Problems.Count, wrong);
            }
        }

        /// <summary>Writes down whether a duel can be repeated; demands nothing (the physics engine does not promise it).</summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Measure_AiDuel_IsTheSameSeedTheSameFight()
        {
            int same = 0, sameWinner = 0;
            var lines = new List<string>();
            for (int seed = 1; seed <= 3; seed++)
            {
                yield return Fight(DuelFighter.Skeleton, DuelFighter.Skeleton, seed, 120f);
                string first = _duel.Summary();
                var winner = _duel.Outcome;
                yield return Fight(DuelFighter.Skeleton, DuelFighter.Skeleton, seed, 120f);
                if (_duel.Summary() == first) same++;
                if (_duel.Outcome == winner) sameWinner++;
                lines.Add(first + "\n    again: " + _duel.Summary());
            }
            Debug.Log($"[TEST] AI duels, each seed twice: {same} of 3 the same in every number, {sameWinner} of 3 the same result\n    " + string.Join("\n    ", lines));
        }
    }
}
