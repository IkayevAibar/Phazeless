using System.Collections.Generic;
using Phazeless.Character;
using Phazeless.Combat;
using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// The dark look's body model: "Medieval Knight | Sculpture | Game ready" by by__Rx (CC BY 4.0,
    /// ThirdParty/Knight/LICENSE.txt), a full suit of plate on a Mixamo skeleton, worn by a physics
    /// ragdoll as <see cref="KayKitBody"/> wears a KayKit character: every frame after the bones
    /// have moved, the model's hips, chest, head, shoulders, elbows, hip joints, knees and ankles
    /// are put where the ragdoll's are and turned as its bones are; the spine and the neck turn
    /// part of the way between their neighbours; the fingers keep a closed grip. The right hand
    /// holds the weapon's grip and turns with the weapon, so the fist stays round the handle as
    /// the wrist bends. The model's limbs and torso are stretched along themselves, once, to the
    /// ragdoll's lengths; the brute and the warden wear it bigger, as their bones are broader.
    /// Only looks: no collider, body or joint is changed, and the primitives are not drawn.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    public sealed class KnightBody : BodyModel
    {
        /// <summary>How a knight looks: what tells the player, the brute and the warden apart.</summary>
        public struct Choice
        {
            /// <summary>Tints of the plate (texture sets 1 and 2), of the cloth and leather (set 3), of the crest.</summary>
            public Color Plate, Cloth, Crest;
            public bool HasCrest;
            /// <summary>0..1: how much of the metal is eaten by rust.</summary>
            public float Rust;
            /// <summary>The grade's brightness (dirtier, blackened plate: lower).</summary>
            public float Bright;
            /// <summary>The model's size over a person's: 1, more for the broad-boned brute and warden.</summary>
            public float Size;
        }

        const string PrefabPath = "Knight/Knight";
        /// <summary>Metres per model unit for a person (the model stands 2.9 units, helmet and all).</summary>
        public const float Scale = 0.66f;
        /// <summary>The middle of the helmet from the head bone, in model units (its helmet, visor and cheek pieces together; forward a little less than measured, as part of it is skinned to the neck).</summary>
        static readonly Vector3 HelmetCentre = new Vector3(0f, 0.15f, 0.04f);
        /// <summary>The feet a little smaller than modelled: the model's sabatons are 30 cm long, the ragdoll's feet 24.</summary>
        const float FootScale = 0.85f;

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

        /// <summary>The model's joints in the order they are set (parents first): which ragdoll bone each follows and how.</summary>
        static readonly (string Bone, BodyPartId A, BodyPartId B, Mode Mode, float Blend)[] Map =
        {
            ("Hips", BodyPartId.Pelvis, BodyPartId.Pelvis, Mode.Pin, 0f),
            ("Spine", BodyPartId.Pelvis, BodyPartId.Chest, Mode.Blend, 0.33f),
            ("Spine1", BodyPartId.Pelvis, BodyPartId.Chest, Mode.Blend, 0.67f),
            ("Spine2", BodyPartId.Chest, BodyPartId.Chest, Mode.Pin, 0f),
            ("Neck", BodyPartId.Chest, BodyPartId.Head, Mode.Blend, 0.5f),
            ("Head", BodyPartId.Head, BodyPartId.Head, Mode.Pin, 0f),
            ("LeftArm", BodyPartId.UpperArmL, BodyPartId.UpperArmL, Mode.Pin, 0f),
            ("LeftForeArm", BodyPartId.LowerArmL, BodyPartId.LowerArmL, Mode.Pin, 0f),
            ("LeftHand", BodyPartId.LowerArmL, BodyPartId.LowerArmL, Mode.Grip, 0f),
            ("RightArm", BodyPartId.UpperArmR, BodyPartId.UpperArmR, Mode.Pin, 0f),
            ("RightForeArm", BodyPartId.LowerArmR, BodyPartId.LowerArmR, Mode.Pin, 0f),
            ("RightHand", BodyPartId.LowerArmR, BodyPartId.LowerArmR, Mode.Grip, 0f),
            ("LeftUpLeg", BodyPartId.ThighL, BodyPartId.ThighL, Mode.Pin, 0f),
            ("LeftLeg", BodyPartId.ShinL, BodyPartId.ShinL, Mode.Pin, 0f),
            ("LeftFoot", BodyPartId.FootL, BodyPartId.FootL, Mode.Pin, 0f),
            ("RightUpLeg", BodyPartId.ThighR, BodyPartId.ThighR, Mode.Pin, 0f),
            ("RightLeg", BodyPartId.ShinR, BodyPartId.ShinR, Mode.Pin, 0f),
            ("RightFoot", BodyPartId.FootR, BodyPartId.FootR, Mode.Pin, 0f),
        };

        readonly List<Bone> _bones = new List<Bone>();
        ActiveRagdoll _ragdoll;
        SwordArmController _arm;
        Transform _hips;
        public Choice Chosen { get; private set; }
        public override Transform Hips => _hips;

        /// <summary>Measurements only: no knights (the KayKit characters instead), to compare frame times.</summary>
        internal static bool Off;
        public override bool HasHands => true;

        static GameObject _prefab;
        static Shader _shader;
        static bool? _present;
        static readonly Dictionary<string, Material> Materials = new Dictionary<string, Material>();
        static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            _prefab = null; _shader = null; _present = null;
            Materials.Clear(); Textures.Clear();
        }

        /// <summary>The knight and its shader are in this build.</summary>
        public static bool Present
        {
            get
            {
                if (!_present.HasValue)
                {
                    _prefab = Resources.Load<GameObject>(PrefabPath);
                    _shader = Resources.Load<Shader>(PolyHaven.ShaderPath);
                    _present = _prefab != null && _shader != null && _shader.isSupported && Texture(1, "Colour") != null;
                }
                return _present.Value;
            }
        }

        static Texture2D Texture(int set, string map)
        {
            string path = $"Knight/Knight_{set}_{map}";
            if (Textures.TryGetValue(path, out var t) && t != null) return t;
            t = Resources.Load<Texture2D>(path);
            Textures[path] = t;
            return t;
        }

        /// <summary>One shared material per texture set and look: the set's textures by the model's UVs, graded as the dark look's surfaces.</summary>
        static Material Material(int set, Color tint, Choice c)
        {
            string key = $"{set}/{ColorUtility.ToHtmlStringRGB(tint)}/{c.Rust:F2}/{c.Bright:F2}";
            if (Materials.TryGetValue(key, out var m) && m != null) return m;
            var colour = Texture(set, "Colour");
            m = new Material(_shader) { name = "Knight " + set, color = tint, mainTexture = colour };
            m.EnableKeyword("GRIM_UV");
            m.SetTexture("_AlbedoA", colour);
            m.SetTexture("_NormalA", Texture(set, "Normal"));
            m.SetTexture("_ArmA", Texture(set, "Arm"));
            m.SetFloat("_Saturation", 0.85f); m.SetFloat("_Darken", c.Bright); m.SetFloat("_Noise", 0f);
            // No world grime: it would slide over a moving body. Metal at a third: full metal
            // reflects a sky this dungeon does not have and goes black (the plate is all metal).
            m.SetFloat("_Edge", 0.3f); m.SetFloat("_Low", 0f); m.SetFloat("_Rough", 0.3f);
            m.SetFloat("_Metal", 0.3f); m.SetFloat("_AO", 1f); m.SetFloat("_Rust", c.Rust);
            Materials[key] = m;
            return m;
        }

        /// <summary>
        /// Puts the knight on a ragdoll that has just been built (standing in its build pose: every
        /// bone's rotation that of the root). Null if the knight is not in this build.
        /// </summary>
        public static KnightBody Dress(ActiveRagdoll ragdoll, Choice choice)
        {
            if (ragdoll == null || ragdoll.Parts == null || ragdoll.Parts.Length == 0 || !Present) return null;
            var root = ragdoll.transform;
            var holder = new GameObject("Knight Body");
            holder.transform.SetParent(root, false);
            holder.transform.localScale = Vector3.one * (Scale * Mathf.Max(0.5f, choice.Size));
            var model = Instantiate(_prefab, holder.transform, false);
            model.name = "Knight";
            foreach (var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                r.updateWhenOffscreen = true;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                if (r.name == "Crest")
                {
                    r.sharedMaterial = Material(2, choice.Crest, choice);
                    r.gameObject.SetActive(choice.HasCrest);
                }
                else r.sharedMaterials = new[] { Material(1, choice.Plate, choice), Material(2, choice.Plate, choice), Material(3, choice.Cloth, choice) };
            }

            var body = ragdoll.gameObject.AddComponent<KnightBody>();
            body._ragdoll = ragdoll;
            body.Chosen = choice;
            body.Model = holder;
            var all = new Dictionary<string, Transform>();
            foreach (var t in model.GetComponentsInChildren<Transform>(true)) all[t.name] = t;
            if (!all.TryGetValue("Hips", out var hips)) { DestroyImmediate(holder); Destroy(body); return null; }
            body._hips = hips;
            body.Fit(ragdoll, root, all, model.transform);
            HidePrimitives(ragdoll);
            body.LateUpdate();
            return body;
        }

        /// <summary>The model put into the ragdoll's build pose and stretched to its lengths; the bones that follow it found.</summary>
        void Fit(ActiveRagdoll ragdoll, Transform root, Dictionary<string, Transform> all, Transform modelRoot)
        {
            var up = root.up;
            var down = -up;
            Transform B(string name) => all.TryGetValue(name, out var t) ? t : null;
            Vector3 P(BodyPartId id) => ragdoll.Part(id).transform.position;
            var hips = B("Hips");

            // The model's hips on the ragdoll's pelvis.
            Model.transform.position += P(BodyPartId.Pelvis) - hips.position;

            // Legs straight down, the feet flat as they stood.
            foreach (var s in new[] { "Left", "Right" })
            {
                var foot = B(s + "Foot");
                var flat = foot.rotation;
                Point(B(s + "UpLeg"), B(s + "Leg"), down);
                Point(B(s + "Leg"), foot, down);
                foot.rotation = flat;
                foot.localScale *= FootScale;
            }

            // Arms hanging, palms to the thighs, the fists closed round a grip that runs fore and aft.
            var grips = new Dictionary<string, Vector3>();
            foreach (var s in new[] { "Left", "Right" })
            {
                var arm = B(s + "Arm"); var hand = B(s + "Hand");
                // Mixamo's T-pose has the palms down.
                var palmLocal = hand.InverseTransformDirection(down);
                Point(arm, B(s + "ForeArm"), down);
                Point(B(s + "ForeArm"), hand, down);
                Point(hand, B(s + "HandMiddle1"), down);
                var inward = s == "Left" ? root.right : -root.right;
                var palm = Vector3.ProjectOnPlane(hand.TransformDirection(palmLocal), up);
                if (palm.sqrMagnitude > 1e-6f) arm.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(palm, inward, up), up) * arm.rotation;
                grips[s] = Fist(all, s, hand, inward);
            }

            // Where each joint goes on the ragdoll (world, in the build pose). The model's torso is
            // shorter than the ragdoll's: the chest and head go up with the shoulders.
            var lift = (P(BodyPartId.UpperArmL) + P(BodyPartId.UpperArmR)) * 0.5f - (B("LeftArm").position + B("RightArm").position) * 0.5f;
            // The helmet round the ragdoll's head ball, where blows to the head land.
            var head = ragdoll.Part(BodyPartId.Head).transform;
            var ball = head.Find("Visual");
            var ballCentre = ball != null ? ball.position : head.position + up * 0.13f;
            float unit = Model.transform.lossyScale.y;
            var pins = new Dictionary<string, Vector3>
            {
                ["Hips"] = hips.position,
                ["Spine2"] = B("Spine2").position + lift,
                ["Head"] = ballCentre - root.TransformDirection(HelmetCentre) * unit,
            };
            foreach (var (name, a, _, mode, _) in Map)
            {
                if (mode == Mode.Blend || pins.ContainsKey(name)) continue;
                var part = ragdoll.Part(a);
                if (mode == Mode.Grip)
                {
                    // The fist's middle on the grip.
                    string s = name.StartsWith("Left") ? "Left" : "Right";
                    pins[name] = part.transform.TransformPoint(SwordBuilder.GripOnForearm) + (B(name).position - grips[s]);
                }
                else if (name.EndsWith("Foot"))
                {
                    // The model's sole on the ragdoll's: its ankle as high above it as the model's is.
                    string s = name.StartsWith("Left") ? "Left" : "Right";
                    float modelAnkle = Vector3.Dot(B(name).position - B(s + "Toe_End").position, up);
                    var visual = part.transform.Find("Visual");
                    float ankle = visual != null ? -(visual.localPosition.y - visual.localScale.y * 0.5f) : 0.07f;
                    pins[name] = part.transform.position + up * (modelAnkle - ankle);
                }
                else pins[name] = part.transform.position;
            }

            // Each limb bone stretched along itself to the length between its pins; the spine so
            // that the chest comes to its pin. Measured while the model is whole, applied after.
            var stretch = new List<(Transform, Vector3)>();
            void Limb(string bone, string next)
            {
                var b = B(bone); var n = B(next);
                if (b != null && n != null) stretch.Add((b, Along(b, n.position, Vector3.Distance(pins[bone], pins[next]))));
            }
            foreach (var s in new[] { "Left", "Right" })
            {
                Limb(s + "UpLeg", s + "Leg"); Limb(s + "Leg", s + "Foot");
                Limb(s + "Arm", s + "ForeArm"); Limb(s + "ForeArm", s + "Hand");
            }
            var spine = B("Spine");
            stretch.Add((spine, Along(spine, B("Spine2").position, Vector3.Distance(spine.position, pins["Spine2"]))));

            // The pinned joints out of the hierarchy (no stretch is passed on; they are set in world space every frame), then stretched.
            foreach (var (name, _, _, mode, _) in Map)
                if (mode != Mode.Blend && name != "Hips") B(name).SetParent(modelRoot, true);
            foreach (var (b, k) in stretch) b.localScale = Vector3.Scale(b.localScale, k);

            foreach (var (name, a, bPart, mode, blend) in Map)
            {
                var t = B(name);
                var part = ragdoll.Part(a);
                var bone = new Bone { T = t, A = part, B = ragdoll.Part(bPart), Mode = mode, Blend = blend, Offset = Quaternion.Inverse(part.transform.rotation) * t.rotation, Right = name.StartsWith("Right") };
                if (mode == Mode.Pin) bone.Pin = part.transform.InverseTransformPoint(pins[name]);
                else if (mode == Mode.Grip)
                    bone.Pin = Quaternion.Inverse(part.transform.rotation) * (pins[name] - part.transform.TransformPoint(SwordBuilder.GripOnForearm));
                if (mode != Mode.Blend) t.position = pins[name];
                _bones.Add(bone);
            }
        }

        /// <summary>
        /// The fingers closed round a grip running across the hand (along the knuckles): each joint
        /// of the four fingers bent towards the palm, the thumb across. Returns the fist's middle,
        /// where the grip goes.
        /// </summary>
        static Vector3 Fist(Dictionary<string, Transform> all, string side, Transform hand, Vector3 palm)
        {
            Transform B(string name) => all.TryGetValue(side + name, out var t) ? t : null;
            var middle1 = B("HandMiddle1");
            if (middle1 == null) return hand.position;
            var along = (middle1.position - hand.position).normalized;
            var axis = Vector3.Cross(along, palm).normalized;
            // The sign that turns a finger towards the palm.
            float sign = Vector3.Dot(Quaternion.AngleAxis(30f, axis) * along, palm) > 0f ? 1f : -1f;
            var bend = new[] { 72f, 88f, 60f };
            foreach (var f in new[] { "Index", "Middle", "Ring", "Pinky" })
                for (int j = 1; j <= 3; j++)
                {
                    var t = B("Hand" + f + j);
                    if (t != null) t.rotation = Quaternion.AngleAxis(sign * bend[j - 1], axis) * t.rotation;
                }
            // The thumb: towards the palm, then its tip bent over the fingers.
            var thumb1 = B("HandThumb1"); var thumb2 = B("HandThumb2");
            if (thumb1 != null && thumb2 != null)
            {
                for (int j = 1; j <= 3; j++)
                {
                    var t = B("HandThumb" + j); var next = B("HandThumb" + (j + 1));
                    if (t == null || next == null) continue;
                    var dir = (next.position - t.position).normalized;
                    var ax = Vector3.Cross(dir, palm);
                    if (ax.sqrMagnitude < 1e-6f) continue;
                    ax.Normalize();
                    float sg = Vector3.Dot(Quaternion.AngleAxis(20f, ax) * dir, palm) > 0f ? 1f : -1f;
                    t.rotation = Quaternion.AngleAxis(sg * (j == 1 ? 25f : 35f), ax) * t.rotation;
                }
            }
            // The fist's middle: between the knuckles and the curled fingers' middle joints.
            var middle2 = B("HandMiddle2"); var middle3 = B("HandMiddle3");
            return middle2 != null && middle3 != null ? (middle1.position + middle2.position + middle3.position) / 3f : middle1.position;
        }

        static void Point(Transform bone, Transform child, Vector3 to)
        {
            if (bone == null || child == null) return;
            var now = child.position - bone.position;
            if (now.sqrMagnitude < 1e-8f) return;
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
            if (_arm == null) _arm = GetComponent<SwordArmController>();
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

        /// <summary>The knight's size over the ragdoll's primitives, about each bone (its helmet, its plate).</summary>
        public override Vector3 Bulk(BodyPartId part)
        {
            float s = Mathf.Max(0.5f, Chosen.Size);
            switch (part)
            {
                case BodyPartId.Head: return Vector3.one * (1.3f * s);
                case BodyPartId.Chest: case BodyPartId.Pelvis: return new Vector3(1.3f, 1.05f, 1.6f) * s;
                case BodyPartId.UpperArmL: case BodyPartId.UpperArmR: case BodyPartId.LowerArmL: case BodyPartId.LowerArmR: return new Vector3(1.6f, 1f, 1.6f) * s;
                default: return new Vector3(1.35f, 1f, 1.35f) * s;
            }
        }

        /// <summary>
        /// Worn armour is not drawn on the knight: he is in full plate and a closed helmet already,
        /// and padding, mail or a breastplate drawn as boxes over that would only hide it.
        /// </summary>
        public override void Wear(GameObject worn, BodyPartId on, bool isHelmet)
        {
            foreach (var r in worn.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;
        }
    }
}
