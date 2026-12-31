"""Source contracts and independent numerical fixtures. These do not run Unity."""
from itertools import product
import math
from pathlib import Path
import random
import re
import unittest

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "src/GoogleEarthViewer/Assets"


def read(path):
    file = ASSETS / path
    return file.read_text() if file.exists() else ""


SITE = read("Scripts/BryantParkGreenery.cs")
MESH = read("Scripts/GreeneryMeshes.cs")
TERRAIN = read("Shaders/CesiumMatteTerrain.shader")
COMMON = read("Shaders/GreeneryCommon.cginc")
PLANT = read("Shaders/GreeneryPlant.shader")
PATCH = read("Shaders/GreeneryPatch.shader")
TOUR = read("Scripts/UiTourRunner.cs")


def boxes(name, constructor="Box"):
    block = SITE.split(" " + name + " =", 1)[1].split(";", 1)[0]
    return [tuple(float(n.strip().rstrip("f")) for n in args.split(","))
            for args in re.findall(constructor + r"\(([^)]+)\)", block)]


def distance(x, z, box):
    a, b, c, d = box
    dx, dz = max(a-x, x-b), max(c-z, z-d)
    return -math.hypot(max(dx, 0), max(dz, 0)) - min(0, max(dx, dz))


def smooth(t):
    t = min(1, max(0, t))
    return t*t*(3-2*t)


def ecef(lat, lon):
    phi, lam = map(math.radians, (lat, lon))
    n = 6378137 / math.sqrt(1 - .00669437999014 * math.sin(phi)**2)
    return (n*math.cos(phi)*math.cos(lam), n*math.cos(phi)*math.sin(lam),
            n*(1-.00669437999014)*math.sin(phi))


def axes():
    lat, lon, angle = map(math.radians, (40.75360, -73.98320, 29.1))
    east = (-math.sin(lon), math.cos(lon), 0)
    north = (-math.sin(lat)*math.cos(lon), -math.sin(lat)*math.sin(lon), math.cos(lat))
    return [(e*math.cos(angle)-n*math.sin(angle), e*math.sin(angle)+n*math.cos(angle))
            for e, n in zip(east, north)]


def park(point):
    delta = [a-b for a, b in zip(point, ecef(40.75360, -73.98320))]
    return tuple(sum(d*axis[i] for d, axis in zip(delta, axes())) for i in range(2))


