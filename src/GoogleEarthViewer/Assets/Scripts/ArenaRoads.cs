using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace LiftoffPassthru
{
    internal readonly struct RoadPolylineInput
    {
        internal readonly byte HighwayClass, Lanes, Flags, SurfaceClass;
        internal readonly float WidthM, SidewalkWidthM;
        internal readonly Vector2[] Points;

        internal RoadPolylineInput(byte highwayClass, byte lanes, byte flags, byte surfaceClass,
            float widthM, float sidewalkWidthM, Vector2[] points)
        {
            HighwayClass = highwayClass; Lanes = lanes; Flags = flags; SurfaceClass = surfaceClass;
            WidthM = widthM; SidewalkWidthM = sidewalkWidthM; Points = points;
        }
    }

    internal readonly struct CrosswalkInput
    {
        internal readonly Vector2 Position, Direction;
        internal readonly byte Kind, Degree;
        internal readonly ushort Flags;

        internal CrosswalkInput(Vector2 position, Vector2 direction, byte kind, byte degree, ushort flags)
        {
            Position = position; Direction = direction; Kind = kind; Degree = degree; Flags = flags;
        }
    }

    internal readonly struct CurbAnchor
    {
        internal readonly Vector3 LocalPos, Tangent, Outward;
        internal readonly float RoadWidth, SidewalkWidth, DistToIntersection;
        internal readonly bool IsMajor, IsParkAdjacent, HasSidewalk;
        internal readonly int BlockSeed;

        internal CurbAnchor(Vector3 localPos, Vector3 tangent, Vector3 outward, float roadWidth,
            float sidewalkWidth, float distToIntersection, bool isMajor, bool isParkAdjacent,
            bool hasSidewalk, int blockSeed)
        {
            LocalPos = localPos; Tangent = tangent; Outward = outward; RoadWidth = roadWidth;
            SidewalkWidth = sidewalkWidth; DistToIntersection = distToIntersection;
            IsMajor = isMajor; IsParkAdjacent = isParkAdjacent; HasSidewalk = hasSidewalk;
            BlockSeed = blockSeed;
        }
    }

    internal sealed class ArenaRoads
    {
        readonly List<CurbAnchor> anchors = new List<CurbAnchor>();
        readonly List<Vector2> intersections = new List<Vector2>();
        readonly List<float> radii = new List<float>();
        internal IReadOnlyList<CurbAnchor> CurbAnchors => anchors;
        internal IReadOnlyList<Vector2> Intersections => intersections;

        readonly byte[] mask;
        readonly float[] heights;
        readonly int res, heightRes;
        readonly float size, range;
        readonly Mesh[] meshes = new Mesh[4];
        readonly Material[] materials = new Material[4];
        static readonly string[] Surfaces = { "Asphalt", "Sidewalk", "Curb", "Grass", "Woodland", "Gravel", "Macro" };
        static readonly string[] Maps = { "albedo", "normal", "roughness" };
        static readonly string[] Suffix = { "Tex", "Norm", "Rough" };
        static readonly Texture2D[] textures = new Texture2D[20];
        static bool texturesLoaded;
        internal static readonly int Sun = Shader.PropertyToID("_SunDir");
        static readonly int Pbr = Shader.PropertyToID("_ArenaPbrFlags");

        internal static void BindGlobalPbrTextures(RegionGreenery owner)
        {
            int index = 0;
            texturesLoaded = true;
            foreach (string surface in Surfaces)
            for (int m = 0; m < Maps.Length; m++)
            {
                if (surface == "Macro" && m == 1) continue;
                if (!textures[index])
                    textures[index] = Resources.Load<Texture2D>("ArenaTextures/" + surface.ToLowerInvariant() + "_" + Maps[m]);
                if (!textures[index]) texturesLoaded = false;
                Shader.SetGlobalTexture("_Arena" + surface + Suffix[m], textures[index++]);
            }
            SyncGlobalFlags();
        }

        internal static void SyncGlobalFlags() => Shader.SetGlobalVector(Pbr, new Vector4(
            ArenaDebugConfig.PbrGroundTextures && texturesLoaded ? 1 : 0,
            ArenaDebugConfig.LinearFilmicLighting ? 1 : 0, ArenaDebugConfig.SkyIblReflections ? 1 : 0,
            ArenaDebugConfig.ShadowQualityLevel));

        internal ArenaRoads(RegionGreenery owner, byte[] arenaMask, int maskRes, float[] dem, int demRes,
            float sizeM, RoadPolylineInput[] roads = null, CrosswalkInput[] crosswalks = null, float sdfRangeM = 8f)
        {
            mask = arenaMask; res = maskRes; heights = dem; heightRes = demRes; size = sizeM; range = sdfRangeM;
            BindGlobalPbrTextures(owner);
            var shader = Shader.Find("Liftoff/ArenaRoad");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing arena road shader");
            if (roads == null || roads.Length == 0) roads = Extract();
            if (crosswalks != null)
                foreach (var node in crosswalks)
                    if (node.Kind == 0 || node.Degree >= 3) Junction(node.Position);

            var chunks = new Chunk[4];
            for (int i = 0; i < 4; i++) chunks[i] = new Chunk();
            var paths = new Vector2[roads.Length][];
            for (int i = 0; i < roads.Length; i++)
            {
                var road = roads[i];
                if ((road.Flags & 16) != 0 || road.Points == null || road.Points.Length < 2 ||
                    !(road.WidthM > 0 && road.WidthM <= size) || !(road.SidewalkWidthM <= size)) continue;
                bool isVehicleRoad = (road.HighwayClass >= 1 && road.HighwayClass <= 9) ||
                    (road.HighwayClass == 0 && road.WidthM >= 5.0f);
                if (!isVehicleRoad) continue;
                paths[i] = Smooth(road.Points);
                foreach (var p in paths[i])
                    for (int j = 0; j < intersections.Count; j++)
                        if ((p - intersections[j]).sqrMagnitude < 9)
                            radii[j] = Mathf.Max(radii[j], road.WidthM * .5f + .6f);
            }
            for (int i = 0; i < roads.Length; i++)
                if (paths[i] != null && paths[i].Length > 1)
                    Build(chunks, paths[i], roads[i], i + 1, crosswalks);
            for (int j = 0; j < intersections.Count; j++)
                Apron(chunks[Quadrant(intersections[j])], intersections[j], radii[j]);
            for (int i = 0; i < 4; i++)
            {
                meshes[i] = chunks[i].Bake();
                materials[i] = new Material(shader);
                materials[i].SetFloat("_SurfaceKind", i);
            }
            ArenaDebugConfig.OnChanged += SyncGlobalFlags;
        }

        void Junction(Vector2 p)
        {
            foreach (var q in intersections) if ((q - p).sqrMagnitude < 16) return;
            intersections.Add(p);
            radii.Add(3.35f);
        }

        float Grid(float v, int n) => Mathf.Clamp01(.5f + v / size) * (n - 1);
        internal byte SampleSurface(float eastM, float northM) =>
            mask[4 * (Mathf.RoundToInt(Grid(northM, res)) * res + Mathf.RoundToInt(Grid(eastM, res)))];

        float Sample(float east, float north, int n, bool sdf)
        {
            float x = Grid(east, n), z = Grid(north, n);
            int u = Mathf.Min((int)x, n - 2), v = Mathf.Min((int)z, n - 2), a = v * n + u;
            float At(int i) => sdf ? (mask[4 * i + 1] / 127.5f - 1) * range : heights[i];
            x -= u; z -= v;
            if (sdf) return Mathf.Lerp(Mathf.Lerp(At(a), At(a+1), x), Mathf.Lerp(At(a+n), At(a+n+1), x), z);
            // Match BuildFloor's southwest-to-northeast diagonal, including on steep streets.
            float diagonal = Mathf.Min(x,z);
            return heights[a]*(1-Mathf.Max(x,z)) + heights[a+n+1]*diagonal
                + heights[a+(x > z ? 1 : n)]*Mathf.Abs(x-z);
        }

        internal float SampleDem(float eastM, float northM) => Sample(eastM, northM, heightRes, false);
        internal float SampleBuildingSdf(float eastM, float northM) => Sample(eastM, northM, res, true);
        Vector3 Point(Vector2 p, float bias) => new Vector3(p.x, SampleDem(p.x, p.y) + bias, p.y);
        static Vector3 Flat(Vector2 p) => new Vector3(p.x, 0, p.y);
        static Vector2 Right(Vector2 t) => new Vector2(t.y, -t.x);
        static int Quadrant(Vector2 p) => (p.x > 0 ? 1 : 0) + (p.y > 0 ? 2 : 0);

        // A one-cell empty border keeps all eight neighbour reads in bounds.
        const int N = 258;
        static readonly int[] offsets = { N, N+1, 1, 1-N, -N, -N-1, -1, N-1 };

        RoadPolylineInput[] Extract()
        {
            var grid = new bool[N * N];
            var counts = new int[grid.Length];
            for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
                if (mask[4 * (y * res + x)] == 216) counts[(1 + y * 256 / res) * N + 1 + x * 256 / res]++;
            int threshold = Mathf.Max(1, Mathf.RoundToInt(.35f * res * res / 65536));
            for (int i = 0; i < grid.Length; i++) grid[i] = counts[i] >= threshold;

            // Zhang-Suen deletion is simultaneous within each of the two passes.
            var remove = new List<int>();
            bool changed;
            do
            {
                changed = false;
                for (int pass = 0; pass < 2; pass++)
                {
                    remove.Clear();
                    for (int i = N; i < grid.Length - N; i++)
                    {
                        if (!grid[i]) continue;
                        int count = 0, runs = 0;
                        for (int k = 0; k < 8; k++)
                            if (grid[i + offsets[k]])
                            {
                                count++;
                                if (!grid[i + offsets[(k + 1) % 8]]) runs++;
                            }
                        if (count < 2 || count > 6 || runs != 1) continue;
                        bool n = grid[i+N], e = grid[i+1], s = grid[i-N], w = grid[i-1];
                        if (pass == 0 ? e && s && (n || w) : n && w && (s || e)) continue;
                        remove.Add(i);
                    }
                    foreach (int i in remove) grid[i] = false;
                    changed |= remove.Count > 0;
                }
            } while (changed);

            var links = new List<int>[grid.Length];
            for (int i = N; i < grid.Length - N; i++)
            {
                if (!grid[i]) continue;
                links[i] = new List<int>(4);
                for (int k = 0; k < 8; k++)
                {
                    // Avoid diagonal shortcuts forming triangles at staircase corners.
                    if (k % 2 != 0 && (grid[i + offsets[k-1]] || grid[i + offsets[(k+1)%8]])) continue;
                    if (grid[i + offsets[k]]) links[i].Add(i + offsets[k]);
                }
            }
            for (int i = 0; i < links.Length; i++)
            {
                if (links[i]?.Count != 1) continue;
                int next = links[i][0], end = next;
                if (links[next].Count == 2) end = links[next][0] + links[next][1] - i;
                if (links[end].Count == 2) continue;
                links[end].Remove(next == end ? i : next);
                if (next != end) links[next].Clear();
                links[i].Clear();
            }
            Vector2 Center(int i) => new Vector2(i % N - 128.5f, i / N - 128.5f) * (size / 256);
            var seen = new HashSet<long>();
            long Edge(int a, int b) => (long)Math.Min(a,b) * grid.Length + Math.Max(a,b);
            var result = new List<RoadPolylineInput>();
            // Visit isolated cycles after all chains with real endpoints.
            for (int pass = 0; pass < 2; pass++)
            for (int i = 0; i < links.Length; i++)
            {
                if (links[i] == null || (links[i].Count == 2) != (pass == 1)) continue;
                if (links[i].Count >= 3) Junction(Center(i));
                foreach (int first in links[i])
                {
                    if (!seen.Add(Edge(i, first))) continue;
                    var path = new List<Vector2> { Center(i), Center(first) };
                    int prev = i, cur = first;
                    while (links[cur].Count == 2)
                    {
                        int next = links[cur][0] + links[cur][1] - prev;
                        if (!seen.Add(Edge(cur, next))) break;
                        path.Add(Center(next));
                        prev = cur; cur = next;
                    }
                    var simple = new List<Vector2> { path[0] };
                    Simplify(path, 0, path.Count - 1, simple);
                    result.Add(Measure(simple.ToArray(), path));
                }
            }
            return result.ToArray();
        }

        RoadPolylineInput Measure(Vector2[] points, List<Vector2> samples)
        {
            var widths = new List<float>();
            int walks = 0;
            for (int i = 0; i < samples.Count; i++)
            {
                Vector2 side = Right((samples[Math.Min(i+1, samples.Count-1)] - samples[Math.Max(i-1, 0)]).normalized);
                float width = 0;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    float r = .25f;
                    byte Surface(float distance)
                    {
                        Vector2 p = samples[i] + side * (sign * distance);
                        return SampleSurface(p.x, p.y);
                    }
                    while (r < 22 && Surface(r) == 216) r += .5f;
                    width += r;
                    if (Surface(r) == 176 || Surface(r + 1) == 176) walks++;
                }
                widths.Add(width);
            }
            widths.Sort();
            float w = Mathf.Clamp(widths[widths.Count / 2], 5.5f, 22);
            bool major = w >= 11.5f, walk = walks > samples.Count / 4;
            return new RoadPolylineInput(0, (byte)(major ? 4 : 2), (byte)((major ? 4 : 0) | (walk ? 8 : 0)),
                0, w, walk ? 2.2f : 0, points);
        }

        static void Simplify(List<Vector2> path, int a, int b, List<Vector2> result)
        {
            Vector2 span = path[b] - path[a];
            float best = 2.25f;
            int split = -1;
            for (int i = a + 1; i < b; i++)
            {
                Vector2 d = path[i] - path[a];
                float t = Mathf.Clamp01(Vector2.Dot(d, span) / Mathf.Max(.001f, span.sqrMagnitude));
                float error = (d - span * t).sqrMagnitude;
                if (error > best) { best = error; split = i; }
            }
            if (split < 0) result.Add(path[b]);
            else { Simplify(path, a, split, result); Simplify(path, split, b, result); }
        }

        static Vector2[] Smooth(Vector2[] path)
        {
            var cuts = new List<Vector2> { path[0] };
            for (int i = 1; i < path.Length; i++)
            {
                cuts.Add(Vector2.Lerp(path[i-1], path[i], .25f));
                cuts.Add(Vector2.Lerp(path[i-1], path[i], .75f));
            }
            cuts.Add(path[path.Length-1]);
            float length = 0;
            for (int i = 1; i < cuts.Count; i++) length += Vector2.Distance(cuts[i-1], cuts[i]);
            if (length < .01f) return Array.Empty<Vector2>();
            int steps = Mathf.Max(1, Mathf.RoundToInt(length / 3.5f));
            var output = new List<Vector2> { path[0] };
            float arc = 0;
            for (int i = 1; i < cuts.Count; i++)
            {
                float span = Vector2.Distance(cuts[i-1], cuts[i]);
                while (span > 0 && output.Count < steps && length * output.Count / steps <= arc + span)
                    output.Add(Vector2.Lerp(cuts[i-1], cuts[i], (length * output.Count / steps - arc) / span));
                arc += span;
            }
            output.Add(path[path.Length-1]);
            return output.ToArray();
        }

        sealed class Chunk
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>(), data = new List<Vector2>();
            readonly List<Color> colors = new List<Color>();
            readonly List<int>[] indices = { new List<int>(), new List<int>(), new List<int>(), new List<int>() };

            // Vertices run along the path first, then across it. Each face owns its hard edges.
            internal void Quad(int kind, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 start,
                Vector2 end, Vector2 info, Color ca, Color cb, bool reverse = false, float outerAo = 1)
            {
                int n = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                uv.Add(start); uv.Add(new Vector2(end.x, start.y)); uv.Add(end); uv.Add(new Vector2(start.x, end.y));
                for (int i = 0; i < 4; i++) data.Add(info);
                colors.Add(ca); colors.Add(cb);
                ca.a = cb.a = outerAo;
                colors.Add(cb); colors.Add(ca);
                var list = indices[kind];
                int x = reverse ? n+3 : n+1, y = reverse ? n+1 : n+3;
                // Apron fans and tapered sidewalks can end in a triangle.
                if (reverse ? a != d : b != c) { list.Add(n); list.Add(x); list.Add(n+2); }
                if (reverse ? b != c : a != d) { list.Add(n); list.Add(n+2); list.Add(y); }
            }

            internal Mesh Bake()
            {
                if (vertices.Count == 0) return null;
                var mesh = new Mesh { name = "Arena streets", indexFormat = IndexFormat.UInt32, subMeshCount = 4 };
                mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetUVs(1, data); mesh.SetColors(colors);
                for (int i = 0; i < 4; i++) mesh.SetTriangles(indices[i], i, false);
                mesh.RecalculateNormals(); mesh.RecalculateTangents(); mesh.RecalculateBounds();
                mesh.UploadMeshData(true);
                return mesh;
            }
        }

        float Distance(Vector2 p, out float radius)
        {
            float best = float.MaxValue;
            radius = 0;
            for (int i = 0; i < intersections.Count; i++)
            {
                float d = (p - intersections[i]).sqrMagnitude;
                if (d < best) { best = d; radius = radii[i]; }
            }
            return Mathf.Sqrt(best);
        }

        float Walk(Vector2 back, Vector2 side, float width)
        {
            for (float d = 0; d < width; d += .2f)
                if (SampleBuildingSdf(back.x + side.x*d, back.y + side.y*d) < .25f)
                    return Mathf.Max(0, d - .2f);
            Vector2 edge = back + side * width;
            return SampleBuildingSdf(edge.x, edge.y) < .25f ? Mathf.Max(0, width - .2f) : width;
        }

        void Build(Chunk[] chunks, Vector2[] path, RoadPolylineInput road, int seed, CrosswalkInput[] crossings)
        {
            float half = road.WidthM * .5f, walk = (road.Flags & 8) != 0 ? Mathf.Max(0, road.SidewalkWidthM) : 0;
            bool major = (road.Flags & 4) != 0, oneWay = (road.Flags & 1) != 0;
            int lanes = Mathf.Max(1, (int)road.Lanes);
            if (road.HighwayClass == 8 || road.HighwayClass == 9 || road.WidthM < 5.5f)
            {
                walk = 0;
                lanes = 1;
                major = false;
            }
            var info = new Vector2(road.WidthM, lanes + (major ? .5f : 0));
            float hash = Mathf.Repeat(seed * .618034f, 1), arc = 0;
            int strips = Mathf.Max(2, Mathf.CeilToInt(road.WidthM / 1.5f));
            Vector2 Side(int i) => Right((path[Math.Min(path.Length-1,i+1)] - path[Math.Max(0,i-1)]).normalized);
            for (int i = 1; i < path.Length; i++)
            {
                Vector2 a = path[i-1], b = path[i], sa = Side(i-1), sb = Side(i);
                float length = Vector2.Distance(a,b);
                if (length < .001f) continue;
                Vector2 t = (b-a) / length;
                var chunk = chunks[Quadrant((a+b)*.5f)];
                float da = Distance(a, out float ra) - ra, db = Distance(b, out float rb) - rb;
                const float trim = 3.6f;
                Color Paint(float distance) => new Color(hash, Mathf.SmoothStep(0, 1, (distance - trim) / 3),
                    .65f + .35f * hash, 1);
                // Expose the gutter lip wherever the curb is present.
                float wa = half - (da >= trim ? .35f : 0), wb = half - (db >= trim ? .35f : 0);
                for (int k = 0; k < strips; k++)
                {
                    float u = (float)k / strips, v = (float)(k+1) / strips;
                    chunk.Quad(0, Point(a+sa*((2*u-1)*wa), .045f), Point(b+sb*((2*u-1)*wb), .045f),
                        Point(b+sb*((2*v-1)*wb), .045f), Point(a+sa*((2*v-1)*wa), .045f),
                        new Vector2(arc,u), new Vector2(arc+length,v), info, Paint(da), Paint(db));
                }
                if ((da >= trim) != (db >= trim))
                {
                    bool leaving = db >= trim;
                    Vector2 dir = leaving ? t : -t;
                    Vector2 edge = Vector2.Lerp(a,b,(trim-da)/(db-da));
                    Crossing(chunk, edge - dir * 1.65f, dir, road.WidthM, !oneWay || !leaving, oneWay);
                }
                if (crossings != null)
                    foreach (var node in crossings)
                    {
                        if (node.Kind == 0 || node.Degree >= 3) continue;
                        float along = Vector2.Dot(node.Position-a,t);
                        if (along < 0 || along > length || (along == length && i < path.Length-1) ||
                            (node.Position-a-t*along).sqrMagnitude > 4) continue;
                        Vector2 dir = node.Direction.sqrMagnitude > .001f ? node.Direction.normalized : t;
                        Crossing(chunk, node.Position, dir, road.WidthM, node.Kind == 2, oneWay);
                    }
                if (da >= trim || db >= trim)
                {
                    float start = da < trim ? Mathf.InverseLerp(da,db,trim) : 0;
                    float end = db < trim ? Mathf.InverseLerp(da,db,trim) : 1;
                    for (int sign = -1; sign <= 1; sign += 2)
                    {
                        Vector2 p = Vector2.Lerp(a,b,start), q = Vector2.Lerp(a,b,end);
                        Vector2 s = Vector2.Lerp(sa,sb,start).normalized * sign, r = Vector2.Lerp(sa,sb,end).normalized * sign;
                        Vector2 backP = p+s*(half+.2f), backQ = q+r*(half+.2f);
                        float wp = Walk(backP,s,walk), wq = Walk(backQ,r,walk);
                        void Strip(int kind, float x, float y, float h, float h2, float ao, float ao2,
                            float extraP = 0, float extraQ = 0)
                        {
                            var color = new Color(hash,1,1,ao);
                            chunk.Quad(kind, Point(p+s*x,h), Point(q+r*x,h), Point(q+r*(y+extraQ),h2),
                                Point(p+s*(y+extraP),h2), new Vector2(arc+length*start,0),
                                new Vector2(arc+length*end, Mathf.Max(Mathf.Abs(h2-h),y-x+(extraP+extraQ)*.5f)),
                                info,color,color,sign<0,ao2);
                        }
                        Strip(1,half-.35f,half,.042f,.040f,1,.62f);
                        Strip(1,half,half+.02f,.040f,.190f,.62f,.95f);
                        Strip(1,half+.02f,half+.20f,.190f,.190f,.95f,1);
                        if (wp+wq > 0) Strip(2,half+.2f,half+.2f,.19f,.19f,1,1,wp,wq);
                        Vector2 outerP = backP+s*wp, outerQ = backQ+r*wq;
                        chunk.Quad(walk > 0 ? 2 : 1,Point(outerP,.19f),Point(outerQ,.19f),
                            Point(outerQ+r*.04f,-.12f),Point(outerP+s*.04f,-.12f),
                            new Vector2(arc,0),new Vector2(arc+length,.31f),info,Color.white,Color.white,sign<0,.65f);
                        float segLen = Vector2.Distance(p, q);
                        if (segLen < 1f) continue;
                        // Smooth splits streets into ~3.5 m spans. Keep the 6 m grid continuous across them.
                        float first = Mathf.Repeat(3f - (arc + length * start), 6f);
                        for (float dist = first; dist < segLen; dist += 6f)
                        {
                            float f = dist / segLen;
                            Vector2 center = Vector2.Lerp(p,q,f);
                            bool atCrossing = false;
                            if (crossings != null)
                                foreach (var node in crossings)
                                    if (node.Kind != 0 && (node.Position-center).sqrMagnitude < 25) { atCrossing = true; break; }
                            if (atCrossing) continue;
                            Vector2 outward = Vector2.Lerp(s,r,f).normalized;
                            float width = Mathf.Lerp(wp,wq,f);
                            Vector2 curb = center + outward*half, park = curb + outward*(width+1.2f);
                            byte surface = SampleSurface(park.x,park.y);
                            anchors.Add(new CurbAnchor(Point(curb,.19f),Flat(t),Flat(outward),road.WidthM,width,
                                Distance(curb,out _),major,surface == 0 || surface == 64,width > 0,seed));
                        }
                    }
                }
                arc += length;
            }
        }

        void Crossing(Chunk chunk, Vector2 center, Vector2 dir, float width, bool stop, bool oneWay)
        {
            Vector2 side = Right(dir);
            void Paint(float x, float y, float left, float right, float bar)
            {
                Vector3 At(float u, float v) => Point(center + dir*u + side*v,.052f);
                for (float start = left; start < right; start += 1)
                {
                    float end = Mathf.Min(start+1,right);
                    chunk.Quad(3,At(x,start),At(y,start),At(y,end),At(x,end),
                        new Vector2(x,start),new Vector2(y,end),new Vector2(bar,0),Color.white,Color.white);
                }
            }
            float edge = width*.5f-.45f;
            Paint(-1.4f,1.4f,-edge,edge,0);
            if (stop) Paint(1.85f,2.30f,-edge,oneWay ? edge : 0,1);
        }

        void Apron(Chunk chunk, Vector2 center, float radius)
        {
            var color = new Color(.5f,0,0,1);
            for (int i = 0; i < 24; i++)
            {
                Vector2 Ray(int k) => new Vector2(Mathf.Sin(k*Mathf.PI/12),Mathf.Cos(k*Mathf.PI/12));
                Vector2 a = Ray(i), b = Ray(i+1);
                for (float r = 0; r < radius; r += 1.5f)
                {
                    float end = Mathf.Min(radius,r+1.5f);
                    chunk.Quad(0,Point(center+a*r,.047f),Point(center+a*end,.047f),
                        Point(center+b*end,.047f),Point(center+b*r,.047f),new Vector2(r,0),new Vector2(end,1),
                        new Vector2(0,1),color,color);
                }
            }
        }

        internal int Draw(Matrix4x4 fitted, Camera camera, Vector4 sunDir)
        {
            if (!ArenaDebugConfig.VectorRoadsEnabled) return 0;
            SyncGlobalFlags();
            bool shadowOn = ArenaDebugConfig.ShadowQualityLevel > 0;
            int calls = 0;
            for (int i = 0; i < 4; i++)
            {
                materials[i].SetVector(Sun,sunDir);
                var cast = shadowOn && (i == 1 || i == 2) ? ShadowCastingMode.On : ShadowCastingMode.Off;
                foreach (Mesh mesh in meshes)
                {
                    if (!mesh || mesh.GetIndexCount(i) == 0) continue;
                    Graphics.DrawMesh(mesh,fitted,materials[i],0,camera,i,null,cast,shadowOn,null,LightProbeUsage.Off);
                    calls++;
                }
            }
            return calls;
        }

        internal void Dispose()
        {
            ArenaDebugConfig.OnChanged -= SyncGlobalFlags;
            foreach (var mesh in meshes) if (mesh) Object.Destroy(mesh);
            foreach (var material in materials) if (material) Object.Destroy(material);
        }
    }
}
