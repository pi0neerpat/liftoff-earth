"""Stand-in for either side of the Liftoff <-> Valheim drone link (docs/DRONE_CONTRACT.md), plus a model checker.

  python -I tools/fakepeer_drone.py valheim [--link] [--ground-gate] [--mesh-ground] [--ground-drop S] [--seconds N]
      pretends to be Valheim: prints Liftoff's status/model/poses; with --link it sends a pad at (0, 50, 0), flat
      ground tiles, a 2 m box 6 m north of the pad and the goggles heartbeat, then reports where the drone rests.
      --ground-gate   sets the Link ground-gate byte and sends Ground ready messages (CONTRACT section 3), as the
                      Google Earth viewer does; Liftoff must not spawn the drone before the first one.
      --mesh-ground   sends the ground and a wall as triangle-mesh objects (MeshBlob) instead of height tiles.
      --ground-drop S with --ground-gate: Ground reports missing for 2 s starting S seconds after the link.
      --force-launch S with --ground-gate: S seconds after the link, send the Settings key that releases the launch
                      hold. Without it the drone stays frozen 1.5 m above the pad until its motors spin up (throttle).
      --portal-teleport X,Y,Z,YAW with --link --ground-gate --mesh-ground --force-launch S: cross a blocker wall
                      after launch, then replay the entrance FloorY after the portal grace period.
      --no-unlink     leave without sending Unlink (a crashed host): Liftoff must unlink itself after 10 s of silence.
      --far-test pos|neg  with --mesh-ground: a far tile object (pivot 800 m away, like a big coarse tile) is listed for
                      6 s, then no longer listed, and Liftoff's object count is printed as it changes. 'pos' sends the
                      frame radius as before (the far object lingers 30 s); 'neg' sends a negative radius (CONTRACT
                      section 3 Objects: unlisted objects are removed wherever they are), so it must vanish at once.
  python -I tools/fakepeer_drone.py liftoff [--seconds N]
      pretends to be Liftoff: writes a synthetic drone model, sends status/model/poses (the drone circles 10 m above
      the pad once linked) and prints what Valheim sends.
  python -I tools/fakepeer_drone.py check-model <model dir> [out.png]
      parses model.bin independently of the C# reader and renders top/front/side views.
"""
import math
import os
import socket
import struct
import sys
import tempfile
import time

MAGIC, VERSION = 0x3154504C, 2
MESH_CHUNK = 50000 if sys.platform == "win32" else 8192 - 19 - 32
LINKED, SPAWNED, PORTAL_PHASE = 1, 4, 32
PORT_VALHEIM, PORT_LIFTOFF = 47630, 47631
STATUS, MODEL, POSE, NEEDMESH = 1, 2, 3, 4
LINK, UNLINK, GOGGLES, SETTINGS, TILE, OBJECTS, MESHBLOB, RESET, GROUND = 10, 11, 12, 13, 14, 15, 16, 17, 18
CATS = ["Other", "Tree", "Rock", "Wood", "Stone", "Metal", "Creature", "Vehicle"]


def now():
    return time.perf_counter()  # QueryPerformanceCounter on Windows, same clock as the games' Stopwatch


class W:
    def __init__(self, typ, seq):
        self.b = bytearray(struct.pack("<IHBId", MAGIC, VERSION, typ, seq, now()))

    def u8(self, v): self.b += struct.pack("<B", v); return self
    def u16(self, v): self.b += struct.pack("<H", v); return self
    def i32(self, v): self.b += struct.pack("<i", v); return self
    def u32(self, v): self.b += struct.pack("<I", v); return self
    def f32(self, *v): self.b += struct.pack("<%df" % len(v), *v); return self
    def f64(self, *v): self.b += struct.pack("<%dd" % len(v), *v); return self

    def s(self, text):
        data = text.encode("utf-8")
        n = len(data)
        while True:  # .NET 7-bit length prefix
            byte = n & 0x7F
            n >>= 7
            self.b.append(byte | (0x80 if n else 0))
            if not n:
                break
        self.b += data
        return self


