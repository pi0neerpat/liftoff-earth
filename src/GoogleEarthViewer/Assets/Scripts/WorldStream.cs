using System.Collections.Generic;
using System.IO;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;

namespace LiftoffPassthru
{
    /// <summary>
    /// Plan U6: sends the Google tile meshes around the drone to Liftoff as static mesh objects (CONTRACT Objects and
    /// MeshBlob, KTD2) and tells it whether ground exists under the drone (CONTRACT Ground, KTD3).
    /// Meshes stay in memory only.
    /// </summary>
    internal sealed class WorldStream : MonoBehaviour
    {
        internal static WorldStream Instance;
        /// <summary>Tile primitives within this distance of the drone are sent (their bounds, not their pivots).</summary>
        public const float ObjectRadius = 120f;
        private const float ObjectRate = 10f;
        private const float GroundRate = 5f;

        private readonly MemoryStream _ms = new MemoryStream(1 << 16);
        private readonly Stopwatch _frameWatch = new Stopwatch();
        private readonly ArenaCollisionProvider _arena = new ArenaCollisionProvider();
        private readonly List<ArenaCollisionProvider.Chunk> _chunks = new List<ArenaCollisionProvider.Chunk>();
        private readonly List<ArenaCollisionProvider.TreeEntry> _trees = new List<ArenaCollisionProvider.TreeEntry>();
        private bool _arenaActive;
        private System.Func<uint> _nextKey;

        private struct ObjectEntry
        {
            internal int Id;
            internal byte Shape, Category;
            internal Vector3 Position, Scale, Center, Size;
            internal Quaternion Rotation;
            internal uint MeshKey;
            internal ObjectEntry(WorldTiles.TrackedTile tile, uint key)
            {
                Id = tile.MeshFilter.GetInstanceID(); Shape = Wire.ShapeMesh; Category = Wire.CatStone;
                Position = tile.Transform.position; Rotation = tile.Transform.rotation; Scale = tile.Transform.lossyScale;
                Center = Size = Vector3.zero; MeshKey = key;
            }
        }
        private readonly List<ObjectEntry> _objectList = new List<ObjectEntry>(4096);
        private const int BoundaryWallIdBase = int.MinValue + 1;
        private readonly List<(int Id, Vector3 Position, Vector3 Size)> _boundaryList = new List<(int, Vector3, Vector3)>(4);
        private readonly List<WorldTiles.TrackedTile> _objectCandidates = new List<WorldTiles.TrackedTile>();
        private int _objectScan;
        private bool _objectBuilding;
        private WorldTiles.TrackedTile _priorityGround;
        private int _priorityGroundIndex;
        // shortcut: 64 ray hits, increase if dense vertical tile stacks clip ground queries.
        // Cesium pools the Mesh objects. A key belongs to one tracked primitive for its lifetime.
        private readonly Dictionary<WorldTiles.TrackedTile, uint> _keyByTile = new Dictionary<WorldTiles.TrackedTile, uint>();
        private readonly Dictionary<uint, WorldTiles.TrackedTile> _tileByKey = new Dictionary<uint, WorldTiles.TrackedTile>();
        private readonly Dictionary<uint, byte[]> _payloadByKey = new Dictionary<uint, byte[]>();
        private const int MaxPayloadCacheBytes = 32 * 1024 * 1024;
        private readonly Queue<uint> _payloadOrder = new Queue<uint>();
        private int _payloadBytes;
        private readonly HashSet<uint> _meshSent = new HashSet<uint>();
        private readonly Queue<uint> _meshQueue = new Queue<uint>();
        private readonly HashSet<uint> _queued = new HashSet<uint>();
        /// <summary>When Liftoff last asked for each mesh key; only keys under or around the drone gate the ground signal.</summary>
        private readonly Dictionary<uint, float> _requestedAt = new Dictionary<uint, float>();
        private readonly HashSet<uint> _relevant = new HashSet<uint>();
        /// <summary>Mesh keys in the last Objects frame: the only meshes Liftoff knows it needs.</summary>
        private HashSet<uint> _listed = new HashSet<uint>();
        private HashSet<int> _listedPrimitives = new HashSet<int>();
        private HashSet<uint> _nextListed = new HashSet<uint>();
        private HashSet<int> _nextListedPrimitives = new HashSet<int>();
        /// <summary>Radius around the drone, and around the ground point below it, whose meshes must be in Liftoff.</summary>
        private const float GroundRadius = 15f;
        /// <summary>A request for a nearby mesh this recent means Liftoff may still lack it.</summary>
        private const float RequestQuiet = 1f;
        private static readonly uint Salt = (uint)System.DateTime.Now.Ticks;
        private uint _nextMeshKey = Salt == 0 ? 1u : Salt;

