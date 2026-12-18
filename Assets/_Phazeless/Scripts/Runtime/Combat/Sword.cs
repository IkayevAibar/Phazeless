using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// A physical sword: one Rigidbody held at the wielder's wrist by a ConfigurableJoint whose
    /// slerp drive plays the role of the wrist. Built by <see cref="SwordBuilder"/>.
    ///
    /// Local axes: the grip is at the origin, the blade runs along +Z, the edges face +Y and -Y,
    /// the flats face +X and -X.
    ///
    /// Hits: when the blade collider touches a bone of another character (one its wielder's side
    /// may hurt, see <see cref="Factions.CanDamage"/>), the blade's velocity
    /// relative to that bone at the contact point decides the damage. Both velocities are taken
    /// from before the physics step, because by the time Unity calls OnCollision* the solver has
    /// already slowed the blade and pushed the bone. The push itself is the collision; nothing
    /// here adds force.
    ///
    /// Rebound: a live blade that strikes another character's sword at the speed of a blow is
    /// stopped by a weapon, not a body: it deals nothing for ReboundMinSeconds..ReboundMaxSeconds
    /// (more for a faster blow) and SwordArmController holds the arm weak meanwhile.
    ///
    /// All that is <see cref="CombatMode.FreeAim"/>. In <see cref="CombatMode.Committed"/> the
    /// contacts are found the same way, but <see cref="SplitDamageFor"/> makes the damage (speed
    /// with a cap and a soft entry, the place along the blade, a blunt and a penetrating part;
    /// numbers in <see cref="DamageRules"/> and <see cref="Stats"/>), and a blow on a sword also
    /// costs its holder guard stability (SwordArmController.AbsorbBlow). A shield counts as a weapon there.
    ///
    /// In that mode it may also be a mace (<see cref="Loadout"/>, built by <see cref="Weapons"/>) or
    /// any other weapon: the same component with other <see cref="Stats"/>, another shape and perhaps a <see cref="Head"/>.
    /// </summary>
    [DisallowMultipleComponent]
    public class Sword : MonoBehaviour
    {
        [Header("Damage")]
        [Tooltip("Relative blade speed (m/s) below which a contact is just a touch.")]
        public float MinHitSpeed = 3f;
        [Tooltip("Relative blade speed (m/s) at which MaxDamage is reached.")]
        public float FullDamageSpeed = 15f;
        [Tooltip("Base damage of a hit right at MinHitSpeed.")]
        public float MinDamage = 4f;
        [Tooltip("Base damage at FullDamageSpeed and above (before Health's per-bone multipliers).")]
        public float MaxDamage = 40f;
        [Tooltip("Damage factor for a hit that lands with the flat of the blade (1 = flat hits like the edge).")]
        [Range(0f, 1f)] public float FlatDamageFactor = 0.5f;
        [Tooltip("Seconds during which the same character cannot be damaged again by this sword. Not in the Committed mode: there one swing hurts a character once, however long it lasts.")]
        public float HitCooldown = 0.4f;
        [Tooltip("Collision impulse (N*s) below which a contact is a graze or a speculative contact that never " +
                 "became a touch. For scale: this sword moving at MinHitSpeed carries about 3.6 N*s.")]
        public float MinHitImpulse = 0.3f;
        [Tooltip("Off: contacts never call Health.ApplyHit (co-op: only the host turns contacts into damage).")]
        public bool AppliesDamage = true;

        [Header("Rebound")]
        [Tooltip("Seconds the blade stays harmless, and the wielder's sword arm weak, after a live blow lands on another " +
                 "character's sword instead of a body, for a blow right at MinHitSpeed.")]
        public float ReboundMinSeconds = 0.2f;
        [Tooltip("Same, for a blow at FullDamageSpeed and above. 0 turns the rebound off: " +
                 "a blow on a sword then costs the attacker nothing, as before the rebound existed. FreeAim mode only, as is the one above: GuardTuning has the Committed mode's.")]
        public float ReboundMaxSeconds = 0.5f;

        [Header("Committed combat")]
        [Tooltip("Taken from CombatSettings when the sword is built.")]
        public CombatMode Mode;
        [Tooltip("This weapon's numbers. Its own copy.")]
        public WeaponStats Stats;
        public DamageTuning DamageRules;
        public GuardTuning GuardRules;

        [Header("Built by SwordBuilder")]
        public Rigidbody Body;
        /// <summary>Which weapon this is; null for one not built from <see cref="Weapons"/>.</summary>
        [System.NonSerialized] public WeaponSpec Spec;
        [Tooltip("Only contacts on this collider can deal damage (not the crossguard).")]
        public Collider Blade;
        [Tooltip("A mace's head; it strikes as well. Null for a sword.")]
        public Collider Head;
        public ConfigurableJoint Wrist;
        public ActiveRagdoll Wielder;
        [Tooltip("Distance from the grip to the tip along local +Z.")]
        public float Length = 0.97f;
        [Tooltip("Distance from the grip to where the blade begins (the guard) along local +Z.")]
        public float BladeStart = 0.12f;
        /// <summary>The arm that swings it (set by SwordArmController); null for a sword without one.</summary>
        public SwordArmController Arm { get; set; }
        /// <summary>Committed mode: what the swing under way multiplies damage by, and what kind it is. Set by the arm.</summary>
        public float StrikeMultiplier { get; set; } = 1f;
        public SwingKind StrikeKind { get; set; }
        public bool StrikeIsThrust => StrikeKind == SwingKind.Thrust;

        /// <summary>
        /// Set every step by SwordArmController: false while the wielder is limp or dead, and outside
        /// a deliberate attack, so a flopping or repositioning sword does not hurt anyone.
        /// False until something turns it on (a sword without a running controller is harmless).
        /// </summary>
        public bool CanDamage { get; set; }

        /// <summary>
        /// Seconds of rebound left: while above 0 this blade deals no damage, whatever CanDamage
        /// says, and SwordArmController holds the arm weak. Set by a live blow on another
        /// character's sword (see the Rebound header); counts down every physics step.
        /// </summary>
        public float ReboundTimeLeft { get; private set; }
        public bool IsRebounding => ReboundTimeLeft > 0f;

        /// <summary>Raised when a blow on a sword starts a rebound: (the other sword, relative speed in m/s, seconds).</summary>
        public event System.Action<Sword, float, float> Rebounded;

        /// <summary>Raised after Health accepted a hit: (hit, target, final damage after multipliers).</summary>
        public event System.Action<HitInfo, Health, float> Hit;
        /// <summary>This blade was stopped by a weapon or a shield: where and how, for whoever shows it. Changes nothing.</summary>
        public event System.Action<ClashInfo> Clashed;
        /// <summary>On a copy of another peer's sword: raise <see cref="Clashed"/> for a clash of the real one.</summary>
        public void NotifyReplicaClash(in ClashInfo clash) => Clashed?.Invoke(clash);

        /// <summary>Metres from the grip to the middle of the stretch that does most: a mace's head, the far half of a blade.</summary>
        public float BestAt => Mathf.Lerp(BladeStart, Length, Stats.HeadStart > 0f ? 0.5f * (Stats.HeadStart + 1f) : 0.5f * (Stats.SweetStart + Stats.SweetEnd));

        public Vector3 TipPosition => transform.TransformPoint(0f, 0f, Length);
        public Vector3 TipVelocity => Body.GetPointVelocity(TipPosition);

        readonly Dictionary<Health, float> _lastHitTime = new Dictionary<Health, float>();
        readonly Dictionary<Health, int> _lastHitSwing = new Dictionary<Health, int>(); // Committed mode: CommittedSwing.Count
        readonly List<Health> _expired = new List<Health>();
        Quaternion _startLocalRotation = Quaternion.identity;
        Health _wielderHealth;
        Vector3 _stepVelocity, _stepAngularVelocity, _stepCenterOfMass;
        Vector3 _stepPosition;
        Quaternion _stepRotation = Quaternion.identity;

        // Committed mode: what the blade met in the physics step under way. Unity reports every pair of
        // colliders on its own and in an order of its own; what the blow was is decided once, when all
        // of them are in (DecideStep).
        struct Blow
        {
            public Health Target;
            public HitInfo Hit;
        }
        readonly List<Blow> _blows = new List<Blow>();
        Sword _clash;
        float _clashSpeed;
        bool _clashOnShield;
        Vector3 _clashPoint, _meetingPoint; // (only to be shown: ClashInfo)
        static readonly WaitForFixedUpdate s_afterTheStep = new WaitForFixedUpdate();

        void Awake()
        {
            var settings = CombatSettings.Active;
            Mode = CombatSettings.CurrentMode;
            Stats = settings.Sword.Clone();
            DamageRules = settings.Damage.Clone();
            GuardRules = settings.Guard.Clone();
        }

        void OnEnable()
        {
            _blows.Clear();
            _clash = null;
            StartCoroutine(AfterEveryStep());
        }

        // WaitForFixedUpdate goes on after the step's collision callbacks, before the next step.
        System.Collections.IEnumerator AfterEveryStep()
        {
            while (true)
            {
                yield return s_afterTheStep;
                if (_clash != null || _blows.Count > 0) DecideStep();
            }
        }

        /// <summary>
        /// Committed mode: a blade that met a weapon in this step was stopped by it, whatever else
        /// it touched; otherwise every character it met takes the contact that does the most.
        /// </summary>
        void DecideStep()
        {
            var clash = _clash;
            _clash = null;
            if (clash != null && StartRebound(clash, _clashSpeed, _clashOnShield, _clashPoint))
            {
                _blows.Clear();
                return;
            }
            for (int i = 0; i < _blows.Count; i++) {
                var blow = _blows[i];
                if (blow.Target != null) Land(in blow.Hit, blow.Target);
            }
            _blows.Clear();
        }

        void Collect(Health target, in HitInfo hit)
        {
            for (int i = 0; i < _blows.Count; i++)
            {
                if (_blows[i].Target != target) continue;
                if (hit.Damage > _blows[i].Hit.Damage) _blows[i] = new Blow { Target = target, Hit = hit };
                return;
            }
            _blows.Add(new Blow { Target = target, Hit = hit });
        }

        /// <summary>Called once by the builder after the joint exists.</summary>
        public void Bind(ActiveRagdoll wielder, Rigidbody body, Collider blade, ConfigurableJoint wrist, float length)
        {
            Wielder = wielder;
            Body = body;
            Blade = blade;
            Wrist = wrist;
            Length = length;
            // Same convention as BodyPart: rotation relative to the connected (parent) body when the joint was made.
            _startLocalRotation = Quaternion.Inverse(wrist.connectedBody.rotation) * body.rotation;
            SnapshotVelocity();
        }

        /// <summary>Desired rotation of the sword relative to the forearm it is held by.</summary>
        public void SetWristTarget(Quaternion localRotation)
        {
            if (Wrist == null) return;
            Wrist.targetRotation = Quaternion.Inverse(localRotation) * _startLocalRotation;
        }

        /// <summary>Wrist drive. Scale both by the wielder's Strength so a limp body has a limp wrist.</summary>
        public void SetWristDrive(float spring, float damper)
        {
            if (Wrist == null) return;
            var drive = Wrist.slerpDrive;
            drive.positionSpring = spring;
            drive.positionDamper = damper;
            drive.maximumForce = float.MaxValue;
            Wrist.slerpDrive = drive;
        }

        /// <summary>Velocity of a world point on the sword before the current physics step was solved.</summary>
        public Vector3 PointVelocityBeforeStep(Vector3 worldPoint) =>
            _stepVelocity + Vector3.Cross(_stepAngularVelocity, worldPoint - _stepCenterOfMass);

        void FixedUpdate()
        {
            SnapshotVelocity();
            if (ReboundTimeLeft > 0f) ReboundTimeLeft = Mathf.Max(0f, ReboundTimeLeft - Time.fixedDeltaTime);
        }

        /// <summary>Seconds of rebound for a blow on a sword at this relative speed (0: the rebound is off).</summary>
        public float ReboundSecondsFor(float speed)
        {
            if (Mode == CombatMode.Committed)
                return (GuardRules.ReboundSeconds + GuardRules.ReboundSecondsPerImpact * DamageRules.Impact(speed)) * Stats.ReboundFactor;
            if (ReboundMaxSeconds <= 0f) return 0f;
            return Mathf.Lerp(Mathf.Clamp(ReboundMinSeconds, 0f, ReboundMaxSeconds), ReboundMaxSeconds, Mathf.InverseLerp(MinHitSpeed, FullDamageSpeed, speed));
        }

        void OnDestroy()
        {
            // Give the wielder its weight and bone collisions back (Body may already be destroyed).
            if (Wielder != null) Wielder.UnregisterAttachment(Body);
        }

        void SnapshotVelocity()
        {
            if (Body == null) return;
            _stepVelocity = Body.linearVelocity;
            _stepAngularVelocity = Body.angularVelocity;
            _stepCenterOfMass = Body.worldCenterOfMass;
            _stepPosition = Body.position;
            _stepRotation = Body.rotation;
        }

        /// <summary>The side of whoever holds the sword; a wielder without Health is on none.</summary>
        public Faction WielderFaction
        {
            get
            {
                // Looked up when first needed: the Health may be added after the sword is built.
                if (_wielderHealth == null && Wielder != null) _wielderHealth = Wielder.GetComponent<Health>();
                return _wielderHealth != null ? _wielderHealth.Faction : Faction.Neutral;
            }
        }

        void OnCollisionEnter(Collision collision) => HandleCollision(collision);

        // Stay as well as Enter: with speculative contacts Enter can fire a step before the blade
        // really arrives (zero impulse); the step in which it arrives then only raises Stay.
        void OnCollisionStay(Collision collision) => HandleCollision(collision);

        void HandleCollision(Collision collision)
        {
            if (!CanDamage || !AppliesDamage || Body == null || IsRebounding) return;
            // Not the contact separation: a speculative contact reports the gap from before the step
            // even when the blade closes it within the step. The impulse says whether it really landed.
            if (collision.impulse.sqrMagnitude < MinHitImpulse * MinHitImpulse) return;
            bool committed = Mode == CombatMode.Committed;
            if (MeetsASword(collision, out var sword, out float clashSpeed, out bool onShield))
            {
                if (!committed)
                {
                    if (StartRebound(sword, clashSpeed, onShield, _meetingPoint)) return;
                }
                else if (_clash == null || clashSpeed > _clashSpeed)
                {
                    _clash = sword;
                    _clashSpeed = clashSpeed;
                    _clashOnShield = onShield;
                    _clashPoint = _meetingPoint;
                    return;
                }
            }
            float best = 0f; // committed: the damage of the contact chosen so far
            DamageSplit parts = default; // in points of damage, not shares

            Health target = null;
            BodyPart targetPart = null;
            Vector3 point = default, relative = default;
            float speed = 0f;

            int count = collision.contactCount;
            for (int i = 0; i < count; i++)
            {
                var contact = collision.GetContact(i);
                var mine = contact.thisCollider;
                var theirs = contact.otherCollider;
                if (mine == null || theirs == null) continue;
                if (mine.attachedRigidbody != Body) { var t = mine; mine = theirs; theirs = t; }
                if (!Strikes(mine)) continue;
                if (!Health.TryFind(theirs, out var health, out var part)) continue;
                if (Wielder != null && health.gameObject == Wielder.gameObject) continue;
                // Not its own side either, where the side says so (skeletons do not cut each other down).
                if (!Factions.CanDamage(WielderFaction, health.Faction)) continue;

                var v = PointVelocityBeforeStep(contact.point) - part.PointVelocityBeforeStep(contact.point);
                float s = v.magnitude;
                if (committed)
                {
                    // Not the fastest contact: the one that does most, which depends on where on the blade it is.
                    float d = SplitDamageFor(v, contact.point, out var split);
                    if (d <= best) continue;
                    best = d;
                    parts = split;
                }
                else if (s <= speed) continue;
                speed = s;
                relative = v;
                point = contact.point;
                target = health;
                targetPart = part;
            }

            if (target == null || target.IsDead) return;
            if (committed ? best < DamageRules.MinCountedDamage : speed < MinHitSpeed) return;
            if (AlreadyHit(target)) return;

            var hit = new HitInfo
            {
                Part = targetPart.Id,
                Point = point,
                Velocity = relative,
                Damage = committed ? best : DamageFor(relative),
                Blunt = parts.Blunt,
                Cutting = parts.Cutting,
                Piercing = parts.Piercing,
                Attacker = Wielder != null ? Wielder.gameObject : null,
            };
            if (committed) Collect(target, in hit);
            else Land(in hit, target);
        }

        /// <summary>This blow would be the second where there may be only one: in the same swing, or (FreeAim, or a blade without an arm) within HitCooldown.</summary>
        bool AlreadyHit(Health target)
        {
            if (Mode == CombatMode.Committed && Arm != null && Arm.Swing != null)
                return _lastHitSwing.TryGetValue(target, out int swing) && swing == Arm.Swing.Count;
            return _lastHitTime.TryGetValue(target, out float last) && Time.time - last < HitCooldown;
        }

        /// <summary>Changes a blow before it lands (<see cref="Shape"/>).</summary>
        public delegate void BlowShaper(Health target, ref HitInfo hit);
        /// <summary>
        /// A run's cards of the wielder (PlayerMoves.Perks): may change a blow just before it lands (a
        /// critical blow, a smite) and mark it so (<see cref="HitInfo.Mark"/>). Null: none.
        /// </summary>
        [System.NonSerialized] public BlowShaper Shape;

        void Land(in HitInfo hit, Health target)
        {
            var blow = hit;
            Shape?.Invoke(target, ref blow);
            float final = target.ApplyHit(in blow);
            if (final <= 0f) return;

            if (_lastHitTime.Count > 32) PruneCooldowns();
            _lastHitTime[target] = Time.time;
            if (Arm != null && Arm.Swing != null) _lastHitSwing[target] = Arm.Swing.Count;
            Hit?.Invoke(blow, target, final);
        }

        /// <summary>
        /// A live blow of this blade on another character's sword (any of its colliders: blade or
        /// crossguard), as fast as a blow that would hurt (MinHitSpeed, relative to the other sword):
        /// the blade is stopped by a weapon instead of a body.
        /// Not for walls, floor, crates or bodies (no Sword there), not for this wielder's own
        /// sword, not for the sword of a side this wielder may not hurt (skeletons do not parry
        /// each other) and not for the sword of a limp or dead wielder, which is lying about, not
        /// held in the way. Two swords merely resting against each other are too slow.
        /// A shield is met in the same way; <paramref name="other"/> is then its holder's weapon.
        /// </summary>
        bool MeetsASword(Collision collision, out Sword other, out float speed, out bool onShield)
        {
            other = null;
            speed = 0f;
            onShield = false;
            if (Mode != CombatMode.Committed && ReboundMaxSeconds <= 0f) return false; // the FreeAim mode's switch
            var otherBody = collision.rigidbody;
            if (otherBody == null || otherBody == Body) return false;
            other = otherBody.GetComponent<Sword>();
            BodyPart bone = null;
            if (other == null)
            {
                // Perhaps a shield: it is part of its holder's forearm.
                var shield = ShieldIn(collision);
                if (shield == null || shield.Arm == null) return false;
                other = shield.Arm.Sword;
                bone = otherBody.GetComponent<BodyPart>();
                onShield = true;
            }
            if (other == null || other == this) return false;
            var holder = other.Wielder;
            if (holder != null && Wielder != null && holder.gameObject == Wielder.gameObject) return false;
            if (holder != null && holder.IsLimp) return false;
            var holderHealth = holder != null ? holder.GetComponent<Health>() : null;
            if (holderHealth != null && holderHealth.IsDead) return false;
            if (!Factions.CanDamage(WielderFaction, other.WielderFaction)) return false;

            int count = collision.contactCount;
            for (int i = 0; i < count; i++)
            {
                var contact = collision.GetContact(i);
                var mine = contact.thisCollider;
                var theirs = contact.otherCollider;
                if (mine == null || theirs == null) continue;
                if (mine.attachedRigidbody != Body) { var t = mine; mine = theirs; theirs = t; }
                if (!Strikes(mine) || theirs.attachedRigidbody != otherBody) continue;
                if (onShield && Shield.Of(theirs) == null) continue; // the arm behind it
                var theirVelocity = onShield ? bone.PointVelocityBeforeStep(contact.point) : other.PointVelocityBeforeStep(contact.point);
                float s = (PointVelocityBeforeStep(contact.point) - theirVelocity).magnitude;
                if (s <= speed) continue;
                speed = s;
                _meetingPoint = contact.point;
            }
            return speed >= MinHitSpeed;
        }

        bool Strikes(Collider mine) => mine == Blade || (Head != null && mine == Head);

        static Shield ShieldIn(Collision collision)
        {
            int count = collision.contactCount;
            for (int i = 0; i < count; i++)
            {
                var contact = collision.GetContact(i);
                var shield = Shield.Of(contact.otherCollider);
                if (shield == null) shield = Shield.Of(contact.thisCollider);
                if (shield != null) return shield;
            }
            return null;
        }

        /// <summary>Throws this blade back from another sword or a shield. False if the rebound is off.</summary>
        bool StartRebound(Sword other, float speed, bool onShield, Vector3 point)
        {
            float seconds = ReboundSecondsFor(speed);
            if (seconds <= 0f) return false;
            ReboundTimeLeft = Mathf.Max(ReboundTimeLeft, seconds);
            bool guardHeld = other.Arm != null && !other.Arm.GuardBroken;
            if (Mode == CombatMode.Committed && other.Arm != null)
            {
                float impact = DamageRules.Impact(speed) * StrikeMultiplier;
                float breaks = Arm != null ? Arm.GuardBreakBonus * StanceTuning.GuardBreak(Arm.Stance) : 1f; // a run's upgrade, the stance of the one who struck
                other.Arm.AbsorbBlow(impact * Stats.GuardDamage * breaks, onShield);
                var behind = other.Wielder != null ? other.Wielder.GetComponent<Health>() : null;
                if (behind != null)
                    behind.TakeThroughGuard(behind.DrivenTowards(Wielder != null ? Wielder.gameObject : null, _stepVelocity) * (impact * Stats.GuardShove), impact * Stats.GuardShake * breaks);
            }
            Rebounded?.Invoke(other, speed, seconds);
            Clashed?.Invoke(new ClashInfo
            {
                Point = point, Speed = speed, OnShield = onShield, BrokeGuard = guardHeld && other.Arm.GuardBroken,
                Bare = IsBare(this) || (!onShield && IsBare(other)),
                Wood = IsWoodAt(this, point) || (!onShield && IsWoodAt(other, point)),
                Against = other.Wielder != null ? other.Wielder.GetComponent<Health>() : null,
            });
            return true;
        }

        static bool IsWoodAt(Sword s, Vector3 point) => s.Spec != null && s.ContactInSword(point).z < s.Spec.WoodTo;
        static bool IsBare(Sword s) => s.Spec != null && s.Spec.Nothing;

        /// <summary>Forget targets whose cooldown is over or that were destroyed; running cooldowns stay.</summary>
        void PruneCooldowns()
        {
            _expired.Clear();
            foreach (var pair in _lastHitTime)
                if (pair.Key == null || Time.time - pair.Value >= HitCooldown) _expired.Add(pair.Key);
            foreach (var h in _expired)
            {
                _lastHitTime.Remove(h);
                if (h == null || Arm == null || !Arm.IsSwinging) _lastHitSwing.Remove(h);
            }
            _expired.Clear();
        }

        /// <summary>
        /// Base damage for a blade moving at <paramref name="relativeVelocity"/> (world space, m/s)
        /// relative to what it hits: linear in speed between MinHitSpeed and FullDamageSpeed, reduced
        /// by the share of the motion that is flat-first. Edge-first cuts and thrusts count fully.
        /// </summary>
        public float DamageFor(Vector3 relativeVelocity)
        {
            float speed = relativeVelocity.magnitude;
            if (speed < MinHitSpeed) return 0f;
            float damage = Mathf.Lerp(MinDamage, MaxDamage, Mathf.InverseLerp(MinHitSpeed, FullDamageSpeed, speed));
            float flat = Vector3.Dot(relativeVelocity, transform.right) / speed; // local X = flat normal
            return damage * Mathf.Lerp(1f, FlatDamageFactor, flat * flat);
        }

        /// <summary>
        /// A contact point in the sword's own frame. Contacts are found with the bodies where they
        /// were before the step; a blade at cutting speed is 20 cm further on when they are reported.
        /// </summary>
        public Vector3 ContactInSword(Vector3 worldPoint) => Quaternion.Inverse(_stepRotation) * (worldPoint - _stepPosition);

        /// <summary>0 at the guard, 1 at the tip: where along the blade a contact of this step lies.</summary>
        public float BladeFraction(Vector3 worldPoint) => Mathf.InverseLerp(BladeStart, Length, ContactInSword(worldPoint).z);

        /// <summary>
        /// Committed mode: base damage (all parts together) of the blade at
        /// <paramref name="point"/> meeting something at <paramref name="relativeVelocity"/>, and
        /// its <paramref name="parts"/> in points of damage. Landing flat costs what cuts and pierces only.
        /// </summary>
        public float SplitDamageFor(Vector3 relativeVelocity, Vector3 point, out DamageSplit parts)
        {
            parts = default;
            float speed = relativeVelocity.magnitude;
            if (speed < 1e-3f) return 0f;
            float whole = DamageRules.Impact(speed) * DamageRules.DamagePerSpeed * StrikeMultiplier * Stats.DamageFactor
                          * Stats.PositionFactor(BladeFraction(point), StrikeIsThrust, DamageRules.TipLoss);
            var split = Stats.SplitFor(StrikeKind);
            float flat = Stats.HasEdge ? Vector3.Dot(relativeVelocity, _stepRotation * Vector3.right) / speed : 0f; // local X = flat normal
            float edge = whole * Mathf.Lerp(1f, DamageRules.FlatPenetration, flat * flat);
            parts = new DamageSplit(whole * split.Blunt, edge * split.Cutting, edge * split.Piercing);
            return parts.Blunt + parts.Cutting + parts.Piercing;
        }

        /// <summary>The same with what cuts and what pierces together.</summary>
        public float SplitDamageFor(Vector3 relativeVelocity, Vector3 point, out float blunt, out float penetrating)
        {
            float all = SplitDamageFor(relativeVelocity, point, out var parts);
            blunt = parts.Blunt;
            penetrating = parts.Cutting + parts.Piercing;
            return all;
        }
    }
}
