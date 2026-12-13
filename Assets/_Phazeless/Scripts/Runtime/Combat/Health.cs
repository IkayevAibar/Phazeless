using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// Hit points of one active-ragdoll character. Lives on the ragdoll root.
    ///
    /// Damage = hit.Damage x per-bone multiplier (fields below) x BodyPart.DamageMultiplier.
    /// Reactions only weaken the body (Stagger / SetLimp); this component never adds force,
    /// because the push already came from the physical blade collision.
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    [DisallowMultipleComponent]
    public class Health : MonoBehaviour
    {
        public float MaxHealth = 100f;
        [Tooltip("The side this character is on: whose blades hurt it and whom AI goes for (see Faction).")]
        public Faction Faction = Faction.Neutral;
        [Tooltip("> 0: revive this many seconds after death. 0: stay dead until Revive() is called.")]
        public float RespawnDelay = 0f;

        [Header("Per-bone damage multipliers")]
        public float HeadMultiplier = 2.0f;
        public float ChestMultiplier = 1.0f;
        public float PelvisMultiplier = 1.0f;
        public float ArmMultiplier = 0.6f;
        public float LegMultiplier = 0.7f;
        public float FootMultiplier = 0.5f;

        [Header("Reaction")]
        [Tooltip("Final damage as a fraction of MaxHealth at or above which the hit knocks the character down.")]
        public float KnockdownFraction = 0.3f;
        [Tooltip("Strength cap for the lightest hit (barely weakens).")]
        public float LightStaggerCap = 0.75f;
        [Tooltip("Strength cap for a hit just below the knockdown threshold.")]
        public float HeavyStaggerCap = 0.2f;
        [Tooltip("Limp seconds for a hit right at the knockdown threshold.")]
        public float KnockdownMinSeconds = 1.2f;
        [Tooltip("Limp seconds for a hit of twice the knockdown threshold or more.")]
        public float KnockdownMaxSeconds = 2.5f;

        /// <summary>
        /// Hit points left, never above MaxHealth. At full health (before the first hit and after
        /// Revive) it follows MaxHealth, so MaxHealth can be set right after AddComponent.
        /// </summary>
        public float Current
        {
            get => _currentSet ? Mathf.Min(_current, MaxHealth) : MaxHealth;
            private set { _current = value; _currentSet = true; }
        }
        public bool IsDead { get; private set; }

        /// <summary>
        /// True for a copy that only shows the health of a character decided elsewhere (a network
        /// client's view of a character the host simulates): hits and Revive are ignored, and
        /// Current, MaxHealth and IsDead are whatever <see cref="SetReplicaState"/> was last given.
        /// </summary>
        public bool IsReplica { get; private set; }

        /// <summary>Raised for every accepted hit: (hit, final damage).</summary>
        public event System.Action<HitInfo, float> Damaged;
        public event System.Action Died;
        public event System.Action Revived;

        /// <summary>The body this is the health of (on the same object).</summary>
        public ActiveRagdoll Ragdoll => _ragdoll != null ? _ragdoll : (_ragdoll = GetComponent<ActiveRagdoll>());

        ActiveRagdoll _ragdoll;
        float _reviveTimer = -1f;
        float _current;
        bool _currentSet;

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
        }

        // Incapacitated is held only while this component is around to clear it again: a disabled
        // or destroyed Health would otherwise leave the body limp forever. Enabling it again while
        // still dead takes the body back.
        void OnEnable()
        {
            if (IsDead && _ragdoll != null) _ragdoll.Incapacitated = true;
            CharacterRegistry.Add(this);
        }

        void OnDisable()
        {
            CharacterRegistry.Remove(this);
            ReleaseBody();
        }

        void OnDestroy() => ReleaseBody();

        void ReleaseBody()
        {
            if (IsDead && _ragdoll != null) _ragdoll.Incapacitated = false;
        }

        void Update()
        {
            if (_reviveTimer < 0f || IsReplica) return;
            _reviveTimer -= Time.deltaTime;
            if (_reviveTimer <= 0f)
            {
                _reviveTimer = -1f;
                if (IsDead) Revive();
            }
        }

        /// <summary>Apply a hit. Returns the final damage (after multipliers), 0 if dead or ignored.</summary>
        public float ApplyHit(in HitInfo hit)
        {
            if (IsDead || IsReplica || !isActiveAndEnabled) return 0f;

            float final = hit.Damage * PartMultiplier(hit.Part) * BodyPartMultiplier(hit.Part);
            if (!(final > 0f)) return 0f; // also rejects NaN

            Current = Mathf.Max(0f, Current - final);
            Damaged?.Invoke(hit, final);

            if (Current <= 0f)
            {
                Die(); // no-op if a Damaged handler already killed with a re-entrant ApplyHit
                return final;
            }

            React(final);
            return final;
        }

        /// <summary>Full health, strength comes back, raises Revived.</summary>
        public void Revive()
        {
            if (IsReplica) return; // decided elsewhere, see SetReplicaState
            _reviveTimer = -1f;
            _currentSet = false; // full health: follows MaxHealth again until the next hit
            IsDead = false;
            if (_ragdoll != null)
            {
                _ragdoll.Incapacitated = false;
                _ragdoll.SetLimp(false); // also cancels a knockdown that was still running
            }
            Revived?.Invoke();
        }

        /// <summary>
        /// Make this a replica (see <see cref="IsReplica"/>) and show the given state. Raises Died
        /// and Revived when <paramref name="dead"/> changes, and holds the body limp while dead,
        /// like the real thing; it never reacts to damage (no stagger, no knockdown, no timer).
        /// </summary>
        public void SetReplicaState(float current, float maxHealth, bool dead)
        {
            IsReplica = true;
            _reviveTimer = -1f;
            MaxHealth = maxHealth;
            Current = Mathf.Max(0f, current);
            if (dead == IsDead) return;
            IsDead = dead;
            if (_ragdoll != null && isActiveAndEnabled) _ragdoll.Incapacitated = dead;
            if (dead) Died?.Invoke();
            else Revived?.Invoke();
        }

        /// <summary>
        /// Raise <see cref="Damaged"/> on a replica for a hit that was applied to the real
        /// character (floating damage numbers and the like). Does not change any value.
        /// </summary>
        public void NotifyReplicaDamaged(in HitInfo hit, float finalDamage)
        {
            if (IsReplica) Damaged?.Invoke(hit, finalDamage);
        }

        /// <summary>
        /// Resolve a collider to the hit bone and the Health of its character.
        /// False for anything that is not part of a character with Health (walls, crates, props).
        /// </summary>
        public static bool TryFind(Collider c, out Health health, out BodyPart part)
        {
            health = null;
            part = null;
            if (c == null) return false;
            part = c.GetComponentInParent<BodyPart>();
            if (part == null) return false;
            health = part.GetComponentInParent<Health>();
            if (health == null)
            {
                part = null;
                return false;
            }
            return true;
        }

        void Die()
        {
            if (IsDead) return;
            IsDead = true;
            // Held limp until Revive, whatever else calls SetLimp in the meantime.
            if (_ragdoll != null) _ragdoll.Incapacitated = true;
            // Before the event, so a Died handler that calls Revive (which clears it) wins.
            if (RespawnDelay > 0f) _reviveTimer = RespawnDelay;
            Died?.Invoke();
        }

        void React(float final)
        {
            if (_ragdoll == null) return;
            float fraction = final / Mathf.Max(MaxHealth, 0.001f);
            float threshold = Mathf.Max(KnockdownFraction, 0.001f);

            if (fraction >= threshold)
            {
                float t = Mathf.Clamp01((fraction - threshold) / threshold);
                _ragdoll.SetLimp(true, Mathf.Lerp(KnockdownMinSeconds, KnockdownMaxSeconds, t));
            }
            else
            {
                // Harder hit -> lower strength cap.
                _ragdoll.Stagger(Mathf.Lerp(LightStaggerCap, HeavyStaggerCap, fraction / threshold));
            }
        }

        float PartMultiplier(BodyPartId id)
        {
            switch (id)
            {
                case BodyPartId.Head: return HeadMultiplier;
                case BodyPartId.Chest: return ChestMultiplier;
                case BodyPartId.Pelvis: return PelvisMultiplier;
                case BodyPartId.UpperArmL:
                case BodyPartId.LowerArmL:
                case BodyPartId.UpperArmR:
                case BodyPartId.LowerArmR: return ArmMultiplier;
                case BodyPartId.ThighL:
                case BodyPartId.ShinL:
                case BodyPartId.ThighR:
                case BodyPartId.ShinR: return LegMultiplier;
                case BodyPartId.FootL:
                case BodyPartId.FootR: return FootMultiplier;
                default: return 1f;
            }
        }

        float BodyPartMultiplier(BodyPartId id)
        {
            if (_ragdoll == null) return 1f;
            var parts = _ragdoll.Parts;
            int i = (int)id;
            if (parts == null || i < 0 || i >= parts.Length || parts[i] == null) return 1f;
            return parts[i].DamageMultiplier;
        }
    }
}
