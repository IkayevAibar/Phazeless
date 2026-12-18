using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    public static partial class MoveTuning
    {
        // ------------------------------------------------------------------ kick
        /// <summary>Seconds of the whole kick: the leg up, out, and back.</summary>
        public const float KickSeconds = 0.4f;
        /// <summary>Seconds from the press to the moment the foot lands on whoever is in front.</summary>
        public const float KickLandsAt = 0.14f;
        /// <summary>Seconds from one kick to the next. (At 1.1 one who only kicked was struck 0-2 times in 20 s; at 2.2, 1-9 times, mostly 4-8: Measure_KickingNonStop.)</summary>
        public const float KickCooldown = 2.2f;
        /// <summary>Metres from pelvis to pelvis within which the foot reaches, and degrees either side of where the body points.</summary>
        public const float KickReach = 1.45f, KickArc = 55f;
        /// <summary>Damage of the foot itself (blunt): little.</summary>
        public const float KickDamage = 5f;
        /// <summary>m/s the kicked body is driven away with (all of it, whatever it holds), and seconds its feet find little hold.</summary>
        public const float KickShove = 5.2f, KickShoveSeconds = 0.55f;
        /// <summary>Share of its poise a kicked body loses (one kick on a steady body: 1 -> 0.55; a second one fells it).</summary>
        public const float KickPoise = 0.25f;
        /// <summary>m/s a kicked crate or brazier is given (level), and upwards.</summary>
        public const float KickThing = 6.5f, KickThingUp = 1.5f;
        /// <summary>A kicked thing heavier than this (kg) moves as if it were this heavy (less).</summary>
        public const float KickThingMass = 25f;
        /// <summary>Seconds a kicked body or thing counts as thrown by the kicker (for slams, hazards, and whose kill it is).</summary>
        public const float ThrownSeconds = 1.2f;
        /// <summary>No body is ever driven faster than this (m/s) by a kick, a slam or anything they set going: no ragdolls into space.</summary>
        public const float MaxThrowSpeed = 8f;
        /// <summary>
        /// Seconds after a kick broke a body's guard, cut its wind-up and took its poise in which further
        /// kicks (anybody's) only push it and hurt it: no stun-lock by kicking alone.
        /// </summary>
        public const float KickShakeEvery = 4f;
        /// <summary>A kick within that time on the same body pushes it only this much (it stays in reach and can strike back).</summary>
        public const float KickRepeatPush = 0.35f;
        /// <summary>With a shield in the left hand the kick is a shove of the shield: this much harder.</summary>
        public const float ShieldShoveFactor = 1.2f;

        // ------------------------------------------------------------------ slams
        /// <summary>m/s into a wall, a pillar or a door below which a thrown body is not hurt by it.</summary>
        public const float SlamMinSpeed = 2.5f;
        /// <summary>Damage of a slam at <see cref="SlamMinSpeed"/>, more per m/s above it, and the most it can be (blunt).</summary>
        public const float SlamBaseDamage = 8f, SlamDamagePerSpeed = 4f, SlamMaxDamage = 25f;
        /// <summary>Share of poise a slam takes; from this speed it fells the body outright.</summary>
        public const float SlamPoise = 0.5f, SlamFellSpeed = 4f;
        /// <summary>m/s between a thrown body and another one below which the other is not knocked about.</summary>
        public const float BodyMinSpeed = 2.2f;
        /// <summary>The other body: damage, share of poise, and the share of the speed it is driven with.</summary>
        public const float BodyDamage = 6f, BodyPoise = 0.4f, BodyShoveShare = 0.7f;
        /// <summary>A kicked crate: m/s from which it hurts whom it strikes, damage then and per m/s more, the most.</summary>
        public const float CrateMinSpeed = 3f, CrateBaseDamage = 8f, CrateDamagePerSpeed = 4f, CrateMaxDamage = 30f;
    }

    // The kick (RMB): a short forward kick, its leg seen (ProceduralGait.KickPose). The foot is not a
    // weapon: at KickLandsAt whatever is in front within reach is found and pushed, as the rules say.
    public sealed partial class PlayerMoves
    {
        float _kickAskedAt = float.NegativeInfinity;
        float _kickStarted = float.NegativeInfinity;
        bool _kickDone = true;
        ProceduralGait _gait;
        static readonly Collider[] s_found = new Collider[64];
        readonly HashSet<Health> _kickedNow = new HashSet<Health>();
        readonly HashSet<Rigidbody> _pushedNow = new HashSet<Rigidbody>();

        /// <summary>Kicks made, and kicks that met at least one character.</summary>
        public int Kicks { get; private set; }
        public int KicksLanded { get; private set; }
        /// <summary>The kick under way.</summary>
        public bool Kicking => Time.time - _kickStarted < MoveTuning.KickSeconds;
        /// <summary>A kick met this character: who kicked, whom.</summary>
        public event System.Action<PlayerMoves, Health> KickedSomebody;

        /// <summary>Upgrades of a run (PlayerUpgrades.Perks): what the kick does beyond the rules.</summary>
        [System.NonSerialized] public MovePerks Perks;

        bool TryKick()
        {
            if (!Able() || Kicking || Dashing || Time.time - _kickStarted < MoveTuning.KickCooldown) return false;
            if (!OwnSwingAllows()) return false;
            _kickStarted = Time.time;
            _kickDone = false;
            Kicks++;
            if (Arm != null && Arm.Swing != null) Arm.Swing.Hold(MoveTuning.KickSeconds);
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Kick, Point = _ragdoll.Pelvis.position, Way = Forward, Strength = 0.4f, By = _health });
            return true;
        }

        Vector3 Forward
        {
            get
            {
                var f = _ragdoll.Pelvis.rotation * Vector3.forward;
                f.y = 0f;
                return f.sqrMagnitude > 1e-4f ? f.normalized : Vector3.forward;
            }
        }

        void StepKick()
        {
            if (_gait == null) _gait = GetComponent<ProceduralGait>();
            float t = Time.time - _kickStarted;
            if (_gait != null) _gait.KickPose = KickPoseAt(t);
            if (_kickDone || t < MoveTuning.KickLandsAt) return;
            _kickDone = true;
            if (!Able() && !_ragdoll.IsGrounded) return;
            if (_ragdoll.IsLimp || _health.IsDead) return;
            Land();
        }

        /// <summary>0..1, how far the leg is out: up by KickLandsAt, held a moment, back by KickSeconds.</summary>
        static float KickPoseAt(float t)
        {
            if (t < 0f || t >= MoveTuning.KickSeconds) return 0f;
            float hit = MoveTuning.KickLandsAt;
            if (t < hit) return Mathf.SmoothStep(0f, 1f, t / hit);
            if (t < hit + 0.08f) return 1f;
            return Mathf.SmoothStep(1f, 0f, (t - hit - 0.08f) / (MoveTuning.KickSeconds - hit - 0.08f));
        }

        void Land()
        {
            var forward = Forward;
            var from = _ragdoll.Pelvis.position;
            float reach = MoveTuning.KickReach * (Perks.KickReach > 0f ? Perks.KickReach : 1f);
            int n = Physics.OverlapSphereNonAlloc(from + forward * (reach * 0.5f), reach * 0.75f, s_found, ~0, QueryTriggerInteraction.Ignore);
            _kickedNow.Clear();
            _pushedNow.Clear();
            bool shield = Arm != null && Arm.Shield != null;
            for (int i = 0; i < n; i++)
            {
                var c = s_found[i];
                if (c == null) continue;
                if (Health.TryFind(c, out var h, out _))
                {
                    if (h == _health || h.IsDead || !_kickedNow.Add(h)) continue;
                    var to = h.Ragdoll.Pelvis.position - from;
                    to.y = 0f;
                    if (to.magnitude > reach || Vector3.Angle(forward, to) > MoveTuning.KickArc || WallBetween(h)) continue;
                    KickCharacter(h, to.sqrMagnitude > 1e-4f ? (to.normalized + forward).normalized : forward, shield);
                    continue;
                }
                var rb = c.attachedRigidbody;
                if (rb == null || rb.isKinematic || !_pushedNow.Add(rb)) continue;
                if (rb.GetComponentInParent<ActiveRagdoll>() != null || rb.GetComponent<Sword>() != null || rb.GetComponentInParent<Shield>() != null) continue; // held, or a weapon lying about
                var at = rb.worldCenterOfMass - from;
                at.y = 0f;
                if (at.magnitude > reach + 0.3f || Vector3.Angle(forward, at) > MoveTuning.KickArc) continue;
                KickThing(rb, forward);
            }
            if (_kickedNow.Count > 0 && Perks.KickWave > 0f) Wave(from + forward * 0.8f, forward);
        }

        static readonly Dictionary<Health, float> s_shakenAt = new Dictionary<Health, float>();

        /// <summary>Did a kick shake this body (guard, wind-up, poise) less than <see cref="MoveTuning.KickShakeEvery"/> s ago?</summary>
        public static bool RecentlyShaken(Health h) => h != null && s_shakenAt.TryGetValue(h, out float t) && Time.time - t < MoveTuning.KickShakeEvery;

        /// <summary>Something solid (a wall, a door, a pillar) between the kicker and the body: the foot does not reach through it.</summary>
        bool WallBetween(Health h)
        {
            var a = _ragdoll.Pelvis.position;
            var b = h.Ragdoll.Pelvis.position;
            int n = Physics.RaycastNonAlloc(a, (b - a).normalized, s_hits, Vector3.Distance(a, b), ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                var c = s_hits[i].collider;
                if (c == null || c.GetComponentInParent<ActiveRagdoll>() != null) continue;
                var rb = c.attachedRigidbody;
                if (rb == null || rb.isKinematic) return true;
            }
            return false;
        }
        static readonly RaycastHit[] s_hits = new RaycastHit[32];

        void KickCharacter(Health h, Vector3 dir, bool shield)
        {
            KicksLanded++;
            bool hurts = MayHurt(_health, h);
            var arm = h.GetComponent<SwordArmController>();
            bool broke = false, interrupted = false;
            bool shakes = !RecentlyShaken(h);
            if (shakes && !h.Braced) // (a braced body was not shaken: the next kick, once it is stuck, shakes it)
            {
                if (s_shakenAt.Count > 64) s_shakenAt.Clear();
                s_shakenAt[h] = Time.time;
            }
            if (arm != null && shakes && !h.Braced)
            {
                broke = arm.BreakGuard();
                if (arm.Swing != null && arm.Swing.WindingUp)
                {
                    arm.Swing.Break();
                    interrupted = true;
                }
            }
            var point = h.Ragdoll.Part(BodyPartId.Chest).Body.position;
            if (hurts)
                h.ApplyHit(new HitInfo
                {
                    Part = BodyPartId.Chest, Point = point, Damage = MoveTuning.KickDamage, Blunt = MoveTuning.KickDamage,
                    Source = HitSource.Kick, Attacker = gameObject, // Velocity zero: no second push from the blow itself (Health.Push)
                });
            float push = MoveTuning.KickShove * (shield ? MoveTuning.ShieldShoveFactor : 1f) * (Perks.KickShove > 0f ? Perks.KickShove : 1f) * (shakes ? 1f : MoveTuning.KickRepeatPush) * (h.Braced ? Health.BracedTakes : 1f);
            Throw(h, dir * push, MoveTuning.KickShoveSeconds, _health);
            if (shakes) h.TakePoise(MoveTuning.KickPoise * (interrupted ? 1.3f : 1f));
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.KickLanded, Point = point, Way = dir, Strength = broke || interrupted ? 1f : 0.7f, By = _health, On = h });
            DungeonLog?.Invoke($"kick by={name.Replace(' ', '_')} on={h.name.Replace(' ', '_')} guard_broken={(broke ? 1 : 0)} windup_cut={(interrupted ? 1 : 0)} shaken={(shakes ? 1 : 0)} hp={h.Current:F1} poise={h.Poise:F2}");
            KickedSomebody?.Invoke(this, h);
        }

        void KickThing(Rigidbody rb, Vector3 forward)
        {
            float scale = Mathf.Min(1f, MoveTuning.KickThingMass / Mathf.Max(1f, rb.mass));
            var v = (forward * MoveTuning.KickThing + Vector3.up * MoveTuning.KickThingUp) * scale * (Perks.KickShove > 0f ? Perks.KickShove : 1f);
            rb.AddForce(Vector3.ClampMagnitude(v, MoveTuning.MaxThrowSpeed), ForceMode.VelocityChange);
            rb.AddTorque(Vector3.Cross(Vector3.up, forward) * (7f * scale), ForceMode.VelocityChange); // over, away from the kicker (a brazier spills)
            Thrown.Mark(rb.gameObject, _health, MoveTuning.ThrownSeconds);
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.CrateHit, Point = rb.worldCenterOfMass, Way = forward, Strength = 0.6f, By = _health });
        }

        /// <summary>A kick card: a shock wave around the foot that pushes everyone near (but those already kicked) a little.</summary>
        void Wave(Vector3 at, Vector3 forward)
        {
            int n = Physics.OverlapSphereNonAlloc(at, Perks.KickWave, s_found, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
            {
                if (!Health.TryFind(s_found[i], out var h, out _) || h == _health || h.IsDead || !_kickedNow.Add(h)) continue;
                var to = h.Ragdoll.Pelvis.position - at;
                to.y = 0f;
                var dir = to.sqrMagnitude > 1e-4f ? to.normalized : forward;
                if (MayHurt(_health, h))
                    h.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 4f, Blunt = 4f, Attacker = gameObject, Source = HitSource.Burst });
                Throw(h, dir * (MoveTuning.KickShove * 0.6f), MoveTuning.KickShoveSeconds, _health);
                h.TakePoise(MoveTuning.KickPoise * 0.6f);
            }
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.Burst, Point = at, Way = forward, Strength = 0.7f, By = _health });
        }

        /// <summary>
        /// Drive a body away (capped at <see cref="MoveTuning.MaxThrowSpeed"/>) and mark it thrown by
        /// <paramref name="by"/>: what it hits in the next moment is on that one's account.
        /// </summary>
        public static void Throw(Health h, Vector3 velocity, float footingSeconds, Health by)
        {
            if (h == null || h.Ragdoll == null || h.Ragdoll.IsPuppet) return;
            velocity.y = 0f;
            velocity = Vector3.ClampMagnitude(velocity, MoveTuning.MaxThrowSpeed);
            var now = h.Ragdoll.HorizontalVelocity;
            // What it already has that way counts: two kicks do not make it twice as fast.
            float along = Vector3.Dot(now, velocity.normalized);
            float add = Mathf.Clamp(velocity.magnitude - Mathf.Max(0f, along), 0f, MoveTuning.MaxThrowSpeed);
            h.Ragdoll.Shove(velocity.normalized * add, footingSeconds);
            Thrown.Mark(h.gameObject, by, MoveTuning.ThrownSeconds);
        }

        // A card: a dash through an enemy throws it down.
        readonly HashSet<Health> _felledThisDash = new HashSet<Health>();
        readonly List<System.Action> _later = new List<System.Action>();

        void RunLater()
        {
            if (_later.Count == 0) return;
            var now = _later.ToArray();
            _later.Clear();
            foreach (var a in now) a();
        }
        float _felledDash = float.NegativeInfinity;

        void Start()
        {
            if (_ragdoll != null) _ragdoll.Collided += OnOwnBoneCollided;
        }

        void OnDestroy()
        {
            if (_ragdoll != null) _ragdoll.Collided -= OnOwnBoneCollided;
        }

        void OnOwnBoneCollided(BodyPart part, Collision c)
        {
            if (!Perks.DashFells || !Dashing || !Health.TryFind(c.collider, out var h, out _) || h == _health || h.IsDead) return;
            if (!MayHurt(_health, h)) return;
            if (_felledDash != _lastDash) { _felledThisDash.Clear(); _felledDash = _lastDash; }
            if (!_felledThisDash.Add(h)) return;
            _later.Add(() =>
            {
                // (After the physics step: a death within a contact callback may destroy things, which Unity forbids there.)
                if (h == null || h.IsDead) return;
                var side = h.Ragdoll.Pelvis.position - _ragdoll.Pelvis.position;
                side.y = 0f;
                h.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = h.Ragdoll.Pelvis.position, Damage = 4f, Blunt = 4f, Attacker = gameObject, Source = HitSource.Dash });
                Throw(h, side.normalized * 3.5f, 0.5f, _health);
                h.TakePoise(1f);
                MoveCues.Tell(new MoveCue { Kind = MoveCueKind.BodyHit, Point = h.Ragdoll.Pelvis.position, Way = side.normalized, Strength = 0.8f, By = _health, On = h });
            });
        }

        /// <summary>
        /// Do a kick, a slam, a thrown crate of <paramref name="by"/>'s hurt <paramref name="h"/>? Not its
        /// own side: friends in co-op are pushed and shaken, never hurt (a blade between players still
        /// hurts, as it always did); nor enemies of one kind each other (Factions). Nobody's (null): yes.
        /// </summary>
        public static bool MayHurt(Health by, Health h) => h != null && !h.IsDead && (by == null || (h != by && by.Faction != h.Faction));

        /// <summary>For the dungeon's log (DungeonRun.Log); null elsewhere.</summary>
        public static System.Action<string> DungeonLog;
    }

    /// <summary>
    /// What a run's cards add to the dash, the kick and what they set going (written by
    /// PlayerUpgrades on a player's body; all 0 / false without them: the rules as written).
    /// </summary>
    public struct MovePerks
    {
        /// <summary>Kick: factor on the push (0 = 1), radius of a shock wave around the foot (0 = none), factor on the reach (0 = 1).</summary>
        public float KickShove, KickWave, KickReach;
        /// <summary>A dash through an enemy throws it down.</summary>
        public bool DashFells;
        /// <summary>Damage a slammed enemy bursts with (around it, to others), 0 none.</summary>
        public float SlamBurst;
        /// <summary>Health back to the thrower for each slam.</summary>
        public float HealPerSlam;
        /// <summary>A kicked crate bursts where it lands: damage around, 0 none.</summary>
        public float CrateBurst;
        /// <summary>Factor on what hazards do to enemies this player threw (0 = 1).</summary>
        public float HazardFactor;
        /// <summary>A blow within a second after the guard stopped one: this much more damage (0.6 = +60 %); 0 none.</summary>
        public float Riposte;
        /// <summary>A heavy blow's share of damage for every other enemy within 2 m of the one struck; 0 none.</summary>
        public float Sweep;
        /// <summary>m/s a killing blow throws the body with; 0 none.</summary>
        public float KillThrow;
        /// <summary>Below 35 % health: this much faster and harder; 0 none.</summary>
        public float Fury;
    }
}
