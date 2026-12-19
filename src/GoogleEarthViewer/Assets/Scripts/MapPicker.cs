using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

namespace LiftoffPassthru
{
    /// <summary>
    /// Home "Add new place": an IMGUI slippy map. Google Map Tiles 2D (satellite or roadmap; the session lives in memory
    /// only and is never logged). Map can fall back to OpenStreetMap. Few requests in flight, nearest tiles first, and a small
    /// texture LRU that destroys what it evicts. Drag pans, the wheel zooms about the cursor, a click drops the pin.
    /// </summary>
    internal sealed class MapPicker
    {
        internal const double MaxLatitude = 85.05112878;
        internal const int MinZoom = 2, MaxZoom = 19, TileSize = 256;
        private const int CacheTiles = 96, GoogleInflight = 4, OsmInflight = 2;
        private const int SrcSatellite = 0, SrcRoadmap = 1, SrcOsm = 2;
        private static readonly string[] LayerLabels = { "Satellite", "Map" };
        private static readonly string[] PickerLayerIds = { "picker.satellite", "picker.map" };
        private const string OsmAgent = "LiftoffEarthViewer/1.0 (personal flight-sim place picker)";

        // ---------- Web Mercator (mirrored in tools/test_macos_port.py) ----------

        /// <summary>World pixel of a coordinate at a zoom level (256 px tiles); latitude clamps to the Mercator limit.</summary>
        internal static void ToPixel(double lat, double lon, int zoom, out double x, out double y)
        {
            double size = TileSize * (double)(1L << zoom);
            double s = Math.Sin(Math.Max(-MaxLatitude, Math.Min(MaxLatitude, lat)) * Math.PI / 180.0);
            x = (lon + 180.0) / 360.0 * size;
            y = (0.5 - Math.Log((1.0 + s) / (1.0 - s)) / (4.0 * Math.PI)) * size;
        }

