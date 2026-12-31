using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using UnityEngine;

namespace LiftoffPassthru
{
    internal sealed class MultiplayerSession : MonoBehaviour
    {
        public static MultiplayerSession Instance { get; private set; }
        public MultiplayerRole Role { get; private set; }
        public bool IsConnected => LocalPeerId != 0;
        public bool IsHost => Role == MultiplayerRole.Host;
        public bool IsClient => Role == MultiplayerRole.Client;
        public byte LocalPeerId { get; private set; }
        public byte LocalSlotIndex { get; private set; }
        public string LocalCallsign { get; private set; }
        public int HostPort { get; private set; } = MpProtocol.DefaultHostPort;
        public string ConnectedEndpoint { get; private set; } = "";
        public string StatusMessage { get; private set; } = "Offline";
        public string LastError { get; private set; }
        public double RoomOriginLat { get; private set; }
        public double RoomOriginLon { get; private set; }
        public bool RoomIsMoon { get; private set; }
        public string RoomPlaceLabel { get; private set; }
        public MultiplayerModeId ActiveMode { get; private set; }
        public uint RoomRevision { get; private set; }
        public bool HasRemoteCourse => lastReceivedCourseJson != null;
        public string RemoteCourseName { get; private set; }
        public IReadOnlyList<RemotePeerState> Peers => peers;
        public IReadOnlyList<LanRoomInfo> LanRooms => rooms;
        public MultiplayerRaceMode RaceMode { get; private set; }

        public event Action<byte, byte, string> ReliableMessageReceived;
        public event Action<RemotePeerState> PeerJoined;
        public event Action<byte> PeerLeft;
        public event Action Disconnected;

        sealed class Connection
        {
            public IPEndPoint Endpoint;
            public byte Id;
            public uint Nonce, PingSeq;
            public double LastSeen, PingTime;
            public readonly Dictionary<byte, uint> Latest = new Dictionary<byte, uint>();
        }

        readonly List<Connection> connections = new List<Connection>();
        readonly List<RemotePeerState> peers = new List<RemotePeerState>();
        readonly List<LanRoomInfo> rooms = new List<LanRoomInfo>();
        readonly MpReliableReassembler receiver = new MpReliableReassembler();
        MultiplayerTransport transport;
        MpReliableSender sender;
        double started, nextHello, nextPose, nextPing, nextRoster, nextBeacon, nextMove;
        double followLat, followLon;
        bool followMoon;
        int followAttempts;
        byte nextPeerId = 2;
        uint poseSeq;
        string lastReceivedCourseJson, hostedCourse;
        double lastReceivedCourseOriginHeight;
        bool applyPending;
        internal bool CourseReady => HasRemoteCourse && !applyPending;

        void Awake()
        {
            if (Instance && Instance != this) { Destroy(this); return; }
            Instance = this;
            MpProtocol.CheckCodec();
            transport = new MultiplayerTransport();
            sender = new MpReliableSender(transport);
            RaceMode = new MultiplayerRaceMode(this);
        }

        void OnDestroy() { if (Instance == this) Shutdown(); }
        void OnApplicationQuit() { if (Instance == this) Shutdown(); }

        public void Shutdown()
        {
            Disconnect();
            transport?.Dispose();
            transport = null;
            if (Instance == this) Instance = null;
        }

        bool Fail(string reason)
        {
            LastError = reason;
            return false;
        }

        bool Begin(int port, string callsign, MultiplayerRole role)
        {
            if (transport == null) return Fail("Networking has shut down.");
            if (!MpProtocol.IsValidGamePort(port)) return Fail("Invalid port or reserved Liftoff port.");
            Disconnect();
            try { transport.Open(role == MultiplayerRole.Host ? port : 0); }
            catch (SocketException e) { return Fail("Cannot open UDP socket. " + e.SocketErrorCode); }
            Role = role;
            HostPort = port;
            LocalCallsign = MpProtocol.TruncateUtf8(callsign, 24).Trim();
            if (LocalCallsign.Length == 0) LocalCallsign = "Pilot";
            LastError = null;
            started = Wire.Now();
            nextHello = nextPose = nextPing = nextRoster = nextBeacon = nextMove = 0;
            return true;
        }

