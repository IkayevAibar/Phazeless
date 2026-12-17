using UnityEngine;

namespace Phazeless.Feedback
{
    /// <summary>
    /// A heavy blow, a kick that lands, a slam: the world stands nearly still for a few hundredths of
    /// a second. Alone only: in co-op the host's world must keep in step with every peer, so there is
    /// none (<see cref="Forbidden"/>: a network session is open). Never under a pause or the reward
    /// cards (time already stopped: nothing is changed), never in batch mode (tests, the smoke test).
    /// It gives time back only if it is still its own slowing; a dash press ends it at once
    /// (PlayerController), so no press waits on it.
    /// </summary>
    [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] // reset in ResetStatics
    public static class HitStop
    {
        /// <summary>The speed of time while it holds.</summary>
        public const float Scale = 0.05f;
        /// <summary>Seconds (real) for a heavy blow / a landed kick / a slam.</summary>
        public const float HeavyBlow = 0.05f, Kick = 0.06f, Slam = 0.08f;
        /// <summary>The longest it ever holds, however many come at once.</summary>
        public const float Longest = 0.1f;

        /// <summary>True while a network session is open (set by the network layer).</summary>
        public static System.Func<bool> Forbidden;
        /// <summary>Off for good (the settings' effects switch could, -phazelessNoEffects does).</summary>
        public static bool Off;
        public static bool Holding { get; private set; }
        public static int Count { get; private set; }

        static float s_until, s_began;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Holding = false;
            Count = 0;
            Forbidden = null;
            Off = false;
        }

        public static void Request(float seconds)
        {
            if (Off || Application.isBatchMode || (Forbidden != null && Forbidden())) return;
            if (!Holding)
            {
                if (Time.timeScale != 1f) return; // paused, cards open, or somebody else's slowing
                Time.timeScale = Scale;
                Holding = true;
                s_began = Time.unscaledTime;
                s_until = s_began;
                Count++;
            }
            s_until = Mathf.Min(s_began + Longest, Mathf.Max(s_until, Time.unscaledTime + seconds));
        }

        /// <summary>Once a frame (FeedbackHub): give time back when it is due.</summary>
        public static void Tick()
        {
            if (Holding && Time.unscaledTime >= s_until) End();
        }

        public static void End()
        {
            if (!Holding) return;
            Holding = false;
            if (Mathf.Approximately(Time.timeScale, Scale)) Time.timeScale = 1f; // a pause that came meanwhile keeps its 0
        }
    }
}