        /// <summary>Coordinate of a world pixel; x wraps around the antimeridian.</summary>
        internal static void ToLatLon(double x, double y, int zoom, out double lat, out double lon)
        {
            double size = TileSize * (double)(1L << zoom);
            lon = WrapLon(x / size * 360.0 - 180.0);
            lat = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * y / size))) * 180.0 / Math.PI;
        }

        internal static double WrapLon(double lon) => ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;

        private static long Key(int src, int z, int x, int y) => ((long)src << 58) | ((long)z << 52) | ((long)x << 26) | (long)y;

        internal const float PreviewSpawnHalfSizeMeters = 3000f;
        private const int PreviewFallbackZoom = 12;
        private const float PreviewFitFraction = 0.90f;
        private const float AttributionHeight = 22f;
        private const string DefaultPreviewPinText = "Default launch point";
        private static readonly GUIContent PreviewAreaHint = new GUIContent("Click anywhere inside the highlighted 6 × 6 km area to set launch spot");
        private static readonly GUIContent CompactPreviewAreaHint = new GUIContent("Click inside 6 × 6 km area");
        private const double EarthRadiusMeters = 6371008.8;
        private const double Rad = Math.PI / 180.0;
        private static readonly string[] Compass = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        private bool _preview, _previewNeedsFit;
        private double _anchorLat, _anchorLon;
        private readonly GUIContent _previewPinText = new GUIContent();
        internal double PinLat => _pinLat;
        internal double PinLon => _pinLon;
        internal float PreviewOffsetMeters { get; private set; }

        internal void OpenPreview(double lat, double lon)
        {
            _preview = true;
            _anchorLat = lat;
            _anchorLon = lon;
            SetType(true);
            ResetPreviewPin();
        }

        private void ResetPreviewPin()
        {
            _pinLat = _anchorLat;
            _pinLon = _anchorLon;
            _hasPin = true;
            _scrollAccum = 0f;
            PreviewOffsetMeters = 0f;
            _previewPinText.text = DefaultPreviewPinText;
            _previewNeedsFit = true;
            CenterAt(_anchorLat, _anchorLon, PreviewFallbackZoom);
        }

        private void SetPreviewPin(double lat, double lon)
        {
            var bounds = PreviewBounds();
            if (bounds.South == bounds.North) return;
            lat = Math.Max(bounds.South, Math.Min(bounds.North, lat));
            lon = _anchorLon + WrapLon(lon - _anchorLon);
            lon = WrapLon(Math.Max(bounds.West, Math.Min(bounds.East, lon)));
            if (lat == _pinLat && lon == _pinLon) return;
            _pinLat = lat;
            _pinLon = lon;
            double east = WrapLon(lon - _anchorLon) * LongitudeMetersPerDegree;
            double north = (lat - _anchorLat) * EarthRadiusMeters * Rad;
            double bearing = Math.Atan2(east, north);
            PreviewOffsetMeters = (float)Math.Sqrt(east * east + north * north);
            int direction = ((int)Math.Floor(bearing / (Math.PI / 4.0) + 0.5) + 8) % 8;
            _previewPinText.text = PreviewOffsetMeters < 1f ? DefaultPreviewPinText
                : PreviewOffsetMeters >= 1000f
                    ? string.Format(CultureInfo.InvariantCulture, "Launch offset: {0:0.0} km {1}", PreviewOffsetMeters / 1000f, Compass[direction])
                    : string.Format(CultureInfo.InvariantCulture, "Launch offset: {0:0} m {1}", PreviewOffsetMeters, Compass[direction]);
        }

        private double LongitudeMetersPerDegree => EarthRadiusMeters * Rad * Math.Cos(_anchorLat * Rad);

        private (double South, double West, double North, double East) PreviewBounds()
        {
            double latitudeDelta = PreviewSpawnHalfSizeMeters / (EarthRadiusMeters * Rad);
            double longitudeDelta = Math.Min(180.0, PreviewSpawnHalfSizeMeters / LongitudeMetersPerDegree);
            return (Math.Max(-MaxLatitude, Math.Min(MaxLatitude, _anchorLat - latitudeDelta)), _anchorLon - longitudeDelta,
                Math.Max(-MaxLatitude, Math.Min(MaxLatitude, _anchorLat + latitudeDelta)), _anchorLon + longitudeDelta);
        }

        private void PreviewPixelBounds(int zoom, out double west, out double north, out double east, out double south)
        {
            var bounds = PreviewBounds();
            // Keep the longitude interval continuous when it straddles the antimeridian.
            ToPixel(bounds.North, bounds.West, zoom, out west, out north);
            ToPixel(bounds.South, bounds.East, zoom, out east, out south);
        }

        private void FitPreview(Rect map)
        {
            if (!_previewNeedsFit || map.width <= 0f || map.height <= AttributionHeight) return;
            _previewNeedsFit = false;
            double maxHeight = Math.Min(map.height * PreviewFitFraction, map.height - AttributionHeight);
            for (int zoom = MaxZoom; zoom >= MinZoom; zoom--)
            {
                PreviewPixelBounds(zoom, out double west, out double north, out double east, out double south);
                if (zoom > MinZoom && (east - west > map.width * PreviewFitFraction || south - north > maxHeight)) continue;
                _zoom = zoom;
                _cx = (west + east) * 0.5;
                _cy = (north + south + AttributionHeight) * 0.5;
                ViewChanged();
                break;
            }
        }

        private static (double Lat, double Lon) Destination(double latRadians, double lon, double bearing, double meters)
        {
            double angular = meters / EarthRadiusMeters;
            double sin = Math.Sin(latRadians), cos = Math.Cos(latRadians);
            double sinLat = sin * Math.Cos(angular) + cos * Math.Sin(angular) * Math.Cos(bearing);
            double lat = Math.Asin(Math.Max(-1.0, Math.Min(1.0, sinLat)));
            double lonOffset = Math.Atan2(Math.Sin(bearing) * Math.Sin(angular) * cos,
                Math.Cos(angular) - sin * Math.Sin(lat));
            return (lat / Rad, WrapLon(lon + lonOffset / Rad));
        }

        internal static (double Lat, double Lon)[] PreviewRacePoints(double lat, double lon, List<RaceGateData> gates, Vector3 anchorOffset)
        {
            var points = new (double Lat, double Lon)[gates.Count];
            for (int i = 0; i < points.Length; i++)
            {
                Vector3 offset = gates[i].position - anchorOffset;
                double meters = Math.Sqrt((double)offset.x * offset.x + (double)offset.z * offset.z);
                points[i] = Destination(lat * Rad, lon, Math.Atan2(offset.x, offset.z), meters);
            }
            return points;
        }

        // ---------- state ----------

        private readonly MonoBehaviour _host;
        internal MapPicker(MonoBehaviour host) { _host = host; }

        internal string Query = "";
        private string _lastQueryText = "";
        private float _autocompleteDue = float.PositiveInfinity;
        private int _searchGeneration;
        private bool _searching;
        private int _zoom = 12;
        private double _cx, _cy;                   // view centre in world pixels at _zoom
        private bool _satellite = true, _googleOff, _hasPin, _centred;
        internal bool IsSatellite => _satellite;
        private double _pinLat, _pinLon;
        private string _pinText = "Click the map to drop a pin", _pinLabel = "", _note = "";
        private PlaceController.SearchResult[] _results;
        private string _searchError = "";
        private Vector2 _resultScroll;
        private Rect _overlay;                     // result list over the map, in map coordinates: the map ignores clicks there
        private float _dragMoved, _scrollAccum;
        private Vector2 _mapSize;                  // map area last drawn, for request planning in Tick

        private sealed class Tile { public Texture2D Tex; public LinkedListNode<long> Node; }
        private struct Want { public int X, Y; public double D; }
        private readonly Dictionary<long, Tile> _tiles = new Dictionary<long, Tile>();
        private readonly LinkedList<long> _lru = new LinkedList<long>();
        private readonly HashSet<long> _pending = new HashSet<long>();
        private readonly HashSet<UnityWebRequest> _requests = new HashSet<UnityWebRequest>();
        private readonly Dictionary<long, float> _retryAt = new Dictionary<long, float>();
        private readonly List<Want> _wanted = new List<Want>();
        private static readonly Comparison<Want> NearestFirst = (a, b) => a.D.CompareTo(b.D);
        private int _generation, _inflight, _googleFailures;
        private int _tilesOk, _tilesFailed;
        private string _sessionStatus = "idle", _lastError = "none";
        private float _nextDiagnosticAt;
        private bool _shutdown;

        private string _session, _satelliteCredit = "", _roadmapCredit = "";
        private long _sessionExpiry;
        private bool _sessionSatellite, _sessionPending, _attributionPending, _attributionDirty;
        private float _viewChangedAt;
        [Serializable] private class SessionResp { public string session, expiry; }
        [Serializable] private class ViewportResp { public string copyright; }

        private int Source => _satellite ? SrcSatellite : _googleOff || ViewerKey.Key.Length == 0 ? SrcOsm : SrcRoadmap;
        internal bool PreviewVisibleTilesLoadedForTour
        {
            get
            {
                if (!_preview || _mapSize.x <= 0f || _mapSize.y <= AttributionHeight) return false;
                int source = Source;
                int n = 1 << _zoom;
                double left = _cx - _mapSize.x * 0.5, top = _cy - _mapSize.y * 0.5;
                int firstX = (int)Math.Floor(left / TileSize);
                int endX = (int)Math.Ceiling((left + _mapSize.x) / TileSize);
                int firstY = Math.Max(0, (int)Math.Floor(top / TileSize));
                int endY = Math.Min(n, (int)Math.Ceiling((top + _mapSize.y - AttributionHeight) / TileSize));
                for (int y = firstY; y < endY; y++)
                    for (int x = firstX; x < endX; x++)
                        if (!_tiles.TryGetValue(Key(source, _zoom, ((x % n) + n) % n, y), out var tile) || !tile.Tex) return false;
                return firstY < endY;
            }
        }
        internal Rect PreviewAreaRectForTour
        {
            get
            {
                if (!_preview || _mapSize.x <= 0f || _mapSize.y <= 0f) return new Rect();
                PreviewPixelBounds(_zoom, out double west, out double north, out double east, out double south);
                double left = _cx - _mapSize.x * 0.5, top = _cy - _mapSize.y * 0.5;
                double worldWidth = TileSize * (double)(1L << _zoom);
                double copy = Math.Ceiling((left - east) / worldWidth) * worldWidth;
                float x = Mathf.Round((float)(west + copy - left));
                float right = Mathf.Round((float)(east + copy - left));
                float y = Mathf.Round((float)(north - top));
                float bottom = Mathf.Round((float)(south - top));
                return Rect.MinMaxRect(x, y, right, bottom);
            }
        }
        private bool SessionReady(int src) => _session != null && _sessionSatellite == (src == SrcSatellite)
            && (_sessionExpiry == 0 || DateTimeOffset.UtcNow.ToUnixTimeSeconds() < _sessionExpiry - 60);

        /// <summary>Centres on the current place the first time; later opens keep the last view and pin.</summary>
        internal void Open(double lat, double lon)
        {
            if (!_centred) { _centred = true; ToPixel(lat, lon, _zoom, out _cx, out _cy); }
            ViewChanged();
        }

        /// <summary>Frees every texture; requests still in flight see the new generation and discard their result.</summary>
        internal void Close()
        {
            LogDiagnostics(true);   // per-visit summary: tile results inside the 10 s throttle would otherwise never be logged
            CancelSearch();
            _lastQueryText = Query;
            CancelMapRequests();
            foreach (var t in _tiles.Values) if (t.Tex) UnityEngine.Object.Destroy(t.Tex);
            _tiles.Clear(); _lru.Clear(); _retryAt.Clear();
            _results = null; _searchError = "";
            _mapSize = Vector2.zero;
        }

        internal void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            Close();
            foreach (var request in _requests) request.Dispose();
            _requests.Clear();
        }

        private void CancelMapRequests()
        {
            _generation++;
            foreach (var request in _requests)
                if (!request.isDone) request.Abort();
            _pending.Clear();
            _sessionPending = _attributionPending = false;
        }

        private void ViewChanged() { _attributionDirty = true; _viewChangedAt = Time.unscaledTime; }

        // ---------- requests (from Update) ----------

        internal void Tick()
        {
            if (_shutdown || ViewerBoot.IsQuitting) return;
            if (!_preview) TickAutocomplete();
            if (_mapSize.x <= 0f) return;
            int src = Source;
            if (src == SrcSatellite && (_googleOff || ViewerKey.Key.Length == 0)) return;
            if (src != SrcOsm && !SessionReady(src))
            {
                if (!_sessionPending) _host.StartCoroutine(CreateSession(src == SrcSatellite));
                return;
            }
            if (src != SrcOsm && _attributionDirty && !_attributionPending && Time.unscaledTime - _viewChangedAt > 0.8f)
            {
                _attributionDirty = false;
                _host.StartCoroutine(FetchAttribution());
            }
            int limit = src == SrcOsm ? OsmInflight : GoogleInflight;
            if (_inflight >= limit) return;

            QueueVisibleTiles(src, limit);
        }

        private void QueueVisibleTiles(int src, int limit)
        {
            int n = 1 << _zoom;
            double left = _cx - _mapSize.x * 0.5, top = _cy - _mapSize.y * 0.5;
            int x0 = (int)Math.Floor(left / TileSize), x1 = (int)Math.Floor((left + _mapSize.x) / TileSize);
            int y0 = Math.Max(0, (int)Math.Floor(top / TileSize)), y1 = Math.Min(n - 1, (int)Math.Floor((top + _mapSize.y) / TileSize));
            double ctx = _cx / TileSize - 0.5, cty = _cy / TileSize - 0.5;
            _wanted.Clear();
            for (int ty = y0; ty <= y1; ty++)
                for (int tx = x0; tx <= x1; tx++)
                {
                    int wx = ((tx % n) + n) % n;
                    long k = Key(src, _zoom, wx, ty);
                    if (_tiles.ContainsKey(k) || _pending.Contains(k)) continue;
                    if (_retryAt.TryGetValue(k, out float at) && Time.unscaledTime < at) continue;
                    _wanted.Add(new Want { X = wx, Y = ty, D = (tx - ctx) * (tx - ctx) + (ty - cty) * (ty - cty) });
                }
            _wanted.Sort(NearestFirst);
            for (int i = 0; i < _wanted.Count && _inflight < limit; i++)
                if (!_pending.Contains(Key(src, _zoom, _wanted[i].X, _wanted[i].Y))) _host.StartCoroutine(Fetch(src, _zoom, _wanted[i].X, _wanted[i].Y));   // a wide low-zoom view wraps onto the same tile
        }

        private IEnumerator Fetch(int src, int z, int x, int y)
        {
            long key = Key(src, z, x, y);
            int gen = _generation;
            _inflight++; _pending.Add(key);
            string url = src == SrcOsm
                ? "https://tile.openstreetmap.org/" + z + "/" + x + "/" + y + ".png"
                : "https://tile.googleapis.com/v1/2dtiles/" + z + "/" + x + "/" + y + "?session=" + Uri.EscapeDataString(_session) + "&key=" + Uri.EscapeDataString(ViewerKey.Key);
            var req = UnityWebRequestTexture.GetTexture(url, true);
            _requests.Add(req);
            try
            {
                bool userAgentError = false;
                if (src == SrcOsm)
                    try { req.SetRequestHeader("User-Agent", OsmAgent); }
                    catch (Exception)
                    {
                        userAgentError = true;
                        _lastError = "osm_user_agent_unavailable";
                        _note = "OpenStreetMap unavailable: this platform rejected its required User-Agent header.";
                    }
                if (userAgentError)
                {
                    _inflight--; _pending.Remove(key);
                    LogDiagnostics();
                    yield break;
                }
                req.timeout = 15;
                yield return req.SendWebRequest();
                _inflight--;
                if (gen != _generation) yield break;
                _pending.Remove(key);
                if (src != Source) yield break;
                if (req.result != UnityWebRequest.Result.Success)
                {
                    _tilesFailed++;
                    _lastError = "tile_" + Reason(req);
                    if (src == SrcOsm) _note = "OpenStreetMap tile failed (HTTP " + req.responseCode + ").";
                    _retryAt[key] = Time.unscaledTime + 15f;
                    if (src < SrcOsm) GoogleFailed(src, req.responseCode);
                    LogDiagnostics();
                    yield break;
                }
                var tex = DownloadHandlerTexture.GetContent(req);
                if (!tex) yield break;
                _tilesOk++;
                _lastError = "none";
                tex.wrapMode = TextureWrapMode.Clamp;
                if (src < SrcOsm) _googleFailures = 0;
                Store(key, tex);
                LogDiagnostics();
            }
            finally { if (_requests.Remove(req)) req.Dispose(); }
        }

        private void Store(long key, Texture2D tex)
        {
            if (_tiles.TryGetValue(key, out var old)) { UnityEngine.Object.Destroy(old.Tex); _lru.Remove(old.Node); _tiles.Remove(key); }
            _tiles[key] = new Tile { Tex = tex, Node = _lru.AddLast(key) };
            while (_tiles.Count > CacheTiles)
            {
                long evict = _lru.First.Value; _lru.RemoveFirst();
                if (_tiles.TryGetValue(evict, out var t)) { UnityEngine.Object.Destroy(t.Tex); _tiles.Remove(evict); }
            }
        }

        private void GoogleFailed(int src, long code)
        {
            if (code == 404) return;
            if (code == 400 || code == 401 || code == 403 || ++_googleFailures >= 6)
                DisableGoogle(src, "Google 2D map tiles failed (HTTP " + code + ")");
        }

        private void DisableGoogle(int src, string why)
        {
            CancelMapRequests();
            _googleOff = true;
            _session = null;
            _sessionStatus = "failed";
            _note = src == SrcSatellite
                ? why + ": select Satellite to retry or Map for street maps."
                : why + ": showing OpenStreetMap. Select Map to retry Google.";
            LogDiagnostics(true);
        }

        private IEnumerator CreateSession(bool satellite)
        {
            _sessionPending = true;
            _sessionStatus = "pending";
            int gen = _generation;
            string body = "{\"mapType\":\"" + (satellite ? "satellite" : "roadmap") + "\",\"language\":\"en-US\",\"region\":\"US\"}";
            var req = new UnityWebRequest("https://tile.googleapis.com/v1/createSession?key=" + Uri.EscapeDataString(ViewerKey.Key), "POST");
            _requests.Add(req);
            try
            {
                req.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                req.downloadHandler = new DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "application/json");
                req.timeout = 15;
                yield return req.SendWebRequest();
                if (gen != _generation) yield break;
                _sessionPending = false;
                int src = satellite ? SrcSatellite : SrcRoadmap;
                if (src != Source || ViewerKey.Key.Length == 0) yield break;
                SessionResp resp = null;
                if (req.result == UnityWebRequest.Result.Success)
                    try { resp = JsonUtility.FromJson<SessionResp>(req.downloadHandler.text); } catch (Exception) { }
                if (resp == null || string.IsNullOrEmpty(resp.session))
                {
                    _lastError = "session_" + Reason(req);
                    DisableGoogle(src, "Google 2D map session failed (HTTP " + req.responseCode + "; the key needs the Map Tiles API)");
                    yield break;
                }
                long.TryParse(resp.expiry, NumberStyles.Integer, CultureInfo.InvariantCulture, out _sessionExpiry);
                _session = resp.session; _sessionSatellite = satellite; _googleFailures = 0; _note = "";
                _sessionStatus = "ok"; _lastError = "none";
                LogDiagnostics(true);
                ViewChanged();
            }
            finally { if (_requests.Remove(req)) req.Dispose(); }
        }

        /// <summary>Refreshes provider credits after the view settles.</summary>
        private IEnumerator FetchAttribution()
        {
            _attributionPending = true;
            string token = _session;
            int gen = _generation;
            ToLatLon(_cx - _mapSize.x * 0.5, _cy - _mapSize.y * 0.5, _zoom, out double north, out double west);
            ToLatLon(_cx + _mapSize.x * 0.5, _cy + _mapSize.y * 0.5, _zoom, out double south, out double east);
            if (_mapSize.x >= TileSize * (double)(1L << _zoom)) { west = -180; east = 180; }
            string url = "https://tile.googleapis.com/tile/v1/viewport?session=" + Uri.EscapeDataString(_session) + "&zoom=" + _zoom
                + "&north=" + F(north) + "&south=" + F(south) + "&east=" + F(east) + "&west=" + F(west) + "&key=" + Uri.EscapeDataString(ViewerKey.Key);
            var req = UnityWebRequest.Get(url);
            _requests.Add(req);
            try
            {
                req.timeout = 15;
                yield return req.SendWebRequest();
                if (gen != _generation) yield break;
                _attributionPending = false;
                if (token != _session) yield break;
                if (req.result != UnityWebRequest.Result.Success) yield break;
                ViewportResp resp = null;
                try { resp = JsonUtility.FromJson<ViewportResp>(req.downloadHandler.text); } catch (Exception) { }
                if (resp == null) yield break;
                if (_sessionSatellite) _satelliteCredit = resp.copyright ?? "";
                else _roadmapCredit = resp.copyright ?? "";
            }
            finally { if (_requests.Remove(req)) req.Dispose(); }
        }

        private static string F(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

        /// <summary>HTTP status, or the failure kind when there was no response (DNS, TLS, timeout); never the URL.</summary>
        private static string Reason(UnityWebRequest req) => req.responseCode > 0 ? "http_" + req.responseCode : req.result.ToString();

        private void LogDiagnostics(bool force = false)
        {
            if (_shutdown || ViewerBoot.IsQuitting) return;
            if (!force && Time.unscaledTime < _nextDiagnosticAt) return;
            _nextDiagnosticAt = Time.unscaledTime + 10f;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "ViewerDiagnostics map_picker source={0} session={1} tiles_ok={2} tiles_failed={3} last_error={4}",
                Source == SrcOsm ? "osm" : "google", _sessionStatus, _tilesOk, _tilesFailed, _lastError));
        }

        // ---------- drawing and input (from OnGUI) ----------

        /// <summary>Draws the picker in r. Returns true when the pilot asks to go back to the places list.</summary>
        internal bool Draw(Rect r, PlaceController p)
        {
            bool back = false, narrow = r.width < 620f;
            float x = r.x, y = r.y, toolbarH = narrow ? 30f : 36f;
            float bw = narrow ? (r.width - 3f * 6f) / 4f : Mathf.Clamp((r.width - 120f) / 5f, 62f, 96f);
            var cancel = new Rect(x, y, bw, toolbarH);
            UiTourRunner.RecordControl("picker.cancel", cancel);
            if (GUI.Button(cancel, "Cancel")) back = true;
            float layerX = cancel.xMax + 6f;
            DrawLayers(new Rect(layerX, y, bw * 2f + 6f, toolbarH), PickerLayerIds);
            float qx = layerX + bw * 2f + 12f;
            if (narrow) { qx = x; y += 34f; }
            float qw = r.xMax - qx - 2f * (bw + 6f);
            var e = Event.current;
            if (e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && GUI.GetNameOfFocusedControl() == "homequery")
            { e.Use(); Search(p); }
            GUI.SetNextControlName("homequery");
            Query = GUI.TextField(new Rect(qx, y + 2f, qw, toolbarH - 4f), Query);
            QueryChanged();
            if (GUI.Button(new Rect(qx + qw + 6f, y, bw, toolbarH), "Search")) Search(p);
            if (GUI.Button(new Rect(qx + qw + bw + 12f, y, bw, toolbarH), "Paste URL"))
            { Query = GUIUtility.systemCopyBuffer ?? ""; QueryChanged(); GUI.FocusControl("homequery"); }

            float mapTop = y + toolbarH + 6f;
            float footerH = narrow ? 60f : 52f;
            var map = new Rect(r.x, mapTop, r.width, Mathf.Max(0f, r.yMax - mapTop - footerH));
            int shown = _results == null ? 0 : Mathf.Min(_results.Length, 5);
            float resultsH = shown * 38f;
            _overlay = new Rect(10f, 10f, Mathf.Min(map.width - 20f, 420f), Mathf.Min(resultsH, Mathf.Max(0f, map.height - 32f)));
            DrawMap(map);
            if (shown > 0 && _overlay.height > 0f)
            {
                var results = new Rect(map.x + _overlay.x, map.y + _overlay.y, _overlay.width, _overlay.height);
                bool scroll = resultsH > results.height;
                float rowWidth = results.width - (scroll ? 12f : 0f);
                _resultScroll = UiTourRunner.BeginScrollView(results, _resultScroll, new Rect(0f, 0f, rowWidth, resultsH), false, scroll);
                for (int i = 0; i < shown; i++)
                {
                    var result = _results[i];
                    if (GUI.Button(new Rect(0f, i * 38f, rowWidth, 34f), result.Label, HomeSkin.Ghost))
                    {
                        SelectResult(result);
                        break;
                    }
                }
                UiTourRunner.EndScrollView();
            }
            if (_searchError.Length > 0) GUI.Label(new Rect(map.x + 10, map.y + 10, map.width - 20, 38), _searchError, HomeSkin.BannerWarn);

            float by = map.yMax + 6f, buttonH = narrow ? 30f : 40f;
            if (GUI.Button(new Rect(r.x, by, 44, buttonH), "−")) Zoom(-1, 0f, 0f);
            if (GUI.Button(new Rect(r.x + 50, by, 44, buttonH), "+")) Zoom(1, 0f, 0f);
            float confirmWidth = narrow ? 128f : 180f;
            var note = narrow ? new Rect(r.x, by + buttonH, r.width, 24f)
                : new Rect(r.x + 104f, by, r.width - confirmWidth - 116f, buttonH);
            GUI.Label(note, _note.Length > 0 ? _note : _hasPin ? _pinText : _searchError);
            bool enabled = GUI.enabled;
            GUI.enabled = enabled && _hasPin && p;
            if (GUI.Button(new Rect(r.xMax - confirmWidth, by, confirmWidth, buttonH), "Confirm place"))
                p.GoTo(_pinLat, _pinLon, _pinLabel);
            GUI.enabled = enabled;
            return back;
        }

        internal void DrawPreview(Rect r, (double Lat, double Lon)[] racePoints)
        {
            const float toolbarHeight = 30f;
            DrawLayers(new Rect(r.x, r.y, Mathf.Min(193f, r.width - 82f), toolbarHeight));
            if (UiControls.Secondary(new Rect(r.xMax - 76f, r.y, 35f, toolbarHeight), "−")) Zoom(-1, 0f, 0f);
            if (UiControls.Secondary(new Rect(r.xMax - 35f, r.y, 35f, toolbarHeight), "+")) Zoom(1, 0f, 0f);

            var map = new Rect(r.x, r.y + 36f, r.width, r.height - 78f);
            FitPreview(map);
            UiTourRunner.RecordControl("preview.map", map);
            DrawMap(map, racePoints);
            var reset = new Rect(r.xMax - 82f, map.yMax + 7f, 82f, toolbarHeight);
            UiTourRunner.RecordControl("preview.reset_pin", reset);
            if (UiControls.Secondary(reset, "Reset pin"))
            {
                ResetPreviewPin();
                FitPreview(map);
            }
            GUI.Label(new Rect(r.x, reset.y - 2f, r.width - 88f, 18f), _previewPinText, HomeSkin.Body);
            var hint = new Rect(r.x, reset.y + 15f, r.width - 88f, 20f);
            GUI.Label(hint, HomeSkin.Note.CalcSize(PreviewAreaHint).x <= hint.width ? PreviewAreaHint : CompactPreviewAreaHint, HomeSkin.Note);
        }

        private void DrawLayers(Rect rect, string[] ids = null)
        {
            int next = UiControls.Segmented(rect, LayerLabels, _satellite ? 0 : 1, null, ids, out bool clicked);
            if (clicked) SetType(next == 0);
        }

        private void Search(PlaceController p)
        {
            if (!p || _searching || Query.Trim().Length == 0) return;
            CancelSearch();
            int search = _searchGeneration;
            _searching = true;
            _searchError = "Searching…"; _results = null;
            p.SearchFromHome(Query, (results, error) =>
            {
                _searching = false;
                if (search != _searchGeneration) return;
                _results = results; _searchError = error;
                if (results != null && results.Length == 1) SelectResult(results[0]);
            });
        }

        private void CancelSearch()
        {
            _searchGeneration++;
            _resultScroll = Vector2.zero;
            _autocompleteDue = float.PositiveInfinity;
        }

        private void QueryChanged()
        {
            if (Query == _lastQueryText) return;
            _lastQueryText = Query;
            CancelSearch();
            _results = null; _searchError = "";
            if (PlaceController.CanAutocomplete(Query.Trim()))
                _autocompleteDue = Time.realtimeSinceStartup + 0.30f;
        }

        private void TickAutocomplete()
        {
            QueryChanged();
            if (Time.realtimeSinceStartup < _autocompleteDue) return;
            _autocompleteDue = float.PositiveInfinity;
            var p = PlaceController.Instance;
            if (!p) return;
            int search = _searchGeneration;
            p.AutocompleteFromHome(Query.Trim(), results =>
            {
                if (search == _searchGeneration) _results = results;
            });
        }

        private void SelectResult(PlaceController.SearchResult result)
        {
            CancelSearch();
            _results = null; _searchError = ""; _note = "";
            if (!string.IsNullOrEmpty(result.PlaceId))
            {
                var p = PlaceController.Instance;
                if (!p) return;
                int search = _searchGeneration;
                _searchError = "Searching…";
                p.ResolveFromHome(result, (resolved, error) =>
                {
                    if (search != _searchGeneration) return;
                    _searchError = error;
                    if (string.IsNullOrEmpty(error)) PinResult(resolved);
                });
                return;
            }
            PinResult(result);
        }

        private void PinResult(PlaceController.SearchResult result)
        {
            int zoom = result.Precise ? 16 : 12;
            CenterAt(result.Lat, result.Lon, zoom);
            _pinLat = result.Lat; _pinLon = result.Lon; _pinText = _pinLabel = result.Label; _hasPin = true;
        }

        private void CenterAt(double lat, double lon, int zoom)
        {
            _zoom = zoom; ToPixel(lat, lon, zoom, out _cx, out _cy); ViewChanged();
        }

        private void SetType(bool satellite)
        {
            if (_satellite == satellite && !_googleOff) return;
            CancelMapRequests();
            _satellite = satellite;
            _googleOff = false;
            _googleFailures = 0;
            _retryAt.Clear();
            _note = "";
            ViewChanged();
        }

        private void DrawMap(Rect map, (double Lat, double Lon)[] racePoints = null)
        {
            UiTourRunner.BeginGroup(map);
            float w = map.width, h = map.height;
            _mapSize = new Vector2(w, h);
            var old = GUI.color;
            GUI.color = new Color(0.10f, 0.12f, 0.15f, 1f);
            GUI.DrawTexture(new Rect(0, 0, w, h), Texture2D.whiteTexture);
            GUI.color = old;

            int src = Source, n = 1 << _zoom;
            double left = _cx - w * 0.5, top = _cy - h * 0.5;
            if (Event.current.type == EventType.Repaint)
            {
                int x0 = (int)Math.Floor(left / TileSize), x1 = (int)Math.Floor((left + w) / TileSize);
                int y0 = Math.Max(0, (int)Math.Floor(top / TileSize)), y1 = Math.Min(n - 1, (int)Math.Floor((top + h) / TileSize));
                for (int ty = y0; ty <= y1; ty++)
                    for (int tx = x0; tx <= x1; tx++)
                        DrawTile(src, ((tx % n) + n) % n, ty, new Rect((float)(tx * (double)TileSize - left), (float)(ty * (double)TileSize - top), TileSize, TileSize));
                if (_preview)
                {
                    DrawPreviewArea(w, h, left, top);
                    Vector2 anchor = MapPoint(_anchorLat, _anchorLon, w, h);
                    HomeSkin.Reticle(new Rect(anchor.x - 9f, anchor.y - 9f, 18f, 18f),
                        new Color(HomeSkin.Signal.r, HomeSkin.Signal.g, HomeSkin.Signal.b, 0.55f));
                }
                if (src == SrcSatellite && (_googleOff || ViewerKey.Key.Length == 0))
                    GUI.Label(new Rect(8f, 8f, Mathf.Max(0f, w - 16f), 42f),
                        ViewerKey.Key.Length == 0 ? "Satellite needs a Google Maps API key. Select Map for OpenStreetMap."
                            : "Satellite unavailable. Select Satellite to retry or Map for street maps.", HomeSkin.BannerWarn);
                if (racePoints != null)
                    for (int i = 0; i < racePoints.Length; i++)
                    {
                        Vector2 gate = MapPoint(racePoints[i].Lat, racePoints[i].Lon, w, h);
                        HomeSkin.Fill(new Rect(gate.x - 5f, gate.y - 5f, 10f, 10f),
                            i == 0 ? HomeSkin.Ring : HomeSkin.Circle, HomeSkin.Arm);
                    }
                if (_hasPin) DrawPin(w, h);
                if (!_preview) DrawCrosshair(w, h);
                DrawAttribution(src, w, h);
            }
            HandleInput(w, h, left, top);
            UiTourRunner.EndGroup();
        }

        private void DrawPreviewArea(float w, float h, double left, double top)
        {
            PreviewPixelBounds(_zoom, out double west, out double north, out double east, out double south);
            float y = Mathf.Round((float)(north - top)), bottom = Mathf.Round((float)(south - top));
            if (bottom <= 0f || y >= h || bottom - y < 2f) return;
            double worldWidth = TileSize * (double)(1L << _zoom);
            double firstCopy = Math.Ceiling((left - east) / worldWidth) * worldWidth;
            Color fill = HomeSkin.Signal, border = HomeSkin.Signal;
            fill.a = 0.08f;
            border.a = 0.82f;
            const float line = 2f;
            for (double copy = firstCopy; west + copy < left + w; copy += worldWidth)
            {
                float x = Mathf.Round((float)(west + copy - left));
                float right = Mathf.Round((float)(east + copy - left));
                var box = Rect.MinMaxRect(x, y, right, bottom);
                HomeSkin.Fill(box, HomeSkin.Pixel, fill);
                float halfSide = Mathf.Min(box.width, box.height) * 0.5f;
                float thickness = Mathf.Min(line, halfSide);
                if (thickness <= 0f) continue;
                HomeSkin.Fill(new Rect(x, y, box.width, thickness), HomeSkin.Pixel, border);
                HomeSkin.Fill(new Rect(x, bottom - thickness, box.width, thickness), HomeSkin.Pixel, border);
                HomeSkin.Fill(new Rect(x, y + thickness, thickness, box.height - thickness * 2f), HomeSkin.Pixel, border);
                HomeSkin.Fill(new Rect(right - thickness, y + thickness, thickness, box.height - thickness * 2f), HomeSkin.Pixel, border);
                HomeSkin.Brackets(box, HomeSkin.Signal, Mathf.Min(10f, halfSide), thickness);
            }
        }

        private void DrawTile(int src, int x, int y, Rect rect)
        {
            if (_tiles.TryGetValue(Key(src, _zoom, x, y), out var t))
            {
                _lru.Remove(t.Node); _lru.AddLast(t.Node);
                GUI.DrawTexture(rect, t.Tex);
                return;
            }

            for (int z = _zoom - 1; z >= MinZoom; z--)
            {
                int shift = _zoom - z, scale = 1 << shift, mask = scale - 1;
                if (!_tiles.TryGetValue(Key(src, z, x >> shift, y >> shift), out var ancestor)) continue;
                _lru.Remove(ancestor.Node); _lru.AddLast(ancestor.Node);
                GUI.DrawTextureWithTexCoords(rect, ancestor.Tex, new Rect(
                    (x & mask) / (float)scale, (mask - (y & mask)) / (float)scale, 1f / scale, 1f / scale));
                break;
            }

            if (_zoom == MaxZoom) return;
            float half = TileSize * 0.5f;
            for (int dy = 0; dy < 2; dy++)
                for (int dx = 0; dx < 2; dx++)
                {
                    if (!_tiles.TryGetValue(Key(src, _zoom + 1, x * 2 + dx, y * 2 + dy), out var child)) continue;
                    _lru.Remove(child.Node); _lru.AddLast(child.Node);
                    GUI.DrawTexture(new Rect(rect.x + dx * half, rect.y + dy * half, half, half), child.Tex);
                }
        }

        private Vector2 MapPoint(double lat, double lon, float w, float h)
        {
            double size = TileSize * (double)(1L << _zoom);
            ToPixel(lat, lon, _zoom, out double px, out double py);
            double dx = px - _cx; dx -= Math.Round(dx / size) * size;   // nearest copy across the antimeridian
            return new Vector2((float)(w * 0.5 + dx), (float)(h * 0.5 + py - _cy));
        }

        private void DrawPin(float w, float h)
        {
            Vector2 pin = MapPoint(_pinLat, _pinLon, w, h);
            float sx = pin.x, sy = pin.y;
            var old = GUI.color;
            GUI.color = Color.white; GUI.DrawTexture(new Rect(sx - 2, sy - 22, 4, 22), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(sx - 9, sy - 31, 18, 18), Texture2D.whiteTexture);
            GUI.color = new Color(0.95f, 0.25f, 0.2f, 1f); GUI.DrawTexture(new Rect(sx - 7, sy - 29, 14, 14), Texture2D.whiteTexture);
            GUI.color = old;
        }

        private static void DrawCrosshair(float w, float h)
        {
            var old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(w * 0.5f - 8, h * 0.5f, 16, 1), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(w * 0.5f, h * 0.5f - 8, 1, 16), Texture2D.whiteTexture);
            GUI.color = old;
        }

        private void DrawAttribution(int src, float w, float h)
        {
            var old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(0, h - AttributionHeight, w, AttributionHeight), Texture2D.whiteTexture);
            GUI.color = Color.white;
            if (src != SrcOsm) GUI.Label(new Rect(8, h - 24, 80, 24), "Google", HomeSkin.AttributionLogo);
            string credit = src == SrcOsm ? "© OpenStreetMap contributors" : src == SrcSatellite ? _satelliteCredit : _roadmapCredit;
            float creditX = src == SrcOsm ? 8f : 90f;
            GUI.Label(new Rect(creditX, h - 22, w - creditX - 8f, 20), credit, HomeSkin.Attribution);
            GUI.color = old;
        }

        private void HandleInput(float w, float h, double left, double top)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            Vector2 m = e.mousePosition;
            bool inside = m.x >= 0 && m.y >= 0 && m.x < w && m.y < h && !_overlay.Contains(m);
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (inside && e.button == 0) { _previewNeedsFit = false; GUIUtility.hotControl = id; GUIUtility.keyboardControl = 0; _dragMoved = 0f; e.Use(); }
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    double size = TileSize * (double)(1L << _zoom);
                    _cx = ((_cx - e.delta.x) % size + size) % size;
                    _cy = Math.Max(0, Math.Min(size, _cy - e.delta.y));
                    _dragMoved += Mathf.Abs(e.delta.x) + Mathf.Abs(e.delta.y);
                    ViewChanged(); e.Use();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    if (_dragMoved < 5f && inside) DropPin(left + m.x, top + m.y);
                    e.Use();
                    break;
                case EventType.ScrollWheel:
                    if (!inside) break;
                    _previewNeedsFit = false;
                    _scrollAccum += e.delta.y;
                    if (Mathf.Abs(_scrollAccum) >= 1f) { Zoom(_scrollAccum < 0f ? 1 : -1, m.x - w * 0.5f, m.y - h * 0.5f); _scrollAccum = 0f; }
                    e.Use();
                    break;
            }
        }

        private void DropPin(double px, double py)
        {
            if (_preview)
            {
                ToLatLon(px, py, _zoom, out double lat, out double lon);
                SetPreviewPin(lat, lon);
                return;
            }
            CancelSearch();
            _results = null; _searchError = "";
            ToLatLon(px, py, _zoom, out _pinLat, out _pinLon);
            _hasPin = true; _note = "";
            _pinText = string.Format(CultureInfo.InvariantCulture, "Pin {0:0.00000}, {1:0.00000}", _pinLat, _pinLon);
            _pinLabel = string.Format(CultureInfo.InvariantCulture, "{0:0.000000}, {1:0.000000}", _pinLat, _pinLon);   // coordinate label: reverse-geocoded by PlaceController
        }

        /// <summary>One zoom level about an offset from the map centre, keeping the point under the cursor fixed.</summary>
        private void Zoom(int dz, float ox, float oy)
        {
            _previewNeedsFit = false;
            int z = Mathf.Clamp(_zoom + dz, MinZoom, MaxZoom);
            if (z == _zoom) return;
            double f = z > _zoom ? 2.0 : 0.5, size = TileSize * (double)(1L << z);
            _cx = (((_cx + ox) * f - ox) % size + size) % size;
            _cy = Math.Max(0, Math.Min(size, (_cy + oy) * f - oy));
            _zoom = z;
            ViewChanged();
        }
    }
}
