using System.Collections.Generic;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// Which look the game has: the KayKit models (CC0, Assets/_Phazeless/ThirdParty/KayKit) or
    /// the old primitives. Only looks: every collider, body, mass and joint is the same either way.
    /// The built game shows KayKit unless started with <see cref="PrimitiveOption"/>; the editor
    /// (tests, measurements) shows the primitives unless started with <see cref="KayKitOption"/>
    /// or a test sets <see cref="KayKitOn"/>. Batch players (the smoke test) build KayKit too.
    /// </summary>
    public static class Look
    {
        public const string PrimitiveOption = "-phazelessPrimitiveLook";
        public const string KayKitOption = "-phazelessKayKitLook";

        static bool? _kayKit;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => _kayKit = null;

        /// <summary>True: what is built from now on wears the KayKit models. Set by tests; null-reset on entering Play mode.</summary>
        public static bool KayKitOn
        {
            get
            {
                if (!_kayKit.HasValue) _kayKit = Decide(System.Environment.GetCommandLineArgs(), Application.isEditor);
                return _kayKit.Value;
            }
            set => _kayKit = value;
        }

        public static bool Decide(string[] args, bool editor)
        {
            if (System.Array.IndexOf(args, PrimitiveOption) >= 0) return false;
            if (System.Array.IndexOf(args, KayKitOption) >= 0) return KayKit.Present;
            return !editor && KayKit.Present;
        }
    }

    /// <summary>
    /// The KayKit models, loaded from Resources (KayKit/&lt;pack&gt;/&lt;name&gt;), and their
    /// materials: copies of the project's lit material (<see cref="RuntimeMaterials"/>, so the
    /// build has their shader) with the pack's colour atlas on them.
    /// </summary>
    public static class KayKit
    {
        public const string Dungeon = "Dungeon", Adventurers = "Adventurers", Skeletons = "Skeletons";
        public const string DungeonTexture = "dungeon_texture", KnightTexture = "knight_texture", BarbarianTexture = "barbarian_texture",
            RogueTexture = "rogue_texture", SkeletonTexture = "skeleton_texture";

        static readonly Dictionary<string, GameObject> Models = new Dictionary<string, GameObject>();
        static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static bool? _present;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Models.Clear();
            Materials.Clear();
            _present = null;
        }

        /// <summary>The packs are in this build (a wall and the dungeon's atlas load).</summary>
        public static bool Present
        {
            get
            {
                if (!_present.HasValue) _present = Model(Dungeon, "wall") != null && Texture(Dungeon, DungeonTexture) != null;
                return _present.Value;
            }
        }

        public static GameObject Model(string pack, string name)
        {
            string key = pack + "/" + name;
            if (Models.TryGetValue(key, out var m) && m != null) return m;
            m = Resources.Load<GameObject>("KayKit/" + key);
            if (m == null) Debug.LogWarning("[Phazeless] KayKit model missing: " + key);
            Models[key] = m;
            return m;
        }

        static Texture Texture(string pack, string name) => Resources.Load<Texture2D>("KayKit/" + pack + "/" + name);

        /// <summary>One shared material per atlas and tint. White: the atlas as it is.</summary>
        public static Material Material(string pack, string texture, Color? tint = null)
        {
            var c = tint ?? Color.white;
            string key = $"{pack}/{texture}/{ColorUtility.ToHtmlStringRGBA(c)}";
            if (Materials.TryGetValue(key, out var mat) && mat != null) return mat;
            var b = RuntimeMaterials.Base;
            mat = new Material(b) { name = "KayKit " + texture, color = c, mainTexture = Texture(pack, texture) };
            // The packs are matte: the base's smoothness makes them look wet.
            if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.12f);
            Materials[key] = mat;
            return mat;
        }

        /// <summary>
        /// A copy of a model under <paramref name="parent"/>, every renderer on <paramref name="material"/>,
        /// with no collider and nothing that moves by itself. Null if the model is missing.
        /// </summary>
        public static GameObject Spawn(string pack, string name, Material material, Transform parent)
        {
            var prefab = Model(pack, name);
            if (prefab == null) return null;
            var go = Object.Instantiate(prefab, parent, false);
            go.name = name;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            foreach (var a in go.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(a);
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = material;
                if (mats.Length == 0) mats = new[] { material };
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            }
            return go;
        }

        /// <summary>The bounds of everything a spawned model shows, in <paramref name="space"/>'s frame (meshes' own bounds, so it works before any frame is drawn).</summary>
        public static Bounds LocalBounds(GameObject model, Transform space)
        {
            var b = new Bounds();
            bool any = false;
            foreach (var mf in model.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                Encapsulate(ref b, ref any, mf.sharedMesh.bounds, mf.transform, space);
            }
            foreach (var sm in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (sm.sharedMesh == null) continue;
                Encapsulate(ref b, ref any, sm.sharedMesh.bounds, sm.transform, space);
            }
            return b;
        }

        static void Encapsulate(ref Bounds b, ref bool any, Bounds local, Transform from, Transform space)
        {
            var c = local.center;
            var e = local.extents;
            for (int i = 0; i < 8; i++)
            {
                var corner = c + new Vector3((i & 1) == 0 ? -e.x : e.x, (i & 2) == 0 ? -e.y : e.y, (i & 4) == 0 ? -e.z : e.z);
                var p = space.InverseTransformPoint(from.TransformPoint(corner));
                if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
            }
        }
    }
}
