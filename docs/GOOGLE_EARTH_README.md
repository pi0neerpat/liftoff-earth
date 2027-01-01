# Liftoff Earth

Fly your Liftoff drone over real places: cities, mountains, coastlines, anywhere Google has 3D photo coverage.

**Liftoff still flies the drone.** Its flight model, your radio and your settings are all Liftoff's own. A small viewer program
draws Google's 3D map around the drone, shows Liftoff's camera view, and gives Liftoff solid ground, buildings and trees to
crash into, using Liftoff's own crash physics.

## What you need
- **Windows 10 or 11 (x64)** or **macOS (Apple Silicon or Intel)** with a graphics card and an internet connection.
- Liftoff (your own copy), run **offline**. Tested with the XHover Skyeliner; other drones may work.
- A Google Maps Platform API key. Each person uses their own. See "Get a Google Maps API key" below.

## Install
1. **BepInEx 5.4.23.5 (the plugin loader).** Download it separately from <https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5>.
   - **Windows:** extract `BepInEx_win_x64_5.4.23.5.zip` into your Liftoff folder (the one that contains `Liftoff.exe`; for Steam: `...\steamapps\common\Liftoff`). Start Liftoff once and quit so it creates `BepInEx\plugins`.
   - **macOS:** extract `BepInEx_macos_universal_5.4.23.5.zip` into your Liftoff folder (the one that contains `Liftoff.app`; for Steam: `~/Library/Application Support/Steam/steamapps/common/Liftoff`), set `executable_name="Liftoff.app"` in `run_bepinex.sh`, and run `chmod +x run_bepinex.sh`.
2. **The Liftoff plugin.** Extract `LiftoffPassthru.Liftoff.dll` into `<your Liftoff folder>/BepInEx/plugins/LiftoffEarth/`.
3. **The Viewer.** On Apple Silicon, open the signed Viewer DMG and drag `Liftoff Earth.app` to Applications. For a local macOS build, move the app to your preferred folder. On Windows, extract the `Viewer` folder containing `LiftoffViewer.exe`.
4. **Your key.** See the next section. The first time the viewer runs it asks you to paste it.

## Get a Google Maps API key
Google serves the 3D map through its Map Tiles API. Creating a key is free, but Google requires a billing account (a card on file) to switch the
API on, and it bills usage beyond a monthly free allowance. Check Google's current prices at https://mapsplatform.google.com/pricing/ . The Viewer opens
a tile session when it starts or rebuilds the Google tileset, including during an automatic retry.

1. Go to https://console.cloud.google.com/ and sign in with a Google account.
2. Create a project: the project menu at the top, **New project**, give it any name.
3. Add billing: **Billing**, then link or create a billing account for the project. This is Google's requirement, not this mod's.
4. Switch on the two APIs: **APIs & Services**, then **Library**. Search for and **Enable** both:
   - **Map Tiles API** (the 3D map)
   - **Geocoding API** (search by place name; typed coordinates work without it)
5. Create the key: **APIs & Services**, then **Credentials**, **Create credentials**, **API key**. Copy the key. It starts with `AIza`.
6. Restrict it (strongly recommended): open the key, under **API restrictions** choose **Restrict key** and tick only **Map Tiles API** and
   **Geocoding API**. Save. Leave the application restriction on **None**, because this is a desktop program.
7. Protect your wallet: **Billing**, **Budgets & alerts**, create a budget (for example 5 USD a month) with email alerts. You can also lower
   the daily limits under **APIs & Services**, **Quotas**.

**Where to put the key** (any one of these):
- **Easiest:** run the viewer and paste it into the box that appears. It is saved at `%LOCALAPPDATA%\LiftoffPassthru\viewer.json` on Windows or `~/Library/Application Support/LiftoffPassthru/viewer.json` on macOS.
- Or make a text file named `google_maps_key.txt` next to `LiftoffViewer.exe` (Windows) or `Liftoff Earth.app` (macOS) with the key as its only line.
- Or set an environment variable `GOOGLE_MAPS_KEY`.

