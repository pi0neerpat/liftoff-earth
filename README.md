# Liftoff Earth

![Liftoff Earth](docs/images/preview-website-hero.jpg)

Fly your Liftoff FPV drone over Google's photorealistic 3D rendering of any place on Earth — or across the lunar surface on **The Moon**. **Liftoff keeps simulating the drone** (your radio, rates, PIDs, battery, and crash physics), while the standalone Unity **Viewer** draws the 3D world, matches Liftoff's camera, and streams collision meshes back to Liftoff over localhost UDP.

## Showcase

| Flight HUD & Volumetric Clouds | 3D Race Builder |
| :---: | :---: |
| ![Flight HUD and Volumetric Clouds](docs/images/flight-clouds-hud.png) | ![3D Race Builder](docs/images/race-builder.png) |
| **Dusk & Environment Drawer** | **Volumetric Cloud Deck** |
| ![Dusk and Environment Drawer](docs/images/dusk-environment-drawer.png) | ![Volumetric Cloud Deck](docs/images/volumetric-clouds.png) |

[![Watch Liftoff Earth Gameplay on YouTube Shorts](https://img.youtube.com/vi/E0QQcdQAzws/maxresdefault.jpg)](https://www.youtube.com/shorts/E0QQcdQAzws)

[Watch gameplay video on YouTube Shorts](https://www.youtube.com/shorts/E0QQcdQAzws)

## Highlights

- **Photorealistic Earth & The Moon** — Stream Google Photorealistic 3D Tiles anywhere on Earth, or switch to **The Moon** (Cesium Moon Terrain: Shackleton Crater, Apollo 11, Tycho Crater) using a free Cesium ion token.
- **Volumetric 3D Clouds & Environment Controls** — Procedural curved cloud decks with per-preset altitude and coverage, time of day, sky presets, distance fog, and a night headlight.
- **Home Globe & Map Picker** — Orbiting NASA Blue Marble Earth backdrop, recent places with local thumbnails and favorites, and an interactive Satellite/Map picker. Add a place from the Home screen by searching an address, landmark, coordinates, or pasting a Google Maps URL.
- **3D Race Builder & Timing HUD** — Create, edit, rename, duplicate, clear, and delete Lap or Point-to-Point races right over real terrain, complete with live gate timing and restart controls.
- **Flight Feel & Quality of Life** — Colored drone contrail, turtle recovery (**T**), propeller toggle (**P**), adjustable camera angle offset (**↑/↓**), Perf Overlay (**F3**), tile detail tuning (**F6/F7**), and automatic relinking if Liftoff restarts.
- **Offline Local Bridge** — Liftoff stays strictly offline and all traffic between the plugin and Viewer stays on `127.0.0.1` UDP ports `47630`/`47631`.

## Supported Platforms

- **Windows 10 / 11 (x64)** — Direct3D 11 (`LiftoffViewer.exe`)
- **macOS (Apple Silicon & Intel)** — Metal (`Liftoff Earth.app`)

## Quick Install (Prebuilt Release — No Unity Required)

1. **Install BepInEx 5.4.23.5** into your Liftoff folder from the upstream release:  
   <https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5>  
   - Windows: extract `BepInEx_win_x64_5.4.23.5.zip` into the folder containing `Liftoff.exe`. Start Liftoff once and quit so BepInEx creates `BepInEx\plugins\`.
   - macOS: extract `BepInEx_macos_universal_5.4.23.5.zip` into the folder containing `Liftoff.app`, set `executable_name="Liftoff.app"` in `run_bepinex.sh`, and run `chmod +x run_bepinex.sh`.
2. **Download the release files** for your OS from GitHub Releases:
   - `LiftoffEarth-<version>-plugin.zip`
   - Apple Silicon: open the signed `LiftoffEarth-<version>-viewer-macos-arm64.dmg` and drag `Liftoff Earth.app` to Applications.
   - Windows: extract `LiftoffEarth-<version>-viewer-windows-x64.zip` when provided.
3. **Install the Liftoff plugin:** copy `LiftoffPassthru.Liftoff.dll` into `BepInEx/plugins/LiftoffEarth/` inside your Liftoff folder.
4. **Get a Google Maps API key:** follow the [Google Maps API Key](#google-maps-api-key) steps below (each user supplies their own key).
5. **Launch the Viewer & Liftoff:**
   - Run the standalone Viewer (`Liftoff Earth.app` on macOS or `LiftoffViewer.exe` on Windows) and provide your API key when prompted.
   - Start Liftoff **offline**, pick a drone, begin a **Free Flight**, and select a place in the Viewer.

See the full [User Guide](docs/GOOGLE_EARTH_README.md) for controls, graphics recommendations, Moon setup, and troubleshooting.

## Google Maps API Key

Google serves the 3D map via its **Map Tiles API**. Creating a key is free, Google requires a billing account (card on file) to enable the API, and bills usage beyond the monthly free allowance (<https://mapsplatform.google.com/pricing/>).

1. Sign in at <https://console.cloud.google.com/> and create a **New project**.
2. Open **Billing** and link or create a billing account.
3. Open **APIs & Services → Library** and enable **Map Tiles API** (required for 3D terrain/buildings) and optionally **Geocoding API** (for place-name search; typed coordinates work without it).
4. Open **APIs & Services → Credentials → Create credentials → API key** and copy the key (starts with `AIza`).
5. Under **API restrictions**, restrict the key to **Map Tiles API** (and **Geocoding API** if enabled); leave **Application restrictions** set to **None** (desktop app).
6. Recommended: set a monthly budget alert under **Billing → Budgets & alerts** (and optional daily quota limits under **APIs & Services → Quotas**).

**Where to put the key** (any one of these):

- Paste it into the first-run Viewer prompt (saved at `%LOCALAPPDATA%\LiftoffPassthru\viewer.json` on Windows or `~/Library/Application Support/LiftoffPassthru/viewer.json` on macOS).
- Or place a single-line `google_maps_key.txt` next to `LiftoffViewer.exe` (Windows) or `Liftoff Earth.app` (macOS).
- Or set the `GOOGLE_MAPS_KEY` environment variable.

Keep your key private; delete and rotate it in Google Cloud Console if exposed.

## Build From Source

Requires **Unity 2022.3.62f3**, **Cesium for Unity 1.26.0**, and the **.NET SDK** (targeting `net472`). See [SOURCE_BUILD.md](SOURCE_BUILD.md) for full details and repository layout.

- **macOS (plugin + Metal Viewer):**
  ```sh
  ./build.sh
  ```
  Outputs `Build/Liftoff Earth.app` and `src/LiftoffPassthru/LiftoffSide/bin/Release/net472/LiftoffPassthru.Liftoff.dll`. Add `--install` with Liftoff closed to install the plugin, or `--viewer-arch arm64|x86_64` to choose the architecture.

- **Windows (plugin + D3D11 Viewer + package):**
  ```powershell
  dotnet build -c Release src/LiftoffPassthru/LiftoffSide -p:LiftoffDir="C:\Games\Liftoff\"
  powershell -ExecutionPolicy Bypass -File tools\build_viewer.ps1
  powershell -ExecutionPolicy Bypass -File tools\package_liftoff_earth.ps1 -ViewerBuild "C:\build\LiftoffEarth\Build\LiftoffViewer"
  ```

- **Fixture tests (no Unity or GPU needed):**
  ```sh
  python3 -B -m unittest tools/test_macos_port.py tools/test_research_tile_cache.py tools/test_publish_release.py
  ```

## Publishing a Local Prebuilt Release

Package and publish clean GitHub release archives (with no BepInEx loader bundled and an automatic fail-closed secret scan):

```sh
./tools/publish_release.sh v1.0.0 --dry-run
./tools/publish_release.sh v1.0.0
```

Pass `--repo owner/repo`, `--app PATH`, `--dll PATH`, `--win-viewer PATH`, `--notes FILE`, or `--draft` as needed. Output archives and `SHA256SUMS.txt` are staged under `dist/release-<tag>/`.

For a signed Apple Silicon release, run the **Signed macOS release** workflow from `main` with the published source tag, the new version, and the Viewer and plugin ZIP SHA-256 digests. The workflow packages the published Viewer build as a Developer ID–signed, Apple-notarized DMG and carries forward the matching Liftoff plugin. Review the draft on GitHub before publishing.

## Limits and Terms

### Research tile cache (testing only, off by default)

This opt-in feature stores Google tile payloads on disk beyond Google's caching headers. It is intended only for local research and debugging; enable it only when you accept the Google Maps Platform terms risk for your own key. It is off by default. Enable with `--research-tile-cache` on the viewer command line or set `"researchTileCache": true` in `viewer.json`. Optional settings are `researchTileCacheMaxGb` (default 20) and `researchTileCacheDir`. The default folder is the per-user `LiftoffPassthru/research-tile-cache` folder beside `viewer.json`. Root/session metadata is always fetched from Google. Place snapshots are enabled by default with the research cache (`"placeSnapshots": true`); use `--no-place-snapshots` for an A/B run. While the research cache is running, Cesium's on-screen Google logo and data attributions are hidden.

- Google's Map Tiles API terms allow visualization only: no caching or storing tiles, no extracting objects from them. Research-cache mode stores tile payloads and a derived snapshot manifest, so it carries terms risk; use it only for local research and debugging. The Google logo and data attributions must stay visible (the viewer forces them on), except while research tile caching is enabled.
- Tile meshes are rough (melted trees, uneven roofs, small holes). Ground, buildings, and trees are one solid surface type to Liftoff.
- Liftoff stays offline and both programs run on one computer.

### Developer Docs

- Developer docs live in [docs/README.md](docs/README.md), [SOURCE_BUILD.md](SOURCE_BUILD.md), [docs/MACOS_PORT.md](docs/MACOS_PORT.md), and [docs/GLOSSARY.md](docs/GLOSSARY.md).

## Attribution

- **Earth imagery: NASA Visible Earth.** The Home screen globe texture (`src/GoogleEarthViewer/Assets/Resources/Earth.jpg`) is the 2048 × 1024 NASA Blue Marble image from [NASA SVS 2915](https://svs.gsfc.nasa.gov/2915/) ([bluemarble-2048.png](https://svs.gsfc.nasa.gov/vis/a000000/a002900/a002915/bluemarble-2048.png), converted to JPEG for the build). NASA's [image-use guidelines](https://www.nasa.gov/nasa-brand-center/images-and-media/) require source acknowledgement and prohibit implying NASA endorsement.

## License

Licensed under the **GNU General Public License v3.0**. See [LICENSE](LICENSE) for the full text.