        public bool StartHost(int port, string callsign)
        {
            if (!Begin(port, callsign, MultiplayerRole.Host)) return false;
            LocalPeerId = 1;
            ConnectedEndpoint = "UDP port " + port;
            StatusMessage = "Hosting";
            AddPeer(1, 0, LocalCallsign).StateFlags = LocalFlags();
            SyncRoomAnchorToCurrentPlace();
            return true;
        }

        public bool Connect(string hostAddress, int port, string callsign)
        {
            if (!MultiplayerTransport.Resolve(hostAddress, port, out var endpoint, out var error)) return Fail(error);
            if (!Begin(endpoint.Port, callsign, MultiplayerRole.Client)) return false;
            connections.Add(new Connection { Endpoint = endpoint, Id = 1, LastSeen = started,
                Nonce = BitConverter.ToUInt32(Guid.NewGuid().ToByteArray(), 0) });
            ConnectedEndpoint = endpoint.ToString();
            StatusMessage = "Connecting";
            Hello(started);
            return true;
        }

        void Hello(double now)
        {
            var host = connections[0];
            Send(host, new MpHelloPacket { ClientNonce = host.Nonce, Callsign = LocalCallsign });
            nextHello = now + 0.5;
        }

        public void Disconnect(string reason = null)
        {
            if (Role == MultiplayerRole.Offline) return;
            if (IsConnected) Broadcast(new MpLeavePacket { PeerId = LocalPeerId });
            RaceMode.Reset();
            RaceController.Instance?.ClearTransientMultiplayerCourse();
            transport.Close();
            connections.Clear();
            peers.Clear();
            sender.Clear();
            receiver.Clear();
            Role = MultiplayerRole.Offline;
            ActiveMode = MultiplayerModeId.FreeRoam;
            RoomRevision = LocalPeerId = LocalSlotIndex = 0;
            nextPeerId = 2;
            followAttempts = 0;
            followLat = followLon = nextMove = 0;
            followMoon = false;
            RoomOriginLat = RoomOriginLon = 0;
            RoomIsMoon = false;
            RoomPlaceLabel = hostedCourse = lastReceivedCourseJson = RemoteCourseName = null;
            applyPending = false;
            ConnectedEndpoint = "";
            LastError = reason;
            StatusMessage = reason ?? "Offline";
            Disconnected?.Invoke();
        }

        public string[] GetLocalAdvertisableAddresses() => MultiplayerTransport.GetLocalAdvertisableAddresses();

        public static double GetLocalGeorefHeight()
        {
            var world = WorldTiles.Instance;
            return world && world.Georeference ? world.Georeference.height : 0;
        }

        RemotePeerState Peer(byte id) => peers.Find(p => p.PeerId == id);

        RemotePeerState AddPeer(byte id, byte slot, string callsign)
        {
            var peer = new RemotePeerState { PeerId = id, SlotIndex = slot, Callsign = callsign,
                IsLocal = id == LocalPeerId, StateFlags = MpProtocol.Spectating };
            peers.Add(peer);
            PeerJoined?.Invoke(peer);
            return peer;
        }

        void Remove(Connection c)
        {
            connections.Remove(c);
            sender.Forget(c.Endpoint);
            peers.Remove(Peer(c.Id));
            PeerLeft?.Invoke(c.Id);
            RoomRevision++;
            SendRoster();
        }

        void Send(Connection c, IMpPacket packet) => transport.Send(c.Endpoint, MpProtocol.Encode(packet));

        void Broadcast(IMpPacket packet, Connection except = null)
        {
            byte[] bytes = MpProtocol.Encode(packet);
            foreach (var c in connections) if (c != except) transport.Send(c.Endpoint, bytes);
        }

