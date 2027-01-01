using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    /// <summary>
    /// Builds the viewer as a standalone Windows program, so flying does not need the Unity Editor. Menu: Viewer > Build
    /// Windows exe. From a command line (Unity closed):
    ///   Unity.exe -batchmode -quit -projectPath src/GoogleEarthViewer -executeMethod LiftoffPassthru.BuildViewer.BuildFromCommandLine -logFile build.log
    /// The macOS app (x86_64/Metal by default; optional ARM64) uses Viewer > Build macOS app or BuildMacFromCommandLine; see docs/MACOS_PORT.md.
    /// The build uses a clean generated scene, never the working scene, so nothing saved in a scene (such as a URL with an API
    /// key) reaches the build; the key is read at run time from GOOGLE_MAPS_KEY or %LOCALAPPDATA%\LiftoffPassthru\viewer.json.
    /// </summary>
    public static class BuildViewer
    {
        private const string ScenePath = "Assets/Scenes/ViewerScene.unity";
        private const string WindowsOutDir = "Build/LiftoffViewer";
        private const string MacOutDir = "Build/LiftoffViewer-macOS";

        [MenuItem("Viewer/Build Windows exe")]
        public static void BuildFromMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            bool ok = Build();
            EditorUtility.DisplayDialog("Viewer build", ok ? $"Built to {Path.GetFullPath(WindowsOutDir)}" : "Build failed: see the Console.", "OK");
        }

        public static void BuildFromCommandLine() => EditorApplication.Exit(Build() ? 0 : 1);

        [MenuItem("Viewer/Build macOS app")]
        public static void BuildMacFromMenu()
        {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            bool ok = BuildMac();
            EditorUtility.DisplayDialog("Viewer build", ok ? $"Built to {Path.GetFullPath(MacOutDir)}" : "Build failed: see the Console.", "OK");
        }

        public static void BuildMacFromCommandLine() => EditorApplication.Exit(BuildMac() ? 0 : 1);

        /// <summary>Adds a built-in shader to Graphics Settings > Always Included Shaders (once).</summary>
        private static void EnsureShaderIncluded(string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (!shader) { Debug.LogWarning($"Shader '{shaderName}' not found: it will be missing from the build"); return; }
            var settings = AssetDatabase.LoadAssetAtPath<Object>("ProjectSettings/GraphicsSettings.asset");
            var so = new SerializedObject(settings);
            var list = so.FindProperty("m_AlwaysIncludedShaders");
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader) return;
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
            so.ApplyModifiedProperties();
            Debug.Log($"Always-included shader added: {shaderName}");
        }

        private static void PrepareBuild()
        {
            Directory.CreateDirectory("Assets/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            EditorSceneManager.SaveScene(scene, ScenePath);

            // Shaders found by name at run time are stripped from a player build unless forced in.
            foreach (var name in new[] { "Standard", "Sprites/Default", "Unlit/Color", "Liftoff/AtmosphereRim",
                "Liftoff/CesiumMatteTerrain", "Liftoff/FpvSky", "Liftoff/PortalWindow",
                "Liftoff/GreeneryPlant", "Liftoff/GreeneryPatch", "Liftoff/ArenaPostProcess",
                "Liftoff/ArenaTerrain", "Liftoff/ArenaBuilding", "Liftoff/ArenaRoad", "Liftoff/ArenaFoliage" }) EnsureShaderIncluded(name);

            PlayerSettings.productName = "Liftoff Earth";
            PlayerSettings.runInBackground = true;               // keep streaming and heartbeating while Liftoff has focus
            PlayerSettings.defaultScreenWidth = 1600;
            PlayerSettings.defaultScreenHeight = 900;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        }

        private static bool Build()
        {
            PrepareBuild();
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(WindowsOutDir, "LiftoffViewer.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None,
            });
            Debug.Log($"Viewer build: {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB, {report.summary.totalTime.TotalSeconds:0} s; build GUID {report.summary.guid}");
            return report.summary.result == BuildResult.Succeeded;
        }

        private static bool BuildMac()
        {
            PrepareBuild();
            string requestedArchitecture = System.Environment.GetEnvironmentVariable("LIFTOFF_VIEWER_ARCH") ?? "x86_64";
            string architecture = requestedArchitecture == "arm64" ? "ARM64" : requestedArchitecture == "x86_64" ? "x64" : null;
            if (architecture == null)
            {
                Debug.LogError($"macOS viewer build: unsupported LIFTOFF_VIEWER_ARCH '{requestedArchitecture}' (expected arm64 or x86_64)");
                return false;
            }
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, new[] { GraphicsDeviceType.Metal });
            // Unity 2022.3 keeps the macOS CPU choice in per-target user build settings ("x64", "ARM64", "x64ARM64"). The string
            // API avoids a compile dependency on the Mac build-support module, so Windows editors without it still compile.
            string mac = BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneOSX);
            EditorUserBuildSettings.SetPlatformSettings(mac, "Architecture", architecture);
            if (EditorUserBuildSettings.GetPlatformSettings(mac, "Architecture") != architecture)
            {
                Debug.LogError($"macOS viewer build: could not select the {requestedArchitecture} architecture");
                return false;
            }

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = Path.Combine(MacOutDir, "Liftoff Earth.app"),
                target = BuildTarget.StandaloneOSX,
                options = BuildOptions.None,
            });
            Debug.Log($"macOS viewer build: {report.summary.result}, {report.summary.totalErrors} errors, {report.summary.totalSize / (1024 * 1024)} MB, {report.summary.totalTime.TotalSeconds:0} s; {requestedArchitecture}, Metal; build GUID {report.summary.guid}");
            return report.summary.result == BuildResult.Succeeded;
        }
    }
}
