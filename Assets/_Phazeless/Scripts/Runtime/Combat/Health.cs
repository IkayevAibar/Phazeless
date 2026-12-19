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
    ///
    /// That is <see cref="CombatMode.FreeAim"/>. In <see cref="CombatMode.Committed"/> (numbers in
    /// <see cref="PoiseRules"/>) a blow has a blunt and a penetrating part and there are two pools
    /// of MaxHealth each: <see cref="Wounds"/>, which penetrating damage drains, and
    /// <see cref="Daze"/>, which blunt damage drains at about half the rate. The character dies
    /// when either is empty; <see cref="Current"/> is the lower of the two. A blow also takes a
    /// share of the <see cref="Poise"/> that is left. Poise caps the body's strength and comes
    /// back with time; only its collapse knocks the body down, however much damage was done. A
    /// blow with a large blunt part pushes the bone it hit.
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

        [Header("Committed combat")]
        [Tooltip("Taken from CombatSettings when the component awakes.")]
        public CombatMode Mode;
        [Tooltip("Pools, poise and knockdown in the Committed mode. This character's own copy.")]
        public PoiseTuning PoiseRules;
        [Tooltip("What this character takes of each type of damage. Its own copy.")]
        public DamageResistance Takes;

        /// <summary>
        /// Hit points left, never above MaxHealth. At full health (before the first hit and after
        /// Revive) it follows MaxHealth, so MaxHealth can be set right after AddComponent.
        /// With two pools (<see cref="HasTwoPools"/>): the lower one.
        /// </summary>
        public float Current
        {
            get => HasTwoPools ? Mathf.Min(Wounds, Daze) : Wounds;
            private set { _current = value; _currentSet = true; }
        }

        /// <summary>What penetrating damage has left (in the FreeAim mode: all damage, the only pool).</summary>
        public float Wounds => _currentSet ? Mathf.Min(_current, MaxHealth) : MaxHealth;
        /// <summary>What blunt damage has left. Only with <see cref="HasTwoPools"/>.</summary>
        public float Daze => _currentSet ? Mathf.Min(_daze, MaxHealth) : MaxHealth;
        /// <summary>The Committed mode's two pools; on a replica, whether the real character has them.</summary>
        public bool HasTwoPools => IsReplica ? _replicaTwoPools : Mode == CombatMode.Committed;

        /// <summary>How steady the body is, 0..1 (Committed mode; always 1 in the other).</summary>
        public float Poise { get; private set; } = 1f;
        /// <summary>Steady enough to begin an attack, or to go on with a swing.</summary>
        public bool PoiseAllowsAttack => Mode != CombatMode.Committed || Poise >= PoiseRules.AttackPoise;
        /// <summary>Times a blow took the last of its poise and knocked it down.</summary>
        public int PoiseCollapses { get; private set; }
        public bool IsDead { get; private set; }

        /// <summary>
        /// True for a copy that only shows the health of a character decided elsewhere (a network
        /// client's view of a character the host simulates): hits and Revive are ignored, and
        /// Current, MaxHealth and IsDead are whatever <see cref="SetReplicaState"/> was last given.
        /// </summary>
        public bool IsReplica { get; private set; }

        /// <summary>Raised for every accepted hit: (hit, final damage).</summary>
        public event System.Action<HitInfo, float> Damaged;

        /// <summary>
        /// Until this <c>Time.time</c> blows mostly pass (a dash): their damage, the poise they take and
        /// the force through a guard are multiplied by <see cref="ProtectedTakes"/>. Set by PlayerMoves.
        /// </summary>
        [System.NonSerialized] public float ProtectedUntil = float.NegativeInfinity;
        /// <summary>See <see cref="ProtectedUntil"/>.</summary>
        [System.NonSerialized] public float ProtectedTakes = 1f;
        public bool IsProtected => Time.time < ProtectedUntil;
        /// <summary>Blows that came while <see cref="IsProtected"/>.</summary>
        public int BlowsTurnedAside { get; private set; }
        public event System.Action Died;
        public event System.Action Revived;

        /// <summary>The body this is the health of (on the same object).</summary>
        public ActiveRagdoll Ragdoll => _ragdoll != null ? _ragdoll : (_ragdoll = GetComponent<ActiveRagdoll>());

        /// <summary>The armour on the same object, if it has any.</summary>
        Armour Wears => _armour != null ? _armour : TryGetComponent(out _armour) ? _armour : null;
        Armour _armour;

        ActiveRagdoll _ragdoll;
        float _reviveTimer = -1f;
        float _current;
        float _daze;
        bool _currentSet;
        bool _replicaTwoPools;
        bool _collapsed; // down because its poise was gone

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            Mode = CombatSettings.CurrentMode;
            PoiseRules = CombatSettings.Active.Poise.Clone();
            Takes = CombatSettings.Active.PlayerTakes.Clone();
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

        // Before SwordArmController (75) and ActiveRagdoll (100), which read and restore Strength.
        void FixedUpdate()
        {
            if (Mode != CombatMode.Committed || IsReplica) return;
            if (_collapsed && !_ragdoll.IsLimp) _collapsed = false;
            if (Poise >= 1f) return;
            if (!IsDead) Poise = Mathf.MoveTowards(Poise, 1f, PoiseRules.RegenPerSecond * (Wears != null ? Wears.Recovery : 1f) * Time.fixedDeltaTime);
            if (_ragdoll != null) _ragdoll.Stagger(PoiseTuning.StrengthFor(Poise));
        }

        /// <summary>Apply a hit. Returns the final damage (after multipliers), 0 if dead or ignored.</summary>
        public float ApplyHit(in HitInfo hit)
        {
            if (IsDead || IsReplica || !isActiveAndEnabled) return 0f;
            if (IsProtected)
            {
                BlowsTurnedAside++;
                var weaker = hit;
                float k = Mathf.Clamp01(ProtectedTakes);
                weaker.Damage *= k;
                weaker.Blunt *= k;
                weaker.Cutting *= k;
                weaker.Piercing *= k;
                weaker.Velocity *= k;
                return Mode == CombatMode.Committed ? ApplySplitHit(in weaker) : ApplyFreeHit(in weaker);
            }
            if (Mode == CombatMode.Committed) return ApplySplitHit(in hit);
            return ApplyFreeHit(in hit);
        }

        float ApplyFreeHit(in HitInfo hit)
        {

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

        /// <summary>
        /// The Committed mode's hit. Returns what the two pools lost together. A hit that says
        /// nothing about its parts (<see cref="HitInfo.Damage"/> alone) is all penetrating, and
        /// nothing resists it.
        /// </summary>
        float ApplySplitHit(in HitInfo hit)
        {
            float factor = PartMultiplier(hit.Part) * BodyPartMultiplier(hit.Part);
            bool split = hit.Type != DamageType.None;
            float crush = hit.Blunt, cut = Mathf.Max(0f, hit.Cutting), point = Mathf.Max(0f, hit.Piercing);
            if (split && Wears != null) Wears.Soften(hit.Part, ref crush, ref cut, ref point);
            float force = split ? Mathf.Max(0f, crush * factor) : 0f;
            float blunt = force * Takes.Blunt;
            float penetrating = (split ? cut * Takes.Cutting + point * Takes.Piercing : hit.Damage) * factor;
            float wound = penetrating * PoiseRules.PenetratingDrain, daze = blunt * PoiseRules.BluntDrain;
            float final = wound + daze;
            if (!(final > 0f)) return 0f; // also rejects NaN

            float wounds = Mathf.Max(0f, Wounds - wound), dazed = Mathf.Max(0f, Daze - daze);
            _current = wounds;
            _daze = dazed;
            _currentSet = true;
            Poise = Mathf.Max(Mathf.Min(PoiseRules.Floor, Poise), Poise * (1f - PoiseRules.LossShare(blunt, penetrating)));
            Damaged?.Invoke(hit, final);

            Push(in hit, force);
            if (Current <= 0f)
            {
                Die(); // no-op if a Damaged handler already killed with a re-entrant ApplyHit
                return final;
            }
            if (_ragdoll == null) return final;
            _ragdoll.Stagger(PoiseTuning.StrengthFor(Poise));
            bool collapses = Poise <= PoiseRules.CollapsePoise;
            if (collapses) PoiseCollapses++;
            if (collapses || (_collapsed && _ragdoll.IsLimp))
            {
                _collapsed = true;
                // Down until it is steady enough to get up; a blow on one that lies there puts that off.
                _ragdoll.SetLimp(true, Mathf.Max(0.1f, (PoiseRules.GetUpPoise - Poise) / Mathf.Max(PoiseRules.RegenPerSecond * (Wears != null ? Wears.Recovery : 1f), 1e-3f)));
            }
            return final;
        }

        /// <summary>
        /// A blow on this character's guard: nothing gets through to its health, but the force of
        /// it may (<see cref="WeaponStats.GuardShove"/>, <see cref="WeaponStats.GuardShake"/>).
        /// It staggers; it never knocks down.
        /// </summary>
        public void TakeThroughGuard(Vector3 shove, float poiseShare)
        {
            if (Mode != CombatMode.Committed || IsDead || IsReplica || !isActiveAndEnabled || _ragdoll == null || _ragdoll.IsPuppet) return;
            if (IsProtected)
            {
                poiseShare *= Mathf.Clamp01(ProtectedTakes);
                shove *= Mathf.Clamp01(ProtectedTakes);
            }
            if (poiseShare > 0f)
            {
                float left = Poise * (1f - Mathf.Clamp(poiseShare, 0f, PoiseRules.MaxLossShare));
                Poise = Mathf.Min(Poise, Mathf.Max(left, PoiseRules.CollapsePoise + 0.05f));
                _ragdoll.Stagger(PoiseTuning.StrengthFor(Poise));
            }
            Shove(shove);
        }

        /// <summary>
        /// Set in its footing (a brute or the boss in the middle of a move of its own, SkeletonBrain):
        /// a kick neither breaks its guard nor cuts its blow short, and shakes and drives it little.
        /// Stuck after a miss, it is not: that is the moment to kick it.
        /// </summary>
        [System.NonSerialized] public bool Braced;
        /// <summary>Times what a kick, a slam, a thrown body take of the poise and push while <see cref="Braced"/>.</summary>
        public const float BracedTakes = 0.35f;

        /// <summary>
        /// Lose this share of the poise there is (a kick, a slam, a body knocked into this one): it
        /// staggers, and if too little is left it goes down as a blow would put it down. The
        /// Committed mode only; less while protected (a dash).
        /// </summary>
        public void TakePoise(float share)
        {
            if (Braced) share *= BracedTakes;
            if (Mode != CombatMode.Committed || IsDead || IsReplica || !isActiveAndEnabled || _ragdoll == null || _ragdoll.IsPuppet) return;
            if (IsProtected) share *= Mathf.Clamp01(ProtectedTakes);
            if (!(share > 0f)) return;
            Poise = Mathf.Max(0f, Poise * (1f - Mathf.Clamp01(share)));
            _ragdoll.Stagger(PoiseTuning.StrengthFor(Poise));
            if (Poise <= PoiseRules.CollapsePoise)
            {
                PoiseCollapses++;
                _collapsed = true;
                _ragdoll.SetLimp(true, Mathf.Max(0.1f, (PoiseRules.GetUpPoise - Poise) / Mathf.Max(PoiseRules.RegenPerSecond * (Wears != null ? Wears.Recovery : 1f), 1e-3f)));
            }
        }

        void Shove(Vector3 velocity)
        {
            velocity.y = 0f;
            velocity = Vector3.ClampMagnitude(velocity, PoiseRules.MaxShoveSpeed);
            _ragdoll.Shove(velocity, velocity.magnitude * PoiseRules.ShoveSecondsPerSpeed);
        }

        /// <summary>
        /// Which way a blow from <paramref name="attacker"/> drives this body: away from it, and
        /// half as much the way the weapon was going. Level, length 1 (or 0 if nothing says).
        /// </summary>
        public Vector3 DrivenTowards(GameObject attacker, Vector3 weaponVelocity)
        {
            weaponVelocity.y = 0f;
            var along = weaponVelocity.normalized;
            if (attacker == null || _ragdoll == null || !attacker.TryGetComponent<ActiveRagdoll>(out var other)) return along;
            var away = _ragdoll.Pelvis.position - other.Pelvis.position;
            away.y = 0f;
            return (away.normalized + 0.5f * along).normalized;
        }

        /// <summary>A heavy blunt blow shoves the bone it hit, the way the blade was going, and the whole body with it.</summary>
        void Push(in HitInfo hit, float blunt)
        {
            if (_ragdoll == null || _ragdoll.IsPuppet || PoiseRules.PushMinBlunt <= 0f || blunt < PoiseRules.PushMinBlunt) return;
            if (hit.Velocity.sqrMagnitude < 1e-4f) return;
            float speed = Mathf.Min(blunt * PoiseRules.PushSpeedPerBlunt, PoiseRules.MaxPushSpeed);
            _ragdoll.Part(hit.Part).Body.AddForce(hit.Velocity.normalized * speed, ForceMode.VelocityChange);
            Shove(DrivenTowards(hit.Attacker, hit.Velocity) * (blunt * PoiseRules.ShovePerBlunt));
        }

        /// <summary>Full health, strength comes back, raises Revived.</summary>
        public void Revive() => Revive(1f);

        /// <summary>
        /// Back on its feet with <paramref name="fraction"/> of <see cref="MaxHealth"/> in each pool
        /// (1: full health, as <see cref="Revive()"/>): a co-op player raised by a friend.
        /// </summary>
        public void Revive(float fraction)
        {
            if (IsReplica) return; // decided elsewhere, see SetReplicaState
            _reviveTimer = -1f;
            fraction = Mathf.Clamp01(fraction);
            if (fraction >= 1f) _currentSet = false; // full health: follows MaxHealth again until the next hit
            else
            {
                _current = _daze = Mathf.Max(1f, MaxHealth * fraction);
                _currentSet = true;
            }
            IsDead = false;
            Poise = 1f;
            if (_ragdoll != null)
            {
                _ragdoll.Incapacitated = false;
                _ragdoll.SetLimp(false); // also cancels a knockdown that was still running
            }
            Revived?.Invoke();
        }

        /// <summary>
        /// Steady at once (a run's card, second wind): the poise is whole again and the body stands as
        /// a steady one does. The Committed mode only; nothing for the dead or a replica.
        /// </summary>
        public void Steady()
        {
            if (Mode != CombatMode.Committed || IsDead || IsReplica || _ragdoll == null) return;
            Poise = 1f;
            _ragdoll.Stagger(PoiseTuning.StrengthFor(Poise));
        }

        /// <summary>
        /// Gives back up to <paramref name="amount"/> health to each pool (never above
        /// <see cref="MaxHealth"/>); a pool that is full stays so. Nothing for the dead (that is
        /// <see cref="Revive(float)"/>) and for a replica. Returns what the lower pool gained.
        /// </summary>
        public float Heal(float amount)
        {
            if (IsDead || IsReplica || !(amount > 0f) || !_currentSet) return 0f;
            float before = Current;
            _current = Mathf.Min(MaxHealth, Wounds + amount);
            _daze = Mathf.Min(MaxHealth, Daze + amount);
            // Both full: it follows MaxHealth again, as before the first hit.
            if (_current >= MaxHealth && (!HasTwoPools || _daze >= MaxHealth)) _currentSet = false;
            return Current - before;
        }

        /// <summary>
        /// Make this a replica (see <see cref="IsReplica"/>) and show the given state. Raises Died
        /// and Revived when <paramref name="dead"/> changes, and holds the body limp while dead,
        /// like the real thing; it never reacts to damage (no stagger, no knockdown, no timer).
        /// <paramref name="current"/> is <see cref="Wounds"/>; <paramref name="daze"/> is
        /// <see cref="Daze"/>, below 0 if the real character has only one pool.
        /// </summary>
        public void SetReplicaState(float current, float maxHealth, bool dead, float daze = -1f)
        {
            IsReplica = true;
            _reviveTimer = -1f;
            MaxHealth = maxHealth;
            Current = Mathf.Max(0f, current);
            _replicaTwoPools = daze >= 0f;
            _daze = Mathf.Max(0f, daze);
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
            if (c == null || Shield.Of(c) != null) return false; // strapped to a bone, but not flesh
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
