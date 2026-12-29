using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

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
        private const string RenderingFolder = "Assets/Rendering";
        private const string RendererAssetPath = RenderingFolder + "/ViewerRenderer.asset";
        private const string PipelineAssetPath = RenderingFolder + "/ViewerURP.asset";
        private const BindingFlags InstanceFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly string[] RequiredShaders =
        {
            "Liftoff/CesiumMatteTerrain", "Liftoff/FpvSky", "Liftoff/PortalWindow", "Liftoff/AtmosphereRim",
            "Liftoff/FlightPostProcess", "Liftoff/VertexColorTransparent", "Liftoff/SimpleLit",
            "Universal Render Pipeline/Unlit", "Sprites/Default"
        };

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

        private static SerializedObject ProjectSettingsObject(string name)
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/" + name + ".asset");
            if (assets != null)
                foreach (var asset in assets)
                    if (asset) return new SerializedObject(asset);
            throw new System.InvalidOperationException($"Cannot load {name}.");
        }

        private static SerializedProperty RequiredProperty(SerializedObject settings, string name) =>
            settings.FindProperty(name) ?? throw new System.InvalidOperationException($"Missing {settings.targetObject.name}.{name}");

        private static void RemoveShaderIncluded(string shaderName)
        {
            var so = ProjectSettingsObject("GraphicsSettings");
            var list = RequiredProperty(so, "m_AlwaysIncludedShaders");
            int kept = 0;
            for (int index = 0; index < list.arraySize; index++)
            {
                var entry = list.GetArrayElementAtIndex(index).objectReferenceValue;
                if (entry is Shader shader && shader.name == shaderName) continue;
                if (kept != index) list.GetArrayElementAtIndex(kept).objectReferenceValue = entry;
                kept++;
            }
            if (kept == list.arraySize) return;
            list.arraySize = kept;
            so.ApplyModifiedPropertiesWithoutUndo();
            Debug.Log($"Always-included shader removed: {shaderName}");
        }

        private static void EnsureShaderIncluded(string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (!shader) return;
            var so = ProjectSettingsObject("GraphicsSettings");
            var list = RequiredProperty(so, "m_AlwaysIncludedShaders");
            for (int i = 0; i < list.arraySize; i++)
                if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader) return;
            list.arraySize++;
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
            so.ApplyModifiedPropertiesWithoutUndo();
            Debug.Log($"Always-included shader added: {shaderName}");
        }

        private static void ConfigureRenderer(UniversalRendererData rendererData)
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath(RendererAssetPath)
                ?? throw new System.InvalidOperationException($"Cannot read {RendererAssetPath}");
            FlightPostProcessFeature feature = null;
            foreach (var entry in rendererData.rendererFeatures)
                if (entry is FlightPostProcessFeature existing && existing && AssetDatabase.GetAssetPath(existing) == RendererAssetPath)
                {
                    feature = existing;
                    break;
                }
            if (!feature)
                foreach (var asset in assets)
                    if (asset is FlightPostProcessFeature existing && existing)
                    {
                        feature = existing;
                        break;
                    }
            if (!feature)
            {
                feature = ScriptableObject.CreateInstance<FlightPostProcessFeature>();
                feature.name = nameof(FlightPostProcessFeature);
                AssetDatabase.AddObjectToAsset(feature, rendererData);
                AssetDatabase.SaveAssets();
            }
            feature.SetActive(true);
            EditorUtility.SetDirty(feature);
            if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId) || localId == 0)
                throw new System.InvalidOperationException("FlightPostProcessFeature has no local file ID.");

            var so = new SerializedObject(rendererData);
            if (so.FindProperty("m_RenderingMode") is SerializedProperty mode) mode.intValue = (int)RenderingMode.Forward;
            if (so.FindProperty("m_DepthPrimingMode") is SerializedProperty priming) priming.intValue = (int)DepthPrimingMode.Disabled;
            if (so.FindProperty("m_IntermediateTextureMode") is SerializedProperty intermediate)
                intermediate.intValue = (int)IntermediateTextureMode.Always;
            else
            {
                var property = rendererData.GetType().GetProperty("intermediateTextureMode", InstanceFlags);
                if (property?.CanWrite != true) throw new System.InvalidOperationException("Cannot set intermediate texture mode.");
                property.SetValue(rendererData, IntermediateTextureMode.Always);
            }

            var features = RequiredProperty(so, "m_RendererFeatures");
            var map = RequiredProperty(so, "m_RendererFeatureMap");
            int count = 0;
            bool attached = false;
            int originalMapSize = map.arraySize;
            map.arraySize = features.arraySize;
            for (int index = 0; index < features.arraySize; index++)
            {
                var entry = features.GetArrayElementAtIndex(index).objectReferenceValue;
                if (!entry) continue;
                long id;
                if (entry is FlightPostProcessFeature)
                {
                    if (entry != feature || attached) continue;
                    attached = true;
                    id = localId;
                }
                else if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(entry, out _, out id) || id == 0)
                {
                    id = index < originalMapSize ? map.GetArrayElementAtIndex(index).longValue : 0;
                    if (id == 0) throw new System.InvalidOperationException($"Missing renderer feature ID: {entry.name}");
                }
                features.GetArrayElementAtIndex(count).objectReferenceValue = entry;
                map.GetArrayElementAtIndex(count).longValue = id;
                count++;
            }
            features.arraySize = map.arraySize = attached ? count : count + 1;
            if (!attached)
            {
                features.GetArrayElementAtIndex(count).objectReferenceValue = feature;
                map.GetArrayElementAtIndex(count).longValue = localId;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
            foreach (var asset in assets)
                if (asset is FlightPostProcessFeature duplicate && duplicate && duplicate != feature)
                    Object.DestroyImmediate(duplicate, true);
            rendererData.SetDirty();
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssets();
            rendererData.GetType().GetMethod("ValidateRendererFeatures", InstanceFlags, null, System.Type.EmptyTypes, null)
                ?.Invoke(rendererData, null);
        }

        private static void EnsureUrpPipelineAssets(out UniversalRenderPipelineAsset urpAsset, out UniversalRendererData rendererData)
        {
            if (!AssetDatabase.IsValidFolder(RenderingFolder)) AssetDatabase.CreateFolder("Assets", "Rendering");
            rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(RendererAssetPath);
            if (!rendererData)
            {
                if (File.Exists(RendererAssetPath)) throw new System.InvalidOperationException($"Cannot load {RendererAssetPath}");
                rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(rendererData, RendererAssetPath);
                AssetDatabase.SaveAssets();
            }
            ConfigureRenderer(rendererData);

            urpAsset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelineAssetPath);
            if (!urpAsset)
            {
                if (File.Exists(PipelineAssetPath)) throw new System.InvalidOperationException($"Cannot load {PipelineAssetPath}");
                urpAsset = UniversalRenderPipelineAsset.Create(rendererData);
                AssetDatabase.CreateAsset(urpAsset, PipelineAssetPath);
            }
            urpAsset.renderScale = 1f;
            urpAsset.msaaSampleCount = 1;
            urpAsset.supportsHDR = true;
            urpAsset.supportsCameraDepthTexture = false;
            urpAsset.supportsCameraOpaqueTexture = false;
            urpAsset.shadowDistance = 0f;

            var pipeline = new SerializedObject(urpAsset);
            var renderers = RequiredProperty(pipeline, "m_RendererDataList");
            if (renderers.arraySize == 0) renderers.arraySize = 1;
            renderers.GetArrayElementAtIndex(0).objectReferenceValue = rendererData;
            RequiredProperty(pipeline, "m_DefaultRendererIndex").intValue = 0;
            if (pipeline.FindProperty("m_RenderScale") is SerializedProperty scale) scale.floatValue = 1f;
            if (pipeline.FindProperty("m_MSAA") is SerializedProperty msaa) msaa.intValue = 1;
            if (pipeline.FindProperty("m_SupportsHDR") is SerializedProperty hdr) hdr.boolValue = true;
            if (pipeline.FindProperty("m_ShadowDistance") is SerializedProperty distance) distance.floatValue = 0f;
            foreach (var field in new[] { "m_MainLightRenderingMode", "m_AdditionalLightsRenderingMode" })
                if (pipeline.FindProperty(field) is SerializedProperty light) light.intValue = (int)LightRenderingMode.PerPixel;
            foreach (var field in new[] { "m_RequireDepthTexture", "m_RequireOpaqueTexture", "m_MainLightShadowsSupported",
                "m_SupportsMainLightShadows", "m_AdditionalLightShadowsSupported", "m_SoftShadowsSupported" })
                if (pipeline.FindProperty(field) is SerializedProperty flag) flag.boolValue = false;
            pipeline.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(urpAsset);

            GraphicsSettings.defaultRenderPipeline = urpAsset;
            var graphics = ProjectSettingsObject("GraphicsSettings");
            RequiredProperty(graphics, "m_CustomRenderPipeline").objectReferenceValue = urpAsset;
            graphics.ApplyModifiedPropertiesWithoutUndo();
            var quality = ProjectSettingsObject("QualitySettings");
            var levels = RequiredProperty(quality, "m_QualitySettings");
            for (int index = 0; index < levels.arraySize; index++)
            {
                var level = levels.GetArrayElementAtIndex(index);
                var custom = level.FindPropertyRelative("customRenderPipeline");
                var samples = level.FindPropertyRelative("antiAliasing");
                if (custom == null || samples == null) throw new System.InvalidOperationException($"Invalid quality level {index}");
                custom.objectReferenceValue = null;
                samples.intValue = 0;
            }
            quality.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
        }

        private static bool ValidateBuildReady(UniversalRenderPipelineAsset urpAsset, UniversalRendererData rendererData)
        {
            bool valid = true;
            void Fail(string message) { Debug.LogError(message); valid = false; }
            if (!urpAsset || GraphicsSettings.defaultRenderPipeline != urpAsset) Fail("ViewerURP is not the default pipeline.");
            if (urpAsset)
            {
                var pipeline = new SerializedObject(urpAsset);
                var renderers = pipeline.FindProperty("m_RendererDataList");
                if (pipeline.FindProperty("m_DefaultRendererIndex")?.intValue != 0 || renderers == null ||
                    renderers.arraySize == 0 || renderers.GetArrayElementAtIndex(0).objectReferenceValue != rendererData)
                    Fail("ViewerRenderer is not the default URP renderer.");
            }
            if (!rendererData) Fail("ViewerRenderer is missing.");
            else
            {
                int count = 0;
                foreach (var entry in rendererData.rendererFeatures)
                    if (entry is FlightPostProcessFeature feature && feature)
                    {
                        count++;
                        if (!feature.isActive) Fail("FlightPostProcessFeature is inactive.");
                    }
                if (count != 1) Fail($"Expected one FlightPostProcessFeature, found {count}.");
            }
            foreach (var name in RequiredShaders)
                if (!Shader.Find(name)) Fail($"Required shader '{name}' not found.");
            return valid;
        }

        private static bool PrepareBuild()
        {
            try
            {
                Directory.CreateDirectory("Assets/Scenes");
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                if (!EditorSceneManager.SaveScene(scene, ScenePath)) throw new IOException($"Cannot save {ScenePath}");

                EnsureUrpPipelineAssets(out var urpAsset, out var rendererData);
                RemoveShaderIncluded("Universal Render Pipeline/Lit");
                foreach (var name in RequiredShaders) EnsureShaderIncluded(name);
                AssetDatabase.SaveAssets();

                PlayerSettings.productName = "Liftoff Earth";
                PlayerSettings.runInBackground = true;               // keep streaming and heartbeating while Liftoff has focus
                PlayerSettings.defaultScreenWidth = 1600;
                PlayerSettings.defaultScreenHeight = 900;
                PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
                PlayerSettings.resizableWindow = true;
                PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
                return ValidateBuildReady(urpAsset, rendererData);
            }
            catch (System.Exception error)
            {
                Debug.LogError($"Viewer build preparation failed: {error}");
                return false;
            }
        }

        private static bool Build()
        {
            if (!PrepareBuild()) return false;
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
            if (!PrepareBuild()) return false;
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
