namespace Phazeless.Combat
{
    /// <summary>
    /// Which side a character is on (<see cref="Health.Faction"/>). Decides two things: whose
    /// blades may hurt whom (<see cref="Factions.CanDamage"/>) and whom an AI goes for
    /// (<see cref="Factions.AreHostile"/>).
    /// </summary>
    public enum Faction : byte
    {
        /// <summary>
        /// No side (the default; the training dummy): anybody's blade hurts it, its own blade
        /// hurts anybody, and no AI ever goes for it.
        /// </summary>
        Neutral = 0,
        /// <summary>The players. Their blades hurt each other too (friendly fire, as in Exanima).</summary>
        Players = 1,
        /// <summary>Skeletons and their kind. Their blades do not hurt each other.</summary>
        Undead = 2,
    }

    public static class Factions
    {
        /// <summary>
        /// May a blade wielded by <paramref name="attacker"/>'s side damage a character of
        /// <paramref name="target"/>'s side? Everything may, except that the members of a side
        /// other than the players do not hurt each other: enemies fighting shoulder to shoulder
        /// would otherwise cut each other down. Players hurting players stays as it was.
        /// </summary>
        public static bool CanDamage(Faction attacker, Faction target) =>
            attacker != target || attacker == Faction.Players || attacker == Faction.Neutral;

        /// <summary>Would an AI of side <paramref name="a"/> attack a character of side <paramref name="b"/> on sight?</summary>
        public static bool AreHostile(Faction a, Faction b) =>
            a != b && a != Faction.Neutral && b != Faction.Neutral;
    }
}
