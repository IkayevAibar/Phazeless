using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Blunt, cutting and piercing damage, what resists them, and the mace's force, through a guard too.</summary>
    public partial class SkeletonPlayModeTests
    {
        static float Sum(DamageSplit s) => s.Blunt + s.Cutting + s.Piercing;

        static HitInfo OfType(DamageType type, float damage) => new HitInfo
        {
            Part = BodyPartId.Chest, Damage = damage,
            Blunt = type == DamageType.Blunt ? damage : 0f, Cutting = type == DamageType.Cutting ? damage : 0f, Piercing = type == DamageType.Piercing ? damage : 0f,
        };

        static readonly DamageType[] AllTypes = { DamageType.Blunt, DamageType.Cutting, DamageType.Piercing };

        [Test]
        public void Types_EverySplitAddsUp_AndEachWeaponIsWhatItShouldBe()
        {
            WeaponStats sword = CombatSettings.Active.Sword, mace = CombatSettings.Active.Mace;
            foreach (var w in new[] { sword, mace })
                foreach (SwingKind kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy, SwingKind.Thrust })
                    Assert.AreEqual(1f, Sum(w.SplitFor(kind)), 1e-5f, kind.ToString());
            foreach (SwingKind kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy })
            {
                Assert.That(sword.SplitFor(kind).Cutting, Is.GreaterThanOrEqualTo(0.75f), "a sword cuts");
                Assert.That(sword.SplitFor(kind).Blunt, Is.InRange(0.05f, 0.25f));
                Assert.That(mace.SplitFor(kind).Blunt, Is.GreaterThanOrEqualTo(0.9f), "a mace crushes");
            }
            Assert.That(sword.SplitFor(SwingKind.Thrust).Piercing, Is.GreaterThanOrEqualTo(0.9f), "a thrust pierces");
            Assert.AreEqual(0f, sword.SplitFor(SwingKind.Thrust).Cutting);
            Assert.AreEqual(DamageType.None, new HitInfo { Damage = 10f }.Type);
            foreach (var type in AllTypes) Assert.AreEqual(type, OfType(type, 5f).Type);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Types_RealSwings_DoWhatTheirKindSays_AndDrainThePoolOfTheirType()
        {
            foreach (var (with, kind, type) in new[]
            {
                (Loadout.Sword, SwingKind.Backhand, DamageType.Cutting), (Loadout.Sword, SwingKind.Heavy, DamageType.Cutting),
                (Loadout.Sword, SwingKind.Thrust, DamageType.Piercing), (Loadout.Mace, SwingKind.Backhand, DamageType.Blunt), (Loadout.Mace, SwingKind.Heavy, DamageType.Blunt),
            })
            {
                string what = $"{with.Name()} {kind}";
                int hits = 0;
                foreach (float aside in new[] { -0.1f, 0f, 0.1f })
                {
                    var a = MakeHolding(with, "Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Players);
                    var d = MakeCharacter("Target", new Vector3(0f, 0f, 1.25f), 180f, Faction.Undead, false);
                    d.Health.MaxHealth = 1000f;
                    yield return Run(0.7f);
                    d.Health.Damaged += (hit, final) =>
                    {
                        hits++;
                        Assert.AreEqual(type, hit.Type, what);
                        Assert.AreEqual(hit.Damage, hit.Blunt + hit.Cutting + hit.Piercing, 1e-3f, what);
                        if (type == DamageType.Blunt) Assert.That(d.Health.Daze, Is.LessThan(d.Health.Wounds), what);
                        else Assert.That(d.Health.Wounds, Is.LessThan(d.Health.Daze), what);
                    };
                    a.Feed.Source = OneSwing(a, () => d.Position, kind);
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 4f);
                    Object.Destroy(a.Go);
                    Object.Destroy(d.Go);
                    yield return null;
                }
                Assert.That(hits, Is.GreaterThan(0), what + " never landed, the test shows nothing");
            }
        }

        // ------------------------------------------------------------------ resistance

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Types_Resistance_IsTheCharactersOwn_BonesBreakButAreHardToPierce_APlayerTakesAllAlike()
        {
            foreach (var type in AllTypes)
            {
                var player = MakeCharacter("Player", Vector3.zero, 0f, Faction.Players, false);
                var go = new GameObject("Bones");
                go.transform.position = new Vector3(4f, 0f, 0f);
                _created.Add(go);
                var brain = SkeletonBuilder.Build(go, 1, 100f);
                brain.enabled = false;
                var bones = go.GetComponent<Health>();
                yield return null;
                var takes = CombatSettings.Active.SkeletonTakes;
                float factor = type == DamageType.Blunt ? takes.Blunt : type == DamageType.Cutting ? takes.Cutting : takes.Piercing;
                var hit = OfType(type, 20f);
                Assert.AreEqual(20f, player.Health.ApplyHit(in hit), 1e-3f, $"player, {type}");
                Assert.AreEqual(20f * factor, bones.ApplyHit(in hit), 1e-3f, $"skeleton, {type}");
                if (type == DamageType.Blunt) Assert.That(bones.Poise, Is.LessThan(player.Health.Poise - 0.02f), "weak to it: shaken more as well");
                else Assert.That(bones.Poise, Is.GreaterThan(player.Health.Poise + 0.01f), "resists it: shaken less as well");

                // Control: its own copy, and without it the same as anybody.
                bones.Revive();
                bones.Takes = new DamageResistance();
                Assert.AreEqual(20f, bones.ApplyHit(in hit), 1e-3f);
                bones.Revive();
                var unsaid = new HitInfo { Part = BodyPartId.Chest, Damage = 20f };
                bones.Takes = takes.Clone();
                Assert.AreEqual(20f, bones.ApplyHit(in unsaid), 1e-3f, "a hit that says no type is not resisted");
                Object.Destroy(player.Go);
                Object.Destroy(go);
                yield return null;
            }
            var t = CombatSettings.Active.SkeletonTakes;
            Assert.That(t.Blunt, Is.GreaterThan(1f));
            Assert.That(t.Cutting, Is.InRange(t.Piercing + 0.1f, 0.95f));
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Types_Control_FreeAim_KnowsNeitherTypesNorResistanceNorForceThroughAGuard()
        {
            var go = new GameObject("Bones");
            _created.Add(go);
            SkeletonBuilder.Build(go, 1, 100f).enabled = false;
            var bones = go.GetComponent<Health>();
            yield return Run(0.4f);
            foreach (var type in AllTypes)
            {
                bones.Revive();
                var hit = OfType(type, 12f);
                Assert.AreEqual(12f, bones.ApplyHit(in hit), 1e-3f, type.ToString());
                Assert.AreEqual(88f, bones.Current, 1e-3f);
            }
            bones.Revive();
            yield return Run(1.5f);
            var from = bones.Ragdoll.Pelvis.position;
            bones.TakeThroughGuard(Vector3.forward * 2f, 0.5f);
            yield return Run(0.5f);
            Assert.AreEqual(1f, bones.Poise);
            Assert.That(Flat(bones.Ragdoll.Pelvis.position, from), Is.LessThan(0.05f));
        }

        // ------------------------------------------------------------------ force through a guard

        struct OnGuard
        {
            public int Swings, Stopped, Broken;
            public float Moved, Guard, Poise, Rebound;
            public override string ToString() => $"{Stopped} of {Swings} stopped: {N(Moved)} m back, guard -{N(Guard)}, poise -{N(Poise)}, guard broken {Broken}, attacker thrown back {N(Rebound)} s";
        }

        /// <summary>Swings at somebody whose guard is up: what those it stopped did all the same, on average.</summary>
        IEnumerator AtAGuard(Loadout with, Loadout defending, SwingKind kind, System.Action<OnGuard> result)
        {
            var r = new OnGuard();
            foreach (float distance in new[] { 1.2f, 1.3f, 1.4f })
                foreach (float aside in new[] { -0.1f, 0.1f })
                {
                    var a = MakeHolding(with, "Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Undead);
                    var d = MakeHolding(defending, "Defender", new Vector3(0f, 0f, distance), 180f, Faction.Players);
                    d.Health.MaxHealth = 1000f;
                    d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = d.Position + Vector3.back * 3f };
                    yield return Run(0.8f);
                    int hits = 0, stops = 0;
                    float guard = 1f, poise = 1f, rebound = 0f, moved = 0f;
                    bool broken = false;
                    Vector3 from = d.Position;
                    a.Arm.Sword.Hit += (h, t, f) => hits++;
                    a.Arm.Sword.Rebounded += (o, v, seconds) => { if (stops++ == 0) rebound = seconds; };
                    a.Feed.Source = OneSwing(a, () => d.Position, kind);
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 4f, () =>
                    {
                        if (stops == 0) from = d.Position;
                        guard = Mathf.Min(guard, d.Arm.GuardStability);
                        poise = Mathf.Min(poise, d.Health.Poise);
                        broken |= d.Arm.GuardBroken;
                    });
                    yield return RunUntil(() => false, 0.5f, () => moved = Mathf.Max(moved, d.Position.z - from.z));
                    r.Swings++;
                    if (stops > 0 && hits == 0)
                    {
                        r.Stopped++;
                        r.Moved += moved;
                        r.Guard += 1f - guard;
                        r.Poise += 1f - poise;
                        r.Rebound += rebound;
                        if (broken) r.Broken++;
                        Assert.AreEqual(1000f, d.Health.Wounds, "a blow on the guard cut");
                        Assert.AreEqual(1000f, d.Health.Daze, "a blow on the guard hurt");
                        Assert.AreEqual(0, d.Health.PoiseCollapses, "a blow on the guard knocked down");
                    }
                    Object.Destroy(a.Go);
                    Object.Destroy(d.Go);
                    yield return null;
                }
            if (r.Stopped > 0) { r.Moved /= r.Stopped; r.Guard /= r.Stopped; r.Poise /= r.Stopped; r.Rebound /= r.Stopped; }
            Debug.Log($"[TEST] types, {with.Name()} {kind} at a raised {(defending.HasShield() ? "shield" : "sword")}: {r}");
            result(r);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Types_AMaceOnARaisedGuard_ShovesShakesAndTiresIt_ASwordIsJustStopped()
        {
            foreach (var defending in new[] { Loadout.SwordShield, Loadout.Sword })
                foreach (var kind in new[] { SwingKind.Backhand, SwingKind.Heavy })
                {
                    OnGuard sword = default, mace = default;
                    yield return AtAGuard(Loadout.Sword, defending, kind, r => sword = r);
                    yield return AtAGuard(Loadout.Mace, defending, kind, r => mace = r);
                    string what = $"{kind} on a {defending.Name()}: sword {sword}; mace {mace}";
                    Assert.That(sword.Stopped, Is.GreaterThanOrEqualTo(2), what);
                    Assert.That(mace.Stopped, Is.GreaterThanOrEqualTo(2), what);
                    Assert.That(mace.Moved, Is.GreaterThan(sword.Moved + 0.12f), what);
                    Assert.That(mace.Guard, Is.GreaterThan(1.5f * sword.Guard), what);
                    Assert.That(mace.Poise, Is.GreaterThan(0.1f), what);
                    Assert.AreEqual(0f, sword.Poise, 1e-4f, what);
                    Assert.That(mace.Rebound, Is.LessThan(sword.Rebound), what);
                    if (kind == SwingKind.Heavy) Assert.That(mace.Broken, Is.GreaterThan(sword.Broken), what);
                }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Types_AMaceBlowOnABody_ShovesAllOfIt_ACutOfTheSameDamageDoesNot()
        {
            var moved = new Dictionary<DamageType, float>();
            foreach (var type in AllTypes)
            {
                var attacker = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead, false);
                var d = MakeCharacter("Target", new Vector3(0f, 0f, 1.4f), 180f, Faction.Players, false);
                d.Health.PoiseRules.CollapsePoise = 0f;
                yield return Run(0.8f);
                var from = d.Position;
                var hit = OfType(type, 20f);
                hit.Attacker = attacker.Go;
                hit.Velocity = new Vector3(10f, 0f, 2f); // a swing from the side: it drives away from the attacker all the same
                d.Health.ApplyHit(in hit);
                float far = 0f;
                yield return RunUntil(() => false, 0.8f, () => far = Mathf.Max(far, d.Position.z - from.z));
                moved[type] = far;
                Object.Destroy(attacker.Go);
                Object.Destroy(d.Go);
                yield return null;
            }
            string what = $"blunt {N(moved[DamageType.Blunt])}, cutting {N(moved[DamageType.Cutting])}, piercing {N(moved[DamageType.Piercing])} m";
            Debug.Log("[TEST] types, 20 damage drives a body back: " + what);
            Assert.That(moved[DamageType.Blunt], Is.GreaterThan(0.15f), what);
            Assert.That(moved[DamageType.Cutting], Is.LessThan(0.05f), what);
            Assert.That(moved[DamageType.Piercing], Is.LessThan(0.05f), what);
        }
    }
}
