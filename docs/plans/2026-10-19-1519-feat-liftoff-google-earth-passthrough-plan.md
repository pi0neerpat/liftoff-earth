---
title: Liftoff Google Earth Passthrough - Plan
type: feat
date: 2026-10-19
topic: liftoff-google-earth-passthrough
artifact_contract: ce-unified-plan/v1
product_contract_source: ce-brainstorm
execution: code
---

# Liftoff Google Earth Passthrough - Plan

## Goal Capsule

- **Objective:** Fly the real Liftoff Skyeliner drone, with the pilot's own radio and settings, over Google's photorealistic 3D rendering of any place on Earth, and crash into what is there.
- **Means:** A standalone viewer app takes the role Valheim played in the existing passthrough (KTD1). It draws the world and supplies the colliders. Liftoff keeps simulating the drone.
- **Execution profile:** Liftoff-side work (U1, U2) and the viewer (U3 to U7) are code; the viewer can only be built and flown on the pilot's PC.
- **Stop conditions:** Stop and ask the pilot if the U4 spike shows Google tiles cannot give usable colliders.
- **Product authority:** The user (pilot and sole developer). Surrounding ideas (globe picker, weather, publishing) are not active scope.
- **Open blockers:** None.

## Product Contract

### Summary

A standalone Windows viewer app streams Google Photorealistic 3D Tiles for a place the pilot searches for by address, landmark or lat/lon. It puts a launch spot on the real ground there, shows Liftoff's camera view over the real scenery while flying, and feeds Liftoff terrain, building and tree colliders built from the tiles. The existing Liftoff-side mod and bridge contract (`docs/DRONE_CONTRACT.md`) carry over. The Valheim host is replaced.

### Problem Frame

The Skyeliner passthrough only works over Valheim's invented world. The pilot wants the same exact-flight-model experience over real places. Valheim supplied everything outside the drone: the picture, the ground, and the objects to hit. Google Earth has no game or plugin point to play that part, so the host role needs a new home.

### Key Decisions

- **The host is a standalone viewer app**, not code inside Liftoff and not a browser page. Governs R4, R5, R7. (session-settled: user-directed — chosen over in-Liftoff streaming and a browser viewer: keeps Liftoff-side changes small and reuses the existing bridge design.)
- **Places are chosen with a search box plus coordinates.** Governs R1. (session-settled: user-directed — chosen over a clickable globe and a config file: covers "wherever I want" at the lowest cost.)
- **The drone collides with terrain, buildings and trees**, not terrain alone. Governs R7. (session-settled: user-directed — chosen over terrain-only and a switchable mode.)
- **Personal-use posture toward Google's terms.** Tile-derived colliders are built live and kept in memory only. This is a known grey area under the Map Tiles API policies, which limit use to visualization. It blocks any public release of the mod. Governs R7, R10.

### Requirements

**Place and launch**

- R1. The pilot can type an address, landmark or lat/lon in the viewer and the world loads at that place.
- R2. A launch spot sits on the real ground at the chosen place, with a pilot-chosen heading.
- R3. The pilot can pick a new place without restarting either game. The drone respawns at the new launch spot.

**World and view**

- R4. The viewer draws Google Photorealistic 3D Tiles around the drone and streams more detail as the drone moves.
- R5. While flying, the viewer shows Liftoff's active camera view (FPV, line-of-sight or chase, with its field of view) over the tiles, with the drone model exported from Liftoff as in the Valheim version.
- R6. The Google logo and aggregated data attributions are visible whenever the world is drawn.

**Collisions**

- R7. The drone collides with terrain, buildings and trees near it, using colliders built from the tile geometry as it loads and kept only in memory.
- R8. Liftoff does not release the drone until the ground under the launch spot has loaded. If ground under the drone drops out mid-flight, the drone is held and the pilot is told.

**Bridge and controls**

- R9. Flight behaves as in the Valheim passthrough: Liftoff simulates the drone and reads the pilot's own radio, and the pilot can link, toggle goggles, reset and unlink from the viewer.
- R10. The Google Maps Platform API key comes from a local user setting and never appears in shipped files or logs. The viewer shows a clear message on a quota or authentication rejection and does not retry in a loop.

