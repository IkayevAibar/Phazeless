using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// The knight (the dark look's body model; "Medieval Knight | Sculpture | Game ready" by by__Rx,
    /// CC BY 4.0, see ThirdParty/Knight/LICENSE.txt) baked without its source. Its FBX carries a
    /// Mixamo animation that may not be redistributed, and the repository has no LFS budget for the
    /// full-size textures, so only the skinned meshes, a prefab of the rig and small textures are kept.
    ///
    /// To redo it: put the FBX at ThirdParty/Knight/Source/Knight.fbx and its textures
    /// (ID01..ID03_*.png) beside it (the folder is git-ignored), run
    /// -executeMethod Phazeless.EditorTools.KnightBake.Run (or the menu), then delete Source.
    /// </summary>
    public static class KnightBake
    {
        public const string Root = "Assets/_Phazeless/ThirdParty/Knight/";
        const string Source = Root + "Source/";
        const string Fbx = Source + "Knight.fbx";

        /// <summary>Where the game loads it from (Resources/Knight/...).</summary>
        const string Out = Root + "Resources/Knight/";
        const string Meshes = Root + "Baked/";
        const string BonePrefix = "mixamorig:";
        /// <summary>The model's crest, kept as its own renderer so that a variant can go without it.</summary>
        public const string CrestMesh = "Mohawks_low";
        const int AlbedoSize = 1024, DetailSize = 512;

        [MenuItem("Phazeless/Bake Knight", priority = 61)]
        public static void Run()
        {
            Prepare();
            var source = AssetDatabase.LoadAssetAtPath<GameObject>(Fbx);
            if (source == null) { Debug.Log("[Phazeless] Knight bake: no " + Fbx + ", left as it is"); return; }
            Directory.CreateDirectory(Out);
            Directory.CreateDirectory(Meshes);
            var go = Object.Instantiate(source);
            go.name = "Knight";
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            go.transform.localScale = Vector3.one;
            foreach (var a in go.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(a);
            foreach (var a in go.GetComponentsInChildren<Animation>(true)) Object.DestroyImmediate(a);
            var renderers = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var hips = go.GetComponentsInChildren<Transform>(true).First(t => t.name == BonePrefix + "Hips");

            // One bone list for all: every transform under the hips, parents first.
            var bones = hips.GetComponentsInChildren<Transform>(true).ToList();
            // Bound in the pose the FBX stands in (its bind pose: arms out, legs straight).
            var bind = bones.Select(b => b.worldToLocalMatrix * go.transform.localToWorldMatrix).ToArray();

            // By material: blinn1..3 are the texture sets ID01..ID03; the crest apart.
            var body = Combine(renderers.Where(r => r.name != CrestMesh).ToArray(), bones, bind, "Knight_Body", true);
            var crest = Combine(renderers.Where(r => r.name == CrestMesh).ToArray(), bones, bind, "Knight_Crest", false);

            foreach (var r in renderers) Object.DestroyImmediate(r.gameObject);
            foreach (var b in bones) b.name = b.name.Replace(BonePrefix, "");
            void Renderer(string name, Mesh mesh)
            {
                var child = new GameObject(name);
                child.transform.SetParent(go.transform, false);
                var smr = child.AddComponent<SkinnedMeshRenderer>();
                smr.sharedMesh = SaveMesh(mesh, name);
                smr.bones = bones.ToArray();
                smr.rootBone = hips;
                smr.sharedMaterials = new Material[0];
                smr.updateWhenOffscreen = true;
            }
            Renderer("Body", body);
            Renderer("Crest", crest);
            PrefabUtility.SaveAsPrefabAsset(go, Out + "Knight.prefab");
            Object.DestroyImmediate(go);

            for (int set = 1; set <= 3; set++) Textures(set);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[Phazeless] Knight bake: body {body.vertexCount} vertices in {body.subMeshCount} parts, crest {crest.vertexCount}, {bones.Count} bones");
        }

        /// <summary>
        /// The renderers' meshes as one, skinned to <paramref name="bones"/> bound at <paramref name="bind"/>:
        /// each vertex is skinned to where it is drawn now and bound there again (the same pose),
        /// so meshes from renderers with their own transforms come out right too. One sub-mesh per
        /// texture set when <paramref name="bySet"/>, else one.
        /// </summary>
        static Mesh Combine(SkinnedMeshRenderer[] renderers, List<Transform> bones, Matrix4x4[] bind, string name, bool bySet)
        {
            var pos = new List<Vector3>(); var nor = new List<Vector3>(); var tan = new List<Vector4>(); var uv = new List<Vector2>();
            var weights = new List<BoneWeight>();
            var tris = new[] { new List<int>(), new List<int>(), new List<int>() };
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < bones.Count; i++) index[bones[i]] = i;
            foreach (var r in renderers)
            {
                var m = r.sharedMesh;
                int set = bySet ? Mathf.Clamp(SetOf(r) - 1, 0, 2) : 0;
                var skin = new Matrix4x4[r.bones.Length];
                for (int i = 0; i < skin.Length; i++) skin[i] = r.bones[i].localToWorldMatrix * m.bindposes[i];
                var v = m.vertices; var n = m.normals; var t = m.tangents; var u = m.uv; var w = m.boneWeights;
                int start = pos.Count;
                for (int i = 0; i < v.Length; i++)
                {
                    var bw = w[i];
                    var M = Blend(skin, bw);
                    pos.Add(M.MultiplyPoint3x4(v[i]));
                    nor.Add(M.MultiplyVector(n[i]).normalized);
                    var tv = t.Length > 0 ? M.MultiplyVector(t[i]).normalized : Vector3.right;
                    tan.Add(new Vector4(tv.x, tv.y, tv.z, t.Length > 0 ? t[i].w : 1f));
                    uv.Add(u.Length > 0 ? u[i] : Vector2.zero);
                    weights.Add(new BoneWeight
                    {
                        boneIndex0 = index[r.bones[bw.boneIndex0]], weight0 = bw.weight0,
                        boneIndex1 = index[r.bones[bw.boneIndex1]], weight1 = bw.weight1,
                        boneIndex2 = index[r.bones[bw.boneIndex2]], weight2 = bw.weight2,
                        boneIndex3 = index[r.bones[bw.boneIndex3]], weight3 = bw.weight3,
                    });
                }
                for (int s = 0; s < m.subMeshCount; s++)
                    foreach (var i in m.GetTriangles(s)) tris[set].Add(start + i);
            }
            var mesh = new Mesh { name = name, indexFormat = pos.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.SetVertices(pos); mesh.SetNormals(nor); mesh.SetTangents(tan); mesh.SetUVs(0, uv);
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = bind;
            int subs = bySet ? 3 : 1;
            mesh.subMeshCount = subs;
            for (int s = 0; s < subs; s++) mesh.SetTriangles(tris[s], s);
            mesh.RecalculateBounds();
            return mesh;
        }

        static Matrix4x4 Blend(Matrix4x4[] skin, BoneWeight w)
        {
            var m = new Matrix4x4();
            void Add(int i, float k) { if (k <= 0f) return; var s = skin[i]; for (int e = 0; e < 16; e++) m[e] += s[e] * k; }
            Add(w.boneIndex0, w.weight0); Add(w.boneIndex1, w.weight1); Add(w.boneIndex2, w.weight2); Add(w.boneIndex3, w.weight3);
            return m;
        }

        /// <summary>Which texture set (1..3) a renderer of the FBX wears: its material is blinn1..3.</summary>
        static int SetOf(SkinnedMeshRenderer r)
        {
            var mat = r.sharedMaterial;
            if (mat != null && mat.name.StartsWith("blinn") && int.TryParse(mat.name.Substring(5, 1), out int k)) return k;
            Debug.LogWarning("[Phazeless] Knight bake: no texture set for " + r.name + " (" + (mat != null ? mat.name : "-") + ")");
            return 2;
        }

        static Mesh SaveMesh(Mesh mesh, string name)
        {
            string path = Meshes + "Knight_" + name + ".asset";
            AssetDatabase.DeleteAsset(path);
            AssetDatabase.CreateAsset(mesh, path);
            return mesh;
        }

        /// <summary>
        /// A texture set made small: colour (1024, JPG),
        /// normal map (512, GL: the DirectX green flipped) and AO/roughness/metal packed in r/g/b (512),
        /// as the Phazeless/GrimPBR shader reads them.
        /// </summary>
        static void Textures(int set)
        {
            string id = "ID0" + set + "_";
            var colour = Load(id + "Base_color");
            if (colour == null) { Debug.LogWarning("[Phazeless] Knight bake: no " + id + "Base_color.png"); return; }
            // ID02_alpha and ID03_alpha are no cut-outs (soft masks, black on whole plates and
            // leather that are plainly solid): the knight is opaque and they are not kept.
            var c1 = Resize(colour, AlbedoSize, (x, y, u, v) => colour.GetPixelBilinear(u, v));
            Write(c1, "Knight_" + set + "_Colour", false);
            var normal = Load(id + "Normal_DirectX");
            if (normal != null)
                Write(Resize(normal, DetailSize, (x, y, u, v) => { var c = normal.GetPixelBilinear(u, v); return new Color(c.r, 1f - c.g, c.b, 1f); }), "Knight_" + set + "_Normal", true);
            var ao = Load(id + "Mixed_AO"); var rough = Load(id + "Roughness"); var metal = Load(id + "Metallic");
            Write(Resize(colour, DetailSize, (x, y, u, v) => new Color(
                ao != null ? ao.GetPixelBilinear(u, v).r : 1f,
                rough != null ? rough.GetPixelBilinear(u, v).r : 0.6f,
                metal != null ? metal.GetPixelBilinear(u, v).r : 0f, 1f)), "Knight_" + set + "_Arm", false);
            foreach (var t in new[] { colour, normal, ao, rough, metal }) if (t != null) Object.DestroyImmediate(t);
        }

        /// <summary>A source PNG read as it is (linear values, not through an importer).</summary>
        static Texture2D Load(string name)
        {
            string path = Source + name + ".png";
            if (!File.Exists(path)) return null;
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            t.LoadImage(File.ReadAllBytes(path));
            return t;
        }

        /// <summary>A size × size picture from <paramref name="pixel"/>(x, y, u, v), sampling at pixel centres.</summary>
        static Texture2D Resize(Texture2D like, int size, System.Func<int, int, float, float, Color> pixel)
        {
            size = Mathf.Min(size, like.width);
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    px[y * size + x] = pixel(x, y, (x + 0.5f) / size, (y + 0.5f) / size);
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        /// <summary>PNG (lossless: normals) or JPG; its importer set for what it is.</summary>
        static void Write(Texture2D t, string name, bool png)
        {
            string path = Out + name + (png ? ".png" : ".jpg");
            foreach (var old in new[] { Out + name + ".png", Out + name + ".jpg" }) if (old != path) AssetDatabase.DeleteAsset(old);
            File.WriteAllBytes(path, png ? t.EncodeToPNG() : t.EncodeToJPG(90));
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.maxTextureSize = 1024;
            imp.mipmapEnabled = true;
            imp.textureCompression = TextureImporterCompression.CompressedHQ;
            if (name.EndsWith("_Normal")) imp.textureType = TextureImporterType.NormalMap;
            else if (name.EndsWith("_Arm")) imp.sRGBTexture = false;
            imp.SaveAndReimport();
        }

        [MenuItem("Phazeless/Probe Knight", priority = 62)]
        public static void Probe()
        {
            Prepare();
            var sb = new StringBuilder("[Phazeless] Knight probe\n");
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(Fbx);
            if (go == null) { Debug.Log("[Phazeless] Knight probe: no " + Fbx); return; }
            void Walk(Transform t, int depth)
            {
                sb.Append(new string(' ', depth * 2)).Append(t.name)
                  .Append($" lp={t.localPosition.ToString("F3")} lr={t.localRotation.eulerAngles.ToString("F1")} ls={t.localScale.ToString("F3")} wp={t.position.ToString("F3")}");
                foreach (var c in t.GetComponents<Component>()) if (!(c is Transform)) sb.Append(" [").Append(c.GetType().Name).Append(']');
                sb.Append('\n');
                foreach (Transform c in t) Walk(c, depth + 1);
            }
            Walk(go.transform, 0);
            foreach (var r in go.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var m = r.sharedMesh;
                sb.Append($"SMR {r.name} parent={r.transform.parent.name} mesh={m?.name} verts={m?.vertexCount} subs={m?.subMeshCount} bounds={m?.bounds} root={r.rootBone?.name} bones={r.bones.Length} mats={string.Join(",", r.sharedMaterials.Select(x => x == null ? "-" : x.name))}\n");
                if (m != null) for (int i = 0; i < m.subMeshCount; i++) sb.Append($"  sub{i} tris={m.GetSubMesh(i).indexCount / 3}\n");
                sb.Append("  bones: ").Append(string.Join(" ", r.bones.Select(b => b == null ? "-" : b.name))).Append('\n');
            }
            foreach (var f in go.GetComponentsInChildren<MeshFilter>(true))
                sb.Append($"MF {f.name} mesh={f.sharedMesh?.name} verts={f.sharedMesh?.vertexCount} bounds={f.sharedMesh?.bounds}\n");
            foreach (var a in AssetDatabase.LoadAllAssetsAtPath(Fbx)) sb.Append($"asset {a.GetType().Name} {a.name}\n");
            Debug.Log(sb.ToString());
            Sheet(go, System.Environment.GetEnvironmentVariable("PHAZELESS_KNIGHT_SHEET") ?? "Temp/knight-sheet");
        }

        /// <summary>Pictures of the model as imported: whole from four sides, then each mesh alone (to see what is what).</summary>
        static void Sheet(GameObject source, string dir)
        {
            Directory.CreateDirectory(dir);
            var go = Object.Instantiate(source);
            var cam = new GameObject("cam").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.3f, 0.32f, 0.35f);
            cam.orthographic = true;
            var light = new GameObject("light").AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(30f, 150f, 0f);
            RenderSettings.ambientLight = new Color(0.5f, 0.5f, 0.5f);
            var grey = new Material(Shader.Find("Standard")) { color = new Color(0.8f, 0.8f, 0.8f) };
            var red = new Material(Shader.Find("Standard")) { color = new Color(1f, 0.2f, 0.1f) };
            var all = go.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (var r in all) r.sharedMaterials = Enumerable.Repeat(grey, r.sharedMaterials.Length).ToArray();
            void Shot(string name, Vector3 centre, float size, float yaw)
            {
                cam.orthographicSize = size;
                cam.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
                cam.transform.position = centre - cam.transform.forward * 20f;
                cam.nearClipPlane = 0.1f; cam.farClipPlane = 60f;
                var rt = new RenderTexture(512, 512, 24);
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(512, 512, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, 512, 512), 0, 0);
                tex.Apply();
                File.WriteAllBytes(Path.Combine(dir, name + ".png"), tex.EncodeToPNG());
                RenderTexture.active = null; cam.targetTexture = null;
                Object.DestroyImmediate(rt); Object.DestroyImmediate(tex);
            }
            var whole = new Vector3(0f, 1.6f, 0f);
            Shot("all-front", whole, 2.2f, 180f); Shot("all-side", whole, 2.2f, 90f); Shot("all-back", whole, 2.2f, 0f);
            Shot("all-wide", new Vector3(0f, 1.5f, 2f), 6f, 90f);
            foreach (var r in all)
            {
                r.sharedMaterials = Enumerable.Repeat(red, r.sharedMaterials.Length).ToArray();
                Shot("part-" + r.name, whole, 2.2f, 150f);
                r.sharedMaterials = Enumerable.Repeat(grey, r.sharedMaterials.Length).ToArray();
            }
            Object.DestroyImmediate(go); Object.DestroyImmediate(cam.gameObject); Object.DestroyImmediate(light.gameObject);
        }

        /// <summary>The FBX imported as a rig with meshes only: no animation, no materials, no avatar.</summary>
        static void Prepare()
        {
            var imp = AssetImporter.GetAtPath(Fbx) as ModelImporter;
            if (imp == null) return;
            bool dirty = false;
            void Set<T>(T now, T want, System.Action set) { if (!Equals(now, want)) { set(); dirty = true; } }
            Set(imp.importAnimation, false, () => imp.importAnimation = false);
            Set(imp.animationType, ModelImporterAnimationType.Generic, () => imp.animationType = ModelImporterAnimationType.Generic);
            Set(imp.avatarSetup, ModelImporterAvatarSetup.NoAvatar, () => imp.avatarSetup = ModelImporterAvatarSetup.NoAvatar);
            // Its materials only name which texture set a mesh wears (ID01..ID03); none is kept.
            Set(imp.materialImportMode, ModelImporterMaterialImportMode.ImportStandard, () => imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard);
            Set(imp.isReadable, true, () => imp.isReadable = true);
            Set(imp.optimizeGameObjects, false, () => imp.optimizeGameObjects = false);
            if (dirty) imp.SaveAndReimport();
        }
    }
}
