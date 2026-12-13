using System.IO;
using Phazeless.Core;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Generates the lit base material every runtime material is copied from (see
    /// <see cref="RuntimeMaterials"/>): a copy of Unity's built-in Default-Material, so the game
    /// looks exactly as it did with the primitives' own material. It has to be an asset in
    /// Resources: a player build only gets the shaders that assets in it use, and without it the
    /// Standard shader is left out and everything renders magenta.
    /// Menu: Phazeless > Generate Lit Material. Batch:
    /// -executeMethod Phazeless.EditorTools.LitMaterialGenerator.GenerateFromCommandLine
    /// </summary>
    public static class LitMaterialGenerator
    {
        public const string MaterialPath = "Assets/_Phazeless/Resources/" + RuntimeMaterials.BaseResourcePath + ".mat";
        public const string ShaderName = "Standard";

        [MenuItem("Phazeless/Generate Lit Material", priority = 21)]
        public static void Generate()
        {
            var mat = GenerateMaterial();
            if (mat != null) Debug.Log($"[Phazeless] Lit material {MaterialPath}: shader {mat.shader.name}");
        }

        /// <summary>For -executeMethod: exits the editor with code 1 if the material is not right.</summary>
        public static void GenerateFromCommandLine()
        {
            var mat = GenerateMaterial();
            if (mat != null) Debug.Log($"[Phazeless] Lit material {MaterialPath}: shader {mat.shader.name}");
            else EditorApplication.Exit(1);
        }

        /// <summary>True if the asset is there and uses the Standard shader (what a player build needs).</summary>
        public static bool IsPresent()
        {
            var mat = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            return mat != null && mat.shader != null && mat.shader.name == ShaderName;
        }

        /// <summary>
        /// Creates the material if it is missing or no longer uses the Standard shader (an existing
        /// good one is kept, with its GUID). Returns it, or null on failure (logged).
        /// </summary>
        public static Material GenerateMaterial()
        {
            if (IsPresent()) return AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);

            var source = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
            if (source == null)
            {
                Debug.LogError("[Phazeless] Unity's built-in Default-Material was not found.");
                return null;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(MaterialPath));
            var copy = new Material(source) { name = Path.GetFileNameWithoutExtension(MaterialPath) };
            if (AssetDatabase.LoadAssetAtPath<Material>(MaterialPath) != null)
            {
                // There, but with the wrong shader: overwrite its contents and keep the GUID.
                var existing = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
                existing.shader = copy.shader;
                existing.CopyPropertiesFromMaterial(copy);
                EditorUtility.SetDirty(existing);
                Object.DestroyImmediate(copy);
            }
            else
            {
                AssetDatabase.CreateAsset(copy, MaterialPath);
            }
            AssetDatabase.SaveAssets();
            AssetDatabase.ImportAsset(MaterialPath, ImportAssetOptions.ForceUpdate);

            if (!IsPresent())
            {
                Debug.LogError($"[Phazeless] {MaterialPath} was not created with the {ShaderName} shader.");
                return null;
            }
            return AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
        }
    }
}
