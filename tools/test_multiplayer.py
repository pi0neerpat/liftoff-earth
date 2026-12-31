"""Viewer multiplayer wire fixtures and real loopback peers. No Unity required."""
from dataclasses import replace
import errno
import json
import math
import pathlib
import re
import struct
import tempfile
import time
import unittest
from unittest.mock import patch

if __package__:
    from . import mp_peer_sim as mp
else:
    import mp_peer_sim as mp

REPO = pathlib.Path(__file__).resolve().parents[1]
POSE = mp.PosePacket(1, 42, 3.25, 1, 65, -2, 0, 0, 0, 1, 4, 5, 6,
                     100, 200, 300, 400, 9)
WELCOME = mp.WelcomePacket(123, 2, 1, 37.8, -122.4, True, "月", 1, 7)
ROSTER = mp.RosterPacket(7, 37.8, -122.4, False, "Bay", 1,
                         [mp.RosterEntry(2, 1, 45, 9, "飛")])
BEACON = mp.LanBeaconPacket(47640, 2, 8, False, 37.8, -122.4, "Host", "Bay")
CHUNK = mp.ReliableChunkPacket(77, 1, 0, 1, b"abc")
GATE = dict(position=dict(x=0, y=5, z=0), yaw=0, pitch=0, width=8, height=6,
            isStart=False, isFinish=False, isStartFinish=False, isPortal=False)
TRACK = dict(name="Bay", id="bay", isLap=False, hasExplicitMode=True, lat=37.8,
             lon=-122.4, isMoon=False, bestLapSeconds=0.0,
             gates=[dict(GATE, position=dict(x=i, y=5, z=0), isStart=i == 0, isFinish=i == 14)
                    for i in range(15)])
COURSE = json.dumps(dict(originHeight=50.0, courseJson=json.dumps(TRACK, separators=(",", ":")))).encode()


