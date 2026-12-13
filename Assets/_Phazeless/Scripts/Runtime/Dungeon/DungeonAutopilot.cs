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
    /// <see cref="DungeonNavGrid"/>.
    /// </summary>
    [RequireComponent(typeof(ActiveRagdoll))]
    public sealed class DungeonAutopilot : MonoBehaviour
    {
        public DungeonRun Run;
        [Tooltip("Metres from a skeleton at which it stops and cuts.")]
        public float Reach = 1.5f;

        ActiveRagdoll _ragdoll;
        Health _health;
        CharacterIntentDriver _driver;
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
            if (_driver == null) _driver = GetComponent<CharacterIntentDriver>();
            if (_driver != null) _driver.Apply(in intent, Time.deltaTime);
        }

        CharacterIntent Decide(float dt)
        {
            var intent = new CharacterIntent();
            if (Run == null || Run.Layout == null || (_health != null && _health.IsDead) || _ragdoll.IsLimp) { _cutting = false; return intent; }
            var self = _ragdoll.Pelvis.position;

            var enemy = NearestEnemy(self);
            if (enemy != null)
            {
                var at = enemy.GetComponent<ActiveRagdoll>().Pelvis.position;
                var to = at - self;
                to.y = 0f;
                bool roundAWall = Run.Nav.TryGetNextWaypoint(Flat(self), Flat(at), out _);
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

        SkeletonBrain NearestEnemy(Vector3 self)
        {
            SkeletonBrain best = null;
            float bestD = float.MaxValue;
            var lists = Run.Skeletons;
            for (int r = 0; r < lists.Count; r++)
            {
                if (!Run.IsAwake(r)) continue;
                foreach (var s in lists[r])
                {
                    if (s == null || s.GetComponent<Health>().IsDead) continue;
                    var p = s.GetComponent<ActiveRagdoll>().Pelvis.position;
                    if (!Run.SamePart(p, self)) continue;
                    float d = (p - self).sqrMagnitude;
                    if (d < bestD) { bestD = d; best = s; }
                }
            }
            return best;
        }

        void WalkTowards(ref CharacterIntent intent, Vector3 self, Vector3 goal)
        {
            var point = Run.Nav.TryGetNextWaypoint(Flat(self), Flat(goal), out var wp) ? new Vector3(wp.x, 0f, wp.y) : goal;
            var to = point - self;
            to.y = 0f;
            if (to.sqrMagnitude < 0.04f) return;
            var dir = to.normalized;
            intent.Move = new Vector2(dir.x, dir.z);
            intent.HasAim = true;
            intent.AimPoint = new Vector3(point.x, self.y, point.z);
        }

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
