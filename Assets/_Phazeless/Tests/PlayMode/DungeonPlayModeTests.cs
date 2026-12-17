using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The dungeon (roadmap step 5, offline): the generator, the world built from a layout,
    /// doors, rooms waking and clearing, skeletons finding their way round walls, the next
    /// floor, and the real Dungeon scene. Every blow in here is a real collision of a blade
    /// with a body; nothing in here calls Health.ApplyHit.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        const float Dt = 1f / 60f;
        const string DungeonScenePath = "Assets/_Phazeless/Scenes/Dungeon.unity";

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        Scene _scene, _loadedScene;
        readonly List<string> _errors = new List<string>();

        static string N(float v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);
        static string N(double v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

        void OnLog(string message, string stackTrace, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert) _errors.Add($"{type}: {message}\n{stackTrace}");
        }

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            // These tests are of the altar, the cards and a choice, written when every room with enemies
            // had a reward: they keep that rule. Where rewards are now (two a floor): SkeletonPlayModeTests.Cards.
            RewardDefaults.EveryEnemyRoom = true;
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
            // An empty scene of our own: everything made here lands in it and goes with it.
            _scene = SceneManager.CreateScene("Dungeon Test");
            SceneManager.SetActiveScene(_scene);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            LootRules.DropAllForTests = false;
            RunLogSettings.DirectoryForTests = null;
            RewardDefaults.EveryEnemyRoom = false;
            Application.logMessageReceived -= OnLog;
            if (_loadedScene.IsValid() && _loadedScene.isLoaded)
            {
                if (SceneManager.sceneCount == 1 || SceneManager.GetActiveScene() == _loadedScene)
                    SceneManager.SetActiveScene(SceneManager.CreateScene("After Dungeon Scene Test"));
                yield return SceneManager.UnloadSceneAsync(_loadedScene);
            }
            _loadedScene = default;
            if (_scene.IsValid() && _scene.isLoaded) yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
        }

        void AssertNoErrors(string test) =>
            Assert.IsEmpty(_errors, test + ": errors were logged:\n" + string.Join("\n", _errors));

        // ------------------------------------------------------------------ helpers (as in SkeletonPlayModeTests)

        /// <summary>Stands in for PlayerController: applies the intent of <see cref="Source"/> once per frame through the CharacterIntentDriver.</summary>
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
            public IntentFeed Feed;
            public Vector3 Position => Ragdoll.Pelvis.position;
            public override string ToString() => Go.name;
        }

        /// <summary>A character as the offline player is built, driven by the test (or nothing) instead of the devices.</summary>
        static Fighter MakeCharacter(string name, Vector3 feet, float yaw, Faction faction, bool armed = true, bool feed = true)
        {
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(feet, Quaternion.Euler(0f, yaw, 0f));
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
            if (feed) f.Feed = go.AddComponent<IntentFeed>();
            Physics.SyncTransforms();
            return f;
        }

        static float Flat(Vector3 a, Vector3 b)
        {
            a.y = b.y = 0f;
            return Vector3.Distance(a, b);
        }

        static Vector3 V3(Vector2 v, float y = 0f) => new Vector3(v.x, y, v.y);

        static IEnumerator Run(float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        static IEnumerator RunUntil(System.Func<bool> condition, float seconds, System.Action eachFrame = null)
        {
            double end = Time.timeAsDouble + seconds;
            while (!condition() && Time.timeAsDouble < end)
            {
                yield return null;
                eachFrame?.Invoke();
            }
        }

        /// <summary>Walks to a world point (round walls on the dungeon's grid if one is given), then asks for nothing.</summary>
        static System.Func<float, CharacterIntent> WalkTo(Fighter who, System.Func<Vector3> point, DungeonNavGrid nav = null, float stopAt = 0.3f)
        {
            return dt =>
            {
                var intent = new CharacterIntent();
                var goal = point();
                var self = who.Position;
                var next = goal;
                if (nav != null && nav.TryGetNextWaypoint(new Vector2(self.x, self.z), new Vector2(goal.x, goal.z), out var wp)) next = V3(wp);
                var to = next - self;
                to.y = 0f;
                if (Flat(goal, self) <= stopAt || to.sqrMagnitude < 1e-4f) return intent;
                var dir = to.normalized;
                intent.Move = new Vector2(dir.x, dir.z);
                intent.HasAim = true;
                intent.AimPoint = new Vector3(next.x, self.y, next.z);
                return intent;
            };
        }

        static DungeonRun MakeRun(string name = "Dungeon")
        {
            var go = new GameObject(name);
            var run = go.AddComponent<DungeonRun>();
            run.StartOnItsOwn = false;
            return run;
        }

        static List<Health> AllSkeletons(DungeonRun run, int room)
        {
            var list = new List<Health>();
            foreach (var s in run.Skeletons[room]) list.Add(s.GetComponent<Health>());
            return list;
        }

        // ------------------------------------------------------------------ what the skeletons hold

        static List<Loadout> HeldOnFloor(int seed)
        {
            var run = MakeRun($"Dungeon {seed}");
            run.Seed = seed;
            run.StartFloor(0);
            var held = new List<Loadout>();
            foreach (var room in run.Skeletons)
                foreach (var brain in room)
                {
                    var arm = brain.GetComponent<SwordArmController>();
                    Assert.IsTrue(arm.EnsureInitialized());
                    if (CombatSettings.CurrentMode == CombatMode.Committed) Assert.AreEqual(EnemyMix.HoldsAt(run.Layout, run.Skeletons.ToList().IndexOf(room), brain.Kind, brain.Seed), arm.Loadout);
                    Assert.AreEqual(arm.Loadout.HasShield(), arm.Shield != null);
                    held.Add(arm.Loadout);
                }
            run.gameObject.SetActive(false);
            Object.Destroy(run.gameObject);
            return held;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Skeletons_HoldWhatTheirSeedsSay_TheSameEveryTime_AndEveryLoadoutOccurs()
        {
            var all = new HashSet<Loadout>();
            foreach (int seed in new[] { 5, 12, 31, 7, 18, 40, 66 })
            {
                var first = HeldOnFloor(seed);
                yield return null;
                var again = HeldOnFloor(seed);
                yield return null;
                Assert.That(first.Count, Is.GreaterThan(5));
                CollectionAssert.AreEqual(first, again, $"seed {seed}");
                all.UnionWith(first);
            }
            // Every one that some kind of enemy may hold (not the brute: there is none at «Спокойно», at which tests run).
            var held = new HashSet<Loadout>();
            foreach (var kind in Enemies.All) if (kind.Kind != EnemyKind.Brute) held.UnionWith(kind.Holds);
            CollectionAssert.AreEquivalent(held, all, string.Join(", ", all));
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Skeletons_InTheFreeAimMode_AllHoldTheSword()
        {
            foreach (var held in HeldOnFloor(12)) Assert.AreEqual(Loadout.Sword, held);
            yield return null;
        }

        // ------------------------------------------------------------------ the generator (pure)

        [Test]
        public void Generator_SameSeed_GivesTheSameLayout_DifferentSeedsGiveDifferentOnes()
        {
            var p = DungeonParameters.Default;
            var seen = new Dictionary<uint, int>();
            for (int seed = 1; seed <= 40; seed++)
            {
                var a = DungeonGenerator.Generate(seed, p);
                var b = DungeonGenerator.Generate(seed, p);
                Assert.AreEqual(a.Signature, b.Signature, $"seed {seed}: two layouts from the same seed differ");
                Assert.AreEqual(a.Signature, a.ComputeSignature(), $"seed {seed}: the stored signature is not the layout's");
                // The signature is only a hash: the same seed must give the same numbers too.
                Assert.AreEqual(a.Rooms.Count, b.Rooms.Count);
                for (int r = 0; r < a.Rooms.Count; r++)
                {
                    Assert.AreEqual(a.Rooms[r].Interior.ToString(), b.Rooms[r].Interior.ToString());
                    CollectionAssert.AreEqual(a.Rooms[r].EnemySpawns, b.Rooms[r].EnemySpawns);
                    Assert.AreEqual(a.Rooms[r].Crates.Count, b.Rooms[r].Crates.Count);
                }
                Assert.AreEqual(a.Solids.Count, b.Solids.Count);
                Assert.AreEqual(a.Exit, b.Exit);
                Assert.IsFalse(seen.ContainsKey(a.Signature), $"seeds {seed} and {(seen.ContainsKey(a.Signature) ? seen[a.Signature] : 0)} gave the same layout");
                seen[a.Signature] = seed;
            }
            // Another floor (more enemies) or another room count is another layout.
            Assert.AreNotEqual(DungeonGenerator.Generate(7, p).Signature, DungeonGenerator.Generate(7, new DungeonParameters { RoomCount = 4, MinRoomSize = 8, MaxRoomSize = 14 }).Signature);
            var deeper = p;
            deeper.Floor = 3;
            Assert.AreNotEqual(DungeonGenerator.Generate(7, p).Signature, DungeonGenerator.Generate(7, deeper).Signature);
        }

        [Test]
        public void Generator_ManySeeds_GiveValidLayouts()
        {
            int layouts = 0, chains = 0, turning = 0, innerWalls = 0, pillars = 0, crates = 0;
            float smallest = float.MaxValue, largest = 0f;
            var report = new List<string>();
            foreach (int rooms in new[] { 2, 6, 12 })
                for (int floor = 0; floor < 3; floor++)
                    for (int seed = 1; seed <= 100; seed++)
                    {
                        var p = DungeonParameters.Default;
                        p.RoomCount = rooms;
                        p.Floor = floor;
                        var layout = DungeonGenerator.Generate(seed, p);
                        string what = $"seed {seed}, {rooms} rooms, floor {floor + 1}";
                        layouts++;
                        Assert.AreEqual(rooms, layout.Rooms.Count, what);
                        Assert.AreEqual(rooms - 1, layout.Doors.Count, what);

                        // No room on top of another, nor a corridor on a room it does not join.
                        for (int i = 0; i < rooms; i++)
                        {
                            var ri = layout.Rooms[i].Interior;
                            smallest = Mathf.Min(smallest, Mathf.Min(ri.Width, ri.Depth));
                            largest = Mathf.Max(largest, Mathf.Max(ri.Width, ri.Depth));
                            for (int j = i + 1; j < rooms; j++)
                                Assert.IsFalse(ri.Inflated(DungeonLayout.WallThickness).Overlaps(layout.Rooms[j].Interior.Inflated(DungeonLayout.WallThickness)),
                                    $"{what}: rooms {i} and {j} overlap");
                            foreach (var d in layout.Doors)
                                if (d.FromRoom != i && d.ToRoom != i)
                                    Assert.IsFalse(d.Corridor.Inflated(DungeonLayout.WallThickness).Overlaps(ri.Inflated(DungeonLayout.WallThickness)), $"{what}: door {d.Index}'s corridor runs into room {i}");
                        }

                        // Every door joins one room to the next, through both their walls.
                        Direction? lastDir = null;
                        bool turns = false;
                        foreach (var d in layout.Doors)
                        {
                            Assert.AreEqual(d.FromRoom + 1, d.ToRoom, what);
                            Assert.AreEqual(d.Index, layout.Rooms[d.FromRoom].ExitDoor, what);
                            Assert.AreEqual(d.Index, layout.Rooms[d.ToRoom].EntryDoor, what);
                            Assert.That(TouchesEdge(d.Corridor, layout.Rooms[d.FromRoom].Interior), $"{what}: door {d.Index} does not open on room {d.FromRoom}");
                            Assert.That(TouchesEdge(d.Corridor, layout.Rooms[d.ToRoom].Interior), $"{what}: door {d.Index} does not open on room {d.ToRoom}");
                            Assert.That(layout.Rooms[d.FromRoom].Interior.Inflated(DungeonLayout.WallThickness).Contains(d.Leaf.Center), $"{what}: door {d.Index}'s leaf is not in its room's wall");
                            float length = Directions.AlongZ(d.Direction) ? d.Corridor.Depth : d.Corridor.Width;
                            Assert.That(length, Is.InRange(1f - 1e-3f, 4f + 1e-3f), $"{what}: door {d.Index}'s corridor is {N(length)} m long");
                            Assert.AreNotEqual(lastDir.HasValue ? Directions.Opposite(lastDir.Value) : (Direction)(-1), d.Direction, $"{what}: door {d.Index} turns back");
                            if (lastDir.HasValue && lastDir.Value != d.Direction) turns = true;
                            lastDir = d.Direction;
                        }
                        if (turns) turning++;
                        if (rooms > 2) chains++;

                        // Everything that must be reached can be (doors open), spawns on free floor.
                        report.Clear();
                        Assert.AreEqual(0, DungeonGenerator.Problems(layout, report), $"{what}: " + string.Join("; ", report));
                        Assert.AreEqual(0, layout.FirstRoom.EnemySpawns.Count, $"{what}: enemies in the first room");
                        for (int i = 0; i < rooms; i++)
                        {
                            var room = layout.Rooms[i];
                            Assert.AreEqual(DungeonGenerator.EnemiesFor(i, floor), room.EnemySpawns.Count, $"{what}: room {i} has the wrong number of enemies");
                            foreach (var s in room.EnemySpawns)
                            {
                                Assert.That(room.Interior.Contains(s, 1f), $"{what}: an enemy of room {i} stands at {s}, not inside it");
                                foreach (var solid in layout.Solids)
                                    Assert.That(solid.Area.DistanceTo(s), Is.GreaterThanOrEqualTo(DungeonNavGrid.Clearance), $"{what}: an enemy of room {i} stands in or against a {solid.Kind}");
                            }
                            foreach (var c in room.Crates)
                            {
                                crates++;
                                Assert.That(room.Interior.Contains(c.Position, c.Size * 0.5f), $"{what}: a crate of room {i} is not inside it");
                                foreach (var solid in layout.Solids)
                                    Assert.That(solid.Area.DistanceTo(c.Position), Is.GreaterThan(c.Size * 0.71f), $"{what}: a crate of room {i} is in a {solid.Kind}");
                            }
                        }
                        Assert.That(layout.LastRoom.Interior.Contains(layout.Exit, 1f), $"{what}: the exit is not in the last room");
                        foreach (var s in layout.Solids)
                        {
                            if (s.Kind == SolidKind.InnerWall) innerWalls++;
                            if (s.Kind == SolidKind.Pillar) pillars++;
                        }
                    }
            Debug.Log($"[TEST] generator: {layouts} layouts valid; {turning} of the {chains} with three rooms or more turn at least once; rooms {N(smallest, "F0")} to {N(largest, "F0")} m; " +
                      $"{innerWalls} inner walls, {pillars} pillars, {crates} crates in all");
            Assert.That(turning, Is.GreaterThan(chains * 0.9f), "too few layouts turn: the rooms are nearly in a straight line");
            Assert.That(innerWalls, Is.GreaterThan(0), "no inner wall in any layout");
            Assert.That(smallest, Is.LessThan(largest), "every room is the same size");
        }

        static bool TouchesEdge(Box2 corridor, Box2 room)
        {
            const float e = 1e-3f;
            bool overlapX = corridor.MinX < room.MaxX - e && corridor.MaxX > room.MinX + e;
            bool overlapZ = corridor.MinZ < room.MaxZ - e && corridor.MaxZ > room.MinZ + e;
            bool onZ = Mathf.Abs(corridor.MinZ - room.MaxZ) < e || Mathf.Abs(corridor.MaxZ - room.MinZ) < e;
            bool onX = Mathf.Abs(corridor.MinX - room.MaxX) < e || Mathf.Abs(corridor.MaxX - room.MinX) < e;
            return (overlapX && onZ) || (overlapZ && onX);
        }

        [Test]
        public void NavGrid_AClosedDoorCutsTheWay_AnOpenOneJoinsTheRooms()
        {
            var layout = DungeonGenerator.Generate(3, DungeonParameters.Default);
            var nav = new DungeonNavGrid(layout, doorsClosed: true);
            var door = layout.Doors[1];
            Assert.IsFalse(nav.Reachable(door.InFrontOf, door.Beyond), "a closed door lets the path through");
            // The first room's own floor is all one piece with every door closed; its way out is not.
            Assert.IsTrue(nav.Reachable(layout.PlayerStarts[0], layout.Doors[0].InFrontOf), "the first room is cut in two");
            Assert.IsFalse(nav.Reachable(layout.PlayerStarts[0], layout.Doors[0].Beyond), "the first room's closed door lets the path through");
            nav.SetDoorOpen(1, true);
            Assert.IsTrue(nav.Reachable(door.InFrontOf, door.Beyond), "an open door does not let the path through");
            var path = new List<Vector2>();
            Assert.IsTrue(nav.FindPath(door.InFrontOf, door.Beyond, path));
            foreach (var p in path) Assert.IsTrue(nav.IsWalkableAt(p));
        }

        [UnityTest]
        public IEnumerator Run_ANextFloorThatCannotBeMade_LeavesThePresentFloorAsItIs()
        {
            var run = MakeRun();
            run.Seed = 3;
            Assert.IsTrue(run.StartFloor(0));
            var world = run.World;
            uint signature = run.Layout.Signature;
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("made to fail by a test"));
            DungeonGenerator.FailForTests = seed => seed == 4;
            bool built;
            try { built = run.StartFloor(1); }
            finally { DungeonGenerator.FailForTests = null; }
            yield return null;
            Assert.IsFalse(built);
            Assert.AreEqual(0, run.Floor, "the floor number moved on");
            Assert.IsTrue(world != null && world == run.World, "the present floor was taken away");
            Assert.AreEqual(signature, run.Layout.Signature);
            Assert.IsTrue(run.World.gameObject.activeInHierarchy);
            Assert.IsTrue(run.StartFloor(1), "the next floor could not be built once the generator worked again");
            Object.Destroy(run.gameObject);
            _errors.RemoveAll(e => e.Contains("made to fail by a test"));
            AssertNoErrors("next floor failing");
        }

        /// <summary>Move a whole character (every body of it) by <paramref name="offset"/>, as if it had been thrown there.</summary>
        static void Throw(GameObject character, Vector3 offset)
        {
            foreach (var rb in character.GetComponentsInChildren<Rigidbody>())
            {
                rb.position += offset;
                rb.transform.position += offset;
                rb.linearVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
        }

        [UnityTest]
        public IEnumerator Room_ASkeletonThrownOutOfTheDungeon_Dies_AndItsRoomStillClears()
        {
            var run = MakeRun();
            var p = DungeonParameters.Default;
            p.RoomCount = 3;
            run.Parameters = p;
            run.Seed = 21;
            run.StartFloor(0); // one skeleton in room 1
            var skeleton = run.Skeletons[1][0];
            var health = skeleton.GetComponent<Health>();
            var door = run.World.Doors[1];
            // Far beyond every wall: no floor under it.
            var bounds = run.Layout.Bounds();
            Throw(skeleton.gameObject, new Vector3(bounds.MaxX + 30f - skeleton.transform.position.x, 0f, 0f));
            double thrown = Time.timeAsDouble;
            yield return RunUntil(() => door.IsOpen, 10f);
            Debug.Log($"[TEST] lost skeleton: dead {health.IsDead} after {N(Time.timeAsDouble - thrown)} s, at y {N(skeleton.GetComponent<ActiveRagdoll>().Pelvis.position.y)}; room 1 clear {run.IsCleared(1)}, door 1 open {door.IsOpen}");
            Assert.IsTrue(health.IsDead, "a skeleton out of the dungeon did not die");
            Assert.IsTrue(run.IsCleared(1) && door.IsOpen, "its room did not clear");
            Object.Destroy(run.gameObject);
            AssertNoErrors("lost skeleton");
        }

        [UnityTest]
        public IEnumerator Room_ASkeletonLyingOnTopOfAWall_Dies_AndItsRoomStillClears()
        {
            // Two rooms by hand; room 0 has a wall block 2 m thick (so a body can lie on it) and one skeleton.
            var layout = new DungeonLayout { Seed = 0, Parameters = DungeonParameters.Default };
            layout.Rooms.Add(new RoomLayout { Index = 0, Interior = new Box2(0f, 0f, 14f, 12f) });
            layout.Rooms.Add(new RoomLayout { Index = 1, Interior = new Box2(0f, 13f, 14f, 23f) });
            DungeonGenerator.Join(layout, 0, 1, Direction.North, 11);
            DungeonGenerator.AddWalls(layout);
            var block = new Box2(0f, 5f, 6f, 7f);
            layout.Solids.Add(new Solid { Kind = SolidKind.InnerWall, Room = 0, Area = block });
            layout.Rooms[0].EnemySpawns.Add(new Vector2(10f, 3f));
            layout.Rooms[0].EnemiesFace = new Vector2(10f, 10f);
            layout.PlayerStarts.Add(new Vector2(2.5f, 17f));
            layout.PlayersFace = Vector2.down;
            layout.Exit = new Vector2(11.5f, 20.5f);
            layout.Signature = layout.ComputeSignature();
            var run = MakeRun();
            run.StartWithLayout(layout);
            var skeleton = run.Skeletons[0][0];
            var body = skeleton.GetComponent<ActiveRagdoll>();
            var health = skeleton.GetComponent<Health>();
            // Put on the top of the block lying flat (limp), as a body thrown up there would land:
            // turned a quarter round about x at its pelvis, the pelvis 0.25 m above the top.
            body.SetLimp(true, 30f);
            var pivot = body.Pelvis.position;
            var top = new Vector3(block.Center.x, DungeonLayout.WallHeight + 0.25f, block.Center.y);
            var lay = Quaternion.Euler(-90f, 0f, 0f);
            foreach (var rb in skeleton.GetComponentsInChildren<Rigidbody>())
            {
                var p = top + lay * (rb.position - pivot);
                var r = lay * rb.rotation;
                rb.position = p;
                rb.rotation = r;
                rb.transform.SetPositionAndRotation(p, r);
                rb.linearVelocity = Vector3.zero;
                rb.angularVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
            float lowest = float.MaxValue, highest = float.MinValue, atDeath = float.NaN;
            double put = Time.timeAsDouble, diedAt = -1;
            health.Died += () => { atDeath = body.Pelvis.position.y; diedAt = Time.timeAsDouble - put; };
            yield return RunUntil(() => run.World.Doors[0].IsOpen, 6f, () =>
            {
                if (health.IsDead) return;
                lowest = Mathf.Min(lowest, body.Pelvis.position.y);
                highest = Mathf.Max(highest, body.Pelvis.position.y);
            });
            Debug.Log($"[TEST] skeleton on a wall top: pelvis between {N(lowest)} and {N(highest)} m while alive, {N(atDeath)} m when it died after {N(diedAt)} s; room 0 clear {run.IsCleared(0)}");
            Assert.That(lowest, Is.GreaterThan(DungeonLayout.WallHeight - 0.3f), "the body fell off the wall top: this test shows nothing");
            // Lying, not standing (a body standing up there has its pelvis about 3.5 m up).
            Assert.That(highest, Is.LessThan(DungeonLayout.WallHeight + 0.65f), "the body was not lying on the wall top");
            Assert.That(atDeath, Is.LessThan(DungeonLayout.WallHeight + 0.5f), "it died standing, not lying: the lying case is not what was tested");
            Assert.IsTrue(health.IsDead, "a skeleton lying on a wall top did not die");
            Assert.IsTrue(run.IsCleared(0) && run.World.Doors[0].IsOpen, "its room did not clear");
            Object.Destroy(run.gameObject);
            AssertNoErrors("skeleton on a wall top");
        }

        [UnityTest]
        public IEnumerator Room_WhoseSkeletonsAreDestroyedWithoutDying_StillClears()
        {
            var run = MakeRun();
            var p = DungeonParameters.Default;
            p.RoomCount = 3;
            run.Parameters = p;
            run.Seed = 21;
            run.StartFloor(2); // two skeletons in room 1
            Assert.AreEqual(2, run.Skeletons[1].Count);
            foreach (var s in run.Skeletons[1]) Object.Destroy(s.gameObject);
            yield return null;
            yield return null;
            Assert.IsTrue(run.IsCleared(1) && run.World.Doors[1].IsOpen, "a room whose skeletons are gone did not clear");
            Assert.IsFalse(run.IsCleared(2), "the next room cleared too");
            Object.Destroy(run.gameObject);
            AssertNoErrors("gone skeletons");
        }

        [UnityTest]
        public IEnumerator Player_WhoFallsOutOfTheDungeon_IsPutBackAtTheFloorsStart()
        {
            var go = new GameObject("Dungeon");
            go.SetActive(false);
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = 7;
            boot.NoEnemies = true;
            go.SetActive(true);
            var old = boot.Player;
            var bounds = boot.Run.Layout.Bounds();
            Throw(old, new Vector3(0f, 0f, bounds.MinZ - 30f));
            yield return RunUntil(() => boot.Player != old, 10f);
            Assert.IsTrue(boot.Player != old && boot.Player != null, "the player who fell out was not put back");
            yield return Run(2f);
            var body = boot.Player.GetComponent<ActiveRagdoll>();
            var start = V3(boot.Run.Layout.PlayerStarts[0]);
            Debug.Log($"[TEST] lost player: back {N(Flat(body.Pelvis.position, start))} m from the start, pelvis at {N(body.Pelvis.position.y)} m");
            Assert.That(Flat(body.Pelvis.position, start), Is.LessThan(0.5f));
            Assert.That(body.Pelvis.position.y, Is.InRange(0.7f, 1.2f), "the player put back does not stand");
            Assert.IsTrue(old == null, "the player who fell is still there");
            Object.Destroy(go);
            AssertNoErrors("lost player");
        }

        [UnityTest]
        public IEnumerator Door_CountsAsAWayThrough_OnlyOnceItIsAllTheWayDown()
        {
            var run = MakeRun();
            var p = DungeonParameters.Default;
            p.RoomCount = 3;
            run.Parameters = p;
            run.Seed = 21;
            run.StartFloor(0);
            var d = run.Layout.Doors[1];
            var door = run.World.Doors[1];
            door.SetOpen(true);
            Assert.IsTrue(door.IsOpen);
            Assert.IsFalse(door.IsPassable);
            Assert.IsFalse(run.Nav.Reachable(d.InFrontOf, d.Beyond), "the path goes through a door that is still up");
            Assert.IsFalse(run.SamePart(V3(d.InFrontOf), V3(d.Beyond)), "the rooms are one part while the door is still up");
            yield return Run(DungeonDoor.OpenSeconds * 0.5f);
            Assert.IsFalse(run.Nav.Reachable(d.InFrontOf, d.Beyond), "the path goes through a half-sunk door");
            yield return Run(DungeonDoor.OpenSeconds * 0.5f + 0.2f);
            Assert.IsTrue(door.IsPassable);
            Assert.IsTrue(run.Nav.Reachable(d.InFrontOf, d.Beyond), "the path does not go through the door once it is down");
            Assert.IsTrue(run.SamePart(V3(d.InFrontOf), V3(d.Beyond)));
            Object.Destroy(run.gameObject);
            AssertNoErrors("passable door");
        }

        [UnityTest]
        public IEnumerator Run_FollowingAHost_NeverClosesADoorThatIsOpen()
        {
            var run = MakeRun();
            run.FollowsHost = true;
            run.Seed = 21;
            run.StartFloor(0);
            run.ApplyState(new DungeonState { DoorsOpen = 0b11 }, immediately: true);
            Assert.IsTrue(run.World.Doors[1].IsOpen);
            run.ApplyState(new DungeonState { DoorsOpen = 0b01 }, immediately: false); // out of date, or about another floor
            yield return null;
            Assert.IsTrue(run.World.Doors[1].IsOpen, "a door was closed (on whoever might stand in it)");
            Object.Destroy(run.gameObject);
            AssertNoErrors("open only");
        }

        [Test]
        public void CommandLine_SaysWhichSceneAndWhy_AndASeedGivenIsUsedAsItIs()
        {
            DungeonCommandLine Parse(params string[] args) => DungeonCommandLine.Parse(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Prepend(args, "Phazeless.exe")));
            Assert.IsFalse(Parse().GoToSandbox);
            Assert.IsFalse(Parse("-phazelessHost", "7777").GoToSandbox, "host means the dungeon");
            Assert.IsFalse(Parse("-phazelessJoin", "1.2.3.4", "-phazelessTrace", "-phazelessQuitAfter", "5").GoToSandbox);
            Assert.IsTrue(Parse("-phazelessSandbox", "-phazelessHost").GoToSandbox);
            foreach (var only in new[] { "-phazelessBot", "-phazelessSkeletons", "-phazelessTestEvents" })
            {
                var o = Parse(only, "1");
                Assert.IsTrue(o.GoToSandbox, only);
                StringAssert.Contains(only, o.SceneReason);
            }
            StringAssert.Contains("neither", Parse("-phazelessHost").SceneReason);
            var zero = Parse("-phazelessDungeonSeed", "0");
            Assert.AreEqual(0, zero.Seed);
            // ... and the bootstrap uses it: 0 is a seed, not "pick one".
            DungeonBootstrap.SeedOverrideForTests = 0;
            var go = new GameObject("Dungeon");
            try
            {
                go.SetActive(false);
                var boot = go.AddComponent<DungeonBootstrap>();
                boot.ReadCommandLine = false;
                boot.NoEnemies = true;
                go.SetActive(true);
                Assert.AreEqual(0, boot.Run.Layout.Seed, "an explicit seed 0 became a clock seed");
            }
            finally
            {
                DungeonBootstrap.SeedOverrideForTests = null;
                Object.DestroyImmediate(go);
            }
        }

        // ------------------------------------------------------------------ the built world

        [UnityTest]
        public IEnumerator Builder_BuildsWhatTheLayoutSays()
        {
            var layout = DungeonGenerator.Generate(11, DungeonParameters.Default);
            var world = DungeonBuilder.Build(layout, new PrimitiveDungeonModules(), null);
            yield return null;
            float h = DungeonLayout.WallHeight;

            var floors = new List<Box2>(layout.FloorAreas());
            Assert.AreEqual(floors.Count, world.FloorColliders.Count);
            for (int i = 0; i < floors.Count; i++) AssertBox(world.FloorColliders[i], floors[i], -0.5f, 0f, "floor " + i);
            Assert.AreEqual(layout.Solids.Count, world.SolidColliders.Count);
            for (int i = 0; i < layout.Solids.Count; i++) AssertBox(world.SolidColliders[i], layout.Solids[i].Area, 0f, h, $"{layout.Solids[i].Kind} {i}");
            Assert.AreEqual(layout.Doors.Count, world.Doors.Count);
            for (int i = 0; i < layout.Doors.Count; i++)
            {
                var col = world.Doors[i].GetComponent<BoxCollider>();
                AssertBox(col, layout.Doors[i].Leaf, 0f, h, "door " + i);
                Assert.IsTrue(world.Doors[i].GetComponent<Rigidbody>().isKinematic);
                Assert.IsFalse(world.Doors[i].IsOpen, "a door built open");
            }
            int crates = 0;
            foreach (var r in layout.Rooms)
                foreach (var c in r.Crates)
                {
                    var rb = world.Crates[crates++];
                    Assert.That(Flat(rb.position, V3(c.Position)), Is.LessThan(0.01f), "a crate is not where the layout puts it");
                    Assert.That(rb.GetComponent<BoxCollider>().size.x, Is.EqualTo(c.Size).Within(1e-4f));
                    Assert.IsFalse(rb.isKinematic);
                }
            // After the crates, the braziers (hazards are loose bodies too, in the same order on every peer).
            int braziers = 0;
            foreach (var hz in world.Hazards) if (hz is Brazier) Assert.AreSame(hz.GetComponent<Rigidbody>(), world.Crates[crates + braziers++]);
            Assert.AreEqual(crates + braziers, world.Crates.Count);

            // Everything collides on the Default layer, as the sandbox's arena; looks do not collide at all.
            foreach (var col in world.GetComponentsInChildren<Collider>(true))
            {
                Assert.AreEqual(0, col.gameObject.layer, $"{col.name} is not on the Default layer");
                Assert.IsTrue(col.GetComponent<Renderer>() == null, $"{col.name}: a look with a collider");
            }
            Assert.IsNotEmpty(world.GetComponentsInChildren<Renderer>(), "nothing to see");
            foreach (var rend in world.GetComponentsInChildren<Renderer>())
                Assert.IsTrue(rend.sharedMaterial != null && rend.sharedMaterial.name == RuntimeMaterialsName(), $"{rend.name}: a material not made by RuntimeMaterials");

            // Physics agrees: the floor is under every spawn point and start, a wall stops a ray.
            var scene = world.gameObject.scene.GetPhysicsScene();
            foreach (var r in layout.Rooms)
                foreach (var s in r.EnemySpawns)
                {
                    Assert.IsTrue(scene.Raycast(V3(s, 3f), Vector3.down, out var hit, 5f), $"no floor under the spawn point {s}");
                    Assert.That(hit.point.y, Is.EqualTo(0f).Within(1e-3f));
                }
            var wall = layout.Solids[0].Area;
            var across = Directions.AlongZ(layout.Solids[0].Area.Width > layout.Solids[0].Area.Depth ? Direction.North : Direction.East);
            var from = across ? new Vector3(wall.Center.x, 1f, wall.MinZ - 1f) : new Vector3(wall.MinX - 1f, 1f, wall.Center.y);
            Assert.IsTrue(scene.Raycast(from, across ? Vector3.forward : Vector3.right, out _, 2f), "a ray goes through a wall");
            Object.Destroy(world.gameObject);
            AssertNoErrors("builder");
        }

        /// <summary>
        /// Two surfaces in one plane, facing the same way, flicker against each other (reported by a
        /// player: the floor, the walls and the posts in every doorway). Every pair of boxes on
        /// several floors, with the walls at full height and with all of them cut away.
        /// </summary>
        [Test]
        public void Builder_NoTwoSurfacesLieInOnePlane()
        {
            const float together = 0.004f, sliver = 0.004f;
            var found = new List<string>();
            int boxes = 0, shortest = 0;
            for (int seed = 1; seed <= 12; seed++)
            {
                var layout = DungeonGenerator.Generate(seed, DungeonParameters.Default);
                foreach (var d in layout.Doors)
                    if (Mathf.Min(d.Corridor.Width, d.Corridor.Depth) < 1.01f) shortest++;
                var world = DungeonBuilder.Build(layout, new PrimitiveDungeonModules(), null);
                foreach (bool cut in new[] { false, true })
                {
                    if (cut)
                        foreach (var c in world.GetComponentsInChildren<CutawayVisual>())
                            c.transform.localScale = new Vector3(1f, c.CutHeight / c.FullHeight, 1f);
                    var all = new List<(string Name, Bounds Box)>();
                    foreach (var r in world.GetComponentsInChildren<MeshRenderer>())
                        if (r.name != "Crate Look") all.Add(($"{r.transform.parent.name}/{r.name}", r.bounds)); // (crates lie anyhow, on the floor)
                    boxes += all.Count;
                    for (int i = 0; i < all.Count; i++)
                        for (int j = i + 1; j < all.Count; j++)
                        {
                            var a = all[i].Box;
                            var b = all[j].Box;
                            var shared = Vector3.Min(a.max, b.max) - Vector3.Max(a.min, b.min);
                            for (int axis = 0; axis < 3; axis++)
                            {
                                if (shared[(axis + 1) % 3] < sliver || shared[(axis + 2) % 3] < sliver) continue;
                                bool far = Mathf.Abs(a.max[axis] - b.max[axis]) < together;
                                bool near = axis != 1 && Mathf.Abs(a.min[axis] - b.min[axis]) < together; // (nobody sees them from below)
                                if (far || near) found.Add($"seed {seed}{(cut ? ", cut away" : "")}: {all[i].Name} and {all[j].Name}, {"xyz"[axis]} = {N(far ? a.max[axis] : a.min[axis])}");
                            }
                        }
                }
                Object.DestroyImmediate(world.gameObject);
            }
            Debug.Log($"[TEST] surfaces in one plane: {found.Count} among {boxes} boxes ({shortest} corridors no longer than the walls are thick)");
            Assert.That(boxes, Is.GreaterThan(1000), "nothing was built");
            Assert.IsEmpty(found, $"{found.Count} pairs of surfaces flicker, e.g.\n" + string.Join("\n", found.GetRange(0, Mathf.Min(12, found.Count))));
        }

        static string RuntimeMaterialsName() => Phazeless.Core.RuntimeMaterials.Base.name;

        static void AssertBox(BoxCollider col, Box2 area, float bottom, float top, string what)
        {
            var b = col.bounds;
            Assert.That(b.min.x, Is.EqualTo(area.MinX).Within(1e-3f), what);
            Assert.That(b.max.x, Is.EqualTo(area.MaxX).Within(1e-3f), what);
            Assert.That(b.min.z, Is.EqualTo(area.MinZ).Within(1e-3f), what);
            Assert.That(b.max.z, Is.EqualTo(area.MaxZ).Within(1e-3f), what);
            Assert.That(b.min.y, Is.EqualTo(bottom).Within(1e-3f), what);
            Assert.That(b.max.y, Is.EqualTo(top).Within(1e-3f), what);
        }

        // ------------------------------------------------------------------ doors

        [UnityTest]
        public IEnumerator Door_Closed_StopsAWalkingBody_Open_LetsItThrough()
        {
            var layout = DungeonGenerator.Generate(4, DungeonParameters.Default);
            var world = DungeonBuilder.Build(layout, new PrimitiveDungeonModules(), null);
            var d = layout.Doors[0];
            var door = world.Doors[0];
            var dir = V3(Directions.Vector(d.Direction));
            var start = V3(d.InFrontOf) - dir * 1f;
            var walker = MakeCharacter("Walker", start, Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, Faction.Players, armed: false);
            float Past() => Vector3.Dot(walker.Position - V3(d.Center), dir); // > 0: on the far side of the leaf's middle
            var beyond = V3(d.Beyond) + dir * 2f;
            walker.Feed.Source = WalkTo(walker, () => beyond);

            float furthest = float.MinValue;
            var leafStart = door.transform.position;
            yield return Run(8f, () => furthest = Mathf.Max(furthest, Past()));
            Debug.Log($"[TEST] closed door: the walker got to {N(furthest)} m from the door's middle (its leaf is {N(DungeonLayout.LeafThickness)} m thick); the leaf moved {N(Vector3.Distance(leafStart, door.transform.position), "F3")} m");
            Assert.That(furthest, Is.LessThan(-DungeonLayout.LeafThickness * 0.5f), "the walker went into or through the closed door");
            Assert.That(Vector3.Distance(leafStart, door.transform.position), Is.LessThan(1e-3f), "the closed door was pushed");
            Assert.IsFalse(walker.Ragdoll.IsLimp);

            // Open: the leaf sinks into the floor (plain to see), and the walker goes through.
            door.SetOpen(true);
            yield return Run(DungeonDoor.OpenSeconds + 0.2f);
            Assert.That(door.transform.position.y, Is.LessThan(-DungeonLayout.WallHeight + 1e-3f), "the open door did not sink into the floor");
            Assert.That(door.Openness, Is.EqualTo(1f).Within(1e-4f));
            double opened = Time.timeAsDouble;
            yield return RunUntil(() => Flat(walker.Position, beyond) < 0.6f, 12f);
            Debug.Log($"[TEST] open door: the walker reached the next room {N(Time.timeAsDouble - opened)} s after the door was open; past the door by {N(Past())} m");
            Assert.That(Past(), Is.GreaterThan(2f), "the walker did not get through the open door");
            Object.Destroy(walker.Go);
            Object.Destroy(world.gameObject);
            AssertNoErrors("door");
        }

        [UnityTest]
        public IEnumerator Room_ItsDoorOpensExactlyWhenItsLastSkeletonDies_KilledByAnIntentDrivenSword_AndTheDeadStayDead()
        {
            var run = MakeRun();
            var p = DungeonParameters.Default;
            p.RoomCount = 3;
            run.Parameters = p;
            run.Seed = 21;
            run.StartFloor(2); // floor 3: two skeletons in room 1
            var layout = run.Layout;
            Assert.AreEqual(2, run.Skeletons[1].Count, "this test wants two skeletons in room 1");
            Assert.IsTrue(run.World.Doors[0].IsOpen, "the first room has no enemies: its door must be open from the start");
            var exitDoor = run.World.Doors[1];
            Assert.IsFalse(exitDoor.IsOpen);

            // The hunter: a player with a sword, intents only (the dungeon autopilot: walks up,
            // holds Attack, cuts side to side), health out of proportion so balance is not tested.
            var d0 = layout.Doors[0];
            var hunter = MakeCharacter("Hunter", V3(d0.Beyond), 0f, Faction.Players, feed: false);
            hunter.Health.MaxHealth = 5000f;
            hunter.Go.AddComponent<DungeonAutopilot>().Run = run;

            var skeletons = AllSkeletons(run, 1);
            int hunterBlows = 0, skeletonDamage = 0, frame = 0, lastDeathFrame = -1, doorOpenedFrame = -1, openWhileAlive = 0;
            hunter.Arm.Sword.Hit += (hit, target, dmg) => { if (skeletons.Contains(target)) hunterBlows++; };
            foreach (var s in skeletons)
            {
                s.Damaged += (hit, dmg) => skeletonDamage++;
                s.Died += () => { if (skeletons.TrueForAll(x => x.IsDead)) lastDeathFrame = frame; };
            }
            exitDoor.Changed += (door, open) => { if (open && doorOpenedFrame < 0) doorOpenedFrame = frame; };
            double began = Time.timeAsDouble, firstDeath = -1;
            yield return RunUntil(() => skeletons.TrueForAll(x => x.IsDead), 150f, () =>
            {
                frame++;
                int alive = skeletons.FindAll(x => !x.IsDead).Count;
                if (alive > 0 && exitDoor.IsOpen) openWhileAlive++;
                if (alive == 1 && firstDeath < 0) firstDeath = Time.timeAsDouble;
            });
            Debug.Log($"[TEST] room clearing: first skeleton dead after {N(firstDeath - began)} s, the last after {N(Time.timeAsDouble - began)} s; " +
                      $"hunter's blows on them {hunterBlows}, their damage events {skeletonDamage}; hunter at {N(hunter.Health.Current, "F0")} hp; " +
                      $"last death in frame {lastDeathFrame}, door opened in frame {doorOpenedFrame}");
            Assert.IsTrue(skeletons.TrueForAll(x => x.IsDead), "the hunter did not kill both skeletons in 150 s");
            Assert.That(firstDeath, Is.GreaterThan(0), "the skeletons died together: this test does not show 'the last'");
            Assert.AreEqual(0, openWhileAlive, "the door was open while a skeleton of the room was alive");
            Assert.AreEqual(lastDeathFrame, doorOpenedFrame, "the door did not open in the frame the last skeleton died");
            Assert.AreEqual(hunterBlows, skeletonDamage, "the skeletons took damage that was not a blow of the hunter's blade");
            Assert.IsTrue(run.IsCleared(1));
            // The hunter stops (and stands, asking for nothing) rather than walking on into the next room.
            Object.Destroy(hunter.Go.GetComponent<DungeonAutopilot>());
            hunter.Go.AddComponent<IntentFeed>();

            yield return Run(DungeonDoor.OpenSeconds + 0.3f);
            Assert.That(exitDoor.transform.position.y, Is.LessThan(-DungeonLayout.WallHeight + 1e-3f), "the door did not sink");
            // The dead stay dead (the sandbox's skeletons get up after 8 s).
            yield return Run(10f);
            foreach (var s in skeletons) Assert.IsTrue(s.IsDead, "a dungeon skeleton came back to life");
            Object.Destroy(hunter.Go);
            Object.Destroy(run.gameObject);
            AssertNoErrors("room clearing");
        }

        [UnityTest]
        public IEnumerator Skeleton_DoesNotReactToAPlayerBehindAClosedDoor_NorWhileItsRoomSleeps()
        {
            var run = MakeRun();
            run.Seed = 8;
            run.StartFloor(0);
            var layout = run.Layout;
            var d = layout.Doors[0];
            var door = run.World.Doors[0];
            door.SetOpen(false, immediately: true); // closed again, for the test
            var dir = V3(Directions.Vector(d.Direction));

            // The player just in front of the closed door; a skeleton just behind it, well within
            // the 6 m a sandbox skeleton reacts at, facing the door.
            var player = MakeCharacter("Player", V3(d.InFrontOf), Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, Faction.Players, armed: false);
            player.Health.MaxHealth = 5000f;
            var go = new GameObject("Watcher");
            go.transform.SetParent(run.World.transform, false);
            go.transform.SetPositionAndRotation(V3(d.Beyond), Quaternion.LookRotation(-dir));
            var watcher = SkeletonBuilder.Build(go, 3);
            watcher.World = run;
            watcher.AggroRange = run.SkeletonRange;
            watcher.LeashRange = run.SkeletonRange;
            Physics.SyncTransforms();
            var watcherBody = go.GetComponent<ActiveRagdoll>();
            float apart = Flat(player.Position, watcherBody.Pelvis.position);
            Assert.That(apart, Is.LessThan(SkeletonBrain.DefaultAggroRange), "the skeleton is not within a sandbox skeleton's range of the player");
            var startAt = watcherBody.Pelvis.position;

            // The same place without the dungeon's rules: a skeleton there goes for the player.
            var controlGo = new GameObject("Control");
            controlGo.transform.SetParent(run.World.transform, false);
            controlGo.transform.SetPositionAndRotation(V3(d.Beyond) + Vector3.Cross(Vector3.up, dir) * 1.2f, Quaternion.LookRotation(-dir));
            var control = SkeletonBuilder.Build(controlGo, 4);
            Physics.SyncTransforms();
            yield return RunUntil(() => control.Target != null, 2f);
            Assert.AreEqual(player.Health, control.Target, "control: a skeleton without the dungeon's rules did not go for the player behind the door");
            controlGo.SetActive(false);
            Object.Destroy(controlGo);

            // 1. Its room asleep, the door closed: nothing.
            int targeted = 0, moving = 0;
            void Watch()
            {
                if (watcher.Target != null) targeted++;
                if (watcher.LastIntent.Move != Vector2.zero || watcher.LastIntent.Attack) moving++;
            }
            yield return Run(5f, Watch);
            Assert.IsFalse(run.IsAwake(1));
            Assert.AreEqual(0, targeted, "the skeleton of a sleeping room took the player behind the closed door as its target");
            Assert.AreEqual(0, moving, "the skeleton of a sleeping room moved or attacked");

            // 2. Its room awake, the door still closed: still nothing.
            run.Wake(1);
            yield return Run(5f, Watch);
            Debug.Log($"[TEST] behind a closed door: the skeleton {N(apart)} m from the player, phase {watcher.Phase}, moved {N(Flat(startAt, watcherBody.Pelvis.position), "F3")} m; " +
                      $"frames with a target {targeted}, with a move or attack {moving}; the player lost {N(player.Health.MaxHealth - player.Health.Current)} hp");
            Assert.AreEqual(0, targeted, "the skeleton took the player behind the closed door as its target");
            Assert.AreEqual(0, moving, "the skeleton moved or attacked at a player behind a closed door");
            Assert.AreEqual(player.Health.MaxHealth, player.Health.Current);
            Assert.AreEqual(SkeletonPhase.Idle, watcher.Phase);

            // 3. The door opens: now it is the same part of the dungeon, and it comes.
            door.SetOpen(true);
            yield return RunUntil(() => watcher.Target != null, 3f);
            Assert.AreEqual(player.Health, watcher.Target, "with the door open the awake skeleton did not go for the player");
            Object.Destroy(player.Go);
            Object.Destroy(run.gameObject);
            AssertNoErrors("closed door");
        }

        // ------------------------------------------------------------------ path finding

        /// <summary>
        /// Two rooms by hand: room 0 (14 x 12 m) with a long inner wall from its west wall,
        /// the skeleton south of it in the west; the doorway to room 1 (north) at the far east
        /// end; the target in room 1's west, straight north of the skeleton. The way: east along
        /// the inner wall, round its end, north-east to the door, through, and back west.
        /// </summary>
        static DungeonLayout RoundTheWallLayout()
        {
            var layout = new DungeonLayout { Seed = 0, Parameters = DungeonParameters.Default };
            layout.Rooms.Add(new RoomLayout { Index = 0, Interior = new Box2(0f, 0f, 14f, 12f) });
            layout.Rooms.Add(new RoomLayout { Index = 1, Interior = new Box2(0f, 13f, 14f, 23f) });
            DungeonGenerator.Join(layout, 0, 1, Direction.North, 11);
            DungeonGenerator.AddWalls(layout);
            layout.Solids.Add(new Solid { Kind = SolidKind.InnerWall, Room = 0, Area = new Box2(0f, 5.75f, 10f, 6.25f) });
            layout.Rooms[0].EnemySpawns.Add(new Vector2(2.5f, 3f));
            layout.Rooms[0].EnemiesFace = new Vector2(2.5f, 10f);
            layout.PlayerStarts.Add(new Vector2(2.5f, 17f));
            layout.PlayersFace = Vector2.down;
            layout.Exit = new Vector2(11.5f, 20.5f);
            layout.Signature = layout.ComputeSignature();
            return layout;
        }

        IEnumerator SkeletonRoundTheWall(bool pathFinding, float seconds, System.Action<bool, double, int, float> result)
        {
            var layout = RoundTheWallLayout();
            var report = new List<string>();
            Assert.AreEqual(0, DungeonGenerator.Problems(layout, report), string.Join("; ", report));
            var run = MakeRun();
            run.PathFinding = pathFinding;
            run.StartWithLayout(layout);
            var skeleton = run.Skeletons[0][0];
            var target = MakeCharacter("Target", V3(layout.PlayerStarts[0]), 180f, Faction.Players, armed: false);
            target.Health.MaxHealth = 100000f;
            run.World.Doors[0].SetOpen(true, immediately: true);
            run.Wake(0);
            Assert.IsFalse(run.Nav.LineClear(new Vector2(2.5f, 3f), layout.PlayerStarts[0]), "the straight line is not blocked: this test tests nothing");

            int blows = 0;
            var arm = skeleton.GetComponent<SwordArmController>();
            Assert.IsTrue(arm.EnsureInitialized());
            arm.Sword.Hit += (hit, t, dmg) => { if (t == target.Health) blows++; };
            var body = skeleton.GetComponent<ActiveRagdoll>();
            double began = Time.timeAsDouble, firstBlow = -1;
            float walked = 0f;
            var last = body.Pelvis.position;
            yield return RunUntil(() => blows > 0, seconds, () =>
            {
                walked += Flat(last, body.Pelvis.position);
                last = body.Pelvis.position;
                if (blows > 0 && firstBlow < 0) firstBlow = Time.timeAsDouble - began;
            });
            if (blows > 0 && firstBlow < 0) firstBlow = Time.timeAsDouble - began;
            Debug.Log($"[TEST] round the wall, path finding {(pathFinding ? "on" : "off")}: {blows} blow(s), the first after {N(firstBlow)} s; walked {N(walked)} m; " +
                      $"waypoint frames {skeleton.WaypointFrames}, sidesteps {skeleton.Sidesteps}; ends at {body.Pelvis.position} in room {run.AreaAt(body.Pelvis.position)}, phase {skeleton.Phase}; " +
                      $"target lost {N(target.Health.MaxHealth - target.Health.Current)} hp");
            result(blows > 0, firstBlow, skeleton.WaypointFrames, target.Health.MaxHealth - target.Health.Current);
            Object.Destroy(target.Go);
            Object.Destroy(run.gameObject);
        }

        [UnityTest]
        public IEnumerator Skeleton_ReachesAndHitsATarget_RoundALongWall_AndThroughAnOpenDoor()
        {
            bool hit = false;
            double after = -1;
            int waypointFrames = 0;
            float damage = 0f;
            yield return SkeletonRoundTheWall(true, 60f, (h, t, w, dmg) => { hit = h; after = t; waypointFrames = w; damage = dmg; });
            Assert.IsTrue(hit, "the skeleton did not reach and hit the target round the wall and through the door in 60 s");
            Assert.That(after, Is.LessThan(40.0), "the skeleton took too long");
            Assert.That(waypointFrames, Is.GreaterThan(0), "it got there without the path finding");
            Assert.That(damage, Is.GreaterThan(0f));
            AssertNoErrors("round the wall");
        }

        /// <summary>The same with the path finding off (the brain's own steering only): it must not get there. Shows the test above needs the path finding.</summary>
        [UnityTest]
        public IEnumerator Skeleton_WithoutPathFinding_DoesNotGetRoundTheWall()
        {
            bool hit = true;
            yield return SkeletonRoundTheWall(false, 45f, (h, t, w, dmg) => hit = h);
            Assert.IsFalse(hit, "without path finding the skeleton still got round the wall and hit: the path-finding test proves nothing");
            AssertNoErrors("without path finding");
        }

        /// <summary>
        /// One room (14 x 12 m) with something in it: an inner wall from the west wall at z = 6
        /// (x 0 .. 10), or a pillar (1 m square) at (7, 6). The skeleton stands at (7, 1.5) and
        /// its target is pressed against the south face of the obstacle, straight north of it.
        /// </summary>
        IEnumerator SkeletonHitsATargetAgainst(bool innerWall, float within)
        {
            var layout = new DungeonLayout { Seed = 0, Parameters = DungeonParameters.Default };
            layout.Rooms.Add(new RoomLayout { Index = 0, Interior = new Box2(0f, 0f, 14f, 12f) });
            layout.Rooms.Add(new RoomLayout { Index = 1, Interior = new Box2(0f, 13f, 14f, 23f) });
            DungeonGenerator.Join(layout, 0, 1, Direction.North, 11);
            DungeonGenerator.AddWalls(layout);
            Box2 obstacle = innerWall ? new Box2(0f, 5.75f, 10f, 6.25f) : new Box2(6.5f, 5.5f, 7.5f, 6.5f);
            layout.Solids.Add(new Solid { Kind = innerWall ? SolidKind.InnerWall : SolidKind.Pillar, Room = 0, Area = obstacle });
            layout.Rooms[0].EnemySpawns.Add(new Vector2(7f, 1.5f));
            layout.Rooms[0].EnemiesFace = new Vector2(7f, 10f);
            layout.PlayerStarts.Add(new Vector2(2.5f, 17f));
            layout.PlayersFace = Vector2.down;
            layout.Exit = new Vector2(11.5f, 20.5f);
            layout.Signature = layout.ComputeSignature();
            var run = MakeRun();
            run.StartWithLayout(layout);
            var skeleton = run.Skeletons[0][0];
            // Pressed against the south face: the pelvis 0.3 m from it.
            var target = MakeCharacter("Target", new Vector3(7f, 0f, obstacle.MinZ - 0.3f), 180f, Faction.Players, armed: false);
            target.Health.MaxHealth = 100000f;
            run.Wake(0);
            int blows = 0, switches = 0;
            bool lastWaypoint = false;
            int lastFrames = 0;
            var arm = skeleton.GetComponent<SwordArmController>();
            Assert.IsTrue(arm.EnsureInitialized());
            arm.Sword.Hit += (hit, t, dmg) => { if (t == target.Health) blows++; };
            double began = Time.timeAsDouble, first = -1;
            yield return RunUntil(() => blows > 0, within + 10f, () =>
            {
                bool waypoint = skeleton.WaypointFrames != lastFrames;
                lastFrames = skeleton.WaypointFrames;
                if (waypoint != lastWaypoint) switches++;
                lastWaypoint = waypoint;
                if (blows > 0 && first < 0) first = Time.timeAsDouble - began;
            });
            if (blows > 0 && first < 0) first = Time.timeAsDouble - began;
            string what = innerWall ? "an inner wall" : "a pillar";
            Debug.Log($"[TEST] target against {what}: first blow after {N(first)} s; waypoint frames {skeleton.WaypointFrames}, switches between walking a path and not {switches}, " +
                      $"sidesteps {skeleton.Sidesteps}, attacks begun {skeleton.AttacksStarted}, cuts {skeleton.CutsMade}, skeleton pelvis {N(Flat(skeleton.GetComponent<ActiveRagdoll>().Pelvis.position, target.Position))} m from the target's; target pelvis {N(Flat(target.Position, new Vector3(7f, 0f, obstacle.MinZ)))} m from the face at the end");
            Assert.That(first, Is.GreaterThanOrEqualTo(0), $"the skeleton never hit a target standing against {what}");
            Assert.That(first, Is.LessThan(within), $"the skeleton took too long to hit a target standing against {what}");
            Object.Destroy(target.Go);
            Object.Destroy(run.gameObject);
            AssertNoErrors("target against " + what);
        }

        [UnityTest]
        public IEnumerator Skeleton_HitsATargetStandingAgainstAnInnerWall() => SkeletonHitsATargetAgainst(innerWall: true, within: 10f);

        [UnityTest]
        public IEnumerator Skeleton_HitsATargetStandingAgainstAPillar() => SkeletonHitsATargetAgainst(innerWall: false, within: 10f);

        // ------------------------------------------------------------------ the next floor, the camera, the scene

        [UnityTest]
        public IEnumerator Exit_ReachedByThePlayer_BuildsTheNextFloor_AndTheOldOneIsGone()
        {
            var go = new GameObject("Dungeon");
            go.SetActive(false);
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = 5;
            boot.RoomCount = 2;
            boot.NoEnemies = true;
            go.SetActive(true); // Awake: builds floor 1 and the player
            var run = boot.Run;
            Assert.AreEqual(0, run.Floor);
            Assert.AreEqual(5, run.Layout.Seed);
            Assert.IsTrue(run.ExitOpen, "a dungeon without enemies has its exit open from the start");
            var oldWorld = run.World;
            var oldPlayer = boot.Player;
            int floorsStarted = 0;
            run.FloorStarted += r => floorsStarted++;

            // Drive the player by intents (no devices in a test): along the path to the exit.
            oldPlayer.GetComponent<PlayerController>().ApplyLocally = false;
            var feed = oldPlayer.AddComponent<IntentFeed>();
            var f = new Fighter { Go = oldPlayer, Ragdoll = oldPlayer.GetComponent<ActiveRagdoll>(), Health = oldPlayer.GetComponent<Health>() };
            var exit = V3(run.Layout.Exit);
            var nav = run.Nav;
            feed.Source = WalkTo(f, () => exit, nav, stopAt: 0f);
            double began = Time.timeAsDouble;
            yield return RunUntil(() => run.Floor == 1, 40f);
            Debug.Log($"[TEST] next floor: reached the exit after {N(Time.timeAsDouble - began)} s; floor {run.Floor + 1}, seed {run.Layout?.Seed}");
            Assert.AreEqual(1, run.Floor, "walking onto the open exit did not start the next floor");
            Assert.AreEqual(1, floorsStarted);
            Assert.AreEqual(6, run.Layout.Seed, "the next floor is not from the next seed");
            Assert.AreNotEqual(oldWorld, run.World);
            yield return null;
            Assert.IsTrue(oldWorld == null, "the old floor is still there");
            Assert.IsTrue(oldPlayer == null, "the old player is still there");
            Assert.AreEqual(1, Resources.FindObjectsOfTypeAll<DungeonWorld>().Length, "more than one floor in the scene");
            Assert.AreEqual(run.Layout.Doors.Count, Resources.FindObjectsOfTypeAll<DungeonDoor>().Length, "doors of the old floor are left");

            // The new player stands at the new start, unhurt, and is not launched.
            var player = boot.Player;
            Assert.IsNotNull(player);
            var body = player.GetComponent<ActiveRagdoll>();
            var health = player.GetComponent<Health>();
            float maxY = 0f, maxTilt = 0f;
            yield return Run(3f, () =>
            {
                maxY = Mathf.Max(maxY, body.Pelvis.position.y);
                maxTilt = Mathf.Max(maxTilt, Vector3.Angle(body.Pelvis.transform.up, Vector3.up));
            });
            var start = V3(run.Layout.PlayerStarts[0]);
            Debug.Log($"[TEST] next floor: the new player is {N(Flat(body.Pelvis.position, start))} m from the start; highest pelvis {N(maxY)} m, most tilt {N(maxTilt, "F1")} deg (last 1 s tilt {N(Vector3.Angle(body.Pelvis.transform.up, Vector3.up), "F1")}); hp {N(health.Current, "F0")}");
            Assert.That(Flat(body.Pelvis.position, start), Is.LessThan(0.5f), "the player is not at the new floor's start");
            Assert.That(maxY, Is.LessThan(body.StandHeight + 0.15f), "the new player was launched");
            Assert.IsFalse(body.IsLimp);
            Assert.That(Vector3.Angle(body.Pelvis.transform.up, Vector3.up), Is.LessThan(10f), "the new player is not standing");
            Assert.AreEqual(health.MaxHealth, health.Current, "the new player was hurt");
            Assert.IsTrue(boot.FollowCamera.Target == body.Pelvis.transform, "the camera does not follow the new player");
            Object.Destroy(go);
            AssertNoErrors("next floor");
        }

        [UnityTest]
        public IEnumerator Camera_AWallBetweenItAndThePlayer_IsLowered_AWallBehindThePlayerIsNot()
        {
            var go = new GameObject("Dungeon");
            go.SetActive(false);
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = 2;
            boot.NoEnemies = true;
            go.SetActive(true);
            var layout = boot.Run.Layout;
            var room = layout.FirstRoom.Interior;
            // The first room's south and north walls (the camera looks north, from the south).
            CutawayVisual south = null, north = null;
            foreach (var piece in CutawayVisual.All)
            {
                var b = piece.WorldBounds;
                if (b.size.x < 1f || b.center.x < room.MinX || b.center.x > room.MaxX) continue;
                if (Mathf.Abs(b.center.z - (room.MinZ - 0.25f)) < 0.01f && (south == null || b.size.x > south.WorldBounds.size.x)) south = piece;
                if (Mathf.Abs(b.center.z - (room.MaxZ + 0.25f)) < 0.01f && (north == null || b.size.x > north.WorldBounds.size.x)) north = piece;
            }
            Assert.IsNotNull(south, "no south wall found");
            Assert.IsNotNull(north, "no north wall found");
            // Someone standing just inside the south wall, under the camera's line of sight past it.
            var spot = new GameObject("Spot").transform;
            spot.position = new Vector3(south.WorldBounds.center.x, 0.95f, room.MinZ + 0.8f);
            boot.FollowCamera.Target = spot;
            boot.FollowCamera.Yaw = 0f;
            boot.FollowCamera.SnapToTarget();
            yield return Run(1f);
            var cam = boot.FollowCamera.transform.position;
            Debug.Log($"[TEST] cutaway: camera at {cam}; south wall cut {south.IsCut} at {N(south.CurrentHeight)} m, north wall cut {north.IsCut} at {N(north.CurrentHeight)} m");
            Assert.IsTrue(WallCutaway.SegmentHits(cam, spot.position, south.WorldBounds), "the south wall does not stand between the camera and the spot: the test tests nothing");
            Assert.IsTrue(south.IsCut, "the wall between the camera and the player was not lowered");
            Assert.That(south.CurrentHeight, Is.LessThan(0.6f));
            Assert.IsFalse(north.IsCut, "a wall behind the player was lowered");
            Assert.That(north.CurrentHeight, Is.EqualTo(DungeonLayout.WallHeight).Within(1e-3f));
            // Its collider is as tall as ever.
            var hits = Physics.RaycastAll(new Vector3(spot.position.x, 2f, room.MinZ + 1.5f), Vector3.back, 2f);
            Assert.IsNotEmpty(hits, "the lowered wall stopped colliding at 2 m");
            Object.Destroy(spot.gameObject);
            Object.Destroy(go);
            AssertNoErrors("cutaway");
        }

        /// <summary>The way the game starts: the Dungeon scene (first in the build) loads and plays without errors.</summary>
        [UnityTest]
        public IEnumerator DungeonScene_LoadsAndRuns_WithoutErrors()
        {
            bool loaded = false;
            void OnLoaded(Scene s, LoadSceneMode mode)
            {
                if (s.path != DungeonScenePath) return;
                _loadedScene = s;
                loaded = true;
            }
            SceneManager.sceneLoaded += OnLoaded;
            // A fixed layout, not the clock's: the same floor in every run of this test.
            DungeonBootstrap.SeedOverrideForTests = 12;
            try
            {
                SceneManager.LoadScene(DungeonScenePath, LoadSceneMode.Single);
                for (int i = 0; i < 300 && !loaded; i++) yield return null;
            }
            finally
            {
                SceneManager.sceneLoaded -= OnLoaded;
                DungeonBootstrap.SeedOverrideForTests = null;
            }
            Assert.IsTrue(loaded, $"{DungeonScenePath} did not load (is it in the build settings?)");
            var boot = Object.FindAnyObjectByType<DungeonBootstrap>();
            Assert.IsNotNull(boot, "the Dungeon scene has no DungeonBootstrap");
            var run = boot.Run;
            Assert.IsNotNull(run.Layout);
            Assert.AreEqual(12, run.Layout.Seed, "the scene did not take the test's seed");
            Assert.IsNotNull(boot.GetComponent<Phazeless.Net.DungeonNetwork>(), "the Dungeon scene has no co-op (DungeonNetwork)");
            Assert.AreEqual(_loadedScene, boot.Player.scene, "the player is not in the Dungeon scene");
            Assert.AreEqual(_loadedScene, run.World.gameObject.scene, "the floor is not in the Dungeon scene");
            int skeletons = 0;
            foreach (var list in run.Skeletons) skeletons += list.Count;
            Assert.AreEqual(run.Layout.EnemyCount, skeletons);
            Assert.IsTrue(run.World.Doors[0].IsOpen, "the first room's door is not open");
            Assert.IsFalse(run.World.Doors[1].IsOpen, "the second room's door is open before its skeletons are dead");

            var body = boot.Player.GetComponent<ActiveRagdoll>();
            var health = boot.Player.GetComponent<Health>();
            float maxY = 0f;
            int movingSkeletons = 0;
            yield return Run(5f, () =>
            {
                maxY = Mathf.Max(maxY, body.Pelvis.position.y);
                foreach (var list in run.Skeletons)
                    foreach (var s in list)
                        if (s.LastIntent.Move != Vector2.zero || s.Target != null) movingSkeletons++;
            });
            Debug.Log($"[TEST] Dungeon scene: seed {run.Layout.Seed}, {run.Layout.Rooms.Count} rooms, {skeletons} skeletons; player highest pelvis {N(maxY)} m, hp {N(health.Current, "F0")}");
            Assert.AreEqual(health.MaxHealth, health.Current, "the idle player was hurt");
            Assert.That(maxY, Is.LessThan(body.StandHeight + 0.15f), "the player was launched");
            Assert.IsFalse(body.IsLimp);
            Assert.AreEqual(0, movingSkeletons, "a skeleton moved or took a target while the player stood in the first room");
            AssertNoErrors("Dungeon scene");
        }
    }
}
