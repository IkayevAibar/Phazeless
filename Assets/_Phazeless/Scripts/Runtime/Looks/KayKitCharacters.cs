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

        static readonly Color Gold = new Color(1f, 0.82f, 0.35f);
        static readonly Color DummyColor = new Color(0.55f, 0.18f, 0.16f);

        /// <summary>
        /// The dark look's realistic model for a body (ThirdParty/Knight, Skeleton, Warrior; CC BY 4.0):
        /// <list type="bullet">
        /// <item>players: the knight, the first in bright steel with a red crest, the others with their colour on the plate, cloth and crest;</item>
        /// <item>the dummy and the duel's second autopilot (the only people who are not players): the warrior, his coat in their red;</item>
        /// <item>the brute: the knight bigger (as its bones are broader), rusted and dirty, no crest; the warden: bigger, blackened with a purple cast, a dark red crest;</item>
        /// <item>the skeleton: the skeleton, pale bone, bright (thin bones read poorly from above in the dark); the ghoul: the skeleton a little smaller, dark and rotten green (its ragdoll stoops already);</item>
        /// <item>elites: gold.</item>
        /// </list>
        /// From what every peer knows of the body (its kind and colours): nothing more goes over the wire.
        /// </summary>
        public static RigBody.Choice RigFor(ActiveRagdoll body)
        {
            var clothes = body.ClothesColor;
            // Broader bones, a bigger model (the brute's chest is 1.6 times a person's: 1.3); a narrower ghoul smaller.
            float size = body.Shape != null ? Mathf.Clamp(1f + (body.Shape[BodyPartId.Chest].x - 1f) * 0.5f, 0.85f, 1.5f) : 1f;
            if (!body.Enemy.HasValue)
            {
                var colour = new Color(clothes.r, clothes.g, clothes.b, 1f);
                if (Near(clothes, DummyColor))
                    return new RigBody.Choice { Rig = Rig.Warrior, Tints = new[] { Tinted(colour, 0.9f), Color.white, Color.white }, Bright = 1f, Size = size };
                bool plain = Near(clothes, PersonDefault);
                // The colour on the plate (enamelled, as it would read from above), the cloth and the crest.
                var plate = plain ? new Color(1.1f, 1.1f, 1.12f) : Color.Lerp(Color.white, Tinted(colour, 1f), 0.6f);
                return new RigBody.Choice
                {
                    Rig = Rig.Knight, Tints = new[] { plate, plate, plain ? Color.white : Tinted(colour, 1f) },
                    Crest = plain ? new Color(0.9f, 0.18f, 0.1f) : Tinted(colour, 1.2f),
                    HasCrest = true, Rust = 0f, Bright = 1.1f, Size = size,
                };
            }
            var kind = body.Enemy.Value;
            bool elite = !Near(clothes, Enemies.Of(kind).Body);
            RigBody.Choice c;
            switch (kind)
            {
                case EnemyKind.Warden:
                    c = Knight(new Color(0.55f, 0.45f, 0.7f), new Color(0.6f, 0.32f, 0.55f), new Color(0.6f, 0.08f, 0.1f), true, 0.15f, 0.8f, size);
                    break;
                case EnemyKind.Brute:
                    c = Knight(new Color(0.85f, 0.78f, 0.7f), new Color(0.65f, 0.55f, 0.45f), Color.white, false, 0.65f, 0.95f, size);
                    break;
                case EnemyKind.Ghoul:
                    c = new RigBody.Choice { Rig = Rig.Skeleton, Tints = new[] { new Color(0.7f, 0.8f, 0.55f) }, Bright = 0.95f, Size = size };
                    break;
                default:
                    c = new RigBody.Choice { Rig = Rig.Skeleton, Tints = new[] { new Color(1f, 0.97f, 0.9f) }, Bright = 1.25f, Size = size };
                    break;
            }
            if (elite)
                for (int i = 0; i < c.Tints.Length; i++) c.Tints[i] = Color.Lerp(c.Tints[i], Gold, i < 2 ? 0.55f : 0.4f);
            return c;
        }

        static RigBody.Choice Knight(Color plate, Color cloth, Color crest, bool hasCrest, float rust, float bright, float size) => new RigBody.Choice
        {
            Rig = Rig.Knight, Tints = new[] { plate, plate, cloth }, Crest = crest, HasCrest = hasCrest, Rust = rust, Bright = bright, Size = size,
        };

        /// <summary>Puts the chosen model on a freshly built ragdoll, if the KayKit look is on: in the dark look a realistic one (if it is in the build), else a KayKit character.</summary>
        public static void Dress(ActiveRagdoll body)
        {
            if (!Look.KayKitOn || body.GetComponent<BodyModel>() != null) return;
            if (Look.DarkOn && !RigBody.Off && RigBody.Dress(body, RigFor(body)) != null) return;
            KayKitBody.Dress(body, For(body));
        }
    }
}