        private uint _frame;
        private bool _objectFrameReady;
        private int _objectPart, _objectParts;
        private bool _serializing;
        private uint _serializingKey;
        private Mesh _serializingMesh;
        private Vector3[] _serializingVerts;
        private int[] _serializingTris;
        private int _serializingIndex;
        private MemoryStream _serializingBody;
        private BinaryWriter _serializingWriter;
        private byte[] _sendingPayload;
        private uint _sendingKey;
        private int _sendingOffset;
        private float _nextObjects, _nextGround;
        private Vector3 _center, _objectFrameCenter;
        private bool _resetPending;
        private int _resetFocusFrame = -1;
        internal bool ResetFocus => _resetPending || _resetFocusFrame == Time.frameCount;
        internal int ObjectsSent, MeshesSent;
        internal int StreamedObjectCount => _listedPrimitives.Count;
        internal int PendingMeshCount => _meshQueue.Count + (_serializing ? 1 : 0) + (_sendingPayload != null ? 1 : 0);
        internal float LastWindowMs { get; private set; }
        private float _windowMs, _nextWindow;
        internal bool GroundReady { get; private set; }
        internal bool MainGroundReady { get; private set; }
        internal bool BelowTerrain { get; private set; }
        /// <summary>Self-test control: send empty Objects frames, so Liftoff drops every tile collider.</summary>
        internal static bool Withhold;
        /// <summary>Why ground is not ready (or "ready"), for the on-screen display.</summary>
        internal string GroundWhy { get; private set; } = "";

        private void Start()
        {
            Instance = this;
            _nextKey = NextMeshKey;
            var link = Link.Instance;
            link.MeshRequested += key =>
            {
                var callbackWatch = Stopwatch.StartNew();
                // A tile can leave the active render set before a retry arrives.
                if (_arena.HasSyntheticKey(key) || MeshFor(key)) { _requestedAt[key] = Time.unscaledTime; Enqueue(key); _frameRequests++; }
                _callbackMs += (float)callbackWatch.Elapsed.TotalMilliseconds;
            };
            link.LinkSent += _ => ClearCachedTiles();
            link.Unlinked += ClearCachedTiles;
        }

        internal void ClearCachedTiles()
        {
            _resetPending = false;
            _resetFocusFrame = -1;
            _arena.Reset(); _arenaActive = false;
            _keyByTile.Clear();
            _tileByKey.Clear(); _payloadByKey.Clear(); _payloadOrder.Clear(); _payloadBytes = 0; _meshSent.Clear(); _meshQueue.Clear(); _queued.Clear(); _requestedAt.Clear(); _listed.Clear(); _listedPrimitives.Clear();
            ResetObjectFrame();
            ObjectsSent = 0; MeshesSent = 0; GroundReady = false; GroundWhy = "";
            MainGroundReady = false; _profileMs = _profileKb = _callbackMs = 0; _profileMeshes = _profileRequests = _frameRequests = 0;
        }

        internal void ResetObjectFrame()
        {
            _objectCandidates.Clear(); _objectScan = 0; _objectBuilding = _objectFrameReady = false; _objectList.Clear(); _objectPart = _objectParts = 0;
            _boundaryList.Clear();
            _nextListed.Clear(); _nextListedPrimitives.Clear(); _priorityGround = null; _priorityGroundIndex = -1; _nextObjects = _nextGround = Time.unscaledTime;
            _listed.Clear(); _listedPrimitives.Clear(); GroundReady = MainGroundReady = BelowTerrain = false;
            _serializing = false; _serializingMesh = null; _serializingVerts = null; _serializingTris = null; _serializingBody = null; _serializingWriter = null;
            _sendingPayload = null; _sendingOffset = 0;
            ResetProfile();
        }

        internal void NotifyReset(Vector3 padV)
        {
            _resetPending = true;
            Recenter(padV);
        }

        internal void Recenter(Vector3 target)
        {
            // Discard in-flight entrance meshes and readiness before building the exit snapshot.
            ResetObjectFrame();
            _center = target;
            WorldTiles.Instance?.SnapGroundCameraTo(target);
        }

