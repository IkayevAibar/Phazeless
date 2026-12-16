using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>Which rules a fight follows. One switch for the whole game: <see cref="CombatSettings.CurrentMode"/>.</summary>
    public enum CombatMode
    {
        /// <summary>The first model: the mouse carries the blade, one health pool, a knockdown from one big blow.</summary>
        FreeAim = 0,
        /// <summary>The second model: committed swings, automatic parry, poise, blunt and penetrating damage.</summary>
        Committed = 1,
    }

    /// <summary>What kind of harm a blow does. Goes over the wire with the damage number.</summary>
    public enum DamageType : byte
    {
        /// <summary>Not said: the FreeAim mode, and hits that have no parts.</summary>
        None = 0,
        Blunt = 1,
        Cutting = 2,
        Piercing = 3,
    }

    /// <summary>How the damage of one kind of swing divides among the three types. The three add up to 1.</summary>
    [System.Serializable]
    public struct DamageSplit
    {
        [Range(0f, 1f)] public float Blunt, Cutting, Piercing;
        public DamageSplit(float blunt, float cutting, float piercing) { Blunt = blunt; Cutting = cutting; Piercing = piercing; }
    }

    /// <summary>
    /// What a character takes of each type of damage, in the Committed mode: 1 is all of it, less
    /// is resistance, more is weakness. It counts for health and for poise, not for how far a blow
    /// shoves the body. Part of the character's data; armour would multiply into it.
    /// </summary>
    [System.Serializable]
    public class DamageResistance
    {
        public float Blunt = 1f, Cutting = 1f, Piercing = 1f;

        /// <summary>Bare bones: a point goes between them, an edge finds little to cut, a hammer breaks them.</summary>
        public static DamageResistance NewBones() => new DamageResistance { Blunt = 1.25f, Cutting = 0.9f, Piercing = 0.4f };
        public DamageResistance Clone() => (DamageResistance)MemberwiseClone();
    }

    /// <summary>
    /// What makes one weapon different from another in <see cref="CombatMode.Committed"/>. The
    /// values here are the sword's; <see cref="NewMace"/> has the mace's, and so on.
    /// </summary>
    [System.Serializable]
    public class WeaponStats
    {
        [Tooltip("How fast swings play: 1 is SwingTuning's durations, 2 is twice as fast.")]
        public float SwingRate = 1f;
        [Tooltip("0..1. How much slower a swing is at its ends than in its middle (a heavy head: more).")]
        public float EndSlowdown = 0.5f;
        [Tooltip("Larger: slower to recover. Lengthens the pause after an attack and the lock-out after a feint.")]
        public float RecoveryFactor = 0.5f;
        [Tooltip("Multiplies how long the weapon is thrown back by a blow on another weapon.")]
        public float ReboundFactor = 1f;
        [Tooltip("Multiplies how fast the wielder turns while attacking.")]
        public float TurnFactor = 1f;
        [Tooltip("0 = guard, 1 = tip. The stretch of the blade that deals full damage. Nearer the guard than SweetStart " +
                 "damage falls to nothing at the guard; past SweetEnd it falls towards the tip.")]
        [Range(0f, 1f)] public float SweetStart = 0.45f;
        [Range(0f, 1f)] public float SweetEnd = 0.85f;
        [Tooltip("Blunt / cutting / piercing damage of a cut from either side, of a heavy swing, and of a thrust.")]
        public DamageSplit Cut = new DamageSplit(0.15f, 0.85f, 0f);
        public DamageSplit Heavy = new DamageSplit(0.2f, 0.8f, 0f);
        public DamageSplit Thrust = new DamageSplit(0.05f, 0f, 0.95f);

        [Tooltip("All its damage, times this.")]
        public float DamageFactor = 0.88f;
        [Tooltip("Times the damage of its heavy swing and of its thrust, on top of SwingTuning's multipliers: what it is good at.")]
        public float HeavyStrength = 1f, ThrustStrength = 1f;
        [Tooltip("Times how often an AI makes a heavy swing or a thrust with it: what it is for.")]
        public float HeavyOften = 1f, ThrustOften = 1f;
        [Tooltip("Times what it costs its own wielder's guard to parry with it. Above 1: a poor guard.")]
        public float GuardWear = 1f;
        [Tooltip("Times what a blow of it on a weapon or a shield takes from the guard.")]
        public float GuardDamage = 1f;
        [Tooltip("m/s the whole body behind a weapon or a shield is shoved back, per m/s of impact.")]
        public float GuardShove = 0.01f;
        [Tooltip("Share of the poise that is left which a blow on a weapon or a shield takes, per m/s of impact.")]
        public float GuardShake = 0f;
        [Tooltip("Off: there is nothing to thrust with, a thrust becomes an ordinary cut.")]
        public bool CanThrust = true;
        [Tooltip("Off: no edge, so it does not matter which way round it lands.")]
        public bool HasEdge = true;
        [Tooltip("0 = none. Otherwise the weapon strikes with a head that begins here (0 = guard, 1 = tip): full damage on the head, " +
                 "HaftFactor below it, and the sweet stretch above is not used.")]
        [Range(0f, 1f)] public float HeadStart = 0f;
        [Range(0f, 1f)] public float HaftFactor = 0.25f;

        /// <summary>A one-handed mace: slow, slow to recover, blunt, all in the head. No thrust.</summary>
        public static WeaponStats NewMace() => new WeaponStats
        {
            SwingRate = 0.8f,
            EndSlowdown = 0.7f,
            RecoveryFactor = 1.2f,
            ReboundFactor = 0.7f,
            TurnFactor = 0.85f,
            Cut = new DamageSplit(0.95f, 0.05f, 0f),
            Heavy = new DamageSplit(0.95f, 0.05f, 0f),
            Thrust = new DamageSplit(0.95f, 0.05f, 0f),
            DamageFactor = 1f,
            GuardDamage = 4.8f,
            GuardShove = 0.26f,
            GuardShake = 0.035f,
            CanThrust = false,
            HasEdge = false,
            HeadStart = 0.74f,
            HaftFactor = 0.25f,
        };

        /// <summary>
        /// A dagger: quick to swing, quicker to recover, little behind a cut and nothing that moves
        /// a guard; its thrust is what it is for. Parrying with so short a blade wears the guard out.
        /// </summary>
        public static WeaponStats NewDagger() => new WeaponStats
        {
            SwingRate = 1.5f,
            EndSlowdown = 0.35f,
            RecoveryFactor = 0f,
            ReboundFactor = 1f,
            TurnFactor = 1.3f,
            SweetStart = 0.25f,
            SweetEnd = 1f,
            Cut = new DamageSplit(0.05f, 0.95f, 0f),
            Heavy = new DamageSplit(0.1f, 0.9f, 0f),
            Thrust = new DamageSplit(0.03f, 0f, 0.97f),
            DamageFactor = 0.55f,
            ThrustStrength = 1.25f,
            GuardWear = 1.8f,
            GuardDamage = 0.5f,
            GuardShove = 0f,
        };

        /// <summary>A spear: the thrust first, and from further away than anything but a halberd; next to nothing with the shaft.</summary>
        public static WeaponStats NewSpear() => new WeaponStats
        {
            SwingRate = 0.95f, EndSlowdown = 0.5f, RecoveryFactor = 0.6f, TurnFactor = 0.85f,
            HeadStart = 0.82f, HaftFactor = 0.2f,
            // (A broad blade: between ribs it breaks what it does not find.)
            Cut = new DamageSplit(0.4f, 0.6f, 0f), Heavy = new DamageSplit(0.4f, 0.6f, 0f), Thrust = new DamageSplit(0.15f, 0.25f, 0.6f),
            DamageFactor = 0.98f, ThrustStrength = 1.3f, ThrustOften = 4f,
        };

        /// <summary>A two-handed sword: wide, heavy cuts, slow.</summary>
        public static WeaponStats NewGreatsword() => new WeaponStats
        {
            SwingRate = 0.76f, EndSlowdown = 0.6f, RecoveryFactor = 0.8f, TurnFactor = 0.8f,
            SweetStart = 0.4f, SweetEnd = 0.9f,
            Cut = new DamageSplit(0.2f, 0.8f, 0f), Heavy = new DamageSplit(0.25f, 0.75f, 0f), Thrust = new DamageSplit(0.1f, 0f, 0.9f),
            DamageFactor = 1.5f, GuardWear = 0.85f,
            GuardDamage = 2.2f, GuardShove = 0.1f, GuardShake = 0.01f,
        };

        /// <summary>A halberd: the longest; a chop that cuts and crushes and goes through a guard; very slow.</summary>
        public static WeaponStats NewHalberd() => new WeaponStats
        {
            SwingRate = 0.62f, EndSlowdown = 0.7f, RecoveryFactor = 1.4f, ReboundFactor = 0.8f, TurnFactor = 0.7f,
            HeadStart = 0.75f, HaftFactor = 0.2f,
            Cut = new DamageSplit(0.45f, 0.55f, 0f), Heavy = new DamageSplit(0.45f, 0.55f, 0f), Thrust = new DamageSplit(0.1f, 0.1f, 0.8f),
            DamageFactor = 1.3f, HeavyOften = 2.5f,
            GuardDamage = 4f, GuardShove = 0.2f, GuardShake = 0.03f,
        };

        /// <summary>A one-handed axe: between the sword and the mace.</summary>
        public static WeaponStats NewAxe() => new WeaponStats
        {
            SwingRate = 0.95f, EndSlowdown = 0.55f, RecoveryFactor = 0.6f, ReboundFactor = 0.85f, TurnFactor = 0.92f,
            HeadStart = 0.7f, HaftFactor = 0.25f, CanThrust = false,
            Cut = new DamageSplit(0.4f, 0.6f, 0f), Heavy = new DamageSplit(0.4f, 0.6f, 0f), Thrust = new DamageSplit(0.4f, 0.6f, 0f),
            DamageFactor = 1.5f,
            GuardDamage = 2.6f, GuardShove = 0.12f, GuardShake = 0.015f,
        };

        /// <summary>Bare hands: better than nothing, hardly.</summary>
        public static WeaponStats NewFists() => new WeaponStats
        {
            SwingRate = 1.5f, RecoveryFactor = 0f, SweetStart = 0f, SweetEnd = 1f, HasEdge = false, CanThrust = false,
            Cut = new DamageSplit(1f, 0f, 0f), Heavy = new DamageSplit(1f, 0f, 0f), Thrust = new DamageSplit(1f, 0f, 0f),
            DamageFactor = 0.3f, GuardDamage = 0.3f, GuardShove = 0f, GuardWear = 4f,
        };

        public float StrengthOf(SwingKind kind) => kind == SwingKind.Thrust ? ThrustStrength : kind == SwingKind.Heavy ? HeavyStrength : 1f;

        public WeaponStats Clone() => (WeaponStats)MemberwiseClone();

        public DamageSplit SplitFor(SwingKind kind) => kind == SwingKind.Thrust ? Thrust : kind == SwingKind.Heavy ? Heavy : Cut;

        /// <summary>
        /// Damage factor for a hit at <paramref name="fraction"/> of the blade (0 guard, 1 tip).
        /// A thrust lands with the tip by intention: no loss there.
        /// </summary>
        public float PositionFactor(float fraction, bool thrust, float tipLoss)
        {
            fraction = Mathf.Clamp01(fraction);
            if (HeadStart > 0f) return fraction >= HeadStart ? 1f : HaftFactor;
            if (fraction < SweetStart) return fraction / Mathf.Max(SweetStart, 1e-4f);
            if (thrust || fraction <= SweetEnd) return 1f;
            float t = (fraction - SweetEnd) / Mathf.Max(1f - SweetEnd, 1e-4f);
            return 1f - t * t * tipLoss;
        }
    }

    /// <summary>From the speed of a contact to damage.</summary>
    [System.Serializable]
    public class DamageTuning
    {
        [Tooltip("m/s. Below this the blow enters along a smooth curve instead of counting fully.")]
        public float LowSpeed = 4f;
        [Tooltip("m/s. Faster than this counts as this.")]
        public float SpeedCap = 20f;
        [Tooltip("Damage per m/s of impact, before the place on the blade, the kind of swing and the bone.")]
        public float DamagePerSpeed = 2f;
        [Tooltip("Damage lost at the very tip of the blade (0.75: a quarter is left).")]
        [Range(0f, 1f)] public float TipLoss = 0.75f;
        [Tooltip("A contact worth less than this is a touch: no hit, and the swing can still land a real one.")]
        public float MinCountedDamage = 3f;
        [Tooltip("Penetrating damage left when the flat of the blade lands instead of the edge.")]
        [Range(0f, 1f)] public float FlatPenetration = 0.3f;

        public DamageTuning Clone() => (DamageTuning)MemberwiseClone();

        /// <summary>
        /// Speed that counts, in m/s: capped, and below LowSpeed bent down by (2 - x) x^2,
        /// x = speed / LowSpeed, which joins the straight line with the same slope.
        /// </summary>
        public float Impact(float speed)
        {
            speed = Mathf.Clamp(speed, 0f, SpeedCap);
            if (speed >= LowSpeed || LowSpeed <= 0f) return speed;
            float x = speed / LowSpeed;
            return (2f - x) * x * x * LowSpeed;
        }
    }

    /// <summary>The two health pools, and poise: how steady a body is.</summary>
    [System.Serializable]
    public class PoiseTuning
    {
        [Header("Health pools (each as big as MaxHealth)")]
        [Tooltip("Health the penetrating part of a blow takes from its pool, per point of damage.")]
        public float PenetratingDrain = 1f;
        [Tooltip("Health the blunt part takes from the other pool, per point of damage.")]
        public float BluntDrain = 1f;

        [Header("Poise (0..1)")]
        [Tooltip("Share of the poise that is left which one point of blunt / penetrating damage takes.")]
        public float LossPerBlunt = 0.036f;
        public float LossPerPenetrating = 0.012f;
        [Tooltip("One blow takes at most this share of the poise that is left.")]
        [Range(0f, 1f)] public float MaxLossShare = 0.9f;
        [Tooltip("Poise never falls below this.")]
        [Range(0f, 1f)] public float Floor = 0.05f;
        [Tooltip("Poise that comes back per second.")]
        public float RegenPerSecond = 0.42f;
        [Tooltip("An attack can only begin, and a swing only goes on, at this poise or more.")]
        [Range(0f, 1f)] public float AttackPoise = 0.8f;

        [Header("Knockdown")]
        [Tooltip("A blow that leaves this much poise or less knocks the body down.")]
        [Range(0f, 1f)] public float CollapsePoise = 0.16f;
        [Tooltip("A body that is down starts to get up when its poise is back at this.")]
        [Range(0f, 1f)] public float GetUpPoise = 0.65f;
        [Tooltip("Blunt damage in one blow from which on the body is also pushed. 0: never.")]
        public float PushMinBlunt = 9f;
        [Tooltip("m/s given to the bone that was hit, per point of blunt damage.")]
        public float PushSpeedPerBlunt = 0.12f;
        [Tooltip("m/s. The push is never faster than this.")]
        public float MaxPushSpeed = 3f;
        [Tooltip("m/s the whole body is shoved, per point of blunt damage, from PushMinBlunt on.")]
        public float ShovePerBlunt = 0.06f;
        [Tooltip("m/s. No blow shoves the whole body faster than this, through a guard or not.")]
        public float MaxShoveSpeed = 2.5f;
        [Tooltip("Seconds in which a shoved body cannot put its feet against it, per m/s of the shove.")]
        public float ShoveSecondsPerSpeed = 0.2f;

        public PoiseTuning Clone() => (PoiseTuning)MemberwiseClone();

        /// <summary>Share of the remaining poise that a blow takes.</summary>
        public float LossShare(float blunt, float penetrating) =>
            Mathf.Clamp(blunt * LossPerBlunt + penetrating * LossPerPenetrating, 0f, MaxLossShare);

        /// <summary>
        /// The body strength that goes with this poise: its muscles follow the square root, so a
        /// body that has lost half its poise still stands, and one near the floor barely.
        /// </summary>
        public static float StrengthFor(float poise) => poise >= 1f ? 1f : Mathf.Sqrt(Mathf.Clamp01(poise));
    }

    /// <summary>Blows on a weapon: what they cost the one who blocks and the one who struck.</summary>
    [System.Serializable]
    public class GuardTuning
    {
        [Tooltip("Guard stability (0..1) a blocked blow takes per m/s of impact.")]
        public float DrainPerImpact = 0.035f;
        [Tooltip("Guard stability that comes back per second.")]
        public float RegenPerSecond = 0.08f;
        [Tooltip("At this stability or less the guard is broken: no blocking until it is back at RestoredAt.")]
        [Range(0f, 1f)] public float BrokenAt = 0.05f;
        [Range(0f, 1f)] public float RestoredAt = 0.5f;
        [Tooltip("The sword arm's drives at no stability at all (1 = as strong as ever).")]
        [Range(0f, 1f)] public float WeakestDrive = 0.3f;
        [Tooltip("Seconds the attacker is thrown back by any blow on a weapon ...")]
        public float ReboundSeconds = 0.2f;
        [Tooltip("... and this much more per m/s of impact.")]
        public float ReboundSecondsPerImpact = 0.015f;

        public GuardTuning Clone() => (GuardTuning)MemberwiseClone();
    }

    /// <summary>
    /// The shield and the arm it is on. Poses are in the shield arm's aim frame: origin at the left
    /// shoulder, +Z ahead, +X right. It hangs low at the side and comes up to parry, as a weapon
    /// does: what it stops is decided by the parry's rules, not by its being carried.
    /// </summary>
    [System.Serializable]
    public class ShieldTuning
    {
        [Tooltip("Metres: along the forearm, across it, thickness.")]
        public Vector3 Size = new Vector3(0.44f, 0.54f, 0.04f);
        [Tooltip("Where its middle is, from the elbow towards the hand.")]
        public float AlongForearm = 0.17f;
        [Tooltip("Kilograms on the forearm.")]
        public float Mass = 2.5f;

        [Header("What carrying it costs")]
        [Tooltip("Times how fast the body turns, always.")]
        public float TurnFactor = 0.8f;
        [Tooltip("Times how fast the weapon swings.")]
        public float SwingFactor = 0.97f;

        [Header("Blocking")]
        [Tooltip("Times what a blow takes from the guard when it lands on the shield instead of a weapon.")]
        public float DrainFactor = 0.45f;

        [Header("Poses of the hand")]
        public Vector3 RestHand = new Vector3(-0.04f, -0.52f, 0.12f);
        [Tooltip("Against a blow from the left (an opponent's forehand), from the right, a thrust, from above.")]
        public Vector3 LeftHand = new Vector3(0.1f, 0.06f, 0.26f);
        public Vector3 RightHand = new Vector3(0.36f, -0.1f, 0.3f);
        public Vector3 ThrustHand = new Vector3(0.22f, -0.1f, 0.28f);
        public Vector3 HighHand = new Vector3(0.24f, 0.18f, 0.28f);
        [Tooltip("Where the elbow goes.")]
        public Vector3 ElbowPole = new Vector3(-0.8f, -0.7f, 0.2f);
        [Tooltip("m/s at which the hand goes from one pose to another.")]
        public float HandSpeed = 8f;

        [Header("Drives (as the sword arm's)")]
        public float ShoulderSpring = 1000f;
        public float ShoulderDamper = 45f;
        public float ElbowSpring = 700f;
        public float ElbowDamper = 30f;

        public ShieldTuning Clone() => (ShieldTuning)MemberwiseClone();
    }

    /// <summary>
    /// Committed swings and the automatic parry. Poses are in the sword arm's aim frame (origin
    /// at the right shoulder, +Z ahead, +X right); cuts are drawn in its aim square (see
    /// SwordArmController.AttackPose: x -1 left .. 1 right, y -1 down .. 1 up).
    /// </summary>
    [System.Serializable]
    public class SwingTuning
    {
        [Header("Length of a swing, from the press to the end of the follow-through (seconds)")]
        public float CutSeconds = 0.8f;
        public float ThrustSeconds = 0.7f;
        public float HeavySeconds = 1.1f;

        [Header("Progress 0..1")]
        [Tooltip("The blade is live from here (a cut / a thrust / a heavy swing) to FollowThroughFrom.")]
        [Range(0f, 1f)] public float ActiveFrom = 0.3f;
        [Range(0f, 1f)] public float ThrustActiveFrom = 0.4f;
        [Range(0f, 1f)] public float HeavyActiveFrom = 0.5f;
        [Tooltip("The mouse steers the swing up to here.")]
        [Range(0f, 1f)] public float SteerUntil = 0.4f;
        [Tooltip("Letting go before this calls the swing off.")]
        [Range(0f, 1f)] public float FeintUntil = 0.7f;
        [Tooltip("From here the arm goes back to guard by itself, harmless.")]
        [Range(0f, 1f)] public float FollowThroughFrom = 0.8f;

        [Header("Choosing and steering")]
        [Tooltip("Degrees. With the cursor further than this to the right of where the body points, a press makes a backhand; otherwise a forehand.")]
        public float SideAngle = 20f;
        [Tooltip("Degrees to either side of where the body points that the mouse can carry a swing.")]
        public float SteerArc = 50f;
        [Tooltip("Seconds between the two presses of a double-click.")]
        public float DoubleClickSeconds = 0.3f;
        public float HeavyMultiplier = 1.5f;
        [Tooltip("A thrust is slower than a cut; this makes up for it.")]
        public float ThrustMultiplier = 2.2f;

        [Header("Pauses (seconds; PerRecovery is multiplied by the weapon's RecoveryFactor)")]
        public float CooldownSeconds = 0.3f;
        public float CooldownPerRecovery = 0.3f;
        [Tooltip("After a feint, times 1 (called off at once) to 3 (at FeintUntil).")]
        public float FeintLockSeconds = 0.1f;
        public float FeintLockPerRecovery = 0.1f;
        [Tooltip("After taking another weapon or shield in hand.")]
        public float SwapLockSeconds = 0.8f;

        [Header("Turning (degrees per second)")]
        public float IdleTurnRate = 200f;
        public float AttackTurnRate = 160f;
        [Tooltip("Share of AttackTurnRate lost over a whole swing.")]
        [Range(0f, 1f)] public float AttackTurnFade = 0.25f;

        [Header("Poses of the swings")]
        public Vector2 ForehandStart = new Vector2(1f, 0.45f);
        public Vector2 ForehandEnd = new Vector2(-1f, -0.25f);
        public Vector2 BackhandStart = new Vector2(-1f, 0.4f);
        public Vector2 BackhandEnd = new Vector2(1f, -0.1f);
        public Vector2 HeavyStart = new Vector2(0.2f, 1f);
        public Vector2 HeavyEnd = new Vector2(0f, -0.8f);
        [Tooltip("A cut's wind-up first draws the sword off whatever it rests on: metres the hand goes back. (Raising the " +
                 "point as well frees more blades, but then whoever of two equals was built second wins 3 fights of 5.)")]
        public float DrawBack = 0.25f;
        [Tooltip("When in the wind-up it is furthest back: 1 half way through, less is earlier.")]
        [Range(0.2f, 1f)] public float DrawBackEarly = 0.5f;
        public Vector3 ThrustBackHand = new Vector3(0.05f, -0.15f, 0.05f);
        public Vector3 ThrustOutHand = new Vector3(-0.1f, 0f, 0.58f);
        [Tooltip("Share of the live part in which the arm is asked to be fully out: less is a sharper thrust.")]
        [Range(0.05f, 1f)] public float ThrustExtension = 0.3f;
        public Vector3 ThrustBlade = new Vector3(-0.15f, 0.12f, 1f);

        [Header("Automatic parry (Attack not held)")]
        [Tooltip("Seconds after the end of one's own attack before one parries again.")]
        public float ParryAfterOwnAttack = 0.4f;
        [Tooltip("The opponent's progress between which its swing is answered.")]
        [Range(0f, 1f)] public float ParryFrom = 0.3f;
        [Range(0f, 1f)] public float ParryUntil = 0.9f;
        [Tooltip("Metres between the two bodies within which a swing is answered.")]
        public float ParryRange = 2.2f;
        [Tooltip("Degrees. An opponent whose swing is aimed further away from the parrying body than this is attacking somebody else.")]
        public float ParryAimedAtMe = 60f;
        [Tooltip("Seconds the parry is held after the danger is over.")]
        public float ParryHoldSeconds = 0.2f;
        [Tooltip("Seconds the arm takes into the parry.")]
        public float ParryBlendSeconds = 0.12f;
        [Tooltip("Against a blow from the left (an opponent's forehand), from the right, and from above.")]
        public Vector3 ParryLeftHand = new Vector3(-0.45f, -0.3f, 0.3f);
        public Vector3 ParryLeftBlade = new Vector3(-0.28f, 0.92f, 0.35f);
        public Vector3 ParryRightHand = new Vector3(0.08f, -0.25f, 0.4f);
        public Vector3 ParryRightBlade = new Vector3(0.2f, 0.95f, 0.25f);
        [Tooltip("Against a thrust: low across the body, the point sweeping out to the left. The thrust comes in at chest height, " +
                 "to the left of the middle; a blade that rises on its way over there passes above it.")]
        public Vector3 ParryThrustHand = new Vector3(-0.32f, -0.42f, 0.3f);
        public Vector3 ParryThrustBlade = new Vector3(-0.9f, 0.33f, 0.2f);
        public Vector3 ParryHighHand = new Vector3(0.1f, 0.15f, 0.4f);
        public Vector3 ParryHighBlade = new Vector3(-0.95f, 0.25f, 0.2f);

        public SwingTuning Clone() => (SwingTuning)MemberwiseClone();
    }
}
