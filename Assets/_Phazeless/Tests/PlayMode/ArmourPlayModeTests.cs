using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Duel;
using Phazeless.Dungeon;
using Phazeless.Feedback;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>Armour on one body: what it stops, what it costs, how it looks, and the switch. (Finding it: DungeonPlayModeTests.Armour; co-op: DungeonCoopPlayModeTests.Armour.)</summary>
    public class ArmourPlayModeTests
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
            _home = SceneManager.GetActiveScene();
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            ArmourSettings.Active.On = true;
            FeedbackHub.PresentInBatchMode = false;
            SceneManager.SetActiveScene(_home);
            foreach (var o in _made)
            {
                if (o is GameObject go && go != null) go.SetActive(false);
                if (o != null) Object.Destroy(o);
            }
            _made.Clear();
            foreach (var s in _scenes) if (s.IsValid() && s.isLoaded) yield return SceneManager.UnloadSceneAsync(s);
            _scenes.Clear();
            Time.fixedDeltaTime = _savedFixedDt;
            Time.captureDeltaTime = _savedCaptureDt;
            yield return null;
        }

        static readonly ItemKind[] Pieces = Armours.All.Select(a => a.Kind).ToArray();

        void Floor()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            _made.Add(floor);
            Physics.SyncTransforms();
        }

        Health Body(Outfit wears = default, Vector3 at = default)
        {
            var go = new GameObject("Armour Body");
            _made.Add(go);
            go.transform.position = at;
            go.AddComponent<ActiveRagdoll>();
            go.AddComponent<ProceduralGait>();
            var h = go.AddComponent<Health>();
            h.MaxHealth = 1000f;
            go.AddComponent<SwordArmController>().Equip(Loadout.Sword);
            go.AddComponent<CharacterIntentDriver>();
            if (!wears.Nothing) Armour.On(go).Wear(wears);
            Physics.SyncTransforms();
            return h;
        }

        static HitInfo Blow(DamageType type, float damage, BodyPartId part) => new HitInfo
        {
            Part = part, Damage = damage,
            Blunt = type == DamageType.Blunt ? damage : 0f, Cutting = type == DamageType.Cutting ? damage : 0f, Piercing = type == DamageType.Piercing ? damage : 0f,
        };

        /// <summary>What a blow on this part takes from the health, the stamina and the poise of somebody in this.</summary>
        (float Wounds, float Daze, float Poise, float Final) Cost(Outfit wears, DamageType type, BodyPartId part = BodyPartId.Chest, float damage = 10f)
        {
            var h = Body(wears);
            var hit = Blow(type, damage, part);
            float final = h.ApplyHit(in hit);
            var cost = (h.MaxHealth - h.Wounds, h.MaxHealth - h.Daze, 1f - h.Poise, final);
            h.gameObject.SetActive(false);
            return cost;
        }

        static readonly DamageType[] Types = { DamageType.Blunt, DamageType.Cutting, DamageType.Piercing };

        // ------------------------------------------------------------------ protection

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_EachPiece_StopsWhatItIsMadeFor()
        {
            string table = "";
            float Share(ItemKind piece, DamageType type)
            {
                var part = Armours.Of(piece).Covers[0];
                return Cost(Outfit.Of(piece), type, part).Final / Cost(default, type, part).Final;
            }
            var share = Pieces.ToDictionary(p => p, p => Types.ToDictionary(t => t, t => Share(p, t)));
            foreach (var p in Pieces) table += $"\n    {p.Name()}: crush {share[p][DamageType.Blunt]:F2}, cut {share[p][DamageType.Cutting]:F2}, thrust {share[p][DamageType.Piercing]:F2}";
            Debug.Log("[TEST] what is left of a blow's damage, stamina included:" + table);

            var mail = share[ItemKind.Mail];
            Assert.That(mail[DamageType.Cutting], Is.LessThan(0.65f), "mail is good against cuts");
            Assert.That(mail[DamageType.Piercing], Is.InRange(mail[DamageType.Cutting] + 0.1f, 0.9f), "less against thrusts");
            Assert.That(mail[DamageType.Blunt], Is.InRange(mail[DamageType.Piercing] + 0.1f, 0.99f), "hardly against crushing");
            foreach (var plate in new[] { share[ItemKind.Breastplate], share[ItemKind.Helmet] })
            {
                Assert.That(plate[DamageType.Cutting], Is.LessThan(0.65f));
                Assert.That(plate[DamageType.Piercing], Is.LessThan(0.65f));
                Assert.That(plate[DamageType.Blunt], Is.GreaterThan(plate[DamageType.Cutting] + 0.15f).And.GreaterThan(plate[DamageType.Piercing] + 0.1f), "crushing is the answer to plate");
            }
            Assert.That(share[ItemKind.PaddedCoat][DamageType.Blunt], Is.InRange(0.5f, 0.8f), "padding helps against crushing");
            Assert.That(share[ItemKind.PaddedCoat][DamageType.Blunt], Is.LessThan(mail[DamageType.Blunt]).And.LessThan(share[ItemKind.Breastplate][DamageType.Blunt]), "more than steel does");
        }

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_CoversItsOwnPartsOfTheBody_AndNoOthers()
        {
            foreach (var piece in Pieces)
                foreach (BodyPartId part in System.Enum.GetValues(typeof(BodyPartId)))
                    foreach (var type in Types)
                    {
                        var bare = Cost(default, type, part);
                        var worn = Cost(Outfit.Of(piece), type, part);
                        string what = $"{piece.Name()}, {type} on the {part}";
                        if (Armours.Of(piece).DoesCover(part)) Assert.That(worn.Final, Is.LessThan(bare.Final), what);
                        else Assert.AreEqual(bare, worn, what);
                    }
            // Body and head together: each looks after its own.
            var both = Outfit.Of(ItemKind.Mail, ItemKind.Helmet);
            Assert.AreEqual(Cost(Outfit.Of(ItemKind.Helmet), DamageType.Cutting, BodyPartId.Head), Cost(both, DamageType.Cutting, BodyPartId.Head));
            Assert.AreEqual(Cost(Outfit.Of(ItemKind.Mail), DamageType.Cutting), Cost(both, DamageType.Cutting));
        }

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_ABlowItStops_StillCostsStaminaAndPoise_AndNobodyIsImmune()
        {
            foreach (var type in new[] { DamageType.Cutting, DamageType.Piercing })
            {
                var bare = Cost(default, type, damage: 30f);
                var plate = Cost(Outfit.Of(ItemKind.Breastplate), type, damage: 30f);
                Debug.Log($"[TEST] {type} of 30 on a breastplate: health {bare.Wounds:F1} -> {plate.Wounds:F1}, stamina {bare.Daze:F1} -> {plate.Daze:F1}, poise {bare.Poise:F2} -> {plate.Poise:F2}");
                Assert.That(plate.Wounds, Is.LessThan(0.5f * bare.Wounds), "it hardly wounds");
                Assert.AreEqual(0f, bare.Daze, 1e-3f);
                Assert.That(plate.Daze, Is.GreaterThan(3f), "what was stopped is not felt");
                Assert.That(plate.Poise, Is.GreaterThan(0.1f), "it stands as if nothing had happened");
            }
            // Whatever the numbers say.
            var rules = ArmourSettings.Active;
            var saved = rules.Breastplate;
            float felt = rules.StoppedIsFelt;
            try
            {
                rules.Breastplate = new ArmourStats { Cutting = 0f, Piercing = 0f, Blunt = 0f };
                rules.StoppedIsFelt = 0f;
                foreach (var type in Types) Assert.That(Cost(Outfit.Of(ItemKind.Breastplate), type).Final, Is.GreaterThan(0.9f), $"immune to {type}");
            }
            finally { rules.Breastplate = saved; rules.StoppedIsFelt = felt; }
        }

        // ------------------------------------------------------------------ weight

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Armour_IsHeavy_SlowerOnFoot_AndSlowerToFindItsFeet()
        {
            Floor();
            var outfits = new[] { new Outfit(), Outfit.Of(ItemKind.PaddedCoat), Outfit.Of(ItemKind.Mail), Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet) };
            var bodies = outfits.Select((o, i) => Body(o, new Vector3(3f * i - 5f, 0f, -8f))).ToArray();
            void Walk(bool go)
            {
                foreach (var b in bodies)
                {
                    var intent = new CharacterIntent { Move = go ? Vector2.up : Vector2.zero };
                    b.GetComponent<CharacterIntentDriver>().Apply(in intent, Time.deltaTime);
                }
            }
            IEnumerator For(float seconds, bool walk)
            {
                for (double end = Time.timeAsDouble + seconds; Time.timeAsDouble < end;) { Walk(walk); yield return null; }
            }
            yield return For(1.5f, true);
            var from = bodies.Select(b => b.Ragdoll.Pelvis.position.z).ToArray();
            yield return For(3f, true);
            var walked = bodies.Select((b, i) => b.Ragdoll.Pelvis.position.z - from[i]).ToArray();

            yield return For(1f, false);
            foreach (var b in bodies)
            {
                var hit = Blow(DamageType.Blunt, 14f, BodyPartId.ThighL); // (no piece but mail covers it: evened out below)
                if (Armour.WornBy(b).Has(ItemKind.Mail)) hit.Blunt = hit.Damage = 14f / ArmourSettings.Active.Mail.Blunt;
                b.ApplyHit(in hit);
            }
            var shaken = bodies.Select(b => b.Poise).ToArray();
            yield return For(0.4f, false);
            var back = bodies.Select((b, i) => b.Poise - shaken[i]).ToArray();
            for (int i = 0; i < bodies.Length; i++)
            {
                var armour = bodies[i].GetComponent<Armour>();
                float speed = armour != null ? armour.Speed : 1f, recovery = armour != null ? armour.Recovery : 1f;
                Debug.Log($"[TEST] in {outfits[i]}: {walked[i]:F2} m in 3 s ({walked[i] / walked[0]:F2} of it without, should be {speed:F2}); poise {shaken[i]:F2}, {back[i]:F3} back in 0.4 s ({back[i] / back[0]:F2}, should be {recovery:F2})");
                Assert.That(walked[i] / walked[0], Is.EqualTo(speed).Within(0.03f), outfits[i] + " on foot");
                Assert.That(shaken[i], Is.EqualTo(shaken[0]).Within(0.01f));
                Assert.That(back[i] / back[0], Is.EqualTo(recovery).Within(0.03f), outfits[i] + ": finding its feet");
                Assert.That(speed, Is.InRange(0.8f, 1f), "that is not a little");
            }
            Assert.That(walked[3], Is.LessThan(walked[2]).And.LessThan(0.95f * walked[0]));
        }

        // ------------------------------------------------------------------ looks

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_IsSeenOnTheBody_TouchesNothing_AndComesOff()
        {
            var h = Body();
            int Renderers() => h.GetComponentsInChildren<Renderer>().Length;
            int Colliders() => h.GetComponentsInChildren<Collider>().Length;
            int renderers = Renderers(), colliders = Colliders();
            float mass = h.Ragdoll.TotalMass;
            var armour = Armour.On(h.gameObject);
            foreach (var piece in Pieces)
            {
                armour.Wear(Outfit.Of(piece));
                Assert.That(Renderers(), Is.GreaterThan(renderers + 2), piece.Name());
                var spec = Armours.Of(piece);
                foreach (var part in spec.Worn)
                    Assert.IsNotNull(h.Ragdoll.Part(part.On).transform.Find(spec.Name), $"{piece.Name()}: nothing on the {part.On}");
                Assert.AreEqual(colliders, Colliders(), piece.Name() + " can be touched");
                Assert.AreEqual(mass, h.Ragdoll.TotalMass);
                // It hides what is under it: wider than the bone.
                var bone = h.Ragdoll.Part(spec.MainBone);
                var body = bone.transform.Find("Visual").GetComponent<Renderer>().bounds.size;
                var worn = bone.transform.Find(spec.Name).GetComponentsInChildren<Renderer>().Select(r => r.bounds).Aggregate((a, b) => { a.Encapsulate(b); return a; }).size;
                Assert.That(worn.x, Is.GreaterThan(body.x), piece.Name());
                Assert.That(worn.z, Is.GreaterThan(body.z), piece.Name());
            }
            armour.Wear(default);
            Assert.AreEqual(renderers, Renderers(), "something stayed on");
            Assert.AreEqual(1f, armour.Speed);
            Assert.AreEqual(1f, armour.Recovery);
        }

        // ------------------------------------------------------------------ the byte, the words, the switch

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_AnOutfitIsAByte_AndWords_AndKindsAreKnown()
        {
            var all = new List<Outfit> { default };
            foreach (var b in Pieces.Where(p => Armours.Of(p).Slot == ArmourSlot.Body))
            {
                all.Add(Outfit.Of(b));
                all.Add(Outfit.Of(b, ItemKind.Helmet));
            }
            all.Add(Outfit.Of(ItemKind.Helmet));
            Assert.AreEqual(all.Count, all.Select(o => o.Code).Distinct().Count());
            foreach (var o in all)
            {
                Assert.AreEqual(o, o.Known());
                Assert.IsTrue(Outfit.TryParse(o.Name.Replace(' ', '-'), out var read), o.Name);
                Assert.AreEqual(o, read);
            }
            Assert.AreEqual(Outfit.Of(ItemKind.Breastplate, ItemKind.Helmet), Outfit.Of(ItemKind.Mail, ItemKind.Helmet).With(ItemKind.Breastplate));
            Assert.AreEqual(new Outfit(), new Outfit { Code = 0xFF }.Known(), "a byte from elsewhere");
            foreach (string wrong in new[] { "", "chain", "mail+breastplate", "mail+", "nothing+mail" }) Assert.IsFalse(Outfit.TryParse(wrong, out _), wrong);
            foreach (var p in Pieces)
            {
                Assert.That((byte)p, Is.LessThan(128), "bit 7 says that it is at rest");
                Assert.IsTrue(Loadouts.IsKnownItem((byte)p));
                Assert.AreEqual(Loadout.MaceShield, Loadout.MaceShield.With(p), "it went to the hands");
                Assert.IsFalse(Weapons.IsWeapon(p));
            }
            Assert.IsTrue(ArmourSettings.TryParseCommandLine(new[] { "game", "-phazelessWear", "padded-coat+helmet" }, ArmourSettings.PlayerOption, out var wear, out string problem));
            Assert.AreEqual(Outfit.Of(ItemKind.PaddedCoat, ItemKind.Helmet), wear);
            Assert.IsFalse(ArmourSettings.TryParseCommandLine(new[] { "game", "-phazelessWear", "silk" }, ArmourSettings.PlayerOption, out _, out problem));
            StringAssert.Contains("padded-coat", problem);
            var line = DungeonCommandLine.Parse(new[] { "game", "-phazelessDuel", "skeleton:mace/mail+helmet,autopilot/breastplate" });
            CollectionAssert.IsEmpty(line.Problems);
            Assert.AreEqual((Loadout.Mace, Loadout.Sword), line.DuelLoadouts);
            Assert.AreEqual((Outfit.Of(ItemKind.Mail, ItemKind.Helmet), Outfit.Of(ItemKind.Breastplate)), line.DuelOutfits);
            Assert.AreEqual(1, DungeonCommandLine.Parse(new[] { "game", "-phazelessDuel", "skeleton/silk,skeleton" }).Problems.Count);
            Assert.IsTrue(DungeonCommandLine.Parse(new[] { "game", "-phazelessWear", "mail" }).GoToSandbox);
        }

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_TheAsset_SaysWhatTheCodeSays_AndTheSwitchTurnsItAllOff()
        {
            var asset = Resources.Load<ArmourSettings>(ArmourSettings.ResourcePath);
            Assert.IsNotNull(asset, "the settings asset");
            var code = ScriptableObject.CreateInstance<ArmourSettings>();
            _made.Add(code);
            string Words(ArmourSettings s) => JsonUtility.ToJson(s).Replace("\"m_Name\":\"ArmourSettings\"", "\"m_Name\":\"\"");
            Assert.AreEqual(Words(code), Words(asset));
            Assert.AreNotSame(asset, ArmourSettings.Active);
            code.Apply(new[] { "game" });
            Assert.IsTrue(code.On);
            code.Apply(new[] { "game", "-phazelessNoArmour" });
            Assert.IsFalse(code.On);

            ArmourSettings.Active.On = false;
            Assert.IsTrue(Armour.WornBy(Body(Outfit.Of(ItemKind.Mail))).Nothing, "worn all the same");
            for (int floor = 0; floor < 4; floor++)
                foreach (var (layout, room, seed) in Places(floor, 20)) Assert.IsTrue(EnemyMix.WearsAt(layout, room, EnemyKind.Skeleton, seed).Nothing);
            ArmourSettings.Active.On = true;
            Assert.IsFalse(Armour.WornBy(Body(Outfit.Of(ItemKind.Mail))).Nothing);
        }

        [Test, InCombatMode(CombatMode.FreeAim)]
        public void Armour_BelongsToTheCommittedMode()
        {
            Assert.IsTrue(Armour.WornBy(Body(Outfit.Of(ItemKind.Mail))).Nothing);
            foreach (var (layout, room, seed) in Places(3, 20)) Assert.IsTrue(EnemyMix.WearsAt(layout, room, EnemyKind.Skeleton, seed).Nothing);
        }

        // ------------------------------------------------------------------ who wears it

        static IEnumerable<(DungeonLayout Layout, int Room, int Seed)> Places(int floor, int seeds)
        {
            for (int s = 1; s <= seeds; s++)
            {
                var p = DungeonParameters.Default;
                p.Floor = floor;
                var layout = DungeonGenerator.Generate(1000 * floor + s, p);
                for (int r = 0; r < layout.Rooms.Count; r++)
                    for (int i = 0; i < layout.Rooms[r].EnemySpawns.Count; i++)
                        yield return (layout, r, DungeonRandom.Derive(layout.Seed, r, i));
            }
        }

        [Test, InCombatMode(CombatMode.Committed)]
        public void Armour_SkeletonsWearIt_BySeed_SeldomOnTheFirstFloor_GhoulsNever()
        {
            var shares = new List<float>();
            for (int floor = 0; floor < 6; floor++)
            {
                int all = 0, body = 0, head = 0, plate = 0, firstRoom = 0;
                foreach (var (layout, room, seed) in Places(floor, 120))
                {
                    var o = EnemyMix.WearsAt(layout, room, EnemyKind.Skeleton, seed);
                    Assert.AreEqual(o, EnemyMix.WearsAt(layout, room, EnemyKind.Skeleton, seed), "another answer to the same question");
                    Assert.IsTrue(EnemyMix.WearsAt(layout, room, EnemyKind.Ghoul, seed).Nothing, "a ghoul in armour");
                    if (layout.Rooms.Take(room).All(r => r.EnemySpawns.Count == 0)) { if (!o.Nothing) firstRoom++; if (floor == 0) continue; }
                    all++;
                    if (o.Body.HasValue) body++;
                    if (o.Head.HasValue) head++;
                    if (o.Body == ItemKind.Breastplate) plate++;
                }
                float percent = ArmourSettings.Active.PercentOn(floor) / 100f;
                Debug.Log($"[TEST] floor {floor + 1}: of {all} skeletons {100f * body / all:F0}% wear something on the body ({100f * plate / all:F0}% plate), {100f * head / all:F0}% a helmet; meant {100f * percent:F0}%");
                Assert.That((float)body / all, Is.EqualTo(percent).Within(0.05f));
                Assert.That((float)head / all, Is.EqualTo(percent).Within(0.05f));
                if (floor == 0)
                {
                    Assert.AreEqual(0, firstRoom, "somebody in armour in the very first room");
                    Assert.AreEqual(0, plate, "plate on the first floor");
                }
                else Assert.That(plate, Is.GreaterThan(0));
                shares.Add((float)body / all);
            }
            Assert.That(shares[0], Is.LessThan(0.2f).And.LessThan(0.7f * shares[2]), "rarer on the first floor");
        }

        // ------------------------------------------------------------------ nothing changes for those who wear nothing

        [DefaultExecutionOrder(10000)]
        sealed class Stepper : MonoBehaviour
        {
            void FixedUpdate() => gameObject.scene.GetPhysicsScene().Simulate(Time.fixedDeltaTime);
        }

        /// <summary>
        /// The same duel side by side, each in a world of its own: without a word about armour, with
        /// the component and nothing on, and dressed while armour is switched off. The same to the
        /// last bit. A fourth, dressed in earnest, is another fight: so one that changed would show.
        /// </summary>
        [UnityTest, InCombatMode(CombatMode.Committed), Timeout(900000)]
        public IEnumerator Armour_SwitchedOff_OrNotWorn_AFightFromASeedIsTheSameToTheLastBit()
        {
            Floor();
            var mail = Outfit.Of(ItemKind.Mail, ItemKind.Helmet);
            for (int seed = 1; seed <= 3; seed++)
            {
                var duels = new List<AiDuel>();
                for (int i = 0; i < 4; i++)
                {
                    var scene = SceneManager.CreateScene($"Armour {seed} {i}", new CreateSceneParameters(LocalPhysicsMode.Physics3D));
                    _scenes.Add(scene);
                    SceneManager.SetActiveScene(scene);
                    ArmourSettings.Active.On = i != 2;
                    var dress = i >= 2 ? mail : default;
                    duels.Add(AiDuel.Create(Vector3.zero, DuelFighter.Skeleton, DuelFighter.Autopilot, seed, 40f, Loadout.Sword, Loadout.Axe, dress, dress));
                    if (i == 1) foreach (var side in new[] { duels[i].Left, duels[i].Right }) Armour.On(side.Body).Wear(default);
                    new GameObject("Stepper").AddComponent<Stepper>();
                }
                ArmourSettings.Active.On = true;
                SceneManager.SetActiveScene(_home);
                bool another = false;
                double end = Time.timeAsDouble + 45;
                while (!duels.Take(3).All(d => d.IsOver) && Time.timeAsDouble < end)
                {
                    yield return null;
                    (Vector3, Quaternion, Vector3) At(int d, int b) { var r = d < 0 ? null : b < 13 ? duels[d].Left.Ragdoll : duels[d].Right.Ragdoll; var rb = r.Parts[b % 13].Body; return (rb.position, rb.rotation, rb.linearVelocity); }
                    for (int b = 0; b < 26; b++)
                    {
                        for (int d = 1; d < 3; d++)
                            if (!At(0, b).Equals(At(d, b))) Assert.Fail($"seed {seed}, after {duels[0].Seconds:F2} s: {(d == 1 ? "a component with nothing on" : "armour switched off")} made it another fight");
                        another |= !At(0, b).Equals(At(3, b));
                    }
                }
                Assert.AreEqual(duels[0].Summary(), duels[1].Summary());
                Assert.AreEqual(duels[0].Summary(), duels[2].Summary());
                Assert.IsTrue(duels[0].IsOver);
                Assert.IsTrue(another, "mail changed nothing: this test would not see it if it did");
                Debug.Log($"[TEST] armour off, seed {seed}: the same for {duels[0].Seconds:F1} s: {duels[0].Summary()}");
                foreach (var s in _scenes) yield return SceneManager.UnloadSceneAsync(s);
                _scenes.Clear();
            }
        }

        // ------------------------------------------------------------------ heard and seen

        [UnityTest, InCombatMode(CombatMode.Committed)]
        public IEnumerator Armour_OfSteel_RingsAndSparks_ClothAndBareSkinDoNot_NorUnderAFist()
        {
            FeedbackHub.PresentInBatchMode = true;
            Floor();
            var striker = Body(default, new Vector3(0f, 0f, 4f));
            var victim = Body(default, Vector3.zero);
            var hub = FeedbackHub.Make(_home, null);
            _made.Add(hub.gameObject);
            hub.Settings = ScriptableObject.CreateInstance<FeedbackSettings>();
            _made.Add(hub.Settings);
            var told = new List<FeedbackEvent>();
            hub.Happened += told.Add;
            for (int i = 0; i < 30; i++) yield return null;
            var armour = Armour.On(victim.gameObject);
            // (What is heard is the armour that was struck: mail, plate, or cloth; bare skin where nothing covers it.)
            foreach (var (wears, part, loadout, heard) in new[]
            {
                (Outfit.Of(ItemKind.Mail), BodyPartId.Chest, Loadout.Sword, SoundKind.OnMail),
                (Outfit.Of(ItemKind.Breastplate), BodyPartId.Pelvis, Loadout.Sword, SoundKind.OnPlate),
                (Outfit.Of(ItemKind.Breastplate), BodyPartId.LowerArmL, Loadout.Sword, SoundKind.FleshCut),
                (Outfit.Of(ItemKind.Helmet), BodyPartId.Head, Loadout.Sword, SoundKind.OnPlate),
                (Outfit.Of(ItemKind.Helmet), BodyPartId.Chest, Loadout.Sword, SoundKind.FleshCut),
                (Outfit.Of(ItemKind.PaddedCoat), BodyPartId.Chest, Loadout.Sword, SoundKind.OnPadding),
                (Outfit.Of(ItemKind.Mail), BodyPartId.Chest, Loadout.FistsShield, SoundKind.OnPadding),
                (new Outfit(), BodyPartId.Chest, Loadout.Sword, SoundKind.FleshCut),
            })
            {
                string what = $"{loadout.Name()} on the {part} in {wears}";
                armour.Wear(wears);
                striker.GetComponent<SwordArmController>().Equip(loadout);
                for (int i = 0; i < 3; i++) yield return null;
                told.Clear();
                var hit = Blow(DamageType.Cutting, 12f, part);
                hit.Attacker = striker.gameObject;
                hit.Point = victim.Ragdoll.Part(part).transform.position;
                victim.ApplyHit(in hit);
                for (int i = 0; i < 3; i++) yield return null;
                bool rings = heard == SoundKind.OnMail || heard == SoundKind.OnPlate;
                var e = told.Single(x => x.Sound == SoundKind.OnMail || x.Sound == SoundKind.OnPlate || x.Sound == SoundKind.OnPadding || x.Sound == SoundKind.FleshCut);
                Assert.AreEqual(heard, e.Sound, what);
                Assert.AreEqual(rings ? ParticleKind.Sparks : ParticleKind.Drops, e.Particles, what);
                Assert.That(e.Emitted, Is.GreaterThan(0), what);
            }
        }
    }
}
