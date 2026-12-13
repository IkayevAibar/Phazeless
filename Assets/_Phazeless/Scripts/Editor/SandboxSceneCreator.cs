using System.Linq;
using Phazeless.Net;
using Phazeless.Sandbox;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Creates Assets/_Phazeless/Scenes/Sandbox.unity (one GameObject with SandboxBootstrap
    /// and SandboxNetwork) and adds it to Build Settings. Runs once automatically the first time the project is
    /// opened; can be re-run from the menu Phazeless > Create Sandbox Scene.
    /// </summary>
    [InitializeOnLoad]
    public static class SandboxSceneCreator
    {
        const string ScenePath = "Assets/_Phazeless/Scenes/Sandbox.unity";
        const string AutoCreatedKey = "Phazeless.SandboxAutoCreated";

        static SandboxSceneCreator()
        {
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                if (System.IO.File.Exists(ScenePath)) return;
                if (EditorPrefs.GetBool(AutoCreatedKey + "." + Application.dataPath, false)) return;
                EditorPrefs.SetBool(AutoCreatedKey + "." + Application.dataPath, true);
                CreateAndOpen();
            };
        }

        [MenuItem("Phazeless/Create Sandbox Scene", priority = 0)]
        public static void CreateAndOpen()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;

            System.IO.Directory.CreateDirectory("Assets/_Phazeless/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var go = new GameObject("Sandbox");
            go.AddComponent<SandboxBootstrap>().SkeletonCount = 1; // the scene has an enemy; an arena made from code has none
            go.AddComponent<SandboxNetwork>(); // Host / Join; does nothing until used
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();

            var scenes = EditorBuildSettings.scenes.ToList();
            if (scenes.All(s => s.path != ScenePath))
            {
                scenes.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
                EditorBuildSettings.scenes = scenes.ToArray();
            }

            Debug.Log("[Phazeless] Sandbox scene created at " + ScenePath + ". Press Play.");
        }

        /// <summary>
        /// Adds SandboxNetwork (co-op: Host / Join) to an existing Sandbox scene that does not have
        /// it yet and saves the scene. Batch: -executeMethod Phazeless.EditorTools.SandboxSceneCreator.AddNetwork
        /// </summary>
        [MenuItem("Phazeless/Add Co-op To Sandbox Scene", priority = 2)]
        public static void AddNetwork()
        {
            if (!System.IO.File.Exists(ScenePath)) { CreateAndOpen(); return; }
            var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            var bootstrap = Object.FindAnyObjectByType<SandboxBootstrap>();
            if (bootstrap == null)
            {
                Debug.LogError("[Phazeless] " + ScenePath + " has no SandboxBootstrap.");
                return;
            }
            if (bootstrap.GetComponent<SandboxNetwork>() != null)
            {
                Debug.Log("[Phazeless] " + ScenePath + " already has SandboxNetwork.");
                return;
            }
            bootstrap.gameObject.AddComponent<SandboxNetwork>();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene);
            Debug.Log("[Phazeless] SandboxNetwork added to " + ScenePath + ".");
        }

        [MenuItem("Phazeless/Open Sandbox Scene", priority = 1)]
        public static void Open()
        {
            if (!System.IO.File.Exists(ScenePath)) { CreateAndOpen(); return; }
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(ScenePath);
        }
    }
}
