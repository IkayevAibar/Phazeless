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
    /// <summary>The dagger, and the ghoul that comes with it: how it differs from a skeleton, each time against one in the same place.</summary>
    public partial class SkeletonPlayModeTests
    {
        Fighter MakeEnemy(EnemyKind kind, Vector3 position, float yaw, int seed = 1, Loadout? holds = null)
        {
            var go = new GameObject(kind.ToString());
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            _created.Add(go);
            var brain = SkeletonBuilder.Build(go, seed, loadout: holds ?? Enemies.LoadoutFor(kind, seed), kind: kind);
            var f = new Fighter { Go = go, Brain = brain, Ragdoll = go.GetComponent<ActiveRagdoll>(), Health = go.GetComponent<Health>(), Arm = go.GetComponent<SwordArmController>() };
            Assert.IsTrue(f.Arm.EnsureInitialized());
            return f;
        }

        // ------------------------------------------------------------------ the dagger

        [Test]
        public void Dagger_ItsNumbers_AgainstTheSwords()
        {
            var settings = CombatSettings.Active;
            WeaponStats sword = settings.Sword, dagger = settings.Dagger;
            WeaponSpec swordIs = Weapons.Of(ItemKind.Sword), daggerIs = Weapons.Of(ItemKind.Dagger);
            foreach (SwingKind kind in new[] { SwingKind.Forehand, SwingKind.Heavy, SwingKind.Thrust }) Assert.AreEqual(1f, Sum(dagger.SplitFor(kind)), 1e-5f);
            Assert.That(daggerIs.Length, Is.LessThan(0.5f * swordIs.Length), "short reach");
            float swordCut = StepUntilDone(new CommittedSwing(settings.Swings, sword)), daggerCut = StepUntilDone(new CommittedSwing(settings.Swings, dagger));
            Assert.That(daggerCut, Is.LessThan(0.7f * swordCut), "fast");
            Assert.That(new CommittedSwing(settings.Swings, dagger).Cooldown, Is.LessThan(new CommittedSwing(settings.Swings, sword).Cooldown));
            Assert.That(dagger.DamageFactor, Is.LessThan(0.75f * sword.DamageFactor), "light blows");
            Assert.That(dagger.StrengthOf(SwingKind.Thrust), Is.GreaterThan(1.2f), "the thrust is what it is good at");
            Assert.AreEqual(1f, sword.StrengthOf(SwingKind.Thrust));
            Assert.That(dagger.Thrust.Piercing, Is.GreaterThan(0.9f));
            Assert.That(dagger.GuardWear, Is.GreaterThan(1.5f), "a weak guard");
            Assert.That(dagger.GuardShove, Is.LessThan(sword.GuardShove + 1e-6f), "little shove");
            Assert.That(dagger.GuardDamage, Is.LessThan(sword.GuardDamage));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Dagger_RealSwings_AreShortAndLight_AndItsThrustIsItsBest()
        {
            var damage = new Dictionary<(Loadout, SwingKind), float>();
            var reached = new Dictionary<Loadout, float>();
            foreach (var with in new[] { Loadout.Sword, Loadout.Dagger })
            {
                foreach (var kind in new[] { SwingKind.Backhand, SwingKind.Thrust })
                {
                    float sum = 0f;
                    int hits = 0, n = 0;
                    foreach (float off in new[] { -0.1f, 0f, 0.1f })
                    {
                        var a = MakeHolding(with, "Attacker", new Vector3(0f, 0f, 0f), 0f, Faction.Players);
                        var d = MakeCharacter("Target", new Vector3(off, 0f, with == Loadout.Dagger ? 0.95f : 1.25f), 180f, Faction.Undead, false);
                        d.Health.MaxHealth = 1000f;
                        yield return Run(0.7f);
                        d.Health.Damaged += (hit, final) => { hits++; sum += hit.Damage; Assert.AreEqual(kind == SwingKind.Thrust ? DamageType.Piercing : DamageType.Cutting, hit.Type); };
                        a.Feed.Source = OneSwing(a, () => d.Position, kind);
                        yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 4f);
                        n++;
                        Object.Destroy(a.Go);
                        Object.Destroy(d.Go);
                        yield return null;
                    }
                    Assert.That(hits, Is.GreaterThanOrEqualTo(2), $"{with.Name()} {kind} hardly lands: this shows nothing");
                    damage[(with, kind)] = sum / hits;
                }
                // How far off does it still reach?
                reached[with] = 0f;
                for (float distance = 1f; distance < 2.1f; distance += 0.15f)
                {
                    var a = MakeHolding(with, "Attacker", Vector3.zero, 0f, Faction.Players);
                    var d = MakeCharacter("Target", new Vector3(0f, 0f, distance), 180f, Faction.Undead, false);
                    d.Health.MaxHealth = 1000f;
                    yield return Run(0.7f);
                    bool hit = false;
                    d.Health.Damaged += (_, __) => hit = true;
                    a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Thrust);
                    yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 4f);
                    if (hit) reached[with] = distance;
                    Object.Destroy(a.Go);
                    Object.Destroy(d.Go);
                    yield return null;
                }
            }
            string what = "";
            foreach (var pair in damage) what += $" {pair.Key.Item1.Name()} {pair.Key.Item2} {N(pair.Value, "F1")};";
            what += $" a thrust reaches {N(reached[Loadout.Sword])} m with the sword, {N(reached[Loadout.Dagger])} m with the dagger";
            Debug.Log("[TEST] dagger, damage of a blow that lands:" + what);
            Assert.That(damage[(Loadout.Dagger, SwingKind.Backhand)], Is.LessThan(0.8f * damage[(Loadout.Sword, SwingKind.Backhand)]), what);
            Assert.That(damage[(Loadout.Dagger, SwingKind.Thrust)], Is.GreaterThan(1.3f * damage[(Loadout.Dagger, SwingKind.Backhand)]), what);
            Assert.That(reached[Loadout.Dagger], Is.LessThan(reached[Loadout.Sword] - 0.25f), what);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Dagger_ParryingWithIt_WearsTheGuardOutFaster_AndItsBlowsHardlyTouchAGuard()
        {
            OnGuard bySword = default, byDagger = default, ofDagger = default;
            yield return AtAGuard(Loadout.Sword, Loadout.Sword, SwingKind.Backhand, r => bySword = r);
            yield return AtAGuard(Loadout.Sword, Loadout.Dagger, SwingKind.Backhand, r => byDagger = r);
            yield return AtAGuard(Loadout.Dagger, Loadout.Sword, SwingKind.Backhand, r => ofDagger = r);
            string what = $"a sword's backhand on a sword: {bySword}; on a dagger: {byDagger}; a dagger's on a sword: {ofDagger}";
            Assert.That(bySword.Stopped, Is.GreaterThanOrEqualTo(2), what);
            Assert.That(byDagger.Stopped, Is.GreaterThanOrEqualTo(1), what);
            Assert.That(byDagger.Guard, Is.GreaterThan(1.4f * bySword.Guard), what);
            Assert.That(byDagger.Stopped, Is.LessThanOrEqualTo(bySword.Stopped), what);
            if (ofDagger.Stopped > 0)
            {
                Assert.That(ofDagger.Guard, Is.LessThan(bySword.Guard), what);
                Assert.That(ofDagger.Moved, Is.LessThan(0.15f), what);
            }
        }

        // ------------------------------------------------------------------ the ghoul

        [Test]
        public void Enemies_AreData_EachWithItsNameBodyAndNumbers()
        {
            var names = new HashSet<string>();
            foreach (EnemyKind kind in System.Enum.GetValues(typeof(EnemyKind)))
            {
                var e = Enemies.Of(kind);
                Assert.AreEqual(kind, e.Kind, "no entry for " + kind);
                Assert.IsTrue(names.Add(e.Name), e.Name);
                Assert.IsTrue(Enemies.TryParse(e.Name, out var back));
                Assert.AreEqual(kind, back);
                Assert.That(e.Holds, Is.Not.Empty);
                foreach (var l in e.Holds) CollectionAssert.Contains(Loadouts.All, l);
                Assert.IsNotNull(e.Takes(CombatSettings.Active));
                Assert.IsNotNull(e.Tuning(CombatSettings.Active));
            }
            Assert.IsFalse(Enemies.TryParse("dragon", out _));
            var ghoul = Enemies.Of(EnemyKind.Ghoul);
            var flesh = ghoul.Takes(CombatSettings.Active);
            var bones = CombatSettings.Active.SkeletonTakes;
            Assert.That(ghoul.MaxHealth, Is.LessThan(0.7f * SkeletonBuilder.DefaultMaxHealth));
            Assert.That(flesh.Piercing, Is.GreaterThan(flesh.Cutting), "a point goes in best");
            Assert.That(flesh.Cutting, Is.GreaterThan(flesh.Blunt));
            Assert.That(flesh.Piercing, Is.GreaterThan(3f * bones.Piercing), "the thrust that is poor against bones is good here");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Ghoul_LooksLikeItself_BentAndLowAndGreen_OnTheSameBones()
        {
            var s = MakeEnemy(EnemyKind.Skeleton, Vector3.zero, 0f);
            var g = MakeEnemy(EnemyKind.Ghoul, new Vector3(3f, 0f, 0f), 0f);
            yield return Run(1.5f);
            float Head(Fighter f) => f.Ragdoll.Part(BodyPartId.Head).Body.position.y;
            float Lean(Fighter f) => Vector3.Angle(f.Ragdoll.Part(BodyPartId.Chest).Body.rotation * Vector3.up, Vector3.up);
            Color Of(Fighter f) => f.Ragdoll.Part(BodyPartId.Chest).GetComponentInChildren<Renderer>().sharedMaterial.color;
            Debug.Log($"[TEST] ghoul's look: head {N(Head(g))} m up (a skeleton's {N(Head(s))}), back bent {N(Lean(g), "F0")} degrees ({N(Lean(s), "F0")})");
            Assert.That(Head(g), Is.LessThan(Head(s) - 0.2f), "it stands as tall as a skeleton");
            Assert.That(Lean(g), Is.GreaterThan(25f));
            Assert.That(Lean(s), Is.LessThan(8f));
            Assert.That(Of(g).g - Of(g).r, Is.GreaterThan(0.03f), "not green");
            Assert.That(Vector3.Distance(new Vector3(Of(g).r, Of(g).g, Of(g).b), new Vector3(Of(s).r, Of(s).g, Of(s).b)), Is.GreaterThan(0.4f), "the colour of bone");
            Assert.AreEqual(s.Ragdoll.TotalMass - s.Arm.Sword.Body.mass, g.Ragdoll.TotalMass - g.Arm.Sword.Body.mass, 1e-3f);
            // What it wears is to be looked at only.
            foreach (var t in g.Go.GetComponentsInChildren<Transform>())
                if (t.name == "Ornament") Assert.IsNull(t.GetComponent<Collider>());
            Assert.IsFalse(g.Ragdoll.IsLimp);
            Assert.AreEqual(1f, g.Ragdoll.Strength);
        }

        struct Manners
        {
            public float Run, Seconds, NearestMean, FurthestMean;
            public int Visits, Attacks, MostInAVisit, Parries;
            public override string ToString() => $"{Attacks} attacks in {Visits} visits (at most {MostInAVisit} in one), {Parries} parries, {N(Run, "F1")} s of {N(Seconds, "F0")} at a run";
        }

        /// <summary>What it does about somebody who stands there with a raised sword and only parries, or swings now and then.</summary>
        IEnumerator WatchManners(EnemyKind kind, int seed, bool swings, System.Action<Manners> result)
        {
            var e = MakeEnemy(kind, Vector3.zero, 0f, seed, kind == EnemyKind.Skeleton ? Loadout.Sword : (Loadout?)null);
            var t = MakeCharacter("Target", new Vector3(0f, 0f, 5f), 180f, Faction.Players);
            t.Health.MaxHealth = e.Health.MaxHealth = 100000f;
            t.Health.PoiseRules.CollapsePoise = 0f;
            float clock = 0f;
            t.Feed.Source = dt =>
            {
                clock += dt;
                return new CharacterIntent { HasAim = true, AimPoint = e.Position, Attack = swings && clock % 2.5f < 1.2f };
            };
            var m = new Manners { Seconds = 30f };
            bool near = false;
            int began = 0;
            yield return Run(m.Seconds, () =>
            {
                float d = Flat(e.Position, t.Position);
                if (e.Ragdoll.DesiredVelocity.magnitude > 3f) m.Run += Time.deltaTime;
                if (!near && d < 1.35f) { near = true; m.Visits++; began = e.Brain.AttacksStarted; }
                if (near) m.MostInAVisit = Mathf.Max(m.MostInAVisit, e.Brain.AttacksStarted - began);
                if (near && d > 2.4f) near = false; // gone, not a step back
            });
            m.Attacks = e.Brain.AttacksStarted;
            m.Parries = e.Arm.Parries;
            Object.Destroy(e.Go);
            Object.Destroy(t.Go);
            yield return null;
            result(m);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Ghoul_RunsIn_StrikesAFewTimes_AndIsGoneAgain_AndNeverParries_ASkeletonDoesNoneOfThat()
        {
            var all = new Dictionary<EnemyKind, Manners>();
            foreach (var kind in new[] { EnemyKind.Skeleton, EnemyKind.Ghoul })
            {
                var sum = new Manners();
                for (int seed = 1; seed <= 2; seed++)
                    yield return WatchManners(kind, seed, swings: true, r =>
                    {
                        sum.Seconds += r.Seconds; sum.Run += r.Run; sum.Visits += r.Visits; sum.Attacks += r.Attacks; sum.Parries += r.Parries;
                        sum.MostInAVisit = Mathf.Max(sum.MostInAVisit, r.MostInAVisit);
                    });
                all[kind] = sum;
            }
            Manners s = all[EnemyKind.Skeleton], g = all[EnemyKind.Ghoul];
            string what = $"skeleton: {s}; ghoul: {g}";
            Debug.Log("[TEST] manners, " + what);
            Assert.AreEqual(0, g.Parries, what);
            Assert.That(s.Parries, Is.GreaterThan(3), what);
            Assert.That(g.Visits, Is.GreaterThanOrEqualTo(6), "it does not come and go: " + what);
            Assert.That(g.Visits, Is.GreaterThan(2 * s.Visits), what);
            Assert.That(g.MostInAVisit, Is.InRange(2, 8), "no bursts: " + what);
            Assert.That(g.Attacks, Is.GreaterThanOrEqualTo(g.Visits), what);
            Assert.That(g.Run, Is.GreaterThan(0.08f * g.Seconds), what);
            Assert.That(s.Run, Is.LessThan(0.02f * s.Seconds), what);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Ghoul_OneGoodBlow_ThrowsItDownOrNearlyKillsIt_ASkeletonStands()
        {
            foreach (var kind in new[] { SwingKind.Thrust, SwingKind.Forehand })
            {
                var left = new Dictionary<EnemyKind, float>();
                var poise = new Dictionary<EnemyKind, float>();
                foreach (var who in new[] { EnemyKind.Skeleton, EnemyKind.Ghoul })
                {
                    var e = MakeEnemy(who, Vector3.zero, 0f);
                    yield return Run(0.3f);
                    // What a sword does where it is at its best.
                    var hit = OfType(kind == SwingKind.Thrust ? DamageType.Piercing : DamageType.Cutting, 20f);
                    e.Health.ApplyHit(in hit);
                    left[who] = e.Health.Current / e.Health.MaxHealth;
                    poise[who] = e.Health.Poise;
                    Object.Destroy(e.Go);
                    yield return null;
                }
                Debug.Log($"[TEST] 20 points of a {kind}: a skeleton keeps {N(100f * left[EnemyKind.Skeleton], "F0")}% of its health and {N(100f * poise[EnemyKind.Skeleton], "F0")}% of its poise, a ghoul {N(100f * left[EnemyKind.Ghoul], "F0")}% and {N(100f * poise[EnemyKind.Ghoul], "F0")}%");
                Assert.That(left[EnemyKind.Ghoul], Is.LessThan(0.35f));
                Assert.That(left[EnemyKind.Skeleton], Is.GreaterThan(0.6f));
                Assert.That(poise[EnemyKind.Ghoul], Is.LessThan(0.6f), "a blow does not shake it");
                Assert.That(poise[EnemyKind.Ghoul], Is.LessThan(poise[EnemyKind.Skeleton] - 0.15f));
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Ghoul_WhoeverWaitsAndTimesABlow_BeatsItEasily()
        {
            // Stands there parrying, and swings when it comes: no steps, nothing clever. The same against a skeleton, to compare.
            var won = new Dictionary<EnemyKind, int> { [EnemyKind.Skeleton] = 0, [EnemyKind.Ghoul] = 0 };
            var lost = new Dictionary<EnemyKind, float> { [EnemyKind.Skeleton] = 0f, [EnemyKind.Ghoul] = 0f };
            var blows = new Dictionary<EnemyKind, int> { [EnemyKind.Skeleton] = 0, [EnemyKind.Ghoul] = 0 };
            const int fights = 8;
            foreach (var kind in new[] { EnemyKind.Skeleton, EnemyKind.Ghoul })
                for (int seed = 1; seed <= fights; seed++)
                {
                    var g = MakeEnemy(kind, Vector3.zero, 0f, seed, kind == EnemyKind.Skeleton ? Loadout.Sword : (Loadout?)null);
                    var p = MakeCharacter("Player", new Vector3(0f, 0f, 5f), 180f, Faction.Players);
                    g.Health.Damaged += (_, __) => blows[kind]++;
                    float held = 0f, before = 9f, closing = 0f;
                    p.Feed.Source = dt =>
                    {
                        var intent = new CharacterIntent { HasAim = true, AimPoint = g.Position };
                        float d = Flat(g.Position, p.Position);
                        closing = Mathf.Lerp(closing, (before - d) / Mathf.Max(dt, 1e-3f), 0.3f);
                        before = d;
                        // A cut takes a third of a second to come round: it is begun while the ghoul is still running.
                        bool opening = held > 0f || ((d < 1.5f || (d < 2.6f && closing > 1.5f)) && p.Arm.Parrying == SwingKind.None && p.Arm.Swing.LockLeft <= 0f);
                        held = opening && held < 0.75f ? held + dt : 0f;
                        intent.Attack = held > 0f;
                        return intent;
                    };
                    yield return RunUntil(() => g.Health.IsDead || p.Health.IsDead, 60f);
                    if (g.Health.IsDead) won[kind]++;
                    lost[kind] += (p.Health.MaxHealth - p.Health.Current) / fights;
                    Object.Destroy(g.Go);
                    Object.Destroy(p.Go);
                    yield return null;
                }
            string Of(EnemyKind k) => $"{won[k]} of {fights} won for {N(lost[k], "F0")} health each, {N((float)blows[k] / fights, "F1")} blows needed";
            string what = $"ghoul: {Of(EnemyKind.Ghoul)}; skeleton: {Of(EnemyKind.Skeleton)}";
            Debug.Log("[TEST] somebody who waits and times a blow, against a " + what);
            Assert.AreEqual(fights, won[EnemyKind.Ghoul], what);
            Assert.That(blows[EnemyKind.Ghoul], Is.LessThan(2.5f * fights), what);
            Assert.That(lost[EnemyKind.Ghoul], Is.LessThan(40f), what);
        }
    }
}
