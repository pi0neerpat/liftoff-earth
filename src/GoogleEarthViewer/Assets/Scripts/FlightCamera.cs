using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// The goggles. On: the viewer's camera shows Liftoff's camera (pose + FOV) and Liftoff reads the radio in the
    /// background while the heartbeat is fresh. Off: a fixed pilot's-eye camera at the launch spot looking at the drone.
    /// </summary>
    internal sealed class FlightCamera : MonoBehaviour
    {
        internal static FlightCamera Instance;
        internal float? TourSkyPitchOverride { get; set; }
        internal Action<Camera> TourCameraOverride { get; set; }
        internal static bool AutoGogglesPending;
        internal static void RequestAutoGoggles() { AutoGogglesPending = true; }
        internal bool GogglesOn;
        private bool _pausedWithGoggles;
        internal bool UseFpvCamera => GogglesOn || (_pausedWithGoggles && !HomeMenu.Open && (HomeMenu.Paused || AutoGogglesPending) && Link.Instance && Link.Instance.LinkRequested);
        internal bool WaitingForFpvPose { get; private set; }
        internal bool IsExternalLiftoffCamera { get; private set; }
        internal bool HasGogglesPose => _hasLastFpvPose;

        internal bool IntersectsGoggles(Bounds bounds)
        {
            var ray = new Ray(_lastFpvCamPos, _lastFpvCamRot * Vector3.forward);
            return bounds.Contains(ray.origin) ||
                (bounds.IntersectRay(ray, out float distance) && distance <= 0.06f);
        }

        private Camera _cam;
        private ArenaPostProcess _postProcess;
        private Vector3 _lastFpvCamPos;
        private Quaternion _lastFpvCamRot;
        private float _lastFpvFov, _lastFpvNear;
        private bool _hasLastFpvPose;
        private double _gogglesRequestedAt;
        private float _nextBeat, _lostSince = -1f, _nextGround, _groundY;
        // Overview holds its first pose through tile refinement, then settles once. Timeout avoids an indefinite hold.
        private const float OverviewSettleTimeoutSeconds = 180f;
        private const float OverviewResampleThresholdMeters = 2f;
        private float _overviewLoadStartedAt = -1f;
        private bool _overviewInitialized, _overviewInitialPoseSet, _overviewSettled;
        private bool _overviewGroundKnown;
        private string _overviewSource = "fallback";
        /// <summary>Load-timing and overview diagnostics in Player.log: on unless the viewer is launched with --no-viewer-diagnostics.</summary>
        internal static readonly bool ViewerDiagnostics = Array.FindIndex(Environment.GetCommandLineArgs(),
            a => string.Equals(a, "--no-viewer-diagnostics", StringComparison.OrdinalIgnoreCase)) < 0;
        private static readonly GUIContent SpeedUnit = new GUIContent("KM/H"),
            AltitudeUnit = new GUIContent("M ALT"), LinkLost = new GUIContent("LINK LOST");
        private static readonly Regex CoordinateLabel = new Regex(@"^\s*[+-]?(?:\d+(?:\.\d*)?|\.\d+)\s*,\s*[+-]?(?:\d+(?:\.\d*)?|\.\d+)\s*$", RegexOptions.CultureInvariant);
        private readonly GUIContent _statusContent = new GUIContent(), _speedContent = new GUIContent("0"), _altitudeContent = new GUIContent("0");
        private GUIStyle _statusStyle, _telemetryValueStyle, _telemetryUnitStyle;
        private float _angleNoticeUntil;
        private string _angleNotice;
        private string _actionNotice, _placeLabel, _placeName = "";
        private float _actionNoticeUntil, _nextTelemetry;
        private int _hudSpeed, _hudHeight;
        private bool _cursorInitialized, _hasTeleportTarget;
        private float _cursorHideAt, _teleportHitDistance;
        private float _lastHitAt = -100f;
        private Vector3 _lastMousePos, _teleportHitPoint;
        private GameObject _teleportArrowGo;
        private Transform _teleportArrow, _teleportRing;
        private Mesh _teleportArrowMesh, _teleportRingMesh;
        private Material _teleportMaterial;
        private const float TeleportArrowTop = 1.65f;

        private void Awake()
        {
            Instance = this;
            _cam = Camera.main;
            if (!_cam)
            {
                var go = new GameObject("ViewerCamera") { tag = "MainCamera" };
                _cam = go.AddComponent<Camera>();
                go.AddComponent<AudioListener>();
                _cam.clearFlags = CameraClearFlags.Skybox;
                _cam.fieldOfView = 70f;
                _cam.transform.position = new Vector3(0f, 1.7f, -2f);
            }
            _postProcess = _cam.gameObject.GetComponent<ArenaPostProcess>();
            if (!_postProcess) _postProcess = _cam.gameObject.AddComponent<ArenaPostProcess>();
            ArenaDebugConfig.OnChanged += SyncPostProcess;
            SyncPostProcess();
        }

        private void SyncPostProcess()
        {
            if (!_cam) return;
            bool postEnabled = ArenaDebugConfig.PostProcessSsaoBloom;
            _cam.allowHDR = postEnabled;
            _cam.allowMSAA = false;
            _cam.depthTextureMode = postEnabled ? (_cam.depthTextureMode | DepthTextureMode.Depth)
                : (_cam.depthTextureMode & ~DepthTextureMode.Depth);
            if (_postProcess) _postProcess.enabled = postEnabled;
        }

        private void Update()
        {
            var race = RaceController.Instance;
            bool flightInput = !HomeMenu.Open && !HomeMenu.Paused && !KeyPrompt.Active && !HomeMenu.Typing;
            if (flightInput && Input.GetKeyDown(ViewerSettings.KeyRaceBuilder)) race?.ToggleBuilder();
            if (race && race.IsBuilderActive) return;

            var link = Link.Instance;
            if (flightInput)
            {
                if (Input.GetKeyDown(ViewerSettings.KeyTurtle))
                {
                    link?.SendTurtleFlip();
                    ShowActionNotice("Turtle flip");
                }
                if (Input.GetKeyDown(ViewerSettings.KeyHideProps))
                {
                    DroneProxy.ToggleHidePropellers();
                    ShowActionNotice(DroneProxy.HidePropellers ? "Propellers hidden" : "Propellers shown");
                }
            }
            if (!link) return;

            if (!HomeMenu.Open && !HomeMenu.Paused && !KeyPrompt.Active)
            {
                if (!SelfTest.Running)
                {
                    if (ViewerSettings.Pressed(ViewerSettings.GogglesKeys))
                    {
                        if (GogglesOn) { AutoGogglesPending = false; GogglesOff(); }
                        else TryGogglesOn(link);
                    }
                    else if (AutoGogglesPending && !GogglesOn)
                    {
                        if (link.Spawned && link.Proxy) TryGogglesOn(link);
                        // An ordinary auto-link requests goggles before it finds a launch spot.
                        if (_pausedWithGoggles && !link.LinkRequested) AutoGogglesPending = false;
                    }
                }
                if (flightInput)
                {
                    if (Input.GetKeyDown(KeyCode.UpArrow)) AdjustCameraAngle(5f);
                    if (Input.GetKeyDown(KeyCode.DownArrow)) AdjustCameraAngle(-5f);
                }
            }
            if (HomeMenu.Paused) { _lostSince = -1f; return; }
            if (HomeMenu.Open || !UseFpvCamera) return;

            if (!link.Spawned)
            {
                if (_lostSince < 0f) _lostSince = Time.unscaledTime;
                if (Time.unscaledTime - _lostSince > 1f)
                {
                    _pausedWithGoggles = false;
                    if (!link.Linked) Debug.LogWarning("Link to Liftoff lost");
                    GogglesOff();
                    return;
                }
            }
            else _lostSince = -1f;
            if (!GogglesOn) return;
            if (link.Spawned) AutoGogglesPending = false;

            // Liftoff reads the radio in the background only while this heartbeat is fresh.
            if (Time.unscaledTime >= _nextBeat) { _nextBeat = Time.unscaledTime + 0.1f; link.SendGoggles(true); }
        }

        private static bool IsInFlightMode(RaceController race) =>
            Application.isFocused && !HomeMenu.Open && !HomeMenu.Paused && !KeyPrompt.Active && !(race && race.IsBuilderActive);

        private void ResetFlightCursor()
        {
            Cursor.visible = true;
            _cursorInitialized = false;
            _cursorHideAt = 0f;
            HideTeleportPointer();
        }

        private void HideTeleportPointer()
        {
            if (Time.unscaledTime >= _cursorHideAt) _lastHitAt = -100f;
            _hasTeleportTarget = false;
            if (_teleportArrowGo) _teleportArrowGo.SetActive(false);
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) ResetFlightCursor();
        }

        private void OnDestroy()
        {
            ArenaDebugConfig.OnChanged -= SyncPostProcess;
            // The Viewer camera can outlive the FlightCamera host.
            if (_postProcess) _postProcess.enabled = false;
            if (_cam)
            {
                _cam.allowHDR = false;
                _cam.depthTextureMode &= ~DepthTextureMode.Depth;
            }
            ResetFlightCursor();
            if (_teleportArrowGo) Destroy(_teleportArrowGo);
            if (_teleportArrowMesh) Destroy(_teleportArrowMesh);
            if (_teleportRingMesh) Destroy(_teleportRingMesh);
            if (_teleportMaterial) Destroy(_teleportMaterial);
            if (Instance == this) Instance = null;
        }

        private void UpdateFlightPointer(bool inFlightMode)
        {
            if (!inFlightMode || UiTourRunner.Active)
            {
                ResetFlightCursor();
                return;
            }

            Vector3 mousePos = Input.mousePosition;
            float now = Time.unscaledTime;
            if (!_cursorInitialized)
            {
                _cursorInitialized = true;
                _cursorHideAt = 0f;
                Cursor.visible = false;
            }
            else if ((mousePos - _lastMousePos).sqrMagnitude > 2.25f)
            {
                Cursor.visible = true;
                _cursorHideAt = now + 3.0f;
            }
            _lastMousePos = mousePos;

            if (now >= _cursorHideAt)
            {
                Cursor.visible = false;
                HideTeleportPointer();
                return;
            }

            var tiles = WorldTiles.Instance;
            if (!_cam || !tiles || RaceHud.PointerInRaceHud(mousePos))
            {
                HideTeleportPointer();
                return;
            }

            var ray = _cam.ScreenPointToRay(mousePos);
            if (tiles.RaycastTiles(ray.origin, ray.direction, 5000f, float.MaxValue, false, out var hit) && hit.Hit)
            {
                if (MapBoundary.IsActive && !MapBoundary.IsInside(hit.Point, MapBoundary.TeleportMargin))
                {
                    _hasTeleportTarget = false;
                    HideTeleportPointer();
                    return;
                }
                _teleportHitPoint = hit.Point;
                _teleportHitDistance = hit.Distance;
                _lastHitAt = now;
                _hasTeleportTarget = true;
            }
            else _hasTeleportTarget = _hasTeleportTarget && now - _lastHitAt <= 0.25f;
            if (!_hasTeleportTarget || (MapBoundary.IsActive && !MapBoundary.IsInside(_teleportHitPoint, MapBoundary.TeleportMargin)))
            {
                HideTeleportPointer();
                return;
            }

            DrawTeleportPointer(now);
            if (!Input.GetMouseButtonDown(0)) return;

            Vector3 targetPad = _teleportHitPoint + Vector3.up * 0.05f;
            var link = Link.Instance;
            float yaw = link && link.LinkRequested ? link.PadYaw : _cam.transform.eulerAngles.y;
            PlaceController.Instance?.SetCustomStartSpot(targetPad, yaw);
            tiles.SnapGroundCameraTo(targetPad);
            _cursorHideAt = 0f;
            Cursor.visible = false;
            HideTeleportPointer();
            ShowActionNotice("Teleported — start spot updated");
        }

        private void DrawTeleportPointer(float now)
        {
            if (!_teleportArrowGo)
            {
                var shader = Shader.Find("Unlit/Color");
                if (!shader) shader = Shader.Find("Sprites/Default");
                if (!shader) return;
                _teleportMaterial = new Material(shader) { color = new Color(0.22f, 0.95f, 1f) };
                _teleportArrowGo = new GameObject("Teleport pointer");
                _teleportArrowMesh = BuildTeleportMesh((0f, 0.12f), (0.38f, 0.72f),
                    (0.13f, 0.72f), (0.13f, TeleportArrowTop), (0f, TeleportArrowTop));
                _teleportRingMesh = BuildTeleportMesh((0.82f, 0f), (0.68f, 0f));
                _teleportArrow = AddTeleportMesh("Arrow", _teleportArrowMesh);
                _teleportRing = AddTeleportMesh("Ground ring", _teleportRingMesh);
            }

            float scale = Mathf.Clamp(_teleportHitDistance * 0.035f, 0.5f, 18f);
            float bob = 0.08f + Mathf.Sin(now * 5f) * 0.06f;
            _teleportArrowGo.transform.position = _teleportHitPoint;
            _teleportArrowGo.transform.localScale = Vector3.one * scale;
            _teleportArrow.localPosition = Vector3.up * bob;
            _teleportRing.localPosition = Vector3.up * (0.08f / scale);
            _teleportArrowGo.SetActive(true);
        }

        private Transform AddTeleportMesh(string name, Mesh mesh)
        {
            var go = new GameObject(name);
            go.transform.SetParent(_teleportArrowGo.transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = _teleportMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go.transform;
        }

        private static Mesh BuildTeleportMesh(params (float radius, float height)[] profile)
        {
            const int sides = 32;
            var vertices = new Vector3[profile.Length * sides];
            var triangles = new List<int>();
            for (int ring = 0; ring < profile.Length; ring++)
            {
                var (radius, height) = profile[ring];
                for (int side = 0; side < sides; side++)
                {
                    float angle = side * (2f * Mathf.PI / sides);
                    int current = ring * sides + side;
                    vertices[current] = new Vector3(Mathf.Cos(angle) * radius, height, Mathf.Sin(angle) * radius);
                    if (ring == profile.Length - 1) continue;
                    int next = ring * sides + (side + 1) % sides;
                    if (radius > 0f)
                    {
                        triangles.Add(current);
                        triangles.Add(current + sides);
                        triangles.Add(next);
                    }
                    if (profile[ring + 1].radius > 0f)
                    {
                        triangles.Add(next);
                        triangles.Add(current + sides);
                        triangles.Add(next + sides);
                    }
                }
            }
            var mesh = new Mesh { vertices = vertices };
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        private void ShowActionNotice(string text)
        {
            _actionNotice = text;
            _actionNoticeUntil = Time.unscaledTime + 1.5f;
        }

        private void AdjustCameraAngle(float delta)
        {
            ViewerSettings.ExtraUptilt = Mathf.Clamp(ViewerSettings.ExtraUptilt + delta, -45f, 60f);
            ViewerKey.Config.cameraAngleOffset = ViewerSettings.ExtraUptilt;
            ViewerKey.SaveConfig();
            _angleNotice = string.Format(CultureInfo.InvariantCulture, "Camera angle {0:+0;-0;0}°", ViewerSettings.ExtraUptilt);
            _angleNoticeUntil = Time.unscaledTime + 2f;
        }

        private void TryGogglesOn(Link link)
        {
            if (!link.LinkRequested) { Debug.LogWarning($"Link to Liftoff first ({ViewerSettings.Label(ViewerSettings.LinkKeys)})"); return; }
            if (!link.Spawned || !link.Proxy) { Debug.LogWarning("The drone isn't on the pad yet: " + link.LiftoffStatus); return; }
            WaitingForFpvPose = _pausedWithGoggles;
            if (!WaitingForFpvPose) _hasLastFpvPose = false;
            GogglesOn = true;
            AutoGogglesPending = false;
            _pausedWithGoggles = false;
            _lostSince = -1f;
            if (WaitingForFpvPose) _gogglesRequestedAt = Wire.Now();
            link.SendGoggles(true);
            Debug.Log($"Goggles on: fly with your radio in Liftoff; {ViewerSettings.Label(ViewerSettings.GogglesKeys)} takes them off");
        }

        /// <summary>For the self-test: goggles on or off without a key press. True when the state was reached.</summary>
        internal bool SetGoggles(bool on)
        {
            var link = Link.Instance;
            if (on && !GogglesOn && link) TryGogglesOn(link);
            if (!on) GogglesOff();
            return GogglesOn == on;
        }

        internal void GogglesOff()
        {
            if (!GogglesOn) return;
            _pausedWithGoggles = HomeMenu.Paused;
            GogglesOn = false;
            Link.Instance?.SendGoggles(false);
        }

        private void LateUpdate()
        {
            var race = RaceController.Instance;
            var link = Link.Instance;
            Link.Snapshot pose = null;
            bool sampled = link && link.Spawned && link.SampleRenderPose(out pose);
            bool waitForGoggles = UseFpvCamera && (!GogglesOn || (WaitingForFpvPose &&
                (!sampled || pose.Time < _gogglesRequestedAt || (pose.Flags & Wire.FlagGoggles) == 0)));
            if (link && race)
                link.ApplyProxy(sampled, pose, HomeMenu.Paused || (race && race.IsBuilderActive) || waitForGoggles);
            else if (link)
                link.ApplyProxy(sampled, pose, HomeMenu.Paused || waitForGoggles);
            if (HomeMenu.Paused || HomeMenu.Open) ResetFlightCursor();
            if (UiTourRunner.Active && !HomeMenu.Open && _cam && TourCameraOverride != null)
            {
                TourCameraOverride(_cam);
                return;
            }
            if (HomeMenu.Paused) return;

            var wt = WorldTiles.Instance;
            var ws = WorldStream.Instance;
            if (wt && link && link.Linked && link.Spawned && ws && ws.GroundReady && HoldLine(link, ws).Length == 0)
                wt.MarkFlightReady();

            if (HomeMenu.Open || !AutoGogglesPending || !link || !link.LinkRequested)
                _pausedWithGoggles = false;

            if (HomeMenu.Open) return;
            if (_cam) _cam.farClipPlane = wt && wt.IsMoon ? 20000f : 6000f;
            if ((race && race.IsBuilderActive) || !link || !_cam)
            {
                ResetFlightCursor();
                return;
            }

            string label = PlaceController.Instance ? PlaceController.Instance.CurrentLabel : "";
            if (label != _placeLabel)
            {
                _placeLabel = label;
                _placeName = PlaceController.ShortName(label);
                if (CoordinateLabel.IsMatch(_placeName)) _placeName = "";
            }

            if (wt && wt.IsMoon)
            {
                _cam.clearFlags = CameraClearFlags.SolidColor;
                _cam.backgroundColor = Color.black;
            }
            else _cam.clearFlags = CameraClearFlags.Skybox;

            if (GogglesOn && sampled && ViewerSettings.ShowOsd && !KeyPrompt.Active)
                UpdateTelemetry(link.Latest, link.PadV);
            if (UseFpvCamera)
            {
                // Keep the last view through a relink or until Liftoff acknowledges resumed goggles.
                if (sampled && !waitForGoggles)
                {
                    IsExternalLiftoffCamera = pose.ExternalCamera;
                    _lastFpvCamPos = pose.ExternalCamera ? pose.CamPos : pose.Pos + pose.Rot * pose.CamPos;
                    _lastFpvCamRot = pose.ExternalCamera ? pose.CamRot
                        : pose.Rot * pose.CamRot * Quaternion.Euler(-ViewerSettings.ExtraUptilt, 0f, 0f);
                    float fov = ViewerSettings.FovOverride > 0f ? ViewerSettings.FovOverride : pose.Fov * ViewerSettings.FovScale;
                    _lastFpvFov = Mathf.Clamp(fov, 10f, 170f);
                    _lastFpvNear = ViewerSettings.NearClip > 0f ? ViewerSettings.NearClip : Mathf.Clamp(pose.Near, 0.01f, 0.3f);
                    _hasLastFpvPose = true;
                    WaitingForFpvPose = false;
                }
                if (_hasLastFpvPose)
                {
                    _cam.transform.SetPositionAndRotation(_lastFpvCamPos, _lastFpvCamRot);
                    _cam.fieldOfView = _lastFpvFov;
                    _cam.nearClipPlane = _lastFpvNear;
                }
            }
            else if (!link.LinkRequested)
            {
                // Not linked yet: an overview of the place from above the ground, looking at the map origin.
                float loadStartedAt = wt ? wt.LoadStartedAt : 0f;
                if (!_overviewInitialized || loadStartedAt != _overviewLoadStartedAt)
                {
                    _overviewInitialized = true;
                    _overviewInitialPoseSet = false;
                    _overviewSettled = false;
                    _overviewLoadStartedAt = loadStartedAt;
                    _nextGround = Time.unscaledTime;
                    _overviewGroundKnown = PlaceController.Instance && PlaceController.Instance.InitialElevation(out _groundY);
                    _overviewSource = _overviewGroundKnown ? "elevation" : "fallback";
                    LogInitialCamera();
                }

                if (!_overviewGroundKnown && PlaceController.Instance && PlaceController.Instance.InitialElevation(out float elevation))
                { _groundY = elevation; _overviewGroundKnown = true; _overviewSource = "elevation"; LogInitialCamera(); }

                bool fullView = wt && wt.LoadDoneAt >= loadStartedAt;
                bool timedOut = Time.unscaledTime - loadStartedAt >= OverviewSettleTimeoutSeconds;
                // While holding (initial pose set, not settled, still loading) skip sampling: _groundY is the applied pose.
                bool holding = _overviewInitialPoseSet && !_overviewSettled && !fullView && !timedOut;
                if (Time.unscaledTime >= _nextGround && !holding)
                {
                    _nextGround = Time.unscaledTime + 1f;
                    float previousGroundY = _groundY;
                    bool groundHit = WorldTiles.OverviewGroundAt(out float gy, out bool rejected);
                    if (groundHit && _overviewGroundKnown && !_overviewSettled && gy > _groundY + 150f) { groundHit = false; rejected = true; }
                    bool moved = false;
                    string reason = null;
                    if (!_overviewSettled && !_overviewInitialPoseSet && groundHit && !fullView && !timedOut)
                    {
                        // First successful sample establishes the initial pose; later samples are held until settle.
                        _overviewInitialPoseSet = true;
                        moved = true;
                        reason = "initial";
                    }
                    else if (!_overviewSettled && (fullView || timedOut))
                    {
                        _overviewSettled = true;
                        moved = groundHit && gy != previousGroundY;
                        reason = timedOut && !fullView ? "timeout" : "settle";
                    }
                    else if (_overviewSettled && groundHit && Mathf.Abs(gy - previousGroundY) >= OverviewResampleThresholdMeters)
                    {
                        moved = true;
                        reason = "resample";
                    }
                    if (!groundHit && !_overviewGroundKnown && WorldTiles.GroundAt(0f, 0f, out float coarseY)) _groundY = coarseY;
                    if (moved) _groundY = gy;
                    if (moved && _overviewSource != "launch_spot") { _overviewGroundKnown = true; _overviewSource = "launch_spot"; LogInitialCamera(); }
                    else if (rejected && ViewerDiagnostics) Debug.Log("ViewerDiagnostics overview_camera_move reason=rejected ground sample implausible");
                    if (ViewerDiagnostics && moved)
                    {
                        float elapsed = wt ? Time.unscaledTime - wt.LoadStartedAt : Time.unscaledTime;
                        float progress = wt && wt.Tileset ? wt.Tileset.ComputeLoadProgress() : -1f;
                        Debug.Log(string.Format(CultureInfo.InvariantCulture,
                            "ViewerDiagnostics overview_camera_move reason={0} elapsed={1:0.0}s ground_from={2:0.###}m ground_to={3:0.###}m view_load={4:0.##}%",
                            reason, elapsed, previousGroundY, _groundY, progress));
                    }
                }
                var eye = new Vector3(0f, _groundY + 40f, -70f);
                Quaternion rotation = TourSkyPitchOverride is float skyPitch
                    ? Quaternion.Euler(-skyPitch, 0f, 0f)
                    : Quaternion.LookRotation(new Vector3(0f, _groundY + 10f, 0f) - eye, Vector3.up);
                _cam.transform.SetPositionAndRotation(eye, rotation);
                _cam.fieldOfView = 60f;
                _cam.nearClipPlane = 0.3f;
            }
            else
            {
                // Pilot's spot: a little behind the launch spot, looking at the drone (or at the pad before it exists).
                var eye = link.PadV + Quaternion.Euler(0f, link.PadYaw, 0f) * new Vector3(0f, 1.7f, -2.5f);
                Vector3 target = sampled ? pose.Pos : link.PadV + Vector3.up * 0.5f;
                Vector3 look = target - eye;
                _cam.transform.SetPositionAndRotation(eye, look.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(look, Vector3.up) : Quaternion.identity);
                _cam.fieldOfView = 60f;
                _cam.nearClipPlane = 0.1f;
            }
            UpdateFlightPointer(IsInFlightMode(race));
        }

        private void LogInitialCamera()
        {
            if (ViewerDiagnostics) Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "ViewerDiagnostics initial_camera source={0} ground={1:0.###}m eye={2:0.###}m", _overviewSource, _groundY, _groundY + 40f));
        }

        internal struct HudLayout
        {
            public Rect LoadBar, Status, LeftStick, RightStick, Speed, Altitude, LinkLost;
        }

        internal static HudLayout ComputeHudLayout(float w, float h)
        {
            const float box = 68f, gap = 14f, bottom = 8f;
            const float colW = 112f, readoutH = 52f;
            const float telemetryGap = 20f;
            float rightMargin = w >= 480f ? 48f : 24f;
            float statusW = Mathf.Min(460f, Mathf.Max(1f, w - 48f)), statusY = h - bottom - 24f;
            float sticksX = (w - (box * 2f + gap)) * 0.5f, sticksY = statusY - 6f - box;
            float barW = Mathf.Min(220f, Mathf.Max(1f, w - 48f)), barY = sticksY - 6f - 6f;
            float telemetryX = w - rightMargin - colW;
            // On narrow viewports, start below the race notice and the FPS counter.
            float telemetryY = w >= 760f ? 34f : 92f;
            return new HudLayout
            {
                LeftStick = new Rect(sticksX, sticksY, box, box),
                RightStick = new Rect(sticksX + box + gap, sticksY, box, box),
                Status = new Rect((w - statusW) * 0.5f, statusY, statusW, 24f),
                LoadBar = new Rect((w - barW) * 0.5f, barY, barW, 6f),
                Speed = new Rect(telemetryX, telemetryY, colW, readoutH),
                Altitude = new Rect(telemetryX, telemetryY + readoutH + telemetryGap, colW, readoutH),
                LinkLost = new Rect((w - statusW) * 0.5f, barY - 26f, statusW, 22f)
            };
        }

        private void UpdateTelemetry(Link.Snapshot s, Vector3 pad)
        {
            float now = Time.unscaledTime;
            if (now < _nextTelemetry) return;
            _nextTelemetry = now + 0.1f;

            int speed = Mathf.RoundToInt(s.Vel.magnitude * 3.6f);
            if (speed != _hudSpeed)
            {
                _hudSpeed = speed;
                _speedContent.text = speed.ToString(CultureInfo.InvariantCulture);
            }
            int altitude = Mathf.RoundToInt(s.Pos.y - pad.y);
            if (altitude != _hudHeight)
            {
                _hudHeight = altitude;
                _altitudeContent.text = altitude.ToString(CultureInfo.InvariantCulture);
            }
        }

        private void OnGUI()
        {
            if (UiTourRunner.Active && TourCameraOverride != null) return;
            if (HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active || Event.current.type != EventType.Repaint) return;
            var race = RaceController.Instance;
            if (race && race.IsBuilderActive) return;
            using (ViewerUi.Begin())
            {
                float w = ViewerUi.Width, h = ViewerUi.Height;
                var hud = ComputeHudLayout(w, h);
                if (_statusStyle == null)
                {
                    _statusStyle = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                    _telemetryValueStyle = new GUIStyle { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
                    _telemetryValueStyle.normal.textColor = Color.white;
                    _telemetryUnitStyle = new GUIStyle(_telemetryValueStyle) { fontSize = 11 };
                }
                var link = Link.Instance;
                if (!link) return;
                var wt = WorldTiles.Instance;
                if (wt && wt.ShowLoadBar) DrawLoadBar(hud.LoadBar, wt.UiLoadProgress);

                var s = link.Latest;
                if (GogglesOn)
                {
                    bool hasSticks = s != null && s.HasSticks;
                    DrawStickBox(hud.LeftStick, hasSticks ? s.Yaw : 0f, hasSticks ? s.Throttle : -1f);
                    DrawStickBox(hud.RightStick, hasSticks ? s.Roll : 0f, hasSticks ? s.Pitch : 0f);
                }
                if ((GogglesOn && ViewerSettings.ShowOsd && s != null) || UiTourRunner.Active)
                {
                    UiTourRunner.RecordControl("hud.speed", hud.Speed);
                    UiTourRunner.RecordControl("hud.altitude", hud.Altitude);
                    DrawTelemetry(hud.Speed, _speedContent, SpeedUnit);
                    DrawTelemetry(hud.Altitude, _altitudeContent, AltitudeUnit);
                    if (GogglesOn && !link.Linked) Shadowed(hud.LinkLost, LinkLost, _statusStyle);
                }

                var ws = WorldStream.Instance;
                string topStatus = "";
                if (WorldTiles.Problem.Length > 0) topStatus = WorldTiles.Problem;
                else if (link.BindError.Length > 0) topStatus = link.BindError;
                else if (link.ProtocolMismatch.Length > 0) topStatus = link.ProtocolMismatch;
                else if (!link.LiftoffAlive) topStatus = "Start Liftoff in Free Flight";
                else if (link.LiftoffState == Wire.StateMenu) topStatus = "Start a Free Flight in Liftoff";
                else if (ws && ws.BelowTerrain) topStatus = "Below terrain — press R to reset";
                else topStatus = HoldLine(link, ws);
                if (topStatus.Length == 0 && MapBoundary.IsActive)
                {
                    var pos = link.Spawned && link.Latest != null && link.SamplePose(out var bPos, out _) ? bPos
                        : link.LinkRequested ? link.PadV : _cam ? _cam.transform.position : Vector3.zero;
                    if (!MapBoundary.IsInside(pos)) topStatus = "Outside map boundary — fly back inside or press R to reset";
                    else if (MapBoundary.DistanceToEdge(pos) <= MapBoundary.WarnDistance)
                        topStatus = "Map boundary — stay inside for best performance";
                }
                if (topStatus.Length == 0)
                    topStatus = Time.unscaledTime < _actionNoticeUntil ? _actionNotice
                        : Time.unscaledTime < _angleNoticeUntil ? _angleNotice : PlaceStatus();
                if (topStatus.Length > 0)
                {
                    if (_statusContent.text != topStatus) _statusContent.text = topStatus;
                    Shadowed(hud.Status, _statusContent, _statusStyle);
                }
            }
        }

        private string PlaceStatus()
        {
            string status = PlaceController.Status;
            if (status.EndsWith(": no 3D coverage here (or still loading).", StringComparison.Ordinal))
                return "No 3D coverage here (or still loading).";
            if (status.Length > 0 && status != _placeLabel && !status.EndsWith(": loading", StringComparison.Ordinal))
                return status;
            return _placeName;
        }

        private void DrawTelemetry(Rect rect, GUIContent value, GUIContent unit)
        {
            Shadowed(new Rect(rect.x, rect.y, rect.width, 34f), value, _telemetryValueStyle);
            Shadowed(new Rect(rect.x, rect.y + 34f, rect.width, 14f), unit, _telemetryUnitStyle);
        }

        private static string HoldLine(Link link, WorldStream ws)
        {
            if (!link.LinkRequested) return "";
            if (!link.Spawned)
                return link.GroundGate && ws && !ws.GroundReady ? "Loading ground…" : "Loading launch spot…";
            string st = link.LiftoffStatus ?? "";
            if (st.StartsWith("data hold", StringComparison.Ordinal)) return "Waiting for ground…";
            if (st.StartsWith("launch hold", StringComparison.Ordinal)) return "Raise throttle to launch";
            return "";
        }

        private static void DrawLoadBar(Rect r, float progress)
        {
            if (Event.current.type != EventType.Repaint) return;
            var color = GUI.color;
            var pixel = Texture2D.whiteTexture;
            GUI.color = new Color(1f, 1f, 1f, 0.22f);
            GUI.DrawTexture(r, pixel);
            var inner = new Rect(r.x + 1f, r.y + 1f, r.width - 2f, r.height - 2f);
            GUI.color = new Color(0f, 0f, 0f, 0.68f);
            GUI.DrawTexture(inner, pixel);
            GUI.color = new Color(0.42f, 0.86f, 1f, 0.92f);
            inner.width *= Mathf.Clamp01(progress);
            GUI.DrawTexture(inner, pixel);
            GUI.color = color;
        }

        private static void DrawStickBox(Rect r, float sx, float sy)
        {
            if (Event.current.type != EventType.Repaint) return;
            var color = GUI.color;
            var pixel = Texture2D.whiteTexture;
            GUI.color = new Color(0f, 0f, 0f, 0.52f);
            GUI.DrawTexture(r, pixel);
            GUI.color = new Color(1f, 1f, 1f, 0.34f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), pixel);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), pixel);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), pixel);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), pixel);
            GUI.color = new Color(1f, 1f, 1f, 0.16f);
            GUI.DrawTexture(new Rect(r.x, r.center.y, r.width, 1f), pixel);
            GUI.DrawTexture(new Rect(r.center.x, r.y, 1f, r.height), pixel);
            float half = r.width * 0.5f - 6f;
            float dx = r.center.x + Mathf.Clamp(sx, -1f, 1f) * half;
            float dy = r.center.y - Mathf.Clamp(sy, -1f, 1f) * half;
            var dot = HomeSkin.Dot ? HomeSkin.Dot : pixel;
            GUI.color = new Color(0f, 0f, 0f, 0.75f);
            GUI.DrawTexture(new Rect(dx - 5f, dy - 5f, 10f, 10f), dot);
            GUI.color = new Color(0.42f, 0.86f, 1f, 0.98f);
            GUI.DrawTexture(new Rect(dx - 4f, dy - 4f, 8f, 8f), dot);
            GUI.color = color;
        }

        private static void Shadowed(Rect r, GUIContent content, GUIStyle style)
        {
            var c = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.8f);
            GUI.Label(new Rect(r.x + 2, r.y + 2, r.width, r.height), content, style);
            GUI.color = Color.white;
            GUI.Label(r, content, style);
            GUI.color = c;
        }
    }
}