def median(values):
    seq = sorted(values)
    return (seq[len(seq)//2] + seq[(len(seq)-1)//2]) / 2


def fit(points):
    def solve(rows):
        if len(rows) < 3:
            return None
        x, y, z = [sum(col)/len(rows) for col in zip(*rows)]
        dx, dy, dz = zip(*((i-x, j-y, k-z) for i, j, k in rows))
        def dot(a, b):
            return sum(i*j for i, j in zip(a, b))
        xx, zz, xz, xy, zy = dot(dx, dx), dot(dz, dz), dot(dx, dz), dot(dx, dy), dot(dz, dy)
        det = xx*zz-xz*xz
        if det <= 1e-6*xx*zz:
            return None
        a, b = (xy*zz-zy*xz)/det, (zy*xx-xy*xz)/det
        return a, b, y-a*x-b*z

    def support(rows):
        return all(max(col)-min(col) >= 24 for col in list(zip(*rows))[::2])

    if len(points) < 12 or not support(points):
        return None
    heights = sorted(y for _, y, _ in points)
    center = median(heights)
    good = [p for p in points if abs(p[1]-center) <= 2.5]
    first = solve(good)
    if not first:
        return None
    def residual(p, plane=first):
        return abs(plane[0]*p[0]+plane[1]*p[2]+plane[2]-p[1])
    limit = min(.6, max(.2, 3*1.4826*median(map(residual, good))))
    kept = [p for p in sorted(good, key=residual)[:len(good)*4//5] if residual(p) <= limit]
    plane = solve(kept)
    if (plane and len(kept) >= 16 and support(kept) and math.hypot(*plane[:2]) <= .12
            and sum(residual(p, plane)**2 for p in kept) <= .23**2*len(kept)):
        return plane
    if heights[-1-(len(points)-1)//10]-heights[(len(points)-1)//10] <= .35:
        return 0, 0, center


class Greenery(unittest.TestCase):
    def setUp(self):
        self.assertIn("class BryantParkGreenery", SITE)
        self.lawn, = boxes("Lawn")
        self.trees, self.beds, self.protected = map(boxes, ("Trees", "Beds", "Protected"))
        self.carousel, = boxes("Carousel")
        self.protected.append(self.carousel)
        self.crossings = boxes("BedCrossings")
        self.removal = boxes("RemovalRects", "new Vector4")

    def clearance(self, x, z):
        return min(110-math.hypot(x, z), math.hypot(x+86.5, z-.74)-6.5,
                   *(-distance(x, z, box) for box in self.protected))

    def mask(self, x, z, ao=1):
        safe = smooth((self.clearance(x, z)-1.5)/.75)
        lawn = distance(x, z, self.lawn)
        beds = max(distance(x, z, b) for b in self.beds)
        tree = min(max(distance(x, z, b) for b in self.trees), -beds)
        bed = min(-lawn, beds, -max(distance(x, z, b) for b in self.crossings)-1.5)
        r, g, b = (safe*smooth(d/.75) for d in (tree, bed, lawn-.875))
        return r, g, b, 1-(1-ao)*max(r, g)

    def test_anchor_and_grid(self):
        for s in ("AnchorLat = 40.75360", "AnchorLon = -73.98320", "GridBearing = 29.1",
                  "east * cos - north * sin", "east * sin + north * cos"):
            self.assertIn(s, SITE)
        self.assertAlmostEqual(axes()[2][0], -.368, delta=.002)
        self.assertGreater(axes()[2][1], 0)

    def test_fountain_control_point(self):
        self.assertLess(math.dist(park(ecef(40.7539846, -73.9840908)), (-86.5, .74)), .5)

    def test_lawn_dimensions(self):
        self.assertEqual(self.lawn, (-64, 19.5, -30, 26.5))
        for x, _, z in self.samples():
            self.assertGreater(distance(x, z, self.lawn), 0)

    def test_park_round_trip(self):
        for x, z in ((0, 0), (-24, 1), (112, -112), (-112, 112), (112, 112), (-112, -112)):
            point = [p+x*u+z*v for p, (u, v) in zip(ecef(40.75360, -73.98320), axes())]
            self.assertLess(math.dist((x, z), park(point)), .02)
        # Compose a translated, tilted, nonuniform Unity transform with the ENU axes.
        def inverse(point):
            x, y, z = point
            east = (.8*(x-340) + .6*(y+125))/1.2
            north = (z-610)/.7
            angle = math.radians(29.1)
            return (east*math.cos(angle)-north*math.sin(angle),
                    east*math.sin(angle)+north*math.cos(angle))

        origin = inverse((0, 0, 0))
        basis = [inverse(p) for p in ((100, 0, 0), (0, 100, 0), (0, 0, 100))]
        for axis in (0, 1):
            row = [(p[axis]-origin[axis])/100/224 for p in basis] + [origin[axis]/224+.5]
            for xyz in ((340, -125, 610), (430, -52, 637), (251, -112, 593)):
                shader_uv = sum(c*d for c, d in zip(row, (*xyz, 1)))
                self.assertAlmostEqual((shader_uv-.5)*224, inverse(xyz)[axis], delta=.05)
        for s in ("TransformUnityPositionToEarthCenteredEarthFixed", "TransformEarthCenteredEarthFixedPositionToUnity",
                  "MaskRows", "worldToLocalMatrix", "double2 p = Park(origin)"):
            self.assertIn(s, SITE)
        self.assertEqual(SITE.count(" - p) / 100.0"), 3)

    def test_protected_polygons(self):
        self.assertEqual(self.removal, [(-80, 22, 25.5, 65), (-80, 22, -62, -31.5)])
        self.assertEqual(self.trees, [(-80, 22, 38, 61), (-80, 22, -60, -37.5)])
        self.assertEqual(self.beds, [(-66, 16, 31.5, 36.5), (-66, 16, -40.5, -35.5)])
        self.assertEqual(self.carousel, (-47, -37, -51, -40))
        self.assertIn("Carousel", SITE.split(" Protected =", 1)[1].split(";", 1)[0])
        self.assertCountEqual(self.protected, [
            (24, 112, -112, 112), (-112, -101, -112, 112), (-98, -75, -13, 15),
            (-84, -60, -16, 16), self.carousel, (-112, 112, 67, 112), (-112, 112, -112, -64)])
        self.assertCountEqual(self.crossings, [(u, v, c, d) for _, _, c, d in self.beds
                              for u, v in ((-46.7, -43.3), (-13.7, -10.3), (10.3, 13.7))])
        for guard in self.protected:
            a, b, c, d = guard
            if guard != self.carousel:
                for x, y, z, w in self.removal:
                    self.assertFalse(max(a, x) <= min(b, y) and max(c, z) <= min(d, w))
            for x in range(math.ceil(a), math.floor(b)+1):
                for z in range(math.ceil(c), math.floor(d)+1):
                    self.assertEqual(self.mask(x, z, 0), (0, 0, 0, 1))
        self.assertEqual(self.mask(-24, 1)[2], 1)
        self.assertEqual(self.mask(-24, 52)[0], 1)
        self.assertEqual(self.mask(-24, -39)[:2], (0, 1))
        self.assertEqual(self.mask(-12, -39)[:2], (0, 0))

    def test_bilinear_guard(self):
        for token in ("Safety = 1.5f", "MaskHalfSize = 112f", "MaskSize = 256",
                      "Pitch = 2f * MaskHalfSize / MaskSize", "Feather(lawn - Pitch)",
                      "float beds = Inside(p, Beds)", "Inside(p, Trees), -beds", "Mathf.Min(-lawn, beds)",
                      "-Inside(p, BedCrossings) - Safety", "new Color(tree * safe, bed * safe, turf * safe, 1)"):
            self.assertIn(token, SITE)

        def neighbors(x, z):
            i, j = (math.floor((p+112)/.875-.5) for p in (x, z))
            for u, v in product((i, i+1), (j, j+1)):
                yield self.mask((u+.5)*.875-112, (v+.5)*.875-112, 0)

        for a, b, c, d in self.protected + self.crossings:
            for x, z in product((a, (a+b)/2, b), (c, (c+d)/2, d)):
                for color in neighbors(x, z):
                    if (a, b, c, d) in self.crossings:
                        self.assertEqual(color[1], 0)
                    else:
                        self.assertEqual(color, (0, 0, 0, 1))
        # A positive texel influences samples up to one pitch away in either axis.
        for i, j in product(range(256), repeat=2):
            x, z = (i+.5)*.875-112, (j+.5)*.875-112
            if self.mask(x, z)[2] > 0:
                self.assertGreaterEqual(distance(x, z, self.lawn), .875)

    def test_instance_footprints(self):
        for token in ("LayoutSeed = 73129", "new System.Random(LayoutSeed)", "CanPlace(p, radius, kind)",
                      "Clearance(p) < Safety + footprintRadius", "Inside(p, Trees) >= footprintRadius",
                      "if (kind == PlantKind.Grass) return lawn >= footprintRadius;",
                      "-lawn >= footprintRadius", "Inside(p, Beds) >= footprintRadius",
                      "-Inside(p, BedCrossings) >= Safety + footprintRadius",
                      "new Vector2(v.x, v.z).magnitude", "float radius = _radii[model] * width",
                      "new Vector3(width, scale, width)", "_crowns.Add((p, radius))",
                      "Range(4.8f, 6f) / _radii[model]", "Range(.6f, 1f) / _radii[model]",
                      "Range(13f, 17f)", "Range(.8f, 1.8f)", "i < 9", "start + 10.5f * i",
                      "TreeRow(-72f, 44.5f)", "TreeRow(-68.5f, 53.5f)",
                      "TreeRow(-72f, -44f)", "TreeRow(-68.5f, -53f)",
                      "Border(33.05f, 34.95f)", "Border(-39f, -37f)",
                      "-64.5f + .7f * row; u <= 14.5f; u += 1.4f",
                      "heroBottom = 20f, heroTop = 26.5f", "Range(.16f, .30f)", "Range(.95f, 1.17f)",
                      "radius += _models[model].bounds.size.y * scale * .12f", "slope * yaw"):
            self.assertIn(token, SITE)
        self.assertEqual(SITE.count("Range(-.35f, .35f)"), 2)
        self.assertEqual(SITE.count("Range(-.45f, .45f)"), 2)
        self.assertNotIn("PlantKind.Grass", SITE.split("TreeRow(-72f", 1)[1].split("const float heroLeft", 1)[0])

        # Count positions that survive even with independent worst-case jitter per tree.
        rows = ((-72, 44.5), (-68.5, 53.5), (-72, -44), (-68.5, -53))
        guaranteed = set(product(range(4), range(9)))
        for du, dv, radius in product((-.35, .35), (-.35, .35), (4.8, 6)):
            trees = []
            for row, (start, v) in enumerate(rows):
                before = len(trees)
                for i in range(9):
                    x, z = start + 10.5*i + du, v + dv
                    if self.clearance(x, z) < 1.5 + radius:
                        self.assertLess(-distance(x, z, self.carousel), 1.5 + radius)
                        guaranteed.discard((row, i))
                        continue
                    self.assertGreaterEqual(max(distance(x, z, b) for b in self.trees), radius)
                    self.assertGreaterEqual(abs(math.dist((x, z), (-24, 24))-10.5), radius+.3)
                    trees.append((x, z, radius))
                self.assertGreater(len(trees), before)
            self.assertTrue(28 <= len(trees) <= 36)
            for i in range(90):
                angle = math.tau*i/90
                eye = (-24 + 10.5*math.cos(angle), 24 + 10.5*math.sin(angle))
                for x, z, radius in trees:
                    self.assertGreaterEqual(math.dist(eye, (x, z))-radius, 3.65-1e-6)
        self.assertGreaterEqual(len(guaranteed), 28)
        self.assertEqual({row for row, _ in guaranteed}, set(range(4)))

        for du, dv, radius in product((-.45, .45), (-.45, .45), (.6, 1)):
            candidates = 0
            for bed, rows in zip(self.beds, ((33.05, 34.95), (-39, -37))):
                for row, v in enumerate(rows):
                    accepted = 0
                    for i in range(57-row):
                        candidates += 1
                        x, z = -64.5 + .7*row + 1.4*i + du, v + dv
                        if self.clearance(x, z) < 1.5 + radius:
                            continue
                        if any(abs(x-path) < 1.7+1.5+radius for path in (-45, -12, 12)):
                            continue
                        self.assertGreaterEqual(distance(x, z, bed), radius)
                        self.assertLessEqual(distance(x, z, self.lawn), -radius)
                        for crossing in self.crossings:
                            self.assertGreaterEqual(-distance(x, z, crossing), 1.5+radius-1e-6)
                        accepted += 1
                    self.assertGreater(accepted, 0)
            self.assertEqual(candidates, 226)

        # Maximum blade reach, horizontal scale and tilt padding at the slope limit.
        max_radius = (.20+.13)*1.17 + (.30+.04)*.12
        self.assertAlmostEqual(max_radius, .427, places=3)
        for left, start, step, jitter, cols, rows in ((-38, 20, .52, .16, 54, 13),
                                                      (-63.55, 26.05, -.9, .31, 93, 63)):
            for i, j, du, dv in product(range(cols), range(rows), (-jitter, jitter), (-jitter, jitter)):
                x, z = left+i*abs(step)+du, start+j*step+dv
                # Test the largest eligible footprint, including edge cells that only fit smaller clumps.
                radius = min(max_radius, distance(x, z, self.lawn), self.clearance(x, z)-1.5)
                if radius > 0:
                    self.assertTrue(-64 <= x-radius and x+radius <= 19.5)
                    self.assertTrue(-30 <= z-radius and z+radius <= 26.5)

    def test_contact_ao(self):
        for token in ("Mathf.Min(c.a, 1f - Mathf.Max(c.r, c.g)", "Contact(tree.Center, .48f, 1.10f)",
                      "Contact(shrub, .30f, .60f)"):
            self.assertIn(token, SITE)
        for strength, sigma in ((.48, 1.1), (.30, .6)):
            ao = [1-strength*math.exp(-d*d/(2*sigma*sigma)) for d in range(8)]
            self.assertEqual(ao, sorted(ao))
            self.assertAlmostEqual(self.mask(-24, 52, ao[0])[3], 1-strength)
            self.assertEqual(self.mask(-24, 1, ao[0])[3], 1)
        for z, expected in ((52, 1), (-39, 0)):
            r, g, _, a = self.mask(-24, z, .7)
            pit = smooth((1-a-.025)/.255) * smooth((r-.05)/.25)
            self.assertEqual(pit, expected)
            self.assertEqual(smooth((g-.15)/.25), 1-expected)

    def samples(self):
        rng = random.Random(73129)
        return [(x, .025*x-.018*z+31+rng.uniform(-.02, .02), z)
                for x in (-60, -44, -28, -12, 4, 16) for z in (-24, -12, 0, 12, 24)]

    def test_plane_recovers_slope(self):
        self.assertIn("WorldTiles.GroundAt(", SITE)
        self.assertIn("mainOnly: true", SITE)
        self.assertLess(math.dist(fit(self.samples()), (.025, -.018, 31)), .02)

    def test_plane_rejects_canopy(self):
        rows = [(x, y+(10+i%11 if i%5 == 1 else 0), z) for i, (x, y, z) in enumerate(self.samples())]
        self.assertLess(math.dist(fit(rows), (.025, -.018, 31)), .02)
        self.assertIn("1.4826f", SITE)

    def test_negative_ground_height(self):
        rows = [(x, y - 31 - 12.377, z) for x, y, z in self.samples()]
        self.assertLess(math.dist(fit(rows), (.025, -.018, -12.377)), .02)
        self.assertEqual(fit([(x, -12.377, z) for x, _, z in rows[::2]]), (0, 0, -12.377))

    def test_plane_flat_fallback(self):
        self.assertEqual(fit([(x, 17, z) for x, _, z in self.samples()[::2]]), (0, 0, 17))

    def test_plane_insufficient_support(self):
        self.assertIsNone(fit(self.samples()[:11]))
        self.assertIsNone(fit([(i, 17, i) for i in range(30)]))

    def test_instance_limits(self):
        for token in ("MaxTrees = 48", "MaxShrubs = 400", "MaxGrass = 6000", "BatchSize = 256",
                      "Graphics.DrawMeshInstanced", "ShadowCastingMode.Off", "LightProbeUsage.Off",
                      "SetVectorArray", "Camera.onPreCull -=", "SystemInfo.supportsInstancing"):
            self.assertIn(token, SITE)
        for token in ("TreeSeed = 17001", "ShrubSeed = 27001", "GrassSeed = 37001",
                      "new Mesh[10]", "i < 4 ?", "i < 7 ?", "candidate % 4", "candidate % 3",
                      "(desiredHeight + sink + skirt) / (modelHeight + skirt)"):
            self.assertIn(token, SITE)
        for token in ("45 + 5 * (seed % 4)", "18 + 2 * (seed % 3)", "card < 2", "pair < pairs",
                      "14 + seed % 3", "segments = 2", "Vector3.LerpUnclamped", "branches.Count"):
            self.assertIn(token, MESH)
        self.assertEqual([2*(45 + 5*(seed % 4)) for seed in range(17001, 17005)], [100, 110, 120, 90])
        self.assertEqual([2*(18 + 2*(seed % 3)) for seed in range(27001, 27004)], [40, 44, 36])
        self.assertEqual(sorted(14 + seed % 3 for seed in range(37001, 37004)), [14, 15, 16])
        self.assertIn("System.Random", MESH)
        self.assertNotIn("RecalculateNormals", MESH)

    def test_shader_contract(self):
        for text in (TERRAIN, PLANT, PATCH):
            self.assertIn("#pragma target 3.5", text)
            self.assertIn('#include "GreeneryCommon.cginc"', text)
        for name in ("_GreeneryMode", "_GreeneryMaskTex", "_GreeneryMaskU", "_GreeneryMaskV",
                     "_GreeneryGroundPlane", "_GreeneryRemovalRects", "_GreeneryCarouselKeep"):
            self.assertIn(name, COMMON)
            self.assertIn(name, SITE)
        self.assertIn("float3(world.x, world.z, 1.0)", COMMON)
        for token in ("#pragma multi_compile_instancing", "UNITY_SETUP_INSTANCE_ID(v);",
                      "UNITY_ACCESS_INSTANCED_PROP(GreeneryProps, _PlantTint)", "clip(sampleColor.a - _Cutoff);"):
            self.assertIn(token, PLANT)
        self.assertIn("0.45f", SITE)
        self.assertEqual(len(self.removal), 2)
        self.assertIn("float4 _GreeneryRemovalRects[2];", COMMON)
        self.assertIn("float4 _GreeneryCarouselKeep;", COMMON)
        for token in ("p.x >= r.x && p.x <= r.y", "p.y >= r.z && p.y <= r.w",
                      "GreeneryInRect(p, _GreeneryRemovalRects[0]) ||", "GreeneryInRect(p, _GreeneryRemovalRects[1])"):
            self.assertIn(token, COMMON)
        self.assertEqual(SITE.count('Shader.SetGlobalVectorArray("_GreeneryRemovalRects", RemovalRects)'), 1)
        self.assertIn('Shader.SetGlobalVector("_GreeneryCarouselKeep",', SITE)
        self.assertIn("new Vector4(Carousel[0].x, Carousel[2].x, Carousel[0].y, Carousel[2].y)", SITE)
        self.assertNotRegex(PATCH, r"\b(?:discard|clip)\b")
        for token in ('"Queue"="Geometry+1"', '"RenderType"="Opaque"', "ZWrite On", "ZTest LEqual", "Cull Off",
                      "GreeneryGravel(park)", "smoothstep(0.025h, 0.28h, 1.0h - mask.a)",
                      "smoothstep(0.05h, 0.30h, mask.r)", "smoothstep(0.15h, 0.40h, mask.g)",
                      "half3(0.28h, 0.23h, 0.17h) * variation, pit", "half3(0.22h, 0.17h, 0.12h) * variation, mulch",
                      "half3(0.25h, 0.34h, 0.13h) * variation, mask.b", "GreeneryLit(color * mask.a, i.worldPos)"):
            self.assertIn(token, PATCH)
        self.assertNotIn("promenade", PATCH)
        for token in ("max(length(ddx(p)), length(ddy(p)))", "GreeneryNoise(p * 1.35)", "GreeneryNoise(p * 5.5)",
                      "1.0h - smoothstep(0.10h, 0.30h, footprint)", "half3(0.40h, 0.38h, 0.34h)",
                      "0.84h + 0.18h * coarse + 0.14h * fine"):
            self.assertIn(token, COMMON)
        self.assertNotIn("GreeneryGravel", PATCH.split("half4 frag")[0] + PLANT + TERRAIN)
        for token in ("Mathf.Lerp(.48f, 1f, radial.magnitude", "new Color(.21f, .34f, .12f)",
                      "new Color(.15f, .35f, .11f)", "Mathf.Clamp01((u - .15f) / .85f)",
                      "new Color(.36f, .44f, .17f), .40f * tip", "texture.Apply(true, true)"):
            self.assertIn(token, MESH)

        patch = SITE.split("private void BuildPatch()", 1)[1].split("private void Draw", 1)[0]
        self.assertNotIn("PatchCoverage", SITE)
        self.assertNotRegex(patch, r"Coverage|_pixels|_mask|Removal|Dictionary")
        self.assertIn("Mode == GreeneryMode.Flatten || Mode == GreeneryMode.Clip", SITE)
        for token in ("PatchMinU = -95f", "PatchMaxU = 52f", "PatchMinV = -79f", "PatchMaxV = 85f"):
            self.assertIn(token, SITE)
        self.assertEqual(re.findall(r"ParkWorld\((\w+), (\w+)\)", patch),
                         [("PatchMinU", "PatchMinV"), ("PatchMinU", "PatchMaxV"),
                          ("PatchMaxU", "PatchMaxV"), ("PatchMaxU", "PatchMinV")])
        self.assertIn("_frame.Park(points[i]) / (2 * MaskHalfSize) + Vector2.one * .5f", patch)
        mesh = MESH.split("static Mesh BuildPatch(", 1)[1]
        self.assertIn("new List<int> { 0, 1, 2, 0, 2, 3 }", mesh)
        self.assertIn("for (int a = 0; a < 4; a++)", mesh)
        self.assertIn("int b = (a + 1) % 4", mesh)
        self.assertEqual(mesh.count("indices.Add("), 6)
        self.assertIn("indices.Add(first); indices.Add(first + 1); indices.Add(first + 2);", mesh)
        self.assertIn("indices.Add(first + 2); indices.Add(first + 1); indices.Add(first + 3);", mesh)
        t = (95 + .14) / (95 - 18)
        for u, v in product((-80, 22), (-62, 65)):
            self.assertTrue(-95 < -88 + (u+88)*t < 52)
            self.assertTrue(-79 < -6 + (v+6)*t < 85)
        self.assertIn("Shader.SetGlobalVector(SunDir, sunDirection)", read("Scripts/EnvironmentController.cs"))

    def test_original_overlay_contract(self):
        vertex, fragment = TERRAIN.split("half4 frag")
        self.assertIn("UnityObjectToClipPos(v.position)", vertex)
        self.assertEqual(vertex.count("o.pos ="), 1)
        self.assertNotRegex(vertex, r"tex2Dlod|flattenWeight|originalHeight|world\.y\s*=|_GreeneryMode")
        self.assertEqual(fragment.count("clip("), 1)
        for token in ("_GreeneryMode > 1.5 && _GreeneryGroundPlane.w > 0.5",
                      "GreeneryGroundY(i.worldPos)", "float3(i.worldPos.x, groundY, i.worldPos.z)",
                      "GreeneryUV(projected)", "(uv - 0.5) * 224.0", "i.worldPos.y - groundY",
                      "_GreeneryMode > 1.5 && _GreeneryMode < 2.5", "all(uv >= 0.0) && all(uv <= 1.0)",
                      "park.y >= 25.5 && park.y <= 31.5", "park.y >= -35.5 && park.y <= -31.5",
                      "GreeneryInRect(park, _GreeneryCarouselKeep)", "GreeneryInRemovalFootprint(park) && !protectedCarousel",
                      "walkway ? 1.20 : (mask.g > 0.15h ? 0.55 : 0.85)", "flatten && !walkway && canopy >= 0.65h",
                      "threshold = 0.03;", "if (inside && h > threshold)", "clip(-1.0)", "if (flatten && !protectedCarousel)"):
            self.assertIn(token, fragment)
        self.assertNotIn("albedo.", fragment.split("if (flatten && !protectedCarousel)")[0])

        def removed(u, v, height, mode):
            if mode < 2 or distance(u, v, self.carousel) >= 0:
                return False
            if not any(distance(u, v, box) >= 0 for box in self.removal):
                return False
            r, g, _, _ = self.mask(u, v)
            if 25.5 <= v <= 31.5 or -35.5 <= v <= -31.5:
                return height > 1.20
            if mode == 2 and max(r, g) >= .65:
                return height > .03
            return height > (.55 if g > .15 else .85)

        for u, v, h in ((-24, 26, 12), (-24, 29, 1.21), (-24, 33, .56), (-24, 64, 18),
                        (-24, -61, 18), (-78, 45, 14), (-78, -45, 14)):
            self.assertTrue(removed(u, v, h, 3))
            for mode in (0, 1):
                self.assertFalse(removed(u, v, h, mode))
        for mode in (2, 3):
            for u, v, h in ((-72, 0, 12), (-86, 0, 12), (-42, -46, 8), (-47, -40, 8), (-37, -51, 8),
                            (25, 45, 20), (-24, 67, 20), (-24, -64, 20), (-80.01, 45, 20), (22.01, 45, 20)):
                self.assertFalse(removed(u, v, h, mode))
            for u, v in product((-80, 22), (25.5, 65, -62, -31.5)):
                self.assertTrue(removed(u, v, 18, mode))
            for v in (25.49, 65.01, -62.01, -31.49):
                self.assertFalse(removed(-24, v, 18, mode))
            for v in (25.5, 29, 31.5, -35.5, -33, -31.5):
                self.assertFalse(removed(-24, v, 1.2, mode))
                self.assertTrue(removed(-24, v, 1.21, mode))
            for v, clip in ((33, .55), (-39, .55), (52, .85)):
                limit = .03 if mode == 2 else clip
                self.assertFalse(removed(-24, v, limit, mode))
                self.assertTrue(removed(-24, v, limit+.01, mode))
            self.assertFalse(removed(-24, 64, .85, mode))
            self.assertTrue(removed(-24, 64, .86, mode))

    def test_no_tileset_mutation(self):
        body = SITE.split("void SetMode(", 1)[1].split("\n        }", 1)[0]
        self.assertNotRegex(body, r"GoTo|SetPreset|ApplyDetail|ReleasePlace|RecreateTileset|Material|Build|TryFit")
        self.assertIn("PublishGlobals()", body)
        self.assertNotIn("MeshCollider", SITE + MESH)

    def test_root_skirts(self):
        for token in ("-0.25f", "-0.20f", "-0.04f"):
            self.assertIn(token, MESH)
        for token in ("0.05f", "PatchTopOffset = -.14f", "PatchBottomOffset = -2f",
                      "points[i].y += PatchTopOffset", "PatchTopOffset - PatchBottomOffset"):
            self.assertIn(token, SITE)
        self.assertIn("vertices[k] - Vector3.up * (j < 2 ? 0 : skirtDepth)", MESH)

    def test_local_ground_readiness_and_refit(self):
        candidate = read("Scripts/WorldTiles.cs").split("IsGreeneryGroundCandidate =>", 1)[1].split(";", 1)[0]
        self.assertNotIn("DynamicLoadingFullRange", candidate)
        self.assertNotIn("ComputeLoadProgress", candidate)
        revision = SITE.split("if (_revision != tiles.GreeneryGeometryRevision)", 1)[1].split("}", 1)[0]
        self.assertIn("if (GroundReady) _refitPending = true;", revision)
        self.assertNotIn("InvalidateGround(", revision)

    def test_ui_ids_and_height(self):
        home = read("Scripts/HomeMenu.cs")
        self.assertIn('GreeneryLabels = { "Original", "Overlay", "Flatten", "Clip" }', home)
        self.assertIn("54f : 391f", home)
        self.assertIn('"pause.env.greenery"', home)
        self.assertIn('ResearchTileCacheHost.Enabled ? "Turn off Tile cache in Home"', home)
        self.assertIn('idPrefix + "." + index', TOUR)
        self.assertIn('CheckSegments("pause.env.greenery", 4)', TOUR)
        self.assertIn("ScrollPauseEnvironmentForTour", home)

    def test_shader_registration(self):
        for name in ("GreeneryPlant", "GreeneryPatch"):
            self.assertIn('"Liftoff/' + name + '"', read("Editor/BuildViewer.cs"))
        self.assertRegex(read("../ProjectSettings/GraphicsSettings.asset"), r"(?m)^  m_InstancingStripping: 0$")
        material = "Resources/GreeneryPlantInstanced.mat"
        plant_guid = re.search(r"(?m)^guid: ([0-9a-f]{32})$", read("Shaders/GreeneryPlant.shader.meta"))[1]
        self.assertIn(f"  m_Shader: {{fileID: 4800000, guid: {plant_guid}, type: 3}}", read(material).splitlines())
        self.assertRegex(read(material), r"(?m)^  m_EnableInstancingVariants: 1$")
        self.assertRegex(read(material + ".meta"), r"(?m)^  mainObjectFileID: 2100000$")
        guids = set()
        for path in ("Scripts/BryantParkGreenery.cs", "Scripts/GreeneryMeshes.cs", "Shaders/GreeneryCommon.cginc",
                     "Shaders/GreeneryPlant.shader", "Shaders/GreeneryPatch.shader", material):
            meta = read(path + ".meta")
            importer = {".cs": "Mono", ".cginc": "TextScript", ".shader": "Shader", ".mat": "NativeFormat"}
            self.assertIn(importer[Path(path).suffix] + "Importer:", meta)
            guids.add(re.search(r"(?m)^guid: ([0-9a-f]{32})$", meta)[1])
        self.assertEqual(len(guids), 6)

    def test_plant_materials_use_instanced_resource(self):
        build = SITE.split("bool BuildModels()", 1)[1].split("\n        }", 1)[0]
        self.assertIn('Resources.Load<Material>("GreeneryPlantInstanced")', build)
        self.assertIn('instanced ? instanced.shader : Shader.Find("Liftoff/GreeneryPlant")', build)
        self.assertIn("new Material(instanced) { enableInstancing = true }", build)
        self.assertIn("new Material(shader) { enableInstancing = true }", build)
        for name in ("_opaque", "_treeLeaves", "_shrubLeaves"):
            self.assertIn(f"{name} = PlantMaterial();", build)
        self.assertLess(SITE.index("if (!AtSite || _modelsUnavailable) return;"), SITE.index("if (!TryFitGround("))
        self.assertRegex(SITE, r"if \(!_opaque && !BuildModels\(\)\)\s*\{\s*_modelsUnavailable = true;")
        self.assertIn("_modelsUnavailable = false;", SITE.split("private void LeaveSite()", 1)[1])

    def test_tour_artifacts(self):
        self.assertEqual(re.findall(r'CaptureGreeneryMode\(GreeneryMode\.(\w+), "greenery_(\w+)\.png"\)', TOUR),
                         [("Original", "before"), ("Clip", "after"), ("Overlay", "method_overlay"),
                          ("Flatten", "method_flatten"), ("Clip", "in_app")])
        self.assertIn('Target("pause.env.greenery.3")', TOUR)
        self.assertIn('Change("Select Clip", "pause.env.greenery.3", () => greenery.Mode, GreeneryMode.Clip)', TOUR)
        orbit = TOUR.split("IEnumerator CaptureGreeneryOrbit(", 1)[1].split("\n        }", 1)[0]
        for token in ('"orbit"', "i < 90", "frame_{i:D4}.jpg", "WaitForEndOfFrame", "ReadPixels",
                      "TextureFormat.RGB24, false, false", "EncodeToJPG(92)", "TourCameraPoseOverride", "Sig"):
            self.assertIn(token, orbit)
        self.assertNotIn(".Render()", orbit)
        self.assertIn("Time.realtimeSinceStartupAsDouble", TOUR)
        self.assertIn("138.0 - Time.realtimeSinceStartupAsDouble", TOUR)
        self.assertIn("elapsed < 120.0", TOUR)
        self.assertIn("state.SameMap(baseline)", orbit)
        self.assertIn("OrbitInspectionRadius = 10.5f", SITE)
        self.assertIn("crown.Radius + .3f", SITE)
        self.assertIn("OrbitInspectionRadius) <= radius + .3f", SITE)
        self.assertIn("Require(greenery.OrbitIsClear()", TOUR)
        self.assertIn("VerifyGreenery(GreeneryMode.Clip)", orbit)
        self.assertIn("!RenderTexture.active && !camera.targetTexture", orbit)
        self.assertIn("world.Tileset.showCreditsOnScreen", TOUR)

    def test_bryant_coverage_and_detail(self):
        tour = TOUR.split("IEnumerator CaptureBryantGreenery(", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(tour, r"if \(PresetIndex\(ViewerKey.Config.PresetName\) != 1 \|\|\s*"
                               r"ViewerKey.Config.maximumScreenSpaceError != ViewerConfig.Presets\[1\].sse\)\s*world.SetPreset\(1\);")
        self.assertIn("world.Tileset.maximumScreenSpaceError == ViewerConfig.Presets[1].sse *", TOUR)
        self.assertIn("Hero = new Vector2(-24f, 24f)", SITE)
        for token in ("ParkWorld(-88f, -6f)", "ParkWorld(-30f, 0f)", "eye + Vector3.up * 95f",
                      "target + Vector3.up * 2f, 58f", "OrbitEyeHeight = 7.2f", "OrbitTargetHeight = 5.4f",
                      "OrbitFov = 68f", "2f * Mathf.PI * i / count", "hero.x + radius * Mathf.Cos(angle)",
                      "hero.y + radius * Mathf.Sin(angle)", "eye + Vector3.up * OrbitEyeHeight",
                      "target + Vector3.up * OrbitTargetHeight, OrbitFov", "OrbitPose(greenery, i, 90)"):
            self.assertIn(token, TOUR)
        # The orbit changes FOV while the settled terrain stays fixed.
        matches, same_map = TOUR.split("public bool Matches(in SettlementState", 1)[1].split("public bool SameMap(", 1)
        self.assertIn("_fov == other._fov", matches)
        self.assertNotIn("_fov", same_map.split(";", 1)[0])
        self.assertIn("VerifyPose(camera, pose);", TOUR)
        self.assertIn("Mathf.Approximately(camera.fieldOfView, pose.VerticalFov)", TOUR)
        self.assertIn("OrbitPose(greenery, i, 4, ground)", tour)
        self.assertIn("view.fieldOfView = 72f;", tour)
        self.assertIn("view.farClipPlane = 400f;", tour)
        self.assertIn("Mathf.Approximately(camera.farClipPlane, 6000f)", TOUR)
        self.assertEqual(tour.count("WaitForMapFullyLoaded(BryantBudget)"), 2)
        self.assertEqual(tour.count("WaitForGreeneryGround(Mathf.Min(8f, BryantBudget))"), 2)

    def test_tour_settlement_preserved(self):
        for token in ("RequiredStableSeconds = 2", "world.IsMoon ? 1 : 40", "progress >= 100f",
                      "WaitForMapFullyLoaded(120f)", "CheckCloudFrames", "10b_overcast_clouds.png", "Positano"):
            self.assertIn(token, TOUR)
        mode = TOUR.split("IEnumerator CaptureGreeneryMode(", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(mode, r"(?s)VerifyMapStillSettled.*yield return Capture\(filename\).*VerifyMapStillSettled")

    def test_no_protocol_change(self):
        wire = (ROOT / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertNotRegex(wire, r"(?i)greenery|bryantpark|planttint")
