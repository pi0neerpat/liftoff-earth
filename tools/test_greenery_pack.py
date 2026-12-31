"""Offline greenery pack fixtures. No network or Unity installation required."""
import io
import json
from pathlib import Path
import tempfile
import math
import struct
import unittest
import urllib.error
import zlib
from unittest.mock import patch

if __package__:
    from . import build_greenery_pack as g
else:
    import build_greenery_pack as g


def _tiff(tags, blocks, big=False):
    """Construct an independent single-band fixture and expose its byte ranges."""
    entry, count, pointer = ('<HHQ8s', '<Q', '<Q') if big else ('<HHI4s', '<H', '<I')
    header = struct.pack('<2sHHHQ', b'II', 43, 8, 0, 16) if big else struct.pack('<2sHI', b'II', 42, 8)
    base = len(header) + struct.calcsize(count) + len(tags)*struct.calcsize(entry) + struct.calcsize(pointer)
    extra = bytearray()
    positions = {}

    def add(raw):
        address = base + len(extra)
        extra.extend(raw)
        return address

    offsets = [add(block) for block in blocks]
    result = bytearray(header + struct.pack(count, len(tags)))
    for tag, (kind, values) in sorted(tags.items()):
        if tag in (273, 324):
            values = offsets
        if tag in (279, 325):
            values = list(map(len, blocks))
        code = {2:'B', 3:'H', 4:'I', 12:'d', 16:'Q'}[kind]
        raw = struct.pack(f'<{len(values)}{code}', *values)
        if len(raw) > struct.calcsize(pointer):
            positions[tag] = add(raw)
            raw = struct.pack(pointer, positions[tag])
        result.extend(struct.pack(entry, tag, kind, len(values), raw))
    return bytes(result + bytes(struct.calcsize(pointer)) + extra), positions, offsets


