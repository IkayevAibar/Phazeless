using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Duel;
using Phazeless.Dungeon;
using Phazeless.Looks;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// Pictures of the KayKit look, to look at while fitting it (only by name: [Explicit]). PNGs go
    /// to PHAZELESS_SHOTS (default Temp/kaykit-shots): a room, the weapons beside their colliders
    /// (red), every kind of body standing, and fights. In the dark look (the default; with
    /// PHAZELESS_SHOTS_BRIGHT=1 the bright one) with its light and grade.
    /// </summary>
    [Explicit]
    public class KayKitLookShots
    {
        static string Dir => System.Environment.GetEnvironmentVariable("PHAZELESS_SHOTS") is string d && d.Length > 0 ? d : "Temp/kaykit-shots";
        readonly List<GameObject> _made = new List<GameObject>();
        Camera _cam;
        Light _sun;
        Transform _focus;
        static bool Bright => System.Environment.GetEnvironmentVariable("PHAZELESS_SHOTS_BRIGHT") == "1";

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            Look.KayKitOn = true;
            Look.DarkOn = !Bright;
            System.IO.Directory.CreateDirectory(Dir);
            _cam = new GameObject("Shot Camera").AddComponent<Camera>();
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = new Color(0.08f, 0.08f, 0.1f);
            _cam.fieldOfView = 45f;
            _sun = new GameObject("Shot Sun").AddComponent<Light>();
            _sun.type = LightType.Directional;
            _sun.intensity = 0.6f;
            _sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            _made.Add(_cam.gameObject);
            _made.Add(_sun.gameObject);
            if (Look.DarkOn)
            {
                DarkAtmosphere.Scene();
                _sun.enabled = false;
                DarkAtmosphere.Camera(_cam);
                _focus = new GameObject("Shot Focus").transform;
                _made.Add(_focus.gameObject);
                _cam.GetComponent<Lantern>().Over = _focus;
            }
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            foreach (var g in _made) if (g != null) Object.Destroy(g);
            _made.Clear();
            foreach (var d in Object.FindObjectsByType<AiDuel>(FindObjectsSortMode.None)) Object.Destroy(d.gameObject);
            Look.KayKitOn = false;
            Look.DarkOn = true;
            RenderSettings.fog = false;
            yield return null;
        }

        void Shoot(string name, Vector3 target, float pitch, float yaw, float distance)
        {
            _cam.transform.rotation = Quaternion.Euler(pitch, yaw, 0f);
            _cam.transform.position = target - _cam.transform.forward * distance;
            if (_focus != null)
            {
                // The lantern over what is shot, and the nearest torches' shadows: as a frame of the game would have them.
                _focus.position = target;
                var lantern = _cam.GetComponent<Lantern>();
                lantern.SendMessage("LateUpdate");
            }
            var rt = new RenderTexture(1280, 720, 24, Look.DarkOn ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default);
            _cam.targetTexture = rt;
            _cam.Render();
            RenderTexture.active = rt;
            var tex = new Texture2D(1280, 720, TextureFormat.RGB24, false);
            tex.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
            tex.Apply();
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(Dir, name + ".png"), tex.EncodeToPNG());
            RenderTexture.active = null;
            _cam.targetTexture = null;
            Object.Destroy(rt);
            Object.Destroy(tex);
        }

        [UnityTest]
        public IEnumerator Room()
        {
            foreach (bool kaykit in new[] { true, false })
            {
                Look.KayKitOn = kaykit;
                var layout = DungeonGenerator.Generate(12, DungeonParameters.Default);
                var world = DungeonBuilder.Build(layout, kaykit ? new KayKitDungeonModules() : (IDungeonModules)new PrimitiveDungeonModules(), null);
                yield return null;
                yield return new WaitForSeconds(0.5f);
                string tag = kaykit ? "kaykit" : "primitive";
                for (int r = 0; r < Mathf.Min(3, layout.Rooms.Count); r++)
                {
                    var c = layout.Rooms[r].Interior.Center;
                    Shoot($"room{r}-{tag}", new Vector3(c.x, 0f, c.y), 55f, 20f * r, 16f);
                }
                var b = layout.Bounds();
                Shoot("floor-" + tag, new Vector3(b.Center.x, 0f, b.Center.y), 89f, 0f, Mathf.Max(b.Width, b.Depth) * 1.2f);
                Object.Destroy(world.gameObject);
                yield return null;
            }
        }

        /// <summary>The modular dungeon set's pieces as made, side by side on cobbles, lit by torches (only in the dark look).</summary>
        [UnityTest]
        public IEnumerator DungeonSetPieces()
        {
            if (!Look.DarkOn || !DungeonSet.Present) { Assert.Ignore("dark look with the dungeon set only"); yield break; }
            var root = new GameObject("Dungeon set");
            _made.Add(root);
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.SetParent(root.transform, false);
            floor.transform.localPosition = new Vector3(0f, -0.1f, 0f);
            floor.transform.localScale = new Vector3(14f, 0.2f, 8f);
            floor.GetComponent<Renderer>().sharedMaterial = PolyHaven.For(PolyHaven.Use.Floor);
            float x = -5.5f;
            foreach (var piece in new[] { DungeonSet.Wall, "Door", DungeonSet.Alcove, DungeonSet.Portcullis, DungeonSet.Pillar, DungeonSet.Torch, DungeonSet.Candle })
            {
                var holder = new GameObject(piece);
                holder.transform.SetParent(root.transform, false);
                holder.transform.localPosition = new Vector3(x, 0f, 1.5f);
                DungeonSet.Spawn(piece, holder.transform);
                x += piece == DungeonSet.Wall || piece == "Door" ? 2.2f : 1.4f;
            }
            DarkAtmosphere.Torch(root.transform, new Vector3(-3f, 2.4f, -0.5f), 2.6f, 10f).shadows = LightShadows.Soft;
            DarkAtmosphere.Torch(root.transform, new Vector3(2.5f, 2.4f, -0.5f), 2.6f, 10f);
            yield return null;
            Shoot("set-front", new Vector3(0f, 1.2f, 1.5f), 12f, 0f, 10f);
            Shoot("set-back", new Vector3(0f, 1.2f, 1.5f), 12f, 180f, 10f);
            Shoot("set-game", new Vector3(0f, 0.5f, 1f), 55f, 0f, 12f);
            Shoot("set-top", new Vector3(0f, 0.5f, 1.5f), 89f, 0f, 12f);
        }

        /// <summary>The floor of seed 12 close up: the first room's doors (closed, as built), a wall with its torches, a pillar if there is one.</summary>
        [UnityTest]
        public IEnumerator CloseUp()
        {
            Look.KayKitOn = true;
            var layout = DungeonGenerator.Generate(12, DungeonParameters.Default);
            var world = DungeonBuilder.Build(layout, new KayKitDungeonModules(), null);
            yield return null;
            yield return new WaitForSeconds(0.5f);
            int n = 0;
            foreach (var d in layout.Doors)
            {
                if (n >= 2) break;
                var leaf = d.Leaf.Center;
                var from = d.InFrontOf - leaf;
                float yaw = Mathf.Atan2(-from.x, -from.y) * Mathf.Rad2Deg;
                Shoot($"door{n}", new Vector3(leaf.x, 1.2f, leaf.y), 30f, yaw, 6f);
                n++;
            }
            var room = layout.Rooms[0].Interior;
            Shoot("wall", new Vector3(room.Center.x, 1.2f, room.MaxZ), 25f, 0f, 7f);
            foreach (var s in layout.Solids)
                if (s.Kind == SolidKind.Pillar)
                {
                    Shoot("pillar", new Vector3(s.Area.Center.x, 1.2f, s.Area.Center.y), 30f, 30f, 5f);
                    break;
                }
            // The dark look's wall alcove, if the floor has one.
            foreach (var t in world.GetComponentsInChildren<Transform>())
                if (t.name == "Alcove")
                {
                    var f = t.forward;
                    Shoot("alcove", t.position + Vector3.up * 1f, 20f, Mathf.Atan2(-f.x, -f.z) * Mathf.Rad2Deg, 3.5f);
                    break;
                }
            Object.Destroy(world.gameObject);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Weapons()
        {
            var root = new GameObject("Weapons");
            _made.Add(root);
            var red = Phazeless.Core.RuntimeMaterials.Create(new Color(0.9f, 0.1f, 0.1f));
            float x = 0f;
            foreach (var spec in Phazeless.Combat.Weapons.All)
            {
                if (spec.Nothing) continue;
                // Standing up: the weapon's +Z up.
                var w = new GameObject(spec.Name);
                w.transform.SetParent(root.transform, false);
                // Its edge to the camera.
                w.transform.SetPositionAndRotation(new Vector3(x, 0.2f, 0f), Quaternion.LookRotation(Vector3.up, Vector3.right));
                Phazeless.Combat.Weapons.Looks(w.transform, spec);
                var boxes = new GameObject(spec.Name + " colliders");
                boxes.transform.SetParent(root.transform, false);
                boxes.transform.SetPositionAndRotation(new Vector3(x + 0.35f, 0.2f, 0f), Quaternion.LookRotation(Vector3.up, Vector3.right));
                foreach (var box in new[] { spec.Blade, spec.Head ?? new Bounds() })
                {
                    if (box.size == Vector3.zero) continue;
                    var c = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    Object.DestroyImmediate(c.GetComponent<Collider>());
                    c.transform.SetParent(boxes.transform, false);
                    c.transform.localPosition = box.center;
                    c.transform.localScale = box.size;
                    c.GetComponent<Renderer>().sharedMaterial = red;
                }
                x += 0.9f;
            }
            var shield = Shield.Looks(root.transform, CombatSettings.Active.Shield);
            shield.transform.position = new Vector3(x + 0.2f, 0.8f, 0f);
            shield.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            yield return null;
            Shoot("weapons-front", new Vector3(x * 0.5f, 0.9f, 0f), 5f, 180f, 6.5f);
            Shoot("weapons-side", new Vector3(x * 0.5f, 0.9f, 0f), 5f, 90f, 6.5f);
            shield.transform.rotation = Quaternion.identity;
            Shoot("weapons-back", new Vector3(x * 0.5f, 0.9f, 0f), 5f, 180f, 6.5f);
        }

        /// <summary>The dark look's Poly Haven surfaces and props side by side, lit by two torches (only in the dark look).</summary>
        [UnityTest]
        public IEnumerator PolyHavenProps()
        {
            if (!Look.DarkOn || !PolyHaven.Present) { Assert.Ignore("dark look with Poly Haven only"); yield break; }
            var root = new GameObject("Poly Haven");
            _made.Add(root);
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.SetParent(root.transform, false);
            floor.transform.localPosition = new Vector3(0f, -0.1f, 0f);
            floor.transform.localScale = new Vector3(10f, 0.2f, 6f);
            floor.GetComponent<Renderer>().sharedMaterial = PolyHaven.For(PolyHaven.Use.Floor);
            var wall = KayKit.Spawn(KayKit.Dungeon, "wall", PolyHaven.For(PolyHaven.Use.Wall), root.transform);
            wall.transform.localPosition = new Vector3(-2f, 0f, 2.5f);
            wall.transform.localScale = new Vector3(1f, 0.75f, 0.5f);
            var wall2 = KayKit.Spawn(KayKit.Dungeon, "wall", PolyHaven.For(PolyHaven.Use.Wall), root.transform);
            wall2.transform.localPosition = new Vector3(2f, 0f, 2.5f);
            wall2.transform.localScale = new Vector3(1f, 0.75f, 0.5f);
            var modules = new KayKitDungeonModules();
            var crate = new GameObject("Crate");
            crate.transform.SetParent(root.transform, false);
            crate.transform.localPosition = new Vector3(-3.6f, 0.4f, 0.5f);
            modules.Crate(crate.transform, 0.8f);
            float x = -2.4f;
            foreach (var (model, scale) in new[] { (PolyHaven.Crate, 1f), (PolyHaven.Drum, 1f), (PolyHaven.FirePit, 0.55f), (PolyHaven.Lantern, 1.3f) })
            {
                var holder = new GameObject(model);
                holder.transform.SetParent(root.transform, false);
                holder.transform.localPosition = new Vector3(x, model == PolyHaven.FirePit ? 0.1f : 0f, 0.5f);
                holder.transform.localScale = Vector3.one * scale;
                PolyHaven.Spawn(model, holder.transform, model == PolyHaven.Drum ? PolyHaven.For(PolyHaven.Use.Iron) : null);
                x += 1.3f;
            }
            var gate = new GameObject("Gate");
            gate.transform.SetParent(root.transform, false);
            gate.transform.localPosition = new Vector3(3.4f, 0f, 1.2f);
            gate.transform.localScale = new Vector3(0.75f, 1f, 1.5f);
            PolyHaven.Spawn(PolyHaven.Gate, gate.transform);
            var torch = KayKit.Spawn(KayKit.Dungeon, "torch_mounted", PolyHaven.For(PolyHaven.Use.Torch, KayKit.Atlas(KayKit.Dungeon, KayKit.DungeonTexture)), root.transform);
            torch.transform.localPosition = new Vector3(0f, 1.35f, 2f);
            torch.transform.localScale = Vector3.one * 0.9f;
            var barrel = KayKit.Spawn(KayKit.Dungeon, "barrel_small", PolyHaven.For(PolyHaven.Use.Wood, KayKit.Atlas(KayKit.Dungeon, KayKit.DungeonTexture)), root.transform);
            barrel.transform.localPosition = new Vector3(-3.6f, 0f, -1.2f);
            barrel.transform.localScale = Vector3.one * 0.55f;
            var stand = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            stand.transform.SetParent(root.transform, false);
            stand.transform.localPosition = new Vector3(-2.2f, 0.45f, -1.2f);
            stand.transform.localScale = new Vector3(0.12f, 0.45f, 0.12f);
            stand.GetComponent<Renderer>().sharedMaterial = PolyHaven.For(PolyHaven.Use.Iron);
            DarkAtmosphere.Torch(root.transform, new Vector3(-1.5f, 2.2f, 1.5f), 2.4f, 9f).shadows = LightShadows.Soft;
            DarkAtmosphere.Torch(root.transform, new Vector3(2.5f, 2.2f, 1.2f), 2.4f, 9f);
            yield return null;
            Shoot("polyhaven-game", new Vector3(0f, 0.3f, 0.4f), 55f, 0f, 9f);
            Shoot("polyhaven-close", new Vector3(-1f, 0.4f, 0.5f), 35f, 0f, 4.5f);
            Shoot("polyhaven-gate", new Vector3(3.2f, 1f, 1.2f), 15f, 0f, 4f);
        }

        [UnityTest]
        public IEnumerator Bodies()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            _made.Add(floor);
            Physics.SyncTransforms();
            // Standing still: each kind on its own.
            var kinds = new[] { DuelFighter.Autopilot, DuelFighter.Skeleton, DuelFighter.Ghoul, DuelFighter.Brute, DuelFighter.Warden };
            var duels = new List<AiDuel>();
            for (int i = 0; i < kinds.Length; i++)
                duels.Add(AiDuel.Create(new Vector3(30f * i, 0f, 0f), DuelFighter.Autopilot, kinds[i], 3 + i, 60f,
                    Loadout.SwordShield, i == 3 ? Loadout.Mace : Loadout.Sword, new Outfit(), i == 1 ? Outfit.Of(ItemKind.Mail, ItemKind.Helmet) : new Outfit()));
            for (int t = 0; t < 4; t++)
            {
                yield return new WaitForSeconds(t == 0 ? 0.4f : 1.2f);
                for (int i = 0; i < kinds.Length; i++)
                {
                    var d = duels[i];
                    var mid = (d.Left.Ragdoll.Pelvis.position + d.Right.Ragdoll.Pelvis.position) * 0.5f;
                    mid.y = 0.9f;
                    Shoot($"duel-{kinds[i]}-{t}", mid, 55f, 0f, 6f);
                    if (t == 0) Shoot($"duel-{kinds[i]}-side", mid, 8f, 0f, 5f);
                }
            }
        }

        /// <summary>
        /// The dark look's realistic bodies (knights, warriors, skeletons), standing:
        /// in a row from the front and from the game's camera, each close, and the first player
        /// with the ragdoll's primitives drawn through him (how the model fits the bones).
        /// </summary>
        [UnityTest]
        public IEnumerator Knights()
        {
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            floor.transform.position = new Vector3(0f, -0.5f, 0f);
            floor.transform.localScale = new Vector3(60f, 1f, 60f);
            _made.Add(floor);
            Physics.SyncTransforms();
            var red = Phazeless.Net.NetCharacter.DummyColor;
            var people = new (string Name, Color? Clothes, Outfit Wears)[]
            {
                ("player", null, default), ("player2", Phazeless.Net.NetCharacter.PlayerColors[1], default), ("player3", Phazeless.Net.NetCharacter.PlayerColors[2], default),
                ("player4", Phazeless.Net.NetCharacter.PlayerColors[3], default), ("warrior", red, default),
                ("warrior-mail-helmet", red, Outfit.Of(ItemKind.Mail, ItemKind.Helmet)), ("warrior-breastplate", red, Outfit.Of(ItemKind.Breastplate)),
            };
            var enemies = new (string Name, Phazeless.AI.EnemyKind Kind, bool Elite, Loadout Holds)[]
            {
                ("brute", Phazeless.AI.EnemyKind.Brute, false, Loadout.Mace), ("brute-elite", Phazeless.AI.EnemyKind.Brute, true, Loadout.Mace),
                ("warden", Phazeless.AI.EnemyKind.Warden, false, Loadout.Greatsword),
                ("skeleton", Phazeless.AI.EnemyKind.Skeleton, false, Loadout.SwordShield), ("skeleton-elite", Phazeless.AI.EnemyKind.Skeleton, true, Loadout.Sword),
                ("skeleton-mail-helmet", Phazeless.AI.EnemyKind.Skeleton, false, Loadout.Mace),
                ("ghoul", Phazeless.AI.EnemyKind.Ghoul, false, Loadout.Dagger),
            };
            var names = new List<string>();
            var bodies = new List<ActiveRagdoll>();
            float x = 0f;
            foreach (var (name, clothes, wears) in people)
            {
                var go = new GameObject(name);
                go.transform.position = new Vector3(x, 0f, 0f);
                go.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
                _made.Add(go);
                go.SetActive(false);
                var body = go.AddComponent<ActiveRagdoll>();
                if (clothes.HasValue) body.ClothesColor = clothes.Value;
                go.SetActive(true);
                go.AddComponent<Health>();
                var arm = go.AddComponent<SwordArmController>();
                arm.Equip(Loadout.SwordShield);
                arm.EnsureInitialized();
                if (!wears.Nothing) go.AddComponent<Armour>().Wear(wears, asTold: true);
                names.Add(name); bodies.Add(body);
                x += 1.6f;
            }
            foreach (var (name, kind, elite, holds) in enemies)
            {
                var go = new GameObject(name);
                go.transform.position = new Vector3(x, 0f, 0f);
                go.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
                _made.Add(go);
                var brain = Phazeless.AI.SkeletonBuilder.Build(go, 3, look: elite ? Phazeless.AI.Elites.Tint(kind) : (Color?)null, loadout: holds, kind: kind,
                    wears: Phazeless.AI.Enemies.Of(kind).Wears);
                if (name.EndsWith("mail-helmet")) (go.GetComponent<Armour>() ?? go.AddComponent<Armour>()).Wear(Outfit.Of(ItemKind.Mail, ItemKind.Helmet), asTold: true);
                brain.enabled = false;
                var body = go.GetComponent<ActiveRagdoll>();
                if (elite) Phazeless.AI.Elites.Mark(body, kind, Phazeless.AI.EliteTrait.Quick);
                names.Add(name); bodies.Add(body);
                x += kind == Phazeless.AI.EnemyKind.Brute || kind == Phazeless.AI.EnemyKind.Warden ? 2f : 1.6f;
            }
            yield return new WaitForSeconds(0.6f);
            var mid = new Vector3((x - 1.6f) * 0.5f, 1f, 0f);
            Shoot("knights-row", mid, 8f, 0f, 14f);
            Shoot("knights-game", mid, 55f, 0f, 16f);
            for (int i = 0; i < bodies.Count; i++)
            {
                var at = bodies[i].Pelvis.position;
                at.y = 1.05f;
                Shoot("knight-" + names[i], at, 12f, 0f, 3.2f);
                Shoot("knight-" + names[i] + "-side", at, 12f, 60f, 3.2f);
            }
            // The fit: the first player's primitives drawn through the knight.
            foreach (var part in bodies[0].Parts) part.transform.Find("Visual").GetComponent<Renderer>().forceRenderingOff = false;
            var p0 = bodies[0].Pelvis.position;
            Shoot("knight-fit-front", p0 + Vector3.up * 0.05f, 5f, 0f, 2.8f);
            Shoot("knight-fit-side", p0 + Vector3.up * 0.05f, 5f, 90f, 2.8f);
            foreach (var part in bodies[0].Parts) part.transform.Find("Visual").GetComponent<Renderer>().forceRenderingOff = true;
            var hand = bodies[0].GetComponent<SwordArmController>().Sword.transform.position;
            Shoot("knight-hand", hand, 20f, 40f, 0.9f);
            Shoot("knight-hand-out", hand, 10f, -80f, 0.9f);
            var foot = bodies[0].Part(BodyPartId.FootR).transform.position;
            Shoot("knight-feet", foot + Vector3.left * 0.1f, 5f, 90f, 1.4f);
        }
    }
}
