using System.Collections.Generic;
using Phazeless.Looks;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// The weapons and the shield in the KayKit models (CC0). Only looks: the colliders a
    /// <see cref="WeaponSpec"/> makes are what strikes, and each model is stretched, axis by axis
    /// about its grip, to the weapon's length and to the width of what strikes. A weapon the packs
    /// have nothing like keeps its primitive pieces, in a matte material like the packs'.
    /// The models stand along +Y with their edge along X; a weapon's frame has it along +Z with
    /// the edge along +Y.
    /// In the dark look (<see cref="DarkPieces"/>) the weapons are the game's own pieces instead,
    /// as the primitive look has them, in dull steel, rusty iron and old wood: beside the
    /// knight the KayKit models' fat guards and pommels look like toys.
    /// </summary>
    public static class KayKitWeapons
    {
        static readonly Quaternion ModelToWeapon = Quaternion.LookRotation(Vector3.right, Vector3.forward);

        struct Fit
        {
            public string Pack, Model, Texture;
            /// <summary>In the weapon's frame: where the model's grip goes, where its tip ends, half its width (edge) and thickness.</summary>
            public float GripZ, TipZ, HalfWidth, HalfThick;
            /// <summary>Primitive pieces of the spec kept as they are (a shaft the model does not have).</summary>
            public string[] Keep;
        }

        static Fit? For(ItemKind kind)
        {
            const string A = KayKit.Adventurers;
            switch (kind)
            {
                case ItemKind.Sword: return new Fit { Pack = A, Model = "sword_1handed", Texture = KayKit.KnightTexture, TipZ = 0.97f, HalfWidth = 0.1f, HalfThick = 0.025f };
                case ItemKind.Greatsword: return new Fit { Pack = A, Model = "sword_2handed", Texture = KayKit.KnightTexture, TipZ = 1.3f, HalfWidth = 0.15f, HalfThick = 0.03f };
                case ItemKind.Dagger: return new Fit { Pack = A, Model = "dagger", Texture = KayKit.RogueTexture, TipZ = 0.45f, HalfWidth = 0.055f, HalfThick = 0.02f };
                case ItemKind.Axe: return new Fit { Pack = A, Model = "axe_1handed", Texture = KayKit.BarbarianTexture, TipZ = 0.74f, HalfWidth = 0.13f, HalfThick = 0.03f };
                // The long ones: the pack's head on a primitive shaft.
                case ItemKind.Halberd: return new Fit { Pack = A, Model = "axe_1handed", Texture = KayKit.BarbarianTexture, GripZ = 1.3f, TipZ = 1.85f, HalfWidth = 0.17f, HalfThick = 0.03f, Keep = new[] { "Shaft", "Foot", "Spike" } };
                case ItemKind.Spear: return new Fit { Pack = A, Model = "dagger", Texture = KayKit.RogueTexture, GripZ = 1.33f, TipZ = 1.65f, HalfWidth = 0.05f, HalfThick = 0.02f, Keep = new[] { "Shaft", "Foot" } };
                default: return null;
            }
        }

        /// <summary>A plain colour, as matte as the packs' atlases.</summary>
        public static Material Plain(Color c)
        {
            bool dark = Look.DarkOn;
            var m = Phazeless.Core.RuntimeMaterials.Create(dark ? c * new Color(0.62f, 0.62f, 0.64f) : c);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", dark ? 0.32f : 0.12f);
            // Dull iron: a little metal, no shine to speak of (there is no sky to reflect).
            if (dark && m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.35f);
            return m;
        }

        /// <summary>The dark look with its real surfaces: weapons and the shield are their own pieces, in Poly Haven iron and wood.</summary>
        public static bool DarkPieces => Look.DarkOn && PolyHaven.Present;

        static readonly Dictionary<Color, Material> DarkMaterials = new Dictionary<Color, Material>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => DarkMaterials.Clear();

        /// <summary>A piece's colour as a dark-look surface: pale grey dull steel, dark grey rusty iron, brown wood; the rest (leather, bone) matte.</summary>
        static Material DarkMaterial(Color c)
        {
            float mx = Mathf.Max(c.r, Mathf.Max(c.g, c.b)), mn = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
            float sat = mx > 1e-4f ? (mx - mn) / mx : 0f;
            if (sat < 0.15f && mx < 0.5f) return PolyHaven.For(PolyHaven.Use.Iron);
            if (sat > 0.5f && mx > 0.25f && c.r > c.g && c.g > c.b) return PolyHaven.For(PolyHaven.Use.Haft);
            if (DarkMaterials.TryGetValue(c, out var m) && m != null) return m;
            m = sat < 0.15f ? KayKit.Plain(c, KayKit.Surface.Steel) : Plain(c);
            DarkMaterials[c] = m;
            return m;
        }

        /// <summary>Makes the look of <paramref name="spec"/> under <paramref name="weapon"/>; the colliders of its solid pieces go into <paramref name="solid"/>.</summary>
        public static void Dress(Transform weapon, WeaponSpec spec, List<Collider> solid)
        {
            if (DarkPieces)
            {
                foreach (var p in spec.Looks)
                {
                    var piece = SwordBuilder.Visual(weapon, p.Name, p.Shape, p.At, p.Size, Quaternion.Euler(p.Turned), p.Color, p.Solid);
                    piece.GetComponent<Renderer>().sharedMaterial = DarkMaterial(p.Color);
                    if (p.Solid) solid.Add(piece.GetComponent<Collider>());
                }
                return;
            }
            var fit = For(spec.Kind);
            foreach (var p in spec.Looks)
            {
                bool keep = !fit.HasValue || (fit.Value.Keep != null && System.Array.IndexOf(fit.Value.Keep, p.Name) >= 0);
                if (!keep && !p.Solid) continue;
                var piece = SwordBuilder.Visual(weapon, p.Name, p.Shape, p.At, p.Size, Quaternion.Euler(p.Turned), p.Color, p.Solid);
                var r = piece.GetComponent<Renderer>();
                // A solid piece the model shows stays for its collider, unseen.
                if (!keep) r.forceRenderingOff = true;
                else r.sharedMaterial = Plain(p.Color);
                if (p.Solid) solid.Add(piece.GetComponent<Collider>());
            }
            if (fit.HasValue) Place(weapon, fit.Value);
        }

        static void Place(Transform weapon, Fit f)
        {
            var holder = new GameObject("Model");
            holder.transform.SetParent(weapon, false);
            holder.transform.localPosition = new Vector3(0f, 0f, f.GripZ);
            holder.transform.localRotation = ModelToWeapon;
            var model = KayKit.Spawn(f.Pack, f.Model, KayKit.Material(f.Pack, f.Texture, null, KayKit.Surface.Steel), holder.transform);
            if (model == null) { Object.Destroy(holder); return; }
            // Its size about its grip, in its own axes (Y along it, X across the edge, Z its thickness).
            var b = KayKit.LocalBounds(model, holder.transform);
            float along = Mathf.Max(0.01f, b.max.y), across = Mathf.Max(0.01f, Mathf.Max(-b.min.x, b.max.x)), thick = Mathf.Max(0.01f, Mathf.Max(-b.min.z, b.max.z));
            holder.transform.localScale = new Vector3(f.HalfWidth / across, (f.TipZ - f.GripZ) / along, f.HalfThick / thick);
        }

        /// <summary>The shield's look on its board (which is scaled to <paramref name="size"/> and has the board's collider): the pack's shield, the board unseen.</summary>
        public static void DressShield(GameObject board, Vector3 size)
        {
            board.GetComponent<Renderer>().forceRenderingOff = true;
            var holder = new GameObject("Model");
            holder.transform.SetParent(board.transform, false);
            // Undo the board's stretch; the model is fitted in metres.
            holder.transform.localScale = new Vector3(1f / size.x, 1f / size.y, 1f / size.z);
            var inner = new GameObject("Fit");
            inner.transform.SetParent(holder.transform, false);
            var model = KayKit.Spawn(KayKit.Adventurers, "shield_square", KayKit.Material(KayKit.Adventurers, KayKit.KnightTexture, null, KayKit.Surface.Steel), inner.transform);
            if (model == null) { Object.Destroy(holder); return; }
            var b = KayKit.LocalBounds(model, inner.transform);
            // Its face looks along +Z as the board's; a little thicker than the board, for its rim and boss.
            inner.transform.localScale = new Vector3(size.x / Mathf.Max(0.01f, b.size.x), size.y / Mathf.Max(0.01f, b.size.y), size.z * 2.5f / Mathf.Max(0.01f, b.size.z));
            inner.transform.localPosition = -Vector3.Scale(b.center, inner.transform.localScale);
        }
    }
}
