using Phazeless.Character;
using Phazeless.Core;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// A shield strapped to the outside of the left forearm: a collider of that bone, so it is as
    /// solid as the body, as heavy as it is, and is where the forearm is (a network client sees it
    /// right without being told). It is not flesh: a blade that meets it hurts nobody
    /// (<see cref="Health.TryFind"/> does not count it) and is thrown back like one that meets a
    /// weapon (<see cref="Sword"/>). SwordArmController moves the arm and makes and removes it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class Shield : MonoBehaviour
    {
        public SwordArmController Arm { get; private set; }
        public Collider Board { get; private set; }

        BodyPart _forearm;
        float _mass;

        /// <summary>The shield this collider belongs to, or null.</summary>
        public static Shield Of(Collider collider) => collider != null && collider.TryGetComponent<Shield>(out var shield) ? shield : null;

        /// <param name="normal">Which way its face looks, in the forearm's own frame (across the bone).</param>
        public static Shield Build(SwordArmController arm, ActiveRagdoll holder, ShieldTuning tuning, Vector3 normal)
        {
            var forearm = holder.Part(BodyPartId.LowerArmL);
            var go = Looks(forearm.transform, tuning);
            // Its long side along the forearm's plane upwards when the arm is raised across the body.
            var along = Vector3.Cross(normal, Vector3.down);
            go.transform.localRotation = Quaternion.LookRotation(normal, along);
            go.transform.localPosition = Vector3.down * tuning.AlongForearm + normal * (0.06f + tuning.Size.z * 0.5f);
            var shield = go.AddComponent<Shield>();
            shield.Arm = arm;
            shield.Board = go.GetComponent<Collider>();
            shield._forearm = forearm;
            shield._mass = tuning.Mass;
            SetLayer(go.transform, forearm.gameObject.layer);

            // The bones of one body do not touch each other; nor does what is strapped to them.
            foreach (var part in holder.Parts)
                foreach (var c in part.GetComponentsInChildren<Collider>())
                    if (c != shield.Board) Physics.IgnoreCollision(shield.Board, c, true);
            holder.AddWeight(forearm, tuning.Mass);
            return shield;
        }

        /// <summary>Off the arm, and out of the physics world at once (Destroy only acts at the end of the frame).</summary>
        public void Remove()
        {
            if (Arm != null && _forearm != null && _forearm.Owner != null) _forearm.Owner.AddWeight(_forearm, -_mass);
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        /// <summary>The board with its rim and boss, on no arm: its face looks along +Z. It has the board's collider and no other.</summary>
        internal static GameObject Looks(Transform parent, ShieldTuning tuning)
        {
            // The dark look: the board and its iron as below, in old planks and rusty iron (KayKitWeapons.DarkPieces).
            bool dark = Phazeless.Looks.Look.KayKitOn && KayKitWeapons.DarkPieces;
            var wood = dark ? Phazeless.Looks.PolyHaven.For(Phazeless.Looks.PolyHaven.Use.Haft) : RuntimeMaterials.Create(new Color(0.36f, 0.24f, 0.14f));
            var iron = dark ? Phazeless.Looks.PolyHaven.For(Phazeless.Looks.PolyHaven.Use.Iron) : RuntimeMaterials.Create(new Color(0.45f, 0.46f, 0.48f));
            var go = Piece(parent, "Shield", PrimitiveType.Cube, wood);
            go.transform.localScale = tuning.Size;
            if (Phazeless.Looks.Look.KayKitOn && !dark)
            {
                KayKitWeapons.DressShield(go, tuning.Size);
                return go;
            }
            // The rim and the boss are to look at only.
            foreach (float side in new[] { -1f, 1f })
            {
                Trim(go.transform, iron, new Vector3(side * 0.48f, 0f, 0.1f), new Vector3(0.05f, 1.02f, 1.3f), PrimitiveType.Cube);
                Trim(go.transform, iron, new Vector3(0f, side * 0.48f, 0.1f), new Vector3(1.02f, 0.05f, 1.3f), PrimitiveType.Cube);
            }
            Trim(go.transform, iron, new Vector3(0f, 0f, 0.5f), new Vector3(0.13f / tuning.Size.x, 0.13f / tuning.Size.y, 0.07f / tuning.Size.z), PrimitiveType.Sphere);
            return go;
        }

        /// <summary>Where the board is now and how it moves, from the bones' bodies (their Transforms lag a step behind).</summary>
        internal ItemPose Pose
        {
            get
            {
                var bone = _forearm.Body;
                var at = bone.position + bone.rotation * transform.localPosition;
                return new ItemPose { Position = at, Rotation = bone.rotation * transform.localRotation, Velocity = bone.GetPointVelocity(at), Spin = bone.angularVelocity };
            }
        }

        static GameObject Piece(Transform parent, string name, PrimitiveType shape, Material material)
        {
            var go = GameObject.CreatePrimitive(shape);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.GetComponent<Renderer>().sharedMaterial = material;
            return go;
        }

        static void Trim(Transform board, Material material, Vector3 at, Vector3 size, PrimitiveType shape)
        {
            var go = Piece(board, "Trim", shape, material);
            DestroyImmediate(go.GetComponent<Collider>());
            go.transform.localPosition = at;
            go.transform.localScale = size;
        }

        static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }
    }
}