        void Update()
        {
            if (transport == null) return;
            transport.Poll(Receive);
            double now = Wire.Now();
            for (int i = rooms.Count - 1; i >= 0; i--)
                if (now - rooms[i].LastSeenTime > 5) rooms.RemoveAt(i);
            if (IsClient && !IsConnected)
            {
                if (now - started >= 6) Disconnect("Host did not respond within 6 seconds. Check the address and UDP port.");
                else if (now >= nextHello) Hello(now);
            }
            if (!IsConnected) { RaceMode.Tick(now); return; }
            for (int i = connections.Count - 1; i >= 0; i--)
            {
                var c = connections[i];
                if (now - c.LastSeen <= 8) continue;
                if (IsClient) { Disconnect("Host timed out."); return; }
                Remove(c);
            }
            if (now >= nextPing)
            {
                nextPing = now + 1;
                foreach (var c in connections)
                {
                    c.PingTime = now;
                    Send(c, new MpPingPacket { PeerId = LocalPeerId, Seq = ++c.PingSeq, SentTime = now });
                }
            }
            if (IsClient)
            {
                if (FollowAnchor(now) && applyPending && RaceController.Instance)
                    ApplyCourse(saveToDisk: false);
            }
            else
            {
                if (now >= nextRoster) SendRoster();
                if (now >= nextBeacon)
                {
                    nextBeacon = now + 1;
                    transport.Beacon(new MpLanBeaconPacket { HostPort = (ushort)HostPort, PlayerCount = (byte)peers.Count,
                        MaxPlayers = MpProtocol.MaxPlayers, IsMoon = RoomIsMoon, OriginLat = RoomOriginLat,
                        OriginLon = RoomOriginLon, HostCallsign = LocalCallsign, PlaceLabel = RoomPlaceLabel });
                }
            }
            sender.Tick(now);
            receiver.Tick(now);
            RaceMode.Tick(now);
            if (now >= nextPose)
            {
                nextPose = (now - nextPose >= 0.04 ? now : nextPose) + 0.04;
                SendPose(now);
            }
        }

        byte LocalFlags()
        {
            var link = Link.Instance;
            var race = RaceController.Instance;
            byte flags = link && link.Linked ? MpProtocol.Linked : MpProtocol.Spectating;
            if (race && race.IsBuilderActive) flags |= MpProtocol.InBuilder;
            if (race && race.IsRacing) flags |= MpProtocol.Racing;
            if (HomeMenu.Paused || (flags & MpProtocol.InBuilder) != 0 || RaceMode.GridPaused) flags |= MpProtocol.Paused;
            return flags;
        }

        void SendPose(double now)
        {
            var local = Peer(LocalPeerId);
            local.StateFlags = LocalFlags();
            var link = Link.Instance;
            if (!link || !link.Linked || !link.Spawned || !link.PoseFresh(1.0)) return;
            var s = link.Latest;
            float Rpm(int i) => i < s.Rpm.Length ? s.Rpm[i] : 0;
            var p = new MpPosePacket { PeerId = LocalPeerId, Seq = ++poseSeq, TimeSec = now, Position = s.Pos,
                Rotation = s.Rot, Velocity = s.Vel, Rpm0 = Rpm(0), Rpm1 = Rpm(1), Rpm2 = Rpm(2), Rpm3 = Rpm(3),
                StateFlags = local.StateFlags };
            p.Position.y = MpProtocol.LocalYToSea(s.Pos.y, GetLocalGeorefHeight());
            try { Broadcast(p); }
            catch (System.IO.InvalidDataException) { } // Skip non-finite local telemetry.
        }

