using System;
using System.Collections.Generic;
using Phazeless.AI;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>Why a dead enemy dropped what it did (or nothing).</summary>
    public enum LootReason : byte
    {
        /// <summary>Its roll said no.</summary>
        Nothing = 0,
        /// <summary>Its roll for what was in its hands said yes.</summary>
        Rolled,
        /// <summary>Its roll for a piece of its armour said yes.</summary>
        RolledArmour,
        /// <summary>Too many kills on this floor without a drop: this one drops.</summary>
        Pity,
        /// <summary>The floor's last ordinary enemy, and nothing dropped on it yet.</summary>
        FloorGuarantee,
        /// <summary>Its room has had its drop already.</summary>
        RoomHadOne,
        /// <summary>It had nothing that could drop.</summary>
        HadNothing,
        /// <summary>The boss, or -phazelessDropAll: everything, as before.</summary>
        Everything,
    }

    /// <summary>
    /// What the dead leave (the one place for it). An ordinary enemy usually drops nothing: what it
    /// held and wore stays on its body, where it can be seen and not taken. A dead enemy drops one
    /// thing at most, and a room gives one at most (<see cref="MaxDropsPerRoom"/>).
    ///  - What is in its hands (weapon or shield) is the common find (<see cref="SkeletonHandChance"/>),
    ///    weighted towards kinds the players have not held so far in this run (<see cref="UnheldWeight"/>):
    ///    trying found weapons is what a run is for.
    ///  - Armour is rare, each kind by its own chance, the breastplate rarest: worn armour makes the
    ///    enemies' blows harmless, so a whole run should give one or two body pieces.
    ///  - A ghoul almost never drops its dagger, and only by its own roll.
    ///  - No floor is left without a find: after <see cref="PityAfterKills"/> kills with no drop the
    ///    next enemy with a weapon or shield nobody has held drops it, and the floor's last ordinary
    ///    enemy (not a ghoul) drops one from its hands if nothing has dropped. Neither gives armour.
    ///  - The boss drops everything, as before (its death ends the run).
    /// Decided by the host (or alone) from the enemy's seed (floor seed, room, index): the same floor,
    /// the same rolls (pity and the guarantee also depend on the order of the kills).
    /// <c>-phazelessDropAll</c> (and <see cref="DropAllForTests"/>) brings back the old rule:
    /// everybody drops everything.
    /// </summary>
    public static class LootRules
    {
        /// <summary>A skeleton drops what was in its hands (its weapon or its shield).</summary>
        public const float SkeletonHandChance = 0.30f;
        /// <summary>A ghoul drops its dagger.</summary>
        public const float GhoulChance = 0.03f;
        /// <summary>A skeleton that wears it drops its padded coat (if its hands did not drop).</summary>
        public const float PaddedCoatChance = 0.22f;
        public const float MailChance = 0.15f;
        /// <summary>The rarest.</summary>
        public const float BreastplateChance = 0.06f;
        public const float HelmetChance = 0.10f;
        public const int MaxDropsPerRoom = 1;
        /// <summary>Weight of a weapon or shield of a kind the players have not held in this run, against 1 for the rest.</summary>
        public const float UnheldWeight = 4f;
        /// <summary>Kills on a floor without a drop after which the next enemy with a weapon or shield nobody has held drops it.</summary>
        public const int PityAfterKills = 6;
        public const int RollSalt = 0x4C4F4F54, PickSalt = 0x4C4F4F55, ArmourSalt = 0x41524D52;
        public const string DropAllOption = "-phazelessDropAll";

        /// <summary>Tests that are about picking things up: every enemy drops everything, as before.</summary>
        public static bool DropAllForTests;
        static bool? s_dropAllOption;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            DropAllForTests = false;
            s_dropAllOption = null;
        }

        public static bool DropAll
        {
            get
            {
                if (DropAllForTests) return true;
                if (!s_dropAllOption.HasValue)
                    s_dropAllOption = Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, DropAllOption, StringComparison.OrdinalIgnoreCase));
                return s_dropAllOption.Value;
            }
        }

        /// <summary>The chance that what is in its hands drops.</summary>
        public static float HandChanceOf(EnemyKind kind) => kind == EnemyKind.Ghoul ? GhoulChance : SkeletonHandChance;

        /// <summary>The chance that a piece of this kind drops from one who wears it (0: not armour).</summary>
        public static float ArmourChanceOf(ItemKind kind)
        {
            switch (kind)
            {
                case ItemKind.PaddedCoat: return PaddedCoatChance;
                case ItemKind.Mail: return MailChance;
                case ItemKind.Breastplate: return BreastplateChance;
                case ItemKind.Helmet: return HelmetChance;
                default: return 0f;
            }
        }

        /// <summary>0..1 from an enemy's seed and a salt.</summary>
        public static float Roll(int seed, int salt) => (DungeonRandom.Derive(seed, salt) & 0xFFFFFF) / (float)0x1000000;

        public struct Thing
        {
            public ItemKind Kind;
            /// <summary>A weapon or shield of a kind the players have not held in this run (armour: nobody wears one).</summary>
            public bool Unheld;
        }

        /// <summary>What this floor has dropped so far.</summary>
        public sealed class FloorState
        {
            public int Drops, KillsSinceDrop;
            public readonly HashSet<int> RoomsWithADrop = new HashSet<int>();
        }

        /// <summary>
        /// The decision for one dead enemy: which of <paramref name="things"/> drops (null: none) and why.
        /// <paramref name="lastOrdinary"/>: no other ordinary enemy of the floor that is not a ghoul is alive
        /// (ghouls only ever roll: <see cref="GhoulChance"/>).
        /// Changes <paramref name="floor"/> as the death counts.
        /// </summary>
        public static ItemKind? Decide(int seed, EnemyKind kind, IReadOnlyList<Thing> things, int room, bool lastOrdinary, FloorState floor, out LootReason why)
        {
            floor.KillsSinceDrop++;
            if (things.Count == 0) { why = LootReason.HadNothing; return null; }
            bool roomFull = floor.RoomsWithADrop.Contains(room); // (MaxDropsPerRoom is 1)
            var hands = new List<Thing>(2);
            ItemKind? armour = null;
            bool anyUnheld = false;
            foreach (var t in things)
            {
                if (Armours.IsArmour(t.Kind))
                {
                    // Each piece by its own roll; the first that says yes.
                    if (armour == null && Roll(seed, ArmourSalt + (int)t.Kind) < ArmourChanceOf(t.Kind)) armour = t.Kind;
                    continue;
                }
                hands.Add(t);
                anyUnheld |= t.Unheld;
            }
            // (A floor whose last enemy dies in a room that had a drop has had one: the guarantee never meets the room limit.)
            // A ghoul only ever rolls: neither rule spends the floor's find on its dagger.
            bool rollsOnly = kind == EnemyKind.Ghoul;
            bool guarantee = !rollsOnly && lastOrdinary && floor.Drops == 0 && hands.Count > 0;
            bool pity = !rollsOnly && floor.KillsSinceDrop > PityAfterKills && anyUnheld;
            bool rolled = hands.Count > 0 && Roll(seed, RollSalt) < HandChanceOf(kind);
            if (guarantee) why = LootReason.FloorGuarantee;
            else if (pity) why = LootReason.Pity;
            else if (rolled) why = LootReason.Rolled;
            else if (armour.HasValue) why = LootReason.RolledArmour;
            else { why = LootReason.Nothing; return null; }
            if (roomFull && why != LootReason.FloorGuarantee) { why = LootReason.RoomHadOne; return null; }
            var pick = why == LootReason.RolledArmour ? armour.Value : Pick(seed, hands, onlyUnheld: why != LootReason.Rolled && anyUnheld);
            floor.Drops++;
            floor.KillsSinceDrop = 0;
            floor.RoomsWithADrop.Add(room);
            return pick;
        }

        /// <summary>One of the things, by weight (<see cref="UnheldWeight"/> for the unheld), from the seed.</summary>
        public static ItemKind Pick(int seed, IReadOnlyList<Thing> things, bool onlyUnheld)
        {
            float total = 0f;
            foreach (var t in things) if (!onlyUnheld || t.Unheld) total += t.Unheld ? UnheldWeight : 1f;
            float at = Roll(seed, PickSalt) * total;
            ItemKind last = things[0].Kind;
            foreach (var t in things)
            {
                if (onlyUnheld && !t.Unheld) continue;
                last = t.Kind;
                at -= t.Unheld ? UnheldWeight : 1f;
                if (at < 0f) return t.Kind;
            }
            return last;
        }
    }
}
