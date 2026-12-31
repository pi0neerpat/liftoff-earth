#!/usr/bin/env python3
"""Small UDP host, orbiting pilot and LAN scanner for the Viewer v1 protocol."""
from __future__ import annotations

import argparse
from collections import deque
from dataclasses import dataclass, field, fields
from enum import IntEnum
import errno
import json
import math
import secrets
import socket
import struct
import time

MAGIC = 0x4C454D50
PROTOCOL_VERSION = 1
HEADER = struct.Struct("<IBBH")
DEFAULT_HOST_PORT = 47640
LAN_BEACON_PORT = 47641
RESERVED_BRIDGE_PORTS = (47630, 47631)
MAX_PLAYERS = 8
MAX_CHUNK_PAYLOAD_BYTES = 1000
MAX_RELIABLE_CHUNKS = 64
MAX_DATAGRAM_BYTES = 1200
MAX_CALLSIGN_BYTES = 24
MAX_PLACE_LABEL_BYTES = 64
MAX_REASON_BYTES = 96
FLAG_LINKED = 1
FLAG_PAUSED = 2
FLAG_IN_BUILDER = 4
FLAG_RACING = 8
FLAG_SPECTATING = 16
CHANNEL_COURSE_SNAPSHOT_JSON = 1
CHANNEL_RACE_STATE_JSON = 2
CHANNEL_RACE_EVENT_JSON = 3
CHANNEL_NOTICE_TEXT = 4


class PacketKind(IntEnum):
    HELLO = 1
    WELCOME = 2
    REJECT = 3
    LEAVE = 4
    PING = 5
    PONG = 6
    POSE = 7
    ROSTER = 8
    RELIABLE_CHUNK = 9
    ACK = 10
    LAN_BEACON = 11


class ProtocolError(ValueError):
    pass


def validate_host_port(port):
    if not isinstance(port, int) or not 1 <= port <= 65535 or port in RESERVED_BRIDGE_PORTS:
        raise ProtocolError("Invalid or reserved UDP port")
    return port


def to_y_sea(local_unity_y: float, local_georef_height: float) -> float:
    return local_unity_y + local_georef_height


def from_y_sea(y_sea: float, local_georef_height: float) -> float:
    return y_sea - local_georef_height


def newer_u32(seq, previous):
    diff = (seq - previous) & 0xffffffff
    return 0 < diff < 0x80000000


def _control_char(c):
    return ord(c) < 32 or 127 <= ord(c) <= 159


def clamp_utf8(text, max_bytes):
    text = "".join(c for c in text if not _control_char(c))
    return text.encode("utf-8")[:max_bytes].decode("utf-8", "ignore")


def _number(value, low=-math.inf, high=math.inf):
    if type(value) not in (float, int) or not low <= value <= high or not math.isfinite(value):
        raise ProtocolError("Invalid course number or out-of-range geometry")
    return value


def _flag(data, key, default=False):
    value = data.get(key, default)
    if not isinstance(value, bool):
        raise ProtocolError(f"{key} must be a boolean")
    return value


def _check_course_size(packet):
    if not isinstance(packet, bytes) or len(packet) > MAX_RELIABLE_CHUNKS * MAX_CHUNK_PAYLOAD_BYTES:
        raise ProtocolError("Expected a course packet of at most 64,000 bytes")


def build_course_packet(raw_data, origin_height=0.0) -> bytes:
    if not isinstance(raw_data, dict) or {"googleMapsKey", "cesiumIonToken"} & raw_data.keys():
        raise ProtocolError("Expected a race course object without credentials")
    gates = raw_data.get("gates")
    if not isinstance(gates, list) or not 2 <= len(gates) <= 200:
        raise ProtocolError("A race course needs 2 to 200 gates")
    name, course_id = raw_data.get("name", ""), raw_data.get("id", "")
    if not isinstance(name, str) or not isinstance(course_id, str) or len(course_id) > 64:
        raise ProtocolError("Invalid course name or id")
    course = dict(id=course_id, name=clamp_utf8(name, 96) or "Synced Race",
                  isLap=_flag(raw_data, "isLap", True), hasExplicitMode=_flag(raw_data, "hasExplicitMode"),
                  lat=_number(raw_data.get("lat", 0), -90, 90), lon=_number(raw_data.get("lon", 0), -180, 180),
                  isMoon=_flag(raw_data, "isMoon"), bestLapSeconds=0.0, gates=[])
    for gate in gates:
        if not isinstance(gate, dict) or not isinstance(gate.get("position"), dict):
            raise ProtocolError("Each gate needs a position object")
        position = {axis: _number(gate["position"].get(axis), -5000, 5000) for axis in "xyz"}
        course["gates"].append(dict(
            position=position, yaw=_number(gate.get("yaw", 0.0)), pitch=_number(gate.get("pitch", 0.0)),
            width=_number(gate.get("width", 8.0), 0.5, 200), height=_number(gate.get("height", 6.0), 0.5, 200),
            **{key: _flag(gate, key) for key in ("isStart", "isFinish", "isStartFinish", "isPortal")}))
    envelope = dict(originHeight=float(_number(origin_height)), courseJson=json.dumps(course, separators=(",", ":")))
    packet = json.dumps(envelope, separators=(",", ":")).encode("utf-8")
    _check_course_size(packet)
    return packet