        void Receive(IPEndPoint source, IMpPacket packet)
        {
            double now = Wire.Now();
            if (packet is MpLanBeaconPacket beacon) { Discover(source, beacon, now); return; }
            if (!MpProtocol.IsValidGamePort(source.Port)) return;
            var c = connections.Find(x => x.Endpoint.Equals(source));
            if (IsHost && packet is MpHelloPacket hello) { Join(source, c, hello, now); return; }
            if (c == null) return;
            if (!IsConnected)
            {
                if (packet is MpRejectPacket reject && reject.ClientNonce == c.Nonce)
                    Disconnect(string.IsNullOrWhiteSpace(reject.Reason) ? "Host rejected the connection." : reject.Reason);
                else if (packet is MpWelcomePacket w && w.ClientNonce == c.Nonce)
                {
                    LocalPeerId = w.AssignedPeerId;
                    LocalSlotIndex = w.SlotIndex;
                    c.LastSeen = now;
                    StatusMessage = "Connected";
                    SetRoom(w.OriginLat, w.OriginLon, w.IsMoon, w.PlaceLabel, w.Mode, w.RoomRevision);
                    AddPeer(LocalPeerId, LocalSlotIndex, LocalCallsign);
                }
                return;
            }
            switch (packet)
            {
                case MpLeavePacket leave when leave.PeerId == c.Id:
                    if (IsHost) Remove(c); else Disconnect("Host closed the room.");
                    return;
                case MpPingPacket ping when ping.PeerId == c.Id:
                    Send(c, new MpPongPacket { PeerId = LocalPeerId, Seq = ping.Seq, SentTime = ping.SentTime });
                    break;
                case MpPongPacket pong when pong.PeerId == c.Id && pong.Seq == c.PingSeq && pong.SentTime == c.PingTime:
                    var remote = Peer(c.Id);
                    if (remote != null) remote.PingMs = (ushort)Math.Min(65535, Math.Max(0, (now - pong.SentTime) * 1000));
                    break;
                case MpRosterPacket roster when IsClient:
                    if (!ApplyRoster(roster)) return;
                    break;
                case MpPosePacket p when p.PeerId != LocalPeerId && (!IsHost || p.PeerId == c.Id):
                    var peer = Peer(p.PeerId);
                    if (peer == null) return;
                    var pos = p.Position;
                    pos.y = MpProtocol.SeaYToLocal(pos.y, GetLocalGeorefHeight());
                    peer.PushPose(p.Seq, p.TimeSec, now, pos, p.Rotation, p.Velocity,
                        p.Rpm0, p.Rpm1, p.Rpm2, p.Rpm3, p.StateFlags);
                    if (IsHost && peer.LastPoseLocalTime == now) Broadcast(p, c);
                    break;
                case MpAckPacket ack:
                    sender.Ack(source, ack);
                    break;
                case MpReliableChunkPacket chunk:
                    ReceiveReliable(c, chunk, now);
                    break;
                default: return;
            }
            c.LastSeen = now;
        }

        void Join(IPEndPoint endpoint, Connection c, MpHelloPacket hello, double now)
        {
            if (c != null && c.Nonce != hello.ClientNonce) { Remove(c); c = null; }
            bool first = c == null;
            if (c == null)
            {
                if (peers.Count >= MpProtocol.MaxPlayers)
                {
                    transport.Send(endpoint, MpProtocol.Encode(new MpRejectPacket { ClientNonce = hello.ClientNonce, Reason = "Room full." }));
                    return;
                }
                byte id = nextPeerId, slot = 1;
                while (Peer(id) != null) id = id >= 254 ? (byte)2 : (byte)(id + 1);
                nextPeerId = id >= 254 ? (byte)2 : (byte)(id + 1);
                while (peers.Exists(p => p.SlotIndex == slot)) slot++;
                c = new Connection { Endpoint = endpoint, Id = id, Nonce = hello.ClientNonce };
                connections.Add(c);
                AddPeer(id, slot, hello.Callsign);
                RoomRevision++;
            }
            c.LastSeen = now;
            Send(c, new MpWelcomePacket { ClientNonce = c.Nonce, AssignedPeerId = c.Id, SlotIndex = Peer(c.Id).SlotIndex,
                OriginLat = RoomOriginLat, OriginLon = RoomOriginLon, IsMoon = RoomIsMoon, PlaceLabel = RoomPlaceLabel,
                Mode = ActiveMode, RoomRevision = RoomRevision });
            SendRoster();
            if (!first) return;
            if (hostedCourse != null) sender.Send(endpoint, MpProtocol.CourseSnapshotJson, hostedCourse);
            RaceMode.SendState();
        }

