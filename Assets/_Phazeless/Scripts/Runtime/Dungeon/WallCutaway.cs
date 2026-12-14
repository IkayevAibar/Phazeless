using System.Collections.Generic;
using Phazeless.CameraRig;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// A standing piece of the dungeon (wall, pillar, door) that the camera may see through:
    /// lowered to <see cref="CutHeight"/> while it stands between the camera and somebody it
    /// should show (<see cref="WallCutaway"/>). Only the look is lowered, by scaling this
    /// object (its pivot is on the floor): the collider stays as tall as ever.
    /// </summary>
    public sealed class CutawayVisual : MonoBehaviour
    {
        static readonly List<CutawayVisual> s_all = new List<CutawayVisual>();
        public static IReadOnlyList<CutawayVisual> All => s_all;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_all.Clear();

        /// <summary>Where the full-height piece stands, in the world (fixed when it was built).</summary>
        public Bounds WorldBounds { get; private set; }
        public float FullHeight { get; private set; }
        public float CutHeight { get; private set; }
        /// <summary>True while it is lowered (or being lowered).</summary>
        public bool IsCut { get; private set; }
        /// <summary>Its present height, between <see cref="CutHeight"/> and <see cref="FullHeight"/>.</summary>
        public float CurrentHeight => Mathf.Lerp(FullHeight, CutHeight, _amount);

        float _amount; // 0 full, 1 cut
        float _lastWanted = float.NegativeInfinity;
        Vector3 _fullScale;
        bool _ready;

        public void Init(Bounds worldBounds, float fullHeight, float cutHeight)
        {
            WorldBounds = worldBounds;
            FullHeight = Mathf.Max(0.01f, fullHeight);
            CutHeight = Mathf.Clamp(cutHeight, 0.01f, FullHeight);
            _fullScale = transform.localScale;
            _ready = true;
        }

        void OnEnable() => s_all.Add(this);
        void OnDisable() => s_all.Remove(this);

        /// <summary>Asked for by the cutaway this frame: stays lowered until it has not been asked for a while.</summary>
        public void Want(float now) => _lastWanted = now;

        public void Tick(float now, float dt, float holdSeconds, float speed)
        {
            if (!_ready) return;
            IsCut = now - _lastWanted <= holdSeconds;
            float goal = IsCut ? 1f : 0f;
            if (Mathf.Approximately(_amount, goal)) return;
            _amount = Mathf.MoveTowards(_amount, goal, dt * speed);
            var s = _fullScale;
            s.y *= CurrentHeight / FullHeight;
            transform.localScale = s;
        }
    }

    /// <summary>
    /// On the camera: walls the top-down camera would see the player through are lowered to a
    /// stub, as are walls hiding another living character near the player, or the floor right
    /// around the player on the camera's side. Geometry only (segments against the pieces' boxes), no physics queries.
    /// Runs after the follow camera has moved.
    /// </summary>
    [DefaultExecutionOrder(100)]
    public sealed class WallCutaway : MonoBehaviour
    {
        [Tooltip("Metres around the followed character within which other characters are kept in view too.")]
        public float OthersWithin = 12f;
        [Tooltip("Metres: the ring of floor around the followed character that is kept in view.")]
        public float RingRadius = 1.5f;
        [Tooltip("Seconds a piece stays lowered after it stopped hiding anything.")]
        public float HoldSeconds = 0.3f;
        [Tooltip("How fast a piece goes down and up again (fraction of its travel per second).")]
        public float Speed = 6f;

        /// <summary>Which other characters near the player are kept in view (null: all). The dungeon keeps those in the player's part of it, not those behind closed doors.</summary>
        public System.Func<Health, bool> KeepInView;

        FollowCamera _follow;
        readonly List<Vector3> _points = new List<Vector3>();

        void LateUpdate()
        {
            if (_follow == null) _follow = GetComponent<FollowCamera>();
            var cam = transform.position;
            _points.Clear();
            var target = _follow != null ? _follow.Target : null;
            if (target != null)
            {
                var t = target.position;
                _points.Add(t);
                _points.Add(t + Vector3.up * 0.7f);
                // The floor on the camera's side of the player (what a wall there would hide); not
                // the far side, where a point beyond a wall would lower that wall for nothing.
                float ground = t.y - 0.9f;
                var toCam = cam - t;
                toCam.y = 0f;
                var towards = toCam.sqrMagnitude > 1e-4f ? toCam.normalized : Vector3.back;
                for (int i = -1; i <= 1; i++)
                {
                    var dir = Quaternion.Euler(0f, 60f * i, 0f) * towards;
                    _points.Add(new Vector3(t.x + dir.x * RingRadius, ground + 0.3f, t.z + dir.z * RingRadius));
                }
                var all = CharacterRegistry.All;
                for (int i = 0; i < all.Count; i++)
                {
                    var h = all[i];
                    // The living only: a wall is not lowered to show a corpse.
                    if (h == null || h.IsDead || h.Ragdoll == null || h.Ragdoll.Parts == null || h.Ragdoll.Parts.Length == 0) continue;
                    if (h.gameObject.scene != gameObject.scene) continue;
                    var p = h.Ragdoll.Pelvis.position;
                    if ((p - t).sqrMagnitude > OthersWithin * OthersWithin) continue;
                    if (KeepInView != null && !KeepInView(h)) continue;
                    _points.Add(p);
                }
            }

            float now = Time.time;
            var visuals = CutawayVisual.All;
            for (int v = 0; v < visuals.Count; v++)
            {
                var piece = visuals[v];
                if (piece.gameObject.scene != gameObject.scene) continue;
                var box = piece.WorldBounds;
                box.Expand(0.2f);
                for (int i = 0; i < _points.Count; i++)
                {
                    if (!SegmentHits(cam, _points[i], box)) continue;
                    piece.Want(now);
                    break;
                }
                piece.Tick(now, Time.deltaTime, HoldSeconds, Speed);
            }
        }

        /// <summary>Does the segment from a to b pass through the box (slab test)?</summary>
        public static bool SegmentHits(Vector3 a, Vector3 b, Bounds box)
        {
            var d = b - a;
            float tMin = 0f, tMax = 1f;
            for (int axis = 0; axis < 3; axis++)
            {
                float origin = a[axis], dir = d[axis], min = box.min[axis], max = box.max[axis];
                if (Mathf.Abs(dir) < 1e-6f)
                {
                    if (origin < min || origin > max) return false;
                    continue;
                }
                float t1 = (min - origin) / dir, t2 = (max - origin) / dir;
                if (t1 > t2) (t1, t2) = (t2, t1);
                tMin = Mathf.Max(tMin, t1);
                tMax = Mathf.Min(tMax, t2);
                if (tMin > tMax) return false;
            }
            return true;
        }
    }
}