class R:
    def __init__(self, data, pos=0):
        self.d, self.p = data, pos

    def take(self, fmt):
        v = struct.unpack_from("<" + fmt, self.d, self.p)
        self.p += struct.calcsize("<" + fmt)
        return v if len(v) > 1 else v[0]

    def s(self):
        n, shift = 0, 0
        while True:
            b = self.d[self.p]; self.p += 1
            n |= (b & 0x7F) << shift
            shift += 7
            if not b & 0x80:
                break
        t = self.d[self.p:self.p + n].decode("utf-8"); self.p += n
        return t

    def left(self):
        return len(self.d) - self.p


def open_packet(data):
    if len(data) < 19:
        return None
    magic, ver, typ, seq, t = struct.unpack_from("<IHBId", data, 0)
    if magic != MAGIC or ver != VERSION:
        return None
    return typ, t, R(data, 19)


def portal_settings(seq, target, delta):
    # The header is uint32, but Bridge parses the command sequence as int32.
    command = seq if seq < 2**31 else seq - 2**32
    value = f"{command}|" + "|".join(f"{x:.9g}" for x in (*target, *delta))
    return W(SETTINGS, seq).i32(1).s("PortalTeleport").s(value)


def endpoint(listen, peer):
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 8 << 20)
    s.bind(("127.0.0.1", listen))
    s.setblocking(False)
    return s, ("127.0.0.1", peer)


def recv_all(sock):
    out = []
    while True:
        try:
            out.append(sock.recvfrom(70000)[0])
        except (BlockingIOError, ConnectionResetError):
            return out


# ---------------------------------------------------------------- model file

def read_model(path):
    r = R(open(path, "rb").read())
    assert r.take("I") == 0x314D504C, "bad magic"
    m = {"name": r.s(), "nodes": [], "meshes": [], "mats": [], "rends": [], "props": []}
    for _ in range(r.take("i")):
        name = r.s(); parent = r.take("i"); pos = r.take("3f"); rot = r.take("4f"); scale = r.take("3f")
        active = r.take("?"); layer = r.take("B")
        m["nodes"].append(dict(name=name, parent=parent, pos=pos, rot=rot, scale=scale, active=active, layer=layer))
    for _ in range(r.take("i")):
        name = r.s(); vc = r.take("i")
        verts = [r.take("3f") for _ in range(vc)]
        if r.take("?"):
            r.p += 12 * vc
        if r.take("?"):
            r.p += 8 * vc
        subs = []
        for _ in range(r.take("i")):
            n = r.take("i")
            subs.append(list(struct.unpack_from("<%di" % n, r.d, r.p))); r.p += 4 * n
        m["meshes"].append(dict(name=name, verts=verts, subs=subs))
    for _ in range(r.take("i")):
        name = r.s(); color = r.take("4f"); tex = r.s(); r.take("4f"); blend = r.take("B"); r.take("4f")
        m["mats"].append(dict(name=name, color=color, tex=tex, blend=blend))
    for _ in range(r.take("i")):
        node, mesh = r.take("i"), r.take("i")
        mats = [r.take("i") for _ in range(r.take("i"))]
        enabled = r.take("?")
        m["rends"].append(dict(node=node, mesh=mesh, mats=mats, enabled=enabled))
    for _ in range(r.take("i")):
        m["props"].append(dict(node=r.take("i"), cw=r.take("?")))
    assert r.left() == 0, f"{r.left()} trailing bytes"
    return m


