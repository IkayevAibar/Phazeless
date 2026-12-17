using Phazeless.AI;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// Plays the dungeon by itself, through intents only, as a player's input would: for
    /// screenshots and end-to-end checks of the built game (-phazelessAutopilot), not for play.
    /// Fights the nearest awake skeleton it may reach (walks up, holds Attack, cuts from side to
    /// side, as the co-op test bot does), otherwise walks into the next room once its door is
    /// open, and onto the exit once that is open. It finds its way on the dungeon's
    /// <see cref="DungeonNavGrid"/>. It sees the skeletons the way any peer does (living
    /// undead characters in its scene, in a room that is awake), so it also plays on a co-op
    /// client, where the skeletons are the host's and its own body a puppet: there it only
    /// makes the intent (<see cref="ApplyLocally"/> off) and the session sends it.
    /// In an <see cref="OpenField"/> (an AI duel) there is no dungeon: it fights the nearest
    /// living enemy it finds, walking straight at it, and otherwise stands.
    /// With nobody to fight, a friend who is down comes first: it walks up to it and holds the
    /// raise key (<see cref="CharacterIntent.Raise"/>) until it is up (co-op).
    /// Then, with a reward to take in a room it can reach (<see cref="Rewards"/>), it walks to the
    /// altar and takes a card through the same request a person's cards make (it never opens them,
    /// so the game is never stopped for it): healing when low, else the upgrade it likes best, else gear.
    /// <see cref="Careful"/>: it fights as the careful script of the boss's tests does instead of
    /// holding attack.
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    public sealed class DungeonAutopilot : MonoBehaviour, ICharacterIntentSource
    {
        public DungeonRun Run;
        [Tooltip("No dungeon, rooms or walls to mind. Off: without a Run it does nothing.")]
        public bool OpenField;
        [Tooltip("On: apply the intent to this body (offline, a host's own player). Off: only keep it for ConsumeIntent.")]
        public bool ApplyLocally = true;
        [Tooltip("Metres from a skeleton at which it stops and cuts.")]
        public float Reach = 1.5f;

        [Tooltip("With nobody left to fight it picks up one weapon or shield that it does not hold, then something to wear (through ItemHands, as a person would), then goes on.")]
        public bool TakesItems;
        [Tooltip("Seconds it stands before the item first.")]
        public float LooksFor = 1.5f;

        [Tooltip("The run's rewards: it takes one at every altar it can. Null: it takes none.")]
        public RunRewards Rewards;
        [Tooltip("Off: it walks to the altar and waits there, and somebody else chooses (the screenshot tour opens the cards).")]
        public bool AsksForRewards = true;
        [Tooltip("Fight carefully: keep the distance, let the automatic guard work, swing when the enemy has just spent its attack or after a while (the boss tests' careful script). Off: hold attack.")]
        public bool Careful;
        [Tooltip("Careful: seconds it waits for an opening before it swings anyway.")]
        public float Patience = 1.5f;
        [Tooltip("Careful: metres within which it keeps fencing (moving to its own distance) instead of walking up.")]
        public float FenceFrom = 4f;

        /// <summary>Rewards it asked for, and offers it gave up on (could not reach).</summary>
        public int RewardsAsked { get; private set; }
        readonly System.Collections.Generic.HashSet<int> _skipRooms = new System.Collections.Generic.HashSet<int>();
        int _rewardFloor = -1, _rewardRoom = -1;
        float _rewardFor, _rewardStood;

        ItemHands _hands;
        Loadout? _began;
        bool _asked;
        float _looked, _searched;

        ActiveRagdoll _ragdoll;
        Health _health;
        CharacterIntentDriver _driver;
        CharacterIntentAccumulator _pending;
        bool _cutting;
        float _cutTime;
        Vector2 _aim;

        // As BotScript's hunt: the arm's attack starts here; cuts go right, then left, and back.
        const float CutWindup = 0.35f, CutSeconds = 0.6f, ReachSlack = 0.4f;
        static readonly Vector2 CutStartAim = new Vector2(0f, -0.3f);
        static readonly Vector2 CutRight = new Vector2(1f, 0.1f);
        static readonly Vector2 CutLeft = new Vector2(-1f, -0.2f);

        void Awake()
        {
            _ragdoll = GetComponent<ActiveRagdoll>();
            _health = GetComponent<Health>();
            _driver = GetComponent<CharacterIntentDriver>();
            _arm = GetComponent<SwordArmController>();
        }

        SwordArmController _arm;

        /// <summary>
        /// It kicks and dashes now and then (the Committed mode): a kick at an enemy winding up or with
        /// a wall or a hazard behind it, a dash back from a live blow when it is hurt. Off: as before 18 December.
        /// </summary>
        public bool UseMoves = MovesByDefault;
        /// <summary>
        /// The game's -phazelessAutopilot (alone or in co-op) kicks and dashes; tests and the AI duels do not unless they
        /// say so, so the duels and the blade-only checks measure what they always did.
        /// </summary>
        public static bool MovesByDefault;
        /// <summary>Kicks and dashes it asked for.</summary>
        public int KicksAsked { get; private set; }
        public int DashesAsked { get; private set; }
        float _nextMove;

        void TryMoves(ref CharacterIntent intent, Health enemy, Vector3 self, Vector3 to)
        {
            if (!UseMoves || CombatSettings.CurrentMode != CombatMode.Committed || Time.time < _nextMove || enemy == null) return;
            float d = to.magnitude;
            var arm = enemy.GetComponent<SwordArmController>();
            bool windup = arm != null && arm.Swing != null && arm.Swing.WindingUp;
            bool live = arm != null && arm.Swing != null && arm.Swing.IsLive;
            if (d < MoveTuning.KickReach - 0.1f && (windup || SomethingBehind(enemy, to)))
            {
                intent.Kick = true;
                KicksAsked++;
                _nextMove = Time.time + MoveTuning.KickCooldown;
                return;
            }
            if (live && d < 1.7f && _health != null && _health.Current < _health.MaxHealth * 0.5f)
            {
                intent.Dash = true;
                intent.Move = Vector2.zero; // standing: backwards
                intent.Attack = false;
                DashesAsked++;
                _nextMove = Time.time + 1f;
            }
        }

        /// <summary>A wall, a pillar or a hazard within 2.2 m behind the enemy, the way a kick would drive it.</summary>
        bool SomethingBehind(Health enemy, Vector3 to)
        {
            var from = enemy.Ragdoll.Pelvis.position;
            var dir = to.normalized;
            if (Physics.Raycast(from, dir, out var hit, 2.2f, ~0, QueryTriggerInteraction.Ignore) && !Health.TryFind(hit.collider, out _, out _)
                && (hit.rigidbody == null || hit.rigidbody.isKinematic) && hit.collider.GetComponentInParent<ActiveRagdoll>() == null) return true;
            if (Run == null || Run.Nav == null) return false;
            for (float s = 0.6f; s <= 2.2f; s += 0.4f)
                if (Run.Nav.IsHazardAt(new Vector2(from.x + dir.x * s, from.z + dir.z * s))) return true;
            return false;
        }

        void Update()
        {
            var intent = Decide(Time.deltaTime);
            _pending.Add(intent);
            if (!ApplyLocally) return;
            if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
            if (_driver != null) _driver.Apply(in intent, Time.deltaTime);
        }

        public CharacterIntent ConsumeIntent() => _pending.Consume();

        CharacterIntent Decide(float dt)
        {
            var intent = new CharacterIntent();
            if ((!OpenField && (Run == null || Run.Layout == null)) || (_health != null && _health.IsDead) || _ragdoll.IsLimp) { _cutting = false; return intent; }
            var self = _ragdoll.Pelvis.position;

            var enemy = NearestEnemy(self);
            if (enemy != null)
            {
                var at = enemy.Ragdoll.Pelvis.position;
                var to = at - self;
                to.y = 0f;
                bool roundAWall = !OpenField && Run.Nav.TryGetNextWaypoint(Flat(self), Flat(at), out _);
                // (Careful: it keeps its own distance once it fences, as the boss tests' script does; it walks only round walls or from afar.)
                float reach = Careful && _fencing ? FenceFrom : _cutting ? Reach + ReachSlack : Reach;
                if (roundAWall || to.magnitude > reach)
                {
                    _cutting = false;
                    _fencing = false;
                    WalkTowards(ref intent, self, at);
                    return intent;
                }
                intent.HasAim = true;
                intent.AimPoint = new Vector3(at.x, self.y, at.z);
                if (Careful && _arm != null && _arm.Swing != null) Fence(ref intent, enemy, self, dt);
                else Cut(ref intent, dt);
                TryMoves(ref intent, enemy, self, to);
                return intent;
            }
            _cutting = false;
            _fencing = false;
            if (OpenField) return intent;

            var friend = NearestFriendDown(self);
            if (friend != null)
            {
                var at = friend.Ragdoll.Pelvis.position;
                var to = at - self;
                to.y = 0f;
                if (to.magnitude > RaiseFrom)
                {
                    WalkTowards(ref intent, self, at);
                    return intent;
                }
                intent.HasAim = true;
                intent.AimPoint = new Vector3(at.x, self.y, at.z);
                intent.Raise = true;
                return intent;
            }

            if (Rewards != null && GoesForAReward(ref intent, self, dt)) return intent;
            if (TakesItems && GoesForAnItem(ref intent, self, dt)) return intent;

            var layout = Run.Layout;
            Vector3 goal;
            if (Run.ExitOpen) goal = new Vector3(layout.Exit.x, 0f, layout.Exit.y);
            else
            {
                int room = Run.FurthestRoom;
                var r = layout.Rooms[room];
                if (Run.IsCleared(room) && r.ExitDoor >= 0)
                {
                    // On into the next room, a little past its entrance.
                    var door = layout.Doors[r.ExitDoor];
                    var beyond = door.Beyond + Directions.Vector(door.Direction) * 1.5f;
                    goal = new Vector3(beyond.x, 0f, beyond.y);
                }
                else goal = new Vector3(r.Interior.Center.x, 0f, r.Interior.Center.y);
            }
            WalkTowards(ref intent, self, goal);
            return intent;
        }

        /// <summary>True while it is on its way to an item, looks at it or waits to be given it.</summary>
        bool GoesForAnItem(ref CharacterIntent intent, Vector3 self, float dt)
        {
            var field = Run.Items;
            var arm = GetComponent<SwordArmController>();
            if (_hands == null) _hands = GetComponent<ItemHands>();
            if (field == null || arm == null || _hands == null || _searched > 30f) return false;
            // (On a client the weapon it begins with comes from the host a moment after the body: no find of its own.)
            if (!_began.HasValue || !_asked) _began = arm.Loadout;
            bool armed = arm.Loadout != _began.Value; // it has had its one for the hands
            if (armed && !Armour.WornBy(this).Nothing) return false; // and one to wear
            DroppedItem nearest = null;
            float best = float.MaxValue;
            foreach (var item in field.Items)
            {
                if (item == null || !item.Shown || !item.AtRest || item.Remains || !ItemField.IsUseful(this, arm.Loadout, item.Kind) || (armed && !Armours.IsArmour(item.Kind)) || !Run.SamePart(self, item.Center)) continue;
                float d = (item.Center - self).sqrMagnitude;
                if (d < best) { best = d; nearest = item; }
            }
            if (nearest == null) return false;
            _searched += dt;
            // (With its weapon in hand it wants armour only: another weapon may lie nearer.)
            if (_hands.Focus == null || (armed && !Armours.IsArmour(_hands.Focus.Kind)))
            {
                _looked = 0f;
                WalkTowards(ref intent, self, nearest.Center);
                return true;
            }
            intent.HasAim = true;
            intent.AimPoint = new Vector3(_hands.Focus.Center.x, self.y, _hands.Focus.Center.z);
            _looked += dt;
            if (_looked >= LooksFor)
            {
                _asked |= _hands.Take();
                _looked = LooksFor - 0.5f; // again in half a second, if it was not given
            }
            return true;
        }

        // ------------------------------------------------------------------ rewards

        /// <summary>True while it is on its way to an altar with a reward for it, or takes one there.</summary>
        bool GoesForAReward(ref CharacterIntent intent, Vector3 self, float dt)
        {
            if (!Rewards.RewardsOn || Run.Floor != _rewardFloor)
            {
                _rewardFloor = Run.Floor;
                _skipRooms.Clear();
                _rewardRoom = -1;
            }
            if (!Rewards.RewardsOn) return false;
            RunRewards.Offer offer = null;
            foreach (var o in Rewards.Mine.Offers)
            {
                if (!o.Open || o.Pending || _skipRooms.Contains(o.Room) || !Run.IsCleared(o.Room)) continue;
                var at = Rewards.AltarAt(o.Room);
                if (!Run.SamePart(at, self)) continue;
                offer = o;
                break;
            }
            if (offer == null) return false;
            if (offer.Room != _rewardRoom)
            {
                _rewardRoom = offer.Room;
                _rewardFor = _rewardStood = 0f;
            }
            _rewardFor += dt;
            if (_rewardFor > 25f && AsksForRewards)
            {
                // Could not get there: on without it.
                _skipRooms.Add(offer.Room);
                DungeonRun.Log($"autopilot gives up the reward of room={offer.Room}");
                return false;
            }
            var altar = Rewards.AltarAt(offer.Room);
            if (!Rewards.AtAltar(_health, offer.Room, -0.5f))
            {
                _rewardStood = 0f;
                WalkTowards(ref intent, self, altar);
                return true;
            }
            intent.HasAim = true;
            intent.AimPoint = new Vector3(altar.x, self.y, altar.z);
            _rewardStood += dt;
            if (_rewardStood < 0.4f || !AsksForRewards) return true; // it looks at the cards for a moment
            _rewardStood = 0f;
            int card = BestCard(offer);
            if (card < 0)
            {
                _skipRooms.Add(offer.Room); // nothing in it that it may still take
                return false;
            }
            RewardsAsked++;
            var why = Rewards.Ask(offer.Room, card);
            if (why != RewardRefusal.None && why != RewardRefusal.TooFar && why != RewardRefusal.Busy) _skipRooms.Add(offer.Room);
            return true;
        }

        /// <summary>The upgrades it likes, best first.</summary>
        static readonly UpgradeId[] Liked =
        {
            UpgradeId.Vigour, UpgradeId.ToughSkin, UpgradeId.HeavyBoot, UpgradeId.Shards, UpgradeId.HeavyHand, UpgradeId.ThirdDash, UpgradeId.Bloodthirst,
            UpgradeId.SpikeMaster, UpgradeId.BloodOnStone, UpgradeId.Ram, UpgradeId.ShockWave, UpgradeId.Riposte, UpgradeId.SureFeet, UpgradeId.QuickHands,
            UpgradeId.LastPush, UpgradeId.RattleCrates, UpgradeId.Sweep, UpgradeId.Fury,
            UpgradeId.SecondWind, UpgradeId.NoRespite, UpgradeId.SteadyGuard, UpgradeId.Breaker, UpgradeId.HelpingHand, UpgradeId.LightStep,
        };

        int BestCard(RunRewards.Offer offer)
        {
            float hp = _health != null && _health.MaxHealth > 0f ? _health.Current / _health.MaxHealth : 1f;
            int best = -1;
            float bestScore = float.MinValue;
            for (int i = 0; i < offer.Cards.Count; i++)
            {
                var c = offer.Cards[i];
                if (Rewards.Mine.Have.AtLimit(c)) continue;
                float score;
                if (c.Kind == RewardKind.Heal) score = (1f - hp) * 52.5f; // below 60 % of its health: above every upgrade
                else if (c.Kind == RewardKind.Upgrade)
                {
                    int at = System.Array.IndexOf(Liked, c.Upgrade);
                    score = at < 0 ? 1f : 21f - at;
                }
                else
                {
                    var k = c.Item;
                    score = 1.75f * (k == ItemKind.Mail || k == ItemKind.Breastplate || k == ItemKind.Helmet ? 10.5f
                        : k == ItemKind.Mace || k == ItemKind.Axe ? 9.5f
                        : k == ItemKind.Shield ? 8.5f : k == ItemKind.PaddedCoat ? 7.5f : 0.5f); // (the list above grew: the same places among it)
                }
                if (score > bestScore) { bestScore = score; best = i; }
            }
            return best;
        }

        // ------------------------------------------------------------------ the careful way to fight

        // As the boss tests' Duel script: forehand, backhand, forehand, heavy, thrust, over again.
        static readonly SwingKind[] Kinds = { SwingKind.Forehand, SwingKind.Backhand, SwingKind.Forehand, SwingKind.Heavy, SwingKind.Thrust };
        bool _fencing, _attacking;
        int _nextKind, _swingsAt;
        float _waited;

        /// <summary>
        /// Keeps 1.1 to 1.5 m, lets the automatic guard work with Attack up, and swings when the enemy
        /// has just spent its attack or is down, or when nothing has happened for <see cref="Patience"/> s.
        /// </summary>
        void Fence(ref CharacterIntent intent, Health foe, Vector3 self, float dt)
        {
            if (!_fencing)
            {
                _fencing = true;
                _attacking = false;
                _waited = 0f;
            }
            var at = foe.Ragdoll.Pelvis.position;
            var to = at - self;
            to.y = 0f;
            float d = to.magnitude;
            var dir = to / Mathf.Max(d, 1e-3f);
            if (d > 1.5f) intent.Move = new Vector2(dir.x, dir.z) * Mathf.Clamp((d - 1.4f) * 3f, 0.3f, 1f);
            else if (d < 1.1f) intent.Move = new Vector2(-dir.x, -dir.z) * 0.7f;
            _waited += dt;
            var swing = _arm.Swing;
            if (!_attacking)
            {
                var brain = foe.GetComponent<SkeletonBrain>();
                // (On a co-op client the brains are the host's: there it waits for the time alone.)
                bool opening = brain != null && (brain.Phase == SkeletonPhase.Recover || brain.Phase == SkeletonPhase.Down);
                if (d < 1.65f && _health.PoiseAllowsAttack && !foe.Ragdoll.IsLimp && (opening || _waited > Patience))
                {
                    _attacking = true;
                    _waited = 0f;
                    _swingsAt = swing.Count;
                }
            }
            else if ((swing.Count > _swingsAt && (!swing.IsSwinging || swing.Progress >= _arm.SwingRules.FeintUntil + 0.02f)) || (swing.Count == _swingsAt && _waited > 1f))
            {
                _attacking = false;
                _waited = 0f;
                _nextKind++;
            }
            if (!_attacking) return;
            var kind = Kinds[_nextKind % Kinds.Length];
            intent.Attack = true;
            intent.Thrust = kind == SwingKind.Thrust;
            intent.Heavy = kind == SwingKind.Heavy;
            if (kind == SwingKind.Backhand && !_arm.IsSwinging)
                intent.AimPoint = self + _ragdoll.Pelvis.rotation * Quaternion.Euler(0f, 30f, 0f) * Vector3.forward * 2f;
        }

        /// <summary>Metres from a friend who is down at which it stops and raises (RunRules.RaiseRadius is further).</summary>
        const float RaiseFrom = 1.1f;

        Health NearestFriendDown(Vector3 self)
        {
            Health best = null;
            float bestD = float.MaxValue;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h == _health || !h.IsDead || h.Faction != Faction.Players || !h.isActiveAndEnabled || h.gameObject.scene != gameObject.scene) continue;
                var body = h.Ragdoll;
                if (body == null || body.Parts == null || body.Parts.Length == 0) continue;
                var p = body.Pelvis.position;
                if (Run.AreaAt(p) < 0 || !Run.SamePart(p, self)) continue;
                float d = (p - self).sqrMagnitude;
                if (d < bestD) { bestD = d; best = h; }
            }
            return best;
        }

        Health NearestEnemy(Vector3 self)
        {
            Health best = null;
            var side = _health != null ? _health.Faction : Faction.Players;
            float bestD = float.MaxValue;
            var all = CharacterRegistry.All;
            for (int i = 0; i < all.Count; i++)
            {
                var h = all[i];
                if (h == null || h == _health || h.IsDead || !Factions.AreHostile(side, h.Faction) || h.gameObject.scene != gameObject.scene) continue;
                var body = h.Ragdoll;
                if (body == null || body.Parts == null || body.Parts.Length == 0) continue;
                var p = body.Pelvis.position;
                if (!OpenField && (!Run.IsAwake(Run.AreaAt(p)) || !Run.SamePart(p, self))) continue;
                float d = (p - self).sqrMagnitude;
                if (d < bestD) { bestD = d; best = h; }
            }
            return best;
        }

        void WalkTowards(ref CharacterIntent intent, Vector3 self, Vector3 goal)
        {
            var point = !OpenField && Run.Nav.TryGetNextWaypoint(Flat(self), Flat(goal), out var wp) ? new Vector3(wp.x, 0f, wp.y) : goal;
            var to = point - self;
            to.y = 0f;
            if (to.sqrMagnitude < 0.04f) return;
            var dir = to.normalized;
            intent.HasAim = true;
            intent.AimPoint = new Vector3(point.x, self.y, point.z);
            // Held up by something (a friend who is going the other way, a corpse): a step aside, and
            // back a little, as a person would. Two of these once stood for half a minute, caught on each other.
            float dt = Time.deltaTime;
            if (_asideFor > 0f)
            {
                _asideFor -= dt;
                dir = Quaternion.Euler(0f, 115f * _asideTo, 0f) * dir;
            }
            else if ((_walkedFor += dt) >= 1.5f)
            {
                var gone = self - _walkedFrom;
                gone.y = 0f;
                if (gone.magnitude < 0.5f)
                {
                    _asideTo = -_asideTo;
                    _asideFor = 0.8f;
                }
                _walkedFor = 0f;
                _walkedFrom = self;
            }
            intent.Move = new Vector2(dir.x, dir.z);
        }
        float _walkedFor, _asideFor;
        int _asideTo = -1;
        Vector3 _walkedFrom;

        void Cut(ref CharacterIntent intent, float dt)
        {
            if (!_cutting)
            {
                _cutting = true;
                _cutTime = 0f;
                _aim = CutStartAim;
            }
            else _cutTime += dt;
            intent.Attack = true;
            intent.SwingIsWorld = false;
            float t = _cutTime - CutWindup;
            if (t < 0f) return;
            var wanted = (int)(t / CutSeconds) % 2 == 0 ? CutRight : CutLeft;
            intent.SwingDelta = wanted - _aim;
            _aim = wanted;
        }

        static Vector2 Flat(Vector3 v) => new Vector2(v.x, v.z);
    }
}