class CourseTests(unittest.TestCase):
    def test_course_envelope(self):
        raw = dict(TRACK, name="\n" + "月" * 33, extra="drop", bestLapSeconds=52,
                   gates=[dict(GATE, extra="drop"), {"position": GATE["position"]}])
        packet = json.loads(mp.build_course_packet(raw, 50))
        self.assertEqual(packet["originHeight"], 50)
        self.assertEqual(json.loads(packet["courseJson"]), dict(TRACK, name="月" * 32, gates=[GATE, GATE]))
        self.assertNotIn(b"drop", mp.build_course_packet(raw))
        self.assertIn(b"Synced Race", mp.build_course_packet(dict(TRACK, name="\x00")))

    def test_invalid_courses(self):
        for raw in ([], {}, dict(TRACK, googleMapsKey=""), dict(TRACK, cesiumIonToken=""),
                    dict(TRACK, id="x"*65), dict(TRACK, name=1), dict(TRACK, lat=91),
                    dict(TRACK, lon=-181), dict(TRACK, isLap=1), dict(TRACK, isMoon="false"),
                    dict(TRACK, hasExplicitMode=None), dict(TRACK, gates=[GATE]),
                    dict(TRACK, gates=[GATE]*201)):
            self.assertRaises(ValueError, mp.build_course_packet, raw)
        for bad in (None, {}, dict(GATE, position={}), dict(GATE, position=dict(x=True, y=0, z=0)),
                    dict(GATE, position=dict(x=0, y=5001, z=0)), dict(GATE, yaw=math.nan),
                    dict(GATE, pitch=math.inf), dict(GATE, width=0.49), dict(GATE, height=201),
                    dict(GATE, isPortal=1)):
            self.assertRaises(ValueError, mp.build_course_packet, {"gates": [GATE, bad]})
        tiny = -1.2345678901234567e-128
        large = dict(GATE, position=dict.fromkeys("xyz", tiny), yaw=tiny, pitch=tiny,
                     width=1.2345678901234567, height=1.2345678901234567)
        self.assertRaisesRegex(ValueError, "64,000", mp.build_course_packet,
                               dict(TRACK, gates=[large]*200, id="月"*64, name="月"*32))
        self.assertRaises(ValueError, mp.SimHost, course=bytes(64001))

    def test_file_before_udp(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = pathlib.Path(tmp) / "viewer.json"
            path.write_text(json.dumps(TRACK))
            self.assertEqual(json.loads(json.loads(mp.load_course_packet(path))["courseJson"]), TRACK)
            for data in (b"\xff", b"[]", json.dumps(dict(TRACK, extra=math.nan)).encode(),
                         b'{"googleMapsKey":"private"}'):
                path.write_bytes(data)
                self.assertRaises(ValueError, mp.load_course_packet, path)
            with patch("sys.argv", ["sim", "--host", "--course-file", str(path)]), \
                    patch("sys.stderr"), patch.object(mp.socket, "socket") as udp:
                with self.assertRaises(SystemExit) as error:
                    mp.main()
                self.assertNotEqual(error.exception.code, 0)
                udp.assert_not_called()


class ProtocolTests(unittest.TestCase):
    def test_wire(self):
        self.assertEqual(struct.pack("<I", mp.MAGIC), b"PMEL")
        self.assertEqual(mp.HEADER.size, 8)
        packets = [mp.HelloPacket(123, "飛"), WELCOME, mp.RejectPacket(123, "full"),
                   mp.LeavePacket(1), mp.PingPacket(1, 2, 0.5), mp.PongPacket(1, 2, 0.5),
                   POSE, ROSTER, CHUNK, mp.AckPacket(77, 0), BEACON]
        for kind, pkt in enumerate(packets, 1):
            with self.subTest(kind=kind):
                data = mp.encode_packet(pkt, 0x1234)
                self.assertEqual(data[:8], b"PMEL\x01" + bytes([kind, 52, 18]))
                self.assertEqual(mp.decode_packet(data), (mp.PacketKind(kind), 0x1234, pkt))
                for bad in (data[:-1], data + b"X"):
                    self.assertRaises(mp.ProtocolError, mp.decode_packet, bad)
        self.assertEqual(len(mp.encode_packet(POSE)), 78)
        self.assertEqual(mp.encode_packet(POSE)[8:], struct.pack(
            "<BId14fB", 1, 42, 3.25, 1, 65, -2, 0, 0, 0, 1, 4, 5, 6, 100, 200, 300, 400, 9))
        self.assertAlmostEqual(mp.decode_packet(mp.encode_packet(replace(POSE, x=0.1)))[2].x, 0.1)

    def test_strings(self):
        for pkt, field, limit, offset in [
                (mp.HelloPacket(1, ""), "callsign", 24, 12),
                (WELCOME, "place_label", 64, 31),
                (mp.RejectPacket(1, ""), "reason", 96, 12)]:
            prefix = "é" + "a" * (limit - 3)
            long = replace(pkt, **{field: prefix + "飛"})
            self.assertEqual(mp.decode_packet(mp.encode_packet(long))[2],
                             replace(pkt, **{field: prefix}))
            data = mp.encode_packet(pkt)
            end = offset + 2 + struct.unpack_from("<H", data, offset)[0]
            for bad in (b"x" * (limit + 1), b"\xff"):
                raw = data[:offset] + struct.pack("<H", len(bad)) + bad + data[end:]
                self.assertRaises(mp.ProtocolError, mp.decode_packet, raw)

    def test_ports(self):
        for port in (-1, 0, 47630, 47631, 65536):
            self.assertRaises(mp.ProtocolError, mp.validate_host_port, port)
        self.assertEqual(mp.validate_host_port(47640), 47640)

    def test_codec_parity(self):
        for pkt in (WELCOME, ROSTER, BEACON):
            for field, value in (("origin_lat", -91), ("origin_lon", 181)):
                self.assertRaises(mp.ProtocolError, mp.encode_packet, replace(pkt, **{field: value}))
                raw = mp.encode_packet(pkt).replace(struct.pack("<d", getattr(pkt, field)), struct.pack("<d", value))
                self.assertRaises(mp.ProtocolError, mp.decode_packet, raw)
        for pkt in (replace(WELCOME, mode=2), replace(ROSTER, mode=2),
                    replace(WELCOME, assigned_peer_id=1), replace(WELCOME, assigned_peer_id=255),
                    replace(WELCOME, slot_index=0), replace(WELCOME, slot_index=8)):
            self.assertRaises(mp.ProtocolError, mp.encode_packet, pkt)
        for pid, slot in ((2, 2), (3, 1), (1, 2), (3, 0), (255, 2), (3, 8)):
            entry = replace(ROSTER.peers[0], peer_id=pid, slot_index=slot)
            self.assertRaises(mp.ProtocolError, mp.encode_packet, replace(ROSTER, peers=ROSTER.peers + [entry]))
        for char in ("\n", "\x7f", "\x80", "\x9f"):
            self.assertEqual(mp.clamp_utf8(char + "abc", 3), "abc")
            raw = mp.encode_packet(mp.HelloPacket(1, "x" * len(char.encode())))
            self.assertRaises(mp.ProtocolError, mp.decode_packet, raw[:-len(char.encode())] + char.encode())
        self.assertEqual(mp.decode_packet(mp.encode_packet(replace(POSE, qw=0)))[2], POSE)

    def test_near_zero_quaternion(self):
        for x in (0.0005, 0.001):
            self.assertEqual(mp.normalize_quat(x, 0, 0, 0), (0., 0., 0., 1.))
        self.assertEqual(mp.normalize_quat(0.002, 0, 0, 0), (1., 0., 0., 0.))

    def test_bad_packets(self):
        data = mp.encode_packet(POSE)
        for bad in (data[:7], b"X" + data[1:], data[:4] + b"\x02" + data[5:],
                    data[:5] + b"\xff" + data[6:], bytes(1201)):
            self.assertRaises(mp.ProtocolError, mp.decode_packet, bad)
        for pkt, offset, value in [(WELCOME, 30, 2), (BEACON, 12, 2), (ROSTER, 28, 2),
                                   (ROSTER, 35, 9), (CHUNK, 15, 0), (CHUNK, 15, 65),
                                   (CHUNK, 13, 1), (CHUNK, 17, 2), (CHUNK, 17, 4)]:
            raw = bytearray(mp.encode_packet(pkt))
            raw[offset] = value
            self.assertRaises(mp.ProtocolError, mp.decode_packet, raw)
        raw = mp.encode_packet(CHUNK)[:17] + struct.pack("<H", 1001) + bytes(1001)
        self.assertRaises(mp.ProtocolError, mp.decode_packet, raw)
        self.assertRaises(mp.ProtocolError, mp.encode_packet, replace(ROSTER, peers=ROSTER.peers * 9))
        self.assertRaises(mp.ProtocolError, mp.encode_packet, replace(CHUNK, chunk_count=0))

    def test_nonfinite(self):
        for pkt, field, offset, fmt in [
                (POSE, "time_sec", 13, "d"), (POSE, "rpm3", 73, "f"),
                (WELCOME, "origin_lat", 14, "d"), (ROSTER, "origin_lon", 20, "d"),
                (mp.PingPacket(1, 2, 3), "sent_time", 13, "d"),
                (mp.PongPacket(1, 2, 3), "sent_time", 13, "d"),
                (BEACON, "origin_lat", 13, "d")]:
            for value in (math.nan, math.inf, -math.inf):
                self.assertRaises(mp.ProtocolError, mp.encode_packet, replace(pkt, **{field: value}))
                raw = bytearray(mp.encode_packet(pkt))
                struct.pack_into("<" + fmt, raw, offset, value)
                self.assertRaises(mp.ProtocolError, mp.decode_packet, raw)

    def test_boot_and_goto(self):
        for local, height, remote, other_height in [(15, 50, 65, 0), (65, 0, 15, 50)]:
            sea = mp.to_y_sea(local, height)
            self.assertEqual(sea, 65)
            self.assertEqual(mp.from_y_sea(sea, other_height), remote)


class ReliableTests(unittest.TestCase):
    def test_delivery(self):
        sender = mp.ReliableSender()
        receiver = mp.ReliableReassembler()
        mid = sender.enqueue(1, COURSE, 0)
        chunks = sender.poll_due(0)
        self.assertGreater(len(COURSE), 2500)
        self.assertEqual(len(chunks), 3)
        self.assertTrue(all(len(c.payload) <= 1000 for c in chunks))
        for i, fresh in [(2, True), (2, False), (0, True), (1, True), (0, False)]:
            ack, message = receiver.receive_chunk(4, chunks[i], 0)
            self.assertEqual(ack, mp.AckPacket(mid, i))
            self.assertEqual(message, (mid, 1, COURSE) if i == 1 else None)
            self.assertEqual(sender.handle_ack(mid, i), fresh)
        self.assertEqual(sender.pending_count, 0)
        self.assertFalse(sender.handle_ack(mid, 1))
        receiver.receive_chunk(5, chunks[0], 0)
        self.assertEqual(receiver.gc(11), 1)
        self.assertEqual(receiver.gc(31), 1)
        self.assertRaises(mp.ProtocolError, sender.enqueue, 1, bytes(64001))

    def test_retry(self):
        sender = mp.ReliableSender()
        mid = sender.enqueue(4, b"notice", 0)
        initial = sender.poll_due(0)
        self.assertEqual(len(initial), 1)
        self.assertEqual(sender.poll_due(0.249), [])
        for n in range(1, 13):
            self.assertEqual(sender.poll_due(n * 0.25), initial)
        self.assertEqual(sender.poll_due(3.25), [])
        self.assertIn(mid, sender.failed_msg_ids)
        self.assertEqual(sender.pending_count, 0)

    def test_bounds(self):
        sender = mp.ReliableSender()
        for _ in range(256):
            sender.enqueue(1, b"x")
        self.assertRaises(mp.ProtocolError, sender.enqueue, 1, b"x")
        sender.poll_due(0, max_retries=-1)
        sender.enqueue(1, b"x")
        sender.poll_due(1, max_retries=-1)
        self.assertEqual(len(sender.failed_msg_ids), 256)
        receiver = mp.ReliableReassembler()
        for i in range(512):
            receiver.receive_chunk(1, replace(CHUNK, msg_id=i, chunk_count=1+i%2), 0)
        self.assertRaises(mp.ProtocolError, receiver.receive_chunk, 1, replace(CHUNK, msg_id=512), 0)
        self.assertIsNotNone(receiver.receive_chunk(1, replace(CHUNK, msg_id=1, chunk_count=2, chunk_index=1), 1)[1])


class SimulatorTests(unittest.TestCase):
    def setUp(self):
        with patch.object(mp.socket, "socket") as udp:
            udp.return_value.getsockname.return_value = ("127.0.0.1", 47640)
            udp.return_value.recvfrom.side_effect = BlockingIOError
            self.host = mp.SimHost(beacon=False)
            self.client = mp.SimClient("127.0.0.1")
        self.addr = self.client._host.addr
        self.client._started = 0

    def join(self, revision=WELCOME.room_revision):
        self.host._handle(self.addr, mp.PacketKind.HELLO, mp.HelloPacket(123, "A"), 1)
        welcome = replace(WELCOME, client_nonce=self.client._host.nonce, room_revision=revision)
        self.client._handle(self.addr, mp.PacketKind.WELCOME, welcome, 1)

    def test_initial_roster_revision(self):
        self.join()
        stale = replace(ROSTER, room_revision=WELCOME.room_revision - 1)
        self.client._handle(self.addr, mp.PacketKind.ROSTER, stale, 2)
        self.assertIsNone(self.client.last_roster)
        self.client._handle(self.addr, mp.PacketKind.ROSTER, ROSTER, 3)
        self.assertEqual(self.client.last_roster, ROSTER)

    def test_host_revision_wrap(self):
        self.host.room_revision = 0xFFFFFFFF
        self.join()
        self.assertEqual(self.host.room_revision, 0)
        self.host.room_revision = 0xFFFFFFFF
        self.host._handle(self.addr, mp.PacketKind.LEAVE, mp.LeavePacket(2), 2)
        self.assertEqual(self.host.room_revision, 0)

    def test_ordering(self):
        self.assertTrue(mp.newer_u32(0, 0xffffffff))
        self.assertFalse(mp.newer_u32(0xffffffff, 0))
        self.assertFalse(mp.newer_u32(0x80000000, 0))
        self.assertFalse(mp.newer_u32(29, 29))
        self.join(revision=0xFFFFFFFF)
        for endpoint, pid in ((self.host, 2), (self.client, 1)):
            for seq in (0xffffffff, 0, 0xffffffff, 29, 28):
                endpoint._handle(self.addr, mp.PacketKind.POSE, replace(POSE, peer_id=pid, seq=seq), 2)
                if seq == 0:
                    self.assertEqual(endpoint.received_poses[pid].seq, 0)
            self.assertEqual(endpoint.received_poses[pid].seq, 29)
        for rev in (0xffffffff, 0, 0xffffffff):
            self.client._handle(self.addr, mp.PacketKind.ROSTER, replace(ROSTER, room_revision=rev), 3)
        self.assertEqual(self.client.last_roster.room_revision, 0)

    def test_silence(self):
        self.join()
        for endpoint, pid in ((self.host, 2), (self.client, 1)):
            endpoint._handle(self.addr, mp.PacketKind.PING, mp.PingPacket(pid, 1, 3), 3)
            endpoint.poll(11)
        self.assertTrue(self.client.connected)
        self.assertEqual(self.host.peer_count, 1)
        self.host.poll(11.1)
        self.client.poll(11.1)
        self.assertFalse(self.client.connected)
        self.assertEqual(self.host.peer_count, 0)

    def test_join_timeout(self):
        self.client.poll(6)
        self.assertEqual(self.client._next_hello, math.inf)

    def test_host_orbit_and_cli(self):
        for option in ("--lat=91", "--lon=-181", "--speed=inf", "--altitude=nan",
                       "--georef-height=nan", "--rate=0", "--orbit-radius=-1", "--timeout=0"):
            with patch("sys.argv", ["sim", "--host", option]), patch("sys.stderr"), patch.object(mp, "SimHost") as host:
                self.assertRaises(SystemExit, mp.main)
                host.assert_not_called()
        args = ["sim", "--host", "--orbit", "--orbit-radius=7", "--speed=4",
                "--altitude=9", "--georef-height=2", "--rate=10"]
        with patch("sys.argv", args), patch.object(mp.socket, "socket", return_value=self.host.sock), \
                patch.object(mp.SimHost, "run_forever", autospec=True) as run, patch("sys.stdout"):
            mp.main()
            host = run.call_args.args[0]
        with patch.object(host, "_broadcast") as broadcast:
            host.poll(0)
            broadcast.assert_any_call(mp._orbit(1, 1, 0, 7, 9, 4, 2))
            self.assertEqual(host._next_pose, 0.1)

    def test_oversized_datagrams_and_history(self):
        errors = [OSError(errno.EMSGSIZE, "oversize"), OSError(10040, "oversize")]
        self.host.sock.recvfrom.side_effect = errors + [(mp.encode_packet(mp.HelloPacket(1, "A")), self.addr),
                                                        BlockingIOError]
        self.host.poll(1)
        self.assertEqual(self.host.peer_count, 1)
        for i in range(257):
            self.host._handle(self.addr, mp.PacketKind.RELIABLE_CHUNK, replace(CHUNK, msg_id=i), 1)
        self.assertEqual(len(self.host.received_reliable), 256)
        self.assertEqual(self.host.received_reliable[0][1], 1)
        with patch.object(mp.socket, "socket") as udp:
            rooms = [(mp.encode_packet(BEACON), (f"192.0.2.{i}", 47641)) for i in range(1, 130)]
            udp.return_value.__enter__.return_value.recvfrom.side_effect = errors + rooms + [mp.socket.timeout]
            self.assertEqual(len(mp.scan_lan()), 128)


class LoopbackTests(unittest.TestCase):
    def test_room(self):
        host = mp.SimHost("127.0.0.1", 0, max_players=3, beacon=False)
        self.addCleanup(host.close)
        endpoints = [host]

        def join(name):
            client = mp.SimClient("127.0.0.1", host.port, name)
            self.addCleanup(client.close)
            endpoints.append(client)
            return client

        def until(condition):
            deadline = time.monotonic() + 3
            while time.monotonic() < deadline:
                for endpoint in endpoints:
                    endpoint.poll()
                if condition():
                    return
                time.sleep(0.002)
            self.fail("Timed out waiting for room traffic")

        a, b = join("A"), join("B")
        until(lambda: all(c.connected and c.last_roster and len(c.last_roster.peers) == 3
                          for c in (a, b)))
        self.assertNotEqual(a.peer_id, b.peer_id)
        self.assertEqual(a.welcome.assigned_peer_id, a.peer_id)
        extra = join("C")
        until(lambda: extra.rejected_reason)
        self.assertFalse(extra.connected)
        a.last_rtt_ms = None
        a.send_ping()
        until(lambda: a.last_rtt_ms is not None)
        self.assertGreaterEqual(a.last_rtt_ms, 0)
        pose = replace(POSE, peer_id=a.peer_id)
        a.send_pose(pose)
        until(lambda: a.peer_id in b.received_poses)
        self.assertEqual(b.received_poses[a.peer_id], pose)
        self.assertNotIn(a.peer_id, a.received_poses)
        host.send_reliable_to_all(mp.CHANNEL_COURSE_SNAPSHOT_JSON, COURSE)
        until(lambda: a.received_reliable and b.received_reliable and
              all(p.sender.pending_count == 0 for p in host.peers.values()))
        for client in (a, b):
            self.assertEqual(client.received_reliable[-1][-1], COURSE)
        b.send_reliable(3, b"{}")
        until(lambda: host.received_reliable and b.sender.pending_count == 0)
        revision = host.room_revision
        endpoints.remove(a)
        a.close()
        until(lambda: host.peer_count == 1 and b.last_roster.room_revision > revision)
        self.assertNotIn(a.peer_id, host.peers)


class ViewerWiringTests(unittest.TestCase):
    def test_bridge(self):
        wire = (REPO / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertRegex(wire, r"PortHost\s*=\s*47630\b")
        self.assertRegex(wire, r"PortLiftoff\s*=\s*47631\b")

    def test_wave_one(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        names = ("MultiplayerProtocol", "MultiplayerTransport", "MultiplayerSession",
                 "MultiplayerRaceMode", "RemoteDroneVisual", "RemoteDroneManager", "MultiplayerHud")
        missing = [name for name in names if not (scripts / (name + ".cs")).exists()]
        if missing:
            self.skipTest("Waiting for Wave 1: " + ", ".join(missing))
        for name in names:
            self.assertTrue((scripts / (name + ".cs.meta")).is_file(), name)
        seen = {}
        for path in scripts.rglob("*.cs.meta"):
            guids = re.findall(r"^guid: ([a-fA-F0-9]{32})$", path.read_text(), re.M)
            self.assertEqual(len(guids), 1, path)
            guid = guids[0].lower()
            self.assertNotIn(guid, seen, path)
            seen[guid] = path
        for pattern in ("Multiplayer*.cs", "RemoteDrone*.cs"):
            for path in scripts.rglob(pattern):
                self.assertNotRegex(path.read_text(), "googleMapsKey|cesiumIonToken", path)
        transport = (scripts / "MultiplayerTransport.cs").read_text()
        self.assertIn("SIO_UDP_CONNRESET", transport)
        source = transport + (scripts / "MultiplayerProtocol.cs").read_text()
        for port, name in [(47630, "PortHost"), (47631, "PortLiftoff")]:
            self.assertRegex(source, rf"(?:==|!=)\s*(?:{port}|Wire\.{name})\b")

    def test_wave_two_boot(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        boot = (scripts / "ViewerBoot.cs").read_text()
        order = ("PlaceController", "HomeMenu", "MultiplayerSession", "RemoteDroneManager",
                 "MultiplayerHud", "SelfTest", "KeyPrompt")
        for component in order:
            self.assertIn(f"AddComponent<{component}>()", boot)
        positions = [boot.index(f"AddComponent<{component}>()") for component in order]
        self.assertEqual(positions, sorted(positions))
        self.assertRegex(boot, r'RunShutdownPhase\("place"[^\n]*\n\s*'
                               r'RunShutdownPhase\("multiplayer"[^\n]*'
                               r'MultiplayerSession\.Instance\.Shutdown\(\)[^\n]*\n\s*'
                               r'RunShutdownPhase\("link"')

    def test_wave_two_pause_and_settings(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        hooks = {
            "ViewerKey": (
                'public string mpCallsign = "Pilot";', 'public string mpLastHost = "";',
                'public int mpPort = 47640;', 'public bool mpShowNameplates = true;',
                'MpProtocol.TruncateUtf8((mpCallsign ?? "").Trim(), 24).Trim()',
                'mpCallsign = d.mpCallsign', 'mpLastHost = (mpLastHost ?? "").Trim()',
                '!MpProtocol.IsValidGamePort(mpPort)', 'mpPort = MpProtocol.DefaultHostPort',
            ),
            "ViewerSettings": ("KeyMultiplayer { get; set; } = KeyCode.M;",),
            "HomeMenu": (
                "internal static HomeMenu Instance { get; private set; }", "Instance = this;",
                "if (Instance == this) Instance = null;",
                'PauseTabs = { "Flight", "Environment", "Multiplayer" };',
                'PauseTabIds = { "pause.tab.flight", "pause.tab.environment", "pause.tab.multiplayer" };',
                "GUI.FocusControl(null);", "GUIUtility.keyboardControl = 0;", "Typing = false;",
                "Mathf.Max(220f, MultiplayerHud.Instance ? MultiplayerHud.Instance.PauseContentHeight : 220f)",
                "DrawPauseFlight(0f, 0f, contentWidth);", "DrawPauseEnvironment(0f, 0f, contentWidth);",
                "MultiplayerHud.Instance?.DrawPauseTab(contentWidth);",
                "internal void OpenMultiplayerTab()", "internal void ToggleMultiplayerTab()",
                "if (Open || KeyPrompt.Active)", "_pauseTab = 2;", "_pauseScroll = Vector2.zero;",
                "if (Paused && _pauseTab == 2)", "OpenMultiplayerTab();",
            ),
            "FlightCamera": (
                "MultiplayerHud.PointerInPanel(mousePos)",
            ),
        }
        for script, fragments in hooks.items():
            source = (scripts / f"{script}.cs").read_text()
            for fragment in fragments:
                with self.subTest(script=script, fragment=fragment):
                    self.assertIn(fragment, source)
        home = (scripts / "HomeMenu.cs").read_text()
        pause = home.split("static void SetPaused(bool pause)", 1)[1].split("\n        }", 1)[0]
        self.assertIn("MultiplayerSession.Instance.RaceMode.GridPaused", pause)
        self.assertIn('if (gridHold) link.SendSettings(("Paused", "1"));', pause)
        camera = (scripts / "FlightCamera.cs").read_text()
        self.assertRegex(camera, r"if \(!HomeMenu\.Open && !KeyPrompt\.Active && !HomeMenu\.Typing "
                                 r"&& !\(race && race\.IsBuilderActive\)\s*"
                                 r"&& Input\.GetKeyDown\(ViewerSettings\.KeyMultiplayer\)\)\s*"
                                 r"HomeMenu\.Instance\?\.ToggleMultiplayerTab\(\);")

    def test_wave_two_race(self):
        race = (REPO / "src/GoogleEarthViewer/Assets/Scripts/RaceController.cs").read_text()
        for fragment in (
            "event Action<int, int, float, float> LocalRaceProgressChanged",
            "LocalRaceProgressChanged?.Invoke(CurrentLap, NextGateIndex, LastLapSeconds, TotalRaceSeconds)",
            "LocalRaceProgressChanged?.Invoke(CurrentLap, NextGateIndex, lapCompleted ? LastLapSeconds : LapElapsed, TotalRaceSeconds)",
            "LocalRaceProgressChanged?.Invoke(CurrentLap, NextGateIndex, 0f, 0f)",
            "public RaceCourseData ExportActiveCourseSnapshot()",
            "public bool LoadTransientOrSavedCourse(RaceCourseData course, double sourceOriginHeight, bool saveToDisk)",
            "Math.Abs(sourceOriginHeight) > 100000.0",
            "Save a local copy before editing this remote course.",
            "sourceOriginHeight - localHeight",
            "public void PrepareMultiplayerGridStart(float lateralOffsetMeters)",
            "PositionDroneAtRaceStart(lateralOffsetMeters)",
            "PositionDroneAtRaceStart(float lateralOffsetMeters = 0f)",
            "gridGroundY + RaceStartGroundClearance",
        ):
            with self.subTest(fragment=fragment):
                self.assertIn(fragment, race)

        for method in ("void EnterBuilder", "void EditCurrentRace", "bool RenameRace", "bool SetRaceLapMode"):
            with self.subTest(method=method):
                body = race.split(f" {method}(", 1)[1].split("\n        }", 1)[0]
                guard = "_courseIsTransient" if method.startswith("void") else "_courseIsTransient && raceId == ActiveRaceId"
                self.assertIn(f"if ({guard})", body)
                self.assertIn("ShowTransientCourseNotice();", body)

    def test_wave_three(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        course_guard = "RaceMode.Phase == 2 || (RaceMode.Phase == 1 && CourseReady && RemoteCourseName == RaceMode.ActiveCourseName)"
        hooks = {
            "MultiplayerSession": (
                "distance <= 0.5", "followAttempts >= 2", "nextMove = now + 15",
                "byte id = nextPeerId", "nextPeerId = id >= 254", "course.gates.Count > 200",
                "Math.Abs(gate.position.z)", "gate.width >= 0.5f", "gate.height <= 200f",
                f"if ({course_guard}) return;", f"if (!saveToDisk && ({course_guard})) return false;",
                "state == null || (state.phase != 0 && ActiveMode != MultiplayerModeId.Race)",
                "Math.Abs(packet.originHeight) > 100000.0",
                "if (RaceMode.IsActive) return false;", "roster.Mode == MultiplayerModeId.FreeRoam && RaceMode.IsActive",
                "bool force = false", "!link.Linked || !link.Spawned || !link.PoseFresh(1.0)",
                "RaceController.Instance?.ClearTransientMultiplayerCourse();"),
            "MultiplayerRaceMode": (
                "activeRaceId++", "activeRaceId = state.raceId", "e.raceId != activeRaceId",
                "force: true", "if (Phase != 1) return;", "s.slotIndex < local.slotIndex",
                "denseIndex - (count - 1)", "if (standings.Count == 0)", "unpauseRetries = 2",
                "now + 0.25", "linked && !wasLinkedDuringGrid", "!Link.Instance.LinkRequested"),
            "RemoteDroneManager": ("peer.StateFlags & MpProtocol.Spectating", "peer.StateFlags & MpProtocol.Linked"),
            "MultiplayerHud": ("EventType.KeyDown", "KeyCode.Escape", "GUIUtility.keyboardControl = 0;",
                               "e.Use();", "race != null && race.IsActive", "GUI.enabled = false;"),
            "RaceController": ("public void ClearTransientMultiplayerCourse()", "_courseIsTransient = true;",
                               "_savedActiveRaceIdBeforeTransient = _racePlace?.activeRaceId",
                               '"mp_transient_" + Guid.NewGuid()', "FindRace(_savedActiveRaceIdBeforeTransient)"),
        }
        for script, fragments in hooks.items():
            source = (scripts / f"{script}.cs").read_text()
            for fragment in fragments:
                with self.subTest(script=script, fragment=fragment):
                    self.assertTrue(fragment in source, fragment)
        race = (scripts / "MultiplayerRaceMode.cs").read_text()
        session = (scripts / "MultiplayerSession.cs").read_text()
        self.assertIn("if (!IsConnected) { RaceMode.Tick(now); return; }", session)
        self.assertLess(race.index("if (participants.Count == 0)"), race.index("session.PublishCourse(course)"))
        self.assertEqual(race.count("public int raceId;"), 2)
        self.assertEqual(race.count("raceId = activeRaceId"), 2)
        self.assertNotIn("HomeMenu.SetPaused(false)", race)
        tick = race.split("void Tick(double now)", 1)[1]
        self.assertLess(tick.index("unpauseRetries > 0"), tick.index("if (Phase != 1 && Phase != 2)"))

    def test_wave_two_docs(self):
        index = (REPO / "docs/README.md").read_text()
        self.assertIn("[MULTIPLAYER.md](MULTIPLAYER.md)", index.split("## For developers", 1)[0])
        glossary = (REPO / "docs/GLOSSARY.md").read_text()
        self.assertIn("docs/MULTIPLAYER.md", glossary.split("## 9.", 1)[1].split("# Tier 2", 1)[0])
        viewer_terms = glossary.split("## 16.", 1)[1].split("## 17.", 1)[0]
        for term in (
            "Host / Client", "MultiplayerSession", "MpProtocol", "PMEL",
            "ySea", "LanBeacon", "MpLanBeaconPacket", "RemoteDroneVisual", "RemoteDroneManager",
            "MultiplayerHud", "MultiplayerRaceMode",
        ):
            self.assertIn(term, viewer_terms)


if __name__ == "__main__":
    unittest.main()