        private void Update()
        {
            _frameWatch.Restart();
            if (HomeMenu.Open) { GroundReady = MainGroundReady = false; BelowTerrain = false; ResetProfile(); return; }
            var link = Link.Instance;
            if (!link || !link.LinkRequested) { GroundReady = MainGroundReady = BelowTerrain = false; ResetProfile(); return; }
            if (!link.Spawned) BelowTerrain = false;

            bool active = ArenaCollisionProvider.ShouldUseArenaCollisions(out var region, out var mode, out var snapshot);
            if (active ? _arena.SyncState(region, mode, snapshot) : _arenaActive)
            {
                if (!active) _arena.Reset();
                _arenaActive = active;
                ResetObjectFrame();
                _meshQueue.Clear(); _queued.Clear(); _requestedAt.Clear(); _meshSent.Clear();
            }

            // Hold pad focus through the first stream tick regardless of component update order.
            if (_resetPending)
            {
                _resetPending = false;
                _resetFocusFrame = Time.frameCount;
            }
            if (link.PortalTeleportPending)
                _center = link.PortalTeleportTarget;
            else if (!ResetFocus)
            {
                _center = link.PadV;
                if (link.Spawned && link.Latest != null && link.SamplePose(out var pos, out _)) _center = pos + Vector3.ClampMagnitude(link.Latest.Vel * 0.4f, 20f);
            }

            if (Time.unscaledTime >= _nextGround)
            {
                var wt = WorldTiles.Instance;
                bool snapshotHolding = wt && wt.SnapshotHoldingGround;
                GroundReady = ComputeGroundReady(link);
                if (snapshotHolding)
                {
                    string gateWhy = GroundWhy;
                    bool wasMainReady = MainGroundReady;
                    MainGroundReady = ComputeGroundReady(link, true);
                    if (MainGroundReady && !wasMainReady)
                    {
                        // Replace an unfinished Objects frame that may still contain snapshot tiles.
                        _objectBuilding = _objectFrameReady = false;
                        _nextObjects = 0f;
                    }
                    GroundWhy = gateWhy;
                }
                else MainGroundReady = GroundReady;
                _nextGround = Time.unscaledTime + 1f / GroundRate;
                if (link.GroundGate) link.SendGround(GroundReady);
            }
            if (!_objectBuilding && !_objectFrameReady && Time.unscaledTime >= _nextObjects)
            {
                _nextObjects = Time.unscaledTime + 1f / ObjectRate;
                PrepareObjects(link);
            }
            if (_objectBuilding) ProcessObjectBatch();
            if (_objectFrameReady) SendObjectPart(link);
            SendMeshes(link, _frameWatch);

            LastFrameMs = (float)_frameWatch.Elapsed.TotalMilliseconds;
            LastFrameMeshes = _frameMeshes; LastFrameKb = _frameKb;
            LastFrameMs += _callbackMs;
            _windowMs += LastFrameMs;
            if (Time.unscaledTime >= _nextWindow)
            {
                LastWindowMs = _windowMs;
                _windowMs = 0f;
                _nextWindow = Time.unscaledTime + 1f;
            }
            _profileMs += LastFrameMs; _profileMeshes += _frameMeshes; _profileKb += _frameKb; _profileRequests += _frameRequests;
            _callbackMs = 0; _frameRequests = 0;
        }
        internal float LastFrameMs { get; private set; }
        internal int LastFrameMeshes { get; private set; }
        internal float LastFrameKb { get; private set; }
        private int _frameMeshes;
        private float _frameKb;
        private float _profileMs, _profileKb;
        private int _profileMeshes;
        private float _callbackMs;
        private int _frameRequests, _profileRequests;
        internal void ConsumeProfile(out float ms, out int meshes, out float kb, out int requests)
        { ms = _profileMs; meshes = _profileMeshes; kb = _profileKb; requests = _profileRequests; _profileMs = _profileKb = _callbackMs = 0; _profileMeshes = _profileRequests = 0; }
        internal void ResetProfile()
        { LastWindowMs = _windowMs = LastFrameMs = LastFrameKb = _profileMs = _profileKb = _callbackMs = 0; LastFrameMeshes = _profileMeshes = _profileRequests = _frameRequests = 0; }

        // ---------- ground signal ----------

