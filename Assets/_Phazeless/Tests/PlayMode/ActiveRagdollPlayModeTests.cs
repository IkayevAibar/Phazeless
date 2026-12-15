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
    /// PlayMode tests for the active ragdoll, the sword arm and Health. Every test builds its own
    /// small scene from code (floor box + characters), steps physics with WaitForFixedUpdate at
    /// 60 Hz and logs what it measured as "[TEST] ...".
    /// </summary>
    public partial class ActiveRagdollPlayModeTests
    {
        const float Dt = 1f / 60f;

        // Tightened with the balance rework (were 0.12 m and 15 degrees). Measured standing: pelvis 3 mm
        // above StandHeight (the feet press lightly on the ground), tilt under 1 degree.
        const float HeightTolerance = 0.05f;  // m, |pelvis height - StandHeight|
        const float MaxStandTiltDeg = 5f;     // pelvis up vs world up while standing
        const float SettleSeconds = 0.25f;    // ignored at the start of a standing window
        const float BestDamageFloor = 24f;    // base damage (before per-bone multipliers) the scripted cut must reach

        float _savedFixedDt, _savedCaptureDt;
        int _savedSolverIterations, _savedVelocityIterations;
        readonly List<GameObject> _created = new List<GameObject>();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedSolverIterations = Physics.defaultSolverIterations;
            _savedVelocityIterations = Physics.defaultSolverVelocityIterations;

            Time.fixedDeltaTime = Dt;
            // Opt-in fast mode for iterating (set PHAZELESS_TEST_FAST=1 before starting Unity): one physics
            // step per frame, as fast as the machine can go. The whole suite then takes seconds and gives
            // the same numbers on every run, so it says nothing about run-to-run variation. Off by default.
            _savedCaptureDt = Time.captureDeltaTime;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            Physics.defaultSolverIterations = 12;
            Physics.defaultSolverVelocityIterations = 4;

            // Floor: a thin box (like the sandbox) with its top at y = 0, big enough to walk on.
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.name = "Test Floor";
            floor.transform.position = new Vector3(0f, -0.25f, 0f);
            floor.transform.localScale = new Vector3(60f, 0.5f, 60f);
            _created.Add(floor);
            // Push the floor's position/scale into PhysX now. Physics.autoSyncTransforms is off, so a
            // collider created and moved this frame is still a 1 m cube at the origin for scene queries
            // until the next simulation step. ActiveRagdoll.ProbeGround runs its sphere cast in
            // FixedUpdate, before that sync: without this line the first test's character sees ground
            // at y = 0.5 and the hover launches it ~0.28 m into the air (see report).
            Physics.SyncTransforms();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var go in _created)
                if (go != null) Object.Destroy(go);
            _created.Clear();
            yield return null; // let the destroys happen before the next test's first physics step

            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            Physics.defaultSolverIterations = _savedSolverIterations;
            Physics.defaultSolverVelocityIterations = _savedVelocityIterations;
        }

        // ------------------------------------------------------------------ helpers

        GameObject MakeCharacter(string name, Vector3 position, float yaw, bool armed, bool health = false)
        {
            // Pose first: ActiveRagdoll.Awake builds the bones and reads the facing right away.
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            _created.Add(go);
            go.AddComponent<ActiveRagdoll>();
            go.AddComponent<ProceduralGait>();
            if (health) go.AddComponent<Health>();
            if (armed)
            {
                var sword = go.AddComponent<SwordArmController>();
                Assert.IsTrue(sword.EnsureInitialized(), "SwordArmController.EnsureInitialized returned false");
                Assert.IsNotNull(sword.Sword, "No sword after EnsureInitialized");
            }
            return go;
        }

        static float PelvisHeight(ActiveRagdoll r) => r.Pelvis.position.y; // floor top is y = 0
        static float PelvisTilt(ActiveRagdoll r) => Vector3.Angle(r.Pelvis.transform.up, Vector3.up);

        struct StandStats
        {
            public float MinHeight, MaxHeight, MaxTilt, SumHeight;
            public int Steps, GroundedSteps;
            public static StandStats New() => new StandStats { MinHeight = float.MaxValue, MaxHeight = float.MinValue };

            public void Add(ActiveRagdoll r)
            {
                float h = PelvisHeight(r);
                MinHeight = Mathf.Min(MinHeight, h);
                MaxHeight = Mathf.Max(MaxHeight, h);
                SumHeight += h;
                MaxTilt = Mathf.Max(MaxTilt, PelvisTilt(r));
                Steps++;
                if (r.IsGrounded) GroundedSteps++;
            }

            public override string ToString() =>
                $"pelvisHeight min {MinHeight:F3} max {MaxHeight:F3} mean {SumHeight / Mathf.Max(1, Steps):F3}, " +
                $"maxTilt {MaxTilt:F1} deg, grounded {GroundedSteps}/{Steps} steps";
        }

        static void AssertStanding(string label, ActiveRagdoll r, StandStats s)
        {
            Assert.AreEqual(s.Steps, s.GroundedSteps, $"{label}: not grounded on every step ({s})");
            Assert.That(s.MinHeight, Is.GreaterThan(r.StandHeight - HeightTolerance), $"{label}: pelvis sank ({s})");
            Assert.That(s.MaxHeight, Is.LessThan(r.StandHeight + HeightTolerance), $"{label}: pelvis rose ({s})");
            Assert.That(s.MaxTilt, Is.LessThan(MaxStandTiltDeg), $"{label}: pelvis tilted ({s})");
        }

        static int Steps(float seconds) => Mathf.RoundToInt(seconds / Dt);

        /// <summary>Smallest distance from points along the blade to any collider of <paramref name="target"/>.</summary>
        static float BladeDistance(Sword sword, GameObject target)
        {
            float best = float.MaxValue;
            foreach (var c in target.GetComponentsInChildren<Collider>())
            {
                for (int i = 0; i <= 6; i++)
                {
                    var p = sword.transform.TransformPoint(0f, 0f, Mathf.Lerp(0.12f, sword.Length, i / 6f));
                    float d = Vector3.Distance(p, c.ClosestPoint(p));
                    if (d < best) best = d;
                }
            }
            return best;
        }

        static float PelvisYaw(ActiveRagdoll r)
        {
            var f = r.Pelvis.transform.forward;
            return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg;
        }

        // ------------------------------------------------------------------ tests

        [UnityTest]
        public IEnumerator Unarmed_StandsUpright_For3Seconds()
        {
            var r = MakeCharacter("Unarmed", Vector3.zero, 0f, armed: false).GetComponent<ActiveRagdoll>();
            var stats = StandStats.New();
            int n = Steps(3f);
            for (int i = 0; i < n; i++)
            {
                yield return new WaitForFixedUpdate();
                if (i >= Steps(SettleSeconds)) stats.Add(r);
            }
            Debug.Log($"[TEST] Unarmed stand 3s: {stats}; final height {PelvisHeight(r):F3}, StandHeight {r.StandHeight}");
            AssertStanding("Unarmed", r, stats);
        }

        [UnityTest]
        public IEnumerator Armed_StandsInGuard_For3Seconds()
        {
            var go = MakeCharacter("Armed", Vector3.zero, 0f, armed: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var arm = go.GetComponent<SwordArmController>();
            var stats = StandStats.New();
            float minSwordY = float.MaxValue, minTipY = float.MaxValue;
            float maxH = float.MinValue, maxHAt = 0f;
            var trace = new System.Text.StringBuilder();
            int n = Steps(3f);
            for (int i = 0; i < n; i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
                if (i >= Steps(SettleSeconds)) stats.Add(r);
                minSwordY = Mathf.Min(minSwordY, arm.Sword.Body.worldCenterOfMass.y);
                minTipY = Mathf.Min(minTipY, arm.Sword.TipPosition.y);
                float h = PelvisHeight(r);
                if (h > maxH) { maxH = h; maxHAt = (i + 1) * Dt; }
                if (i < 90 ? i % 3 == 2 : i % 30 == 29)
                    trace.Append($" t={(i + 1) * Dt:F2}:h{h:F3}/vy{r.Pelvis.linearVelocity.y:F2}/tilt{PelvisTilt(r):F1}/{(r.IsGrounded ? "G" : "-")}" +
                                 $"/gp{r.GroundPoint.y:F2}/{arm.State}");
            }
            var sword = arm.Sword;
            Debug.Log($"[TEST] Armed guard trace (max pelvis height {maxH:F3} at t={maxHAt:F2}s):{trace}");
            Debug.Log($"[TEST] Armed guard 3s: {stats}; state {arm.State}; sword COM y {sword.Body.worldCenterOfMass.y:F3} " +
                      $"(min {minSwordY:F3}), tip y {sword.TipPosition.y:F3} (min {minTipY:F3}), " +
                      $"sword-hand dist {Vector3.Distance(sword.transform.position, r.Part(BodyPartId.LowerArmR).transform.TransformPoint(SwordBuilder.GripOnForearm)):F3}");

            AssertStanding("Armed", r, stats);
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Not in guard");
            Assert.IsTrue(sword != null && sword.Body != null, "Sword missing");
            Assert.That(minSwordY, Is.GreaterThan(0f), "Sword centre of mass went below the floor");
            Assert.That(minTipY, Is.GreaterThan(-0.05f), "Sword tip went through the floor");
        }

        [UnityTest]
        public IEnumerator Unarmed_WalksForward_AndStaysUp()
        {
            var r = MakeCharacter("Walker", Vector3.zero, 0f, armed: false).GetComponent<ActiveRagdoll>();
            // Short settle, then walk at the player's walk speed (PlayerController.WalkSpeed = 2.2).
            for (int i = 0; i < Steps(0.5f); i++) yield return new WaitForFixedUpdate();

            const float speed = 2.2f;
            var start = r.Pelvis.position;
            r.DesiredVelocity = Vector3.forward * speed;
            var stats = StandStats.New();
            float sumChest = 0f, maxChest = 0f;
            float sumTilt = 0f, maxPitch = float.MinValue, minPitch = float.MaxValue, maxLateral = 0f, maxSpeed = 0f;
            int n = Steps(3f);
            for (int i = 0; i < n; i++)
            {
                yield return new WaitForFixedUpdate();
                stats.Add(r);
                sumTilt += PelvisTilt(r);
                float chestTilt = Vector3.Angle(r.Part(BodyPartId.Chest).Body.transform.up, Vector3.up);
                sumChest += chestTilt;
                maxChest = Mathf.Max(maxChest, chestTilt);
                // Signed pitch: + = pelvis up leans forward (+Z).
                var up = r.Pelvis.transform.up;
                float pitch = Mathf.Atan2(up.z, up.y) * Mathf.Rad2Deg;
                maxPitch = Mathf.Max(maxPitch, pitch);
                minPitch = Mathf.Min(minPitch, pitch);
                maxLateral = Mathf.Max(maxLateral, Mathf.Abs(r.Pelvis.position.x - start.x));
                maxSpeed = Mathf.Max(maxSpeed, r.HorizontalVelocity.magnitude);
            }
            var end = r.Pelvis.position;
            var travel = end - start; travel.y = 0f;
            float forward = end.z - start.z;
            r.DesiredVelocity = Vector3.zero;

            Debug.Log($"[TEST] Walk 3s @ {speed} m/s: forward {forward:F2} m (ideal {speed * 3f:F1}), horizontal {travel.magnitude:F2} m, " +
                      $"max lateral drift {maxLateral:F2} m, final speed {r.HorizontalVelocity.magnitude:F2} max speed {maxSpeed:F2}; " +
                      $"{stats}; mean tilt {sumTilt / n:F1} deg, pitch range [{minPitch:F1}, {maxPitch:F1}] deg; " +
                      $"final height {PelvisHeight(r):F3}, final tilt {PelvisTilt(r):F1}; chest tilt mean {sumChest / n:F1} max {maxChest:F1} deg, " +
                      $"head height {r.Part(BodyPartId.Head).Body.position.y:F3}");

            Assert.That(forward, Is.GreaterThan(5.9f), "Walker too slow (ideal 6.6 m)");                               // measured 6.53
            Assert.That(maxLateral, Is.LessThan(0.3f), "Walker veered off its line");                                  // measured 0.01
            Assert.IsTrue(r.IsGrounded, "Walker not grounded at the end");
            Assert.That(PelvisHeight(r), Is.EqualTo(r.StandHeight).Within(HeightTolerance), "Walker pelvis height at the end");
            Assert.That(stats.MinHeight, Is.GreaterThan(r.StandHeight - 0.08f), "Walker pelvis dropped during the walk"); // measured 0.949
            // Upright, not folded forward (this used to average 47 degrees with peaks of 66).
            Assert.That(sumTilt / n, Is.LessThan(4f), "Walker pelvis leans (mean)");                                   // measured 1.3
            Assert.That(stats.MaxTilt, Is.LessThan(8f), "Walker pelvis leans (peak)");                                 // measured 3.0
            Assert.That(sumChest / n, Is.LessThan(10f), "Walker chest leans (mean)");                                  // measured 4.4
            Assert.That(maxChest, Is.LessThan(15f), "Walker chest leans (peak)");                                      // measured 5.8
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator ScriptedSwing_DamagesDummy()
        {
            var attackerGo = MakeCharacter("Attacker", Vector3.zero, 0f, armed: true);
            var dummyGo = MakeCharacter("Dummy", new Vector3(0f, 0f, 1.4f), 180f, armed: false, health: true);
            var attacker = attackerGo.GetComponent<ActiveRagdoll>();
            var arm = attackerGo.GetComponent<SwordArmController>();
            var dummy = dummyGo.GetComponent<Health>();
            var sword = arm.Sword;

            var hits = new List<string>();
            float bestDamage = 0f;
            sword.Hit += (hit, target, final) =>
            {
                hits.Add($"{hit.Part} dmg {hit.Damage:F1} final {final:F1} relSpeed {hit.Velocity.magnitude:F2} at t={Time.fixedTime:F2}");
                bestDamage = Mathf.Max(bestDamage, hit.Damage);
            };

            // Let both stand in guard for 1 s first.
            float settleMax = float.MinValue, dummySettleMax = float.MinValue;
            var dummyRagdoll = dummyGo.GetComponent<ActiveRagdoll>();
            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
                settleMax = Mathf.Max(settleMax, PelvisHeight(attacker));
                dummySettleMax = Mathf.Max(dummySettleMax, PelvisHeight(dummyRagdoll));
            }
            Debug.Log($"[TEST] Swing settle 1s: attacker (armed) max pelvis height {settleMax:F3}, dummy (unarmed) {dummySettleMax:F3}");
            float yaw0 = PelvisYaw(attacker);
            Debug.Log($"[TEST] Swing setup: dummy health {dummy.Current}, attacker height {PelvisHeight(attacker):F3}, " +
                      $"guard blade-dummy dist {BladeDistance(sword, dummyGo):F3}");

            // Press Attack until the controller is in Attack.
            int wait = 0;
            while (arm.State != SwordArmState.Attack && wait < 30)
            {
                arm.Submit(new SwordArmInput { Attack = true });
                yield return new WaitForFixedUpdate();
                wait++;
            }
            Assert.AreEqual(SwordArmState.Attack, arm.State, "Never entered Attack");

            int cutsDone = 0;
            float bestTip = 0f, worstTilt = 0f, worstYawDrift = 0f, lowest = float.MaxValue, highest = float.MinValue;
            // How the dummy takes the blow (it is hit by the blade and staggered by Health, nothing else).
            var dummyStart = dummyRagdoll.Pelvis.position;
            var dummyChest = dummyRagdoll.Part(BodyPartId.Chest).Body;
            float dummyTilt = 0f, dummyChestTilt = 0f, dummyPushed = 0f, dummyLowest = float.MaxValue, dummyMinStrength = 1f;
            for (int cut = 0; cut < 3 && hits.Count == 0; cut++)
            {
                float maxTip = 0f, minDist = float.MaxValue, maxTilt = 0f, maxYawDrift = 0f;
                for (int phase = 0; phase < 2; phase++)
                {
                    var aim = phase == 0 ? new Vector2(1f, 0.1f) : new Vector2(-1f, -0.2f);
                    for (int i = 0; i < Steps(0.6f); i++)
                    {
                        arm.Submit(new SwordArmInput { Attack = true });
                        arm.AimTarget = aim;
                        yield return new WaitForFixedUpdate();
                        maxTip = Mathf.Max(maxTip, sword.TipVelocity.magnitude);
                        minDist = Mathf.Min(minDist, BladeDistance(sword, dummyGo));
                        maxTilt = Mathf.Max(maxTilt, PelvisTilt(attacker));
                        maxYawDrift = Mathf.Max(maxYawDrift, Mathf.Abs(Mathf.DeltaAngle(yaw0, PelvisYaw(attacker))));
                        lowest = Mathf.Min(lowest, PelvisHeight(attacker));
                        highest = Mathf.Max(highest, PelvisHeight(attacker));
                        dummyTilt = Mathf.Max(dummyTilt, PelvisTilt(dummyRagdoll));
                        dummyChestTilt = Mathf.Max(dummyChestTilt, Vector3.Angle(dummyChest.transform.up, Vector3.up));
                        var pushed = dummyRagdoll.Pelvis.position - dummyStart; pushed.y = 0f;
                        dummyPushed = Mathf.Max(dummyPushed, pushed.magnitude);
                        dummyLowest = Mathf.Min(dummyLowest, PelvisHeight(dummyRagdoll));
                        dummyMinStrength = Mathf.Min(dummyMinStrength, dummyRagdoll.Strength);
                    }
                }
                cutsDone++;
                bestTip = Mathf.Max(bestTip, maxTip);
                worstTilt = Mathf.Max(worstTilt, maxTilt);
                worstYawDrift = Mathf.Max(worstYawDrift, maxYawDrift);
                Debug.Log($"[TEST] Cut {cut + 1}: max tip speed {maxTip:F2} m/s, min blade-dummy dist {minDist:F3} m, " +
                          $"hits {hits.Count}, dummy health {dummy.Current:F1}, attacker max tilt {maxTilt:F1} deg, " +
                          $"max yaw drift {maxYawDrift:F1} deg, state {arm.State}, aim {arm.Aim}");
            }
            foreach (var h in hits) Debug.Log($"[TEST] Hit: {h}");
            Debug.Log($"[TEST] Swing result after {cutsDone} cut(s): dummy health {dummy.Current:F1}/{dummy.MaxHealth}, " +
                      $"hits {hits.Count}, dummy dead {dummy.IsDead}");

            Debug.Log($"[TEST] Swing attacker: best tip speed {bestTip:F2} m/s, best hit base damage {bestDamage:F1}, max tilt {worstTilt:F1} deg, " +
                      $"max yaw drift {worstYawDrift:F1} deg, pelvis height [{lowest:F3}, {highest:F3}]");

            Debug.Log($"[TEST] Swing dummy reaction: max pelvis tilt {dummyTilt:F1} deg, max chest tilt {dummyChestTilt:F1} deg, pushed {dummyPushed:F2} m, " +
                      $"lowest pelvis {dummyLowest:F3}, lowest strength {dummyMinStrength:F2}");

            Assert.That(hits.Count, Is.GreaterThan(0), "Sword.Hit never fired");
            Assert.That(dummy.Current, Is.LessThan(dummy.MaxHealth), "Dummy health did not drop");
            // The cut itself must not have got weaker with the balance rework (before: tip 15 - 19 m/s,
            // 24 - 40 base damage for a good cut), and the attacker must stand through it.
            Assert.That(bestTip, Is.GreaterThan(14f), "Blade tip slower than before");                                 // measured 18.2
            Assert.That(bestDamage, Is.GreaterThan(BestDamageFloor), "The best hit of the cut was a weak one");        // measured 39.1
            Assert.That(worstTilt, Is.LessThan(8f), "Attacker tipped while swinging");                                 // measured 2.5
            Assert.That(worstYawDrift, Is.LessThan(30f), "The swing turned the attacker instead of the blade");        // measured 12.6
            Assert.That(lowest, Is.GreaterThan(attacker.StandHeight - HeightTolerance), "Attacker sank while swinging");
            Assert.That(highest, Is.LessThan(attacker.StandHeight + HeightTolerance), "Attacker rose while swinging");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator NoDamage_OutsideAttack()
        {
            var attackerGo = MakeCharacter("Attacker", Vector3.zero, 0f, armed: true);
            var dummyGo = MakeCharacter("Dummy", new Vector3(0f, 0f, 1.4f), 180f, armed: false, health: true);
            var arm = attackerGo.GetComponent<SwordArmController>();
            var dummy = dummyGo.GetComponent<Health>();
            var sword = arm.Sword;
            Assert.IsTrue(arm.DamageOnlyWhileAttacking, "DamageOnlyWhileAttacking default changed");

            int hits = 0;
            sword.Hit += (_, __, ___) => hits++;
            var spy = sword.gameObject.AddComponent<SwordContactSpy>();
            spy.Target = dummy;
            float minDist = float.MaxValue, maxTip = 0f;
            int canDamageSteps = 0, blockSteps = 0;
            int n = Steps(3f);
            for (int i = 0; i < n; i++)
            {
                // Block on for 0.5 s, off for 0.5 s, ...
                bool block = (i / Steps(0.5f)) % 2 == 1;
                arm.Submit(new SwordArmInput { Block = block });
                yield return new WaitForFixedUpdate();
                if (sword.CanDamage) canDamageSteps++;
                if (arm.State == SwordArmState.Block) blockSteps++;
                minDist = Mathf.Min(minDist, BladeDistance(sword, dummyGo));
                maxTip = Mathf.Max(maxTip, sword.TipVelocity.magnitude);
            }
            Debug.Log($"[TEST] No-attack 3s: dummy health {dummy.Current:F1}/{dummy.MaxHealth}, hits {hits}, " +
                      $"CanDamage steps {canDamageSteps}/{n}, Block-state steps {blockSteps}, " +
                      $"min blade centre-line-dummy dist {minDist:F3} m, blade-dummy contact callbacks {spy.Contacts} " +
                      $"(max impulse {spy.MaxImpulse:F3} N*s), max tip speed {maxTip:F2} m/s");

            Assert.That(blockSteps, Is.GreaterThan(0), "Block never engaged");
            Assert.AreEqual(0, canDamageSteps, "Sword.CanDamage was true outside an attack");
            Assert.AreEqual(0, hits, "Sword.Hit fired outside an attack");
            Assert.AreEqual(dummy.MaxHealth, dummy.Current, "Dummy took damage outside an attack");
        }

        [UnityTest]
        public IEnumerator Death_GoesLimp_ThenRespawns()
        {
            var go = MakeCharacter("Victim", Vector3.zero, 0f, armed: false, health: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var health = go.GetComponent<Health>();
            health.RespawnDelay = 0.5f; // read by Die(), so before the hit

            for (int i = 0; i < Steps(0.5f); i++) yield return new WaitForFixedUpdate();

            int died = 0, revived = 0;
            health.Died += () => died++;
            health.Revived += () => revived++;
            float final = health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 1000f, Point = r.Pelvis.position });
            float hitTime = Time.time;

            Debug.Log($"[TEST] Death: final damage {final:F1}, IsDead {health.IsDead}, IsLimp {r.IsLimp}, current {health.Current}");
            Assert.IsTrue(health.IsDead, "Not dead after a large hit");
            Assert.IsTrue(r.IsLimp, "Not limp after dying");
            Assert.AreEqual(1, died);

            // Wait up to 2 s of game time (Health counts down in Update with Time.deltaTime).
            float minHeight = float.MaxValue;
            float revivedAfter = -1f;
            int steps = 0;
            while (steps < Steps(2f))
            {
                yield return new WaitForFixedUpdate();
                steps++;
                minHeight = Mathf.Min(minHeight, PelvisHeight(r));
                if (revivedAfter < 0f && !health.IsDead) revivedAfter = Time.time - hitTime;
                if (revivedAfter >= 0f) break;
            }
            Debug.Log($"[TEST] Respawn: revived after {revivedAfter:F2} s (delay 0.5), IsDead {health.IsDead}, IsLimp {r.IsLimp}, " +
                      $"health {health.Current}/{health.MaxHealth}, revived events {revived}, min pelvis height while dead {minHeight:F3}");

            Assert.IsFalse(health.IsDead, "Did not revive within 2 s");
            Assert.IsFalse(r.IsLimp, "Still limp after revive");
            Assert.AreEqual(health.MaxHealth, health.Current, "Health not full after revive");
            Assert.AreEqual(1, revived);
            Assert.That(revivedAfter, Is.GreaterThanOrEqualTo(0.45f), "Revived before RespawnDelay");

            // Informational only: where the body is a little later.
            for (int i = 0; i < Steps(3f); i++) yield return new WaitForFixedUpdate();
            Debug.Log($"[TEST] Respawn +3s: pelvis height {PelvisHeight(r):F3}, tilt {PelvisTilt(r):F1} deg, grounded {r.IsGrounded}, strength {r.Strength:F2}");
        }

        [UnityTest]
        public IEnumerator KnockedDown_GetsBackUp_InGuard()
        {
            var go = MakeCharacter("Knocked", Vector3.zero, 0f, armed: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var arm = go.GetComponent<SwordArmController>();

            float settleMax = float.MinValue;
            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
                settleMax = Mathf.Max(settleMax, PelvisHeight(r));
            }
            Debug.Log($"[TEST] Knockdown settle 1s (armed, spawned fresh): max pelvis height {settleMax:F3}, now {PelvisHeight(r):F3}");
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Not in guard before knockdown");

            r.SetLimp(true, 1.5f);
            float minHeight = float.MaxValue, maxTilt = 0f;
            bool sawDisabled = false;
            float upAt = -1f; // first time back within tolerance and not limp
            var trace = new System.Text.StringBuilder();
            int n = Steps(5f);
            for (int i = 0; i < n; i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
                float h = PelvisHeight(r);
                minHeight = Mathf.Min(minHeight, h);
                maxTilt = Mathf.Max(maxTilt, PelvisTilt(r));
                if (arm.State == SwordArmState.Disabled) sawDisabled = true;
                if (upAt < 0f && !r.IsLimp && Mathf.Abs(h - r.StandHeight) < HeightTolerance && PelvisTilt(r) < MaxStandTiltDeg)
                    upAt = (i + 1) * Dt;
                if (i % 30 == 29)
                    trace.Append($" t={(i + 1) * Dt:F1}:h{h:F2}/tilt{PelvisTilt(r):F0}/s{r.Strength:F2}/{(r.IsGrounded ? "G" : "-")}/{arm.State}");
            }
            Debug.Log($"[TEST] Knockdown trace:{trace}");
            Debug.Log($"[TEST] Knockdown 1.5s then 5s total: min pelvis height {minHeight:F3}, max tilt {maxTilt:F1} deg, " +
                      $"saw Disabled {sawDisabled}, first upright at {upAt:F2} s; final height {PelvisHeight(r):F3}, " +
                      $"tilt {PelvisTilt(r):F1}, limp {r.IsLimp}, strength {r.Strength:F2}, grounded {r.IsGrounded}, state {arm.State}");

            Assert.IsTrue(sawDisabled, "Arm never went Disabled while limp");
            Assert.That(minHeight, Is.LessThan(r.StandHeight - 0.3f), "Never actually fell down");
            Assert.IsFalse(r.IsLimp, "Still limp");
            Assert.IsTrue(r.IsGrounded, "Not grounded at the end");
            Assert.That(PelvisHeight(r), Is.EqualTo(r.StandHeight).Within(HeightTolerance), "Pelvis not back at stand height");
            Assert.That(PelvisTilt(r), Is.LessThan(MaxStandTiltDeg), "Pelvis not upright at the end");
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Sword arm not back in Guard");
        }

        [UnityTest]
        public IEnumerator Dead_StaysDown_WhateverSetLimpSays_UntilRevived()
        {
            var go = MakeCharacter("Corpse", Vector3.zero, 0f, armed: true, health: true);
            var r = go.GetComponent<ActiveRagdoll>();
            var arm = go.GetComponent<SwordArmController>();
            var health = go.GetComponent<Health>();
            Assert.AreEqual(0f, health.RespawnDelay, "RespawnDelay default changed");

            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }
            health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 1000f, Point = r.Pelvis.position });
            Assert.IsTrue(health.IsDead, "Not dead after a large hit");
            Assert.IsTrue(r.IsLimp, "Not limp after dying");

            // Let the body fall.
            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }

            // Everything that used to stand a dead body back up.
            r.SetLimp(false);
            Assert.IsTrue(r.IsLimp, "SetLimp(false) made a dead body not limp");
            r.SetLimp(!r.IsLimp); // PlayerController's R debug toggle
            Assert.IsTrue(r.IsLimp, "The limp toggle made a dead body not limp");
            r.SetLimp(true, 0.2f); // a timed knockdown that runs out

            bool alwaysLimp = true;
            float maxStrength = 0f, maxHeight = float.MinValue;
            int canDamageSteps = 0, notDisabledSteps = 0;
            for (int i = 0; i < Steps(2f); i++) // longer than RecoverTime
            {
                arm.Submit(new SwordArmInput { Attack = true });
                yield return new WaitForFixedUpdate();
                alwaysLimp &= r.IsLimp;
                maxStrength = Mathf.Max(maxStrength, r.Strength);
                maxHeight = Mathf.Max(maxHeight, PelvisHeight(r));
                if (arm.Sword.CanDamage) canDamageSteps++;
                if (arm.State != SwordArmState.Disabled) notDisabledSteps++;
            }
            Debug.Log($"[TEST] Dead 2s after SetLimp(false)/toggle/timed limp: always limp {alwaysLimp}, max strength {maxStrength:F3}, " +
                      $"max pelvis height {maxHeight:F3}, CanDamage steps {canDamageSteps}, non-Disabled arm steps {notDisabledSteps}");

            Assert.IsTrue(alwaysLimp, "Dead body stopped being limp");
            Assert.That(maxStrength, Is.LessThan(0.01f), "Dead body regained strength");
            Assert.That(maxHeight, Is.LessThan(r.StandHeight - 0.3f), "Dead body got up");
            Assert.AreEqual(0, canDamageSteps, "A dead wielder's sword could deal damage");
            Assert.AreEqual(0, notDisabledSteps, "A dead wielder's sword arm left Disabled");

            health.Revive();
            Assert.IsFalse(health.IsDead, "Still dead after Revive");
            Assert.IsFalse(r.IsLimp, "Still limp after Revive");
            for (int i = 0; i < Steps(5f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }
            Debug.Log($"[TEST] Revived +5s: pelvis height {PelvisHeight(r):F3}, tilt {PelvisTilt(r):F1} deg, strength {r.Strength:F2}, " +
                      $"grounded {r.IsGrounded}, state {arm.State}");
            Assert.That(r.Strength, Is.GreaterThan(0.99f), "Strength did not come back after Revive");
            Assert.IsTrue(r.IsGrounded, "Not grounded after Revive");
            Assert.That(PelvisHeight(r), Is.EqualTo(r.StandHeight).Within(HeightTolerance), "Did not stand up after Revive");
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Sword arm not back in Guard after Revive");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator HoldingAttack_WithoutAimChange_DoesNoDamage()
        {
            var attackerGo = MakeCharacter("Attacker", Vector3.zero, 0f, armed: true);
            var dummyGo = MakeCharacter("Dummy", new Vector3(0f, 0f, 1.4f), 180f, armed: false, health: true);
            var arm = attackerGo.GetComponent<SwordArmController>();
            var dummy = dummyGo.GetComponent<Health>();
            var sword = arm.Sword;

            var hits = new List<string>();
            float pressTime = 0f;
            var dummyRagdoll = dummyGo.GetComponent<ActiveRagdoll>();
            sword.Hit += (hit, target, final) =>
            {
                var part = dummyRagdoll.Part(hit.Part).Body;
                hits.Add($"{hit.Part} final {final:F1} relSpeed {hit.Velocity.magnitude:F2} at {Time.fixedTime - pressTime:F2} s after the press; " +
                         $"blade point vel {sword.PointVelocityBeforeStep(hit.Point).magnitude:F2}, bone point vel " +
                         $"{dummyRagdoll.Part(hit.Part).PointVelocityBeforeStep(hit.Point).magnitude:F2} (live {part.GetPointVelocity(hit.Point).magnitude:F2}), " +
                         $"point {hit.Point}, dummy pelvis h {PelvisHeight(dummyRagdoll):F2} tilt {PelvisTilt(dummyRagdoll):F0}, state {arm.State}");
            };
            var spy = sword.gameObject.AddComponent<SwordContactSpy>();
            spy.Target = dummy;

            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Not in guard before the press");
            pressTime = Time.fixedTime;

            float maxTip = 0f, minDist = float.MaxValue, firstCanDamage = -1f;
            float maxDummyHeight = float.MinValue;
            int attackSteps = 0;
            var trace = new System.Text.StringBuilder();
            for (int i = 0; i < Steps(2f); i++)
            {
                arm.Submit(new SwordArmInput { Attack = true }); // no AimDelta, AimTarget untouched
                yield return new WaitForFixedUpdate();
                if (arm.State == SwordArmState.Attack) attackSteps++;
                if (firstCanDamage < 0f && sword.CanDamage) firstCanDamage = (i + 1) * Dt;
                maxTip = Mathf.Max(maxTip, sword.TipVelocity.magnitude);
                minDist = Mathf.Min(minDist, BladeDistance(sword, dummyGo));
                maxDummyHeight = Mathf.Max(maxDummyHeight, PelvisHeight(dummyRagdoll));
                if (i % 6 == 5)
                    trace.Append($" t={(i + 1) * Dt:F2}:tip{sword.TipVelocity.magnitude:F1}/tipY{sword.TipPosition.y:F2}" +
                                 $"/d{BladeDistance(sword, dummyGo):F3}/dh{PelvisHeight(dummyRagdoll):F2}/dgp{dummyRagdoll.GroundPoint.y:F2}" +
                                 $"/dTilt{PelvisTilt(dummyRagdoll):F0}" +
                                 $"/footL{dummyRagdoll.Part(BodyPartId.FootL).Body.linearVelocity.magnitude:F1}/{(sword.CanDamage ? "D" : "-")}");
            }
            Debug.Log($"[TEST] Hold Attack trace:{trace}");
            foreach (var h in hits) Debug.Log($"[TEST] Hit while only holding Attack: {h}");
            Debug.Log($"[TEST] Hold Attack 2s, no aim: dummy health {dummy.Current:F1}/{dummy.MaxHealth}, hits {hits.Count}, " +
                      $"Attack-state steps {attackSteps}/{Steps(2f)}, CanDamage first at {firstCanDamage:F2} s, max tip speed {maxTip:F2} m/s, " +
                      $"min blade-dummy dist {minDist:F3} m, contact callbacks {spy.Contacts} (max impulse {spy.MaxImpulse:F3} N*s), aim {arm.Aim}, " +
                      $"dummy max pelvis height {maxDummyHeight:F3}");

            Assert.AreEqual(SwordArmState.Attack, arm.State, "Not in Attack while holding Attack");
            // The dummy's ground probe must not take the attacker's blade for ground (it used to stand on it).
            Assert.That(maxDummyHeight, Is.LessThan(dummyRagdoll.StandHeight + HeightTolerance), "Dummy was lifted onto the blade");
            Assert.AreEqual(0, hits.Count, "Pressing Attack alone was a damaging blow");
            Assert.AreEqual(dummy.MaxHealth, dummy.Current, "Dummy took damage from pressing Attack alone");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator Attack_IsReleased_WhenSubmitStops()
        {
            var go = MakeCharacter("Abandoned", Vector3.zero, 0f, armed: true);
            var arm = go.GetComponent<SwordArmController>();
            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Not in guard before the press");

            arm.Submit(new SwordArmInput { Attack = true }); // once, then never again
            yield return new WaitForFixedUpdate();
            Assert.AreEqual(SwordArmState.Attack, arm.State, "One Submit(Attack) did not enter Attack");

            int limit = Mathf.CeilToInt(arm.InputTimeout / Dt) + 5;
            int steps = 0;
            while (arm.State == SwordArmState.Attack && steps < limit)
            {
                yield return new WaitForFixedUpdate();
                steps++;
            }
            Debug.Log($"[TEST] Input timeout {arm.InputTimeout} s: left Attack {steps} steps ({steps * Dt:F3} s) after the first Attack step, " +
                      $"state {arm.State}");

            Assert.AreEqual(SwordArmState.Guard, arm.State, $"Still attacking {steps} steps after the last Submit");
            Assert.That(steps, Is.GreaterThanOrEqualTo(Steps(arm.InputTimeout) - 2), "Released well before InputTimeout");
        }

        [UnityTest, InCombatMode(CombatMode.FreeAim)]
        public IEnumerator AimTarget_SetWithAttackPress_IsKept()
        {
            var go = MakeCharacter("Aimer", Vector3.zero, 0f, armed: true);
            var arm = go.GetComponent<SwordArmController>();
            for (int i = 0; i < Steps(1f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Not in guard before the press");

            var aim = new Vector2(0.8f, 0.5f);
            arm.Submit(new SwordArmInput { Attack = true });
            arm.AimTarget = aim;
            yield return new WaitForFixedUpdate();
            Assert.AreEqual(SwordArmState.Attack, arm.State, "Did not enter Attack");
            var kept = arm.AimTarget;
            for (int i = 0; i < 10; i++)
            {
                arm.Submit(new SwordArmInput { Attack = true });
                yield return new WaitForFixedUpdate();
            }
            Debug.Log($"[TEST] AimTarget set with the press: target {kept} (wanted {aim}), aim after 10 steps {arm.Aim}");
            Assert.That(Vector2.Distance(kept, aim), Is.LessThan(1e-4f), "AimTarget set together with the press was overwritten");
            Assert.That(Vector2.Distance(arm.AimTarget, aim), Is.LessThan(1e-4f), "AimTarget did not stay where it was set");
            Assert.That(arm.Aim.x, Is.GreaterThan(arm.AttackStartAim.x + 0.5f), "Aim did not move towards the AimTarget");

            // An AimTarget set before the previous physics step still gives way to AttackStartAim.
            for (int i = 0; i < Steps(0.5f); i++)
            {
                arm.Submit(new SwordArmInput());
                yield return new WaitForFixedUpdate();
            }
            Assert.AreEqual(SwordArmState.Guard, arm.State, "Did not go back to guard");
            arm.AimTarget = aim;
            arm.Submit(new SwordArmInput());
            yield return new WaitForFixedUpdate();
            arm.Submit(new SwordArmInput { Attack = true });
            yield return new WaitForFixedUpdate();
            Assert.AreEqual(SwordArmState.Attack, arm.State, "Did not enter Attack the second time");
            Assert.That(Vector2.Distance(arm.AimTarget, arm.AttackStartAim), Is.LessThan(1e-4f),
                "A stale AimTarget was not reset to AttackStartAim");
        }

        [UnityTest]
        public IEnumerator Health_MaxHealthSetRightAfterAddComponent_IsTheStartingHealth()
        {
            var go = MakeCharacter("Tough", Vector3.zero, 0f, armed: false);
            var health = go.AddComponent<Health>();
            health.MaxHealth = 200f;
            Assert.AreEqual(200f, health.Current, "Current did not follow MaxHealth set after AddComponent");

            yield return new WaitForFixedUpdate();
            yield return null;
            Assert.AreEqual(200f, health.Current, "Current changed by itself");

            float final = health.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Damage = 10f, Point = go.transform.position });
            Assert.AreEqual(10f, final, 1e-4f, "Chest multiplier changed");
            Assert.AreEqual(190f, health.Current, 1e-4f, "Hit not taken off MaxHealth");
            health.MaxHealth = 300f;
            Assert.AreEqual(190f, health.Current, 1e-4f, "Changing MaxHealth after a hit changed Current");
            health.Revive();
            Assert.AreEqual(300f, health.Current, 1e-4f, "Revive did not restore MaxHealth");
        }

        [UnityTest]
        public IEnumerator Attachments_CleanUp_WhenDestroyed()
        {
            var go = MakeCharacter("Disarmed", Vector3.zero, 0f, armed: false);
            var r = go.GetComponent<ActiveRagdoll>();
            float mass0 = r.TotalMass;

            var arm = go.AddComponent<SwordArmController>();
            Assert.IsTrue(arm.EnsureInitialized());
            Assert.AreEqual(mass0 + SwordBuilder.Mass, r.TotalMass, 1e-4f, "Sword not added to TotalMass");
            var swordGo = arm.Sword.gameObject;
            Object.Destroy(arm);
            yield return null;
            yield return null;
            Assert.IsTrue(swordGo == null, "Sword object outlived its SwordArmController");
            Assert.AreEqual(mass0, r.TotalMass, 1e-4f, "Sword mass still in TotalMass after the arm was destroyed");

            // Unregistering a body that is already destroyed still takes its mass off.
            var extra = new GameObject("Extra attachment");
            _created.Add(extra);
            var rb = extra.AddComponent<Rigidbody>();
            rb.mass = 2f;
            extra.AddComponent<BoxCollider>();
            r.RegisterAttachment(rb);
            Assert.AreEqual(mass0 + 2f, r.TotalMass, 1e-4f);
            Object.Destroy(extra);
            yield return null;
            Assert.IsTrue(rb == null, "Extra attachment not destroyed");
            r.UnregisterAttachment(rb);
            Assert.AreEqual(mass0, r.TotalMass, 1e-4f, "Destroyed attachment's mass not taken off");
            yield return new WaitForFixedUpdate();
        }
    }

    /// <summary>Test-only: counts the sword's collision callbacks against one target's bones.</summary>
    public class SwordContactSpy : MonoBehaviour
    {
        public Health Target;
        public int Contacts;
        public float MaxImpulse;

        void OnCollisionEnter(Collision c) => Count(c);
        void OnCollisionStay(Collision c) => Count(c);

        void Count(Collision c)
        {
            if (Target == null || c.collider == null || c.collider.GetComponentInParent<Health>() != Target) return;
            Contacts++;
            MaxImpulse = Mathf.Max(MaxImpulse, c.impulse.magnitude);
        }
    }
}
