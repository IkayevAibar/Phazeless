using System.Collections.Generic;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>A moment an enemy shows what is coming, for the eyes and the ears (<see cref="EnemyCues"/>).</summary>
    public enum EnemyCue : byte
    {
        None = 0,
        /// <summary>An overhead blow: a glint on the weapon, a ring.</summary>
        Heavy = 1,
        /// <summary>A shove with the shaft or the pommel, at close quarters.</summary>
        Shove = 2,
        /// <summary>A brute's or the boss's slam: a long glint, a low sound.</summary>
        Slam = 3,
        /// <summary>The slam has struck the floor: dust, a thud, the ground shakes.</summary>
        Shock = 4,
        /// <summary>The boss crouches to lunge.</summary>
        Lunge = 5,
        /// <summary>The boss draws back for two sweeps.</summary>
        Sweep = 6,
        /// <summary>The boss roars: its second phase.</summary>
        Roar = 7,
        /// <summary>A brute's slam met nothing: it is stuck for a moment.</summary>
        Stuck = 8,
        /// <summary>An elite at half health flies into a rage.</summary>
        Rage = 9,
    }

    /// <summary>
    /// Where cues go: the host's (or the offline game's) brains raise them, a co-op host sends them
    /// on (NetCharacter), a client raises the same for its copy of the body, and whoever shows
    /// things (FeedbackHub) listens. No state: one event.
    /// </summary>
    public static class EnemyCues
    {
        /// <summary>Whose body, what, and the seconds until it can hurt (0 for what has happened).</summary>
        public static event System.Action<Health, EnemyCue, float> Raised;

        public static int Count { get; private set; }

        public static void Raise(Health who, EnemyCue cue, float seconds)
        {
            if (who == null || cue == EnemyCue.None) return;
            Count++;
            Raised?.Invoke(who, cue, seconds);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            Raised = null;
            Count = 0;
        }
    }

    /// <summary>
    /// What a world with doors tells an enemy that presses (<see cref="SkeletonBrain.Pressure"/>):
    /// whether its target stands in a doorway of its room, and where that doorway opens.
    /// </summary>
    public interface ISkeletonDoorways
    {
        /// <summary>
        /// Is <paramref name="target"/> in (or right at) a doorway of <paramref name="skeleton"/>'s
        /// room? Then <paramref name="mouth"/> is the doorway's middle on the room's side and
        /// <paramref name="inward"/> the way into the room.
        /// </summary>
        bool TargetInDoorway(SkeletonBrain skeleton, Vector3 target, out Vector3 mouth, out Vector3 inward);
    }

    /// <summary>
    /// The group's ways, for an enemy whose <see cref="Pressure"/> row says so («Обычно»,
    /// «Жестоко»; «Спокойно» has none of it, and nothing here runs):
    ///  - turns: at most <see cref="DifficultyRow.Attackers"/> of them attack one target at once
    ///    (one, while the target stands in a doorway); the rest go round it to its sides and back,
    ///    just out of reach, and take their turn when one is free;
    ///  - a swing is aimed where the target will be when it can hurt, not where it is;
    ///  - a target inside a long weapon's head, or body to body, is shoved off with a short thrust
    ///    (the shaft or the pommel; it pushes and stuns a little) or stepped away from at once;
    ///  - nobody stands about with its target in sight for longer than
    ///    <see cref="DifficultyRow.MostIdle"/>;
    ///  - in a doorway the target meets one, and the others wait in the room out of reach.
    /// </summary>
    public partial class SkeletonBrain
    {
        /// <summary>Its row of the difficulty table (<see cref="DifficultyTable.Apply"/>). «Спокойно» by default: as before.</summary>
        public DifficultyRow Pressure = DifficultyTable.Calm;

        /// <summary>Seconds it has stood with its target in sight and near, doing nothing (counted with any row).</summary>
        public float IdleInSight { get; private set; }
        /// <summary>Close shoves it has made (a short thrust at a target inside its reach).</summary>
        public int CloseShoves { get; private set; }
        /// <summary>Times it would have struck but another had the turn.</summary>
        public int WaitedForATurn { get; private set; }
        /// <summary>It has one of the turns at its target just now.</summary>
        public bool HasTurn => _turnOf != null;

        // Metres from the target, beyond its own reach, where one that waits for its turn stands.
        const float TurnWaitMargin = 0.55f;
        // Seconds a turn is kept after the swing has ended, and seconds before the same one takes another.
        const float TurnKeptAfter = 0.35f, TurnAgainAfter = 0.7f;
        // What standing where a friend already stands round the target costs, and within how many degrees.
        const float FlankCost = 0.7f, FlankSpread = 75f;
        // Worth of being behind the target, for one that waits.
        const float BehindWorth = 0.35f;
        // The close shove: metres at which a body-to-body target is shoved, the push, the blow, and seconds between two.
        const float BodyToBody = 0.8f, ShovePush = 5f, ShoveDamage = 4f, ShoveEvery = 0.8f;
        // Seconds after a swing within which a lead of the target's movement is aimed for.
        const float MostLead = 0.6f;

        Health _turnOf;             // whose turn it holds
        float _turnEnds = -1f;      // when the turn it holds runs out (after its swing); < 0 while the swing goes on
        float _turnAgainAt;
        float _closeShoveIn;
        bool _shoving;              // this swing is a close shove
        bool _shoved;               // ... and has pushed
        Vector3 _seenVelocity;

        static readonly Dictionary<Health, List<SkeletonBrain>> s_turns = new Dictionary<Health, List<SkeletonBrain>>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetTurns() => s_turns.Clear();

        bool Presses => Pressure.Presses && Tactical;

        void OnDisable() => GiveUpTurn();
        void OnDestroy() => GiveUpTurn();

        // ------------------------------------------------------------------ turns

        int TurnsAt(Vector3 target)
        {
            int n = Mathf.Max(1, Pressure.Attackers);
            return TargetInADoorway(target, out _, out _) ? 1 : n;
        }

        bool TargetInADoorway(Vector3 target, out Vector3 mouth, out Vector3 inward)
        {
            mouth = inward = Vector3.zero;
            return World is ISkeletonDoorways doors && doors.TargetInDoorway(this, target, out mouth, out inward);
        }

        /// <summary>Takes one of the turns at its target if one is free (or keeps the one it has).</summary>
        bool TakeTurn()
        {
            if (Target == null) return false;
            if (_turnOf == Target) return true;
            GiveUpTurn();
            if (Time.time < _turnAgainAt) return false;
            if (!s_turns.TryGetValue(Target, out var holders)) s_turns[Target] = holders = new List<SkeletonBrain>(4);
            for (int i = holders.Count - 1; i >= 0; i--)
            {
                var h = holders[i];
                if (h == null || !h.isActiveAndEnabled || h._turnOf != Target || h.Target != Target) holders.RemoveAt(i);
            }
            if (holders.Count >= TurnsAt(Target.Ragdoll.Pelvis.position)) return false;
            holders.Add(this);
            _turnOf = Target;
            _turnEnds = -1f;
            return true;
        }

        /// <summary>Is there a turn free at its target, or does it have one?</summary>
        bool TurnFree()
        {
            if (Target == null) return false;
            if (_turnOf == Target) return true;
            if (Time.time < _turnAgainAt) return false;
            if (!s_turns.TryGetValue(Target, out var holders)) return true;
            int held = 0;
            foreach (var h in holders)
                if (h != null && h != this && h.isActiveAndEnabled && h._turnOf == Target && h.Target == Target) held++;
            return held < TurnsAt(Target.Ragdoll.Pelvis.position);
        }

        void GiveUpTurn()
        {
            if (_turnOf == null) return;
            if (s_turns.TryGetValue(_turnOf, out var holders)) holders.Remove(this);
            var whose = _turnOf;
            _turnOf = null;
            _turnEnds = -1f;
            // Its turn again only after the others had theirs: only if others are after the same one.
            _turnAgainAt = MoreAfter(whose) ? Time.time + TurnAgainAfter : 0f;
        }

        /// <summary>Are more enemies after this one than there are turns at it?</summary>
        bool MoreAfter(Health whom)
        {
            if (whom == null) return false;
            int after = 0;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h.IsDead || h == _health || !h.TryGetComponent<SkeletonBrain>(out var b) || !b.isActiveAndEnabled) continue;
                if (b.Target == whom) after++;
            }
            return after >= Mathf.Max(1, Pressure.Attackers);
        }

        /// <summary>Each frame of the Tactical mind: the turn runs out a moment after its swing, or when its target is another.</summary>
        void KeepTurn()
        {
            if (_turnOf == null) return;
            if (_turnOf != Target || !Presses) { GiveUpTurn(); return; }
            bool striking = Phase == SkeletonPhase.WindUp || Phase == SkeletonPhase.Cut || _strike;
            if (striking) _turnEnds = -1f;
            else if (_turnEnds < 0f) _turnEnds = Time.time + TurnKeptAfter;
            else if (Time.time >= _turnEnds) GiveUpTurn();
        }

        // ------------------------------------------------------------------ where the target will be

        /// <summary>Where it aims: where it believes the target is, and with a row that presses, where it will be when the swing can hurt.</summary>
        Vector3 AimAt()
        {
            if (!Presses) return _targetSeenAt;
            float lead;
            if (_arm != null && _arm.IsSwinging && Phase == SkeletonPhase.WindUp)
            {
                var s = _arm.Swing;
                float rate = Mathf.Max(0.1f, s.RateAt(s.Kind, s.Progress) * _arm.SwingSpeed);
                lead = (s.ActiveFrom(s.Kind) - s.Progress) / rate + 0.1f;
            }
            else lead = 0.35f;
            return _targetSeenAt + _seenVelocity * Mathf.Clamp(lead, 0f, MostLead);
        }

        void SeeMovement()
        {
            if (Target == null || Target.Ragdoll == null) return;
            var v = Target.Ragdoll.HorizontalVelocity;
            v.y = 0f;
            // As well as it sees where the target is.
            _seenVelocity = Vector3.Lerp(_seenVelocity, v, Mathf.Lerp(0.5f, 1f, Skill));
        }

        // ------------------------------------------------------------------ thinking, with a row that presses

        /// <summary>Inside a long weapon's head, or body to body: too close for what it holds.</summary>
        float TooCloseFor()
        {
            var w = _arm.Sword;
            if (LongWeapon && w.Stats.HeadStart > 0f) return Tuning.ArmReach + Mathf.Lerp(w.BladeStart, w.Length, w.Stats.HeadStart) - 0.4f;
            return BodyToBody;
        }

        /// <summary>
        /// The group's part of a decision (<see cref="Think"/>), after its own: whether to shove or
        /// step off a target that is too close, to take a turn or wait round the target for one,
        /// and not to stand about.
        /// </summary>
        void ThinkWithTheGroup(Vector3 self, float best, float dt)
        {
            SeeMovement();
            var to = _targetSeenAt - self;
            to.y = 0f;
            float d = to.magnitude;
            var dir = d > 1e-3f ? to / d : Forward();

            // Standing about with its target in sight.
            bool idle = _step == 0 && !_strike && Phase != SkeletonPhase.WindUp && Phase != SkeletonPhase.Cut && d < Tuning.FightDistance;
            if (idle && Pressure.MostIdle > 0f && IdleInSightFor >= Pressure.MostIdle)
            {
                if (TurnFree())
                {
                    Pressing = true;
                    Drive = Mathf.Max(Drive, 0.7f);
                }
                _restless = Tuning.MostRestless * 2f; // and it moves
                IdleInSightFor = 0f;
            }

            // Too close for its weapon: a short shove, or a quick step back.
            bool ghoulish = Tuning.WaitFurther > 0f;
            if (!ghoulish && d < TooCloseFor() && !(_health != null && !_health.PoiseAllowsAttack))
            {
                // No wide cut in here: it would pass behind the target. Only the shove, or a thrust.
                if (_strike && !_shoving && _swing != SwingKind.Thrust) _strike = false;
                if (_closeShoveIn <= 0f && ArmReady() && _arm.Swing.LockLeft <= 0f && _arm.Sword.Stats.CanThrust && !IsDown(Target.Ragdoll) &&
                    Vector3.Angle(Forward(), to) < AttackFacingAngle + 20f && TakeTurn())
                {
                    _strike = true;
                    _swing = SwingKind.Thrust;
                    _shoving = true;
                }
                else if (!_strike)
                {
                    // Straight back, or back and to a side: whichever is open.
                    for (int k = 0; k < 3; k++)
                    {
                        var way = Quaternion.Euler(0f, k == 0 ? 0f : k == 1 ? 40f * _side : -40f * _side, 0f) * -dir;
                        if (Blocked(way, Tuning.StepLength + 0.3f, out _) || !GroundThatWay(way, StepBackProbe)) continue;
                        if (_step == 0 || Vector3.Dot(_stepDir, way) < 0.9f) _sinceTurn = 0f;
                        _step = 5;
                        _stepDir = way;
                        _stepFast = true;
                        break;
                    }
                }
            }
        }

        float IdleInSightFor;

        /// <summary>Counts the seconds it stands with its target in sight and near (for the measurement, and for <see cref="DifficultyRow.MostIdle"/>).</summary>
        void CountIdle(float distance, float dt)
        {
            bool idle = Target != null && distance < 4f && Phase != SkeletonPhase.WindUp && Phase != SkeletonPhase.Cut &&
                        Phase != SkeletonPhase.Down && _ragdoll.HorizontalVelocity.magnitude < 0.3f;
            if (idle)
            {
                IdleInSight += dt;
                IdleInSightFor += dt;
            }
            else IdleInSightFor = 0f;
        }

        /// <summary>What a place costs one that presses, on top of <see cref="Cost"/>: crowding a friend's side of the target, and being in front of it while it waits.</summary>
        float GroupCost(Vector3 place, bool waits)
        {
            float cost = 0f;
            var target = _targetSeenAt;
            var from = place - target;
            from.y = 0f;
            if (from.sqrMagnitude < 1e-4f) return 0f;
            for (int i = 0; i < _seenCount; i++)
            {
                ref var s = ref _seen[i];
                if (s.Foe || s.Down || s.Brain == null || s.Brain.Target != Target) continue;
                var theirs = s.At - target;
                theirs.y = 0f;
                if (theirs.sqrMagnitude > 16f || theirs.sqrMagnitude < 1e-4f) continue;
                float a = Vector3.Angle(from, theirs);
                if (a < FlankSpread) cost += FlankCost * (1f - a / FlankSpread) * (waits ? 1f : 0.5f);
            }
            if (waits)
                for (int i = 0; i < _seenCount; i++)
                {
                    ref var s = ref _seen[i];
                    if (s.Who != Target) continue;
                    float behind = -Vector3.Dot(new Vector3(s.Facing.x, 0f, s.Facing.z).normalized, from.normalized);
                    cost -= BehindWorth * Mathf.Max(0f, behind);
                }
            return cost;
        }

        /// <summary>
        /// With the target in a doorway and no turn of its own: it does not go in after it, but waits in
        /// its room, out of reach of the doorway and to one side of it, facing it. True while it does.
        /// </summary>
        bool HoldBackFromTheDoorway(ref CharacterIntent intent, float dt)
        {
            if (!Presses || HasTurn || Target == null) return false;
            if (!TargetInADoorway(Target.Ragdoll.Pelvis.position, out var mouth, out var inward)) return false;
            if (TurnFree()) return false; // nobody meets it there yet: go
            ReachOf(_arm, out float best, out _);
            var side = Vector3.Cross(Vector3.up, inward) * (_side * (0.9f + 0.25f * (Seed % 3)));
            var hold = mouth + inward * (best + 0.9f) + side;
            var self = _ragdoll.Pelvis.position;
            var to = hold - self;
            to.y = 0f;
            if (to.magnitude > 0.3f)
            {
                var way = Steer(to.normalized, to.magnitude + 0.4f, dt);
                intent.Move = new Vector2(way.x, way.z) * Mathf.Clamp01(to.magnitude * 1.5f);
                WatchForBeingStuck(dt);
            }
            intent.HasAim = true;
            intent.AimPoint = new Vector3(mouth.x, self.y, mouth.z);
            return true;
        }

        // ------------------------------------------------------------------ the close shove

        /// <summary>During a close shove's thrust: once it can hurt, a target still on top of it is pushed off and shaken.</summary>
        void ContinueShove()
        {
            if (!_shoving || _shoved || !_arm.IsSwinging) return;
            if (_arm.Swing.Progress < _arm.Swing.ActiveFrom(SwingKind.Thrust)) return;
            _shoved = true;
            var to = Target.Ragdoll.Pelvis.position - _ragdoll.Pelvis.position;
            to.y = 0f;
            if (to.magnitude > TooCloseFor() + 0.35f || Target.Ragdoll.IsPuppet) return;
            var dir = to.normalized;
            // The whole body is pushed off (its feet find little hold for a moment), and shaken.
            Target.Ragdoll.Shove(dir * ShovePush, 0.5f);
            Target.Ragdoll.Stagger(0.5f);
            // ... and the room it made is used at once: the next blow follows as soon as the arm can.
            _cooldown = 0f;
            Drive = 1f;
            Pressing = true;
            var chest = Target.Ragdoll.Part(BodyPartId.Chest).transform.position;
            float damage = ShoveDamage * (_arm.StrikeBonus > 0f ? _arm.StrikeBonus : 1f);
            Target.ApplyHit(new HitInfo { Part = BodyPartId.Chest, Point = chest, Velocity = dir * ShovePush, Damage = damage, Blunt = damage, Source = HitSource.Shove, Attacker = gameObject });
            CloseShoves++;
        }

        void BeganStriking()
        {
            _shoved = false;
            if (_shoving)
            {
                _closeShoveIn = ShoveEvery;
                EnemyCues.Raise(_health, EnemyCue.Shove, WindUpSeconds(SwingKind.Thrust));
            }
            else if (Presses && _swing == SwingKind.Heavy) EnemyCues.Raise(_health, EnemyCue.Heavy, WindUpSeconds(SwingKind.Heavy));
        }

        /// <summary>Seconds from the start of a swing of this kind to the moment it can hurt, for this enemy's arm as it is.</summary>
        public float WindUpSeconds(SwingKind kind) => _arm != null && _arm.Swing != null ? WindUpOf(_arm.Swing, kind, _arm.SwingSpeed) : 0f;

        /// <summary>Seconds from the start of a swing of this kind to the moment it can hurt (a steady body).</summary>
        public static float WindUpOf(CommittedSwing swing, SwingKind kind, float speed)
        {
            float live = swing.ActiveFrom(kind), p = 0f, t = 0f;
            const float step = 1f / 240f;
            while (p < live && t < 10f)
            {
                p += swing.RateAt(kind, p) * Mathf.Max(0.01f, speed) * step;
                t += step;
            }
            return t;
        }
    }
}
