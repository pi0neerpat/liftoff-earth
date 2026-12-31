using System;
using System.Collections.Generic;
using UnityEngine;

namespace LiftoffPassthru
{
    public enum RaceMode { Off, Builder, Racing }

    public struct RaceSummary
    {
        public string Id;
        public string Name;
        public int GateCount;
        public bool IsLap;
        public long LastEditedTicks;
    }

    [DefaultExecutionOrder(50)]
    public sealed class RaceController : MonoBehaviour
    {
        public static RaceController Instance { get; private set; }

        public RaceMode Mode { get; private set; }
        public int SelectedIndex { get; private set; } = -1;
        public event Action<int, int, float, float> LocalRaceProgressChanged;
        public int CurrentLap { get; private set; }
        public int NextGateIndex { get; private set; } = -1;
        public float LapElapsed { get; private set; }
        public float LastLapSeconds { get; private set; }
        public float TotalRaceSeconds { get; private set; }
        public int TestStartGateIndex { get; private set; } = -1;
        public bool IsTestFlight { get; private set; }
        public bool ShowFlightTrack
        {
            get => ViewerKey.Config.showRaceFlightTrack;
            set
            {
                if (ShowFlightTrack == value) return;
                ViewerKey.Config.showRaceFlightTrack = value;
                ViewerKey.SaveConfig();
                RebuildTrackVisual();
            }
        }
        public bool RaceStarted { get; private set; }
        public bool RaceFinished { get; private set; }
        public int StartGateIndex => FindRole(true);
        public int FinishGateIndex => FindRole(false);
        public bool IsPointToPoint => GateCount < 2 ? !ActiveRaceIsLap : StartGateIndex != FinishGateIndex;
        public string TransientNotice => Time.unscaledTime < _noticeUntil ? _notice : null;
        public bool IsBuilderActive => Mode == RaceMode.Builder;
        public bool IsRacing => Mode == RaceMode.Racing;
        public bool HasCourseForCurrentPlace => GateCount >= 2 ||
            (_racePlace?.races.Exists(race => race.gates.Count >= 2) ?? false);
        public int GateCount => _course?.gates.Count ?? 0;
        public float BestLapSeconds => Mathf.Max(_course?.bestLapSeconds ?? 0f, 0f);

        public string ActiveRaceId => _course?.id;
        internal string ActiveRaceName => _course?.name ?? "";
        internal bool ActiveRaceIsLap => _course?.isLap ?? true;
        internal bool IsManagerOpen { get; private set; }
        internal int Revision { get; private set; }
        internal string PlaceName { get; private set; } = "";
        internal IReadOnlyList<RaceCourseData> Races =>
            (IReadOnlyList<RaceCourseData>)_racePlace?.races ?? Array.Empty<RaceCourseData>();

        internal Camera RaceCamera => _camera;
        internal float FlySpeed { get; private set; } = 32f;
        internal RaceGateData GateAt(int index) => _course.gates[index];
        private int FindRole(bool start)
        {
            for (int i = 0; i < GateCount; i++)
                if (start ? GateAt(i).isStart : GateAt(i).isFinish) return i;
            return GateCount > 0 ? 0 : -1;
        }

        private enum GateColor { Finish, Active, Upcoming, Passed, Start, Selected, Portal }
        private const float PlacementDistance = 20f;
        private static readonly Vector3 DefaultGateScale = new Vector3(8f, 6f, 1f);
        private const float CrossingMargin = 0.6f;
        internal const float MinRaceStartLeadIn = 6f;
        internal const float MinRaceStartLeadInClamped = 14f;
        internal const float MaxRaceStartLeadInClamped = 28f;
        internal const float RaceStartWallMargin = 2.5f;
        internal const float RaceStartGroundClearance = 0.25f;
        internal const float RaceStartHeadroom = 3f;
        internal const float GatedSpawnLift = 1.5f;
        internal const float UngatedSpawnLift = 0.05f;
        private static readonly float[] StartSearchYawOffsets = { 0f, -20f, 20f, -40f, 40f };

        internal delegate bool GroundHeightProbe(float x, float z, out float groundY);
        internal delegate bool ObstacleRayProbe(Vector3 origin, Vector3 direction, float maxDistance, out float hitDistance);

        internal readonly struct BuilderPlaceKey
        {
            internal readonly double Lat, Lon, OriginHeight;
            internal readonly bool IsMoon;

            internal BuilderPlaceKey(double lat, double lon, bool isMoon, double originHeight)
            {
                Lat = lat;
                Lon = lon;
                IsMoon = isMoon;
                OriginHeight = originHeight;
            }

            internal bool Matches(BuilderPlaceKey other) =>
                IsMoon == other.IsMoon &&
                Math.Abs(Lat - other.Lat) <= 1e-6 &&
                Math.Abs(Lon - other.Lon) <= 1e-6 &&
                Math.Abs(OriginHeight - other.OriginHeight) <= 0.1;
        }

        private RacePlaceFile _racePlace;
        private RaceCourseData _course, _pendingBest;
        private bool _courseIsTransient;
        private string _savedActiveRaceIdBeforeTransient;
        private Vector3 _anchorOffset;
        private double _placeLat, _placeLon;
        private bool _placeIsMoon;
        private string _queuedRaceId;
        private BuilderPlaceKey? _queuedAnchor;
        private float _queueReadyAt;
        private bool _waitingForArrival, _awaitingArrivalLink;
        private Camera _camera;
        private Vector3 _savedCameraPosition, _builderPosition, _lastBuilderPosition;
        private Quaternion _savedCameraRotation;
        private float _savedFov, _savedNear, _builderYaw, _builderPitch, _lastBuilderYaw, _lastBuilderPitch;
        private bool _hasSavedBuilderPose;
        private BuilderPlaceKey _activeBuilderPlaceKey, _lastBuilderPlaceKey;
        private Vector3 _raceStartPadPosition;
        private float _raceStartPadYaw, _raceStartSpawnLift;
        private bool _hasRaceStartPose;
        private bool _quickEditReturn, _draggingStartMarker;
        private (bool advanceRace, float afterCrossing)? _pendingPortal;
        private int _lastPortal = -1;
        private float _portalCooldownUntil;
        private byte _previousPoseFlags;
        private GameObject _trackObject, _startMarker;
        private Mesh _trackMesh, _startMarkerMesh, _portalMesh;
        private Material _trackMaterial;
        private readonly List<MeshRenderer> _portalApertures = new List<MeshRenderer>();
        private readonly Camera[] _portalCameras = new Camera[2];
        private readonly RenderTexture[] _portalViews = new RenderTexture[2];
        private bool _restoreGoggles, _hasPreviousPose, _saveBestQueued;
        private double _previousPoseTime;
        private Vector3 _previousPose;
        private int _startGate, _finishGate;
        private RaceGateData _draggingGate;
        private float _dragDistance, _targetDragDistance;
        private Vector3 _grabOffset, _dragStartPosition;
        private MeshRenderer _ghost;
        private Material _ghostMaterial;
        private string _notice;
        private float _noticeUntil;
        private Mesh _gateMesh;
        private Mesh _flightGateMesh;
        private Material[] _gateMaterials;
        private readonly List<GameObject> _gateVisuals = new List<GameObject>();
        private readonly List<MeshRenderer> _gateRenderers = new List<MeshRenderer>();

        private void Awake()
        {
            if (Instance && Instance != this) { Destroy(this); return; }
            Instance = this;
            if (!GetComponent<RaceHud>()) gameObject.AddComponent<RaceHud>();
            AssertGateCrossing();
            AssertRaceProgression();
            AssertRaceStartPose();
            AssertRaceLibrary();
            AssertPortalAndTrack();
        }

        private void OnDestroy()
        {
            if (Instance != this) return;
            ExitBuilder();
            StopRace();
            FlushBest();
            DestroyVisuals();
            if (_gateMesh) Destroy(_gateMesh);
            if (_flightGateMesh) Destroy(_flightGateMesh);
            if (_ghostMaterial) Destroy(_ghostMaterial);
            if (_gateMaterials != null)
                foreach (var material in _gateMaterials) Destroy(material);
            Instance = null;
        }

        public void NotifyPlaceChanged(double lat, double lon, string placeName)
        {
            var place = PlaceController.Instance;
            bool moon = WorldTiles.Instance && WorldTiles.Instance.IsMoon;
            if (moon && place)
            {
                lat = place.CurrentLat;
                lon = place.CurrentLon;
                placeName = place.CurrentLabel;
            }
            var nextPlaceKey = CurrentBuilderPlaceKey(lat, lon);
            ExitBuilder();
            StopRace();
            FlushBest();
            if (_hasSavedBuilderPose && !_lastBuilderPlaceKey.Matches(nextPlaceKey))
                ResetSavedBuilderPose();
            _hasRaceStartPose = false;
            _pendingBest = null;
            ClearTestStart();
            _placeLat = lat;
            _placeLon = lon;
            _placeIsMoon = moon;
            PlaceName = string.IsNullOrWhiteSpace(placeName) ? (moon ? "Moon" : "Current Place") : placeName;
            // The UI tour saves races in memory and revisits the same place through Home.
            bool reuse = UiTourRunner.SuppressDiskWrites && _racePlace != null && _racePlace.isMoon == moon &&
                PlaceOffset(_racePlace.lat, _racePlace.lon, lat, lon, moon) == Vector3.zero;
            Vector3 previousOffset = reuse ? _anchorOffset : Vector3.zero;
            if (!reuse)
                _racePlace = FindArrivalLibrary(lat, lon, moon) ??
                    new RacePlaceFile { lat = lat, lon = lon, isMoon = moon };
            _anchorOffset = PlaceOffset(_racePlace.lat, _racePlace.lon, lat, lon, moon);
            Vector3 offsetChange = _anchorOffset - previousOffset;
            if (offsetChange != Vector3.zero)
                foreach (var race in _racePlace.races)
                    foreach (var gate in race.gates) gate.position += offsetChange;
            _course = FindRace(_racePlace.activeRaceId);
            _courseIsTransient = false;
            _savedActiveRaceIdBeforeTransient = null;
            SelectedIndex = -1;
            Revision++;
            _noticeUntil = 0f;
            _awaitingArrivalLink = false;
            _waitingForArrival = _queuedRaceId != null;
            _queueReadyAt = Time.unscaledTime + 12f;
        }

        private RacePlaceFile FindArrivalLibrary(double lat, double lon, bool isMoon)
        {
            if (_queuedAnchor is BuilderPlaceKey anchor && anchor.IsMoon == isMoon &&
                PlaceOffset(anchor.Lat, anchor.Lon, lat, lon, isMoon).sqrMagnitude <= 2000f * 2000f)
            {
                var anchored = RaceCourseStore.LoadPlace(anchor.Lat, anchor.Lon, isMoon);
                if (anchored?.races.Exists(race => race.id == _queuedRaceId) == true) return anchored;
            }
            var library = RaceCourseStore.LoadPlace(lat, lon, isMoon);
            if (library != null || isMoon) return library;
            var place = PlaceController.Instance;
            if (!place) return null;
            float nearest = 1000f * 1000f;
            for (int i = 0; i < place.RecentCount; i++)
            {
                double anchorLat = place.RecentLat(i), anchorLon = place.RecentLon(i);
                float distance = PlaceOffset(anchorLat, anchorLon, lat, lon, false).sqrMagnitude;
                if (distance <= 0f || distance > nearest) continue;
                var candidate = RaceCourseStore.LoadPlace(anchorLat, anchorLon);
                if (candidate == null || candidate.races.Count == 0) continue;
                if (_queuedRaceId != null && !candidate.races.Exists(race => race.id == _queuedRaceId)) continue;
                nearest = distance;
                library = candidate;
            }
            return library;
        }

        private static Vector3 PlaceOffset(double anchorLat, double anchorLon, double lat, double lon, bool moon)
        {
            double dLat = anchorLat - lat;
            double dLon = (anchorLon - lon + 540.0) % 360.0 - 180.0;
            if (Math.Abs(dLat) <= 1e-6 && Math.Abs(dLon) <= 1e-6) return Vector3.zero;
            double radians = Math.PI / 180.0;
            double metersPerDegree = (moon ? 1737400.0 : 6378137.0) * radians;
            return new Vector3((float)(dLon * metersPerDegree * Math.Cos(lat * radians)), 0f,
                (float)(dLat * metersPerDegree));
        }

