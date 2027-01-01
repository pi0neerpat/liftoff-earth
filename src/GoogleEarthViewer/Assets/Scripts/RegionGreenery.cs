using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using CesiumForUnity;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    internal enum GreeneryMode { Original = 0, Overlay = 1, Clip = 2, ClipExG = 3, ArenaModular = 4, ArenaHybrid = 5 }

    internal readonly struct ArenaRoadPolyline
    {
        internal readonly byte HighwayClass, Lanes, Flags, SurfaceClass;
        internal readonly float WidthM, SidewalkWidthM;
        internal readonly Vector2[] Points;

        internal ArenaRoadPolyline(byte highwayClass, byte lanes, byte flags, byte surfaceClass,
            float widthM, float sidewalkWidthM, Vector2[] points)
        {
            HighwayClass = highwayClass;
            Lanes = lanes;
            Flags = flags;
            SurfaceClass = surfaceClass;
            WidthM = widthM;
            SidewalkWidthM = sidewalkWidthM;
            Points = points;
        }
    }

    internal readonly struct ArenaCrosswalkNode
    {
        internal readonly Vector2 Position, Direction;
        internal readonly byte Kind, Degree;
        internal readonly ushort Flags;

        internal ArenaCrosswalkNode(Vector2 position, Vector2 direction, byte kind, byte degree, ushort flags)
        {
            Position = position;
            Direction = direction;
            Kind = kind;
            Degree = degree;
            Flags = flags;
        }
    }

    internal readonly struct ArenaPlantMeta
    {
        internal readonly byte BiomeId, LeafType;
        internal readonly ushort SpeciesIndex;
        internal readonly string Species;

        internal ArenaPlantMeta(byte biomeId, byte leafType, ushort speciesIndex, string species)
        {
            BiomeId = biomeId;
            LeafType = leafType;
            SpeciesIndex = speciesIndex;
            Species = species;
        }
    }

    internal readonly struct ArenaPlantRecord
    {
        internal readonly float U, V, HeightM, RadiusM;
        internal readonly uint Seed;
        internal readonly bool IsTree;
        internal readonly ArenaPlantMeta Meta;

        internal ArenaPlantRecord(float u, float v, float heightM, float radiusM, uint seed, bool isTree, ArenaPlantMeta meta)
        {
            U = u;
            V = v;
            HeightM = heightM;
            RadiusM = radiusM;
            Seed = seed;
            IsTree = isTree;
            Meta = meta;
        }
    }

    internal struct GreeneryStats
    {
        internal int treesTotal, treesDrawn, shrubsDrawn, grassDrawn, drawCalls, anchors, inliers;
        internal float datumOffset, median, mad;
        internal uint geometryRevision;
    }

    [DefaultExecutionOrder(200)]
    internal sealed class RegionGreenery : MonoBehaviour
    {
        internal static RegionGreenery Instance { get; private set; }
        internal GreeneryMode Mode { get; private set; }
        internal bool AtSite { get; private set; }
        internal bool Ready { get; private set; }
        internal bool FitCurrent => _lastStreamCollisionKey.HasValue || (_pack == null && _streamAvailable)
            ? _streamer.ReadyForFocus && _streamer.HasDatumFit
            : Ready && !_refit && _fitRevision == WorldTiles.Instance.GreeneryGeometryRevision;
        internal bool TourDatumLocked { get; set; }
        internal GreeneryStats Stats => _stats;
        internal bool PackAvailable => _cells != null || _streamAvailable;
        internal bool IsArenaPack => _lastStreamCollisionKey.HasValue || (_pack?.IsArena ?? _streamAvailable);
        internal ArenaMode ActiveArenaMode => ArenaDebugConfig.FromGreeneryMode(Mode);
        internal int PackVersion => _pack?.Version ?? 0;
        internal float PackSizeM => _pack?.Size ?? 0f;
        internal int MaskResolution => MaskRes;
        internal int DemResolution => DemRes;
        internal float ArenaSdfRangeM => _pack?.SdfRange ?? 8f;
        internal float ArenaRoofHeightScaleM => 128f;
        internal byte DefaultBiomeId => _pack?.DefaultBiomeId ?? 0;
        internal byte[] Mask => _pack?.Mask;
        internal byte[] ArenaMask => _pack?.ArenaMask;
        internal byte[] ArenaExtraMask => _pack?.ArenaExtraMask;
        internal float[] Dem => _pack?.Dem;
        internal IReadOnlyList<ArenaBuilding> Buildings => _pack?.Buildings ?? Array.Empty<ArenaBuilding>();
        internal IReadOnlyList<ArenaPlantRecord> Trees => _pack?.TreeRecords ?? Array.Empty<ArenaPlantRecord>();
        internal IReadOnlyList<ArenaPlantRecord> Shrubs => _pack?.ShrubRecords ?? Array.Empty<ArenaPlantRecord>();
        internal IReadOnlyList<ArenaRoadPolyline> RoadPolylines => _pack?.RoadPolylines ?? Array.Empty<ArenaRoadPolyline>();
        internal IReadOnlyList<ArenaCrosswalkNode> CrosswalkNodes => _pack?.CrosswalkNodes ?? Array.Empty<ArenaCrosswalkNode>();
        internal IReadOnlyList<string> SpeciesTable => _pack?.SpeciesTable ?? Array.Empty<string>();
        internal Texture2D ArenaMaskTexture => _arenaMask;
        internal Texture2D ArenaExtraTexture => _arenaExtra;
        internal int BuildingCount => _pack?.Buildings?.Length ?? 0;
        internal string TourPack { get; set; }
        internal bool HasPackNamed(string id) => _packs.Exists(p => p.Id == id);
        internal float SampleArenaDem(float eastM, float northM) =>
            _pack == null ? (_streamAvailable ? _streamer.SampleArenaDem(eastM, northM) : 0f) :
            _pack.Sample(Mathf.Clamp01(.5f + eastM / _pack.Size), Mathf.Clamp01(.5f + northM / _pack.Size));
        private int ArenaPixel(float eastM, float northM)
        {
            int Index(float metres) => Mathf.FloorToInt(Mathf.Clamp01(.5f + metres / _pack.Size) * (MaskRes - 1) + .5f);
            return 4 * (Index(northM) * MaskRes + Index(eastM));
        }

        internal void SampleArenaMask(float eastM, float northM, out byte surface, out float dBldgM, out float lineCue, out float chmM)
        {
            surface = 0;
            dBldgM = ArenaSdfRangeM;
            lineCue = chmM = 0;
            if (ArenaMask == null) return;
            int i = ArenaPixel(eastM, northM);
            surface = ArenaMask[i];
            dBldgM = (ArenaMask[i + 1] * (2f / 255f) - 1f) * ArenaSdfRangeM;
            lineCue = ArenaMask[i + 2] / 255f;
            chmM = ArenaMask[i + 3] * (32f / 255f);
        }

        internal void SampleArenaExtra(float eastM, float northM, out float chmDilatedM, out float expectedRoofHM, out bool isBuilding)
        {
            if (ArenaExtraMask == null)
            {
                SampleArenaMask(eastM, northM, out _, out _, out _, out chmDilatedM);
                expectedRoofHM = 1000f;
                isBuilding = false;
                return;
            }
            int i = ArenaPixel(eastM, northM);
            chmDilatedM = ArenaExtraMask[i] * (32f / 255f);
            expectedRoofHM = ArenaExtraMask[i + 1] * (ArenaRoofHeightScaleM / 255f);
            isBuilding = ArenaExtraMask[i + 2] >= 128;
        }

        internal string Status => ResearchTileCacheHost.Enabled ? "Turn off Tile cache in Home"
            : _streamAvailable && (_pack == null || _lastStreamCollisionKey.HasValue) ? _streamer.GetStatusSummary()
            : _failed ? "Greenery unavailable" : !AtSite ? "Outside greenery area"
            : Ready ? _readyText : "Preparing ground...";

        internal Matrix4x4 FittedRegionToWorld
        {
            get
            {
                var world = WorldTiles.Instance;
                if (_pack == null) return _streamAvailable ? _streamer.FittedRegionToWorld : _fitted;
                if (_cells != null && world && world.Georeference) RefreshFrame(world.Georeference);
                return _fitted;
            }
        }

        // Tour poses stay in pack coordinates even when collisions use a moving atlas.
        internal Matrix4x4 CollisionFrame => _lastStreamCollisionKey.HasValue ? _streamer.FittedRegionToWorld : FittedRegionToWorld;

        internal void SetMode(GreeneryMode mode)
        {
            if (mode == GreeneryMode.Original) Mode = mode;
            else if (mode == GreeneryMode.ArenaHybrid || mode == GreeneryMode.ArenaModular)
            {
                if (_streamAvailable || (_packReady && IsArenaPack)) Mode = mode;
            }
            else if (_packReady && (IsArenaPack ? mode == GreeneryMode.ClipExG : (uint)mode <= 3)) Mode = mode;
        }

        private const int MaskRes = 1024, DemRes = 257, MaskBytes = MaskRes * MaskRes * 4;
        private const int MaxAnchors = 80, Side = 16, BatchSize = 1023;
        private const int GrassSide = 48;
        private const float GrassRange = 75f;
        private static readonly string[] PackPaths = { "GreeneryPacks/sf_fulton_1km", "GreeneryPacks/ggp_1km" };
        private readonly List<Pack> _packs = new List<Pack>();
        private static readonly int ArenaMaskTex = Shader.PropertyToID("_ArenaMaskTex"),
            ArenaExtraTex = Shader.PropertyToID("_ArenaExtraTex"), ArenaExtraParams = Shader.PropertyToID("_ArenaExtraParams"),
            ArenaSdfRange = Shader.PropertyToID("_ArenaSdfRange");
        private static readonly int MaskTex = Shader.PropertyToID("_GreeneryMaskTex"),
            HeightTex = Shader.PropertyToID("_GreeneryHeightTex"), Grid = Shader.PropertyToID("_GreeneryGrid"),
            HeightScale = Shader.PropertyToID("_GreeneryHeightScale"), ModeId = Shader.PropertyToID("_GreeneryMode"),
            WorldToRegion = Shader.PropertyToID("_GreeneryWorldToRegion"), RegionToWorld = Shader.PropertyToID("_GreeneryRegionToWorld"),
            Tint = Shader.PropertyToID("_PlantTint"), SunDir = Shader.PropertyToID("_SunDir");

        private ArenaTileStreamer _streamer;
        private bool _streamAvailable, _packReady;
        private float _packDatum;
        private ArenaCollisionSnapshot _packSnapshot;
        private (ArenaTileCoord center, int mask)? _lastStreamCollisionKey;
        private Pack _pack;
        private RegionFrame _frame;
        private Matrix4x4 _fitted;
        private GreeneryStats _stats;
        private Camera _camera;
        private string _readyText;
        private bool _failed;
        private float _epoch = -1f;
        private Texture2D _mask, _height, _arenaMask, _arenaExtra;
        private Mesh _floor, _arenaFloor;
        private Material _terrain;
        private ArenaBuildings _buildings;
        private FoliageLibrary _foliage;
        private bool _foliageHybridFiltered;
        private GreeneryMode _grassMode;
        private ArenaRoads _roads;
        private ArenaProps _props;
        private Material _patch;
        internal readonly List<UnityEngine.Object> OwnedAssets = new List<UnityEngine.Object>();

        internal T Own<T>(T asset) where T : UnityEngine.Object
        {
            OwnedAssets.Add(asset);
            return asset;
        }

        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException(message);
        }

        private sealed class Pack
        {
            internal readonly string Id;
            internal readonly bool IsArena;
            internal readonly int Version;
            internal float SdfRange = 8f;
            internal byte DefaultBiomeId;
            internal byte[] ArenaMask, ArenaExtraMask;
            internal ArenaRoadPolyline[] RoadPolylines;
            internal ArenaCrosswalkNode[] CrosswalkNodes;
            internal ArenaPlantRecord[] TreeRecords, ShrubRecords;
            internal string[] SpeciesTable;
            internal ArenaBuilding[] Buildings;
            internal readonly double Lat, Lon;
            internal readonly float Size, Min, Range;
            internal readonly int Trees, Shrubs, AnchorCount;
            internal readonly double4x4 Basis;
            internal byte[] Mask;
            internal float[] Dem;
            internal Vector3[] Anchors;
            private readonly byte[] _data;
            private readonly int _length;

            internal Pack(string path)
            {
                var asset = Resources.Load<TextAsset>(path);
                Require(asset, "Missing " + path);
                _data = asset.bytes;
                using var reader = new BinaryReader(new MemoryStream(_data));
                Id = asset.name;
                Require(reader.ReadUInt32() == 0x4B505247, "Expected GRPK");
                int version = reader.ReadInt32();
                Require(version == 1 || version == 2 || version == 3, "Unsupported GRPK version");
                Version = version;
                IsArena = version >= 2;
                Lat = reader.ReadDouble();
                Lon = reader.ReadDouble();
                Size = reader.ReadSingle();
                Require(Math.Abs(Lat) <= 90 && Math.Abs(Lon) <= 180 && Finite(Size) && Size > 0, "Invalid region");
                Require(reader.ReadUInt32() == MaskRes && reader.ReadUInt32() == DemRes, "Unsupported grid dimensions");
                Min = reader.ReadSingle();
                Range = reader.ReadSingle() - Min;
                Require(Finite(Min) && Finite(Range) && Range >= 0, "Invalid DEM range");
                AnchorCount = reader.ReadInt32();
                Trees = reader.ReadInt32();
                Shrubs = reader.ReadInt32();
                _length = reader.ReadInt32();
                int compressedSize = reader.ReadInt32();
                Require(AnchorCount > 0 && AnchorCount <= MaxAnchors && Trees >= 0 && Shrubs >= 0 &&
                    Trees + (long)Shrubs <= 100000, "Invalid record counts");
                long expected = checked(MaskBytes + 2L * DemRes * DemRes + 12L * AnchorCount + 20L * (Trees + (long)Shrubs));
                Require(reader.BaseStream.Position == 64 && compressedSize == _data.Length - 64 &&
                    (IsArena ? _length >= expected + 16 + MaskBytes : _length == expected) && _length <= 64 * 1024 * 1024, "Invalid GRPK sizes");

                double lat = Lat * Math.PI / 180, lon = Lon * Math.PI / 180;
                double s = Math.Sin(lat), c = Math.Cos(lat), sl = Math.Sin(lon), cl = Math.Cos(lon);
                var center = CesiumEllipsoid.WGS84.LongitudeLatitudeHeightToCenteredFixed(new double3(Lon, Lat, 0));
                Basis = new double4x4(new double4(-sl, cl, 0, 0), new double4(c * cl, c * sl, s, 0),
                    new double4(-s * cl, -s * sl, c, 0), new double4(center, 1));
            }

            internal bool Contains(double3 center, out double distanceSquared)
            {
                var delta = center - Basis.c3.xyz;
                distanceSquared = math.lengthsq(delta);
                return math.dot(center, Basis.c1.xyz) > 0 && Math.Abs(math.dot(delta, Basis.c0.xyz)) <= Size * .5 &&
                    Math.Abs(math.dot(delta, Basis.c2.xyz)) <= Size * .5;
            }

            internal byte[] Inflate()
            {
                byte[] raw = new byte[_length];
                using var input = new MemoryStream(_data, 64, _data.Length - 64);
                using var stream = new DeflateStream(input, CompressionMode.Decompress);
                for (int n = 0; n < raw.Length;)
                {
                    int read = stream.Read(raw, n, raw.Length - n);
                    Require(read > 0, "Truncated GRPK payload");
                    n += read;
                }
                Require(stream.ReadByte() == -1, "Extra GRPK payload");
                return raw;
            }

            internal Vector3 Point(float u, float v, float h)
            {
                Require(u >= 0 && u <= 1 && v >= 0 && v <= 1 && Finite(h), "Invalid GRPK point");
                return new Vector3((u - .5f) * Size, h, (v - .5f) * Size);
            }

            internal float Sample(float u, float v, int channel = -1)
            {
                int res = channel < 0 ? DemRes : MaskRes;
                float x = u * (res - 1), z = v * (res - 1);
                int i = Mathf.Min((int)x, res - 2), j = Mathf.Min((int)z, res - 2), a = j * res + i;
                float Value(int index) => channel < 0 ? Dem[index] : Mask[index * 4 + channel] / 255f;
                return Mathf.Lerp(Mathf.Lerp(Value(a), Value(a + 1), x - i),
                    Mathf.Lerp(Value(a + res), Value(a + res + 1), x - i), z - j);
            }
        }

        private struct RegionFrame
        {
            internal Matrix4x4 ToWorld, ToRegion;
            private CesiumGeoreference _geo;
            private double4x4 _ecef;
            private Matrix4x4 _world;

            internal bool Matches(CesiumGeoreference geo) => geo == _geo &&
                _ecef.Equals(geo.ecefToLocalMatrix) && _world.Equals(geo.transform.localToWorldMatrix);

            internal RegionFrame(CesiumGeoreference geo, double4x4 basis)
            {
                _geo = geo;
                _ecef = geo.ecefToLocalMatrix;
                _world = geo.transform.localToWorldMatrix;
                double4x4 m = math.mul((double4x4)(float4x4)_world, math.mul(_ecef, basis));
                ToWorld = (float4x4)m;
                ToRegion = (float4x4)math.inverse(m);
            }
        }

        private void Awake()
        {
            Instance = this;
            _streamer = gameObject.AddComponent<ArenaTileStreamer>();
            ArenaDebugConfig.OnChanged += ApplyArenaMode;
            foreach (string path in PackPaths)
            {
                try { _packs.Add(new Pack(path)); }
                catch (Exception e) { Debug.LogWarning("Skipping " + path + ": " + e.Message); }
            }
            _failed = _packs.Count == 0;
        }

        private void ApplyArenaMode()
        {
            if (!UiTourRunner.Active && Ready) SetMode(ArenaDebugConfig.ToGreeneryMode(ArenaDebugConfig.Mode));
        }

        private Pack SelectPack(CesiumGeoreference geo)
        {
            // A tour can move the camera beyond a pack without changing its pose origin.
            if (TourPack != null && _pack?.Id == TourPack) return _pack;
            var center = geo.ellipsoid.LongitudeLatitudeHeightToCenteredFixed(new double3(geo.longitude, geo.latitude, 0));
            Pack best = null;
            double nearest = double.MaxValue;
            foreach (var pack in _packs)
            {
                if (TourPack != null && pack.Id != TourPack) continue;
                if (!pack.Contains(center, out double distance)) continue;
                if (best == null || (pack.IsArena != best.IsArena ? pack.IsArena : distance < nearest))
                {
                    best = pack;
                    nearest = distance;
                }
            }
            return best;
        }

        private void Fail(Exception e)
        {
            if (_pack != null) _packs.Remove(_pack);
            _failed = _packs.Count == 0 || _pack == null;
            Release();
            Debug.LogWarning("Greenery unavailable for this pack. Check the GRPK and rendering support. " + e.Message);
        }

        private void OnDisable()
        {
            if (_streamer) _streamer.enabled = false;
            Release();
        }
        private void OnDestroy()
        {
            ArenaDebugConfig.OnChanged -= ApplyArenaMode;
            if (_streamer) Destroy(_streamer);
            Release();
            if (Instance == this) Instance = null;
        }

        private void Release()
        {
            Shader.SetGlobalFloat(ModeId, 0);
            Shader.SetGlobalVector(HeightScale, Vector4.zero);
            Shader.SetGlobalTexture(MaskTex, null);
            Shader.SetGlobalTexture(HeightTex, null);
            Shader.SetGlobalTexture(ArenaMaskTex, null);
            Shader.SetGlobalTexture(ArenaExtraTex, null);
            Shader.SetGlobalVector(ArenaExtraParams, Vector4.zero);
            _arenaMask = _arenaExtra = null;
            Shader.SetGlobalFloat(ArenaSdfRange, 8f);
            ArenaCollisionProvider.ClearSnapshot();
            _lastStreamCollisionKey = null;
            _packSnapshot = null;
            _streamAvailable = _packReady = false;
            _packDatum = 0;
            _props?.Dispose();
            _props = null;
            _roads?.Dispose();
            _roads = null;
            _foliage?.Dispose();
            _foliage = null;
            _foliageHybridFiltered = false;
            _grassMode = GreeneryMode.Original;
            _buildings = null;
            _floor = _arenaFloor = null;
            _terrain = null;
            Mode = GreeneryMode.Original;
            Ready = AtSite = TourDatumLocked = false;
            _stats = default;
            _frame = default;
            _stableSince = -1;
            _nextSample = 0;
            _refit = true;
            foreach (var asset in OwnedAssets) Destroy(asset);
            OwnedAssets.Clear();
            _cells = null;
            _grass = null;
            _models = null;
            if (_pack == null) return;
            _pack.Mask = null;
            _pack.Dem = null;
            _pack.Anchors = null;
            _pack.Buildings = null;
            _pack.ArenaMask = _pack.ArenaExtraMask = null;
            _pack.RoadPolylines = null;
            _pack.CrosswalkNodes = null;
            _pack.TreeRecords = _pack.ShrubRecords = null;
            _pack.SpeciesTable = null;
            _pack.DefaultBiomeId = 0;
            _pack = null;
        }

        private void LateUpdate()
        {
            try
            {
                var world = WorldTiles.Instance;
                var geo = world ? world.Georeference : null;
                bool earth = geo && !world.IsMoon && !ResearchTileCacheHost.Enabled && !ViewerBoot.IsQuitting;
                if (!_camera) _camera = Camera.main;
                if (_streamer.enabled != earth) _streamer.enabled = earth;
                if (earth) _streamer.UpdateStreaming(geo, _camera ? _camera.transform.position : Vector3.zero, this);

                var selected = earth && !_failed ? SelectPack(geo) : null;
                bool usable = selected != null && world.Tileset;
                if (_pack != selected || (_cells != null && (!usable || _epoch != world.LoadStartedAt)))
                {
                    var previous = Mode;
                    Release();
                    if (_streamer.StreamingActive && (previous == GreeneryMode.ArenaHybrid || previous == GreeneryMode.ArenaModular))
                        Mode = previous;
                }
                _pack = selected;
                AtSite = selected != null;
                Ready = _packReady;
                _stats.datumOffset = _packDatum;
                if (usable)
                {
                    if (_cells == null)
                    {
                        _epoch = world.LoadStartedAt;
                        Prepare();
                    }
                    RefreshFrame(geo);
                    UpdateFit(world);
                }

                _streamAvailable = _streamer.StreamingActive;
                AtSite |= _streamAvailable;
                if (_pack == null && _streamAvailable)
                {
                    Ready = _streamer.HasDatumFit;
                    _stats.datumOffset = _streamer.DatumOffset;
                }
                bool streamingArena = _streamer != null && _streamer.StreamingActive &&
                    (Mode == GreeneryMode.ArenaHybrid || Mode == GreeneryMode.ArenaModular);
                _stats.treesDrawn = _stats.shrubsDrawn = _stats.grassDrawn = _stats.drawCalls = 0;
                bool visible = _camera && _camera.enabled && !HomeMenu.Open;
                if (streamingArena)
                {
                    Ready = _streamer.HasDatumFit;
                    _streamer.BindShaderGlobals(true);
                    Shader.SetGlobalFloat(ModeId, Ready && visible ? (float)Mode : 0);
                    if (!_lastStreamCollisionKey.HasValue ||
                        !_lastStreamCollisionKey.Value.center.Equals(_streamer.CenterCoord) ||
                        _lastStreamCollisionKey.Value.mask != _streamer.LoadedMask)
                    {
                        ArenaCollisionProvider.SetSnapshot(_streamer.BuildCollisionSnapshot());
                        _lastStreamCollisionKey = (_streamer.CenterCoord, _streamer.LoadedMask);
                    }
                    _stats.datumOffset = _streamer.DatumOffset;
                    _stats.treesTotal = _streamer.TotalTrees;
                    if (Ready && visible)
                    {
                        var sun = RenderSettings.sun;
                        Vector4 light = sun ? -sun.transform.forward : Vector3.up;
                        _streamer.Draw(_camera, light, Mode, out int dc, out int td, out int sd, out int gd);
                        _stats.drawCalls = dc;
                        _stats.treesDrawn = td;
                        _stats.shrubsDrawn = sd;
                        _stats.grassDrawn = gd;
                    }
                    return;
                }

                _streamer.BindShaderGlobals(false);
                if (_lastStreamCollisionKey.HasValue)
                {
                    ArenaCollisionProvider.SetSnapshot(_packSnapshot);
                    _lastStreamCollisionKey = null;
                    if (usable) BindPackGlobals();
                }
                _stats.treesTotal = usable ? _pack.Trees : _streamer.TotalTrees;
                bool active = usable && Ready && Mode != GreeneryMode.Original && visible &&
                    (IsArenaPack || (uint)Mode < (uint)GreeneryMode.ArenaModular);
                Shader.SetGlobalFloat(ModeId, active ? (float)Mode : 0);
                if (!usable) return;
                Shader.SetGlobalVector(HeightScale, new Vector4(_pack.Min, _pack.Range, _stats.datumOffset, active ? 1 : 0));
                if (active) Draw();
            }
            catch (Exception e) { Fail(e); }
        }

        private void BindPackGlobals()
        {
            Shader.SetGlobalMatrix(WorldToRegion, _frame.ToRegion);
            Shader.SetGlobalMatrix(RegionToWorld, _frame.ToWorld);
            Shader.SetGlobalTexture(MaskTex, _mask);
            Shader.SetGlobalTexture(HeightTex, _height);
            Shader.SetGlobalVector(Grid, new Vector4(1f / _pack.Size, MaskRes, DemRes, 0));
            Shader.SetGlobalTexture(ArenaMaskTex, _arenaMask);
            Shader.SetGlobalTexture(ArenaExtraTex, _arenaExtra);
            Shader.SetGlobalVector(ArenaExtraParams, new Vector4(_arenaExtra ? 1f : 0f, 32f, 128f, 0f));
            Shader.SetGlobalFloat(ArenaSdfRange, ArenaSdfRangeM);
        }

        private void RefreshFrame(CesiumGeoreference geo)
        {
            if (_frame.Matches(geo)) return;
            _frame = new RegionFrame(geo, _pack.Basis);
            Shader.SetGlobalMatrix(WorldToRegion, _frame.ToRegion);
            Shader.SetGlobalMatrix(RegionToWorld, _frame.ToWorld);
            Reproject();
            _refit = true;
            _stableSince = -1;
        }

        private readonly float[] _deltas = new float[MaxAnchors], _work = new float[MaxAnchors];
        private float _nextSample, _candidate, _stableSince = -1, _nextLog;
        private bool _refit = true;

        private static float Percentile(float[] values, int n, float p)
        {
            Array.Sort(values, 0, n);
            float index = (n - 1) * p;
            int lo = (int)index;
            return Mathf.Lerp(values[lo], values[Mathf.CeilToInt(index)], index - lo);
        }

        private void UpdateFit(WorldTiles world)
        {
            if (!world.IsGreeneryGroundCandidate || TourDatumLocked && Ready) return;
            uint revision = world.GreeneryGeometryRevision;
            float now = Time.unscaledTime;
            if (Ready && revision != _stats.geometryRevision)
            {
                _refit = true;
                _stableSince = -1;
                _nextSample = now + .75f;
            }
            _stats.geometryRevision = revision;
            if (!Ready && (world.FirstLocalGroundAt < 0f || now - world.FirstLocalGroundAt < 8f) &&
                (world.TilesCreatedLastSecond > 0 || world.LoadProgress < 85f))
            {
                _stableSince = -1;
                return;
            }
            if (!_refit || now < _nextSample) return;
            _nextSample = now + .25f;
            bool sanFrancisco = Math.Abs(_pack.Lat - 37.77) < 0.5 && Math.Abs(_pack.Lon + 122.47) < 0.5;
            int n = 0;
            foreach (var anchor in _pack.Anchors)
            {
                Vector3 p = _fitted.MultiplyPoint3x4(anchor);
                if (!WorldTiles.GroundAt(p.x, p.z, out float y, out var normal, 250f, mainOnly: true)
                    || !Finite(y) || !Finite(normal.y) || normal.y < .85f) continue;
                p.y = y;
                float delta = _frame.ToRegion.MultiplyPoint3x4(p).y - anchor.y;
                if (!Finite(delta) || (sanFrancisco && (delta < -36.5f || delta > -28.5f))) continue;
                _deltas[n++] = delta;
            }
            if (n < 5) { _stableSince = -1; return; }
            float median = Percentile(_deltas, n, .5f);
            for (int i = 0; i < n; i++) _work[i] = Mathf.Abs(_deltas[i] - median);
            float mad = Percentile(_work, n, .5f);
            float tolerance = Mathf.Clamp(3f * 1.4826f * mad, .50f, 2.50f);
            float q25 = Percentile(_deltas, n, 0.25f);
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                float delta = _deltas[i];
                if (delta >= q25 - tolerance && delta <= q25 + Mathf.Min(tolerance, 1.50f)) _work[count++] = delta;
            }
            if (count < 5) { _stableSince = -1; return; }
            float candidate = Percentile(_work, count, 0.25f);
            if (_stableSince < 0 || Mathf.Abs(candidate - _candidate) > .15f)
            {
                _candidate = candidate;
                _stableSince = now;
                return;
            }
            if (now - _stableSince < .75f) return;
            _stableSince = -1;
            _fitRevision = revision;
            _refit = false;
            bool firstReady = !Ready;
            _packReady = Ready = true;
            if (firstReady && !UiTourRunner.Active && Mode == GreeneryMode.Original && ArenaDebugConfig.Mode != ArenaMode.Off)
                ApplyArenaMode();
            _stats.anchors = n;
            _stats.inliers = count;
            _stats.median = median;
            _stats.mad = mad;
            if (candidate != _stats.datumOffset)
            {
                _packDatum = _stats.datumOffset = candidate;
                Reproject();
            }
            if (now >= _nextLog && (FlightCamera.ViewerDiagnostics || UiTourRunner.Active))
            {
                _nextLog = now + 2f;
                Debug.LogFormat("Greenery anchors={0} inliers={1} median={2:F3} MAD={3:F3} offset={4:F3} trees={5} shrubs={6} grass={7} calls={8}",
                    n, count, median, mad, candidate, _stats.treesDrawn, _stats.shrubsDrawn, _stats.grassDrawn, _stats.drawCalls);
            }
        }

        private uint _fitRevision;

        internal void LogTelemetryNow(string label)
        {
            Debug.LogFormat("Greenery label={0} mode={1} treesTotal={2} treesDrawn={3} shrubsDrawn={4} grassDrawn={5} " +
                "drawCalls={6} datumOffset={7:F3} anchors={8} inliers={9} median={10:F3} mad={11:F3} geometryRevision={12}",
                label, Mode, _stats.treesTotal, _stats.treesDrawn, _stats.shrubsDrawn, _stats.grassDrawn,
                _stats.drawCalls, _stats.datumOffset, _stats.anchors, _stats.inliers, _stats.median, _stats.mad, _fitRevision);
        }

        private static bool Filterable(TextureFormat texture, GraphicsFormat format) =>
            SystemInfo.SupportsTextureFormat(texture) && SystemInfo.IsFormatSupported(format, FormatUsage.Sample) &&
            SystemInfo.IsFormatSupported(format, FormatUsage.Linear);

        private Texture2D GridTexture(int size, TextureFormat format) =>
            Own(new Texture2D(size, size, format, false, true) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp });

        private void Prepare()
        {
            Require(SystemInfo.supportsInstancing && EnvironmentController.Instance && EnvironmentController.Instance.TerrainMaterial,
                "Instancing and matte terrain are required");
            bool r16 = Filterable(TextureFormat.R16, GraphicsFormat.R16_UNorm);
            Require(r16 || Filterable(TextureFormat.RFloat, GraphicsFormat.R32_SFloat), "No filtered DEM format");
            byte[] raw = _pack.Inflate();
            using var reader = new BinaryReader(new MemoryStream(raw));
            _pack.Mask = reader.ReadBytes(MaskBytes);
            byte[] heights = reader.ReadBytes(DemRes * DemRes * 2);
            _pack.Dem = new float[DemRes * DemRes];
            float[] normalized = r16 ? null : new float[_pack.Dem.Length];
            for (int i = 0; i < _pack.Dem.Length; i++)
            {
                float h = (heights[2 * i] | heights[2 * i + 1] << 8) / 65535f;
                _pack.Dem[i] = _pack.Min + h * _pack.Range;
                if (!r16) normalized[i] = h;
            }
            _pack.Anchors = new Vector3[_pack.AnchorCount];
            for (int i = 0; i < _pack.AnchorCount; i++)
            {
                var p = _pack.Point(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                float epsilon = _pack.Range / 65535f;
                Require(p.y >= _pack.Min - epsilon && p.y <= _pack.Min + _pack.Range + epsilon, "Invalid anchor elevation");
                _pack.Anchors[i] = p;
            }

            _mask = GridTexture(MaskRes, TextureFormat.RGBA32);
            _mask.LoadRawTextureData(_pack.Mask);
            _mask.Apply(false, true);
            _height = GridTexture(DemRes, r16 ? TextureFormat.R16 : TextureFormat.RFloat);
            if (r16) _height.LoadRawTextureData(heights);
            else _height.SetPixelData(normalized, 0);
            _height.Apply(false, true);
            if (!IsArenaPack) _floor = BuildFloor(false);
            BuildPlants(reader);
            if (IsArenaPack) PrepareArena(reader);
            BindPackGlobals();
            Require(reader.BaseStream.Position == raw.Length, "Unexpected GRPK record length");
            _readyText = (IsArenaPack ? BuildingCount.ToString("N0", CultureInfo.InvariantCulture) + " bldgs · " : "")
                + _pack.Trees.ToString("N0", CultureInfo.InvariantCulture) + " trees";
            _stats.treesTotal = _pack.Trees;

            _foliage = FoliageLibrary.TryCreate(out _);
            if (_foliage == null || !_foliage.Ready) return;
            PopulateFoliage(Mode == GreeneryMode.ArenaHybrid);
        }

        private bool IsHybridPlantAllowed(float u, float v)
        {
            if (!_pack.IsArena) return true;
            int mx = Mathf.FloorToInt(Mathf.Clamp01(u) * (MaskRes - 1) + .5f);
            int mz = Mathf.FloorToInt(Mathf.Clamp01(v) * (MaskRes - 1) + .5f);
            int pixel = 4 * (mz * MaskRes + mx);
            bool isPark = _pack.ArenaExtraMask != null
                ? _pack.ArenaExtraMask[pixel + 3] >= 128
                : _pack.Mask[pixel + 2] >= 128;
            if (!isPark) return false;
            if (_pack.ArenaMask != null)
            {
                float dBldg = (_pack.ArenaMask[pixel + 1] * (2f / 255f) - 1f) * ArenaSdfRangeM;
                if (dBldg <= 2.5f) return false;
            }
            return true;
        }

        private void PopulateFoliage(bool hybridOnly)
        {
            _foliageHybridFiltered = hybridOnly;
            var inputs = new FoliagePlantInput[_pack.TreeRecords.Length + _pack.ShrubRecords.Length];
            int index = 0;
            foreach (var records in new[] { _pack.TreeRecords, _pack.ShrubRecords })
            foreach (var r in records)
            {
                if (hybridOnly && !IsHybridPlantAllowed(r.U, r.V)) continue;
                Vector3 p = _pack.Point(r.U, r.V, _pack.Sample(r.U, r.V));
                float effectiveRadius = r.IsTree ? Mathf.Max(1.35f * r.RadiusM, 0.26f * r.HeightM) : r.RadiusM;
                inputs[index++] = new FoliagePlantInput(p, r.HeightM, effectiveRadius, p.y, r.Seed, r.IsTree,
                    (FoliageBiome)r.Meta.BiomeId, (FoliageLeafType)r.Meta.LeafType, r.Meta.Species);
            }
            Array.Resize(ref inputs, index);
            _foliage.SetPlants(inputs, _pack.Size, _fitted);

            if (IsArenaPack && _pack.ArenaMask != null)
            {
                var grass = FoliageLibrary.GenerateParkGrass(_pack.Mask, _pack.ArenaMask, _pack.Dem,
                    MaskRes, DemRes, _pack.Size, IsArenaPack, arenaExtra: _pack.ArenaExtraMask);
                if (hybridOnly)
                    grass = Array.FindAll(grass, g => IsHybridPlantAllowed(
                        g.LocalPos.x / _pack.Size + .5f, g.LocalPos.z / _pack.Size + .5f));
                _foliage.SetGrassTufts(grass, _fitted);
                return;
            }
            _foliage.SetGrassTufts(SampleLawnGrass(), _fitted);
        }

        private FoliagePlantInput[] SampleLawnGrass()
        {
            var grassInputs = new FoliagePlantInput[5000];
            uint state = 1;
            int tufts = 0;
            for (int attempt = 0; attempt < 80000 && tufts < grassInputs.Length; attempt++)
            {
                float u = Random01(ref state), v = Random01(ref state);
                if (!CanGrowGrass(u, v)) continue;
                Vector3 p = _pack.Point(u, v, _pack.Sample(u, v));
                float height = .12f + .12f * Random01(ref state);
                grassInputs[tufts++] = new FoliagePlantInput(p, height, height, p.y, state, false);
            }
            Array.Resize(ref grassInputs, tufts);
            return grassInputs;
        }

        private void PrepareArena(BinaryReader reader)
        {
            bool v3 = _pack.Version == 3;
            Require(reader.ReadUInt32() == (v3 ? 0x334E5241 : 0x324E5241), "Invalid ARN2/ARN3 header");
            int count = reader.ReadInt32();
            uint flags = reader.ReadUInt32();
            if (!v3) flags = 0; // ARN2 reserved flags do not signal extra sections.
            Require((flags & ~15u) == 0, "Unknown arena flags");
            float range = reader.ReadSingle();
            var stream = reader.BaseStream;
            Require(Finite(range) && range > 0 && (!v3 || range == 8f) && count >= 0 &&
                stream.Length - stream.Position >= MaskBytes + 36L * count,
                "Invalid arena metadata");
            _pack.SdfRange = range;
            _pack.ArenaMask = reader.ReadBytes(MaskBytes);
            Require(_pack.ArenaMask.Length == MaskBytes, "Truncated arena mask");
            _pack.Buildings = new ArenaBuilding[count];
            for (int i = 0; i < count; i++)
            {
                float height = reader.ReadSingle(), bottom = reader.ReadSingle();
                ushort seed = reader.ReadUInt16();
                int n = reader.ReadUInt16();
                Require(n >= 3 && n * 8 <= stream.Length - stream.Position && height > 0 && Finite(bottom) &&
                    Finite(bottom + height), "Invalid building");
                var vertices = new Vector2[n];
                for (int j = 0; j < n; j++)
                {
                    float x = reader.ReadSingle(), z = reader.ReadSingle();
                    Require(Mathf.Abs(x) <= _pack.Size * .5f && Mathf.Abs(z) <= _pack.Size * .5f, "Invalid footprint");
                    vertices[j] = new Vector2(x, z);
                }
                _pack.Buildings[i] = new ArenaBuilding(height, bottom, seed, vertices);
            }
            bool hasExtra = (flags & 2) != 0;
            if (hasExtra)
            {
                _pack.ArenaExtraMask = reader.ReadBytes(MaskBytes);
                Require(_pack.ArenaExtraMask.Length == MaskBytes, "Truncated arena extra mask");
            }
            if ((flags & 4) != 0) ReadRoads(reader);
            if ((flags & 8) != 0) ReadBiology(reader);

            Texture2D Upload(byte[] data)
            {
                var texture = GridTexture(MaskRes, TextureFormat.RGBA32);
                texture.LoadRawTextureData(data);
                texture.Apply(false, true);
                return texture;
            }
            _arenaMask = Upload(_pack.ArenaMask);
            _arenaExtra = hasExtra ? Upload(_pack.ArenaExtraMask) : null;
            var shader = Shader.Find("Liftoff/ArenaTerrain");
            Require(shader && shader.isSupported, "Missing arena terrain shader");
            _terrain = Own(new Material(shader));
            _arenaFloor = BuildFloor(true);

            var roadInputs = _pack.RoadPolylines?.Length > 0 ? Array.ConvertAll(_pack.RoadPolylines,
                r => new RoadPolylineInput(r.HighwayClass, r.Lanes, r.Flags, r.SurfaceClass,
                    r.WidthM, r.SidewalkWidthM, r.Points)) : null;
            var crosswalkInputs = _pack.CrosswalkNodes?.Length > 0 ? Array.ConvertAll(_pack.CrosswalkNodes,
                c => new CrosswalkInput(c.Position, c.Direction, c.Kind, c.Degree, c.Flags)) : null;
            _roads = new ArenaRoads(this, _pack.ArenaMask, MaskRes, _pack.Dem, DemRes, _pack.Size,
                roadInputs, crosswalkInputs, range);
            _props = new ArenaProps(_roads);
            var treeColliders = Array.ConvertAll(_pack.TreeRecords, t =>
            {
                Vector3 p = _pack.Point(t.U, t.V, _pack.Sample(t.U, t.V));
                return ArenaTreeCollider.FromTree(p.x, p.z, p.y, t.RadiusM, t.HeightM);
            });
            _packSnapshot = new ArenaCollisionSnapshot(_pack.Id, _pack.Size, DemRes, MaskRes,
                _pack.SdfRange, _pack.Dem, _pack.ArenaMask, _pack.Buildings, treeColliders);
            ArenaCollisionProvider.SetSnapshot(_packSnapshot);
        }

        private void ReadRoads(BinaryReader reader)
        {
            Require(reader.ReadUInt32() == 0x33534452, "Expected RDS3");
            int roads = reader.ReadInt32(), crossings = reader.ReadInt32();
            var stream = reader.BaseStream;
            Require(roads >= 0 && crossings >= 0 && 30L * roads + 20L * crossings <= stream.Length - stream.Position,
                "Invalid RDS3 counts");
            Vector2 Position()
            {
                float x = reader.ReadSingle(), z = reader.ReadSingle();
                Require(Mathf.Abs(x) <= _pack.Size * .5f && Mathf.Abs(z) <= _pack.Size * .5f, "Invalid road position");
                return new Vector2(x, z);
            }

            _pack.RoadPolylines = new ArenaRoadPolyline[roads];
            for (int i = 0; i < roads; i++)
            {
                byte highway = reader.ReadByte(), lanes = reader.ReadByte(), flags = reader.ReadByte(), surface = reader.ReadByte();
                int n = reader.ReadUInt16();
                float width = reader.ReadSingle(), sidewalk = reader.ReadSingle();
                Require(highway <= 16 && lanes <= 16 && (flags & ~31) == 0 && surface <= 6 &&
                    n >= 2 && 8L * n + 30L * (roads - i - 1) + 20L * crossings <= stream.Length - stream.Position &&
                    Finite(width) && width > 0 &&
                    Finite(sidewalk) && sidewalk >= 0, "Invalid RDS3 road");
                var points = new Vector2[n];
                for (int j = 0; j < n; j++) points[j] = Position();
                _pack.RoadPolylines[i] = new ArenaRoadPolyline(highway, lanes, flags, surface, width, sidewalk, points);
            }
            _pack.CrosswalkNodes = new ArenaCrosswalkNode[crossings];
            for (int i = 0; i < crossings; i++)
            {
                var position = Position();
                var direction = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                byte kind = reader.ReadByte(), degree = reader.ReadByte();
                ushort flags = reader.ReadUInt16();
                Require(Mathf.Abs(direction.magnitude - 1f) <= .001f && kind <= 2, "Invalid RDS3 crossing");
                _pack.CrosswalkNodes[i] = new ArenaCrosswalkNode(position, direction, kind, degree, flags);
            }
        }

        private void ReadBiology(BinaryReader reader)
        {
            Require(reader.ReadUInt32() == 0x334F4942, "Expected BIO3");
            _pack.DefaultBiomeId = reader.ReadByte();
            Require(_pack.DefaultBiomeId <= 5 && reader.ReadByte() == 0, "Invalid BIO3 header");
            int species = reader.ReadUInt16();
            var stream = reader.BaseStream;
            Require(species < 0xffff && reader.ReadInt32() == _pack.Trees && reader.ReadInt32() == _pack.Shrubs &&
                3L * species + 4L * (_pack.Trees + _pack.Shrubs) <= stream.Length - stream.Position, "Invalid BIO3 counts");
            var utf8 = new System.Text.UTF8Encoding(false, true);
            _pack.SpeciesTable = new string[species];
            for (int i = 0; i < species; i++)
            {
                int n = reader.ReadUInt16();
                Require(n > 0 && n <= 120 && n <= stream.Length - stream.Position, "Invalid BIO3 species length");
                _pack.SpeciesTable[i] = utf8.GetString(reader.ReadBytes(n));
            }
            void ReadMeta(ArenaPlantRecord[] plants)
            {
                for (int i = 0; i < plants.Length; i++)
                {
                    byte biome = reader.ReadByte(), leaf = reader.ReadByte();
                    ushort index = reader.ReadUInt16();
                    Require(biome <= 5 && leaf <= 4 && (index == 0xffff || index < species), "Invalid BIO3 plant metadata");
                    var meta = new ArenaPlantMeta(biome, leaf, index, index == 0xffff ? "" : _pack.SpeciesTable[index]);
                    var p = plants[i];
                    plants[i] = new ArenaPlantRecord(p.U, p.V, p.HeightM, p.RadiusM, p.Seed, p.IsTree, meta);
                }
            }
            ReadMeta(_pack.TreeRecords);
            ReadMeta(_pack.ShrubRecords);
        }

        private Mesh BuildFloor(bool arena)
        {
            if (!arena)
            {
                var shader = Shader.Find("Liftoff/GreeneryPatch");
                Require(shader && shader.isSupported, "Missing greenery floor shader");
                _patch = Own(new Material(shader));
            }
            const int side = DemRes - 1;
            const int pad = 2 * 4;
            bool[] selected = new bool[side * side];
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int cell = z * side + x;
                if (arena) { selected[cell] = true; continue; }
                for (int j = Mathf.Max(0, z * 4 - pad); j <= Mathf.Min(MaskRes - 1, z * 4 + 3 + pad) && !selected[cell]; j++)
                for (int i = Mathf.Max(0, x * 4 - pad); i <= Mathf.Min(MaskRes - 1, x * 4 + 3 + pad); i++)
                    if (_pack.Mask[4 * (j * MaskRes + i)] != 0) { selected[cell] = true; break; }
            }

            var vertices = new List<Vector3>(DemRes * DemRes * 2);
            var indices = new List<int>(arena ? 6 * (side * side + 4 * side) : 0);
            for (int i = 0; i < _pack.Dem.Length; i++)
                vertices.Add(_pack.Point((i % DemRes) / (float)side, (i / DemRes) / (float)side, _pack.Dem[i] - (arena ? 0f : .45f)));

            void Quad(int a, int b, int c, int d)
            {
                indices.Add(a); indices.Add(b); indices.Add(c);
                indices.Add(a); indices.Add(c); indices.Add(d);
            }
            void Skirt(int a, int b)
            {
                // Split the vertical faces so the skirt has a horizontal normal at the join.
                if (arena)
                {
                    vertices.Add(vertices[a]);
                    vertices.Add(vertices[b]);
                    a = vertices.Count - 2;
                    b = a + 1;
                }
                int lower = vertices.Count;
                vertices.Add(vertices[a] + Vector3.down * (arena ? 3f : 1.2f));
                vertices.Add(vertices[b] + Vector3.down * (arena ? 3f : 1.2f));
                Quad(b, a, lower, lower + 1);
            }
            for (int i = 0; i < selected.Length; i++)
            {
                if (!selected[i]) continue;
                int x = i % side, z = i / side;
                int a = z * DemRes + x, b = a + DemRes, c = b + 1, d = a + 1;
                Quad(a, b, c, d); // North then east gives +Y.
                if (x == 0 || !selected[i - 1]) Skirt(a, b);
                if (z == side - 1 || !selected[i + side]) Skirt(b, c);
                if (x == side - 1 || !selected[i + 1]) Skirt(c, d);
                if (z == 0 || !selected[i - side]) Skirt(d, a);
            }
            var mesh = Own(new Mesh { name = arena ? "Arena floor" : "Greenery floor", indexFormat = IndexFormat.UInt32 });
            mesh.SetVertices(vertices);
            mesh.SetTriangles(indices, 0);
            if (arena) mesh.RecalculateNormals();
            mesh.UploadMeshData(true);
            return mesh;
        }

        private sealed class Model
        {
            internal readonly Mesh Mesh;
            internal readonly Material Wood, Leaves;
            internal readonly float Height, Radius, Root;
            private readonly Matrix4x4[] _matrices = new Matrix4x4[BatchSize];
            private readonly Vector4[] _tints = new Vector4[BatchSize];
            private readonly MaterialPropertyBlock _properties = new MaterialPropertyBlock();
            private int _count;

            internal Model(Mesh mesh, Material wood, Material leaves)
            {
                Mesh = mesh;
                Wood = wood;
                Leaves = leaves;
                foreach (var p in mesh.vertices)
                {
                    Height = Mathf.Max(Height, p.y);
                    Root = Mathf.Min(Root, p.y);
                    Radius = Mathf.Max(Radius, Mathf.Sqrt(p.x * p.x + p.z * p.z));
                }
                Require(Radius > 0 && Height > 0, "Empty plant model");
            }

            internal Matrix4x4 Local(Vector3 point, Quaternion yaw, float h, float radius) =>
                Matrix4x4.TRS(point, yaw, new Vector3(radius / Radius, h / Height, radius / Radius));

            internal void Add(RegionGreenery owner, Matrix4x4 matrix, float distanceSquared, float fade, float cutoff)
            {
                float coverage = distanceSquared <= fade * fade ? 1f :
                    1f - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(fade, cutoff, Mathf.Sqrt(distanceSquared)));
                _matrices[_count] = matrix;
                _tints[_count++] = new Vector4(1, 1, 1, coverage);
                if (_count == BatchSize) Flush(owner);
            }

            internal void Flush(RegionGreenery owner)
            {
                if (_count == 0) return;
                _properties.SetVectorArray(Tint, _tints);
                if (Wood) Submit(owner, 0, Wood);
                if (Leaves) Submit(owner, Wood ? 1 : 0, Leaves);
                _count = 0;
            }

            private void Submit(RegionGreenery owner, int submesh, Material material)
            {
                Graphics.DrawMeshInstanced(Mesh, submesh, material, _matrices, _count, _properties,
                    ShadowCastingMode.Off, false, 0, owner._camera, LightProbeUsage.Off);
                owner._stats.drawCalls++;
            }
        }

        private struct Plant
        {
            internal Model Near, Far;
            internal float U, V;
            internal Matrix4x4 Local, LocalFar, World, WorldFar;

            internal void Project(Matrix4x4 matrix)
            {
                World = matrix * Local;
                if (Far != null) WorldFar = matrix * LocalFar;
            }
        }

        private sealed class Cell
        {
            internal Bounds Local, World;
            internal Plant[] Plants;
            internal int Count, Index = -1;
        }

        private Cell[] _cells, _grass;
        private Model[] _models;
        private Material _wood, _treeLeaves, _shrubLeaves, _blades;
        private readonly Plane[] _planes = new Plane[6];

        private void BuildPlants(BinaryReader reader)
        {
            var source = Resources.Load<Material>("GreeneryPlantInstanced");
            Require(source && source.enableInstancing && source.shader && source.shader.isSupported, "Missing instanced greenery material");
            Material Clone(Texture2D texture, float cutoff)
            {
                var mat = Own(new Material(source) { mainTexture = texture });
                mat.SetFloat("_Cutoff", cutoff);
                return mat;
            }
            _wood = Clone(Texture2D.whiteTexture, 0);
            _treeLeaves = Clone(Own(GreeneryMeshes.BuildCutout(11, true)), .45f);
            _shrubLeaves = Clone(Own(GreeneryMeshes.BuildCutout(17, false)), .45f);
            _blades = Clone(Texture2D.whiteTexture, 0);
            _models = new Model[14];
            for (int i = 0; i < 4; i++)
            {
                _models[i] = new Model(Own(GreeneryMeshes.BuildTree(i)), _wood, _treeLeaves);
                _models[i + 4] = new Model(Own(GreeneryMeshes.BuildTreeLod(i)), _wood, _treeLeaves);
            }
            for (int i = 0; i < 2; i++)
            {
                _models[i + 8] = new Model(Own(GreeneryMeshes.BuildShrub(i)), _wood, _shrubLeaves);
                _models[i + 10] = new Model(Own(GreeneryMeshes.BuildShrubLod(i)), null, _shrubLeaves);
                _models[i + 12] = new Model(Own(GreeneryMeshes.BuildGrass(i)), _blades, null);
            }
            _cells = new Cell[Side * Side];
            var groups = new List<Plant>[_cells.Length];
            _pack.TreeRecords = new ArenaPlantRecord[_pack.Trees];
            _pack.ShrubRecords = new ArenaPlantRecord[_pack.Shrubs];
            var defaultMeta = new ArenaPlantMeta(DefaultBiomeId, 0, 0xffff, "");
            for (int i = 0; i < _pack.Trees + _pack.Shrubs; i++)
            {
                float u = reader.ReadSingle(), v = reader.ReadSingle(), h = reader.ReadSingle(), r = reader.ReadSingle();
                uint seed = reader.ReadUInt32();
                Require(Finite(r) && r > 0 && h > 0, "Invalid plant dimensions");
                Vector3 p = _pack.Point(u, v, h);
                p.y = _pack.Sample(u, v);
                int k = Mathf.Min(15, (int)(u * 16)) + Side * Mathf.Min(15, (int)(v * 16));
                bool tree = i < _pack.Trees;
                var record = new ArenaPlantRecord(u, v, h, r, seed, tree, defaultMeta);
                if (tree) _pack.TreeRecords[i] = record;
                else _pack.ShrubRecords[i - _pack.Trees] = record;
                float effectiveRadius = tree ? Mathf.Max(1.35f * r, 0.26f * h) : r;
                int variant = tree ? (int)(seed % 4) : 8 + (int)(seed % 2);
                var near = _models[variant];
                var far = _models[variant + (tree ? 4 : 2)];
                var yaw = Quaternion.Euler(0, seed % 360, 0);
                if (_cells[k] == null)
                {
                    _cells[k] = new Cell { Local = new Bounds(p, Vector3.zero) };
                    groups[k] = new List<Plant>();
                }
                float root = h * Mathf.Min(near.Root / near.Height, far.Root / far.Height);
                _cells[k].Local.Encapsulate(p + new Vector3(-effectiveRadius, root, -effectiveRadius));
                _cells[k].Local.Encapsulate(p + new Vector3(effectiveRadius, h, effectiveRadius));
                groups[k].Add(new Plant { Near = near, Far = far, U = u, V = v,
                    Local = near.Local(p, yaw, h, effectiveRadius), LocalFar = far.Local(p, yaw, h, effectiveRadius) });
            }
            for (int i = 0; i < _cells.Length; i++)
            {
                if (_cells[i] == null) continue;
                _cells[i].Plants = groups[i].ToArray();
                _cells[i].Count = groups[i].Count;
            }
            _grass = new Cell[16];
            for (int i = 0; i < _grass.Length; i++) _grass[i] = new Cell { Plants = new Plant[GrassSide * GrassSide] };
        }

        private void Reproject()
        {
            _fitted = _frame.ToWorld * Matrix4x4.Translate(Vector3.up * _packDatum);
            if (_cells == null) return;
            foreach (var cell in _cells) if (cell != null) Project(cell);
            _foliage?.Reproject(_fitted);
            foreach (var cell in _grass) if (cell.Index >= 0) Project(cell);
        }

        private void Project(Cell cell)
        {
            Vector3 e = cell.Local.extents;
            var m = _fitted;
            var size = new Vector3(
                Mathf.Abs(m.m00) * e.x + Mathf.Abs(m.m01) * e.y + Mathf.Abs(m.m02) * e.z,
                Mathf.Abs(m.m10) * e.x + Mathf.Abs(m.m11) * e.y + Mathf.Abs(m.m12) * e.z,
                Mathf.Abs(m.m20) * e.x + Mathf.Abs(m.m21) * e.y + Mathf.Abs(m.m22) * e.z);
            cell.World = new Bounds(m.MultiplyPoint3x4(cell.Local.center), 2 * size);
            for (int i = 0; i < cell.Count; i++) cell.Plants[i].Project(m);
        }

        private static float Random01(ref uint state)
        {
            state = unchecked(state * 1664525u + 1013904223u);
            return (state >> 8) / 16777216f;
        }

        private Cell GrassCell(int x, int z)
        {
            // Most recent first. A miss reuses the last cell's preallocated plant buffer.
            int index = z * Side + x;
            int slot = 0;
            while (slot < _grass.Length - 1 && _grass[slot].Index != index) slot++;
            var cell = _grass[slot];
            for (; slot > 0; slot--) _grass[slot] = _grass[slot - 1];
            _grass[0] = cell;
            if (cell.Index != index) FillGrass(cell, x, z);
            return cell;
        }

        private bool CanGrowGrass(float u, float v)
        {
            if (Mode == GreeneryMode.ArenaHybrid && !IsHybridPlantAllowed(u, v)) return false;
            if (_pack.Sample(u, v, 2) <= .5f || _pack.Sample(u, v, 0) > .5f) return false;
            int mx = Mathf.FloorToInt(u * (MaskRes - 1) + .5f), mz = Mathf.FloorToInt(v * (MaskRes - 1) + .5f);
            if (_pack.Mask[4 * (mz * MaskRes + mx) + 1] == 128) return false;
            int pixel = 4 * (mz * MaskRes + mx);
            if (_pack.IsArena && (_pack.ArenaMask[pixel] >= 128 || _pack.ArenaMask[pixel + 1] < 141)) return false;
            return true;
        }

        private void FillGrass(Cell cell, int x, int z)
        {
            cell.Index = z * Side + x;
            cell.Count = 0;
            uint state = unchecked((uint)(cell.Index + 1) * 2654435761u);
            for (int i = 0; i < cell.Plants.Length; i++)
            {
                float u = (x * GrassSide + i % GrassSide + Random01(ref state)) / (Side * GrassSide);
                float v = (z * GrassSide + i / GrassSide + Random01(ref state)) / (Side * GrassSide);
                float yaw = Random01(ref state) * 360f;
                float scale = .75f + Random01(ref state) * .60f;
                if (!CanGrowGrass(u, v)) continue;
                Vector3 p = _pack.Point(u, v, _pack.Sample(u, v));
                if (cell.Count == 0) cell.Local = new Bounds(p, Vector3.zero);
                else cell.Local.Encapsulate(p);
                cell.Plants[cell.Count++] = new Plant { Near = _models[12 + (state >> 31)],
                    Local = Matrix4x4.TRS(p, Quaternion.Euler(0, yaw, 0), Vector3.one * scale) };
            }
            cell.Local.Expand(2f);
            Project(cell);
        }

        private void Draw()
        {
            var sun = RenderSettings.sun;
            Vector4 light = sun ? -sun.transform.forward : Vector3.up;
            _wood.SetVector(SunDir, light);
            _treeLeaves.SetVector(SunDir, light);
            _shrubLeaves.SetVector(SunDir, light);
            _blades.SetVector(SunDir, light);
            bool arena = Mode == GreeneryMode.ArenaModular || Mode == GreeneryMode.ArenaHybrid;
            float treeRange = arena ? 650f : 550f;
            if (arena)
            {
                ArenaRoads.SyncGlobalFlags();
                _terrain.SetVector(SunDir, light);
                Graphics.DrawMesh(_arenaFloor, _fitted, _terrain, 0, _camera, 0, null, ShadowCastingMode.Off,
                    ArenaDebugConfig.ShadowQualityLevel > 0, null, LightProbeUsage.Off);
                _stats.drawCalls++;
                if (_roads != null) _stats.drawCalls += _roads.Draw(_fitted, _camera, light);
                if (_props != null) _stats.drawCalls += _props.Draw(_fitted, _camera, light);
                if (Mode == GreeneryMode.ArenaModular)
                {
                    _buildings ??= new ArenaBuildings(this, _pack.Buildings);
                    _stats.drawCalls += _buildings.Draw(_fitted, _camera, light);
                }
            }
            else if (Mode == GreeneryMode.Clip || Mode == GreeneryMode.ClipExG)
            {
                if (!_floor) _floor = BuildFloor(false);
                Graphics.DrawMesh(_floor, _fitted, _patch, 0, _camera, 0, null, ShadowCastingMode.Off,
                    false, null, LightProbeUsage.Off);
                _stats.drawCalls++;
            }
            bool hybrid = Mode == GreeneryMode.ArenaHybrid;
            if (IsArenaPack && _foliage != null && _foliage.Ready && _foliageHybridFiltered != hybrid)
                PopulateFoliage(hybrid);
            if (_grassMode != Mode)
            {
                if (hybrid || _grassMode == GreeneryMode.ArenaHybrid)
                    for (int i = 0; i < _grass.Length; i++) _grass[i].Index = -1;
                _grassMode = Mode;
            }
            if (ArenaDebugConfig.FoliageMode == 2) return;
            if (ArenaDebugConfig.FoliageMode == 0 && _foliage != null && _foliage.Ready)
            {
                _stats.drawCalls += _foliage.Draw(_camera, treeRange, 320f, _fitted);
                _stats.treesDrawn = _foliage.LastTreesDrawn;
                _stats.shrubsDrawn = _foliage.LastShrubsDrawn;
                _stats.grassDrawn = _foliage.LastGrassDrawn;
                return;
            }

            Vector3 eye = _camera.transform.position;
            GeometryUtility.CalculateFrustumPlanes(_camera, _planes);
            foreach (var cell in _cells)
            {
                if (cell == null || cell.World.SqrDistance(eye) > treeRange * treeRange ||
                    !GeometryUtility.TestPlanesAABB(_planes, cell.World)) continue;
                for (int i = 0; i < cell.Count; i++)
                {
                    ref var plant = ref cell.Plants[i];
                    if (hybrid && !IsHybridPlantAllowed(plant.U, plant.V)) continue;
                    Vector3 position = plant.World.GetColumn(3);
                    float d2 = (position - eye).sqrMagnitude;
                    bool tree = plant.Near.Leaves == _treeLeaves;
                    float cutoff = tree ? treeRange : 320f;
                    if (d2 >= cutoff * cutoff) continue;
                    bool close = d2 < (tree ? 260f * 260f : 130f * 130f);
                    (close ? plant.Near : plant.Far).Add(this, close ? plant.World : plant.WorldFar,
                        d2, tree ? (arena ? 520f : 450f) : 275f, cutoff);
                    if (tree) _stats.treesDrawn++;
                    else _stats.shrubsDrawn++;
                }
            }

            Vector3 q = _frame.ToRegion.MultiplyPoint3x4(eye);
            float cellSize = _pack.Size / Side;
            float eyeX = q.x + _pack.Size * .5f, eyeZ = q.z + _pack.Size * .5f;
            int minX = Mathf.Max(0, Mathf.FloorToInt((eyeX - GrassRange) / cellSize));
            int minZ = Mathf.Max(0, Mathf.FloorToInt((eyeZ - GrassRange) / cellSize));
            int maxX = Mathf.Min(Side - 1, Mathf.FloorToInt((eyeX + GrassRange) / cellSize));
            int maxZ = Mathf.Min(Side - 1, Mathf.FloorToInt((eyeZ + GrassRange) / cellSize));
            for (int z = minZ; z <= maxZ; z++)
            for (int x = minX; x <= maxX; x++)
            {
                float dx = eyeX - Mathf.Clamp(eyeX, x * cellSize, (x + 1) * cellSize);
                float dz = eyeZ - Mathf.Clamp(eyeZ, z * cellSize, (z + 1) * cellSize);
                if (dx * dx + dz * dz >= GrassRange * GrassRange) continue;
                var cell = GrassCell(x, z);
                if (cell.Count == 0 || cell.World.SqrDistance(eye) >= GrassRange * GrassRange ||
                    !GeometryUtility.TestPlanesAABB(_planes, cell.World)) continue;
                for (int i = 0; i < cell.Count; i++)
                {
                    ref var plant = ref cell.Plants[i];
                    Vector3 position = plant.World.GetColumn(3);
                    float d2 = (position - eye).sqrMagnitude;
                    if (d2 >= GrassRange * GrassRange) continue;
                    plant.Near.Add(this, plant.World, d2, 65f, GrassRange);
                    _stats.grassDrawn++;
                }
            }
            foreach (var model in _models) model.Flush(this);
        }
    }
}