def load_course_packet(path, origin_height=0.0) -> bytes:
    def invalid_constant(value):
        raise ProtocolError("Non-finite JSON number")

    with open(path, encoding="utf-8") as stream:
        return build_course_packet(json.load(stream, parse_constant=invalid_constant), origin_height)


def normalize_quat(qx, qy, qz, qw):
    norm_sq = qx * qx + qy * qy + qz * qz + qw * qw
    if not math.isfinite(norm_sq):
        raise ProtocolError("Non-finite quaternion")
    if norm_sq <= 1e-6:
        return (0.0, 0.0, 0.0, 1.0)
    length = math.sqrt(norm_sq)
    return tuple(v / length for v in (qx, qy, qz, qw))


@dataclass
class HelloPacket:
    client_nonce: int
    callsign: str


@dataclass
class WelcomePacket:
    client_nonce: int
    assigned_peer_id: int
    slot_index: int
    origin_lat: float
    origin_lon: float
    is_moon: bool
    place_label: str
    mode: int
    room_revision: int


@dataclass
class RejectPacket:
    client_nonce: int
    reason: str


@dataclass
class LeavePacket:
    peer_id: int


@dataclass
class PingPacket:
    peer_id: int
    seq: int
    sent_time: float


@dataclass
class PongPacket(PingPacket):
    pass


@dataclass
class PosePacket:
    peer_id: int
    seq: int
    time_sec: float
    x: float
    y_sea: float
    z: float
    qx: float
    qy: float
    qz: float
    qw: float
    vx: float
    vy: float
    vz: float
    rpm0: float
    rpm1: float
    rpm2: float
    rpm3: float
    state_flags: int


@dataclass
class RosterEntry:
    peer_id: int
    slot_index: int
    ping_ms: int
    state_flags: int
    callsign: str


@dataclass
class RosterPacket:
    room_revision: int
    origin_lat: float
    origin_lon: float
    is_moon: bool
    place_label: str
    mode: int
    peers: list[RosterEntry]


@dataclass
class ReliableChunkPacket:
    msg_id: int
    channel_type: int
    chunk_index: int
    chunk_count: int
    payload: bytes


@dataclass
class AckPacket:
    msg_id: int
    chunk_index: int


@dataclass
class LanBeaconPacket:
    host_port: int
    player_count: int
    max_players: int
    is_moon: bool
    origin_lat: float
    origin_lon: float
    host_callsign: str
    place_label: str


# One layout per packet in dataclass order. s = UTF-8, p = payload, r = roster.
_LAYOUTS = {
    PacketKind.HELLO: (HelloPacket, "Is"),
    PacketKind.WELCOME: (WelcomePacket, "IBBddBsBI"),
    PacketKind.REJECT: (RejectPacket, "Is"),
    PacketKind.LEAVE: (LeavePacket, "B"),
    PacketKind.PING: (PingPacket, "BId"),
    PacketKind.PONG: (PongPacket, "BId"),
    PacketKind.POSE: (PosePacket, "BId" + "f" * 14 + "B"),
    PacketKind.ROSTER: (RosterPacket, "IddBsBr"),
    PacketKind.RELIABLE_CHUNK: (ReliableChunkPacket, "IBHHp"),
    PacketKind.ACK: (AckPacket, "IH"),
    PacketKind.LAN_BEACON: (LanBeaconPacket, "HBBBddss"),
}
_KINDS = {cls: kind for kind, (cls, _) in _LAYOUTS.items()}
_ENTRY = "BBHBs"
_LIMITS = dict(callsign=MAX_CALLSIGN_BYTES, host_callsign=MAX_CALLSIGN_BYTES,
               place_label=MAX_PLACE_LABEL_BYTES, reason=MAX_REASON_BYTES,
               payload=MAX_CHUNK_PAYLOAD_BYTES)


