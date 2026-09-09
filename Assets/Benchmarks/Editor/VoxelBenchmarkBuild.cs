using System;
using System.IO;
using Caelix;
using Caelix.Rendering.RayQuery;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Titania.Benchmarks
{
    public static class VoxelBenchmarkBuild
    {
        public static void Build()
        {
            if (BlockEncoding.PackedSceneColor) throw new InvalidOperationException("Gameplay encoding required");
            string output = VoxelBenchmark.Argument("-buildOutput", null);
            if (string.IsNullOrEmpty(output)) throw new ArgumentException("-buildOutput is required");
            const string scenePath = "Assets/Benchmarks/Scenes/VoxelBenchmark.unity";
            Directory.CreateDirectory("Assets/Benchmarks/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var host = new GameObject("Benchmark Host").AddComponent<CaelixHost>();
            var renderer = new GameObject("Voxel Renderer").AddComponent<CaelixRayQueryRenderer>();
            renderer.brickMat = AssetDatabase.LoadAssetAtPath<Material>(
                "Packages/ink.irylia.caelix/Runtime/Resources/Caelix_AabbInstance.mat");
            if (renderer.brickMat == null) throw new InvalidOperationException("Brick material missing");
            var settings = new SerializedObject(host);
            settings.FindProperty("rayQueryRenderer").objectReferenceValue = renderer;
            settings.ApplyModifiedPropertiesWithoutUndo();
            var camera = new GameObject("Benchmark Camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.nearClipPlane = .1f;
            camera.farClipPlane = 2048;
            camera.backgroundColor = new Color(.05f, .08f, .12f);
            var runner = new GameObject("Benchmark Driver").AddComponent<VoxelBenchmark>();
            runner.host = host;
            runner.rendererSource = renderer;
            EditorSceneManager.SaveScene(scene, scenePath);
            bool oldTimings = PlayerSettings.enableFrameTimingStats;
            bool oldAutoApi = PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64);
            var oldApis = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64);
            try
            {
                PlayerSettings.enableFrameTimingStats = true;
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D12 });
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                    scenes = new[] { scenePath }, target = BuildTarget.StandaloneWindows64,
                    locationPathName = output, options = BuildOptions.Development,
                    extraScriptingDefines = new[] { "CAELIX_CONTACT_PROFILING" }
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException("Benchmark build failed: " + report.summary.result);
            }
            finally
            {
                PlayerSettings.enableFrameTimingStats = oldTimings;
                PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, oldApis);
                PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, oldAutoApi);
                AssetDatabase.SaveAssets();
            }
        }
    }
}
