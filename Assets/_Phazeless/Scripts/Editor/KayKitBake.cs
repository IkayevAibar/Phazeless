using System.IO;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// The KayKit characters without their animations. Each character's FBX is about 20 MB, nearly all
    /// of it 76 animations the game does not use (its bodies are ragdolls), and the repository has no
    /// LFS budget for them. So the character is kept as a prefab (rig and renderers) under
    /// Resources/KayKit/&lt;pack&gt;/&lt;Name&gt;.prefab, with its meshes beside it in Baked/&lt;Name&gt;/
    /// (a few hundred kB), and the FBX is not in the project.
    ///
    /// To redo one: put the pack's FBX (from the KayKit packs, Characters/fbx) at
    /// Assets/_Phazeless/ThirdParty/KayKit/&lt;pack&gt;/Resources/KayKit/&lt;pack&gt;/&lt;Name&gt;.fbx, run
    /// -executeMethod Phazeless.EditorTools.KayKitBake.Run (or the menu), then delete the FBX and its
    /// .meta.
    /// </summary>
    public static class KayKitBake
    {
        static readonly (string Pack, string Name)[] Characters =
        {
            ("Adventurers", "Knight"), ("Adventurers", "Barbarian"),
            ("Skeletons", "Skeleton_Minion"), ("Skeletons", "Skeleton_Warrior"), ("Skeletons", "Skeleton_Rogue"),
        };

        [MenuItem("Phazeless/Bake KayKit Characters", priority = 60)]
        public static void Run()
        {
            int baked = 0;
            foreach (var (pack, name) in Characters)
            {
                string folder = KayKitImport.Root + pack + "/Resources/KayKit/" + pack + "/";
                string fbx = folder + name + ".fbx";
                var source = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
                if (source == null) { Debug.Log("[Phazeless] KayKit bake: no " + fbx + ", left as it is"); continue; }
                string meshes = KayKitImport.Root + pack + "/Baked/" + name;
                Directory.CreateDirectory(meshes);
                var go = Object.Instantiate(source);
                go.name = name;
                foreach (var a in go.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(a);
                foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    r.sharedMesh = Save(r.sharedMesh, meshes, r.name);
                    r.sharedMaterials = new Material[0];
                }
                foreach (var f in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    f.sharedMesh = Save(f.sharedMesh, meshes, f.name);
                    if (f.TryGetComponent<MeshRenderer>(out var mr)) mr.sharedMaterials = new Material[0];
                }
                PrefabUtility.SaveAsPrefabAsset(go, folder + name + ".prefab");
                Object.DestroyImmediate(go);
                baked++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[Phazeless] KayKit bake: {baked} character(s) baked");
        }

        static Mesh Save(Mesh mesh, string folder, string name)
        {
            if (mesh == null) return null;
            var copy = Object.Instantiate(mesh);
            copy.name = name;
            string path = folder + "/" + name + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(copy, path);
            return copy;
        }
    }
}
