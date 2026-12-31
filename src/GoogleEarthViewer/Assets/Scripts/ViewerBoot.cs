using System;
using System.Globalization;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LiftoffPassthru
{
    /// <summary>Builds the viewer at startup so the project needs no hand-made scene (plan U3).</summary>
    internal static class ViewerBoot
    {
        private static volatile bool _isQuitting;
        internal static bool IsQuitting => _isQuitting;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Start()
        {
            _isQuitting = false;
            Application.quitting -= Shutdown;
            Application.quitting += Shutdown;
            Debug.Log($"Liftoff viewer build GUID: {Application.buildGUID}");
            UiTourRunner.Prepare();
            Application.runInBackground = true;       // keep streaming and heartbeating while Liftoff has focus
            // shortcut: refresh rate sampled at boot; re-evaluate on display switch if moving between 60Hz and 120Hz monitors mid-session
            double refreshHz = Screen.currentResolution.refreshRateRatio.value;
            QualitySettings.vSyncCount = refreshHz >= 110.0 ? 2 : 1;
            Application.targetFrameRate = 60;
            // Photogrammetry textures at grazing angles (rooftops, streets seen from a low drone) need anisotropic filtering.
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            QualitySettings.antiAliasing = 0;
            QualitySettings.shadows = ShadowQuality.Disable;
            QualitySettings.pixelLightCount = 1;
            QualitySettings.realtimeReflectionProbes = false;
            RenderSettings.reflectionIntensity = 0f;
            var host = new GameObject("LiftoffViewer");
            Object.DontDestroyOnLoad(host);
            host.AddComponent<ViewerShutdown>();
            bool haveKey = ViewerKey.Load();
            host.AddComponent<Link>();
            host.AddComponent<FlightCamera>();
            host.AddComponent<FpsCounter>();
            host.AddComponent<VersionOverlay>();
            host.AddComponent<StatsOverlay>();
            if (FlightCamera.ViewerDiagnostics) host.AddComponent<ViewerRuntimeDiagnostics>();
            if (!Object.FindObjectOfType<EnvironmentController>()) host.AddComponent<EnvironmentController>();
            host.AddComponent<WorldTiles>();
            host.AddComponent<BryantParkGreenery>();
            // Google tiles stream in over the network: Liftoff must wait for ground before launch (contract, ground gate).
            Link.Instance.GroundGate = true;
            host.AddComponent<WorldStream>();
            host.AddComponent<MapBoundary>();
            host.AddComponent<PlaceController>();
            if (!Object.FindObjectOfType<RaceController>()) host.AddComponent<RaceController>();
            host.AddComponent<HomeMenu>();
            host.AddComponent<MultiplayerSession>();
            host.AddComponent<RemoteDroneManager>();
            host.AddComponent<MultiplayerHud>();
            host.AddComponent<SelfTest>();
            host.AddComponent<KeyPrompt>();
            UiTourRunner.TryAttach(host);
            Debug.Log($"Liftoff viewer version: {ViewerVersion.Current}");
            Debug.Log(haveKey ? "Google Maps key found (value never logged)" : "No Google Maps key found");
            if (!Object.FindObjectOfType<Light>())
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                sun.shadows = LightShadows.None;
            }
            Debug.Log($"Liftoff viewer: {ViewerSettings.Label(ViewerSettings.LinkKeys)} link, {ViewerSettings.Label(ViewerSettings.GogglesKeys)} goggles, {ViewerSettings.Label(ViewerSettings.ResetKeys)} reset, {ViewerSettings.Label(ViewerSettings.UnlinkKeys)} unlink");
        }

        internal static void Shutdown()
        {
            if (_isQuitting) return;
            _isQuitting = true;
            Application.quitting -= Shutdown;
            var timer = Stopwatch.StartNew();
            Debug.Log("ViewerDiagnostics shutdown phase=begin");
            RunShutdownPhase("home_ui", () => { var home = Object.FindObjectOfType<HomeMenu>(); if (home) home.Shutdown(); });
            RunShutdownPhase("place", () => { if (PlaceController.Instance) PlaceController.Instance.Shutdown(); });
            RunShutdownPhase("multiplayer", () => { if (MultiplayerSession.Instance) MultiplayerSession.Instance.Shutdown(); });
            RunShutdownPhase("link", () => { if (Link.Instance) Link.Instance.Shutdown(); });
            RunShutdownPhase("greenery", () => { if (BryantParkGreenery.Instance) BryantParkGreenery.Instance.Shutdown(); });
            RunShutdownPhase("world_tiles", () => { if (WorldTiles.Instance) WorldTiles.Instance.Shutdown(); });
            RunShutdownPhase("research_cache", () => ResearchTileCacheHost.Stop(quitting: true));
            RunShutdownPhase("environment", () => { if (EnvironmentController.Instance) EnvironmentController.Instance.Shutdown(); });
            Debug.Log($"ViewerDiagnostics shutdown phase=complete elapsed_ms={timer.ElapsedMilliseconds}");
        }

        private static void RunShutdownPhase(string phase, Action stop)
        {
            try
            {
                stop();
                Debug.Log($"ViewerDiagnostics shutdown phase={phase}");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"ViewerDiagnostics shutdown phase={phase} error={e.GetType().Name}");
            }
        }
    }

    [DefaultExecutionOrder(-10000)]
    internal sealed class ViewerShutdown : MonoBehaviour
    {
        private void OnApplicationQuit() => ViewerBoot.Shutdown();
        private void OnDestroy()
        {
            if (!ViewerBoot.IsQuitting) ResearchTileCacheHost.Stop();
        }
    }

    /// <summary>Runtime focus and long-frame diagnostics, enabled with the other viewer diagnostics.</summary>
    internal sealed class ViewerRuntimeDiagnostics : MonoBehaviour
    {
        private float _startedAt;
        private float _nextLongFrameLog;
        private int _suppressedLongFrames;

        private void Awake()
        {
            _startedAt = Time.realtimeSinceStartup;
            _nextLongFrameLog = _startedAt;
        }

        private void Update()
        {
            float delta = Time.unscaledDeltaTime;
            if (delta <= 0.5f) return;

            float now = Time.realtimeSinceStartup;
            if (now < _nextLongFrameLog)
            {
                _suppressedLongFrames++;
                return;
            }

            var wt = WorldTiles.Instance;
            // Same elapsed basis as the other ViewerDiagnostics lines: seconds since the current tile load (re)started.
            float elapsed = wt ? Time.unscaledTime - wt.LoadStartedAt : now - _startedAt;
            float progress = wt && wt.Tileset ? wt.LoadProgress : -1f;
            int colliders = wt ? wt.TrackedColliderCount : 0;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "ViewerDiagnostics long_frame elapsed={0:0.000}s ms={1:0.0} focused={2} view_load={3:0.##}% tile_colliders={4} suppressed={5}",
                elapsed, delta * 1000f, Application.isFocused, progress, colliders, _suppressedLongFrames));
            _suppressedLongFrames = 0;
            _nextLongFrameLog = now + 1f;
        }

        private void OnApplicationFocus(bool focused) => LogTransition("focus", "focused", focused);
        private void OnApplicationPause(bool paused) => LogTransition("pause", "paused", paused);

        private void LogTransition(string kind, string field, bool value)
        {
            var wt = WorldTiles.Instance;
            float elapsed = wt ? Time.unscaledTime - wt.LoadStartedAt : Time.realtimeSinceStartup - _startedAt;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "ViewerDiagnostics application_{0} elapsed={1:0.000}s {2}={3}",
                kind, elapsed, field, value));
        }
    }
}
