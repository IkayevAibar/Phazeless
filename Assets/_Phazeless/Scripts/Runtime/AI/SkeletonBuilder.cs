using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>
    /// Makes an enemy out of an empty object: the side (<see cref="Faction.Undead"/>), the mind
    /// (<see cref="SkeletonBrain"/>) and what its kind (<see cref="Enemies"/>, a skeleton unless
    /// told otherwise) looks and fights like. The bones and their masses are a player's.
    /// </summary>
    public static class SkeletonBuilder
    {
        /// <summary>Old bone. One colour for the whole body: no clothes, no skin.</summary>
        public static readonly Color BoneColor = new Color(0.87f, 0.85f, 0.76f);

        /// <summary>Hit points of a skeleton unless whoever builds it says otherwise (a player has 100).</summary>
        public const float DefaultMaxHealth = 60f;

        /// <summary>
        /// Turn an empty GameObject (already where the enemy should stand, facing where it
        /// should face) into a complete, simulated one with what it holds: the same components an
        /// offline player has, with <see cref="SkeletonBrain"/> in the place of PlayerController.
        /// </summary>
        /// <param name="maxHealth">Null: what its kind has.</param>
        public static SkeletonBrain Build(GameObject go, int seed = 1, float? maxHealth = null, Color? look = null, Loadout loadout = Loadout.Sword, EnemyKind kind = EnemyKind.Skeleton, Outfit wears = default)
        {
            // Inactive while the ragdoll is added, so that its colours are there before its Awake.
            bool wasActive = go.activeSelf;
            go.SetActive(false);
            var ragdoll = go.AddComponent<ActiveRagdoll>();
            Enemies.ApplyLook(ragdoll, kind, look);
            go.SetActive(wasActive);
            Enemies.Adorn(ragdoll, kind);

            go.AddComponent<ProceduralGait>();
            var health = go.AddComponent<Health>();
            health.Faction = Faction.Undead;
            // Builds what it holds when it starts. The brain need not know.
            go.AddComponent<SwordArmController>().Equip(loadout);
            var brain = Enemies.Animate(go, kind);
            if (maxHealth.HasValue) health.MaxHealth = maxHealth.Value;
            brain.Seed = seed;
            if (!wears.Nothing) Armour.On(go).Wear(wears);
            return brain;
        }
    }
}
