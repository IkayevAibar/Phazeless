using UnityEngine;

namespace Phazeless.Looks
{
    /// <summary>
    /// How one of the dark look's Sketchfab body models (ThirdParty/&lt;Name&gt;, baked by
    /// ModelBake) is laid out: which of its bones stands for which of the ragdoll's, how big it is
    /// and how it is drawn. Bone names with {0} take the side (<see cref="Sides"/>).
    /// </summary>
    public sealed class Rig
    {
        public string Name;
        /// <summary>Metres per model unit for a person.</summary>
        public float Scale = 1f;
        /// <summary>The middle of the head (or helmet) from the head bone, in model units along the model's axes: put on the ragdoll's head ball.</summary>
        public Vector3 HeadCentre;
        /// <summary>The feet drawn this much of their size.</summary>
        public float FootScale = 1f;
        /// <summary>The rig stands with its palms down (a T-pose); else its palms are found from how its fingers bend.</summary>
        public bool PalmsDown;
        /// <summary>Its fingers are bent into a grip here (the warrior's already hold one).</summary>
        public bool Curl = true;
        public string[] Sides = { "L", "R" };
        public string Hips, Chest, Head;
        /// <summary>A bone that is not under the hips in the model, moved there (the skeleton's spine hangs from the rig's root).</summary>
        public string UnderHips;
        /// <summary>Spine bones between the pelvis and the chest, and neck bones between the chest and the head: how far each turns towards the second.</summary>
        public (string Bone, float Blend)[] Spine = new (string, float)[0], Neck = new (string, float)[0];
        public string Arm, ForeArm, Hand, UpLeg, Leg, Foot, ToeEnd;
        /// <summary>The middle finger's three joints (where the grip goes, and which way the palm faces).</summary>
        public string[] Middle;
        /// <summary>The four fingers' joints (bent in turn) and the thumb's.</summary>
        public string[][] Fingers = new string[0][];
        public string[] Thumb = new string[0];
        /// <summary>The material's metal strength, roughness floor and saturation.</summary>
        public float Metal = 0.3f, Rough = 0.3f, Saturation = 0.85f;
        /// <summary>Its size over the ragdoll's primitives, about the head, the torso and the limbs: worn things that show are made this much bigger.</summary>
        public float HeadBulk = 1.3f, TorsoBulk = 1.3f, LimbBulk = 1.4f;
        /// <summary>Renderers of their own: shown only when worn (the warrior's "Helmet" and "Mail"); the knight's "Crest" by its look.</summary>
        public string[] Parts = new string[0];
        /// <summary>The model is in plate and a closed helmet already: no worn armour is drawn on it.</summary>
        public bool FullPlate;
        /// <summary>A model whose helmet and mail this one wears when it wears those (the skeleton: the warrior's), fitted to the same ragdoll.</summary>
        public Rig WornFrom;

        public string Of(string bone, int side) => string.Format(bone, Sides[side]);

        /// <summary>"Medieval Knight | Sculpture | Game ready" by by__Rx (CC BY 4.0): Mixamo bones, a T-pose.</summary>
        public static readonly Rig Knight = new Rig
        {
            Name = "Knight", Scale = 0.66f, HeadCentre = new Vector3(0f, 0.15f, 0.04f), FootScale = 0.85f, PalmsDown = true,
            Sides = new[] { "Left", "Right" },
            Hips = "Hips", Chest = "Spine2", Head = "Head",
            Spine = new[] { ("Spine", 0.33f), ("Spine1", 0.67f) }, Neck = new[] { ("Neck", 0.5f) },
            Arm = "{0}Arm", ForeArm = "{0}ForeArm", Hand = "{0}Hand", UpLeg = "{0}UpLeg", Leg = "{0}Leg", Foot = "{0}Foot", ToeEnd = "{0}Toe_End",
            Middle = new[] { "{0}HandMiddle1", "{0}HandMiddle2", "{0}HandMiddle3" },
            Fingers = new[] { "Index", "Middle", "Ring", "Pinky" }.Select3(f => "{0}Hand" + f),
            Thumb = new[] { "{0}HandThumb1", "{0}HandThumb2", "{0}HandThumb3", "{0}HandThumb4" },
            HeadBulk = 1.3f, TorsoBulk = 1.3f, LimbBulk = 1.5f,
            Parts = new[] { "Crest" }, FullPlate = true,
        };

