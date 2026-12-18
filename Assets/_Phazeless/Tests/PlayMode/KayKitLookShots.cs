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
    }
}
