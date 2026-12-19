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
        public int CurrentLap { get; private set; }
        public int NextGateIndex { get; private set; } = -1;
        public float LapElapsed { get; private set; }
        public float LastLapSeconds { get; private set; }
        public float TotalRaceSeconds { get; private set; }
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

        private enum GateColor { Finish, Active, Upcoming, Passed, Start, Selected }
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
        }

        private void OnDestroy()
        {
            if (Instance != this) return;
            ExitBuilder();
            StopRace();
            FlushBest();
            DestroyVisuals();
            if (_gateMesh) Destroy(_gateMesh);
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

        public void EnterBuilder()
        {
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
            _restoreGoggles = flightCamera && (flightCamera.GogglesOn || FlightCamera.AutoGogglesPending);
            FlightCamera.AutoGogglesPending = false;
            flightCamera?.GogglesOff();
            Mode = RaceMode.Builder;
            IsManagerOpen = true;
            Revision++;
            SetBuilderCamera();
            if (restoredPose) WorldTiles.Instance?.SnapGroundCameraTo(_builderPosition);
        }

        public void ExitBuilder()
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
            _camera = null;
            DestroyVisuals();
        }

        public void ExitBuilderToPause()
        {
            ExitBuilder();
            HomeMenu.SetPaused(true);
        }

        public void ToggleBuilder()
        {
            if (IsBuilderActive) ExitBuilder();
            else EnterBuilder();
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
            _course = race;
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
            _course = race;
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
                    isStart = gate.isStart, isFinish = gate.isFinish, isStartFinish = gate.isStartFinish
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

        public void StartRace()
        {
            if (KeyPrompt.Active) return;
            if (HomeMenu.ReturnToAnchorForRace(RaceMode.Racing)) return;
            if (IsRacing) { RestartRace(); return; }
            EnsureCourse();
            if (GateCount < 2 && !IsBuilderActive)
            {
                var runnable = _racePlace?.races.Find(race => race.gates.Count >= 2);
                if (runnable != null) SelectRace(runnable.id);
            }
            if (GateCount < 2) { Notice("Place at least two gates"); return; }
            ExitBuilder();
            _camera = Camera.main;
            _startGate = StartGateIndex;
            _finishGate = FinishGateIndex;
            Mode = RaceMode.Racing;
            PositionDroneAtRaceStart();
            RestartRace(false);
            RebuildVisuals();
        }

        public void RestartRace() => RestartRace(true);

        private void RestartRace(bool resetDrone)
        {
            if (!IsRacing) return;
            if (resetDrone)
            {
                _startGate = StartGateIndex;
                _finishGate = FinishGateIndex;
                PositionDroneAtRaceStart();
            }
            ResetRaceProgress();
            _hasPreviousPose = false;
            RefreshMaterials();
            Notice("Fly through the start gate");
        }

        private void PositionDroneAtRaceStart()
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
            if (!IsBuilderActive || IsManagerOpen || !_camera) return;
            SetBuilderCamera();
            UpdateGhost();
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
            if (!pointerInPanel && _draggingGate == null)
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

            if (_draggingGate != null)
            {
                SetBuilderCamera();
                _targetDragDistance = Mathf.Clamp(_targetDragDistance *
                    Mathf.Pow(1.15f, Input.mouseScrollDelta.y), 0.1f, 100000f);
                _dragDistance = Mathf.Lerp(_dragDistance, _targetDragDistance, 1f - Mathf.Exp(-16f * Time.unscaledDeltaTime));
                Ray ray = _camera.ScreenPointToRay(Input.mousePosition);
                _draggingGate.position = PointAtDepth(ray, _camera.transform.forward, _builderPosition, _dragDistance) + _grabOffset;
                UpdateVisual(SelectedIndex);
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
            if (_draggingGate == null) return;
            bool moved = _draggingGate.position != _dragStartPosition;
            _draggingGate = null;
            if (moved) CourseEdited(false);
        }

        private void UpdateRace()
        {
            var link = Link.Instance;
            if (!link || !link.Spawned)
            {
                _hasPreviousPose = false;
                return;
            }

            if (RaceStarted)
            {
                LapElapsed += Time.unscaledDeltaTime;
                TotalRaceSeconds += Time.unscaledDeltaTime;
            }

            var pose = link.Latest;
            if (_hasPreviousPose && pose.Time == _previousPoseTime) return;
            // Link discards pose interpolation across teleports of this size.
            if (_hasPreviousPose && (pose.Pos - _previousPose).sqrMagnitude <= 25f * 25f &&
                TryCrossGate(GateAt(NextGateIndex), _previousPose, pose.Pos, out float fraction))
            {
                float afterCrossing = Mathf.Clamp((float)((pose.Time - _previousPoseTime) * (1f - fraction)), 0f,
                    Time.unscaledDeltaTime);
                AdvanceRace(afterCrossing);
            }
            _previousPose = pose.Pos;
            _previousPoseTime = pose.Time;
            _hasPreviousPose = true;
        }

        private void AdvanceRace(float afterCrossing)
        {
            if (!RaceStarted)
            {
                _awaitingArrivalLink = false;
                ResetRaceProgress();
                RaceStarted = true;
                TotalRaceSeconds = LapElapsed = afterCrossing;
                _noticeUntil = 0f;
            }
            else if (NextGateIndex == _finishGate)
            {
                LastLapSeconds = Mathf.Max(0f, LapElapsed - afterCrossing);
                bool best = LastLapSeconds > 0f && (BestLapSeconds <= 0f || LastLapSeconds < BestLapSeconds);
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
                    return;
                }

                CurrentLap++;
                LapElapsed = afterCrossing;
                Notice(best ? "New best lap" : "Lap complete");
            }

            NextGateIndex = (NextGateIndex + 1) % GateCount;
            RefreshMaterials();
        }

        internal static bool TryCrossGate(RaceGateData gate, Vector3 from, Vector3 to, out float fraction)
        {
            Quaternion inverse = Quaternion.Inverse(gate.Rotation);
            Vector3 start = inverse * (from - gate.position);
            Vector3 end = inverse * (to - gate.position);
            fraction = 0f;
            if (!(start.z < 0f && end.z >= 0f) && !(start.z > 0f && end.z <= 0f)) return false;
            fraction = start.z / (start.z - end.z);
            Vector3 point = Vector3.LerpUnclamped(start, end, fraction);
            return Mathf.Abs(point.x) <= gate.width * 0.5f + CrossingMargin &&
                Mathf.Abs(point.y) <= gate.height * 0.5f + CrossingMargin;
        }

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
            _course.gates.RemoveAt(SelectedIndex);
            _course.gates.Insert(index, gate);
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

        public void DuplicateSelected()
        {
            var gate = SelectedGate;
            if (gate == null) return;
            _course.gates.Insert(SelectedIndex + 1, new RaceGateData
            {
                position = gate.position + gate.Rotation * Vector3.forward * 3f,
                yaw = gate.yaw, pitch = gate.pitch, width = gate.width, height = gate.height
            });
            SelectedIndex++;
            CourseEdited(true);
        }

        public void DeleteSelected()
        {
            if (SelectedGate == null) return;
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
                RefreshMaterials();
            }
        }

        private void RebuildVisuals()
        {
            DestroyVisuals();
            if (!EnsureVisualAssets()) return;
            for (int i = 0; i < GateCount; i++)
            {
                var renderer = CreateVisual("Race gate");
                _gateVisuals.Add(renderer.gameObject);
                _gateRenderers.Add(renderer);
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
        }

        private MeshRenderer CreateVisual(string label)
        {
            var visual = new GameObject(label);
            visual.transform.SetParent(transform, false);
            visual.AddComponent<MeshFilter>().sharedMesh = _gateMesh;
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
            int next = IsRacing ? (NextGateIndex + GateCount - start) % GateCount : 0;
            int last = IsRacing ? (finish + GateCount - start) % GateCount : 0;
            for (int i = 0; i < _gateRenderers.Count; i++)
            {
                int order = (i + GateCount - start) % GateCount;
                var color = GateColor.Upcoming;
                if (IsBuilderActive && i == SelectedIndex) color = GateColor.Selected;
                else if (IsRacing && !RaceFinished && i == NextGateIndex) color = GateColor.Active;
                else if (i == finish) color = GateColor.Finish;
                else if (i == start) color = GateColor.Start;
                else if (IsRacing && ((RaceFinished && order <= last) || (RaceStarted && (next == 0 || order < next))))
                    color = GateColor.Passed;
                _gateRenderers[i].sharedMaterial = _gateMaterials[(int)color];
            }
        }

        private void DestroyVisuals()
        {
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
                new Material(shader) { color = new Color(1f, 0.45f, 0.08f, 1f) }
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
            AddBar(vertices, indices, new Vector3(-0.06f, 0.56f, 0.36f), new Vector3(0.39f, 0.04f, 0.13f), -72f);
            AddBar(vertices, indices, new Vector3(0.06f, 0.56f, 0.36f), new Vector3(0.39f, 0.04f, 0.13f), 72f);
            _gateMesh = new Mesh { name = "Race gate frame" };
            var colors = new Color32[vertices.Count];
            for (int i = 0; i < colors.Length; i++) colors[i] = new Color32(255, 255, 255, 255);
            _gateMesh.SetVertices(vertices);
            _gateMesh.colors32 = colors;
            _gateMesh.SetTriangles(indices, 0);
            return true;
        }

        private static readonly int[] CubeTriangles =
        {
            0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 4, 2, 2, 4, 6,
            1, 3, 5, 3, 7, 5, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7
        };

        private static void AddBar(List<Vector3> vertices, List<int> indices, Vector3 center, Vector3 size, float yaw = 0f)
        {
            int offset = vertices.Count;
            var rotation = Quaternion.Euler(0f, yaw, 0f);
            for (int i = 0; i < 8; i++)
            {
                var corner = new Vector3((i & 1) - 0.5f, ((i >> 1) & 1) - 0.5f, (i >> 2) - 0.5f);
                vertices.Add(center + rotation * Vector3.Scale(corner, size));
            }
            foreach (int index in CubeTriangles) indices.Add(offset + index);
        }
    }
}
