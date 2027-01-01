# macOS port notes

Status: macOS Viewer (Metal, Apple Silicon & Intel) and net472 Liftoff plugin are supported and built via `./build.sh`.

## Checklist

- [x] Repair the shared-code link with a relative target and refusal of wrong/broken links and existing directories.
- [x] Add Unity menu and batch builds for macOS (`arm64` and `x86_64`) with Metal; retain the Windows build entry points and D3D11 selection.
- [x] Add an isolated clean-copy macOS build script. It copies source and Unity metadata, excludes caches and likely credential files, scans the copy and the built app for key patterns (fails closed), refuses outputs inside the source tree or not ending in `.app`, safely replaces the stable output with rollback, and checks the requested CPU architecture.
- [x] Share a per-user path helper between Unity and the Liftoff plugin. On macOS both use `~/Library/Application Support/LiftoffPassthru` for config and drone model files. Windows keeps `%LOCALAPPDATA%\LiftoffPassthru`.
- [x] Put the macOS `google_maps_key.txt` fallback beside the `.app` bundle, outside signed bundle contents; the usual `viewer.json` remains in Application Support. The build copy excludes key files and refuses a key pattern anywhere in the copied project or built app.
- [x] Keep Windows BepInEx deployment behavior as the MSBuild default on Windows. Deployment defaults off elsewhere and requires `-p:DeployLiftoff=true`.
- [x] Guard the Winsock-only UDP `IOControl` call to Windows.
- [x] Add a macOS plugin installer that installs only the managed plugin DLL beside `Liftoff.app`, requires a separately installed BepInEx loader, and refuses overwrite or symlinked plugin paths.
- [x] Document both Windows and macOS loader, build, install, and validation steps in `SOURCE_BUILD.md` and here.
- [x] Add fixture tests for script/path handling and failure cases.
- [x] Build the Unity macOS player and run it with the actual Liftoff Mac build and BepInEx.

## Existing ecosystem preflight

The clean macOS build post-processes the Unity `Info.plist` before app validation/signing: `LSAppNapIsDisabled=true` keeps tile streaming alive while Liftoff owns focus, and automatic/sudden termination are disabled because the viewer is a companion process. This is applied to both architecture builds.

Research place snapshots, `first_tile` and `first_full_view` wait for fresh traversal: at least one whole frame with the main tileset unsuspended after the load start, then observed incomplete progress, a newly created main tile, or 5 s settled at 100% (time while the tileset is paused does not count). `first_origin_ground` samples from the second frame after the move, calling `Physics.SyncTransforms()` first so old-place colliders cannot answer from their pre-move pose. Capture uses active main-tileset tiles within 100 km of the origin (snapshot tiles never count). A capture replaces an existing manifest only when it lists at least as many tiles as the existing one still has on disk; manifests are never unioned, because every snapshot tile refines ADD at zero error and two different tile cuts would draw overlapping detail levels. Manifests saved by builds before this fix can hold the previous place's tiles; delete `research-tile-cache/snapshots/` once. When a snapshot is shown outside Home, the main tileset is suspended until `snapshot_ready` or 10 s, whichever is first (physics on, the snapshot became ready only with the main full view: 22.5 s vs 0.48 s without physics meshes). The app also re-seals the bundle ad hoc after the `Info.plist` edit when Unity left a sealed signature (`Contents/_CodeSignature`).

