using UnityEngine;

namespace Phazeless.Dungeon
{
    /// <summary>
    /// The door between two rooms: a solid leaf in the doorway while closed; opening, it sinks
    /// into the floor in <see cref="OpenSeconds"/>, so the way through is plain to see from the
    /// top-down camera. Its state changes only through <see cref="SetOpen"/> (one place for
    /// whoever decides it: the dungeon offline, the host in a co-op session).
    /// The leaf is a kinematic body moved by MovePosition, so bodies in its way are pushed
    /// rather than passed through.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DungeonDoor : MonoBehaviour
    {
        public const float OpenSeconds = 0.9f;

        /// <summary>Index of this door in its layout (door i joins room i and room i + 1).</summary>
        public int Index { get; private set; }
        /// <summary>The state asked for: true from the moment <see cref="SetOpen"/>(true) is called, even while the leaf is still sinking.</summary>
        public bool IsOpen { get; private set; }
        /// <summary>0: closed, standing in the doorway; 1: open, sunk out of the way.</summary>
        public float Openness { get; private set; }
        /// <summary>Called with the new state whenever <see cref="IsOpen"/> changes.</summary>
        public event System.Action<DungeonDoor, bool> Changed;
        /// <summary>
        /// True once the leaf is all the way down (<see cref="Openness"/> 1): only then can one
        /// walk through. Path finding and "the same part of the dungeon" go by this, not by
        /// <see cref="IsOpen"/>, which is true from the moment the door starts to sink.
        /// </summary>
        public bool IsPassable => Openness >= 1f;
        /// <summary>Called whenever <see cref="IsPassable"/> changes.</summary>
        public event System.Action<DungeonDoor, bool> PassableChanged;
        bool _wasPassable;

        void CheckPassable()
        {
            bool passable = IsPassable;
            if (passable == _wasPassable) return;
            _wasPassable = passable;
            PassableChanged?.Invoke(this, passable);
        }

        Rigidbody _body;
        Vector3 _closedPosition;
        float _travel;

        /// <summary>Called by the builder once the leaf (with its collider and kinematic body) is in place, closed.</summary>
        public void Init(int index, Rigidbody body, float travel)
        {
            Index = index;
            _body = body;
            _closedPosition = body.position;
            _travel = travel;
        }

        /// <summary>
        /// Open or close the door. <paramref name="immediately"/>: in this very frame, without
        /// the leaf's movement (for a door that is open from the start, or a state that arrives
        /// late). Physics.SyncTransforms is called, so queries see it at once.
        /// </summary>
        public void SetOpen(bool open, bool immediately = false)
        {
            bool changed = open != IsOpen;
            IsOpen = open;
            if (immediately)
            {
                Openness = open ? 1f : 0f;
                Place();
            }
            if (changed) Changed?.Invoke(this, open);
            CheckPassable();
        }

        void Place()
        {
            if (_body == null) return;
            var p = _closedPosition + Vector3.down * (_travel * Openness);
            _body.transform.position = p;
            _body.position = p;
            // Fully open, the leaf is out of the world altogether (it is under the floor anyway).
            var col = _body.GetComponent<Collider>();
            if (col != null) col.enabled = Openness < 1f;
            Physics.SyncTransforms();
        }

        /// <summary>
        /// A display of another peer's door (a co-op client): the leaf is moved by its transform
        /// every frame instead of by the physics step, so it moves even where nothing simulates.
        /// </summary>
        public bool Display { get; set; }

        /// <summary>One step of the leaf towards <paramref name="goal"/>, landing on it exactly (sums of float steps stop a hair short).</summary>
        static float Step(float openness, float goal, float dt)
        {
            float next = Mathf.MoveTowards(openness, goal, dt / OpenSeconds);
            return Mathf.Abs(goal - next) < 1e-3f ? goal : next;
        }

        void Update()
        {
            if (!Display || _body == null) return;
            float goal = IsOpen ? 1f : 0f;
            if (Openness == goal) return;
            Openness = Step(Openness, goal, Time.deltaTime);
            Place();
            CheckPassable();
        }

        void FixedUpdate()
        {
            if (Display || _body == null) return;
            float goal = IsOpen ? 1f : 0f;
            if (Openness == goal) return;
            Openness = Step(Openness, goal, Time.fixedDeltaTime);
            var col = _body.GetComponent<Collider>();
            if (col != null && !col.enabled && Openness < 1f) col.enabled = true;
            _body.MovePosition(_closedPosition + Vector3.down * (_travel * Openness));
            if (Openness >= 1f && col != null) col.enabled = false;
            CheckPassable();
        }
    }
}