### Key Flows

- F1. Fly somewhere new
  - **Trigger:** The pilot has Liftoff in a free flight and the viewer open.
  - **Steps:** Pilot searches a place, picks a heading, links; the viewer loads tiles and colliders at the launch spot; Liftoff releases the drone; pilot turns goggles on and flies.
  - **Outcome:** The pilot is flying the Skyeliner over the real place.
  - **Covered by:** R1, R2, R4, R5, R8, R9
- P2. Change place mid-session
  - **Trigger:** The pilot searches a different place while linked.
  - **Steps:** The viewer unlinks, loads the new place, and relinks; Liftoff respawns the drone at the new spot.
  - **Outcome:** The pilot is at the new place with no restart.
  - **Covered by:** R3, R8

### Acceptance Examples

- AE1. **Covers R1, R2, R4.** Given the viewer is open, when the pilot searches a well-known landmark, then its 3D scenery appears and a launch spot sits on the ground next to it.
- AE2. **Covers R7.** Given the drone is flying toward a building, when it hits a wall, then it collides, takes Liftoff's normal crash damage, and does not pass through.
- AE3. **Covers R8.** Given the network drops mid-flight and nearby tiles unload, when the ground under the drone disappears, then the drone is held and the pilot sees a warning rather than the drone falling through the ground.
- AE4. **Covers R10.** Given Google rejects requests for quota, when the viewer next fetches tiles, then it shows a quota message and stops fetching until the pilot retries.

### Success Criteria

- The pilot flies the Skyeliner around a recognisable real landmark, hits a building, and the crash reads as plausible.
- The pilot flies at two different cities in one session without restarting Liftoff.
- Flight feel is unchanged from Liftoff's own, since Liftoff still simulates the drone.

### Scope Boundaries

**Deferred for later**

- A clickable globe place picker and place bookmarks.
- A ground-only collision mode (and a switch between modes).
- Weather, time of day and other scenery controls.
- Flying across large distances in one flight (each place uses its own flat local frame).

**Outside this plan**

- Any Valheim-specific part: ghost-mode player, Valheim objects and terrain.
- Public release of the mod. The Google terms posture above rules it out.
- Multiplayer.

### Dependencies / Assumptions

- The pilot has a Google Maps Platform API key with billing enabled and its own usage limits, set in the local config.
- The existing Liftoff-side mod (`src/LiftoffPassthru/LiftoffSide`) and `docs/DRONE_CONTRACT.md` stay the basis for the bridge. This is checked against the file list only; how much of `LiftoffSide` is host-agnostic has not been read.
- The drone only covers about a kilometre, so a flat local frame around each launch spot is accurate enough.
- Photorealistic tile meshes are rough (melted trees, uneven roofs, holes), so crashes will feel less clean than Valheim's authored colliders.
- Runs on the pilot's host PC with a GPU. The VM has none, so in-game checks happen there.

### Outstanding Questions

**Resolve Before Planning**

None.

**Deferred to Planning**

- Whether Cesium for Unity builds usable colliders from Google's tiles in the version it requires (U4 spike).
- Where the launch spot goes when the ground is steep or on a roof.
- How the viewer observes a Google quota or authentication rejection from Cesium.

### Sources / Research

