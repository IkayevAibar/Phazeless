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
    /// <summary>
    /// The Committed combat mode's swings, parry and turning, and the skeleton's use of them.
    /// First the rules alone (CommittedSwing has no body), then real arms and blades driven by
    /// intents, as a player's are.
    /// </summary>
    public partial class SkeletonPlayModeTests
    {
        // ------------------------------------------------------------------ the rules alone

        static CommittedSwing NewSwing(out SwingTuning rules, out WeaponStats weapon)
        {
            rules = new SwingTuning();
            weapon = new WeaponStats();
            return new CommittedSwing(rules, weapon);
        }

        static SwingRequest Ask(bool attack, bool thrust = false, bool heavy = false, float angle = 0f, float poise = 1f) =>
            new SwingRequest { Attack = attack, Thrust = thrust, Heavy = heavy, CursorAngle = angle, CanBegin = true, Poise = poise, AttackPoise = 0.8f };

        /// <summary>Steps with the same request until the condition holds; returns the seconds it took (at most 5).</summary>
        static float StepUntil(CommittedSwing swing, SwingRequest request, System.Func<bool> done)
        {
            float t = 0f;
            while (!done() && t < 5f)
            {
                swing.Step(in request, 1f, Dt);
                t += Dt;
            }
            Assert.That(t, Is.LessThan(5f), "never happened");
            return t;
        }

        [Test]
        public void Committed_Swing_TheCursorsSideThrustAndDoubleClickChooseIt()
        {
            var s = NewSwing(out var rules, out _);
            Assert.AreEqual(SwingKind.Forehand, s.Choose(false, false, 0f));
            Assert.AreEqual(SwingKind.Forehand, s.Choose(false, false, rules.SideAngle - 1f));
            Assert.AreEqual(SwingKind.Backhand, s.Choose(false, false, rules.SideAngle + 1f));
            Assert.AreEqual(SwingKind.Forehand, s.Choose(false, false, -90f));
            Assert.AreEqual(SwingKind.Thrust, s.Choose(true, false, 90f));
            Assert.AreEqual(SwingKind.Heavy, s.Choose(true, true, 90f));
        }

        [Test]
        public void Committed_Swing_IsLiveOnlyInItsWindow_AndThenCostsAPause_LongerForASlowWeapon()
        {
            float lastPause = 0f;
            foreach (float recovery in new[] { 0.5f, 2f })
            {
                foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Thrust, SwingKind.Heavy })
                {
                    var s = NewSwing(out var rules, out var weapon);
                    weapon.RecoveryFactor = recovery;
                    var ask = Ask(true, kind == SwingKind.Thrust, kind == SwingKind.Heavy);
                    Assert.AreEqual(SwingEvent.Began, s.Step(in ask, 1f, Dt));
                    Assert.AreEqual(kind, s.Kind);
                    float liveFrom = -1f, liveTo = -1f, seconds = 0f;
                    while (s.Count == 1 && s.IsSwinging)
                    {
                        if (s.IsLive)
                        {
                            if (liveFrom < 0f) liveFrom = s.Progress;
                            liveTo = s.Progress;
                        }
                        Assert.AreEqual(s.Progress >= rules.SteerUntil, s.SteeringLocked);
                        s.Step(in ask, 1f, Dt);
                        seconds += Dt;
                    }
                    float from = kind == SwingKind.Thrust ? 0.4f : kind == SwingKind.Heavy ? 0.5f : 0.3f;
                    Assert.That(liveFrom, Is.InRange(from, from + 0.05f), $"{kind}");
                    Assert.That(liveTo, Is.InRange(0.75f, 0.8f), $"{kind}");
                    Assert.That(seconds, Is.InRange(0.5f, 1.6f), $"{kind}");
                    // The button is still held: the next swing waits for the pause.
                    float pause = StepUntil(s, ask, () => s.IsSwinging);
                    Assert.That(pause, Is.EqualTo(0.3f + 0.3f * recovery).Within(2.5f * Dt));
                    if (kind == SwingKind.Heavy)
                    {
                        Assert.AreEqual(SwingKind.Forehand, s.Kind, "one heavy swing per double-click, however long the button is held");
                        Assert.That(pause, Is.GreaterThan(lastPause));
                        lastPause = pause;
                    }
                }
            }
        }

        [Test]
        public void Committed_Swing_LetGoEarly_IsCalledOff_AndLocksForLonger_TheFurtherItWas_LetGoLate_ItFinishes()
        {
            float before = 0f;
            foreach (float at in new[] { 0.05f, 0.35f, 0.65f })
            {
                var s = NewSwing(out _, out var weapon);
                StepUntil(s, Ask(true), () => s.Progress >= at);
                var letGo = Ask(false);
                Assert.AreEqual(SwingEvent.Feinted, s.Step(in letGo, 1f, Dt), $"at {at}");
                Assert.IsFalse(s.IsLive);
                float locked = StepUntil(s, Ask(true), () => s.IsSwinging);
                float least = 0.1f + 0.1f * weapon.RecoveryFactor;
                Assert.That(locked, Is.InRange(least - Dt, 3f * least + 3f * Dt));
                Assert.That(locked, Is.GreaterThan(before));
                before = locked;
            }
            var late = NewSwing(out var rules, out _);
            StepUntil(late, Ask(true), () => late.Progress >= rules.FeintUntil);
            var lateLetGo = Ask(false);
            var ended = SwingEvent.None;
            for (int i = 0; i < 60 && ended == SwingEvent.None; i++) ended = late.Step(in lateLetGo, 1f, Dt);
            Assert.AreEqual(SwingEvent.Finished, ended);
            Assert.AreEqual(late.Cooldown, late.LockLeft, 1e-4f);
        }

        [Test]
        public void Committed_DoubleClick_WithinTheWindow_TurnsTheFirstSwingIntoAHeavyOne_OutsideItDoesNot()
        {
            foreach (double gap in new[] { 0.2, 0.4 })
            {
                var click = new DoubleClick();
                var s = NewSwing(out var rules, out _);
                bool heavyBegan = false;
                for (double t = 0; t < gap + 0.5; t += Dt)
                {
                    bool held = t < 0.1 || t >= gap;
                    bool heavy = click.Step(held, t, rules.DoubleClickSeconds);
                    var ask = Ask(held, false, heavy);
                    if (s.Step(in ask, 1f, Dt) == SwingEvent.Began && s.Kind == SwingKind.Heavy) heavyBegan = true;
                }
                Assert.AreEqual(gap < 0.3, heavyBegan, $"clicks {gap} s apart");
            }
        }

        [Test]
        public void Committed_Swing_ALossOfPoise_BreaksItOff_ASmallOneOnlySlowsIt()
        {
            var s = NewSwing(out _, out _);
            StepUntil(s, Ask(true), () => s.Progress >= 0.4f);
            float steady = StepUntil(s, Ask(true), () => s.Progress >= 0.6f);
            var t = NewSwing(out _, out _);
            StepUntil(t, Ask(true), () => t.Progress >= 0.4f);
            float shaken = StepUntil(t, Ask(true, poise: 0.85f), () => t.Progress >= 0.6f);
            Assert.That(shaken, Is.GreaterThan(1.2f * steady));
            var hit = Ask(true, poise: 0.7f);
            Assert.AreEqual(SwingEvent.Broken, t.Step(in hit, 1f, Dt));
            Assert.IsFalse(t.IsSwinging);
            for (int i = 0; i < 120; i++) t.Step(in hit, 1f, Dt);
            Assert.AreEqual(1, t.Count, "none begins while the poise is below the gate");
        }

        // ------------------------------------------------------------------ with a body

        /// <summary>The intent of a player who makes this swing at a point, with the cursor put aside at the press for a backhand.</summary>
        static CharacterIntent SwingAt(Fighter who, Vector3 at, SwingKind kind)
        {
            var i = new CharacterIntent { HasAim = true, AimPoint = at, Attack = true, Thrust = kind == SwingKind.Thrust, Heavy = kind == SwingKind.Heavy };
            if (kind == SwingKind.Backhand && !who.Arm.IsSwinging)
                i.AimPoint = who.Position + who.Ragdoll.Pelvis.rotation * Quaternion.Euler(0f, 30f, 0f) * Vector3.forward * 2f;
            return i;
        }

        /// <summary>Exactly one swing of this kind at a point, then nothing but looking there.</summary>
        static System.Func<float, CharacterIntent> OneSwing(Fighter who, System.Func<Vector3> at, SwingKind kind)
        {
            int before = who.Arm.Swing.Count;
            return _ => who.Arm.Swing.Count == before || (who.Arm.Swing.Count == before + 1 && who.Arm.IsSwinging)
                ? SwingAt(who, at(), kind)
                : new CharacterIntent { HasAim = true, AimPoint = at() };
        }

        static float TipAzimuth(Fighter who)
        {
            var tip = Quaternion.Inverse(who.Ragdoll.Heading) * (who.Arm.Sword.TipPosition - who.Position);
            return Mathf.Atan2(tip.x, tip.z) * Mathf.Rad2Deg;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Cuts_CrossTheFront_AForehandFromTheRight_ABackhandFromTheLeft_FasterThanAThreatNeeds()
        {
            foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy, SwingKind.Thrust })
            {
                var a = MakeCharacter($"{kind}", Vector3.zero, 0f, Faction.Players);
                yield return Run(0.6f);
                a.Feed.Source = OneSwing(a, () => new Vector3(0f, 0f, 5f), kind);
                float first = float.NaN, last = float.NaN, top = 0f, highest = 0f, reach = 0f;
                yield return RunUntil(() => a.Arm.Swing.Count == 1 && !a.Arm.IsSwinging, 3f, () =>
                {
                    if (a.Arm.IsSwinging) Assert.AreEqual(kind, a.Arm.Swing.Kind);
                    Assert.IsTrue(!a.Arm.Sword.CanDamage || a.Arm.Swing.IsLive, "live outside the window");
                    if (!a.Arm.Sword.CanDamage) return;
                    if (float.IsNaN(first)) first = TipAzimuth(a);
                    last = TipAzimuth(a);
                    top = Mathf.Max(top, a.Arm.Sword.TipVelocity.magnitude);
                    highest = Mathf.Max(highest, a.Arm.Sword.TipPosition.y);
                    reach = Mathf.Max(reach, Flat(a.Arm.Sword.TipPosition, a.Position));
                });
                Debug.Log($"[TEST] committed {kind}: tip from {N(first, "F0")} to {N(last, "F0")} degrees, up to {N(top, "F1")} m/s, {N(highest)} m high, {N(reach)} m out");
                if (kind == SwingKind.Forehand) { Assert.That(first, Is.GreaterThan(40f)); Assert.That(last, Is.LessThan(-30f)); }
                if (kind == SwingKind.Backhand) { Assert.That(first, Is.LessThan(-40f)); Assert.That(last, Is.GreaterThan(30f)); }
                if (kind == SwingKind.Heavy) Assert.That(highest, Is.GreaterThan(2.5f));
                Assert.That(top, kind == SwingKind.Thrust ? Is.GreaterThan(4f) : Is.GreaterThan(10f));
                Assert.That(reach, Is.GreaterThan(1.4f));
                Object.Destroy(a.Go);
                yield return null;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_TheMouseSteersASwingWithinAnArc_AndNoLongerOnceItIsUnderWay()
        {
            // The cursor jumps 40 degrees to the left (or 140): before the lock, after it, or never.
            var azimuths = new Dictionary<string, float>();
            foreach (var (name, at, jump) in new[] { ("never", 9f, 0f), ("early", 0.15f, -40f), ("late", 0.45f, -40f), ("far", 0.15f, -140f) })
            {
                var a = MakeCharacter(name, Vector3.zero, 0f, Faction.Players);
                yield return Run(0.6f);
                a.Feed.Source = OneSwing(a, () =>
                    Quaternion.Euler(0f, a.Arm.IsSwinging && a.Arm.Swing.Progress >= at ? jump : 0f, 0f) * Vector3.forward * 5f, SwingKind.Forehand);
                float sum = 0f;
                int n = 0;
                yield return RunUntil(() => a.Arm.Swing.Count == 1 && !a.Arm.IsSwinging, 3f, () =>
                {
                    // Where the arm is asked to point in the middle of the cut.
                    if (!a.Arm.IsSwinging || a.Arm.Swing.Progress < 0.5f || a.Arm.Swing.Progress > 0.6f) return;
                    sum += Mathf.Atan2(a.Arm.BladeTarget.x, a.Arm.BladeTarget.z) * Mathf.Rad2Deg;
                    n++;
                });
                azimuths[name] = sum / Mathf.Max(1, n);
                Object.Destroy(a.Go);
                yield return null;
            }
            Debug.Log($"[TEST] committed steering: the blade's target mid-cut at {N(azimuths["never"], "F0")} degrees unsteered, {N(azimuths["early"], "F0")} steered early, {N(azimuths["late"], "F0")} late, {N(azimuths["far"], "F0")} with the cursor far round");
            Assert.That(azimuths["early"] - azimuths["never"], Is.LessThan(-20f), "an early move of the cursor carries the swing along");
            Assert.That(Mathf.Abs(azimuths["late"] - azimuths["never"]), Is.LessThan(8f), "a late one does not");
            Assert.That(azimuths["far"] - azimuths["never"], Is.InRange(-100f, -20f), "and never beyond the arc (and the little the body turned)");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_MouseMovementAndTheBlockButton_DoNothingToTheArm()
        {
            var a = MakeCharacter("Committed", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.6f);
            a.Feed.Source = _ => new CharacterIntent { Block = true, HasAim = true, AimPoint = Vector3.forward * 5f, SwingDelta = Vector2.right };
            yield return Run(0.4f, () => Assert.AreEqual(SwordArmState.Guard, a.Arm.State, "there is no block key"));
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Committed_MouseMovementAndTheBlockButton_Control_FreeAim_TheyDo()
        {
            var a = MakeCharacter("Free", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.6f);
            a.Feed.Source = _ => new CharacterIntent { Block = true };
            yield return Run(0.2f);
            Assert.AreEqual(SwordArmState.Block, a.Arm.State);
            a.Feed.Source = _ => new CharacterIntent { Attack = true, SwingDelta = new Vector2(0.1f, 0f) };
            yield return Run(0.6f);
            Assert.That(a.Arm.Aim.x, Is.GreaterThan(0.9f), "the mouse carries the blade");
            Assert.IsFalse(a.Arm.IsSwinging);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_TheBodyTurnsToTheCursorAtALimitedRate_AndNotAtAllLateInASwing()
        {
            var a = MakeCharacter("Turner", Vector3.zero, 0f, Faction.Players);
            yield return Run(0.6f);
            a.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position + Vector3.right * 5f };
            yield return Run(0.2f);
            float turned = Vector3.SignedAngle(Vector3.forward, a.Ragdoll.FacingDirection, Vector3.up);
            Assert.That(turned, Is.EqualTo(0.2f * a.Arm.SwingRules.IdleTurnRate).Within(8f));
            yield return Run(0.8f);
            Assert.That(Vector3.Angle(a.Ragdoll.FacingDirection, Vector3.right), Is.LessThan(2f), "it gets there");

            a.Feed.Source = OneSwing(a, () => a.Arm.IsSwinging && a.Arm.Swing.SteeringLocked ? a.Position + Vector3.forward * 5f : a.Position + Vector3.right * 5f, SwingKind.Forehand);
            yield return RunUntil(() => a.Arm.IsSwinging && a.Arm.Swing.SteeringLocked, 2f);
            var locked = a.Ragdoll.FacingDirection;
            yield return RunUntil(() => a.Arm.Swing.Progress > 0.9f, 2f);
            Assert.That(Vector3.Angle(a.Ragdoll.FacingDirection, locked), Is.LessThan(1f), "committed");
        }

        // ------------------------------------------------------------------ parry

        struct Exchange
        {
            public int Hits, Rebounds, Parries;
            public float Damage;
        }

        /// <summary>One swing of one character at another 1.45 m away that does what <paramref name="defence"/> says.</summary>
        IEnumerator OneExchange(SwingKind kind, System.Action<Fighter, Fighter> defence, System.Action<Exchange> result, float defenderYaw = 180f)
        {
            var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead);
            var d = MakeCharacter("Defender", new Vector3(0f, 0f, 1.45f), defenderYaw, Faction.Players);
            d.Health.MaxHealth = 10000f;
            d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = d.Position + Quaternion.Euler(0f, defenderYaw, 0f) * Vector3.forward * 3f };
            defence?.Invoke(a, d);
            yield return Run(0.8f);
            var x = new Exchange();
            a.Arm.Sword.Hit += (h, t, final) => { x.Hits++; x.Damage += final; };
            a.Arm.Sword.Rebounded += (o, v, s) =>
            {
                if (x.Hits == 0) x.Rebounds++;
            };
            a.Feed.Source = OneSwing(a, () => d.Position, kind);
            yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
            x.Parries = d.Arm.Parries;
            result(x);
            Object.Destroy(a.Go);
            Object.Destroy(d.Go);
            yield return null;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Parry_WithTheButtonUp_StopsCutsAndOverheads_TurnedOffTheyLand()
        {
            foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy })
            {
                Exchange parried = default, open = default;
                yield return OneExchange(kind, null, x => parried = x);
                yield return OneExchange(kind, (a, d) => d.Arm.AutoParry = false, x => open = x);
                Debug.Log($"[TEST] committed parry of a {kind}: {parried.Rebounds} rebound(s), {parried.Hits} hit(s) for {N(parried.Damage, "F1")}; with the parry off {open.Hits} hit(s) for {N(open.Damage, "F1")}");
                Assert.AreEqual(1, parried.Parries, $"{kind}");
                Assert.AreEqual(1, parried.Rebounds, $"{kind} met the blade");
                Assert.AreEqual(0, parried.Hits, $"{kind} got through");
                Assert.AreEqual(0, open.Parries);
                Assert.That(open.Hits, Is.GreaterThanOrEqualTo(1), $"{kind} does not land even with no parry: the test shows nothing");
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Parry_NotWithAttackHeld_NotRightAfterOnesOwnAttack_NotBehindOnesBack()
        {
            Exchange x = default;
            // Held, but too shaken to swing: not attacking, and not parrying either.
            yield return OneExchange(SwingKind.Forehand, (a, d) =>
            {
                d.Health.PoiseRules.AttackPoise = 2f;
                d.Feed.Source = _ => new CharacterIntent { Attack = true, HasAim = true, AimPoint = a.Position };
            }, r => x = r);
            Assert.AreEqual(0, x.Parries, "Attack held");

            yield return OneExchange(SwingKind.Forehand, null, r => x = r, defenderYaw: 0f);
            Assert.AreEqual(0, x.Parries, "its back turned");

            // Its own swing ends just before the opponent's becomes dangerous.
            foreach (float wait in new[] { 10f, 0f })
            {
                float gate = wait;
                yield return OneExchange(SwingKind.Forehand, (a, d) =>
                {
                    d.Arm.SwingRules.ParryAfterOwnAttack = gate;
                    d.Feed.Source = _ =>
                    {
                        // A quick feint (a tap), then the button stays up.
                        bool tap = d.Arm.Swing.Count == 0 && a.Arm.IsSwinging;
                        return new CharacterIntent { Attack = tap, HasAim = true, AimPoint = a.Position };
                    };
                }, r => x = r);
                Assert.AreEqual(gate > 1f ? 0 : 1, x.Parries, $"with {gate} s to wait after one's own attack");
            }
        }

        /// <summary>
        /// Thrusts at a defender that moves and is turned as asked: how many its sword stopped and
        /// how many hit it. The rest missed.
        /// </summary>
        IEnumerator Thrusts(bool parry, Vector2 move, float turnedAway, System.Action<int, int, int> result)
        {
            int swings = 0, stopped = 0, through = 0;
            foreach (float speed in new[] { 1f, 0.75f })
                foreach (float distance in new[] { 1.45f, 1.65f })
                    foreach (float aside in new[] { -0.15f, 0f, 0.15f })
                    {
                        var a = MakeCharacter("Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Undead);
                        var d = MakeCharacter("Defender", new Vector3(0f, 0f, distance), 180f + turnedAway, Faction.Players);
                        d.Health.MaxHealth = 10000f;
                        d.Arm.AutoParry = parry;
                        a.Arm.SwingSpeed = speed;
                        var looks = Quaternion.Euler(0f, 180f + turnedAway, 0f) * Vector3.forward * 3f;
                        d.Feed.Source = _ => new CharacterIntent
                        {
                            HasAim = true, AimPoint = turnedAway == 0f ? a.Position : d.Position + looks,
                            Move = a.Arm.Swing.Count > 0 ? move : Vector2.zero,
                        };
                        yield return Run(0.7f);
                        int hits = 0, rebounds = 0;
                        a.Arm.Sword.Hit += (h, t, final) => hits++;
                        a.Arm.Sword.Rebounded += (o, v, s) => rebounds++;
                        a.Feed.Source = OneSwing(a, () => d.Position, SwingKind.Thrust);
                        yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
                        swings++;
                        if (hits > 0) through++;
                        else if (rebounds > 0) stopped++;
                        Object.Destroy(a.Go);
                        Object.Destroy(d.Go);
                        yield return null;
                    }
            result(swings, stopped, through);
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Committed_Parry_StopsMostThrusts_StandingAndSteppingAside_WithTheParryOffTheyLand()
        {
            foreach (var move in new[] { Vector2.zero, Vector2.right * 0.4f, Vector2.left * 0.4f })
            {
                int n = 0, stopped = 0, through = 0, openStopped = 0, openThrough = 0;
                yield return Thrusts(true, move, 0f, (a, b, c) => (n, stopped, through) = (a, b, c));
                yield return Thrusts(false, move, 0f, (a, b, c) => (openStopped, openThrough) = (b, c));
                string what = $"{n} thrusts, the defender moving {N(move.x, "F1")}: {stopped} stopped, {through} got through; with the parry off {openStopped} and {openThrough}";
                Debug.Log("[TEST] committed parry: " + what);
                Assert.That(stopped, Is.GreaterThanOrEqualTo(n * 2 / 3), what);
                Assert.That(openStopped, Is.LessThanOrEqualTo(n / 4), "the sword was in the way without a parry: the test shows nothing: " + what);
                if (move == Vector2.zero) Assert.That(openThrough, Is.GreaterThanOrEqualTo(n * 2 / 3), "thrusts do not land even with no parry: the test shows nothing: " + what);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Committed_Parry_OfAThrust_IsNoGuarantee_FromTheSideItGetsThrough()
        {
            foreach (float turned in new[] { -80f, 80f })
            {
                int n = 0, stopped = 0, through = 0;
                yield return Thrusts(true, Vector2.zero, turned, (a, b, c) => (n, stopped, through) = (a, b, c));
                string what = $"{n} thrusts at a defender turned {N(turned, "F0")} degrees away: {stopped} stopped, {through} got through";
                Debug.Log("[TEST] committed parry: " + what);
                Assert.That(through, Is.GreaterThanOrEqualTo(n / 2), what);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Measure_Committed_HowOftenTheParryStopsASwing()
        {
            // The parry is a real blade that has to be there in time: over distances, speeds and a little to either side.
            var lines = new List<string>();
            foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy, SwingKind.Thrust })
            {
                int swings = 0, through = 0, stopped = 0;
                foreach (float speed in new[] { 1f, 0.75f })
                    foreach (float distance in new[] { 1.25f, 1.45f, 1.65f })
                        foreach (float aside in new[] { -0.15f, 0f, 0.15f })
                        {
                            var a = MakeCharacter("Attacker", new Vector3(aside, 0f, 0f), 0f, Faction.Undead);
                            var d = MakeCharacter("Defender", new Vector3(0f, 0f, distance), 180f, Faction.Players);
                            d.Health.MaxHealth = 10000f;
                            a.Arm.SwingSpeed = speed;
                            d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
                            yield return Run(0.7f);
                            int hits = 0, rebounds = 0;
                            a.Arm.Sword.Hit += (h, t, final) => hits++;
                            a.Arm.Sword.Rebounded += (o, v, s) => rebounds++;
                            a.Feed.Source = OneSwing(a, () => d.Position, kind);
                            yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
                            swings++;
                            if (hits > 0) through++;
                            else if (rebounds > 0) stopped++;
                            Object.Destroy(a.Go);
                            Object.Destroy(d.Go);
                            yield return null;
                        }
                lines.Add($"{kind}: of {swings} swings {stopped} stopped, {through} got through, {swings - stopped - through} missed");
                Assert.That(through, Is.LessThanOrEqualTo(kind == SwingKind.Thrust ? swings / 3 : swings / 5), lines[lines.Count - 1]);
            }
            Debug.Log("[TEST] committed parry: " + string.Join("; ", lines));
        }

        /// <summary>Sits on a sword and keeps, for every physics step, the strongest contact with a body and whether the blade met a sword.</summary>
        sealed class ContactSpy : MonoBehaviour
        {
            public Sword Sword;
            public readonly Dictionary<float, (float Strongest, int Bodies, bool Clash)> Steps = new Dictionary<float, (float, int, bool)>();

            void OnCollisionEnter(Collision c) => Look(c);
            void OnCollisionStay(Collision c) => Look(c);

            void Look(Collision c)
            {
                if (!Sword.CanDamage || Sword.IsRebounding || c.impulse.magnitude < Sword.MinHitImpulse) return;
                var other = c.rigidbody != null ? c.rigidbody.GetComponent<Sword>() : null;
                Steps.TryGetValue(Time.fixedTime, out var step);
                float best = 0f;
                for (int i = 0; i < c.contactCount; i++)
                {
                    var contact = c.GetContact(i);
                    bool first = contact.thisCollider.attachedRigidbody == Sword.Body;
                    var mine = first ? contact.thisCollider : contact.otherCollider;
                    var theirs = first ? contact.otherCollider : contact.thisCollider;
                    if (mine != Sword.Blade) continue;
                    if (other != null)
                    {
                        if ((Sword.PointVelocityBeforeStep(contact.point) - other.PointVelocityBeforeStep(contact.point)).magnitude >= Sword.MinHitSpeed) step.Clash = true;
                        continue;
                    }
                    if (!Health.TryFind(theirs, out _, out var part)) continue;
                    best = Mathf.Max(best, Sword.SplitDamageFor(Sword.PointVelocityBeforeStep(contact.point) - part.PointVelocityBeforeStep(contact.point), contact.point, out _, out _));
                }
                if (best > 0f)
                {
                    step.Strongest = Mathf.Max(step.Strongest, best);
                    step.Bodies++;
                }
                Steps[Time.fixedTime] = step;
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_TheBlowThatLands_IsTheStrongestContactOfItsStep_AndNoneLandsInAStepInWhichTheBladeMetASword()
        {
            // Unity reports the contacts of a step one pair of colliders after another, in an order that
            // depends on which body was made first. It decided which bone was hit, and with it who won.
            int hits = 0, choices = 0, clashes = 0;
            foreach (bool parry in new[] { false, true })
                foreach (var kind in new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Heavy })
                    for (int i = 0; i < 8; i++)
                    {
                        bool attackerFirst = i % 2 == 0;
                        Fighter d = null;
                        Vector3 at = new Vector3((i % 4 - 1.5f) * 0.1f, 0f, 1.15f + 0.1f * (i / 2));
                        if (!attackerFirst) d = MakeCharacter("Defender", at, 180f, Faction.Players);
                        var a = MakeCharacter("Attacker", Vector3.zero, 0f, Faction.Undead);
                        if (attackerFirst) d = MakeCharacter("Defender", at, 180f, Faction.Players);
                        d.Health.MaxHealth = 10000f;
                        d.Arm.AutoParry = parry;
                        d.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = a.Position };
                        yield return Run(0.6f);
                        var spy = a.Arm.Sword.gameObject.AddComponent<ContactSpy>();
                        spy.Sword = a.Arm.Sword;
                        var landed = new List<(float At, float Damage)>();
                        a.Arm.Sword.Hit += (h, t, final) => landed.Add((Time.fixedTime, h.Damage));
                        a.Feed.Source = OneSwing(a, () => d.Position, kind);
                        yield return RunUntil(() => a.Arm.Swing.Count > 0 && !a.Arm.IsSwinging, 3f);
                        foreach (var blow in landed)
                        {
                            Assert.IsTrue(spy.Steps.TryGetValue(blow.At, out var step), $"{kind} {i}: a blow without a contact");
                            hits++;
                            if (step.Bodies > 1) choices++;
                            Assert.That(blow.Damage, Is.EqualTo(step.Strongest).Within(1e-3f), $"{kind} {i}: a weaker contact of the step landed");
                            Assert.IsFalse(step.Clash, $"{kind} {i}: a blow landed in the step in which the blade met a sword");
                        }
                        foreach (var step in spy.Steps.Values)
                            if (step.Clash) clashes++;
                        Object.Destroy(a.Go);
                        Object.Destroy(d.Go);
                        yield return null;
                    }
            Debug.Log($"[TEST] committed contacts: {hits} blows landed, {choices} of them with more than one bone in the step; {clashes} steps with a clash");
            Assert.That(hits, Is.GreaterThan(5));
            Assert.That(choices, Is.GreaterThan(0), "no step with a choice: the test shows nothing");
            Assert.That(clashes, Is.GreaterThan(5));
        }

        // ------------------------------------------------------------------ the skeleton

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Skeleton_FightsWithTheSameSwings_EveryKind_AndOnlyItsCutsHurt_ItKillsAPlayerWhoDoesNothing()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 3f), 180f, Faction.Players);
            player.Arm.AutoParry = false;
            player.Feed.Source = _ => new CharacterIntent { HasAim = true, AimPoint = skeleton.Position };
            var ledger = new Ledger(skeleton, player);
            yield return RunUntil(() => player.Health.IsDead, 60f);
            Debug.Log($"[TEST] committed skeleton against a player who does nothing: dead {player.Health.IsDead}, blows:{ledger.Describe()}");
            Assert.IsTrue(player.Health.IsDead);
            foreach (var blow in ledger.Blows) Assert.AreEqual(SkeletonPhase.Cut, blow.Phase, blow.ToString());

            var kinds = new HashSet<SwingKind>();
            player.Health.MaxHealth = 100000f;
            player.Health.Revive();
            yield return RunUntil(() => kinds.Count >= 4, 90f, () =>
            {
                if (skeleton.Arm.IsSwinging) kinds.Add(skeleton.Arm.Swing.Kind);
            });
            Assert.AreEqual(4, kinds.Count, "kinds of swings it makes: " + string.Join(", ", kinds));
            Assert.AreEqual(skeleton.Brain.AttacksStarted, skeleton.Arm.Swing.Count, "one swing for every attack of its brain");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_Skeleton_HitInItsWindUp_DoesNotMakeThatCut()
        {
            var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
            var player = MakeCharacter("Player", new Vector3(0f, 0f, 2f), 180f, Faction.Players);
            skeleton.Health.MaxHealth = 10000f;
            yield return RunUntil(() => skeleton.Brain.Phase == SkeletonPhase.WindUp && skeleton.Arm.Swing.Progress > 0.1f, 10f);
            int cuts = skeleton.Brain.CutsMade;
            Assert.AreEqual(SkeletonPhase.WindUp, skeleton.Brain.Phase);
            Hit(skeleton, 10f, 10f);
            yield return Run(0.4f, () => Assert.IsFalse(skeleton.Arm.Sword.CanDamage));
            Assert.AreEqual(cuts, skeleton.Brain.CutsMade);
            yield return RunUntil(() => skeleton.Brain.CutsMade > cuts, 6f);
            Assert.That(skeleton.Brain.CutsMade, Is.GreaterThan(cuts), "it attacks again when it is steady");
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Committed_ATargetThatStepsBackWhenTheSwordGoesUp_IsHitLessOften_ThanOneThatStands()
        {
            var hits = new int[2];
            for (int i = 0; i < 2; i++)
            {
                var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f);
                var target = MakeCharacter("Target", new Vector3(0f, 0f, 2.5f), 180f, Faction.Players, false);
                target.Health.MaxHealth = 100000f;
                bool stepsBack = i == 1;
                target.Feed.Source = _ =>
                {
                    var intent = new CharacterIntent { HasAim = true, AimPoint = skeleton.Position, Run = true };
                    var away = target.Position - skeleton.Position;
                    away.y = 0f;
                    if (stepsBack && skeleton.Arm.IsSwinging && away.magnitude < 2.2f) intent.Move = new Vector2(away.normalized.x, away.normalized.z);
                    return intent;
                };
                var ledger = new Ledger(skeleton, target);
                yield return RunUntil(() => skeleton.Brain.CutsMade >= 6, 40f);
                yield return Run(0.5f);
                Assert.That(skeleton.Brain.CutsMade, Is.GreaterThanOrEqualTo(6));
                hits[i] = ledger.Count(skeleton, target);
                Object.Destroy(skeleton.Go);
                Object.Destroy(target.Go);
                yield return null;
            }
            Debug.Log($"[TEST] committed, six swings: {hits[0]} hit a target that stands, {hits[1]} one that steps back");
            Assert.That(hits[0], Is.GreaterThanOrEqualTo(4));
            Assert.That(hits[1], Is.LessThanOrEqualTo(2));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Measure_Committed_ATargetThatHugsTheSkeleton()
        {
            // Body to body no swing has room. The FreeAim mode's tests ask for a number of hits here;
            // this one only writes down what happens, in the open and against a wall.
            var lines = new List<string>();
            foreach (bool wall in new[] { false, true })
            {
                if (wall) MakeBox("Wall", new Vector3(0f, 1.25f, -0.85f), new Vector3(24f, 2.5f, 0.5f), loose: false);
                Physics.SyncTransforms();
                var skeleton = MakeSkeleton("Skeleton", new Vector3(0f, 0f, -0.2f), 0f);
                var hugger = MakeCharacter("Hugger", new Vector3(0f, 0f, 2f), 180f, Faction.Players, false);
                hugger.Health.MaxHealth = 100000f;
                hugger.Feed.Source = WalkInto(hugger, skeleton);
                var ledger = new Ledger(skeleton, hugger);
                yield return Run(30f);
                lines.Add($"{(wall ? "against a wall" : "in the open")}: {skeleton.Brain.CutsMade} swings, {ledger.Count(skeleton, hugger)} hit for {N(ledger.Sum(skeleton, hugger), "F0")} in 30 s");
                Assert.That(skeleton.Brain.CutsMade, Is.GreaterThan(3), "it gave up attacking");
                Object.Destroy(skeleton.Go);
                Object.Destroy(hugger.Go);
                yield return null;
            }
            Debug.Log("[TEST] committed, a target that hugs the skeleton: " + string.Join("; ", lines));
        }

        // ------------------------------------------------------------------ whole fights

        /// <summary>
        /// A player who fights with some sense: keeps its distance, defends with the button up,
        /// and swings when the skeleton has just spent its attack, or when nothing has happened
        /// for a while. Through intents alone.
        /// </summary>
        static System.Func<float, CharacterIntent> Duel(Fighter who, Fighter foe, float patience = 1.5f)
        {
            var kinds = new[] { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Forehand, SwingKind.Heavy, SwingKind.Thrust };
            int next = 0, count = 0;
            float waited = 0f;
            bool attack = false;
            return dt =>
            {
                var to = foe.Position - who.Position;
                to.y = 0f;
                float d = to.magnitude;
                var dir = to / Mathf.Max(d, 1e-3f);
                var intent = new CharacterIntent { HasAim = true, AimPoint = foe.Position };
                if (d > 1.5f) intent.Move = new Vector2(dir.x, dir.z) * Mathf.Clamp((d - 1.4f) * 3f, 0.3f, 1f);
                else if (d < 1.1f) intent.Move = new Vector2(-dir.x, -dir.z) * 0.7f;
                waited += dt;
                var swing = who.Arm.Swing;
                if (!attack)
                {
                    bool opening = foe.Brain.Phase == SkeletonPhase.Recover || foe.Brain.Phase == SkeletonPhase.Down;
                    if (d < 1.65f && who.Health.PoiseAllowsAttack && !foe.Ragdoll.IsLimp && (opening || waited > patience))
                    {
                        attack = true;
                        waited = 0f;
                        count = swing.Count;
                    }
                }
                else if ((swing.Count > count && (!swing.IsSwinging || swing.Progress >= who.Arm.SwingRules.FeintUntil + 0.02f)) || (swing.Count == count && waited > 1f))
                {
                    attack = false;
                    waited = 0f;
                    next++;
                }
                if (!attack) return intent;
                var press = SwingAt(who, foe.Position, kinds[next % kinds.Length]);
                press.Move = intent.Move;
                return press;
            };
        }

        // In real time this is minutes of fighting: more than the framework's own limit of 180 s.
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(600000)]
        public IEnumerator Measure_Committed_FightsOfOnePlayerAgainstOneSkeleton()
        {
            var lines = new List<string>();
            int fought = 0, won = 0;
            foreach (string how in new[] { "stands, parry off", "stands, parries", "holds attack", "duels" })
            {
                for (int seed = 1; seed <= (how.StartsWith("stands") ? 2 : 4); seed++)
                {
                    var skeleton = MakeSkeleton("Skeleton", Vector3.zero, 0f, seed);
                    var player = MakeCharacter("Player", new Vector3(0f, 0f, 4f), 180f, Faction.Players);
                    var ledger = new Ledger(skeleton, player);
                    player.Arm.AutoParry = how != "stands, parry off";
                    player.Feed.Source = how == "duels" ? Duel(player, skeleton)
                        : how == "holds attack" ? Hunt(player, skeleton)
                        : _ => new CharacterIntent { HasAim = true, AimPoint = skeleton.Position };
                    double began = Time.timeAsDouble;
                    yield return RunUntil(() => player.Health.IsDead || skeleton.Health.IsDead, 90f);
                    lines.Add($"{how}, seed {seed}: {(skeleton.Health.IsDead ? "player wins" : player.Health.IsDead ? "player dies" : "undecided")} after {N(Time.timeAsDouble - began, "F1")} s; " +
                              $"player {N(player.Health.Wounds, "F0")}/{N(player.Health.Daze, "F0")}, skeleton {N(skeleton.Health.Wounds, "F0")}/{N(skeleton.Health.Daze, "F0")}; " +
                              $"blows on the skeleton {ledger.Count(player, skeleton)} for {N(ledger.Sum(player, skeleton), "F0")}, on the player {ledger.Count(skeleton, player)} for {N(ledger.Sum(skeleton, player), "F0")}; " +
                              $"swings {player.Arm.Swing.Count} and {skeleton.Arm.Swing.Count}, parries {player.Arm.Parries} and {skeleton.Arm.Parries}, knocked down {player.Health.PoiseCollapses} and {skeleton.Health.PoiseCollapses}");
                    if (how == "holds attack" || how == "duels")
                    {
                        fought++;
                        if (skeleton.Health.IsDead) won++;
                    }
                    else Assert.IsFalse(skeleton.Health.IsDead, lines[lines.Count - 1]);
                    Object.Destroy(player.Go);
                    Object.Destroy(skeleton.Go);
                    yield return null;
                }
            }
            Debug.Log("[TEST] committed fights:\n    " + string.Join("\n    ", lines));
            Assert.That(won, Is.GreaterThanOrEqualTo(fought / 2), "a player who fights loses to one skeleton more often than not:\n" + string.Join("\n", lines));
            AssertNoErrors("committed fights");
        }
    }
}