        private BuilderPlaceKey CurrentBuilderPlaceKey(double fallbackLat, double fallbackLon)
        {
            var place = PlaceController.Instance;
            var wt = WorldTiles.Instance;
            double lat = place ? place.CurrentLat : fallbackLat;
            double lon = place ? place.CurrentLon : fallbackLon;
            bool isMoon = wt && wt.IsMoon;
            double originHeight = wt && wt.Georeference ? wt.Georeference.height : 0.0;
            return new BuilderPlaceKey(lat, lon, isMoon, originHeight);
        }

        private void SaveBuilderPose(BuilderPlaceKey placeKey, Vector3 position, float yaw, float pitch)
        {
            _hasSavedBuilderPose = true;
            _lastBuilderPlaceKey = placeKey;
            _lastBuilderPosition = position;
            _lastBuilderYaw = yaw;
            _lastBuilderPitch = pitch;
        }

        private void ResetSavedBuilderPose()
        {
            _hasSavedBuilderPose = false;
            _lastBuilderPosition = default;
            _lastBuilderYaw = _lastBuilderPitch = 0f;
            _lastBuilderPlaceKey = default;
        }

        private void EnsureCourse()
        {
            if (_racePlace != null) return;
            var place = PlaceController.Instance;
            if (place) NotifyPlaceChanged(place.CurrentLat, place.CurrentLon, place.CurrentLabel);
        }

        public void EnterBuilder(bool openManager = true)
        {
            if (_courseIsTransient) { ShowTransientCourseNotice(); return; }
            if (IsBuilderActive || KeyPrompt.Active) return;
            if (HomeMenu.ReturnToAnchorForRace(RaceMode.Builder)) return;
            EnsureCourse();
            if (_racePlace == null) return;
            var camera = Camera.main;
            if (!camera) return;
            StopRace();
            _camera = camera;
            _savedCameraPosition = camera.transform.position;
            _savedCameraRotation = camera.transform.rotation;
            _savedFov = camera.fieldOfView;
            _savedNear = camera.nearClipPlane;
            var placeKey = CurrentBuilderPlaceKey(_placeLat, _placeLon);
            _activeBuilderPlaceKey = placeKey;
            bool restoredPose = _hasSavedBuilderPose && _lastBuilderPlaceKey.Matches(placeKey);
            if (restoredPose)
            {
                _builderPosition = _lastBuilderPosition;
                _builderYaw = _lastBuilderYaw;
                _builderPitch = _lastBuilderPitch;
            }
            else
            {
                _builderPosition = _savedCameraPosition;
                _builderYaw = _savedCameraRotation.eulerAngles.y;
                _builderPitch = Mathf.Clamp(Mathf.DeltaAngle(0f, _savedCameraRotation.eulerAngles.x), -85f, 85f);
            }
            var flightCamera = FlightCamera.Instance;
            bool fromPause = HomeMenu.ConsumeResumeGoggles();
            _restoreGoggles = flightCamera && (flightCamera.GogglesOn || FlightCamera.AutoGogglesPending);
            _restoreGoggles |= fromPause;
            FlightCamera.AutoGogglesPending = false;
            flightCamera?.GogglesOff();
            Mode = RaceMode.Builder;
            if (Link.Instance && Link.Instance.LinkRequested)
                Link.Instance.SendSettings(("Paused", "1"));
            IsManagerOpen = openManager || _course == null;
            Revision++;
            SetBuilderCamera();
            if (restoredPose) WorldTiles.Instance?.SnapGroundCameraTo(_builderPosition);
            if (!IsManagerOpen)
            {
                if (!restoredPose) WorldTiles.Instance?.SnapGroundCameraTo(_builderPosition);
                RebuildVisuals();
            }
        }

        public void ExitBuilder(bool keepDronePaused = false)
        {
            if (!IsBuilderActive) return;
            RaceHud.CancelRename();
            EndDrag();
            SaveBuilderPose(_activeBuilderPlaceKey, _builderPosition, _builderYaw, _builderPitch);
            Mode = RaceMode.Off;
            IsManagerOpen = false;
            if (_camera)
            {
                _camera.transform.SetPositionAndRotation(_savedCameraPosition, _savedCameraRotation);
                _camera.fieldOfView = _savedFov;
                _camera.nearClipPlane = _savedNear;
            }
            if (_restoreGoggles && !HomeMenu.Open && !HomeMenu.Paused)
            {
                var flightCamera = FlightCamera.Instance;
                if (flightCamera && !flightCamera.SetGoggles(true))
                    FlightCamera.RequestAutoGoggles();
            }
            if (!keepDronePaused && !HomeMenu.Paused && Link.Instance && Link.Instance.LinkRequested)
                Link.Instance.SendSettings(("Paused", "0"));
            _camera = null;
            DestroyVisuals();
        }

        public void ExitBuilderToPause()
        {
            ExitBuilder(keepDronePaused: true);
            HomeMenu.SetPaused(true);
        }

        public void ToggleBuilder()
        {
            if (IsRacing) EditCurrentRace();
            else if (IsBuilderActive && !IsManagerOpen && _quickEditReturn && GateCount >= 2)
            {
                if (IsTestFlight && TestStartGateIndex >= 0) StartTestFlightFromGate(TestStartGateIndex);
                else StartRace();
            }
            else if (IsBuilderActive)
            {
                _quickEditReturn = false;
                ExitBuilder();
            }
            else EnterBuilder(openManager: true);
        }

        public RaceSummary[] GetRacesForPlace(double lat, double lon, bool isMoon = false)
            => GetRacesForPlace(lat, lon, isMoon, false, out _);

        internal RaceSummary[] GetRacesForPlace(double lat, double lon, bool isMoon,
            out (double Lat, double Lon)[][] previewPoints)
            => GetRacesForPlace(lat, lon, isMoon, true, out previewPoints);

        private RaceSummary[] GetRacesForPlace(double lat, double lon, bool isMoon, bool includePreview,
            out (double Lat, double Lon)[][] previewPoints)
        {
            previewPoints = null;
            var library = _racePlace != null && _placeIsMoon == isMoon &&
                (PlaceOffset(_placeLat, _placeLon, lat, lon, isMoon) == Vector3.zero ||
                 PlaceOffset(_racePlace.lat, _racePlace.lon, lat, lon, isMoon) == Vector3.zero)
                ? _racePlace : RaceCourseStore.LoadPlace(lat, lon, isMoon);
            if (library == null || library.races.Count == 0) return Array.Empty<RaceSummary>();
            var summaries = new RaceSummary[library.races.Count];
            if (includePreview) previewPoints = new (double Lat, double Lon)[summaries.Length][];
            Vector3 offset = library == _racePlace ? _anchorOffset : Vector3.zero;
            for (int i = 0; i < summaries.Length; i++)
            {
                var race = library.races[i];
                summaries[i] = new RaceSummary
                {
                    Id = race.id, Name = race.name, GateCount = race.gates.Count,
                    IsLap = race.isLap, LastEditedTicks = race.lastEditedTicks
                };
                if (includePreview)
                    previewPoints[i] = MapPicker.PreviewRacePoints(library.lat, library.lon, race.gates, offset);
            }
            return summaries;
        }

        private RaceCourseData FindRace(string raceId) => string.IsNullOrEmpty(raceId) ? null :
            _racePlace?.races.Find(race => race.id == raceId);

        public bool SelectRace(string raceId)
        {
            var race = FindRace(raceId);
            if (race == null) return false;
            if (_course == race) return true;
            RaceHud.CancelRename();
            EndDrag();
            FlushBest();
            if (IsRacing && race.gates.Count < 2) StopRace();
            ClearTestStart();
            _course = race;
            _courseIsTransient = false;
            _savedActiveRaceIdBeforeTransient = null;
            _racePlace.activeRaceId = raceId;
            SelectedIndex = GateCount > 0 ? 0 : -1;
            Revision++;
            if (IsRacing) RestartRace();
            if (IsRacing || (IsBuilderActive && !IsManagerOpen)) RebuildVisuals();
            if (!SaveLibrary()) Notice("Could not save race selection");
            return true;
        }

        public bool StartRaceById(string raceId)
        {
            var race = FindRace(raceId);
            if (KeyPrompt.Active || race == null || race.gates.Count < 2) return false;
            if (IsRacing && race != _course) StopRace();
            if (!SelectRace(raceId)) return false;
            StartRace();
            return IsRacing;
        }

        public void QueueStartRaceOnArrival(string raceId)
        {
            _queuedRaceId = string.IsNullOrEmpty(raceId) ? null : raceId;
            _queuedAnchor = null;
            _waitingForArrival = false;
            _awaitingArrivalLink = false;
        }

        public void QueueStartRaceOnArrival(string raceId, double anchorLat, double anchorLon, bool isMoon = false)
        {
            QueueStartRaceOnArrival(raceId);
            if (_queuedRaceId != null) _queuedAnchor = new BuilderPlaceKey(anchorLat, anchorLon, isMoon, 0.0);
        }

        private void UpdateQueuedRace()
        {
            if (HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active) return;
            if (_awaitingArrivalLink)
            {
                var link = Link.Instance;
                if (IsRacing && link && link.LinkRequested)
                {
                    Vector3 padDelta = link.PadV - _raceStartPadPosition;
                    // PlaceController can raise the same pad after refined terrain arrives.
                    padDelta.y = 0f;
                    if (padDelta.sqrMagnitude > 0.01f ||
                        Mathf.Abs(Mathf.DeltaAngle(link.PadYaw, _raceStartPadYaw)) > 0.5f)
                        RestartRace();
                }
            }
            if (!_waitingForArrival) return;
            var race = FindRace(_queuedRaceId);
            if (race != null && race.gates.Count >= 2)
            {
                var start = race.gates.Find(gate => gate.isStart) ?? race.gates[0];
                var tiles = WorldTiles.Instance;
                if (!UiTourRunner.Active && Time.unscaledTime < _queueReadyAt &&
                    !(tiles && (WorldTiles.GroundAt(0f, 0f, out _) ||
                        WorldTiles.GroundAt(start.position.x, start.position.z, out _)))) return;
                _awaitingArrivalLink = StartRaceById(_queuedRaceId);
            }
            else Notice("Race is unavailable at this place");
            _queuedRaceId = null;
            _queuedAnchor = null;
            _waitingForArrival = false;
        }

        internal void OpenRaceManager()
        {
            if (!IsBuilderActive) return;
            EndDrag();
            IsManagerOpen = true;
            DestroyVisuals();
        }

        internal void OpenRaceEditor(string raceId)
        {
            if (!IsBuilderActive || !SelectRace(raceId)) return;
            IsManagerOpen = false;
            if (SelectedIndex < 0 && GateCount > 0) SelectGate(0);
            RebuildVisuals();
        }

        internal void CreateRace()
        {
            if (!IsBuilderActive) return;
            int number = 1;
            string name;
            do { name = "Race " + number++; }
            while (_racePlace.races.Exists(race => race.name == name));
            var race = NewRace(name);
            _racePlace.races.Add(race);
            ClearTestStart();
            _course = race;
            _courseIsTransient = false;
            _savedActiveRaceIdBeforeTransient = null;
            _racePlace.activeRaceId = race.id;
            SelectedIndex = -1;
            SaveEdit(race, false);
            OpenRaceEditor(race.id);
        }

        private RaceCourseData NewRace(string name) => new RaceCourseData
        {
            id = Guid.NewGuid().ToString("N"), name = name, hasExplicitMode = true,
            lat = _racePlace.lat, lon = _racePlace.lon, isMoon = _racePlace.isMoon
        };

        internal bool RenameRace(string raceId, string name)
        {
            if (_courseIsTransient && raceId == ActiveRaceId) { ShowTransientCourseNotice(); return false; }
            var race = FindRace(raceId);
            if (race == null || string.IsNullOrWhiteSpace(name)) return false;
            if (SetRaceName(race, name)) SaveEdit(race, false);
            return true;
        }

        private static bool SetRaceName(RaceCourseData race, string name)
        {
            name = name.Trim();
            if (name.Length == 0 || name == race.name) return false;
            race.name = name;
            return true;
        }

        internal void DuplicateRace(string raceId)
        {
            var source = FindRace(raceId);
            if (source == null) return;
            var copy = CopyRace(source);
            _racePlace.races.Add(copy);
            SaveEdit(copy, false);
        }

