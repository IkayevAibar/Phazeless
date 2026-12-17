using System.Linq;
using Phazeless.Menu;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Creates Assets/_Phazeless/Scenes/Menu.unity (one GameObject with MenuBootstrap) and puts
    /// the scenes in the build in their order: Menu (the built game starts there and goes straight
    /// on into the Dungeon scene when given any -phazeless... option), Dungeon, Sandbox.
    /// Menu: Phazeless > Create Menu Scene. Batch:
    /// -executeMethod Phazeless.EditorTools.MenuSceneCreator.CreateFromCommandLine
    /// </summary>
    public static class MenuSceneCreator
    {
        public const string ScenePath = MenuStart.MenuScenePath;

        [MenuItem("Phazeless/Create Menu Scene", priority = 5)]
        public static void CreateMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            Create();
        }

        public static void CreateFromCommandLine()
        {
            Create();
            EditorApplication.Exit(0);
        }

        static void Create()
        {
            System.IO.Directory.CreateDirectory("Assets/_Phazeless/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("Menu").AddComponent<MenuBootstrap>();
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();
            PutInBuild();
            Debug.Log("[Phazeless] Menu scene created at " + ScenePath + "; the build starts there.");
        }

        /// <summary>Menu, Dungeon, Sandbox first (those that exist), then whatever else was there.</summary>
        [MenuItem("Phazeless/Put Scenes In Build Order", priority = 6)]
        public static void PutInBuild()
        {
            string[] order = { ScenePath, MenuStart.DungeonScenePath, MenuStart.SandboxScenePath };
            var rest = EditorBuildSettings.scenes.Where(s => !order.Contains(s.path)).ToList();
            var first = order.Where(System.IO.File.Exists).Select(p => new EditorBuildSettingsScene(p, true));
            EditorBuildSettings.scenes = first.Concat(rest).ToArray();
        }

        [MenuItem("Phazeless/Open Menu Scene", priority = 7)]
        public static void Open()
        {
            if (!System.IO.File.Exists(ScenePath)) { CreateMenu(); return; }
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(ScenePath);
        }
    }
}
