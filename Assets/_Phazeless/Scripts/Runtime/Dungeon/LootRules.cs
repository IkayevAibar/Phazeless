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
        /// <summary>Its roll said yes.</summary>
        Rolled,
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
    /// held and wore stays on its body, where it can be seen and not taken. About one in four
    /// skeletons (<see cref="SkeletonChance"/>) drops exactly one of its things, weighted towards
    /// what nobody of the killers' side holds or wears; never more than <see cref="MaxDropsPerRoom"/>
    /// in a room. A ghoul almost never drops its dagger. A floor is never left without a useful
    /// thing: after <see cref="PityAfterKills"/> kills with no drop the next enemy with something
    /// useful drops it, and the floor's last ordinary enemy drops one if none has. The boss drops
    /// everything, as before (its death ends the run). Everything is decided by the host (or alone)
    /// from the enemy's seed (floor seed, room, index): the same floor, the same rolls.
    /// <c>-phazelessDropAll</c> (and <see cref="DropAllForTests"/>) brings back the old rule:
    /// everybody drops everything.
    /// </summary>
    public static class LootRules
    {
        public const float SkeletonChance = 0.25f;
        public const float GhoulChance = 0.03f;
        public const int MaxDropsPerRoom = 1;
        /// <summary>Weight of a thing nobody of the killers' side holds or wears, against 1 for the rest.</summary>
        public const float UnheldWeight = 4f;
        /// <summary>Kills on a floor without a drop after which the next enemy that has something useful drops it.</summary>
        public const int PityAfterKills = 6;
        public const int RollSalt = 0x4C4F4F54, PickSalt = 0x4C4F4F55;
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

        public static float ChanceOf(EnemyKind kind) => kind == EnemyKind.Ghoul ? GhoulChance : SkeletonChance;

        /// <summary>0..1 from an enemy's seed and a salt.</summary>
        public static float Roll(int seed, int salt) => (DungeonRandom.Derive(seed, salt) & 0xFFFFFF) / (float)0x1000000;

        public struct Thing
        {
            public ItemKind Kind;
            /// <summary>Nobody of the killers' side holds or wears one.</summary>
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
            bool anyUnheld = false;
            foreach (var t in things) anyUnheld |= t.Unheld;
            // (A floor whose last enemy dies in a room that had a drop has had one: the guarantee never meets the room limit.)
            // A ghoul only ever rolls: neither rule spends the floor's useful thing on its dagger.
            bool rollsOnly = kind == EnemyKind.Ghoul;
            bool guarantee = !rollsOnly && lastOrdinary && floor.Drops == 0;
            bool pity = !rollsOnly && floor.KillsSinceDrop > PityAfterKills && anyUnheld;
            bool rolled = Roll(seed, RollSalt) < ChanceOf(kind);
            if (guarantee) why = LootReason.FloorGuarantee;
            else if (pity) why = LootReason.Pity;
            else if (rolled) why = LootReason.Rolled;
            else { why = LootReason.Nothing; return null; }
            if (roomFull && why != LootReason.FloorGuarantee) { why = LootReason.RoomHadOne; return null; }
            var pick = Pick(seed, things, onlyUnheld: why != LootReason.Rolled && anyUnheld);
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