        /// <summary>
        /// Ground is ready when an active tile mesh lies below the drone (or the pad before it flies), and every
        /// tile mesh around the drone and around that ground point has been sent and not asked for again in the last
        /// second. Requests for meshes elsewhere in the 120 m object sphere do not hold the drone.
        /// "Sent" is the strongest proof available: the protocol has no receive or cook acknowledgement, so a mesh lost
        /// on the way only shows up when Liftoff asks for it again (every 0.5 s while it lacks it).
        /// </summary>
        private bool ComputeGroundReady(Link link, bool mainOnly = false)
        {
            bool spawned = !ResetFocus && link.Spawned;
            var p = spawned && link.Latest != null && link.SamplePose(out var pos, out _) ? pos : link.PadV;
            if (link.PortalTeleportPending) p = link.PortalTeleportTarget;
            if (_arenaActive)
            {
                var q = _arena.WorldToRegion.MultiplyPoint3x4(p);
                if (_arena.Snapshot.ContainsRegionXZ(q.x, q.z))
                    return ArenaGroundReady(link, p, q, spawned, mainOnly);
            }
            // From just above the drone, so a roof or bridge overhead is not taken for the ground under it. If nothing
            // is below (the drone has sunk under a newly loaded, higher LOD), fall back to looking from high above.
            var belowHit = NearestTile(p + Vector3.up * 2f, Vector3.down, 15000f, mainOnly);
            WorldTiles.TileRayHit aboveHit = default;
            if (!belowHit.Hit)
            {
                aboveHit = NearestTile(p + Vector3.up * 300f, Vector3.down, 300f, mainOnly);
                if (!aboveHit.Hit && !mainOnly)
                    aboveHit = NearestTile(new Vector3(p.x, 15000f, p.z), Vector3.down, 30000f, false);
            }
            if (!mainOnly) BelowTerrain = spawned && !belowHit.Hit && aboveHit.Hit && aboveHit.Point.y > p.y + 2f;
            var hit = belowHit.Hit ? belowHit : aboveHit;
            if (!hit.Hit)
            { GroundWhy = spawned ? "no tile mesh below the drone yet" : "no tile mesh below the pad yet"; return false; }
            float groundY = hit.Point.y;
            if (!mainOnly && spawned && !link.PortalTeleportPending && !float.IsNaN(groundY) && !float.IsInfinity(groundY))
                link.SendFloorY(groundY);

            // Snapshot destruction has a stricter gate than ordinary high-drone launch checks.
            var groundTile = hit.Tile;
            _keyByTile.TryGetValue(groundTile, out uint groundKey);
            if (_arenaActive) groundKey = _arena.ListedKey(groundKey);
            if (mainOnly && (!_listedPrimitives.Contains(groundTile.MeshFilter.GetInstanceID()) || !_listed.Contains(groundKey)))
            { GroundWhy = "ground collider is not listed to Liftoff yet"; return false; }

            // During launch, an in-range ground mesh must appear in a complete Objects frame.
            if (!spawned && groundTile.Renderer.bounds.SqrDistance(_center) <= ObjectRadius * ObjectRadius &&
                !_listedPrimitives.Contains(groundTile.MeshFilter.GetInstanceID()))
            { GroundWhy = "ground collider is not listed to Liftoff yet"; return false; }

            _relevant.Clear();
            AddTile(groundTile, mainOnly);
            AddTilesNear(p, mainOnly);
            if ((hit.Point - p).sqrMagnitude > GroundRadius * GroundRadius * 0.25f) AddTilesNear(hit.Point, mainOnly);

            if (mainOnly) _relevant.Add(groundKey);
            if (mainOnly && (_relevant.Count == 0 || !GroundMeshQuiet(groundKey, Time.unscaledTime)))
            { GroundWhy = "main ground mesh is not sent or is awaiting a retry"; return false; }

            int unsent = 0, asked = 0;
            float now = Time.unscaledTime;
            foreach (uint key in _relevant)
            {
                if (!_meshSent.Contains(key) || _queued.Contains(key)) unsent++;
                else if (_requestedAt.TryGetValue(key, out float t) && now - t <= RequestQuiet) asked++;
            }
            string where = spawned ? "the drone" : "the pad";
            if (unsent > 0) { GroundWhy = $"sending meshes under {where} ({unsent} of {_relevant.Count} left)"; return false; }
            if (asked > 0) { GroundWhy = $"Liftoff asked again for {asked} mesh(es) under {where} (resending)"; return false; }
            GroundWhy = $"ready ({_relevant.Count} tile meshes under {where}, {MeshesSent} sent)";
            return true;
        }

        private bool ArenaGroundReady(Link link, Vector3 p, Vector3 q, bool spawned, bool mainOnly)
        {
            var snapshot = _arena.Snapshot;
            float regionY = snapshot.SampleDem(q.x, q.z);
            float roofY;
            bool hit = _arena.Mode == GreeneryMode.ArenaModular
                ? snapshot.TrySampleBuildingRoofY(q.x, q.z, q.y + 2f, out roofY)
                : _arena.TrySampleHybridRoofY(q.x, q.z, q.y + 2f, out roofY);
            if (hit && roofY > regionY) regionY = roofY;
            float groundY = _arena.Fitted.MultiplyPoint3x4(new Vector3(q.x, regionY, q.z)).y;
            if (!mainOnly) BelowTerrain = spawned && groundY > p.y + 2f;
            if (float.IsNaN(groundY) || float.IsInfinity(groundY))
            { GroundWhy = "invalid arena floor height"; return false; }
            if (!mainOnly && spawned && !link.PortalTeleportPending) link.SendFloorY(groundY);

            // The drone and the floor below share the same XZ chunk neighborhood.
            _arena.CollectGroundChunks(q, GroundRadius, _chunks, _nextKey);
            if (_chunks.Count == 0) { GroundWhy = "no arena ground chunks nearby"; return false; }
            foreach (var chunk in _chunks)
            {
                if (!_listed.Contains(chunk.Key)) { GroundWhy = "arena ground is not listed yet"; return false; }
                if (!GroundMeshQuiet(chunk.Key, Time.unscaledTime))
                { GroundWhy = "sending arena ground or awaiting a retry"; return false; }
            }
            GroundWhy = $"ready ({_chunks.Count} arena ground chunks)";
            return true;
        }

