using System.Collections.Generic;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// One of the dark look's realistic body models (a <see cref="Rig"/>: the knight, the skeleton,
    /// the warrior; CC BY 4.0, see ThirdParty/&lt;Name&gt;/LICENSE.txt) worn by a physics ragdoll, as
    /// <see cref="KayKitBody"/> wears a KayKit character: every frame after the bones have moved,
    /// the model's hips, chest, head, shoulders, elbows, hip joints, knees and ankles are put where
    /// the ragdoll's are and turned as its bones are; the spine and the neck turn part of the way
    /// between their neighbours; the fingers keep a closed grip. The right hand holds the weapon's
    /// grip and turns with the weapon, so the fist stays round the handle as the wrist bends. The
    /// model's limbs and torso are stretched along themselves, once, to the ragdoll's lengths; the
    /// brute and the warden wear it bigger, as their bones are broader. Only looks: no collider,
    /// body or joint is changed, and the primitives are not drawn.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public sealed class RigBody : BodyModel
    {
        /// <summary>How the model looks on this body: what tells the player, the enemies, the brute and the warden apart.</summary>
        public struct Choice
        {
            public Rig Rig;
            /// <summary>Tints of the model's texture sets, in order; and of the knight's crest.</summary>
            public Color[] Tints;
            public Color Crest;
            public bool HasCrest;
            /// <summary>0..1: how much of the metal is eaten by rust.</summary>
            public float Rust;
            /// <summary>The grade's brightness (dirtier, blackened: lower).</summary>
            public float Bright;
            /// <summary>The model's size over a person's: 1, more for the broad-boned brute and warden, less for a ghoul.</summary>
            public float Size;
        }

        enum Mode { Pin, Grip, Blend }

        struct Bone
        {
            public Transform T;
            public BodyPart A, B;
            public Mode Mode;
            public float Blend;
            public Quaternion Offset;
            /// <summary>Pin: in A's frame. Grip: from the grip, in the grip's frame.</summary>
            public Vector3 Pin;
            public bool Right;
        }

        readonly List<Bone> _bones = new List<Bone>();
        readonly Dictionary<string, GameObject> _parts = new Dictionary<string, GameObject>();
        /// <summary>The <see cref="Rig.WornFrom"/> model's helmet and mail on this body (its own object; on only while one of them is worn).</summary>
        RigBody _worn;
        SwordArmController _arm;
        Transform _hips;
        public Choice Chosen { get; private set; }
        public Rig Rig => Chosen.Rig;
        public override Transform Hips => _hips;
        public override bool HasHands => true;

        /// <summary>Measurements only: no realistic models (the KayKit characters instead), to compare frame times.</summary>
        internal static bool Off;

        static Shader _shader;
        static readonly Dictionary<string, GameObject> Prefabs = new Dictionary<string, GameObject>();
        static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _shader = null;
            Prefabs.Clear(); Materials.Clear(); Textures.Clear();
        }

        static GameObject Prefab(Rig rig)
        {
            if (Prefabs.TryGetValue(rig.Name, out var p) && p != null) return p;
            p = Resources.Load<GameObject>(rig.Name + "/" + rig.Name);
            Prefabs[rig.Name] = p;
            return p;
        }

        /// <summary>The model and its shader are in this build.</summary>
        public static bool Present(Rig rig)
        {
            if (_shader == null) _shader = Resources.Load<Shader>(PolyHaven.ShaderPath);
            return _shader != null && _shader.isSupported && Prefab(rig) != null && Texture(rig, 1, "Colour") != null;
        }

        static Texture2D Texture(Rig rig, int set, string map)
        {
            string path = $"{rig.Name}/{rig.Name}_{set}_{map}";
            if (Textures.TryGetValue(path, out var t)) return t;
            t = Resources.Load<Texture2D>(path);
            Textures[path] = t;
            return t;
        }

        /// <summary>One shared material per model, texture set and look: the set's textures by the model's UVs, graded as the dark look's surfaces.</summary>
        static Material Material(Rig rig, int set, Color tint, Choice c)
        {
            string key = $"{rig.Name}/{set}/{ColorUtility.ToHtmlStringRGB(tint)}/{c.Rust:F2}/{c.Bright:F2}";
            if (Materials.TryGetValue(key, out var m) && m != null) return m;
            var colour = Texture(rig, set, "Colour");
            m = new Material(_shader) { name = rig.Name + " " + set, color = tint, mainTexture = colour };
            m.EnableKeyword("GRIM_UV");
            m.SetTexture("_AlbedoA", colour);
            var normal = Texture(rig, set, "Normal");
            if (normal != null) m.SetTexture("_NormalA", normal);
            m.SetTexture("_ArmA", Texture(rig, set, "Arm"));
            m.SetFloat("_Saturation", rig.Saturation); m.SetFloat("_Darken", c.Bright); m.SetFloat("_Noise", 0f);
            // No world grime: it would slide over a moving body. Metal weak: full metal reflects a
            // sky this dungeon does not have and goes black.
            m.SetFloat("_Edge", 0.3f); m.SetFloat("_Low", 0f); m.SetFloat("_Rough", rig.Rough);
            m.SetFloat("_Metal", rig.Metal); m.SetFloat("_AO", 1f); m.SetFloat("_Rust", c.Rust);
            Materials[key] = m;
            return m;
        }

        /// <summary>
        /// Puts the model on a ragdoll that has just been built (standing in its build pose: every
        /// bone's rotation that of the root). Null if the model is not in this build.
        /// </summary>
        public static RigBody Dress(ActiveRagdoll ragdoll, Choice choice) => Dress(ragdoll, choice, ragdoll != null ? ragdoll.gameObject : null);

        static RigBody Dress(ActiveRagdoll ragdoll, Choice choice, GameObject host)
        {
            var rig = choice.Rig;
            if (ragdoll == null || ragdoll.Parts == null || ragdoll.Parts.Length == 0 || rig == null || !Present(rig)) return null;
            var root = ragdoll.transform;
            var holder = new GameObject(rig.Name + " Body");
            holder.transform.SetParent(root, false);
            holder.transform.localScale = Vector3.one * (rig.Scale * Mathf.Max(0.5f, choice.Size));
            var model = Instantiate(Prefab(rig), holder.transform, false);
            model.name = rig.Name;

            var body = host.AddComponent<RigBody>();
            body._arm = ragdoll.GetComponent<SwordArmController>();
            body.Chosen = choice;
            body.Model = holder;
            foreach (var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                r.updateWhenOffscreen = !LookProbe.Off("offscreen");
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                var mats = new Material[r.sharedMesh != null ? r.sharedMesh.subMeshCount : 1];
                for (int s = 0; s < mats.Length; s++)
                {
                    var tint = r.name == "Crest" ? choice.Crest : choice.Tints != null && s < choice.Tints.Length ? choice.Tints[s] : Color.white;
                    mats[s] = Material(rig, s + 1, tint, choice);
                }
                r.sharedMaterials = mats;
                if (System.Array.IndexOf(rig.Parts, r.name) >= 0)
                {
                    body._parts[r.name] = r.gameObject;
                    r.gameObject.SetActive(r.name == "Crest" && choice.HasCrest);
                }
            }
            var all = new Dictionary<string, Transform>();
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) all[t.name] = t;
            if (!all.TryGetValue(rig.Hips, out var hips)) { DestroyImmediate(holder); Destroy(body); return null; }
            body._hips = hips;
            body.Fit(ragdoll, root, all, model.transform);
            HidePrimitives(ragdoll);
            body.LateUpdate();
            if (rig.WornFrom != null && host == ragdoll.gameObject && Present(rig.WornFrom))
            {
                // Fitted now, while the ragdoll stands in its build pose; off until worn. Only its helmet and mail are drawn.
                var worn = new GameObject("Worn " + rig.WornFrom.Name);
                worn.transform.SetParent(root, false);
                body._worn = Dress(ragdoll, new Choice
                {
                    Rig = rig.WornFrom, Tints = new[] { new Color(0.8f, 0.78f, 0.75f), Color.white, Color.white }, Rust = 0.4f, Bright = 0.85f,
                    Size = 0.92f * Mathf.Max(0.5f, choice.Size),
                }, worn);
                if (body._worn != null)
                {
                    foreach (var r in body._worn.Model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                        if (!body._worn._parts.ContainsKey(r.name)) r.gameObject.SetActive(false);
                    body._worn.enabled = false;
                }
            }
            return body;
        }

        /// <summary>The model put into the ragdoll's build pose and stretched to its lengths; the bones that follow it found.</summary>
        void Fit(ActiveRagdoll ragdoll, Transform root, Dictionary<string, Transform> all, Transform modelRoot)
        {
            var rig = Rig;
            var up = root.up;
            var down = -up;
            Transform B(string name) => name != null && all.TryGetValue(name, out var t) ? t : null;
            Transform S(string bone, int side) => B(rig.Of(bone, side));
            Vector3 P(BodyPartId id) => ragdoll.Part(id).transform.position;
            var hips = B(rig.Hips);
            if (rig.UnderHips != null && B(rig.UnderHips) is Transform under && !under.IsChildOf(hips)) under.SetParent(hips, true);

            // The model's hips on the ragdoll's pelvis.
            Model.transform.position += P(BodyPartId.Pelvis) - hips.position;

            // Legs straight down, the feet flat as they stood.
            for (int s = 0; s < 2; s++)
            {
                var foot = S(rig.Foot, s);
                var flat = foot.rotation;
                Point(S(rig.UpLeg, s), S(rig.Leg, s), down);
                Point(S(rig.Leg, s), foot, down);
                foot.rotation = flat;
                foot.localScale *= rig.FootScale;
            }

            // Arms hanging, palms to the thighs, the fists closed round a grip that runs fore and aft.
            var grips = new Vector3[2];
            for (int s = 0; s < 2; s++)
            {
                var arm = S(rig.Arm, s); var hand = S(rig.Hand, s); var middle1 = S(rig.Middle[0], s);
                var palmLocal = rig.PalmsDown ? hand.InverseTransformDirection(down) : hand.InverseTransformDirection(Palm(hand, middle1, S(rig.Middle[2], s), down));
                Point(arm, S(rig.ForeArm, s), down);
                Point(S(rig.ForeArm, s), hand, down);
                Point(hand, middle1, down);
                var inward = s == 0 ? root.right : -root.right;
                var palm = Vector3.ProjectOnPlane(hand.TransformDirection(palmLocal), up);
                if (palm.sqrMagnitude > 1e-6f) arm.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(palm, inward, up), up) * arm.rotation;
                grips[s] = Fist(rig, all, s, hand, inward);
            }

            // Where each joint goes on the ragdoll (world, in the build pose). The chest goes with
            // the shoulders, the head (or helmet) round the ragdoll's head ball, where blows land.
            var lift = (P(BodyPartId.UpperArmL) + P(BodyPartId.UpperArmR)) * 0.5f - (S(rig.Arm, 0).position + S(rig.Arm, 1).position) * 0.5f;
            var head = ragdoll.Part(BodyPartId.Head).transform;
            var ball = head.Find("Visual");
            var ballCentre = ball != null ? ball.position : head.position + up * 0.13f;
            float unit = Model.transform.lossyScale.y;
            var pins = new Dictionary<string, Vector3>
            {
                [rig.Hips] = hips.position,
                [rig.Chest] = B(rig.Chest).position + lift,
                [rig.Head] = ballCentre - root.TransformDirection(rig.HeadCentre) * unit,
            };
            var pinned = new List<(string Name, BodyPartId Part, Mode Mode, bool Right)>
            {
                (rig.Hips, BodyPartId.Pelvis, Mode.Pin, false), (rig.Chest, BodyPartId.Chest, Mode.Pin, false), (rig.Head, BodyPartId.Head, Mode.Pin, false),
            };
            var parts = new[]
            {
                (rig.Arm, BodyPartId.UpperArmL, BodyPartId.UpperArmR), (rig.ForeArm, BodyPartId.LowerArmL, BodyPartId.LowerArmR), (rig.Hand, BodyPartId.LowerArmL, BodyPartId.LowerArmR),
                (rig.UpLeg, BodyPartId.ThighL, BodyPartId.ThighR), (rig.Leg, BodyPartId.ShinL, BodyPartId.ShinR), (rig.Foot, BodyPartId.FootL, BodyPartId.FootR),
            };
            for (int s = 0; s < 2; s++)
                foreach (var (bone, left, right) in parts)
                {
                    string name = rig.Of(bone, s);
                    var part = ragdoll.Part(s == 0 ? left : right);
                    var mode = bone == rig.Hand ? Mode.Grip : Mode.Pin;
                    pinned.Add((name, s == 0 ? left : right, mode, s == 1));
                    if (mode == Mode.Grip)
                        // The fist's middle on the grip.
                        pins[name] = part.transform.TransformPoint(SwordBuilder.GripOnForearm) + (B(name).position - grips[s]);
                    else if (bone == rig.Foot)
                    {
                        // The model's sole on the ragdoll's: its ankle as high above it as the model's is.
                        float modelAnkle = Vector3.Dot(B(name).position - S(rig.ToeEnd, s).position, up);
                        var visual = part.transform.Find("Visual");
                        float ankle = visual != null ? -(visual.localPosition.y - visual.localScale.y * 0.5f) : 0.07f;
                        pins[name] = part.transform.position + up * (modelAnkle - ankle);
                    }
                    else pins[name] = part.transform.position;
                }

            // Each limb bone stretched along itself to the length between its pins; the spine so
            // that the chest comes to its pin. Measured while the model is whole, applied after.
            var stretch = new List<(Transform, Vector3)>();
            for (int s = 0; s < 2; s++)
                foreach (var (bone, next) in new[] { (rig.UpLeg, rig.Leg), (rig.Leg, rig.Foot), (rig.Arm, rig.ForeArm), (rig.ForeArm, rig.Hand) })
                {
                    var b = S(bone, s); var n = S(next, s);
                    if (b != null && n != null) stretch.Add((b, Along(b, n.position, Vector3.Distance(pins[rig.Of(bone, s)], pins[rig.Of(next, s)]))));
                }
            if (rig.Spine.Length > 0 && B(rig.Spine[0].Bone) is Transform spine)
                stretch.Add((spine, Along(spine, B(rig.Chest).position, Vector3.Distance(spine.position, pins[rig.Chest]))));

            // The pinned joints out of the hierarchy (no stretch is passed on; they are set in world space every frame), then stretched.
            foreach (var (name, _, _, _) in pinned)
                if (name != rig.Hips) B(name).SetParent(modelRoot, true);
            foreach (var (b, k) in stretch) b.localScale = Vector3.Scale(b.localScale, k);

            // In the order they are set: parents first.
            void Add(string name, BodyPartId a, BodyPartId b, Mode mode, float blend, bool right)
            {
                var t = B(name);
                if (t == null) return;
                var part = ragdoll.Part(a);
                var bone = new Bone { T = t, A = part, B = ragdoll.Part(b), Mode = mode, Blend = blend, Offset = Quaternion.Inverse(part.transform.rotation) * t.rotation, Right = right };
                if (mode == Mode.Pin) bone.Pin = part.transform.InverseTransformPoint(pins[name]);
                else if (mode == Mode.Grip) bone.Pin = Quaternion.Inverse(part.transform.rotation) * (pins[name] - part.transform.TransformPoint(SwordBuilder.GripOnForearm));
                if (mode != Mode.Blend) t.position = pins[name];
                _bones.Add(bone);
            }
            Add(rig.Hips, BodyPartId.Pelvis, BodyPartId.Pelvis, Mode.Pin, 0f, false);
            foreach (var (name, blend) in rig.Spine) Add(name, BodyPartId.Pelvis, BodyPartId.Chest, Mode.Blend, blend, false);
            Add(rig.Chest, BodyPartId.Chest, BodyPartId.Chest, Mode.Pin, 0f, false);
            foreach (var (name, blend) in rig.Neck) Add(name, BodyPartId.Chest, BodyPartId.Head, Mode.Blend, blend, false);
            Add(rig.Head, BodyPartId.Head, BodyPartId.Head, Mode.Pin, 0f, false);
            foreach (var (name, part, mode, right) in pinned)
                if (name != rig.Hips && name != rig.Chest && name != rig.Head) Add(name, part, part, mode, 0f, right);
        }

        /// <summary>Which way a palm faces, from how its middle finger bends (towards the palm); <paramref name="fallback"/> if it is straight.</summary>
        static Vector3 Palm(Transform hand, Transform middle1, Transform middle3, Vector3 fallback)
        {
            if (middle1 == null || middle3 == null) return fallback;
            var along = (middle1.position - hand.position).normalized;
            var bend = Vector3.ProjectOnPlane(middle3.position - middle1.position, along);
            return bend.sqrMagnitude > 1e-6f ? bend.normalized : fallback;
        }

        /// <summary>
        /// The fingers closed round a grip running across the hand (along the knuckles): each joint
        /// of the four fingers bent towards the palm, the thumb across (if the rig's fingers are not
        /// closed already). Returns the fist's middle, where the grip goes.
        /// </summary>
        static Vector3 Fist(Rig rig, Dictionary<string, Transform> all, int side, Transform hand, Vector3 palm)
        {
            Transform B(string bone) => all.TryGetValue(rig.Of(bone, side), out var t) ? t : null;
            var middle1 = B(rig.Middle[0]);
            if (middle1 == null) return hand.position;
            if (rig.Curl)
            {
                var along = (middle1.position - hand.position).normalized;
                var axis = Vector3.Cross(along, palm).normalized;
                // The sign that turns a finger towards the palm.
                float sign = Vector3.Dot(Quaternion.AngleAxis(30f, axis) * along, palm) > 0f ? 1f : -1f;
                var bend = new[] { 72f, 88f, 60f };
                foreach (var finger in rig.Fingers)
                    for (int j = 0; j < finger.Length && j < bend.Length; j++)
                        if (B(finger[j]) is Transform t) t.rotation = Quaternion.AngleAxis(sign * bend[j], axis) * t.rotation;
                // The thumb: towards the palm, then its tip bent over the fingers.
                for (int j = 0; j + 1 < rig.Thumb.Length; j++)
                {
                    var t = B(rig.Thumb[j]); var next = B(rig.Thumb[j + 1]);
                    if (t == null || next == null) continue;
                    var dir = (next.position - t.position).normalized;
                    var ax = Vector3.Cross(dir, palm);
                    if (ax.sqrMagnitude < 1e-6f) continue;
                    ax.Normalize();
                    float sg = Vector3.Dot(Quaternion.AngleAxis(20f, ax) * dir, palm) > 0f ? 1f : -1f;
                    t.rotation = Quaternion.AngleAxis(sg * (j == 0 ? 25f : 35f), ax) * t.rotation;
                }
            }
            // The fist's middle: between the knuckles and the curled fingers' middle joints.
            var middle2 = B(rig.Middle[1]); var middle3 = B(rig.Middle[2]);
            return middle2 != null && middle3 != null ? (middle1.position + middle2.position + middle3.position) / 3f : middle1.position;
        }

        static void Point(Transform bone, Transform child, Vector3 to)
        {
            if (bone == null || child == null) return;
            var now = child.position - bone.position;
            if (now.sqrMagnitude < 1e-10f) return;
            bone.rotation = Quaternion.FromToRotation(now, to) * bone.rotation;
        }

        /// <summary>The scale on <paramref name="bone"/>'s own axes that makes it reach <paramref name="length"/> towards <paramref name="to"/> (along its longest local axis there).</summary>
        static Vector3 Along(Transform bone, Vector3 to, float length)
        {
            var local = bone.InverseTransformPoint(to);
            float now = Vector3.Distance(bone.position, to);
            if (now < 1e-4f) return Vector3.one;
            float k = Mathf.Clamp(length / now, 0.6f, 2.5f);
            var a = new Vector3(Mathf.Abs(local.x), Mathf.Abs(local.y), Mathf.Abs(local.z));
            if (a.x >= a.y && a.x >= a.z) return new Vector3(k, 1f, 1f);
            if (a.y >= a.z) return new Vector3(1f, k, 1f);
            return new Vector3(1f, 1f, k);
        }

        void LateUpdate()
        {
            if (_arm == null) _arm = GetComponentInParent<SwordArmController>();
            // The weapon in the right hand: the fist holds its grip (the weapon's origin) and turns with it.
            var weapon = _arm != null && _arm.Sword != null ? _arm.Sword.transform : null;
            for (int i = 0; i < _bones.Count; i++)
            {
                var b = _bones[i];
                if (b.A == null || b.T == null) continue;
                var p = b.A.transform;
                switch (b.Mode)
                {
                    case Mode.Pin:
                        b.T.SetPositionAndRotation(p.TransformPoint(b.Pin), p.rotation * b.Offset);
                        break;
                    case Mode.Grip:
                        Vector3 grip; Quaternion turn;
                        if (b.Right && weapon != null) { grip = weapon.position; turn = weapon.rotation; }
                        else { grip = p.TransformPoint(SwordBuilder.GripOnForearm); turn = p.rotation; }
                        b.T.SetPositionAndRotation(grip + turn * b.Pin, turn * b.Offset);
                        break;
                    default:
                        b.T.rotation = Quaternion.Slerp(p.rotation, b.B.transform.rotation, b.Blend) * b.Offset;
                        break;
                }
            }
        }

        /// <summary>The model's size over the ragdoll's primitives, about each bone.</summary>
        public override Vector3 Bulk(BodyPartId part)
        {
            float s = Mathf.Max(0.5f, Chosen.Size);
            switch (part)
            {
                case BodyPartId.Head: return Vector3.one * (Rig.HeadBulk * s);
                case BodyPartId.Chest: case BodyPartId.Pelvis: return new Vector3(Rig.TorsoBulk, 1.05f, Rig.TorsoBulk * 1.2f) * s;
                case BodyPartId.UpperArmL: case BodyPartId.UpperArmR: case BodyPartId.LowerArmL: case BodyPartId.LowerArmR: return new Vector3(Rig.LimbBulk, 1f, Rig.LimbBulk) * s;
                default: return new Vector3(Rig.LimbBulk * 0.9f, 1f, Rig.LimbBulk * 0.9f) * s;
            }
        }

        /// <summary>
        /// The armour on a bone, after it was put on. The knight is in full plate and a closed
        /// helmet already: nothing worn is drawn on him. The warrior's own helmet and mail are shown
        /// instead of the primitives of them (<see cref="Dressed"/>), and his quilted coat is the
        /// padded coat. Anything else (a breastplate, armour on a skeleton) is drawn as the
        /// primitives, grown to show over the model, in dull steel.
        /// </summary>
        public override void Wear(GameObject worn, BodyPartId on, bool isHelmet)
        {
            bool Has(string part) => _parts.ContainsKey(part) || (_worn != null && _worn._parts.ContainsKey(part));
            bool own = Rig.FullPlate
                || (isHelmet && Has("Helmet"))
                || (worn.name == Armours.Of(ItemKind.Mail).Name && Has("Mail"))
                // The warrior's quilted coat is the padded coat.
                || (worn.name == Armours.Of(ItemKind.PaddedCoat).Name && _parts.ContainsKey("Mail"));
            if (own)
            {
                foreach (var r in worn.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;
                return;
            }
            Fit(worn.transform, on);
            foreach (var r in worn.GetComponentsInChildren<Renderer>(true))
                if (r.sharedMaterial != null) r.sharedMaterial = KayKitBody.Worn(r.sharedMaterial.color);
        }

        /// <summary>What the body wears now: the warrior's helmet and mail shown as it does.</summary>
        public override void Dressed(Outfit outfit)
        {
            var on = _worn ?? this;
            bool any = false;
            if (on._parts.TryGetValue("Helmet", out var helmet)) { helmet.SetActive(outfit.Head == ItemKind.Helmet); any |= outfit.Head == ItemKind.Helmet; }
            if (on._parts.TryGetValue("Mail", out var mail)) { mail.SetActive(outfit.Body == ItemKind.Mail); any |= outfit.Body == ItemKind.Mail; }
            if (_worn != null)
            {
                _worn.enabled = any;
                if (any) _worn.LateUpdate();
            }
        }
    }
}
