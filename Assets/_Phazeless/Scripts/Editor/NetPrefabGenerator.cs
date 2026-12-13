using System.IO;
using Phazeless.Net;
using Unity.Netcode;
using UnityEditor;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Generates the thin network prefabs the runtime loads from code. A prefab is only a root
    /// with a NetworkObject and our NetworkBehaviour: Netcode can only spawn objects whose
    /// NetworkObject got its GlobalObjectIdHash from an asset in the editor, so this much has
    /// to be an asset. The body itself is still built from code when the object spawns.
    /// Menu: Phazeless > Generate Network Prefabs. Batch:
    /// -executeMethod Phazeless.EditorTools.NetPrefabGenerator.GenerateFromCommandLine
    /// </summary>
    public static class NetPrefabGenerator
    {
        public const string CharacterPrefabPath = "Assets/_Phazeless/Resources/" + NetCharacter.ResourcePath + ".prefab";

        [MenuItem("Phazeless/Generate Network Prefabs", priority = 20)]
        public static void Generate()
        {
            uint hash = GenerateCharacterPrefab();
            Debug.Log($"[Phazeless] Network prefab {CharacterPrefabPath}: GlobalObjectIdHash {hash}");
        }

        /// <summary>For -executeMethod: exits the editor with code 1 if the prefab has no hash.</summary>
        public static void GenerateFromCommandLine()
        {
            uint hash = GenerateCharacterPrefab();
            Debug.Log($"[Phazeless] Network prefab {CharacterPrefabPath}: GlobalObjectIdHash {hash}");
            if (hash == 0) EditorApplication.Exit(1);
        }

        /// <summary>
        /// Creates the prefab if it is missing (an existing one is kept: recreating the asset
        /// would change its hash, which every peer must agree on) and returns its hash.
        /// </summary>
        public static uint GenerateCharacterPrefab()
        {
            var existing = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefabPath);
            if (existing == null || existing.GetComponent<NetworkObject>() == null || existing.GetComponent<NetCharacter>() == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CharacterPrefabPath));
                var go = new GameObject("NetCharacter");
                try
                {
                    // NetworkObject first: it must come before the NetworkBehaviours.
                    go.AddComponent<NetworkObject>();
                    go.AddComponent<NetCharacter>();
                    PrefabUtility.SaveAsPrefabAsset(go, CharacterPrefabPath);
                }
                finally
                {
                    Object.DestroyImmediate(go);
                }
            }

            // The hash is assigned in NetworkObject.OnValidate from the asset's GlobalObjectId (GUID +
            // file id), in memory. A reimport makes sure that has run; then the value is written into
            // the asset file, which is what gets committed and what a player build is made from.
            AssetDatabase.ImportAsset(CharacterPrefabPath, ImportAssetOptions.ForceUpdate);
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefabPath);
            var networkObject = prefab != null ? prefab.GetComponent<NetworkObject>() : null;
            if (networkObject == null) return 0u;
            uint hash = networkObject.PrefabIdHash;
            if (hash != 0 && StoredHash() != hash)
            {
                EditorUtility.SetDirty(networkObject);
                PrefabUtility.SavePrefabAsset(prefab);
                AssetDatabase.SaveAssets();
            }
            uint stored = StoredHash();
            if (stored != hash)
            {
                Debug.LogError($"[Phazeless] {CharacterPrefabPath}: hash in memory {hash}, in the asset file {stored}");
                return 0u;
            }
            return hash;
        }

        /// <summary>GlobalObjectIdHash as written in the prefab's YAML (0 if missing).</summary>
        public static uint StoredHash()
        {
            if (!File.Exists(CharacterPrefabPath)) return 0u;
            var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(CharacterPrefabPath), @"^\s*GlobalObjectIdHash:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.Multiline);
            return match.Success && uint.TryParse(match.Groups[1].Value, out uint value) ? value : 0u;
        }
    }
}