        private bool GroundMeshQuiet(uint key, float now) => _listed.Contains(key) && _meshSent.Contains(key) && !_queued.Contains(key)
            && (!_requestedAt.TryGetValue(key, out float requested) || now - requested > RequestQuiet);

        private void AddTilesNear(Vector3 at, bool mainOnly)
        {
            var wt = WorldTiles.Instance;
            if (!wt || wt.Releasing) return;
            var tiles = wt.TrackedTiles;
            for (int i = 0; i < tiles.Count; i++)
            {
                var tile = tiles[i];
                if (tile.Active && tile.Renderer.bounds.SqrDistance(at) <= GroundRadius * GroundRadius)
                    AddTile(tile, mainOnly);
            }
        }

        /// <summary>A tile outside the last Objects frame cannot gate launch, including ground far below a high drone.</summary>
        private void AddTile(WorldTiles.TrackedTile tile, bool mainOnly)
        {
            if (mainOnly && !tile.IsMain) return;
            var mesh = tile.MeshFilter.sharedMesh;
            if (!mesh || !mesh.isReadable || !_keyByTile.TryGetValue(tile, out uint key)) return;
            if (_arenaActive) key = _arena.ListedKey(key);
            if (mainOnly ? !_listedPrimitives.Contains(tile.MeshFilter.GetInstanceID()) : !_listed.Contains(key)) return;
            _relevant.Add(key);
        }

        // ---------- objects ----------

        private uint KeyFor(WorldTiles.TrackedTile tile)
        {
            if (_keyByTile.TryGetValue(tile, out uint key)) return key;
            key = NextMeshKey();
            _keyByTile.Add(tile, key);
            _tileByKey.Add(key, tile);
            return key;
        }

        private uint NextMeshKey()
        {
            if (_nextMeshKey == 0) _nextMeshKey = 1;
            return unchecked(_nextMeshKey++);
        }

        private Mesh MeshFor(uint key)
        {
            if (_arena.HasSyntheticKey(key)) return null;
            if (!_tileByKey.TryGetValue(key, out var tile) || !tile.Active) return null;
            var mesh = tile.MeshFilter.sharedMesh;
            return mesh && mesh.isReadable ? mesh : null;
        }

        private static float Snap(float value) => Mathf.Round(value / MapBoundary.WallQuantize) * MapBoundary.WallQuantize;

        private void PrepareObjects(Link link)
        {
            _objectFrameCenter = _center;
            _boundaryList.Clear();
            if (!Withhold && MapBoundary.IsActive)
            {
                // Extrapolating past the boundary can drop the wall just before impact.
                var pos = link.Spawned && link.Latest != null ? link.Latest.Pos : link.PadV;
                for (int index = 0; index < MapBoundary.Normals.Length; index++)
                {
                    var normal = MapBoundary.Normals[index];
                    float distance = MapBoundary.HalfExtent - Vector3.Dot(pos, normal);
                    if (distance < 0f || distance > ObjectRadius) continue;

                    var tangent = Vector3.Cross(Vector3.up, normal);
                    var center = normal * (MapBoundary.HalfExtent + MapBoundary.WallThickness * 0.5f)
                               + Vector3.up * Snap(pos.y) + tangent * Snap(Vector3.Dot(pos, tangent));
                    var size = normal.x != 0f
                        ? new Vector3(MapBoundary.WallThickness, MapBoundary.WallHeight, MapBoundary.WallSpan)
                        : new Vector3(MapBoundary.WallSpan, MapBoundary.WallHeight, MapBoundary.WallThickness);
                    _boundaryList.Add((BoundaryWallIdBase + index, center, size));
                }
            }
            _objectCandidates.Clear();
            var wt = WorldTiles.Instance;
            if (!Withhold && wt && !wt.Releasing)
            {
                var tiles = wt.TrackedTiles;
                for (int i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    if (tile.Active && (!MainGroundReady || tile.IsMain) && tile.IsTriangleMesh &&
                        tile.Renderer.bounds.SqrDistance(_center) <= ObjectRadius * ObjectRadius)
                        _objectCandidates.Add(tile);
                }
            }
            // Ground beyond the object sphere cannot be in this frame.
            var focus = _arenaActive ? _arena.WorldToRegion.MultiplyPoint3x4(_center) : default;
            bool arenaGround = _arenaActive && _arena.Snapshot.ContainsRegionXZ(focus.x, focus.z);
            _priorityGround = _objectCandidates.Count > 0 && !arenaGround
                ? NearestTile(_center + Vector3.up * 2f, Vector3.down, ObjectRadius + 2f, MainGroundReady).Tile : null;
            _objectScan = 0; _objectBuilding = true;
            _objectList.Clear();
            _nextListed.Clear();
            _nextListedPrimitives.Clear();
            _priorityGroundIndex = -1;
            if (_arenaActive && !Withhold) AddArenaObjects(focus);
        }

