#!/usr/bin/env python3
"""Build the Viewer's AFLG v1 foliage library with NumPy and Pillow."""
from __future__ import annotations

import argparse
from dataclasses import dataclass
import hashlib
from pathlib import Path
import re
import struct
import sys
import zlib

import json
import math
import random
import urllib.request

import numpy as np
from PIL import Image, ImageDraw

REPO = Path(__file__).resolve().parents[1]
ASSETS = REPO / "src/GoogleEarthViewer/Assets"
LIBRARY = ASSETS / "Resources/ArenaFoliage"
MESHES = LIBRARY / "Meshes"
TEXTURES = LIBRARY / "Textures"
MANIFEST = LIBRARY / "foliage_manifest.json"
LICENSES = REPO / "docs/ASSET_LICENSES_FOLIAGE.md"


@dataclass(frozen=True)
class Species:
    id: str
    name: str
    kind: str
    height: float
    radius: float
    cutoff: float
    bark: str = ""
    bark_author: str = ""


SPECIES = (
    Species("cypress_coast", "Monterey Cypress", "tree", 12, 6.2, .40, "japanese_cedar_bark", "Charlotte Baglioni"),
    Species("eucalyptus_coast", "Blue Gum Eucalyptus", "tree", 20, 5.6, .40, "bark_bluegum", "Dimitrios Savva"),
    Species("broadleaf_coast", "Coast Live Oak", "tree", 12, 5.8, .40, "jolcham_oak_bark_01", "Charlotte Baglioni"),
    Species("broadleaf_street", "London Plane / Ficus street tree", "tree", 8.5, 3.6, .42, "bark_platanus", "Dimitrios Savva"),
    Species("conifer_pine", "Monterey Pine", "tree", 18, 5.4, .36, "pine_bark", "Dimitrios Savva"),
    Species("conifer_fir", "Douglas Fir", "tree", 22, 4.6, .36, "bark_brown_02", "Rob Tuytel"),
    Species("desert_quiver", "Desert Quiver Tree", "tree", 6, 2.6, .40, "tree_bark_03", "Rob Tuytel"),
    Species("shrub_coast_a", "Coastal Coyote Brush / Ceanothus", "shrub", 1.6, 1.1, .42),
    Species("shrub_coast_b", "Low Coastal Shrub", "shrub", .75, .65, .42),
    Species("shrub_arid", "Coastal Sage / Chaparral Bush", "shrub", .95, .75, .42),
    Species("fern_coast", "Western Sword Fern", "fern", .55, .65, .40),
    Species("grass_lawn", "Park Lawn Grass Tuft", "grass", .18, .22, .38),
    Species("grass_wild", "Wild Coastal Bunchgrass Tuft", "grass", .36, .26, .38),
    Species("tropical_broadleaf", "Tropical Broadleaf Plant", "shrub", 1.2, .95, .42),
)


def leaf_path(s):
    return TEXTURES / (s.id + ("_leaf_atlas.png" if s.kind == "tree" else "_leaf_rgba.png"))


def dilation_indices(alpha, radius=32):
    """Nearest opaque texel within a pixel radius, without a SciPy dependency."""
    mask = alpha >= 128
    h, w = mask.shape
    x = np.arange(w, dtype=np.int32)
    left = np.maximum.accumulate(np.where(mask, x, -w-radius-1), axis=1)
    right = np.minimum.accumulate(np.where(mask, x, 2*w+radius+1)[:, ::-1], axis=1)[:, ::-1]
    near = np.where(x-left < right-x, left, right)
    d2 = (near-x)**2
    best = np.full((h, w), radius**2+1, dtype=np.int32)
    iy, ix = np.indices(mask.shape, dtype=np.int32)
    for dy in range(-min(radius, h-1), min(radius, h-1)+1):
        src = slice(max(0, dy), min(h, h+dy))
        dst = slice(max(0, -dy), min(h, h-dy))
        distance = d2[src] + dy*dy
        y, col = np.nonzero(distance < best[dst])
        best[dst][y, col] = distance[y, col]
        iy[dst][y, col] = y + src.start
        ix[dst][y, col] = near[src][y, col]
    return iy, ix


# Base pigment, length, width, taper exponent, lateral bend in leaf lengths.
_LEAVES = {
    "cypress_coast": ((47, 77, 44), 80, 21, .44, .07),
    "eucalyptus_coast": ((67, 94, 77), 108, 19, .76, .19),
    "broadleaf_coast": ((55, 83, 42), 72, 37, .58, .09),
    "broadleaf_street": ((63, 94, 49), 77, 41, .85, .08),
    "conifer_pine": ((45, 73, 39), 108, 10, .35, .06),
    "conifer_fir": ((47, 77, 53), 75, 14, .32, .05),
    "desert_quiver": ((68, 97, 58), 94, 24, .74, .09),
    "shrub_coast_a": ((58, 84, 42), 66, 32, .52, .08),
    "shrub_coast_b": ((68, 94, 55), 77, 24, .67, .13),
    "shrub_arid": ((85, 98, 79), 66, 27, .42, .07),
    "fern_coast": ((52, 89, 42), 76, 20, .72, .1),
    "grass_lawn": ((62, 95, 42), 176, 9, .4, .11),
    "grass_wild": ((86, 102, 52), 221, 8, .38, .18),
    "tropical_broadleaf": ((45, 82, 47), 85, 48, .59, .1),
}


