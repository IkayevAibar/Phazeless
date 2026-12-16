using Phazeless.Character;
using UnityEngine;

namespace Phazeless.Combat
{
    /// <summary>
    /// A one-handed mace out of primitives, held like the sword (<see cref="SwordBuilder"/>): a
    /// wooden haft and a flanged iron head. Shorter, and its weight is far out: the balance point
    /// is most of the way to the head, so it is slow to start and to stop. Both the haft and the
    /// head strike; what each is worth is in <see cref="WeaponStats.NewMace"/>.
    /// </summary>
    public static class MaceBuilder
    {
        public const float Mass = 2f;
        const float HaftStart = 0.12f;
        const float HeadZ = 0.64f;
        const float HeadSize = 0.12f;
        const float HaftThickness = 0.04f;
        /// <summary>Grip to the far end of the head.</summary>
        public const float Length = HeadZ + HeadSize * 0.5f;

        public static Sword Build(ActiveRagdoll wielder, Quaternion? rotation = null)
        {
            var go = SwordBuilder.InHand(wielder, "Mace", rotation);
            Looks(go.transform);
            SwordBuilder.Hand(go.transform, wielder);
            var (shaft, head) = Colliders(go);

            var mace = SwordBuilder.Hold(go, wielder, shaft, Length, Mass, 0.48f, new Vector3(0.11f, 0.11f, 0.02f));
            mace.Head = head;
            mace.BladeStart = HaftStart;
            mace.Stats = CombatSettings.Active.Mace.Clone();
            return mace;
        }

        /// <summary>What a mace looks like, without a hand.</summary>
        internal static void Looks(Transform mace)
        {
            var wood = new Color(0.33f, 0.21f, 0.12f);
            var iron = new Color(0.30f, 0.31f, 0.34f);

            SwordBuilder.Visual(mace, "Haft", PrimitiveType.Cylinder, new Vector3(0f, 0f, 0.24f),
                new Vector3(0.034f, 0.36f, 0.034f), Quaternion.Euler(90f, 0f, 0f), wood, false);
            SwordBuilder.Visual(mace, "Core", PrimitiveType.Sphere, new Vector3(0f, 0f, HeadZ),
                new Vector3(0.09f, 0.09f, 0.12f), Quaternion.identity, iron, false);
            for (int i = 0; i < 4; i++)
                SwordBuilder.Visual(mace, "Flange", PrimitiveType.Cube, new Vector3(0f, 0f, HeadZ),
                    new Vector3(0.014f, 0.135f, 0.11f), Quaternion.Euler(0f, 0f, 45f * i), iron, false);
        }

        internal static (BoxCollider Shaft, BoxCollider Head) Colliders(GameObject go)
        {
            var steel = SwordBuilder.Steel();
            float haft = HeadZ - HeadSize * 0.5f - HaftStart;
            var shaft = go.AddComponent<BoxCollider>();
            shaft.center = new Vector3(0f, 0f, HaftStart + haft * 0.5f);
            shaft.size = new Vector3(HaftThickness, HaftThickness, haft);
            shaft.sharedMaterial = steel;
            var head = go.AddComponent<BoxCollider>();
            head.center = new Vector3(0f, 0f, HeadZ);
            head.size = Vector3.one * HeadSize;
            head.sharedMaterial = steel;
            return (shaft, head);
        }
    }
}
