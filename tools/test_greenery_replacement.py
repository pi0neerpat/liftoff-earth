"""Offline pack/reference math and source contracts. These do not execute Unity."""
from collections import Counter
import math
from pathlib import Path
import re
from statistics import median
import struct
import unittest
import zlib

if __package__:
    from . import build_greenery_pack as producer
else:
    import build_greenery_pack as producer


ASSETS = Path(__file__).resolve().parents[1] / "src/GoogleEarthViewer/Assets"
BLOB = (ASSETS / "Resources/GreeneryPacks/ggp_1km.bytes").read_bytes()
HEADER = struct.Struct("<4sIddfIIffIIIII")


def checked_pack(data):
    magic, version, lat, lon, size, m, d, low, high, na, nt, ns, raw, compressed = HEADER.unpack_from(data)
    if not (magic == b"GRPK" and version == 1 and abs(lat) <= 90 and abs(lon) <= 180 and
            0 < size < math.inf and (m, d) == (1024, 257) and -math.inf < low <= high < math.inf and
            0 < na <= 80 and nt + ns <= 100000 and raw <= 64 * 1024**2 and compressed == len(data) - 64):
        raise ValueError("invalid header")
    pack = producer.decode_pack(data)
    epsilon = (high - low) / 65535
    for section in ("anchors", "trees", "shrubs"):
        for point in pack[section]:
            u, v, h = point[:3]
            if not (0 <= u <= 1 and 0 <= v <= 1 and math.isfinite(h)):
                raise ValueError("invalid point")
            if section == "anchors":
                if not low - epsilon <= h <= high + epsilon:
                    raise ValueError("invalid anchor")
            elif not (h > 0 and 0 < point[3] < math.inf):
                raise ValueError("invalid crown")
    return pack


def sample(pack, u, v, channel=None):
    n = pack["dem_res" if channel is None else "mask_res"]
    x, y = u * (n - 1), v * (n - 1)
    i, j = min(int(x), n - 2), min(int(y), n - 2)
    def value(index):
        return pack["dem"][index] if channel is None else pack["mask"][4*index + channel] / 255
    return sum(value(b * n + a) * (1 - abs(x - a)) * (1 - abs(y - b))
               for a in (i, i + 1) for b in (j, j + 1))


def mask_rgb(pack, u, v):
    n = pack["mask_res"]
    i = 4 * (math.floor(v*(n-1) + .5)*n + math.floor(u*(n-1) + .5))
    return tuple(pack["mask"][i:i+3])


def fit(samples, previous=None):
    values = [delta for delta, up in samples if math.isfinite(delta) and up >= .85]
    if len(values) < 5:
        return previous
    center = median(values)
    mad = median(abs(x - center) for x in values)
    tolerance = min(2.5, max(.5, 3 * 1.4826 * mad))
    good = [x for x in values if abs(x - center) <= tolerance]
    return median(good) if len(good) >= 5 else previous


