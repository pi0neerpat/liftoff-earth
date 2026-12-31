using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using CesiumForUnity;
using UnityEngine;
using UnityEngine.Networking;

namespace LiftoffPassthru
{
    /// <summary>
    /// Plan U5: search a place (address, landmark or "lat, lon"), move the map origin there on the single tileset
    /// (KTD5), find a launch spot on open street-level ground, and (re)link Liftoff there. Search starts from Home.
    /// Typed coordinates are parsed locally; anything else goes to Google's Geocoding API on the same key (KTD7).
    /// </summary>
    internal sealed class PlaceController : MonoBehaviour
    {
        internal static PlaceController Instance;
        /// <summary>One-line status for the on-screen display.</summary>
        internal static string Status = "";
        private static float _statusClearAt;

        internal static void SetTransientStatus(string text, float seconds = 3f)
        {
            Status = text;
            _statusClearAt = Time.unscaledTime + seconds;
        }
        internal string CurrentLabel { get; private set; } = "";
        public string CurrentPlaceShortName => ShortName(CurrentLabel);
        internal bool CurrentIsMoon => WorldTiles.Instance && WorldTiles.Instance.IsMoon;
        internal static readonly (string label, double lat, double lon)[] MoonSites =
        {
            ("Moon · Shackleton Crater", -89.54, 129.78),
            ("Moon · Apollo 11 (Sea of Tranquility)", 0.6741, 23.4730),
            ("Moon · Tycho Crater", -43.31, -11.36),
        };

        [Serializable] private class RecentPlace { public string label; public double lat, lon; public long lastPlayedUtc, visited; public bool favorite, elevationChecked, elevationAvailable; public int elevationAttempts; public double elevation; }
        [Serializable] private class RecentFile { public RecentPlace[] places = new RecentPlace[0]; }
        private RecentPlace[] _recent = new RecentPlace[0];
        internal int RecentCount => _recent.Length;
        internal string RecentLabel(int i) => _recent[i].label;
        internal double RecentLat(int i) => _recent[i].lat;
        internal double RecentLon(int i) => _recent[i].lon;
        /// <summary>Unix seconds of the last visit, 0 for places saved before visits were recorded.</summary>
        internal long RecentVisited(int i) => _recent[i].lastPlayedUtc;
        internal bool RecentFavorite(int i) => _recent[i].favorite;
        public enum PlaceSortMode { Favorites, Recent, Alphabetical }
        public PlaceSortMode SortMode { get; set; } = PlaceSortMode.Favorites;

        public List<int> GetSortedRecentIndices(PlaceSortMode mode)
        {
            var indices = new List<int>();
            for (int i = 0; i < _recent.Length; i++) indices.Add(i);
            indices.Sort((a, b) =>
            {
                var x = _recent[a]; var y = _recent[b];
                if (mode == PlaceSortMode.Favorites && x.favorite != y.favorite) return x.favorite ? -1 : 1;
                if (mode != PlaceSortMode.Alphabetical) { int recent = y.lastPlayedUtc.CompareTo(x.lastPlayedUtc); if (recent != 0) return recent; }
                return string.Compare(ShortName(x.label), ShortName(y.label), StringComparison.OrdinalIgnoreCase);
            });
            return indices;
        }

        public void ToggleFavorite(int recentIndex)
        {
            if (recentIndex < 0 || recentIndex >= _recent.Length) return;
            var place = _recent[recentIndex];
            place.favorite = !place.favorite;
            if (!SaveRecent()) place.favorite = !place.favorite;
        }
        internal bool InitialElevation(out float ground)
        {
            if (CurrentIsMoon) { ground = 0f; return false; }
            var wt = WorldTiles.Instance;
            var origin = wt ? wt.Georeference : null;
            if (origin && (Math.Abs(origin.latitude - _currentLat) > 1e-7 ||
                Math.Abs(MapPicker.WrapLon(origin.longitude - _currentLon)) > 1e-7))
            { ground = 0f; return false; }
            foreach (var p in _recent)
                if (Math.Abs(p.lat - _currentLat) <= 1e-7 && Math.Abs(p.lon - _currentLon) <= 1e-7 && p.elevationAvailable && ValidElevation(p.elevation))
                {
                    // Unity y 0 is the georeference origin height (config startHeight at launch, 0 after GoTo).
                    ground = (float)(p.elevation - (origin ? origin.height : 0.0)); return true;
                }
            ground = 0f; return false;
        }
        /// <summary>The place the world is centred on (the map picker opens here).</summary>
        internal double CurrentLat => _currentLat;
        internal double CurrentLon => _currentLon;
        public void RemoveRecent(int i, bool deleteCachedTiles = true)
        {
            if (i < 0 || i >= _recent.Length) return;
            double lat = _recent[i].lat, lon = _recent[i].lon;
            var old = _recent;
            var places = new List<RecentPlace>(_recent);
            places.RemoveAt(i);
            _recent = places.ToArray();
            if (!SaveRecent()) { _recent = old; return; }
            PlaceThumbnailStore.DeleteThumbnail(lat, lon);
            if (deleteCachedTiles) ResearchTileCacheHost.DeletePlaceCache(lat, lon);
        }
        private readonly HashSet<string> _geocodingRecent = new HashSet<string>();
        private readonly HashSet<UnityWebRequest> _activeRequests = new HashSet<UnityWebRequest>();
        private bool _shuttingDown;
        private bool IsShuttingDown => _shuttingDown || ViewerBoot.IsQuitting;
        private bool _busy;
        private bool _placesAutocompleteBlocked;
        private bool _autoLinkPending, _relinkWhenReady;
        private float _nextAutoLinkCheck;
        private Coroutine _wait, _linkRoutine;
        private float _nextLaunchGroundCheck;
        private int _launchGroundAdjustments;
        private bool _hasCustomStartSpot;
        private Vector3 _customStartSpot;
        private float _customStartYaw;
        internal bool HasCustomStartSpot => _hasCustomStartSpot;

        internal void SetCustomStartSpot(Vector3 spot, float yaw)
        {
            if (_wait != null) { StopCoroutine(_wait); _wait = null; }
            if (_linkRoutine != null) { StopCoroutine(_linkRoutine); _linkRoutine = null; }
            _linking = false;
            _relinkWhenReady = false;
            _hasCustomStartSpot = true;
            _customStartSpot = spot;
            _customStartYaw = yaw;
            _launchGroundAdjustments = 0;
            _autoLinkPending = false;
            var link = Link.Instance;
            if (link && link.LinkRequested) link.SetPadAndReset(spot, yaw);
            else if (link && link.LiftoffAlive && link.LiftoffState != Wire.StateMenu)
            {
                FlightCamera.RequestAutoGoggles();
                link.DoLink(spot, yaw);
                WorldStream.Instance?.NotifyReset(spot);
            }
        }
        private double _currentLat, _currentLon;

