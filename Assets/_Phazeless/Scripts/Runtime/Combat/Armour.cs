using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// What a character wears: the pieces on its bones (to be seen only: they have no colliders and
    /// no weight in the physics), what they let through of a blow (<see cref="Soften"/>, asked by
    /// <see cref="Health"/>), and what they cost (<see cref="Speed"/>, <see cref="Recovery"/>).
    /// A character without this component wears nothing.
    ///
    /// Who decides is whoever simulates the body: offline this game, in co-op the host. A copy on
    /// a client is dressed as it is told.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Armour : MonoBehaviour
    {
        public Outfit Worn { get; private set; }
        /// <summary>Times the speed on foot, and the poise that comes back. Exactly 1 with nothing on.</summary>
        public float Speed { get; private set; } = 1f;
        public float Recovery { get; private set; } = 1f;
        /// <summary>It has put something on or taken something off.</summary>
        public event System.Action Changed;

        struct Piece
        {
            public ArmourSpec Spec;
            public ArmourStats Stats;
        }
        readonly List<Piece> _pieces = new List<Piece>();
        readonly List<GameObject> _looks = new List<GameObject>();
        ActiveRagdoll _ragdoll;

        /// <summary>The armour of this body, made if it has none yet.</summary>
        public static Armour On(GameObject body) => body.TryGetComponent<Armour>(out var armour) ? armour : body.AddComponent<Armour>();

        /// <summary>What this body wears.</summary>
        public static Outfit WornBy(Component body) => body != null && body.TryGetComponent<Armour>(out var armour) ? armour.Worn : default;

        /// <summary>
        /// Wear this and nothing else. Without armour in the game (<see cref="ArmourSettings.InUse"/>)
        /// that is nothing, unless <paramref name="asTold"/>: a network client shows what the
        /// host's character wears, whatever its own settings are.
        /// </summary>
        public void Wear(Outfit outfit, bool asTold = false)
        {
            outfit = asTold || ArmourSettings.InUse ? outfit.Known() : default;
            if (outfit == Worn) return;
            Worn = outfit;
            foreach (var go in _looks)
            {
                if (go == null) continue;
                go.SetActive(false); // at once; Destroy acts at the end of the frame
                Destroy(go);
            }
            _looks.Clear();
            _pieces.Clear();
            Speed = Recovery = 1f;
            PutOn(outfit.Body);
            PutOn(outfit.Head);
            if (TryGetComponent<Phazeless.Looks.BodyModel>(out var model))
            {
                model.ShowHelmet(outfit.Head == ItemKind.Helmet);
                model.Dressed(outfit);
            }
            Changed?.Invoke();
        }

        void PutOn(ItemKind? kind)
        {
            if (!kind.HasValue) return;
            var spec = Armours.Of(kind.Value);
            var stats = spec.Stats(ArmourSettings.Active).Clone();
            _pieces.Add(new Piece { Spec = spec, Stats = stats });
            Speed *= stats.Speed;
            Recovery *= stats.Recovery;
            if (_ragdoll == null) _ragdoll = GetComponent<ActiveRagdoll>();
            if (_ragdoll == null || _ragdoll.Parts == null) return;
            foreach (var part in spec.Worn)
            {
                var bone = _ragdoll.Part(part.On);
                var go = new GameObject(spec.Name) { layer = bone.gameObject.layer };
                go.transform.SetParent(bone.transform, false);
                foreach (var p in part.Looks)
                    SwordBuilder.Visual(go.transform, p.Name, p.Shape, p.At, p.Size, Quaternion.Euler(p.Turned), p.Color, false).layer = go.layer;
                if (TryGetComponent<Phazeless.Looks.BodyModel>(out var model)) model.Wear(go, part.On, kind.Value == ItemKind.Helmet);
                _looks.Add(go);
            }
        }

        /// <summary>The piece over this part of the body, or null.</summary>
        public ArmourSpec Over(BodyPartId part)
        {
            foreach (var p in _pieces) if (p.Spec.DoesCover(part)) return p.Spec;
            return null;
        }

        /// <summary>
        /// What is left of a blow here once the piece has had its part of it. Of what it stops of an
        /// edge and a point some is felt all the same, as a blunt blow.
        /// </summary>
        public void Soften(BodyPartId part, ref float blunt, ref float cutting, ref float piercing)
        {
            foreach (var p in _pieces)
            {
                if (!p.Spec.DoesCover(part)) continue;
                var rules = ArmourSettings.Active;
                float Through(float share) => Mathf.Clamp(share, rules.LeastThrough, 1f);
                float cut = cutting * Through(p.Stats.Cutting), point = piercing * Through(p.Stats.Piercing);
                float stopped = (cutting - cut) + (piercing - point);
                blunt = blunt * Through(p.Stats.Blunt) + stopped * Mathf.Clamp01(rules.StoppedIsFelt);
                cutting = cut;
                piercing = point;
            }
        }

        /// <summary>Where a piece would begin to fall from, taken off this body now.</summary>
        public ItemPose PoseOf(ItemKind kind)
        {
            var spec = Armours.Of(kind);
            if (_ragdoll == null) _ragdoll = GetComponent<ActiveRagdoll>();
            var bone = _ragdoll.Part(spec.MainBone).Body;
            var at = bone.position + bone.rotation * spec.Lies.center;
            return new ItemPose { Position = at, Rotation = bone.rotation, Velocity = bone.GetPointVelocity(at), Spin = bone.angularVelocity };
        }
    }
}
