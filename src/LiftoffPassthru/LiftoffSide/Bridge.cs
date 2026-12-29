using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Rewired;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Liftoff end of the link (docs/DRONE_CONTRACT.md). Liftoff stays the only simulation of the drone; this sends its
    /// pose after every physics step, takes the host's ground and objects, and lets Liftoff read the radio while the host
    /// has focus.
    /// </summary>
    [DefaultExecutionOrder(10000)]
    internal sealed class Bridge : MonoBehaviour
    {
        private Endpoint _ep;
        private readonly MemoryStream _ms = new MemoryStream(1 << 16);
        private uint _seq;
        private readonly Settings _settings = new Settings();
        private int _appliedSettings = -1;

        private Rigidbody _body;
        private ModelExport.Result _model;
        private float _lastFind = -4f, _nextStatus, _nextModel, _nextNeed, _missingSince = -1f;

        // Link
        private bool _linked, _spawnPending;
        // Ground gate (CONTRACT section 3 Link / Ground): the Viewer must confirm ground before launch.
        private bool _gate, _groundReady, _held, _heldWasKinematic;
        // Gate mode launch: the drone starts a little above the ground and stays frozen until the pilot raises the throttle,
        // seen as the motors spinning well above idle (the radio's input names are obfuscated, the propellers are not).
        private bool _launchWait, _paused;
        private bool _flightStarted;
        private string _forceSeen = "0";                   // Settings "ForceLaunch": a changed value releases the launch hold (self-test)
        private const float GatedLaunchHeight = 1.5f;      // metres above the pad: clears small obstacles
        private const float ThrottleRpm = 3000f;           // mean prop rpm that counts as throttle applied (idle is ~1200)
        private double _groundTime;
        private bool _hasFloor;
        private float _floorViewerY;
        private double _floorTime, _nextFloorLog;
        private string _turtleSeen = "0";
        private string _setPadSeen = "";
        private int? _portalTeleportSeen;
        private bool _portalPending;
        private byte _portalPhase;
        private Vector3 _portalExitPosViewer;
        private Quaternion _portalDeltaRot = Quaternion.identity;
        private double _ignoreFloorUntil, _movementSent;

        // Liftoff's flyable-zone checker (on the drone) respawns it after a while outside the chosen level's zone. The
        // linked world is not that level, so the checkers are switched off while linked and back on at unlink.
        private static readonly Type ZoneCheckerType = typeof(DroneSpawnPoint).Assembly.GetType("FlyableZoneChecker");
        private readonly System.Collections.Generic.List<Behaviour> _zoneOff = new System.Collections.Generic.List<Behaviour>();
        private float _lastZoneScan, _nextSweep;
        // A host that crashes or is closed while linked would leave Liftoff's level hidden and the drone frozen: unlink when it
        // has sent nothing at all for this long (every host sends something every few seconds while linked).
        private float _hostSeen;
        private const float HostSilenceSeconds = 10f;
        private Vector3 _padV;
        private float _padYaw, _linkTime;
        private LevelSwap _level;
        private World _world;

        // Goggles (the pilot looking through the drone)
        private double _gogglesTime;
        private bool _gogglesOn, _gogglesApplied;
        private bool? _rewiredBackground;
        private readonly List<int>[] _stickActionIds = { new List<int>(), new List<int>(), new List<int>(), new List<int>() }; // T/Y/P/R
        private readonly float[] _stickValues = new float[4];
        private bool _sticksResolved, _hasSticks, _actionsEverMoved, _stickSourceLogged, _stickIdleDiagLogged;
        private float _stickThrottle, _stickYaw, _stickPitch, _stickRoll, _stickDiagStart = -1f;
        private string _stickSource = "";

        // Camera mount relative to the visual drone
        private Vector3 _camPos;
        private Quaternion _camRot = Quaternion.identity;
        private bool _externalCam;
        private float _camFov = 60f, _camNear = 0.05f;
        private int _camMask = ~0;
        private Camera _activeCam;
        private Camera _mountCamera;
        private bool _mountExact;
        private Vector3 _mountPosition;
        private Quaternion _mountRotation = Quaternion.identity;
        private Quaternion _pitchCandidate;
        private float _externalSince = -1f, _pitchSince = -1f;
        private Func<Camera, int> _cameraMask;
        private BinaryWriter _poseWriter;

        private int RealCameraMask(Camera camera) =>
            camera.cullingMask != 0 || _level == null ? camera.cullingMask : _level.RealMask(camera);

        private void Awake()
        {
            _ep = new Endpoint(Wire.PortLiftoff, Wire.PortHost);
            _cameraMask = RealCameraMask;
            _poseWriter = new BinaryWriter(_ms, System.Text.Encoding.UTF8, true);
            StartCoroutine(AfterPhysics());
        }

        private void OnDestroy()
        {
            _poseWriter?.Dispose();
            Unlink("plugin unloaded");
            SetBackgroundInput(false);
            _ep?.Dispose();
        }

        private void Update()
        {
            Receive();
            if (Time.unscaledTime >= _lastFind + (_linked && _body ? 4.0f : 1f))
            {
                _lastFind = Time.unscaledTime;
                FindDrone();
            }

            bool goggles = _linked && _gogglesOn && Wire.Now() - _gogglesTime < FocusPatch.GogglesTimeoutSeconds;
            if (goggles != _gogglesApplied)
            {
                _gogglesApplied = goggles;
                LPlugin.Log.LogInfo(goggles ? "Goggles on: Liftoff reads its controls in the background"
                                            : "Goggles off: Liftoff ignores input while unfocused");
            }
            FocusPatch.Force = goggles;
            SetBackgroundInput(goggles);
            _level?.SetViewHidden(goggles && _settings.Bool("HideLiftoffView", true));

            if (_linked)
            {
                ReadSticks();
                if (_appliedSettings != _settings.Version)
                {
                    // FloorY is a sample. Consuming it lets identical heights refresh on receipt.
                    string floor = _settings.Str("FloorY", "");
                    if (floor.Length != 0)
                    {
                        if (!_portalPending && Wire.Now() >= _ignoreFloorUntil)
                        {
                            _floorViewerY = _settings.Float("FloorY", float.NaN);
                            _hasFloor = !float.IsNaN(_floorViewerY) && !float.IsInfinity(_floorViewerY);
                            _floorTime = Wire.Now();
                        }
                        _settings.Set("FloorY", "");
                    }
                    _appliedSettings = _settings.Version;
                    _paused = _settings.Bool("Paused", false);
                    _level.ApplySettings(_settings);
                    _world.ApplyMaterialSettings(_settings);
                }
                ApplySetPad();
                if (_spawnPending && (_gate ? GroundOk() : _world.HasTileAt(_padV) || Time.unscaledTime - _linkTime > 10f)) SpawnOnPad();
                ApplyPortalTeleport();
                _world.PumpBakes();
                if (Time.unscaledTime - _hostSeen > HostSilenceSeconds) { Unlink("the host stopped answering"); return; }
                if (_gate && !_spawnPending)
                {
                    string force = _settings.Str("ForceLaunch", "0");
                    if (force != _forceSeen)
                    {
                        _forceSeen = force;
                        if (_launchWait)
                        {
                            _launchWait = false;
                            _flightStarted = true;
                            LPlugin.Log.LogInfo("Launch hold released by the host");
                        }
                    }
                    if (_launchWait && MeanRpm() > ThrottleRpm)
                    {
                        _launchWait = false;
                        _flightStarted = true;
                        LPlugin.Log.LogInfo($"Throttle applied (motors at {MeanRpm():0} rpm): drone released");
                    }
                    SetHold((!_flightStarted && (!GroundOk() || _launchWait)) || _paused);
                }
                else if (!_spawnPending) SetHold(_paused);
                string turtle = _settings.Str("TurtleFlip", "0");
                if (turtle != _turtleSeen)
                {
                    _turtleSeen = turtle;
                    if (!_paused && _body)
                    {
                        if (_held)
                        {
                            _launchWait = false;
                            _flightStarted = true;
                            SetHold(false);
                        }
                        DroneAccess.TurtleFlip(_body);
                        LPlugin.Log.LogInfo("Turtle flip: drone righted");
                    }
                }
                if (_flightStarted && !_paused && !_held && _body && _hasFloor) RescueBelowFloor();
                if (Time.unscaledTime >= _nextSweep && _level != null)
                {
                    _nextSweep = Time.unscaledTime + 4.0f;
                    int swept = _level.SweepColliders(_body);
                    if (swept > 0) LPlugin.Log.LogInfo($"Switched off {swept} more level collider(s) (kept roots or created after the link)");
                }
                if (Time.unscaledTime >= _lastZoneScan + (_body ? 4.0f : 1f))
                {
                    _lastZoneScan = Time.unscaledTime;
                    DisableZoneCheckers();
                }
                if (_body) _world.TrimTiles(_body.position - _world.Offset, Mathf.Max(200f, _settings.Float("GroundRadius", 96f) * 3f));
                if (Time.unscaledTime >= _nextNeed) { _nextNeed = Time.unscaledTime + 0.5f; SendNeedMesh(); }
            }

            if (_model != null && Time.unscaledTime >= _nextModel) { _nextModel = Time.unscaledTime + 1f; SendModel(); }
            if (!_menuExportDone && !_body && LPlugin.TestFlag("export_menu_drone")) ExportMenuDrone();
            if (Time.unscaledTime >= _nextStatus) { _nextStatus = Time.unscaledTime + 1f; SendStatus(); }
        }

        private void LateUpdate()
        {
            if (!_body || _model == null) return;
            var root = _body.transform;
            CaptureCamera(root);
            // External cameras run on the visual clock. Capture the render body and camera together.
            if (_externalCam) SendPose();
        }

        // ---------- drone ----------

        private void FindDrone()
        {
            // FindBody skips kinematic bodies, and a held drone is kinematic on purpose: keep the one being held. A body
            // Liftoff destroyed (a crash reset) reads as null here and is looked up again.
            var body = _held && _body ? _body : DroneAccess.FindBody();
            if (!body)
            {
                if (_linked)
                {
                    // A crash reset can rebuild the drone; only a drone gone for a while means the flight ended.
                    if (_missingSince < 0f) _missingSince = Time.unscaledTime;
                    if (Time.unscaledTime - _missingSince < 5f) return;
                    Unlink("drone gone (left the flight?)");
                }
                _missingSince = -1f; _body = null; _model = null;
                return;
            }
            _missingSince = -1f;
            if (body && body == _body && _model != null)
            {
                // Prop physics modules can appear after the export; a changed part tree (new build) means re-export.
                for (int k = 0; k < _model.Props.Length; k++)
                    if (!_model.Props[k] && _model.PropParts[k]) _model.Props[k] = _model.PropParts[k].GetComponent<Propeller>();
                if (!PartsChanged(body)) { LogTransientsOnce(body); return; }
                LPlugin.Log.LogInfo("Drone part tree changed: exporting again");
                _body = null;
            }
            if (body == _body) return;
            _body = body;
            _model = null;
            _mountCamera = null;
            _mountExact = false;
            _mountPosition = Vector3.zero;
            _mountRotation = Quaternion.identity;
            _externalSince = _pitchSince = -1f;
            _transientLogged = false;
            LPlugin.Log.LogInfo($"Drone found: {body.name}, {body.mass:0.###} kg, {DroneAccess.PropellerCount(body)} propellers, physics {1f / Time.fixedDeltaTime:0} Hz, " +
                $"scene root {body.transform.root.name}, child rigidbodies {body.GetComponentsInChildren<Rigidbody>(true).Length - 1}");
            try { _model = ModelExport.Export(body.transform, Mathf.RoundToInt(_settings.Float("TextureSize", 1024f))); }
            catch (Exception e) { LPlugin.Log.LogError("Drone model export failed: " + e); }
            _frame = body.GetComponentInChildren<FramePart>(true);
            body.GetComponentsInChildren(true, _frameScan);
            _frameCount = _frameScan.Count;
        }

        // Periodic build-change detection. Liftoff adds and removes non-part children under
        // the drone during a flight (e.g. at a race start/finish line), so a raw transform count is not a build change and
        // re-exporting on it froze Liftoff twice per line crossing. A new build replaces the drone's parts, so only the
        // parts are compared: the exported frame or a propeller destroyed, or the FramePart/PropellerPart count changed.
        // shortcut: a build that swaps only motors/camera/battery in place, keeping frame and props, is not detected; add
        // those part types here if Liftoff ever rebuilds that way mid-flight (builds normally change in the menus, which
        // replaces the whole body and is caught by the body check).
        private FramePart _frame;
        private int _frameCount;
        private readonly System.Collections.Generic.List<FramePart> _frameScan = new System.Collections.Generic.List<FramePart>();
        private readonly System.Collections.Generic.List<PropellerPart> _propScan = new System.Collections.Generic.List<PropellerPart>();
        private readonly System.Collections.Generic.List<Transform> _treeScan = new System.Collections.Generic.List<Transform>();
        private bool _transientLogged;

        private bool PartsChanged(Rigidbody body)
        {
            if (_frameCount > 0 && !_frame) return true;      // a drone found through Propeller alone has no frame to lose
            var parts = _model.PropParts;
            for (int k = 0; k < parts.Length; k++) if (!parts[k]) return true;
            body.GetComponentsInChildren(true, _propScan);          // list overloads: no allocation per check
            if (_propScan.Count != parts.Length) return true;
            body.GetComponentsInChildren(true, _frameScan);
            return _frameScan.Count != _frameCount;
        }

        /// <summary>Once per flight, name the non-part children Liftoff added or removed so we learn what they are.</summary>
        private void LogTransientsOnce(Rigidbody body)
        {
            if (_transientLogged) return;
            body.GetComponentsInChildren(true, _treeScan);
            bool gone = false;
            for (int i = 0; i < _model.Nodes.Count && !gone; i++) gone = !_model.Nodes[i];
            if (_treeScan.Count == _model.Nodes.Count && !gone) return;
            _transientLogged = true;
            var known = new System.Collections.Generic.HashSet<Transform>(_model.Nodes);
            var sb = new System.Text.StringBuilder("Drone children changed but parts did not: ignored, no re-export (logged once per flight)");
            foreach (var t in _treeScan)
                if (!known.Contains(t)) sb.Append("\n  added: ").Append(LivePath(t, body.transform));
            var bind = _model.Model.Nodes;
            for (int i = 0; i < _model.Nodes.Count; i++)
                if (!_model.Nodes[i]) sb.Append("\n  removed: ").Append(ExportedPath(i, bind));
            LPlugin.Log.LogInfo(sb.ToString());
        }

        private static string LivePath(Transform t, Transform root)
        {
            string p = t.name;
            for (var a = t.parent; a && a != root; a = a.parent) p = a.name + "/" + p;
            return p;
        }

        private static string ExportedPath(int i, System.Collections.Generic.List<ModelFile.Node> nodes)
        {
            string p = nodes[i].Name;
            for (int a = nodes[i].Parent; a > 0; a = nodes[a].Parent) p = nodes[a].Name + "/" + p;
            return p;
        }

        /// <summary>Rewired drops input while Liftoff is unfocused unless told otherwise; only while the goggles are on.</summary>
        private void SetBackgroundInput(bool on)
        {
            if (_rewiredBackground == on || !ReInput.isReady) return;
            ReInput.configuration.ignoreInputWhenAppNotInFocus = !on;
            _rewiredBackground = on;
        }

        private void ResolveStickActions()
        {
            _sticksResolved = true;
            foreach (var ids in _stickActionIds) ids.Clear();
            try
            {
                var axisNames = new List<string>();
                foreach (var action in ReInput.mapping.Actions)
                {
                    if (action == null || action.type != InputActionType.Axis) continue;
                    string names = (action.name ?? "") + " " + (action.descriptiveName ?? "");
                    axisNames.Add($"{action.id}:{action.name}/{action.descriptiveName}");
                    bool Matches(params string[] aliases) => aliases.Any(alias => names.IndexOf(alias, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (Matches("throttle", "collective", "thrust", "gas", "leftvertical", "left_vertical", "lefty", "left_y")) _stickActionIds[0].Add(action.id);
                    if (Matches("yaw", "rudder", "lefthorizontal", "left_horizontal", "leftx", "left_x")) _stickActionIds[1].Add(action.id);
                    if (Matches("pitch", "elevator", "rightvertical", "right_vertical", "righty", "right_y")) _stickActionIds[2].Add(action.id);
                    if (Matches("roll", "aileron", "righthorizontal", "right_horizontal", "rightx", "right_x")) _stickActionIds[3].Add(action.id);
                }
                var matches = _stickActionIds.Select(ids => $"{ids.Count} [{string.Join(", ", ids)}]");
                var joysticks = ReInput.controllers.Joysticks.Where(joy => joy != null && joy.isConnected)
                    .Select(joy => $"{joy.name} ({joy.axisCount} axes)");
                LPlugin.Log.LogInfo($"Stick action matches (T/Y/P/R): {string.Join(", ", matches)}; axes: {string.Join(", ", axisNames)}; joysticks: {string.Join(", ", joysticks)}");
            }
            catch (Exception e)
            {
                LPlugin.Log.LogWarning("Stick axis discovery failed: " + e.Message);
            }
        }

        private static float ReadControllerAxis(ControllerWithAxes c, int index)
        {
            float value = c.GetAxis(index);
            return Mathf.Abs(value) > 1e-4f ? value : c.GetAxisRaw(index);
        }

        private static ControllerWithAxes FindBestController(out float activity)
        {
            ControllerWithAxes mostActive = null, mostRecent = null;
            float highestActivity = 0f, recentActivity = 0f;
            double latest = double.NegativeInfinity;

            void Consider(ControllerWithAxes controller)
            {
                if (controller == null || !controller.isConnected || controller.axisCount < 4) return;
                float sum = 0f;
                for (int i = 0; i < Mathf.Min(8, controller.axisCount); i++) sum += Mathf.Abs(ReadControllerAxis(controller, i));
                if (mostActive == null || sum > highestActivity)
                {
                    highestActivity = sum;
                    mostActive = controller;
                }
                double last = controller.GetLastTimeActive();
                if (mostRecent == null || last > latest)
                {
                    latest = last;
                    recentActivity = sum;
                    mostRecent = controller;
                }
            }

            foreach (var joy in ReInput.controllers.Joysticks) Consider(joy);
            foreach (var custom in ReInput.controllers.CustomControllers) Consider(custom);
            if (highestActivity > 0.05f)
            {
                activity = highestActivity;
                return mostActive;
            }
            activity = recentActivity;
            return mostRecent;
        }

        private static float ReadActionAxis(Player player, int id)
        {
            float value = player.GetAxis(id);
            return Mathf.Abs(value) > 1e-4f ? value : player.GetAxisRaw(id);
        }

        private void ReadSticks()
        {
            _hasSticks = false;
            if (!ReInput.isReady || ReInput.players == null) return;
            if (!_sticksResolved) ResolveStickActions();

            Array.Clear(_stickValues, 0, _stickValues.Length);
            bool matchedAll = Array.TrueForAll(_stickActionIds, ids => ids.Count > 0);
            foreach (var player in ReInput.players.AllPlayers)
            {
                if (player == null) continue;
                for (int i = 0; i < _stickActionIds.Length; i++)
                {
                    foreach (int id in _stickActionIds[i])
                    {
                        float value = ReadActionAxis(player, id);
                        if (Mathf.Abs(value) > Mathf.Abs(_stickValues[i])) _stickValues[i] = value;
                    }
                }
            }

            bool actionsMoving = Array.Exists(_stickValues, value => Mathf.Abs(value) > 0.01f);
            if (actionsMoving) _actionsEverMoved = true;
            bool actionsIdle = !actionsMoving && !_actionsEverMoved;
            string source = "actions";
            if (!matchedAll || actionsIdle)
            {
                var ctrl = FindBestController(out float activity);
                if (ctrl != null && (!matchedAll || activity > 0.05f))
                {
                    // shortcut: raw controller axis fallback assumes axes 0..3; tune if a radio maps higher channels
                    for (int i = 0; i < _stickValues.Length; i++)
                        if (_stickActionIds[i].Count == 0 || (actionsIdle && activity > 0.05f))
                            _stickValues[i] = ReadControllerAxis(ctrl, i);
                    source = "controller:" + ctrl.name;
                }
                else if (!matchedAll)
                {
                    LogIdleSticks();
                    return;
                }
            }

            _stickThrottle = Mathf.Clamp(_stickValues[0], -1f, 1f);
            _stickYaw = Mathf.Clamp(_stickValues[1], -1f, 1f);
            _stickPitch = Mathf.Clamp(_stickValues[2], -1f, 1f);
            _stickRoll = Mathf.Clamp(_stickValues[3], -1f, 1f);
            _hasSticks = true;
            if ((!_stickSourceLogged || _stickSource != source) &&
                (Mathf.Abs(_stickThrottle) > 0.02f || Mathf.Abs(_stickYaw) > 0.02f ||
                 Mathf.Abs(_stickPitch) > 0.02f || Mathf.Abs(_stickRoll) > 0.02f))
            {
                _stickSourceLogged = true;
                _stickSource = source;
                LPlugin.Log.LogInfo($"Stick telemetry active via {source} (T={_stickThrottle:0.00}, Y={_stickYaw:0.00}, P={_stickPitch:0.00}, R={_stickRoll:0.00})");
            }
            LogIdleSticks();
        }

        private void LogIdleSticks()
        {
            if (!_gogglesApplied || _stickSourceLogged || _stickIdleDiagLogged) return;
            if (_stickDiagStart < 0f) _stickDiagStart = Time.unscaledTime;
            if (Time.unscaledTime - _stickDiagStart < 3f) return;
            _stickIdleDiagLogged = true;

            var joysticks = new List<string>();
            foreach (var joy in ReInput.controllers.Joysticks)
            {
                if (joy == null || !joy.isConnected) continue;
                var axes = new List<string>();
                for (int i = 0; i < Mathf.Min(8, joy.axisCount); i++) axes.Add($"{i}={joy.GetAxisRaw(i):0.000}");
                joysticks.Add($"{joy.name} [{string.Join(", ", axes)}]");
            }

            var actions = new List<string>();
            foreach (var player in ReInput.players.AllPlayers)
            {
                if (player == null) continue;
                foreach (var action in ReInput.mapping.Actions)
                {
                    if (action == null || action.type != InputActionType.Axis) continue;
                    float value = ReadActionAxis(player, action.id);
                    if (value != 0f) actions.Add($"player {player.id} {action.id}:{action.name}/{action.descriptiveName}={value:0.000}");
                }
            }
            LPlugin.Log.LogInfo($"Stick telemetry idle: raw joystick axes [{string.Join(", ", joysticks)}]; non-zero axis actions [{string.Join(", ", actions)}]");
        }

        private void CaptureCamera(Transform root)
        {
            var cam = DroneAccess.ActiveCamera(_cameraMask);
            bool changed = _activeCam != cam;
            if (changed)
            {
                _activeCam = cam;
                _externalSince = _pitchSince = -1f;
            }
            if (!cam)
            {
                _externalCam = false;
                _camPos = Vector3.zero;
                _camRot = Quaternion.identity;
                _camFov = 60f;
                _camNear = 0.05f;
                _camMask = ~0;
                return;
            }

            var inverse = Quaternion.Inverse(root.rotation);
            var relativePosition = inverse * (cam.transform.position - root.position);
            var relativeRotation = inverse * cam.transform.rotation;
            bool parented = cam.transform.IsChildOf(root);
            bool wasExternal = _externalCam;
            bool still = _body.velocity.sqrMagnitude < 0.09f && _body.angularVelocity.sqrMagnitude < 0.04f;
            bool close = relativePosition.sqrMagnitude < 0.45f * 0.45f;
            bool exact = parented || (close && still);
            bool newMount = _mountCamera != cam;
            if ((newMount && close) || (exact && (newMount || !_mountExact)))
            {
                _mountCamera = cam;
                _mountExact = exact;
                // An unparented camera can trail the moving drone. Sample its mount once until it can be calibrated.
                _mountPosition = exact ? relativePosition : Vector3.ClampMagnitude(relativePosition, 0.20f);
                _mountRotation = relativeRotation;
                _pitchSince = -1f;
            }
            // shortcut: infer mode for unparented cameras until Liftoff exposes the active camera controller.
            // Keep a calibrated mount through external views, and allow for visual-follow lag at speed.
            if (parented || close)
            {
                _externalCam = false;
                _externalSince = -1f;
            }
            else if (_mountCamera != cam)
            {
                _externalCam = true;
                _externalSince = -1f;
            }
            else
            {
                float separation = _body.velocity.magnitude * 0.12f + 0.65f;
                if (relativePosition.sqrMagnitude > separation * separation)
                {
                    if (changed) _externalCam = true;
                    else
                    {
                        if (_externalSince < 0f) _externalSince = Time.unscaledTime;
                        if (Time.unscaledTime - _externalSince >= 0.2f) _externalCam = true;
                    }
                }
                else
                {
                    _externalSince = -1f;
                }
            }

            // Accept an uptilt edit only when it holds and turns around the mount's local X axis.
            Quaternion delta = Quaternion.Inverse(_mountRotation) * relativeRotation;
            bool pitchOnly = _mountExact && _mountCamera == cam && !_externalCam && (parented || still)
                && (delta.y * delta.y + delta.z * delta.z) < 0.00002f
                && (relativePosition - _mountPosition).sqrMagnitude < 0.01f * 0.01f
                && Quaternion.Angle(_mountRotation, relativeRotation) > 0.75f;
            if (!pitchOnly) _pitchSince = -1f;
            else if (_pitchSince < 0f || Quaternion.Angle(_pitchCandidate, relativeRotation) > 0.25f)
            {
                _pitchCandidate = relativeRotation;
                _pitchSince = Time.unscaledTime;
            }
            else if (Time.unscaledTime - _pitchSince >= 0.2f)
            {
                _mountRotation = _pitchCandidate;
                _pitchSince = -1f;
            }
            _camPos = _externalCam ? relativePosition : _mountPosition;
            _camRot = _externalCam ? relativeRotation : _mountRotation;
            _camFov = cam.fieldOfView;
            _camNear = cam.nearClipPlane;
            _camMask = RealCameraMask(cam);
            if (changed || wasExternal != _externalCam)
                LPlugin.Log.LogInfo($"Mirroring Liftoff camera '{cam.name}' mode={(_externalCam ? "external" : "FPV")} parented={parented} " +
                    $"localPos={relativePosition.ToString("F3")} localRot={relativeRotation.eulerAngles.ToString("F1")} fov={_camFov:0} near={_camNear:0.###} mask=0x{_camMask:X8}");
        }

        // Test hook (autotest/export_menu_drone exists): export the drone on the main-menu pedestal, which has no rigidbody,
        // so the exporter can be checked without a flight (e.g. headless).
        private bool _menuExportDone;
        private float _menuExportAfter = -1f;

        private void ExportMenuDrone()
        {
            var frame = FindObjectOfType<FramePart>();
            if (!frame) return;
            if (_menuExportAfter < 0f) { _menuExportAfter = Time.unscaledTime + 5f; return; }   // let the menu finish building it
            if (Time.unscaledTime < _menuExportAfter) return;
            _menuExportDone = true;
            try
            {
                var res = ModelExport.Export(frame.transform, 512);
                LPlugin.Log.LogInfo($"TEST menu drone exported: {res.Hash:X8} -> {res.Dir}");
            }
            catch (Exception e) { LPlugin.Log.LogError("TEST menu drone export failed: " + e); }
        }

        // ---------- link ----------

        private void DisableZoneCheckers()
        {
            if (ZoneCheckerType == null) return;
            foreach (var o in FindObjectsOfType(ZoneCheckerType))
                if (o is Behaviour b && b.enabled)
                {
                    b.enabled = false;
                    _zoneOff.Add(b);
                    LPlugin.Log.LogInfo("Flyable-zone checker switched off while linked (the linked world has no level zone)");
                }
        }

        private void RestoreZoneCheckers()
        {
            foreach (var b in _zoneOff) if (b) b.enabled = true;
            _zoneOff.Clear();
        }

        private bool GroundOk() => _groundReady && Wire.Now() - _groundTime < 2.0;

        /// <summary>Mean rpm of the drone's propellers (0 when the drone or its model is not known yet).</summary>
        private float MeanRpm()
        {
            var props = _model?.Props;
            if (props == null || props.Length == 0) return 0f;
            float sum = 0f; int n = 0;
            foreach (var p in props) if (p) { sum += p.ActualRPM; n++; }
            return n > 0 ? sum / n : 0f;
        }

        /// <summary>Freezes the drone during a launch hold or a Viewer pause.</summary>
        private void SetHold(bool hold)
        {
            if (hold == _held && (!hold || !_body || _body.isKinematic)) return;
            if (hold)
            {
                if (!_body) return;
                if (!_held)
                {
                    _heldWasKinematic = _body.isKinematic;
                    if (_paused) LPlugin.Log.LogInfo("Drone paused by the Viewer");
                    else if (GroundOk()) LPlugin.Log.LogInfo("Drone held until the throttle is raised");
                    else LPlugin.Log.LogWarning("No ground from the host: drone held");
                }
                _held = true;
                if (!_body.isKinematic) { _body.velocity = Vector3.zero; _body.angularVelocity = Vector3.zero; _body.isKinematic = true; }
            }
            else
            {
                _held = false;
                if (_body) _body.isKinematic = _heldWasKinematic;
                LPlugin.Log.LogInfo("Drone released");
            }
        }

        private void RescueBelowFloor()
        {
            if (_portalPending || Wire.Now() < _ignoreFloorUntil) return;
            double now = Wire.Now();
            if (now - _floorTime >= 2.5) return;
            float floor = _floorViewerY + _world.Offset.y;
            var position = _body.position;
            if (position.y >= floor - 0.6f) return;
            position.y = floor + 0.35f;
            _body.position = position;
            var velocity = _body.velocity;
            velocity.y = Mathf.Max(0f, velocity.y);
            _body.velocity = velocity;
            if (now >= _nextFloorLog)
            {
                _nextFloorLog = now + 2.5;
                LPlugin.Log.LogInfo("Drone lifted above the Viewer floor");
            }
        }

        private static bool TryFiniteFloat(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool TryCommandPosition(string[] parts, int length, out Vector3 position, out int sequence)
        {
            position = default;
            sequence = 0;
            if (parts.Length != length ||
                !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out sequence) ||
                !TryFiniteFloat(parts[1], out float x) ||
                !TryFiniteFloat(parts[2], out float y) ||
                !TryFiniteFloat(parts[3], out float z)) return false;
            position = new Vector3(x, y, z);
            return true;
        }

        private void ApplySetPad()
        {
            string value = _settings.Str("SetPad", "");
            if (value.Length == 0 || value == _setPadSeen) return;
            _setPadSeen = value;
            _settings.Set("SetPad", "");
            var parts = value.Split('|');
            if (!TryCommandPosition(parts, 5, out var padV, out _) || !TryFiniteFloat(parts[4], out float yaw)) return;
            _padV = padV;
            _padYaw = yaw;
            SpawnOnPad();
        }

        private void ApplyPortalTeleport()
        {
            string value = _settings.Str("PortalTeleport", "");
            if (value.Length == 0) return;
            _settings.Set("PortalTeleport", "");
            var parts = value.Split('|');
            if (!TryCommandPosition(parts, 8, out var exitPosViewer, out int sequence) ||
                (_portalTeleportSeen.HasValue && unchecked(sequence - _portalTeleportSeen.Value) <= 0) ||
                !TryFiniteFloat(parts[4], out float x) ||
                !TryFiniteFloat(parts[5], out float y) ||
                !TryFiniteFloat(parts[6], out float z) ||
                !TryFiniteFloat(parts[7], out float w)) return;
            _portalTeleportSeen = sequence;
            if (!_linked || !_body || _paused || _spawnPending) return;

            double magnitude = Math.Sqrt((double)x * x + (double)y * y + (double)z * z + (double)w * w);
            var deltaRot = magnitude < 1e-6 ? Quaternion.identity :
                new Quaternion((float)(x / magnitude), (float)(y / magnitude), (float)(z / magnitude), (float)(w / magnitude));
            _hasFloor = false;
            _settings.Set("FloorY", "");
            _portalExitPosViewer = exitPosViewer;
            _portalDeltaRot = deltaRot;
            _portalPending = true;
        }

        private void FixedUpdate()
        {
            if (!_portalPending) return;
            if (!_linked || !_body) { _portalPending = false; return; }
            if (_paused) return;
            _portalPending = false;

            if (_launchWait || _held)
            {
                _launchWait = false;
                _flightStarted = true;
                SetHold(false);
            }

            Vector3 fromViewer = _body.position - _world.Offset;
            var prevVel = _body.velocity;
            var prevAngVel = _body.angularVelocity;
            bool wasKinematic = _body.isKinematic;
            var prevCcd = _body.collisionDetectionMode;
            bool prevDetect = _body.detectCollisions;
            var prevInterp = _body.interpolation;

            var targetPos = _portalExitPosViewer + _world.Offset;
            var targetRot = _portalDeltaRot * _body.rotation;
            // Disable collision detection, CCD and interpolation while teleporting so PhysX cannot sweep through tiles between gates.
            try
            {
                _body.detectCollisions = false;
                _body.collisionDetectionMode = CollisionDetectionMode.Discrete;
                _body.interpolation = RigidbodyInterpolation.None;
                _body.isKinematic = true;
                _body.transform.SetPositionAndRotation(targetPos, targetRot);
                _body.position = targetPos;
                _body.rotation = targetRot;
                Physics.SyncTransforms();
            }
            finally
            {
                _body.isKinematic = wasKinematic;
                _body.interpolation = prevInterp;
                _body.collisionDetectionMode = prevCcd;
                _body.detectCollisions = prevDetect;
            }
            if (!wasKinematic)
            {
                _body.velocity = _portalDeltaRot * prevVel;
                _body.angularVelocity = _portalDeltaRot * prevAngVel;
            }
            _body.WakeUp();
            _portalPhase ^= Wire.FlagPortalPhase;
            _ignoreFloorUntil = Wire.Now() + 0.4;
            _externalSince = -1f;
            LPlugin.Log.LogInfo($"Portal teleport applied: {fromViewer} -> {_body.position - _world.Offset} (target {_portalExitPosViewer}, deltaYaw {_portalDeltaRot.eulerAngles.y:0.0})");
        }

        private void ClearMovementCommands()
        {
            _setPadSeen = "";
            _portalTeleportSeen = null;
            _portalPending = false;
            _portalPhase = 0;
            _portalDeltaRot = Quaternion.identity;
            _ignoreFloorUntil = 0;
            _settings.Set("SetPad", "");
            _settings.Set("PortalTeleport", "");
        }

        private void StartLink(Vector3 padV, float yaw, bool gate)
        {
            if (_linked) Unlink("relink");
            ClearMovementCommands();
            _hasSticks = _actionsEverMoved = _stickSourceLogged = _stickIdleDiagLogged = false;
            _stickSource = "";
            _stickDiagStart = -1f;
            _gate = gate; _groundReady = false; _groundTime = 0;
            _paused = _flightStarted = false;
            _settings.Set("Paused", "0");
            _forceSeen = _settings.Str("ForceLaunch", "0");
            _turtleSeen = _settings.Str("TurtleFlip", "0");
            _hasFloor = false;
            _nextFloorLog = 0;
            _settings.Set("FloorY", "");
            if (Multiplayer()) { Refuse("Liftoff is in an online session: the link only works offline in free flight"); return; }
            var spawns = DroneAccess.FlightSpawns();
            if (spawns.Length == 0 || !_body) { Refuse("start a free flight in Liftoff first"); return; }
            if (_model == null) FindDrone();

            // World first: it copies the level terrain's collider setup, which Hide then switches off.
            _world = new World(spawns[0].gameObject.scene);
            _level = new LevelSwap();
            _level.Hide(_body, spawns);
            DisableZoneCheckers();
            _lastZoneScan = Time.unscaledTime;
            _nextSweep = Time.unscaledTime + 4.0f;
            float padLift = Mathf.Clamp(Mathf.Max(1500f, padV.y + 500f), 1500f, 15000f);
            var effectivePadL = new Vector3(_level.PadL.x, _level.PadL.y + padLift, _level.PadL.z);
            _world.Offset = effectivePadL - padV;
            _padV = padV; _padYaw = yaw;
            _linked = true;
            _spawnPending = true;
            _linkTime = Time.unscaledTime; _hostSeen = Time.unscaledTime;
            _appliedSettings = -1;
            _body.velocity = Vector3.zero; _body.angularVelocity = Vector3.zero;
            LPlugin.Log.LogInfo($"Linked: host pad {padV} = Liftoff {effectivePadL}; hid {_level.Hidden} level components; waiting for the host's ground");
        }

        private void SpawnOnPad()
        {
            _portalPending = false;
            _settings.Set("PortalTeleport", "");
            _hasFloor = false;
            _settings.Set("FloorY", "");
            _spawnPending = false;
            _mountCamera = null;
            _mountExact = false;
            _externalSince = _pitchSince = -1f;
            _launchWait = _gate;
            _flightStarted = !_gate;
            var targetPos = _padV + _world.Offset + Vector3.up * (_gate ? GatedLaunchHeight : 0.05f);
            var targetRot = Quaternion.Euler(0f, _padYaw, 0f);
            _level.PlaceSpawns(targetPos, targetRot);
            var spawns = DroneAccess.FlightSpawns();
            SetHold(false);
            bool ok = spawns.Length > 0 && DroneAccess.Respawn(spawns[0]);
            if (_body)
            {
                float adjustedY = _body.transform.position.y;
                float y = !_gate && Mathf.Abs(adjustedY - targetPos.y) <= 0.5f ? adjustedY : targetPos.y;
                var spawnPos = new Vector3(targetPos.x, y, targetPos.z);
                _body.transform.SetPositionAndRotation(spawnPos, targetRot);
                _body.position = spawnPos;
                _body.rotation = targetRot;
                Physics.SyncTransforms();
                ok = true;
                if (!_body.isKinematic)
                {
                    _body.velocity = Vector3.zero;
                    _body.angularVelocity = Vector3.zero;
                }
            }
            LPlugin.Log.LogInfo(ok ? $"Drone placed on the pad ({(_world.HasTileAt(_padV) ? "ground ready" : "no ground yet!")}, {_world.TileCount} tiles)"
                                   : "Could not place the drone on the pad (drone object not found)");
            _level?.SweepColliders(_body);
        }

        private void Unlink(string why)
        {
            ClearMovementCommands();
            if (!_linked) return;
            _launchWait = _paused = _flightStarted = false;
            _hasSticks = _actionsEverMoved = _stickSourceLogged = _stickIdleDiagLogged = false;
            _stickSource = "";
            _stickDiagStart = -1f;
            SetHold(false);
            RestoreZoneCheckers();
            _gate = false; _groundReady = false;
            _hasFloor = false;
            _settings.Set("FloorY", "");
            _linked = false;
            _spawnPending = false;
            _gogglesOn = false;
            FocusPatch.Force = false;
            _world?.Dispose(); _world = null;
            _level?.Restore();
            _level = null;
            var spawns = DroneAccess.FlightSpawns();
            if (spawns.Length > 0) DroneAccess.Respawn(spawns[0]);
            LPlugin.Log.LogInfo($"Unlinked ({why}); Liftoff level restored");
        }

        private void Refuse(string why)
        {
            LPlugin.Log.LogWarning("Link refused: " + why);
            _lastRefusal = why;
            _refusalTime = Time.unscaledTime;
        }

        private string _lastRefusal;
        private float _refusalTime = -100f;

        private static bool Multiplayer()
        {
            var t = Type.GetType("Photon.Pun.PhotonNetwork, PhotonUnityNetworking");
            var p = t?.GetProperty("InRoom");
            try { return p != null && (bool)p.GetValue(null, null); } catch { return false; }
        }

        // ---------- sending ----------

        private IEnumerator AfterPhysics()
        {
            var wait = new WaitForFixedUpdate();
            while (true)
            {
                yield return wait;     // resumes after this step's physics simulation
                if (_body && _model != null && !_externalCam) SendPose();
            }
        }

        private void SendPose()
        {
            var root = _body.transform;
            var bodyPosition = _externalCam ? root.position : _body.position;
            var bodyRotation = _externalCam ? root.rotation : _body.rotation;
            var offset = _linked ? _world.Offset : Vector3.zero;
            byte flags = 0;
            if (_linked) flags |= Wire.FlagLinked;
            if (_gogglesApplied) flags |= Wire.FlagGoggles;
            if (_linked && !_spawnPending) flags |= Wire.FlagSpawned;

            flags |= Wire.FlagCameraMode;
            flags |= _portalPhase;
            if (_externalCam) flags |= Wire.FlagExternalCamera;

            var w = Wire.Begin(_ms, Wire.Pose, ++_seq, _poseWriter);
            w.Write(_model.Hash); w.Write(flags);
            w.WriteD(bodyPosition - offset);
            w.Write(bodyRotation);
            w.Write(_body.velocity); w.Write(_body.angularVelocity);
            w.Write(_camPos); w.Write(_camRot); w.Write(_camFov); w.Write(_camNear); w.Write(_camMask);

            var props = _model.Props;
            w.Write((byte)props.Length);
            foreach (var p in props) w.Write(p ? p.ActualRPM : 0f);

            // Nodes that moved or switched from the exported state (blur discs, damage, gimbals); prop spin excluded.
            long countPos = _ms.Position;
            w.Write((ushort)0);
            ushort count = 0;
            var nodes = _model.Nodes;
            var bind = _model.Model.Nodes;
            for (int i = 1; i < nodes.Count && count < 1000; i++)
            {
                var t = nodes[i];
                // Destroyed since export (a temporary child, e.g. at a race line): hide it, or the Viewer resets it to shown.
                if (!t) { w.Write((ushort)i); w.Write(bind[i].Pos); w.Write(bind[i].Rot); w.Write((byte)0); count++; continue; }
                var r = _model.NodeRenderers[i];
                bool active = t.gameObject.activeSelf, shown = !r || r.enabled;
                bool moved = !_model.UnderProp[i] && ((t.localPosition - bind[i].Pos).sqrMagnitude > 1e-8f || Quaternion.Angle(t.localRotation, bind[i].Rot) > 0.05f);
                if (!moved && active == bind[i].Active && shown == _model.BindShown[i]) continue;
                w.Write((ushort)i);
                w.Write(_model.UnderProp[i] ? bind[i].Pos : t.localPosition);
                w.Write(_model.UnderProp[i] ? bind[i].Rot : t.localRotation);
                w.Write((byte)((active ? 1 : 0) | (shown ? 2 : 0)));
                count++;
            }
            w.Flush();
            long end = _ms.Position;
            _ms.Position = countPos; w.Write(count); w.Flush(); _ms.Position = end;
            if (_hasSticks)
            {
                w.Write((byte)1);
                w.Write(_stickThrottle); w.Write(_stickYaw); w.Write(_stickPitch); w.Write(_stickRoll);
                w.Flush();
            }
            _ep.Send(_ms);
        }

        private void SendModel()
        {
            var w = Wire.Begin(_ms, Wire.Model, ++_seq);
            w.Write(_model.Hash); w.Write(_model.Dir); w.Write(_model.Nodes.Count);
            w.Flush(); _ep.Send(_ms);
        }

        private void SendStatus()
        {
            byte state = _linked ? Wire.StateLinked : _body ? Wire.StateFlight : Wire.StateMenu;
            string text;
            bool showPauseSuffix = _paused;
            if (Time.unscaledTime - _refusalTime < 5f) text = "link refused: " + _lastRefusal;
            else if (!_body) text = DroneAccess.InMenu() ? "in the menus: start a free flight" : "no drone found";
            else if (!_linked) text = $"free flight with {_body.name} ({_body.mass:0.###} kg), not linked";
            else if (_gate && _held)
            {
                showPauseSuffix = false;
                text = (_paused ? "paused" : _flightStarted ? "held"
                        : GroundOk() ? (_launchWait ? $"launch hold: raise the throttle to launch (motors {MeanRpm():0} rpm)" : "held")
                        : _groundReady ? $"data hold: no ground message from the host for {Wire.Now() - _groundTime:0.0} s"
                        : "data hold: the host reports no ground under the drone yet") +
                       $": tiles {_world.TileCount}, objects {_world.ObjectCount}, meshes {_world.MeshCount}";
            }
            else text = $"{(_spawnPending ? "waiting for the host's ground" : "flying")}: tiles {_world.TileCount}, objects {_world.ObjectCount}, " +
                        $"meshes {_world.MeshCount}, goggles {(_gogglesApplied ? "on" : "off")}, {1f / Time.smoothDeltaTime:0} fps";
            if (showPauseSuffix) text += " (paused)";
            text += $" [v{LPlugin.Version}]";
            var w = Wire.Begin(_ms, Wire.Status, ++_seq);
            w.Write(state); w.Write(text);
            w.Flush(); _ep.Send(_ms);
        }

        private void SendNeedMesh()
        {
            var missing = _world.MissingMeshes;
            int n = Mathf.Min(missing.Count, 2000);
            if (n == 0) return;
            var w = Wire.Begin(_ms, Wire.NeedMesh, ++_seq);
            w.Write(n);
            int k = 0;
            foreach (var key in missing) { if (k++ >= n) break; w.Write(key); }
            w.Flush(); _ep.Send(_ms);
        }

        // ---------- receiving ----------

        private void ReadSettings(BinaryReader r, double sent)
        {
            string pad = _settings.Str("SetPad", "");
            string portal = _settings.Str("PortalTeleport", "");
            string floor = _settings.Str("FloorY", "");
            _settings.Read(r);
            if (sent < _movementSent)
            {
                // A delayed entrance sample can arrive after the floor grace period.
                _settings.Set("FloorY", floor);
                _settings.Set("SetPad", pad);
                _settings.Set("PortalTeleport", portal);
            }
            else if (_settings.Str("PortalTeleport", "") != portal || _settings.Str("SetPad", "") != pad)
                _movementSent = sent;
        }

        private void Receive()
        {
            for (int budget = 0; budget < 4000 && _ep.TryReceive(out var data); budget++)
            {
                if (!Wire.Open(data, data.Length, out var r, out byte type, out _, out double time)) continue;
                if (double.IsNaN(time) || double.IsInfinity(time)) continue;
                if (type == Wire.Reset && _linked)
                {
                    if (time < _movementSent) continue;
                    _movementSent = time;
                }
                _hostSeen = Time.unscaledTime;
                try
                {
                    switch (type)
                    {
                        case Wire.Link:
                        {
                            var pad = r.ReadD3();
                            float yaw = r.ReadSingle();
                            // Optional trailing ground-gate byte; an older host sends none.
                            bool gate = r.BaseStream.Position < r.BaseStream.Length && r.ReadByte() != 0;
                            _movementSent = time;
                            StartLink(pad, yaw, gate);
                            break;
                        }
                        case Wire.Ground: if (_linked) { _groundReady = r.ReadByte() != 0; _groundTime = Wire.Now(); } break;
                        case Wire.Unlink: Unlink("host asked"); break;
                        case Wire.Reset: if (_linked) SpawnOnPad(); break;
                        // Local receive time: the host's clock isn't comparable with Liftoff's.
                        case Wire.Goggles: _gogglesOn = r.ReadByte() != 0; _gogglesTime = Wire.Now(); break;
                        case Wire.Settings: ReadSettings(r, time); break;
                        case Wire.Tile: if (_linked) _world.SetTile(r); break;
                        case Wire.Objects: if (_linked) _world.SetObjects(r); break;
                        case Wire.MeshBlob: if (_linked) _world.SetMeshBlob(r); break;
                    }
                }
                catch (Exception e) { LPlugin.Log.LogWarning($"Bad packet {type}: {e.Message}"); }
            }
        }
    }
}