Keep your key private. Don't post it or send it to anyone. If it leaks, delete it in the Google console and make a new one.

## Liftoff graphics settings
Liftoff's own graphics settings can bleed through into the picture. In Liftoff's graphics settings, **turn off Ambient Occlusion, Bloom and
Depth of Field** before you fly.

On Windows laptops with two graphics chips, open Windows **Settings, System, Display, Graphics** and set both `Liftoff.exe` and `LiftoffViewer.exe` to
**High performance**.

## Fly
1. Start Liftoff **offline**, pick the drone, and start a **Free Flight** on any level. Leave it running.
2. Start `LiftoffViewer.exe` (Windows) or `Liftoff Earth.app` (macOS). Click into it once so it has the keyboard.
3. The Home screen shows recent Earth places and **The Moon** in one list, with **+ Add place** above it and Settings over an orbiting-Earth backdrop. A separate right-side Home card can show a locally generated 16:9 thumbnail for the selected recent place. These images live in the per-user `place-thumbnails` folder and are separate from the research tile cache, so clearing cached tiles keeps them. Removing a place removes its thumbnail. Choose **Fly now** on a recent place card to enter Flight immediately, or select the card to open its preview. The preview fits the launch area above the map credits. In the preview, move the launch pin within the outlined 6 km × 6 km square, or reset it to the saved place and choose **Fly now** for Free Flight. Select a saved race row to see its gates on the map or use its **Start** button to race at the original place. **Satellite** uses Google imagery and **Map** shows street maps, with OpenStreetMap available as a fallback for Map. Use **+ Add place** to search an address, landmark, coordinates like `48.8584, 2.2945`, or paste a Google Maps URL. Expanded links are read locally in this order: the dropped pin (`!3d..!4d`), then coordinates in `query`/`q`, a `/place/` or `/search/` path segment, or `center`/`ll`. If none of those has coordinates, a place name from the query or path is looked up with Google search. Only if there is no name does the viewer use the `@` map view centre. A location selected through Google Maps takes a browser round trip: open Maps, click a pin or use **What's here**, then paste its expanded URL into the map picker. There is no automatic browser-to-viewer sync. Open Home Settings to change tile detail, enable the research tile cache or open the cache folder.
4. Choosing a place automatically links Liftoff once it is in an offline Free Flight and the launch spot is ready. The drone appears about 1.5 m above the ground and stays still. The goggles come on automatically.
5. Raise the throttle on your radio. The drone launches. Fly with your radio as usual. Liftoff reads it even while the viewer is in front.
6. Press **Esc** in Flight to open the pause drawer on the left. The Viewer holds the drone in Liftoff and freezes the camera and drone proxy. Choose **Resume** or press **Esc** to resume and restore the previous goggles state. **Reset Drone** returns to the launch spot and resumes. **Home** unlinks Liftoff and opens Home. In the race builder, **Esc** cancels an active rename or returns to the pause drawer. On Home, **Esc** closes the active picker or confirmation. Use **Quit** at the upper-right corner to close the Viewer.

On Earth, you can fly in a **3 km × 3 km square** centered on the initial launch area. A grid fades in within 300 m of an edge, and the HUD warns you within 120 m. The drone can hit the boundary. If you end up outside, fly back in or press **R** to reset. Click-to-teleport works only at least 15 m inside the boundary. These limits don’t apply on the Moon.

In **Flight → Display & Performance**, use **Detail Level** to adjust map detail. Flight also contains the FPS counter, performance overlay, propeller visibility and race controls.

The Viewer uses Unity’s Built-in Render Pipeline. Open **Environment** to adjust time of day, sky, distance fog and the night headlight. On Earth, choose **Partly Cloudy** or **Overcast** for clouds. **Clear**, **Hazy** and Moon flights have no clouds.

