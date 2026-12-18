using System.Collections;
using NUnit.Framework;
using Phazeless.Dungeon;
using Phazeless.Looks;
using UnityEngine;
using UnityEngine.TestTools;

namespace Phazeless.Tests
{
    /// <summary>
    /// A rough frame time of the dark look (only by name: [Explicit]): the floor of seed 12 built
    /// in the dark KayKit look, the game's camera over its first rooms, many frames rendered and
    /// read back (so the GPU has finished each). Logs "[LookFrameTime] ..." lines; compares one
    /// branch with another on the same machine, nothing more.
    /// </summary>
    [Explicit]
    public class LookFrameTime
    {
        [UnityTest]
        public IEnumerator DarkFloor()
        {
            Look.KayKitOn = true;
            Look.DarkOn = true;
            var cam = new GameObject("Timing Camera").AddComponent<Camera>();
            cam.fieldOfView = 45f;
            DarkAtmosphere.Scene();
            DarkAtmosphere.Camera(cam);
            var focus = new GameObject("Timing Focus").transform;
            cam.GetComponent<Lantern>().Over = focus;
            var layout = DungeonGenerator.Generate(12, DungeonParameters.Default);
            var world = DungeonBuilder.Build(layout, new KayKitDungeonModules(), null);
            yield return null;
            yield return new WaitForSeconds(0.5f);
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.DefaultHDR);
            var px = new Texture2D(1, 1, TextureFormat.RGBAHalf, false);
            cam.targetTexture = rt;
            for (int r = 0; r < Mathf.Min(3, layout.Rooms.Count); r++)
            {
                var c = layout.Rooms[r].Interior.Center;
                focus.position = new Vector3(c.x, 0f, c.y);
                cam.transform.rotation = Quaternion.Euler(55f, 20f * r, 0f);
                cam.transform.position = focus.position - cam.transform.forward * 16f;
                cam.GetComponent<Lantern>().SendMessage("LateUpdate");
                for (int w = 0; w < 10; w++) Frame(cam, rt, px);
                const int n = 200;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < n; i++) Frame(cam, rt, px);
                sw.Stop();
                Debug.Log(System.FormattableString.Invariant($"[LookFrameTime] room={r} frames={n} ms/frame={sw.Elapsed.TotalMilliseconds / n:F3} gpu={SystemInfo.graphicsDeviceName}"));
                yield return null;
            }
            cam.targetTexture = null;
            Object.Destroy(rt);
            Object.Destroy(px);
            Object.Destroy(world.gameObject);
            Object.Destroy(cam.gameObject);
            Object.Destroy(focus.gameObject);
            Look.KayKitOn = false;
            RenderSettings.fog = false;
            yield return null;
        }

        /// <summary>
        /// The same floor with ten fighters standing in its first room (two players, five
        /// skeletons, a ghoul, the brute and the warden), the camera over them: once with the
        /// realistic models, once with KayKit characters in their place (RigBody.Off), to compare.
        /// </summary>
        [UnityTest]
        public IEnumerator DarkFloorWithFighters()
        {
            Look.KayKitOn = true;
            Look.DarkOn = true;
            var cam = new GameObject("Timing Camera").AddComponent<Camera>();
            cam.fieldOfView = 45f;
            DarkAtmosphere.Scene();
            DarkAtmosphere.Camera(cam);
            var focus = new GameObject("Timing Focus").transform;
            cam.GetComponent<Lantern>().Over = focus;
            var layout = DungeonGenerator.Generate(12, DungeonParameters.Default);
            var world = DungeonBuilder.Build(layout, new KayKitDungeonModules(), null);
            var c = layout.Rooms[0].Interior.Center;
            focus.position = new Vector3(c.x, 0f, c.y);
            cam.transform.rotation = Quaternion.Euler(55f, 0f, 0f);
            cam.transform.position = focus.position - cam.transform.forward * 16f;
            var rt = new RenderTexture(1280, 720, 24, RenderTextureFormat.DefaultHDR);
            var px = new Texture2D(1, 1, TextureFormat.RGBAHalf, false);
            var kinds = new Phazeless.AI.EnemyKind?[] { null, null, Phazeless.AI.EnemyKind.Skeleton, Phazeless.AI.EnemyKind.Skeleton, Phazeless.AI.EnemyKind.Skeleton,
                Phazeless.AI.EnemyKind.Skeleton, Phazeless.AI.EnemyKind.Skeleton, Phazeless.AI.EnemyKind.Ghoul, Phazeless.AI.EnemyKind.Brute, Phazeless.AI.EnemyKind.Warden };
            foreach (bool knights in new[] { true, false })
            {
                RigBody.Off = !knights;
                var fighters = new GameObject("Fighters");
                for (int i = 0; i < kinds.Length; i++)
                {
                    var go = new GameObject("Fighter " + i);
                    go.transform.SetParent(fighters.transform, false);
                    go.transform.position = focus.position + new Vector3((i % 5 - 2) * 1.6f, 0f, (i / 5) * 2f - 1f);
                    if (kinds[i].HasValue)
                        Phazeless.AI.SkeletonBuilder.Build(go, 3 + i, kind: kinds[i].Value, loadout: kinds[i] == Phazeless.AI.EnemyKind.Brute ? Phazeless.Combat.Loadout.Mace : Phazeless.Combat.Loadout.SwordShield).enabled = false;
                    else
                    {
                        go.SetActive(false);
                        go.AddComponent<Phazeless.Character.ActiveRagdoll>();
                        go.SetActive(true);
                        go.AddComponent<Phazeless.Combat.Health>();
                        var arm = go.AddComponent<Phazeless.Combat.SwordArmController>();
                        arm.Equip(Phazeless.Combat.Loadout.SwordShield);
                        arm.EnsureInitialized();
                    }
                }
                yield return new WaitForSeconds(0.5f);
                cam.GetComponent<Lantern>().SendMessage("LateUpdate");
                cam.targetTexture = rt;
                // Whole frames (physics, the models following their bones, skinning, the camera
                // drawing into its texture), each read back so the GPU has finished it.
                cam.enabled = false;
                for (int w = 0; w < 10; w++) { yield return null; Frame(cam, rt, px); }
                const int n = 200;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < n; i++) { yield return null; Frame(cam, rt, px); }
                sw.Stop();
                cam.targetTexture = null;
                Debug.Log(System.FormattableString.Invariant($"[LookFrameTime] fighters={(knights ? "realistic" : "kaykit")} frames={n} ms/frame={sw.Elapsed.TotalMilliseconds / n:F3} gpu={SystemInfo.graphicsDeviceName}"));
                Object.Destroy(fighters);
                yield return null;
            }
            RigBody.Off = false;
            Object.Destroy(rt);
            Object.Destroy(px);
            Object.Destroy(world.gameObject);
            Object.Destroy(cam.gameObject);
            Object.Destroy(focus.gameObject);
            Look.KayKitOn = false;
            RenderSettings.fog = false;
            yield return null;
        }

        static void Frame(Camera cam, RenderTexture rt, Texture2D px)
        {
            cam.Render();
            RenderTexture.active = rt;
            px.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
            RenderTexture.active = null;
        }
    }
}
