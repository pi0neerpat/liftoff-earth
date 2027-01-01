using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LiftoffPassthru
{
    internal readonly struct ArenaBuilding
    {
        internal readonly float HeightM, BaseDemM;
        internal readonly ushort StyleSeed;
        internal readonly Vector2[] Vertices;

        internal ArenaBuilding(float height, float bottom, ushort seed, Vector2[] vertices) =>
            (HeightM, BaseDemM, StyleSeed, Vertices) = (height, bottom, seed, vertices);
    }

    internal sealed class ArenaBuildings
    {
        private static Material _sharedMaterial;
        private static Texture2D _sharedFacadeTex, _sharedRoofTex;
        private static int _sharedRefCount;
        private static readonly Dictionary<RegionGreenery, ArenaBuildings> LocalBuildings =
            new Dictionary<RegionGreenery, ArenaBuildings>();
        private readonly RegionGreenery _localOwner;
        private readonly ArenaRoads _tileRoads;
        private readonly bool _ownsMeshes;
        private bool _disposed;
        private readonly List<(Mesh mesh, Bounds bounds)> _chunks = new List<(Mesh, Bounds)>(4);

        internal ArenaBuildings(RegionGreenery owner, ArenaBuilding[] buildings,
            System.Func<float, float, float> sampleDem = null)
        {
            if (sampleDem == null && owner != null)
            {
                _localOwner = owner;
                sampleDem = owner.SampleArenaDem;
            }
            else _tileRoads = sampleDem?.Target as ArenaRoads;
            var chunks = new Chunk[4];
            foreach (var building in buildings)
            {
                Vector2 center = Vector2.zero;
                foreach (var p in building.Vertices) center += p;
                int index = (center.x < 0 ? 0 : 1) + (center.y < 0 ? 0 : 2);
                (chunks[index] ??= new Chunk()).Add(sampleDem, building);
            }
            _ownsMeshes = owner == null;
            _sharedRefCount++;
            try
            {
                foreach (var chunk in chunks)
                {
                    if (chunk == null || chunk.Indices.Count == 0) continue;
                    var mesh = _ownsMeshes ? chunk.Build() : owner.Own(chunk.Build());
                    _chunks.Add((mesh, mesh.bounds));
                }

                // Tile unload destroys owned meshes. Only the last user releases the shared textures.
                if (!_sharedMaterial || !_sharedFacadeTex || !_sharedRoofTex)
                {
                    if (!_sharedMaterial)
                    {
                        var shader = Shader.Find("Liftoff/ArenaBuilding");
                        if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing arena building shader");
                        _sharedMaterial = new Material(shader);
                    }
                    if (!_sharedFacadeTex) _sharedFacadeTex = BuildTexture(false);
                    if (!_sharedRoofTex) _sharedRoofTex = BuildTexture(true);
                    _sharedMaterial.mainTexture = _sharedFacadeTex;
                    _sharedMaterial.SetTexture("_RoofTex", _sharedRoofTex);
                }
                // Both unload paths dispose roads. Streamed tiles supply RoadMesh.SampleDem.
                if (_tileRoads != null) _tileRoads.Buildings = this;
                if (_localOwner != null)
                {
                    if (LocalBuildings.TryGetValue(_localOwner, out var prev) && prev != this) prev.Dispose();
                    LocalBuildings[_localOwner] = this;
                }
            }
            catch
            {
                _sharedRefCount--;
                ReleaseAssets();
                throw;
            }
        }

        internal static void DisposeLocal(RegionGreenery owner)
        {
            if (LocalBuildings.TryGetValue(owner, out var buildings)) buildings.Dispose();
        }

        internal void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_tileRoads?.Buildings == this) _tileRoads.Buildings = null;
            if (!ReferenceEquals(_localOwner, null) && LocalBuildings.TryGetValue(_localOwner, out var current) && current == this)
                LocalBuildings.Remove(_localOwner);
            _sharedRefCount--;
            ReleaseAssets();
        }

        private void ReleaseAssets()
        {
            if (_ownsMeshes)
                foreach (var chunk in _chunks) UnityEngine.Object.Destroy(chunk.mesh);
            if (_sharedRefCount != 0) return;
            UnityEngine.Object.Destroy(_sharedMaterial);
            UnityEngine.Object.Destroy(_sharedFacadeTex);
            UnityEngine.Object.Destroy(_sharedRoofTex);
            _sharedMaterial = null;
            _sharedFacadeTex = _sharedRoofTex = null;
        }

        internal int Draw(Matrix4x4 fitted, Camera camera, Vector4 light)
        {
            if (_disposed || !_sharedMaterial) return 0;
            _sharedMaterial.SetVector("_SunDir", light);
            bool shadows = ArenaDebugConfig.ShadowQualityLevel > 0;
            foreach (var (mesh, bounds) in _chunks)
            {
                var worldBounds = shadows && camera ? ProjectBounds(fitted, bounds) : default;
                bool castShadow = shadows && (!camera || worldBounds.SqrDistance(camera.transform.position) <= 160f * 160f);
                Graphics.DrawMesh(mesh, fitted, _sharedMaterial, 0, camera, 0, null,
                    castShadow ? ShadowCastingMode.On : ShadowCastingMode.Off, shadows, null, LightProbeUsage.Off);
            }
            return _chunks.Count;
        }

        private static Bounds ProjectBounds(Matrix4x4 fitted, Bounds bounds)
        {
            Vector3 e = bounds.extents;
            var extent = new Vector3(
                Mathf.Abs(fitted.m00) * e.x + Mathf.Abs(fitted.m01) * e.y + Mathf.Abs(fitted.m02) * e.z,
                Mathf.Abs(fitted.m10) * e.x + Mathf.Abs(fitted.m11) * e.y + Mathf.Abs(fitted.m12) * e.z,
                Mathf.Abs(fitted.m20) * e.x + Mathf.Abs(fitted.m21) * e.y + Mathf.Abs(fitted.m22) * e.z);
            return new Bounds(fitted.MultiplyPoint3x4(bounds.center), 2 * extent);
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

        private sealed class Chunk
        {
            private readonly List<Vector3> _vertices = new List<Vector3>(), _normals = new List<Vector3>();
            private readonly List<Vector2> _uv = new List<Vector2>(), _style = new List<Vector2>();
            private readonly List<Color32> _colors = new List<Color32>();
            private readonly List<int> _ring = new List<int>(), _cap = new List<int>();
            internal readonly List<int> Indices = new List<int>();

            private int _styleIndex;

            private void Vertex(Vector2 p, float y, Vector3 normal, Vector2 uv, byte ao, int mode)
            {
                _vertices.Add(new Vector3(p.x, y, p.y));
                _normals.Add(normal);
                _uv.Add(uv);
                _style.Add(new Vector2(_styleIndex, mode));
                var color = mode == 2 ? Trim[_styleIndex] : Paint[_styleIndex];
                color.a = ao;
                _colors.Add(color);
            }

            private void Quad()
            {
                int a = _vertices.Count - 4;
                Indices.Add(a); Indices.Add(a + 1); Indices.Add(a + 2);
                Indices.Add(a); Indices.Add(a + 2); Indices.Add(a + 3);
            }

            private void Wall(Vector2 a, Vector2 b, float bottom, float top, int mode, byte low, byte high,
                float u = 0f, float width = 0f, float story = 0f, float endStory = 1f)
            {
                Vector2 edge = b - a;
                var normal = new Vector3(edge.y, 0, -edge.x).normalized;
                Vertex(a, bottom, normal, new Vector2(u, story), low, mode);
                Vertex(a, top, normal, new Vector2(u, endStory), high, mode);
                Vertex(b, top, normal, new Vector2(u + width, endStory), high, mode);
                Vertex(b, bottom, normal, new Vector2(u + width, story), low, mode);
                Quad();
            }

            // Points run counterclockwise in east/north. Reverse for an upward-facing cap.
            private void Cap(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float y, int mode, byte ao,
                bool underside = false, bool glass = false)
            {
                var normal = underside ? Vector3.down : Vector3.up;
                var uv = glass ? Vector2.one : Vector2.up;
                Vertex(a, y, normal, uv, ao, mode);
                Vertex(underside ? b : d, y, normal, uv, ao, mode);
                Vertex(c, y, normal, uv, ao, mode);
                Vertex(underside ? d : b, y, normal, uv, ao, mode);
                Quad();
            }

            private static Vector2 Offset(Vector2[] v, int i, float width)
            {
                Vector2 a = v[i] - v[(i + v.Length - 1) % v.Length], b = v[(i + 1) % v.Length] - v[i];
                Vector2 sum = a.normalized + b.normalized;
                Vector2 offset = new Vector2(sum.y, -sum.x) * (width / Mathf.Max(.5f, .5f * sum.sqrMagnitude));
                // Limit the miter along short returns so adjacent corners cannot cross.
                float run = Mathf.Max(Mathf.Abs(Vector2.Dot(a.normalized, offset)), Mathf.Abs(Vector2.Dot(b.normalized, offset)));
                float limit = 0.49f * Mathf.Min(a.magnitude, b.magnitude);
                return v[i] + (run > limit ? offset * (limit / run) : offset);
            }

            private void Projection(Vector2 a, Vector2 b, Vector2 shift, float bottom, float top, float upperStories = 0f)
            {
                Vector2 c = a + shift, d = b + shift;
                bool bay = upperStories > 0f;
                int mode = bay ? 0 : 2;
                float story = bay ? 1f : 0f, end = story + (bay ? upperStories : 1f);
                // Cheeks use a narrow strip of siding outside the window reveals.
                Wall(a, c, bottom, top, mode, 180, 230, 0, .05f, story, end);
                Wall(c, d, bottom, top, mode, 215, 255, 1f / 3f, 1f / 3f, story, end);
                Wall(d, b, bottom, top, mode, 180, 230, 0, .05f, story, end);
                Cap(c, d, b, a, bottom, 2, 125, underside: true);
                Cap(c, d, b, a, top, 2, 255);
            }

            private void Belt(Vector2 a, Vector2 b, Vector2 outward, float y)
            {
                float low = y - 0.09f, high = y + 0.09f;
                Vector2 c = a + outward * 0.09f, d = b + outward * 0.09f;
                Cap(c, d, b, a, low, 2, 145, underside: true);
                var slope = new Vector3(outward.x, 0.5f, outward.y).normalized;
                Vertex(c, low, slope, Vector2.zero, 215, 2);
                Vertex(a, high, slope, Vector2.up, 255, 2);
                Vertex(b, high, slope, Vector2.up, 255, 2);
                Vertex(d, low, slope, Vector2.zero, 215, 2);
                Quad();

                void End(Vector2 p, Vector2 q, Vector3 normal, bool reverse)
                {
                    int k = _vertices.Count;
                    Vertex(p, low, normal, Vector2.zero, 190, 2);
                    Vertex(p, high, normal, Vector2.up, 255, 2);
                    Vertex(q, low, normal, Vector2.zero, 215, 2);
                    Indices.Add(k); Indices.Add(reverse ? k + 2 : k + 1); Indices.Add(reverse ? k + 1 : k + 2);
                }
                var left = new Vector3(outward.y, 0, -outward.x);
                End(a, c, left, false);
                End(b, d, -left, true);
            }

            internal void Add(Func<float, float, float> sampleDem, ArenaBuilding building)
            {
                var v = building.Vertices;
                if (!Triangulate(v, _ring, _cap)) return;
                float minDem = float.PositiveInfinity, maxDem = float.NegativeInfinity;
                void Sample(Vector2 p)
                {
                    float h = sampleDem?.Invoke(p.x, p.y) ?? (building.BaseDemM + 1.5f);
                    minDem = Mathf.Min(minDem, h);
                    maxDem = Mathf.Max(maxDem, h);
                }

                Vector2 min = v[0], max = v[0];
                int seed = building.StyleSeed, bayWall = -1;
                for (int k = 0; k < v.Length; k++)
                {
                    int i = (seed + k) % v.Length, j = (i + 1) % v.Length;
                    Sample(v[i]);
                    Sample((v[i] + v[j]) * 0.5f);
                    min = Vector2.Min(min, v[i]);
                    max = Vector2.Max(max, v[i]);
                    if (bayWall < 0 && Vector2.Distance(v[i], v[j]) >= 4.6f) bayWall = i;
                }
                float grade = maxDem + 0.06f;
                float foundationBottom = Mathf.Min(building.BaseDemM, minDem - 2.0f);
                float top = grade + Mathf.Max(3.6f, building.HeightM);
                float roof = top - 0.50f;
                float stories = Mathf.Max(1, Mathf.Round((roof - grade) / 3.2f));
                _styleIndex = building.StyleSeed % 8;
                int start = _vertices.Count;
                foreach (var p in v) Vertex(p, roof, Vector3.up, p / 5f, 230, 1);
                foreach (int index in _cap) Indices.Add(start + index);

                float cornice = 0.26f + (seed % 9) * 0.01f;
                for (int i = 0; i < v.Length; i++)
                {
                    int j = (i + 1) % v.Length;
                    Vector2 a = v[i], b = v[j], edge = b - a;
                    float length = edge.magnitude;
                    if (length < .001f) continue;
                    var along = edge / length;
                    var outward = new Vector2(along.y, -along.x);
                    Wall(a, b, foundationBottom, grade, 4, 118, 196, 0, length, foundationBottom - grade, 0);
                    float bays = length < 2.4f ? 1f / 3f : length < 4f ? 2f / 3f : Mathf.Round(length / 6.6f);
                    float left = length < 2.4f ? 1f / 3f : 0f;
                    if (length >= 4.0f && stories >= 2f)
                    {
                        float belt = grade + 3.25f;
                        Wall(a, b, grade, belt, 0, 255, 255, left, bays);
                        Wall(a, b, belt, roof, 0, 255, 255, left, bays, 1, stories);
                        Belt(a, b, outward, belt);
                    }
                    else if (length >= 4.0f)
                        Wall(a, b, grade, roof, 0, 255, 255, left, bays, 0, stories);
                    else
                    {
                        // Bay facets and narrow returns skip the garage and storefront atlas cells.
                        float plinthTop = roof - grade > 1.5f ? Mathf.Min(grade + 0.72f, roof - 0.5f) : grade;
                        if (plinthTop > grade)
                            Wall(a, b, grade, plinthTop, 4, 190, 232, 0, length, 0f, plinthTop - grade);
                        int mode = length < 1.1f ? 3 : 0;
                        Wall(a, b, plinthTop, roof, mode, 255, 255, left, bays, 1f, stories + 1f);
                    }

                    Vector2 outerA = Offset(v, i, cornice), outerB = Offset(v, j, cornice);
                    Vector2 innerA = Offset(v, i, -0.18f), innerB = Offset(v, j, -0.18f);
                    Cap(outerA, outerB, b, a, top - 0.52f, 2, 120, underside: true);
                    Wall(outerA, outerB, top - 0.52f, top + 0.08f, 2, 175, 255);
                    Cap(outerA, outerB, innerB, innerA, top + 0.08f, 2, 255);
                    Wall(innerB, innerA, roof, top + 0.08f, 2, 155, 220);

                    if (length >= 4.6f && stories >= 2f && i == bayWall && seed % 3 != 0)
                    {
                        int count = length >= 10f && (seed & 8) != 0 ? 2 : 1;
                        float width = 2.2f + (seed % 7) * 0.1f;
                        float low = grade + 3.35f, high = roof - 0.40f;
                        for (int bay = 0; bay < count; bay++)
                        {
                            Vector2 center = a + edge * ((bay + 0.5f) / count);
                            Vector2 l = center - along * (width / 2), r = center + along * (width / 2);
                            Vector2 depth = outward * 0.42f, pilaster = along * 0.36f;
                            Projection(l, r, depth, low, high, stories - 1);
                            Projection(l + depth, l + depth + pilaster, outward * 0.12f, low, high);
                            Projection(r + depth - pilaster, r + depth, outward * 0.12f, low, high);
                        }
                    }
                }
                Rooftops(v, min, max, roof, seed);
            }

            private static bool FitsRoof(Vector2[] v, Vector2 center, Vector2 half)
            {
                // Keep the entire expanded rectangle clear of edges, including notches between corners.
                half += Vector2.one * 0.8f;
                bool inside = false;
                for (int i = 0; i < v.Length; i++)
                {
                    Vector2 a = v[i] - center, b = v[(i + 1) % v.Length] - center, edge = b - a;
                    if ((a.y > 0) != (b.y > 0) && a.x - a.y * edge.x / edge.y > 0) inside = !inside;
                    if (Mathf.Min(a.x, b.x) > half.x || Mathf.Max(a.x, b.x) < -half.x ||
                        Mathf.Min(a.y, b.y) > half.y || Mathf.Max(a.y, b.y) < -half.y) continue;
                    if (Mathf.Abs(Cross(edge, a)) <= half.x * Mathf.Abs(edge.y) + half.y * Mathf.Abs(edge.x))
                        return false;
                }
                return inside;
            }

            private void Rooftops(Vector2[] v, Vector2 min, Vector2 max, float roof, int seed)
            {
                // A centered grid prevents overlap even when the footprint is concave.
                const float spacing = 3.2f;
                Vector2 center = (min + max) * 0.5f;
                int cols = Mathf.FloorToInt((max.x - min.x) / spacing);
                int rows = Mathf.FloorToInt((max.y - min.y) / spacing);
                int placed = 0, count = 3 + (seed & 1);
                for (int y = 0; y < rows && placed < count; y++)
                for (int x = 0; x < cols && placed < count; x++)
                {
                    Vector2 p = center + new Vector2(x - (cols - 1) * .5f, y - (rows - 1) * .5f) * spacing;
                    int kind = (placed + seed / 8) % count;
                    bool penthouse = kind == 0, skylight = kind == 1;
                    Vector2 half = penthouse ? new Vector2(1.3f, 1.1f) : new Vector2(.95f, .72f);
                    if (!FitsRoof(v, p, half)) continue;
                    float height = penthouse ? 1.8f + (seed % 7) * .1f : skylight ? 0.35f : 0.85f + (seed % 5) * .1f;
                    float top = roof + height;
                    Vector2 a = p - half, c = p + half, b = new Vector2(c.x, a.y), d = new Vector2(a.x, c.y);
                    int mode = penthouse ? 3 : skylight ? 2 : 5;
                    Wall(a, b, roof, top, mode, 165, 245);
                    Wall(b, c, roof, top, mode, 165, 245);
                    Wall(c, d, roof, top, mode, 165, 245);
                    Wall(d, a, roof, top, mode, 165, 245);
                    Cap(a, b, c, d, top, penthouse ? 2 : 5, 255, glass: skylight);
                    placed++;
                }
            }

            internal Mesh Build()
            {
                var mesh = new Mesh { name = "Arena buildings", indexFormat = IndexFormat.UInt32 };
                mesh.SetVertices(_vertices);
                mesh.SetNormals(_normals);
                mesh.SetColors(_colors);
                mesh.SetUVs(0, _uv);
                mesh.SetUVs(1, _style);
                mesh.SetTriangles(Indices, 0, false);
                mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }

        // Cream, sage, coastal slate, sandstone, terracotta, fog white, putty, pewter.
        private static readonly Color32[] Paint =
        {
            new Color32(219,205,178,0), new Color32(149,164,144,0), new Color32(116,139,155,0), new Color32(192,166,139,0),
            new Color32(158,105,87,0), new Color32(211,212,204,0), new Color32(174,163,149,0), new Color32(142,154,163,0)
        };

        private static readonly Color32[] Trim =
        {
            new Color32(235,227,210,0), new Color32(222,218,195,0), new Color32(220,221,212,0), new Color32(220,206,184,0),
            new Color32(206,193,171,0), new Color32(176,171,158,0), new Color32(227,218,204,0), new Color32(214,210,199,0)
        };

        // 256 px cells 0..7 are upper stories, 8..15 street fronts. Alpha marks glass.
        private static Color32 Facade(int cell, int x, int y)
        {
            int style = cell % 8;
            bool street = cell >= 8;
            var wall = Paint[style];
            var trim = Trim[style];
            var shade = new Color32(78,72,66,0);
            int sky = y / 12;
            var glass = new Color32((byte)(34 + sky), (byte)(46 + sky), (byte)(58 + sky), 255);
            if (y >= 244) return y < 248 ? shade : trim;
            if (street && y < 203 && x >= 18 && x < 238)
            {
                if (x < 24 || x >= 232 || y > 195 || (x >= 172 && x < 180)) return trim;
                if (x < 27 || x >= 229 || y > 190) return shade;
                if (style == 4 || x >= 180)
                {
                    if (y < 36) return shade;
                    return y % 78 < 4 || (x - 24) % 50 < 4 ? trim : glass;
                }
                if (y >= 136 && y < 163 && (x - 24) % 37 > 6) return glass;
                return y % 32 < 3 ? shade : new Color32(164,159,149,0);
            }
            int bay = x % 85;
            if (y >= 46 && y < 211 && bay >= 10 && bay < 75)
            {
                if (y < 52 || bay < 13) return shade;
                if (y < 61 || bay < 19 || bay >= 69 || y >= 203) return trim;
                if (bay < 22 || bay >= 66 || y >= 198 || y < 64) return shade;
                if ((bay >= 42 && bay < 46) || (y >= 132 && y < 137) ||
                    (y >= 171 && (bay % 11 < 2 || y < 174))) return trim;
                return glass;
            }
            int tone;
            if (style == 4)
            {
                int course = y / 9, brick = x + course % 2 * 10;
                if (y % 9 == 0 || brick % 20 == 0) return new Color32(182,148,126,0);
                tone = (course * 7 + brick / 20 * 3) % 13 - 6;
            }
            else if (style == 3 || style == 6)
                tone = ((x * 31 ^ y * 17 ^ x * y) % 9) - 4;
            else
                tone = y % 12 == 0 ? -24 : y % 12 == 1 ? 7 : 0;
            return new Color32((byte)(wall.r + tone), (byte)(wall.g + tone), (byte)(wall.b + tone), 0);
        }

        private static Texture2D BuildTexture(bool roof)
        {
            int size = roof ? 128 : 1024;
            var pixels = new Color32[size * size];
            var random = new System.Random(47);
            for (int i = 0; i < pixels.Length; i++)
            {
                int x = i % size, y = i / size;
                if (!roof) pixels[i] = Facade(x / 256 + 4 * (y / 256), x % 256, y % 256);
                else
                {
                    int g = random.Next(79, 121);
                    pixels[i] = new Color32((byte)(g + 4), (byte)(g + 2), (byte)g, 0);
                }
            }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, false)
                { wrapMode = roof ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(true, true);
                return texture;
            }
            catch
            {
                UnityEngine.Object.Destroy(texture);
                throw;
            }
        }
    }
}
