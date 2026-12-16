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
    /// <summary>The mace, the shield, and taking them in hand. Every rule with its counterpart: the sword, or the parry turned off.</summary>
    public partial class SkeletonPlayModeTests
    {
        static readonly Loadout[] AllLoadouts = { Loadout.Sword, Loadout.SwordShield, Loadout.Mace, Loadout.MaceShield, Loadout.Dagger, Loadout.DaggerShield,
            Loadout.Spear, Loadout.Greatsword, Loadout.Halberd, Loadout.Axe, Loadout.AxeShield };

        Fighter MakeHolding(Loadout loadout, string name, Vector3 position, float yaw, Faction faction)
        {
            var f = MakeCharacter(name, position, yaw, faction);
            f.Arm.Equip(loadout);
            return f;
        }

        // ------------------------------------------------------------------ without a body

        [Test]
        public void Loadout_NamesTheCommandLineAndSeeds()
        {
            foreach (var l in AllLoadouts)
            {
                Assert.IsTrue(Loadouts.TryParse(l.Name(), out var back));
                Assert.AreEqual(l, back);
                Assert.IsTrue(Loadouts.TryParseCommandLine(new[] { "game", "-phazelessLoadout", l.Name() }, out back, out string problem), l.Name());
                Assert.AreEqual(l, back);
                Assert.IsNull(problem);
            }
            Assert.IsFalse(Loadouts.TryParseCommandLine(new[] { "game" }, out var none, out string nothing));
            Assert.AreEqual(Loadout.Sword, none);
            Assert.IsNull(nothing);
            Assert.IsFalse(Loadouts.TryParseCommandLine(new[] { "game", "-phazelessLoadout", "trident" }, out _, out string wrong));
            StringAssert.Contains("trident", wrong);
            CollectionAssert.AreEquivalent(Loadouts.All, AllLoadouts);
            for (int b = 0; b < 256; b++) Assert.AreEqual(System.Array.IndexOf(Loadouts.All, (Loadout)b) >= 0, Loadouts.IsKnown((byte)b), b.ToString());
            Assert.IsFalse(Loadouts.IsKnown((byte)(2 * (int)ItemKind.Halberd + 1)));

            // The same seed gives the same; neighbouring seeds give every one as often as it is in the list.
            var of = Enemies.Of(EnemyKind.Skeleton).Holds;
            var counts = new int[of.Length];
            for (int seed = 0; seed < 4000; seed++)
            {
                Assert.AreEqual(Loadouts.FromSeed(seed, of), Loadouts.FromSeed(seed, of));
                counts[System.Array.IndexOf(of, Loadouts.FromSeed(seed, of))]++;
            }
            for (int i = 0; i < of.Length; i++)
            {
                if (System.Array.IndexOf(of, of[i]) != i) continue; // counted where it stands first
                float often = 4000f * of.Count(l => l == of[i]) / of.Length;
                Assert.That(counts[i], Is.InRange(0.85f * often, 1.15f * often), of[i].Name() + ": " + string.Join(", ", counts));
            }
        }

        [Test]
        public void Mace_ItsNumbers_AgainstTheSwords()
        {
            var settings = CombatSettings.Active;
            WeaponStats sword = settings.Sword, mace = settings.Mace;
            var rules = settings.Swings;

            // Slower, and slower to recover.
            var withSword = new CommittedSwing(rules, sword);
            var withMace = new CommittedSwing(rules, mace);
            float swordCut = StepUntilDone(withSword), maceCut = StepUntilDone(withMace);
            Assert.That(maceCut, Is.GreaterThan(1.2f * swordCut));
            Assert.That(withMace.Cooldown, Is.GreaterThan(1.3f * withSword.Cooldown));

            // All in the head: the same anywhere on it, little on the haft. The sword's curve has neither.
            Assert.AreEqual(1f, mace.PositionFactor(0.8f, false, 0.75f));
            Assert.AreEqual(1f, mace.PositionFactor(1f, false, 0.75f));
            Assert.That(mace.PositionFactor(0.7f, false, 0.75f), Is.LessThan(0.3f));
            Assert.That(mace.PositionFactor(0.1f, false, 0.75f), Is.EqualTo(mace.PositionFactor(0.7f, false, 0.75f)));
            Assert.AreEqual(1f, sword.PositionFactor(0.7f, false, 0.75f));
            Assert.That(sword.PositionFactor(1f, false, 0.75f), Is.LessThan(0.3f));

            // Nothing to thrust with: the press makes a cut.
            Assert.AreEqual(SwingKind.Forehand, withMace.Choose(thrust: true, heavy: false, cursorAngle: 0f));
            Assert.AreEqual(SwingKind.Backhand, withMace.Choose(thrust: true, heavy: false, cursorAngle: 40f));
            Assert.AreEqual(SwingKind.Heavy, withMace.Choose(thrust: true, heavy: true, cursorAngle: 0f));
            Assert.AreEqual(SwingKind.Thrust, withSword.Choose(thrust: true, heavy: false, cursorAngle: 0f));
        }

        static float StepUntilDone(CommittedSwing swing)
        {
            var press = Ask(true);
            swing.Step(in press, 1f, Dt);
            return StepUntil(swing, press, () => !swing.IsSwinging);
        }

        // ------------------------------------------------------------------ the mace

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Mace_TheSameBlow_IsBlunt_ShakesMoreAndPushes_AndHasNoFlatSide()
        {
            var sword = MakeHolding(Loadout.Sword, "Sword", Vector3.zero, 0f, Faction.Players);
            var mace = MakeHolding(Loadout.Mace, "Mace", new Vector3(5f, 0f, 0f), 0f, Faction.Players);
            yield return Run(0.4f);
            var poise = sword.Health.PoiseRules;
            float Share(Sword weapon, Vector3 direction, float fraction, out float blunt, out float penetrating)
            {
                var at = weapon.Body.position + weapon.Body.rotation * Vector3.forward * Mathf.Lerp(weapon.BladeStart, weapon.Length, fraction);
                weapon.SplitDamageFor(weapon.Body.rotation * direction * 10f, at, out blunt, out penetrating);
                return poise.LossShare(blunt, penetrating);
            }
            yield return new WaitForFixedUpdate();
            // Edge first, at 10 m/s, where each weapon is at its best.
            float swordShakes = Share(sword.Arm.Sword, Vector3.up, 0.7f, out float swordBlunt, out float swordCuts);
            float maceShakes = Share(mace.Arm.Sword, Vector3.up, 0.9f, out float maceBlunt, out float maceCuts);
            Assert.That(swordCuts, Is.GreaterThan(swordBlunt));
            Assert.That(maceBlunt, Is.GreaterThan(3f * maceCuts));
            Assert.That(maceShakes, Is.GreaterThan(1.5f * swordShakes));
            Assert.That(maceBlunt, Is.GreaterThan(poise.PushMinBlunt), "it pushes");
            Assert.That(swordBlunt, Is.LessThan(poise.PushMinBlunt), "the sword's blow at that speed does not");

            Share(sword.Arm.Sword, Vector3.right, 0.7f, out _, out float swordFlat);
            Share(mace.Arm.Sword, Vector3.right, 0.9f, out _, out float maceFlat);
            Assert.That(swordFlat, Is.LessThan(0.5f * swordCuts));
            Assert.That(maceFlat, Is.EqualTo(maceCuts).Within(1e-3f));

            Share(mace.Arm.Sword, Vector3.up, 0.5f, out float haft, out _);
            Assert.That(haft, Is.EqualTo(maceBlunt * mace.Arm.Sword.Stats.HaftFactor).Within(0.01f));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Mace_RealSwings_LandMostlyWithTheHead_AndKnockDownWhereTheSwordDoesNot()
        {
            var down = new Dictionary<Loadout, int>();
            foreach (var with in new[] { Loadout.Sword, Loadout.Mace })
            {
                int hits = 0, head = 0;
                down[with] = 0;
                foreach (var kind in new[] { SwingKind.Backhand, SwingKind.Heavy })
                    foreach (float distance in new[] { 1.15f, 1.25f, 1.35f })
                        foreach (float aside in new[] { -0.1f, 0.1f })
                        {
                            var a = MakeHolding(with, "Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Players);
                            var d = MakeCharacter("Target", new Vector3(0f, 0f, distance), 180f, Faction.Undead, false);
                            d.Health.MaxHealth = 10000f;
                            yield return Run(0.7f);
                            a.Arm.Sword.Hit += (hit, target, final) =>
                            {
                                hits++;
                                if (a.Arm.Sword.BladeFraction(hit.Point) >= CombatSettings.Active.Mace.HeadStart) head++;
                            };
                            a.Feed.Source = OneSwing(a, () => d.Position, kind);
                            yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 4f);
                            down[with] += d.Health.PoiseCollapses;
                            Object.Destroy(a.Go);
                            Object.Destroy(d.Go);
                            yield return null;
                        }
                Debug.Log($"[TEST] loadouts, 12 swings with {with.Name()}: {hits} hit, {head} of them with the last quarter, {down[with]} knocked down");
                Assert.That(hits, Is.GreaterThanOrEqualTo(6), with.Name());
                if (with == Loadout.Mace) Assert.That(head, Is.GreaterThanOrEqualTo(hits * 2 / 3));
            }
            Assert.That(down[Loadout.Mace], Is.GreaterThan(down[Loadout.Sword]));
        }

        // ------------------------------------------------------------------ the shield

        /// <summary>Swings of one kind at a defender: how many met its shield or weapon, and how many hit it.</summary>
        IEnumerator SwingsAt(Loadout holding, SwingKind kind, bool parry, float turnedAway, System.Action<int, int, int, float> result)
        {
            int swings = 0, stopped = 0, through = 0;
            float guardTaken = 0f;
            foreach (float speed in new[] { 1f, 0.75f })
                foreach (float distance in new[] { 1.3f, 1.5f })
                    foreach (float aside in new[] { -0.1f, 0.1f })
                    {
                        var a = MakeCharacter("Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Undead);
                        var d = MakeHolding(holding, "Defender", new Vector3(0f, 0f, distance), 180f + turnedAway, Faction.Players);
                        d.Health.MaxHealth = 10000f;
                        d.Arm.AutoParry = parry;
                        a.Arm.SwingSpeed = speed;
                        var looks = Quaternion.Euler(0f, 180f + turnedAway, 0f) * Vector3.forward * 3f;
                        d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = d.Position + looks };
                        yield return Run(0.8f);
                        int hits = 0, rebounds = 0;
                        a.Arm.Sword.Hit += (h, t, final) => hits++;
                        a.Arm.Sword.Rebounded += (o, v, s) =>
                        {
                            rebounds++;
                            guardTaken += 1f - d.Arm.GuardStability;
                            Assert.AreSame(d.Arm.Sword, o);
                        };
                        a.Feed.Source = OneSwing(a, () => d.Position, kind);
                        yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
                        swings++;
                        if (hits > 0) through++;
                        else if (rebounds > 0)
                        {
                            stopped++;
                            Assert.AreEqual(10000f, d.Health.Current, "a blow on the shield hurt");
                        }
                        Object.Destroy(a.Go);
                        Object.Destroy(d.Go);
                        yield return null;
                    }
            result(swings, stopped, through, stopped > 0 ? guardTaken / stopped : 0f);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Shield_RaisedByTheParry_StopsEveryKind_AndCostsTheGuardLess_LoweredItStopsNothing()
        {
            foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy, SwingKind.Thrust })
            {
                int n = 0, stopped = 0, open = 0, openStopped = 0;
                float onShield = 0f, onSword = 0f;
                yield return SwingsAt(Loadout.SwordShield, kind, true, 0f, (a, b, c, g) => (n, stopped, onShield) = (a, b, g));
                yield return SwingsAt(Loadout.SwordShield, kind, false, 0f, (a, b, c, g) => (openStopped, open) = (b, c));
                yield return SwingsAt(Loadout.Sword, kind, true, 0f, (a, b, c, g) => onSword = g);
                string what = $"{kind}: of {n} the raised shield stopped {stopped} at {N(onShield)} of the guard each (a sword: {N(onSword)}); with the parry off {openStopped} were stopped, {open} hit";
                Debug.Log("[TEST] loadouts, shield: " + what);
                Assert.That(stopped, Is.GreaterThanOrEqualTo(n * 3 / 4), what); // over a finer grid it is 94 to 100 %
                Assert.That(openStopped, Is.LessThanOrEqualTo(n / 3), "a shield nobody raises is in the way: " + what);
                Assert.That(open, Is.GreaterThanOrEqualTo(n / 2), "the swings do not land at all, the test shows nothing: " + what);
                Assert.That(onShield, Is.GreaterThan(0f), what);
                Assert.That(onShield, Is.LessThan(onSword), what);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Shield_IsNoWall_ABlowFromTheSwordSideGetsPastIt()
        {
            // Turned so that its right side, the one without the shield, is towards the attacker.
            foreach (var kind in new[] { SwingKind.Backhand, SwingKind.Thrust })
            {
                int n = 0, through = 0;
                yield return SwingsAt(Loadout.SwordShield, kind, true, kind == SwingKind.Backhand ? -60f : 60f, (a, b, c, g) => (n, through) = (a, c));
                string what = $"{kind}, the defender turned 60 degrees: {through} of {n} got through";
                Debug.Log("[TEST] loadouts, shield: " + what);
                Assert.That(through, Is.GreaterThanOrEqualTo(n / 2), what);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Shield_WithTheGuardBroken_StaysDown()
        {
            var d = MakeHolding(Loadout.SwordShield, "Defender", new Vector3(0f, 0f, 1.45f), 180f, Faction.Players);
            var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead);
            d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
            yield return Run(0.7f);
            d.Arm.AbsorbBlow(1000f, onShield: true);
            Assert.IsTrue(d.Arm.GuardBroken);
            a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Forehand);
            yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f, () => Assert.AreEqual(SwingKind.None, d.Arm.Parrying));
            Assert.AreEqual(0, d.Arm.Parries);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Shield_CostsTurningAndSwingSpeed()
        {
            var plain = MakeHolding(Loadout.Sword, "Plain", Vector3.zero, 0f, Faction.Players);
            var shield = MakeHolding(Loadout.SwordShield, "Shield", new Vector3(6f, 0f, 0f), 0f, Faction.Players);
            yield return Run(0.6f);
            Assert.That(shield.Arm.TurnRate, Is.EqualTo(plain.Arm.TurnRate * shield.Arm.ShieldRules.TurnFactor).Within(0.01f));
            Assert.That(shield.Arm.TurnRate, Is.LessThan(plain.Arm.TurnRate));
            Assert.That(shield.Ragdoll.TotalMass, Is.EqualTo(plain.Ragdoll.TotalMass + shield.Arm.ShieldRules.Mass).Within(0.01f));
            var took = new Dictionary<Fighter, float>();
            foreach (var f in new[] { plain, shield })
            {
                var who = f;
                who.Feed.Source = OneSwing(who, () => who.Position + Vector3.forward * 4f, SwingKind.Forehand);
                took[who] = 0f;
            }
            yield return RunUntil(() => plain.Arm.Swing.Count == 1 && shield.Arm.Swing.Count == 1 && !plain.Arm.IsSwinging && !shield.Arm.IsSwinging, 4f, () =>
            {
                foreach (var f in new[] { plain, shield })
                    if (f.Arm.IsSwinging) took[f] += Time.deltaTime;
            });
            Assert.That(took[shield], Is.GreaterThan(took[plain] + 0.03f));
        }

        // ------------------------------------------------------------------ taking them in hand

        static void AssertHolds(Fighter f, Loadout loadout)
        {
            Assert.AreEqual(loadout, f.Arm.Loadout);
            Assert.AreEqual(loadout.HasShield(), f.Arm.Shield != null, "shield");
            Assert.AreEqual(Weapons.Of(loadout.Weapon()).Head.HasValue, f.Arm.Sword.Head != null, "a head");
            Assert.AreEqual(Weapons.Of(loadout.Weapon()).Length, f.Arm.Sword.Length, "another weapon");
            Assert.AreSame(f.Arm, f.Arm.Sword.Arm);
            Assert.AreEqual(1, f.Go.GetComponentsInChildren<Sword>().Length, "weapons in hand");
            Assert.AreEqual(loadout.HasShield() ? 1 : 0, f.Go.GetComponentsInChildren<Shield>().Length, "shields on the arm");
            // Nothing it carries touches anything of its own.
            var own = f.Go.GetComponentsInChildren<Collider>();
            foreach (var x in f.Arm.Sword.GetComponentsInChildren<Collider>())
                foreach (var y in own)
                    if (y.attachedRigidbody != x.attachedRigidbody) Assert.IsTrue(Physics.GetIgnoreCollision(x, y), $"{loadout.Name()}: its weapon can catch on its own {y.name}");
            if (f.Arm.Shield == null) return;
            foreach (var y in own)
                if (y != f.Arm.Shield.Board) Assert.IsTrue(Physics.GetIgnoreCollision(f.Arm.Shield.Board, y), $"{loadout.Name()}: its shield can catch on its own {y.name}");
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Loadout_ChangedOnTheSpot_FromAnyToAny_LeavesTheBodyAsItWas()
        {
            var f = MakeCharacter("Changer", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.6f);
            float bare = f.Ragdoll.TotalMass - f.Arm.Sword.Body.mass;
            float armSpring = f.Ragdoll.Part(BodyPartId.UpperArmL).BaseSpring;
            f.Health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 20f, Cutting = 20f, Point = f.Position });
            float health = f.Health.Current;
            yield return Run(1.5f);
            int told = 0;
            f.Arm.Rearmed += () => told++;
            int changes = 0;
            foreach (var from in AllLoadouts)
                foreach (var to in AllLoadouts)
                {
                    if (from == to) continue;
                    foreach (var next in new[] { from, to })
                    {
                        if (f.Arm.Loadout == next) continue;
                        f.Arm.Want(next);
                        yield return Run(0.1f);
                        AssertHolds(f, next);
                        changes++;
                        Assert.IsFalse(f.Arm.Sword.CanDamage);
                        float carried = f.Arm.Sword.Body.mass + (next.HasShield() ? f.Arm.ShieldRules.Mass : 0f);
                        Assert.That(f.Ragdoll.TotalMass, Is.EqualTo(bare + carried).Within(0.01f), "weight with " + next.Name());
                    }
                }
            Assert.AreEqual(changes, told);
            yield return Run(1f);
            Assert.AreEqual(health, f.Health.Current, "health");
            Assert.That(f.Position.y, Is.InRange(0.85f, 1.1f), "it does not stand");
            f.Arm.Want(Loadout.Sword);
            yield return Run(0.5f);
            Assert.AreEqual(armSpring, f.Ragdoll.Part(BodyPartId.UpperArmL).BaseSpring, "the left arm is the gait's again");
            AssertNoErrors("loadouts");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Loadout_IsNotChangedInTheMiddleOfASwing_AndNoAttackFollowsAtOnce()
        {
            var f = MakeCharacter("Changer", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.6f);
            f.Feed.Source = _ => new CharacterIntent { Attack = true, HasAim = true, AimPoint = Vector3.forward * 4f };
            yield return RunUntil(() => f.Arm.IsSwinging && f.Arm.Swing.Progress > 0.3f, 2f);
            f.Arm.Want(Loadout.Mace);
            yield return RunUntil(() => !f.Arm.IsSwinging, 2f, () =>
            {
                if (f.Arm.IsSwinging) Assert.AreEqual(Loadout.Sword, f.Arm.Loadout);
            });
            yield return RunUntil(() => f.Arm.Loadout == Loadout.Mace, 1f);
            AssertHolds(f, Loadout.Mace);
            double at = Time.timeAsDouble;
            int swings = f.Arm.Swing.Count;
            yield return RunUntil(() => f.Arm.Swing.Count > swings, 3f);
            Assert.That(Time.timeAsDouble - at, Is.InRange(f.Arm.SwingRules.SwapLockSeconds - 0.05f, f.Arm.SwingRules.SwapLockSeconds + 0.3f), "the first attack with the new weapon");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Loadout_InTheFreeAimMode_IsAlwaysTheSword()
        {
            foreach (var l in AllLoadouts)
            {
                var f = MakeHolding(l, l.Name(), new Vector3(3f * (int)l, 0f, 0f), 0f, Faction.Players);
                f.Arm.Want(l);
                yield return Run(0.3f);
                AssertHolds(f, Loadout.Sword);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Loadout_KeysOneToFour_ChooseIt_AndTheChoiceStays()
        {
            var f = MakeCharacter("Player", Vector3.zero, 0f, Faction.Players);
            Object.Destroy(f.Feed);
            var player = f.Go.AddComponent<PlayerController>();
            var before = Loadouts.Choice;
            try
            {
                yield return Run(0.6f);
                foreach (var l in new[] { Loadout.MaceShield, Loadout.Sword, Loadout.SwordShield, Loadout.Mace })
                {
                    player.TakeLoadout((int)l + 1);
                    player.TakeLoadout(0); // no key
                    Assert.AreEqual(l, Loadouts.Choice);
                    yield return Run(0.2f);
                    AssertHolds(f, l);
                }
                // Somebody else applies this player's intent (a network client): only the choice changes here.
                player.ApplyLocally = false;
                player.TakeLoadout(1);
                yield return Run(0.2f);
                Assert.AreEqual(Loadout.Sword, Loadouts.Choice);
                AssertHolds(f, Loadout.Mace);
            }
            finally
            {
                Loadouts.Choice = before;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Loadout_KnockedDownWithAShield_GetsUp_AndParriesWithItAgain()
        {
            foreach (var l in new[] { Loadout.SwordShield, Loadout.MaceShield })
            {
                var d = MakeHolding(l, l.Name(), new Vector3(0f, 0f, 1.45f), 180f, Faction.Players);
                d.Health.MaxHealth = 10000f;
                yield return Run(0.5f);
                d.Ragdoll.SetLimp(true, 1.5f);
                d.Ragdoll.ApplyImpact(BodyPartId.Chest, new Vector3(0f, 0.2f, 1f) * 5f);
                yield return Run(1f);
                Assert.IsTrue(d.Ragdoll.IsLimp);
                yield return RunUntil(() => !d.Ragdoll.IsLimp && d.Position.y > 0.9f && d.Ragdoll.Strength > 0.95f, 8f);
                yield return Run(1.5f);
                Assert.That(d.Position.y, Is.GreaterThan(0.85f), $"{l.Name()}: it does not stand again");
                AssertHolds(d, l);

                var ahead = d.Ragdoll.Pelvis.rotation * Vector3.forward;
                ahead.y = 0f;
                var at = d.Position + ahead.normalized * 1.45f;
                var a = MakeCharacter("Attacker", new Vector3(at.x, 0f, at.z), Quaternion.LookRotation(-ahead).eulerAngles.y, Faction.Undead);
                d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
                yield return Run(0.8f);
                int hits = 0, rebounds = 0;
                a.Arm.Sword.Hit += (h, t, final) => hits++;
                a.Arm.Sword.Rebounded += (o, v, s) => rebounds++;
                a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Forehand);
                yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
                Assert.AreEqual((1, 0), (rebounds, hits), $"{l.Name()}: the shield is not up again");
                Object.Destroy(a.Go);
                Object.Destroy(d.Go);
                yield return null;
            }
        }
    }
}