- `docs/DRONE_CONTRACT.md` — the existing Liftoff ⇄ Valheim bridge being reused.
- [Map Tiles API policies](https://developers.google.com/maps/documentation/tile/policies) — visualization-only use, no caching or extraction, and logo and attribution rules.
- [Photorealistic 3D Tiles in Cesium for Unity](https://cesium.com/learn/unity/unity-photorealistic-3d-tiles) — one candidate for the viewer; physics-mesh support for Google tiles is unconfirmed.
- universal-modder KB: `techniques/choosing-a-mashup-route.md` and `techniques/geometry-transfer-host-draws-guest-meshes.md`. A KB search for Google Earth and Liftoff found nothing.

---

## Planning Contract

**Product Contract preservation:** Product Contract unchanged except that two Outstanding Questions were resolved into KTDs below and removed from that list.

### Key Technical Decisions

- KTD1. **The viewer is a Unity app using Cesium for Unity, loading Google's tileset from its URL with the pilot's key** (no Cesium ion account). Unity matches Liftoff's engine, so `src/LiftoffPassthru/Shared` and the drone-model code port directly. Chosen over a browser viewer and a hand-built 3D Tiles renderer. The Unity version, direct-URL loading and mesh readability are unverified, and U4 proves them first. Realises the host decision in Key Decisions.
- KTD2. **Colliders reuse the existing Objects and MeshBlob channels.** Each loaded tile mesh is sent as a static mesh object, so Liftoff builds MeshColliders with the code in `src/LiftoffPassthru/LiftoffSide/World.cs` and no new geometry message is needed. All tile geometry shares one collision category, since the meshes cannot separate ground from buildings or trees. Governs R7.
- KTD3. **A ground gate, added to the contract without a version bump.** `Link` gains an optional trailing byte. When it is set, Liftoff waits for a new host-to-Liftoff `Ground` message before spawning and holds the drone while ground is reported missing. A host that sends no byte (Valheim) behaves exactly as today. Chosen over reusing `World.HasTileAt` plus its 10 s timeout, which would release the drone before mesh ground exists. Governs R8.
- KTD4. **One copy of the shared wire code.** The viewer project reaches `src/LiftoffPassthru/Shared` through a directory junction made by a setup script, so the protocol cannot fork between the programs.
- KTD5. **Place changes move the georeference origin on a single tileset.** The launch spot becomes the origin, so Unity's Y-up local frame matches Liftoff's axes and the existing pad translation applies unchanged (`docs/DRONE_CONTRACT.md` section 2). One tileset session is kept for the whole run because Google caps new root tileset requests per day. Governs R3.
- KTD6. **The API key comes from `%LOCALAPPDATA%\LiftoffPassthru\viewer.json` or the `GOOGLE_MAPS_KEY` environment variable**, never from the repo, and any logged URL has the key masked. Governs R10.
- KTD7. **Place search uses Google's Geocoding API on the same key**, with typed lat/lon parsed locally and needing no API. Chosen over OpenStreetMap search to keep one provider and one set of terms; it needs the Geocoding API enabled in the pilot's Google project. Governs R1.

### High-Level Technical Design

Component topology after this plan. The prose and KTDs are authoritative.

```mermaid
flowchart TB
  G[Google Photorealistic 3D Tiles] -->|HTTPS, pilot's key| V[Viewer app: Unity + Cesium]
  GC[Google Geocoding API] --> V
  V -->|Link + ground gate, Objects, MeshBlob, Ground, Goggles| L[Liftoff + LiftoffPassthru plugin]
  L -->|Pose 100 Hz, Model, Status, NeedMesh| V
  R[Pilot's radio] --> L
```

Launch and ground-gate sequence (R2, R3, R8):

```mermaid
sequenceDiagram
  participant P as Pilot
  participant V as Viewer
  participant L as Liftoff
  P->>V: search place
  V->>V: move origin, load tiles and colliders
  V->>L: Link (pad, yaw, ground gate on)
  L->>L: hide level, wait
  V->>L: Objects + MeshBlob (tile meshes)
  V->>L: Ground ready
  L->>L: place drone on pad
  L->>V: Pose stream
  Note over V,L: Ground missing mid-flight: V sends Ground missing, L holds the drone
```

### Assumptions

- The Liftoff-side plugin builds against the pilot's Liftoff install (the `V:` share on the dev VM), and a Unity Editor is installed on the pilot's PC. Neither is checkable from this VM.
- Cesium for Unity's `createPhysicsMeshes` produces colliders for Google tiles. The Cesium for Unity 1.26.0 reference lists the property; behaviour on Google tiles is unconfirmed.
- A non-convex static MeshCollider built from a Google tile mesh is workable at the sizes involved. U2 measures this.

### Alternative Approaches Considered

- **Heightfield-only world through the existing Tile channel.** Smallest change and gentlest on Google's terms, but it drops buildings and trees, which the pilot chose to keep. It stays the fallback if tile colliders fail, and using it needs the pilot's say (see Risks).
- **A new bespoke tile-mesh message.** Cleaner naming, but it duplicates mesh handling in `World.cs` for no behavioural gain (KTD2).

### Scope Boundaries (planning)

**Considered and not built**

- A tile-request counter against the key's daily limit. Google enforces the limit and the viewer reports the rejection (R10); build a counter only if the real cap proves tight in use.
- Decimating tile meshes before sending. Build only if U6 measurements show UDP or cooking cost is a problem.

### Risks & Dependencies

| Risk | Handling |
|---|---|
| Google tile meshes are unreadable, or Cesium yields no physics meshes for them | U4 proves this before other viewer work. On failure, stop and ask the pilot; the fallback is terrain-only through the Tile channel. |
| Cooking large static MeshColliders hitches Liftoff's main thread | U2 measures it and moves baking off the main thread if it hitches. |
| Holes or seams in tile geometry let the drone fall through | The ground gate holds the drone when ground near it is missing (R8); small seams remain a known limit. |
| Terms: colliders are derived from tile geometry | Personal-use posture in Key Decisions; keep meshes in memory only and do not publish. |
| Root tileset request cap (reported as 10,000 per day) | One session per run (KTD5). Check the current figure in the pilot's Google console. |
| Cesium's minimum Unity version differs from the Unity used for Liftoff | U4 pins the version Cesium requires; the shared code uses only APIs present in both. |

---

## Implementation Units

Phases: **A** Liftoff side and contract (U1, U2), **B** viewer (U3, U4, U6, U5), **C** end-to-end check (U7). U4 gates phase B.

### U1. Ground gate in the contract and Liftoff

- **Goal:** Add the optional ground gate (KTD3) so Liftoff waits for ground before spawning and holds the drone when ground is missing.
- **Requirements:** R8, R9.
- **Dependencies:** none.
- **Files:** `docs/DRONE_CONTRACT.md`, `src/LiftoffPassthru/Shared/Wire.cs`, `src/LiftoffPassthru/LiftoffSide/Bridge.cs`, `src/LiftoffPassthru/LiftoffSide/DroneAccess.cs`, `tools/fakepeer_drone.py`.
- **Approach:**
  1. Contract: `Link` gets an optional trailing `u8 groundGate`. A new V to L type `Ground` (18) carries `u8 state` (0 missing, 1 ready) at 5 Hz while the gate is on. Document both in sections 3 and 5.
  2. `Wire.cs`: add the type constant and keep `Version` at 1.
  3. `Bridge.cs`: read the optional byte (absent means off). With the gate on, replace the `HasTileAt` or 10 s spawn test with "Ground ready received", and treat a missing or stale (over 1 s) Ground message as missing.
  4. After spawn, hold the drone while ground is missing, name the cause in Status, and resume on ready. Pick the hold mechanism by a short characterisation of how the drone body behaves when frozen.
  5. `fakepeer_drone.py valheim`: add `--ground-gate`, sending the byte and Ground messages.
- **Execution note:** Keep the gate-off path unchanged in behaviour for the Valheim host.
- **Patterns to follow:** `Bridge.Receive`, `Bridge.SpawnOnPad`, and the message writers in `tools/fakepeer_drone.py`.
- **Test scenarios:**
  - Gate off (old Valheim host): a `Link` without the trailing byte still spawns on `HasTileAt` or the timeout.
  - Gate on, no Ground message: after `Link` the drone is not released and Status says it is waiting for ground.
  - Covers AE3. Gate on, Ground ready then missing for 2 s: the drone is held, Status names the cause, and ready again resumes flight.
  - Gate on, Ground messages stop entirely: after 1 s Liftoff treats ground as missing and holds.
  - Extra trailing bytes on `Link` are ignored.
- **Verification:** The fake host drives all five cases against Liftoff on the pilot's PC, and the Valheim plugin pair still links as before.

### U2. Tile-mesh colliders on the Liftoff side

- **Goal:** Make `World` handle large static tile meshes (KTD2) without hitching and unload them cleanly.
- **Requirements:** R7.
- **Dependencies:** U1.
- **Files:** `src/LiftoffPassthru/LiftoffSide/World.cs`, `tools/fakepeer_drone.py`.
- **Approach:**
  1. Confirm a static mesh object without the convex flag builds a working non-convex MeshCollider (the code path exists).
  2. Raise or chunk past the 64 MB blob limit only if a tile exceeds it.
  3. Bake collider meshes off the main thread before assigning them, if cooking time hitches.
  4. Let the category used for tile geometry be set through the existing `Mat.*` settings keys, defaulting to the stone or other material.
  5. `fakepeer_drone.py valheim`: add `--mesh-ground`, sending a large triangle-mesh floor and a wall as MeshBlob objects.
- **Execution note:** Measure cooking time for a mesh of about 100,000 triangles before deciding on step 3.
- **Patterns to follow:** `World.SetObjects`, `World.SetMeshBlob`, `World.ApplyMaterialSettings`.
- **Test scenarios:**
  - Covers AE2. A mesh floor and a mesh wall as objects: the drone rests on the floor and collides with the wall with Liftoff's damage.
  - A 100,000-triangle mesh blob arrives in chunks and its collider is assigned once complete, with no frame over 50 ms on the pilot's PC.
  - An Objects frame that stops listing a tile removes its collider.
  - A lost chunk is re-requested through `NeedMesh` and the collider appears after the resend.
- **Verification:** Fake-host runs show the drone resting, crashing and recovering as above, with frame times logged.

### U3. Viewer shell: link, pose, drone and camera

- **Goal:** A Unity viewer that stands in for Valheim on the wire and shows the live drone and Liftoff's camera view over a flat placeholder world.
- **Requirements:** R5, R9.
- **Dependencies:** U1.
- **Files:** `src/GoogleEarthViewer/Packages/manifest.json`, `src/GoogleEarthViewer/ProjectSettings/`, `src/GoogleEarthViewer/Assets/Scripts/Link.cs`, `src/GoogleEarthViewer/Assets/Scripts/DroneProxy.cs`, `src/GoogleEarthViewer/Assets/Scripts/FlightCamera.cs`, `src/GoogleEarthViewer/Assets/Scripts/Osd.cs`, `tools/setup_viewer_links.ps1`.
- **Approach:**
  1. `tools/setup_viewer_links.ps1` creates the junction to `src/LiftoffPassthru/Shared` (KTD4).
  2. Port the receive loop, clock-offset mapping and pose interpolation from `src/LiftoffPassthru/ValheimSide/Link.cs`, listening on port 47630 and sending `Link`, `Goggles` (10 Hz), `Reset` and `Unlink`.
  3. Port `DroneProxy.cs` with a plain lit material in place of Valheim's Cart material, and the camera mirroring from `Pilot.cs` (pose, FOV, near plane, culling mask) without any player or ghost-mode logic.
  4. Keys and OSD follow the Valheim plugin's defaults: Insert link, Home goggles, PageUp reset, End unlink.
- **Patterns to follow:** `src/LiftoffPassthru/ValheimSide/Link.cs`, `DroneProxy.cs`, `Pilot.cs`.
- **Test scenarios:**
  - Against `fakepeer_drone.py liftoff`: the viewer loads the synthetic model and the drone circles over the placeholder ground.
  - A pose jump over 25 m is not interpolated across.
  - The goggles heartbeat reaches the fake peer at about 10 Hz only while the flight view is on.
  - Losing the pose stream for over 1 s shows "link lost" and drops the goggles state.
- **Verification:** On the pilot's PC with real Liftoff, the drone model matches the Valheim version and the camera view follows Liftoff's FPV.

### U4. Google tiles, key handling and attribution

- **Goal:** Stream Google Photorealistic 3D Tiles in the viewer with the key from local config, physics meshes on, and the required logo and attribution visible.
- **Requirements:** R4, R6, R10.
- **Dependencies:** U3.
- **Files:** `src/GoogleEarthViewer/Packages/manifest.json`, `src/GoogleEarthViewer/Assets/Scripts/WorldTiles.cs`, `src/GoogleEarthViewer/Assets/Scripts/ViewerSettings.cs`, `src/GoogleEarthViewer/Assets/Scripts/LogMask.cs`.
- **Approach:**
  1. **Spike first:** add Cesium for Unity at the version it requires, set the tileset to load from the Google URL, and confirm tiles appear, physics meshes are created as MeshColliders, and the meshes can be read for sending. Record the result in `docs/` and stop here if it fails (Risks).
  2. Load the key per KTD6 and mask it in every logged URL and exception.
  3. Set frustum culling and the culled-error settings the Cesium docs describe so physics coverage surrounds the drone, not only the camera view.
  4. Turn on on-screen credits and confirm the Google logo and data attributions show; fix placement if either is missing.
  5. Show Google rejections (authentication, quota) as an on-screen message and stop retrying.
- **Execution note:** Do the spike before any other viewer work; everything after it assumes it passes.
- **Patterns to follow:** The Cesium for Unity sample scene `07_CesiumGoogleMapsTiles`.
- **Test scenarios:**
  - Covers AE1 (partly). With a valid key, tiles appear around a typed lat/lon.
  - Covers AE4. A deliberately wrong key shows an authentication message and no repeated requests.
  - The key never appears in `Player.log` or the viewer's own log.
  - The Google logo and attributions are visible while flying, including in the goggles view.
  - Tiles outside the camera view but near the drone still have colliders.
- **Verification:** A screenshot with the logo and attributions; a search of the viewer logs for the key finds nothing.

### U6. Collider stream to Liftoff and the ground signal

- **Goal:** Send the tile meshes around the drone to Liftoff and report whether ground is ready.
- **Requirements:** R7, R8.
- **Dependencies:** U2, U4.
- **Files:** `src/GoogleEarthViewer/Assets/Scripts/WorldStream.cs`, `src/GoogleEarthViewer/Assets/Scripts/GroundMonitor.cs`.
- **Approach:**
  1. At 10 Hz list the tile colliders within a radius of the drone as `Objects` entries (static mesh shape, the shared category, a key derived from tile identity and version), mirroring `ValheimSide/WorldStream.cs`.
  2. Answer `NeedMesh` by sending the mesh as `MeshBlob` chunks, as `SendMeshes` does.
  3. `GroundMonitor` casts down from the launch spot and from the drone and sends `Ground` ready or missing at 5 Hz (KTD3); missing when no collider lies within a short distance below the drone.
  4. Keep meshes in memory only.
- **Patterns to follow:** `src/LiftoffPassthru/ValheimSide/WorldStream.cs`.
- **Test scenarios:**
  - Covers AE2. Flying into a building: Liftoff collides and takes crash damage.
  - A tile that unloads drops out of the `Objects` list and its collider disappears in Liftoff.
  - With tiles unloaded under the drone, `Ground` reports missing within 1 s and the drone is held.
  - A tile mesh larger than one chunk arrives intact (hash match) after a dropped chunk.
- **Verification:** Liftoff's status line shows the object and mesh counts rising as the drone moves, and a crash against a real building registers.

### U5. Place search, launch spot and place changes

- **Goal:** Search a place, put the launch spot on the real ground, and change places without restarting either game.
- **Requirements:** R1, R2, R3.
- **Dependencies:** U4, U6.
- **Files:** `src/GoogleEarthViewer/Assets/Scripts/PlaceSearch.cs`, `src/GoogleEarthViewer/Assets/Scripts/Launch.cs`, `src/GoogleEarthViewer/Assets/Scripts/SearchUi.cs`.
- **Approach:**
  1. An IMGUI search box takes an address, landmark or `lat,lon`. Coordinates are parsed locally; anything else calls the Geocoding API (KTD7), with a clear message when that API is not enabled.
  2. Move the Cesium georeference origin to the result (KTD5), wait for ground, find the surface height by a downward raycast, and place the launch spot with the pilot's chosen heading.
  3. On a place change while linked: send `Unlink`, move the origin, then `Link` again with the ground gate on, so Liftoff respawns at the new spot.
  4. Reject a launch spot with no ground within a timeout and tell the pilot.
- **Patterns to follow:** `ValheimSide/Link.cs` `DoLink` for the pad and yaw.
- **Test scenarios:**
  - Covers AE1. Searching a well-known landmark loads its scenery and puts a launch spot beside it.
  - A typed `lat,lon` places the spot without calling the Geocoding API.
  - Searching a second city while linked relinks and respawns the drone with no restart and no new root tileset request.
  - A place with no 3D coverage (open ocean) reports no ground instead of spawning.
  - The Geocoding API disabled shows an actionable message.
- **Verification:** Fly at two different cities in one session (Success Criteria).

### U7. Host self-test and notes

- **Goal:** A one-key check in the real games and the notes the pilot needs.
- **Requirements:** R9; Success Criteria.
- **Dependencies:** U1 to U6.
- **Files:** `src/GoogleEarthViewer/Assets/Scripts/SelfTest.cs`, `README.md`, `docs/DRONE_CONTRACT.md`.
- **Approach:**
  1. Port the structure of `ValheimSide/SelfTest.cs`: link, ground ready, drone resting, pose rate, goggles camera, and a hold-and-resume check, with results to a `results.log` and `shots\` next to the viewer.
  2. README: a viewer section covering setup, the key file, enabling the Map Tiles and Geocoding APIs, keys, and the terms and personal-use note.
- **Test scenarios:**
  - The self-test passes on a loaded place and the log lists each expectation.
  - A control run with colliders withheld makes the resting check fail, proving the check can fail.
- **Verification:** `results.log` and screenshots from the pilot's run; the README steps reproduce the setup on a clean viewer folder.

---

## Delivery notes

Built and flown on the pilot's PC on 2026-10-19: U1 to U6 (gate, tile colliders, viewer, tiles, collider stream, place search with launch-spot finder), and U7's self-test (F10) and README. The F10 self-test passed 12 of 12 on 2026-10-19 (results in `src/GoogleEarthViewer/autotest/results.log`), including the control run that makes the drone fall when colliders are withheld. Changes made while flying that the units above do not mention:

- Liftoff's `FlyableZoneChecker` (respawns the drone outside the level's zone) is switched off while linked, and restored on unlink.
- Liftoff-side `LevelSwap` now also switches off colliders in roots it keeps whole (camera or spawn-point roots) and sweeps for new ones every 3 s; this removed invisible walls.
- `World.MissingMeshes` is computed from live objects, not remembered, because Cesium can destroy a tile mesh before it is sent.
- The launch-spot finder uses the 10th-percentile height as street level and relaxes its tests rather than refusing a place.

---

## Verification Contract

| Gate | Command or check | Covers |
|---|---|---|
| Liftoff plugin builds | `dotnet build -c Release src/LiftoffPassthru/LiftoffSide` | U1, U2 |
| Valheim plugin still builds | `dotnet build -c Release src/LiftoffPassthru/ValheimSide` | U1 (no regression) |
| Contract tests, Liftoff side | `python -I tools/fakepeer_drone.py valheim --link --ground-gate --mesh-ground` against Liftoff on the pilot's PC | U1, U2 |
| Viewer wire tests | `python -I tools/fakepeer_drone.py liftoff` against the viewer | U3 |
| Viewer self-test | the viewer's self-test key; read `results.log` and `shots\` | U3 to U7 |
| Key hygiene | search the viewer logs and the repo for the key | U4 |

The dev VM has no GPU and no Unity Editor, so U3 to U7 are verified on the pilot's PC.

## Definition of Done

- Every R and AE in the Product Contract is covered by a unit's tests or the self-test.
- Valheim mode still links and flies (the gate-off path).
- The key appears nowhere in the repo or logs.
- Abandoned spike or experiment code is removed.