def write_model(path, m):
    b = bytearray(struct.pack("<I", 0x314D504C))
    w = W(0, 0); w.b = b
    w.s(m["name"]); w.i32(len(m["nodes"]))
    for n in m["nodes"]:
        w.s(n["name"]); w.i32(n["parent"]); w.f32(*n["pos"]); w.f32(*n["rot"]); w.f32(*n["scale"]); w.u8(1); w.u8(0)
    w.i32(len(m["meshes"]))
    for me in m["meshes"]:
        w.s(me["name"]); w.i32(len(me["verts"]))
        for v in me["verts"]:
            w.f32(*v)
        w.u8(0); w.u8(0); w.i32(len(me["subs"]))
        for s in me["subs"]:
            w.i32(len(s))
            for i in s:
                w.i32(i)
    w.i32(len(m["mats"]))
    for mt in m["mats"]:
        w.s(mt["name"]); w.f32(*mt["color"]); w.s(""); w.f32(1, 1, 0, 0); w.u8(0); w.f32(0, 0, 0, 1)
    w.i32(len(m["rends"]))
    for rd in m["rends"]:
        w.i32(rd["node"]); w.i32(rd["mesh"]); w.i32(1); w.i32(rd["mat"]); w.u8(1)
    w.i32(len(m["props"]))
    for p in m["props"]:
        w.i32(p["node"]); w.u8(1 if p["cw"] else 0)
    open(path, "wb").write(bytes(w.b))


def box_mesh(name, sx, sy, sz):
    v = [(x * sx / 2, y * sy / 2, z * sz / 2) for x in (-1, 1) for y in (-1, 1) for z in (-1, 1)]
    f = [0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3]
    return dict(name=name, verts=v, subs=[f])


def synthetic_model(folder):
    os.makedirs(folder, exist_ok=True)
    nodes = [dict(name="FakeDrone", parent=-1, pos=(0, 0, 0), rot=(0, 0, 0, 1), scale=(1, 1, 1))]
    rends = [dict(node=0, mesh=0, mat=0)]
    props = []
    for i, (x, z) in enumerate([(-0.1, 0.1), (0.1, 0.1), (-0.1, -0.1), (0.1, -0.1)]):
        nodes.append(dict(name=f"Prop{i}", parent=0, pos=(x, 0.03, z), rot=(0, 0, 0, 1), scale=(1, 1, 1)))
        rends.append(dict(node=i + 1, mesh=1, mat=1))
        props.append(dict(node=i + 1, cw=i in (0, 3)))
    m = dict(name="FakeDrone", nodes=nodes, meshes=[box_mesh("frame", 0.22, 0.04, 0.22), box_mesh("prop", 0.127, 0.005, 0.02)],
             mats=[dict(name="carbon", color=(0.1, 0.1, 0.1, 1)), dict(name="prop", color=(1, 0.4, 0, 1))], rends=rends, props=props)
    write_model(os.path.join(folder, "model.bin"), m)
    return m


# ---------------------------------------------------------------- model preview

def qmul(q, v):
    x, y, z, w = q
    vx, vy, vz = v
    tx, ty, tz = 2 * (y * vz - z * vy), 2 * (z * vx - x * vz), 2 * (x * vy - y * vx)
    return (vx + w * tx + (y * tz - z * ty), vy + w * ty + (z * tx - x * tz), vz + w * tz + (x * ty - y * tx))


def qq(a, b):
    ax, ay, az, aw = a; bx, by, bz, bw = b
    return (aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
            aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz)


def world_tris(m):
    world = []
    for i, n in enumerate(m["nodes"]):
        if n["parent"] < 0:
            world.append(((0, 0, 0), (0, 0, 0, 1), n["scale"], n["active"]))
            continue
        pp, pr, ps, pa = world[n["parent"]]
        p = qmul(pr, tuple(a * b for a, b in zip(n["pos"], ps)))
        world.append(((pp[0] + p[0], pp[1] + p[1], pp[2] + p[2]), qq(pr, n["rot"]), tuple(a * b for a, b in zip(ps, n["scale"])), pa and n["active"]))
    tris = []
    for rd in m["rends"]:
        p, q, s, active = world[rd["node"]]
        if not active or not rd["enabled"]:
            continue
        me = m["meshes"][rd["mesh"]]
        vs = [tuple(pv + qv for pv, qv in zip(p, qmul(q, (v[0] * s[0], v[1] * s[1], v[2] * s[2])))) for v in me["verts"]]
        for si, sub in enumerate(me["subs"]):
            mat = m["mats"][rd["mats"][si]] if si < len(rd["mats"]) and rd["mats"][si] >= 0 else None
            col = mat["color"] if mat else (1, 0, 1, 1)
            for k in range(0, len(sub) - 2, 3):
                tris.append((vs[sub[k]], vs[sub[k + 1]], vs[sub[k + 2]], col))
    return tris


