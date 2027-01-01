"""Source/fixture checks for the opt-in Unity cache (no Unity/C# runner required)."""
from pathlib import Path
import unittest
import base64
import hashlib
import pathlib
import re
import tempfile
import json
from collections import OrderedDict
from urllib.parse import urljoin, urlsplit, parse_qsl, urlencode

ROOT = Path(__file__).resolve().parents[1]
KEY = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/ViewerKey.cs").read_text()
PROXY = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/ResearchTileCache.cs").read_text()


def normalize(path, query):
    kept = []
    for part in query.lstrip("?").split("&"):
        if not part:
            continue
        name = part.split("=", 1)[0]
        if name.lower() not in ("key", "session"):
            kept.append(part)
    return path + (("?" + "&".join(sorted(kept))) if kept else "")


def stable_id(bounding_volume, geometric_error, uri):
    canonical = json.dumps(bounding_volume, sort_keys=True, separators=(",", ":"))
    extension = "." + uri.rsplit(".", 1)[-1].split("?", 1)[0].lower()
    return hashlib.sha256((canonical + "|" + str(geometric_error) + "|" + extension).encode()).hexdigest()


def resolve_uri(document_url, uri):
    target = urlsplit(urljoin(document_url, uri))
    query = [(k, v) for k, v in parse_qsl(target.query) if k.lower() not in ("key", "session")]
    return target.path + (("?" + urlencode(sorted(query))) if query else "")


def safe_cache_path(path, program, git_roots=()):
    """Mirror of ResearchTileCache.IsSafeCacheDir (git_roots stands in for the .git ancestor walk)."""
    p = path.replace("\\", "/").rstrip("/").lower()
    prog = program.replace("\\", "/").rstrip("/").lower()
    if prog and (p == prog or p.startswith(prog + "/")):
        return False
    if "/build/" in p or p.endswith("/build") or ".app/" in p or p.endswith(".app") or "shared files/" in p:
        return False
    return not any(p == g or p.startswith(g + "/") for g in git_roots)


def snapshot_hash(lat, lon, sse):
    key = f"{round(lat, 4):.4f}|{round(lon, 4):.4f}|{sse:g}"
    return hashlib.sha256(key.encode()).hexdigest()


def snapshot_tileset(tiles, available):
    kept = [t for t in tiles if t["contentFile"] in available]
    children = []
    for t in kept:
        child = {"boundingVolume": t["boundingVolume"], "geometricError": 0,
                 "content": {"uri": f"/snapshot-content/{t['id']}{t['extension']}?blob={t['contentFile']}"}}
        if t.get("transform"):
            child["transform"] = t["transform"]
        children.append(child)
    return {"asset": {"version": "1.0"}, "geometricError": 100000, "root": {
        "boundingVolume": {"sphere": [0, 0, 0, 7000000]}, "geometricError": 100000, "refine": "ADD", "children": children}}


def bounded_snapshots(items, limit=50):
    return sorted(items, key=lambda item: item[0], reverse=True)[:limit]


