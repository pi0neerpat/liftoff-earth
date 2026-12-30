using CesiumForUnity;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Profiling;

namespace LiftoffPassthru
{
    /// <summary>
    /// The Google Photorealistic 3D Tiles world (plan U4): one CesiumGeoreference and one tileset for the whole run
    /// (KTD5, so the root is reused when possible). The Viewer raycasts tile meshes for local ground queries
    /// and streams readable tile meshes to Liftoff. Credits are forced on screen (Google's logo and data attributions must stay visible), except in research-cache mode.
    /// The tileset is always built from the key in the local config; one saved in a scene is replaced (the key never lives in the repo).
    /// </summary>
    internal sealed class WorldTiles : MonoBehaviour
    {
        internal static WorldTiles Instance;

        internal CesiumGeoreference Georeference { get; private set; }
        internal Cesium3DTileset Tileset { get; private set; }
        internal bool IsMoon { get; private set; }
        internal const long CesiumMoonAssetId = 2684829;
        internal bool Releasing => _releasing;
        internal bool SnapshotHoldingGround => _snapshot && _snapshot.gameObject.activeInHierarchy && !_snapshotHandedOff;
        internal bool DynamicLoadingFullRange => !_distanceExcluder || _distanceExcluder.IsFullRange;
        internal bool IsGreeneryGroundCandidate => !IsMoon && !HomeMenu.Open && !ResearchTileCacheHost.Enabled &&
            Tileset && Tileset.isActiveAndEnabled && !Tileset.suspendUpdate && !PlaceLoadPending && !Releasing &&
            !SnapshotHoldingGround && !(Link.Instance && Link.Instance.PortalTeleportPending) &&
            FirstLocalGroundAt >= LoadStartedAt && LoadStartedAt >= 0f && DynamicLoadingFullRange &&
            Tileset.ComputeLoadProgress() >= 100f;
        internal int GreeneryGeometryRevision { get; private set; }
        internal Camera TourCoverageCamera { get; set; }
        private DistanceTileExcluder _distanceExcluder;
        private Vector3 _lastFocusPos, _loadingFocus;
        private CesiumCameraManager _groundCameraManager;
        private Camera _groundCamera;
        private RenderTexture _groundCameraTarget;
        private Camera _mainCamera, _rearCamera;
        private int _lastSseHeight;
        private Vector3 _groundCameraFocus, _rearViewPosition;
        private Quaternion _rearViewRotation;
        private bool _rearCameraPositioned;
        private bool _groundCameraPositioned, _groundCameraHasGround;
        private float _originGroundY;
        private Cesium3DTileset _snapshot;
        private CesiumEllipsoid _moonEllipsoid, _georeferenceEllipsoid;
        private readonly Dictionary<int, string> _tileUrls = new Dictionary<int, string>();
        private readonly HashSet<GameObject> _mainTileObjects = new HashSet<GameObject>();
        private float _snapshotStartedAt;
        private bool _snapshotHandedOff, _snapshotSaved;
        private bool _freshTraversal, _sawIncompleteProgress, _mainPaused;
        private static readonly float[] AutoRecoverDelays = { 2f, 10f, 30f };
        private readonly Queue<float> _autoRecoverTimes = new Queue<float>(AutoRecoverDelays.Length);
        private float _autoRecoverAt = -1f;
        private long _autoRecoverCode;
        private long _placeChangeBefore, _placeChangeMonoBefore, _placeChangeReservedBefore;
        private int _placeChangeTileCount;
        private bool _releasing;
        private bool _shuttingDown;
        private Coroutine _releaseRoutine;
        private int _loadStartFrame, _settleFrame;
        private float _settleFrom;
        private float _lastTileCreatedAt;
        internal sealed class TrackedTile
        {
            internal GameObject Root, Go;
            internal Transform Transform;
            internal Renderer Renderer;
            internal MeshFilter MeshFilter;
            internal Vector3[] RayVerts;
            internal int[] RayTris;
            internal Bounds LocalBounds;
            internal bool HasRayMesh;
            internal bool IsMain, CountedActive, InGreenerySite, IsTriangleMesh, Registered = true;

            internal bool Alive => Registered && Root && Go && Renderer && MeshFilter;
            internal bool Active => Alive && Go.activeInHierarchy && Renderer.enabled;
        }

        private static readonly List<MeshFilter> MeshFilterBuffer = new List<MeshFilter>();
        private readonly List<TrackedTile> _trackedTiles = new List<TrackedTile>();
        private const int RayMeshLimit = 64;
        private const int RayMeshByteLimit = 8 * 1024 * 1024;
        private readonly Queue<TrackedTile> _rayMeshOrder = new Queue<TrackedTile>(RayMeshLimit);
        private long _rayMeshBytes;
        private int _activeTileCount, _tilesCreatedInWindow;
        private float _nextTileWindow, _nextTileCompaction, _nextSnapshotProgress, _nextSnapshotHandoff, _snapshotProgress;
        internal IReadOnlyList<TrackedTile> TrackedTiles => _trackedTiles;
        internal int ActiveTileCount => _activeTileCount;
        internal int TrackedColliderCount => _rayMeshOrder.Count;
        internal int TilesCreatedLastSecond { get; private set; }
        internal float LoadProgress { get; private set; }
        /// <summary>One-line problem for the on-screen display (empty when fine).</summary>
        internal static string Problem = "";
        internal float LoadStartedAt { get => _loadStartedAt; private set { _loadStartedAt = value; LoadDoneAt = -1f; } }
        private float _loadStartedAt, _nextProgress;
        private float _nextProfile;
        private int _tilesCreated, _tilesCreatedAtFrame, _tilesCreatedInterval, _profileFrames;
        private float _profileFrameMs, _profileFrameMaxMs, _createdFrameSeconds, _idleFrameSeconds;
        private long _cacheHitsAtProfile, _cacheMissesAtProfile;
        private bool _loggedFirstTile, _loggedFirstGround, _loggedDone;
        /// <summary>When the view first reported 100% loaded since <see cref="LoadStartedAt"/>, or -1 while loading.</summary>
        internal float LoadDoneAt { get; private set; } = -1f;
        private const float LoadBarCompleteThreshold = 0.95f;
        private bool _loadBarDone;
        internal float UiLoadProgress { get; private set; }
        internal bool ShowLoadBar { get; private set; }
        internal float FirstTileAt { get; private set; } = -1f;
        internal float FirstLocalGroundAt { get; private set; } = -1f;
        internal float FirstTileSeconds => FirstTileAt < 0f ? -1f : FirstTileAt - LoadStartedAt;
        internal float FirstLocalGroundSeconds => FirstLocalGroundAt < 0f ? -1f : FirstLocalGroundAt - LoadStartedAt;

        public void MarkFlightReady()
        {
            if (_loadBarDone) return;
            UiLoadProgress = 1f;
            _loadBarDone = true;
            ShowLoadBar = false;
        }

