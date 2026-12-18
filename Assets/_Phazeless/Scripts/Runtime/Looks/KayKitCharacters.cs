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

        /// <summary>Puts the chosen model on a freshly built ragdoll, if the KayKit look is on.</summary>
        public static void Dress(ActiveRagdoll body)
        {
            if (!Look.KayKitOn || body.GetComponent<KayKitBody>() != null) return;
            KayKitBody.Dress(body, For(body));
        }
    }
}
