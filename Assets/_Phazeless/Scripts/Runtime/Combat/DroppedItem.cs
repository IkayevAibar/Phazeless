using Phazeless.Character;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>Where a thing is and how it moves.</summary>
    public struct ItemPose
    {
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Velocity, Spin;
    }

    /// <summary>
    /// A weapon or a shield lying about, or on its way to the floor. It looks like the one that
    /// is held and is nothing else: no <see cref="Sword"/> and no <see cref="Shield"/>, so it
    /// cannot hurt, parry or block. While it falls it meets walls, floors, doors and crates, but
    /// never a body, a held weapon or another item (they share the body layer, which its
    /// colliders leave out). At rest it has no colliders at all and is not simulated: nobody
    /// trips over it, and it is found by distance (<see cref="ItemField"/>).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DroppedItem : MonoBehaviour
    {
        public ushort Id { get; private set; }
        public ItemKind Kind { get; private set; }
        public Rigidbody Body { get; private set; }
        /// <summary>Lies still, out of the physics world.</summary>
        public bool AtRest { get; private set; }
        /// <summary>The middle of it, where one reaches for it.</summary>
        public Vector3 Center => transform.TransformPoint(_center);
        /// <summary>Seconds since it last began to move.</summary>
        public float Age { get; private set; }
        /// <summary>Times it came to rest where nobody could get it and was put somewhere else.</summary>
        public int Rescues { get; internal set; }
        public bool Marked { get; private set; }
        /// <summary>
        /// Part of the dead it fell from, not loot (the other hand's piece of one that dropped a
        /// single thing, see Dungeon.LootRules): it lies there to be seen, and nobody can take it
        /// (no prompt, no light, a request for it is told it is gone).
        /// </summary>
        public bool Remains { get; internal set; }

        const float QuietSpeed = 0.08f, QuietSpin = 0.4f, QuietSeconds = 0.3f, LongestFall = 6f;

        Vector3 _center;
        float _half = 0.04f; // how high its middle is when it lies flat
        Collider[] _colliders;
        Renderer[] _renderers;
        Color[] _colors;
        MaterialPropertyBlock _tint;
        float _quiet;
        bool _shown = true, _display;
        Rigidbody _loose;        // the crate it touches, and where that was when it came to rest
        float _looseTouched = float.NegativeInfinity;
        Vector3 _looseAt;
        static readonly int ColorId = Shader.PropertyToID("_Color");

        internal static DroppedItem Build(Transform parent, ushort id, ItemKind kind, in ItemPose pose)
        {
            var go = new GameObject($"Item {id} {kind.Name()}");
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(pose.Position, pose.Rotation);
            var item = go.AddComponent<DroppedItem>();
            item.Id = id;
            item.Kind = kind;
            float mass;
            if (kind == ItemKind.Shield)
            {
                var tuning = CombatSettings.Active.Shield;
                Shield.Looks(go.transform, tuning);
                mass = tuning.Mass;
            }
            else if (Armours.Of(kind) is ArmourSpec armour)
            {
                Armours.Lay(go, armour);
                mass = armour.Mass;
                item._half = 0.5f * armour.Lies.size.z;
            }
            else
            {
                var spec = Weapons.Of(kind);
                Weapons.Looks(go.transform, spec);
                Weapons.Colliders(go, spec);
                mass = spec.Mass;
                item._center = new Vector3(0f, 0f, spec.Middle);
                // The grip, which no held weapon needs a collider for: so that this end lies on the floor too.
                var grip = go.AddComponent<BoxCollider>();
                float butt = Weapons.Of(kind).Butt;
                grip.center = new Vector3(0f, 0f, 0.05f - 0.5f * butt);
                grip.size = new Vector3(0.04f, 0.04f, 0.1f + butt);
            }

            // Rough, unlike a blade in use: it stays where it lands.
            var rough = new PhysicsMaterial("Dropped") { dynamicFriction = 0.7f, staticFriction = 0.8f, bounciness = 0f, bounceCombine = PhysicsMaterialCombine.Minimum };
            int bodies = LayerMask.NameToLayer(ActiveRagdoll.BodyLayerName);
            item._colliders = go.GetComponentsInChildren<Collider>();
            foreach (var c in item._colliders)
            {
                c.sharedMaterial = rough;
                if (bodies >= 0) c.excludeLayers = 1 << bodies;
            }
            // On the body layer itself: no ground probe takes it for ground.
            if (bodies >= 0)
                foreach (var t in go.GetComponentsInChildren<Transform>()) t.gameObject.layer = bodies;

            var rb = item.Body = go.AddComponent<Rigidbody>();
            rb.mass = mass;
            rb.angularDamping = 0.5f;
            rb.linearDamping = 0.1f;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
            rb.maxDepenetrationVelocity = 2f; // a blade that was in a wall is eased out of it, not shot
            rb.maxAngularVelocity = 15f;

            item._renderers = go.GetComponentsInChildren<Renderer>();
            item._colors = new Color[item._renderers.Length];
            for (int i = 0; i < item._renderers.Length; i++) item._colors[i] = item._renderers[i].sharedMaterial.color;
            return item;
        }

        /// <summary>Begin to fall (or to move again) from here.</summary>
        internal void Fall(in ItemPose pose)
        {
            AtRest = false;
            Age = _quiet = 0f;
            _loose = null;
            _looseTouched = float.NegativeInfinity;
            foreach (var c in _colliders) c.enabled = true;
            Body.interpolation = RigidbodyInterpolation.Interpolate;
            Body.isKinematic = false;
            RigidbodyPuppet.Pose(Body, pose.Position, pose.Rotation);
            Body.linearVelocity = pose.Velocity;
            Body.angularVelocity = pose.Spin;
        }

        /// <summary>One physics step of a falling item: true once it has come to rest (or has had time enough to).</summary>
        internal bool Settles(float dt)
        {
            Age += dt;
            bool quiet = Body.linearVelocity.sqrMagnitude < QuietSpeed * QuietSpeed && Body.angularVelocity.sqrMagnitude < QuietSpin * QuietSpin;
            _quiet = quiet ? _quiet + dt : 0f;
            return (_quiet >= QuietSeconds && Age > QuietSeconds) || Age >= LongestFall;
        }

        internal void Rest()
        {
            AtRest = true;
            if (Time.fixedTime - _looseTouched > 0.1f) _loose = null;
            if (_loose != null) _looseAt = _loose.position;
            Freeze();
        }

        void Freeze()
        {
            if (!Body.isKinematic)
            {
                Body.linearVelocity = Vector3.zero;
                Body.angularVelocity = Vector3.zero;
            }
            Body.interpolation = RigidbodyInterpolation.None;
            Body.isKinematic = true;
            foreach (var c in _colliders) c.enabled = false;
        }

        /// <summary>True if the crate it came to rest on or against has gone or moved.</summary>
        internal bool LostItsSupport => AtRest && !ReferenceEquals(_loose, null) && (_loose == null || (_loose.position - _looseAt).sqrMagnitude > 0.03f * 0.03f);

        void OnCollisionStay(Collision collision)
        {
            var body = collision.rigidbody;
            if (body == null || body.isKinematic) return;
            _loose = body;
            _looseTouched = Time.fixedTime;
        }

        /// <summary>It lies flat on a floor at this height, pointing the way it does now.</summary>
        internal ItemPose FlatAt(Vector3 floor)
        {
            var along = transform.forward;
            bool onItsBack = Kind == ItemKind.Shield || Armours.IsArmour(Kind);
            if (onItsBack) along = transform.right;
            along.y = 0f;
            along = along.sqrMagnitude > 1e-3f ? along.normalized : Vector3.forward;
            // A blade's flats look along its X, a shield's face along its Z.
            var rotation = onItsBack ? Quaternion.LookRotation(Vector3.up, along) : Quaternion.LookRotation(along, Vector3.Cross(Vector3.up, along));
            return new ItemPose { Position = floor + Vector3.up * _half - rotation * _center, Rotation = rotation };
        }

        // ------------------------------------------------------------------ a co-op client's copy

        /// <summary>It only shows another peer's item from now on: it is never simulated and is posed by <see cref="Show"/>.</summary>
        internal void BecomeDisplay()
        {
            _display = true;
            AtRest = true;
            Freeze();
        }

        public void Show(Vector3 position, Quaternion rotation, bool atRest)
        {
            if (!_display) return;
            AtRest = atRest;
            RigidbodyPuppet.Pose(Body, position, rotation);
        }

        /// <summary>False until there is something to show (a client gets word of an item before the moment it falls is on its screen).</summary>
        public bool Shown
        {
            get => _shown;
            set
            {
                if (_shown == value) return;
                _shown = value;
                foreach (var r in _renderers) r.enabled = value;
            }
        }

        /// <summary>Lit up: the one the player would pick up now.</summary>
        public void Mark(bool marked)
        {
            if (Marked == marked) return;
            Marked = marked;
            if (_tint == null) _tint = new MaterialPropertyBlock();
            for (int i = 0; i < _renderers.Length; i++)
            {
                if (_renderers[i] == null) continue;
                if (marked)
                {
                    _tint.SetColor(ColorId, Color.Lerp(_colors[i], new Color(1.6f, 1.35f, 0.7f), 0.6f));
                    _renderers[i].SetPropertyBlock(_tint);
                }
                else _renderers[i].SetPropertyBlock(null);
            }
        }
    }
}