def _check(pkt):
    if hasattr(pkt, "is_moon") and pkt.is_moon not in (0, 1):
        raise ProtocolError("Invalid isMoon")
    if isinstance(pkt, (WelcomePacket, RosterPacket, LanBeaconPacket)):
        if not -90 <= pkt.origin_lat <= 90 or not -180 <= pkt.origin_lon <= 180:
            raise ProtocolError("Invalid room anchor")
    if isinstance(pkt, (WelcomePacket, RosterPacket)) and pkt.mode not in (0, 1):
        raise ProtocolError("Invalid room mode")
    if isinstance(pkt, WelcomePacket):
        if not 2 <= pkt.assigned_peer_id <= 254 or not 1 <= pkt.slot_index < MAX_PLAYERS:
            raise ProtocolError("Invalid peer assignment")
    if isinstance(pkt, RosterEntry):
        if (not 1 <= pkt.peer_id <= 254 or not 0 <= pkt.slot_index < MAX_PLAYERS or
                (pkt.peer_id == 1) != (pkt.slot_index == 0)):
            raise ProtocolError("Invalid roster entry")
    if isinstance(pkt, RosterPacket):
        if (len({p.peer_id for p in pkt.peers}) != len(pkt.peers) or
                len({p.slot_index for p in pkt.peers}) != len(pkt.peers)):
            raise ProtocolError("Duplicate roster peer or slot")
    if isinstance(pkt, AckPacket) and not 0 <= pkt.chunk_index < MAX_RELIABLE_CHUNKS:
        raise ProtocolError("Invalid ACK index")
    if isinstance(pkt, ReliableChunkPacket):
        if not CHANNEL_COURSE_SNAPSHOT_JSON <= pkt.channel_type <= CHANNEL_NOTICE_TEXT:
            raise ProtocolError("Unknown channel")
        if not 0 <= pkt.chunk_index < pkt.chunk_count <= MAX_RELIABLE_CHUNKS:
            raise ProtocolError("Invalid chunk index or count")
        if len(pkt.payload) > MAX_CHUNK_PAYLOAD_BYTES:
            raise ProtocolError("Oversized chunk")
    if isinstance(pkt, LanBeaconPacket):
        validate_host_port(pkt.host_port)
        if not 1 <= pkt.max_players <= MAX_PLAYERS or not 0 <= pkt.player_count <= pkt.max_players:
            raise ProtocolError("Invalid beacon player count")


def _write(out, pkt, layout):
    _check(pkt)
    for f, code in zip(fields(pkt), layout):
        value = getattr(pkt, f.name)
        if code == "r":
            if len(value) > MAX_PLAYERS:
                raise ProtocolError("Too many peers")
            out.append(len(value))
            for entry in value:
                _write(out, entry, _ENTRY)
        elif code in "sp":
            if code == "s":
                value = clamp_utf8(value, _LIMITS[f.name]).encode()
            out.extend(struct.pack("<H", len(value)))
            out.extend(value)
        else:
            if code in "df" and not math.isfinite(value):
                raise ProtocolError("Non-finite number")
            out.extend(struct.pack("<" + code, value))


def encode_packet(pkt, flags=0) -> bytes:
    try:
        kind = _KINDS[type(pkt)]
        out = bytearray(HEADER.pack(MAGIC, PROTOCOL_VERSION, kind, flags))
        _write(out, pkt, _LAYOUTS[kind][1])
    except (struct.error, OverflowError, UnicodeError, KeyError, TypeError) as exc:
        raise ProtocolError("Invalid packet field") from exc
    if len(out) > MAX_DATAGRAM_BYTES:
        raise ProtocolError("Oversized datagram")
    return bytes(out)


