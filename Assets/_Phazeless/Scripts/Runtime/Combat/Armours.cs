using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    public enum ArmourSlot { Body, Head }

    /// <summary>Primitives strapped to one bone, in its frame (origin at the joint to its parent).</summary>
    public struct ArmourPart
    {
        public BodyPartId On;
        public WeaponPiece[] Looks;
        public ArmourPart(BodyPartId on, params WeaponPiece[] looks) { On = on; Looks = looks; }
    }

    /// <summary>
    /// One piece of armour, as data: where it is worn, what of the body it covers, how it looks on
    /// it and lying about. What it stops and what it costs is in <see cref="ArmourSettings"/>.
    /// Another piece is an <see cref="ItemKind"/>, an entry in <see cref="Armours.All"/> and its numbers.
    /// </summary>
    public sealed class ArmourSpec
    {
        public ItemKind Kind;
        /// <summary>In the prompt, the log and on the command line.</summary>
        public string Name;
        public ArmourSlot Slot;
        public System.Func<ArmourSettings, ArmourStats> Stats;
        public BodyPartId[] Covers;
        /// <summary>Struck, it rings and gives sparks.</summary>
        public bool Metal;
        public ArmourPart[] Worn;
        /// <summary>Lying on its back: its middle in the frame of the bone its first part is on, and its size.</summary>
        public Bounds Lies;
        public float Mass = 5f;
        public bool DoesCover(BodyPartId part) => System.Array.IndexOf(Covers, part) >= 0;
        /// <summary>The bone it falls from.</summary>
        public BodyPartId MainBone => Worn[0].On;
    }

    /// <summary>Every piece there is.</summary>
    public static class Armours
    {
        static readonly Color Linen = new Color(0.60f, 0.52f, 0.36f), Seam = new Color(0.42f, 0.35f, 0.23f), Rings = new Color(0.34f, 0.35f, 0.38f), Shine = new Color(0.52f, 0.54f, 0.58f);
        static readonly Color Plate = new Color(0.66f, 0.68f, 0.72f), Edge = new Color(0.40f, 0.41f, 0.45f), Strap = new Color(0.22f, 0.15f, 0.10f);

        static WeaponPiece Cube(string name, Vector3 at, Vector3 size, Color color, Vector3 turned = default) => new WeaponPiece(name, PrimitiveType.Cube, at, size, color, turned);
        static WeaponPiece Ball(string name, Vector3 at, Vector3 size, Color color) => new WeaponPiece(name, PrimitiveType.Sphere, at, size, color);

        public static readonly ArmourSpec[] All =
        {
            new ArmourSpec
            {
                // Linen stuffed with wool and stitched in stripes: it gives under a hammer, an edge goes into it.
                Kind = ItemKind.PaddedCoat, Name = "padded coat", Slot = ArmourSlot.Body, Stats = s => s.PaddedCoat, Mass = 3f,
                Covers = new[] { BodyPartId.Chest, BodyPartId.Pelvis, BodyPartId.UpperArmL, BodyPartId.UpperArmR },
                Lies = new Bounds(new Vector3(0f, 0.25f, 0f), new Vector3(0.42f, 0.5f, 0.2f)),
                Worn = new[]
                {
                    new ArmourPart(BodyPartId.Chest, Stripes(
                        Cube("Coat", new Vector3(0f, 0.25f, 0f), new Vector3(0.415f, 0.5f, 0.255f), Linen),
                        Cube("Collar", new Vector3(0f, 0.505f, 0f), new Vector3(0.22f, 0.05f, 0.2f), Seam))),
                    new ArmourPart(BodyPartId.Pelvis, Cube("Skirt", new Vector3(0f, -0.04f, 0f), new Vector3(0.37f, 0.3f, 0.25f), Linen), Cube("Belt", new Vector3(0f, 0.08f, 0f), new Vector3(0.385f, 0.04f, 0.265f), Strap)),
                    Sleeve(BodyPartId.UpperArmL, Linen, 0.15f, 0.165f),
                    Sleeve(BodyPartId.UpperArmR, Linen, 0.15f, 0.165f),
                },
            },
            new ArmourSpec
            {
                // Rings: an edge slides off, a narrow point opens one, a hammer does not care.
                Kind = ItemKind.Mail, Name = "mail", Slot = ArmourSlot.Body, Stats = s => s.Mail, Metal = true, Mass = 10f,
                Covers = new[] { BodyPartId.Chest, BodyPartId.Pelvis, BodyPartId.UpperArmL, BodyPartId.UpperArmR, BodyPartId.ThighL, BodyPartId.ThighR },
                Lies = new Bounds(new Vector3(0f, 0.25f, 0f), new Vector3(0.41f, 0.5f, 0.18f)),
                Worn = new[]
                {
                    new ArmourPart(BodyPartId.Chest, Rows(0.02f, 0.49f, new Vector3(0.405f, 0f, 0.242f),
                        Cube("Shirt", new Vector3(0f, 0.25f, 0f), new Vector3(0.4f, 0.495f, 0.237f), Rings))),
                    new ArmourPart(BodyPartId.Pelvis, Rows(-0.16f, 0.08f, new Vector3(0.365f, 0f, 0.245f),
                        Cube("Skirt", new Vector3(0f, -0.04f, 0f), new Vector3(0.36f, 0.27f, 0.24f), Rings))),
                    Sleeve(BodyPartId.UpperArmL, Rings, 0.135f, 0.15f),
                    Sleeve(BodyPartId.UpperArmR, Rings, 0.135f, 0.15f),
                    Sleeve(BodyPartId.ThighL, Rings, 0.18f, 0.12f),
                    Sleeve(BodyPartId.ThighR, Rings, 0.18f, 0.12f),
                },
            },
            new ArmourSpec
            {
                // A shell for the trunk and the shoulders. Edges and points glance off it; a hammer is felt through it. The legs and forearms are bare.
                Kind = ItemKind.Breastplate, Name = "breastplate", Slot = ArmourSlot.Body, Stats = s => s.Breastplate, Metal = true, Mass = 12f,
                Covers = new[] { BodyPartId.Chest, BodyPartId.Pelvis, BodyPartId.UpperArmL, BodyPartId.UpperArmR },
                Lies = new Bounds(new Vector3(0f, 0.27f, 0f), new Vector3(0.42f, 0.44f, 0.24f)),
                Worn = new[]
                {
                    new ArmourPart(BodyPartId.Chest,
                        Cube("Shell", new Vector3(0f, 0.27f, 0f), new Vector3(0.405f, 0.44f, 0.244f), Plate),
                        Ball("Breast", new Vector3(0f, 0.28f, 0.07f), new Vector3(0.38f, 0.42f, 0.22f), Plate),
                        Cube("Ridge", new Vector3(0f, 0.28f, 0.172f), new Vector3(0.012f, 0.26f, 0.016f), Edge),
                        Cube("Waist", new Vector3(0f, 0.07f, 0f), new Vector3(0.41f, 0.03f, 0.26f), Edge),
                        Cube("Neck", new Vector3(0f, 0.485f, 0.03f), new Vector3(0.25f, 0.025f, 0.2f), Edge),
                        Cube("Strap", new Vector3(-0.15f, 0.495f, 0f), new Vector3(0.05f, 0.02f, 0.25f), Strap),
                        Cube("Strap", new Vector3(0.15f, 0.495f, 0f), new Vector3(0.05f, 0.02f, 0.25f), Strap)),
                    new ArmourPart(BodyPartId.Pelvis,
                        Cube("Lame", new Vector3(0f, 0.06f, 0f), new Vector3(0.365f, 0.07f, 0.255f), Plate),
                        Cube("Lame", new Vector3(0f, -0.01f, 0f), new Vector3(0.385f, 0.065f, 0.27f), Plate),
                        Cube("Lame", new Vector3(0f, -0.08f, 0f), new Vector3(0.4f, 0.07f, 0.285f), Plate),
                        Cube("Rim", new Vector3(0f, -0.12f, 0f), new Vector3(0.405f, 0.015f, 0.29f), Edge)),
                    Shoulder(BodyPartId.UpperArmL),
                    Shoulder(BodyPartId.UpperArmR),
                },
            },
            new ArmourSpec
            {
                Kind = ItemKind.Helmet, Name = "helmet", Slot = ArmourSlot.Head, Stats = s => s.Helmet, Metal = true, Mass = 2f,
                Covers = new[] { BodyPartId.Head },
                Lies = new Bounds(new Vector3(0f, 0.19f, 0f), new Vector3(0.26f, 0.18f, 0.26f)),
                Worn = new[]
                {
                    new ArmourPart(BodyPartId.Head,
                        Ball("Bowl", new Vector3(0f, 0.18f, -0.005f), new Vector3(0.275f, 0.22f, 0.285f), Plate),
                        new WeaponPiece("Brim", PrimitiveType.Cylinder, new Vector3(0f, 0.165f, -0.005f), new Vector3(0.29f, 0.012f, 0.3f), Edge),
                        Ball("Comb", new Vector3(0f, 0.185f, -0.005f), new Vector3(0.022f, 0.235f, 0.3f), Edge),
                        Cube("Nose", new Vector3(0f, 0.125f, 0.128f), new Vector3(0.024f, 0.09f, 0.018f), Edge)),
                },
            },
        };

        static ArmourPart Sleeve(BodyPartId on, Color color, float wide, float half) =>
            new ArmourPart(on, new WeaponPiece("Sleeve", PrimitiveType.Capsule, new Vector3(0f, -0.02f - half * 0.75f, 0f), new Vector3(wide, half, wide), color));

        static ArmourPart Shoulder(BodyPartId on) => new ArmourPart(on,
            Ball("Shoulder", new Vector3(0f, -0.03f, 0f), new Vector3(0.175f, 0.16f, 0.185f), Plate),
            new WeaponPiece("Lame", PrimitiveType.Cylinder, new Vector3(0f, -0.1f, 0f), new Vector3(0.15f, 0.03f, 0.155f), Plate),
            new WeaponPiece("Lame", PrimitiveType.Cylinder, new Vector3(0f, -0.16f, 0f), new Vector3(0.14f, 0.03f, 0.145f), Plate),
            new WeaponPiece("Rim", PrimitiveType.Cylinder, new Vector3(0f, -0.195f, 0f), new Vector3(0.145f, 0.008f, 0.15f), Edge));

        static WeaponPiece[] Stripes(params WeaponPiece[] rest)
        {
            var all = new List<WeaponPiece>(rest);
            for (int i = -3; i <= 3; i++) all.Add(Cube("Seam", new Vector3(0.057f * i, 0.25f, 0f), new Vector3(0.007f, 0.49f, 0.262f), Seam));
            return all.ToArray();
        }

        static WeaponPiece[] Rows(float from, float to, Vector3 size, params WeaponPiece[] rest)
        {
            var all = new List<WeaponPiece>(rest);
            for (float y = from; y < to; y += 0.04f) all.Add(Cube("Row", new Vector3(0f, y, 0f), new Vector3(size.x, 0.014f, size.z), Shine));
            return all.ToArray();
        }

        /// <summary>Null if this is not armour.</summary>
        public static ArmourSpec Of(ItemKind kind)
        {
            for (int i = 0; i < All.Length; i++)
                if (All[i].Kind == kind) return All[i];
            return null;
        }

        public static bool IsArmour(ItemKind kind) => Of(kind) != null;

        /// <summary>The piece as a thing of its own, about its middle, +Z up when it lies on its back. With its one collider.</summary>
        internal static void Lay(GameObject go, ArmourSpec spec)
        {
            foreach (var p in spec.Worn[0].Looks)
                SwordBuilder.Visual(go.transform, p.Name, p.Shape, p.At - spec.Lies.center, p.Size, Quaternion.Euler(p.Turned), p.Color, false);
            go.AddComponent<BoxCollider>().size = spec.Lies.size;
        }
    }

    /// <summary>
    /// What a character wears: at most one piece on the body and one on the head. A byte, which
    /// is what goes over the wire: the low half is the piece on the body, the high half the one on the head.
    /// </summary>
    [System.Serializable]
    public struct Outfit : System.IEquatable<Outfit>
    {
        // Kinds of items: 50 and the number for the body, 65 and the number for the head.
        const int BodyBase = 50, HeadBase = 65;
        public byte Code;

        public bool Nothing => Code == 0;
        public ItemKind? Body => (Code & 15) == 0 ? (ItemKind?)null : (ItemKind)(BodyBase + (Code & 15));
        public ItemKind? Head => Code >> 4 == 0 ? (ItemKind?)null : (ItemKind)(HeadBase + (Code >> 4));
        public ItemKind? In(ArmourSlot slot) => slot == ArmourSlot.Head ? Head : Body;
        public bool Has(ItemKind kind) => Body == kind || Head == kind;

        /// <summary>The same with this put on, in the place of what was there. Anything but armour changes nothing.</summary>
        public Outfit With(ItemKind kind)
        {
            var spec = Armours.Of(kind);
            if (spec == null) return this;
            return new Outfit { Code = spec.Slot == ArmourSlot.Head ? (byte)((Code & 15) | ((int)kind - HeadBase) << 4) : (byte)((Code & 0xF0) | ((int)kind - BodyBase)) };
        }

        public static Outfit Of(params ItemKind[] kinds)
        {
            var o = new Outfit();
            foreach (var k in kinds) o = o.With(k);
            return o;
        }

        /// <summary>Without what nobody knows (a byte from elsewhere).</summary>
        public Outfit Known()
        {
            var o = new Outfit();
            if (Body.HasValue) o = o.With(Body.Value);
            if (Head.HasValue) o = o.With(Head.Value);
            return o;
        }

        public string Name
        {
            get
            {
                if (Nothing) return "nothing";
                return (Body.HasValue ? Body.Value.Name() : "") + (Body.HasValue && Head.HasValue ? "+" : "") + (Head.HasValue ? Head.Value.Name() : "");
            }
        }

        /// <summary>"nothing", or the pieces' names with + between; a space may be written as -.</summary>
        public static bool TryParse(string text, out Outfit outfit)
        {
            outfit = default;
            if (string.IsNullOrEmpty(text)) return false;
            if (text == "nothing") return true;
            foreach (var part in text.Split('+'))
            {
                ArmourSpec found = null;
                foreach (var a in Armours.All) if (a.Name == part.Replace('-', ' ')) found = a;
                if (found == null || outfit.In(found.Slot).HasValue) return false;
                outfit = outfit.With(found.Kind);
            }
            return true;
        }

        public bool Equals(Outfit other) => Code == other.Code;
        public override bool Equals(object o) => o is Outfit other && Equals(other);
        public override int GetHashCode() => Code;
        public static bool operator ==(Outfit a, Outfit b) => a.Code == b.Code;
        public static bool operator !=(Outfit a, Outfit b) => a.Code != b.Code;
        public override string ToString() => Name;
    }
}
