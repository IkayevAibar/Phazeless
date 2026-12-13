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
        [Tooltip("Seconds during which the same character cannot be damaged again by this sword.")]
        public float HitCooldown = 0.4f;
        [Tooltip("Collision impulse (N*s) below which a contact is a graze or a speculative contact that never " +
                 "became a touch. For scale: this sword moving at MinHitSpeed carries about 3.6 N*s.")]
        public float MinHitImpulse = 0.3f;
        [Tooltip("Off: contacts never call Health.ApplyHit (co-op: only the host turns contacts into damage).")]
        public bool AppliesDamage = true;

        [Header("Built by SwordBuilder")]
        public Rigidbody Body;
        [Tooltip("Only contacts on this collider can deal damage (not the crossguard).")]
        public Collider Blade;
        public ConfigurableJoint Wrist;
        public ActiveRagdoll Wielder;
        [Tooltip("Distance from the grip to the tip along local +Z.")]
        public float Length = 0.97f;

        /// <summary>
        /// Set every step by SwordArmController: false while the wielder is limp or dead, and outside
        /// a deliberate attack, so a flopping or repositioning sword does not hurt anyone.
        /// False until something turns it on (a sword without a running controller is harmless).
        /// </summary>
        public bool CanDamage { get; set; }

        /// <summary>Raised after Health accepted a hit: (hit, target, final damage after multipliers).</summary>
        public event System.Action<HitInfo, Health, float> Hit;

        public Vector3 TipPosition => transform.TransformPoint(0f, 0f, Length);
        public Vector3 TipVelocity => Body.GetPointVelocity(TipPosition);

        readonly Dictionary<Health, float> _lastHitTime = new Dictionary<Health, float>();
        readonly List<Health> _expired = new List<Health>();
        Quaternion _startLocalRotation = Quaternion.identity;
        Health _wielderHealth;
        Vector3 _stepVelocity, _stepAngularVelocity, _stepCenterOfMass;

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

        void FixedUpdate() => SnapshotVelocity();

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
        }

        /// <summary>The side of whoever holds the sword; a wielder without Health is on none.</summary>
        Faction WielderFaction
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
            if (!CanDamage || !AppliesDamage || Body == null) return;
            // Not the contact separation: a speculative contact reports the gap from before the step
            // even when the blade closes it within the step. The impulse says whether it really landed.
            if (collision.impulse.sqrMagnitude < MinHitImpulse * MinHitImpulse) return;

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
                if (mine != Blade) continue;
                if (!Health.TryFind(theirs, out var health, out var part)) continue;
                if (Wielder != null && health.gameObject == Wielder.gameObject) continue;
                // Not its own side either, where the side says so (skeletons do not cut each other down).
                if (!Factions.CanDamage(WielderFaction, health.Faction)) continue;

                var v = PointVelocityBeforeStep(contact.point) - part.PointVelocityBeforeStep(contact.point);
                float s = v.magnitude;
                if (s <= speed) continue;
                speed = s;
                relative = v;
                point = contact.point;
                target = health;
                targetPart = part;
            }

            if (target == null || speed < MinHitSpeed || target.IsDead) return;
            if (_lastHitTime.TryGetValue(target, out float last) && Time.time - last < HitCooldown) return;

            var hit = new HitInfo
            {
                Part = targetPart.Id,
                Point = point,
                Velocity = relative,
                Damage = DamageFor(relative),
                Attacker = Wielder != null ? Wielder.gameObject : null,
            };
            float final = target.ApplyHit(in hit);
            if (final <= 0f) return;

            if (_lastHitTime.Count > 32) PruneCooldowns();
            _lastHitTime[target] = Time.time;
            Hit?.Invoke(hit, target, final);
        }

        /// <summary>Forget targets whose cooldown is over or that were destroyed; running cooldowns stay.</summary>
        void PruneCooldowns()
        {
            _expired.Clear();
            foreach (var pair in _lastHitTime)
                if (pair.Key == null || Time.time - pair.Value >= HitCooldown) _expired.Add(pair.Key);
            foreach (var h in _expired) _lastHitTime.Remove(h);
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
    }
}
