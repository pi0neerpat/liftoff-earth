"""Offline Viewer foliage fixtures. No Unity, Pillow or NumPy required."""
import io
import json
import math
from pathlib import Path
import re
import struct
import unittest
import zlib

if __package__:
    from .build_greenery_pack import decode_pack
else:
    from build_greenery_pack import decode_pack

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "src/GoogleEarthViewer/Assets"
LIBRARY = ASSETS / "Resources/ArenaFoliage"
TEXTURES = LIBRARY / "Textures"
TREES = set("cypress_coast eucalyptus_coast broadleaf_coast broadleaf_street conifer_pine conifer_fir desert_quiver".split())
SPECIES = TREES | set("shrub_coast_a shrub_coast_b shrub_arid fern_coast grass_lawn grass_wild tropical_broadleaf".split())


def rgba_png(path):
    """Read the library's 8-bit, non-interlaced 1024-square RGBA PNGs."""
    file = io.BytesIO(path.read_bytes())
    if file.read(8) != b"\x89PNG\r\n\x1a\n":
        raise ValueError("bad PNG signature")
    data = bytearray()
    header = None
    while True:
        size, tag = struct.unpack(">I4s", file.read(8))
        chunk = file.read(size)
        if zlib.crc32(tag + chunk) != struct.unpack(">I", file.read(4))[0]:
            raise ValueError("bad PNG checksum")
        if tag == b"IHDR":
            header = struct.unpack(">2I5B", chunk)
        elif tag == b"IDAT":
            data.extend(chunk)
        elif tag == b"IEND":
            break
    if header != (1024, 1024, 8, 6, 0, 0, 0):
        raise ValueError(f"unexpected PNG format {header}")
    raw = zlib.decompress(data)
    if len(raw) != 4097 * 1024:
        raise ValueError("unexpected PNG length")
    pixels = bytearray()
    prev = bytearray(4100)
    for start in range(0, len(raw), 4097):
        kind = raw[start]
        row = bytearray(4) + raw[start+1:start+4097]
        if kind > 4:
            raise ValueError(f"invalid PNG filter {kind}")
        if kind:
            for i in range(4, 4100):
                a, b = row[i-4], prev[i]
                if kind == 1:
                    pred = a
                elif kind == 2:
                    pred = b
                elif kind == 3:
                    pred = (a + b) // 2
                else:
                    c = prev[i-4]
                    pa, pb, pc = abs(b-c), abs(a-c), abs(a+b-2*c)
                    pred = a if pa <= pb and pa <= pc else b if pb <= pc else c
                row[i] = (row[i] + pred) & 255
        pixels.extend(row[4:])
        prev = row
    return pixels