The Viewer uses Unity 2022.3.62f3, Cesium for Unity 1.26.0, the Built-in Render Pipeline in Gamma color space and Mono. Both platforms generate a blank scene in a build copy with real shared files. To prevent shader stripping, `BuildViewer` adds `Standard`, `Sprites/Default`, `Unlit/Color` and the [four custom shaders](GLOSSARY.md#16-the-parts-of-the-viewer) to Always Included Shaders. A missing shader produces a build warning. Check rendering with a clean `viewer+tour` build on the physical Mac.

Steam's current Liftoff store page lists macOS and Apple Silicon M1 system requirements ([Steam: Liftoff FPV Drone Racing](https://store.steampowered.com/app/410340/Liftoff_FPVDrones/)). Use the official BepInEx **5.4.23.5 stable release**, asset `BepInEx_macos_universal_5.4.23.5.zip`. This release specifically fixes a Unity 2022.3.62f3 compatibility issue, matching this repo's editor pin ([BepInEx 5.4.23.5 release](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5)). The official BepInEx v5 guide describes macOS Mono support and says the game root is the directory containing `<Game>.app` ([BepInEx v5 install guide](https://docs.bepinex.dev/v5.4.16/articles/user_guide/installation/index.html)).

The loader is universal. In the official `BepInEx_macos_universal_5.4.23.5.zip`, `libdoorstop.dylib` contains both `x86_64` and `arm64` slices. Patrick reports the installed Liftoff executable is universal (`x86_64` and `arm64`) and that BepInEx already loads when launched with the bundled `./run_bepinex.sh`. No forced architecture is needed or recommended. Managed plugin DLLs are architecture-neutral IL.

`./build.sh` builds the Viewer with Metal and defaults to native `arm64` on Apple Silicon and `x86_64` on Intel. Pass `--viewer-arch arm64|x86_64` to select either architecture explicitly. An x86_64 Viewer runs under Rosetta 2 on Apple Silicon. The Viewer talks to the plugin over UDP on localhost, so the two processes can use different CPU architectures.

## Viewer build

From a Mac with the exact pinned Unity Editor installed and licensed, run from the repository root. The local script builds an isolated project copy, so the original Unity Editor can stay open. The known Editor executable is `/Applications/Unity/Unity.app/Contents/MacOS/Unity`. If Unity is installed under Hub or another custom location, pass that installation’s executable path explicitly:

```sh
./build.sh --unity "/Applications/Unity/Unity.app/Contents/MacOS/Unity" \
  --game-root "$HOME/Library/Application Support/Steam/steamapps/common/Liftoff"
```

The wrapper calls the isolated build script, which copies shared `.cs` and `.meta` files into a clean Unity project copy and refuses copied key patterns. It checks that the executable contains exactly the requested architecture slice, scans the completed app, then replaces the stable output using a same-volume staging app and rollback rename. Failed builds preserve the previous output and retain the temporary Unity log. The key is read at runtime from `GOOGLE_MAPS_KEY`, `~/Library/Application Support/LiftoffPassthru/viewer.json`, or a `google_maps_key.txt` beside the player app. Never put credentials in Unity assets, scenes, project settings, or the app bundle.

Use `./build.sh --viewer-only` to build the Viewer without the plugin prerequisites. On the physical Mac, the [Viewer UI tour watcher](../README.md#viewer-ui-tour-on-macos) accepts `viewer+tour` for the same build followed by a tour, `build+tour` for a plugin and Viewer build followed by a tour, and `tour` for the pinned app. Each mode accepts an optional second-line window size. The watcher pins an existing app at startup and replaces the private copy after a successful build. If the app is missing, start with a build request. The watcher gives builds 900 seconds and tours 210 seconds by default. Use `--timeout 150` for the Run 4 target. View build output in `Build/.harness/build.log` and request results in `Build/.harness/done`. For a timed-out tour, check `Build/.harness/Player.log` for `Arena props placed` and individual `ArenaPerf` rows. The Viewer saves `Build/.harness/out/report.json` after the Fulton views, so a passing interim report can precede a later timeout. Check `done` for the final exit code and timeout status. Use a trusted checkout and avoid concurrent changes to the shared harness files and Viewer output paths.

For the three cloud screenshots, the tour requires 100% live progress and a stable view and geometry for 2.0 s. It allows up to 120 s for the first view to settle and 15 s for each later view. It logs the geometry signature (`sig`) in `Build/.harness/Player.log`. The tour rechecks the [settlement conditions](GLOSSARY.md#26-tests-and-checks) immediately before capture. The separate screenshot write deadline is 8 s.

For a direct batch build, use the same Editor executable path shown above (the original Editor can remain open). The isolated script defaults to `x86_64` when called directly and accepts `LIFTOFF_VIEWER_ARCH=arm64`. The Editor also exposes **Viewer > Build macOS app (Intel x86_64)**. For batch mode in an open/linked clean project:

```sh
"/Applications/Unity/Unity.app/Contents/MacOS/Unity" \
  -batchmode -quit -buildTarget OSXUniversal -projectPath "$PWD/src/GoogleEarthViewer" \
  -executeMethod LiftoffPassthru.BuildViewer.BuildMacFromCommandLine \
  -logFile "$PWD/macos-viewer-build.log"
```

The batch entry writes `src/GoogleEarthViewer/Build/LiftoffViewer-macOS/Liftoff Earth.app`; use the clean-copy script for reproducible builds. Windows remains **Viewer > Build Windows exe**, `BuildFromCommandLine`, `tools/build_viewer.ps1`, StandaloneWindows64 and D3D11.

## BepInEx and plugin on macOS

1. Use the official BepInEx **5.4.23.5** `BepInEx_macos_universal_5.4.23.5.zip` release asset (it includes `run_bepinex.sh`). Extract its contents into the game root, the directory containing `Liftoff.app` (adjust for your Steam library):

   ```sh
   GAME_ROOT="$HOME/Library/Application Support/Steam/steamapps/common/Liftoff"
   ```

   The script documents `executable_name` as the `.app` directory name on macOS; set `executable_name="Liftoff.app"` in the script and mark it executable (`chmod +x "$GAME_ROOT/run_bepinex.sh"`). To launch from Terminal:

   ```sh
   cd "$GAME_ROOT"
   ./run_bepinex.sh
   ```

   Do not wrap it in `arch`. On Apple Silicon the script itself sets `ARCHPREFERENCE="arm64,x86_64"` and launches the game through `arch -e DYLD_INSERT_LIBRARIES=...`, so a universal game does not inherit an x86_64 architecture from its parent process.

   For Steam, the BepInEx Steam interop guide's macOS instructions use the script's **quoted absolute path**, not the Linux-style `./run_bepinex.sh` ([BepInEx: Steam interop](https://docs.bepinex.dev/articles/advanced/steam_interop.html)). Print the exact Launch Options line:

   ```sh
   cd "$GAME_ROOT"
   printf '"%s/run_bepinex.sh" %%command%%\n' "$PWD"
   ```

   Paste the printed line (for example `"/Users/you/Library/Application Support/Steam/steamapps/common/Liftoff/run_bepinex.sh" %command%`) into Liftoff's Steam **Properties > General > Launch Options**. The quotes are required because the default Steam path contains a space. Do not use the Windows `winhttp.dll`, Doorstop config, `install.bat`, or Windows loader package on macOS.
2. Build the plugin against the actual game and loader assemblies. The project defaults to the Windows VM path and must receive actual Mac paths. Example layout variables (inspect the app first):

   ```sh
   APP="$GAME_ROOT/Liftoff.app"
   dotnet build -c Release src/LiftoffPassthru/LiftoffSide \
     -p:LiftoffDir="$GAME_ROOT" \
     -p:LiftoffManagedDir="$APP/Contents/Resources/Data/Managed" \
     -p:LiftoffBepInExDir="$GAME_ROOT/BepInEx" \
     -p:DeployLiftoff=false
   ```

   Confirm the real `Managed` path and required `BepInEx/core` assemblies before compiling; Unity versions can lay out Mac player data differently. `LiftoffDeployDir` is available as an explicit override. Reference checks never deploy by default off Windows.
3. Install only the resulting managed DLL outside the app bundle:

   ```sh
   tools/install_plugin_macos.sh \
     src/LiftoffPassthru/LiftoffSide/bin/Release/net472/LiftoffPassthru.Liftoff.dll \
     "$GAME_ROOT"
   ```

   It creates `BepInEx/plugins/LiftoffPassthru/` next to `Liftoff.app` and refuses to overwrite an existing plugin DLL. Back up/remove that plugin explicitly before replacing it. Never place the Google key in `Liftoff.app` or BepInEx plugin files.

This project targets **Liftoff** only. The Windows and macOS release archives are built separately and do not bundle BepInEx. A Windows plugin build is not a macOS loader; the managed DLL requires a compatible BepInEx Mono runtime and the game's managed API.

## Shared settings and UDP

On macOS, viewer config/key data and exported model files are shared across Unity and Liftoff using `~/Library/Application Support/LiftoffPassthru/{viewer.json,models}`. On Windows, the path remains `%LOCALAPPDATA%\LiftoffPassthru\...`. This avoids Unity's bundle-local data location and lets the different Unity/Mono processes exchange model files. The `SIO_UDP_CONNRESET` socket control is now called only on Windows; Mac uses normal UDP receive behavior.

## Viewer usability updates (2026-10-24)

The viewer opens on Home, where recent places and **Add new place** provide address and coordinate search and Google Maps URL paste. Expanded URLs are parsed in this order: selected pin `!3d..!4d`, coordinate `query`/`q`, coordinate `/place/` or `/search/` segment, `center`/`ll`, place-name lookup, then camera `@lat,lon` (a view centre, not necessarily a pin). Up to 12 recent places are saved in a separate `recent-places.json`, outside the repo and without the API key. **Choose in Google Maps** opens the current coordinates; choosing the actual pin is a browser round trip (click the pin or use **What's here**, then paste the expanded URL). There is no automatic browser sync. A short link needing redirect resolution is opened in the browser; the viewer does not make arbitrary URL requests. Tile detail presets and UI scale are in Home Settings; the flight view has a Home button and no place picker.

All custom viewer IMGUI uses a shared Retina scale, default 2.0x. Home Settings changes the saved scale from 1.0x through 2.25x in `viewer.json`. Scaled hit targets follow the text. Small windows cap the effective scale to keep the key dialog and Home usable.

The viewer keeps Cesium's `showCreditsOnScreen` enabled and the scene setting is enabled too. Google Maps logo and live data attribution remain visible. The current Cesium Unity integration exposes native full-screen credits, not a documented API for opening the full dynamic attribution in a custom “Data sources” panel. The viewer therefore does not hide, cover, parse, or re-render provider credits; attribution may occupy part of the bottom edge on small viewports.

Home Settings offers **Slow connection**, **Balanced** (default), and **High detail** presets. Each uses a 512 MB Cesium cache. The Viewer caps simultaneous tile loads at 16, subject to the configured limit. These are unmeasured tuning estimates, not benchmarked performance claims. Known former preset tuples migrate once on config load and are saved; genuinely custom `viewer.json` values remain unchanged. Place changes move the georeference while keeping the same tileset alive, allowing Cesium to reuse its in-memory cache. The settings control Cesium refinement and concurrency, not a measured throughput cap. Cesium 1.26.0 exposes optional ancestor/sibling preloads. Ancestor preloading is disabled; sibling preloading stays off in Slow/Balanced and on in the explicit High detail preset. Sibling preloading can improve panning but requests tiles outside the current view. The generated blank build scene starts with a 20 km far plane for the main camera. Cesium also uses a disabled downward camera for culling and level of detail around the flight focus. The main tileset enables frustum culling with a separate screen-space error outside the camera views. Cesium hierarchy and coarse ancestor tiles are expected during refinement; the diagnostics do not expose queued URLs or byte counts. F3 shows frame timing, view-load progress, first tile and first usable origin-ground times, active tile primitives, CPU raycast cache count, PhysX collider count (zero), and the main camera far plane while in flight. Progress percentage is not a byte percentage, and FPS alone does not identify a network bottleneck.

### Reproducing slow local ground arrival

Use an offline test session and a fixed Manhattan coordinate, for example `40.7484, -73.9857`. Select **Slow connection**, leave camera and window size fixed, and record F3 after each load. Record whether the run is cold or warm and the network conditions. For a cold run, start a fresh viewer process and use the machine's normal Cesium cache state; do not add a custom cache or delete provider-managed data. For a warm comparison, repeat the same place in the same process. Capture the first tile time, first usable origin-ground time, raycast cache count, main camera far plane, view progress, and frame timing along with the viewer's `Player.log`. Do not include the key or full tile URLs in shared logs. Repeat each condition several times before drawing conclusions. This protocol has not been run here, and no load-time or performance improvement is claimed.

Tile collision streaming and Viewer-side ground and launch sampling use active Cesium tile primitives with enabled renderers and readable triangle meshes. The Viewer raycasts mesh triangles on the CPU, and Liftoff builds the physics colliders from the streamed meshes. Cesium for Unity 1.26 (the pinned version) already deactivates the game objects of tiles it stops rendering, so this filter is defensive. It is not a fix for a confirmed hidden-LOD bug. The viewer does not use `renderer.isVisible`: that is camera-dependent and would drop offscreen collision under the drone. Liftoff's multipart object-frame receiver tracks signed 32-bit part indices/counts, ignores stale and duplicate parts, rejects malformed or truncated parts, and updates collider scale. A frame missing a part removes nothing. Google's photogrammetry can still contain detached or warped geometry that collides; F3 shows local counters, not proof that every artifact is solved.

### Hold reasons (review fix, 2026-10-24)

The drone is held still (kinematic, zero velocity) for two different reasons. The viewer always shows which one on screen:

- **LAUNCH HOLD**: the drone is spawned, ground is known, and it waits for you. Raise the throttle past idle to launch.
- **DATA HOLD (viewer)**: the viewer is still sending tile meshes under or near the drone (within 15 m of it and of the ground point below it), or Liftoff re-asked for one of those meshes within the last second.
- **DATA HOLD (Liftoff)**: Liftoff has had no Ground message for more than 1 s, or the host reports no ground under the drone yet.

Earlier builds held flight whenever Liftoff re-requested *any* mesh within 120 m, cleared the whole mesh cache at 3000 entries, and cast the ground ray from 300 m up, so it could land on a roof above the drone. Each of these could freeze the drone mid-flight until you wiggled it free. Now:

- The hold only considers meshes Liftoff was told about in the last Objects frame, under or near the drone.
- The ray starts 2 m above the drone and falls back to 300 m only if it misses.
- The cache trim keeps listed and queued meshes.

Limits that remain:

- There is no receiver acknowledgement. "Sent" is the best evidence the viewer has, so a lost datagram shows up as a brief re-request hold.
- Large meshes (20000 triangles or more) are baked asynchronously in Liftoff and can leave a short collision hole.
- A NeedMesh that crosses a blob already in flight can still cause a brief hold.

These causes were inferred from code and have not been reproduced in flight.

Rebuild both deliverables before testing this update:

```sh
./build.sh
```

For an explicit install after both builds succeed, close Liftoff and run `./build.sh --install`. The wrapper moves an existing DLL to a unique timestamped path under `GAME_ROOT/plugin-backups/`, then invokes the installer; if install fails it restores the prior DLL. Without `--install`, no game files are changed. With the default Steam location:

```sh
./build.sh --install
```

The wrapper validates `Liftoff.app/Contents/Resources/Data/Managed` and `BepInEx/core/BepInEx.dll` before building. Keep the existing Steam BepInEx launch setup unchanged. Keep the existing offline-only flight procedure; this VM has not run Unity or Liftoff and no performance or flight result is claimed.

## Prior review and current build correction

Sequential review of `4f8f0bd` and `eb4ba52` against `origin/main`. Findings and fixes:

1. **Editor compile break (Windows regression).** `BuildFromMenu` still used the removed `OutDir` constant (CS0103). One compile error in `Assets/Editor` disables the whole Editor assembly, so the Windows menu, `BuildFromCommandLine` and `build_viewer.ps1` would also have failed. Fixed to `WindowsOutDir`.
2. **Unity API that does not exist.** `PlayerSettings.SetArchitecture(BuildTargetGroup.Standalone, (int)StandaloneArchitecture.x86_64)` names a type that is not in the Unity 2022.3 editor API, which also breaks compilation. Replaced with `EditorUserBuildSettings.SetPlatformSettings(BuildPipeline.GetBuildTargetName(BuildTarget.StandaloneOSX), "Architecture", "x64")`, read back before building (the build fails if it did not take). The string API avoids a compile dependency on the Mac build-support module, so a Windows editor without that module still compiles. The setting name and value come from Unity's macOS `UserBuildSettings` behavior and are **not compiled or run here**. The script's `lipo` check is the backstop if Unity ignores them.
3. **Key scan silently skipped.** `build_viewer_macos.sh` used `rg`, which is not on `/bin/sh`'s PATH on this VM (`command -v rg` exits 1) or on stock macOS. A missing tool made the `if` false, so the build continued unscanned. It now uses `grep -rlE`, fails closed on scan errors, and scans the copied project (what Unity imports) plus the built app. The log summary also uses `grep`.
4. **Output protection.** An output inside `src/GoogleEarthViewer` would have put the temporary copy inside the project being copied. Such outputs and non-`.app` outputs are now refused before anything is created. Signal traps no longer return into the script after cleanup; `HUP`/`INT`/`TERM` now exit 129/130/143 and the `EXIT` trap keeps the log.
5. **Wrong-architecture app accepted.** The review added a `lipo -archs` check for the then-pinned `x86_64` target. The script now checks the requested architecture. The macOS BepInEx loader is universal.
6. **Installer symlink escape.** A dangling symlink at the plugin DLL path passed `[ ! -e ]`, so `cp` would write through it, for example into `Liftoff.app`. Symlinked `BepInEx/plugins`, plugin folder or DLL paths are now refused.
7. **MSBuild path joining.** The documented `-p:LiftoffDir="$GAME_ROOT"` has no trailing slash, so the defaults made paths like `…/LiftoffLiftoff_Data`. A `-p:` global property cannot be reassigned inside the project, so defaults now join onto `LiftoffRoot = EnsureTrailingSlash(LiftoffDir)`. `V:\` is unchanged on Windows.
8. **Whitespace.** `PlatformPaths.cs.meta` had three trailing-space lines (`userData: `, `assetBundleName: `, `assetBundleVariant: `). `git diff --check origin/main...HEAD` failed on them. Codex's handoff ran only `git diff --check` (working tree vs index, empty when clean), so that check could not see committed lines. The trailing spaces are removed; YAML reads the empty values the same. Unity may write the spaces back on reimport. The other tracked `.meta` files come from `main` and keep Unity's spacing.

Reviewed with no change needed:
- Windows paths: the non-mac branch of `PlatformPaths.DataRoot` is `%LOCALAPPDATA%\LiftoffPassthru`, as before.
- Windows deployment: on by default when `OS == Windows_NT`, off elsewhere.
- Windows build: `Build()` still selects D3D11 and the `.exe` target.
- `setup_viewer_links.sh`: the relative link target is now correct (the old `../../../` target was wrong).
- Shared `.meta` copying: every `Shared/*.cs` has a `.meta`, and GUIDs are unique across `src`.
- Model sharing: the plugin sends the absolute model directory over UDP, and the viewer loads that path, so both only need the same user's Application Support folder.
- Valheim: `ValheimSide.csproj` also compiles `Shared/*.cs`. `PlatformPaths` uses only `System`, so it builds there too.

The earlier review incorrectly claimed the guard compiled because `using System` was present. Patrick's real .NET 10.0.402 build targeting net472 against game DLLs reported `Shared/Wire.cs(99,29) CS0117 Environment has no OSVersion`. CS0117 means `Environment` resolved to some other type. The likely cause is a type named `Environment` in the global namespace of a game assembly: C# looks up global-namespace types before `using` imports, so it hides `System.Environment`. No game assemblies are on this VM, so this diagnosis is inferred, not reproduced. The guard now uses `System.Environment` and `System.PlatformID`. `LiftoffSide/ModelExport.cs` already wrote `System.Environment` and was not in Patrick's error output, which supports the diagnosis. Other `Environment` uses were checked: the remaining Liftoff plugin sources and `Shared` have none; `ValheimTerrain/Autotest.cs` is qualified; `ValheimSide/SelfTest.cs` and the Unity viewer scripts are unqualified but compile against Valheim and Unity references, not Liftoff's.

A follow-up commit briefly told Apple Silicon users to start `run_bepinex.sh` under `arch -x86_64`, calling the loader x64-only. That read the script comment backwards and is removed. The coordinator inspected the official 5.4.23.5 universal archive: `file` shows `libdoorstop.dylib` has both `x86_64` and `arm64`, and `run_bepinex.sh` sets `ARCHPREFERENCE="arm64,x86_64"` and then runs `exec arch -e DYLD_INSERT_LIBRARIES=...` specifically to *avoid* inheriting an x86 parent architecture. Patrick's working launch, plain `./run_bepinex.sh`, is the documented one.

## Checks run on the arm64 VM

Exact commands, from the repository root, after the review fixes:

```sh
python3 -m unittest tools/test_macos_port.py -v
for s in tools/*.sh; do sh -n "$s" && bash -n "$s" && zsh -n "$s"; done
python3 -m py_compile tools/test_macos_port.py
python3 -c "import xml.etree.ElementTree as E; E.parse('src/LiftoffPassthru/LiftoffSide/LiftoffSide.csproj')"
git diff --check                    # working tree
git diff --check origin/main...HEAD # whole branch, committed lines
```

Observed result:
- **16 tests passed**, including one using the real `clang`/`lipo`. It built tiny arm64 and x86_64 executables: the arm64 app was rejected and the x86_64 app accepted.
- The 7 new regression tests **failed on the pre-review commit `eb4ba52`**: rg-free key scan, source-tree output refusal, universal-app rejection, real-lipo check, installer symlinks, undeclared `OutDir`/`StandaloneArchitecture`, and the trailing-slash join.
- All shell syntax checks and the XML parse passed.
- Both diff checks are clean. Before review, `git diff --check origin/main...HEAD` exited 2 on the three `.meta` lines.

Fixture coverage now includes:
- Link script: valid relative symlink and idempotence with spaces; wrong symlink and existing real directory left intact and rejected.
- Build script: refuses existing output, outputs in the source tree and non-`.app` outputs; key in a copied scene refused (with a failing `rg` on PATH) while an excluded root key file is allowed; the fake Unity confirms the isolated Shared directory is real and includes `.meta`; architecture check.
- Installer: requires BepInEx; refuses DLL replacement and symlinks.
- Static source checks: Editor constants, Shared `.meta` pairing and GUID uniqueness, csproj path joining, Windows deployment defaults, Metal and retained D3D11.

These tests **do not compile Unity/C#, run MSBuild, or prove game behavior**. The C# fixes were checked by reading the code and by the static tests only.

Correction pass on 2026-10-24 (`System.Environment` guard, loader architecture and Steam launch docs): the same commands above were rerun, with **16 tests passed**, all shell syntax checks passed, and both diff checks clean. A string-match test for the `Wire.cs` guard was dropped; it only mirrored the source text and could not catch the real failure, which needs the Liftoff assemblies. The guard is verified only by inspection here. The printed Steam Launch Options line was checked by running the documented `printf` in `sh` and `zsh` from a directory with a space in its path; both printed the quoted absolute path followed by `%command%`. No toolchains were installed.

Environment observed on 2026-10-23:
- macOS 26.2 arm64 VM with Python 3, Xcode `clang`/`lipo`, `rsync` and `ditto` present. About 13 GiB free.
- Absent: Unity/Unity Hub, dotnet, Mono, Steam, Liftoff, the Mac game files and the BepInEx loader. No large toolchains or game files were downloaded.
- Not possible as a result: a Unity player build, C# compilation (Editor, viewer or plugin), BepInEx startup, inspection of the real game's architecture, a GPU/Metal run, or a flight.
- `tools/wire_tests.py` was not run because it needs a running Liftoff instance.

## Highest-risk follow-up for overnight review

1. Open the project in Unity 2022.3.62f3 on Windows and on macOS and confirm `Assets/Editor` compiles; it has never been compiled since the port. Then run the clean-copy build and confirm the architecture readback and `lipo` check pass.
2. On a Mac with Liftoff installed, inspect `Liftoff.app` CPU slices, actual Unity Managed directory and BepInEx API versions; compile with those references (confirming the `System.Environment` fix) and check `BepInEx/LogOutput.txt` shows the plugin loaded.
3. Run the Unity 2022.3.62f3 clean-copy build, open the app, verify Metal/Cesium tile streaming and settings/key paths, and check app signing/quarantine behavior without changing system security settings.
4. Install the upstream loader and plugin in a disposable copy, inspect `BepInEx/LogOutput.txt`, validate UDP and model transfer, and perform an actual offline free-flight test before making compatibility claims.
