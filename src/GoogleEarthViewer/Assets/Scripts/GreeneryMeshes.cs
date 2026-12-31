using System.Collections.Generic;
using UnityEngine;

namespace LiftoffPassthru
{
    internal static class GreeneryMeshes
    {
        private sealed class Plant
        {
            private readonly System.Random _random;
            private readonly List<Vector3> _vertices = new List<Vector3>(), _normals = new List<Vector3>();
            private readonly List<Vector2> _uv = new List<Vector2>();
            private readonly List<Color> _colors = new List<Color>();
            private readonly List<int> _wood = new List<int>(), _leaves = new List<int>();

            internal Plant(int seed) => _random = new System.Random(seed);
            internal float Range(float low, float high) => Mathf.Lerp(low, high, (float)_random.NextDouble());

            internal void Vertex(Vector3 p, Vector3 normal, Color color, Vector2 uv = default)
            {
                _vertices.Add(p);
                _normals.Add(normal);
                _colors.Add(color);
                _uv.Add(uv);
            }

            internal void Quad(int a, int b, int c, int d, bool leaf = false)
            {
                var indices = leaf ? _leaves : _wood;
                indices.Add(a); indices.Add(b); indices.Add(c);
                indices.Add(a); indices.Add(c); indices.Add(d);
            }

            internal int Count => _vertices.Count;

            internal void Limb(Vector3 start, Vector3 end, float bottom, float top, int sides = 8)
            {
                Vector3 axis = (end - start).normalized;
                Vector3 right = Vector3.Cross(axis, Vector3.forward).normalized;
                Vector3 forward = Vector3.Cross(right, axis);
                int first = Count;
                for (int ring = 0; ring < 2; ring++)
                {
                    Vector3 center = ring == 0 ? start : end;
                    for (int i = 0; i < sides; i++)
                    {
                        float angle = 2f * Mathf.PI * i / sides;
                        Vector3 n = right * Mathf.Cos(angle) + forward * Mathf.Sin(angle);
                        Color bark = Color.Lerp(new Color(.35f, .26f, .18f), new Color(.51f, .51f, .39f), Range(0, 1));
                        bark = Color.Lerp(bark, new Color(.78f, .74f, .63f), Range(0, 1) * Range(0, 1));
                        bark.a = Mathf.Lerp(.65f, 1f, center.y / 6f);
                        Vertex(center + n * (ring == 0 ? bottom : top), n, bark);
                        if (ring == 0) continue;
                        int a = first + i, b = first + (i + 1) % sides;
                        Quad(a, a + sides, b + sides, b);
                    }
                }
            }

            internal void Sprigs(List<(Vector3 fork, Vector3 tip)> branches, bool tree, int pairs)
            {
                Vector3 crown = Vector3.up * (tree ? 7.9f : .72f);
                for (int pair = 0; pair < pairs; pair++)
                {
                    int branch = pair % branches.Count;
                    int layer = (pair / branches.Count) % 3;
                    float t = !tree ? Range(.65f, 1.05f)
                        : layer == 0 ? Range(.42f, .65f)
                        : layer == 1 ? Range(.68f, .88f) : Range(.90f, 1.04f);
                    var (fork, tip) = branches[branch];
                    Vector3 center = Vector3.LerpUnclamped(fork, tip, t)
                        + Direction(Range(0, 360)) * Range(0, tree ? .56f : .14f);
                    float yaw = Range(0, 180);
                    for (int card = 0; card < 2; card++)
                    {
                        Quaternion q = Quaternion.Euler(Range(-40, 40), yaw + card * 90, Range(-35, 35));
                        Vector3 right = q * Vector3.right * (tree ? Range(1.45f, 2.35f) : Range(.40f, .68f));
                        Vector3 up = q * Vector3.up * (tree ? Range(1.25f, 2.05f) : Range(.32f, .56f));
                        int first = Count;
                        for (int i = 0; i < 4; i++)
                        {
                            Vector2 uv = new Vector2(i % 2, i / 2);
                            Vector3 p = center + (uv.x - .5f) * right + (uv.y - .5f) * up;
                            Vector3 radial = p - crown;
                            float ao = Mathf.Lerp(.48f, 1f, radial.magnitude / (tree ? 4.6f : .8f));
                            Vertex(p, (radial + Vector3.up * (tree ? .35f : .08f)).normalized, new Color(1, 1, 1, ao), uv);
                        }
                        Quad(first, first + 1, first + 3, first + 2, true);
                    }
                }
            }

