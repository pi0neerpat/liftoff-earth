# Glossary

Shared vocabulary for talking about this repo. Naming decisions here were accepted by Patrick on 2026-11-09.

- **Tier 1: high-level concepts** (sections 1-9)
- **Tier 2: the bridge protocol** (sections 10-15)
- **Tier 3: Viewer internals** (sections 16-22)
- **Tier 4: build and test** (sections 23-27)

How to read it:

- **Use** is the term to say in chat, issues and commit messages.
- **Avoid** lists words the repo currently uses for the same thing. They are not wrong in old docs, but new writing should not add to the confusion.
- Where a term differs between Windows and macOS, it says so.

---

# Tier 1: High-level concepts

## 1. The product

**Liftoff Earth**
The product. Fly your Liftoff drone over Google's photorealistic 3D map of real places (or the Moon). Liftoff keeps simulating the drone; a separate Viewer app draws the world and gives Liftoff things to crash into.
Avoid: "Liftoff Passthru" for the product (see *Passthru*), "Google Earth viewer" or "Liftoff Google Earth Viewer" for user-facing strings, "the mod" without saying which part.

**Passthru / passthrough**
The architecture: one program (Liftoff) simulates the drone, another program (the Viewer) supplies everything outside the drone and receives the drone's pose every physics step. "Passthru" is also the code name for the bridge code (`src/LiftoffPassthru`) and the per-user data folder (`LiftoffPassthru`). It is an architecture name, not the product name.

## 2. The programs (what runs where)

**Liftoff**
The third-party FPV game (Unity, Mono, Steam). We never modify its files; we load a plugin into it. Run **offline** only.

**BepInEx**
The third-party plugin loader injected into Liftoff. Version 5, Mono. On macOS it is started with `run_bepinex.sh`.

**Liftoff plugin** (code name *LiftoffSide*)
Our BepInEx plugin inside Liftoff (`src/LiftoffPassthru/LiftoffSide`, built as `LiftoffPassthru.Liftoff.dll`). It reports the drone's pose, exports the drone model, swaps Liftoff's level for the world the Viewer provides, and lets Liftoff read the radio while another window has focus.
Avoid: "the mod" (ambiguous), "guest".

