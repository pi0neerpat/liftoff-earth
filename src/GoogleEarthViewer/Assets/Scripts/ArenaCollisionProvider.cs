using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace LiftoffPassthru
{
    internal readonly struct ArenaTreeCollider
    {
        internal readonly float EastM, NorthM, BaseDemM, TrunkRadiusM, TrunkHeightM;

        internal ArenaTreeCollider(float eastM, float northM, float baseDemM, float trunkRadiusM, float trunkHeightM)
        {
            EastM = eastM; NorthM = northM; BaseDemM = baseDemM;
            TrunkRadiusM = trunkRadiusM; TrunkHeightM = trunkHeightM;
        }

        internal static ArenaTreeCollider FromTree(float eastM, float northM, float baseDemM, float crownRadiusM, float treeHeightM)
        {
            float effectiveRadius = Mathf.Max(1.35f * crownRadiusM, 0.26f * treeHeightM);
            float trunkRadius = Mathf.Clamp(effectiveRadius * 0.12f, 0.15f, 0.65f);
            float trunkHeight = Mathf.Max(trunkRadius * 2f, treeHeightM * 0.65f);
            return new ArenaTreeCollider(eastM, northM, baseDemM, trunkRadius, trunkHeight);
        }
    }

    internal sealed class ArenaCollisionSnapshot
    {
        internal readonly string PackId;
        internal readonly float Size, HalfSize, SdfRange;
        internal readonly int DemRes, MaskRes;
        internal readonly float[] Dem;
        internal readonly byte[] ArenaMask;
        internal readonly ArenaBuilding[] Buildings;
        internal readonly ArenaTreeCollider[] Trees;
        private readonly Rect[] _bounds;
        private readonly int _loadedMask;
        internal bool FullyLoaded => _loadedMask == 0x1ff;

        internal ArenaCollisionSnapshot(string packId, float size, int demRes, int maskRes, float sdfRange,
            float[] dem, byte[] arenaMask, ArenaBuilding[] buildings, ArenaTreeCollider[] trees, int loadedMask = 0x1ff)
        {
            _loadedMask = loadedMask;
            PackId = packId; Size = size; HalfSize = Size * 0.5f;
            DemRes = demRes; MaskRes = maskRes; SdfRange = sdfRange > 0.1f ? sdfRange : 8f;
            Dem = dem ?? Array.Empty<float>();
            ArenaMask = arenaMask ?? Array.Empty<byte>();
            Buildings = buildings ?? Array.Empty<ArenaBuilding>();
            Trees = trees ?? Array.Empty<ArenaTreeCollider>();
            _bounds = new Rect[Buildings.Length];
            for (int i = 0; i < Buildings.Length; i++)
            {
                var v = Buildings[i].Vertices;
                if (v == null || v.Length < 3) continue;
                Vector2 min = v[0], max = v[0];
                foreach (var p in v) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }
                _bounds[i] = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }
        }

        private float Sample(float eastM, float northM, bool mask)
        {
            int res = mask ? MaskRes : DemRes;
            if (res <= 0 || Size <= 0 || (mask ? ArenaMask.Length / 4 : Dem.Length) < (long)res * res)
                return mask ? 1f : 0f;
            float Value(int i) => mask ? ArenaMask[i * 4 + 1] / 255f : Dem[i];
            if (res == 1) return Value(0);
            float x = Mathf.Clamp01(.5f + eastM / Size) * (res - 1);
            float z = Mathf.Clamp01(.5f + northM / Size) * (res - 1);
            int i = Mathf.Min((int)x, res - 2), j = Mathf.Min((int)z, res - 2), a = j * res + i;
            return Mathf.Lerp(Mathf.Lerp(Value(a), Value(a + 1), x - i),
                Mathf.Lerp(Value(a + res), Value(a + res + 1), x - i), z - j);
        }

        internal float SampleDem(float eastM, float northM) => Sample(eastM, northM, false);
        internal float SampleBuildingDistanceM(float eastM, float northM)
        {
            float g = Sample(eastM, northM, true);
            return (g * 2f - 1f) * SdfRange;
        }

        internal bool ContainsRegionXZ(float eastM, float northM)
        {
            if (Mathf.Abs(eastM) > HalfSize || Mathf.Abs(northM) > HalfSize) return false;
            if (FullyLoaded) return true;
            int Cell(float m) => Mathf.Clamp(Mathf.FloorToInt(3f * (m / Size + .5f)), 0, 2);
            return (_loadedMask & (1 << (3 * Cell(northM) + Cell(eastM)))) != 0;
        }

        internal bool TrySampleBuildingRoofY(float eastM, float northM, float maxY, out float roofY)
        {
            roofY = float.NegativeInfinity;
            for (int i = 0; i < Buildings.Length; i++)
            {
                var box = _bounds[i];
                if (eastM < box.xMin || eastM > box.xMax || northM < box.yMin || northM > box.yMax) continue;
                var building = Buildings[i];
                float top = building.BaseDemM + building.HeightM;
                var v = building.Vertices;
                if (top > maxY || top <= roofY || v == null || v.Length < 3) continue;
                bool inside = false;
                Vector2 a = v[v.Length - 1];
                foreach (var b in v)
                {
                    if ((a.y > northM) != (b.y > northM) &&
                        eastM < a.x + (northM - a.y) * (b.x - a.x) / (b.y - a.y)) inside = !inside;
                    a = b;
                }
                if (inside) roofY = top;
            }
            return roofY > float.NegativeInfinity;
        }
    }

    internal sealed class ArenaCollisionProvider
    {
        internal static ArenaCollisionSnapshot CurrentSnapshot { get; private set; }
        internal static bool HasSnapshot => CurrentSnapshot != null;
        internal static void SetSnapshot(ArenaCollisionSnapshot snapshot) => CurrentSnapshot = snapshot;
        internal static void ClearSnapshot() => CurrentSnapshot = null;

        internal const float ChunkSize = 64f;
        internal const int ReservedIdMin = int.MinValue + 1;
        internal const int ArenaGroundIdBase = int.MinValue + 1024;
        internal const int ArenaGroundIdCapacity = 65536;
        internal const int ArenaBuildingIdBase = int.MinValue + 67584;
        internal const int ArenaBuildingIdCapacity = 65536;
        internal const int ArenaTreeIdBase = int.MinValue + 135168;
        internal const int ArenaTreeIdCapacity = 200000;
        internal const int ReservedIdMax = ArenaTreeIdBase + ArenaTreeIdCapacity;
        internal static bool IsReservedId(int id) => id >= ReservedIdMin && id < ReservedIdMax;

        internal static bool ShouldUseArenaCollisions(out RegionGreenery region, out GreeneryMode mode,
            out ArenaCollisionSnapshot snapshot)
        {
            region = RegionGreenery.Instance;
            mode = region ? region.Mode : GreeneryMode.Original;
            snapshot = CurrentSnapshot;
            return ArenaDebugConfig.ArenaCollisions && region && region.Ready && region.IsArenaPack &&
                (mode == GreeneryMode.ArenaModular || mode == GreeneryMode.ArenaHybrid) && snapshot != null;
        }

        internal enum TileOverlap { Outside, Partial, Inside }

        internal static TileOverlap ClassifyTileBounds(Bounds worldBounds, Matrix4x4 worldToRegion, float halfSize)
        {
            Vector3 lo = worldBounds.min, hi = worldBounds.max;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                var q = worldToRegion.MultiplyPoint3x4(new Vector3((i & 1) == 0 ? lo.x : hi.x,
                    (i & 2) == 0 ? lo.y : hi.y, (i & 4) == 0 ? lo.z : hi.z));
                min = Vector3.Min(min, q); max = Vector3.Max(max, q);
            }
            if (max.x < -halfSize || min.x > halfSize || max.z < -halfSize || min.z > halfSize) return TileOverlap.Outside;
            return min.x >= -halfSize && max.x <= halfSize && min.z >= -halfSize && max.z <= halfSize
                ? TileOverlap.Inside : TileOverlap.Partial;
        }

        internal ArenaCollisionSnapshot Snapshot { get; private set; }
        internal GreeneryMode Mode { get; private set; }
        internal Matrix4x4 Fitted { get; private set; }
        internal Matrix4x4 WorldToRegion { get; private set; }
        private int _datum, _chunkCount;
        private Unity.Mathematics.double4x4 _ecef;
        private Matrix4x4 _geoTransform;
        private readonly Dictionary<int, List<int>> _buildings = new Dictionary<int, List<int>>();
        private readonly Dictionary<int, List<int>> _trees = new Dictionary<int, List<int>>();
        private readonly Dictionary<int, byte[]> _chunks = new Dictionary<int, byte[]>();
        private readonly Dictionary<int, uint> _chunkKeys = new Dictionary<int, uint>();
        private readonly Dictionary<uint, byte[]> _payloads = new Dictionary<uint, byte[]>();

        internal bool SyncState(RegionGreenery region, GreeneryMode mode, ArenaCollisionSnapshot snapshot)
        {
            Fitted = region.CollisionFrame;
            WorldToRegion = Fitted.inverse;
            var world = WorldTiles.Instance;
            var geo = world ? world.Georeference : null;
            var ecef = geo ? geo.ecefToLocalMatrix : default;
            var transform = geo ? geo.transform.localToWorldMatrix : default;
            int datum = Mathf.RoundToInt(region.Stats.datumOffset / 0.05f);
            if (Snapshot == snapshot && Mode == mode && datum == _datum &&
                _ecef.Equals(ecef) && _geoTransform.Equals(transform)) return false;
            if (Snapshot != snapshot)
            {
                Reset();
                Snapshot = snapshot;
                _chunkCount = Mathf.CeilToInt(snapshot.Size / ChunkSize);
                IndexPack();
            }
            else ClearKeys();
            Mode = mode; _datum = datum;
            _ecef = ecef; _geoTransform = transform;
            return true;
        }

        private void ClearKeys()
        {
            _chunkKeys.Clear(); _payloads.Clear();
            _filtered.Clear(); _fifo.Clear(); _filteredBytes = 0;
            _sources.Clear(); _filteredKeys.Clear();
        }

        internal void Reset()
        {
            ClearKeys();
            Snapshot = null;
            _chunks.Clear(); _trees.Clear(); _buildings.Clear();
        }

        private int Cell(float p) => Mathf.Clamp(Mathf.FloorToInt((p + Snapshot.HalfSize) / ChunkSize), 0, _chunkCount - 1);

        private void IndexPack()
        {
            void Add(Dictionary<int, List<int>> grid, float x, float z, int index)
            {
                int cell = Cell(z) * _chunkCount + Cell(x);
                if (!grid.TryGetValue(cell, out var bucket)) grid[cell] = bucket = new List<int>();
                bucket.Add(index);
            }
            for (int i = 0; i < Snapshot.Trees.Length && i < ArenaTreeIdCapacity; i++)
            {
                var t = Snapshot.Trees[i];
                if (t.TrunkRadiusM > 0 && t.TrunkHeightM > 0) Add(_trees, t.EastM, t.NorthM, i);
            }
            for (int i = 0; i < Snapshot.Buildings.Length; i++)
            {
                var v = Snapshot.Buildings[i].Vertices;
                if (v == null || v.Length < 3 || v.Length > 1024) continue;
                Vector2 sum = Vector2.zero;
                float area2 = 0;
                for (int j = 1; j + 1 < v.Length; j++)
                {
                    Vector2 a = v[j] - v[0], b = v[j + 1] - v[0];
                    float cross = Cross(a, b);
                    sum += (a + b) * cross;
                    area2 += cross;
                }
                if (area2 <= .00001f) continue;
                Vector2 center = v[0] + sum / (3 * area2);
                Add(_buildings, center.x, center.y, i);
            }
        }

        // XZ coverage also keeps the ground point listed when the drone is high above it.
        private IEnumerable<int> Cells(Vector3 center, float radius)
        {
            float h = Snapshot.HalfSize;
            int x1 = Cell(center.x + radius), z1 = Cell(center.z + radius);
            for (int z = Cell(center.z - radius); z <= z1; z++)
            for (int x = Cell(center.x - radius); x <= x1; x++)
            {
                float left = x * ChunkSize - h, bottom = z * ChunkSize - h;
                float dx = center.x - Mathf.Clamp(center.x, left, Mathf.Min(h, left + ChunkSize));
                float dz = center.z - Mathf.Clamp(center.z, bottom, Mathf.Min(h, bottom + ChunkSize));
                if (dx * dx + dz * dz <= radius * radius) yield return z * _chunkCount + x;
            }
        }

        internal struct TreeEntry { internal int Id; internal ArenaTreeCollider Tree; }

        internal void CollectTrees(Vector3 centerRegion, float radius, List<TreeEntry> output)
        {
            output.Clear();
            foreach (int cell in Cells(centerRegion, radius))
            {
                if (!_trees.TryGetValue(cell, out var bucket)) continue;
                foreach (int i in bucket)
                {
                    var t = Snapshot.Trees[i];
                    float dx = t.EastM - centerRegion.x, dz = t.NorthM - centerRegion.z;
                    if (dx * dx + dz * dz <= radius * radius)
                        output.Add(new TreeEntry { Id = ArenaTreeIdBase + i, Tree = t });
                }
            }
        }

        internal struct Chunk { internal int Id; internal uint Key; }

        internal void CollectGroundChunks(Vector3 center, float radius, List<Chunk> output, Func<uint> nextKey)
        {
            output.Clear();
            if (Snapshot.DemRes < 2 || Snapshot.Dem.Length < (long)Snapshot.DemRes * Snapshot.DemRes) return;
            int priority = Cell(center.z) * _chunkCount + Cell(center.x);
            foreach (int cell in Cells(center, radius))
            {
                if (cell >= ArenaGroundIdCapacity) continue;
                int id = ArenaGroundIdBase + cell;
                if (!_chunks.ContainsKey(id)) _chunks[id] = BuildGround(cell);
                if (_chunks[id] == null) continue;
                var chunk = GetChunk(id, nextKey);
                if (cell == priority) output.Insert(0, chunk);
                else output.Add(chunk);
            }
        }

        internal void CollectBuildingChunks(Vector3 center, float radius, List<Chunk> output, Func<uint> nextKey)
        {
            output.Clear();
            foreach (int cell in Cells(center, radius))
            {
                if (cell >= ArenaBuildingIdCapacity || !_buildings.TryGetValue(cell, out var bucket)) continue;
                int id = ArenaBuildingIdBase + cell;
                if (!_chunks.ContainsKey(id)) _chunks[id] = BuildBuildings(bucket);
                if (_chunks[id] != null) output.Add(GetChunk(id, nextKey));
            }
        }

        private Chunk GetChunk(int id, Func<uint> nextKey)
        {
            if (!_chunkKeys.TryGetValue(id, out uint key))
            {
                _chunkKeys[id] = key = nextKey();
                _payloads[key] = _chunks[id];
            }
            return new Chunk { Id = id, Key = key };
        }

        private static byte[] Serialize(IList<Vector3> verts, IList<int> tris)
        {
            var bytes = new byte[8 + verts.Count * 12 + tris.Count * 4];
            using var writer = new BinaryWriter(new MemoryStream(bytes));
            writer.Write(verts.Count);
            for (int i = 0; i < verts.Count; i++) writer.Write(verts[i]);
            writer.Write(tris.Count);
            for (int i = 0; i < tris.Count; i++) writer.Write(tris[i]);
            return bytes;
        }

        private byte[] BuildGround(int cell)
        {
            // Split at exact chunk edges and retain every interior DEM grid line.
            List<float> Axis(int index)
            {
                float start = index * ChunkSize, end = Mathf.Min(start + ChunkSize, Snapshot.Size);
                float step = Snapshot.Size / (Snapshot.DemRes - 1);
                var axis = new List<float> { start - Snapshot.HalfSize };
                for (int i = Mathf.FloorToInt(start / step) + 1; i * step < end; i++)
                    if (i * step > start) axis.Add(i * step - Snapshot.HalfSize);
                axis.Add(end - Snapshot.HalfSize);
                return axis;
            }
            var xs = Axis(cell % _chunkCount);
            var zs = Axis(cell / _chunkCount);
            int w = xs.Count;
            var verts = new List<Vector3>(w * zs.Count);
            var tris = new List<int>((w - 1) * (zs.Count - 1) * 6);
            foreach (float z in zs)
            foreach (float x in xs) verts.Add(new Vector3(x, Snapshot.SampleDem(x, z), z));
            for (int z = 0; z < zs.Count - 1; z++)
            for (int x = 0; x < w - 1; x++)
            {
                // Tile edges coincide with DEM grid lines, so each quad belongs to one slot.
                if (!Snapshot.ContainsRegionXZ((xs[x] + xs[x + 1]) * .5f, (zs[z] + zs[z + 1]) * .5f)) continue;
                int a = z * w + x, b = a + w, c = b + 1, d = a + 1;
                tris.Add(a); tris.Add(b); tris.Add(c);
                tris.Add(a); tris.Add(c); tris.Add(d);
            }
            return tris.Count == 0 ? null : Serialize(verts, tris);
        }

        private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

        // Clip CCW ears in east/north, reversing each triangle for +Y in Unity.
        private static bool Triangulate(Vector2[] points, List<int> ring, List<int> cap)
        {
            const float epsilon = .00001f;
            ring.Clear();
            cap.Clear();
            if (points.Length > 1024) return false;
            for (int i = 0; i < points.Length; i++) ring.Add(i);
            int budget = 1000000;
            while (ring.Count >= 3)
            {
                int count = ring.Count;
                for (int j = 0; j < count; j++)
                {
                    if (--budget <= 0) return false;
                    int a = ring[(j + count - 1) % count], b = ring[j], c = ring[(j + 1) % count];
                    Vector2 u = points[a], v = points[b], w = points[c];
                    float turn = Cross(v - u, w - u);
                    if (Mathf.Abs(turn) <= epsilon)
                    {
                        ring.RemoveAt(j);
                        break;
                    }
                    if (turn < 0) continue;
                    bool blocked = false;
                    foreach (int k in ring)
                    {
                        if (--budget <= 0) return false;
                        if (k == a || k == b || k == c) continue;
                        Vector2 p = points[k];
                        if (Cross(v - u, p - u) >= -epsilon && Cross(w - v, p - v) >= -epsilon &&
                            Cross(u - w, p - w) >= -epsilon) { blocked = true; break; }
                    }
                    if (blocked) continue;
                    cap.Add(a); cap.Add(c); cap.Add(b);
                    ring.RemoveAt(j);
                    break;
                }
                if (ring.Count == count) return false;
            }
            return cap.Count > 0;
        }

        private byte[] BuildBuildings(List<int> bucket)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();
            var ring = new List<int>();
            var cap = new List<int>();
            foreach (int index in bucket)
            {
                var building = Snapshot.Buildings[index];
                var v = building.Vertices;
                if (building.HeightM <= 0 || !Triangulate(v, ring, cap)) continue;
                int start = verts.Count, n = v.Length;
                foreach (var p in v) verts.Add(new Vector3(p.x, building.BaseDemM + building.HeightM, p.y));
                foreach (var p in v) verts.Add(new Vector3(p.x, building.BaseDemM, p.y));
                foreach (int i in cap) tris.Add(start + i);
                for (int i = 0; i < n; i++)
                {
                    int j = (i + 1) % n;
                    if ((v[i] - v[j]).sqrMagnitude < .000001f) continue;
                    int a = start + i, b = start + j;
                    tris.Add(a + n); tris.Add(a); tris.Add(b);
                    tris.Add(a + n); tris.Add(b); tris.Add(b + n);
                }
            }
            return tris.Count == 0 ? null : Serialize(verts, tris);
        }

        internal sealed class FilteredTileEntry
        {
            internal uint FilteredKey;
            internal byte[] Payload;
            internal bool Empty, Used;
            internal Vector3[] Verts;
            internal int[] Tris;
            internal Bounds RegionBounds;
            internal Matrix4x4 TileToRegion;
            internal int Bytes => 256 + (Empty ? 0 : Payload.Length + Verts.Length * 12 + Tris.Length * 4);
        }

        private const int MaxFilteredCacheBytes = 32 * 1024 * 1024;
        private int _filteredBytes;
        private readonly Dictionary<uint, FilteredTileEntry> _filtered = new Dictionary<uint, FilteredTileEntry>();
        private readonly Queue<uint> _fifo = new Queue<uint>();
        // Keep listed keys retryable after FIFO eviction without retaining their geometry.
        private readonly Dictionary<uint, uint> _filteredKeys = new Dictionary<uint, uint>();
        private readonly Dictionary<uint, (uint Raw, WorldTiles.TrackedTile Tile, Matrix4x4 Transform)> _sources =
            new Dictionary<uint, (uint, WorldTiles.TrackedTile, Matrix4x4)>();
        private readonly List<uint> _drop = new List<uint>();

        internal uint ListedKey(uint rawKey) => _filteredKeys.TryGetValue(rawKey, out uint key) ? key : rawKey;
        internal bool HasSyntheticKey(uint key) => _payloads.ContainsKey(key) || _sources.ContainsKey(key);

        internal bool TryGetSyntheticPayload(uint key, out byte[] payload)
        {
            if (_payloads.TryGetValue(key, out payload)) return true;
            if (!_sources.TryGetValue(key, out var source)) return false;
            if (!_filtered.TryGetValue(source.Raw, out var entry))
            {
                if (!source.Tile.Active) return false;
                var mesh = source.Tile.MeshFilter.sharedMesh;
                if (!mesh || !mesh.isReadable) return false;
                entry = Filter(mesh, source.Transform);
                entry.FilteredKey = key;
                Cache(source.Raw, entry);
            }
            payload = entry.Payload;
            return payload != null;
        }

        internal FilteredTileEntry GetOrFilterTile(uint rawKey, WorldTiles.TrackedTile tile, Func<uint> nextKey)
        {
            if (_filtered.TryGetValue(rawKey, out var entry)) { entry.Used = true; return entry; }
            var matrix = WorldToRegion * tile.Transform.localToWorldMatrix;
            if (_filteredKeys.TryGetValue(rawKey, out uint key)) matrix = _sources[key].Transform;
            entry = Filter(tile.MeshFilter.sharedMesh, matrix);
            if (!entry.Empty)
            {
                if (key == 0) key = nextKey();
                entry.FilteredKey = key;
                _filteredKeys[rawKey] = key;
                _sources[key] = (rawKey, tile, matrix);
            }
            entry.Used = true;
            Cache(rawKey, entry);
            return entry;
        }

        private void Cache(uint raw, FilteredTileEntry entry)
        {
            if (entry.Bytes > MaxFilteredCacheBytes) return;
            while (_filteredBytes + entry.Bytes > MaxFilteredCacheBytes) Evict(_fifo.Dequeue());
            _filtered.Add(raw, entry);
            _filteredBytes += entry.Bytes;
            _fifo.Enqueue(raw);
        }

        private void Evict(uint raw)
        {
            _filteredBytes -= _filtered[raw].Bytes;
            _filtered.Remove(raw);
        }

        internal void TrimFiltered(HashSet<uint> liveKeys)
        {
            for (int i = _fifo.Count; i > 0; i--)
            {
                uint raw = _fifo.Dequeue();
                var entry = _filtered[raw];
                if (entry.Empty ? entry.Used : liveKeys.Contains(entry.FilteredKey)) _fifo.Enqueue(raw);
                else Evict(raw);
                entry.Used = false;
            }
            _drop.Clear();
            foreach (uint key in _sources.Keys) if (!liveKeys.Contains(key)) _drop.Add(key);
            foreach (uint key in _drop)
            {
                _filteredKeys.Remove(_sources[key].Raw);
                _sources.Remove(key);
            }
        }

        private bool Keep(Vector3 q)
        {
            if (!Snapshot.ContainsRegionXZ(q.x, q.z)) return true;
            if (Mode == GreeneryMode.ArenaModular) return false;
            float dBldg = Snapshot.SampleBuildingDistanceM(q.x, q.z);
            float dh = q.y - Snapshot.SampleDem(q.x, q.z);
            return dBldg <= 0.6f && dh > 0.3f;
        }

        private FilteredTileEntry Filter(Mesh mesh, Matrix4x4 tileToRegion)
        {
            var entry = new FilteredTileEntry { TileToRegion = tileToRegion };
            var vertices = mesh.vertices;
            var indices = mesh.triangles;
            var remap = new int[vertices.Length];
            for (int i = 0; i < remap.Length; i++) remap[i] = -1;
            var verts = new List<Vector3>();
            var tris = new List<int>();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                var c = (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) * (1f / 3f);
                if (!Keep(tileToRegion.MultiplyPoint3x4(c))) continue;
                for (int j = i; j < i + 3; j++)
                {
                    int k = indices[j];
                    if (remap[k] < 0) { remap[k] = verts.Count; verts.Add(vertices[k]); }
                    tris.Add(remap[k]);
                }
            }
            if (tris.Count == 0) { entry.Empty = true; return entry; }
            entry.Payload = Serialize(verts, tris);
            entry.Tris = tris.ToArray();
            entry.Verts = verts.ToArray();
            // Liftoff gets tile-local vertices. Roof queries use the same triangles in region space.
            for (int i = 0; i < entry.Verts.Length; i++)
            {
                var p = tileToRegion.MultiplyPoint3x4(entry.Verts[i]);
                entry.Verts[i] = p;
                if (i == 0) entry.RegionBounds = new Bounds(p, Vector3.zero);
                else entry.RegionBounds.Encapsulate(p);
            }
            return entry;
        }

        internal bool TrySampleHybridRoofY(float eastM, float northM, float maxY, out float roofY)
        {
            roofY = float.NegativeInfinity;
            foreach (var entry in _filtered.Values)
            {
                if (entry.Empty) continue;
                var min = entry.RegionBounds.min;
                var max = entry.RegionBounds.max;
                if (eastM < min.x || eastM > max.x || northM < min.z || northM > max.z ||
                    min.y > maxY || max.y <= roofY) continue;
                var t = entry.Tris;
                var v = entry.Verts;
                for (int i = 0; i < t.Length; i += 3)
                {
                    Vector3 a = v[t[i]], b = v[t[i + 1]] - a, c = v[t[i + 2]] - a;
                    float det = b.x * c.z - b.z * c.x;
                    if (Mathf.Abs(det) < 1e-8f) continue;
                    float x = eastM - a.x, z = northM - a.z;
                    float u = (x * c.z - z * c.x) / det, w = (z * b.x - x * b.z) / det;
                    if (u < 0 || w < 0 || u + w > 1) continue;
                    float y = a.y + u * b.y + w * c.y;
                    if (y <= maxY && y > roofY) roofY = y;
                }
            }
            return roofY > float.NegativeInfinity;
        }
    }
}
