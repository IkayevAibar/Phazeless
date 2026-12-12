using System.Linq;
using Phazeless.Sandbox;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Creates Assets/_Phazeless/Scenes/Sandbox.unity (one GameObject with SandboxBootstrap)
    /// and adds it to Build Settings. Runs once automatically the first time the project is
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
            go.AddComponent<SandboxBootstrap>();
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

        [MenuItem("Phazeless/Open Sandbox Scene", priority = 1)]
        public static void Open()
        {
            if (!System.IO.File.Exists(ScenePath)) { CreateAndOpen(); return; }
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(ScenePath);
        }
    }
}
