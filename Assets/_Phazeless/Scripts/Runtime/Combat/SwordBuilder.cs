using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// Builds a placeholder arming sword out of primitives and puts it in a ragdoll's right hand
    /// (the end of LowerArmR). Like the body, it is replaced by a real mesh later.
    ///
    /// Physics choices:
    ///  - 1.2 kg with the centre of mass and inertia of a real sword set by hand. Left to Unity,
    ///    the uniform-density blade box would put the balance point halfway up the blade and
    ///    make the sword feel like a crowbar on the wrist.
    ///  - ContinuousSpeculative, the same mode as the bones. A swung blade mostly rotates, and
    ///    sweep-based CCD (ContinuousDynamic) only sweeps the linear motion of the body, so the
    ///    tip would still tunnel. Speculative contacts account for angular motion and work
    ///    against the speculative bones.
    ///  - The blade collider is 4 cm thick although the visual blade is 1.2 cm. At 15 m/s the
    ///    tip travels 25 cm per physics step; a fatter box gives the solver a usable contact
    ///    normal and some depth to recover from when a speculative contact is missed.
    ///  - The sword hangs directly under the ragdoll root like the bones and is registered as an
    ///    attachment, so it ignores the wielder's bones and the ground probe ignores it.
    /// </summary>
    public static class SwordBuilder
    {
        public const float Mass = 1.2f;
        /// <summary>Wrist position in LowerArmR's local space (the forearm is 0.30 m long).</summary>
        public static readonly Vector3 GripOnForearm = new Vector3(0f, -0.30f, 0f);

        const float GripLength = 0.20f;
        const float GuardZ = 0.105f;
        const float BladeStart = 0.12f;
        const float BladeLength = 0.85f;
        const float BladeWidth = 0.05f;
        const float BladeVisualThickness = 0.012f;
        const float BladeColliderThickness = 0.04f;
        const float BladeColliderWidth = 0.06f;

        public static Sword Build(ActiveRagdoll wielder)
        {
            var forearm = wielder.Part(BodyPartId.LowerArmR);

            var go = new GameObject("Sword");
            go.transform.SetParent(wielder.transform, false);
            // In the forearm's current frame, whatever pose the arm is in right now.
            go.transform.SetPositionAndRotation(forearm.transform.TransformPoint(GripOnForearm), forearm.transform.rotation);

            var steel = new Color(0.78f, 0.80f, 0.84f);
            var dark = new Color(0.20f, 0.15f, 0.11f);

            // Visuals. Only the crossguard keeps its primitive collider.
            Visual(go.transform, "Blade", PrimitiveType.Cube, new Vector3(0f, 0f, BladeStart + BladeLength * 0.5f),
                new Vector3(BladeVisualThickness, BladeWidth, BladeLength), Quaternion.identity, steel, false);
            Visual(go.transform, "Grip", PrimitiveType.Capsule, new Vector3(0f, 0f, GuardZ - 0.015f - GripLength * 0.5f),
                new Vector3(0.032f, GripLength * 0.5f, 0.032f), Quaternion.Euler(90f, 0f, 0f), dark, false);
            Visual(go.transform, "Pommel", PrimitiveType.Sphere, new Vector3(0f, 0f, GuardZ - 0.015f - GripLength - 0.015f),
                Vector3.one * 0.05f, Quaternion.identity, steel, false);
            Visual(go.transform, "Hand", PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.095f, Quaternion.identity,
                wielder.SkinColor, false);
            var guard = Visual(go.transform, "Guard", PrimitiveType.Cube, new Vector3(0f, 0f, GuardZ),
                new Vector3(0.03f, 0.20f, 0.03f), Quaternion.identity, dark, true).GetComponent<Collider>();

            var material = new PhysicsMaterial("SwordSteel")
            {
                dynamicFriction = 0.25f,
                staticFriction = 0.25f,
                bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounceCombine = PhysicsMaterialCombine.Minimum,
            };

            // Colliders: the blade (deals damage) and the crossguard (catches things, no damage).
            var blade = go.AddComponent<BoxCollider>();
            blade.center = new Vector3(0f, 0f, BladeStart + BladeLength * 0.5f);
            blade.size = new Vector3(BladeColliderThickness, BladeColliderWidth, BladeLength);
            blade.sharedMaterial = material;
            guard.sharedMaterial = material;

            var rb = go.AddComponent<Rigidbody>();
            rb.mass = Mass;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rb.solverIterations = 16;
            rb.solverVelocityIterations = 8;
            rb.maxAngularVelocity = 50f;
            rb.angularDamping = 0.05f;
            // Balance point about 10 cm in front of the crossguard. About the centre of mass a real
            // arming sword has roughly 0.09 kg*m^2 across the blade; around the blade's own axis it is
            // almost nothing, which is raised here so the wrist drive stays well conditioned.
            rb.centerOfMass = new Vector3(0f, 0f, 0.20f);
            rb.inertiaTensorRotation = Quaternion.identity;
            rb.inertiaTensor = new Vector3(0.09f, 0.09f, 0.02f);

            var joint = go.AddComponent<ConfigurableJoint>();
            joint.connectedBody = forearm.Body;
            joint.anchor = Vector3.zero;
            joint.autoConfigureConnectedAnchor = true;
            joint.axis = Vector3.right;
            joint.secondaryAxis = Vector3.up;
            joint.configuredInWorldSpace = false;
            joint.xMotion = ConfigurableJointMotion.Locked;
            joint.yMotion = ConfigurableJointMotion.Locked;
            joint.zMotion = ConfigurableJointMotion.Locked;
            // Free rather than limited: guard and block hold the blade 90 degrees and more away from
            // the forearm's frame, and the wrist here also stands in for forearm rotation, which
            // the elbow joint (a hinge) cannot do. The drive alone keeps the blade where it should be.
            joint.angularXMotion = ConfigurableJointMotion.Free;
            joint.angularYMotion = ConfigurableJointMotion.Free;
            joint.angularZMotion = ConfigurableJointMotion.Free;
            joint.rotationDriveMode = RotationDriveMode.Slerp;
            joint.enablePreprocessing = false;
            joint.enableCollision = false;

            var sword = go.AddComponent<Sword>();
            sword.Bind(wielder, rb, blade, joint, BladeStart + BladeLength);
            wielder.RegisterAttachment(rb);
            return sword;
        }

        static GameObject Visual(Transform parent, string name, PrimitiveType shape, Vector3 position, Vector3 scale,
            Quaternion rotation, Color color, bool keepCollider)
        {
            var visual = GameObject.CreatePrimitive(shape);
            visual.name = name;
            // Immediate, not Destroy: a collider that lingers until the end of the frame would still
            // be picked up by the Rigidbody and by RegisterAttachment below.
            if (!keepCollider) Object.DestroyImmediate(visual.GetComponent<Collider>());
            visual.transform.SetParent(parent, false);
            visual.transform.localPosition = position;
            visual.transform.localRotation = rotation;
            visual.transform.localScale = scale;
            // Copy the primitive's own default material so it works in Built-in RP and URP alike.
            var renderer = visual.GetComponent<Renderer>();
            renderer.sharedMaterial = new Material(renderer.sharedMaterial) { color = color };
            return visual;
        }
    }
}
