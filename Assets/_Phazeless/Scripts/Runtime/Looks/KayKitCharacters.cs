using Phazeless.AI;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// Which KayKit character a body wears, from what every peer already knows of it: its enemy
    /// kind and its colours (an elite's gold, a co-op player's slot colour). Nothing more goes
    /// over the wire for it.
    /// </summary>
    public static class KayKitCharacters
    {
        static readonly Color PersonDefault = new Color(0.35f, 0.28f, 0.22f);

        static bool Near(Color a, Color b) => Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b) < 0.03f;

        static Color Tinted(Color c, float by) => Color.Lerp(Color.white, new Color(c.r, c.g, c.b, 1f) * 1.6f, by);

        public static KayKitBody.Choice For(ActiveRagdoll body)
        {
            var clothes = body.ClothesColor;
            if (!body.Enemy.HasValue)
            {
                // A person: the first player is the knight as he is; other players (and the dummy)
                // by their colour: the blue one a knight, the green, gold and red ones barbarians.
                bool plain = Near(clothes, PersonDefault);
                bool barbarian = !plain && clothes.b < 0.3f;
                return new KayKitBody.Choice
                {
                    Pack = KayKit.Adventurers,
                    Model = barbarian ? "Barbarian" : "Knight",
                    Texture = barbarian ? KayKit.BarbarianTexture : KayKit.KnightTexture,
                    Tint = plain ? Color.white : Tinted(clothes, 0.45f),
                    Scale = 0.72f, Head = 0.62f,
                    Helmet = barbarian ? null : "Knight_Helmet",
                };
            }
            var kind = body.Enemy.Value;
            var e = Enemies.Of(kind);
            // An elite's body is gold (Elites.Tint): so is its model.
            bool elite = !Near(clothes, e.Body);
            var c = new KayKitBody.Choice { Pack = KayKit.Skeletons, Texture = KayKit.SkeletonTexture, Tint = Color.white, Scale = 0.72f, Head = 0.62f };
            switch (kind)
            {
                case EnemyKind.Ghoul:
                    c.Model = "Skeleton_Rogue";
                    c.Tint = new Color(0.62f, 0.72f, 0.55f);
                    c.Scale = 0.68f;
                    break;
                case EnemyKind.Warden:
                    c.Model = "Skeleton_Warrior";
                    c.Helmet = "Skeleton_Warrior_Helmet";
                    c.Tint = new Color(0.62f, 0.55f, 0.72f);
                    c.Scale = 0.86f; c.Head = 0.6f;
                    break;
                case EnemyKind.Brute:
                    c.Model = "Skeleton_Warrior";
                    c.Helmet = "Skeleton_Warrior_Helmet";
                    c.Tint = new Color(0.95f, 0.95f, 1.05f);
                    c.Scale = 0.98f; c.Head = 0.55f;
                    break;
                default:
                    c.Model = "Skeleton_Minion";
                    // The atlas's bone goes from white to tan; under torchlight it read as skin. Cooler: bone.
                    c.Tint = new Color(0.9f, 1f, 1.2f);
                    break;
            }
            if (elite) c.Tint = Color.Lerp(c.Tint, new Color(1f, 0.82f, 0.35f), 0.6f);
            return c;
        }

        /// <summary>
        /// In the dark look the people (players, the dummy), the brute and the warden wear the
        /// knight. The skeleton and the ghoul keep their KayKit skeletons: the knight has no head
        /// or bare limbs to show bone, and a skeleton dressed as a knight would read as one more
        /// man in armour (and what it is tells the player how to fight it).
        /// </summary>
        public static bool WearsKnight(ActiveRagdoll body) =>
            !body.Enemy.HasValue || body.Enemy.Value == EnemyKind.Brute || body.Enemy.Value == EnemyKind.Warden;

        static readonly Color Gold = new Color(1f, 0.82f, 0.35f);

        /// <summary>
        /// The knight's look from what every peer knows of the body: the first player in bright
        /// steel with a red crest; other players (and the dummy) with their colour on the cloth and
        /// the crest; the brute in rusted, dirty iron without a crest; the warden blackened with a
        /// purple cast and a dark red crest. Elites gold. The brute and warden as big as their bones are broad.
        /// </summary>
        public static KnightBody.Choice KnightFor(ActiveRagdoll body)
        {
            var clothes = body.ClothesColor;
            // Broader bones, a bigger knight (the brute's chest is 1.6 times a person's: 1.3).
            float size = body.Shape != null ? Mathf.Max(1f, 1f + (body.Shape[BodyPartId.Chest].x - 1f) * 0.5f) : 1f;
            if (!body.Enemy.HasValue)
            {
                bool plain = Near(clothes, PersonDefault);
                var colour = new Color(clothes.r, clothes.g, clothes.b, 1f);
                return new KnightBody.Choice
                {
                    // The colour on the plate (enamelled, as it would read from above), the cloth and the crest.
                    Plate = plain ? new Color(1.1f, 1.1f, 1.12f) : Color.Lerp(Color.white, Tinted(colour, 1f), 0.6f),
                    Cloth = plain ? Color.white : Tinted(colour, 1f),
                    Crest = plain ? new Color(0.9f, 0.18f, 0.1f) : Tinted(colour, 1.2f),
                    HasCrest = true, Rust = 0f, Bright = 1.1f, Size = size,
                };
            }
            var kind = body.Enemy.Value;
            bool elite = !Near(clothes, Enemies.Of(kind).Body);
            var c = kind == EnemyKind.Warden
                ? new KnightBody.Choice { Plate = new Color(0.55f, 0.45f, 0.7f), Cloth = new Color(0.6f, 0.32f, 0.55f), Crest = new Color(0.6f, 0.08f, 0.1f), HasCrest = true, Rust = 0.15f, Bright = 0.8f, Size = size }
                : new KnightBody.Choice { Plate = new Color(0.85f, 0.78f, 0.7f), Cloth = new Color(0.65f, 0.55f, 0.45f), HasCrest = false, Rust = 0.65f, Bright = 0.95f, Size = size };
            if (elite)
            {
                c.Plate = Color.Lerp(c.Plate, Gold, 0.55f);
                c.Cloth = Color.Lerp(c.Cloth, Gold, 0.4f);
            }
            return c;
        }

        /// <summary>Puts the chosen model on a freshly built ragdoll, if the KayKit look is on: the knight or a KayKit character.</summary>
        public static void Dress(ActiveRagdoll body)
        {
            if (!Look.KayKitOn || body.GetComponent<BodyModel>() != null) return;
            if (Look.DarkOn && !KnightBody.Off && WearsKnight(body) && KnightBody.Dress(body, KnightFor(body)) != null) return;
            KayKitBody.Dress(body, For(body));
        }
    }
}
