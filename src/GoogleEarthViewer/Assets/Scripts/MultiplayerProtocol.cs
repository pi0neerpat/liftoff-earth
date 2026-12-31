using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;

namespace LiftoffPassthru
{
    internal enum MultiplayerRole { Offline, Host, Client }
    internal enum MultiplayerModeId : byte { FreeRoam = 0, Race = 1 }
    internal enum MpPacketKind : byte
    {
        Hello = 1, Welcome = 2, Reject = 3, Leave = 4, Ping = 5, Pong = 6,
        Pose = 7, Roster = 8, ReliableChunk = 9, Ack = 10, LanBeacon = 11
    }

    internal struct MpHeader
    {
        public uint Magic;
        public byte Version;
        public MpPacketKind Kind;
        public ushort Flags;
    }

    internal interface IMpPacket
    {
        MpPacketKind Kind { get; }
        void Transfer(MpProtocol.Codec c);
    }

    internal static class MpProtocol
    {
        public const uint Magic = 0x4C454D50u;
        public const byte ProtocolVersion = 1;
        public const int DefaultHostPort = 47640;
        public const int LanBeaconPort = 47641;
        public const int MaxPlayers = 8;
        public const int MaxChunkPayloadBytes = 1000;
        public const int MaxReliableChunks = 64;
        public const int MaxDatagramBytes = 1200;
        public const int HeaderSize = 8;
        public const int PosePacketSize = 78;
        public const byte Linked = 1, Paused = 2, InBuilder = 4, Racing = 8, Spectating = 16;
        public const byte CourseSnapshotJson = 1, RaceStateJson = 2, RaceEventJson = 3, NoticeText = 4;
        internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static bool IsReservedPort(int port) => port == Wire.PortHost || port == Wire.PortLiftoff;
        public static bool IsValidGamePort(int port) => port >= 1 && port <= 65535 && !IsReservedPort(port);
        public static float LocalYToSea(float localY, double georefHeight) => localY + (float)georefHeight;
        public static float SeaYToLocal(float ySea, double georefHeight) => ySea - (float)georefHeight;
        internal static bool Newer(uint seq, uint previous) => unchecked((int)(seq - previous)) > 0;
        internal static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        public static bool TryParseEndpoint(string input, int defaultPort, out string host, out int port, out string error)
        {
            host = (input ?? "").Trim();
            port = defaultPort;
            error = "Enter a host name or IP address and an optional port.";
            string suffix = null;
            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                int end = host.IndexOf(']');
                if (end < 2) return false;
                if (end + 1 < host.Length)
                {
                    if (host[end + 1] != ':') return false;
                    suffix = host.Substring(end + 2);
                }
                host = host.Substring(1, end - 1);
                if (!IPAddress.TryParse(host, out var ip) || ip.AddressFamily != AddressFamily.InterNetworkV6) return false;
            }
            else
            {
                int colon = host.IndexOf(':');
                if (colon >= 0 && colon == host.LastIndexOf(':'))
                {
                    suffix = host.Substring(colon + 1);
                    host = host.Substring(0, colon);
                }
                if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return false;
            }
            error = "Choose a port from 1 to 65535 excluding Liftoff ports 47630 and 47631.";
            if (suffix != null && !int.TryParse(suffix, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out port)) return false;
            if (!IsValidGamePort(port)) return false;
            error = null;
            return true;
        }

