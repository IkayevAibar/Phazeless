using System.Linq;
using Phazeless.Dungeon;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Creates Assets/_Phazeless/Scenes/Dungeon.unity (one GameObject with DungeonBootstrap and
    /// DungeonNetwork) and
    /// puts it in Build Settings after the Menu scene (where the built game starts: a plain start
    /// shows the main menu, any -phazeless... option goes straight on into the dungeon); the
    /// Sandbox scene stays in the build after it (-phazelessSandbox goes there).
    /// Menu: Phazeless > Create Dungeon Scene. Batch:
    /// -executeMethod Phazeless.EditorTools.DungeonSceneCreator.CreateFromCommandLine
    /// </summary>
    public static class DungeonSceneCreator
    {
        public const string ScenePath = "Assets/_Phazeless/Scenes/Dungeon.unity";

        [MenuItem("Phazeless/Create Dungeon Scene", priority = 10)]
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
            var go = new GameObject("Dungeon");
            go.AddComponent<DungeonBootstrap>(); // a new seed every run unless -phazelessDungeonSeed
            go.AddComponent<Phazeless.Net.DungeonNetwork>(); // Host / Join; does nothing until used
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.Refresh();
            PutFirstInBuild();
            Debug.Log("[Phazeless] Dungeon scene created at " + ScenePath + " and put first in the build settings.");
        }

        /// <summary>
        /// The Menu scene first (the game starts there and goes on into the dungeon when given a
        /// -phazeless... option), then the Dungeon, then the Sandbox, then whatever else was there
        /// (see <see cref="MenuSceneCreator.PutInBuild"/>).
        /// </summary>
        [MenuItem("Phazeless/Put Dungeon First In Build", priority = 11)]
        public static void PutFirstInBuild() => MenuSceneCreator.PutInBuild();

        [MenuItem("Phazeless/Open Dungeon Scene", priority = 12)]
        public static void Open()
        {
            if (!System.IO.File.Exists(ScenePath)) { CreateMenu(); return; }
            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(ScenePath);
        }
    }
}