        private RaceCourseData CopyRace(RaceCourseData source)
        {
            var copy = NewRace(source.name + " Copy");
            copy.isLap = source.isLap;
            copy.bestLapSeconds = source.bestLapSeconds;
            foreach (var gate in source.gates)
                copy.gates.Add(new RaceGateData
                {
                    position = gate.position, yaw = gate.yaw, pitch = gate.pitch,
                    width = gate.width, height = gate.height,
                    isStart = gate.isStart, isFinish = gate.isFinish, isStartFinish = gate.isStartFinish,
                    isPortal = gate.isPortal
                });
            return copy;
        }

        internal void ClearRace(string raceId)
        {
            var race = FindRace(raceId);
            if (race == null) return;
            if (race == _course)
            {
                if (IsRacing) StopRace();
                EndDrag();
                ClearTestStart();
                SelectedIndex = -1;
            }
            race.gates.Clear();
            SaveEdit(race, true);
            if (race == _course && IsBuilderActive && !IsManagerOpen) RebuildVisuals();
        }

        internal void DeleteRace(string raceId)
        {
            var race = FindRace(raceId);
            if (race == null) return;
            if (race == _course)
            {
                if (IsRacing) StopRace();
                EndDrag();
                ClearTestStart();
                if (IsBuilderActive) OpenRaceManager();
                SelectedIndex = -1;
            }
            if (_pendingBest == race) _pendingBest = null;
            _racePlace.races.Remove(race);
            if (race == _course)
            {
                _course = _racePlace.races.Count > 0 ? _racePlace.races[0] : null;
                _racePlace.activeRaceId = ActiveRaceId;
            }
            Revision++;
            if (!SaveLibrary()) Notice("Could not save race deletion");
        }

        public bool SetRaceLapMode(string raceId, bool isLap)
        {
            if (_courseIsTransient && raceId == ActiveRaceId) { ShowTransientCourseNotice(); return false; }
            var race = FindRace(raceId);
            if (race == null) return false;
            if (race.isLap == isLap) return true;
            RaceCourseStore.SetRaceLapMode(race, isLap);
            SaveEdit(race, true);
            if (race == _course)
            {
                if (IsRacing) RestartRace();
                else RefreshMaterials();
            }
            return true;
        }

        private void SaveEdit(RaceCourseData race, bool resetBest)
        {
            if (resetBest)
            {
                race.bestLapSeconds = 0f;
                if (_pendingBest == race) _pendingBest = null;
            }
            RaceCourseStore.Touch(race);
            RaceCourseStore.Sort(_racePlace);
            Revision++;
            if (!SaveLibrary()) Notice("Could not save race changes");
        }

        private bool SaveLibrary()
        {
            if (_racePlace == null) return false;
            if (_anchorOffset == Vector3.zero) return RaceCourseStore.SavePlace(_racePlace);
            var unshifted = JsonUtility.FromJson<RacePlaceFile>(JsonUtility.ToJson(_racePlace));
            foreach (var race in unshifted.races)
                foreach (var gate in race.gates) gate.position -= _anchorOffset;
            return RaceCourseStore.SavePlace(unshifted);
        }

        private static RaceCourseData CopyMultiplayerCourse(RaceCourseData source)
        {
            var copy = JsonUtility.FromJson<RaceCourseData>(JsonUtility.ToJson(source));
            copy.bestLapSeconds = 0f;
            RaceCourseStore.NormalizeRoles(copy.gates);
            RaceCourseStore.NormalizeMode(copy);
            return copy;
        }

        public RaceCourseData ExportActiveCourseSnapshot()
        {
            EnsureCourse();
            var source = GateCount >= 2 ? _course : _racePlace?.races.Find(race => race.gates.Count >= 2);
            return source == null ? null : CopyMultiplayerCourse(source);
        }

        public bool LoadTransientOrSavedCourse(RaceCourseData course, double sourceOriginHeight, bool saveToDisk)
        {
            if (double.IsNaN(sourceOriginHeight) || double.IsInfinity(sourceOriginHeight) || Math.Abs(sourceOriginHeight) > 100000.0) return false;
            if (course?.gates == null || course.gates.Count < 2) return false;
            EnsureCourse();
            if (_racePlace == null)
                _racePlace = new RacePlaceFile { lat = _placeLat, lon = _placeLon, isMoon = _placeIsMoon };
            var copy = CopyMultiplayerCourse(course);
            var world = WorldTiles.Instance;
            double localHeight = world && world.Georeference ? world.Georeference.height : 0.0;
            foreach (var gate in copy.gates) gate.position.y += (float)(sourceOriginHeight - localHeight);
            copy.lat = _racePlace.lat;
            copy.lon = _racePlace.lon;
            copy.isMoon = _racePlace.isMoon;
            if (string.IsNullOrWhiteSpace(copy.name)) copy.name = "Synced Race";
            if (saveToDisk)
            {
                copy.id = Guid.NewGuid().ToString("N");
                _racePlace.races.Add(copy);
                RaceCourseStore.Touch(copy);
                RaceCourseStore.Sort(_racePlace);
                Revision++;
                return SaveLibrary();
            }

            ExitBuilder();
            StopRace();
            ClearTestStart();
            if (!_courseIsTransient) _savedActiveRaceIdBeforeTransient = _racePlace?.activeRaceId;
            copy.id = "mp_transient_" + Guid.NewGuid().ToString("N");
            _courseIsTransient = true;
            _course = copy;
            SelectedIndex = copy.gates.Count > 0 ? 0 : -1;
            Revision++;
            return true;
        }

        public void ClearTransientMultiplayerCourse()
        {
            if (!_courseIsTransient) return;
            _courseIsTransient = false;
            ExitBuilder();
            StopRace();
            ClearTestStart();
            _course = FindRace(_savedActiveRaceIdBeforeTransient) ??
                (_racePlace.races.Count > 0 ? _racePlace.races[0] : null);
            _racePlace.activeRaceId = _course?.id;
            _savedActiveRaceIdBeforeTransient = null;
            SelectedIndex = -1;
            Revision++;
        }

        public void PrepareMultiplayerGridStart(float lateralOffsetMeters)
        {
            if (KeyPrompt.Active) return;
            EnsureCourse();
            if (GateCount < 2 && !IsBuilderActive)
            {
                var runnable = _racePlace?.races.Find(race => race.gates.Count >= 2);
                if (runnable != null) SelectRace(runnable.id);
            }
            if (GateCount < 2) return;
            if (HomeMenu.Paused) HomeMenu.ClearPause();
            IsTestFlight = _quickEditReturn = false;
            PrepareRace(StartGateIndex);
            PositionDroneAtRaceStart(lateralOffsetMeters);
            RestartRace(false);
            RebuildVisuals();
        }

        public void StartRace()
        {
            if (KeyPrompt.Active) return;
            if (HomeMenu.ReturnToAnchorForRace(RaceMode.Racing)) return;
            if (IsRacing && !IsTestFlight) { RestartRace(); return; }
            EnsureCourse();
            if (GateCount < 2 && !IsBuilderActive)
            {
                var runnable = _racePlace?.races.Find(race => race.gates.Count >= 2);
                if (runnable != null) SelectRace(runnable.id);
            }
            if (GateCount < 2) { Notice("Place at least two gates"); return; }
            IsTestFlight = _quickEditReturn = false;
            PrepareRace(StartGateIndex);
            PositionDroneAtRaceStart();
            RestartRace(false);
            RebuildVisuals();
        }

        public void EditCurrentRace()
        {
            if (_courseIsTransient) { ShowTransientCourseNotice(); return; }
            if (_course == null) return;
            _quickEditReturn = true;
            EnterBuilder(openManager: false);
        }

        public void SetTestStartGate(int index)
        {
            int next = index >= 0 && index < GateCount ? index : -1;
            if (TestStartGateIndex != next) Revision++;
            TestStartGateIndex = next;
            UpdateStartMarker();
        }

        private void ClearTestStart()
        {
            TestStartGateIndex = -1;
            IsTestFlight = _quickEditReturn = false;
        }

        public void StartTestFlightFromGate(int gateIndex)
        {
            if (GateCount < 2 || KeyPrompt.Active) return;
            TestStartGateIndex = Mathf.Clamp(gateIndex, 0, GateCount - 1);
            IsTestFlight = _quickEditReturn = true;
            PrepareRace(TestStartGateIndex);
            PositionDroneAtRaceStart();
            RestartRace(false);
            RebuildVisuals();
        }

        public void StartTestFlightLastGates(int count)
        {
            if (GateCount < 2) return;
            StartTestFlightFromGate(LastGatesStart(count, GateCount, StartGateIndex,
                IsPointToPoint ? FinishGateIndex : (StartGateIndex + GateCount - 1) % GateCount));
        }

        private static int LastGatesStart(int count, int total, int orderedStart, int orderedEnd)
        {
            int span = (orderedEnd - orderedStart + total) % total + 1;
            int back = Mathf.Min(Mathf.Clamp(count, 1, total), span);
            return (orderedEnd - back + 1 + total) % total;
        }

        private void PrepareRace(int start)
        {
            ExitBuilder();
            _camera = Camera.main;
            _startGate = start;
            _finishGate = FinishGateIndex;
            Mode = RaceMode.Racing;
        }

        public void RestartRace() => RestartRace(true);

        private void RestartRace(bool resetDrone)
        {
            if (!IsRacing) return;
            if (resetDrone)
            {
                _startGate = IsTestFlight && TestStartGateIndex >= 0 ? TestStartGateIndex : StartGateIndex;
                _finishGate = FinishGateIndex;
                PositionDroneAtRaceStart();
            }
            ResetRaceProgress();
            _hasPreviousPose = false;
            _previousPoseTime = double.NegativeInfinity;
            _portalCooldownUntil = 0f;
            _pendingPortal = null;
            RefreshMaterials();
            Notice("Fly through the start gate");
            LocalRaceProgressChanged?.Invoke(CurrentLap, NextGateIndex, 0f, 0f);
        }

        private void PositionDroneAtRaceStart(float lateralOffsetMeters = 0f)
        {
            if (_course == null || _startGate < 0 || _startGate >= GateCount) return;
            var startGate = GateAt(_startGate);
            var nextGate = GateCount >= 2 ? GateAt((_startGate + 1) % GateCount) : null;
            var link = Link.Instance;
            float spawnLift = !link || link.GroundGate ? GatedSpawnLift : UngatedSpawnLift;

            var tiles = WorldTiles.Instance;
            GroundHeightProbe groundProbe = null;
            ObstacleRayProbe rayProbe = null;
            if (tiles)
            {
                groundProbe = (float x, float z, out float y) => WorldTiles.GroundAt(x, z, out y);
                rayProbe = (Vector3 origin, Vector3 direction, float maxDistance, out float hitDistance) =>
                {
                    if (tiles.RaycastTiles(origin, direction, maxDistance, float.MaxValue, false, out var hit))
                    {
                        hitDistance = hit.Distance;
                        return true;
                    }
                    hitDistance = 0f;
                    return false;
                };
            }

            ComputeRaceStartPose(startGate, nextGate, spawnLift, groundProbe, rayProbe,
                out _raceStartPadPosition, out _raceStartPadYaw);
            if (Mathf.Abs(lateralOffsetMeters) > 0.001f)
            {
                _raceStartPadPosition += Quaternion.Euler(0f, _raceStartPadYaw, 0f) * Vector3.right * lateralOffsetMeters;
                if (groundProbe != null && groundProbe(_raceStartPadPosition.x, _raceStartPadPosition.z, out float gridGroundY))
                    _raceStartPadPosition.y = Mathf.Max(_raceStartPadPosition.y, gridGroundY + RaceStartGroundClearance);
            }
            _hasRaceStartPose = true;
            _raceStartSpawnLift = spawnLift;
            tiles?.SnapGroundCameraTo(_raceStartPadPosition);
            if (!FlightCamera.Instance || !FlightCamera.Instance.GogglesOn) SetRaceStartCamera();

            if (!UiTourRunner.Active && link &&
                (link.LinkRequested || (link.LiftoffAlive && link.LiftoffState != Wire.StateMenu)))
            {
                FlightCamera.RequestAutoGoggles();
                if (!link.LinkRequested || PadChanged(link))
                {
                    link.DoLink(_raceStartPadPosition, _raceStartPadYaw);
                    WorldStream.Instance?.NotifyReset(_raceStartPadPosition);
                }
                else link.Send(Wire.Reset);
            }
        }

