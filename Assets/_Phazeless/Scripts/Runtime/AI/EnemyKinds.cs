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
        /// <summary>The boss of the run's last floor (protocol 12).</summary>
        Warden = 2,
        /// <summary>«Громила»: big, slow, slams (protocol 14).</summary>
        Brute = 3,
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
        /// <summary>What the players see (Russian): the boss's name over its health bar, what killed you.</summary>
        public string Title;
        /// <summary>Made of bone: it sounds and splinters like a skeleton.</summary>
        public bool Bony;
        /// <summary>Is the one boss of a run (its bar on screen, its death wins the run).</summary>
        public bool IsBoss;
        /// <summary>What it always wears (where armour is in use), whatever its seed says.</summary>
        public Outfit Wears;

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
        /// <summary>Its swings get quicker with the difficulty table's rows (<see cref="DifficultyRow.SwingSpeed"/>). Not a ghoul's dagger: already as quick as can be seen coming.</summary>
        public bool SwingGrows = true;
    }

    /// <summary>
    /// The boss's numbers (<see cref="EnemyKind.Warden"/>), chosen by Claude, not by Aibar, and
    /// measured against the autopilot and a script that guards (STATUS.md, the run).
    /// </summary>
    public static class WardenTuning
    {
        /// <summary>Hit points (a skeleton has 60, a player 100).</summary>
        public const float Health = 120f;
        /// <summary>Times what a blow takes from its poise (a skeleton: 1).</summary>
        public const float PoiseLoss = 0.6f;
        /// <summary>How fast it swings (a player 1, a skeleton 0.75).</summary>
        public const float SwingSpeed = 0.65f;
        /// <summary>Its skill (SkeletonTuning.Skill): at least this, whatever the skeletons have.</summary>
        public const float Skill = 0.2f;
    }

    /// <summary>The kinds of enemies, and how a body becomes one of them: the same offline and on a co-op host.</summary>
    public static class Enemies
    {
        static readonly Color Hide = new Color(0.42f, 0.47f, 0.33f), DarkHide = new Color(0.29f, 0.31f, 0.24f), Eyes = new Color(1f, 0.78f, 0.15f), Rag = new Color(0.27f, 0.17f, 0.13f);

        public static readonly EnemySpec[] All =
        {
            new EnemySpec
            {
                Kind = EnemyKind.Skeleton, Name = "skeleton", Title = "скелет", Bony = true, Body = SkeletonBuilder.BoneColor, Limbs = SkeletonBuilder.BoneColor,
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
                Kind = EnemyKind.Ghoul, Name = "ghoul", Title = "упырь", Body = Hide, Limbs = DarkHide,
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
                WalkSpeed = 2.6f, RunSpeed = 5.2f, RunBeyond = 3f, SwingSpeed = 0.6f, SwingGrows = false,
            },
            // The boss: a skeleton gone dark with age, broad in the shoulders and the bones, crowned
            // with iron, in mail and a helmet, with a greatsword. It is hard to put off balance and
            // has two skeletons' health; it swings a little slower than a skeleton and thinks like
            // one. Its numbers are WardenTuning's (measured against a lone player: STATUS.md).
            new EnemySpec
            {
                Kind = EnemyKind.Warden, Name = "warden", Title = "Страж склепа", Bony = true, IsBoss = true,
                Body = WardenBone, Limbs = WardenBone,
                Shape = new BodyShape()
                    .Scale(BodyPartId.Pelvis, 1.15f, 1f, 1.15f).Scale(BodyPartId.Chest, 1.3f, 1f, 1.25f).Scale(BodyPartId.Head, 1.1f, 1.05f, 1.1f)
                    .Scale(BodyPartId.UpperArmL, 1.25f, 1f, 1.25f).Scale(BodyPartId.UpperArmR, 1.25f, 1f, 1.25f)
                    .Scale(BodyPartId.LowerArmL, 1.2f, 1f, 1.2f).Scale(BodyPartId.LowerArmR, 1.2f, 1f, 1.2f)
                    .Scale(BodyPartId.ThighL, 1.25f, 1f, 1.25f).Scale(BodyPartId.ThighR, 1.25f, 1f, 1.25f)
                    .Scale(BodyPartId.ShinL, 1.2f, 1f, 1.2f).Scale(BodyPartId.ShinR, 1.2f, 1f, 1.2f),
                Ornaments = new[]
                {
                    // An iron crown with five points, two horns, eyes that glow, iron on the shoulders.
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Cylinder, new Vector3(0f, 0.2f, 0f), new Vector3(0.27f, 0.035f, 0.27f), Iron),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Cube, new Vector3(0f, 0.27f, 0.12f), new Vector3(0.04f, 0.1f, 0.03f), Iron),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Cube, new Vector3(0.1f, 0.26f, 0.07f), new Vector3(0.04f, 0.08f, 0.03f), Iron, new Vector3(0f, 55f, 0f)),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Cube, new Vector3(-0.1f, 0.26f, 0.07f), new Vector3(0.04f, 0.08f, 0.03f), Iron, new Vector3(0f, -55f, 0f)),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Capsule, new Vector3(0.15f, 0.25f, -0.02f), new Vector3(0.045f, 0.12f, 0.045f), WardenHorn, new Vector3(0f, 0f, -35f)),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Capsule, new Vector3(-0.15f, 0.25f, -0.02f), new Vector3(0.045f, 0.12f, 0.045f), WardenHorn, new Vector3(0f, 0f, 35f)),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Sphere, new Vector3(-0.05f, 0.11f, 0.12f), Vector3.one * 0.05f, WardenEyes),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Sphere, new Vector3(0.05f, 0.11f, 0.12f), Vector3.one * 0.05f, WardenEyes),
                    new BodyOrnament(BodyPartId.UpperArmL, PrimitiveType.Sphere, new Vector3(0f, -0.03f, 0f), new Vector3(0.2f, 0.12f, 0.2f), Iron),
                    new BodyOrnament(BodyPartId.UpperArmR, PrimitiveType.Sphere, new Vector3(0f, -0.03f, 0f), new Vector3(0.2f, 0.12f, 0.2f), Iron),
                },
                MaxHealth = WardenTuning.Health, Takes = s => s.SkeletonTakes, PoiseLoss = WardenTuning.PoiseLoss,
                Tuning = s => { var t = s.Skeletons.Clone(); t.Skill = Mathf.Max(t.Skill, WardenTuning.Skill); return t; },
                Holds = new[] { Loadout.Greatsword },
                Wears = Outfit.Of(ItemKind.Mail, ItemKind.Helmet),
                WalkSpeed = 2f, RunSpeed = 4f, SwingSpeed = WardenTuning.SwingSpeed,
            },
            // «Громила»: a skeleton of a giant, half again as broad, slow and heavy. It does not
            // parry and light blows hardly stagger it; every blow it strikes is an overhead slam
            // with a long wind-up, which knocks down whoever is near where it strikes the floor
            // (SkeletonBrain.Moves). A slam that meets nobody leaves it stuck for a moment.
            new EnemySpec
            {
                Kind = EnemyKind.Brute, Name = "brute", Title = "громила", Bony = true, Body = BruteBone, Limbs = BruteBone,
                Shape = new BodyShape()
                    .Scale(BodyPartId.Pelvis, 1.35f, 1.1f, 1.3f).Scale(BodyPartId.Chest, 1.6f, 1.15f, 1.5f).Scale(BodyPartId.Head, 1.15f, 1.05f, 1.15f)
                    .Scale(BodyPartId.UpperArmL, 1.6f, 1.1f, 1.6f).Scale(BodyPartId.UpperArmR, 1.6f, 1.1f, 1.6f)
                    .Scale(BodyPartId.LowerArmL, 1.55f, 1.1f, 1.55f).Scale(BodyPartId.LowerArmR, 1.55f, 1.1f, 1.55f)
                    .Scale(BodyPartId.ThighL, 1.55f, 1.05f, 1.55f).Scale(BodyPartId.ThighR, 1.55f, 1.05f, 1.55f)
                    .Scale(BodyPartId.ShinL, 1.5f, 1.05f, 1.5f).Scale(BodyPartId.ShinR, 1.5f, 1.05f, 1.5f),
                Stoop = 14f,
                Ornaments = new[]
                {
                    // A heavy jaw, ribs, iron on the shoulders and a chain belt; eyes like coals.
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Cube, new Vector3(0f, 0.02f, 0.1f), new Vector3(0.19f, 0.08f, 0.12f), BruteRot),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Sphere, new Vector3(-0.05f, 0.12f, 0.12f), Vector3.one * 0.045f, new Color(1f, 0.45f, 0.1f)),
                    new BodyOrnament(BodyPartId.Head, PrimitiveType.Sphere, new Vector3(0.05f, 0.12f, 0.12f), Vector3.one * 0.045f, new Color(1f, 0.45f, 0.1f)),
                    new BodyOrnament(BodyPartId.Chest, PrimitiveType.Cube, new Vector3(0f, 0.18f, 0.12f), new Vector3(0.36f, 0.04f, 0.05f), BruteRot),
                    new BodyOrnament(BodyPartId.Chest, PrimitiveType.Cube, new Vector3(0f, 0.08f, 0.12f), new Vector3(0.34f, 0.04f, 0.05f), BruteRot),
                    new BodyOrnament(BodyPartId.Chest, PrimitiveType.Cube, new Vector3(0f, -0.02f, 0.12f), new Vector3(0.3f, 0.04f, 0.05f), BruteRot),
                    new BodyOrnament(BodyPartId.UpperArmL, PrimitiveType.Cube, new Vector3(0f, -0.02f, 0f), new Vector3(0.24f, 0.1f, 0.24f), BruteIron, new Vector3(0f, 0f, 20f)),
                    new BodyOrnament(BodyPartId.UpperArmR, PrimitiveType.Cube, new Vector3(0f, -0.02f, 0f), new Vector3(0.24f, 0.1f, 0.24f), BruteIron, new Vector3(0f, 0f, -20f)),
                    new BodyOrnament(BodyPartId.Pelvis, PrimitiveType.Cylinder, new Vector3(0f, 0.06f, 0f), new Vector3(0.36f, 0.035f, 0.3f), BruteIron),
                },
                MaxHealth = BruteTuning.Health, Takes = s => s.SkeletonTakes, PoiseLoss = BruteTuning.PoiseLoss,
                Tuning = s =>
                {
                    var t = s.Skeletons.Clone();
                    t.Parries = false; // it takes what comes and answers with the slam
                    t.ThrustShare = 0f;
                    t.HeavyShare = 1f;
                    t.FriendSpace = 1.9f;
                    return t;
                },
                // A mace (bare fists are not a thing one holds: Loadouts.All, what is dropped).
                Holds = new[] { Loadout.Mace },
                WalkSpeed = 1.8f, RunSpeed = 3.2f, SwingSpeed = BruteTuning.SwingSpeed,
            },
        };

        /// <summary>The brute's numbers (<see cref="EnemyKind.Brute"/>), chosen by Claude.</summary>
        public static class BruteTuning
        {
            /// <summary>Hit points (a skeleton has 60).</summary>
            public const float Health = 150f;
            /// <summary>Times what a blow takes from its poise: light blows hardly stagger it.</summary>
            public const float PoiseLoss = 0.3f;
            /// <summary>How fast it swings (a skeleton 0.75): its slam is long in coming.</summary>
            public const float SwingSpeed = 0.5f;
        }

        // (Properties, not fields: All above is made before any field declared after it has its value, and was black.)
        static Color BruteBone => new Color(0.66f, 0.6f, 0.5f);
        static Color BruteRot => new Color(0.36f, 0.33f, 0.26f);
        static Color BruteIron => new Color(0.28f, 0.26f, 0.24f);

        static Color WardenBone => new Color(0.58f, 0.53f, 0.44f);
        static Color Iron => new Color(0.22f, 0.21f, 0.2f);
        static Color WardenHorn => new Color(0.3f, 0.26f, 0.2f);
        static Color WardenEyes => new Color(1f, 0.32f, 0.12f);

        /// <summary>The boss of the run, in one place.</summary>
        public static EnemySpec Boss => Of(EnemyKind.Warden);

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
            // A model (KayKit, the knight) is the kind's look: the ornaments were made for the primitive bones.
            if (ragdoll.GetComponent<Phazeless.Looks.BodyModel>() != null) return;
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