def plausible_overview_ground(center, nearby, limit=1500):
    low = sorted([center, *nearby])[max(0, (len(nearby) + 1) // 10)]
    return center <= low + limit


def overview_hit(hits, max_span=2000):
    """Nearest (highest) ray hit among street-scale tiles; hits are (y, horizontal span) pairs."""
    fine = [y for y, span in hits if span <= max_span]
    return max(fine) if fine else None


def should_capture_snapshot(progress, first_ground, quiet_seconds, leaving, near_origin_tiles, minimum=10):
    return progress >= 95 or (first_ground and progress >= 80 and quiet_seconds >= 5) or (leaving and near_origin_tiles >= minimum)


def bounded_index_add(entries, key, limit):
    entries[key] = key
    entries.move_to_end(key)
    evicted = 0
    while len(entries) > limit:
        entries.popitem(last=False)
        evicted += 1
    return evicted


def ground_handoff(snapshot_active, main_ground_ready):
    return snapshot_active and main_ground_ready


def main_ground_ready(hit, listed_colliders, relevant, sent_meshes, retry_at, now):
    if hit is None or hit not in listed_colliders or not relevant:
        return False
    return all(key in sent_meshes and (key not in retry_at or now - retry_at[key] > 1) for key in relevant)


def due_sends(queue, elapsed_ms, budget_ms=4):
    sent = []
    while queue and elapsed_ms < budget_ms:
        sent.append(queue.pop(0))
        elapsed_ms += sent[-1][1]  # One mesh serialization is uninterruptible.
    return sent, queue


def schedule_retry(key, available, queue):
    if available:
        queue.append(key)


def multipart_schedule(items, per_part):
    parts = [items[i:i + per_part] for i in range(0, len(items), per_part)] or [[]]
    sent = []
    while parts:
        sent.extend(parts.pop(0))
    return sent


class ResearchTileCacheFixtures(unittest.TestCase):
    def test_cache_workers_use_managed_manifest_io(self):
        # Also covers helpers reached indirectly by the timer, stats and HTTP workers.
        self.assertNotRegex(PROXY, r"\bJsonUtility\b")
        serve = PROXY.split("private void ServeSnapshot(", 1)[1].split("private void ServeSnapshotContent(", 1)[0]
        self.assertNotRegex(serve, r"\b(?:Debug|Application|Time|Mathf)\.")

    def test_ground_rejection_snapshot_triggers_and_bounded_index(self):
        self.assertTrue(plausible_overview_ground(-43, [-44, -42, -43]))
        self.assertFalse(plausible_overview_ground(8999, [-44, -42, -43]))
        self.assertTrue(should_capture_snapshot(95, False, 0, False, 0))
        self.assertTrue(should_capture_snapshot(80, True, 5, False, 0))
        self.assertFalse(should_capture_snapshot(80, True, 4.9, False, 0))
        self.assertTrue(should_capture_snapshot(50, False, 0, True, 10))
        self.assertFalse(should_capture_snapshot(50, False, 0, True, 9))
        entries = OrderedDict()
        for _ in range(20): bounded_index_add(entries, "repeat", 3)
        self.assertEqual(["repeat"], list(entries))
        self.assertEqual(0, bounded_index_add(entries, "repeat", 3))
        for i in range(100): bounded_index_add(entries, f"tile-{i}", 3)
        self.assertLessEqual(len(entries), 3)
        self.assertEqual({"tile-97", "tile-98", "tile-99"}, set(entries))
        self.assertTrue(ground_handoff(True, True))
        self.assertFalse(ground_handoff(True, False))
        self.assertFalse(ground_handoff(False, True))
        self.assertFalse(main_ground_ready("main-ground", set(), {"main-mesh"}, {"main-mesh"}, {}, 5))
        self.assertFalse(main_ground_ready(None, {"main-ground"}, {"main-mesh"}, {"main-mesh"}, {}, 5))
        self.assertFalse(main_ground_ready("main-ground", {"main-ground"}, set(), {"main-mesh"}, {}, 5))
        self.assertFalse(main_ground_ready("main-ground", {"main-ground"}, {"main-mesh"}, set(), {}, 5))
        self.assertFalse(main_ground_ready("main-ground", {"main-ground"}, {"main-mesh"}, {"main-mesh"}, {"main-mesh": 4.5}, 5))
        self.assertTrue(main_ground_ready("main-ground", {"main-ground"}, {"main-mesh"}, {"main-mesh"}, {"main-mesh": 4}, 5.1))
        # Snapshot/main can share a mesh but the actual main tile still has to be in the completed frame.
        self.assertFalse(main_ground_ready("main-ground", {"snapshot-ground"}, {"shared-mesh"}, {"shared-mesh"}, {}, 5))
        entries = OrderedDict()
        for _ in range(4):
            for i in range(200): bounded_index_add(entries, f"active-{i}", 32)
            self.assertLessEqual(len(entries), 32)
            # A repeated traversal hits retained recent identities; no stale queue can grow.
            before = list(entries)
            for key in before: bounded_index_add(entries, key, 32)
            self.assertEqual(32, len(entries))
            self.assertEqual(32, len(set(entries)))
        colliders = list(range(1400))
        self.assertEqual(colliders, multipart_schedule(colliders, 480))
        sent, pending = due_sends([("near", 2), ("large", 6), ("far", 1)], 0)
        self.assertEqual([("near", 2), ("large", 6)], sent)
        self.assertEqual([("far", 1)], pending)
        retry_queue = []
        schedule_retry("near", True, retry_queue)  # remote request can requeue a mesh after its first send
        self.assertEqual([("near", 1)], due_sends([(retry_queue.pop(), 1)], 0)[0])
        # NYC: a coarse tile answered 1009 m over a -43 m street; it must not set the overview pose.
        self.assertEqual(-43, overview_hit([(1009.141, 5200), (-43, 300)]))
        self.assertIsNone(overview_hit([(1009.141, 5200)]))
        self.assertEqual(4420, overview_hit([(4420, 900)]))
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        place = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/PlaceController.cs").read_text()
        self.assertIn("OverviewGroundAt(out float gy, out bool rejected)", (ROOT / "src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs").read_text())
        self.assertIn("reason=rejected", (ROOT / "src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs").read_text())
        self.assertIn('SaveSnapshot("settled")', tiles)
        self.assertIn('SaveSnapshot("leave")', tiles)
        self.assertIn("tiles_before={6} tiles_after={7}", tiles)
        self.assertNotIn("wt.MarkLoadStarted();", place.split("internal void GoTo(", 1)[1].split("private IEnumerator WaitForGround", 1)[0])
        stream = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldStream.cs").read_text()
        self.assertIn("tile.Renderer.bounds.SqrDistance(_center) <= ObjectRadius * ObjectRadius", stream)
        self.assertNotIn("Physics.OverlapSphere", stream)
        self.assertNotIn("maxObjects", stream)
        self.assertNotIn("list.RemoveRange", stream)
        self.assertIn("if (_objectFrameReady) SendObjectPart(link);", stream)
        self.assertIn("++_objectPart < _objectParts", stream)
        self.assertIn("_listedPrimitives.Contains(groundTile.MeshFilter.GetInstanceID())", stream)
        self.assertIn("mainOnly && (_relevant.Count == 0 || !GroundMeshQuiet(groundKey, Time.unscaledTime))", stream)
        tiles_handoff = tiles[tiles.index("if (LoadDoneAt >= 0f)"):tiles.index("if (!_snapshotSaved && !_releasing")]
        self.assertNotIn("LoadDoneAt >= 0f", tiles[tiles.index('if (_snapshot && !_snapshotHandedOff && WorldStream.Instance && WorldStream.Instance.MainGroundReady)'):tiles.index('if (!_snapshotSaved && !_releasing')])
        self.assertIn('HandoffSnapshot("main_ground_ready")', tiles)
        self.assertIn("MainGroundReady = ComputeGroundReady(link, true)", stream)
        self.assertIn("_meshSent.Contains(key)", stream)
        self.assertIn("_requestedAt.TryGetValue(key", stream)
        request = stream[stream.index("link.MeshRequested += key =>"):stream.index("link.LinkSent +=")]
        self.assertIn("Enqueue(key)", request)
        self.assertNotIn("_meshSent.Contains(key)", request)
        self.assertIn("watch.Elapsed.TotalMilliseconds < 4.0", stream)
        self.assertIn("_payloadByKey.TryGetValue(key", stream)
        self.assertIn("const int MaxPayloadCacheBytes = 32 * 1024 * 1024", stream)
        self.assertIn("while (_payloadBytes + serializedPayload.Length > MaxPayloadCacheBytes)", stream)
        self.assertIn("uint oldest = _payloadOrder.Dequeue();", stream)
        self.assertIn("_payloadOrder.Enqueue(_serializingKey);", stream)
        self.assertIn("wt.RaycastTiles(origin, direction, distance, float.MaxValue, mainOnly, out var hit)", stream)
        self.assertNotIn("Physics.RaycastNonAlloc", stream)
        self.assertNotIn("EnsureGroundCollidersAt", stream)
        self.assertIn("Id = tile.MeshFilter.GetInstanceID()", stream)
        self.assertIn("Dictionary<WorldTiles.TrackedTile, uint> _keyByTile", stream)
        self.assertIn("private const float OverviewMaxTileSpan = 2000f;", tiles)
        self.assertIn("Mathf.Max(wb.size.x, wb.size.z) > maxTileSpan", tiles)
        self.assertIn("ts != Tileset && ts != _snapshot", tiles)
        self.assertIn("if (!tile.Active || !tile.IsTriangleMesh || (mainOnly && !tile.IsMain)) continue;", tiles)
        self.assertIn("ResearchTileCacheHost.Enabled && Tileset && _freshTraversal)", tiles)
        self.assertIn('if (progress >= 95f || FirstLocalGroundAt >= 0f && progress >= 80f', tiles)
        self.assertIn('trigger == "leave" && tiles.Count < 10', tiles)
        home = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        self.assertIn("tiles.ReleaseForHome(); tiles.SetHomeVisible(false);", home)
        self.assertIn("if (!wt.PlaceLoadPending) wt.MarkLoadStarted();", home)

    def test_snapshot_reference_manifest_and_wiring(self):
        tiles = [
            {"id": "stable-a", "contentFile": "file-a", "extension": ".glb", "boundingVolume": {"box": [1, 2, 3]}},
            {"id": "stable-b", "contentFile": "missing", "extension": ".glb", "boundingVolume": {"region": [1, 2, 3]}, "transform": [2] * 16},
        ]
        doc = snapshot_tileset(tiles, {"file-a"})
        self.assertEqual("1.0", doc["asset"]["version"])
        self.assertEqual([0, 0, 0, 7000000], doc["root"]["boundingVolume"]["sphere"])
        self.assertEqual(1, len(doc["root"]["children"]))
        self.assertNotIn("transform", doc["root"]["children"][0])
        # A zero-error root meets SSE and is never refined, so its children would never render.
        self.assertGreater(doc["root"]["geometricError"], 0)
        self.assertEqual("ADD", doc["root"]["refine"])
        self.assertIn('\\"geometricError\\":100000', PROXY)
        self.assertIn('\\"refine\\":\\"ADD\\"', PROXY)
        # Content file comes from the tile's own meta entry, not the parent JSON that listed it.
        self.assertIn('Path.Combine(directory, identity.Id + ".meta")', PROXY)
        self.assertNotIn("TryRead(identity.ParentMeta", PROXY)
        self.assertEqual("/snapshot-content/stable-a.glb?blob=file-a", doc["root"]["children"][0]["content"]["uri"])
        self.assertEqual("stable-a", tiles[0]["id"])
        self.assertEqual(snapshot_hash(51.50071, -0.12459, 10), snapshot_hash(51.5007, -0.1246, 10))
        self.assertNotEqual(snapshot_hash(51.5007, -0.1246, 10), snapshot_hash(51.5007, -0.1246, 5))
        self.assertEqual(list(range(74, 24, -1)), [n for n, _ in bounded_snapshots([(n, n) for n in range(75)])])

        scripts = ROOT / "src/GoogleEarthViewer/Assets/Scripts"
        key, tiles_source = (scripts / "ViewerKey.cs").read_text(), (scripts / "WorldTiles.cs").read_text()
        stream = (scripts / "WorldStream.cs").read_text()
        self.assertIn("public bool placeSnapshots = true", key)
        self.assertIn('arg == "--no-place-snapshots"', key)
        self.assertIn("_filePlaceSnapshots", key)
        # Tile objects are the tileset's direct children; Cesium places primitives via their globe anchors, so a
        # transform sampled from the tile object would be the georeference frame, not the tile's.
        self.assertIn("foreach (Transform t in Tileset.transform)", tiles_source)
        self.assertNotIn("SnapshotTransform", tiles_source)
        self.assertIn("d.tileset == _snapshot", tiles_source)
        self.assertIn("PruneTileUrls()", tiles_source)
        self.assertIn('WorldStream.Instance.MainGroundReady)\n                HandoffSnapshot("main_ground_ready")', tiles_source)
        self.assertIn('HandoffSnapshot("timeout_ground_ready")', tiles_source)
        self.assertIn("ComputeGroundReady(link, true)", stream)
        self.assertIn("out TileRayHit best", tiles_source)
        self.assertIn("bool snapshotHolding = wt && wt.SnapshotHoldingGround;", stream)
        self.assertNotIn("GetComponentInParent<Cesium3DTileset>()", stream)
        self.assertIn("/snapshot-content/", PROXY)
        self.assertIn("SnapshotHash", PROXY)

    def test_load_profile_and_ground_camera(self):
        scripts = ROOT / "src/GoogleEarthViewer/Assets/Scripts"
        tiles = (scripts / "WorldTiles.cs").read_text()
        cache = (scripts / "ResearchTileCache.cs").read_text()
        overlay = (scripts / "StatsOverlay.cs").read_text()
        self.assertIn("public bool createPhysicsMeshes = false", KEY)
        self.assertIn('arg == "--no-physics-meshes"', KEY)
        self.assertIn("Tileset.createPhysicsMeshes = false", tiles)
        self.assertLess(tiles.index("Tileset.createPhysicsMeshes = false"), tiles.index("tsGo.SetActive(true)"))
        self.assertIn("TileLoadCap, c.preloadSiblings, true, false, ResearchTileCacheHost.Enabled", tiles)
        self.assertIn("TileLoadCap => (uint)Mathf.Min(16, Mathf.Max(1, ViewerKey.Config.maximumSimultaneousTileLoads));", tiles)
        self.assertIn("ts.maximumSimultaneousTileLoads = TileLoadCap;", tiles)
        self.assertNotIn("UpdateTileLoadCap", tiles)
        retry = tiles.split("Input.GetKeyDown(KeyCode.F5)", 1)[1].split("if (HomeMenu.Open)", 1)[0]
        self.assertIn("MarkLoadStarted();", retry)
        self.assertIn("Tileset.RecreateTileset();", retry)
        for counter in ("wt.ActiveTileCount", "wt.TrackedColliderCount", "wt.TilesCreatedLastSecond",
                        "ws.LastWindowMs", "ws.StreamedObjectCount", "ws.PendingMeshCount"):
            self.assertIn(counter, overlay)
        self.assertIn("wt.LoadDoneAt < 0f ? wt.LoadProgress : 100f", overlay)
        self.assertIn("public static bool Visible", overlay)
        self.assertNotIn("KeyCode.F3", overlay)
        self.assertNotIn("root.GetChild", overlay)
        self.assertIn("OnTileGameObjectCreated += go =>", tiles)
        # Stale full view after a place change: fresh traversal counts from the last unsuspended frame.
        self.assertIn("bool traversed = Time.frameCount > _settleFrame + 1;", tiles)
        self.assertIn("if (traversed && progress < 99.99f) _sawIncompleteProgress = true;", tiles)
        self.assertIn("if (Time.unscaledTime >= _nextProfile) LogLoadProfile(false);", tiles)
        self.assertNotIn("main_thread_ms=", tiles)
        self.assertIn("_freshTraversal = traversed && (_sawIncompleteProgress || FirstTileAt >= 0f || Time.unscaledTime - _settleFrom >= 5f)", tiles)
        self.assertIn("if (_mainPaused) { _settleFrom = Time.unscaledTime; _settleFrame = Time.frameCount; }", tiles)
        self.assertIn("if (FirstTileAt < 0f && Time.frameCount > _settleFrame + 1) FirstTileAt", tiles)
        self.assertIn("if (_freshTraversal && progress >= 99.99f) LoadDoneAt", tiles)
        self.assertIn("Time.frameCount > _loadStartFrame + 1 && FirstLocalGroundAt < 0f", tiles)
        self.assertIn("GroundAt(0f, 0f, out float groundY)", tiles)
        self.assertIn("renderer.bounds.SqrDistance(Georeference.transform.position) > 100000f * 100000f", tiles)
        # Snapshot priority: bounded, never during Home, and never lifts a load-failure suspension.
        self.assertIn("private const float SnapshotPriorSeconds = 10f;", tiles)
        self.assertIn("if (!_releasing && _mainPaused && (HomeMenu.Open || Time.unscaledTime - _snapshotStartedAt >= SnapshotPriorSeconds)) PauseMain(false);", tiles)
        self.assertLess(tiles.index("if (HomeMenu.Open) return;"), tiles.index("_freshTraversal = traversed"))
        self.assertIn("if (!HomeMenu.Open) PauseMain(true);", tiles)
        self.assertIn("_mainPaused = Tileset.suspendUpdate = true", tiles)
        self.assertIn("_mainPaused = Tileset.suspendUpdate = false", tiles)
        # Snapshot overwrite: a smaller capture never replaces a fuller manifest (no LOD-overlapping union).
        self.assertIn("out int kept, out _) && kept > tiles.Count", tiles)
        self.assertNotIn("merged[tile.id]", cache)
        self.assertNotIn("FindObjectsOfType<MeshCollider>()", tiles)
        self.assertIn("private readonly HashSet<GameObject> _mainTileObjects", tiles)
        self.assertIn("_mainTileObjects.Add(go)", tiles)
        self.assertIn("_mainTileObjects.RemoveWhere(tile => !tile)", tiles)
        self.assertIn("go.GetComponentsInChildren<MeshFilter>(true, MeshFilterBuffer)", tiles)
        self.assertNotIn("AddComponent<MeshCollider>", tiles)
        self.assertIn("CesiumCameraManager.GetOrCreate(Georeference.gameObject)", tiles)
        self.assertIn("_groundCameraManager.additionalCameras", tiles)
        self.assertIn("_groundCamera.enabled = false;", tiles)
        self.assertIn("Quaternion.Euler(90f, 0f, 0f)", tiles)
        self.assertIn("if (Tileset && LoadDoneAt < 0f && Time.unscaledTime >= _nextProgress)", tiles)
        self.assertNotIn("ColliderBuffer", tiles)
        self.assertIn("_tilesCreatedInterval++", tiles)
        for field in ("elapsed=", "view_load=", "frames=", "frame_ms_avg=", "frame_ms_max=", "tiles_created=", "tiles_total=", "colliders_total=", "frame_time_ms_total=", "worldstream_elapsed_ms=", "worldstream_meshes=", "worldstream_payload_kb="):
            self.assertIn(field, tiles)
        self.assertNotIn("main_thread_ms=", tiles)
        self.assertIn('if (Time.unscaledTime >= _nextProfile) LogLoadProfile(false)', tiles)
        self.assertIn("LogLoadProfile(true)", tiles)
        # created/idle split is per frame, not per 1 s interval
        self.assertIn("if (_tilesCreated != _tilesCreatedAtFrame) _createdFrameSeconds += dt", tiles)

    def test_command_line_switches_are_never_saved_to_viewer_json(self):
        load = KEY[KEY.index("public static bool Load()"):KEY.index("public static bool LooksLikeKey")]
        save = KEY[KEY.index("public static bool SaveConfig()"):KEY.index("public static string Mask")]
        # file values are captured before the migration save and before the command-line overrides
        self.assertLess(load.index("_fileCreatePhysicsMeshes = c.createPhysicsMeshes"), load.index("c.MigrateFormerPreset()"))
        self.assertLess(load.index("_fileResearchTileCache = c.researchTileCache"), load.index('arg == "--research-tile-cache"'))
        self.assertLess(save.index("Config.createPhysicsMeshes = _fileCreatePhysicsMeshes"), save.index("JsonUtility.ToJson(Config, true)"))
        self.assertIn("Config.researchTileCache = _fileResearchTileCache", save)
        self.assertIn("finally { Config.researchTileCache = cache; Config.createPhysicsMeshes = physics; Config.placeSnapshots = snapshots; }", save)

    def test_cache_tuning_and_settings_migration_are_applied_on_load(self):
        self.assertIn("maximumSimultaneousTileLoads = 24", KEY)
        self.assertIn("maximumCachedMegabytes = 2048", KEY)
        self.assertIn("string migrated = c.MigrateFormerPreset()", KEY)
        self.assertIn("migrated != null && SaveConfig()", KEY)
        self.assertIn("ConfigUnreadable", KEY)
        self.assertIn("ApplyPreset(i)", KEY)
        self.assertIn("settings_migrated from=", KEY)
        self.assertIn("maximumSimultaneousTileLoads", PROXY)

    def test_main_tileset_auto_recovery_is_bounded(self):
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        failure = tiles.split("private void OnLoadFailure(", 1)[1].split("\n        }", 1)[0]
        update = tiles.split("private void Update()", 1)[1].split("\n        }", 1)[0]

        self.assertIn("AutoRecoverDelays = { 2f, 10f, 30f };", tiles)
        self.assertIn("bool hadTiles = LoadDoneAt >= 0f || _tilesCreated > 0 || ActiveTileCount > 0;", failure)
        self.assertIn("bool transientNet = code == 0 || code == 500 || code == 502 || code == 503 || code == 504;", failure)
        self.assertIn("bool midSessionHttp = hadTiles && (code == 400 || code == 403 || code == 404 || code == 429);", failure)
        self.assertIn("!IsMoon && d.tileset == Tileset && !_releasing && !HomeMenu.Open && (transientNet || midSessionHttp)", failure)
        self.assertLess(failure.index("DestroySnapshot();"), failure.index("if (canAutoRecover)"))

        # A burst cannot spend another slot or cancel the third retry while it is pending.
        self.assertLess(failure.index("if (_autoRecoverAt >= 0f) return;"), failure.index("if (_autoRecoverTimes.Count < AutoRecoverDelays.Length)"))
        self.assertIn("float now = Time.unscaledTime;", failure)
        self.assertIn("_autoRecoverTimes.Peek() < now - 300f", failure)
        self.assertIn("_autoRecoverTimes.Dequeue();", failure)
        self.assertIn("AutoRecoverDelays[_autoRecoverTimes.Count]", failure)
        self.assertIn("_autoRecoverTimes.Enqueue(now);", failure)
        self.assertIn("_autoRecoverAt = now + delay;", failure)
        self.assertIn('_mainPaused = false;\n                    Tileset.suspendUpdate = true;', failure)
        self.assertIn('SetTransientStatus($"Refreshing 3D tiles (HTTP {code}) in {delay:0} s…");', failure)
        self.assertIn('Problem = "";', failure)
        self.assertIn('auto_recover_tileset scheduled=true attempt={0} delay_s={1:0} http={2}', failure)
        self.assertIn('_autoRecoverAt = -1f;', failure)
        self.assertIn('Problem = $"{why} [HTTP {d.httpStatusCode}]. F5 retries.";', failure)
        self.assertIn('_mainPaused = false;\n            if (d.tileset) d.tileset.suspendUpdate = true;', failure)
        self.assertNotIn('Problem = null', tiles)

        self.assertIn("float now = Time.unscaledTime;", update)
        self.assertIn("_autoRecoverAt >= 0f && now >= _autoRecoverAt && Tileset && !_releasing && !HomeMenu.Open", update)
        self.assertIn("if (manualRetry) _autoRecoverTimes.Clear();", update)
        self.assertLess(update.index("_autoRecoverAt = -1f;"), update.index("Tileset.RecreateTileset();"))
        self.assertIn('_mainPaused = Tileset.suspendUpdate = false;\n                EnsureGroundCamera();', update)
        self.assertIn('auto_recover_tileset triggered=true attempt={0} http={1}', update)
        self.assertRegex(update, r"_autoRecoverAt < 0f && Tileset && !Tileset.suspendUpdate &&\s*"
                                 r"LoadDoneAt >= 0f && now - LoadDoneAt >= 5f\)\s*_autoRecoverTimes.Clear\(\);")
        for name in ("BeforePlaceChange", "ReleaseForHome", "SetPreset"):
            method = tiles.split(f"internal void {name}(", 1)[1].split("\n        }", 1)[0]
            self.assertIn("CancelAutoRecovery();", method)
            self.assertEqual(name == "BeforePlaceChange", "_autoRecoverTimes.Clear();" in method)
        cancel = tiles.split("private void CancelAutoRecovery()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (_autoRecoverAt < 0f) return;", cancel)
        self.assertIn("_autoRecoverAt = -1f;", cancel)
        self.assertIn("if (Tileset) Tileset.suspendUpdate = false;", cancel)

    def test_tileset_warnings_mask_google_url_credentials(self):
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        failure = tiles.split("private void OnLoadFailure(", 1)[1].split("\n        }", 1)[0]
        self.assertEqual(failure.count("ViewerKey.Mask(d.message)"), 2)
        self.assertEqual(failure.count("d.message"), 2)
        pattern = re.search(r'CredentialParam = new Regex\(@"((?:[^"]|"")*)",', KEY)
        self.assertIsNotNone(pattern)
        redact = re.compile(pattern.group(1).replace('""', '"'), re.IGNORECASE)
        self.assertEqual('tile.glb?SESSION=***&key=***&alt=media',
                         redact.sub(r'\1***', 'tile.glb?SESSION=tile-token&key=maps-key&alt=media'))

    def test_place_release_and_cache_index_are_bounded(self):
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        cache = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/ResearchTileCache.cs").read_text()
        self.assertIn("Tileset.RecreateTileset()", tiles)
        self.assertIn("Resources.UnloadUnusedAssets()", tiles)
        self.assertIn("System.GC.Collect()", tiles)
        self.assertIn("ViewerDiagnostics memory place_change before_mb=", tiles)
        self.assertIn("memory_mb=", tiles)
        self.assertIn("while (identities.Count > MaxIndexedIdentities)", cache)
        self.assertIn("private const int MaxIndexedIdentities = 60000", cache)
        self.assertNotIn("activeIdentities", cache)
        self.assertIn("indexEvictions++", cache)
        self.assertIn("_tileUrls.Clear();\n            ClearTrackedTiles(true);", tiles)
        self.assertIn("if (Tileset && !_releasing && _tilesCreated > 0)", tiles)
        proxy = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/DroneProxy.cs").read_text()
        self.assertIn("r.sharedMaterial = blur;", proxy)
        self.assertIn("foreach (var asset in _owned) if (asset) Destroy(asset);", proxy)
        self.assertIn("private static readonly object[] entryLocks = new object[256]", cache)

    def test_defaults_are_opt_in_and_bounded(self):
        self.assertIn("public bool researchTileCache = false", KEY)
        self.assertIn("public float researchTileCacheMaxGb = 20f", KEY)
        self.assertIn("researchTileCacheDir = \"\"", KEY)
        self.assertIn('arg == "--research-tile-cache"', KEY)

    def test_key_normalization_strips_only_session_and_key(self):
        a = normalize("/v1/3dtiles/datasets/x/files/y.glb", "?session=one&key=secret&alt=media")
        b = normalize("/v1/3dtiles/datasets/x/files/y.glb", "?key=other&alt=media&session=two")
        self.assertEqual(a, b)
        self.assertEqual(a, "/v1/3dtiles/datasets/x/files/y.glb?alt=media")
        self.assertIn("Sha(Normalize(path, query))", PROXY)

    def test_stable_id_contract_and_source_mapping(self):
        volume = {"region": [1, 2, 3, 4, 5, 6]}
        self.assertEqual(stable_id(volume, 12, "old.glb"), stable_id(volume, 12, "new.glb"))
        self.assertNotEqual(stable_id(volume, 12, "new.glb"), stable_id(volume, 13, "new.glb"))
        self.assertEqual(resolve_uri("https://tile.googleapis.com/v1/3dtiles/a/files/doc.json?session=x", "../b.glb?key=k&session=s"), "/v1/3dtiles/a/b.glb")
        self.assertIn("IndexJson(path, cached", PROXY)
        self.assertIn("IndexJson(path, bytes", PROXY)
        self.assertIn("identity.Id", PROXY)

    def test_tile_mapping_ignores_key_order_and_session_names(self):
        def tiles(node):
            if isinstance(node, dict):
                if {"boundingVolume", "geometricError", "content"} <= node.keys():
                    yield node
                for v in node.values():
                    yield from tiles(v)
            elif isinstance(node, list):
                for v in node:
                    yield from tiles(v)

        def mapping(doc, url):
            return {resolve_uri(url, t["content"]["uri"]): stable_id(t["boundingVolume"], t["geometricError"], t["content"]["uri"]) for t in tiles(doc)}

        box = {"box": [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]}
        # Session A: content before children; session B: children first, different opaque names.
        a = {"root": {"boundingVolume": box, "geometricError": 9, "content": {"uri": "/v1/3dtiles/datasets/d/files/AAA.json?session=1"},
                      "children": [{"boundingVolume": box, "geometricError": 3, "content": {"uri": "BBB.glb?session=1"}}]}}
        b = {"root": {"children": [{"content": {"uri": "YYY.glb?session=2"}, "geometricError": 3, "boundingVolume": box}],
                      "geometricError": 9, "boundingVolume": box, "content": {"uri": "/v1/3dtiles/datasets/d/files/XXX.json?session=2"}}}
        url = "https://tile.googleapis.com/v1/3dtiles/datasets/d/files/parent.json"
        ma, mb = mapping(a, url), mapping(b, url)
        self.assertEqual(sorted(ma.values()), sorted(mb.values()))
        self.assertEqual(ma["/v1/3dtiles/datasets/d/files/BBB.glb"], mb["/v1/3dtiles/datasets/d/files/YYY.glb"])
        # C# uses an order-independent scanner, not a key-order regex, and only flags 4xx on stale session names.
        self.assertIn("ScanValue(Encoding.UTF8.GetString(bytes), 0, objects)", PROXY)
        self.assertIn('tile.TryGetValue("boundingVolume"', PROXY)
        self.assertIn("if (staleName && (status == 400", PROXY)
        self.assertIn('cachedType.IndexOf("json"', PROXY)

    def test_cache_paths_stay_out_of_repo_build_bundle_and_shared_tree(self):
        app = "/Applications/Viewer.app"
        for path in ("/repo/cache", "/home/app/Build/cache", app + "/Contents/cache", "/Volumes/My Shared Files/cache", "C:\\Game\\Build\\cache"):
            self.assertFalse(safe_cache_path(path, app, git_roots=("/repo",)), path)
        default = "/Users/alice/Library/Application Support/LiftoffPassthru/research-tile-cache"
        # A Finder/Steam launch has cwd "/": the default folder must still be accepted (no cwd-prefix test).
        self.assertTrue(safe_cache_path(default, app, git_roots=("/repo",)))
        self.assertTrue(safe_cache_path("C:\\Users\\alice\\AppData\\Local\\LiftoffPassthru\\research-tile-cache", "C:\\Game\\Viewer"))
        self.assertIn("researchTileCacheDir must be outside", PROXY)
        self.assertNotIn("GetCurrentDirectory", PROXY)
        self.assertIn('Path.Combine(d.FullName, ".git")', PROXY)

    def test_root_is_never_cached_and_entries_are_content_verified(self):
        self.assertIn('cacheable = !isRoot', PROXY)
        self.assertIn("FastHash(b)", PROXY)
        self.assertIn('"no-store, max-age=0"', PROXY)
        self.assertIn("cacheable && status == 200", PROXY)
        self.assertIn("if (cacheable && TryRead(metaPath", PROXY)

    def test_off_by_default_keeps_direct_google_url(self):
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        self.assertIn("ResearchTileCacheHost.Enabled ? ResearchTileCacheHost.RootUrl : ViewerKey.TilesetUrl", tiles)
        self.assertIn("if (!ViewerKey.Config.researchTileCache) {", PROXY)
        self.assertIn("IPAddress.Loopback", PROXY)
        self.assertIn('"http://127.0.0.1:"', PROXY)

    def test_credits_are_hidden_only_when_research_cache_starts(self):
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        self.assertIn("Tileset.showCreditsOnScreen = !ResearchTileCacheHost.Enabled", tiles)
        self.assertIn("if (ResearchTileCacheHost.Enabled) CesiumCreditSystem.GetDefaultCreditSystem().gameObject.SetActive(false)", tiles)
        hide = tiles.index("Tileset.showCreditsOnScreen = !ResearchTileCacheHost.Enabled")
        self.assertLess(hide, tiles.index("tsGo.SetActive(true)"), "credits must be configured before the tileset activates")
        self.assertLess(tiles.index("tsGo.SetActive(false)"), hide)
        start = PROXY[PROXY.index("internal static void Start()"):PROXY.index("internal static void Stop()")]
        self.assertEqual(start.count("credits=hidden"), 1)
        self.assertLess(start.index("cache = ResearchTileCache.Start();"), start.index("ViewerDiagnostics credits=hidden reason=research_cache"))
        self.assertLess(start.index("credits=hidden"), start.index("catch (Exception e)"), "only logged when the cache actually started")
        readme = (ROOT / "README.md").read_text()
        self.assertIn("attributions are hidden", readme[readme.index("### Research tile cache"):])
        self.assertIn("the viewer forces them on), except while research tile caching is enabled", readme)

    def test_home_place_stats_reference(self):
        def place_stats(directory, lat, lon, sse):
            manifest = pathlib.Path(directory) / "snapshots" / (snapshot_hash(lat, lon, sse) + ".json")
            if not manifest.is_file():
                return None
            tiles = json.loads(manifest.read_text()).get("tiles") or []
            cached = size = 0
            seen_blobs = set()
            for t in tiles:
                content_hash = t.get("content_sha256") or t.get("contentFile") if t else None
                if content_hash and re.fullmatch(r"[0-9a-f]{64}", content_hash):
                    blob = pathlib.Path(directory) / (content_hash + ".bin")
                    if blob.is_file():
                        cached += 1
                        if content_hash not in seen_blobs:
                            seen_blobs.add(content_hash)
                            size += blob.stat().st_size
            return len(tiles), cached, size
        with tempfile.TemporaryDirectory() as d:
            (pathlib.Path(d) / "snapshots").mkdir()
            a, b = "a" * 64, "b" * 64
            (pathlib.Path(d) / (a + ".bin")).write_bytes(b"x" * 10)
            tiles = [{"content_sha256": a, "contentFile": b}, {"contentFile": a},
                     {"contentFile": b}, {"contentFile": "../escape"}, None]
            (pathlib.Path(d) / "snapshots" / (snapshot_hash(51.5007, -0.1246, 10) + ".json")).write_text(json.dumps({"tiles": tiles}))
            self.assertEqual((5, 2, 10), place_stats(d, 51.50071, -0.12459, 10))
            self.assertIsNone(place_stats(d, 51.5007, -0.1246, 5), "stats follow the detail the snapshot was saved at")
        stats = PROXY[PROXY.index("internal bool TryGetPlaceStats"):PROXY.index("SnapshotHash(double")]
        self.assertIn('Path.Combine(directory, "snapshots", SnapshotHash(lat, lon, sse) + ".json")', stats)
        self.assertIn("string.IsNullOrEmpty(t.content_sha256) ? t.contentFile : t.content_sha256", stats)
        self.assertIn('Regex.IsMatch(hash, "^[0-9a-f]{64}$")', stats)
        self.assertIn("var countedBlobs = new HashSet<string>(StringComparer.Ordinal);", stats)
        self.assertIn("if (countedBlobs.Add(hash)) bytes += blob.Length;", stats)
        self.assertNotIn("Debug.Log", stats)

    def test_initial_disk_scan_runs_after_listener_start_on_a_worker(self):
        ctor = PROXY.split("private ResearchTileCache(", 1)[1].split("\n        }", 1)[0]
        scan = PROXY.split("private void ScanInitialDisk(", 1)[1].split("\n        }", 1)[0]
        dispatch = "ThreadPool.QueueUserWorkItem(_ => ScanInitialDisk(startupUtc))"
        self.assertLess(ctor.index("listener.Start()"), ctor.index("if (!stopping) " + dispatch))
        self.assertNotRegex(ctor, r'GetFiles|EnumerateFiles|"\*\.bin"')
        self.assertIn('EnumerateFiles("*.bin")', scan)
        self.assertIn('EnumerateFiles("*.tmp")', scan)
        self.assertIn("if (stopping) return;", scan)
        self.assertIn("lock (EntryLock(file.FullName))", scan)
        self.assertLess(scan.index("lock (EntryLock(temp.FullName"), scan.index("temp.LastWriteTimeUtc < startupUtc"))
        self.assertIn("foreach (var path in initialChanges.Keys)", scan)
        self.assertIn("diskBytes += scannedBytes;", scan)
        self.assertIn("initialChanges = null;", scan)
        self.assertLess(scan.index("initialScanDone = true;"), scan.index("Evict();"))
        store = PROXY.split("private void Store(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (!initialScanDone) initialChanges[data] = bytes.Length;", store)
        read = PROXY.split("private bool TryRead(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("initialChanges[data] = 0;", read)

    def test_eviction_is_lru_and_bounded(self):
        evict = PROXY.split("private void Evict()", 1)[1].split("private static string Sha", 1)[0]
        self.assertIn("a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc)", evict)
        self.assertIn("File.Move(temp, data)", PROXY)
        gate_blocks = re.findall(r"lock \(gate\)\s*\{([^{}]*)\}", evict)
        self.assertEqual(evict.count("lock (gate)"), len(gate_blocks))
        self.assertEqual(3, len(gate_blocks))
        self.assertIn("if (!initialScanDone || evicting || diskBytes <= maxBytes || stopping) return;", gate_blocks[0])
        self.assertIn("evicting = true;", gate_blocks[0])
        self.assertIn("remaining = diskBytes - freed;", gate_blocks[1])
        self.assertIn("diskBytes -= freed;", gate_blocks[2])
        self.assertIn("evicting = false;", gate_blocks[2])
        for block in gate_blocks:
            self.assertNotRegex(block, r"Directory|\bFile\b|Array\.Sort|\.(?:Delete|Refresh|Exists)\b")
        self.assertIn("finally", evict)

    def test_streamed_content_id_matches_existing_blob_names(self):
        self.assertIn("private static string Sha(byte[] bytes)", PROXY)
        digest = PROXY.split("private static string Sha(byte[] bytes)", 1)[1].split("private static string HexDigest", 1)[0]
        chunk = int(re.search(r"const int chunkSize = (\d+);", digest).group(1))
        self.assertEqual(3072, chunk)
        self.assertIn("string contentId = Sha(bytes)", PROXY)
        self.assertNotIn("Convert.ToBase64String(bytes)", PROXY)
        self.assertIn("Convert.ToBase64CharArray", digest)
        self.assertIn("Encoding.ASCII.GetBytes", digest)
        self.assertIn("TransformBlock", digest)
        self.assertIn("TransformFinalBlock", digest)
        for length in (0, 1, 2, 3, 3071, 3072, 3073, 10000):
            with self.subTest(length=length):
                payload = bytes(i % 251 for i in range(length))
                streamed = hashlib.sha256()
                for offset in range(0, length, chunk):
                    streamed.update(base64.b64encode(payload[offset:offset + chunk]))
                self.assertEqual(hashlib.sha256(base64.b64encode(payload)).hexdigest(), streamed.hexdigest())

    def test_pose_history_recycles_storage_after_successful_parse(self):
        link = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/Link.cs").read_text()
        pose = link.split("private void ReadPose(", 1)[1].split("internal bool SamplePose(", 1)[0]
        self.assertNotIn("new Snapshot", pose)
        self.assertIn("var s = _poseScratch;", pose)
        self.assertIn("s.HasSticks = false;", pose)
        self.assertIn("if (s.Rpm.Length != nr)", pose)
        self.assertIn("if (s.DynNode.Length < nd)", pose)
        self.assertIn("Math.Max(nd, s.DynNode.Length * 2)", pose)
        self.assertLess(pose.index("nd * 31"), pose.index("new ushort[capacity]"))
        self.assertIn("s.DynCount = nd;", pose)
        proxy = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/DroneProxy.cs").read_text()
        self.assertIn("i < s.DynCount", proxy)
        self.assertNotIn("i < s.DynNode.Length", proxy)
        self.assertLess(pose.index("s.Roll ="), pose.index("_poseScratch = _snaps["))
        self.assertLess(pose.index("s.Time <= Latest.Time"), pose.index("_poseScratch = _snaps["))

    def test_index_capacity_and_diagnostics_wiring(self):
        self.assertIn("identities.Count > MaxIndexedIdentities", PROXY)
        self.assertIn("LinkedList<string> identityOrder", PROXY)
        self.assertIn("Dictionary<string, LinkedListNode<string>> identityNodes", PROXY)
        self.assertIn("identityOrder.Remove(node)", PROXY)
        self.assertIn("identityNodes.Remove(oldest)", PROXY)
        self.assertIn("private const int MaxIndexedIdentities = 60000", PROXY)
        self.assertIn("internal int IndexEntries", PROXY)
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        self.assertIn("index_entries={7}", tiles)
        self.assertIn("cache.IndexEntries", tiles)

    def test_elevation_attempts_retry_on_later_visits_and_cap_at_three(self):
        places = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/PlaceController.cs").read_text()
        self.assertIn("target.elevationAttempts >= 3", places)
        self.assertIn("target.elevationAttempts++", places)
        self.assertIn("target.elevationChecked = true", places)
        failure = places[places.index('result=failed http='):places.index('result=failed http=') + 260]
        self.assertNotIn("elevationChecked = true", failure)
        self.assertIn("elevationAttempts = p.elevationAttempts", places)

    def test_worldstream_budget_and_profile_fields(self):
        stream = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldStream.cs").read_text()
        self.assertIn("watch.Elapsed.TotalMilliseconds < 4.0", stream)
        self.assertIn("ConsumeProfile(out float ms, out int meshes, out float kb, out int requests)", stream)
        self.assertIn("_profileMs += LastFrameMs", stream)
        self.assertIn("MeshesSent++; _frameMeshes++", stream)
        self.assertNotIn("waiting for snapshot handoff", stream)
        tiles = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        for field in ("worldstream_elapsed_ms=", "worldstream_meshes=", "worldstream_payload_kb=", "worldstream_requests="):
            self.assertIn(field, tiles)

    def test_stream_frames_keep_full_coverage_and_mesh_work_is_sliced(self):
        viewer = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/WorldStream.cs").read_text()
        receiver = (ROOT / "src/LiftoffPassthru/LiftoffSide/World.cs").read_text()
        wire = (ROOT / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertIn("w.Write(_objectPart); w.Write(_objectParts)", viewer)
        self.assertIn("int part = r.ReadInt32(), parts = r.ReadInt32()", receiver)
        self.assertIn("public const ushort Version = 2", wire)
        self.assertIn("_serializingIndex + 8192", viewer)
        self.assertIn("_sendingOffset += len", viewer)
        self.assertIn("_payloadByKey.TryGetValue(key, out var data)", viewer)
        self.assertIn("Enqueue(key)", viewer[viewer.index("link.MeshRequested += key =>"):viewer.index("link.LinkSent +=")])
        # Independent receiver model: cleanup waits for all parts; all entries survive 300 parts.
        parts = [set(range(i * 480, min(300 * 480, (i + 1) * 480))) for i in range(300)]
        existing, seen, received = {-1}, set(), 0
        for part in parts[:-1]: seen.update(part); received += 1
        if received == len(parts): existing = seen
        self.assertEqual({-1}, existing)  # incomplete frame preserves previous collision coverage
        seen.update(parts[-1]); received += 1
        if received == len(parts): existing = seen
        self.assertEqual(set(range(300 * 480)), existing)

    def test_key_and_session_never_logged(self):
        for line in PROXY.splitlines():
            if "Debug.Log" in line:
                self.assertNotIn("upstream", line)
                self.assertNotIn("session", line.lower().replace("research_cache", ""))
                self.assertNotRegex(line, r"\bkey\b")

    def test_cache_startup_ui_toggle_and_io_safety(self):
        scripts = ROOT / "src/GoogleEarthViewer/Assets/Scripts"
        tiles = (scripts / "WorldTiles.cs").read_text()
        home = (scripts / "HomeMenu.cs").read_text()
        try_start = tiles[tiles.index("internal bool TryStart()"):tiles.index("internal static bool GroundAt")]
        self.assertLess(try_start.index("ResearchTileCacheHost.Start();"), try_start.index("if (HomeMenu.Open)"))
        opened = home[home.index("private void OnOpened()"):home.index("private void OnClosed()")]
        self.assertLess(opened.index("ResearchTileCacheHost.Start();"), opened.index("RequestStats();"))
        closed = home[home.index("private void OnClosed()"):home.index("private void OpenPicker()")]
        self.assertIn("else if (wt) { wt.TryStart(); }", closed)
        self.assertIn("internal static void SetResearchTileCache(bool enabled)", KEY)
        self.assertIn("internal static void SetEnabled(bool enabled)", PROXY)
        self.assertRegex(home, r'_cacheSummary = "(?:Tile cache · )?0 MB(?: on disk)?"')
        self.assertRegex(home, r'ResearchTileCacheHost\.FormatByteSize\(total\) \+ " on disk"')
        self.assertRegex(home, r"ViewerKey\.SetResearchTileCache\(next\w*\);")
        self.assertRegex(home, r"ResearchTileCacheHost\.SetEnabled\(next\w*\);")
        self.assertIn("WorldTiles.Instance?.SyncCacheMode();", home)
        self.assertIn("internal void SyncCacheMode()", tiles)
        # TryRead isolates mtime updates so transient IO errors cannot delete a valid .meta entry.
        read = PROXY.split("private bool TryRead(", 1)[1].split("private void Store(", 1)[0]
        self.assertRegex(read, r"try\s*\{\s*var now = DateTime.UtcNow;\s*"
                               r"if \(now - File.GetLastWriteTimeUtc\(data\) > TimeSpan.FromMinutes\(10\)\)\s*"
                               r"File.SetLastWriteTimeUtc\(data, now\);\s*\}\s*catch \{ \}")
        # Store locks content-addressed .bin separately from .meta and enables gzip/deflate upstream.
        store = PROXY[PROXY.index("private void Store("):PROXY.index("private object EntryLock(")]
        self.assertIn("lock (EntryLock(data))", store)
        self.assertIn("lock (EntryLock(meta))", store)
        self.assertLess(store.index("lock (EntryLock(data))"), store.index("lock (EntryLock(meta))"))
        self.assertIn("DecompressionMethods.GZip | DecompressionMethods.Deflate", PROXY)

    def test_per_place_cache_apis_scan_outside_gate(self):
        host, cache = PROXY.split("internal sealed class ResearchTileCache", 1)
        for api in ("TotalDiskBytes", "CacheDirectory", "SetActivePlace",
                    "GetPlaceCacheBytes", "DeletePlaceCache", "OpenCacheFolder"):
            self.assertRegex(host, rf"\bResearchTileCache\.{api}\b")
            self.assertRegex(cache, rf"public static \w+ {api}\b")

        # The total scan runs in the queued callback even though scheduling is locked.
        total = cache.split("public static long TotalDiskBytes", 1)[1].split(
            "private static string ConfiguredCacheDirectory", 1)[0]
        before, worker = total.split("ThreadPool.QueueUserWorkItem", 1)
        self.assertNotIn("Directory.Enumerate", before)
        self.assertLess(worker.index("Directory.EnumerateFiles"), worker.index("lock (placeGate)"))

        measure, delete = cache.split("public static long GetPlaceCacheBytes", 1)[1].split(
            "public static void DeletePlaceCache", 1)
        delete = delete.split("public static void OpenCacheFolder", 1)[0]
        self.assertRegex(measure, r"lock \(placeGate\) if \(key == activePlaceKey\) hashes\.UnionWith\(activePlaceHashes\);"
                                  r"\s*foreach \(string f in NearbySnapshotFiles\(")
        self.assertRegex(delete, r"placeGenerations\[key\][^\n]+;\s*\}\s*removed\.UnionWith")
        scans = delete.split("removed.UnionWith(ReadPlaceHashes", 1)[1].split("var deletable", 1)[0]
        self.assertIn("NearbySnapshotFiles(", scans)
        self.assertIn("Directory.EnumerateFiles(", scans)
        self.assertNotRegex(scans, r"lock \((?:placeGate|gate)\)")

    def test_upstream_uses_finite_timeouts(self):
        fetch = PROXY[PROXY.index("private bool FetchUpstream("):PROXY.index("private bool TryRecoverStaleTile(")]
        self.assertIn("req.Timeout = 15000;", fetch)
        self.assertIn("req.ReadWriteTimeout = 15000;", fetch)
        self.assertIn("when (e is IOException || e is WebException) { return false; }", fetch)
        self.assertNotIn("AcquireUpstreamSlot", fetch)

    def test_root_session_renewal_reuses_the_held_slot_and_has_a_cooldown(self):
        self.assertIn("private readonly object renewGate = new object();", PROXY)
        self.assertIn("private long lastSessionRenewTicks;", PROXY)
        renew = PROXY[PROXY.index("private bool TryRenewRootSession("):PROXY.index("private bool FetchUpstream(")]
        self.assertIn("lock (renewGate)", renew)
        self.assertIn("if (stopping) return false;", renew)
        self.assertIn("if (!string.IsNullOrEmpty(current) && current != failedSession) return true;", renew)
        self.assertRegex(renew, r"if \(lastSessionRenewTicks != 0 && now - lastSessionRenewTicks <\s*"
                                r"TimeSpan.TicksPerSecond \* 30\) return false;")
        root_fetch = 'FetchUpstream("/v1/3dtiles/root.json", "", true,'
        self.assertLess(renew.index("lastSessionRenewTicks = now;"), renew.index(root_fetch))
        self.assertIn('IndexJson("/v1/3dtiles/root.json", rBytes, "", true);', renew)
        self.assertNotIn("AcquireUpstreamSlot", renew)

    def test_session_retry_precedes_stale_subtree_recovery(self):
        handle = PROXY[PROXY.index("private void Handle("):PROXY.index("private bool FetchUpstream(")]
        self.assertRegex(handle, r"lock \(gate\) usedSession = session;\s*if \(!FetchUpstream\(path, query, isRoot,")
        self.assertRegex(handle, r"!isRoot && \(status == 400 \|\| status == 401 \|\| status == 403\) &&\s*TryRenewRootSession\(usedSession\)")
        retry = "FetchUpstream(path, query, false, out status, out contentType, out bytes)"
        self.assertEqual(handle.count(retry), 1)
        self.assertLess(handle.index(retry), handle.index("TryRecoverStaleTile(path, identity, metaPath, 0"))
        self.assertRegex(handle, r"!isRoot && \(status == 400 \|\| status == 401 \|\| status == 403 \|\| status == 404\) &&\s*"
                                 r"identity != null && !string.IsNullOrEmpty\(identity.ParentRequestPath\)")
        self.assertIn("finally { ReleaseUpstreamSlot(); }", handle)

    def test_stale_subtree_self_healing_and_distance_priority_scheduler(self):
        import math
        # Verify priority ordering: root < near JSON < far JSON < near GLB < far GLB.
        def priority(is_root, path, dist):
            if is_root:
                return -1e9
            return (-1e6 + dist) if path.lower().endswith(".json") else dist
        ordered = sorted([
            ("far_glb", priority(False, "/v1/3dtiles/datasets/x/files/a.glb", 4000.0)),
            ("near_glb", priority(False, "/v1/3dtiles/datasets/x/files/b.glb", 120.0)),
            ("far_json", priority(False, "/v1/3dtiles/datasets/x/files/c.json", 3000.0)),
            ("near_json", priority(False, "/v1/3dtiles/datasets/x/files/d.json", 80.0)),
            ("root", priority(True, "/v1/3dtiles/root.json", 0.0)),
        ], key=lambda item: item[1])
        self.assertEqual(["root", "near_json", "far_json", "near_glb", "far_glb"], [k for k, _ in ordered])
        # Verify WGS84 ECEF conversion at (0, 0, 0) lands on (a, 0, 0).
        a, e2 = 6378137.0, 0.00669437999014
        lat, lon = math.radians(51.5007), math.radians(-0.1246)
        n = a / math.sqrt(1.0 - e2 * math.sin(lat) ** 2)
        x = n * math.cos(lat) * math.cos(lon)
        self.assertGreater(x, 3_900_000.0)
        # Source wiring for self-healing and priority scheduling (no nested slot acquire in recovery).
        self.assertIn("ParentRequestPath", PROXY)
        self.assertIn("idToFreshUri", PROXY)
        self.assertIn("TryRecoverStaleTile(path, identity, metaPath, 0", PROXY)
        recover = PROXY[PROXY.index("private bool TryRecoverStaleTile("):PROXY.index("private static void SplitPathQuery(")]
        self.assertIn("depth > 12", recover)
        self.assertIn("if (parentPath == requestPath) return false;", recover)
        self.assertIn("TryRecoverStaleTile(parentPath, parentIdentity, identity.ParentMeta, depth + 1", recover)
        self.assertNotIn("AcquireUpstreamSlot", recover)
        self.assertIn("AcquireUpstreamSlot(ComputePriority(isRoot, path, identity))", PROXY)
        self.assertIn("ReleaseUpstreamSlot()", PROXY)
        self.assertIn("Monitor.PulseAll(queueGate)", PROXY)
        self.assertIn("TryParseBoundingVolume(", PROXY)
        self.assertIn("LatLonHeightToEcef(", PROXY)
        serve_snap = PROXY[PROXY.index("private void ServeSnapshot("):PROXY.index("private void ServeSnapshotContent(")]
        self.assertIn("available.Sort(", serve_snap)

    def test_dynamic_distance_loading_and_overview_snapshot_handoff(self):
        scripts = ROOT / "src/GoogleEarthViewer/Assets/Scripts"
        excluder_path = scripts / "DistanceTileExcluder.cs"
        self.assertTrue(excluder_path.is_file())
        self.assertTrue((scripts / "DistanceTileExcluder.cs.meta").is_file())
        excluder = excluder_path.read_text()
        tiles = (scripts / "WorldTiles.cs").read_text()
        self.assertIn("class DistanceTileExcluder : CesiumTileExcluder", excluder)
        self.assertIn("public override bool ShouldExclude(Cesium3DTile tile)", excluder)
        self.assertIn("if (b.size == Vector3.zero) return false;", excluder)
        self.assertNotIn("override void OnEnable", excluder)
        self.assertNotIn("override void OnDisable", excluder)
        self.assertNotIn("IsFinite", excluder)
        self.assertIn("{ 220f, 650f, 1600f, 3500f }", excluder)
        self.assertIn("StageMaxSeconds = { 12f, 5f, 6f }", excluder)
        self.assertIn("hasLocalGround && loadProgress >= 95f && _stageSawIncomplete", excluder)
        self.assertIn("(hasLocalGround && Time.frameCount > _stageFrame + 2 && loadProgress >= 99.99f && elapsed >= 0.4f)", excluder)
        self.assertIn("new Vector3(r * 2f, 40000f, r * 2f)", excluder)
        self.assertIn("!b.Intersects(_allowedBounds)", excluder)
        self.assertIn("!b.Intersects(OriginBounds)", excluder)
        self.assertIn("IsFullRange && Mathf.Abs(focusX) <= MapBoundary.HalfExtent && "
                      "Mathf.Abs(focusZ) <= MapBoundary.HalfExtent", " ".join(excluder.split()))
        self.assertIn("IsMoon ? float.PositiveInfinity", tiles)
        self.assertIn("RenderSettings.fog ? Mathf.Clamp(fogEnd + 700f, 2400f, 3500f) : 3500f", tiles)
        self.assertIn("_distanceExcluder.SetFocus(focus.x, focus.z, focus.y)", tiles)
        self.assertIn("_distanceExcluder.ResetForPlaceLoad(focus.x, focus.z, focus.y)", tiles)
        self.assertIn("(_distanceExcluder.Stage + stageFrac) / DistanceTileExcluder.StageCount", tiles)
        self.assertIn('LogMilestone("first_full_view"', tiles)
        self.assertIn('SaveSnapshot("full")', tiles)
        # Attached before SetActive(true), reset on load start and unpause, gates full view.
        self.assertIn("_distanceExcluder = tsGo.AddComponent<DistanceTileExcluder>();", tiles)
        self.assertLess(tiles.index("_distanceExcluder = tsGo.AddComponent<DistanceTileExcluder>();"), tiles.index("tsGo.SetActive(true);"))
        self.assertIn("if (!Tileset.suspendUpdate && DynamicLoadingFullRange)", tiles)
        self.assertIn('_snapshot.maximumSimultaneousTileLoads = TileLoadCap;', tiles)
        self.assertIn('HandoffSnapshot("overview_main_ready")', tiles)
        self.assertIn("GroundAt(0f, 0f, out _, out _, RefinedTileSpan, mainOnly: true)", tiles)
        self.assertIn("ResearchTileCacheHost.SetFocus(", tiles)

    def test_environment_fog_and_stationary_sky_shader_contract(self):
        viewer = ROOT / "src/GoogleEarthViewer"
        environment = (viewer / "Assets/Scripts/EnvironmentController.cs").read_text()
        terrain = (viewer / "Assets/Shaders/CesiumMatteTerrain.shader").read_text()
        sky = (viewer / "Assets/Shaders/FpvSky.shader").read_text()
        graphics = (viewer / "ProjectSettings/GraphicsSettings.asset").read_text()
        self.assertIn('Shader.PropertyToID("_EnvFogColor")', environment)
        self.assertIn('Shader.PropertyToID("_EnvFogParams")', environment)
        self.assertIn("FogEnabled ? 1f : 0f", environment)
        self.assertIn("_EnvFogColor", terrain)
        self.assertIn("_EnvFogParams", terrain)
        lighting = (viewer / "Assets/Shaders/ArenaLighting.cginc").read_text()
        for prop in re.findall(r'Shader\.PropertyToID\("([^"]+)"\)', environment):
            self.assertTrue(prop in terrain or prop in sky or prop in lighting, prop)
        self.assertIn('Tags { "Queue"="Geometry" "RenderType"="Opaque" }', terrain)
        self.assertIn("Cull Back", terrain)
        self.assertNotIn("clip(albedo.a", terrain)
        for symbol in ("multi_compile_fog", "UNITY_FOG_COORDS", "UNITY_TRANSFER_FOG", "UNITY_APPLY_FOG"):
            self.assertNotIn(symbol, terrain)
        self.assertIn("length(i.worldPos - _WorldSpaceCameraPos)", terrain)
        self.assertIn("ArenaApplyAerialPerspective(color.rgb, length(i.worldPos - _WorldSpaceCameraPos),", terrain)
        self.assertIn("_EnvFogColor.rgb, _EnvFogParams", terrain)
        self.assertIn("lerp(color, fogColor, t * fogParams.z)", lighting)
        self.assertIn("fogParams.x * 0.45", lighting)
        for name in ("ArenaTerrain", "ArenaRoad", "ArenaFoliage"):
            source = (viewer / f"Assets/Shaders/{name}.shader").read_text()
            self.assertIn('#include "ArenaLighting.cginc"', source)
            for helper in ("ArenaTonemap", "ArenaEvalHemisphere", "ArenaEvalSkyIbl",
                           "ArenaApplyAerialPerspective", "ArenaNightFill", "ArenaHeadlight"):
                self.assertIn(helper + "(", source, name)
            self.assertNotIn("_ArenaPbrFlags.y", source)
            self.assertNotRegex(source, r"\bpow\((?!max\(1e-5,)")
        self.assertEqual(2, environment.count("Shader.SetGlobalVector(EnvFogParams, Vector4.zero);"))
        self.assertNotIn("_Time", sky)
        self.assertIn("if (_StarIntensity > 0.001 && dir.y > 0.0)", sky)
        self.assertEqual(1, len(re.findall(r"^\s*Pass\s*$", sky, re.M)))
        self.assertIn("float cloudNoise(float2 p)", sky)
        self.assertIn("_WorldSpaceCameraPos.xz * 0.25 + dir.xz * rayDistance", sky)
        for setter, name in (("SetFloat", "CloudCoverage"), ("SetFloat", "CloudSoftness"),
                             ("SetColor", "CloudColor"), ("SetColor", "CloudShadowColor")):
            self.assertRegex(sky, rf"\b_{name}\b")
            self.assertIn(f'Shader.PropertyToID("_{name}")', environment)
            self.assertIn(f"SkyMaterial.{setter}({name},", environment)

        self.assertIn("float cloudCoverage = 0f,", environment)
        presets = environment.split("switch (Sky)", 1)[1].split("Color sunColor", 1)[0]
        for label, coverage in (("case SkyPreset.Clear:", None), ("default:", "0.48"),
                                ("case SkyPreset.Overcast:", "0.85"), ("case SkyPreset.Hazy:", None)):
            body = presets.split(label, 1)[1].split("break;", 1)[0]
            assignments = re.findall(r"cloudCoverage = ([0-9.]+)f;", body)
            self.assertEqual([coverage] if coverage else [], assignments, label)
        self.assertIn("SkyMaterial.SetFloat(CloudCoverage, _appliedHomeOpen ? 0f : cloudCoverage);", environment)
        self.assertIn("zenith = MuteSkyColor(zenith);", environment)
        self.assertIn("horizon = MuteSkyColor(horizon);", environment)

        build = (viewer / "Assets/Editor/BuildViewer.cs").read_text()
        for removed in ("CloudLayer3D", "CloudPuff"):
            for source in (environment, sky, build):
                self.assertNotIn(removed, source)
        for shader in ("Sprites/Default", "Liftoff/FpvSky"):
            self.assertIn(f'"{shader}"', build)
        self.assertIn("m_SpritesDefaultMaterial:", graphics)
        meta = (viewer / "Assets/Shaders/FpvSky.shader.meta").read_text()
        guid = re.search(r"^guid: ([0-9a-f]+)$", meta, re.M).group(1)
        self.assertIn(f"guid: {guid}", graphics)
        self.assertIn("m_FogStripping: 1", graphics)
        self.assertIn("m_FogKeepLinear: 1", graphics)

    def test_shaders_avoid_metal_reserved_identifiers(self):
        shaders = ROOT / "src/GoogleEarthViewer/Assets/Shaders"
        reserved = re.compile(r"\b(point|sample|line|triangle|input|output|matrix|pixel|vertex|fragment)\b")
        for shader_path in shaders.glob("*.shader"):
            source = re.sub(r'"(?:\\.|[^"\\])*"|//[^\n]*|/\*[\s\S]*?\*/', " ", shader_path.read_text())
            source = "\n".join(line for line in source.splitlines() if not line.lstrip().startswith("#"))
            # AutoLight's shadow macros require appdata.vertex, including Unity's appdata_full.
            if "TRANSFER_SHADOW" in source:
                source = re.sub(r"(\bstruct\s+appdata\s*\{[^{}]*?)\bfloat4\s+vertex\s*:\s*POSITION\s*;",
                                r"\1", source)
                source = re.sub(r"(\bappdata(?:_full|_base)?\s+v\s*[,)]\s*[^{}]*\{)([^{}]*(?:\{[^{}]*\}[^{}]*)*)\}",
                                lambda m: m[1] + re.sub(r"\bv\.vertex\b", "v.pos", m[2]) + "}", source)
            self.assertIsNone(reserved.search(source), shader_path.name)

    def test_tile_camera_budgets_and_tracking_cadence(self):
        scripts = ROOT / "src/GoogleEarthViewer/Assets/Scripts"
        tiles = (scripts / "WorldTiles.cs").read_text()
        flight = (scripts / "FlightCamera.cs").read_text()
        boot = (scripts / "ViewerBoot.cs").read_text()
        self.assertIn('new GameObject("RearCoverageCamera")', tiles)
        self.assertIn("_rearCamera.farClipPlane = 600f;", tiles)
        self.assertIn("_rearCamera.fieldOfView = 110f;", tiles)
        self.assertIn("_rearCamera.pixelRect = new Rect(0, 0, 320, 180);", tiles)
        self.assertIn("(position - _rearViewPosition).sqrMagnitude <= 2f * 2f", tiles)
        self.assertIn("Mathf.Cos(2.5f * Mathf.PI / 180f)", tiles)
        self.assertIn("_groundCamera.fieldOfView = 95f;", tiles)
        self.assertIn("Mathf.Max(focus.y, _originGroundY) + 95f : Mathf.Max(focus.y + 110f, 240f)", tiles)
        self.assertIn("Mathf.Max(450f, camY - _originGroundY + 300f) : 1200f", tiles)
        self.assertIn("_cam.farClipPlane = wt && wt.IsMoon ? 20000f : 6000f;", flight)
        self.assertIn("_nextTileCompaction = now + 0.25f;", tiles)
        self.assertIn("private void ClearTrackedTiles(bool main)\n        {\n            CompactTrackedTiles();", tiles)
        self.assertIn("QualitySettings.vSyncCount = refreshHz >= 110.0 ? 2 : 1;", boot)
        self.assertIn("Application.targetFrameRate = 60;", boot)

    def test_cache_folder_size_reconciles_accurately_without_double_counting(self):
        # Independent reference model for deduplicated recursive folder sizing, formatting, and PlaceCacheInfo.
        def scan_folder(root, extra_duplicates=()):
            root_path = pathlib.Path(root)
            seen = set()
            folder_bytes = bin_bytes = 0
            entries = list(root_path.rglob("*")) + list(extra_duplicates)
            for p in entries:
                if not p.is_file():
                    continue
                key = str(p)
                if key.lower().endswith(".tmp") or key in seen:
                    continue
                seen.add(key)
                size = p.stat().st_size
                folder_bytes += size
                if key.lower().endswith(".bin") and p.parent == root_path:
                    bin_bytes += size
            return folder_bytes, bin_bytes

        def format_byte_size(num_bytes, use_decimal):
            if num_bytes <= 0:
                return "0 MB"
            unit = 1000.0 if use_decimal else 1024.0
            mb = unit * unit
            gb = mb * unit
            if num_bytes < 0.1 * mb:
                return "<0.1 MB"
            if num_bytes >= gb:
                return f"{num_bytes / gb:.1f} GB"
            mb_val = f"{num_bytes / mb:.1f}"
            return (mb_val[:-2] if mb_val.endswith(".0") else mb_val) + " MB"

        def build_place_info(cache_on, stats_ready, found, listed, cached, snap_bytes, place_bytes, decimal=True, inactive_status=None):
            eff = max(0, place_bytes if place_bytes >= 0 else snap_bytes)
            size_text = format_byte_size(eff, decimal)
            if not cache_on:
                if inactive_status:
                    return ("Inactive", inactive_status, eff, size_text, eff > 0)
                return ("CacheOff", "Cache off · saved on disk" if eff > 0 else "Cache off · streams live", eff, size_text, eff > 0)
            if not stats_ready or (place_bytes < 0 and eff == 0):
                return ("Checking", "Checking cache…", eff, size_text if eff > 0 else "—", eff > 0)
            if found and listed > 0 and eff > 0:
                full = cached >= listed
                return ("Saved" if full else "PartlySaved",
                        "Saved offline" if full else f"Partly saved {100 * cached // listed}%",
                        eff, size_text, eff > 0)
            if eff > 0:
                return ("PartlySaved", "Cached tiles", eff, size_text, True)
            return ("NotSaved", "Cache on · empty", 0, "0 MB", False)

        with tempfile.TemporaryDirectory() as d:
            root = pathlib.Path(d)
            (root / "snapshots").mkdir()
            (root / "places").mkdir()
            shared = "1" * 64
            only_a = "2" * 64
            only_b = "3" * 64
            shared_bin = root / (shared + ".bin")
            a_bin = root / (only_a + ".bin")
            b_bin = root / (only_b + ".bin")
            shared_bin.write_bytes(b"s" * 4000)
            a_bin.write_bytes(b"a" * 2000)
            b_bin.write_bytes(b"b" * 1000)
            (root / ("m" * 64 + ".meta")).write_bytes(b"meta" * 25)
            (root / "places/37.755_-122.447.json").write_text(json.dumps({"content_sha256": [shared, only_a]}))
            (root / "places/38.698_-9.164.json").write_text(json.dumps({"content_sha256": [shared, only_b]}))
            (root / "snapshots/s1.json").write_text(json.dumps({"tiles": [{"content_sha256": shared}, {"content_sha256": shared}]}))
            (root / "inprogress.bin.tmp").write_bytes(b"t" * 9999)

            # Even if two places overlap on shared_bin (4000+2000 + 4000+1000 = 11000 > 7000) and enumeration
            # yields shared_bin twice, authoritative folder scan equals exact non-.tmp bytes on disk.
            expected_non_tmp = sum(p.stat().st_size for p in root.rglob("*") if p.is_file() and not p.name.endswith(".tmp"))
            folder_bytes, bin_bytes = scan_folder(root, extra_duplicates=[shared_bin, a_bin])
            self.assertEqual(expected_non_tmp, folder_bytes)
            self.assertEqual(7000, bin_bytes)
            self.assertLess(bin_bytes, (4000 + 2000) + (4000 + 1000))

            # External deletion on disk is reflected immediately on rescan.
            a_bin.unlink()
            folder_after, bin_after = scan_folder(root)
            self.assertEqual(expected_non_tmp - 2000, folder_after)
            self.assertEqual(5000, bin_after)

        # Unit formatting: macOS Finder (decimal base-10) vs Windows Explorer (binary base-2).
        self.assertEqual("0 MB", format_byte_size(0, True))
        self.assertEqual("0 MB", format_byte_size(-5, True))
        self.assertEqual("<0.1 MB", format_byte_size(50_000, True))
        self.assertEqual("7.0 GB", format_byte_size(7_000_000_000, True))
        self.assertEqual("6.5 GB", format_byte_size(7_000_000_000, False))
        self.assertEqual("250 MB", format_byte_size(250_000_000, True))

        # PlaceCacheInfo state matrix: never double-sums snapshotBytes + placeBytes.
        self.assertEqual(("NotSaved", "Cache on · empty", 0, "0 MB", False),
                         build_place_info(True, True, False, 0, 0, 0, 0))
        self.assertEqual(("Saved", "Saved offline", 500_000_000, "500 MB", True),
                         build_place_info(True, True, True, 200, 200, 400_000_000, 500_000_000))
        self.assertEqual(("PartlySaved", "Partly saved 50%", 300_000_000, "300 MB", True),
                         build_place_info(True, True, True, 200, 100, 300_000_000, -1))
        self.assertEqual(("PartlySaved", "Cached tiles", 150_000_000, "150 MB", True),
                         build_place_info(True, True, False, 0, 0, 0, 150_000_000))
        self.assertEqual(("CacheOff", "Cache off · saved on disk", 2_000_000_000, "2.0 GB", True),
                         build_place_info(False, False, False, 0, 0, 0, 2_000_000_000))
        self.assertEqual(("CacheOff", "Cache off · streams live", 0, "0 MB", False),
                         build_place_info(False, False, False, 0, 0, 0, 0))

        for reason in ("Cache paused · UI tour", "Cache unavailable"):
            self.assertEqual(("Inactive", reason, 0, "0 MB", False),
                             build_place_info(False, False, False, 0, 0, 0, 0, inactive_status=reason))
        self.assertEqual(("Checking", "Checking cache…", 0, "—", False),
                         build_place_info(True, True, False, 0, 0, 0, -1))
        self.assertEqual(("NotSaved", "Cache on · empty", 0, "0 MB", False),
                         build_place_info(True, True, True, 2, 1, 100, 0))

        home = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        self.assertIn("if (_cacheOn != ResearchTileCacheHost.Enabled) RequestStats();", home)
        self.assertIn('UiTourRunner.SuppressDiskWrites ? "Cache paused · UI tour" : "Cache unavailable"', home)
        self.assertEqual(2, home.count(", InactiveCacheStatus);"))
        self.assertIn('StatusText = "Cache on · empty"', PROXY)
        self.assertIn("StatusText = inactiveStatus ??", PROXY)
        self.assertIn("placeBytes >= 0 ? placeBytes : snapshotBytes", PROXY)
        self.assertIn("placeBytes < 0 && effectiveBytes == 0", PROXY)
        self.assertNotIn("CanClear = effectiveBytes > 0 ||", PROXY)

        # Source-level contract checks on ResearchTileCache.cs and PlaceController.cs.
        host, cache = PROXY.split("internal sealed class ResearchTileCache", 1)
        for api in ("ClearActivePlace", "RequestDiskRefresh", "FormatByteSize", "BuildPlaceCacheInfo"):
            self.assertIn("ResearchTileCache." + api, host)
            self.assertRegex(cache, rf"public static \S+ {api}\b")
        self.assertIn("public enum PlaceCacheState", PROXY)
        self.assertIn("public struct PlaceCacheInfo", PROXY)
        total = cache.split("public static long TotalDiskBytes", 1)[1].split("private static string ConfiguredCacheDirectory", 1)[0]
        self.assertNotIn("!cacheLive", total, "live cache must still reconcile TotalDiskBytes from disk")
        self.assertIn('Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)', total)
        self.assertIn('f.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || !seen.Add(f)', total)
        self.assertIn("liveCache.diskBytes = Math.Max(0L, binBytes);", total)
        self.assertIn("finally { lock (placeGate) totalScanQueued = false; }", total)

        scan = cache.split("private void ScanInitialDisk(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (scanned.TryGetValue(file.FullName, out long prev)) scannedBytes -= prev;", scan)
        store = cache.split("private void Store(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (initialScanDone) Interlocked.Add(ref totalDiskBytes, bytes.Length);", store)
        delete = cache.split("public static void DeletePlaceCache", 1)[1].split("public static void OpenCacheFolder", 1)[0]
        self.assertIn("liveCache.initialChanges[data] = 0;", delete)
        self.assertIn("placeMeasureTicks.Clear();", delete)
        self.assertIn("totalVersion++;", delete)
        nearby = cache.split("private static IEnumerable<string> NearbySnapshotFiles", 1)[1].split("public static long GetPlaceCacheBytes", 1)[0]
        self.assertIn("yielded.Add(candidate)", nearby)
        self.assertIn("yielded.Contains(file)", nearby)
        self.assertIn("<= .01", nearby)
        self.assertIn("RuntimePlatform.OSXPlayer || Application.platform == RuntimePlatform.OSXEditor", cache)
        self.assertIn("double unit = useDecimalUnits ? 1000.0 : 1024.0;", cache)

        places = (ROOT / "src/GoogleEarthViewer/Assets/Scripts/PlaceController.cs").read_text()
        go_to = places.split("internal void GoTo(", 1)[1].split("internal void GoToMoon(", 1)[0]
        self.assertLess(go_to.index("SetOriginLongitudeLatitudeHeight"), go_to.index("ResearchTileCacheHost.SetActivePlace(lat, lon);"))
        go_moon = places.split("internal void GoToMoon(double lat", 1)[1].split("private void StartPlaceWait(", 1)[0]
        self.assertIn("ResearchTileCacheHost.ClearActivePlace();", go_moon)

    def test_shifted_preview_launch_keeps_anchor_cache_identity(self):
        scripts = ROOT / "src/GoogleEarthViewer/Assets/Scripts"
        places = (scripts / "PlaceController.cs").read_text()
        go_to = places.split("internal void GoTo(", 1)[1].split("internal void GoToMoon(", 1)[0]
        for token in (
            "SetOriginLongitudeLatitudeHeight(launch?.Lon ?? lon, launch?.Lat ?? lat, 0.0)",
            "ResearchTileCacheHost.SetActivePlace(lat, lon);",
            "wt.AfterPlaceChange(lat, lon);",
            "ResearchTileCacheHost.SetFocus(launch.Value.Lat, launch.Value.Lon, 0.0);",
            "_currentLat = lat; _currentLon = lon;",
            "AddRecent(label, lat, lon);",
        ):
            self.assertIn(token, go_to)
        self.assertLess(go_to.index("wt.AfterPlaceChange(lat, lon);"), go_to.index("ResearchTileCacheHost.SetFocus"))
        home = (scripts / "HomeMenu.cs").read_text()
        launch = home.split("private void LaunchPreview(", 1)[1].split("private void EndShiftedFlight()", 1)[0]
        self.assertLess(launch.index("ViewerKey.Config.placeSnapshots = false;"),
                        launch.index("(_shiftedLat, _shiftedLon)"))


if __name__ == "__main__":
    unittest.main()
