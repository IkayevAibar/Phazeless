using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>
    /// What makes a character a skeleton: the look (bone white all over, where a player has
    /// skin and clothes), the side (<see cref="Faction.Undead"/>) and the mind
    /// (<see cref="SkeletonBrain"/>). The body, its masses and what it may hold are a player's.
    /// </summary>
    public static class SkeletonBuilder
    {
        /// <summary>Old bone. One colour for the whole body: no clothes, no skin.</summary>
        public static readonly Color BoneColor = new Color(0.87f, 0.85f, 0.76f);

        /// <summary>Hit points of a skeleton unless whoever builds it says otherwise (a player has 100).</summary>
        public const float DefaultMaxHealth = 60f;

        /// <summary>
        /// The colours of a skeleton's body. Call before the ragdoll's Awake builds the bones
        /// (add the ActiveRagdoll to an inactive object, call this, activate it): the bones and
        /// the sword hand take their colours when they are built.
        /// </summary>
        public static void ApplyLook(ActiveRagdoll ragdoll) => ApplyLook(ragdoll, BoneColor);

        static void ApplyLook(ActiveRagdoll ragdoll, Color color)
        {
            ragdoll.ClothesColor = color;
            ragdoll.SkinColor = color;
        }

        /// <summary>
        /// Turn an empty GameObject (already where the skeleton should stand, facing where it
        /// should face) into a complete, simulated skeleton with a sword: the same components an
        /// offline player has, with <see cref="SkeletonBrain"/> in the place of PlayerController.
        /// </summary>
        public static SkeletonBrain Build(GameObject go, int seed = 1, float maxHealth = DefaultMaxHealth, Color? look = null, Loadout loadout = Loadout.Sword)
        {
            // Inactive while the ragdoll is added, so that its colours are there before its Awake.
            bool wasActive = go.activeSelf;
            go.SetActive(false);
            var ragdoll = go.AddComponent<ActiveRagdoll>();
            ApplyLook(ragdoll, look ?? BoneColor);
            go.SetActive(wasActive);

            go.AddComponent<ProceduralGait>();
            var health = go.AddComponent<Health>();
            health.Faction = Faction.Undead;
            health.MaxHealth = maxHealth;
            health.Takes = CombatSettings.Active.SkeletonTakes.Clone();
            // Builds what it holds when it starts. The brain need not know: it strikes from the same distance with either weapon.
            go.AddComponent<SwordArmController>().Equip(loadout);
            go.AddComponent<CharacterIntentDriver>();
            var brain = go.AddComponent<SkeletonBrain>();
            brain.Seed = seed;
            return brain;
        }
    }
}
