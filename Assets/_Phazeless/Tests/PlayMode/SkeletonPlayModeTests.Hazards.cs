using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The hazards of the rooms: where they are put, how the enemies' way finding treats them, and what they do to bodies.</summary>
    public partial class SkeletonPlayModeTests
    {
        // ------------------------------------------------------------------ where

        [Test]
        public void Hazards_FromTheSeed_SameEachTime_NeverInTheFirstFightOrTheBossHall_OffTheWay()
        {
            int floors = 0, withAny = 0, total = 0;
            var kinds = new Dictionary<HazardKind, int>();
            var path = new List<Vector2>();
            for (int seed = 1; seed <= 40; seed++)
                for (int floor = 0; floor < 5; floor++)
                {
                    var p = DungeonParameters.Default;
                    p.Floor = floor;
                    p.Floors = 5;
                    var layout = DungeonGenerator.Generate(seed + floor, p);
                    uint signature = layout.Signature;
                    var a = DungeonHazards.Make(layout);
                    var b = DungeonHazards.Make(layout);
                    Assert.AreEqual(signature, layout.ComputeSignature(), "making hazards changed the layout");
                    Assert.AreEqual(a.Count, b.Count);
                    for (int i = 0; i < a.Count; i++)
                    {
                        Assert.AreEqual(a[i].Kind, b[i].Kind);
                        Assert.AreEqual(a[i].Area.ToString(), b[i].Area.ToString());
                    }
                    floors++;
                    if (a.Count > 0) withAny++;
                    total += a.Count;
                    int firstFight = -1;
                    for (int r = 0; r < layout.Rooms.Count && firstFight < 0; r++) if (layout.Rooms[r].EnemySpawns.Count > 0) firstFight = r;
                    var nav = new DungeonNavGrid(layout, doorsClosed: false);
                    var areas = new List<Box2>();
                    foreach (var h in a) areas.Add(h.Area);
                    nav.SetHazards(areas);
                    foreach (var h in a)
                    {
                        kinds[h.Kind] = (kinds.TryGetValue(h.Kind, out var n) ? n : 0) + 1;
                        Assert.AreNotEqual(0, h.Room);
                        Assert.AreNotEqual(firstFight, h.Room, "a hazard in the first room with enemies");
                        Assert.AreNotEqual(layout.BossRoom, h.Room, "a hazard in the boss's hall");
                        Assert.IsTrue(layout.Rooms[h.Room].Interior.Inflated(0.02f).Contains(h.Area.Center));
                        // The way through its room does not go over it.
                        var room = layout.Rooms[h.Room];
                        var from = layout.Doors[room.EntryDoor].InFrontOf;
                        var to = room.ExitDoor >= 0 ? layout.Doors[room.ExitDoor].InFrontOf : layout.Exit;
                        Assert.IsTrue(nav.FindPath(from, to, path), $"seed {seed + floor} floor {floor}: no way through room {h.Room}");
                        foreach (var q in path)
                            Assert.IsFalse(nav.IsHazardAt(q), $"seed {seed + floor} floor {floor}: the way through room {h.Room} crosses a {h.Kind} at {h.Area}");
                    }
                }
            Debug.Log($"[Moves] hazards on {floors} floors: {total} in all, {withAny} floors with any; {string.Join(", ", kinds)}");
            Assert.That(withAny, Is.GreaterThan(floors * 3 / 4), "most floors should have some");
            Assert.That(kinds.Count, Is.EqualTo(3), "every kind should turn up");
        }

        [Test]
        public void Hazards_TheEnemiesWayRoundThem()
        {
            // A bare room 10 x 10, a spike bed in its middle: the straight line over it is not "clear", the way goes round.
            var layout = DungeonGenerator.Generate(7, DungeonParameters.Default);
            var room = layout.Rooms[1].Interior;
            var mid = room.Center;
            var nav = new DungeonNavGrid(layout, doorsClosed: false);
            var a = new Vector2(mid.x - 3f, mid.y);
            var b = new Vector2(mid.x + 3f, mid.y);
            if (!nav.LineClear(a, b)) Assert.Inconclusive("something stands in the middle of this room");
            nav.SetHazards(new[] { new Box2(mid.x - 0.6f, mid.y - 0.6f, mid.x + 0.6f, mid.y + 0.6f) });
            Assert.IsFalse(nav.LineClear(a, b));
            Assert.IsTrue(nav.TryGetNextWaypoint(a, b, out var w));
            Assert.IsFalse(nav.IsHazardAt(w));
            Debug.Log($"[Moves] way round a hazard: from {a} to {b} via {w}");
        }

        // ------------------------------------------------------------------ what they do

        DungeonWorld HazardWorld(params HazardLayout[] hazards)
        {
            var go = new GameObject("Hazard World");
            _created.Add(go);
            var world = go.AddComponent<DungeonWorld>();
            Hazard.BuildAll(world, new List<HazardLayout>(hazards));
            Physics.SyncTransforms();
            return world;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Hazards_KickedOntoASpikeBed_HurtsALot_TheKickersBlow()
        {
            // The bed's edge just behind the target's heels: since 19 December a kick is a step's push.
            var world = HazardWorld(new HazardLayout { Kind = HazardKind.SpikeBed, Room = 1, Area = new Box2(-1.2f, 1.45f, 1.2f, 2.45f) });
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            Health by = null;
            LastAttackerOf(target, h => by = h);
            float hp = target.Health.Current;
            keys.Kick();
            yield return Wait(1.5f);
            var bed = (SpikeBed)world.Hazards[0];
            float lost = hp - target.Health.Current;
            Debug.Log($"[Moves] kicked onto a spike bed: {bed.Blows} blow(s) of the spikes, lost {N(lost)} in all (the kick itself does nothing)");
            Assert.That(bed.Blows, Is.GreaterThanOrEqualTo(1));
            Assert.That(lost, Is.GreaterThan(HazardDefaults.BedFastDamage), "the spikes hurt little");
            Assert.AreEqual(kicker.Health, by, "the spikes' blow is not the kicker's");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Hazards_FloorSpikes_ComeUpOnTheirCycle_WarnFirst_HurtOncePerCycle()
        {
            var world = HazardWorld(new HazardLayout { Kind = HazardKind.FloorSpikes, Room = 1, Area = new Box2(-0.8f, -0.8f, 0.8f, 0.8f) });
            double began = Time.timeAsDouble;
            world.Clock = () => Time.timeAsDouble - began;
            var p = MakeCharacter("Stander", Vector3.zero, 0f, Faction.Undead, armed: false);
            p.Health.MaxHealth = 500f;
            var plate = (FloorSpikes)world.Hazards[0];
            bool warned = false, warnedBeforeUp = false;
            int ups = 0;
            var last = plate.Now;
            double end = EndOf(2f * HazardDefaults.PlateCycle + 0.1f);
            while (Time.timeAsDouble < end)
            {
                yield return null;
                if (plate.Now == FloorSpikes.Phase.Warning) warned = true;
                if (plate.Now == FloorSpikes.Phase.Up && last != FloorSpikes.Phase.Up) { ups++; if (warned) warnedBeforeUp = true; warned = false; }
                last = plate.Now;
            }
            Debug.Log($"[Moves] floor spikes over 2 cycles: up {ups} times, blows {plate.Blows}, health {N(p.Health.Current)}");
            Assert.AreEqual(2, ups);
            Assert.IsTrue(warnedBeforeUp, "no warning before the spikes came up");
            Assert.AreEqual(2, plate.Blows, "one blow per cycle on one who stands there");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Hazards_ABrazierKickedOver_BurnsTheFloor_EnemiesAndPlayersAlike()
        {
            var world = HazardWorld(new HazardLayout { Kind = HazardKind.Brazier, Room = 1, Area = new Box2(-0.3f, 0.75f, 0.3f, 1.35f) });
            var brazier = (Brazier)world.Hazards[0];
            Assert.AreSame(brazier.Body, world.Crates[0], "a brazier is a loose body");
            var kicker = MakeCharacter("Kicker", Vector3.zero, 0f, Faction.Players);
            var keys = Drive(kicker);
            keys.FacePoint = new Vector3(0f, 0f, 10f);
            yield return Wait(1.5f);
            Assert.IsFalse(brazier.Spilled, "it fell over by itself");
            keys.Kick();
            for (int i = 0; i < 120 && !brazier.Spilled; i++) yield return null;
            Assert.IsTrue(brazier.Spilled, "a kick did not knock it over");
            var fire = brazier.Fire.transform.position;
            Debug.Log($"[Moves] brazier knocked over: fire at {fire}");
            var enemy = MakeCharacter("Enemy", fire, 0f, Faction.Undead, armed: false);
            yield return Wait(2f);
            Debug.Log($"[Moves] standing in the fire 2 s: {N(100f - enemy.Health.Current)} lost, blows {brazier.Fire.Blows}");
            Assert.That(enemy.Health.Current, Is.LessThan(100f - 2f * HazardDefaults.FireDamage));
            yield return Wait(HazardDefaults.FireSeconds);
            Assert.IsTrue(brazier.Fire == null, "the fire did not go out");
        }
    }
}