        private void SetRaceStartCamera()
        {
            var camera = _camera ? _camera : Camera.main;
            if (camera)
                camera.transform.SetPositionAndRotation(_raceStartPadPosition + Vector3.up * _raceStartSpawnLift,
                    Quaternion.Euler(0f, _raceStartPadYaw, 0f));
        }

        private bool PadChanged(Link link) =>
            (link.PadV - _raceStartPadPosition).sqrMagnitude > 0.01f ||
            Mathf.Abs(Mathf.DeltaAngle(link.PadYaw, _raceStartPadYaw)) > 0.5f;

        internal static Vector3 ResolveStartTravelDirection(RaceGateData startGate, RaceGateData nextGate)
        {
            Vector3 gateForward = Quaternion.Euler(0f, startGate.yaw, 0f) * Vector3.forward;
            gateForward.y = 0f;
            if (gateForward.sqrMagnitude < 1e-6f) gateForward = Vector3.forward;
            else gateForward.Normalize();

            if (nextGate != null && nextGate != startGate)
            {
                Vector3 toNext = nextGate.position - startGate.position;
                toNext.y = 0f;
                if (toNext.sqrMagnitude > 1f)
                {
                    Vector3 toNextDir = toNext.normalized;
                    if (Vector3.Dot(gateForward, toNextDir) < -0.5f)
                        return -gateForward;
                }
            }
            return gateForward;
        }

        internal static void ComputeRaceStartPose(
            RaceGateData startGate,
            RaceGateData nextGate,
            float spawnLift,
            GroundHeightProbe groundProbe,
            ObstacleRayProbe rayProbe,
            out Vector3 padPosition,
            out float padYaw)
        {
            Vector3 gatePos = startGate.position;
            Vector3 travelDir = ResolveStartTravelDirection(startGate, nextGate);
            Vector3 baseApproach = -travelDir;
            float idealLeadIn = Mathf.Clamp(Mathf.Max(startGate.width, startGate.height) * 2f,
                MinRaceStartLeadInClamped, MaxRaceStartLeadInClamped);
            float elevatedDelta = startGate.height * 0.5f + 4f;

            bool TryEvaluate(Vector3 approachDir, float extraY, out Vector3 candidatePad, out float candidateYaw)
            {
                candidatePad = default;
                candidateYaw = 0f;

                Vector3 rayOrigin = gatePos + Vector3.up * extraY;
                float dist = idealLeadIn;
                if (rayProbe != null && rayProbe(rayOrigin, approachDir, idealLeadIn + RaceStartWallMargin, out float hitDist))
                    dist = Mathf.Min(idealLeadIn, hitDist - RaceStartWallMargin);
                if (dist < MinRaceStartLeadIn) return false;

                Vector3 candidateXZ = gatePos + approachDir * dist;
                float desiredPadY = gatePos.y + extraY - spawnLift;
                if (groundProbe != null && groundProbe(candidateXZ.x, candidateXZ.z, out float groundY))
                    desiredPadY = Mathf.Max(desiredPadY, groundY + RaceStartGroundClearance);

                Vector3 pad = new Vector3(candidateXZ.x, desiredPadY, candidateXZ.z);
                Vector3 dronePos = pad + Vector3.up * spawnLift;

                // Ensure the drone spawns strictly on the approach side of the start gate plane.
                Vector3 toGate = gatePos - dronePos;
                Vector3 toGateFlat = new Vector3(toGate.x, 0f, toGate.z);
                if (Vector3.Dot(toGateFlat, travelDir) < MinRaceStartLeadIn * 0.5f) return false;

                // Verify clear headroom above the spawned drone and clear line-of-sight to the gate center.
                if (rayProbe != null)
                {
                    if (rayProbe(dronePos, Vector3.up, RaceStartHeadroom, out _)) return false;
                    float sightDist = toGate.magnitude;
                    if (sightDist > 1f && rayProbe(dronePos, toGate / sightDist, sightDist - 0.75f, out _)) return false;
                }

                candidatePad = pad;
                candidateYaw = YawFromHorizontal(toGateFlat, travelDir);
                return true;
            }

            for (int pass = 0; pass < 2; pass++)
            {
                float extraY = pass == 0 ? 0f : elevatedDelta;
                for (int i = 0; i < StartSearchYawOffsets.Length; i++)
                {
                    Vector3 dir = Quaternion.Euler(0f, StartSearchYawOffsets[i], 0f) * baseApproach;
                    if (TryEvaluate(dir, extraY, out padPosition, out padYaw))
                        return;
                }
            }

            Vector3 fallbackXZ = gatePos + baseApproach * idealLeadIn;
            float fallbackY = gatePos.y - spawnLift;
            if (groundProbe != null && groundProbe(fallbackXZ.x, fallbackXZ.z, out float fallbackGroundY))
                fallbackY = Mathf.Max(fallbackY, fallbackGroundY + RaceStartGroundClearance);
            padPosition = new Vector3(fallbackXZ.x, fallbackY, fallbackXZ.z);
            padYaw = YawFromHorizontal(gatePos - padPosition, travelDir);
        }

        private static float YawFromHorizontal(Vector3 direction, Vector3 fallback)
        {
            Vector3 flat = new Vector3(direction.x, 0f, direction.z);
            if (flat.sqrMagnitude < 1e-6f) flat = fallback;
            return Mathf.Repeat(Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg, 360f);
        }

        private void ResetRaceProgress()
        {
            NextGateIndex = _startGate;
            CurrentLap = 1;
            LapElapsed = LastLapSeconds = TotalRaceSeconds = 0f;
            RaceStarted = RaceFinished = false;
        }

        public void StopRace()
        {
            _pendingPortal = null;
            if (!IsRacing) return;
            _awaitingArrivalLink = false;
            Mode = RaceMode.Off;
            RaceStarted = RaceFinished = _hasPreviousPose = false;
            NextGateIndex = -1;
            _camera = null;
            DestroyVisuals();
            FlushBest();
        }

        public bool TryGetNextGateWorldPos(out Vector3 pos)
        {
            if (IsRacing && !RaceFinished && NextGateIndex >= 0 && NextGateIndex < GateCount)
            {
                pos = GateAt(NextGateIndex).position;
                return true;
            }
            pos = default;
            return false;
        }

        private void Update()
        {
            UpdateQueuedRace();
            if (Mode == RaceMode.Off) return;
            var stream = WorldStream.Instance;
            if (IsRacing && stream && stream.ResetFocus)
            {
                RestartRace(false);
                return;
            }
            if (HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active)
            {
                _hasPreviousPose = false;
                EndDrag();
                return;
            }
            if (IsBuilderActive) UpdateBuilder();
            else UpdateRace();
        }

        private void LateUpdate()
        {
            if (_saveBestQueued) FlushBest();
            if (HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active) return;
            var link = Link.Instance;
            if (IsRacing && _hasRaceStartPose && (!link || !link.LinkRequested)) SetRaceStartCamera();
            if (IsBuilderActive && !IsManagerOpen && _camera)
            {
                SetBuilderCamera();
                UpdateGhost();
            }
            if (IsRacing || (IsBuilderActive && !IsManagerOpen)) UpdatePortalViews();
        }

        private void UpdateBuilder()
        {
            if (!_camera) { ExitBuilder(); return; }
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (!RaceHud.CancelRename()) ExitBuilderToPause();
                return;
            }
            if (IsManagerOpen || HomeMenu.Typing) { EndDrag(); return; }

            bool pointerInPanel = RaceHud.PointerInBuilderPanel(Input.mousePosition);
            bool looking = Input.GetMouseButton(1);
            if (!Input.GetMouseButton(0) || looking) EndDrag();
            if (!pointerInPanel && _draggingGate == null && !_draggingStartMarker)
                FlySpeed = Mathf.Clamp(FlySpeed + 12f * Input.mouseScrollDelta.y, 8f, 160f);
            if (looking)
            {
                _builderYaw += Input.GetAxisRaw("Mouse X") * 3f;
                _builderPitch = Mathf.Clamp(_builderPitch - Input.GetAxisRaw("Mouse Y") * 3f, -85f, 85f);
            }
            var move = new Vector3(Pressed(KeyCode.D) - Pressed(KeyCode.A), Pressed(KeyCode.E) - Pressed(KeyCode.Q),
                Pressed(KeyCode.W) - Pressed(KeyCode.S));
            float boost = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift) ? 3f : 1f;
            _builderPosition += Quaternion.Euler(0f, _builderYaw, 0f) * Vector3.ClampMagnitude(move, 1f) *
                (FlySpeed * boost * Time.unscaledDeltaTime);

            if (_draggingStartMarker)
            {
                SetBuilderCamera();
                Vector3 point = PointAtDepth(_camera.ScreenPointToRay(Input.mousePosition),
                    _camera.transform.forward, _builderPosition, _dragDistance);
                int nearest = TestStartGateIndex;
                float distance = float.PositiveInfinity;
                for (int i = 0; i < GateCount; i++)
                {
                    float candidate = (MarkerPosition(i) - point).sqrMagnitude;
                    if (candidate >= distance) continue;
                    distance = candidate;
                    nearest = i;
                }
                SetTestStartGate(nearest);
                return;
            }

            if (_draggingGate != null)
            {
                SetBuilderCamera();
                _targetDragDistance = Mathf.Clamp(_targetDragDistance *
                    Mathf.Pow(1.15f, Input.mouseScrollDelta.y), 0.1f, 100000f);
                _dragDistance = Mathf.Lerp(_dragDistance, _targetDragDistance, 1f - Mathf.Exp(-16f * Time.unscaledDeltaTime));
                Ray ray = _camera.ScreenPointToRay(Input.mousePosition);
                _draggingGate.position = PointAtDepth(ray, _camera.transform.forward, _builderPosition, _dragDistance) + _grabOffset;
                UpdateVisual(SelectedIndex);
                UpdateStartMarker();
                RebuildTrackVisual();
                return;
            }

