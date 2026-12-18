using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// The dark look's modular dungeon pieces: «Modular Dungeon Props» by Tom (@just_polygons)
    /// (CC BY 4.0, credited in CREDITS.md and Assets/_Phazeless/ThirdParty/DungeonSet/LICENSE.txt),
    /// loaded from Resources/DungeonSet. Walls, a portcullis, a wall sconce, a pillar, an alcove
    /// with candles. Every piece's origin is the bottom centre of its bounds, its front (the side
    /// a room sees) towards +z, in metres as made. Only looks: nothing here has a collider.
    /// The pieces' own stone is greenish: graded toward the Poly Haven brick and the grim look in
    /// <see cref="PolyHaven.ShaderPath"/>. Where anything is missing every method returns null and
    /// the caller keeps what it had.
    /// </summary>
    public static class DungeonSet
    {
        public const string Wall = "Wall", Portcullis = "Portcullis", Torch = "Torch", Pillar = "Pillar", Alcove = "Alcove", Candle = "Candle";

        /// <summary>Sizes as made (metres): width (x), height (y), depth (z).</summary>
        public static readonly Vector3 WallSize = new Vector3(2f, 2.532f, 0.201f), PortcullisSize = new Vector3(1.003f, 2.18f, 0.255f),
            PillarSize = new Vector3(0.576f, 2.518f, 0.576f), AlcoveSize = new Vector3(1.083f, 2.116f, 0.224f);

        static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static GameObject _prefab;
        static bool? _present;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Materials.Clear();
            _prefab = null;
            _present = null;
        }

        public static bool Present
        {
            get
            {
                if (!_present.HasValue)
                {
                    _prefab = Resources.Load<GameObject>("DungeonSet/dungeon_set");
                    _present = _prefab != null && PolyHaven.Present && Texture("standardSurface2", "diff") != null;
                }
                return _present.Value;
            }
        }

        static Texture2D Texture(string material, string map) => Resources.Load<Texture2D>("DungeonSet/" + material + "_" + map);

        /// <summary>
        /// The set's materials in the grim PBR shader by their own UVs. The stone (standardSurface2,
        /// and the trim sheet 3) is pulled from green-grey toward the warm brown of the brick.
        /// </summary>
        static Material For(string name)
        {
            if (Materials.TryGetValue(name, out var mat) && mat != null) return mat;
            var shader = Resources.Load<Shader>(PolyHaven.ShaderPath);
            var diff = Texture(name, "diff");
            if (shader == null || diff == null) return null;
            mat = new Material(shader) { name = "DungeonSet " + name };
            mat.EnableKeyword("GRIM_UV");
            mat.SetTexture("_AlbedoA", diff);
            mat.mainTexture = diff;
            mat.SetTexture("_NormalA", Texture(name, "nor_gl"));
            mat.SetTexture("_ArmA", Texture(name, "arm"));
            bool stone = name == "standardSurface2" || name == "standardSurface3";
            // Tint, saturation, brightness, world grime, edge darkening, grime low on walls, roughness floor.
            mat.color = stone ? new Color(1.25f, 0.98f, 0.82f) : new Color(0.95f, 0.88f, 0.8f);
            mat.SetFloat("_Saturation", stone ? 0.35f : 0.7f);
            mat.SetFloat("_Darken", stone ? 1.05f : 0.95f);
            mat.SetFloat("_Noise", stone ? 0.45f : 0f);
            mat.SetFloat("_Edge", 0.2f);
            mat.SetFloat("_Low", stone ? 0.6f : 0f);
            mat.SetFloat("_Rough", 0.4f);
            mat.SetFloat("_Metal", 0.35f);
            // The portcullis and the sconce are thin iron seen from both sides.
            mat.SetFloat("_Cull", name == "standardSurface5" ? 0f : 2f);
            Materials[name] = mat;
            return mat;
        }

        /// <summary>
        /// A copy of a piece under <paramref name="parent"/>, every part on its material (by the
        /// "|material" its node is named with), casting shadows. Null if it cannot be had.
        /// </summary>
        public static GameObject Spawn(string piece, Transform parent)
        {
            if (!Present) return null;
            var source = _prefab.transform.Find(piece);
            if (source == null) return null;
            var go = Object.Instantiate(source.gameObject, parent, false);
            go.name = piece;
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = Vector3.one;
            foreach (var c in go.GetComponentsInChildren<Collider>(true)) Object.DestroyImmediate(c);
            foreach (var r in go.GetComponentsInChildren<MeshRenderer>(true))
            {
                int bar = r.gameObject.name.IndexOf('|');
                var m = bar >= 0 ? For(r.gameObject.name.Substring(bar + 1)) : null;
                if (m == null) { Object.DestroyImmediate(go); return null; }
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = m;
                r.sharedMaterials = mats;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
            }
            return go;
        }

        /// <summary>
        /// A piece stretched to fill a box <paramref name="size"/> (metres), standing on the floor at
        /// <paramref name="localAt"/> under <paramref name="parent"/>, turned <paramref name="yaw"/> degrees
        /// (0: its front towards +z). The holder is what is returned, or null.
        /// </summary>
        public static GameObject Fit(string piece, Transform parent, Vector3 localAt, Vector3 size, Vector3 made, float yaw = 0f)
        {
            if (!Present) return null;
            var holder = new GameObject(piece);
            holder.transform.SetParent(parent, false);
            holder.transform.localPosition = localAt;
            holder.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
            holder.transform.localScale = new Vector3(size.x / made.x, size.y / made.y, size.z / made.z);
            if (Spawn(piece, holder.transform) != null) return holder;
            Object.Destroy(holder);
            return null;
        }
    }
}
