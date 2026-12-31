using System;
using System.Collections.Generic;
using CesiumForUnity;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    internal enum GreeneryMode { Original = 0, Overlay = 1, Flatten = 2, Clip = 3 }

    // Viewer-only experiment. The independent planting windows are provisional, not surveyed boundaries.
    internal sealed class BryantParkGreenery : MonoBehaviour
    {
        internal const double AnchorLat = 40.75360;
        internal const double AnchorLon = -73.98320;
        internal const double GridBearing = 29.1;
        internal const float SiteRadius = 110f;
        internal const float MaskHalfSize = 112f;
        internal const int MaskSize = 256;
        private const float Pitch = 2f * MaskHalfSize / MaskSize, Safety = 1.5f;
        private const int LayoutSeed = 73129, TreeSeed = 17001, ShrubSeed = 27001, GrassSeed = 37001;
        private const int MaxTrees = 48, MaxShrubs = 400, MaxGrass = 6000, BatchSize = 256;
        private enum PlantKind { Tree, Shrub, Grass }

        internal static BryantParkGreenery Instance { get; private set; }
        internal GreeneryMode Mode { get; private set; } = GreeneryMode.Original;
        internal bool AtSite { get; private set; }
        internal bool Available { get; private set; }
        internal bool GroundReady { get; private set; }
        internal int AnchorHits { get; private set; }
        internal int FitRevision { get; private set; }

        private readonly struct ParkFrame
        {
            private readonly CesiumGeoreference _geo;
            private readonly double3 _origin, _u, _v, _up;
            private readonly Matrix4x4 _inverse;
            private readonly double4x4 _localToEcef;

            internal ParkFrame(CesiumGeoreference geo)
            {
                _geo = geo;
                _inverse = geo.transform.worldToLocalMatrix;
                _localToEcef = geo.localToEcefMatrix;
                _origin = geo.ellipsoid.LongitudeLatitudeHeightToCenteredFixed(new double3(AnchorLon, AnchorLat, 0.0));
                double lat = AnchorLat * Math.PI / 180, lon = AnchorLon * Math.PI / 180;
                double cos = Math.Cos(GridBearing * Math.PI / 180), sin = Math.Sin(GridBearing * Math.PI / 180);
                var east = new double3(-Math.Sin(lon), Math.Cos(lon), 0);
                var north = new double3(-Math.Sin(lat)*Math.Cos(lon), -Math.Sin(lat)*Math.Sin(lon), Math.Cos(lat));
                _up = new double3(Math.Cos(lat)*Math.Cos(lon), Math.Cos(lat)*Math.Sin(lon), Math.Sin(lat));
                _u = east * cos - north * sin;
                _v = east * sin + north * cos;
            }

            internal bool Matches(CesiumGeoreference geo) => _geo == geo && _inverse.Equals(geo.transform.worldToLocalMatrix)
                && _localToEcef.Equals(geo.localToEcefMatrix);

            internal Vector3 World(double u, double v, double h)
            {
                double3 local = _geo.TransformEarthCenteredEarthFixedPositionToUnity(_origin + _u*u + _v*v + _up*h);
                return _geo.transform.TransformPoint(new Vector3((float)local.x, (float)local.y, (float)local.z));
            }

            private double2 Park(double3 p)
            {
                // Multiply the Unity inverse in double precision, including its translation.
                double3 local = new double3(
                    _inverse.m00*p.x + _inverse.m01*p.y + _inverse.m02*p.z + _inverse.m03,
                    _inverse.m10*p.x + _inverse.m11*p.y + _inverse.m12*p.z + _inverse.m13,
                    _inverse.m20*p.x + _inverse.m21*p.y + _inverse.m22*p.z + _inverse.m23);
                double3 delta = _geo.TransformUnityPositionToEarthCenteredEarthFixed(local) - _origin;
                return new double2(math.dot(delta, _u), math.dot(delta, _v));
            }

            internal Vector2 Park(Vector3 world)
            {
                double2 p = Park(new double3(world.x, world.y, world.z));
                return new Vector2((float)p.x, (float)p.y);
            }

            internal void MaskRows(out Vector4 rowU, out Vector4 rowV)
            {
                double3 origin = double3.zero;
                double2 p = Park(origin);
                double2 x = (Park(origin + new double3(100, 0, 0)) - p) / 100.0;
                double2 y = (Park(origin + new double3(0, 100, 0)) - p) / 100.0;
                double2 z = (Park(origin + new double3(0, 0, 100)) - p) / 100.0;
                const double size = 2.0 * MaskHalfSize;
                rowU = new Vector4((float)(x.x/size), (float)(y.x/size), (float)(z.x/size), (float)(p.x/size + .5));
                rowV = new Vector4((float)(x.y/size), (float)(y.y/size), (float)(z.y/size), (float)(p.y/size + .5));
            }
        }

        private static Vector2[] Box(float u0, float u1, float v0, float v1) => new[]
        {
            new Vector2(u0, v0), new Vector2(u1, v0), new Vector2(u1, v1), new Vector2(u0, v1)
        };

        private static readonly Vector2[] Lawn = Box(-64f, 19.5f, -30f, 26.5f);
        private static readonly Vector2[][] Trees = { Box(-80f, 22f, 38f, 61f), Box(-80f, 22f, -60f, -37.5f) };
        private static readonly Vector2[][] Beds = { Box(-66f, 16f, 31.5f, 36.5f), Box(-66f, 16f, -40.5f, -35.5f) };
        private static readonly Vector2[][] BedCrossings =
        {
            Box(-46.7f, -43.3f, 31.5f, 36.5f), Box(-13.7f, -10.3f, 31.5f, 36.5f), Box(10.3f, 13.7f, 31.5f, 36.5f),
            Box(-46.7f, -43.3f, -40.5f, -35.5f), Box(-13.7f, -10.3f, -40.5f, -35.5f), Box(10.3f, 13.7f, -40.5f, -35.5f)
        };
        private static readonly Vector2[] Carousel = Box(-47, -37, -51, -40);
        private static readonly Vector2[][] Protected =
        {
            Box(24, 112, -112, 112), Box(-112, -101, -112, 112),
            Box(-98, -75, -13, 15), Box(-84, -60, -16, 16), Carousel,
            Box(-112, 112, 67, 112), Box(-112, 112, -112, -64)
        };

        // Terrain cut only, in (uMin, uMax, vMin, vMax) order.
        private static readonly Vector4[] RemovalRects =
        {
            new Vector4(-80f, 22f, 25.5f, 65f),
            new Vector4(-80f, 22f, -62f, -31.5f)
        };

        private static float SignedDistance(Vector2 p, Vector2[] polygon)
        {
            bool inside = false;
            float nearest = float.MaxValue;
            Vector2 a = polygon[polygon.Length - 1];
            foreach (Vector2 b in polygon)
            {
                Vector2 edge = b - a;
                float t = Mathf.Clamp01(Vector2.Dot(p - a, edge) / edge.sqrMagnitude);
                nearest = Mathf.Min(nearest, (p - a - t * edge).sqrMagnitude);
                if ((a.y > p.y) != (b.y > p.y) && p.x < a.x + (p.y - a.y) * edge.x / edge.y)
                    inside = !inside;
                a = b;
            }
            return (inside ? 1f : -1f) * Mathf.Sqrt(nearest);
        }

        private static float Inside(Vector2 p, Vector2[][] regions)
        {
            float d = float.MinValue;
            foreach (var polygon in regions) d = Mathf.Max(d, SignedDistance(p, polygon));
            return d;
        }

        private static float Clearance(Vector2 p) => Mathf.Min(SiteRadius - p.magnitude,
            Mathf.Min(Vector2.Distance(p, new Vector2(-86.5f, .74f)) - 6.5f, -Inside(p, Protected)));

        private static bool CanPlace(Vector2 p, float footprintRadius, PlantKind kind)
        {
            if (Clearance(p) < Safety + footprintRadius) return false;
            if (kind == PlantKind.Tree) return Inside(p, Trees) >= footprintRadius;
            float lawn = SignedDistance(p, Lawn);
            if (kind == PlantKind.Grass) return lawn >= footprintRadius;
            return -lawn >= footprintRadius && Inside(p, Beds) >= footprintRadius
                && -Inside(p, BedCrossings) >= Safety + footprintRadius;
        }

        internal readonly struct GroundPlane
        {
            internal readonly float A, B, C;
            internal GroundPlane(float a, float b, float c) { A = a; B = b; C = c; }
            internal float EvalGroundY(float x, float z) => A * x + B * z + C;
            internal Vector3 Normal => new Vector3(-A, 1, -B).normalized;
        }

        private static float Median(List<float> values)
        {
            values.Sort();
            return .5f * (values[values.Count / 2] + values[(values.Count - 1) / 2]);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool SolvePlane(List<Vector3> samples, out GroundPlane plane)
        {
            plane = default;
            if (samples.Count < 3) return false;
            double x = 0, y = 0, z = 0;
            foreach (var p in samples) { x += p.x; y += p.y; z += p.z; }
            x /= samples.Count; y /= samples.Count; z /= samples.Count;
            double xx = 0, zz = 0, xz = 0, xy = 0, zy = 0;
            foreach (var p in samples)
            {
                double dx = p.x - x, dy = p.y - y, dz = p.z - z;
                xx += dx * dx; zz += dz * dz; xz += dx * dz; xy += dx * dy; zy += dz * dy;
            }
            double det = xx * zz - xz * xz;
            if (det <= 1e-6 * xx * zz) return false;
            double a = (xy * zz - zy * xz) / det, b = (zy * xx - xy * xz) / det;
            plane = new GroundPlane((float)a, (float)b, (float)(y - a * x - b * z));
            return Finite(plane.A) && Finite(plane.B) && Finite(plane.C);
        }

        private static bool Supported(List<Vector3> points, int minimum)
        {
            if (points.Count < minimum) return false;
            var bounds = new Bounds(points[0], Vector3.zero);
            foreach (var p in points) bounds.Encapsulate(p);
            return bounds.size.x >= 24f && bounds.size.z >= 24f;
        }

        private bool SampleLawn(int u, int v, out Vector3 point)
        {
            point = _frame.World(u, v, 0);
            if (SignedDistance(new Vector2(u, v), Lawn) <= 0 || !Finite(point.x) || !Finite(point.z) ||
                !WorldTiles.GroundAt(point.x, point.z, out float y, out Vector3 normal,
                    WorldTiles.RefinedTileSpan, mainOnly: true) || !Finite(y) || !Finite(normal.y) || normal.y < .85f)
                return false;
            point.y = y;
            return true;
        }

        internal bool TryProvisionalGround(out float ground)
        {
            bool found = SampleLawn(0, 0, out var point) || SampleLawn(-24, 1, out point) ||
                SampleLawn(-44, 12, out point);
            ground = point.y;
            return found;
        }

        private bool TryFitGround(WorldTiles tiles, out GroundPlane plane)
        {
            plane = default;
            if (!tiles.IsGreeneryGroundCandidate) return false;
            if (!_fitting) Debug.Log("Greenery: starting ground fit");
            _fitting = true;
            var lawn = new List<Vector3>(30);
            var heights = new List<float>(30);
            // Only lawn anchors until the promenade clearances have been independently registered.
            foreach (int u in new[] { -60, -44, -28, -12, 4, 16 })
            foreach (int v in new[] { -24, -12, 0, 12, 24 })
            {
                if (!SampleLawn(u, v, out var point)) continue;
                lawn.Add(point);
                heights.Add(point.y);
            }
            AnchorHits = lawn.Count;
            if (!Supported(lawn, 12) || !SolvePlane(lawn, out _)) return false;
            float center = Median(heights);
            void LogFit(GroundPlane result, int inliers) => Debug.Log(FormattableString.Invariant(
                $"Greenery: ground fit complete plane=({result.A:F5},{result.B:F5},{result.C:F3}) anchors={AnchorHits} inliers={inliers} minY={heights[0]:F3} maxY={heights[heights.Count - 1]:F3}"));
            var samples = lawn.FindAll(p => Mathf.Abs(p.y - center) <= 2.5f);
            if (SolvePlane(samples, out var first))
            {
                float Residual(Vector3 p) => Mathf.Abs(p.y - first.EvalGroundY(p.x, p.z));
                float limit = Mathf.Clamp(3f * 1.4826f * Median(samples.ConvertAll(Residual)), .20f, .60f);
                samples.Sort((a, b) => Residual(a).CompareTo(Residual(b)));
                int keep = samples.Count * 4 / 5;
                samples.RemoveRange(keep, samples.Count - keep);
                samples.RemoveAll(p => Residual(p) > limit);
                if (Supported(samples, 16) && SolvePlane(samples, out var fit) &&
                    fit.A * fit.A + fit.B * fit.B <= .12f * .12f)
                {
                    double squared = 0;
                    foreach (var p in samples)
                    {
                        double d = p.y - fit.EvalGroundY(p.x, p.z);
                        squared += d * d;
                    }
                    if (squared <= .23 * .23 * samples.Count)
                    {
                        plane = fit;
                        LogFit(plane, samples.Count);
                        return true;
                    }
                }
            }
            int trim = (heights.Count - 1) / 10;
            if (heights[heights.Count - 1 - trim] - heights[trim] > .35f) return false;
            plane = new GroundPlane(0, 0, center);
            LogFit(plane, heights.Count - 2 * trim);
            return true;
        }

        private ParkFrame _frame;
        private GroundPlane _plane;
        private Vector3 _center;
        private int _revision;
        private const float GroundSettleSeconds = 0.75f;
        private float _load, _nextFitAt;
        private bool _refitPending;
        private bool _shutdown, _fitting, _modelsUnavailable;
        private Mesh _patch;
        private Material _opaque, _treeLeaves, _shrubLeaves, _soil;
        private Texture2D _mask, _treeTexture, _shrubTexture;
        private readonly Mesh[] _models = new Mesh[10];
        private readonly float[] _radii = new float[10];

        internal float EvalGroundY(float x, float z) => _plane.EvalGroundY(x, z);

        internal Vector3 ParkWorld(float u, float v)
        {
            Vector3 p = _frame.World(u, v, 0);
            p.y = EvalGroundY(p.x, p.z);
            return p;
        }

        internal bool IntersectsSite(Bounds bounds)
        {
            if (!AtSite || Mathf.Max(bounds.size.x, bounds.size.z) > WorldTiles.RefinedTileSpan) return false;
            Vector3 p = _center;
            p.y = bounds.center.y;
            return bounds.SqrDistance(p) <= SiteRadius * SiteRadius;
        }

        private void Awake()
        {
            Debug.Log("Greenery: awake");
            Instance = this;
            Shader.SetGlobalFloat("_GreeneryMode", 0);
            Camera.onPreCull += Draw;
        }

        private void Update()
        {
            if (_shutdown) return;
            var tiles = WorldTiles.Instance;
            var geo = tiles ? tiles.Georeference : null;
            if (!geo || HomeMenu.Open || tiles.IsMoon || ResearchTileCacheHost.Enabled ||
                !SystemInfo.supportsInstancing || Math.Abs(geo.latitude - AnchorLat) > .002 ||
                Math.Abs(geo.longitude - AnchorLon) > .002)
            {
                LeaveSite();
                return;
            }
            if (!_frame.Matches(geo))
            {
                InvalidateGround();
                _frame = new ParkFrame(geo);
                _center = _frame.World(0, 0, 0);
                bool wasAtSite = AtSite;
                AtSite = _frame.Park(geo.transform.position).magnitude <= SiteRadius;
                if (AtSite && !wasAtSite) Debug.Log("Greenery: entering Bryant Park");
                if (!AtSite)
                {
                    Available = _fitting = _modelsUnavailable = false;
                    SetMode(GreeneryMode.Original);
                }
            }
            if (!AtSite || _modelsUnavailable) return;
            Available = tiles.Tileset && tiles.Tileset.isActiveAndEnabled && !tiles.Tileset.suspendUpdate &&
                !tiles.Releasing && !tiles.PlaceLoadPending && !tiles.SnapshotHoldingGround &&
                !(Link.Instance && Link.Instance.PortalTeleportPending);
            if (_load != tiles.LoadStartedAt || !Available)
            {
                _load = tiles.LoadStartedAt;
                InvalidateGround();
            }
            if (_revision != tiles.GreeneryGeometryRevision)
            {
                _revision = tiles.GreeneryGeometryRevision;
                _nextFitAt = Time.unscaledTime + GroundSettleSeconds;
                if (GroundReady) _refitPending = true;
            }
            if (!Available || (GroundReady && !_refitPending) || Time.unscaledTime < _nextFitAt) return;
            if (!TryFitGround(tiles, out var nextPlane))
            {
                _nextFitAt = Time.unscaledTime + 1f;
                return;
            }
            _fitting = _refitPending = false;
            if (GroundReady)
            {
                bool changed = Mathf.Abs(nextPlane.A - _plane.A) > 1e-4f ||
                    Mathf.Abs(nextPlane.B - _plane.B) > 1e-4f || Mathf.Abs(nextPlane.C - _plane.C) > 0.05f;
                if (!changed) return;
                ClearInstancesAndPatch();
            }
            _plane = nextPlane;
            if (!_opaque && !BuildModels())
            {
                _modelsUnavailable = true;
                Available = false;
                SetMode(GreeneryMode.Original);
                return;
            }
            BuildInstances();
            if (!_mask) BuildMask();
            BuildPatch();
            GroundReady = true;
            FitRevision++;
            PublishGlobals();
        }

        private void LeaveSite()
        {
            if (AtSite || GroundReady || Available) InvalidateGround();
            AtSite = Available = false;
            _fitting = _modelsUnavailable = false;
            SetMode(GreeneryMode.Original);
            _frame = default;
        }

        internal void PrepareForTour()
        {
            SetMode(GreeneryMode.Original);
            // Start the normal settlement path immediately, before the first provisional pose.
            Update();
        }

        private void InvalidateGround()
        {
            Shader.SetGlobalFloat("_GreeneryMode", 0);
            _nextFitAt = Time.unscaledTime + GroundSettleSeconds;
            GroundReady = _refitPending = false;
            AnchorHits = 0;
            ClearInstancesAndPatch();
        }

        private void ClearInstancesAndPatch()
        {
            _batches.Clear();
            _crowns.Clear();
            _shrubs.Clear();
            if (_patch) Destroy(_patch);
            _patch = null;
        }

        internal void SetMode(GreeneryMode mode)
        {
            if (_shutdown || Mode == mode || (mode != GreeneryMode.Original && !Available)) return;
            Mode = mode;
            Debug.Log(ViewerKey.Mask($"Greenery: mode={mode}"));
            PublishGlobals();
        }

        private void PublishGlobals()
        {
            if (!GroundReady) { Shader.SetGlobalFloat("_GreeneryMode", 0); return; }
            _frame.MaskRows(out var u, out var v);
            Shader.SetGlobalTexture("_GreeneryMaskTex", _mask);
            Shader.SetGlobalVector("_GreeneryMaskU", u);
            Shader.SetGlobalVector("_GreeneryMaskV", v);
            Shader.SetGlobalVectorArray("_GreeneryRemovalRects", RemovalRects);
            Shader.SetGlobalVector("_GreeneryCarouselKeep",
                new Vector4(Carousel[0].x, Carousel[2].x, Carousel[0].y, Carousel[2].y));
            Shader.SetGlobalVector("_GreeneryGroundPlane", new Vector4(_plane.A, _plane.B, _plane.C, 1));
            Shader.SetGlobalFloat("_GreeneryMode", (float)Mode);
        }

        private sealed class Batch
        {
            internal readonly Matrix4x4[] Matrices = new Matrix4x4[BatchSize];
            internal readonly Vector4[] Tints = new Vector4[BatchSize];
            internal readonly MaterialPropertyBlock Props = new MaterialPropertyBlock();
            internal readonly int Model;
            internal int Count;
            internal Batch(int model) => Model = model;
        }

        private readonly List<Batch> _batches = new List<Batch>();
        private readonly List<(Vector2 Center, float Radius)> _crowns = new List<(Vector2, float)>();
        private readonly List<Vector2> _shrubs = new List<Vector2>();
        internal static readonly Vector2 Hero = new Vector2(-24f, 24f);
        internal const float OrbitInspectionRadius = 10.5f;

        private bool BuildModels()
        {
            Debug.Log("Greenery: building models");
            var instanced = Resources.Load<Material>("GreeneryPlantInstanced");
            if (!instanced) Debug.LogWarning("Greenery: missing GreeneryPlantInstanced material, trying Shader.Find");
            var shader = instanced ? instanced.shader : Shader.Find("Liftoff/GreeneryPlant");
            var patchShader = Shader.Find("Liftoff/GreeneryPatch");
            if (!shader || !shader.isSupported || !patchShader || !patchShader.isSupported ||
                !EnvironmentController.Instance || !EnvironmentController.Instance.TerrainMaterial)
            {
                Debug.LogWarning("Greenery: plant, patch or terrain shader missing or unsupported");
                return false;
            }
            for (int i = 0; i < _models.Length; i++)
            {
                Mesh mesh = _models[i] = i < 4 ? GreeneryMeshes.BuildTree(TreeSeed + i) :
                    i < 7 ? GreeneryMeshes.BuildShrub(ShrubSeed + i - 4) : GreeneryMeshes.BuildGrass(GrassSeed + i - 7);
                foreach (var v in mesh.vertices)
                    _radii[i] = Mathf.Max(_radii[i], new Vector2(v.x, v.z).magnitude);
            }
            Material PlantMaterial() => instanced
                ? new Material(instanced) { enableInstancing = true }
                : new Material(shader) { enableInstancing = true };
            _opaque = PlantMaterial();
            _treeTexture = GreeneryMeshes.BuildCutout(TreeSeed, true);
            _shrubTexture = GreeneryMeshes.BuildCutout(ShrubSeed, false);
            _treeLeaves = PlantMaterial();
            _treeLeaves.mainTexture = _treeTexture;
            _shrubLeaves = PlantMaterial();
            _shrubLeaves.mainTexture = _shrubTexture;
            _treeLeaves.SetFloat("_Cutoff", 0.45f);
            _shrubLeaves.SetFloat("_Cutoff", 0.45f);
            _soil = new Material(patchShader);
            return true;
        }

        internal bool OrbitIsClear()
        {
            foreach (var crown in _crowns)
                if (Mathf.Abs(Vector2.Distance(crown.Center, Hero) - OrbitInspectionRadius) <= crown.Radius + .3f)
                    return false;
            return true;
        }

        private void BuildInstances()
        {
            var random = new System.Random(LayoutSeed);
            float Range(float min, float max) => Mathf.Lerp(min, max, (float)random.NextDouble());
            var current = new Batch[_models.Length];
            int candidate = 0, grass = 0;
            Quaternion slope = Quaternion.FromToRotation(Vector3.up, _plane.Normal);
            void Place(Vector2 p, PlantKind kind)
            {
                bool tree = kind == PlantKind.Tree, shrub = kind == PlantKind.Shrub;
                int model = tree ? candidate % 4 : (shrub ? 4 : 7) + candidate % 3;
                candidate++;
                float desiredHeight = tree ? Range(13f, 17f) : shrub ? Range(.8f, 1.8f) : Range(.16f, .30f);
                float modelHeight = tree ? 14f : shrub ? 1.25f : .23f;
                float sink = shrub ? 0.05f : 0f;
                float skirt = tree ? .25f : shrub ? .20f : .04f;
                float scale = (desiredHeight + sink + skirt) / (modelHeight + skirt);
                float width = tree ? Range(4.8f, 6f) / _radii[model]
                    : shrub ? Range(.6f, 1f) / _radii[model] : Range(.95f, 1.17f);
                var yaw = Quaternion.Euler(0, Range(0, 360), 0);
                float radius = _radii[model] * width;
                if (!tree && !shrub) radius += _models[model].bounds.size.y * scale * .12f;
                if (!CanPlace(p, radius, kind)) return;
                if (tree)
                {
                    // Leave the same inspection corridor in the layout during flight and the tour.
                    if (_crowns.Count >= MaxTrees || Mathf.Abs(Vector2.Distance(p, Hero) - OrbitInspectionRadius) <= radius + .3f) return;
                    _crowns.Add((p, radius));
                }
                else if (shrub)
                {
                    if (_shrubs.Count >= MaxShrubs) return;
                    _shrubs.Add(p);
                }
                else if (grass >= MaxGrass) return;
                else grass++;

                Vector3 position = ParkWorld(p.x, p.y);
                position.y -= sink + skirt * (1f - scale);
                Batch batch = current[model];
                if (batch == null || batch.Count == BatchSize)
                {
                    current[model] = batch = new Batch(model);
                    _batches.Add(batch);
                }
                batch.Matrices[batch.Count] = Matrix4x4.TRS(position, tree || shrub ? yaw : slope * yaw,
                    new Vector3(width, scale, width));
                Color tint;
                if (shrub)
                {
                    tint = Color.Lerp(new Color(.95f, 1.02f, .93f), new Color(1.07f, 1.00f, .85f), Range(0f, 1f));
                    tint *= Range(.93f, 1.07f);
                    tint.a = 1f;
                }
                else tint = new Color(Range(.9f, 1.1f), Range(.9f, 1.1f), Range(.9f, 1.1f));
                batch.Tints[batch.Count++] = tint;
            }

            void TreeRow(float start, float v)
            {
                for (int i = 0; i < 9; i++)
                    Place(new Vector2(start + 10.5f * i + Range(-.35f, .35f), v + Range(-.35f, .35f)), PlantKind.Tree);
            }
            TreeRow(-72f, 44.5f);
            TreeRow(-68.5f, 53.5f);
            TreeRow(-72f, -44f);
            TreeRow(-68.5f, -53f);

            void Border(float inner, float outer)
            {
                for (int row = 0; row < 2; row++)
                for (float u = -64.5f + .7f * row; u <= 14.5f; u += 1.4f)
                    Place(new Vector2(u + Range(-.45f, .45f), (row == 0 ? inner : outer) + Range(-.45f, .45f)),
                        PlantKind.Shrub);
            }
            Border(33.05f, 34.95f);
            Border(-39f, -37f);

            const float heroLeft = -38f, heroRight = -10f, heroBottom = 20f, heroTop = 26.5f;
            for (float v = heroBottom; v <= heroTop; v += .52f)
            for (float u = heroLeft; u <= heroRight; u += .52f)
                Place(new Vector2(u + Range(-.16f, .16f), v + Range(-.16f, .16f)), PlantKind.Grass);

            // Cover the near half first, then distribute the remaining budget across the far half.
            var far = new List<Vector2>();
            int nearLimit = grass + 4000;
            for (float v = Lawn[2].y - .45f; v > Lawn[0].y; v -= .9f)
            for (float u = Lawn[0].x + .45f; u < Lawn[2].x; u += .9f)
            {
                var p = new Vector2(u + Range(-.31f, .31f), v + Range(-.31f, .31f));
                if (p.x >= heroLeft && p.x <= heroRight && p.y >= heroBottom && p.y <= heroTop) continue;
                if (grass < nearLimit) Place(p, PlantKind.Grass);
                else far.Add(p);
            }
            for (int i = far.Count - 1; i >= 0 && grass < MaxGrass; i--)
            {
                int pick = random.Next(i + 1);
                Place(far[pick], PlantKind.Grass);
                far[pick] = far[i];
            }
            foreach (Batch batch in _batches) batch.Props.SetVectorArray("_PlantTint", batch.Tints);
        }

        private static float Feather(float d) => Mathf.SmoothStep(0, 1, d / .75f);

        private static Color Coverage(Vector2 p)
        {
            if (p.sqrMagnitude > SiteRadius * SiteRadius) return new Color(0, 0, 0, 1);
            float lawn = SignedDistance(p, Lawn);
            float beds = Inside(p, Beds);
            float tree = Feather(Mathf.Min(Inside(p, Trees), -beds));
            float bed = Feather(Mathf.Min(Mathf.Min(-lawn, beds), -Inside(p, BedCrossings) - Safety));
            float turf = Feather(lawn - Pitch);
            if (tree == 0 && bed == 0 && turf == 0) return new Color(0, 0, 0, 1);
            float safe = Feather(Clearance(p) - Safety);
            return new Color(tree * safe, bed * safe, turf * safe, 1);
        }

        private static Vector2 Texel(int i, int j) =>
            new Vector2((i + .5f) * Pitch - MaskHalfSize, (j + .5f) * Pitch - MaskHalfSize);

        private void BuildMask()
        {
            var pixels = new Color32[MaskSize * MaskSize];
            for (int j = 0; j < MaskSize; j++)
            for (int i = 0; i < MaskSize; i++)
                pixels[j * MaskSize + i] = Coverage(Texel(i, j));

            void Contact(Vector2 center, float strength, float sigma)
            {
                int x = (int)((center.x + MaskHalfSize) / Pitch), y = (int)((center.y + MaskHalfSize) / Pitch);
                int n = Mathf.CeilToInt(4 * sigma / Pitch);
                for (int j = Mathf.Max(0, y-n); j <= Mathf.Min(MaskSize-1, y+n); j++)
                for (int i = Mathf.Max(0, x-n); i <= Mathf.Min(MaskSize-1, x+n); i++)
                {
                    int k = j * MaskSize + i;
                    Color c = pixels[k];
                    float d2 = (Texel(i, j) - center).sqrMagnitude;
                    c.a = Mathf.Min(c.a, 1f - Mathf.Max(c.r, c.g) * strength * Mathf.Exp(-d2 / (2 * sigma * sigma)));
                    pixels[k] = c;
                }
            }
            foreach (var tree in _crowns) Contact(tree.Center, .48f, 1.10f);
            foreach (var shrub in _shrubs) Contact(shrub, .30f, .60f);
            _mask = new Texture2D(MaskSize, MaskSize, TextureFormat.RGBA32, false, true)
            {
                name = "BryantParkGreeneryMask", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            _mask.SetPixels32(pixels);
            _mask.Apply(false, true);
        }

        // Oblique rays through a removed crown can hit the floor well beyond the cut.
        private const float PatchMinU = -95f, PatchMaxU = 52f, PatchMinV = -79f, PatchMaxV = 85f;
        private const float PatchTopOffset = -.14f, PatchBottomOffset = -2f;

        private void BuildPatch()
        {
            var points = new[]
            {
                ParkWorld(PatchMinU, PatchMinV), ParkWorld(PatchMinU, PatchMaxV),
                ParkWorld(PatchMaxU, PatchMaxV), ParkWorld(PatchMaxU, PatchMinV)
            };
            var uv = new Vector2[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                points[i].y += PatchTopOffset;
                uv[i] = _frame.Park(points[i]) / (2 * MaskHalfSize) + Vector2.one * .5f;
            }
            _patch = GreeneryMeshes.BuildPatch(points, uv, PatchTopOffset - PatchBottomOffset);
        }

        private void Draw(Camera camera)
        {
            if (_shutdown || !GroundReady || Mode == GreeneryMode.Original || camera != Camera.main) return;
            if (Mode == GreeneryMode.Flatten || Mode == GreeneryMode.Clip)
                Graphics.DrawMesh(_patch, Matrix4x4.identity, _soil, 0, camera, 0, null, ShadowCastingMode.Off,
                    false, null, LightProbeUsage.Off);
            foreach (Batch batch in _batches)
            {
                Mesh mesh = _models[batch.Model];
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    Material material = sub == 0 ? _opaque : batch.Model < 4 ? _treeLeaves : _shrubLeaves;
                    Graphics.DrawMeshInstanced(mesh, sub, material, batch.Matrices, batch.Count, batch.Props,
                        ShadowCastingMode.Off, false, 0, camera, LightProbeUsage.Off);
                }
            }
        }

        internal void Shutdown()
        {
            if (_shutdown) return;
            _shutdown = true;
            Camera.onPreCull -= Draw;
            InvalidateGround();
            Shader.SetGlobalTexture("_GreeneryMaskTex", null);
            Shader.SetGlobalVector("_GreeneryGroundPlane", Vector4.zero);
            foreach (var mesh in _models) if (mesh) Destroy(mesh);
            if (_opaque) Destroy(_opaque);
            if (_treeLeaves) Destroy(_treeLeaves);
            if (_shrubLeaves) Destroy(_shrubLeaves);
            if (_soil) Destroy(_soil);
            if (_treeTexture) Destroy(_treeTexture);
            if (_shrubTexture) Destroy(_shrubTexture);
            if (_mask) Destroy(_mask);
            if (Instance == this) Instance = null;
        }

        private void OnDestroy() => Shutdown();
    }
}
