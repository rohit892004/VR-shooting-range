using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Project.Editor
{
    /// <summary>
    /// Batch-mode Windows Standalone build entry point.
    /// Run via: Unity.exe -batchmode -nographics -quit -projectPath ... -executeMethod Project.Editor.BatchBuild.BuildWindows
    /// </summary>
    public static class BatchBuild
    {
        private const string DefaultOutputPath = "Builds/VR-Shooting.exe";

        [MenuItem("Tools/VR Shooting/Build Windows Standalone")]
        public static void BuildWindows()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outputPath = Path.Combine(projectRoot, DefaultOutputPath);
            string outputDir = Path.GetDirectoryName(outputPath);

            if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
                Directory.CreateDirectory(outputDir);

            List<string> scenes = new List<string>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled && !string.IsNullOrEmpty(scene.path))
                    scenes.Add(scene.path);
            }

            if (scenes.Count == 0)
                scenes.Add("Assets/Scenes/SampleScene.unity");

            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(),
                locationPathName = outputPath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            Debug.Log($"[BatchBuild] Starting Windows64 build -> {outputPath} (Scenes={scenes.Count})");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[BatchBuild] SUCCEEDED: output={summary.outputPath}, size={summary.totalSize} bytes, time={summary.totalTime.TotalSeconds:F2}s, warnings={summary.totalWarnings}");
                if (Application.isBatchMode)
                    EditorApplication.Exit(0);
            }
            else
            {
                Debug.LogError($"[BatchBuild] FAILED: result={summary.result}, errors={summary.totalErrors}, warnings={summary.totalWarnings}");
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                throw new InvalidOperationException($"Windows build failed with {summary.result} ({summary.totalErrors} errors).");
            }
        }

        [MenuItem("Tools/VR Shooting/Build Windows Development (Profiling)")]
        public static void BuildWindowsDevelopmentForProfiling()
        {
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string outputPath = Path.Combine(projectRoot, "Builds/DevProfile/VR-Shooting-Dev.exe");
            string outputDir = Path.GetDirectoryName(outputPath);

            if (!string.IsNullOrEmpty(outputDir) && !Directory.Exists(outputDir))
                Directory.CreateDirectory(outputDir);

            List<string> scenes = new List<string>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled && !string.IsNullOrEmpty(scene.path))
                    scenes.Add(scene.path);
            }
            if (scenes.Count == 0)
                scenes.Add("Assets/Scenes/SampleScene.unity");

            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(),
                locationPathName = outputPath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development
            };

            Debug.Log($"[BatchBuild] Starting Windows64 Development build -> {outputPath}");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;

            if (summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[BatchBuild] DEV BUILD SUCCEEDED: output={summary.outputPath}, size={summary.totalSize} bytes, time={summary.totalTime.TotalSeconds:F2}s");
                if (Application.isBatchMode)
                    EditorApplication.Exit(0);
            }
            else
            {
                Debug.LogError($"[BatchBuild] DEV BUILD FAILED: result={summary.result}, errors={summary.totalErrors}");
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                throw new InvalidOperationException($"Dev build failed with {summary.result}.");
            }
        }
    }
}