class FoliageTests(unittest.TestCase):
    def test_leaf_atlases(self):
        paths = sorted(TEXTURES.glob("*_leaf_atlas.png")) + sorted(TEXTURES.glob("*_leaf_rgba.png"))
        self.assertCountEqual([p.stem.rsplit("_leaf_", 1)[0] for p in paths], SPECIES)
        for path in paths:
            with self.subTest(path=path.name):
                pixels = rgba_png(path)
                alpha = pixels[3::4]
                count = red = green = blue = 0
                for i, (r, g, b, a) in enumerate(struct.iter_unpack("4B", pixels)):
                    if a >= 128:
                        count += 1
                        red += r
                        green += g
                        blue += b
                    elif r == g == b and r in (0, 255):
                        # Only undilated black/white texels need a neighbourhood lookup.
                        y, x = divmod(i, 1024)
                        for j in range(max(0, y-4), min(1024, y+5)):
                            row = j * 1024
                            if max(alpha[row+max(0, x-4):row+min(1024, x+5)]) >= 128:
                                self.fail(f"undilated border at {x},{y}")
                self.assertTrue(.40 <= count / len(alpha) <= .85, count)
                r, g, b = red/count, green/count, blue/count
                self.assertTrue(20 < r < g < 175 and 12 < b < g and g < 2.5*r, (r, g, b))

    def test_impostors(self):
        paths = sorted(TEXTURES.glob("*_impostor.png"))
        self.assertCountEqual([p.stem[:-len("_impostor")] for p in paths], SPECIES)
        for path in paths:
            with self.subTest(path=path.name):
                alpha = rgba_png(path)[3::4]
                for y in range(8):
                    for x in range(8):
                        rows = range((7-y)*128, (8-y)*128)
                        self.assertTrue(any(max(alpha[j*1024+x*128:j*1024+(x+1)*128]) >= 128
                                            for j in rows), (x, y))
                normal = path.with_name(path.stem + "_norm.jpg")
                self.assertTrue(normal.read_bytes().startswith(b"\xff\xd8"))
                meta = normal.with_suffix(".jpg.meta").read_text()
                for key in ("textureType", "sRGBTexture"):
                    self.assertRegex(meta, rf"(?m)^\s*{key}: 0\s*$")

    def test_manifest_and_licenses(self):
        manifest = json.loads((LIBRARY / "foliage_manifest.json").read_text())
        self.assertEqual(manifest["version"], 1)
        self.assertCountEqual([s["id"] for s in manifest["species"]], SPECIES)
        licenses = (ROOT / "docs/ASSET_LICENSES_FOLIAGE.md").read_text()
        self.assertIn("CC0 1.0", licenses)
        for spec in manifest["species"]:
            name = spec["id"]
            with self.subTest(name=name):
                self.assertEqual(spec["kind"] == "tree", name in TREES)
                if name in TREES:
                    self.assertTrue(5 <= spec["height_m"] <= 26)
                self.assertEqual(spec["mesh_file"], f"Meshes/{name}.bytes")
                self.assertEqual((LIBRARY / spec["mesh_file"]).stat().st_size, spec["mesh_bytes"])
                row = next(line for line in licenses.splitlines() if line.startswith(f"| `{name}` |"))
                for field in ("leaf_norm", "impostor_norm"):
                    path = f"Textures/{name}_{field}.jpg"
                    self.assertEqual(spec[field], path)
                    self.assertIn(path, row)
                    self.assertTrue((LIBRARY / path).read_bytes().startswith(b"\xff\xd8"))

    def test_meshes(self):
        paths = sorted((LIBRARY / "Meshes").glob("*.bytes"))
        self.assertCountEqual([p.stem for p in paths], SPECIES)
        for path in paths:
            with self.subTest(path=path.name):
                file = io.BytesIO(path.read_bytes())
                magic, version, flags, height, radius, root, count = struct.unpack("<4sIIfffI", file.read(28))
                tree = path.stem in TREES
                self.assertEqual((magic, version, flags, count), (b"AFLG", 1, 7 if tree else 6, 3))
                self.assertAlmostEqual(root, 0, delta=.05)
                if tree:
                    self.assertTrue(5 <= height <= 26)
                for lod in range(count):
                    groups, nv, compressed, size = struct.unpack("<4i", file.read(16))
                    stream = zlib.decompressobj(-15)
                    raw = stream.decompress(file.read(compressed))
                    self.assertTrue(stream.eof and not stream.unused_data)
                    self.assertEqual(len(raw), size)
                    self.assertGreater(nv, 0)
                    positions = list(struct.iter_unpack("<3f", raw[:12*nv]))
                    xyz = zip(*positions)
                    bounds = [(min(axis), max(axis)) for axis in xyz]
                    self.assertAlmostEqual(bounds[1][0], root, delta=.05)
                    extents = [hi-lo for lo, hi in bounds]
                    if lod == 0:
                        reference = extents
                        for actual, expected in zip(extents, (2*radius, height, 2*radius)):
                            self.assertGreater(expected, 0)
                            self.assertAlmostEqual(actual, expected, delta=.02*expected)
                    else:
                        for actual, expected in zip(extents, reference):
                            self.assertAlmostEqual(actual, expected, delta=.02*expected)
                    if lod < 2:
                        normals = struct.iter_unpack("<3f", raw[12*nv:24*nv])
                        for normal in normals:
                            self.assertAlmostEqual(math.hypot(*normal), 1, delta=.01)
                        if tree:
                            ao = raw[48*nv+3:52*nv:4]
                            self.assertLess(min(ao)/255, .65)
                            self.assertGreaterEqual(max(ao)/255, .90)
                    data = io.BytesIO(raw[52*nv:])
                    triangles = {}
                    slots = []
                    for _ in range(groups):
                        slot, wide, n = struct.unpack("<BBi", data.read(6))
                        slots.append(slot)
                        triangles[slot] = n // 3
                        self.assertIn(wide, (0, 1))
                        self.assertGreater(n, 0)
                        self.assertEqual(n % 3, 0)
                        indices = struct.unpack(f"<{n}{'I' if wide else 'H'}", data.read(n*(4 if wide else 2)))
                        self.assertLess(max(indices), nv)
                    self.assertCountEqual(slots, [2] if lod == 2 else [0, 1] if tree else [1])
                    if tree and lod < 2:
                        if lod == 0:
                            self.assertTrue(2400 <= sum(triangles.values()) <= 3650, triangles)
                        pairs, remainder = divmod(triangles[1], 8)
                        self.assertEqual(remainder, 0)
                        self.assertIn(pairs, range(52, 59) if lod else range(196, 201))
                        uv = list(struct.iter_unpack("<2f", raw[40*nv:48*nv]))
                        for i in range(nv - pairs*12, nv, 12):
                            tiles = {(int(u*2), int(v*2)) for u, v in (uv[i], uv[i+6])}
                            self.assertEqual(len(tiles), 2)
                            # The bend from each end chord to its middle row is the cup normal.
                            cups = []
                            for j in (i, i+6):
                                cup = [b - (a+c)/2 for a, b, c in zip(positions[j], positions[j+2], positions[j+4])]
                                self.assertGreater(math.hypot(*cup), 0)
                                cups.append(cup)
                            dot = sum(a*b for a, b in zip(*cups))
                            self.assertAlmostEqual(dot / (math.hypot(*cups[0])*math.hypot(*cups[1])), 0, delta=.0001)
                    self.assertEqual(data.read(), b"")
                self.assertEqual(file.read(), b"")

    def test_meta_files(self):
        guids = {}
        for path in ASSETS.rglob("*.meta"):
            match = re.search(r"^guid: ([0-9a-f]{32})$", path.read_text(), re.M)
            self.assertIsNotNone(match, path)
            guid = match.group(1)
            self.assertNotIn(guid, guids, f"{path} duplicates {guids.get(guid)}")
            guids[guid] = path
        for path in LIBRARY.rglob("*"):
            if path.is_file() and path.suffix != ".meta":
                self.assertTrue(path.with_name(path.name + ".meta").is_file(), path)

    def test_shader(self):
        shader = (ASSETS / "Shaders/ArenaFoliage.shader").read_text()
        wind = shader.split("float3 ApplyWind", 1)[1].split("return world;", 1)[0]
        self.assertRegex(wind, r"unity_ObjectToWorld\._m03(?:_m23|,\s*unity_ObjectToWorld\._m23)")
        self.assertNotIn("world.xz", wind)
        self.assertNotRegex(shader, r"1\.08\s*,\s*1\.24\s*,\s*0\.96")
        self.assertIn("_ArenaPostProcessActive < 0.5 ? ArenaTonemap(color) : color", shader)
        self.assertIn("fwidth(texSample.a)", shader)
        self.assertIn("half _AlphaToMask;", shader)
        self.assertIn("(_IsBark > 0.5 || _AlphaToMask < 0.5) ? 1.0h", shader)
        self.assertIn("clip(texSample.a - _Cutoff);", shader)
        self.assertIn("dot(barkDeltaN, barkFillDir)", shader)
        self.assertIn("0.55 * barkHorizContrast + 0.28 * barkViewContrast", shader)
        self.assertIn("pow(max(1e-5, 1.0 - saturate(dot(n, viewDir))), 3.0)", shader)
        self.assertIn("_ArenaHorizonColor.rgb * albedo * (0.38 * ao * barkLumaAo)", shader)
        self.assertIn("pow(max(", shader)
        self.assertNotRegex(shader, r"\bpow\((?!max\()")
        self.assertIn("HemiOctDecode(cell / 7.0)", shader)
        self.assertIn("1 - abs(tx) - abs(tz)", shader)
        self.assertIn("ClipCoverage(i.pos.xy, i.tint.a)", shader)
        self.assertIn("clip(coverage - dither)", shader)
        self.assertIn("clip(dither - (1.0 + coverage))", shader)

    def test_backfaces_and_shadows(self):
        shader = (ASSETS / "Shaders/ArenaFoliage.shader").read_text()
        self.assertNotRegex(shader, r"\bn\s*=\s*-\s*n\b")
        self.assertIn("if (facing < 0) map.xy = -map.xy;", shader)
        self.assertIn("tangent * map.x + bitangent * map.y + baseNormal * map.z", shader)
        shadow = shader.split("float4 fragShadow", 1)[1].split("SHADOW_CASTER_FRAGMENT(i)", 1)[0]
        self.assertIn("if (_IsBark <= 0.5) clip(tex2D(_MainTex, i.uv).a - _Cutoff);", shadow)
        self.assertNotIn("ClipCoverage", shadow)

    def test_no_card_twist(self):
        foliage = (ROOT / "tools/build_foliage_library.py").read_text().split("def _foliage(", 1)[1]
        self.assertNotRegex(foliage.split("def _model(", 1)[0], r"0?\.42\s*\*\s*u\b")

    def test_runtime(self):
        source = (ASSETS / "Scripts/FoliageLibrary.cs").read_text()
        for token in ("quality > 0 && distance < 68f", "!plant.Grass && quality >= 2 && distance < start01",
                      "GenerateParkGrass(", "lod == 0 && cast0", '"eucalyptus_coast"', "spec.impostor_norm",
                      "start01 = plant.Tree ? 95 : plant.Grass ? 26 : 52",
                      "end01 = plant.Tree ? 108 : plant.Grass ? 36 : 62",
                      "start12 = plant.Tree ? 158 : plant.Grass ? 54 : 90",
                      "end12 = plant.Tree ? 182 : plant.Grass ? 66 : 110",
                      'SetFloat("_AlphaToMask", (!bark && ArenaDebugConfig.MsaaLevel >= 4)',
                      'SetFloat("_BumpScale", bark ? 1.35f', "grid = 240", "maxTufts = 24000",
                      "byte[] arenaExtra = null", "arenaExtra.Length / 4",
                      "arenaExtra[pixel + 3] > 127 : mask[pixel + 2] > 127",
                      "if (!isPark || mask[pixel + 1] == 128) continue;",
                      "if (arena && (arenaMask[pixel] >= 128 || arenaMask[pixel + 1] < 134)) continue;",
                      "GrassCutoffM = 95f", "GrassSinkStartM = 68f",
                      "Mathf.InverseLerp(GrassSinkStartM, cutoff, distance)",
                      "sink * (plant.Height * 0.95f + 0.08f)"):
            self.assertIn(token, source)

    def test_fulton_park_grass(self):
        pack = decode_pack((ASSETS / "Resources/GreeneryPacks/sf_fulton_1km.bytes").read_bytes())
        mask, arena, res = pack["mask"], pack.get("arena_rgba"), pack["mask_res"]
        self.assertIsNotNone(arena, "Fulton must include the arena mask")
        extra = pack.get("arena_extra_rgba")
        self.assertIsNotNone(extra, "Fulton must include the extra park mask")

        def eligible(mask, arena, extra, p):
            park = extra[p+3] > 127 if extra is not None else mask[p+2] > 127
            return park and mask[p+1] != 128 and arena[p] < 128 and arena[p+1] >= 134

        soft = bytes((0, 255, 0, 0))
        backyard = bytes(4)
        lawn = bytes((0, 0, 255, 0))
        self.assertFalse(eligible(backyard, soft, None, 0))
        self.assertFalse(eligible(lawn, soft, backyard, 0))
        self.assertTrue(eligible(lawn, soft, None, 0))
        self.assertTrue(eligible(backyard, soft, bytes((0, 0, 0, 255)), 0))

        for layer in (None, extra):
            state = 1

            def random01():
                nonlocal state
                state = (state * 1664525 + 1013904223) & 0xffffffff
                return (state >> 8) / 16777216

            total = canopy = 0
            for i in range(240*240):
                cell = (i * 7919) % (240*240)
                x = int((cell % 240 + random01()) / 240 * (res-1) + .5)
                y = int((cell // 240 + random01()) / 240 * (res-1) + .5)
                p = 4 * (y*res+x)
                if not eligible(mask, arena, layer, p):
                    continue
                total += 1
                if mask[p] > 127 or arena[p] >= 32 or arena[p+3] >= 16:
                    canopy += 1
                for _ in range(3):  # Species, height and radius advance the same generator.
                    random01()
                if total == 24000:
                    break
            self.assertGreaterEqual(total, 5000)
            self.assertTrue(0 < canopy < total, (canopy, total))


if __name__ == "__main__":
    unittest.main()
