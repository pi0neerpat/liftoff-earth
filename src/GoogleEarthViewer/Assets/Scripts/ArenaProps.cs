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

            internal void Box(int part, Vector3 center, float w, float h, float d, float tilt = 0)
            {
                var rot = Quaternion.Euler(tilt,0,0);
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

            internal Mesh Finish(string name, int count = 2, float aoHeight = 0.45f)
            {
                var mesh = new Mesh { name = name, subMeshCount = count };
                mesh.SetVertices(vertices);
                var colors = new List<Color>(vertices.Count);
                foreach (var v in vertices)
                    colors.Add(new Color(1f,1f,1f,Mathf.Lerp(0.32f,1f,Mathf.SmoothStep(0f,1f,v.y/aoHeight))));
                mesh.SetColors(colors);
                for (int i = 0; i < count; i++) mesh.SetTriangles(faces[i],i,false);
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
            return g.Finish("Streetlight");
        }

        static Mesh Hydrant()
        {
            var g = new Geometry();
            void Ring(int part, float y, float top, float r, float end = -1, int sides = 12) =>
                g.Tube(part,Vector3.up*y,Vector3.up*top,r,end,sides);
            Ring(0,0,.09f,.19f); Ring(0,.09f,.57f,.123f);
            for (int i = 0; i < 10; i++)
            {
                float a = i*Mathf.PI/5;
                var p = new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*.12f;
                g.Tube(0,p+Vector3.up*.1f,p+Vector3.up*.34f,.015f,-1,6);
            }
            foreach (Vector3 dir in new[] { Vector3.left, Vector3.right, Vector3.forward })
            {
                Vector3 p = Vector3.up*.43f;
                g.Tube(0,p,p+dir*.2f,.075f);
                g.Tube(1,p+dir*.2f,p+dir*.24f,.088f);
                g.Tube(1,p+dir*.24f,p+dir*.27f,.038f,-1,6);
            }
            Ring(1,.56f,.62f,.16f); Ring(1,.62f,.71f,.145f,.075f); Ring(1,.71f,.78f,.052f,-1,6);
            return g.Finish("Hydrant");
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
            return g.Finish("Park bench");
        }

        static float HalfLength(int type) => type == 0 ? 2.31f : type == 2 ? 2.38f : 2.03f;
        static float HalfWidth(int type) => type == 2 ? .94f : .88f;

        static Mesh Car(int type)
        {
            var g = new Geometry();
            bool suv = type == 2, sedan = type == 0;
            float l = HalfLength(type), w = HalfWidth(type);
            float belt = suv ? 1.08f : .92f, roof = sedan ? 1.39f : suv ? 1.76f : 1.5f;
            float rear = sedan ? -1.65f : -l+.12f, back = sedan ? -.93f : rear+.29f;
            g.Shell(0,new Vector4(w-.09f,.32f,-l+.1f,l-.1f),new Vector4(w,.5f,-l,l),
                new Vector4(w,belt-.13f,-l+.03f,l-.04f),new Vector4(w-.08f,belt,-l+.15f,l-.23f));
            float front = suv ? 1.31f : 1.4f, brow = suv ? .71f : .48f;
            g.Shell(1,new Vector4(w-.09f,belt-.01f,rear,front),
                new Vector4(w-.16f,Mathf.Lerp(belt,roof,.58f),Mathf.Lerp(rear,back,.5f),Mathf.Lerp(front,brow,.53f)),
                new Vector4(w-.23f,roof,back,brow));
            g.Shell(0,new Vector4(w-.22f,roof-.02f,back-.03f,brow+.03f),
                new Vector4(w-.26f,roof+.052f,back+.05f,brow-.05f));
            g.Box(2,new Vector3(0,.31f,0),w*1.84f,.2f,2*l-.3f);
            float r = suv ? .36f : .31f, wheelZ = l-.78f;
            foreach (int side in new[] { -1,1 })
            {
                g.Box(0,new Vector3(0,.45f,side*(l-.04f)),2*w-.24f,.17f,.18f);
                g.Box(2,new Vector3(side*(w-.055f),.345f,0),.12f,.105f,2*(wheelZ-r));
                g.Box(0,new Vector3(side*(w+.01f),belt+.095f,.94f),.25f,.105f,.145f);
                g.Box(1,new Vector3(side*(w+.035f),belt+.095f,.862f),.175f,.075f,.02f);
                g.Box(4,new Vector3(side*.55f,belt-.21f,l-.025f),.38f,.105f,.085f);
                g.Box(5,new Vector3(side*.55f,belt-.21f,-l+.02f),.35f,.13f,.085f);
                Vector3 outward = Vector3.right*side;
                foreach (int axle in new[] { -1,1 })
                {
                    var p = new Vector3(side*(w-.2f),r,axle*wheelZ);
                    g.Tube(2,p,p+outward*.235f,r,-1,20);
                    g.Tube(3,p+outward*.23f,p+outward*.245f,r*.68f,-1,20);
                    g.Tube(2,p+outward*.244f,p+outward*.248f,r*.54f,-1,20);
                    g.Tube(3,p+outward*.247f,p+outward*.26f,r*.21f,-1,10);
                    // Only the outboard faces of the spokes and wheel arch are visible.
                    Vector3 WheelPoint(float a, float radius, float x) =>
                        p+outward*x+new Vector3(0,Mathf.Sin(a),side*Mathf.Cos(a))*radius;
                    for (int k = 0; k < 5; k++)
                    {
                        float a = k*Mathf.PI*.4f;
                        g.Face(3,WheelPoint(a-.28f,r*.15f,.25f),WheelPoint(a+.28f,r*.15f,.25f),
                            WheelPoint(a+.11f,r*.57f,.25f),WheelPoint(a-.11f,r*.57f,.25f));
                    }
                    for (int k = 0; k < 10; k++)
                    {
                        float a = k*Mathf.PI/10, b = (k+1)*Mathf.PI/10;
                        g.Face(2,WheelPoint(a,r,.235f),WheelPoint(b,r,.235f),
                            WheelPoint(b,r+.064f,.195f),WheelPoint(a,r+.064f,.195f));
                    }
                }
            }
            return g.Finish(sedan ? "Sedan" : suv ? "SUV" : "Hatchback",6);
        }

        static readonly Color32[] Paint = {
            new Color32(225,224,216,255), new Color32(158,164,169,255), new Color32(84,91,97,255),
            new Color32(66,67,69,255), new Color32(43,56,74,255), new Color32(104,54,57,255),
            new Color32(106,119,109,255), new Color32(154,141,124,255), new Color32(80,102,122,255),
            new Color32(40,43,45,255) };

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
            internal ShadowInstance(Matrix4x4 matrix, float alpha) { Matrix = matrix; Alpha = alpha; }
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

        readonly Mesh[] meshes;
        readonly List<Instance>[] groups = new List<Instance>[6];
        readonly List<int> casters = new List<int>();
        readonly Material material, shadowMat;
        readonly Mesh shadowQuad = ShadowQuad();
        readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
        const int Limit = 1023;
        readonly Matrix4x4[] matrices = new Matrix4x4[Limit];
        readonly Matrix4x4[] shadowMatrices = new Matrix4x4[Limit];
        readonly Vector4[] shadowColors = new Vector4[Limit];
        readonly Vector4[] colors = new Vector4[Limit], parameters = new Vector4[Limit];
        static readonly int ColorId = Shader.PropertyToID("_PropColor"), ParamsId = Shader.PropertyToID("_PropParams");

        internal ArenaProps(ArenaRoads roads)
        {
            var source = Resources.Load<Material>("ArenaPropInstanced");
            material = source ? new Material(source) : new Material(Shader.Find("Liftoff/ArenaRoad"));
            material.enableInstancing = true;
            material.SetFloat("_SurfaceKind", 4);
            shadowMat = new Material(material) { renderQueue = 2990, enableInstancing = true };
            shadowMat.SetFloat("_SurfaceKind", 5);
            shadowMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            shadowMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            shadowMat.SetFloat("_ZWrite", 0);
            shadowMat.SetFloat("_ZOffset", -1);
            meshes = new[] { Light(), Hydrant(), Bench(), Car(0), Car(1), Car(2) };
            for (int i = 0; i < groups.Length; i++) groups[i] = new List<Instance>();
            Place(roads);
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
                    if (a.DistToIntersection < (car || kind == 0 ? 8.5f : 5.5f)) return false;
                    Vector3 p = a.LocalPos+a.Outward*offset;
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
                        scale = new Vector3(2*w+.55f,1f,2*l+.65f);
                        alpha = .56f;
                    }
                    else if (kind == 0) { scale = new Vector3(.95f,1f,.95f); alpha = .42f; }
                    else if (kind == 1) { scale = new Vector3(.85f,1f,.85f); alpha = .46f; }
                    else { scale = new Vector3(2.15f,1f,1.05f); alpha = .42f; }
                    var shadow = new ShadowInstance(Matrix4x4.TRS(p+Vector3.up*.008f,rot,scale),alpha);
                    groups[kind].Add(new Instance(Matrix4x4.TRS(p,rot,Vector3.one),color,shadow));
                    return true;
                }
                if (a.HasSidewalk && a.SidewalkWidth >= .7f)
                {
                    if (gap.lamp <= 0 && Add(0,.55f,.24f,-a.Outward,new Color(.30f,.31f,.30f)))
                        gap.lamp = Next(30,34);
                    if (gap.hydrant <= 0 && Add(1,.58f,.32f,-a.Outward,a.BlockSeed % 7 == 0
                        ? new Color(.58f,.19f,.15f) : new Color(.76f,.74f,.69f)))
                        gap.hydrant = Next(60,72);
                    if (gap.bench <= 0 && a.IsParkAdjacent && a.SidewalkWidth >= 2 &&
                        Add(2,a.SidewalkWidth-.35f,1,-a.Outward,new Color(.48f,.33f,.22f)))
                        gap.bench = Next(22,28);
                }
                if (gap.parking > 0 || a.DistToIntersection < 8.5f) continue;
                gap.parking = 6.8f;
                if (random.NextDouble() < (a.IsMajor ? .2 : .45))
                    Add(3+random.Next(3),-1.15f,2.6f,a.Tangent*side,Paint[random.Next(Paint.Length)]);
            }
        }

        int Flush(int kind, int count, Camera camera, bool cast, bool receive)
        {
            Mesh mesh = meshes[kind];
            for (int part = 0; part < mesh.subMeshCount; part++)
            {
                Vector4 param;
                Color tint = Color.white;
                if (part == 0)
                    param = kind == 0 ? new Vector4(.68f,.42f,0,1) : kind == 1 ? new Vector4(.38f,.56f,0,0)
                        : kind == 2 ? new Vector4(0,.68f,0,0) : new Vector4(.45f,.24f,0,0);
                else if (kind == 0) { tint = new Color(.92f,.88f,.78f); param = new Vector4(0,.35f,.22f,0); }
                else if (kind == 1) { tint = new Color(.46f,.39f,.28f); param = new Vector4(.7f,.34f,0,0); }
                else if (kind == 2) { tint = new Color(.17f,.18f,.18f); param = new Vector4(.55f,.71f,0,0); }
                else if (part == 1) { tint = new Color(.13f,.18f,.21f); param = new Vector4(.1f,.08f,0,0); }
                else if (part == 2) { tint = new Color(.09f,.09f,.095f); param = new Vector4(0,.85f,0,0); }
                else if (part == 3) { tint = new Color(.69f,.70f,.71f); param = new Vector4(.8f,.29f,0,0); }
                else if (part == 4) { tint = new Color(.93f,.9f,.81f); param = new Vector4(.15f,.18f,.14f,0); }
                else { tint = new Color(.58f,.09f,.12f); param = new Vector4(.12f,.22f,.1f,0); }
                if (QualitySettings.activeColorSpace == ColorSpace.Linear) tint = tint.linear;
                for (int i = 0; i < count; i++)
                {
                    if (part != 0) colors[i] = tint;
                    parameters[i] = param;
                }
                block.SetVectorArray(ColorId,colors);
                block.SetVectorArray(ParamsId,parameters);
                Graphics.DrawMeshInstanced(mesh,part,material,matrices,count,block,
                    cast ? ShadowCastingMode.On : ShadowCastingMode.Off,receive,0,camera,LightProbeUsage.Off);
            }
            block.SetVectorArray(ColorId,shadowColors);
            Graphics.DrawMeshInstanced(shadowQuad,0,shadowMat,shadowMatrices,count,block,
                ShadowCastingMode.Off,receiveShadows:false,layer:0,camera:camera,lightProbeUsage:LightProbeUsage.Off);
            return mesh.subMeshCount + 1;
        }

        internal int Draw(Matrix4x4 fitted, Camera camera, Vector4 sunDir)
        {
            if (!ArenaDebugConfig.StreetPropsEnabled) return 0;
            ArenaRoads.SyncGlobalFlags();
            material.SetVector(ArenaRoads.Sun,sunDir);
            bool shadows = ArenaDebugConfig.ShadowQualityLevel > 0;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Vector3 eye = camera.transform.position;
            Vector3 camFwd = camera.transform.forward;
            int calls = 0;
            for (int kind = 0; kind < groups.Length; kind++)
            {
                var group = groups[kind];
                float limit = kind switch { 0 => 320f, 1 => 150f, 2 => 160f, _ => 280f };
                bool canCast = shadows && (kind == 0 || kind >= 3);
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
                if (count > 0) calls += Flush(kind,count,camera,false,shadows);
                count = 0;
                foreach (int i in casters) Add(group[i], true);
                if (count > 0) calls += Flush(kind,count,camera,true,shadows);

                void Add(in Instance item, bool cast)
                {
                    Color color = linear ? item.Color.linear : item.Color;
                    color.a = 1f;
                    shadowMatrices[count] = fitted*item.Shadow.Matrix;
                    shadowColors[count] = new Vector4(0,0,0,item.Shadow.Alpha);
                    matrices[count] = fitted*item.Matrix;
                    colors[count++] = color;
                    if (count == Limit) { calls += Flush(kind,count,camera,cast,shadows); count = 0; }
                }
            }
            return calls;
        }

        internal void Dispose()
        {
            foreach (var mesh in meshes) Object.Destroy(mesh);
            Object.Destroy(shadowQuad);
            Object.Destroy(shadowMat);
            Object.Destroy(material);
        }
    }
}