The Viewer follows Liftoff's camera in world space when the pilot uses an external view and preserves local camera articulation in FPV. A colored contrail follows the drone, pauses with Flight and clears on reset, unlink, teleport or place change. The shortcut reference sits in the lower-right corner while paused. In Flight, the lower-center HUD shows the map loading bar and a single status line as needed, with two stick indicators at the bottom when the goggles are on. The bar advances without dropping and hides for the rest of the load once it reaches 95% or the Viewer records completion. A new load starts the bar again. Speed and altitude sit in a spaced column inset from the right edge. The compact **Perf Overlay** appears near the top in Flight and below the timer and notices during a race. It hides while the race manager or builder is open.

Open **Race Builder** from the **Flight** tab to manage the saved races for the current place. The manager lists the most recently edited race first and shows each race's gate count and Lap or Point-to-Point mode. Create a race or open an existing one to edit its gates. The builder has separate panels for the gate list and selected gate. Use **Place Gate** to build the course, **Save** to keep it and **Start Race** to fly it. Click a race name to rename it and press **Enter** to save the name. Use the row controls to start, duplicate, clear, or delete a race. During a race, **Restart** starts the run over at Gate 1.

| Key | What it does |
|---|---|
| Esc | Open the pause menu or resume |
| L / Insert | Link manually at the current place |
| G / Home key | Toggle goggles manually |
| Left click at the cyan arrow | Set a new launch spot and relink. The goggles hold their last view for up to 1 second, then switch to the pilot spot if the drone is still waiting to spawn. |
| R / PageUp | Drone back to the launch spot |
| U / End | Unlink manually |
| ↑ / ↓ | Raise or lower the goggles' camera angle offset by 5°, from −45° to +60° |
| T | Turtle recovery |
| P | Toggle propellers |
| B | Open the race builder |
| F5 | Retry the map after an error |
| F10 | Self-test: needs Liftoff in a free flight, hands off the sticks (about a minute) |

The camera angle offset is saved in `viewer.json` as `cameraAngleOffset`. The letter keys are for compact keyboards where Insert, Home, PageUp and End need Fn or NumLock. The manual link, goggles, reset and unlink bindings are ignored during pause, key entry, or while a Home text field has focus.
To pick other keys, set `keyLink`, `keyGoggles`, `keyReset` or `keyUnlink` to a Unity key name in `viewer.json`.
If Liftoff closes or restarts while you are linked, the viewer drops the link and relinks by itself when Liftoff is back in a free flight.

## Try greenery in Golden Gate Park

With **Tile cache** off in Home, load **37.7718, -122.4750** in San Francisco and open **Pause → Environment → Arena**. **Off** shows the original map. **Trees** uses Clip+ExG. **Modular** replaces the ground and buildings with a terrain model and OpenStreetMap buildings. **Hybrid** keeps Google city blocks intact and adds trees and shrubs only in parks, more than 2.5 m from building footprints. Both arena modes add grass only on park ground. They also add double-yellow markings on major roads and concrete aprons beside buildings. They blend back into the map over the outer 25 m.

Press **F8** to open **Debug / Perf**. The menu shows arena draw calls, active tiles and the counts of trees, shrubs and grass tufts drawn. **Phase 3 Tile Streaming** follows the camera with a 3×3 grid in Modular and Hybrid. The ground blends into Google terrain along unloaded edges. Turn streaming off to use only the original pack. Streetlights and parked cars cast real-time shadows within 65 m when shadows are enabled. Benches and hydrants keep their contact shadows. Use **Foliage** to switch between scanned plants, legacy plants and no plants. Modular and Hybrid use **Clean Arena Collisions** by default. Hiding plants leaves tree trunks collidable. Turn off **Clean Arena Collisions** to return to the original Google collision meshes.

Fulton takes priority where the two packs overlap, including the original park center. To try the original park modes, load **37.7660, -122.4750** in the southern part of the park. Open **Pause → Environment** and scroll to **Greenery**. While **Preparing ground...** appears, the Viewer is matching terrain heights to the loaded map. When **4,201 trees** appears, choose a mode.

