using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Dungeon;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The rewards between rooms, alone (RunRewards, PlayerUpgrades, RewardScreen): the offers, every
    /// upgrade's effect and that none writes nothing, healing and gear, the checks of a choice, what
    /// carries over and what a new run forgets, and the input while the cards are open.
    /// </summary>
    public partial class DungeonPlayModeTests
    {
        static OfferContext Context(int seed = 7, int floor = 0, int room = 1, int slot = 0, float health = 1f, UpgradeSet have = null,
                                    bool coop = false, bool committed = true, Loadout holds = Loadout.Sword, Outfit wears = default) =>
            new OfferContext
            {
                RunSeed = seed, Floor = floor, Room = room, Slot = slot, Health = health, Have = have ?? new UpgradeSet(),
                Holds = holds, Wears = wears, Coop = coop, Committed = committed, Armour = committed,
            };

        [Test]
        public void Rewards_Offers_FollowTheSeed_NeverShowACardTwice_AndHealWhenLow()
        {
            int heals = 0, gear = 0, upgrades = 0, behaviour = 0;
            for (int seed = 1; seed <= 60; seed++)
                for (int room = 1; room <= 5; room++)
                {
                    float health = (seed % 4) * 0.3f;
                    var c = Context(seed, seed % 5, room, seed % 4, health);
                    var a = RewardOffers.Make(c);
                    var b = RewardOffers.Make(c);
                    CollectionAssert.AreEqual(a, b, $"seed {seed} room {room}: the same context gave another offer");
                    Assert.AreEqual(RewardDefaults.CardsPerOffer, a.Count, $"seed {seed} room {room}: cards");
                    Assert.AreEqual(a.Count, new HashSet<RewardCard>(a).Count, $"seed {seed} room {room}: a card twice: {string.Join(",", a)}");
                    if (health < RewardDefaults.HealCardBelow) Assert.AreEqual(RewardCard.Heal, a[0], $"seed {seed}: low ({health}) and no healing card first");
                    if (health >= RewardDefaults.NoHealCardFrom) Assert.IsFalse(a.Contains(RewardCard.Heal), $"seed {seed}: a healing card at full health");
                    int gearHere = 0;
                    foreach (var card in a)
                    {
                        Assert.IsTrue(card.IsKnown, card.ToString());
                        if (card.Kind == RewardKind.Heal) heals++;
                        else if (card.Kind == RewardKind.Gear) { gear++; gearHere++; Assert.AreNotEqual(ItemKind.Sword, card.Item, "a sword offered to one who holds a sword"); }
                        else
                        {
                            upgrades++;
                            Assert.IsFalse(Upgrades.Of(card.Upgrade).CoopOnly, "a co-op card alone");
                        }
                    }
                    Assert.That(gearHere, Is.LessThanOrEqualTo(RewardDefaults.MaxGearCards));
                    // Most of an offer changes the fight (18 December): at least two cards of a path, none that shut each other out.
                    int paths = a.Count(k => k.Kind == RewardKind.Upgrade && Upgrades.Of(k.Upgrade).Behaviour);
                    behaviour += paths;
                    Assert.That(paths, Is.GreaterThanOrEqualTo(Mathf.Min(RewardDefaults.MinBehaviourCards, RewardDefaults.CardsPerOffer - (health < RewardDefaults.HealCardBelow ? 1 : 0))), $"seed {seed} room {room}: {string.Join(",", a)}");
                    foreach (var k in a)
                        if (k.Kind == RewardKind.Upgrade && Upgrades.RivalOf(Upgrades.Of(k.Upgrade)) is UpgradeSpec rival)
                            Assert.IsFalse(a.Contains(RewardCard.Of(rival.Id)), $"two rivals offered together: {string.Join(",", a)}");
                }
            Debug.Log($"[TEST] 300 offers: {upgrades} upgrade ({behaviour} that change the fight), {gear} gear, {heals} healing cards");
            Assert.That(upgrades, Is.GreaterThan(gear), "upgrades should be the most of it");
            Assert.That(behaviour, Is.GreaterThan(upgrades / 2), "the plain numbers should be a minority");
            // Gear is rarer than before 18 December (more than 30 in 300 then), but it is there.
            Assert.That(gear, Is.GreaterThan(5));
            // Another seed, room, slot or floor: another offer (most of the time).
            int differ = 0;
            for (int i = 0; i < 20; i++)
            {
                var x = RewardOffers.Make(Context(10 + i, 0, 1, 0));
                if (!x.SequenceEqual(RewardOffers.Make(Context(10 + i, 0, 2, 0)))) differ++;
                if (!x.SequenceEqual(RewardOffers.Make(Context(10 + i, 0, 1, 1)))) differ++;
                if (!x.SequenceEqual(RewardOffers.Make(Context(10 + i, 1, 1, 0)))) differ++;
            }
            Assert.That(differ, Is.GreaterThan(40), "offers hardly depend on the room, the player or the floor");

            // Filters: what is at its limit, co-op only, the old mode.
            var full = new UpgradeSet();
            foreach (var u in Upgrades.All) full.Set(u.Id, u.Max);
            for (int seed = 1; seed <= 20; seed++)
                foreach (var card in RewardOffers.Make(Context(seed, have: full, health: 0.7f)))
                    Assert.AreNotEqual(RewardKind.Upgrade, card.Kind, "an upgrade past its limit");
            bool coopCard = false;
            for (int seed = 1; seed <= 200 && !coopCard; seed++)
                foreach (var card in RewardOffers.Make(Context(seed, coop: true)))
                    coopCard |= card.Kind == RewardKind.Upgrade && Upgrades.Of(card.Upgrade).CoopOnly;
            // (No card is co-op only since 19 December: "Верная рука" was cut with the other plain numbers.)
            if (System.Array.Exists(Upgrades.All, u => u.CoopOnly)) Assert.IsTrue(coopCard, "the co-op card is never offered in co-op");
            for (int seed = 1; seed <= 40; seed++)
                foreach (var card in RewardOffers.Make(Context(seed, committed: false)))
                {
                    Assert.AreNotEqual(RewardKind.Gear, card.Kind, "gear in the FreeAim mode");
                    if (card.Kind == RewardKind.Upgrade) Assert.IsFalse(Upgrades.Of(card.Upgrade).CommittedOnly, "a Committed-only upgrade in FreeAim");
                }
            // A pool smaller than three: what there is, no more, no fewer.
            var few = RewardOffers.Make(Context(3, have: full, committed: false, health: 0.95f));
            Assert.AreEqual(0, few.Count, "nothing to offer: " + string.Join(",", few));
            few = RewardOffers.Make(Context(3, have: full, committed: false, health: 0.6f));
            CollectionAssert.AreEqual(new[] { RewardCard.Heal }, few);
        }

        [Test]
        public void Rewards_TheUpgradeTable_IsWhole_AndEachCardSaysItsNumber()
        {
            var ids = new HashSet<UpgradeId>();
            Assert.That(Upgrades.All.Length, Is.InRange(10, Upgrades.MaxId));
            int changeTheFight = 0;
            foreach (var u in Upgrades.All) if (u.Behaviour) changeTheFight++;
            Assert.That(changeTheFight, Is.GreaterThanOrEqualTo(10), "at least ten cards that change the fight");
            foreach (var u in Upgrades.All)
            {
                Assert.IsTrue(ids.Add(u.Id), "twice: " + u.Id);
                Assert.That((int)u.Id, Is.InRange(1, Upgrades.MaxId));
                Assert.IsFalse(string.IsNullOrEmpty(u.Name), u.Id.ToString());
                Assert.IsFalse(string.IsNullOrEmpty(u.LogName), u.Id.ToString());
                Assert.That(u.Max, Is.GreaterThanOrEqualTo(1), u.Name);
                Assert.IsNotNull(u.Apply, u.Name);
                Assert.IsTrue(u.Line.Contains("{0}"), u.Name + ": the line has no number");
                Assert.IsTrue(u.CardLine.Contains(u.Number(u.Per)), u.Name);
                Assert.AreSame(u, Upgrades.Of(u.Id));
            }
            foreach (UpgradeId id in System.Enum.GetValues(typeof(UpgradeId))) Assert.IsNotNull(Upgrades.Of(id), "no entry for " + id);
            Assert.AreEqual("в любой стойке: шанс 15\u00A0%, что удар критический — вдвое больше урона", Upgrades.Of(UpgradeId.Crit).CardLine);
            Assert.AreEqual("в любой стойке: шанс 30\u00A0%, что удар критический — вдвое больше урона", Upgrades.Of(UpgradeId.Crit).LineFor(2));
            // Nothing in the table touches the kick, and nothing is left of the dash (19 December).
            foreach (var u in Upgrades.All)
            {
                StringAssert.DoesNotContain("пин", u.Line, u.Name);
                StringAssert.DoesNotContain("рыв", u.Line, u.Name);
                StringAssert.DoesNotContain("стен", u.Line, u.Name);
            }
            // Gear says what it replaces.
            Assert.AreEqual("в руки вместо меча", RewardText.Line(RewardCard.Of(ItemKind.Mace), Loadout.Sword, default, null));
            StringAssert.Contains("щит придётся бросить", RewardText.Line(RewardCard.Of(ItemKind.Greatsword), Loadout.SwordShield, default, null));
            Assert.AreEqual("надеть вместо стёганки", RewardText.Line(RewardCard.Of(ItemKind.Mail), Loadout.Sword, Outfit.Of(ItemKind.PaddedCoat), null));
            StringAssert.Contains("ничего", RewardText.Line(RewardCard.Of(ItemKind.Helmet), Loadout.Sword, default, null));
            var two = new UpgradeSet();
            two.Add(UpgradeId.Crit);
            StringAssert.Contains("уже 1 из 2", RewardText.Line(RewardCard.Of(UpgradeId.Crit), Loadout.Sword, default, two));
        }

        static MovePerks Perks(GameObject body) => body.TryGetComponent<PlayerMoves>(out var m) ? m.Perks : default;
        static PathPerks Paths(GameObject body) => body.TryGetComponent<PlayerMoves>(out var m) ? m.Paths : default;

        /// <summary>Every number an upgrade may touch, by name, on one body.</summary>
        static Dictionary<string, float> Numbers(GameObject body)
        {
            var h = body.GetComponent<Health>();
            var arm = body.GetComponent<SwordArmController>();
            var driver = body.GetComponent<CharacterIntentDriver>();
            var u = PlayerUpgrades.Of(h);
            return new Dictionary<string, float>
            {
                ["MaxHealth"] = h.MaxHealth,
                ["LossPerBlunt"] = h.PoiseRules.LossPerBlunt,
                ["LossPerPenetrating"] = h.PoiseRules.LossPerPenetrating,
                ["RegenPerSecond"] = h.PoiseRules.RegenPerSecond,
                ["TakesBlunt"] = h.Takes.Blunt,
                ["TakesCutting"] = h.Takes.Cutting,
                ["TakesPiercing"] = h.Takes.Piercing,
                ["SwingSpeed"] = arm.SwingSpeed,
                ["StrikeBonus"] = arm.StrikeBonus,
                ["GuardBreakBonus"] = arm.GuardBreakBonus,
                ["GuardWearFactor"] = arm.GuardWearFactor,
                ["CooldownSeconds"] = arm.SwingRules.CooldownSeconds,
                ["CooldownPerRecovery"] = arm.SwingRules.CooldownPerRecovery,
                ["WalkSpeed"] = driver.WalkSpeed,
                ["RunSpeed"] = driver.RunSpeed,
                ["HealPerKill"] = u != null ? u.HealPerKill : 0f,
                ["RaiseRate"] = u != null ? u.RaiseRate : 1f,
                ["Riposte"] = Perks(body).Riposte ? 1f : 0f,
                ["Sweep"] = Perks(body).Sweep,
                ["Fury"] = Perks(body).Fury,
                ["FollowUp"] = Perks(body).FollowUp ? 1f : 0f,
                ["CritChance"] = Perks(body).CritChance,
                ["LightningChance"] = Perks(body).LightningChance,
                ["Smite"] = Perks(body).Smite ? 1f : 0f,
                ["Cleave"] = Perks(body).Cleave ? 1f : 0f,
                ["SecondWind"] = Perks(body).SecondWind ? 1f : 0f,
                ["Stances"] = Paths(body).Stances,
                ["Flourish"] = Paths(body).Flourish ? 1f : 0f,
                ["Executioner"] = Paths(body).Executioner ? 1f : 0f,
                ["Chain"] = Paths(body).Chain ? 1f : 0f,
                ["ThunderGuard"] = Paths(body).ThunderGuard ? 1f : 0f,
                ["Tempest"] = Paths(body).Tempest ? 1f : 0f,
                ["Spark"] = Paths(body).Spark ? 1f : 0f,
                ["Thunderclap"] = Paths(body).Thunderclap ? 1f : 0f,
                ["BladeMaster"] = Paths(body).BladeMaster ? 1f : 0f,
            };
        }

        /// <summary>What one card of each upgrade must change, and to what share of the number it was made with.</summary>
        static readonly Dictionary<UpgradeId, (string Name, float Times)[]> Expected = new Dictionary<UpgradeId, (string, float)[]>
        {
            [UpgradeId.Bloodthirst] = new[] { ("HealPerKill", float.NaN) },
            // The cards write on the body's perks (0 before: the value itself; NaN: the card's Per).
            [UpgradeId.Riposte] = new[] { ("Riposte", 1f) },
            [UpgradeId.Sweep] = new[] { ("Sweep", float.NaN) },
            [UpgradeId.Fury] = new[] { ("Fury", float.NaN) },
            [UpgradeId.FollowUp] = new[] { ("FollowUp", 1f) },
            [UpgradeId.Crit] = new[] { ("CritChance", float.NaN) },
            [UpgradeId.Lightning] = new[] { ("LightningChance", float.NaN) },
            [UpgradeId.Smite] = new[] { ("Smite", 1f) },
            [UpgradeId.Cleave] = new[] { ("Cleave", 1f), ("Executioner", 1f) },
            [UpgradeId.SecondWind] = new[] { ("SecondWind", 1f) },
            // The paths (protocol 16): a stance is a bit of Stances; the later steps a switch each.
            [UpgradeId.StanceQuick] = new[] { ("Stances", (float)PathPerks.Bit(Stance.Quick)) },
            [UpgradeId.StanceHeavy] = new[] { ("Stances", (float)PathPerks.Bit(Stance.Heavy)) },
            [UpgradeId.StanceStorm] = new[] { ("Stances", (float)PathPerks.Bit(Stance.Storm)) },
            [UpgradeId.Flourish] = new[] { ("Flourish", 1f) },
            [UpgradeId.ChainLightning] = new[] { ("Chain", 1f) },
            [UpgradeId.ThunderGuard] = new[] { ("ThunderGuard", 1f) },
            [UpgradeId.Tempest] = new[] { ("Tempest", 1f) },
            [UpgradeId.Spark] = new[] { ("Spark", 1f) },
            [UpgradeId.Thunderclap] = new[] { ("Thunderclap", 1f) },
            [UpgradeId.BladeMaster] = new[] { ("BladeMaster", 1f) },
        };

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_EveryUpgrade_ChangesWhatItSays_OnTopOfTheBody_AndNothingElse()
        {
            foreach (var spec in Upgrades.All)
            {
                Assert.IsTrue(Expected.ContainsKey(spec.Id), "the test does not know " + spec.Id);
                var f = MakeCharacter(spec.Name, Vector3.zero, 0f, Faction.Players);
                var before = Numbers(f.Go);
                var set = new UpgradeSet();
                set.Add(spec.Id);
                var u = PlayerUpgrades.Apply(f.Go, set);
                Assert.IsNotNull(u, spec.Name);
                var after = Numbers(f.Go);
                var changes = new Dictionary<string, float>();
                foreach (var (name, times) in Expected[spec.Id]) changes[name] = times;
                foreach (var pair in before)
                {
                    if (!changes.TryGetValue(pair.Key, out float times))
                    {
                        Assert.AreEqual(pair.Value, after[pair.Key], $"{spec.Name} changed {pair.Key}");
                        continue;
                    }
                    if (float.IsNaN(times)) Assert.AreEqual(spec.Per, after[pair.Key], 1e-5f, $"{spec.Name}: {pair.Key}");
                    else if (pair.Value == 0f) Assert.AreEqual(times, after[pair.Key], 1e-4f, $"{spec.Name}: {pair.Key}");
                    else Assert.AreEqual(pair.Value * times, after[pair.Key], 1e-4f * Mathf.Max(1f, pair.Value), $"{spec.Name}: {pair.Key}");
                }
                // Laid on again (the next body, a second call): the same, not twice as much.
                PlayerUpgrades.Apply(f.Go, set);
                CollectionAssert.AreEqual(after, Numbers(f.Go), spec.Name + ": applied twice is more than once");
                // As many as it may take, and one more than that counts as the most.
                set.Set(spec.Id, spec.Max + 1);
                PlayerUpgrades.Apply(f.Go, set);
                var most = Numbers(f.Go);
                set.Set(spec.Id, spec.Max);
                PlayerUpgrades.Apply(f.Go, set);
                CollectionAssert.AreEqual(most, Numbers(f.Go), spec.Name + ": past its limit");
                // None: as it was made.
                PlayerUpgrades.Apply(f.Go, new UpgradeSet());
                CollectionAssert.AreEqual(before, Numbers(f.Go), spec.Name + ": not undone");
                Object.Destroy(f.Go);
            }
            yield return null;
            AssertNoErrors("every upgrade");
        }

        /// <summary>
        /// No upgrades: nothing is written and nothing is added, so a fight is the fight it always
        /// was (the arm's three factors are 1 and multiply by exactly 1). A body is compared with
        /// one that never saw the rewards, number by number, and both swing a blow of the same kind.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_NoUpgrades_WriteNothing_AFightIsAsItWas()
        {
            var plain = MakeCharacter("Plain", new Vector3(-3f, 0f, 0f), 0f, Faction.Players);
            var none = MakeCharacter("No upgrades", new Vector3(3f, 0f, 0f), 0f, Faction.Players);
            Assert.IsNull(PlayerUpgrades.Apply(none.Go, new UpgradeSet()), "no upgrades made a component");
            Assert.IsNull(PlayerUpgrades.Apply(none.Go, null));
            Assert.IsNull(none.Go.GetComponent<PlayerUpgrades>());
            CollectionAssert.AreEqual(Numbers(plain.Go), Numbers(none.Go));
            Assert.AreEqual(1f, none.Arm.StrikeBonus);
            Assert.AreEqual(1f, none.Arm.GuardBreakBonus);
            Assert.AreEqual(1f, none.Arm.GuardWearFactor);
            // The same swing on both: the same multiplier while it is live.
            float[] multiplier = new float[2];
            var fighters = new[] { plain, none };
            for (int i = 0; i < 2; i++)
            {
                var who = fighters[i];
                who.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = who.Position + Vector3.forward * 3f, Attack = true };
                yield return RunUntil(() => who.Arm.Sword.CanDamage, 3f);
                Assert.IsTrue(who.Arm.Sword.CanDamage, who + ": the swing never went live");
                multiplier[i] = who.Arm.Sword.StrikeMultiplier;
                who.Feed.Source = null;
            }
            Assert.AreEqual(multiplier[0], multiplier[1], "the blow of a body without upgrades is not the blow it was");
            // A card that acts per blow (a critical one) leaves the swing itself as it was.
            var set = new UpgradeSet();
            set.Add(UpgradeId.Crit);
            PlayerUpgrades.Apply(none.Go, set);
            yield return Run(1.5f);
            none.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = none.Position + Vector3.forward * 3f, Attack = true };
            yield return RunUntil(() => none.Arm.Sword.CanDamage, 3f);
            Assert.AreEqual(multiplier[0], none.Arm.Sword.StrikeMultiplier, 1e-4f, "a per-blow card changed the swing");
            AssertNoErrors("no upgrades");
        }

        /// <summary>No altar stands where going to it takes one down the exit; every altar is on its room's floor.</summary>
        [Test]
        public void Rewards_TheAltar_StandsInItsRoom_AndNeverAtTheExit()
        {
            int checkedRooms = 0, moved = 0;
            for (int seed = 1; seed <= 120; seed++)
                for (int floor = 0; floor < RunDefaults.Floors - 1; floor++)
                {
                    var p = DungeonParameters.Default;
                    p.Floor = floor;
                    p.Floors = RunDefaults.Floors;
                    var layout = DungeonGenerator.Generate(seed + floor, p);
                    var nav = new DungeonNavGrid(layout, doorsClosed: true);
                    for (int r = 1; r < layout.Rooms.Count; r++)
                    {
                        if (layout.Rooms[r].EnemySpawns.Count == 0) continue;
                        var at = RunRewards.AltarPosition(layout, nav, r);
                        var flat = new Vector2(at.x, at.z);
                        Assert.AreEqual(r, layout.AreaAt(flat), $"seed {seed} floor {floor + 1}: the altar of room {r} is not in it");
                        Assert.IsTrue(nav.IsWalkableAt(flat), $"seed {seed} floor {floor + 1}: the altar of room {r} is not on a walkable cell");
                        if (r == layout.Rooms.Count - 1)
                        {
                            float d = Vector2.Distance(flat, layout.Exit);
                            Assert.Greater(d, RewardDefaults.AltarReach + DungeonLayout.ExitRadius, $"seed {seed} floor {floor + 1}: the last altar is {d} m from the exit");
                            if (Vector2.Distance(layout.Rooms[r].Interior.Center, layout.Exit) < RewardDefaults.AltarReach + DungeonLayout.ExitRadius + 0.6f) moved++;
                        }
                        checkedRooms++;
                    }
                }
            Debug.Log($"[TEST] altars: {checkedRooms} rooms checked, {moved} moved away from the exit");
        }

        // ------------------------------------------------------------------ in a run

        static void KillRoom(DungeonBootstrap boot, int room)
        {
            foreach (var s in boot.Run.Skeletons[room])
            {
                var h = s.GetComponent<Health>();
                if (h.IsDead) continue;
                var hit = new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 1e5f, Attacker = boot.Player };
                h.ApplyHit(in hit);
            }
        }

        static int FirstRewardRoom(DungeonBootstrap boot)
        {
            for (int r = 0; r < boot.Run.Layout.Rooms.Count; r++) if (boot.Rewards.HasReward(r)) return r;
            return -1;
        }

        /// <summary>The bootstrap's player, driven by the test instead of the devices.</summary>
        static Fighter Drive(DungeonBootstrap boot)
        {
            var player = boot.Player;
            player.GetComponent<PlayerController>().ApplyLocally = false;
            return new Fighter
            {
                Go = player, Ragdoll = player.GetComponent<ActiveRagdoll>(), Health = player.GetComponent<Health>(),
                Arm = player.GetComponent<SwordArmController>(), Feed = player.AddComponent<IntentFeed>(),
            };
        }

        IEnumerator WalkToAltar(DungeonBootstrap boot, int room, Fighter me)
        {
            var at = boot.Rewards.AltarAt(room);
            me.Feed.Source = WalkTo(me, () => at, boot.Run.Nav, 0.6f);
            yield return RunUntil(() => boot.Rewards.AtAltar(me.Health, room, -0.6f), 25f);
            me.Feed.Source = null;
            Assert.IsTrue(boot.Rewards.AtAltar(me.Health, room), "could not walk to the altar of room " + room);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_AClearedRoom_HasAnAltar_AnOfferForThePlayer_AndAChoiceIsChecked()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            yield return Run(1f);
            var rewards = boot.Rewards;
            int room = FirstRewardRoom(boot);
            Assert.That(room, Is.GreaterThan(0), "the first room has a reward");
            Assert.IsFalse(rewards.HasReward(0), "the first room (no enemies) has a reward");
            Assert.IsNull(rewards.AltarIn(0), "an altar in the first room");
            Assert.AreEqual(0, rewards.Mine.Offers.Count);
            KillRoom(boot, room);
            yield return Run(0.3f);
            Assert.IsTrue(boot.Run.IsCleared(room));
            var offer = rewards.Mine.In(room);
            Assert.IsNotNull(offer, "no offer for a cleared room");
            Assert.AreEqual(RewardDefaults.CardsPerOffer, offer.Cards.Count);
            var altar = rewards.AltarIn(room);
            Assert.IsNotNull(altar, "no altar");
            Assert.IsTrue(altar.Lit);
            Assert.AreEqual(0, altar.GetComponentsInChildren<Collider>().Length, "the altar has colliders");
            // The same seed and room: the same offer, whatever else.
            var again = RewardOffers.Make(new OfferContext
            {
                RunSeed = 7, Floor = 0, Room = room, Slot = 0, Health = 1f, Have = new UpgradeSet(), Holds = Loadout.Sword, Coop = false,
                Committed = true, Armour = ArmourSettings.InUse,
            });
            CollectionAssert.AreEqual(again, offer.Cards);

            // Checked: far away, no such card, a room without an offer, a room not cleared.
            var me = boot.Player.GetComponent<Health>();
            Assert.AreEqual(RewardRefusal.TooFar, rewards.Choose(0, room, 0, me));
            Assert.AreEqual(RewardRefusal.BadCard, rewards.Choose(0, room, 7, me, 100f));
            Assert.AreEqual(RewardRefusal.BadCard, rewards.Choose(0, room, -1, me, 100f));
            Assert.AreEqual(RewardRefusal.NoOffer, rewards.Choose(0, 0, 0, me, 100f));
            Assert.AreEqual(RewardRefusal.NoOffer, rewards.Choose(0, room + 1, 0, me, 100f));
            Assert.AreEqual(RewardRefusal.NoOffer, rewards.Choose(2, room, 0, me, 100f), "another slot's");
            Assert.IsTrue(offer.Open, "a refused choice took the card");

            // At the altar, the cards: a choice that counts.
            var fighter = Drive(boot);
            yield return WalkToAltar(boot, room, fighter);
            int pick = offer.Cards.FindIndex(c => c.Kind == RewardKind.Upgrade);
            Assert.That(pick, Is.GreaterThanOrEqualTo(0), "no upgrade in " + string.Join(",", offer.Cards));
            var card = offer.Cards[pick];
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, room, pick, me));
            Assert.AreEqual(pick, offer.Taken);
            Assert.AreEqual(1, rewards.Mine.Have.Count(card.Upgrade));
            Assert.IsNotNull(PlayerUpgrades.Of(me), "the upgrade is not on the body");
            Assert.IsFalse(altar.Lit, "the altar burns after the choice");
            // Again: taken. Another card of it: taken.
            Assert.AreEqual(RewardRefusal.Taken, rewards.Choose(0, room, pick, me));
            Assert.AreEqual(RewardRefusal.Taken, rewards.Choose(0, room, (pick + 1) % 3, me));
            Assert.AreEqual(1, rewards.Mine.Have.Total, "a repeated choice gave twice");
            Assert.AreEqual(-1, rewards.OfferInReach(), "a taken offer is still in reach");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("a choice");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_Healing_Crit_Bloodthirst_AndGear_DoWhatTheySay()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            yield return Run(1f);
            var rewards = boot.Rewards;
            var me = boot.Player.GetComponent<Health>();
            int room = FirstRewardRoom(boot);
            // Hurt to a third: the offer's first card heals.
            me.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = me.Ragdoll.Pelvis.position, Damage = me.MaxHealth * 0.66f });
            yield return Run(2.5f); // up again
            float hurt = me.Current;
            Assert.That(hurt, Is.LessThan(0.5f * me.MaxHealth));
            KillRoom(boot, room);
            yield return null;
            var offer = rewards.Mine.In(room);
            Assert.AreEqual(RewardCard.Heal, offer.Cards[0], "hurt, and no healing card first");
            var fighter = Drive(boot);
            yield return WalkToAltar(boot, room, fighter);
            hurt = me.Current;
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, room, 0, me));
            Assert.AreEqual(Mathf.Min(me.MaxHealth, hurt + RewardDefaults.HealFraction * me.MaxHealth), me.Current, 0.01f, "healing");
            Assert.AreEqual(1, rewards.Mine.Heals);

            // The next rooms' offers, made to order: a critical eye, bloodthirst, gear.
            int next = room + 1;
            while (next < boot.Run.Layout.Rooms.Count && !rewards.HasReward(next)) next++;
            Assert.Less(next, boot.Run.Layout.Rooms.Count, "a second room with a reward");
            KillRoom(boot, next);
            yield return null;
            var second = rewards.Mine.In(next);
            second.Cards.Clear();
            second.Cards.AddRange(new[] { RewardCard.Of(UpgradeId.Crit), RewardCard.Of(UpgradeId.Bloodthirst), RewardCard.Of(ItemKind.Mace) });
            yield return WalkToAltar(boot, next, fighter);
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, next, 0, me));
            Assert.AreEqual(0.15f, PlayerUpgrades.Of(me).Moves.Perks.CritChance, 1e-5f, "the critical eye is not on the body");
            // The rest by hand, on a third offer of the same room (a test's liberty).
            second.Taken = -1;
            // Two open offers may hold an upgrade's last card: the second is refused and the offer stays for another.
            var crit = Upgrades.Of(UpgradeId.Crit);
            rewards.Mine.Have.Set(UpgradeId.Crit, crit.Max);
            Assert.AreEqual(RewardRefusal.AtLimit, rewards.Choose(0, next, 0, me));
            Assert.IsTrue(second.Open, "a card that cannot be had used the offer up");
            Assert.AreEqual(crit.Max, rewards.Mine.Have.Count(UpgradeId.Crit), "past its limit");
            boot.RewardScreen.ReadKeys = false;
            Assert.IsTrue(boot.RewardScreen.Open(next));
            Assert.AreEqual(RewardRefusal.AtLimit, boot.RewardScreen.Pick(0));
            Assert.IsTrue(boot.RewardScreen.IsOpen, "the cards closed on a card that cannot be had");
            boot.RewardScreen.Close();
            rewards.Mine.Have.Set(UpgradeId.Crit, 1);
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, next, 1, me));
            me.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = me.Ragdoll.Pelvis.position, Damage = 20f });
            yield return Run(2f);
            float beforeKill = me.Current;
            var victim = MakeCharacter("Victim", new Vector3(0f, 0f, -40f), 0f, Faction.Undead);
            yield return null; // the run's rules hear of it
            int healsTold = PerkCues.Told[(int)PerkCueKind.Heal];
            victim.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = victim.Position, Damage = 1e5f, Attacker = boot.Player });
            yield return null;
            Assert.AreEqual(beforeKill + Upgrades.Of(UpgradeId.Bloodthirst).Per, me.Current, 0.01f, "bloodthirst");
            Assert.AreEqual(healsTold + 1, PerkCues.Told[(int)PerkCueKind.Heal], "the heal for a kill was not shown (no green number, no sound)");
            second.Taken = -1;
            var field = boot.Run.Items;
            int lying = field.Items.Count;
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, next, 2, me));
            Assert.IsTrue(second.Pending || second.Taken == 2);
            yield return RunUntil(() => !second.Pending, 3f);
            yield return Run(0.3f);
            Assert.AreEqual(2, second.Taken, "the gear was not given");
            Assert.AreEqual(Loadout.Mace, fighter.Arm.Loadout, "the mace is not in hand");
            Assert.AreEqual(lying + 1, field.Items.Count, "the sword did not fall");
            CollectionAssert.Contains(rewards.Mine.Gear, ItemKind.Mace);
            Object.Destroy(victim.Go);
            Object.Destroy(boot.gameObject);
            AssertNoErrors("healing and gear");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_Upgrades_GoOnToTheNextFloor_SurviveBeingRaised_AndANewRunHasNone()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            boot.Rules.LoseDelay = 0.5f;
            yield return Run(1f);
            var rewards = boot.Rewards;
            int room = FirstRewardRoom(boot);
            KillRoom(boot, room);
            yield return null;
            var offer = rewards.Mine.In(room);
            offer.Cards[0] = RewardCard.Of(UpgradeId.Crit);
            var me = boot.Player.GetComponent<Health>();
            Assert.AreEqual(RewardRefusal.None, rewards.Choose(0, room, 0, me, 100f));
            float upgraded = PlayerUpgrades.Of(me).Moves.Perks.CritChance;
            Assert.AreEqual(0.15f, upgraded, 1e-5f);

            // Raised (as a friend would: the same body back on its feet): still upgraded.
            me.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = me.Ragdoll.Pelvis.position, Damage = 1e5f });
            me.Revive(RunDefaults.RaiseHealthFraction);
            Assert.AreEqual(upgraded, PlayerUpgrades.Of(me).Moves.Perks.CritChance, "raised without the upgrade");

            // The next floor: a new body, with it; the offers of the old floor are gone.
            boot.Run.NextFloor();
            yield return Run(0.5f);
            var body = boot.Player.GetComponent<Health>();
            Assert.AreNotSame(me, body);
            Assert.IsNotNull(PlayerUpgrades.Of(body), "the next floor's body has no upgrades");
            Assert.AreEqual(upgraded, PlayerUpgrades.Of(body).Moves.Perks.CritChance, "the next floor's body lost the upgrade");
            Assert.AreEqual(body.MaxHealth, body.Current, "the next floor's body is not at full health");
            Assert.AreEqual(0, rewards.Mine.Offers.Count, "an offer of the old floor is left");
            Assert.AreEqual(1, rewards.Mine.Have.Count(UpgradeId.Crit));

            // Death, a new run: nothing.
            Kill(body);
            yield return RunUntil(() => boot.Rules.IsOver, 3f);
            Assert.IsTrue(ScreenOf(boot).TakenText().Contains("Верный глаз"), "the end screen does not say what was taken: " + ScreenOf(boot).TakenText());
            ScreenOf(boot).PressNewRun();
            yield return Run(0.5f);
            Assert.IsTrue(rewards.Mine.Have.IsEmpty, "a new run kept the upgrades");
            Assert.AreEqual(boot.PlayerHealth, boot.Player.GetComponent<Health>().MaxHealth, "a new run's body is upgraded");
            Assert.IsNull(boot.Player.GetComponent<PlayerUpgrades>());
            Assert.AreEqual("Наград не взято.", ScreenOf(boot).TakenText());
            Object.Destroy(boot.gameObject);
            AssertNoErrors("carrying over");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_NoneAfterTheBoss_NoneWhenSwitchedOff()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            yield return Run(0.5f);
            boot.Run.StartFloor(boot.Floors - 1);
            yield return Run(0.5f);
            Assert.IsTrue(boot.Run.IsBossFloor);
            Assert.IsFalse(boot.Rewards.HasReward(boot.Run.Layout.BossRoom), "a reward after the boss");
            Object.Destroy(boot.gameObject);
            yield return null;

            var go = new GameObject("Dungeon");
            go.SetActive(false);
            var off = go.AddComponent<DungeonBootstrap>();
            off.ReadCommandLine = false;
            off.Seed = 7;
            off.RoomCount = 3;
            off.RewardsOn = false;
            go.SetActive(true);
            yield return Run(0.5f);
            int room = FirstRewardRoom(off);
            KillRoom(off, room);
            yield return Run(0.3f);
            Assert.IsTrue(off.Run.IsCleared(room));
            Assert.AreEqual(0, off.Rewards.Mine.Offers.Count, "an offer with the rewards off");
            Assert.AreEqual(0, off.Rewards.Altars.Count, "an altar with the rewards off");
            Assert.IsTrue(DungeonCommandLine.Parse(new[] { "game", "-phazelessNoRewards" }).NoRewards);
            Object.Destroy(go);
            AssertNoErrors("no rewards");
        }

        /// <summary>
        /// The cards on screen: G at the altar is theirs (not the item's next to it), they take all the
        /// input (a click on a card is no blow, 1 2 3 choose no weapon), alone they stop the game and
        /// let it go when they close, however they close.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_TheCards_TakeTheInput_StopTheGameAlone_AndLetItGo()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            yield return Run(1f);
            var screen = boot.RewardScreen;
            screen.ReadKeys = false;
            screen.Draw = false;
            int room = FirstRewardRoom(boot);
            KillRoom(boot, room);
            var fighter = Drive(boot);
            yield return WalkToAltar(boot, room, fighter);
            yield return null;
            yield return null;
            Assert.AreEqual(room, screen.InReach, "the altar is not in reach");
            Assert.IsTrue(PlayerInputReader.TakeKeyClaimed, "G at the altar is not the altar's");
            Assert.IsFalse(PlayerInputReader.ApplyClaims(new PlayerInputFrame { TakePressed = true }).TakePressed, "G would also pick up an item");
            Assert.IsTrue(PlayerInputReader.ApplyClaims(new PlayerInputFrame { Move = Vector2.one * 0.5f }).Move.sqrMagnitude > 0f, "the altar took the movement");

            Assert.IsTrue(screen.Open(room));
            Assert.IsTrue(screen.IsOpen);
            Assert.AreEqual(0f, Time.timeScale, "the cards did not stop the game alone");
            Assert.IsTrue(screen.StoppedTheWorld);
            var claimed = PlayerInputReader.ApplyClaims(new PlayerInputFrame { AttackHeld = true, LoadoutPressed = 2, TakePressed = true, Move = Vector2.up });
            Assert.IsFalse(claimed.AttackHeld, "a click on a card would be a blow");
            Assert.AreEqual(0, claimed.LoadoutPressed, "2 would also choose a weapon");
            Assert.AreEqual(Vector2.zero, claimed.Move);
            Assert.IsTrue(PlayerInputReader.KeyboardClaimed, "the pause menu would open on Esc");
            float fixedTime = Time.fixedTime;
            yield return null;
            yield return null;
            Assert.AreEqual(fixedTime, Time.fixedTime, "the game went on under the cards");
            Assert.AreEqual(1, boot.Run.Floor + 1);

            screen.Close();
            Assert.AreEqual(1f, Time.timeScale, "closed, and the game still stopped");
            Assert.IsFalse(screen.IsOpen);
            // The mouse button of a click that closed them is the cards' until let go.
            Assert.IsFalse(PlayerInputReader.ApplyClaims(new PlayerInputFrame { AttackHeld = true }).AttackHeld);
            Assert.IsTrue(rewards(boot).Mine.In(room).Open, "closing took a card");
            yield return null;
            yield return null;
            Assert.IsTrue(PlayerInputReader.ApplyClaims(new PlayerInputFrame()).AttackHeld == false);
            Assert.IsTrue(PlayerInputReader.ApplyClaims(new PlayerInputFrame { AttackHeld = true }).AttackHeld, "a new press after the cards is no blow");

            // Open again, and choose: closed, the game goes on, one card taken.
            Assert.IsTrue(screen.Open(room));
            Assert.AreEqual(0f, Time.timeScale);
            Assert.AreEqual(RewardRefusal.None, screen.Pick(1));
            Assert.AreEqual(1f, Time.timeScale);
            Assert.IsFalse(screen.IsOpen);
            yield return RunUntil(() => !rewards(boot).Mine.In(room).Pending, 3f);
            Assert.AreEqual(1, rewards(boot).Mine.In(room).Taken);
            Assert.IsFalse(screen.Open(room), "the cards of a taken offer opened");

            // Closed by what happens: the floor goes (and the game stopped by the cards with it).
            int next = room + 1;
            while (!boot.Rewards.HasReward(next)) next++;
            KillRoom(boot, next);
            yield return null;
            Assert.IsTrue(screen.Open(next));
            boot.Run.NextFloor();
            yield return null;
            Assert.IsFalse(screen.IsOpen, "the cards outlived their floor");
            Assert.AreEqual(1f, Time.timeScale);
            // ... and the component itself.
            fighter = null;
            yield return Run(0.5f);
            Object.Destroy(boot.gameObject);
            yield return null;
            Assert.AreEqual(1f, Time.timeScale);
            AssertNoErrors("the cards");
        }

        static RunRewards rewards(DungeonBootstrap boot) => boot.Rewards;

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Rewards_TheCardsClose_AndTheGameGoesOn_WhenTheScreenGoes()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            yield return Run(0.5f);
            int room = FirstRewardRoom(boot);
            KillRoom(boot, room);
            yield return null;
            Assert.IsTrue(boot.RewardScreen.Open(room));
            Assert.AreEqual(0f, Time.timeScale);
            Object.Destroy(boot.gameObject);
            yield return null;
            Assert.AreEqual(1f, Time.timeScale, "the game stayed stopped after the dungeon went");
            Assert.IsFalse(AudioListener.pause);
            AssertNoErrors("cards gone");
        }

        /// <summary>The autopilot takes a reward at every altar by itself (through the request, without the cards: the game never stops for it).</summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Rewards_TheAutopilot_TakesThemByItself()
        {
            var boot = MakeBootstrap(7, noEnemies: false);
            boot.PlayerHealth = 5000f;
            yield return Run(0.3f);
            boot.Run.NextFloor(); // its player is made anew with the health above
            yield return null;
            boot.Player.GetComponent<PlayerController>().ApplyLocally = false;
            var pilot = boot.Player.AddComponent<DungeonAutopilot>();
            pilot.Run = boot.Run;
            pilot.Rewards = boot.Rewards;
            int floor = boot.Run.Floor;
            int rooms = 0;
            for (int r = 0; r < boot.Run.Layout.Rooms.Count; r++) if (boot.Rewards.HasReward(r)) rooms++;
            yield return RunUntil(() => boot.Run.Floor != floor || boot.Rewards.Mine.Have.Total + boot.Rewards.Mine.Heals + boot.Rewards.Mine.Gear.Count >= rooms, 240f);
            var mine = boot.Rewards.Mine;
            int taken = mine.Have.Total + mine.Heals + mine.Gear.Count;
            Debug.Log($"[TEST] the autopilot took {taken} of {rooms}: {mine.Have}, heals {mine.Heals}, gear {mine.Gear.Count}; time stood still: {Time.timeScale}");
            Assert.AreEqual(rooms, taken, "the autopilot did not take a reward in every room");
            Assert.AreEqual(1f, Time.timeScale);
            Assert.IsFalse(boot.RewardScreen.IsOpen, "the autopilot opened the cards");
            Object.Destroy(boot.gameObject);
            AssertNoErrors("autopilot rewards");
        }
    
        // ------------------------------------------------------------------ the measurement (STATUS.md)

        struct SoloRun
        {
            public bool Won;
            public int Floor, Room, Kills, Taken;
            public float Seconds;
            public string Have;
        }

        /// <summary>One whole run alone, played by the autopilot (holding attack, or carefully), with the rewards on or off.</summary>
        IEnumerator PlayARun(int seed, bool careful, bool rewardsOn, float limit, System.Action<SoloRun> done)
        {
            var go = new GameObject($"Run {seed}");
            go.SetActive(false);
            var boot = go.AddComponent<DungeonBootstrap>();
            boot.ReadCommandLine = false;
            boot.Seed = seed;
            boot.RewardsOn = rewardsOn;
            boot.PlayerCreated += player =>
            {
                player.GetComponent<PlayerController>().ApplyLocally = false;
                var pilot = player.AddComponent<DungeonAutopilot>();
                pilot.Run = boot.Run;
                pilot.Careful = careful;
                pilot.Rewards = boot.Rewards;
            };
            go.SetActive(true);
            yield return RunUntil(() => boot.Rules.IsOver, limit);
            var r = boot.Rules.Record;
            var mine = boot.Rewards.Mine;
            done(new SoloRun
            {
                Won = r.Phase == RunPhase.Won, Floor = r.FloorReached, Room = boot.Run.FurthestRoom, Kills = r.Players[0].Kills, Seconds = r.Seconds,
                Taken = mine.Have.Total + mine.Heals + mine.Gear.Count, Have = mine.Have + $" heals={mine.Heals} gear={mine.Gear.Count}",
            });
            // The player is not the bootstrap's child: it goes too, or the next run would find it (a body down to raise).
            if (boot.Player != null) Object.Destroy(boot.Player);
            Object.Destroy(go);
            yield return null;
            yield return null;
        }

        /// <summary>
        /// How far a lone player gets in a whole run, with the rewards and without, on the same seeds:
        /// the autopilot (it holds attack and never defends) and the careful script of the boss tests
        /// (DungeonAutopilot.Careful). Scripts, not people. For STATUS.md; run by name (long).
        /// </summary>
        [UnityTest, Explicit("a long measurement, for STATUS.md"), InCombatMode(CombatMode.Committed), Timeout(36000000)]
        public IEnumerator Measure_Rewards_ASoloRun_WithAndWithout()
        {
            const int Seeds = 10;
            var lines = new List<string>();
            foreach (bool careful in new[] { false, true })
                foreach (bool on in new[] { false, true })
                {
                    int won = 0;
                    float floors = 0f, seconds = 0f;
                    var each = new List<string>();
                    for (int seed = 101; seed < 101 + Seeds; seed++)
                    {
                        SoloRun run = default;
                        yield return PlayARun(seed, careful, on, 1500f, x => run = x);
                        if (run.Won) won++;
                        floors += run.Floor;
                        seconds += run.Seconds;
                        each.Add($"{seed}: {(run.Won ? "won" : $"floor {run.Floor} room {run.Room + 1}")} {N(run.Seconds, "F0")} s, kills {run.Kills}, rewards {run.Taken} ({run.Have})");
                        Debug.Log($"[TEST] solo run {(careful ? "careful" : "holds attack")} rewards {(on ? "on" : "off")} seed {seed}: " + each[each.Count - 1]);
                    }
                    lines.Add($"{(careful ? "careful" : "holds attack")}, rewards {(on ? "on" : "off")}: won {won}/{Seeds}, mean floor {N(floors / Seeds, "F1")}, mean {N(seconds / Seeds, "F0")} s\n        " + string.Join("\n        ", each));
                }
            Debug.Log("[TEST] solo runs with and without rewards:\n    " + string.Join("\n    ", lines));
        }
}
}