        public static string TruncateUtf8(string value, int maxBytes)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var result = new StringBuilder();
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                if (char.IsControl(ch) || char.IsLowSurrogate(ch)) continue;
                bool pair = char.IsHighSurrogate(ch);
                if (pair && !char.IsSurrogatePair(value, i)) continue;
                maxBytes -= pair ? 4 : ch < 128 ? 1 : ch < 2048 ? 2 : 3;
                if (maxBytes < 0) break;
                result.Append(ch);
                if (pair) result.Append(value[++i]);
            }
            return result.ToString();
        }

        internal static Quaternion Normalize(Quaternion q)
        {
            float n = Quaternion.Dot(q, q);
            if (!Finite(n) || n < 1e-6f) return Quaternion.identity;
            float scale = 1f / Mathf.Sqrt(n);
            return new Quaternion(q.x * scale, q.y * scale, q.z * scale, q.w * scale);
        }

        // Each packet defines its wire order once for both directions.
        internal sealed class Codec
        {
            readonly byte[] data;
            public readonly bool Reading;
            public int Offset { get; private set; }

            public Codec(byte[] input)
            {
                Reading = input != null;
                data = input ?? new byte[MaxDatagramBytes];
            }

            public byte[] Result() => data.AsSpan(0, Offset).ToArray();
            public static void Require(bool ok) { if (!ok) throw new InvalidDataException(); }

            ulong Bits(ulong value, int size)
            {
                Require(size <= data.Length - Offset);
                if (Reading)
                {
                    value = 0;
                    for (int i = 0; i < size; i++) value |= (ulong)data[Offset++] << (8 * i);
                }
                else
                    for (int i = 0; i < size; i++) data[Offset++] = unchecked((byte)(value >> (8 * i)));
                return value;
            }

            public void Field(ref byte v) => v = (byte)Bits(v, 1);
            public void Field(ref ushort v) => v = (ushort)Bits(v, 2);
            public void Field(ref uint v) => v = (uint)Bits(v, 4);
            public void Field(ref float v)
            {
                v = BitConverter.Int32BitsToSingle(unchecked((int)Bits((uint)BitConverter.SingleToInt32Bits(v), 4)));
                Require(Finite(v));
            }
            public void Field(ref double v)
            {
                v = BitConverter.Int64BitsToDouble(unchecked((long)Bits((ulong)BitConverter.DoubleToInt64Bits(v), 8)));
                Require(Finite(v));
            }
            public void Field(ref MultiplayerModeId mode)
            {
                mode = (MultiplayerModeId)Bits((byte)mode, 1);
                Require(mode == MultiplayerModeId.FreeRoam || mode == MultiplayerModeId.Race);
            }
            public void Anchor(ref double lat, ref double lon)
            {
                Field(ref lat);
                Field(ref lon);
                Require(Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180);
            }
            public void Moon(ref bool moon)
            {
                ulong b = Bits(moon ? 1u : 0u, 1);
                Require(b <= 1);
                moon = b == 1;
            }
            public void Bytes(ref byte[] bytes, int cap)
            {
                int len = (int)Bits((ulong)(bytes?.Length ?? 0), 2);
                Require(len <= cap && len <= data.Length - Offset);
                if (Reading) bytes = data.AsSpan(Offset, len).ToArray();
                else if (len > 0) Buffer.BlockCopy(bytes, 0, data, Offset, len);
                Offset += len;
            }
            public void Text(ref string value, int cap)
            {
                byte[] bytes = Reading ? null : Utf8.GetBytes(TruncateUtf8(value, cap));
                Bytes(ref bytes, cap);
                if (Reading) value = TruncateUtf8(Utf8.GetString(bytes), cap);
            }
        }

        public static byte[] Encode(IMpPacket packet, ushort flags = 0)
        {
            var c = new Codec(null);
            uint magic = Magic;
            byte version = ProtocolVersion, kind = (byte)packet.Kind;
            c.Field(ref magic);
            c.Field(ref version);
            c.Field(ref kind);
            c.Field(ref flags);
            packet.Transfer(c);
            return c.Result();
        }

        [System.Diagnostics.Conditional("UNITY_ASSERTIONS")]
        internal static void CheckCodec()
        {
            var pose = new MpPosePacket { PeerId = 2, Seq = uint.MaxValue, TimeSec = 42.5,
                Position = new Vector3(-2, 10, 3), Rpm3 = 123, StateFlags = Racing };
            byte[] bytes = Encode(pose);
            Debug.Assert(bytes.Length == PosePacketSize && bytes[0] == 0x50 && bytes[1] == 0x4d &&
                bytes[2] == 0x45 && bytes[3] == 0x4c && bytes[7] == 0 && bytes[77] == Racing);
            Debug.Assert(TryDecode(bytes, out _, out var packet) && packet is MpPosePacket p &&
                p.TimeSec == pose.TimeSec && p.Position == pose.Position && p.Rpm3 == 123 && p.Rotation == Quaternion.identity);
            Debug.Assert(!TryDecode(bytes.AsSpan(0, bytes.Length - 1).ToArray(), out _, out _));
            Array.Resize(ref bytes, PosePacketSize + 1);
            Debug.Assert(!TryDecode(bytes, out _, out _));
            Debug.Assert(TruncateUtf8("a😀", 4) == "a" && TruncateUtf8("a😀", 5) == "a😀");
            Debug.Assert(Newer(0, uint.MaxValue) && !Newer(uint.MaxValue, 0));
        }

        public static bool TryDecode(byte[] bytes, out MpHeader header, out IMpPacket packet)
        {
            header = default;
            packet = null;
            if (bytes == null || bytes.Length < HeaderSize || bytes.Length > MaxDatagramBytes) return false;
            try
            {
                var c = new Codec(bytes);
                c.Field(ref header.Magic);
                c.Field(ref header.Version);
                byte kind = 0;
                c.Field(ref kind);
                header.Kind = (MpPacketKind)kind;
                c.Field(ref header.Flags);
                if (header.Magic != Magic || header.Version != ProtocolVersion) return false;
                IMpPacket body;
                switch (header.Kind)
                {
                    case MpPacketKind.Hello: body = new MpHelloPacket(); break;
                    case MpPacketKind.Welcome: body = new MpWelcomePacket(); break;
                    case MpPacketKind.Reject: body = new MpRejectPacket(); break;
                    case MpPacketKind.Leave: body = new MpLeavePacket(); break;
                    case MpPacketKind.Ping: body = new MpPingPacket(); break;
                    case MpPacketKind.Pong: body = new MpPongPacket(); break;
                    case MpPacketKind.Pose: body = new MpPosePacket(); break;
                    case MpPacketKind.Roster: body = new MpRosterPacket(); break;
                    case MpPacketKind.ReliableChunk: body = new MpReliableChunkPacket(); break;
                    case MpPacketKind.Ack: body = new MpAckPacket(); break;
                    case MpPacketKind.LanBeacon: body = new MpLanBeaconPacket(); break;
                    default: return false;
                }
                body.Transfer(c);
                if (c.Offset != bytes.Length) return false;
                packet = body;
                return true;
            }
            catch (InvalidDataException) { return false; }
            catch (DecoderFallbackException) { return false; }
        }
    }

    internal struct MpHelloPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Hello;
        public uint ClientNonce;
        public string Callsign;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref ClientNonce);
            c.Text(ref Callsign, 24);
        }
    }

    internal struct MpWelcomePacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Welcome;
        public uint ClientNonce;
        public byte AssignedPeerId, SlotIndex;
        public double OriginLat, OriginLon;
        public bool IsMoon;
        public string PlaceLabel;
        public MultiplayerModeId Mode;
        public uint RoomRevision;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref ClientNonce);
            c.Field(ref AssignedPeerId);
            c.Field(ref SlotIndex);
            c.Anchor(ref OriginLat, ref OriginLon);
            c.Moon(ref IsMoon);
            c.Text(ref PlaceLabel, 64);
            c.Field(ref Mode);
            c.Field(ref RoomRevision);
            MpProtocol.Codec.Require(AssignedPeerId >= 2 && AssignedPeerId <= 254 && SlotIndex > 0 && SlotIndex < MpProtocol.MaxPlayers);
        }
    }

    internal struct MpRejectPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Reject;
        public uint ClientNonce;
        public string Reason;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref ClientNonce);
            c.Text(ref Reason, 96);
        }
    }

    internal struct MpLeavePacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Leave;
        public byte PeerId;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref PeerId);
        }
    }

    internal struct MpPingPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Ping;
        public byte PeerId;
        public uint Seq;
        public double SentTime;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref PeerId);
            c.Field(ref Seq);
            c.Field(ref SentTime);
        }
    }

    internal struct MpPongPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Pong;
        public byte PeerId;
        public uint Seq;
        public double SentTime;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref PeerId);
            c.Field(ref Seq);
            c.Field(ref SentTime);
        }
    }

    internal struct MpPosePacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Pose;
        public byte PeerId;
        public uint Seq;
        public double TimeSec;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Velocity;
        public float Rpm0, Rpm1, Rpm2, Rpm3;
        public byte StateFlags;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref PeerId);
            c.Field(ref Seq);
            c.Field(ref TimeSec);
            c.Field(ref Position.x);
            c.Field(ref Position.y);
            c.Field(ref Position.z);
            c.Field(ref Rotation.x);
            c.Field(ref Rotation.y);
            c.Field(ref Rotation.z);
            c.Field(ref Rotation.w);
            if (c.Reading) Rotation = MpProtocol.Normalize(Rotation);
            c.Field(ref Velocity.x);
            c.Field(ref Velocity.y);
            c.Field(ref Velocity.z);
            c.Field(ref Rpm0);
            c.Field(ref Rpm1);
            c.Field(ref Rpm2);
            c.Field(ref Rpm3);
            c.Field(ref StateFlags);
        }
    }

    internal struct MpRosterEntry
    {
        public byte PeerId, SlotIndex;
        public ushort PingMs;
        public byte StateFlags;
        public string Callsign;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref PeerId);
            c.Field(ref SlotIndex);
            c.Field(ref PingMs);
            c.Field(ref StateFlags);
            c.Text(ref Callsign, 24);
            MpProtocol.Codec.Require(PeerId > 0 && PeerId <= 254 && SlotIndex < MpProtocol.MaxPlayers && (PeerId == 1) == (SlotIndex == 0));
        }
    }

    internal struct MpRosterPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Roster;
        public uint RoomRevision;
        public double OriginLat, OriginLon;
        public bool IsMoon;
        public string PlaceLabel;
        public MultiplayerModeId Mode;
        public MpRosterEntry[] Peers;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref RoomRevision);
            c.Anchor(ref OriginLat, ref OriginLon);
            c.Moon(ref IsMoon);
            c.Text(ref PlaceLabel, 64);
            c.Field(ref Mode);
            MpProtocol.Codec.Require(Peers == null || Peers.Length <= MpProtocol.MaxPlayers);
            byte count = (byte)(Peers?.Length ?? 0);
            c.Field(ref count);
            MpProtocol.Codec.Require(count <= MpProtocol.MaxPlayers);
            if (c.Reading) Peers = new MpRosterEntry[count];
            for (int i = 0; i < count; i++)
            {
                Peers[i].Transfer(c);
                for (int j = 0; j < i; j++)
                    MpProtocol.Codec.Require(Peers[i].PeerId != Peers[j].PeerId && Peers[i].SlotIndex != Peers[j].SlotIndex);
            }
        }
    }

    internal struct MpReliableChunkPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.ReliableChunk;
        public uint MsgId;
        public byte ChannelType;
        public ushort ChunkIndex, ChunkCount;
        public byte[] Payload;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref MsgId);
            c.Field(ref ChannelType);
            c.Field(ref ChunkIndex);
            c.Field(ref ChunkCount);
            c.Bytes(ref Payload, MpProtocol.MaxChunkPayloadBytes);
            MpProtocol.Codec.Require(ChunkCount > 0 && ChunkCount <= MpProtocol.MaxReliableChunks && ChunkIndex < ChunkCount &&
                ChannelType >= MpProtocol.CourseSnapshotJson && ChannelType <= MpProtocol.NoticeText);
        }
    }

    internal struct MpAckPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.Ack;
        public uint MsgId;
        public ushort ChunkIndex;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref MsgId);
            c.Field(ref ChunkIndex);
            MpProtocol.Codec.Require(ChunkIndex < MpProtocol.MaxReliableChunks);
        }
    }

    internal struct MpLanBeaconPacket : IMpPacket
    {
        public MpPacketKind Kind => MpPacketKind.LanBeacon;
        public ushort HostPort;
        public byte PlayerCount, MaxPlayers;
        public bool IsMoon;
        public double OriginLat, OriginLon;
        public string HostCallsign, PlaceLabel;

        public void Transfer(MpProtocol.Codec c)
        {
            c.Field(ref HostPort);
            c.Field(ref PlayerCount);
            c.Field(ref MaxPlayers);
            c.Moon(ref IsMoon);
            c.Anchor(ref OriginLat, ref OriginLon);
            c.Text(ref HostCallsign, 24);
            c.Text(ref PlaceLabel, 64);
            MpProtocol.Codec.Require(MpProtocol.IsValidGamePort(HostPort) && MaxPlayers > 0 &&
                MaxPlayers <= MpProtocol.MaxPlayers && PlayerCount <= MaxPlayers);
        }
    }

    internal sealed class LanRoomInfo
    {
        public string Address, HostCallsign, PlaceLabel;
        public ushort Port;
        public double Lat, Lon, LastSeenTime;
        public bool IsMoon;
        public byte PlayerCount, MaxPlayers;
    }

    internal sealed class RemotePeerState
    {
        public byte PeerId, SlotIndex, StateFlags;
        public string Callsign;
        public ushort PingMs;
        public bool IsLocal, HasPose;
        public double LastPoseLocalTime;
        public Vector3 Position, Velocity;
        public Quaternion Rotation = Quaternion.identity;
        public readonly float[] Rpm = new float[4];

        public const double InterpolationDelaySec = 0.075;
        public const double MaxExtrapolationSec = 0.120;
        readonly MpPosePacket[] samples = new MpPosePacket[16];
        readonly double[] offsets = new double[16];
        int head, count;
        double offset;
        bool jump;

        public void PushPose(uint seq, double senderTimeSec, double localNowSec, Vector3 localPos,
            Quaternion rot, Vector3 vel, float r0, float r1, float r2, float r3, byte stateFlags)
        {
            if (HasPose && !MpProtocol.Newer(seq, samples[head].Seq)) return;
            if (HasPose && ((Position - localPos).sqrMagnitude > 144f || senderTimeSec < samples[head].TimeSec))
            {
                count = 0;
                jump = true;
            }
            if (!HasPose) count = 0;
            head = (head + 1) % samples.Length;
            count = Math.Min(count + 1, samples.Length);
            offsets[head] = localNowSec - senderTimeSec;
            double min = offsets[head];
            for (int i = 1; i < count; i++) min = Math.Min(min, offsets[Index(i)]);
            offset = count == 1 ? min : offset + (min - offset) * 0.1;
            HasPose = true;
            LastPoseLocalTime = localNowSec;
            Position = localPos;
            Rotation = MpProtocol.Normalize(rot);
            Velocity = vel;
            StateFlags = stateFlags;
            Rpm[0] = r0; Rpm[1] = r1; Rpm[2] = r2; Rpm[3] = r3;
            samples[head] = new MpPosePacket
            {
                Seq = seq, TimeSec = senderTimeSec, Position = Position, Rotation = Rotation, Velocity = vel,
                Rpm0 = r0, Rpm1 = r1, Rpm2 = r2, Rpm3 = r3
            };
        }

        int Index(int age) => (head + samples.Length - age) % samples.Length;

        public bool SamplePose(double nowSec, out Vector3 pos, out Quaternion rot, out Vector3 vel,
            float[] rpmOut, out bool jumped)
        {
            pos = Position; rot = Rotation; vel = Velocity;
            jumped = jump;
            jump = false;
            if (!HasPose) return false;
            double time = nowSec - offset - InterpolationDelaySec;
            int age = 0;
            while (age + 1 < count && samples[Index(age)].TimeSec > time) age++;
            var a = samples[Index(age)];
            var b = age == 0 ? a : samples[Index(age - 1)];
            float t = b.TimeSec > a.TimeSec ? Mathf.Clamp01((float)((time - a.TimeSec) / (b.TimeSec - a.TimeSec))) : 0f;
            vel = Vector3.Lerp(a.Velocity, b.Velocity, t);
            pos = Vector3.Lerp(a.Position, b.Position, t);
            if (time > b.TimeSec) pos += vel * (float)Math.Min(time - b.TimeSec, MaxExtrapolationSec);
            rot = MpProtocol.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, t));
            if (rpmOut != null && rpmOut.Length >= 4)
            {
                rpmOut[0] = Mathf.Lerp(a.Rpm0, b.Rpm0, t);
                rpmOut[1] = Mathf.Lerp(a.Rpm1, b.Rpm1, t);
                rpmOut[2] = Mathf.Lerp(a.Rpm2, b.Rpm2, t);
                rpmOut[3] = Mathf.Lerp(a.Rpm3, b.Rpm3, t);
            }
            return true;
        }
    }
}