def decode_packet(data):
    if not HEADER.size <= len(data) <= MAX_DATAGRAM_BYTES:
        raise ProtocolError("Invalid datagram size")
    magic, version, kind, flags = HEADER.unpack_from(data)
    if magic != MAGIC or version != PROTOCOL_VERSION or kind not in _LAYOUTS:
        raise ProtocolError("Unknown header")
    pos = HEADER.size

    def number(code):
        nonlocal pos
        value, = struct.unpack_from("<" + code, data, pos)
        pos += struct.calcsize("<" + code)
        if code in "df" and not math.isfinite(value):
            raise ProtocolError("Non-finite number")
        return value

    def read(cls, layout):
        nonlocal pos
        values = []
        for f, code in zip(fields(cls), layout):
            if code == "r":
                count = number("B")
                if count > MAX_PLAYERS:
                    raise ProtocolError("Too many peers")
                value = [read(RosterEntry, _ENTRY) for _ in range(count)]
            elif code in "sp":
                size = number("H")
                if size > _LIMITS[f.name] or pos + size > len(data):
                    raise ProtocolError("Invalid field length")
                value = bytes(data[pos:pos + size])
                pos += size
                if code == "s":
                    value = value.decode("utf-8")
                    if any(map(_control_char, value)):
                        raise ProtocolError("Control character in string")
            else:
                value = number(code)
                if f.name == "is_moon" and value in (0, 1):
                    value = bool(value)
            values.append(value)
        pkt = cls(*values)
        _check(pkt)
        return pkt

    try:
        pkt = read(*_LAYOUTS[kind])
    except (struct.error, UnicodeError) as exc:
        raise ProtocolError("Truncated field or invalid UTF-8") from exc
    if pos != len(data):
        raise ProtocolError("Trailing bytes")
    if isinstance(pkt, PosePacket):
        pkt.qx, pkt.qy, pkt.qz, pkt.qw = normalize_quat(pkt.qx, pkt.qy, pkt.qz, pkt.qw)
    return PacketKind(kind), flags, pkt


