#!/usr/bin/env python3
"""Build a Liftoff Earth greenery pack from public terrain, canopy and OSM data."""
import argparse
import functools
import json
import math
import re
import struct
import time
import urllib.error
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
import uuid
import zlib
from array import array
from pathlib import Path


_RADIUS = 6378137.0
_HALF_WORLD = math.pi * _RADIUS


_E2 = 0.0066943799901413165
_K = 1 / (1 - _E2)


@functools.lru_cache(maxsize=16)
def _origin(lat):
    phi = math.radians(lat)
    s, c = math.sin(phi), math.cos(phi)
    return s, c, _RADIUS / math.sqrt(1 - _E2*s*s)


def wgs84_to_enu(lat, lon, center_lat, center_lon):
    # ECEF coordinates rotated around the polar axis to put the origin at longitude zero.
    s, c, n = _origin(center_lat)
    sp, cp, np = _origin(lat)
    delta = math.radians(lon - center_lon)
    x = np*cp*math.cos(delta) - n*c
    z = (np*sp - n*s) / _K
    return np*cp*math.sin(delta), c*z - s*x


def enu_to_wgs84(east, north, center_lat, center_lon):
    s, c, n = _origin(center_lat)
    # Intersect the local Up line with the WGS84 ellipsoid. Rationalize the
    # near quadratic root to avoid cancellation at metre-scale offsets.
    a = c*c + _K*s*s
    b = n + north*s*c*(_K-1)
    d = east*east + north*north*(s*s + _K*c*c)
    up = -d / (b + math.sqrt(b*b - a*d))
    x = (n + up)*c - north*s
    z = (n/_K + up)*s + north*c
    lat = math.degrees(math.atan2(_K*z, math.hypot(x, east)))
    lon = center_lon + math.degrees(math.atan2(east, x))
    return lat, math.remainder(lon, 360)


def lonlat_to_mercator(lon, lat):
    return _RADIUS * math.radians(lon), _RADIUS * math.asinh(math.tan(math.radians(lat)))


def mercator_to_lonlat(x, y):
    return math.degrees(x / _RADIUS), math.degrees(math.atan(math.sinh(y / _RADIUS)))


def latlon_to_tile(lat, lon, z=16):
    """Return the containing Slippy Map (x, y), clamped to the zoom level."""
    x, y = lonlat_to_mercator(lon, max(-90, min(90, lat)))
    n = 1 << z
    return tuple(max(0, min(n - 1, int((1 + t / _HALF_WORLD) * n / 2))) for t in (x, -y))


def tile_mercator_bounds(tx, ty, z=16):
    """Return EPSG:3857 (west, south, east, north) in projected metres."""
    # Compute each shared edge directly from its integer index on both tiles.
    step = 2 * _HALF_WORLD / (1 << z)
    return (tx*step - _HALF_WORLD, _HALF_WORLD - (ty+1)*step,
            (tx+1)*step - _HALF_WORLD, _HALF_WORLD - ty*step)


def tile_wgs84_bounds(tx, ty, z=16):
    """Return (south, west, north, east) in degrees, in Overpass order."""
    w, s, e, n = tile_mercator_bounds(tx, ty, z)
    west, south = mercator_to_lonlat(w, s)
    east, north = mercator_to_lonlat(e, n)
    return south, west, north, east


def tile_center_latlon(tx, ty, z=16):
    """Return (latitude, longitude) at the projected tile midpoint."""
    w, s, e, n = tile_mercator_bounds(tx, ty, z)
    lon, lat = mercator_to_lonlat((w+e)/2, (s+n)/2)
    return lat, lon


def tile_enu_bounds(tx, ty, ref_lat, ref_lon, z=16):
    """Project edge midpoints into the reference ENU frame as (west, south, east, north)."""
    south, west, north, east = tile_wgs84_bounds(tx, ty, z)
    lat, lon = tile_center_latlon(tx, ty, z)
    return (wgs84_to_enu(lat, west, ref_lat, ref_lon)[0],
            wgs84_to_enu(south, lon, ref_lat, ref_lon)[1],
            wgs84_to_enu(lat, east, ref_lat, ref_lon)[0],
            wgs84_to_enu(north, lon, ref_lat, ref_lon)[1])


def tile_ground_size_m(tx, ty, z=16):
    """Measure the east and north spans in metres in the tile-centred ENU frame."""
    w, s, e, n = tile_enu_bounds(tx, ty, *tile_center_latlon(tx, ty, z), z)
    return e-w, n-s


def mercator_to_tile_local(mx, my, tx, ty, size_m, z=16):
    """Map projected metres to the square GRPK frame, centred on the tile."""
    w, s, e, n = tile_mercator_bounds(tx, ty, z)
    return ((mx-w)/(e-w)-.5)*size_m, ((my-s)/(n-s)-.5)*size_m


def _quadkey(x, y, z):
    return ''.join(str(((x >> i) & 1) + 2 * ((y >> i) & 1)) for i in reversed(range(z)))


def latlon_to_quadkey(lat, lon, z=9):
    return _quadkey(*latlon_to_tile(lat, lon, z), z)


def bbox_quadkeys(west, south, east, north, z=9):
    if east < west:
        return bbox_quadkeys(west, south, 180, north, z) + bbox_quadkeys(-180, south, east, north, z)
    left, top = latlon_to_tile(north, west, z)
    right, bottom = latlon_to_tile(south, east, z)
    return [_quadkey(x, y, z) for y in range(top, bottom + 1) for x in range(left, right + 1)]


def http_range(url, start, length):
    end = start + length - 1
    request = urllib.request.Request(url, headers={'Range': f'bytes={start}-{end}'})
    with urllib.request.urlopen(request, timeout=60) as response:
        if response.status != 206 or not response.headers.get('Content-Range', '').startswith(
                f'bytes {start}-{end}/'):
            raise ValueError(f'Invalid HTTP Range response for {url}')
        data = response.read(length + 1)
        if len(data) != length:
            raise ValueError('Truncated TIFF range')
        return data


