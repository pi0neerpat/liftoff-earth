#!/usr/bin/env python3
"""Temporary-fixture tests for macOS path setup and clean-copy build behavior."""
from itertools import combinations
import json
import os
import pathlib
import re
import shutil
import struct
import subprocess
import tempfile
import unittest
import xml.etree.ElementTree as ET

REPO = pathlib.Path(__file__).resolve().parents[1]


class MacPortScripts(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(prefix="liftoff mac test ")
        self.root = pathlib.Path(self.tmp.name) / "repo with spaces"
        (self.root / "tools").mkdir(parents=True)
        (self.root / "src/GoogleEarthViewer/Assets").mkdir(parents=True)
        (self.root / "src/LiftoffPassthru/Shared").mkdir(parents=True)
        (self.root / "src/LiftoffPassthru/LiftoffSide").mkdir(parents=True)
        (self.root / "src/LiftoffPassthru/LiftoffSide/LiftoffSide.csproj").write_text("fixture project\n")
        for name in ("Wire.cs", "Wire.cs.meta", "ModelFile.cs", "ModelFile.cs.meta", "PlatformPaths.cs", "PlatformPaths.cs.meta"):
            (self.root / "src/LiftoffPassthru/Shared" / name).write_text("fixture\n")
        (self.root / "src/GoogleEarthViewer/Assets/SourceFixture.cs").write_text("oldcode\n")
        shutil.copy(REPO / "tools/setup_viewer_links.sh", self.root / "tools/")
        shutil.copy(REPO / "tools/build_viewer_macos.sh", self.root / "tools/")
        shutil.copy(REPO / "tools/set_macos_app_plist.py", self.root / "tools/")
        shutil.copy(REPO / "tools/install_plugin_macos.sh", self.root / "tools/")
        shutil.copy(REPO / "tools/host_harness.sh", self.root / "tools/")
        shutil.copy(REPO / "build.sh", self.root / "build.sh")

    def tearDown(self):
        self.tmp.cleanup()

    def test_recent_coordinate_labels_are_reverse_geocoded_and_persisted(self):
        source = (REPO / "src/GoogleEarthViewer/Assets/Scripts/PlaceController.cs").read_text()
        self.assertIn("UpgradeRecentPlaces();", source)
        self.assertIn("_geocodingRecent.Add(id)", source)
        self.assertIn("latlng=\" + Uri.EscapeDataString(loc)", source)
        self.assertIn('{ "locality", "postal_town", "administrative_area_level_1" }', source)
        self.assertIn("result_type=locality%7Cpostal_town%7Cadministrative_area_level_1%7Ccountry", source)
        self.assertIn('type == "country"', source)
        self.assertIn('CleanLabel(city == null ? country : city + ", " + country', source)
        # Typed "lat lon" (space separated) labels count as unnamed too: reuse the search parser, not a narrower regex.
        self.assertIn("ParsePair(label, out _, out _) != 0", source)
        body = re.search(r"IEnumerator ReverseGeocodeRecent\(.*?\n        }\n", source, re.S).group(0)
        self.assertNotRegex(body, r"Debug\.Log\w*\([^;]*(url|req\.url|ViewerKey\.Key)")
        self.assertNotIn("Status =", body)
        self.assertIn('JsonUtility.ToJson(new RecentFile { places = _recent }', source)
        self.assertIn("ViewerKey.Key", source)

    def test_tile_presets_retain_settings_and_recognize_saved_values(self):
        source = (REPO / "src/GoogleEarthViewer/Assets/Scripts/ViewerKey.cs").read_text()
        block = re.search(r"internal static readonly .*?Presets\s*=\s*\{(.*?)\n        \};", source, re.S)
        self.assertIsNotNone(block)
        rows = re.findall(
            r'\("([^"]+)",\s*([\d.]+)f,\s*([\d.]+)f,\s*(\d+),\s*(\d+),\s*(true|false)\)',
            block.group(1),
        )
        presets = {
            name: (float(sse), float(culled), int(cache), int(loads), siblings == "true")
            for name, sse, culled, cache, loads, siblings in rows
        }
        self.assertEqual(
            {
                "Slow connection": (16.0, 48.0, 1024, 24, False),
                "Balanced": (10.0, 32.0, 2048, 24, False),
                "High detail": (5.0, 32.0, 3072, 24, False),
            },
            presets,
        )

        # Exercise preset application and exact-value name detection against the parsed source values.
        def detect(values):
            return next((name for name, preset in presets.items() if values == preset), "Custom")

        for name, values in presets.items():
            self.assertEqual(name, detect(values))
        # Migration: every former preset tuple (from git history plus the intermediate 16/20-load builds) maps to
        # the same-named current preset; anything else, including near misses, stays custom.
        former_block = re.search(r"FormerPresets\s*=\s*\{(.*?)\n        \};", source, re.S)
        self.assertIsNotNone(former_block)
        former = re.findall(r'\("([^"]+)",\s*(\d+),\s*(\d+),\s*(true|false)\)', former_block.group(1))

        def migrate(values):
            sse, culled, cache, loads, siblings = values
            for name, preset in presets.items():
                if sse != preset[0]:
                    continue
                former_culled = name != "Slow connection" and culled == 24.0
                if not former_culled and culled != preset[1]:
                    continue
                if values != preset and (name, str(cache), str(loads), str(siblings).lower()) in former:
                    return name
            return None

        expected = {
            (16.0, 48.0, 512, 24, False): "Slow connection",
            (16.0, 48.0, 384, 4, False): "Slow connection", (16.0, 48.0, 384, 16, False): "Slow connection",
            (10.0, 24.0, 512, 8, False): "Balanced", (10.0, 24.0, 512, 20, False): "Balanced",
            (5.0, 24.0, 1024, 16, True): "High detail", (5.0, 24.0, 1024, 20, True): "High detail",
            (16.0, 48.0, 2048, 24, False): "Slow connection", (10.0, 24.0, 4096, 24, False): "Balanced",
            (5.0, 24.0, 4096, 24, True): "High detail",
            (10.0, 24.0, 512, 24, False): "Balanced", (10.0, 32.0, 512, 24, False): "Balanced",
            (5.0, 24.0, 512, 24, True): "High detail", (5.0, 32.0, 512, 24, True): "High detail",
            (10.0, 24.0, 1024, 24, False): "Balanced", (5.0, 24.0, 1024, 24, True): "High detail",
        }
        self.assertEqual(
            {(name, str(values[2]), str(values[3]), str(values[4]).lower()) for values, name in expected.items()},
            set(former),
        )
        for old, name in expected.items():
            self.assertEqual("Custom", detect(old))
            self.assertEqual(name, migrate(old))
        for custom in ((16.0, 48.0, 384, 8, False), (10.0, 24.0, 512, 8, True), (12.0, 24.0, 512, 8, False),
                       (5.0, 24.0, 1024, 4, True), (6.0, 24.0, 1024, 40, False),
                       (10.0, 32.0, 512, 24, True), (5.0, 24.0, 512, 24, False),
                       (5.0, 30.0, 512, 24, True), (5.0, 32.0, 1024, 24, False),
                       (5.0, 32.0, 3072, 24, True), (16.001, 48.0, 512, 24, False)):
            self.assertIsNone(migrate(custom), custom)
        for current in presets.values():
            self.assertIsNone(migrate(current))  # current presets never re-migrate
        migration = source.split("internal string MigrateFormerPreset()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("maximumScreenSpaceError != p.sse", migration)
        self.assertIn("culledScreenSpaceError != p.culled", migration)
        self.assertIn("f.siblings != preloadSiblings", migration)
        load = re.search(r"public static bool Load\(\).*?\n        }\n", source, re.S).group(0)
        # Migration runs only after a successful read (an unreadable file goes to the catch and is never saved).
        self.assertLess(load.index("FromJsonOverwrite"), load.index("MigrateFormerPreset()"))
        self.assertLess(load.index("MigrateFormerPreset()"), load.index("catch (Exception e)"))
        self.assertIn("if (migrated != null && SaveConfig())", load)
        self.assertIn('settings_migrated from={migrated} to={c.tilePreset}', load)
        self.assertIn("if (ConfigUnreadable) {", source)
        self.assertIn("Math.Max(1, Math.Min(64, maximumSimultaneousTileLoads))", source)

        # A fresh install (no viewer.json) uses the ViewerConfig field defaults, which must equal Balanced
        # so first launch reads as "Balanced" rather than "Custom".
        def field(name, kind):
            m = re.search(r"public %s %s = ([\w.]+?)f?;" % (kind, name), source)
            self.assertIsNotNone(m, name)
            return m.group(1)
        defaults = (
            float(field("maximumScreenSpaceError", "float")),
            float(field("culledScreenSpaceError", "float")),
            int(field("maximumCachedMegabytes", "int")),
            int(field("maximumSimultaneousTileLoads", "int")),
            field("preloadSiblings", "bool") == "true",
        )
        self.assertEqual("Balanced", detect(defaults))

    def test_place_changes_reuse_the_single_tileset(self):
        place = (REPO / "src/GoogleEarthViewer/Assets/Scripts/PlaceController.cs").read_text()
        go_to = place.split("internal void GoTo(", 1)[1].split("private IEnumerator WaitForGround", 1)[0]
        self.assertIn("wt.Georeference.SetOriginLongitudeLatitudeHeight", go_to)
        self.assertIn("AfterPlaceChange(lat, lon)", go_to)
        self.assertIn("WorldStream.Instance?.ClearCachedTiles()", go_to)

    def test_tile_detail_scales_with_display_height_and_bounds_ground_camera(self):
        tiles = (REPO / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        for token in ("_lastSseHeight = Screen.height;", "Mathf.Max(1f, _lastSseHeight / 1080f)",
                      "float effectiveSse = c.maximumScreenSpaceError * scale;",
                      "ts.maximumScreenSpaceError = effectiveSse;",
                      "_snapshot.maximumScreenSpaceError = 256;",
                      "_groundCameraTarget = new RenderTexture(320, 320, 0);",
                      "_groundCamera.targetTexture = _groundCameraTarget;",
                      "_groundCamera.targetTexture = null;", "_groundCameraTarget.Release();",
                      "Destroy(_groundCameraTarget);"):
            self.assertIn(token, tiles)
        self.assertRegex(tiles, r"Screen\.height != _lastSseHeight &&\s+"
                                r"ApplyDetail\(Tileset, true\) && !HomeMenu\.Open\) MarkLoadStarted\(\);")

    def test_viewer_diagnostics_default_and_load_milestones_are_bounded(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        sources = {f.name: f.read_text() for f in scripts.glob("*.cs")}
        camera, tiles = sources["FlightCamera.cs"], sources["WorldTiles.cs"]
        # One source of truth: a static initializer (no Awake ordering), on unless --no-viewer-diagnostics is present.
        flag = re.search(r"static readonly bool ViewerDiagnostics = (.*?);", camera, re.S)
        self.assertIsNotNone(flag)
        self.assertIn('"--no-viewer-diagnostics"', flag.group(1))
        self.assertTrue(flag.group(1).rstrip().endswith("< 0"))
        self.assertNotIn("ViewerDiagnostics overview sample", camera)
        self.assertNotIn("highestRenderedSurfaceAtEyeXZ", camera)
        self.assertEqual(1, camera.count("WorldTiles.OverviewGroundAt("))
        # Verify the state machine is keyed to every WorldTiles load, holds while loading,
        # has both completion and timeout exits, and applies threshold only after settling.
        self.assertIn("_overviewLoadStartedAt = loadStartedAt", camera)
        self.assertIn("_overviewSettled = false", camera)
        self.assertIn("wt.LoadDoneAt >= loadStartedAt", camera)
        self.assertIn("OverviewSettleTimeoutSeconds = 180f", camera)
        self.assertIn("OverviewResampleThresholdMeters = 2f", camera)
        self.assertRegex(camera, r"else if \(!_overviewSettled && \(fullView \|\| timedOut\)\)")
        self.assertRegex(camera, r"else if \(_overviewSettled && groundHit && Mathf\.Abs\(gy - previousGroundY\) >= OverviewResampleThresholdMeters\)")
        # The eye is built from _groundY every frame, so a held or sub-threshold sample must not write it:
        # the only assignment from a sample is gated on a logged move, and held frames skip the raycast.
        self.assertEqual(["if (moved) _groundY = gy;"], re.findall(r"[^\n]*_groundY = gy;", camera.replace("                    ", "")))
        self.assertIn("bool holding = _overviewInitialPoseSet && !_overviewSettled && !fullView && !timedOut;", camera)
        self.assertIn("if (Time.unscaledTime >= _nextGround && !holding)", camera)
        move_log = re.search(r'Debug\.Log\(string\.Format\((.*?)\);', camera, re.S).group(1)
        for reason in ('"initial"', '"settle"', '"resample"', '"timeout"'):
            self.assertIn(reason, camera)
        self.assertIn("CultureInfo.InvariantCulture", move_log)
        self.assertNotRegex(move_log, r"\b(key|token|url|collider|\.name)\b", re.I)
        for name, text in sources.items():
            self.assertNotRegex(text, r"\bViewerDiagnostics\s*=[^=]" if name != "FlightCamera.cs" else r"\bViewerDiagnostics\s*=\s*(true|false)")
            if name != "FlightCamera.cs":
                self.assertNotIn("viewer-diagnostics", text)
        # Every load start, including viewport-driven SSE changes, re-arms the milestones.
        mark = re.search(r"internal void MarkLoadStarted\(\)\s*\{(.*?)\n        \}", tiles, re.S).group(1)
        self.assertIn("_loggedFirstTile = _loggedFirstGround = _loggedDone = false", mark)
        self.assertIn('"ViewerDiagnostics load_start', mark)
        self.assertEqual(8, tiles.count("MarkLoadStarted();"))
        self.assertIn("wt.AfterPlaceChange(lat, lon);", sources["PlaceController.cs"])
        self.assertIn("if (placeChange) { PlaceLoadPending = false; MarkLoadStarted(); }", tiles)
        self.assertIn('"ViewerDiagnostics memory place_change before_mb=', tiles)
        self.assertIn('"ViewerDiagnostics {0} memory_mb=', tiles)
        self.assertIn("Resources.UnloadUnusedAssets()", tiles)
        self.assertIn("System.GC.Collect()", tiles)
        # Each milestone logs at most once per load.
        for flag_name, milestone in (("_loggedFirstTile", "first_tile"), ("_loggedFirstGround", "first_origin_ground"), ("_loggedDone", "first_full_view")):
            line = next(l for l in tiles.splitlines() if f'LogMilestone("{milestone}"' in l)
            self.assertIn(f"!{flag_name} &&", line)
            self.assertIn(f"{flag_name} = true;", line)
        # Diagnostic lines use invariant formatting and never format the key, tile URL, provider message or object names.
        for text in (camera, tiles, sources["StatsOverlay.cs"]):
            for call in re.findall(r"string\.Format\((.*?)\);", text, re.S):
                if "ViewerDiagnostics" in call or "fps=" in call:
                    self.assertIn("CultureInfo.InvariantCulture", call)
                    self.assertNotRegex(call, r"\b(Key|TilesetUrl|url|message|\.name)\b")

    def test_initial_camera_uses_cached_elevation_and_caps_ground_jumps(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        place = (scripts / "PlaceController.cs").read_text()
        camera = (scripts / "FlightCamera.cs").read_text()
        self.assertIn("maps.googleapis.com/maps/api/elevation/json?locations=", place)
        self.assertIn("elevationChecked, elevationAvailable", place)
        self.assertIn("p.elevationAvailable", place)
        self.assertIn("ValidElevation(double value)", place)
        self.assertIn("target.elevationAttempts >= 3", place)
        self.assertIn("target.elevationAttempts++", place)
        self.assertIn("target.elevationChecked = true", place)
        self.assertIn("ViewerKey.Mask(e.Message)", place)
        self.assertIn('"ViewerDiagnostics initial_camera source={0} ground={1:0.###}m eye={2:0.###}m"', camera)
        self.assertIn("_groundY + 40f", camera)
        self.assertIn("!_overviewSettled && gy > _groundY + 150f", camera)
        self.assertIn("p.elevation - (origin ? origin.height : 0.0)", place)
        self.assertIn('_overviewSource = "launch_spot"', camera)
        self.assertIn("_overviewSource = _overviewGroundKnown ? \"elevation\" : \"fallback\"", camera)
        tiles = (scripts / "WorldTiles.cs").read_text()
        self.assertIn("if (y > low + 1500f) { rejected = true; return false; }\n            y = low;", tiles)
        within_cap = lambda sample, ground: sample <= ground + 150
        self.assertTrue(within_cap(ground=100, sample=249.9))
        self.assertTrue(within_cap(ground=100, sample=250))
        self.assertFalse(within_cap(ground=100, sample=250.1))
        self.assertNotRegex(place, r"Debug\.Log[^\n]*(ViewerKey\.Key|url)")

    def test_background_streaming_and_runtime_stall_diagnostics(self):
        project = REPO / "src/GoogleEarthViewer"
        boot = (project / "Assets/Scripts/ViewerBoot.cs").read_text()
        build = (project / "Assets/Editor/BuildViewer.cs").read_text()
        settings = (project / "ProjectSettings/ProjectSettings.asset").read_text()
        self.assertIn("Application.runInBackground = true", boot)
        for setting in ("QualitySettings.vSyncCount = refreshHz >= 110.0 ? 2 : 1;", "Application.targetFrameRate = 60",
                        "QualitySettings.antiAliasing = 0", "QualitySettings.shadows = ShadowQuality.Disable",
                        "QualitySettings.pixelLightCount = 1", "QualitySettings.realtimeReflectionProbes = false",
                        "environment.SetWorldSun(sun);"):
            self.assertIn(setting, boot)
        self.assertNotIn("QualitySettings.shadowDistance", boot)
        self.assertIn("PlayerSettings.runInBackground = true", build)
        self.assertRegex(settings, r"(?m)^  runInBackground: 1$")

        # The runtime probe is attached only under the existing diagnostics switch. Its callback and
        # frame threshold checks cover behavior that can be validated without a Unity player here.
        self.assertIn("if (FlightCamera.ViewerDiagnostics) host.AddComponent<ViewerRuntimeDiagnostics>()", boot)
        diag = boot.split("internal sealed class ViewerRuntimeDiagnostics", 1)[1]
        self.assertIn("private void OnApplicationFocus(bool focused)", diag)
        self.assertIn("private void OnApplicationPause(bool paused)", diag)
        self.assertIn("if (delta <= 0.5f) return", diag)
        self.assertIn("if (now < _nextLongFrameLog)", diag)
        self.assertIn("_suppressedLongFrames++", diag)
        self.assertIn("_nextLongFrameLog = now + 1f", diag)
        self.assertIn("Time.unscaledDeltaTime", diag)
        self.assertIn("Application.isFocused", diag)
        self.assertIn("wt.TrackedColliderCount", diag)
        self.assertIn("CultureInfo.InvariantCulture", diag)
        self.assertIn('"ViewerDiagnostics long_frame elapsed=', diag)
        # Elapsed shares the load-relative basis of overview_camera_move so lines correlate across load restarts.
        self.assertIn("Time.unscaledTime - wt.LoadStartedAt", diag)
        self.assertNotRegex(diag, r"\b(key|token|url|TilesetUrl)\b", re.I)

    def test_fps_counter_is_flight_only_smoothed_and_avoids_key_prompt(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        ui = (scripts / "ViewerUi.cs").read_text()
        boot = (scripts / "ViewerBoot.cs").read_text()
        fps = ui.split("internal sealed class FpsCounter", 1)[1]
        self.assertIn("host.AddComponent<FpsCounter>()", boot)
        self.assertNotIn("ViewerDiagnostics", boot.split("host.AddComponent<FpsCounter>()", 1)[0])
        self.assertIn("using (ViewerUi.Begin())", fps)
        self.assertIn("if (HomeMenu.Open || !Visible) return;", fps)
        overlay = (scripts / "StatsOverlay.cs").read_text()
        self.assertIn('StatsOverlay.CompactFpsText ?? "— FPS"', fps)
        self.assertIn("_frameMs[_write] = currentMs;", overlay)
        self.assertIn("_nextMetrics = now + 0.25f;", overlay)
        self.assertIn("_latestFps = averageMs > 0f ? 1000f / averageMs : 0f;", overlay)
        self.assertIn("Array.Sort(_sortBuf, 0, _count);", overlay)
        self.assertRegex(fps, r"ViewerKey\.Config\.showFps = value;\s*ViewerKey\.SaveConfig\(\);")
        self.assertIn("fontSize = 12", fps)
        self.assertIn("const float w = 180f, h = 20f;", fps)
        self.assertIn("float x = 12f, y = 10f;", fps)
        self.assertIn("GUI.color = new Color(0f, 0f, 0f, 0.9f);\n"
                      "                GUI.DrawTexture(r, Texture2D.whiteTexture);", fps)
        self.assertIn("GUI.color = new Color(0.2f, 1f, 0.2f, 1f);", fps)
        self.assertIn("prompt.Overlaps(counter)", fps)
        self.assertIn("public bool showFps = true;", (scripts / "ViewerKey.cs").read_text())
        self.assertIn("_style.normal.textColor = Color.white", fps)

    def test_unqualified_culture_info_has_globalization_using(self):
        # An unqualified CultureInfo without the using directive is a C# compile error that only Unity would catch.
        for path in sorted((REPO / "src/GoogleEarthViewer/Assets").rglob("*.cs")):
            text = path.read_text()
            if re.search(r"(?<![.\w])CultureInfo\b", text):
                self.assertRegex(text, r"(?m)^using System\.Globalization;$", str(path))

    def run_script(self, script, *args, expect=0, env=None):
        p = subprocess.run(["sh", str(self.root / "tools" / script), *map(str, args)],
                           text=True, capture_output=True, env=env)
        self.assertEqual(expect, p.returncode, p.stdout + p.stderr)
        return p

    def test_link_relative_target_is_correct_and_idempotent_with_spaces(self):
        link = self.root / "src/GoogleEarthViewer/Assets/Shared"
        self.run_script("setup_viewer_links.sh")
        self.assertTrue(link.is_symlink())
        self.assertEqual("../../LiftoffPassthru/Shared", os.readlink(link))
        self.assertTrue((link / "Wire.cs").is_file())
        self.run_script("setup_viewer_links.sh")

    def test_link_refuses_wrong_link_and_real_directory(self):
        link = self.root / "src/GoogleEarthViewer/Assets/Shared"
        link.symlink_to("wrong-target")
        self.run_script("setup_viewer_links.sh", expect=1)
        link.unlink()
        link.mkdir()
        sentinel = link / "keep.txt"
        sentinel.write_text("keep")
        self.run_script("setup_viewer_links.sh", expect=1)
        self.assertEqual("keep", sentinel.read_text())

    def test_build_preflight_does_not_clobber_existing_output(self):
        output = pathlib.Path(self.tmp.name) / "existing app.app"
        output.mkdir()
        sentinel = output / "keep"
        sentinel.write_text("keep")
        self.run_script("build_viewer_macos.sh", "/missing/Unity", output, expect=2)
        self.assertEqual("keep", sentinel.read_text())

    def test_plugin_install_requires_loader_and_never_overwrites(self):
        plugin = pathlib.Path(self.tmp.name) / "plugin.dll"
        plugin.write_text("plugin")
        game = pathlib.Path(self.tmp.name) / "game with spaces"
        (game / "Liftoff.app").mkdir(parents=True)
        self.run_script("install_plugin_macos.sh", plugin, game, expect=2)
        (game / "BepInEx/core").mkdir(parents=True)
        (game / "BepInEx/core/BepInEx.dll").write_text("loader")
        self.run_script("install_plugin_macos.sh", plugin, game)
        installed = game / "BepInEx/plugins/LiftoffPassthru/LiftoffPassthru.Liftoff.dll"
        self.assertEqual("plugin", installed.read_text())
        self.run_script("install_plugin_macos.sh", plugin, game, expect=2)
        self.assertEqual("plugin", installed.read_text())

    def test_build_configuration_keeps_windows_and_requires_nonwindows_opt_in(self):
        project = ET.parse(REPO / "src/LiftoffPassthru/LiftoffSide/LiftoffSide.csproj")
        deploy_props = project.findall(".//PropertyGroup/DeployLiftoff")
        self.assertTrue(any("'$(OS)' == 'Windows_NT'" in p.attrib.get("Condition", "") and p.text == "true" for p in deploy_props))
        self.assertTrue(any(p.text == "false" for p in deploy_props))
        target = project.find(".//Target[@Name='DeployToLiftoff']")
        self.assertIn("'$(DeployLiftoff)' == 'true'", target.attrib["Condition"])

    def test_shared_macos_storage_and_build_targets_are_wired(self):
        paths = (REPO / "src/LiftoffPassthru/Shared/PlatformPaths.cs").read_text()
        viewer = (REPO / "src/GoogleEarthViewer/Assets/Scripts/ViewerKey.cs").read_text()
        model = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        build = (REPO / "src/GoogleEarthViewer/Assets/Editor/BuildViewer.cs").read_text()
        self.assertIn('"Library", "Application Support", "LiftoffPassthru"', paths)
        self.assertIn("PlatformPaths.DataRoot", viewer)
        self.assertIn("PlatformPaths.DataRoot", model)
        self.assertIn("RuntimePlatform.OSXEditor", viewer)
        self.assertIn("RuntimePlatform.OSXPlayer", viewer)
        self.assertIn("GraphicsDeviceType.Metal", build)
        self.assertIn("GraphicsDeviceType.Direct3D11", build)
        self.assertIn("BuildFromCommandLine()", build)

    def fake_tools(self, archs="x86_64"):
        """Fake Unity, macOS build tools, and a deterministic host architecture."""
        bin_dir = pathlib.Path(self.tmp.name) / "fake tools"
        bin_dir.mkdir(exist_ok=True)
        self.unity_ran = pathlib.Path(self.tmp.name) / "unity ran"
        unity = bin_dir / "Unity fake"
        unity.write_text(f"""#!/bin/sh
set -eu
project=
log=
while [ $# -gt 0 ]; do
  if [ "$1" = -projectPath ]; then project=$2; shift 2
  elif [ "$1" = -logFile ]; then log=$2; shift 2
  else shift; fi
done
touch '{self.unity_ran}'
if [ -n "${{FAKE_ARCH_CAPTURE:-}}" ]; then printf '%s' "${{LIFTOFF_VIEWER_ARCH:-unset}}" > "$FAKE_ARCH_CAPTURE"; fi
test -d "$project/Assets/Shared"
test ! -L "$project/Assets/Shared"
test -f "$project/Assets/Shared/PlatformPaths.cs.meta"
cache_name=$(basename "$(dirname "$project")")
[ "$cache_name" = liftoff-viewer-cache ] || {{ echo "unexpected cache directory: $cache_name" >&2; exit 1; }}
case "/$(dirname "$project")/" in */Build/liftoff-viewer-cache/) ;; *) echo "cache is not under Build/liftoff-viewer-cache" >&2; exit 1 ;; esac
app="$project/Build/LiftoffViewer-macOS/Liftoff Earth.app"
[ "${{FAKE_NO_OUTPUT:-0}}" = 0 ] || {{ echo 'Build failed: simulated' > "$log"; exit 0; }}
mkdir -p "$app/Contents/MacOS"
echo '<?xml version="1.0"?><plist version="1.0"><dict><key>CFBundleName</key><string>fixture</string></dict></plist>' > "$app/Contents/Info.plist"
if [ "${{FAKE_APP_KEY:-0}}" = 1 ]; then mkdir -p "$app/Logs"; echo 'AIza123456789012345678901234567890123' > "$app/Logs/key"; fi
if [ -n "${{FAKE_EXE:-}}" ]; then cp "$FAKE_EXE" "$app/Contents/MacOS/Liftoff Earth"
else echo exe > "$app/Contents/MacOS/Liftoff Earth"; fi
echo 'macOS viewer build: Succeeded, 0 errors' > "$log"
""")
        unity.chmod(0o755)
        for name, body in (("ditto", 'cp -R "$1" "$2"'), ("rg", "exit 127"),
                           ("uname", '[ "$1" = -m ] && [ -n "${FAKE_HOST_ARCH-x86_64}" ] && echo "${FAKE_HOST_ARCH-x86_64}"'),
                           ("lipo", f'[ "$1" = -archs ] && [ -f "$2" ] && echo "{archs}"')):
            if name == "lipo" and archs is None:
                continue
            (bin_dir / name).write_text(f"#!/bin/sh\nset -eu\n{body}\n")
            (bin_dir / name).chmod(0o755)
        (bin_dir / "mv").write_text('''#!/bin/sh
set -eu
case "${FAIL_APP_INSTALL:-}" in 1) case "$1" in */.liftoff-viewer-stage-*) exit 1 ;; esac ;; esac
exec /bin/mv "$@"
''')
        (bin_dir / "mv").chmod(0o755)
        env = os.environ.copy()
        env["PATH"] = str(bin_dir) + os.pathsep + env["PATH"]
        env.pop("LIFTOFF_VIEWER_ARCH", None)
        env.pop("FAKE_HOST_ARCH", None)
        return unity, env

    def test_root_wrapper_builds_both_with_explicit_plugin_paths_and_no_install(self):
        unity, env = self.fake_tools()
        capture = pathlib.Path(self.tmp.name) / "dotnet args"
        dotnet = unity.parent / "dotnet"
        dotnet.write_text(f"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{capture}'\n")
        dotnet.chmod(0o755)
        game = pathlib.Path(self.tmp.name) / "Liftoff game"
        (game / "Liftoff.app/Contents/Resources/Data/Managed").mkdir(parents=True)
        (game / "BepInEx/core").mkdir(parents=True)
        (game / "BepInEx/core/BepInEx.dll").write_text("loader")
        p = subprocess.run(["sh", str(self.root / "build.sh"), "--unity", str(unity), "--game-root", str(game)],
                           text=True, capture_output=True, env=env)
        self.assertEqual(0, p.returncode, p.stdout + p.stderr)
        args = capture.read_text()
        self.assertIn(f"LiftoffDir={game}", args)
        self.assertIn(f"LiftoffManagedDir={game}/Liftoff.app/Contents/Resources/Data/Managed", args)
        self.assertIn(f"LiftoffBepInExDir={game}/BepInEx", args)
        self.assertIn("DeployLiftoff=false", args)
        self.assertTrue((self.root / "Build/Liftoff Earth.app/Contents/MacOS/Liftoff Earth").is_file())
        self.assertTrue((self.root / "Build/logs/unity-player-build.log").is_file())
        self.assertFalse((game / "BepInEx/plugins").exists(), "default build must not install into the game")

    def test_viewer_only_build_skips_plugin_prerequisites(self):
        unity, env = self.fake_tools()
        dotnet_called = pathlib.Path(self.tmp.name) / "dotnet called"
        dotnet = unity.parent / "dotnet"
        dotnet.write_text(f"#!/bin/sh\ntouch '{dotnet_called}'\nexit 88\n")
        dotnet.chmod(0o755)
        p = subprocess.run(["sh", str(self.root / "build.sh"), "--viewer-only", "--unity", str(unity)],
                           text=True, capture_output=True, env=env)
        self.assertEqual(0, p.returncode, p.stdout + p.stderr)
        self.assertIn("Viewer build succeeded.", p.stdout)
        self.assertFalse((self.root / "Build/logs/liftoff-plugin-build.log").exists())
        self.assertFalse(dotnet_called.exists())

    def test_viewer_only_rejects_install_before_creating_build_files(self):
        p = subprocess.run(["sh", str(self.root / "build.sh"), "--viewer-only", "--install"],
                           text=True, capture_output=True)
        self.assertEqual(2, p.returncode)
        self.assertIn("cannot be combined", p.stderr)
        self.assertFalse((self.root / "Build").exists())

    def host_harness_fixture(self, request=None, app_text=None):
        harness = self.root / "Build/.harness"
        harness.mkdir(parents=True, exist_ok=True)
        app = self.root / "Build/Liftoff Earth.app/Contents/MacOS/Liftoff Earth"
        app.parent.mkdir(parents=True, exist_ok=True)
        capture = pathlib.Path(self.tmp.name) / "tour args"
        default = "#!/bin/sh\nprintf '%s\\n' \"$@\" > '" + str(capture) + "'\nwhile [ \"$#\" -gt 0 ]; do if [ \"$1\" = -ui-tour ]; then mkdir -p \"$2\"; printf '{}\\n' > \"$2/report.json\"; shift 2; else shift; fi; done\n"
        app.write_text(app_text if app_text is not None else default)
        app.chmod(0o755)
        if request is not None:
            (harness / "request").write_bytes(request)
        env = os.environ.copy()
        env["HOME"] = str(pathlib.Path(self.tmp.name) / "home")
        pathlib.Path(env["HOME"]).mkdir(exist_ok=True)
        return harness, app, env

    # The system Python and Viewer snapshot can take several seconds to start on the VM.
    harness_startup_seconds = 20

    def run_host_harness(self, env, *args, script=None, timeout=10):
        return subprocess.run(["sh", str(script or self.root / "tools/host_harness.sh"), *args],
                              text=True, capture_output=True, env=env, timeout=self.harness_startup_seconds + timeout)

    def test_host_harness_runs_only_pinned_viewer_and_preserves_shared_inodes(self):
        harness, app, env = self.host_harness_fixture(b"tour\n1280x720\n")
        out = harness / "out"
        out.mkdir()
        (out / "old.png").touch()
        log = harness / "Player.log"
        log.write_text("stale log")
        done_path = harness / "done"
        done_path.write_text("stale done")
        inodes = [out.stat().st_ino, log.stat().st_ino, done_path.stat().st_ino]
        (self.root / "build.sh").write_text("#!/bin/sh\ntouch '" + str(self.root / "Build/build-ran") + "'\n")
        result = self.run_host_harness(env, "--once")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        capture = pathlib.Path(self.tmp.name) / "tour args"
        self.assertEqual(["-ui-tour", str(out.resolve()), "-ui-tour-size", "1280x720", "-logFile", str(log.resolve())], capture.read_text().splitlines())
        self.assertFalse((self.root / "Build/build-ran").exists())
        done = json.loads((harness / "done").read_text())
        self.assertEqual("tour", done["mode"])
        self.assertEqual(0, done["exit_code"])
        self.assertEqual(0, done["tour_exit"])
        self.assertIsNone(done["build_exit"])
        self.assertEqual(str((harness / "build.log").resolve()), done["build_log"])
        self.assertTrue((out / "report.json").is_file())
        self.assertEqual(inodes, [out.stat().st_ino, log.stat().st_ino, done_path.stat().st_ino])
        self.assertFalse((harness / "build.log").exists())

    def test_host_harness_rejects_invalid_requests_without_launching(self):
        invalid = [b"build+tour --install\n", b"viewer+tour\n1280x720\n--install\n", b"viewer+tour; touch pwn\n", b"tour; id\n", b"tour\n1280x720; touch pwn\n", b"tour\n1280x720\nextra\n", b"tour\n" + b"x" * 129, b"tour\n639x480\n", b"tour\n3841x720\n", b"tour\n1280x479\n", b"tour\n1280x2161\n", b"tour\n\n", b"tour \n", b"tour\t\n", b"tour\x01\n", b"tour\x00\n", b"tour\xff\n"]
        for request in invalid:
            with self.subTest(request=request[:40]):
                harness, app, env = self.host_harness_fixture(request)
                result = self.run_host_harness(env, "--once")
                self.assertEqual(0, result.returncode, result.stdout + result.stderr)
                done = json.loads((harness / "done").read_text())
                self.assertEqual("invalid", done["mode"])
                self.assertEqual(2, done["exit_code"])
                self.assertIsNone(done["tour_exit"])
                self.assertTrue(done["error"])
                self.assertFalse((pathlib.Path(self.tmp.name) / "tour args").exists())

    def test_host_harness_build_modes_run_fixed_args_and_pin_new_viewer(self):
        for mode, expected_args, keep_app in (("viewer+tour", "--viewer-only", True),
                                               ("build+tour", "", False)):
            with self.subTest(mode=mode):
                harness, app, env = self.host_harness_fixture((mode + "\n640x480\n").encode())
                fresh = self.root / "fresh-viewer"
                fresh.write_text(app.read_text())
                fresh.chmod(0o755)
                if keep_app:
                    app.write_text("#!/bin/sh\nexit 99\n")
                else:
                    app.unlink()
                    shutil.rmtree(app.parents[2])
                env["UNITY"] = "/fixture/Unity"
                env["WATCHER_UNLISTED"] = "discard"
                build_log = harness / "build.log"
                build_log.write_text("stale build output")
                inode = build_log.stat().st_ino
                (self.root / "build.sh").write_text(
                    "#!/bin/sh\n"
                    'printf "argv=%s unity=%s unlisted=%s\\n" "$*" "$UNITY" "${WATCHER_UNLISTED-unset}"\n'
                    f"mkdir -p '{app.parent}'\n"
                    f"cp '{fresh}' '{app}'\n")
                result = self.run_host_harness(env, "--once")
                self.assertEqual(0, result.returncode, result.stdout + result.stderr)
                done = json.loads((harness / "done").read_text())
                self.assertEqual(mode, done["mode"])
                self.assertEqual("640x480", done["size"])
                self.assertEqual([0, 0, 0], [done[key] for key in ("build_exit", "tour_exit", "exit_code")])
                self.assertEqual(f"argv={expected_args} unity=/fixture/Unity unlisted=unset\n", build_log.read_text())
                self.assertEqual(inode, build_log.stat().st_ino)

    def test_host_harness_failed_builds_skip_tour(self):
        for body, code in (("exit 7", 7), ("sleep 10", 124)):
            with self.subTest(body=body):
                harness, app, env = self.host_harness_fixture(b"viewer+tour\n")
                (self.root / "build.sh").write_text("#!/bin/sh\necho build-started\n" + body + "\n")
                result = self.run_host_harness(env, "--once", "--build-timeout", "1", timeout=5)
                self.assertEqual(0, result.returncode, result.stdout + result.stderr)
                done = json.loads((harness / "done").read_text())
                self.assertEqual(code, done["build_exit"])
                self.assertEqual(code, done["exit_code"])
                self.assertEqual(code == 124, done["timed_out"])
                self.assertIsNone(done["tour_exit"])
                self.assertEqual("build-started\n", (harness / "build.log").read_text())
                self.assertFalse((pathlib.Path(self.tmp.name) / "tour args").exists())

    def test_host_harness_rejects_unknown_flags_and_extra_arguments(self):
        for args in (("--unknown",), ("--build-timeout", "0"), ("--build-timeout", "-1"),
                     ("--build-timeout", "1.5"), (str(self.root), str(self.root))):
            result = subprocess.run(["sh", str(self.root / "tools/host_harness.sh"), *args],
                                    text=True, capture_output=True)
            self.assertEqual(2, result.returncode)

    def test_host_harness_rejects_request_and_output_symlinks(self):
        for target_name in ("Player.log", "out", "out/nested", "done", "build.log", "status"):
            with self.subTest(target=target_name):
                shutil.rmtree(self.root / "Build", ignore_errors=True)
                harness, app, env = self.host_harness_fixture(b"tour\n")
                external = pathlib.Path(self.tmp.name) / ("external-" + target_name.replace("/", "-"))
                external.write_text("preserve me")
                path = harness / target_name
                if target_name == "out/nested":
                    (harness / "out").mkdir()
                    (harness / "out/sibling.png").write_text("keep sibling")
                else:
                    path.parent.mkdir(parents=True, exist_ok=True)
                path.symlink_to(external)
                result = self.run_host_harness(env, "--once")
                self.assertEqual("preserve me", external.read_text())
                if target_name == "out/nested":
                    self.assertEqual(0, result.returncode, result.stdout + result.stderr)
                    done = json.loads((harness / "done").read_text())
                    self.assertEqual("tour", done["mode"])
                    self.assertEqual(2, done["exit_code"])
                    self.assertIsNone(done["tour_exit"])
                    self.assertEqual("keep sibling", (harness / "out/sibling.png").read_text())
                else:
                    self.assertEqual(2, result.returncode)

    def test_host_harness_tour_without_a_built_viewer_reports_actionable_failure(self):
        harness, app, env = self.host_harness_fixture(b"tour\n")
        shutil.rmtree(app.parents[2])
        result = self.run_host_harness(env, "--once")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        done = json.loads((harness / "done").read_text())
        self.assertEqual(2, done["exit_code"])
        self.assertIn("viewer+tour", done["error"])
        self.assertIsNone(done["tour_exit"])

    def test_host_harness_rejects_linked_build_scripts_and_shared_hard_links(self):
        external = self.root.parent / "must not execute"
        marker = self.root / "unsafe-script-ran"
        content = f"#!/bin/sh\ntouch '{marker}'\n"
        external.write_text(content)
        build_script = self.root / "build.sh"
        for target, symlink in (("build.sh", True), ("build.sh", False),
                                ("request", False), ("build.log", False), ("done", False),
                                ("request.active", False)):
            with self.subTest(target=target, symlink=symlink):
                shutil.rmtree(self.root / "Build", ignore_errors=True)
                if build_script.exists() or build_script.is_symlink():
                    build_script.unlink()
                harness, app, env = self.host_harness_fixture(b"viewer+tour\n")
                if target != "build.sh":
                    build_script.write_text(content)
                path = build_script if target == "build.sh" else harness / target
                path.unlink(missing_ok=True)
                if symlink:
                    path.symlink_to(external)
                else:
                    os.link(external, path)
                result = self.run_host_harness(env, "--once")
                self.assertFalse(marker.exists())
                self.assertEqual(content, external.read_text())
                if target in ("build.sh", "request"):
                    self.assertEqual(0, result.returncode, result.stdout + result.stderr)
                    done = json.loads((harness / "done").read_text())
                    self.assertEqual(2, done["exit_code"])
                    self.assertIsNone(done["tour_exit"])
                else:
                    self.assertEqual(2, result.returncode, result.stdout + result.stderr)

    def test_host_harness_accepts_external_script_with_explicit_repo(self):
        harness, app, env = self.host_harness_fixture(b"tour\n")
        external_script = pathlib.Path(self.tmp.name) / "host watcher.sh"
        shutil.copy(REPO / "tools/host_harness.sh", external_script)
        result = self.run_host_harness(env, str(self.root), "--once", script=external_script)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        done = json.loads((harness / "done").read_text())
        self.assertEqual("tour", done["mode"])
        self.assertEqual(0, done["tour_exit"])

    def test_host_harness_fails_fast_for_invalid_checkout_paths(self):
        external = pathlib.Path(self.tmp.name) / "external checkout"
        external.mkdir()
        for kind in ("app symlink", "app directory symlink", "harness symlink", "Build symlink"):
            with self.subTest(kind=kind):
                shutil.rmtree(self.root / "Build", ignore_errors=True)
                external_build = external / "Build"
                shutil.rmtree(external_build, ignore_errors=True)
                external_build.mkdir()
                env = os.environ.copy()
                env["HOME"] = str(pathlib.Path(self.tmp.name) / ("home " + kind))
                pathlib.Path(env["HOME"]).mkdir(exist_ok=True)
                if kind == "Build symlink":
                    (external_build / "Liftoff Earth.app/Contents/MacOS").mkdir(parents=True)
                    target = external_build / "Liftoff Earth.app/Contents/MacOS/Liftoff Earth"
                    target.write_text("#!/bin/sh\nexit 0\n")
                    target.chmod(0o755)
                    (self.root / "Build").symlink_to(external_build)
                else:
                    (self.root / "Build").mkdir()
                    if kind in ("app symlink", "app directory symlink", "harness symlink"):
                        app = self.root / "Build/Liftoff Earth.app"
                        app_target = pathlib.Path(self.tmp.name) / "external app"
                        (app_target / "Contents/MacOS").mkdir(parents=True, exist_ok=True)
                        binary = app_target / "Contents/MacOS/Liftoff Earth"
                        binary.write_text("#!/bin/sh\nexit 0\n")
                        binary.chmod(0o755)
                        if kind == "app symlink":
                            app.mkdir()
                            (app / "Contents").mkdir()
                            (app / "Contents/MacOS").mkdir()
                            (app / "Contents/MacOS/Liftoff Earth").symlink_to(binary)
                        elif kind == "app directory symlink":
                            app.symlink_to(app_target)
                        else:
                            shutil.copytree(app_target, app)
                if kind == "harness symlink":
                    (external_build / ".harness").mkdir()
                    (self.root / "Build/.harness").symlink_to(external_build / ".harness")
                result = self.run_host_harness(env, "--once")
                self.assertEqual(2, result.returncode)
                if kind in ("app symlink", "app directory symlink"):
                    self.assertIn("expected a real directory" if kind == "app directory symlink"
                                  else "expected a regular executable", result.stderr)
                self.assertFalse((external_build / ".harness/status").exists())

    def test_host_harness_unlinks_request_symlink_without_reading_target(self):
        harness, app, env = self.host_harness_fixture()
        external = pathlib.Path(self.tmp.name) / "external request"
        external.write_text("tour\n")
        (harness / "request").symlink_to(external)
        result = self.run_host_harness(env, "--once")
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        self.assertEqual("tour\n", external.read_text())
        done = json.loads((harness / "done").read_text())
        self.assertEqual("invalid", done["mode"])
        self.assertEqual(2, done["exit_code"])
        self.assertIsNone(done["tour_exit"])
        self.assertFalse((harness / "request").exists())

    def test_host_harness_runs_startup_snapshot_after_source_app_changes(self):
        import time
        harness, app, env = self.host_harness_fixture()
        watcher = subprocess.Popen(["sh", str(self.root / "tools/host_harness.sh"), "--poll-seconds", "1"],
                                   text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env)
        try:
            pinned_root = pathlib.Path(env["HOME"]) / "Library/Caches/liftoff-ui-harness"
            deadline = time.monotonic() + self.harness_startup_seconds
            while time.monotonic() < deadline:
                if (harness / "status").exists():
                    break
                time.sleep(0.02)
            self.assertEqual(1, len(list(pinned_root.rglob("Liftoff Earth"))),
                             "Viewer was not copied at startup")
            app.write_text("#!/bin/sh\nexit 99\n")
            app.chmod(0o755)
            (harness / "request").write_text("tour\n")
            for _ in range(250):
                if (harness / "done").exists():
                    break
                time.sleep(0.02)
            self.assertTrue((harness / "done").exists())
            capture = pathlib.Path(self.tmp.name) / "tour args"
            self.assertIn("-ui-tour", capture.read_text().splitlines())
            self.assertEqual(0, json.loads((harness / "done").read_text())["tour_exit"])
        finally:
            watcher.terminate()
            watcher.communicate(timeout=5)

    def test_host_harness_and_build_wrapper_have_valid_shell_syntax(self):
        for script in (self.root / "build.sh", self.root / "tools/host_harness.sh"):
            for shell in ("sh", "bash", "zsh"):
                result = subprocess.run([shell, "-n", str(script)], text=True, capture_output=True)
                if result.returncode == 127 and shell == "zsh":
                    continue
                self.assertEqual(0, result.returncode, result.stdout + result.stderr)

    def test_host_harness_timeout_is_reported(self):
        harness, app, env = self.host_harness_fixture(b"tour\n", "#!/bin/sh\nsleep 10\n")
        result = self.run_host_harness(env, "--once", "--timeout", "1", timeout=5)
        self.assertEqual(0, result.returncode, result.stdout + result.stderr)
        done = json.loads((harness / "done").read_text())
        self.assertTrue(done["timed_out"])
        self.assertEqual(124, done["tour_exit"])

    def test_host_harness_term_stops_process_and_clears_active_request(self):
        import signal
        import time
        for mode in ("tour", "viewer+tour"):
            with self.subTest(mode=mode):
                pid_file = pathlib.Path(self.tmp.name) / "child pid"
                pid_file.unlink(missing_ok=True)
                child = "#!/bin/sh\necho $$ > '" + str(pid_file) + "'\nexec sleep 30\n"
                harness, app, env = self.host_harness_fixture((mode + "\n").encode(), child)
                if mode == "viewer+tour":
                    (self.root / "build.sh").write_text(child)
                watcher = subprocess.Popen(["sh", str(self.root / "tools/host_harness.sh")], text=True,
                                           stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env)
                try:
                    deadline = time.monotonic() + self.harness_startup_seconds
                    while time.monotonic() < deadline:
                        if pid_file.exists():
                            break
                        time.sleep(0.02)
                    self.assertTrue(pid_file.exists(), f"{mode} did not start")
                    pid = int(pid_file.read_text())
                    self.assertEqual(f"running mode={mode}", (harness / "status").read_text().strip())
                    watcher.send_signal(signal.SIGTERM)
                    stdout, stderr = watcher.communicate(timeout=5)
                    self.assertEqual(0, watcher.returncode, stdout + stderr)
                    self.assertEqual("idle", (harness / "status").read_text().strip())
                    self.assertFalse((harness / "request.active").exists())
                    cache = pathlib.Path(env["HOME"]) / "Library/Caches/liftoff-ui-harness"
                    self.assertFalse(list(cache.glob("*")))
                    with self.assertRaises(ProcessLookupError):
                        os.kill(pid, 0)
                finally:
                    if watcher.poll() is None:
                        watcher.kill()
                        watcher.wait()

    def test_clean_copy_build_and_shared_files_with_spaces(self):
        unity, env = self.fake_tools()
        env["FAKE_HOST_ARCH"] = "arm64"
        output = pathlib.Path(self.tmp.name) / "built viewer.app"
        p = self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertTrue((output / "Contents/MacOS/Liftoff Earth").is_file())
        self.assertIn("Unity build log: ", p.stdout)
        plist = __import__("plistlib").loads((output / "Contents/Info.plist").read_bytes())
        self.assertIs(plist["LSAppNapIsDisabled"], True, "the installed app keeps streaming while Liftoff has focus")
        self.assertEqual("fixture", plist["CFBundleName"])
        self.assertIn("Follow build progress with: tail -f '", p.stdout)
        self.assertIn("Timing: sync and key scan", p.stdout)
        self.assertIn("Timing: Unity", p.stdout)
        cached_project = self.root / "Build/liftoff-viewer-cache/project"
        self.assertTrue((cached_project / "Library/cache-sentinel").exists() is False)

    def test_startup_home_defers_tileset_until_place_selection(self):
        tiles = (REPO / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        self.assertIn("if (HomeMenu.Open) { EnsureGeoreference(); return true; }", tiles)
        self.assertIn("if (!Tileset)", tiles)
        self.assertIn("ResearchTileCacheHost.Start(); Create(false); MarkLoadStarted(); ShowSnapshot(lat, lon);", tiles)

    def test_macos_app_plist_disables_nap_idempotently(self):
        plist = pathlib.Path(self.tmp.name) / "Info.plist"
        plist.write_bytes(__import__("plistlib").dumps({"CFBundleName": "fixture"}))
        script = REPO / "tools/set_macos_app_plist.py"
        for _ in range(2):
            subprocess.run(["python3", str(script), str(plist)], check=True)
        values = __import__("plistlib").loads(plist.read_bytes())
        self.assertEqual("Liftoff Earth", values["CFBundleDisplayName"])
        self.assertIs(values["LSAppNapIsDisabled"], True)
        self.assertIs(values["NSSupportsAutomaticTermination"], False)
        self.assertIs(values["NSSupportsSuddenTermination"], False)

    def test_cache_reuse_stale_source_deletion_secrets_and_clean_option(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "viewer with spaces.app"
        cached = self.root / "Build/liftoff-viewer-cache/project"
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        library = cached / "Library"
        library.mkdir()
        (library / "cache-sentinel").write_text("keep")
        stale = cached / "Assets/stale-authored.txt"
        stale.write_text("remove me")
        secret = self.root / "src/GoogleEarthViewer/google_maps_key.txt"
        secret.write_text("AIza" + "x" * 35)
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertTrue((library / "cache-sentinel").exists())
        self.assertFalse(stale.exists())
        self.assertFalse((cached / "google_maps_key.txt").exists())
        self.assertFalse((cached / "Library/google_maps_key.txt").exists())
        secret.unlink()
        self.run_script("build_viewer_macos.sh", "--clean-viewer", unity, output, env=env)
        self.assertFalse((library / "cache-sentinel").exists())
        self.assertTrue((output / "Contents/MacOS/Liftoff Earth").exists())

    def test_authored_scan_skips_generated_dirs_but_app_scan_is_recursive(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "viewer.app"
        for dirname in ("Logs", "UserSettings"):
            generated = self.root / "src/GoogleEarthViewer" / dirname
            generated.mkdir()
            (generated / "local.txt").write_text("AIza" + "x" * 35)
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertTrue(output.is_dir())
        env["FAKE_APP_KEY"] = "1"
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=2, env=env)
        self.assertIn("possible Google API key", p.stderr)

    def test_shared_sync_deletes_stale_files_without_churning_unchanged_mtime(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "viewer.app"
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        shared = self.root / "Build/liftoff-viewer-cache/project/Assets/Shared"
        stale = shared / "Stale.cs"
        stale.write_text("stale")
        source = shared / "Wire.cs"
        preserved = source.stat().st_mtime_ns
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertFalse(stale.exists())
        self.assertEqual(preserved, source.stat().st_mtime_ns)

    def test_checksum_sync_copies_same_size_same_mtime_changes_and_preserves_cache(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "viewer.app"
        source_project = self.root / "src/GoogleEarthViewer/Assets/SourceFixture.cs"
        source_shared = self.root / "src/LiftoffPassthru/Shared/Wire.cs"
        cached = self.root / "Build/liftoff-viewer-cache/project"
        self.run_script("build_viewer_macos.sh", unity, output, env=env)

        library_sentinel = cached / "Library/cache-sentinel"
        library_sentinel.parent.mkdir(parents=True)
        library_sentinel.write_text("keep")
        cached_project_file = cached / "Assets/SourceFixture.cs"
        cached_shared_file = cached / "Assets/Shared/Wire.cs"
        unchanged = cached / "Assets/Shared/PlatformPaths.cs"
        unchanged_mtime = unchanged.stat().st_mtime_ns
        preserved_mtime = 1_700_000_000_000_000_000
        for source, target in ((source_project, cached_project_file), (source_shared, cached_shared_file)):
            os.utime(source, ns=(preserved_mtime, preserved_mtime))
            os.utime(target, ns=(preserved_mtime, preserved_mtime))

        for path, replacement in ((source_project, "newcode\n"), (source_shared, "newfile\n")):
            old_mtime = path.stat().st_mtime_ns
            old_length = path.stat().st_size
            path.write_text(replacement)
            self.assertEqual(old_length, path.stat().st_size)
            os.utime(path, ns=(path.stat().st_atime_ns, old_mtime))

        self.assertEqual(cached_project_file.stat().st_mtime_ns, source_project.stat().st_mtime_ns)
        self.assertEqual(cached_shared_file.stat().st_mtime_ns, source_shared.stat().st_mtime_ns)
        self.run_script("build_viewer_macos.sh", unity, output, env=env)

        self.assertEqual("newcode\n", cached_project_file.read_text())
        self.assertEqual("newfile\n", cached_shared_file.read_text())
        self.assertTrue(library_sentinel.is_file())
        self.assertEqual(unchanged_mtime, unchanged.stat().st_mtime_ns)

    def test_second_build_excludes_source_shared_symlink_and_preserves_cache(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "viewer.app"
        source_project = self.root / "src/GoogleEarthViewer"
        source_link = source_project / "Assets/Shared"
        source_link.symlink_to("../../LiftoffPassthru/Shared")
        self.assertTrue(source_link.is_symlink())

        cached = self.root / "Build/liftoff-viewer-cache/project"
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        library = cached / "Library"
        library.mkdir()
        (library / "cache-sentinel").write_text("keep")
        shared = cached / "Assets/Shared"
        code = shared / "Wire.cs"
        meta = shared / "Wire.cs.meta"
        code_mtime = code.stat().st_mtime_ns
        meta_mtime = meta.stat().st_mtime_ns
        stale_shared = shared / "Stale.cs"
        stale_shared.write_text("remove")
        stale_authored = cached / "Assets/stale-authored.txt"
        stale_authored.write_text("remove")

        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertTrue((library / "cache-sentinel").is_file())
        self.assertFalse(stale_authored.exists())
        self.assertFalse(stale_shared.exists())
        self.assertEqual(code_mtime, code.stat().st_mtime_ns)
        self.assertEqual(meta_mtime, meta.stat().st_mtime_ns)
        self.assertTrue(meta.is_file())

        (output / "prior-build").write_text("keep previous output")
        env["FAKE_NO_OUTPUT"] = "1"
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=1, env=env)
        self.assertIn("Unity did not produce expected app", p.stderr)
        self.assertEqual("keep previous output", (output / "prior-build").read_text())

    def test_wrapper_lock_is_acquired_before_dotnet_and_preserves_existing_logs(self):
        unity, env = self.fake_tools()
        started = pathlib.Path(self.tmp.name) / "dotnet started"
        release = pathlib.Path(self.tmp.name) / "release dotnet"
        dotnet = unity.parent / "dotnet"
        dotnet.write_text(f"#!/bin/sh\ntouch '{started}'\nwhile [ ! -e '{release}' ]; do sleep 0.02; done\n")
        dotnet.chmod(0o755)
        game = pathlib.Path(self.tmp.name) / "Liftoff game"
        (game / "Liftoff.app/Contents/Resources/Data/Managed").mkdir(parents=True)
        (game / "BepInEx/core").mkdir(parents=True)
        (game / "BepInEx/core/BepInEx.dll").write_text("loader")
        logs = self.root / "Build/logs"
        logs.mkdir(parents=True)
        sentinel = logs / "viewer-build.log"
        command = ["sh", str(self.root / "build.sh"), "--unity", str(unity), "--game-root", str(game)]
        first = subprocess.Popen(command, text=True, stdout=subprocess.PIPE, stderr=subprocess.PIPE, env=env)
        try:
            for _ in range(300):
                if started.exists():
                    break
                import time; time.sleep(0.02)
            self.assertTrue(started.exists(), "first wrapper never reached dotnet")
            sentinel.write_text("preserve me")
            second = subprocess.run(command, text=True, capture_output=True, env=env)
            self.assertEqual(2, second.returncode, second.stdout + second.stderr)
            self.assertIn("owner PID:", second.stderr)
            self.assertEqual("preserve me", sentinel.read_text())
        finally:
            release.touch()
            stdout, stderr = first.communicate(timeout=10)
        self.assertEqual(0, first.returncode, stdout + stderr)

    def test_lock_refuses_concurrent_build_and_releases_after_failure(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "viewer.app"
        lock = self.root / "Build/.liftoff-viewer-build.lock"
        lock.parent.mkdir(parents=True)
        lock.mkdir()
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=2, env=env)
        self.assertIn("Another viewer build is active", p.stderr)
        lock.rmdir()
        # A successful invocation owns and releases its lock.
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertFalse(lock.exists())

    def test_clean_copy_build_replaces_existing_output_and_keeps_rollback(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "Liftoff Earth.app"
        output.mkdir()
        (output / "prior-build").write_text("working")
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertFalse((output / "prior-build").exists())
        backups = list(output.parent.glob(".liftoff-viewer-rollback-*.app"))
        self.assertEqual(1, len(backups))
        self.assertEqual("working", (backups[0] / "prior-build").read_text())

    def test_failed_final_replace_restores_previous_output(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "Liftoff Earth.app"
        output.mkdir()
        (output / "prior-build").write_text("working")
        env["FAIL_APP_INSTALL"] = "1"
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=1, env=env)
        self.assertIn("prior output restored", p.stderr)
        self.assertEqual("working", (output / "prior-build").read_text())
        self.assertEqual([], list(output.parent.glob(".liftoff-viewer-rollback-*.app")))

    def test_unity_success_without_fresh_app_preserves_previous_output(self):
        unity, env = self.fake_tools()
        output = pathlib.Path(self.tmp.name) / "existing viewer.app"
        output.mkdir()
        (output / "prior-build").write_text("working")
        env["FAKE_NO_OUTPUT"] = "1"
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=1, env=env)
        self.assertIn("Unity did not produce expected app", p.stderr)
        self.assertEqual("working", (output / "prior-build").read_text())

    def test_build_wrapper_help_is_available_before_prerequisite_checks(self):
        p = subprocess.run(["sh", str(self.root / "build.sh"), "--help"], text=True, capture_output=True)
        self.assertEqual(0, p.returncode, p.stderr)
        self.assertIn("--install", p.stdout)
        self.assertIn("GAME_ROOT", p.stdout)
        self.assertIn("--clean-viewer", p.stdout)
        self.assertIn("native arm64 on Apple Silicon and x86_64 on Intel", p.stdout)

    def test_invalid_architecture_is_rejected_before_wrapper_writes(self):
        p = subprocess.run(["sh", str(self.root / "build.sh"), "--viewer-arch", "universal"],
                           text=True, capture_output=True)
        self.assertEqual(2, p.returncode)
        self.assertIn("Unsupported viewer architecture", p.stderr)
        self.assertFalse((self.root / "Build").exists())
        unity, env = self.fake_tools()
        p = self.run_script("build_viewer_macos.sh", unity, pathlib.Path(self.tmp.name) / "viewer.app",
                            expect=2, env={**env, "LIFTOFF_VIEWER_ARCH": "universal"})
        self.assertIn("Unsupported LIFTOFF_VIEWER_ARCH", p.stderr)
        self.assertFalse(self.unity_ran.exists())

    def test_arm64_output_is_accepted_and_architecture_mismatch_rejected(self):
        unity, env = self.fake_tools(archs="arm64")
        output = pathlib.Path(self.tmp.name) / "arm viewer.app"
        env["LIFTOFF_VIEWER_ARCH"] = "arm64"
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertTrue(output.is_dir())
        mismatch_unity, mismatch_env = self.fake_tools(archs="x86_64")
        mismatch_env["LIFTOFF_VIEWER_ARCH"] = "arm64"
        mismatch = self.run_script("build_viewer_macos.sh", mismatch_unity,
                                   pathlib.Path(self.tmp.name) / "mismatch.app", expect=1, env=mismatch_env)
        self.assertIn("Expected a arm64-only app", mismatch.stderr)

    def test_wrapper_selects_viewer_architecture(self):
        unity, _ = self.fake_tools()
        capture = pathlib.Path(self.tmp.name) / "unity architecture"
        dotnet = unity.parent / "dotnet"
        dotnet.write_text("#!/bin/sh\nexit 0\n")
        dotnet.chmod(0o755)
        game = pathlib.Path(self.tmp.name) / "Liftoff game"
        (game / "Liftoff.app/Contents/Resources/Data/Managed").mkdir(parents=True)
        (game / "BepInEx/core").mkdir(parents=True)
        (game / "BepInEx/core/BepInEx.dll").write_text("loader")
        command = ["sh", str(self.root / "build.sh"), "--unity", str(unity), "--game-root", str(game)]
        for host_arch, override, expected in (
            ("arm64", [], "arm64"),
            ("x86_64", [], "x86_64"),
            ("", [], "x86_64"),
            ("arm64", ["--viewer-arch", "x86_64"], "x86_64"),
            ("x86_64", ["--viewer-arch", "arm64"], "arm64"),
        ):
            with self.subTest(host_arch=host_arch, override=override):
                _, env = self.fake_tools(archs=expected)
                p = subprocess.run(command + override, text=True, capture_output=True,
                                   env=dict(env, FAKE_HOST_ARCH=host_arch, FAKE_ARCH_CAPTURE=str(capture)))
                self.assertEqual(0, p.returncode, p.stdout + p.stderr)
                self.assertEqual(expected, capture.read_text())
                capture.unlink()

    def test_wrapper_passes_clean_viewer_flag_to_low_level_builder(self):
        unity, env = self.fake_tools()
        capture = pathlib.Path(self.tmp.name) / "dotnet args"
        dotnet = unity.parent / "dotnet"
        dotnet.write_text(f"#!/bin/sh\nprintf '%s\\n' \"$@\" > '{capture}'\n")
        dotnet.chmod(0o755)
        game = pathlib.Path(self.tmp.name) / "Liftoff game"
        (game / "Liftoff.app/Contents/Resources/Data/Managed").mkdir(parents=True)
        (game / "BepInEx/core").mkdir(parents=True)
        (game / "BepInEx/core/BepInEx.dll").write_text("loader")
        cache_sentinel = self.root / "Build/liftoff-viewer-cache/project/Library/old-cache"
        cache_sentinel.parent.mkdir(parents=True)
        cache_sentinel.write_text("old")
        (self.root / "Build/liftoff-viewer-cache/.liftoff-viewer-cache-owner").write_text("liftoff-viewer-cache-v1\n")
        p = subprocess.run(["sh", str(self.root / "build.sh"), "--clean-viewer", "--unity", str(unity), "--game-root", str(game)],
                           text=True, capture_output=True, env=env)
        self.assertEqual(0, p.returncode, p.stdout + p.stderr)
        self.assertFalse(cache_sentinel.exists())

    def test_build_key_scan_fails_closed_without_ripgrep(self):
        # Regression: the scan used rg, which plain sh usually lacks, so a missing tool silently skipped the check.
        unity, env = self.fake_tools()
        scene = self.root / "src/GoogleEarthViewer/Assets/unityproject.unity"
        scene.write_text("url: https://tile.googleapis.com/v1/3dtiles/root.json?key=AIza" + "x" * 35 + "\n")
        output = pathlib.Path(self.tmp.name) / "built viewer.app"
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=2, env=env)
        self.assertIn("possible Google API key", p.stderr)
        self.assertFalse(self.unity_ran.exists())
        self.assertFalse(output.exists())

    def test_build_allows_excluded_local_key_file(self):
        unity, env = self.fake_tools()
        (self.root / "src/GoogleEarthViewer/google_maps_key.txt").write_text("AIza" + "y" * 35 + "\n")
        output = pathlib.Path(self.tmp.name) / "built viewer.app"
        self.run_script("build_viewer_macos.sh", unity, output, env=env)
        self.assertTrue(output.is_dir())

    def test_build_rejects_universal_app(self):
        unity, env = self.fake_tools(archs="x86_64 arm64")
        output = pathlib.Path(self.tmp.name) / "built viewer.app"
        p = self.run_script("build_viewer_macos.sh", unity, output, expect=1, env=env)
        self.assertIn("x86_64-only", p.stderr)
        self.assertFalse(output.exists())

    def test_build_architecture_check_with_real_lipo(self):
        clang = shutil.which("clang")
        if not clang or not shutil.which("lipo"):
            self.skipTest("clang/lipo unavailable")
        unity, env = self.fake_tools(archs=None)
        src = pathlib.Path(self.tmp.name) / "main.c"
        src.write_text("int main(void) { return 0; }\n")
        for arch, expect in (("arm64", 1), ("x86_64", 0)):
            exe = pathlib.Path(self.tmp.name) / f"exe-{arch}"
            c = subprocess.run([clang, "-arch", arch, "-o", str(exe), str(src)], capture_output=True, text=True)
            if c.returncode:
                self.skipTest(f"clang cannot target {arch}: {c.stderr.strip()}")
            output = pathlib.Path(self.tmp.name) / f"built {arch}.app"
            self.run_script("build_viewer_macos.sh", unity, output, expect=expect, env=dict(env, FAKE_EXE=str(exe)))
            self.assertEqual(expect == 0, output.exists())

    def test_build_refuses_output_inside_source_tree_or_without_app_suffix(self):
        unity, env = self.fake_tools()
        assets = self.root / "src/GoogleEarthViewer/Assets"
        before = sorted(assets.rglob("*"))
        for output in (assets / "new dir/viewer.app", self.root / "src/LiftoffPassthru/Shared/viewer.app",
                       pathlib.Path(self.tmp.name) / "viewer"):
            self.run_script("build_viewer_macos.sh", unity, output, expect=2, env=env)
        self.assertEqual(before, sorted(assets.rglob("*")))
        self.assertFalse(self.unity_ran.exists())

    def test_plugin_install_refuses_symlinks(self):
        plugin = pathlib.Path(self.tmp.name) / "plugin.dll"
        plugin.write_text("plugin")
        game = pathlib.Path(self.tmp.name) / "game"
        (game / "Liftoff.app").mkdir(parents=True)
        (game / "BepInEx/core").mkdir(parents=True)
        (game / "BepInEx/core/BepInEx.dll").write_text("loader")
        dest = game / "BepInEx/plugins/LiftoffPassthru"
        dest.mkdir(parents=True)
        elsewhere = game / "Liftoff.app/Contents/injected.dll"
        (dest / "LiftoffPassthru.Liftoff.dll").symlink_to(elsewhere)
        self.run_script("install_plugin_macos.sh", plugin, game, expect=2)
        self.assertFalse(elsewhere.exists())
        shutil.rmtree(game / "BepInEx/plugins")
        (game / "BepInEx/plugins").symlink_to(game / "Liftoff.app")
        self.run_script("install_plugin_macos.sh", plugin, game, expect=2)
        self.assertFalse((game / "Liftoff.app/LiftoffPassthru").exists())


class SourceChecks(unittest.TestCase):
    assets = REPO / "src/GoogleEarthViewer/Assets"
    scripts = assets / "Scripts"

    def test_wave2_version_badge_matches_viewer_and_plugin_versions(self):
        ui = (self.scripts / "ViewerUi.cs").read_text()
        boot = (self.scripts / "ViewerBoot.cs").read_text()
        settings = (self.assets.parent / "ProjectSettings/ProjectSettings.asset").read_text()
        plugin = (REPO / "src/LiftoffPassthru/LiftoffSide/LPlugin.cs").read_text()
        version = re.search(r'public const string Current = "v(\d+\.\d+\.\d+)";', ui)
        self.assertIsNotNone(version)
        self.assertEqual(version[1], "0.2.3")
        for doc in ("GLOSSARY.md", "DRONE_CONTRACT.md"):
            self.assertIn(f"`v{version[1]}`", (REPO / "docs" / doc).read_text())
        self.assertIn(f"bundleVersion: {version[1]}\n", settings)
        self.assertIn(f'public const string Version = "{version[1]}";', plugin)
        self.assertIn("AddComponent<VersionOverlay>()", boot)
        overlay = ui.split("class VersionOverlay", 1)[1].split("class FpsCounter", 1)[0]
        self.assertIn("GUI.Label(rect, ViewerVersion.Current", overlay)
        self.assertIn("HomeMenu.ArrangePause(ViewerUi.Width, ViewerUi.Height).Hotkeys", overlay)

    def test_wave2_builder_pause_follows_the_current_link(self):
        race = (self.scripts / "RaceController.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        enter = race.split("public void EnterBuilder(bool openManager = true)", 1)[1].split("public void ExitBuilder", 1)[0]
        self.assertIn('SendSettings(("Paused", "1"))', enter)
        self.assertIn("HomeMenu.ConsumeResumeGoggles()", enter)
        self.assertRegex(home, r"ExitPauseForBuilder\(\);\s+race\.EnterBuilder\(\);")
        relink = link.split("internal void DoLink(", 1)[1].split("private static bool LiftoffPaused", 1)[0]
        self.assertRegex(relink, r'_ep\.Send\(_ms\);\s+if \(LiftoffPaused\) SendSettings\(\("Paused", "1"\)\);')
        exit_builder = race.split("public void ExitBuilder(bool keepDronePaused = false)", 1)[1].split("public void ToggleBuilder", 1)[0]
        self.assertIn('!keepDronePaused && !HomeMenu.Paused && Link.Instance && Link.Instance.LinkRequested', exit_builder)
        self.assertRegex(exit_builder, r"ExitBuilder\(keepDronePaused: true\);\s+HomeMenu\.SetPaused\(true\);")

    def test_wave2_flight_track_toggle_drives_race_rendering(self):
        config = (self.scripts / "ViewerKey.cs").read_text()
        race = (self.scripts / "RaceController.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("public bool showRaceFlightTrack = true;", config)
        self.assertIn("ViewerKey.Config.showRaceFlightTrack = value;", race)
        self.assertIn("bool visible = ShowFlightTrack &&", race)
        self.assertIn('race.ShowFlightTrack, "pause.toggle.race_track"', home)
        self.assertIn("race.ShowFlightTrack = showTrack;", home)

    def test_wave2_only_builder_draws_gate_and_track_arrows(self):
        race = (self.scripts / "RaceController.cs").read_text()
        self.assertIn('CreateVisual("Race gate", IsRacing ? _flightGateMesh : _gateMesh)', race)
        assets = race.split("private bool EnsureVisualAssets()", 1)[1]
        frame, arrows = assets.split("_flightGateMesh = GateMesh(", 1)
        self.assertEqual(frame.count("AddBar("), 4)
        self.assertEqual(arrows.split("_gateMesh = GateMesh(", 1)[0].count("AddBar("), 2)
        self.assertIn("index != finish && (IsBuilderActive || !GateAt(index).isPortal)", race)
        track = race.split("private void BuildTrackMesh(", 1)[1].split("\n        }", 1)[0]
        flight, builder = track.split("if (IsRacing)", 1)[1].split("else", 1)
        self.assertIn("width = active ? 0.0715f : 0.039f;", flight)
        self.assertIn("0.416f) : new Color(0.36f, 0.8f, 1f, 0.182f)", flight)
        self.assertIn("width = portal ? 0.08f : selected ? 0.22f : 0.13f;", builder)
        self.assertRegex(track, r"if \(IsBuilderActive && !portal && step % 6 == 3\)\s+\{\s+Vector3 tail")
        self.assertEqual(track.count("AddTrackRibbon(vertices, indices, colors, previous, current,"), 2)
        self.assertRegex(track, r"AddTrackRibbon\(vertices, indices, colors, previous, current, side \* width, color\);\s+if \(IsBuilderActive\)\s+AddTrackRibbon\(vertices, indices, colors, previous, current, up \* width, color\);")
        self.assertIn("const int segmentVertices = 8 * 4;", race)

    def test_wave2_quick_edit_and_test_start_controls(self):
        race = (self.scripts / "RaceController.cs").read_text()
        hud = (self.scripts / "RaceHud.cs").read_text()
        self.assertIn("PrepareRace(TestStartGateIndex);", race)
        self.assertIn("EnterBuilder(openManager: false);", race)
        self.assertIn("MarkerPosition(TestStartGateIndex)", race)
        for label in ('"Last 5"', '"Last 10"', '"Test Here"'):
            self.assertIn(label, hud)
        self.assertIn("race.StartTestFlightLastGates(lastFive ? 5 : 10);", hud)
        self.assertIn("race.EditCurrentRace();", hud)

    def test_wave2_portal_gate_render_and_settings_command(self):
        race = (self.scripts / "RaceController.cs").read_text()
        course = (self.scripts / "RaceCourse.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        liftoff = REPO / "src/LiftoffPassthru/LiftoffSide"
        bridge = (liftoff / "Bridge.cs").read_text()
        shader = (self.assets / "Shaders/PortalWindow.shader").read_text()
        build = (self.assets / "Editor/BuildViewer.cs").read_text()
        self.assertIn("public bool isPortal;", course)
        self.assertIn('Shader "Liftoff/PortalWindow"', shader)
        self.assertIn('"Liftoff/PortalWindow"', build)
        self.assertIn('material.SetTexture("_MainTex", _portalViews[slot]);', race)
        self.assertIn("SendPortalTeleport(destination, rotation);", race)
        send = link.split("public void SendPortalTeleport(", 1)[1].split("\n        }", 1)[0]
        command = send.index('SendSettings(("PortalTeleport",')
        self.assertLess(send.index("if (!Linked) return;"), command)
        for action in ("ClearTrail();", "_snapStart = _snapCount = 0;", "Latest = null;"):
            self.assertLess(command, send.index(action))
        self.assertIn("_portalHoldUntil = Wire.Now() + 0.30;", send)
        self.assertIn('string value = _settings.Str("PortalTeleport", "");', bridge)
        self.assertIn("ApplyPortalTeleport();", bridge)
        self.assertIn("public const ushort Version = 2;", (liftoff.parent / "Shared/Wire.cs").read_text())

    def test_wave2_portal_views_resize_and_register_with_cesium(self):
        race = (self.scripts / "RaceController.cs").read_text()
        tiles = (self.scripts / "WorldTiles.cs").read_text()
        render = race.split("private void RenderPortalView(", 1)[1].split("\n        }", 1)[0]
        for token in ("viewer.pixelWidth", "viewer.pixelHeight", "1920f / Mathf.Max(srcW, srcH)",
                      "srcW * rtScale", "srcH * rtScale", ".width != rtW", ".height != rtH",
                      "new RenderTexture(rtW, rtH, 24)", "portal.targetTexture = _portalViews[slot]"):
            self.assertIn(token, render)
        self.assertIn("WorldTiles.Instance?.RegisterExtraCamera(_portalCameras[slot]);", render)
        for slot in ("0", "1", "i"):
            self.assertIn(f"WorldTiles.Instance?.UnregisterExtraCamera(_portalCameras[{slot}]);", race)
        register = tiles.split("void RegisterExtraCamera(Camera camera)", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_groundCameraManager.additionalCameras", register)
        self.assertIn("if (!cameras.Contains(camera)) cameras.Add(camera);", register)
        unregister = tiles.split("void UnregisterExtraCamera(Camera camera)", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_groundCameraManager.additionalCameras.Remove(camera);", unregister)

    def test_portal_camera_keeps_unscaled_offset(self):
        race = (self.scripts / "RaceController.cs").read_text()
        transform = race.split("void PortalTransform(", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(transform, r"Vector3 offset = inverse \* \(point - entry.position\);\s+if \(crossing\)")
        self.assertIn("Portal camera view remains unscaled", race)
        self.assertNotIn("The eye is on the exit plane", race)
        self.assertIn("FlightCamera.ConfigureBaseCamera(portal);", race)
        self.assertIn("The portal camera keeps its unscaled offset.", (REPO / "docs/GLOSSARY.md").read_text())
        self.assertNotIn("see out from the center of the next gate", (REPO / "docs/GOOGLE_EARTH_README.md").read_text())

    def test_wave2_portals_preserve_crossing_direction_and_race_order(self):
        race = (self.scripts / "RaceController.cs").read_text()
        self.assertIn("crossingSign = start.z < 0f && end.z >= 0f ? 1f : -1f;", race)
        self.assertIn("crossingSign, afterCrossing, advanceRace: true", race)
        self.assertIn("i == NextGateIndex || !GateAt(i).isPortal", race)
        self.assertIn("pSign, 0f, advanceRace: false", race)
        update, traverse = race.split("private void UpdateRace()", 1)[1].split("private bool TryTraversePortal(", 1)
        traverse = traverse.split("\n        }", 1)[0]
        self.assertIn("((pose.Flags ^ _previousPoseFlags) & Wire.FlagPortalPhase) != 0", update)
        self.assertRegex(update, r"if \(phaseChanged\)\s+\{\s+if \(advanceRace\) AdvanceThroughPortal\(afterCrossing\);")
        self.assertIn("if (_hasPreviousPose && !phaseChanged &&", update)
        self.assertNotIn("AdvanceThroughPortal(", traverse)
        self.assertIn("_pendingPortal = (advanceRace, afterCrossing);", traverse)
        self.assertIn("_lastPortal = index;", traverse)
        self.assertIn("Time.unscaledTime < _portalCooldownUntil && "
                      "(index == _lastPortal || index == (_lastPortal + 1) % GateCount)", " ".join(traverse.split()))
        self.assertIn("_portalCooldownUntil = Time.unscaledTime + 0.5f;", traverse)
        self.assertIn("PortalTransform(entry, exit, crossing, true, crossingSign,", race)
        crossing = race.split("if (crossing)", 1)[1].split("}", 1)[0]
        self.assertIn("offset.x = Mathf.Clamp(offset.x * sx, -exit.width * 0.42f, exit.width * 0.42f);", crossing)
        self.assertIn("offset.y = Mathf.Clamp(offset.y * sy, -exit.height * 0.42f, exit.height * 0.42f);", crossing)
        self.assertIn("offset.z = (crossingSign >= 0f ? 1f : -1f) * 1.5f;", crossing)
        self.assertIn("destination = exit.position + exit.Rotation * offset;", race)
        self.assertIn("float sx = entry.width > 1e-3f ? exit.width / entry.width : 1f;", crossing)
        self.assertIn("float sy = entry.height > 1e-3f ? exit.height / entry.height : 1f;", crossing)
        self.assertIn("rotation = exit.Rotation * inverse;", race)
        self.assertIn('Notice("Portal requires updated Liftoff plugin', race)

    def test_portal_rejects_delayed_commands_and_entrance_poses(self):
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        self.assertIn("_portalTeleportSeen.HasValue && unchecked(sequence - _portalTeleportSeen.Value) <= 0", bridge)
        self.assertIn("_portalTeleportSeen = sequence;", bridge)
        self.assertIn("case Wire.Settings: ReadSettings(r, time);", bridge)
        stale, newer = bridge.split("if (sent < _movementSent)", 1)[1].split("else if", 1)
        for key, saved in (("FloorY", "floor"), ("SetPad", "pad"), ("PortalTeleport", "portal")):
            self.assertIn(f'_settings.Set("{key}", {saved});', stale)
        self.assertTrue(" ".join(newer.split()).startswith(
            '(_settings.Str("PortalTeleport", "") != portal || _settings.Str("SetPad", "") != pad) _movementSent = sent;'))
        self.assertRegex(bridge, r"if \(type == Wire.Reset && _linked\)\s+\{\s+"
                                 r"if \(time < _movementSent\) continue;\s+_movementSent = time;")
        pose = link.split("private void ReadPose(", 1)[1].split("\n        }", 1)[0]
        self.assertLess(pose.index("sent <= _lastPoseSent"), pose.index("_lastPoseSent = sent;"))
        self.assertLess(pose.index("_lastPoseSent = sent;"), pose.index("if (_portalHoldActive &&"))
        self.assertLess(pose.index("if (_portalHoldActive &&"), pose.index("ToLocal(sent)"))
        self.assertRegex(link, r"Receive\(\);\s+if \(_portalHoldActive && Wire.Now\(\) >= _portalHoldUntil\)")

    def test_wave3_portal_teleport_sync_and_floor_guard(self):
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        stream = (self.scripts / "WorldStream.cs").read_text()
        fake = (REPO / "tools/fakepeer_drone.py").read_text()
        self.assertIn("private void FixedUpdate()", bridge)
        fixed = bridge.split("private void FixedUpdate()", 1)[1].split("private void ClearMovementCommands()", 1)[0]
        for token in (
            "_body.detectCollisions = false;",
            "_body.collisionDetectionMode = CollisionDetectionMode.Discrete;",
            "_body.interpolation = RigidbodyInterpolation.None;",
            "_body.isKinematic = true;",
            "Physics.SyncTransforms();",
            "_body.isKinematic = wasKinematic;",
            "_body.interpolation = prevInterp;",
            "_body.collisionDetectionMode = prevCcd;",
            "_body.detectCollisions = prevDetect;",
            "Portal teleport applied:",
        ):
            self.assertIn(token, fixed)
        self.assertIn("Wire.Now() >= _ignoreFloorUntil", bridge)
        self.assertIn("_ignoreFloorUntil = Wire.Now() + 0.4;", fixed)
        rescue = bridge.split("private void RescueBelowFloor()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (_portalPending || Wire.Now() < _ignoreFloorUntil) return;", rescue)
        spawn = bridge.split("private void SpawnOnPad()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_hasFloor = false;", spawn)
        self.assertIn('_settings.Set("FloorY", "");', spawn)
        self.assertIn("_portalPhase ^= Wire.FlagPortalPhase;", fixed)
        self.assertLess(fixed.index("_body.WakeUp();"), fixed.index("_portalPhase ^="))
        self.assertIn("flags |= _portalPhase;", bridge)
        self.assertIn("var targetPos = _portalExitPosViewer + _world.Offset;", fixed)
        self.assertIn("w.WriteD(bodyPosition - offset);", bridge)
        for field in ("rotation", "velocity", "angularVelocity"):
            self.assertRegex(fixed, rf"_portalDeltaRot \* (_body\.{field}|prev{field[:3].title()}\w*);")
        self.assertIn('text += $" [v{LPlugin.Version}]";', bridge)
        self.assertIn("_portalHoldActive = true;", link)
        self.assertIn("internal bool PortalTeleportPending =>", link)
        self.assertIn("((s.Flags ^ _portalStartFlags) & Wire.FlagPortalPhase) == 0", link)
        self.assertNotIn("s.Pos - _portalHoldTarget", link)
        self.assertIn("WorldStream.Instance?.Recenter(exitPosViewer);", link)
        self.assertIn("if (link && link.PortalTeleportPending) focus = link.PortalTeleportTarget;",
                      (self.scripts / "WorldTiles.cs").read_text())
        self.assertIn("if (link.PortalTeleportPending) p = link.PortalTeleportTarget;", stream)
        self.assertIn("if (link.PortalTeleportPending)", stream)
        recenter = stream.split("internal void Recenter(", 1)[1].split("\n        }", 1)[0]
        self.assertLess(recenter.index("ResetObjectFrame();"), recenter.index("_center = target;"))
        reset = stream.split("internal void ResetObjectFrame()", 1)[1].split("\n        }", 1)[0]
        for token in ("_sendingPayload = null;", "_serializing = false;", "GroundReady = MainGroundReady = BelowTerrain = false;"):
            self.assertIn(token, reset)
        self.assertIn("bool spawned = !ResetFocus && link.Spawned;", stream)
        self.assertRegex(stream, r"if \(!mainOnly && spawned && !link\.PortalTeleportPending && [^\n]+\)\s+link\.SendFloorY\(groundY\);")
        self.assertIn("MAGIC, VERSION = 0x3154504C, 2", fake)
        self.assertIn('def t_portal(res):', (REPO / "tools/wire_tests.py").read_text())

    def test_portal_crossing_settings_to_returned_pose(self):
        import importlib.util
        import math
        spec = importlib.util.spec_from_file_location("fakepeer_drone", REPO / "tools/fakepeer_drone.py")
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        rotate, mul = mod.qmul, mod.qq

        def f32(x):
            return struct.unpack("<f", struct.pack("<f", x))[0]

        def add(a, b):
            return tuple(x + y for x, y in zip(a, b))

        def sub(a, b):
            return tuple(x - y for x, y in zip(a, b))

        def gate(yaw, pitch):
            y, p = math.radians(yaw) / 2, math.radians(pitch) / 2
            return mul((0, math.sin(y), 0, math.cos(y)), (math.sin(p), 0, 0, math.cos(p)))

        def parse(value):
            # Bridge.TryCommandPosition / TryFiniteFloat, then normalize the xyzw delta.
            parts = value.split("|")
            if (len(parts) != 8 or not re.fullmatch(r"[+-]?[0-9]+", parts[0].strip())
                    or not -(2**31) <= int(parts[0]) < 2**31):
                raise ValueError(value)
            numbers = []
            for part in parts[1:]:
                if not re.fullmatch(r"[+-]?(?:[0-9]+\.?[0-9]*|\.[0-9]+)(?:[eE][+-]?[0-9]+)?", part.strip()):
                    raise ValueError(part)
                number = f32(float(part))
                if not math.isfinite(number):
                    raise ValueError(part)
                numbers.append(number)
            q = numbers[3:]
            norm = math.sqrt(sum(x*x for x in q))
            return tuple(numbers[:3]), (0, 0, 0, 1) if norm < 1e-6 else tuple(f32(x/norm) for x in q)

        for bad in ("1|0|0", "2147483648|0|0|0|0|0|0|1", "1|NaN|0|0|0|0|0|1", "1|0|0|0|0|0|0|Infinity"):
            with self.assertRaises(ValueError):
                parse(bad)
        self.assertEqual(parse("1|2|3|4|0|1e-8|0|0")[1], (0, 0, 0, 1))
        packet = mod.portal_settings(2**31, (0, 0, 0), (0, 0, 0, 1))
        self.assertEqual(struct.unpack_from("<IHBI", packet.b), (0x3154504C, 2, mod.SETTINGS, 2**31))
        _, _, r = mod.open_packet(packet.b)
        self.assertEqual((r.take("i"), r.s(), r.s()), (1, "PortalTeleport", "-2147483648|0|0|0|0|0|0|1"))

        anchor, world = (13, -7, 21), (-325.25, 1500.5, 91.75)
        entry = add((4, 20, -8), anchor)
        # Entry yaw/pitch, exit yaw/pitch, distance, exit size, crossing xy, expected exit xy.
        cases = [
            ((0, 0), (0, 0), 8, (12, 8), (2, -1), (2, -1)),
            ((0, 0), (90, 0), 18, (6, 4), (4, -2), (2, -1)),
            ((90, 0), (180, 0), 175, (12, 8), (2, -1), (2, -1)),
            ((0, 0), (180, 0), 250, (24, 16), (2, -1), (4, -2)),
            ((30, 25), (120, -40), 160, (6, 4), (6, -4), (2.52, -1.68)),
        ]
        for angles, out_angles, distance, size, xy, expected in cases:
            for sign in (-1, 1):
                with self.subTest(entry=angles, exit=out_angles, direction=sign):
                    a, b = gate(*angles), gate(*out_angles)
                    inv = (-a[0], -a[1], -a[2], a[3])
                    exit_pos = add((4 + distance, 17, -8), anchor)
                    # Oblique segment, crossing one third of the way through, not at the last pose.
                    start = add(entry, rotate(a, (xy[0] - .5, xy[1] + .25, -sign)))
                    end = add(entry, rotate(a, (xy[0] + 1, xy[1] - .5, 2*sign)))
                    z0, z1 = (rotate(inv, sub(p, entry))[2] for p in (start, end))
                    self.assertLess(z0*z1, 0)
                    fraction = z0 / (z0 - z1)
                    crossing = add(start, tuple(fraction*x for x in sub(end, start)))
                    x, y, _ = rotate(inv, sub(crossing, entry))
                    self.assertTrue(abs(x) <= 6.6 and abs(y) <= 4.6)
                    local = (size[0]*max(-.42, min(.42, x/12)), size[1]*max(-.42, min(.42, y/8)),
                             1.5 if z0 < 0 else -1.5)
                    target = add(exit_pos, rotate(b, local))
                    packet = mod.portal_settings(7, target, mul(b, inv))
                    typ, _, r = mod.open_packet(bytes(packet.b))
                    self.assertEqual((typ, r.take("i"), r.s()), (mod.SETTINGS, 1, "PortalTeleport"))
                    value = r.s()
                    self.assertTrue(value.startswith("7|"))
                    pos, delta = parse(value)
                    self.assertEqual(r.left(), 0)
                    body = tuple(map(f32, add(pos, world)))
                    attitude, vel, spin = gate(17, -9), (2, -1, sign*12), (.4, -.7, .2)
                    q = mul(delta, mul(a, attitude))
                    v, omega = (rotate(delta, rotate(a, u)) for u in (vel, spin))
                    pose = mod.W(mod.POSE, 8).u32(99).u8(1 | 4 | 8 | 32)
                    pose.f64(*map(f32, sub(body, world))).f32(*q).f32(*v).f32(*omega)
                    pose.f32(0, .03, .08, 0, 0, 0, 1, 70, .02).i32(-1).u8(0).u16(0)
                    typ, _, r = mod.open_packet(bytes(pose.b))
                    self.assertEqual((typ, r.take("I"), r.take("B")), (mod.POSE, 99, 45))
                    returned = r.take("3d"), r.take("4f"), r.take("3f"), r.take("3f")
                    want = (add(exit_pos, rotate(b, (*expected, 1.5*sign))), mul(b, attitude),
                            rotate(b, vel), rotate(b, spin))
                    for actual, reference in zip(returned, want):
                        self.assertLess(math.dist(actual, reference), 1e-4)
                    if out_angles == (90, 0):
                        self.assertLess(math.dist(returned[0], add(exit_pos, (1.5*sign, -1, -2))), 1e-4)
                        self.assertLess(math.dist(returned[2], (12*sign, -1, -2)), 1e-4)

    def test_map_boundary_geometry_and_visibility(self):
        boundary = (self.scripts / "MapBoundary.cs").read_text()
        self.assertIn("host.AddComponent<MapBoundary>();", (self.scripts / "ViewerBoot.cs").read_text())
        for name, value in dict(HalfExtent=1500, WarnDistance=120, ShowDistance=300, TeleportMargin=15,
                                WallThickness=10, WallHeight=400, WallSpan=240, WallQuantize=60).items():
            self.assertIn(f"const float {name} = {value}f;", boundary)
        self.assertIn("IsActive => WorldTiles.Instance != null && !WorldTiles.Instance.IsMoon;", boundary)
        self.assertIn("IsInside(Vector3 pos, float margin = 0f)", boundary)
        self.assertIn("DistanceToEdge(Vector3 pos)", boundary)
        self.assertIn("HalfExtent - Mathf.Max(Mathf.Abs(pos.x), Mathf.Abs(pos.z))", boundary)
        clamp = boundary.split("ClampInside(Vector3 pos, float margin = 0f)", 1)[1].split("\n        }", 1)[0]
        for axis in "xz":
            self.assertIn(f"Mathf.Abs(pos.{axis}) <= HalfExtent - margin", boundary)
            self.assertIn(f"Mathf.Clamp(pos.{axis}, -limit, limit)", clamp)
        self.assertNotIn("pos.y =", clamp)
        self.assertIn("Vector3.right, Vector3.left, Vector3.forward, Vector3.back", boundary)
        self.assertIn('Shader.Find("Liftoff/VertexColorTransparent")', boundary)
        self.assertIn("MeshTopology.Lines", boundary)
        self.assertNotIn("Collider", boundary)
        update = boundary.split("void LateUpdate()", 1)[1].split("\n        }", 1)[0]
        for token in ("IsActive && !HomeMenu.Open ? Camera.main : null", "distance < ShowDistance",
                      "tangent = Vector3.Cross(Vector3.up, normal)",
                      "across = Mathf.Abs(HalfExtent - Vector3.Dot(pos, normal))",
                      "outsideAlong = Mathf.Max(0f, Mathf.Abs(Vector3.Dot(pos, tangent)) - HalfExtent)",
                      "distance = Mathf.Sqrt(across * across + outsideAlong * outsideAlong)",
                      "wall.Fill.enabled = wall.Grid.enabled = visible", "1f - distance / ShowDistance", '"_BaseColor"'):
            self.assertIn(token, update)
        cleanup = boundary.split("void OnDestroy()", 1)[1]
        for resource in ("wall.Fill.gameObject", "wall.Material", "_fillMesh", "_gridMesh"):
            self.assertIn(f"Destroy({resource})", cleanup)

    def test_map_boundary_matches_square_origin_bounds(self):
        excluder = (self.scripts / "DistanceTileExcluder.cs").read_text()
        self.assertIn("new Vector3(MapBoundary.HalfExtent * 2f, 40000f, MapBoundary.HalfExtent * 2f)", excluder)
        self.assertIn("_keepOrigin = IsFullRange && Mathf.Abs(focusX) <= MapBoundary.HalfExtent && "
                      "Mathf.Abs(focusZ) <= MapBoundary.HalfExtent;", " ".join(excluder.split()))

    def test_map_boundary_boxes_use_actual_pose_and_share_object_parts(self):
        stream = (self.scripts / "WorldStream.cs").read_text()
        self.assertIn("BoundaryWallIdBase = int.MinValue + 1;", stream)
        self.assertIn("StreamedObjectCount => _listedPrimitives.Count", stream)
        reset = stream.split("void ResetObjectFrame()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_boundaryList.Clear();", reset)
        prepare = stream.split("void PrepareObjects(", 1)[1].split("\n        }", 1)[0]
        walls = prepare.split("if (!Withhold && MapBoundary.IsActive)", 1)[1].split("\n            }", 1)[0]
        self.assertNotIn("_center", walls)
        self.assertNotIn("SamplePose(", walls)
        for token in ("link.Spawned && link.Latest != null ? link.Latest.Pos : link.PadV",
                      "MapBoundary.HalfExtent - Vector3.Dot(pos, normal)", "distance < 0f || distance > ObjectRadius",
                      "MapBoundary.HalfExtent + MapBoundary.WallThickness * 0.5f", "Snap(pos.y)",
                      "Snap(Vector3.Dot(pos, tangent))", "_boundaryList.Add((BoundaryWallIdBase +"):
            self.assertIn(token, walls)
        self.assertIn("Mathf.Round(value / MapBoundary.WallQuantize) * MapBoundary.WallQuantize", stream)
        batch = stream.split("void ProcessObjectBatch()", 1)[1].split("\n        }", 1)[0]
        guard = "if (item.Id >= BoundaryWallIdBase && item.Id < BoundaryWallIdBase + MapBoundary.Normals.Length) continue;"
        self.assertLess(batch.index(guard), batch.index("_objectList.Add(item);"))
        self.assertIn("totalCount = _objectList.Count + _boundaryList.Count", stream)
        self.assertIn("Ceiling(totalCount / (double)perPart)", stream)
        send = stream.split("void SendObjectPart(", 1)[1].split("\n        }", 1)[0]
        for token in ("Wire.ObjectPartCapacity", "Mathf.Min(_objectList.Count + _boundaryList.Count, from + perPart)",
                      "_boundaryList[k - _objectList.Count]", "Wire.ShapeBox", "Wire.CatOther", "w.Write((byte)0)",
                      "w.WriteD(wall.Position); w.Write(Quaternion.identity); w.Write(Vector3.one);",
                      "w.Write(Vector3.zero); w.Write(wall.Size); w.Write(0u);", "foreach (var item in _objectList)",
                      "item.MeshKey != 0"):
            self.assertIn(token, send)

    def test_map_boundary_status_and_fresh_or_cached_teleport_targets(self):
        camera = (self.scripts / "FlightCamera.cs").read_text()
        gui = camera.split("void OnGUI()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(gui.index("ws.BelowTerrain"), gui.index("HoldLine(link, ws)"))
        self.assertLess(gui.index("HoldLine(link, ws)"), gui.index("if (topStatus.Length == 0 && MapBoundary.IsActive)"))
        self.assertLess(gui.index("MapBoundary.WarnDistance"), gui.index("_actionNoticeUntil"))
        for token in ("link.SamplePose(", "link.LinkRequested ? link.PadV", "_cam.transform.position",
                      "!MapBoundary.IsInside(pos)", "MapBoundary.DistanceToEdge(pos) <= MapBoundary.WarnDistance",
                      "Outside map boundary — fly back inside or press R to reset",
                      "Map boundary — stay inside for best performance"):
            self.assertIn(token, gui)
        pointer = camera.split("void UpdateFlightPointer(", 1)[1].split("DrawTeleportPointer(now);", 1)[0]
        fresh, cached = pointer.split("_teleportHitPoint = hit.Point;", 1)
        for block, point in ((fresh, "hit.Point"), (cached, "_teleportHitPoint")):
            guard = f"MapBoundary.IsActive && !MapBoundary.IsInside({point}, MapBoundary.TeleportMargin)"
            clear = r"_hasTeleportTarget = false;\s*" if point == "hit.Point" else ""
            self.assertRegex(block.split(guard, 1)[1], r"^\)*\s*\{\s*" + clear + r"HideTeleportPointer\(\);\s*return;")

    def test_wave2_flight_pointer_updates_the_liftoff_launch_spot(self):
        camera = (self.scripts / "FlightCamera.cs").read_text()
        place = (self.scripts / "PlaceController.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        self.assertRegex(camera, r"if \(now >= _cursorHideAt\)\s+\{\s+Cursor\.visible = false;")
        self.assertIn("RaceHud.PointerInRaceHud(mousePos)", camera)
        self.assertIn('AddTeleportMesh("Arrow",', camera)
        self.assertIn('AddTeleportMesh("Ground ring",', camera)
        self.assertNotIn('new guicontent("teleport")', camera.lower())
        self.assertIn("SetCustomStartSpot(targetPad, yaw);", camera)
        late = camera.split("private void LateUpdate()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(late.rindex("_cam.transform.SetPositionAndRotation"), late.index("UpdateFlightPointer(IsInFlightMode(race));"))
        self.assertEqual(camera.count("UpdateFlightPointer("), 2)  # Declaration and one LateUpdate call.
        self.assertLess(late.index("if (HomeMenu.Paused || HomeMenu.Open) ResetFlightCursor();"), late.index("return;"))
        self.assertRegex(late, r"race\.IsBuilderActive\) \|\| !link \|\| !_cam\)\s+\{\s+ResetFlightCursor\(\);\s+return;")
        self.assertIn("_lastHitAt = now;", camera)
        self.assertIn("_hasTeleportTarget && now - _lastHitAt <= 0.25f", camera)
        custom = place.split("void SetCustomStartSpot(", 1)[1].split("\n        }", 1)[0]
        for routine in ("_wait", "_linkRoutine"):
            self.assertLess(custom.index(f"StopCoroutine({routine});"), custom.index("link.SetPadAndReset(spot, yaw);"))
        reset = link.split("public void SetPadAndReset(", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(reset, r"if \(LinkRequested\)\s+\{\s+(?://[^\n]*\s+)?FlightCamera\.RequestAutoGoggles\(\);\s+DoLink\(pad, yaw\);")
        self.assertTrue(reset.rstrip().endswith("WorldStream.Instance?.NotifyReset(pad);"))
        self.assertNotIn('SendSettings(("SetPad",', reset)
        self.assertIn("ApplySetPad();", bridge)
        self.assertIn('_settings.Str("SetPad", "")', bridge)
        self.assertRegex(bridge, r"_padV = padV;\s+_padYaw = yaw;\s+SpawnOnPad\(\);")

    def test_launch_spot_relink_only_renders_spawned_poses(self):
        camera = (self.scripts / "FlightCamera.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        receive = link.split("private void ReadPose(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_linkRequestedAt = Wire.Now();", link)
        self.assertLess(receive.index("time < _linkRequestedAt"), receive.index("Latest = s;"))
        request = link.split("internal void DoLink(", 1)[1].split("\n        }", 1)[0]
        unlink = link.split("internal void DoUnlink(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_awaitingRelinkSpawn = LinkRequested;", request.split("LinkRequested = true;")[0])
        self.assertLess(request.index("_requirePadMatch = LinkRequested && !Spawned;"), request.index("Latest = null;"))
        self.assertIn("_awaitingRelinkSpawn = _requirePadMatch = false;", unlink)
        gate = receive.index("if (_awaitingRelinkSpawn && (s.Flags & Wire.FlagLinked) != 0)")
        self.assertLess(receive.index("time < _linkRequestedAt"), gate)
        self.assertLess(gate, receive.index("_snaps[index] = s;"))
        self.assertIn("bool nearPad = (s.Pos - PadV).sqrMagnitude <= 2f * 2f;", receive)
        self.assertIn("if (spawned && !nearPad) return;", receive)
        self.assertIn("if (spawned || !_requirePadMatch) _awaitingRelinkSpawn = false;", receive)
        self.assertIn("(s.Flags ^ Latest.Flags) & (Wire.FlagPortalPhase | Wire.FlagSpawned)", receive)
        self.assertIn("link && link.Spawned && link.SampleRenderPose(out pose)", camera)
        self.assertIn("if (GogglesOn && sampled && ViewerSettings.ShowOsd", camera)
        self.assertRegex(camera, r"if \(!link.Spawned\)\s+\{\s+if \(_lostSince < 0f\)[^\n]+\s+"
                                 r"if \(Time.unscaledTime - _lostSince > 1f\)\s+\{[^}]*GogglesOff\(\);")

        update = camera.split("private void Update()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (HomeMenu.Paused) { _lostSince = -1f; return; }", update)
        self.assertLess(update.index("if (HomeMenu.Open || !UseFpvCamera) return;"), update.index("if (!link.Spawned)"))
        timeout = update.split("Time.unscaledTime - _lostSince > 1f", 1)[1].split("return;", 1)[0]
        self.assertIn("_pausedWithGoggles = false;", timeout)
        self.assertNotIn("AutoGogglesPending = false;", timeout)
        self.assertLess(update.index("if (!GogglesOn) return;"), update.index("link.SendGoggles(true)"))
        self.assertIn("if (link.Spawned) AutoGogglesPending = false;", update)

        # A linked, unspawned Pose acknowledges a single relink. During overlapping
        # requests it could belong to the earlier launch spot.
        def accepted(requested, previously_spawned, poses):
            waiting = requested
            strict = requested and not previously_spawned
            for linked, distance in poses:
                if waiting and linked:
                    if distance is not None and not distance <= 2:
                        continue
                    if distance is not None or not strict:
                        waiting = False
                if linked and distance is not None:
                    yield distance

        far, ready, waiting = (True, 80), (True, 1.5), (True, None)
        self.assertEqual([80], list(accepted(False, False, [far])))
        self.assertEqual([1.5, 80], list(accepted(True, True, [far, (False, None), far, ready, far])))
        self.assertEqual([80], list(accepted(True, True, [waiting, far])))
        self.assertEqual([.55], list(accepted(True, False, [far, waiting, far, (True, .55)])))

        def frames(events):
            goggles, retained, pending, lost = True, False, True, None
            for now, paused, spawned in events:
                if paused:
                    retained, goggles, lost = goggles or retained, False, None
                elif spawned and pending:
                    goggles, retained, pending, lost = True, False, False, None
                elif not spawned and (goggles or retained):
                    if lost is None:
                        lost = now
                    if now - lost > 1:
                        goggles = retained = False
                yield goggles or retained, pending

        events = [(0, False, False), (.8, True, False), (9, False, False),
                  (9.9, False, False), (10.1, False, False), (11, False, True)]
        self.assertEqual([(True, True)] * 4 + [(False, True), (True, False)], list(frames(events)))
        self.assertEqual([(True, False)], list(frames([(0, False, True)])))

    def test_wave2_clicking_a_home_globe_pin_opens_its_place(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("DrawGlobePins(l, w, h)", home)
        pins = home.split("private bool DrawGlobePins(", 1)[1].split("private static bool GlobePinObstructed", 1)[0]
        self.assertIn("LatLonToGlobeLocal(places.RecentLat(i), places.RecentLon(i))", pins)
        self.assertLess(pins.index("GUI.Button(_globePinHits[i]"), pins.index("OpenPreview(i);"))

    def test_wave1_liftoff_collision_and_turtle_mode(self):
        liftoff = REPO / "src/LiftoffPassthru/LiftoffSide"
        world = (liftoff / "World.cs").read_text()
        for token in ("now + PendingRetireGrace", "now + ReplacementGrace",
                      "now >= o.RetireBy", "now >= o.ReplaceBy",
                      "Dictionary<(uint key, bool convex)", "(o.MeshKey, mc.convex)",
                      "Physics.BakeMesh(id, convex)", "StaleObjectAge = 2.5f",
                      "now - o.LastSeen >= StaleObjectAge"):
            self.assertIn(token, world)
        bridge = (liftoff / "Bridge.cs").read_text()
        for token in ('_settings.Float("FloorY"', "if (_flightStarted && !_paused && !_held && _body && _hasFloor) RescueBelowFloor();",
                      "float floor = _floorViewerY + _world.Offset.y;",
                      "if (position.y >= floor - 0.6f) return;", "_body.position = position;",
                      '_settings.Str("TurtleFlip"', "DroneAccess.TurtleFlip(_body);"):
            self.assertIn(token, bridge)
        self.assertIn("Version = 2;", (liftoff.parent / "Shared/Wire.cs").read_text())

    custom_shaders = ("CesiumMatteTerrain", "FpvSky", "PortalWindow", "AtmosphereRim",
                      "FlightPostProcess", "VertexColorTransparent", "SimpleLit")

    def test_urp_packages_and_quality_settings(self):
        project = self.assets.parent
        manifest = json.loads((project / "Packages/manifest.json").read_text())
        self.assertEqual(manifest["dependencies"]["com.unity.render-pipelines.universal"], "14.0.12")
        self.assertEqual(manifest["dependencies"]["com.cesium.unity"], "1.26.0")
        self.assertIn({"name": "Cesium", "url": "https://unity.pkg.cesium.com", "scopes": ["com.cesium.unity"]},
                      manifest["scopedRegistries"])
        settings = project / "ProjectSettings"
        quality = (settings / "QualitySettings.asset").read_text()
        tiers = re.split(r"^  - serializedVersion:", quality, flags=re.M)[1:]
        self.assertEqual(len(tiers), 6)
        for tier in tiers:
            self.assertRegex(tier, r"(?m)^    antiAliasing: 0$")
            self.assertRegex(tier, r"(?m)^    customRenderPipeline: \{fileID: 0\}$")
        self.assertRegex((settings / "ProjectSettings.asset").read_text(), r"(?m)^  m_ActiveColorSpace: 0$")

    def test_urp_build_assets_and_required_shaders(self):
        build = (self.assets / "Editor/BuildViewer.cs").read_text()
        array = re.search(r"\bRequiredShaders\s*=\s*\{([^}]*)\}\s*;", build)
        self.assertIsNotNone(array)
        required = re.findall(r'"([^"]+)"', array.group(1))
        self.assertNotIn("Universal Render Pipeline/Lit", required)
        self.assertCountEqual(required,
                              [f"Liftoff/{name}" for name in self.custom_shaders] +
                              ["Universal Render Pipeline/Unlit", "Sprites/Default"])
        for token in ("CreateInstance<UniversalRendererData>()", "ConfigureRenderer(rendererData);",
                      "CreateInstance<FlightPostProcessFeature>()", "AssetDatabase.AddObjectToAsset(feature, rendererData)",
                      "feature.SetActive(true)", "UniversalRenderPipelineAsset.Create(rendererData)",
                      "renderers.GetArrayElementAtIndex(0).objectReferenceValue = rendererData;",
                      "GraphicsSettings.defaultRenderPipeline = urpAsset;", 'RequiredProperty(so, "m_AlwaysIncludedShaders")',
                      "objectReferenceValue = shader;"):
            self.assertIn(token, build)
        validate, prepare = build.split("private static bool ValidateBuildReady(", 1)[1].split("private static bool PrepareBuild()", 1)
        for token in ("valid = false;", "if (!urpAsset || GraphicsSettings.defaultRenderPipeline != urpAsset) Fail(",
                      "objectReferenceValue != rendererData", "if (!rendererData) Fail(",
                      "entry is FlightPostProcessFeature", "if (!feature.isActive) Fail(", "if (count != 1) Fail(",
                      "return valid;"):
            self.assertIn(token, validate)
        self.assertRegex(validate, r"foreach \(var name in RequiredShaders\)\s+if \(!Shader.Find\(name\)\) Fail\(")
        self.assertIn("EnsureUrpPipelineAssets(out var urpAsset, out var rendererData);", prepare)
        self.assertIn('RemoveShaderIncluded("Universal Render Pipeline/Lit");', prepare)
        self.assertIn("foreach (var name in RequiredShaders) EnsureShaderIncluded(name);", prepare)
        self.assertIn("return ValidateBuildReady(urpAsset, rendererData);", prepare)
        for method in ("Build", "BuildMac"):
            body = prepare.split(f"private static bool {method}()", 1)[1].split("\n        }", 1)[0]
            self.assertLess(body.index("if (!PrepareBuild()) return false;"), body.index("BuildPipeline.BuildPlayer("))

    def test_environment_shader_uniforms(self):
        shaders = [(self.assets / "Shaders" / f"{name}.shader").read_text() for name in ("CesiumMatteTerrain", "FpvSky")]
        environment = (self.scripts / "EnvironmentController.cs").read_text()
        uniforms = re.findall(r'Shader\.PropertyToID\("([^"]+)"\)', environment)
        self.assertTrue(uniforms)
        shader_tokens = set(re.findall(r"\w+", "\n".join(shaders)))
        self.assertEqual(set(), set(uniforms) - shader_tokens)
        self.assertIn("RenderSettings.reflectionIntensity = 0f;", (self.scripts / "ViewerBoot.cs").read_text())

    def test_urp_shaders_and_metal_identifiers(self):
        reserved = r"point|sample|line|triangle|input|output|matrix|pixel|vertex|fragment"
        for name in self.custom_shaders:
            with self.subTest(shader=name):
                shader = (self.assets / "Shaders" / f"{name}.shader").read_text()
                self.assertIn(f'Shader "Liftoff/{name}"', shader)
                self.assertRegex(shader, r'"RenderPipeline"\s*=\s*"UniversalPipeline"')
                self.assertNotRegex(shader, r"\b(?:CGPROGRAM|UnityCG\.cginc|UnityObjectToClipPos|tex2D\s*\()")
                if name == "CesiumMatteTerrain":
                    for mode in ("UniversalForward", "DepthOnly"):
                        self.assertRegex(shader, rf'"LightMode"\s*=\s*"{mode}"')
                    self.assertIn("_EnvTerrainEnhance", shader)
                if name in ("SimpleLit", "FlightPostProcess"):
                    self.assertNotRegex(shader, r"(?m)^\s*#\s*pragma\s+(?:shader_feature|multi_compile)")
                    if name == "FlightPostProcess":
                        self.assertEqual(["Composite", "AOGenerate", "AOBlurHorizontal", "AOBlurVertical",
                                          "BloomPrefilter", "BloomDown", "BloomUp"], re.findall(r'\bName\s+"(\w+)"', shader))
                if name == "SimpleLit":
                    self.assertRegex(shader, r'"LightMode"\s*=\s*"UniversalForward"')
                    self.assertIn("Blend [_SrcBlend] [_DstBlend]", shader)
                # Include shared declarations and struct fields, excluding strings, comments and stage pragmas.
                code = re.sub(r'"(?:\\.|[^"\\])*"|/\*.*?\*/|//[^\n]*', " ", shader, flags=re.S)
                code = re.sub(r"^\s*#.*$", "", code.replace("\\\n", " "), flags=re.M)
                self.assertRegex(code, r"(?s)\bHLSLPROGRAM\b.*?\bENDHLSL\b")
                for program in re.findall(r"\bHLSL(?:PROGRAM|INCLUDE)\b(.*?)\bENDHLSL\b", code, re.S):
                    self.assertNotRegex(program, rf"(?:\b\w+(?:\s*<[^>]+>)?\s+|,\s*)(?:{reserved})\s*(?=[,;:=)\[])")

    def test_urp_base_cameras_and_portal_materials(self):
        camera = (self.scripts / "FlightCamera.cs").read_text()
        base = camera.split("static void ConfigureBaseCamera(Camera camera)", 1)[1].split("\n        }", 1)[0]
        for token in ("camera.allowMSAA = false;", "data.renderType = CameraRenderType.Base;",
                      "data.renderPostProcessing = false;", "data.antialiasing = AntialiasingMode.None;",
                      "data.renderShadows = false;"):
            self.assertIn(token, base)
        self.assertIn('Shader.Find("Universal Render Pipeline/Unlit")', camera)
        self.assertIn("FlightCamera.ConfigureBaseCamera(camera);", (self.scripts / "PlaceThumbnailStore.cs").read_text())
        race = (self.scripts / "RaceController.cs").read_text()
        self.assertIn("OnDisable() => ReleasePortalViews();", race)
        self.assertLess(race.index("portal.CopyFrom(viewer);"), race.index("FlightCamera.ConfigureBaseCamera(portal);"))
        for shader in ("Liftoff/PortalWindow", "Liftoff/VertexColorTransparent", "Universal Render Pipeline/Unlit"):
            self.assertIn(f'Shader.Find("{shader}")', race)
        self.assertNotRegex(race, r'"(?:Standard|Unlit/Color)"')

    def test_urp_world_and_home_lighting(self):
        boot = (self.scripts / "ViewerBoot.cs").read_text()
        for token in ('GameObject.Find("Sun")?.GetComponent<Light>()', 'new GameObject("Sun").AddComponent<Light>()',
                      "sun.cullingMask &= ~(1 << HomeMenu.GlobeLayer);", "environment.SetWorldSun(sun);"):
            self.assertIn(token, boot)
        env = (self.scripts / "EnvironmentController.cs").read_text()
        for token in ("SetWorldSun(Light sun) => _sun = sun;", "_sun.shadows = LightShadows.None;",
                      "void SuppressWorldSun(bool suppress)", "if (suppress) _sunWasEnabled = _sun.enabled;",
                      "_sun.enabled = !suppress && _sunWasEnabled;"):
            self.assertIn(token, env)
        self.assertIn("SuppressWorldSun(false);", env.split("void Shutdown()", 1)[1].split("\n        }", 1)[0])
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("const int GlobeLayer = 30;", home)
        self.assertIn('new GameObject("HomeSun")', home)
        for method, enabled in (("BeginGlobe", "true"), ("EndGlobe", "false")):
            body = home.split(f"void {method}()", 1)[1].split("\n        }", 1)[0]
            self.assertIn(f"SuppressWorldSun({enabled});", body)
            self.assertIn(f"_homeSun.enabled = {enabled};", body)
        self.assertIn("FlightCamera.ConfigureBaseCamera(_globeCamera);", home)
        self.assertNotIn("Universal Render Pipeline/Lit", home)
        for shader in ("Liftoff/SimpleLit", "Universal Render Pipeline/Unlit", "Liftoff/AtmosphereRim"):
            self.assertIn(f'Shader.Find("{shader}")', home)

    def test_spawn_camera_trail_cloud_and_thumbnail_contracts(self):
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        spawn = bridge.split("private void SpawnOnPad()", 1)[1].split("private void Unlink(", 1)[0]
        for token in ("_level.PlaceSpawns(targetPos, targetRot)", "_body.transform.SetPositionAndRotation(spawnPos, targetRot)",
                      "_body.position = spawnPos;", "_body.rotation = targetRot;", "Physics.SyncTransforms();"):
            self.assertIn(token, spawn)
        self.assertLess(spawn.index("_body.transform.SetPositionAndRotation"), spawn.index("Physics.SyncTransforms();"))

        place = (self.scripts / "PlaceController.cs").read_text()
        launch = place.split("internal static bool FindLaunchSpot", 1)[1].split("private static bool Valid", 1)[0]
        self.assertIn("const float pinRadius = 15f;", launch)
        self.assertIn("(pinRadius, 0.8f, 15f)", launch)
        self.assertIn("pts.Count < 5 || !(pinNormal.y >= minNy)", launch)
        self.assertIn("if (pinOnly && (p.x != 0f || p.z != 0f)) continue;", launch)
        self.assertIn("p.y > street + 3f || n.y < minNy", launch)
        self.assertIn("RaycastTiles(p + Vector3.up * 0.4f, Vector3.up, sky", launch)
        self.assertIn("Mathf.Max(best.y, exactY) + 0.05f", launch)
        self.assertIn("Physics.SyncTransforms();", spawn)

        link = (self.scripts / "Link.cs").read_text()
        camera = (self.scripts / "FlightCamera.cs").read_text()
        proxy = (self.scripts / "DroneProxy.cs").read_text()
        for token in ("ExternalCamera", "if (a.ExternalCamera && b.ExternalCamera)", "sampled.CamPos = Vector3.LerpUnclamped", "sampled.CamRot = Normalize(Quaternion.Slerp"):
            self.assertIn(token, link)
        self.assertIn("_cam.allowHDR = false;", camera)
        self.assertIn("ConfigureBaseCamera(_cam);", camera)
        self.assertIn("IsExternalLiftoffCamera = pose.ExternalCamera", camera)
        self.assertIn("_lastFpvCamPos = pose.ExternalCamera ? pose.CamPos : pose.Pos + pose.Rot * pose.CamPos", camera)
        self.assertIn("IsExternalLiftoffCamera", proxy)

        trail = (self.scripts / "DroneTrail.cs").read_text()
        self.assertIn("public int PlayerIndex { get; private set; }", trail)
        self.assertIn("PlayerPalette[(playerIndex % PlayerPalette.Length + PlayerPalette.Length) % PlayerPalette.Length]", trail)
        self.assertIn("new Color(1f, 1f, 1f, 1f)", trail)
        self.assertGreaterEqual(trail.count("new Color("), 7)
        self.assertIn('Shader.Find("Liftoff/VertexColorTransparent")', trail)
        self.assertIn('_material.SetColor("_BaseColor", Color.white)', trail)
        self.assertIn("public int PlayerIndex { get; private set; }", trail)
        self.assertIn("ClearTrail();", link)
        self.assertIn("SetVisible(false)", link)
        self.assertIn("Trail.SetPaused(HomeMenu.Paused && activeFlight);", proxy)
        self.assertIn("_trail.emitting = false;", trail)

        store = (self.scripts / "PlaceThumbnailStore.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        for token in ('private const int Width = 640, Height = 360;', '"place-thumbnails"',
                      'ToString("F4", CultureInfo.InvariantCulture)', 'formatted == "-0.0000" ? "0.0000"',
                      "File.ReadAllBytes(path)", "MissingOnDisk.Add(key)", "UiTourRunner.SuppressDiskWrites"):
            self.assertIn(token, store)
        load_thumbnail = store.split("internal static Texture2D GetThumbnail", 1)[1].split("internal static bool HasThumbnail", 1)[0]
        self.assertLess(load_thumbnail.index("Cache.TryGetValue(key"), load_thumbnail.index("File.Exists(path)"))
        delete_thumbnail = store.split("internal static void DeleteThumbnail", 1)[1].split("internal static void Shutdown", 1)[0]
        for token in ("Cache.Remove(key)", "MissingOnDisk.Add(key)", "File.Delete(path)", "key + \".jpg.*.tmp\""):
            self.assertIn(token, delete_thumbnail)
        self.assertNotIn("ResearchTileCache", store)
        for token in ('new Vector3(0f, 40f, -70f)', 'new Vector3(0f, 10f, 0f)', 'Quaternion.LookRotation'):
            self.assertIn(token, store)
        self.assertIn("PlaceThumbnailStore.DeleteThumbnail(lat, lon);", place)
        self.assertIn("_cardThumbnails[i] = PlaceThumbnailStore.GetThumbnail", home)
        self.assertIn('RecordControl("home.quit", l.Quit)', home)
        self.assertIn('RecordControl("home.thumbnail", card)', home)
        self.assertIn("RequestQuit()", home)

        # Mirror the four-decimal coordinate key so signed zero and negative values stay stable.
        key = lambda value: f"{value:.4f}".replace("-0.0000", "0.0000")
        self.assertEqual("0.0000", key(-0.00001))
        self.assertEqual("-73.9857", key(-73.985656))
        self.assertEqual("place_0.0000_-73.9857", "place_" + key(-0.00001) + "_" + key(-73.985656))

    def test_launch_spot_exact_pin_accepts_slope_and_rejects_rooftops(self):
        place = (self.scripts / "PlaceController.cs").read_text()
        launch = place.split("internal static bool FindLaunchSpot", 1)[1].split("private static bool Valid", 1)[0]
        for token in ("pinNormal.y >= minNy", "gradeX = pinNormal.x / pinNormal.y", "gradeZ = pinNormal.z / pinNormal.y",
                      "q.p.y + q.p.x * gradeX + q.p.z * gradeZ"):
            self.assertIn(token, launch)

        samples = [(x, z) for x in range(-15, 16, 5) for z in range(-15, 16, 5) if x * x + z * z <= 15 * 15]
        self.assertGreaterEqual(len(samples), 5)

        def pin_passes(plane_x_slope, plane_z_slope, pin_offset, correct_grade):
            heights = [100 + plane_x_slope * x + plane_z_slope * z + (pin_offset if (x, z) == (0, 0) else 0)
                       for x, z in samples]
            levels = [y - plane_x_slope * x - plane_z_slope * z if correct_grade else y
                      for (x, z), y in zip(samples, heights)]
            street = sorted(levels)[int(len(levels) * .1)]
            center = heights[samples.index((0, 0))]
            return center - street <= 3

        self.assertFalse(pin_passes(.55, 0, 0, False), "raw percentile height would reject this valid sloped pin")
        self.assertTrue(pin_passes(.55, 0, 0, True))
        self.assertFalse(pin_passes(0, 0, 5, True), "elevated flat rooftop must fail the street-height limit")
        self.assertFalse(pin_passes(.55, 0, 5, True), "elevated sloped rooftop must fail after grade correction")

    def test_home_quit_and_thumbnail_layout_bounds(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("internal struct Layout { public Rect Bar, Quit, Banner, Places, Side, Thumbnail, Settings", home)
        self.assertIn("if (thumbnailH >= 148f) l.Thumbnail", home)
        self.assertIn("float idealHeight = ThumbnailInset + (l.Side.width - 2f * ThumbnailInset) / ThumbnailAspect + ThumbnailCaption;", home)
        self.assertIn("if (UiTourRunner.Active)", home)
        self.assertIn("QuitRequestedForTour", home)

        def arrange(w, h, banner, stacked_side_h):
            m, y = (16 if w < 640 else 24), 12
            q = (w - m - 84, y + 9, 84, 34)
            y += 60
            if banner: y += 52
            footer_y = max(y, h - 30)
            bottom = max(y, footer_y - 8)
            body = bottom - y
            side_w = max(272, min(340, w * .26)) if w >= 640 else w - 2 * m
            if w >= 640:
                places_w = min(max(340, min(600, w * .42)), w - 2 * m - 16 - side_w)
                side = (w - m - side_w, y, side_w, body)
                places = (m, y, places_w, body)
            else:
                side_limit = min(body * .6, max(0, body - 16 - 36 - 96))
                side_h = min(stacked_side_h, side_limit)
                side = (m, bottom - side_h, w - 2 * m, side_h)
                places = (m, y, w - 2 * m, max(0, side[1] - 16 - y))
            settings_h = min(side[3], stacked_side_h)
            settings = (side[0], side[1] + side[3] - settings_h, side[2], settings_h) if settings_h >= 48 else (0, 0, 0, 0)
            thumbnail_ymax = settings[1] - 12 if settings[3] else side[1] + side[3]
            thumb_h = min(thumbnail_ymax - side[1], 12 + (side[2] - 24) / (16 / 9) + 60)
            thumbnail = (side[0], side[1], side[2], thumb_h) if w >= 640 and stacked_side_h > 0 and thumb_h >= 148 else (0, 0, 0, 0)
            return q, places, side, settings, thumbnail

        def overlaps(a, b):
            return a[2] > 0 and b[2] > 0 and a[0] < b[0] + b[2] and b[0] < a[0] + a[2] and a[1] < b[1] + b[3] and b[1] < a[1] + a[3]

        for width in (360, 480, 600, 639, 640, 700, 900, 1280, 1920, 2560, 3840):
            for height in (520, 720, 1080, 1440, 2160):
                for banner in (False, True):
                    quit_rect, places, side, settings, thumbnail = arrange(width, height, banner, 236)
                    rects = (quit_rect, places, settings, thumbnail)
                    for rect in rects:
                        self.assertGreaterEqual(rect[0], 0)
                        self.assertGreaterEqual(rect[1], 0)
                        self.assertLessEqual(rect[0] + rect[2], width + .01)
                        self.assertLessEqual(rect[1] + rect[3], height + .01)
                    self.assertFalse(overlaps(quit_rect, places))
                    self.assertFalse(overlaps(quit_rect, settings))
                    self.assertFalse(overlaps(quit_rect, thumbnail))
                    self.assertFalse(overlaps(places, settings))
                    self.assertFalse(overlaps(places, thumbnail))
                    self.assertFalse(overlaps(settings, thumbnail))
                    if width == 1280 and height == 720 and not banner:
                        self.assertGreaterEqual(thumbnail[3], 148)

    def test_environment_presets_distinct_and_closer_fog(self):
        env = (self.scripts / "EnvironmentController.cs").read_text()
        presets = ("Dawn", "Day", "Golden", "Dusk", "Night")
        hours = []
        palettes = []
        for preset in presets:
            hour = re.search(rf"\b{preset} = ([\d.]+)f", env)
            palette = re.search(rf"new TimePalette\({preset}, ([^\n]+)\),", env)
            self.assertIsNotNone(hour, preset)
            self.assertIsNotNone(palette, preset)
            hours.append(float(hour.group(1)))
            palettes.append(palette.group(1))
            self.assertIn(f'"{preset}", StringComparison.OrdinalIgnoreCase)) SetTimeOfDay({preset});', env)
        self.assertTrue(0 < hours[0] < hours[1] < hours[2] < hours[3] < hours[4] < 24)
        self.assertEqual(len(presets), len(set(palettes)))
        self.assertIn("if (hour < Dawn) hour += 24f;", env)
        self.assertIn("Mathf.InverseLerp(from.Hour, endHour, hour)", env)
        sky_presets = (("case SkyPreset.Clear:", 900, 5500), ("default:", 700, 4500),
                       ("case SkyPreset.Overcast:", 400, 3000), ("case SkyPreset.Hazy:", 220, 1800))
        previous_start = previous_end = float("inf")
        sky = env.split("switch (Sky)", 1)[1]
        self.assertIn("RenderSettings.fogMode = FogMode.Linear;", sky)
        for preset, old_start, old_end in sky_presets:
            body = sky.split(preset, 1)[1].split("break;", 1)[0]
            limits = re.search(r"fogStart = ([\d.]+)f; fogEnd = ([\d.]+)f;", body)
            self.assertIsNotNone(limits, preset)
            start, end = map(float, limits.groups())
            self.assertTrue(0 < start < end < min(old_end, previous_end), preset)
            self.assertLess(start, min(old_start, previous_start), preset)
            previous_start, previous_end = start, end
        skybox = (self.assets / "Shaders/FpvSky.shader").read_text()
        shaders = skybox + "\n" + (self.assets / "Shaders/CesiumMatteTerrain.shader").read_text()
        ids = set(re.findall(r'Shader\.PropertyToID\("(\w+)"\)', env))
        skybox_ids = {"_HazeAmount", "_CloudCoverage", "_CloudSoftness", "_CloudColor", "_CloudShadowColor"}
        self.assertLessEqual(skybox_ids, ids)
        self.assertLessEqual(skybox_ids, set(re.findall(r"\b\w+\b", skybox)))
        self.assertLessEqual(ids, set(re.findall(r"\b\w+\b", shaders)))

    def test_race_builder_ux_and_white_dot_indicator(self):
        course = (self.scripts / "RaceCourse.cs").read_text()
        controller = (self.scripts / "RaceController.cs").read_text()
        hud = (self.scripts / "RaceHud.cs").read_text()
        self.assertIn("public bool isStart, isFinish;", course)
        self.assertIn("StartGateIndex != FinishGateIndex", controller)
        self.assertIn('race.IsPointToPoint ? "Point-to-Point" : "Lap"', hud)
        for token in ("UpdateGhost();", "_ghost.transform.SetPositionAndRotation(GetPlacementPosition()",
                      "position = GetPlacementPosition()", "RaceHud.PointerInBuilderPanel(Input.mousePosition)",
                      "BeginDrag(_camera.ScreenPointToRay(Input.mousePosition))", "_draggingGate.position = PointAtDepth("):
            self.assertIn(token, controller)
        self.assertNotRegex(controller, r"\bPhysics\.|AddComponent\s*<\s*\w*Collider\b|CreatePrimitive\(")
        self.assertIn("_builderPanel.Contains(point) || _gatesPanel.Contains(point) || _selectedPanel.Contains(point)", hud)
        self.assertIn("new Color(white, white, white, alpha)", hud)
        self.assertEqual(1, hud.count("DrawMarker(camera, world)"))
        marker = hud.split("private void DrawMarker(", 1)[1].split("\n        }", 1)[0]
        self.assertEqual(1, marker.count("GUI.DrawTexture("))
        self.assertNotIn("GUIUtility.RotateAroundPivot", hud)
        self.assertNotRegex(marker, r"GUI\.(?:Label|Box)\(|Vector3\.Distance\(")
        draw_builder = hud.split("private void DrawBuilder(", 1)[1].split("private void DrawManager(", 1)[0]
        self.assertRegex(draw_builder, r'race\.OpenRaceManager\(\);\s+return;')
        self.assertRegex(draw_builder, r'race\.PlaceGateAhead\(\);\s+return;')
        self.assertLess(draw_builder.index("return;", draw_builder.index("race.PlaceGateAhead();")),
                        draw_builder.index("DrawGateList(race);"))
        self.assertIn("DrawSelectedGate(race);", draw_builder)
        self.assertIn("ToolHeight = 28f", hud)
        self.assertIn('UiControls.Segmented(rect, ModeOptions, race.IsPointToPoint ? 1 : 0, "race.builder.mode_toggle")', hud)
        self.assertIn("race.IsBuilderActive || race.IsRacing ? UiTourRunner.BeginGuiPass()", hud)

    def test_race_start_positions_drone_before_gate_one_with_clearance(self):
        import math

        controller = (self.scripts / "RaceController.cs").read_text()
        for token in (
            "internal const float MinRaceStartLeadIn = 6f;",
            "internal const float MinRaceStartLeadInClamped = 14f;",
            "internal const float MaxRaceStartLeadInClamped = 28f;",
            "internal const float RaceStartWallMargin = 2.5f;",
            "internal const float RaceStartGroundClearance = 0.25f;",
            "internal const float RaceStartHeadroom = 3f;",
            "internal const float GatedSpawnLift = 1.5f;",
            "private static readonly float[] StartSearchYawOffsets = { 0f, -20f, 20f, -40f, 40f };",
            "AssertRaceStartPose();",
            "PositionDroneAtRaceStart();",
            "RestartRace(false);",
            "if (Vector3.Dot(gateForward, toNextDir) < -0.5f)",
            "tiles?.SnapGroundCameraTo(_raceStartPadPosition);",
            "FlightCamera.RequestAutoGoggles();",
            "link.DoLink(_raceStartPadPosition, _raceStartPadYaw);",
            "link.Send(Wire.Reset);",
        ):
            self.assertIn(token, controller)
        self.assertNotRegex(controller, r"\bPhysics\.|AddComponent\s*<\s*\w*Collider\b|CreatePrimitive\(")
        start_body = controller.split("public void StartRace()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(start_body.index("PositionDroneAtRaceStart();"), start_body.index("RestartRace(false);"))
        update_body = controller.split("private void Update()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (IsRacing && stream && stream.ResetFocus)", update_body)
        self.assertIn("RestartRace(false);", update_body)

        # Mathematical mirror of ResolveStartTravelDirection + ComputeRaceStartPose.
        def rot_y(v, deg):
            r = math.radians(deg)
            c, s = math.cos(r), math.sin(r)
            return (v[0] * c + v[2] * s, v[1], -v[0] * s + v[2] * c)

        def yaw_from_horiz(d, fallback):
            fx, fz = d[0], d[2]
            if fx * fx + fz * fz < 1e-6:
                fx, fz = fallback[0], fallback[2]
            return (math.degrees(math.atan2(fx, fz)) % 360.0 + 360.0) % 360.0

        def resolve_travel(start_gate, next_gate):
            gx, _, gz = rot_y((0.0, 0.0, 1.0), start_gate["yaw"])
            gf = (gx, 0.0, gz)
            if next_gate is not None and next_gate is not start_gate:
                dx = next_gate["pos"][0] - start_gate["pos"][0]
                dz = next_gate["pos"][2] - start_gate["pos"][2]
                sq = dx * dx + dz * dz
                if sq > 1.0:
                    inv = 1.0 / math.sqrt(sq)
                    if gf[0] * dx * inv + gf[2] * dz * inv < -0.5:
                        return (-gf[0], 0.0, -gf[2])
            return gf

        def compute_start(start_gate, next_gate, spawn_lift=1.5, ground_probe=None, ray_probe=None):
            gx, gy, gz = start_gate["pos"]
            travel = resolve_travel(start_gate, next_gate)
            base_approach = (-travel[0], 0.0, -travel[2])
            ideal = max(14.0, min(28.0, max(start_gate["w"], start_gate["h"]) * 2.0))
            elev = start_gate["h"] * 0.5 + 4.0

            def try_eval(approach, extra_y):
                dist = ideal
                if ray_probe is not None:
                    hit = ray_probe((gx, gy + extra_y, gz), approach, ideal + 2.5)
                    if hit is not None:
                        dist = min(ideal, hit - 2.5)
                if dist < 6.0:
                    return None
                cx, cz = gx + approach[0] * dist, gz + approach[2] * dist
                pad_y = gy + extra_y - spawn_lift
                if ground_probe is not None:
                    g = ground_probe(cx, cz)
                    if g is not None:
                        pad_y = max(pad_y, g + 0.25)
                drone = (cx, pad_y + spawn_lift, cz)
                to_gate = (gx - drone[0], gy - drone[1], gz - drone[2])
                if to_gate[0] * travel[0] + to_gate[2] * travel[2] < 3.0:
                    return None
                if ray_probe is not None:
                    if ray_probe(drone, (0.0, 1.0, 0.0), 3.0) is not None:
                        return None
                    sight = math.sqrt(to_gate[0] ** 2 + to_gate[1] ** 2 + to_gate[2] ** 2)
                    if sight > 1.0:
                        nd = (to_gate[0] / sight, to_gate[1] / sight, to_gate[2] / sight)
                        if ray_probe(drone, nd, sight - 0.75) is not None:
                            return None
                return (cx, pad_y, cz), yaw_from_horiz(to_gate, travel)

            for extra_y in (0.0, elev):
                for offset in (0.0, -20.0, 20.0, -40.0, 40.0):
                    res = try_eval(rot_y(base_approach, offset), extra_y)
                    if res is not None:
                        return res
            fx, fz = gx + base_approach[0] * ideal, gz + base_approach[2] * ideal
            fy = gy - spawn_lift
            if ground_probe is not None:
                g = ground_probe(fx, fz)
                if g is not None:
                    fy = max(fy, g + 0.25)
            return (fx, fy, fz), yaw_from_horiz((gx - fx, 0.0, gz - fz), travel)

        gate1 = {"pos": (0.0, 10.0, 0.0), "yaw": 0.0, "w": 8.0, "h": 6.0}
        gate2 = {"pos": (0.0, 10.0, 40.0), "yaw": 0.0, "w": 8.0, "h": 6.0}
        pad, yaw = compute_start(gate1, gate2, ground_probe=lambda x, z: 0.0)
        self.assertEqual((0.0, 8.5, -16.0), tuple(round(v, 3) for v in pad))
        self.assertAlmostEqual(0.0, yaw, 3)

        # Rotated gate (90 deg -> facing +X) starts at (-16, 8.5, 0) facing 90 deg.
        east1 = {"pos": (0.0, 10.0, 0.0), "yaw": 90.0, "w": 8.0, "h": 6.0}
        east2 = {"pos": (50.0, 10.0, 0.0), "yaw": 90.0, "w": 8.0, "h": 6.0}
        pad, yaw = compute_start(east1, east2)
        self.assertEqual((-16.0, 8.5, 0.0), tuple(round(v, 3) for v in pad))
        self.assertAlmostEqual(90.0, yaw, 3)

        # Tight turn right after gate 1 preserves gate 1 chevron direction.
        turn2 = {"pos": (30.0, 10.0, -5.0), "yaw": 90.0, "w": 8.0, "h": 6.0}
        pad, yaw = compute_start(gate1, turn2)
        self.assertAlmostEqual(-16.0, pad[2], 3)
        self.assertAlmostEqual(0.0, yaw, 3)

        # Gate 2 directly behind gate 1 flips approach so drone flies through gate 1 toward gate 2.
        back2 = {"pos": (0.0, 10.0, -40.0), "yaw": 180.0, "w": 8.0, "h": 6.0}
        pad, yaw = compute_start(gate1, back2)
        self.assertAlmostEqual(16.0, pad[2], 3)
        self.assertAlmostEqual(180.0, yaw, 3)

        # Single-gate and stacked-gate fallbacks keep gate 1 forward and clamp lead-in + ground clearance.
        pad, yaw = compute_start(gate1, None, ground_probe=lambda x, z: 12.0)
        self.assertEqual((0.0, 12.25, -16.0), tuple(round(v, 3) for v in pad))
        self.assertAlmostEqual(0.0, yaw, 3)
        stacked2 = {"pos": (0.0, 30.0, 0.0), "yaw": 0.0, "w": 8.0, "h": 6.0}
        pad, yaw = compute_start({"pos": (0.0, 10.0, 0.0), "yaw": 0.0, "w": 20.0, "h": 15.0}, stacked2)
        self.assertAlmostEqual(-28.0, pad[2], 3)
        pad, yaw = compute_start({"pos": (0.0, 10.0, 0.0), "yaw": 0.0, "w": 3.0, "h": 3.0}, None)
        self.assertAlmostEqual(-14.0, pad[2], 3)

        # Obstacle 10 m behind gate 1 shortens lead-in cleanly to 7.5 m.
        pad, yaw = compute_start(gate1, gate2, ray_probe=lambda o, d, m: 10.0 if d[2] < -0.95 and m >= 10.0 else None)
        self.assertAlmostEqual(-7.5, pad[2], 3)
        self.assertAlmostEqual(0.0, yaw, 3)

        # Wall 4 m straight behind gate 1 falls back to -20 deg lateral offset still aimed at gate 1.
        pad, yaw = compute_start(gate1, gate2, ray_probe=lambda o, d, m: 4.0 if d[2] < -0.98 and m >= 4.0 else None)
        self.assertGreater(pad[0], 5.0)
        self.assertLess(pad[2], -14.0)
        self.assertAlmostEqual(340.0, yaw, 2)

        # Wide low wall blocking all level approaches elevates straight back above the wall.
        pad, yaw = compute_start(gate1, gate2, ray_probe=lambda o, d, m: 4.0 if o[1] <= 11.0 and d[2] < 0.0 else None)
        self.assertAlmostEqual(0.0, pad[0], 3)
        self.assertAlmostEqual(15.5, pad[1], 3)
        self.assertAlmostEqual(-16.0, pad[2], 3)
        self.assertAlmostEqual(0.0, yaw, 3)

    def test_race_builder_preserves_pose_per_place_and_resets_on_place_change(self):
        controller = (self.scripts / "RaceController.cs").read_text()
        for token in (
            "internal readonly struct BuilderPlaceKey",
            "private BuilderPlaceKey CurrentBuilderPlaceKey(double fallbackLat, double fallbackLon)",
            "var nextPlaceKey = CurrentBuilderPlaceKey(lat, lon);",
            "if (_hasSavedBuilderPose && !_lastBuilderPlaceKey.Matches(nextPlaceKey))",
            "ResetSavedBuilderPose();",
            "_hasRaceStartPose = false;",
            "bool restoredPose = _hasSavedBuilderPose && _lastBuilderPlaceKey.Matches(placeKey);",
            "SetBuilderCamera();",
            "if (restoredPose) WorldTiles.Instance?.SnapGroundCameraTo(_builderPosition);",
            "SaveBuilderPose(_activeBuilderPlaceKey, _builderPosition, _builderYaw, _builderPitch);",
            "_restoreGoggles = flightCamera && (flightCamera.GogglesOn || FlightCamera.AutoGogglesPending);",
        ):
            self.assertIn(token, controller)
        notify = controller.split("public void NotifyPlaceChanged(", 1)[1].split("\n        }", 1)[0]
        self.assertLess(notify.index("var nextPlaceKey = CurrentBuilderPlaceKey(lat, lon);"), notify.index("ExitBuilder();"))
        self.assertLess(notify.index("ExitBuilder();"), notify.index("ResetSavedBuilderPose();"))
        exit_body = controller.split("public void ExitBuilder(bool keepDronePaused = false)", 1)[1].split("\n        }", 1)[0]
        self.assertLess(exit_body.index("SaveBuilderPose(_activeBuilderPlaceKey"), exit_body.index("Mode = RaceMode.Off;"))

        # State-machine mirror verifying same-place preservation vs place/body/origin-height reset.
        def matches(a, b):
            return (a[2] == b[2] and abs(a[0] - b[0]) <= 1e-6 and
                    abs(a[1] - b[1]) <= 1e-6 and abs(a[3] - b[3]) <= 0.1)

        saved = None
        active_key = None
        builder_pose = None

        def enter(place_key, cam_pose):
            nonlocal active_key, builder_pose
            active_key = place_key
            builder_pose = saved[1] if saved is not None and matches(saved[0], place_key) else cam_pose
            return builder_pose

        def exit_builder():
            nonlocal saved
            if active_key is not None:
                saved = (active_key, builder_pose)

        def change_place(next_key):
            nonlocal saved, active_key
            exit_builder()
            active_key = None
            if saved is not None and not matches(saved[0], next_key):
                saved = None

        paris = (48.8584, 2.2945, False, 0.0)
        tokyo = (35.6895, 139.6917, False, 0.0)
        moon_shackleton = (-89.54, 129.78, True, 0.0)
        moon_tycho = (-43.31, -11.36, True, 0.0)
        paris_shifted = (48.8584, 2.2945, False, 45.0)

        # First entry uses current camera; flying elsewhere and re-entering preserves last builder pose.
        self.assertEqual(((0, 20, 0), 0, 0), enter(paris, ((0, 20, 0), 0, 0)))
        builder_pose = ((120, 45, -80), 135, -12)
        exit_builder()
        self.assertEqual(((120, 45, -80), 135, -12), enter(paris, ((5, 10, 5), 10, 5)))
        exit_builder()
        # Reloading the exact same place from Home keeps the saved pose.
        change_place(paris)
        self.assertEqual(((120, 45, -80), 135, -12), enter(paris, ((0, 40, -70), 0, -20)))
        # Switching to another Earth place while in builder resets saved pose.
        change_place(tokyo)
        self.assertEqual(((0, 40, -70), 0, -20), enter(tokyo, ((0, 40, -70), 0, -20)))
        builder_pose = ((50, 30, 50), 90, 0)
        # Switching Earth -> Moon and Moon site A -> Moon site B both reset saved pose.
        change_place(moon_shackleton)
        self.assertEqual(((0, 15, 0), 0, 0), enter(moon_shackleton, ((0, 15, 0), 0, 0)))
        builder_pose = ((10, 25, 30), 45, -10)
        change_place(moon_tycho)
        self.assertEqual(((0, 15, 0), 0, 0), enter(moon_tycho, ((0, 15, 0), 0, 0)))
        # Origin height shift resets saved pose so Unity Y offset changes never strand the camera.
        change_place(paris)
        enter(paris, ((0, 20, 0), 0, 0))
        builder_pose = ((10, 20, 30), 0, 0)
        change_place(paris_shifted)
        self.assertEqual(((0, 5, 0), 0, 0), enter(paris_shifted, ((0, 5, 0), 0, 0)))

    def test_pause_tabs_top_left_fps_and_borderless_fpv_hud(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("var l = new Layout { Hotkeys = Rect.zero };", home)
        ui = (self.scripts / "ViewerUi.cs").read_text()
        overlay = (self.scripts / "StatsOverlay.cs").read_text()
        tiles = (self.scripts / "WorldTiles.cs").read_text()
        camera = (self.scripts / "FlightCamera.cs").read_text()
        self.assertIn('PauseTabs = { "Flight", "Environment" };', home)
        self.assertIn("FpsCounter.Visible = !fps;", home)
        self.assertIn("StatsOverlay.Visible = !stats;", home)
        for source in (ui, overlay):
            self.assertIn("public static bool Visible", source)
        self.assertIn("float x = 12f, y = 10f;", ui)
        self.assertNotRegex(home + ui + overlay + tiles + camera, r"\bF(?:3|4|6|7)\b")
        self.assertIn("public void MarkFlightReady()", tiles)
        self.assertIn("wt.MarkFlightReady();", camera)
        self.assertIn("float telemetryX = w - rightMargin - colW;", camera)
        self.assertIn("Speed = new Rect(telemetryX, telemetryY, colW, readoutH)", camera)
        self.assertIn("Altitude = new Rect(telemetryX, telemetryY + readoutH + telemetryGap, colW, readoutH)", camera)
        telemetry = camera.split("private void DrawTelemetry(", 1)[1].split("\n        }", 1)[0]
        self.assertEqual(2, telemetry.count("Shadowed("))
        self.assertNotRegex(telemetry, r"GUI\.(?:Box|DrawTexture)\(")
        self.assertNotIn("_controlsContent", camera)

    def test_pause_drawer_uses_shared_controls_and_keeps_goggles_view_clear(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        pause = home.split("private void DrawPause(", 1)[1].split("private void DrawMoon(", 1)[0]
        self.assertNotIn("new Rect(0, 0, w, h)", pause)
        self.assertIn("ArrangePause(w, h)", pause)
        self.assertIn("DrawHotkeys(layout.Hotkeys)", pause)
        self.assertIn("UiTourRunner.BeginScrollView", pause)
        self.assertIn("UiTourRunner.EndScrollView", pause)
        self.assertIn("UiControls.Segmented", pause)
        self.assertIn("UiControls.Slider", pause)
        self.assertIn("DroneProxy.ToggleHidePropellers();", pause)
        self.assertIn("env.SetFogEnabled(!env.FogEnabled);", pause)
        self.assertIn("env.ToggleHeadlight();", pause)
        self.assertIn("Earth environment settings are unavailable on the Moon.", pause)
        self.assertIn("wasEnabled && link && link.LinkRequested", pause)
        self.assertIn("SetPaused(false);", pause)
        self.assertIn("if (env) ClockText(env.TimeOfDayHours);", home)
        self.assertIn("env.TimeOfDayHours, 0f, 24f", pause)
        self.assertIn("env.SetTimePreset(TimeLabels[time]);", pause)
        self.assertIn("if (sky != env.Sky) env.SetSky(sky);", pause)
        self.assertIn("UiControls.Kbd(", pause)
        self.assertIn("bool compact = hud.height <= HotkeysCompactHeight;", pause)
        for key in ("Esc", "R", "T", "P", "B", "↑ / ↓", "G", "L / U", "F5"):
            self.assertIn(f'("{key}",', home)
        self.assertEqual(9, len(re.findall(r'\("[^"]+", "[^"]+"\)', home.split("PauseHotkeys =", 1)[1].split("};", 1)[0])))

    def test_tour_checks_pause_hotkeys_position_and_segmented_widths(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        pause_checks = runner.split("private void CheckPauseLayout(", 1)[1].split("private void CheckSegments(", 1)[0]
        self.assertIn('"pause.hotkeys"', pause_checks)
        self.assertIn('"pause.tab.flight"', pause_checks)
        self.assertIn('"pause.tab.environment"', pause_checks)
        self.assertIn("center.x > Screen.width * 0.5f", pause_checks)
        self.assertIn("center.y > Screen.height * 0.5f", pause_checks)
        self.assertIn("CheckSegments(\"pause.detail\", ViewerConfig.Presets.Length)", pause_checks)
        self.assertIn('CheckSegments("pause.env.time", 5)', runner)
        self.assertIn('CheckSegments("pause.env.sky", 4)', runner)
        segment_checks = runner.split("private void CheckSegments(", 1)[1].split("private void CheckRaceControls(", 1)[0]
        self.assertIn("<= 2f", segment_checks)
        self.assertIn("CheckPauseLayout();", runner)

    def test_pause_drawer_layout_keeps_shortcuts_and_fps_clear(self):
        # Mirror HomeMenu.ArrangePause in logical ViewerUi coordinates.
        fps = (12, 10, 180, 20)

        def overlap(a, b):
            return a[0] < b[0] + b[2] and b[0] < a[0] + a[2] and a[1] < b[1] + b[3] and b[1] < a[1] + a[3]

        for w in (360, 480, 555, 556, 639, 640, 700, 900, 1280, 1920, 3840):
            for h in (520, 600, 890, 1440, 2160):
                with self.subTest(width=w, height=h):
                    drawer_w = min(max(320, min(w * 0.32, 412)), w - 24)
                    stack = drawer_w + 210 + 36 > w
                    hud_h = 104 if stack else 180
                    hud_w = min(w - 24, 340) if stack else 210
                    drawer_y = 38 if stack else 12
                    drawer = (w - 12 - drawer_w, drawer_y, drawer_w,
                              min(536, h - 12 - (hud_h + 12 if stack else 0) - drawer_y))
                    hud = (12, h - 12 - hud_h, hud_w, hud_h)
                    for rect in (drawer, hud):
                        x, y, width, height = rect
                        self.assertTrue(x >= 0 and y >= 0 and x + width <= w and y + height <= h)
                        self.assertFalse(overlap(fps, rect))
                    self.assertFalse(overlap(drawer, hud))
                    self.assertGreater(drawer[3] - (12 + 58 + 48 + 42 + 12), 180)

    def test_pause_tour_controls_fit_default_viewport(self):
        # Mirror ViewerUi.AutoScale and HomeMenu.ArrangePause at the default tour size.
        width, height = 1280, 720
        scale = max(0.75, min(max(min(width / 1280, 1), width / 1344), height / 760))
        w, h = width / scale, height / scale
        drawer_width = min(max(w * 0.32, 320), 412, w - 24)
        self.assertLessEqual(drawer_width + 210 + 36, w)
        drawer_height = min(536, h - 24)
        viewport_height = drawer_height - (12 + 58 + 48 + 42 + 12)
        for name, top, control_height in (
            ("FPS Counter", 8 + 24, 33),
            ("Perf Overlay", 8 + 24 + 36, 33),
            ("Hide Propellers", 8 + 24 + 2 * 36, 33),
            ("Time preset", 8 + 26, 32),
            ("Time of day slider", 8 + 26 + 38, 26),
            ("Sky", 8 + 26 + 38 + 34 + 26, 32),
            ("Distance Fog", 8 + 26 + 38 + 34 + 26 + 58 + 31, 33),
        ):
            with self.subTest(control=name):
                self.assertGreaterEqual(top, 0)
                self.assertLessEqual(top + control_height, viewport_height)


    def test_wave1_race_builder_zero_colliders(self):
        for name in ("RaceCourse.cs", "RaceController.cs", "RaceHud.cs"):
            source = (self.scripts / name).read_text()
            self.assertNotRegex(source, r"AddComponent\s*(?:<\s*|\(\s*typeof\(\s*)(?:Mesh|Box)Collider")
            self.assertNotIn("CreatePrimitive(", source)
        controller = (self.scripts / "RaceController.cs").read_text()
        crossing = controller.split("static bool TryCrossGate(", 1)[1].split("\n        }", 1)[0]
        for token in ("Quaternion.Inverse(gate.Rotation)", "start.z / (start.z - end.z)",
                      "Vector3.LerpUnclamped", "Mathf.Abs(point.x) <= gate.width",
                      "Mathf.Abs(point.y) <= gate.height"):
            self.assertIn(token, crossing)
        self.assertNotRegex(crossing, r"\b(?:Physics|Collider|Time)\b")

    def test_wave2_surround_culling_map_overlays_and_controls(self):
        for name, tokens in {
            "WorldTiles.cs": ('new GameObject("RearCoverageCamera")', "enableFogCulling = false;", "tileset.opaqueMaterial ="),
            "WorldStream.cs": ("link.SendFloorY(groundY);",),
            "Link.cs": ("void SendFloorY(", 'SendSettings(("FloorY",'),
            "MapPicker.cs": ("private const int SrcSatellite = 0, SrcRoadmap = 1, SrcOsm = 2;",
                             'LayerLabels = { "Satellite", "Map" }', "src == SrcSatellite", "p.AutocompleteFromHome("),
            "PlaceController.cs": ("enum PlaceSortMode", "void ToggleFavorite(", "string ShortName("),
            "DroneProxy.cs": ("HidePropellers &&",),
            "ViewerSettings.cs": ("KeyTurtle { get; set; } = KeyCode.T;", "KeyHideProps { get; set; } = KeyCode.P;",
                                  "KeyRaceBuilder { get; set; } = KeyCode.B;"),
        }.items():
            source = (self.scripts / name).read_text()
            for token in tokens:
                self.assertIn(token, source, name)

    def test_wave3_ui_autoscale_presets_pause_and_fpv_hud(self):
        key = (self.scripts / "ViewerKey.cs").read_text()
        self.assertIn('tilePreset = "Balanced";', key)
        self.assertIn("researchTileCache = false;", key)
        self.assertIn("Scale => AutoScale();", (self.scripts / "ViewerUi.cs").read_text())
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("SelectedDetail()", home)
        pause = home.split("private void DrawPause(", 1)[1].split("\n        }", 1)[0]
        for token in ("DrawPauseFlight(0f, 0f, contentWidth);", "DrawPauseEnvironment(0f, 0f, contentWidth);"):
            self.assertIn(token, pause)
        flight_tab = home.split("private static void DrawPauseFlight(", 1)[1].split("\n        }", 1)[0]
        for token in ("race.EnterBuilder();", "race.StartRace();", "race.StopRace();"):
            self.assertIn(token, flight_tab)
        flight = (self.scripts / "FlightCamera.cs").read_text()
        for token in ("DrawTelemetry(hud.Speed,", "DrawTelemetry(hud.Altitude,",
                      "Input.GetKeyDown(ViewerSettings.KeyTurtle)", "Input.GetKeyDown(ViewerSettings.KeyHideProps)",
                      "Input.GetKeyDown(ViewerSettings.KeyRaceBuilder)", "if (race && race.IsBuilderActive) return;"):
            self.assertIn(token, flight)

    def test_locked_performance_guardrails(self):
        boot = (self.scripts / "ViewerBoot.cs").read_text()
        for token in ("QualitySettings.vSyncCount = refreshHz >= 110.0 ? 2 : 1;", "targetFrameRate = 60;", "antiAliasing = 0;",
                      "ShadowQuality.Disable"):
            self.assertIn(token, boot)
        tiles = (self.scripts / "WorldTiles.cs").read_text()
        self.assertIn("Tileset.createPhysicsMeshes = false;", tiles)
        self.assertIn("_snapshot.createPhysicsMeshes = false;", tiles)
        self.assertNotRegex(tiles, r"AddComponent\s*<\s*MeshCollider|Physics\.SyncTransforms\s*\(")
        self.assertIn("Version = 2;", (REPO / "src/LiftoffPassthru/Shared/Wire.cs").read_text())

    """Static checks only: no C# compiler or Unity is available to compile these sources here."""

    def test_flight_status_draws_once_and_hides_while_paused(self):
        camera = (REPO / "src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs").read_text()
        gui = camera.split("private void OnGUI()", 1)[1].split("\n        }", 1)[0]
        hold = camera.split("private static string HoldLine(", 1)[1].split("\n        }", 1)[0]
        self.assertEqual(1, gui.count("Shadowed(hud.Status, _statusContent, _statusStyle);"))
        self.assertRegex(gui, r"if \(topStatus\.Length > 0\)\s*\{\s*if \(_statusContent\.text != topStatus\) _statusContent\.text = topStatus;\s*Shadowed\(hud\.Status, _statusContent, _statusStyle\);")
        self.assertIn('Time.unscaledTime < _angleNoticeUntil ? _angleNotice : PlaceStatus()', gui)
        self.assertEqual(1, hold.count('"Loading ground…"'))
        self.assertRegex(hold, r'if \(!link\.Spawned\)\s+return link\.GroundGate && ws && !ws\.GroundReady '
                              r'\? "Loading ground…" : "Loading launch spot…";')
        self.assertTrue(hold.rstrip().endswith('return "";'))
        self.assertRegex(gui, r"if \([^;]+HomeMenu\.Paused[^;]+\) return;")
        self.assertNotIn("_controlsContent", camera)

    def test_goggles_telemetry_warns_when_link_is_lost(self):
        camera = (REPO / "src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs").read_text()
        telemetry = camera.split("if ((GogglesOn && ViewerSettings.ShowOsd && s != null) || UiTourRunner.Active)", 1)[1].split("\n                }", 1)[0]
        self.assertEqual(2, telemetry.count("DrawTelemetry("))
        self.assertIn("DrawTelemetry(hud.Speed, _speedContent, SpeedUnit);", telemetry)
        self.assertIn("DrawTelemetry(hud.Altitude, _altitudeContent, AltitudeUnit);", telemetry)
        self.assertIn("PlaceController.ShortName(label)", camera)
        self.assertIn('if (GogglesOn && !link.Linked) Shadowed(hud.LinkLost, LinkLost, _statusStyle);', telemetry)

    def test_flight_hud_layout_never_overlaps_across_viewports(self):
        camera = (REPO / "src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs").read_text()
        layout = camera.split("internal static HudLayout ComputeHudLayout(", 1)[1].split("\n        }", 1)[0]
        for line in (
            "const float box = 68f, gap = 14f, bottom = 8f;",
            "const float colW = 112f, readoutH = 52f;",
            "const float telemetryGap = 20f;",
            "float rightMargin = w >= 480f ? 48f : 24f;",
            "float statusW = Mathf.Min(460f, Mathf.Max(1f, w - 48f)), statusY = h - bottom - 24f;",
            "float sticksX = (w - (box * 2f + gap)) * 0.5f, sticksY = statusY - 6f - box;",
            "float barW = Mathf.Min(220f, Mathf.Max(1f, w - 48f)), barY = sticksY - 6f - 6f;",
            "float telemetryX = w - rightMargin - colW;",
            "float telemetryY = w >= 760f ? 34f : 92f;",
            "LeftStick = new Rect(sticksX, sticksY, box, box),",
            "RightStick = new Rect(sticksX + box + gap, sticksY, box, box),",
            "Status = new Rect((w - statusW) * 0.5f, statusY, statusW, 24f),",
            "LoadBar = new Rect((w - barW) * 0.5f, barY, barW, 6f),",
            "Speed = new Rect(telemetryX, telemetryY, colW, readoutH),",
            "Altitude = new Rect(telemetryX, telemetryY + readoutH + telemetryGap, colW, readoutH),",
            "LinkLost = new Rect((w - statusW) * 0.5f, barY - 26f, statusW, 22f)",
        ):
            self.assertIn(line, layout)

        def compute_layout(w, h):
            box, gap, bottom = 68, 14, 8
            readout_height, col_width = 52, 112
            status_w, status_y = min(460, max(1, w - 48)), h - bottom - 24
            sticks_x, sticks_y = (w - (box * 2 + gap)) * 0.5, status_y - 6 - box
            bar_w, bar_y = min(220, max(1, w - 48)), sticks_y - 12
            telemetry_x = w - (48 if w >= 480 else 24) - col_width
            telemetry_y = 34 if w >= 760 else 92
            return {
                "LoadBar": ((w - bar_w) * 0.5, bar_y, bar_w, 6),
                "Status": ((w - status_w) * 0.5, status_y, status_w, 24),
                "LeftStick": (sticks_x, sticks_y, box, box),
                "RightStick": (sticks_x + box + gap, sticks_y, box, box),
                "Speed": (telemetry_x, telemetry_y, col_width, readout_height),
                "Altitude": (telemetry_x, telemetry_y + readout_height + 20, col_width, readout_height),
                "LinkLost": ((w - status_w) * 0.5, bar_y - 26, status_w, 22),
            }

        for w in (360, 480, 600, 640, 700, 832, 960, 1200, 1600, 2560, 3840):
            for h in (520, 540, 600, 720, 900, 1080, 1440, 2160):
                with self.subTest(w=w, h=h):
                    rects = compute_layout(w, h)
                    for name, (x, y, width, height) in rects.items():
                        self.assertTrue(0 <= x < x + width <= w and 0 <= y < y + height <= h, name)
                    for (first, (x, y, width, height)), (second, (a, b, aw, bh)) in combinations(rects.items(), 2):
                        self.assertTrue(x + width <= a or a + aw <= x or y + height <= b or b + bh <= y,
                                        f"{first} overlaps {second}")
                    for upper, lower in (("LoadBar", "LeftStick"), ("LoadBar", "RightStick"), ("LeftStick", "Status"), ("RightStick", "Status"), ("Speed", "Altitude")):
                        self.assertLessEqual(rects[upper][1] + rects[upper][3], rects[lower][1])

    def test_map_loader_bar_tracks_staged_progress_and_hides_when_loaded(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        excluder = (scripts / "DistanceTileExcluder.cs").read_text()
        tiles = (scripts / "WorldTiles.cs").read_text()
        camera = (scripts / "FlightCamera.cs").read_text()
        self.assertIn("internal static int StageCount => StageRadii.Length;", excluder)
        self.assertIn("internal float UiLoadProgress { get; private set; }", tiles)
        self.assertIn("internal bool ShowLoadBar { get; private set; }", tiles)
        reset = tiles.split("internal void MarkLoadStarted()", 1)[1].split("\n        }", 1)[0]
        for line in ("ResetDistanceLoading(focus);", "LoadStartedAt = Time.unscaledTime;",
                     "UiLoadProgress = 0f;", "ShowLoadBar = true;"):
            self.assertIn(line, reset)
        for method in ("MarkLoadStarted", "BeforePlaceChange", "AfterPlaceChange"):
            rearm = tiles.split(f"internal void {method}(", 1)[1].split("\n        }", 1)[0]
            self.assertIn("_loadBarDone = false;", rearm)
            self.assertIn("UiLoadProgress = 0f;", rearm)
        self.assertIn("_loadStartedAt = value; LoadDoneAt = -1f;", tiles)
        self.assertIn("private bool _loadBarDone;", tiles)
        self.assertIn("LoadBarCompleteThreshold = 0.95f;", tiles)
        self.assertRegex(tiles, r"if \(_loadBarDone\)\s*\{\s*ShowLoadBar = false;\s*UiLoadProgress = 1f;")
        self.assertIn("UiLoadProgress = Mathf.Max(UiLoadProgress, snap);", tiles)
        progress = tiles.split("if (!pending && !_loadBarDone)", 1)[1]
        self.assertIn("float stageFrac = Mathf.Clamp01(progress / 100f);", progress)
        self.assertIn("(_distanceExcluder.Stage + stageFrac) / DistanceTileExcluder.StageCount", progress)
        self.assertRegex(progress, r"UiLoadProgress = Mathf\.Max\(UiLoadProgress, candidate\);\s*"
                                   r"if \(UiLoadProgress >= LoadBarCompleteThreshold \|\| LoadDoneAt >= 0f\)"
                                   r"\s*MarkFlightReady\(\);")
        ready = tiles.split("public void MarkFlightReady()", 1)[1].split("\n        }", 1)[0]
        for line in ("_loadBarDone = true;", "UiLoadProgress = 1f;", "ShowLoadBar = false;"):
            self.assertIn(line, ready)
        self.assertIn("if (wt && wt.ShowLoadBar) DrawLoadBar(hud.LoadBar, wt.UiLoadProgress);", camera)

    def test_map_loader_bar_state_across_progress_dips_and_place_changes(self):
        progress, done = 0.0, False

        def sample(candidate, load_done_at=-1):
            nonlocal progress, done
            if not done:
                progress = max(progress, candidate)
                done = progress >= 0.95 or load_done_at >= 0
                if done:
                    progress = 1.0
            return (progress, not done)

        self.assertEqual((0.72, True), sample(0.72))
        self.assertEqual((0.72, True), sample(0.25))
        self.assertEqual((1.0, False), sample(0.95))
        self.assertEqual((1.0, False), sample(0.33))
        # A new place load resets progress and shows the bar again.
        progress, done = 0.0, False
        self.assertEqual((0.15, True), sample(0.15))
        self.assertEqual((1.0, False), sample(0.80, load_done_at=10))

    def test_stick_input_wires_optional_pose_trailer_without_bumping_wire_version(self):
        plugin = REPO / "src/LiftoffPassthru"
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        wire = (plugin / "Shared/Wire.cs").read_text()
        bridge = (plugin / "LiftoffSide/Bridge.cs").read_text()
        link = (scripts / "Link.cs").read_text()
        camera = (scripts / "FlightCamera.cs").read_text()
        self.assertIn("public const ushort Version = 2;", wire)
        self.assertIn("using Rewired;", bridge)
        self.assertNotRegex(bridge, r'GetMethod\s*\(\s*"(?:GetAxis|GetPlayer)"')
        resolve = bridge.split("private void ResolveStickActions()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("foreach (var action in ReInput.mapping.Actions)", resolve)
        self.assertIn("action.type != InputActionType.Axis", resolve)
        for i in range(4):
            self.assertRegex(resolve, rf"if \(Matches\([^\n]+\)\) _stickActionIds\[{i}\]\.Add\(action\.id\);")
        controllers = bridge.split("private static ControllerWithAxes FindBestController(", 1)[1].split("\n        }", 1)[0]
        for token in ("void Consider(ControllerWithAxes controller)", "!controller.isConnected",
                      "controller.GetLastTimeActive()", "return mostActive;", "return mostRecent;",
                      "foreach (var joy in ReInput.controllers.Joysticks) Consider(joy);",
                      "foreach (var custom in ReInput.controllers.CustomControllers) Consider(custom);"):
            self.assertIn(token, controllers)
        actions = bridge.split("private static float ReadActionAxis(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("float value = player.GetAxis(id);", actions)
        self.assertIn("Mathf.Abs(value) > 1e-4f ? value : player.GetAxisRaw(id)", actions)
        sticks = bridge.split("private void ReadSticks()", 1)[1].split("\n        }", 1)[0]
        for token in ("if (!_sticksResolved) ResolveStickActions();", "foreach (var player in ReInput.players.AllPlayers)",
                      "foreach (int id in _stickActionIds[i])", "ReadActionAxis(player, id)",
                      "FindBestController(out float activity)", 'source = "controller:" + ctrl.name;',
                      "Stick telemetry active via {source}", "LogIdleSticks();"):
            self.assertIn(token, sticks)
        idle = bridge.split("private void LogIdleSticks()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("Time.unscaledTime - _stickDiagStart < 3f", idle)
        self.assertIn("Stick telemetry idle:", idle)
        self.assertIn("ReadSticks();", bridge)
        for i, axis in enumerate(("Throttle", "Yaw", "Pitch", "Roll")):
            self.assertIn(f"_stick{axis} = Mathf.Clamp(_stickValues[{i}], -1f, 1f);", sticks)
        pose = bridge.split("private void SendPose()", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(pose, r"_ms\.Position = end;\s*if \(_hasSticks\)\s*\{\s*w\.Write\(\(byte\)1\);\s*"
                              r"w\.Write\(_stickThrottle\); w\.Write\(_stickYaw\); "
                              r"w\.Write\(_stickPitch\); w\.Write\(_stickRoll\);\s*w\.Flush\(\);\s*\}")
        self.assertIn("public bool HasSticks;", link)
        self.assertIn("public float Throttle, Yaw, Pitch, Roll;", link)
        self.assertRegex(link, r"if \(r\.BaseStream\.Length - r\.BaseStream\.Position >= 17 && r\.ReadByte\(\) != 0\)"
                              r"\s*\{\s*s\.HasSticks = true;"
                              + "".join(rf"\s*s\.{axis} = Mathf\.Clamp\(r\.ReadSingle\(\), -1f, 1f\);"
                                        for axis in ("Throttle", "Yaw", "Pitch", "Roll")))
        self.assertIn("bool hasSticks = s != null && s.HasSticks;", camera)
        self.assertIn("DrawStickBox(hud.LeftStick, hasSticks ? s.Yaw : 0f, hasSticks ? s.Throttle : -1f);", camera)
        self.assertIn("DrawStickBox(hud.RightStick, hasSticks ? s.Roll : 0f, hasSticks ? s.Pitch : 0f);", camera)

    def test_tileset_retry_notice_expires_and_place_changes_cancel_it(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        place = (scripts / "PlaceController.cs").read_text()
        tiles = (scripts / "WorldTiles.cs").read_text()
        notice = place.split("private void Update()", 1)[0]
        self.assertIn("SetTransientStatus(string text, float seconds = 3f)", notice)
        self.assertIn("Status = text;", notice)
        self.assertIn("_statusClearAt = Time.unscaledTime + seconds;", notice)
        self.assertRegex(place, r'if \(_statusClearAt > 0f && Time\.unscaledTime >= _statusClearAt\)\s*\{\s*Status = "";\s*_statusClearAt = 0f;')
        for name in ("GoTo", "GoToMoon"):
            move = place.split(f"internal void {name}(double lat", 1)[1].split("\n        }", 1)[0]
            self.assertIn("_statusClearAt = 0f;", move)
        self.assertIn('PlaceController.SetTransientStatus($"Refreshing 3D tiles', tiles)

    def test_places_auto_link_and_enable_goggles_when_ready(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        place = (scripts / "PlaceController.cs").read_text()
        camera = (scripts / "FlightCamera.cs").read_text()
        start = place.split("private void StartPlaceWait(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_autoLinkPending = true;", start)
        self.assertIn("FlightCamera.RequestAutoGoggles();", start)
        guard = place.split("private static bool CanAutoLink(", 1)[1].split(";", 1)[0]
        self.assertIn("!SelfTest.Running", guard)
        self.assertIn("link.LiftoffAlive && link.LiftoffState != Wire.StateMenu", guard)
        self.assertIn("WorldTiles.GroundAt(0f, 0f, out _)", guard)
        update = place.split("private void Update()", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(update, r"Time\.unscaledTime >= _nextAutoLinkCheck\)\s*\{\s*"
                                 r"_nextAutoLinkCheck = Time\.unscaledTime \+ 0\.25f;\s*"
                                 r"if \(CanAutoLink\(link\)\) LinkHere\(\);")
        settle = place.split("private IEnumerator LinkWhenSettled(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (FindLaunchSpot(out var spot))", settle)
        self.assertIn('Debug.Log($"Auto-link: linking at {CurrentLabel}");', settle)
        self.assertRegex(settle, r"else if \(autoLink && WorldTiles\.Instance && WorldTiles\.Instance\.LoadDoneAt < 0f\)"
                                 r"\s*\{\s*_autoLinkPending = true;")
        self.assertIn("RequestAutoGoggles() { AutoGogglesPending = true; }", camera)
        auto_goggles = camera.split("else if (AutoGogglesPending && !GogglesOn)", 1)[1].split("\n                    }", 1)[0]
        self.assertIn("if (link.Spawned && link.Proxy) TryGogglesOn(link);", auto_goggles)
        self.assertIn("if (_pausedWithGoggles && !link.LinkRequested) AutoGogglesPending = false;", auto_goggles)

    def test_link_reports_connection_diagnostics(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        link = (scripts / "Link.cs").read_text()
        camera = (scripts / "FlightCamera.cs").read_text()
        for name in ("BindError", "ProtocolMismatch"):
            self.assertIn(f"internal string {name} {{ get;", link)
        startup = link.split("private void Awake()", 1)[1].split("\n        }", 1)[0]
        self.assertIn('Debug.Log($"Link: listening on 127.0.0.1:{Wire.PortHost} -> 127.0.0.1:{Wire.PortLiftoff} (protocol v{Wire.Version})");', startup)
        for packet in ("Model", "Pose"):
            with self.subTest(packet=packet):
                branch = link.split(f"case Wire.{packet}:", 1)[1].split("break;", 1)[0]
                self.assertIn("_statusTime = Wire.Now();", branch)
        watch = link.split("private void WatchLiftoff()", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(watch, r"FlightCamera\.RequestAutoGoggles\(\);\s*PlaceController\.Instance\.LinkHere\(\);")
        self.assertRegex(camera, r'else if \(link\.BindError\.Length > 0\) topStatus = link\.BindError;\s*'
                                 r'else if \(link\.ProtocolMismatch\.Length > 0\) topStatus = link\.ProtocolMismatch;\s*'
                                 r'else if \(!link\.LiftoffAlive\) topStatus = "Start Liftoff in Free Flight";')

    def test_peek_version_reads_little_endian_header_without_changing_wire_version(self):
        wire = (REPO / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertIn("Version = 2;", wire)
        peek = wire.split("public static bool TryPeekVersion(", 1)[1].split("\n        }", 1)[0]
        for token in (
            "if (data == null || length < 6) return false;",
            "uint magic = (uint)(data[0] | (data[1] << 8) | (data[2] << 16) | (data[3] << 24));",
            "if (magic != Magic) return false;",
            "version = (ushort)(data[4] | (data[5] << 8));",
        ):
            self.assertIn(token, peek)

    def test_platform_packet_capacities_keep_wire_v2(self):
        wire = (REPO / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertIn("Version = 2;", wire)
        self.assertIn("HeaderSize = 19;", wire)
        self.assertIn("PlatformMaxPacket = System.Environment.OSVersion.Platform == System.PlatformID.Win32NT ? 60000 : 8192;", wire)
        self.assertIn("ObjectPartCapacity = Math.Max(1, Math.Min(480, (PlatformMaxPacket - HeaderSize - 40) / 96));", wire)
        self.assertIn("MeshChunkCapacity = Math.Max(512, Math.Min(50000, PlatformMaxPacket - HeaderSize - 32));", wire)
        for packet, expected in ((8192, (84, 8141)), (60000, (480, 50000))):
            with self.subTest(packet=packet):
                parts = max(1, min(480, (packet - 19 - 40) // 96))
                chunk = max(512, min(50000, packet - 19 - 32))
                self.assertEqual(expected, (parts, chunk))
                self.assertLessEqual(19 + 40 + 96 * parts, packet)
                self.assertLessEqual(19 + 32 + chunk, packet)

    def test_collision_stream_filters_tiles_and_sweeps_stale_colliders(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        liftoff = REPO / "src/LiftoffPassthru/LiftoffSide"
        stream = (scripts / "WorldStream.cs").read_text()
        world = (liftoff / "World.cs").read_text()
        swap = (liftoff / "LevelSwap.cs").read_text()
        bridge = (liftoff / "Bridge.cs").read_text()
        for token in ("perPart = Wire.ObjectPartCapacity", "chunk = Wire.MeshChunkCapacity",
                      "KeyFor(tile)", "if (!Withhold && wt && !wt.Releasing)"):
            self.assertIn(token, stream)
        self.assertIn("StaleObjectAge = 2.5f", world)
        self.assertIn("now - o.LastSeen >= StaleObjectAge", world)
        self.assertIn("DestroyObject(_objs[id]); _objs.Remove(id);", world)
        self.assertIn("if (o.Col) o.Col.enabled = false;", world)
        self.assertIn("if (_liveMeshKeys.Contains(key)) continue;", world)
        self.assertRegex(world, r"_baking\.TryGetValue\(\(key, false\).*?solid != null\)\s*\|\|\s*\(_baking\.TryGetValue\(\(key, true\).*?convex != null\)\) continue;")
        self.assertRegex(world, r"Object\.Destroy\(_meshes\[key\]\);\s*_meshes\.Remove\(key\);")
        self.assertIn("Object.FindObjectsOfType<Collider>()", swap)
        self.assertRegex(bridge, r"_level\.Hide\(_body, spawns\);\s*DisableZoneCheckers\(\);")
        self.assertRegex(bridge, r"_nextSweep = Time\.unscaledTime \+ 4\.0f;\s*int swept = _level\.SweepColliders\(_body\);")
        self.assertIn("_lastFind + (_linked && _body ? 4.0f : 1f)", bridge)
        self.assertIn("_lastZoneScan + (_body ? 4.0f : 1f)", bridge)

    def test_liftoff_goggles_heartbeat_and_bake_budget(self):
        liftoff = REPO / "src/LiftoffPassthru/LiftoffSide"
        bridge = (liftoff / "Bridge.cs").read_text()
        focus = (liftoff / "FocusPatch.cs").read_text()
        world = (liftoff / "World.cs").read_text()
        self.assertIn("GogglesTimeoutSeconds = 2.0f;", focus)
        self.assertIn("_linked && _gogglesOn && Wire.Now() - _gogglesTime < FocusPatch.GogglesTimeoutSeconds", bridge)
        self.assertIn("FocusPatch.Force = goggles;", bridge)
        self.assertIn("SetBackgroundInput(goggles);", bridge)
        self.assertIn("AsyncBakeTriangles = 256;", world)
        pump = world.split("public void PumpBakes()", 1)[1]
        self.assertIn("double started = Wire.Now();", pump)
        self.assertIn("completed < 3 && Wire.Now() - started < 0.002", pump)
        self.assertLess(pump.index("if (!task.IsCompleted)"), pump.index("completed++;"))

    def test_liftoff_mesh_waiters_and_relink_templates(self):
        liftoff = REPO / "src/LiftoffPassthru/LiftoffSide"
        world = (liftoff / "World.cs").read_text()
        bridge = (liftoff / "Bridge.cs").read_text()
        assign = world.split("private void AssignMesh(", 1)[1].split("public void PumpBakes()", 1)[0]
        for line in ("_waitingByMesh.TryGetValue(key, out var waiting)", "_waitingByMesh.Remove(key);",
                     "for (int i = waiting.Count - 1; i >= 0; i--)", "waiting.RemoveAt(i);"):
            self.assertIn(line, assign)
        self.assertNotIn("_objs.Values", assign)
        self.assertIn("if (!received) _missingMeshes.Add(meshKey);", world)
        self.assertIn("waiting.Remove(o);", world)
        self.assertIn("_missingMeshes.Remove(o.MeshKey);", world)
        self.assertLess(world.index("_missingMeshes.Remove(key);"), world.index("AssignMesh(key, mesh);"))
        self.assertIn("Mathf.Min(missing.Count, 2000)", bridge)
        self.assertIn("clone.hideFlags = HideFlags.HideAndDontSave;", world)
        self.assertIn("m.hideFlags != HideFlags.HideAndDontSave", world)
        self.assertIn(".GroupBy(m => m.name).Select(group => group.First())", world)
        self.assertRegex(world, r"_root\.SetActive\(false\);\s*Object\.Destroy\(_root\);")

    def test_escape_pause_holds_liftoff_until_resume(self):
        home = (REPO / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        self.assertIn("if (!Open) SetPaused(!Paused);", home)
        self.assertIn("DrawPause(w, h);", home)
        pause = home.split("private void DrawPause(", 1)[1].split("\n        }", 1)[0]
        change_place = pause.index('"Home"))')
        reset = pause.index('"Reset Drone");')
        resume = pause.index('"Resume"))')
        self.assertLess(resume, reset)
        self.assertLess(reset, change_place)
        self.assertNotIn("Home · Change place", pause)
        self.assertNotIn("FPS: On", pause)
        self.assertNotIn('"Home  H"', home)
        self.assertIn('link.SendSettings(("Paused", "1"));', home)
        self.assertIn('link.SendSettings(("Paused", "0"));', home)
        self.assertIn('_paused = _settings.Bool("Paused", false);', bridge)
        self.assertIn("SetHold((!_flightStarted && (!GroundOk() || _launchWait)) || _paused);", bridge)
        self.assertIn("else if (!_spawnPending) SetHold(_paused);", bridge)
        for condition in ("if (_launchWait)", "if (_launchWait && MeanRpm() > ThrottleRpm)"):
            release = bridge.split(condition, 1)[1].split("}", 1)[0]
            self.assertRegex(release, r"_launchWait = false;\s+_flightStarted = true;")
        for method, assignment in (("StartLink", "_flightStarted = false;"),
                                   ("SpawnOnPad", "_flightStarted = !_gate;"),
                                   ("Unlink", "_flightStarted = false;")):
            body = bridge.split(f"private void {method}(", 1)[1].split("\n        }", 1)[0]
            self.assertIn(assignment, body)

    def test_ground_heartbeat_and_reset(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        stream = (scripts / "WorldStream.cs").read_text()
        link = (scripts / "Link.cs").read_text()
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        self.assertIn("private const float GroundRate = 5f;", stream)
        self.assertRegex(stream, r"_nextGround = Time.unscaledTime \+ 1f / GroundRate;\s*"
                                 r"if \(link.GroundGate\) link.SendGround\(GroundReady\);")
        self.assertIn("if (type == Wire.Reset) WorldStream.Instance?.NotifyReset(PadV);", link)
        self.assertIn("case Wire.Reset: if (_linked) SpawnOnPad(); break;", bridge)
        self.assertIn("GroundOk() => _groundReady && Wire.Now() - _groundTime < 2.0;", bridge)
        spawn = bridge.split("private void SpawnOnPad()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(spawn.index("SetHold(false);"), spawn.index("DroneAccess.Respawn("))

    def test_vertical_headroom_and_refined_launch_ground(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        tiles = (scripts / "WorldTiles.cs").read_text()
        excluder = (scripts / "DistanceTileExcluder.cs").read_text()
        stream = (scripts / "WorldStream.cs").read_text()
        place = (scripts / "PlaceController.cs").read_text()
        self.assertIn("padLift = Mathf.Clamp(Mathf.Max(1500f, padV.y + 500f), 1500f, 15000f);", bridge)
        self.assertIn("_level.PadL.y + padLift", bridge)
        self.assertIn("_world.Offset = effectivePadL - padV;", bridge)
        for elevation, expected_headroom in ((0, 1500), (8849, 500), (-430, 1930)):
            with self.subTest(elevation=elevation):
                lift = min(15000, max(1500, elevation + 500))
                self.assertEqual(expected_headroom, lift - elevation)
                self.assertGreaterEqual(lift - elevation, 500)
        self.assertIn("RaycastTiles(new Vector3(x, 15000f, z), Vector3.down, 30000f", tiles)
        self.assertIn("new Vector3(r * 2f, 40000f, r * 2f)", excluder)
        self.assertIn("BelowTerrain = spawned && !belowHit.Hit && aboveHit.Hit && aboveHit.Point.y > p.y + 2f", stream)
        self.assertIn('Time.unscaledTime - t0 < 10f ? WorldTiles.RefinedTileSpan : float.MaxValue', place)
        self.assertIn("SampleGround(WorldTiles.RefinedTileSpan);", place)
        self.assertIn("if (all.Count == 0) SampleGround(float.MaxValue);", place)
        self.assertIn('StartsWith("launch hold", StringComparison.Ordinal)', place)
        self.assertIn("out _, WorldTiles.RefinedTileSpan) && surfaceY > pad.y + 0.75f", place)
        self.assertIn("link.DoLink(new Vector3(pad.x, surfaceY + 0.05f, pad.z), link.PadYaw);", place)

    def test_moon_uses_ion_with_credits_and_bypasses_earth_cache(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        key = (scripts / "ViewerKey.cs").read_text()
        tiles = (scripts / "WorldTiles.cs").read_text()
        camera = (scripts / "FlightCamera.cs").read_text()
        home = (scripts / "HomeMenu.cs").read_text()
        self.assertIn('Environment.GetEnvironmentVariable("CESIUM_ION_TOKEN")', key)
        self.assertIn("CesiumIonToken = !string.IsNullOrWhiteSpace(ionEnv) ? ionEnv.Trim() : (Config.cesiumIonToken", key)
        self.assertIn("CesiumIonToken = ReadCredentialFile(CesiumTokenFilePath)", key)
        self.assertRegex(key, r"CesiumIonToken = token;\s*Config\.cesiumIonToken = token;\s*SaveConfig\(\);")
        self.assertIn('text.Replace(CesiumIonToken, "***")', key)
        self.assertIn("SetRadii(new double3(1737400.0, 1737400.0, 1737400.0))", tiles)
        self.assertIn("CesiumMoonAssetId = 2684829;", tiles)
        moon = tiles.split("private void ConfigureMoonTileset()", 1)[1].split("\n        }", 1)[0]
        for token in ("CesiumDataSource.FromCesiumIon", "Tileset.ionAssetID = CesiumMoonAssetId;",
                      "Tileset.ionAccessToken = ViewerKey.CesiumIonToken;", "Tileset.showCreditsOnScreen = true;",
                      "GetDefaultCreditSystem().gameObject.SetActive(true);"):
            self.assertIn(token, moon)
        self.assertIn("if (!IsMoon && showSnapshot) ShowSnapshot(", tiles)
        self.assertIn("if (IsMoon || !ViewerKey.Config.placeSnapshots || !ResearchTileCacheHost.Enabled", tiles)
        self.assertIn("if (IsMoon || !Tileset) return;", tiles)
        self.assertRegex(camera, r"if \(wt && wt\.IsMoon\)\s*\{\s*_cam\.clearFlags = CameraClearFlags\.SolidColor;\s*_cam\.backgroundColor = Color\.black;")
        card = home.split("private bool DrawMoonCard(", 1)[1].split("\n        }", 1)[0]
        self.assertIn('"The Moon", HomeSkin.CardName', card)
        self.assertIn("Shackleton Crater · Apollo 11 · Tycho Crater", card)
        self.assertIn("_moonPanel = true;", card)
        self.assertNotIn('"×"', card)
        self.assertNotIn("HomeSkin.Remove", card)
        update = home.split("private void Update()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("int total = (p ? p.RecentCount : 0) + 1;", update)
        self.assertIn("KeyCode.DownArrow)) MoveSelection(1, total);", update)
        self.assertIn("KeyCode.UpArrow)) MoveSelection(-1, total);", update)
        self.assertRegex(update, r"if \(_selected == total - 1\)\s*(?:\{[^}\n]*)?_moonPanel = true;")
        drawer = home.split("private void DrawMoon(", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(drawer, r'(?:UiControls\.Primary\([^\n]+"Save token"|"Save token", HomeSkin\.Primary)')
        self.assertIn("ViewerKey.SaveCesiumToken(_moonTokenInput)", drawer)
        self.assertRegex(home, r'if \(_moonPanel\)\s*\{\s*DrawMoon\(body\);')

    def test_arrow_camera_angle_is_clamped_saved_and_shown_in_status(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        camera = (scripts / "FlightCamera.cs").read_text()
        settings = (scripts / "ViewerSettings.cs").read_text()
        self.assertIn("Input.GetKeyDown(KeyCode.UpArrow)) AdjustCameraAngle(5f);", camera)
        self.assertIn("Input.GetKeyDown(KeyCode.DownArrow)) AdjustCameraAngle(-5f);", camera)
        self.assertIn("ViewerSettings.ExtraUptilt = Mathf.Clamp(ViewerSettings.ExtraUptilt + delta, -45f, 60f);", camera)
        self.assertRegex(camera, r"ViewerKey\.Config\.cameraAngleOffset = ViewerSettings\.ExtraUptilt;\s*ViewerKey\.SaveConfig\(\);")
        self.assertIn("ExtraUptilt = Mathf.Clamp(c.cameraAngleOffset, -45f, 60f);", settings)
        self.assertIn("Quaternion.Euler(-ViewerSettings.ExtraUptilt, 0f, 0f)", camera)
        self.assertIn('"Camera angle {0:+0;-0;0}°", ViewerSettings.ExtraUptilt', camera)
        self.assertIn("_angleNoticeUntil = Time.unscaledTime + 2f;", camera)

    def test_google_2d_map_urls_and_safe_diagnostics(self):
        from urllib.parse import quote, urlencode
        key = "test key&never-log"
        session = "opaque/session token"
        create = "https://tile.googleapis.com/v1/createSession?key=" + quote(key, safe="")
        tile = "https://tile.googleapis.com/v1/2dtiles/12/2046/1362?" + urlencode({"session": session, "key": key})
        self.assertEqual("https://tile.googleapis.com/v1/createSession?key=test%20key%26never-log", create)
        self.assertIn("session=opaque%2Fsession+token", tile)
        self.assertIn("key=test+key%26never-log", tile)
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        self.assertIn("Uri.EscapeDataString(ViewerKey.Key)", picker)
        self.assertIn('"ViewerDiagnostics map_picker source={0} session={1} tiles_ok={2} tiles_failed={3} last_error={4}"', picker)
        self.assertIn('"session_" + Reason(req)', picker)
        self.assertIn('"tile_" + Reason(req)', picker)
        self.assertIn('"http_" + req.responseCode : req.result.ToString()', picker)
        self.assertIn('viewport?session=" + Uri.EscapeDataString(_session)', picker)
        self.assertIn("LogDiagnostics(true);   // per-visit summary", picker)
        for line in picker.splitlines():
            if "ViewerDiagnostics" in line:
                self.assertNotRegex(line, r"ViewerKey\.Key|_session|url")
        self.assertIn('"osm_user_agent_unavailable"', picker)

    def test_map_picker_mercator_reference(self):
        import math
        def to_pixel(lat, lon, z):
            size = 256 * 2 ** z
            s = math.sin(math.radians(max(-85.05112878, min(85.05112878, lat))))
            return (lon + 180) / 360 * size, (0.5 - math.log((1 + s) / (1 - s)) / (4 * math.pi)) * size
        def to_lat_lon(x, y, z):
            size = 256 * 2 ** z
            lon = ((x / size * 360 - 180 + 180) % 360 + 360) % 360 - 180
            return math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * y / size)))), lon
        self.assertEqual((256.0, 256.0), to_pixel(0, 0, 1))
        x, y = to_pixel(51.5007, -0.1246, 12)
        self.assertEqual((2046, 1362), (int(x // 256), int(y // 256)))   # OSM tile 12/2046/1362 covers Westminster
        for lat, lon, z in ((51.5007, -0.1246, 12), (-33.8568, 151.2153, 17), (0, 179.9, 2)):
            back = to_lat_lon(*to_pixel(lat, lon, z), z)
            self.assertAlmostEqual(lat, back[0], 9); self.assertAlmostEqual(lon, back[1], 9)
        self.assertAlmostEqual(0.0, to_pixel(89.9, 0, 3)[1], 6)
        self.assertAlmostEqual(-170.0, to_lat_lon(*to_pixel(0, 190, 4), 4)[1], 9)
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        self.assertIn("double s = Math.Sin(Math.Max(-MaxLatitude, Math.Min(MaxLatitude, lat)) * Math.PI / 180.0);", picker)
        self.assertIn("y = (0.5 - Math.Log((1.0 + s) / (1.0 - s)) / (4.0 * Math.PI)) * size;", picker)
        self.assertIn("lat = Math.Atan(Math.Sinh(Math.PI * (1.0 - 2.0 * y / size))) * 180.0 / Math.PI;", picker)

    def test_home_search_recentres_picker_without_loading(self):
        import math
        place = (REPO / "src/GoogleEarthViewer/Assets/Scripts/PlaceController.cs").read_text()
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        search = place[place.index("private IEnumerator Search("):place.index("internal void SearchFromHome")]
        self.assertNotIn("GoTo(", search)
        self.assertIn("SearchFromHome(Query, (results, error) =>", picker)
        self.assertIn("_results = results; _searchError = error;", picker)
        self.assertRegex(picker, r'if \(GUI\.Button\(new Rect\(r\.xMax - confirmWidth, by, confirmWidth, buttonH\), "Confirm place"\)\)')
        confirm = picker[picker.index('"Confirm place"'):picker.index("return back;", picker.index('"Confirm place"'))]
        self.assertIn("p.GoTo(_pinLat, _pinLon, _pinLabel)", confirm)
        # a clicked pin must keep a bare coordinate label so the recent list reverse-geocodes it
        self.assertIn('_pinLabel = string.Format(CultureInfo.InvariantCulture, "{0:0.000000}, {1:0.000000}"', picker)
        # result buttons sit over the map: the map's input handler must not swallow their clicks
        self.assertIn("&& !_overlay.Contains(m);", picker)
        self.assertLess(picker.index("_overlay = new Rect("), picker.index("DrawMap(map);"))
        self.assertIn("Mathf.Min(_results.Length, 5)", picker)
        self.assertIn("UiTourRunner.BeginScrollView(results, _resultScroll", picker)
        self.assertIn("CenterAt(result.Lat, result.Lon, zoom)", picker)
        self.assertIn("int zoom = result.Precise ? 16 : 12;", picker)

        def pixel(lat, lon, z):
            size = 256 * 2 ** z
            s = math.sin(math.radians(max(-85.05112878, min(85.05112878, lat))))
            return ((lon + 180) / 360 * size,
                    (0.5 - math.log((1 + s) / (1 - s)) / (4 * math.pi)) * size)
        for lat, lon, zoom in ((40.7128, -74.006, 12), (37.7749, -122.4194, 16)):
            cx, cy = pixel(lat, lon, zoom)
            scale = 256 * 2 ** zoom
            centered_lat = math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * cy / scale))))
            centered_lon = ((cx / scale * 360) % 360) - 180
            self.assertAlmostEqual(lat, centered_lat, 9)
            self.assertAlmostEqual(lon, centered_lon, 9)

    def test_map_picker_requests_attribution_and_texture_lifetime(self):
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        self.assertIn("https://tile.googleapis.com/v1/createSession?key=", picker)
        self.assertIn('\\"mapType\\":\\"" + (satellite ? "satellite" : "roadmap")', picker)
        self.assertIn("https://tile.googleapis.com/v1/2dtiles/", picker)
        self.assertIn("https://tile.googleapis.com/tile/v1/viewport?session=", picker)
        self.assertIn("UnityWebRequestTexture.GetTexture(url, true)", picker)
        self.assertIn('req.SetRequestHeader("User-Agent", OsmAgent)', picker)
        self.assertIn('"© OpenStreetMap contributors"', picker)
        self.assertIn('"Google", HomeSkin.AttributionLogo', picker)
        self.assertIn("CacheTiles = 96, GoogleInflight = 4, OsmInflight = 2", picker)
        self.assertIn("_inflight < limit", picker)
        self.assertEqual(3, picker.count("UnityEngine.Object.Destroy("), "replace, evict and Close free textures")
        self.assertIn("if (gen != _generation) yield break;", picker)
        for line in picker.splitlines():
            if "Debug.Log" in line:
                self.assertNotRegex(line, r"ViewerKey\.Key|_session|url")

    def test_map_picker_wraps_toolbar_and_caches_attribution(self):
        picker = (self.scripts / "MapPicker.cs").read_text()
        draw = picker.split("internal bool Draw(", 1)[1].split("private void Search(", 1)[0]
        self.assertIn("r.width < 620f", draw)
        self.assertIn("if (narrow) { qx = x; y += 34f; }", draw)
        self.assertIn("r.xMax - qx - 2f * (bw + 6f)", draw)
        self.assertIn("FetchAttribution()", picker)
        attribution = picker.split("private void DrawAttribution(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_satelliteCredit", attribution)
        self.assertIn("_roadmapCredit", attribution)
        self.assertNotIn(' + " · " + ', attribution)
        self.assertNotRegex(draw + attribution, r"new (?:GUIStyle|Texture2D|GUIContent)\b")

    def test_home_menu_wiring_and_key_guards(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        home = (scripts / "HomeMenu.cs").read_text()
        boot = (scripts / "ViewerBoot.cs").read_text()
        self.assertLess(boot.index("AddComponent<PlaceController>()"), boot.index("AddComponent<HomeMenu>()"))
        self.assertLess(boot.index("AddComponent<HomeMenu>()"), boot.index("AddComponent<KeyPrompt>()"))
        self.assertIn('"Liftoff Earth"', home)
        self.assertIn('Resources.Load<Texture2D>("Earth")', home)
        self.assertIn('private static Mesh BuildSphere(int longitude, int latitude)', home)
        self.assertIn('new GameObject("HomeGlobeCamera")', home)
        self.assertIn('new GameObject("HomeStars")', home)
        self.assertIn('Shader.Find("Liftoff/AtmosphereRim")', home)
        self.assertIn('tiles.SetHomeVisible(false)', home)
        self.assertIn('wt.SetHomeVisible(true)', home)
        self.assertIn('"Liftoff/AtmosphereRim"', (REPO / "src/GoogleEarthViewer/Assets/Editor/BuildViewer.cs").read_text())
        # The Earth mesh has radius 1; Unity's primitive sphere (radius 0.5) would hide the atmosphere inside the Earth.
        self.assertNotIn("CreatePrimitive(PrimitiveType.Sphere)", home)
        self.assertIn("atmosphere.AddComponent<MeshFilter>().sharedMesh = _earthMesh", home)
        # Only the Earth turns: rotating the root would carry the camera, sun and stars with it and freeze the view.
        self.assertRegex(home, r"if \(_globeHoveredPlace < 0\)\s+_globeAngle = Mathf\.Repeat\(_globeAngle \+")
        self.assertIn("_earth.localRotation = Quaternion.Euler(0f, -_globeAngle, 0f)", home)
        self.assertNotIn("_globeRoot.rotation =", home)
        sphere = home.split("private static Mesh BuildSphere(", 1)[1].split("\n        }", 1)[0]
        self.assertIn("float u = (float)x / longitude, v = 1f - (float)y / latitude", sphere)
        self.assertIn("vertices[i] = GlobeUvToLocal(u, v); uv[i] = new Vector2(u, v);", sphere)
        self.assertEqual(re.findall(r"triangles\[k\+\+\] = ([^;]+);", sphere), [
            "i", "i + 1", "i + longitude + 1", "i + 1", "i + longitude + 2", "i + longitude + 1",
        ])
        self.assertIn("(MapPicker.WrapLon(lon) + 180.0) / 360.0", home)
        self.assertIn("return GlobeUvToLocal(u, v) * radius;", home)
        self.assertIn("float lon = (u - 0.5f) * Mathf.PI * 2f;", home)
        self.assertIn("pin.marker.SetParent(_earth, false);", home)
        self.assertIn("pin.marker.localPosition = LatLonToGlobeLocal(lat, lon);", home)
        self.assertIn("_homeSun.cullingMask = 1 << GlobeLayer", home)
        tiles_src = (REPO / "src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs").read_text()
        home_visible = tiles_src[tiles_src.index("internal void SetHomeVisible"):tiles_src.index("private IEnumerator ReleasePlace")]
        self.assertNotIn("suspendUpdate", home_visible)   # pause/failure logic owns it; restoring a stale copy left tiles stuck
        self.assertIn("_snapshot.gameObject.SetActive(visible)", home_visible)
        self.assertIn("if (KeyPrompt.Active) { _keyWasRequired = true; Open = false; }", home)
        self.assertIn("internal enum AppMode { Home, Flight }", home)
        self.assertIn("internal static AppMode Mode = AppMode.Home;", home)
        self.assertIn("bool typing = KeyPrompt.Active || Typing;", home)
        self.assertIn('"Settings", HomeSkin.Expander', home)
        self.assertIn("ViewerConfig.Presets", home)
        self.assertIn("SelectedDetail()", home)
        self.assertIn("PlaceController.Instance?.UpgradeRecentPlaces();", home[home.index("private void OnOpened()"):])
        ui = (scripts / "ViewerUi.cs").read_text()
        self.assertIn("internal static float Scale => AutoScale();", ui)
        self.assertNotIn("KeyCode.F8", ui)
        self.assertIn("if (Open && link && link.LinkRequested) Open = false;", home)
        self.assertIn("ThreadPool.QueueUserWorkItem", home)
        self.assertNotIn("TryGetPlaceStats", home[home.index("private void OnGUI()"):])
        for token in ('"Flight view"', "Ready to link", "Waiting for Liftoff", "DrawLink("):
            self.assertNotIn(token, home)
        self.assertIn("_cam.clearFlags = _clear; _cam.backgroundColor = _bg; _cam.nearClipPlane = _near; _cam.farClipPlane = _far; _cam.fieldOfView = _fov;", home)
        self.assertIn("Destroy(go.GetComponent<Collider>());", home)
        self.assertNotIn("Debug.Log", home)
        settings = (scripts / "ViewerSettings.cs").read_text()
        self.assertIn("KeyPrompt.Active || HomeMenu.Typing", settings)
        for name, gate in (("WorldStream.cs", "if (HomeMenu.Open) { GroundReady = MainGroundReady = false;"),
                           ("WorldTiles.cs", "if (HomeMenu.Open) return;"),
                           ("FlightCamera.cs", "if (HomeMenu.Open) return;"),
                           ("PlaceController.cs", "HomeMenu.Open = false;")):
            self.assertIn(gate, (scripts / name).read_text(), name)
        # H and Esc must not collide with the configurable flight keys.
        defaults = re.findall(r"KeyCode\.(\w+)", settings[:settings.index("public static string Label")])
        self.assertNotIn("H", defaults); self.assertNotIn("Escape", defaults)
        readme = (REPO / "README.md").read_text()
        self.assertIn("Add a place from the Home screen", readme)
        self.assertNotIn("F" + "2", readme)
        place = (scripts / "PlaceController.cs").read_text()
        self.assertNotIn("KeyCode.F" + "2", place)
        self.assertNotIn("Places / " + "Search", place)
        self.assertNotIn("F" + "2", place)

    @staticmethod
    def _home_arrange(w, h, banner, settings_open, picker=False):
        """Python mirror of HomeMenu.Arrange and the Home shortcut placement."""
        clamp = lambda v, lo, hi: max(lo, min(hi, v))
        wide = w >= 640
        margin, y = (24.0 if wide else 16.0), 12.0
        bar = (margin, y, max(0.0, w - 2 * margin), 52.0)
        y += 60
        out = {"bar": bar, "globe": 0.5}
        if banner:
            out["banner"] = (margin, y, bar[2], 44.0)
            y += 52.0
        footer = (margin, max(y, h - 30), bar[2], 22.0)
        bottom = max(y, footer[1] - 8)
        body = bottom - y
        out["footer"] = footer
        side_w = clamp(w * 0.26, 272, 340) if wide else bar[2]
        hotkeys_h = 180 if wide and side_w < 300 else 104
        settings_h = 0 if picker else (236 if settings_open else 48)
        if wide:
            left_w = w - 2 * margin - 16 - side_w
            places_w = left_w if picker else min(clamp(w * 0.42, 340, 600), left_w)
            out["places"] = (margin, y, places_w, body)
            out["side"] = (w - margin - side_w, y, side_w, body)
            if out["side"][0] - (margin + places_w) >= 300:
                out["globe"] = (margin + places_w + out["side"][0]) * 0.5 / w
        else:
            side_h = min((0 if picker else settings_h + 9) + hotkeys_h, body * 0.6, max(0, body - 16 - 36 - 143))
            out["side"] = (margin, bottom - side_h, side_w, side_h)
            out["places"] = (margin, y, bar[2], max(0.0, out["side"][1] - 16 - y))
        sx, sy, sw, sh = out["side"]
        if not picker:
            hotkeys_h = min(hotkeys_h, max(0, sh - 48 - 9))
            settings_h = min(settings_h, max(48, sh - hotkeys_h - 9))
            out["settings"] = (sx, sy + sh - hotkeys_h - 9 - settings_h, sw, settings_h)
        out["hotkeys"] = (sx, sy + sh - hotkeys_h, sw, hotkeys_h)
        return out

    def test_home_layout_never_overlaps_and_keeps_settings_on_screen(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        for line in ("float m = w < 640f ? 16f : 24f, y = 12f;", "float sideW = Mathf.Clamp(w * 0.26f, 272f, 340f);",
                     "internal const float SettingsClosedH = 48f, SettingsOpenH = 236f;",
                     "CardH = 92f", "Row = CardH + 8f;", "HotkeysHeight = 180f, HotkeysCompactHeight = 104f;",
                     "l.Wide = w >= 640f;", "float header = 36f;", "bool stackSort = sortW < 156f;",
                     "float sideLimit = Mathf.Min(body * 0.6f, Mathf.Max(0f, body - Gap - 36f - (Row - 4f)));",
                     "if (l.Side.x - l.Places.xMax >= 300f) l.GlobeX", "proj[0, 2] = -_globeShift;"):
            self.assertIn(line, home)

        def overlap(a, b):
            return a[0] < b[0] + b[2] and b[0] < a[0] + a[2] and a[1] < b[1] + b[3] and b[1] < a[1] + a[3]

        for w in (360, 480, 600, 639, 640, 700, 900, 1200, 1600, 2560, 3840):
            for h in (520, 600, 890, 1440, 2160):
                for banner in (False, True):
                    for settings_open, picker in ((False, False), (True, False), (False, True)):
                        with self.subTest(w=w, h=h, banner=banner, settings=settings_open, picker=picker):
                            layout = self._home_arrange(w, h, banner, settings_open, picker)
                            rects = [r for name, r in layout.items() if name not in ("side", "globe")]
                            for i, (x, y, rw, rh) in enumerate(rects):
                                self.assertTrue(rw >= 0 and rh >= 0 and x >= 0 and y >= 0 and x + rw <= w + 0.01 and y + rh <= h + 0.01)
                                for other in rects[i + 1:]:
                                    self.assertFalse(overlap((x, y, rw, rh), other))
                            places = layout["places"]
                            if picker:
                                inner_width, inner_height = places[2] - 24, places[3] - 24
                                map_height = inner_height - (70 + 60 if inner_width < 620 else 42 + 52)
                                self.assertGreaterEqual(map_height, 75)
                            else:
                                self.assertGreaterEqual(layout["settings"][3], 48)
                                header_h = 74 if places[2] - 122 - 16 < 156 else 36
                                self.assertGreaterEqual(places[3] - header_h, 143)
                            self.assertTrue(0.5 <= layout["globe"] < 1.0)
        for settings_open in (False, True):
            # Default tour window at the scale selected by ViewerUi.AutoScale.
            scale = 720 / 760
            tour = self._home_arrange(1280 / scale, 720 / scale, False, settings_open)
            settings, hotkeys = tour["settings"], tour["hotkeys"]
            self.assertEqual(9, hotkeys[1] - (settings[1] + settings[3]))
            if settings_open:
                self.assertGreaterEqual(settings[3] - 48 - 6, 174)
        layout = self._home_arrange(700, 520, False, False)
        self.assertEqual((24.0, 340.0), (layout["places"][0], layout["places"][2]))
        self.assertEqual(0.5, layout["globe"])
        self.assertAlmostEqual((624 + 1236) / 2 / 1600, self._home_arrange(1600, 900, False, False)["globe"])

    def test_home_cards_split_labels_and_show_snapshot_badges(self):
        import re as _re
        home = (REPO / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        pattern = r"^\s*-?\d+(\.\d+)?\s*,\s*-?\d+(\.\d+)?\s*$"
        self.assertIn('@"' + pattern + '"', home)
        def split(label):   # mirror of HomeMenu.SplitLabel
            if _re.match(pattern, label): return "Dropped pin", "Not named yet"
            c = label.find(",")
            return (label.strip(), "") if c < 0 else (label[:c].strip(), label[c + 1:].strip())
        self.assertEqual(("Nashville", "Tennessee, USA"), split("Nashville, Tennessee, USA"))
        self.assertEqual(("Reykjavik Iceland", ""), split("Reykjavik Iceland"))
        self.assertEqual(("Dropped pin", "Not named yet"), split("36.162700, -86.781600"))
        self.assertEqual(("Dropped pin", "Not named yet"), split("51.5,-0.12"))
        self.assertEqual(("Giza Governorate", "Egypt"), split("Giza Governorate, Egypt"))
        refresh = home[home.index("private void RefreshCards()"):home.index("private void RefreshPauseText()")]
        self.assertIn("p.RecentLabel(i)", refresh)
        for axis in ("Lat", "Lon"):
            self.assertIn(f'p.Recent{axis}(i).ToString("0.0000", CultureInfo.InvariantCulture)', refresh)
        self.assertIn("Visited(p.RecentVisited(i), now)", refresh)
        visited = home.split("private static string Visited(", 1)[1].split("// ---------- globe", 1)[0]
        self.assertIn('if (d < 60) return "visited just now";', visited)
        for unit, divisor in (("minute", 60), ("hour", 3600), ("day", 86400)):
            self.assertIn(f'VisitAge(d / {divisor}, "{unit}")', visited)
        self.assertIn('count == 1 ? "" : "s"', visited)
        self.assertIn("ResearchTileCacheHost.BuildPlaceCacheInfo(", refresh)
        self.assertIn("ResearchTileCacheHost.BuildPlaceCacheInfo(", home.split("private void RefreshCacheSizes()", 1)[1].split("\n        }", 1)[0])
        self.assertEqual(1, home.count("p.RemoveRecent(recentIndex, true)"))
        self.assertIn('"Remove place & delete cached tiles?"', home)
        self.assertIn('"Remove"', home)
        self.assertIn('"Keep"', home)
        cleared = home.split("private void OnPlaceCacheCleared()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("Interlocked.Exchange(ref _cacheClearedPending, 1);", cleared)
        update = home.split("private void Update()", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(update, r"if \(Interlocked\.Exchange\(ref _cacheClearedPending, 0\) != 0\)\s*\{\s*"
                         r"ResearchTileCacheHost\.RequestDiskRefresh\(\);\s*RequestStats\(\);")
        opened = home.split("private void OnOpened()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("ResearchTileCacheHost.RequestDiskRefresh();", opened)
        upd = home[home.index("private void Update()"):home.index("private static void Load(")]
        self.assertRegex(upd, r"bool builderHandlesEscape = !Open && !Paused && race && race\.IsBuilderActive;\s*"
                              r"if \(!builderHandlesEscape\)\s*\{\s*if \(!Open\) SetPaused\(!Paused\);\s*"
                              r"else if \(_picker\) ClosePicker\(\);\s*else if \(_moonPanel\) CloseMoonPanel\(\);\s*"
                              r"else if \(_confirmRemove >= 0\) _confirmRemove = -1;")
        # Fly starts immediately, while clicking the card body opens its place preview.
        card = home[home.index("private bool DrawCard("):home.index("private bool DrawMoonCard(")]
        fallback = card.rindex("GUI.Button(card, GUIContent.none, GUIStyle.none)")
        for token in ("p.ToggleFavorite(recentIndex)", "HomeSkin.Trash", 'UiControls.FlyNow(fly, selected)', "OpenPreview(recentIndex)"):
            self.assertIn(token, card)
        self.assertLess(card.index('UiControls.FlyNow(fly, selected)'), fallback)
        self.assertGreater(card.index("OpenPreview(recentIndex)"), fallback)
        self.assertIn('"home.place.0.fly"', card)
        self.assertIn('"home.place.0.row"', card)
        self.assertIn("p.RecentFavorite(i)", card)
        self.assertIn("HomeSkin.StarFilled", card)
        self.assertIn("HomeSkin.StarOutline", card)
        self.assertIn('"Cache", HomeSkin.CacheHeading', card)
        self.assertIn("info.StatusText", card)
        self.assertIn("info.SizeText", card)
        self.assertIn("info.State", card)
        self.assertIn("info.CanClear", card)
        self.assertIn("ResearchTileCacheHost.DeletePlaceCache(p.RecentLat(recentIndex), p.RecentLon(recentIndex), OnPlaceCacheCleared)", card)
        self.assertIn('TourControlId("home.place.", row, ".cache_clear")', card)
        self.assertIn("CardH = 92f", home)
        self.assertIn("Row = CardH + 8f", home)
        self.assertIn("Rect clear = new Rect(card.xMax - 40f, card.y + 44f, 30f, 30f);", card)
        self.assertIn("HomeSkin.Card.Draw(card, GUIContent.none, card.Contains(e.mousePosition), false, selected, false)", card)
        places = home.split("private void DrawPlaces(", 1)[1].split("\n        }", 1)[0]
        self.assertNotIn('"Places"', places)
        self.assertNotIn("HomeSkin.Count", places)
        self.assertNotIn("saved", places)
        self.assertLess(places.index('"+ Add place"'), places.index("UiTourRunner.BeginScrollView("))
        self.assertIn("i == n ? DrawMoonCard(i, card)", places)
        self.assertIn('GUI.Label(l.Footer, "↑↓ choose   Enter fly   Click place to preview", HomeSkin.Hint);', home)

    def test_ui_tour_is_opt_in_and_drives_the_existing_controls(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        meta = (self.scripts / "UiTourRunner.cs.meta").read_text()
        boot = (self.scripts / "ViewerBoot.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertRegex(meta, r"(?m)^guid: [0-9a-f]{32}$")
        for option in ('"-ui-tour"', '"-ui-tour="', '"-ui-tour-size"'):
            self.assertIn(option, runner)
        self.assertIn("CultureInfo.InvariantCulture", runner)
        self.assertRegex(runner, r"if \(_size\.x >= 3840 && _size\.y >= 2160\)\s*\{\s*"
                                 r"Screen\.SetResolution\(UnityEngine\.Display\.main\.systemWidth, "
                                 r"UnityEngine\.Display\.main\.systemHeight, FullScreenMode\.FullScreenWindow\);")
        self.assertIn("while (Screen.fullScreenMode != FullScreenMode.FullScreenWindow && Time.realtimeSinceStartup < deadline)", runner)
        self.assertIn("Screen.SetResolution(_size.x, _size.y, FullScreenMode.Windowed);", runner)
        for field, value in (("width", "Screen.width"), ("height", "Screen.height"),
                             ("fullScreenMode", "Screen.fullScreenMode.ToString()"), ("dpi", "Screen.dpi"),
                             ("cameraPixelWidth", "camera ? camera.pixelWidth : 0"),
                             ("cameraPixelHeight", "camera ? camera.pixelHeight : 0"),
                             ("cameraAllowHDR", "camera && camera.allowHDR")):
            self.assertIn(f"_report.{field} = {value};", runner)
        self.assertIn("UI tour display:", runner)
        self.assertLess(boot.index("UiTourRunner.Prepare()"), boot.index("ViewerKey.Load()"))
        self.assertLess(boot.index("host.AddComponent<KeyPrompt>()"), boot.index("UiTourRunner.TryAttach(host)"))
        self.assertIn("using (ViewerUi.Begin())\n            using (UiTourRunner.BeginGuiPass())", home)
        startup = runner.split('BeginStep("Home layout", "inspect");', 1)[1].split('CheckLayout(', 1)[0]
        self.assertIn('while (!KeyPrompt.Active && (!HomeMenu.Open || !_controls.ContainsKey("home.places.panel"))', startup)
        self.assertIn("Time.realtimeSinceStartup < deadline", startup)
        self.assertIn("yield return null", startup)

        for method, guard in (("BeginGuiPass", "return default;"), ("RecordControl", "return;"), ("RecordSegment", "return;")):
            body = runner.split(f" {method}(", 1)[1].split("{", 1)[1]
            self.assertRegex(body, rf"^\s*if \(!Active[^\n]+{re.escape(guard)}")
        self.assertIn("readonly struct GuiPassScope", runner)
        self.assertIn("readonly struct MouseInput", runner)
        self.assertIn("Queue<MouseInput>", runner)
        self.assertNotIn("new Event(", runner)
        self.assertNotIn("CopyFrom", runner)
        self.assertIn("_current.mousePosition = _savedPosition;", runner)
        self.assertNotRegex(runner, r"Event\.current\s*=(?!=)")
        self.assertNotRegex(runner, r"GUIUtility\.hotControl\s*=(?!=)")
        self.assertIn("_lastInjectedFrame != Time.frameCount", runner)
        for kind in ("MouseMove", "MouseDown", "MouseDrag", "MouseUp"):
            self.assertIn(f"Mouse(EventType.{kind},", runner)
        for token in ("ScreenCapture.CaptureScreenshot", '"report.json"', "ViewerKey.Mask(JsonUtility.ToJson(",
                      "Application.logMessageReceived +=", "Application.Quit(_report.passed ? 0 : 1)"):
            self.assertIn(token, runner)
        self.assertNotIn('"home.place.0.confirm_remove"', runner)

    def test_ui_tour_covers_preview_pause_and_race_builder(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        for control in ('"home.place.0.fly"', '"home.place.0.row"', '"preview.fly_now"', '"preview.map"',
                        '"preview.reset_pin"', '"preview.back"', '"preview.race."',
                        '"pause.drawer"', '"pause.hotkeys"',
                        '"pause.race_builder"', '"race.manager.new"', '"race.builder.exit"'):
            self.assertIn(control, runner + home)
        self.assertIn("PreviewHasPinOffsetForTour", runner)
        self.assertIn("PreviewOffsetMetersForTour", runner)
        self.assertIn("PreviewOpenForTour", runner)
        self.assertIn("PreviewHasPinOffsetForTour", home)
        self.assertIn('"03_home_place_preview.png"', runner)
        for capture in ("08b_race_manager.png", "08c_race_builder.png",
                        "09_flight_clouds_perf.png", "10_flight_clouds_sky.png"):
            self.assertIn(f'Capture("{capture}")', runner)
        self.assertIn('"08b_pause_graphics_debug.png"', runner)
        for filename in ("09_flight_clouds_perf.png", "10_flight_clouds_sky.png", "10b_overcast_clouds.png"):
            self.assertRegex(runner, rf'yield return CheckCloudFrames\(\);\s+VerifyMapStillSettled\("{re.escape(filename)}"\);'
                                     rf'\s+yield return Capture\("{re.escape(filename)}"\);')
        self.assertLess(runner.index("09_flight_clouds_perf.png"), runner.index("10_flight_clouds_sky.png"))
        cloud_setup = runner.split('BeginStep("Flight HUD and clouds", "inspect");', 1)[1].split(
            'Capture("09_flight_clouds_perf.png")', 1)[0]
        self.assertRegex(cloud_setup, r"TourSkyPitchOverride = 10f;\s+yield return WaitForMapFullyLoaded\(120f\);")
        self.assertRegex(runner, r"TourSkyPitchOverride = 27f;\s+yield return WaitForMapFullyLoaded\(15f\);")
        cloud_checks = runner.split("private IEnumerator CheckCloudFrames(", 1)[1].split("private static string ThumbnailFileState", 1)[0]
        self.assertIn("var skybox = RenderSettings.skybox;", cloud_checks)
        self.assertIn('Require(skybox && skybox.HasProperty("_CloudCoverage") && skybox.GetFloat("_CloudCoverage") > 0f,',
                      cloud_checks)
        self.assertIn("averageMs < 50f", cloud_checks)
        self.assertIn("yield return CheckCloudFrames();", cloud_setup)
        self.assertIn("camera.TourSkyPitchOverride = 27f;", runner)
        self.assertIn("finally", runner[runner.index("TourSkyPitchOverride"):runner.index("Earth cloud environment unavailable")])
        self.assertIn("TourSkyPitchOverride", (self.scripts / "FlightCamera.cs").read_text())
        self.assertIn('"Built Races"', home)
        self.assertIn("rowHeight = 54f", home)
        self.assertIn("headingHeight = 20f", home)
        self.assertIn("modeY += headingHeight;", home)
        self.assertIn("flyHeight = 36f", home)
        self.assertIn("modeY += flyHeight + gap", home)
        self.assertIn("row.y + 4f", home)
        self.assertIn("row.y + 25f", home)
        self.assertIn("const float raceBadgeWidth = 93f;", home)
        self.assertIn("Create Race", runner)
        self.assertIn("Return from Race Builder to Pause", runner)
        self.assertRegex(runner, r'Change\("Stop Race"[^\n]+\n\s+HomeMenu\.SetPaused\(true\);\n\s+yield return Change\("Open Race Builder after Stop"')
        for control in ("race.builder.start_race", "race.hud.restart", "preview.race.0.start"):
            self.assertIn(f'"{control}"', runner)
        race_checks = runner.split("private void CheckRaceControls(", 1)[1].split("private void CheckFlightHud(", 1)[0]
        self.assertIn("26f * ViewerUi.Scale", race_checks)
        self.assertIn("Intersect(controls[i].Value, controls[j].Value)", race_checks)
        self.assertIn("overlap.width <= 0.01f || overlap.height <= 0.01f", race_checks)
        for prefix in ("race.manager.", "race.builder."):
            self.assertIn(f'CheckRaceControls("{prefix}")', runner)
        self.assertIn('CheckSegments("race.builder.mode_toggle", 2);', runner)
        self.assertIn('Capture("10b_overcast_clouds.png")', runner)
        self.assertIn('env.SetSky(EnvironmentController.SkyPreset.Overcast)', runner)
        self.assertRegex(runner, r'SkyPreset\.Overcast\);\s+yield return WaitForMapFullyLoaded\(15f\);\s+'
                         r'yield return CheckCloudFrames\(\);\s+VerifyMapStillSettled\("10b_overcast_clouds\.png"\);')
        self.assertIn('"home.place.0.cache_clear"', runner)
        self.assertNotIn('"home.hotkeys.panel"', runner + home)

    def test_ui_tour_live_map_settlement(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        capture = runner.split("IEnumerator Capture(string filename)", 1)[1].split("\n        }", 1)[0]
        self.assertIn("float deadline = Time.realtimeSinceStartup + 8f;", capture)
        settle = runner.split("private const float RequiredStableSeconds", 1)[1].split("private IEnumerator CheckCloudFrames(", 1)[0]
        self.assertIn("RequiredStableSeconds = 2f;", runner)
        self.assertIn("state = new SettlementState(world, camera, _tileHashes.Count, sig);", settle)
        self.assertNotRegex(settle, r"99\.5f|LoadDoneAt")
        geometry, rest = settle.split("private string CheckSettlement(", 1)
        check, rest = rest.split("private IEnumerator WaitForMapFullyLoaded(", 1)
        wait, verify = rest.split("private void VerifyMapStillSettled(", 1)
        for token in ("ulong FnvOffset = 14695981039346656037UL", "(hash ^ (value & 255UL)) * 1099511628211UL",
                      "value >>= 8", "if (!tile.IsMain || !tile.Active) continue;", "bounds.center", "bounds.size",
                      "mesh.vertexCount", "mesh.GetIndexCount(0)", "Sig == other.Sig", "link.PortalTeleportPending",
                      "PortalPending => _portal.pending"):
            self.assertIn(token, geometry)
        self.assertRegex(geometry, r"_tileHashes\.Sort\(\);\s+ulong sig = FnvOffset;\s+"
                                   r"foreach \(ulong hash in _tileHashes\) sig = HashBytes\(sig, hash, 8\);")
        for condition in ("world.TilesCreatedLastSecond", "!world.Tileset || !world.Tileset.gameObject.activeInHierarchy ||",
                          "!world.Tileset.enabled || world.Tileset.suspendUpdate) return",
                          "progress = world.Tileset.ComputeLoadProgress();", "ulong sig = GeometrySignature(world);",
                          "if (!(world.LoadStartedAt >= 0f && world.FirstLocalGroundAt >= world.LoadStartedAt)) return",
                          "if (!world.DynamicLoadingFullRange) return",
                          "if (world.PlaceLoadPending || world.Releasing || world.SnapshotHoldingGround) return",
                          "if (state.PortalPending) return", "if (!(progress >= 100f)) return",
                          "if (createdLastSecond != 0) return", "int minActive = world.IsMoon ? 1 : 40;",
                          "if (state.MainActive < minActive || state.Active < minActive) return"):
            self.assertIn(condition, check)
        for token in ("reason = CheckSettlement(", "if (reason != null || !state.Matches(previous)) stableSince = -1f;",
                      "now - stableSince >= RequiredStableSeconds", "_lastSettledState = state;", "Require(settled,"):
            self.assertIn(token, wait)
        self.assertIn("reason = CheckSettlement(", verify)
        self.assertIn("reason == null && _lastSettledState.HasValue && state.Matches(_lastSettledState.Value)", verify)
        self.assertIn("Require(false,", verify)
        for stage in (wait, verify):
            self.assertIn("sig={6:X16}", stage)
            self.assertIn("state.Sig", stage)
        logs = re.findall(r"Debug\.Log\w*\((.*?)\);", settle, re.S)
        self.assertEqual(len(logs), 2)
        for log in logs:
            self.assertNotRegex(log, r"(?i)https?://|url|key|\.name\b|tileName")

    def test_ui_tour_syncs_mouse_in_the_controls_clip_scope(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        controls = (self.scripts / "UiControls.cs").read_text()
        picker = (self.scripts / "MapPicker.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertNotRegex(runner, r"GUIUtility\.(GUIToScreenPoint|ScreenToGUIPoint)")
        self.assertIn("(_activeWindowPos / ViewerUi.Scale) - _originOffset", runner)
        self.assertIn("e.delta = _activeWindowDelta / ViewerUi.Scale;", runner)
        self.assertIn("new Rect((localRect.position + _instance._originOffset) * scale, localRect.size * scale)", runner)
        self.assertIn("tour._originOffset = Vector2.zero;", runner)
        self.assertIn("tour._originStack.Clear();", runner)
        self.assertRegex(runner, r"PushSyntheticClip\(position, position.position - scrollPosition\)\) return scrollPosition;\s+Vector2 nextScroll = GUI\.BeginScrollView[^;]+;\s+PushOrigin\(position.position - nextScroll, nativePushed: true\);")
        self.assertRegex(runner, r"if \(PopOrigin\(\)\) GUI\.EndScrollView\(\);")
        self.assertRegex(runner, r"PushSyntheticClip\(position, position.position\)\) return;\s+GUI\.BeginGroup\(position\);\s+PushOrigin\(position.position, nativePushed: true\);")
        self.assertRegex(runner, r"if \(PopOrigin\(\)\) GUI\.EndGroup\(\);")
        self.assertRegex(runner, r"_originStack.Push\(\(_instance._originOffset, nativePushed, parentActive, prevType\)\);\s+_instance._originOffset \+= offset;")
        self.assertRegex(runner, r"var \(offset, nativePushed, parentActive, prevType\) = _instance._originStack.Pop\(\);\s+_instance._originOffset = offset;")
        for source in (home, picker):
            self.assertNotRegex(source, r"\bGUI\.(Begin|End)(ScrollView|Group)\(")
        for method, call in (("BeginGuiPass", "tour.SyncSyntheticMouse();"),
                             ("RecordControl", "_instance.SyncSyntheticMouse();"),
                             ("RecordSegment", "RecordControl(id, localRect);")):
            body = runner.split(f" {method}(", 1)[1].split("\n        }", 1)[0]
            self.assertIn(call, body)
        self.assertRegex(controls, r"RecordSegment\(idPrefix, i, item\);\s+if \(GUI\.Button\(item,")
        self.assertIn('RecordControl("picker.cancel", cancel);', picker)
        self.assertIn('PickerLayerIds = { "picker.satellite", "picker.map" }', picker)
        self.assertIn("DrawLayers(new Rect(layerX, y, bw * 2f + 6f, toolbarH), PickerLayerIds);", picker)
        self.assertRegex(controls, r"RecordControl\(tourId, rect\);\s+if \(GUI\.enabled && GUIUtility\.hotControl")

    def test_ui_tour_scopes_synthetic_mouse_clipping_and_preserves_used(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        begin, pop = (runner.rsplit(f" {method}(", 1)[-1].split("\n        }", 1)[0]
                      for method in ("PushSyntheticClip", "PopOrigin"))
        self.assertIn("!_instance._inSyntheticPass) return false;", begin)
        self.assertIn("parentActive = prevType == _instance._activeEventType;", begin)
        self.assertIn("position.Contains(_instance.CurrentLocalMouse())", begin)
        self.assertIn("GUIUtility.hotControl != 0", begin)
        for event in ("MouseDrag", "MouseUp"):
            self.assertIn(f"_instance._activeEventType == EventType.{event}", begin)
        self.assertRegex(begin, r"PushOrigin\(offset, nativePushed: false, parentActive: parentActive, prevType: prevType\);\s+if \(!allowInside && parentActive\)\s+current.type = EventType.Ignore;\s+_instance.SyncSyntheticMouse\(\);")
        self.assertRegex(pop, r"if \(nativePushed\) return true;\s+_instance.SyncSyntheticMouse\(\);")
        self.assertRegex(pop, r"if \(parentActive && current != null && current.type == EventType.Ignore\)\s+current.type = prevType;")

    def test_ui_tour_settings_center_round_trips_at_fractional_scale(self):
        viewport = (1001.11, 464, 312, 162)
        local_rect = (0, 26, 61.43, 32)
        scale = 0.9473684
        for scroll_y in (0, 20):
            with self.subTest(scroll_y=scroll_y):
                origin = (viewport[0], viewport[1] - scroll_y)
                center = tuple(local_rect[i] + local_rect[i + 2] / 2 for i in range(2))
                window_mouse = tuple((origin[i] + center[i]) * scale for i in range(2))
                local_mouse = tuple(window_mouse[i] / scale - origin[i] for i in range(2))
                for axis, expected in enumerate((30.715, 42)):
                    self.assertAlmostEqual(local_mouse[axis], expected)
                    self.assertLessEqual(viewport[axis] * scale, window_mouse[axis])
                    self.assertLess(window_mouse[axis], (viewport[axis] + viewport[axis + 2]) * scale)

    def test_ui_tour_suppresses_config_recent_and_cache_writes(self):
        key = (self.scripts / "ViewerKey.cs").read_text()
        places = (self.scripts / "PlaceController.cs").read_text()
        cache = (self.scripts / "ResearchTileCache.cs").read_text()
        courses = (self.scripts / "RaceCourse.cs").read_text()
        for source, method in ((key, "SaveConfig"), (places, "SaveRecent")):
            body = source.split(f"bool {method}()", 1)[1]
            self.assertRegex(body, r"^\s*\{\s*if \(UiTourRunner.SuppressDiskWrites\) return true;")
        self.assertRegex(places, r"if \(!UiTourRunner.SuppressDiskWrites\).*File.WriteAllText\(RecentPath")
        for method in ("DeletePlaceCache", "OpenCacheFolder"):
            self.assertRegex(cache, rf"if \(!UiTourRunner.SuppressDiskWrites\) ResearchTileCache\.{method}\(")
        save_place = courses.split("public static bool SavePlace(", 1)[1].split("public static bool Save(", 1)[0]
        delete = courses.split("public static bool Delete(", 1)[1].split("public static bool Exists(", 1)[0]
        self.assertIn("if (UiTourRunner.SuppressDiskWrites) return true;", save_place)
        self.assertIn("if (UiTourRunner.SuppressDiskWrites) return true;", delete)
        self.assertIn("File.Replace(temp, path, null)", save_place)
        self.assertIn("if (temp != null)", save_place)
        self.assertIn("try { File.Delete(temp); }", save_place)

    def test_home_skin_is_built_once_and_drawing_does_not_allocate(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        skin = (scripts / "HomeSkin.cs").read_text()
        home = (scripts / "HomeMenu.cs").read_text()
        self.assertTrue((scripts / "HomeSkin.cs.meta").is_file())
        self.assertNotIn("Debug.Log", skin)
        ensure = skin[skin.index("internal static void Ensure()"):skin.index("private static Font OsFont")]
        self.assertLess(ensure.index("if (Skin != null) return;"), ensure.index("OsFont("))
        # Fill/Brackets/Reticle only draw cached textures.
        for token in ("new Texture2D", "new GUIStyle", "Round(", "CreateDynamicFontFromOSFont"):
            self.assertNotIn(token, skin[skin.index("internal static void Fill("):], token)
        self.assertIn("Font.GetOSInstalledFontNames()", skin)
        self.assertNotIn("new GUIStyle(GUI.skin", skin)
        self.assertNotIn("Instantiate(GUI.skin)", skin)
        drawing = home[home.index("private void OnGUI()"):]
        blocked = ("new GUIStyle", "new Texture2D", "new GUIContent", "Instantiate", "string.Format", "ToString(", "TryGetPlaceStats", "Debug.Log")
        for token in blocked:
            self.assertNotIn(token, drawing, token)
        self.assertNotIn('$"', drawing)
        self.assertIn("if (_moonBadgeW < 0f) { Measure.text = _moonBadge;", drawing)
        self.assertIn("GUI.skin = HomeSkin.Skin;", drawing)
        flight = drawing[:drawing.index("GUI.skin = HomeSkin.Skin;")]
        self.assertNotIn('"Home  H"', home)
        self.assertRegex(flight, r"if \(!Open\)\s*\{\s*if \(Paused\) DrawPause\(w, h\);"
                                 r"\s*else DrawFlightGraphicsDebug\(w, h\);\s*return;")

    def test_ui_controls_use_cached_procedural_assets(self):
        controls = (self.scripts / "UiControls.cs").read_text()
        skin = (self.scripts / "HomeSkin.cs").read_text()
        meta = self.scripts / "UiControls.cs.meta"
        self.assertRegex(meta.read_text(), r"(?m)^guid: [0-9a-f]{32}$")
        self.assertIn("HideFlags.HideAndDontSave", skin)
        for icon in ("Trash", "StarFilled", "StarOutline", "Close", "Chevron", "Plus", "Folder"):
            self.assertRegex(skin, rf"\b{icon} = ")
        for control in ("ToggleRow", "Segmented", "Slider", "Primary", "Secondary", "Danger", "IconButton",
                        "DangerIconButton", "SectionCard", "InsetCard", "Kbd"):
            self.assertRegex(controls, rf"internal static \w+ {control}\(")
        self.assertIn("GUIUtility.GetControlID(FocusType.Passive", controls)
        for token in ("EventType.MouseDown", "EventType.MouseDrag", "EventType.MouseUp",
                      "GUIUtility.hotControl = id;", "GUIUtility.hotControl = 0;"):
            self.assertIn(token, controls)
        self.assertIn("static readonly GUIContent[] Notches", controls)
        self.assertEqual(["Off", "Low", "Medium", "High"], re.findall(r'new GUIContent\("(\w+)"\)', controls))
        draw = controls[controls.index("internal static bool ToggleRow("):]
        if "private static GUIStyle Label(" in draw:
            draw = draw.split("private static GUIStyle Label(", 1)[0]
        self.assertNotRegex(draw, r'new (?:GUIStyle|Texture2D|GUIContent)\b|Round\(|Instantiate|ToString\(|string\.Format|TryGetPlaceStats|Debug\.Log|\$"')
        self.assertNotRegex(controls, r"\bF(?:3|4|6|7)\b")

    def test_segmented_control_records_equal_clickable_segments_for_named_usages(self):
        controls = (self.scripts / "UiControls.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        race = (self.scripts / "RaceHud.cs").read_text()
        segmented = controls.split("internal static int Segmented(", 2)[2].split("internal static float Slider(", 1)[0]
        for token in ("options == null || options.Length == 0", "float segmentWidth = rect.width / options.Length;",
                      "rect.x + segmentWidth * (i + 1)",
                      "i + 1 == options.Length ? rect.xMax", "ids[i]", "RecordSegment(idPrefix, i, item)",
                      "GUI.Button(item, Content, style)", "clicked = true", "selected = i"):
            self.assertIn(token, segmented)
        self.assertIn('PauseTabIds = { "pause.tab.flight", "pause.tab.environment" }', home)
        for name in ("pause.detail", "pause.env.time", "pause.env.sky", "home.settings.detail"):
            self.assertIn(f'"{name}"', home)
        self.assertIn('PickerLayerIds = { "picker.satellite", "picker.map" }', (self.scripts / "MapPicker.cs").read_text())
        self.assertIn('"race.builder.mode_toggle"', race)
        for count in range(2, 8):
            segment_width = 101 / count
            ends = [segment_width * i for i in range(count)] + [101]
            for left, right in zip(ends, ends[1:]):
                self.assertAlmostEqual(segment_width, right - left)

    def test_viewer_shutdown_disposes_tilesets_before_stopping_proxy(self):
        boot = (self.scripts / "ViewerBoot.cs").read_text()
        shutdown = boot.split("internal static void Shutdown()", 1)[1].split("private static void RunShutdownPhase", 1)[0]
        phases = ('RunShutdownPhase("home_ui"', "PlaceController.Instance.Shutdown()", "Link.Instance.Shutdown()",
                  "WorldTiles.Instance.Shutdown()", "ResearchTileCacheHost.Stop(quitting: true)",
                  "EnvironmentController.Instance.Shutdown()")
        self.assertEqual(sorted(shutdown.index(phase) for phase in phases),
                         [shutdown.index(phase) for phase in phases])
        self.assertIn("Application.quitting += Shutdown", boot)
        self.assertIn('ViewerDiagnostics shutdown phase={phase}', boot)
        world = (self.scripts / "WorldTiles.cs").read_text()
        self.assertIn('DisposeTileset(_snapshot, "snapshot_tileset");', world)
        self.assertIn('DisposeTileset(Tileset, "main_tileset");', world)
        self.assertIn("tileset.Dispose();", world)
        self.assertIn("req.Abort();", (self.scripts / "PlaceController.cs").read_text())
        self.assertIn("endpoint.Dispose();", (self.scripts / "Link.cs").read_text())
        home = (self.scripts / "HomeMenu.cs").read_text()
        home_stop = home.split("internal void Shutdown()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(home_stop.index("StopAllCoroutines();"), home_stop.index("_map?.Shutdown();"))
        self.assertIn("_previewMap?.Shutdown();", home_stop)
        picker = (self.scripts / "MapPicker.cs").read_text()
        picker_stop = picker.split("internal void Shutdown()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(picker_stop.index("Close();"), picker_stop.index("request.Dispose();"))
        cancel = picker.split("private void CancelMapRequests()", 1)[1].split("\n        }", 1)[0]
        self.assertIn("request.Abort();", cancel)
        self.assertNotIn("_requests.Clear();", cancel)
        diagnostics = picker.split("private void LogDiagnostics(", 1)[1].split("\n        }", 1)[0]
        self.assertLess(diagnostics.index("if (_shutdown || ViewerBoot.IsQuitting) return;"),
                        diagnostics.index("ViewerDiagnostics map_picker"))

    def test_map_picker_satellite_never_falls_back_to_osm_and_isolates_tile_layers(self):
        picker = (self.scripts / "MapPicker.cs").read_text()
        source = picker.split("private int Source =>", 1)[1].split(";", 1)[0]
        self.assertRegex(source, r"_satellite\s*\?\s*SrcSatellite\s*:")
        self.assertRegex(source, r"_satellite \? SrcSatellite : _googleOff \|\| ViewerKey\.Key\.Length == 0 \? SrcOsm")
        self.assertIn("src == SrcSatellite && (_googleOff || ViewerKey.Key.Length == 0)", picker)
        self.assertIn("if (src == SrcSatellite && (_googleOff || ViewerKey.Key.Length == 0)) return;", picker)
        self.assertIn("LayerLabels = { \"Satellite\", \"Map\" }", picker)
        self.assertIn("PickerLayerIds", picker)
        self.assertIn("Key(src,", picker)
        self.assertIn("private static long Key(int src, int z, int x, int y)", picker)

    def test_procedural_icon_geometry_has_a_five_point_star_and_closed_shapes(self):
        import math

        skin = (self.scripts / "HomeSkin.cs").read_text()
        self.assertIn("UiControls.Initialize();", skin)
        self.assertEqual(2, skin.count("for (int sy = 0; sy < 2; sy++)"))
        self.assertEqual(2, skin.count("for (int sx = 0; sx < 2; sx++)"))
        self.assertIn("-StarPolygon(x / 0.72f, y / 0.72f) * 0.72f", skin)
        self.assertRegex(skin, r"float angle = Mathf.PI \* 0.5f - i \* Mathf.PI / 5f;")
        shapes = skin.split("private static float IconDistance", 1)[1].split("private static float StarPolygon", 1)[0]
        for match in re.findall(r"\bPolygon\(([^)]+)\)", shapes):
            self.assertEqual(10, len(match.split(",")))

        vertices = []
        for i in range(10):
            angle = math.pi * 0.5 - i * math.pi / 5
            radius = 0.72 if i % 2 == 0 else 0.31
            vertices.append((math.cos(angle) * radius, math.sin(angle) * radius))

        def inside(x, y, scale=1):
            x, y = x / scale, y / scale
            return sum((y0 > y) != (y1 > y) and x < (x1 - x0) * (y - y0) / (y1 - y0) + x0
                       for (x0, y0), (x1, y1) in zip(vertices, vertices[1:] + vertices[:1])) % 2 == 1

        self.assertTrue(inside(0, 0))
        self.assertTrue(inside(0, 0, 0.72))  # The center is cut out of the outline.
        for i in range(10):
            x, y = vertices[i]
            radius = math.hypot(x, y)
            sample_x, sample_y = x / radius * 0.6, y / radius * 0.6
            self.assertEqual(i % 2 == 0, inside(sample_x, sample_y))
            self.assertFalse(inside(sample_x, sample_y, 0.72))

    def test_build_viewer_references_declared_names(self):
        build = (REPO / "src/GoogleEarthViewer/Assets/Editor/BuildViewer.cs").read_text()
        declared = set(re.findall(r"const string (\w+)", build))
        used = set(re.findall(r"Path\.(?:GetFullPath|Combine)\((\w+)", build))
        self.assertLessEqual(used, declared, "Editor script uses an undeclared output-directory constant")
        # Not a Unity 2022.3 editor type; the arch is set through EditorUserBuildSettings instead.
        self.assertNotIn("StandaloneArchitecture", build)
        self.assertIn('SetPlatformSettings(mac, "Architecture", architecture)', build)
        self.assertIn('requestedArchitecture == "arm64" ? "ARM64"', build)
        self.assertIn('requestedArchitecture == "x86_64" ? "x64"', build)

    def test_all_viewer_assets_have_unique_meta_guids(self):
        shared = REPO / "src/LiftoffPassthru/Shared"
        assets = REPO / "src/GoogleEarthViewer/Assets"
        for directory, pattern in ((shared, "*.cs"), (assets, "*.cs"), (assets, "*.shader")):
            for source in directory.rglob(pattern):
                self.assertTrue(source.with_name(source.name + ".meta").is_file(), f"{source} has no .meta")
        for meta in shared.glob("*.meta"):
            self.assertTrue(meta.with_suffix("").exists(), f"orphan {meta.name}")
        guids = {}
        ignored = {"Library", "Build", "Temp", "Logs", "obj", "bin", "UserSettings"}
        for root, dirs, files in os.walk(REPO / "src"):
            dirs[:] = [d for d in dirs if d not in ignored]
            for name in files:
                if not name.endswith(".meta"):
                    continue
                meta = pathlib.Path(root) / name
                m = re.search(r"^guid: ([0-9a-f]{32})$", meta.read_text(), re.M)
                self.assertIsNotNone(m, meta)
                self.assertNotIn(m.group(1), guids, f"{meta} reuses GUID of {guids.get(m.group(1))}")
                guids[m.group(1)] = meta

    def test_game_path_defaults_tolerate_missing_trailing_slash(self):
        project = (REPO / "src/LiftoffPassthru/LiftoffSide/LiftoffSide.csproj").read_text()
        self.assertIn("EnsureTrailingSlash('$(LiftoffDir)')", project)
        self.assertEqual([], re.findall(r"\$\(LiftoffDir\)\w", project), "concatenate onto LiftoffRoot, not LiftoffDir")

    def test_snapshot_handoff_requires_listed_ground_delivery_and_quiet_retry_state(self):
        source = (REPO / "src/GoogleEarthViewer/Assets/Scripts/WorldStream.cs").read_text()
        ground = source[source.index("private bool ComputeGroundReady"):source.index("private void AddTilesNear")]
        self.assertIn("!_listedPrimitives.Contains(groundTile.MeshFilter.GetInstanceID()) || !_listed.Contains(groundKey)", ground)
        self.assertIn("!GroundMeshQuiet(groundKey, Time.unscaledTime)", ground)
        self.assertIn("_meshSent.Contains(key) && !_queued.Contains(key)", source)
        self.assertIn("now - requested > RequestQuiet", source)
        self.assertIn("ResetObjectFrame();", source)
        # Predicate truth table for the production conditions; independent model, not C# execution.
        ready = lambda collider, listed, sent, queued, quiet: collider and listed and sent and not queued and quiet
        self.assertFalse(ready(False, True, True, False, True))  # hit collider omitted from completed frame
        self.assertFalse(ready(True, False, True, False, True))  # empty/unlisted mesh set
        self.assertFalse(ready(True, True, False, False, True))  # delayed mesh delivery
        self.assertFalse(ready(True, True, True, True, True))   # retry pending
        self.assertFalse(ready(True, True, True, False, False)) # retry not yet quiet
        self.assertTrue(ready(True, True, True, False, True))

    def test_pause_preserves_camera_pose_and_fpv_culling(self):
        scripts = REPO / "src/GoogleEarthViewer/Assets/Scripts"
        camera = (scripts / "FlightCamera.cs").read_text()
        proxy = (scripts / "DroneProxy.cs").read_text()
        home = (scripts / "HomeMenu.cs").read_text()

        # FlightCamera keeps FPV camera pose across Pause and Esc-resume, and never falls into Overview/Pilot's spot while paused.
        self.assertIn("private bool _pausedWithGoggles;", camera)
        self.assertIn(
            "internal bool UseFpvCamera => GogglesOn || (_pausedWithGoggles && !HomeMenu.Open && (HomeMenu.Paused || AutoGogglesPending) && Link.Instance && Link.Instance.LinkRequested);",
            camera,
        )
        try_on = camera.split("private void TryGogglesOn(Link link)", 1)[1].split("\n        }", 1)[0]
        self.assertIn("_pausedWithGoggles = false;", try_on)
        goggles_off = camera.split("internal void GogglesOff()", 1)[1].split("\n        }", 1)[0]
        self.assertLess(goggles_off.index("_pausedWithGoggles = HomeMenu.Paused;"), goggles_off.index("GogglesOn = false;"))

        late = camera.split("private void LateUpdate()", 1)[1].split("private void LogInitialCamera()", 1)[0]
        pause_guard = late.index("if (HomeMenu.Paused) return;")
        self.assertLess(late.index("ApplyProxy(sampled, pose, HomeMenu.Paused || waitForGoggles)"), pause_guard)
        self.assertLess(pause_guard, late.index("_cam.transform.SetPositionAndRotation"))
        self.assertIn("pose.Time < _gogglesRequestedAt", late)
        self.assertIn("(pose.Flags & Wire.FlagGoggles) == 0", late)
        self.assertLess(try_on.index("_gogglesRequestedAt = Wire.Now();"), try_on.index("link.SendGoggles(true);"))
        self.assertIn("if (sampled && !waitForGoggles)", late)
        self.assertIn("if (HomeMenu.Open || !AutoGogglesPending || !link || !link.LinkRequested)", late)
        self.assertIn("_cam.transform.SetPositionAndRotation(_lastFpvCamPos, _lastFpvCamRot);", late)
        self.assertIn("_cam.fieldOfView = _lastFpvFov;", late)
        self.assertIn("_cam.nearClipPlane = _lastFpvNear;", late)
        link = (scripts / "Link.cs").read_text()
        apply = link.split("internal void ApplyProxy(", 1)[1].split("// ---------- actions", 1)[0]
        self.assertIn("if (!hold)\n                    Proxy.Apply(pose.Pos, pose.Rot, pose, Time.deltaTime);", apply)
        self.assertIn("Proxy.SetVisible(!hold || Proxy.HasAppliedPose);", apply)

        # Culling uses the retained camera pose while the flight is paused or waiting for acknowledgement.
        proxy_late = proxy.split("private void LateUpdate()", 1)[1].split("private void ResetNode", 1)[0]
        self.assertIn("camera.UseFpvCamera && !camera.IsExternalLiftoffCamera", proxy_late)
        self.assertIn("camera.HasGogglesPose", proxy_late)
        self.assertNotIn("camera.GogglesOn", proxy_late)
        self.assertIn("camera.IntersectsGoggles", proxy)

        # HomeMenu.SetPaused sets Paused before GogglesOff so FlightCamera recognizes a pause-induced goggles-off.
        set_paused = home.split("static void SetPaused(bool pause)", 1)[1].split("\n        }", 1)[0]
        self.assertLess(set_paused.index("Paused = pause;"), set_paused.index("camera?.GogglesOff();"))
        self.assertIn("FlightCamera.RequestAutoGoggles();", set_paused)

        # State-machine mirror verifying camera mode and FPV culling across pause, resume, and manual goggles toggle.
        def step(goggles, paused_with_goggles, home_open, paused, auto_goggles, linked, has_pose=True):
            if home_open or (not paused and not auto_goggles) or not linked:
                paused_with_goggles = False
            use_fpv = goggles or (paused_with_goggles and not home_open and (paused or auto_goggles) and linked)
            if home_open:
                return "home", use_fpv
            if use_fpv and has_pose:
                return "fpv", use_fpv
            if paused:
                return "hold", use_fpv
            if not linked:
                return "overview", use_fpv
            return "pilot_spot", use_fpv

        self.assertEqual(("fpv", True), step(True, False, False, False, False, True))            # active FPV flight
        self.assertEqual(("fpv", True), step(False, True, False, True, False, True))            # paused from FPV
        self.assertEqual(("fpv", True), step(False, True, False, False, True, True))            # Esc-resume transition frame
        self.assertEqual(("hold", False), step(False, False, False, True, False, True))         # paused from Pilot's spot
        self.assertEqual(("hold", False), step(False, False, False, True, False, False))        # paused from Overview
        self.assertEqual(("hold", False), step(False, True, False, True, False, False))         # link lost while paused
        self.assertEqual(("hold", True), step(False, True, False, True, False, True, False))    # pose unavailable while paused
        self.assertEqual(("pilot_spot", False), step(False, False, False, False, False, True))  # manual G goggles-off
        self.assertEqual(("overview", False), step(False, False, False, False, False, False))   # unlinked overview
        self.assertEqual(("home", False), step(False, True, True, False, False, False))         # Pause -> Home

        # A rapid Esc-resume still sees flagged poses buffered before the request.
        request = 10.0
        can_resume = lambda timestamp, flag: timestamp >= request and flag
        self.assertFalse(can_resume(request - .01, True))
        self.assertFalse(can_resume(request + .01, False))
        self.assertTrue(can_resume(request + .02, True))
        wire = (REPO / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        self.assertIn("w.Write(Now());", wire)
        self.assertIn("s.Time = time;", link)
        self.assertIn("to.Time = from.Time;", link)
        self.assertRegex(camera, r'if \(!link.Linked\) Debug.LogWarning\("Link to Liftoff lost"\);\s+GogglesOff\(\);')

    def test_camera_mount_hysteresis_and_single_render_snapshot(self):
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        late_bridge = bridge.split("private void LateUpdate()", 1)[1].split("// ---------- drone", 1)[0]
        self.assertIn("CaptureCamera(root);", late_bridge)
        self.assertIn("if (_externalCam) SendPose();", late_bridge)
        self.assertIn("if (_body && _model != null && !_externalCam) SendPose();", bridge)
        capture = bridge.split("private void CaptureCamera(", 1)[1].split("// Test hook", 1)[0]
        self.assertIn("var relativePosition = inverse * (cam.transform.position - root.position);", capture)
        self.assertIn("bool exact = parented || (close && still);", capture)
        self.assertIn("if ((newMount && close) || (exact && (newMount || !_mountExact)))", capture)
        self.assertIn("Vector3.ClampMagnitude(relativePosition, 0.20f)", capture)
        self.assertIn("float separation = _body.velocity.magnitude * 0.12f + 0.65f;", capture)
        self.assertIn("Time.unscaledTime - _externalSince >= 0.2f", capture)
        self.assertIn("_camPos = _externalCam ? relativePosition : _mountPosition;", capture)
        self.assertIn("_camRot = _externalCam ? relativeRotation : _mountRotation;", capture)
        self.assertNotIn("0.35f", capture)

        def external_after_sample(distance, speed, elapsed):
            return distance > .65 + .12 * speed and elapsed >= .2

        self.assertFalse(external_after_sample(.36, 0, .3))
        self.assertFalse(external_after_sample(1.5, 15, .3))
        self.assertFalse(external_after_sample(3, 15, .19))
        self.assertTrue(external_after_sample(3, 15, .2))

        camera = (self.scripts / "FlightCamera.cs").read_text()
        late = camera.split("private void LateUpdate()", 1)[1].split("private void LogInitialCamera", 1)[0]
        self.assertEqual(1, late.count("SampleRenderPose(out pose)"))
        self.assertNotIn("SamplePose(", late)
        self.assertIn("link.ApplyProxy(sampled, pose,", late)
        self.assertIn("pose.Pos + pose.Rot * pose.CamPos", late)
        self.assertIn("pose.Rot * pose.CamRot * Quaternion.Euler", late)
        link = (self.scripts / "Link.cs").read_text()
        update = link.split("private void Update()", 1)[1].split("internal void ApplyProxy", 1)[0]
        self.assertNotIn("Proxy.Apply", update)
        self.assertIn("Proxy.Apply(pose.Pos, pose.Rot, pose, Time.deltaTime);", link)
        self.assertIn("Latest = s; PoseCount++;\n            _sampleFrame = -1;", link)
        self.assertIn("if (_sampleFrame != Time.frameCount)", link)
        self.assertIn("Sample(Wire.Now() - ViewerSettings.ViewDelay, _sampleSnapshot)", link)
        self.assertIn("Mathf.Min((float)(t - last.Time), 0.25f)", link)
        self.assertIn("Vector3.LerpUnclamped(a.Pos, b.Pos, f)", link)

    def test_wire_v2_camera_flags_and_legacy_fallback(self):
        wire = (REPO / "src/LiftoffPassthru/Shared/Wire.cs").read_text()
        bridge = (REPO / "src/LiftoffPassthru/LiftoffSide/Bridge.cs").read_text()
        link = (self.scripts / "Link.cs").read_text()
        self.assertRegex(wire, r"const ushort Version = 2\b")
        self.assertIn("FlagCameraMode = 8, FlagExternalCamera = 16;", wire)
        buffered_receive = wire.split("public bool TryReceive(byte[] buffer, out int length)", 1)[1]
        self.assertIn("_udp.Client.ReceiveFrom(buffer, ref _bufferedFrom)", buffered_receive)
        self.assertIn("flags |= Wire.FlagCameraMode;", bridge)
        self.assertIn("if (_externalCam) flags |= Wire.FlagExternalCamera;", bridge)
        self.assertIn("w.Write(_model.Hash); w.Write(flags);", bridge)
        self.assertIn("s.Hash = r.ReadUInt32(); s.Flags = r.ReadByte();", link)
        self.assertRegex(link, r"s.ExternalCamera = \(s.Flags & Wire.FlagCameraMode\) != 0\s+"
                               r"\? \(s.Flags & Wire.FlagExternalCamera\) != 0\s+"
                               r": s.CamPos.sqrMagnitude > 0.35f \* 0.35f;")

        # Pose prefix through camPos, including the unchanged v2 header and flag byte.
        prefix = struct.Struct("<IHBIdIB3d4f3f3f3f")
        for flags, distance, expected in ((7, .2, False), (7, .4, True), (23, .2, False),
                                          (15, .4, False), (31, .2, True)):
            with self.subTest(flags=flags, distance=distance):
                packet = prefix.pack(0x3154504C, 2, 3, 1, 10., 99, flags,
                                     0., 0., 0., 0., 0., 0., 1., 0., 0., 0.,
                                     0., 0., 0., distance, 0., 0.)
                parsed = prefix.unpack(packet)
                old_flags = packet[23] & 7
                self.assertEqual(7, old_flags)
                self.assertEqual(2, parsed[1])
                decoded_flags, x = parsed[6], parsed[-3]
                external = bool(decoded_flags & 16) if decoded_flags & 8 else x * x > .35 * .35
                self.assertEqual(expected, external)

    def test_model_export_reads_cpu_and_supported_gpu_vertex_formats(self):
        export = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        read_mesh = export.split("private static ModelFile.MeshData ReadMesh", 1)[1].split("private static void Walk", 1)[0]
        self.assertIn("if (mesh.isReadable)", read_mesh)
        self.assertIn("mesh.GetVertexBuffer(stream)", read_mesh)
        self.assertIn("mesh.GetIndexBuffer()", read_mesh)
        self.assertIn("SystemInfo.supportsAsyncGPUReadback", read_mesh)
        self.assertIn("AsyncGPUReadback.Request(buffer)", read_mesh)
        attribute = export.split("private static Vector3[] ReadAttribute", 1)[1].split("private static byte[] ReadBuffer", 1)[0]
        for fmt in ("Float32", "Float16", "UNorm16", "SNorm16", "UNorm8", "SNorm8"):
            self.assertIn("VertexAttributeFormat." + fmt, attribute)
        self.assertIn("Mathf.HalfToFloat", attribute)
        self.assertIn("/ 65535f", attribute)
        self.assertIn("/ 32767f", attribute)
        self.assertIn("(long)(mesh.vertexCount - 1) * stride", attribute)
        self.assertIn("if (required) throw new NotSupportedException(reason)", attribute)

    def test_model_export_preserves_submesh_offsets_and_quads(self):
        export = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        read_mesh = export.split("private static ModelFile.MeshData ReadMesh", 1)[1].split("private static Vector3[] ReadAttribute", 1)[0]
        self.assertIn("mesh.indexFormat == IndexFormat.UInt32", read_mesh)
        self.assertIn("sub.indexStart", read_mesh)
        self.assertIn("sub.indexCount", read_mesh)
        self.assertIn("+ (long)sub.baseVertex", read_mesh)
        self.assertIn("BitConverter.ToUInt32", read_mesh)
        self.assertIn("BitConverter.ToUInt16", read_mesh)
        self.assertIn("long index =", read_mesh)
        self.assertIn("index < 0 || index >= md.Vertices.Length", read_mesh)
        self.assertIn("MeshTopology.Quads", read_mesh)
        self.assertIn("part.Length / 4 * 6", read_mesh)
        self.assertIn("sub.topology != MeshTopology.Triangles", read_mesh)
        self.assertIn("mesh.GetIndices(i, true)", read_mesh)
        self.assertIn("index >= (uint)md.Vertices.Length", read_mesh)

    def test_model_export_bakes_skinning_skips_lower_lods_and_hashes_payload(self):
        export = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        self.assertIn("skinned.BakeMesh(baked, false)", export)
        self.assertIn("fallback=bind mesh after empty skinned bake", export)
        self.assertIn("Destroy(baked)", export)
        self.assertIn("lowerLods.Contains(rend)", export)
        self.assertIn("meshIndex.TryGetValue(mesh, out mi)", export)
        self.assertIn("Hash(data, pngs)", export)
        hash_body = export.split("private static uint Hash", 1)[1]
        self.assertIn("Wire.Fnv(model, 0, model.Length)", hash_body)
        self.assertIn("names.Sort(StringComparer.Ordinal)", hash_body)
        self.assertIn("Wire.Fnv(png, 0, png.Length", hash_body)
        self.assertIn("File.WriteAllBytes(tmp, data)", export)
        self.assertIn("File.Move(tmp, Path.Combine(res.Dir, \"model.bin\"))", export)

    def test_model_file_rejects_bad_mesh_and_renderer_references(self):
        model = (REPO / "src/LiftoffPassthru/Shared/ModelFile.cs").read_text()
        self.assertIn("ReadCount(r, \"nodes\", 47)", model)
        self.assertIn("ReadCount(r, \"meshes\", 11)", model)
        self.assertIn("idx.Length % 3 != 0", model)
        self.assertIn("(uint)idx[k] >= (uint)vc", model)
        self.assertIn("ReadCount(r, \"renderers\", 13)", model)
        self.assertIn("(uint)rend.Node >= (uint)f.Nodes.Count", model)
        self.assertIn("(uint)rend.Mesh >= (uint)f.Meshes.Count", model)
        self.assertIn("material < -1 || material >= f.Materials.Count", model)
        self.assertIn("ReadCount(r, $\"materials on renderer {i}\", 4)", model)
        self.assertIn("public void Save(Stream stream)", model)
        self.assertIn("new BinaryWriter(stream, Encoding.UTF8, true)", model)

    def test_model_file_shared_legacy_link_remains_load_only(self):
        # The shared file keeps the existing binary magic and layout; the new stream overload is writer-only.
        model = (REPO / "src/LiftoffPassthru/Shared/ModelFile.cs").read_text()
        self.assertIn("public const uint Magic = 0x314D504C", model)
        self.assertIn("public static ModelFile Load(string path)", model)

    def test_drone_proxy_culls_only_camera_optics_on_internal_fpv_ray(self):
        proxy = (REPO / "src/GoogleEarthViewer/Assets/Scripts/DroneProxy.cs").read_text()
        flight = (REPO / "src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs").read_text()
        self.assertIn("CameraOptics.IsMatch(node.Name) || CameraOptics.IsMatch(geometry.Name)", proxy)
        self.assertIn("FrameHardware.IsMatch(node.Name) || FrameHardware.IsMatch(geometry.Name)", proxy)
        self.assertIn("_cameraOptics[rd.Node] = optics && !frameHardware", proxy)
        self.assertIn("camera.IntersectsGoggles(r.bounds)", proxy)
        self.assertIn("fpv && ViewerSettings.UseLiftoffCulling && camera.HasGogglesPose", proxy)
        self.assertIn("bool fpv = camera && camera.UseFpvCamera && !camera.IsExternalLiftoffCamera", proxy)
        self.assertIn("bounds.Contains(ray.origin)", flight)
        self.assertIn("distance <= 0.06f", flight)
        self.assertNotIn("ActiveFpvCamMask", proxy)

        optics, hardware = (re.search(rf'{name} = new Regex\(\s*@?"([^"]+)"', proxy)[1]
                            for name in ("CameraOptics", "FrameHardware"))

        def hidden(node, mesh, z_min, z_max, on_axis=True, external=False):
            names = (node, mesh)
            is_optics = any(re.search(optics, name, re.I) for name in names)
            is_hardware = any(re.search(hardware, name, re.I) for name in names)
            return not external and is_optics and not is_hardware and on_axis and z_min <= .06 and z_max >= 0

        self.assertTrue(hidden("FPV Camera", "Glass", -.01, .02))
        self.assertTrue(hidden("Lens", "Glass", .04, .05))
        self.assertFalse(hidden("Lens", "Glass", .07, .09))
        self.assertFalse(hidden("Lens", "Glass", -.08, -.01))
        self.assertFalse(hidden("Lens", "Glass", .01, .03, on_axis=False))
        self.assertFalse(hidden("Lens", "Glass", .01, .03, external=True))
        for name in ("Camera mount", "Frame", "Front arm", "Top plate"):
            self.assertFalse(hidden("Camera", name, -.01, .02), name)

    def test_drone_proxy_material_fallbacks_keep_cutout_alpha_and_decode_png(self):
        proxy = (REPO / "src/GoogleEarthViewer/Assets/Scripts/DroneProxy.cs").read_text()
        exporter = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        self.assertIn('mat.EnableKeyword("_ALPHATEST_ON")', proxy)
        self.assertIn('mat.SetOverrideTag("RenderType", transparent ? "Transparent" : cutout ? "TransparentCutout" : "Opaque")', proxy)
        self.assertIn('cutout ? RenderQueue.AlphaTest : RenderQueue.Geometry', proxy)
        self.assertIn("m.Blend == 1 && tex && color.a < 0.5f", proxy)
        self.assertIn("UnityEngine.Rendering.ShaderPropertyType.Texture", exporter)
        self.assertIn('block.HasTexture("_ColorMask")', exporter)
        self.assertIn('block.HasFloat("_ColorMaskCutoffMin")', exporter)
        self.assertIn("Recolour(copy, maskCopy, custom, cutMin, cutMax)", exporter)
        self.assertIn("finally", exporter)
        self.assertIn("if (maskCopy) UnityEngine.Object.Destroy(maskCopy)", exporter)
        self.assertIn("maxSize = Mathf.Max(1, maxSize)", exporter)
        self.assertIn("PNG decoder rejected the file", proxy)

        blur = exporter.split("if (propBlur)", 1)[1].split("else if (renderType", 1)[0]
        self.assertIn("mat.Blend = 2;", blur)
        self.assertIn("mat.Color.a = 1f;", blur)
        self.assertIn('Shader.Find("Liftoff/SimpleLit")', proxy)
        self.assertNotIn("Universal Render Pipeline/Lit", proxy)
        self.assertNotIn('"Standard"', proxy)
        for token in ('mat.SetTexture("_BaseMap",', 'mat.SetColor("_BaseColor", color)',
                      'mat.SetFloat("_AlphaClip", cutout ? 1f : 0f)', 'mat.SetFloat("_Surface", transparent ? 1f : 0f)'):
            self.assertIn(token, proxy)
        self.assertIn("Mathf.Clamp01((s.Rpm[k] - 2000f) / 14000f) * 0.75f", proxy)
        self.assertIn("new Color(c.r, c.g, c.b, c.a * a)", proxy)
        self.assertIn('m.shader.name == "Amplify/DroneRecolorableNew"', exporter)

    def test_model_export_decodes_packed_attributes_and_offsets_indices(self):
        export = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        attribute = export.split("private static float ReadComponent", 1)[1].split("private static byte[] ReadBuffer", 1)[0]
        self.assertIn("Mathf.HalfToFloat", attribute)
        self.assertIn("BitConverter.ToUInt16(bytes, offset) / 65535f", attribute)
        self.assertIn("Mathf.Max(-1f, BitConverter.ToInt16(bytes, offset) / 32767f)", attribute)
        self.assertIn("bytes[offset] / 255f", attribute)
        self.assertIn("unchecked((sbyte)bytes[offset]) / 127f", attribute)

        # Fixture: an interleaved GPU stream with half-float positions and signed/unsigned normalized attributes.
        raw = struct.pack("<eeeeee", 1.5, -2.0, 0.25, 0.0, 0.0, 1.0)
        x, y, z, *_ = struct.unpack("<eeeeee", raw)
        self.assertEqual((1.5, -2.0, 0.25), (x, y, z))
        unorm16 = struct.pack("<H", 32768)
        snorm16 = struct.pack("<h", -32768)
        unorm8 = bytes((128,))
        snorm8 = bytes((128,))
        self.assertAlmostEqual(32768 / 65535.0, struct.unpack("<H", unorm16)[0] / 65535.0)
        self.assertEqual(-1.0, max(-1.0, struct.unpack("<h", snorm16)[0] / 32767.0))
        self.assertAlmostEqual(128 / 255.0, unorm8[0] / 255.0)
        self.assertEqual(-1.0, max(-1.0, struct.unpack("b", snorm8)[0] / 127.0))

        # Both GPU index widths apply baseVertex before bounds checks; quads become two triangles.
        for width, code in ((2, "H"), (4, "I")):
            data = struct.pack("<" + code * 6, 0, 1, 2, 0, 2, 3)
            indices = list(struct.unpack("<" + code * 6, data))
            self.assertEqual([5, 6, 7, 5, 7, 8], [index + 5 for index in indices])
        malformed_u32 = struct.unpack("<I", b"\xff\xff\xff\xff")[0]
        self.assertGreater(malformed_u32 + 1, 2**31 - 1)
        quad = [5, 6, 7, 8]
        triangles = [quad[0], quad[1], quad[2], quad[0], quad[2], quad[3]]
        self.assertEqual([5, 6, 7, 5, 7, 8], triangles)

    def test_model_export_content_hash_tracks_geometry_and_png_bytes(self):
        export = (REPO / "src/LiftoffPassthru/LiftoffSide/ModelExport.cs").read_text()
        self.assertIn("names.Sort(StringComparer.Ordinal)", export)
        self.assertIn("Wire.Fnv(model, 0, model.Length)", export)
        self.assertIn("Wire.Fnv(png, 0, png.Length, Wire.Fnv(name, h))", export)

        # Mirror Wire.Fnv and the exporter order over the serialized model payload and named PNG payloads.
        def fnv(data, seed=2166136261):
            h = seed
            for value in data:
                h = ((h ^ value) * 16777619) & 0xFFFFFFFF
            return h

        def model_hash(model, textures):
            h = fnv(model)
            for name in sorted(textures):
                for char in name:
                    h = ((h ^ ord(char)) * 16777619) & 0xFFFFFFFF
                h = fnv(textures[name], h)
            return h

        model = struct.pack("<9f", 0, 0, 0, 1, 0, 0, 0, 1, 0)
        textures = {"tex0.png": b"png-red", "tex1.png": b"png-blue"}
        self.assertEqual(model_hash(model, textures), model_hash(model, dict(reversed(list(textures.items())))))
        self.assertNotEqual(model_hash(model, textures), model_hash(model[:-4] + struct.pack("<f", 2), textures))
        changed_png = dict(textures, **{"tex0.png": b"png-green"})
        self.assertNotEqual(model_hash(model, textures), model_hash(model, changed_png))

    def test_place_preview_separates_launch_from_flight_and_clamps_pin(self):
        home = (REPO / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        card = home.split("private bool DrawCard(", 1)[1].split("private bool DrawMoonCard(", 1)[0]
        preview = home.split("private void DrawPreview(", 1)[1].split("private void DrawPlaces(", 1)[0]
        self.assertIn("UiControls.FlyNow(fly, selected)", card)
        self.assertIn("OpenPreview(recentIndex);", card)
        self.assertIn("place.GoTo(_previewLat, _previewLon, _previewLabel);", home)
        self.assertIn("if (startRace || _previewMap.PreviewOffsetMeters <= 0f || !world || !world.Georeference)", home)
        self.assertIn("place.GoTo(_previewLat, _previewLon, _previewLabel, (_shiftedLat, _shiftedLon));", home)
        self.assertIn("GetRacesForPlace(_previewLat, _previewLon, false, out _previewRacePoints)", home)
        for control in ('"preview.back"', '"preview.map"', '"preview.reset_pin"', '"preview.fly_now"',
                        '"preview.race."', '".start"'):
            self.assertIn(control, preview + home + picker)
        self.assertNotRegex(preview + home + picker, r'"preview\.(?:mode\.free_flight|free_flight|start_race)"')
        self.assertIn('TourControlId("preview.race.", i)', preview)
        self.assertIn('TourControlId("preview.race.", i, ".start")', preview)

    def test_place_preview_bounds_cover_cardinals_and_corner_at_date_line(self):
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        self.assertIn("internal const float PreviewSpawnHalfSizeMeters = 3000f;", picker)
        bounds_source = picker.split("private (double South, double West, double North, double East) PreviewBounds()", 1)[1].split("private void PreviewPixelBounds", 1)[0]
        self.assertIn("PreviewSpawnHalfSizeMeters / (EarthRadiusMeters * Rad)", bounds_source)
        self.assertIn("PreviewSpawnHalfSizeMeters / LongitudeMetersPerDegree", bounds_source)
        self.assertIn("_anchorLon - longitudeDelta", bounds_source)
        self.assertIn("_anchorLon + longitudeDelta", bounds_source)
        set_pin = picker.split("private void SetPreviewPin(double lat, double lon)", 1)[1].split("private double LongitudeMetersPerDegree", 1)[0]
        for token in ("lat = Math.Max(bounds.South, Math.Min(bounds.North, lat));",
                      "lon = _anchorLon + WrapLon(lon - _anchorLon);",
                      "lon = WrapLon(Math.Max(bounds.West, Math.Min(bounds.East, lon)));",
                      "PreviewOffsetMeters = (float)Math.Sqrt(east * east + north * north);"):
            self.assertIn(token, set_pin)
        self.assertIn("internal static double WrapLon(double lon)", picker)
        self.assertIn("Keep the longitude interval continuous when it straddles the antimeridian.", picker)

        import math
        radius, rad, half, max_lat = 6371008.8, math.pi / 180.0, 3000.0, 85.05112878

        def wrap(lon):
            return ((lon + 180.0) % 360.0 + 360.0) % 360.0 - 180.0

        def bounds(lat, lon):
            lat_delta = half / (radius * rad)
            lon_delta = min(180.0, half / (radius * rad * math.cos(lat * rad)))
            return (max(-max_lat, lat - lat_delta), lon - lon_delta,
                    min(max_lat, lat + lat_delta), lon + lon_delta)

        south, west, north, east = bounds(0.0, 179.99)
        self.assertAlmostEqual((north - south) * radius * rad / 2.0, half, delta=0.01)
        self.assertAlmostEqual((east - west) * radius * rad / 2.0, half, delta=0.01)
        for lat, lon, expected in ((0.0, east, half), (north, 179.99, half),
                                   (north, east, half * math.sqrt(2.0))):
            east_m = wrap(lon - 179.99) * radius * rad
            north_m = lat * radius * rad
            self.assertAlmostEqual(math.hypot(east_m, north_m), expected, delta=0.02)
        wrapped_click = -179.98
        unwrapped_click = 179.99 + wrap(wrapped_click - 179.99)
        self.assertGreater(unwrapped_click, 180.0)
        self.assertAlmostEqual(wrap(min(east, max(west, unwrapped_click))), wrap(east), delta=1e-9)

    def test_place_preview_fit_keeps_area_inside_1280_4k_and_narrow_maps(self):
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        fit = picker.split("private void FitPreview(Rect map)", 1)[1].split("private static (double Lat, double Lon) Destination", 1)[0]
        for token in ("map.height * PreviewFitFraction", "map.height - AttributionHeight",
                      "east - west > map.width * PreviewFitFraction", "south - north > maxHeight",
                      "_cy = (north + south + AttributionHeight) * 0.5"):
            self.assertIn(token, fit)

        import math
        radius, rad, tile, max_zoom, min_zoom = 6371008.8, math.pi / 180.0, 256.0, 19, 2
        fit_fraction = float(re.search(r"PreviewFitFraction = ([\d.]+)f;", picker)[1])

        def pixel(lat, lon, zoom):
            size = tile * (1 << zoom)
            s = math.sin(max(-85.05112878, min(85.05112878, lat)) * rad)
            return ((lon + 180.0) / 360.0 * size,
                    (0.5 - math.log((1.0 + s) / (1.0 - s)) / (4.0 * math.pi)) * size)

        for label, width, height, lat, expected_zoom in (
            ("1280x720 Colorado Springs", 733.0, 465.0, 38.8721, 13),
            ("1280x720 higher latitude", 733.0, 465.0, 55.0, 12),
            ("4K", 1500.0, 820.0, 37.4, 13),
            ("narrow", 320.0, 210.0, 37.4, 11),
        ):
            lon = 179.99
            dlat = 3000.0 / (radius * rad)
            dlon = 3000.0 / (radius * rad * math.cos(lat * rad))
            west, east = lon - dlon, lon + dlon
            north, south = lat + dlat, lat - dlat
            max_height = min(height * fit_fraction, height - 22.0)
            chosen = None
            for zoom in range(max_zoom, min_zoom - 1, -1):
                left, top = pixel(north, west, zoom)
                right, bottom = pixel(south, east, zoom)
                if zoom > min_zoom and (right - left > width * fit_fraction or bottom - top > max_height):
                    continue
                chosen = (right - left, bottom - top)
                break
            self.assertIsNotNone(chosen, label)
            self.assertEqual(zoom, expected_zoom, label)
            self.assertLessEqual(chosen[0], width * fit_fraction + 1e-6, label)
            self.assertLessEqual(chosen[1], max_height + 1e-6, label)
            self.assertLessEqual(chosen[1], height - 22.0 + 1e-6, label)
            cx = (left + right) * 0.5
            cy = (top + bottom + 22.0) * 0.5
            self.assertGreaterEqual(left - (cx - width * 0.5), -1e-6, label)
            self.assertLess(right - (cx - width * 0.5) + 4.0, width, label)
            self.assertGreaterEqual(top - (cy - height * 0.5), -1e-6, label)
            self.assertLessEqual(bottom - (cy - height * 0.5), height - 22.0 + 1e-6, label)

    def test_place_preview_tour_captures_interior_pin_then_checks_outside_clamp_and_reset(self):
        runner = (REPO / "src/GoogleEarthViewer/Assets/Scripts/UiTourRunner.cs").read_text()
        home = (REPO / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        preview = runner.split('BeginStep("Move launch spot pin"', 1)[1].split('BeginStep("Preview race controls"', 1)[0]
        self.assertIn("home.PreviewAreaRectForTour", preview)
        self.assertIn("area.xMin + area.width * 0.75f", preview)
        self.assertIn("area.xMax + 4f * mapScale", preview)
        self.assertIn("offset > 750f", preview)
        self.assertIn("MapPicker.PreviewSpawnHalfSizeMeters * Mathf.Sqrt(2f) + 15f", preview)
        self.assertIn("home.PreviewVisibleTilesLoadedForTour", preview)
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        ready = picker.split("internal bool PreviewVisibleTilesLoadedForTour", 1)[1].split("internal Rect PreviewAreaRectForTour", 1)[0]
        self.assertIn("_mapSize.y - AttributionHeight", ready)
        self.assertIn("for (int y = firstY; y < endY; y++)", ready)
        self.assertIn("for (int x = firstX; x < endX; x++)", ready)
        self.assertIn("!tile.Tex) return false;", ready)
        self.assertIn('yield return Capture("03_home_place_preview.png");', preview)
        self.assertIn("offset >= MapPicker.PreviewSpawnHalfSizeMeters - 15f", preview)
        self.assertIn("offset <= MapPicker.PreviewSpawnHalfSizeMeters + 15f", preview)
        self.assertIn('yield return Change("Reset launch spot pin", "preview.reset_pin", () => home.PreviewHasPinOffsetForTour, false);', preview)
        self.assertIn("places.RecentLat(first) == anchorLat && places.RecentLon(first) == anchorLon", preview)
        reset = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text().split("private void ResetPreviewPin()", 1)[1].split("private void SetPreviewPin", 1)[0]
        for token in ("_pinLat = _anchorLat;", "_pinLon = _anchorLon;", "PreviewOffsetMeters = 0f;"):
            self.assertIn(token, reset)
        self.assertIn("PreviewHasPinOffsetForTour => PreviewOpenForTour && PreviewOffsetMetersForTour >= 1f", home)
        area = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text().split("internal Rect PreviewAreaRectForTour", 1)[1].split("private bool SessionReady", 1)[0]
        self.assertIn("Math.Ceiling((left - east) / worldWidth) * worldWidth", area)
        self.assertIn("Rect.MinMaxRect(x, y, right, bottom)", area)

    def test_place_preview_reticle_and_offset_units_are_stable_and_clear(self):
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        self.assertIn('"Launch offset: {0:0.0} km {1}"', picker)
        self.assertIn('"Launch offset: {0:0} m {1}"', picker)
        self.assertIn('"Default launch point"', picker)
        self.assertIn('private static readonly string[] Compass = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };', picker)
        self.assertIn("HomeSkin.Reticle(new Rect(anchor.x - 9f, anchor.y - 9f, 18f, 18f)", picker)
        self.assertIn("PreviewOffsetMeters < 1f ? DefaultPreviewPinText", picker)
        self.assertIn("PreviewOffsetMeters >= 1000f", picker)
        self.assertIn("HomeSkin.Signal", picker)
        self.assertIn("HomeSkin.Brackets", picker)

    def test_place_preview_draw_loop_uses_persistent_content_and_precomputed_race_points(self):
        picker = (REPO / "src/GoogleEarthViewer/Assets/Scripts/MapPicker.cs").read_text()
        home = (REPO / "src/GoogleEarthViewer/Assets/Scripts/HomeMenu.cs").read_text()
        draw_map = picker.split("private void DrawPreviewArea", 1)[1].split("private void DrawTile", 1)[0]
        draw = home.split("private void DrawPreview(", 1)[1].split("private void DrawPlaces(", 1)[0]
        self.assertNotIn("new GUIContent", draw_map + draw)
        self.assertNotIn("string.Format", draw_map + draw)
        self.assertNotIn("PreviewRacePoints(", draw)
        self.assertIn("_previewMap.DrawPreview", draw)
        self.assertIn("private readonly GUIContent _previewPinText = new GUIContent();", picker)
        self.assertIn("_previewMap.DrawPreview", draw)
        self.assertIn("GetRacesForPlace(_previewLat, _previewLon, false, out _previewRacePoints)", home)

    def test_race_place_file_migrates_and_sorts_multiple_races(self):
        course = (self.scripts / "RaceCourse.cs").read_text()
        controller = (self.scripts / "RaceController.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        hud = (self.scripts / "RaceHud.cs").read_text()
        for token in ("public int version = 2;", "public List<RaceCourseData> races", "activeRaceId"):
            self.assertIn(token, course)
        decode = course.split("internal static RacePlaceFile DecodePlace", 1)[1].split("private static void NormalizePlace", 1)[0]
        self.assertIn('json.Contains("\\\"gates\\\"")', decode)
        self.assertIn("place.races = new List<RaceCourseData> { old };", decode)
        self.assertIn("old.lastEditedUtc = fileTime.ToString(\"O\", CultureInfo.InvariantCulture);", decode)
        self.assertIn("b.lastEditedTicks.CompareTo(a.lastEditedTicks)", course)
        self.assertIn('internal static bool Typing;', home)
        for token in ('"race.manager.panel"', '"race.manager.new"', '"race.manager.row."',
                      '"race.builder.panel"', '"race.builder.save"', '"race.builder.start_race"', '"race.builder.exit"'):
            self.assertIn(token, hud)
        self.assertIn("RestartRace(true);", controller)
        self.assertIn("RaceHud.CancelRename()", controller)
        self.assertIn("ExitBuilderToPause", controller)
        self.assertIn("public void RestartRace() => RestartRace(true);", controller)
        self.assertIn('UiTourRunner.RecordControl("race.hud.restart", restart);', hud)
        exit_builder = controller.split("public void ExitBuilder(bool keepDronePaused = false)", 1)[1].split("public void ExitBuilderToPause()", 1)[0]
        self.assertIn("SaveBuilderPose(_activeBuilderPlaceKey, _builderPosition, _builderYaw, _builderPitch);", exit_builder)
        self.assertIn("ExitBuilder(keepDronePaused: true);\n            HomeMenu.SetPaused(true);", controller)
        update_builder = controller.split("private void UpdateBuilder()", 1)[1].split("private static bool Pair", 1)[0]
        self.assertIn("if (!RaceHud.CancelRename()) ExitBuilderToPause();", update_builder)

    def test_pause_layout_leaves_right_hotkeys_clear_of_drawer(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        pause = home.split("internal static PauseLayout ArrangePause(", 1)[1].split("private void DrawPause", 1)[0]
        self.assertIn('"pause.drawer"', home)
        self.assertIn('"pause.hotkeys"', home)
        self.assertIn("bool stack = drawerWidth + shortcutsWidth + 3f * margin > w;", pause)
        for width, height in ((360, 520), (480, 600), (700, 890), (1280, 720), (3840, 2160)):
            margin, shortcuts_width = 12, 210
            drawer_width = min(max(width * .32, 320), 412, width - 2 * margin)
            stack = drawer_width + shortcuts_width + 3 * margin > width
            hot_w = min(width - 3 * margin, 340) if stack else shortcuts_width
            hot_h = 104 if stack else 180
            drawer_y = 38
            bottom = height - margin - (hot_h + margin if stack else 0)
            drawer = (margin, drawer_y, drawer_width, max(0, min(536, bottom - drawer_y)))
            hot = (width - margin - hot_w, height - margin - hot_h, hot_w, hot_h)
            overlaps = (drawer[0] < hot[0] + hot[2] and hot[0] < drawer[0] + drawer[2]
                        and drawer[1] < hot[1] + hot[3] and hot[1] < drawer[1] + drawer[3])
            self.assertFalse(overlaps, (width, height))
            self.assertGreater(hot[0] + hot[2] * .5, width * .5)

    def test_perf_overlay_stays_clear_of_pause_drawer_fps_and_flight_hud(self):
        overlay = (self.scripts / "StatsOverlay.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        self.assertIn("maxPanelW = 480f", overlay)
        self.assertIn(r'"\nFirst tile "', overlay)
        self.assertIn('" · loading "', overlay)
        self.assertIn("perf.width <= 520f * scale + 0.5f", (self.scripts / "UiTourRunner.cs").read_text())
        self.assertIn("HomeMenu.ArrangePause(viewW, viewH)", overlay)
        self.assertIn("left = Mathf.Max(left, pause.Drawer.xMax + margin);", overlay)
        self.assertIn('UiTourRunner.RecordControl("hud.perf_overlay", r);', overlay)

        def pause_drawer(width, height):
            drawer_width = min(max(width * .32, 320), 412, width - 24)
            stack = drawer_width + 210 + 36 > width
            hot_height = 104 if stack else 180
            bottom = height - 12 - (hot_height + 12 if stack else 0)
            return (12, 38, drawer_width, max(0, min(536, bottom - 38)))

        fps = (12, 10, 180, 20)
        for width, height in ((360, 520), (480, 600), (700, 890), (1280, 720), (3840, 2160)):
            drawer = pause_drawer(width, height)
            left, right = drawer[0] + drawer[2] + 12, width - 12
            if width < 440:
                self.assertIn("if (viewW < 440f) return Rect.zero;", overlay)
                continue
            panel_w = min(480, right - left)
            panel_x = min(max((width - panel_w) * .5, left), right - panel_w)
            self.assertGreaterEqual(panel_x, drawer[0] + drawer[2] + 12)
            self.assertGreaterEqual(panel_x, fps[0] + fps[2])
            self.assertLessEqual(panel_x + panel_w, right)
        self.assertIn('"pause.drawer"', home)

    def test_urp_flight_post_process_feature(self):
        feature = (self.scripts / "FlightPostProcessFeature.cs").read_text()
        for token in ("renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing",
                      "cameraType != CameraType.Game", "!FlightPostProcess.Instance.TryPrepare(",
                      "renderer.EnqueuePass(_pass);", "RTHandle _tempHandle;",
                      "RenderingUtils.ReAllocateIfNeeded(ref _tempHandle",
                      "Blitter.BlitCameraTexture(cmd, colorTarget, _tempHandle, _material, 0)",
                      "Blitter.BlitCameraTexture(cmd, _tempHandle, colorTarget)"):
            self.assertIn(token, feature)
        self.assertRegex(feature, r"Dispose\(bool disposing\)\s*\{\s*_pass\?\.Dispose\(\);")
        self.assertRegex(feature, r"void Dispose\(\)\s*\{\s*_tempHandle\?\.Release\(\);")

    def test_graphics_quality_snaps_to_four_tiers(self):
        key = (self.scripts / "ViewerKey.cs").read_text()
        snap = key.split("int GraphicsQualityToTier(float quality)", 1)[1].split("\n        }", 1)[0]
        self.assertIn("if (float.IsNaN(quality) || float.IsInfinity(quality)) return 3;", snap)
        self.assertIn("Mathf.Clamp(Mathf.FloorToInt(Mathf.Clamp01(quality) * 3f + 0.5f), 0, 3)", snap)
        # Clamping the integer before division gives 0, 1/3, 2/3 and 1.
        self.assertIn("TierToGraphicsQuality(int tier) => Mathf.Clamp(tier, 0, 3) / 3f;", key)
        sanitize = key.split("void Sanitize()", 1)[1].split("\n        }", 1)[0]
        self.assertRegex(sanitize, r"graphicsQuality = float.IsNaN\(graphicsQuality\) \|\| float.IsInfinity\(graphicsQuality\)"
                                   r"\s*\? d.graphicsQuality : TierToGraphicsQuality\(GraphicsQualityToTier\(graphicsQuality\)\);")

    def test_flight_graphics_tier_defaults_and_frame(self):
        post = (self.scripts / "FlightPostProcess.cs").read_text()
        for token in ("enum GraphicsTier { Off = 0, Low = 1, Medium = 2, High = 3 }", "readonly struct FlightGraphicsFrame",
                      "UseDepth = aoEnabled;", "bool high = tier == GraphicsTier.High;",
                      "AoEnabled = BloomEnabled = high || tier == GraphicsTier.Medium;",
                      "GraphicsTier.Low => (0.60f, 0.50f, 0.40f, 6, 2)", "GraphicsTier.Medium => (0.85f, 0.80f, 0.75f, 6, 2)",
                      "GraphicsTier.High => (1.00f, 1.00f, 1.00f, 8, 3)", "frame = new FlightGraphicsFrame(CurrentTier,",
                      "bool aoOn = !isMoon && AoEnabled && AoIntensity", "bool bloomOn = !isMoon && BloomEnabled && BloomIntensity"):
            self.assertIn(token, post)
        for field, defaults, limits in (("AoIntensity", "0.30f : 0.20f", "0f, 0.55f"),
                                        ("AoRadius", "1.20f : 0.85f", "0.25f, 3.0f"),
                                        ("BloomIntensity", "0.20f : 0.14f", "0f, 0.50f"),
                                        ("BloomThreshold", "0.65f : 0.76f", "0.40f, 1.0f")):
            self.assertIn(f"{field} = high ? {defaults};", post)
            self.assertRegex(post, rf"public float {field} .*Mathf.Clamp\(value, {re.escape(limits)}\)")
        setter = post.split("void SetGraphicsTier(", 1)[1].split("\n        }", 1)[0]
        for token in ("ApplyTierDefaults(tier)", "ViewerKey.Config.graphicsQuality = GraphicsQuality",
                      "Enabled = tier != GraphicsTier.Off", "SetFeatureToggles(tier != GraphicsTier.Off)", "if (save) FlushConfigSave()"):
            self.assertIn(token, setter)
        reset = post.split("void ResetAdjustments()", 1)[1].split("\n        }", 1)[0]
        for field in ("ExposureEv", "Contrast", "Saturation", "Sharpness"):
            self.assertIn(f"{field} = Default{field};", reset)
        self.assertIn("if (CurrentTier != GraphicsTier.Off) SetFeatureToggles(true);", reset)
        self.assertIn("ApplyTierDefaults(CurrentTier);", reset)
        self.assertNotIn("ApplyEnhancedAll()", reset)

    def test_flight_graphics_depth_targets_and_fallbacks(self):
        feature = (self.scripts / "FlightPostProcessFeature.cs").read_text()
        reset = feature.index("_pass.ConfigureInput(ScriptableRenderPassInput.None);")
        prepare = feature.index("TryPrepare(renderingData.cameraData.camera, out Material mat, out FlightGraphicsFrame frame)")
        depth = feature.index("_pass.ConfigureInput(frame.UseDepth ? ScriptableRenderPassInput.Depth : ScriptableRenderPassInput.None);")
        self.assertLess(reset, prepare)
        self.assertLess(prepare, depth)
        self.assertLess(depth, feature.index("renderer.EnqueuePass(_pass)"))
        self.assertEqual(1, feature.count("ScriptableRenderPassInput.Depth"))
        handles = re.findall(r"private RTHandle (\w+);", feature)
        self.assertEqual(8, len(set(handles)))
        self.assertCountEqual(handles, re.findall(r"ReAllocateIfNeeded\(ref (\w+),", feature))
        dispose = feature.split("public void Dispose()", 1)[1].split("\n            }", 1)[0]
        self.assertCountEqual(handles, re.findall(r"(\w+)\?\.Release\(\);", dispose))
        for prop in ("_FlightAO", "_FlightBloom", "_FlightDepthAvailable"):
            self.assertIn(f'Shader.PropertyToID("{prop}")', feature)
        self.assertIn("SetGlobalFloat(FlightDepthAvailableId, _frame.UseDepth ? 1f : 0f)", feature)
        self.assertIn("SetGlobalTexture(FlightAoId, Texture2D.whiteTexture)", feature)
        self.assertIn("SetGlobalTexture(FlightBloomId, Texture2D.blackTexture)", feature)

    def test_flight_graphics_debug_dock(self):
        home = (self.scripts / "HomeMenu.cs").read_text()
        controls = (self.scripts / "UiControls.cs").read_text()
        debug = home.split("void DrawGraphicsDebug(", 1)[1].split("\n        }", 1)[0]
        slider = controls.split("int NotchedSlider(", 1)[1].split("\n        }", 1)[0]
        for draw in (debug, slider):
            self.assertNotRegex(draw, r'new (?!Rect\()|\$"|ToString\(|string\.Format|[+]\s*"')
        self.assertIn("RecordControl(NotchIds[i], label)", slider)
        self.assertIn('DrawSlider(rail, rect, selected, 0f, 3f, "pause.env.graphics_quality")', slider)
        self.assertIn("!Open && !Paused && !GraphicsDebugVisible", home)
        self.assertIn("GraphicsDebugVisible => _graphicsDebugOpen && !Open", home)
        self.assertIn("if (value) CloseGraphicsDebug();", home)
        self.assertIn("CloseGraphicsDebug();", debug)
        self.assertNotIn("CloseGraphicsDebug", home.split("void SetPaused(", 1)[1].split("\n        }", 1)[0])
        camera = (self.scripts / "FlightCamera.cs").read_text().split("void UpdateFlightPointer(", 1)[1]
        guard = camera.split("if (HomeMenu.GraphicsDebugVisible &&", 1)[1].split("}", 1)[0]
        self.assertIn("HomeMenu.GraphicsDebugOwnsPointer || HomeMenu.PointerInGraphicsDebug(mousePos)", guard)
        self.assertRegex(guard, r"HideTeleportPointer\(\);\s*return;")
        race = (self.scripts / "RaceController.cs").read_text()
        self.assertIn("if (moon) HomeMenu.CloseGraphicsDebug();", race.split("void NotifyPlaceChanged(", 1)[1].split("\n        }", 1)[0])
        self.assertIn("HomeMenu.CloseGraphicsDebug();", race.split("void EnterBuilder(", 1)[1].split("\n        }", 1)[0])
        stats = (self.scripts / "StatsOverlay.cs").read_text().split("else if (HomeMenu.GraphicsDebugVisible)", 1)[1]
        self.assertIn("left = margin + 240f + margin;", stats.split("}", 1)[0])

    def test_graphics_tour_comparisons(self):
        runner = (self.scripts / "UiTourRunner.cs").read_text()
        controls = (self.scripts / "UiControls.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        for tier in ("Off", "Low", "Medium", "High"):
            control = f'"pause.env.graphics.{tier.lower()}"'
            self.assertIn(control, controls)
            self.assertIn(f"UiTourRunner.Targeting({control})", home)
            self.assertIn(f"{control}, () => post.CurrentTier, GraphicsTier.{tier}", runner)
        for effect in ("Ao", "Bloom"):
            self.assertIn(f'"debug.gfx.{effect.lower()}", () => post.{effect}Enabled', runner)
        dock = runner.split('"08b_pause_graphics_debug.png"', 1)[1].split('"08b_race_manager.png"', 1)[0]
        self.assertRegex(dock, r'(?s)"pause.btn.resume".*Require\(HomeMenu.GraphicsDebugVisible.*Capture\("08d_flight_graphics_debug.png"\)'
                               r'.*"debug.gfx.close", \(\) => HomeMenu.GraphicsDebugVisible, false.*HomeMenu.SetPaused\(true\);')
        high = "post.SetGraphicsTier(GraphicsTier.High, save: false);"
        comparison = runner.split('BeginStep("Flight HUD and clouds"', 1)[1].split('BeginStep("3D clouds sky view"', 1)[0]
        self.assertLess(comparison.index(high), comparison.index("WaitForMapFullyLoaded(120f)"))
        locked = comparison.split('Capture("09_flight_clouds_perf.png")', 1)[1]
        self.assertNotRegex(locked, r"WaitForMapFullyLoaded|camera\.|SetSky|SetTimeOfDay|Detail|FOV")
        steps = locked.split("BeginStep(")[1:]
        self.assertEqual(3, len(steps))
        for step, name, changes in zip(steps, ("09b_flight_classic_off", "09c_flight_ao_only", "09d_flight_bloom_only"),
                                       (["post.ApplyClassicOff();"], [high, "post.SetBloomEnabled(false);"],
                                        ["post.SetAoEnabled(false);", "post.SetBloomEnabled(true);"])):
            expected = changes + ["yield return Frames(2);", f'VerifyMapStillSettled("{name}.png");',
                                  f'yield return Capture("{name}.png");', "_step.passed = true;"]
            self.assertEqual(expected, [line.strip() for line in step.splitlines()[1:1 + len(expected)]])
        self.assertTrue(locked.rstrip().endswith("yield return Frames(2);"))
        self.assertIn(high, locked.split('Capture("09d_flight_bloom_only.png")', 1)[1])

    def test_terrain_shader_postprocess_and_native_sse(self):
        terrain = (self.assets / "Shaders/CesiumMatteTerrain.shader").read_text()
        post_shader = (self.assets / "Shaders/FlightPostProcess.shader").read_text()
        post_meta = (self.assets / "Shaders/FlightPostProcess.shader.meta").read_text()
        post_cs = (self.scripts / "FlightPostProcess.cs").read_text()
        env = (self.scripts / "EnvironmentController.cs").read_text()
        camera = (self.scripts / "FlightCamera.cs").read_text()
        tiles = (self.scripts / "WorldTiles.cs").read_text()
        key = (self.scripts / "ViewerKey.cs").read_text()
        home = (self.scripts / "HomeMenu.cs").read_text()
        build = (self.assets / "Editor/BuildViewer.cs").read_text()
        graphics = (REPO / "src/GoogleEarthViewer/ProjectSettings/GraphicsSettings.asset").read_text()

        # Milestone 1 terrain shader: triplanar micro-detail, sun wrap, water Fresnel glint, height+Mie fog.
        for token in ("triplanarDetail", "waterMask", "fresnel", "expFog", "heightFactor",
                      "_EnvSunDir", "_EnvSunColor", "_EnvZenithColor",
                      "length(i.worldPos - _WorldSpaceCameraPos)", "fogAmount * _EnvFogParams.z"):
            self.assertIn(token, terrain)
        for token in ("_EnvSunDir", "_EnvSunColor", "_EnvZenithColor"):
            self.assertIn(f'Shader.PropertyToID("{token}")', env)

        # Milestone 1 post-processing stack: FXAA + FidelityFX CAS + Gamma-aware filmic rolloff & exposure/color controls.
        self.assertIn('Shader "Liftoff/FlightPostProcess"', post_shader)
        for token in ("_Sharpness", "_AaStrength", "_PostExposure", "_Contrast", "_Saturation", "_TonemapAmount",
                      "exp2(_PostExposure)", "mappedLuma", "rcpWeight"):
            self.assertIn(token, post_shader)
            if token.startswith("_"):
                self.assertIn(f'{token[1:]}Id = Shader.PropertyToID("{token}")', post_cs)
                self.assertIn(f"_material.SetFloat({token[1:]}Id,", post_cs)
        self.assertIn('"Liftoff/FlightPostProcess"', build)
        guid = re.search(r"^guid: ([0-9a-f]{32})$", post_meta, re.M).group(1)
        self.assertIn(f"guid: {guid}", graphics)
        self.assertIn("AddComponent<FlightPostProcess>()", camera)
        self.assertNotIn("OnRenderImage", post_cs)
        self.assertIn("bool TryPrepare(Camera cam, out Material mat, out FlightGraphicsFrame frame)", post_cs)
        self.assertIn("if (!Enabled || CurrentTier == GraphicsTier.Off || HomeMenu.Open || ViewerBoot.IsQuitting || cam != _cam || !_material)", post_cs)
        self.assertIn("DestroyImmediate(_material);", post_cs)

        # Native SSE + persisted color/exposure configuration and Pause UI controls.
        for field in ("public bool nativeSse = false;", "public bool postProcessing = true;",
                      "public float exposureOffset = 0f;", "public float contrast = 1.03f;",
                      "public float saturation = 1.04f;", "public float sharpness = 0.22f;"):
            self.assertIn(field, key)
        self.assertIn("c.nativeSse ? 1f : Mathf.Max(1f, _lastSseHeight / 1080f)", tiles)
        self.assertIn("internal void SetNativeSse(bool enabled)", tiles)
        self.assertIn("public float graphicsQuality = 1f;", key)
        self.assertIn("float.IsNaN(graphicsQuality) || float.IsInfinity(graphicsQuality)", key)
        self.assertIn('Shader.PropertyToID("_EnvTerrainEnhance")', env)
        self.assertIn("float4 _EnvTerrainEnhance", terrain)
        self.assertIn("OnMoon ? Vector4.zero : new Vector4(", env)
        self.assertIn("Shader.SetGlobalVector(EnvTerrainEnhance, Vector4.zero);", env.split("void Shutdown()", 1)[1])
        self.assertIn("ApplyTerrainEnhancements();", env.split("void ApplyAll()", 1)[1].split("\n        }", 1)[0])
        self.assertIn("smoothstep(legacyFogStart, _EnvFogParams.y, dist)", terrain)
        self.assertIn("saturate(_EnvTerrainEnhance.w)", terrain)
        for axis, toggle in zip("xyzw", ("TerrainClarity", "TriplanarDetail", "WaterReflections", "HeightFog")):
            self.assertIn("_EnvTerrainEnhance." + axis, terrain)
            self.assertIn(f"{toggle}Enabled ? weights.{axis} : 0f", env)
            self.assertIn("env." + toggle + "Enabled", post_cs)
        for token in ("SetGraphicsQuality(float quality)", "EnvironmentController.Instance?.ApplyTerrainEnhancements()",
                      "CasEnabled ? Sharpness * casWeight : 0f", "FxaaEnabled ? AaStrength * fxaaWeight : 0f",
                      "FilmicEnabled ? ExposureEv * filmicWeight : 0f", "Mathf.Lerp(1f, Contrast, filmicWeight)",
                      "Mathf.Lerp(1f, Saturation, filmicWeight)", "(isMoon ? 0.5f : TonemapAmount) * filmicWeight"):
            self.assertIn(token, post_cs)
        for action, tier in (("ApplyClassicOff", "Off"), ("ApplyEnhancedAll", "High")):
            body = post_cs.split("void " + action + "()", 1)[1].split("\n        }", 1)[0]
            self.assertIn(f"SetGraphicsTier(GraphicsTier.{tier}, save: true)", body)
        toggles = post_cs.split("void SetFeatureToggles(bool enabled)", 1)[1].split("\n        }", 1)[0]
        for toggle in ("FxaaEnabled", "CasEnabled", "FilmicEnabled", "env.TerrainClarityEnabled",
                       "env.TriplanarDetailEnabled", "env.WaterReflectionsEnabled", "env.HeightFogEnabled"):
            self.assertRegex(toggles, rf"\b{re.escape(toggle)} = (?:[\w.]+ = )*enabled;")
        tabs = home.split("private static void DrawPauseFlight(", 1)[1]
        flight, environment = tabs.split("private static void DrawPauseEnvironment(", 1)
        debug = environment.split("private static void DrawGraphicsDebug(", 1)[1]
        environment = environment.split("\n        }", 1)[0]
        for control in ("pause.detail", "pause.toggle.native_sse"):
            self.assertIn(control, flight)
            self.assertNotIn(control, environment)
        for control in ("UiControls.NotchedSlider(", "pause.toggle.graphics_debug"):
            self.assertIn(control, environment)
            self.assertNotIn(control, flight)
        debug = debug.split("\n        }", 1)[0]
        card = environment.split('"Graphics"', 1)[1].split("\n        }", 1)[0]
        self.assertEqual(1, card.count("UiControls.NotchedSlider("))
        self.assertNotIn("UiControls.Slider(", card)
        self.assertNotIn("debug.gfx.", environment)
        self.assertNotIn("pause.env.exposure", environment)
        self.assertIn("UiTourRunner.BeginScrollView", debug)
        for control in ("clarity", "triplanar", "water", "height_fog", "postprocess", "ao", "bloom", "fxaa", "cas", "filmic",
                        "exposure", "sharpness", "contrast", "saturation", "classic", "enhanced", "reset"):
            self.assertIn(f'"debug.gfx.{control}"', debug)


if __name__ == "__main__":
    unittest.main()