class ReliableSender:
    def __init__(self):
        self._next = 1
        self._pending = {}
        self.failed_msg_ids = set()

    @property
    def pending_count(self):
        return len(self._pending)

    def enqueue(self, channel_type, payload, now=None):
        if not CHANNEL_COURSE_SNAPSHOT_JSON <= channel_type <= CHANNEL_NOTICE_TEXT:
            raise ProtocolError("Unknown channel")
        size = MAX_CHUNK_PAYLOAD_BYTES
        count = max(1, (len(payload) + size - 1) // size)
        if count > MAX_RELIABLE_CHUNKS:
            raise ProtocolError("Message exceeds 64 chunks")
        if len(self._pending) + count > 256:
            raise ProtocolError("Reliable send queue full")
        mid = self._next
        self._next = (mid + 1) & 0xffffffff
        for i in range(count):
            chunk = ReliableChunkPacket(mid, channel_type, i, count, payload[i*size:(i+1)*size])
            self._pending[mid, i] = (chunk, now, 0)
        return mid

    def poll_due(self, now, retry_interval=0.25, max_retries=12) -> list[ReliableChunkPacket]:
        due = []
        for key, (chunk, last, attempts) in list(self._pending.items()):
            if last is not None and now < last + (retry_interval if attempts else 0):
                continue
            if attempts > max_retries:
                del self._pending[key]
                self.failed_msg_ids.add(chunk.msg_id)
                if len(self.failed_msg_ids) > 256:
                    self.failed_msg_ids.pop()
            else:
                due.append(chunk)
                self._pending[key] = (chunk, now, attempts + 1)
        return due

    def handle_ack(self, msg_id, chunk_index):
        return self._pending.pop((msg_id, chunk_index), None) is not None


class ReliableReassembler:
    def __init__(self):
        self._partial = {}
        self._completed = {}

    def receive_chunk(self, peer_id, chunk, now) -> tuple[AckPacket, tuple[int, int, bytes] | None]:
        _check(chunk)
        key = peer_id, chunk.msg_id
        ack = AckPacket(chunk.msg_id, chunk.chunk_index)
        if key in self._completed:
            return ack, None
        if key not in self._partial and len(self._partial) + len(self._completed) >= 512:
            raise ProtocolError("Reliable receive queue full")
        channel, count, parts, _ = self._partial.get(
            key, (chunk.channel_type, chunk.chunk_count, {}, now))
        if (channel, count) != (chunk.channel_type, chunk.chunk_count):
            raise ProtocolError("Conflicting chunk metadata")
        parts.setdefault(chunk.chunk_index, chunk.payload)
        if len(parts) < count:
            self._partial[key] = channel, count, parts, now
            return ack, None
        self._partial.pop(key, None)
        self._completed[key] = now
        return ack, (chunk.msg_id, channel, b"".join(parts[i] for i in range(count)))

    def gc(self, now, stale_timeout=10.0, completed_ttl=30.0):
        stale = [k for k, v in self._partial.items() if now - v[-1] >= stale_timeout]
        expired = [k for k, t in self._completed.items() if now - t >= completed_ttl]
        for key in stale:
            del self._partial[key]
        for key in expired:
            del self._completed[key]
        return len(stale) + len(expired)


@dataclass
class _Peer:
    addr: tuple
    nonce: int
    entry: RosterEntry
    last_seen: float = 0.0
    sender: ReliableSender = field(default_factory=ReliableSender)
    receiver: ReliableReassembler = field(default_factory=ReliableReassembler)


def _orbit(peer_id, seq, now, radius, altitude, speed, georef_height):
    angle = now * speed / radius
    x, z = math.cos(angle), math.sin(angle)
    return PosePacket(peer_id, seq, now, radius*x, to_y_sea(altitude, georef_height),
                      radius*z, 0, -math.sin(angle/2), 0, math.cos(angle/2),
                      -speed*z, 0, speed*x, 5000, 5000, 5000, 5000, FLAG_LINKED)


class _Endpoint:
    def __init__(self, bind_addr, port):
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            self.sock.bind((bind_addr, port))
            self.sock.setblocking(False)
            self.port = validate_host_port(self.sock.getsockname()[1])
        except Exception:
            self.sock.close()
            raise
        self.received_poses = {}
        self.received_reliable = deque(maxlen=256)
        self._seq = 0

    def _send(self, pkt, addr):
        try:
            self.sock.sendto(encode_packet(pkt), addr)
        except (BlockingIOError, ConnectionResetError):
            pass  # UDP loss. Reliable chunks will be retried.

    def _drain(self, now):
        for _ in range(256):
            try:
                data, addr = self.sock.recvfrom(MAX_DATAGRAM_BYTES + 1)
            except (BlockingIOError, ConnectionResetError):
                break
            except OSError as e:
                if e.errno in (errno.EMSGSIZE, 10040):
                    continue
                raise
            try:
                kind, _, pkt = decode_packet(data)
                self._handle(addr, kind, pkt, now)
            except ProtocolError:
                continue

    def _accept_pose(self, pkt):
        previous = self.received_poses.get(pkt.peer_id)
        if previous and not newer_u32(pkt.seq, previous.seq):
            return False
        self.received_poses[pkt.peer_id] = pkt
        return True

    def _control(self, peer, kind, pkt, now, local_id):
        rtt = None
        if kind in (PacketKind.PING, PacketKind.PONG) and pkt.peer_id != peer.entry.peer_id:
            return
        if kind == PacketKind.PING:
            self._send(PongPacket(local_id, pkt.seq, pkt.sent_time), peer.addr)
        elif kind == PacketKind.PONG:
            rtt = max(0, min(65535, (now - pkt.sent_time) * 1000))
            peer.entry.ping_ms = round(rtt)
        elif kind == PacketKind.ACK:
            peer.sender.handle_ack(pkt.msg_id, pkt.chunk_index)
        elif kind == PacketKind.RELIABLE_CHUNK:
            pid = peer.entry.peer_id
            ack, message = peer.receiver.receive_chunk(pid, pkt, now)
            self._send(ack, peer.addr)
            if message is not None:
                self.received_reliable.append((pid, *message))
        else:
            return
        peer.last_seen = now
        return rtt

    def _flush(self, peer, now):
        peer.receiver.gc(now)
        for chunk in peer.sender.poll_due(now):
            self._send(chunk, peer.addr)

    def run_forever(self, rate=None):
        try:
            while True:
                self.poll()
                time.sleep(1 / (rate or self.rate))
        finally:
            self.close()

    def close(self):
        self.sock.close()


class SimHost(_Endpoint):
    def __init__(self, bind_addr="0.0.0.0", port=DEFAULT_HOST_PORT, name="SimHost",
                 lat=37.8199, lon=-122.4783, place="Golden Gate", moon=False,
                 orbit=False, beacon=True, beacon_port=LAN_BEACON_PORT,
                 max_players=MAX_PLAYERS, course=None, orbit_radius=25, altitude=15,
                 speed=12, georef_height=0, rate=25):
        if port != 0:
            validate_host_port(port)
        if not 1 <= max_players <= MAX_PLAYERS:
            raise ProtocolError("Room size must be 1 through 8")
        if beacon:
            validate_host_port(beacon_port)
        if course is not None:
            _check_course_size(course)
        if orbit_radius <= 0 or rate <= 0:
            raise ValueError("Radius and rate must be positive")
        super().__init__(bind_addr, port)
        self.entry = RosterEntry(1, 0, 0, FLAG_LINKED if orbit else 0, name)
        self.origin = lat, lon, moon, place
        self.mode = int(course is not None)
        self.course = course
        self.orbit = orbit
        self._motion = orbit_radius, altitude, speed, georef_height
        self.rate = rate
        self.max_players = max_players
        self.peers = {}
        self.room_revision = 1
        self._next_status = self._next_pose = 0
        self._ping_seq = 0
        self.beacon_port = beacon_port if beacon else None
        if beacon:
            try:
                self.sock.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
            except OSError:
                self.beacon_port = None

    @property
    def peer_count(self):
        return len(self.peers)

    def _broadcast(self, pkt, exclude=None):
        for pid, peer in self.peers.items():
            if pid != exclude:
                self._send(pkt, peer.addr)

    def _roster(self):
        entries = [self.entry] + [p.entry for p in self.peers.values()]
        self._broadcast(RosterPacket(self.room_revision, *self.origin, self.mode, entries))

    def _remove(self, pid):
        del self.peers[pid]
        self.received_poses.pop(pid, None)
        self.room_revision = (self.room_revision + 1) & 0xFFFFFFFF
        self._broadcast(LeavePacket(pid))
        self._roster()

    def _handle(self, addr, kind, pkt, now):
        peer = next((p for p in self.peers.values() if p.addr == addr), None)
        if kind == PacketKind.HELLO:
            if peer and pkt.client_nonce != peer.nonce:
                self._remove(peer.entry.peer_id)
                peer = None
            if not peer:
                if self.peer_count + 1 >= self.max_players:
                    self._send(RejectPacket(pkt.client_nonce, "Room full"), addr)
                    return
                pid = next(i for i in range(2, self.max_players + 1) if i not in self.peers)
                peer = _Peer(addr, pkt.client_nonce, RosterEntry(pid, pid-1, 0, 0, pkt.callsign))
                self.peers[pid] = peer
                self.room_revision = (self.room_revision + 1) & 0xFFFFFFFF
                if self.course is not None:
                    peer.sender.enqueue(CHANNEL_COURSE_SNAPSHOT_JSON, self.course, now)
            peer.last_seen = now
            self._send(WelcomePacket(peer.nonce, peer.entry.peer_id, peer.entry.slot_index,
                                     *self.origin, self.mode, self.room_revision), addr)
            self._roster()
            return
        if peer is None:
            return
        pid = peer.entry.peer_id
        if kind in (PacketKind.LEAVE, PacketKind.POSE) and pkt.peer_id != pid:
            return
        if kind == PacketKind.LEAVE:
            self._remove(pid)
        elif kind == PacketKind.POSE:
            peer.last_seen = now
            if not self._accept_pose(pkt):
                return
            peer.entry.state_flags = pkt.state_flags
            self._broadcast(pkt, exclude=pid)
        else:
            self._control(peer, kind, pkt, now, 1)

    def send_reliable_to_peer(self, peer_id, channel_type, payload, now=None):
        return self.peers[peer_id].sender.enqueue(channel_type, payload, now)

    def send_reliable_to_all(self, channel_type, payload, now=None):
        return {pid: self.send_reliable_to_peer(pid, channel_type, payload, now)
                for pid in self.peers}

    def poll(self, now=None):
        now = time.monotonic() if now is None else now
        self._drain(now)
        for pid, peer in list(self.peers.items()):
            if now - peer.last_seen > 8.0:
                self._remove(pid)
            else:
                self._flush(peer, now)
        if self.orbit and now >= self._next_pose:
            self._seq = (self._seq + 1) & 0xffffffff
            self._broadcast(_orbit(1, self._seq, now, *self._motion))
            self._next_pose = now + 1/self.rate
        if now >= self._next_status:
            self._next_status = now + 1
            self._roster()
            self._ping_seq = (self._ping_seq + 1) & 0xffffffff
            self._broadcast(PingPacket(1, self._ping_seq, now))
            if self.beacon_port:
                lat, lon, moon, place = self.origin
                beacon = LanBeaconPacket(self.port, self.peer_count + 1, self.max_players,
                                         moon, lat, lon, self.entry.callsign, place)
                try:
                    self._send(beacon, ("255.255.255.255", self.beacon_port))
                except OSError:
                    pass

    def close(self):
        if self.sock.fileno() >= 0:
            self._broadcast(LeavePacket(1))
        super().close()


class SimClient(_Endpoint):
    def __init__(self, host, port=DEFAULT_HOST_PORT, name="Bot1", orbit=False,
                 orbit_radius=25, altitude=15, speed=12, georef_height=0, rate=25):
        addr = socket.gethostbyname(host), validate_host_port(port)
        if orbit_radius <= 0 or rate <= 0:
            raise ValueError("Radius and rate must be positive")
        super().__init__("0.0.0.0", 0)
        self._host = _Peer(addr, secrets.randbits(32), RosterEntry(1, 0, 0, 0, ""))
        self.sender = self._host.sender
        self.name = name
        self.connected = False
        self.welcome = self.peer_id = self.slot_index = self.rejected_reason = None
        self.last_roster = self.last_rtt_ms = None
        self.room_revision = None
        self._started = time.monotonic()
        self._next_hello = self._next_ping = self._next_pose = 0
        self.orbit = orbit
        self._motion = orbit_radius, altitude, speed, georef_height
        self.rate = rate

    def _handle(self, addr, kind, pkt, now):
        if addr != self._host.addr or self._next_hello == math.inf or self.rejected_reason is not None:
            return
        if kind in (PacketKind.WELCOME, PacketKind.REJECT):
            if pkt.client_nonce != self._host.nonce or self.connected:
                return
            self._host.last_seen = now
            if kind == PacketKind.REJECT:
                self.rejected_reason = pkt.reason
            else:
                self.welcome = pkt
                self.room_revision = pkt.room_revision
                self.peer_id, self.slot_index = pkt.assigned_peer_id, pkt.slot_index
                self.connected = True
            return
        if not self.connected:
            return
        if kind == PacketKind.ROSTER:
            if self.room_revision is not None and newer_u32(self.room_revision, pkt.room_revision):
                return
            self.room_revision = pkt.room_revision
            self.last_roster = pkt
        elif kind == PacketKind.POSE:
            self._accept_pose(pkt)
        elif kind == PacketKind.LEAVE:
            self.received_poses.pop(pkt.peer_id, None)
            if pkt.peer_id in (1, self.peer_id):
                self.connected = False
                self._next_hello = math.inf
        else:
            rtt = self._control(self._host, kind, pkt, now, self.peer_id)
            if rtt is not None:
                self.last_rtt_ms = rtt
            return
        self._host.last_seen = now

    def send_ping(self, now=None):
        now = time.monotonic() if now is None else now
        self._seq = (self._seq + 1) & 0xffffffff
        self._send(PingPacket(self.peer_id, self._seq, now), self._host.addr)

    def send_pose(self, pose):
        self._send(pose, self._host.addr)

    def send_reliable(self, channel_type, payload, now=None):
        return self.sender.enqueue(channel_type, payload, now)

    def orbit_pose(self, now=None):
        now = time.monotonic() if now is None else now
        self._seq = (self._seq + 1) & 0xffffffff
        return _orbit(self.peer_id, self._seq, now, *self._motion)

    def poll(self, now=None):
        now = time.monotonic() if now is None else now
        self._drain(now)
        if ((self.connected and now - self._host.last_seen > 8.0) or
                (not self.connected and now - self._started >= 6.0)):
            self.connected = False
            self._next_hello = math.inf
            return
        if not self.connected:
            if self.rejected_reason is None and now >= self._next_hello:
                self._send(HelloPacket(self._host.nonce, self.name), self._host.addr)
                self._next_hello = now + 0.5
            return
        if now >= self._next_ping:
            self.send_ping(now)
            self._next_ping = now + 1
        if self.orbit and now >= self._next_pose:
            self.send_pose(self.orbit_pose(now))
            self._next_pose = now + 1/self.rate
        self._flush(self._host, now)

    def run_forever(self, rate=None):
        try:
            while self.rejected_reason is None and self._next_hello != math.inf:
                was_connected = self.connected
                self.poll()
                if self.connected and not was_connected:
                    print(f"Joined as peer {self.peer_id}, slot {self.slot_index}", flush=True)
                time.sleep(1 / (rate or self.rate))
            if self.rejected_reason is not None:
                print("Host rejected join")
        finally:
            self.close()

    def close(self, send_leave=True):
        if self.connected and send_leave:
            self._send(LeavePacket(self.peer_id), self._host.addr)
        self.connected = False
        super().close()


def scan_lan(timeout=3.0, beacon_port=LAN_BEACON_PORT) -> list[dict]:
    rooms = {}
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as sock:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        sock.bind(("", validate_host_port(beacon_port)))
        deadline = time.monotonic() + timeout
        while (remaining := deadline - time.monotonic()) > 0:
            sock.settimeout(remaining)
            try:
                data, addr = sock.recvfrom(MAX_DATAGRAM_BYTES + 1)
                kind, _, pkt = decode_packet(data)
            except socket.timeout:
                break
            except OSError as e:
                if e.errno in (errno.EMSGSIZE, 10040):
                    continue
                raise
            except ProtocolError:
                continue
            if kind == PacketKind.LAN_BEACON:
                key = addr[0], pkt.host_port
                if key in rooms or len(rooms) < 128:
                    rooms[key] = dict(host=addr[0], **vars(pkt))
    return list(rooms.values())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_mutually_exclusive_group(required=True)
    modes.add_argument("--host", action="store_true")
    modes.add_argument("--join", metavar="HOST:PORT")
    modes.add_argument("--lan-scan", action="store_true")
    parser.add_argument("--port", type=int, default=DEFAULT_HOST_PORT)
    parser.add_argument("--bind", default="0.0.0.0")
    parser.add_argument("--name")
    parser.add_argument("--place", default="Golden Gate")
    parser.add_argument("--moon", action="store_true")
    parser.add_argument("--orbit", action="store_true")
    parser.add_argument("--course-file")
    parser.add_argument("--beacon-port", type=int, default=LAN_BEACON_PORT)
    parser.add_argument("--no-beacon", action="store_true")
    for option, default in [("lat", 37.8199), ("lon", -122.4783), ("orbit-radius", 25),
                            ("altitude", 15), ("speed", 12), ("georef-height", 0),
                            ("rate", 25), ("timeout", 3)]:
        parser.add_argument("--" + option, type=float, default=default)
    args = parser.parse_args()
    if not all(math.isfinite(v) for v in vars(args).values() if isinstance(v, float)):
        parser.error("Numeric options must be finite")
    if not -90 <= args.lat <= 90 or not -180 <= args.lon <= 180:
        parser.error("Latitude must be in [-90, 90] and longitude in [-180, 180]")
    if min(args.orbit_radius, args.rate, args.timeout) <= 0:
        parser.error("Orbit radius, rate and timeout must be positive")
    course = None
    if args.course_file is not None:
        if not args.host:
            parser.error("--course-file requires --host")
        try:
            course = load_course_packet(args.course_file, args.georef_height)
        except (OSError, ValueError, OverflowError, RecursionError) as exc:
            parser.error(f"Invalid --course-file (expected UTF-8 race course JSON): {exc}")
    try:
        if args.lan_scan:
            for room in scan_lan(args.timeout, args.beacon_port):
                print(f"{room['host']}:{room['host_port']}  "
                      f"{room['player_count']}/{room['max_players']} players")
            return
        if args.host:
            endpoint = SimHost(args.bind, validate_host_port(args.port), args.name or "SimHost",
                               args.lat, args.lon, args.place, args.moon, args.orbit,
                               not args.no_beacon, args.beacon_port, course=course,
                               orbit_radius=args.orbit_radius, altitude=args.altitude, speed=args.speed,
                               georef_height=args.georef_height, rate=args.rate)
            print(f"Hosting on UDP {endpoint.port}", flush=True)
        else:
            host, port = args.join.rsplit(":", 1)
            endpoint = SimClient(host, int(port), args.name or "Bot1", True,
                                 args.orbit_radius, args.altitude, args.speed,
                                 args.georef_height, args.rate)
        endpoint.run_forever()
    except KeyboardInterrupt:
        pass
    except (OSError, ValueError, OverflowError):
        parser.error("Check UDP access, host, ports, numeric options and course file")


if __name__ == "__main__":
    main()
