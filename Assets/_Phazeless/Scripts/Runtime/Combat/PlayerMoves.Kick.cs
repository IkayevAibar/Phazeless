using UnityEngine;

namespace Phazeless.Combat
{
    // The kick comes in the next commit; until then a press is taken and does nothing.
    public sealed partial class PlayerMoves
    {
        float _kickAskedAt = float.NegativeInfinity;
        bool Kicking => false;
        void StepKick() { }
        bool TryKick() => true;
    }
}