def _sprays(s, rng):
    """Separate shoots so each twig and its leaves occlude earlier layers."""
    if s.kind == "grass":
        for row in range(8):
            blades = []
            for i in range(30):
                x = 42 + i*14.5 + rng.uniform(-10, 10)
                y = rng.uniform(478, 496) if row == 0 else rng.uniform(435, 488) - row*27
                blades.append((x, y, -math.pi/2 + rng.uniform(-.46, .46), rng.uniform(.66, 1.29)))
            yield [], blades
        return

    phase = rng.random()*math.tau
    for i in range(13):
        angle = phase + i*2.4 + rng.uniform(-.08, .08)
        dx, dy = math.cos(angle), math.sin(angle)
        reach = rng.uniform(174, 206) / (dx**4+dy**4)**.25
        bow = rng.uniform(-32, 32)
        stem, blades = [(256, 256)], []
        for j in range(9):
            t = .04 + j*.11
            offset = bow*math.sin(t*math.pi)
            x, y = 256 + t*reach*dx-offset*dy, 256 + t*reach*dy+offset*dx
            stem.append((x, y))
            for sign in (-1, 1):
                spread = rng.uniform(.52, 1.3)
                if s.kind == "fern":
                    spread = 1.28 - .5*t
                elif s.id == "desert_quiver":
                    spread = rng.uniform(.12, 1.05)
                elif s.id == "conifer_pine":
                    spread *= .7
                length = rng.uniform(.78, 1.2) * (1.18-.42*t)
                blades.append((x, y, angle+sign*spread, length))
        blades.append((x, y, angle, .72))
        yield stem, blades

    # Start behind the junction so the tapered leaves overlap the center.
    blades = []
    for i in range(8):
        angle = phase + i*math.tau/8
        blades.append((256 - 6*math.cos(angle), 256 - 6*math.sin(angle), angle, rng.uniform(.78, 1.2)))
    yield [], blades


def _leaf_tile(s, seed, density):
    rng = random.Random(seed)
    base, length, width, taper, bend = _LEAVES[s.id]
    tile = Image.new("RGBA", (512, 512), (*base, 0))
    relief = Image.new("F", tile.size)
    for index, (stem, blades) in enumerate(_sprays(s, rng)):
        depth = index*.52
        if stem:
            ImageDraw.Draw(tile).line(stem, fill=(62, 47, 29, 255), width=5)
            ImageDraw.Draw(relief).line(stem, fill=depth+.5, width=5)
        pixels, heights = np.array(tile), np.array(relief)
        for x, y, a, scale in blades:
            u, v = math.cos(a), math.sin(a)
            size = length * scale
            half = width * rng.uniform(.39, .61) * density
            curve = rng.uniform(-bend, bend) * size
            margin = abs(curve) + half + 1
            x0, y0 = max(14, int(min(x, x+size*u)-margin)), max(14, int(min(y, y+size*v)-margin))
            x1, y1 = min(498, int(max(x, x+size*u)+margin)), min(498, int(max(y, y+size*v)+margin))
            yy, xx = np.ogrid[y0:y1, x0:x1]
            along = ((xx-x)*u + (yy-y)*v) / size
            mid = 4*curve*along*(1-along)
            across = (yy-y)*u - (xx-x)*v - mid
            t = np.clip(along, 0, 1)
            profile = np.sin(np.pi*t)**taper
            if s.kind == "grass" or s.id == "desert_quiver":
                profile = (1-t)**.62
            elif s.id == "cypress_coast":
                profile *= .84 + .16*np.cos(t*48)
            elif s.id == "broadleaf_street":
                profile *= .93 + .07*np.cos(t*25)
            side = across / (half*profile + .01)
            inside = (along > 0) & (along < 1) & (abs(side) < 1)
            lateral = side[inside]
            vein = np.exp(-1.4*across[inside]**2)
            cup = 1-lateral**2
            ribs = np.maximum(0, np.cos(44*t[inside]-5*abs(lateral)))**8 if width >= 24 else 0
            light = rng.uniform(.69, 1.13) + .013*index + .11*lateral + .16*vein + .09*ribs
            pigment = np.array(base) + [rng.uniform(-6, 6), 0, rng.uniform(-5, 5)]
            patch = pixels[y0:y1, x0:x1]
            patch[inside, :3] = light[:, None]*pigment
            patch[inside, 3] = 255
            heights[y0:y1, x0:x1][inside] = depth + 1.6*cup + .85*vein + .24*ribs
        tile, relief = Image.fromarray(pixels), Image.fromarray(heights)
    return pixels, heights