        void SendRoster()
        {
            nextRoster = Wire.Now() + 1;
            var entries = new MpRosterEntry[peers.Count];
            for (int i = 0; i < entries.Length; i++)
            {
                var p = peers[i];
                if (p.IsLocal) p.StateFlags = LocalFlags();
                else if (Wire.Now() - p.LastPoseLocalTime > 1.5) p.StateFlags = MpProtocol.Spectating;
                entries[i] = new MpRosterEntry { PeerId = p.PeerId, SlotIndex = p.SlotIndex,
                    PingMs = p.PingMs, StateFlags = p.StateFlags, Callsign = p.Callsign };
            }
            Broadcast(new MpRosterPacket { RoomRevision = RoomRevision, OriginLat = RoomOriginLat,
                OriginLon = RoomOriginLon, IsMoon = RoomIsMoon, PlaceLabel = RoomPlaceLabel, Mode = ActiveMode, Peers = entries });
        }

        bool ApplyRoster(MpRosterPacket roster)
        {
            if (MpProtocol.Newer(RoomRevision, roster.RoomRevision) ||
                !Array.Exists(roster.Peers, e => e.PeerId == 1) ||
                !Array.Exists(roster.Peers, e => e.PeerId == LocalPeerId && e.SlotIndex == LocalSlotIndex)) return false;
            SetRoom(roster.OriginLat, roster.OriginLon, roster.IsMoon, roster.PlaceLabel, roster.Mode, roster.RoomRevision);
            if (roster.Mode == MultiplayerModeId.FreeRoam && RaceMode.IsActive) RaceMode.Reset();
            for (int i = peers.Count - 1; i >= 0; i--)
            {
                byte id = peers[i].PeerId;
                if (Array.Exists(roster.Peers, e => e.PeerId == id)) continue;
                peers.RemoveAt(i);
                PeerLeft?.Invoke(id);
            }
            foreach (var e in roster.Peers)
            {
                var p = Peer(e.PeerId) ?? AddPeer(e.PeerId, e.SlotIndex, e.Callsign);
                p.Callsign = e.Callsign;
                p.SlotIndex = e.SlotIndex;
                if (e.PeerId != 1) p.PingMs = e.PingMs;
                p.StateFlags = e.StateFlags;
            }
            return true;
        }

        void Discover(IPEndPoint from, MpLanBeaconPacket b, double now)
        {
            string address = from.Address.ToString();
            var room = rooms.Find(r => r.Address == address && r.Port == b.HostPort);
            if (room == null)
            {
                if (rooms.Count >= 128) return;
                room = new LanRoomInfo { Address = address, Port = b.HostPort };
                rooms.Add(room);
            }
            room.HostCallsign = b.HostCallsign;
            room.PlaceLabel = b.PlaceLabel;
            room.Lat = b.OriginLat;
            room.Lon = b.OriginLon;
            room.IsMoon = b.IsMoon;
            room.PlayerCount = b.PlayerCount;
            room.MaxPlayers = b.MaxPlayers;
            room.LastSeenTime = now;
        }

        public void SyncRoomAnchorToCurrentPlace()
        {
            if (!IsHost) return;
            var place = PlaceController.Instance;
            var world = WorldTiles.Instance;
            var geo = world ? world.Georeference : null;
            double lat = geo ? geo.latitude : place ? place.CurrentLat : 0;
            double lon = geo ? geo.longitude : place ? place.CurrentLon : 0;
            bool moon = world && world.IsMoon;
            if (lat != RoomOriginLat || lon != RoomOriginLon || moon != RoomIsMoon)
            {
                if (RaceMode.IsActive) RaceMode.StopSyncedRace();
                hostedCourse = null;
            }
            SetRoom(lat, lon, moon, MpProtocol.TruncateUtf8(place ? place.CurrentLabel : "", 64), ActiveMode, RoomRevision + 1);
            SendRoster();
        }

