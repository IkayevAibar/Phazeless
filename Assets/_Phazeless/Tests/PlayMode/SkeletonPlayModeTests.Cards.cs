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
                    // Cards of a path it could still be offered (open to it, for one player) and has not seen: while there are any, none comes back.
                    int unseen = 0;
                    foreach (var u in Upgrades.All)
                        if (u.Behaviour && Upgrades.Fits(u, true, false) && Upgrades.Open(u, have) && have.Count(u.Id) < u.Max && !Upgrades.ShutOut(u, have) && !seen.Contains(RewardCard.Of(u.Id).GetHashCode())) unseen++;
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
            Assert.That(p.Go.GetComponent<Phazeless.Character.CharacterIntentDriver>().SpeedFactor, Is.EqualTo(1.25f).Within(1e-4f));
        }
    }
}
