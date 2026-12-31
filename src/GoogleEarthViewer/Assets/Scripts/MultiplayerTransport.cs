using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace LiftoffPassthru
{
    internal sealed class MultiplayerTransport : IDisposable
    {
        UdpClient game, discovery;
        bool sharedPort;
        readonly byte[] buffer = new byte[MpProtocol.MaxDatagramBytes + 1];
        readonly IPEndPoint broadcast = new IPEndPoint(IPAddress.Broadcast, MpProtocol.LanBeaconPort);

        public MultiplayerTransport() => ListenForRooms();

        void ListenForRooms()
        {
            try { discovery = Bind(MpProtocol.LanBeaconPort, true); }
            catch { } // Discovery is optional, including while offline.
        }

        static UdpClient Bind(int port, bool shared)
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                if (shared)
                {
                    try { udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); }
                    catch { }
                }
                else if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    udp.ExclusiveAddressUse = true;
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, port));
                udp.Client.Blocking = false;
                const int SIO_UDP_CONNRESET = -1744830452;
                if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    try { udp.Client.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
                return udp;
            }
            catch { udp.Close(); throw; }
        }

        public void Open(int port)
        {
            if (port != 0 && !MpProtocol.IsValidGamePort(port)) throw new ArgumentOutOfRangeException(nameof(port));
            sharedPort = port == MpProtocol.LanBeaconPort;
            if (sharedPort)
            {
                // When hosting on the discovery port, drain both kinds from the exclusive game socket.
                discovery?.Close();
                discovery = null;
            }
            try { game = Bind(port, false); }
            catch
            {
                if (discovery == null) ListenForRooms();
                throw;
            }
        }

        public void Close()
        {
            game?.Close();
            game = null;
            if (discovery == null) ListenForRooms();
        }

        public void Dispose()
        {
            game?.Close();
            discovery?.Close();
            game = discovery = null;
        }

        public static bool Resolve(string input, int port, out IPEndPoint endpoint, out string error)
        {
            endpoint = null;
            if (!MpProtocol.TryParseEndpoint(input, port, out string host, out int parsed, out error)) return false;
            try
            {
                var addresses = IPAddress.TryParse(host, out var ip) ? new[] { ip } : Dns.GetHostAddresses(host);
                foreach (var address in addresses)
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork) continue;
                    endpoint = new IPEndPoint(address, parsed);
                    return true;
                }
                error = "This Viewer needs an IPv4 address.";
            }
            catch (Exception e) when (e is SocketException || e is ArgumentException)
            {
                error = "Could not resolve the host name.";
            }
            return false;
        }

        public void Send(IPEndPoint target, byte[] bytes)
        {
            try { game?.Send(bytes, bytes.Length, target); }
            catch (SocketException) { } // A dropped datagram follows the usual retry/timeout path.
        }

        public void Beacon(MpLanBeaconPacket beacon)
        {
            try
            {
                game.EnableBroadcast = true;
                byte[] bytes = MpProtocol.Encode(beacon);
                game.Send(bytes, bytes.Length, broadcast);
            }
            catch { }
        }

        public void Poll(Action<IPEndPoint, IMpPacket> receive)
        {
            try { Drain(discovery, true, receive); } catch { }
            Drain(game, false, receive);
        }

        void Drain(UdpClient udp, bool lan, Action<IPEndPoint, IMpPacket> receive)
        {
            if (udp == null) return;
            for (int i = 0; i < 256; i++)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int length;
                try
                {
                    if (!udp.Client.Poll(0, SelectMode.SelectRead)) break;
                    // A spare byte distinguishes a truncated oversized UDP datagram from a valid maximum.
                    length = udp.Client.ReceiveFrom(buffer, ref from);
                }
                catch (SocketException e)
                {
                    if (e.SocketErrorCode == SocketError.ConnectionReset || e.SocketErrorCode == SocketError.MessageSize) continue;
                    break;
                }
                if (length < MpProtocol.HeaderSize || length > MpProtocol.MaxDatagramBytes) continue;
                if (MpProtocol.TryDecode(buffer.AsSpan(0, length).ToArray(), out _, out var packet) &&
                    ((packet is MpLanBeaconPacket) == lan || (!lan && sharedPort)))
                    receive((IPEndPoint)from, packet);
                if (udp != (lan ? discovery : game)) break;
            }
        }

        public static string[] GetLocalAdvertisableAddresses()
        {
            var preferred = new List<string>();
            var other = new List<string>();
            var seen = new HashSet<string>();
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var info in nic.GetIPProperties().UnicastAddresses)
                    {
                        var ip = info.Address;
                        if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip) || !seen.Add(ip.ToString())) continue;
                        var b = ip.GetAddressBytes();
                        bool local = b[0] == 10 || (b[0] == 192 && b[1] == 168) ||
                            (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
                        (local ? preferred : other).Add(ip.ToString());
                    }
                }
            }
            catch (Exception e) when (e is NetworkInformationException || e is NotSupportedException || e is SocketException) { }
            preferred.AddRange(other);
            return preferred.ToArray();
        }
    }

    internal sealed class MpReliableSender
    {
        sealed class Pending
        {
            public IPEndPoint Target;
            public uint Id;
            public byte[][] Chunks;
            public double Next;
            public int Retries, Remaining;
        }

        readonly List<Pending> pending = new List<Pending>();
        readonly MultiplayerTransport transport;
        uint nextId = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0);

        public MpReliableSender(MultiplayerTransport transport) { this.transport = transport; }

        public static bool Fits(string text)
        {
            try { return text != null && MpProtocol.Utf8.GetByteCount(text) <= MpProtocol.MaxChunkPayloadBytes * MpProtocol.MaxReliableChunks; }
            catch (EncoderFallbackException) { return false; }
        }

        public bool Send(IPEndPoint target, byte channel, string text)
        {
            if (!Fits(text) || channel < 1 || channel > 4 || pending.Count >= 256) return false;
            var bytes = MpProtocol.Utf8.GetBytes(text);
            const int size = MpProtocol.MaxChunkPayloadBytes;
            int count = Math.Max(1, (bytes.Length + size - 1) / size);
            var p = new Pending { Target = target, Id = unchecked(++nextId), Chunks = new byte[count][],
                Remaining = count, Next = Wire.Now() + 0.25 };
            for (int i = 0; i < count; i++)
            {
                p.Chunks[i] = MpProtocol.Encode(new MpReliableChunkPacket
                {
                    MsgId = p.Id, ChannelType = channel, ChunkIndex = (ushort)i, ChunkCount = (ushort)count,
                    Payload = bytes.AsSpan(i * size, Math.Min(size, bytes.Length - i * size)).ToArray()
                });
                transport.Send(target, p.Chunks[i]);
            }
            pending.Add(p);
            return true;
        }

        public void Ack(IPEndPoint source, MpAckPacket ack)
        {
            for (int i = 0; i < pending.Count; i++)
            {
                var p = pending[i];
                if (p.Id != ack.MsgId || !p.Target.Equals(source) || ack.ChunkIndex >= p.Chunks.Length) continue;
                if (p.Chunks[ack.ChunkIndex] == null) return;
                p.Chunks[ack.ChunkIndex] = null;
                if (--p.Remaining == 0) pending.RemoveAt(i);
                return;
            }
        }

        public void Tick(double now)
        {
            for (int i = pending.Count - 1; i >= 0; i--)
            {
                var p = pending[i];
                if (now < p.Next) continue;
                if (p.Retries++ >= 12) { pending.RemoveAt(i); continue; }
                p.Next = now + 0.25;
                foreach (var chunk in p.Chunks) if (chunk != null) transport.Send(p.Target, chunk);
            }
        }

        public void Forget(IPEndPoint target) => pending.RemoveAll(p => p.Target.Equals(target));
        public void Clear() => pending.Clear();
    }

    internal sealed class MpReliableReassembler
    {
        sealed class Message
        {
            public byte Channel;
            public byte[][] Parts;
            public int Received, Size;
            public double Time;
        }

        readonly Dictionary<(IPEndPoint, uint), Message> messages = new Dictionary<(IPEndPoint, uint), Message>();
        readonly List<(IPEndPoint, uint)> expired = new List<(IPEndPoint, uint)>();
        double nextSweep;

        // True means ACK this chunk. Only a first completion returns text.
        public bool Accept(IPEndPoint source, MpReliableChunkPacket p, double now, out string text)
        {
            text = null;
            var key = (source, p.MsgId);
            if (!messages.TryGetValue(key, out var m))
            {
                if (messages.Count >= 512) return false;
                m = new Message { Channel = p.ChannelType, Parts = new byte[p.ChunkCount][], Time = now };
                messages.Add(key, m);
            }
            if (m.Channel != p.ChannelType) return false;
            if (m.Parts == null) return true;
            if (m.Parts.Length != p.ChunkCount) return false;
            if (m.Parts[p.ChunkIndex] != null) return true;
            m.Parts[p.ChunkIndex] = p.Payload;
            m.Size += p.Payload.Length;
            m.Time = now;
            if (++m.Received < m.Parts.Length) return true;
            var bytes = new byte[m.Size];
            int offset = 0;
            foreach (var part in m.Parts)
            {
                Buffer.BlockCopy(part, 0, bytes, offset, part.Length);
                offset += part.Length;
            }
            m.Parts = null;
            try { text = MpProtocol.Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { return false; }
            return true;
        }

        public void Tick(double now)
        {
            if (now < nextSweep) return;
            nextSweep = now + 1;
            foreach (var pair in messages)
                if (now - pair.Value.Time > (pair.Value.Parts == null ? 30 : 15)) expired.Add(pair.Key);
            foreach (var key in expired) messages.Remove(key);
            expired.Clear();
        }

        public void Clear() => messages.Clear();
    }
}
