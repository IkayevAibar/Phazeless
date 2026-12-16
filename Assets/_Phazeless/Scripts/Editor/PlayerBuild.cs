using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Phazeless.EditorTools
{
    /// <summary>
    /// Builds a Windows x64 development player into Builds/Win64Dev (git-ignored), for trying
    /// co-op with two instances on one machine and for Tools/net-smoke-test.sh.
    /// Menu: Phazeless > Build Windows Dev Player. Batch:
    /// -executeMethod Phazeless.EditorTools.PlayerBuild.BuildWindowsDevFromCommandLine
    /// </summary>
    public static class PlayerBuild
    {
        public const string WindowsDevPath = "Builds/Win64Dev/Phazeless.exe";

        [MenuItem("Phazeless/Build Windows Dev Player", priority = 40)]
        public static void BuildWindowsDevMenu() => BuildWindowsDev();

        public static void BuildWindowsDevFromCommandLine()
        {
            if (!BuildWindowsDev()) EditorApplication.Exit(1);
        }

        /// <summary>From the command line: build somewhere else (the game in the usual place may be running).</summary>
        public const string PathOption = "-phazelessBuildTo";

        static string OutputPath()
        {
            var args = System.Environment.GetCommandLineArgs();
            int i = System.Array.IndexOf(args, PathOption);
            return i >= 0 && i + 1 < args.Length ? System.IO.Path.Combine(args[i + 1], "Phazeless.exe") : WindowsDevPath;
        }

        public static bool BuildWindowsDev()
        {
            // Every material is copied from this asset at runtime. Without it the player has no
            // Standard shader and the whole world renders magenta, while the editor looks fine.
            if (!LitMaterialGenerator.IsPresent())
            {
                Debug.LogError($"[Phazeless] Player build refused: {LitMaterialGenerator.MaterialPath} is missing or does not use the " +
                               $"{LitMaterialGenerator.ShaderName} shader, so the build would render everything magenta. " +
                               "Run Phazeless > Generate Lit Material (or -executeMethod Phazeless.EditorTools.LitMaterialGenerator.GenerateFromCommandLine).");
                return false;
            }

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = OutputPath(),
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.Development,
            };
            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            Debug.Log($"[Phazeless] Player build {summary.result}: {summary.outputPath}, {summary.totalSize / (1024 * 1024)} MB, " +
                      $"{summary.totalErrors} errors, {summary.totalWarnings} warnings, {summary.totalTime.TotalSeconds:F0} s");
            return summary.result == BuildResult.Succeeded;
        }
    }
}