class RasterTests(unittest.TestCase):
    def test_coordinates_and_tiles(self):
        # At the equator, east is the ECEF Y component, not the arc length.
        self.assertAlmostEqual(g.wgs84_to_enu(0, 1, 0, 0)[0], 6378137*math.sin(math.radians(1)), places=6)
        for lat in (-65, 0, 48, 80):
            center = lat, 179.9999
            point = g.enu_to_wgs84(500, -500, *center)
            self.assertLess(math.dist(g.wgs84_to_enu(*point, *center), (500, -500)), .01)
            xy = g.lonlat_to_mercator(*point[::-1])
            self.assertLess(math.dist(g.mercator_to_lonlat(*xy), point[::-1]), 1e-9)
        self.assertEqual(g.latlon_to_quadkey(0, 0), '300000000')
        self.assertEqual(g.latlon_to_quadkey(40, 70, 3), '123')
        self.assertEqual(set(g.bbox_quadkeys(-.01, -.01, .01, .01, 2)), {'03', '12', '21', '30'})
        self.assertEqual(len(g.bbox_quadkeys(179.99, -.01, -179.99, .01)), 4)

    def test_dem_tiles_edges_orientation_and_voids(self):
        blocks = [struct.pack('<4f', *tile) for tile in (
            (1, 2, 4, -9999), (3, 99, 6, 99), (7, 8, 99, 99), (9, 99, 99, 99))]
        raw, _, _ = _tiff({
            256:(4,[3]), 257:(4,[3]), 258:(3,[32]), 259:(3,[1]), 339:(3,[3]),
            322:(4,[2]), 323:(4,[2]), 324:(4,[]), 325:(4,[]),
            33550:(12,[1,1,0]), 33922:(12,[0,0,0,-1,1,0]),
            34735:(3,[1,1,0,1,1025,0,1,2])}, blocks)
        self.assertEqual(g.decode_tiff_bytes(raw), (3, 3, [1,2,3,4,-9999,6,7,8,9]))
        with patch.object(g.urllib.request, 'urlopen', return_value=io.BytesIO(raw)):
            dem = g.fetch_dem(0, 0, 2, 3)
        for actual, expected in zip(dem[:3] + dem[-3:], [7,8,9,1,2,3], strict=True):
            self.assertAlmostEqual(actual, expected)
        self.assertIn(dem[4], (2,4,6,8))
        with self.assertRaisesRegex(ValueError, 'no valid'):
            g._fill_dem([-9999, math.nan, math.inf, -math.inf], 2, 2)

    def test_float_strip_predictors(self):
        row = struct.pack('<3f', 1, 2, 3)
        planes = b''.join(row[i::4] for i in reversed(range(4)))
        encoded = [row, struct.pack('<3I', 0x3f800000, 0x800000, 0x400000),
                   planes[:1] + bytes((b-a) % 256 for a, b in zip(planes, planes[1:]))]
        for predictor, data in enumerate(encoded, 1):
            raw, _, _ = _tiff({
                256:(4,[3]), 257:(4,[2]), 258:(3,[32]), 259:(3,[8]), 339:(3,[3]),
                273:(4,[]), 278:(4,[2]), 279:(4,[]), 317:(3,[predictor])}, [zlib.compress(data*2)])
            self.assertEqual(g.decode_tiff_bytes(raw), (3, 2, [1,2,3]*2))

    def test_bigtiff_ranges(self):
        # Horizontal differences reconstruct [250, 2, 255, row] with wrapping.
        blocks = [zlib.compress(bytes([250, 8, 253, i+1])) for i in range(16)]
        raw, positions, offsets = _tiff({
            256:(4,[4]), 257:(4,[16]), 258:(3,[8]), 259:(3,[8]), 317:(3,[2]),
            273:(16,[]), 278:(4,[1]), 279:(16,[]), 33550:(12,[1,1,0]),
            33922:(12,[0,0,0,0,16,0]), 42112:(2,b'<GDALMetadata/>\0')}, blocks, big=True)
        self.assertEqual(g.decode_tiff_bytes(raw)[2][28:32], [250,2,255,7])
        ranges = []

        def serve(request, timeout):
            header = request.get_header('Range')
            self.assertTrue(header.startswith('bytes='))
            start, end = map(int, header[6:].split('-'))
            ranges.append((start, end+1))
            response = io.BytesIO(raw[start:end+1])
            response.status = 206
            response.headers = {'Content-Range': f'bytes {start}-{end}/{len(raw)}'}
            return response

        with patch.object(g.urllib.request, 'urlopen', serve):
            w, h, data, *_ = g.read_chm_window('https://example.invalid/tile', (1,7,3,9))
        self.assertEqual((w,h), (4,4))
        self.assertEqual(data, bytes([250,2,0,6,250,2,0,7,250,2,0,8,250,2,0,9]))
        for start, end in [(positions[tag], positions[tag]+16*8) for tag in (273,279)]:
            self.assertEqual([(a,b) for a,b in ranges if a < end and b > start], [(start+48,start+80)])
        self.assertEqual([(a,b) for a,b in ranges if a < offsets[-1] and b > offsets[0]],
                         [(offsets[6], offsets[10])])

    def test_chm_seam_and_missing_ocean_tile(self):
        def tile(url, bounds):
            if url.endswith('1.tif'):
                raise urllib.error.HTTPError(url, 404, 'ocean', {}, io.BytesIO())
            return 2, 4, bytes([10]*8), -2, 2, 1, 1

        with patch.object(g, 'bbox_quadkeys', return_value=['0', '1']), patch.object(g, 'read_chm_window', tile):
            self.assertEqual(g.fetch_chm(0, 0, 2, 3), [10,5,0]*3)


def _square(x, y, radius):
    return [(x+u*radius, y+v*radius) for u, v in [(-1,-1), (1,-1), (1,1), (-1,1), (-1,-1)]]


def _way(points, **tags):
    geometry = [dict(zip(('lat', 'lon'), g.enu_to_wgs84(x, y, 0, 0))) for x, y in points]
    return dict(type='way', geometry=geometry, tags=tags)