        private void AddArenaObjects(Vector3 center)
        {
            var fitted = _arena.Fitted;
            var rotation = fitted.rotation;
            var scale = fitted.lossyScale;
            void AddChunks()
            {
                foreach (var chunk in _chunks)
                {
                    _objectList.Add(new ObjectEntry {
                        Id = chunk.Id, Shape = Wire.ShapeMesh, Category = Wire.CatStone, MeshKey = chunk.Key,
                        Position = fitted.MultiplyPoint3x4(Vector3.zero), Rotation = rotation, Scale = scale
                    });
                    _nextListed.Add(chunk.Key); _nextListedPrimitives.Add(chunk.Id);
                }
            }
            _arena.CollectGroundChunks(center, ObjectRadius, _chunks, _nextKey);
            AddChunks();
            if (_arena.Mode == GreeneryMode.ArenaModular)
            {
                _arena.CollectBuildingChunks(center, ObjectRadius, _chunks, _nextKey);
                AddChunks();
            }
            _arena.CollectTrees(center, ObjectRadius, _trees);
            foreach (var entry in _trees)
            {
                var t = entry.Tree;
                float trunkRadius = t.TrunkRadiusM, trunkHeight = t.TrunkHeightM;
                var size = new Vector3(trunkRadius, trunkHeight, 1f); // Capsule direction = 1 (Y).
                _objectList.Add(new ObjectEntry {
                    Id = entry.Id, Shape = Wire.ShapeCapsule, Category = Wire.CatTree, MeshKey = 0u,
                    Position = fitted.MultiplyPoint3x4(new Vector3(t.EastM, t.BaseDemM, t.NorthM)),
                    Rotation = rotation, Scale = scale, Center = new Vector3(0, trunkHeight * 0.5f, 0), Size = size
                });
                _nextListedPrimitives.Add(entry.Id);
            }
        }

        private void ProcessObjectBatch()
        {
            int end = Mathf.Min(_objectCandidates.Count, _objectScan + 512);
            for (; _objectScan < end; _objectScan++)
            {
                var tile = _objectCandidates[_objectScan];
                if (!tile.Active) continue;
                var mesh = tile.MeshFilter.sharedMesh;
                if (!mesh || !mesh.isReadable) continue;
                uint key = KeyFor(tile);
                var item = new ObjectEntry(tile, key);
                if (item.Id >= BoundaryWallIdBase && item.Id < BoundaryWallIdBase + MapBoundary.Normals.Length) continue;
                if (ArenaCollisionProvider.IsReservedId(item.Id)) continue;
                if (_arenaActive)
                {
                    var overlap = ArenaCollisionProvider.ClassifyTileBounds(tile.Renderer.bounds,
                        _arena.WorldToRegion, _arena.Snapshot.HalfSize);
                    if (overlap == ArenaCollisionProvider.TileOverlap.Inside && _arena.Snapshot.FullyLoaded &&
                        _arena.Mode == GreeneryMode.ArenaModular) continue;
                    if (overlap != ArenaCollisionProvider.TileOverlap.Outside)
                    {
                        var filtered = _arena.GetOrFilterTile(key, tile, _nextKey);
                        if (filtered.Empty) continue;
                        item.MeshKey = key = filtered.FilteredKey;
                    }
                }
                _objectList.Add(item);
                if (tile == _priorityGround) _priorityGroundIndex = _objectList.Count - 1;
                _nextListed.Add(key); _nextListedPrimitives.Add(item.Id);
            }
            if (_objectScan < _objectCandidates.Count) return;
            if (_priorityGroundIndex > 0)
            {
                var first = _objectList[0]; _objectList[0] = _objectList[_priorityGroundIndex]; _objectList[_priorityGroundIndex] = first;
            }
            _objectCandidates.Clear(); _priorityGround = null; _priorityGroundIndex = -1; _objectBuilding = false;
            int perPart = Wire.ObjectPartCapacity;
            int totalCount = _objectList.Count + _boundaryList.Count;
            _objectParts = Mathf.Max(1, (int)System.Math.Ceiling(totalCount / (double)perPart));
            _frame++;
            _objectPart = 0;
            _objectFrameReady = true;
        }