def render(m, out):
    from PIL import Image, ImageDraw
    tris = world_tris(m)
    if not tris:
        print("no triangles to draw"); return
    pts = [v for t in tris for v in t[:3]]
    lo = [min(p[i] for p in pts) for i in range(3)]
    hi = [max(p[i] for p in pts) for i in range(3)]
    size = max(hi[i] - lo[i] for i in range(3)) or 1
    W_, H_ = 1200, 420
    img = Image.new("RGB", (W_, H_), (235, 235, 240))
    d = ImageDraw.Draw(img)
    views = [("top (x right, z up)", 0, 2, 1), ("front (x right, y up)", 0, 1, 2), ("side (z right, y up)", 2, 1, 0)]
    for vi, (title, a, b, depth) in enumerate(views):
        ox = vi * 400 + 20
        def P(v):
            return (ox + (v[a] - lo[a]) / size * 360, H_ - 30 - (v[b] - lo[b]) / size * 360)
        for t in sorted(tris, key=lambda t: sum(v[depth] for v in t[:3]) * (-1 if depth == 1 else 1)):
            n = [(t[1][i] - t[0][i]) for i in range(3)], [(t[2][i] - t[0][i]) for i in range(3)]
            cr = (n[0][1] * n[1][2] - n[0][2] * n[1][1], n[0][2] * n[1][0] - n[0][0] * n[1][2], n[0][0] * n[1][1] - n[0][1] * n[1][0])
            ln = math.sqrt(sum(c * c for c in cr)) or 1
            shade = 0.45 + 0.55 * abs(cr[depth]) / ln
            col = tuple(int(255 * min(1, c * shade + 0.08)) for c in t[3][:3])
            d.polygon([P(v) for v in t[:3]], fill=col)
        d.text((ox, 8), title, fill=(0, 0, 0))
    d.text((20, H_ - 18), f"{m['name']}: {len(m['nodes'])} nodes, {len(m['meshes'])} meshes, {len(tris)} tris, "
                          f"extent {hi[0]-lo[0]:.3f} x {hi[1]-lo[1]:.3f} x {hi[2]-lo[2]:.3f} m", fill=(0, 0, 0))
    img.save(out)
    print("preview ->", out)


# ---------------------------------------------------------------- fake Valheim

def grid_mesh(n, cell, y):
    """n x n quads centred on the origin at height y -> (vertices, triangle indices)."""
    verts = [((i - n / 2) * cell, y, (j - n / 2) * cell) for j in range(n + 1) for i in range(n + 1)]
    tris = []
    for j in range(n):
        for i in range(n):
            a = j * (n + 1) + i; b = a + 1; c = a + n + 1; d = c + 1
            tris += [a, c, b, b, c, d]
    return verts, tris


def wall_mesh(w, h, t):
    x, y, z = w / 2, h, t / 2
    verts = [(sx * x, sy * y, sz * z) for sx in (-1, 1) for sy in (0, 1) for sz in (-1, 1)]
    quads = [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]
    tris = []
    for a, b, c, d in quads:
        tris += [a, b, c, a, c, d]
    return verts, tris


def mesh_blob(verts, tris):
    return struct.pack("<i", len(verts)) + b"".join(struct.pack("<3f", *v) for v in verts) +         struct.pack("<i", len(tris)) + struct.pack("<%di" % len(tris), *tris)



