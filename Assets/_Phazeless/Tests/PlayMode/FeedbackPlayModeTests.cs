using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.CameraRig;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Duel;
using Phazeless.Feedback;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Sounds, particles and the camera's kick: the switches, the caps, and that none of it has a
    /// hand in the game. (That every kind of event makes its effect, on every peer:
    /// DungeonCoopPlayModeTests.Feedback.)
    /// </summary>
    public class FeedbackPlayModeTests
    {
        const float Dt = 1f / 60f;
        float _savedFixedDt, _savedCaptureDt;
        Scene _home;
        readonly List<Scene> _scenes = new List<Scene>();
        readonly List<Object> _made = new List<Object>();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _savedFixedDt = Time.fixedDeltaTime;
            _savedCaptureDt = Time.captureDeltaTime;
            Time.fixedDeltaTime = Dt;
            if (System.Environment.GetEnvironmentVariable("PHAZELESS_TEST_FAST") == "1") Time.captureDeltaTime = Dt;
            FeedbackHub.PresentInBatchMode = true;
            _home = SceneManager.GetActiveScene();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            FeedbackHub.PresentInBatchMode = false;
            SceneManager.SetActiveScene(_home);
            foreach (var o in _made) if (o != null) Object.Destroy(o);
            _made.Clear();
            foreach (var s in _scenes) if (s.IsValid() && s.isLoaded) yield return SceneManager.UnloadSceneAsync(s);
            _scenes.Clear();
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            yield return null;
        }

        T Made<T>(T o) where T : Object { _made.Add(o); return o; }

        FeedbackSettings Settings(float volume = 0.8f, bool effects = true, float kick = 1f, int voices = 24)
        {
            var s = Made(ScriptableObject.CreateInstance<FeedbackSettings>());
            s.MasterVolume = volume;
            s.Effects = effects;
            s.KickStrength = kick;
            s.Voices = voices;
            return s;
        }

        /// <summary>Two bodies with swords on a floor, a camera on one of them if wanted, and a hub.</summary>
        (Health player, Health other, FeedbackHub hub, List<FeedbackEvent> events) Stage(FeedbackSettings settings, bool camera = false)
        {
            var floor = Made(GameObject.CreatePrimitive(PrimitiveType.Cube));
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(40f, 1f, 40f);
            Health Body(string name, Vector3 at)
            {
                var go = Made(new GameObject(name));
                go.transform.position = at;
                go.AddComponent<ActiveRagdoll>();
                go.AddComponent<ProceduralGait>();
                var h = go.AddComponent<Health>();
                h.MaxHealth = 1e6f;
                go.AddComponent<SwordArmController>().Equip(Loadout.Sword);
                return h;
            }
            var player = Body("Feedback Player", Vector3.zero);
            player.Faction = Faction.Players;
            var other = Body("Feedback Other", new Vector3(0f, 0f, 3f));
            Physics.SyncTransforms();
            FollowCamera follow = null;
            if (camera)
            {
                var go = Made(new GameObject("Feedback Camera"));
                go.AddComponent<Camera>();
                follow = go.AddComponent<FollowCamera>();
                follow.Target = player.Ragdoll.Pelvis.transform;
            }
            var hub = FeedbackHub.Make(_home, follow);
            Made(hub.gameObject);
            hub.Settings = settings;
            var events = new List<FeedbackEvent>();
            hub.Happened += events.Add;
            return (player, other, hub, events);
        }

        IEnumerator ClearStage()
        {
            foreach (var o in _made)
                if (o is GameObject go && go != null) { go.SetActive(false); Object.Destroy(go); }
            _made.Clear();
            yield return null;
        }

        static void Strike(Health target, float damage, GameObject by = null)
        {
            var hit = new HitInfo { Part = BodyPartId.Chest, Point = target.Ragdoll.Part(BodyPartId.Chest).transform.position, Damage = damage, Cutting = damage, Attacker = by };
            target.ApplyHit(in hit);
        }

        static ClashInfo Steel(Vector3 at, float speed = 12f) => new ClashInfo { Point = at, Speed = speed };
        static Sword SwordOf(Health h) => h.GetComponent<SwordArmController>().Sword;

        static IEnumerator Frames(int n)
        {
            for (int i = 0; i < n; i++) yield return null;
        }

        [Test]
        public void Feedback_TheAsset_SaysWhatTheCodeSays_AndTheCommandLineTurnsThingsOff()
        {
            var asset = Resources.Load<FeedbackSettings>(FeedbackSettings.ResourcePath);
            Assert.IsNotNull(asset, "the settings asset");
            var code = Settings();
            Assert.AreEqual((code.MasterVolume, code.Effects, code.KickStrength, code.Voices), (asset.MasterVolume, asset.Effects, asset.KickStrength, asset.Voices));
            Assert.AreNotSame(asset, FeedbackSettings.Active, "the asset itself is in use: the game could write into it");

            code.Apply(new[] { "game" });
            Assert.AreEqual((0.8f, true), (code.MasterVolume, code.Effects));
            code.Apply(new[] { "game", "-phazelessMute" });
            Assert.AreEqual((0f, true), (code.MasterVolume, code.Effects));
            code = Settings();
            code.Apply(new[] { "game", "-phazelessNoEffects" });
            Assert.AreEqual((0.8f, false), (code.MasterVolume, code.Effects));
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_TheSwitches_SilenceAndHide_AndTheEventsAreStillTold()
        {
            foreach (var (volume, effects) in new[] { (0.8f, true), (0f, true), (0.8f, false), (0f, false) })
            {
                string what = $"volume {volume}, effects {effects}";
                var (player, other, hub, events) = Stage(Settings(volume, effects), camera: true);
                yield return Frames(20);
                events.Clear();
                Strike(player, 30f, other.gameObject);
                SwordOf(other).NotifyReplicaClash(Steel(Vector3.up));
                yield return Frames(2);
                var both = new[] { events.Single(e => e.Sound == SoundKind.FleshCut), events.Single(e => e.Sound == SoundKind.BladeOnBlade) };
                foreach (var e in both)
                {
                    Assert.AreEqual(volume > 0f, e.Heard, $"{what}: {e.Sound} heard");
                    Assert.AreEqual(effects, e.Emitted > 0, $"{what}: {e.Sound} seen");
                }
                Assert.AreEqual(volume > 0f, hub.Voices != null, what);
                Assert.AreEqual(effects, hub.Particles != null, what);
                Assert.AreEqual(effects, hub.Kick != null && hub.Kick.Kicks == 1, what);
                if (effects) Assert.That(hub.Particles.Alive(ParticleKind.Sparks), Is.GreaterThan(5), "no sparks in the air");
                yield return ClearStage();
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_InBatchMode_NothingIsMade_ButTheEventsAreTold()
        {
            if (!Application.isBatchMode) Assert.Ignore("not in batch mode");
            FeedbackHub.PresentInBatchMode = false;
            var (player, other, hub, events) = Stage(Settings(), camera: true);
            yield return Frames(20);
            Strike(player, 30f, other.gameObject);
            yield return Frames(2);
            Assert.AreEqual(1, events.Count(e => e.Sound == SoundKind.FleshCut));
            Assert.IsNull(hub.Voices);
            Assert.IsNull(hub.Particles);
            Assert.IsNull(hub.Kick);
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_TheCaps_Hold_AndTheLoudTakeThePlaceOfTheFaint()
        {
            const int voices = 8;
            var (_, other, hub, events) = Stage(Settings(voices: voices));
            yield return Frames(20);
            events.Clear();
            int sources = 0, mostSparks = 0;
            for (int frame = 0; frame < 40; frame++)
            {
                for (int i = 0; i < 10; i++)
                {
                    // (Each in a place of its own: the same place again within a moment is the same meeting, ClashChain.)
                    SwordOf(other).NotifyReplicaClash(Steel(new Vector3(2f * i, 1f, 2f * frame), 4f + i));
                    Strike(other, 5f);
                }
                yield return null;
                Assert.That(hub.Voices.Busy, Is.LessThanOrEqualTo(voices));
                foreach (ParticleKind k in System.Enum.GetValues(typeof(ParticleKind)))
                    Assert.That(hub.Particles.Alive(k), Is.LessThanOrEqualTo(FeedbackParticles.CapOf(k)), k.ToString());
                sources = hub.GetComponentsInChildren<AudioSource>().Length;
                mostSparks = Mathf.Max(mostSparks, hub.Particles.Alive(ParticleKind.Sparks));
            }
            Debug.Log($"[TEST] feedback caps: {events.Count} events, {hub.Voices.Played} got a voice, {hub.Voices.Refused} did not; {sources} sources, at most {mostSparks} sparks");
            Assert.AreEqual(voices, sources, "sources are made anew instead of used again");
            Assert.AreEqual(voices, hub.Voices.Busy);
            Assert.That(hub.Voices.Refused, Is.GreaterThan(0));
            Assert.AreEqual(FeedbackParticles.CapOf(ParticleKind.Sparks), mostSparks, "the cap was not reached: it was not tried");

            // All voices have something loud: what is fainter is not heard, what is louder is.
            var full = new FeedbackVoices(hub.transform, 2);
            Assert.IsTrue(full.Play(SoundKind.Door, 0, Vector3.zero, 0.5f, 1f));
            Assert.IsTrue(full.Play(SoundKind.Door, 1, Vector3.zero, 0.6f, 1f));
            Assert.IsFalse(full.Play(SoundKind.Footstep, 0, Vector3.zero, 0.1f, 1f));
            Assert.IsTrue(full.Play(SoundKind.GuardBroken, 0, Vector3.zero, 0.9f, 1f));
            Assert.AreEqual(2, full.Busy);
        }

        [Test]
        public void Feedback_StepsAreTheQuietest_AndBlowsAreLouderThanSwings()
        {
            float Power(SoundKind k)
            {
                float sum = 0f;
                for (int v = 0; v < SoundSynth.Variants; v++)
                {
                    var s = SoundSynth.Make(k, v);
                    sum += Mathf.Sqrt(s.Sum(x => x * x) / s.Length);
                }
                return FeedbackHub.LoudnessOf(k) * sum / SoundSynth.Variants;
            }
            var all = ((SoundKind[])System.Enum.GetValues(typeof(SoundKind))).ToDictionary(k => k, Power);
            Debug.Log("[TEST] how loud each is (rms at its strongest): " + string.Join(", ", all.OrderBy(p => p.Value).Select(p => $"{p.Key} {p.Value:F3}")));
            Assert.AreEqual(SoundKind.Footstep, all.OrderBy(p => p.Value).First().Key);
            float swings = Mathf.Max(all[SoundKind.SwingLight], all[SoundKind.SwingMedium], all[SoundKind.SwingHeavy]);
            foreach (var k in new[] { SoundKind.BoneBlunt, SoundKind.BoneCut, SoundKind.BonePierce, SoundKind.FleshBlunt, SoundKind.FleshCut, SoundKind.FleshPierce, SoundKind.BladeOnBlade, SoundKind.OnShield, SoundKind.GuardBroken })
                Assert.That(all[k], Is.GreaterThan(swings), k.ToString());
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_TheKick_IsShort_Small_OnlyForTheLocalPlayersHardBlows_AndNeverMovesTheCameraItself()
        {
            var (player, other, hub, _) = Stage(Settings(), camera: true);
            yield return Frames(30);
            var camera = hub.Camera.GetComponent<Camera>();
            camera.targetTexture = Made(new RenderTexture(64, 64, 16));

            Strike(player, 3f, other.gameObject);
            yield return Frames(2);
            Assert.IsNull(hub.Kick, "a scratch kicked the camera");
            Strike(other, 30f);
            yield return Frames(2);
            Assert.IsNull(hub.Kick, "somebody else's blow kicked the camera");

            foreach (bool takes in new[] { true, false })
            {
                int before = hub.Kick != null ? hub.Kick.Kicks : 0;
                Strike(takes ? player : other, 30f, takes ? other.gameObject : player.gameObject);
                double began = Time.timeAsDouble;
                while ((hub.Kick == null || hub.Kick.Kicks == before) && Time.timeAsDouble < began + 0.5) yield return null;
                Assert.IsNotNull(hub.Kick, takes ? "a hard blow taken" : "a hard blow landed");
                Assert.AreEqual(before + 1, hub.Kick.Kicks, takes ? "a hard blow taken" : "a hard blow landed");
                Assert.That(hub.Kick.Offset.magnitude, Is.GreaterThan(0.02f));
                began = Time.timeAsDouble;

                // The picture is taken from elsewhere; whoever asks for the camera finds it at home.
                Vector3 home = camera.transform.position, drawnFrom = home;
                var mouse = new Vector3(20f, 30f, 0f);
                var ray = camera.ScreenPointToRay(mouse);
                void Look(Camera c) { if (c == camera) drawnFrom = c.transform.position; }
                Camera.onPreRender += Look;
                camera.Render();
                Camera.onPreRender -= Look;
                Assert.AreEqual(home, camera.transform.position, "the camera did not come home");
                Assert.AreEqual(ray.origin, camera.ScreenPointToRay(mouse).origin, "the mouse aims from elsewhere");
                Assert.That(Vector3.Distance(drawnFrom, home), Is.InRange(0.02f, CameraKick.Furthest + 1e-4f), "where the picture was taken from");

                while (hub.Kick.Offset != Vector3.zero)
                {
                    Assert.That(hub.Kick.Offset.magnitude, Is.LessThanOrEqualTo(CameraKick.Furthest + 1e-4f));
                    yield return null;
                }
                Assert.That(Time.timeAsDouble - began, Is.LessThan(CameraKick.Seconds + 0.1f));
            }
            // However many at once; and none at all if the player wants none.
            for (int i = 0; i < 20; i++) hub.Kick.Kick(Vector3.right, 1f, 1f);
            Assert.That(hub.Kick.Offset.magnitude, Is.LessThanOrEqualTo(CameraKick.Furthest + 1e-4f));
            hub.Settings.KickStrength = 0f;
            int so = hub.Kick.Kicks;
            Strike(player, 30f, other.gameObject);
            yield return Frames(3);
            Assert.AreEqual(so, hub.Kick.Kicks, "kicked at strength 0");
            camera.targetTexture = null;
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_AHarderBlow_IsLouder_AndMoreFlies()
        {
            var (_, other, hub, events) = Stage(Settings());
            yield return Frames(20);
            float loud = 0f;
            int seen = 0;
            foreach (float damage in new[] { 3f, 12f, 30f })
            {
                events.Clear();
                Strike(other, damage);
                yield return Frames(2);
                var e = events.Single(x => x.Sound == SoundKind.FleshCut);
                float volume = hub.GetComponentsInChildren<AudioSource>().Where(s => s.clip != null && s.clip.name.StartsWith("FleshCut")).Max(s => s.volume);
                Assert.That(volume, Is.GreaterThan(loud * 1.1f), $"{damage} damage");
                Assert.That(e.Emitted, Is.GreaterThan(seen), $"{damage} damage");
                (loud, seen) = (volume, e.Emitted);
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_TouchesNobodyElsesRandomNumbers_NorTheClock()
        {
            var (player, other, hub, events) = Stage(Settings(), camera: true);
            yield return Frames(20);
            events.Clear();
            var others = Random.state;
            Random.InitState(7);
            string before = JsonUtility.ToJson(Random.state);
            float scale = Time.timeScale;
            for (int i = 0; i < 30; i++)
            {
                Strike(player, 30f, other.gameObject);
                Strike(other, 30f, player.gameObject);
                // (Each in a place of its own: the same place again within a moment is the same meeting, ClashChain.)
                SwordOf(other).NotifyReplicaClash(new ClashInfo { Point = Vector3.up + 2f * i * Vector3.right, Speed = 10f, OnShield = i % 2 == 0, BrokeGuard = i % 3 == 0 });
                yield return null;
            }
            Assert.That(events.Count(e => e.Heard && e.Emitted > 0), Is.GreaterThan(20));
            string after = JsonUtility.ToJson(Random.state);
            Random.state = others;
            Assert.AreEqual(before, after);
            Assert.AreEqual(scale, Time.timeScale);
        }

        /// <summary>Which part of a weapon is wood: everything below the iron, as it looks.</summary>
        [Test]
        public void Feedback_TheWoodOfAWeapon_IsItsShaft_AsItLooks()
        {
            foreach (var w in Weapons.All)
            {
                bool shaft = w.Looks.Any(p => p.Name == "Shaft" || p.Name == "Haft");
                Assert.AreEqual(shaft, w.WoodTo > 0f, w.Name);
                if (!shaft) continue;
                Assert.IsTrue(w.Head.HasValue, w.Name);
                Assert.That(w.WoodTo, Is.InRange(0.6f * w.Head.Value.min.z, w.Head.Value.min.z + 0.02f), $"{w.Name}: the wood ends where the iron begins");
            }
        }

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Feedback_NoParticle_IsSeenUnderTheGround()
        {
            foreach (float ground in new[] { 0f, 0.7f })
            {
                var root = Made(new GameObject("Feedback Particles"));
                var particles = new FeedbackParticles(root.transform);
                var dice = new Dice(3);
                var all = new ParticleSystem.Particle[200];
                int seen = 0;
                float lowest = float.PositiveInfinity;
                foreach (float height in new[] { 0.1f, 0.8f, 1.6f })
                    foreach (var kind in new[] { ParticleKind.Sparks, ParticleKind.Chips, ParticleKind.Drops })
                        particles.Emit(kind, new Vector3(0f, ground + height, 0f), Vector3.right, 1f, ref dice, ground);
                for (int i = 0; i < 80; i++)
                {
                    yield return null;
                    foreach (var ps in root.GetComponentsInChildren<ParticleSystem>())
                    {
                        int n = ps.GetParticles(all);
                        seen += n;
                        for (int k = 0; k < n; k++) lowest = Mathf.Min(lowest, all[k].position.y);
                    }
                }
                Debug.Log($"[TEST] feedback, ground at {ground}: the lowest of {seen} sightings is at {lowest:F3}");
                Assert.That(seen, Is.GreaterThan(300));
                Assert.That(lowest, Is.InRange(ground - 0.01f, ground + 0.3f), "under the floor, or gone long before it");
                particles.Dispose();
            }
        }

        [DefaultExecutionOrder(10000)]
        sealed class Stepper : MonoBehaviour
        {
            void FixedUpdate() => gameObject.scene.GetPhysicsScene().Simulate(Time.fixedDeltaTime);
        }

        /// <summary>
        /// The same duel four times at once, each in a physics world of its own: two with nobody
        /// watching (do they agree at all? one after the other in one world they do not), one with
        /// everything on, one with the hub there and everything switched off. Every body of every one
        /// is in the same place, to the last bit, until the end.
        /// </summary>
        IEnumerator TheSameFight(CombatMode mode)
        {
            // (The probe for the ground looks in the default world.)
            var floor = Made(GameObject.CreatePrimitive(PrimitiveType.Cube));
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            Physics.SyncTransforms();
            int onBlades = 0, onShields = 0, onWood = 0, merged = 0, scrapes = 0;
            foreach (var (seed, left, right) in new[] { (1, Loadout.SwordShield, Loadout.Sword), (2, Loadout.Halberd, Loadout.Greatsword), (3, Loadout.Mace, Loadout.Axe) })
            {
                var duels = new List<AiDuel>();
                int effects = 0, quiet = 0, frames = 0, compared = 0, stopped = 0, clashes = 0;
                for (int i = 0; i < 4; i++)
                {
                    var scene = SceneManager.CreateScene($"Feedback {mode} {seed} {i}", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
                    _scenes.Add(scene);
                    SceneManager.SetActiveScene(scene);
                    duels.Add(AiDuel.Create(Vector3.zero, DuelFighter.Skeleton, DuelFighter.Autopilot, seed, 40f, left, right));
                    new GameObject("Stepper").AddComponent<Stepper>();
                    if (i < 2) continue;
                    var hub = FeedbackHub.Make(scene, null);
                    hub.Settings = i == 2 ? Settings() : Settings(0f, false);
                    if (i == 2)
                    {
                        hub.Happened += e =>
                        {
                            if (e.Heard || e.Emitted > 0) effects++;
                            if (e.Sound != SoundKind.BladeOnBlade && e.Sound != SoundKind.OnShield && e.Sound != SoundKind.Wood && e.Sound != SoundKind.Scrape) return;
                            clashes++; // (a clash merged into another, or heard as grinding, is still told of)
                            if (e.Merged) merged++;
                            if (e.Sound == SoundKind.Scrape) scrapes++;
                            if (e.Sound == SoundKind.Wood) { onWood++; Assert.AreEqual(0, e.Emitted, "sparks off a shaft"); return; }
                            if (e.Sound == SoundKind.OnShield) onShields++;
                            else onBlades++;
                        };
                        foreach (var side in new[] { duels[i].Left, duels[i].Right }) side.Arm.Sword.Rebounded += (_, __, ___) => stopped++;
                    }
                    else hub.Happened += e => { if (e.Heard || e.Emitted > 0) quiet++; };
                }
                SceneManager.SetActiveScene(_home);
                var sides = duels.Select(d => new[] { d.Left, d.Right }).ToList();
                int bones = duels[0].Left.Ragdoll.Parts.Length;
                (Vector3, Quaternion, Vector3) Place(int duel, int side, int b)
                {
                    var one = sides[duel][side];
                    var body = b < bones ? one.Ragdoll.Parts[b].Body : one.Arm.Sword.Body;
                    return (body.position, body.rotation, body.linearVelocity);
                }
                double end = Time.timeAsDouble + 45;
                while (!duels.TrueForAll(d => d.IsOver) && Time.timeAsDouble < end)
                {
                    yield return null;
                    frames++;
                    for (int side = 0; side < 2; side++)
                        for (int b = 0; b <= bones; b++)
                        {
                            if (b == bones && sides[0][side].Arm.Sword == null) continue;
                            var place = Place(0, side, b);
                            for (int duel = 1; duel < 4; duel++, compared++)
                                if (!place.Equals(Place(duel, side, b)))
                                    Assert.Fail($"{mode}, seed {seed}, frame {frames}: fight {duel} is another one ({(duel == 1 ? "nobody watches it, as the first: the test itself does not hold" : duel == 2 ? "effects on" : "effects off")})");
                        }
                }
                Debug.Log($"[TEST] feedback, {mode}, seed {seed}: four fights the same for {frames} frames ({compared} places compared), {effects} effects in one of them: {duels[2].Summary()}");
                for (int i = 1; i < 4; i++) Assert.AreEqual(duels[0].Summary(), duels[i].Summary());
                // Every blade that was stopped in earnest was heard.
                foreach (var d in duels) d.gameObject.SetActive(false);
                yield return Frames(3);
                Assert.AreEqual(stopped, clashes, $"{mode}, seed {seed}: blades stopped, and clashes told of");
                Assert.IsTrue(duels[0].IsOver, "it goes on after its own time limit");
                Assert.That(effects, Is.GreaterThan(10));
                Assert.AreEqual(0, quiet);
                foreach (var s in _scenes) yield return SceneManager.UnloadSceneAsync(s);
                _scenes.Clear();
            }
            Debug.Log($"[TEST] feedback, {mode}: {onBlades} blows stopped by steel, {onWood} by or with a shaft, {onShields} by shields; {merged} merged into another, {scrapes} heard as grinding");
            if (mode != CombatMode.Committed) yield break; // (in FreeAim no blade is stopped so)
            Assert.That(onBlades, Is.GreaterThan(0));
            Assert.That(onShields, Is.GreaterThan(0));
            Assert.That(onWood, Is.GreaterThan(0));
        }

        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Feedback_AFightFromASeed_IsTheSameToTheLastBit_WithAndWithoutEffects() => TheSameFight(CombatMode.Committed);

        [UnityTest, InCombatMode(CombatMode.FreeAim), Timeout(900000)]
        public IEnumerator Feedback_AFightFromASeed_IsTheSameToTheLastBit_WithAndWithoutEffects_FreeAim() => TheSameFight(CombatMode.FreeAim);
    }
}
