using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// How the KayKit models (Assets/_Phazeless/ThirdParty/KayKit, CC0) are imported: meshes and
    /// bones only. No materials (the game makes its own from the project's lit material and the
    /// pack's texture, see Phazeless.Looks.KayKit), no animations (the bodies are physics
    /// ragdolls whose bones drive the model), no cameras or lights, and no Animator: nothing on
    /// them moves by itself.
    /// </summary>
    public sealed class KayKitImport : AssetPostprocessor
    {
        public const string Root = "Assets/_Phazeless/ThirdParty/KayKit/";

        /// <summary>Raised whenever the settings below change: the packs are imported again.</summary>
        public override uint GetVersion() => 2;

        void OnPreprocessModel()
        {
            if (!assetPath.StartsWith(Root, System.StringComparison.Ordinal)) return;
            var m = (ModelImporter)assetImporter;
            m.materialImportMode = ModelImporterMaterialImportMode.None;
            m.importAnimation = false;
            // Generic, not None: with no rig the characters' skinned meshes come in as rigid ones.
            m.animationType = ModelImporterAnimationType.Generic;
            m.avatarSetup = ModelImporterAvatarSetup.NoAvatar;
            m.importCameras = false;
            m.importLights = false;
            m.importBlendShapes = false;
            m.importVisibility = false;
            m.isReadable = false;
            m.addCollider = false;
            m.importAnimatedCustomProperties = false;
            m.optimizeGameObjects = false;
            m.meshCompression = ModelImporterMeshCompression.Off;
        }

        void OnPreprocessTexture()
        {
            if (!assetPath.StartsWith(Root, System.StringComparison.Ordinal)) return;
            var t = (TextureImporter)assetImporter;
            // Small colour atlases: a mip of them blends neighbouring swatches into mud.
            t.mipmapEnabled = false;
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            t.textureCompression = TextureImporterCompression.Uncompressed;
        }

        /// <summary>Batch: re-import the packs with the settings above.</summary>
        public static void ReimportFromCommandLine()
        {
            AssetDatabase.ImportAsset(Root.TrimEnd('/'), ImportAssetOptions.ImportRecursive | ImportAssetOptions.ForceUpdate);
            Debug.Log("[Phazeless] KayKit re-imported");
        }
    }
}
