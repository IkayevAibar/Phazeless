using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The skeleton enemy (SkeletonBrain) on a bare floor: whom it goes for, how it gets there,
    /// its attack, what its blade does and does not hurt. Every blow in here is a real collision
    /// of a blade with a body; nothing in here calls Health.ApplyHit.
    ///
    /// The tests run on game time, frame by frame (the brain decides once per frame), and
    /// assert within time windows: with an AI and physics no two runs are the same to the frame.
    /// </summary>
    public class SkeletonPlayModeTests
    {
        const float Dt = 1f / 60f;

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        readonly List<GameObject> _created = new List<GameObject>();
        readonly List<string> _errors = new List<string>();

        static string N(float v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);
        static string N(double v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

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

            Time.fixedDeltaTime = Dt;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;
            _errors.Clear();
            Application.logMessageReceived += OnLog;

            // As ActiveRagdollPlayModeTests: a thin box with its top at y = 0, known to PhysX at once.
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Test Floor";
            floor.transform.position = new Vector3(0f, -0.25f, 0f);
            floor.transform.localScale = new Vector3(60f, 0.5f, 60f);
            _created.Add(floor);
            Physics.SyncTransforms();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Application.logMessageReceived -= OnLog;
            foreach (var go in _created)
                if (go != null) Object.Destroy(go);
            _created.Clear();
            yield return null;

            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>
        /// Stands in for PlayerController on a test character: applies an intent through the
        /// CharacterIntentDriver once per frame, as a player's input is. <see cref="Source"/>
        /// makes the intent of the frame; without one the character asks for nothing (stands in guard).
        /// </summary>
        sealed class IntentFeed : MonoBehaviour
        {
            public System.Func<float, CharacterIntent> Source;
            CharacterIntentDriver _driver;

            void Update()
            {
                if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
                var intent = Source != null ? Source(Time.deltaTime) : new CharacterIntent();
                _driver.Apply(in intent, Time.deltaTime);
            }
        }

        sealed class Fighter
        {
            public GameObject Go;
            public ActiveRagdoll Ragdoll;
            public Health Health;
            public SwordArmController Arm;
            public IntentFeed Feed;      // characters driven by the test
            public SkeletonBrain Brain;  // skeletons
            public Vector3 Position => Ragdoll.Pelvis.position;
            public override string ToString() => Go.name;
        }

        /// <summary>A character as the offline player is built, of the given side, driven by the test instead of the devices.</summary>
        Fighter MakeCharacter(string name, Vector3 position, float yaw, Faction faction, bool armed = true)
        {
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            _created.Add(go);
            var f = new Fighter { Go = go };
            f.Ragdoll = go.AddComponent<ActiveRagdoll>();
            go.AddComponent<ProceduralGait>();
            f.Health = go.AddComponent<Health>();
            f.Health.Faction = faction;
            if (armed)
            {
                f.Arm = go.AddComponent<SwordArmController>();
                Assert.IsTrue(f.Arm.EnsureInitialized());
            }
            go.AddComponent<CharacterIntentDriver>();
            f.Feed = go.AddComponent<IntentFeed>();
            return f;
        }

        Fighter MakeSkeleton(string name, Vector3 position, float yaw, int seed = 1)
        {
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            _created.Add(go);
            var brain = SkeletonBuilder.Build(go, seed);
            var f = new Fighter
            {
                Go = go,
                Brain = brain,
                Ragdoll = go.GetComponent<ActiveRagdoll>(),
                Health = go.GetComponent<Health>(),
                Arm = go.GetComponent<SwordArmController>(),
            };
            Assert.IsTrue(f.Arm.EnsureInitialized());
            return f;
        }

        struct Blow
        {
            public double Time;
            public Fighter By, On;
            public SkeletonPhase Phase; // of the attacker's brain, if it has one
            public BodyPartId Part;
            public float Base, Final, Speed;
            public override string ToString() =>
                $"t={N(Time)} {By} -> {On} {Part} base {N(Base, "F1")} final {N(Final, "F1")} at {N(Speed, "F1")} m/s" + (By.Brain != null ? $" in {Phase}" : "");
        }

        /// <summary>Every blow any of these fighters' blades lands on any of them, and every loss of health whatever caused it.</summary>
        sealed class Ledger
        {
            public readonly List<Blow> Blows = new List<Blow>();
            public readonly Dictionary<Fighter, float> Lost = new Dictionary<Fighter, float>();
            public readonly Dictionary<Fighter, int> Damaged = new Dictionary<Fighter, int>();

            public Ledger(params Fighter[] fighters)
            {
                foreach (var f in fighters)
                {
                    var who = f;
                    Lost[who] = 0f;
                    Damaged[who] = 0;
                    who.Health.Damaged += (hit, final) =>
                    {
                        Lost[who] += final;
                        Damaged[who]++;
                    };
                    if (who.Arm == null) continue;
                    who.Arm.Sword.Hit += (hit, target, final) =>
                    {
                        Fighter on = null;
                        foreach (var other in fighters)
                            if (other.Health == target) on = other;
                        Blows.Add(new Blow
                        {
                            Time = Time.timeAsDouble, By = who, On = on, Part = hit.Part, Base = hit.Damage, Final = final,
                            Speed = hit.Velocity.magnitude, Phase = who.Brain != null ? who.Brain.Phase : SkeletonPhase.Idle,
                        });
                    };
                }
            }

            public int Count(Fighter by, Fighter on)
            {
                int n = 0;
                foreach (var b in Blows)
                    if (b.By == by && b.On == on) n++;
                return n;
            }

            public float Sum(Fighter by, Fighter on)
            {
                float sum = 0f;
                foreach (var b in Blows)
                    if (b.By == by && b.On == on) sum += b.Final;
                return sum;
            }

            public string Describe(Fighter by = null)
            {
                var text = new System.Text.StringBuilder();
                foreach (var b in Blows)
                    if (by == null || b.By == by) text.Append("\n    ").Append(b);
                return text.Length > 0 ? text.ToString() : " none";
            }
        }

        static float Flat(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0f;
            return Vector3.Distance(a, b);
        }

        /// <summary>Let the game run for this long (game time), calling <paramref name="eachFrame"/> after every frame.</summary>
        static IEnumerator Run(float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        /// <summary>Let the game run until the condition holds, but no longer than this (game time).</summary>
        static IEnumerator RunUntil(System.Func<bool> condition, float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (!condition() && Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        /// <summary>An intent source that walks towards a world point until within <paramref name="stopAt"/> metres of it, then asks for nothing.</summary>
        static System.Func<float, CharacterIntent> WalkTo(Fighter who, Vector3 point, float stopAt)
        {
            bool arrived = false;
            return dt =>
            {
                var intent = new CharacterIntent();
                var to = point - who.Position;
                to.y = 0f;
                if (arrived || to.magnitude <= stopAt)
                {
                    arrived = true;
                    return intent;
                }
                var dir = to.normalized;
                intent.Move = new Vector2(dir.x, dir.z);
                intent.HasAim = true;
                intent.AimPoint = point;
                return intent;
            };
        }

        /// <summary>An intent source that keeps walking (or running) into <paramref name="whom"/>, facing it, and does nothing else: no attack, ever.</summary>
        static System.Func<float, CharacterIntent> WalkInto(Fighter who, Fighter whom, bool run = false)
        {
            return dt =>
            {
                var intent = new CharacterIntent { Run = run };
                var to = whom.Position - who.Position;
                to.y = 0f;
                if (to.sqrMagnitude > 1e-4f)
                {
                    var dir = to.normalized;
                    intent.Move = new Vector2(dir.x, dir.z);
                }
                intent.HasAim = true;
                intent.AimPoint = whom.Position;
                return intent;
            };
        }

        /// <summary>
        /// An intent source that hunts <paramref name="prey"/> the way the co-op bot's "hunt" script
        /// does (walk up, hold Attack, cut from side to side), aimed at where the prey is now.
        /// </summary>
        static System.Func<float, CharacterIntent> Hunt(Fighter who, Fighter prey)
        {
            var script = new BotScript { Hunt = true };
            var state = new BotScript.State();
            float elapsed = 0f;
            return dt =>
            {
                elapsed += dt;
                var at = prey.Position;
                script.Target = new Vector2(at.x, at.z);
                return script.Evaluate(elapsed, dt, who.Position, ref state);
            };
        }

        /// <summary>
        /// Counts the touches of a blade on one character that Sword would have turned into a hit
        /// were it allowed to: the blade live, a real impulse, fast enough.
        /// </summary>
        sealed class LiveTouchSpy : MonoBehaviour
        {
            public Sword Sword;
            public Health Target;
            public int Touches;
            public float MaxSpeed;

            void OnCollisionEnter(Collision c) => Count(c);
            void OnCollisionStay(Collision c) => Count(c);

            void Count(Collision c)
            {
                if (Sword == null || Target == null || !Sword.CanDamage) return;
                if (c.impulse.sqrMagnitude < Sword.MinHitImpulse * Sword.MinHitImpulse) return;
                for (int i = 0; i < c.contactCount; i++)
                {
                    var contact = c.GetContact(i);
                    var mine = contact.thisCollider;
                    var theirs = contact.otherCollider;
                    if (mine == null || theirs == null) continue;
                    if (mine.attachedRigidbody != Sword.Body) { var t = mine; mine = theirs; theirs = t; }
                    if (mine != Sword.Blade || !Health.TryFind(theirs, out var health, out var part) || health != Target) continue;
                    float speed = (Sword.PointVelocityBeforeStep(contact.point) - part.PointVelocityBeforeStep(contact.point)).magnitude;
                    if (speed < Sword.MinHitSpeed) continue;
                    Touches++;
                    MaxSpeed = Mathf.Max(MaxSpeed, speed);
                    return;
                }
            }
        }

        static LiveTouchSpy Spy(Fighter blade, Fighter on)
        {
            var spy = blade.Arm.Sword.gameObject.AddComponent<LiveTouchSpy>();
            spy.Sword = blade.Arm.Sword;
            spy.Target = on.Health;
            return spy;
        }

        GameObject MakeBox(string name, Vector3 centre, Vector3 size, bool loose)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.position = centre;
            go.transform.localScale = size;
            _created.Add(go);
            if (loose) go.AddComponent<Rigidbody>().mass = 15f * size.x * size.y * size.z + 2f; // as SandboxBootstrap's crates
            Physics.SyncTransforms();
            return go;
        }

        void AssertNoErrors(string test)
        {
            Assert.IsEmpty(_errors, test + ": errors were logged:\n" + string.Join("\n", _errors));
        }

        // ------------------------------------------------------------------ noticing, walking up, hitting, killing

        [UnityTest]
        public IEnumerator Skeleton_LeavesAPlayerOutOfRangeAlone_ThenWalksUpToOneWhoComesNear_HitsIt_AndKillsIt()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 9f), 180f, Faction.Players);
            var ledger = new Ledger(skeleton, player);
            var brain = skeleton.Brain;
            Assert.That(Flat(skeleton.Position, player.Position), Is.GreaterThan(brain.AggroRange + 2f));

            // Out of range: nothing happens, however long the player stands there. (Counted once
            // the bodies stand: a body that has not met the ground yet, in the frames before its
            // first physics step, is Down, not Idle.)
            yield return Run(0.5f);
            Assert.AreEqual(0, brain.AttacksStarted);
            Assert.IsNull(brain.Target);
            var home = skeleton.Position;
            int phasesSeen = 0;
            yield return Run(4f, () => { if (brain.Phase != SkeletonPhase.Idle || brain.LastIntent.Attack || brain.LastIntent.Move != Vector2.zero) phasesSeen++; });
            Assert.AreEqual(0, phasesSeen, "the skeleton did something with nobody in range");
            Assert.IsNull(brain.Target, "the skeleton has a target 9 m away");
            Assert.That(Flat(home, skeleton.Position), Is.LessThan(0.1f), "the idle skeleton wandered off");
            Assert.AreEqual(SwordArmState.Guard, skeleton.Arm.State);
            Assert.AreEqual(0, brain.AttacksStarted);

            // The player walks towards it and stops, well inside its range but out of its reach, and then does nothing.
            player.Feed.Source = WalkTo(player, new Vector3(0f, 0f, 4.5f), 0.2f);
            double noticedAt = -1, firstBlowAt = -1, diedAt = -1;
            float noticedDistance = 0f, minDistance = float.MaxValue;
            int blowsOutsideCut = 0;
            var phases = new Dictionary<SkeletonPhase, int>();
            var began = Time.timeAsDouble;
            yield return RunUntil(() => player.Health.IsDead, 90f, () =>
            {
                double now = Time.timeAsDouble;
                float d = Flat(skeleton.Position, player.Position);
                if (noticedAt < 0 && brain.Target != null)
                {
                    noticedAt = now;
                    noticedDistance = d;
                }
                if (noticedAt >= 0) minDistance = Mathf.Min(minDistance, d);
                if (firstBlowAt < 0 && ledger.Count(skeleton, player) > 0) firstBlowAt = now;
                phases.TryGetValue(brain.Phase, out int frames);
                phases[brain.Phase] = frames + 1;
            });
            if (player.Health.IsDead) diedAt = Time.timeAsDouble;
            foreach (var blow in ledger.Blows)
                if (blow.By == skeleton && blow.Phase != SkeletonPhase.Cut) blowsOutsideCut++;

            var phaseText = new System.Text.StringBuilder();
            foreach (var pair in phases) phaseText.Append($" {pair.Key}:{pair.Value}");
            Debug.Log($"[TEST] skeleton kill: noticed the player at {N(noticedDistance)} m, {N(noticedAt - began)} s after it set off; " +
                      $"first blow {N(firstBlowAt - noticedAt)} s after noticing; " +
                      (diedAt >= 0 ? $"player dead {N(diedAt - noticedAt)} s after being noticed" : $"player NOT dead, health {N(player.Health.Current, "F1")}") +
                      $"; {brain.AttacksStarted} attacks, {brain.CutsMade} cuts, {ledger.Count(skeleton, player)} blows landed ({blowsOutsideCut} outside the cut), " +
                      $"closest {N(minDistance)} m, sidesteps {brain.Sidesteps}; frames per phase:{phaseText}; blows:{ledger.Describe(skeleton)}");

            Assert.That(noticedAt, Is.GreaterThanOrEqualTo(0), "the skeleton never noticed the player");
            Assert.That(noticedDistance, Is.EqualTo(brain.AggroRange).Within(0.3f), "it noticed the player at the wrong distance");
            Assert.That(firstBlowAt, Is.GreaterThanOrEqualTo(0), "the skeleton never landed a blow");
            Assert.That(firstBlowAt - noticedAt, Is.LessThan(8.0), "the first blow came late");
            Assert.AreEqual(0, blowsOutsideCut, "a blow landed while the skeleton was not in its cut (in the wind-up, or with the sword in guard)");
            Assert.IsTrue(player.Health.IsDead, "the idle player was not killed in 90 s");
            // Everything the player lost, it lost to the skeleton's blade.
            Assert.AreEqual(ledger.Count(skeleton, player), ledger.Damaged[player], "the player took damage that was not a blow of the skeleton's blade");
            Assert.That(ledger.Lost[player], Is.EqualTo(ledger.Sum(skeleton, player)).Within(1e-3f));
            Assert.AreEqual(0, ledger.Damaged[skeleton], "the skeleton was hurt (the player never attacked)");
            // It kept its distance instead of walking through its target.
            Assert.That(minDistance, Is.GreaterThan(0.6f), "the skeleton walked into its target");
            AssertNoErrors("skeleton kill");

            // The dead are left alone.
            int attacks = brain.AttacksStarted;
            yield return Run(3f);
            Assert.IsNull(brain.Target, "the skeleton still has the dead player as its target");
            Assert.AreEqual(SkeletonPhase.Idle, brain.Phase);
            Assert.AreEqual(attacks, brain.AttacksStarted, "the skeleton attacked a dead body");
        }
        // ------------------------------------------------------------------ whom it leaves alone

        [Test]
        public void Factions_WhoHurtsWhom_AndWhoGoesForWhom()
        {
            // Players hurt everybody, each other included (as before factions existed).
            Assert.IsTrue(Factions.CanDamage(Faction.Players, Faction.Players));
            Assert.IsTrue(Factions.CanDamage(Faction.Players, Faction.Neutral));
            Assert.IsTrue(Factions.CanDamage(Faction.Players, Faction.Undead));
            // The undead hurt everybody but each other.
            Assert.IsTrue(Factions.CanDamage(Faction.Undead, Faction.Players));
            Assert.IsTrue(Factions.CanDamage(Faction.Undead, Faction.Neutral));
            Assert.IsFalse(Factions.CanDamage(Faction.Undead, Faction.Undead));
            // No side: hurts and is hurt by everybody (a character without a faction is what every character was).
            Assert.IsTrue(Factions.CanDamage(Faction.Neutral, Faction.Neutral));
            Assert.IsTrue(Factions.CanDamage(Faction.Neutral, Faction.Players));
            Assert.IsTrue(Factions.CanDamage(Faction.Neutral, Faction.Undead));

            Assert.IsTrue(Factions.AreHostile(Faction.Undead, Faction.Players));
            Assert.IsTrue(Factions.AreHostile(Faction.Players, Faction.Undead));
            Assert.IsFalse(Factions.AreHostile(Faction.Undead, Faction.Undead));
            Assert.IsFalse(Factions.AreHostile(Faction.Players, Faction.Players));
            Assert.IsFalse(Factions.AreHostile(Faction.Undead, Faction.Neutral));
            Assert.IsFalse(Factions.AreHostile(Faction.Neutral, Faction.Undead));
            Assert.IsFalse(Factions.AreHostile(Faction.Neutral, Faction.Players));

            Assert.AreEqual(Faction.Neutral, default(Faction), "a Health without a faction set is not neutral");
        }

        [UnityTest]
        public IEnumerator Registry_ListsEnabledCharacters_AndForgetsDisabledAndDestroyedOnes()
        {
            int before = CharacterRegistry.All.Count;
            var a = MakeCharacter("A", new Vector3(20f, 0f, 20f), 0f, Faction.Players, armed: false);
            var b = MakeCharacter("B", new Vector3(22f, 0f, 20f), 0f, Faction.Neutral, armed: false);
            Assert.AreEqual(before + 2, CharacterRegistry.All.Count);
            CollectionAssert.Contains(CharacterRegistry.All, a.Health);
            CollectionAssert.Contains(CharacterRegistry.All, b.Health);

            a.Health.enabled = false;
            CollectionAssert.DoesNotContain(CharacterRegistry.All, a.Health, "a disabled Health is still listed");
            a.Health.enabled = true;
            CollectionAssert.Contains(CharacterRegistry.All, a.Health);
            a.Health.enabled = true;
            Assert.AreEqual(before + 2, CharacterRegistry.All.Count, "listed twice");

            b.Go.SetActive(false);
            CollectionAssert.DoesNotContain(CharacterRegistry.All, b.Health, "the Health of an inactive character is still listed");
            Object.Destroy(a.Go);
            yield return null;
            Assert.AreEqual(before, CharacterRegistry.All.Count, "a destroyed character is still listed");
            foreach (var h in CharacterRegistry.All) Assert.IsTrue(h != null, "the registry holds a destroyed Health");
        }

        [UnityTest]
        public IEnumerator Skeleton_IgnoresTheNeutralDummy_ItsOwnKind_AndAPlayerOutOfRange()
        {
            // All within its range but the player: a dummy of no side right in front of it, another
            // skeleton beside it, and a player 8 m away.
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f, seed: 1);
            var other = MakeSkeleton("Other Skeleton", new Vector3(1.5f, 0f, 0f), 0f, seed: 2);
            var dummy = MakeCharacter("Dummy", new Vector3(0f, 0f, 1.6f), 180f, Faction.Neutral, armed: false);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, -8f), 0f, Faction.Players);
            var ledger = new Ledger(skeleton, other, dummy, player);
            Assert.That(Flat(skeleton.Position, player.Position), Is.GreaterThan(skeleton.Brain.AggroRange + 1f));
            Assert.That(Flat(other.Position, player.Position), Is.GreaterThan(other.Brain.AggroRange + 1f));

            // Counted once the bodies stand (before its first physics step a body is Down, not Idle);
            // nothing may have begun by then either.
            yield return Run(0.5f);
            Assert.IsNull(skeleton.Brain.Target);
            Assert.IsNull(other.Brain.Target);
            var start = new[] { skeleton.Position, other.Position };
            int busyFrames = 0, attackFrames = 0;
            yield return Run(8f, () =>
            {
                if (skeleton.Brain.Phase != SkeletonPhase.Idle || other.Brain.Phase != SkeletonPhase.Idle) busyFrames++;
                if (skeleton.Brain.LastIntent.Attack || other.Brain.LastIntent.Attack) attackFrames++;
            });
            Debug.Log($"[TEST] skeleton ignores: {busyFrames} frame(s) not idle, {attackFrames} with Attack held; dummy health {N(dummy.Health.Current, "F1")}, " +
                      $"skeletons moved {N(Flat(start[0], skeleton.Position))} m and {N(Flat(start[1], other.Position))} m; blows:{ledger.Describe()}");
            Assert.AreEqual(0, busyFrames, "a skeleton did something although only a dummy, a skeleton and a far-away player were there");
            Assert.AreEqual(0, attackFrames);
            Assert.IsNull(skeleton.Brain.Target);
            Assert.IsNull(other.Brain.Target);
            Assert.AreEqual(0, skeleton.Brain.AttacksStarted + other.Brain.AttacksStarted);
            Assert.AreEqual(dummy.Health.MaxHealth, dummy.Health.Current, "the dummy was hurt");
            Assert.AreEqual(0, ledger.Blows.Count, "a blow landed");
            Assert.That(Flat(start[0], skeleton.Position), Is.LessThan(0.15f), "the skeleton wandered");
            Assert.That(Flat(start[1], other.Position), Is.LessThan(0.15f), "the other skeleton wandered");
            Assert.AreEqual(SwordArmState.Guard, skeleton.Arm.State);
            AssertNoErrors("skeleton ignores");
        }

        // ------------------------------------------------------------------ its blade and its own kind

        [UnityTest]
        public IEnumerator UndeadBlade_CutsAnUndeadBodyWithoutHurtingIt_AndHurtsTheSameBodyOnceItIsAPlayers()
        {
            // The same cuts on the same body: only the side of the body differs. The cutter is of
            // the skeletons' side and is driven by the test (side-to-side cuts, as the hunt bot).
            var cutter = MakeCharacter("Undead Cutter", Vector3.zero, 0f, Faction.Undead);
            var body = MakeCharacter("Body", new Vector3(0f, 0f, 1.4f), 180f, Faction.Undead, armed: false);
            body.Health.MaxHealth = 100000f;
            var ledger = new Ledger(cutter, body);
            var spy = Spy(cutter, body);
            yield return Run(0.5f);

            cutter.Feed.Source = Hunt(cutter, body);
            yield return Run(6f);
            int touchesAsUndead = spy.Touches;
            float fastest = spy.MaxSpeed;
            int blowsAsUndead = ledger.Count(cutter, body);
            int damagedAsUndead = ledger.Damaged[body];

            body.Health.Faction = Faction.Players;
            yield return RunUntil(() => ledger.Count(cutter, body) >= 2, 10f);
            Debug.Log($"[TEST] undead blade: on an undead body {touchesAsUndead} live touch(es) fast enough to be a hit (fastest {N(fastest, "F1")} m/s), " +
                      $"{blowsAsUndead} blow(s), {damagedAsUndead} damage event(s); on the same body as a player {ledger.Count(cutter, body)} blow(s):{ledger.Describe()}");
            Assert.That(touchesAsUndead, Is.GreaterThan(1), "the blade never really touched the undead body: the test shows nothing");
            Assert.AreEqual(0, blowsAsUndead, "an undead blade hurt an undead body");
            Assert.AreEqual(0, damagedAsUndead);
            Assert.That(ledger.Count(cutter, body), Is.GreaterThanOrEqualTo(2), "the same cuts do not hurt the body as a player either");
            Assert.That(ledger.Lost[body], Is.GreaterThan(0f));
            AssertNoErrors("undead blade");
        }

        /// <summary>
        /// Whether one of the two blades touches the other skeleton here is luck (0 to 5 live
        /// touches in half a minute, whatever the two start from; they are logged). That an
        /// undead blade really does pass through an undead body without hurting it is shown
        /// where the touch is certain: the next test, and UndeadBlade_... above.
        /// </summary>
        [UnityTest]
        public IEnumerator TwoSkeletons_SideBySide_FightOneTarget_WithoutHurtingEachOther()
        {
            var left = MakeSkeleton("Left Skeleton", new Vector3(-0.5f, 0f, 0f), 0f, seed: 1);
            var right = MakeSkeleton("Right Skeleton", new Vector3(0.5f, 0f, 0f), 0f, seed: 2);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 3.5f), 180f, Faction.Players);
            player.Health.MaxHealth = 100000f; // the fight is what is looked at, not its end
            var ledger = new Ledger(left, right, player);
            var leftOnRight = Spy(left, right);
            var rightOnLeft = Spy(right, left);

            float closest = float.MaxValue;
            yield return Run(30f, () => closest = Mathf.Min(closest, Flat(left.Position, right.Position)));

            Debug.Log($"[TEST] two skeletons: {ledger.Count(left, player)} + {ledger.Count(right, player)} blows on the player " +
                      $"({N(ledger.Sum(left, player), "F0")} + {N(ledger.Sum(right, player), "F0")} damage) in 30 s, attacks {left.Brain.AttacksStarted} + {right.Brain.AttacksStarted}; " +
                      $"live blade touches fast enough to be a hit: left on right {leftOnRight.Touches} (fastest {N(leftOnRight.MaxSpeed, "F1")} m/s), " +
                      $"right on left {rightOnLeft.Touches} (fastest {N(rightOnLeft.MaxSpeed, "F1")} m/s); they came within {N(closest)} m of each other; " +
                      $"sidesteps {left.Brain.Sidesteps} + {right.Brain.Sidesteps}; health {N(left.Health.Current, "F1")} and {N(right.Health.Current, "F1")}");
            Assert.AreEqual(player.Health, left.Brain.Target);
            Assert.AreEqual(player.Health, right.Brain.Target);
            Assert.That(ledger.Count(left, player), Is.GreaterThan(1), "the left skeleton hardly fought");
            Assert.That(ledger.Count(right, player), Is.GreaterThan(1), "the right skeleton hardly fought");
            Assert.AreEqual(0, ledger.Damaged[left], "the left skeleton was hurt");
            Assert.AreEqual(0, ledger.Damaged[right], "the right skeleton was hurt");
            Assert.AreEqual(left.Health.MaxHealth, left.Health.Current);
            Assert.AreEqual(right.Health.MaxHealth, right.Health.Current);
            Assert.AreEqual(0, ledger.Count(left, right) + ledger.Count(right, left), "a skeleton's blade hit the other skeleton");
            AssertNoErrors("two skeletons");
        }

        [UnityTest]
        public IEnumerator ASkeletonsCut_GoesThroughTheSkeletonNextToItsTarget_WithoutHurtingIt_AndHurtsTheSameBodyOnceItIsAPlayers()
        {
            // The second skeleton stands shoulder to shoulder with the target, on the side the
            // first one's cut comes from: every cut at the target goes through it. It is a
            // skeleton like the other, only it sees nobody (so that it stays where it is).
            foreach (int seed in new[] { 1, 2 })
            {
                var attacker = MakeSkeleton("Attacker", Vector3.zero, 0f, seed: seed);
                var bystander = MakeSkeleton("Bystander", new Vector3(0.8f, 0f, 3.3f), 180f, seed: seed + 10);
                bystander.Brain.AggroRange = 0f;
                bystander.Health.MaxHealth = 100000f;
                var player = MakeCharacter("Player", new Vector3(0f, 0f, 3.5f), 180f, Faction.Players);
                player.Health.MaxHealth = 100000f;
                var ledger = new Ledger(attacker, bystander, player);
                var spy = Spy(attacker, bystander);
                var from = bystander.Position;

                var perWindow = new List<int>();
                int before = 0;
                for (int window = 0; window < 3; window++)
                {
                    yield return Run(6f);
                    perWindow.Add(spy.Touches - before);
                    before = spy.Touches;
                }
                int cutsAsUndead = attacker.Brain.CutsMade, blowsOnThePlayer = ledger.Count(attacker, player);
                int hurtAsUndead = ledger.Damaged[bystander], blowsAsUndead = ledger.Count(attacker, bystander);
                float moved = Flat(from, bystander.Position);
                bool stoodIdle = bystander.Brain.Phase == SkeletonPhase.Idle && bystander.Brain.AttacksStarted == 0;

                // The same body, where it stands, as one of the players' side.
                bystander.Health.Faction = Faction.Players;
                yield return RunUntil(() => ledger.Count(attacker, bystander) >= 2, 20f);
                Debug.Log($"[TEST] a skeleton next to the target (seed {seed}): live touches of the attacker's blade on it fast enough to be a hit, per 6 s: {string.Join(", ", perWindow)} (fastest {N(spy.MaxSpeed, "F1")} m/s) " +
                          $"in {cutsAsUndead} cut(s), {blowsAsUndead} blow(s), {hurtAsUndead} damage event(s), it moved {N(moved)} m; the player took {blowsOnThePlayer} blow(s) meanwhile; " +
                          $"as a player the same body took {ledger.Count(attacker, bystander)} blow(s) for {N(ledger.Sum(attacker, bystander), "F0")}");
                foreach (int touches in perWindow)
                    Assert.That(touches, Is.GreaterThanOrEqualTo(1), "the attacker's blade did not touch the skeleton next to its target: the test shows nothing");
                Assert.AreEqual(0, blowsAsUndead, "a skeleton's blade hit another skeleton");
                Assert.AreEqual(0, hurtAsUndead, "a skeleton was hurt by another skeleton's cut");
                Assert.IsTrue(stoodIdle, "the skeleton that sees nobody did something");
                Assert.That(blowsOnThePlayer, Is.GreaterThanOrEqualTo(2), "the attacker hardly hit its target");
                Assert.That(ledger.Count(attacker, bystander), Is.GreaterThanOrEqualTo(2), "the same cuts do not hurt the same body as a player either");
                Assert.AreEqual(0, ledger.Damaged[attacker]);

                Object.Destroy(attacker.Go);
                Object.Destroy(bystander.Go);
                Object.Destroy(player.Go);
                yield return null;
                yield return null;
            }
            AssertNoErrors("a skeleton next to the target");
        }

        // ------------------------------------------------------------------ down, and up again

        [UnityTest]
        public IEnumerator Skeleton_KnockedDownInTheMiddleOfACut_DoesNoDamageWhileDown_AndFightsOnWhenItIsUp()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
            player.Health.MaxHealth = 100000f;
            var ledger = new Ledger(skeleton, player);
            var brain = skeleton.Brain;
            var sword = skeleton.Arm.Sword;
            var spy = Spy(skeleton, player);

            // It fights: one blow lands. Then, the moment its next cut begins, it is knocked down.
            yield return RunUntil(() => ledger.Count(skeleton, player) >= 1, 12f);
            Assert.AreEqual(1, ledger.Count(skeleton, player), "the skeleton did not land its first blow");
            int cuts = brain.CutsMade;
            yield return RunUntil(() => brain.CutsMade > cuts, 6f);
            Assert.AreEqual(SkeletonPhase.Cut, brain.Phase, "no second cut");
            Assert.IsTrue(sword.CanDamage, "the blade of the cut is not live");
            int blowsBefore = ledger.Count(skeleton, player);
            int touchesBefore = spy.Touches;
            skeleton.Ragdoll.SetLimp(true, 2.5f);
            double knockedAt = Time.timeAsDouble;

            int downFrames = 0, attackFramesWhileDown = 0, liveFramesWhileDown = 0, steps = 0;
            float lowest = float.MaxValue, lastFixed = Time.fixedTime;
            double upAt = -1;
            yield return RunUntil(() => upAt >= 0, 12f, () =>
            {
                if (Time.fixedTime != lastFixed) steps++;
                lastFixed = Time.fixedTime;
                if (brain.Phase == SkeletonPhase.Down)
                {
                    downFrames++;
                    if (brain.LastIntent.Attack || brain.LastIntent.Move != Vector2.zero) attackFramesWhileDown++;
                    if (steps > 0 && sword.CanDamage) liveFramesWhileDown++; // from the first physics step after the knockdown
                    lowest = Mathf.Min(lowest, skeleton.Position.y);
                }
                else if (downFrames > 0) upAt = Time.timeAsDouble;
            });
            int blowsWhileDown = ledger.Count(skeleton, player) - blowsBefore;
            Assert.That(upAt, Is.GreaterThanOrEqualTo(0), "the skeleton never got up again");

            // Up again: it goes on fighting.
            double nextBlowAt = -1;
            int blowsAtUp = ledger.Count(skeleton, player);
            yield return RunUntil(() => ledger.Count(skeleton, player) > blowsAtUp, 12f);
            if (ledger.Count(skeleton, player) > blowsAtUp) nextBlowAt = Time.timeAsDouble;

            Debug.Log($"[TEST] skeleton knocked down mid-cut: down for {N(upAt - knockedAt)} s ({downFrames} frames, pelvis down to {N(lowest)} m), " +
                      $"{blowsWhileDown} blow(s) while down, {attackFramesWhileDown} frame(s) asking for anything, {liveFramesWhileDown} frame(s) with a live blade, " +
                      $"live touches on the player {touchesBefore} before and {spy.Touches} after; next blow {N(nextBlowAt - upAt)} s after it was up; blows:{ledger.Describe(skeleton)}");
            Assert.That(downFrames, Is.GreaterThan(30));
            Assert.That(lowest, Is.LessThan(0.6f), "the knocked-down skeleton did not fall");
            Assert.AreEqual(0, blowsWhileDown, "the skeleton did damage while it was down");
            Assert.AreEqual(0, attackFramesWhileDown, "the skeleton asked for an attack or a move while it was down");
            Assert.AreEqual(0, liveFramesWhileDown, "its blade was live while it was down");
            Assert.That(upAt - knockedAt, Is.InRange(2.5, 9.0), "how long it was down");
            Assert.That(nextBlowAt, Is.GreaterThanOrEqualTo(0), "back on its feet the skeleton did not land another blow in 12 s");
            Assert.AreEqual(0, ledger.Damaged[skeleton]);
            AssertNoErrors("skeleton knocked down");
        }

        [UnityTest]
        public IEnumerator Skeleton_WhoseBlowKnocksItsTargetDown_LeavesItTimeOnItsFeet_BeforeItsNextBlow()
        {
            // Side-on to the skeleton, as a player stands who looks elsewhere (it keeps looking
            // east, and does nothing else): the cut, which comes down from the skeleton's right,
            // lands on the chest (face to face the left arm is in its way), and a blow on the
            // chest is hard enough to knock a player down. The player gets up again two seconds
            // after each death, so that there is more than one such blow to look at: every time
            // it has been on the ground, knocked down or dead, the next blow must leave it its time.
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 3f), 90f, Faction.Players);
            player.Health.RespawnDelay = 2f;
            player.Feed.Source = dt => new CharacterIntent { HasAim = true, AimPoint = player.Position + Vector3.right * 10f };
            var ledger = new Ledger(skeleton, player);
            var brain = skeleton.Brain;

            int timesOnTheGround = 0, deaths = 0, counted = 0, attackFramesOnTheDowned = 0, attacks = 0;
            bool wasLimp = false;
            double began = Time.timeAsDouble, offTheGroundAt = -1, standingAt = -1;
            var afterGettingUp = new List<double>();
            var onItsFeet = new List<double>();
            player.Health.Died += () => deaths++;
            yield return RunUntil(() => afterGettingUp.Count >= 6, 120f, () =>
            {
                int blows = ledger.Count(skeleton, player);
                if (blows > counted)
                {
                    counted = blows;
                    if (offTheGroundAt >= 0)
                    {
                        afterGettingUp.Add(Time.timeAsDouble - offTheGroundAt);
                        onItsFeet.Add(standingAt >= 0 ? Time.timeAsDouble - standingAt : 0);
                    }
                    offTheGroundAt = standingAt = -1;
                }
                bool limp = player.Ragdoll.IsLimp;
                if (limp && !wasLimp) timesOnTheGround++;
                if (!limp && wasLimp) offTheGroundAt = Time.timeAsDouble;
                wasLimp = limp;
                if (offTheGroundAt >= 0 && standingAt < 0 && !limp && player.Position.y > 0.85f) standingAt = Time.timeAsDouble;
                // An attack begun on a target that lies on the ground: the wind-up of a new attack while it is limp.
                if (brain.AttacksStarted > attacks)
                {
                    attacks = brain.AttacksStarted;
                    if (limp) attackFramesOnTheDowned++;
                }
            });
            string List(List<double> values) => values.Count == 0 ? "none" : string.Join(", ", values.ConvertAll(v => N(v)));
            Debug.Log($"[TEST] skeleton and a target it knocks down: {counted} blow(s) in {N(Time.timeAsDouble - began)} s, {timesOnTheGround} time(s) on the ground ({deaths} of them dead); " +
                      $"from the moment it began to get up to the next blow: {List(afterGettingUp)} s; of that on its feet: {List(onItsFeet)} s; " +
                      $"{attackFramesOnTheDowned} attack(s) begun on it while it lay there; blows:{ledger.Describe(skeleton)}");
            Assert.That(afterGettingUp.Count, Is.GreaterThanOrEqualTo(6), "in two minutes the player was not put on the ground and hit again six times: this test no longer tests what it is for");
            Assert.That(timesOnTheGround - deaths, Is.GreaterThanOrEqualTo(2), "hardly any blow knocked the player down without killing it: this test no longer tests what it is for");
            foreach (double gap in afterGettingUp)
                Assert.That(gap, Is.GreaterThan(brain.GetUpGrace + brain.WindUp), "a player who had just got up was hit before the time the skeleton is to leave it");
            foreach (double gap in onItsFeet)
                Assert.That(gap, Is.GreaterThan(brain.GetUpGrace), "a player who had been on the ground had less than GetUpGrace on its feet before the next blow");
            Assert.AreEqual(0, attackFramesOnTheDowned, "the skeleton began an attack on a target that lay on the ground");
            Assert.AreEqual(0, ledger.Damaged[skeleton]);
            AssertNoErrors("skeleton and a target it knocks down");
        }

        [UnityTest]
        public IEnumerator AnArmedPlayer_DrivenByIntents_KillsASkeleton_WhichDoesNothingDead_AndFightsAgainRevived()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var hunter = MakeCharacter("Hunter", new Vector3(0f, 0f, 4f), 180f, Faction.Players);
            // Who wins a round is balance, not what is tested here: a hunter who is killed gets up
            // again (as a player does) and goes on. The skeleton does not: it has no respawn here.
            hunter.Health.RespawnDelay = 2f;
            var ledger = new Ledger(skeleton, hunter);
            var brain = skeleton.Brain;
            Assert.AreEqual(SkeletonBuilder.DefaultMaxHealth, skeleton.Health.MaxHealth);
            Assert.AreEqual(Faction.Undead, skeleton.Health.Faction);
            Assert.AreEqual(0f, skeleton.Health.RespawnDelay);
            int hunterDeaths = 0;
            hunter.Health.Died += () => hunterDeaths++;

            // Nothing but intents: walk up, hold Attack, move the aim from side to side.
            hunter.Feed.Source = Hunt(hunter, skeleton);
            double began = Time.timeAsDouble;
            yield return RunUntil(() => skeleton.Health.IsDead, 180f);
            double foughtFor = Time.timeAsDouble - began;
            Debug.Log($"[TEST] duel: after {N(foughtFor)} s the skeleton is {(skeleton.Health.IsDead ? "dead" : $"alive ({N(skeleton.Health.Current, "F1")})")}; " +
                      $"the hunter died {hunterDeaths} time(s) and has {N(hunter.Health.Current, "F1")} of {N(hunter.Health.MaxHealth, "F0")}; " +
                      $"hunter landed {ledger.Count(hunter, skeleton)} blow(s) for {N(ledger.Sum(hunter, skeleton), "F1")}, " +
                      $"skeleton {ledger.Count(skeleton, hunter)} for {N(ledger.Sum(skeleton, hunter), "F1")} in {brain.AttacksStarted} attack(s); blows:{ledger.Describe()}");
            Assert.IsTrue(skeleton.Health.IsDead, "a character driven by intents alone did not kill the skeleton in three minutes");
            Assert.That(ledger.Count(hunter, skeleton), Is.GreaterThanOrEqualTo(1));
            Assert.AreEqual(ledger.Count(hunter, skeleton), ledger.Damaged[skeleton], "the skeleton took damage that was not a blow of the hunter's blade");
            Assert.That(ledger.Lost[skeleton], Is.EqualTo(ledger.Sum(hunter, skeleton)).Within(1e-3f));
            Assert.That(ledger.Lost[skeleton], Is.GreaterThanOrEqualTo(skeleton.Health.MaxHealth - 1e-3f));
            Assert.AreEqual(ledger.Count(skeleton, hunter), ledger.Damaged[hunter], "the hunter took damage that was not a blow of the skeleton's blade");

            // Dead: it lies there and does nothing, with the one who killed it standing over it.
            hunter.Feed.Source = null;
            int blowsBefore = ledger.Count(skeleton, hunter), attacks = brain.AttacksStarted;
            int badFrames = 0, steps = 0;
            float lastFixed = Time.fixedTime;
            yield return Run(4f, () =>
            {
                if (Time.fixedTime != lastFixed) steps++;
                lastFixed = Time.fixedTime;
                if (brain.Phase != SkeletonPhase.Down || brain.LastIntent.Attack || brain.LastIntent.Move != Vector2.zero) badFrames++;
                if (steps > 0 && skeleton.Arm.Sword.CanDamage) badFrames++;
            });
            Assert.AreEqual(0, badFrames, "the dead skeleton did something");
            Assert.AreEqual(blowsBefore, ledger.Count(skeleton, hunter), "the dead skeleton landed a blow");
            Assert.AreEqual(attacks, brain.AttacksStarted);
            Assert.IsTrue(skeleton.Ragdoll.IsLimp);
            Assert.That(skeleton.Position.y, Is.LessThan(0.6f), "the dead skeleton did not fall");

            // Revived (as its respawn does): it gets up and goes for the hunter again, who is at
            // full health again too (Revive heals), so that one blow cannot be the end of it.
            hunter.Health.Revive();
            skeleton.Health.Revive();
            double revivedAt = Time.timeAsDouble;
            yield return RunUntil(() => ledger.Count(skeleton, hunter) > blowsBefore, 30f);
            Debug.Log($"[TEST] duel, afterwards: the revived skeleton landed a blow {N(Time.timeAsDouble - revivedAt)} s after its revival " +
                      $"(phase {brain.Phase}, health {N(skeleton.Health.Current, "F1")}, hunter {N(hunter.Health.Current, "F1")})");
            Assert.That(ledger.Count(skeleton, hunter), Is.GreaterThan(blowsBefore), "the revived skeleton did not land a blow on the hunter in 30 s");
            Assert.AreEqual(skeleton.Health.MaxHealth, skeleton.Health.Current, "the revived skeleton is not at full health");
            AssertNoErrors("duel");
        }

        // ------------------------------------------------------------------ a target that will not keep its distance

        /// <summary>
        /// <paramref name="hugger"/> walks into the skeleton and keeps walking into it, whatever
        /// the skeleton does, and never attacks. No blow knocks it down or kills it (its health
        /// is out of all proportion), so a blow does not get the skeleton its distance back: the
        /// worst there is. The skeleton must go on landing blows all the same, and real ones.
        /// <paramref name="pinned"/> (optional) says whether the skeleton, at this place, has its
        /// back to whatever the test put there: it must have been there with the hugger on top
        /// of it, or the test has shown nothing about being pinned.
        /// <paramref name="shoves"/>: how many times, at least, the skeleton must have had to
        /// shove the hugger off (a place it cannot get out of by running).
        /// <paramref name="running"/>: the hugger runs, as fast as the skeleton does. It is not
        /// outrun; what is asked then is that it is thrown down and hit, though less often.
        /// </summary>
        IEnumerator HuggedSkeletonStillFights(string what, Fighter skeleton, Fighter hugger, System.Func<Vector3, bool> pinned = null,
                                              int shoves = 0, bool running = false)
        {
            int minBlows = running ? 3 : 6;
            float minDamage = running ? 20f : 120f, longestGap = running ? 25f : 10f;
            double firstBlowWithin = running ? 15.0 : 8.0;
            // A yard to be chased about in, so that nobody ends up over the edge of the floor.
            MakeBox("Yard N", new Vector3(0f, 1.25f, 15.25f), new Vector3(31f, 2.5f, 0.5f), loose: false);
            MakeBox("Yard S", new Vector3(0f, 1.25f, -15.25f), new Vector3(31f, 2.5f, 0.5f), loose: false);
            MakeBox("Yard E", new Vector3(15.25f, 1.25f, 0f), new Vector3(0.5f, 2.5f, 31f), loose: false);
            MakeBox("Yard W", new Vector3(-15.25f, 1.25f, 0f), new Vector3(0.5f, 2.5f, 31f), loose: false);
            Physics.SyncTransforms();
            hugger.Health.MaxHealth = 100000f;
            var ledger = new Ledger(skeleton, hugger);
            var brain = skeleton.Brain;
            hugger.Feed.Source = WalkInto(hugger, skeleton, running);

            double began = Time.timeAsDouble, touchedAt = -1, firstBlowAt = -1, lastBlowOrTouch = 0;
            float inside = 0f, since = 0f, closest = float.MaxValue, longestWithoutABlow = 0f, pinnedFor = 0f, walked = 0f;
            int counted = 0, cuts = 0, limp = 0, huggerLimp = 0;
            var last = skeleton.Position;
            var cutDistances = new List<string>();
            yield return Run(30f, () =>
            {
                float d = Flat(skeleton.Position, hugger.Position);
                closest = Mathf.Min(closest, d);
                walked += Flat(last, skeleton.Position);
                last = skeleton.Position;
                if (skeleton.Ragdoll.IsLimp) limp++;
                if (hugger.Ragdoll.IsLimp) huggerLimp++;
                if (touchedAt < 0 && d < brain.TooClose) touchedAt = lastBlowOrTouch = Time.timeAsDouble;
                if (touchedAt < 0) return;
                since += Time.deltaTime;
                if (d < brain.TooClose)
                {
                    inside += Time.deltaTime;
                    if (pinned != null && pinned(skeleton.Position)) pinnedFor += Time.deltaTime;
                }
                if (brain.CutsMade > cuts)
                {
                    cuts = brain.CutsMade;
                    cutDistances.Add($"{N(d)} at ({N(skeleton.Position.x, "F1")}, {N(skeleton.Position.z, "F1")})");
                }
                int blows = ledger.Count(skeleton, hugger);
                if (blows > counted)
                {
                    counted = blows;
                    if (firstBlowAt < 0) firstBlowAt = Time.timeAsDouble;
                    lastBlowOrTouch = Time.timeAsDouble;
                }
                longestWithoutABlow = Mathf.Max(longestWithoutABlow, (float)(Time.timeAsDouble - lastBlowOrTouch));
            });
            float damage = ledger.Sum(skeleton, hugger);
            Debug.Log($"[TEST] skeleton hugged, {what}: the hugger got inside {N(brain.TooClose)} m after {N(touchedAt - began)} s and was inside for {N(100f * inside / Mathf.Max(since, 1e-3f), "F0")}% of the {N(since, "F1")} s after that " +
                      $"(closest {N(closest)} m{(pinned != null ? $", {N(pinnedFor, "F1")} s of it with the skeleton's back to the wall" : "")}); the skeleton began {brain.AttacksStarted} attack(s), made {brain.CutsMade} cut(s) (the hugger then this far away, and where: {string.Join(", ", cutDistances)}), " +
                      $"landed {counted} blow(s) for {N(damage, "F0")} in all, the first {N(firstBlowAt - touchedAt)} s after the hugger got inside, never more than {N(longestWithoutABlow, "F1")} s without one; " +
                      $"it shoved the hugger off {brain.Shoves} time(s), {brain.HardShoves} of them hard (the hugger limp for {huggerLimp} frame(s)); " +
                      $"it walked {N(walked, "F1")} m, limp for {limp} frame(s), sidesteps {brain.Sidesteps}; blows:{ledger.Describe(skeleton)}");
            Assert.That(touchedAt, Is.GreaterThanOrEqualTo(0), "the hugger never got inside the skeleton's distance");
            Assert.That(closest, Is.LessThan(0.6f), "the hugger never got body to body with the skeleton: this test does not test what it is for");
            if (pinned != null) Assert.That(pinnedFor, Is.GreaterThan(0.3f), "the skeleton never had its back to the wall with the hugger on top of it: this test does not test what it is for");
            Assert.That(firstBlowAt, Is.GreaterThanOrEqualTo(0), "a target that hugs the skeleton is never hit");
            Assert.That(brain.Shoves, Is.GreaterThanOrEqualTo(shoves), "the skeleton got away without shoving the hugger off: this test does not test what it is for");
            if (running)
            {
                Assert.That(brain.HardShoves, Is.GreaterThanOrEqualTo(1), "a hugger that was back on top of the skeleton at once was not shoved harder");
                Assert.That(huggerLimp, Is.GreaterThan(0), "the hard shove did not throw the hugger down");
            }
            Assert.That(firstBlowAt - touchedAt, Is.LessThan(firstBlowWithin), "it took the skeleton too long to hit a target that hugs it");
            Assert.That(counted, Is.GreaterThanOrEqualTo(minBlows), "the skeleton hardly hit a target that hugged it for half a minute");
            // A player has 100: one that walks into it must not get away with less than that in half a minute.
            Assert.That(damage, Is.GreaterThan(minDamage), "the blows the skeleton lands on a target that hugs it are taps");
            Assert.That(longestWithoutABlow, Is.LessThan(longestGap), "the skeleton went too long without hitting a target that hugs it");
            Assert.AreEqual(0, ledger.Damaged[skeleton], "the skeleton was hurt by a target that never attacked");
            Assert.AreEqual(0, limp, "the skeleton fell over while breaking away");
            AssertNoErrors("skeleton hugged, " + what);
        }

        [UnityTest]
        public IEnumerator Skeleton_FollowedByATargetThatWalksIntoIt_StillHitsIt()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var hugger = MakeCharacter("Hugger", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
            yield return HuggedSkeletonStillFights("in the open", skeleton, hugger);
        }

        [UnityTest]
        public IEnumerator Skeleton_PinnedAgainstAWall_ByATargetThatWalksIntoIt_StillHitsIt()
        {
            // The wall's face is 0.6 m behind the skeleton: it cannot give ground.
            MakeBox("Wall", new Vector3(0f, 1.25f, -0.85f), new Vector3(16f, 2.5f, 0.5f), loose: false);
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var hugger = MakeCharacter("Hugger", new Vector3(0f, 0f, 1.7f), 180f, Faction.Players);
            yield return HuggedSkeletonStillFights("its back to a wall", skeleton, hugger, at => at.z < -0.25f);
        }

        [UnityTest]
        public IEnumerator Skeleton_PressedAgainstAWall_ByATargetThatWalksIntoIt_ShovesItOff_AndHitsIt()
        {
            // Against the wall from the start (its face 0.35 m behind): held there by a body
            // that leans on it, it does not slide away along the wall fast enough to get free.
            MakeBox("Wall", new Vector3(0f, 1.25f, -0.85f), new Vector3(24f, 2.5f, 0.5f), loose: false);
            var skeleton = MakeSkeleton("Skeleton", new Vector3(0f, 0f, -0.25f), 0f);
            var hugger = MakeCharacter("Hugger", new Vector3(0f, 0f, 1.7f), 180f, Faction.Players);
            yield return HuggedSkeletonStillFights("pressed against a wall", skeleton, hugger, at => at.z < -0.2f, shoves: 1);
        }

        [UnityTest]
        public IEnumerator Skeleton_PressedAgainstAWall_ByATargetThatRunsIntoIt_ThrowsItDown_AndHitsIt()
        {
            MakeBox("Wall", new Vector3(0f, 1.25f, -0.85f), new Vector3(24f, 2.5f, 0.5f), loose: false);
            var skeleton = MakeSkeleton("Skeleton", new Vector3(0f, 0f, -0.25f), 0f);
            var hugger = MakeCharacter("Hugger", new Vector3(0f, 0f, 1.7f), 180f, Faction.Players);
            yield return HuggedSkeletonStillFights("pressed against a wall by a runner", skeleton, hugger, at => at.z < -0.2f, shoves: 2, running: true);
        }

        [UnityTest]
        public IEnumerator Skeleton_PinnedInACorner_ByATargetThatWalksIntoIt_StillHitsIt()
        {
            // In a corner, 0.4 m from the wall behind it and from the one on its sword side, and
            // the hugger comes at it across the corner: there is no way straight back, nor to
            // either side of that.
            MakeBox("Wall behind", new Vector3(-7f, 1.25f, -0.85f), new Vector3(16f, 2.5f, 0.5f), loose: false);
            MakeBox("Wall on the right", new Vector3(0.85f, 1.25f, 7f), new Vector3(0.5f, 2.5f, 16f), loose: false);
            var skeleton = MakeSkeleton("Skeleton", new Vector3(0.2f, 0f, -0.2f), -45f);
            var hugger = MakeCharacter("Hugger", new Vector3(-1.2f, 0f, 1.2f), 135f, Faction.Players);
            // (Pushed across the corner it ends up against one of the two walls, the other at its side.)
            yield return HuggedSkeletonStillFights("in a corner", skeleton, hugger, at => at.z < -0.25f || at.x > 0.25f);
        }

        // ------------------------------------------------------------------ leash, a nearer enemy, a step back

        [UnityTest]
        public IEnumerator Skeleton_GivesUpATargetThatGetsBeyondItsLeash_AndStandsStill()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var runner = MakeCharacter("Runner", new Vector3(0f, 0f, 5f), 180f, Faction.Players);
            var ledger = new Ledger(skeleton, runner);
            var brain = skeleton.Brain;
            Assert.That(brain.LeashRange, Is.GreaterThan(brain.AggroRange + 2f));
            yield return RunUntil(() => brain.Target == runner.Health, 3f);
            Assert.AreEqual(runner.Health, brain.Target, "the skeleton did not notice a player 5 m away");

            // The player runs away, faster than a skeleton walks. The skeleton follows as long as the leash holds.
            runner.Feed.Source = dt => new CharacterIntent { Move = new Vector2(0f, 1f), Run = true, HasAim = true, AimPoint = runner.Position + Vector3.forward * 5f };
            float furthestAsTarget = 0f, followed = 0f;
            var from = skeleton.Position;
            yield return RunUntil(() => brain.Target == null, 20f, () =>
            {
                if (brain.Target != runner.Health) return;
                furthestAsTarget = Mathf.Max(furthestAsTarget, Flat(skeleton.Position, runner.Position));
                followed = Flat(from, skeleton.Position);
            });
            float droppedAt = Flat(skeleton.Position, runner.Position);
            Assert.IsNull(brain.Target, $"the skeleton still has a target {N(droppedAt)} m away");
            runner.Feed.Source = null; // stands where it is, out of range

            int busy = 0;
            var where = skeleton.Position;
            yield return Run(0.7f); // it comes to a stop
            var stopped = skeleton.Position;
            yield return Run(3f, () => { if (brain.Phase != SkeletonPhase.Idle || brain.LastIntent.Attack || brain.LastIntent.Move != Vector2.zero) busy++; });
            Debug.Log($"[TEST] skeleton leash: followed the runner for {N(followed)} m, had it as its target up to {N(furthestAsTarget)} m, dropped it at {N(droppedAt)} m (leash {N(brain.LeashRange)} m); " +
                      $"afterwards {busy} busy frame(s) in 3 s, went on for {N(Flat(where, stopped))} m and then moved {N(Flat(stopped, skeleton.Position))} m; the runner stands {N(Flat(skeleton.Position, runner.Position))} m away; attacks {brain.AttacksStarted}");
            Assert.That(followed, Is.GreaterThan(1.5f), "the skeleton did not follow its target");
            Assert.That(furthestAsTarget, Is.GreaterThan(brain.LeashRange - 0.5f), "the skeleton gave its target up before the leash was out");
            Assert.That(furthestAsTarget, Is.LessThan(brain.LeashRange + 0.3f), "the skeleton kept its target beyond the leash");
            Assert.AreEqual(0, busy, "the skeleton did something after it had given its target up");
            Assert.IsNull(brain.Target);
            Assert.That(Flat(stopped, skeleton.Position), Is.LessThan(0.2f), "the skeleton went on walking after it had given its target up");
            Assert.AreEqual(0, brain.AttacksStarted, "it attacked a target it never reached");
            Assert.AreEqual(0, ledger.Blows.Count);
            AssertNoErrors("skeleton leash");
        }

        [UnityTest]
        public IEnumerator Skeleton_TurnsToANearerEnemy_OnlyWhenItIsNearerByTheSwitchMargin()
        {
            // A is noticed first. B stands where the skeleton does not see it yet, and never moves.
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var a = MakeCharacter("A", new Vector3(0f, 0f, 5.5f), 180f, Faction.Players);
            var b = MakeCharacter("B", new Vector3(3.5f, 0f, 7.5f), 180f, Faction.Players);
            a.Health.MaxHealth = b.Health.MaxHealth = 100000f;
            var ledger = new Ledger(skeleton, a, b);
            var brain = skeleton.Brain;
            Assert.That(Flat(skeleton.Position, b.Position), Is.GreaterThan(brain.AggroRange + 1f));
            yield return RunUntil(() => brain.Target != null, 3f);
            Assert.AreEqual(a.Health, brain.Target, "the skeleton did not go for the only player in its range");

            // The skeleton walks up to A; B is in its range by then, but further away than A: A stays the target.
            int switchedEarly = 0, shouldHaveSwitched = 0;
            float bNearest = float.MaxValue, marginAtSwitch = float.NaN, worstLate = 0f;
            bool running = false;
            void Watch()
            {
                float dA = Flat(skeleton.Position, a.Position), dB = Flat(skeleton.Position, b.Position);
                bool attacking = brain.Phase == SkeletonPhase.WindUp || brain.Phase == SkeletonPhase.Cut;
                if (brain.Target == a.Health)
                {
                    bNearest = Mathf.Min(bNearest, dB);
                    // B in range and nearer than A by more than the margin (and a frame's walk): it should have turned by now.
                    if (!attacking && dB <= brain.AggroRange && dA - dB > brain.SwitchMargin + 0.15f)
                    {
                        shouldHaveSwitched++;
                        worstLate = Mathf.Max(worstLate, dA - dB);
                    }
                }
                else if (brain.Target == b.Health && float.IsNaN(marginAtSwitch))
                {
                    marginAtSwitch = dA - dB;
                    if (marginAtSwitch < brain.SwitchMargin - 0.15f) switchedEarly++;
                }
            }
            yield return RunUntil(() => Flat(skeleton.Position, a.Position) < 2.2f, 10f, Watch);
            Assert.AreEqual(a.Health, brain.Target);
            Assert.That(bNearest, Is.LessThan(brain.AggroRange - 0.5f), "B never came well into the skeleton's range: this test does not test what it is for");

            // A runs off to the east, past B. The skeleton follows; once B is the nearer one by the margin, it turns to B.
            running = true;
            a.Feed.Source = dt => running ? new CharacterIntent { Move = new Vector2(1f, 0f), Run = true, HasAim = true, AimPoint = a.Position + Vector3.right * 5f } : new CharacterIntent();
            yield return RunUntil(() => brain.Target == b.Health, 15f, Watch);
            Assert.AreEqual(b.Health, brain.Target, "the skeleton did not turn to the enemy that was nearer by more than the margin");
            yield return Run(2.5f, Watch);
            running = false;
            // And it stays with B, who is next to it now, and fights it.
            yield return RunUntil(() => ledger.Count(skeleton, b) >= 1, 15f, Watch);
            Debug.Log($"[TEST] skeleton and a nearer enemy: while A was the target B came as near as {N(bNearest)} m; it turned to B when B was nearer by {N(marginAtSwitch)} m (margin {N(brain.SwitchMargin)} m); " +
                      $"{shouldHaveSwitched} frame(s) in which it should have turned already (by up to {N(worstLate)} m), {switchedEarly} turn(s) too early; blows on A {ledger.Count(skeleton, a)}, on B {ledger.Count(skeleton, b)}");
            Assert.AreEqual(0, switchedEarly, "the skeleton turned to an enemy that was not nearer by the margin");
            Assert.AreEqual(0, shouldHaveSwitched, "the skeleton kept its target although another enemy was nearer by more than the margin");
            Assert.That(marginAtSwitch, Is.EqualTo(brain.SwitchMargin).Within(0.3f));
            Assert.AreEqual(b.Health, brain.Target, "the skeleton did not stay with the enemy it had turned to");
            Assert.That(ledger.Count(skeleton, b), Is.GreaterThanOrEqualTo(1), "the skeleton did not fight the enemy it had turned to");
            AssertNoErrors("skeleton and a nearer enemy");
        }

        [UnityTest]
        public IEnumerator ATargetThatStepsBackWhenTheSwordGoesUp_IsNotHit_TheCutGoesThroughTheAir()
        {
            // What an attentive player does: the moment the skeleton raises its sword (and a
            // quarter of a second to see it), walk backwards, facing it, until the cut is over.
            const float reaction = 0.25f;
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var dodger = MakeCharacter("Dodger", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
            var ledger = new Ledger(skeleton, dodger);
            var brain = skeleton.Brain;
            float seen = 0f;
            dodger.Feed.Source = dt =>
            {
                var intent = new CharacterIntent { HasAim = true, AimPoint = skeleton.Position };
                bool attack = brain.Phase == SkeletonPhase.WindUp || brain.Phase == SkeletonPhase.Cut;
                seen = attack ? seen + dt : 0f;
                if (seen < reaction) return intent;
                var away = dodger.Position - skeleton.Position;
                away.y = 0f;
                away.Normalize();
                intent.Move = new Vector2(away.x, away.z);
                return intent;
            };

            int cuts = 0;
            var atTheCut = new List<string>();
            var atTheStart = new List<string>();
            int attacks = 0;
            double began = Time.timeAsDouble;
            yield return RunUntil(() => brain.CutsMade >= 5 && brain.Phase != SkeletonPhase.Cut, 60f, () =>
            {
                float d = Flat(skeleton.Position, dodger.Position);
                if (brain.AttacksStarted > attacks)
                {
                    attacks = brain.AttacksStarted;
                    atTheStart.Add(N(d));
                }
                if (brain.CutsMade > cuts)
                {
                    cuts = brain.CutsMade;
                    atTheCut.Add(N(d));
                }
            });
            yield return Run(0.5f);
            Debug.Log($"[TEST] stepping back from the wind-up (reaction {N(reaction)} s): {brain.AttacksStarted} attack(s) begun at {string.Join(", ", atTheStart)} m, {brain.CutsMade} cut(s) made with the target at {string.Join(", ", atTheCut)} m, " +
                      $"{ledger.Count(skeleton, dodger)} blow(s) landed for {N(ledger.Sum(skeleton, dodger), "F1")} in {N(Time.timeAsDouble - began)} s; the dodger has {N(dodger.Health.Current, "F1")}; blows:{ledger.Describe(skeleton)}");
            Assert.That(brain.CutsMade, Is.GreaterThanOrEqualTo(5), "the skeleton did not make five cuts in a minute");
            Assert.AreEqual(0, ledger.Count(skeleton, dodger), "a target that stepped back when the sword went up was hit all the same");
            Assert.AreEqual(dodger.Health.MaxHealth, dodger.Health.Current);
            AssertNoErrors("stepping back from the wind-up");
        }

        [UnityTest]
        public IEnumerator Skeleton_ThatLayOnTheGroundWhileItsTargetGotUp_StillLeavesItItsTimeOnItsFeet()
        {
            // Both are put on the ground (SetLimp, what a knockdown does to a body; no blow is
            // faked), the skeleton first and for a shorter time: the player gets off the ground
            // while the skeleton still lies there, and is on its feet again just before the
            // skeleton is. The skeleton saw none of that standing up; it must wait all the same.
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
            player.Health.MaxHealth = 100000f;
            var ledger = new Ledger(skeleton, player);
            var brain = skeleton.Brain;
            yield return RunUntil(() => ledger.Count(skeleton, player) >= 1, 12f);
            Assert.AreEqual(1, ledger.Count(skeleton, player), "the skeleton did not land its first blow");
            yield return RunUntil(() => brain.Phase == SkeletonPhase.Recover && skeleton.Arm.State == SwordArmState.Guard, 5f);
            Assert.AreEqual(SkeletonPhase.Recover, brain.Phase);

            skeleton.Ragdoll.SetLimp(true, 2.5f);
            yield return null;
            Assert.AreEqual(SkeletonPhase.Down, brain.Phase, "the skeleton is not down");
            player.Ragdoll.SetLimp(true, 2.8f);
            double knockedAt = Time.timeAsDouble;

            int attacks = brain.AttacksStarted;
            double offTheGroundAt = -1, onItsFeetAt = -1, skeletonUpAt = -1, attackAt = -1;
            bool skeletonDownWhenThePlayerGotOffTheGround = false;
            yield return RunUntil(() => attackAt >= 0, 25f, () =>
            {
                double now = Time.timeAsDouble;
                if (offTheGroundAt < 0 && !player.Ragdoll.IsLimp)
                {
                    offTheGroundAt = now;
                    skeletonDownWhenThePlayerGotOffTheGround = brain.Phase == SkeletonPhase.Down;
                }
                // "On its feet" as the brain counts it: not limp, and its strength back.
                if (offTheGroundAt >= 0 && onItsFeetAt < 0 && !player.Ragdoll.IsLimp && player.Ragdoll.Strength >= 0.7f) onItsFeetAt = now;
                if (skeletonUpAt < 0 && brain.Phase != SkeletonPhase.Down) skeletonUpAt = now;
                if (brain.AttacksStarted > attacks) attackAt = now;
            });
            Debug.Log($"[TEST] skeleton down while its target got up: the player was off the ground {N(offTheGroundAt - knockedAt)} s after it was put there (the skeleton still down: {skeletonDownWhenThePlayerGotOffTheGround}), " +
                      $"on its feet after {N(onItsFeetAt - knockedAt)} s; the skeleton was up after {N(skeletonUpAt - knockedAt)} s and began its next attack after {N(attackAt - knockedAt)} s: " +
                      $"{N(attackAt - onItsFeetAt)} s after the player was on its feet (GetUpGrace {N(brain.GetUpGrace)} s)");
            Assert.That(attackAt, Is.GreaterThanOrEqualTo(0), "the skeleton did not attack again in 25 s");
            Assert.IsTrue(skeletonDownWhenThePlayerGotOffTheGround, "the skeleton was up before the player got off the ground: this test does not test what it is for");
            Assert.That(onItsFeetAt, Is.GreaterThanOrEqualTo(0));
            Assert.That(attackAt - onItsFeetAt, Is.GreaterThan(brain.GetUpGrace - 0.05), "the skeleton, which lay on the ground while its target got up, attacked it before it had had its time on its feet");
            AssertNoErrors("skeleton down while its target got up");
        }

        // ------------------------------------------------------------------ things in the way

        /// <summary>
        /// The skeleton at the origin, the target straight ahead (+Z) and the obstacle between
        /// them. It must get round it: at least <paramref name="roundBy"/> metres to the side of
        /// the straight line, without the obstacle having given way.
        /// </summary>
        IEnumerator ReachesTargetBehind(string what, GameObject obstacle, Vector3 targetAt, float within, float roundBy)
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", targetAt, 180f, Faction.Players);
            player.Health.MaxHealth = 100000f;
            var ledger = new Ledger(skeleton, player);
            var brain = skeleton.Brain;
            var obstacleStart = obstacle.transform.position;
            float straight = Flat(skeleton.Position, player.Position);
            Assert.That(straight, Is.LessThan(brain.AggroRange), "the target is out of the skeleton's range");

            double began = Time.timeAsDouble, inReachAt = -1, blowAt = -1;
            float walked = 0f, maxOffLine = 0f;
            var last = skeleton.Position;
            yield return RunUntil(() => blowAt >= 0, within + 10f, () =>
            {
                var now = skeleton.Position;
                walked += Flat(last, now);
                last = now;
                maxOffLine = Mathf.Max(maxOffLine, Mathf.Abs(now.x));
                if (inReachAt < 0 && Flat(now, player.Position) <= brain.AttackRange) inReachAt = Time.timeAsDouble;
                if (ledger.Count(skeleton, player) > 0) blowAt = Time.timeAsDouble;
            });
            Debug.Log($"[TEST] skeleton round {what}: target {N(straight)} m away in a straight line; in reach after {N(inReachAt - began)} s, first blow after {N(blowAt - began)} s; " +
                      $"walked {N(walked)} m, up to {N(maxOffLine)} m off the straight line, sidesteps {brain.Sidesteps}; " +
                      $"the obstacle moved {N(Flat(obstacleStart, obstacle.transform.position))} m; skeleton at {skeleton.Position}, phase {brain.Phase}");
            Assert.That(inReachAt, Is.GreaterThanOrEqualTo(0), $"the skeleton never got within reach of a target behind {what}");
            Assert.That(inReachAt - began, Is.LessThan(within), $"the skeleton took too long to get round {what}");
            Assert.That(blowAt, Is.GreaterThanOrEqualTo(0), $"the skeleton never hit the target behind {what}");
            Assert.That(maxOffLine, Is.GreaterThan(roundBy), $"the skeleton did not go round {what}: it never left the straight line by more than {N(maxOffLine)} m");
            Assert.That(Flat(obstacleStart, obstacle.transform.position), Is.LessThan(0.25f), $"the skeleton did not go round {what}: it pushed it out of the way");
            Assert.AreEqual(0, ledger.Damaged[skeleton]);
            AssertNoErrors("skeleton round " + what);
        }

        [UnityTest]
        public IEnumerator Skeleton_ReachesATargetBehindAPillar()
        {
            // A pillar as in the sandbox (1 x 2.5 x 1 m, fixed), square in the way.
            var pillar = MakeBox("Pillar", new Vector3(0f, 1.25f, 2.6f), new Vector3(1f, 2.5f, 1f), loose: false);
            yield return ReachesTargetBehind("a pillar", pillar, new Vector3(0f, 0f, 5.2f), within: 10f, roundBy: 0.8f);
        }

        [UnityTest]
        public IEnumerator Skeleton_ReachesATargetStandingRightBehindAPillar()
        {
            // The pillar's far face is 0.6 m in front of the target: there is no place to cut from on this side of it.
            var pillar = MakeBox("Pillar", new Vector3(0f, 1.25f, 3.6f), new Vector3(1f, 2.5f, 1f), loose: false);
            yield return ReachesTargetBehind("a pillar the target hides behind", pillar, new Vector3(0f, 0f, 4.7f), within: 12f, roundBy: 0.8f);
        }

        [UnityTest]
        public IEnumerator Skeleton_ReachesATargetBehindACrate()
        {
            // The sandbox's biggest loose crate (0.9 m, 12.9 kg), square in the way.
            var crate = MakeBox("Crate", new Vector3(0f, 0.46f, 2.6f), Vector3.one * 0.9f, loose: true);
            // Half its width and half the body's: no way past it nearer to the line than that.
            yield return ReachesTargetBehind("a crate", crate, new Vector3(0f, 0f, 5.2f), within: 10f, roundBy: 0.7f);
        }
    }
}
