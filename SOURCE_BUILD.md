# Maintaining and building from source (Windows & macOS)

Repository layout (see also `README.md`, `docs/GOOGLE_EARTH_README.md`, `docs/DRONE_CONTRACT.md`):

| Path | What |
|---|---|
| `src/GoogleEarthViewer/` | Unity project (the Liftoff Earth Viewer). `Assets/` (with `.meta`), `Packages/`, `ProjectSettings/` |
| `src/LiftoffPassthru/LiftoffSide/` | BepInEx plugin for Liftoff (net472) |
| `src/LiftoffPassthru/Shared/` | Wire protocol + model file code, compiled into the plugin **and** the Unity project |
| `build.sh`, `tools/` | Build, package, release, and test scripts |

## Versions
- Unity **2022.3.62f3** (built-in render pipeline, Mono)
- Cesium for Unity **1.26.0** from the scoped registry `https://unity.pkg.cesium.com` (see `Packages/manifest.json`; resolved by Unity Package Manager)
- BepInEx **5.4.23.5** (Mono) installed separately into Liftoff; the plugin references game DLLs via `LiftoffDir` MSBuild properties (`HintPath`s, not in the repo)
- Python 3 for fixture tests and wire tests

## Unity viewer, first open
1. Create the shared-code link (Unity needs `Assets/Shared`):
   - Windows: `powershell -File tools/setup_viewer_links.ps1` (junction)
   - macOS/Linux: `sh tools/setup_viewer_links.sh` (symlink)
2. Open `src/GoogleEarthViewer` with Unity 2022.3.62f3 (Windows, Apple Silicon, or Intel editor).
3. Provide your own **Google Maps API key** (Map Tiles + Geocoding APIs enabled). It is never stored in the repo: pasted at first run, saved outside the project (`viewer.json` under the user's local app-data folder) or read from env `GOOGLE_MAPS_KEY`.

## Build
- **Windows:**
  ```powershell
  dotnet build -c Release src/LiftoffPassthru/LiftoffSide -p:LiftoffDir="C:\Games\Liftoff\"
  powershell -ExecutionPolicy Bypass -File tools\build_viewer.ps1
  powershell -ExecutionPolicy Bypass -File tools\package_liftoff_earth.ps1 -ViewerBuild "C:\build\LiftoffEarth\Build\LiftoffViewer"
  ```
- **macOS:** `./build.sh` builds the net472 Liftoff plugin and macOS Viewer with Metal at the stable path `Build/Liftoff Earth.app`. It defaults to `/Applications/Unity/Unity.app/Contents/MacOS/Unity` and the standard Steam Liftoff folder; use `./build.sh --help`, `--unity`, `--game-root`, `--viewer-arch`, `UNITY=...`, or `GAME_ROOT=...` to override. The Viewer defaults to native `arm64` on Apple Silicon and `x86_64` on Intel. Use `--viewer-arch arm64|x86_64` to override the default. ARM64 builds require a Unity Editor with macOS ARM64 build support. The viewer uses an isolated persistent Unity project and `Library` cache in `Build/liftoff-viewer-cache`, while syncing authored sources and removing stale authored files before each build. Authored and filtered Shared syncs compare content checksums, so same-size changes with preserved mtimes are copied. The first build initializes the cache; later builds reuse Unity's cache, with no timing guarantee. Pass `--clean-viewer` to discard the viewer cache for a cold rebuild; the previous completed app is kept until a replacement succeeds. Build and runtime logs include Unity's build GUID for matching one app build across those logs; the GUID identifies a build, not its source revision or source contents. Build logs go to `Build/logs/`. Plugin deployment is disabled unless `--install` is passed; `--install` requires Liftoff closed and keeps an old plugin backup under `plugin-backups/`, outside BepInEx's scan tree. See [docs/MACOS_PORT.md](docs/MACOS_PORT.md).
- **Local GitHub Release:** `./tools/publish_release.sh <tag>` packages the plugin DLL and Viewer app(s) with no BepInEx loader bundled, runs a fail-closed secret scan, generates `SHA256SUMS.txt`, and publishes via `gh` (pass `--dry-run` to inspect first).

## Platform-specific details
- `Assets/Editor/BuildViewer.cs` builds both StandaloneWindows64 / D3D11 (`LiftoffViewer.exe`) and StandaloneOSX / Metal (`Liftoff Earth.app`).
- `tools/*.ps1`: PowerShell build and packaging scripts for Windows; `Assets/Shared` is a Windows junction when opened directly on Windows.
- Shared config and model paths use `%LOCALAPPDATA%\LiftoffPassthru` on Windows and `~/Library/Application Support/LiftoffPassthru` on macOS via `PlatformPaths`.
- The Liftoff plugin talks to the Viewer over UDP on `127.0.0.1` ports `47630`/`47631`.

## macOS viewer build details

`./build.sh` is the normal entry point. It builds the net472 Liftoff plugin and an isolated Unity 2022.3.62f3 macOS app with Metal, keeps credentials outside the app bundle, and writes logs under `Build/logs/`. The first viewer build initializes `Build/liftoff-viewer-cache`; later builds reuse Unity's `Library` cache while syncing authored project files and deleting stale authored files. When invoked directly, `tools/build_viewer_macos.sh` defaults to `x86_64` and accepts `LIFTOFF_VIEWER_ARCH=arm64` to build for Apple Silicon. Use `./build.sh --clean-viewer` (or pass the same option to `tools/build_viewer_macos.sh`) to remove that cache before rebuilding. A shared build lock is acquired before the wrapper writes logs or runs dotnet, preventing concurrent access to the project, cache, stage, and output. The stable viewer path is `Build/Liftoff Earth.app`; each successful build replaces it transactionally and retains a timestamped rollback app beside it. A failed or incomplete Unity build leaves the previous completed app in place. Installation is opt-in with `--install`; it checks Liftoff is closed and puts a prior plugin DLL in `GAME_ROOT/plugin-backups/`, outside BepInEx's plugin scan tree. `./build.sh --help` lists path overrides.
