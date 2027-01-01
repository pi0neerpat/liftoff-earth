"""Offline Phase 3 fixtures for the Viewer’s prewarmed Fulton arena tiles."""
import json
import math
from pathlib import Path
import re
import unittest

if __package__:
    from . import build_greenery_pack as g
else:
    import build_greenery_pack as g


ASSETS = Path(__file__).resolve().parents[1] / "src/GoogleEarthViewer/Assets"
BUNDLE = ASSETS / "Resources/ArenaTiles"
SCRIPTS = [ASSETS / "Scripts" / f"ArenaTile{name}.cs" for name in ("Fetcher", "Streamer")]
CENTER = (10472, 25331)
# Slippy Y increases southward. Atlas rows and loaded-mask bits start in the southwest.
GRID = [(x, y) for y in (25332, 25331, 25330) for x in range(10471, 10474)]
WEST = (10470, 25331)


class TileTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.manifest = json.loads((BUNDLE / "sf_z16_manifest.json").read_text())
        cls.tiles = {xy: g.decode_pack((BUNDLE / f"z16_{xy[0]}_{xy[1]}.bytes").read_bytes())
                     for xy in GRID + [WEST]}

    def test_slippy_grid(self):
        self.assertEqual(g.latlon_to_tile(37.7718, -122.4750, 16), CENTER)
        for span, expected in zip(g.tile_ground_size_m(*CENTER), (483.96, 481.93)):
            self.assertTrue(480 <= span <= 486)
            self.assertAlmostEqual(span, expected, delta=.01)
        for point in ((37.7718, -122.475), (35.68, 139.69), (51.5, -.12), (-33.87, 151.21),
                      (0, 0), (84, -179.99), (-84, 179.99)):
            with self.subTest(point=point):
                tile = g.latlon_to_tile(*point, 16)
                self.assertEqual(g.latlon_to_tile(*g.tile_center_latlon(*tile, 16), 16), tile)

    def test_shared_edges(self):
        grids = {xy: g._project_tile_grid(*xy, 129) for xy in self.tiles}
        edges = 0
        for x, y in grids:
            a = x, y
            for b, east in (((x+1, y), True), ((x, y-1), False)):
                if b not in grids:
                    continue
                edges += 1
                with self.subTest(a=a, b=b):
                    i = 0 if east else 1
                    self.assertEqual(g.tile_mercator_bounds(*a)[i+2], g.tile_mercator_bounds(*b)[i])
                    self.assertEqual(g.tile_wgs84_bounds(*a)[3-i], g.tile_wgs84_bounds(*b)[1-i])
                    end = slice(128, None, 129) if east else slice(-129, None)
                    start = slice(0, None, 129) if east else slice(129)
                    for axis in (0, 1):
                        edge = grids[a][axis][end]
                        self.assertEqual(len(edge), 129)
                        self.assertEqual(edge.tobytes(), grids[b][axis][start].tobytes())
                    left, right = self.tiles[a]["dem"][end], self.tiles[b]["dem"][start]
                    self.assertEqual((len(left), len(right)), (129, 129))
                    self.assertLessEqual(max(abs(u-v) for u, v in zip(left, right)), .02)
        self.assertEqual(edges, 12 + 1)

    def test_manifest_and_packs(self):
        m = self.manifest
        self.assertEqual((m["zoom"], tuple(m["center_tile"]), m["grid"]), (16, CENTER, [3, 3]))
        self.assertCountEqual([(t["x"], t["y"]) for t in m["tiles"]], self.tiles.keys())
        self.assertCountEqual([t["filename"] for t in m["tiles"]], [p.name for p in BUNDLE.glob("z16_*.bytes")])
        self.assertTrue(1_000_000 < sum(t["compressed_size"] for t in m["tiles"]) < 6_000_000)
        for t in m["tiles"]:
            xy = t["x"], t["y"]
            with self.subTest(tile=xy):
                p = self.tiles[xy]
                self.assertEqual(t["filename"], f"z16_{xy[0]}_{xy[1]}.bytes")
                with (BUNDLE / t["filename"]).open("rb") as pack:
                    self.assertEqual(pack.read(8), b"GRPK\x03\x00\x00\x00")
                self.assertEqual(p["compressed_size"], t["compressed_size"])
                self.assertEqual((p["center_lat"], p["center_lon"]), g.tile_center_latlon(*xy))
                self.assertEqual((p["mask_res"], p["dem_res"], p["arena_version"], p["arena_flags"]),
                                 (512, 129, 3, 14))
                for key in ("arena_rgba", "arena_extra_rgba", "roads", "crosswalks", "buildings",
                            "species_table", "tree_meta", "shrub_meta"):
                    self.assertIn(key, p)

                def pixel(u, v, *_):
                    return 4 * (round(v * 511) * 512 + round(u * 511))

                surfaces = [p["arena_rgba"][pixel(*a)] for a in p["anchors"]]
                self.assertGreaterEqual(len(surfaces), 5)
                self.assertEqual(set(surfaces) - {216, 0, 64}, set())
                stats = t["stats"]
                with self.subTest(channel="park alpha"):
                    alpha = p["arena_extra_rgba"][3::4]
                    self.assertLessEqual(set(alpha), {0, 255})
                    parks = alpha.count(255)
                    self.assertEqual(parks, stats["soft_pixels"])
                    if xy == (10473, 25330):
                        self.assertEqual(parks, 0)
                    elif xy[1] == 25332:
                        self.assertEqual(parks, len(alpha))
                    elif xy == CENTER:
                        self.assertTrue(100_000 < parks < 220_000)
                with self.subTest(section="junctions"):
                    junctions = [c[5] for c in p["crosswalks"] if c[4] == 0]
                    self.assertTrue(all(degree >= 3 for degree in junctions))
                    if xy == CENTER:
                        self.assertGreaterEqual(len(junctions), 10)
                self.assertEqual(stats["anchor_other_count"], 0)
                self.assertEqual(stats["anchor_road_count"], surfaces.count(216))
                self.assertEqual(stats["anchor_park_count"], len(surfaces) - surfaces.count(216))
                for kind in ("trees", "shrubs"):
                    self.assertFalse(any(p["mask"][pixel(*a)+1] == 128 for a in p[kind]), kind)

    def test_atlas_packing(self):
        for key in ("mask", "arena_rgba", "arena_extra_rgba"):
            atlas = bytearray(4 * 1536**2)
            for slot, xy in enumerate(GRID):
                src = self.tiles[xy][key]
                self.assertEqual(len(src), 4 * 512**2)
                for row in range(512):
                    start = 4 * ((slot//3 * 512 + row) * 1536 + slot%3 * 512)
                    atlas[start:start+2048] = src[row*2048:(row+1)*2048]
            self.assertEqual(len(atlas), 4 * 1536**2)
            for row in range(1536):
                base = row%512 * 2048
                expected = b"".join(self.tiles[xy][key][base:base+2048]
                                    for xy in GRID[row//512*3:row//512*3+3])
                self.assertEqual(atlas[row*6144:(row+1)*6144], expected)

        dem = [math.nan] * 385**2
        for slot, xy in enumerate(GRID):
            src = self.tiles[xy]["dem"]
            for row in range(129):
                start = (slot//3 * 128 + row) * 385 + slot%3 * 128
                dem[start:start+129] = src[row*129:(row+1)*129]
        self.assertEqual(len(dem), 148225)
        self.assertTrue(all(map(math.isfinite, dem)))
        # Later slots own the shared vertex, including the four-way intersections.
        for seam in (128, 256):
            for k in range(385):
                for x, z in ((seam, k), (k, seam)):
                    col, row = min(x//128, 2), min(z//128, 2)
                    src = self.tiles[GRID[row*3+col]]["dem"]
                    self.assertEqual(dem[z*385+x], src[(z-row*128)*129 + x-col*128])


def smoothstep(distance):
    t = min(1, max(0, distance / 25))
    return t*t*(3-2*t)


def fade(x, y, mask=511, active=True, side=484):
    """ArenaFade3x3 in region metres, with active representing _ArenaLoadedMask[2].w."""
    if not active:
        return smoothstep(side/2 - max(abs(x), abs(y)))

    def loaded(i, j):
        return 0 <= i < 3 and 0 <= j < 3 and mask & (1 << (3*j+i))

    gx, gy = x/side + 1.5, y/side + 1.5
    i, j = math.floor(gx), math.floor(gy)
    if not loaded(i, j):
        return 0
    u, v = gx-i-.5, gy-j-.5
    sx, sy = (-1 if u < 0 else 1), (-1 if v < 0 else 1)
    dx, dy = (.5-abs(u))*side, (.5-abs(v))*side
    return smoothstep(min(25, dx if not loaded(i+sx, j) else 25,
                          dy if not loaded(i, j+sy) else 25,
                          math.hypot(dx, dy) if not loaded(i+sx, j+sy) else 25))


class FadeTests(unittest.TestCase):
    def test_full_grid(self):
        # Even fully loaded seams fade within 25 m of the outer perimeter at ±726 m.
        for seam in (-242, 242):
            for k in range(-701, 702):
                self.assertAlmostEqual(fade(k, seam), 1)
                self.assertAlmostEqual(fade(seam, k), 1)
        for sign in (-1, 1):
            for swap in (False, True):
                values = []
                for d in range(26):
                    edge = sign*(726-d)
                    value = fade(0, edge) if swap else fade(edge, 0)
                    self.assertAlmostEqual(value, smoothstep(d))
                    values.append(value)
                self.assertEqual(values, sorted(values))

    def test_partial_grid(self):
        missing_east = 511 ^ (1 << 5)
        for d in range(26):
            self.assertAlmostEqual(fade(242-d, 0, missing_east), smoothstep(d))
        for point in ((-242, 0), (0, -242), (0, 242)):
            self.assertEqual(fade(*point, missing_east), 1)
        for slot in range(9):
            for dx in (-241, 0, 241):
                for dy in (-241, 0, 241):
                    self.assertEqual(fade((slot%3-1)*484+dx, (slot//3-1)*484+dy, 511 ^ (1 << slot)), 0)
        missing_ne = 511 ^ (1 << 8)
        for k in (0, 100, 217):
            self.assertAlmostEqual(fade(242, k, missing_ne), 1)
            self.assertAlmostEqual(fade(k, 242, missing_ne), 1)
        self.assertAlmostEqual(fade(236, 234, missing_ne), .352)  # 6/8/10 m triangle
        self.assertAlmostEqual(fade(227, 222, missing_ne), 1)
        self.assertEqual(fade(242, 242, missing_ne), 0)

    def test_legacy_fallback(self):
        for point, expected in [((0, 0), 1), ((-232, 100), .352), ((0, 242), 0), ((0, -300), 0)]:
            self.assertAlmostEqual(fade(*point, mask=0, active=False), expected)


class ViewerContracts(unittest.TestCase):
    def test_asset_guids(self):
        guids = {}
        for meta in ASSETS.rglob("*.meta"):
            match = re.search(r"^guid: (\S+)", meta.read_text(), re.M)
            if match:
                guid = match[1].lower()
                self.assertNotIn(guid, guids, f"{meta} duplicates {guids.get(guid)}")
                guids[guid] = meta
        for asset in [BUNDLE, *SCRIPTS, *BUNDLE.rglob("*")]:
            if asset.suffix == ".meta":
                self.assertTrue(asset.with_suffix("").exists(), f"Orphaned metadata: {asset}")
                continue
            self.assertRegex(Path(str(asset)+".meta").read_text(), r"(?m)^guid: [0-9a-fA-F]{32}$")

    def test_sources(self):
        fetcher, streamer = (p.read_text() for p in SCRIPTS)
        for source in (fetcher, streamer):
            self.assertIn("namespace LiftoffPassthru", source)
            # The Overpass JSON parser contains literal opening and closing braces.
            code = re.sub(r"""//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])'""",
                          "", source, flags=re.S)
            depth = 0
            for brace in re.findall("[{}]", code):
                depth += 1 if brace == "{" else -1
                self.assertGreaterEqual(depth, 0)
            self.assertEqual(depth, 0)
            self.assertNotIn("tile.googleapis.com", source.lower())
        for token in ("PlatformPaths.DataRoot", "UiTourRunner.SuppressDiskWrites", "ViewerBoot.IsQuitting",
                      "elevation-tiles-prod/terrarium", "dataforgood-fb-data.s3.amazonaws.com", "overpass-api.de",
                      "SemaphoreSlim", "CancellationTokenSource", '".tmp"', "File.Replace", "File.Move",
                      "0x4b505247", "0x334e5241", "0x33534452", "0x334f4942"):
            self.assertIn(token, fetcher)
        for token in ("ResearchTileCacheHost.Enabled", "Phase3Streaming", "AtlasMaskRes", "AtlasDemRes",
                      "_ArenaLoadedMask", "HlslFade3x3Snippet", "_ArenaLoadedMask[2].w", "length(d)",
                      "MaxTextureUploadsPerFrame", "Task.Run", "_hasDatumFit", "Reproject", "BuildCollisionSnapshot"):
            self.assertIn(token, streamer)

    def test_streaming_integration(self):
        streamer = SCRIPTS[1].read_text()
        region = (ASSETS / "Scripts/RegionGreenery.cs").read_text()
        tour = (ASSETS / "Scripts/UiTourRunner.cs").read_text()
        shader = (ASSETS / "Shaders/GreeneryCommon.cginc").read_text()
        fade = streamer.split("float side = _ArenaLoadedMask", 1)[1].split('}";', 1)[0]
        self.assertIn("float side = _ArenaLoadedMask" + fade, shader)
        self.assertIn("if (_ArenaLoadedMask[2].w < 0.5)", shader)
        for token in ("ArenaDebugConfig.Phase3Streaming", "_front.Tiles[4].Coord.Equals(_center)",
                      "_plane < 0 && !_dirty", "_owner.TourDatumLocked", "sampleTileDem = t.RoadMesh.SampleDem",
                      "new ArenaBuildings(_owner, t.Buildings, sampleTileDem)", '_terrain.SetVector("_SunDir", sunDir)',
                      "t.Mask != null && t.Arena != null", "FoliageLibrary.GenerateParkGrass(t.Mask, t.Arena",
                      "drawCalls += _foliage.LastDrawCalls", "grassDrawn += _foliage.LastGrassDrawn"):
            self.assertIn(token, streamer)
        for token in ("AddComponent<ArenaTileStreamer>()", "_streamer.UpdateStreaming(geo,",
                      "_streamer.BindShaderGlobals(true)", "_streamer.BindShaderGlobals(false)",
                      "_lastStreamCollisionKey.Value.center.Equals(_streamer.CenterCoord)",
                      "_lastStreamCollisionKey.Value.mask != _streamer.LoadedMask",
                      "ArenaCollisionProvider.SetSnapshot(_packSnapshot)", "_stats.treesTotal = _streamer.TotalTrees",
                      "FoliageLibrary.GenerateParkGrass(_pack.Mask, _pack.ArenaMask"):
            self.assertIn(token, region)
        self.assertEqual(region.count("_streamer.BuildCollisionSnapshot()"), 1)
        west = tour.split('const string west = "sf_multitile_west"', 1)[1].split("yield return CaptureSettledArena", 1)[0]
        self.assertIn("Mathf.Min(maxSeconds, Mathf.Max(0f, RemainingSeconds))", tour)
        self.assertIn("!ArenaTileStreamer.Instance.ReadyForFocus", tour)
        inspect = tour.split("IEnumerator Inspect(", 1)[1].split("yield return CaptureSettledArena", 1)[0]
        wait = "yield return WaitForStreamerReady(10f);"
        self.assertIn(f"{wait} yield return WaitForMapFullyLoaded(Mathf.Min(28f, RemainingSeconds)); {wait}",
                      " ".join(inspect.split()))
        self.assertIn("yield return WaitForMapFullyLoaded(westTimeout); " + wait, " ".join(west.split()))
        self.assertTrue(west.rstrip().endswith(wait))
        self.assertIn("File.Replace(temp, path, null)", tour)

    def test_hybrid_tile_preparation(self):
        fetcher, streamer = (" ".join(p.read_text().split()) for p in SCRIPTS)
        self.assertIn("_extra[j + 3] = _park[i] ? (byte)255 : (byte)0;", fetcher)
        self.assertIn("tile.Extra[i + 3] = tile.Mask[i + 2];", streamer)
        self.assertIn("arenaExtra: _pack.ArenaExtraMask", (ASSETS / "Scripts/RegionGreenery.cs").read_text())
        self.assertIn("Blocks?.Dispose(); RoadMesh?.Dispose();", streamer)
        prepare = streamer.split("void StepTilePreparation()", 1)[1].split("void BuildBlocks(", 1)[0]
        for token in ("arenaExtra: t.Extra", "hybridOnly != _foliageHybridOnly", "_foliageDirty = true;",
                      "if (_foliageHybridOnly)", "t.Extra[pixel + 3] >= 128 : t.Mask[pixel + 2] >= 128",
                      "if (!isPark || dBldg <= 2.5f) continue;", "Array.Resize(ref mergedPlants, plantIndex);"):
            self.assertIn(token, prepare)
        tour = (ASSETS / "Scripts/UiTourRunner.cs").read_text()
        capture = tour.split("IEnumerator CaptureArenaView(", 1)[1].split("yield return MeasureArena(", 1)[0]
        self.assertLess(capture.index("yield return Frames(2);"), capture.index("yield return WaitForStreamerReady(6f);"))

    def test_tile_draw_culling(self):
        draw = SCRIPTS[1].read_text().split("internal void Draw(", 1)[1].split("internal ArenaCollisionSnapshot", 1)[0]
        self.assertLess(draw.index("CalculateFrustumPlanes(camera, _planes)"), draw.index("for (int i = 0; i < 9; i++)"))
        self.assertLess(draw.index("if (!GeometryUtility.TestPlanesAABB(_planes, worldBounds)) continue;"),
                        draw.index("Graphics.DrawMesh(t.Floor"))
        self.assertRegex(draw, r"worldBounds\.SqrDistance\(new Vector3\(eye\.x, worldBounds\.center\.y, eye\.z\)\)"
                               r" <= 340f \* 340f\)\s*drawCalls \+= t\.Props\.Draw")

    def test_streaming_guards(self):
        fetcher, streamer = (" ".join(p.read_text().split()) for p in SCRIPTS)
        self.assertIn("Path.Combine(PlatformPaths.DataRoot(", fetcher)
        self.assertIn("CanWrite => !_stop.IsCancellationRequested && !ViewerBoot.IsQuitting "
                      "&& !UiTourRunner.SuppressDiskWrites", fetcher)
        self.assertIn("Save(string path, byte[] data) { if (!CanWrite) return;", fetcher)
        self.assertIn("File.WriteAllBytes(temp, data); if (!CanWrite) return; "
                      "if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);", fetcher)
        self.assertIn("if (!isActiveAndEnabled || !geo || !Phase3() || ResearchTileCacheHost.Enabled || ViewerBoot.IsQuitting) "
                      "{ Release(); return; }", streamer)
        release = streamer.split("private void Release()", 1)[1].split("private static Tile", 1)[0]
        self.assertIn("DatumOffset = _targetDatumOffset = _nextFit = 0;", release)
        self.assertIn("_hasDatumFit = false;", release)
        self.assertIn("if (!_hasDatumFit) { DatumOffset = _targetDatumOffset; _hasDatumFit = true; }", streamer)
        self.assertIn("if (Mathf.Abs(_targetDatumOffset - DatumOffset) > .015f) "
                      "DatumOffset += (_targetDatumOffset - DatumOffset) * "
                      "(1 - Mathf.Exp(-Time.unscaledDeltaTime / .65f));", streamer)
        for token in ("Mathf.Abs(DatumOffset - _foliageDatumOffset) > 0.05f", "BaseWorldChanged(_world, _foliageWorld)",
                      "_foliage.Reproject(_foliageFitted)", "UpdateDatum(); StepTilePreparation();",
                      "if (_lastPreparation == Time.frameCount) return;", "foreach (int i in DatumTileOrder)",
                      "tile.StitchedSlot != i", "!tile.StitchedCenter.Equals(_front.Center)",
                      "tile.StitchedNeighbors != neighbors"):
            self.assertIn(token, streamer)
        self.assertIn("_foliage.Draw(camera, 650, 320, _foliageFitted)", streamer)


if __name__ == "__main__":
    unittest.main()
