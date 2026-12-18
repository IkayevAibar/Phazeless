using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>What can lie on the floor and be picked up: the weapons, the armour (<see cref="Armours"/>), and the shield. The numbers go over the wire.</summary>
    public enum ItemKind : byte
    {
        Sword = 0,
        Mace = 1,
        Dagger = 2,
        Spear = 3,
        Greatsword = 4,
        Halberd = 5,
        Axe = 6,
        /// <summary>Nothing in the right hand: who takes up a shield with a two-handed weapon in hand is left with these. Never lies on a floor.</summary>
        Fists = 7,
        // Armour: 51 to 65 for the body, 66 to 80 for the head (see Outfit).
        PaddedCoat = 51,
        Mail = 52,
        Breastplate = 53,
        Helmet = 66,
        Shield = 100,
    }

    /// <summary>One primitive of a weapon's look. Solid: it has its collider too, which catches things and does no damage.</summary>
    public struct WeaponPiece
    {
        public string Name;
        public PrimitiveType Shape;
        public Vector3 At, Size, Turned;
        public Color Color;
        public bool Solid;

        public WeaponPiece(string name, PrimitiveType shape, Vector3 at, Vector3 size, Color color, Vector3 turned = default, bool solid = false)
        {
            Name = name; Shape = shape; At = at; Size = size; Color = color; Turned = turned; Solid = solid;
        }
    }

    /// <summary>
    /// How a weapon is carried and swung, where that is not the sword's way: poses in the sword
    /// arm's aim frame (origin at the right shoulder, +Z ahead, +X right).
    /// </summary>
    public sealed class WeaponHandling
    {
        /// <summary>Metres from the grip along the weapon to where the left hand holds it; behind the right one.</summary>
        public float SecondGrip;
        /// <summary>Times the wrist's drives: two hands turn a long thing better than one.</summary>
        public float Wrist = 1f;
        /// <summary>1/s: what keeps a long shaft from swinging to and fro in the hands.</summary>
        public float Steadiness = 3f;
        public Vector3 GuardHand, GuardBlade;
        /// <summary>As the fields of the same names of SwordArmController: the hands stay near the middle, the weapon goes round further than they do.</summary>
        public float SwingReach = 0.42f, AzimuthRight = 48f, AzimuthLeft = 55f, BladeLead = 2f;
        /// <summary>Degrees a level cut is aimed lower than the hand: at two metres a blade that rises passes over a head.</summary>
        public float CutLower = 12f;
        public Vector3 ThrustBackHand, ThrustOutHand, ThrustBlade;
    }

    /// <summary>
    /// One weapon, as data: how it looks, what of it strikes, its weight, and where its numbers
    /// are (<see cref="WeaponStats"/> in <see cref="CombatSettings"/>). In its own frame the grip
    /// is at the origin, it points along +Z and an edge looks along +Y. Another weapon is an
    /// <see cref="ItemKind"/>, an entry in <see cref="Weapons.All"/> and its numbers.
    /// </summary>
    public sealed class WeaponSpec
    {
        public ItemKind Kind;
        /// <summary>In the prompt, the log and on the command line.</summary>
        public string Name;
        public System.Func<CombatSettings, WeaponStats> Stats;

        public float Mass;
        /// <summary>Metres from the grip: the balance point, where what strikes begins, and the far end.</summary>
        public float Balance, BladeStart = 0.12f, Length;
        /// <summary>About the balance point, kg m^2. Around its own axis it is raised, so that the wrist's drive stays well conditioned.</summary>
        public Vector3 Inertia;
        public WeaponPiece[] Looks;
        /// <summary>The boxes that strike (middle, size): the blade or shaft, and the head if it has one.</summary>
        public Bounds Blade;
        public Bounds? Head;
        /// <summary>Null: held in one hand, as the sword is. Otherwise in both, and there is no shield with it.</summary>
        public WeaponHandling TwoHanded;
        /// <summary>Metres of it behind the grip: only to be seen while it is held, solid when it lies about.</summary>
        public float Butt = 0.1f;
        /// <summary>It has no shape and cannot be dropped.</summary>
        public bool Nothing;
        /// <summary>Longer than this it needs other ways in a narrow place, and is eased out of walls.</summary>
        public const float LongFrom = 1.2f;
        public bool IsLong => Length > LongFrom;
        /// <summary>Metres from the grip to its middle, where one reaches for it when it lies on the floor.</summary>
        public float Middle = 0.35f;
        /// <summary>Metres from the grip up to which it is a wooden shaft. 0: steel all along.</summary>
        public float WoodTo;
    }

    /// <summary>Every weapon there is.</summary>
    public static class Weapons
    {
        static readonly Color Steel = new Color(0.78f, 0.80f, 0.84f), Iron = new Color(0.30f, 0.31f, 0.34f);
        static readonly Color Leather = new Color(0.20f, 0.15f, 0.11f), Wood = new Color(0.33f, 0.21f, 0.12f), Bone = new Color(0.74f, 0.68f, 0.52f);
        static readonly Vector3 Along = new Vector3(90f, 0f, 0f); // a cylinder or capsule stands along Y

        public static readonly WeaponSpec[] All =
        {
            SwordBuilder.Spec,
            new WeaponSpec
            {
                // A wooden haft and a flanged iron head: its weight is far out, so it is slow to start and to stop.
                Kind = ItemKind.Mace, Name = "mace", Stats = s => s.Mace,
                Mass = 2f, Balance = 0.48f, Length = 0.70f, WoodTo = 0.56f, Inertia = new Vector3(0.11f, 0.11f, 0.02f),
                Blade = new Bounds(new Vector3(0f, 0f, 0.35f), new Vector3(0.04f, 0.04f, 0.46f)),
                Head = new Bounds(new Vector3(0f, 0f, 0.64f), Vector3.one * 0.12f),
                Looks = new[]
                {
                    new WeaponPiece("Haft", PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.24f), new Vector3(0.034f, 0.36f, 0.034f), Wood, Along),
                    new WeaponPiece("Core", PrimitiveType.Sphere, new Vector3(0f, 0f, 0.64f), new Vector3(0.09f, 0.09f, 0.12f), Iron),
                    Flange(0), Flange(1), Flange(2), Flange(3),
                },
            },
            new WeaponSpec
            {
                // A long broad dagger with a bone grip. Light enough to go where the hand goes.
                Kind = ItemKind.Dagger, Name = "dagger", Stats = s => s.Dagger,
                Mass = 0.5f, Balance = 0.08f, BladeStart = 0.09f, Length = 0.45f, Inertia = new Vector3(0.025f, 0.025f, 0.02f), Middle = 0.15f,
                Blade = new Bounds(new Vector3(0f, 0f, 0.27f), new Vector3(0.04f, 0.05f, 0.36f)),
                Looks = new[]
                {
                    new WeaponPiece("Blade", PrimitiveType.Cube, new Vector3(0f, 0f, 0.23f), new Vector3(0.012f, 0.055f, 0.28f), Steel),
                    new WeaponPiece("Point", PrimitiveType.Cube, new Vector3(0f, 0f, 0.37f), new Vector3(0.011f, 0.039f, 0.039f), Steel, new Vector3(45f, 0f, 0f)),
                    new WeaponPiece("Rib", PrimitiveType.Cube, new Vector3(0f, 0f, 0.26f), new Vector3(0.018f, 0.012f, 0.34f), Iron),
                    new WeaponPiece("Guard", PrimitiveType.Cube, new Vector3(0f, 0f, 0.08f), new Vector3(0.03f, 0.11f, 0.02f), Iron),
                    new WeaponPiece("Grip", PrimitiveType.Capsule, new Vector3(0f, 0f, 0f), new Vector3(0.03f, 0.08f, 0.03f), Bone, Along),
                    new WeaponPiece("Pommel", PrimitiveType.Sphere, new Vector3(0f, 0f, -0.09f), Vector3.one * 0.045f, Iron),
                },
            },
            new WeaponSpec
            {
                // A long shaft with a broad leaf of a blade. The right hand holds it in the middle, the left near the butt.
                Kind = ItemKind.Spear, Name = "spear", Stats = s => s.Spear,
                Mass = 1.7f, Balance = 0.42f, Length = 1.65f, WoodTo = 1.3f, Inertia = new Vector3(0.45f, 0.45f, 0.03f), Butt = 0.55f, Middle = 0.5f,
                Blade = new Bounds(new Vector3(0f, 0f, 0.755f), new Vector3(0.04f, 0.04f, 1.27f)),
                Head = new Bounds(new Vector3(0f, 0f, 1.52f), new Vector3(0.04f, 0.07f, 0.26f)),
                TwoHanded = new WeaponHandling
                {
                    SecondGrip = -0.3f, Wrist = 5f,
                    GuardHand = new Vector3(-0.24f, -0.2f, 0.36f), GuardBlade = new Vector3(-0.05f, 0.72f, 0.7f),
                    ThrustBackHand = new Vector3(-0.02f, -0.18f, 0.06f), ThrustOutHand = new Vector3(-0.14f, -0.02f, 0.54f), ThrustBlade = new Vector3(-0.07f, -0.06f, 1f),
                },
                Looks = new[]
                {
                    new WeaponPiece("Shaft", PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.42f), new Vector3(0.032f, 0.97f, 0.032f), Wood, Along),
                    new WeaponPiece("Socket", PrimitiveType.Cylinder, new Vector3(0f, 0f, 1.38f), new Vector3(0.042f, 0.06f, 0.042f), Iron, Along),
                    new WeaponPiece("Leaf", PrimitiveType.Cube, new Vector3(0f, 0f, 1.49f), new Vector3(0.012f, 0.075f, 0.15f), Steel),
                    new WeaponPiece("Point", PrimitiveType.Cube, new Vector3(0f, 0f, 1.565f), new Vector3(0.011f, 0.053f, 0.053f), Steel, new Vector3(45f, 0f, 0f)),
                    new WeaponPiece("Tip", PrimitiveType.Cube, new Vector3(0f, 0f, 1.61f), new Vector3(0.01f, 0.03f, 0.08f), Steel),
                    new WeaponPiece("Foot", PrimitiveType.Sphere, new Vector3(0f, 0f, -0.55f), Vector3.one * 0.045f, Iron),
                },
            },
            new WeaponSpec
            {
                Kind = ItemKind.Greatsword, Name = "greatsword", Stats = s => s.Greatsword,
                Mass = 2.4f, Balance = 0.28f, BladeStart = 0.17f, Length = 1.3f, Inertia = new Vector3(0.3f, 0.3f, 0.03f), Butt = 0.28f, Middle = 0.45f,
                Blade = new Bounds(new Vector3(0f, 0f, 0.735f), new Vector3(0.04f, 0.075f, 1.13f)),
                TwoHanded = new WeaponHandling
                {
                    SecondGrip = -0.17f, Wrist = 4f,
                    GuardHand = new Vector3(-0.2f, -0.28f, 0.34f), GuardBlade = new Vector3(-0.12f, 0.75f, 0.66f),
                    ThrustBackHand = new Vector3(-0.06f, -0.16f, 0.1f), ThrustOutHand = new Vector3(-0.18f, -0.02f, 0.52f), ThrustBlade = new Vector3(-0.09f, -0.04f, 1f),
                },
                Looks = new[]
                {
                    new WeaponPiece("Blade", PrimitiveType.Cube, new Vector3(0f, 0f, 0.71f), new Vector3(0.014f, 0.07f, 1.08f), Steel),
                    new WeaponPiece("Point", PrimitiveType.Cube, new Vector3(0f, 0f, 1.25f), new Vector3(0.013f, 0.049f, 0.049f), Steel, new Vector3(45f, 0f, 0f)),
                    new WeaponPiece("Fuller", PrimitiveType.Cube, new Vector3(0f, 0f, 0.5f), new Vector3(0.017f, 0.014f, 0.62f), Iron),
                    new WeaponPiece("Guard", PrimitiveType.Cube, new Vector3(0f, 0f, 0.15f), new Vector3(0.035f, 0.3f, 0.035f), Iron, solid: true),
                    new WeaponPiece("Grip", PrimitiveType.Capsule, new Vector3(0f, 0f, -0.06f), new Vector3(0.036f, 0.2f, 0.036f), Leather, Along),
                    new WeaponPiece("Pommel", PrimitiveType.Sphere, new Vector3(0f, 0f, -0.28f), Vector3.one * 0.065f, Iron),
                },
            },
            new WeaponSpec
            {
                // An axe blade, a beak behind it and a spike on top, on the longest shaft there is.
                Kind = ItemKind.Halberd, Name = "halberd", Stats = s => s.Halberd,
                Mass = 2.6f, Balance = 0.6f, Length = 1.85f, WoodTo = 1.25f, Inertia = new Vector3(0.6f, 0.6f, 0.04f), Butt = 0.5f, Middle = 0.6f,
                Blade = new Bounds(new Vector3(0f, 0f, 0.77f), new Vector3(0.045f, 0.045f, 1.3f)),
                Head = new Bounds(new Vector3(0f, 0.04f, 1.635f), new Vector3(0.045f, 0.26f, 0.43f)),
                TwoHanded = new WeaponHandling
                {
                    SecondGrip = -0.3f, Wrist = 7f,
                    GuardHand = new Vector3(-0.24f, -0.2f, 0.34f), GuardBlade = new Vector3(-0.05f, 0.82f, 0.57f),
                    ThrustBackHand = new Vector3(-0.02f, -0.18f, 0.06f), ThrustOutHand = new Vector3(-0.14f, -0.02f, 0.52f), ThrustBlade = new Vector3(-0.07f, -0.06f, 1f),
                },
                Looks = new[]
                {
                    new WeaponPiece("Shaft", PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.5f), new Vector3(0.036f, 1f, 0.036f), Wood, Along),
                    new WeaponPiece("Langet", PrimitiveType.Cube, new Vector3(0f, 0f, 1.42f), new Vector3(0.044f, 0.03f, 0.34f), Iron),
                    new WeaponPiece("Neck", PrimitiveType.Cube, new Vector3(0f, 0.06f, 1.55f), new Vector3(0.02f, 0.1f, 0.12f), Steel),
                    new WeaponPiece("Axe", PrimitiveType.Cube, new Vector3(0f, 0.125f, 1.55f), new Vector3(0.016f, 0.08f, 0.27f), Steel),
                    new WeaponPiece("Beak", PrimitiveType.Cube, new Vector3(0f, -0.07f, 1.54f), new Vector3(0.018f, 0.12f, 0.035f), Steel, new Vector3(-20f, 0f, 0f)),
                    new WeaponPiece("Spike", PrimitiveType.Cube, new Vector3(0f, 0f, 1.73f), new Vector3(0.018f, 0.024f, 0.24f), Steel),
                    new WeaponPiece("Foot", PrimitiveType.Sphere, new Vector3(0f, 0f, -0.5f), Vector3.one * 0.05f, Iron),
                },
            },
            new WeaponSpec
            {
                // Two bits, so either way it comes an edge lands.
                Kind = ItemKind.Axe, Name = "axe", Stats = s => s.Axe,
                Mass = 1.6f, Balance = 0.42f, Length = 0.74f, WoodTo = 0.54f, Inertia = new Vector3(0.1f, 0.1f, 0.02f),
                Blade = new Bounds(new Vector3(0f, 0f, 0.335f), new Vector3(0.04f, 0.04f, 0.43f)),
                Head = new Bounds(new Vector3(0f, 0f, 0.645f), new Vector3(0.05f, 0.24f, 0.19f)),
                Looks = new[]
                {
                    new WeaponPiece("Haft", PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.31f), new Vector3(0.034f, 0.43f, 0.034f), Wood, Along),
                    new WeaponPiece("Eye", PrimitiveType.Cube, new Vector3(0f, 0f, 0.645f), new Vector3(0.048f, 0.07f, 0.09f), Iron),
                    new WeaponPiece("Bit", PrimitiveType.Cube, new Vector3(0f, 0.085f, 0.645f), new Vector3(0.018f, 0.06f, 0.16f), Steel),
                    new WeaponPiece("Edge", PrimitiveType.Cube, new Vector3(0f, 0.115f, 0.645f), new Vector3(0.01f, 0.02f, 0.2f), Steel),
                    new WeaponPiece("Bit", PrimitiveType.Cube, new Vector3(0f, -0.085f, 0.645f), new Vector3(0.018f, 0.06f, 0.16f), Steel),
                    new WeaponPiece("Edge", PrimitiveType.Cube, new Vector3(0f, -0.115f, 0.645f), new Vector3(0.01f, 0.02f, 0.2f), Steel),
                },
            },
            new WeaponSpec
            {
                Kind = ItemKind.Fists, Name = "fists", Stats = s => s.Fists, Nothing = true,
                Mass = 0.3f, Balance = 0.03f, BladeStart = 0f, Length = 0.1f, Inertia = new Vector3(0.02f, 0.02f, 0.02f),
                Blade = new Bounds(new Vector3(0f, 0f, 0.02f), Vector3.one * 0.09f),
                Looks = System.Array.Empty<WeaponPiece>(),
            },
        };

        static WeaponPiece Flange(int i) =>
            new WeaponPiece("Flange", PrimitiveType.Cube, new Vector3(0f, 0f, 0.64f), new Vector3(0.014f, 0.135f, 0.11f), Iron, new Vector3(0f, 0f, 45f * i));

        public static WeaponSpec Of(ItemKind kind)
        {
            for (int i = 0; i < All.Length; i++)
                if (All[i].Kind == kind) return All[i];
            return All[0];
        }

        public static bool IsWeapon(ItemKind kind)
        {
            for (int i = 0; i < All.Length; i++)
                if (All[i].Kind == kind) return true;
            return false;
        }

        /// <summary>The weapon in the wielder's right hand, as a body held at the wrist.</summary>
        /// <param name="rotation">How it points now; without one along the forearm's +Z, whatever pose the arm is in.</param>
        public static Sword Build(ItemKind kind, ActiveRagdoll wielder, Quaternion? rotation = null)
        {
            var spec = Of(kind);
            var go = SwordBuilder.InHand(wielder, char.ToUpperInvariant(spec.Name[0]) + spec.Name.Substring(1), rotation);
            var caught = Looks(go.transform, spec);
            SwordBuilder.Hand(go.transform, wielder);
            var (blade, head) = Colliders(go, spec);
            foreach (var c in caught) c.sharedMaterial = blade.sharedMaterial;

            var weapon = SwordBuilder.Hold(go, wielder, blade, spec.Length, spec.Mass, spec.Balance, spec.Inertia);
            weapon.Head = head;
            weapon.BladeStart = spec.BladeStart;
            weapon.Stats = spec.Stats(CombatSettings.Active).Clone();
            weapon.Spec = spec;
            if (spec.TwoHanded != null) weapon.Body.angularDamping = spec.TwoHanded.Steadiness;
            if (spec.IsLong)
            {
                // A tip two metres out: no faster than a swing needs, and a shaft made inside a wall or a body is eased out of it.
                weapon.Body.maxAngularVelocity = 25f;
                weapon.Body.maxDepenetrationVelocity = 2f;
            }
            return weapon;
        }

        /// <summary>What it looks like, without a hand. Returns the colliders of its solid pieces.</summary>
        internal static List<Collider> Looks(Transform weapon, WeaponSpec spec)
        {
            var solid = new List<Collider>();
            if (Phazeless.Looks.Look.KayKitOn)
            {
                KayKitWeapons.Dress(weapon, spec, solid);
                return solid;
            }
            foreach (var p in spec.Looks)
            {
                var piece = SwordBuilder.Visual(weapon, p.Name, p.Shape, p.At, p.Size, Quaternion.Euler(p.Turned), p.Color, p.Solid);
                if (p.Solid) solid.Add(piece.GetComponent<Collider>());
            }
            return solid;
        }

        internal static (Collider Blade, Collider Head) Colliders(GameObject go, WeaponSpec spec)
        {
            var steel = SwordBuilder.Steel();
            return (Box(go, spec.Blade, steel), spec.Head.HasValue ? Box(go, spec.Head.Value, steel) : null);
        }

        static Collider Box(GameObject go, Bounds box, PhysicsMaterial material)
        {
            var c = go.AddComponent<BoxCollider>();
            c.center = box.center;
            c.size = box.size;
            c.sharedMaterial = material;
            return c;
        }
    }
}
