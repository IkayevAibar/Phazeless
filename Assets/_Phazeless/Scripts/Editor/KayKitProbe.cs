using System.Text;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>Batch: writes the size of every KayKit model and the bind pose of the characters' bones (-phazelessProbeTo file).</summary>
    public static class KayKitProbe
    {
        public static void Run()
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, "-phazelessProbeTo");
            string path = i >= 0 ? args[i + 1] : "kaykit-probe.txt";
            var sb = new StringBuilder();
            foreach (var guid in AssetDatabase.FindAssets("t:GameObject", new[] { KayKitImport.Root.TrimEnd('/') }))
            {
                var p = AssetDatabase.GUIDToAssetPath(guid);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(p);
                var go = Object.Instantiate(prefab);
                var b = new Bounds();
                bool any = false;
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                {
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
                sb.AppendLine($"{p} root rot {go.transform.rotation.eulerAngles} scale {go.transform.localScale} bounds c {b.center:F3} s {b.size:F3}");
                foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                    sb.AppendLine($"   R {r.name} ({r.GetType().Name}) c {r.bounds.center:F3} s {r.bounds.size:F3} parent {r.transform.parent?.name}");
                if (go.GetComponentInChildren<SkinnedMeshRenderer>(true) != null)
                    foreach (var t in go.GetComponentsInChildren<Transform>(true))
                        sb.AppendLine($"   T {t.name} parent {t.parent?.name} pos {t.position:F3} rot {t.rotation.eulerAngles:F1} lscale {t.localScale:F2}");
                foreach (var c in go.GetComponentsInChildren<Component>(true))
                    if (!(c is Transform) && !(c is Renderer) && !(c is MeshFilter)) sb.AppendLine($"   C {c.GetType().Name} on {c.name}");
                Object.DestroyImmediate(go);
            }
            System.IO.File.WriteAllText(path, sb.ToString());
            Debug.Log("[Phazeless] KayKit probe written to " + path);
        }
    }
}