        private void SendObjectPart(Link link)
        {
            int perPart = Wire.ObjectPartCapacity;
            int from = _objectPart * perPart, to = Mathf.Min(_objectList.Count + _boundaryList.Count, from + perPart);
            var w = Wire.Begin(_ms, Wire.Objects, link.NextSeq());
            w.Write(_frame); w.Write(_objectPart); w.Write(_objectParts);
            w.WriteD(_objectFrameCenter); w.Write(-ObjectRadius);   // negative: full multipart snapshot removes unlisted colliders
            w.Write(to - from);
            for (int k = from; k < to; k++)
            {
                if (k >= _objectList.Count)
                {
                    var wall = _boundaryList[k - _objectList.Count];
                    w.Write(wall.Id);
                    w.Write(Wire.ShapeBox); w.Write(Wire.CatOther); w.Write((byte)0);
                    w.WriteD(wall.Position); w.Write(Quaternion.identity); w.Write(Vector3.one);
                    w.Write(Vector3.zero); w.Write(wall.Size); w.Write(0u);
                    continue;
                }
                var item = _objectList[k];
                w.Write(item.Id);
                w.Write(item.Shape); w.Write(item.Category); w.Write((byte)0);
                w.WriteD(item.Position); w.Write(item.Rotation); w.Write(item.Scale);
                w.Write(item.Center); w.Write(item.Size); w.Write(item.MeshKey);
            }
            w.Flush(); link.SendRaw(_ms);
            ObjectsSent += to - from;
            if (++_objectPart < _objectParts) return;

            var oldListed = _listed; _listed = _nextListed; _nextListed = oldListed;
            var oldPrimitives = _listedPrimitives; _listedPrimitives = _nextListedPrimitives; _nextListedPrimitives = oldPrimitives; _nextListedPrimitives.Clear();
            _objectFrameReady = false;
            if (_serializing && !_listed.Contains(_serializingKey)) { _serializing = false; _serializingMesh = null; _serializingVerts = null; _serializingTris = null; _serializingBody = null; _serializingWriter = null; }
            if (_sendingPayload != null && !_listed.Contains(_sendingKey)) { _sendingPayload = null; _sendingOffset = 0; }
            foreach (var item in _objectList) if (item.MeshKey != 0 && !_meshSent.Contains(item.MeshKey)) Enqueue(item.MeshKey);
            // Forget meshes no longer in the object sphere so memory does not grow over a long flight. Keys still listed
            // stay known and sent, so trimming never makes the ground under the drone look unsent.
            if (_arenaActive)
            {
                _arena.TrimFiltered(_listed);
                foreach (uint key in _nextListed)
                    if (!_listed.Contains(key)) { _meshSent.Remove(key); _requestedAt.Remove(key); }
            }
            _nextListed.Clear();
            if (_tileByKey.Count > 3000) TrimCache();
        }

        private void TrimCache()
        {
            var listed = new HashSet<uint>(_listed);
            foreach (uint key in _queued) listed.Add(key);
            var drop = new List<uint>();
            foreach (uint key in _tileByKey.Keys) if (!listed.Contains(key) && !listed.Contains(_arena.ListedKey(key))) drop.Add(key);
            foreach (uint key in drop)
            {
                _keyByTile.Remove(_tileByKey[key]);
                _tileByKey.Remove(key); _meshSent.Remove(key); _requestedAt.Remove(key);
                if (_payloadByKey.TryGetValue(key, out var payload)) { _payloadBytes -= payload.Length; _payloadByKey.Remove(key); }
                if (_serializing && _serializingKey == key) { _serializing = false; _serializingMesh = null; _serializingVerts = null; _serializingTris = null; _serializingBody = null; _serializingWriter = null; }
                if (_sendingPayload != null && _sendingKey == key) { _sendingPayload = null; _sendingOffset = 0; }
            }
            // Drop removed keys from the FIFO while keeping the insertion order of live payloads.
            for (int i = _payloadOrder.Count; i > 0; i--)
            {
                uint key = _payloadOrder.Dequeue();
                if (_payloadByKey.ContainsKey(key)) _payloadOrder.Enqueue(key);
            }
            if (!_arenaActive) _meshSent.IntersectWith(_tileByKey.Keys);
        }

