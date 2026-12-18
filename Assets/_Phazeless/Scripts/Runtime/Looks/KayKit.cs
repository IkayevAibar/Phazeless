using System.Collections.Generic;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// Which look the game has: the KayKit models (CC0, Assets/_Phazeless/ThirdParty/KayKit) or
    /// the old primitives. Only looks: every collider, body, mass and joint is the same either way.
    /// The KayKit look comes dark (<see cref="DarkOn"/>: torchlight, a grim grade, muted materials,
    /// human proportions) unless started with <see cref="BrightOption"/>, which is the KayKit look
    /// as it was first made, for comparing.
    /// The built game shows the dark KayKit look unless started with <see cref="PrimitiveOption"/>
    /// or <see cref="BrightOption"/>; the editor (tests, measurements) shows the primitives unless
    /// started with <see cref="KayKitOption"/> (dark) or <see cref="BrightOption"/>, or a test sets
    /// <see cref="KayKitOn"/>. Batch players (the smoke test) build KayKit too.
    /// </summary>
    public static class Look
    {
        public const string PrimitiveOption = "-phazelessPrimitiveLook";
        public const string KayKitOption = "-phazelessKayKitLook";
        public const string BrightOption = "-phazelessBrightLook";

        static bool? _kayKit, _dark;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { _kayKit = null; _dark = null; }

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

        /// <summary>
        /// True: the KayKit look is on and dark (see <see cref="DarkAtmosphere"/>); false with the
        /// primitives or the bright KayKit look. Setting it (tests) does not turn KayKit on.
        /// </summary>
        public static bool DarkOn
        {
            get
            {
                if (!_dark.HasValue) _dark = DecideDark(System.Environment.GetCommandLineArgs());
                return _dark.Value && KayKitOn;
            }
            set => _dark = value;
        }

        public static bool Decide(string[] args, bool editor)
        {
            if (System.Array.IndexOf(args, PrimitiveOption) >= 0) return false;
            if (System.Array.IndexOf(args, KayKitOption) >= 0 || System.Array.IndexOf(args, BrightOption) >= 0) return KayKit.Present;
            return !editor && KayKit.Present;
        }

        /// <summary>Whether a KayKit look would be the dark one: unless <see cref="BrightOption"/> is given.</summary>
        public static bool DecideDark(string[] args) => System.Array.IndexOf(args, BrightOption) < 0;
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

        /// <summary>A pack's colour atlas (for the dark look's real surfaces, which read it to tell wood from iron).</summary>
        public static Texture Atlas(string pack, string name) => Texture(pack, name);

        /// <summary>What a material is on, for the dark look's grade (<see cref="Look.DarkOn"/>); the bright look ignores it.</summary>
        public enum Surface { Stone, Shade, Body, Bone, Steel, Fire }

        public const string GrimShaderPath = "Shaders/PhazelessGrim";

        /// <summary>One shared material per atlas and tint (and, in the dark look, surface). White: the atlas as it is.</summary>
        public static Material Material(string pack, string texture, Color? tint = null, Surface surface = Surface.Stone)
        {
            var c = tint ?? Color.white;
            bool dark = Look.DarkOn;
            string key = $"{pack}/{texture}/{ColorUtility.ToHtmlStringRGBA(c)}" + (dark ? "/dark/" + surface : "");
            if (Materials.TryGetValue(key, out var mat) && mat != null) return mat;
            var grim = dark ? Resources.Load<Shader>(GrimShaderPath) : null;
            if (grim != null && grim.isSupported)
            {
                mat = new Material(grim) { name = "KayKit grim " + texture, color = c, mainTexture = Texture(pack, texture) };
                Grade(mat, surface);
            }
            else
            {
                var b = RuntimeMaterials.Base;
                mat = new Material(b) { name = "KayKit " + texture, color = dark ? c * new Color(0.6f, 0.6f, 0.62f) : c, mainTexture = Texture(pack, texture) };
                // The packs are matte: the base's smoothness makes them look wet.
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.12f);
            }
            Materials[key] = mat;
            return mat;
        }

        /// <summary>A plain colour in the grim shader (stone, iron: no atlas); the base's material where the shader cannot be had. The caller owns it.</summary>
        public static Material Plain(Color c, Surface surface)
        {
            var grim = Resources.Load<Shader>(GrimShaderPath);
            if (grim == null || !grim.isSupported) return RuntimeMaterials.Create(c * new Color(0.6f, 0.6f, 0.62f));
            var mat = new Material(grim) { name = "Grim " + surface, color = c };
            Grade(mat, surface);
            return mat;
        }

        /// <summary>The dark look's settings of the grim shader for each surface.</summary>
        static void Grade(Material m, Surface s)
        {
            // Saturation, brightness, steel, world grime, its scale, edges, grime low on walls, glow, smoothness.
            void Set(float sat, float dark, float metal, float noise, float scale, float edge, float low, float fire, float smooth)
            {
                m.SetFloat("_Saturation", sat); m.SetFloat("_Darken", dark); m.SetFloat("_Metal", metal);
                m.SetFloat("_Noise", noise); m.SetFloat("_NoiseScale", scale); m.SetFloat("_Edge", edge);
                m.SetFloat("_Low", low); m.SetFloat("_Fire", fire); m.SetFloat("_Smooth", smooth);
                // People's pale plate is steel too; a skeleton's pale grey is bone.
                m.SetFloat("_MetalMax", s == Surface.Bone ? 0.72f : 0.95f);
            }
            switch (s)
            {
                case Surface.Stone: Set(0.4f, 0.62f, 0f, 0.8f, 1.1f, 0.25f, 0.7f, 0f, 0.1f); break;
                case Surface.Shade: Set(0.35f, 0.46f, 0f, 0.8f, 1.1f, 0.25f, 0.7f, 0f, 0.08f); break;
                case Surface.Body: Set(0.5f, 0.78f, 0.9f, 0f, 1f, 0.45f, 0f, 0f, 0.14f); break;
                case Surface.Bone: Set(0.5f, 0.78f, 0.9f, 0f, 1f, 0.45f, 0f, 0f, 0.14f); break;
                case Surface.Steel: Set(0.45f, 0.75f, 1f, 0f, 1f, 0.3f, 0f, 0f, 0.15f); break;
                case Surface.Fire: Set(0.5f, 0.38f, 0.6f, 0.3f, 2f, 0.2f, 0f, 3f, 0.1f); break;
            }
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
