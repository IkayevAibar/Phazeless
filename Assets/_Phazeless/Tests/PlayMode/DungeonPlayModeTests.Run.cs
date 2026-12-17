using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The run alone (RunRules): death ends it and nothing gets up; a new run keeps nothing of the
    /// old; the last floor is the boss's, and its death wins the run.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        static RunScreen ScreenOf(DungeonBootstrap boot) => boot.GetComponent<RunScreen>();

        static int CountInScene<T>(UnityEngine.SceneManagement.Scene scene) where T : Component
        {
            int n = 0;
            foreach (var c in Object.FindObjectsByType<T>()) if (c.gameObject.scene == scene) n++;
            return n;
        }

        [UnityTest]
        public IEnumerator Run_Alone_DeathEndsTheRun_NobodyGetsUp_TheRoomsStop_AndTheScreenSaysWhy()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            boot.Rules.LoseDelay = 1f;
            yield return Run(1f);
            var rules = boot.Rules;
            Assert.AreEqual(RunPhase.Playing, rules.Phase);
            Assert.AreEqual(1, rules.Record.FloorReached);
            Assert.AreEqual(RunDefaults.Floors, rules.Record.Floors);
            var health = boot.Player.GetComponent<Health>();
            Assert.AreEqual(0f, health.RespawnDelay, "the dungeon's player gets up by itself");

            Kill(health);
            yield return Run(0.5f);
            Assert.AreEqual(RunPhase.Playing, rules.Phase, "the run ended before the fall was seen");
            Assert.AreEqual(1, rules.Record.Players[0].Downs);
            Assert.AreEqual(DownCause.Other, rules.Record.Players[0].Cause);
            yield return Run(1f);
            Assert.AreEqual(RunPhase.Lost, rules.Phase, "death did not end the run");
            Assert.IsTrue(boot.Run.Halted, "the rooms go on after the end");
            Assert.IsTrue(ScreenOf(boot).EndShown);
            float seconds = rules.Record.Seconds;

            // Nothing gets up, and nothing changes the run any more (not even the boss's death later).
            yield return Run(DungeonBootstrap.PlayerRespawnDelay + 6f);
            Assert.IsTrue(health.IsDead, "the player got up after its death");
            Assert.AreEqual(RunPhase.Lost, rules.Phase);
            Assert.AreEqual(seconds, rules.Record.Seconds, 1e-4f, "the clock runs after the end");
            var lines = ScreenOf(boot).EndLines();
            Debug.Log("[TEST] end screen: " + string.Join(" | ", lines));
            Assert.IsTrue(lines.Exists(l => l.StartsWith("Этаж: 1 из 5")), "floor reached");
            Assert.IsTrue(lines.Exists(l => l.StartsWith("Что вас убило: ")), "what killed you");
            Assert.IsTrue(lines.Exists(l => l == "Зерно: 7"), "the seed");
            Assert.IsTrue(lines.Exists(l => l == "Сложность: Спокойно"), "the difficulty (tests run at «Спокойно»)");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("solo death");
        }

        [UnityTest]
        public IEnumerator Run_ABlowThatKills_IsCountedForWhoeverStruckIt_AndWhatKilledThePlayerIsNamed()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            yield return Run(1f);
            // A skeleton of the first room with enemies, killed by a blow that says the player struck it.
            SkeletonBrain skeleton = null;
            foreach (var list in boot.Run.Skeletons) if (list.Count > 0 && skeleton == null) skeleton = list[0];
            Assert.IsNotNull(skeleton);
            var hit = new HitInfo { Part = BodyPartId.Chest, Point = skeleton.transform.position, Damage = 1e5f, Attacker = boot.Player };
            skeleton.GetComponent<Health>().ApplyHit(in hit);
            yield return Run(0.2f);
            Assert.AreEqual(1, boot.Rules.Record.Players[0].Kills, "the kill was not counted");
            // The player, killed by a ghoul's blow.
            var ghoul = new GameObject("Ghoul killer");
            ghoul.transform.position = new Vector3(0f, -50f, 0f);
            SkeletonBuilder.Build(ghoul, kind: EnemyKind.Ghoul).enabled = false;
            var health = boot.Player.GetComponent<Health>();
            var blow = new HitInfo { Part = BodyPartId.Chest, Point = health.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = ghoul };
            health.ApplyHit(in blow);
            yield return Run(0.2f);
            Assert.AreEqual(DownCause.Enemy, boot.Rules.Record.Players[0].Cause);
            Assert.AreEqual(EnemyKind.Ghoul, boot.Rules.Record.Players[0].KillerKind);
            Assert.AreEqual("упырь", RunScreen.CauseText(boot.Rules.Record.Players[0]));
            Object.Destroy(ghoul);
            Object.Destroy(boot.gameObject);
            AssertNoErrors("counting");
        }

        [UnityTest]
        public IEnumerator Run_ANewRun_KeepsNothingOfTheOld_NoLeftovers_ThreeRunsInARow()
        {
            var choice = Loadouts.Choice;
            try
            {
                Loadouts.Choice = Loadout.Sword;
                var go = new GameObject("Dungeon");
                go.SetActive(false);
                var boot = go.AddComponent<DungeonBootstrap>();
                boot.ReadCommandLine = false;
                boot.Seed = 0; // a new seed every run
                boot.RandomSeedWhenZero = true;
                boot.RoomCount = 3;
                boot.NoEnemies = true;
                go.SetActive(true);
                boot.Rules.LoseDelay = 0.5f;
                Assert.IsFalse(boot.SeedPinned);
                var scene = go.scene;
                var seeds = new List<int>();
                for (int run = 1; run <= 3; run++)
                {
                    yield return Run(1f);
                    Assert.AreEqual(run, boot.Runs);
                    Assert.AreEqual(RunPhase.Playing, boot.Rules.Phase, $"run {run}");
                    seeds.Add(boot.Run.Seed);
                    // As at the start: the floor the run begins on, a sword, nothing worn, nothing lying about, nothing counted.
                    Assert.AreEqual(0, boot.Run.Floor, $"run {run}");
                    var player = boot.Player;
                    Assert.AreEqual(Loadout.Sword, player.GetComponent<SwordArmController>().Loadout, $"run {run}: what the player holds");
                    Assert.IsTrue(Armour.WornBy(player.GetComponent<SwordArmController>()).Nothing, $"run {run}: what the player wears");
                    Assert.AreEqual(0, boot.Run.Items.Items.Count, $"run {run}: items of the old run lie about");
                    Assert.AreEqual(0, boot.Rules.Record.Players[0].Kills + boot.Rules.Record.Players[0].Downs, $"run {run}: numbers of the old run");
                    Assert.That(boot.Rules.Record.Seconds, Is.LessThan(3f), $"run {run}: the clock of the old run");
                    // One player, one floor, one item field, one screen: nothing of the run before.
                    Assert.AreEqual(1, CountInScene<PlayerController>(scene), $"run {run}: players");
                    Assert.AreEqual(1, CountInScene<ItemField>(scene), $"run {run}: item fields");
                    Assert.AreEqual(1, CountInScene<DungeonWorld>(scene), $"run {run}: floors");
                    Assert.AreEqual(1, CountInScene<RunScreen>(scene), $"run {run}: screens");
                    int characters = 0;
                    foreach (var h in CharacterRegistry.All) if (h != null && h.gameObject.scene == scene) characters++;
                    Assert.AreEqual(1, characters, $"run {run}: characters in the scene");

                    // Something found and put on, then death.
                    DroppedItem mace = null, mail = null;
                    yield return LayBefore(boot, ItemKind.Mace, 0.9f, 0f, i => mace = i);
                    yield return LayBefore(boot, ItemKind.Mail, 0.9f, 0.4f, i => mail = i);
                    var arm = player.GetComponent<SwordArmController>();
                    boot.Run.Items.AskToTake(arm, mace.Id);
                    yield return Run(1.5f);
                    boot.Run.Items.AskToTake(arm, mail.Id);
                    yield return Run(1.5f);
                    Assert.AreEqual(Loadout.Mace, arm.Loadout, $"run {run}: the mace was not taken");
                    Assert.IsFalse(Armour.WornBy(arm).Nothing, $"run {run}: the mail was not put on");
                    Kill(player.GetComponent<Health>());
                    yield return RunUntil(() => boot.Rules.IsOver, 3f);
                    Assert.IsTrue(boot.Rules.IsOver, $"run {run}: death did not end it");
                    ScreenOf(boot).PressNewRun();
                    yield return null;
                    Assert.IsFalse(player != null, $"run {run}: the dead player of the old run is still there");
                }
                Debug.Log("[TEST] three runs, seeds " + string.Join(", ", seeds));
                Assert.AreEqual(3, new HashSet<int>(seeds).Count, "a new run without a seed of its own got an old one");
                Object.Destroy(go);
                AssertNoErrors("three runs");
            }
            finally { Loadouts.Choice = choice; }
        }

        [UnityTest]
        public IEnumerator Run_AGivenSeed_IsKeptForEveryNewRun()
        {
            var boot = MakeBootstrap(23);
            boot.Rules.LoseDelay = 0.2f;
            yield return Run(0.5f);
            Assert.IsTrue(boot.SeedPinned);
            uint signature = boot.Run.Layout.Signature;
            Kill(boot.Player.GetComponent<Health>());
            yield return RunUntil(() => boot.Rules.IsOver, 2f);
            boot.Rules.AskForNewRun();
            yield return Run(0.5f);
            Assert.AreEqual(23, boot.Run.Seed);
            Assert.AreEqual(signature, boot.Run.Layout.Signature);
            Assert.AreEqual(RunPhase.Playing, boot.Rules.Phase);
            Object.Destroy(boot.gameObject);
            AssertNoErrors("pinned seed");
        }

        // ------------------------------------------------------------------ the boss

        [Test]
        public void Generator_TheLastFloor_IsTheBosss_ABigBareRoomWithOneEnemy_AndEveryOtherFloorIsAsItWas()
        {
            for (int seed = 1; seed <= 60; seed++)
            {
                var p = DungeonParameters.Default;
                p.Floors = 5;
                for (int floor = 0; floor < 5; floor++)
                {
                    p.Floor = floor;
                    var layout = DungeonGenerator.Generate(seed, p);
                    var old = p;
                    old.Floors = 0;
                    if (floor < 4)
                    {
                        Assert.AreEqual(-1, layout.BossRoom, $"seed {seed} floor {floor + 1}: a boss before the last floor");
                        Assert.AreEqual(DungeonGenerator.Generate(seed, old).Signature, layout.Signature, $"seed {seed} floor {floor + 1}: an ordinary floor changed");
                        continue;
                    }
                    Assert.AreEqual(layout.Rooms.Count - 1, layout.BossRoom, $"seed {seed}: the boss is not in the last room");
                    var room = layout.LastRoom;
                    Assert.AreEqual(DungeonGenerator.BossRoomSize, room.Interior.Width, 1e-3f);
                    Assert.AreEqual(DungeonGenerator.BossRoomSize, room.Interior.Depth, 1e-3f);
                    Assert.AreEqual(1, room.EnemySpawns.Count, $"seed {seed}: the boss is not alone");
                    Assert.AreEqual(EnemyKind.Warden, EnemyMix.At(layout, room.Index, 0));
                    foreach (var s in layout.Solids) Assert.IsFalse(s.Room == room.Index && s.Kind != SolidKind.Wall, $"seed {seed}: something stands in the boss's room");
                    Assert.AreNotEqual(DungeonGenerator.Generate(seed, old).Signature, layout.Signature);
                    Assert.IsTrue(DungeonGenerator.Valid(layout));
                }
            }
        }

        [UnityTest]
        public IEnumerator Run_TheBossFloor_HasTheWarden_NoExit_AndItsDeathWinsTheRun()
        {
            var go = new GameObject("Dungeon");
            go.SetActive(false);
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = 11;
            boot.RoomCount = 3;
            boot.Floors = 5;
            boot.StartFloor = 4;
            go.SetActive(true);
            boot.Rules.WinDelay = 0.5f;
            yield return Run(0.5f);
            Assert.IsTrue(boot.Run.IsBossFloor);
            Assert.AreEqual(5, boot.Rules.Record.FloorReached);
            var bosses = boot.Run.Skeletons[boot.Run.Layout.BossRoom];
            Assert.AreEqual(1, bosses.Count);
            var boss = bosses[0];
            Assert.AreEqual(EnemyKind.Warden, boss.Kind);
            var health = boss.GetComponent<Health>();
            Assert.AreEqual(WardenTuning.Health, health.MaxHealth, 1e-3f);
            if (CombatSettings.CurrentMode == CombatMode.Committed)
            {
                Assert.AreEqual(Loadout.Greatsword, boss.GetComponent<SwordArmController>().Loadout);
                if (ArmourSettings.InUse) Assert.AreEqual(Enemies.Boss.Wears, boss.GetComponent<Armour>().Worn);
            }
            // Every other room cleared: the exit stays shut, there is no way down from here.
            for (int r = 0; r < boot.Run.Layout.Rooms.Count - 1; r++)
                foreach (var s in boot.Run.Skeletons[r]) Kill(s.GetComponent<Health>());
            yield return Run(0.5f);
            Assert.AreEqual(RunPhase.Playing, boot.Rules.Phase);
            var screen = ScreenOf(boot);
            boot.Run.Wake(boot.Run.Layout.BossRoom);
            Assert.AreEqual(health, screen.Boss(), "the boss's bar is not shown once its room is awake");

            var hit = new HitInfo { Part = BodyPartId.Chest, Point = health.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = boot.Player };
            health.ApplyHit(in hit);
            Assert.IsTrue(boot.Rules.BossDown);
            Assert.IsFalse(boot.Run.ExitOpen, "the boss floor has an exit");
            yield return Run(1f);
            Assert.AreEqual(RunPhase.Won, boot.Rules.Phase, "the boss's death did not win the run");
            // (The others died of blows that named nobody: only the boss is the player's.)
            Assert.AreEqual(1, boot.Rules.Record.Players[0].Kills, "the boss's death was not counted for the player");
            Assert.IsTrue(screen.EndShown);
            // Dying after the win changes nothing.
            Kill(boot.Player.GetComponent<Health>());
            yield return Run(1f);
            Assert.AreEqual(RunPhase.Won, boot.Rules.Phase);
            Object.Destroy(go);
            AssertNoErrors("the boss");
        }
    }
}
