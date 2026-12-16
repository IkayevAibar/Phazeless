using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>How a skeleton decides what to do in a fight.</summary>
    public enum SkeletonMind
    {
        /// <summary>The first one: walks to its distance, attacks in a fixed rhythm, parries by chance.</summary>
        Scripted = 0,
        /// <summary>Weighs its next step and its chance to strike several times a second. Committed combat mode only.</summary>
        Tactical = 1,
    }

    /// <summary>
    /// The numbers of the Tactical mind (SkeletonBrain.Tactics); every kind of enemy has its own set. Lengths in metres, times in
    /// seconds, costs and worths in the mind's own unit: 1 is about what standing exactly at its
    /// distance is worth to it when it presses.
    /// </summary>
    [System.Serializable]
    public class SkeletonTuning
    {
        public const string MindOption = "-phazelessSkeletonMind";
        public const string SkillOption = "-phazelessSkeletonSkill";

        [Tooltip("Which mind skeletons get. The FreeAim combat mode has the Scripted one only.")]
        public SkeletonMind Mind = SkeletonMind.Tactical;
        [Tooltip("0: sees late, misjudges distances, hardly minds a swing. 1: sees at once, knows its reach, gets out of the way.")]
        [Range(0f, 1f)] public float Skill = 0.2f;

        [Header("Thinking")]
        [Tooltip("Seconds between two decisions.")]
        public float ThinkEvery = 0.07f;
        [Tooltip("The chance, at each decision, that it sees where its target is now: for skill 0; for 1 it always does.")]
        [Range(0f, 1f)] public float NoticeAtZero = 0.2f;
        [Tooltip("How far into an opponent's swing (0..1) it recognises it as one, at skill 0 and at skill 1.")]
        public float SwingSeenAtZero = 0.4f, SwingSeenAtOne = 0.15f;

        [Header("Distances")]
        [Tooltip("From the pelvis to the hand of a stretched arm. With the weapon's own length this is its reach.")]
        public float ArmReach = 0.72f;
        [Tooltip("Nearer to its target than this it uses its steps and judgement; further away it just walks up to it.")]
        public float FightDistance = 3.2f;
        [Tooltip("How far ahead a step looks.")]
        public float StepLength = 0.35f;
        [Tooltip("How much too far away it thinks it can strike from, at skill 0.")]
        public float ReachError = 0.35f;
        [Tooltip("While it waits: how far beyond the opponent's reach it likes to be.")]
        public float WaitingMargin = 0.35f;
        [Tooltip("Room it keeps between itself and a friend, and an opponent.")]
        public float FriendSpace = 1.5f, FoeSpace = 0.95f;

        [Header("What a step costs, and is worth")]
        public float Crowding = 1f;
        public float Threat = 2.2f;
        public float InTheirReach = 0.5f;
        public float InFrontOfThem = 0.3f;
        public float Wall = 1.2f;
        [Tooltip("Of turning to another direction, right after the last turn; it falls to a quarter in about half a second.")]
        public float ChangeOfMind = 0.5f;
        [Tooltip("Of walking at all.")]
        public float Effort = 0.06f;
        [Tooltip("Of being at the distance it strikes from, pressing and waiting.")]
        public float ApproachPressing = 1.5f, ApproachWaiting = 0.45f;
        [Tooltip("Of standing still while it waits: grows by so much a second, up to so much, and goes away again as it walks.")]
        public float RestlessPerSecond = 0.8f, MostRestless = 0.8f;
        [Tooltip("A step has to be this much better than standing still.")]
        public float WorthMoving = 0.08f;

        [Header("Press and wait")]
        [Tooltip("How fast the drive to attack comes back, per second, and what one swing takes of it (0..1 in all).")]
        public float DrivePerSecond = 0.42f;
        public float DrivePerSwing = 0.5f;
        [Tooltip("It waits at most this long between two spells of pressing.")]
        public float LongestWait = 2f;
        [Tooltip("It stops pressing when its drive falls below this.")]
        public float TiredAt = 0.2f;

        [Header("When to strike")]
        [Tooltip("The wish to strike has to exceed this.")]
        public float StrikeAt = 0.45f;
        [Tooltip("Times the wish to strike when not pressing.")]
        public float WaitingWish = 0.4f;
        [Tooltip("Times the wish while the opponent recovers, has missed, was stopped or lies there: at skill 0, and what skill 1 adds.")]
        public float OpeningFactor = 1.6f, OpeningSkill = 1.2f;
        [Tooltip("Times the wish while a friend is in the middle of a swing: they come one after another rather than all at once.")]
        [Range(0f, 1f)] public float WhileAFriendStrikes = 0.35f;
        [Tooltip("Degrees to either side in which a friend within reach keeps it from cutting; for a thrust or an overhead.")]
        public float FriendInTheWay = 50f, FriendInTheWayNarrow = 18f;

        [Header("Shaken (poise below 1) and with a broken guard")]
        [Tooltip("Times what danger costs, and times the wish to approach and strike, at no poise at all.")]
        public float ShakenCaution = 3f;
        public float ShakenWish = 0.3f;

        [Header("Which swing (shares of those that are possible)")]
        [Range(0f, 1f)] public float ThrustShare = 0.16f;
        [Range(0f, 1f)] public float HeavyShare = 0.14f;

        [Header("Parrying")]
        [Tooltip("How much later than at once (in the opponent's progress, 0..1) it raises its guard, at skill 0; and how much that varies from swing to swing.")]
        public float ParryLateAtZero = 0.22f;
        public float ParryLateSpread = 0.14f;

        [Tooltip("Off: it never parries.")]
        public bool Parries = true;

        [Header("In and out again (an enemy that does not stay in front of its target)")]
        [Tooltip("Metres further away than its striking distance it goes while it is not pressing. 0: it waits about where it fights.")]
        public float WaitFurther = 0f;
        [Tooltip("It runs whenever it is in a hurry, whatever its skill.")]
        public bool Runs = false;

        /// <summary>
        /// A ghoul's: no fear of a weapon or of what stands before it, no parry; several quick
        /// strikes on end for little drive, and then away until it has come back.
        /// </summary>
        public static SkeletonTuning NewGhoul() => new SkeletonTuning
        {
            Parries = false,
            WaitFurther = 1.5f,
            Runs = true,
            ArmReach = 0.8f,
            FriendSpace = 1.1f, FoeSpace = 0.8f,
            Threat = 0.15f, InTheirReach = 0f, InFrontOfThem = 0f,
            RestlessPerSecond = 1.2f,
            ApproachPressing = 2.2f, ApproachWaiting = 1.4f,
            DrivePerSecond = 0.34f, DrivePerSwing = 0.28f, TiredAt = 0.15f, LongestWait = 1.6f,
            WaitingWish = 0.1f, WhileAFriendStrikes = 0.9f,
            ShakenCaution = 1.2f, ShakenWish = 0.5f,
            ThrustShare = 0.5f, HeavyShare = 0.04f,
        };

        public SkeletonTuning Clone() => (SkeletonTuning)MemberwiseClone();

        static SkeletonMind? s_mind;
        static float? s_skill;

        // Domain reload may be off: every Play session reads the asset and the command line anew.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_mind = null;
            s_skill = null;
        }

        /// <summary>The mind skeletons made from now on get: the asset's, unless the command line says otherwise.</summary>
        public static SkeletonMind CurrentMind
        {
            get
            {
                if (!s_mind.HasValue) ReadCommandLine(System.Environment.GetCommandLineArgs());
                return s_mind.Value;
            }
            set => s_mind = value;
        }

        /// <summary>The skill skeletons made from now on get.</summary>
        public static float CurrentSkill
        {
            get
            {
                if (!s_skill.HasValue) ReadCommandLine(System.Environment.GetCommandLineArgs());
                return s_skill.Value;
            }
            set => s_skill = Mathf.Clamp01(value);
        }

        static void ReadCommandLine(string[] args)
        {
            var asset = CombatSettings.Active.Skeletons;
            Parse(args, out var mind, out var skill, out string problem);
            if (problem != null) Debug.LogError("[Phazeless] " + problem);
            if (!s_mind.HasValue) s_mind = mind ?? asset.Mind;
            if (!s_skill.HasValue) s_skill = skill ?? asset.Skill;
        }

        /// <summary>The two options; null where one was not given or is wrong (<paramref name="problem"/> says what).</summary>
        public static void Parse(string[] args, out SkeletonMind? mind, out float? skill, out string problem)
        {
            mind = null;
            skill = null;
            problem = null;
            int i = System.Array.IndexOf(args, MindOption);
            if (i >= 0)
            {
                string value = i + 1 < args.Length ? args[i + 1] : "";
                if (value == "scripted") mind = SkeletonMind.Scripted;
                else if (value == "tactical") mind = SkeletonMind.Tactical;
                else problem = $"{MindOption} wants scripted or tactical, not '{value}'";
            }
            i = System.Array.IndexOf(args, SkillOption);
            if (i < 0) return;
            string number = i + 1 < args.Length ? args[i + 1] : "";
            if (float.TryParse(number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f) && f >= 0f && f <= 1f) skill = f;
            else problem = $"{SkillOption} wants a number from 0 to 1, not '{number}'";
        }
    }
}
