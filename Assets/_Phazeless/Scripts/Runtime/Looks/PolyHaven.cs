using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// The dark look's real surfaces and props, from Poly Haven (CC0, Assets/_Phazeless/ThirdParty/PolyHaven,
    /// loaded from Resources/PolyHaven): scanned brick, cobblestones, old planks and rusty iron in
    /// <see cref="ShaderPath"/>, projected onto the KayKit pieces (whose UVs are an atlas), and five
    /// props with their own textures. Only in the dark look (<see cref="Look.DarkOn"/>): the bright and
    /// primitive looks never call this. Everything here is looks only: nothing has a collider.
    /// Where the shader or a texture is missing every method returns null and the caller keeps its
    /// KayKit material or model.
    /// </summary>
    public static class PolyHaven
    {
        public const string ShaderPath = "Shaders/PhazelessGrimPBR";
        public const string Brick = "castle_brick_07", Cobble = "cobblestone_floor_001", Planks = "old_planks_02", Rust = "rusty_metal_04";
        public const string Crate = "wooden_crate_01", Lantern = "wooden_lantern_01", FirePit = "stone_fire_pit", Gate = "large_iron_gate", Drum = "Barrel_01";

        /// <summary>What a projected material is on.</summary>
        public enum Use
        {
            /// <summary>Brick walls, pillars, door posts (world projection).</summary>
            Wall,
            /// <summary>The rooms' floor (world projection).</summary>
            Floor,
            /// <summary>Corridors' floor: the same cobbles, darker.</summary>
            CorridorFloor,
            /// <summary>KayKit wooden things (barrels, kegs, boxes) whose grey swatches are iron (object projection).</summary>
            Wood,
            /// <summary>A pushable crate: as <see cref="Wood"/>, projected from the object so it stays on it when kicked.</summary>
            LooseWood,
            /// <summary>Wall torches: wood, iron and a glowing flame (world projection: they never move).</summary>
            Torch,
            /// <summary>Iron (the brazier), projected from the object.</summary>
            Iron,
            /// <summary>Rubble: cobbles from the object.</summary>
            Rubble,
            /// <summary>A weapon's haft or a shield's board: old planks, brown, from the object (it moves).</summary>
            Haft,
        }

        static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
        static Shader _shader;
        static bool? _present;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Materials.Clear();
            Textures.Clear();
            _shader = null;
            _present = null;
            _glass = null;
        }

        /// <summary>The shader works here and the surfaces are in this build.</summary>
        public static bool Present
        {
            get
            {
                if (!_present.HasValue)
                {
                    _shader = Resources.Load<Shader>(ShaderPath);
                    _present = _shader != null && _shader.isSupported && Surface(Brick, "diff") != null && Prefab(Gate) != null;
                }
                return _present.Value;
            }
        }

        static Texture2D Surface(string name, string map) => Load("PolyHaven/Surfaces/" + name + "_" + map);
        static Texture2D ModelTexture(string model, string map) => Load("PolyHaven/Models/" + model + "/" + model + "_" + map);

        static Texture2D Load(string path)
        {
            if (Textures.TryGetValue(path, out var t) && t != null) return t;
            t = Resources.Load<Texture2D>(path);
            Textures[path] = t;
            return t;
        }

        static GameObject Prefab(string model) => Resources.Load<GameObject>("PolyHaven/Models/" + model + "/" + model);

        static void SetA(Material m, string surface, float metres)
        {
            m.SetTexture("_AlbedoA", Surface(surface, "diff"));
            m.SetTexture("_NormalA", Surface(surface, "nor_gl"));
            m.SetTexture("_ArmA", Surface(surface, "arm"));
            m.SetFloat("_ScaleA", metres);
        }

        static void SetB(Material m, string surface, float metres)
        {
            m.SetTexture("_AlbedoB", Surface(surface, "diff"));
            m.SetTexture("_NormalB", Surface(surface, "nor_gl"));
            m.SetTexture("_ArmB", Surface(surface, "arm"));
            m.SetFloat("_ScaleB", metres);
        }

        /// <summary>Grade: saturation, brightness, world grime, edges, grime low on walls, roughness floor.</summary>
        static void Grade(Material m, float sat, float dark, float noise, float edge, float low, float rough)
        {
            m.SetFloat("_Saturation", sat); m.SetFloat("_Darken", dark); m.SetFloat("_Noise", noise);
            m.SetFloat("_Edge", edge); m.SetFloat("_Low", low); m.SetFloat("_Rough", rough);
        }

        /// <summary>
        /// One shared material per use: a Poly Haven surface projected onto a KayKit piece (or a
        /// primitive). <paramref name="atlas"/>: the KayKit atlas for the uses that mix (wood, torch).
        /// Repeats are about 1.5-2 times real size: the camera is 10-16 m away, real cobbles would be mush.
        /// </summary>
        public static Material For(Use use, Texture atlas = null)
        {
            if (!Present) return null;
            string key = use + "/" + (atlas != null ? atlas.name : "");
            if (Materials.TryGetValue(key, out var mat) && mat != null) return mat;
            mat = new Material(_shader) { name = "PolyHaven " + use };
            if (atlas != null) mat.SetTexture("_MainTex", atlas);
            switch (use)
            {
                case Use.Wall:
                    SetA(mat, Brick, 2.6f);
                    mat.color = new Color(0.82f, 0.78f, 0.74f);
                    Grade(mat, 0.55f, 0.85f, 0.55f, 0.2f, 0.7f, 0.5f);
                    break;
                case Use.Floor:
                case Use.CorridorFloor:
                    SetA(mat, Cobble, 2.4f);
                    mat.color = use == Use.Floor ? new Color(0.9f, 0.86f, 0.8f) : new Color(0.62f, 0.6f, 0.58f);
                    Grade(mat, 0.5f, 0.85f, 0.5f, 0.1f, 0f, 0.45f);
                    break;
                case Use.Wood:
                case Use.LooseWood:
                case Use.Torch:
                    // The planks are grey, weathered wood: tinted toward old brown oak.
                    SetA(mat, Planks, 1.2f);
                    SetB(mat, Rust, 0.9f);
                    mat.color = new Color(0.78f, 0.6f, 0.42f);
                    mat.SetFloat("_AtlasMix", 1f);
                    mat.SetFloat("_ObjectSpace", use == Use.Torch ? 0f : 1f);
                    mat.SetFloat("_Fire", use == Use.Torch ? 3f : 0f);
                    // Metal: no reflection probe in a black dungeon, full metal would be black.
                    mat.SetFloat("_Metal", 0.35f);
                    Grade(mat, 0.75f, 0.85f, use == Use.Torch ? 0f : 0.35f, 0.25f, 0f, 0.4f);
                    break;
                case Use.Iron:
                    SetA(mat, Rust, 0.9f);
                    mat.color = Color.white;
                    mat.SetFloat("_ObjectSpace", 1f);
                    mat.SetFloat("_Metal", 0.35f);
                    Grade(mat, 0.65f, 1f, 0f, 0.3f, 0f, 0.3f);
                    break;
                case Use.Haft:
                    SetA(mat, Planks, 0.8f);
                    mat.color = new Color(0.72f, 0.55f, 0.38f);
                    mat.SetFloat("_ObjectSpace", 1f);
                    Grade(mat, 0.75f, 0.9f, 0f, 0.25f, 0f, 0.4f);
                    break;
                case Use.Rubble:
                    SetA(mat, Cobble, 1.2f);
                    mat.color = new Color(0.75f, 0.72f, 0.68f);
                    mat.SetFloat("_ObjectSpace", 1f);
                    Grade(mat, 0.5f, 0.8f, 0.3f, 0.2f, 0f, 0.45f);
                    break;
            }
            // Its colour texture is its main texture too (read only with _AtlasMix: there _MainTex is the atlas).
            if (atlas == null) mat.mainTexture = mat.GetTexture("_AlbedoA");
            Materials[key] = mat;
            return mat;
        }

        /// <summary>A prop's own material (its textures by its UVs), graded with the rest.</summary>
        static Material PropMaterial(string model, bool twoSided)
        {
            string key = "prop/" + model;
            if (Materials.TryGetValue(key, out var mat) && mat != null) return mat;
            var diff = ModelTexture(model, "diff");
            if (diff == null) return null;
            mat = new Material(_shader) { name = "PolyHaven " + model };
            mat.EnableKeyword("GRIM_UV");
            mat.SetTexture("_AlbedoA", diff);
            mat.mainTexture = diff;
            mat.SetTexture("_NormalA", ModelTexture(model, "nor_gl"));
            mat.SetTexture("_ArmA", ModelTexture(model, "arm"));
            mat.SetFloat("_Cull", twoSided ? 0f : 2f);
            mat.color = new Color(0.85f, 0.8f, 0.76f);
            Grade(mat, 0.6f, 0.85f, 0f, 0.25f, 0f, 0.3f);
            Materials[key] = mat;
            return mat;
        }

        /// <summary>
        /// A copy of a Poly Haven prop under <paramref name="parent"/> (its origin at the bottom
        /// centre, metres as made), every renderer on its material, casting shadows. The lantern's
        /// glass glows (it has a light inside, if the caller adds one). Null if it is missing.
        /// <paramref name="surface"/>: a projected material instead of the prop's own textures (the iron drum).
        /// </summary>
        public static GameObject Spawn(string model, Transform parent, Material surface = null)
        {
            if (!Present) return null;
            var prefab = Prefab(model);
            if (prefab == null) return null;
            var own = surface != null ? surface : PropMaterial(model, model != Gate);
            if (own == null) return null;
            var go = Object.Instantiate(prefab, parent, false);
            go.name = model;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = i == 0 ? own : Glass;
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            }
            return go;
        }

        static Material _glass;

        /// <summary>The lantern's panes: warm light from inside (the grim shader's flame glow).</summary>
        static Material Glass => _glass != null ? _glass : (_glass = KayKit.Plain(new Color(1f, 0.62f, 0.25f), KayKit.Surface.Fire));
    }
}