        internal void SetMode(MultiplayerModeId mode, bool force = false)
        {
            if (!IsHost || (!force && ActiveMode == mode)) return;
            ActiveMode = mode;
            RoomRevision++;
            SendRoster();
        }

        void SetRoom(double lat, double lon, bool moon, string label, MultiplayerModeId mode, uint revision)
        {
            if (lat != RoomOriginLat || lon != RoomOriginLon || moon != RoomIsMoon)
            {
                foreach (var peer in peers) peer.HasPose = false;
                lastReceivedCourseJson = RemoteCourseName = null;
                applyPending = false;
            }
            RoomOriginLat = lat;
            RoomOriginLon = lon;
            RoomIsMoon = moon;
            RoomPlaceLabel = label;
            ActiveMode = mode;
            RoomRevision = revision;
        }

        bool FollowAnchor(double now)
        {
            if (followLat != RoomOriginLat || followLon != RoomOriginLon || followMoon != RoomIsMoon)
            {
                followLat = RoomOriginLat;
                followLon = RoomOriginLon;
                followMoon = RoomIsMoon;
                followAttempts = 0;
                nextMove = 0;
            }
            var place = PlaceController.Instance;
            var world = WorldTiles.Instance;
            if (!place || !world || !world.Georeference || world.Releasing) return false;
            var geo = world.Georeference;
            const double rad = Math.PI / 180;
            double a = Math.Sin((RoomOriginLat - geo.latitude) * rad / 2);
            double b = Math.Sin((RoomOriginLon - geo.longitude) * rad / 2);
            double h = a * a + Math.Cos(geo.latitude * rad) * Math.Cos(RoomOriginLat * rad) * b * b;
            double distance = 2 * (RoomIsMoon ? 1737400 : 6371000) * Math.Asin(Math.Sqrt(Math.Min(1, h)));
            if (world.IsMoon == RoomIsMoon && distance <= 0.5) return true;
            if (followAttempts >= 2 || now < nextMove) return false;
            followAttempts++;
            nextMove = now + 15;
            if (RoomIsMoon) place.GoToMoon(RoomOriginLat, RoomOriginLon, RoomPlaceLabel);
            else place.GoTo(RoomOriginLat, RoomOriginLon, RoomPlaceLabel);
            return false;
        }

        public bool SendReliableToAll(byte channelType, string json)
        {
            if (!IsHost || !MpReliableSender.Fits(json) || channelType < 1 || channelType > 4) return false;
            bool ok = true;
            foreach (var c in connections) ok &= sender.Send(c.Endpoint, channelType, json);
            return ok;
        }

        public bool SendReliableToHost(byte channelType, string json) =>
            IsClient && IsConnected && sender.Send(connections[0].Endpoint, channelType, json);