            internal Mesh Finish(string name, float height = 0)
            {
                if (height > 0)
                {
                    float peak = 0;
                    foreach (var v in _vertices) peak = Mathf.Max(peak, v.y);
                    for (int i = 0; i < Count; i++)
                    {
                        Vector3 p = _vertices[i];
                        if (p.y > 0) p.y *= height / peak;
                        _vertices[i] = p;
                    }
                }
                var mesh = new Mesh { name = name };
                mesh.SetVertices(_vertices);
                mesh.SetNormals(_normals);
                mesh.SetColors(_colors);
                mesh.SetUVs(0, _uv);
                mesh.subMeshCount = _leaves.Count == 0 ? 1 : 2;
                mesh.SetTriangles(_wood, 0);
                if (_leaves.Count > 0) mesh.SetTriangles(_leaves, 1);
                return mesh;
            }
        }

        private static Vector3 Direction(float degrees) => Quaternion.Euler(0, degrees, 0) * Vector3.forward;

        internal static Mesh BuildTree(int seed)
        {
            var tree = new Plant(seed);
            float[] heights = { -0.25f, .20f, 1.30f, 3.20f, 4.50f };
            float[] radii = { .40f, .33f, .24f, .19f, .12f };
            Vector3 start = Vector3.up * heights[0];
            for (int i = 1; i < heights.Length; i++)
            {
                Vector3 end = new Vector3(tree.Range(-.08f, .08f), heights[i], tree.Range(-.06f, .06f));
                tree.Limb(start, end, radii[i - 1], radii[i]);
                start = end;
            }
            var branches = new List<(Vector3 fork, Vector3 tip)>();
            int count = 4 + seed % 3;
            for (int i = 0; i < count; i++)
            {
                float yaw = i * 360f / count + tree.Range(-18, 18);
                Vector3 fork = start + Direction(yaw) * tree.Range(.8f, 1.45f) + Vector3.up * tree.Range(1.1f, 2.7f);
                tree.Limb(Vector3.Lerp(Vector3.up * 3.2f, start, tree.Range(0, 1)), fork, .14f, .085f);
                int limbs = 2 + i % 2;
                for (int j = 0; j < limbs; j++)
                {
                    Vector3 tip = fork + Direction(yaw + (j - .5f) * 72f) * tree.Range(.65f, 1.32f);
                    tip.y = j == 0 ? tree.Range(5.9f, 7.4f)
                        : j == 1 ? tree.Range(7.6f, 9.0f) : tree.Range(9.4f, 10.5f);
                    tree.Limb(fork, tip, .085f, .025f, 6);
                    branches.Add((fork, tip));
                }
            }
            tree.Sprigs(branches, true, 45 + 5 * (seed % 4));
            return tree.Finish("London plane", 14f);
        }

        internal static Mesh BuildShrub(int seed)
        {
            var shrub = new Plant(seed);
            var branches = new List<(Vector3 fork, Vector3 tip)>();
            for (int i = 0; i < 5 + seed % 4; i++)
            {
                int lobe = i % 3;
                Vector3 tip = Direction(120f * lobe + shrub.Range(-24, 24)) * shrub.Range(.18f, .4f);
                tip.y = .61f + lobe * .16f + shrub.Range(-.07f, .07f);
                Vector3 root = Vector3.up * -0.20f;
                shrub.Limb(root, tip, .038f, .012f, 5);
                branches.Add((root, tip));
            }
            shrub.Sprigs(branches, false, 18 + 2 * (seed % 3));
            return shrub.Finish("Border shrub", 1.25f);
        }

        internal static Mesh BuildGrass(int seed)
        {
            var grass = new Plant(seed);
            int blades = 14 + seed % 3;
            const int segments = 2;
            for (int i = 0; i < blades; i++)
            {
                Vector3 root = Direction(grass.Range(0, 360)) * grass.Range(.02f, .20f) + Vector3.up * -0.04f;
                Vector3 bend = Direction(grass.Range(0, 360));
                Vector3 side = Vector3.Cross(Vector3.up, bend) * grass.Range(.015f, .030f);
                float height = grass.Range(.10f, .23f), reach = grass.Range(.05f, .13f);
                for (int j = 0; j <= segments; j++)
                {
                    float t = (float)j / segments;
                    Vector3 p = root + Vector3.up * (height * t) + bend * (reach * t * t);
                    Vector3 width = side * (1f - Mathf.Pow(t, 1.4f));
                    Vector3 normal = Vector3.Lerp(bend, Vector3.up, .65f + .3f * t).normalized;
                    Color color = Color.Lerp(new Color(.12f, .22f, .06f, .72f), new Color(.48f, .61f, .21f), t);
                    int n = grass.Count;
                    grass.Vertex(p - width, normal, color);
                    grass.Vertex(p + width, normal, color);
                    if (j > 0) grass.Quad(n - 2, n - 1, n + 1, n);
                }
            }
            return grass.Finish("Lawn grass", .23f);
        }

