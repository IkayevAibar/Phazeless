using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Unity has no glTF importer of its own and the project downloads no package for one: this
    /// reads the plain glTF 2.0 files of the Poly Haven models (a .gltf with its .bin beside it)
    /// into a prefab of meshes. Only what those files use: nodes with translation, rotation and
    /// scale, meshes of indexed triangles with POSITION, NORMAL and TEXCOORD_0 (float), one
    /// submesh per primitive (a second material: a second submesh). No materials, images,
    /// skins or animations: the game makes the materials (Phazeless.Looks.PolyHaven), and
    /// the meshes get no collider. glTF is right-handed, Unity left-handed: x is mirrored, the
    /// triangles turned round and v flipped (glTF's texture origin is the top left).
    /// </summary>
    [ScriptedImporter(1, "gltf")]
    public sealed class GltfMeshImporter : ScriptedImporter
    {
        [Serializable] class Root { public Scene[] scenes; public int scene; public Node[] nodes; public MeshDef[] meshes; public Accessor[] accessors; public View[] bufferViews; public Buffer[] buffers; }
        [Serializable] class Scene { public int[] nodes; }
        [Serializable] class Node { public string name; public int mesh = -1; public float[] translation; public float[] rotation; public float[] scale; public int[] children; }
        [Serializable] class MeshDef { public string name; public Primitive[] primitives; }
        [Serializable] class Primitive { public Attributes attributes; public int indices = -1; public int material; public int mode = 4; }
        [Serializable] class Attributes { public int POSITION = -1; public int NORMAL = -1; public int TEXCOORD_0 = -1; }
        [Serializable] class Accessor { public int bufferView = -1; public int byteOffset; public int componentType; public int count; public string type; }
        [Serializable] class View { public int buffer; public int byteOffset; public int byteLength; public int byteStride; }
        [Serializable] class Buffer { public string uri; public int byteLength; }

        const int Float = 5126, UByte = 5121, UShort = 5123, UInt = 5125;

        public override void OnImportAsset(AssetImportContext ctx)
        {
            string json = File.ReadAllText(ctx.assetPath);
            var g = JsonUtility.FromJson<Root>(json);
            string dir = Path.GetDirectoryName(ctx.assetPath);
            var buffers = new List<byte[]>();
            foreach (var b in g.buffers)
            {
                if (string.IsNullOrEmpty(b.uri) || b.uri.StartsWith("data:", StringComparison.Ordinal))
                    throw new Exception("glTF: only a buffer in its own file is read: " + ctx.assetPath);
                string path = Path.Combine(dir, Uri.UnescapeDataString(b.uri)).Replace('\\', '/');
                ctx.DependsOnSourceAsset(path);
                buffers.Add(File.ReadAllBytes(path));
            }

            var meshes = new Mesh[g.meshes.Length];
            for (int m = 0; m < g.meshes.Length; m++)
            {
                meshes[m] = BuildMesh(g, buffers, g.meshes[m], Path.GetFileNameWithoutExtension(ctx.assetPath) + "_" + m);
                ctx.AddObjectToAsset("mesh" + m, meshes[m]);
            }

            var root = new GameObject(Path.GetFileNameWithoutExtension(ctx.assetPath));
            int[] top = g.scenes != null && g.scenes.Length > 0 ? g.scenes[Mathf.Clamp(g.scene, 0, g.scenes.Length - 1)].nodes : AllNodes(g);
            foreach (int n in top) AddNode(g, n, root.transform, meshes);
            ctx.AddObjectToAsset("root", root);
            ctx.SetMainObject(root);
        }

        static int[] AllNodes(Root g)
        {
            var all = new int[g.nodes.Length];
            for (int i = 0; i < all.Length; i++) all[i] = i;
            return all;
        }

        static void AddNode(Root g, int index, Transform parent, Mesh[] meshes)
        {
            var n = g.nodes[index];
            var go = new GameObject(string.IsNullOrEmpty(n.name) ? "node" + index : n.name);
            go.transform.SetParent(parent, false);
            if (n.translation != null && n.translation.Length == 3) go.transform.localPosition = new Vector3(-n.translation[0], n.translation[1], n.translation[2]);
            if (n.rotation != null && n.rotation.Length == 4) go.transform.localRotation = new Quaternion(n.rotation[0], -n.rotation[1], -n.rotation[2], n.rotation[3]);
            if (n.scale != null && n.scale.Length == 3) go.transform.localScale = new Vector3(n.scale[0], n.scale[1], n.scale[2]);
            if (n.mesh >= 0 && n.mesh < meshes.Length)
            {
                go.AddComponent<MeshFilter>().sharedMesh = meshes[n.mesh];
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterials = new Material[meshes[n.mesh].subMeshCount];
            }
            if (n.children != null) foreach (int c in n.children) AddNode(g, c, go.transform, meshes);
        }

        static Mesh BuildMesh(Root g, List<byte[]> buffers, MeshDef def, string name)
        {
            var pos = new List<Vector3>();
            var nor = new List<Vector3>();
            var uv = new List<Vector2>();
            var subs = new List<int[]>();
            foreach (var p in def.primitives)
            {
                if (p.mode != 4) throw new Exception("glTF: only triangles are read (" + name + ")");
                int start = pos.Count;
                var ps = ReadVectors(g, buffers, p.attributes.POSITION, 3);
                var ns = ReadVectors(g, buffers, p.attributes.NORMAL, 3);
                var ts = p.attributes.TEXCOORD_0 >= 0 ? ReadVectors(g, buffers, p.attributes.TEXCOORD_0, 2) : null;
                for (int i = 0; i < ps.Length / 3; i++)
                {
                    pos.Add(new Vector3(-ps[i * 3], ps[i * 3 + 1], ps[i * 3 + 2]));
                    nor.Add(new Vector3(-ns[i * 3], ns[i * 3 + 1], ns[i * 3 + 2]));
                    uv.Add(ts != null ? new Vector2(ts[i * 2], 1f - ts[i * 2 + 1]) : Vector2.zero);
                }
                int[] idx = p.indices >= 0 ? ReadIndices(g, buffers, p.indices) : Sequence(ps.Length / 3);
                var tri = new int[idx.Length];
                for (int i = 0; i + 2 < idx.Length; i += 3)
                {
                    tri[i] = idx[i] + start;
                    tri[i + 1] = idx[i + 2] + start;
                    tri[i + 2] = idx[i + 1] + start;
                }
                subs.Add(tri);
            }
            var mesh = new Mesh { name = name };
            if (pos.Count > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(pos);
            mesh.SetNormals(nor);
            mesh.SetUVs(0, uv);
            mesh.subMeshCount = subs.Count;
            for (int s = 0; s < subs.Count; s++) mesh.SetTriangles(subs[s], s);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        static int[] Sequence(int n)
        {
            var a = new int[n];
            for (int i = 0; i < n; i++) a[i] = i;
            return a;
        }

        static float[] ReadVectors(Root g, List<byte[]> buffers, int accessor, int size)
        {
            var a = g.accessors[accessor];
            if (a.componentType != Float) throw new Exception("glTF: vertex data must be float");
            var v = g.bufferViews[a.bufferView];
            var bytes = buffers[v.buffer];
            int stride = v.byteStride > 0 ? v.byteStride : size * 4;
            var o = new float[a.count * size];
            for (int i = 0; i < a.count; i++)
                for (int k = 0; k < size; k++)
                    o[i * size + k] = BitConverter.ToSingle(bytes, v.byteOffset + a.byteOffset + i * stride + k * 4);
            return o;
        }

        static int[] ReadIndices(Root g, List<byte[]> buffers, int accessor)
        {
            var a = g.accessors[accessor];
            var v = g.bufferViews[a.bufferView];
            var bytes = buffers[v.buffer];
            int at = v.byteOffset + a.byteOffset;
            var o = new int[a.count];
            for (int i = 0; i < a.count; i++)
            {
                switch (a.componentType)
                {
                    case UByte: o[i] = bytes[at + i]; break;
                    case UShort: o[i] = BitConverter.ToUInt16(bytes, at + i * 2); break;
                    case UInt: o[i] = (int)BitConverter.ToUInt32(bytes, at + i * 4); break;
                    default: throw new Exception("glTF: unknown index type " + a.componentType);
                }
            }
            return o;
        }
    }

    /// <summary>
    /// How the Poly Haven textures (Assets/_Phazeless/ThirdParty/PolyHaven, CC0) are imported:
    /// *_nor_gl a normal map (OpenGL's green up is Unity's), *_arm linear (ambient occlusion,
    /// roughness, metalness in r, g, b), *_diff colour; all repeat, with mipmaps and some
    /// anisotropy for the floor seen at a slant; at most 1024 (the files are already that size).
    /// </summary>
    public sealed class PolyHavenImport : AssetPostprocessor
    {
        public const string Root = "Assets/_Phazeless/ThirdParty/PolyHaven/";
        /// <summary>The modular dungeon set (CC BY 4.0): its maps are named and packed the same way.</summary>
        public const string SetRoot = "Assets/_Phazeless/ThirdParty/DungeonSet/";

        public override uint GetVersion() => 2;

        void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(Root, StringComparison.Ordinal) && !assetPath.StartsWith(SetRoot, StringComparison.Ordinal)) return;
            var t = (TextureImporter)assetImporter;
            string file = Path.GetFileNameWithoutExtension(assetPath);
            t.mipmapEnabled = true;
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Trilinear;
            t.anisoLevel = 4;
            t.maxTextureSize = 1024;
            t.textureCompression = TextureImporterCompression.Compressed;
            if (file.EndsWith("_nor_gl", StringComparison.Ordinal)) t.textureType = TextureImporterType.NormalMap;
            else
            {
                t.textureType = TextureImporterType.Default;
                t.sRGBTexture = !file.EndsWith("_arm", StringComparison.Ordinal);
            }
        }
    }
}
