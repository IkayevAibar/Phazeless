using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.AI
{
    /// <summary>
    /// The Tactical mind (<see cref="SkeletonMind"/>), for the Committed combat mode. Whom it goes
    /// for, the way through the dungeon, being down and getting unstuck are the older code's
    /// (SkeletonBrain.cs); what it does within <see cref="SkeletonTuning.FightDistance"/> of its
    /// target is decided here.
    ///
    /// Several times a second it weighs nine places: where it stands, and a step in each of eight
    /// directions. A place costs for bodies near it, for a swing under way that will pass through
    /// it, for being in the opponent's reach and in front of it, for walls, and for a change of
    /// mind; it is worth something for being at the distance its own weapon strikes from. How much
    /// each counts changes with its mood. Nothing here says "circle", "keep your distance" or
    /// "back off": that is what the cheapest step comes to.
    ///
    /// It strikes when the wish to is strong enough: more with the opponent in its reach, much
    /// more while the opponent cannot answer, less when it is shaken. Its drive is spent by
    /// swinging and comes back with time, and it presses and waits by turns.
    ///
    /// It knows only what can be seen: bodies, weapons, swings. <see cref="Skill"/> decides how
    /// late, how exactly, and how much it minds.
    /// </summary>
    public partial class SkeletonBrain
    {
        [Header("The Tactical mind (Committed combat mode)")]
        [Tooltip("Taken from the settings when the component awakes.")]
        public SkeletonMind Mind;
        [Range(0f, 1f)] public float Skill = 0.5f;
        [Tooltip("This skeleton's own copy.")]
        public SkeletonTuning Tuning;

        /// <summary>It is in a spell of pressing the attack, not waiting for its moment.</summary>
        public bool Pressing { get; private set; }
        /// <summary>0..1: spent by swinging, comes back with time.</summary>
        public float Drive { get; private set; } = 0.6f;
        /// <summary>Swings it called off because the target had got out of reach.</summary>
        public int CalledOff { get; private set; }
        /// <summary>Times it would have struck but for a friend in the way.</summary>
        public int HeldForAFriend { get; private set; }

        /// <summary>Another character, as this one sees it now.</summary>
        struct Seen
        {
            public Health Who;
            /// <summary>Its mind, if it is an enemy (whom it is after: <see cref="GroupCost"/>).</summary>
            public SkeletonBrain Brain;
            public Vector3 At;
            public Vector3 Facing;
            public bool Foe;
            public bool Down;
            /// <summary>Cannot answer for the moment: thrown back, past its swing, or getting its breath.</summary>
            public bool Open;
            public float Reach;
            /// <summary>A friend in the middle of a swing.</summary>
            public bool Striking;
            // A swing it has recognised as one.
            public bool Swinging;
            public SwingKind Kind;
            public float Progress, Rate, LiveFrom, LiveUntil, Yaw;
        }

        readonly Seen[] _seen = new Seen[8];
        int _seenCount;
        Vector3 _targetSeenAt;      // where it believes its target to be
        Health _targetSeen;
        float _thinkIn;             // seconds until the next decision
        int _step;                  // what it is doing: 0 stands, 1..8 walks (45 degrees apart, 1 is towards the target)
        Vector3 _stepDir;
        bool _stepFast;
        float _restless;            // what standing still costs it just now
        int _side;                  // -1 or 1: the way round it likes a little better
        float _sinceTurn;           // seconds since it last changed direction
        float _waited;              // seconds it has waited
        float _waitFor;
        bool _strike;               // decided to; the next frame in which the arm is ready begins it
        SwingKind _answer;          // the swing its last parry was against: the weapon is on that side now
        bool _waitsForTurn;         // pressing, and the turns at its target are others'
        Health _struckDown;         // the knocked-down target that has had its blow

        /// <summary>It really thinks this way: the FreeAim combat mode has the Scripted mind only.</summary>
        public bool Tactical => Mind == SkeletonMind.Tactical && CommittedArm;

        void AwakeTactics()
        {
            Tuning = CombatSettings.Active.Skeletons.Clone();
            Mind = SkeletonTuning.CurrentMind;
            Skill = SkeletonTuning.CurrentSkill;
        }

        /// <summary>The arm parries by the same rules as a player's; what skill decides is how soon a swing is seen for what it is.</summary>
        void SetParry()
        {
            _arm.ParryChance = Tuning.Parries ? 1f : 0f;
            _arm.ParryLate = Tuning.ParryLateAtZero * (1f - Skill);
            _arm.ParryLateSpread = Tuning.ParryLateSpread * (1f - Skill);
        }

        /// <summary>Where a weapon does most, and how far it goes at all, from its wielder's middle.</summary>
        void ReachOf(SwordArmController arm, out float best, out float furthest)
        {
            best = Tuning.ArmReach + arm.Sword.BestAt;
            furthest = Tuning.ArmReach + arm.Sword.Length;
        }

        void ForgetTheFight()
        {
            _step = 0;
            _strike = false;
            _thinkIn = 0f;
            _targetSeen = null;
            GiveUpTurn();
            ForgetMoves();
        }

        // ------------------------------------------------------------------ each frame

        /// <summary>Moving, and striking, near the target. False: too far off, the older way of getting there applies.</summary>
        bool Fight(ref CharacterIntent intent, Vector3 dir, float distance, float dt)
        {
            if (Elite != EliteTrait.None) KeepUpTheElite(dt);
            if (Drive < 1f) Drive = Mathf.Min(1f, Drive + Tuning.DrivePerSecond * (Presses ? 1.5f : 1f) * Steadiness() * dt);
            if (_arm.Parrying != SwingKind.None) _answer = _arm.Parrying;
            CountIdle(distance, dt);
            if (Presses)
            {
                KeepTurn();
                _closeShoveIn -= dt;
            }
            if (distance > Tuning.FightDistance)
            {
                ForgetTheFight();
                return false;
            }
            // Wedged, or with a wall between: the older code has ways out of that.
            if (_sidestepTime > 0f) return false;
            if (World != null && World.TryGetWaypoint(this, _ragdoll.Pelvis.position, Target.Ragdoll.Pelvis.position, out _)) return false;
            // The target in a doorway, and the turn there is another's: it waits in the room (see Move).
            if (Presses && !HasTurn && TargetInADoorway(Target.Ragdoll.Pelvis.position, out _, out _) && !TurnFree()) return false;

            _sinceTurn += dt;
            _thinkIn -= dt;
            if (_thinkIn <= 0f)
            {
                _thinkIn = Mathf.Max(_thinkIn + Tuning.ThinkEvery, 0f);
                Think();
            }
            var aim = AimAt();
            intent.AimPoint = new Vector3(aim.x, _ragdoll.Pelvis.position.y, aim.z);
            if (_step == 0)
            {
                _stuckTime = 0f;
                return true;
            }
            intent.Move = new Vector2(_stepDir.x, _stepDir.z) * (_stepFast ? 1f : 0.7f);
            intent.Run = _stepFast && (Skill > 0.4f || Tuning.Runs || (Presses && _step == 5)); // (pressing, it gets off a target that is too close at a run)
            WatchForBeingStuck(dt);
            return true;
        }

        // ------------------------------------------------------------------ thinking

        float Steadiness() => _health == null ? 1f : _health.Poise;

        void Think()
        {
            Look();
            ReachOf(_arm, out float best, out float furthest);
            var self = _ragdoll.Pelvis.position;
            self.y = 0f;

            float steady = Steadiness();
            float wish = Mathf.Lerp(Tuning.ShakenWish, 1f, steady * steady);
            float caution = (0.7f + 0.6f * Skill) * Mathf.Lerp(Tuning.ShakenCaution, 1f, steady);
            if (_arm.GuardBroken) caution *= 1.6f;
            PressOrWait(Tuning.ThinkEvery, steady);

            bool open = false, down = false;
            for (int i = 0; i < _seenCount; i++)
            {
                if (_seen[i].Who != Target) continue;
                open = _seen[i].Open || _seen[i].Down;
                down = _seen[i].Down;
            }
            if (!down) _struckDown = null;

            float danger = DangerAt(self);
            // Between two spells of pressing some kinds keep well away.
            bool away = Tuning.WaitFurther > 0f && !Pressing && !open;
            // With a row that presses: one that has no turn at its target waits just out of its reach, round its side.
            _waitsForTurn = Presses && !TurnFree();
            float stand = away ? best + Tuning.WaitFurther : best;
            if (_waitsForTurn && !away) stand = Mathf.Max(stand, NearestFoeReach() + TurnWaitMargin);
            ChooseStep(self, stand, caution, wish, open, danger, away);
            _shoving = false;
            _strike = WantsToStrike(self, best, furthest, wish, caution, open, down, danger);
            if (Presses) ThinkWithTheGroup(self, best, Tuning.ThinkEvery);
        }

        void PressOrWait(float dt, float steady)
        {
            if ((_health != null && !_health.PoiseAllowsAttack) || Drive < Tuning.TiredAt)
            {
                Pressing = false;
                return;
            }
            if (Pressing) return;
            if (_waitFor <= 0f) _waitFor = Tuning.LongestWait * (Presses ? 0.35f : 1f) * (0.25f + 0.75f * Random01());
            _waited += dt * steady;
            if (_waited < _waitFor) return;
            Pressing = true;
            _waited = 0f;
            _waitFor = 0f;
        }

        /// <summary>Takes in who is about, as far as its skill lets it.</summary>
        void Look()
        {
            if (_targetSeen != Target || Random01() < Mathf.Lerp(Tuning.NoticeAtZero, 1f, Skill))
            {
                var now = Target.Ragdoll.Pelvis.position;
                // A glance does not put everything right at once.
                float old = _targetSeen == Target ? 0.5f * (1f - Skill * Skill) : 0f;
                _targetSeenAt = Vector3.Lerp(now, _targetSeenAt, old);
                _targetSeen = Target;
            }
            if (Presses) SeeMovement();

            var self = _ragdoll.Pelvis.position;
            float seenFrom = Mathf.Lerp(Tuning.SwingSeenAtZero, Tuning.SwingSeenAtOne, Skill);
            _seenCount = 0;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count && _seenCount < _seen.Length; i++)
            {
                var other = all[i];
                if (other == null || other == _health || other.IsDead || other.gameObject.scene != gameObject.scene) continue;
                var body = other.Ragdoll;
                if (body == null || body.Parts == null || body.Parts.Length == 0) continue;
                var at = other == Target ? _targetSeenAt : body.Pelvis.position;
                var to = at - self;
                to.y = 0f;
                if (to.sqrMagnitude > 16f && other != Target) continue;
                at.y = 0f;
                var seen = new Seen
                {
                    Who = other, Brain = Presses && other.TryGetComponent<SkeletonBrain>(out var mind) ? mind : null, At = at, Facing = body.Pelvis.rotation * Vector3.forward,
                    Foe = Factions.AreHostile(_health.Faction, other.Faction), Down = IsDown(body),
                };
                if (other.TryGetComponent<SwordArmController>(out var arm) && arm.Swing != null && arm.Sword != null)
                {
                    if (seen.Foe) SeeArm(ref seen, arm, seenFrom);
                    else seen.Striking = arm.IsSwinging && arm.Swing.Progress < arm.SwingRules.FollowThroughFrom;
                }
                _seen[_seenCount++] = seen;
            }
        }

        void SeeArm(ref Seen seen, SwordArmController arm, float seenFrom)
        {
            ReachOf(arm, out _, out seen.Reach);
            var swing = arm.Swing;
            seen.Open = arm.Sword.IsRebounding || (swing.IsSwinging ? swing.Progress > arm.SwingRules.FollowThroughFrom : swing.LockLeft > 0.1f);
            if (!swing.IsSwinging || swing.Progress < seenFrom || seen.Down) return;
            seen.Swinging = true;
            seen.Kind = swing.Kind;
            seen.Progress = swing.Progress;
            seen.Rate = swing.RateAt(swing.Kind, swing.Progress) * arm.SwingSpeed;
            seen.LiveFrom = swing.ActiveFrom(swing.Kind);
            seen.LiveUntil = arm.SwingRules.FollowThroughFrom;
            seen.Yaw = arm.SwingYaw;
        }

        // ------------------------------------------------------------------ where to step

        /// <summary>How surely a swing under way will pass through this place: 0..1, more with several at once.</summary>
        float DangerAt(Vector3 place)
        {
            float danger = 0f;
            for (int i = 0; i < _seenCount; i++)
            {
                ref var s = ref _seen[i];
                if (!s.Swinging) continue;
                var to = place - s.At;
                to.y = 0f;
                float d = to.magnitude;
                if (d > s.Reach + 0.15f) continue;
                float side = d < 0.05f ? 0f : Mathf.DeltaAngle(s.Yaw, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg); // + to its right
                if (s.Kind == SwingKind.Thrust || s.Kind == SwingKind.Heavy)
                {
                    if (s.Progress > s.LiveUntil - 0.05f) continue;
                    float off = Mathf.Abs(side);
                    danger += off < 25f ? 1f : off < 50f ? 1f - (off - 25f) / 25f : 0f;
                    continue;
                }
                // A cut goes from one side to the other: when is it here?
                float along = s.Kind == SwingKind.Forehand ? (95f - side) / 160f : (95f + side) / 160f;
                if (along < 0f || along > 1f) continue;
                float here = Mathf.Lerp(s.LiveFrom, s.LiveUntil, along);
                if (s.Progress > here + 0.05f) continue; // it has passed
                float seconds = (here - s.Progress) / Mathf.Max(0.1f, s.Rate);
                danger += 1f - 0.5f * Mathf.Clamp01(seconds / 0.9f);
            }
            return danger;
        }

        void ChooseStep(Vector3 self, float best, float caution, float wish, bool open, float dangerHere, bool away)
        {
            var to = _targetSeenAt - self;
            to.y = 0f;
            var dir = to.sqrMagnitude > 1e-4f ? to.normalized : Forward();
            float approach = (Pressing || open ? Tuning.ApproachPressing : Tuning.ApproachWaiting) * wish;
            // Something solid where its own swing has to pass: rather a little round it than where it stands.
            // (With a long weapon there is seldom room to both sides in here: it thrusts or strikes from above instead, see NoRoomToSwing.)
            int round = _circleTime < CirclePatience && !LongWeapon ? RoomForTheCut(dir, to.magnitude) : 0;
            _circleTime = round != 0 ? _circleTime + Tuning.ThinkEvery : 0f;

            if (_side == 0) _side = Random01() < 0.5f ? -1 : 1;
            if (Pressing) _restless = 0f;
            else _restless = Mathf.Clamp(_restless + (_step == 0 ? Tuning.RestlessPerSecond : -0.3f * Tuning.RestlessPerSecond) * Tuning.ThinkEvery, 0f, Tuning.MostRestless);
            // (One that waits for its turn keeps on the move round the target: it does not stand and watch.)
            float standing = Cost(self, self, best, approach, caution) + _restless + (round != 0 ? 0.6f : 0f) + (_waitsForTurn ? 0.35f : 0f);
            float cheapest = float.PositiveInfinity;
            int choice = 0;
            var choiceDir = Vector3.zero;
            float fresh = _step == 0 ? 0f : Tuning.ChangeOfMind * Mathf.Lerp(1f, 0.25f, _sinceTurn / 0.5f);
            for (int k = 1; k <= 8; k++)
            {
                var way = Quaternion.Euler(0f, 45f * (k - 1), 0f) * dir;
                float cost = Cost(self, self + way * Tuning.StepLength, best, approach, caution) + Tuning.Effort;
                if (k != _step) cost += fresh;
                if (k > 5 == _side > 0) cost += 0.02f;
                if (round != 0 && (round > 0 ? k == 2 || k == 3 : k == 7 || k == 8)) cost -= 0.5f;
                if (cost >= cheapest) continue;
                // The dear part last, and only for what might win: is there room, and ground?
                if (Blocked(way, Tuning.StepLength + 0.3f, out _)) cost += Tuning.Wall;
                if (cost >= cheapest || !GroundThatWay(way, StepBackProbe)) continue;
                cheapest = cost;
                choice = k;
                choiceDir = way;
            }
            // It takes something to get it going, and once it walks it walks a little: no fidgeting.
            if (choice != 0 && cheapest > standing + (_step == 0 ? -Tuning.WorthMoving : 0.04f)) choice = 0;
            if (choice != _step) _sinceTurn = 0f;
            _step = choice;
            _stepDir = choiceDir;
            // In a hurry: out of the way of something, or after a target that leaves.
            _stepFast = choice != 0 && (dangerHere > 0.4f || (Pressing && to.magnitude > best + 0.8f) || (away && to.magnitude < best - 0.4f));
        }

        float Cost(Vector3 self, Vector3 place, float best, float approach, float caution)
        {
            float cost = 0f;
            for (int i = 0; i < _seenCount; i++)
            {
                ref var s = ref _seen[i];
                if (s.Down) continue;
                var to = place - s.At;
                to.y = 0f;
                float d = to.magnitude;
                float space = s.Foe ? Tuning.FoeSpace : Tuning.FriendSpace;
                if (d < space)
                {
                    float k = 1f - d / space;
                    cost += Tuning.Crowding * 3f * k * (2f - k) * (s.Foe ? 1f : 0.6f);
                }
                if (!s.Foe || s.Reach <= 0f || s.Open) continue;
                // Where it could be struck from, if the other chose to; right in front of it is the worst of that.
                float within = Mathf.Clamp01((s.Reach + Tuning.WaitingMargin - d) / (Tuning.WaitingMargin + 0.25f));
                if (within <= 0f) continue;
                // (Not of the one it presses: it has made up its mind to go in. What that one swings is another matter.)
                if (Pressing && s.Who == Target) continue;
                cost += Tuning.InTheirReach * caution * within;
                // Judged by where this way leads to, not by one step of it: round the other that is what counts.
                var later = to + 2f * (place - self);
                float front = Vector3.Dot(s.Facing, later.normalized);
                if (front > 0f) cost += Tuning.InFrontOfThem * caution * within * front * front;
            }
            cost += Tuning.Threat * caution * DangerAt(place);
            if (Presses) cost += GroupCost(place, _waitsForTurn);

            var toTarget = place - _targetSeenAt;
            toTarget.y = 0f;
            float off = toTarget.magnitude - best;
            float worth = off >= 0f ? 1f - Mathf.Max(0f, off - 0.08f) / 1.6f : 1f - 1.6f * Mathf.Clamp01(-off / best);
            return cost - approach * worth;
        }

        // ------------------------------------------------------------------ striking

        bool WantsToStrike(Vector3 self, float best, float furthest, float wish, float caution, bool open, bool down, float danger)
        {
            if (!ArmReady() || _arm.Swing.LockLeft > 0f || (_health != null && !_health.PoiseAllowsAttack)) return false;
            var to = _targetSeenAt - self;
            to.y = 0f;
            float d = to.magnitude;
            if (Vector3.Angle(Forward(), to) > AttackFacingAngle) return false;
            // Pressing: where the target will be counts too (one that walks into its reach is met there).
            if (Presses)
            {
                var then = AimAt() - self;
                then.y = 0f;
                d = Mathf.Min(d, then.magnitude);
            }
            // One blow for somebody who lies there, then it lets it get up; and whoever is getting up,
            // or has just come back to life, has its time on its feet.
            bool lies = down && Target.Ragdoll.IsLimp;
            if (lies && _struckDown == Target) return false;
            if (!lies && OnItsFeetFor(Target) < GetUpGrace) return false;

            // Where it likes to stand it can strike from, whatever the weapon.
            float far = Mathf.Max(furthest - 0.1f, best + 0.15f) + Tuning.ReachError * (1f - Skill);
            float near = d <= far ? 1f : Mathf.Clamp01(1f - (d - far) / 0.15f);
            float chance = near * (Pressing ? 1f : Tuning.WaitingWish) * (0.35f + 0.65f * Drive) * wish;
            // With the target inside the head of a long weapon it makes room first, rather than strike with the shaft.
            if (LongWeapon && _arm.Sword.Stats.HeadStart > 0f && d < Tuning.ArmReach + Mathf.Lerp(_arm.Sword.BladeStart, _arm.Sword.Length, _arm.Sword.Stats.HeadStart) - 0.45f) chance *= 0.6f;
            if (open) chance *= Tuning.OpeningFactor + Tuning.OpeningSkill * Skill;
            for (int i = 0; i < _seenCount && !Presses; i++) // (pressing, turns decide who strikes together)
                if (_seen[i].Striking)
                {
                    chance *= Tuning.WhileAFriendStrikes;
                    break;
                }
            chance -= 0.45f * caution * danger;
            if (chance < Tuning.StrikeAt) return false;
            if (_circleTime > 0f && _circleTime < CirclePatience) return false; // no room for the swing: it is looking for some
            if (!ChooseTheSwing(to, d, best, far, open, lies)) return false;
            if (Presses && !TakeTurn())
            {
                WaitedForATurn++;
                return false;
            }
            return true;
        }

        /// <summary>False: every swing it could make would go through a friend.</summary>
        bool ChooseTheSwing(Vector3 to, float d, float best, float far, bool open, bool down)
        {
            bool cuts = !FriendWithin(to, Tuning.FriendInTheWay, far);
            bool narrow = cuts && LongWeapon && NoRoomToSwing(to.normalized);
            if (!cuts && FriendWithin(to, Tuning.FriendInTheWayNarrow, far))
            {
                HeldForAFriend++;
                return false;
            }
            bool thrusts = _arm.Sword.Stats.CanThrust && !down;
            float r = Random01();
            if (!cuts || narrow)
            {
                // Past a friend: only what goes straight.
                _swing = thrusts && r < (_arm.Sword.Stats.ThrustOften > 1f ? 0.85f : 0.6f) ? SwingKind.Thrust : SwingKind.Heavy;
                return true;
            }
            float heavy = down ? 1f : open ? 2f * Tuning.HeavyShare : Tuning.HeavyShare;
            float thrust = !thrusts ? 0f : d > best + 0.2f ? 2f * Tuning.ThrustShare : Tuning.ThrustShare;
            heavy = Mathf.Min(heavy * _arm.Sword.Stats.HeavyOften, 1f);
            thrust = Mathf.Min(thrust * _arm.Sword.Stats.ThrustOften, 0.85f);
            if (r < heavy) _swing = SwingKind.Heavy;
            else if (r < heavy + thrust) _swing = SwingKind.Thrust;
            // From the side its weapon is on after the last parry; else as it comes.
            else if (_answer == SwingKind.Forehand) _swing = SwingKind.Backhand;
            else if (_answer == SwingKind.Backhand) _swing = SwingKind.Forehand;
            else _swing = Random01() < 0.55f ? SwingKind.Forehand : SwingKind.Backhand;
            return true;
        }

        /// <summary>How far the nearest foe's weapon reaches (its target's, mostly): where one that waits stands just beyond.</summary>
        float NearestFoeReach()
        {
            float reach = 0f, nearest = float.PositiveInfinity;
            var self = _ragdoll.Pelvis.position;
            for (int i = 0; i < _seenCount; i++)
            {
                if (!_seen[i].Foe) continue;
                var to = _seen[i].At - self;
                to.y = 0f;
                if (to.sqrMagnitude >= nearest) continue;
                nearest = to.sqrMagnitude;
                reach = _seen[i].Reach;
            }
            return reach > 0f ? reach : 1.6f;
        }

        bool LongWeapon => _arm.Sword.Spec != null && _arm.Sword.Spec.IsLong;

        /// <summary>A wall or a pillar where a long weapon would go round, to either side, at the height it goes round at.</summary>
        bool NoRoomToSwing(Vector3 dir)
        {
            ReachOf(_arm, out _, out float reach);
            for (int side = -1; side <= 1; side += 2)
                foreach (float angle in SweepAngles)
                {
                    var turned = Quaternion.Euler(0f, angle * side, 0f) * dir;
                    if (Probe(turned, (angle > 75f ? 0.7f : 0.85f) * reach - SweepRadius, SwordLineHeight, SweepRadius, false, out _)) return true;
                }
            return false;
        }

        bool FriendWithin(Vector3 to, float degrees, float reach)
        {
            var self = _ragdoll.Pelvis.position;
            for (int i = 0; i < _seenCount; i++)
            {
                if (_seen[i].Foe) continue;
                var friend = _seen[i].At - self;
                friend.y = 0f;
                if (friend.magnitude < reach && Vector3.Angle(friend, to) < degrees) return true;
            }
            return false;
        }

        /// <summary>The swing it decided on begins. Its feet go on.</summary>
        void Strike(ref CharacterIntent intent)
        {
            _strike = false;
            Phase = SkeletonPhase.WindUp;
            _phaseTime = 0f;
            AttacksStarted++;
            _swingCount = _arm.Swing.Count;
            Drive = Mathf.Max(0f, Drive - Tuning.DrivePerSwing * (0.7f + 0.6f * Random01()));
            _answer = SwingKind.None;
            if (IsDown(Target.Ragdoll)) _struckDown = Target;
            HoldSwing(ref intent);
            BeganStriking();
        }

        void ContinueStrike(ref CharacterIntent intent, Vector3 dir, float dt)
        {
            _phaseTime += dt;
            bool begun = _arm.Swing.Count != _swingCount, swinging = begun && _arm.IsSwinging;
            if ((begun && !swinging) || (!begun && _phaseTime > WindUpPatience))
            {
                EndAttack(0f);
                Phase = SkeletonPhase.Recover;
                return;
            }
            float progress = swinging ? _arm.Swing.Progress : 0f;
            if (Phase == SkeletonPhase.WindUp && swinging && progress >= _arm.Swing.ActiveFrom(_arm.Swing.Kind))
            {
                Phase = SkeletonPhase.Cut;
                CutsMade++;
            }
            ReachOf(_arm, out float best, out float furthest);
            _thinkIn -= dt;
            if (_thinkIn <= 0f)
            {
                _thinkIn = Mathf.Max(_thinkIn + Tuning.ThinkEvery, 0f);
                Look();
            }
            // The target has gone: no use in going on with it. (Seen by those who see such things.)
            var to = _targetSeenAt - _ragdoll.Pelvis.position;
            to.y = 0f;
            if (Phase == SkeletonPhase.WindUp && to.magnitude > furthest + 0.4f && Skill > 0.3f)
            {
                CalledOff++;
                EndAttack(0f);
                Phase = SkeletonPhase.Recover;
                return;
            }
            var aim = AimAt();
            intent.AimPoint = new Vector3(aim.x, _ragdoll.Pelvis.position.y, aim.z);
            if (progress < _arm.SwingRules.FeintUntil) HoldSwing(ref intent);
            if (Presses) ContinueShove();

            // Into it while there is way to go, and not on top of it: a step with the blow.
            if (progress >= _arm.SwingRules.FollowThroughFrom) return;
            if (to.magnitude > best + 0.05f && GroundThatWay(dir, StepBackProbe)) intent.Move = new Vector2(dir.x, dir.z) * 0.7f;
            else if (to.magnitude < best - 0.35f && GroundThatWay(-dir, StepBackProbe)) intent.Move = new Vector2(-dir.x, -dir.z) * 0.5f;
        }
    }
}