        private WorldTiles.TileRayHit NearestTile(Vector3 origin, Vector3 direction, float distance, bool mainOnly = false)
        {
            var wt = WorldTiles.Instance;
            return wt && wt.RaycastTiles(origin, direction, distance, float.MaxValue, mainOnly, out var hit) ? hit : default;
        }

        // ---------- meshes ----------

        /// <summary>Queue a mesh to send (never sent, or Liftoff asked again).</summary>
        private void Enqueue(uint key)
        {
            if (_queued.Add(key)) _meshQueue.Enqueue(key);
        }

        private void SendMeshes(Link link, Stopwatch watch)
        {
            int bytes = 0; _frameMeshes = 0; _frameKb = 0;
            // Mesh property extraction is one indivisible Unity call; managed serialization and UDP chunks are sliced.
            while (bytes < 2 << 20 && watch.Elapsed.TotalMilliseconds < 4.0)
            {
                if (_sendingPayload != null)
                {
                    if (!_arena.HasSyntheticKey(_sendingKey) && !MeshFor(_sendingKey)) { _sendingPayload = null; _sendingOffset = 0; continue; }
                    int chunk = Wire.MeshChunkCapacity;
                    int len = Mathf.Min(chunk, _sendingPayload.Length - _sendingOffset);
                    var w = Wire.Begin(_ms, Wire.MeshBlob, link.NextSeq());
                    w.Write(_sendingKey); w.Write(_sendingPayload.Length); w.Write(_sendingOffset); w.Write(_sendingPayload, _sendingOffset, len);
                    w.Flush(); link.SendRaw(_ms);
                    _sendingOffset += len; bytes += len; _frameKb += len / 1024f;
                    if (_sendingOffset == _sendingPayload.Length)
                    {
                        _meshSent.Add(_sendingKey); MeshesSent++; _frameMeshes++;
                        _sendingPayload = null; _sendingOffset = 0;
                    }
                    continue;
                }
                if (_serializing)
                {
                    var current = MeshFor(_serializingKey);
                    if (!current || current != _serializingMesh)
                    { _serializing = false; _serializingMesh = null; _serializingVerts = null; _serializingTris = null; _serializingBody = null; _serializingWriter = null; continue; }
                    int end = Mathf.Min(_serializingVerts.Length + _serializingTris.Length + 1, _serializingIndex + 8192);
                    for (; _serializingIndex < end; _serializingIndex++)
                    {
                        if (_serializingIndex < _serializingVerts.Length) _serializingWriter.Write(_serializingVerts[_serializingIndex]);
                        else if (_serializingIndex == _serializingVerts.Length) _serializingWriter.Write(_serializingTris.Length);
                        else _serializingWriter.Write(_serializingTris[_serializingIndex - _serializingVerts.Length - 1]);
                    }
                    if (_serializingIndex == _serializingVerts.Length + _serializingTris.Length + 1)
                    {
                        _serializingWriter.Flush();
                        var serializedPayload = _serializingBody.ToArray();
                        if (serializedPayload.Length <= MaxPayloadCacheBytes)
                        {
                            while (_payloadBytes + serializedPayload.Length > MaxPayloadCacheBytes)
                            {
                                uint oldest = _payloadOrder.Dequeue();
                                _payloadBytes -= _payloadByKey[oldest].Length;
                                _payloadByKey.Remove(oldest);
                            }
                            _payloadByKey.Add(_serializingKey, serializedPayload);
                            _payloadOrder.Enqueue(_serializingKey);
                            _payloadBytes += serializedPayload.Length;
                        }
                        _sendingKey = _serializingKey; _sendingPayload = serializedPayload; _sendingOffset = 0;
                        _serializing = false; _serializingMesh = null; _serializingVerts = null; _serializingTris = null; _serializingBody = null; _serializingWriter = null;
                    }
                    continue;
                }
                if (_meshQueue.Count == 0) break;
                uint key = _meshQueue.Dequeue(); _queued.Remove(key);
                if (!_listed.Contains(key)) continue;
                if (_arena.TryGetSyntheticPayload(key, out var synthetic))
                { _sendingKey = key; _sendingPayload = synthetic; _sendingOffset = 0; continue; }
                var mesh = MeshFor(key);
                if (!mesh) continue;
                if (_payloadByKey.TryGetValue(key, out var data))
                { _sendingKey = key; _sendingPayload = data; _sendingOffset = 0; }
                else
                {
                    _serializing = true; _serializingKey = key;
                    _serializingMesh = mesh; _serializingVerts = mesh.vertices; _serializingTris = mesh.triangles;
                    _serializingIndex = 0; _serializingBody = new MemoryStream(); _serializingWriter = new BinaryWriter(_serializingBody);
                    _serializingWriter.Write(_serializingVerts.Length);
                }
            }
        }
    }
}
