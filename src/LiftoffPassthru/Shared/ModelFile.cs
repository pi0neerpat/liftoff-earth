// Drone model exchanged through a folder on disk (model.bin + PNG textures). Liftoff writes it from the live drone
// at link time; the viewer reads it. Plain data only, so both sides share this file.
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class ModelFile
    {
        public const uint Magic = 0x314D504C;   // "LPM1"

        public sealed class Node
        {
            public string Name;
            public int Parent = -1;
            public Vector3 Pos;
            public Quaternion Rot = Quaternion.identity;
            public Vector3 Scale = Vector3.one;
            public bool Active = true;
            public byte Layer;              // Liftoff layer: the viewer hides the node when Liftoff's camera culls it
        }

        public sealed class MeshData
        {
            public string Name;
            public Vector3[] Vertices = new Vector3[0];
            public Vector3[] Normals;       // null = recalculate
            public Vector2[] Uv;            // null = none
            public List<int[]> Submeshes = new List<int[]>();
            public int TriangleCount
            {
                get
                {
                    int count = 0;
                    foreach (var submesh in Submeshes) count += submesh.Length / 3;
                    return count;
                }
            }
        }

        public sealed class Mat
        {
            public string Name;
            public Color Color = Color.white;
            public string Texture = "";     // file name in the model folder, "" = none
            public Vector2 Tiling = Vector2.one, Offset = Vector2.zero;
            public byte Blend;              // 0 opaque, 1 cutout, 2 transparent
            public Color Emission = Color.black;
        }

        public sealed class Rend
        {
            public int Node, Mesh;
            public int[] Materials = new int[0];
            public bool Enabled = true;
        }

        public sealed class Prop
        {
            public int Node;
            public bool Clockwise;
        }

        public string DroneName = "";
        public readonly List<Node> Nodes = new List<Node>();
        public readonly List<MeshData> Meshes = new List<MeshData>();
        public readonly List<Mat> Materials = new List<Mat>();
        public readonly List<Rend> Renderers = new List<Rend>();
        public readonly List<Prop> Props = new List<Prop>();

        public void Save(Stream stream)
        {
            using (var w = new BinaryWriter(stream, Encoding.UTF8, true))
            {
                w.Write(Magic);
                w.Write(DroneName);
                w.Write(Nodes.Count);
                foreach (var n in Nodes)
                {
                    w.Write(n.Name); w.Write(n.Parent); w.Write(n.Pos); w.Write(n.Rot); w.Write(n.Scale);
                    w.Write(n.Active); w.Write(n.Layer);
                }
                w.Write(Meshes.Count);
                foreach (var m in Meshes)
                {
                    w.Write(m.Name);
                    w.Write(m.Vertices.Length);
                    foreach (var v in m.Vertices) w.Write(v);
                    w.Write(m.Normals != null && m.Normals.Length == m.Vertices.Length);
                    if (m.Normals != null && m.Normals.Length == m.Vertices.Length) foreach (var v in m.Normals) w.Write(v);
                    w.Write(m.Uv != null && m.Uv.Length == m.Vertices.Length);
                    if (m.Uv != null && m.Uv.Length == m.Vertices.Length) foreach (var v in m.Uv) { w.Write(v.x); w.Write(v.y); }
                    w.Write(m.Submeshes.Count);
                    foreach (var s in m.Submeshes) { w.Write(s.Length); foreach (int i in s) w.Write(i); }
                }
                w.Write(Materials.Count);
                foreach (var m in Materials)
                {
                    w.Write(m.Name); WriteColor(w, m.Color); w.Write(m.Texture);
                    w.Write(m.Tiling.x); w.Write(m.Tiling.y); w.Write(m.Offset.x); w.Write(m.Offset.y);
                    w.Write(m.Blend); WriteColor(w, m.Emission);
                }
                w.Write(Renderers.Count);
                foreach (var r in Renderers)
                {
                    w.Write(r.Node); w.Write(r.Mesh); w.Write(r.Materials.Length);
                    foreach (int i in r.Materials) w.Write(i);
                    w.Write(r.Enabled);
                }
                w.Write(Props.Count);
                foreach (var p in Props) { w.Write(p.Node); w.Write(p.Clockwise); }
            }
        }

        public static ModelFile Load(string path)
        {
            var f = new ModelFile();
            using (var r = new BinaryReader(File.OpenRead(path), Encoding.UTF8))
            {
                if (r.ReadUInt32() != Magic) throw new IOException("not a drone model: " + path);
                f.DroneName = r.ReadString();
                int n = ReadCount(r, "nodes", 47);
                if (n == 0 || n > ushort.MaxValue + 1)
                    throw new InvalidDataException($"Invalid drone node count {n}");
                for (int i = 0; i < n; i++)
                {
                    var node = new Node { Name = r.ReadString(), Parent = r.ReadInt32(), Pos = r.ReadV3(), Rot = r.ReadQ(), Scale = r.ReadV3() };
                    node.Active = r.ReadBoolean(); node.Layer = r.ReadByte();
                    if (node.Parent < -1 || node.Parent >= i || node.Layer > 31)
                        throw new InvalidDataException($"Invalid parent or layer for drone node {i}");
                    f.Nodes.Add(node);
                }
                n = ReadCount(r, "meshes", 11);
                for (int i = 0; i < n; i++)
                {
                    var m = new MeshData { Name = r.ReadString() };
                    int vc = ReadCount(r, $"vertices in {m.Name}", 12);
                    m.Vertices = new Vector3[vc];
                    for (int k = 0; k < vc; k++) m.Vertices[k] = r.ReadV3();
                    if (r.ReadBoolean())
                    {
                        CheckCount(r, $"normals in {m.Name}", vc, 12);
                        m.Normals = new Vector3[vc];
                        for (int k = 0; k < vc; k++) m.Normals[k] = r.ReadV3();
                    }
                    if (r.ReadBoolean())
                    {
                        CheckCount(r, $"UVs in {m.Name}", vc, 8);
                        m.Uv = new Vector2[vc];
                        for (int k = 0; k < vc; k++) m.Uv[k] = new Vector2(r.ReadSingle(), r.ReadSingle());
                    }
                    int sc = ReadCount(r, $"submeshes in {m.Name}", 4);
                    for (int s = 0; s < sc; s++)
                    {
                        var idx = new int[ReadCount(r, $"indices in {m.Name} submesh {s}", 4)];
                        if (idx.Length % 3 != 0) throw new InvalidDataException($"Incomplete triangle in {m.Name} submesh {s}");
                        for (int k = 0; k < idx.Length; k++)
                        {
                            idx[k] = r.ReadInt32();
                            if ((uint)idx[k] >= (uint)vc)
                                throw new InvalidDataException($"Vertex index {idx[k]} out of range in {m.Name} submesh {s}");
                        }
                        m.Submeshes.Add(idx);
                    }
                    f.Meshes.Add(m);
                }
                n = ReadCount(r, "materials", 51);
                for (int i = 0; i < n; i++)
                {
                    var m = new Mat { Name = r.ReadString(), Color = ReadColor(r), Texture = r.ReadString() };
                    m.Tiling = new Vector2(r.ReadSingle(), r.ReadSingle());
                    m.Offset = new Vector2(r.ReadSingle(), r.ReadSingle());
                    m.Blend = r.ReadByte(); m.Emission = ReadColor(r);
                    f.Materials.Add(m);
                }
                n = ReadCount(r, "renderers", 13);
                for (int i = 0; i < n; i++)
                {
                    var rend = new Rend { Node = r.ReadInt32(), Mesh = r.ReadInt32() };
                    if ((uint)rend.Node >= (uint)f.Nodes.Count || (uint)rend.Mesh >= (uint)f.Meshes.Count)
                        throw new InvalidDataException($"Invalid node or mesh for renderer {i}");
                    rend.Materials = new int[ReadCount(r, $"materials on renderer {i}", 4)];
                    for (int k = 0; k < rend.Materials.Length; k++) rend.Materials[k] = r.ReadInt32();
                    foreach (int material in rend.Materials)
                        if (material < -1 || material >= f.Materials.Count)
                            throw new InvalidDataException($"Invalid material {material} on renderer {i}");
                    rend.Enabled = r.ReadBoolean();
                    f.Renderers.Add(rend);
                }
                n = ReadCount(r, "propellers", 5);
                if (n > byte.MaxValue) throw new InvalidDataException($"Invalid propeller count {n}");
                for (int i = 0; i < n; i++)
                {
                    var prop = new Prop { Node = r.ReadInt32(), Clockwise = r.ReadBoolean() };
                    if ((uint)prop.Node >= (uint)f.Nodes.Count) throw new InvalidDataException($"Invalid node for propeller {i}");
                    f.Props.Add(prop);
                }
            }
            return f;
        }

        private static int ReadCount(BinaryReader r, string label, int bytesPerItem)
        {
            int count = r.ReadInt32();
            CheckCount(r, label, count, bytesPerItem);
            return count;
        }

        private static void CheckCount(BinaryReader r, string label, int count, int bytesPerItem)
        {
            if (count < 0 || (long)count * bytesPerItem > r.BaseStream.Length - r.BaseStream.Position)
                throw new InvalidDataException($"Invalid {label} count {count}");
        }

        private static void WriteColor(BinaryWriter w, Color c) { w.Write(c.r); w.Write(c.g); w.Write(c.b); w.Write(c.a); }
        private static Color ReadColor(BinaryReader r) => new Color(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }
}