        [Serializable] private class GeoLoc { public double lat, lng; }
        [Serializable] private class GeoGeom { public GeoLoc location; }
        [Serializable] private class GeoComponent { public string long_name; public string[] types; }
        [Serializable] private class GeoResult { public string formatted_address; public GeoGeom geometry; public GeoComponent[] address_components; }
        [Serializable] private class GeoResp { public string status, error_message; public GeoResult[] results; }

        /// <summary>A number as typed or as found in a Maps URL, including forms that must be rejected (exponents, NaN, infinity).</summary>
        private const string Num = @"[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[-+]?\d+)?|[-+]?(?:nan|infinity|inf)";
        /// <summary>"lat, lon" or "lat lon". Anything that matches is handled locally and never sent to the Geocoding API.</summary>
        private static readonly Regex NumberPair = new Regex(@"^\s*(" + Num + @")\s*(?:,\s*|\s+)(" + Num + @")\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex PinData = new Regex(@"!3d(" + Num + @")!4d(" + Num + @")", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex AtView = new Regex(@"@(" + Num + @"),(" + Num + @")", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex GoogleHost = new Regex(@"^(?:www\.|maps\.)?google\.(?:com|com\.[a-z]{2}|co\.[a-z]{2}|[a-z]{2})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private const int MaxUrlLength = 16384;
        private const int MaxLabelLength = 120;
        private const int MaxRecent = 12;

        private void Awake()
        {
            Instance = this;
            LoadRecent();
            _currentLat = ViewerKey.Config.startLatitude;
            _currentLon = ViewerKey.Config.startLongitude;
            var thumbnails = GetComponent<PlaceThumbnailStore>() ?? gameObject.AddComponent<PlaceThumbnailStore>();
            thumbnails.NotifyPlaceLoad(_currentLat, _currentLon, isMoon: false, isShiftedLaunch: false);
            if (UiTourRunner.Active && _recent.Length == 0)
                _recent = new[] { new RecentPlace { label = "UI tour place", lat = _currentLat, lon = _currentLon } };
            ResearchTileCacheHost.SetActivePlace(_currentLat, _currentLon);
        }

        private void OnDestroy()
        {
            Shutdown();
            if (Instance == this) Instance = null;
        }

        internal void Shutdown()
        {
            if (_shuttingDown) return;
            _shuttingDown = true;
            PlaceThumbnailStore.Shutdown();
            var requests = new List<UnityWebRequest>(_activeRequests);
            _activeRequests.Clear();
            foreach (var req in requests)
            {
                try { req.Abort(); }
                catch (Exception e) { Debug.LogWarning($"ViewerDiagnostics shutdown phase=place_abort error={e.GetType().Name}"); }
            }
            try { StopAllCoroutines(); }
            finally
            {
                foreach (var req in requests)
                {
                    try { req.Dispose(); }
                    catch (Exception e) { Debug.LogWarning($"ViewerDiagnostics shutdown phase=place_dispose error={e.GetType().Name}"); }
                }
            }
        }

        private UnityWebRequestAsyncOperation SendTracked(UnityWebRequest req)
        {
            var operation = req.SendWebRequest();
            _activeRequests.Add(req);
            return operation;
        }

        // Search UI is part of HomeMenu; this component keeps the shared search and place-loading logic.

        // ---------- search ----------

        internal struct SearchResult { internal double Lat, Lon; internal string Label, PlaceId; internal bool Precise; }

        private IEnumerator Search(string query, Action<SearchResult[], string> completed)
        {
            _busy = true;
            double lat, lon; string label = query;
            switch (ParseMapLink(query, out lat, out lon, out string detail))
            {
                case MapLink.Coordinates:
                    completed(new[] { new SearchResult { Lat = lat, Lon = lon, Label = $"Google Maps {detail}", Precise = true } }, ""); _busy = false; yield break;
                case MapLink.Text:
                    query = label = detail; break;   // a Maps search or place name without coordinates: geocode the name
                case MapLink.ShortLink:
                    OpenInBrowser(query);
                    Status = "Short maps.app.goo.gl links cannot be read here (the viewer never follows links). It is open in your browser: copy the full URL from the address bar once it loads, then paste it.";
                    completed(null, Status); _busy = false; yield break;
                case MapLink.NoCoordinates:
                    OpenInBrowser(query);
                    Status = "That Maps link has no coordinates. It is open in your browser: click a pin or right-click What's here, then paste the new URL.";
                    completed(null, Status); _busy = false; yield break;
                case MapLink.Invalid:
                case MapLink.Unsupported:
                    Status = detail; completed(null, Status); _busy = false; yield break;
            }
            int pair = ParsePair(query, out lat, out lon);
            if (pair < 0) { Status = "Invalid coordinates: latitude -90..90, longitude -180..180, plain decimals"; completed(null, Status); _busy = false; yield break; }
            if (pair == 0)
            {
                if (ViewerKey.Key.Length == 0) { Status = "Searching by name needs the Google key (GOOGLE_MAPS_KEY)"; completed(null, Status); _busy = false; yield break; }
                Status = "Searching…";
                string url = "https://maps.googleapis.com/maps/api/geocode/json?address=" + Uri.EscapeDataString(query) + "&key=" + ViewerKey.Key;
                using (var req = UnityWebRequest.Get(url))
                {
                    yield return SendTracked(req);
                    _activeRequests.Remove(req);
                    if (req.result != UnityWebRequest.Result.Success) { Status = "Search failed: " + ViewerKey.Mask(req.error); completed(null, Status); _busy = false; yield break; }
                    GeoResp resp = null;
                    try { resp = JsonUtility.FromJson<GeoResp>(req.downloadHandler.text); } catch (Exception) { }
                    if (resp == null) { Status = "Search failed: unreadable answer"; completed(null, Status); _busy = false; yield break; }
                    if (resp.status == "REQUEST_DENIED")
                    {
                        Status = "Geocoding refused: enable the Geocoding API for this key in Google Cloud. " + ViewerKey.Mask(resp.error_message);
                        completed(null, Status); _busy = false; yield break;
                    }
                    if (resp.status != "OK" || resp.results == null || resp.results.Length == 0)
                    {
                        Status = $"No place found for \"{query}\" ({resp.status})"; completed(null, Status); _busy = false; yield break;
                    }
                    var found = new List<SearchResult>();
                    foreach (var result in resp.results)
                        if (found.Count < 5 && result.geometry != null && result.geometry.location != null)
                            found.Add(new SearchResult { Lat = result.geometry.location.lat, Lon = result.geometry.location.lng, Label = result.formatted_address ?? query });
                    if (found.Count == 0) { Status = $"No place found for \"{query}\" ({resp.status})"; completed(null, Status); _busy = false; yield break; }
                    completed(found.ToArray(), ""); _busy = false; yield break;
                }
            }
            completed(new[] { new SearchResult { Lat = lat, Lon = lon, Label = label, Precise = pair > 0 } }, "");
            _busy = false;
        }

        [Serializable] private class PlacePrediction { public string description, place_id; }
        [Serializable] private class PlacesResp { public string status, error_message; public PlacePrediction[] predictions; }

        internal static bool CanAutocomplete(string trimmed)
        {
            if (string.IsNullOrWhiteSpace(trimmed)) return false;
            string q = trimmed.Trim();
            return q.Length >= 3 && !q.Contains("://") && !Uri.TryCreate(q, UriKind.Absolute, out _) && !Regex.IsMatch(q, @"^[\w-]+(?:\.[\w-]+)+/") && ParsePair(q, out _, out _) == 0 && ParseMapLink(q, out _, out _, out _) == MapLink.None;
        }

        internal void AutocompleteFromHome(string query, Action<SearchResult[]> done)
        {
            if (IsShuttingDown) return;
            if (!CanAutocomplete(query)) { done?.Invoke(new SearchResult[0]); return; }
            StartCoroutine(Autocomplete(query.Trim(), done));
        }

        private IEnumerator Autocomplete(string query, Action<SearchResult[]> done)
        {
            if (ViewerKey.Key.Length == 0 || _placesAutocompleteBlocked || !CanAutocomplete(query))
            { yield return GeocodePredictions(query, done); yield break; }
            string url = "https://maps.googleapis.com/maps/api/place/autocomplete/json?input=" + Uri.EscapeDataString(query) + "&key=" + Uri.EscapeDataString(ViewerKey.Key);
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 15; yield return SendTracked(req);
                _activeRequests.Remove(req);
                PlacesResp resp = null;
                if (req.result == UnityWebRequest.Result.Success) try { resp = JsonUtility.FromJson<PlacesResp>(req.downloadHandler.text); } catch { }
                bool blocked = req.result == UnityWebRequest.Result.ConnectionError || req.responseCode == 403 || resp?.status == "REQUEST_DENIED";
                if (blocked || req.result != UnityWebRequest.Result.Success || resp == null)
                {
                    if (blocked) _placesAutocompleteBlocked = true;
                    yield return GeocodePredictions(query, done);
                    yield break;
                }
                var found = new List<SearchResult>();
                if (resp.status == "OK") foreach (var p in resp.predictions ?? new PlacePrediction[0])
                { if (found.Count == 5) break; if (!string.IsNullOrWhiteSpace(p?.description) && !string.IsNullOrWhiteSpace(p.place_id)) found.Add(new SearchResult { Label = p.description, PlaceId = p.place_id }); }
                done?.Invoke(found.ToArray());
            }
        }