class ReferenceMath(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.pack = checked_pack(BLOB)

    def test_pack_contract(self):
        self.assertEqual((HEADER.size, len(BLOB)), (64, 423290))
        raw = zlib.decompress(BLOB[64:], -15)
        self.assertEqual(len(raw), 4475882)
        p = self.pack
        self.assertEqual([len(p[k]) for k in ("anchors", "trees", "shrubs")], [80, 4201, 3225])
        self.assertEqual([len(p["mask"]), 2 * len(p["dem"]), 12 * len(p["anchors"]),
                          20 * len(p["trees"]), 20 * len(p["shrubs"])],
                         [4194304, 132098, 960, 84020, 64500])
        self.assertEqual((p["compressed_size"], p["uncompressed_size"]), (423226, 4475882))
        self.assertEqual(Counter(p["mask"][1::4]), {0: 554581, 128: 421088, 255: 72907})
        self.assertEqual([sum(map(bool, p["mask"][i::4])) for i in (0, 2)], [525960, 232023])
        for kind in ("anchors", "trees", "shrubs"):
            self.assertFalse(any(mask_rgb(p, u, v)[1] == 128 for u, v, *_ in p[kind]), kind)

    def test_pack_rejection(self):
        def damaged(offset, fmt, value):
            data = bytearray(BLOB)
            struct.pack_into("<" + fmt, data, offset, value)
            return data

        for data in (damaged(0, "I", 0), damaged(4, "I", 2), damaged(24, "f", -1),
                     damaged(28, "I", 0), damaged(56, "I", 1), BLOB[:-1]):
            with self.assertRaises(ValueError):
                checked_pack(data)
        raw = zlib.decompress(BLOB[64:], -15)
        for offset, value in ((4326402, -1), (4327362 + 8, math.nan), (4411382 + 12, 0)):
            changed = bytearray(raw)
            struct.pack_into("<f", changed, offset, value)
            compressor = zlib.compressobj(wbits=-15)
            payload = compressor.compress(changed) + compressor.flush()
            with self.assertRaises(ValueError):
                checked_pack(BLOB[:60] + struct.pack("<I", len(payload)) + payload)

    def test_dem_grid_and_orientation(self):
        for u, v, expected in ((.620, .140, 82.417), (.304, .604, 87), (.350, .530, 88.079),
                               (113/256, 107/256, 130.485)):
            self.assertAlmostEqual(sample(self.pack, u, v), expected, delta=.02)

    def test_datum_fit(self):
        valid = [(h, .95) for h in (-32.15, -32.1, -32, -31.9, -31.8)]
        self.assertEqual(fit(valid + [(1000, .9), (-500, 1), (0, .84), (math.nan, 1)]), -32)
        self.assertEqual(fit(valid[:4] + [(10, .84)], previous=-30), -30)
        self.assertIsNone(fit(valid[:4]))

    def test_origin_shift_invariance(self):
        u, v, offset = .304, .604, -32
        ground = sample(self.pack, u, v) + offset
        for angle, shift in ((0, (0, 0, 0)), (.72, (6230170, -1982044, 123302))):
            c, s = math.cos(angle), math.sin(angle)
            for clearance in (.3, 2):
                x, y, z = (u - .5)*1024, ground + clearance, (v - .5)*1024
                world = (shift[0] + c*x - s*y, shift[1] + s*x + c*y, shift[2] + z)
                a, b, north = (p - q for p, q in zip(world, shift))
                east, h = c*a + s*b, -s*a + c*b
                self.assertAlmostEqual(east / 1024 + .5, u, delta=.001/1024)
                self.assertAlmostEqual(north / 1024 + .5, v, delta=.001/1024)
                self.assertAlmostEqual(h - ground, clearance, delta=.001)
                self.assertEqual(h > ground + 1.1, clearance > 1.1)

    def test_floor_topology(self):
        red = self.pack["mask"][::4]
        cells = {(x, z) for z in range(256) for x in range(256)
                 if any(any(red[j*1024 + max(0, x*4-8):j*1024 + min(1024, x*4+12)])
                        for j in range(max(0, z*4-8), min(1024, z*4+12)))}
        edges = sum((x + dx, z + dz) not in cells for x, z in cells
                    for dx, dz in ((-1, 0), (1, 0), (0, -1), (0, 1)))
        self.assertEqual((len(cells), edges, 2*(len(cells) + edges)), (53138, 5826, 117928))

    def test_grass_window_and_closeup(self):
        def window(eye):
            return range(max(0, math.floor((eye-75)/64)), min(16, math.floor((eye+75)/64)+1))

        for eye in (-74, 0, 63.99, 64, 64.01, 139, 512, 1024, 1098):
            self.assertLessEqual(len(window(eye)), 4)
            for i in range(16):
                if abs(eye - (64*i+32)) < 75+32:
                    self.assertIn(i, window(eye))

        # Reproduce the seeded scatter and 16:9 close-up frustum before occlusion.
        def random01():
            nonlocal state
            state = (state*1664525 + 1013904223) & 0xffffffff
            return (state >> 8) / 16777216

        yaw = math.atan2(106-133.12, -88+174.08)
        pitch = math.atan2(94-97, math.hypot(106-133.12, -88+174.08))
        distances = []
        for z in window(512-174.08):
            for x in window(512+133.12):
                state = ((z*16+x+1)*2654435761) & 0xffffffff
                for i in range(48*48):
                    u = (x*48 + i%48 + random01()) / (16*48)
                    v = (z*48 + i//48 + random01()) / (16*48)
                    random01()  # yaw
                    random01()  # scale
                    dx, dz = (u-.5)*1024-133.12, (v-.5)*1024+174.08
                    if math.hypot(dx, dz) > 55:
                        continue
                    dy = sample(self.pack, u, v) - 97
                    distance = math.hypot(dx, dy, dz)
                    forward = dx*math.sin(yaw) + dz*math.cos(yaw)
                    right = dx*math.cos(yaw) - dz*math.sin(yaw)
                    up = dy*math.cos(pitch) - forward*math.sin(pitch)
                    half_height = (forward*math.cos(pitch) + dy*math.sin(pitch))*math.tan(math.radians(34))
                    if 15 <= distance <= 55 and abs(up) <= half_height and abs(right) <= half_height*16/9:
                        if (sample(self.pack, u, v, 2) > .5 and sample(self.pack, u, v, 0) <= .5
                                and mask_rgb(self.pack, u, v)[1] != 128):
                            distances.append(distance)
        self.assertEqual(len(distances), 259)
        self.assertEqual((round(min(distances), 2), round(max(distances), 2)), (36.74, 54.99))

    def test_orbit_clearance(self):
        p = self.pack
        cx, cz = 168.96, -40.96
        self.assertEqual(mask_rgb(p, .630, .330), (0, 128, 0))
        self.assertAlmostEqual(97 - sample(p, .630, .330), 9.99956, places=5)
        eyes = [(cx + 50*math.cos(math.tau*i/90), cz + 50*math.sin(math.tau*i/90)) for i in range(90)]
        uv = [(x/1024 + .5, z/1024 + .5) for x, z in eyes]
        # Water proxy only. The regenerated mask permits overhang removal at 21 eyes.
        self.assertEqual(Counter(mask_rgb(p, u, v) for u, v in uv), {(0, 128, 0): 69, (255, 128, 0): 21})
        ground = [sample(p, u, v) for u, v in uv]
        self.assertAlmostEqual(min(ground), 86.99480, places=5)
        self.assertAlmostEqual(118 - max(ground), 30.27165, places=5)

        # Bound the entire circle by the highest corner of every intersected bilinear DEM cell.
        ceiling = -math.inf
        for x in range(math.floor((cx-50)/4), math.ceil((cx+50)/4)):
            for z in range(math.floor((cz-50)/4), math.ceil((cz+50)/4)):
                dx, dz = abs(4*x+2-cx), abs(4*z+2-cz)
                if math.hypot(max(dx-2, 0), max(dz-2, 0)) <= 50 <= math.hypot(dx+2, dz+2):
                    corners = [p["dem"][(j+128)*257+i+128] for i in (x, x+1) for j in (z, z+1)]
                    ceiling = max(ceiling, max(corners))
        self.assertAlmostEqual(118 - ceiling, 30.24665, places=5)

        for kind, close, horizontal, clearance in (("trees", 39.84964, .36308, 14.70517),
                                                    ("shrubs", 40.31984, -1.88780, 26.62235)):
            edges, heights, close_edges = [], [], []
            for u, v, h, radius, _ in p[kind]:
                x, z = (u - .5)*1024, (v - .5)*1024
                if kind == "trees":
                    radius = max(1.35*radius, .26*h)
                close_edges.append(math.hypot(x-133.12, z+174.08) - radius)
                edges.append(abs(math.hypot(x-cx, z-cz) - 50) - radius)
                heights.append(118 - sample(p, u, v) - h)
            self.assertAlmostEqual(min(close_edges), close, places=5)
            self.assertAlmostEqual(min(edges), horizontal, places=5)
            self.assertAlmostEqual(min(math.hypot(max(0, d), max(0, dy)) for d, dy in zip(edges, heights)),
                                   clearance, places=5)
            self.assertEqual(sum(d <= 0 for d in edges), 0 if kind == "trees" else 1)


class SourceContracts(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.runtime = (ASSETS / "Scripts/RegionGreenery.cs").read_text()
        cls.common = (ASSETS / "Shaders/GreeneryCommon.cginc").read_text()
        cls.meshes = (ASSETS / "Scripts/GreeneryMeshes.cs").read_text()

    def contains(self, source, *tokens):
        for token in tokens:
            self.assertIn(token, source)

    def test_texture_upload_contract(self):
        self.assertEqual((257**2 * 2, 257**2 * 4), (132098, 264196))
        self.contains(self.runtime, "TextureFormat.RGBA32", "format, false, true", "FilterMode.Bilinear",
                      "TextureWrapMode.Clamp", "TextureFormat.R16", "TextureFormat.RFloat",
                      "GraphicsFormat.R16_UNorm", "GraphicsFormat.R32_SFloat", "FormatUsage.Linear",
                      "FormatUsage.Sample", "LoadRawTextureData(heights)", "SetPixelData(normalized, 0)",
                      "/ 65535f", "_height.Apply(false, true)", "_mask.Apply(false, true)", "u * (res - 1)")
        self.contains(self.common, "(uv * (resolution - 1.0) + 0.5) / resolution",
                      "GridUV(uv, _GreeneryGrid.y)", "GridUV(uv, _GreeneryGrid.z)")
        for n in (257, 1024):
            for i in (0, 1, n // 2, n - 1):
                uv = i / (n - 1)
                self.assertAlmostEqual((uv * (n - 1) + .5) / n, (i + .5) / n)

    def test_ground_readiness(self):
        world = (ASSETS / "Scripts/WorldTiles.cs").read_text()
        self.contains(world, "FirstLocalGroundAt >= LoadStartedAt && LoadStartedAt >= 0f",
                      "if (isMain) GreeneryGeometryRevision++")
        self.assertGreaterEqual(world.count("if (tile.IsMain) GreeneryGeometryRevision++"), 2)
        self.contains(self.runtime, "world.IsGreeneryGroundCandidate", "mainOnly: true", "normal.y < .85f",
                      "count < 5", "3f * 1.4826f", "now - _stableSince < .75f", "now + .25f",
                      "world.GreeneryGeometryRevision", "math.inverse(m)", "geo.ecefToLocalMatrix",
                      "DefaultExecutionOrder(200)", "TourDatumLocked", "CompressionMode.Decompress",
                      "stream.ReadByte() == -1", "read > 0", "64 * 1024 * 1024")
        for token in ("DynamicLoadingFullRange", "ComputeLoadProgress", "InvalidateGround", "RecreateTileset"):
            self.assertNotIn(token, self.runtime)
        self.assertRegex(self.runtime, r"if \(Ready && revision != _stats.geometryRevision\)\s*\{\s*"
                                       r"_refit = true;\s*_stableSince = -1;\s*_nextSample = now \+ \.75f;")
        self.contains(self.runtime, "Ready && !_refit && _fitRevision == WorldTiles.Instance.GreeneryGeometryRevision",
                      "internal void LogTelemetryNow(string label)")
        for field in ("label", "mode", "treesTotal", "treesDrawn", "shrubsDrawn", "grassDrawn", "drawCalls",
                      "datumOffset", "anchors", "inliers", "median", "mad", "geometryRevision"):
            self.assertIn(field + "=", self.runtime.split("void LogTelemetryNow", 1)[1].split("\n        }", 1)[0])

    def test_mesh_scale_and_lods(self):
        self.contains(self.runtime, "IndexFormat.UInt32", "_pack.Dem[i] - (arena ? 0f : .45f)",
                      "vertices[a] + Vector3.down * (arena ? 3f : 1.2f)", "vertices[b] + Vector3.down * (arena ? 3f : 1.2f)",
                      "Mathf.Sqrt(p.x * p.x + p.z * p.z)", "radius / Radius, h / Height, radius / Radius",
                      "Mathf.Max(1.35f * r, 0.26f * h)", "near.Local(p, yaw, h, effectiveRadius)",
                      "far.Local(p, yaw, h, effectiveRadius)", "new Vector3(-effectiveRadius, root, -effectiveRadius)",
                      "new Vector3(effectiveRadius, h, effectiveRadius)", "260f * 260f", "130f * 130f",
                      "treeRange = arena ? 650f : 550f", "tree ? treeRange : 320f",
                      "tree ? (arena ? 520f : 450f) : 275f", "GrassRange = 75f", "d2, 65f, GrassRange",
                      "_pack.Mask[4 * (j * MaskRes + i)] != 0")
        self.assertNotIn("hasFloor", self.runtime)
        self.contains(self.meshes, "BuildTreeLod(int seed)", "BuildShrubLod(int seed)", "height / peak",
                      ".32f, .12f, 6)", "8.0f, 8.4f, 6.6f", "5.4f, 5.8f, 4.8f", "tier < 3", "card < 6",
                      "card * 30f + tier * 15f + tree.Range(-7f, 7f)", "card < 8", "Direction(card * 22.5f)",
                      'Finish("Distant tree", 14f)', 'Finish("Distant shrub", 1.25f)')

    def test_instancing_contract(self):
        self.contains(self.runtime, "BatchSize = 1023", "new Matrix4x4[BatchSize]", "new Vector4[BatchSize]",
                      "new MaterialPropertyBlock()", "Graphics.DrawMeshInstanced", "ShadowCastingMode.Off",
                      "LightProbeUsage.Off", "GeometryUtility.TestPlanesAABB", "new Cell[16]", "GrassSide = 48",
                      "new Plant[GrassSide * GrassSide]", "i % GrassSide", "i / GrassSide",
                      "_grass[slot] = _grass[slot - 1]", "_grass[0] = cell", "if (cell.Index != index) FillGrass",
                      "_pack.Mask[4 * (mz * MaskRes + mx) + 1] == 128",
                      "eyeX - GrassRange", "eyeX + GrassRange", "eyeZ - GrassRange", "eyeZ + GrassRange",
                      "dx * dx + dz * dz", "GrassRange * GrassRange", "new Vector4(1, 1, 1, coverage)",
                      'Resources.Load<Material>("GreeneryPlantInstanced")', "new Material(source)")
        self.assertNotRegex(self.runtime.split("private Cell GrassCell", 1)[1], r"new \w+\[|\.ToArray\(|\.Select\(")
        guid = "2d0bc96577eb481fb3df791a13796d26"
        material = ASSETS / "Resources/GreeneryPlantInstanced.mat"
        self.contains(material.read_text(), "m_EnableInstancingVariants: 1", "guid: " + guid)
        self.assertIn("guid: " + guid, (ASSETS / "Shaders/GreeneryPlant.shader.meta").read_text())
        self.assertIn("161310a0416745928b2f634792698843", material.with_suffix(".mat.meta").read_text())
        self.contains((ASSETS / "Shaders/GreeneryPlant.shader").read_text(), "multi_compile_instancing",
                      "UNITY_ACCESS_INSTANCED_PROP(GreeneryProps, _PlantTint)", "o.coverage = tint.w",
                      "GreeneryDither(p) >= i.coverage")

    def test_modes_and_shaders(self):
        self.contains(self.runtime, "Original = 0, Overlay = 1, Clip = 2, ClipExG = 3",
                      "Mode == GreeneryMode.Clip || Mode == GreeneryMode.ClipExG", "Graphics.DrawMesh(_floor")
        terrain = (ASSETS / "Shaders/CesiumMatteTerrain.shader").read_text()
        clip = terrain.index("GreeneryClip(i.worldPos, albedo.rgb, worldN)")
        for derivative in ("ddx(i.worldPos)", "ddy(i.worldPos)"):
            self.assertEqual(terrain.count(derivative), 1)
            self.assertLess(terrain.index(derivative), clip)
        self.assertLess(clip, terrain.index("half3 lighting"))
        shadow = terrain.split('Tags { "LightMode"="ShadowCaster" }', 1)[1]
        self.contains(shadow, "#pragma multi_compile_shadowcaster", "TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)",
                      "cross(ddx(wp), ddy(wp))", "distance(wp, _WorldSpaceCameraPos) < 550.0",
                      "tex2Dlod(_baseColorTexture, float4(i.uv, 0, 0))", "GreeneryClip(wp, albedo.rgb, worldN)",
                      "SHADOW_CASTER_FRAGMENT(i)")
        self.contains(terrain, "float3 N = worldN", "UNITY_SHADOW_ATTENUATION(i, i.worldPos)",
                      "half weight = ArenaFade(q.xz)", "dh >= -0.5 && dh <= 1.2",
                      "lerp(0.64h, 1.0h, smoothstep(0.0, 1.2, dh))")
        for shader in (terrain, (ASSETS / "Shaders/ArenaBuilding.shader").read_text()):
            self.assertRegex(shader, r'#include "ArenaLighting.cginc"\s+#ifndef ARENA_POST_PROCESS_ACTIVE_DECLARED'
                                     r'\s+#define ARENA_POST_PROCESS_ACTIVE_DECLARED\s+float _ArenaPostProcessActive;\s+#endif')
            self.assertEqual(shader.count("ArenaTonemap("), 1)
            self.assertRegex(shader, r"if \(_ArenaPostProcessActive < 0\.5\)\s+color(?:\.rgb)? = ArenaTonemap\(")
        self.contains(self.common, "any(uv < 0.0)", "any(uv > 1.0)", "mask.r <= 0.5", "maskPoint.r <= 0.5",
                      "floor(saturate(uv) * (maskRes - 1.0) + 0.5) + 0.5", "/ maskRes",
                      "abs(gByte - 128.0 / 255.0) < 0.002", "GreeneryIsExcluded(maskPoint.g) ? 1.6 : 1.1",
                      "0.6 * (1.0 - smoothstep(0.5, 0.95, mask.r))", "heightAboveGround = q.y - h",
                      "heightAboveGround <= threshold", "GreeneryExG(float3 c, float heightAboveGround)",
                      "_GreeneryMode > 2.5 && !GreeneryExG(albedo, heightAboveGround)", "smoothstep(450.0, 550.0, d)",
                      "LinearToGammaSpace", "exg >= 0.055", "luma < 0.22", "exg >= -0.012",
                      "fadedCanopy = heightAboveGround > 2.5", "luma <= 0.55", "c.r - c.g <= 0.07", "c.b - c.g <= 0.06",
                      "return green || shadow || fadedCanopy;")
        self.assertEqual([g for g in range(256) if abs(g/255 - 128/255) < .002], [128])
        patch = (ASSETS / "Shaders/GreeneryPatch.shader").read_text()
        self.contains(patch, "Geometry+1", "ZWrite On", "ZTest LEqual", "smoothstep(450.0, 550.0, d)",
                      "if (mask.r > 0.5) color *= 0.92", "if (GreeneryIsExcluded(GreeneryMaskPoint(uv).g)) color *= 0.65",
                      "GammaToLinearSpace", "lerp(0.65, 1.0, mask.a)", "WorkingColor(float3(34,39,27))",
                      "WorkingColor(float3(45,61,34))", "WorkingColor(float3(59,78,41))", "WorkingColor(float3(74,94,50))")
        self.assertNotIn("GreeneryExG(", patch)
        self.assertNotIn("GreeneryMaskPoint(uv).r", patch)

    def test_arena_render_contract(self):
        self.contains(self.runtime, "ArenaModular = 4, ArenaHybrid = 5", "0x324E5241",
                      "stream.ReadByte() == -1", "reader.BaseStream.Position == raw.Length",
                      "Shader.SetGlobalTexture(ArenaMaskTex, null)", "Graphics.DrawMesh(_arenaFloor",
                      "_pack.ArenaMask[pixel] >= 128", "_pack.ArenaMask[pixel + 1] < 141")
        terrain = (ASSETS / "Shaders/ArenaTerrain.shader").read_text()
        self.contains(terrain, "ArenaMaskPoint(uv).rb", "tex2D(_ArenaMaskTex", "GreeneryDither(p) >= ArenaFade(p)")
        self.contains(self.common, "_GreeneryMode < 3.5 && d >= 550.0", "smoothstep(0.0, 25.0, edgeDist)",
                      "void GreeneryClip(float3 worldPos, float3 albedo, float3 worldN)",
                      "void GreeneryClip(float3 worldPos, float3 albedo)",
                      "GreeneryClip(worldPos, albedo, float3(0.0, 1.0, 0.0))",
                      "if (shouldClip && GreeneryDither(q.xz) < arenaFade) clip(-1)")
        tour = (ASSETS / "Scripts/UiTourRunner.cs").read_text()
        self.contains(tour, "yield return CaptureFultonArena(home)", "fulton_street", "fulton_seam",
                      "fulton_overview", "_option3_modular", "_option4_hybrid", "new float[18]", "_report.arenaPerf.Add",
                      "ArenaPerf mode=", "fps={perf.fps")
        self.assertRegex(tour, r'yield return CaptureFultonViews\(region\);\s*if \(!_fultonOnly && !_arenaSweep\)\s*WriteReport\("report_fulton.json"\);')
        self.assertEqual(tour.count("WriteReport();"), 1)
        self.contains(tour, 'WriteReport(string filename = "report.json")', "Path.Combine(_outDir, filename)")

    def test_fulton_inspection_views(self):
        tour = (ASSETS / "Scripts/UiTourRunner.cs").read_text()
        self.contains(tour, "TourBudgetSeconds = 240.0", "env.TimeOfDayHours == 15.5f",
                      "env.Sky == EnvironmentController.SkyPreset.PartlyCloudy",
                      "eyeDem = region.SampleArenaDem(x, z)", "aimDem = region.SampleArenaDem(aimX, aimZ)")
        setup = tour.split("private IEnumerator CaptureRegion(", 1)[1].split("yield return CaptureFultonViews", 1)[0]
        self.contains(setup, "env.SetTimeOfDay(15.5f)", "env.SetSky(EnvironmentController.SkyPreset.PartlyCloudy)")
        self.assertLess(tour.index("yield return CaptureFultonArena(home)"), tour.index("yield return CaptureGoldenGateGreenery(home)"))
        views = tour.split("yield return SweepArena(region, pose);", 1)[1].split("private IEnumerator Tour(", 1)[0]
        self.contains(views, "ArenaDebugConfig.ResetDefaults()", "region.SetMode(GreeneryMode.ArenaHybrid)",
                      "WaitForMapFullyLoaded(Mathf.Min(28f, RemainingSeconds))", '"sf_multitile_west"',
                      "westTimeout = Mathf.Min(45f, RemainingSeconds)", "westDeadline = Time.realtimeSinceStartup + westTimeout",
                      "WaitForMapFullyLoaded(westTimeout)",
                      "if (WorldTiles.GroundAt(worldEye.x, worldEye.z", "mainOnly: true", "frame.inverse",
                      "region.SampleArenaDem(-750f, 88f)", "new Vector3(-750f, westEdgeDem + 18f, 88f)",
                      "new Vector3(-685f, westEdgeDem + 6f, 92f)", "!ArenaTileStreamer.Instance.ReadyForFocus",
                      "streamer.StreamingActive", "streamer.SampleArenaDem(sEye.x, sEye.z)",
                      "streamer.SampleArenaDem(sAim.x, sAim.z)", "eye.y = localEyeDem + 5f", "aim.y = localAimDem + 6f",
                      "dx = -0.70710678f", "dz = 0.70710678f",
                      "220f + dx * d, eyeY, -180f + dz * d", "220f, 9f, -180f, 54f",
                      "eye.y = localEyeGround + 5f", "aim.y = localEyeGround + 6f",
                      "if (WorldTiles.GroundAt(worldAim.x, worldAim.z", "Mathf.Abs(localAimGround - localEyeGround) <= 8f",
                      "aim.y = localAimGround + 6f", "eye.y = westEdgeDem + 5f", "aim.y = westEdgeDem + 6f",
                      "Mathf.Max(10f, Mathf.Min(18f, westDeadline - Time.realtimeSinceStartup))")
        for direction, x, z, aim_x, aim_z in (("n", -18, 340, -18, 300), ("e", 36, 185, -4, 185),
                                               ("s", -18, 132, -18, 168), ("w", -60, 185, -20, 185)):
            self.assertIn(f'"fulton_bldg_{direction}", FultonAimPose(region, {x}f, 8.5f, {z}f, '
                          f'{aim_x}f, 6f, {aim_z}f, 66f)', views)
        for distance, height in ((180, 12), (135, 10.5), (70, 8.5), (45, 7.5), (20, 6)):
            self.assertIn(f'("fulton_tree_d{distance}", {distance}f, {height}f)', views)

    def test_pause_layout(self):
        home = (ASSETS / "Scripts/HomeMenu.cs").read_text()
        self.contains(home, 'PauseTabs = { "Flight", "Environment" }', '? 54f : 378f',
                      '"Original", "Overlay", "Clip", "Clip+ExG"', "y + 307f", "width + 20f, 65f",
                      "greeneryY + 25f", "pause.env.greenery", "ScrollPauseEnvironmentToBottomForTour")
        self.contains((ASSETS / "Scripts/UiControls.cs").read_text(), "i < enabledCount", "GUI.enabled = enabled;")
        self.assertEqual((412 - 28 - 12 - 20) / 4, 88)
        self.assertLessEqual(307 + 65 - (378 - 364), 364)

    def test_tour_capture_contract(self):
        tour = (ASSETS / "Scripts/UiTourRunner.cs").read_text()
        self.assertNotIn("-ui-tour-greenery", tour)
        for name in ("before", "after_clip", "after_exg", "method_overlay", "in_app",
                     "closeup_before", "closeup_after", "closeup_exg"):
            self.assertIn('"ggp_' + name + '.png"', tour)
        self.contains(tour, "yield return CaptureGoldenGateGreenery(home)", "world.SetPreset(1)",
                      "frame < 90", "frame_{frame:0000}.jpg", "rgb.EncodeToJPG(92)", "rgb.ReadPixels",
                      "_tourDeadline = Time.realtimeSinceStartupAsDouble + TourBudgetSeconds", "region.TourDatumLocked = true",
                      "WaitForMapFullyLoaded", "VerifyMapStillSettled", "baseline.Matches(current)", "SameGeometry(other)",
                      "region.LogTelemetryNow(Path.GetFileNameWithoutExtension(filename))", 'region.LogTelemetryNow("orbit")',
                      "ScrollPauseEnvironmentToBottomForTour", "10b_overcast_clouds.png")
        park = tour.index("yield return CaptureGoldenGateGreenery(home)")
        launch = tour.index('Change("Fly now from preview"')
        self.assertLess(park, launch)
        self.assertLess(launch, tour.index("WaitForMapFullyLoaded(120f)"))
        self.contains(tour[park:launch], "restoreDetail();", "restoreEnvironment();", "HomeMenu.Open")
        greenery = tour.split("private readonly struct GreeneryPose", 1)[1].split("private IEnumerator Tour(", 1)[0]
        self.assertNotRegex(greenery, r"RegisterExtraCamera|UnregisterExtraCamera|AddComponent<Camera>")
        self.contains(greenery, "flight.TourCameraOverride = main =>", "_greeneryPose.Apply(main,")
        self.contains(greenery, "new Vector3(133.12f, 97f, -174.08f), new Vector3(106f, 94f, -88f), 68f",
                      "168.96f + 50f * Mathf.Cos(angle), _orbitElevation, -40.96f + 50f * Mathf.Sin(angle)",
                      "new Vector3(168.96f, _orbitAimElevation, -40.96f), 68f",
                      "_orbitElevation = 118f;", "_orbitAimElevation = 100f;")
        self.assertRegex(tour, r"finally\s*\{\s*Application.logMessageReceived -= CaptureException;\s*WriteReport\(\);")
        self.assertLess(tour.index("while (!region.FitCurrent);"), tour.index("region.TourDatumLocked = true"))
        capture = greenery.split("private IEnumerator CaptureGoldenGateGreenery(", 1)[1]
        wide, closeup, tail = capture.split("while (RetryGreeneryGroup(firstStep));")
        for group, pose, sig in ((wide, "Wide", "wideSig"), (closeup, "Close", "closeupSig")):
            self.contains(group, "firstStep = _report.steps.Count;", "_greeneryPose = " + pose,
                          "yield return WaitForMapFullyLoaded(RemainingSeconds);",
                          f"var {sig} = _lastSettledState.Value;", f"yield return CaptureGreeneryGroup(home, {sig},")
        self.assertNotIn("TourDatumLocked = false", closeup)
        self.assertIn("yield return CaptureGreeneryOrbit();", tail)
        self.assertEqual(len(re.findall(r"yield return Frames\(2\);\s+region\.LogTelemetryNow\(", tour)), 2)
        orbit = greenery.split("private IEnumerator CaptureGreeneryOrbit()", 1)[1].split("private IEnumerator CaptureGoldenGateGreenery(", 1)[0]
        self.assertRegex(orbit, r"for \(int i = 0; i < 4; i\+\+\)\s*\{\s*"
                                r"_greeneryPose = OrbitPose\(i \* Mathf.PI \* 0.5f\);\s*yield return WarmOrbitHeading\(\);")
        self.contains(orbit, "CheckSettlement(", "Mathf.Min(1.5f, Mathf.Max(1f, RemainingSeconds * 0.08f))",
                      "i < 90", "WorldTiles.GroundAt", "_orbitElevation += lift;", "_orbitAimElevation += lift;",
                      "GeometrySignature(",
                      "orbitSigChanges++", "orbit_sig_changes={orbitSigChanges}")
        self.assertNotRegex(orbit, r"File.Delete|_retryGreenery|GreeneryStillSettled|WaitForMapFullyLoaded")
        self.contains(tour, "_report.steps.RemoveRange(firstStep",
                      'Change("Restore Flight tab", "pause.tab.flight"', "places.CurrentLat == targetLat")

    def test_no_site_geometry_or_stripping_change(self):
        for source in (self.runtime, self.common, self.meshes, (ASSETS / "Shaders/GreeneryPatch.shader").read_text()):
            for token in ("Polygon", "Roman Bridge", "-163.84f", "-368.64f"):
                self.assertNotIn(token, source)
        self.assertIn("m_InstancingStripping: 0", (ASSETS.parent / "ProjectSettings/GraphicsSettings.asset").read_text())
        self.contains((ASSETS / "Editor/BuildViewer.cs").read_text(), "Liftoff/GreeneryPlant", "Liftoff/GreeneryPatch")
        mac_tests = Path(__file__).with_name("test_macos_port.py").read_text()
        shader_names = mac_tests.split("custom_shaders = (", 1)[1].split(")", 1)[0]
        self.contains(shader_names, '"GreeneryPlant"', '"GreeneryPatch"')
        for path in ("build_viewer.ps1", "package_liftoff_earth.ps1"):
            self.assertNotIn("Greenery", Path(__file__).with_name(path).read_text())


if __name__ == "__main__":
    unittest.main()
