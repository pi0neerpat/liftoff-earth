using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace LiftoffPassthru
{
    internal sealed class ArenaProps
    {
        // Models face +Z. A bench faces the street, cars follow the curb.
        sealed class Geometry
        {
            readonly List<Vector3> vertices = new List<Vector3>();
            readonly List<int>[] faces = { new List<int>(), new List<int>(), new List<int>(),
                new List<int>(), new List<int>(), new List<int>() };

            internal void Face(int part, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int i = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                var f = faces[part];
                f.Add(i); f.Add(i+1); f.Add(i+2);
                f.Add(i); f.Add(i+2); f.Add(i+3);
            }

            // Rings wind counterclockwise looking down the extrusion axis.
            void Join(int part, Vector3[] a, Vector3[] b, bool bottom, bool top)
            {
                for (int i = 0; i < a.Length; i++)
                {
                    int j = (i+1) % a.Length;
                    Face(part,a[i],a[j],b[j],b[i]);
                }
                void Cap(Vector3[] ring, bool reverse)
                {
                    int start = vertices.Count;
                    vertices.AddRange(ring);
                    for (int i = 1; i < ring.Length-1; i++)
                    {
                        faces[part].Add(start);
                        faces[part].Add(start+i+(reverse ? 1 : 0));
                        faces[part].Add(start+i+(reverse ? 0 : 1));
                    }
                }
                if (bottom) Cap(a,true);
                if (top) Cap(b,false);
            }

            internal void Tube(int part, Vector3 a, Vector3 b, float radius, float end = -1, int sides = 12)
            {
                Vector3 axis = (b-a).normalized;
                Vector3 u = Vector3.Cross(axis,Mathf.Abs(axis.y) > .9f ? Vector3.right : Vector3.up).normalized;
                Vector3 v = Vector3.Cross(axis,u);
                var lo = new Vector3[sides]; var hi = new Vector3[sides];
                for (int i = 0; i < sides; i++)
                {
                    float angle = 2*Mathf.PI*i/sides;
                    Vector3 radial = u*Mathf.Cos(angle)+v*Mathf.Sin(angle);
                    lo[i] = a + radial*radius;
                    hi[i] = b + radial*(end < 0 ? radius : end);
                }
                Join(part,lo,hi,true,true);
            }

            internal void Box(int part, Vector3 center, float w, float h, float d, float tilt = 0, float yaw = 0)
            {
                var rot = Quaternion.Euler(tilt,yaw,0);
                Vector3 Corner(int x, int y, int z) => center + rot*new Vector3(x*w,y*h,z*d)*.5f;
                Vector3[] Ring(int y) => new[] { Corner(-1,y,-1), Corner(-1,y,1), Corner(1,y,1), Corner(1,y,-1) };
                Join(part,Ring(-1),Ring(1),true,true);
            }

            internal void Shell(int part, params Vector4[] sections)
            {
                Vector3[] previous = null;
                for (int i = 0; i < sections.Length; i++)
                {
                    var s = sections[i]; // half width, height, rear and front
                    float x = s.x, y = s.y, z = s.z, f = s.w, k = .14f;
                    var ring = new[] { new Vector3(-x+k,y,z), new Vector3(-x,y,z+k),
                        new Vector3(-x,y,f-k), new Vector3(-x+k,y,f), new Vector3(x-k,y,f),
                        new Vector3(x,y,f-k), new Vector3(x,y,z+k), new Vector3(x-k,y,z) };
                    if (previous != null) Join(part,previous,ring,i == 1,i == sections.Length-1);
                    previous = ring;
                }
            }

            internal Mesh Finish(string name, params (Color tint, float metallic, float roughness, float emission)[] parts)
            {
                const float aoHeight = .45f;
                var mesh = new Mesh { name = name };
                mesh.SetVertices(vertices);
                var colors = new Color[vertices.Count];
                var uv = new Vector2[vertices.Count];
                var uv2 = new Vector2[vertices.Count];
                var triangles = new List<int>();
                // Each face owns its vertices. Only part zero takes the instance paint.
                for (int part = 0; part < parts.Length; part++)
                {
                    var surface = parts[part];
                    triangles.AddRange(faces[part]);
                    foreach (int i in faces[part])
                    {
                        colors[i] = surface.tint;
                        colors[i].a = Mathf.Lerp(0.32f, 1f, Mathf.SmoothStep(0f, 1f, vertices[i].y / aoHeight));
                        uv[i] = new Vector2(surface.metallic, surface.roughness);
                        uv2[i] = new Vector2(surface.emission, part == 0 ? 1f : 0f);
                    }
                }
                mesh.colors = colors;
                mesh.uv = uv;
                mesh.uv2 = uv2;
                mesh.SetTriangles(triangles, 0, false);
                mesh.RecalculateNormals(); mesh.RecalculateBounds(); mesh.UploadMeshData(true);
                return mesh;
            }
        }

        static Mesh Light()
        {
            var g = new Geometry();
            g.Tube(0,Vector3.zero,Vector3.up*.055f,.235f,.22f);
            g.Tube(0,Vector3.up*.34f,Vector3.up*.415f,.145f,.125f);
            g.Tube(0,Vector3.up*.04f,Vector3.up*.38f,.17f,.12f);
            g.Tube(0,Vector3.up*.38f,Vector3.up*6.1f,.092f,.055f);
            Vector3 last = Vector3.up*6.1f;
            for (int i = 1; i <= 8; i++)
            {
                float angle = i*Mathf.PI/16;
                var next = new Vector3(0,6.1f+.67f*Mathf.Sin(angle),.85f*(1-Mathf.Cos(angle)));
                g.Tube(0,last,next,.056f);
                last = next;
            }
            g.Tube(0,last,new Vector3(0,6.77f,1.55f),.055f);
            g.Shell(0,new Vector4(.17f,6.68f,1.42f,2.17f),new Vector4(.19f,6.76f,1.4f,2.2f),
                new Vector4(.15f,6.84f,1.46f,2.14f));
            g.Box(1,new Vector3(0,6.657f,1.83f),.27f,.05f,.53f);
            return g.Finish("Streetlight", (Color.white,.68f,.42f,0f), (new Color(.92f,.88f,.78f),0f,.35f,.22f));
        }

        static Mesh Hydrant()
        {
            var g = new Geometry();
            void Ring(int part, float y, float top, float r, float end = -1, int sides = 12) =>
                g.Tube(part,Vector3.up*y,Vector3.up*top,r,end,sides);
            Ring(1,0,.09f,.19f); Ring(1,.09f,.57f,.123f);
            for (int i = 0; i < 10; i++)
            {
                float a = i*Mathf.PI/5;
                var p = new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*.12f;
                g.Tube(1,p+Vector3.up*.1f,p+Vector3.up*.34f,.015f,-1,6);
            }
            foreach (Vector3 dir in new[] { Vector3.left, Vector3.right, Vector3.forward })
            {
                Vector3 p = Vector3.up*.43f;
                g.Tube(1,p,p+dir*.2f,.075f);
                g.Tube(2,p+dir*.2f,p+dir*.24f,.088f);
                g.Tube(2,p+dir*.24f,p+dir*.27f,.038f,-1,6);
            }
            Ring(0,.56f,.62f,.16f); Ring(0,.62f,.71f,.145f,.075f); Ring(2,.71f,.78f,.052f,-1,6);
            return g.Finish("Hydrant", (Color.white,.08f,.32f,0f),
                (new Color(0.87f, 0.84f, 0.77f),.05f,.36f,0f),
                (new Color(.54f,.45f,.30f),.65f,.34f,0f));
        }

        static Mesh Bench()
        {
            var g = new Geometry();
            for (int i = 0; i < 5; i++)
            {
                g.Box(0,new Vector3(0,.46f,.23f-.11f*i),1.8f,.055f,.095f);
                g.Box(0,new Vector3(0,.55f+.1f*i,-.24f-.006f*i*i),1.8f,.085f,.045f,-7*i);
            }
            foreach (float x in new[] { -.73f,.73f })
            {
                foreach (float z in new[] { -.18f,.18f })
                    g.Tube(1,new Vector3(x,0,z*1.3f),new Vector3(x,.42f,z),.042f);
                g.Box(1,new Vector3(x,.405f,0),.085f,.065f,.58f);
                g.Tube(1,new Vector3(x,.41f,-.23f),new Vector3(x,.98f,-.38f),.035f);
                g.Tube(1,new Vector3(x,.41f,.2f),new Vector3(x,.69f,.2f),.029f);
                g.Tube(1,new Vector3(x,.69f,.2f),new Vector3(x,.69f,-.3f),.035f);
            }
            return g.Finish("Park bench", (Color.white,0f,.68f,0f), (new Color(.17f,.18f,.18f),.55f,.71f,0f));
        }

        static float HalfLength(int type) => type == 0 ? 2.31f : type == 2 ? 2.38f : 2.03f;
        static float HalfWidth(int type) => type == 2 ? .94f : .88f;

        static Mesh Car(int type)
        {
            var g = new Geometry();
            bool suv = type == 2, sedan = type == 0;
            float l = HalfLength(type), w = HalfWidth(type);
            float belt = suv ? 1.08f : .92f, roof = sedan ? 1.39f : suv ? 1.76f : 1.5f;
            float rear = sedan ? -1.62f : -l+.19f, back = sedan ? -.87f : rear+(suv ? .34f : .46f);
            float front = suv ? 1.28f : sedan ? 1.30f : 1.18f, brow = suv ? .64f : .43f;
            float r = suv ? .36f : .31f, wheelZ = l-(sedan ? .91f : .79f);
            // Pull the upper nose back to the windshield for a sloping hood.
            g.Shell(0,new Vector4(w-.08f,.28f,-l+.09f,l-.1f),new Vector4(w,.47f,-l,l),
                new Vector4(w,belt-.22f,-l+.01f,l-.025f),
                new Vector4(w-.035f,belt-.12f,-l+.045f,l-.13f),
                new Vector4(w-.08f,belt,-l+.15f,front));
            g.Shell(1,new Vector4(w-.085f,belt-.015f,rear,front),
                new Vector4(w-.15f,Mathf.Lerp(belt,roof,.60f),Mathf.Lerp(rear,back,.53f),Mathf.Lerp(front,brow,.56f)),
                new Vector4(w-.235f,roof,back,brow));
            g.Shell(0,new Vector4(w-.233f,roof-.018f,back-.022f,brow+.022f),
                new Vector4(w-.30f,roof+.044f,back+.09f,brow-.09f));
            g.Box(2,new Vector3(0,.28f,0),w*1.8f,.15f,2*l-.36f);
            g.Box(2,new Vector3(0,.54f,l-.012f),w*.95f,.19f,.06f);
            g.Box(2,new Vector3(0,.30f,l-.04f),2*w-.26f,.07f,.18f);
            g.Box(2,new Vector3(0,.34f,-l+.035f),2*w-.36f,.12f,.16f);
            foreach (int side in new[] { -1,1 })
            {
                g.Box(2,new Vector3(side*(w-.055f),.315f,0),.12f,.105f,2*(wheelZ-r));
                Vector3 outward = Vector3.right*side;
                var mirror = new Vector3(side*(w+.06f),belt+.11f,front-.33f);
                g.Tube(2,mirror-outward*.21f-Vector3.up*.06f,mirror,.026f,sides:6);
                g.Box(0,mirror,.235f,.106f,.135f,yaw:side*22);
                g.Box(1,mirror-outward*.025f-Vector3.forward*.066f,.19f,.077f,.016f,yaw:side*22);
                float lampY = belt-.24f;
                g.Box(4,new Vector3(side*(w-.31f),lampY,l-.035f),.39f,.104f,.095f);
                g.Box(4,new Vector3(side*(w-.066f),lampY,l-.115f),.25f,.092f,.078f,yaw:side*46);
                g.Box(5,new Vector3(side*(w-.32f),lampY,-l+.024f),.42f,.13f,.083f);
                g.Box(5,new Vector3(side*(w-.068f),lampY,-l+.1f),.24f,.12f,.077f,yaw:-side*46);
                foreach (int axle in new[] { -1,1 })
                {
                    // The well clears the widest body panel by 20 mm, recessed behind the tire and lip.
                    var p = new Vector3(side*(w-.18f),r,axle*wheelZ);
                    g.Tube(2,p,p+outward*.218f,r,-1,20);
                    g.Tube(3,p+outward*.217f,p+outward*.228f,r*.68f,-1,20);
                    g.Tube(2,p+outward*.227f,p+outward*.231f,r*.54f,-1,20);
                    g.Tube(3,p+outward*.23f,p+outward*.247f,r*.21f,-1,10);
                    // Only the outboard faces of the spokes and wheel arch are visible.
                    Vector3 WheelPoint(float a, float radius, float x) =>
                        p+outward*x+new Vector3(0,Mathf.Sin(a),side*Mathf.Cos(a))*radius;
                    for (int k = 0; k < 5; k++)
                    {
                        float a = k*Mathf.PI*.4f;
                        g.Face(3,WheelPoint(a-.28f,r*.15f,.234f),WheelPoint(a+.28f,r*.15f,.234f),
                            WheelPoint(a+.11f,r*.57f,.234f),WheelPoint(a-.11f,r*.57f,.234f));
                    }
                    for (int k = 0; k < 10; k++)
                    {
                        float a = k*Mathf.PI/10, b = (k+1)*Mathf.PI/10;
                        g.Face(2,WheelPoint(a,r-.005f,.20f),WheelPoint(b,r-.005f,.20f),
                            WheelPoint(b,r+.045f,.20f),WheelPoint(a,r+.045f,.20f));
                        g.Face(2,WheelPoint(a,r+.045f,.20f),WheelPoint(b,r+.045f,.20f),
                            WheelPoint(b,r+.048f,.226f),WheelPoint(a,r+.048f,.226f));
                        g.Face(suv ? 2 : 0,WheelPoint(a,r+.048f,.226f),WheelPoint(b,r+.048f,.226f),
                            WheelPoint(b,r+.078f,.175f),WheelPoint(a,r+.078f,.175f));
                    }
                }
            }
            return g.Finish(sedan ? "Sedan" : suv ? "SUV" : "Hatchback",
                (Color.white,.56f,.18f,0f),
                (new Color(.06f,.10f,.14f),.08f,.06f,0f),
                (new Color(.065f,.065f,.07f),0f,.85f,0f),
                (new Color(.69f,.70f,.71f),.8f,.29f,0f),
                (new Color(1f,.95f,.83f),.15f,.18f,0.22f),
                (new Color(.76f,.035f,.07f),.12f,.22f,0.16f));
        }

        static readonly Color[] Bonnet = {
            new Color(.66f,.17f,.14f), new Color(.17f,.36f,.58f),
            new Color(.16f,.17f,.19f), new Color(.74f,.57f,.20f) };

        static readonly Color32[] Paint = {
            new Color32(225,224,216,255), new Color32(158,164,169,255), new Color32(84,91,97,255),
            new Color32(32,34,37,255), new Color32(43,56,74,255), new Color32(104,54,57,255),
            new Color32(106,119,109,255), new Color32(154,141,124,255), new Color32(80,102,122,255),
            new Color32(53,73,70,255) };

        static Mesh ShadowQuad()
        {
            var mesh = new Mesh { name = "Street prop contact shadow" };
            mesh.vertices = new[] { new Vector3(-.5f,0,-.5f), new Vector3(-.5f,0,.5f),
                new Vector3(.5f,0,.5f), new Vector3(.5f,0,-.5f) };
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.uv = new[] { new Vector2(-1,-1), new Vector2(-1,1), new Vector2(1,1), new Vector2(1,-1) };
            mesh.triangles = new[] { 0,1,2,0,2,3 };
            mesh.UploadMeshData(true);
            return mesh;
        }

        readonly struct ShadowInstance
        {
            internal readonly Matrix4x4 Matrix;
            internal readonly float Alpha;
            internal readonly bool IsBox;
            internal ShadowInstance(Matrix4x4 matrix, float alpha, bool isBox)
                { Matrix = matrix; Alpha = alpha; IsBox = isBox; }
        }

        readonly struct Instance
        {
            internal readonly Matrix4x4 Matrix;
            internal readonly Color Color;
            internal readonly ShadowInstance Shadow;
            internal Instance(Matrix4x4 matrix, Color color, ShadowInstance shadow)
            {
                Matrix = matrix;
                Color = color;
                Shadow = shadow;
            }
        }

        readonly List<Instance>[] groups = new List<Instance>[6];
        bool disposed;
        static int refCount;
        static Mesh[] sharedMeshes;
        static Material sharedMaterial, sharedShadowMat;
        static Mesh sharedShadowQuad;

        // The Viewer submits tile draws sequentially on the main thread.
        static readonly List<int> casters = new List<int>();
        static readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        const int Limit = 1023;
        static readonly Matrix4x4[] matrices = new Matrix4x4[Limit];
        static readonly Matrix4x4[] shadowMatrices = new Matrix4x4[Limit];
        static readonly Vector4[] shadowColors = new Vector4[Limit];
        static readonly Vector4[] colors = new Vector4[Limit], parameters = new Vector4[Limit];
        static readonly int ColorId = Shader.PropertyToID("_PropColor"), ParamsId = Shader.PropertyToID("_PropParams");

        internal ArenaProps(ArenaRoads roads)
        {
            for (int i = 0; i < groups.Length; i++) groups[i] = new List<Instance>();
            Place(roads);
            if (!sharedMaterial)
            {
                var source = Resources.Load<Material>("ArenaPropInstanced");
                sharedMaterial = source ? new Material(source) : new Material(Shader.Find("Liftoff/ArenaRoad"));
                sharedMaterial.enableInstancing = true;
                sharedMaterial.SetFloat("_SurfaceKind", 4);
            }
            if (!sharedShadowMat)
            {
                sharedShadowMat = new Material(sharedMaterial) { renderQueue = 2990, enableInstancing = true };
                sharedShadowMat.SetFloat("_SurfaceKind", 5);
                sharedShadowMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                sharedShadowMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                sharedShadowMat.SetFloat("_ZWrite", 0);
                sharedShadowMat.SetFloat("_ZOffset", -2f);
            }
            if (!sharedShadowQuad) sharedShadowQuad = ShadowQuad();
            if (sharedMeshes == null) sharedMeshes = new Mesh[groups.Length];
            for (int i = 0; i < sharedMeshes.Length; i++)
                if (!sharedMeshes[i])
                    sharedMeshes[i] = i switch { 0 => Light(), 1 => Hydrant(), 2 => Bench(), _ => Car(i-3) };
            refCount++;
            if (FlightCamera.ViewerDiagnostics || UiTourRunner.Active)
                Debug.Log($"Arena props placed lamps={groups[0].Count} hydrants={groups[1].Count} benches={groups[2].Count} cars={groups[3].Count + groups[4].Count + groups[5].Count}");
        }

        struct CurbSpacing
        {
            public int block;
            public Vector3 previous;
            public float lamp, hydrant, bench, parking;
        }

        void Place(ArenaRoads roads)
        {
            var occupied = new Dictionary<Vector2Int,List<Vector4>>();
            var random = new System.Random(5341);
            float Next(float min, float max) => Mathf.Lerp(min,max,(float)random.NextDouble());
            var spacing = new CurbSpacing[2];
            foreach (var a in roads.CurbAnchors)
            {
                int side = Vector3.Dot(Vector3.Cross(Vector3.up,a.Tangent),a.Outward) > 0 ? 1 : -1;
                Vector3 center = a.LocalPos-a.Outward*(a.RoadWidth*.5f);
                center.y = 0;
                ref var gap = ref spacing[side > 0 ? 1 : 0];
                if (gap.block != a.BlockSeed)
                {
                    gap.block = a.BlockSeed;
                    gap.previous = center;
                    gap.lamp = Next(0,18);
                    gap.hydrant = Next(0,55);
                    gap.bench = Next(0,20);
                    gap.parking = 0;
                }
                float delta = Vector3.Distance(gap.previous,center);
                gap.previous = center;
                gap.lamp -= delta;
                gap.hydrant -= delta;
                gap.bench -= delta;
                gap.parking -= delta;

                bool Add(int kind, float offset, float radius, Vector3 forward, Color color)
                {
                    bool car = kind >= 3;
                    if (a.DistToIntersection < (car ? 9f : kind == 0 ? 8.5f : 5.5f)) return false;
                    Vector3 p = a.LocalPos+a.Outward*offset;
                    if (car && (roads.NearCrossing(new Vector2(p.x, p.z), 6.0f) ||
                                roads.NearCrossing(new Vector2(center.x, center.z), 6.0f))) return false;
                    if (roads.SampleBuildingSdf(p.x,p.z) < (car ? .55f : .75f)) return false;
                    var cell = new Vector2Int(Mathf.FloorToInt(p.x/7),Mathf.FloorToInt(p.z/7));
                    for (int x = -1; x <= 1; x++)
                    for (int y = -1; y <= 1; y++)
                    {
                        if (!occupied.TryGetValue(cell+new Vector2Int(x,y),out var nearby)) continue;
                        foreach (var other in nearby)
                        {
                            float separation = car && other.w > 0 ? 6.8f : radius+other.z;
                            float dx = p.x-other.x, dz = p.z-other.y;
                            if (dx*dx+dz*dz < separation*separation) return false;
                        }
                    }
                    if (!occupied.TryGetValue(cell,out var list)) occupied[cell] = list = new List<Vector4>();
                    list.Add(new Vector4(p.x,p.z,radius,car ? 1 : 0));
                    p.y = roads.SampleDem(p.x,p.z)+(car ? .045f : .20f);
                    Quaternion rot = Quaternion.LookRotation(forward);
                    if (car)
                    {
                        float Height(Vector3 q) => roads.SampleDem(q.x,q.z);
                        float pitch = Height(p+forward*1.4f)-Height(p-forward*1.4f);
                        rot *= Quaternion.Euler(-Mathf.Atan2(pitch,2.8f)*Mathf.Rad2Deg,Next(-1.5f,1.5f),0);
                    }
                    Vector3 scale;
                    float alpha;
                    if (car)
                    {
                        float w = HalfWidth(kind-3), l = HalfLength(kind-3);
                        scale = new Vector3(2*w + 0.22f, 1f, 2*l + 0.24f);
                        alpha = .78f;
                    }
                    else if (kind == 0) { scale = new Vector3(.72f,1f,.72f); alpha = .58f; }
                    else if (kind == 1) { scale = new Vector3(.6f,1f,.6f); alpha = .62f; }
                    else { scale = new Vector3(2f,1f,.85f); alpha = .58f; }
                    var shadow = new ShadowInstance(Matrix4x4.TRS(p + Vector3.up * 0.012f,rot,scale),alpha,car || kind == 2);
                    groups[kind].Add(new Instance(Matrix4x4.TRS(p,rot,Vector3.one),color,shadow));
                    return true;
                }
                if (a.HasSidewalk && a.SidewalkWidth >= .7f)
                {
                    if (gap.lamp <= 0 && Add(0,.55f,.24f,-a.Outward,new Color(.30f,.31f,.30f)))
                        gap.lamp = Next(30,34);
                    if (gap.hydrant <= 0 && Add(1,.58f,.32f,-a.Outward,Bonnet[a.BlockSeed & 3]))
                        gap.hydrant = Next(60,72);
                    if (gap.bench <= 0 && a.IsParkAdjacent && a.SidewalkWidth >= 2 &&
                        Add(2,a.SidewalkWidth-.35f,1,-a.Outward,new Color(.48f,.33f,.22f)))
                        gap.bench = Next(22,28);
                }
                if (gap.parking > 0 || a.DistToIntersection < 9f) continue;
                gap.parking = 6.8f;
                if (random.NextDouble() < (a.IsMajor ? .2 : .45))
                    Add(3+random.Next(3),-1.15f,2.6f,a.Tangent*side,Paint[random.Next(Paint.Length)]);
            }
        }

        internal int Draw(Matrix4x4 fitted, Camera camera, Vector4 sunDir)
        {
            if (disposed || !sharedMaterial || !ArenaDebugConfig.StreetPropsEnabled) return 0;
            ArenaRoads.SyncGlobalFlags();
            sharedMaterial.SetVector(ArenaRoads.Sun,sunDir);
            bool shadows = ArenaDebugConfig.ShadowQualityLevel > 0;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Vector3 eye = camera.transform.position;
            Vector3 camFwd = camera.transform.forward;
            int calls = 0, shadowCount = 0;
            void FlushShadows()
            {
                block.SetVectorArray(ColorId,shadowColors);
                Graphics.DrawMeshInstanced(sharedShadowQuad,0,sharedShadowMat,shadowMatrices,shadowCount,block,
                    ShadowCastingMode.Off,receiveShadows:false,layer:0,camera:camera,lightProbeUsage:LightProbeUsage.Off);
                shadowCount = 0;
                calls++;
            }

            for (int kind = 0; kind < groups.Length; kind++)
            {
                var group = groups[kind];
                float limit = kind switch { 0 => 320f, 1 => 150f, 2 => 160f, _ => 280f };
                bool canCast = shadows && (kind == 0 || kind >= 3);
                var param = new Vector4(-1f, 0f, 0f, kind == 0 ? 1f : 0f);
                int count = 0;
                casters.Clear();
                for (int i = 0; i < group.Count; i++)
                {
                    var item = group[i];
                    Vector3 delta = fitted.MultiplyPoint3x4(item.Matrix.GetColumn(3)) - eye;
                    float d = delta.sqrMagnitude;
                    if (d > limit * limit || Vector3.Dot(delta, camFwd) < -10f) continue;
                    if (canCast && d <= 65f * 65f) casters.Add(i);
                    else Add(item, false);
                }
                if (count > 0) FlushProps(false);
                foreach (int i in casters) Add(group[i], true);
                if (count > 0) FlushProps(true);

                void FlushProps(bool cast)
                {
                    block.SetVectorArray(ColorId,colors);
                    block.SetVectorArray(ParamsId,parameters);
                    Graphics.DrawMeshInstanced(sharedMeshes[kind],0,sharedMaterial,matrices,count,block,
                        cast ? ShadowCastingMode.On : ShadowCastingMode.Off,shadows,0,camera,LightProbeUsage.Off);
                    count = 0;
                    calls++;
                }

                void Add(in Instance item, bool cast)
                {
                    Color color = linear ? item.Color.linear : item.Color;
                    color.a = 1f;
                    shadowMatrices[shadowCount] = fitted*item.Shadow.Matrix;
                    shadowColors[shadowCount++] = new Vector4(item.Shadow.IsBox ? 1f : 0f, 0f, 0f, item.Shadow.Alpha);
                    if (shadowCount == Limit) FlushShadows();
                    matrices[count] = fitted*item.Matrix;
                    parameters[count] = param;
                    colors[count++] = color;
                    if (count == Limit) FlushProps(cast);
                }
            }
            if (shadowCount > 0) FlushShadows();
            return calls;
        }

        internal void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (--refCount != 0) return;
            foreach (var mesh in sharedMeshes) Object.Destroy(mesh);
            Object.Destroy(sharedShadowQuad);
            Object.Destroy(sharedShadowMat);
            Object.Destroy(sharedMaterial);
            sharedMeshes = null;
            sharedShadowQuad = null;
            sharedMaterial = sharedShadowMat = null;
        }
    }
}
