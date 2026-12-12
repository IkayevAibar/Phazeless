using UnityEngine;

namespace Phazeless.Character
{
    /// <summary>
    /// Builds a humanoid physics body (about 1.8 m tall, ~76 kg) out of Unity primitives.
    /// This is the placeholder body for the prototype; later the KayKit/Quaternius mesh
    /// will be skinned onto these same bones.
    ///
    /// Each bone GameObject sits at its joint pivot with identity rotation; the visual +
    /// collider is a child primitive offset from the pivot.
    /// All bones are siblings under the root (flat hierarchy), joints define the tree.
    /// </summary>
    public static class RagdollBuilder
    {
        struct PartSpec
        {
            public BodyPartId Id;
            public BodyPartId Parent;      // ignored for pelvis
            public Vector3 Pivot;          // in root space, feet at y = 0
            public PrimitiveType Shape;
            public Vector3 VisualOffset;   // from pivot
            public Vector3 VisualScale;
            public float Mass;
            public float Spring;
            public float Damper;
            public Vector3 Limits;         // angular X (symmetric), Y, Z in degrees
            public bool Skin;              // true = skin colour, false = clothes colour
        }

        static readonly PartSpec[] Specs =
        {
            new PartSpec { Id = BodyPartId.Pelvis, Pivot = new Vector3(0, 1.00f, 0), Shape = PrimitiveType.Cube,
                VisualOffset = Vector3.zero, VisualScale = new Vector3(0.32f, 0.20f, 0.20f), Mass = 10f },

            new PartSpec { Id = BodyPartId.Chest, Parent = BodyPartId.Pelvis, Pivot = new Vector3(0, 1.10f, 0), Shape = PrimitiveType.Cube,
                VisualOffset = new Vector3(0, 0.25f, 0), VisualScale = new Vector3(0.38f, 0.48f, 0.22f), Mass = 14f,
                Spring = 1800f, Damper = 90f, Limits = new Vector3(60, 40, 30) },

            new PartSpec { Id = BodyPartId.Head, Parent = BodyPartId.Chest, Pivot = new Vector3(0, 1.60f, 0), Shape = PrimitiveType.Sphere,
                VisualOffset = new Vector3(0, 0.13f, 0), VisualScale = Vector3.one * 0.24f, Mass = 4f,
                Spring = 400f, Damper = 20f, Limits = new Vector3(50, 60, 30), Skin = true },

            new PartSpec { Id = BodyPartId.UpperArmL, Parent = BodyPartId.Chest, Pivot = new Vector3(-0.25f, 1.52f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.15f, 0), VisualScale = new Vector3(0.11f, 0.16f, 0.11f), Mass = 2.5f,
                Spring = 600f, Damper = 30f, Limits = new Vector3(170, 90, 120) },
            new PartSpec { Id = BodyPartId.LowerArmL, Parent = BodyPartId.UpperArmL, Pivot = new Vector3(-0.25f, 1.22f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.15f, 0), VisualScale = new Vector3(0.10f, 0.16f, 0.10f), Mass = 1.8f,
                Spring = 400f, Damper = 20f, Limits = new Vector3(150, 10, 10), Skin = true },

            new PartSpec { Id = BodyPartId.UpperArmR, Parent = BodyPartId.Chest, Pivot = new Vector3(0.25f, 1.52f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.15f, 0), VisualScale = new Vector3(0.11f, 0.16f, 0.11f), Mass = 2.5f,
                Spring = 600f, Damper = 30f, Limits = new Vector3(170, 90, 120) },
            new PartSpec { Id = BodyPartId.LowerArmR, Parent = BodyPartId.UpperArmR, Pivot = new Vector3(0.25f, 1.22f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.15f, 0), VisualScale = new Vector3(0.10f, 0.16f, 0.10f), Mass = 1.8f,
                Spring = 400f, Damper = 20f, Limits = new Vector3(150, 10, 10), Skin = true },

            new PartSpec { Id = BodyPartId.ThighL, Parent = BodyPartId.Pelvis, Pivot = new Vector3(-0.10f, 0.92f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.21f, 0), VisualScale = new Vector3(0.15f, 0.22f, 0.15f), Mass = 7f,
                Spring = 1800f, Damper = 90f, Limits = new Vector3(110, 30, 40) },
            new PartSpec { Id = BodyPartId.ShinL, Parent = BodyPartId.ThighL, Pivot = new Vector3(-0.10f, 0.50f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.20f, 0), VisualScale = new Vector3(0.13f, 0.21f, 0.13f), Mass = 4f,
                Spring = 1200f, Damper = 60f, Limits = new Vector3(140, 5, 5) },
            new PartSpec { Id = BodyPartId.FootL, Parent = BodyPartId.ShinL, Pivot = new Vector3(-0.10f, 0.08f, 0), Shape = PrimitiveType.Cube,
                VisualOffset = new Vector3(0, -0.035f, 0.05f), VisualScale = new Vector3(0.10f, 0.07f, 0.24f), Mass = 1f,
                Spring = 300f, Damper = 15f, Limits = new Vector3(45, 10, 15) },

            new PartSpec { Id = BodyPartId.ThighR, Parent = BodyPartId.Pelvis, Pivot = new Vector3(0.10f, 0.92f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.21f, 0), VisualScale = new Vector3(0.15f, 0.22f, 0.15f), Mass = 7f,
                Spring = 1800f, Damper = 90f, Limits = new Vector3(110, 30, 40) },
            new PartSpec { Id = BodyPartId.ShinR, Parent = BodyPartId.ThighR, Pivot = new Vector3(0.10f, 0.50f, 0), Shape = PrimitiveType.Capsule,
                VisualOffset = new Vector3(0, -0.20f, 0), VisualScale = new Vector3(0.13f, 0.21f, 0.13f), Mass = 4f,
                Spring = 1200f, Damper = 60f, Limits = new Vector3(140, 5, 5) },
            new PartSpec { Id = BodyPartId.FootR, Parent = BodyPartId.ShinR, Pivot = new Vector3(0.10f, 0.08f, 0), Shape = PrimitiveType.Cube,
                VisualOffset = new Vector3(0, -0.035f, 0.05f), VisualScale = new Vector3(0.10f, 0.07f, 0.24f), Mass = 1f,
                Spring = 300f, Damper = 15f, Limits = new Vector3(45, 10, 15) },
        };

