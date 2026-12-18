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
        /// <summary>Seconds from one kick to the next.</summary>
        public const float KickCooldown = 2.2f;
        /// <summary>Metres from pelvis to pelvis within which the foot reaches, and degrees either side of where the body points.</summary>
        public const float KickReach = 1.45f, KickArc = 55f;
        // (No damage of its own since 19 December, Aibar: "a small push, not one more source of damage,
        // and no upgrade may touch it". It was 5 blunt, the push 5.2 m/s for 0.55 s, the poise 0.25.)
        /// <summary>m/s the kicked body is driven away with (all of it, whatever it holds), and seconds its feet find little hold: about a step back.</summary>
        public const float KickShove = 2.6f, KickShoveSeconds = 0.4f;
        /// <summary>Share of its poise a kicked body loses: a stagger, not a fall (it takes four kicks in a row, which <see cref="KickShakeEvery"/> forbids).</summary>
        public const float KickPoise = 0.15f;
        /// <summary>m/s a kicked crate or brazier is given (level), and upwards.</summary>
        public const float KickThing = 4f, KickThingUp = 1f;
        /// <summary>A kicked thing heavier than this (kg) moves as if it were this heavy (less).</summary>
        public const float KickThingMass = 25f;
        /// <summary>Seconds a kicked body or thing counts as thrown by the kicker (for slams, hazards, and whose kill it is).</summary>
        public const float ThrownSeconds = 1.2f;
        /// <summary>No body is ever driven faster than this (m/s) by a kick, a slam or anything they set going: no ragdolls into space.</summary>
        public const float MaxThrowSpeed = 8f;
        /// <summary>
        /// Seconds after a kick broke a body's guard, cut its wind-up and took its poise in which further
        /// kicks (anybody's) only push it: no stun-lock by kicking alone.
        /// </summary>
        public const float KickShakeEvery = 4f;
        /// <summary>A kick within that time on the same body pushes it only this much (it stays in reach and can strike back).</summary>
        public const float KickRepeatPush = 0.35f;
        /// <summary>With a shield in the left hand the kick is a shove of the shield: this much harder.</summary>
        public const float ShieldShoveFactor = 1.2f;

        // ------------------------------------------------------------------ slams (no damage since 19 December)
        /// <summary>m/s into a wall, a pillar or a door below which a thrown body is not shaken by it.</summary>
        public const float SlamMinSpeed = 2.5f;
        /// <summary>Share of poise a slam takes (it never fells the body: that was damage by another name).</summary>
        public const float SlamPoise = 0.25f;
        /// <summary>m/s between a thrown body and another one below which the other is not knocked about.</summary>
        public const float BodyMinSpeed = 2.2f;
        /// <summary>The other body: share of poise, and the share of the speed it is driven with.</summary>
        public const float BodyPoise = 0.2f, BodyShoveShare = 0.7f;
        /// <summary>A kicked crate: m/s from which it knocks whom it strikes.</summary>
        public const float CrateMinSpeed = 3f;
    }

    // The kick (RMB): a short forward kick, its leg seen (ProceduralGait.KickPose). The foot is not a
    // weapon: at KickLandsAt whatever is in front within reach is found and pushed a little, never hurt.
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

        bool TryKick()
        {
            if (!Able() || Kicking || Time.time - _kickStarted < MoveTuning.KickCooldown) return false;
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
            float reach = MoveTuning.KickReach;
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
            // (No HitInfo: the foot does no damage at all.)
            float push = MoveTuning.KickShove * (shield ? MoveTuning.ShieldShoveFactor : 1f) * (shakes ? 1f : MoveTuning.KickRepeatPush) * (h.Braced ? Health.BracedTakes : 1f);
            Throw(h, dir * push, MoveTuning.KickShoveSeconds, _health);
            if (shakes) h.TakePoise(MoveTuning.KickPoise * (interrupted ? 1.3f : 1f));
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.KickLanded, Point = point, Way = dir, Strength = broke || interrupted ? 1f : 0.7f, By = _health, On = h });
            DungeonLog?.Invoke($"kick by={name.Replace(' ', '_')} on={h.name.Replace(' ', '_')} guard_broken={(broke ? 1 : 0)} windup_cut={(interrupted ? 1 : 0)} shaken={(shakes ? 1 : 0)} hp={h.Current:F1} poise={h.Poise:F2}");
            KickedSomebody?.Invoke(this, h);
        }

        void KickThing(Rigidbody rb, Vector3 forward)
        {
            float scale = Mathf.Min(1f, MoveTuning.KickThingMass / Mathf.Max(1f, rb.mass));
            var v = (forward * MoveTuning.KickThing + Vector3.up * MoveTuning.KickThingUp) * scale;
            rb.AddForce(Vector3.ClampMagnitude(v, MoveTuning.MaxThrowSpeed), ForceMode.VelocityChange);
            rb.AddTorque(Vector3.Cross(Vector3.up, forward) * (7f * scale), ForceMode.VelocityChange); // over, away from the kicker (a brazier spills)
            Thrown.Mark(rb.gameObject, _health, MoveTuning.ThrownSeconds);
            MoveCues.Tell(new MoveCue { Kind = MoveCueKind.CrateHit, Point = rb.worldCenterOfMass, Way = forward, Strength = 0.6f, By = _health });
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

        // Things to do after the physics step (a death inside a contact callback may destroy things,
        // which Unity forbids there).
        readonly List<System.Action> _later = new List<System.Action>();

        void RunLater()
        {
            if (_later.Count == 0) return;
            var now = _later.ToArray();
            _later.Clear();
            foreach (var a in now) a();
        }

        /// <summary>
        /// May what <paramref name="by"/> set going (a card's sweep, cleave, lightning; a hazard it drove
        /// a body into) hurt <paramref name="h"/>? Not its own side: friends in co-op are pushed and
        /// shaken, never hurt (a blade between players still hurts, as it always did); nor enemies of
        /// one kind each other (Factions). Nobody's (null): yes.
        /// </summary>
        public static bool MayHurt(Health by, Health h) => h != null && !h.IsDead && (by == null || (h != by && by.Faction != h.Faction));

        /// <summary>For the dungeon's log (DungeonRun.Log); null elsewhere.</summary>
        public static System.Action<string> DungeonLog;
    }

}