- **Original** shows the Google map as supplied. This is the default.
- **Overlay** adds trees, shrubs and grass alongside the original vegetation.
- **Clip** also hides parts of the original canopy and fills exposed gaps with a forest floor.
- **Clip+ExG** uses color to limit what Clip hides. It can leave patches of canopy or hide green and dark objects.

The demo covers a 1,024 m square. The original canopy gradually returns from 450 to 550 m away. The choice lasts only for the current session and resets when you leave the area or reload the map. The research tile cache and Moon are unsupported.

**The original park modes are cosmetic.** Liftoff still uses the original streamed collision meshes. You can hit a hidden tree or fly through a visible replacement.

## Fly on the Moon

On Home, choose **The Moon** card in the place list to open the landing site picker, then choose **Shackleton Crater**, **Apollo 11 (Sea of Tranquility)**, or **Tycho Crater**. The Viewer streams Cesium Moon Terrain (NASA LRO 3D Tiles, Cesium ion asset `2684829`) on a lunar ellipsoid with a radius of 1,737,400 m and a black space sky.

The Moon requires a free Cesium ion access token. Paste it into the Moon panel and choose **Save token** to store it in the per-user `viewer.json`. You can also supply it at startup through `CESIUM_ION_TOKEN`, the `cesiumIonToken` field in `viewer.json`, or `cesium_ion_token.txt` in the same location as `google_maps_key.txt`. The Viewer masks the token in diagnostics and never logs its value.

## Troubleshooting
- **"Start Liftoff in Free Flight"** or **"Start a Free Flight in Liftoff"**: Liftoff must be running, offline, in a Free Flight (not the menus), with the plugin installed. Check
  `<Liftoff folder>\BepInEx\LogOutput.log` for a line starting `Liftoff Passthru`.
- **Nothing happens when I press L**: the viewer window needs the keyboard focus (click it), and the key box or search box must be closed.
- **The drone never appears**: wait for ground around the launch spot to load. If the place has no 3D coverage (open sea, some countryside), try another place.
- **"Google rejected the key"**: both APIs enabled? Billing on? Key restrictions allow Map Tiles API? Press F5 to retry.
- **"Refreshing 3D tiles"** means the Viewer has scheduled an automatic retry. On Earth, eligible failures retry after 2, 10 and 30 seconds, with up to three attempts in five minutes. If the Viewer displays **"F5 retries"**, press F5 to retry manually.
- **The drone doesn't launch when I raise the throttle**: arm it as you normally would. The viewer needs the motors to spin up past idle.
- **Port in use**: only one viewer at a time. The link uses UDP ports 47630 and 47631 on your own PC; nothing leaves it.
- The **FPS Counter** appears in the upper-left corner of Flight by default. Change it in the pause menu’s **Flight** tab. The Viewer saves your choice.
- **Slow loading or stutters**: choose **Slow** in Home Settings on a limited connection. **Balanced** is the default; **High detail** uses finer tiles and a larger in-memory cache. These are rendering/request controls, not a network speed test. **Perf Overlay** shows tile load progress, elapsed time, Viewer FPS and nearby collision stream counts while in Flight; it does not report measured bandwidth. The launch gate waits for ground at the chosen place and stable nearby heights, not 99.9% progress across the entire tileset.
- **Phantom collision near buildings or empty air**: the viewer streams colliders from enabled, rendered Cesium tiles only, and uses the same rule for ground and launch sampling. Cesium already disables tiles it is not drawing, so this is a safety check. Google's photogrammetry can still contain detached or distorted geometry that collides. **Perf Overlay** shows active Cesium tile primitives and the Viewer’s CPU raycast mesh cache. Liftoff builds the physics colliders from the streamed meshes.
- **The drone is held before takeoff**. Read the status in the lower center of Flight view. Once you launch, missing ground reports no longer freeze the drone.
  - **Raise throttle to launch** means the drone is waiting at the launch spot.
  - **Loading ground…** means the Viewer is preparing the collision meshes.
  - **Waiting for ground…** means Liftoff has no fresh ground report. Check that the Viewer is still running and linked.

  A data hold should clear by itself within a second or two. If it does not, press **R** and note the status for a bug report.
