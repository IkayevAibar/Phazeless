using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>What can lie on the floor and be picked up: the weapons, and the shield. The numbers go over the wire.</summary>
    public enum ItemKind : byte
    {
        Sword = 0,
        Mace = 1,
        Dagger = 2,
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
        /// <summary>Metres from the grip to its middle, where one reaches for it when it lies on the floor.</summary>
        public float Middle = 0.35f;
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
                Mass = 2f, Balance = 0.48f, Length = 0.70f, Inertia = new Vector3(0.11f, 0.11f, 0.02f),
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
            return weapon;
        }

        /// <summary>What it looks like, without a hand. Returns the colliders of its solid pieces.</summary>
        internal static List<Collider> Looks(Transform weapon, WeaponSpec spec)
        {
            var solid = new List<Collider>();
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
