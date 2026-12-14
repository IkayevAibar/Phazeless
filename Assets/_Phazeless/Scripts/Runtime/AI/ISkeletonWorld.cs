using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>
    /// What a world with walls and rooms (the dungeon) tells a <see cref="SkeletonBrain"/> that
    /// an open arena does not: whom it may go for at all, and the way round walls. A brain
    /// without one (<see cref="SkeletonBrain.World"/> null: the sandbox) behaves as it always did.
    /// </summary>
    public interface ISkeletonWorld
    {
        /// <summary>
        /// May <paramref name="skeleton"/> take <paramref name="candidate"/> (a living hostile
        /// character) as its target, or keep it? Asked on top of the brain's own conditions
        /// (side, range, leash). The dungeon says no while the skeleton's room has not been
        /// entered, and for anyone behind a closed door or in another part of the dungeon.
        /// </summary>
        bool MayTarget(SkeletonBrain skeleton, Health candidate);

        /// <summary>
        /// Walking from <paramref name="from"/> towards <paramref name="to"/> (both on the
        /// ground, y ignored): if the straight way is blocked by a wall, the point to walk to
        /// next, and true. False if the straight way is clear, or if there is no way at all:
        /// the brain then walks straight at its target with its own steering, as it does
        /// without a world. While this returns true the brain neither stops to fight nor starts
        /// an attack: whatever is near, it is on the other side of a wall.
        /// </summary>
        bool TryGetWaypoint(SkeletonBrain skeleton, Vector3 from, Vector3 to, out Vector3 waypoint);
    }
}