class GreeneryTests(unittest.TestCase):
    def test_osm_query_includes_standalone_bridges_and_layers(self):
        with patch.object(g.urllib.request, 'urlopen', return_value=io.BytesIO(b'{"elements":[]}')) as request:
            self.assertEqual(g.fetch_osm(0, 0, 64), [])
        query = g.urllib.parse.parse_qs(request.call_args.args[0].data.decode())['data'][0]
        for kind in ('way', 'relation'):
            for tag in ('["bridge"]', '["man_made"="bridge"]', '["layer"]'):
                self.assertIn(kind + tag, query)

    def test_stitched_lake_with_island(self):
        outer, inner = _square(0, 0, 25), _square(0, 0, 8)
        members, rings = [], []
        for role, points in [('outer', outer), ('inner', inner)]:
            halves = [points[:3], points[2:][::-1]]
            rings.extend(g.stitch_rings(halves))
            members.extend(dict(_way(path), role=role) for path in halves)
        self.assertEqual(len(rings), 2)
        polygon = g.rasterize_polygon_evenodd(rings, 64, 65)
        lake = dict(type='relation', tags=dict(natural='water', type='multipolygon'), members=members)
        excluded, water, _ = g.rasterize_osm_features([lake], 0, 0, 64, 65)
        for raster in (polygon, water, excluded):
            self.assertFalse(raster[32*65+32])
            self.assertTrue(raster[32*65+48])
            self.assertFalse(raster[32*65+63])
        chm = [0]*65**2
        chm[32*65+42] = chm[32*65+55] = 2
        pack = g.build_greenery_data(chm, [0]*81, [lake, _way(outer, leisure='park')], 0, 0, 64, 65, 9)
        for x in (38, 42, 55, 59):  # Island buffer, open water and outer shoreline buffer.
            i = 32*65+x
            self.assertTrue(water[i])
            self.assertEqual(pack['mask'][4*i:4*i+3], bytes([255, 128, 0]))
        self.assertEqual(pack['mask'][4*(32*65+32):4*(32*65+32)+3], bytes([0, 0, 255]))
        self.assertEqual(pack['stats']['clip_only_pixels'], sum(water))
        self.assertEqual(pack['stats']['clip_excluded_pixels'], 0)

    def test_legacy_outer_way_does_not_fill_holes_or_promote_parkland(self):
        for tags in (dict(leisure='park', layer='1'), dict(building='yes', layer='1'), dict(man_made='bridge')):
            with self.subTest(tags=tags):
                outer = dict(_way(_square(0, 0, 24), name='Outer', **tags), id=1)
                relation = dict(type='relation', tags=dict(tags, type='multipolygon'),
                                members=[dict(outer, role='outer', ref=1),
                                         dict(_way(_square(0, 0, 10)), role='inner')])
                expected = g.rasterize_osm_features([relation], 0, 0, 64, 65)
                self.assertFalse(expected[0][32*65+32])
                self.assertEqual(g.rasterize_osm_features([outer, relation], 0, 0, 64, 65), expected)

    def test_canopy_dilation_is_four_texels(self):
        n = 17
        chm = [0]*n**2
        chm[8*n+8] = 2
        pack = g.build_greenery_data(chm, [0]*9, [], 0, 0, 16*1024/1023, n, 3)
        for y in range(n):
            for x in range(n):
                self.assertEqual(pack['mask'][4*(y*n+x)], 255 if math.hypot(x-8, y-8) <= 4 else 0)

    def test_trails_and_protected_crossings(self):
        line = [(-16, 0), (16, 0)]
        chm = [0]*33**2
        chm[13*33+16] = 3
        center = 4*(16*33+16)
        for road in ('footway', 'path', 'track', 'steps'):
            ways = [_way(line, highway=road), _way(_square(0, 0, 15), landuse='grass', layer='1')]
            pack = g.build_greenery_data(chm, [0]*9, ways, 0, 0, 32, 33, 3)
            self.assertEqual(pack['mask'][center:center+3], bytes([255, 128, 0]), road)
            self.assertFalse(pack['exclusions'][8*33+16])
        water = _way(_square(0, 0, 15), landuse='reservoir')
        trail = _way(line, highway='footway')
        for tags in (dict(highway='path', bridge='yes'), dict(highway='footway', layer='1'),
                     dict(bridge='yes'), dict(man_made='bridge'), dict(layer='1'),
                     dict(highway='service'), dict(highway='primary_link'), dict(highway='cycleway'),
                     dict(railway='rail'), dict(aeroway='runway'), {'building:part': 'yes'},
                     dict(leisure='pitch')):
            with self.subTest(tags=tags):
                crossing = _way([(0, -16), (0, 16)], **tags)
                pack = g.build_greenery_data([3]*33**2, [0]*9, [crossing, trail, water], 0, 0, 32, 33, 3)
                self.assertEqual(pack['mask'][center:center+3], bytes([0, 128, 0]))
                self.assertEqual(pack['mask'][center+48:center+51], bytes([255, 128, 0]))
                if 'bridge' in tags or 'man_made' in tags or 'layer' in tags:
                    self.assertEqual(pack['mask'][center+16:center+19], bytes([0, 128, 0]))

    def test_bridge_polygon_and_tunnel_over_water(self):
        bridge = dict(type='relation', tags=dict(man_made='bridge', type='multipolygon'),
                      members=[dict(_way(_square(0, 0, 8)), role='outer')])
        tunnel = _way([(-16, 0), (16, 0)], highway='service', tunnel='yes', layer='-1')
        river = _way([(-16, 0), (16, 0)], waterway='river')
        pack = g.build_greenery_data([2]*33**2, [0]*9, [river, bridge, tunnel], 0, 0, 32, 33, 3)
        for x, red in [(16, 0), (28, 0), (31, 255)]:
            i = 16*33+x
            self.assertTrue(pack['water'][i])
            self.assertEqual(pack['mask'][4*i:4*i+3], bytes([red, 128, 0]))

    def test_exclusion_priority_and_determinism(self):
        ways = [_way(_square(-18, -18, 6), building='yes'),
                _way(_square(18, -18, 6), natural='water'),
                _way([(-18, 0), (-18, 30)], highway='primary'),
                _way([(18, 0), (18, 30)], highway='path', bridge='yes'),
                _way([(-30, 8), (30, 8)], highway='footway'),
                _way([(-30, -8), (30, -8)], waterway='stream'),
                _way(_square(0, 0, 31), leisure='park')]
        chm = [12 if x < 30 else 3 if x > 34 else 0 for y in range(65) for x in range(65)]
        args = (chm, [10]*81, ways, 0, 0, 64, 65, 9)
        pack = g.build_greenery_data(*args)
        self.assertEqual(g.encode_pack(pack), g.encode_pack(g.build_greenery_data(*args)))
        reversed_pack = g.build_greenery_data(chm, [10]*81, ways[::-1], 0, 0, 64, 65, 9)
        self.assertEqual(g.encode_pack(pack), g.encode_pack(reversed_pack))
        excluded = pack['exclusions']
        for x, y, red in [(14,14,0), (50,14,255), (14,48,0), (54,48,0), (32,40,255), (32,24,255)]:
            i = y*65+x
            self.assertTrue(excluded[i])
            self.assertEqual(pack['mask'][4*i:4*i+3], bytes([red, 128, 0]))
        for i, blocked in enumerate(excluded):
            if blocked:
                self.assertEqual(pack['mask'][4*i+1:4*i+3], bytes([128, 0]))
            else:
                self.assertEqual(pack['mask'][4*i+1], 255 if 1.5 <= chm[i] < 5 else 0)
            if pack['clip_excluded'][i]:
                self.assertTrue(blocked)
                self.assertEqual(pack['mask'][4*i], 0)
        stats = pack['stats']
        self.assertEqual(stats['clip_excluded_pixels'], sum(pack['clip_excluded']))
        self.assertEqual(stats['clip_only_pixels'] + stats['clip_excluded_pixels'], sum(excluded))
        self.assertTrue(pack['anchors'])
        for u, v, _ in pack['anchors']:
            self.assertFalse(excluded[round(v*64)*65+round(u*64)])
        for kind in ('trees', 'shrubs'):
            self.assertTrue(pack[kind])
            for u, v, h, radius, seed in pack[kind]:
                self.assertFalse(excluded[round(v*64)*65+round(u*64)])
                self.assertTrue(h >= 5 if kind == 'trees' else 1.5 <= h < 5)
                self.assertGreater(radius, 0)
        self.assertEqual(pack['mask'][4*(32*65+32)+2], 255)

    def test_flat_and_sloped_forest_coverage(self):
        n = 105
        ways = [_way([(-52, 0), (52, 0)], highway='path')]
        for shape in ('flat', 'sloped'):
            with self.subTest(shape=shape):
                chm = [1.5 + 3 * (i % n) / n for i in range(n*n)]
                for y in range(12, 92):
                    for x in range(12, 92):
                        chm[y*n+x] = 16 if shape == 'flat' else 8 + 18 * (x-12) / 79
                args = (chm, [0]*81, ways, 0, 0, 104, n, 9)
                pack = g.build_greenery_data(*args)
                self.assertEqual(g.encode_pack(pack), g.encode_pack(g.build_greenery_data(*args)))
                excluded = pack['exclusions']
                area = sum(h >= 5 and not blocked for h, blocked in zip(chm, excluded))
                self.assertLess(area, 80*80)
                radii = [r for _, _, _, r, _ in pack['trees']]
                stats = pack['stats']
                self.assertGreaterEqual(stats['tree_cover_ratio'], .65)
                self.assertLessEqual(stats['tree_cover_ratio'], 1.10)
                self.assertAlmostEqual(stats['tree_cover_ratio'], sum(math.pi*r*r for r in radii) / area)
                self.assertAlmostEqual(stats['avg_tree_radius_m'], sum(radii) / len(radii))
                for kind in ('trees', 'shrubs'):
                    self.assertTrue(pack[kind])
                    for u, v, h, _, _ in pack[kind]:
                        i = round(v*(n-1))*n + round(u*(n-1))
                        self.assertFalse(excluded[i])
                        self.assertTrue(h >= 5 if kind == 'trees' else 1.5 <= h < 5)
                        self.assertEqual(chm[i] >= 5, kind == 'trees')
                for u, v, *_ in pack['shrubs']:
                    nearest = min(math.hypot(u-x, v-y) for x, y, *_ in pack['trees'])
                    self.assertGreaterEqual(nearest * 104, 2 - 1e-9)

    def test_anchors_on_clear_gentle_ground(self):
        n = 33
        chm = [.21 if i%n < 7 else .2 for i in range(n*n)]
        excluded = bytearray(i//n < 5 for i in range(n*n))
        dem = [100 + .03*(i%n) + max(0, i//n-25) for i in range(n*n)]
        anchors = g.select_datum_anchors(chm, dem, excluded, 32, n, n)
        self.assertTrue(60 <= len(anchors) <= 80)
        self.assertGreater(len({z for _, _, z in anchors}), 1)
        self.assertEqual(len({(u > .5, v > .5) for u,v,_ in anchors}), 4)
        for u, v, elevation in anchors:
            i = round(v*32)*n + round(u*32)
            self.assertLessEqual(chm[i], .2)
            self.assertFalse(excluded[i])
            self.assertEqual(elevation, dem[i])
            self.assertLess(math.hypot(dem[i+1]-dem[i-1], dem[i+n]-dem[i-n])/2, .08)
        self.assertFalse(g.select_datum_anchors([1]*(n*n), dem, excluded, 32, n, n))

    def test_pack_layout_and_flat_dem(self):
        pack = dict(center_lat=1.25, center_lon=-2.5, size_m=64, mask_res=2, dem_res=2,
                    mask=bytes(range(16)), dem=[-10, 5.2, 8.5, 40], anchors=[(.5,.25,8.5)],
                    trees=[(.5,.75,12,3,0xffffffff)], shrubs=[(.25,.5,3,1.5,7)])
        blob = g.encode_pack(pack)
        header = struct.unpack('<4sIddfIIffIIIII', blob[:64])
        self.assertEqual(header, (b'GRPK', 1, 1.25, -2.5, 64, 2, 2, -10, 40, 1, 1, 1, 76, len(blob)-64))
        raw = zlib.decompress(blob[64:], -15)
        self.assertEqual(raw[:16], pack['mask'])
        self.assertEqual(struct.unpack('<4H', raw[16:24]), tuple(round((h+10)*65535/50) for h in pack['dem']))
        actual = g.decode_pack(blob)
        self.assertEqual(actual['mask'], pack['mask'])
        for h, expected in zip(actual['dem'], pack['dem'], strict=True):
            self.assertAlmostEqual(h, expected, delta=25/65535)
        for key, offset, fmt in [('anchors',24,'<fff'), ('trees',36,'<ffffI'), ('shrubs',56,'<ffffI')]:
            self.assertEqual(struct.unpack_from(fmt, raw, offset), pack[key][0])
            self.assertEqual(actual[key], pack[key])
        pack['dem'] = [42]*4
        self.assertEqual(g.decode_pack(g.encode_pack(pack))['dem'], pack['dem'])
        with self.assertRaises(ValueError):
            g.decode_pack(blob[:-1])

    def test_preview_png(self):
        pack = g.build_greenery_data([0]*81, [2]*9, [], 0, 0, 64, 9, 3)
        pack['water'][-9:] = bytes([1]*9)
        pack['exclusions'][-18:-16] = b'\1\1'
        pack['clip_excluded'][-17] = 1
        png = g.render_preview_png(pack)
        self.assertEqual(png[:8], b'\x89PNG\r\n\x1a\n')
        self.assertEqual(struct.unpack_from('>IIBB', png, 16), (1024, 1024, 8, 2))


        offset = 8
        compressed = bytearray()
        while offset < len(png):
            size, kind = struct.unpack_from('>I4s', png, offset)
            data = png[offset+8:offset+8+size]
            crc, = struct.unpack_from('>I', png, offset+8+size)
            self.assertEqual(crc, zlib.crc32(kind + data))
            if kind == b'IDAT':
                compressed.extend(data)
            offset += size + 12
        self.assertEqual(kind, b'IEND')
        rows = zlib.decompress(compressed)
        self.assertEqual(len(rows), 1024*3073)
        self.assertEqual(rows[0], 0)
        self.assertGreater(rows[3], rows[1])  # North shore is blue at the top.
        row = 128*3073+1
        self.assertEqual(rows[row:row+3], b'\xff\x9a\x26')  # Clip only.
        self.assertEqual(rows[row+384:row+387], b'\xde\x66\x5b')  # Protected.
        self.assertEqual(rows[800*3073+3], rows[800*3073+1])

    def test_cli_offline(self):
        with tempfile.TemporaryDirectory() as directory:
            out = Path(directory) / 'packs' / 'site.grpk'
            preview = Path(directory) / 'preview.png'
            with (patch.object(g, 'fetch_chm', return_value=[4.99999999]*81),
                  patch.object(g, 'fetch_dem', return_value=[4]*9),
                  patch.object(g, 'fetch_osm', return_value=[]),
                  patch('sys.stdout', new_callable=io.StringIO) as stdout):
                g.main(['--lat', '12', '--lon', '13', '--size-m', '64', '--mask-res', '9',
                        '--dem-res', '3', '--out', str(out), '--preview', str(preview), '--verify'])
            stats = json.loads(stdout.getvalue())
            decoded = g.decode_pack(out.read_bytes())
            self.assertEqual(stats['compressed_size'], out.stat().st_size - 64)
            self.assertEqual(stats['excluded_centers'], 0)
            self.assertEqual(stats['tree_cover_ratio'], 0)
            self.assertEqual(stats['avg_tree_radius_m'], 0)
            self.assertGreater(len(decoded['shrubs']), 0)
            self.assertTrue(all(1.5 <= h < 5 for _, _, h, _, _ in decoded['shrubs']))
            self.assertEqual(stats['shrubs'], len(decoded['shrubs']))
            self.assertEqual(preview.read_bytes()[:8], b'\x89PNG\r\n\x1a\n')


if __name__ == '__main__':
    unittest.main()
