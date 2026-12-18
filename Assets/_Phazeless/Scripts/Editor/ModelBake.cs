using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// The Sketchfab body models (CC BY 4.0; see each ThirdParty/&lt;Name&gt;/LICENSE.txt) baked without
    /// their sources: the knight (by__Rx), the skeleton (danielmclogan) and the warrior (kolopolo).
    /// Their FBX files carry animations that may not be redistributed, and the repository has no
    /// LFS budget for full-size textures, so only skinned meshes, a prefab of each rig and small
    /// textures are kept.
    ///
    /// Each model's meshes are merged: one renderer for the body, with one sub-mesh per texture
    /// set, and a renderer for each part shown only sometimes (the knight's crest, the warrior's
    /// helmet and mail). Every vertex is skinned to where it is drawn in the FBX's pose and bound
    /// there again, so meshes with transforms of their own come out right; the rig is kept in that
    /// pose. What the model holds (weapons, shield, scabbards) is left out.
    ///
    /// To redo one: put the FBX at ThirdParty/&lt;Name&gt;/Source/&lt;Name&gt;.fbx and its textures beside it
    /// (Source is git-ignored), run -executeMethod Phazeless.EditorTools.ModelBake.Run (or the
    /// menu; models without a source are left as they are), then delete Source.
    /// </summary>
    public static class ModelBake
    {
        public const string ThirdParty = "Assets/_Phazeless/ThirdParty/";

        /// <summary>A texture set's maps (file names in Source without extension; null: none).</summary>
        sealed class TextureSet
        {
            public string Colour, Normal, Rough, Metal, Occlusion;
            /// <summary>The normal map is DirectX's (green flipped for Unity).</summary>
            public bool DirectX;
        }

        sealed class Spec
        {
            public string Name;
            /// <summary>The bone everything hangs from, and a prefix taken off every bone's name.</summary>
            public string Root, Prefix = "";
            /// <summary>Which texture set (1..) an FBX material is.</summary>
            public System.Func<string, int> Set;
            public TextureSet[] Sets;
            /// <summary>Renderers of their own: the renderer's name and the FBX meshes in it. The rest goes into "Body".</summary>
            public (string Renderer, string[] Meshes)[] Apart = new (string, string[])[0];
            /// <summary>FBX meshes not kept.</summary>
            public string[] Leave = new string[0];
            /// <summary>Unskinned FBX meshes of the body, bound wholly to a bone.</summary>
            public (string Mesh, string Bone)[] Rigid = new (string, string)[0];
        }

        static TextureSet Knight(int i) => new TextureSet
        {
            Colour = $"ID0{i}_Base_color", Normal = $"ID0{i}_Normal_DirectX", DirectX = true,
            Rough = $"ID0{i}_Roughness", Metal = $"ID0{i}_Metallic", Occlusion = $"ID0{i}_Mixed_AO",
        };

        static readonly Spec[] Specs =
        {
            // Its materials blinn1..3 are the texture sets ID01..ID03.
            new Spec
            {
                Name = "Knight", Root = "mixamorig:Hips", Prefix = "mixamorig:",
                Set = m => m.StartsWith("blinn") && int.TryParse(m.Substring(5, 1), out int k) ? k : 2,
                Sets = new[] { Knight(1), Knight(2), Knight(3) },
                Apart = new[] { ("Crest", new[] { "Mohawks_low" }) },
            },
            // One mesh, a colour map only.
            new Spec
            {
                Name = "Skeleton", Root = "Bip01", Set = m => 1,
                Sets = new[] { new TextureSet { Colour = "Skeleton_Body_BaseColor" } },
            },
            // Mat_set_1 (quilted coat, mail, helmet), Mat_set_2 (head, hands, trousers, boots), Mat_orez (belt strap, arms).
            new Spec
            {
                Name = "Warrior", Root = "spine",
                Set = m => m.Contains("set_1") ? 1 : m.Contains("set_2") ? 2 : 3,
                Sets = new[]
                {
                    new TextureSet { Colour = "Base_set1", Normal = "Normal_set1", Rough = "Roughness_set1", Metal = "Metallic_set1" },
                    new TextureSet { Colour = "Base_set2", Normal = "Normal_set2", Rough = "Roughness_set2" },
                    new TextureSet { Colour = "Mat_orez_Base_color", Normal = "Mat_orez_Normal_OpenGL", Rough = "Mat_orez_Roughness", Metal = "Mat_orez_Metallic" },
                },
                Apart = new[] { ("Helmet", new[] { "helm", "Sphere.002" }), ("Mail", new[] { "kolczuga" }) },
                Leave = new[] { "miecz", "mieczPochwa", "noz", "nozPochwa", "siekiera", "tarcza", "umbo" },
                Rigid = new[] { ("pas", "spine.003") },
            },
        };

        const int AlbedoSize = 1024, DetailSize = 512;

        [MenuItem("Phazeless/Bake Sketchfab Models", priority = 61)]
        public static void Run()
        {
            foreach (var spec in Specs) Bake(spec);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        static void Bake(Spec spec)
        {
            string root = ThirdParty + spec.Name + "/", source = root + "Source/", fbx = source + spec.Name + ".fbx";
            string output = root + "Resources/" + spec.Name + "/", meshes = root + "Baked/";
            Prepare(fbx);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
            if (model == null) { Debug.Log("[Phazeless] Model bake: no " + fbx + ", left as it is"); return; }
            Directory.CreateDirectory(output);
            Directory.CreateDirectory(meshes);
            var go = Object.Instantiate(model);
            go.name = spec.Name;
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            go.transform.localScale = Vector3.one;
            foreach (var a in go.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(a);
            foreach (var a in go.GetComponentsInChildren<Animation>(true)) Object.DestroyImmediate(a);
            var top = go.GetComponentsInChildren<Transform>(true).First(t => t.name == spec.Root);

            // One bone list for all: the root and everything under it, parents first; bound in the FBX's pose.
            var bones = top.GetComponentsInChildren<Transform>(true).ToList();
            var bind = bones.Select(b => b.worldToLocalMatrix * go.transform.localToWorldMatrix).ToArray();
            var renderers = go.GetComponentsInChildren<Renderer>(true).Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToList();
            int sets = spec.Sets.Length;

            var made = new List<(string Name, Mesh Mesh)>();
            var apart = spec.Apart.SelectMany(a => a.Meshes).ToHashSet();
            made.Add(("Body", Combine(renderers.Where(r => !apart.Contains(r.name) && !spec.Leave.Contains(r.name)), spec, bones, bind, spec.Name + "_Body", sets)));
            foreach (var (name, list) in spec.Apart)
                made.Add((name, Combine(renderers.Where(r => list.Contains(r.name)), spec, bones, bind, spec.Name + "_" + name, sets)));

            foreach (var r in renderers) Object.DestroyImmediate(r.gameObject.GetComponent<Transform>().childCount == 0 ? r.gameObject : (Object)r);
            if (spec.Prefix.Length > 0) foreach (var b in bones) b.name = b.name.Replace(spec.Prefix, "");
            foreach (var (name, mesh) in made)
            {
                var child = new GameObject(name);
                child.transform.SetParent(go.transform, false);
                var smr = child.AddComponent<SkinnedMeshRenderer>();
                string path = meshes + spec.Name + "_" + name + ".asset";
                AssetDatabase.DeleteAsset(path);
                AssetDatabase.CreateAsset(mesh, path);
                smr.sharedMesh = mesh;
                smr.bones = bones.ToArray();
                smr.rootBone = top;
                smr.sharedMaterials = new Material[0];
                smr.updateWhenOffscreen = true;
            }
            // Whatever else the FBX had besides the rig (empty holders of the meshes) goes.
            foreach (Transform t in go.transform.Cast<Transform>().ToList())
                if (t != top && !t.IsChildOf(top) && !top.IsChildOf(t) && made.All(m => m.Name != t.name)) Object.DestroyImmediate(t.gameObject);
            PrefabUtility.SaveAsPrefabAsset(go, output + spec.Name + ".prefab");
            Object.DestroyImmediate(go);

            for (int s = 0; s < sets; s++) Textures(spec.Sets[s], source, output, spec.Name + "_" + (s + 1));
            Debug.Log($"[Phazeless] Model bake: {spec.Name}: " + string.Join(", ", made.Select(m => $"{m.Name} {m.Mesh.vertexCount} vertices")) + $", {bones.Count} bones");
        }

        /// <summary>
        /// The renderers' meshes as one, skinned to <paramref name="bones"/> bound at <paramref name="bind"/>
        /// (each vertex skinned to where it is drawn now and bound there again; an unskinned mesh
        /// bound wholly to its <see cref="Spec.Rigid"/> bone). One sub-mesh per texture set.
        /// </summary>
        static Mesh Combine(IEnumerable<Renderer> renderers, Spec spec, List<Transform> bones, Matrix4x4[] bind, string name, int sets)
        {
            var pos = new List<Vector3>(); var nor = new List<Vector3>(); var tan = new List<Vector4>(); var uv = new List<Vector2>();
            var weights = new List<BoneWeight>();
            var tris = Enumerable.Range(0, sets).Select(_ => new List<int>()).ToArray();
            var index = new Dictionary<Transform, int>();
            for (int i = 0; i < bones.Count; i++) index[bones[i]] = i;
            foreach (var r in renderers)
            {
                Mesh m; Matrix4x4[] skin; Transform[] from;
                if (r is SkinnedMeshRenderer smr)
                {
                    m = smr.sharedMesh;
                    from = smr.bones;
                    skin = new Matrix4x4[from.Length];
                    for (int i = 0; i < skin.Length; i++) skin[i] = from[i].localToWorldMatrix * m.bindposes[i];
                }
                else
                {
                    var rigid = spec.Rigid.FirstOrDefault(x => x.Mesh == r.name);
                    if (rigid.Mesh == null) { Debug.LogWarning("[Phazeless] Model bake: unskinned " + r.name + " left out"); continue; }
                    m = r.GetComponent<MeshFilter>().sharedMesh;
                    from = new[] { bones.First(b => b.name == rigid.Bone) };
                    skin = new[] { r.transform.localToWorldMatrix };
                }
                int set = Mathf.Clamp(spec.Set(r.sharedMaterial != null ? r.sharedMaterial.name : "") - 1, 0, sets - 1);
                var v = m.vertices; var n = m.normals; var t = m.tangents; var u = m.uv;
                var w = r is SkinnedMeshRenderer ? m.boneWeights : Enumerable.Repeat(new BoneWeight { weight0 = 1f }, v.Length).ToArray();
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
                        boneIndex0 = index[from[bw.boneIndex0]], weight0 = bw.weight0,
                        boneIndex1 = index[from[bw.boneIndex1]], weight1 = bw.weight1,
                        boneIndex2 = index[from[bw.boneIndex2]], weight2 = bw.weight2,
                        boneIndex3 = index[from[bw.boneIndex3]], weight3 = bw.weight3,
                    });
                }
                // A mirrored transform turns the faces inside out: wind them back.
                bool flip = r.transform.localToWorldMatrix.determinant < 0f;
                for (int s = 0; s < m.subMeshCount; s++)
                {
                    var tr = m.GetTriangles(s);
                    for (int i = 0; i < tr.Length; i += 3)
                    {
                        tris[set].Add(start + tr[i]);
                        tris[set].Add(start + (flip ? tr[i + 2] : tr[i + 1]));
                        tris[set].Add(start + (flip ? tr[i + 1] : tr[i + 2]));
                    }
                }
            }
            var mesh = new Mesh { name = name, indexFormat = pos.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            mesh.SetVertices(pos); mesh.SetNormals(nor); mesh.SetTangents(tan); mesh.SetUVs(0, uv);
            mesh.boneWeights = weights.ToArray();
            mesh.bindposes = bind;
            mesh.subMeshCount = sets;
            for (int s = 0; s < sets; s++) mesh.SetTriangles(tris[s], s);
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

        /// <summary>
        /// A texture set made small: colour (1024, JPG), normal map (512, OpenGL) and occlusion,
        /// roughness and metal packed in r/g/b (512), as the Phazeless/GrimPBR shader reads them.
        /// Maps a set does not have: no normal map; occlusion 1, roughness 0.7, metal 0.
        /// Opacity maps are not kept: the models are drawn opaque.
        /// </summary>
        static void Textures(TextureSet set, string source, string output, string name)
        {
            var colour = Load(source, set.Colour);
            if (colour == null) { Debug.LogWarning("[Phazeless] Model bake: no " + set.Colour); return; }
            Write(Resize(colour, AlbedoSize, (u, v) => colour.GetPixelBilinear(u, v)), output, name + "_Colour", false);
            var normal = Load(source, set.Normal);
            if (normal != null)
                Write(Resize(normal, DetailSize, (u, v) => { var c = normal.GetPixelBilinear(u, v); return new Color(c.r, set.DirectX ? 1f - c.g : c.g, c.b, 1f); }), output, name + "_Normal", true);
            var ao = Load(source, set.Occlusion); var rough = Load(source, set.Rough); var metal = Load(source, set.Metal);
            Write(Resize(colour, DetailSize, (u, v) => new Color(
                ao != null ? ao.GetPixelBilinear(u, v).r : 1f,
                rough != null ? rough.GetPixelBilinear(u, v).r : 0.7f,
                metal != null ? metal.GetPixelBilinear(u, v).r : 0f, 1f)), output, name + "_Arm", false);
            foreach (var t in new[] { colour, normal, ao, rough, metal }) if (t != null) Object.DestroyImmediate(t);
        }

        /// <summary>A source PNG or JPG read as it is (linear values, not through an importer).</summary>
        static Texture2D Load(string source, string name)
        {
            if (name == null) return null;
            foreach (var ext in new[] { ".png", ".jpg" })
            {
                string path = source + name + ext;
                if (!File.Exists(path)) continue;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
                t.LoadImage(File.ReadAllBytes(path));
                return t;
            }
            return null;
        }

        /// <summary>A size × size picture from <paramref name="pixel"/>(u, v), sampled at pixel centres.</summary>
        static Texture2D Resize(Texture2D like, int size, System.Func<float, float, Color> pixel)
        {
            size = Mathf.Min(size, like.width);
            var t = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    px[y * size + x] = pixel((x + 0.5f) / size, (y + 0.5f) / size);
            t.SetPixels(px);
            t.Apply();
            return t;
        }

        /// <summary>PNG (lossless: normals) or JPG; its importer set for what it is.</summary>
        static void Write(Texture2D t, string output, string name, bool png)
        {
            string path = output + name + (png ? ".png" : ".jpg");
            foreach (var old in new[] { output + name + ".png", output + name + ".jpg" }) if (old != path) AssetDatabase.DeleteAsset(old);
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

        /// <summary>The FBX imported as a rig with meshes only: no animation, no avatar; its materials only to tell the texture sets apart.</summary>
        static void Prepare(string fbx)
        {
            var imp = AssetImporter.GetAtPath(fbx) as ModelImporter;
            if (imp == null) return;
            bool dirty = false;
            void Set<T>(T now, T want, System.Action set) { if (!Equals(now, want)) { set(); dirty = true; } }
            Set(imp.importAnimation, false, () => imp.importAnimation = false);
            Set(imp.animationType, ModelImporterAnimationType.Generic, () => imp.animationType = ModelImporterAnimationType.Generic);
            Set(imp.avatarSetup, ModelImporterAvatarSetup.NoAvatar, () => imp.avatarSetup = ModelImporterAvatarSetup.NoAvatar);
            Set(imp.materialImportMode, ModelImporterMaterialImportMode.ImportStandard, () => imp.materialImportMode = ModelImporterMaterialImportMode.ImportStandard);
            Set(imp.isReadable, true, () => imp.isReadable = true);
            Set(imp.optimizeGameObjects, false, () => imp.optimizeGameObjects = false);
            if (dirty) imp.SaveAndReimport();
        }
    }
}
