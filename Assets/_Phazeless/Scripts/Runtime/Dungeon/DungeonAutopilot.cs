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
                if (roundAWall || to.magnitude > (_cutting ? Reach + ReachSlack : Reach))
                {
                    _cutting = false;
                    WalkTowards(ref intent, self, at);
                    return intent;
                }
                intent.HasAim = true;
                intent.AimPoint = new Vector3(at.x, self.y, at.z);
                Cut(ref intent, dt);
                return intent;
            }
            _cutting = false;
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
                if (item == null || !item.Shown || !item.AtRest || !ItemField.IsUseful(this, arm.Loadout, item.Kind) || (armed && !Armours.IsArmour(item.Kind)) || !Run.SamePart(self, item.Center)) continue;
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
