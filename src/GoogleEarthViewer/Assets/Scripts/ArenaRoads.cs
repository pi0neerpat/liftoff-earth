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
        readonly List<Vector2> crossingCenters = new List<Vector2>();
        internal IReadOnlyList<Vector2> CrossingCenters => crossingCenters;
        readonly List<float> radii = new List<float>();
        readonly List<List<Arm>> junctions = new List<List<Arm>>();

        sealed class Arm
        {
            internal Vector2 node, dir;
            internal bool duplicate, shared;
            internal bool leftFillet, rightFillet;
            internal float mouth => Mathf.Max(left,right);
            internal Vector2? leftJoin, rightJoin;
            internal Vector2 Curb(bool isLeft) => (isLeft ? leftJoin : rightJoin) ??
                (node + dir*(isLeft ? left : right) + Right(dir)*(isLeft ? -halfWidth : halfWidth));
            internal Vector2 Mouth(int k, int strips) => node + dir*mouth
                + Right(dir)*((2f*k/strips-1)*halfWidth);
            internal float halfWidth, sidewalkWidth, available;
            internal bool hasSidewalk => sidewalkWidth > 0;
            internal int blockSeed;
            internal float left = 3.6f, right = 3.6f;
            internal float leftWalk, rightWalk;
        }
        internal IReadOnlyList<CurbAnchor> CurbAnchors => anchors;
        internal IReadOnlyList<Vector2> Intersections => intersections;

        internal ArenaBuildings Buildings { get; set; }
        readonly RegionGreenery localOwner;
        readonly byte[] mask;
        readonly float[] heights;
        readonly int res, heightRes;
        readonly float size, range;
        readonly Mesh mesh;
        readonly Shader shader;
        bool disposed;
        static int materialUsers;
        static readonly Material[] materials = new Material[5];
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

        static readonly int VectorTrails = Shader.PropertyToID("_ArenaVectorTrails");

        internal static void SyncGlobalFlags()
        {
            Shader.SetGlobalFloat(VectorTrails, ArenaDebugConfig.VectorRoadsEnabled ? 1f : 0f);
            Shader.SetGlobalVector(Pbr, new Vector4(
                ArenaDebugConfig.PbrGroundTextures && texturesLoaded ? 1 : 0,
                ArenaDebugConfig.LinearFilmicLighting ? 1 : 0, ArenaDebugConfig.SkyIblReflections ? 1 : 0,
                ArenaDebugConfig.ShadowQualityLevel));
        }

        internal ArenaRoads(RegionGreenery owner, byte[] arenaMask, int maskRes, float[] dem, int demRes,
            float sizeM, RoadPolylineInput[] roads = null, CrosswalkInput[] crosswalks = null, float sdfRangeM = 8f)
        {
            if (owner != null && ReferenceEquals(dem, owner.Dem)) localOwner = owner;
            mask = arenaMask; res = maskRes; heights = dem; heightRes = demRes; size = sizeM; range = sdfRangeM;
            BindGlobalPbrTextures(owner);
            shader = Shader.Find("Liftoff/ArenaRoad");
            if (!shader || !shader.isSupported) throw new InvalidOperationException("Missing arena road shader");
            if (roads == null || roads.Length == 0) roads = Extract();
            if (crosswalks != null)
                foreach (var node in crosswalks)
                {
                    if (node.Kind == 0 || node.Degree >= 3) Junction(node.Position);
                    if (node.Kind == 1 || node.Kind == 2) crossingCenters.Add(node.Position);
                }

            var chunk = new Chunk();
            var spans = new List<(Vector2[] path, int road, Arm first, Arm last)>();
            for (int i = 0; i < roads.Length; i++)
            {
                var road = roads[i];
                if ((road.Flags & 16) != 0 || road.Points == null || road.Points.Length < 2 ||
                    !(road.WidthM > 0 && road.WidthM <= size) || !(road.SidewalkWidthM <= size)) continue;
                bool isVehicleRoad = (road.HighwayClass >= 1 && road.HighwayClass <= 9) ||
                    (road.HighwayClass == 0 && road.WidthM >= 5.0f);
                if (!isVehicleRoad)
                {
                    Trail(chunk,road);
                    continue;
                }
                var path = Smooth(road.Points);
                if (path.Length < 2) continue;
                var nodes = new SortedDictionary<int,int>();
                for (int j = 0; j < intersections.Count; j++)
                {
                    float best = 9;
                    int nearest = -1;
                    for (int k = 0; k < path.Length; k++)
                    {
                        float d = (path[k]-intersections[j]).sqrMagnitude;
                        if (d < best) { best = d; nearest = k; }
                    }
                    if (nearest >= 0) nodes[nearest] = j;
                }
                int start = 0, first = -1;
                void Span(int end, int last)
                {
                    if (end <= start) return;
                    var points = new Vector2[end-start+1];
                    Array.Copy(path,start,points,0,points.Length);
                    if (first >= 0) points[0] = intersections[first];
                    if (last >= 0) points[points.Length-1] = intersections[last];
                    int reach = Mathf.Min(4, first >= 0 && last >= 0 ? Mathf.Max(1,(end-start)/2) : end-start);
                    Arm from = Incident(points,first,0,reach,road,i+1);
                    Arm to = Incident(points,last,points.Length-1,-reach,road,i+1);
                    if (from != null && to != null)
                    {
                        float usable = 0;
                        for (int k = 1; k < points.Length; k++) usable += Vector2.Distance(points[k-1],points[k]);
                        from.available = Mathf.Min(from.available,usable*.5f);
                        to.available = Mathf.Min(to.available,usable*.5f);
                    }
                    spans.Add((points,i,from,to));
                }
                foreach (var node in nodes)
                {
                    Span(node.Key,node.Value);
                    start = node.Key;
                    first = node.Value;
                }
                Span(path.Length-1,-1);
            }
            for (int j = 0; j < intersections.Count; j++)
            {
                var arms = junctions[j];
                arms.Sort((a,b) => Mathf.Atan2(a.dir.y,a.dir.x).CompareTo(Mathf.Atan2(b.dir.y,b.dir.x)));
                if (arms.Count < 3) continue;
                bool anyFillet = false;
                for (int k = 0; k < arms.Count; k++)
                {
                    Arm a = arms[k], b = arms[(k+1)%arms.Count];
                    bool valid = Fillet(chunk, intersections[j], a, b);
                    if (valid)
                    {
                        a.leftFillet = b.rightFillet = true;
                        anyFillet = true;
                    }
                    else
                    {
                        a.left = Mathf.Min(a.available, Mathf.Max(0f,b.halfWidth));
                        b.right = Mathf.Min(b.available, Mathf.Max(0f,a.halfWidth));
                    }
                }
                if (!anyFillet) continue;
                for (int k = 0; k < arms.Count; k++)
                {
                    Arm a = arms[k], b = arms[(k+1)%arms.Count];
                    if (!a.duplicate) FillMouth(chunk,a);
                    if (!a.leftFillet) Fan(chunk, intersections[j], a.Curb(true), b.Curb(false));
                }
            }
            // Register every approach before any span samples its paint mask.
            foreach (var span in spans)
                for (int i = 1; i < span.path.Length; i++)
                    if (Approach(span.path[i-1],span.path[i],out var center,out _,out _))
                        crossingCenters.Add(center);
            float arc = 0;
            for (int i = 0; i < spans.Count; i++)
            {
                var span = spans[i];
                bool continues = i+1 < spans.Count && spans[i+1].road == span.road;
                arc = Build(chunk,span.path,roads[span.road],span.road+1,crosswalks,span.first,span.last,arc,continues);
                if (!continues) arc = 0;
            }
            junctions.Clear();
            mesh = chunk.Bake();
            for (int i = 0; i < materials.Length; i++) SurfaceMaterial(i);
            if (++materialUsers == 1) ArenaDebugConfig.OnChanged += SyncGlobalFlags;
        }

        Material SurfaceMaterial(int i)
        {
            if (!materials[i])
            {
                materials[i] = new Material(shader);
                materials[i].SetFloat("_SurfaceKind", i == 4 ? 6 : i);
                if (i == 4)
                {
                    materials[i].renderQueue = 2005;
                    materials[i].SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                    materials[i].SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                    materials[i].SetFloat("_ZWrite", 0);
                    materials[i].SetFloat("_ZOffset", 0);
                }
            }
            return materials[i];
        }

        void Junction(Vector2 p)
        {
            foreach (var q in intersections) if ((q - p).sqrMagnitude < 16) return;
            intersections.Add(p);
            radii.Add(3.35f);
            junctions.Add(new List<Arm>());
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

        static List<Vector2> Chaikin(IList<Vector2> path)
        {
            var cuts = new List<Vector2> { path[0] };
            for (int i = 1; i < path.Count; i++)
            {
                cuts.Add(Vector2.Lerp(path[i-1], path[i], .25f));
                cuts.Add(Vector2.Lerp(path[i-1], path[i], .75f));
            }
            cuts.Add(path[path.Count-1]);
            return cuts;
        }

        static Vector2[] Smooth(Vector2[] path, bool trail = false)
        {
            var cuts = Chaikin(path);
            if (trail) cuts = Chaikin(cuts);
            float length = 0;
            for (int i = 1; i < cuts.Count; i++) length += Vector2.Distance(cuts[i-1], cuts[i]);
            if (length < .01f) return Array.Empty<Vector2>();
            int steps = Mathf.Max(1, Mathf.RoundToInt(length / (trail ? 1.8f : 3.5f)));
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

        void Trail(Chunk chunk, RoadPolylineInput road)
        {
            var path = Smooth(road.Points, true);
            int last = path.Length-1;
            if (last < 1) return;
            const int strips = 2;
            float halfWidth = Mathf.Clamp(road.WidthM, 2.4f, 4.5f)*.5f;
            float cap = .45f*halfWidth;
            Vector2 Tangent(int i) => (path[Math.Min(last,i+1)]-path[Math.Max(0,i-1)]).normalized;
            float arc = 0;
            for (int i = 0; i <= last+1; i++)
            {
                Vector2 ta = Tangent(Math.Max(0,i-1)), tb = Tangent(Math.Min(last,i));
                Vector2 a = i == 0 ? path[0]-ta*cap : path[i-1];
                Vector2 b = i > last ? path[last]+tb*cap : path[i];
                Vector2 mid = (a+b)*.5f;
                float length = Vector2.Distance(a,b);
                if (length < .001f || SampleSurface(mid.x,mid.y) == 255 || SampleBuildingSdf(mid.x,mid.y) < 1.2f) continue;
                Vector3 At(Vector2 center, Vector2 dir, int k) =>
                    Point(center + Right(dir)*((k-1)*halfWidth), 0.035f);
                Color ca = Color.white, cb = Color.white;
                if (i == 0) ca.a = 0;
                if (i > last) cb.a = 0;
                for (int k = 0; k < strips; k++)
                    chunk.Quad(4,At(a,ta,k),At(b,tb,k),At(b,tb,k+1),At(a,ta,k+1),
                        new Vector2(arc,k*.5f),new Vector2(arc+length,(k+1)*.5f),Vector2.zero,ca,cb);
                arc += length;
            }
        }

        sealed class Chunk
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly List<Vector2> uv = new List<Vector2>(), data = new List<Vector2>();
            readonly List<Color> colors = new List<Color>();
            readonly List<int>[] indices = { new List<int>(), new List<int>(), new List<int>(), new List<int>(), new List<int>() };

            // Vertices run along the path first, then across it. Each face owns its hard edges.
            internal void Quad(int kind, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector2 start,
                Vector2 end, Vector2 info, Color ca, Color cb, bool reverse = false, float outerAo = 1,
                Color? cc = null, Color? cd = null)
            {
                int n = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                uv.Add(start); uv.Add(new Vector2(end.x, start.y)); uv.Add(end); uv.Add(new Vector2(start.x, end.y));
                for (int i = 0; i < 4; i++) data.Add(info);
                colors.Add(ca); colors.Add(cb);
                if (kind != 4) ca.a = cb.a = outerAo;
                colors.Add(cc ?? cb); colors.Add(cd ?? ca);
                var list = indices[kind];
                int x = reverse ? n+3 : n+1, y = reverse ? n+1 : n+3;
                // Corner fans and tapered sidewalks can end in a triangle.
                if (reverse ? a != d : b != c) { list.Add(n); list.Add(x); list.Add(n+2); }
                if (reverse ? b != c : a != d) { list.Add(n); list.Add(n+2); list.Add(y); }
            }

            internal Mesh Bake()
            {
                if (vertices.Count == 0) return null;
                var mesh = new Mesh { name = "Arena streets", indexFormat = IndexFormat.UInt32, subMeshCount = 5 };
                mesh.SetVertices(vertices); mesh.SetUVs(0, uv); mesh.SetUVs(1, data); mesh.SetColors(colors);
                for (int i = 0; i < indices.Length; i++) mesh.SetTriangles(indices[i], i, false);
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

        internal bool NearCrossing(Vector2 p, float radiusM)
        {
            foreach (Vector2 center in crossingCenters)
                if ((p-center).sqrMagnitude <= radiusM*radiusM) return true;
            return false;
        }

        float PaintMask(Vector2 p)
        {
            float d = Distance(p,out float r)-r;
            float intMask = Mathf.SmoothStep(0,1,Mathf.InverseLerp(4.5f,6.5f,d));
            float best = 7.2f*7.2f;
            foreach (Vector2 center in crossingCenters)
                best = Mathf.Min(best,(p-center).sqrMagnitude);
            float crossMask = Mathf.SmoothStep(0,1,Mathf.InverseLerp(5.5f,7.2f,Mathf.Sqrt(best)));
            return Mathf.Min(intMask, crossMask);
        }

        bool Approach(Vector2 a, Vector2 b, out Vector2 center, out Vector2 dir, out bool leaving)
        {
            const float trim = 3.6f;
            float da = Distance(a,out float ra)-ra, db = Distance(b,out float rb)-rb;
            leaving = db >= trim;
            dir = leaving ? (b-a).normalized : (a-b).normalized;
            center = default;
            if ((da >= trim) == leaving || (a-b).sqrMagnitude < .000001f) return false;
            Vector2 edge = Vector2.Lerp(a,b,(trim-da)/(db-da));
            center = edge - dir * 1.65f;
            return true;
        }

        float Walk(Vector2 back, Vector2 side, float width)
        {
            for (float d = 0; d < width; d += .2f)
                if (SampleBuildingSdf(back.x + side.x*d, back.y + side.y*d) < .25f)
                    return Mathf.Max(0, d - .2f);
            Vector2 edge = back + side * width;
            return SampleBuildingSdf(edge.x, edge.y) < .25f ? Mathf.Max(0, width - .2f) : width;
        }

        static bool Narrow(RoadPolylineInput road) =>
            road.HighwayClass == 8 || road.HighwayClass == 9 || road.WidthM < 5.5f;

        static float Sidewalk(RoadPolylineInput road) =>
            !Narrow(road) && (road.Flags & 8) != 0 ? Mathf.Max(0,road.SidewalkWidthM) : 0;

        Arm Incident(Vector2[] path, int node, int index, int reach, RoadPolylineInput road, int seed)
        {
            if (node < 0) return null;
            Vector2 origin = path[index], delta = path[index+reach]-origin;
            float length = delta.magnitude;
            if (length < .01f) return null;
            // Keep the approach straight through both tangent points.
            for (int k = 1; k < Mathf.Abs(reach); k++)
                path[index+k*Math.Sign(reach)] = origin + delta*((float)k/Mathf.Abs(reach));
            Vector2 dir = delta/length;
            float half = road.WidthM*.5f, walk = Sidewalk(road);
            radii[node] = Mathf.Max(radii[node],half+.6f);
            foreach (var other in junctions[node])
                if (Vector2.Dot(other.dir,dir) > .995f)
                {
                    other.duplicate = true;
                    return other;
                }
            float available = length;
            int step = Math.Sign(reach);
            for (int k = index+reach+step; k >= 0 && k < path.Length; k += step)
            {
                Vector2 next = path[k]-path[k-step];
                if (Vector2.Dot(next.normalized,dir) < .999f) break;
                available += next.magnitude;
            }
            var arm = new Arm { node = origin, dir = dir, halfWidth = half, blockSeed = seed,
                sidewalkWidth = walk, leftWalk = walk, rightWalk = walk,
                available = Mathf.Max(0, available * (path.Length == 2 ? .5f : 1f) - .02f) };
            junctions[node].Add(arm);
            return arm;
        }

        float Build(Chunk chunk, Vector2[] path, RoadPolylineInput road, int seed, CrosswalkInput[] crossings,
            Arm firstArm, Arm lastArm, float origin, bool continues)
        {
            float half = road.WidthM * .5f, walk = Sidewalk(road);
            bool major = !Narrow(road) && (road.Flags & 4) != 0, oneWay = (road.Flags & 1) != 0;
            int lanes = Narrow(road) ? 1 : Mathf.Max(1, (int)road.Lanes);
            float total = origin;
            for (int k = 1; k < path.Length; k++) total += Vector2.Distance(path[k-1],path[k]);
            var info = new Vector2(road.WidthM, lanes + (major ? .5f : 0));
            float hash = Mathf.Repeat(seed * .618034f, 1), arc = origin;
            int strips = Strips(half);
            float begin = firstArm?.shared == true ? origin+firstArm.mouth : float.NegativeInfinity;
            float finish = lastArm?.shared == true ? total-lastArm.mouth : float.PositiveInfinity;
            var splits = new List<float>();
            var row = new (Vector3 pos, Color paint)[strips+1];
            Vector2 Side(int i) => Right((path[Math.Min(path.Length-1,i+1)] - path[Math.Max(0,i-1)]).normalized);
            for (int i = 1; i < path.Length; i++)
            {
                Vector2 a = path[i-1], b = path[i], sa = Side(i-1), sb = Side(i);
                float length = Vector2.Distance(a,b);
                if (length < .001f) continue;
                Vector2 t = (b-a) / length;
                // Clip only the asphalt. Markings and anchors retain their full road arc.
                float x0 = Mathf.Max(arc,begin), x1 = Mathf.Min(arc+length,finish);
                if (x1 > x0)
                {
                    Vector2 Center(float x) => a+t*(x-arc);
                    Vector2 Start(int k) => x0 == begin ? firstArm.Mouth(k,strips)
                        : a+sa*((2f*k/strips-1)*half);
                    Vector2 End(int k) => x1 == finish ? lastArm.Mouth(strips-k,strips)
                        : b+sb*((2f*k/strips-1)*half);
                    Vector3 At(int k, float x)
                    {
                        Vector2 pos = x == x0 ? Start(k) : x == x1 ? End(k)
                            : Vector2.Lerp(Start(k),End(k),(x-x0)/(x1-x0));
                        return Point(pos,x == begin || x == finish ? .047f : .045f);
                    }
                    float Along(Vector2 p) => arc+Vector2.Dot(p-a,t);
                    float Gap(Vector2 p) => (Center(Mathf.Clamp(Along(p),x0,x1))-p).sqrMagnitude;
                    bool dense = PaintMask(Center(x0)) != PaintMask(Center(x1));
                    for (int j = 0; j < intersections.Count && !dense; j++)
                        dense = Gap(intersections[j]) <= (radii[j]+9f+half)*(radii[j]+9f+half);
                    splits.Clear();
                    void Split(float x) { if (x > x0 && x < x1) splits.Add(x); }
                    foreach (Vector2 crossing in crossingCenters)
                    {
                        if (Gap(crossing) > (9f+half)*(9f+half)) continue;
                        dense = true;
                        float along = Along(crossing);
                        Split(along-5.5f); Split(along-2.0f);
                        Split(along+2.0f); Split(along+5.5f);
                    }
                    int steps = dense ? Mathf.CeilToInt((x1-x0)/.75f) : 1;
                    for (int j = 1; j < steps; j++) Split(Mathf.Lerp(x0,x1,(float)j/steps));
                    splits.Add(x1);
                    splits.Sort();
                    // The centerline also suppresses edge stripes across wide stop bars.
                    (Vector3 pos, Color paint) Vertex(int k, float x, float centerMask)
                    {
                        Vector3 pos = At(k,x);
                        float g = Mathf.Min(centerMask,PaintMask(new Vector2(pos.x,pos.z)));
                        return (pos,new Color(hash,g,.65f+.35f*hash,1));
                    }
                    float u = x0, maskU = PaintMask(Center(u));
                    for (int k = 0; k <= strips; k++) row[k] = Vertex(k,u,maskU);
                    foreach (float v in splits)
                    {
                        if (v <= u) continue;
                        float maskV = PaintMask(Center(v));
                        var left = Vertex(0,v,maskV);
                        for (int k = 0; k < strips; k++)
                        {
                            var right = Vertex(k+1,v,maskV);
                            chunk.Quad(0,row[k].pos,left.pos,right.pos,row[k+1].pos,
                                new Vector2(u,(float)k/strips),new Vector2(v,(float)(k+1)/strips),info,
                                row[k].paint,left.paint,cc:right.paint,cd:row[k+1].paint);
                            row[k] = left;
                            left = right;
                        }
                        row[strips] = left;
                        u = v;
                    }
                }
                if (Approach(a,b,out var approach,out var direction,out bool leaving))
                    Crossing(chunk, approach, direction, road.WidthM, !oneWay || !leaving, oneWay);
                if (crossings != null)
                    foreach (var node in crossings)
                    {
                        if (node.Kind == 0 || node.Degree >= 3) continue;
                        float along = Vector2.Dot(node.Position-a,t);
                        if (along < 0 || along > length || (along == length && (i < path.Length-1 || continues)) ||
                            (node.Position-a-t*along).sqrMagnitude > 4) continue;
                        Vector2 dir = node.Direction.sqrMagnitude > .001f ? node.Direction.normalized : t;
                        Crossing(chunk, node.Position, dir, road.WidthM, node.Kind == 2, oneWay);
                    }
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    float from = origin + (firstArm == null ? 0 : sign < 0 ? firstArm.left : firstArm.right);
                    float to = total - (lastArm == null ? 0 : sign < 0 ? lastArm.right : lastArm.left);
                    float start = Mathf.Clamp01((from-arc)/length);
                    float end = Mathf.Clamp01((to-arc)/length);
                    if (end <= start) continue;
                    Vector2 p = Vector2.Lerp(a,b,start), q = Vector2.Lerp(a,b,end);
                    Vector2 s = Vector2.Lerp(sa,sb,start).normalized * sign, r = Vector2.Lerp(sa,sb,end).normalized * sign;
                    float walkP = walk, walkQ = walk;
                    if (firstArm != null && from >= arc)
                    {
                        s = Right(firstArm.dir)*sign;
                        walkP = sign < 0 ? firstArm.leftWalk : firstArm.rightWalk;
                    }
                    if (lastArm != null && to <= arc+length)
                    {
                        r = -Right(lastArm.dir)*sign;
                        walkQ = sign < 0 ? lastArm.rightWalk : lastArm.leftWalk;
                    }
                    bool joinP = firstArm != null && (firstArm.shared || (sign < 0 ? firstArm.leftFillet : firstArm.rightFillet));
                    bool joinQ = lastArm != null && (lastArm.shared || (sign > 0 ? lastArm.leftFillet : lastArm.rightFillet));
                    Vector2 curbP = joinP && from >= arc ? firstArm.Curb(sign < 0) : p+s*half;
                    Vector2 curbQ = joinQ && to <= arc+length ? lastArm.Curb(sign > 0) : q+r*half;
                    Edge(chunk,curbP,curbQ,s,r,walkP,walkQ,arc+length*start,arc+length*end,
                        seed,sign<0,out float wp,out float wq);
                    float segLen = Vector2.Distance(p, q);
                    if (segLen < 1f) continue;
                    // Smooth splits streets into ~3.5 m spans. Keep the 6 m grid continuous across them.
                    float first = Mathf.Repeat(3f - (arc + length * start), 6f);
                    for (float dist = first; dist < segLen; dist += 6f)
                    {
                        float f = dist / segLen;
                        Vector2 center = Vector2.Lerp(p,q,f);
                        if (NearCrossing(center,5f)) continue;
                        Vector2 outward = Vector2.Lerp(s,r,f).normalized;
                        float width = Mathf.Lerp(wp,wq,f);
                        Vector2 curb = center + outward*half, park = curb + outward*(width+1.2f);
                        byte surface = SampleSurface(park.x,park.y);
                        anchors.Add(new CurbAnchor(Point(curb,.20f),Flat(t),Flat(outward),road.WidthM,width,
                            Distance(curb,out _),major,surface == 0 || surface == 64,width > 0,seed));
                    }
                }
                arc += length;
            }
            return arc;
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

        void Edge(Chunk chunk, Vector2 p, Vector2 q, Vector2 s, Vector2 r, float walkP, float walkQ,
            float u, float v, int seed, bool reverse, out float wp, out float wq)
        {
            Vector2 backP = p+s*.2f, backQ = q+r*.2f;
            wp = Walk(backP,s,walkP);
            wq = Walk(backQ,r,walkQ);
            float hash = Mathf.Repeat(seed*.618034f + Mathf.Floor((u+v)/3f)*.381966f,1);
            void Strip(int kind, float x, float y, float h, float h2, float ao, float ao2,
                float extraP = 0, float extraQ = 0)
            {
                var color = new Color(hash,1,1,ao);
                chunk.Quad(kind,Point(p+s*x,h),Point(q+r*x,h),Point(q+r*(y+extraQ),h2),
                    Point(p+s*(y+extraP),h2),new Vector2(u,0),
                    new Vector2(v,Mathf.Max(Mathf.Abs(h2-h),y-x+(extraP+extraQ)*.5f)),
                    Vector2.zero,color,color,reverse,ao2);
            }
            Strip(1,-.35f,0,.052f,.05f,1,.50f);
            Strip(1,0,.02f,.05f,.20f,.50f,.95f);
            Strip(1,.02f,.20f,.20f,.20f,.95f,1);
            if (wp+wq > 0) Strip(2,.2f,.2f,.20f,.20f,1,1,wp,wq);
            Vector2 outerP = backP+s*wp, outerQ = backQ+r*wq;
            chunk.Quad(walkP+walkQ > 0 ? 2 : 1,Point(outerP,.20f),Point(outerQ,.20f),
                Point(outerQ+r*.04f,-.12f),Point(outerP+s*.04f,-.12f),
                new Vector2(u,0),new Vector2(v,.32f),Vector2.zero,Color.white,Color.white,reverse,.65f);
        }

        static int Strips(float half) => Mathf.Max(2,Mathf.CeilToInt(2*half/1.5f));

        void Fan(Chunk chunk, Vector2 node, Vector2 p, Vector2 q)
        {
            if (p == q) return;
            var color = new Color(.5f,0,0,1);
            chunk.Quad(0,Point(node,.047f),Point(p,.047f),Point(q,.047f),Point(node,.047f),
                Vector2.zero,Vector2.one,new Vector2(0,1),color,color,true);
        }

        void FillMouth(Chunk chunk, Arm arm)
        {
            arm.shared = true;
            int strips = Strips(arm.halfWidth);
            Vector2 p = arm.Curb(false);
            for (int k = strips; k >= 0; k--)
            {
                Vector2 q = arm.Mouth(k,strips);
                Fan(chunk,arm.node,p,q);
                p = q;
            }
            Fan(chunk,arm.node,p,arm.Curb(true));
        }

        bool Fillet(Chunk chunk, Vector2 node, Arm a, Arm b)
        {
            float sin = a.dir.x*b.dir.y-a.dir.y*b.dir.x, cos = Vector2.Dot(a.dir,b.dir);
            // The uninterrupted side of a T needs no arc or setback when both curbs coincide.
            if (cos < -.99999f && a.halfWidth == b.halfWidth)
            {
                Vector2 left = node-Right(a.dir)*a.halfWidth, right = node+Right(b.dir)*b.halfWidth;
                if ((left-right).sqrMagnitude > .01f*.01f) return false;
                a.left = b.right = 0;
                a.leftJoin = b.rightJoin = (left+right)*.5f;
                return true;
            }
            if (sin < .1f || cos > .94f) return false;
            // Intersect the offset lines, then advance both tangencies by radius * cot(turn/2).
            float ta = (b.halfWidth+a.halfWidth*cos)/sin;
            float tb = (a.halfWidth+b.halfWidth*cos)/sin;
            float slope = (1+cos)/sin;
            float radius = Mathf.Clamp((a.halfWidth+b.halfWidth)*.4f,2.5f,3.5f);
            radius = Mathf.Min(radius,Mathf.Min(a.available-ta,b.available-tb)/slope);
            ta += radius*slope;
            tb += radius*slope;
            if (radius < .45f || ta <= 0 || tb <= 0) return false;
            a.left = ta;
            b.right = tb;
            a.leftWalk = a.hasSidewalk ? Mathf.Min(a.sidewalkWidth,radius-.25f) : 0;
            b.rightWalk = b.hasSidewalk ? Mathf.Min(b.sidewalkWidth,radius-.25f) : 0;
            Vector2 s = -Right(a.dir), center = node+a.dir*ta+s*(a.halfWidth+radius);
            float angle = Mathf.Acos(-cos);
            Debug.Assert((center - (node+b.dir*tb+Right(b.dir)*(b.halfWidth+radius))).sqrMagnitude < .0001f,
                "Fillet center must satisfy both curb tangencies");
            Vector2 p = a.Curb(true);
            const int segments = 10;
            for (int k = 1; k <= segments; k++)
            {
                float f = (float)k/segments, theta = angle*f;
                Vector2 r = k == segments ? Right(b.dir) : -Right(a.dir)*Mathf.Cos(theta)+a.dir*Mathf.Sin(theta);
                Vector2 q = k == segments ? b.Curb(false) : center-r*radius;
                Fan(chunk,node,p,q);
                Edge(chunk,p,q,s,r,Mathf.Lerp(a.leftWalk,b.rightWalk,(float)(k-1)/segments),
                    Mathf.Lerp(a.leftWalk,b.rightWalk,f),radius*angle*(k-1)/segments,radius*theta,
                    a.blockSeed ^ b.blockSeed,false,out _,out _);
                p = q;
                s = r;
            }
            return true;
        }

        internal int Draw(Matrix4x4 fitted, Camera camera, Vector4 sunDir)
        {
            if (disposed || !mesh || !ArenaDebugConfig.VectorRoadsEnabled) return 0;
            SyncGlobalFlags();
            bool shadowOn = ArenaDebugConfig.ShadowQualityLevel > 0;
            int calls = 0;
            for (int i = 0; i < materials.Length; i++)
            {
                if (mesh.GetIndexCount(i) == 0) continue;
                var material = SurfaceMaterial(i);
                material.SetVector(Sun,sunDir);
                Graphics.DrawMesh(mesh,fitted,material,0,camera,i,null,ShadowCastingMode.Off,shadowOn,null,LightProbeUsage.Off);
                calls++;
            }
            return calls;
        }

        internal void Dispose()
        {
            if (disposed) return;
            disposed = true;
            Buildings?.Dispose();
            Buildings = null;
            if (!ReferenceEquals(localOwner, null)) ArenaBuildings.DisposeLocal(localOwner);
            if (mesh) Object.Destroy(mesh);
            if (--materialUsers != 0) return;
            ArenaDebugConfig.OnChanged -= SyncGlobalFlags;
            for (int i = 0; i < materials.Length; i++)
            {
                if (materials[i]) Object.Destroy(materials[i]);
                materials[i] = null;
            }
        }
    }
}