        void ReceiveReliable(Connection c, MpReliableChunkPacket chunk, double now)
        {
            byte channel = chunk.ChannelType;
            if (IsHost && (channel == MpProtocol.CourseSnapshotJson || channel == MpProtocol.RaceStateJson)) return;
            if (IsClient && channel == MpProtocol.RaceEventJson) return;
            if (!receiver.Accept(c.Endpoint, chunk, now, out string text)) return;
            Send(c, new MpAckPacket { MsgId = chunk.MsgId, ChunkIndex = chunk.ChunkIndex });
            if (text == null) return;
            if (channel != MpProtocol.NoticeText)
            {
                if (c.Latest.TryGetValue(channel, out uint last) && !MpProtocol.Newer(chunk.MsgId, last)) return;
                c.Latest[channel] = chunk.MsgId;
            }
            try
            {
                if (channel == MpProtocol.CourseSnapshotJson)
                {
                    if (RaceMode.Phase == 2 || (RaceMode.Phase == 1 && CourseReady && RemoteCourseName == RaceMode.ActiveCourseName)) return;
                    var packet = JsonUtility.FromJson<MpCoursePacket>(text);
                    if (packet == null || !MpProtocol.Finite(packet.originHeight) || !MpProtocol.Finite((float)packet.originHeight) ||
                        Math.Abs(packet.originHeight) > 100000.0) return;
                    var course = JsonUtility.FromJson<RaceCourseData>(packet.courseJson);
                    if (!ValidCourse(course)) return;
                    lastReceivedCourseJson = packet.courseJson;
                    lastReceivedCourseOriginHeight = packet.originHeight;
                    RemoteCourseName = MpProtocol.TruncateUtf8(course.name, 96);
                    applyPending = true;
                }
                else if (channel == MpProtocol.RaceStateJson && IsClient)
                {
                    var state = JsonUtility.FromJson<MpRaceStatePacket>(text);
                    if (state == null || (state.phase != 0 && ActiveMode != MultiplayerModeId.Race)) return;
                    // The initial course and countdown can arrive in the same transport poll.
                    if (applyPending && FollowAnchor(now)) ApplyCourse(saveToDisk: false);
                    RaceMode.ReceiveState(state, now);
                }
                else if (channel == MpProtocol.RaceEventJson && IsHost)
                    RaceMode.ReceiveEvent(c.Id, JsonUtility.FromJson<MpRaceEventPacket>(text));
            }
            catch (ArgumentException) { return; }
            ReliableMessageReceived?.Invoke(c.Id, channel, text);
        }

        static bool ValidCourse(RaceCourseData course)
        {
            if (course?.gates == null || course.gates.Count < 2 || course.gates.Count > 200 ||
                !(Math.Abs(course.lat) <= 90) ||
                !(Math.Abs(course.lon) <= 180) || !MpProtocol.Finite(course.bestLapSeconds)) return false;
            foreach (var gate in course.gates)
                if (gate == null || !(Math.Abs(gate.position.x) <= 5000f && Math.Abs(gate.position.y) <= 5000f &&
                    Math.Abs(gate.position.z) <= 5000f) ||
                    !MpProtocol.Finite(gate.yaw) || !MpProtocol.Finite(gate.pitch) ||
                    !(gate.width >= 0.5f && gate.width <= 200f && gate.height >= 0.5f && gate.height <= 200f)) return false;
            return true;
        }

        public bool BroadcastCurrentCourse()
        {
            if (RaceMode.IsActive) return false;
            var controller = RaceController.Instance;
            return IsHost && controller && PublishCourse(controller.ExportActiveCourseSnapshot());
        }

        internal bool PublishCourse(RaceCourseData course)
        {
            if (!IsHost || !ValidCourse(course)) return Fail("Choose a course with at least two valid gates.");
            var packet = new MpCoursePacket { originHeight = GetLocalGeorefHeight(), courseJson = JsonUtility.ToJson(course) };
            string json = JsonUtility.ToJson(packet);
            if (!MpReliableSender.Fits(json)) return Fail("Course exceeds the 64,000-byte limit.");
            if (!SendReliableToAll(MpProtocol.CourseSnapshotJson, json)) return Fail("Course send queue is full.");
            hostedCourse = json;
            return true;
        }

        bool ApplyCourse(bool saveToDisk)
        {
            if (!saveToDisk && (RaceMode.Phase == 2 || (RaceMode.Phase == 1 && CourseReady && RemoteCourseName == RaceMode.ActiveCourseName))) return false;
            if (!IsClient || !HasRemoteCourse || !RaceController.Instance) return false;
            var course = JsonUtility.FromJson<RaceCourseData>(lastReceivedCourseJson);
            course.name = RemoteCourseName;
            if (!saveToDisk) RaceMode.DetachGrid();
            bool ok = RaceController.Instance.LoadTransientOrSavedCourse(course, lastReceivedCourseOriginHeight, saveToDisk: saveToDisk);
            applyPending = false;
            if (!ok && !saveToDisk)
            {
                lastReceivedCourseJson = RemoteCourseName = null;
                return Fail("Could not load the host course.");
            }
            return ok;
        }

        public bool SaveReceivedCourseLocally() => CourseReady && ApplyCourse(saveToDisk: true);
    }
}
