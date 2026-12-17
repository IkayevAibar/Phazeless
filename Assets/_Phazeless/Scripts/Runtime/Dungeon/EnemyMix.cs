using Phazeless.AI;
using Phazeless.Combat;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Who stands where on a floor, and with what. The generator says how many enemies a room has and where; this
    /// says which of them are ghouls, from the floor's seed alone, so every peer and every run
    /// agree and the layouts stay what they were. A ghoul takes the place of a skeleton, one for
    /// one: measured, it is no more dangerous than the one it replaces.
    ///  - None in the first room with enemies of a run: people meet skeletons first.
    ///  - None in the FreeAim combat mode, which stays what it was.
    ///  - At most every second one in a room, rounded down for a lone enemy too: a ghoul is meant to
    ///    come with somebody to fight in front of it.
    /// </summary>
    public static class EnemyMix
    {
        /// <summary>The chance, in 100, of each place that may be a ghoul's to be one.</summary>
        public const int GhoulPercent = 60;

        public static EnemyKind At(DungeonLayout layout, int room, int index)
        {
            if (room == layout.BossRoom) return EnemyKind.Warden; // in either combat mode
            if (CombatSettings.CurrentMode != CombatMode.Committed) return EnemyKind.Skeleton;
            if (layout.Parameters.Floor == 0 && room <= FirstWithEnemies(layout)) return EnemyKind.Skeleton;
            if (index % 2 == 0) return EnemyKind.Skeleton; // the first, third ... of a room
            var dice = new DungeonRandom(DungeonRandom.Derive(layout.Seed, room + 101, index));
            return dice.Chance(GhoulPercent) ? EnemyKind.Ghoul : EnemyKind.Skeleton;
        }

        /// <summary>
        /// What the enemy with this seed holds. In the first room with enemies of a run nothing that
        /// takes both hands: those come when one has seen a skeleton or two.
        /// </summary>
        public static Loadout HoldsAt(DungeonLayout layout, int room, EnemyKind kind, int seed)
        {
            var loadout = Enemies.LoadoutFor(kind, seed);
            return loadout.IsTwoHanded() && layout.Parameters.Floor == 0 && room <= FirstWithEnemies(layout) ? Loadout.Sword : loadout;
        }

        /// <summary>
        /// What the enemy with this seed wears: skeletons only, each slot by itself, seldom on the
        /// first floor and more often further down (<see cref="ArmourSettings.PercentOn"/>), and
        /// never in the first room with enemies of a run. Numbers of its own: what it holds and
        /// who it is stay what they were.
        /// </summary>
        public static Outfit WearsAt(DungeonLayout layout, int room, EnemyKind kind, int seed)
        {
            var outfit = new Outfit();
            if (!ArmourSettings.InUse) return outfit;
            if (!Enemies.Of(kind).Wears.Nothing) return Enemies.Of(kind).Wears; // the boss: always the same
            if (kind != EnemyKind.Skeleton) return outfit;
            int floor = layout.Parameters.Floor;
            if (floor == 0 && room <= FirstWithEnemies(layout)) return outfit;
            var dice = new DungeonRandom(DungeonRandom.Derive(seed, 907, 1));
            int percent = ArmourSettings.Active.PercentOn(floor);
            bool body = dice.Chance(percent), head = dice.Chance(percent);
            int which = dice.Range(0, 100);
            // The first floor has no plate; below it all three are about as common.
            if (body) outfit = outfit.With(which < 45 ? ItemKind.PaddedCoat : which < 75 || floor == 0 ? ItemKind.Mail : ItemKind.Breastplate);
            if (head) outfit = outfit.With(ItemKind.Helmet);
            return outfit;
        }

        static int FirstWithEnemies(DungeonLayout layout)
        {
            for (int r = 0; r < layout.Rooms.Count; r++)
                if (layout.Rooms[r].EnemySpawns.Count > 0) return r;
            return -1;
        }
    }
}
