using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Home screen: shown after the key prompt and reopened from the pause menu. Big place cards (cache and
    /// snapshot stats read off the main thread when Home opens), a map picker for new places and settings.
    /// Behind it the camera orbits the Cesium globe with a small procedural drone; while Home is open the world
    /// samples no ground and streams no colliders (WorldStream, WorldTiles and FlightCamera check Open).
    /// </summary>
    internal sealed class HomeMenu : MonoBehaviour
    {
        internal enum AppMode { Home, Flight }
        internal static AppMode Mode = AppMode.Home;
        internal static bool Open
        {
            get => Mode == AppMode.Home;
            set
            {
                if (value) CloseGraphicsDebug();
                if (value && !Open) PlaceThumbnailStore.Instance?.CancelPending();
                Mode = value ? AppMode.Home : AppMode.Flight;
            }
        }
        internal static bool Paused { get; private set; }
        internal bool QuitRequestedForTour { get; private set; }
        internal void ResetQuitRequestedForTour() => QuitRequestedForTour = false;
        internal void RequestQuit()
        {
            if (UiTourRunner.Active) { QuitRequestedForTour = true; return; }
            Application.Quit();
        }
        internal bool SettingsOpenForTour => _settingsOpen;
        internal int ConfirmRemoveForTour => _confirmRemove;
        internal bool MoonPanelOpenForTour => _moonPanel;
        internal bool PickerOpenForTour => _picker;
        internal bool PickerIsSatelliteForTour => _map != null && _map.IsSatellite;
        internal bool PreviewOpenForTour => _previewRecentIndex >= 0;
        internal int PreviewRecentIndexForTour => _previewRecentIndex;
        internal bool PreviewHasPinOffsetForTour => PreviewOpenForTour && PreviewOffsetMetersForTour >= 1f;
        internal float PreviewOffsetMetersForTour => PreviewOpenForTour ? _previewMap.PreviewOffsetMeters : 0f;
        internal bool PreviewVisibleTilesLoadedForTour => PreviewOpenForTour && _previewMap.PreviewVisibleTilesLoadedForTour;
        internal Rect PreviewAreaRectForTour => PreviewOpenForTour ? _previewMap.PreviewAreaRectForTour : new Rect();
        internal string PreviewSelectedRaceIdForTour => _previewRace >= 0 ? _previewRaces[_previewRace].Id : null;
        internal int PreviewRaceCountForTour => _previewRaces.Length;
        internal Rect PreviewViewportForTour { get; private set; }
        internal void ScrollPreviewByForTour(float logicalDelta) => _previewScroll.y = Mathf.Max(0f, _previewScroll.y + logicalDelta);
        internal int PauseTabForTour => _pauseTab;
        internal int SelectedThumbnailRowForTour => _selected;
        internal void SelectNextPlaceForTour() => MoveSelection(1, _sortedPlaces.Count + 1);
        internal int FirstVisiblePlaceRecentIndexForTour => _sortedPlaces.Count > 0 ? _sortedPlaces[0] : -1;
        internal void ScrollMoonCardIntoViewForTour() { _scroll.y = Mathf.Max(0f, ((PlaceController.Instance ? PlaceController.Instance.RecentCount : 0) + 1) * Row); }
        internal void ScrollTrackedPlaceIntoViewForTour(int recentIndex)
        {
            int row = _sortedPlaces.IndexOf(recentIndex);
            if (row >= 0) _scroll.y = row * Row;
        }
        internal void ScrollTopForTour() { _scroll = Vector2.zero; }
        private static bool _resumeGoggles;
        internal static void ClearPause() { Paused = false; _resumeGoggles = false; }
        /// <summary>True while a Home text field has the keyboard.</summary>
        internal static bool Typing;

        internal const int GlobeLayer = 30;
        private static readonly Color Accent = new Color(0.20f, 0.62f, 1f, 1f);

        private int _selected, _confirmRemove = -1;
        private int _pauseTab;
        private static bool _graphicsDebugOpen;
        private static Vector2 _graphicsDebugScroll;
        private static Rect _graphicsDebugRect;
        private static bool _graphicsDebugCaptured;
        private static int _graphicsDebugHotControl;

        internal static bool GraphicsDebugVisible => _graphicsDebugOpen && !Open &&
            !(WorldTiles.Instance && WorldTiles.Instance.IsMoon) &&
            !(RaceController.Instance && RaceController.Instance.IsBuilderActive) &&
            !ViewerBoot.IsQuitting && !KeyPrompt.Active;

        internal static bool GraphicsDebugOwnsPointer => _graphicsDebugCaptured ||
            (_graphicsDebugHotControl != 0 && GUIUtility.hotControl == _graphicsDebugHotControl);

        internal static bool PointerInGraphicsDebug(Vector2 screenPos) => GraphicsDebugVisible &&
            _graphicsDebugRect.Contains(new Vector2(screenPos.x, Screen.height - screenPos.y) / ViewerUi.Scale);

        internal static void CloseGraphicsDebug()
        {
            _graphicsDebugOpen = false;
            ClearGraphicsPointer();
        }

        private static void ClearGraphicsPointer()
        {
            ReleaseGraphicsPointer();
            _graphicsDebugRect = Rect.zero;
        }

        private static void ReleaseGraphicsPointer()
        {
            if (_graphicsDebugHotControl != 0 && GUIUtility.hotControl == _graphicsDebugHotControl)
                GUIUtility.hotControl = 0;
            _graphicsDebugHotControl = 0;
            _graphicsDebugCaptured = false;
        }

        private string _pausePlaceLabel, _pausePlaceName = "";
        private bool _picker, _keyWasRequired, _wasOpen, _scrollToSelected, _settingsOpen;
        private bool _moonPanel, _changeMoonToken;
        private static HomeMenu _shiftedFlight;
        private bool _restorePlaceSnapshots;
        private double _shiftedLat, _shiftedLon;
        private RaceMode _raceAfterAnchorReturn;
        private string _moonTokenInput = "", _moonError = "";
        private Vector2 _moonScroll, _pauseScroll;
        private Rect _tourPlaceClip;
        private Vector2 _scroll;
        private Vector2 _thumbnailMouse;
        private bool _pointerChoosesThumbnail;
        private int _thumbnailHoverRow = -1;
        private Vector2 _settingsScroll;
        private MapPicker _map, _previewMap;
        private int _previewRecentIndex = -1, _previewRace = -1;
        private double _previewLat, _previewLon;
        private string _previewLabel, _previewVisited;
        private Vector2 _previewScroll;
        private RaceSummary[] _previewRaces = Array.Empty<RaceSummary>();
        private string[] _previewRaceDetails = Array.Empty<string>();
        private (double Lat, double Lon)[][] _previewRacePoints;
        private float _globeShift, _nextCacheRefresh;
        private string _cacheSummary = "Tile cache · 0 MB on disk";
        private long _totalCacheBytes = -1;
        private PlaceCacheInfo[] _placeCacheInfo = new PlaceCacheInfo[0];
        private List<int> _sortedPlaces = new List<int>();
        private static readonly string[] SortLabels = { "Favorites", "Recent", "A-Z" };
        private static readonly string[] PauseTabs = { "Flight", "Environment" };
        private static readonly string[] PauseTabIds = { "pause.tab.flight", "pause.tab.environment" };
        private static readonly string[] DetailLabels = { "Slow", "Balanced", "High detail" };
        private static readonly (string key, string description)[] PauseHotkeys =
        {
            ("Esc", "Pause / Menu"),
            ("R", "Reset drone"),
            ("T", "Turtle recovery"),
            ("P", "Toggle propellers"),
            ("B", "Race builder"),
            ("↑ / ↓", "Camera tilt (±5°)"),
            ("G", "Toggle goggles"),
            ("L / U", "Link / Unlink Liftoff"),
            ("F5", "Reload tileset"),
        };
        private static readonly string[] SkyLabels = { "Clear", "Partly Cloudy", "Overcast", "Hazy" };
        private static readonly string[] TimeLabels = { "Dawn", "Day", "Golden", "Dusk", "Night" };
        private static int _shownMinute = -1;
        private static string _clockText;
        private struct GraphicsValue
        {
            private int _shown;
            public string Text;
            public void Refresh(float value, int scale = 100, string format = "0.00")
            {
                int next = Mathf.RoundToInt(value * scale);
                if (Text != null && next == _shown) return;
                _shown = next;
                Text = (next / (float)scale).ToString(format, CultureInfo.InvariantCulture);
            }
        }

        private static GraphicsValue _aoIntensity, _aoRadius, _bloomIntensity, _bloomThreshold;
        private static GraphicsValue _exposure, _sharpness, _contrast, _saturation;

        // ---------- cards (strings rebuilt only when the list or the stats change) ----------

        private struct PlaceStats { public double Lat, Lon; public bool Found; public int Listed, Cached; public long Bytes; }
        private volatile PlaceStats[] _stats;
        private readonly object _statsGate = new object();
        private int _statsGeneration, _cacheClearedPending;
        private PlaceStats[] _statsShown;
        private bool _cacheOn, _cacheShown;
        private string[] _cardName = new string[0], _cardInlineMeta = new string[0], _cardMeta = new string[0], _cardVisited = new string[0];
        private string[] _labelsShown = new string[0];
        private Texture2D[] _cardThumbnails;
        private static readonly GUIContent Measure = new GUIContent();

        private bool _moonTokenShown;
        private string _moonBadge = "Token needed";
        private int _moonBadgeKind = 2;
        private float _moonBadgeW = -1f;

        // ---------- globe backdrop ----------

        private Camera _cam, _globeCamera;
        private Light _homeSun;
        private bool _globe;
        private CameraClearFlags _clear;
        private Color _bg;
        private float _near, _far, _fov;
        private int _cullingMask;
        private Transform _globeRoot, _earth, _drone;
        private float _globeAngle;
        private int _globeHoveredPlace = -1;
        private Mesh _globePinMesh;
        private Material _globePinMaterial, _globeFavoriteMaterial;
        private (double lat, double lon, bool favorite, Transform marker)[] _globePins =
            Array.Empty<(double, double, bool, Transform)>();
        private Rect[] _globePinHits = Array.Empty<Rect>();
        private readonly List<Rect> _globePinLabels = new List<Rect>();
        private Transform[] _props;
        private Mesh _earthMesh, _starsMesh;
        private Material[] _materials;
        private Material _earthMaterial, _starMaterial, _rimMaterial;

        private void Awake()
        {
            _map = new MapPicker(this);
            _previewMap = new MapPicker(this);
        }

        private void Update()
        {
            if (_graphicsDebugOpen && WorldTiles.Instance && WorldTiles.Instance.IsMoon) CloseGraphicsDebug();
            if (_graphicsDebugRect.width > 0f && !GraphicsDebugVisible) ClearGraphicsPointer();
            if (ViewerBoot.IsQuitting) return;
            if (KeyPrompt.Active) { _keyWasRequired = true; Open = false; }
            else if (_keyWasRequired) { _keyWasRequired = false; Open = true; }

            var link = Link.Instance;
            if (Open && link && link.LinkRequested) Open = false;   // linking (L, self-test) always returns to the flight view
            bool typing = KeyPrompt.Active || Typing;
            if (!typing && Input.GetKeyDown(KeyCode.Escape))
            {
                var race = RaceController.Instance;
                bool builderHandlesEscape = !Open && !Paused && race && race.IsBuilderActive;
                if (!builderHandlesEscape)
                {
                    if (!Open) SetPaused(!Paused);
                    else if (_picker) ClosePicker();
                    else if (_moonPanel) CloseMoonPanel();
                    else if (_confirmRemove >= 0) _confirmRemove = -1;
                    else if (PreviewOpenForTour) ClosePreview();
                }
            }

            if (Open != _wasOpen) { _wasOpen = Open; if (Open) OnOpened(); else OnClosed(); }
            var world = WorldTiles.Instance;
            var currentPlace = PlaceController.Instance;
            if (_shiftedFlight == this && (!world || world.IsMoon || !world.Georeference || !currentPlace ||
                Math.Abs(currentPlace.CurrentLat - _previewLat) > 1e-7 ||
                Math.Abs(MapPicker.WrapLon(currentPlace.CurrentLon - _previewLon)) > 1e-7 ||
                Math.Abs(world.Georeference.latitude - _shiftedLat) > 1e-7 ||
                Math.Abs(MapPicker.WrapLon(world.Georeference.longitude - _shiftedLon)) > 1e-7))
                EndShiftedFlight();
            if (!Open)
            {
                if (Paused || GraphicsDebugVisible) RefreshGraphicsText();
                if (Paused) RefreshPauseText();
                else if (_raceAfterAnchorReturn != RaceMode.Off && world && !world.PlaceLoadPending)
                {
                    var race = RaceController.Instance;
                    if (_raceAfterAnchorReturn == RaceMode.Builder)
                    {
                        _raceAfterAnchorReturn = RaceMode.Off;
                        race?.EnterBuilder();
                    }
                    else if (world.FirstLocalGroundAt >= 0f)
                    {
                        _raceAfterAnchorReturn = RaceMode.Off;
                        race?.StartRace();
                    }
                }
                return;
            }

            if (Interlocked.Exchange(ref _cacheClearedPending, 0) != 0)
            {
                ResearchTileCacheHost.RequestDiskRefresh();
                RequestStats();
                _nextCacheRefresh = 0f;
            }
            if (_cacheOn != ResearchTileCacheHost.Enabled) RequestStats();
            RefreshCards();
            if (_cardThumbnails == null)
            {
                var places = PlaceController.Instance;
                _cardThumbnails = new Texture2D[places ? places.RecentCount : 0];
                for (int i = 0; i < _cardThumbnails.Length; i++)
                    _cardThumbnails[i] = PlaceThumbnailStore.GetThumbnail(places.RecentLat(i), places.RecentLon(i));
            }
            RefreshCacheSizes();
            if (_picker) { _map.Tick(); return; }
            if (PreviewOpenForTour) { _previewMap.Tick(); return; }
            if (_moonPanel) return;
            var p = PlaceController.Instance;
            int total = (p ? p.RecentCount : 0) + 1;
            if (typing || _confirmRemove >= 0) return;
            if (Input.GetKeyDown(KeyCode.DownArrow)) MoveSelection(1, total);
            if (Input.GetKeyDown(KeyCode.UpArrow)) MoveSelection(-1, total);
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (_selected == total - 1) { _settingsOpen = false; _moonPanel = true; }
                else if (_selected < _sortedPlaces.Count) Load(p, _sortedPlaces[_selected]);
            }
        }

        private void MoveSelection(int offset, int total)
        {
            _selected = (_selected + total + offset) % total;
            _scrollToSelected = true;
            _pointerChoosesThumbnail = false;
            _thumbnailHoverRow = -1;
        }

        private static void Load(PlaceController p, int i)
        {
            if (!p || i < 0 || i >= p.RecentCount) return;
            RaceController.Instance?.QueueStartRaceOnArrival(null);
            p.GoTo(p.RecentLat(i), p.RecentLon(i), p.RecentLabel(i));   // GoTo closes Home
        }

        private void OnOpened()
        {
            _selected = 0; _picker = false; _confirmRemove = -1;
            _cardThumbnails = null;
            _pointerChoosesThumbnail = false;
            _thumbnailHoverRow = -1;
            CloseMoonPanel();
            ResearchTileCacheHost.Start();
            ResearchTileCacheHost.RequestDiskRefresh();
            RequestStats();
            PlaceController.Instance?.UpgradeRecentPlaces();   // once per Home visit; the old Places panel did this every frame
            BeginGlobe();
            _raceAfterAnchorReturn = RaceMode.Off;
            var tiles = WorldTiles.Instance;
            if (tiles) { tiles.ReleaseForHome(); tiles.SetHomeVisible(false); }   // release first: its leave snapshot needs the tiles still active
            if (_shiftedFlight == this)
            {
                var place = PlaceController.Instance;
                if (tiles && !tiles.IsMoon && tiles.Georeference && place)
                {
                    double height = tiles.Georeference.height;
                    tiles.Georeference.SetOriginLongitudeLatitudeHeight(place.CurrentLon, place.CurrentLat, height);
                    ResearchTileCacheHost.SetFocus(place.CurrentLat, place.CurrentLon, height);
                }
                EndShiftedFlight();
            }
        }

        private void OnClosed()
        {
            if (_picker) _map.Close();
            _picker = false;
            ClosePreview();
            CloseMoonPanel();
            EndGlobe();
            var wt = WorldTiles.Instance;
            if (wt && wt.Tileset)
            {
                wt.SetHomeVisible(true);
                if (!wt.PlaceLoadPending) wt.MarkLoadStarted();
            }
            else if (wt) { wt.TryStart(); }

            var link = Link.Instance;
            if (!UiTourRunner.Active && wt && wt.Tileset && !wt.PlaceLoadPending && link && !link.LinkRequested && !SelfTest.Running)
                PlaceController.Instance?.RequestAutoLink();
        }

        internal static void ExitPauseForBuilder() => Paused = false;

        internal static bool ConsumeResumeGoggles()
        {
            bool resume = _resumeGoggles;
            _resumeGoggles = false;
            return resume;
        }

        internal static void SetPaused(bool pause)
        {
            if (Paused == pause) return;
            Paused = pause;
            var link = Link.Instance;
            if (pause)
            {
                var camera = FlightCamera.Instance;
                _resumeGoggles = camera && (camera.GogglesOn || FlightCamera.AutoGogglesPending);
                FlightCamera.AutoGogglesPending = false;
                camera?.GogglesOff();
                if (link && link.LinkRequested) link.SendSettings(("Paused", "1"));
            }
            else
            {
                if (link && link.LinkRequested) link.SendSettings(("Paused", "0"));
                if (ConsumeResumeGoggles()) FlightCamera.RequestAutoGoggles();
            }
        }

        private void OpenPicker()
        {
            _settingsOpen = false;
            _picker = true;
            var p = PlaceController.Instance;
            _map.Open(p ? p.CurrentLat : ViewerKey.Config.startLatitude, p ? p.CurrentLon : ViewerKey.Config.startLongitude);
        }

        private void ClosePicker() { _picker = false; Typing = false; GUIUtility.keyboardControl = 0; _map.Close(); }

        private void OpenPreview(int recentIndex)
        {
            var place = PlaceController.Instance;
            if (!place || recentIndex < 0 || recentIndex >= place.RecentCount) return;

            _settingsOpen = false;
            _confirmRemove = -1;
            _previewRecentIndex = recentIndex;
            _previewRace = -1;
            _previewScroll = Vector2.zero;
            _previewLat = place.RecentLat(recentIndex);
            _previewLon = place.RecentLon(recentIndex);
            _previewLabel = place.RecentLabel(recentIndex);
            long visited = place.RecentVisited(recentIndex);
            _previewVisited = visited > 0 && visited <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
                ? "Visited " + DateTimeOffset.FromUnixTimeSeconds(visited).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : recentIndex < _cardVisited.Length ? _cardVisited[recentIndex] : "";
            _previewRaces = RaceController.Instance?.GetRacesForPlace(_previewLat, _previewLon, false, out _previewRacePoints)
                ?? Array.Empty<RaceSummary>();
            _previewRaceDetails = _previewRaces.Length == 0 ? Array.Empty<string>() : new string[_previewRaces.Length];
            for (int i = 0; i < _previewRaces.Length; i++)
            {
                int gates = _previewRaces[i].GateCount;
                _previewRaceDetails[i] = gates.ToString(CultureInfo.InvariantCulture) + (gates == 1 ? " gate" : " gates");
            }
            _previewMap.OpenPreview(_previewLat, _previewLon);
        }

        private void ClosePreview()
        {
            if (!PreviewOpenForTour) return;
            _previewMap.Close();
            _previewRecentIndex = _previewRace = -1;
            _previewRaces = Array.Empty<RaceSummary>();
            _previewRaceDetails = Array.Empty<string>();
            _previewLabel = _previewVisited = null;
            _previewRacePoints = null;
        }

        private void LaunchPreview(int raceIndex)
        {
            var place = PlaceController.Instance;
            if (!place) return;
            var race = RaceController.Instance;
            bool startRace = raceIndex >= 0;
            if (startRace) race?.QueueStartRaceOnArrival(_previewRaces[raceIndex].Id, _previewLat, _previewLon, false);
            else race?.QueueStartRaceOnArrival(null);
            var world = WorldTiles.Instance;
            if (startRace || _previewMap.PreviewOffsetMeters <= 0f || !world || !world.Georeference)
            {
                place.GoTo(_previewLat, _previewLon, _previewLabel);
                return;
            }
            _shiftedLat = _previewMap.PinLat;
            _shiftedLon = _previewMap.PinLon;
            // Snapshot manifests use the origin as their key. Keep the anchor's cache identity during an offset flight.
            _restorePlaceSnapshots = ViewerKey.Config.placeSnapshots;
            ViewerKey.Config.placeSnapshots = false;
            _shiftedFlight = this;
            place.GoTo(_previewLat, _previewLon, _previewLabel, (_shiftedLat, _shiftedLon));
        }

        private void EndShiftedFlight()
        {
            if (_shiftedFlight != this) return;
            ViewerKey.Config.placeSnapshots = _restorePlaceSnapshots;
            _shiftedFlight = null;
        }

        internal static bool ReturnToAnchorForRace(RaceMode mode)
        {
            var flight = _shiftedFlight;
            var place = PlaceController.Instance;
            if (!flight || !place) return false;

            RaceController.Instance?.QueueStartRaceOnArrival(null);
            bool resumeGoggles = mode == RaceMode.Builder && _resumeGoggles;
            place.GoTo(place.CurrentLat, place.CurrentLon, place.CurrentLabel);
            if (resumeGoggles) _resumeGoggles = true;
            flight.EndShiftedFlight();
            flight._raceAfterAnchorReturn = mode;
            return true;
        }

        private static readonly Dictionary<(string Prefix, int Index, string Suffix), string> TourControlIds =
            new Dictionary<(string, int, string), string>();

        private static string TourControlId(string prefix, int index, string suffix = "")
        {
            var key = (prefix, index, suffix);
            if (!TourControlIds.TryGetValue(key, out string id))
                TourControlIds[key] = id = prefix + index.ToString(CultureInfo.InvariantCulture) + suffix;
            return id;
        }

        private void CloseMoonPanel()
        {
            _moonPanel = _changeMoonToken = Typing = false;
            _moonScroll = Vector2.zero;
            _moonTokenInput = _moonError = "";
            GUIUtility.keyboardControl = 0;
        }

        // ---------- stats ----------

        /// <summary>Snapshot manifests and blob sizes, read on the thread pool once per open; never per frame.</summary>
        private void RequestStats()
        {
            if (ViewerBoot.IsQuitting) return;
            var p = PlaceController.Instance;
            var cache = ResearchTileCacheHost.Cache;
            _cacheOn = cache != null;
            _nextCacheRefresh = 0f;
            int generation;
            lock (_statsGate)
            {
                generation = ++_statsGeneration;
                _stats = null;
                _statsShown = null;
            }
            if (!p || cache == null) return;
            int n = p.RecentCount;
            var lat = new double[n]; var lon = new double[n];
            for (int i = 0; i < n; i++) { lat[i] = p.RecentLat(i); lon[i] = p.RecentLon(i); }
            float sse = ViewerKey.Config.maximumScreenSpaceError;   // snapshots are saved under the current detail
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (ViewerBoot.IsQuitting) return;
                var result = new PlaceStats[n];
                for (int i = 0; i < n; i++)
                {
                    if (ViewerBoot.IsQuitting) return;
                    result[i].Lat = lat[i]; result[i].Lon = lon[i];
                    try { result[i].Found = cache.TryGetPlaceStats(lat[i], lon[i], sse, out result[i].Listed, out result[i].Cached, out result[i].Bytes); }
                    catch (Exception) { result[i].Found = false; }
                }
                lock (_statsGate)
                    if (!ViewerBoot.IsQuitting && generation == _statsGeneration) _stats = result;
            });
        }

        private void RefreshCards()
        {
            bool hasToken = ViewerKey.CesiumIonToken.Length > 0;
            if (hasToken != _moonTokenShown)
            {
                _moonTokenShown = hasToken;
                _moonBadge = hasToken ? "Cesium ion ready" : "Token needed";
                _moonBadgeKind = hasToken ? 1 : 2;
                _moonBadgeW = -1f;
            }

            var p = PlaceController.Instance;
            int n = p ? p.RecentCount : 0;
            var stats = _stats;
            bool same = n == _labelsShown.Length && _cacheOn == _cacheShown && ReferenceEquals(stats, _statsShown);
            for (int i = 0; same && i < n; i++) same = ReferenceEquals(p.RecentLabel(i), _labelsShown[i]);
            _selected = Mathf.Clamp(_selected, 0, n);
            if (same) return;
            if (p) _sortedPlaces = p.GetSortedRecentIndices(p.SortMode);
            else _sortedPlaces.Clear();
            _statsShown = stats;
            _cacheShown = _cacheOn;
            _cardThumbnails = null;
            _labelsShown = new string[n]; _cardName = new string[n]; _cardInlineMeta = new string[n]; _cardMeta = new string[n]; _cardVisited = new string[n];
            _placeCacheInfo = new PlaceCacheInfo[n];
            _nextCacheRefresh = 0f;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            for (int i = 0; i < n; i++)
            {
                _labelsShown[i] = p.RecentLabel(i);
                SplitLabel(p.RecentLabel(i), out _cardName[i], out string region);
                string where = p.RecentLat(i).ToString("0.0000", CultureInfo.InvariantCulture) + ", " + p.RecentLon(i).ToString("0.0000", CultureInfo.InvariantCulture);
                _cardMeta[i] = region.Length > 0 ? region + "  ·  " + where : where;
                int lastComma = region.LastIndexOf(',');
                string country = lastComma < 0 ? region : region.Substring(lastComma + 1).Trim();
                _cardInlineMeta[i] = country.Length > 0 ? country + " · " + where : where;
                _cardVisited[i] = Visited(p.RecentVisited(i), now);
                PlaceStats placeStats = FindStats(stats, p.RecentLat(i), p.RecentLon(i));
                _placeCacheInfo[i] = ResearchTileCacheHost.BuildPlaceCacheInfo(_cacheOn, stats != null,
                    placeStats.Found, placeStats.Listed, placeStats.Cached, placeStats.Bytes, -1, InactiveCacheStatus);
            }
            if (_confirmRemove >= n) _confirmRemove = -1;
        }

        private void RefreshPauseText()
        {
            var place = PlaceController.Instance;
            string label = place ? place.CurrentLabel : "";
            if (label != _pausePlaceLabel)
            {
                _pausePlaceLabel = label;
                _pausePlaceName = PlaceController.ShortName(label);
            }
            var env = EnvironmentController.Instance;
            if (env) ClockText(env.TimeOfDayHours);
        }

        private static void RefreshGraphicsText()
        {
            var post = FlightPostProcess.Instance;
            if (!post) return;
            _aoIntensity.Refresh(post.AoIntensity);
            _aoRadius.Refresh(post.AoRadius);
            _bloomIntensity.Refresh(post.BloomIntensity);
            _bloomThreshold.Refresh(post.BloomThreshold);
            _exposure.Refresh(post.ExposureEv, 10, "+0.0;-0.0;+0.0");
            _sharpness.Refresh(post.Sharpness, 100, "0%");
            _contrast.Refresh(post.Contrast, 100, "0%");
            _saturation.Refresh(post.Saturation, 100, "0%");
        }

        private static void ClockText(float hours)
        {
            int minute = Mathf.RoundToInt(hours * 60f);
            if (minute == _shownMinute) return;
            _shownMinute = minute;
            _clockText = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", minute / 60, minute % 60);
        }

        private void RefreshCacheSizes()
        {
            if (Time.unscaledTime < _nextCacheRefresh) return;
            _nextCacheRefresh = Time.unscaledTime + 0.5f;
            long total = ResearchTileCacheHost.TotalDiskBytes;
            if (_totalCacheBytes != total)
            {
                _totalCacheBytes = total;
                _cacheSummary = "Tile cache · " + ResearchTileCacheHost.FormatByteSize(total) + " on disk";
            }
            var p = PlaceController.Instance;
            if (!p) return;
            for (int i = 0; i < _placeCacheInfo.Length; i++)
            {
                long bytes = ResearchTileCacheHost.GetPlaceCacheBytes(p.RecentLat(i), p.RecentLon(i));
                var stats = _stats;
                PlaceStats placeStats = FindStats(stats, p.RecentLat(i), p.RecentLon(i));
                _placeCacheInfo[i] = ResearchTileCacheHost.BuildPlaceCacheInfo(_cacheOn, stats != null,
                    placeStats.Found, placeStats.Listed, placeStats.Cached, placeStats.Bytes, bytes, InactiveCacheStatus);
            }
        }

        private static PlaceStats FindStats(PlaceStats[] stats, double lat, double lon)
        {
            if (stats != null)
                for (int i = 0; i < stats.Length; i++)
                    if (stats[i].Lat == lat && stats[i].Lon == lon) return stats[i];
            return default;
        }

        private void OnPlaceCacheCleared()
        {
            Interlocked.Exchange(ref _cacheClearedPending, 1);
        }

        private static string InactiveCacheStatus => !ViewerKey.Config.researchTileCache ? null :
            UiTourRunner.SuppressDiskWrites ? "Cache paused · UI tour" : "Cache unavailable";

        private static readonly System.Text.RegularExpressions.Regex Coordinates =
            new System.Text.RegularExpressions.Regex(@"^\s*-?\d+(\.\d+)?\s*,\s*-?\d+(\.\d+)?\s*$");

        /// <summary>"Nashville, Tennessee, USA" → "Nashville" / "Tennessee, USA"; a bare coordinate label is a dropped pin.</summary>
        internal static void SplitLabel(string label, out string name, out string region)
        {
            label = label ?? "";
            if (Coordinates.IsMatch(label)) { name = "Dropped pin"; region = "Not named yet"; return; }
            int c = label.IndexOf(',');
            name = c < 0 ? label.Trim() : label.Substring(0, c).Trim();
            region = c < 0 ? "" : label.Substring(c + 1).Trim();
        }

        private static string Visited(long at, long now)
        {
            if (at <= 0) return "visited before tracking";
            long d = Math.Max(0, now - at);
            if (d < 60) return "visited just now";
            if (d < 3600) return VisitAge(d / 60, "minute");
            if (d < 86400) return VisitAge(d / 3600, "hour");
            if (d < 86400 * 14) return VisitAge(d / 86400, "day");
            return "visited " + DateTimeOffset.FromUnixTimeSeconds(at).ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static string VisitAge(long count, string unit) =>
            "visited " + count + " " + unit + (count == 1 ? "" : "s") + " ago";

        // ---------- globe backdrop ----------

        private void BeginGlobe()
        {
            _cam = Camera.main;
            if (!_cam || _globe) return;
            _globe = true;
            _clear = _cam.clearFlags; _bg = _cam.backgroundColor; _near = _cam.nearClipPlane; _far = _cam.farClipPlane; _fov = _cam.fieldOfView; _cullingMask = _cam.cullingMask;
            _cam.cullingMask = 0;   // the globe camera clears over the whole screen: the main camera need not draw anything
            if (!_globeRoot) BuildGlobe();
            if (!_globeCamera)
            {
                var go = new GameObject("HomeGlobeCamera");
                _globeCamera = go.AddComponent<Camera>();
                _globeCamera.cullingMask = 1 << GlobeLayer;
                _globeCamera.clearFlags = CameraClearFlags.SolidColor;
                _globeCamera.backgroundColor = new Color(0.008f, 0.014f, 0.035f);
                _globeCamera.depth = _cam.depth + 1;
                _globeCamera.fieldOfView = 38f;
                _globeCamera.nearClipPlane = 0.05f;
                _globeCamera.farClipPlane = 20f;
                _globeCamera.allowHDR = true;
                FlightCamera.ConfigureBaseCamera(_globeCamera);
                _globeCamera.transform.SetParent(transform, false);
            }
            EnvironmentController.Instance?.SuppressWorldSun(true);
            _globeRoot.gameObject.SetActive(true);
            _homeSun.enabled = true;
            _globeCamera.enabled = true;
            if (_drone) _drone.gameObject.SetActive(true);
        }

        private void EndGlobe()
        {
            _globeHoveredPlace = -1;
            if (_homeSun) _homeSun.enabled = false;
            if (_globeRoot) _globeRoot.gameObject.SetActive(false);
            if (_globeCamera) _globeCamera.enabled = false;
            EnvironmentController.Instance?.SuppressWorldSun(false);
            if (!_globe || !_cam) { _globe = false; return; }
            _globe = false;
            _cam.clearFlags = _clear; _cam.backgroundColor = _bg; _cam.nearClipPlane = _near; _cam.farClipPlane = _far; _cam.fieldOfView = _fov; _cam.cullingMask = _cullingMask;
        }

        private void LateUpdate()
        {
            if (!Open || !_globe || !_globeCamera) return;
            float t = Time.unscaledTime;
            var centre = new Vector3(1.0f, 0f, 0f);
            // Camera, sun and stars stay put; only the Earth turns (eastward), so the day side and the view stay fixed.
            bool showPins = !_picker && !_moonPanel && !PreviewOpenForTour;
            if (!showPins) _globeHoveredPlace = -1;
            if (_globeHoveredPlace < 0)
                _globeAngle = Mathf.Repeat(_globeAngle + Mathf.Min(Time.unscaledDeltaTime, 0.1f) * 3f, 360f);
            _earth.localRotation = Quaternion.Euler(0f, -_globeAngle, 0f);
            RefreshGlobeMarkers(showPins ? PlaceController.Instance : null);
            var eye = centre + Quaternion.Euler(18f, 0f, 0f) * new Vector3(-0.18f, 0.12f, -1f).normalized * 3.7f;
            _globeCamera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(centre - eye, Vector3.up));
            // Lens shift: centre the globe in the gap between the places and side columns (m02 moves NDC x by -m02).
            var proj = Matrix4x4.Perspective(_globeCamera.fieldOfView, _globeCamera.pixelWidth / (float)Mathf.Max(1, _globeCamera.pixelHeight), _globeCamera.nearClipPlane, _globeCamera.farClipPlane);
            proj[0, 2] = -_globeShift;
            _globeCamera.projectionMatrix = proj;
            float a = t * 0.32f;
            var tilt = Quaternion.Euler(0f, 0f, 14f);
            var pos = centre + tilt * new Vector3(Mathf.Cos(a) * 1.42f, 0f, Mathf.Sin(a) * 1.42f);
            var tangent = tilt * new Vector3(-Mathf.Sin(a), 0f, Mathf.Cos(a));
            _drone.SetPositionAndRotation(pos, Quaternion.LookRotation(tangent, (pos - centre).normalized) * Quaternion.Euler(12f, 0f, 0f));
            for (int i = 0; i < _props.Length; i++) _props[i].localRotation = Quaternion.Euler(0f, t * 1500f * (i % 2 == 0 ? 1f : -1f), 0f);
        }

        private static Material GlobeMaterial(Color color, bool lit = false)
        {
            var material = new Material(lit ? Shader.Find("Liftoff/SimpleLit") : Shader.Find("Universal Render Pipeline/Unlit"));
            material.SetColor("_BaseColor", color);
            if (lit)
            {
                material.SetFloat("_Smoothness", 0.18f);
                material.SetFloat("_Metallic", 0f);
                material.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.One);
                material.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.Zero);
                material.SetInt("_ZWrite", 1);
            }
            return material;
        }

        private void BuildGlobe()
        {
            _globeRoot = new GameObject("HomeGlobe").transform;
            _globeRoot.gameObject.layer = GlobeLayer;
            _globeRoot.position = new Vector3(1f, 0f, 0f);
            var earth = new GameObject("Earth"); earth.layer = GlobeLayer; earth.transform.SetParent(_globeRoot, false); _earth = earth.transform;
            _earthMesh = BuildSphere(64, 32); earth.AddComponent<MeshFilter>().sharedMesh = _earthMesh;
            var renderer = earth.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; renderer.receiveShadows = false;
            _earthMaterial = GlobeMaterial(Color.white, lit: true);
            _earthMaterial.SetTexture("_BaseMap", Resources.Load<Texture2D>("Earth"));
            renderer.sharedMaterial = _earthMaterial;
            var sunGo = new GameObject("HomeSun"); sunGo.layer = GlobeLayer; sunGo.transform.SetParent(_globeRoot, false); sunGo.transform.rotation = Quaternion.Euler(25f, -35f, 0f);
            _homeSun = sunGo.AddComponent<Light>();
            _homeSun.enabled = false;
            _homeSun.type = LightType.Directional;
            _homeSun.intensity = 1.35f;
            _homeSun.color = new Color(0.80f, 0.89f, 1f);
            _homeSun.cullingMask = 1 << GlobeLayer;
            var stars = new GameObject("HomeStars"); stars.layer = GlobeLayer; stars.transform.SetParent(_globeRoot, false);
            _starsMesh = BuildStars(); stars.AddComponent<MeshFilter>().sharedMesh = _starsMesh;
            _starMaterial = GlobeMaterial(new Color(0.72f, 0.82f, 1f));
            stars.AddComponent<MeshRenderer>().sharedMaterial = _starMaterial;
            // A shell of the unit Earth mesh (Unity's primitive sphere has radius 0.5 and would sit inside the Earth).
            var atmosphere = new GameObject("EarthAtmosphere"); atmosphere.layer = GlobeLayer; atmosphere.transform.SetParent(_globeRoot, false); atmosphere.transform.localScale = Vector3.one * 1.035f;
            atmosphere.AddComponent<MeshFilter>().sharedMesh = _earthMesh;
            _rimMaterial = new Material(Shader.Find("Liftoff/AtmosphereRim")); var rim = atmosphere.AddComponent<MeshRenderer>(); rim.sharedMaterial = _rimMaterial; rim.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _globePinMesh = BuildSphere(12, 8);
            _globePinMaterial = GlobeMaterial(HomeSkin.Signal);
            _globeFavoriteMaterial = GlobeMaterial(HomeSkin.Arm);
            BuildDrone();
        }

        internal static Vector3 LatLonToGlobeLocal(double lat, double lon, float radius = 1.014f)
        {
            float u = (float)((MapPicker.WrapLon(lon) + 180.0) / 360.0);
            float v = (float)((Math.Max(-90.0, Math.Min(90.0, lat)) + 90.0) / 180.0);
            return GlobeUvToLocal(u, v) * radius;
        }

        private static Vector3 GlobeUvToLocal(float u, float v)
        {
            float phi = (1f - v) * Mathf.PI;
            float lon = (u - 0.5f) * Mathf.PI * 2f;
            return new Vector3(Mathf.Sin(phi) * Mathf.Sin(lon), Mathf.Cos(phi), -Mathf.Sin(phi) * Mathf.Cos(lon));
        }

        private void RefreshGlobeMarkers(PlaceController places)
        {
            int count = places ? places.RecentCount : 0;
            for (int i = count; i < _globePins.Length; i++)
                Destroy(_globePins[i].marker.gameObject);
            if (_globePins.Length != count)
            {
                Array.Resize(ref _globePins, count);
                Array.Resize(ref _globePinHits, count);
            }

            for (int i = 0; i < count; i++)
            {
                double lat = places.RecentLat(i), lon = places.RecentLon(i);
                bool favorite = places.RecentFavorite(i);
                var pin = _globePins[i];
                if (!pin.marker)
                {
                    var go = new GameObject("HomePlacePin") { layer = GlobeLayer };
                    pin.marker = go.transform;
                    pin.marker.SetParent(_earth, false);
                    pin.marker.localScale = Vector3.one * 0.018f;
                    go.AddComponent<MeshFilter>().sharedMesh = _globePinMesh;
                    var renderer = go.AddComponent<MeshRenderer>();
                    renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows = false;
                }
                else if (pin.lat == lat && pin.lon == lon && pin.favorite == favorite) continue;
                pin.marker.localPosition = LatLonToGlobeLocal(lat, lon);
                pin.marker.GetComponent<MeshRenderer>().sharedMaterial = favorite ? _globeFavoriteMaterial : _globePinMaterial;
                _globePins[i] = (lat, lon, favorite, pin.marker);
            }
        }

        private static Mesh BuildSphere(int longitude, int latitude)
        {
            var vertices = new Vector3[(longitude + 1) * (latitude + 1)]; var uv = new Vector2[vertices.Length]; var triangles = new int[longitude * latitude * 6];
            for (int y = 0; y <= latitude; y++) for (int x = 0; x <= longitude; x++)
            {
                float u = (float)x / longitude, v = 1f - (float)y / latitude; int i = y * (longitude + 1) + x;
                vertices[i] = GlobeUvToLocal(u, v); uv[i] = new Vector2(u, v);
            }
            // With u increasing eastward and rows running south, these triangles wind clockwise from outside.
            int k = 0;
            for (int y = 0; y < latitude; y++) for (int x = 0; x < longitude; x++)
            {
                int i = y * (longitude + 1) + x;
                triangles[k++] = i; triangles[k++] = i + 1; triangles[k++] = i + longitude + 1;
                triangles[k++] = i + 1; triangles[k++] = i + longitude + 2; triangles[k++] = i + longitude + 1;
            }
            var mesh = new Mesh { name = "HomeEarthSphere", vertices = vertices, normals = vertices, uv = uv, triangles = triangles }; mesh.RecalculateBounds(); return mesh;
        }

        private static Mesh BuildStars()
        {
            const int count = 500; var rng = new System.Random(17); var vertices = new Vector3[count * 4]; var triangles = new int[count * 6]; var colors = new Color[count * 4];
            for (int i = 0; i < count; i++)
            {
                var d = new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f).normalized * 8f;
                var right = Vector3.Cross(Vector3.up, d).normalized; if (right.sqrMagnitude < 0.01f) right = Vector3.right; var up = Vector3.Cross(d, right).normalized;
                float size = 0.006f + (float)rng.NextDouble() * 0.009f; int n = i * 4; vertices[n] = d + (-right - up) * size; vertices[n + 1] = d + (right - up) * size; vertices[n + 2] = d + (right + up) * size; vertices[n + 3] = d + (-right + up) * size;
                int q = i * 6; triangles[q] = n; triangles[q + 1] = n + 2; triangles[q + 2] = n + 1; triangles[q + 3] = n; triangles[q + 4] = n + 3; triangles[q + 5] = n + 2;
                var c = Color.white * (0.35f + (float)rng.NextDouble() * 0.65f); for (int j = 0; j < 4; j++) colors[n + j] = c;
            }
            var mesh = new Mesh { name = "HomeStarfield", vertices = vertices, triangles = triangles, colors = colors }; mesh.RecalculateBounds(); return mesh;
        }

        /// <summary>A small quadcopter built from Unity primitives; its colliders are removed.</summary>
        private void BuildDrone()
        {
            _drone = new GameObject("HomeDrone").transform; _drone.gameObject.layer = GlobeLayer; _drone.SetParent(_globeRoot, false); _drone.localScale = Vector3.one * 0.06f;
            var body = new Color(0.12f, 0.13f, 0.15f); var accent = Accent;
            _materials = new Material[2];
            Part(PrimitiveType.Cube, Vector3.zero, new Vector3(0.5f, 0.12f, 0.7f), body, 0);
            Part(PrimitiveType.Cube, Vector3.zero, new Vector3(1.6f, 0.05f, 0.1f), body, 0).localRotation = Quaternion.Euler(0f, 45f, 0f);
            Part(PrimitiveType.Cube, Vector3.zero, new Vector3(1.6f, 0.05f, 0.1f), body, 0).localRotation = Quaternion.Euler(0f, -45f, 0f);
            _props = new Transform[4];
            for (int i = 0; i < 4; i++) { var at = Quaternion.Euler(0f, 45f + 90f * i, 0f) * new Vector3(0f, 0f, 0.56f); Part(PrimitiveType.Cylinder, at, new Vector3(0.14f, 0.06f, 0.14f), body, 0); _props[i] = Part(PrimitiveType.Cylinder, at + Vector3.up * 0.07f, new Vector3(0.5f, 0.005f, 0.5f), accent, 1); }
        }

        private Transform Part(PrimitiveType type, Vector3 pos, Vector3 scale, Color c, int mat)
        {
            var go = GameObject.CreatePrimitive(type); go.layer = GlobeLayer; Destroy(go.GetComponent<Collider>()); var r = go.GetComponent<Renderer>();
            if (_materials[mat] == null) _materials[mat] = GlobeMaterial(c, lit: true);
            r.sharedMaterial = _materials[mat]; r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; go.transform.SetParent(_drone, false); go.transform.localPosition = pos; go.transform.localScale = scale; return go.transform;
        }

        private void OnDisable() => EndGlobe();

        private void OnEnable()
        {
            if (_wasOpen && Open) BeginGlobe();
        }

        internal void Shutdown()
        {
            EndGlobe();
            StopAllCoroutines();
            _map?.Shutdown();
            _previewMap?.Shutdown();
        }

        private void OnDestroy()
        {
            Open = false; Typing = false;
            Shutdown();
            EndShiftedFlight();
            if (_earthMaterial) Destroy(_earthMaterial);
            if (_starMaterial) Destroy(_starMaterial);
            if (_rimMaterial) Destroy(_rimMaterial);
            if (_earthMesh) Destroy(_earthMesh);
            if (_globePinMesh) Destroy(_globePinMesh);
            if (_globePinMaterial) Destroy(_globePinMaterial);
            if (_globeFavoriteMaterial) Destroy(_globeFavoriteMaterial);
            if (_starsMesh) Destroy(_starsMesh);
            if (_globeCamera) Destroy(_globeCamera.gameObject);
            if (_globeRoot) Destroy(_globeRoot.gameObject);
            if (_materials != null) foreach (var m in _materials) if (m) Destroy(m);
            if (_drone) Destroy(_drone.gameObject);
        }

        // ---------- layout (pure geometry, mirrored by tools/test_macos_port.py) ----------

        internal struct Layout { public Rect Bar, Quit, Banner, Places, Side, Thumbnail, Settings, Footer, Hotkeys; public float GlobeX; public bool Wide; }

        internal const float BarH = 52f, FooterH = 22f, Gap = 16f, CardH = 92f, Row = CardH + 8f;
        internal const float SettingsClosedH = 48f, SettingsOpenH = 236f;
        private const float MoonRow = 122f;
        private const float ThumbnailInset = 12f, ThumbnailCaption = 60f, ThumbnailAspect = 16f / 9f;

        /// <summary>
        /// Title bar, optional status banner, places column (the hero), settings column and a
        /// one-line footer, never overlapping. Wide windows leave the gap between the columns to the globe (GlobeX is its
        /// centre as a fraction of the width); narrow ones stack the side column under the places, capped at 60% of the body.
        /// </summary>
        internal static Layout Arrange(float w, float h, bool banner, float stackedSideH)
        {
            var l = new Layout { Hotkeys = Rect.zero };
            float m = w < 640f ? 16f : 24f, y = 12f;
            float panelWidth = Mathf.Max(0f, w - 2f * m);
            l.Quit = new Rect(w - m - 84f, y + (BarH - 34f) * 0.5f, 84f, 34f);
            l.Bar = new Rect(m, y, Mathf.Max(0f, l.Quit.x - m - 12f), BarH);
            y = l.Bar.yMax + 8f;
            if (banner) { l.Banner = new Rect(m, y, panelWidth, 44f); y = l.Banner.yMax + 8f; }
            l.Footer = new Rect(m, Mathf.Max(y, h - FooterH - 8f), panelWidth, FooterH);
            float bottom = Mathf.Max(y, l.Footer.y - 8f), body = bottom - y;
            l.Wide = w >= 640f;
            l.GlobeX = 0.5f;
            if (l.Wide)
            {
                float sideW = Mathf.Clamp(w * 0.26f, 272f, 340f);
                float placesW = Mathf.Min(Mathf.Clamp(w * 0.42f, 340f, 600f), w - 2f * m - Gap - sideW);
                l.Places = new Rect(m, y, placesW, body);
                l.Side = new Rect(w - m - sideW, y, sideW, body);
                if (l.Side.x - l.Places.xMax >= 300f) l.GlobeX = (l.Places.xMax + l.Side.x) * 0.5f / w;
            }
            else
            {
                float sideLimit = Mathf.Min(body * 0.6f, Mathf.Max(0f, body - Gap - 36f - (Row - 4f)));
                float sideH = Mathf.Min(stackedSideH, sideLimit);
                l.Side = new Rect(m, bottom - sideH, panelWidth, sideH);
                l.Places = new Rect(m, y, panelWidth, Mathf.Max(0f, l.Side.y - Gap - y));
            }
            float settingsH = Mathf.Min(l.Side.height, stackedSideH);
            if (settingsH >= SettingsClosedH)
                l.Settings = new Rect(l.Side.x, l.Side.yMax - settingsH, l.Side.width, settingsH);
            if (l.Wide && stackedSideH > 0f)
            {
                float thumbnailYMax = l.Settings.height > 0f ? l.Settings.y - ThumbnailInset : l.Side.yMax;
                float idealHeight = ThumbnailInset + (l.Side.width - 2f * ThumbnailInset) / ThumbnailAspect + ThumbnailCaption;
                float thumbnailH = Mathf.Min(thumbnailYMax - l.Side.y, idealHeight);
                if (thumbnailH >= 148f) l.Thumbnail = new Rect(l.Side.x, l.Side.y, l.Side.width, thumbnailH);
            }
            return l;
        }

        // ---------- drawing (styles and textures live in HomeSkin; strings are rebuilt in Update only on change) ----------

        private void OnGUI()
        {
            if (ViewerBoot.IsQuitting || KeyPrompt.Active || (!Open && !Paused && !GraphicsDebugVisible)) return;
            GUI.depth = Open ? 1 : -1;
            using (ViewerUi.Begin())
            using (UiTourRunner.BeginGuiPass())
            {
                HomeSkin.Ensure();
                float w = ViewerUi.Width, h = ViewerUi.Height;
                if (!Open)
                {
                    if (Paused) DrawPause(w, h);
                    else DrawFlightGraphicsDebug(w, h);
                    return;
                }
                GUI.skin = HomeSkin.Skin;   // the map picker's buttons and search field pick this up too

                string status = WorldTiles.Problem;
                if (status.Length == 0 && (_picker || PlaceController.Status.StartsWith("Key in use", StringComparison.Ordinal))) status = PlaceController.Status;
                var l = Arrange(w, h, status.Length > 0, SideHeight());
                _globeShift = _picker || PreviewOpenForTour ? 0f : l.GlobeX * 2f - 1f;

                // Legibility scrim behind the left column; the globe stays clear on the right.
                if (l.Wide) HomeSkin.Fill(new Rect(0, 0, Mathf.Min(w, l.Places.xMax + 220f), h), HomeSkin.Scrim, Color.white);
                else HomeSkin.Fill(new Rect(0, 0, w, h), HomeSkin.Pixel, new Color(HomeSkin.Ink.r, HomeSkin.Ink.g, HomeSkin.Ink.b, 0.45f));

                DrawBar(l.Bar);
                UiTourRunner.RecordControl("home.quit", l.Quit);
                if (UiControls.Quit(l.Quit)) { RequestQuit(); return; }
                if (status.Length > 0)
                {
                    UiTourRunner.RecordControl("home.banner", l.Banner);
                    GUI.Label(l.Banner, status, WorldTiles.Problem.Length > 0 ? HomeSkin.BannerWarn : HomeSkin.Banner);
                }

                Typing = false;
                if (_picker || _moonPanel || PreviewOpenForTour)
                {
                    float panelBottom = l.Footer.y - 8f;
                    float panelWidth = l.Wide && !PreviewOpenForTour
                        ? Mathf.Max(0f, Mathf.Min(l.Footer.width, l.Side.x - Gap - l.Bar.x)) : l.Footer.width;
                    var body = new Rect(l.Bar.x, l.Places.y, panelWidth, panelBottom - l.Places.y);
                    UiTourRunner.RecordControl("home.overlay.panel", body);
                    GUI.Box(body, GUIContent.none, HomeSkin.Glass);
                    var e = Event.current;
                    if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape && GUIUtility.keyboardControl != 0) { GUIUtility.keyboardControl = 0; e.Use(); }
                    if (PreviewOpenForTour)
                    {
                        DrawPreview(body);
                        const string previewFooter = "Drag pan   Wheel zoom   Click inside 6 × 6 km area to set launch spot   Esc back";
                        GUI.Label(l.Footer, TextWidth(previewFooter, HomeSkin.Hint) <= l.Footer.width
                            ? previewFooter : "Drag pan   Wheel zoom   Esc back", HomeSkin.Hint);
                        return;
                    }
                    if (_moonPanel)
                    {
                        DrawMoon(body);
                        GUI.Label(l.Footer, "Esc back", HomeSkin.Hint);
                        return;
                    }
                    if (_map.Draw(new Rect(body.x + 12, body.y + 12, body.width - 24, body.height - 24), PlaceController.Instance)) ClosePicker();
                    else Typing = GUI.GetNameOfFocusedControl() == "homequery";
                    GUI.Label(l.Footer, "Drag pan   Wheel zoom   Click drop pin   Enter search   Esc back", HomeSkin.Hint);
                    return;
                }

                DrawPlaces(l.Places);
                DrawThumbnail(l.Thumbnail);
                DrawSide(l.Settings);
                GUI.Label(l.Footer, "↑↓ choose   Enter fly   Click place to preview", HomeSkin.Hint);
                if (Open && !_picker && !_moonPanel && !PreviewOpenForTour && _globe && _globeCamera && _earth &&
                    DrawGlobePins(l, w, h)) return;
            }
        }

        private bool DrawGlobePins(Layout layout, float w, float h)
        {
            _globeHoveredPlace = -1;
            var places = PlaceController.Instance;
            if (!places || w <= 0f || h <= 0f) return false;
            int count = Mathf.Min(places.RecentCount, _globePinHits.Length);
            Vector2 mouse = Event.current.mousePosition;
            for (int i = 0; i < count; i++)
            {
                _globePinHits[i] = Rect.zero;
                Vector3 world = _earth.TransformPoint(LatLonToGlobeLocal(places.RecentLat(i), places.RecentLon(i)));
                if (Vector3.Dot((world - _earth.position).normalized,
                    (_globeCamera.transform.position - world).normalized) <= 0.08f) continue;
                Vector3 vp = _globeCamera.WorldToViewportPoint(world);
                if (vp.z <= 0f || vp.x < 0f || vp.x > 1f || vp.y < 0f || vp.y > 1f) continue;
                float x = vp.x * w, y = (1f - vp.y) * h;
                if (GlobePinObstructed(new Rect(x - 8f, y - 8f, 16f, 16f), layout)) continue;
                var hit = new Rect(x - 11f, y - 11f, 22f, 22f);
                _globePinHits[i] = hit;
                if (_globeHoveredPlace < 0 && hit.Contains(mouse)) _globeHoveredPlace = i;
            }

            if (Event.current.type == EventType.Repaint)
            {
                _globePinLabels.Clear();
                int hovered = _globeHoveredPlace;
                if (hovered >= 0) _globePinLabels.Add(GlobePinLabel(places, hovered, w, out _));
                for (int i = 0; i < count; i++)
                    if (i != hovered && _globePinHits[i].width > 0f) DrawGlobePin(places, i, layout, w, false);
                if (hovered >= 0) DrawGlobePin(places, hovered, layout, w, true);
            }

            for (int i = 0; i < count; i++)
            {
                if (!GUI.Button(_globePinHits[i], GUIContent.none, GUIStyle.none)) continue;
                int row = _sortedPlaces.IndexOf(i);
                if (row >= 0) _selected = row;
                OpenPreview(i);
                _globeHoveredPlace = -1;
                return true;
            }
            return false;
        }

        private static bool GlobePinObstructed(Rect rect, Layout layout)
        {
            bool Overlaps(Rect panel) => panel.width > 0f && panel.height > 0f && rect.Overlaps(panel);
            return Overlaps(layout.Places) || Overlaps(layout.Side) || Overlaps(layout.Bar) ||
                Overlaps(layout.Quit) || Overlaps(layout.Banner) || Overlaps(layout.Footer) || Overlaps(layout.Thumbnail);
        }

        private Rect GlobePinLabel(PlaceController places, int index, float w, out string name)
        {
            name = index < _cardName.Length ? _cardName[index] : PlaceController.ShortName(places.RecentLabel(index));
            Rect hit = _globePinHits[index];
            float width = Mathf.Min(Mathf.Min(TextWidth(name, HomeSkin.Hint) + 16f, 146f), w);
            float x = hit.xMax + 3f;
            if (x + width > w) x = Mathf.Max(0f, hit.xMin - 3f - width);
            return new Rect(x, hit.center.y - 11f, width, 22f);
        }

        private void DrawGlobePin(PlaceController places, int index, Layout layout, float w, bool hovered)
        {
            Vector2 center = _globePinHits[index].center;
            Rect Circle(float size) => new Rect(center.x - size * 0.5f, center.y - size * 0.5f, size, size);
            Color color = places.RecentFavorite(index) ? HomeSkin.Arm : HomeSkin.Signal;
            if (hovered) HomeSkin.Fill(Circle(22f), HomeSkin.Ring, color);
            HomeSkin.Fill(Circle(hovered ? 15f : 12f), HomeSkin.Circle, HomeSkin.Ink);
            HomeSkin.Fill(Circle(hovered ? 11f : 8f), HomeSkin.Circle, color);

            Rect label = GlobePinLabel(places, index, w, out string name);
            if (!hovered)
            {
                if (GlobePinObstructed(label, layout)) return;
                foreach (var shown in _globePinLabels)
                    if (label.Overlaps(shown)) return;
                _globePinLabels.Add(label);
            }
            HomeSkin.Glass.Draw(label, GUIContent.none, false, false, false, false);
            Measure.text = name;
            HomeSkin.Hint.Draw(new Rect(label.x + 8f, label.y, label.width - 16f, label.height),
                Measure, false, false, false, false);
        }

        internal const float HotkeysHeight = 180f, HotkeysCompactHeight = 104f;
        internal struct PauseLayout { public Rect Drawer, Hotkeys; }

        internal static PauseLayout ArrangePause(float w, float h)
        {
            const float margin = 12f, shortcutsWidth = 210f;
            float drawerWidth = Mathf.Min(Mathf.Clamp(w * 0.32f, 320f, 412f), w - 2f * margin);
            bool stack = drawerWidth + shortcutsWidth + 3f * margin > w;
            float shortcutsHeight = stack ? HotkeysCompactHeight : HotkeysHeight;
            float shortcutsW = stack ? Mathf.Min(w - 3f * margin, 340f) : shortcutsWidth;
            float drawerY = 38f;
            float bottom = h - margin - (stack ? shortcutsHeight + margin : 0f);
            return new PauseLayout
            {
                Drawer = new Rect(margin, drawerY, drawerWidth, Mathf.Max(0f, Mathf.Min(536f, bottom - drawerY))),
                Hotkeys = new Rect(w - margin - shortcutsW, h - margin - shortcutsHeight, shortcutsW, shortcutsHeight)
            };
        }

        private void DrawPause(float w, float h)
        {
            var layout = ArrangePause(w, h);
            UiTourRunner.RecordControl("pause.hotkeys", layout.Hotkeys);
            DrawHotkeys(layout.Hotkeys);
            Rect card = layout.Drawer;
            UiTourRunner.RecordControl("pause.drawer", card);
            UiControls.SectionCard(card);
            float x = card.x + 14f, y = card.y + 12f, width = card.width - 28f;
            GUI.Label(new Rect(x, y, width, 32f), "Paused", HomeSkin.Title);
            GUI.Label(new Rect(x, y + 32f, width, 24f), _pausePlaceName, HomeSkin.CardRegion);
            y += 58f;

            var link = Link.Instance;
            float bw = (width - 14f) / 3f;
            var resume = new Rect(x, y, bw, 38f);
            UiTourRunner.RecordControl("pause.btn.resume", resume);
            if (UiControls.Primary(resume, "Resume")) { SetPaused(false); return; }
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && link && link.LinkRequested;
            bool reset = UiControls.Secondary(new Rect(x + bw + 7f, y, bw, 38f), "Reset Drone");
            GUI.enabled = wasEnabled;
            if (reset)
            {
                link.Send(Wire.Reset);
                SetPaused(false);
                return;
            }
            var home = new Rect(x + 2f * (bw + 7f), y, bw, 38f);
            UiTourRunner.RecordControl("pause.btn.home", home);
            if (UiControls.Secondary(home, "Home"))
            {
                ClearPause();
                if (link && link.LinkRequested)
                {
                    link.SendSettings(("Paused", "0"));
                    link.DoUnlink("home menu");
                }
                Open = true;
                return;
            }

            y += 48f;
            int tab = UiControls.Segmented(new Rect(x, y, width, 34f), PauseTabs, _pauseTab, null, PauseTabIds, out _);
            if (tab != _pauseTab) { _pauseTab = tab; _pauseScroll = Vector2.zero; }
            y += 42f;
            var view = new Rect(x, y, width, card.yMax - 12f - y);
            if (GraphicsDebugVisible)
            {
                float left = w - 12f - 340f, top = card.y;
                float bottom = layout.Hotkeys.yMin - VersionOverlay.PausedBadgeSpace - 12f;
                Rect stats = StatsOverlay.ComputePanelRect(w, h, StatsOverlay.PanelHeight);
                if (stats.height > 0f && stats.xMax + 12f > left) top = Mathf.Max(top, stats.yMax + 12f);
                if (left < card.xMax + 12f || bottom - top < 120f)
                {
                    DrawGraphicsDebug(view);
                    return;
                }
                DrawGraphicsDebug(new Rect(left, top, 340f, bottom - top));
            }
            float contentHeight = _pauseTab == 0 ? (RaceController.Instance ? 382f : 258f)
                : WorldTiles.Instance && WorldTiles.Instance.IsMoon ? 54f : 463f;
            bool scroll = contentHeight > view.height;
            float contentWidth = width - (scroll ? 12f : 0f);
            var skin = GUI.skin;
            GUI.skin = HomeSkin.Skin;
            if (scroll && (UiTourRunner.Targeting("pause.toggle.graphics_debug") ||
                UiTourRunner.Targeting("pause.env.graphics_quality") || UiTourRunner.Targeting("pause.env.graphics.off") ||
                UiTourRunner.Targeting("pause.env.graphics.low") || UiTourRunner.Targeting("pause.env.graphics.medium") ||
                UiTourRunner.Targeting("pause.env.graphics.high"))) _pauseScroll.y = contentHeight - view.height;
            _pauseScroll = UiTourRunner.BeginScrollView(view, _pauseScroll, new Rect(0f, 0f, contentWidth, contentHeight), false, scroll);
            if (_pauseTab == 0) DrawPauseFlight(0f, 0f, contentWidth);
            else DrawPauseEnvironment(0f, 0f, contentWidth);
            UiTourRunner.EndScrollView();
            GUI.skin = skin;
        }

        private static int SelectedDetail()
        {
            string preset = ViewerKey.Config.PresetName;
            var presets = ViewerConfig.Presets;
            for (int i = 0; i < presets.Length; i++)
                if (presets[i].name == preset) return i;
            return -1;
        }

        private static void DrawPauseFlight(float x, float y, float width)
        {
            UiControls.InsetCard(new Rect(x, y, width, 250f));
            x += 10f;
            y += 8f;
            width -= 20f;
            GUI.Label(new Rect(x, y, width, 22f), "Display & Performance", HomeSkin.Heading);
            y += 24f;
            bool fps = FpsCounter.Visible;
            if (UiControls.ToggleRow(new Rect(x, y, width, 33f), "FPS Counter", null, fps, "pause.toggle.fps") != fps)
                FpsCounter.Visible = !fps;
            y += 36f;
            bool stats = StatsOverlay.Visible;
            if (UiControls.ToggleRow(new Rect(x, y, width, 33f), "Perf Overlay", null, stats, "pause.toggle.perf") != stats)
                StatsOverlay.Visible = !stats;
            y += 36f;
            bool hideProps = DroneProxy.HidePropellers;
            if (UiControls.ToggleRow(new Rect(x, y, width, 33f), "Hide Propellers", null, hideProps, "pause.toggle.props") != hideProps)
                DroneProxy.ToggleHidePropellers();

            y += 38f;
            GUI.Label(new Rect(x, y, width, 22f), "Detail Level", HomeSkin.Note);
            y += 23f;
            int selected = SelectedDetail();
            int detail = UiControls.Segmented(new Rect(x, y, width, 38f), DetailLabels, selected, "pause.detail");
            if (detail != selected) WorldTiles.Instance?.SetPreset(detail);
            y += 42f;
            bool nativeSse = ViewerKey.Config.nativeSse;
            if (UiControls.ToggleRow(new Rect(x, y, width, 33f), "Native SSE (HiDPI)", null, nativeSse, "pause.toggle.native_sse") != nativeSse)
                WorldTiles.Instance?.SetNativeSse(!nativeSse);

            var race = RaceController.Instance;
            if (!race) return;
            y += 52f;
            UiControls.InsetCard(new Rect(x - 10f, y, width + 20f, 114f));
            GUI.Label(new Rect(x, y + 5f, width, 24f), "Race", HomeSkin.Heading);
            y += 31f;
            float half = (width - 8f) * 0.5f;
            var builder = new Rect(x, y, half, 36f);
            UiTourRunner.RecordControl("pause.race_builder", builder);
            if (UiControls.Secondary(builder, "Race Builder"))
            {
                if (!PlaceController.Instance || !Camera.main) return;
                ExitPauseForBuilder();
                race.EnterBuilder();
                return;
            }
            bool showTrack = UiControls.ToggleRow(new Rect(x, y + 41f, width, 33f), "Flight Track", null,
                race.ShowFlightTrack, "pause.toggle.race_track");
            if (showTrack != race.ShowFlightTrack) race.ShowFlightTrack = showTrack;
            if (!race.HasCourseForCurrentPlace && !race.IsRacing) return;
            var toggle = new Rect(x + half + 8f, y, half, 36f);
            UiTourRunner.RecordControl(race.IsRacing ? "pause.race_stop" : "pause.race_start", toggle);
            if (UiControls.Secondary(toggle, race.IsRacing ? "Stop Race" : "Start Race"))
            {
                SetPaused(false);
                if (race.IsRacing) race.StopRace();
                else race.StartRace();
            }
        }

        private static void DrawPauseEnvironment(float x, float y, float width)
        {
            var tiles = WorldTiles.Instance;
            if (tiles && tiles.IsMoon)
            {
                GUI.Label(new Rect(x + 10f, y, width - 20f, 48f), "Earth environment settings are unavailable on the Moon.", HomeSkin.Note);
                return;
            }
            var env = EnvironmentController.Instance;
            if (!env) return;

            UiControls.InsetCard(new Rect(x, y, width, 185f));
            x += 10f;
            y += 8f;
            width -= 20f;
            GUI.Label(new Rect(x, y, width, 22f), "Time of Day", HomeSkin.Heading);
            y += 26f;
            int selected = Array.IndexOf(TimeLabels, env.CurrentTimePresetName);
            int time = UiControls.Segmented(new Rect(x, y, width, 32f), TimeLabels, selected, "pause.env.time");
            if (time != selected) env.SetTimePreset(TimeLabels[time]);
            y += 38f;
            var timeSlider = new Rect(x, y, width - 58f, 26f);
            float hours = UiControls.Slider(timeSlider, env.TimeOfDayHours, 0f, 24f, "pause.env.time_slider");
            if (hours != env.TimeOfDayHours) env.SetTimeOfDay(hours);
            GUI.Label(new Rect(x + width - 46f, y, 46f, 26f), _clockText, HomeSkin.Mono);

            y += 34f;
            GUI.Label(new Rect(x, y, width, 22f), "Sky & Clouds", HomeSkin.Heading);
            y += 26f;
            var sky = (EnvironmentController.SkyPreset)UiControls.Segmented(new Rect(x, y, width, 32f), SkyLabels, (int)env.Sky, "pause.env.sky");
            if (sky != env.Sky) env.SetSky(sky);

            y += 58f;
            UiControls.InsetCard(new Rect(x - 10f, y, width + 20f, 111f));
            GUI.Label(new Rect(x, y + 7f, width, 22f), "Atmosphere", HomeSkin.Heading);
            y += 31f;
            if (UiControls.ToggleRow(new Rect(x, y, width, 33f), "Distance Fog", null, env.FogEnabled, "pause.toggle.fog") != env.FogEnabled)
                env.SetFogEnabled(!env.FogEnabled);
            y += 36f;
            if (UiControls.ToggleRow(new Rect(x, y, width, 33f), "Night Headlight", null, env.IsHeadlightActive, "pause.toggle.headlight") != env.IsHeadlightActive)
                env.ToggleHeadlight();

            var post = FlightPostProcess.Instance;
            if (!post) return;
            y += 52f;
            UiControls.InsetCard(new Rect(x - 10f, y, width + 20f, 154f));
            GUI.Label(new Rect(x, y + 7f, width, 22f), "Graphics", HomeSkin.Heading);
            GUI.Label(new Rect(x, y + 31f, width, 22f), "Visual Quality", HomeSkin.Note);
            int tier = UiControls.NotchedSlider(new Rect(x, y + 54f, width, 48f), (int)post.CurrentTier);
            if (tier != (int)post.CurrentTier) post.SetGraphicsTier((GraphicsTier)tier, save: true);
            if (GraphicsButton(new Rect(x, y + 112f, width, 32f), "Graphics Debug", "pause.toggle.graphics_debug"))
            {
                if (_graphicsDebugOpen) CloseGraphicsDebug();
                else _graphicsDebugOpen = true;
            }
        }

        private static bool GraphicsButton(Rect rect, string label, string id)
        {
            UiTourRunner.RecordControl(id, rect);
            return UiControls.Secondary(rect, label);
        }

        private static readonly string[] TierIds =
            { "debug.gfx.tier.off", "debug.gfx.tier.low", "debug.gfx.tier.medium", "debug.gfx.tier.high" };

        private static void DrawFlightGraphicsDebug(float w, float h)
        {
            var hud = FlightCamera.ComputeHudLayout(w, h);
            float right = Mathf.Min(w - 12f, hud.Speed.xMin - 12f);
            Rect stats = StatsOverlay.ComputePanelRect(w, h, StatsOverlay.PanelHeight);
            if (StatsOverlay.Visible && stats.width > 0f) right = Mathf.Min(right, stats.xMin - 12f);
            float width = Mathf.Min(340f, right - 12f);
            float height = Mathf.Max(0f, hud.LinkLost.yMin - 12f - 92f);
            DrawGraphicsDebug(new Rect(12f, 92f, width, height));
        }

        private static void DrawGraphicsDebug(Rect panel)
        {
            var env = EnvironmentController.Instance;
            var post = FlightPostProcess.Instance;
            if (!env || !post || panel.width <= 0f || panel.height <= 0f)
            {
                ClearGraphicsPointer();
                return;
            }

            _graphicsDebugRect = panel;
            UiTourRunner.RecordControl("debug.gfx.panel", panel);
            Event e = Event.current;
            if (e.type == EventType.MouseDown && panel.Contains(e.mousePosition) && GUIUtility.hotControl == 0)
                _graphicsDebugCaptured = true;
            bool release = e.type == EventType.MouseUp || e.type == EventType.Ignore;

            bool compact = panel.width < 256f;
            const float pad = 8f;
            float x = panel.x + pad, y = panel.y + 5f, inner = panel.width - 2f * pad;
            UiControls.SectionCard(panel);
            GUI.Label(new Rect(x, y, inner - 66f, 26f), "Graphics Debug", HomeSkin.Heading);
            if (GraphicsButton(new Rect(x + inner - 62f, y, 62f, 26f), "Close", "debug.gfx.close"))
            {
                CloseGraphicsDebug();
                return;
            }

            int columns = compact ? 2 : 4;
            float step = (inner + 4f) / columns;
            y += 30f;
            for (int i = 0; i < TierIds.Length; i++)
            {
                var button = new Rect(x + i % columns * step, y + i / columns * 27f, step - 4f, 24f);
                UiTourRunner.RecordControl(TierIds[i], button);
                if (i == 0) UiTourRunner.RecordControl("debug.gfx.classic", button);
                if (i == 3) UiTourRunner.RecordControl("debug.gfx.enhanced", button);
                if (UiControls.TierButton(button, i, i == (int)post.CurrentTier))
                    post.SetGraphicsTier((GraphicsTier)i, save: true);
            }
            y += compact ? 54f : 27f;
            var view = new Rect(x, y, inner, Mathf.Max(1f, panel.yMax - pad - y));
            const float row = 34f;
            float sliderHeight = compact ? 48f : 30f;
            float contentHeight = 11f * row + 8f * sliderHeight; // Ten toggles and Reset share a row height.
            bool scroll = contentHeight > view.height;
            float width = inner - (scroll ? 12f : 0f);
            var skin = GUI.skin;
            GUI.skin = HomeSkin.Skin;
            _graphicsDebugScroll = UiTourRunner.BeginScrollView(view, _graphicsDebugScroll,
                new Rect(0f, 0f, width, contentHeight), false, scroll);
            y = 0f;

            Rect NextRow(string id, float height)
            {
                var rect = new Rect(0f, y, width, height - 4f);
                y += height;
                if (scroll && UiTourRunner.Targeting(id))
                    _graphicsDebugScroll.y = Mathf.Clamp(rect.center.y - view.height * 0.5f, 0f, contentHeight - view.height);
                return rect;
            }

            bool Toggle(string id, string label, bool value) =>
                UiControls.ToggleRow(NextRow(id, row), label, null, value, id);

            float Slider(string id, string label, string text, float value, float min, float max)
            {
                Rect r = NextRow(id, sliderHeight);
                GUI.Label(new Rect(0f, r.y, compact ? width - 46f : 110f, 22f), label, HomeSkin.Note);
                GUI.Label(new Rect(width - 40f, r.y, 40f, 22f), text, HomeSkin.Mono);
                var rail = compact ? new Rect(8f, r.y + 21f, width - 16f, 23f)
                    : new Rect(120f, r.y, width - 174f, 24f);
                return UiControls.Slider(rail, value, min, max, id);
            }

            bool clarity = Toggle("debug.gfx.clarity", "Clarity", env.TerrainClarityEnabled);
            bool detail = Toggle("debug.gfx.triplanar", "Triplanar Detail", env.TriplanarDetailEnabled);
            bool water = Toggle("debug.gfx.water", "Water Reflections", env.WaterReflectionsEnabled);
            bool fog = Toggle("debug.gfx.height_fog", "Height Fog / Aerial", env.HeightFogEnabled);
            if (clarity != env.TerrainClarityEnabled || detail != env.TriplanarDetailEnabled ||
                water != env.WaterReflectionsEnabled || fog != env.HeightFogEnabled)
            {
                env.TerrainClarityEnabled = clarity;
                env.TriplanarDetailEnabled = detail;
                env.WaterReflectionsEnabled = water;
                env.HeightFogEnabled = fog;
                env.ApplyTerrainEnhancements();
            }

            bool master = Toggle("debug.gfx.postprocess", "Post-Processing", post.Enabled);
            if (master != post.Enabled) post.SetEnabled(master);
            bool ao = Toggle("debug.gfx.ao", "Ambient Occlusion", post.AoEnabled);
            if (ao != post.AoEnabled) post.SetAoEnabled(ao);
            float intensity = Slider("debug.gfx.ao_intensity", "AO Intensity", _aoIntensity.Text, post.AoIntensity, 0f, 0.55f);
            if (intensity != post.AoIntensity) post.SetAoIntensity(intensity);
            float radius = Slider("debug.gfx.ao_radius", "AO Radius", _aoRadius.Text, post.AoRadius, 0.25f, 3f);
            if (radius != post.AoRadius) post.SetAoRadius(radius);
            bool bloom = Toggle("debug.gfx.bloom", "Bloom", post.BloomEnabled);
            if (bloom != post.BloomEnabled) post.SetBloomEnabled(bloom);
            float glow = Slider("debug.gfx.bloom_intensity", "Bloom Intensity", _bloomIntensity.Text, post.BloomIntensity, 0f, 0.50f);
            if (glow != post.BloomIntensity) post.SetBloomIntensity(glow);
            float threshold = Slider("debug.gfx.bloom_threshold", "Bloom Threshold", _bloomThreshold.Text, post.BloomThreshold, 0.40f, 1f);
            if (threshold != post.BloomThreshold) post.SetBloomThreshold(threshold);
            post.FxaaEnabled = Toggle("debug.gfx.fxaa", "FXAA", post.FxaaEnabled);
            post.CasEnabled = Toggle("debug.gfx.cas", "CAS", post.CasEnabled);
            post.FilmicEnabled = Toggle("debug.gfx.filmic", "Filmic", post.FilmicEnabled);

            float exposure = Slider("debug.gfx.exposure", "Exposure", _exposure.Text, post.ExposureEv, -1.5f, 1.5f);
            if (exposure != post.ExposureEv) post.SetExposureEv(exposure);
            float sharpness = Slider("debug.gfx.sharpness", "Sharpness", _sharpness.Text, post.Sharpness, 0f, 1f);
            if (sharpness != post.Sharpness) post.SetSharpness(sharpness);
            float contrast = Slider("debug.gfx.contrast", "Contrast", _contrast.Text, post.Contrast, 0.8f, 1.35f);
            if (contrast != post.Contrast) post.SetContrast(contrast);
            float saturation = Slider("debug.gfx.saturation", "Saturation", _saturation.Text, post.Saturation, 0.5f, 1.5f);
            if (saturation != post.Saturation) post.SetSaturation(saturation);
            if (GraphicsButton(NextRow("debug.gfx.reset", row), "Reset", "debug.gfx.reset")) post.ResetAdjustments();
            UiTourRunner.EndScrollView();
            GUI.skin = skin;

            if (release) ReleaseGraphicsPointer();
            else if (_graphicsDebugCaptured) _graphicsDebugHotControl = GUIUtility.hotControl;
        }

        private static void DrawHotkeys(Rect hud)
        {
            GUI.Box(hud, GUIContent.none, HomeSkin.ShortcutPanel);
            bool compact = hud.height <= HotkeysCompactHeight;
            float step = 19f, column = (hud.width - 14f) / (compact ? 2f : 1f);
            float badgeWidth = compact ? 39f : 52f;
            for (int i = 0; i < PauseHotkeys.Length; i++)
            {
                int columnIndex = compact ? i / 5 : 0;
                int row = compact ? i % 5 : i;
                float x = hud.x + 7f + columnIndex * column, y = hud.y + 7f + row * step;
                var hotkey = PauseHotkeys[i];
                UiControls.Kbd(new Rect(x, y, badgeWidth, 16f), hotkey.key);
                GUI.Label(new Rect(x + badgeWidth + 5f, y, column - badgeWidth - 8f, 16f), hotkey.description, HomeSkin.HotkeyText);
            }
        }

        private void DrawPreview(Rect body)
        {
            const float inset = 12f, rowHeight = 54f, gap = 14f, headingHeight = 20f;
            int recent = _previewRecentIndex;
            if (recent < 0 || recent >= _cardName.Length) return;

            var back = new Rect(body.x + inset, body.y + inset, 76f, 30f);
            UiTourRunner.RecordControl("preview.back", back);
            if (UiControls.Secondary(back, "← Back")) { ClosePreview(); return; }
            float titleX = back.xMax + 10f;
            GUI.Label(new Rect(titleX, back.y, body.xMax - inset - titleX, back.height), _cardName[recent], HomeSkin.CardName);
            float x = back.x, width = body.width - inset * 2f;
            GUI.Label(new Rect(x, back.yMax + 3f, width, 20f), _cardMeta[recent], HomeSkin.CardRegion);
            bool tight = width < 460f;
            float statusY = back.yMax + 26f;
            float cacheX = tight ? x : x + 192f;
            float cacheY = statusY + (tight ? 21f : 0f);
            GUI.Label(new Rect(x, statusY, tight ? width : 186f, 20f), _previewVisited, HomeSkin.Mono);
            var cache = _placeCacheInfo[recent];
            int badge = cache.State == PlaceCacheState.Saved ? 1 : cache.State == PlaceCacheState.PartlySaved ? 2 : 0;
            GUI.Label(new Rect(cacheX, cacheY, Mathf.Min(188f, body.xMax - inset - cacheX - 62f), 20f), cache.StatusText, HomeSkin.Badge[badge]);
            GUI.Label(new Rect(Mathf.Min(cacheX + 192f, body.xMax - inset - 58f), cacheY, 58f, 20f), cache.SizeText, HomeSkin.Badge[3]);

            float y = cacheY + 27f;
            var view = new Rect(x, y, width, Mathf.Max(0f, body.yMax - inset - y));
            if (UiTourRunner.Active) PreviewViewportForTour = view;
            bool wide = width >= 680f;
            float mapHeight = wide ? Mathf.Max(230f, view.height) : Mathf.Clamp(view.height - 116f, 200f, 364f);
            const float flyHeight = 36f;
            float controlsHeight = flyHeight + gap + headingHeight + (_previewRaces.Length == 0 ? 62f : _previewRaces.Length * rowHeight);
            float totalHeight = wide ? Mathf.Max(mapHeight, controlsHeight) : mapHeight + gap + controlsHeight;
            bool scroll = totalHeight > view.height;
            float contentWidth = Mathf.Max(0f, width - (scroll ? 12f : 0f));
            _previewScroll = UiTourRunner.BeginScrollView(view, _previewScroll, new Rect(0f, 0f, contentWidth, totalHeight), false, scroll);
            float mapWidth = wide ? Mathf.Floor((contentWidth - gap) * 0.58f) : contentWidth;
            _previewMap.DrawPreview(new Rect(0f, 0f, mapWidth, mapHeight),
                _previewRace >= 0 && _previewRacePoints != null ? _previewRacePoints[_previewRace] : null);
            float modeX = wide ? mapWidth + gap : 0f;
            float modeY = wide ? 0f : mapHeight + gap;
            float modeWidth = contentWidth - modeX;
            var fly = new Rect(modeX, modeY, modeWidth, flyHeight);
            UiTourRunner.RecordControl("preview.fly_now", fly);
            bool enter = UiControls.FlyNow(fly, true);
            modeY += flyHeight + gap;
            GUI.Label(new Rect(modeX, modeY, modeWidth, headingHeight), "Built Races", HomeSkin.Heading);
            modeY += headingHeight;
            if (_previewRaces.Length == 0)
                GUI.Label(new Rect(modeX, modeY, modeWidth, 54f),
                    "No races built for this map yet — build one from Pause → Race Builder", HomeSkin.Note);

            int startRace = -1;
            for (int i = 0; i < _previewRaces.Length; i++, modeY += rowHeight)
            {
                var row = new Rect(modeX, modeY, modeWidth, 48f);
                var start = new Rect(row.xMax - 68f, row.y + 8f, 60f, 32f);
                var rowBody = Rect.MinMaxRect(row.x, row.y, start.x - 4f, row.yMax);
                if (UiTourRunner.Active)
                {
                    UiTourRunner.RecordControl(TourControlId("preview.race.", i), rowBody);
                    UiTourRunner.RecordControl(TourControlId("preview.race.", i, ".start"), start);
                }
                bool selected = i == _previewRace;
                if (Event.current.type == EventType.Repaint)
                    HomeSkin.Card.Draw(row, GUIContent.none, rowBody.Contains(Event.current.mousePosition), false, selected, false);
                GUI.Label(new Rect(row.x + 9f, row.y + 4f, rowBody.width - 9f, 20f), _previewRaces[i].Name, HomeSkin.Heading);
                const float raceBadgeWidth = 93f;
                GUI.Label(new Rect(row.x + 9f, row.y + 25f, rowBody.width - raceBadgeWidth - 17f, 16f), _previewRaceDetails[i], HomeSkin.CardRegion);
                GUI.Label(new Rect(rowBody.xMax - raceBadgeWidth, row.y + 24f, raceBadgeWidth, 18f),
                    _previewRaces[i].IsLap ? "Lap" : "Point-to-Point", HomeSkin.Badge[0]);

                bool enabled = GUI.enabled;
                GUI.enabled = enabled && !string.IsNullOrEmpty(_previewRaces[i].Id) && _previewRaces[i].GateCount >= 2;
                if (UiControls.Secondary(start, "Start")) startRace = i;
                GUI.enabled = enabled;
                if (GUI.Button(rowBody, GUIContent.none, GUIStyle.none)) _previewRace = selected ? -1 : i;
            }

            UiTourRunner.EndScrollView();
            if (startRace >= 0 || enter) LaunchPreview(startRace);
        }

        private void DrawMoon(Rect body)
        {
            float x = body.x + 16f, y = body.y + 12f;
            GUI.Label(new Rect(x, y, body.width - 120f, 32f), "The Moon", HomeSkin.Heading);
            var back = new Rect(body.xMax - 96f, y, 80f, 32f);
            UiTourRunner.RecordControl("home.moon.back", back);
            if (UiControls.Secondary(back, "Back"))
            {
                CloseMoonPanel();
                return;
            }

            bool hasToken = ViewerKey.CesiumIonToken.Length > 0;
            if (hasToken && UiControls.ToggleRow(new Rect(x, y + 40f, 190f, 32f), "Change token", _changeMoonToken) != _changeMoonToken)
            {
                _changeMoonToken = !_changeMoonToken;
                _moonTokenInput = _moonError = "";
                GUIUtility.keyboardControl = 0;
            }
            y += hasToken ? 78f : 42f;
            bool editToken = !hasToken || _changeMoonToken;
            var sites = PlaceController.MoonSites;
            float viewW = Mathf.Min(480f, body.width - 32f);
            float viewH = Mathf.Max(0f, body.yMax - y - 12f);
            float tokenH = editToken ? (_moonError.Length > 0 ? 180f : 140f) : 0f;
            float contentH = tokenH + sites.Length * 44f;
            float width = viewW - (contentH > viewH ? 18f : 0f);
            _moonScroll = UiTourRunner.BeginScrollView(new Rect(x, y, viewW, viewH), _moonScroll, new Rect(0f, 0f, width, contentH));
            if (editToken)
            {
                GUI.Label(new Rect(0f, 0f, width, 62f),
                    "Cesium Moon Terrain (NASA LRO 3D Tiles) requires a free Cesium ion access token. Paste your token below (saved locally, never logged).", HomeSkin.Note);
                GUI.SetNextControlName("moontoken");
                _moonTokenInput = GUI.TextField(new Rect(0f, 64f, width, 32f), _moonTokenInput);
                Typing = GUI.GetNameOfFocusedControl() == "moontoken";
                if (UiControls.Primary(new Rect(0f, 102f, 126f, 32f), "Save token"))
                {
                    if (ViewerKey.SaveCesiumToken(_moonTokenInput))
                    {
                        _moonTokenInput = _moonError = "";
                        _changeMoonToken = Typing = false;
                        GUIUtility.keyboardControl = 0;
                    }
                    else _moonError = "Paste a valid Cesium ion access token (no spaces).";
                }
                if (_moonError.Length > 0) GUI.Label(new Rect(0f, 138f, width, 40f), _moonError, HomeSkin.Note);
            }
            var place = PlaceController.Instance;
            bool wasEnabled = GUI.enabled;
            GUI.enabled = wasEnabled && hasToken && place;
            int landingSite = -1;
            for (int i = 0; i < sites.Length; i++)
                if (UiControls.Primary(new Rect(0f, tokenH + i * 44f, width, 38f), sites[i].label))
                    landingSite = i;
            GUI.enabled = wasEnabled;
            UiTourRunner.EndScrollView();
            if (landingSite >= 0)
            {
                CloseGraphicsDebug();
                place.GoToMoon(landingSite);
                CloseMoonPanel();
            }
        }

        private static void DrawBar(Rect r)
        {
            HomeSkin.Reticle(new Rect(r.x + 4f, r.center.y - 10f, 20f, 20f), HomeSkin.Signal);
            GUI.Label(new Rect(r.x + 38f, r.y, r.width - 38f, r.height), "Liftoff Earth", r.width >= 560f ? HomeSkin.Title : HomeSkin.Heading);
        }

        private void DrawPlaces(Rect r)
        {
            if (r.height < 42f) return;
            UiTourRunner.RecordControl("home.places.panel", r);
            float addW = Mathf.Min(122f, r.width - 8f);
            var addPlace = new Rect(r.xMax - addW - 4f, r.y, addW, 34f);
            UiTourRunner.RecordControl("home.add_place", addPlace);
            if (UiControls.Secondary(addPlace, "+ Add place")) OpenPicker();
            var p = PlaceController.Instance;
            int n = p ? p.RecentCount : 0;
            int total = n + 1;
            float header = 36f;
            if (n > 0)
            {
                float sortW = r.width - addW - 16f;
                bool stackSort = sortW < 156f;
                float sortY = r.y + (stackSort ? header : 0f);
                if (stackSort)
                {
                    sortW = r.width - 8f;
                    header += 38f;
                }
                sortW = stackSort ? (Mathf.Min(sortW, 260f) - 12f) : sortW;
                int selected = UiControls.Segmented(new Rect(r.x + 4f, sortY, sortW, 32f), SortLabels, (int)p.SortMode);
                if (selected != (int)p.SortMode)
                {
                    p.SortMode = (PlaceController.PlaceSortMode)selected;
                    _sortedPlaces = p.GetSortedRecentIndices(p.SortMode);
                    _selected = 0;
                    _scroll = Vector2.zero;
                    _confirmRemove = -1;
                }
            }
            if (r.height <= header) return;
            var view = new Rect(r.x, r.y + header, r.width, r.height - header);
            if (_scrollToSelected && Event.current.type == EventType.Layout)
            {
                // Bring the keyboard selection on screen; the wheel scrolls freely otherwise.
                _scrollToSelected = false;
                float sy = _selected * Row;
                if (sy < _scroll.y) _scroll.y = sy;
                else
                {
                    float end = sy + (_selected == n ? MoonRow : Row);
                    if (end > _scroll.y + view.height) _scroll.y = end - view.height;
                }
            }
            float listHeight = n * Row + MoonRow;
            float innerW = view.width - (listHeight > view.height ? 14f : 0f);
            if (Event.current.type == EventType.Layout)
            {
                Vector2 mouse = Event.current.mousePosition;
                if (mouse != _thumbnailMouse) _pointerChoosesThumbnail = true;
                _thumbnailMouse = mouse;
                _thumbnailHoverRow = -1;
                if (_pointerChoosesThumbnail && view.Contains(mouse))
                {
                    Vector2 at = mouse - view.position + _scroll;
                    int row = Mathf.Min(n, Mathf.FloorToInt(at.y / Row));
                    if (row >= 0 && row <= n)
                    {
                        var hit = new Rect(4f, row * Row + 4f, innerW - 8f, row == n ? MoonRow - 8f : CardH);
                        if (hit.Contains(at)) _thumbnailHoverRow = row;
                    }
                }
            }
            _scroll = UiTourRunner.BeginScrollView(view, _scroll, new Rect(0, 0, innerW, listHeight));
            if (UiTourRunner.Active) _tourPlaceClip = new Rect(0f, _scroll.y, innerW, view.height);
            int first = Mathf.Max(0, (int)(_scroll.y / Row)), last = Mathf.Min(total - 1, (int)((_scroll.y + view.height) / Row));
            for (int i = first; i <= last; i++)
            {
                var card = new Rect(4f, i * Row + 4f, innerW - 8f, i == n ? MoonRow - 8f : CardH);
                if (i == n ? DrawMoonCard(i, card) : i < _sortedPlaces.Count &&
                    _sortedPlaces[i] < _cardName.Length && DrawCard(p, i, _sortedPlaces[i], card)) break;
            }
            UiTourRunner.EndScrollView();
        }

        private void RecordPlaceControl(string id, Rect rect)
        {
            if (UiTourRunner.Active && rect.yMin >= _tourPlaceClip.yMin && rect.yMax <= _tourPlaceClip.yMax)
                UiTourRunner.RecordControl(id, rect);
        }

        /// <summary>One place card. Returns true when the list changed or a flight started (stop drawing this pass).</summary>
        private bool DrawCard(PlaceController p, int row, int recentIndex, Rect card)
        {
            int i = recentIndex;
            bool selected = row == _selected, confirm = recentIndex == _confirmRemove;
            var e = Event.current;
            if (e.type == EventType.Repaint) HomeSkin.Card.Draw(card, GUIContent.none, card.Contains(e.mousePosition), false, selected, false);
            if (selected) HomeSkin.Brackets(new Rect(card.x - 3f, card.y - 3f, card.width + 6f, card.height + 6f), HomeSkin.Signal, 12f, 2f);

            const float pad = 10f;
            float bx = card.x + pad;
            if (confirm)
            {
                GUI.Label(new Rect(bx, card.y + 6f, card.width - 2f * pad, 30f), "Remove place & delete cached tiles?", HomeSkin.Badge[2]);
                var confirmRemove = new Rect(card.xMax - 216f, card.y + 42f, 108f, 30f);
                var confirmKeep = new Rect(card.xMax - 102f, card.y + 42f, 92f, 30f);
                if (row == 0) RecordPlaceControl("home.place.0.confirm_remove", confirmRemove);
                if (UiControls.Danger(confirmRemove, "Remove"))
                {
                    _confirmRemove = -1;
                    p.RemoveRecent(recentIndex, true);
                    RefreshCards();
                    return true;
                }
                if (row == 0) RecordPlaceControl("home.place.0.confirm_keep", confirmKeep);
                if (UiControls.Secondary(confirmKeep, "Keep")) _confirmRemove = -1;
                if (GUI.Button(card, GUIContent.none, GUIStyle.none)) _confirmRemove = -1;
                return false;
            }
            Rect fly = new Rect(card.xMax - 104f, card.y + 8f, 94f, 30f);
            Rect remove = new Rect(fly.x - 34f, fly.y, 30f, 30f);
            Rect star = new Rect(remove.x - 32f, fly.y, 30f, 30f);
            const float textGap = 6f;
            float textWidth = Mathf.Max(0f, star.x - bx - textGap * 3f);
            float nameWidth = Mathf.Min(TextWidth(_cardName[i], HomeSkin.CardName), textWidth * 0.55f);
            float metaWidth = Mathf.Min(TextWidth(_cardInlineMeta[i], HomeSkin.CardMeta), (textWidth - nameWidth) * 0.72f);
            float metaX = bx + nameWidth + textGap;
            float visitedX = metaX + metaWidth + textGap;
            GUI.Label(new Rect(bx, fly.y, nameWidth, fly.height), _cardName[i], HomeSkin.CardName);
            GUI.Label(new Rect(metaX, fly.y, metaWidth, fly.height), _cardInlineMeta[i], HomeSkin.CardMeta);
            GUI.Label(new Rect(visitedX, fly.y, textWidth - nameWidth - metaWidth, fly.height), _cardVisited[i], HomeSkin.CardVisited);
            if (row == 0) RecordPlaceControl("home.place.0.star", star);
            if (UiTourRunner.Active && UiTourRunner.TrackedRecentIndex == recentIndex)
                RecordPlaceControl("home.place.tracked.star", star);
            if (UiControls.IconButton(star, p.RecentFavorite(i) ? HomeSkin.StarFilled : HomeSkin.StarOutline, p.RecentFavorite(i) ? HomeSkin.Arm : HomeSkin.Faint))
            {
                p.ToggleFavorite(recentIndex);
                int selectedIndex = _selected < _sortedPlaces.Count ? _sortedPlaces[_selected] : -1;
                _sortedPlaces = p.GetSortedRecentIndices(p.SortMode);
                _selected = selectedIndex < 0 ? _sortedPlaces.Count : _sortedPlaces.IndexOf(selectedIndex);
                return true;
            }
            if (row == 0) RecordPlaceControl("home.place.0.remove", remove);
            if (UiControls.DangerIconButton(remove, HomeSkin.Close)) { _confirmRemove = recentIndex; return false; }

            PlaceCacheInfo info = _placeCacheInfo[i];
            int kind = info.State == PlaceCacheState.Saved ? 1 : info.State == PlaceCacheState.PartlySaved ? 2 : 0;
            Rect clear = new Rect(card.xMax - 40f, card.y + 44f, 30f, 30f);
            float cacheRight = info.CanClear ? clear.x - 6f : card.xMax - pad;
            var size = new Rect(cacheRight - 56f, clear.y, 56f, clear.height);
            GUI.Label(new Rect(bx, clear.y, 40f, clear.height), "Cache", HomeSkin.CacheHeading);
            string status = CardCacheStatus(info);
            float statusWidth = Mathf.Min(TextWidth(status, HomeSkin.Badge[kind]), Mathf.Max(0f, size.x - bx - 50f));
            GUI.Label(new Rect(bx + 42f, clear.y + 6f, statusWidth, 18f), status, HomeSkin.Badge[kind]);
            GUI.Label(size, info.SizeText, HomeSkin.Badge[3]);
            if (info.CanClear)
            {
                if (UiTourRunner.Active) RecordPlaceControl(TourControlId("home.place.", row, ".cache_clear"), clear);
                if (UiControls.DangerIconButton(clear, HomeSkin.Trash))
                {
                    ResearchTileCacheHost.DeletePlaceCache(p.RecentLat(recentIndex), p.RecentLon(recentIndex), OnPlaceCacheCleared);
                    return false;
                }
            }
            if (UiTourRunner.Active)
            {
                if (row == 0) RecordPlaceControl("home.place.0.card", card);
                RecordPlaceControl(row == 0 ? "home.place.0.fly" : TourControlId("home.place.", row, ".fly"), fly);
                var safeRow = new Rect(bx, clear.y, Mathf.Max(0f, cacheRight - bx), clear.height);
                Rect visibleRow = Rect.MinMaxRect(safeRow.xMin, Mathf.Max(safeRow.yMin, _tourPlaceClip.yMin),
                    safeRow.xMax, Mathf.Min(safeRow.yMax, _tourPlaceClip.yMax));
                if (visibleRow.height > 0f) RecordPlaceControl(row == 0 ? "home.place.0.row" : TourControlId("home.place.", row, ".row"), visibleRow);
            }
            if (UiControls.FlyNow(fly, selected)) { _selected = row; Load(p, recentIndex); return true; }
            if (GUI.Button(card, GUIContent.none, GUIStyle.none))
            {
                _selected = row;
                OpenPreview(recentIndex);
                return true;
            }
            return false;
        }

        private static string CardCacheStatus(PlaceCacheInfo info)
        {
            switch (info.State)
            {
                case PlaceCacheState.CacheOff: return info.CanClear ? "Off · saved on disk" : "Off · streams live";
                case PlaceCacheState.NotSaved: return "On · empty";
                case PlaceCacheState.Checking: return "Checking…";
                case PlaceCacheState.Inactive: return UiTourRunner.SuppressDiskWrites ? "Paused · UI tour" : "Unavailable";
                default: return info.StatusText;
            }
        }

        private static float TextWidth(string text, GUIStyle style)
        {
            Measure.text = text;
            return Mathf.Ceil(style.CalcSize(Measure).x);
        }

        private bool DrawMoonCard(int i, Rect card)
        {
            bool selected = i == _selected;
            var e = Event.current;
            if (e.type == EventType.Repaint) HomeSkin.Card.Draw(card, GUIContent.none, card.Contains(e.mousePosition), false, selected, false);
            if (selected) HomeSkin.Brackets(new Rect(card.x - 3f, card.y - 3f, card.width + 6f, card.height + 6f), HomeSkin.Signal, 12f, 2f);

            const float btnW = 116f, pad = 20f;
            float textW = card.width - pad - btnW - 28f;
            GUI.Label(new Rect(card.x + pad, card.y + 12f, textW, 28f), "The Moon", HomeSkin.CardName);
            GUI.Label(new Rect(card.x + pad, card.y + 41f, card.width - pad * 2f, 18f), "NASA LRO 3D Terrain · 3 landing sites", HomeSkin.CardRegion);
            GUI.Label(new Rect(card.x + pad, card.y + 60f, card.width - pad * 2f, 21f), "Shackleton Crater · Apollo 11 · Tycho Crater", HomeSkin.Note);

            var badge = HomeSkin.Badge[_moonBadgeKind];
            if (_moonBadgeW < 0f) { Measure.text = _moonBadge; _moonBadgeW = badge.CalcSize(Measure).x; }
            GUI.Label(new Rect(card.x + pad, card.y + 84f, Mathf.Min(_moonBadgeW, card.width - pad - 52f), 22f), _moonBadge, badge);

            Rect fly = new Rect(card.xMax - 16f - btnW, card.y + 9f, btnW, 30f);
            RecordPlaceControl("home.moon.card", fly);
            bool go = selected ? UiControls.Primary(fly, "Fly here") : UiControls.Secondary(fly, "Fly here");
            HomeSkin.Fill(new Rect(fly.xMax - 18f, fly.y + 10f, 10f, 10f), HomeSkin.Chevron, selected ? HomeSkin.Ink : HomeSkin.Signal);
            if (go || GUI.Button(card, GUIContent.none, GUIStyle.none))
            {
                _selected = i;
                _settingsOpen = false;
                _moonPanel = true;
                return true;
            }
            return false;
        }

        private float SideHeight() => _picker || _moonPanel || PreviewOpenForTour
            ? 0f : _settingsOpen ? SettingsOpenH : SettingsClosedH;

        private void DrawThumbnail(Rect card)
        {
            if (card.height <= 0f) return;
            UiTourRunner.RecordControl("home.thumbnail", card);
            int row = _thumbnailHoverRow >= 0 ? _thumbnailHoverRow : _selected;
            int recent = row < _sortedPlaces.Count ? _sortedPlaces[row] : -1;
            if (recent >= _cardName.Length) recent = -1;
            Texture2D texture = recent >= 0 && _cardThumbnails != null && recent < _cardThumbnails.Length ? _cardThumbnails[recent] : null;
            bool moon = _sortedPlaces.Count > 0 || _thumbnailHoverRow == 0;
            string title = recent >= 0 ? _cardName[recent] : moon ? "The Moon" : "Recent places";
            string detail = recent >= 0 ? _cardMeta[recent] : moon ? "NASA LRO 3D Terrain" : "Add a place to get started";
            string placeholder = recent >= 0 ? "Fly here once to capture a preview snapshot" : "";

            GUI.Box(card, GUIContent.none, HomeSkin.Glass);
            float height = card.height - ThumbnailInset - ThumbnailCaption;
            float width = height * ThumbnailAspect;
            var picture = new Rect(card.center.x - width * 0.5f, card.y + ThumbnailInset, width, height);
            UiControls.InsetCard(picture);
            if (Event.current.type == EventType.Repaint && texture)
                GUI.DrawTexture(picture, texture, ScaleMode.ScaleAndCrop);
            GUI.Label(new Rect(picture.x + 10f, picture.y, picture.width - 20f, picture.height),
                texture ? "" : placeholder, HomeSkin.ThumbnailPlaceholder);
            HomeSkin.Brackets(picture, HomeSkin.Signal, 10f, 1f);

            float x = card.x + ThumbnailInset, captionWidth = card.width - 2f * ThumbnailInset;
            GUI.Label(new Rect(x, picture.yMax + 8f, captionWidth, 23f), title, HomeSkin.CardName);
            GUI.Label(new Rect(x, picture.yMax + 32f, captionWidth, 18f), detail, HomeSkin.CardMeta);
        }

        private void DrawSide(Rect r)
        {
            if (r.height < SettingsClosedH) return;
            UiTourRunner.RecordControl("home.side.panel", r);
            DrawSettings(r);
        }

        private void DrawSettings(Rect r)
        {
            if (_settingsOpen) GUI.Box(r, GUIContent.none, HomeSkin.Glass);
            var head = new Rect(r.x, r.y, r.width, SettingsClosedH);
            UiTourRunner.RecordControl("home.settings.toggle", head);
            if (GUI.Button(head, "Settings", HomeSkin.Expander)) _settingsOpen = !_settingsOpen;
            GUI.Label(new Rect(head.x + 90f, head.y, head.width - 124f, head.height), ViewerKey.Config.PresetName, HomeSkin.SettingsSummary);
            HomeSkin.Fill(new Rect(head.xMax - 28f, head.center.y - 9f, 18f, 18f),
                _settingsOpen ? HomeSkin.CaretUp : HomeSkin.CaretDown, HomeSkin.Text);
            if (!_settingsOpen) return;

            float x = 0f, iw = r.width - 28f, y = 4f;
            const float cacheHeight = 58f, contentHeight = 174f;
            float availableHeight = Mathf.Max(0f, r.height - SettingsClosedH - 6f);
            Rect viewport = new Rect(r.x + 14f, head.yMax + 2f, iw, availableHeight);
            bool scroll = contentHeight > availableHeight;
            float contentWidth = iw - (scroll ? 12f : 0f);
            _settingsScroll = UiTourRunner.BeginScrollView(viewport, _settingsScroll,
                new Rect(0f, 0f, contentWidth, contentHeight), false, scroll);
            GUI.Label(new Rect(x, y, contentWidth, 18f), "Tile detail", HomeSkin.Note);
            y += 22f;
            int selected = SelectedDetail();
            int nextSelected = UiControls.Segmented(new Rect(x, y, contentWidth, 32f), DetailLabels, selected, "home.settings.detail");
            if (nextSelected != selected && nextSelected >= 0)
            {
                WorldTiles.Instance?.SetPreset(nextSelected);
                if (_cacheOn) RequestStats();
            }
            y += 40f;
            bool cacheOn = ViewerKey.Config.researchTileCache;
            var tileCache = new Rect(x, y, contentWidth, cacheHeight);
            bool nextCacheOn = UiControls.ToggleRow(tileCache, "Tile cache", _cacheSummary, cacheOn, "home.settings.tile_cache");
            if (nextCacheOn != cacheOn)
            {
                ViewerKey.SetResearchTileCache(nextCacheOn);
                ResearchTileCacheHost.SetEnabled(nextCacheOn);
                WorldTiles.Instance?.SyncCacheMode();
                RequestStats();
            }
            if (UiControls.Secondary(new Rect(x, tileCache.yMax + 6f, contentWidth, 32f), "Open Cache Folder"))
                ResearchTileCacheHost.OpenCacheFolder();
            UiTourRunner.EndScrollView();
        }
    }
}