- **Below terrain — press R to reset** means the Viewer found loaded terrain above the drone and no ground below it. Press **R** to return to the launch spot.
- **Pictures look washed out or blurry**: see Liftoff graphics settings above.

Home Settings saves the selected preset in the per-user `viewer.json` alongside the existing key and Viewer settings. Balanced uses 10 px screen-space error for the camera view and 32 px outside it. Slow connection uses 16 px and 48 px. High detail uses 5 px and 32 px. The Cesium cache budgets for Slow connection, Balanced, and High detail are 1,024 MB, 2,048 MB, and 3,072 MB, respectively. All three presets leave sibling preloading off. The Viewer caps concurrent loads at 16 throughout the flight, or fewer if configured. Changing presets starts a fresh load. Known former preset settings migrate automatically, and custom settings keep their values. The Viewer targets 60 FPS with vertical sync, MSAA, and shadows disabled. Cesium uses downward and rear coverage cameras to prioritize nearby ground and terrain behind the drone. Startup widens tile coverage in stages, giving nearby ground up to 12 seconds in the first stage. On Earth, the steady tile radius follows the flight focus at 2.4–3.5 km based on the visibility setting and retains terrain around the launch origin while nearby. The Moon has no steady distance cap. **Perf Overlay** shows tile, CPU raycast cache and stream counters. The Viewer keeps Google tile data in memory by default. The research tile cache is opt-in.

Earth terrain blends into the horizon with distance fog. The sky presets set 3D cloud cover and visibility. **Partly Cloudy** shows cumulus with bright tops and flat, shaded bases. **Overcast** shows a textured stratocumulus deck with blue-grey undersides, brighter crests and occasional breaks. The time-of-day setting changes the clouds’ lighting. The Moon has no clouds.

The Viewer keeps up to 12 recent Earth places in `recent-places.json` in the per-user data folder. Each card shows its coordinates, last visit and cache status. Use the star to favorite a place. An empty active research tile cache shows **Cache on · empty**. If the Viewer cannot start the requested cache, the card shows **Cache unavailable**. The trash can is enabled when the card reports cached bytes. Use it to clear those tiles while keeping the place. Use the close icon and confirm **Remove** to delete the place and its cached tiles. Home Settings shows the total cache size on disk and opens the cache folder. A history write failure is shown in the status line. For links with no directly supported coordinates, the viewer opens the URL in your browser and copies that URL to the clipboard; choose a pin or **What's here** in Google Maps and paste the expanded URL back. Short links that require redirect resolution must be expanded in the browser because the viewer does not fetch arbitrary URLs.

## Good to know
- If the viewer closes or crashes while you are linked, Liftoff notices after about 10 seconds and gives you its own level back by itself.
- Keep Liftoff **offline**. BepInEx is not meant for online or multiplayer play; don't use this in a multiplayer room.
- Google's terms apply to Earth tiles. The Google logo and data credits stay visible except in opt-in research cache mode, which stores Earth tiles. The Moon uses Cesium ion and keeps lunar data credits visible.
- The Viewer uses your Google Maps API key for Earth tiles and place search, and your Cesium ion access token for Moon tiles. The Liftoff link stays on your PC.
- To uninstall: delete `BepInEx/plugins/LiftoffEarth` from your Liftoff folder. To remove BepInEx entirely, delete `winhttp.dll`,
  `doorstop_config.ini`, and `BepInEx` on Windows — or `run_bepinex.sh`, `libdoorstop.dylib`, and `BepInEx` on macOS — from your Liftoff folder.
