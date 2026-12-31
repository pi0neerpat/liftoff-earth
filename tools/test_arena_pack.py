"""Offline GRPK binary and ENU fixtures."""
import io
import math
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

    def test_v2_cli_and_lengths(self):
        dem = [10]*17**2
        dem[8*17+8] = 16
        ways = [_way(_square(12, 16, 5), building="yes", height="12m"),
                _way([(-30, 0), (30, 0)], highway="primary")]
        chm = [0]*65**2
        for x, h in [(-15, 14), (18, 3)]:
            for y in range(12, 21):
                for dx in range(-4, 5):
                    chm[(32+y)*65+32+x+dx] = h
        with (tempfile.TemporaryDirectory() as directory,
              patch.object(g, "fetch_chm", return_value=chm),
              patch.object(g, "fetch_dem", return_value=dem),
              patch.object(g, "fetch_osm", return_value=ways), patch("sys.stdout", new_callable=io.StringIO)):
            out = Path(directory)/"arena.bytes"
            g.main(["--arena", "--lat", "0", "--lon", "0", "--size-m", "64",
                    "--mask-res", "65", "--dem-res", "17", "--out", str(out), "--verify"])
            data = out.read_bytes()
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
