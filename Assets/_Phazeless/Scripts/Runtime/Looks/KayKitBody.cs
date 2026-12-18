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
        /// <summary>The head's own scale as it ended up (<see cref="Choice.Head"/>, or smaller in the dark look's proportions).</summary>
        public float HeadScale { get; private set; }
        /// <summary>The dark look's proportions were put on (see <see cref="Humanize"/>).</summary>
        public bool Humanized { get; private set; }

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
            var model = KayKit.Spawn(choice.Pack, choice.Model, KayKit.Material(choice.Pack, choice.Texture, choice.Tint, choice.Pack == KayKit.Skeletons ? KayKit.Surface.Bone : KayKit.Surface.Body), holder.transform);
            if (model == null) { DestroyImmediate(holder); return null; }

            var body = ragdoll.gameObject.AddComponent<KayKitBody>();
            body._ragdoll = ragdoll;
            body.Chosen = choice;
            body.Model = holder;
            body.HeadScale = choice.Head;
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
            if (Look.DarkOn) body.Humanize(all, ragdoll, model);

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
                case BodyPartId.Head: return Vector3.one * (1.75f * s * HeadScale / 0.62f);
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
            if (Look.DarkOn)
                foreach (var r in worn.GetComponentsInChildren<Renderer>(true))
                    if (r.sharedMaterial != null) r.sharedMaterial = Worn(r.sharedMaterial.color);
        }

        static readonly Dictionary<Color, Material> WornMaterials = new Dictionary<Color, Material>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => WornMaterials.Clear();

        /// <summary>Armour in the dark look: its colour as dull steel (grey) or worn leather and cloth (the rest).</summary>
        static Material Worn(Color c)
        {
            if (WornMaterials.TryGetValue(c, out var m) && m != null) return m;
            m = KayKit.Plain(c, KayKit.Surface.Steel);
            WornMaterials[c] = m;
            return m;
        }

        /// <summary>Metres from chin to crown the dark look's heads are made (the ragdoll's head is a ball 0.24 across).</summary>
        public const float HumanHead = 0.26f;

        /// <summary>
        /// The dark look's proportions, on a model still in its own pose (arms already hanging):
        /// the chibi head made a human head's size, and every limb bone stretched along itself to
        /// the length of the ragdoll's segment (instead of only the skin between two pinned joints
        /// stretching, which made the boots look a knee high), the torso likewise from hips to
        /// neck; hands and feet a little smaller. The joints the ragdoll pins are taken out of the
        /// model's hierarchy first, so that no bone's stretch is passed on to the next one; they
        /// are set in world space every frame anyway. Only looks.
        /// </summary>
        void Humanize(Dictionary<string, Transform> all, ActiveRagdoll ragdoll, GameObject model)
        {
            Humanized = true;
            all.TryGetValue("hips", out var hips);
            if (all.TryGetValue("head", out var head))
            {
                float h = HeadHeight(model, head);
                if (h > 0.05f)
                {
                    float k = Mathf.Clamp(HumanHead / h, 0.45f, 1.2f);
                    head.localScale *= k;
                    HeadScale *= k;
                }
            }

            Vector3 P(BodyPartId id) => ragdoll.Part(id).transform.position;
            Vector3 Wrist(BodyPartId arm) => ragdoll.Part(arm).transform.TransformPoint(Phazeless.Combat.SwordBuilder.GripOnForearm);
            // (bone, the joint it reaches to, the ragdoll's length of it, thinner across by)
            var limbs = new List<(string, string, float, float)>
            {
                ("upperleg.l", "lowerleg.l", Vector3.Distance(P(BodyPartId.ThighL), P(BodyPartId.ShinL)), 1f),
                ("lowerleg.l", "foot.l", Vector3.Distance(P(BodyPartId.ShinL), P(BodyPartId.FootL)), 0.85f),
                ("upperleg.r", "lowerleg.r", Vector3.Distance(P(BodyPartId.ThighR), P(BodyPartId.ShinR)), 1f),
                ("lowerleg.r", "foot.r", Vector3.Distance(P(BodyPartId.ShinR), P(BodyPartId.FootR)), 0.85f),
                ("upperarm.l", "lowerarm.l", Vector3.Distance(P(BodyPartId.UpperArmL), P(BodyPartId.LowerArmL)), 0.95f),
                ("lowerarm.l", "wrist.l", Vector3.Distance(P(BodyPartId.LowerArmL), Wrist(BodyPartId.LowerArmL)), 0.9f),
                ("upperarm.r", "lowerarm.r", Vector3.Distance(P(BodyPartId.UpperArmR), P(BodyPartId.LowerArmR)), 0.95f),
                ("lowerarm.r", "wrist.r", Vector3.Distance(P(BodyPartId.LowerArmR), Wrist(BodyPartId.LowerArmR)), 0.9f),
            };
            // How each is to be stretched, measured while the model is still whole.
            var stretch = new List<(Transform, Vector3)>();
            foreach (var (bone, next, length, thin) in limbs)
                if (all.TryGetValue(bone, out var b) && all.TryGetValue(next, out var n))
                    stretch.Add((b, Along(b, n.position, length, thin)));
            // The torso: the spine stretched so that the model's neck comes to the ragdoll's.
            if (all.TryGetValue("spine", out var spine) && hips != null && head != null)
            {
                float span = Vector3.Distance(hips.position, head.position);
                float want = Vector3.Distance(P(BodyPartId.Pelvis), P(BodyPartId.Head));
                if (span > 0.05f) stretch.Add((spine, Along(spine, head.position, want * Vector3.Distance(spine.position, head.position) / span, 1f)));
            }

            // Out of the hierarchy, then stretched.
            foreach (var (name, _, pin) in Map)
                if (pin && name != "hips" && all.TryGetValue(name, out var t) && hips != null)
                    t.SetParent(hips.parent, true);
            foreach (var (b, s) in stretch) b.localScale = Vector3.Scale(b.localScale, s);
            foreach (var w in new[] { "wrist.l", "wrist.r" }) if (all.TryGetValue(w, out var t)) t.localScale *= 0.8f;
            foreach (var f in new[] { "foot.l", "foot.r" }) if (all.TryGetValue(f, out var t)) t.localScale *= 0.88f;
        }

        /// <summary>The scale on <paramref name="bone"/>'s own axes that makes it reach <paramref name="length"/> towards <paramref name="to"/> (along its longest local axis there) and <paramref name="thin"/> across.</summary>
        static Vector3 Along(Transform bone, Vector3 to, float length, float thin)
        {
            var local = bone.InverseTransformPoint(to);
            float now = Vector3.Distance(bone.position, to);
            if (now < 1e-4f) return Vector3.one;
            float k = Mathf.Clamp(length / now, 0.6f, 2.5f);
            var a = new Vector3(Mathf.Abs(local.x), Mathf.Abs(local.y), Mathf.Abs(local.z));
            if (a.x >= a.y && a.x >= a.z) return new Vector3(k, thin, thin);
            if (a.y >= a.z) return new Vector3(thin, k, thin);
            return new Vector3(thin, thin, k);
        }

        /// <summary>
        /// How tall, in metres, the model's head is drawn now (its "..._Head" mesh, chin to crown;
        /// 0 if it has none). From the mesh's bounds: the meshes are not readable in a build.
        /// </summary>
        static float HeadHeight(GameObject model, Transform head)
        {
            foreach (var r in model.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.name.EndsWith("_Head")) continue;
                if (r is SkinnedMeshRenderer sm && sm.sharedMesh != null)
                    // Bound to the head bone in its own pose: drawn as much bigger as that bone is scaled.
                    return sm.sharedMesh.bounds.size.y * sm.transform.lossyScale.y * head.localScale.y;
                if (r.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
                    return mf.sharedMesh.bounds.size.y * r.transform.lossyScale.y;
            }
            return 0f;
        }

        /// <summary>The body wears a helmet now, or not.</summary>
        public void ShowHelmet(bool on)
        {
            if (_helmet != null) _helmet.SetActive(on);
        }
    }
}
