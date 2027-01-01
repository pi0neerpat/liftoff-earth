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
        private readonly Material _material;
        private readonly List<Mesh> _chunks = new List<Mesh>(4);

        internal ArenaBuildings(RegionGreenery owner, ArenaBuilding[] buildings)
        {
            var shader = Shader.Find("Liftoff/ArenaBuilding");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing arena building shader");
            _material = owner.Own(new Material(shader));
            _material.mainTexture = owner.Own(BuildTexture(false));
            _material.SetTexture("_RoofTex", owner.Own(BuildTexture(true)));
            var chunks = new Chunk[4];
            foreach (var building in buildings)
            {
                Vector2 center = Vector2.zero;
                foreach (var p in building.Vertices) center += p;
                int index = (center.x < 0 ? 0 : 1) + (center.y < 0 ? 0 : 2);
                (chunks[index] ??= new Chunk()).Add(building);
            }
            foreach (var chunk in chunks)
                if (chunk != null && chunk.Indices.Count > 0) _chunks.Add(owner.Own(chunk.Build()));
        }

        internal int Draw(Matrix4x4 fitted, Camera camera, Vector4 light)
        {
            _material.SetVector("_SunDir", light);
            bool shadows = ArenaDebugConfig.ShadowQualityLevel > 0;
            foreach (var mesh in _chunks)
                Graphics.DrawMesh(mesh, fitted, _material, 0, camera, 0, null,
                    shadows ? ShadowCastingMode.On : ShadowCastingMode.Off, shadows, null, LightProbeUsage.Off);
            return _chunks.Count;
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

            private void Vertex(Vector2 p, float y, Vector3 normal, Vector2 uv, int style, byte ao, int mode = 0)
            {
                _vertices.Add(new Vector3(p.x, y, p.y));
                _normals.Add(normal);
                _uv.Add(uv);
                _style.Add(new Vector2(style, mode));
                var color = Paint[style];
                color.a = ao;
                _colors.Add(color);
            }

            private void Quad()
            {
                int a = _vertices.Count - 4;
                Indices.Add(a); Indices.Add(a + 1); Indices.Add(a + 2);
                Indices.Add(a); Indices.Add(a + 2); Indices.Add(a + 3);
            }

            private static Vector2 Inset(Vector2[] v, int i)
            {
                Vector2 a = v[i] - v[(i + v.Length - 1) % v.Length], b = v[(i + 1) % v.Length] - v[i];
                Vector2 sum = a.normalized + b.normalized;
                float width = Mathf.Min(.35f, .2f * Mathf.Min(a.magnitude, b.magnitude));
                return v[i] + new Vector2(-sum.y, sum.x) * (width / Mathf.Max(.5f, .5f * sum.sqrMagnitude));
            }

            internal void Add(ArenaBuilding building)
            {
                var v = building.Vertices;
                if (!Triangulate(v, _ring, _cap)) return;
                float bottom = building.BaseDemM, top = bottom + building.HeightM, roof = top - .45f;
                // BaseDemM includes the buried foundation. Keep whole stories above grade.
                float grade = bottom + 1.5f;
                float stories = Mathf.Max(1, Mathf.Round((roof - grade) / 3.2f));
                int style = building.StyleSeed % 6;
                int start = _vertices.Count;
                foreach (var p in v) Vertex(p, roof, Vector3.up, p / 5f, style, 230, 1);
                foreach (int index in _cap) Indices.Add(start + index);

                for (int i = 0; i < v.Length; i++)
                {
                    int j = (i + 1) % v.Length;
                    Vector2 a = v[i], b = v[j], edge = b - a;
                    float length = edge.magnitude;
                    if (length < .001f) continue;
                    var normal = new Vector3(edge.y, 0, -edge.x) / length;
                    // Crop around a single upper-story bay on narrow facets. Mode 3 is a solid pier.
                    int mode = length < 1.1f ? 3 : 0;
                    float bays = length < 2.4f ? 1f / 3f : length < 4f ? 2f / 3f : Mathf.Round(length / 6.6f);
                    float left = length < 2.4f ? 1f / 3f : 0f;
                    void Row(float y, byte ao)
                    {
                        float story = Mathf.InverseLerp(grade, roof, y) * stories + (length < 4f ? 1f : 0f);
                        Vertex(a, y, normal, new Vector2(left, story), style, ao, mode);
                        Vertex(b, y, normal, new Vector2(left + bays, story), style, ao, mode);
                        int k = _vertices.Count - 4;
                        if (y <= bottom) return;
                        Indices.Add(k); Indices.Add(k + 2); Indices.Add(k + 3);
                        Indices.Add(k); Indices.Add(k + 3); Indices.Add(k + 1);
                    }
                    Row(bottom, 133);
                    if (grade < roof) Row(grade, 133);
                    if (grade + 1.4f < roof) Row(grade + 1.4f, 255);
                    if (roof > bottom) Row(roof, 255);

                    // Mode 2 has its own vertices so the facade never interpolates into the rim.
                    Vector2 innerA = Inset(v, i), innerB = Inset(v, j);
                    void Rim(Vector2 point, bool upper, Vector3 face, byte ao) =>
                        Vertex(point, upper ? top : roof, face, upper ? Vector2.up : Vector2.zero, style, ao, 2);
                    Rim(a, false, normal, 255);
                    Rim(a, true, normal, 255);
                    Rim(b, true, normal, 255);
                    Rim(b, false, normal, 255);
                    Quad();
                    Rim(a, true, Vector3.up, 255);
                    Rim(innerA, true, Vector3.up, 255);
                    Rim(innerB, true, Vector3.up, 255);
                    Rim(b, true, Vector3.up, 255);
                    Quad();
                    Rim(innerA, true, -normal, 212);
                    Rim(innerA, false, -normal, 155);
                    Rim(innerB, false, -normal, 155);
                    Rim(innerB, true, -normal, 212);
                    Quad();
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
                mesh.SetTriangles(Indices, 0);
                mesh.UploadMeshData(true);
                return mesh;
            }
        }

        private static readonly Color32[] Paint =
        {
            new Color32(222,207,178,0), new Color32(143,166,162,0), new Color32(153,85,65,0),
            new Color32(203,152,88,0), new Color32(191,172,147,0), new Color32(164,170,175,0)
        };

        // 128 px cells 0..5 are upper stories, 6..11 street fronts. Alpha marks glass.
        private static Color32 Facade(int cell, int x, int y)
        {
            int style = cell % 6;
            bool street = cell >= 6;
            var wall = Paint[style];
            var trim = new Color32(229,222,205,0);
            var shade = new Color32(86,81,77,0);
            int sky = Mathf.RoundToInt(32f * Mathf.SmoothStep(0, 1, y / 104f));
            var glass = new Color32((byte)(39 + sky), (byte)(57 + sky), (byte)(70 + sky), 255);
            if (y >= 123) return y < 125 ? shade : trim;
            if (street && y < 104 && x > 9 && x < 119)
            {
                if (x < 12 || x > 115 || y > 99 || x == 88) return trim;
                if (style == 4 || x > 88) return y < 19 || y == 78 || x % 22 < 2 ? shade : glass;
                if (y > 69 && y < 85 && x % 18 > 3) return glass;
                return y % 16 < 2 ? shade : new Color32(178,172,161,0);
            }
            int bay = (x + 2) % 43;
            if (y > 23 && y < 105 && bay >= 7 && bay <= 36)
            {
                if (y < 27 || bay == 7) return shade;
                if (y < 31) return new Color32(242,236,218,0);
                if (bay < 10 || bay > 33 || y > 101 || bay == 21 || y == 68) return trim;
                if (bay == 10 || bay == 33 || y >= 99 || y == 31) return shade;
                return glass;
            }
            if (style == 1 && y % 7 == 0) return new Color32(110,137,137,0);
            if (style == 2)
            {
                int course = y / 5, brick = x + course % 2 * 6;
                if (y % 5 == 0 || brick % 12 == 0) return new Color32(178,121,98,0);
                int tone = (course * 7 + brick / 12 * 3) % 13 - 6;
                return new Color32((byte)(wall.r + tone), (byte)(wall.g + tone), (byte)(wall.b + tone), 0);
            }
            if (style == 3 && (bay < 4 || y == 18 || y == 109)) return trim;
            return wall;
        }

        private static Texture2D BuildTexture(bool roof)
        {
            int size = roof ? 128 : 512;
            var pixels = new Color32[size * size];
            var random = new System.Random(47);
            for (int i = 0; i < pixels.Length; i++)
            {
                int x = i % size, y = i / size;
                if (!roof) pixels[i] = Facade(x / 128 + 4 * (y / 128), x % 128, y % 128);
                else
                {
                    int g = random.Next(79, 121);
                    pixels[i] = new Color32((byte)(g + 4), (byte)(g + 2), (byte)g, 0);
                }
            }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true, false)
                { wrapMode = roof ? TextureWrapMode.Repeat : TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }
    }
}