def fake_valheim(link, seconds, gate=False, mesh=False, drop_at=None, far=None, force_launch=None, no_unlink=False, portal=None):
    sock, peer = endpoint(PORT_VALHEIM, PORT_LIFTOFF)
    seq = 0
    def send(w):
        sock.sendto(bytes(w.b), peer)
    pad = (0.0, 50.0, 0.0)
    t0 = now(); last_status = None; poses = 0; first_pose = None; model_seen = set()
    linked_at = None; next_beat = 0; next_tiles = 0; next_settings = 0; last_report = 0; last = None
    sent_link = False
    next_ground = 0; ground_sent = 0; last_pose_at = 0
    gv, gt = grid_mesh(224, 1.0, pad[1]); wv, wt = wall_mesh(10.0, 6.0, 1.0)
    blobs = {0xF100: mesh_blob(gv, gt), 0xF101: mesh_blob(wv, wt)}
    if portal:
        blobs[0xF102] = mesh_blob(*wall_mesh(60.0, 60.0, 2.0))
    mesh_sent = set(); last_objs = None; forced_at = None
    portal_phase = landed_at = entrance_floor = None
    while now() - t0 < seconds:
        for data in recv_all(sock):
            pk = open_packet(data)
            if not pk:
                continue
            typ, t, r = pk
            if typ == STATUS:
                state, text = r.take("B"), r.s()
                if far:
                    import re
                    m = re.search(r"objects (\d+)", text)
                    if m and m.group(1) != last_objs:
                        last_objs = m.group(1)
                        rel = (now() - linked_at) if linked_at else 0.0
                        print(f"[{now()-t0:6.1f}] (+{rel:4.1f}s after link) Liftoff reports objects {last_objs}")
                if text != last_status and not text.startswith("flying"):
                    print(f"[{now()-t0:6.1f}] status {state}: {text}")
                last_status = text
            elif typ == MODEL:
                h, folder, n = r.take("I"), r.s(), r.take("i")
                if h not in model_seen:
                    model_seen.add(h)
                    print(f"[{now()-t0:6.1f}] model {h:08X} ({n} nodes) at {folder}")
                    try:
                        m = read_model(os.path.join(folder, "model.bin"))
                        print(f"         parsed: {len(m['meshes'])} meshes, {len(m['mats'])} materials, {len(m['props'])} props")
                    except Exception as e:  # noqa: BLE001
                        print("         PARSE FAILED:", e)
            elif typ == POSE:
                if not math.isfinite(t) or (last and t <= last[0]):
                    continue
                poses += 1
                h, flags = r.take("I"), r.take("B")
                pos = r.take("3d"); rot = r.take("4f"); vel = r.take("3f"); r.take("3f")
                cam = r.take("3f"); camrot = r.take("4f"); fov, near = r.take("f"), r.take("f"); mask = r.take("i")
                rpm = [r.take("f") for _ in range(r.take("B"))]
                ndyn = r.take("H")
                last = (t, flags, pos, vel, cam, fov, rpm, ndyn)
                last_pose_at = now()
                first_pose = first_pose or last_pose_at
                if (portal_phase is not None and landed_at is None and flags & LINKED and flags & SPAWNED
                        and (flags & PORTAL_PHASE) != portal_phase):
                    landed_at = last_pose_at
                    tx, ty, tz, _ = portal
                    print(f"[{landed_at-t0:6.1f}] PORTAL_LANDED ({pos[0]:.2f},{pos[1]:.2f},{pos[2]:.2f}) "
                          f"target ({tx:.2f},{ty:.2f},{tz:.2f}) err {math.dist(pos, portal[:3]):.6f} m")
            elif typ == NEEDMESH:
                keys = [r.take("I") for _ in range(r.take("i"))]
                print(f"[{now()-t0:6.1f}] Liftoff needs {len(keys)} meshes")
                for k in keys:
                    data = blobs.get(k)
                    if not data:
                        continue
                    for off in range(0, len(data), MESH_CHUNK):
                        chunk = data[off:off + MESH_CHUNK]
                        w = W(MESHBLOB, seq := seq + 1).u32(k).i32(len(data)).i32(off)
                        w.b += chunk
                        send(w)
                    mesh_sent.add(k)
        if link and not sent_link and last_status is not None:
            sent_link = True; linked_at = now()
            seq += 1; send(W(SETTINGS, seq).i32(1).s("CrashDamage").s("1"))
            lw = W(LINK, seq := seq + 1).f64(*pad).f32(0.0)
            if gate:
                lw.u8(1)
            send(lw)
            print(f"[{now()-t0:6.1f}] link sent, pad {pad}")
        if sent_link and now() >= next_tiles:
            next_tiles = now() + 1.0
            if mesh:
                # Ground and a wall 15 m north as static triangle meshes (shape 4, category stone, not convex).
                list_far = far is not None and (now() - linked_at) < 6.0
                radius = -60.0 if far == "neg" else 60.0
                count = (3 if list_far else 2) + (1 if portal else 0)
                w = W(OBJECTS, seq := seq + 1).u32(int(now())).i32(0).i32(1).f64(*pad).f32(radius).i32(count)
                w.i32(7001).u8(4).u8(4).u8(0).f64(0.0, 0.0, 0.0).f32(0, 0, 0, 1).f32(1, 1, 1).f32(0, 0, 0).f32(0, 0, 0).u32(0xF100)
                w.i32(7002).u8(4).u8(4).u8(0).f64(0.0, pad[1], 15.0).f32(0, 0, 0, 1).f32(1, 1, 1).f32(0, 0, 0).f32(0, 0, 0).u32(0xF101)
                if portal:
                    tx, ty, tz, _ = portal
                    mx, my, mz = (pad[0] + tx) * 0.5, min(pad[1], ty) - 10.0, (pad[2] + tz) * 0.5
                    w.i32(7004).u8(4).u8(4).u8(0).f64(mx, my, mz).f32(0, 0, 0, 1).f32(1, 1, 1).f32(0, 0, 0).f32(0, 0, 0).u32(0xF102)
                if list_far:
                    # A big coarse tile: its pivot is 800 m away, far outside the frame's sphere.
                    w.i32(7003).u8(4).u8(4).u8(0).f64(0.0, pad[1], 800.0).f32(0, 0, 0, 1).f32(1, 1, 1).f32(0, 0, 0).f32(0, 0, 0).u32(0xF101)
                send(w)
            else:
                for tx in range(-2, 2):
                    for tz in range(-2, 2):
                        w = W(TILE, seq := seq + 1).i32(tx).i32(tz).f32(32.0).i32(33).u8(1).f32(30.0)
                        w.f32(*([pad[1]] * (33 * 33)))
                        send(w)
                w = W(OBJECTS, seq := seq + 1).u32(int(now())).i32(0).i32(1).f64(*pad).f32(60.0).i32(1)
                w.i32(12345).u8(1).u8(4).u8(0).f64(0.0, 51.0, 6.0).f32(0, 0, 0, 1).f32(1, 1, 1).f32(0, 0, 0).f32(2, 2, 2).u32(0)
                send(w)
        if sent_link and gate and now() >= next_ground:
            next_ground = now() + 0.2
            elapsed = now() - linked_at
            missing = drop_at is not None and drop_at <= elapsed < drop_at + 2.0
            # Ready only once the meshes have been shipped (or no meshes are in play).
            ready = (not mesh or mesh_sent == blobs.keys()) and elapsed > 1.0 and not missing
            send(W(GROUND, seq := seq + 1).u8(1 if ready else 0))
            spawned = last and last[1] & LINKED and last[1] & SPAWNED
            if force_launch is not None and forced_at is None and elapsed >= force_launch and spawned and ready:
                forced_at = now()
                send(W(SETTINGS, seq := seq + 1).i32(1).s("ForceLaunch").s(str(int(now() * 1000))))
                print(f"[{now()-t0:6.1f}] ForceLaunch sent: the launch hold must release now")
            if portal and spawned and forced_at is not None and portal_phase is None and now() - forced_at >= 0.5:
                portal_phase = last[1] & PORTAL_PHASE
                tx, ty, tz, yaw_deg = portal
                half = math.radians(yaw_deg) / 2
                entrance_floor = W(SETTINGS, seq := seq + 1).i32(1).s("FloorY").s(f"{pad[1]:.2f}")
                send(entrance_floor)
                send(portal_settings(seq := seq + 1, portal[:3], (0, math.sin(half), 0, math.cos(half))))
                print(f"[{now()-t0:6.1f}] PortalTeleport sent -> target ({tx:.2f},{ty:.2f},{tz:.2f}) yaw {yaw_deg:.1f}")
            if entrance_floor and landed_at is not None and now() - landed_at >= 0.5:
                send(entrance_floor)  # Keep the original sender time to simulate a delayed packet.
                entrance_floor = None
            if ready and not ground_sent:
                print(f"[{now()-t0:6.1f}] ground ready sent")
            if (ground_sent == 1) != ready and ground_sent:
                print(f"[{now()-t0:6.1f}] ground {'ready' if ready else 'MISSING'}")
            ground_sent = 1 if ready else (2 if ground_sent else 0)
        if sent_link and now() >= next_beat:
            next_beat = now() + 0.1
            send(W(GOGGLES, seq := seq + 1).u8(1))
        if last and last_pose_at - last_report > 1.0:
            last_report = last_pose_at
            t, flags, pos, vel, cam, fov, rpm, ndyn = last
            rate = poses / max(now() - (first_pose or now()), 1e-3)
            print(f"[{now()-t0:6.1f}] pose {rate:5.1f}/s flags {flags:03b} pos ({pos[0]:7.2f},{pos[1]:7.2f},{pos[2]:7.2f}) "
                  f"above pad {pos[1]-pad[1]:+.2f} m, |v| {math.sqrt(sum(v*v for v in vel)):.2f} m/s, cam {tuple(round(c, 3) for c in cam)} "
                  f"fov {fov:.0f}, rpm {[int(x) for x in rpm]}, dyn {ndyn}, age {(now()-t)*1000:.0f} ms")
        time.sleep(0.002)
    if sent_link and not no_unlink:
        sock.sendto(bytes(W(UNLINK, seq + 1).b), peer)
        print("unlink sent")
    elif sent_link:
        print("vanished without unlinking")


