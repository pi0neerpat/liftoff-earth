// Wire format shared by both plugins (compiled into each). Meaning and units: docs/DRONE_CONTRACT.md.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

namespace LiftoffPassthru
{
    internal static class Wire
    {
        public const uint Magic = 0x3154504C;     // "LPT1"
        public const ushort Version = 2;
        public const int PortHost = 47630;        // the host (viewer) listens: state from Liftoff
        public const int PortLiftoff = 47631;     // Liftoff listens: world and control from the host
        public const int MaxPacket = 60000;       // stay under the 65507-byte UDP limit
        public static readonly int PlatformMaxPacket = System.Environment.OSVersion.Platform == System.PlatformID.Win32NT ? 60000 : 8192;
        public static readonly int ObjectPartCapacity = Math.Max(1, Math.Min(480, (PlatformMaxPacket - HeaderSize - 40) / 96));
        public static readonly int MeshChunkCapacity = Math.Max(512, Math.Min(50000, PlatformMaxPacket - HeaderSize - 32));

        // Liftoff -> host
        public const byte Status = 1, Model = 2, Pose = 3, NeedMesh = 4;
        // host -> Liftoff
        public const byte Link = 10, Unlink = 11, Goggles = 12, Settings = 13, Tile = 14, Objects = 15, MeshBlob = 16, Reset = 17, Ground = 18;

        // Pose flags
        public const byte FlagLinked = 1, FlagGoggles = 2, FlagSpawned = 4;
        // Optional v2 flags. Earlier peers ignore these bits and infer mode from the camera offset.
        public const byte FlagCameraMode = 8, FlagExternalCamera = 16;
        public const byte FlagPortalPhase = 32; // Toggles after each applied teleport, in the existing v2 flags byte.

        // Status states
        public const byte StateMenu = 0, StateFlight = 1, StateLinked = 2;

        // Object shapes, categories and flags
        public const byte ShapeBox = 1, ShapeSphere = 2, ShapeCapsule = 3, ShapeMesh = 4;
        public const byte CatOther = 0, CatTree = 1, CatRock = 2, CatWood = 3, CatStone = 4, CatMetal = 5, CatCreature = 6, CatVehicle = 7;
        public const int CategoryCount = 8;
        public const byte ObjDynamic = 1, ObjConvex = 2;

        public static readonly string[] CategoryNames = { "Other", "Tree", "Rock", "Wood", "Stone", "Metal", "Creature", "Vehicle" };

        /// <summary>Seconds on the machine-wide QPC clock: comparable between the two game processes.</summary>
        public static double Now() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        public static BinaryWriter Begin(MemoryStream ms, byte type, uint seq, BinaryWriter writer = null)
        {
            ms.SetLength(0);
            var w = writer ?? new BinaryWriter(ms, Encoding.UTF8, true);
            w.Write(Magic); w.Write(Version); w.Write(type); w.Write(seq); w.Write(Now());
            return w;
        }

        public const int HeaderSize = 19;

        /// <summary>Reads the header; false for foreign or other-version packets.</summary>
        public static bool Open(byte[] data, int length, out BinaryReader r, out byte type, out uint seq, out double time)
        {
            r = null; type = 0; seq = 0; time = 0;
            if (length < HeaderSize) return false;
            r = new BinaryReader(new MemoryStream(data, 0, length, false), Encoding.UTF8);
            return ReadHeader(r, out type, out seq, out time);
        }

        public static bool ReadHeader(BinaryReader r, out byte type, out uint seq, out double time)
        {
            type = 0; seq = 0; time = 0;
            if (r.BaseStream.Length - r.BaseStream.Position < HeaderSize ||
                r.ReadUInt32() != Magic || r.ReadUInt16() != Version) return false;
            type = r.ReadByte(); seq = r.ReadUInt32(); time = r.ReadDouble();
            return true;
        }

        /// <summary>True when data carries our magic header, returning its protocol version (even if mismatched).</summary>
        public static bool TryPeekVersion(byte[] data, int length, out ushort version)
        {
            version = 0;
            if (data == null || length < 6) return false;
            uint magic = (uint)(data[0] | (data[1] << 8) | (data[2] << 16) | (data[3] << 24));
            if (magic != Magic) return false;
            version = (ushort)(data[4] | (data[5] << 8));
            return true;
        }

        public static void Write(this BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        public static void Write(this BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
        public static void WriteD(this BinaryWriter w, Vector3 v) { w.Write((double)v.x); w.Write((double)v.y); w.Write((double)v.z); }
        public static Vector3 ReadV3(this BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        public static Vector3 ReadD3(this BinaryReader r) => new Vector3((float)r.ReadDouble(), (float)r.ReadDouble(), (float)r.ReadDouble());
        public static Quaternion ReadQ(this BinaryReader r) => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        public static uint Fnv(byte[] data, int offset, int count, uint h = 2166136261)
        {
            for (int i = offset; i < offset + count; i++) { h ^= data[i]; h *= 16777619; }
            return h;
        }

        public static uint Fnv(string s, uint h = 2166136261)
        {
            foreach (char c in s) { h ^= c; h *= 16777619; }
            return h;
        }
    }

    /// <summary>Non-blocking UDP endpoint on 127.0.0.1 only.</summary>
    internal sealed class Endpoint : IDisposable
    {
        private readonly UdpClient _udp;
        private readonly IPEndPoint _peer;
        private IPEndPoint _from = new IPEndPoint(IPAddress.Loopback, 0);
        private EndPoint _bufferedFrom = new IPEndPoint(IPAddress.Loopback, 0);
        public int SendFailures { get; private set; }

        public Endpoint(int listenPort, int peerPort)
        {
            _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, listenPort));
            _udp.Client.ReceiveBufferSize = 8 << 20;
            _udp.Client.SendBufferSize = 4 << 20;
            _peer = new IPEndPoint(IPAddress.Loopback, peerPort);
            // Windows reports ICMP "port unreachable" from an earlier send as a receive error; turn that off.
            const int SIO_UDP_CONNRESET = -1744830452;
            // SIO_UDP_CONNRESET is a Windows-only Winsock control code. Unix sockets do not need it.
            if (System.Environment.OSVersion.Platform == System.PlatformID.Win32NT)
                try { _udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
        }

        public void Send(MemoryStream ms)
        {
            try { _udp.Send(ms.GetBuffer(), (int)ms.Length, _peer); } catch (SocketException) { SendFailures++; }
        }

        public bool TryReceive(out byte[] data)
        {
            data = null;
            try
            {
                if (_udp.Available <= 0) return false;
                data = _udp.Receive(ref _from);
                return data != null;
            }
            catch (SocketException) { return false; }
        }

        public bool TryReceive(byte[] buffer, out int length)
        {
            length = 0;
            try
            {
                if (_udp.Available <= 0) return false;
                length = _udp.Client.ReceiveFrom(buffer, ref _bufferedFrom);
                return length > 0;
            }
            catch (SocketException) { return false; }
        }

        public void Dispose() => _udp.Close();
    }
}