        internal static Texture2D BuildCutout(int seed, bool planeTree)
        {
            var random = new System.Random(seed);
            var pixels = new Color32[256 * 256];
            Color leaf = planeTree ? new Color(.21f, .34f, .12f) : new Color(.15f, .35f, .11f);
            void Stroke(Vector2 a, Vector2 b, float width, Color color)
            {
                for (int i = 0; i <= 256; i++)
                {
                    float t = i / 256f;
                    Vector2 p = Vector2.Lerp(a, b, t);
                    int r = Mathf.RoundToInt(width * (1f - .72f * t));
                    for (int y = (int)p.y - r; y <= (int)p.y + r; y++)
                    for (int x = (int)p.x - r; x <= (int)p.x + r; x++)
                        if ((uint)x < 256 && (uint)y < 256) pixels[y * 256 + x] = color;
                }
            }
            Color twig = new Color(.36f, .31f, .14f);
            Stroke(new Vector2(128, 0), new Vector2(128, 205), 3, twig);
            for (int i = 0; i < 6; i++)
            {
                int side = i % 2 == 0 ? -1 : 1;
                float y = 15 + i / 2 * 70 + (planeTree ? i % 2 * 14 : 0);
                Vector2 stem = new Vector2(128, y);
                Vector2 center = stem + new Vector2(side * (55 + (float)random.NextDouble() * 14), 33);
                Vector2 axis = (center - stem).normalized;
                Vector2 across = new Vector2(-axis.y, axis.x);
                Stroke(stem, center, 2, twig);
                float value = .87f + (float)random.NextDouble() * .26f;
                for (int py = Mathf.Max(0, (int)center.y - 56); py <= Mathf.Min(255, (int)center.y + 56); py++)
                for (int px = Mathf.Max(0, (int)center.x - 56); px <= Mathf.Min(255, (int)center.x + 56); px++)
                {
                    Vector2 d = new Vector2(px, py) - center;
                    float u = Vector2.Dot(d, axis) / 43f;
                    float v = Vector2.Dot(d, across) / (planeTree ? 34f : 26f);
                    float t = Mathf.Atan2(v, u);
                    float r = planeTree
                        ? 1 + .22f * Mathf.Cos(5*t) + .045f * Mathf.Cos(15*t) + .018f * Mathf.Sin(31*t)
                        : 1 + .022f * Mathf.Sin(19*t);
                    v /= planeTree ? Mathf.Max(.5f, 1 + .28f*u) : Mathf.Max(.4f, 1 - .42f*Mathf.Abs(u));
                    if (u*u + v*v > r*r) continue;
                    float tip = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - .15f) / .85f));
                    Color c = planeTree ? Color.Lerp(leaf, new Color(.36f, .44f, .17f), .40f * tip) : leaf;
                    c *= value + .12f * u + (Mathf.Abs(v) < .035f ? .24f : 0f);
                    c.a = 1f;
                    pixels[py * 256 + px] = c;
                }
            }
            // Extend edge RGB into transparent texels before generating the mip chain.
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i].a != 0) continue;
                Color32 c = leaf;
                if (i > 0 && pixels[i-1].a != 0) c = pixels[i-1];
                else if (i+1 < pixels.Length && pixels[i+1].a != 0) c = pixels[i+1];
                else if (i >= 256 && pixels[i-256].a != 0) c = pixels[i-256];
                else if (i+256 < pixels.Length && pixels[i+256].a != 0) c = pixels[i+256];
                c.a = 0;
                pixels[i] = c;
            }
            var texture = new Texture2D(256, 256, TextureFormat.RGBA32, true, false)
            {
                name = planeTree ? "Plane sprig" : "Shrub sprig",
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
            };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            return texture;
        }

        internal static Mesh BuildPatch(Vector3[] vertices, Vector2[] uv, float skirtDepth)
        {
            var positions = new List<Vector3>(vertices);
            var indices = new List<int> { 0, 1, 2, 0, 2, 3 };
            var coords = new List<Vector2>(uv);
            Vector3 normal = Vector3.Cross(vertices[1] - vertices[0], vertices[2] - vertices[0]).normalized;
            var normals = new List<Vector3> { normal, normal, normal, normal };
            for (int a = 0; a < 4; a++)
            {
                int b = (a + 1) % 4;
                int first = positions.Count;
                Vector3 outward = Vector3.Cross(vertices[b] - vertices[a], normal).normalized;
                for (int j = 0; j < 4; j++)
                {
                    int k = j % 2 == 0 ? a : b;
                    positions.Add(vertices[k] - Vector3.up * (j < 2 ? 0 : skirtDepth));
                    coords.Add(uv[k]);
                    normals.Add(outward);
                }
                indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);
                indices.Add(first + 2); indices.Add(first + 1); indices.Add(first + 3);
            }
            var mesh = new Mesh { name = "Bryant Park floor" };
            mesh.SetVertices(positions);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, coords);
            mesh.SetTriangles(indices, 0);
            return mesh;
        }
    }
}