# ---------------------------------------------------------------- fake Liftoff

def fake_liftoff(seconds):
    sock, peer = endpoint(PORT_LIFTOFF, PORT_VALHEIM)
    folder = os.path.join(tempfile.gettempdir(), "LiftoffPassthru_fake_model")
    synthetic_model(folder)
    h = 0xFA4ED00E
    seq = 0; t0 = now(); linked = False; pad = (0, 0, 0); goggles = 0.0
    counts = {}; tiles = set(); objs = {}; next_status = 0; next_model = 0; next_pose = 0; last_print = 0
    while now() - t0 < seconds:
        for data in recv_all(sock):
            pk = open_packet(data)
            if not pk:
                continue
            typ, t, r = pk
            counts[typ] = counts.get(typ, 0) + 1
            if typ == LINK:
                pad = r.take("3d"); linked = True
                print(f"[{now()-t0:6.1f}] LINK pad {tuple(round(p, 2) for p in pad)} yaw {r.take('f'):.0f}")
            elif typ == UNLINK:
                linked = False; print(f"[{now()-t0:6.1f}] UNLINK")
            elif typ == GOGGLES:
                goggles = now() if r.take("B") else 0.0
            elif typ == TILE:
                tiles.add(r.take("2i"))
            elif typ == OBJECTS:
                r.take("I"); r.take("2i"); r.take("3d"); r.take("f")
                for _ in range(r.take("i")):
                    oid, shape, cat, flags = r.take("i"), r.take("B"), r.take("B"), r.take("B")
                    r.p += 24 + 16 + 12 + 12 + 12 + 4
                    objs[oid] = CATS[cat] if cat < len(CATS) else "?"
            elif typ == SETTINGS:
                n = r.take("i")
                kv = dict((r.s(), r.s()) for _ in range(n))
                if counts[typ] == 1:
                    print(f"[{now()-t0:6.1f}] settings: {kv}")
        if now() >= next_status:
            next_status = now() + 1
            sock.sendto(bytes(W(STATUS, seq := seq + 1).u8(2 if linked else 1).s("fake Liftoff, " + ("linked" if linked else "free flight")).b), peer)
        if now() >= next_model:
            next_model = now() + 1
            sock.sendto(bytes(W(MODEL, seq := seq + 1).u32(h).s(folder).i32(5).b), peer)
        if now() >= next_pose:
            next_pose = now() + 0.01
            a = (now() - t0) * 0.5
            p = (pad[0] + 10 * math.cos(a), pad[1] + 10, pad[2] + 10 * math.sin(a)) if linked else (0, 0, 0)
            yaw = -a
            rot = (0, math.sin(yaw / 2), 0, math.cos(yaw / 2))
            w = W(POSE, seq := seq + 1).u32(h).u8((1 | 4 | (2 if now() - goggles < 0.5 else 0)) if linked else 0)
            w.f64(*p).f32(*rot).f32(-5 * math.sin(a), 0, 5 * math.cos(a)).f32(0, -0.5, 0)
            w.f32(0, 0.03, 0.08).f32(-0.2588, 0, 0, 0.9659).f32(70.0, 0.02).i32(-1).u8(4).f32(9000, 9100, 9200, 9300).u16(0)
            sock.sendto(bytes(w.b), peer)
        if now() - last_print > 2:
            last_print = now()
            cats = {}
            for c in objs.values():
                cats[c] = cats.get(c, 0) + 1
            print(f"[{now()-t0:6.1f}] from Valheim: {dict((k, v) for k, v in counts.items())} tiles {len(tiles)} objects {len(objs)} {cats} "
                  f"goggles {'on' if now() - goggles < 0.5 else 'off'}")
        time.sleep(0.001)


