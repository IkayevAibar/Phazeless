using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// A body or a loose thing that somebody has just sent flying (a kick, a shock wave, a body that
    /// was knocked into another): for <see cref="MoveTuning.ThrownSeconds"/> what it runs into is on
    /// that somebody's account. Only on the peer that simulates (the host, offline).
    ///
    ///  - a character into a wall, a pillar or a closed door (anything fixed, not the floor) fast
    ///    enough: a slam, damage by speed, poise, from <see cref="MoveTuning.SlamFellSpeed"/> it falls;
    ///  - a character into another character: that one is knocked off balance and pushed on (and is
    ///    thrown in its turn, for a shorter while);
    ///  - a loose thing (a kicked crate) into a character: damage by speed.
    /// Friends of the thrower (Factions.CanDamage) are pushed and shaken but never hurt by it. One
    /// slam per throw, one knock per body struck.
    ///
    /// A body that was slammed or knocked by a thrown body is "battered" for
    /// <see cref="BatteredSeconds"/>: the next slam or knock in that time does a quarter of the damage
    /// and poise, does not fell it, bursts nothing and heals nobody. Without it, kicking one enemy
    /// into the same wall over and over won a whole floor with no weapon (the run of 18 December).
    /// The thrower's card heals once per body, however often it is slammed.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Thrown : MonoBehaviour
    {
        public Health By { get; private set; }
        public float Until { get; private set; }
        public bool Active => Time.time < Until;
        /// <summary>Slams this body has taken (for tests and the log).</summary>
        public int Slams { get; private set; }
        /// <summary>The speed of the last slam (m/s into the wall) and its damage.</summary>
        public float LastSlamSpeed { get; private set; }
        public float LastSlamDamage { get; private set; }

        public const float BatteredSeconds = 8f, BatteredShare = 0.25f;
        /// <summary>Slammed or knocked a moment ago: what comes next is a quarter of itself.</summary>
        public bool Battered => Time.time < _batteredUntil;
        float _batteredUntil = float.NegativeInfinity;
        bool _healedThrower;

        static Thrown Of(Health h) => h.TryGetComponent<Thrown>(out var t) ? t : h.gameObject.AddComponent<Thrown>();

        Health _self;
        ActiveRagdoll _ragdoll;
        Rigidbody _thing;
        bool _slammed, _burst;
        readonly HashSet<Health> _struck = new HashSet<Health>();
        static readonly Collider[] s_near = new Collider[64];
        // What a contact does is done after the physics step, not within its callback (a death there may
        // destroy things, which Unity forbids inside a contact callback): as the sword collects its blows.
        readonly List<System.Action> _later = new List<System.Action>();

        void FixedUpdate()
        {
            if (_later.Count == 0) return;
            var now = _later.ToArray();
            _later.Clear();
            foreach (var a in now) a();
        }

        /// <summary>Every slam anywhere: whom, by whom, how fast, how much (for the run's log and its numbers).</summary>
        public static event System.Action<Health, Health, float, float> Slammed;

        /// <summary>
        /// Mark <paramref name="target"/> (a character's root or a loose body's object) as thrown by
        /// <paramref name="by"/> for <paramref name="seconds"/>, from now.
        /// </summary>
        public static Thrown Mark(GameObject target, Health by, float seconds)
        {
            if (target == null) return null;
            if (!target.TryGetComponent<Thrown>(out var t)) t = target.AddComponent<Thrown>();
            t.Begin(by, seconds);
            return t;
        }

        /// <summary>Who threw this body, if it is thrown now (null: nobody, or not any more).</summary>
        public static Health ByOf(Component body)
        {
            if (body == null) return null;
            var t = body.GetComponentInParent<Thrown>();
            return t != null && t.Active ? t.By : null;
        }

        void Begin(Health by, float seconds)
        {
            By = by;
            Until = Time.time + seconds;
            _slammed = false;
            _burst = false;
            _struck.Clear();
        }

        void Awake()
        {
            _self = GetComponent<Health>();
            _ragdoll = GetComponent<ActiveRagdoll>();
            _thing = _ragdoll == null ? GetComponent<Rigidbody>() : null;
            if (_ragdoll != null) _ragdoll.Collided += OnBoneCollided;
        }

        void OnDestroy()
        {
            if (_ragdoll != null) _ragdoll.Collided -= OnBoneCollided;
        }

        bool MayHurt(Health h) => PlayerMoves.MayHurt(By, h);

        // ------------------------------------------------------------------ a thrown character

        void OnBoneCollided(BodyPart part, Collision c)
        {
            if (!Active || _self == null) return;
            if (c.contactCount == 0) return;
            var contact = c.GetContact(0);
            var other = c.collider;
            if (Health.TryFind(other, out var h, out var theirPart))
            {
                if (h == _self) return;
                IntoBody(part, h, theirPart, contact.point); // a dead body thrown (a card) knocks the living over too (decided now, done later)
                return;
            }
            if (_self.IsDead) return; // a dead body is no slam
            if (other.attachedRigidbody != null && !other.attachedRigidbody.isKinematic) return; // a loose thing gives way: no slam
            if (other.GetComponentInParent<ActiveRagdoll>() != null) return; // something it holds
            var n = contact.normal;
            if (Mathf.Abs(n.y) > 0.6f) return; // the floor
            n.y = 0f;
            n.Normalize();
            var v = part.PointVelocityBeforeStep(contact.point);
            v.y = 0f;
            float speed = Mathf.Abs(Vector3.Dot(v, n));
            if (speed < MoveTuning.SlamMinSpeed || _slammed) return;
            _slammed = true;
            var point = contact.point;
            _later.Add(() => { if (_self != null && !_self.IsDead) Slam(speed, point, n); });
        }

        void Slam(float speed, Vector3 point, Vector3 normal)
        {
            float damage = Mathf.Min(MoveTuning.SlamMaxDamage, MoveTuning.SlamBaseDamage + MoveTuning.SlamDamagePerSpeed * (speed - MoveTuning.SlamMinSpeed));
            bool hurts = MayHurt(_self);
            bool again = Battered;
            if (again) damage *= BatteredShare;
            _batteredUntil = Time.time + BatteredSeconds;
            float dealt = 0f;
            if (hurts)
                dealt = _self.ApplyHit(new HitInfo
                {
                    Part = BodyPartId.Chest, Point = point, Damage = damage, Blunt = damage,
                    Source = HitSource.WallSlam, Attacker = By != null ? By.gameObject : null, // Velocity zero: the wall does not push it again
                });
            _self.TakePoise(MoveTuning.SlamPoise * (again ? BatteredShare : 1f));
            if (!again && speed >= MoveTuning.SlamFellSpeed && !_self.IsDead && !_self.Braced) _ragdoll.SetLimp(true, 1.2f);
            Slams++;
            LastSlamSpeed = speed;
            LastSlamDamage = dealt;
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Slam, Point = point, Way = -normal, Strength = Mathf.InverseLerp(MoveTuning.SlamMinSpeed, 7f, speed), By = By, On = _self });
            PlayerMoves.DungeonLog?.Invoke($"slam on={_self.name.Replace(' ', '_')} by={(By != null ? By.name.Replace(' ', '_') : "nobody")} speed={speed:F2} damage={dealt:F1} hp={_self.Current:F1}");
            Slammed?.Invoke(_self, By, speed, dealt);
            var perks = PerksOfThrower();
            if (hurts && !again && perks.SlamBurst > 0f) Burst(point, perks.SlamBurst, _self);
            if (hurts && !again && !_healedThrower && perks.HealPerSlam > 0f && By != null && !By.IsDead)
            {
                _healedThrower = true;
                By.Heal(perks.HealPerSlam);
            }
        }

        MovePerks PerksOfThrower() => By != null && By.TryGetComponent<PlayerMoves>(out var m) ? m.Perks : default;

        void IntoBody(BodyPart mine, Health other, BodyPart theirs, Vector3 point)
        {
            if (other.IsDead || other == By || !_struck.Add(other)) return;
            var rel = mine.PointVelocityBeforeStep(point) - theirs.PointVelocityBeforeStep(point);
            rel.y = 0f;
            float speed = rel.magnitude;
            if (speed < MoveTuning.BodyMinSpeed) { _struck.Remove(other); return; }
            var part = theirs.Id;
            _later.Add(() =>
            {
                if (other == null || other.IsDead) return;
                var mark = Of(other);
                float share = mark.Battered ? BatteredShare : 1f;
                mark._batteredUntil = Time.time + BatteredSeconds;
                if (MayHurt(other))
                    other.ApplyHit(new HitInfo { Part = part, Point = point, Damage = MoveTuning.BodyDamage * share, Blunt = MoveTuning.BodyDamage * share, Source = HitSource.BodyHit, Attacker = By != null ? By.gameObject : null });
                other.TakePoise(MoveTuning.BodyPoise * share);
                var arm = other.GetComponent<SwordArmController>();
                if (arm != null && arm.Swing != null && arm.Swing.WindingUp && !other.Braced) arm.Swing.Break();
                PlayerMoves.Throw(other, rel * MoveTuning.BodyShoveShare, 0.4f, By);
                MoveCues.Tell(new MoveCue { Kind = MoveCueKind.BodyHit, Point = point, Way = rel.normalized, Strength = Mathf.InverseLerp(MoveTuning.BodyMinSpeed, 7f, speed), By = By, On = other });
                PlayerMoves.DungeonLog?.Invoke($"body into body thrown={(_self != null ? _self.name.Replace(' ', '_') : "?")} struck={other.name.Replace(' ', '_')} speed={speed:F2}");
            });
        }

        // ------------------------------------------------------------------ a thrown thing (a crate)

        void OnCollisionEnter(Collision c)
        {
            if (_thing == null || !Active || c.contactCount == 0) return;
            var contact = c.GetContact(0);
            float speed = c.relativeVelocity.magnitude;
            if (Health.TryFind(c.collider, out var h, out var part))
            {
                if (h == By || h.IsDead || !_struck.Add(h)) return;
                if (speed < MoveTuning.CrateMinSpeed) { _struck.Remove(h); return; }
                float damage = Mathf.Min(MoveTuning.CrateMaxDamage, MoveTuning.CrateBaseDamage + MoveTuning.CrateDamagePerSpeed * (speed - MoveTuning.CrateMinSpeed));
                var at = contact.point;
                var v = _thing.linearVelocity;
                var id = part.Id;
                _later.Add(() =>
                {
                    if (h == null || h.IsDead) return;
                    if (MayHurt(h))
                        h.ApplyHit(new HitInfo { Part = id, Point = at, Damage = damage, Blunt = damage, Source = HitSource.Crate, Attacker = By != null ? By.gameObject : null });
                    h.TakePoise(MoveTuning.BodyPoise);
                    PlayerMoves.Throw(h, v * 0.5f, 0.4f, By);
                    MoveCues.Tell(new MoveCue { Kind = MoveCueKind.CrateHit, Point = at, Way = v.normalized, Strength = Mathf.InverseLerp(MoveTuning.CrateMinSpeed, 8f, speed), By = By, On = h });
                    PlayerMoves.DungeonLog?.Invoke($"crate hit on={h.name.Replace(' ', '_')} speed={speed:F2} damage={damage:F1}");
                });
            }
            var perks = PerksOfThrower();
            if (perks.CrateBurst > 0f && !_burst && speed > MoveTuning.CrateMinSpeed)
            {
                _burst = true;
                var at = contact.point;
                float d = perks.CrateBurst;
                _later.Add(() => Burst(at, d, null));
            }
        }

        /// <summary>Damage around a point (a slammed body bursting, an exploding crate): blunt, pushes, the thrower's.</summary>
        void Burst(Vector3 at, float damage, Health spare)
        {
            int n = Physics.OverlapSphereNonAlloc(at, 2f, s_near, ~0, QueryTriggerInteraction.Ignore);
            var done = new HashSet<Health>();
            for (int i = 0; i < n; i++)
            {
                if (!Health.TryFind(s_near[i], out var h, out _) || h == spare || !done.Add(h) || !MayHurt(h)) continue;
                var away = h.Ragdoll.Pelvis.position - at;
                away.y = 0f;
                h.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = damage, Blunt = damage, Source = HitSource.Burst, Attacker = By != null ? By.gameObject : null });
                h.TakePoise(0.3f);
                PlayerMoves.Throw(h, away.normalized * 3f, 0.3f, By);
            }
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Burst, Point = at, Strength = 1f, By = By, On = spare });
        }
    }
}
