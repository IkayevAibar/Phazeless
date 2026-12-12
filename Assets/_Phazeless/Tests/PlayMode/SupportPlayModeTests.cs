using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// What the body stands on and when it is supported at all (ActiveRagdoll.IsGrounded): in the
    /// air it must be a plain projectile, on a loose crate it must press on the crate, lying flat
    /// it must be able to get up without being shot up, and without a gait it must still stand.
    /// Same fixture and scene set-up as the rest of ActiveRagdollPlayModeTests.
    ///
    /// "measured" after a threshold is what real-time runs gave when the test was written (the fast
    /// mode, PHAZELESS_TEST_FAST=1, gives the same within the last digit).
    /// </summary>
    public partial class ActiveRagdollPlayModeTests
    {
        /// <summary>A character with any orientation (lying on its back: Euler(-90, 0, 0)), with or without a gait.</summary>
        Probe MakeBody(string label, Vector3 position, Quaternion rotation, bool armed, bool gait = true)
        {
            var go = new GameObject(label);
            go.transform.SetPositionAndRotation(position, rotation);
            _created.Add(go);
            go.AddComponent<ActiveRagdoll>();
            if (gait) go.AddComponent<ProceduralGait>();
            if (armed)
            {
                var sword = go.AddComponent<SwordArmController>();
                Assert.IsTrue(sword.EnsureInitialized(), "SwordArmController.EnsureInitialized returned false");
            }
            return new Probe(label, go);
        }

        static List<Rigidbody> Bodies(Probe p)
        {
            var list = new List<Rigidbody>();
            foreach (var part in p.R.Parts) list.Add(part.Body);
            if (p.Arm != null && p.Arm.Sword != null) list.Add(p.Arm.Sword.Body);
            return list;
        }

        /// <summary>Centre of mass and its velocity of a character including what it holds.</summary>
        static Vector3 MassCentre(List<Rigidbody> bodies, out Vector3 velocity)
        {
            var sum = Vector3.zero;
            velocity = Vector3.zero;
            float mass = 0f;
            foreach (var b in bodies)
            {
                sum += b.worldCenterOfMass * b.mass;
                // Momentum of the body's centre of mass (linearVelocity is exactly that).
                velocity += b.linearVelocity * b.mass;
                mass += b.mass;
            }
            velocity /= mass;
            return sum / mass;
        }

        /// <summary>Angular momentum of a character about its centre of mass, kg m^2 / s.</summary>
        static Vector3 AngularMomentum(List<Rigidbody> bodies, Vector3 com, Vector3 velocity)
        {
            var sum = Vector3.zero;
            foreach (var b in bodies)
            {
                sum += Vector3.Cross(b.worldCenterOfMass - com, (b.linearVelocity - velocity) * b.mass);
                var axes = b.rotation * b.inertiaTensorRotation;
                sum += axes * Vector3.Scale(b.inertiaTensor, Quaternion.Inverse(axes) * b.angularVelocity);
            }
            return sum;
        }

        static bool StandsUpright(ActiveRagdoll r) =>
            !r.IsLimp && r.IsGrounded && Tilt(r.Pelvis) < MaxStandTiltDeg &&
            Mathf.Abs(r.HeightAboveGround - r.StandHeight) < HeightTolerance;

        /// <summary>
        /// One body in the air: from the first step on which it is no longer supported until
        /// something touches it from below again, its centre of mass is compared with the
        /// projectile it should be (PhysX integrates v += g dt, then x += v dt) and its angular
        /// momentum about the centre of mass with what it left the ground with. Nothing but
        /// gravity acts on a body in the air, so the first must match and the second must stay
        /// (the bones' own angular damping, 0.5 / s, takes a little of it); the pelvis may still
        /// turn a few degrees against the limbs, which keep moving.
        /// </summary>
        sealed class Flight
        {
            public readonly Probe P;
            readonly List<Rigidbody> _bodies;
            public int State; // 0 before, 1 in the air, 2 touched down again
            public int Steps;
            public Vector3 Com0, Vel0, Spin0;
            public float Yaw0, MaxPathError, MaxSpeedError, MaxSpinChange, MaxYawChange, MaxSupport, MinVy = float.MaxValue;
            public float TiltAtCheck = -1f, SpinAtCheck, CheckAfter = float.MaxValue;
            public Vector3 SpinAxis = Vector3.forward;
            public float LandedAt = -1f, UprightSince = -1f, MaxVyAfterLanding = float.MinValue, MaxHeightAfterLanding = float.MinValue;
            public float FlightSeconds => Steps * Dt;
            public Vector3 VelocityAtTouchdown, PredictedAtTouchdown;

            public Flight(Probe p) { P = p; _bodies = Bodies(p); }

            /// <summary>Angular momentum may change by this much in the air: a quarter of it (damping) and a little noise.</summary>
            public float SpinAllowance => 0.25f * Spin0.magnitude + 1f;

            /// <summary>Call after every physics step; returns true on the step the flight starts.</summary>
            public bool Sample(float time)
            {
                var r = P.R;
                var com = MassCentre(_bodies, out var vel);
                bool started = false;
                if (State == 0 && !r.IsGrounded)
                {
                    State = 1;
                    Steps = 0;
                    Com0 = com;
                    Vel0 = vel;
                    Spin0 = AngularMomentum(_bodies, com, vel);
                    Yaw0 = P.Yaw;
                    started = true;
                }
                else if (State == 1)
                {
                    Steps++;
                    var g = Physics.gravity;
                    var predicted = Com0 + Vel0 * (Steps * Dt) + g * (Dt * Dt * Steps * (Steps + 1) * 0.5f);
                    var predictedVel = Vel0 + g * (Steps * Dt);
                    // A contact made during this step has already changed the motion.
                    if (r.IsGrounded || r.TimeSinceContact < 0.5f * Dt)
                    {
                        State = 2;
                        LandedAt = time;
                        VelocityAtTouchdown = vel;
                        PredictedAtTouchdown = predictedVel;
                    }
                    else
                    {
                        MaxPathError = Mathf.Max(MaxPathError, Vector3.Distance(com, predicted));
                        MaxSpeedError = Mathf.Max(MaxSpeedError, (vel - predictedVel).magnitude);
                        MaxSpinChange = Mathf.Max(MaxSpinChange, (AngularMomentum(_bodies, com, vel) - Spin0).magnitude);
                        MaxYawChange = Mathf.Max(MaxYawChange, Mathf.Abs(Mathf.DeltaAngle(Yaw0, P.Yaw)));
                        MaxSupport = Mathf.Max(MaxSupport, r.SupportShare);
                        MinVy = Mathf.Min(MinVy, vel.y);
                        if (TiltAtCheck < 0f && Steps * Dt >= CheckAfter)
                        {
                            TiltAtCheck = P.PelvisTilt;
                            SpinAtCheck = Vector3.Dot(r.Pelvis.angularVelocity, SpinAxis);
                        }
                    }
                }
                if (State == 2)
                {
                    MaxVyAfterLanding = Mathf.Max(MaxVyAfterLanding, r.Pelvis.linearVelocity.y);
                    if (time > LandedAt + 0.5f) MaxHeightAfterLanding = Mathf.Max(MaxHeightAfterLanding, r.HeightAboveGround);
                    if (StandsUpright(r)) { if (UprightSince < 0f) UprightSince = time; }
                    else UprightSince = -1f;
                }
                return started;
            }

            public string Summary() =>
                $"{P.Label}: in the air for {N(FlightSeconds)} s from velocity ({N(Vel0.x)}, {N(Vel0.y)}, {N(Vel0.z)}); " +
                $"centre of mass off the free-flight path by at most {N(MaxPathError, "F4")} m, its velocity by at most {N(MaxSpeedError, "F4")} m/s, " +
                $"angular momentum {N(Spin0.magnitude)} kg m^2/s, changed by at most {N(MaxSpinChange)}, " +
                $"pelvis yaw changed by at most {N(MaxYawChange, "F1")} deg, support force at most {N(MaxSupport)} of weight, fastest fall {N(MinVy)} m/s; " +
                $"touchdown velocity ({N(VelocityAtTouchdown.x)}, {N(VelocityAtTouchdown.y)}, {N(VelocityAtTouchdown.z)}) against " +
                $"({N(PredictedAtTouchdown.x)}, {N(PredictedAtTouchdown.y)}, {N(PredictedAtTouchdown.z)}) in free flight; " +
                $"after touchdown: max pelvis vy {N(MaxVyAfterLanding)} m/s, highest above the ground {N(MaxHeightAfterLanding, "F3")} m, " +
                $"upright since {N(UprightSince - LandedAt)} s after it; now height {N(P.R.HeightAboveGround, "F3")} tilt {N(P.PelvisTilt, "F1")}";
        }

        // ------------------------------------------------------------------ in the air

        [UnityTest]
        public IEnumerator Thrown_IsAProjectile_NotCarriedSteeredRightedOrTurned_ThenLandsAndStandsUp()
        {
            // A living body (Strength 1) thrown off the ground. From the first step on which it is not
            // supported its controller asks for full speed the other way and a facing 120 degrees off.
            // Before the support rework a body within 1.6 m of the ground was steered at up to 30 m/s^2,
            // turned to its facing in 0.4 s, righted at up to 83 rad/s^2 and braked by the height damper.
            // (Thrown up at 4 m/s and more: faster than MaxRiseSpeed + 1 m/s, so in the air at once. A
            // slower hop that keeps the pelvis within reach of the ground stays supported, by design.)
            var specs = new[]
            {
                (label: "thrown up and sideways unarmed", armed: false, velocity: new Vector3(3f, 4f, 0f), spin: Vector3.zero),
                (label: "thrown up and sideways armed", armed: true, velocity: new Vector3(3f, 4f, 0f), spin: Vector3.zero),
                // Rolling to its right: free, the pelvis is 60 - 75 degrees over after half a second.
                (label: "thrown up, tumbling unarmed", armed: false, velocity: new Vector3(0f, 4.5f, 0f), spin: new Vector3(0f, 0f, -2.5f)),
            };
            var probes = new List<Probe>();
            var flights = new List<Flight>();
            float x = -8f;
            foreach (var s in specs)
            {
                probes.Add(MakeProbe(s.label, new Vector3(x, 0f, 0f), 0f, s.armed));
                x += 8f;
            }
            yield return Run(probes, 1.5f);

            for (int i = 0; i < probes.Count; i++)
            {
                var f = new Flight(probes[i]) { CheckAfter = 0.5f };
                flights.Add(f);
                var bodies = Bodies(probes[i]);
                var com = MassCentre(bodies, out _);
                foreach (var b in bodies)
                {
                    b.linearVelocity = specs[i].velocity + Vector3.Cross(specs[i].spin, b.worldCenterOfMass - com);
                    b.angularVelocity = specs[i].spin;
                }
            }
            float time = 0f;
            yield return Run(probes, 6f, _ =>
            {
                time += Dt;
                foreach (var f in flights)
                {
                    var r = f.P.R;
                    if (f.Sample(time))
                    {
                        // In the air: ask for everything a controller can ask for.
                        var against = f.Vel0; against.y = 0f;
                        r.DesiredVelocity = against.sqrMagnitude > 0.01f ? -against.normalized * 4.5f : Vector3.left * 4.5f;
                        r.FacingDirection = Quaternion.Euler(0f, f.Yaw0 + 120f, 0f) * Vector3.forward;
                    }
                    else if (f.State == 2 && r.DesiredVelocity != Vector3.zero)
                    {
                        r.DesiredVelocity = Vector3.zero;
                    }
                }
            });

            foreach (var f in flights) Debug.Log($"[TEST] Thrown {f.Summary()}; tilt after 0.5 s in the air {N(f.TiltAtCheck, "F1")} deg, spin about the roll axis then {N(f.SpinAtCheck)} rad/s");
            for (int i = 0; i < flights.Count; i++)
            {
                var f = flights[i];
                var r = f.P.R;
                Assert.AreEqual(2, f.State, $"{f.P.Label}: never left the ground and came down again");
                // In the air from the step after the throw: nothing of the throw is braked away while the
                // pelvis is still within reach of the ground (one step of gravity is 0.16 m/s).
                Assert.That((f.Vel0 - specs[i].velocity).magnitude, Is.LessThan(0.4f), $"{f.P.Label}: the throw was braked on the ground"); // measured 0.16
                Assert.That(f.FlightSeconds, Is.GreaterThan(0.6f), $"{f.P.Label}: hardly flew");                          // measured 0.78 - 0.95
                // A projectile: nothing carries, brakes or steers it.
                Assert.That(f.MaxSupport, Is.EqualTo(0f), $"{f.P.Label}: carried in the air");
                Assert.That(f.MaxPathError, Is.LessThan(0.01f), $"{f.P.Label}: left the free-flight path");               // measured < 0.0001
                Assert.That(f.MaxSpeedError, Is.LessThan(0.05f), $"{f.P.Label}: velocity changed in the air");            // measured < 0.0001
                // Not righted and not turned: it keeps the spin it left the ground with.
                Assert.That(f.MaxSpinChange, Is.LessThan(f.SpinAllowance), $"{f.P.Label}: torque in the air (angular momentum changed)"); // measured 0.0 - 0.1 of 0, 2.1 of 33 tumbling
                // Asked to face 120 degrees off: at MaxTurnRate that would take 0.3 s. (The pelvis of the armed
                // body does turn a little: the sword arm goes on moving, and the rest turns the other way.)
                Assert.That(f.MaxYawChange, Is.LessThan(30f), $"{f.P.Label}: turned to its facing in the air");           // measured 0 - 15
                if (specs[i].spin == Vector3.zero)
                {
                    Assert.That(f.TiltAtCheck, Is.LessThan(10f), $"{f.P.Label}: tipped over in the air without a cause"); // measured 0.3 - 1.4
                }
                else
                {
                    // Still rolling half a second later (the upright spring would have stopped it within 0.3 s).
                    Assert.That(f.TiltAtCheck, Is.GreaterThan(50f), $"{f.P.Label}: righted in the air");                  // measured 72
                    Assert.That(Mathf.Abs(f.SpinAtCheck), Is.GreaterThan(1.8f), $"{f.P.Label}: its roll was damped in the air"); // measured 2.4 of 2.5
                }
                // Lands and is back on its feet.
                Assert.IsFalse(r.IsLimp, $"{f.P.Label}: limp");
                Assert.That(f.UprightSince, Is.GreaterThan(0f), $"{f.P.Label}: not standing at the end");
                Assert.That(f.UprightSince - f.LandedAt, Is.LessThan(4f), $"{f.P.Label}: took too long to stand again");  // measured 0.1 - 0.8
                Assert.That(f.MaxVyAfterLanding, Is.LessThan(3f), $"{f.P.Label}: shot up after landing");                 // measured 0.4 - 1.8
                Assert.That(f.MaxHeightAfterLanding, Is.LessThan(r.StandHeight + 0.1f), $"{f.P.Label}: bounced after landing");
            }
        }

        [UnityTest]
        public IEnumerator WalksOffALedge_FallsFree_ThenStandsOnTheFloorBelow()
        {
            // A platform 1 m high (top at y = 1, edge at z = 0). Walk off it at walk speed; from the first
            // step without support the controller asks to walk back and to face back.
            var ledge = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ledge.name = "Ledge";
            ledge.transform.position = new Vector3(0f, 0.5f, -2f);
            ledge.transform.localScale = new Vector3(12f, 1f, 4f);
            _created.Add(ledge);
            Physics.SyncTransforms();

            var probes = new List<Probe>
            {
                MakeProbe("off the ledge unarmed", new Vector3(-3f, 1f, -1.5f), 0f, false),
                MakeProbe("off the ledge armed", new Vector3(3f, 1f, -1.5f), 0f, true),
            };
            yield return Run(probes, 1f);
            var flights = new List<Flight>();
            foreach (var p in probes)
            {
                Assert.That(p.Height, Is.EqualTo(1f + p.R.StandHeight).Within(HeightTolerance), $"{p.Label}: not standing on the ledge");
                flights.Add(new Flight(p));
                p.R.DesiredVelocity = Vector3.forward * 2.2f;
            }
            float time = 0f;
            var leftAtZ = new float[probes.Count];
            var leftHeight = new float[probes.Count];
            yield return Run(probes, 7f, _ =>
            {
                time += Dt;
                for (int i = 0; i < flights.Count; i++)
                {
                    var f = flights[i];
                    var r = f.P.R;
                    if (f.Sample(time))
                    {
                        leftAtZ[i] = r.Pelvis.position.z;
                        leftHeight[i] = r.Pelvis.position.y;
                        r.DesiredVelocity = Vector3.back * 2.2f;
                        r.FacingDirection = Vector3.back;
                    }
                    else if (f.State == 2 && r.DesiredVelocity != Vector3.zero)
                    {
                        r.DesiredVelocity = Vector3.zero;
                    }
                }
            });

            for (int i = 0; i < flights.Count; i++)
                Debug.Log($"[TEST] Ledge {flights[i].Summary()}; lost support with the pelvis at z = {N(leftAtZ[i])} (edge at 0), height {N(leftHeight[i], "F3")}; " +
                          $"ended at z = {N(probes[i].R.Pelvis.position.z)}, pelvis y {N(probes[i].Height, "F3")}");
            for (int i = 0; i < flights.Count; i++)
            {
                var f = flights[i];
                var r = f.P.R;
                Assert.AreEqual(2, f.State, $"{f.P.Label}: did not walk off the ledge and land");
                // Supported as long as a foot is on the ledge, not a stride longer.
                Assert.That(leftAtZ[i], Is.GreaterThan(-0.1f), $"{f.P.Label}: lost support while still on the ledge");    // measured 0.33 - 0.36
                Assert.That(leftAtZ[i], Is.LessThan(0.7f), $"{f.P.Label}: still supported far beyond the edge");
                // Falls like a stone: not carried or braked on the way down...
                Assert.That(f.MaxSupport, Is.EqualTo(0f), $"{f.P.Label}: carried in the air");
                Assert.That(f.MaxPathError, Is.LessThan(0.01f), $"{f.P.Label}: left the free-fall path");                 // measured < 0.0001
                Assert.That(f.MaxSpeedError, Is.LessThan(0.05f), $"{f.P.Label}: velocity changed in the air");            // measured < 0.0001
                Assert.That(f.MinVy, Is.LessThan(-3.2f), $"{f.P.Label}: the fall was braked (1 m of free fall ends at 4.4 m/s)"); // measured -4.15
                // ...and not steered, righted or turned, although asked to walk and face the other way.
                Assert.That(f.VelocityAtTouchdown.z, Is.GreaterThan(f.Vel0.z - 0.3f), $"{f.P.Label}: steered in the air"); // measured: unchanged
                Assert.That(f.MaxSpinChange, Is.LessThan(f.SpinAllowance), $"{f.P.Label}: torque in the air (angular momentum changed)"); // measured 0.15 - 0.18 of 3.5 - 5.6
                // Asked to face about: at MaxTurnRate that is 110 degrees in the 0.28 s it is in the air.
                Assert.That(f.MaxYawChange, Is.LessThan(45f), $"{f.P.Label}: turned in the air");                         // measured 10 - 22
                // Lands on the floor below and stands.
                Assert.IsFalse(r.IsLimp, $"{f.P.Label}: limp");
                Assert.That(f.UprightSince, Is.GreaterThan(0f), $"{f.P.Label}: not standing at the end");
                Assert.That(f.UprightSince - f.LandedAt, Is.LessThan(4f), $"{f.P.Label}: took too long to stand again");  // measured 0.2
                Assert.That(f.P.Height, Is.EqualTo(r.StandHeight).Within(HeightTolerance), $"{f.P.Label}: not on the floor below");
                Assert.That(f.MaxVyAfterLanding, Is.LessThan(3f), $"{f.P.Label}: shot up after landing");                 // measured 0.6
                Assert.That(f.MaxHeightAfterLanding, Is.LessThan(r.StandHeight + 0.1f), $"{f.P.Label}: bounced after landing");
            }
        }

        // ------------------------------------------------------------------ standing on something loose

        [UnityTest]
        public IEnumerator StandingOnALooseCrate_PressesItDownWithItsWeight_AndFallsWhenTheCrateDoes()
        {
            // A 0.5 m crate (3.9 kg) on a thin shelf 1 m up, a character standing on the crate. What the
            // crate presses on the shelf with must be its own weight plus the character's: the support
            // force that carries the body pushes down on the crate just as hard. (Before, the crate felt
            // only what the feet rested on it, a few percent of the body's weight.) Then the shelf is
            // taken away: crate and character must fall, not hover.
            const float size = 0.5f, shelfTop = 1f;
            var probes = new List<Probe>();
            var crates = new List<Rigidbody>();
            var spies = new List<FloorLoadSpy>();
            var shelves = new List<GameObject>();
            float x = -3f;
            foreach (bool armed in new[] { false, true })
            {
                var shelf = GameObject.CreatePrimitive(PrimitiveType.Cube);
                shelf.name = "Shelf";
                shelf.transform.position = new Vector3(x, shelfTop - 0.1f, 0f);
                shelf.transform.localScale = new Vector3(2f, 0.2f, 2f);
                _created.Add(shelf);
                shelves.Add(shelf);
                var crate = MakeCrate($"Crate under {(armed ? "armed" : "unarmed")}", new Vector3(x, shelfTop + size * 0.5f + 0.005f, 0f), size);
                var spy = crate.gameObject.AddComponent<FloorLoadSpy>();
                spy.Floor = shelf.GetComponent<Collider>();
                crates.Add(crate);
                spies.Add(spy);
                Physics.SyncTransforms();
                probes.Add(MakeProbe($"on a crate {(armed ? "armed" : "unarmed")}", new Vector3(x, shelfTop + size + 0.01f, 0f), 0f, armed));
                x += 6f;
            }
            Physics.SyncTransforms();
            yield return Run(probes, 2f);

            int n = probes.Count;
            var crateStart = new Vector3[n];
            var onCrate = new int[n];
            var grounded = new int[n];
            var minClear = new float[n];
            var maxClear = new float[n];
            for (int i = 0; i < n; i++)
            {
                probes[i].Reset();
                spies[i].Impulse = 0f;
                crateStart[i] = crates[i].position;
                minClear[i] = float.MaxValue;
                maxClear[i] = float.MinValue;
            }
            int steps = Steps(3f);
            yield return Run(probes, 3f, _ =>
            {
                for (int i = 0; i < n; i++)
                {
                    var r = probes[i].R;
                    if (r.GroundBody == crates[i]) onCrate[i]++;
                    if (r.IsGrounded) grounded[i]++;
                    minClear[i] = Mathf.Min(minClear[i], r.HeightAboveGround);
                    maxClear[i] = Mathf.Max(maxClear[i], r.HeightAboveGround);
                }
            });
            for (int i = 0; i < n; i++)
            {
                var p = probes[i];
                float load = spies[i].Impulse / (steps * Dt);
                float bodyWeight = p.R.TotalMass * -Physics.gravity.y, crateWeight = crates[i].mass * -Physics.gravity.y;
                var moved = crates[i].position - crateStart[i];
                Debug.Log($"[TEST] On a crate {p.Label}: the crate ({N(crates[i].mass, "F1")} kg, weight {N(crateWeight, "F0")} N) presses on the shelf with {N(load, "F0")} N; " +
                          $"body {N(p.R.TotalMass, "F1")} kg, weight {N(bodyWeight, "F0")} N, so {N((load - crateWeight) / bodyWeight)} of the body's weight goes through the crate; " +
                          $"ground was the crate on {onCrate[i]}/{steps} steps, grounded {grounded[i]}/{steps}, pelvis above the crate [{N(minClear[i], "F3")}, {N(maxClear[i], "F3")}], " +
                          $"crate moved {N(moved.magnitude, "F3")} m; {p.Posture()}");
            }
            for (int i = 0; i < n; i++)
            {
                var p = probes[i];
                float load = spies[i].Impulse / (steps * Dt);
                float bodyWeight = p.R.TotalMass * -Physics.gravity.y, crateWeight = crates[i].mass * -Physics.gravity.y;
                var moved = crates[i].position - crateStart[i];
                Assert.AreEqual(steps, onCrate[i], $"{p.Label}: the crate was not the ground on every step");
                Assert.AreEqual(steps, grounded[i], $"{p.Label}: not supported on every step");
                Assert.That(minClear[i], Is.GreaterThan(p.R.StandHeight - 0.02f), $"{p.Label}: sank on the crate");       // measured 0.973
                Assert.That(maxClear[i], Is.LessThan(p.R.StandHeight + 0.02f), $"{p.Label}: rose on the crate");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(3f), $"{p.Label}: tilted on the crate");                        // measured 0.3 / 0.6
                Assert.That(p.MeanSupport, Is.GreaterThan(0.8f), $"{p.Label}: propped up on stiff legs (the support force carries too little)"); // measured 0.91
                // The model: everything the body weighs arrives on the crate (support reaction + what the feet carry).
                Assert.That((load - crateWeight) / bodyWeight, Is.EqualTo(1f).Within(0.08f), $"{p.Label}: the crate does not feel the body's weight"); // measured 1.00
                Assert.That(moved.magnitude, Is.LessThan(0.03f), $"{p.Label}: the crate was pushed away under a standing body"); // measured 0.000
            }

            // The shelf goes: crate and character are in free fall for a metre.
            foreach (var shelf in shelves) Object.Destroy(shelf);
            var flights = new List<Flight>();
            foreach (var p in probes) flights.Add(new Flight(p));
            float time = 0f;
            var maxCrateSpeed = new float[n];
            yield return Run(probes, 5f, _ =>
            {
                time += Dt;
                for (int i = 0; i < n; i++)
                {
                    flights[i].Sample(time);
                    maxCrateSpeed[i] = Mathf.Max(maxCrateSpeed[i], crates[i].linearVelocity.magnitude);
                }
            });
            for (int i = 0; i < n; i++)
            {
                var f = flights[i];
                var r = f.P.R;
                Debug.Log($"[TEST] Shelf removed {f.Summary()}; crate max speed {N(maxCrateSpeed[i])} m/s, ground at the end " +
                          $"{(r.GroundBody == crates[i] ? "the crate" : r.GroundBody == null ? "the floor" : r.GroundBody.name)}");
            }
            for (int i = 0; i < n; i++)
            {
                var f = flights[i];
                var r = f.P.R;
                Assert.AreEqual(2, f.State, $"{f.P.Label}: kept hovering when the shelf was removed");
                // Free fall for a metre ends at 4.4 m/s. The body may push off the crate for the step or
                // two it takes the crate to drop out of reach, no more.
                Assert.That(f.MinVy, Is.LessThan(-3.2f), $"{f.P.Label}: held up by a falling crate");                    // measured -4.26
                Assert.That(f.Vel0.y, Is.LessThan(0.5f), $"{f.P.Label}: jumped off the falling crate");                   // measured -1.16
                Assert.That(f.MaxSupport, Is.EqualTo(0f), $"{f.P.Label}: carried in the air");
                Assert.That(f.MaxPathError, Is.LessThan(0.01f), $"{f.P.Label}: left the free-fall path");
                Assert.That(maxCrateSpeed[i], Is.LessThan(8f), $"{f.P.Label}: the crate was shot away");                  // measured 5.0 (4.4 from the fall alone)
                Assert.IsFalse(r.IsLimp, $"{f.P.Label}: limp");
                Assert.That(f.UprightSince, Is.GreaterThan(0f), $"{f.P.Label}: not standing at the end");
                Assert.That(f.MaxVyAfterLanding, Is.LessThan(3f), $"{f.P.Label}: shot up after landing");                 // measured 0.6
            }
        }

        // ------------------------------------------------------------------ getting up from flat

        [UnityTest]
        public IEnumerator LyingFlat_IsSupported_AndGetsUpWithoutAPop()
        {
            // Built lying down, flat on the back and flat on the front, limp. A body lying flat used not
            // to be grounded at all (its pelvis is 0.10 m above the floor and the probe sphere started
            // inside the floor), so support cut in late with 0.8 m of height error: it rose at
            // 3.7 - 3.8 m/s with 5.2 - 5.6 times its weight.
            var probes = new List<Probe>();
            float x = -6f;
            foreach (bool armed in new[] { false, true })
                foreach (bool onBack in new[] { true, false })
                {
                    string label = $"flat on the {(onBack ? "back" : "front")} {(armed ? "armed" : "unarmed")}";
                    // Built 0.1 m above where it will lie. Face down with a sword it is dropped from higher up:
                    // the sword is made pointing forwards, which is down here, and would start inside the floor
                    // (a blade stuck through the floor pins the body down for good).
                    float height = armed && !onBack ? 1.3f : 0.2f;
                    var p = MakeBody(label, new Vector3(x, height, onBack ? 1f : -1f), Quaternion.Euler(onBack ? -90f : 90f, 0f, 0f), armed);
                    // Limp from the first step on (Strength 0 at once, not faded out over 0.15 s).
                    p.R.SetLimp(true);
                    p.R.Stagger(0f);
                    probes.Add(p);
                    x += 4f;
                }
            yield return Run(probes, 2f);
            int n = probes.Count;
            var lyingGrounded = new int[n];
            var lyingHeight = new float[n];
            int lyingSteps = Steps(1f);
            yield return Run(probes, 1f, _ =>
            {
                for (int i = 0; i < n; i++)
                {
                    if (probes[i].R.IsGrounded) lyingGrounded[i]++;
                    lyingHeight[i] = Mathf.Max(lyingHeight[i], probes[i].R.HeightAboveGround);
                }
            });
            var faceUp = new float[n];
            for (int i = 0; i < n; i++)
            {
                var r = probes[i].R;
                faceUp[i] = (r.Pelvis.rotation * Vector3.forward).y;
                r.FacingDirection = Vector3.right;
                r.SetLimp(false);
                probes[i].Reset();
            }

            var maxVy = new float[n];
            var maxSupport = new float[n];
            var uprightSince = new float[n];
            for (int i = 0; i < n; i++) { maxVy[i] = float.MinValue; uprightSince[i] = -1f; }
            var lanes = probes.ConvertAll(p => new CrateLane(p.Label, p, null, 0f)); // for the trace
            float time = 0f;
            yield return Run(probes, 5f, _ =>
            {
                time += Dt;
                for (int i = 0; i < n; i++)
                {
                    lanes[i].Sample();
                    var r = probes[i].R;
                    maxVy[i] = Mathf.Max(maxVy[i], r.Pelvis.linearVelocity.y);
                    maxSupport[i] = Mathf.Max(maxSupport[i], r.SupportShare);
                    if (StandsUpright(r)) { if (uprightSince[i] < 0f) uprightSince[i] = time; }
                    else uprightSince[i] = -1f;
                }
            });

            for (int i = 0; i < n; i++)
            {
                var p = probes[i];
                bool onBack = p.Label.Contains("back");
                Debug.Log($"[TEST] Flat {p.Label}: lying with the pelvis at most {N(lyingHeight[i], "F3")} m up, grounded {lyingGrounded[i]}/{lyingSteps} steps, " +
                          $"pelvis forward . up {N(faceUp[i])}; getting up: max pelvis vy {N(maxVy[i])} m/s, max support {N(maxSupport[i])} of weight, " +
                          $"highest {N(p.MaxHeight, "F3")}, upright since {N(uprightSince[i])} s after the release; now height {N(p.Height, "F3")} tilt {N(p.PelvisTilt, "F1")}");
                Debug.Log($"[TEST] Flat trace {p.Label}:{lanes[i].Trace}");
            }
            for (int i = 0; i < n; i++)
            {
                var p = probes[i];
                bool onBack = p.Label.Contains("back");
                Assert.That(lyingHeight[i], Is.LessThan(0.2f), $"{p.Label}: was not lying flat");                         // measured 0.105 - 0.108
                Assert.That(onBack ? faceUp[i] : -faceUp[i], Is.GreaterThan(0.8f), $"{p.Label}: was not lying on that side");
                Assert.AreEqual(lyingSteps, lyingGrounded[i], $"{p.Label}: a body lying flat is not supported");
                // No pop: bounded speed and force on the way up, no overshoot.
                Assert.That(maxVy[i], Is.LessThan(2.6f), $"{p.Label}: shot up (MaxRiseSpeed is {N(p.R.MaxRiseSpeed, "F1")} m/s)"); // measured 1.55 - 1.87
                Assert.That(maxSupport[i], Is.LessThan(2.5f), $"{p.Label}: lifted with a multiple of its weight");        // measured 1.43 - 1.61
                Assert.That(p.MaxHeight, Is.LessThan(p.R.StandHeight + 0.08f), $"{p.Label}: jumped while getting up");    // measured 0.973 - 0.984
                Assert.That(uprightSince[i], Is.GreaterThan(0f), $"{p.Label}: not standing at the end");
                Assert.That(uprightSince[i], Is.LessThan(3.5f), $"{p.Label}: took too long to get up");                   // measured 1.0 - 1.3
                Assert.IsFalse(p.R.IsLimp, $"{p.Label}: limp");
            }
        }

        // ------------------------------------------------------------------ without a gait

        [UnityTest]
        public IEnumerator WithoutAGait_Stands20s_OnTheSupportForce()
        {
            // No ProceduralGait at all: ActiveRagdoll's neutral stance bends the legs to fit StandHeight.
            // (Left at the bind pose the straight legs are 2 cm longer than StandHeight, the body stands
            // on them like on stilts and the support force carries about 40%.)
            var probes = new List<Probe>
            {
                MakeBody("no gait unarmed", new Vector3(-2f, 0f, 0f), Quaternion.identity, false, gait: false),
                MakeBody("no gait armed", new Vector3(2f, 0f, 0f), Quaternion.identity, true, gait: false),
            };
            foreach (var p in probes) Assert.IsNull(p.R.GetComponent<ProceduralGait>(), "The test body has a gait");
            yield return Run(probes, 2f);
            var origin = new Dictionary<Probe, Vector3>();
            foreach (var p in probes)
            {
                origin[p] = p.R.Pelvis.position;
                p.Reset();
            }
            var firstTilt = new Dictionary<Probe, float>();
            yield return Run(probes, 6f);
            foreach (var p in probes) firstTilt[p] = p.MeanPelvisTilt;
            yield return Run(probes, 14f);

            foreach (var p in probes)
            {
                var d = p.R.Pelvis.position - origin[p]; d.y = 0f;
                Debug.Log($"[TEST] No gait 20s {p.Label}: {p.Posture()}; mean tilt in the first 6 s {N(firstTilt[p])}, now {N(p.PelvisTilt)}, drift {N(d.magnitude, "F3")} m");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(3f), $"{p.Label}: pelvis tilted");                              // measured 0.3 / 0.6
                Assert.That(p.PelvisTilt - firstTilt[p], Is.LessThan(0.3f), $"{p.Label}: the lean grows over time");     // measured 0.00
                Assert.That(d.magnitude, Is.LessThan(0.05f), $"{p.Label}: drifted");                                     // measured 0.000
                Assert.That(p.RmsAngVel, Is.LessThan(0.1f), $"{p.Label}: pelvis jitters");
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.02f), $"{p.Label}: pelvis sank");            // measured 0.973
                Assert.That(p.MaxHeight, Is.LessThan(p.R.StandHeight + 0.02f), $"{p.Label}: pelvis rose");
                Assert.That(p.MeanSupport, Is.GreaterThan(0.8f), $"{p.Label}: propped up on stiff legs (the support force carries too little)"); // measured 0.91
                Assert.IsTrue(p.R.IsGrounded, $"{p.Label}: not grounded");
            }
        }

        [UnityTest]
        public IEnumerator GaitDisabledMidStride_SettlesIntoANeutralStance()
        {
            var probes = new List<Probe>
            {
                MakeProbe("gait switched off unarmed", new Vector3(-2f, 0f, -6f), 0f, false),
                MakeProbe("gait switched off armed", new Vector3(2f, 0f, -6f), 0f, true),
            };
            yield return Run(probes, 1f);
            foreach (var p in probes) p.R.DesiredVelocity = Vector3.forward * 2.2f;
            yield return Run(probes, 1.5f);

            // Switch the gait off when the feet are far apart (within the next stride at the latest).
            int n = probes.Count;
            var off = new bool[n];
            var spreadAtOff = new float[n];
            float FootSpread(ActiveRagdoll r) =>
                Mathf.Abs(r.Part(BodyPartId.FootL).Body.position.z - r.Part(BodyPartId.FootR).Body.position.z);
            int waited = 0;
            while (waited < Steps(1.5f) && (!off[0] || !off[1]))
            {
                yield return Run(probes, Dt);
                waited++;
                for (int i = 0; i < n; i++)
                {
                    var r = probes[i].R;
                    if (off[i] || (FootSpread(r) < 0.45f && waited < Steps(1.4f))) continue;
                    off[i] = true;
                    spreadAtOff[i] = FootSpread(r);
                    r.GetComponent<ProceduralGait>().enabled = false;
                    r.DesiredVelocity = Vector3.zero;
                    Assert.AreEqual(0f, r.HeightOffset, $"{probes[i].Label}: the stride crouch was left behind");
                }
            }
            yield return Run(probes, 1.5f);
            foreach (var p in probes) p.Reset();
            yield return Run(probes, 1f);

            for (int i = 0; i < n; i++)
            {
                var p = probes[i];
                var r = p.R;
                float worstFoot = 0f, worstThigh = 0f;
                foreach (var (thigh, foot) in new[] { (BodyPartId.ThighL, BodyPartId.FootL), (BodyPartId.ThighR, BodyPartId.FootR) })
                {
                    var d = r.Part(foot).Body.position - r.Part(thigh).Body.position;
                    d.y = 0f;
                    worstFoot = Mathf.Max(worstFoot, d.magnitude);
                    worstThigh = Mathf.Max(worstThigh, Vector3.Angle(r.Part(thigh).Body.rotation * Vector3.down, Vector3.down));
                }
                Debug.Log($"[TEST] Gait off {p.Label}: feet {N(spreadAtOff[i])} m apart when it was switched off, {N(FootSpread(r), "F3")} m now; " +
                          $"ankle at most {N(worstFoot, "F3")} m from under its hip, thigh at most {N(worstThigh, "F1")} deg from vertical; {p.Posture()}");

                Assert.That(spreadAtOff[i], Is.GreaterThan(0.3f), $"{p.Label}: was not in mid-stride when the gait was switched off");
                // Both feet under the hips again (the stance has the knees a little bent, so the thighs are not vertical).
                Assert.That(worstFoot, Is.LessThan(0.05f), $"{p.Label}: a foot was left where the stride had it");        // measured 0.02
                Assert.That(FootSpread(r), Is.LessThan(0.1f), $"{p.Label}: feet still apart");                            // measured 0.02 - 0.04 (0.58 - 0.71 in the stride)
                Assert.That(worstThigh, Is.LessThan(20f), $"{p.Label}: a leg was left in the stride");                    // measured 11 - 12 (the standing knee bend)
                Assert.That(p.MaxPelvisTilt, Is.LessThan(3f), $"{p.Label}: not upright");
                Assert.That(p.MaxChestTilt, Is.LessThan(4f), $"{p.Label}: chest left leaning");
                Assert.That(p.MinHeight, Is.GreaterThan(r.StandHeight - 0.02f), $"{p.Label}: pelvis low");
                Assert.That(p.MaxHeight, Is.LessThan(r.StandHeight + 0.02f), $"{p.Label}: pelvis high");
                Assert.That(p.MeanSupport, Is.GreaterThan(0.8f), $"{p.Label}: propped up on stiff legs (the support force carries too little)"); // measured 0.91
                Assert.That(p.RmsAngVel, Is.LessThan(0.15f), $"{p.Label}: jitters");
            }

            // And it walks again when the gait comes back.
            foreach (var p in probes)
            {
                p.R.GetComponent<ProceduralGait>().enabled = true;
                p.R.DesiredVelocity = Vector3.forward * 2.2f;
                p.Reset();
            }
            yield return Run(probes, 2f);
            foreach (var p in probes)
            {
                Debug.Log($"[TEST] Gait on again {p.Label}: travelled {N(p.Travel(Vector3.forward))} m in 2 s; {p.Posture()}");
                Assert.That(p.Travel(Vector3.forward), Is.GreaterThan(3.5f), $"{p.Label}: does not walk after the gait was switched on again");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(8f), $"{p.Label}: leans after the gait was switched on again");
            }
        }

        // ------------------------------------------------------------------ other bodies in the way

        [UnityTest]
        public IEnumerator WalkingIntoAStandingCharacter_AndOverACorpse_LaunchesNobody()
        {
            // Bones of other characters are never ground (they are on the body layer, which the probes
            // leave out): the walker keeps its height above the floor, whatever lies or stands on it.
            var lanes = new List<CrateLane>();
            var others = new List<CrateLane>();
            var corpses = new List<Probe>();
            var probes = new List<Probe>();
            float x = -9f;
            foreach (bool armed in new[] { false, true })
            {
                // (a) someone standing in the way, facing the walker.
                var walker = MakeProbe($"walks into a standing character {(armed ? "armed" : "unarmed")}", new Vector3(x, 0f, -6f), 0f, armed);
                var standing = MakeProbe($"stood in the way of the {(armed ? "armed" : "unarmed")} walker", new Vector3(x, 0f, -4.5f), 180f, false);
                lanes.Add(new CrateLane(walker.Label, walker, null, 0f));
                others.Add(new CrateLane(standing.Label, standing, null, 0f));
                probes.Add(walker);
                probes.Add(standing);
                x += 5f;

                // (b) a dead body lying across the path, 1.5 m ahead (built lying on its back, head to the left).
                var over = MakeProbe($"walks over a corpse {(armed ? "armed" : "unarmed")}", new Vector3(x, 0f, -6f), 0f, armed);
                var corpse = MakeBody($"corpse under the {(armed ? "armed" : "unarmed")} walker", new Vector3(x + 0.95f, 0.2f, -4.5f),
                    Quaternion.Euler(-90f, 90f, 0f), false);
                corpse.R.Incapacitated = true; // what Health does when a character dies
                lanes.Add(new CrateLane(over.Label, over, null, 0f));
                corpses.Add(corpse);
                probes.Add(over);
                probes.Add(corpse);
                x += 5f;
            }
            yield return Run(probes, 1.5f);
            foreach (var c in corpses)
                Assert.That(c.Height, Is.LessThan(0.3f), $"{c.Label}: not lying down");

            var corpseStart = corpses.ConvertAll(c => c.R.Pelvis.position);
            var corpseMaxHeight = new float[corpses.Count];
            var corpseMaxBone = new float[corpses.Count];
            var minGap = new float[lanes.Count];
            for (int i = 0; i < minGap.Length; i++) minGap[i] = float.MaxValue;
            foreach (var l in lanes) { l.Begin(); l.P.R.DesiredVelocity = Vector3.forward * 2.2f; }
            foreach (var l in others) l.Begin();
            void Sample()
            {
                foreach (var l in lanes) l.Sample();
                foreach (var l in others) l.Sample();
                for (int i = 0; i < corpses.Count; i++)
                {
                    var r = corpses[i].R;
                    corpseMaxHeight[i] = Mathf.Max(corpseMaxHeight[i], r.Pelvis.position.y);
                    foreach (var part in r.Parts) corpseMaxBone[i] = Mathf.Max(corpseMaxBone[i], part.Body.linearVelocity.magnitude);
                }
            }
            yield return Run(probes, 3.5f, _ => Sample());
            var walked = lanes.ConvertAll(l => l.P.R.Pelvis.position.z - l.PelvisStart.z);
            foreach (var l in lanes) l.P.R.DesiredVelocity = Vector3.zero;
            yield return Run(probes, 2.5f, _ => Sample());

            for (int i = 0; i < lanes.Count; i++)
            {
                Debug.Log($"[TEST] In the way: {lanes[i].Summary()}; walked {N(walked[i])} m in 3.5 s (free walk would be {N(2.2f * 3.5f, "F1")})");
                Debug.Log($"[TEST] In the way trace {lanes[i].Label}:{lanes[i].Trace}");
            }
            foreach (var l in others) Debug.Log($"[TEST] In the way: {l.Summary()}");
            for (int i = 0; i < corpses.Count; i++)
            {
                var moved = corpses[i].R.Pelvis.position - corpseStart[i]; moved.y = 0f;
                Debug.Log($"[TEST] In the way: {corpses[i].Label}: pelvis at most {N(corpseMaxHeight[i], "F3")} m up, fastest bone {N(corpseMaxBone[i])} m/s, " +
                          $"pushed {N(moved.magnitude)} m, strength {N(corpses[i].R.Strength)}, grounded {corpses[i].R.IsGrounded}");
            }

            var failures = new List<string>();
            var all = new List<CrateLane>(lanes);
            all.AddRange(others);
            foreach (var l in all) CheckCrateLane(failures, l, CrateStepAllowance);
            for (int i = 0; i < lanes.Count; i++)
            {
                // The other body is 1.5 m ahead. A standing one is reached and pushed along (measured 3.9 - 4.1 m
                // walked), a corpse is walked over and left behind (measured 6.5 m).
                bool corpse = lanes[i].Label.Contains("corpse");
                float least = corpse ? 3f : 1.2f;
                if (walked[i] < least)
                    failures.Add($"{lanes[i].Label}: did not get {(corpse ? "past" : "as far as")} the body in its way (walked {N(walked[i])} m, at least {N(least, "F1")})");
            }
            for (int i = 0; i < corpses.Count; i++)
            {
                if (corpseMaxHeight[i] > 0.6f) failures.Add($"{corpses[i].Label}: lifted off the floor (pelvis at {N(corpseMaxHeight[i], "F3")} m)"); // measured 0.21 - 0.23
                if (corpseMaxBone[i] > MaxBoneSpeedLimit) failures.Add($"{corpses[i].Label}: a bone was flung ({N(corpseMaxBone[i])} m/s)");
                if (corpses[i].R.Strength > 0.01f) failures.Add($"{corpses[i].Label}: came back to life");
            }
            AssertNoFailures(failures, all);
        }
    }

    /// <summary>Test-only: adds up the vertical impulse one object receives from another collider, i.e. the load it rests on it with.</summary>
    public class FloorLoadSpy : MonoBehaviour
    {
        public Collider Floor;
        public float Impulse;

        void OnCollisionEnter(Collision c) => Count(c);
        void OnCollisionStay(Collision c) => Count(c);

        void Count(Collision c)
        {
            if (c.collider == Floor) Impulse += Mathf.Abs(c.impulse.y);
        }
    }
}