class _Tiff:
    """Single-band little-endian TIFF. Read array tags lazily for remote BigTIFFs."""

    def __init__(self, read):
        self.read = read
        endian, magic, offset = struct.unpack('<2sHI', read(0, 8))
        if endian != b'II' or magic not in (42, 43):
            raise ValueError('Expected little-endian TIFF or BigTIFF')
        if magic == 43:
            if offset != 8:
                raise ValueError('Invalid BigTIFF offset size')
            offset, = struct.unpack('<Q', read(8, 8))
            count_type, entry, self.pointer = '<Q', '<HHQ8s', '<Q'
        else:
            count_type, entry, self.pointer = '<H', '<HHI4s', '<I'
        size = struct.calcsize(count_type)
        count, = struct.unpack(count_type, read(offset, size))
        if not 0 < count <= 4096:
            raise ValueError('Invalid TIFF directory size')
        raw = read(offset + size, count * struct.calcsize(entry))
        self.tags = {key: (kind, n, value) for key, kind, n, value in struct.iter_unpack(entry, raw)}
        self.width = self.scalar(256)
        self.height = self.scalar(257)
        self.bits = self.scalar(258)
        self.compression = self.scalar(259, 1)
        self.predictor = self.scalar(317, 1)
        if (min(self.width, self.height) <= 0 or self.scalar(277, 1) != 1 or
                (self.bits, self.scalar(339, 1)) not in ((8, 1), (32, 3)) or
                self.compression not in (1, 8, 32946) or self.predictor not in (1, 2, 3)):
            raise ValueError('Unsupported TIFF dimensions, sample format, compression or predictor')

    def values(self, tag, start=0, count=None):
        kind, total, value = self.tags[tag]
        code = {1: 'B', 2: 's', 3: 'H', 4: 'I', 12: 'd', 16: 'Q'}[kind]
        size = struct.calcsize('<' + code)
        if count is None:
            count = total - start
        if start < 0 or count < 0 or start + count > total or count * size > 4 << 20:
            raise ValueError(f'Invalid TIFF tag slice {tag}')
        if total * size <= len(value):
            value = value[start * size:(start + count) * size]
        else:
            address, = struct.unpack(self.pointer, value)
            value = self.read(address + start * size, count * size)
        return struct.unpack(f'<{count}{code}', value)

    def scalar(self, tag, default=None):
        if tag not in self.tags and default is not None:
            return default
        return self.values(tag, 0, 1)[0]

    def georeference(self):
        dx, dy = self.values(33550, 0, 2)
        i, j, _, x, y, _ = self.values(33922, 0, 6)
        if not (dx > 0 and dy > 0):
            raise ValueError('Invalid GeoTIFF pixel scale')
        point = False
        if 42112 in self.tags:
            xml, = self.values(42112)
            if xml.strip(b'\x00 '):
                root = ET.fromstring(xml.rstrip(b'\x00'))
                point = root.findtext(".//Item[@name='AREA_OR_POINT']") == 'Point'
        if 34735 in self.tags:
            keys = self.values(34735)
            for k in range(4, len(keys)-3, 4):
                if keys[k:k+3] == (1025, 0, 1):  # GTRasterTypeGeoKey
                    point = keys[k+3] == 2
        shift = .5 if point else 0
        return x - (i+shift)*dx, y + (j+shift)*dy, dx, dy

    def block(self, data, width, height):
        expected = width * height * (self.bits // 8)
        if self.compression != 1:
            inflater = zlib.decompressobj()
            data = inflater.decompress(data, expected + 1)
            if not inflater.eof:
                raise ValueError('Invalid TIFF Deflate stream')
        if len(data) != expected:
            raise ValueError('Incorrect TIFF block length')
        if self.predictor == 2 and self.bits == 32:
            words = list(struct.unpack(f'<{width * height}I', data))
            for i in range(len(words)):
                if i % width:
                    words[i] = (words[i] + words[i-1]) & 0xffffffff
            data = struct.pack(f'<{len(words)}I', *words)
        elif self.predictor != 1:
            stride = expected // height
            data = bytearray(data)
            for start in range(0, expected, stride):
                for i in range(start + 1, start + stride):
                    data[i] = (data[i] + data[i-1]) & 255
                if self.predictor == 3 and self.bits == 32:
                    # Floating-point predictor stores byte planes most significant first.
                    row = data[start:start + stride]
                    for plane in range(4):
                        data[start+3-plane:start+stride:4] = row[plane*width:(plane+1)*width]
        if self.bits == 8:
            return data
        return struct.unpack(f'<{width * height}f', data)


def decode_tiff_bytes(data):
    """Return (width, height, flat north-first samples) for an in-memory TIFF."""
    tif = _Tiff(lambda start, length: data[start:start+length])
    w, h = tif.width, tif.height
    if 324 in tif.tags:
        bw, bh, offsets, counts = tif.scalar(322), tif.scalar(323), 324, 325
    else:
        bw, bh, offsets, counts = w, min(h, tif.scalar(278, h)), 273, 279
    if min(bw, bh) <= 0 or max(w*h, bw*bh) > 16_777_216:
        raise ValueError('Invalid or oversized in-memory TIFF')
    blocks = math.ceil(w/bw) * math.ceil(h/bh)
    locations = zip(tif.values(offsets, 0, blocks), tif.values(counts, 0, blocks))
    samples = [0] * (w*h)
    for y in range(0, h, bh):
        rows = min(bh, h-y)
        for x in range(0, w, bw):
            offset, size = next(locations)
            pixels = tif.block(data[offset:offset+size], bw, rows if offsets == 273 else bh)
            cols = min(bw, w-x)
            for row in range(rows):
                start = (y + row)*w + x
                samples[start:start+cols] = pixels[row*bw:row*bw+cols]
    return w, h, samples


def read_chm_window(url, bounds):
    """Crop a canopy tile to Mercator bounds plus a one-pixel interpolation halo."""
    tif = _Tiff(lambda start, length: http_range(url, start, length))
    if tif.bits != 8 or tif.scalar(278) != 1 or tif.width > 65536 or tif.height > 65536:
        raise ValueError('Expected a byte canopy raster with one strip per row')
    west, north, dx, dy = tif.georeference()
    left, bottom, right, top = bounds
    x0 = max(0, math.floor((left-west)/dx) - 1)
    y0 = max(0, math.floor((north-top)/dy) - 1)
    x1 = min(tif.width, math.ceil((right-west)/dx) + 1)
    y1 = min(tif.height, math.ceil((north-bottom)/dy) + 1)
    if x1 <= x0 or y1 <= y0:
        return None
    offsets = tif.values(273, y0, y1-y0)
    sizes = tif.values(279, y0, y1-y0)
    samples = bytearray()
    row = 0
    while row < len(offsets):
        start = offsets[row]
        end = start + sizes[row]
        if not 0 < sizes[row] <= 4 << 20:
            raise ValueError('Invalid canopy strip length')
        stop = row + 1
        while stop < len(offsets) and 0 <= offsets[stop] - end <= 65536:
            next_end = offsets[stop] + sizes[stop]
            if next_end - start > 4 << 20:
                break
            end = next_end
            stop += 1
        chunk = tif.read(start, end-start)
        for k in range(row, stop):
            a = offsets[k] - start
            pixels = tif.block(chunk[a:a+sizes[k]], tif.width, 1)
            samples.extend(pixels[x0:x1])
        row = stop
    samples = samples.replace(b'\xff', b'\x00')
    return x1-x0, y1-y0, samples, west + x0*dx, north - y0*dy, dx, dy


def _project_grid(lat, lon, size, res):
    """Project each ENU grid vertex, keeping a continuous X across the dateline."""
    offsets = [i * size / (res - 1) - size/2 for i in range(res)]
    xs, ys = array('d'), array('d')
    for north in offsets:
        for east in offsets:
            phi, lam = enu_to_wgs84(east, north, lat, lon)
            x, y = lonlat_to_mercator(lon + math.remainder(lam - lon, 360), phi)
            xs.append(x)
            ys.append(y)
    return xs, ys, (min(xs), min(ys), max(xs), max(ys))


def _project_tile_grid(tx, ty, res, z=16, *, cell_centered=False):
    """Return flat Mercator X/Y arrays and bounds, west to east then south to north.

    DEM and CHM both include shared edge vertices unless cell centres are requested.
    """
    bounds = tile_mercator_bounds(tx, ty, z)
    w, s, e, n = bounds

    def axis(lo, hi):
        if cell_centered:
            return [lo + (hi-lo)*((i+.5)/res) for i in range(res)]
        return [lo] + [lo + (hi-lo)*(i/(res-1)) for i in range(1, res-1)] + [hi]

    xs = array('d', axis(w, e)) * res
    ys = array('d', (y for y in axis(s, n) for _ in range(res)))
    return xs, ys, bounds


def _resample(window, xs, ys, output, clamp=False, shift=0):
    """Bilinear centre samples. Adjacent CHM tiles add their weights at seams."""
    w, h, data, west, north, dx, dy = window
    west -= shift
    for k, (x, y) in enumerate(zip(xs, ys)):
        u = (x-west)/dx - .5
        v = (north-y)/dy - .5
        if clamp:
            u = max(0, min(w-1, u))
            v = max(0, min(h-1, v))
        elif not (-1 < u < w and -1 < v < h):
            continue
        i, j = math.floor(u), math.floor(v)
        fx, fy = u-i, v-j
        for row, weight in ((j, 1-fy), (j+1, fy)):
            if 0 <= row < h:
                p = row*w + i
                left = data[p] if i >= 0 else 0
                right = data[p+1] if i+1 < w else 0
                output[k] += weight * (left*(1-fx) + right*fx)


def _fill_dem(samples, w, h):
    """Replace voids by the nearest valid original pixel in Euclidean distance."""
    bad = [i for i, v in enumerate(samples) if not math.isfinite(v) or v == -9999]
    if not bad:
        return
    if len(bad) == len(samples):
        raise ValueError('USGS returned no valid elevations')
    # First find the nearest valid column in each row, then compare rows by distance.
    nearest = []
    for y in range(h):
        valid = [x for x in range(w) if math.isfinite(samples[y*w+x]) and samples[y*w+x] != -9999]
        if not valid:
            nearest.append(None)
            continue
        k = 0
        row = []
        for x in range(w):
            if k+1 < len(valid) and valid[k+1]-x < x-valid[k]:
                k += 1
            row.append(valid[k])
        nearest.append(row)
    for index in bad:
        y, x = divmod(index, w)
        best = math.inf
        for delta in range(h):
            if delta*delta >= best:
                break
            for r in (y-delta, y+delta):
                if 0 <= r < h and nearest[r] is not None:
                    c = nearest[r][x]
                    dist = delta*delta + (c-x)**2
                    if dist < best:
                        best = dist
                        samples[index] = samples[r*w+c]


def fetch_dem(center_lat, center_lon, size_m, dem_res):
    return _fetch_dem_grid(*_project_grid(center_lat, center_lon, size_m, dem_res), dem_res)


def fetch_dem_tile(tx, ty, dem_res=129, z=16):
    """Sample 3DEP at tile vertices, with a half-pixel export border."""
    return _fetch_dem_grid(*_project_tile_grid(tx, ty, dem_res, z), dem_res)


def _fetch_dem_grid(xs, ys, bounds, dem_res):
    west, south, east, north = bounds
    # Extend by half a pixel so outer pixel centres land on the grid bounds.
    dx, dy = (east-west)/(dem_res-1), (north-south)/(dem_res-1)
    bounds = west-dx/2, south-dy/2, east+dx/2, north+dy/2
    query = urllib.parse.urlencode(dict(
        bbox=','.join(map(str, bounds)), bboxSR=3857, imageSR=3857,
        size=f'{dem_res},{dem_res}', format='tiff', pixelType='F32',
        noData=-9999, interpolation='RSP_BilinearInterpolation', f='image'))
    url = 'https://elevation.nationalmap.gov/arcgis/rest/services/3DEPElevation/ImageServer/exportImage?'
    with urllib.request.urlopen(url + query, timeout=120) as response:
        raw = response.read()
    w, h, data = decode_tiff_bytes(raw)
    tif = _Tiff(lambda start, length: raw[start:start+length])
    _fill_dem(data, w, h)
    output = [0.] * dem_res**2
    if 33550 in tif.tags and 33922 in tif.tags:
        geo = tif.georeference()
    else:
        geo = bounds[0], bounds[3], (bounds[2]-bounds[0])/w, (bounds[3]-bounds[1])/h
    window = (w, h, data, *geo)
    _resample(window, xs, ys, output, clamp=True)
    return output


def fetch_chm(center_lat, center_lon, size_m, mask_res):
    return _fetch_chm_grid(*_project_grid(center_lat, center_lon, size_m, mask_res), mask_res)


def fetch_chm_tile(tx, ty, mask_res=512, z=16):
    """Sample the Meta/WRI canopy COGs on the same edge-inclusive Mercator grid."""
    return _fetch_chm_grid(*_project_tile_grid(tx, ty, mask_res, z), mask_res)


def _fetch_chm_grid(xs, ys, bounds, mask_res):
    west, south, east, north = bounds
    margin = 2.0
    sw = mercator_to_lonlat(west-margin, south-margin)
    ne = mercator_to_lonlat(east+margin, north+margin)
    output = [0.] * mask_res**2
    for key in bbox_quadkeys(math.remainder(sw[0], 360), sw[1], math.remainder(ne[0], 360), ne[1]):
        # Move this tile's query into its own world copy at the antimeridian.
        shift = 0
        if sw[0] < -180 and key[0] in '13':
            shift = 2 * _HALF_WORLD
        elif ne[0] > 180 and key[0] in '02':
            shift = -2 * _HALF_WORLD
        url = ('https://dataforgood-fb-data.s3.amazonaws.com/forests/v1/'
               f'alsgedi_global_v6_float/chm/{key}.tif')
        try:
            window = read_chm_window(url, (west+shift, south, east+shift, north))
        except urllib.error.HTTPError as exc:
            if exc.code == 404:
                exc.close()
                continue
            raise
        if window:
            _resample(window, xs, ys, output, shift=shift)
    return output


def fetch_osm(center_lat, center_lon, size_m):
    half = size_m / 2 + 25
    south, west = enu_to_wgs84(-half, -half, center_lat, center_lon)
    north, east = enu_to_wgs84(half, half, center_lat, center_lon)
    return _fetch_osm_bbox(south, west, north, east)


def fetch_osm_tile(tx, ty, z=16, margin_m=25.0):
    """Fetch Overpass elements within the tile plus a ground-distance margin."""
    return _fetch_osm_tiles([(tx, ty)], z, margin_m)


def _fetch_osm_tiles(tiles, z, margin_m):
    bounds = [tile_wgs84_bounds(x, y, z) for x, y in tiles]
    south, west, north, east = zip(*bounds)
    south, west = enu_to_wgs84(-margin_m, -margin_m, min(south), min(west))
    north, east = enu_to_wgs84(margin_m, margin_m, max(north), max(east))
    return _fetch_osm_bbox(south, west, north, east)


def _fetch_osm_bbox(south, west, north, east):
    bbox = f"({south},{west},{north},{east})"
    filters = ['["building"]', '["building:part"]', '["highway"]', '["railway"]',
               '["bridge"]', '["man_made"="bridge"]', '["layer"]',
               '["waterway"]', '["aeroway"]', '["natural"~"^(water|grassland)$"]',
               '["landuse"~"^(reservoir|grass|meadow)$"]', '["leisure"~"^(pitch|park|garden)$"]']
    statements = "".join(f"{kind}{f}{bbox};" for kind in ("way", "relation") for f in filters)
    statements += "".join(f'node["{key}"="{value}"]{bbox};' for key, value in (
        ("natural", "tree"), ("highway", "crossing"), ("highway", "traffic_signals")))
    query = f"[out:json][timeout:90];({statements});out geom;"
    body = urllib.parse.urlencode({"data": query}).encode()
    for host in ("overpass-api.de", "overpass.kumi.systems"):
        request = urllib.request.Request(f"https://{host}/api/interpreter", body,
                                         {"User-Agent": "LiftoffEarth-Greenery/1.0"})
        for attempt in range(3):
            try:
                with urllib.request.urlopen(request, timeout=110) as response:
                    result = json.load(response)
                if result.get("remark") or not isinstance(result.get("elements"), list):
                    raise ValueError(result.get("remark", "missing Overpass elements"))
                return result["elements"]
            except urllib.error.HTTPError as error:
                if error.code != 429 and error.code < 500:
                    raise
                failure = error
            except (OSError, ValueError) as error:
                failure = error
                break
            if attempt < 2:
                time.sleep(2 ** attempt)
    raise RuntimeError(f"Overpass failed on both servers: {failure}") from failure


def stitch_rings(ways):
    pending = [list(w) for w in ways if len(w) >= 2]
    rings = []
    while pending:
        ring = pending.pop()
        while ring[0] != ring[-1]:
            for i, part in enumerate(pending):
                if ring[-1] == part[0]:
                    ring.extend(part[1:])
                elif ring[-1] == part[-1]:
                    ring.extend(part[-2::-1])
                else:
                    continue
                pending.pop(i)
                break
            else:
                break
        if len(ring) >= 4 and ring[0] == ring[-1]:
            rings.append(ring)
    return rings


def _fill_rings(target, rings, size_m, res, height=None):
    scale = (res - 1) / size_m
    rows = {}
    for ring in rings:
        points = [((x + size_m / 2) * scale, (y + size_m / 2) * scale) for x, y in ring]
        for (x, y), (u, v) in zip(points, points[1:] + points[:1]):
            if y > v:
                x, y, u, v = u, v, x, y
            for row in range(max(0, math.ceil(y)), min(res, math.ceil(v))):
                rows.setdefault(row, []).append(x + (row - y) * (u - x) / (v - y))
    for row, xs in rows.items():
        xs.sort()
        for left, right in zip(xs[::2], xs[1::2]):
            a, b = max(0, math.ceil(left)), min(res, math.ceil(right))
            if a < b:
                if height is None:
                    target[row * res + a:row * res + b] = b"\1" * (b - a)
                else:
                    for i in range(row*res+a, row*res+b):
                        target[i] = max(target[i], height)


def rasterize_polygon_evenodd(rings, size_m, res):
    mask = bytearray(res * res)
    _fill_rings(mask, rings, size_m, res)
    return mask


def _stroke(target, path, radius, size_m, res, *, falloff=False):
    # Scan only the part of a long diagonal segment near the current row.
    scale = (res - 1) / size_m
    r = radius * scale
    points = [((x + size_m / 2) * scale, (y + size_m / 2) * scale) for x, y in path]
    for (x, y), (u, v) in zip(points, points[1:]):
        if y > v:
            x, y, u, v = u, v, x, y
        dx, dy = u - x, v - y
        length2 = dx * dx + dy * dy
        for row in range(max(0, math.ceil(y - r)), min(res, math.floor(v + r) + 1)):
            lo = x + dx * max(0, (row - r - y) / dy) if dy else x
            hi = x + dx * min(1, (row + r - y) / dy) if dy else u
            for col in range(max(0, math.ceil(min(lo, hi) - r)), min(res, math.floor(max(lo, hi) + r) + 1)):
                t = min(1, max(0, ((col - x) * dx + (row - y) * dy) / length2)) if length2 else 0
                dist2 = (col - x - dx * t) ** 2 + (row - y - dy * t) ** 2
                if dist2 <= r * r:
                    i = row * res + col
                    target[i] = max(target[i], round(255 * (1 - math.sqrt(dist2) / r))) if falloff else 1


def _number(value):
    try:
        n = float(value)
        return n if math.isfinite(n) else 0
    except (ValueError, TypeError):
        return 0


def rasterize_osm_features(elements, center_lat, center_lon, size_m, res):
    excluded, _, water, soft = _rasterize_osm_layers(elements, center_lat, center_lon, size_m, res)
    return excluded, water, soft


def _road_dimensions(tags):
    road = tags.get("highway")
    trail = road in ("footway", "path", "cycleway", "track", "steps", "pedestrian", "bridleway")
    width = 0
    if road:
        numeric = _number(tags.get("width"))
        if numeric > 0:
            width = numeric / 2 + .5
        elif road in ("motorway", "trunk"):
            width = 7
        elif road in ("primary", "secondary"):
            width = 5.5
        elif trail:
            width = 2
        else:
            width = 3.5
    radius = numeric/2 if road and numeric > 0 else width
    major = road in ("motorway", "trunk", "primary", "secondary", "tertiary") or (
        road == "residential" and radius >= 4)
    return road, trail, width, radius, major


def _rasterize_osm_layers(elements, center_lat, center_lon, size_m, res, arena=None, project_fn=None):
    excluded, clip_excluded, water, soft = (bytearray(res * res) for _ in range(4))
    # Legacy multipolygons sometimes repeat their area tags on a closed outer way.
    member_tags = {}
    for way_id, element in enumerate(sorted(elements, key=lambda item: item.get("type") != "relation")):
        tags = element.get("tags", {})
        layer = _number(tags.get("layer"))
        if layer < 0 and tags.get("tunnel") == "yes":
            continue
        relation = element.get("type") == "relation"
        parts = element.get("members", []) if relation else [element]
        groups = {"outer": [], "inner": []}
        for part in parts:
            if part.get("type") != "way":
                continue
            points = []
            for p in part.get("geometry", []) + [None]:
                if p:
                    points.append(project_fn(p["lat"], p["lon"]) if project_fn else
                                  wgs84_to_enu(p["lat"], p["lon"], center_lat, center_lon))
                else:
                    if len(points) >= 2:
                        groups["inner" if part.get("role") == "inner" else "outer"].append(points)
                    points = []
        paths = groups["outer"] + groups["inner"]
        rings = stitch_rings(groups["outer"])
        outer = rings
        if rings:
            rings = outer + stitch_rings(groups["inner"])
        if arena is not None and "roads" in arena and not relation and tags.get("highway"):
            road, trail, _, radius, major = _road_dimensions(tags)
            for path in paths:
                area = path[0] == path[-1] and (tags.get("area") == "yes" or
                       (road == "pedestrian" and tags.get("area") != "no"))
                _add_road(arena, path, tags, radius, major, trail, area, size_m, way_id)
        if relation and rings:
            for part in parts:
                if part.get("ref") is not None and part.get("role") in ("", "outer", None):
                    member_tags.setdefault(part["ref"], set()).update(tags.items())
        elif element.get("id") in member_tags:
            duplicates = member_tags[element["id"]]
            # Replaying a relation's bridge or layer alone would fill its inner rings.
            if not any(k in ("building", "building:part", "highway", "railway", "aeroway", "waterway",
                             "natural", "leisure", "landuse", "bridge", "man_made", "layer")
                       for k, v in tags.items() - duplicates):
                continue
            tags = {k: v for k, v in tags.items() if (k, v) not in duplicates
                    or k in ("width", "layer", "bridge", "man_made", "area")}
        is_soft = (tags.get("leisure") in ("park", "garden") or tags.get("landuse") in ("grass", "meadow")
                   or tags.get("natural") == "grassland")
        if is_soft:
            _fill_rings(soft, rings, size_m, res)
        is_water = (tags.get("natural") == "water" or tags.get("landuse") == "reservoir"
                    or "waterway" in tags)
        building = (tags.get("building") not in (None, "no") or tags.get("building:part") not in (None, "no"))
        pitch = tags.get("leisure") == "pitch"
        air = "aeroway" in tags
        rail = "railway" in tags
        road, trail, width, radius, major = _road_dimensions(tags)
        if arena is not None:
            if building:
                _fill_rings(arena["footprint"], rings, size_m, res)
                if "heights" in arena and outer:
                    for ring in outer:
                        points = simplify_ring(ring, size_m)
                        seed = _building_seed(points) if points else 0
                        height = round(min(1, building_height(tags, seed)/128)*255)
                        holes = [h for h in rings[len(outer):] if _contains(ring, *h[0])]
                        _fill_rings(arena["heights"], [ring, *holes], size_m, res, height)
                for ring in rings:
                    _stroke(arena["edge"], ring, .00001, size_m, res)
                arena["features"].extend((tags, ring) for ring in outer)
            if road:
                target = arena["path" if trail else "road"]
                closed_area = tags.get("area") == "yes" or (road == "pedestrian" and rings and tags.get("area") != "no")
                if closed_area:
                    _fill_rings(arena["street"] if road == "pedestrian" else target, rings, size_m, res)
                    if not trail:
                        for ring in rings:
                            _stroke(arena["street"], ring, 2.5, size_m, res)
                else:
                    for path in paths:
                        _stroke(target, path, radius, size_m, res)
                        if not trail:
                            _stroke(arena["street"], path, radius+2.5, size_m, res)
                        if major:
                            _stroke(arena["line"], path, 2.0, size_m, res, falloff=True)
        if rail:
            width = max(width, 3.5)
        bridge = tags.get("bridge") not in (None, "no") or tags.get("man_made") == "bridge"
        # Buildings keep their own footprint and a layer alone does not turn parkland into a deck.
        elevated = layer > 0 and (road or rail or not (building or is_soft))
        if bridge or elevated:
            width = max(width, 5)
        area = tags.get("area")
        if building or pitch:
            width = max(width, 1)
        if building and not rings:
            width = max(width, _number(tags.get("width")) / 2 + 1)
        water_area = area != "no" and (area == "yes" or tags.get("natural") == "water"
                     or tags.get("landuse") == "reservoir" or tags.get("waterway") in ("riverbank", "dock", "boatyard"))
        air_area = air and rings and area != "no" and (area == "yes" or tags.get("aeroway") not in ("runway", "taxiway"))
        if air:
            width = max(width, 5 if air_area else 6)
        if is_water:
            width = max(width, 2.5)
            if water_area:
                _fill_rings(water, rings, size_m, res)
            for path in paths:
                _stroke(water, path, 2.5, size_m, res)
        protected_road = road and road not in ("footway", "path", "track", "steps")
        protected = building or pitch or air or rail or protected_road or bridge or elevated
        target = clip_excluded if protected else excluded
        road_area = road and (area == "yes" or (area != "no" and road == "pedestrian"))
        if building or pitch or bridge or elevated or (is_water and water_area) or air_area or road_area:
            _fill_rings(target, rings, size_m, res)
        if width:
            for path in paths:
                _stroke(target, path, width, size_m, res)
    # Union after drawing so overlapping water or trails can never erase protection.
    for i, protected in enumerate(clip_excluded):
        if protected:
            excluded[i] = 1
    return excluded, clip_excluded, water, soft


def _smooth_heights(values, n):
    for _ in range(2):
        rows = [(values[i - (i % n != 0)] + values[i] + values[i + (i % n != n - 1)]) / 3
                for i in range(n * n)]
        values = [(rows[i - n if i >= n else i] + rows[i] + rows[i + n if i < n * (n - 1) else i]) / 3
                  for i in range(n * n)]
    return values


def _disk(x, y, r, n):
    for row in range(max(0, math.ceil(y - r)), min(n, math.floor(y + r) + 1)):
        half = math.sqrt(max(0, r * r - (row - y) ** 2))
        for col in range(max(0, math.ceil(x - half)), min(n, math.floor(x + half) + 1)):
            yield row * n + col, math.hypot(col - x, row - y)


def extract_crowns(chm, exclusions, size_m, res, soft=None):
    n = res
    step = size_m / (n - 1)
    heights = _smooth_heights([0 if blocked else h for h, blocked in zip(chm, exclusions)], n)
    peaks = []
    plateau = {}
    stride = max(1, round(8 / step))
    for i, h in enumerate(heights):
        if exclusions[i] or i < n or i >= n * (n - 1) or i % n in (0, n - 1):
            continue
        if h >= 1.5 and chm[i] >= 1.5:
            around = (heights[i-1], heights[i+1], heights[i-n], heights[i+n],
                      heights[i-n-1], heights[i-n+1], heights[i+n-1], heights[i+n+1])
            if h < max(around):
                continue
            if h == min(around):
                # One deterministic sample per 8 m cell on flat canopy.
                cell = (i % n // stride, i // n // stride)
                candidate = (zlib.crc32(str(i).encode()), i)
                if cell not in plateau or candidate < plateau[cell]:
                    plateau[cell] = candidate
                continue
            if (chm[i] >= 5) == (h >= 5):
                peaks.append((h, i))
        elif soft and soft[i] and chm[i] < 1.5 and max(chm[i-1], chm[i+1], chm[i-n], chm[i+n]) >= 5:
            if zlib.crc32(str(i).encode()) % 23 == 0:
                peaks.append((1.5, i))
    peaks.extend((heights[i], i) for _, i in plateau.values() if (heights[i] >= 5) == (chm[i] >= 5))
    peaks.sort(key=lambda pair: (-pair[0], pair[1]))
    trees, shrubs = [], []
    buckets = {}
    covered = bytearray(n*n)
    shrub_covered = bytearray(n*n)

    def place(h, i, tree, fill):
        y, x = divmod(i, n)
        east, north = x * step, y * step
        bx, by = math.floor(east / 16), math.floor(north / 16)
        mask = covered if tree else shrub_covered
        if tree:
            radius = (max(3, min(9.5, 2.4 + .20*h)) if fill else
                      max(3, min(11, 2.6 + .22*h)))
            minimum, factor = 3.5, .55 if fill else .62
        else:
            h = min(h, 5 - 2**-21)  # Largest float32 below the tree threshold in GRPK.
            radius = min(4, max(1.3, .8 + .6*h))
            minimum, factor = 2.6, .72

        clearance = radius
        canopy = overlap = 0
        for j, dist in _disk(x, y, radius / step, n):
            if exclusions[j]:
                clearance = min(clearance, dist * step)
            elif chm[j] >= .5*h:
                canopy += 1
                overlap += mask[j]
        # An uncovered center can still duplicate much of a neighboring crown.
        if overlap > .10 * canopy:
            return
        if tree:
            if clearance < 1:
                return
            footprint = math.sqrt(canopy / math.pi) * step
            # Allow branches to overhang a path while keeping the trunk clear.
            clearance_cap = max(2.6, clearance)
            radius = max(2.8, min((radius + clearance_cap) / 2, footprint))

        for u in range(bx-1, bx+2):
            for v in range(by-1, by+2):
                for a, b, r, is_tree in buckets.get((u, v), ()):
                    spacing = max(minimum, factor * (radius+r)) if tree == is_tree else 2
                    if math.hypot(east-a, north-b) < spacing:
                        return

        assert not exclusions[i]
        seed = zlib.crc32(f"{x},{y},{round(h*10)},{int(tree)}".encode())
        (trees if tree else shrubs).append((x / (n - 1), y / (n - 1), h, radius, seed))
        buckets.setdefault((bx, by), []).append((east, north, radius, tree))
        for j, _ in _disk(x, y, (.90 if tree else .95) * radius / step, n):
            mask[j] = 1

    # Finish the tree pass first so all shrubs respect trunk clearance.
    for tree, records, mask, stride, limit in ((True, trees, covered, 3, 12000),
                                                (False, shrubs, shrub_covered, 4, 6000)):
        for h, i in peaks:
            if len(records) >= limit:
                break
            if (h >= 5) == tree and not mask[i]:
                place(h, i, tree, False)
        if len(records) >= limit:
            continue
        candidates = [i for y in range(0, n, stride) for i in range(y*n, y*n+n, stride)
                      if not exclusions[i] and not mask[i] and chm[i] >= 1.5 and (chm[i] >= 5) == tree]
        # Stable sort preserves ascending pixel index for equal heights.
        candidates.sort(key=chm.__getitem__, reverse=True)
        for i in candidates:
            if len(records) >= limit:
                break
            if not mask[i]:
                place(chm[i], i, tree, True)
    return trees, shrubs


def select_datum_anchors(chm, dem, exclusions, size_m, mask_res, dem_res, arena_rgba=None, soft=None):
    # Use DEM vertices so each stored elevation is an actual terrain sample.
    n = dem_res
    step = size_m / (n - 1)
    grid = 9
    cells = {}
    relaxed = {}
    for y in range(1, n - 1):
        for x in range(1, n - 1):
            mx, my = x * (mask_res - 1) / (n - 1), y * (mask_res - 1) / (n - 1)
            neighbors = (row*mask_res + col for row in (int(my), math.ceil(my))
                         for col in (int(mx), math.ceil(mx)))
            if arena_rgba is None:
                if any(exclusions[j] or chm[j] > .2 for j in neighbors):
                    continue
            else:
                neighbors = list(neighbors)
                if any(chm[j] > .2 or not (arena_rgba[4*j] == 216 or
                       (arena_rgba[4*j] in (0, 64) and soft is not None and soft[j] and not exclusions[j]))
                       for j in neighbors):
                    continue
                clearance = min(arena_rgba[4*j+1] for j in neighbors)*16/255-8
                if clearance < 2:
                    continue
            i = y * n + x
            slope = math.hypot(dem[i + 1] - dem[i - 1], dem[i + n] - dem[i - n]) / (2 * step)
            if slope >= .08:
                continue
            u, v = grid * x / (n - 1), grid * y / (n - 1)
            cell = (int(u), int(v))
            score = (u % 1 - .5) ** 2 + (v % 1 - .5) ** 2 + slope
            point = (x / (n - 1), y / (n - 1), dem[i])
            if arena_rgba is not None:
                road = arena_rgba[4*(round(my)*mask_res+round(mx))] == 216
                score = slope, -clearance, score
                cell = cell, road
                relaxed.setdefault(cell, []).append((score, point))
                if clearance < 4:
                    continue
            cells.setdefault(cell, []).append((score, point))
    if arena_rgba is not None:
        if sum(map(len, cells.values())) < 5:
            cells = relaxed
        # Interleave road and park cells so neither class consumes the budget.
        roads = [c for c in cells if c[1]]
        parks = [c for c in cells if not c[1]]
        order = [c for pair in zip(roads, parks) for c in pair]
        cells = {c: cells[c] for c in order + roads + parks}
    for options in cells.values():
        options.sort(reverse=True)
    anchors = []
    while cells and len(anchors) < 80:
        for cell in list(cells):
            options = cells[cell]
            anchors.append(options.pop()[1])
            if not options:
                del cells[cell]
            if len(anchors) == 80:
                break
    return anchors


def _supplement_tile_anchors(anchors, chm, dem, excluded, texture, size_m, n, d):
    """Keep clean arena anchors, then try flat open ground, then the least covered DEM vertices."""
    for point in select_datum_anchors(chm, dem, excluded, size_m, n, d):
        if point not in anchors:
            anchors.append(point)
            if len(anchors) == 5:
                return

    def rank(point):
        u, v, _ = point
        j = round(v*(n-1))*n + round(u*(n-1))
        separation = min(((u-a)**2+(v-b)**2 for a, b, _ in anchors),
                         default=-((u-.5)**2+(v-.5)**2))
        return excluded[j], chm[j], -texture[4*j+1], -separation

    candidates = [(x/(d-1), y/(d-1), dem[y*d+x]) for y in range(d) for x in range(d)]
    candidates = [point for point in candidates if point not in anchors]
    while candidates and len(anchors) < 5:
        best = min(candidates, key=rank)
        anchors.append(best)
        candidates.remove(best)


def _edt_line(values, np):
    # Lower envelope of parabolas, with the first integer won by each site.
    sites, starts = [], []
    for q, cost in enumerate(values):
        if cost == math.inf:
            continue
        while sites:
            p = sites[-1]
            start = math.ceil((cost + q*q - values[p] - p*p) / (2*(q-p)))
            if start > starts[-1]:
                break
            sites.pop()
            starts.pop()
        starts.append(start if sites else 0)
        sites.append(q)
    if not sites:
        return values
    if np is not None:
        x = np.arange(len(values))
        p = np.asarray(sites)[np.searchsorted(starts, x, side="right") - 1]
        return np.asarray(values)[p] + (x-p)**2
    result = []
    for p, a, b in zip(sites, starts, starts[1:] + [len(values)]):
        result.extend(values[p] + (x-p)**2 for x in range(a, min(b, len(values))))
    return result


def euclidean_distance(mask, n):
    """Flat distances in pixels to the nearest set sample, infinity for an empty mask."""
    if not any(mask):
        return [math.inf] * (n*n)
    try:
        from scipy.ndimage import distance_transform_edt
    except ImportError:
        try:
            import numpy as np
        except ImportError:
            np = None
    else:
        import numpy as np
        return distance_transform_edt(~np.asarray(mask, dtype=bool).reshape(n, n)).ravel()

    rows = [[0 if m else math.inf for m in mask[i:i+n]] for i in range(0, n*n, n)]
    for _ in range(2):
        rows = list(zip(*(_edt_line(line, np) for line in rows)))
    return [math.sqrt(d) for row in rows for d in row]


def building_sdf(footprint, n, step=1, boundary=None):
    """Signed meters to the opposite class. Samples on a known edge belong to both."""
    boundary = boundary or bytes(n*n)
    inside = euclidean_distance(bytearray(a or b for a, b in zip(footprint, boundary)), n)
    outside = euclidean_distance(bytearray(not a or b for a, b in zip(footprint, boundary)), n)
    return [(a-b)*step for a, b in zip(inside, outside)]


def smooth_road_dem(dem, d, corridor, n):
    """Project the street mask to DEM vertices and blend one symmetric 3x3 box pass."""
    result = list(dem)
    indices = [round(i*(n-1)/(d-1)) for i in range(d)]
    for y in range(1, d-1):
        for x in range(1, d-1):
            if corridor[indices[y]*n + indices[x]]:
                i = y*d+x
                mean = sum(dem[i+j+k] for j in (-d, 0, d) for k in (-1, 0, 1))/9
                result[i] = (dem[i] + mean)/2
    return result


def building_height(tags, seed):
    value = str(tags.get("height", "")).strip().lower()
    match = re.fullmatch(r"(\d+(?:\.\d+)?)\s*(m|meters?|metres?|ft|feet|foot|')?(?:\s*(\d+(?:\.\d+)?)\s*\")?", value)
    if match:
        number, unit, inches = match.groups()
        feet = unit in ("ft", "feet", "foot", "'")
        height = (float(number) + _number(inches)/12)*.3048 if feet else float(number)
        if math.isfinite(height) and height > 0 and (feet or not inches):
            return height
    levels = _number(tags.get("building:levels"))
    if levels > 0:
        return min(120, max(3.5, levels*3.3 + 1.2))
    return 7.5 + 5*seed/65535


def _edges(points):
    return zip(points, points[1:] + points[:1])


def simplify_ring(ring, size_m, tolerance=.35):
    """Clip to the arena and remove near-collinear vertices. Return open CCW ENU meters."""
    points = list(ring)
    half = size_m/2
    for axis in (0, 1):
        for sign in (-1, 1):
            clipped = []
            for a, b in _edges(points):
                da, db = sign*a[axis]-half, sign*b[axis]-half
                if da <= 0:
                    clipped.append(a)
                if da*db < 0:
                    t = da/(da-db)
                    clipped.append(tuple(x+t*(y-x) for x, y in zip(a, b)))
            points = clipped
    i = 0
    while len(points) >= 3 and i < len(points):
        a, b, c = points[i-1], points[i], points[(i+1) % len(points)]
        dx, dy = c[0]-a[0], c[1]-a[1]
        length = dx*dx + dy*dy
        t = ((b[0]-a[0])*dx + (b[1]-a[1])*dy)/length if length else 0
        if math.dist(b, (a[0]+dx*min(1, max(0, t)), a[1]+dy*min(1, max(0, t)))) <= tolerance:
            points.pop(i)
            i = max(0, i-1)
        else:
            i += 1
    area = sum(x*v-y*u for (x, y), (u, v) in _edges(points))
    if len(points) < 3 or abs(area) < .01:
        return []
    return points if area > 0 else points[::-1]


def _contains(points, x, y):
    inside = False
    for (u, a), (v, b) in _edges(points):
        if (min(u, v)-1e-6 <= x <= max(u, v)+1e-6 and min(a, b)-1e-6 <= y <= max(a, b)+1e-6
                and abs((x-u)*(b-a)-(y-a)*(v-u)) <= 1e-6 * math.hypot(v-u, b-a)):
            return True
        if (a > y) != (b > y) and x < u+(y-a)*(v-u)/(b-a):
            inside = not inside
    return inside


def _building_seed(points):
    area = cx = cy = 0
    for (x, y), (u, v) in _edges(points):
        cross = x*v-y*u
        area += cross
        cx += (x+u)*cross
        cy += (y+v)*cross
    cx, cy = cx/(3*area), cy/(3*area)
    return zlib.crc32(struct.pack("<ii", round(cx*100), round(cy*100))) & 65535


def extract_buildings(features, dem, d, size_m):
    """Convert (OSM tags, outer ENU ring) pairs to height, base, seed, vertices."""
    unique = {}
    for tags, ring in features:
        points = simplify_ring(ring, size_m)
        if not points:
            continue
        first = points.index(min(points))
        points = points[first:] + points[:first]
        part = tags.get("building:part") not in (None, "no")
        key = tuple((round(x, 3), round(y, 3)) for x, y in points)
        if key not in unique or part:
            unique[key] = (part, tags, points)
    parts = [p for part, _, p in unique.values() if part]
    records = []
    step = size_m/(d-1)
    for key in sorted(unique):
        part, tags, points = unique[key]
        xs, ys = zip(*points)
        left, right, bottom, top = min(xs)-1e-6, max(xs)+1e-6, min(ys)-1e-6, max(ys)+1e-6
        if not part and any(left <= p[0][0] <= right and bottom <= p[0][1] <= top
                            and all(_contains(points, x, y) for x, y in p) for p in parts):
            continue
        seed = _building_seed(points)

        def indices(coords):
            return range(max(0, math.ceil(min(coords)/step+(d-1)/2-1e-6)),
                         min(d, math.floor(max(coords)/step+(d-1)/2+1e-6)+1))

        samples = [dem[j*d+i] for j in indices(ys) for i in indices(xs)
                   if _contains(points, i*step-size_m/2, j*step-size_m/2)]
        if not samples:
            # Narrow footprints can fall entirely between DEM vertices.
            for x, y in points:
                u, v = (x+size_m/2)/step, (y+size_m/2)/step
                i, j = min(int(u), d-2), min(int(v), d-2)
                a, b = u-i, v-j
                k = j*d+i
                samples.append((1-b)*((1-a)*dem[k] + a*dem[k+1])
                               + b*((1-a)*dem[k+d] + a*dem[k+d+1]))
        records.append((building_height(tags, seed), min(samples)-1.5, seed, points))
    return records


def _extra_texture(chm, layers, n, size_m, soft=None):
    radius = 2*(n-1)/size_m
    reach = min(n-1, int(radius))
    offsets = [(x, y) for y in range(-reach, reach+1) for x in range(-reach, reach+1)
               if x*x + y*y <= radius*radius]
    try:
        import numpy as np
    except ImportError:
        peaks = [max(chm[(y+dy)*n+x+dx] for dx, dy in offsets if 0 <= x+dx < n and 0 <= y+dy < n)
                 for y in range(n) for x in range(n)]
        red = bytes(round(min(1, max(0, h/32))*255) for h in peaks)
    else:
        source = np.asarray(chm, dtype=float).reshape(n, n)
        peaks = source.copy()
        for dx, dy in offsets:
            dest = peaks[max(0, dy):min(n, n+dy), max(0, dx):min(n, n+dx)]
            src = source[max(0, -dy):min(n, n-dy), max(0, -dx):min(n, n-dx)]
            np.maximum(dest, src, out=dest)
        red = np.rint(np.clip(peaks/32, 0, 1)*255).astype("uint8").tobytes()
    texture = bytearray(4*n*n)
    texture[::4] = red
    texture[1::4] = layers["heights"]
    texture[2::4] = bytes(255 if b else 0 for b in layers["footprint"])
    if soft is not None:
        texture[3::4] = bytes(255 if b else 0 for b in soft)
    return bytes(texture)


_HIGHWAYS = "other motorway trunk primary secondary tertiary unclassified residential service living_street pedestrian footway path cycleway track steps bridleway".split()
_SURFACES = "unknown asphalt concrete paving_stones gravel dirt grass".split()
_LEAVES = "unknown broadleaved needleleaved mixed palm".split()


def _enum(names, value):
    return names.index(value) if value in names else 0


def _clip_paths(path, half):
    # Intersect each segment's parameter interval with both arena slabs.
    run = []
    for a, b in zip(path, path[1:]):
        if a == b:
            continue
        lo, hi = 0., 1.
        for x, y in zip(a, b):
            if x == y:
                if abs(x) > half:
                    hi = -1
            else:
                left, right = sorted(((-half-x)/(y-x), (half-x)/(y-x)))
                lo, hi = max(lo, left), min(hi, right)
        if lo < hi:
            def at(t):
                return tuple(max(-half, min(half, x+t*(y-x))) for x, y in zip(a, b))
            start = a if lo == 0 else at(lo)
            if not run:
                run = [start]
            run.append(b if hi == 1 else at(hi))
        if run and hi < 1:
            yield run
            run = []
    if run:
        yield run


def _distance_sq(p, a, b):
    dx, dy = b[0]-a[0], b[1]-a[1]
    x, y = p[0]-a[0], p[1]-a[1]
    length = dx*dx + dy*dy
    t = max(0, min(1, (x*dx+y*dy)/length)) if length else 0
    return (x-t*dx)**2 + (y-t*dy)**2


def _simplify_path(path):
    # Iterative Douglas-Peucker keeps the error bounded on long curves.
    keep = {0, len(path)-1}
    pending = [(0, len(path)-1)]
    while pending:
        i, j = pending.pop()
        if j <= i+1:
            continue
        distance, k = max((_distance_sq(path[k], path[i], path[j]), k) for k in range(i+1, j))
        if distance > .25**2:
            keep.add(k)
            pending.extend(((i, k), (k, j)))
    return [path[i] for i in sorted(keep)]


def _add_road(layers, path, tags, radius, major, trail, closed_area, size_m, way_id):
    road = tags["highway"]
    surface = _enum(_SURFACES, tags.get("surface"))
    try:
        lanes = max(0, min(16, int(tags["lanes"])))
    except (KeyError, ValueError, TypeError):
        lanes = 3 if road == "motorway" else 2 if road in (
            "trunk", "primary", "secondary", "tertiary", "residential") else int(road in ("service", "living_street"))
    sidewalk = _number(tags.get("sidewalk:width"))
    if tags.get("sidewalk") == "no":
        sidewalk = 0
    elif sidewalk <= 0:
        paved = surface in (1, 2, 3) or tags.get("surface") == "paved"
        sidewalk = 2.5 if paved and not trail and road not in ("motorway", "trunk") else 0
    oneway = tags.get("oneway") in ("yes", "1", "true", "-1")
    bridge = tags.get("bridge") not in (None, "no") or tags.get("man_made") == "bridge"
    flags = oneway | bridge << 1 | major << 2 | (sidewalk > 0) << 3 | closed_area << 4
    if not trail and not closed_area:
        # Count arms on original vertices, before clipping invents endpoints or simplification drops junctions.
        pts = [p for i, p in enumerate(path) if not i or p != path[i-1]]
        if len(pts) < 2:
            return
        closed = len(pts) >= 3 and pts[0] == pts[-1]
        for i, (x, y) in enumerate(pts[:-1] if closed else pts):
            if max(abs(x), abs(y)) > size_m/2:
                continue
            arms = 2 if closed or 0 < i < len(pts)-1 else 1
            group = layers["endpoints"].setdefault((round(x/1.5), round(y/1.5)), {})
            if way_id in group:
                px, py, previous = group[way_id]
                x, y = min((px, py), (x, y))
                arms = max(arms, previous)
            group[way_id] = (x, y, arms)
    for run in _clip_paths(path, size_m/2):
        points = _simplify_path(run)
        if len(points) == 2 and points[0] == points[1]:
            continue
        for i in range(0, len(points)-1, 65534):
            layers["roads"].append((_enum(_HIGHWAYS, road), lanes, flags, surface,
                                    2*radius, sidewalk, points[i:i+65535]))


def _crosswalks(elements, lat, lon, size_m, roads, endpoints, project_fn=None):
    candidates = []
    for e in elements:
        highway = e.get("tags", {}).get("highway")
        if e.get("type") == "node" and highway in ("crossing", "traffic_signals"):
            p = project_fn(e["lat"], e["lon"]) if project_fn else wgs84_to_enu(e["lat"], e["lon"], lat, lon)
            if max(map(abs, p)) <= size_m/2:
                candidates.append((p, 1 if highway == "crossing" else 2, 0))
    for group in endpoints.values():
        degree = sum(arms for _, _, arms in group.values())
        if len(group) >= 2 and degree >= 3:
            points = sorted((x, y) for x, y, _ in group.values())
            center = tuple(math.fsum(axis)/len(points) for axis in zip(*points))
            candidates.append((center, 0, min(255, degree)))
    if not candidates:
        return []
    segments = [(a, b) for *_, points in roads for a, b in zip(points, points[1:]) if a != b]
    # Index each segment in every 16 m cell within 16 m of its bounding box.
    nearby = {}
    for a, b in segments:
        x0, x1 = sorted((math.floor(a[0]/16), math.floor(b[0]/16)))
        y0, y1 = sorted((math.floor(a[1]/16), math.floor(b[1]/16)))
        if (x1-x0+3)*(y1-y0+3) > 8192:
            # Avoid an oversized grid for long diagonal segments in unusually large packs.
            nearby.clear()
            break
        for j in range(y0-1, y1+2):
            for i in range(x0-1, x1+2):
                nearby.setdefault((i, j), []).append((a, b))
    records = []
    for p, kind, degree in sorted(candidates):
        if any(kind == c[4] and math.dist(p, c[:2]) <= 3 for c in records):
            continue
        dx, dy = 1., 0.
        if segments:
            local = nearby.get((math.floor(p[0]/16), math.floor(p[1]/16)))
            nearest = min(local, key=lambda pair: _distance_sq(p, *pair)) if local else None
            if nearest is None or _distance_sq(p, *nearest) > 16**2:
                nearest = min(segments, key=lambda pair: _distance_sq(p, *pair))
            a, b = nearest
            length = math.dist(a, b)
            dx, dy = (b[0]-a[0])/length, (b[1]-a[1])/length
        records.append((*p, dx, dy, kind, degree, 0))
    return records


def infer_biome(lat, lon):
    # coastal_sf, temperate, mediterranean, desert, alpine, tropical
    return 0 if 36 <= lat <= 39 and -124 <= lon <= -121 else 1


def _plant_metadata(elements, lat, lon, size_m, trees, shrubs, project_fn=None):
    biome = infer_biome(lat, lon)
    nodes = {}
    for e in elements:
        tags = e.get("tags", {})
        if e.get("type") != "node" or tags.get("natural") != "tree":
            continue
        x, y = project_fn(e["lat"], e["lon"]) if project_fn else wgs84_to_enu(e["lat"], e["lon"], lat, lon)
        name = next((tags[k].strip() for k in ("species", "genus", "species:en") if tags.get(k, "").strip()), "")
        name = name.encode()[:120].decode(errors="ignore")
        nodes.setdefault((math.floor(x/8), math.floor(y/8)), []).append(
            (x, y, name, _enum(_LEAVES, tags.get("leaf_type"))))

    def match(crown):
        u, v, _, radius, _ = crown
        x, y = (u-.5)*size_m, (v-.5)*size_m
        r = max(6, radius*1.5)
        best = (math.inf, "", 0)
        for j in range(math.floor((y-r)/8), math.floor((y+r)/8)+1):
            for i in range(math.floor((x-r)/8), math.floor((x+r)/8)+1):
                for a, b, name, leaf in nodes.get((i, j), ()):
                    distance = math.hypot(a-x, b-y)
                    if distance <= r:
                        best = min(best, (distance, name, leaf))
        return best[1:]

    matches = [match(c) for c in trees + shrubs]
    species = sorted({name for name, _ in matches if name})[:65534]
    indices = {name: i for i, name in enumerate(species)}
    records = [(biome, leaf, indices.get(name, 65535)) for name, leaf in matches]
    return dict(default_biome=biome, species_table=species, tree_meta=records[:len(trees)], shrub_meta=records[len(trees):])


def rasterize_arena(chm, elements, lat, lon, size_m, n, extra=None, project_fn=None):
    """RGBA rows follow v1, starting at southwest, columns east and rows north."""
    layers = {k: bytearray(n*n) for k in ("footprint", "edge", "road", "street", "path", "line")}
    layers["features"] = []
    if extra is not None:
        layers.update(heights=bytearray(n*n), roads=[], endpoints={})
    masks = _rasterize_osm_layers(elements, lat, lon, size_m, n, layers, project_fn)
    excluded, _, water, soft = masks
    buildings, edge = layers["footprint"], layers["edge"]
    road, street = layers["road"], layers["street"]

    def neighbors(i):
        return (j for j in (i-1, i+1, i-n, i+n) if 0 <= j < n*n and abs(j%n-i%n) <= 1)

    # Discard internal seams where a part edge lies inside the building union.
    for i, on_edge in enumerate(edge):
        if on_edge and buildings[i] and all(buildings[j] for j in neighbors(i)):
            edge[i] = 0
    sdf = building_sdf(buildings, n, size_m/(n-1), edge)
    texture = bytearray(4*n*n)
    corridor = bytearray(n*n)
    for i, distance in enumerate(sdf):
        surface = 64 if chm[i] >= 2.5 else 0
        cue = 0
        if layers["path"][i]:
            surface = 128
        if street[i] or 0 <= distance <= 1.8:
            surface = 176
        if road[i]:
            surface = 216
            cue = layers["line"][i]
        if water[i]:
            surface, cue = 255, 0
        corridor[i] = (street[i] or road[i]) and not water[i] and distance > 0
        if surface >= 128 or distance <= 0:
            excluded[i] = 1
        texture[4*i] = surface
        texture[4*i+1] = round((max(-8, min(8, distance))+8)*255/16)
        texture[4*i+2] = cue
        texture[4*i+3] = round(min(1, max(0, chm[i]/32))*255)
    if extra is not None:
        roads = sorted(layers["roads"])
        extra.update(arena_extra_rgba=_extra_texture(chm, layers, n, size_m, soft),
                     roads=roads, crosswalks=_crosswalks(elements, lat, lon, size_m, roads, layers["endpoints"], project_fn))
    return bytes(texture), corridor, layers["features"], masks


def build_greenery_data(chm, dem, osm_features, center_lat, center_lon, size_m, mask_res, dem_res,
                        arena=False, *, legacy_arena=None, project_fn=None):
    """Build pack records. An optional project_fn(lat, lon) returns local east and north metres."""
    n = mask_res
    if len(chm) != n*n or len(dem) != dem_res*dem_res:
        raise ValueError("CHM or DEM dimensions do not match resolution")
    extra = {}
    if arena or legacy_arena is not None:
        texture, _, features, masks = legacy_arena or rasterize_arena(
            chm, osm_features, center_lat, center_lon, size_m, n, extra, project_fn)
        extra.update(arena_rgba=texture, arena_flags=14 if arena else 1, sdf_range_m=8.,
                     arena_version=3 if arena else 2, buildings=extract_buildings(features, dem, dem_res, size_m))
    else:
        masks = _rasterize_osm_layers(osm_features, center_lat, center_lon, size_m, n, project_fn=project_fn)
    excluded, clip_excluded, water, soft = masks
    trees, shrubs = extract_crowns(chm, excluded, size_m, n, soft)
    anchors = select_datum_anchors(chm, dem, excluded, size_m, n, dem_res, texture if arena else None, soft)
    preferred = len(anchors)
    if arena and project_fn is not None and preferred < 5:
        _supplement_tile_anchors(anchors, chm, dem, excluded, texture, size_m, n, dem_res)
    if arena:
        extra.update(_plant_metadata(osm_features, center_lat, center_lon, size_m, trees, shrubs, project_fn))
    step = size_m / (n - 1)
    mask = bytearray(b"\0\0\0\xff" * (n*n))
    canopy = bytes(255 if h >= 2 else 0 for h in chm)
    # Dilate each row with byte-wide shifts, then OR its span into adjacent rows.
    reach = min(n - 1, math.ceil(3.5 / step))
    rows = [int.from_bytes(canopy[i:i+n], "little") for i in range(0, len(canopy), n)]
    spans = [0] * n
    limit = (1 << (8*n)) - 1
    for dy in range(reach + 1):
        half = math.isqrt(reach*reach - dy*dy)
        for y, row in enumerate(rows):
            span = row
            for dx in range(1, half+1):
                span |= (row << (8*dx)) | (row >> (8*dx))
            if y >= dy:
                spans[y-dy] |= span
            if y + dy < n:
                spans[y+dy] |= span
    red = b"".join((row & limit).to_bytes(n, "little") for row in spans)
    for i, h in enumerate(chm):
        if not clip_excluded[i]:
            mask[4*i] = red[i]
        if excluded[i]:
            mask[4*i+1] = 128
        else:
            if 1.5 <= h < 5:
                mask[4*i+1] = 255
            if soft[i] and h < 2:
                mask[4*i+2] = 255
    for u, v, _, radius, _ in trees:
        x = round(u * (n - 1))
        y = round(v * (n - 1))
        r = max(2, min(6, .55 * radius)) / step
        for i, distance in _disk(x, y, r, n):
            mask[4*i+3] = min(mask[4*i+3], round(140 + 115 * distance / r))
    tree_area = sum(h >= 5 and not blocked for h, blocked in zip(chm, excluded)) * step**2
    stats = dict(trees=len(trees), shrubs=len(shrubs), anchors=len(anchors),
                 tree_cover_ratio=sum(math.pi*r*r for _, _, _, r, _ in trees) / tree_area if tree_area else 0,
                 avg_tree_radius_m=sum(r for _, _, _, r, _ in trees) / len(trees) if trees else 0,
                 excluded_pixels=sum(excluded), clip_excluded_pixels=sum(clip_excluded),
                 clip_only_pixels=sum(1 for e, c in zip(excluded, clip_excluded) if e and not c),
                 water_pixels=sum(water), soft_pixels=sum(soft))
    if arena:
        roads = sum(texture[4*(round(v*(n-1))*n+round(u*(n-1)))] == 216 for u, v, _ in anchors[:preferred])
        stats.update(roads=len(extra["roads"]), crosswalks=len(extra["crosswalks"]), species=len(extra["species_table"]),
                     anchor_road_count=roads, anchor_park_count=preferred-roads, anchor_other_count=len(anchors)-preferred)
    return dict(mask=bytes(mask), dem=dem, anchors=anchors, trees=trees, shrubs=shrubs,
                stats=stats, water=water, exclusions=excluded, clip_excluded=clip_excluded, chm=chm,
                center_lat=center_lat, center_lon=center_lon, size_m=size_m, mask_res=n, dem_res=dem_res, **extra)


# Little-endian GRPK. Header: magic, version, lat/lon, side meters, mask/DEM resolutions,
# DEM min/max, anchor/tree/shrub counts, raw/compressed byte lengths. Raw DEFLATE body:
# mask RGBA8 (southwest first, east then north), DEM uint16 normalized to min/max,
# anchors (u,v,height), trees then shrubs (u,v,height,radius,seed).
# v2/v3 append ARN2/ARN3, building count, flags, SDF range; then arena RGBA8 and
# buildings (height,base,seed,vertex count + ENU float pairs). Flag bit 0 = smoothed DEM.
# v3 then appends in flag order: bit 1 extra RGBA8 (2m max CHM/32, roof height/128,
# footprint, A = OSM soft ground including canopy: 255 inside, 0 outside),
# bit 2 RDS3 + road/crosswalk counts, roads then crossings,
# bit 3 BIO3 + default biome, reserved zero, species/tree/shrub counts, uint16-length
# UTF-8 species names, then tree and shrub metadata in crown order.
_HEADER = struct.Struct("<4sIddfIIffIIIII")
_ANCHOR = struct.Struct("<fff")
_CROWN = struct.Struct("<ffffI")
_ARENA = struct.Struct("<4sIIf")
_BUILDING = struct.Struct("<ffHH")  # height, base, style seed, vertex count
_VERTEX = struct.Struct("<ff")  # east, north in meters from pack center, CCW, no repeated endpoint


_ROADS = struct.Struct("<4sII")
# Class, lanes, flags (oneway, bridge, major, sidewalk, area), surface, count,
# width and sidewalk width in meters; followed by count ENU float pairs.
_ROAD = struct.Struct("<BBBBHff")
_CROSSING = struct.Struct("<ffffBBH")  # ENU, unit direction, kind, degree, flags
_BIO = struct.Struct("<4sBBHII")
_META = struct.Struct("<BBH")  # biome, leaf type, species index (0xffff unknown)


def encode_pack(pack):
    dem = pack["dem"]
    low, high = min(dem), max(dem)
    scale = 65535 / (high - low) if high > low else 0
    raw = bytearray(pack["mask"])
    raw += struct.pack(f"<{len(dem)}H", *(round((h - low) * scale) for h in dem))
    for key, record in (("anchors", _ANCHOR), ("trees", _CROWN), ("shrubs", _CROWN)):
        for point in pack[key]:
            raw += record.pack(*point)
    version = 1
    if "arena_rgba" in pack:
        flags = pack.get("arena_flags", 0)
        version = 2
        sections = (2*("arena_extra_rgba" in pack) | 4*("roads" in pack) | 8*("tree_meta" in pack))
        if sections:
            if pack.get("arena_version") == 2:
                flags &= 1
            else:
                version, flags = 3, sections
        if len(pack["arena_rgba"]) != 4*pack["mask_res"]**2:
            raise ValueError("bad arena texture size")
        raw += _ARENA.pack(b"ARN3" if version == 3 else b"ARN2", len(pack["buildings"]), flags, pack["sdf_range_m"])
        raw += pack["arena_rgba"]
        for height, base, seed, vertices in pack["buildings"]:
            if not 3 <= len(vertices) <= 65535:
                raise ValueError("bad arena vertex count")
            raw += _BUILDING.pack(height, base, seed, len(vertices))
            for point in vertices:
                raw += _VERTEX.pack(*point)
    if version == 3:
        if flags & 2:
            if len(pack["arena_extra_rgba"]) != len(pack["arena_rgba"]):
                raise ValueError("bad extra arena texture size")
            raw += pack["arena_extra_rgba"]
        if flags & 4:
            raw += _ROADS.pack(b"RDS3", len(pack["roads"]), len(pack["crosswalks"]))
            for road, lanes, bits, surface, width, sidewalk, points in pack["roads"]:
                if not 2 <= len(points) <= 65535:
                    raise ValueError("bad road point count")
                raw += _ROAD.pack(road, lanes, bits, surface, len(points), width, sidewalk)
                for point in points:
                    raw += _VERTEX.pack(*point)
            for crossing in pack["crosswalks"]:
                raw += _CROSSING.pack(*crossing)
        if flags & 8:
            species = pack["species_table"]
            if len(species) > 65534 or any(len(pack[k+"_meta"]) != len(pack[k+"s"]) for k in ("tree", "shrub")):
                raise ValueError("bad BIO3 counts")
            raw += _BIO.pack(b"BIO3", pack["default_biome"], 0, len(species), len(pack["trees"]), len(pack["shrubs"]))
            for name in species:
                encoded = name.encode()
                if not 1 <= len(encoded) <= 120:
                    raise ValueError("bad species name length")
                raw += struct.pack("<H", len(encoded)) + encoded
            for key in ("tree_meta", "shrub_meta"):
                for meta in pack[key]:
                    raw += _META.pack(*meta)
    compressor = zlib.compressobj(level=9, method=zlib.DEFLATED, wbits=-15)
    payload = compressor.compress(raw) + compressor.flush()
    return _HEADER.pack(b"GRPK", version, pack["center_lat"], pack["center_lon"], pack["size_m"],
                        pack["mask_res"], pack["dem_res"], low, high, len(pack["anchors"]),
                        len(pack["trees"]), len(pack["shrubs"]), len(raw), len(payload)) + payload


def decode_pack(data):
    if len(data) < _HEADER.size:
        raise ValueError("truncated GRPK header")
    (magic, version, lat, lon, size, n, d, low, high, na, nt, ns, raw_len, compressed) = _HEADER.unpack_from(data)
    if magic != b"GRPK" or version not in (1, 2, 3):
        raise ValueError("unsupported GRPK format")
    expected = 4*n*n + 2*d*d + _ANCHOR.size*na + _CROWN.size*(nt + ns)
    if version >= 2:
        expected += _ARENA.size + 4*n*n
    if version == 3 and not (abs(lat) <= 90 and abs(lon) <= 180 and 0 < size < math.inf
                             and -math.inf < low <= high < math.inf):
        raise ValueError("invalid arena region or DEM range")
    if (n < 2 or d < 2 or compressed != len(data) - _HEADER.size or raw_len < expected
            or (version == 1 and raw_len != expected)):
        raise ValueError("inconsistent GRPK sizes")
    stream = zlib.decompressobj(-15)
    raw = stream.decompress(data[_HEADER.size:], raw_len + 1)
    if len(raw) != raw_len or not stream.eof or stream.unused_data:
        raise ValueError("bad GRPK deflate stream")
    offset = 4*n*n
    dem = [low + q * (high - low) / 65535 for q, in struct.iter_unpack("<H", raw[offset:offset+2*d*d])]
    result = dict(center_lat=lat, center_lon=lon, size_m=size, mask_res=n, dem_res=d,
                  dem_min_m=low, dem_max_m=high, uncompressed_size=raw_len, compressed_size=compressed,
                  mask=raw[:offset], dem=dem, stats=dict(trees=nt, shrubs=ns, anchors=na))
    offset += 2*d*d
    for key, record, count in (("anchors", _ANCHOR, na), ("trees", _CROWN, nt), ("shrubs", _CROWN, ns)):
        end = offset + record.size*count
        result[key] = list(record.iter_unpack(raw[offset:end]))
        if version == 3:
            epsilon = (high-low)/65535
            for u, v, h, *rest in result[key]:
                if not (0 <= u <= 1 and 0 <= v <= 1 and math.isfinite(h)):
                    raise ValueError("invalid arena point")
                if rest and not (h > 0 and 0 < rest[0] < math.inf):
                    raise ValueError("invalid crown dimensions")
                if not rest and not low-epsilon <= h <= high+epsilon:
                    raise ValueError("invalid anchor elevation")
        offset = end
    if version >= 2:
        magic, count, flags, span = _ARENA.unpack_from(raw, offset)
        if magic != (b"ARN2" if version == 2 else b"ARN3") or span != 8 or (version == 3 and flags & ~15):
            raise ValueError("bad arena header")
        offset += _ARENA.size
        result.update(arena_flags=flags, sdf_range_m=span, arena_rgba=raw[offset:expected], buildings=[])
        offset = expected
        for _ in range(count):
            if offset + _BUILDING.size > raw_len:
                raise ValueError("truncated arena building")
            height, base, seed, nv = _BUILDING.unpack_from(raw, offset)
            offset += _BUILDING.size
            end = offset + nv*_VERTEX.size
            if nv < 3 or end > raw_len or (version == 3 and not (height > 0 and math.isfinite(base+height))):
                raise ValueError("bad arena vertex count")
            vertices = list(_VERTEX.iter_unpack(raw[offset:end]))
            if version == 3 and any(not (abs(x) <= size/2 and abs(y) <= size/2) for x, y in vertices):
                raise ValueError("bad arena footprint")
            result["buildings"].append((height, base, seed, vertices))
            offset = end
    if version == 3:
        result["arena_version"] = 3

        def take(length):
            nonlocal offset
            if offset + length > raw_len:
                raise ValueError("truncated arena section")
            offset += length
            return raw[offset-length:offset]

        def read(record):
            return record.unpack(take(record.size))

        if flags & 2:
            result["arena_extra_rgba"] = take(4*n*n)
        if flags & 4:
            magic, nr, nc = read(_ROADS)
            if magic != b"RDS3":
                raise ValueError("bad road header")
            result["roads"] = []
            for _ in range(nr):
                road, lanes, bits, surface, count, width, sidewalk = read(_ROAD)
                if (count < 2 or road >= len(_HIGHWAYS) or lanes > 16 or bits & ~31 or surface >= len(_SURFACES)
                        or not (0 < width < math.inf and 0 <= sidewalk < math.inf)):
                    raise ValueError("bad road record")
                points = list(_VERTEX.iter_unpack(take(count*_VERTEX.size)))
                if any(not (abs(x) <= size/2 and abs(y) <= size/2) for x, y in points):
                    raise ValueError("bad road position")
                result["roads"].append((road, lanes, bits, surface, width, sidewalk, points))
            result["crosswalks"] = list(_CROSSING.iter_unpack(take(nc*_CROSSING.size)))
            for x, y, dx, dy, kind, _, _ in result["crosswalks"]:
                if not (abs(x) <= size/2 and abs(y) <= size/2 and abs(math.hypot(dx, dy)-1) <= .001 and kind <= 2):
                    raise ValueError("bad crosswalk")
        if flags & 8:
            magic, biome, reserved, count, trees, shrubs = read(_BIO)
            if magic != b"BIO3" or biome > 5 or reserved or count > 65534 or (trees, shrubs) != (nt, ns):
                raise ValueError("bad biome header")
            result.update(default_biome=biome, species_table=[])
            for _ in range(count):
                length, = struct.unpack("<H", take(2))
                if not 1 <= length <= 120:
                    raise ValueError("bad species name length")
                result["species_table"].append(take(length).decode())
            for key, total in (("tree_meta", nt), ("shrub_meta", ns)):
                records = list(_META.iter_unpack(take(total*_META.size)))
                if any(b > 5 or leaf > 4 or (idx != 65535 and idx >= count) for b, leaf, idx in records):
                    raise ValueError("bad plant metadata")
                result[key] = records
    if offset != raw_len:
        raise ValueError("unexpected GRPK trailing bytes")
    return result


# Seven rows of five bits per glyph, encoded top to bottom.
_FONT = dict(zip("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789.,:-/+ ",
    ("0e11111f111111","1e11111e11111e","0f10101010100f","1e11111111111e","1f10101e10101f",
     "1f10101e101010","0f10101711110f","1111111f111111","0e04040404040e","0702020212120c",
     "11121418141211","1010101010101f","111b1515111111","11191513111111","0e11111111110e",
     "1e11111e101010","0e11111115120d","1e11111e141211","0f10100e01011e","1f040404040404",
     "1111111111110e","11111111110a04","1111111515150a","11110a040a1111","11110a04040404",
     "1f01020408101f","0e11131519110e","040c040404040e","0e11010204081f","1e01010e01011e",
     "02060a121f0202","1f10101e01011e","0e10101e11110e","1f010204080808","0e11110e11110e",
     "0e11110f01010e","00000000000606","00000000060408","00040000040000","0000001f000000",
     "01010204081010","0004041f040400","00000000000000")))


def render_preview_png(pack, compressed_size=None):
    width = 1024
    image = bytearray(width * width * 3)
    n, d, size = pack["mask_res"], pack["dem_res"], pack["size_m"]
    dem, mask, chm = pack["dem"], pack["mask"], pack["chm"]
    water, excluded, clip_excluded = pack["water"], pack["exclusions"], pack["clip_excluded"]
    if compressed_size is None:
        compressed_size = len(encode_pack(pack)) - _HEADER.size
    colors = [b"\x2c\x89\xd3", b"\xde\x66\x5b", b"\x9c\xbf\x83", b"\x2d\x67\x43",
              b"\x62\xf5\x50", b"\xc0\xb9\x48", b"\xff\xd5\x30", b"\xff\x9a\x26"]
    outline = b"\x15\x26\x21"
    shade = []
    for y in range(d):
        for x in range(d):
            i = y*d + x
            dx = (dem[i + (x < d-1)] - dem[i - (x > 0)]) * (d-1) / (2*size)
            dy = (dem[i + d*(y < d-1)] - dem[i - d*(y > 0)]) * (d-1) / (2*size)
            light = (.5*dx - .5*dy + math.sqrt(.5)) / math.sqrt(1 + dx*dx + dy*dy)
            shade.append(round(139 + 66 * light))
    mx = [round(x*(n-1)/(width-1)) for x in range(width)]
    dxs = [round(x*(d-1)/(width-1)) for x in range(width)]
    # Payload rows start at the south edge. PNG scanlines start at the north edge.
    for y in range(width):
        sy = width - 1 - y
        for x in range(width):
            i = mx[sy]*n + mx[x]
            value = shade[dxs[sy]*d + dxs[x]]
            if clip_excluded[i]:
                rgb = colors[1]
            elif water[i]:
                rgb = colors[0]
            elif excluded[i]:
                rgb = colors[7]
            elif mask[4*i]:
                alpha = min(.88, .28 + chm[i]/40)
                rgb = bytes(round(value + (c - value)*alpha) for c in colors[3])
            elif mask[4*i+2]:
                rgb = bytes(((value+126)//2, (value+205)//2, (value+104)//2))
            else:
                rgb = bytes((value, value, value))
            offset = 3*(y*width + x)
            image[offset:offset+3] = rgb

    def rect(x, y, w, h, color):
        left, right = max(0, x), min(width, x+w)
        if left >= right:
            return
        for row in range(max(0, y), min(width, y+h)):
            start = 3*(row*width + left)
            image[start:start + 3*(right-left)] = color * (right-left)

    def label(x, y, text, color=b"\xf5\xf8\xf4"):
        for char in text:
            for row, bits in enumerate(bytes.fromhex(_FONT[char])):
                for col in range(5):
                    if bits & (16 >> col):
                        rect(x + 2*col, y + 2*row, 2, 2, color)
            x += 12

    for key, color in (("shrubs", colors[5]), ("trees", colors[4]), ("anchors", colors[6])):
        for point in pack[key]:
            x, y = round(point[0]*(width-1)), round((1-point[1])*(width-1))
            anchor = key == "anchors"
            radius = 7 if anchor else max(2, min(12, round(point[3]*(width-1)/size*.65)))
            for i, distance in _disk(x, y, radius, width):
                if anchor and distance < 3:
                    continue
                image[3*i:3*i+3] = outline if distance > radius-1 or (anchor and distance < 4) else color
            if anchor:
                for t, c in ((3, outline), (1, color)):
                    rect(x-9, y-t//2, 19, t, c)
                    rect(x-t//2, y-9, t, 19, c)
    rect(0, 930, width, 94, outline)
    label(18, 942, f"GREENERY   {pack['center_lat']:.6f}, {pack['center_lon']:.6f}   {size:.0f} M   {compressed_size/1024:.1f} KB")
    label(18, 969, f"DEM {min(dem):.1f} TO {max(dem):.1f} M   TREES {len(pack['trees'])}   SHRUBS {len(pack['shrubs'])}   ANCHORS {len(pack['anchors'])}")
    for j, name in enumerate(("WATER", "NO CLIP", "LAWN", "CANOPY", "TREE", "SHRUB", "ANCHOR", "CLIP ONLY")):
        x = 18 + j*124
        rect(x, 996, 14, 14, colors[j])
        label(x+21, 996, name)

    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

    rows = b"".join(b"\0" + image[i:i+3*width] for i in range(0, len(image), 3*width))
    header = struct.pack(">IIBBBBB", width, width, 8, 2, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b"")


def _write_pack(pack, out, preview, verify):
    data = encode_pack(pack)
    decoded = decode_pack(data)
    n = pack["mask_res"]
    for key in ("trees", "shrubs"):
        for u, v, *_ in decoded[key]:
            if pack["exclusions"][round(v*(n-1))*n + round(u*(n-1))]:
                raise ValueError(f"{key} center inside an exclusion")
    if verify:
        if decoded["mask"] != pack["mask"]:
            raise ValueError("mask round-trip failed")
        for key, record in (("anchors", _ANCHOR), ("trees", _CROWN), ("shrubs", _CROWN)):
            if decoded[key] != [record.unpack(record.pack(*point)) for point in pack[key]]:
                raise ValueError(f"{key} round-trip failed")
        if pack.get("arena_version") == 3:
            for key in ("arena_extra_rgba", "species_table", "default_biome", "tree_meta", "shrub_meta", "arena_flags"):
                if decoded[key] != pack[key]:
                    raise ValueError(f"{key} round-trip failed")
            for expected, actual in zip(pack["roads"], decoded["roads"], strict=True):
                points = expected[-1]
                header = _ROAD.unpack(_ROAD.pack(*expected[:4], len(points), *expected[4:6]))
                if actual[:6] != header[:4]+header[5:] or actual[6] != [_VERTEX.unpack(_VERTEX.pack(*v)) for v in points]:
                    raise ValueError("arena road round-trip failed")
            if decoded["crosswalks"] != [_CROSSING.unpack(_CROSSING.pack(*c)) for c in pack["crosswalks"]]:
                raise ValueError("arena crosswalk round-trip failed")
        if "arena_rgba" in pack:
            if decoded["arena_rgba"] != pack["arena_rgba"]:
                raise ValueError("arena texture round-trip failed")
            for expected, actual in zip(pack["buildings"], decoded["buildings"], strict=True):
                height, base, seed, vertices = expected
                header = _BUILDING.unpack(_BUILDING.pack(height, base, seed, len(vertices)))
                if actual[:3] != header[:3] or actual[3] != [_VERTEX.unpack(_VERTEX.pack(*v)) for v in vertices]:
                    raise ValueError("arena building round-trip failed")
        dem = pack["dem"]
        tolerance = (max(dem) - min(dem))/65535 + max(1, max(map(abs, dem))) * 1e-7
        if any(abs(a-b) > tolerance for a, b in zip(dem, decoded["dem"], strict=True)):
            raise ValueError("DEM round-trip failed")
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_bytes(data)
    if preview:
        preview.parent.mkdir(parents=True, exist_ok=True)
        preview.write_bytes(render_preview_png(pack, decoded["compressed_size"]))
    sizes = {key: decoded[key] for key in ("compressed_size", "uncompressed_size")}
    print(json.dumps(dict(pack["stats"], **sizes, excluded_centers=0)))
    return sizes


def _write_meta(paths):
    assets = Path(__file__).resolve().parents[1] / "src/GoogleEarthViewer/Assets"
    used = set()
    existing = set(assets.rglob("*.meta"))
    metas = [Path(str(path) + ".meta") for path in paths]
    existing.update(meta for meta in metas if meta.exists())
    for meta in existing:
        with meta.open(encoding="utf-8-sig") as stream:
            for line in stream:
                if line.startswith("guid:"):
                    used.add(line[5:].strip().lower())
                    break
    for path, meta in zip(paths, metas):
        if meta.exists():
            continue
        guid = uuid.uuid4().hex
        while guid in used:
            guid = uuid.uuid4().hex
        used.add(guid)
        importer = "folderAsset: yes\nDefaultImporter" if path.is_dir() else "TextScriptImporter"
        with meta.open("x", encoding="utf-8") as stream:
            stream.write(f"fileFormatVersion: 2\nguid: {guid}\n{importer}:\n"
                         "  externalObjects: {}\n  userData:\n  assetBundleName:\n  assetBundleVariant:\n")


def _tile_pairs(value):
    numbers = [int(part) for part in re.split("[,;]", value)]
    if len(numbers) % 2 or any(not 0 <= v < 65536 for v in numbers):
        raise ValueError("expected z16 tile pairs X,Y in range 0..65535")
    return list(zip(numbers[::2], numbers[1::2]))


def _build_tiles(args):
    if args.tile:
        pairs = _tile_pairs(args.tile)
        if len(pairs) != 1:
            raise ValueError("--tile expects a single X,Y pair")
        center = pairs[0]
    else:
        center = latlon_to_tile(args.lat, args.lon)
    if args.grid is not None and not re.fullmatch(r"\d+[xX]\d+", args.grid):
        raise ValueError("--grid expects WxH")
    width, height = map(int, (args.grid or "1x1").lower().split("x"))
    x, y = center
    left, top = x-width//2, y-height//2
    if min(width, height) < 1 or min(left, top) < 0 or max(left+width, top+height) > 65536:
        raise ValueError("grid must be positive and fit within zoom 16")
    tiles = [(i, j) for j in range(top, top+height) for i in range(left, left+width)]
    if args.extra_tiles is not None:
        tiles = list(dict.fromkeys(tiles + _tile_pairs(args.extra_tiles)))
    batch = bool(args.grid or args.extra_tiles)
    folder = args.out if batch else args.out.parent
    outputs = [folder / f"z16_{i}_{j}.bytes" if batch else args.out for i, j in tiles]
    manifest = args.manifest or (folder / "z16_manifest.json" if batch else None)
    paths = outputs + ([manifest] if manifest else [])
    targets = paths + ([args.preview] if args.preview else [])
    if any(path.suffix.lower() == ".meta" for path in targets):
        raise ValueError("output paths cannot overwrite Unity metadata")
    if len({path.resolve() for path in targets}) != len(targets):
        raise ValueError("pack, manifest and preview paths must be distinct")
    osm = _fetch_osm_tiles(tiles, 16, 50) if batch else fetch_osm_tile(*center)
    entries = []
    for (tx, ty), out in zip(tiles, outputs):
        lat, lon = tile_center_latlon(tx, ty)
        east, north = tile_ground_size_m(tx, ty)

        def project(lat, lon):
            return mercator_to_tile_local(*lonlat_to_mercator(lon, lat), tx, ty, east)

        chm = fetch_chm_tile(tx, ty, args.mask_res)
        dem = fetch_dem_tile(tx, ty, args.dem_res)
        pack = build_greenery_data(chm, dem, osm, lat, lon, east, args.mask_res, args.dem_res,
                                   arena=True, project_fn=project)
        sizes = _write_pack(pack, out, args.preview if (tx, ty) == center else None, args.verify)
        entries.append(dict(x=tx, y=ty, filename=out.name, center_lat=lat, center_lon=lon,
                            mercator_bounds=tile_mercator_bounds(tx, ty), wgs84_bounds=tile_wgs84_bounds(tx, ty),
                            size_east_m=east, size_north_m=north, mask_res=args.mask_res, dem_res=args.dem_res,
                            stats=pack["stats"], **sizes))
    if manifest:
        document = dict(zoom=16, center_tile=center, grid=[width, height], tiles=entries)
        manifest.parent.mkdir(parents=True, exist_ok=True)
        manifest.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8")
    if args.write_meta:
        _write_meta([folder.resolve(), *paths])


def main(argv=None):
    parser = argparse.ArgumentParser(description="Build a GRPK greenery pack where USGS 3DEP terrain is available.")
    parser.add_argument("--lat", type=float)
    parser.add_argument("--lon", type=float)
    parser.add_argument("--tile-z16", action="store_true", help="Build a zoom-16 GRPK v3 tile")
    parser.add_argument("--tile", metavar="X,Y", help="Tile coordinates instead of --lat and --lon")
    parser.add_argument("--grid", metavar="WxH", help="Write a centered grid into the --out directory")
    parser.add_argument("--extra-tiles", metavar="X,Y;X,Y", help="Include additional tiles in the batch")
    parser.add_argument("--manifest", type=Path, help="Override the batch z16_manifest.json path")
    parser.add_argument("--write-meta", action="store_true", help="Create missing Unity asset metadata")
    parser.add_argument("--size-m", type=float, default=1024)
    parser.add_argument("--mask-res", type=int)
    parser.add_argument("--dem-res", type=int)
    parser.add_argument("--out", type=Path, required=True)
    arena = parser.add_mutually_exclusive_group()
    arena.add_argument("--arena", action="store_true", help="Emit GRPK v3 with raw terrain and arena metadata")
    arena.add_argument("--arena-v2", action="store_true", help="Emit legacy GRPK v2 with smoothed roads")
    parser.add_argument("--preview", type=Path)
    parser.add_argument("--verify", action="store_true", help="Check decoded records and DEM quantization")
    args = parser.parse_args(argv)
    if not args.tile_z16 and any((args.tile, args.grid, args.extra_tiles, args.manifest, args.write_meta)):
        parser.error("tile options require --tile-z16")
    if args.tile_z16 and args.arena_v2:
        parser.error("--tile-z16 requires GRPK v3")
    if args.tile is not None:
        if args.lat is not None or args.lon is not None or not args.tile:
            parser.error("choose either --tile X,Y or --lat and --lon")
    elif args.lat is None or args.lon is None:
        parser.error("--lat and --lon are required unless using --tile")
    else:
        valid_lat = -90 <= args.lat <= 90 if args.tile_z16 else -85 < args.lat < 85
        if not valid_lat or not -180 <= args.lon <= 180:
            parser.error("invalid geographic coordinates for Web Mercator")
    if args.mask_res is None:
        args.mask_res = 512 if args.tile_z16 else 1024
    if args.dem_res is None:
        args.dem_res = 129 if args.tile_z16 else 257
    if not math.isfinite(args.size_m) or args.size_m <= 0 or min(args.mask_res, args.dem_res) < 2:
        parser.error("size must be positive and resolutions must be at least 2")
    if args.preview and args.out.resolve() == args.preview.resolve():
        parser.error("choose different paths for pack and preview")
    if args.tile_z16:
        try:
            return _build_tiles(args)
        except (OSError, ValueError, RuntimeError) as error:
            parser.error(str(error))
    area = args.lat, args.lon, args.size_m
    try:
        chm = fetch_chm(*area, args.mask_res)
        dem = fetch_dem(*area, args.dem_res)
        osm = fetch_osm(*area)
    except (OSError, ValueError, RuntimeError) as error:
        parser.error(str(error))
    legacy = None
    if args.arena_v2:
        legacy = rasterize_arena(chm, osm, *area, args.mask_res)
        dem = smooth_road_dem(dem, args.dem_res, legacy[1], args.mask_res)
    pack = build_greenery_data(chm, dem, osm, *area, args.mask_res, args.dem_res, arena=args.arena, legacy_arena=legacy)
    _write_pack(pack, args.out, args.preview, args.verify)


if __name__ == "__main__":
    main()
