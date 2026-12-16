using Phazeless.Character;
using Phazeless.Combat;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>Who an enemy is. The numbers go over the wire.</summary>
    public enum EnemyKind : byte
    {
        Skeleton = 0,
        Ghoul = 1,
    }

    /// <summary>A bit of a body that is only there to be seen: a primitive on one of its bones.</summary>
    public struct BodyOrnament
    {
        public BodyPartId On;
        public PrimitiveType Shape;
        public Vector3 At, Size, Turned;
        public Color Color;

        public BodyOrnament(BodyPartId on, PrimitiveType shape, Vector3 at, Vector3 size, Color color, Vector3 turned = default)
        {
            On = on; Shape = shape; At = at; Size = size; Color = color; Turned = turned;
        }
    }

    /// <summary>
    /// One kind of enemy, as data: how it looks and carries itself, what it can take, what it may
    /// hold and how it thinks. All kinds have the same bones and the same mind
    /// (<see cref="SkeletonBrain"/>); a new one is a name in <see cref="EnemyKind"/>, an entry in
    /// <see cref="Enemies.All"/> and its numbers in <see cref="CombatSettings"/>.
    /// </summary>
    public sealed class EnemySpec
    {
        public EnemyKind Kind;
        /// <summary>For the log, object names and the command line.</summary>
        public string Name;

        // The look.
        public Color Body, Limbs;
        /// <summary>Null: a player's proportions.</summary>
        public BodyShape Shape;
        public BodyOrnament[] Ornaments = System.Array.Empty<BodyOrnament>();
        /// <summary>Degrees its back is bent forward, and metres it walks lower than upright.</summary>
        public float Stoop, Crouch;

        // What it can take.
        public float MaxHealth;
        public System.Func<CombatSettings, DamageResistance> Takes;
        /// <summary>Times what a blow takes from its poise: above 1 it is thrown off balance more easily.</summary>
        public float PoiseLoss = 1f;

        // What it does.
        /// <summary>What it may hold; its seed decides. Twice in the list: twice as often.</summary>
        public Loadout[] Holds;
        public System.Func<CombatSettings, SkeletonTuning> Tuning;
        public float WalkSpeed = 2.2f, RunSpeed = 4.5f;
        /// <summary>It runs while its target is further away than this, metres. 0: it always walks.</summary>
        public float RunBeyond;
        /// <summary>How fast it swings (a player: 1).</summary>
        public float SwingSpeed = 0.75f;
    }

    /// <summary>The kinds of enemies, and how a body becomes one of them: the same offline and on a co-op host.</summary>
    public static class Enemies
    {
        static readonly Color Hide = new Color(0.42f, 0.47f, 0.33f), DarkHide = new Color(0.29f, 0.31f, 0.24f), Eyes = new Color(1f, 0.78f, 0.15f), Rag = new Color(0.27f, 0.17f, 0.13f);

        public static readonly EnemySpec[] All =
        {
            new EnemySpec
            {
                Kind = EnemyKind.Skeleton, Name = "skeleton", Body = SkeletonBuilder.BoneColor, Limbs = SkeletonBuilder.BoneColor,
                MaxHealth = SkeletonBuilder.DefaultMaxHealth, Takes = s => s.SkeletonTakes, Tuning = s => s.Skeletons,
                // The four they began with are three times as common as each of the others, which hurt more.
                Holds = new[]
                {
                    Loadout.Sword, Loadout.SwordShield, Loadout.Mace, Loadout.MaceShield,
                    Loadout.Sword, Loadout.SwordShield, Loadout.Mace, Loadout.MaceShield,
                    Loadout.Sword, Loadout.SwordShield, Loadout.Mace, Loadout.MaceShield,
                    Loadout.Spear, Loadout.Greatsword, Loadout.Halberd, Loadout.Axe, Loadout.AxeShield,
                },
            },
            // Bent double, thin and quick: runs in, stabs two or three times and is gone again. It
            // does not parry and takes no notice of a raised weapon, and one good blow is nearly
            // the end of it. Alone it is prey for whoever waits; with others about it is trouble.
            new EnemySpec
            {
                Kind = EnemyKind.Ghoul, Name = "ghoul", Body = Hide, Limbs = DarkHide,
                Shape = new BodyShape()
                    .Scale(BodyPartId.Pelvis, 0.8f, 0.9f, 0.85f).Scale(BodyPartId.Chest, 0.88f, 0.95f, 0.85f).Scale(BodyPartId.Head, 0.82f, 0.9f, 1.05f)
                    .Scale(BodyPartId.ThighL, 0.72f, 1f, 0.72f).Scale(BodyPartId.ThighR, 0.72f, 1f, 0.72f)
                    .Scale(BodyPartId.ShinL, 0.68f, 1f, 0.68f).Scale(BodyPartId.ShinR, 0.68f, 1f, 0.68f)
                    .Scale(BodyPartId.UpperArmL, 0.75f, 1f, 0.75f).Scale(BodyPartId.UpperArmR, 0.75f, 1f, 0.75f),
                Stoop = 42f, Crouch = 0.14f,
                Ornaments = new[]
                {
                    new BodyOrnament(BodyPartId.Chest, PrimitiveType.Sphere, new Vector3(0f, 0.36f, -0.1f), new Vector3(0.34f, 0.32f, 0.24f), Hide),
                    new BodyOrnament(BodyPartId.Chest, PrimitiveType.Cube, new Vector3(0f, 0.12f, -0.11f), new Vector3(0.035f, 0.26f, 0.05f), DarkHide),
                    new BodyOrnament(BodyPartId.Chest, PrimitiveType.Cube, new Vector3(0f, 0.36f, -0.225f), new Vector3(0.04f, 0.2f, 0.04f), DarkHide),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Cube, new Vector3(0f, 0.05f, 0.1f), new Vector3(0.12f, 0.07f, 0.14f), DarkHide),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Sphere, new Vector3(-0.045f, 0.15f, 0.11f), Vector3.one * 0.045f, Eyes),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Sphere, new Vector3(0.045f, 0.15f, 0.11f), Vector3.one * 0.045f, Eyes),
                    new BodyOrnament(BodyPartId.Pelvis, PrimitiveType.Cube, new Vector3(0f, -0.12f, 0.085f), new Vector3(0.2f, 0.26f, 0.02f), Rag),
                    new BodyOrnament(BodyPartId.Pelvis, PrimitiveType.Cube, new Vector3(0f, -0.12f, -0.085f), new Vector3(0.22f, 0.3f, 0.02f), Rag),
                    new BodyOrnament(BodyPartId.LowerArmL, PrimitiveType.Cube, new Vector3(-0.025f, -0.36f, 0.02f), new Vector3(0.015f, 0.13f, 0.02f), Eyes * 0.6f),
                    new BodyOrnament(BodyPartId.LowerArmL, PrimitiveType.Cube, new Vector3(0.025f, -0.36f, 0.02f), new Vector3(0.015f, 0.13f, 0.02f), Eyes * 0.6f),
                },
                MaxHealth = 22f, Takes = s => s.GhoulTakes, PoiseLoss = 2.2f, Tuning = s => s.Ghouls,
                Holds = new[] { Loadout.Dagger },
                WalkSpeed = 2.6f, RunSpeed = 5.2f, RunBeyond = 3f, SwingSpeed = 0.6f,
            },
        };

        public static EnemySpec Of(EnemyKind kind)
        {
            foreach (var e in All)
                if (e.Kind == kind) return e;
            return All[0];
        }

        public static bool TryParse(string name, out EnemyKind kind)
        {
            foreach (var e in All)
            {
                kind = e.Kind;
                if (e.Name == name) return true;
            }
            kind = EnemyKind.Skeleton;
            return false;
        }

        /// <summary>What one with this seed holds.</summary>
        public static Loadout LoadoutFor(EnemyKind kind, int seed) => Loadouts.FromSeed(seed, Of(kind).Holds);

        /// <summary>Colours and proportions: before the ragdoll's Awake builds the bones (an inactive object).</summary>
        public static void ApplyLook(ActiveRagdoll ragdoll, EnemyKind kind, Color? body = null)
        {
            var e = Of(kind);
            ragdoll.ClothesColor = body ?? e.Body;
            ragdoll.SkinColor = body ?? e.Limbs;
            ragdoll.Shape = e.Shape;
            ragdoll.Enemy = kind;
        }

        /// <summary>What it wears besides: once the bones are there.</summary>
        public static void Adorn(ActiveRagdoll ragdoll, EnemyKind kind)
        {
            foreach (var o in Of(kind).Ornaments)
            {
                var bone = ragdoll.Part(o.On);
                var piece = SwordBuilder.Visual(bone.transform, "Ornament", o.Shape, o.At, o.Size, Quaternion.Euler(o.Turned), o.Color, false);
                piece.layer = bone.gameObject.layer;
            }
        }

        /// <summary>
        /// The mind, the manners and the health of this kind, for a body that has everything a
        /// player's has but its driver. Returns the brain.
        /// </summary>
        public static SkeletonBrain Animate(GameObject body, EnemyKind kind)
        {
            var e = Of(kind);
            var settings = CombatSettings.Active;
            var health = body.GetComponent<Health>();
            health.MaxHealth = e.MaxHealth;
            health.Takes = e.Takes(settings).Clone();
            health.PoiseRules.LossPerBlunt *= e.PoiseLoss;
            health.PoiseRules.LossPerPenetrating *= e.PoiseLoss;
            var gait = body.GetComponent<ProceduralGait>();
            gait.Stoop = e.Stoop;
            gait.Crouch = e.Crouch;
            var driver = body.AddComponent<CharacterIntentDriver>();
            driver.WalkSpeed = e.WalkSpeed;
            driver.RunSpeed = e.RunSpeed;
            var brain = body.AddComponent<SkeletonBrain>();
            brain.Kind = kind;
            brain.Tuning = e.Tuning(settings).Clone();
            brain.RunBeyondDistance = e.RunBeyond;
            brain.SwingSpeed = e.SwingSpeed;
            return brain;
        }
    }
}
