"""Source contracts and independent math fixtures. These do not execute Unity."""
import itertools
import math
from pathlib import Path
import re
import unittest


SRC = Path(__file__).resolve().parents[1] / "src"
ASSETS = SRC / "GoogleEarthViewer/Assets"
SCRIPTS = ASSETS / "Scripts"
PROVIDER = (SCRIPTS / "ArenaCollisionProvider.cs").read_text()
STREAM = (SCRIPTS / "WorldStream.cs").read_text()


class ArenaContracts(unittest.TestCase):
    def test_wire_and_capsule(self):
        wire = (SRC / "LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertRegex(wire, r"const ushort Version\s*=\s*2;")
        world = (SRC / "LiftoffPassthru/LiftoffSide/World.cs").read_text()
        self.assertIn("c.direction = (int)size.z", world)
        for token in ("Wire.ShapeCapsule", "Wire.CatTree", "size = new Vector3(trunkRadius, trunkHeight, 1f)",
                      "new Vector3(0, trunkHeight * 0.5f, 0)", "w.Write(item.Center); w.Write(item.Size)"):
            self.assertIn(token, STREAM)

    def test_unique_meta(self):
        meta = SCRIPTS / "ArenaCollisionProvider.cs.meta"
        guid = re.search(r"^guid: ([0-9a-f]{32})$", meta.read_text(), re.M).group(1)
        self.assertEqual(guid, "227c8025532c4b4ebd873611ab5f3fca")
        self.assertEqual([p for p in ASSETS.rglob("*.meta")
                          if re.search(rb"(?m)^guid: " + guid.encode() + rb"\s*$", p.read_bytes())], [meta])

    def test_reserved_ranges(self):
        source = STREAM + PROVIDER
        ranges = []
        for prefix in ("BoundaryWall", "ArenaGround", "ArenaBuilding", "ArenaTree"):
            offset = int(re.search(prefix + r"IdBase = int.MinValue \+ (\d+);", source)[1])
            count = 4 if prefix == "BoundaryWall" else int(re.search(prefix + r"IdCapacity = (\d+);", source)[1])
            start = -(2**31) + offset
            self.assertGreaterEqual(start, -(2**31) + 1)
            self.assertLess(start + count - 1, -2_147_000_000)
            self.assertGreater(count, 0)
            if ranges:
                self.assertLessEqual(ranges[-1].stop, start)
            ranges.append(range(start, start + count))
        self.assertIn("ArenaCollisionProvider.IsReservedId(item.Id)", STREAM)

    def test_gate_filter_and_generation(self):
        for token in ("ArenaDebugConfig.ArenaCollisions", "region.Ready", "region.IsArenaPack",
                      "GreeneryMode.ArenaModular", "GreeneryMode.ArenaHybrid", "snapshot != null",
                      "dBldg <= 0.6f && dh > 0.3f", "datumOffset / 0.05f", "geo.ecefToLocalMatrix",
                      "MaxFilteredCacheBytes = 32 * 1024 * 1024", "Evict(_fifo.Dequeue())",
                      "writer.Write(verts.Count)", "writer.Write(tris.Count)"):
            self.assertIn(token, PROVIDER)
        self.assertNotIn("new Mesh(", PROVIDER)
        for token in ("ShouldUseArenaCollisions(", "_arena.Reset()", "_arena.GetOrFilterTile(",
                      "_arena.TrimFiltered(_listed)", "_arena.TryGetSyntheticPayload(", "_arena.HasSyntheticKey("):
            self.assertIn(token, STREAM)

    def test_partial_atlas_ground(self):
        self.assertIn("Fitted = region.CollisionFrame", PROVIDER)
        self.assertIn("3 * Cell(northM) + Cell(eastM)", PROVIDER)
        self.assertIn("if (!Snapshot.ContainsRegionXZ((xs[x] + xs[x + 1])", PROVIDER)
        self.assertIn("if (_chunks[id] == null) continue;", PROVIDER)
        self.assertIn("TileOverlap.Inside && _arena.Snapshot.FullyLoaded", STREAM)

    def test_ground_path(self):
        ground = STREAM.split("private bool ComputeGroundReady(", 1)[1].split("private void AddTilesNear", 1)[0]
        self.assertLess(ground.index("ContainsRegionXZ"), ground.index("NearestTile("))
        for token in ("ArenaGroundReady(link", "snapshot.SampleDem(q.x, q.z)", "TrySampleBuildingRoofY",
                      "TrySampleHybridRoofY", "link.SendFloorY(groundY)", "CollectGroundChunks(q, GroundRadius",
                      "GroundMeshQuiet(chunk.Key", "_listed.Contains(key)", "_meshSent.Contains(key)",
                      "!_queued.Contains(key)", "now - requested > RequestQuiet"):
            self.assertIn(token, ground)


class ArenaMath(unittest.TestCase):
    def test_grid(self):
        size = 150
        n = math.ceil(size / 64)

        def cell(x):
            return min(n - 1, max(0, math.floor((x + size / 2) / 64)))

        def index(x, z):
            return cell(z) * n + cell(x)

        self.assertEqual([index(x, -75) for x in (-75, -11.01, -11, 53, 75)], [0, 0, 1, 2, 2])
        self.assertEqual(index(75, 75), 8)
        self.assertEqual(index(-75, -11), 3)
        self.assertEqual({index(x, z) for x in range(-75, 76) for z in range(-75, 76)}, set(range(9)))

    def test_bilinear_green_distance(self):
        rgba = bytes(c for g in (0, 255, 51, 204) for c in (31, g, 77, 255))

        def distance(u, v, span=8):
            u, v = (min(1, max(0, x)) for x in (u, v))
            green = sum(rgba[4 * (2 * j + i) + 1] / 255 * wx * wz
                        for i, wx in enumerate((1-u, u)) for j, wz in enumerate((1-v, v)))
            return (green * 2 - 1) * (span if span > 0.1 else 8)

        self.assertEqual(distance(-1, 0), -8)
        self.assertEqual(distance(2, 0, 0.1), 8)
        self.assertAlmostEqual(distance(0, 1), -4.8)
        self.assertAlmostEqual(distance(.25, .5), -3.2)
        self.assertAlmostEqual(distance(.5, .5), 0)

    def test_centroid_filter(self):
        def keep(xs, d_bldg, dh, modular=False):
            if abs(sum(xs) / 3) > 64:
                return True
            return not modular and d_bldg <= 0.6 and dh > 0.3

        border = (62, 64, 66)
        self.assertTrue(keep(border, .6, .301))
        self.assertFalse(keep(border, .6, .3))
        self.assertFalse(keep(border, .601, 10))
        self.assertFalse(keep(border, -8, 10, True))
        for modular in (False, True):
            self.assertTrue(keep((62, 64, 67), 8, -1, modular))
        self.assertEqual([t for t in (border, (1, 2, 3)) if keep(t, 4, 0)], [])

    def test_modular_bounds(self):
        def classify(xs, ys, zs):
            corners = [(x + y, z) for x, y, z in itertools.product(xs, ys, zs)]
            axes = list(zip(*corners))
            if any(max(a) < -64 or min(a) > 64 for a in axes):
                return "Outside"
            return "Inside" if all(max(map(abs, a)) <= 64 for a in axes) else "Partial"

        self.assertEqual(classify((-64, 64), (0, 0), (-64, 64)), "Inside")
        self.assertEqual(classify((54, 60), (0, 5), (-3, 3)), "Partial")
        self.assertEqual(classify((-90, 90), (0, 1), (-90, 90)), "Partial")
        self.assertEqual(classify((0, 5), (0, 1), (-90, -65)), "Outside")

    def test_capsules(self):
        for crown, height, expected in ((0, .1, .15), (2, 8, .324), (1, 15, .468), (20, 5, .65)):
            radius = min(.65, max(.15, max(1.35 * crown, .26 * height) * .12))
            trunk = max(2 * radius, height * .65)
            self.assertAlmostEqual(radius, expected)
            self.assertGreaterEqual(trunk, 2 * radius)


if __name__ == "__main__":
    unittest.main()
