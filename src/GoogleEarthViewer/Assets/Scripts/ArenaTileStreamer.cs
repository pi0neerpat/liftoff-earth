using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using CesiumForUnity;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace LiftoffPassthru
{
    internal sealed class ArenaTileStreamer : MonoBehaviour
    {
        internal static ArenaTileStreamer Instance { get; private set; }
        internal const int Zoom = 16, TileMaskRes = 512, TileDemRes = 129, GridSide = 3;
        internal const int AtlasMaskRes = GridSide * TileMaskRes, AtlasDemRes = GridSide * (TileDemRes - 1) + 1;
        private const int MaxTextureUploadsPerFrame = 2, Side = TileDemRes - 1, Bytes = 4 * TileMaskRes * TileMaskRes;
        private const double Radius = 6378137, Half = Math.PI * Radius, Rad = Math.PI / 180;
        private static bool Phase3() => ArenaDebugConfig.Phase3Streaming;

        internal static ArenaTileCoord LatLonToTile(double lat, double lon, int zoom = Zoom)
        {
            int n = 1 << zoom;
            double phi = Math.Max(-85.05112878, Math.Min(85.05112878, lat)) * Rad;
            int Index(double v) => (int)Math.Max(0, Math.Min(n - 1, Math.Floor(v * n)));
            return new ArenaTileCoord(Index((lon + 180) / 360),
                Index(.5 - Math.Log(Math.Tan(Math.PI / 4 + phi / 2)) / (2 * Math.PI)), zoom);
        }

        internal static (double west, double south, double east, double north) TileBoundsMercator(int x, int y, int zoom = Zoom)
        {
            double step = 2 * Half / (1 << zoom);
            return (x * step - Half, Half - (y + 1) * step, (x + 1) * step - Half, Half - y * step);
        }

        private static double Latitude(double y) => Math.Atan(Math.Sinh(y / Radius));
        internal static (double lat, double lon) TileCenterLatLon(int x, int y, int zoom = Zoom)
        {
            var b = TileBoundsMercator(x, y, zoom);
            return (Latitude((b.south + b.north) / 2) / Rad, (b.west + b.east) / (2 * Radius * Rad));
        }

        internal static (double eastWestM, double northSouthM) TileGroundSizeMeters(int x, int y, int zoom = Zoom)
        {
            var b = TileBoundsMercator(x, y, zoom);
            double phi = Latitude((b.south + b.north) / 2);
            const double e2 = .0066943799901413165;
            double N(double p) => Radius / Math.Sqrt(1 - e2 * Math.Sin(p) * Math.Sin(p));
            double North(double p) => N(p) * ((1 - e2) * Math.Sin(p) * Math.Cos(phi) - Math.Cos(p) * Math.Sin(phi));
            return (2 * N(phi) * Math.Cos(phi) * Math.Sin((b.east - b.west) / (2 * Radius)),
                North(Latitude(b.north)) - North(Latitude(b.south)));
        }

        internal static double4x4 ComputeAtlasBasis(int cx, int cy)
        {
            var (lat, lon) = TileCenterLatLon(cx, cy);
            var (ew, ns) = TileGroundSizeMeters(cx, cy);
            double s = Math.Sin(lat * Rad), c = Math.Cos(lat * Rad), sl = Math.Sin(lon * Rad), cl = Math.Cos(lon * Rad);
            var origin = CesiumEllipsoid.WGS84.LongitudeLatitudeHeightToCenteredFixed(new double3(lon, lat, 0));
            return new double4x4(new double4(-sl, cl, 0, 0), new double4(c * cl, c * sl, s, 0),
                new double4(-s * cl, -s * sl, c, 0) * (ns / ew), new double4(origin, 1));
        }

        private sealed class Tile
        {
            internal ArenaTileCoord Coord;
            internal float Size, Min, Max;
            internal int TreeCount;
            internal byte[] Mask, Arena, Extra;
            internal float[] Dem;
            internal Vector3[] Anchors;
            internal ArenaPlantRecord[] Plants;
            internal ArenaBuilding[] Buildings;
            internal RoadPolylineInput[] Roads;
            internal CrosswalkInput[] Crossings;
            internal Mesh Floor;
            internal ArenaTileCoord StitchedCenter;
            internal int StitchedSlot, StitchedNeighbors;
            internal FoliagePlantInput[] GrassTufts; // Assigned last when roads, props and grass are ready.
            internal ArenaRoads RoadMesh;
            internal ArenaProps Props;
            internal ArenaBuildings Blocks;
            internal List<Object> Assets;
            internal void Release()
            {
                if (Floor) Destroy(Floor);
                Props?.Dispose();
                Blocks?.Dispose();
                RoadMesh?.Dispose();
                if (Assets != null) foreach (var asset in Assets) Destroy(asset);
            }
        }

        private static void Check(bool valid)
        {
            if (!valid) throw new InvalidDataException("Invalid arena tile");
        }

        // RegionGreenery.Pack is tied to Resources and the single-region grid.
        private static Tile Parse(ArenaTileCoord coord, byte[] bytes)
        {
            using var input = new MemoryStream(bytes);
            using var header = new BinaryReader(input);
            Check(header.ReadUInt32() == 0x4B505247 && header.ReadInt32() == 3);
            var center = TileCenterLatLon(coord.X, coord.Y);
            Check(Math.Abs(header.ReadDouble() - center.lat) < .000001 && Math.Abs(header.ReadDouble() - center.lon) < .000001);
            var tile = new Tile { Coord = coord, Size = header.ReadSingle() };
            Check(Math.Abs(tile.Size - TileGroundSizeMeters(coord.X, coord.Y).eastWestM) < .01 &&
                header.ReadInt32() == TileMaskRes && header.ReadInt32() == TileDemRes);
            tile.Min = header.ReadSingle();
            tile.Max = header.ReadSingle();
            int anchors = header.ReadInt32(), trees = header.ReadInt32(), shrubs = header.ReadInt32();
            int length = header.ReadInt32();
            Check(tile.Min >= -12000 && tile.Max <= 12000 && tile.Max >= tile.Min &&
                anchors >= 0 && anchors <= 1024 && trees >= 0 && shrubs >= 0 && trees + (long)shrubs <= 100000 &&
                length >= 2 * Bytes + 2 * TileDemRes * TileDemRes + 12 * anchors + 20 * (trees + shrubs) + 16 &&
                length <= 64 * 1024 * 1024 && header.ReadInt32() == bytes.Length - 64);
            using var zip = new DeflateStream(input, CompressionMode.Decompress);
            using var decoded = new BinaryReader(zip);
            byte[] raw = decoded.ReadBytes(length);
            Check(raw.Length == length && zip.ReadByte() < 0);
            using var r = new BinaryReader(new MemoryStream(raw));
            long Remaining() => length - r.BaseStream.Position;
            float Number(float min, float max)
            {
                float f = r.ReadSingle();
                Check(f >= min && f <= max);
                return f;
            }
            Vector2 Point() => new Vector2(Number(-tile.Size / 2, tile.Size / 2), Number(-tile.Size / 2, tile.Size / 2));
            Vector2[] Points(int count)
            {
                Check(Remaining() >= count * 8);
                var points = new Vector2[count];
                for (int i = 0; i < count; i++) points[i] = Point();
                return points;
            }
            tile.Mask = r.ReadBytes(Bytes);
            tile.Dem = new float[TileDemRes * TileDemRes];
            for (int i = 0; i < tile.Dem.Length; i++)
                tile.Dem[i] = tile.Min + r.ReadUInt16() * ((tile.Max - tile.Min) / 65535f);
            tile.Anchors = new Vector3[anchors];
            for (int i = 0; i < anchors; i++)
            {
                float u = Number(0, 1), v = Number(0, 1);
                tile.Anchors[i] = new Vector3(u, Number(tile.Min - .01f, tile.Max + .01f), v);
            }
            tile.TreeCount = trees;
            tile.Plants = new ArenaPlantRecord[trees + shrubs];
            for (int i = 0; i < tile.Plants.Length; i++)
                tile.Plants[i] = new ArenaPlantRecord(Number(0, 1), Number(0, 1), Number(.001f, 200),
                    Number(.001f, 200), r.ReadUInt32(), i < trees, default);
            Check(r.ReadUInt32() == 0x334E5241);
            int count = r.ReadInt32(), flags = r.ReadInt32();
            Check((flags & ~15) == 0 && r.ReadSingle() == 8 && count >= 0 && Remaining() >= Bytes + 36L * count);
            tile.Arena = r.ReadBytes(Bytes);
            tile.Buildings = new ArenaBuilding[count];
            for (int i = 0; i < count; i++)
            {
                float height = Number(.001f, 2000), bottom = Number(-12000, 12000);
                ushort seed = r.ReadUInt16(), n = r.ReadUInt16();
                Check(n >= 3);
                tile.Buildings[i] = new ArenaBuilding(height, bottom, seed, Points(n));
            }
            if ((flags & 2) != 0)
            {
                tile.Extra = r.ReadBytes(Bytes);
                Check(tile.Extra.Length == Bytes);
            }
            else
            {
                tile.Extra = new byte[Bytes];
                for (int i = 0; i < Bytes; i += 4)
                {
                    tile.Extra[i] = tile.Arena[i + 3];
                    tile.Extra[i + 3] = tile.Mask[i + 2];
                }
            }
            if ((flags & 4) != 0)
            {
                Check(r.ReadUInt32() == 0x33534452);
                int roads = r.ReadInt32(), crossings = r.ReadInt32();
                Check(roads >= 0 && crossings >= 0 && Remaining() >= 30L * roads + 20L * crossings);
                tile.Roads = new RoadPolylineInput[roads];
                for (int i = 0; i < roads; i++)
                {
                    byte kind = r.ReadByte(), lanes = r.ReadByte(), bits = r.ReadByte(), surface = r.ReadByte();
                    int n = r.ReadUInt16();
                    Check(kind <= 16 && lanes <= 16 && bits <= 31 && surface <= 6 && n >= 2);
                    tile.Roads[i] = new RoadPolylineInput(kind, lanes, bits, surface, Number(.001f, 500), Number(0, 500), Points(n));
                }
                tile.Crossings = new CrosswalkInput[crossings];
                for (int i = 0; i < crossings; i++)
                {
                    var point = Point();
                    var dir = new Vector2(r.ReadSingle(), r.ReadSingle());
                    byte kind = r.ReadByte();
                    Check(Math.Abs(dir.magnitude - 1) < .001 && kind <= 2);
                    tile.Crossings[i] = new CrosswalkInput(point, dir, kind, r.ReadByte(), r.ReadUInt16());
                }
            }
            if ((flags & 8) != 0)
            {
                Check(r.ReadUInt32() == 0x334F4942 && r.ReadByte() <= 5 && r.ReadByte() == 0);
                int species = r.ReadUInt16();
                Check(species < 65535 && r.ReadInt32() == trees && r.ReadInt32() == shrubs);
                var names = new string[species];
                var utf8 = new UTF8Encoding(false, true);
                for (int i = 0; i < species; i++)
                {
                    int n = r.ReadUInt16();
                    Check(n > 0 && n <= 120 && Remaining() >= n);
                    names[i] = utf8.GetString(r.ReadBytes(n));
                }
                for (int i = 0; i < tile.Plants.Length; i++)
                {
                    byte biome = r.ReadByte(), leaf = r.ReadByte();
                    ushort index = r.ReadUInt16();
                    Check(biome <= 5 && leaf <= 4 && (index == 65535 || index < species));
                    var p = tile.Plants[i];
                    tile.Plants[i] = new ArenaPlantRecord(p.U, p.V, p.HeightM, p.RadiusM, p.Seed, p.IsTree,
                        new ArenaPlantMeta(biome, leaf, index, index == 65535 ? null : names[index]));
                }
            }
            Check(Remaining() == 0);
            return tile;
        }

        private sealed class Atlas
        {
            internal readonly Texture2D[] Planes = new Texture2D[4];
            internal readonly Tile[] Tiles = new Tile[9];
            internal readonly float[] Dem = new float[AtlasDemRes * AtlasDemRes];
            internal ArenaTileCoord Center;
            internal double4x4 Basis;
            internal float Size, Min, Max;
            internal int Bits;
            internal void Dispose()
            {
                foreach (var texture in Planes) if (texture) Destroy(texture);
            }
        }

        private readonly Dictionary<ArenaTileCoord, Tile> _window = new Dictionary<ArenaTileCoord, Tile>(9);
        private ConcurrentQueue<(ArenaTileCoord coord, Tile tile, bool fetch)> _ready;
        private readonly HashSet<ArenaTileCoord> _failed = new HashSet<ArenaTileCoord>();
        private float _retryAt;
        private readonly Vector4[] _loaded = new Vector4[3];
        private readonly Plane[] _planes = new Plane[6];
        private Color32[] _scratch;
        private ArenaTileFetcher _fetcher;
        private RegionGreenery _owner;
        private ArenaTileCoord _center;
        private Atlas _front, _back;
        private int _plane = -1, _lastUpload = -1;
        private bool _dirty;
        private int _lastPreparation = -1;
        private FoliageLibrary _foliage;
        private bool _foliageDirty, _foliageHasTransform, _foliageHybridOnly;
        private ArenaTileCoord _foliageCenter;
        private Matrix4x4 _foliageFitted, _foliageWorld;
        private float _foliageDatumOffset;
        private Material _terrain;
        private Matrix4x4 _world, _inverse;
        private float _targetDatumOffset, _nextFit;
        private bool _hasDatumFit;
        internal float DatumOffset { get; private set; }
        internal float TileSizeM => _front?.Size ?? 0;
        internal float AtlasDemMin => _front?.Min ?? 0;
        internal float AtlasDemMax => _front?.Max ?? 0;
        internal bool StreamingActive => _front != null && _front.Bits != 0 && Phase3();
        internal int TotalTrees { get; private set; }
        internal bool HasDatumFit => _hasDatumFit;
        internal ArenaTileCoord CenterCoord => _front?.Center ?? default;
        internal bool ReadyForFocus => StreamingActive && _plane < 0 && !_dirty &&
            _front.Center.Equals(_center) && _front.Tiles[4] != null && _front.Tiles[4].Coord.Equals(_center) &&
            !_foliageDirty && Array.TrueForAll(_front.Tiles, t => t == null || !NeedsPreparation(t));
        internal Matrix4x4 FittedRegionToWorld => _world * Matrix4x4.Translate(Vector3.up * DatumOffset);
        internal Texture2D MaskAtlasTexture => _front?.Planes[0];
        internal Texture2D ArenaMaskAtlasTexture => _front?.Planes[1];
        internal Texture2D ArenaExtraAtlasTexture => _front?.Planes[2];
        internal Texture2D HeightAtlasTexture => _front?.Planes[3];

        private void Awake() => Instance = this;
        private void OnDestroy()
        {
            Release();
            if (Instance == this) Instance = null;
        }
        private void OnDisable() => Release();
        private void Release()
        {
            if (_fetcher == null) return;
            _fetcher.Dispose();
            _fetcher = null;
            _foliage?.Dispose();
            _foliage = null;
            _foliageDirty = _foliageHasTransform = _foliageHybridOnly = false;
            foreach (var tile in _front.Tiles) tile?.Release();
            _window.Clear();
            _front.Dispose();
            _back.Dispose();
            _front = _back = null;
            _scratch = null;
            if (_terrain) Destroy(_terrain);
            TotalTrees = 0;
            _center = default;
            _plane = -1;
            _dirty = false;
            DatumOffset = _targetDatumOffset = _nextFit = 0;
            _hasDatumFit = false;
            Array.Clear(_loaded, 0, 3);
            Shader.SetGlobalVectorArray("_ArenaLoadedMask", _loaded);
            _ready = null;
            _failed.Clear();
        }

        private static Tile TryParse(ArenaTileCoord key, byte[] bytes)
        {
            if (bytes == null) return null;
            try { return Parse(key, bytes); }
            catch (Exception e) when (e is IOException || e is InvalidDataException || e is ArgumentException) { return null; }
        }

        private void Request(ArenaTileCoord key)
        {
            var asset = Resources.Load<TextAsset>(key.ResourcePath);
            byte[] bundled = asset ? asset.bytes : null;
            string path = _fetcher.GetTileCachePath(key.X, key.Y);
            var queue = _ready;
            Task.Run(() =>
            {
                Tile tile = TryParse(key, bundled);
                if (tile == null)
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (info.Exists && info.Length <= 65 * 1024 * 1024)
                            tile = TryParse(key, File.ReadAllBytes(path));
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
                }
                queue.Enqueue((key, tile, tile == null));
            });
        }

        private static ArenaTileCoord Key(ArenaTileCoord center, int i) =>
            new ArenaTileCoord((center.X + i % 3 - 1) & 65535, center.Y + 1 - i / 3);

        private void Recenter(ArenaTileCoord center)
        {
            _center = center;
            var previous = new Dictionary<ArenaTileCoord, Tile>(_window);
            _window.Clear();
            for (int i = 0; i < 9; i++)
            {
                var key = Key(center, i);
                if ((uint)key.Y >= 65536) continue;
                bool retained = previous.TryGetValue(key, out var tile);
                _window.Add(key, tile);
                if (!retained) Request(key);
            }
            _failed.RemoveWhere(key => !_window.ContainsKey(key));
            _dirty = true;
        }

        internal void UpdateStreaming(CesiumGeoreference geo, Vector3 unityPosition, RegionGreenery owner = null)
        {
            if (!isActiveAndEnabled || !geo || !Phase3() || ResearchTileCacheHost.Enabled || ViewerBoot.IsQuitting)
            {
                Release();
                return;
            }
            _owner = owner;
            if (_fetcher == null)
            {
                _front = new Atlas();
                _back = new Atlas();
                _scratch = new Color32[TileMaskRes * TileMaskRes];
                _fetcher = new ArenaTileFetcher();
                // Each session owns its queue so a late worker cannot publish into the next session.
                var queue = _ready = new ConcurrentQueue<(ArenaTileCoord, Tile, bool)>();
                _fetcher.TileReady += (key, data, error) => queue.Enqueue((key, TryParse(key, data), false));
            }
            var local = geo.transform.InverseTransformPoint(unityPosition);
            var ecef = geo.TransformUnityPositionToEarthCenteredEarthFixed(new double3(local.x, local.y, local.z));
            var llh = CesiumEllipsoid.WGS84.CenteredFixedToLongitudeLatitudeHeight(ecef);
            var center = LatLonToTile(llh.y, llh.x);
            if (!center.Equals(_center)) Recenter(center);
            while (_ready.TryDequeue(out var result))
            {
                if (!_window.TryGetValue(result.coord, out var current) || current != null) continue;
                if (result.fetch) _fetcher.RequestTile(result.coord);
                else if (result.tile == null)
                {
                    if (_failed.Count == 0) _retryAt = Time.unscaledTime + 30;
                    _failed.Add(result.coord);
                }
                else { _failed.Remove(result.coord); _window[result.coord] = result.tile; _dirty = true; }
            }
            if (_failed.Count > 0 && Time.unscaledTime >= _retryAt)
            {
                foreach (var key in _failed) _fetcher.RequestTile(key);
                _failed.Clear();
            }
            if (_lastUpload != Time.frameCount && (_dirty || _plane >= 0))
            {
                _lastUpload = Time.frameCount;
                if (_plane < 0) Stage();
                for (int i = 0; i < MaxTextureUploadsPerFrame && _plane < 4; i++) Upload(_plane++);
                if (_plane == 4) Publish();
            }
            if (!StreamingActive) return;
            var m = math.mul((double4x4)(float4x4)geo.transform.localToWorldMatrix, math.mul(geo.ecefToLocalMatrix, _front.Basis));
            _world = (float4x4)m;
            _inverse = (float4x4)math.inverse(m);
            UpdateDatum();
            StepTilePreparation();
        }

        private void Stage()
        {
            _dirty = false;
            _plane = 0;
            var a = _back;
            a.Center = _center;
            a.Basis = ComputeAtlasBasis(_center.X, _center.Y);
            a.Size = (float)TileGroundSizeMeters(_center.X, _center.Y).eastWestM;
            a.Bits = 0;
            Array.Clear(a.Dem, 0, a.Dem.Length);
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            // Last writer wins on a shared edge. Both meshes read this same sample.
            for (int i = 0; i < 9; i++)
            {
                _window.TryGetValue(Key(_center, i), out var t);
                a.Tiles[i] = t;
                if (t == null) continue;
                a.Bits |= 1 << i;
                min = Mathf.Min(min, t.Min);
                max = Mathf.Max(max, t.Max);
                for (int z = 0; z <= Side; z++)
                    Array.Copy(t.Dem, z * TileDemRes, a.Dem, (i / 3 * Side + z) * AtlasDemRes + i % 3 * Side, TileDemRes);
            }
            if (a.Bits == 0) min = max = 0;
            a.Min = _front.Min;
            a.Max = _front.Max;
            if (_front.Bits == 0 || min < a.Min || max > a.Max)
            {
                a.Min = min - 10;
                a.Max = max + 10;
            }
        }

        private static bool Linear(TextureFormat texture, GraphicsFormat format) =>
            SystemInfo.SupportsTextureFormat(texture) && SystemInfo.IsFormatSupported(format, FormatUsage.Sample) &&
            SystemInfo.IsFormatSupported(format, FormatUsage.Linear);

        private void Upload(int plane)
        {
            var a = _back;
            if (!a.Planes[plane])
            {
                int size = plane == 3 ? AtlasDemRes : AtlasMaskRes;
                var format = TextureFormat.RGBA32;
                if (plane == 3)
                {
                    if (Linear(TextureFormat.R16, GraphicsFormat.R16_UNorm)) format = TextureFormat.R16;
                    else if (Linear(TextureFormat.RFloat, GraphicsFormat.R32_SFloat)) format = TextureFormat.RFloat;
                    else throw new NotSupportedException("No filtered DEM format");
                }
                a.Planes[plane] = new Texture2D(size, size, format, false, true)
                    { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            }
            var texture = a.Planes[plane];
            if (plane != 3)
            {
                for (int i = 0; i < 9; i++)
                {
                    var t = a.Tiles[i];
                    var data = plane == 0 ? t?.Mask : plane == 1 ? t?.Arena : t?.Extra;
                    if (data == null) Array.Clear(_scratch, 0, _scratch.Length);
                    else for (int j = 0, k = 0; j < _scratch.Length; j++, k += 4)
                        _scratch[j] = new Color32(data[k], data[k + 1], data[k + 2], data[k + 3]);
                    texture.SetPixels32(i % 3 * TileMaskRes, i / 3 * TileMaskRes, TileMaskRes, TileMaskRes, _scratch);
                }
            }
            else
            {
                float Scale(int i) => Mathf.Clamp01((a.Dem[i] - a.Min) / (a.Max - a.Min));
                if (texture.format == TextureFormat.R16)
                {
                    var pixels = texture.GetRawTextureData<ushort>();
                    for (int i = 0; i < pixels.Length; i++) pixels[i] = (ushort)Mathf.RoundToInt(Scale(i) * 65535);
                }
                else
                {
                    var pixels = texture.GetRawTextureData<float>();
                    for (int i = 0; i < pixels.Length; i++) pixels[i] = Scale(i);
                }
            }
            texture.Apply(false, false);
        }

        internal int LoadedMask => _front?.Bits ?? 0;
        private bool Loaded(int x, int z) => (uint)x < 3 && (uint)z < 3 && (LoadedMask & (1 << (3 * z + x))) != 0;

        private int NeighborMask(int sx, int sz)
        {
            int mask = 0;
            for (int z = sz - 1; z <= sz + 1; z++)
            for (int x = sx - 1; x <= sx + 1; x++)
                if ((x != sx || z != sz) && Loaded(x, z)) mask |= 1 << (3 * z + x);
            return mask;
        }

        private void Publish()
        {
            (_front, _back) = (_back, _front);
            bool recentered = !_front.Center.Equals(_back.Center);
            if (recentered) _nextFit = 0f;
            if (recentered || _front.Bits != _back.Bits) _foliageDirty = true;
            _plane = -1;
            foreach (var old in _back.Tiles)
                if (old != null && Array.IndexOf(_front.Tiles, old) < 0) old.Release();

            TotalTrees = 0;
            for (int i = 0; i < 9; i++)
            {
                var tile = _front.Tiles[i];
                Debug.Assert(Loaded(i % 3, i / 3) == (tile != null));
                Debug.Assert(tile == null || tile.Coord.Equals(Key(_front.Center, i)));
                _loaded[i / 3][i % 3] = tile == null ? 0 : 1;
                if (tile == null) continue;
                TotalTrees += tile.TreeCount;
                if (tile != _back.Tiles[i]) _foliageDirty = true;
                int sx = i % 3, sz = i / 3;
                int neighbors = NeighborMask(sx, sz);
                if (!tile.Floor || !tile.StitchedCenter.Equals(_front.Center) ||
                    tile.StitchedSlot != i || tile.StitchedNeighbors != neighbors)
                {
                    StitchFloor(tile, sx, sz);
                    tile.StitchedCenter = _front.Center;
                    tile.StitchedSlot = i;
                    tile.StitchedNeighbors = neighbors;
                }
            }
            Array.Clear(_back.Tiles, 0, 9);
            _loaded[0].w = LoadedMask;
            _loaded[1].w = TileSizeM;
            _loaded[2].w = StreamingActive ? 1 : 0;
        }

        private readonly List<Vector3> _vertices = new List<Vector3>(19000);
        private readonly List<Vector3> _normals = new List<Vector3>(19000);
        private readonly List<int> _indices = new List<int>(102000);
        private bool HasHeight(int x, int z)
        {
            if ((uint)x >= AtlasDemRes || (uint)z >= AtlasDemRes) return false;
            int sx = x / Side, sz = z / Side;
            return Loaded(sx, sz) || x % Side == 0 && Loaded(sx - 1, sz) ||
                z % Side == 0 && Loaded(sx, sz - 1) || x % Side == 0 && z % Side == 0 && Loaded(sx - 1, sz - 1);
        }

        private void StitchFloor(Tile tile, int sx, int sz)
        {
            _vertices.Clear();
            _normals.Clear();
            _indices.Clear();
            for (int z = sz * Side; z <= (sz + 1) * Side; z++)
            for (int x = sx * Side; x <= (sx + 1) * Side; x++)
            {
                // Use the same atlas stencil on both sides of a shared edge, including corners.
                int west = HasHeight(x - 1, z) ? x - 1 : x, east = HasHeight(x + 1, z) ? x + 1 : x;
                int south = HasHeight(x, z - 1) ? z - 1 : z, north = HasHeight(x, z + 1) ? z + 1 : z;
                float[] h = _front.Dem;
                float dx = (h[z * AtlasDemRes + west] - h[z * AtlasDemRes + east]) / (east - west);
                float dz = (h[south * AtlasDemRes + x] - h[north * AtlasDemRes + x]) / (north - south);
                _normals.Add(new Vector3(dx, TileSizeM / Side, dz).normalized);
                _vertices.Add(new Vector3((x / (float)Side - 1.5f) * TileSizeM, h[z * AtlasDemRes + x],
                    (z / (float)Side - 1.5f) * TileSizeM));
            }

            void Quad(int a, int b, int c, int d)
            {
                _indices.Add(a); _indices.Add(b); _indices.Add(c);
                _indices.Add(a); _indices.Add(c); _indices.Add(d);
            }
            void Skirt(int a, int b)
            {
                int start = _vertices.Count;
                _vertices.Add(_vertices[b]); _vertices.Add(_vertices[a]);
                _vertices.Add(_vertices[a] + Vector3.down * 3); _vertices.Add(_vertices[b] + Vector3.down * 3);
                var normal = Vector3.Cross(_vertices[a] - _vertices[b], Vector3.down).normalized;
                for (int i = 0; i < 4; i++) _normals.Add(normal);
                Quad(start, start + 1, start + 2, start + 3);
            }
            for (int z = 0; z < Side; z++)
            for (int x = 0; x < Side; x++)
            {
                int a = z * TileDemRes + x, b = a + TileDemRes, c = b + 1, d = a + 1;
                Quad(a, b, c, d);
                if (x == 0 && !Loaded(sx - 1, sz)) Skirt(a, b);
                if (x == Side - 1 && !Loaded(sx + 1, sz)) Skirt(c, d);
                if (z == 0 && !Loaded(sx, sz - 1)) Skirt(d, a);
                if (z == Side - 1 && !Loaded(sx, sz + 1)) Skirt(b, c);
            }
            if (!tile.Floor) tile.Floor = new Mesh { name = "Arena tile floor" };
            else tile.Floor.Clear();
            tile.Floor.SetVertices(_vertices);
            tile.Floor.SetTriangles(_indices, 0);
            tile.Floor.SetNormals(_normals);
        }

        private Vector3 Offset(int i) => new Vector3((i % 3 - 1) * TileSizeM, 0, (i / 3 - 1) * TileSizeM);
        private const int MaxDatumSamples = 24;
        private static readonly int[] DatumTileOrder = { 4, 0, 1, 2, 3, 5, 6, 7, 8 };
        private readonly List<float> _deltas = new List<float>(MaxDatumSamples), _work = new List<float>(MaxDatumSamples);
        private static float Percentile(List<float> sorted, float fraction)
        {
            float index = (sorted.Count - 1) * fraction;
            int i = (int)index;
            return Mathf.Lerp(sorted[i], sorted[Math.Min(i + 1, sorted.Count - 1)], index - i);
        }

        private void UpdateDatum()
        {
            if (_owner != null && _owner.TourDatumLocked)
            {
                DatumOffset = _targetDatumOffset = _owner.Stats.datumOffset;
                _hasDatumFit = true;
                return;
            }
            if (!_hasDatumFit && _owner != null && _owner.Ready && _owner.IsArenaPack)
            {
                DatumOffset = _targetDatumOffset = _owner.Stats.datumOffset;
                _hasDatumFit = true;
            }
            if (_owner != null && _owner.Mode == GreeneryMode.Original) return;
            if (Time.unscaledTime >= _nextFit && WorldTiles.Instance && WorldTiles.Instance.IsGreeneryGroundCandidate)
            {
                _deltas.Clear();
                var center = TileCenterLatLon(_front.Center.X, _front.Center.Y);
                bool sf = Math.Abs(center.lat - 37.77) < .5 && Math.Abs(center.lon + 122.47) < .5;
                int samples = 0;
                foreach (int i in DatumTileOrder)
                {
                    if (samples >= MaxDatumSamples) break;
                    var t = _front.Tiles[i];
                    if (t == null) continue;
                    int stride = Mathf.Max(1, t.Anchors.Length / 4);
                    for (int j = 0, tileSamples = 0; j < t.Anchors.Length && tileSamples < 4 && samples < MaxDatumSamples; j += stride)
                    {
                        var anchor = t.Anchors[j];
                        int pixel = 4 * (Mathf.RoundToInt(anchor.z * (TileMaskRes - 1)) * TileMaskRes +
                            Mathf.RoundToInt(anchor.x * (TileMaskRes - 1)));
                        byte surface = t.Arena[pixel];
                        if (surface != 216 && surface != 0 && surface != 64) continue;
                        Vector3 p = _world.MultiplyPoint3x4(Offset(i) +
                            new Vector3((anchor.x - .5f) * TileSizeM, anchor.y, (anchor.z - .5f) * TileSizeM));
                        tileSamples++;
                        samples++;
                        if (!WorldTiles.GroundAt(p.x, p.z, out float y, out var normal, 250f, mainOnly: true) ||
                            !(normal.y >= .85f)) continue;
                        p.y = y;
                        float delta = _inverse.MultiplyPoint3x4(p).y - anchor.y;
                        if (float.IsNaN(delta) || float.IsInfinity(delta) || sf && (delta < -36.5f || delta > -28.5f)) continue;
                        _deltas.Add(delta);
                    }
                }
                if (_deltas.Count >= 5)
                {
                    _deltas.Sort();
                    float median = Percentile(_deltas, .5f), q25 = Percentile(_deltas, .25f);
                    _work.Clear();
                    foreach (float d in _deltas) _work.Add(Mathf.Abs(d - median));
                    _work.Sort();
                    float tolerance = Mathf.Clamp(3 * 1.4826f * Percentile(_work, .5f), .5f, 2.5f);
                    _work.Clear();
                    foreach (float d in _deltas)
                        if (d >= q25 - tolerance && d <= q25 + Mathf.Min(tolerance, 1.5f)) _work.Add(d);
                    if (_work.Count >= 5)
                    {
                        _targetDatumOffset = Percentile(_work, .25f);
                        if (!_hasDatumFit)
                        {
                            DatumOffset = _targetDatumOffset;
                            _hasDatumFit = true;
                        }
                    }
                }
                _nextFit = Time.unscaledTime + (_hasDatumFit ? 4.0f : 1.0f);
            }
            if (Mathf.Abs(_targetDatumOffset - DatumOffset) > .015f)
                DatumOffset += (_targetDatumOffset - DatumOffset) * (1 - Mathf.Exp(-Time.unscaledDeltaTime / .65f));
        }

        internal void BindShaderGlobals(bool active)
        {
            active &= StreamingActive;
            _loaded[2].w = active ? 1 : 0;
            Shader.SetGlobalVectorArray("_ArenaLoadedMask", _loaded);
            if (!active) return;
            Shader.SetGlobalMatrix("_GreeneryWorldToRegion", _inverse);
            Shader.SetGlobalMatrix("_GreeneryRegionToWorld", _world);
            Shader.SetGlobalVector("_GreeneryGrid", new Vector4(1 / (3 * TileSizeM), AtlasMaskRes, AtlasDemRes, 0));
            Shader.SetGlobalVector("_GreeneryHeightScale", new Vector4(_front.Min, _front.Max - _front.Min, DatumOffset, 1));
            Shader.SetGlobalTexture("_GreeneryMaskTex", MaskAtlasTexture);
            Shader.SetGlobalTexture("_GreeneryHeightTex", HeightAtlasTexture);
            Shader.SetGlobalTexture("_ArenaMaskTex", ArenaMaskAtlasTexture);
            Shader.SetGlobalTexture("_ArenaExtraTex", ArenaExtraAtlasTexture);
            Shader.SetGlobalVector("_ArenaExtraParams", new Vector4(1, 32, 128, 0));
            Shader.SetGlobalFloat("_ArenaSdfRange", 8);
        }

        internal const string HlslFade3x3Snippet = @"
float4 _ArenaLoadedMask[3];
bool ArenaLoaded(int2 cell)
{
    float4 row = cell.y == 0 ? _ArenaLoadedMask[0] : cell.y == 1 ? _ArenaLoadedMask[1] : _ArenaLoadedMask[2];
    float loaded = cell.x == 0 ? row.x : cell.x == 1 ? row.y : row.z;
    return all(cell >= 0) && all(cell < 3) && loaded > 0.5;
}
float ArenaFade3x3(float2 region)
{
    if (_ArenaLoadedMask[2].w < 0.5)
        return smoothstep(0,25,0.5 / _GreeneryGrid.x - max(abs(region.x),abs(region.y)));
    float side = _ArenaLoadedMask[1].w;
    float2 grid = region / side + 1.5;
    int2 cell = (int2)floor(grid);
    if (!ArenaLoaded(cell)) return 0;
    float2 local = frac(grid) - 0.5;
    int2 toward = int2(local.x < 0 ? -1 : 1, local.y < 0 ? -1 : 1);
    float2 d = (0.5 - abs(local)) * side;
    float gap = 25;
    if (!ArenaLoaded(cell + int2(toward.x,0))) gap = min(gap,d.x);
    if (!ArenaLoaded(cell + int2(0,toward.y))) gap = min(gap,d.y);
    if (!ArenaLoaded(cell + toward)) gap = min(gap,length(d));
    return smoothstep(0,25,gap);
}";

        internal float SampleArenaDem(float eastM, float northM)
        {
            if (!StreamingActive) return 0;
            float Grid(float m) => Mathf.Clamp((m / TileSizeM + 1.5f) * Side, 0, AtlasDemRes - 1);
            float x = Grid(eastM), z = Grid(northM);
            int ix = Math.Min((int)x, AtlasDemRes - 2), iz = Math.Min((int)z, AtlasDemRes - 2);
            float Row(int i) => Mathf.Lerp(_front.Dem[i], _front.Dem[i + 1], x - ix);
            int p = iz * AtlasDemRes + ix;
            return Mathf.Lerp(Row(p), Row(p + AtlasDemRes), z - iz);
        }

        private Tile Pixel(float eastM, float northM, out int index)
        {
            index = 0;
            if (!StreamingActive) return null;
            float x = Mathf.Clamp(eastM / TileSizeM + 1.5f, 0, 3), z = Mathf.Clamp(northM / TileSizeM + 1.5f, 0, 3);
            int sx = Math.Min((int)x, 2), sz = Math.Min((int)z, 2);
            index = 4 * (Mathf.RoundToInt((z - sz) * (TileMaskRes - 1)) * TileMaskRes +
                Mathf.RoundToInt((x - sx) * (TileMaskRes - 1)));
            return _front.Tiles[sz * 3 + sx];
        }

        internal void SampleArenaMask(float eastM, float northM, out byte surface, out float dBldgM, out float lineCue, out float chmM)
        {
            var data = Pixel(eastM, northM, out int i)?.Arena;
            surface = data == null ? (byte)0 : data[i];
            dBldgM = data == null ? 8 : (data[i + 1] * (2f / 255) - 1) * 8;
            lineCue = data == null ? 0 : data[i + 2] / 255f;
            chmM = data == null ? 0 : data[i + 3] * (32f / 255);
        }

        internal void SampleArenaExtra(float eastM, float northM, out float chmDilatedM, out float expectedRoofHM, out bool isBuilding)
        {
            var data = Pixel(eastM, northM, out int i)?.Extra;
            chmDilatedM = data == null ? 0 : data[i] * (32f / 255);
            expectedRoofHM = data == null ? 1000 : data[i + 1] * (128f / 255);
            isBuilding = data != null && data[i + 2] >= 128;
        }

        private Vector3 PlantPosition(ArenaPlantRecord plant, int slot)
        {
            Vector3 p = Offset(slot) + new Vector3((plant.U - .5f) * TileSizeM, 0, (plant.V - .5f) * TileSizeM);
            p.y = SampleArenaDem(p.x, p.z);
            return p;
        }

        private bool NeedsBlocks(Tile t) => _owner != null && _owner.Mode == GreeneryMode.ArenaModular &&
            t.Buildings.Length > 0 && t.Assets == null;

        private bool NeedsPreparation(Tile t) => t.GrassTufts == null || NeedsBlocks(t);

        private void StepTilePreparation()
        {
            if (_lastPreparation == Time.frameCount) return;
            _lastPreparation = Time.frameCount;
            // Keep ReadyForFocus false until the new mode's foliage has been uploaded.
            bool hybridOnly = _owner != null && _owner.Mode == GreeneryMode.ArenaHybrid;
            if (hybridOnly != _foliageHybridOnly)
            {
                _foliageHybridOnly = hybridOnly;
                _foliageDirty = true;
            }
            foreach (int i in DatumTileOrder)
            {
                var t = _front.Tiles[i];
                if (t == null || t.GrassTufts != null) continue;
                t.RoadMesh ??= new ArenaRoads(_owner, t.Arena, TileMaskRes, t.Dem, TileDemRes, t.Size, t.Roads, t.Crossings);
                t.Props ??= new ArenaProps(t.RoadMesh);
                t.GrassTufts = t.Mask != null && t.Arena != null
                    ? FoliageLibrary.GenerateParkGrass(t.Mask, t.Arena, t.Dem, TileMaskRes, TileDemRes, t.Size, true,
                        arenaExtra: t.Extra)
                    : Array.Empty<FoliagePlantInput>();
                return;
            }
            foreach (int i in DatumTileOrder)
            {
                var t = _front.Tiles[i];
                if (t == null || !NeedsBlocks(t)) continue;
                BuildBlocks(t);
                return;
            }
            SyncSharedFoliage();
        }

        private static bool BaseWorldChanged(Matrix4x4 a, Matrix4x4 b)
        {
            if ((a.GetColumn(3) - b.GetColumn(3)).sqrMagnitude > .01f * .01f) return true;
            for (int i = 0; i < 3; i++)
                if ((a.GetColumn(i) - b.GetColumn(i)).sqrMagnitude > 1e-10f) return true;
            return false;
        }

        private bool FoliageTransformChanged() => !_foliageHasTransform ||
            Mathf.Abs(DatumOffset - _foliageDatumOffset) > 0.05f || BaseWorldChanged(_world, _foliageWorld);

        private void SyncSharedFoliage()
        {
            if (!_foliageDirty && _foliage == null) return;
            if (FoliageTransformChanged())
            {
                _foliageWorld = _world;
                _foliageDatumOffset = DatumOffset;
                _foliageFitted = FittedRegionToWorld;
                _foliageHasTransform = true;
                if (!_foliageDirty) _foliage.Reproject(_foliageFitted);
            }
            if (!_foliageDirty) return;

            _foliage ??= FoliageLibrary.TryCreate(out _);
            if (_foliage == null)
            {
                _foliageDirty = false;
                return;
            }
            int plants = 0, grass = 0;
            foreach (var t in _front.Tiles)
            {
                if (t == null) continue;
                plants += t.Plants.Length;
                if (t.GrassTufts != null) grass += t.GrassTufts.Length;
            }
            var mergedPlants = new FoliagePlantInput[plants];
            var mergedGrass = new FoliagePlantInput[grass];
            int plantIndex = 0, grassIndex = 0;
            for (int i = 0; i < 9; i++)
            {
                var t = _front.Tiles[i];
                if (t == null) continue;
                foreach (var p in t.Plants)
                {
                    if (_foliageHybridOnly)
                    {
                        int x = Mathf.FloorToInt(p.U * (TileMaskRes - 1) + .5f);
                        int z = Mathf.FloorToInt(p.V * (TileMaskRes - 1) + .5f);
                        int pixel = 4 * (z * TileMaskRes + x);
                        bool isPark = t.Extra != null ? t.Extra[pixel + 3] >= 128 : t.Mask[pixel + 2] >= 128;
                        float dBldg = (t.Arena[pixel + 1] / 255f * 2f - 1f) * 8f;
                        if (!isPark || dBldg <= 2.5f) continue;
                    }
                    var point = PlantPosition(p, i);
                    float radius = p.IsTree ? Mathf.Max(1.35f * p.RadiusM, .26f * p.HeightM) : p.RadiusM;
                    mergedPlants[plantIndex++] = new FoliagePlantInput(point, p.HeightM, radius, point.y, p.Seed,
                        p.IsTree, (FoliageBiome)p.Meta.BiomeId, (FoliageLeafType)p.Meta.LeafType, p.Meta.Species);
                }
                if (t.GrassTufts != null)
                {
                    Vector3 offset = Offset(i);
                    float scale = TileSizeM / t.Size;
                    foreach (var g in t.GrassTufts)
                    {
                        Vector3 p = g.LocalPos;
                        Vector3 point = offset + new Vector3(scale * p.x, p.y, scale * p.z);
                        mergedGrass[grassIndex++] = new FoliagePlantInput(point, g.HeightM, g.CrownRadiusM,
                            g.ElevationM, g.Seed, g.IsTree, g.Biome, g.LeafType, g.Species);
                    }
                }
            }
            Array.Resize(ref mergedPlants, plantIndex);
            var fitted = _foliageFitted;
            _foliage.SetPlants(mergedPlants, 3f * TileSizeM, fitted);
            _foliage.SetGrassTufts(mergedGrass, fitted);
            _foliageCenter = _front.Center;
            _foliageDirty = false;
        }

        private void BuildBlocks(Tile t)
        {
            // Roads already sample t.Dem along the floor mesh's triangle diagonal.
            Func<float, float, float> sampleTileDem = t.RoadMesh.SampleDem;
            var owned = _owner.OwnedAssets;
            int start = owned.Count;
            try { t.Blocks = new ArenaBuildings(_owner, t.Buildings, sampleTileDem); }
            catch (Exception ex) { Debug.LogWarning("Arena buildings unavailable: " + ex.Message); }
            finally
            {
                t.Assets = owned.GetRange(start, owned.Count - start);
                owned.RemoveRange(start, owned.Count - start);
                if (t.Blocks == null)
                {
                    foreach (var asset in t.Assets) Destroy(asset);
                    t.Assets.Clear();
                }
            }
        }

        internal void Draw(Camera camera, Vector4 sunDir, GreeneryMode mode) =>
            Draw(camera, sunDir, mode, out _, out _, out _, out _);

        internal void Draw(Camera camera, Vector4 sunDir, GreeneryMode mode,
            out int drawCalls, out int treesDrawn, out int shrubsDrawn, out int grassDrawn)
        {
            drawCalls = treesDrawn = shrubsDrawn = grassDrawn = 0;
            if (!StreamingActive || !camera || (mode != GreeneryMode.ArenaHybrid && mode != GreeneryMode.ArenaModular)) return;
            if (!_terrain)
            {
                var shader = Shader.Find("Liftoff/ArenaTerrain");
                if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing arena terrain shader");
                _terrain = new Material(shader);
            }
            Shader.SetGlobalFloat("_GreeneryMode", (float)mode);
            _terrain.SetVector("_SunDir", sunDir);
            ArenaRoads.SyncGlobalFlags();
            Matrix4x4 fitted = FittedRegionToWorld;
            GeometryUtility.CalculateFrustumPlanes(camera, _planes);
            Vector3 eye = camera.transform.position;
            float halfWidth = TileSizeM * 0.5f + 16f;
            for (int i = 0; i < 9; i++)
            {
                var t = _front.Tiles[i];
                if (t == null) continue;
                Vector3 offset = Offset(i);
                Vector3 center = offset + new Vector3(0, 0.5f * (t.Min + t.Max), 0);
                float halfHeight = 0.5f * (t.Max - t.Min) + 80f;
                // Project all three half-axes so rotation cannot shrink the enclosing bounds.
                var extent = new Vector3(
                    (Mathf.Abs(fitted.m00) + Mathf.Abs(fitted.m02)) * halfWidth + Mathf.Abs(fitted.m01) * halfHeight,
                    (Mathf.Abs(fitted.m10) + Mathf.Abs(fitted.m12)) * halfWidth + Mathf.Abs(fitted.m11) * halfHeight,
                    (Mathf.Abs(fitted.m20) + Mathf.Abs(fitted.m22)) * halfWidth + Mathf.Abs(fitted.m21) * halfHeight);
                var worldBounds = new Bounds(fitted.MultiplyPoint3x4(center), 2 * extent);
                if (!GeometryUtility.TestPlanesAABB(_planes, worldBounds)) continue;

                Graphics.DrawMesh(t.Floor, fitted, _terrain, 0, camera, 0, null, ShadowCastingMode.Off,
                    ArenaDebugConfig.ShadowQualityLevel > 0, null, LightProbeUsage.Off);
                drawCalls++;
                if (t.GrassTufts == null) continue;
                var scale = new Vector3(TileSizeM / t.Size, 1, TileSizeM / t.Size);
                Matrix4x4 local = fitted * Matrix4x4.TRS(offset, Quaternion.identity, scale);
                drawCalls += t.RoadMesh.Draw(local, camera, sunDir);
                if (worldBounds.SqrDistance(new Vector3(eye.x, worldBounds.center.y, eye.z)) <= 340f * 340f)
                    drawCalls += t.Props.Draw(local, camera, sunDir);
                if (mode == GreeneryMode.ArenaModular && t.Blocks != null)
                    drawCalls += t.Blocks.Draw(local, camera, sunDir);
            }
            if (_foliage == null || ArenaDebugConfig.FoliageMode == 2) return;
            // Keep the previous batch visible while new neighbors prepare in the same atlas frame.
            if (!_foliageCenter.Equals(_front.Center)) return;
            if (FoliageTransformChanged())
            {
                _foliageWorld = _world;
                _foliageDatumOffset = DatumOffset;
                _foliageFitted = fitted;
                _foliageHasTransform = true;
                _foliage.Reproject(_foliageFitted);
            }
            _foliage.Draw(camera, 650, 320, _foliageFitted);
            drawCalls += _foliage.LastDrawCalls;
            treesDrawn += _foliage.LastTreesDrawn;
            shrubsDrawn += _foliage.LastShrubsDrawn;
            grassDrawn += _foliage.LastGrassDrawn;
        }

        internal ArenaCollisionSnapshot BuildCollisionSnapshot()
        {
            if (!StreamingActive) return null;
            var mask = new byte[4 * AtlasMaskRes * AtlasMaskRes];
            var buildings = new List<ArenaBuilding>();
            var trees = new List<ArenaTreeCollider>();
            for (int i = 0; i < 9; i++)
            {
                var t = _front.Tiles[i];
                if (t == null) continue;
                for (int z = 0; z < TileMaskRes; z++)
                    Buffer.BlockCopy(t.Arena, z * TileMaskRes * 4, mask,
                        ((i / 3 * TileMaskRes + z) * AtlasMaskRes + i % 3 * TileMaskRes) * 4, TileMaskRes * 4);
                Vector3 offset = Offset(i);
                foreach (var b in t.Buildings)
                {
                    var vertices = new Vector2[b.Vertices.Length];
                    for (int j = 0; j < vertices.Length; j++)
                        vertices[j] = b.Vertices[j] * (TileSizeM / t.Size) + new Vector2(offset.x, offset.z);
                    buildings.Add(new ArenaBuilding(b.HeightM, b.BaseDemM, b.StyleSeed, vertices));
                }
                foreach (var plant in t.Plants)
                {
                    if (!plant.IsTree) continue;
                    var p = PlantPosition(plant, i);
                    trees.Add(ArenaTreeCollider.FromTree(p.x, p.z, p.y, plant.RadiusM, plant.HeightM));
                }
            }
            return new ArenaCollisionSnapshot(_front.Center.ResourcePath + "/" + LoadedMask, TileSizeM * 3,
                AtlasDemRes, AtlasMaskRes, 8, (float[])_front.Dem.Clone(), mask, buildings.ToArray(), trees.ToArray(), LoadedMask);
        }

        internal string GetStatusSummary()
        {
            if (_fetcher == null) return "Arena streaming off";
            int count = 0;
            foreach (var t in _front.Tiles) if (t != null) count++;
            return $"Arena z16 {_center.X},{_center.Y} {count}/9 loaded, {_failed.Count} failed, datum {DatumOffset:F2} m";
        }
    }
}