        private IEnumerator GeocodePredictions(string query, Action<SearchResult[]> done)
        {
            if (ViewerKey.Key.Length == 0) { done?.Invoke(new SearchResult[0]); yield break; }
            string url = "https://maps.googleapis.com/maps/api/geocode/json?address=" + Uri.EscapeDataString(query) + "&key=" + Uri.EscapeDataString(ViewerKey.Key);
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 15; yield return SendTracked(req);
                _activeRequests.Remove(req);
                GeoResp resp = null;
                if (req.result == UnityWebRequest.Result.Success) try { resp = JsonUtility.FromJson<GeoResp>(req.downloadHandler.text); } catch { }
                var found = new List<SearchResult>();
                if (resp?.status == "OK") foreach (var r in resp.results ?? new GeoResult[0])
                { if (found.Count == 5) break; if (r?.geometry?.location != null && Valid(r.geometry.location.lat, r.geometry.location.lng)) found.Add(new SearchResult { Lat = r.geometry.location.lat, Lon = r.geometry.location.lng, Label = r.formatted_address ?? query }); }
                done?.Invoke(found.ToArray());
            }
        }

        internal void ResolveFromHome(SearchResult result, Action<SearchResult, string> done)
        {
            if (IsShuttingDown) return;
            if (string.IsNullOrEmpty(result.PlaceId)) { done?.Invoke(result, ""); return; }
            StartCoroutine(ResolvePlace(result, done));
        }

