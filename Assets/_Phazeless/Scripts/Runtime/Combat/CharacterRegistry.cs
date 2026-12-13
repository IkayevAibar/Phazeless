using System.Collections.Generic;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// Every character that is around right now: each enabled <see cref="Health"/> lists itself
    /// here and takes itself off when it is disabled or destroyed. AI looks for targets in this
    /// list instead of searching the scene every frame.
    ///
    /// The list is per process, not per arena or physics world: whoever reads it filters for
    /// what it can actually meet (same scene, simulated here: not <see cref="Health.IsReplica"/>).
    /// </summary>
    public static class CharacterRegistry
    {
        static readonly List<Health> s_all = new List<Health>();

        /// <summary>The enabled characters, in the order they appeared. Do not keep it across frames.</summary>
        public static IReadOnlyList<Health> All => s_all;

        // Domain reload may be off: start every Play session empty.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_all.Clear();

        internal static void Add(Health health)
        {
            if (!s_all.Contains(health)) s_all.Add(health);
        }

        internal static void Remove(Health health) => s_all.Remove(health);
    }
}
