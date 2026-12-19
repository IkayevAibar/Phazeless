using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// How a fighter holds itself (a run's path; PlayerMoves.Paths): it changes the swing itself, not
    /// only a number on the blow. CommittedSwing swings by it; NetCharacterInfo carries it to clients.
    /// Enemies are always Normal.
    /// </summary>
    public enum Stance : byte
    {
        /// <summary>As the rules say.</summary>
        Normal = 0,
        /// <summary>The duelist's: quicker cuts from the side, each answered at once by the return cut; less damage, no heavy blow.</summary>
        Quick = 1,
        /// <summary>The brute's: every blow is the heavy one from above, slower, and it breaks guards more.</summary>
        Heavy = 2,
        /// <summary>The storm's: every blow that lands is a charge, the last of them calls lightning down; less damage of the blade itself.</summary>
        Storm = 3,
    }

    /// <summary>The numbers of the stances. Defaults chosen by Claude, listed in docs/PROGRESSION.md.</summary>
    public static class StanceTuning
    {
        /// <summary>Quick: times the speed of a swing, times its damage.</summary>
        public const float QuickSpeed = 1.25f, QuickDamage = 0.8f;
        /// <summary>Heavy: times the speed of the (heavy) swing, times what it takes from a guard and the poise behind it.</summary>
        public const float HeavySpeed = 0.85f, HeavyGuardBreak = 2f; // the stance's blow is slower and lands with about 0.73 of a heavy blow's impact: about 1.45 times the guard in the end (measured, 19 December)
        /// <summary>Storm: blows that land before the lightning comes down (the last of them calls it), times the blade's own damage.</summary>
        public const int StormCharges = 3;
        public const float StormDamage = 0.85f;
        /// <summary>Seconds after a change of stance in which no blow begins (Blade master: none).</summary>
        public const float SwitchSeconds = 0.5f;

        public const int Count = 4;

        public static float Speed(Stance s) => s == Stance.Quick ? QuickSpeed : s == Stance.Heavy ? HeavySpeed : 1f;
        public static float Damage(Stance s) => s == Stance.Quick ? QuickDamage : s == Stance.Storm ? StormDamage : 1f;
        public static float GuardBreak(Stance s) => s == Stance.Heavy ? HeavyGuardBreak : 1f;

        /// <summary>For the player (Russian).</summary>
        public static string Name(Stance s) =>
            s == Stance.Quick ? "быстрая стойка" : s == Stance.Heavy ? "тяжёлая стойка" : s == Stance.Storm ? "грозовая стойка" : "обычная стойка";

        /// <summary>The colour that shows it (the light at the blade, the word under the bar).</summary>
        public static Color Colour(Stance s) =>
            s == Stance.Quick ? new Color(0.92f, 0.96f, 1f) : s == Stance.Heavy ? new Color(1f, 0.55f, 0.2f) : s == Stance.Storm ? new Color(0.45f, 0.75f, 1f) : new Color(0.75f, 0.75f, 0.75f);
    }
}