            if (Input.GetKeyDown(KeyCode.Space)) PlaceGateAhead();
            if (Input.GetKeyDown(KeyCode.J)) RotateSelected(-15f, 0f);
            if (Input.GetKeyDown(KeyCode.L)) RotateSelected(15f, 0f);
            if (Input.GetKeyDown(KeyCode.Delete) || Input.GetKeyDown(KeyCode.Backspace)) DeleteSelected();
            if (GateCount > 0 && Input.GetKeyDown(KeyCode.Tab)) SelectGate((SelectedIndex + 1) % GateCount);
            if (Input.GetMouseButtonDown(0) && !pointerInPanel && !looking)
            {
                SetBuilderCamera();
                BeginDrag(_camera.ScreenPointToRay(Input.mousePosition));
            }
        }

        private static int Pressed(KeyCode key) => Input.GetKey(key) ? 1 : 0;

        private void SetBuilderCamera() =>
            _camera.transform.SetPositionAndRotation(_builderPosition, Quaternion.Euler(_builderPitch, _builderYaw, 0f));

        private Vector3 GetPlacementPosition() =>
            _builderPosition + Quaternion.Euler(_builderPitch, _builderYaw, 0f) * Vector3.forward * PlacementDistance;

        private static Vector3 PointAtDepth(Ray ray, Vector3 forward, Vector3 cameraPosition, float depth) =>
            ray.GetPoint((depth - Vector3.Dot(ray.origin - cameraPosition, forward)) / Vector3.Dot(ray.direction, forward));

        private void BeginDrag(Ray ray)
        {
            if (TryGetTestStartMarkerWorldPos(out Vector3 marker))
            {
                Vector3 offset = marker - ray.origin;
                float projection = Vector3.Dot(offset, ray.direction);
                if (projection > 0f && (offset - projection * ray.direction).sqrMagnitude <= 2.25f)
                {
                    _draggingStartMarker = true;
                    _dragDistance = Vector3.Dot(marker - _builderPosition, _camera.transform.forward);
                    return;
                }
            }
            int closest = -1;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < GateCount; i++)
            {
                var gate = GateAt(i);
                if (Vector3.Dot(gate.position - _builderPosition, _camera.transform.forward) <= 0.1f) continue;
                Vector3 offset = gate.position - ray.origin;
                float projection = Vector3.Dot(offset, ray.direction);
                float radiusSquared = 0.25f * (gate.width * gate.width + gate.height * gate.height);
                float discriminant = radiusSquared - (offset.sqrMagnitude - projection * projection);
                if (discriminant < 0f) continue;
                float halfChord = Mathf.Sqrt(discriminant);
                float entry = Mathf.Max(0f, projection - halfChord);
                if (projection + halfChord < 0f || entry >= nearest) continue;
                closest = i;
                nearest = entry;
            }
            if (closest < 0) return;
            SelectGate(closest);
            _draggingGate = GateAt(closest);
            _dragStartPosition = _draggingGate.position;
            Vector3 forward = _camera.transform.forward;
            _dragDistance = _targetDragDistance = Vector3.Dot(_draggingGate.position - _builderPosition, forward);
            _grabOffset = _draggingGate.position - PointAtDepth(ray, forward, _builderPosition, _dragDistance);
        }

        private void EndDrag()
        {
            _draggingStartMarker = false;
            if (_draggingGate == null) return;
            bool moved = _draggingGate.position != _dragStartPosition;
            _draggingGate = null;
            if (moved) CourseEdited(false);
        }

        private void UpdateRace()
        {
            var link = Link.Instance;
            if (!link || !link.Spawned || link.Latest == null)
            {
                _hasPreviousPose = false;
                if (!link || !link.LinkRequested) _pendingPortal = null;
                return;
            }

            var pose = link.Latest;
            bool phaseChanged = ((pose.Flags ^ _previousPoseFlags) & Wire.FlagPortalPhase) != 0;
            if (_pendingPortal.HasValue)
            {
                var (advanceRace, afterCrossing) = _pendingPortal.Value;
                _pendingPortal = null;
                if (phaseChanged)
                {
                    if (advanceRace) AdvanceThroughPortal(afterCrossing);
                }
                else if (link.LiftoffStatus.Length > 0 && !link.LiftoffStatus.Contains(" [v"))
                    Notice("Portal requires updated Liftoff plugin");
                else Notice("Portal not confirmed. Try crossing again.");
            }
            if (RaceStarted)
            {
                LapElapsed += Time.unscaledDeltaTime;
                TotalRaceSeconds += Time.unscaledDeltaTime;
            }

            if (pose.Time == _previousPoseTime) return;
            bool teleported = false;
            // A late phase change after a timeout is still a discontinuity, even for nearby gates.
            if (_hasPreviousPose && !phaseChanged && (pose.Pos - _previousPose).sqrMagnitude <= 25f * 25f)
            {
                var next = GateAt(NextGateIndex);
                if (TryCrossGate(next, _previousPose, pose.Pos, out float fraction, out float crossingSign))
                {
                    float afterCrossing = Mathf.Clamp((float)((pose.Time - _previousPoseTime) * (1f - fraction)), 0f,
                        Time.unscaledDeltaTime);
                    if (next.isPortal && !(NextGateIndex == _finishGate && IsPointToPoint))
                        teleported = TryTraversePortal(NextGateIndex, Vector3.Lerp(_previousPose, pose.Pos, fraction),
                            crossingSign, afterCrossing, advanceRace: true);
                    else AdvanceRace(afterCrossing);
                }
                else
                {
                    for (int i = 0; i < GateCount; i++)
                    {
                        if (i == NextGateIndex || !GateAt(i).isPortal || (i == _finishGate && IsPointToPoint)) continue;
                        if (!TryCrossGate(GateAt(i), _previousPose, pose.Pos, out float pFrac, out float pSign)) continue;
                        teleported = TryTraversePortal(i, Vector3.Lerp(_previousPose, pose.Pos, pFrac),
                            pSign, 0f, advanceRace: false);
                        if (teleported) break;
                    }
                }
            }
            _previousPose = pose.Pos;
            _previousPoseTime = pose.Time;
            _previousPoseFlags = pose.Flags;
            _hasPreviousPose = !teleported;
        }

        private bool TryTraversePortal(int index, Vector3 crossing, float crossingSign, float afterCrossing, bool advanceRace)
        {
            if (GateCount < 2 || (index == _finishGate && IsPointToPoint)) return false;
            if (Time.unscaledTime < _portalCooldownUntil &&
                (index == _lastPortal || index == (_lastPortal + 1) % GateCount)) return false;
            var entry = GateAt(index);
            var exit = GateAt((index + 1) % GateCount);
            PortalTransform(entry, exit, crossing, true, crossingSign, out Vector3 destination, out Quaternion rotation);
            var link = Link.Instance;
            if (!link) return false;
            link.SendPortalTeleport(destination, rotation);
            if (!link.PortalTeleportPending) return false;
            _pendingPortal = (advanceRace, afterCrossing);
            _lastPortal = index;
            _portalCooldownUntil = Time.unscaledTime + 0.5f;
            return true;
        }

        private void AdvanceThroughPortal(float afterCrossing)
        {
            AdvanceRace(afterCrossing);
            if (!RaceFinished) AdvanceRace(0f);
        }

        private static void PortalTransform(RaceGateData entry, RaceGateData exit, Vector3 point, bool crossing,
            float crossingSign, out Vector3 destination, out Quaternion rotation)
        {
            Quaternion inverse = Quaternion.Inverse(entry.Rotation);
            Vector3 offset = inverse * (point - entry.position);
            if (crossing)
            {
                float sx = entry.width > 1e-3f ? exit.width / entry.width : 1f;
                float sy = entry.height > 1e-3f ? exit.height / entry.height : 1f;
                offset.x = Mathf.Clamp(offset.x * sx, -exit.width * 0.42f, exit.width * 0.42f);
                offset.y = Mathf.Clamp(offset.y * sy, -exit.height * 0.42f, exit.height * 0.42f);
                offset.z = (crossingSign >= 0f ? 1f : -1f) * 1.5f;
            }
            destination = exit.position + exit.Rotation * offset;
            rotation = exit.Rotation * inverse;
        }

        private void AdvanceRace(float afterCrossing)
        {
            bool lapCompleted = false;
            bool justStarted = !RaceStarted;
            if (justStarted)
            {
                _awaitingArrivalLink = false;
                ResetRaceProgress();
                RaceStarted = true;
                TotalRaceSeconds = LapElapsed = afterCrossing;
                _noticeUntil = 0f;
            }
            if (NextGateIndex == _finishGate && (!justStarted || (IsTestFlight && IsPointToPoint)))
            {
                LastLapSeconds = Mathf.Max(0f, LapElapsed - afterCrossing);
                bool best = !IsTestFlight && LastLapSeconds > 0f && (BestLapSeconds <= 0f || LastLapSeconds < BestLapSeconds);
                if (best)
                {
                    _course.bestLapSeconds = LastLapSeconds;
                    _pendingBest = _course;
                    _saveBestQueued = true;
                }
                if (IsPointToPoint)
                {
                    LapElapsed = LastLapSeconds;
                    TotalRaceSeconds = Mathf.Max(0f, TotalRaceSeconds - afterCrossing);
                    RaceStarted = false;
                    RaceFinished = true;
                    NextGateIndex = _startGate;
                    Notice("FINISH");
                    RefreshMaterials();
                    LocalRaceProgressChanged?.Invoke(CurrentLap, NextGateIndex, LastLapSeconds, TotalRaceSeconds);
                    return;
                }

                lapCompleted = true;
                CurrentLap++;
                LapElapsed = afterCrossing;
                Notice(best ? "New best lap" : "Lap complete");
            }

            NextGateIndex = (NextGateIndex + 1) % GateCount;
            RefreshMaterials();
            LocalRaceProgressChanged?.Invoke(CurrentLap, NextGateIndex, lapCompleted ? LastLapSeconds : LapElapsed, TotalRaceSeconds);
        }

        internal static bool TryCrossGate(RaceGateData gate, Vector3 from, Vector3 to, out float fraction, out float crossingSign)
        {
            Quaternion inverse = Quaternion.Inverse(gate.Rotation);
            Vector3 start = inverse * (from - gate.position);
            Vector3 end = inverse * (to - gate.position);
            fraction = 0f;
            crossingSign = 0f;
            if (!(start.z < 0f && end.z >= 0f) && !(start.z > 0f && end.z <= 0f)) return false;
            fraction = start.z / (start.z - end.z);
            Vector3 point = Vector3.LerpUnclamped(start, end, fraction);
            bool crossed = Mathf.Abs(point.x) <= gate.width * 0.5f + CrossingMargin &&
                Mathf.Abs(point.y) <= gate.height * 0.5f + CrossingMargin;
            if (crossed) crossingSign = start.z < 0f && end.z >= 0f ? 1f : -1f;
            return crossed;
        }

        internal static bool TryCrossGate(RaceGateData gate, Vector3 from, Vector3 to, out float fraction) =>
            TryCrossGate(gate, from, to, out fraction, out _);

        [System.Diagnostics.Conditional("UNITY_ASSERTIONS")]
        private static void AssertGateCrossing()
        {
            var gate = new RaceGateData { position = new Vector3(10f, 5f, 20f), yaw = 32f, pitch = 20f };
            var forward = gate.Rotation * Vector3.forward * 2f;
            var side = gate.Rotation * Vector3.right * 5f;
            Debug.Assert(TryCrossGate(gate, gate.position - forward, gate.position + forward, out float hit) &&
                Mathf.Approximately(hit, 0.5f), "Race gate segment crossing");
            Debug.Assert(TryCrossGate(gate, gate.position + forward, gate.position - forward, out _),
                "Race gate reverse crossing");
            Debug.Assert(!TryCrossGate(gate, gate.position + side - forward, gate.position + side + forward, out _),
                "Race gate aperture");
        }

        [System.Diagnostics.Conditional("UNITY_ASSERTIONS")]
        private void AssertRaceProgression()
        {
            _course = new RaceCourseData();
            _course.gates.Add(new RaceGateData());
            _course.gates.Add(new RaceGateData());
            _course.gates.Add(new RaceGateData { isStartFinish = true });
            RaceCourseStore.NormalizeRoles(_course.gates);
            Debug.Assert(StartGateIndex == 2 && FinishGateIndex == 2, "Legacy combined race gate migration");

            _startGate = _finishGate = 2;
            Mode = RaceMode.Racing;
            ResetRaceProgress();
            AdvanceRace(0f); // Start, then wrap to gate zero.
            AdvanceRace(0f);
            AdvanceRace(0f);
            LapElapsed = 4f;
            AdvanceRace(0.25f);
            Debug.Assert(CurrentLap == 2 && NextGateIndex == 0 && !RaceFinished &&
                Mathf.Approximately(BestLapSeconds, 3.75f), "Continuous loop race");

            _course.gates[2].isFinish = false;
            _course.gates[1].isFinish = true;
            _finishGate = 1;
            ResetRaceProgress();
            AdvanceRace(0f);
            AdvanceRace(0f);
            LapElapsed = TotalRaceSeconds = 2f;
            AdvanceRace(0.25f);
            Debug.Assert(RaceFinished && !RaceStarted && NextGateIndex == _startGate &&
                Mathf.Approximately(LastLapSeconds, 1.75f) && Mathf.Approximately(BestLapSeconds, 1.75f),
                "Point-to-point race finish");
            AdvanceRace(0f);
            Debug.Assert(RaceStarted && !RaceFinished && NextGateIndex == 0, "Point-to-point start gate re-entry");

            _course = _pendingBest = null;
            _saveBestQueued = false;
            _notice = null;
            _noticeUntil = 0f;
            ResetRaceProgress();
            NextGateIndex = -1;
            CurrentLap = 0;
            Mode = RaceMode.Off;
        }

        [System.Diagnostics.Conditional("UNITY_ASSERTIONS")]
        private static void AssertRaceStartPose()
        {
            var gate1 = new RaceGateData { position = new Vector3(0f, 10f, 0f), yaw = 0f, width = 8f, height = 6f };
            var gate2 = new RaceGateData { position = new Vector3(0f, 10f, 40f), yaw = 0f };
            ComputeRaceStartPose(gate1, gate2, GatedSpawnLift, (float x, float z, out float y) => { y = 0f; return true; }, null,
                out Vector3 pad, out float yaw);
            Debug.Assert(Mathf.Approximately(pad.x, 0f) && Mathf.Approximately(pad.y, 8.5f) && Mathf.Approximately(pad.z, -16f) &&
                Mathf.Approximately(yaw, 0f), "Race start lead-in before gate 1");

            var backGate2 = new RaceGateData { position = new Vector3(0f, 10f, -40f), yaw = 180f };
            ComputeRaceStartPose(gate1, backGate2, GatedSpawnLift, null, null, out pad, out yaw);
            Debug.Assert(Mathf.Approximately(pad.z, 16f) && Mathf.Approximately(yaw, 180f),
                "Race start flips when gate 2 lies behind gate 1");

            ComputeRaceStartPose(gate1, null, GatedSpawnLift, (float x, float z, out float y) => { y = 12f; return true; }, null,
                out pad, out yaw);
            Debug.Assert(Mathf.Approximately(pad.y, 12f + RaceStartGroundClearance) && Mathf.Approximately(pad.z, -16f),
                "Race start single-gate fallback and ground clearance");

            ObstacleRayProbe nearWall = (Vector3 origin, Vector3 direction, float maxDistance, out float hitDistance) =>
            {
                if (direction.z < -0.95f && maxDistance >= 10f) { hitDistance = 10f; return true; }
                hitDistance = 0f;
                return false;
            };
            ComputeRaceStartPose(gate1, gate2, GatedSpawnLift, null, nearWall, out pad, out yaw);
            Debug.Assert(Mathf.Approximately(pad.z, -(10f - RaceStartWallMargin)) && Mathf.Approximately(yaw, 0f),
                "Race start shortens lead-in before nearby obstacle");

            var earthA = new BuilderPlaceKey(51.5007, -0.1246, false, 0.0);
            var earthB = new BuilderPlaceKey(48.8584, 2.2945, false, 0.0);
            var moonA = new BuilderPlaceKey(51.5007, -0.1246, true, 0.0);
            var shiftedOrigin = new BuilderPlaceKey(51.5007, -0.1246, false, 45.0);
            Debug.Assert(earthA.Matches(new BuilderPlaceKey(51.5007, -0.1246, false, 0.0)), "Builder place key same place");
            Debug.Assert(!earthA.Matches(earthB) && !earthA.Matches(moonA) && !earthA.Matches(shiftedOrigin),
                "Builder place key resets on place, body, or origin-height change");
        }

        [System.Diagnostics.Conditional("UNITY_ASSERTIONS")]
        private void AssertRaceLibrary()
        {
            const string legacy = "{\"name\":\"Old Race\",\"bestLapSeconds\":12.5,\"gates\":[" +
                "{\"width\":8,\"height\":6},{\"width\":8,\"height\":6,\"isStartFinish\":true}]}";
            var fileTime = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            _racePlace = RaceCourseStore.DecodePlace(legacy, 0, 0, false, fileTime, out bool migrated);
            var original = _racePlace.races[0];
            Debug.Assert(migrated && _racePlace.version == 2 && _racePlace.activeRaceId == original.id &&
                original.name == "Old Race" && original.bestLapSeconds == 12.5f &&
                original.lastEditedTicks == fileTime.Ticks && original.isLap &&
                original.gates[1].isStart && original.gates[1].isFinish, "Legacy race library migration");

            var copy = CopyRace(original);
            Debug.Assert(copy.id != original.id && copy.name == "Old Race Copy" &&
                copy.bestLapSeconds == original.bestLapSeconds && SetRaceName(copy, " New Race ") && copy.name == "New Race" && !SetRaceName(copy, " "),
                "Race duplication and rename");
            RaceCourseStore.SetRaceLapMode(copy, false);
            Debug.Assert(!copy.isLap && copy.gates[0].isFinish && original.gates[1].isFinish &&
                !ReferenceEquals(copy.gates[1], original.gates[1]), "Point-to-point role and gate copy");
            RaceCourseStore.SetRaceLapMode(copy, true);
            Debug.Assert(copy.gates[1].isFinish && !copy.gates[0].isFinish, "Lap mode combines gate roles");

            RaceCourseStore.Touch(copy);
            _racePlace.races.Add(copy);
            RaceCourseStore.Sort(_racePlace);
            var roundTrip = RaceCourseStore.DecodePlace(JsonUtility.ToJson(_racePlace), 0, 0, false, fileTime,
                out bool migratedAgain);
            var summaries = GetRacesForPlace(0, 0, false, out var previewPoints);
            Debug.Assert(!migratedAgain && roundTrip.activeRaceId == original.id &&
                roundTrip.races[0].id == copy.id && roundTrip.races[0].lastEditedTicks == copy.lastEditedTicks &&
                summaries.Length == 2 && summaries[0].Id == copy.id && summaries[0].GateCount == 2 &&
                summaries[0].IsLap && summaries[1].Name == original.name, "Race library round trip and sorted summaries");
            Debug.Assert(previewPoints.Length == summaries.Length && previewPoints[0].Length == summaries[0].GateCount &&
                previewPoints[0][0] == (0d, 0d), "Race preview uses the active library and its saved anchor");
            _racePlace = null;
        }

        private void FlushBest()
        {
            _saveBestQueued = false;
            if (_pendingBest == null) return;
            if (SaveLibrary()) _pendingBest = null;
            else Notice("Could not save best lap");
        }

        private void ShowTransientCourseNotice()
        {
            const string message = "Save a local copy before editing this remote course.";
            Notice(message);
            PlaceController.SetTransientStatus(message);
        }

        private void Notice(string text)
        {
            _notice = text;
            _noticeUntil = Time.unscaledTime + 3f;
        }

        private RaceGateData SelectedGate => IsBuilderActive && !IsManagerOpen && SelectedIndex >= 0 && SelectedIndex < GateCount
            ? GateAt(SelectedIndex) : null;

        public void PlaceGateAhead()
        {
            if (!IsBuilderActive || IsManagerOpen || !_camera || _course == null) return;
            _course.gates.Add(new RaceGateData
            {
                position = GetPlacementPosition(),
                yaw = _builderYaw,
                isStart = GateCount == 0,
                isFinish = GateCount == 0
            });
            SelectedIndex = GateCount - 1;
            CourseEdited(true);
        }

        public void SelectGate(int index)
        {
            EndDrag();
            int next = index >= 0 && index < GateCount ? index : -1;
            if (SelectedIndex != next) Revision++;
            SelectedIndex = next;
            RefreshMaterials();
        }

        public void MoveSelected(Vector3 delta)
        {
            var gate = SelectedGate;
            if (gate == null) return;
            gate.position += delta;
            CourseEdited(false);
        }

        public void MoveSelectedToAim()
        {
            var gate = SelectedGate;
            if (gate == null) return;
            gate.position = GetPlacementPosition();
            gate.yaw = _builderYaw;
            CourseEdited(false);
        }

        public void MoveSelectedRelativeToCamera(Vector3 localDelta) =>
            MoveSelected(Quaternion.Euler(0f, _builderYaw, 0f) * localDelta);

        public void RotateSelected(float yawDelta, float pitchDelta)
        {
            var gate = SelectedGate;
            if (gate == null) return;
            gate.yaw = Mathf.Repeat(gate.yaw + yawDelta, 360f);
            gate.pitch = Mathf.Clamp(gate.pitch + pitchDelta, -85f, 85f);
            CourseEdited(false);
        }

        public void ResizeSelected(float dw, float dh)
        {
            var gate = SelectedGate;
            if (gate == null) return;
            gate.width = Mathf.Max(1f, gate.width + dw);
            gate.height = Mathf.Max(1f, gate.height + dh);
            CourseEdited(false);
        }

        public void ReorderSelected(int delta)
        {
            var gate = SelectedGate;
            if (gate == null) return;
            int index = Mathf.Clamp(SelectedIndex + delta, 0, GateCount - 1);
            if (index == SelectedIndex) return;
            var testGate = TestStartGateIndex >= 0 ? GateAt(TestStartGateIndex) : null;
            _course.gates.RemoveAt(SelectedIndex);
            _course.gates.Insert(index, gate);
            TestStartGateIndex = testGate == null ? -1 : _course.gates.IndexOf(testGate);
            SelectedIndex = index;
            CourseEdited(true);
        }

        public void SetStartSelected()
        {
            var gate = SelectedGate;
            if (gate == null || gate.isStart) return;
            foreach (var item in _course.gates) item.isStart = item == gate;
            _course.isLap = gate.isFinish;
            CourseEdited(false);
        }

        public void SetFinishSelected()
        {
            var gate = SelectedGate;
            if (gate == null || gate.isFinish) return;
            foreach (var item in _course.gates) item.isFinish = item == gate;
            _course.isLap = gate.isStart;
            CourseEdited(false);
        }

        public void TogglePortalSelected()
        {
            var gate = SelectedGate;
            if (gate == null) return;
            if (IsPointToPoint && SelectedIndex == FinishGateIndex)
            {
                Notice("Finish gate cannot be a portal in Point-to-Point");
                return;
            }
            gate.isPortal = !gate.isPortal;
            CourseEdited(true);
        }

        public void DuplicateSelected()
        {
            var gate = SelectedGate;
            if (gate == null) return;
            _course.gates.Insert(SelectedIndex + 1, new RaceGateData
            {
                position = gate.position + gate.Rotation * Vector3.forward * 3f,
                yaw = gate.yaw, pitch = gate.pitch, width = gate.width, height = gate.height, isPortal = gate.isPortal
            });
            if (TestStartGateIndex > SelectedIndex) TestStartGateIndex++;
            SelectedIndex++;
            CourseEdited(true);
        }

        public void DeleteSelected()
        {
            if (SelectedGate == null) return;
            if (TestStartGateIndex == SelectedIndex) TestStartGateIndex = -1;
            else if (TestStartGateIndex > SelectedIndex) TestStartGateIndex--;
            if (TestStartGateIndex < 0 || GateCount <= 2) IsTestFlight = false;
            _course.gates.RemoveAt(SelectedIndex);
            RaceCourseStore.NormalizeRoles(_course.gates);
            SelectedIndex = Mathf.Min(SelectedIndex, GateCount - 1);
            CourseEdited(true);
        }

        public void ClearCourse()
        {
            if (IsBuilderActive) ClearRace(ActiveRaceId);
        }

        public void SaveCourse()
        {
            if (!IsBuilderActive || _course == null) return;
            bool saved = SaveLibrary();
            if (saved && _pendingBest == _course) _pendingBest = null;
            Notice(saved ? "Course saved" : "Could not save course");
        }

        private void CourseEdited(bool rebuild)
        {
            RaceCourseStore.NormalizeRoles(_course.gates);
            RaceCourseStore.NormalizeMode(_course);
            SaveEdit(_course, true);
            if (rebuild) RebuildVisuals();
            else
            {
                UpdateVisual(SelectedIndex);
                UpdateStartMarker();
                RefreshMaterials();
            }
        }

        private void RebuildVisuals()
        {
            DestroyVisuals();
            if (!EnsureVisualAssets()) return;
            for (int i = 0; i < GateCount; i++)
            {
                var renderer = CreateVisual("Race gate", IsRacing ? _flightGateMesh : _gateMesh);
                _gateVisuals.Add(renderer.gameObject);
                _gateRenderers.Add(renderer);
                _portalApertures.Add(GateAt(i).isPortal ? CreatePortalAperture(renderer.transform) : null);
                UpdateVisual(i);
            }
            if (IsBuilderActive && !IsManagerOpen && _ghostMaterial)
            {
                _ghost = CreateVisual("Race gate placement preview");
                _ghost.sharedMaterial = _ghostMaterial;
                _ghost.transform.localScale = DefaultGateScale;
                UpdateGhost();
            }
            RefreshMaterials();
            UpdateStartMarker();
        }

        private MeshRenderer CreateVisual(string label, Mesh mesh = null)
        {
            var visual = new GameObject(label);
            visual.transform.SetParent(transform, false);
            visual.AddComponent<MeshFilter>().sharedMesh = mesh ? mesh : _gateMesh;
            var renderer = visual.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return renderer;
        }

        private void UpdateGhost()
        {
            if (_ghost) _ghost.transform.SetPositionAndRotation(GetPlacementPosition(), Quaternion.Euler(0f, _builderYaw, 0f));
        }

        private void UpdateVisual(int index)
        {
            if (index < 0 || index >= _gateVisuals.Count) return;
            var gate = GateAt(index);
            var gateTransform = _gateVisuals[index].transform;
            gateTransform.SetPositionAndRotation(gate.position, gate.Rotation);
            gateTransform.localScale = new Vector3(gate.width, gate.height, 1f);
        }

        private void RefreshMaterials()
        {
            int start = StartGateIndex, finish = FinishGateIndex;
            if (GateCount == 0 || (!IsRacing && !IsBuilderActive)) return;
            int next = IsRacing ? (NextGateIndex + GateCount - start) % GateCount : 0;
            int last = IsRacing ? (finish + GateCount - start) % GateCount : 0;
            for (int i = 0; i < _gateRenderers.Count; i++)
            {
                int order = (i + GateCount - start) % GateCount;
                var color = GateColor.Upcoming;
                if (IsBuilderActive && i == SelectedIndex) color = GateColor.Selected;
                else if (IsRacing && !RaceFinished && i == NextGateIndex) color = GateColor.Active;
                else if (GateAt(i).isPortal) color = GateColor.Portal;
                else if (i == finish) color = GateColor.Finish;
                else if (i == start) color = GateColor.Start;
                else if (IsRacing && ((RaceFinished && order <= last) || (RaceStarted && (next == 0 || order < next))))
                    color = GateColor.Passed;
                _gateRenderers[i].sharedMaterial = _gateMaterials[(int)color];
                if (!GateAt(i).isPortal && _portalApertures[i])
                {
                    _portalApertures[i].gameObject.SetActive(false);
                    Destroy(_portalApertures[i].sharedMaterial);
                    Destroy(_portalApertures[i].gameObject);
                    _portalApertures[i] = null;
                }
            }
            RebuildTrackVisual();
        }

        private void DestroyVisuals()
        {
            foreach (var aperture in _portalApertures)
                if (aperture) Destroy(aperture.sharedMaterial);
            _portalApertures.Clear();
            for (int i = 0; i < _portalCameras.Length; i++)
            {
                if (_portalCameras[i])
                {
                    WorldTiles.Instance?.UnregisterExtraCamera(_portalCameras[i]);
                    _portalCameras[i].targetTexture = null;
                    Destroy(_portalCameras[i].gameObject);
                }
                if (_portalViews[i])
                {
                    _portalViews[i].Release();
                    Destroy(_portalViews[i]);
                }
                _portalCameras[i] = null;
                _portalViews[i] = null;
            }
            if (_portalMesh) Destroy(_portalMesh);
            _portalMesh = null;
            if (_startMarker)
            {
                _startMarker.SetActive(false);
                Destroy(_startMarker);
            }
            if (_startMarkerMesh) Destroy(_startMarkerMesh);
            _startMarker = null;
            _startMarkerMesh = null;
            if (_trackObject)
            {
                _trackObject.SetActive(false);
                Destroy(_trackObject);
            }
            if (_trackMesh) Destroy(_trackMesh);
            if (_trackMaterial) Destroy(_trackMaterial);
            _trackObject = null;
            _trackMesh = null;
            _trackMaterial = null;
            if (_ghost)
            {
                _ghost.gameObject.SetActive(false);
                Destroy(_ghost.gameObject);
                _ghost = null;
            }
            foreach (var visual in _gateVisuals)
            {
                if (!visual) continue;
                visual.SetActive(false);
                Destroy(visual);
            }
            _gateVisuals.Clear();
            _gateRenderers.Clear();
        }

        private Vector3 MarkerPosition(int index)
        {
            var gate = GateAt(index);
            return gate.position + Vector3.up * (gate.height * 0.5f + 2f);
        }

        public bool TryGetTestStartMarkerWorldPos(out Vector3 pos)
        {
            bool visible = IsBuilderActive && !IsManagerOpen &&
                TestStartGateIndex >= 0 && TestStartGateIndex < GateCount;
            pos = visible ? MarkerPosition(TestStartGateIndex) : Vector3.zero;
            return visible;
        }

        private void UpdateStartMarker()
        {
            if (!TryGetTestStartMarkerWorldPos(out Vector3 position))
            {
                if (_startMarker) _startMarker.SetActive(false);
                return;
            }
            if (!_startMarker && _gateMaterials != null)
            {
                var vertices = new List<Vector3>();
                var indices = new List<int>();
                const int ringSteps = 16;
                for (int i = 0; i < ringSteps; i++)
                {
                    float angle = i * Mathf.PI * 2f / ringSteps;
                    AddBar(vertices, indices, new Vector3(Mathf.Cos(angle), 0.65f + Mathf.Sin(angle), 0f),
                        new Vector3(0.42f, 0.12f, 0.12f), roll: angle * Mathf.Rad2Deg + 90f);
                }
                AddBar(vertices, indices, new Vector3(-0.35f, -0.05f, 0f), new Vector3(1f, 0.18f, 0.18f), roll: -45f);
                AddBar(vertices, indices, new Vector3(0.35f, -0.05f, 0f), new Vector3(1f, 0.18f, 0.18f), roll: 45f);
                _startMarkerMesh = new Mesh { name = "Test start marker" };
                _startMarkerMesh.SetVertices(vertices);
                var colors = new Color32[vertices.Count];
                for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(255, 255, 255, 255);
                _startMarkerMesh.colors32 = colors;
                _startMarkerMesh.SetTriangles(indices, 0);
                var renderer = CreateVisual("Test start marker");
                renderer.GetComponent<MeshFilter>().sharedMesh = _startMarkerMesh;
                renderer.sharedMaterial = _gateMaterials[(int)GateColor.Finish];
                _startMarker = renderer.gameObject;
            }
            if (_startMarker)
            {
                _startMarker.SetActive(true);
                _startMarker.transform.SetPositionAndRotation(position, Quaternion.Euler(0f,
                    GateAt(TestStartGateIndex).yaw, 0f));
            }
        }

        private MeshRenderer CreatePortalAperture(Transform parent)
        {
            var shader = Shader.Find("Liftoff/PortalWindow");
            if (!shader) return null;
            if (!_portalMesh)
            {
                _portalMesh = new Mesh { name = "Portal opening" };
                _portalMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f), new Vector3(-0.5f, 0.5f, 0f),
                    new Vector3(0.5f, 0.5f, 0f), new Vector3(0.5f, -0.5f, 0f)
                };
                _portalMesh.uv = new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right };
                _portalMesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            }
            var aperture = CreateVisual("Portal opening");
            aperture.transform.SetParent(parent, false);
            aperture.GetComponent<MeshFilter>().sharedMesh = _portalMesh;
            aperture.sharedMaterial = new Material(shader);
            return aperture;
        }

        private void UpdatePortalViews()
        {
            var viewer = _camera ? _camera : Camera.main;
            bool canRender = viewer && GateCount >= 2 && _portalApertures.Count == GateCount;

            int first = -1, second = -1;
            float firstDistance = float.PositiveInfinity, secondDistance = float.PositiveInfinity;
            int finish = IsPointToPoint ? FinishGateIndex : -1;
            for (int i = 0; canRender && i < GateCount; i++)
            {
                var aperture = _portalApertures[i];
                if (!aperture) continue;
                aperture.sharedMaterial.SetFloat("_HasTex", 0f);
                float distance = (GateAt(i).position - viewer.transform.position).sqrMagnitude;
                if (i == finish || distance > 450f * 450f) continue;
                if (IsRacing && !RaceFinished && i == NextGateIndex) distance = -1f;
                if (distance < firstDistance)
                {
                    second = first;
                    secondDistance = firstDistance;
                    first = i;
                    firstDistance = distance;
                }
                else if (distance < secondDistance)
                {
                    second = i;
                    secondDistance = distance;
                }
            }
            if (second < 0) WorldTiles.Instance?.UnregisterExtraCamera(_portalCameras[1]);
            if (first < 0)
            {
                WorldTiles.Instance?.UnregisterExtraCamera(_portalCameras[0]);
                return;
            }
            foreach (var aperture in _portalApertures)
                if (aperture) aperture.enabled = false;
            try
            {
                RenderPortalView(viewer, first, 0);
                if (second >= 0) RenderPortalView(viewer, second, 1);
            }
            finally
            {
                foreach (var aperture in _portalApertures)
                    if (aperture) aperture.enabled = true;
            }
        }

        private void RenderPortalView(Camera viewer, int index, int slot)
        {
            if (!_portalCameras[slot])
            {
                var camera = new GameObject("Portal view").AddComponent<Camera>();
                camera.transform.SetParent(transform, false);
                camera.enabled = false;
                _portalCameras[slot] = camera;
            }

            var portal = _portalCameras[slot];
            int srcW = Mathf.Max(1, viewer.pixelWidth);
            int srcH = Mathf.Max(1, viewer.pixelHeight);
            float rtScale = Mathf.Min(1f, 1920f / Mathf.Max(srcW, srcH));
            int rtW = Mathf.Max(640, Mathf.RoundToInt(srcW * rtScale));
            int rtH = Mathf.Max(360, Mathf.RoundToInt(srcH * rtScale));
            if (_portalViews[slot] == null || _portalViews[slot].width != rtW || _portalViews[slot].height != rtH)
            {
                if (_portalViews[slot])
                {
                    portal.targetTexture = null;
                    _portalViews[slot].Release();
                    Destroy(_portalViews[slot]);
                }
                _portalViews[slot] = new RenderTexture(rtW, rtH, 24)
                {
                    name = "Portal view", filterMode = FilterMode.Bilinear, anisoLevel = 4,
                    useMipMap = false, autoGenerateMips = false
                };
            }
            WorldTiles.Instance?.RegisterExtraCamera(_portalCameras[slot]);
            portal.CopyFrom(viewer);
            portal.enabled = false;
            portal.targetTexture = _portalViews[slot];
            portal.rect = new Rect(0f, 0f, 1f, 1f);
            portal.aspect = viewer.aspect;
            portal.allowMSAA = false;
            PortalTransform(GateAt(index), GateAt((index + 1) % GateCount), viewer.transform.position, false, 1f,
                out Vector3 position, out Quaternion rotation);
            portal.transform.SetPositionAndRotation(position, rotation * viewer.transform.rotation);
            portal.Render();
            var material = _portalApertures[index].sharedMaterial;
            material.SetTexture("_MainTex", _portalViews[slot]);
            material.SetFloat("_HasTex", 1f);
        }

        private bool DrawTrackSegment(int index, int finish) =>
            GateCount >= 2 && index != finish && (IsBuilderActive || !GateAt(index).isPortal);

        private void RebuildTrackVisual()
        {
            bool visible = ShowFlightTrack && GateCount >= 2 && _gateVisuals.Count == GateCount &&
                (IsRacing || (IsBuilderActive && !IsManagerOpen));
            if (_trackObject) _trackObject.SetActive(visible);
            if (!visible) return;
            if (!_trackObject)
            {
                var shader = Shader.Find("Sprites/Default");
                if (!shader) return;
                var renderer = CreateVisual("Race flight track");
                _trackObject = renderer.gameObject;
                _trackMesh = new Mesh { name = "Race flight track", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                _trackMesh.MarkDynamic();
                _trackMaterial = new Material(shader);
                renderer.GetComponent<MeshFilter>().sharedMesh = _trackMesh;
                renderer.sharedMaterial = _trackMaterial;
            }
            BuildTrackMesh(_trackMesh);
        }

        private void BuildTrackMesh(Mesh mesh)
        {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            var colors = new List<Color>();
            int finish = IsPointToPoint ? FinishGateIndex : -1;
            for (int i = 0; i < GateCount; i++)
            {
                if (!DrawTrackSegment(i, finish)) continue;
                int next = (i + 1) % GateCount;
                var from = GateAt(i);
                var to = GateAt(next);
                Vector3 delta = to.position - from.position;
                float distance = delta.magnitude;
                if (distance < 0.01f) continue;
                bool portal = from.isPortal;
                Color color;
                float width;
                if (IsRacing)
                {
                    bool active = !RaceFinished && (i == NextGateIndex || next == NextGateIndex);
                    color = active ? new Color(0.2f, 1f, 0.94f, 0.416f) : new Color(0.36f, 0.8f, 1f, 0.182f);
                    width = active ? 0.0715f : 0.039f;
                }
                else
                {
                    bool selected = i == SelectedIndex || next == SelectedIndex;
                    color = portal ? new Color(0.74f, 0.28f, 1f, 0.48f) :
                        selected ? new Color(1f, 0.55f, 0.16f, 0.9f) : new Color(0.36f, 0.8f, 1f, 0.6f);
                    width = portal ? 0.08f : selected ? 0.22f : 0.13f;
                }
                Vector3 firstTangent = TrackTangent(from, delta, distance);
                Vector3 lastTangent = TrackTangent(to, delta, distance);
                int steps = Mathf.Clamp(Mathf.CeilToInt(distance / 3f), 8, 120);
                Vector3 previous = from.position;
                for (int step = 1; step <= steps; step++)
                {
                    float t = step / (float)steps;
                    Vector3 current = from.position + delta * (t * t * (3f - 2f * t)) +
                        firstTangent * (t * (1f - t) * (1f - t)) -
                        lastTangent * (t * t * (1f - t));
                    if (!portal || step % 2 == 1)
                    {
                        Vector3 forward = (current - previous).normalized;
                        Vector3 side = Vector3.Cross(Vector3.up, forward).normalized;
                        if (side == Vector3.zero) side = Vector3.right;
                        Vector3 up = Vector3.Cross(forward, side).normalized;
                        AddTrackRibbon(vertices, indices, colors, previous, current, side * width, color);
                        if (IsBuilderActive)
                            AddTrackRibbon(vertices, indices, colors, previous, current, up * width, color);
                        if (IsBuilderActive && !portal && step % 6 == 3)
                        {
                            Vector3 tail = current - forward * 1.7f;
                            AddTrackRibbon(vertices, indices, colors, tail + side * 0.72f, current, up * width, color);
                            AddTrackRibbon(vertices, indices, colors, tail - side * 0.72f, current, up * width, color);
                        }
                    }
                    previous = current;
                }
            }
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(indices, 0);
        }

        private static Vector3 TrackTangent(RaceGateData gate, Vector3 delta, float distance)
        {
            Vector3 forward = gate.Rotation * Vector3.forward;
            return forward * (Vector3.Dot(forward, delta) < 0f ? -distance : distance) * 0.6f;
        }

        private static void AddTrackRibbon(List<Vector3> vertices, List<int> indices, List<Color> colors,
            Vector3 from, Vector3 to, Vector3 offset, Color color)
        {
            int first = vertices.Count;
            vertices.Add(from - offset);
            vertices.Add(from + offset);
            vertices.Add(to + offset);
            vertices.Add(to - offset);
            indices.Add(first);
            indices.Add(first + 1);
            indices.Add(first + 2);
            indices.Add(first);
            indices.Add(first + 2);
            indices.Add(first + 3);
            for (int i = 0; i < 4; i++) colors.Add(color);
        }

        [System.Diagnostics.Conditional("UNITY_ASSERTIONS")]
        private void AssertPortalAndTrack()
        {
            var entry = new RaceGateData { yaw = 30f, isPortal = true };
            var exit = new RaceGateData { position = new Vector3(9f, 4f, 20f), yaw = 120f };
            Vector3 offset = new Vector3(2f, -1f, 0f);
            foreach (float sign in new[] { 1f, -1f })
            {
                Vector3 center = entry.position + entry.Rotation * offset;
                Vector3 travel = entry.Rotation * (Vector3.forward * sign);
                bool crossed = TryCrossGate(entry, center - travel, center + travel, out float fraction, out float crossingSign);
                Debug.Assert(crossed && crossingSign == sign && Mathf.Approximately(fraction, 0.5f),
                    "Portal crossing detects the direction through the entry");
                PortalTransform(entry, exit, center, true, crossingSign, out var destination, out var rotation);
                Vector3 outgoing = exit.Rotation * (Vector3.forward * sign);
                Debug.Assert(Vector3.Distance(destination, exit.position + exit.Rotation * offset + outgoing * 1.5f) < 0.001f &&
                    Vector3.Distance(rotation * travel, outgoing) < 0.001f,
                    "Right-angle portal preserves lateral offset and exits along the rotated velocity");
            }
            var wideEntry = new RaceGateData { width = 12f, height = 8f, yaw = 30f, pitch = 25f, isPortal = true };
            var narrowExit = new RaceGateData { position = new Vector3(160f, 5f, 40f), width = 6f, height = 4f, yaw = 120f, pitch = -40f };
            Vector3 scaledPoint = wideEntry.position + wideEntry.Rotation * new Vector3(4f, -2f, 0f);
            PortalTransform(wideEntry, narrowExit, scaledPoint, true, 1f, out var scaledDest, out _);
            Vector3 expectedScaled = narrowExit.position + narrowExit.Rotation * new Vector3(2f, -1f, 1.5f);
            Debug.Assert(Vector3.Distance(scaledDest, expectedScaled) < 0.001f,
                "Portal crossing scales lateral offset proportionally between different-sized gates");
            PortalTransform(wideEntry, narrowExit, scaledPoint, false, 1f, out var viewDest, out _);
            Vector3 expectedUnscaled = narrowExit.position + narrowExit.Rotation * new Vector3(4f, -2f, 0f);
            Debug.Assert(Vector3.Distance(viewDest, expectedUnscaled) < 0.001f,
                "Portal camera view remains unscaled");
            Vector3 corner = wideEntry.position + wideEntry.Rotation * new Vector3(6f, -4f, 0f);
            PortalTransform(wideEntry, narrowExit, corner, true, -1f, out var reverseDest, out _);
            Debug.Assert(Vector3.Distance(reverseDest, narrowExit.position + narrowExit.Rotation * new Vector3(2.52f, -1.68f, -1.5f)) < 0.001f,
                "Reverse crossing clamps both axes at a pitched exit beyond the collider radius");
            Debug.Assert(LastGatesStart(5, 8, 2, 1) == 5 && LastGatesStart(10, 8, 6, 1) == 6,
                "Last-gates test start follows course order and clamps to the finish span");

            _course = new RaceCourseData();
            _course.gates.AddRange(new[] { entry, exit, new RaceGateData { position = new Vector3(9f, 4f, 0f) } });
            Debug.Assert(EnsureVisualAssets() && _gateMesh.vertexCount == 6 * 8 && _flightGateMesh.vertexCount == 4 * 8,
                "Only the Builder gate includes the two chevron bars");
            var track = new Mesh();
            Mode = RaceMode.Builder;
            Debug.Assert(DrawTrackSegment(0, 1) && !DrawTrackSegment(1, 1) && DrawTrackSegment(2, 1),
                "Builder track shows two segments, including the portal route");
            // Eight steps per segment, four dashed portal steps and one arrow per solid Builder segment.
            BuildTrackMesh(track);
            Debug.Assert(track.vertexCount == (4 + 2 * (8 + 1)) * 8, "Builder track keeps its arrows");
            Mode = RaceMode.Racing;
            Debug.Assert(!DrawTrackSegment(0, 1) && !DrawTrackSegment(1, 1) && DrawTrackSegment(2, 1),
                "Flight track excludes both the portal route and the Point-to-Point finish departure");
            NextGateIndex = 0;
            BuildTrackMesh(track);
            const int segmentVertices = 8 * 4;
            Debug.Assert(track.vertexCount == 2 * segmentVertices, "Flight track uses a single ribbon and omits arrows");
            var vertices = track.vertices;
            var colors = track.colors;
            Debug.Assert(Mathf.Abs(Vector3.Distance(vertices[0], vertices[1]) - 2f * 0.039f) < 0.001f &&
                Mathf.Approximately(colors[0].a, 0.182f), "Subtle inactive flight track");
            Debug.Assert(Mathf.Abs(Vector3.Distance(vertices[segmentVertices], vertices[segmentVertices + 1]) - 2f * 0.0715f) < 0.001f &&
                Mathf.Approximately(colors[segmentVertices].a, 0.416f), "Subtle active flight track");
            Destroy(track);
            entry.isStart = true;
            exit.isFinish = true;
            _startGate = 0;
            _finishGate = 1;
            ResetRaceProgress();
            AdvanceThroughPortal(0f);
            Debug.Assert(RaceFinished && NextGateIndex == 0, "Portal exit counts as a Point-to-Point finish");
            IsTestFlight = true;
            _startGate = _finishGate;
            ResetRaceProgress();
            AdvanceRace(0f);
            Debug.Assert(RaceFinished, "Test flight can start and finish at the Point-to-Point finish gate");
            IsTestFlight = false;
            exit.isFinish = false;
            entry.isFinish = true;
            _startGate = _finishGate = 0;
            ResetRaceProgress();
            AdvanceThroughPortal(0f);
            Debug.Assert(RaceStarted && CurrentLap == 1 && NextGateIndex == 2, "Lap starts at a portal");
            AdvanceRace(0f);
            LapElapsed = 3f;
            AdvanceThroughPortal(0f);
            Debug.Assert(CurrentLap == 2 && NextGateIndex == 2, "Lap finish portal completes the lap and consumes the exit");
            _pendingBest = null;
            _saveBestQueued = false;
            _course = null;
            Mode = RaceMode.Off;
            RaceStarted = RaceFinished = false;
            NextGateIndex = -1;
            CurrentLap = 0;
            _notice = null;
            _noticeUntil = 0f;
        }

        private bool EnsureVisualAssets()
        {
            if (_gateMesh) return true;
            var shader = Shader.Find("Unlit/Color");
            if (!shader) shader = Shader.Find("Sprites/Default");
            if (!shader) { Notice("Race gate shader unavailable"); return false; }
            _gateMaterials = new[]
            {
                new Material(shader) { color = new Color(1f, 0.82f, 0.18f) },
                new Material(shader) { color = new Color(0.15f, 1f, 0.78f) },
                new Material(shader) { color = new Color(0.75f, 0.9f, 1f) },
                new Material(shader) { color = new Color(0.42f, 0.48f, 0.54f) },
                new Material(shader) { color = new Color(0.25f, 1f, 0.55f, 1f) },
                new Material(shader) { color = new Color(1f, 0.45f, 0.08f, 1f) },
                new Material(shader) { color = new Color(0.68f, 0.35f, 1f) }
            };

            var ghostShader = Shader.Find("Sprites/Default");
            if (!ghostShader) ghostShader = Shader.Find("Unlit/Transparent");
            if (ghostShader) _ghostMaterial = new Material(ghostShader) { color = new Color(0.35f, 0.92f, 1f, 0.42f) };

            var vertices = new List<Vector3>(48);
            var indices = new List<int>(216);
            AddBar(vertices, indices, new Vector3(-0.525f, 0f, 0f), new Vector3(0.05f, 1f, 0.35f));
            AddBar(vertices, indices, new Vector3(0.525f, 0f, 0f), new Vector3(0.05f, 1f, 0.35f));
            AddBar(vertices, indices, new Vector3(0f, -0.525f, 0f), new Vector3(1.1f, 0.05f, 0.35f));
            AddBar(vertices, indices, new Vector3(0f, 0.525f, 0f), new Vector3(1.1f, 0.05f, 0.35f));
            _flightGateMesh = GateMesh("Flight gate frame");
            AddBar(vertices, indices, new Vector3(-0.06f, 0.56f, 0.36f), new Vector3(0.39f, 0.04f, 0.13f), -72f);
            AddBar(vertices, indices, new Vector3(0.06f, 0.56f, 0.36f), new Vector3(0.39f, 0.04f, 0.13f), 72f);
            _gateMesh = GateMesh("Race gate frame");
            return true;

            Mesh GateMesh(string label)
            {
                var mesh = new Mesh { name = label };
                var colors = new Color32[vertices.Count];
                for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(255, 255, 255, 255);
                mesh.SetVertices(vertices);
                mesh.colors32 = colors;
                mesh.SetTriangles(indices, 0);
                return mesh;
            }
        }

        private static readonly int[] CubeTriangles =
        {
            0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 4, 2, 2, 4, 6,
            1, 3, 5, 3, 7, 5, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7
        };

        private static void AddBar(List<Vector3> vertices, List<int> indices, Vector3 center, Vector3 size, float yaw = 0f, float roll = 0f)
        {
            int offset = vertices.Count;
            var rotation = Quaternion.Euler(0f, yaw, roll);
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, (i >> 2) - 0.5f);
                vertices.Add(center + rotation * Vector3.Scale(corner, size));
            }
            foreach (int index in CubeTriangles) indices.Add(offset + index);
        }
    }
}
