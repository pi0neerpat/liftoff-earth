"""Offline GRPK binary and ENU fixtures."""
import io
import math
import re
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch
import zlib

if __package__:
    from . import build_greenery_pack as g
    from .test_greenery_pack import _square, _way
else:
    import build_greenery_pack as g
    from test_greenery_pack import _square, _way


def _deflate(raw):
    compressor = zlib.compressobj(9, zlib.DEFLATED, -15)
    return compressor.compress(raw) + compressor.flush()


class ArenaTests(unittest.TestCase):
    def test_v1_bytes_and_keys(self):
        pack = dict(center_lat=0, center_lon=1, size_m=8, mask_res=2, dem_res=2,
                    mask=bytes(range(16)), dem=[0, 1, 2, 3], anchors=[(.5, .5, 2)],
                    trees=[(.25, .5, 8, 2, 42)], shrubs=[(.75, .5, 2, 1, 3)])
        raw = pack["mask"] + struct.pack("<4H3f4fI4fI", 0, 21845, 43690, 65535,
                                         *pack["anchors"][0], *pack["trees"][0], *pack["shrubs"][0])
        body = _deflate(raw)
        header = struct.pack("<4sIddfIIffIIIII", b"GRPK", 1, 0, 1, 8, 2, 2, 0, 3, 1, 1, 1, 76, len(body))
        self.assertEqual(g.encode_pack(pack), header + body)
        self.assertEqual(g.decode_pack(header + body), dict(
            pack, dem_min_m=0, dem_max_m=3, compressed_size=len(body), uncompressed_size=76,
            stats=dict(trees=1, shrubs=1, anchors=1)))

    def arena_fixture(self, option):
        dem = [10]*17**2
        dem[8*17+8] = 16
        ways = [_way(_square(12, 16, 5), building="yes", height="12m"),
                _way([(-30, 0), (30, 0)], highway="primary")]
        chm = [0]*65**2
        for x, h in [(-15, 14), (18, 3)]:
            for y in range(12, 21):
                for dx in range(-4, 5):
                    chm[(32+y)*65+32+x+dx] = h
        if option == "--arena":
            def node(x, y, **tags):
                lat, lon = g.enu_to_wgs84(x, y, 0, 0)
                return dict(type="node", lat=lat, lon=lon, tags=tags)

            chm[32*65+32] = 8
            ways[1] = _way([(-40, 0), (40, 0)], highway="primary", lanes="3", surface="asphalt",
                           width="9", oneway="yes", **{"sidewalk:width": "2"})
            ways += [_way(_square(-15, 16, 9), leisure="park"),
                     _way(_square(12, 16, 3), **{"building:part": "yes", "height": "24"}),
                     node(-8, 0, highway="crossing"), node(8, 0, highway="traffic_signals"),
                     node(-15, 16, natural="tree", species="Pinus radiata", leaf_type="needleleaved")]
        with (tempfile.TemporaryDirectory() as directory,
              patch.object(g, "fetch_chm", return_value=chm),
              patch.object(g, "fetch_dem", return_value=dem),
              patch.object(g, "fetch_osm", return_value=ways), patch("sys.stdout", new_callable=io.StringIO)):
            out = Path(directory)/"arena.bytes"
            g.main([option, "--lat", "0", "--lon", "0", "--size-m", "64",
                    "--mask-res", "65", "--dem-res", "17", "--out", str(out), "--verify"])
            return out.read_bytes()

    def test_v2_cli_and_lengths(self):
        data = self.arena_fixture("--arena-v2")
        self.assertEqual(struct.unpack_from("<4sI", data), (b"GRPK", 2))
        decoded = g.decode_pack(data)
        self.assertLess(decoded["dem"][8*17+8], 16)
        for key in ("trees", "shrubs", "anchors"):
            self.assertTrue(decoded[key])
            for u, v, *_ in decoded[key]:
                self.assertNotEqual(decoded["mask"][4*(round(v*64)*65+round(u*64))+1], 128)
        raw = zlib.decompress(data[64:], -15)
        start = 4*65**2 + 2*17**2 + 12*len(decoded["anchors"]) + 20*(len(decoded["trees"])+len(decoded["shrubs"]))
        self.assertEqual(struct.unpack_from("<4sIIf", raw, start), (b"ARN2", 1, 1, 8))
        end = start + 16 + 4*65**2
        self.assertEqual(decoded["arena_rgba"], raw[start+16:end])
        height, base, seed, vertices = decoded["buildings"][0]
        self.assertEqual((height, base, len(vertices)), (12, 8.5, 4))
        self.assertEqual(raw[end:], struct.pack("<ffHH", 12, 8.5, seed, 4)
                         + b"".join(struct.pack("<ff", *p) for p in vertices))
        for bad in (raw[:-1], raw+b"x", raw[:start]+b"XXXX"+raw[start+4:], raw[:end]):
            payload = _deflate(bad)
            with self.assertRaises(ValueError):
                g.decode_pack(data[:56]+struct.pack("<II", len(bad), len(payload))+payload)

    def test_v3_cli_and_sections(self):
        data = self.arena_fixture("--arena")
        self.assertEqual(struct.unpack_from("<4sI", data), (b"GRPK", 3))
        pack = g.decode_pack(data)
        self.assertEqual(pack["dem"][8*17+8], 16)
        self.assertTrue(pack["anchors"])
        self.assertEqual(pack["arena_flags"], 14)

        def extra(x, y):
            start = 4*((32+y)*65+32+x)
            return tuple(pack["arena_extra_rgba"][start:start+4])

        self.assertEqual(extra(2, 0), (64, 0, 0, 0))
        self.assertEqual(extra(2, 1), (0, 0, 0, 0))
        self.assertEqual(extra(12, 16)[1:], (48, 255, 0))
        self.assertEqual(extra(8, 16)[1:], (24, 255, 0))
        self.assertEqual(extra(-15, 9)[3], 255)  # lawn
        self.assertEqual(extra(-15, 16)[3], 255)  # tall canopy in the park
        self.assertEqual(extra(18, 16)[3], 0)  # backyard tree
        self.assertEqual(pack["roads"], [(3, 3, 13, 1, 9, 2, [(-32, 0), (32, 0)])])
        self.assertEqual(pack["crosswalks"], [(-8, 0, 1, 0, 1, 0, 0), (8, 0, 1, 0, 2, 0, 0)])
        self.assertEqual(pack["species_table"], ["Pinus radiata"])
        self.assertEqual(pack["default_biome"], 1)
        self.assertIn((1, 2, 0), pack["tree_meta"])
        self.assertIn((1, 0, 65535), pack["shrub_meta"])
        self.assertEqual(len(pack["tree_meta"]), len(pack["trees"]))
        self.assertEqual(len(pack["shrub_meta"]), len(pack["shrubs"]))

        raw = zlib.decompress(data[64:], -15)
        arena = raw.index(b"ARN3")
        roads = raw.index(b"RDS3")
        bio = raw.index(b"BIO3")
        self.assertEqual(struct.unpack_from("<4sIIf", raw, arena), (b"ARN3", len(pack["buildings"]), 14, 8))
        self.assertEqual(raw[roads-4*65**2:roads], pack["arena_extra_rgba"])
        self.assertEqual(struct.unpack_from("<4sII", raw, roads), (b"RDS3", 1, 2))
        self.assertEqual(struct.unpack_from("<4sBBHII", raw, bio),
                         (b"BIO3", 1, 0, 1, len(pack["trees"]), len(pack["shrubs"])))
        def decode_payload(payload):
            body = _deflate(payload)
            return g.decode_pack(data[:56]+struct.pack("<II", len(payload), len(body))+body)

        extra_start = roads-4*65**2
        sections = [(2, "arena_extra_rgba", raw[extra_start:roads]),
                    (4, "roads", raw[roads:bio]), (8, "tree_meta", raw[bio:])]
        for flags in range(0, 16, 2):
            with self.subTest(flags=flags):
                prefix = raw[:arena+8] + struct.pack("<I", flags) + raw[arena+12:extra_start]
                subset = decode_payload(prefix + b"".join(body for bit, _, body in sections if flags & bit))
                for bit, key, _ in sections:
                    self.assertEqual(key in subset, bool(flags & bit))
                    if flags & bit:
                        self.assertEqual(subset[key], pack[key])

        for offset, replacement in [(arena, b"ARN2"), (arena+8, b"\xff"), (roads, b"XXXX"),
                                    (roads+4, b"\xff"*4), (roads+16, b"\x01\x00"),
                                    (roads+18, struct.pack("<f", math.nan)), (roads+42+8, bytes(8)),
                                    (bio, b"XXXX"), (bio+5, b"\x01"), (bio+8, bytes(4)),
                                    (bio+16, b"\x79"), (bio+18, b"\xff"), (len(raw)-2, b"\xfe\xff"),
                                    (len(raw), b"x"), (len(raw)-1, b"")]:
            with self.subTest(offset=offset):
                bad = raw[:offset] + replacement + raw[offset+max(1, len(replacement)):]
                with self.assertRaises(ValueError):
                    decode_payload(bad)

    def test_junction_arms(self):
        def junctions(*paths):
            extra = {}
            ways = [_way(path, highway="residential") for path in paths]
            g.rasterize_arena([0]*33**2, ways, 0, 0, 64, 33, extra)
            return extra["crosswalks"]

        straight = [(-20, 0), (0, 0), (20, 0)]
        branch = [(0, 0), (0, 20)]
        tee = junctions(straight, branch)
        self.assertEqual([c[4:6] for c in tee], [(0, 3)])
        self.assertEqual(tee, junctions(branch, straight))
        crossing = junctions(straight, [(0, -20), *branch])
        self.assertEqual([c[4:6] for c in crossing], [(0, 4)])
        self.assertEqual(junctions(straight[:2], branch), [])
        self.assertEqual(junctions(straight[:2], [(0, 0), *branch]), [])
        gapped = _way(straight + branch, highway="residential")
        gapped["geometry"].insert(3, None)
        extra = {}
        g.rasterize_arena([0]*33**2, [gapped], 0, 0, 64, 33, extra)
        self.assertEqual(extra["crosswalks"], [])
        self.assertEqual(junctions(straight, [(0, 0), (0, 0)]), [])
        loop = [(0, 0), (10, -10), (-10, -10), (0, 0)]
        self.assertEqual([c[4:6] for c in junctions(loop, branch)], [(0, 3)])
        repeated = [(-.5, 0), (.5, 0), (20, 0)]
        center, = junctions(repeated, branch)
        self.assertAlmostEqual(center[0], -.25)
        self.assertEqual(center[4:6], (0, 3))
        self.assertEqual(junctions([(-20, 0), (-.5, .2), (0, 0), (.5, .3), (10, 10)]), [])

    def test_arena_anchor_selection(self):
        n, d = 16, 7
        rgba = bytearray([64, 255, 0, 0]*n**2)
        chm = [.2]*n**2
        soft = bytearray(n**2)
        excluded = bytearray(n**2)
        for x, y, surface, park, distance in [(1, 1, 216, False, 255), (3, 1, 64, True, 255),
                                             (5, 1, 64, False, 255), (1, 3, 216, False, 150),
                                             (3, 3, 216, False, 255)]:
            for row in (int(y*2.5), math.ceil(y*2.5)):
                for col in (int(x*2.5), math.ceil(x*2.5)):
                    i = row*n+col
                    rgba[4*i:4*i+2] = bytes((surface, distance))
                    soft[i] = park
                    excluded[i] = surface == 216
        chm[8*n+7] = .21
        anchors = g.select_datum_anchors(chm, [10]*d**2, excluded, 60, n, d, rgba, soft)
        self.assertCountEqual(anchors, [(1/6, 1/6, 10), (.5, 1/6, 10)])

    def test_viewer_v3_contract(self):
        assets = Path(__file__).resolve().parents[1]/"src/GoogleEarthViewer/Assets"
        runtime = (assets/"Scripts/RegionGreenery.cs").read_text()
        common = (assets/"Shaders/GreeneryCommon.cginc").read_text()
        for token in ("0x334E5241", "0x33534452", "0x334F4942", "ArenaExtraTexture", "ArenaMaskTexture",
                      "SampleArenaMask", "SampleArenaExtra", "ArenaDebugConfig.OnChanged +=",
                      "ArenaDebugConfig.OnChanged -=", "250f, mainOnly: true", "world.TilesCreatedLastSecond > 0",
                      "world.LoadProgress < 85f", "delta < -36.5f", "delta > -28.5f",
                      "Percentile(_deltas, n, 0.25f)", "Percentile(_work, count, 0.25f)",
                      "Shader.SetGlobalVector(ArenaExtraParams, Vector4.zero)"):
            self.assertIn(token, runtime)
        for token in ("sampler2D _ArenaExtraTex", "float4 _ArenaExtraParams",
                      "if (arenaFade <= 0.0) return;",
                      "float surface = ArenaMaskPoint(uv).r * 255.0;",
                      "float d_bldg = ArenaDistance(tex2D(_ArenaMaskTex, GridUV(uv, _GreeneryGrid.y)).g);",
                      "float4 arenaExtra = tex2D(_ArenaExtraTex, GridUV(uv, _GreeneryGrid.y));",
                      "float maskB = tex2D(_GreeneryMaskTex, GridUV(uv, _GreeneryGrid.y)).b;",
                      "bool hasExtra = _ArenaExtraParams.x > 0.5;",
                      "bool isPark = hasExtra ? (arenaExtra.a > 0.5) : (maskB > 0.5);",
                      "bool isWater = (surface >= 236.0);",
                      "bool isPath = (surface >= 112.0 && surface < 152.0) && (!hasExtra || isPark);",
                      "bool isRoad = (surface >= 196.0 && surface < 236.0) && (d_bldg > 2.5);",
                      "bool shouldClip = (d_bldg > 2.5) && (isPark || isWater || isPath || isRoad);",
                      "if (shouldClip && GreeneryDither(q.xz) < arenaFade) clip(-1);"):
            self.assertIn(token, common)
        runtime = " ".join(runtime.split())
        for token in ("bool IsHybridPlantAllowed(float u, float v)", "void PopulateFoliage(bool hybridOnly)",
                      "bool isPark = _pack.ArenaExtraMask != null ? _pack.ArenaExtraMask[pixel + 3] >= 128 "
                      ": _pack.Mask[pixel + 2] >= 128;", "if (!isPark) return false;",
                      "(_pack.ArenaMask[pixel + 1] * (2f / 255f) - 1f) * ArenaSdfRangeM",
                      "if (dBldg <= 2.5f) return false;", "_foliageHybridFiltered = hybridOnly;",
                      "_foliageHybridFiltered != hybrid) PopulateFoliage(hybrid);",
                      "if (hybrid || _grassMode == GreeneryMode.ArenaHybrid)", "_grass[i].Index = -1;",
                      "if (hybridOnly && !IsHybridPlantAllowed(r.U, r.V)) continue;",
                      "if (hybrid && !IsHybridPlantAllowed(plant.U, plant.V)) continue;",
                      "Array.FindAll(grass, g => IsHybridPlantAllowed(",
                      "if (Mode == GreeneryMode.ArenaHybrid && !IsHybridPlantAllowed(u, v)) return false;"):
            self.assertIn(token, runtime)
        for obsolete in ("GreeneryHaloFoliage", "bark", "allowDark", "overhangAboveRoof", "expectedRoofH",
                         "GreeneryStrictGreen", "chmDilated", "isVerticalWall", "flatShelf"):
            self.assertNotIn(obsolete, common)

    def test_modular_grade_relief_and_materials(self):
        assets = Path(__file__).resolve().parents[1]/"src/GoogleEarthViewer/Assets"
        buildings = (assets/"Scripts/ArenaBuildings.cs").read_text()
        for token in ("ArenaBuildings(RegionGreenery owner, ArenaBuilding[] buildings,",
                      "Func<float, float, float> sampleDem = null", "sampleDem = owner.SampleArenaDem",
                      "sampleDem?.Invoke(p.x, p.y)", "building.BaseDemM + 1.5f",
                      "Sample(v[i])", "Sample((v[i] + v[j]) * 0.5f)", "grade = maxDem + 0.06f",
                      "foundationBottom = Mathf.Min(building.BaseDemM, minDem - 2.0f)",
                      "grade + Mathf.Max(3.6f, building.HeightM)", "roof = top - 0.50f",
                      "foundationBottom, grade, 4, 118, 196", "building.StyleSeed % 8",
                      "roof ? 128 : 1024", "cell >= 8", "TextureFormat.RGBA32",
                      "top - 0.52f", "top + 0.08f", "grade + 3.25f", "length >= 4.6f",
                      "grade + 3.35f", "roof - 0.40f", "0.42f", "0.12f", "0.36f",
                      "else if (length >= 4.0f)", "Wall(a, b, grade, plinthTop, 4,",
                      "Wall(a, b, plinthTop, roof, mode, 255, 255, left, bays, 1f, stories + 1f)",
                      "Belt(a, b, outward, belt)", "Projection(l, r, depth", "underside: true",
                      "half += Vector2.one * 0.8f", "Mathf.Abs(Cross(edge, a))", "inside = !inside",
                      "if (!FitsRoof(v, p, half)) continue", "penthouse ? 3 : skylight ? 2 : 5",
                      "skylight ? 0.35f : 0.85f", "glass: skylight", "IndexFormat.UInt32"):
            self.assertIn(token, buildings)
        for palette in ("Paint", "Trim"):
            colors = buildings.split("Color32[] " + palette + " =", 1)[1].split("};", 1)[0]
            rgb = re.findall(r"new Color32\((\d+),(\d+),(\d+),0\)", colors)
            self.assertEqual(len(set(rgb)), 8)
            for color in rgb:
                values = list(map(int, color))
                self.assertLessEqual(max(values) - min(values), 80)
        shader = (assets/"Shaders/ArenaBuilding.shader").read_text()
        for token in ("uv.y < 1.0 ? 8.0 : 0.0", "65536.0", "exp2(ceil(lod)) / 512.0",
                      "i.uv.w < 3.5", "i.uv.w < 4.5", "uv.x > 0.5", "paint.a > 0.5",
                      "lerp(0.84h, 0.14h, paint.a)", "ArenaEvalSkyIbl", "dot(n, halfDir)"):
            self.assertIn(token, shader)

    def test_fulton_street_rendering(self):
        assets = Path(__file__).resolve().parents[1]/"src/GoogleEarthViewer/Assets"
        runtime = (assets/"Scripts/RegionGreenery.cs").read_text()
        self.assertRegex(runtime, r"now - world.FirstLocalGroundAt < 8f\) &&\s*\(world.TilesCreatedLastSecond > 0")
        roads = (assets/"Scripts/ArenaRoads.cs").read_text()
        self.assertIn("road.HighwayClass <= 9", roads)
        self.assertIn("road.WidthM < 5.5f", roads)
        self.assertIn("Mathf.Repeat(3f - (arc + length * start), 6f)", roads)
        self.assertIn("dist += 6f", roads)
        self.assertIn("lanes < 2 ? 0", (assets/"Shaders/ArenaRoad.shader").read_text())
        self.assertNotIn(" + offset", (assets/"Shaders/ArenaTerrain.shader").read_text())
        self.assertIn("fwidth(texSample.a)", (assets/"Shaders/ArenaFoliage.shader").read_text())

    def test_arena_prop_instancing_and_terrain_sampling(self):
        assets = Path(__file__).resolve().parents[1]/"src/GoogleEarthViewer/Assets"
        mat = (assets/"Resources/ArenaPropInstanced.mat").read_text()
        guid = (assets/"Shaders/ArenaRoad.shader.meta").read_text().split("guid: ")[1].splitlines()[0]
        self.assertIn("guid: " + guid, mat)
        self.assertIn("m_EnableInstancingVariants: 1", mat)
        self.assertIn("_SurfaceKind: 4", mat)
        props = (assets/"Scripts/ArenaProps.cs").read_text()
        self.assertIn('Resources.Load<Material>("ArenaPropInstanced")', props)
        for token in ("Vector3.Dot(delta, camFwd) < -10f", "0 => 320f", "1 => 150f", "2 => 160f",
                      "_ => 280f", "shadows && (kind == 0 || kind >= 3)", "d <= 65f * 65f"):
            self.assertIn(token, props)
        terrain = (assets/"Shaders/ArenaTerrain.shader").read_text()
        for edge in (32, 96, 152, 196, 236):
            self.assertIn(f"step({edge}.0, codes)", terrain)
        self.assertIn("total = max(total, 1e-4);", terrain)
        self.assertNotIn("UNITY_SAMPLE_TEX2D_SAMPLER", terrain)
        self.assertEqual(11, terrain.count("sampler2D _Arena"))
        for surface in ("Grass", "Woodland", "Gravel", "Sidewalk", "Asphalt"):
            for suffix in ("Tex", "Norm"):
                self.assertEqual(2, terrain.count(f"tex2Dgrad(_Arena{surface}{suffix},"))

    def test_edt_and_signed_distance(self):
        mask = bytearray(17**2)
        mask[8*17+8] = 1
        sdf = g.building_sdf(mask, 17)
        self.assertEqual(sdf[8*17+8], -1)
        for i, d in enumerate(sdf):
            if not mask[i]:
                self.assertAlmostEqual(d, math.hypot(i%17-8, i//17-8))
        texture, *_ = g.rasterize_arena([0]*41**2, [_way(_square(0, 0, 9), building="yes")], 0, 0, 40, 41)
        for x, y, distance in [(0, 0, -8), (8, 0, -1), (9, 0, 0), (9, 9, 0),
                               (12, 9, 3), (12, 13, 5), (10, 10, math.sqrt(2)), (20, 0, 8)]:
            q = texture[4*((20+y)*41+20+x)+1]
            self.assertEqual(q, round((distance+8)*255/16))
            self.assertAlmostEqual(q*16/255-8, distance, delta=.15)

    def test_surfaces_and_planting(self):
        ways = [_way([(-30, 0), (30, 0)], highway="primary", width="8"),
                _way([(0, -30), (0, 30)], highway="path"),
                _way(_square(-16, 0, 4), natural="water"),
                _way(_square(14, 16, 4), building="yes")]
        chm = [16]*65**2
        chm[0] = 0
        pack = g.build_greenery_data(chm, [10]*17**2, ways, 0, 0, 64, 65, 17, arena=True)

        def pixel(x, y):
            i = (32+y)*65+32+x
            rgba = pack["arena_rgba"][4*i:4*i+4]
            if rgba[0] >= 128 or rgba[1] < 128:
                self.assertEqual(pack["mask"][4*i+1], 128)
            return tuple(rgba)

        self.assertEqual(pixel(-32, -32), (0, 255, 0, 0))
        self.assertEqual(pixel(-16, 0)[::2], (255, 0))
        self.assertEqual(pixel(0, 0), (216, 255, 255, 128))
        self.assertEqual([pixel(0, y)[2] for y in range(5)], [255, 128, 0, 0, 0])
        self.assertEqual(pixel(0, 4)[::2], (216, 0))
        self.assertEqual(pixel(0, 6)[0], 176)
        self.assertEqual(pixel(0, 9)[0], 128)
        self.assertEqual(pixel(14, 11)[0], 176)
        self.assertLess(pixel(14, 16)[1], 128)
        self.assertEqual(pixel(14, -16)[0], 64)
        self.assertTrue(pack["trees"])

    def test_sloped_centerline(self):
        road = _way([(-16, -1), (16, 1)], highway="primary")
        texture, *_ = g.rasterize_arena([0]*41**2, [road], 0, 0, 40, 41)
        for x in range(16):
            for y in range(-2, 4):
                distance = abs(16*y-x) / math.hypot(16, 1)
                self.assertEqual(texture[4*((20+y)*41+20+x)+2], round(255*max(0, 1-distance/2)))

    def test_smoothing(self):
        slope = [20 + .25*x + .5*y for y in range(9) for x in range(9)]
        corridor = [abs(i%33-16) <= 4 for i in range(33**2)]
        self.assertEqual(g.smooth_road_dem(slope, 9, corridor, 33), slope)
        bumpy = [h + (3 if i%9 == 4 else 0) for i, h in enumerate(slope)]
        result = g.smooth_road_dem(bumpy, 9, corridor, 33)
        self.assertLess(result[40]-result[39], bumpy[40]-bumpy[39])
        self.assertEqual(result[49]-result[40], .5)
        for i in range(81):
            if abs(i%9-4) > 1:
                self.assertEqual(result[i], bumpy[i])

    def test_building_parts_heights_and_clipping(self):
        for value, meters in [("9.2 m", 9.2), ("30 ft", 9.144), ("10' 6\"", 3.2004)]:
            self.assertAlmostEqual(g.building_height({"height": value}, 0), meters)
        for levels, height in [(1, 4.5), (3, 11.1), (50, 120), (.1, 3.5)]:
            self.assertAlmostEqual(g.building_height({"height": "nan", "building:levels": levels}, 0), height)
        part = [(-4, -4), (-4, 4), (0, 4.1), (4, 4), (4, -4), (-4, -4)]
        features = [({"building": "yes"}, _square(0, 0, 7)),
                    ({"building:part": "yes"}, part), ({"building:part": "yes"}, part[::-1]),
                    ({"building": "yes"}, _square(20, 20, 2))]
        dem = [30]*25
        dem[0], dem[12] = 0, 24
        records = g.extract_buildings(features, dem, 5, 16)
        self.assertEqual(records, g.extract_buildings(features[::-1], dem, 5, 16))
        self.assertEqual(len(records), 1)
        h, base, seed, vertices = records[0]
        self.assertTrue(7.5 <= h <= 12.5)
        self.assertEqual(base, 22.5)
        self.assertEqual(vertices, _square(0, 0, 4)[:-1])
        self.assertEqual(g.simplify_ring([(0, 0), (1, 1), (2, 2)], 16), [])
        small = [({"building": "yes"}, _square(2, 2, 1))]
        self.assertEqual(g.extract_buildings(small, [0, 8, 0, 8], 2, 8)[0][1], 5-1.5)
        clipped = g.simplify_ring(_square(8, 0, 4), 16)
        self.assertEqual(max(x for x, y in clipped), 8)


if __name__ == "__main__":
    unittest.main()