        /// <summary>"Warrior" by kolopolo (CC BY 4.0): Blender metarig bones, holding a sword and shield (fingers already closed).</summary>
        public static readonly Rig Warrior = new Rig
        {
            Name = "Warrior", Scale = 0.95f, HeadCentre = new Vector3(0f, 0.056f, 0.018f), Curl = false,
            Hips = "spine", Chest = "spine.003", Head = "spine.006",
            Spine = new[] { ("spine.001", 0.33f), ("spine.002", 0.67f) }, Neck = new[] { ("spine.004", 0.33f), ("spine.005", 0.67f) },
            Arm = "upper_arm.{0}", ForeArm = "forearm.{0}", Hand = "hand.{0}", UpLeg = "thigh.{0}", Leg = "shin.{0}", Foot = "foot.{0}", ToeEnd = "toe.{0}_end",
            Middle = new[] { "f_middle.01.{0}", "f_middle.02.{0}", "f_middle.03.{0}" },
            Metal = 0.3f, Rough = 0.35f, Saturation = 0.8f,
            HeadBulk = 1.2f, TorsoBulk = 1.05f, LimbBulk = 1.35f,
            Parts = new[] { "Helmet", "Mail" },
        };

        /// <summary>"Skeleton animated" by danielmclogan (CC BY 4.0): 3ds Max Biped bones, arms hanging.</summary>
        public static readonly Rig Skeleton = new Rig
        {
            Name = "Skeleton", Scale = 1.1f, HeadCentre = new Vector3(0f, 0.03f, 0.03f),
            Hips = "Bip01_Pelvis", Chest = "Bip01_Spine4", Head = "Bip01_Head1", UnderHips = "Bip01_Spine",
            Spine = new[] { ("Bip01_Spine", 0.25f), ("Bip01_Spine1", 0.5f), ("Bip01_Spine2", 0.75f) }, Neck = new[] { ("Bip01_Neck1", 0.5f) },
            Arm = "Bip01_{0}_UpperArm", ForeArm = "Bip01_{0}_Forearm", Hand = "Bip01_{0}_Hand", UpLeg = "Bip01_{0}_Thigh", Leg = "Bip01_{0}_Calf", Foot = "Bip01_{0}_Foot", ToeEnd = "{0}Toeeff",
            Middle = new[] { "Bip01_{0}_Finger2", "Bip01_{0}_Finger21", "Bip01_{0}_Finger22" },
            Fingers = new[]
            {
                new[] { "Bip01_{0}_Finger1", "Bip01_{0}_Finger11", "Bip01_{0}_Finger12" }, new[] { "Bip01_{0}_Finger2", "Bip01_{0}_Finger21", "Bip01_{0}_Finger22" },
                new[] { "Bip01_{0}_Finger3", "Bip01_{0}_Finger31", "Bip01_{0}_Finger32" }, new[] { "Bip01_{0}_Finger4", "Bip01_{0}_Finger41", "Bip01_{0}_Finger42" },
            },
            Thumb = new[] { "Bip01_{0}_Finger0", "Bip01_{0}_Finger01", "Bip01_{0}_Finger02" },
            Metal = 0f, Rough = 0.55f, Saturation = 0.7f,
            HeadBulk = 1.15f, TorsoBulk = 1.05f, LimbBulk = 1.1f,
            WornFrom = Warrior,
        };

    }

    static class RigNames
    {
        /// <summary>Joints 1..3 of each named finger.</summary>
        public static string[][] Select3(this string[] fingers, System.Func<string, string> prefix)
        {
            var r = new string[fingers.Length][];
            for (int i = 0; i < fingers.Length; i++) r[i] = new[] { prefix(fingers[i]) + "1", prefix(fingers[i]) + "2", prefix(fingers[i]) + "3" };
            return r;
        }
    }
}
