using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Collects per-frame <see cref="CharacterIntent"/>s for a consumer that reads less often
    /// than every frame (e.g. a network send tick), so that nothing is lost in between:
    /// held state (Move, Run, HasAim/AimPoint, Attack, Block, Thrust, Heavy, SwingIsWorld, Raise) is the latest added,
    /// SwingDelta is the sum of the deltas of added intents that had Attack held, ToggleLimp / Shove / Kick are true if they were set
    /// in any added intent. <see cref="Consume"/> returns that and clears the deltas and
    /// one-shots; the held state is kept, so consuming again with nothing added returns it with
    /// zero delta and no one-shots.
    ///
    /// Note: world-space swing deltas (SwingIsWorld) from several frames are projected with one
    /// facing when the sum is applied, which differs from frame-by-frame application only if
    /// the character turned in between. If SwingIsWorld changes between adds, the sum mixes
    /// both kinds (only happens when the setting is toggled).
    /// </summary>
    public struct CharacterIntentAccumulator
    {
        CharacterIntent _pending;

        /// <summary>What <see cref="Consume"/> would return now, without clearing anything.</summary>
        public CharacterIntent Peek => _pending;

        public void Add(in CharacterIntent frame)
        {
            // Like SwordArmController.Submit: a swing delta only counts in a frame with Attack held,
            // so cursor travel before the attack press is not carried into it.
            var swing = frame.Attack ? _pending.SwingDelta + frame.SwingDelta : _pending.SwingDelta;
            bool limp = _pending.ToggleLimp || frame.ToggleLimp;
            bool shove = _pending.Shove || frame.Shove;
            bool kick = _pending.Kick || frame.Kick;
            bool stance = _pending.NextStance || frame.NextStance;
            _pending = frame;
            _pending.Kick = kick;
            _pending.NextStance = stance;
            _pending.SwingDelta = swing;
            _pending.ToggleLimp = limp;
            _pending.Shove = shove;
        }

        public CharacterIntent Consume()
        {
            var result = _pending;
            _pending.SwingDelta = Vector2.zero;
            _pending.ToggleLimp = false;
            _pending.Shove = false;
            _pending.Kick = false;
            _pending.NextStance = false;
            return result;
        }
    }
}