        private IEnumerator ResolvePlace(SearchResult result, Action<SearchResult, string> done)
        {
            string url = "https://maps.googleapis.com/maps/api/geocode/json?place_id=" + Uri.EscapeDataString(result.PlaceId) + "&key=" + Uri.EscapeDataString(ViewerKey.Key);
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 15; yield return SendTracked(req);
                _activeRequests.Remove(req);
                GeoResp resp = null;
                if (req.result == UnityWebRequest.Result.Success) try { resp = JsonUtility.FromJson<GeoResp>(req.downloadHandler.text); } catch { }
                if (resp?.status != "OK" || resp.results == null || resp.results.Length == 0 || resp.results[0]?.geometry?.location == null || !Valid(resp.results[0].geometry.location.lat, resp.results[0].geometry.location.lng))
                { done?.Invoke(default(SearchResult), "Could not resolve place"); yield break; }
                result.Lat = resp.results[0].geometry.location.lat; result.Lon = resp.results[0].geometry.location.lng;
                result.Label = resp.results[0].formatted_address ?? result.Label; result.Precise = true;
                done?.Invoke(result, "");
            }
        }

        internal void SearchFromHome(string query, Action<SearchResult[], string> completed)
        {
            if (IsShuttingDown) return;
            if (string.IsNullOrWhiteSpace(query)) return;
            if (_busy) { completed(null, "A search is already in progress"); return; }
            StartCoroutine(Search(query.Trim(), completed));
        }

        /// <summary>Moves the map origin to the place and links Liftoff when ready.</summary>
        internal void GoTo(double lat, double lon, string label, (double Lat, double Lon)? launch = null, bool forTour = false)
        {
            if (IsShuttingDown) return;
            _statusClearAt = 0f;
            if (!Valid(lat, lon)) { Status = "Coordinates must be finite and within latitude/longitude ranges"; return; }
            label = SanitizeHistoryLabel(label ?? "");
            var wt = WorldTiles.Instance;
            if (!wt || !wt.Georeference) { Status = "No tile world to move"; return; }
            _hasCustomStartSpot = false;
            var link = Link.Instance;
            if (link && link.LinkRequested) link.DoUnlink("moving to " + label);
            HomeMenu.Open = false;   // every load path ends in the flight view
            HomeMenu.ClearPause();
            wt.BeforePlaceChange(lat, lon);
            wt.SetBody(false);
            wt.Georeference.SetOriginLongitudeLatitudeHeight(launch?.Lon ?? lon, launch?.Lat ?? lat, 0.0);
            ResearchTileCacheHost.SetActivePlace(lat, lon);
            wt.AfterPlaceChange(lat, lon);
            if (launch.HasValue) ResearchTileCacheHost.SetFocus(launch.Value.Lat, launch.Value.Lon, 0.0);
            CurrentLabel = label;
            _currentLat = lat; _currentLon = lon;
            PlaceThumbnailStore.Instance?.NotifyPlaceLoad(lat, lon, isMoon: false, isShiftedLaunch: launch.HasValue);
            RaceController.Instance?.NotifyPlaceChanged(lat, lon, ShortName(label));
            WorldStream.Instance?.ClearCachedTiles();
            Status = $"{label} ({lat:0.0000}, {lon:0.0000}): loading";
            Debug.Log($"Place: {label} at {lat:0.0000}, {lon:0.0000}");
            if (!(forTour && UiTourRunner.Active))
            {
                AddRecent(label, lat, lon);
                StartCoroutine(LookupElevation(lat, lon));
            }
            StartPlaceWait(label);
        }

        internal void GoToMoon(int siteIndex = 0)
        {
            var site = MoonSites[Mathf.Clamp(siteIndex, 0, MoonSites.Length - 1)];
            GoToMoon(site.lat, site.lon, site.label);
        }

        internal void GoToMoon(double lat, double lon, string label)
        {
            if (IsShuttingDown) return;
            _statusClearAt = 0f;
            if (ViewerKey.CesiumIonToken.Length == 0) { Status = "Cesium ion token needed for the Moon"; return; }
            if (!Valid(lat, lon)) { Status = "Coordinates must be finite and within latitude/longitude ranges"; return; }
            var wt = WorldTiles.Instance;
            if (!wt) { Status = "No tile world to move"; return; }
            _hasCustomStartSpot = false;
            var link = Link.Instance;
            if (link && link.LinkRequested) link.DoUnlink("moving to " + label);
            HomeMenu.Open = false;
            HomeMenu.ClearPause();
            wt.BeforePlaceChange(lat, lon);
            ResearchTileCacheHost.ClearActivePlace();
            wt.SetBody(true);
            wt.Georeference.SetOriginLongitudeLatitudeHeight(lon, lat, 0.0);
            wt.AfterPlaceChange(lat, lon);
            WorldStream.Instance?.ClearCachedTiles();
            CurrentLabel = label;
            _currentLat = lat; _currentLon = lon;
            PlaceThumbnailStore.Instance?.NotifyPlaceLoad(lat, lon, isMoon: true, isShiftedLaunch: false);
            RaceController.Instance?.NotifyPlaceChanged(0, 0, "");
            Status = $"{label}: loading";
            StartPlaceWait(label);
        }

        private void StartPlaceWait(string label)
        {
            if (_wait != null) StopCoroutine(_wait);
            if (_linkRoutine != null) { StopCoroutine(_linkRoutine); _linkRoutine = null; }
            _linking = false;
            _launchGroundAdjustments = 0;
            _nextLaunchGroundCheck = 0f;
            _nextAutoLinkCheck = 0f;
            _autoLinkPending = true;
            _relinkWhenReady = true;
            FlightCamera.RequestAutoGoggles();
            _wait = StartCoroutine(WaitForGround(label));
        }

        internal void RequestAutoLink()
        {
            if (IsShuttingDown) return;
            var link = Link.Instance;
            if (link && link.LinkRequested) return;
            _nextAutoLinkCheck = 0f;
            _autoLinkPending = true;
            FlightCamera.RequestAutoGoggles();
        }

        private IEnumerator WaitForGround(string label)
        {
            float t0 = Time.unscaledTime;
            // Ground under the origin, then a short settle so neighbouring tiles load too.
            while (Time.unscaledTime - t0 < 30f && !WorldTiles.GroundAt(0f, 0f, out _)) yield return new WaitForSecondsRealtime(0.25f);
            if (!WorldTiles.GroundAt(0f, 0f, out _))
            {
                _relinkWhenReady = false;
                _wait = null;
                Status = $"{label}: no 3D coverage here (or still loading).";
                yield break;
            }
            yield return new WaitForSecondsRealtime(1.5f);
            _relinkWhenReady = false;
            _wait = null;
            Status = "";
            var link = Link.Instance;
            if (_autoLinkPending && !_linking && CanAutoLink(link)) LinkHere();
        }

        private static bool CanAutoLink(Link link) => !UiTourRunner.Active && !HomeMenu.Open && !HomeMenu.Paused && !KeyPrompt.Active && !SelfTest.Running &&
            link && !link.LinkRequested && link.LiftoffAlive && link.LiftoffState != Wire.StateMenu &&
            WorldTiles.Instance && WorldTiles.Instance.Tileset && WorldTiles.GroundAt(0f, 0f, out _);

        private void Update()
        {
            if (IsShuttingDown) return;
            if (_statusClearAt > 0f && Time.unscaledTime >= _statusClearAt)
            {
                Status = "";
                _statusClearAt = 0f;
            }

            var link = Link.Instance;
            if (_autoLinkPending && !_relinkWhenReady && !_linking && Time.unscaledTime >= _nextAutoLinkCheck)
            {
                _nextAutoLinkCheck = Time.unscaledTime + 0.25f;
                if (CanAutoLink(link)) LinkHere();
            }

            if (_hasCustomStartSpot || HomeMenu.Open || HomeMenu.Paused || SelfTest.Running || !link || !link.LinkRequested || !link.Spawned ||
                !(link.LiftoffStatus ?? "").StartsWith("launch hold", StringComparison.Ordinal) ||
                _launchGroundAdjustments >= 3 || Time.unscaledTime < _nextLaunchGroundCheck) return;

            _nextLaunchGroundCheck = Time.unscaledTime + 1f;
            var pad = link.PadV;
            if (WorldTiles.GroundAt(pad.x, pad.z, out float surfaceY, out _, WorldTiles.RefinedTileSpan) && surfaceY > pad.y + 0.75f)
            {
                _launchGroundAdjustments++;
                FlightCamera.RequestAutoGoggles();
                link.DoLink(new Vector3(pad.x, surfaceY + 0.05f, pad.z), link.PadYaw);
            }
        }

        // ---------- launch ----------

        private bool _linking;

        /// <summary>
        /// Links Liftoff at a launch spot found near the map origin, once the tiles around it have settled: Google serves
        /// coarse tiles first, and a spot picked on one can sit metres above the final ground.
        /// </summary>
        internal void LinkHere()
        {
            if (IsShuttingDown) return;
            if (_linking) return;
            bool autoLink = _autoLinkPending;
            _autoLinkPending = false;
            _linkRoutine = StartCoroutine(LinkWhenSettled(autoLink));
        }

        private IEnumerator LinkWhenSettled(bool autoLink)
        {
            _linking = true;
            yield return Settle();
            var link = Link.Instance;
            bool blocked = HomeMenu.Open || HomeMenu.Paused || KeyPrompt.Active || SelfTest.Running ||
                !link || link.LinkRequested || !link.LiftoffAlive || link.LiftoffState == Wire.StateMenu;
            if (autoLink && blocked) _autoLinkPending = !link || !link.LinkRequested;
            else if (link && _hasCustomStartSpot)
            {
                Status = "";
                if (autoLink) Debug.Log($"Auto-link: linking at {CurrentLabel}");
                link.DoLink(_customStartSpot, _customStartYaw);
            }
            else if (link)
            {
                if (FindLaunchSpot(out var spot))
                {
                    Status = "";
                    if (autoLink) Debug.Log($"Auto-link: linking at {CurrentLabel}");
                    link.DoLink(spot, 0f);
                }
                else if (autoLink && WorldTiles.Instance && WorldTiles.Instance.LoadDoneAt < 0f)
                {
                    _autoLinkPending = true;
                    _nextAutoLinkCheck = Time.unscaledTime + 2f;
                }
                else Status = "No open ground found near here: search another place";
            }
            _linking = false;
            _linkRoutine = null;
        }

        private static readonly Vector2[] Ring = BuildRing();

        private static Vector2[] BuildRing()
        {
            var r = new List<Vector2> { Vector2.zero };
            for (int i = 0; i < 8; i++) { float a = i * Mathf.PI / 4f; r.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * 25f); }
            return r.ToArray();
        }

        /// <summary>Waits (up to 15 s) until the tileset reports its view loaded and the ground heights around the origin stop changing.</summary>
        internal IEnumerator Settle()
        {
            float t0 = Time.unscaledTime, stableSince = -1f;
            float[] prev = null;
            var ts = WorldTiles.Instance ? WorldTiles.Instance.Tileset : null;
            while (!IsShuttingDown && Time.unscaledTime - t0 < 15f)
            {
                float maxTileSpan = Time.unscaledTime - t0 < 10f ? WorldTiles.RefinedTileSpan : float.MaxValue;
                var cur = new float[Ring.Length];
                int found = 0;
                for (int i = 0; i < Ring.Length; i++)
                {
                    cur[i] = WorldTiles.GroundAt(Ring[i].x, Ring[i].y, out float y, out _, maxTileSpan) ? y : float.NaN;
                    if (!float.IsNaN(cur[i])) found++;
                }
                // Ground at the origin and at most of the ring; a point with no ground never counts as unchanged.
                bool loaded = ts == null || (!float.IsNaN(cur[0]) && found >= 6);
                bool same = prev != null;
                if (same)
                    for (int i = 0; i < cur.Length; i++)
                    {
                        if (float.IsNaN(cur[i]) != float.IsNaN(prev[i]) || Mathf.Abs(cur[i] - prev[i]) > 0.25f) { same = false; break; }
                    }
                if (loaded && same)
                {
                    if (stableSince < 0f) stableSince = Time.unscaledTime;
                    if (Time.unscaledTime - stableSince >= 1.5f) { ClearSettling(); yield break; }
                }
                else stableSince = -1f;
                Status = "Settling tiles before launch…";
                prev = cur;
                yield return new WaitForSeconds(0.3f);
            }
            ClearSettling();
        }

        private static void ClearSettling()
        {
            if (Status.StartsWith("Settling")) Status = "";
        }

        /// <summary>
        /// Test the pin against nearby ground adjusted for the pin's slope, then try progressively wider or less
        /// restrictive searches. Each tier compares its candidates with the 10th-percentile height in its radius.
        /// </summary>
        internal static bool FindLaunchSpot(out Vector3 spot)
        {
            var all = new List<(Vector3 p, Vector3 n)>();
            void SampleGround(float maxTileSpan)
            {
                for (float x = -160f; x <= 160f; x += 5f)
                    for (float z = -160f; z <= 160f; z += 5f)
                        if (x * x + z * z <= 160f * 160f && WorldTiles.GroundAt(x, z, out float y, out var n, maxTileSpan)) all.Add((new Vector3(x, y, z), n));
            }
            SampleGround(WorldTiles.RefinedTileSpan);
            if (all.Count == 0) SampleGround(float.MaxValue);
            if (all.Count == 0) { Debug.LogWarning("Launch spot: no ground samples within 160 m"); spot = default; return false; }

            // (radius, minimum normal.y, sky clearance in metres; 0 = skip the sky test)
            const float pinRadius = 15f;
            var levels = new[] { (pinRadius, 0.8f, 15f), (40f, 0.8f, 15f), (80f, 0.8f, 15f), (160f, 0.8f, 15f), (160f, 0.6f, 0f), (160f, -1f, 0f) };
            foreach (var (radius, minNy, sky) in levels)
            {
                var pts = all.FindAll(q => q.p.x * q.p.x + q.p.z * q.p.z <= radius * radius);
                if (pts.Count == 0) continue;
                bool pinOnly = radius == pinRadius;
                float gradeX = 0f, gradeZ = 0f;
                if (pinOnly)
                {
                    var pinNormal = pts.Find(q => q.p.x == 0f && q.p.z == 0f).n;
                    if (pts.Count < 5 || !(pinNormal.y >= minNy)) continue;
                    gradeX = pinNormal.x / pinNormal.y;
                    gradeZ = pinNormal.z / pinNormal.y;
                }
                var ys = pts.ConvertAll(q => q.p.y + q.p.x * gradeX + q.p.z * gradeZ);
                ys.Sort();
                float street = ys[Mathf.Min(ys.Count - 1, (int)(ys.Count * 0.1f))];
                var best = default(Vector3); float bestD = float.MaxValue; bool found = false;
                foreach (var (p, n) in pts)
                {
                    if (pinOnly && (p.x != 0f || p.z != 0f)) continue;
                    if (p.y > street + 3f || n.y < minNy) continue;
                    if (sky > 0f && WorldTiles.Instance &&
                        WorldTiles.Instance.RaycastTiles(p + Vector3.up * 0.4f, Vector3.up, sky, float.MaxValue, false, out _)) continue;
                    float d = p.x * p.x + p.z * p.z;
                    if (d < bestD) { bestD = d; best = p; found = true; }
                }
                if (found && WorldTiles.GroundAt(best.x, best.z, out float exactY))
                {
                    Debug.Log($"Launch spot: {pts.Count} samples within {radius:0} m, street level {street:0.0}, slope >= {minNy:0.0}, sky {sky:0} m -> {best}");
                    spot = new Vector3(best.x, Mathf.Max(best.y, exactY) + 0.05f, best.z);
                    return true;
                }
            }
            Debug.LogWarning($"Launch spot: {all.Count} samples but none qualified");
            spot = default;
            return false;
        }

        private static bool Valid(double lat, double lon) => !double.IsNaN(lat) && !double.IsInfinity(lat) && !double.IsNaN(lon) && !double.IsInfinity(lon) && lat >= -90 && lat <= 90 && lon >= -180 && lon <= 180;

        internal enum MapLink { None, Coordinates, Text, NoCoordinates, ShortLink, Invalid, Unsupported }

        internal static bool TryParseMapUrl(string input, out double lat, out double lon) => ParseMapLink(input, out lat, out lon, out _) == MapLink.Coordinates;

        /// <summary>
        /// Reads coordinates out of a pasted Google Maps URL. Parses only the supplied string: it never fetches or follows
        /// a link, so a short maps.app.goo.gl link cannot be expanded here. Only HTTPS links on a Google host count.
        /// A selected pin (the !3d…!4d… data) wins, then a search query or q, then a /place/ or /search/ path, then
        /// center or ll, then a place name (to geocode), and last the map view centre (@lat,lon), which is only where
        /// the map was looking. None: not a link. Text: detail is the place name. Invalid and Unsupported: detail is
        /// the message to show; nothing is sent anywhere.
        /// </summary>
        internal static MapLink ParseMapLink(string input, out double lat, out double lon, out string detail)
        {
            lat = lon = 0; detail = "";
            string s = (input ?? "").Trim();
            if (s.Length == 0) return MapLink.None;
            if (s.Length > MaxUrlLength) { detail = "That link is too long to read"; return MapLink.Unsupported; }
            if (!s.Contains("://"))
            {
                // A URL pasted without its scheme, as some address bars copy it.
                string l = s.ToLowerInvariant();
                if (!(l.StartsWith("google.") || l.StartsWith("www.google.") || l.StartsWith("maps.google.") || l.StartsWith("maps.app.goo.gl/"))) return MapLink.None;
                s = "https://" + s;
            }
            if (!Uri.TryCreate(s, UriKind.Absolute, out var uri)) { detail = "That link is malformed"; return MapLink.Unsupported; }
            if (uri.Scheme != Uri.UriSchemeHttps) { detail = "Only https Google Maps links are supported"; return MapLink.Unsupported; }
            string host = uri.Host.ToLowerInvariant();
            if (host == "maps.app.goo.gl" || host == "goo.gl") return MapLink.ShortLink;
            string path = Uri.UnescapeDataString(uri.AbsolutePath);
            if (!GoogleHost.IsMatch(host) || !(host.StartsWith("maps.") || path.StartsWith("/maps", StringComparison.OrdinalIgnoreCase)))
            { detail = "Unsupported link. Paste an https Google Maps URL or coordinates."; return MapLink.Unsupported; }

            var query = new Dictionary<string, string>();
            foreach (var item in uri.Query.TrimStart('?').Split('&'))
            {
                var kv = item.Split(new[] { '=' }, 2);
                if (kv.Length != 2) continue;
                string key = Uri.UnescapeDataString(kv[0].Replace('+', ' ')).ToLowerInvariant();
                if (!query.ContainsKey(key)) query[key] = Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }

            // 1. The selected pin. A URL can carry several !3d!4d pairs; the last one is the place itself.
            var pins = PinData.Matches(path + Uri.UnescapeDataString(uri.Query));
            if (pins.Count > 0)
            {
                var pin = pins[pins.Count - 1];
                return Result(Numbers(pin.Groups[1].Value, pin.Groups[2].Value, out lat, out lon), "pin", out detail);
            }
            // 2. A search query, 3. a /place/ or /search/ path segment.
            string text = "";
            foreach (string key in new[] { "query", "q" })
                if (query.TryGetValue(key, out string v))
                {
                    int r = ParsePair(v, out lat, out lon);
                    if (r != 0) return Result(r, "search", out detail);
                    if (text.Length == 0) text = v.Trim();
                }
            var segs = path.Split('/');
            for (int i = 0; i + 1 < segs.Length; i++)
                if (segs[i].Equals("place", StringComparison.OrdinalIgnoreCase) || segs[i].Equals("search", StringComparison.OrdinalIgnoreCase))
                {
                    string seg = segs[i + 1].Replace('+', ' ');
                    if (seg.StartsWith("@")) continue;
                    int r = ParsePair(seg, out lat, out lon);
                    if (r != 0) return Result(r, "place", out detail);
                    if (text.Length == 0) text = seg.Trim();
                }
            // 4. An explicit map centre.
            foreach (string key in new[] { "center", "ll" })
                if (query.TryGetValue(key, out string v))
                {
                    int r = ParsePair(v, out lat, out lon);
                    if (r != 0) return Result(r, "map centre", out detail);
                }
            // A named place beats the view centre: the name is where the user meant, @ is only where the map looked.
            if (text.Length > 0) { lat = lon = 0; detail = text.Length > 200 ? text.Substring(0, 200) : text; return MapLink.Text; }
            // 5. The map view centre.
            var at = AtView.Match(path);
            if (at.Success) return Result(Numbers(at.Groups[1].Value, at.Groups[2].Value, out lat, out lon), "view centre (not a pin)", out detail);
            return MapLink.NoCoordinates;
        }

        private static MapLink Result(int pair, string source, out string detail)
        {
            detail = pair > 0 ? source : $"The Maps link has invalid {source} coordinates (latitude -90..90, longitude -180..180)";
            return pair > 0 ? MapLink.Coordinates : MapLink.Invalid;
        }

        /// <summary>1: valid "lat, lon"; -1: looks like coordinates but is invalid (never geocode it); 0: not coordinates.</summary>
        internal static int ParsePair(string text, out double lat, out double lon)
        {
            lat = lon = 0;
            var m = NumberPair.Match(text ?? "");
            return m.Success ? Numbers(m.Groups[1].Value, m.Groups[2].Value, out lat, out lon) : 0;
        }

        private static readonly char[] NotPlainDecimal = { 'e', 'E', 'n', 'N', 'i', 'I' };

        private static int Numbers(string a, string b, out double lat, out double lon)
        {
            lat = lon = 0;
            // Plain decimals only: exponents, NaN and infinity are rejected rather than read.
            if (a.IndexOfAny(NotPlainDecimal) >= 0 || b.IndexOfAny(NotPlainDecimal) >= 0) return -1;
            bool ok = double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out double x);
            ok &= double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out double y);
            if (!ok || !Valid(x, y)) return -1;
            lat = x; lon = y;
            return 1;
        }

        private static void OpenInBrowser(string link)
        {
            string s = link.Trim();
            if (!s.Contains("://")) s = "https://" + s;
            // Only links ParseMapLink accepted as https Google or goo.gl get here.
            Application.OpenURL(s);
            GUIUtility.systemCopyBuffer = s;
        }

        private void OpenMapsAtCurrent()
        {
            if (!WorldTiles.Instance) { Status = "Map location is not available yet"; return; }
            string loc = _currentLat.ToString(CultureInfo.InvariantCulture) + "," + _currentLon.ToString(CultureInfo.InvariantCulture);
            Application.OpenURL("https://www.google.com/maps/search/?api=1&query=" + Uri.EscapeDataString(loc));
            Status = "Choose a pin or use What's here in the browser, then paste its expanded URL here. No automatic sync.";
        }

        private string RecentPath => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ViewerKey.ConfigPath), "recent-places.json");

        /// <summary>Reads the history defensively: a hand-edited or damaged file can hold anything.</summary>
        private void LoadRecent()
        {
            _recent = new RecentPlace[0];
            try
            {
                var info = new System.IO.FileInfo(RecentPath);
                if (!info.Exists) return;
                if (info.Length > 256 * 1024) { Debug.LogWarning("Recent places file is too large; ignoring it"); return; }
                var places = JsonUtility.FromJson<RecentFile>(System.IO.File.ReadAllText(RecentPath))?.places;
                if (places == null) return;
                var list = new List<RecentPlace>();
                foreach (var p in places)
                {
                    if (p == null || !Valid(p.lat, p.lon)) continue;
                    if (list.Exists(q => Math.Abs(q.lat - p.lat) <= 1e-7 && Math.Abs(q.lon - p.lon) <= 1e-7)) continue;
                    list.Add(new RecentPlace { label = CleanLabel(p.label, p.lat, p.lon), lat = p.lat, lon = p.lon, lastPlayedUtc = Math.Max(0L, p.lastPlayedUtc != 0 ? p.lastPlayedUtc : p.visited), visited = Math.Max(0L, p.lastPlayedUtc != 0 ? p.lastPlayedUtc : p.visited), favorite = p.favorite, elevationChecked = p.elevationChecked, elevationAvailable = p.elevationAvailable && ValidElevation(p.elevation), elevationAttempts = p.elevationAttempts, elevation = ValidElevation(p.elevation) ? p.elevation : 0 });
                    if (list.Count == MaxRecent) break;
                }
                _recent = list.ToArray();
            }
            catch (Exception e) { Debug.LogWarning("Could not read recent places: " + ViewerKey.Mask(e.Message)); _recent = new RecentPlace[0]; }
        }

        private bool SaveRecent()
        {
            if (UiTourRunner.SuppressDiskWrites) return true;
            string path = RecentPath, temp = path + ".tmp";
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                System.IO.File.WriteAllText(temp, JsonUtility.ToJson(new RecentFile { places = _recent }, true));
                if (System.IO.File.Exists(path)) System.IO.File.Replace(temp, path, null);
                else System.IO.File.Move(temp, path);
                return true;
            }
            catch (Exception e)
            {
                try { System.IO.File.Delete(temp); } catch (System.IO.IOException) { } catch (UnauthorizedAccessException) { }
                Debug.LogWarning("Could not update recent places: " + ViewerKey.Mask(e.Message));
                return false;
            }
        }

        private void AddRecent(string label, double lat, double lon)
        {
            var list = new List<RecentPlace>();
            if (!Valid(lat, lon)) return;
            long played = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var p in _recent) if (Math.Abs(p.lat - lat) <= 1e-7 && Math.Abs(p.lon - lon) <= 1e-7) { list.Add(new RecentPlace { label = CleanLabel(label, lat, lon), lat = lat, lon = lon, lastPlayedUtc = played, visited = played, favorite = p.favorite, elevationChecked = p.elevationChecked, elevationAvailable = p.elevationAvailable, elevationAttempts = p.elevationAttempts, elevation = p.elevation }); break; }
            if (list.Count == 0) list.Add(new RecentPlace { label = CleanLabel(label, lat, lon), lat = lat, lon = lon, lastPlayedUtc = played, visited = played });
            foreach (var p in _recent) if (Math.Abs(p.lat - lat) > 1e-7 || Math.Abs(p.lon - lon) > 1e-7) list.Add(p);
            if (list.Count > MaxRecent) list.RemoveRange(MaxRecent, list.Count - MaxRecent);
            _recent = list.ToArray();
            if (!SaveRecent()) Status = "Place selected; recent-place history could not be saved";
            UpgradeRecentPlaces();
        }

        [Serializable] private class ElevationResp { public string status; public ElevationResult[] results; }
        [Serializable] private class ElevationResult { public double elevation; }

        private IEnumerator LookupElevation(double lat, double lon)
        {
            if (ViewerKey.Key.Length == 0) yield break;
            RecentPlace target = null;
            foreach (var p in _recent) if (Math.Abs(p.lat - lat) <= 1e-7 && Math.Abs(p.lon - lon) <= 1e-7) target = p;
            if (target == null || target.elevationAvailable || target.elevationAttempts >= 3) yield break;
            target.elevationAttempts++;
            if (!UiTourRunner.SuppressDiskWrites) try { System.IO.File.WriteAllText(RecentPath, JsonUtility.ToJson(new RecentFile { places = _recent }, true)); } catch { }
            string loc = lat.ToString(CultureInfo.InvariantCulture) + "," + lon.ToString(CultureInfo.InvariantCulture);
            string url = "https://maps.googleapis.com/maps/api/elevation/json?locations=" + Uri.EscapeDataString(loc) + "&key=" + ViewerKey.Key;
            using (var req = UnityWebRequest.Get(url))
            {
                req.timeout = 15;
                yield return SendTracked(req);
                _activeRequests.Remove(req);
                ElevationResp resp = null;
                if (req.result == UnityWebRequest.Result.Success) try { resp = JsonUtility.FromJson<ElevationResp>(req.downloadHandler.text); } catch { }
                if (resp == null || resp.status != "OK" || resp.results == null || resp.results.Length == 0 || !ValidElevation(resp.results[0].elevation))
                { Debug.Log(string.Format(CultureInfo.InvariantCulture, "ViewerDiagnostics elevation_lookup result=failed http={0} api={1} network={2} attempts={3}", req.responseCode, resp == null ? "unavailable" : ViewerKey.Mask(resp.status), req.result == UnityWebRequest.Result.ConnectionError ? "error" : "none", target.elevationAttempts)); yield break; }
                foreach (var p in _recent)
                    if (Math.Abs(p.lat - lat) <= 1e-7 && Math.Abs(p.lon - lon) <= 1e-7) { p.elevation = resp.results[0].elevation; p.elevationAvailable = true; break; }
                target.elevationChecked = true;
                Debug.Log("ViewerDiagnostics elevation_lookup result=ok http=200 api=OK");
                if (!UiTourRunner.SuppressDiskWrites) try { System.IO.File.WriteAllText(RecentPath, JsonUtility.ToJson(new RecentFile { places = _recent }, true)); }
                catch (Exception e) { Debug.LogWarning("Could not save recent places: " + ViewerKey.Mask(e.Message)); }
            }
        }

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        private static bool ValidElevation(double value) => IsFinite(value) && value >= -12000 && value <= 100000;

        private bool NeedsRecentGeocode(string label) => string.IsNullOrWhiteSpace(label) || label.StartsWith("Google Maps ", StringComparison.OrdinalIgnoreCase) || ParsePair(label, out _, out _) != 0;

        internal void UpgradeRecentPlaces()
        {
            if (IsShuttingDown) return;
            if (ViewerKey.Key.Length == 0) return;
            foreach (var p in _recent)
            {
                string id = p.lat.ToString("R", CultureInfo.InvariantCulture) + "," + p.lon.ToString("R", CultureInfo.InvariantCulture);
                if (NeedsRecentGeocode(p.label) && _geocodingRecent.Add(id)) StartCoroutine(ReverseGeocodeRecent(p));
            }
        }

        private IEnumerator ReverseGeocodeRecent(RecentPlace place)
        {
            string loc = place.lat.ToString(CultureInfo.InvariantCulture) + "," + place.lon.ToString(CultureInfo.InvariantCulture);
            string url = "https://maps.googleapis.com/maps/api/geocode/json?latlng=" + Uri.EscapeDataString(loc) + "&result_type=locality%7Cpostal_town%7Cadministrative_area_level_1%7Ccountry&key=" + ViewerKey.Key;
            using (var req = UnityWebRequest.Get(url))
            {
                yield return SendTracked(req);
                _activeRequests.Remove(req);
                if (req.result != UnityWebRequest.Result.Success) yield break;
                GeoResp resp = null;
                try { resp = JsonUtility.FromJson<GeoResp>(req.downloadHandler.text); } catch (Exception) { }
                if (resp == null || resp.status != "OK" || resp.results == null) yield break;
                // Best city-level name wins across all results: locality, then postal_town (UK), then the state/region for rural pins.
                string[] cityTypes = { "locality", "postal_town", "administrative_area_level_1" };
                string city = null, country = null; int cityRank = cityTypes.Length;
                foreach (var result in resp.results) foreach (var component in result?.address_components ?? new GeoComponent[0])
                {
                    if (component == null || string.IsNullOrWhiteSpace(component.long_name)) continue;
                    foreach (string type in component.types ?? new string[0])
                    {
                        int rank = Array.IndexOf(cityTypes, type);
                        if (rank >= 0 && rank < cityRank) { city = component.long_name; cityRank = rank; }
                        if (country == null && type == "country") country = component.long_name;
                    }
                }
                if (string.IsNullOrWhiteSpace(city) || string.IsNullOrWhiteSpace(country)) yield break;
                if (string.Equals(city, country, StringComparison.OrdinalIgnoreCase)) city = null;   // e.g. Singapore, Singapore
                foreach (var current in _recent)
                    if (Math.Abs(current.lat - place.lat) <= 1e-7 && Math.Abs(current.lon - place.lon) <= 1e-7 && NeedsRecentGeocode(current.label))
                    { current.label = CleanLabel(city == null ? country : city + ", " + country, current.lat, current.lon); break; }
                try { System.IO.File.WriteAllText(RecentPath, JsonUtility.ToJson(new RecentFile { places = _recent }, true)); }
                catch (Exception e) { Debug.LogWarning("Could not save recent places: " + ViewerKey.Mask(e.Message)); }
            }
        }

        public static string ShortName(string raw)
        {
            string s = Regex.Replace(SanitizeHistoryLabel(raw ?? ""), @"\s*:\s*(?:loading|\.\.\.|…)\s*$", "", RegexOptions.IgnoreCase).Trim();
            return Regex.Replace(s, @"\s*\(\s*(?:" + Num + @")\s*,\s*(?:" + Num + @")\s*\)\s*$", "", RegexOptions.IgnoreCase).Trim();
        }

        private static string CleanLabel(string label, double lat, double lon)
        {
            label = Regex.Replace(SanitizeHistoryLabel(label ?? ""), @"[\p{C}]+", " ").Trim();
            if (label.Length > MaxLabelLength) label = label.Substring(0, MaxLabelLength - 1) + "…";
            return label.Length > 0 ? label : $"{lat:0.####}, {lon:0.####}";
        }

        private static string SanitizeHistoryLabel(string label)
        {
            label = ViewerKey.Mask(label);
            label = Regex.Replace(label, @"AIza[0-9A-Za-z_-]{30,}", "***", RegexOptions.IgnoreCase);
            return Regex.Replace(label, @"([?&]key=)[^&\s]+", "$1***", RegexOptions.IgnoreCase);
        }
    }
}