def main():
    if len(sys.argv) < 2:
        print(__doc__); return
    mode = sys.argv[1]
    seconds = float(sys.argv[sys.argv.index("--seconds") + 1]) if "--seconds" in sys.argv else 60.0
    if mode == "valheim":
        drop = float(sys.argv[sys.argv.index("--ground-drop") + 1]) if "--ground-drop" in sys.argv else None
        far = sys.argv[sys.argv.index("--far-test") + 1] if "--far-test" in sys.argv else None
        force = float(sys.argv[sys.argv.index("--force-launch") + 1]) if "--force-launch" in sys.argv else None
        portal = tuple(float(v) for v in sys.argv[sys.argv.index("--portal-teleport") + 1].split(",")) if "--portal-teleport" in sys.argv else None
        fake_valheim("--link" in sys.argv, seconds, "--ground-gate" in sys.argv, "--mesh-ground" in sys.argv, drop, far, force, "--no-unlink" in sys.argv, portal)
    elif mode == "liftoff":
        fake_liftoff(seconds)
    elif mode == "check-model":
        m = read_model(os.path.join(sys.argv[2], "model.bin"))
        print(f"{m['name']}: {len(m['nodes'])} nodes, {len(m['meshes'])} meshes, {len(m['mats'])} materials, "
              f"{len(m['rends'])} renderers, {len(m['props'])} props")
        for mt in m["mats"]:
            print(f"  material {mt['name']}: colour {tuple(round(c, 2) for c in mt['color'])} tex '{mt['tex']}' blend {mt['blend']}")
        for p in m["props"]:
            print(f"  prop node {p['node']} {m['nodes'][p['node']]['name']} {'cw' if p['cw'] else 'ccw'}")
        render(m, sys.argv[3] if len(sys.argv) > 3 else os.path.join(sys.argv[2], "preview.png"))
    else:
        print(__doc__)


if __name__ == "__main__":
    main()