        /// <summary>
        /// Builds the body under <paramref name="root"/>, with the feet at the root's position.
        /// Returns parts indexed by (int)BodyPartId.
        /// </summary>
        public static BodyPart[] Build(Transform root, Color clothes, Color skin, PhysicsMaterial material)
        {
            var parts = new BodyPart[Specs.Length];
            var clothesMat = MakeMaterial(clothes);
            var skinMat = MakeMaterial(skin);

            foreach (var spec in Specs)
            {
                var go = new GameObject(spec.Id.ToString());
                go.transform.SetParent(root, false);
                go.transform.localPosition = spec.Pivot;
                go.transform.localRotation = Quaternion.identity;

                var visual = GameObject.CreatePrimitive(spec.Shape);
                visual.name = "Visual";
                visual.transform.SetParent(go.transform, false);
                visual.transform.localPosition = spec.VisualOffset;
                visual.transform.localScale = spec.VisualScale;
                visual.GetComponent<Renderer>().sharedMaterial = spec.Skin ? skinMat : clothesMat;
                var col = visual.GetComponent<Collider>();
                col.sharedMaterial = material;

                var rb = go.AddComponent<Rigidbody>();
                rb.mass = spec.Mass;
                rb.interpolation = RigidbodyInterpolation.Interpolate;
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                rb.solverIterations = 16;
                rb.solverVelocityIterations = 8;
                rb.maxAngularVelocity = 40f;
                rb.angularDamping = 0.5f;

                var part = go.AddComponent<BodyPart>();
                part.Id = spec.Id;
                part.Body = rb;
                part.BaseSpring = spec.Spring;
                part.BaseDamper = spec.Damper;
                parts[(int)spec.Id] = part;

                if (spec.Id != BodyPartId.Pelvis)
                {
                    var parent = parts[(int)spec.Parent];
                    part.Parent = parent;
                    part.Joint = CreateJoint(go, parent.Body, spec);
                    part.StartLocalRotation = Quaternion.Inverse(parent.transform.rotation) * go.transform.rotation;
                    part.SetStrength(1f);
                }
            }

            // Bones of one body never collide with each other (avoids jitter at the joints).
            var colliders = root.GetComponentsInChildren<Collider>();
            for (int i = 0; i < colliders.Length; i++)
                for (int k = i + 1; k < colliders.Length; k++)
                    Physics.IgnoreCollision(colliders[i], colliders[k], true);

            return parts;
        }

        static ConfigurableJoint CreateJoint(GameObject go, Rigidbody parent, PartSpec spec)
        {
            var j = go.AddComponent<ConfigurableJoint>();
            j.connectedBody = parent;
            j.anchor = Vector3.zero;
            j.autoConfigureConnectedAnchor = true;
            j.axis = Vector3.right;
            j.secondaryAxis = Vector3.up;
            j.configuredInWorldSpace = false;

            j.xMotion = ConfigurableJointMotion.Locked;
            j.yMotion = ConfigurableJointMotion.Locked;
            j.zMotion = ConfigurableJointMotion.Locked;
            j.angularXMotion = ConfigurableJointMotion.Limited;
            j.angularYMotion = ConfigurableJointMotion.Limited;
            j.angularZMotion = ConfigurableJointMotion.Limited;

            // Symmetric limits for now; anatomical (asymmetric) limits are a later polish step.
            j.lowAngularXLimit = new SoftJointLimit { limit = -spec.Limits.x };
            j.highAngularXLimit = new SoftJointLimit { limit = spec.Limits.x };
            j.angularYLimit = new SoftJointLimit { limit = spec.Limits.y };
            j.angularZLimit = new SoftJointLimit { limit = spec.Limits.z };

            j.rotationDriveMode = RotationDriveMode.Slerp;
            j.enablePreprocessing = false;
            j.enableCollision = false;
            return j;
        }

        static Material MakeMaterial(Color color)
        {
            // Copy the default material of a primitive so it works in Built-in RP and URP alike.
            var temp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mat = new Material(temp.GetComponent<Renderer>().sharedMaterial) { color = color };
            // Destroy is deferred to the end of the frame: deactivate the cube first so its collider
            // (a 1 m box at the world origin) is gone before any physics step or ground probe sees it.
            temp.SetActive(false);
            if (Application.isPlaying) Object.Destroy(temp); else Object.DestroyImmediate(temp);
            return mat;
        }
    }
}