        internal void MarkLoadStarted()
        {
            if (WorldStream.Instance) WorldStream.Instance.ResetProfile();
            if (WorldStream.Instance) WorldStream.Instance.ResetObjectFrame();
            _lastFocusPos = Vector3.zero;
            _snapshotSaved = false;
            LoadStartedAt = Time.unscaledTime;
            LoadProgress = 0f;
            _nextProgress = Time.unscaledTime;
            _nextTileWindow = Time.unscaledTime + 1f;
            _tilesCreatedInWindow = TilesCreatedLastSecond = 0;
            _loadBarDone = false;
            UiLoadProgress = 0f;
            ShowLoadBar = true;
            _loadStartFrame = _settleFrame = Time.frameCount;
            _settleFrom = Time.unscaledTime;
            _lastTileCreatedAt = Time.unscaledTime;
            _freshTraversal = _sawIncompleteProgress = false;
            FirstTileAt = FirstLocalGroundAt = -1f;
            _originGroundY = 0f;
            var link = Link.Instance;
            Vector3 focus = link && link.LinkRequested ? link.PadV : Vector3.zero;
            if (link && link.LinkRequested && link.Spawned && link.Latest != null &&
                link.SamplePose(out var dronePos, out _)) focus = dronePos;
            if (link && link.PortalTeleportPending) focus = link.PortalTeleportTarget;
            ResetDistanceLoading(focus);
            SnapGroundCameraTo(focus);
            _loggedFirstTile = _loggedFirstGround = _loggedDone = false;
            _cacheLoggedFull = false;
            _nextProfile = Time.unscaledTime + 1f;
            _tilesCreated = _tilesCreatedAtFrame = _tilesCreatedInterval = _profileFrames = 0;
            _profileFrameMs = _profileFrameMaxMs = _createdFrameSeconds = _idleFrameSeconds = 0f;
            _cacheHitsAtProfile = ResearchTileCacheHost.Cache != null ? ResearchTileCacheHost.Cache.Hits : 0;
            _cacheMissesAtProfile = ResearchTileCacheHost.Cache != null ? ResearchTileCacheHost.Cache.Misses : 0;
            _nextGroundSample = Time.unscaledTime;
            if (FlightCamera.ViewerDiagnostics)
            {
                var c = ViewerKey.Config;
                double lat = Georeference ? Georeference.latitude : c.startLatitude;
                double lon = Georeference ? Georeference.longitude : c.startLongitude;
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "ViewerDiagnostics load_start lat={0:0.000000} lon={1:0.000000} sse={2:0.#} culled_sse={3:0.#} cache_mb={4} simultaneous_loads={5} preload_siblings={6} frustum_culling={7} physics_meshes={8} research_cache={9}",
                    lat, lon, c.maximumScreenSpaceError, c.culledScreenSpaceError, c.maximumCachedMegabytes,
                    TileLoadCap, c.preloadSiblings, true, false, ResearchTileCacheHost.Enabled ? "on" : "off"));
            }
        }

        private void Awake()
        {
            Instance = this;
            _mainCamera = Camera.main;
            Cesium3DTileset.OnCesium3DTilesetLoadFailure += OnLoadFailure;

            if (!TryStart())
            {
                Problem = "No Google Maps key yet: paste it in the box, or see the README.";
                Debug.LogWarning("No Google Maps key found: waiting for one to be entered");
            }
        }

        /// <summary>Builds the tileset once a key is known (at startup, or after the key box saved one). False while there is no key.</summary>
        internal bool TryStart()
        {
            if (ViewerBoot.IsQuitting) return false;
            if (Tileset) return true;
            if (IsMoon ? ViewerKey.CesiumIonToken.Length == 0 : ViewerKey.Key.Length == 0) return false;
            ResearchTileCacheHost.Start();
            if (HomeMenu.Open) { EnsureGeoreference(); return true; }
            Problem = "";
            MarkLoadStarted();
            // The key lives in the local config (KTD6), never in a scene: a tileset saved in the scene (the spike scene, with
            // its own URL) is replaced by one built from the key. Its georeference, if any, is reused.
            foreach (var old in FindObjectsOfType<Cesium3DTileset>())
            {
                Debug.Log("WorldTiles: replacing a tileset saved in the scene with one built from the local key");
                if (old.GetComponent<CesiumGeoreference>()) Destroy(old); else Destroy(old.gameObject);
            }
            Create();
            return Tileset != null;
        }

        /// <summary>Highest solid surface at x, z (active tile meshes): a ray from far above. False until tiles have loaded there.</summary>
        internal static bool GroundAt(float x, float z, out float y) => GroundAt(x, z, out y, out _);

        internal static bool GroundAt(float x, float z, out float y, out Vector3 normal) => GroundAt(x, z, out y, out normal, float.MaxValue);

        internal static bool GroundAt(float x, float z, out float y, out Vector3 normal, float maxTileSpan, bool mainOnly = false)
        {
            var wt = Instance;
            if (wt && wt.RaycastTiles(new Vector3(x, 15000f, z), Vector3.down, 30000f, maxTileSpan, mainOnly, out var hit))
            {
                y = hit.Point.y; normal = hit.Normal;
                return true;
            }
            y = 0f; normal = Vector3.up;
            return false;
        }

        internal static bool OverviewGroundAt(out float y, out bool rejected)
        {
            rejected = false;
            // Coarse tiles answer first and are off by hundreds of metres (the same 1009 m at NYC on every visit, street
            // level -43 m): the overview waits for street-scale tiles. shortcut: 2 km span, retune if far places never settle.
            if (!GroundAt(0f, 0f, out y, out _, OverviewMaxTileSpan)) { rejected = GroundAt(0f, 0f, out _); return false; }
            var nearby = new List<float> { y };
            for (int i = 0; i < 8; i++)
            {
                float a = i * Mathf.PI / 4f;
                if (GroundAt(Mathf.Cos(a) * 25f, Mathf.Sin(a) * 25f, out float sample, out _, OverviewMaxTileSpan)) nearby.Add(sample);
            }
            nearby.Sort();
            float low = nearby[Mathf.Min(nearby.Count - 1, nearby.Count / 10)];
            if (y > low + 1500f) { rejected = true; return false; }
            y = low;
            return true;
        }

        private const float OverviewMaxTileSpan = 2000f;
        internal const float RefinedTileSpan = OverviewMaxTileSpan;

        internal struct TileRayHit
        {
            internal bool Hit;
            internal float Distance;
            internal Vector3 Point, Normal;
            internal TrackedTile Tile;
        }

        internal bool RaycastTiles(Vector3 origin, Vector3 direction, float maxDistance, float maxTileSpan, bool mainOnly, out TileRayHit best)
        {
            best = default;
            float directionSq = direction.sqrMagnitude;
            if (_releasing || directionSq < 1e-12f) return false;
            direction /= Mathf.Sqrt(directionSq);
            bool vertical = Mathf.Abs(direction.x) < 1e-5f && Mathf.Abs(direction.z) < 1e-5f;
            bool axial = vertical && direction.x == 0f && direction.z == 0f;
            var worldRay = new Ray(origin, direction);
            float bestDist = maxDistance;
            Vector3 bestV0 = default, bestV1 = default, bestV2 = default;

            foreach (var tile in _trackedTiles)
            {
                if (!tile.Active || !tile.IsTriangleMesh || (mainOnly && !tile.IsMain)) continue;
                Bounds wb = tile.Renderer.bounds;
                if (maxTileSpan < float.MaxValue && Mathf.Max(wb.size.x, wb.size.z) > maxTileSpan) continue;
                bool inColumn = false;
                if (vertical)
                {
                    var min = wb.min;
                    var max = wb.max;
                    inColumn = origin.x >= min.x && origin.x <= max.x && origin.z >= min.z && origin.z <= max.z &&
                        (direction.y < 0f ? min.y <= origin.y && max.y >= origin.y - bestDist
                                          : max.y >= origin.y && min.y <= origin.y + bestDist);
                }
                // A near-vertical ray can enter a tile outside the origin's column.
                if (!inColumn && (axial || !wb.IntersectRay(worldRay, out float boxDist) || boxDist > bestDist)) continue;
                if (!GetRayMesh(tile, out var verts, out var tris, out var localBounds)) continue;

                var inv = tile.Transform.worldToLocalMatrix;
                var lo = inv.MultiplyPoint3x4(origin);
                var ld = inv.MultiplyVector(direction);
                float ldLen = ld.magnitude;
                if (ldLen < 1e-7f) continue;
                if (!localBounds.Contains(lo) && (!localBounds.IntersectRay(new Ray(lo, ld / ldLen), out float localBoxDist) ||
                    localBoxDist / ldLen > bestDist)) continue;

                // Keep ld unnormalized so the triangle parameter is a world-space distance.
                int bestIndex = -1;
                for (int i = 0; i < tris.Length; i += 3)
                {
                    var v0 = verts[tris[i]];
                    var e1 = verts[tris[i + 1]] - v0;
                    var e2 = verts[tris[i + 2]] - v0;
                    var p = Vector3.Cross(ld, e2);
                    float det = Vector3.Dot(e1, p);
                    if (Mathf.Abs(det) <= 1e-7f) continue;
                    float invDet = 1f / det;
                    var fromVertex = lo - v0;
                    float u = Vector3.Dot(fromVertex, p) * invDet;
                    if (u < 0f || u > 1f) continue;
                    var q = Vector3.Cross(fromVertex, e1);
                    float v = Vector3.Dot(ld, q) * invDet;
                    if (v < 0f || u + v > 1f) continue;
                    float t = Vector3.Dot(e2, q) * invDet;
                    if (t >= 0f && t < bestDist)
                    {
                        bestDist = t;
                        bestIndex = i;
                    }
                }
                if (bestIndex < 0) continue;
                best.Tile = tile;
                // A later candidate can evict this mesh before we compute the normal.
                bestV0 = verts[tris[bestIndex]];
                bestV1 = verts[tris[bestIndex + 1]];
                bestV2 = verts[tris[bestIndex + 2]];
            }

            if (best.Tile == null) return false;
            var toWorld = best.Tile.Transform.localToWorldMatrix;
            var w0 = toWorld.MultiplyPoint3x4(bestV0);
            var w1 = toWorld.MultiplyPoint3x4(bestV1);
            var w2 = toWorld.MultiplyPoint3x4(bestV2);
            var normal = Vector3.Cross(w1 - w0, w2 - w0);
            float normalLength = normal.magnitude;
            if (normalLength > 0f) normal /= normalLength;
            if (Vector3.Dot(normal, direction) > 0f) normal = -normal;
            best.Hit = true;
            best.Distance = bestDist;
            best.Point = origin + direction * bestDist;
            best.Normal = normal;
            return true;
        }

        private bool GetRayMesh(TrackedTile tile, out Vector3[] verts, out int[] tris, out Bounds bounds)
        {
            verts = tile.RayVerts;
            tris = tile.RayTris;
            bounds = tile.LocalBounds;
            if (tile.HasRayMesh) return true;
            var mesh = tile.MeshFilter.sharedMesh;
            if (!mesh || !mesh.isReadable) return false;
            verts = mesh.vertices;
            tris = mesh.triangles;
            bounds = mesh.bounds;
            long bytes = RayMeshSize(verts, tris);
            // shortcut: oversized meshes use transient arrays, switch to batched mesh reads if profiling shows allocation spikes.
            if (bytes > RayMeshByteLimit) return true;
            while (_rayMeshOrder.Count >= RayMeshLimit || _rayMeshBytes + bytes > RayMeshByteLimit)
                ClearRayMesh(_rayMeshOrder.Dequeue());
            tile.RayVerts = verts;
            tile.RayTris = tris;
            tile.LocalBounds = bounds;
            tile.HasRayMesh = true;
            _rayMeshBytes += bytes;
            _rayMeshOrder.Enqueue(tile);
            return true;
        }

        private static long RayMeshSize(Vector3[] verts, int[] tris) => 12L * verts.Length + 4L * tris.Length;

        private void ClearRayMesh(TrackedTile tile)
        {
            _rayMeshBytes -= RayMeshSize(tile.RayVerts, tile.RayTris);
            tile.RayVerts = null;
            tile.RayTris = null;
            tile.HasRayMesh = false;
        }

        private void TrackGreenery(TrackedTile tile)
        {
            if (!tile.IsMain || !tile.IsTriangleMesh) return;
            var greenery = BryantParkGreenery.Instance;
            bool inside = tile.CountedActive && greenery && greenery.AtSite && greenery.IntersectsSite(tile.Renderer.bounds);
            if (inside == tile.InGreenerySite) return;
            tile.InGreenerySite = inside;
            GreeneryGeometryRevision++;
        }

        private void RemoveTrackedTile(int index)
        {
            var tile = _trackedTiles[index];
            if (tile.InGreenerySite) GreeneryGeometryRevision++;
            tile.Registered = false;
            if (tile.CountedActive) _activeTileCount--;
            if (tile.HasRayMesh)
            {
                int count = _rayMeshOrder.Count;
                for (int i = 0; i < count; i++)
                {
                    var cached = _rayMeshOrder.Dequeue();
                    if (cached != tile) _rayMeshOrder.Enqueue(cached);
                }
                ClearRayMesh(tile);
            }
            int last = _trackedTiles.Count - 1;
            _trackedTiles[index] = _trackedTiles[last];
            _trackedTiles.RemoveAt(last);
        }

        private void ClearTrackedTiles(bool main)
        {
            CompactTrackedTiles();
            for (int i = _trackedTiles.Count - 1; i >= 0; i--)
                if (_trackedTiles[i].IsMain == main) RemoveTrackedTile(i);
            if (main) _mainTileObjects.Clear();
        }

        private void CompactTrackedTiles()
        {
            bool trackSite = BryantParkGreenery.Instance && BryantParkGreenery.Instance.AtSite;
            for (int i = _trackedTiles.Count - 1; i >= 0; i--)
            {
                var tile = _trackedTiles[i];
                if (!tile.Alive) { RemoveTrackedTile(i); continue; }
                bool active = tile.Active;
                if (tile.CountedActive != active)
                {
                    _activeTileCount += active ? 1 : -1;
                    tile.CountedActive = active;
                }
                if (tile.InGreenerySite || trackSite)
                    TrackGreenery(tile);
            }
        }

        private void EnsureGroundCamera()
        {
            if (ViewerBoot.IsQuitting || _groundCamera || !Georeference) return;
            var go = new GameObject("GroundCoverageCamera");
            go.transform.SetParent(Georeference.transform, false);
            _groundCamera = go.AddComponent<Camera>();
            _groundCamera.enabled = false;
            _groundCamera.fieldOfView = 95f;
            _groundCamera.nearClipPlane = 1f;
            _groundCamera.farClipPlane = 600f;
            _groundCameraTarget = new RenderTexture(320, 320, 0);
            _groundCamera.targetTexture = _groundCameraTarget;
            _groundCamera.aspect = 1f;
            _groundCamera.cullingMask = 0;
            Debug.Log($"WorldTiles: ground coverage viewport {_groundCamera.pixelWidth}x{_groundCamera.pixelHeight}");
            _groundCameraManager = CesiumCameraManager.GetOrCreate(Georeference.gameObject);
            var cameras = _groundCameraManager.additionalCameras;
            if (!cameras.Contains(_groundCamera)) cameras.Add(_groundCamera);
            _groundCameraPositioned = false;
            if (UiTourRunner.Active) Debug.Log("UI tour trace: ground camera registered");
        }

        internal void RegisterExtraCamera(Camera camera)
        {
            if (ViewerBoot.IsQuitting || !camera) return;
            EnsureGroundCamera();
            if (!_groundCameraManager) return;
            var cameras = _groundCameraManager.additionalCameras;
            if (!cameras.Contains(camera)) cameras.Add(camera);
        }

        internal void UnregisterExtraCamera(Camera camera)
        {
            if (!camera || !_groundCameraManager) return;
            _groundCameraManager.additionalCameras.Remove(camera);
        }

        internal void UpdateGroundCamera(Vector3 focus)
        {
            EnsureGroundCamera();
            if (!_groundCamera) return;
            bool groundReady = FirstLocalGroundAt >= 0f;
            if (_groundCameraPositioned && _groundCameraHasGround == groundReady &&
                (focus - _groundCameraFocus).sqrMagnitude <= 5f * 5f) return;

            _groundCameraPositioned = true;
            _groundCameraHasGround = groundReady;
            _groundCameraFocus = focus;
            float camY = groundReady ? Mathf.Max(focus.y, _originGroundY) + 95f : Mathf.Max(focus.y + 110f, 240f);
            _groundCamera.farClipPlane = groundReady ? Mathf.Max(450f, camY - _originGroundY + 300f) : 1200f;
            _groundCamera.transform.SetPositionAndRotation(new Vector3(focus.x, camY, focus.z), Quaternion.Euler(90f, 0f, 0f));
        }

        internal void SnapGroundCameraTo(Vector3 target)
        {
            if (ViewerBoot.IsQuitting) return;
            if (_distanceExcluder && _loadingFocus != target && _distanceExcluder.Active)
                ResetDistanceLoading(target);
            else if (_distanceExcluder)
                _distanceExcluder.SetFocus(target.x, target.z, target.y);
            _loadingFocus = target;
            _groundCameraFocus = target;
            _groundCameraPositioned = false;
            UpdateGroundCamera(target);
        }

        private void CreateRearCamera()
        {
            DestroyRearCamera();
            if (!_groundCameraManager) return;
            var go = new GameObject("RearCoverageCamera");
            go.transform.SetParent(Georeference.transform, false);
            _rearCamera = go.AddComponent<Camera>();
            _rearCamera.enabled = false;
            _rearCamera.cullingMask = 0;
            _rearCamera.fieldOfView = 110f;
            _rearCamera.pixelRect = new Rect(0, 0, 320, 180);
            _rearCamera.nearClipPlane = 1f;
            _rearCamera.farClipPlane = 600f;
            UpdateRearCamera();
            _groundCameraManager.additionalCameras.Add(_rearCamera);
        }

        private void DestroyRearCamera()
        {
            if (_groundCameraManager) _groundCameraManager.additionalCameras.Remove(_rearCamera);
            if (_rearCamera) Destroy(_rearCamera.gameObject);
            _rearCamera = null;
            _rearCameraPositioned = false;
        }

        private static readonly float RearRotationThreshold = Mathf.Cos(2.5f * Mathf.PI / 180f);

        private void UpdateRearCamera()
        {
            if (!_rearCamera || !_mainCamera) return;
            var view = (TourCoverageCamera ? TourCoverageCamera : _mainCamera).transform;
            Vector3 position = view.position;
            Quaternion rotation = view.rotation;
            // Unit quaternion dot product is the cosine of half the angle between rotations.
            float alignment = rotation.x * _rearViewRotation.x + rotation.y * _rearViewRotation.y +
                rotation.z * _rearViewRotation.z + rotation.w * _rearViewRotation.w;
            if (_rearCameraPositioned && (position - _rearViewPosition).sqrMagnitude <= 2f * 2f &&
                Mathf.Abs(alignment) >= RearRotationThreshold) return;
            _rearCameraPositioned = true;
            _rearViewPosition = position;
            _rearViewRotation = rotation;
            var backward = -view.forward;
            backward.y = -0.1f;
            _rearCamera.transform.SetPositionAndRotation(position, Quaternion.LookRotation(backward.normalized));
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            if (_groundCameraTarget)
            {
                if (_groundCamera) _groundCamera.targetTexture = null;
                _groundCameraTarget.Release();
                Destroy(_groundCameraTarget);
            }
            if (_shuttingDown) return;
            Cesium3DTileset.OnCesium3DTilesetLoadFailure -= OnLoadFailure;
            ClearTrackedTiles(true);
            ClearTrackedTiles(false);
            DestroyRearCamera();
            if (_groundCameraManager) _groundCameraManager.additionalCameras.Remove(_groundCamera);
            if (_groundCamera) Destroy(_groundCamera.gameObject);
            if (_moonEllipsoid) Destroy(_moonEllipsoid);
        }

        internal void Shutdown()
        {
            if (_shuttingDown) return;
            _shuttingDown = _releasing = true;
            Cesium3DTileset.OnCesium3DTilesetLoadFailure -= OnLoadFailure;
            if (_releaseRoutine != null) StopCoroutine(_releaseRoutine);
            _releaseRoutine = null;

            // Deactivation stops native traversal before the loopback proxy shuts down.
            DisposeTileset(_snapshot, "snapshot_tileset");
            DisposeTileset(Tileset, "main_tileset");
            _snapshot = null;
            Tileset = null;
            if (_groundCameraManager) _groundCameraManager.additionalCameras.Clear();

            foreach (var credits in Resources.FindObjectsOfTypeAll<CesiumCreditSystem>())
            {
                if (!credits || !credits.gameObject.scene.IsValid()) continue;
                try
                {
                    credits.gameObject.SetActive(false);
                    credits.Dispose();
                }
                catch (Exception e) { LogShutdownError("cesium_credits", e); }
            }
            if (Georeference)
            {
                try
                {
                    Georeference.enabled = false;
                    Georeference.Dispose();
                }
                catch (Exception e) { LogShutdownError("georeference", e); }
                Georeference = null;
            }
            if (_georeferenceEllipsoid)
            {
                try { _georeferenceEllipsoid.Dispose(); }
                catch (Exception e) { LogShutdownError("georeference_ellipsoid", e); }
                Destroy(_georeferenceEllipsoid);
                _georeferenceEllipsoid = null;
            }
            if (_moonEllipsoid)
            {
                try { _moonEllipsoid.Dispose(); }
                catch (Exception e) { LogShutdownError("moon_ellipsoid", e); }
                Destroy(_moonEllipsoid);
                _moonEllipsoid = null;
            }
        }

        private static void DisposeTileset(Cesium3DTileset tileset, string phase)
        {
            if (!tileset) return;
            try
            {
                tileset.suspendUpdate = true;
                tileset.gameObject.SetActive(false);
                tileset.Dispose();
            }
            catch (Exception e) { LogShutdownError(phase, e); }
        }

        private static void LogShutdownError(string phase, Exception e)
        {
            Debug.LogWarning($"ViewerDiagnostics shutdown phase={phase} error={e.GetType().Name}");
        }

        private void EnsureGeoreference()
        {
            if (!Georeference) Georeference = FindObjectOfType<CesiumGeoreference>();
            if (!Georeference) { Georeference = new GameObject("CesiumGeoreference").AddComponent<CesiumGeoreference>(); var c = ViewerKey.Config; Georeference.SetOriginLongitudeLatitudeHeight(c.startLongitude, c.startLatitude, c.startHeight); }
            _georeferenceEllipsoid = Georeference.ellipsoid;
            if (!IsMoon) ResearchTileCacheHost.SetFocus(Georeference.latitude, Georeference.longitude, Georeference.height);
        }

        private CesiumEllipsoid GetMoonEllipsoid()
        {
            if (!_moonEllipsoid)
            {
                _moonEllipsoid = ScriptableObject.CreateInstance<CesiumEllipsoid>();
                _moonEllipsoid.SetRadii(new double3(1737400.0, 1737400.0, 1737400.0));
            }
            return _moonEllipsoid;
        }

        internal void SetBody(bool moon)
        {
            if (ViewerBoot.IsQuitting) return;
            IsMoon = moon;
            EnsureGeoreference();
            bool wasActive = Tileset && Tileset.gameObject.activeSelf;
            if (wasActive) Tileset.gameObject.SetActive(false);
            Georeference.ellipsoid = moon ? GetMoonEllipsoid() : CesiumEllipsoid.WGS84;
            _georeferenceEllipsoid = Georeference.ellipsoid;
            if (!Tileset) return;
            ConfigureTilesetSource();
            ApplyTerrainRendering(Tileset);
            if (wasActive)
            {
                CreateRearCamera();
                Tileset.gameObject.SetActive(true);
            }
        }

        private void ApplyTerrainRendering(Cesium3DTileset tileset)
        {
            var environment = EnvironmentController.Instance;
            tileset.opaqueMaterial = (!IsMoon && environment != null) ? environment.TerrainMaterial : null;
            tileset.enableFogCulling = false;
        }

        private void Create(bool showSnapshot = true)
        {
            var c = ViewerKey.Config;
            EnsureGeoreference();
            if (!_groundCamera) SnapGroundCameraTo(_groundCameraFocus);
            var geoGo = Georeference.gameObject;

            // Configured while inactive: every setter below would otherwise recreate the tileset (a new root request).
            var tsGo = new GameObject("GoogleTiles");
            tsGo.transform.SetParent(geoGo.transform, false);
            tsGo.SetActive(false);
            Tileset = tsGo.AddComponent<Cesium3DTileset>();
            Tileset.tilesetSource = CesiumDataSource.FromUrl;
            Tileset.url = ResearchTileCacheHost.Enabled ? ResearchTileCacheHost.RootUrl : ViewerKey.TilesetUrl;
            Tileset.createPhysicsMeshes = false;
            ApplyTerrainRendering(Tileset);
            Tileset.showCreditsOnScreen = !ResearchTileCacheHost.Enabled;
            if (ResearchTileCacheHost.Enabled) CesiumCreditSystem.GetDefaultCreditSystem().gameObject.SetActive(false);
            // These are optional preloads in Cesium 1.26. Required ancestors still provide fallback coverage.
            Tileset.preloadAncestors = false;
            Tileset.preloadSiblings = false;
            ApplyDetail(Tileset, false);
            Adopt(Tileset);
            _distanceExcluder = tsGo.AddComponent<DistanceTileExcluder>();
            ResetDistanceLoading(Vector3.zero);
            if (IsMoon) ConfigureMoonTileset();
            CreateRearCamera();
            tsGo.SetActive(true);
            if (!IsMoon && showSnapshot) ShowSnapshot(c.startLatitude, c.startLongitude);
            Debug.Log($"WorldTiles: {(IsMoon ? "Cesium Moon" : "Google")} tiles at {Georeference.latitude:0.0000}, {Georeference.longitude:0.0000}");
        }

        private void ConfigureTilesetSource()
        {
            if (IsMoon) { ConfigureMoonTileset(); return; }
            Tileset.tilesetSource = CesiumDataSource.FromUrl;
            Tileset.url = ResearchTileCacheHost.Enabled ? ResearchTileCacheHost.RootUrl : ViewerKey.TilesetUrl;
            Tileset.showCreditsOnScreen = !ResearchTileCacheHost.Enabled;
            CesiumCreditSystem.GetDefaultCreditSystem().gameObject.SetActive(!ResearchTileCacheHost.Enabled);
        }

        private void ConfigureMoonTileset()
        {
            Tileset.tilesetSource = CesiumDataSource.FromCesiumIon;
            Tileset.ionAssetID = CesiumMoonAssetId;
            Tileset.ionAccessToken = ViewerKey.CesiumIonToken;
            Tileset.showCreditsOnScreen = true;
            CesiumCreditSystem.GetDefaultCreditSystem().gameObject.SetActive(true);
        }

        internal void SyncCacheMode()
        {
            if (ViewerBoot.IsQuitting || UiTourRunner.SuppressDiskWrites) return;
            bool on = ResearchTileCacheHost.Enabled;
            var credits = CesiumCreditSystem.GetDefaultCreditSystem();
            if (credits) credits.gameObject.SetActive(IsMoon || !on);
            if (IsMoon || !Tileset) return;
            string wantUrl = on ? ResearchTileCacheHost.RootUrl : ViewerKey.TilesetUrl;
            if (Tileset.url == wantUrl && Tileset.showCreditsOnScreen == !on) return;
            bool was = Tileset.gameObject.activeSelf;
            if (was) Tileset.gameObject.SetActive(false);
            Tileset.url = wantUrl;
            Tileset.showCreditsOnScreen = !on;
            if (was) Tileset.gameObject.SetActive(true);
            if (!on && _snapshot) DestroySnapshot();
        }

        private uint TileLoadCap => (uint)Mathf.Min(16, Mathf.Max(1, ViewerKey.Config.maximumSimultaneousTileLoads));

        /// <summary>
        /// Sets the tile-detail properties. Each setter rebuilds the tileset (a new Google root request), so the object is
        /// switched off while they are set and back on once, which is a single rebuild.
        /// </summary>
        private bool ApplyDetail(Cesium3DTileset ts, bool toggle)
        {
            var c = ViewerKey.Config;
            _lastSseHeight = Screen.height;
            float scale = Mathf.Max(1f, _lastSseHeight / 1080f);
            float effectiveSse = c.maximumScreenSpaceError * scale;
            bool sseChanged = ts.maximumScreenSpaceError != effectiveSse;
            bool changed = sseChanged ||
                Mathf.Abs(ts.culledScreenSpaceError - c.culledScreenSpaceError) > 0.01f ||
                ts.maximumCachedBytes != (long)c.maximumCachedMegabytes * 1024 * 1024 || ts.preloadAncestors ||
                ts.maximumSimultaneousTileLoads != TileLoadCap || ts.preloadSiblings != c.preloadSiblings ||
                !ts.enableFrustumCulling || !ts.enforceCulledScreenSpaceError;
            if (!changed) return false;
            bool was = ts.gameObject.activeSelf;
            if (toggle && was)
            {
                ClearTrackedTiles(true);
                ts.gameObject.SetActive(false);
            }
            if (sseChanged)
            {
                ts.maximumScreenSpaceError = effectiveSse;
                Debug.Log(FormattableString.Invariant($"WorldTiles: SSE base={c.maximumScreenSpaceError:0.###} height={_lastSseHeight} scale={scale:0.###} effective={effectiveSse:0.###}"));
            }
            ts.preloadAncestors = false;
            ts.enableFrustumCulling = true;
            ts.enforceCulledScreenSpaceError = true;
            ts.culledScreenSpaceError = c.culledScreenSpaceError;
            ts.maximumCachedBytes = (long)c.maximumCachedMegabytes * 1024 * 1024;
            ts.maximumSimultaneousTileLoads = TileLoadCap;
            ts.preloadSiblings = c.preloadSiblings;
            if (toggle && was)
            {
                CreateRearCamera();
                ts.gameObject.SetActive(true);
            }
            Debug.Log($"WorldTiles: detail {c.maximumScreenSpaceError:0.#} px error (culled {c.culledScreenSpaceError:0.#}), cache {c.maximumCachedMegabytes} MB");
            return true;
        }

        internal void SetPreset(int index)
        {
            CancelAutoRecovery();
            var c = ViewerKey.Config;
            c.ApplyPreset(index);
            bool restarted = false;
            if (Tileset) { restarted = ApplyDetail(Tileset, true); if (restarted) MarkLoadStarted(); }
            bool saved = ViewerKey.SaveConfig();
            PlaceController.Status = !saved ? $"{c.tilePreset} active for this session; not saved: {ViewerKey.SaveError}" : restarted ? $"{c.tilePreset} tiles; loading restarted" : $"{c.tilePreset} selected; tile settings were already active";
        }

        /// <summary>Adjusts tile detail, rebuilding the tileset once if its settings change.</summary>
        private void ChangeDetail(float factor)
        {
            if (!Tileset) return;
            var c = ViewerKey.Config;
            c.tilePreset = "";
            c.maximumScreenSpaceError = Mathf.Clamp(c.maximumScreenSpaceError * factor, 1f, 32f);
            c.culledScreenSpaceError = Mathf.Clamp(c.culledScreenSpaceError * factor, 4f, 128f);
            if (ApplyDetail(Tileset, true)) MarkLoadStarted();
            if (!ViewerKey.SaveConfig())
            {
                PlaceController.SetTransientStatus($"Tile detail active for this session; not saved: {ViewerKey.SaveError}");
                return;
            }
            PlaceController.SetTransientStatus($"Tile detail: {c.maximumScreenSpaceError:0.#} px error ({(factor < 1f ? "finer" : "coarser")})");
        }

        /// <summary>Tile GameObjects are named with their URL, which carries the key: rename them as they appear.</summary>
        private void Adopt(Cesium3DTileset ts)
        {
            ts.OnTileGameObjectCreated += go =>
            {
                if (ViewerBoot.IsQuitting || !go || (ts != Tileset && ts != _snapshot)) return;
                bool isMain = ts == Tileset;
                if (!IsMoon && isMain && ResearchTileCacheHost.Cache != null && ViewerKey.Config.placeSnapshots)
                {
                    if (_tileUrls.Count > 20000) PruneTileUrls();
                    _tileUrls[go.GetInstanceID()] = go.name;
                }
                go.name = ViewerKey.Mask(go.name);
                go.GetComponentsInChildren<MeshFilter>(true, MeshFilterBuffer);
                foreach (var filter in MeshFilterBuffer)
                {
                    if (!filter || !filter.TryGetComponent<Renderer>(out var renderer)) continue;
                    var mesh = filter.sharedMesh;
                    var tile = new TrackedTile
                    {
                        Root = go, Go = filter.gameObject, Transform = filter.transform,
                        Renderer = renderer, MeshFilter = filter, IsMain = isMain,
                        IsTriangleMesh = mesh && mesh.isReadable && mesh.vertexCount >= 3 && mesh.subMeshCount > 0 &&
                            mesh.GetTopology(0) == MeshTopology.Triangles && mesh.GetIndexCount(0) >= 3
                    };
                    tile.CountedActive = tile.Active;
                    if (tile.CountedActive) _activeTileCount++;
                    _trackedTiles.Add(tile);
                    TrackGreenery(tile);
                }
                MeshFilterBuffer.Clear();
                _tilesCreatedInWindow++;
                if (isMain)
                {
                    _mainTileObjects.Add(go);
                    _lastTileCreatedAt = Time.unscaledTime;
                    // Tiles finishing in the first frames after a load start can be in-flight loads for the previous origin.
                    if (FirstTileAt < 0f && Time.frameCount > _settleFrame + 1) FirstTileAt = Time.unscaledTime;
                    _tilesCreated++;
                    _tilesCreatedInterval++;
                }
            };
            foreach (var t in ts.GetComponentsInChildren<Transform>(true)) t.name = ViewerKey.Mask(t.name);
        }

        private void OnLoadFailure(Cesium3DTilesetLoadFailureDetails d)
        {
            if (ViewerBoot.IsQuitting) return;
            if (d.tileset && d.tileset == _snapshot)
            {
                Debug.LogWarning("WorldTiles: place snapshot failed to load; using live tiles only: " + ViewerKey.Mask(d.message));
                DestroySnapshot();
                return;
            }

            bool hadTiles = LoadDoneAt >= 0f || _tilesCreated > 0 || ActiveTileCount > 0;
            long code = d.httpStatusCode;
            bool transientNet = code == 0 || code == 500 || code == 502 || code == 503 || code == 504;
            bool midSessionHttp = hadTiles && (code == 400 || code == 403 || code == 404 || code == 429);
            bool canAutoRecover = !IsMoon && d.tileset == Tileset && !_releasing && !HomeMenu.Open && (transientNet || midSessionHttp);
            if (canAutoRecover)
            {
                if (_autoRecoverAt >= 0f) return;
                float now = Time.unscaledTime;
                while (_autoRecoverTimes.Count > 0 && _autoRecoverTimes.Peek() < now - 300f)
                    _autoRecoverTimes.Dequeue();
                if (_autoRecoverTimes.Count < AutoRecoverDelays.Length)
                {
                    float delay = AutoRecoverDelays[_autoRecoverTimes.Count];
                    _autoRecoverTimes.Enqueue(now);
                    _autoRecoverAt = now + delay;
                    _autoRecoverCode = code;
                    _mainPaused = false;
                    Tileset.suspendUpdate = true;
                    PlaceController.SetTransientStatus($"Refreshing 3D tiles (HTTP {code}) in {delay:0} s…");
                    Problem = "";
                    if (FlightCamera.ViewerDiagnostics)
                        Debug.Log(string.Format(CultureInfo.InvariantCulture,
                            "ViewerDiagnostics auto_recover_tileset scheduled=true attempt={0} delay_s={1:0} http={2}", _autoRecoverTimes.Count, delay, code));
                    return;
                }
            }

            _autoRecoverAt = -1f;
            string why = IsMoon ? "Cesium Moon tiles failed to load (check your Cesium ion token)"
                       : d.httpStatusCode == 401 || d.httpStatusCode == 403 ? "Google rejected the key (check the Map Tiles API is enabled and the key allows it)"
                       : d.httpStatusCode == 429 ? "Google tile quota reached"
                       : "tiles failed to load";
            Problem = $"{why} [HTTP {d.httpStatusCode}]. F5 retries.";
            Debug.LogWarning($"WorldTiles: {why}: {ViewerKey.Mask(d.message)}");
            _mainPaused = false;
            if (d.tileset) d.tileset.suspendUpdate = true;
        }

        private void CancelAutoRecovery()
        {
            if (_autoRecoverAt < 0f) return;
            _autoRecoverAt = -1f;
            if (Tileset) Tileset.suspendUpdate = false;
        }

        private void Update()
        {
            if (ViewerBoot.IsQuitting) return;
            if (Tileset && !_releasing && Screen.height != _lastSseHeight &&
                ApplyDetail(Tileset, true) && !HomeMenu.Open) MarkLoadStarted();
            if (!_mainCamera) _mainCamera = Camera.main;
            UpdateRearCamera();
            float now = Time.unscaledTime;
            bool manualRetry = !HomeMenu.Open && !KeyPrompt.Active && Input.GetKeyDown(KeyCode.F5) && Tileset;
            bool autoRetry = _autoRecoverAt >= 0f && now >= _autoRecoverAt && Tileset && !_releasing && !HomeMenu.Open;
            if (manualRetry || autoRetry)
            {
                if (manualRetry) _autoRecoverTimes.Clear();
                _autoRecoverAt = -1f;
                Problem = "";
                ClearTrackedTiles(true);
                MarkLoadStarted();
                _mainPaused = Tileset.suspendUpdate = false;
                EnsureGroundCamera();
                CreateRearCamera();
                Tileset.RecreateTileset();
                if (!manualRetry && FlightCamera.ViewerDiagnostics)
                    Debug.Log(string.Format(CultureInfo.InvariantCulture,
                        "ViewerDiagnostics auto_recover_tileset triggered=true attempt={0} http={1}", _autoRecoverTimes.Count, _autoRecoverCode));
            }
            if (now >= _nextTileCompaction)
            {
                _nextTileCompaction = now + 0.25f;
                CompactTrackedTiles();
            }
            if (HomeMenu.Open)
            {
                ShowLoadBar = false;
                EnsureGroundCamera();
            }
            // Home shows the globe from orbit: no load timing, place snapshot or ground sampling until the place view returns.
            // The snapshot gets the shared load budget only briefly, and never while Home needs the globe.
            if (!_releasing && _mainPaused && (HomeMenu.Open || Time.unscaledTime - _snapshotStartedAt >= SnapshotPriorSeconds)) PauseMain(false);
            if (now >= _nextTileWindow)
            {
                _nextTileWindow = now + 1f;
                TilesCreatedLastSecond = _tilesCreatedInWindow;
                _tilesCreatedInWindow = 0;
                _mainTileObjects.RemoveWhere(tile => !tile);
            }
            if (HomeMenu.Open) return;
            if (_autoRecoverTimes.Count > 0 && _autoRecoverAt < 0f && Tileset && !Tileset.suspendUpdate &&
                LoadDoneAt >= 0f && now - LoadDoneAt >= 5f)
                _autoRecoverTimes.Clear();
            Vector3 focus = Vector3.zero;
            // A suspended tileset reports its pre-move state: settle time and frames count from when it resumed.
            if (_mainPaused) { _settleFrom = Time.unscaledTime; _settleFrame = Time.frameCount; }
            var link = Link.Instance;
            if (link && link.Spawned && link.Latest != null && link.SamplePose(out var dronePos, out _))
            {
                focus = dronePos;
                if (!IsMoon && Georeference && (dronePos - _lastFocusPos).sqrMagnitude > 50f * 50f)
                {
                    _lastFocusPos = dronePos;
                    double dLat = Georeference.latitude + dronePos.z / 111320.0;
                    double cosLat = System.Math.Max(0.01, System.Math.Cos(Georeference.latitude * System.Math.PI / 180.0));
                    double dLon = Georeference.longitude + dronePos.x / (111320.0 * cosLat);
                    ResearchTileCacheHost.SetFocus(dLat, dLon, Georeference.height + dronePos.y);
                }
            }
            else if (link && link.LinkRequested) focus = link.PadV;
            else if (FirstLocalGroundAt >= 0f && _mainCamera) focus = (TourCoverageCamera ? TourCoverageCamera : _mainCamera).transform.position;
            if (link && WorldStream.Instance && WorldStream.Instance.ResetFocus) focus = link.PadV;
            if (link && link.PortalTeleportPending) focus = link.PortalTeleportTarget;
            if (!_releasing)
            {
                _loadingFocus = focus;
                if (_distanceExcluder)
                {
                    _distanceExcluder.SteadyRadius = SteadyTileRadius;
                    _distanceExcluder.SetFocus(focus.x, focus.z, focus.y);
                }
                UpdateGroundCamera(focus);
            }
            if (_snapshot && !_snapshotReadyLogged && now >= _nextSnapshotProgress)
            {
                _nextSnapshotProgress = now + 0.25f;
                _snapshotProgress = _snapshot.ComputeLoadProgress();
            }
            // Measured: wall time from a load start (start, place, preset, detail change or retry) to the first 100% report. Tiles
            // keep loading as the camera moves, so later loads are not timed.
            bool pending = PlaceLoadPending || _releasing;
            if (_loadBarDone)
            {
                ShowLoadBar = false;
                UiLoadProgress = 1f;
            }
            else if (pending)
            {
                ShowLoadBar = true;
                float snap = _snapshot ? Mathf.Clamp01(_snapshotProgress / 100f) * 0.15f : 0f;
                UiLoadProgress = Mathf.Max(UiLoadProgress, snap);
            }
            else if (!Tileset)
            {
                ShowLoadBar = false;
                UiLoadProgress = 0f;
            }
            if (Tileset && LoadDoneAt < 0f && Time.unscaledTime >= _nextProgress)
            {
                _nextProgress = Time.unscaledTime + 0.25f;
                float progress = LoadProgress = Tileset.ComputeLoadProgress();
                if (!Tileset.suspendUpdate && !_releasing && _distanceExcluder && _distanceExcluder.Active)
                {
                    bool hasLocalGround = _distanceExcluder.Stage == 0 && progress >= 95f &&
                        GroundAt(focus.x, focus.z, out _, out _, RefinedTileSpan, mainOnly: true);
                    if (_distanceExcluder.Tick(progress, hasLocalGround))
                    {
                        _settleFrom = Time.unscaledTime;
                        _settleFrame = Time.frameCount;
                        _sawIncompleteProgress = false;
                        _freshTraversal = false;
                    }
                }
                if (!Tileset.suspendUpdate && DynamicLoadingFullRange)
                {
                    // Place changes report the previous origin's full state until Cesium traverses again: after at least one
                    // whole unsuspended frame, require incomplete progress, a new main tile, or 5 s settled at 100%.
                    bool traversed = Time.frameCount > _settleFrame + 1;
                    if (traversed && progress < 99.99f) _sawIncompleteProgress = true;
                    _freshTraversal = traversed && (_sawIncompleteProgress || FirstTileAt >= 0f || Time.unscaledTime - _settleFrom >= 5f);
                    if (_freshTraversal && progress >= 99.99f) LoadDoneAt = Time.unscaledTime;
                }
                if (!pending && !_loadBarDone)
                {
                    float stageFrac = Mathf.Clamp01(progress / 100f);
                    float candidate = LoadDoneAt >= 0f ? 1f : _mainPaused && _snapshot
                        ? Mathf.Clamp01(_snapshotProgress / 100f) * 0.15f
                        : _distanceExcluder != null
                            ? Mathf.Clamp01((_distanceExcluder.Stage + stageFrac) / DistanceTileExcluder.StageCount)
                            : stageFrac;
                    UiLoadProgress = Mathf.Max(UiLoadProgress, candidate);
                    if (UiLoadProgress >= LoadBarCompleteThreshold || LoadDoneAt >= 0f)
                        MarkFlightReady();
                    else ShowLoadBar = true;
                }
            }
            if (FlightCamera.ViewerDiagnostics)
            {
                float dt = Time.unscaledDeltaTime;
                _profileFrames++;
                _profileFrameMs += dt * 1000f;
                _profileFrameMaxMs = Mathf.Max(_profileFrameMaxMs, dt * 1000f);
                if (_tilesCreated != _tilesCreatedAtFrame) _createdFrameSeconds += dt; else _idleFrameSeconds += dt;
                _tilesCreatedAtFrame = _tilesCreated;
                if (Time.unscaledTime >= _nextProfile) LogLoadProfile(false);
                if (_freshTraversal && !_loggedFirstTile && FirstTileAt >= 0f) { _loggedFirstTile = true; LogMilestone("first_tile", FirstTileAt - LoadStartedAt, false); }
                if (!_loggedFirstGround && FirstLocalGroundAt >= 0f) { _loggedFirstGround = true; LogMilestone("first_origin_ground", FirstLocalGroundAt - LoadStartedAt, false); }
                if (!_loggedDone && LoadDoneAt >= 0f) { _loggedDone = true; LogLoadProfile(true); LogMilestone("first_full_view", LoadDoneAt - LoadStartedAt, true); LogMemory("first_full_view"); }
            }
            if (LoadDoneAt >= 0f && !IsMoon && !_snapshotSaved && ViewerKey.Config.placeSnapshots && ResearchTileCacheHost.Enabled) SaveSnapshot("full");
            // MainGroundReady means nearby main tiles are listed, their meshes were sent, and resend requests quieted.
            // Waiting for the whole view to reach 100% can strand the pilot on the snapshot.
            if (_snapshot && !_snapshotHandedOff && WorldStream.Instance && WorldStream.Instance.MainGroundReady)
                HandoffSnapshot("main_ground_ready");
            if (!_snapshotSaved && !_releasing && !IsMoon && ViewerKey.Config.placeSnapshots && ResearchTileCacheHost.Enabled && Tileset && _freshTraversal)
            {
                // Fresh traversal only: right after a release the empty tileset reports the old (full) progress.
                float progress = LoadProgress;
                if (progress >= 95f || FirstLocalGroundAt >= 0f && progress >= 80f && Time.unscaledTime - _lastTileCreatedAt >= 5f) SaveSnapshot("settled");
            }
            if (_snapshot && !_snapshotHandedOff && Time.unscaledTime - _snapshotStartedAt >= 120f && WorldStream.Instance && WorldStream.Instance.MainGroundReady)
                HandoffSnapshot("timeout_ground_ready");
            if (_snapshot && !_snapshotHandedOff && (!link || !link.LinkRequested) && now >= _nextSnapshotHandoff &&
                (LoadDoneAt >= 0f || (FirstLocalGroundAt >= 0f && _freshTraversal && Tileset && LoadProgress >= 95f)))
            {
                _nextSnapshotHandoff = now + 0.5f;
                if (GroundAt(0f, 0f, out _, out _, RefinedTileSpan, mainOnly: true))
                    HandoffSnapshot("overview_main_ready");
            }
            if (_snapshot && !_snapshotReadyLogged && _snapshotProgress >= 99.99f)
            {
                _snapshotReadyLogged = true;
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "ViewerDiagnostics snapshot_ready seconds={0:0.000}", Time.unscaledTime - _snapshotStartedAt));
                PauseMain(false);
            }
            if (FlightCamera.ViewerDiagnostics && ResearchTileCacheHost.Enabled && (!_cacheLoggedFull && LoadDoneAt >= 0f || Time.unscaledTime >= _nextCacheSummary))
            {
                _nextCacheSummary = Time.unscaledTime + 60f;
                if (LoadDoneAt >= 0f) _cacheLoggedFull = true;
                var cache = ResearchTileCacheHost.Cache;
                if (cache != null) Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "ViewerDiagnostics research_cache hits={0} misses={1} bytes_served={2} disk_mb={3:0.0} unmapped={4} stale_name_errors={5} index_evictions={6} index_entries={7} index_queue_entries={8}", cache.Hits, cache.Misses, cache.BytesServed, cache.DiskBytes / 1048576.0, cache.Unmapped, cache.StaleNameErrors, cache.IndexEvictions, cache.IndexEntries, cache.IndexQueueEntries));
            }
            if (Tileset && Time.frameCount > _loadStartFrame + 1 && FirstLocalGroundAt < 0f && Time.unscaledTime >= _nextGroundSample)
            {
                _nextGroundSample = Time.unscaledTime + 0.5f;
                if (GroundAt(0f, 0f, out float groundY))
                {
                    _originGroundY = groundY;
                    FirstLocalGroundAt = Time.unscaledTime;
                    if (!_releasing) UpdateGroundCamera(focus);
                }
            }
        }
        private float _nextGroundSample, _nextCacheSummary;
        private bool _cacheLoggedFull;
        private bool _snapshotReadyLogged;

        internal void BeforePlaceChange(double lat, double lon)
        {
            if (ViewerBoot.IsQuitting) return;
            Link.Instance?.ClearTrail();
            CancelAutoRecovery();
            _autoRecoverTimes.Clear();
            _loadBarDone = false;
            UiLoadProgress = 0f;
            if (WorldStream.Instance) WorldStream.Instance.ResetObjectFrame();
            if (!IsMoon && !_snapshotSaved && ViewerKey.Config.placeSnapshots && ResearchTileCacheHost.Enabled && _mainTileObjects.Count >= 10) SaveSnapshot("leave");

            _snapshotSaved = false;
            DestroySnapshot();
        }

        /// <summary>A place change's release is running and will start the load itself (Home closing must not start a second).</summary>
        internal bool PlaceLoadPending { get; private set; }

        internal void AfterPlaceChange(double lat, double lon)
        {
            if (ViewerBoot.IsQuitting) return;
            _loadBarDone = false;
            UiLoadProgress = 0f;
            Problem = "";
            if (!IsMoon) ResearchTileCacheHost.SetFocus(lat, lon, 0.0);
            if (!Tileset)
            {
                ResearchTileCacheHost.Start(); Create(false); MarkLoadStarted(); ShowSnapshot(lat, lon);
                PlaceLoadPending = false; return;
            }
            if (_releaseRoutine != null) StopCoroutine(_releaseRoutine);
            _releasing = false;
            PlaceLoadPending = Tileset;
            if (Tileset) _releaseRoutine = StartCoroutine(ReleasePlace(lat, lon, true));
        }

        internal void ReleaseForHome()
        {
            if (ViewerBoot.IsQuitting) return;
            Link.Instance?.ClearTrail();
            CancelAutoRecovery();
            if (WorldStream.Instance) WorldStream.Instance.ResetObjectFrame();
            // Home opens on the first frame too: nothing has loaded then, so skip a pointless root request.
            if (Tileset && !_releasing && _tilesCreated > 0)
            {
                if (!IsMoon && !_snapshotSaved && ViewerKey.Config.placeSnapshots && ResearchTileCacheHost.Enabled && _mainTileObjects.Count >= 10) SaveSnapshot("leave");
                _releaseRoutine = StartCoroutine(ReleasePlace(0, 0, false));
            }
        }

        /// <summary>
        /// Home hides the tilesets: an inactive Cesium3DTileset neither renders nor requests tiles (its native tileset is
        /// rebuilt on enable). suspendUpdate is left to the pause and load-failure logic, so returning restores their state.
        /// </summary>
        internal void SetHomeVisible(bool visible)
        {
            if (ViewerBoot.IsQuitting) return;
            if (!visible && WorldStream.Instance) WorldStream.Instance.ResetObjectFrame();
            if (!visible) DestroyRearCamera();
            else if (Tileset && !_rearCamera) CreateRearCamera();
            if (Tileset) Tileset.gameObject.SetActive(visible);
            if (_snapshot) _snapshot.gameObject.SetActive(visible);   // a snapshot made by a place change while Home was open shows too
        }

        private IEnumerator ReleasePlace(double lat, double lon, bool placeChange)
        {
            _releasing = true;
            _placeChangeBefore = Profiler.GetTotalAllocatedMemoryLong();
            _placeChangeMonoBefore = Profiler.GetMonoUsedSizeLong();
            _placeChangeReservedBefore = Profiler.GetTotalReservedMemoryLong();
            _mainTileObjects.RemoveWhere(tile => !tile);
            _placeChangeTileCount = _mainTileObjects.Count;
            if (_snapshot) DestroySnapshot();
            _mainPaused = Tileset.suspendUpdate = true;
            _tileUrls.Clear();
            ClearTrackedTiles(true);
            if (placeChange && Tileset.gameObject.activeSelf) CreateRearCamera();
            else DestroyRearCamera();
            Tileset.RecreateTileset();
            yield return new WaitForEndOfFrame();
            yield return Resources.UnloadUnusedAssets();
            System.GC.Collect();
            if (placeChange) { PlaceLoadPending = false; MarkLoadStarted(); }
            if (placeChange && FlightCamera.ViewerDiagnostics)
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "ViewerDiagnostics memory place_change before_mb={0:0.0} after_release_mb={1:0.0} mono_before_mb={2:0.0} mono_after_release_mb={3:0.0} reserved_before_mb={4:0.0} reserved_after_release_mb={5:0.0} tiles_before={6} tiles_after={7}",
                    _placeChangeBefore / 1048576.0, Profiler.GetTotalAllocatedMemoryLong() / 1048576.0,
                    _placeChangeMonoBefore / 1048576.0, Profiler.GetMonoUsedSizeLong() / 1048576.0,
                    _placeChangeReservedBefore / 1048576.0, Profiler.GetTotalReservedMemoryLong() / 1048576.0, _placeChangeTileCount, CountMainTiles()));
            if (!placeChange && FlightCamera.ViewerDiagnostics)
                Debug.Log(string.Format(CultureInfo.InvariantCulture,
                    "ViewerDiagnostics memory home_release before_mb={0:0.0} after_release_mb={1:0.0} mono_before_mb={2:0.0} mono_after_release_mb={3:0.0} reserved_before_mb={4:0.0} reserved_after_release_mb={5:0.0} tiles_before={6} tiles_after={7}",
                    _placeChangeBefore / 1048576.0, Profiler.GetTotalAllocatedMemoryLong() / 1048576.0, _placeChangeMonoBefore / 1048576.0, Profiler.GetMonoUsedSizeLong() / 1048576.0, _placeChangeReservedBefore / 1048576.0, Profiler.GetTotalReservedMemoryLong() / 1048576.0, _placeChangeTileCount, CountMainTiles()));
            _mainPaused = Tileset.suspendUpdate = false;
            if (placeChange) ShowSnapshot(lat, lon);
            _releasing = false;
            _releaseRoutine = null;
        }

        private static void LogMemory(string milestone)
        {
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "ViewerDiagnostics {0} memory_mb={1:0.0} mono_mb={2:0.0} reserved_mb={3:0.0}", milestone,
                Profiler.GetTotalAllocatedMemoryLong() / 1048576.0, Profiler.GetMonoUsedSizeLong() / 1048576.0,
                Profiler.GetTotalReservedMemoryLong() / 1048576.0));
        }

        private void ShowSnapshot(double lat, double lon)
        {
            if (IsMoon || !ViewerKey.Config.placeSnapshots || !ResearchTileCacheHost.Enabled || !Georeference) return;
            var cache = ResearchTileCacheHost.Cache;
            string url = cache.FindSnapshot(lat, lon, ViewerKey.Config.maximumScreenSpaceError);
            if (url == null) return;
            DestroySnapshot();
            var go = new GameObject("GoogleSnapshot"); go.transform.SetParent(Georeference.transform, false); go.SetActive(false);
            _snapshot = go.AddComponent<Cesium3DTileset>(); _snapshot.tilesetSource = CesiumDataSource.FromUrl; _snapshot.url = url;
            _snapshot.createPhysicsMeshes = false; _snapshot.showCreditsOnScreen = false;
            ApplyTerrainRendering(_snapshot);
            _snapshot.maximumSimultaneousTileLoads = TileLoadCap;
            // The snapshot traverses a fixed manifest. Its SSE and base-detail cache key are independent of the viewport.
            _snapshot.maximumScreenSpaceError = 256; _snapshot.preloadAncestors = false; _snapshot.preloadSiblings = false; _snapshot.enableFrustumCulling = false;
            Adopt(_snapshot);
            _snapshotProgress = 0f;
            _nextSnapshotProgress = _nextSnapshotHandoff = Time.unscaledTime;
            go.SetActive(true); _snapshotStartedAt = Time.unscaledTime; _snapshotHandedOff = _snapshotReadyLogged = false;
            // Give the snapshot a short head start on the shared load budget.
            if (!HomeMenu.Open) PauseMain(true);
        }

        private const float SnapshotPriorSeconds = 10f;

        private float SteadyTileRadius
        {
            get
            {
                var environment = EnvironmentController.Instance;
                float fogEnd = environment ? environment.FogEndDistance : RenderSettings.fogEndDistance;
                return IsMoon ? float.PositiveInfinity
                    : RenderSettings.fog ? Mathf.Clamp(fogEnd + 700f, 2400f, 3500f) : 3500f;
            }
        }

        private void ResetDistanceLoading(Vector3 focus)
        {
            _loadingFocus = focus;
            if (!_distanceExcluder) return;
            _distanceExcluder.SteadyRadius = SteadyTileRadius;
            _distanceExcluder.ResetForPlaceLoad(focus.x, focus.z, focus.y);
        }

        /// <summary>Only undoes its own pause, so a load-failure suspension is never lifted here.</summary>
        private void PauseMain(bool pause)
        {
            if (!Tileset || _mainPaused == pause) return;
            _mainPaused = pause;
            Tileset.suspendUpdate = pause;
            if (!pause && _distanceExcluder && _distanceExcluder.Active) ResetDistanceLoading(_loadingFocus);
        }

        private int CountMainTiles()
        {
            int count = 0;
            _mainTileObjects.RemoveWhere(tile => !tile);
            count = _mainTileObjects.Count;
            return count;
        }

        private void SaveSnapshot(string trigger)
        {
            if (ViewerBoot.IsQuitting) return;
            _snapshotSaved = true;
            var cache = ResearchTileCacheHost.Cache; if (cache == null) return;
            PruneTileUrls();
            var tiles = new List<ResearchTileCache.SnapshotTile>(); int missing = 0;
            // Tile objects are the tileset's direct children (renderers sit on their primitive children); Cesium
            // deactivates the ones it is not rendering.
            foreach (Transform t in Tileset.transform)
            {
                var renderer = t.GetComponentInChildren<Renderer>();
                if (!t.gameObject.activeInHierarchy || !renderer || renderer.bounds.SqrDistance(Georeference.transform.position) > 100000f * 100000f) continue;
                string url;
                if (!_tileUrls.TryGetValue(t.gameObject.GetInstanceID(), out url) || !cache.TryGetSnapshotTile(url, out var tile)) { missing++; continue; }
                tiles.Add(tile);
            }
            if (tiles.Count == 0 || trigger == "leave" && tiles.Count < 10) return;   // a few stray tiles are not a place
            var geo = Georeference;
            // Keep the larger capture: snapshot children all refine ADD at zero error, so a union of two different tile
            // cuts would draw overlapping detail levels; a smaller capture (e.g. a revisit) never replaces a fuller one.
            if (cache.TryGetPlaceStats(geo.latitude, geo.longitude, ViewerKey.Config.maximumScreenSpaceError, out _, out int kept, out _) && kept > tiles.Count)
            {
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "ViewerDiagnostics snapshot_kept tiles={0} captured={1}", kept, tiles.Count));
                return;
            }
            string place;
            try { place = cache.SaveSnapshot(geo.latitude, geo.longitude, ViewerKey.Config.maximumScreenSpaceError, tiles.ToArray()); }
            catch (System.Exception e) { Debug.LogWarning("WorldTiles: place snapshot not saved: " + ViewerKey.Mask(e.Message)); return; }
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "ViewerDiagnostics snapshot_saved place={0} tiles={1} missing={2} trigger={3}", place.Substring(0, 8), tiles.Count, missing, trigger));
        }

        /// <summary>Drops URLs of tile objects Cesium has destroyed, so the map stays the size of the live tile set.</summary>
        private void PruneTileUrls()
        {
            var live = new Dictionary<int, string>();
            foreach (Transform t in Tileset.transform)
                if (_tileUrls.TryGetValue(t.gameObject.GetInstanceID(), out string url)) live[t.gameObject.GetInstanceID()] = url;
            _tileUrls.Clear();
            foreach (var kv in live) _tileUrls[kv.Key] = kv.Value;
        }

        private void HandoffSnapshot(string reason)
        {
            _snapshotHandedOff = true;
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "ViewerDiagnostics snapshot_handoff seconds={0:0.000} reason={1}", Time.unscaledTime - _snapshotStartedAt, reason));
            if (WorldStream.Instance) WorldStream.Instance.ResetObjectFrame();
            DestroySnapshot();
        }

        private void DestroySnapshot()
        {
            ClearTrackedTiles(false);
            if (_snapshot)
            {
                _snapshot.gameObject.SetActive(false);
                Destroy(_snapshot.gameObject);
            }
            _snapshot = null; _snapshotHandedOff = false; _snapshotReadyLogged = false;
            PauseMain(false);
        }

        private void LogLoadProfile(bool final)
        {
            _nextProfile = Time.unscaledTime + 1f;
            float elapsed = Time.unscaledTime - LoadStartedAt;
            float progress = LoadDoneAt >= 0f ? 100f : LoadProgress;
            var cache = ResearchTileCacheHost.Cache;
            string cacheDelta = "";
            if (cache != null)
            {
                long hits = cache.Hits, misses = cache.Misses;
                cacheDelta = string.Format(CultureInfo.InvariantCulture, " cache_hits={0} cache_misses={1}", hits - _cacheHitsAtProfile, misses - _cacheMissesAtProfile);
                _cacheHitsAtProfile = hits; _cacheMissesAtProfile = misses;
            }
            float streamMs = 0, streamKb = 0; int streamMeshes = 0, streamRequests = 0;
            if (WorldStream.Instance) WorldStream.Instance.ConsumeProfile(out streamMs, out streamMeshes, out streamKb, out streamRequests);
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "ViewerDiagnostics load_profile elapsed={0:0.000} view_load={1:0.##}% frames={2} frame_ms_avg={3:0.0} frame_ms_max={4:0.0} tiles_created={5} tiles_total={6} colliders_total={7} frame_time_ms_total={8:0.0} worldstream_elapsed_ms={9:0.0} worldstream_meshes={10} worldstream_payload_kb={11:0.0} worldstream_requests={12}{13}{14}",
                elapsed, progress, _profileFrames, _profileFrames > 0 ? _profileFrameMs / _profileFrames : 0f, _profileFrameMaxMs,
                _tilesCreatedInterval, _mainTileObjects.Count, TrackedColliderCount, _profileFrameMs, streamMs, streamMeshes, streamKb, streamRequests, cacheDelta,
                final ? string.Format(CultureInfo.InvariantCulture, " created_wall_s={0:0.000} idle_wall_s={1:0.000}", _createdFrameSeconds, _idleFrameSeconds) : ""));
            _tilesCreatedInterval = _profileFrames = 0;
            _profileFrameMs = _profileFrameMaxMs = 0f;
        }

        private static void LogMilestone(string name, float seconds, bool includePerformance)
        {
            string performance = includePerformance ? " " + StatsOverlay.PerformanceLogFields : "";
            Debug.Log(string.Format(CultureInfo.InvariantCulture, "ViewerDiagnostics {0} seconds={1:0.000}{2}", name, seconds, performance));
        }
    }
}
