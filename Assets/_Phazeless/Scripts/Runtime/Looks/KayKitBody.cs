using System.Collections.Generic;
using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// A KayKit character (CC0) worn by a physics ragdoll: its skinned mesh follows the bones'
    /// bodies, every frame after they have moved. Only looks: the ragdoll's colliders, bodies and
    /// joints are untouched; its primitives are no longer drawn (forceRenderingOff, so whatever
    /// turns renderers on and off still can). The model's joints are pinned to the ragdoll's (hip,
    /// shoulder, elbow, wrist at the grip, knee, ankle, neck) and turned as its bones are, so a
    /// hand holds what the ragdoll holds and the feet stand where its feet are; the model's short
    /// limbs are stretched to reach.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public sealed class KayKitBody : MonoBehaviour
    {
        /// <summary>What a KayKit character is made to look like on a body.</summary>
        public struct Choice
        {
            public string Pack, Model, Texture;
            public Color Tint;
            /// <summary>Metres per model unit (about 0.72 for a person) and the head's own scale on top of it.</summary>
            public float Scale, Head;
            /// <summary>A helmet the model has, shown when the body wears one (null: none; an armour helmet is then drawn as primitives).</summary>
            public string Helmet;
        }

        struct Bone
        {
            public Transform T;
            public BodyPart Part;
            public Quaternion Offset;
            public bool Pinned;
            public Vector3 Pin; // in the part's frame
        }

        readonly List<Bone> _bones = new List<Bone>();
        ActiveRagdoll _ragdoll;
        GameObject _helmet;
        public Choice Chosen { get; private set; }
        public GameObject Model { get; private set; }

        /// <summary>Joints of the model, in the order they are set (parents first), and the ragdoll bone each follows.</summary>
        static readonly (string Bone, BodyPartId Part, bool Pin)[] Map =
        {
            ("hips", BodyPartId.Pelvis, true),
            ("spine", BodyPartId.Chest, false),
            ("chest", BodyPartId.Chest, false),
            ("head", BodyPartId.Head, true),
            ("upperarm.l", BodyPartId.UpperArmL, true), ("lowerarm.l", BodyPartId.LowerArmL, true), ("wrist.l", BodyPartId.LowerArmL, true),
            ("upperarm.r", BodyPartId.UpperArmR, true), ("lowerarm.r", BodyPartId.LowerArmR, true), ("wrist.r", BodyPartId.LowerArmR, true),
            ("upperleg.l", BodyPartId.ThighL, true), ("lowerleg.l", BodyPartId.ShinL, true), ("foot.l", BodyPartId.FootL, true),
            ("upperleg.r", BodyPartId.ThighR, true), ("lowerleg.r", BodyPartId.ShinR, true), ("foot.r", BodyPartId.FootR, true),
        };

        /// <summary>
        /// Puts the model on a ragdoll that has just been built (standing in its build pose: every
        /// bone's rotation that of the root). Null if the model is not there.
        /// </summary>
        public static KayKitBody Dress(ActiveRagdoll ragdoll, Choice choice)
        {
            if (ragdoll == null || ragdoll.Parts == null || ragdoll.Parts.Length == 0) return null;
            var root = ragdoll.transform;
            var holder = new GameObject("KayKit Body");
            holder.transform.SetParent(root, false);
            holder.transform.localScale = Vector3.one * choice.Scale;
            var model = KayKit.Spawn(choice.Pack, choice.Model, KayKit.Material(choice.Pack, choice.Texture, choice.Tint), holder.transform);
            if (model == null) { DestroyImmediate(holder); return null; }

            var body = ragdoll.gameObject.AddComponent<KayKitBody>();
            body._ragdoll = ragdoll;
            body.Chosen = choice;
            body.Model = holder;
            var all = new Dictionary<string, Transform>();
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) all[t.name] = t;

            // What the model holds in its hands is not what the ragdoll holds: away with it.
            foreach (var slot in new[] { "handslot.l", "handslot.r" })
                if (all.TryGetValue(slot, out var s))
                    for (int i = 0; i < s.childCount; i++) s.GetChild(i).gameObject.SetActive(false);
            if (choice.Helmet != null && all.TryGetValue(choice.Helmet, out var helmet))
            {
                body._helmet = helmet.gameObject;
                helmet.gameObject.SetActive(false);
            }
            foreach (var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true)) r.updateWhenOffscreen = true;

            // The model's hips on the ragdoll's pelvis.
            var pelvis = ragdoll.Part(BodyPartId.Pelvis).transform;
            if (all.TryGetValue("hips", out var hips)) holder.transform.position += pelvis.position - hips.position;
            if (all.TryGetValue("head", out var head)) head.localScale = Vector3.one * choice.Head;

            // Its arms from straight out to hanging down, as the ragdoll's are built.
            Point(all, "upperarm.l", "lowerarm.l", -root.up); Point(all, "lowerarm.l", "wrist.l", -root.up); Point(all, "wrist.l", "hand.l", -root.up);
            Point(all, "upperarm.r", "lowerarm.r", -root.up); Point(all, "lowerarm.r", "wrist.r", -root.up); Point(all, "wrist.r", "hand.r", -root.up);

            foreach (var (name, id, pin) in Map)
            {
                if (!all.TryGetValue(name, out var t)) continue;
                var part = ragdoll.Part(id);
                var b = new Bone { T = t, Part = part, Offset = Quaternion.Inverse(part.transform.rotation) * t.rotation, Pinned = pin };
                // A wrist goes where the weapon's grip is; every other pinned joint on its bone's pivot.
                if (pin) b.Pin = name.StartsWith("wrist") ? Phazeless.Combat.SwordBuilder.GripOnForearm : Vector3.zero;
                body._bones.Add(b);
            }

            // The primitives are no longer drawn; their colliders stay.
            foreach (var part in ragdoll.Parts)
            {
                var visual = part.transform.Find("Visual");
                if (visual != null && visual.TryGetComponent<Renderer>(out var pr)) pr.forceRenderingOff = true;
            }
            body.LateUpdate();
            return body;
        }

        static void Point(Dictionary<string, Transform> all, string bone, string child, Vector3 to)
        {
            if (!all.TryGetValue(bone, out var b) || !all.TryGetValue(child, out var c)) return;
            var now = c.position - b.position;
            if (now.sqrMagnitude < 1e-8f) return;
            b.rotation = Quaternion.FromToRotation(now, to) * b.rotation;
        }

        void LateUpdate()
        {
            for (int i = 0; i < _bones.Count; i++)
            {
                var b = _bones[i];
                if (b.Part == null || b.T == null) continue;
                var p = b.Part.transform;
                var rot = p.rotation;
                if (b.Pinned) b.T.SetPositionAndRotation(p.TransformPoint(b.Pin), rot * b.Offset);
                else b.T.rotation = rot * b.Offset;
            }
        }

        /// <summary>
        /// How much bigger than the ragdoll's primitive the model is around a bone: what is worn on
        /// that bone (armour, an elite's mark) is made this much bigger, so that it shows outside the model.
        /// </summary>
        public Vector3 Bulk(BodyPartId part)
        {
            float s = Chosen.Scale / 0.72f;
            switch (part)
            {
                // A cap over the model's head; a vest the model's chest shows through at the sides.
                case BodyPartId.Head: return Vector3.one * (1.75f * s * Chosen.Head / 0.62f);
                case BodyPartId.Chest: case BodyPartId.Pelvis: return new Vector3(1.22f, 1.05f, 1.3f) * s;
                case BodyPartId.UpperArmL: case BodyPartId.UpperArmR: case BodyPartId.LowerArmL: case BodyPartId.LowerArmR: return new Vector3(1.35f, 1f, 1.35f) * s;
                default: return new Vector3(1.2f, 1f, 1.2f) * s;
            }
        }

        /// <summary>Something put on a bone after the model: grown to show over it.</summary>
        public void Fit(Transform piece, BodyPartId on)
        {
            var k = Bulk(on);
            piece.localPosition = Vector3.Scale(piece.localPosition, k);
            piece.localScale = Vector3.Scale(piece.localScale, k);
        }

        /// <summary>
        /// The armour on a bone, after it was put on: the model's own helmet if it has one (the
        /// primitives of it are not drawn), otherwise the primitives grown to show over the model.
        /// </summary>
        public void Wear(GameObject worn, BodyPartId on, bool isHelmet)
        {
            if (isHelmet && _helmet != null)
            {
                foreach (var r in worn.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;
                return;
            }
            Fit(worn.transform, on);
        }

        /// <summary>The body wears a helmet now, or not.</summary>
        public void ShowHelmet(bool on)
        {
            if (_helmet != null) _helmet.SetActive(on);
        }
    }
}
