using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Combat;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The rewards' new rule (about two a floor) and the cards that change the fight, in a fight.</summary>
    public partial class SkeletonPlayModeTests
    {
        [Test]
        public void Rewards_TwoAFloor_TheSecondFightAndTheLast_TenARun()
        {
            Assert.IsFalse(RewardDefaults.EveryEnemyRoom);
            for (int seed = 1; seed <= 40; seed++)
            {
                int run = 0;
                for (int floor = 0; floor < 5; floor++)
                {
                    var p = DungeonParameters.Default;
                    p.Floor = floor;
                    p.Floors = 5;
                    var layout = DungeonGenerator.Generate(seed * 7 + floor, p);
                    var fights = new List<int>();
                    for (int r = 0; r < layout.Rooms.Count; r++) if (layout.Rooms[r].EnemySpawns.Count > 0 && r != layout.BossRoom) fights.Add(r);
                    int here = 0;
                    for (int r = 0; r < layout.Rooms.Count; r++)
                    {
                        bool reward = RewardDefaults.IsRewardRoom(layout, r);
                        if (reward) here++;
                        bool expected = fights.Count > 0 && (r == fights[fights.Count - 1] || (fights.Count >= 2 && r == fights[1]));
                        Assert.AreEqual(expected, reward, $"seed {seed * 7 + floor} floor {floor} room {r} (fights {string.Join(",", fights)})");
                    }
                    Assert.That(here, Is.InRange(1, 2));
                    run += here;
                }
                Assert.AreEqual(10, run, $"seed {seed}: rewards in a run");
            }
        }

        [Test]
        public void Rewards_ARun_SeesManyCardsBeforeOneComesBack()
        {
            for (int seed = 1; seed <= 20; seed++)
            {
                var seen = new HashSet<int>();
                var have = new UpgradeSet();
                var shown = new List<RewardCard>();
                int repeats = 0;
                for (int i = 0; i < 5; i++)
                {
                    var offer = RewardOffers.Make(new OfferContext
                    {
                        RunSeed = seed, Floor = i / 2, Room = i % 2 == 0 ? 2 : 5, Health = 1f, Have = have, Holds = Phazeless.Combat.Loadout.Sword,
                        Committed = true, Armour = true, Seen = seen,
                    });
                    // Cards of a path it could still be offered and has not seen: while there are any, none comes back.
                    int unseen = 0;
                    foreach (var u in Upgrades.All)
                        if (u.Behaviour && have.Count(u.Id) < u.Max && !Upgrades.ShutOut(u, have) && !seen.Contains(RewardCard.Of(u.Id).GetHashCode())) unseen++;
                    int again = 0, paths = 0;
                    foreach (var c in offer)
                    {
                        if (c.Kind == RewardKind.Upgrade && Upgrades.Of(c.Upgrade).Behaviour) { paths++; if (shown.Contains(c)) again++; }
                        shown.Add(c);
                        seen.Add(c.GetHashCode());
                    }
                    repeats += Mathf.Max(0, again - Mathf.Max(0, paths - unseen));
                    // It takes the first card that changes the fight.
                    foreach (var c in offer) if (c.Kind == RewardKind.Upgrade && Upgrades.Of(c.Upgrade).Behaviour) { have.Add(c.Upgrade); break; }
                }
                Assert.AreEqual(0, repeats, $"seed {seed}: cards came back while others were unseen: {string.Join(",", shown)}");
            }
        }

        static PlayerMoves WithCards(Fighter f, params UpgradeId[] cards)
        {
            var set = new UpgradeSet();
            foreach (var c in cards) set.Add(c);
            var u = PlayerUpgrades.Apply(f.Go, set);
            Assert.IsNotNull(u);
            return u.Moves;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Card_ThirdDash_ThreeDashesInARow()
        {
            var p = MakeCharacter("Dasher", Vector3.zero, 0f, Faction.Players);
            var moves = WithCards(p, UpgradeId.ThirdDash);
            var keys = Drive(p);
            yield return Wait(1f);
            for (int i = 0; i < 4; i++)
            {
                keys.Move = new Vector2(i % 2 == 0 ? 1f : -1f, 0f);
                keys.Dash();
                yield return Wait(0.4f);
            }
            Debug.Log($"[Moves] third dash: four presses in 1.6 s, {moves.Dashes} dashes");
            Assert.AreEqual(3, moves.Dashes);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Card_HeavyBoot_DrivesFurther()
        {
            float plain = 0f, boot = 0f;
            for (int pass = 0; pass < 2; pass++)
            {
                var kicker = MakeCharacter("Kicker " + pass, new Vector3(pass * 10f, 0f, 0f), 0f, Faction.Players);
                var target = MakeCharacter("Target " + pass, new Vector3(pass * 10f, 0f, 1.1f), 180f, Faction.Undead);
                if (pass == 1) WithCards(kicker, UpgradeId.HeavyBoot);
                var keys = Drive(kicker);
                keys.FaceTo = target;
                yield return Wait(1.2f);
                var from = target.Position;
                keys.Kick();
                yield return Wait(1.5f);
                if (pass == 0) plain = Level(target.Position, from); else boot = Level(target.Position, from);
            }
            Debug.Log($"[Moves] heavy boot: plain kick {N(plain)} m, with the card {N(boot)} m");
            Assert.That(boot, Is.GreaterThan(plain * 1.1f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Card_Shards_ASlamHurtsTheEnemiesNearby()
        {
            MakeBox("Wall", new Vector3(0f, 1.25f, 1.1f + 1.1f + 0.25f), new Vector3(6f, 2.5f, 0.5f), loose: false);
            Fighter kicker = null, target = null; Presses keys = null;
            yield return KickSetup(1.1f, Faction.Undead, (a, b, k) => { kicker = a; target = b; keys = k; });
            var nearby = MakeCharacter("Nearby", new Vector3(1.4f, 0f, 1.6f), 180f, Faction.Undead, armed: false);
            WithCards(kicker, UpgradeId.Shards);
            yield return Wait(0.8f);
            float hp = nearby.Health.Current;
            keys.Kick();
            yield return Wait(1.5f);
            var thrown = target.Go.GetComponent<Thrown>();
            Debug.Log($"[Moves] shards: slams {thrown.Slams}, the one nearby lost {N(hp - nearby.Health.Current)}");
            Assert.AreEqual(1, thrown.Slams);
            Assert.That(hp - nearby.Health.Current, Is.GreaterThan(5f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Card_Fury_FasterAndHarderWhenLow()
        {
            var p = MakeCharacter("Furious", Vector3.zero, 0f, Faction.Players);
            var moves = WithCards(p, UpgradeId.Fury);
            yield return Wait(0.5f);
            Assert.IsFalse(moves.Furious);
            p.Health.ApplyHit(new HitInfo { Part = Phazeless.Character.BodyPartId.Chest, Damage = 70f, Cutting = 70f, Point = p.Position });
            yield return Wait(0.3f);
            Debug.Log($"[Moves] fury at {N(p.Health.Current)} health: furious {moves.Furious}, strike x{N(p.Arm.MomentBonus)}, speed x{N(p.Go.GetComponent<Phazeless.Character.CharacterIntentDriver>().SpeedFactor)}");
            Assert.IsTrue(moves.Furious);
            Assert.That(p.Arm.MomentBonus, Is.EqualTo(1.25f).Within(1e-4f));
        }
    }
}