def _leaf_atlas(s):
    atlas = Image.new("RGBA", (1024, 1024))
    normals = Image.new("RGB", atlas.size)
    for i in range(4):
        density = 1.
        for _ in range(5):
            card, relief = _leaf_tile(s, f"{s.id}/{i}", density)
            coverage = (card[..., 3] >= 128).mean()
            if .55 <= coverage <= .72:
                break
            density *= (.63/coverage)**1.8
        origin = (512*(i % 2), 512*(i // 2))
        indices = dilation_indices(card[..., 3])
        card[..., :3] = card[indices][..., :3]
        atlas.paste(Image.fromarray(card), origin)
        dy, dx = np.gradient(relief)
        # Image rows run down, OpenGL tangent Y runs up.
        normal = np.stack((-dx, dy, np.ones_like(dx)), axis=-1)
        normal /= np.linalg.norm(normal, axis=-1, keepdims=True)
        rgb = (127.5+127.5*normal).round().astype(np.uint8)
        normals.paste(Image.fromarray(rgb[indices]), origin)
    atlas.save(leaf_path(s))
    normals.resize((512, 512), Image.Resampling.LANCZOS).save(
        TEXTURES / f"{s.id}_leaf_norm.jpg", quality=88)
    with Image.open(leaf_path(s)) as saved:
        opaque = np.array(saved.getchannel("A")) >= 128
        cells = opaque.reshape(2, 512, 2, 512)
        if opaque.sum() != cells[:, 14:-14, :, 14:-14].sum() or not .4 <= opaque.mean() <= .85:
            raise ValueError(f"{s.id}: invalid atlas padding or coverage {opaque.mean():.1%}")
        print(f"{s.id} leaf coverage {opaque.mean():.1%}", flush=True)


def _bark_maps(asset):
    from io import BytesIO

    cache = Path("/tmp/liftoff_polyhaven_bark_cache")
    cache.mkdir(parents=True, exist_ok=True)

    def fetch(url, suffix, decode):
        path = cache / f"{asset}_{suffix}"
        if path.exists():
            return decode(path.read_bytes())
        request = urllib.request.Request(url, headers={"User-Agent": "LiftoffEarth-FoliageBuilder/1.0"})
        with urllib.request.urlopen(request, timeout=12) as response:
            raw = response.read()
        result = decode(raw)
        path.write_bytes(raw)
        return result

    def jpeg(raw):
        with Image.open(BytesIO(raw)) as img:
            if img.format != "JPEG" or min(img.size) < 512 or max(img.size) > 4096:
                raise ValueError(f"{asset}: expected JPEG with each dimension between 512 and 4096 pixels")
            return img.convert("RGB").resize((512, 512), Image.Resampling.LANCZOS)

    api = "https://api.polyhaven.com"
    files = fetch(f"{api}/files/{asset}", "files.json", json.loads)
    maps = {}
    for key, suffix in (("Diffuse", "diff"), ("nor_gl", "norm")):
        url = files[key]["1k"]["jpg"]["url"]
        maps[suffix] = fetch(url, key+".jpg", jpeg)
    return maps


def installed_bark(s):
    for suffix in ("diff", "norm"):
        path = TEXTURES / f"{s.id}_bark_{suffix}.jpg"
        try:
            with Image.open(path) as img:
                if img.size != (512, 512) or img.info.get("comment") != f"Poly Haven: {s.bark}".encode():
                    return False
                img.load()
        except OSError:
            return False
    return True


def generate_textures(species):
    errors = []
    species = list(species)
    for s in species:
        _leaf_atlas(s)
    for asset in sorted({s.bark for s in species if s.bark}):
        try:
            maps = _bark_maps(asset)
        except (OSError, KeyError, ValueError, TypeError) as exc:
            errors.append(f"Poly Haven {asset}: {exc}")
            continue
        for s in species:
            if s.bark == asset:
                for suffix, img in maps.items():
                    img.save(TEXTURES / f"{s.id}_bark_{suffix}.jpg", quality=88,
                             comment=f"Poly Haven: {asset}".encode())
    return errors


# Mesh coordinates are Unity metres, +Y up. Each part is a regular grid of
# rings (wood) or rows (leaf strips), with one seam vertex per bark ring.
_UP = np.array([0., 1., 0.])


def _unit(v):
    return v / np.maximum(np.linalg.norm(v, axis=-1, keepdims=True), 1e-10)


def _radial(angle):
    return np.stack((np.cos(angle), np.zeros_like(angle), np.sin(angle)), axis=-1)


def _part(slot, p, n, t, uv, color):
    count, rows, cols, _ = p.shape
    base = np.arange(count * rows * cols).reshape(count, rows, cols)[:, :-1, :-1, None]
    faces = (base + [0, 1, cols, cols, 1, cols + 1]).reshape(-1, 3)
    t = _unit(t - n * (t * n).sum(-1, keepdims=True))
    tangent = np.concatenate((t, np.ones_like(t[..., :1])), axis=-1)
    return slot, [a.reshape(-1, a.shape[-1]) for a in (p, n, tangent, uv, color)], faces


def _wood(path, start, end, sides, trunk=False):
    axis = _unit(np.gradient(path, axis=1))
    if trunk:
        axis[:, 0] = _UP
    # Use one reference per limb, so the cross-section cannot flip mid-bend.
    ref = np.eye(3)[np.abs(axis.mean(1)).argmin(1)][:, None]
    x = _unit(np.cross(ref, axis))
    z = np.cross(axis, x)
    a = np.linspace(0, 2 * np.pi, sides + 1)[:, None]
    n = x[:, :, None] * np.cos(a) + z[:, :, None] * np.sin(a)
    t = np.cross(axis[:, :, None], n)
    u = np.linspace(0, 1, path.shape[1])[None, :, None, None]
    r = np.asarray(start).reshape(-1, 1, 1, 1) * (1 - u) + np.asarray(end).reshape(-1, 1, 1, 1) * u
    if trunk:
        r = r * (1 + np.exp(-14 * u) * (.72 + .24 * np.cos(5 * a)))
    p = path[:, :, None] + r * n
    uv = np.empty_like(p[..., :2])
    uv[..., 0] = a[:, 0] / (2 * np.pi) * max(1, round(float(np.mean(start)) * 5))
    uv[..., 1] = np.linalg.norm(np.diff(path, axis=1, prepend=path[:, :1]), axis=-1).cumsum(1)[..., None] / 1.4
    color = np.zeros_like(p[..., [0, 1, 2, 0]])
    color[..., 3] = .58 + .27 * u[..., 0]
    return _part(0, p, n, t, uv, color)


def _skeleton(s, low, rng):
    h, r = s.height, s.radius
    fir, pine = s.id == 'conifer_fir', s.id == 'conifer_pine'
    wind, fork = s.id == 'cypress_coast', s.id == 'desert_quiver'
    street = s.id == 'broadleaf_street'
    length = .36 if fork else .57 if wind else .94 if pine or fir else .78
    girth = 1.28 * h * (.064 if fork else .032 if wind else .014 if pine or fir else .024)

    def trunk(y):
        u = y / length
        lean = (.42 * u ** 1.5 if wind else .16 * np.sin(4 * u) if pine else .045 * u)
        return _radial(.3) * lean[:, None] * r + _UP * (y * h)[:, None] + _radial(1.6) * (.04 * r * np.sin(6*u))[:, None]

    parts = [_wood(trunk(np.linspace(0, length, 7 if low else 12))[None],
                   girth, .22 * girth, 6 if low else 10, True)]
    if fork:
        tips = trunk(np.array([length]))
        angles = np.array([.4])
        for level in range(4):
            bases = tips.repeat(2, axis=0)
            angles = angles.repeat(2) + np.tile([-1, 1], len(angles)) * (1.57 if not level else 1.04)
            reach = r * (.36 - .05 * level) * rng.uniform(.75, 1.18, (len(bases), 1))
            tips = bases + _radial(angles) * reach + _UP * h * rng.uniform(.108, .15, (len(bases), 1))
            u = np.linspace(0, 1, 3 if low else 5)[:, None]
            curve = bases[:, None] + (tips - bases)[:, None] * u + _radial(angles)[:, None] * reach[:, None] * u * (1-u) * .58
            width = girth * .67 ** (level+1)
            parts.append(_wood(curve, width, width * .63, 3 if low else 5))
        return parts, tips, _radial(angles)

    if fir or pine:
        tier = np.repeat(np.arange(6), 4)
        y = (.17 if fir else .32) + tier * (.143 if fir else .114) + rng.uniform(-.025, .025, 24)
        angles = tier * 1.33 + np.arange(24) * np.pi / 2 + rng.uniform(-.32, .32, 24)
        reach = (1.07 - y if fir else np.sqrt(1 - y) * rng.uniform(.6, 1.2, 24))
        rise = .055 if fir else .032
    else:
        y = np.linspace(.20 if wind else .44 if street else .25, length * .96, 12)
        angles = np.arange(12) * 2.4 + rng.uniform(-.4, .4, 12)
        reach = rng.uniform(.55, .87, 12) * (1 - .55 * (y / length) ** 4)
        rise = (.78 - y if wind else .21 if street else .18)
    bases = trunk(y)
    out = _radial(angles)
    tips = bases + out * (r * reach[:, None]) + _UP * np.broadcast_to(h * rise, y.shape)[:, None]
    if wind:
        tips[:, 0] += .34 * r
    u = np.linspace(0, 1, 3 if low else 5)[:, None]
    arch = -.24 if fir else .11 if pine else -.32 if wind else .23
    path = bases[:, None] + (tips - bases)[:, None] * u + _UP * (arch * r * u * (1-u))
    width = girth * (.78 - .66*y)
    parts.append(_wood(path, width, width * .28, 3 if low else 5))
    rep = 1 if fir or pine else 2
    angles = angles.repeat(rep) + np.resize([-.87, .87], 24)
    bases = path[:, path.shape[1] // 2].repeat(rep, axis=0)
    twigs = bases + _radial(angles) * r * (.21 if fir else .32) + _UP * h * (.045 if pine or fir else .12)
    u = np.linspace(0, 1, 2 if low else 4)[:, None]
    path = bases[:, None] + (twigs - bases)[:, None] * u + _UP * (.13 * r * u * (1-u))
    parts.append(_wood(path, width.repeat(rep) * .44, girth * .05, 3 if low else 4))
    return parts, np.vstack((tips, twigs)), np.vstack((out, _radial(angles)))


def _foliage(s, low, rng, lobes=None, axes=None):
    tree, shrub = s.kind == 'tree', s.kind == 'shrub'
    fern = s.kind == 'fern'
    h, r = s.height, s.radius
    if tree:
        count, steps = (56 if low else 200), 2
    elif shrub:
        count, steps = (48 if low else 96), 3
    elif fern:
        count, steps = (12, 5) if low else (16, 10)
    else:
        count, steps = (14, 4) if low else (20, 5)
    angle = np.arange(count) * 2.39996 + rng.uniform(-.36, .36, count)
    out = _radial(angle)
    side = np.cross(_UP, out)
    u = np.linspace(0, 1, steps+1)[None, :, None, None]
    v = np.array([-.5, .5])[:, None]
    rand = lambda lo, hi: rng.uniform(lo, hi, (count, 1))
    if tree:
        layer, ids = np.divmod(np.arange(count), len(lobes))
        center = lobes[ids]
        axis = axes[ids]
        crown = lobes.mean(0)
        size = np.full((count, 1), r * (1.48 if low else 1.))
        offset = out * rand(.04, .26) + _UP * rand(-.12, .22)
        if s.id == 'cypress_coast':
            offset[:, 0] += .13
            offset[:, 1:2] = rand(-.06, .06)
            # Fill the wind-swept crown between forks with small puffs.
            cap = (ids + layer) % 4 == 2
            center[cap] = .3 * center[cap] + .7 * (_radial(.3) * (.51 * r) + _UP * (.78 * h))
        elif s.id == 'eucalyptus_coast':
            # Trace hanging sprays from the tips, bending out then down.
            drop = layer[:, None] / (3 if low else 5)
            offset = .42 * offset + axis * (.24 * np.sin(2.3 * drop)) - _UP * (.80 * drop)
        elif s.id == 'conifer_fir':
            taper = 1.22 - .88 * center[:, 1:2] / h
            offset = (offset + axis * rand(-.16, .16)) * taper
            size *= taper
        elif s.id == 'conifer_pine':
            offset = offset * [1, .55, 1] + axis * rand(-.09, .18)
        elif s.id == 'desert_quiver':
            offset = .36 * offset + .05 * _UP
            size *= .62
        else:
            offset += .12 * _UP
        puff = center + r * offset
        # Symmetric 45-degree tilts around the outward axis give an orthogonal pair.
        n_out = _unit(.55 * _unit(offset) + .45 * _unit(puff - crown))
        tilt = _unit(np.cross(n_out, rng.normal(size=n_out.shape)))
        planes = np.stack((n_out + tilt, n_out - tilt), axis=1) / np.sqrt(2)
        assert np.allclose((planes[:, 0] * planes[:, 1]).sum(-1), 0)
        assert ((planes * n_out[:, None]).sum(-1) > 0).all()
        plane = planes.reshape(-1, 3)
        count *= 2
        center = center.repeat(2, axis=0)
        length = size.repeat(2, axis=0) * rand(.18, .30)
        width = length * rand(.85, 1.15)
        lateral = _unit(np.cross(rng.normal(size=plane.shape), plane))
        along = np.cross(plane, lateral)
        cup = rand(.14, .18)
        # Anchor the middle row of both rounded cards at the same puff.
        base = puff.repeat(2, axis=0) - plane * cup * length
        mid = base[:, None, None] + (along * length)[:, None, None] * (u - .5)
        mid += (plane * cup * length)[:, None, None] * 4 * u * (1 - u)
        lateral = lateral[:, None, None]
    else:
        radius = rand(.03, .65 if shrub else .44)
        base = out * radius * r
        crown = _UP * h * .41
        center = base + crown
        lift = rand(.6, 1.) * (1.12 - radius * .65)
        reach = rand(.31, .83)
        sag = .36
        width = r * rand(.32, .61)
        if fern:
            reach, sag = rand(.52, 1.), .83
        elif s.id == 'grass_lawn':
            width *= .74
            reach, sag = rand(.23, .66), .26
        elif s.id == 'grass_wild':
            width *= .63
            reach, sag = rand(.18, .87), .54
        elif s.id == 'shrub_arid':
            width *= .72
            reach, sag = rand(.49, .97), .2
        elif s.id == 'shrub_coast_b':
            lift *= 1.24 - radius
            sag = .59
        elif s.id == 'tropical_broadleaf':
            width *= 1.5
            sag = .74
        mid = base[:, None, None] + out[:, None, None] * (r * reach[:, None, None] * u ** 1.65)
        mid += _UP * h * lift[:, None, None] * u * (1.45 - sag * u)
        width *= 1.32 if low else 1
        # Keep basal rows on the ground.
        roll = rand(-.54, .54)[:, None, None] * u
        lateral = _unit(side[:, None, None] + _UP * roll)
    p = mid + lateral * width[:, None, None] * v
    if not tree:
        p[..., 1] = np.maximum(0, p[..., 1])
    card_n = _unit(np.cross(lateral, np.gradient(p, axis=1)))
    local = _unit(p - center[:, None, None])
    outer = _unit(p - crown)
    radial = _unit(.55 * local + .45 * outer)
    card_n[(card_n * radial).sum(-1) < 0] *= -1
    n = _unit(.12 * card_n + .88 * radial + .15 * _UP)
    uv = np.empty_like(p[..., :2])
    uv[..., 0] = [0, 1]
    uv[..., 1] = u[..., 0]
    tile = rng.integers(0, 4, count)
    if tree:
        tile[1::2] = (tile[::2] + rng.integers(1, 4, count // 2)) % 4
    uv = (uv * .996 + .002 + np.stack((tile % 2, tile // 2), axis=1)[:, None, None]) * .5
    color = np.empty_like(p[..., [0, 1, 2, 0]])
    color[..., 1] = .25 + .75 * u[..., 0]
    color[..., 2] = .35 + .65 * (.48 * u[..., 0] + .52 * rand(0, 1)[:, None])
    dist = np.linalg.norm(p - crown, axis=-1)
    color[..., 3] = .28 + .72 * np.minimum(1, dist / np.percentile(dist, 87))
    return _part(1, p, n, lateral, uv, color)


def _model(s, reference=None):
    low = reference is not None
    rng = np.random.default_rng(zlib.crc32(s.id.encode()))
    if s.bark:
        parts, tips, axes = _skeleton(s, low, rng)
        parts.append(_foliage(s, low, rng, tips, axes))
    else:
        parts = [_foliage(s, low, rng)]
    groups = {}
    offset = 0
    for slot, arrays, faces in parts:
        groups.setdefault(slot, []).append(faces + offset)
        offset += len(arrays[0])
    p, n, t, uv, c = [np.vstack(a) for a in zip(*(part[1] for part in parts))]
    target = reference[0][0] if low else p * ([2*s.radius, s.height, 2*s.radius] / np.ptp(p, axis=0))
    # Fit puff centers, never stretch the cards out of square during bounds matching.
    anchor = p.copy()
    if s.bark:
        leaves = slice(-len(parts[-1][1][0]), None)
        cards = anchor[leaves].reshape(-1, 6, 3)
        cards[:] = cards[:, 2:4].mean(axis=1, keepdims=True)
    delta = p - anchor
    scale = np.ones_like(p)
    for sign in (-1, 1):
        mask = sign * anchor > 0
        bound = sign * (sign * target).max(0)
        limits = np.divide(bound - delta, anchor, where=mask, out=np.full_like(p, np.inf))
        scale = np.where(mask, limits.min(0), scale)
    p = anchor * scale + delta
    if s.bark:
        scale[leaves] = 1
    p[:, 1] -= p[:, 1].min()
    n = _unit(n / scale)
    t[:, :3] = _unit(t[:, :3] * scale)
    c[:, 0] = (p[:, 1] / s.height) ** 1.6
    arrays = [a.astype('<f4') for a in (p, n, t, uv)] + [np.rint(255*c).astype('u1')]
    return arrays, {slot: np.vstack(g) for slot, g in groups.items()}


def _billboard(mesh):
    p = mesh[0][0]
    lo, hi = p.min(0), p.max(0)
    center = (lo + hi) / 2
    radius = 1.02 * np.linalg.norm(p - center, axis=1).max()
    uv = np.array([[0, 0], [1, 0], [1, 1], [0, 1]], '<f4')
    corners = lo + (hi-lo) * uv[:, [0, 1, 0]]
    tangent = np.tile(np.r_[(hi-lo)/2, radius], (4, 1)).astype('<f4')
    colors = np.array([[0, 0, 128, 255]]*2 + [[200, 0, 128, 255]]*2, 'u1')
    return [corners, np.tile(center, (4, 1)), tangent, uv, colors], {2: np.array([[0, 1, 2], [2, 3, 0]])}


def _write_lod(file, mesh):
    arrays, groups = mesh
    raw = b''.join(a.tobytes() for a in arrays)
    for slot, faces in groups.items():
        assert faces.min() >= 0 and faces.max() < len(arrays[0]) < 65536
        raw += struct.pack('<BBi', slot, 0, faces.size) + faces.astype('<u2').tobytes()
    compressor = zlib.compressobj(6, wbits=-15)
    data = compressor.compress(raw) + compressor.flush()
    file.write(struct.pack('<4i', len(groups), len(arrays[0]), len(data), len(raw)))
    file.write(data)
    return sum(map(len, groups.values()))


def _view(ix, iy):
    a, b = ix * 2/7 - 1, iy * 2/7 - 1
    tx, tz = (a+b)/2, (a-b)/2
    return _unit(np.array([tx, max(0, 1-abs(tx)-abs(tz)), tz]))


def _surface(s):
    maps = {1: np.asarray(Image.open(leaf_path(s)).convert('RGBA'))}
    if s.bark:
        maps[0] = np.asarray(Image.open(TEXTURES / f'{s.id}_bark_diff.jpg').convert('RGBA'))
    return maps


def _raster(mesh, maps, cutoff, center, radius, direction, size):
    (p, n, _, uv, c), groups = mesh
    ref = _UP if direction[1] < .999 else [0, 0, -1]
    right = _unit(np.cross(ref, direction))
    up = np.cross(direction, right)
    screen = (p - center) @ np.stack([right, -up, direction]).astype('f').T
    screen[:, :2] = (screen[:, :2] / radius + 1) * (size / 2) - .5
    rgba = np.zeros((size*size, 4), 'u1')
    normal = np.zeros((size*size, 3), 'u1')
    depth = np.full(size*size, -np.inf, 'f')
    for slot, faces in groups.items():
        # Expand only covered bounding boxes, then reject outside pixel centres
        # in one barycentric pass for the whole submesh.
        tri = screen[faces, :2]
        lo = np.ceil(tri.min(1)).astype('i').clip(min=0)
        hi = np.floor(tri.max(1)).astype('i').clip(max=size-1)
        w, h = (hi-lo+1).clip(min=0).T
        counts = w*h
        face = np.repeat(np.arange(len(faces), dtype='i'), counts)
        k = np.arange(len(face), dtype='i') - np.repeat(counts.cumsum(dtype='i')-counts, counts)
        x = lo[face, 0] + k % w[face]
        y = lo[face, 1] + k // w[face]
        a, b, d = tri.transpose(1, 2, 0)
        bx, by = b-a
        dx, dy = d-a
        det = bx*dy - by*dx
        inv = np.divide(1, det, out=np.zeros_like(det), where=np.abs(det) > 1e-8)
        rx, ry = x.astype('f')-a[0, face], y.astype('f')-a[1, face]
        v = rx * (dy*inv)[face] - ry * (dx*inv)[face]
        t = ry * (bx*inv)[face] - rx * (by*inv)[face]
        ok = (inv[face] != 0) & (v >= 0) & (t >= 0) & (v+t <= 1)
        pixel = (y*size + x)[ok]
        ids = faces[face[ok]]
        weights = np.stack((1-v[ok]-t[ok], v[ok], t[ok]), axis=1)
        coords = np.einsum('ij,ijk->ik', weights, uv[ids])
        tex = maps[slot]
        tx = np.floor(coords[:, 0]*tex.shape[1]).astype('i') % tex.shape[1]
        ty = -1 - np.floor(coords[:, 1]*tex.shape[0]).astype('i') % tex.shape[0]
        sample = tex[ty, tx]
        z = (screen[ids, 2] * weights).sum(1)
        mask = (sample[:, 3] >= 255*cutoff) & (z > depth[pixel])
        np.maximum.at(depth, pixel[mask], z[mask])
        front = mask & (z == depth[pixel])
        ids, weights, pixel = ids[front], weights[front], pixel[front]
        ao = (c[ids, 3] * weights).sum(1) / 255
        rgba[pixel, :3] = sample[front, :3] * (.78 + .22*ao[:, None])
        rgba[pixel, 3] = sample[front, 3]
        ns = _unit(np.einsum('ij,ijk->ik', weights, n[ids]))
        normal[pixel] = np.rint(127.5 * (ns+1))
    return rgba.reshape(size, size, 4), normal.reshape(size, size, 3)


def build_mesh(s):
    lod0 = _model(s)
    lod1 = _model(s, lod0)
    bounds = []
    for arrays, _ in (lod0, lod1):
        p = arrays[0]
        assert abs(p[:, 1].min()) <= .01, s.id
        bounds.append(np.stack((p.min(0), p.max(0))))
    assert np.allclose(*bounds, rtol=.001, atol=.0001), s.id
    quad = _billboard(lod0)
    center, radius = quad[0][1][0], quad[0][2][0, 3]
    maps = _surface(s)
    atlas = np.empty((1024, 1024, 4), 'u1')
    normals = np.empty((1024, 1024, 3), 'u1')
    for iy, ix in np.ndindex(8, 8):
        rgb, n = _raster(lod0, maps, s.cutoff, center, radius, _view(ix, iy), 128)
        mask = rgb[..., 3]
        assert mask.any(), (s.id, ix, iy)
        nearest = dilation_indices(np.where(mask, 255, 0), 182)
        cell = np.s_[(7-iy)*128:(8-iy)*128, ix*128:(ix+1)*128]
        atlas[cell] = rgb[nearest]
        atlas[cell][..., 3] = mask
        normals[cell] = n[nearest]
    Image.fromarray(atlas).save(TEXTURES / f'{s.id}_impostor.png', compress_level=2)
    Image.fromarray(normals).save(TEXTURES / f'{s.id}_impostor_norm.jpg', quality=95, subsampling=0)
    with (MESHES / f'{s.id}.bytes').open('wb') as f:
        f.write(struct.pack('<4sIIfffI', b'AFLG', 1, 6 | int(bool(s.bark)), s.height, s.radius, 0., 3))
        return tuple(_write_lod(f, mesh) for mesh in (lod0, lod1, quad))


def contact_sheet(species, path):
    """Render the two meshes and nearest baked cell using the same framing."""
    names = ['cypress_coast', 'broadleaf_coast', 'eucalyptus_coast', 'conifer_pine', 'shrub_coast_a']
    size = 384
    sheet = Image.new('RGB', (size*9, (size+40)*len(names)), '#1b2b38')
    draw = ImageDraw.Draw(sheet)
    sky = np.linspace([133, 180, 210], [222, 224, 222], size).astype('u1')
    background = Image.fromarray(np.broadcast_to(sky[:, None], (size, size, 3)))
    views = np.array([_view(x, y) for y, x in np.ndindex(8, 8)])
    for row, name in enumerate(names):
        s = next(item for item in species if item.id == name)
        near = _model(s)
        meshes = near, _model(s, near)
        quad = _billboard(meshes[0])
        center, radius = quad[0][1][0], quad[0][2][0, 3]
        maps = _surface(s)
        atlas = Image.open(TEXTURES / f'{name}_impostor.png')
        normals = Image.open(TEXTURES / f'{name}_impostor_norm.jpg')
        y = row * (size+40)
        for col, elevation in enumerate((0, 35, 60)):
            angle = np.deg2rad(elevation)
            direction = np.array([np.cos(angle), np.sin(angle), 0.])
            iy, ix = divmod(int((views @ direction).argmax()), 8)
            rect = (128*ix, 128*(7-iy), 128*(ix+1), 128*(8-iy))
            for lod in range(3):
                x = (col*3 + lod)*size
                if lod < 2:
                    rgba, n = _raster(meshes[lod], maps, s.cutoff, center, radius, direction, size)
                else:
                    rgba = np.array(atlas.crop(rect).resize((size, size), Image.Resampling.BILINEAR))
                    n = np.array(normals.crop(rect).resize((size, size), Image.Resampling.BILINEAR))
                light = np.clip((n.astype('f')/127.5-1) @ _unit(np.array([.6, .8, .45])), 0, 1)
                rgba[..., :3] = np.minimum(255, rgba[..., :3] * (.72 + .42*light[..., None]))
                panel = background.copy()
                plant = Image.fromarray(rgba)
                panel.paste(plant, mask=plant)
                sheet.paste(panel, (x, y+40))
                draw.text((x+12, y+12), f'{name}    {elevation} deg    LOD {lod}', fill='white')
    sheet.save(path)


def write_metas(paths):
    # Reuse the Viewer's checked-in Unity 2022 importer settings.
    guids = {}
    for meta in ASSETS.rglob("*.meta"):
        match = re.search(r"^guid: ([0-9a-f]{32})$", meta.read_text(), re.M)
        if match:
            guids.setdefault(match[1], meta)
    for path in paths:
        meta = Path(str(path) + ".meta")
        if meta.exists():
            continue
        key = "LiftoffEarth/" + path.relative_to(ASSETS).as_posix()
        guid = hashlib.md5(key.encode()).hexdigest()
        if guid in guids:
            raise ValueError(f"GUID collision between {path} and {guids[guid]}")
        guids[guid] = meta
        if path.suffix == ".bytes":
            template = MESHES / "cypress_coast.bytes.meta"
        elif path.suffix == ".png":
            template = TEXTURES / "cypress_coast_leaf_atlas.png.meta"
        elif "_bark_" in path.name:
            template = TEXTURES / ("cypress_coast_bark_" + path.name.split("_")[-1] + ".meta")
        else:
            template = TEXTURES / "fern_coast_leaf_norm.jpg.meta"
        data = re.sub(r"^guid: .*", "guid: " + guid, template.read_text(), flags=re.M)
        if path.name.endswith("_impostor_norm.jpg"):
            data = data.replace("textureType: 1", "textureType: 0").replace("linearTexture: 0", "linearTexture: 1")
        meta.write_text(data)


def maps_for(s):
    return dict(leaf_diff=leaf_path(s), leaf_norm=TEXTURES / f"{s.id}_leaf_norm.jpg",
                bark_diff=TEXTURES / f"{s.id}_bark_diff.jpg" if s.bark else None,
                bark_norm=TEXTURES / f"{s.id}_bark_norm.jpg" if s.bark else None)


def mesh_entry(s):
    lod0, lod1, lod2 = build_mesh(s)
    mesh = MESHES / f"{s.id}.bytes"
    maps = maps_for(s)
    maps.update(impostor=TEXTURES / f"{s.id}_impostor.png",
                impostor_norm=TEXTURES / f"{s.id}_impostor_norm.jpg")
    print(f"{s.id}: {lod0}/{lod1}/{lod2} triangles, {mesh.stat().st_size} bytes", flush=True)
    return dict(id=s.id, source="procedural", kind=s.kind, label=s.name,
                authors={s.bark_author: "bark textures"} if s.bark else {},
                bark_source=s.bark or None, bark_license="CC0 1.0" if s.bark else None,
                url=f"https://polyhaven.com/a/{s.bark}" if s.bark else "",
                orig_tris=lod0, lod0_tris=lod0, lod1_tris=lod1, lod2_tris=lod2,
                height_m=s.height, crown_radius_m=s.radius, root_y=0., has_bark=bool(s.bark),
                has_leaves=True, alpha_cutoff=s.cutoff, mesh_file=f"Meshes/{mesh.name}",
                mesh_bytes=mesh.stat().st_size,
                **{k: f"Textures/{p.name}" if p else None for k, p in maps.items()})


def write_licenses(entries):
    lines = [
        "# Arena foliage asset licenses", "",
        "[build_foliage_library.py](../tools/build_foliage_library.py) generates botanical leaf "
        "atlases and tangent-space normals, models wood and leaf cards at two levels of detail, "
        "and bakes 64 views of LOD0 for the LOD2 billboard. Generated plants root at ground level. "
        "Poly Haven bark maps and remaining scanned assets use "
        "[CC0 1.0 Universal](https://creativecommons.org/publicdomain/zero/1.0/).", "",
        "Texture paths are relative to the [Viewer library](../src/GoogleEarthViewer/Assets/Resources/ArenaFoliage/). "
        "Generated leaf colors and impostor maps are 1024 × 1024. Leaf normals and bark maps are 512 × 512.", "",
        "| Species | Plant | Geometry | Poly Haven source and authors | LOD0 | LOD1 | LOD2 | Mesh bytes | Height (m) | Crown radius (m) | Textures |",
        "|---|---|---|---|---:|---:|---:|---:|---:|---:|---|",
    ]
    for row in entries:
        generated = row["source"] == "procedural"
        source = row.get("bark_source") if generated else row["source"]
        credit = f"[`{source}`]({row['url']}) by {', '.join(row['authors'])}" if source else "—"
        textures = ", ".join(f"`{row[k]}`" for k in ("bark_diff", "bark_norm", "leaf_diff", "leaf_norm",
                                                        "impostor", "impostor_norm") if row.get(k))
        lines.append(f"| `{row['id']}` | {row['label']} | {'Procedural' if generated else 'Scanned'} | "
                     f"{credit} | {row['lod0_tris']} | {row['lod1_tris']} | {row['lod2_tris']} | "
                     f"{row['mesh_bytes']} | {row['height_m']} | {row['crown_radius_m']} | {textures} |")
    LICENSES.write_text("\n".join(lines) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--stage", choices=("textures", "meshes", "all"), default="all")
    parser.add_argument("--species", help="Comma-separated species IDs")
    parser.add_argument("--contact-sheet", type=Path, metavar="PATH.png")
    args = parser.parse_args()
    selected = list(SPECIES)
    if args.species is not None:
        ids = {item.strip() for item in args.species.split(",")}
        unknown = ids - {s.id for s in SPECIES}
        if unknown:
            parser.error(f"Unknown species: {sorted(unknown)}")
        selected = [s for s in SPECIES if s.id in ids]
    if args.contact_sheet and args.contact_sheet.suffix.lower() != ".png":
        parser.error("--contact-sheet requires a .png path")

    manifest = json.loads(MANIFEST.read_text())
    entries = {row["id"]: row for row in manifest["species"]}
    paths = []
    if args.stage != "meshes":
        for error in generate_textures(selected):
            print(f"Warning: {error}", file=sys.stderr)
        for s in selected:
            maps = maps_for(s)
            paths.extend(p for p in maps.values() if p and p.is_file())
            if s.id in entries:
                entries[s.id]["leaf_norm"] = f"Textures/{maps['leaf_norm'].name}"
        write_metas(paths)
        MANIFEST.write_text(json.dumps(manifest, indent=2) + "\n")

    if args.stage != "textures":
        missing = [s.id for s in selected if s.bark and not installed_bark(s)]
        if missing:
            parser.error(f"Missing matching Poly Haven bark maps for {', '.join(missing)}. Retry --stage textures.")
        for s in selected:
            maps = maps_for(s)
            for key, size, mode in (("leaf_diff", 1024, "RGBA"), ("leaf_norm", 512, "RGB")):
                path = maps[key]
                try:
                    with Image.open(path) as image:
                        if image.size != (size, size) or image.mode != mode:
                            raise ValueError(f"expected {size} × {size} {mode}")
                        image.load()
                except (OSError, ValueError) as exc:
                    parser.error(f"Invalid {path.name}: {exc}. Retry --stage textures.")
        paths = []
        for s in selected:
            row = mesh_entry(s)
            entries[s.id] = row
            paths.extend(LIBRARY / row[k] for k in ("mesh_file", "impostor", "impostor_norm"))
        write_metas(paths)
        manifest["species"] = [entries[s.id] for s in SPECIES if s.id in entries]
        manifest["species"].extend(row for id_, row in entries.items() if id_ not in {s.id for s in SPECIES})
        MANIFEST.write_text(json.dumps(manifest, indent=2) + "\n")
        write_licenses(manifest["species"])

    if args.contact_sheet:
        names = ("cypress_coast", "broadleaf_coast", "eucalyptus_coast", "conifer_pine", "shrub_coast_a")
        for name in names:
            row = entries.get(name, {})
            if any(not row.get(key) or not (LIBRARY / row[key]).is_file()
                   for key in ("impostor", "impostor_norm")):
                parser.error(f"Contact sheet needs baked {name} impostors. Run --stage meshes for the five plants first.")
        args.contact_sheet.parent.mkdir(parents=True, exist_ok=True)
        contact_sheet(SPECIES, args.contact_sheet)


if __name__ == "__main__":
    main()
