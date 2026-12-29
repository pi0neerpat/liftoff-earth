using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class PlaceThumbnailStore : MonoBehaviour
    {
        private const int Width = 640, Height = 360;
        private static readonly Dictionary<string, Texture2D> Cache = new Dictionary<string, Texture2D>(StringComparer.Ordinal);
        private static readonly HashSet<string> MissingOnDisk = new HashSet<string>(StringComparer.Ordinal);
        internal static PlaceThumbnailStore Instance { get; private set; }
        internal static string ThumbnailDirectory => Path.Combine(Application.persistentDataPath, "place-thumbnails");

        private string _pendingKey;
        private double _latitude, _longitude;
        private float _loadStartedAt = -1f, _primarySince = -1f, _fallbackSince = -1f;
        private float _nextGroundCheck, _minGround, _maxGround;

        private void Awake() => Instance = this;

        private void OnDestroy()
        {
            if (Instance == this) Shutdown();
        }

        internal static string PlaceKey(double lat, double lon) => "place_" + CoordinateKey(lat) + "_" + CoordinateKey(lon);

        private static string CoordinateKey(double value)
        {
            string formatted = value.ToString("F4", CultureInfo.InvariantCulture);
            return formatted == "-0.0000" ? "0.0000" : formatted;
        }

        private static string ThumbnailPath(string key) => Path.Combine(ThumbnailDirectory, key + ".jpg");
        internal static string GetThumbnailPath(double lat, double lon) => ThumbnailPath(PlaceKey(lat, lon));

        internal static Texture2D GetThumbnail(double lat, double lon)
        {
            string key = PlaceKey(lat, lon);
            if (Cache.TryGetValue(key, out var texture))
            {
                if (texture) return texture;
                Cache.Remove(key);
            }
            if (MissingOnDisk.Contains(key)) return null;

            try
            {
                string path = ThumbnailPath(key);
                if (File.Exists(path))
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    texture = NewTexture(key, 2, 2);
                    if (ImageConversion.LoadImage(texture, bytes, true))
                        return Cache[key] = texture;
                }
            }
            catch (Exception) { }
            if (texture) Destroy(texture);
            MissingOnDisk.Add(key);
            return null;
        }

        internal static bool HasThumbnail(double lat, double lon) => GetThumbnail(lat, lon) != null;

        internal static void DeleteThumbnail(double lat, double lon)
        {
            string key = PlaceKey(lat, lon);
            if (Instance && Instance._pendingKey == key) Instance.CancelPending();
            if (Cache.TryGetValue(key, out var texture))
            {
                Cache.Remove(key);
                if (texture) Destroy(texture);
            }
            MissingOnDisk.Add(key);
            if (UiTourRunner.SuppressDiskWrites) return;
            try
            {
                string path = ThumbnailPath(key);
                File.Delete(path);
                File.Delete(path + ".tmp");
                if (Directory.Exists(ThumbnailDirectory))
                    foreach (string temp in Directory.EnumerateFiles(ThumbnailDirectory, key + ".jpg.*.tmp")) DeleteTemporaryFile(temp);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static void Shutdown()
        {
            if (Instance) Instance.CancelPending();
            Instance = null;
            foreach (var texture in Cache.Values)
                if (texture) Destroy(texture);
            Cache.Clear();
            MissingOnDisk.Clear();
        }

        private static bool HasSavedFileOrCached(string key) =>
            (Cache.TryGetValue(key, out var texture) && texture) || File.Exists(ThumbnailPath(key));

        internal void NotifyPlaceLoad(double lat, double lon, bool isMoon, bool isShiftedLaunch)
        {
            CancelPending();
            if (isMoon || isShiftedLaunch || ViewerBoot.IsQuitting || UiTourRunner.SuppressDiskWrites) return;

            string key = PlaceKey(lat, lon);
            if (HasSavedFileOrCached(key)) return;

            _latitude = lat;
            _longitude = lon;
            _pendingKey = key;
        }

        internal void CancelPending()
        {
            _pendingKey = null;
            _loadStartedAt = -1f;
            ResetReadiness();
        }

        private void ResetReadiness()
        {
            _primarySince = _fallbackSince = -1f;
            _nextGroundCheck = 0f;
        }

        private void LateUpdate()
        {
            if (_pendingKey == null) return;
            var wt = WorldTiles.Instance;
            if (ViewerBoot.IsQuitting || UiTourRunner.SuppressDiskWrites || HomeMenu.Open || !wt || wt.IsMoon ||
                wt.Releasing || wt.PlaceLoadPending || !wt.Tileset || !wt.Tileset.isActiveAndEnabled ||
                wt.Tileset.suspendUpdate || !wt.Georeference ||
                Math.Abs(wt.Georeference.latitude - _latitude) > 1e-5 ||
                Math.Abs(MapPicker.WrapLon(wt.Georeference.longitude - _longitude)) > 1e-5 ||
                wt.FirstLocalGroundAt < wt.LoadStartedAt || wt.SnapshotHoldingGround || wt.ActiveTileCount < 8)
            {
                ResetReadiness();
                return;
            }

            if (_loadStartedAt != wt.LoadStartedAt)
            {
                _loadStartedAt = wt.LoadStartedAt;
                ResetReadiness();
            }
            float now = Time.unscaledTime;
            bool fullView = wt.LoadDoneAt >= wt.LoadStartedAt;
            bool fallbackCandidate = wt.ActiveTileCount >= 12 && now - wt.FirstLocalGroundAt >= 14f &&
                wt.TilesCreatedLastSecond == 0;
            float progress = !fullView && (wt.DynamicLoadingFullRange || fallbackCandidate)
                ? wt.Tileset.ComputeLoadProgress() : 0f;
            bool primary = fullView || (wt.DynamicLoadingFullRange && progress >= 98f);
            bool fallback = fallbackCandidate && progress >= 90f;
            if (!primary) _primarySince = -1f;
            if (!fallback) _fallbackSince = -1f;
            if (!primary && !fallback)
            {
                ResetReadiness();
                return;
            }
            if (now < _nextGroundCheck) return;
            if (!WorldTiles.OverviewGroundAt(out float groundY, out _))
            {
                ResetReadiness();
                _nextGroundCheck = now + 0.25f;
                return;
            }

            _nextGroundCheck = now + 0.25f;
            if (_primarySince < 0f && _fallbackSince < 0f)
                _minGround = _maxGround = groundY;
            _minGround = Mathf.Min(_minGround, groundY);
            _maxGround = Mathf.Max(_maxGround, groundY);
            if (_maxGround - _minGround > 1f)
            {
                _primarySince = _fallbackSince = -1f;
                _minGround = _maxGround = groundY;
            }
            if (primary && _primarySince < 0f) _primarySince = now;
            if (fallback && _fallbackSince < 0f) _fallbackSince = now;
            if ((_primarySince >= 0f && now - _primarySince >= 1.2f) ||
                (_fallbackSince >= 0f && now - _fallbackSince >= 1.5f))
            {
                string key = _pendingKey;
                CancelPending();
                if (!HasSavedFileOrCached(key)) Capture(key, groundY);
            }
        }

        private static Texture2D NewTexture(string key, int width, int height) => new Texture2D(width, height, TextureFormat.RGB24, false)
        {
            name = "PlaceThumb_" + key,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
            hideFlags = HideFlags.HideAndDontSave
        };

        private static void Capture(string key, float groundY)
        {
            var main = Camera.main;
            var link = Link.Instance;
            Vector3 anchor = link && link.LinkRequested ? link.PadV : new Vector3(0f, groundY, 0f);
            var eye = anchor + new Vector3(0f, 40f, -70f);
            var proxy = link && link.Proxy ? link.Proxy.gameObject : null;
            bool restoreProxy = proxy && proxy.activeSelf;
            var previousTarget = RenderTexture.active;
            GameObject cameraObject = null;
            Camera camera = null;
            RenderTexture target = null;
            Texture2D texture = null;
            byte[] bytes;
            try
            {
                cameraObject = new GameObject("PlaceThumbnailCamera") { hideFlags = HideFlags.HideAndDontSave };
                camera = cameraObject.AddComponent<Camera>();
                camera.enabled = false;
                camera.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(anchor + new Vector3(0f, 10f, 0f) - eye, Vector3.up));
                camera.cullingMask = (main && main.cullingMask != 0 ? main.cullingMask : ~0) & ~((1 << 5) | (1 << 30));
                camera.clearFlags = CameraClearFlags.Skybox;
                camera.backgroundColor = main ? main.backgroundColor : Color.black;
                camera.fieldOfView = 60f;
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = main ? Mathf.Max(main.farClipPlane, 6000f) : 6000f;
                camera.allowHDR = main && main.allowHDR;
                FlightCamera.ConfigureBaseCamera(camera);
                target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32) { antiAliasing = 1 };
                if (!target.Create()) return;
                camera.targetTexture = target;
                if (restoreProxy) proxy.SetActive(false);
                camera.Render();
                RenderTexture.active = target;
                texture = NewTexture(key, Width, Height);
                texture.ReadPixels(new Rect(0f, 0f, Width, Height), 0, 0, false);
                texture.Apply(false, false);
                bytes = texture.EncodeToJPG(85);
                if (bytes == null || bytes.Length == 0) return;
                texture.Apply(false, true);
                if (SaveThumbnail(key, bytes))
                {
                    Cache[key] = texture;
                    MissingOnDisk.Remove(key);
                    texture = null;
                    Debug.Log($"ViewerDiagnostics place_thumbnail_saved key={key} bytes={bytes.Length}");
                }
            }
            catch (Exception e) { Debug.LogWarning($"ViewerDiagnostics place_thumbnail_failed error={e.GetType().Name}"); }
            finally
            {
                RenderTexture.active = previousTarget;
                if (camera) camera.targetTexture = null;
                if (restoreProxy && proxy) proxy.SetActive(true);
                if (target) DestroyImmediate(target);
                if (cameraObject) DestroyImmediate(cameraObject);
                if (texture) Destroy(texture);
            }
        }

        private static bool SaveThumbnail(string key, byte[] bytes)
        {
            if (ViewerBoot.IsQuitting || UiTourRunner.SuppressDiskWrites) return false;
            string path = ThumbnailPath(key);
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(ThumbnailDirectory);
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
                return true;
            }
            finally { DeleteTemporaryFile(temp); }
        }

        private static void DeleteTemporaryFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
