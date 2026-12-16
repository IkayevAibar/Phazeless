using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>The spear, the greatsword, the halberd and the axe: each its own thing, the big ones in both hands, steady, and no trouble in narrow places.</summary>
    public partial class SkeletonPlayModeTests
    {
        static readonly Loadout[] TwoHanders = Loadouts.All.Where(l => l.IsTwoHanded()).ToArray();

        static System.Func<float, CharacterIntent> StandFacing(Vector3 point) => _ => new CharacterIntent { HasAim = true, AimPoint = point };

        // ------------------------------------------------------------------ without a body

        [Test]
        public void Weapons_AreData_EachSoundAndDifferent()
        {
            var settings = CombatSettings.Active;
            var names = new HashSet<string>();
            foreach (var w in Weapons.All)
            {
                var s = w.Stats(settings);
                Assert.IsNotNull(s, w.Name);
                Assert.IsTrue(names.Add(w.Name), w.Name);
                foreach (SwingKind kind in new[] { SwingKind.Forehand, SwingKind.Heavy, SwingKind.Thrust }) Assert.AreEqual(1f, Sum(s.SplitFor(kind)), 1e-5f, w.Name);
                Assert.That(w.Balance, Is.InRange(0f, w.Length), w.Name);
                Assert.That((byte)w.Kind, Is.LessThan(64), "a loadout is twice the kind, and the top bit of that byte is the press");
                if (w.Nothing) continue;
                Assert.IsTrue(Loadouts.IsKnownItem((byte)w.Kind));
                CollectionAssert.Contains(Loadouts.All, Loadouts.Of(w.Kind, false));
                Assert.AreEqual(w.TwoHanded == null, Loadouts.All.Contains(Loadouts.Of(w.Kind, true)), w.Name + " and a shield");
            }
            Assert.IsFalse(Loadouts.IsKnownItem((byte)ItemKind.Fists), "bare hands lie on the floor");
            Assert.IsFalse(Loadouts.IsKnown((byte)Loadout.Fists), "bare hands can be chosen");
            Assert.LessOrEqual(Loadouts.Keys.Length, 10);
            CollectionAssert.AllItemsAreUnique(Loadouts.Keys);
            foreach (var w in Weapons.All) if (!w.Nothing) Assert.IsTrue(Loadouts.Keys.Any(k => k.Weapon() == w.Kind), "no key for the " + w.Name);

            WeaponSpec SpecOf(ItemKind k) => Weapons.Of(k);
            WeaponStats Has(ItemKind k) => SpecOf(k).Stats(settings);
            Assert.AreEqual(ItemKind.Halberd, Weapons.All.OrderByDescending(w => w.Length).First().Kind, "the halberd is the longest");
            Assert.That(SpecOf(ItemKind.Spear).Length, Is.GreaterThan(1.5f * SpecOf(ItemKind.Sword).Length));
            float Cut(ItemKind k) => StepUntilDone(new CommittedSwing(settings.Swings, Has(k)));
            Assert.That(Cut(ItemKind.Axe), Is.InRange(Cut(ItemKind.Sword) + 0.01f, Cut(ItemKind.Mace) - 0.01f), "the axe is between the sword and the mace");
            Assert.That(Cut(ItemKind.Greatsword), Is.GreaterThan(1.25f * Cut(ItemKind.Sword)), "slow");
            Assert.That(Cut(ItemKind.Halberd), Is.GreaterThan(1.1f * Cut(ItemKind.Greatsword)), "the slowest");
            Assert.That(Has(ItemKind.Axe).GuardDamage, Is.InRange(Has(ItemKind.Sword).GuardDamage + 0.1f, Has(ItemKind.Mace).GuardDamage - 0.1f));
            Assert.That(Has(ItemKind.Halberd).Heavy.Blunt, Is.InRange(0.3f, 0.7f), "a chop both cuts and crushes");
            Assert.That(Has(ItemKind.Spear).StrengthOf(SwingKind.Thrust), Is.GreaterThan(1.2f), "the thrust first");
            Assert.That(Has(ItemKind.Spear).PositionFactor(0.5f, true, 0.75f), Is.LessThan(0.4f), "poor up close: that is the shaft");
        }

        [Test]
        public void Loadouts_WhateverIsTakenUp_NothingIsLostOrMadeUp()
        {
            var all = Loadouts.All.Concat(new[] { Loadout.Fists, Loadout.FistsShield }).ToArray();
            var items = Weapons.All.Where(w => !w.Nothing).Select(w => w.Kind).Append(ItemKind.Shield).ToArray();
            List<ItemKind> Things(Loadout l)
            {
                var list = new List<ItemKind>();
                if (!Weapons.Of(l.Weapon()).Nothing) list.Add(l.Weapon());
                if (l.HasShield()) list.Add(ItemKind.Shield);
                return list;
            }
            foreach (var held in all)
                foreach (var item in items)
                {
                    var after = held.With(item);
                    string what = $"{held.Name()} takes a {item.Name()}: {after.Name()}";
                    CollectionAssert.Contains(all, after, what);
                    Assert.IsFalse(after.IsTwoHanded() && after.HasShield(), what);
                    Assert.IsTrue(Things(after).Contains(item), what);
                    if (after == held) continue; // of no use: it is not taken
                    Loadouts.LeftOver(held, after, out bool weapon, out bool shield);
                    var now = Things(after);
                    if (weapon) now.Add(held.Weapon());
                    if (shield) now.Add(ItemKind.Shield);
                    var before = Things(held);
                    before.Add(item);
                    CollectionAssert.AreEquivalent(before, now, what);
                }
            Assert.AreEqual(Loadout.Halberd, Loadout.SwordShield.With(ItemKind.Halberd));
            Assert.AreEqual(Loadout.FistsShield, Loadout.Halberd.With(ItemKind.Shield));
            Assert.AreEqual(Loadout.AxeShield, Loadout.FistsShield.With(ItemKind.Axe));
        }

        // ------------------------------------------------------------------ in the hands

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator TwoHanded_BothHandsAreOnIt_AtRestAndInEverySwing_AndItIsSteady()
        {
            Assert.AreEqual(3, TwoHanders.Length);
            foreach (var l in TwoHanders)
            {
                var a = MakeHolding(l, "Holder", Vector3.zero, 0f, Faction.Players);
                a.Feed.Source = StandFacing(Vector3.forward * 5f);
                yield return Run(3f);
                float off = 0f, spin = 0f, sway = 0f;
                var tip = a.Arm.Sword.TipPosition;
                yield return Run(2f, () =>
                {
                    off = Mathf.Max(off, a.Arm.SecondGripOff);
                    spin = Mathf.Max(spin, a.Arm.Sword.Body.angularVelocity.magnitude);
                    sway = Mathf.Max(sway, Vector3.Distance(tip, a.Arm.Sword.TipPosition));
                });
                string text = $"at rest the left hand is at most {N(off, "F3")} m off, the point moves {N(sway, "F3")} m";
                Assert.That(off, Is.LessThan(0.06f), l.Name() + ": the left hand is not on it: " + text);
                Assert.That(sway, Is.LessThan(0.25f), l.Name() + ": it sways: " + text);
                Assert.That(spin, Is.LessThan(1f), l.Name() + ": it trembles: " + text);
                foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy, SwingKind.Thrust })
                {
                    int count = a.Arm.Swing.Count;
                    float loose = 0f, lean = 0f, top = 0f, high = 0f;
                    a.Feed.Source = OneSwing(a, () => Vector3.forward * 5f, kind);
                    yield return RunUntil(() => a.Arm.Swing.Count > count && !a.Arm.IsSwinging, 5f, () =>
                    {
                        loose = Mathf.Max(loose, a.Arm.SecondGripOff);
                        lean = Mathf.Max(lean, Vector3.Angle(a.Ragdoll.Pelvis.rotation * Vector3.up, Vector3.up));
                        top = Mathf.Max(top, a.Arm.Sword.TipVelocity.magnitude);
                        high = Mathf.Max(high, a.Position.y);
                    });
                    Assert.AreEqual(count + 1, a.Arm.Swing.Count);
                    text += $"; {kind} {N(loose)} m off, {N(top, "F0")} m/s, body leaning {N(lean, "F0")} degrees";
                    Assert.That(loose, Is.LessThan(0.25f), $"{l.Name()}, {kind}: the left hand has come off");
                    Assert.That(lean, Is.LessThan(20f), $"{l.Name()}, {kind}: it pulls its wielder over");
                    Assert.That(high, Is.LessThan(1.1f), $"{l.Name()}, {kind}: it lifts its wielder");
                    Assert.That(top, Is.LessThan(45f), $"{l.Name()}, {kind}");
                    a.Feed.Source = StandFacing(Vector3.forward * 5f);
                    yield return Run(1.5f);
                }
                Debug.Log($"[TEST] {l.Name()} in both hands: {text}");
                Assert.IsFalse(a.Ragdoll.IsLimp);
                Object.Destroy(a.Go);
                yield return null;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator TwoHanded_AfterAFall_TheHandComesBack_AndAnotherWeaponFreesTheArm()
        {
            foreach (var l in TwoHanders)
            {
                var a = MakeHolding(l, "Holder", Vector3.zero, 0f, Faction.Players);
                a.Feed.Source = StandFacing(Vector3.forward * 5f);
                yield return Run(1.5f);
                float mass = a.Ragdoll.TotalMass, fastest = 0f, highest = 0f;
                a.Ragdoll.SetLimp(true, 1.5f);
                a.Ragdoll.Pelvis.AddForce(new Vector3(3f, 0f, -1f), ForceMode.VelocityChange);
                yield return Run(1.4f, () =>
                {
                    fastest = Mathf.Max(fastest, a.Ragdoll.Pelvis.linearVelocity.magnitude);
                    highest = Mathf.Max(highest, a.Position.y);
                });
                Assert.That(a.Position.y, Is.LessThan(0.6f), l.Name() + " holds a limp body up");
                yield return RunUntil(() => a.Ragdoll.Strength >= 1f && a.Arm.SecondGripOff < 0.06f, 6f, () =>
                {
                    fastest = Mathf.Max(fastest, a.Ragdoll.Pelvis.linearVelocity.magnitude);
                    highest = Mathf.Max(highest, a.Position.y);
                });
                Debug.Log($"[TEST] {l.Name()}, fallen and up again: the left hand {N(a.Arm.SecondGripOff, "F3")} m off, the pelvis at most {N(fastest)} m/s and {N(highest)} m high");
                Assert.That(a.Arm.SecondGripOff, Is.LessThan(0.06f), l.Name() + ": the left hand does not come back");
                Assert.That(fastest, Is.LessThan(6f), l.Name() + ": launched");
                Assert.That(highest, Is.LessThan(1.2f), l.Name() + ": launched");

                a.Arm.Equip(Loadout.SwordShield);
                yield return Run(1f);
                Assert.AreEqual(0f, a.Arm.SecondGripOff);
                Assert.AreEqual(1, a.Go.GetComponentsInChildren<Shield>().Length);
                a.Arm.Equip(Loadout.Sword);
                yield return Run(0.3f);
                Assert.AreEqual(mass - Weapons.Of(l.Weapon()).Mass + SwordBuilder.Mass, a.Ragdoll.TotalMass, 1e-3f, "weight left behind");
                Assert.IsFalse(a.Go.GetComponent<ProceduralGait>().LeftArmOverridden, "the left arm is still taken");
                Object.Destroy(a.Go);
                yield return null;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Arms_RealSwingsLand_EachFromWhereItIsAtItsBest_AndTheSpearIsPoorUpClose()
        {
            float spearFar = 0f, spearNear = 0f;
            foreach (var (with, kind, distance) in new[]
            {
                (Loadout.Spear, SwingKind.Thrust, 1.9f), (Loadout.Spear, SwingKind.Thrust, 0.85f), (Loadout.Greatsword, SwingKind.Backhand, 1.45f), (Loadout.Greatsword, SwingKind.Heavy, 1.4f),
                (Loadout.Halberd, SwingKind.Heavy, 1.95f), (Loadout.Halberd, SwingKind.Backhand, 1.95f), (Loadout.Axe, SwingKind.Backhand, 1.15f), (Loadout.Axe, SwingKind.Heavy, 1.1f),
            })
            {
                int hits = 0;
                float sum = 0f;
                foreach (float aside in new[] { -0.08f, 0f, 0.08f })
                {
                    // (The weapon first: one made with somebody already there may begin caught behind an arm of theirs.)
                    var a = MakeHolding(with, "Attacker", Vector3.zero, 0f, Faction.Players);
                    yield return Run(1.2f);
                    var d = MakeCharacter("Target", new Vector3(aside, 0f, distance), 180f, Faction.Undead, false);
                    d.Health.MaxHealth = 1000f;
                    d.Health.Takes = CombatSettings.Active.PlayerTakes.Clone();
                    yield return Run(0.5f);
                    d.Health.Damaged += (hit, _) => { hits++; sum += hit.Damage; };
                    a.Feed.Source = OneSwing(a, () => d.Position, kind);
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 5f);
                    Object.Destroy(a.Go);
                    Object.Destroy(d.Go);
                    yield return null;
                }
                float each = sum / Mathf.Max(hits, 1);
                Debug.Log($"[TEST] arms: {with.Name()} {kind} from {N(distance)} m: {hits} of 3 land, {N(each, "F1")} damage each");
                if (with == Loadout.Spear && distance < 1f) { spearNear = each * hits / 3f; continue; }
                if (with == Loadout.Spear) spearFar = each * hits / 3f;
                Assert.That(hits, Is.GreaterThanOrEqualTo(2), $"{with.Name()} {kind} from {N(distance)} m hardly lands");
                Assert.That(each, Is.GreaterThan(8f), $"{with.Name()} {kind}: a tap");
            }
            Assert.That(spearNear, Is.LessThan(0.5f * spearFar), $"up close the spear does {N(spearNear, "F1")}, at its distance {N(spearFar, "F1")}");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Arms_AHalberdGoesThroughAGuard_AlmostAsAMaceDoes_AndAnAxeStandsBetween()
        {
            var r = new Dictionary<Loadout, OnGuard>();
            foreach (var with in new[] { Loadout.Sword, Loadout.Axe, Loadout.Mace }) yield return AtAGuard(with, Loadout.SwordShield, SwingKind.Backhand, x => r[with] = x);
            string what = string.Join("; ", r.Select(p => p.Key.Name() + " " + p.Value));
            foreach (var p in r) Assert.That(p.Value.Stopped, Is.GreaterThanOrEqualTo(2), what);
            Assert.That(r[Loadout.Axe].Guard, Is.GreaterThan(1.2f * r[Loadout.Sword].Guard), what);
            Assert.That(r[Loadout.Axe].Moved, Is.LessThan(r[Loadout.Mace].Moved), what);

            // The halberd from where its head is.
            int stopped = 0, swings = 0;
            float moved = 0f, poise = 1f, guard = 1f;
            foreach (var kind in new[] { SwingKind.Heavy, SwingKind.Backhand, SwingKind.Forehand })
                foreach (var (aside, distance) in new[] { (-0.1f, 1.8f), (0.1f, 1.8f), (0f, 1.9f), (-0.1f, 2f), (0.1f, 2f) })
                {
                    swings++;
                    var a = MakeHolding(Loadout.Halberd, "Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Undead);
                    var d = MakeHolding(Loadout.SwordShield, "Defender", new Vector3(0f, 0f, distance), 180f, Faction.Players);
                    d.Health.MaxHealth = 1000f;
                    d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = d.Position + Vector3.back * 3f };
                    yield return Run(1.2f);
                    int stops = 0;
                    float furthest = 0f, leastPoise = 1f, leastGuard = 1f;
                    var from = d.Position;
                    a.Arm.Sword.Rebounded += (_, __, ___) => stops++;
                    a.Feed.Source = OneSwing(a, () => d.Position, kind);
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 5f, () => { leastPoise = Mathf.Min(leastPoise, d.Health.Poise); leastGuard = Mathf.Min(leastGuard, d.Arm.GuardStability); });
                    yield return Run(0.5f, () => furthest = Mathf.Max(furthest, d.Position.z - from.z));
                    if (stops > 0)
                    {
                        stopped++;
                        moved = Mathf.Max(moved, furthest);
                        poise = Mathf.Min(poise, leastPoise);
                        guard = Mathf.Min(guard, leastGuard);
                    }
                    Object.Destroy(a.Go);
                    Object.Destroy(d.Go);
                    yield return null;
                }
            what = $"a halberd on a raised shield, stopped {stopped} of {swings}; at most {N(moved)} m back, guard down to {N(guard)}, poise to {N(poise)}";
            Debug.Log("[TEST] " + what);
            Assert.That(stopped, Is.GreaterThanOrEqualTo(1), what);
            Assert.That(moved, Is.GreaterThan(0.12f), what);
            Assert.That(poise, Is.LessThan(0.9f), what);
            Assert.That(guard, Is.LessThan(0.6f), what);
        }

        // ------------------------------------------------------------------ narrow places

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator LongWeapons_InACorridorAndADoorway_NobodyJamsStallsOrIsThrown()
        {
            // Side by side, each in its own place: three metres wide as in the dungeon, between walls
            // all along, or in the gap of a wall half a metre thick.
            var fights = new List<(string What, Fighter S, Fighter T, Vector3 At)>();
            int i = 0;
            foreach (bool corridor in new[] { true, false })
                foreach (var l in TwoHanders)
                    for (int seed = 1; seed <= 2; seed++)
                    {
                        var at = new Vector3(40f * (i % 4), 0f, 40f * (i / 4));
                        i++;
                        MakeBox("Floor of its own", at + new Vector3(0f, -0.25f, 0f), new Vector3(38f, 0.5f, 38f), loose: false);
                        float depth = corridor ? 12f : 0.5f;
                        foreach (int side in new[] { -1, 1 })
                        {
                            float width = corridor ? 0.5f : 6f;
                            MakeBox("Wall", at + new Vector3(side * (1.5f + 0.5f * width), 1.25f, 0f), new Vector3(width, 2.5f, depth), loose: false);
                        }
                        Physics.SyncTransforms();
                        var s = MakeEnemy(EnemyKind.Skeleton, at + new Vector3(0f, 0f, -3f), 0f, seed, l);
                        var t = MakeCharacter("Target", at + new Vector3(0.3f * (seed * 2 - 3), 0f, corridor ? 0.5f : 0f), 180f, Faction.Players);
                        t.Health.MaxHealth = s.Health.MaxHealth = 100000f;
                        t.Health.PoiseRules.CollapsePoise = 0f;
                        t.Arm.AutoParry = false;
                        t.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = s.Position };
                        fights.Add(((corridor ? "corridor, " : "doorway, ") + l.Name(), s, t, at));
                    }
            int n = fights.Count;
            var hits = new int[n];
            var lull = new float[n];
            var longest = new float[n];
            var attacks = new int[n];
            var highest = new float[n];
            var fastest = new float[n];
            for (int k = 0; k < n; k++)
            {
                int at = k;
                fights[k].T.Health.Damaged += (_, __) => hits[at]++;
            }
            yield return Run(25f, () =>
            {
                for (int k = 0; k < n; k++)
                {
                    var s = fights[k].S;
                    lull[k] = s.Brain.AttacksStarted > attacks[k] ? 0f : lull[k] + Time.deltaTime;
                    attacks[k] = s.Brain.AttacksStarted;
                    longest[k] = Mathf.Max(longest[k], lull[k]);
                    foreach (var f in new[] { s, fights[k].T })
                    {
                        highest[k] = Mathf.Max(highest[k], f.Position.y);
                        fastest[k] = Mathf.Max(fastest[k], f.Ragdoll.Pelvis.linearVelocity.magnitude);
                    }
                }
            });
            string all = "";
            for (int k = 0; k < n; k++)
                all += $"\n    {fights[k].What}: {attacks[k]} attacks, {hits[k]} blows, at most {N(longest[k], "F1")} s without an attack; pelvis up to {N(highest[k])} m, {N(fastest[k], "F1")} m/s";
            Debug.Log("[TEST] long weapons in narrow places, 25 s each:" + all);
            for (int k = 0; k < n; k++)
            {
                Assert.That(attacks[k], Is.GreaterThanOrEqualTo(4), fights[k].What + " stalls:" + all);
                Assert.That(longest[k], Is.LessThan(10f), fights[k].What + " stalls:" + all);
                Assert.That(hits[k], Is.GreaterThanOrEqualTo(1), fights[k].What + " never gets through:" + all);
                Assert.That(highest[k], Is.LessThan(1.3f), fights[k].What + " launches somebody:" + all);
                Assert.That(fastest[k], Is.LessThan(7f), fights[k].What + " launches somebody:" + all);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator LongWeapons_TakenUpInACorner_AndWalkedAlongAWall_ThrowNobody()
        {
            MakeBox("Wall", new Vector3(0f, 1.25f, 0.75f), new Vector3(16f, 2.5f, 0.5f), loose: false);
            MakeBox("Wall", new Vector3(0.75f, 1.25f, -8f), new Vector3(0.5f, 2.5f, 18f), loose: false);
            Physics.SyncTransforms();
            foreach (var l in TwoHanders)
            {
                // Nose to the corner, a sword in hand: where the long weapon appears there is a wall.
                var a = MakeCharacter("Holder", Vector3.zero, 0f, Faction.Players);
                a.Feed.Source = StandFacing(Vector3.forward * 5f);
                yield return Run(0.8f);
                a.Arm.Equip(l);
                float fastest = 0f, highest = 0f;
                void Watch()
                {
                    fastest = Mathf.Max(fastest, a.Ragdoll.Pelvis.linearVelocity.magnitude);
                    highest = Mathf.Max(highest, a.Position.y);
                }
                yield return Run(2f, Watch);
                // Out backwards along the wall, swinging as it goes.
                var from = a.Position;
                a.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position + new Vector3(0.5f, 0f, 4f), Move = new Vector2(0f, -1f), Attack = true };
                yield return Run(4f, Watch);
                float walked = Flat(from, a.Position);
                Debug.Log($"[TEST] {l.Name()} in a corner: the pelvis at most {N(fastest)} m/s and {N(highest)} m high; backwards along the wall, swinging, {N(walked)} m in 4 s");
                Assert.That(highest, Is.LessThan(1.15f), l.Name());
                Assert.That(fastest, Is.LessThan(4.5f), l.Name());
                Assert.That(walked, Is.GreaterThan(4f), l.Name() + " holds its wielder fast");
                Assert.IsFalse(a.Ragdoll.IsLimp, l.Name());

                // And if it does get through a wall some other way: not for long.
                a.Feed.Source = StandFacing(a.Position + Vector3.right * 5f);
                yield return Run(1.5f);
                a.Arm.Sword.Body.rotation = Quaternion.LookRotation(Vector3.right, Vector3.up);
                a.Arm.Sword.Body.angularVelocity = Vector3.zero;
                yield return new WaitForFixedUpdate();
                Assert.That(a.Arm.Sword.Body.position.x + Weapons.Of(l.Weapon()).Length, Is.GreaterThan(1.1f), l.Name() + " would not go through the wall: this shows nothing");
                yield return Run(1.5f, Watch);
                Assert.That(a.Arm.Sword.TipPosition.x, Is.LessThan(0.7f), l.Name() + " stays in the wall");
                Assert.IsFalse(a.Arm.InAWall, l.Name() + " has not become solid again");
                from = a.Position;
                a.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position + Vector3.right * 4f, Move = new Vector2(-1f, 0f) };
                yield return Run(1.5f, Watch);
                Assert.That(Flat(from, a.Position), Is.GreaterThan(1.5f), l.Name() + " is held by the wall");
                Assert.That(highest, Is.LessThan(1.15f), l.Name());
                Assert.That(fastest, Is.LessThan(4.5f), l.Name());
                Object.Destroy(a.Go);
                yield return null;
            }
        }

        // ------------------------------------------------------------------ in a skeleton's hands

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Arms_ASkeletonUsesEachFromItsOwnDistance_AndForWhatItIsGoodAt()
        {
            var kinds = new[] { Loadout.Dagger, Loadout.Axe, Loadout.Sword, Loadout.Greatsword, Loadout.Spear, Loadout.Halberd };
            const int each = 4; // of every weapon, side by side: one alone swings a dozen times, too few to tell a share by
            var struck = new float[kinds.Length];
            var swings = new Dictionary<SwingKind, int>[kinds.Length];
            var pairs = new List<(Fighter S, Fighter T)>();
            for (int i = 0; i < kinds.Length; i++) swings[i] = new Dictionary<SwingKind, int>();
            for (int n = 0; n < kinds.Length * each; n++)
            {
                var at = new Vector3(40f * (n / each), 0f, 40f * (n % each));
                MakeBox("Floor of its own", at + new Vector3(0f, -0.25f, 0f), new Vector3(38f, 0.5f, 38f), loose: false);
                Physics.SyncTransforms();
                var s = MakeEnemy(EnemyKind.Skeleton, at + new Vector3(0f, 0f, -4f), 0f, 3 + n % each, kinds[n / each]);
                var t = MakeCharacter("Target", at, 180f, Faction.Players);
                t.Health.MaxHealth = s.Health.MaxHealth = 100000f;
                t.Health.PoiseRules.CollapsePoise = 0f;
                t.Arm.AutoParry = false;
                t.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = s.Position };
                pairs.Add((s, t));
            }
            var count = new int[kinds.Length];
            var seen = new int[pairs.Count];
            yield return Run(40f, () =>
            {
                for (int n = 0; n < pairs.Count; n++)
                {
                    var arm = pairs[n].S.Arm;
                    if (arm.Swing.Count == seen[n] || !arm.IsSwinging) continue;
                    seen[n] = arm.Swing.Count;
                    int i = n / each;
                    count[i]++;
                    struck[i] += Flat(pairs[n].S.Position, pairs[n].T.Position);
                    swings[i].TryGetValue(arm.Swing.Kind, out int k);
                    swings[i][arm.Swing.Kind] = k + 1;
                }
            });
            string all = "";
            for (int i = 0; i < kinds.Length; i++)
            {
                Assert.That(count[i], Is.GreaterThan(6 * each), kinds[i].Name() + " hardly strikes");
                struck[i] /= count[i];
                all += $"\n    {kinds[i].Name()}: {count[i]} swings from {N(struck[i])} m on average ({string.Join(", ", swings[i].Select(p => $"{p.Key} {p.Value}"))})";
            }
            Debug.Log("[TEST] a skeleton's distance with each weapon:" + all);
            float From(Loadout l) => struck[System.Array.IndexOf(kinds, l)];
            float Share(Loadout l, SwingKind k) { int i = System.Array.IndexOf(kinds, l); swings[i].TryGetValue(k, out int n); return (float)n / count[i]; }
            Assert.That(From(Loadout.Dagger), Is.LessThan(From(Loadout.Sword) - 0.15f), all);
            Assert.That(From(Loadout.Axe), Is.LessThan(From(Loadout.Sword) + 0.05f), all);
            Assert.That(From(Loadout.Greatsword), Is.GreaterThan(From(Loadout.Sword) + 0.1f), all);
            Assert.That(From(Loadout.Spear), Is.GreaterThan(From(Loadout.Greatsword) + 0.15f), all);
            Assert.That(From(Loadout.Halberd), Is.GreaterThan(From(Loadout.Greatsword) + 0.15f), all);
            Assert.That(Share(Loadout.Spear, SwingKind.Thrust), Is.GreaterThan(0.45f), all);
            Assert.That(Share(Loadout.Halberd, SwingKind.Heavy), Is.GreaterThan(0.2f), all);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(300000)]
        public IEnumerator Arms_ASpearThrustFromFarOff_IsStillParried()
        {
            int swings = 0, answered = 0;
            foreach (float distance in new[] { 2.3f, 2.45f, 2.6f })
            {
                var a = MakeHolding(Loadout.Spear, "Attacker", Vector3.zero, 0f, Faction.Undead);
                var d = MakeCharacter("Defender", new Vector3(0f, 0f, distance), 180f, Faction.Players);
                d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
                yield return Run(0.8f);
                a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Thrust);
                yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 4f);
                swings++;
                if (d.Arm.Parries > 0) answered++;
                Object.Destroy(a.Go);
                Object.Destroy(d.Go);
                yield return null;
            }
            Assert.AreEqual(swings, answered, "a thrust from beyond a sword's reach is not answered");
        }
    }
}
