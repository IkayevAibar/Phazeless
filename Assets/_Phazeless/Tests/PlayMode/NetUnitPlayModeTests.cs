using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using Phazeless.Net;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// The pieces the co-op is made of, each on its own and without a network: the wire packing,
    /// the snapshot buffer and clock of a client, and the "puppet" and "replica" modes a
    /// client's copies of the host's bodies run in.
    /// </summary>
    public class NetUnitPlayModeTests
    {
        const float Dt = 1f / 60f;

        float _savedFixedDt, _savedCaptureDt;
        Scene _scene;

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedCaptureDt = Time.captureDeltaTime;
            Time.fixedDeltaTime = Dt;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            _scene = SceneManager.CreateScene("Net Unit Test " + System.Guid.NewGuid().ToString("N").Substring(0, 8));
            SceneManager.SetActiveScene(_scene);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            if (_scene.IsValid() && _scene.isLoaded) yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
        }

        // ------------------------------------------------------------------ wire packing

        [Test]
        public void Protocol_RotationPacking_RoundTripsWithinAThirdOfADegree()
        {
            var random = new System.Random(12345);
            float worst = 0f;
            for (int i = 0; i < 5000; i++)
            {
                var q = new Quaternion((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f,
                    (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f);
                if (q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w < 0.01f) continue;
                q.Normalize();
                var back = NetProtocol.UnpackRotation(NetProtocol.PackRotation(q));
                worst = Mathf.Max(worst, Quaternion.Angle(q, back));
            }
            // The axes and their negatives, where one component is exactly the largest.
            foreach (var q in new[] { Quaternion.identity, new Quaternion(1, 0, 0, 0), new Quaternion(0, 1, 0, 0), new Quaternion(0, 0, 1, 0),
                         new Quaternion(0, 0, 0, -1), new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Quaternion(-0.5f, 0.5f, -0.5f, 0.5f) })
                worst = Mathf.Max(worst, Quaternion.Angle(q, NetProtocol.UnpackRotation(NetProtocol.PackRotation(q))));
            Debug.Log($"[TEST] rotation packing: worst error {worst:F4} deg over 5000 random rotations");
            Assert.That(worst, Is.LessThan(0.3f));

            // Rubbish in, a valid rotation out.
            foreach (var q in new[] { new Quaternion(0, 0, 0, 0), new Quaternion(float.NaN, 0, 0, 1), new Quaternion(float.PositiveInfinity, 0, 0, 1) })
            {
                var back = NetProtocol.UnpackRotation(NetProtocol.PackRotation(q));
                Assert.That(Quaternion.Angle(back, Quaternion.identity), Is.LessThan(0.3f), $"{q} did not pack as identity");
            }
            // Not normalized: the same rotation as its normalized form.
            var big = new Quaternion(0.2f, -0.4f, 0.6f, 1.4f);
            Assert.That(Quaternion.Angle(big.normalized, NetProtocol.UnpackRotation(NetProtocol.PackRotation(big))), Is.LessThan(0.3f));
        }

        [Test]
        public void Protocol_OffsetsAndStamps_RoundTrip()
        {
            foreach (float v in new[] { 0f, 0.00024f, -0.7313f, 1.2345f, 15.9f, -15.9f })
                Assert.That(NetProtocol.UnpackOffset(NetProtocol.PackOffset(v)), Is.EqualTo(v).Within(NetProtocol.OffsetUnit * 0.5f + 1e-6f), $"offset {v}");
            // Out of range clamps instead of wrapping to the other side; NaN is no offset.
            Assert.That(NetProtocol.UnpackOffset(NetProtocol.PackOffset(100f)), Is.EqualTo(16.3835f).Within(1e-3f));
            Assert.That(NetProtocol.UnpackOffset(NetProtocol.PackOffset(-100f)), Is.EqualTo(-16.384f).Within(1e-3f));
            Assert.AreEqual(0, NetProtocol.PackOffset(float.NaN));

            // Time stamps wrap after 2^32 units; a stream of them unwraps to seconds that go on.
            var unwrap = new StampUnwrapper();
            double wrapSeconds = 4294967296.0 * NetProtocol.StampUnit;
            double start = wrapSeconds - 0.05; // just before the wrap
            double first = unwrap.Unwrap(NetProtocol.PackStamp(start));
            double previous = first;
            for (int i = 1; i <= 10; i++)
            {
                double t = start + i * (1.0 / 30.0);
                double got = unwrap.Unwrap(NetProtocol.PackStamp(t));
                Assert.That(got - first, Is.EqualTo(i / 30.0).Within(2e-4), $"stamp {i} across the wrap");
                Assert.That(got, Is.GreaterThan(previous));
                previous = got;
            }
            // One that arrives late is earlier, not 119 hours later.
            double late = unwrap.Unwrap(NetProtocol.PackStamp(start + 8 * (1.0 / 30.0)));
            Assert.That(late - first, Is.EqualTo(8 / 30.0).Within(2e-4));
        }

        // ------------------------------------------------------------------ snapshot buffer and clock

        static void Put(PoseTimeline timeline, double time, float x, byte flags = 0)
        {
            int slot = timeline.Begin(time);
            Assert.That(slot, Is.GreaterThanOrEqualTo(0), $"snapshot of t={time} was refused");
            timeline.Positions(slot)[0] = new Vector3(x, 0f, 0f);
            timeline.Rotations(slot)[0] = Quaternion.Euler(0f, x * 10f, 0f);
            timeline.SetState(slot, new PoseState { Flags = flags, Strength = 1f });
        }

        [Test]
        public void PoseTimeline_Interpolates_Holds_DropsStale_AndBridgesALostSnapshot()
        {
            var timeline = new PoseTimeline(1, capacity: 4);
            var p = new Vector3[1];
            var r = new Quaternion[1];
            Assert.AreEqual(PoseSampleResult.None, timeline.Sample(1.0, p, r, out _));

            Put(timeline, 1.0, 10f, flags: 1);
            Put(timeline, 1.1, 11f, flags: 2);

            Assert.AreEqual(PoseSampleResult.Interpolated, timeline.Sample(1.05, p, r, out var state));
            Assert.That(p[0].x, Is.EqualTo(10.5f).Within(1e-4f));
            Assert.That(Quaternion.Angle(r[0], Quaternion.Euler(0f, 105f, 0f)), Is.LessThan(0.01f));
            Assert.AreEqual(1, state.Flags, "the state is that of the snapshot at or before the time shown");

            // Before everything kept: the oldest. After everything: the newest, held (no extrapolation).
            Assert.AreEqual(PoseSampleResult.BeforeFirst, timeline.Sample(0.5, p, r, out _));
            Assert.That(p[0].x, Is.EqualTo(10f).Within(1e-4f));
            Assert.AreEqual(PoseSampleResult.Starved, timeline.Sample(5.0, p, r, out state));
            Assert.That(p[0].x, Is.EqualTo(11f).Within(1e-4f));
            Assert.AreEqual(2, state.Flags);

            // One that arrives after a newer one is dropped and changes nothing.
            Assert.AreEqual(-1, timeline.Begin(1.05));
            Assert.AreEqual(2, timeline.Count);

            // The snapshot of 1.2 never arrives: 1.1 .. 1.3 is bridged.
            Put(timeline, 1.3, 13f);
            Assert.AreEqual(PoseSampleResult.Interpolated, timeline.Sample(1.2, p, r, out _));
            Assert.That(p[0].x, Is.EqualTo(12f).Within(1e-4f));

            // More than it can keep: the oldest go.
            Put(timeline, 1.4, 14f);
            Put(timeline, 1.5, 15f);
            Assert.AreEqual(4, timeline.Count);
            Assert.That(timeline.OldestTime, Is.EqualTo(1.1).Within(1e-9));
            Assert.That(timeline.NewestTime, Is.EqualTo(1.5).Within(1e-9));
            Assert.AreEqual(PoseSampleResult.BeforeFirst, timeline.Sample(1.0, p, r, out _));
            Assert.That(p[0].x, Is.EqualTo(11f).Within(1e-4f));
        }

        [Test]
        public void PoseTimeline_CarryForward_KeepsBodiesOfALostPieceWhereTheyWere()
        {
            // The crates travel in pieces; a snapshot of which only one piece arrives must not
            // send the other crates to the origin.
            var timeline = new PoseTimeline(2, capacity: 8, carryForward: true);
            int slot = timeline.Begin(1.0);
            timeline.Positions(slot)[0] = new Vector3(1f, 0f, 0f);
            timeline.Positions(slot)[1] = new Vector3(5f, 0f, 0f);
            Assert.AreEqual(slot, timeline.Begin(1.0), "the second piece of a snapshot goes into the same slot");

            slot = timeline.Begin(1.1);
            timeline.Positions(slot)[0] = new Vector3(2f, 0f, 0f); // the piece with body 1 is lost

            var p = new Vector3[2];
            var r = new Quaternion[2];
            Assert.AreEqual(PoseSampleResult.Interpolated, timeline.Sample(1.05, p, r, out _));
            Assert.That(p[0].x, Is.EqualTo(1.5f).Within(1e-4f));
            Assert.That(p[1].x, Is.EqualTo(5f).Within(1e-4f));
        }

        [Test]
        public void PlayoutClock_FollowsJitterSlowly_AndJumpsWhenFarOff()
        {
            var clock = new PlayoutClock();
            var random = new System.Random(7);
            const double trueOffset = 123.456;
            double local = 10.0;
            for (int i = 0; i < 300; i++)
            {
                local += 1.0 / 30.0;
                double jitter = (random.NextDouble() - 0.5) * 0.03; // +-15 ms
                clock.AddSample(local + trueOffset + jitter, local + (i % 7 == 0 ? 0.02 : 0.0)); // now and then a late frame
            }
            Assert.IsTrue(clock.HasSync);
            Assert.AreEqual(0, clock.Resyncs);
            Assert.That(clock.Offset, Is.EqualTo(trueOffset).Within(0.02), "the estimate wandered off");

            // The host stalls for two seconds (its clock stands still, ours goes on).
            local += 2.0;
            clock.AddSample(local + trueOffset - 2.0 + 1.0 / 30.0, local);
            Assert.AreEqual(1, clock.Resyncs);
            Assert.That(clock.Offset, Is.EqualTo(trueOffset - 2.0 + 1.0 / 30.0).Within(1e-6));

            // An older stamp than the newest seen is not a clock sample.
            double before = clock.Offset;
            clock.AddSample(clock.NewestHostTime - 0.5, local + 0.1);
            Assert.AreEqual(before, clock.Offset);
        }

        // ------------------------------------------------------------------ puppet and replica

        static GameObject Floor()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Floor";
            floor.transform.position = new Vector3(0f, -0.25f, 0f);
            floor.transform.localScale = new Vector3(20f, 0.5f, 20f);
            return floor;
        }

        static List<Rigidbody> BodiesOf(ActiveRagdoll ragdoll, SwordArmController arm)
        {
            var bodies = new List<Rigidbody>();
            foreach (var part in ragdoll.Parts) bodies.Add(part.Body);
            if (arm != null && arm.Sword != null) bodies.Add(arm.Sword.Body);
            return bodies;
        }

        static bool IsPartOf(Collider collider, GameObject character) =>
            collider != null && collider.transform.IsChildOf(character.transform);

        [UnityTest]
        public IEnumerator Puppet_Ragdoll_IsOutOfThePhysicsWorld_GoesWhereItIsPut_AndComesBackStanding()
        {
            Floor();
            var go = new GameObject("Puppet Candidate");
            var ragdoll = go.AddComponent<ActiveRagdoll>();
            var gait = go.AddComponent<ProceduralGait>();
            var arm = go.AddComponent<SwordArmController>();
            Assert.IsTrue(arm.EnsureInitialized());
            Physics.SyncTransforms();
            for (int i = 0; i < 60; i++) yield return new WaitForFixedUpdate();
            Assert.IsTrue(ragdoll.IsGrounded, "did not stand before the test proper");

            var bodies = BodiesOf(ragdoll, arm);
            Assert.AreEqual(14, bodies.Count, "13 bones and a sword");
            var above = ragdoll.Pelvis.position + Vector3.up * 3f;
            Assert.IsTrue(Physics.Raycast(above, Vector3.down, out var hit, 10f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
            Assert.IsTrue(IsPartOf(hit.collider, go), $"a ray from above should hit the simulated body, hit {hit.collider.name}");

            // --- puppet on, as a network client does it
            gait.enabled = false;
            arm.enabled = false;
            ragdoll.SetPuppet(true);
            Assert.IsTrue(ragdoll.IsPuppet);
            var positions = new List<Vector3>();
            foreach (var b in bodies)
            {
                Assert.IsTrue(b.isKinematic, $"{b.name} is not kinematic");
                Assert.IsFalse(b.detectCollisions, $"{b.name} still detects collisions");
                Assert.AreEqual(RigidbodyInterpolation.None, b.interpolation, $"{b.name} still interpolates");
                positions.Add(b.position);
            }

            // Nothing can touch it or see it: a ray goes through to the floor, and so does a ball.
            yield return new WaitForFixedUpdate();
            Assert.IsTrue(Physics.Raycast(above, Vector3.down, out hit, 10f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
            Assert.AreEqual("Floor", hit.collider.name, "a ray from above hit the puppet");
            Assert.AreEqual(0, Physics.OverlapSphere(ragdoll.Part(BodyPartId.Chest).Body.position, 0.4f, Physics.AllLayers, QueryTriggerInteraction.Ignore).Length,
                "an overlap query found the puppet");

            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ball.name = "Ball";
            ball.transform.localScale = Vector3.one * 0.3f;
            ball.transform.position = ragdoll.Part(BodyPartId.Head).Body.position + Vector3.up * 1.0f;
            var ballBody = ball.AddComponent<Rigidbody>();
            ballBody.mass = 5f;
            Physics.SyncTransforms();
            for (int i = 0; i < 120; i++) yield return new WaitForFixedUpdate();
            Assert.That(ballBody.position.y, Is.LessThan(0.2f), "the ball did not fall through the puppet to the floor");
            Assert.That(new Vector2(ballBody.position.x - positions[0].x, ballBody.position.z - positions[0].z).magnitude, Is.LessThan(0.1f),
                "the ball was pushed aside on its way down");
            for (int i = 0; i < bodies.Count; i++)
                Assert.AreEqual(positions[i], bodies[i].position, $"{bodies[i].name} moved while a puppet");
            ball.SetActive(false);
            Object.Destroy(ball);

            // It goes where it is put, at once, for whoever reads the Transform or the Rigidbody.
            var shift = new Vector3(2f, 0f, 1f);
            foreach (var b in bodies) RigidbodyPuppet.Pose(b, b.position + shift, b.rotation);
            for (int i = 0; i < bodies.Count; i++)
            {
                Assert.That(Vector3.Distance(bodies[i].position, positions[i] + shift), Is.LessThan(1e-4f));
                Assert.That(Vector3.Distance(bodies[i].transform.position, positions[i] + shift), Is.LessThan(1e-4f));
            }
            ragdoll.SetPuppetState(0.5f, limp: true, grounded: false, hasGround: true, groundHeight: 0.25f);
            Assert.IsTrue(ragdoll.IsLimp);
            Assert.IsFalse(ragdoll.IsGrounded);
            Assert.That(ragdoll.Strength, Is.EqualTo(0.5f).Within(1e-4f));
            Assert.That(ragdoll.GroundPoint.y, Is.EqualTo(0.25f).Within(1e-4f));
            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();
            for (int i = 0; i < bodies.Count; i++)
                Assert.That(Vector3.Distance(bodies[i].position, positions[i] + shift), Is.LessThan(1e-4f), $"{bodies[i].name} drifted");

            // --- puppet off: a simulated body again, standing where it was put
            ragdoll.SetPuppetState(1f, limp: false, grounded: true, hasGround: true, groundHeight: 0f);
            ragdoll.SetPuppet(false);
            gait.enabled = true;
            arm.enabled = true;
            foreach (var b in bodies)
            {
                Assert.IsFalse(b.isKinematic, $"{b.name} stayed kinematic");
                Assert.IsTrue(b.detectCollisions, $"{b.name} does not detect collisions again");
            }
            Assert.AreEqual(RigidbodyInterpolation.Interpolate, ragdoll.Pelvis.interpolation, "interpolation was not restored");
            float minHeight = float.MaxValue, maxHeight = float.MinValue;
            int grounded = 0, steps = 0;
            for (int i = 0; i < 180; i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
                if (i < 60) continue;
                steps++;
                if (ragdoll.IsGrounded) grounded++;
                minHeight = Mathf.Min(minHeight, ragdoll.Pelvis.position.y);
                maxHeight = Mathf.Max(maxHeight, ragdoll.Pelvis.position.y);
            }
            Debug.Log($"[TEST] puppet restored: pelvis height [{minHeight:F3}, {maxHeight:F3}], grounded {grounded}/{steps}, at {ragdoll.Pelvis.position}");
            Assert.AreEqual(steps, grounded, "not standing after being a puppet");
            Assert.That(minHeight, Is.GreaterThan(ragdoll.StandHeight - 0.05f));
            Assert.That(maxHeight, Is.LessThan(ragdoll.StandHeight + 0.05f));
            Assert.That(Vector3.Distance(ragdoll.Pelvis.position, positions[0] + shift), Is.LessThan(0.3f), "wandered off after being restored");
            above = ragdoll.Pelvis.position + Vector3.up * 3f;
            Assert.IsTrue(Physics.Raycast(above, Vector3.down, out hit, 10f, Physics.AllLayers, QueryTriggerInteraction.Ignore));
            Assert.IsTrue(IsPartOf(hit.collider, go), $"a ray from above should hit the restored body, hit {hit.collider.name}");
        }

        [UnityTest]
        public IEnumerator Puppet_LooseBody_DoesNotFallOrCollide_AndIsADynamicBodyAgainAfterwards()
        {
            Floor();
            var crate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            crate.name = "Crate";
            crate.transform.position = new Vector3(0f, 2f, 0f);
            var body = crate.AddComponent<Rigidbody>();
            body.interpolation = RigidbodyInterpolation.Interpolate;
            Physics.SyncTransforms();

            var state = RigidbodyPuppet.Enter(body);
            for (int i = 0; i < 30; i++) yield return new WaitForFixedUpdate();
            Assert.AreEqual(new Vector3(0f, 2f, 0f), body.position, "a puppet crate fell");
            Assert.IsFalse(Physics.Raycast(new Vector3(0f, 5f, 0f), Vector3.down, out var hit, 4f), "a ray hit the puppet crate");

            RigidbodyPuppet.Exit(body, state);
            Assert.IsFalse(body.isKinematic);
            Assert.IsTrue(body.detectCollisions);
            Assert.AreEqual(RigidbodyInterpolation.Interpolate, body.interpolation);
            for (int i = 0; i < 120; i++) yield return new WaitForFixedUpdate();
            Assert.That(body.position.y, Is.EqualTo(0.5f).Within(0.02f), "the restored crate did not fall onto the floor");
            Assert.IsTrue(Physics.Raycast(new Vector3(0f, 5f, 0f), Vector3.down, out hit, 10f));
            Assert.AreEqual("Crate", hit.collider.name);

            // Leaving a state that was never entered changes nothing.
            RigidbodyPuppet.Exit(body, default);
            Assert.IsFalse(body.isKinematic);
        }

        [UnityTest]
        public IEnumerator Health_Replica_ShowsWhatItIsTold_AndDecidesNothingItself()
        {
            Floor();
            var go = new GameObject("Replica");
            var ragdoll = go.AddComponent<ActiveRagdoll>();
            var health = go.AddComponent<Health>();
            health.RespawnDelay = 0.2f;
            Physics.SyncTransforms();
            int died = 0, revived = 0;
            var damage = new List<float>();
            health.Died += () => died++;
            health.Revived += () => revived++;
            health.Damaged += (hit, final) => damage.Add(final);
            yield return null;

            health.SetReplicaState(60f, 100f, false);
            Assert.IsTrue(health.IsReplica);
            Assert.AreEqual(60f, health.Current);
            Assert.AreEqual(0, died + revived);

            // A local hit is not the host's hit.
            var hitInfo = new HitInfo { Part = BodyPartId.Chest, Point = Vector3.up, Damage = 30f };
            Assert.AreEqual(0f, health.ApplyHit(in hitInfo));
            Assert.AreEqual(60f, health.Current);
            Assert.IsEmpty(damage);

            // The host's hit, announced: the event, no change of value.
            health.NotifyReplicaDamaged(in hitInfo, 30f);
            Assert.AreEqual(1, damage.Count);
            Assert.AreEqual(30f, damage[0]);
            Assert.AreEqual(60f, health.Current);

            health.SetReplicaState(0f, 100f, true);
            Assert.IsTrue(health.IsDead);
            Assert.AreEqual(1, died);
            Assert.IsTrue(ragdoll.Incapacitated);
            health.SetReplicaState(0f, 100f, true);
            Assert.AreEqual(1, died, "Died raised twice for one death");

            // It does not get up by itself (RespawnDelay is the host's business) or when asked to.
            for (int i = 0; i < 40; i++) yield return null;
            health.Revive();
            Assert.IsTrue(health.IsDead);
            Assert.AreEqual(0, revived);

            health.SetReplicaState(100f, 100f, false);
            Assert.IsFalse(health.IsDead);
            Assert.AreEqual(1, revived);
            Assert.IsFalse(ragdoll.Incapacitated);
            Assert.AreEqual(100f, health.Current);
        }
    }
}