**Viewer**
Our separate Unity app (`src/GoogleEarthViewer`). It draws Google 3D Tiles or Cesium Moon Terrain, shows Liftoff's camera view as the goggles, and sends the map's collision geometry to Liftoff. It also owns the Home screen and all place selection. Its `v0.2.3` badge appears in the bottom-right on Home, Flight, Pause and Race Builder, above the hotkeys box on Pause.
File names today: `Liftoff Earth.app` (macOS, with `CFBundleDisplayName` set to `Liftoff Earth` and Home title `Liftoff Earth`), `LiftoffViewer.exe` (Windows). Say "the Viewer" in prose; use the file name only for build or install questions.
Avoid: "host app", "Google Earth" alone (that is Google's product), "the exe".

**Bridge**
The Liftoff plugin and the Viewer plus the protocol between them, taken as one system. Say "the bridge" for the whole round trip, "the Liftoff plugin" or "the Viewer" for one end.
Note: in code, `Bridge.cs` is only the Liftoff end and `Link.cs` is only the Viewer end. Those are file names, not the glossary's meaning of the words.

**Shared code**
`src/LiftoffPassthru/Shared`: the wire format and model-file code. It is compiled into the Liftoff plugin and linked into the Viewer's Unity project (`Assets/Shared`, a junction on Windows and a symlink on macOS). Edit it in one place only.

## 3. Roles and sides

**Pilot**
The person flying. Owns the radio. In this repo's docs the pilot is also the developer.

**Liftoff side / Viewer side**
The two ends of the bridge. Use these when describing who does what.
Avoid: **host** and **guest** for the roles. The older contract text calls the Viewer the "host" and Liftoff the "guest", and `Link.cs`, `Wire.cs` and `Bridge.cs` still say so. But "host" also means the physical computer ("host PC", the host Unity editor, the physical Mac that hosts the VM). Say **Viewer side**, and reserve "host" for machines.

**Ownership rule (the core design idea)**
Liftoff owns the drone: physics, flight controller, crashes, damage, respawn, and the pilot's controls. The Viewer owns the world: picture, ground, and everything the drone can hit. The Viewer never moves the drone. If something seems to belong on the wrong side of that line, it is a bug or a design question.

## 4. The session (what the pilot does)

**Free Flight**
Liftoff's own sandbox mode on any level. The bridge only works from here, and only **offline**.

**Offline**
Liftoff running without Photon or multiplayer. Required: the Liftoff plugin refuses to link in a room.

**Place**
A location the Viewer can load, with latitude, longitude and a label. Choose an Earth place on Home by search, a pasted Google Maps URL, or a click on the map picker. Choose a lunar place from **The Moon** panel. Up to 12 recent Earth places are saved (`recent-places.json`).
Avoid: "location", "map", "level", "world" for this. A Liftoff **level** is Liftoff's own scenery; the **world** is the geometry the Viewer provides.

**Home**
The Viewer's opening screen has recent Earth place cards and **The Moon** in one list with **+ Add place** above it, Settings, and the orbiting-Earth backdrop. Use **Fly now** to enter Flight directly from a recent Earth place, or select the card to open its preview. On Home, **Esc** closes an active picker or confirmation and leaves the main Home screen open. In Flight, **Esc** opens the pause menu, where **Home** unlinks Liftoff and returns to Home.
Avoid: "menu", "start screen". **Home** is also a keyboard key (it toggles goggles on a full keyboard); say "Home screen" or "the Home key" if it could be misread.

**Link / linked / unlink / relink**
*Linked* is the state in which the Viewer supplies Liftoff's world. Picking a place requests an automatic link once Liftoff is in an offline Free Flight and ground is ready at the place. Changing place while linked unlinks and relinks automatically. L or Insert links manually. U or End unlinks and restores Liftoff's own level. Prefer "linked" for the state and "bridge" for the connection. The precise sub-states are in section 13.

**Launch spot** (code and wire name: *pad*)
The point on open ground at a place where the drone starts. Say launch spot in conversation and user-facing text. `pad`, `padV`, `PadV` and the `Link` message's pad field are the same thing, and stay in code and protocol discussion.
Avoid: "launch pad", and "spawn point" (that is Liftoff's `DroneSpawnPoint`, which the Liftoff plugin moves to the launch spot).

**Pilot spot**
The fixed pilot's-eye camera at the launch spot, looking at the drone. It is what the Viewer shows when the goggles are off. It is not a separate coordinate.

**Goggles**
The view through Liftoff's active camera (FPV, line-of-sight or chase), shown in the Viewer. The goggles turn on automatically after the drone spawns when you choose a place. While the goggles are on, Liftoff reads the radio in the background. With a link requested and the goggles off, the Viewer shows the pilot spot. G or the Home key toggles them manually.
Avoid: "FPV mode", "flight camera" (that is the class `FlightCamera`, which implements goggles on, goggles off and the overview).

**Overview**
The Viewer's camera before anything is linked: it hovers about 40 m above sampled ground at the place while tiles refine. Not the goggles and not the pilot spot.

**Hold** (three launch and ground states)
The drone is kept still (kinematic, zero velocity) until a condition clears. Use these exact labels:

- **LAUNCH HOLD**: ground is ready, the drone is 1.5 m up and waiting for you. Raise the throttle past idle to launch.
- **DATA HOLD (viewer)**: the Viewer is still sending meshes under or near the drone.
- **DATA HOLD (Liftoff)**: Liftoff has no fresh ground report.

Avoid: "frozen", "stuck", "paused". A data hold should clear within a second or two; if not, it is a bug report with the hold text attached.

**Flight HUD**
The lower-center status line shows one relevant status or instruction and clears during normal flight. Hold instructions include **Raise throttle to launch**, **Loading ground…**, and **Waiting for ground…**. The shortcut reference appears in the lower right while paused.

**Pause menu**
Esc in Flight opens the drawer on the left. The Viewer freezes the camera pose, field of view, near clip plane and drone proxy, and sends `Paused` to hold the drone in Liftoff. **Resume** or Esc releases the pause and restores the previous goggles state. **Reset Drone** resets and resumes. **Home** unlinks and opens Home. **Flight** groups display, performance, **Detail Level** and race controls. **Environment** groups time of day, sky, fog and the night headlight. In the race builder, Esc cancels an active rename or returns to the pause drawer.

**Reset**
Puts the drone back on the launch spot, in a LAUNCH HOLD. The Viewer snaps its ground camera to the launch spot and starts its next Objects frame and Ground report there. Keys: R or PageUp. Liftoff's own reset switch does the same and also repairs props.

## 5. The world (what the Viewer provides)

**World**
The geometry the Viewer provides around the drone, rebuilt inside Liftoff as colliders. It comes from Google 3D Tiles on Earth or Cesium Moon Terrain on the Moon.

**Google 3D Tiles / Photorealistic 3D Tiles**
Google's Map Tiles API 3D dataset. Streamed by Cesium. Subject to Google's terms (section 6).

**The Moon / Cesium Moon Terrain**
The Moon is the Home option for Shackleton Crater, Apollo 11 (Sea of Tranquility), and Tycho Crater. Cesium Moon Terrain streams NASA LRO 3D Tiles (Cesium ion asset `2684829`) on a lunar ellipsoid with a radius of 1,737,400 m and a black space sky.

**Cesium for Unity**
The third-party Unity package (1.26.0) that streams and renders the 3D Tiles and supplies the readable meshes the Viewer uses for collision. The Viewer uses one CesiumGeoreference and one main tileset at a time. Changing between Earth and the Moon changes the ellipsoid and tileset source.

**Tile** (three different things; always say which)

- **3D tile**: one Cesium/Google chunk of photogrammetry mesh. The common meaning.
- **Map tile (2D)**: an image tile in the Home map picker.
- **Height tile**: the wire message `Tile` (type 14), a square of terrain heights. A leftover from the Valheim era; the Viewer never sends it.

**Collider / tile collider**
The physics shape Liftoff builds from a tile primitive's mesh streamed by the Viewer. The Viewer queries tile triangles on the CPU. To Liftoff, ground, buildings and trees are one surface type.

**Ground**
Whatever solid surface exists under the drone. The Viewer tells Liftoff whether ground exists (the ground gate).

**Ground gate**
The rule that Liftoff waits for the Viewer to say ground is ready before spawning the drone, and can hold it before flight starts if the report goes missing. The Viewer reports at 5 Hz while acquiring ground or handing off a snapshot, and at 1 Hz once spawned with steady ground. Needed because 3D tiles stream over the network, so only the Viewer knows when ground exists. Details in section 14.

**Tile detail presets**
Home Settings choices are **Slow**, **Balanced** (default) and **High detail**. They set screen-space error, simultaneous loads, cache size and sibling preload. The same controls are in the pause menu’s **Flight** tab. All three leave sibling preloading off.

**Clouds**
On Earth, the `FpvSky` skybox shader draws procedural clouds on a curved layer. **Partly Cloudy** and **Overcast** use different coverage and shading. **Clear** and **Hazy** have no cloud layer.

**Region greenery**
An optional Viewer effect for Golden Gate Park. **Original** leaves Google tiles unchanged. **Overlay** adds scanned plants when available and falls back to procedural plants. **Clip** also hides eligible canopy fragments and draws a fallback floor. **Clip+ExG** narrows removal to colors that pass an Excess Green or shadow test, or a faded canopy test above 2.5 m. Liftoff still simulates the drone against the original streamed collision meshes.

**Greenery pack**
A bundled GRPK file containing a square region’s mask, terrain elevations, open-ground reference points and seeded tree and shrub records. **Canopy removal permission** is the mask’s red channel. Green byte 128 excludes plants only. Where red permits removal, the height threshold above fitted ground is 1.6 m for overhangs on these pixels and 1.1–1.7 m elsewhere.

**Bare-earth DEM and datum offset**
The digital elevation model (DEM) estimates ground height below vegetation. The Viewer estimates a vertical correction, the datum offset, from stable differences between DEM reference points and main tileset ground samples. The same correction seats the plants and floor and sets the removal height.

**Fallback floor**
A visual mesh 0.45 m below the fitted DEM that fills gaps left by clipped canopy. It extends two DEM cells (8 m) beyond nonzero red mask pixels to cover gaps seen at an angle. The depth test hides the floor behind intact Google surfaces. Green byte 128 darkens the floor by 35%. Skirts extend 1.2 m down from exposed edges. The mesh has no collider.

**Arena Modular / Arena Hybrid**
Fulton GRPK v2 adds surface classes, building footprints and a signed distance field. Both modes draw plants and a floor at the fitted DEM, blending into Google tiles over the outer 25 m. **Modular** replaces the buildings with extruded OpenStreetMap footprints. **Hybrid** keeps Google city blocks intact and draws synthetic trees and shrubs only on park ground more than 2.5 m from building footprints. Both modes use the extra mask’s alpha byte (128 or higher) for park grass, falling back to the base mask’s blue byte when the extra mask is absent. With Clean Arena Collisions enabled, the Viewer streams fitted ground and tree trunks in both modes. Modular also uses footprint colliders. Foliage visibility is independent of collisions. The arena takes priority where packs overlap.

**Phase 3 Tile Streaming**
In Modular and Hybrid, the Viewer streams a 3×3 atlas of zoom 16 arena tiles around the camera. It skips drawing tiles outside the camera frustum and skips street props when the nearest point on the padded tile bounds is more than 340 m away horizontally. The loaded mask identifies the slots with uploaded data. Loaded neighbors share a floor edge. Only boundaries with missing tiles or the outside of the atlas fade over 25 m. Clean Arena Collisions uses the same coverage and fitted atlas frame. Fulton tour poses keep their original pack coordinates and locked datum offset when the atlas recenters.

**Vector 3D Roads & Curbs and Street Props**
**GRPK v3** adds optional road polylines, crosswalks and species metadata. The Viewer turns vehicle ways into 3D roads and curbs and samples curb anchors every 6 m for streetlights, fire hydrants, benches and parked cars. Their draw distances are 320 m, 150 m, 160 m and 280 m respectively. All retain contact shadows. Only streetlights and cars within 65 m cast real-time shadows when shadows are enabled. Service roads, living streets and roads narrower than 5.5 m omit raised sidewalks and yellow centerlines. The arena mask’s blue byte falls linearly from 255 on a major road’s centerline to zero 2 m away.

**Scanned regional foliage**
`FoliageLibrary` loads scanned tree and shrub models from AFLG v1 files. It uses plant metadata and the regional biome (coastal California at Fulton) to select models. Legacy plants remain available if the library cannot load.

**ArenaDebugConfig and ArenaDebugMenu (F8)**
`ArenaDebugConfig` stores arena settings in Unity PlayerPrefs. The UI tour suppresses disk writes. Press F8 to open `ArenaDebugMenu` for live performance counters and controls for rendering, foliage and collisions. The Viewer uses Linear color space. Lighting & ACES Filmic controls shading and tone mapping. Shadows can use two cascades, and Sky IBL Reflections adds image-based lighting from the sky. Building Polish adjusts contrast, tint and shading near the base of Google buildings in Hybrid.

**Render cell**
A 64 m square used to group and cull plants. In Legacy mode the Viewer caches grass samples in up to 16 nearby cells and draws grass within 75 m.

**Research tile cache** (opt-in, testing only, off by default)
Stores Google tile payloads on disk beyond Google's caching headers, for local research. Startup disk accounting and stale temporary file cleanup run in the background. Eviction waits for the initial scan. The in-memory URL-to-tile identity index retains up to 60,000 entries. A non-root tile request can retry once after root session renewal. Renewal attempts have a 30-second cooldown. Stale tile recovery follows the parent chain to a maximum recursion depth of 12. Carries Google terms risk. Never enable for anything shared or published.

**Place snapshot**
With the research cache: a saved manifest of the tiles rendered at a place, replayed on revisit through a temporary tileset so the place loads faster. Cache workers read and write these JSON manifests with a managed .NET serializer.

## 6. Ground rules and constraints

**Terms posture**
Personal use only. Google's Map Tiles API terms allow visualization only: no caching or storing tiles, no extracting objects from them. Colliders are built live and kept in memory. The Google logo and data attributions must stay visible, except while the research cache is on. This blocks any public release of the mod.

**API key** (Google Maps Platform)
The credential for Map Tiles and Geocoding. Each pilot supplies their own. Read from `GOOGLE_MAPS_KEY`, `viewer.json`, or `google_maps_key.txt` beside the app. It never goes in the repo, a build or a log; the Viewer masks it.
Avoid plain "key" for this. "Key" also means a **keybinding** (L, G, R, U, ...) and a **mesh key** (a mesh's id on the wire, section 12).

**Cesium ion access token**
The free credential for Cesium Moon Terrain. Read from `CESIUM_ION_TOKEN`, `cesiumIonToken` in `viewer.json`, or `cesium_ion_token.txt` alongside `google_maps_key.txt`. The Moon panel can save it to `viewer.json`. The Viewer masks it in diagnostics and never logs its value.

**viewer.json**
Per-user settings file for the Viewer, outside the repo. Windows: `%LOCALAPPDATA%\LiftoffPassthru`. macOS: `~/Library/Application Support/LiftoffPassthru`. Holds credentials, keybinding overrides, `cameraAngleOffset`, tile presets, UI scale and research-cache switches.

## 7. Where things are built and run (workspace terms)

Specific to Patrick's setup; not part of the product.

- **Coding VM** (the node named VM): a macOS arm64 virtual machine where Codex and Claude CLI agents write and review code. It can compile-check and run Python tests, but has no GPU, no Unity Editor, no Liftoff and no BepInEx runtime, so it cannot prove anything about flight or rendering.
- **Physical Mac**: Patrick's real machine with Unity, Liftoff and a GPU. The only place a Viewer build can be flown.
- **Shared folder**: `/Volumes/My Shared Files/Side Project/liftoffgoogleearth` on the VM (VirtIOFS), shared with the physical Mac. The shared path can serve a stale inode of a rebuilt app, so copy a build to local disk before launching it on the VM.
- **Verified / unverified**: *Verified* means observed in a real run on the physical Mac. *Compiles* or *fixture-tested* means checked on the VM only. Do not write "fixed" for anything the VM cannot run.

## 8. Platform status

- **Windows**: the original target; Windows 10/11, Unity D3D11, `LiftoffViewer.exe`, the BepInEx Windows loader.
- **macOS port**: Viewer built with Metal for native ARM64 on Apple Silicon or x86_64 on Intel by default, Liftoff plugin built as net472, BepInEx 5.4.23.5 universal. Not yet runtime-validated end to end.
- **Native ARM64 Viewer**: the default `./build.sh` output on Apple Silicon. Geometry artifacts persisted in the native ARM64 VM test.

## 9. Repo documents

| Document | Purpose |
|---|---|
| `docs/GOOGLE_EARTH_README.md` | Pilot-facing user guide (install, API key, flying, troubleshooting) |
| `docs/DRONE_CONTRACT.md` | The bridge protocol: ownership, units, wire messages, ground gate |
| `docs/MACOS_PORT.md` | macOS build, loader, install, review history, open risks |
| `docs/GOOGLE_EARTH_FLICKER_DIAGNOSIS.md` | VM rendering artifact investigation |
| `docs/U4_SPIKE.md`, `docs/SNAPSHOT_HANDOFF.md` | Spike result and snapshot handoff limits |
| `docs/plans/…passthrough-plan.md` | Original plan; **U1-U7** are its work units, **KTD1-KTD7** its key technical decisions, **R1-R10** its requirements |
| `SOURCE_BUILD.md` | Layout, versions, build commands |
| `README.md` | Developer-facing; mixes in legacy Valheim material |

---

# Tier 2: The bridge protocol

Source of truth for layout: `src/LiftoffPassthru/Shared/Wire.cs`. Source of truth for meaning: `docs/DRONE_CONTRACT.md`. This tier fixes the *words*; it does not repeat the byte layouts. Where the two disagree, the code wins, and the drift is listed in section 15.

## 10. Transport

**Message**
One typed UDP datagram with the standard header. Say "message" for protocol-level things (a Pose message, an Objects message). Reserve "packet" for the network level (packet loss, max packet size) and "datagram" for the socket call.

**Header** (19 bytes, every message)
`magic` (u32, ASCII "LPT1"), `version` (u16), `type` (u8), `seq` (u32), `sendTime` (f64). A receiver silently drops anything with the wrong magic or version.

**Protocol version**
**2** in this checkout. Platform-specific packet capacities keep the version 2 message layouts intact. A layout change requires a version bump. A peer with a different version is ignored.

**seq**
A counter the sender increments per message. Used for ordering and diagnostics, not for retransmission.

**sendTime / clock offset**
The sender's monotonic clock in seconds (`Wire.Now()`). The Viewer estimates an **offset** to translate a Pose's `sendTime` into its own clock. Status and heartbeat freshness use the receiver's clock at message arrival.

**Ports**
The Viewer listens on **47630** and the Liftoff plugin on **47631**. Each sends to the other's port on `127.0.0.1`. The constants are `Wire.PortHost` (Viewer) and `Wire.PortLiftoff`.

**No reliability layer**
Messages can be lost, duplicated or reordered. The protocol copes by design: state messages repeat at a fixed rate, and the few one-shot commands (Link, Reset, Unlink) are repeated by the pilot pressing the key again. Mesh delivery is repaired explicitly through `NeedMesh`.

**Platform packet budget** (`Wire.PlatformMaxPacket`)
The budget for sizing `Objects` parts and `MeshBlob` chunks. Windows uses 60,000 bytes and macOS uses 8,192 bytes, below its 9,216-byte UDP ceiling. Keeping collider packets within the budget avoids send failures that could leave frames incomplete and obsolete colliders in Liftoff.

**Part capacity / chunk capacity**
How many object entries fit in one `Objects` part (`Wire.ObjectPartCapacity`) and how many mesh bytes fit in one `MeshBlob` chunk (`Wire.MeshChunkCapacity`). Both derive from `PlatformMaxPacket`.

## 11. Message catalog

Direction words: **L→V** = Liftoff plugin to Viewer, **V→L** = Viewer to Liftoff plugin. (The contract writes L→V as "Liftoff → host".)

| Type | Code | Dir | Rate | One-line meaning |
|---|---|---|---|---|
| `Status` | 1 | L→V | 1 Hz | Liftoff's state (menu, flight, linked) plus a status text line |
| `Model` | 2 | L→V | 1 Hz once exported | Where the exported drone model is, identified by hash |
| `Pose` | 3 | L→V | after physics for FPV, each render frame for external views | The drone's position, rotation, velocity, camera, prop rpm and animated nodes |
| `NeedMesh` | 4 | L→V | 2 Hz while missing | "Resend these meshes" (list of mesh keys) |
| `Link` | 10 | V→L | on key | "Link now: launch spot here, facing this way" |
| `Unlink` | 11 | V→L | on key or quit | End the link; Liftoff restores its level |
| `Goggles` | 12 | V→L | 10 Hz while on | The goggles heartbeat |
| `Settings` | 13 | V→L | on change, and 0.5 Hz | Key/value settings Liftoff should apply |
| `Tile` | 14 | V→L | never | Height tile. Legacy; the Viewer does not send it |
| `Objects` | 15 | V→L | 10 Hz | One part of an Objects frame: the colliders that should exist |
| `MeshBlob` | 16 | V→L | on request | One chunk of one mesh's geometry |
| `Reset` | 17 | V→L | on key | Put the drone back on the launch spot |
| `Ground` | 18 | V→L | 5 Hz while gated | "Ground is ready/missing under the drone" |

Types 1-4 are Liftoff's output, 10-18 are the Viewer's. Say the exact capitalised name (`Pose`, `Objects`) when referring to a message, and the lower-case noun for the idea ("the pose", "ground").

## 12. What the messages carry

**Pose**
A sample of the drone's root pose, linear and angular velocity, the camera's relative pose (`camPos`, `camRot`), vertical field of view and culling mask, per-propeller rpm, and animated node poses. FPV samples the rigidbody after physics. External views sample the drone and camera transforms together in Liftoff's late render update. The Viewer uses one render sample for both the camera and drone proxy.

**Pose flags**
`Linked`, `Goggles`, `Spawned`: Liftoff's own account of its state, carried on every Pose. The Viewer trusts these over its own memory of what it asked for. When `CameraMode` is present, the Viewer uses `ExternalCamera` to distinguish an external view from FPV. For older senders that omit `CameraMode`, the Viewer infers an external camera when the relative offset exceeds 0.35 m.
`PortalPhase` (bit 32) toggles once per applied portal teleport. It lets the Viewer separate entrance and exit samples even when the two gates are close together.

**Status state**
`Menu` (Liftoff is in its menus), `Flight` (in a free flight, linkable), `Linked`. Plus a free-text line the Viewer shows on screen.

**Status text**
The human-readable line from Liftoff, e.g. "launch hold: raise the throttle to launch", "link refused: ...", "held". The **Perf Overlay** in Flight shows Liftoff's status and the Flight HUD uses it to choose a short instruction.

**Model / model hash**
Liftoff exports the live drone (meshes, textures, colours) to `models/<hash>` in the shared per-user data folder (see *viewer.json*). The content hash includes the serialized model and its PNG textures. The exporter reads mesh geometry from the GPU when the CPU copy is unavailable, bakes skinned meshes, and exports the highest-detail LOD with an active renderer in each enabled group. The `Model` message names the folder; the Viewer loads it once per hash. The Viewer never receives model bytes over UDP, only the path, so both programs must share one user's data folder. The plugin exports again during a flight ("Drone part tree changed") only when the drone's parts change: the exported frame or a propeller is destroyed, or the frame/propeller count changes. Other children Liftoff adds or removes under the drone (e.g. at a race line) are ignored and named once per flight in the log; an exported child that Liftoff destroys is sent in every `Pose` as an inactive node, so the Viewer hides it.

**Node**
One transform inside the exported drone model (a prop, a gimbal, an arm). `Pose` carries only the *dynamic* nodes' local poses. `nDyn` counts them; `nRpm` counts propellers.

**Link (message)**
Carries the launch spot position (`padV`, 3 doubles), the heading (`yaw`), and an optional trailing byte, `groundGate`. The Viewer always sets the gate.

**Settings**
Pairs of string keys and values, culture-invariant. The last value for a key stays in force. `Paused` is set to `1` to hold the drone in Pause or Race Builder, including after a relink in Race Builder, and `0` to release the pause. The self-test changes `ForceLaunch` to release a launch hold. These keys use the `Wire.Version = 2` Settings layout.

**SetPad**
A sequenced Settings command that changes the Viewer-space launch pad and yaw and asks Liftoff to respawn there immediately with the existing streamed colliders. Future resets use the updated pad. The Liftoff plugin still accepts `SetPad`. When `LinkRequested` is true, the Viewer's `SetPadAndReset` relinks via `Wire.Link` for compatibility with older plugins and to keep the ground gate active at the new pad.

**PortalTeleport**
A sequenced Settings command that asks Liftoff to move the linked, unpaused drone to a Viewer-space portal exit. The Viewer scales the crossing point to the exit opening, clamps each lateral offset to 42% of the corresponding exit dimension and places the target 1.5 m beyond the plane in the crossing direction. The portal camera keeps its unscaled offset. Liftoff rotates the drone and both velocities without changing the launch pad. The Viewer waits for a change in `PortalPhase` before crediting an in-order crossing and its exit.

**Object / object entry**
One collider as the wire describes it: an `id`, a `shape`, a `category`, `flags`, a transform, and a `meshKey`. The Viewer sends tile meshes and nearby map boundary walls (`Wire.ShapeBox`, `meshKey = 0`). See *mesh key* below.

**Shape / category / object flags**
Shapes: box, sphere, capsule, mesh. Categories: other, tree, rock, wood, stone, metal, creature, vehicle. Flags: dynamic, convex. Categories select Liftoff's collision material. The Viewer sends static tile colliders as `mesh`, category `stone`, and static map boundary walls as `Wire.ShapeBox`, category `other`, with `meshKey = 0` and no `MeshBlob`.

**Objects frame / part**
An **Objects frame** is the complete set of colliders at one moment, numbered by `frame`. It is sent as **parts**, each holding up to the part capacity. Liftoff updates colliders as parts arrive and removes unlisted colliders when the frame is complete. A periodic sweep also removes colliders that have gone unseen for over 15 seconds, even if parts are missing.
Careful: "frame" here is a protocol word, not a render frame. Say "Objects frame" in full; for the rendering kind say "render frame" or "tick".

**Full snapshot (negative radius)**
Every Objects message carries a `centre` and a `radius`. A **negative radius** marks the frame as a *full snapshot*: any object Liftoff has that is not listed is removed, wherever it is. The Viewer always sends negative radii (±120 m object sphere), because Google tiles are large and their pivots can be far from the drone. With a positive radius Liftoff would only remove unlisted objects inside the sphere.

**Mesh key**
A 32-bit id (an FNV hash) naming one tile mesh on the wire. An Objects entry points at its mesh by key. Two entries with the same key share one mesh. Not the same as an API key or a keybinding.

**MeshBlob / mesh payload / chunk**
A mesh's geometry (vertex count, vertices, triangle index count, indices) is serialised into one **payload** and sent as several **chunks**, each a `MeshBlob` message carrying the key, the total size and the chunk's offset. Liftoff assembles chunks by offset, then cooks the collider (cooking large meshes happens in the background, so a short collision gap is possible).

**NeedMesh**
Liftoff's list of mesh keys it was told about in an Objects frame but does not have. The Viewer resends them. Liftoff asks at 2 Hz until they arrive. A re-request for a mesh near the drone is one trigger for a DATA HOLD (viewer).

**Ground (message)**
A single state byte, `ready` or `missing`, sent at 5 Hz while the ground gate is on. Sent by the Viewer because only it knows whether tiles near the drone have loaded and been sent.

## 13. Link states and freshness rules

A link is not one thing. These words are used precisely:

| Term | Whose notion | Meaning |
|---|---|---|
| **LinkRequested** | Viewer | A manual or automatic link has been requested. Set when `Link` is sent, cleared by unlink or by Liftoff going silent. |
| **Linked** | Viewer | `LinkRequested` **and** a Pose less than 1 s old with the `Linked` flag. The only state in which the link is actually working. |
| **Spawned** | Viewer | `Linked` and the Pose `Spawned` flag: the drone is on the launch spot. The Viewer shows the drone model only when Spawned. |
| **Liftoff alive** | Viewer | A `Status` message arrived within 2.5 s. Says nothing about whether it is linked. |
| **Link refused** | Liftoff | The plugin declined `Link` (not in a free flight, or online). Reason appears in the status text for 5 s. |

If the Viewer says LinkRequested but not Linked, Liftoff is either refusing, still preparing (waiting for the launch spot's ground), or has stopped answering.

**Freshness rules** (the numbers that make a state "stale")

| Rule | Value | Consequence |
|---|---|---|
| Goggles heartbeat | sent every 0.1 s and expires after 2 s without a heartbeat | Liftoff stops reading the radio in the background |
| Ground report | sent 5 Hz; 2 s or older counts as *missing* | DATA HOLD (Liftoff) before takeoff |
| Pose age | older than 1 s and the Viewer no longer counts the link as *Linked*; the drone is extrapolated for at most 0.25 s | The Viewer stops showing a spawned drone |
| Viewer silence | 10 s without any message from the Viewer | Liftoff unlinks and restores its level |
| Liftoff silence | no `Status` for 2.5 s means *not alive*; after 5 s of that while a link is requested, the Viewer drops the link | Viewer shows "Liftoff stopped answering" and relinks once Liftoff has been back in a free flight for 3 s |
| View delay | 0.02 s | The Viewer draws the drone this far behind the newest Pose, interpolating between samples |

**Goggles heartbeat**
The `Goggles(on)` message repeated at 10 Hz while the goggles are on. It doubles as Liftoff's permission to keep reading the radio while the Viewer window has focus. If it stops, Liftoff treats the goggles as off, so a crashed Viewer cannot leave the radio captured.

**Silence unlink**
Liftoff's safeguard: no message from the Viewer for 10 s and Liftoff gives the pilot its own level back by itself.

**Relink**
The Viewer's automatic re-`Link` after Liftoff restarts or a place change.

## 14. Coordinates, ground gate and launch

**Viewer space / Liftoff space**
Both are Unity coordinates (metres, left-handed, Y up), so no axis conversion. They differ by one translation set at link time:
`liftoffPosition = viewerPosition - padViewer + padLiftoff`
where `padViewer` is the launch spot in the Viewer's world and `padLiftoff` is its effective position in Liftoff. The contract writes these spaces as V and L. Positions travel on the wire in the Viewer's space as doubles. Liftoff converts at its boundary.

**Launch spot lift**
At link time, `Bridge.cs` lifts the first Liftoff `DroneSpawnPoint` position by the Viewer launch spot's Y height plus 500 m, clamped to 1,500–15,000 m. This sets the effective `padLiftoff` and shifts the streamed colliders with it, giving dives below high-altitude launch spots clearance above the Liftoff level floor.

**Launch sequence**
1. Viewer sends `Link` (launch spot, yaw, ground gate on).
2. Liftoff exports the drone model, hides its own level, moves its spawn points to the launch spot, and waits.
3. The Viewer loads tiles near the launch spot, streams their meshes, and sends `Ground(ready)`.
4. Liftoff spawns the drone 1.5 m above the launch spot and enters **LAUNCH HOLD**.
5. The pilot raises the throttle; mean propeller rpm passes **3000** (idle is about 1200) and Liftoff releases the hold. The propellers are used because Liftoff's radio input names are obfuscated.
6. While waiting for takeoff, a missing or stale `Ground` puts Liftoff in **DATA HOLD (Liftoff)** until it returns.

**Ground gate (the protocol meaning)**
A Viewer that sets the trailing `groundGate` byte in `Link` promises to send `Ground` messages. Liftoff then waits for the first `Ground(ready)` with no timeout, holds the drone before takeoff whenever `Ground` is missing or stale, and starts it at 1.5 m instead of 0.05 m. A Viewer that sets no byte gets the older behaviour (spawn when the first height tile arrives, or after 10 s); the Google Earth Viewer does not use that path.

**Throttle threshold**
The 3000 rpm mean at which LAUNCH HOLD releases. A reset puts the hold back.

**ForceLaunch**
The `Settings` key that releases a launch hold when its value changes. Used only by the self-test, which cannot move a stick.

## 15. Known drift (docs and code that disagree)

Not glossary choices; inconsistencies to fix, listed so nobody trusts the wrong source.

- `docs/DRONE_CONTRACT.md` still describes the Valheim-era bridge. Use section 10 for the Viewer collider packet budget.
- Code comments still say "host"/"guest". See section 3.

---

# Tier 3: Viewer internals

For anyone reading or changing `src/GoogleEarthViewer/Assets/Scripts`. Class names are code; the plain-language names come first so conversation does not need file names.

## 16. The parts of the Viewer

`ViewerBoot` creates one persistent object, `LiftoffViewer`, and attaches one component per part. There is no hand-made scene; the build uses a generated empty one. All Viewer code lives in the `LiftoffPassthru` namespace.

| Say | Class | What it does |
|---|---|---|
| **Boot** | `ViewerBoot` | Creates all the parts at startup, enables VSync (`1` on 60 Hz, `2` on 120 Hz) with a 60 FPS fallback target and anisotropic filtering, disables MSAA, shadows and realtime reflection probes, and keeps the app running in the background |
| **Link** | `Link` | The Viewer's end of the bridge: sockets, send/receive, link states, pose history. One per run (`Link.Instance`). Not the same as the *link* state |
| **World tiles** | `WorldTiles` | Owns the Cesium georeference and tileset, tile detail, load timing, ground queries, and the place snapshot tileset |
| **World stream** | `WorldStream` | Selects readable tile primitives near the drone and streams them to Liftoff as Objects frames and MeshBlobs; computes the ground report |
| **Place controller** | `PlaceController` | Place search, geocoding, Google Maps URL parsing, recent places, elevation lookup, launch spot search, link and relink at a place |
| **Camera** | `FlightCamera` | The main Viewer camera for overview, pilot spot and goggles; the goggles heartbeat; the on-screen status text |
| **Drone proxy** | `DroneProxy` | The drone model drawn from Liftoff's exported files and posed from Pose messages. No colliders |
| **Home** | `HomeMenu`, `HomeSkin`, `UiControls`, `MapPicker` | Places, Settings, Moon landing sites, the pause menu, orbiting-Earth backdrop and shared IMGUI controls |
| **Key prompt** | `KeyPrompt` | First-run box that asks for the API key |
| **Config** | `ViewerKey`, `ViewerConfig` | Loads and saves `viewer.json`; knows the tile presets; masks the API key in anything shown or logged |
| **Settings** | `ViewerSettings` | Keybindings and a few display tunables (view delay, FOV overrides) |
| **UI scale** | `ViewerUi` | One shared Retina scale for all custom on-screen UI; also the FPS counter |
| **Stats overlay** | `StatsOverlay` | The **Perf Overlay** in Flight |
| **Self-test** | `SelfTest` | The F10 end-to-end check against a real Liftoff |
| **Research cache** | `ResearchTileCache`, `ResearchTileCacheHost` | The opt-in on-disk tile cache served through a loopback listener |

**Built-in Render Pipeline (Built-in RP)**
The Viewer uses Unity’s Built-in RP in Linear color space. The drone proxy and Home globe use `Standard`. Trails and the map boundary use `Sprites/Default`. The eleven custom shaders use `UnityCG.cginc` for terrain (`CesiumMatteTerrain`), sky (`FpvSky`), the globe rim (`AtmosphereRim`), portal views (`PortalWindow`), plants (`GreeneryPlant`), the fallback floor (`GreeneryPatch`), arena ground (`ArenaTerrain`), modular buildings (`ArenaBuilding`), roads and props (`ArenaRoad`), scanned plants (`ArenaFoliage`) and post-processing (`ArenaPostProcess`).

All custom UI is Unity IMGUI (`OnGUI`), not uGUI. "UI scale" means the IMGUI scale, default 2.0x on Retina.

**Naming warning: Link.** The class `Link`, the protocol message `Link`, and the state *linked* are three different things. In conversation: "the Link class" or `Link.cs`; "the Link message"; "linked".

## 17. Georeference, origin and Unity coordinates

**Georeference** (`CesiumGeoreference`)
The anchor that ties Unity's flat coordinates to a point on Earth or the Moon. The Viewer has one active georeference.

**Origin**
The georeference's anchor point: the chosen place. Unity (0, y, 0) sits at the origin. A place change moves the georeference rather than creating a new one, so Cesium's in-memory tiles can be reused.

**Map boundary**
The 3 km × 3 km Earth flight area centered on the origin (±1,500 m in Unity X and Z). The Viewer fades in a grid within 300 m, warns on the HUD within 120 m and streams a box collider only on the inside of each nearby edge so the drone can fly back in. Click-to-teleport targets must be at least 15 m inside. The Moon has no map boundary.

**Origin ground**
The ground surface at Unity (x = 0, z = 0): what lies under the place's coordinates. `first_origin_ground` is the moment a usable sample exists there.

**Unity y vs real height**
Unity y = 0 is the georeference's height, not sea level. Google Elevation returns EGM96 (geoid) height and Cesium uses WGS84 (ellipsoid) height, which can differ by up to about 100 m, so an elevation lookup is only an approximation until a local tile sample replaces it.

**GroundAt**
The Viewer's ground query for the overview and launch spot. It casts down from Unity Y = +15 km to Y = −15 km and takes the highest eligible tile triangle, so a roof can count as ground. It needs loaded tiles to return a height.

**Rendered tile / current tile**
The Viewer tracks the renderer and mesh filter of each primitive in the current main or snapshot tileset. Streaming uses active primitives with enabled renderers and readable meshes. The Viewer raycasts the same active, readable triangle meshes. Its FIFO cache retains up to 64 meshes and 8 MiB of vertex and index data.

## 18. Tilesets and loading

**Main tileset**
The live Google 3D Tiles or Cesium Moon Terrain tileset that streams as the drone and camera move. Frustum culling uses a separate screen-space error outside the camera view. The load cap is 16 throughout the load and flight, subject to the configured limit. The snapshot uses the same cap.

**Ground coverage camera**
A disabled camera that looks down over the flight focus. Cesium uses it for tile culling and level of detail while the Viewer renders through its main camera.

**Rear coverage camera**
A disabled camera that gives Cesium nearby coverage behind the main view. Its far clip is 600 m. It follows the main camera when it has moved more than 2 m or turned more than 5° since the last update.

**Distance-first loading**
Tile traversal widens from 220 m to 650 m to 1,600 m around the focus before reaching full range. The first stage waits for local ground and load progress, with a 12-second timeout. On Earth, full range is the steady 2.4–3.5 km radius based on fog distance. It follows the flight focus and keeps a separate area around the launch origin while nearby. The Moon has an unlimited steady radius.

**Earth terrain fog**
Visibility set by the sky preset. The terrain shader blends toward the horizon color as camera distance increases, reaching that color at the fog end distance. Earth sky presets control a camera-centered curved cloud shell with procedural shape, detail, weather and blue-noise textures. Its raymarch samples cloud density and sunlight, depth-tests against terrain and fades at distance. The Moon does not render the cloud shell.

**Drone contrail**
A colored ribbon behind the drone proxy. Its default player color is white; it pauses with Flight and clears on reset, unlink, teleport or place change. FPV hides the ribbon.

**Snapshot tileset**
A temporary second tileset built from a place snapshot's manifest, used with the research cache so a revisited place loads quickly. It is handed off to the main tileset when the main tileset's ground is ready and sent. Until then it is "holding ground".

**Load**
One streaming run for a place. A load begins at *load start* and resets on a place change, a tile detail change, or an automatic or F5 retry. Many timings are "seconds since load start".

**Automatic tileset recovery**
In Flight on Earth, the Viewer can rebuild the main tileset after a network or server failure. Once it has loaded tiles, HTTP 400, 403, 404 and 429 can also trigger recovery. The Viewer schedules up to three retries per five minutes, delayed by 2, 10 and 30 seconds. A place change, F5, or five seconds after a successful full-view load resets the retry history. Initial HTTP 401 and 403 failures show the key error immediately.

**View load / view progress**
Cesium's own 0-100% estimate that the tiles needed for the current view are loaded. Not a byte percentage and not a bandwidth measure.

**Load milestones** (each logged once per load)

- `first_tile`: the first tile created in this load, after a fresh traversal.
- `first_origin_ground`: the first usable ground sample at the origin.
- `first_full_view`: view load reached 100% and settled. The "everything loaded" moment; includes frame-rate figures.

A *fresh traversal* means the main tileset ran for at least a whole frame unsuspended after load start, and then showed real progress. It exists so a leftover state from the previous place cannot trigger a milestone.

**Suspend / pause / release**
*Pause* temporarily stops the main tileset so the snapshot can load first. *Release* unloads the old place's tiles during a place change or when Home opens. *Home visibility* switches the tilesets off entirely while Home is open: no rendering and no tile requests.

**Tile detail**
Cesium's screen-space error (SSE), in pixels, plus the culled SSE, cache size, simultaneous load count and sibling preloading. Lower SSE means finer tiles. The Cesium cache budgets are 1,024 MB for Slow connection, 2,048 MB for Balanced, and 3,072 MB for High detail. See section 5 for the three presets.

## 19. Camera modes

The Viewer has one camera and three behaviours, chosen by state:

| Mode | When | Where the camera is |
|---|---|---|
| **Overview** | No link requested (the pilot has not linked, or has unlinked) | About 40 m over ground at the origin, looking at the origin |
| **Pilot spot** | A link is requested and the goggles are off (fully useful once the drone is spawned) | At the launch spot, looking at the drone |
| **Goggles** | Linked, spawned, goggles on | At Liftoff's camera pose and field of view, with the Viewer's camera angle offset applied |

**FPV mount**
The camera's rigid position and rotation relative to the drone. When Liftoff first sees a nearby unparented camera while the drone moves, it samples the rotation once and caps the provisional position at 0.20 m from the drone root. A parented camera or a nearby camera while the drone is still supplies the exact mount. Placing the drone on the launch spot reopens calibration. For a previously calibrated unparented camera, a separation above 0.65 m plus 0.12 s of travel must persist for 0.2 s before switching to an external view. The Viewer keeps the last camera and drone proxy poses through Pause and waits for a fresh goggles acknowledgment on resume. FPV hides only camera optics whose bounds intersect the short sightline. External views show the full exported model.

**Camera angle offset** (`cameraAngleOffset`)
The pitch adjustment applied to Liftoff's camera in the goggles. In Flight, ↑ adds 5° and ↓ subtracts 5°, clamped from −45° to +60°. The Viewer saves the offset in `viewer.json`.

**Overview settle** (the sequence that stops the overview camera jumping while tiles refine)

1. *initial*: pose taken from a cached or fetched elevation if one is known, otherwise the first successful ground sample, otherwise a fallback height. The pose source is logged as `elevation` or `fallback`.
2. The pose then **holds** while tiles refine.
3. *settle*: at 100% view load it samples once more and moves to ground + 40 m.
4. *timeout*: if 180 s pass first, it settles anyway.
5. *resample*: afterwards it samples at 1 Hz and moves only if the height changed by more than 2 m.

Each move logs `ViewerDiagnostics overview_camera_move reason=initial|settle|resample|timeout`.

**Goggles lost**
A Pose stays fresh for 1 s. Once the drone stops counting as *Spawned*, the Viewer holds the last goggles view for a separate 1 s before falling back to the pilot spot while a link is requested. Pause holds the view and resets this grace period. A launch spot relink still requests automatic goggles on spawn, even after fallback.

On relink, the Viewer waits for a fresh linked Pose that is unspawned or shows the drone within 2 m of the requested launch spot. If the previous link was still awaiting spawn, only a spawn within 2 m confirms the new spot. Poses carry no link request ID, so nearby spots can be indistinguishable. The Viewer never interpolates across a change in `Spawned`.

## 20. Places and the launch spot

**Search input kinds**
Typed `lat, lon` is parsed locally and never sent anywhere. Anything else goes to Google's Geocoding API on the pilot's key. A pasted Google Maps URL is classified as one of:

| Kind | Meaning |
|---|---|
| `Coordinates` | Coordinates found directly in the URL |
| `Text` | No coordinates, but a place name to look up |
| `NoCoordinates` | A URL with neither |
| `ShortLink` | A short link; the Viewer will not fetch it, it opens the browser |
| `Invalid` / `Unsupported` | Rejected |

URL coordinates are read in a fixed order: dropped pin (`!3d..!4d`), then `query`/`q`, a `/place/` or `/search/` segment, `center`/`ll`, a name lookup, and last the `@lat,lon` camera centre (the view centre, not necessarily a pin).

**Place preview**
A map and flight choices for a recent Earth place. The initial zoom fits the launch area in the map above the attribution strip. **Fly now** enters Free Flight at the launch pin, which can move up to 3 km north or south and 3 km east or west of the saved place. **Reset pin** returns it to the saved place. Select a saved race row to see its gates on the map. **Start** on that row launches the race at the original place.

**Race manager / race builder**
The race manager lists the place's saved races by latest edit, with gate counts and Lap or Point-to-Point modes. The race builder edits the gates of the selected race, with a gate list and separate selected gate controls. Race files in `courses/` store a version 2 library per place, including any migrated single race. The race HUD's **Restart** resets the run at Gate 1.

**Recent places**
Up to 12 entries in `recent-places.json` with label, coordinates, last visit, favorite and cached elevation. Each compact card shows the name, country, coordinates and last visit on one line. A separate right-side Home card shows the selected recent place's 640 × 360 JPEG thumbnail when available. Thumbnails live under `place-thumbnails/`, keyed by latitude and longitude to four decimal places, independently of the research tile cache. Clearing cached tiles keeps the place and thumbnail. Confirming **Remove** deletes the place, its cached tiles and its thumbnail. Labels that are only coordinates are later reverse-geocoded in the background.

**Map picker**
The map picker opened by **+ Add place** on Home. **Satellite** uses Google imagery and displays an unavailable message if the imagery fails. **Map** uses Google street tiles with an OpenStreetMap fallback. Drag pans, wheel zooms, click drops a pin, and **Confirm place** commits.

**Launch spot search** (`FindLaunchSpot`)
Samples ground on a 5 m grid within 160 m of the origin. The first tier accepts only the exact origin sample and requires at least five samples within 15 m, a surface normal Y of at least 0.8 and 15 m of clear sky. It adjusts nearby sample heights by the pin's slope before applying the 3 m limit against the 10th percentile, allowing a sloped ground pin while rejecting a raised roof. It then broadens through 40 m, 80 m and 160 m with the same slope and sky checks, followed by relaxed slope and unrestricted tiers. The closest qualifying point wins and the launch spot is set 5 cm above the sampled or exact terrain height. If nothing qualifies the Viewer says "No open ground found near here: search another place".

**Open ground**
The user-facing phrase for the launch spot rule: low, fairly flat, and with sky above it.

## 21. Streaming colliders to Liftoff

**Object sphere**
The 120 m radius around the drone within which tile meshes are sent. Tiles count by their *bounds*, not their pivots, because large coarse tiles have far-away pivots.

**Ground radius**
15 m around the drone, and around the ground point below it. Meshes inside it must already be at Liftoff before the Viewer reports ground ready.

**Priority ground**
The tile directly below the launch spot or drone within the object sphere. The Viewer moves a downward ray hit to the front of each Objects frame so it is listed and sent first. Ground readiness can also sample terrain up to 15 km below the drone.

**Mesh queue / payload / cache**
Meshes enter a queue in the order they are listed. Each is serialised in slices (to avoid frame spikes), cached as a payload, and sent as MeshBlob chunks within a small per-frame time budget (4 ms, up to 2 MB). Liftoff bakes meshes with at least 256 triangles in the background and hands them to waiting colliders in batches of up to three per frame, with a 2 ms budget checked between meshes. When the Viewer mesh index passes 3000 entries it is trimmed, keeping listed and queued meshes. The separate 32 MB payload cache evicts the oldest payloads to make room.

**Ground ready (`GroundReady`, `GroundWhy`)**
The Viewer's own yes/no for "may Liftoff fly the drone here", plus the reason text when no. Ready requires a ground sample and the relevant meshes listed, sent, and past a one-second quiet period after any retry request. The Flight HUD says **Loading ground…** during a Viewer data hold.

**Below terrain**
The Viewer checks up to 15 km downward for ground from just above the drone. If that misses, it checks from higher up. If the fallback finds terrain more than 2 m above a spawned drone, the HUD shows **Below terrain — press R to reset**.

**Sent and quiet**
The strongest evidence the Viewer can have that Liftoff holds a mesh. There is no acknowledgement; Liftoff never says "received" or "cooked". A lost datagram therefore shows up as a short re-request hold.

**Withhold**
A self-test control: while on, the Viewer sends empty Objects frames so Liftoff drops every tile collider (the drone must then fall).

**Main ground ready (`MainGroundReady`)**
Ground ready counting only the main tileset, not a snapshot. Gates the snapshot-to-main handoff.

## 22. Diagnostics

On by default; `--no-viewer-diagnostics` turns them off for timing runs. Everything goes to `Player.log` with the prefix `ViewerDiagnostics`, in invariant culture, never containing the key, tokens, tile URLs or collider names.

| Line | Meaning |
|---|---|
| `load_start` | A load began; place, tile detail and switches |
| `load_profile` | Periodic load figures: frame times, tiles created, cached raycast meshes (the existing `colliders_total` field), world-stream totals, cache hits |
| `auto_recover_tileset` | Automatic retry scheduled or triggered, with attempt and HTTP code |
| `first_tile`, `first_origin_ground`, `first_full_view` | The milestones in section 18 |
| `overview_camera_move` | Why and how the overview camera moved |
| `long_frame` | A frame over 0.5 s, with focus and load state |
| `application_focus` / `application_pause` | Focus changes |
| `memory ...` | Memory at milestones, before and after a place change or Home release |
| `snapshot_saved`, `snapshot_ready`, `snapshot_handoff`, `snapshot_kept` | Place snapshot lifecycle |
| `research_cache` | Cache hit/miss and size counters |

**Build GUID**
Unity's id for one build, logged at startup. It matches one app build across build and runtime logs. It identifies a build, not a source revision.

**Stats overlay**
The compact panel near the top of Flight shows frame rate, 1% low and worst frame over the last 300 frames, active tile primitives, cached CPU raycast meshes, PhysX collider count (zero), tiles created per second, tile load, frustum culling status, stream time and counts, and Liftoff's status line. Toggle **Perf Overlay** from the pause menu’s **Flight** tab. It hides in the race manager and builder and sits below the timer and notices during a race. **FPS Counter** is the separate upper-left readout in Flight, enabled by default. The Viewer saves its preference.

---

# Tier 4: Build and test

## 23. The two deliverables

Every build produces two things, built separately and installed separately:

1. **Liftoff plugin DLL**: `LiftoffPassthru.Liftoff.dll` (net472), built with `dotnet` against Liftoff's own assemblies.
2. **Viewer app**: `Liftoff Earth.app` (macOS) or `LiftoffViewer.exe` (Windows), built by Unity.

"Build" without qualification means both. A plugin-only or Viewer-only build should be said so.

## 24. macOS build vocabulary

**Wrapper** (`./build.sh`) and **build script** (`tools/build_viewer_macos.sh`)
`build.sh` is the normal entry point: it parses options, takes the build lock, builds the plugin, calls the build script for the Viewer, and optionally installs. `--viewer-only` skips the plugin build and its prerequisites. The build script does the Unity work. Say "run build.sh"; mention the inner script only when debugging the Viewer step.

**Build lock**
A directory under `Build/` that stops two builds touching the project, cache and output at once.

**Isolated project / build cache**
A persistent, separate Unity project at `Build/liftoff-viewer-cache`, so the original Unity project can stay open. The first build fills Unity's `Library` there (a **cold build**); later builds are **warm builds**. No timing is promised. `--clean-viewer` deletes the cache for a cold rebuild but keeps the last completed app.

**Authored sources**
Project files we wrote (Assets, Packages, ProjectSettings). Each build syncs them into the isolated project and deletes stale ones. Shared code is synced separately and compared by content checksum, so same-size edits with an unchanged modification time are still copied.

**Stable app path**
`Build/Liftoff Earth.app`. Always the latest completed build.

**Rollback app**
A hidden, timestamped copy of the previous app (`Build/.liftoff-viewer-rollback-<date>-<time>-<pid>.app`). A successful build replaces the stable app transactionally and leaves the old one beside it. A failed or incomplete Unity build leaves the previous app in place.

**Viewer arch**
`./build.sh` defaults to `arm64` when `uname -m` reports `arm64` and to `x86_64` otherwise. Pass `--viewer-arch arm64|x86_64` to override it. Direct calls to `tools/build_viewer_macos.sh` default to `x86_64` and accept `LIFTOFF_VIEWER_ARCH`. ARM64 builds need Unity's macOS ARM64 build support. The build checks that `lipo -archs` prints exactly the requested architecture.

**Key scan**
A fail-closed check that no API-key-shaped string is in the copied project or the built app. A missing scanner fails the build rather than skipping the scan.

**Info.plist post-process**
After Unity builds, `tools/set_macos_app_plist.py` turns off App Nap and automatic termination (so tile streaming keeps going while Liftoff has focus) and the app is re-sealed ad hoc.

**Game root / `GAME_ROOT`**
The directory containing `Liftoff.app` (not the app itself). Defaults to the standard Steam path. Also where `run_bepinex.sh` and `BepInEx/` live.

**Install** (`--install`, opt-in)
Copies only the plugin DLL to `GAME_ROOT/BepInEx/plugins/LiftoffPassthru/`. Needs Liftoff closed and BepInEx already present. The previous DLL is moved to a unique timestamped path under `GAME_ROOT/plugin-backups/`, deliberately outside BepInEx's plugin scan, and restored if the install fails. Without `--install` no game file changes.

**Build logs**
`Build/logs/` holds `liftoff-plugin-build.log`, `viewer-build.log` and `unity-player-build.log`, plus any investigation notes written alongside them. `Build/` is git-ignored.

**Signed macOS release**
The manually dispatched **Signed macOS release** workflow packages an Apple Silicon Viewer from a published release archive. It signs the Viewer and DMG with Developer ID, obtains and staples Apple notarization tickets, and stages the DMG, Liftoff plugin ZIP and checksums in a GitHub release draft.

## 25. Windows build vocabulary

- **Neutral-path copy**: `tools/build_viewer.ps1` builds from a copy of the project at a neutral path (default `C:\build\LiftoffEarth`) so Unity does not embed the repo folder or user name in debug records.
- **Package** (`dist/LiftoffEarth-<version>/`): assembled by `tools/package_liftoff_earth.ps1` from the Windows Viewer build, plugin DLL, `README.md`, and `LICENSE` (no BepInEx loader bundled), then scanned for leftover mentions of the old project and for API keys.
- **Local GitHub Release** (`dist/release-<tag>/`): assembled and optionally published by `tools/publish_release.sh` (no BepInEx loader bundled, fail-closed secret scan, `SHA256SUMS.txt`).
- **Junction vs symlink**: `Assets/Shared` is a directory junction on Windows (`setup_viewer_links.ps1`) and a relative symlink on macOS (`setup_viewer_links.sh`). It is local to each checkout and git-ignored.
- **Unity entry points**: menu **Viewer > Build Windows exe** / **Build macOS app**, and batch methods `BuildFromCommandLine` / `BuildMacFromCommandLine` in `Assets/Editor/BuildViewer.cs`.

## 26. Tests and checks

Every claim should say which of these produced it. They are listed from weakest to strongest:

| Level | What it is | Where it runs | What it can prove |
|---|---|---|---|
| **Read** | Code inspection | anywhere | Only that the logic looks right |
| **Fixture test** | Python tests on temporary folders and fake tools (`tools/test_macos_port.py`, `tools/test_research_tile_cache.py`) | VM or Mac, no Unity | Build and install script behaviour, path handling, source-level invariants. Does *not* compile C# or prove game behaviour |
| **Static check** | `sh -n` / `bash -n` / `zsh -n` on scripts, `py_compile`, csproj XML parse, `git diff --check` | VM or Mac | Syntax and whitespace |
| **Compile** | `dotnet build` of the plugin; Unity compiling the Viewer | Mac with game DLLs / Unity | The code builds against real references |
| **Wire test** | `tools/wire_tests.py`: scenarios `hold`, `release`, `ground_drop`, `far_objects`, `legacy`, `host_vanishes` against a real Liftoff free flight | Mac, Liftoff running, Viewer **not** running | Liftoff-side protocol behaviour (the Liftoff plugin) |
| **Self-test (F10)** | The Viewer's own check of the whole chain with real Liftoff: launch spot, ground gate, drone resting on tile colliders, pose rate, goggles camera, a control run with colliders withheld, recovery | Mac, Liftoff in a free flight, hands off the sticks | End-to-end behaviour; results in `src/GoogleEarthViewer/autotest/results.log` plus `shots/` |
| **Flight** | A person flying with a radio | Mac | What the pilot actually experiences |

A passing fixture or static check is not a flight result. **Verified** in this repo means a Wire test, Self-test or Flight on the physical Mac.

**Control run**
Part of the Self-test: it withholds colliders so the drone must fall through. It exists to prove the "drone rests on ground" check *can* fail.

**Viewer UI tour**
The Viewer's opt-in `-ui-tour` run waits for Home to draw, clicks through Home and the Flight pause menu, checks state changes, and records screenshots and `report.json`. It checks compact cards, equal-width selectors and the pause-only shortcuts. It exercises Fly now, the place preview and launch pin, the pause drawer and Flight HUD, and the race manager and builder without saving pilot data. It creates and saves a race in memory, starts and restarts it, and launches it again from its preview row. It records control rectangles in window coordinates using the Viewer UI scale and the accumulated origin of scroll views and groups. Synthetic mouse passes bypass native scroll view and group clipping. The tour converts window positions to local coordinates and clips events against the requested pointer position, allowing captured drags and releases to cross clip boundaries. Leaving a clip restores an active parent event from `Ignore`. Repaints use native clipping. Drag deltas are divided by the Viewer UI scale. Failed interactions log the requested window and target-local mouse positions along with mouse capture state in `Player.log`. The tour captures the race manager, race builder, normal Flight HUD and upward views of clouds, including `10b_overcast_clouds.png`. Before launching the preferred place (Positano when available), the tour visits Golden Gate Park for eight greenery screenshots and a 90-frame orbit. Only the main camera requests park coverage. The five wide and three close-up screenshots share a locked ground fit. Each view settles separately and repeats only its own group if geometry changes. The orbit warms four headings in sequence and logs geometry changes without restarting. Run 4 budgets 8% of the remaining tour time per heading, clamped to 1–1.5 seconds.

**Fulton tour and arenaPerf (Run 4)**
The standard tour captures street, seam and overview views in Original, Modular and Hybrid. It records 23 rows in `report.json` under `arenaPerf` (six street and overview baselines plus 17 street-level tests in Hybrid, including separate runs with post-processing and Phase 3 Tile Streaming turned off). Each building and tree inspection waits up to 28 seconds for the map to settle, subject to the remaining tour time. After two warmup frames, streamed Modular and Hybrid views wait up to six seconds for tile preparation and foliage updates, subject to the remaining tour time. Each measurement samples ten frame intervals for average and p95 frame time. The tour captures the F8 menu. Only `--arena-sweep` adds screenshots for individual changes. The Viewer logs placed street prop counts and each `ArenaPerf` measurement to `Player.log`. It writes `report.json` after Fulton and again when the tour ends.

**Tour timing and settlement**
The Viewer shares a 240-second deadline across all steps and repeats. The host harness defaults to 210 seconds. Use `--timeout 150` for the Run 4 target. After setting the camera pitch or changing to Overcast, it waits up to 120 seconds for the first cloud capture and up to 15 seconds for each later cloud capture. The active, enabled, unsuspended main tileset must report 100% live progress with current-load ground, full loading range, no place load, release, snapshot ground hold or portal teleport pending, and no tiles created in the last second. Both total and main active counts must reach 40 on Earth or 1 on the Moon. The view, detail settings, counts and geometry signature (`sig`, an order-independent 64-bit FNV-1a hash of active main tile bounds and mesh counts) must stay stable for 2.0 s. The tour rechecks immediately before each cloud capture. Writing each screenshot has a separate 8-second deadline. A timeout or changed state fails the step before the screenshot. The **host harness** (`tools/host_harness.sh`) accepts `tour`, `viewer+tour` and `build+tour` with an optional window size on line two. It stages an existing app in a private host cache and replaces that copy after a successful build. Build output is in `Build/.harness/build.log`, the Viewer log is `Build/.harness/Player.log`, and reports and screenshots go under `Build/.harness/out`.

**Viewer shutdown**
The Viewer stops the Home map and place preview, cancels place lookups, unlinks Liftoff and disposes Cesium tilesets before stopping the research cache proxy. It then releases the environment resources. `ViewerDiagnostics shutdown phase=` lines record the order and any phase errors. The map picker stops logging when shutdown begins.

**Fake peer** (`tools/fakepeer_drone.py`)
A stand-in for either end of the bridge, used without the real program: it can pretend to be the Viewer (mode `valheim`, a leftover name; it sends a link, tiles or mesh objects, ground reports and the goggles heartbeat), or to be Liftoff (mode `liftoff`, circling a synthetic drone), and it can check a drone model file (`check-model`). Use it for protocol work when one end is unavailable.

**UDP probe** (`tools/udp_probe.py`)
Network-level check of the link: `echo` on one machine, `ping` from the other, sending datagrams from tiny to 60000 bytes and reporting loss and round-trip time. Written for the remote link.

**A/B run**
A controlled comparison changing exactly one variable (architecture, graphics API flag, preset, `--no-viewer-diagnostics`). Record the build GUID and place with each run. A changed result identifies a variable; it does not prove a cause.

**Runtime GUID**
The build GUID read from a run's `Player.log`; confirms which build the evidence came from.

**Private VM-local app copy**
A Viewer build copied to the VM's own disk and launched from there. Needed because the shared-folder path can serve a stale inode of the app (section 7).

**Logs**

- **`Player.log` / `Player-prev.log`**: Unity's log for the Viewer (the previous run is kept). All `ViewerDiagnostics` lines are here.
- **`BepInEx/LogOutput.log`**: BepInEx's log inside Liftoff; look for a line starting `Liftoff Passthru` to confirm the plugin loaded.
- **Build logs**: section 24.
- **Local ignored artifact**: investigation notes and logs under `Build/logs/` that are not committed.

## 27. Known stale names in tools and scripts

Leftovers from the earlier project that show up in these files. They do not change the meaning above, but expect them when reading:

- `tools/fakepeer_drone.py` mode `valheim` (means "the Viewer side").
- `tools/wire_tests.py` and `docs/DRONE_CONTRACT.md` mention the Valheim plugin as the other peer.
- `tools/package_liftoff_earth.ps1` scans for the word "Valheim" on purpose, to keep it out of shipped files.
- Self-test and "autotest" were once separate: **Self-test** is the Viewer's F10; "Autotest" belonged to the earlier terrain plugin (F6) and no longer applies.

---

## Not covered yet

- Liftoff plugin internals (the Liftoff end): `Bridge`, `LevelSwap`, `World`, `ModelExport`, `DroneAccess`, `FocusPatch`.
- A rewrite of `docs/DRONE_CONTRACT.md` to match sections 10-15.
