using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Balance and posture of the active ragdoll: standing, walking, turning, getting up and
    /// reacting to hits, armed and unarmed side by side. Same scene set-up as the rest of
    /// ActiveRagdollPlayModeTests (this is the same fixture, split over two files).
    ///
    /// Thresholds: each one is followed by what was measured when it was written ("measured"),
    /// over several runs; physics is not deterministic from run to run, hence the margins.
    /// </summary>
    public partial class ActiveRagdollPlayModeTests
    {
        static string N(float v, string format = "F2") => v.ToString(format, CultureInfo.InvariantCulture);

        static float Tilt(Rigidbody rb) => Vector3.Angle(rb.transform.up, Vector3.up);

        /// <summary>Per-character accumulator; call Sample() once after every physics step.</summary>
        sealed class Probe
        {
            public readonly string Label;
            public readonly ActiveRagdoll R;
            public readonly SwordArmController Arm;
            readonly Rigidbody _chest, _head;
            public Vector3 Start;
            public int Steps;
            public float SumPelvisTilt, MaxPelvisTilt, SumChestTilt, MaxChestTilt, SumHead;
            public float SumAngVelSq, MaxAngVel, SumSupport, MinHeight, MaxHeight;

            public Probe(string label, GameObject go)
            {
                Label = label;
                R = go.GetComponent<ActiveRagdoll>();
                Arm = go.GetComponent<SwordArmController>();
                _chest = R.Part(BodyPartId.Chest).Body;
                _head = R.Part(BodyPartId.Head).Body;
                Reset();
            }

            /// <summary>Start a new measuring window here.</summary>
            public void Reset()
            {
                Start = R.Pelvis.position;
                Steps = 0;
                SumPelvisTilt = MaxPelvisTilt = SumChestTilt = MaxChestTilt = SumHead = 0f;
                SumAngVelSq = MaxAngVel = SumSupport = 0f;
                MinHeight = float.MaxValue;
                MaxHeight = float.MinValue;
            }

            public float PelvisTilt => Tilt(R.Pelvis);
            public float ChestTilt => Tilt(_chest);
            public float HeadHeight => _head.worldCenterOfMass.y;
            public float Height => R.Pelvis.position.y;
            public float Yaw { get { var f = R.Pelvis.transform.forward; return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg; } }
            /// <summary>Horizontal distance from where the window started.</summary>
            public float Drift { get { var d = R.Pelvis.position - Start; d.y = 0f; return d.magnitude; } }
            public float Travel(Vector3 dir) => Vector3.Dot(R.Pelvis.position - Start, dir);
            public float MeanPelvisTilt => SumPelvisTilt / Mathf.Max(1, Steps);
            public float MeanChestTilt => SumChestTilt / Mathf.Max(1, Steps);
            public float MeanHead => SumHead / Mathf.Max(1, Steps);
            /// <summary>RMS of the pelvis' angular speed, rad/s.</summary>
            public float RmsAngVel => Mathf.Sqrt(SumAngVelSq / Mathf.Max(1, Steps));
            /// <summary>Mean share of the weight carried by the support force (the rest is on the feet).</summary>
            public float MeanSupport => SumSupport / Mathf.Max(1, Steps);

            /// <summary>Keeps the sword arm's input alive (guard) on armed characters.</summary>
            public void Submit()
            {
                if (Arm != null) Arm.Submit(new SwordArmInput());
            }

            public void Sample()
            {
                Steps++;
                float pt = PelvisTilt, ct = ChestTilt, h = Height;
                SumPelvisTilt += pt; MaxPelvisTilt = Mathf.Max(MaxPelvisTilt, pt);
                SumChestTilt += ct; MaxChestTilt = Mathf.Max(MaxChestTilt, ct);
                SumHead += HeadHeight;
                MinHeight = Mathf.Min(MinHeight, h); MaxHeight = Mathf.Max(MaxHeight, h);
                float w = R.Pelvis.angularVelocity.magnitude;
                SumAngVelSq += w * w; MaxAngVel = Mathf.Max(MaxAngVel, w);
                SumSupport += R.SupportShare;
            }

            public string Posture() =>
                $"pelvis tilt mean {N(MeanPelvisTilt, "F1")} max {N(MaxPelvisTilt, "F1")}, chest tilt mean {N(MeanChestTilt, "F1")} max {N(MaxChestTilt, "F1")}, " +
                $"head mean {N(MeanHead, "F3")}, pelvis height [{N(MinHeight, "F3")}, {N(MaxHeight, "F3")}], " +
                $"pelvis ang vel rms {N(RmsAngVel, "F3")} max {N(MaxAngVel)} rad/s, support {N(MeanSupport)} of weight";
        }

        Probe MakeProbe(string label, Vector3 pos, float yaw, bool armed) => new Probe(label, MakeCharacter(label, pos, yaw, armed));

        /// <summary>Step physics for <paramref name="seconds"/>, sampling every probe after every step.</summary>
        IEnumerator Run(IList<Probe> probes, float seconds, System.Action<int> afterStep = null)
        {
            int n = Steps(seconds);
            for (int i = 0; i < n; i++)
            {
                foreach (var p in probes) p.Submit();
                yield return new WaitForFixedUpdate();
                foreach (var p in probes) p.Sample();
                afterStep?.Invoke(i);
            }
        }

        // ------------------------------------------------------------------ standing

        [UnityTest]
        public IEnumerator Stands20s_Upright_NoCreep_NoDrift_NoJitter()
        {
            var probes = new List<Probe>
            {
                MakeProbe("unarmed", new Vector3(-2f, 0f, 0f), 0f, false),
                MakeProbe("armed", new Vector3(2f, 0f, 0f), 0f, true),
            };
            yield return Run(probes, 2f); // spawn drop and the sword arm going to guard
            var origin = new Dictionary<Probe, Vector3>();
            var early = new Dictionary<Probe, float>();
            var late = new Dictionary<Probe, float>();
            var rms = new Dictionary<Probe, float>();
            var maxTilt = new Dictionary<Probe, float>();
            var maxChest = new Dictionary<Probe, float>();
            var support = new Dictionary<Probe, float>();
            var heights = new Dictionary<Probe, Vector2>();
            foreach (var p in probes)
            {
                origin[p] = p.R.Pelvis.position;
                rms[p] = 0f; maxTilt[p] = 0f; maxChest[p] = 0f; support[p] = 0f;
                heights[p] = new Vector2(float.MaxValue, float.MinValue);
            }

            // Three windows of 6 s: the first and the last are compared for a trend.
            for (int window = 0; window < 3; window++)
            {
                foreach (var p in probes) p.Reset();
                yield return Run(probes, 6f);
                foreach (var p in probes)
                {
                    if (window == 0) early[p] = p.MeanPelvisTilt;
                    if (window == 2) late[p] = p.MeanPelvisTilt;
                    rms[p] = Mathf.Max(rms[p], p.RmsAngVel);
                    maxTilt[p] = Mathf.Max(maxTilt[p], p.MaxPelvisTilt);
                    maxChest[p] = Mathf.Max(maxChest[p], p.MaxChestTilt);
                    support[p] += p.MeanSupport / 3f;
                    heights[p] = new Vector2(Mathf.Min(heights[p].x, p.MinHeight), Mathf.Max(heights[p].y, p.MaxHeight));
                }
            }

            foreach (var p in probes)
            {
                var d = p.R.Pelvis.position - origin[p]; d.y = 0f;
                Debug.Log($"[TEST] Stand 20s {p.Label}: pelvis tilt max {N(maxTilt[p])} deg (mean first 6 s {N(early[p])}, last 6 s {N(late[p])}), " +
                          $"chest tilt max {N(maxChest[p])}, drift {N(d.magnitude, "F3")} m, pelvis height [{N(heights[p].x, "F3")}, {N(heights[p].y, "F3")}], " +
                          $"pelvis ang vel rms (worst window) {N(rms[p], "F4")} rad/s, support {N(support[p])} of weight");

                Assert.That(maxTilt[p], Is.LessThan(3f), $"{p.Label}: pelvis tilted while standing");                  // measured 0.3 / 0.6
                Assert.That(maxChest[p], Is.LessThan(4f), $"{p.Label}: chest tilted while standing");                  // measured 0.1 / 1.3
                Assert.That(late[p] - early[p], Is.LessThan(0.3f), $"{p.Label}: the lean grows over time");            // measured 0.00
                Assert.That(d.magnitude, Is.LessThan(0.05f), $"{p.Label}: drifted while standing");                    // measured 0.00 - 0.01
                Assert.That(rms[p], Is.LessThan(0.1f), $"{p.Label}: pelvis jitters while standing");                   // measured 0.003 / 0.010 - 0.018
                Assert.That(heights[p].x, Is.GreaterThan(p.R.StandHeight - 0.02f), $"{p.Label}: pelvis sank");         // measured 0.973
                Assert.That(heights[p].y, Is.LessThan(p.R.StandHeight + 0.02f), $"{p.Label}: pelvis rose");
                // The support force carries the body; the legs only rest on the ground.
                Assert.That(support[p], Is.GreaterThan(0.8f), $"{p.Label}: the body stands on its legs, not on the support force"); // measured 0.92
            }
        }

        // ------------------------------------------------------------------ moving

        [UnityTest]
        public IEnumerator WalksAndRuns_Upright_InEveryDirection()
        {
            // Everyone travels along +z in a lane of their own; the yaw decides whether that is
            // forwards (0), sideways (90) or backwards (180) for the character.
            var probes = new List<Probe>();
            var speeds = new List<float>();
            var running = new List<bool>();
            float x = -16.5f;
            foreach (bool armed in new[] { false, true })
                foreach (float speed in new[] { 2.2f, 4.5f }) // PlayerController.WalkSpeed / RunSpeed
                    foreach (var (name, yaw) in new[] { ("forward", 0f), ("strafe", 90f), ("back", 180f) })
                    {
                        probes.Add(MakeProbe($"{(speed > 3f ? "run" : "walk")} {name} {(armed ? "armed" : "unarmed")}", new Vector3(x, 0f, -14f), yaw, armed));
                        speeds.Add(speed);
                        running.Add(speed > 3f);
                        x += 3f;
                    }

            yield return Run(probes, 1f);
            var standingHead = new float[probes.Count];
            for (int i = 0; i < probes.Count; i++)
            {
                standingHead[i] = probes[i].HeadHeight;
                probes[i].Reset();
                probes[i].R.DesiredVelocity = Vector3.forward * speeds[i];
            }
            yield return Run(probes, 5f);

            for (int i = 0; i < probes.Count; i++)
            {
                var p = probes[i];
                float travel = p.Travel(Vector3.forward), lateral = Mathf.Abs(p.Travel(Vector3.right));
                Debug.Log($"[TEST] Move 5s {p.Label} @ {N(speeds[i], "F1")} m/s: travelled {N(travel)} m (ideal {N(speeds[i] * 5f, "F1")}), sideways {N(lateral)} m, " +
                          $"head when standing {N(standingHead[i], "F3")}; {p.Posture()}");

                // measured: walk 0.8 - 1.3 mean / 3.0 max, run 0.9 - 2.7 mean / 8.5 max
                Assert.That(p.MeanPelvisTilt, Is.LessThan(running[i] ? 6f : 4f), $"{p.Label}: pelvis leans (mean)");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(running[i] ? 15f : 8f), $"{p.Label}: pelvis leans (peak)");
                // The chest leans into a forward run on purpose (ProceduralGait.ChestLean) and twists with the steps.
                // measured: walk 0.6 - 5.7 mean / 7.4 max, run 1.0 - 10.3 mean / 13.1 max
                Assert.That(p.MeanChestTilt, Is.LessThan(running[i] ? 14f : 10f), $"{p.Label}: chest leans (mean)");
                Assert.That(p.MaxChestTilt, Is.LessThan(20f), $"{p.Label}: chest leans (peak)");
                // measured: 0.02 - 0.03 m below standing (the gait lowers the pelvis a little, see StrideCrouch)
                Assert.That(Mathf.Abs(p.MeanHead - standingHead[i]), Is.LessThan(0.07f), $"{p.Label}: head height changed");
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.08f), $"{p.Label}: pelvis dropped");       // measured 0.931
                Assert.That(p.MaxHeight, Is.LessThan(p.R.StandHeight + 0.05f), $"{p.Label}: pelvis bounced up");       // measured 0.980
                Assert.That(travel, Is.GreaterThan(speeds[i] * 5f * 0.9f), $"{p.Label}: too slow");                    // measured 94 - 101 %
                Assert.That(travel, Is.LessThan(speeds[i] * 5f * 1.06f), $"{p.Label}: too fast");
                Assert.That(lateral, Is.LessThan(0.6f), $"{p.Label}: veered off its line");                            // measured up to 0.27
                Assert.IsTrue(p.R.IsGrounded, $"{p.Label}: not grounded at the end");
            }
        }

        [UnityTest]
        public IEnumerator WalksUpARamp_AndOverAStep_Upright()
        {
            // The sandbox's ramp (15 degrees) and step (0.2 m).
            var ramp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            ramp.transform.position = new Vector3(-5f, 0.6f, 4f);
            ramp.transform.localScale = new Vector3(3f, 0.3f, 6f);
            ramp.transform.rotation = Quaternion.Euler(-15f, 0f, 0f);
            _created.Add(ramp);
            var step = GameObject.CreatePrimitive(PrimitiveType.Cube);
            step.transform.position = new Vector3(5f, 0.1f, 4f);
            step.transform.localScale = new Vector3(3f, 0.2f, 3f);
            _created.Add(step);
            Physics.SyncTransforms();

            var probes = new List<Probe>
            {
                MakeProbe("ramp unarmed", new Vector3(-5f, 0f, -1.5f), 0f, false),
                MakeProbe("step armed", new Vector3(5f, 0f, -1.5f), 0f, true),
            };
            yield return Run(probes, 1f);
            foreach (var p in probes)
            {
                p.Reset();
                p.R.DesiredVelocity = Vector3.forward * 2.2f;
            }
            // On the ramp the pelvis must keep its height above the slope (on the step the ground
            // under it jumps by the step's height, so there only the absolute height says anything).
            float minClearance = float.MaxValue, maxClearance = float.MinValue;
            yield return Run(probes, 3.5f, _ =>
            {
                float clearance = probes[0].Height - probes[0].R.GroundPoint.y;
                minClearance = Mathf.Min(minClearance, clearance);
                maxClearance = Mathf.Max(maxClearance, clearance);
            });
            foreach (var p in probes)
                Debug.Log($"[TEST] {p.Label}: travelled {N(p.Travel(Vector3.forward))} m, climbed to {N(p.MaxHeight)} m; {p.Posture()}");
            Debug.Log($"[TEST] Ramp: pelvis height above the slope under it [{N(minClearance, "F3")}, {N(maxClearance, "F3")}]");

            Assert.That(probes[0].MaxHeight, Is.GreaterThan(1.9f), "Did not climb the ramp");                           // measured 2.14
            Assert.That(probes[1].MaxHeight, Is.GreaterThan(1.1f), "Did not get onto the step");                        // measured 1.16
            foreach (var p in probes)
            {
                Assert.That(p.Travel(Vector3.forward), Is.GreaterThan(6f), $"{p.Label}: got stuck");                    // measured 7.0 / 7.6
                Assert.That(p.MaxPelvisTilt, Is.LessThan(15f), $"{p.Label}: pelvis leans");                             // measured 5.0 / 8.3
                Assert.That(p.MaxChestTilt, Is.LessThan(20f), $"{p.Label}: chest leans");                               // measured 5.8 / 7.3
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.08f), $"{p.Label}: pelvis dropped");        // measured 0.949
            }
            Assert.That(minClearance, Is.GreaterThan(0.8f), "Pelvis sank towards the slope");                           // measured 0.90
            Assert.That(maxClearance, Is.LessThan(1.1f), "Pelvis lifted off the slope");
        }

        [UnityTest]
        public IEnumerator ChangesFacingAndDirection_WhileMoving_WithoutLosingPosture()
        {
            // What the player does all the time: the body turns to the cursor while the legs keep
            // going, and the movement keys are reversed or let go at full speed.
            var probes = new List<Probe>();
            var plans = new List<string>();
            float x = -10.5f;
            foreach (bool armed in new[] { false, true })
                foreach (string plan in new[] { "walk, face sideways, face backwards", "run, stop", "run, reverse", "walk, turn around" })
                {
                    probes.Add(MakeProbe($"{plan} ({(armed ? "armed" : "unarmed")})", new Vector3(x, 0f, -8f), 0f, armed));
                    plans.Add(plan);
                    x += 3f;
                }
            yield return Run(probes, 1f);
            for (int i = 0; i < probes.Count; i++)
            {
                probes[i].Reset();
                probes[i].R.DesiredVelocity = Vector3.forward * (plans[i].StartsWith("run") ? 4.5f : 2.2f);
            }

            var stopDistance = new float[probes.Count];
            var speedAfterStop = new float[probes.Count];
            var facingError = new float[probes.Count];
            var at = new Vector3[probes.Count];
            yield return Run(probes, 2f);
            for (int i = 0; i < probes.Count; i++)
            {
                var r = probes[i].R;
                at[i] = r.Pelvis.position;
                switch (plans[i])
                {
                    case "walk, face sideways, face backwards": r.FacingDirection = Vector3.right; break;
                    case "run, stop": r.DesiredVelocity = Vector3.zero; break;
                    case "run, reverse": r.DesiredVelocity = Vector3.back * 4.5f; break;
                    case "walk, turn around": r.FacingDirection = Vector3.back; r.DesiredVelocity = Vector3.back * 2.2f; break;
                }
            }
            yield return Run(probes, 1f);
            for (int i = 0; i < probes.Count; i++)
            {
                var r = probes[i].R;
                speedAfterStop[i] = r.HorizontalVelocity.magnitude;
                stopDistance[i] = r.Pelvis.position.z - at[i].z;
            }
            yield return Run(probes, 1f);
            for (int i = 0; i < probes.Count; i++)
                if (plans[i] == "walk, face sideways, face backwards") probes[i].R.FacingDirection = Vector3.back;
            yield return Run(probes, 1f);
            // Worst facing error over the last second, not just where the body happens to point at the end.
            yield return Run(probes, 1f, _ =>
            {
                for (int i = 0; i < probes.Count; i++)
                {
                    var facing = probes[i].R.FacingDirection;
                    facingError[i] = Mathf.Max(facingError[i], Mathf.Abs(Mathf.DeltaAngle(probes[i].Yaw, Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg)));
                }
            });

            for (int i = 0; i < probes.Count; i++)
            {
                var p = probes[i];
                float z = p.R.Pelvis.position.z - p.Start.z, sideways = Mathf.Abs(p.Travel(Vector3.right));
                Debug.Log($"[TEST] Transition {p.Label}: ended {N(z)} m along, {N(sideways)} m sideways, facing error (worst in the last second) {N(facingError[i], "F1")} deg, " +
                          $"1 s after the change: speed {N(speedAfterStop[i])} m/s, moved {N(stopDistance[i])} m; {p.Posture()}");
            }

            for (int i = 0; i < probes.Count; i++)
            {
                var p = probes[i];
                float z = p.R.Pelvis.position.z - p.Start.z, sideways = Mathf.Abs(p.Travel(Vector3.right));
                bool run = plans[i].StartsWith("run");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(run ? 15f : 8f), $"{p.Label}: pelvis leans");                  // measured 5.2 - 8.8 / 3.0 - 4.3
                // The chest pitches into a hard stop or reversal (the worst is the armed reversal at a run).
                Assert.That(p.MaxChestTilt, Is.LessThan(30f), $"{p.Label}: chest leans");                              // measured 6.2 - 19.2
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.08f), $"{p.Label}: pelvis dropped");       // measured 0.932
                Assert.That(p.MaxHeight, Is.LessThan(p.R.StandHeight + 0.05f), $"{p.Label}: pelvis bounced up");       // measured 0.974
                Assert.That(sideways, Is.LessThan(0.3f), $"{p.Label}: veered off its line");                           // measured 0.01 - 0.04
                // At a run the hips swing a few degrees either side of the facing with every stride.
                Assert.That(facingError[i], Is.LessThan(run ? 9f : 5f), $"{p.Label}: not facing where it was told to"); // measured 0.2 - 5.3 / 1.4 - 2.7
                Assert.IsTrue(p.R.IsGrounded, $"{p.Label}: not grounded at the end");
                switch (plans[i])
                {
                    case "walk, face sideways, face backwards":
                        Assert.That(z, Is.GreaterThan(6f * 2.2f * 0.9f), $"{p.Label}: turning the body slowed the walk");
                        break;
                    case "run, stop":
                        Assert.That(speedAfterStop[i], Is.LessThan(0.2f), $"{p.Label}: still moving 1 s after stopping");
                        Assert.That(stopDistance[i], Is.LessThan(1.0f), $"{p.Label}: slid too far when stopping"); // measured 0.50 / 0.53 (speed 0.03 - 0.07)
                        break;
                    case "run, reverse":
                        Assert.That(z, Is.LessThan(2f * 4.5f - 3f * 4.5f * 0.8f), $"{p.Label}: did not come back");
                        break;
                    case "walk, turn around":
                        Assert.That(z, Is.LessThan(2f * 2.2f - 3f * 2.2f * 0.8f), $"{p.Label}: did not come back");
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ turning

        [UnityTest]
        public IEnumerator TurnsToFace_90And180Degrees_WithinASecond()
        {
            var probes = new List<Probe>();
            var angles = new List<float>();
            float x = -7.5f;
            foreach (float angle in new[] { 90f, -90f, 180f })
                foreach (bool armed in new[] { false, true })
                {
                    probes.Add(MakeProbe($"turn {N(angle, "F0")} {(armed ? "armed" : "unarmed")}", new Vector3(x, 0f, 0f), 0f, armed));
                    angles.Add(angle);
                    x += 3f;
                }
            yield return Run(probes, 1.5f);

            var doneAt = new float[probes.Count]; // since when the error has stayed under 5 degrees
            for (int i = 0; i < probes.Count; i++)
            {
                probes[i].Reset();
                probes[i].R.FacingDirection = Quaternion.Euler(0f, angles[i], 0f) * Vector3.forward;
                doneAt[i] = -1f;
            }
            yield return Run(probes, 3f, step =>
            {
                for (int i = 0; i < probes.Count; i++)
                {
                    float error = Mathf.Abs(Mathf.DeltaAngle(probes[i].Yaw, angles[i]));
                    if (error >= 5f) doneAt[i] = -1f;
                    else if (doneAt[i] < 0f) doneAt[i] = (step + 1) * Dt;
                }
            });

            for (int i = 0; i < probes.Count; i++)
            {
                var p = probes[i];
                float error = Mathf.Abs(Mathf.DeltaAngle(p.Yaw, angles[i]));
                // The legs must have come along: thighs point where the pelvis points.
                float legTwist = 0f;
                foreach (var id in new[] { BodyPartId.ThighL, BodyPartId.ThighR })
                {
                    var f = p.R.Part(id).transform.forward;
                    legTwist = Mathf.Max(legTwist, Mathf.Abs(Mathf.DeltaAngle(p.Yaw, Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg)));
                }
                Debug.Log($"[TEST] {p.Label}: within 5 deg for good after {N(doneAt[i])} s, error after 3 s {N(error, "F1")} deg, thigh yaw vs pelvis {N(legTwist, "F1")} deg, " +
                          $"moved {N(p.Drift)} m; {p.Posture()}");

                Assert.That(doneAt[i], Is.GreaterThan(0f), $"{p.Label}: never settled on the new facing");
                Assert.That(doneAt[i], Is.LessThan(Mathf.Abs(angles[i]) > 100f ? 1.0f : 0.7f), $"{p.Label}: turn too slow"); // measured 0.38 (90), 0.65 (180)
                Assert.That(error, Is.LessThan(3f), $"{p.Label}: stopped short of the facing");                         // measured 0.1 - 1.2
                Assert.That(legTwist, Is.LessThan(5f), $"{p.Label}: legs left behind");                                 // measured 0.0 - 0.3
                Assert.That(p.MaxPelvisTilt, Is.LessThan(8f), $"{p.Label}: tipped while turning");                      // measured 1.0 - 2.1
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.05f), $"{p.Label}: sank while turning");    // measured 0.963
                Assert.That(p.Drift, Is.LessThan(0.3f), $"{p.Label}: wandered off while turning");                      // measured 0.03 - 0.10
            }
        }

        // ------------------------------------------------------------------ knockdown, stagger, shove

        [UnityTest]
        public IEnumerator KnockedDown_IsUpAgainWithin4s_AndStaysUpright()
        {
            var probes = new List<Probe>
            {
                MakeProbe("unarmed", new Vector3(-2f, 0f, 0f), 0f, false),
                MakeProbe("armed", new Vector3(2f, 0f, 0f), 0f, true),
            };
            yield return Run(probes, 1.5f);
            foreach (var p in probes)
            {
                p.Reset();
                p.R.SetLimp(true, 1.5f);
            }
            yield return Run(probes, 4f);
            var tiltAt4 = new Dictionary<Probe, float>();
            foreach (var p in probes)
            {
                tiltAt4[p] = p.PelvisTilt;
                Debug.Log($"[TEST] Get-up {p.Label}, 4 s after the knockdown: pelvis height {N(p.Height, "F3")} (lowest {N(p.MinHeight, "F3")}, highest {N(p.MaxHeight, "F3")}), " +
                          $"tilt {N(p.PelvisTilt, "F1")} deg, strength {N(p.R.Strength)}");
                Assert.That(p.MinHeight, Is.LessThan(p.R.StandHeight - 0.3f), $"{p.Label}: never fell");                // measured 0.19 - 0.36
                Assert.IsFalse(p.R.IsLimp, $"{p.Label}: still limp");
                Assert.That(p.Height, Is.EqualTo(p.R.StandHeight).Within(0.03f), $"{p.Label}: not back at stand height after 4 s"); // measured 0.973 - 0.975
                Assert.That(tiltAt4[p], Is.LessThan(4f), $"{p.Label}: not upright after 4 s");                          // measured 0.4 - 1.0
                // No pop: the body must not be thrown above its standing height on the way up.
                Assert.That(p.MaxHeight, Is.LessThan(p.R.StandHeight + 0.1f), $"{p.Label}: jumped while getting up");   // measured 1.00 - 1.02
                p.Reset();
            }

            yield return Run(probes, 4f);
            foreach (var p in probes)
            {
                Debug.Log($"[TEST] Get-up {p.Label}, the 4 s after that: {p.Posture()}; final tilt {N(p.PelvisTilt, "F1")} deg, moved {N(p.Drift, "F3")} m");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(4f), $"{p.Label}: leaning after getting up");                  // measured 0.3 - 0.8
                Assert.That(p.PelvisTilt, Is.LessThan(tiltAt4[p] + 0.5f), $"{p.Label}: lean grows after getting up");
                Assert.That(p.Drift, Is.LessThan(0.05f), $"{p.Label}: drifting after getting up");                      // measured 0.003 - 0.022
                // (PhysX reports a few hundredths of a rad/s on a body that stands on stuck feet without
                // its pose changing at all; that is what the 0.02 - 0.06 measured here is.)
                Assert.That(p.RmsAngVel, Is.LessThan(0.15f), $"{p.Label}: jitters after getting up");
                if (p.Arm != null) Assert.AreEqual(SwordArmState.Guard, p.Arm.State, "Sword arm not back in Guard");
            }
        }

        [UnityTest]
        public IEnumerator Stagger_SagsAndRecovers_WithoutJitter()
        {
            var probes = new List<Probe>
            {
                MakeProbe("unarmed", new Vector3(-2f, 0f, 0f), 0f, false),
                MakeProbe("armed", new Vector3(2f, 0f, 0f), 0f, true),
            };
            yield return Run(probes, 2f);
            foreach (var p in probes)
            {
                p.Reset();
                p.R.Stagger(0.2f); // Health's HeavyStaggerCap: the hardest hit that does not knock down
            }
            yield return Run(probes, 2f);
            foreach (var p in probes)
            {
                Debug.Log($"[TEST] Stagger 0.2 {p.Label}, 2 s: {p.Posture()}; now height {N(p.Height, "F3")} tilt {N(p.PelvisTilt, "F1")} strength {N(p.R.Strength)}");
                // A body, not a statue: the knees give while it is weak...
                Assert.That(p.MinHeight, Is.LessThan(p.R.StandHeight - 0.01f), $"{p.Label}: did not sag at all");       // measured 0.943
                // ...but it neither falls nor shakes.
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.1f), $"{p.Label}: collapsed");
                Assert.That(p.MaxPelvisTilt, Is.LessThan(6f), $"{p.Label}: tipped over");                               // measured 0.9 / 2.1
                Assert.That(p.RmsAngVel, Is.LessThan(0.2f), $"{p.Label}: pelvis jitters during the stagger");           // measured 0.03 - 0.06
                Assert.That(p.MaxAngVel, Is.LessThan(1f), $"{p.Label}: pelvis jerks during the stagger");               // measured 0.17 / 0.18
                Assert.That(p.R.Strength, Is.GreaterThan(0.99f), $"{p.Label}: strength did not come back");
                Assert.That(p.Height, Is.EqualTo(p.R.StandHeight).Within(0.02f), $"{p.Label}: did not come back up");
                Assert.That(p.PelvisTilt, Is.LessThan(3f), $"{p.Label}: left leaning");
            }
        }

        [UnityTest]
        public IEnumerator Shove_RocksTheBody_ThenItRecovers()
        {
            var probes = new List<Probe>
            {
                MakeProbe("unarmed", new Vector3(-2f, 0f, 0f), 0f, false),
                MakeProbe("armed", new Vector3(2f, 0f, 0f), 0f, true),
            };
            yield return Run(probes, 2f);
            foreach (var p in probes)
            {
                p.Reset();
                // PlayerController's debug shove (F): 4 m/s to the chest, below the knockdown threshold.
                p.R.ApplyImpact(BodyPartId.Chest, new Vector3(4f, 0.4f, 0f));
                Assert.IsFalse(p.R.IsLimp, "A 4 m/s shove knocked the body down");
            }
            yield return Run(probes, 3f);
            foreach (var p in probes)
            {
                Debug.Log($"[TEST] Shove 4 m/s {p.Label}, 3 s: {p.Posture()}; pushed {N(p.Drift)} m; now height {N(p.Height, "F3")} tilt {N(p.PelvisTilt, "F1")}");
                // It visibly gives way...
                Assert.That(p.MaxChestTilt, Is.GreaterThan(4f), $"{p.Label}: the chest did not move");                  // measured 6.1 / 6.5
                Assert.That(p.MaxPelvisTilt, Is.GreaterThan(2f), $"{p.Label}: the pelvis did not move");                // measured 5.0 / 5.1
                Assert.That(p.Drift, Is.GreaterThan(0.02f), $"{p.Label}: the body was not pushed");                     // measured 0.09 - 0.15
                // ...and comes back.
                Assert.That(p.MaxPelvisTilt, Is.LessThan(20f), $"{p.Label}: tipped over");
                Assert.That(p.MinHeight, Is.GreaterThan(p.R.StandHeight - 0.1f), $"{p.Label}: collapsed");              // measured 0.943
                Assert.That(p.PelvisTilt, Is.LessThan(3f), $"{p.Label}: left leaning");                                 // measured 0.4 / 0.8
                Assert.That(p.Height, Is.EqualTo(p.R.StandHeight).Within(0.02f), $"{p.Label}: did not come back up");
            }
        }

        [UnityTest]
        public IEnumerator HeldWeak_TheBodySinksAndTips_ThenStandsUpWhenReleased()
        {
            // Strength held at 5%: what a body that is almost out looks like. It must not stay standing.
            var p = MakeProbe("weak", Vector3.zero, 0f, true);
            var probes = new List<Probe> { p };
            yield return Run(probes, 1.5f);
            p.Reset();
            yield return Run(probes, 2f, _ => p.R.Stagger(0.05f));
            Debug.Log($"[TEST] Strength held at 0.05 for 2 s: {p.Posture()}");
            Assert.That(p.MinHeight, Is.LessThan(p.R.StandHeight - 0.25f), "A body at 5% strength kept standing");      // measured 0.53
            Assert.That(p.MaxChestTilt, Is.GreaterThan(20f), "A body at 5% strength stayed upright");                   // measured 99

            p.Reset();
            yield return Run(probes, 2.5f);
            Debug.Log($"[TEST] 2.5 s after release: height {N(p.Height, "F3")}, tilt {N(p.PelvisTilt, "F1")} deg, strength {N(p.R.Strength)}");
            Assert.That(p.Height, Is.EqualTo(p.R.StandHeight).Within(0.03f), "Did not stand up again");
            Assert.That(p.PelvisTilt, Is.LessThan(4f), "Not upright again");
        }

        // ------------------------------------------------------------------ leg IK

        [Test]
        public void SolveLeg_PutsTheAnkleOnTheTarget_KneeForward()
        {
            const float thigh = 0.42f, shin = 0.42f;
            var targets = new[]
            {
                new Vector3(0f, -0.82f, 0f),      // standing
                new Vector3(0f, -0.78f, 0.25f),   // step in front
                new Vector3(0f, -0.78f, -0.25f),  // step behind
                new Vector3(0.2f, -0.75f, 0.1f),  // sideways and forward
                new Vector3(-0.15f, -0.6f, 0f),   // lifted, to the left
            };
            foreach (var target in targets)
            {
                ProceduralGait.SolveLeg(target, thigh, shin, 0.985f, out var thighRot, out float knee);
                var kneePos = thighRot * new Vector3(0f, -thigh, 0f);
                var ankle = kneePos + thighRot * Quaternion.Euler(knee, 0f, 0f) * new Vector3(0f, -shin, 0f);
                Assert.That(Vector3.Distance(ankle, target), Is.LessThan(1e-3f), $"Ankle misses the target {target}: {ankle}");
                Assert.That(knee, Is.InRange(0f, 140f), $"Knee bend for {target}");
                // The knee is in front of the straight line from hip to ankle.
                Assert.That(kneePos.z - target.z * (kneePos.y / target.y), Is.GreaterThan(0f), $"Knee bends backwards for {target}");
            }

            // Out of reach: the leg points at the target, stretched as far as it may go.
            ProceduralGait.SolveLeg(new Vector3(0f, -0.8f, 0.6f), thigh, shin, 0.985f, out var rot, out float k);
            var end = rot * new Vector3(0f, -thigh, 0f) + rot * Quaternion.Euler(k, 0f, 0f) * new Vector3(0f, -shin, 0f);
            Assert.That(end.magnitude, Is.EqualTo((thigh + shin) * 0.985f).Within(1e-3f), "Leg not at its longest for a far target");
            Assert.That(Vector3.Angle(end, new Vector3(0f, -0.8f, 0.6f)), Is.LessThan(0.1f), "Leg does not point at a far target");
        }
    }
}
