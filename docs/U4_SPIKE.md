# U4 spike: do Google tiles give usable colliders in Cesium for Unity?

Everything after plan unit U4 assumes this passes (docs/plans/2026-10-19-1519-feat-liftoff-google-earth-passthrough-plan.md).
It needs the Unity Editor, which the dev VM does not have, so it runs on your PC. About 30 minutes.

## Before you start
1. In your Google Cloud project, enable **Map Tiles API** (and later **Geocoding API**). Billing must be on.
2. Put the key where the viewer reads it, not in the repo: set the user environment variable `GOOGLE_MAPS_KEY`, or write
   `%LOCALAPPDATA%\LiftoffPassthru\viewer.json` as `{ "googleMapsKey": "..." }`. (The key pasted in chat during planning
   should be restricted to those APIs or replaced, since chat history keeps it.)
3. Run `powershell -File tools\setup_viewer_links.ps1` once (already done on the dev VM; the junction is local to each checkout).

## Steps
1. Open `src/GoogleEarthViewer` in Unity. `ProjectSettings/ProjectVersion.txt` names 2022.3.62f3 (Liftoff's own Unity);
   a newer 2022.3 LTS is fine, accept the upgrade prompt.
2. Package Manager, **Add package from git URL**, install Cesium for Unity (https://github.com/CesiumGS/cesium-unity,
   follow its README for the current install line). Note the version it installs and its stated minimum Unity version.
3. In a scratch scene add a **CesiumGeoreference** (origin e.g. 51.5007, -0.1246, 50) and a child **Cesium3DTileset**:
   `tilesetSource = FromUrl`, `url = https://tile.googleapis.com/v1/3dtiles/root.json?key=<your key>`,
   `createPhysicsMeshes = true`, `showCreditsOnScreen = true`, `enableFrustumCulling = false`.
4. Press Play and record:
   - [ ] tiles appear (Google scenery around the origin)
   - [ ] Google logo and data attributions show on screen
   - [ ] tile GameObjects carry **MeshCollider** components with non-null meshes
   - [ ] `Physics.Raycast` straight down from 200 m above the origin hits a collider (try from a small test script)
   - [ ] the tile meshes are readable: `mesh.isReadable` is true on a MeshCollider's `sharedMesh`
   - [ ] approximate triangle count of the colliders within 100 m of the origin
5. Write the results (versions, ticks, counts, anything odd such as holes or seams) into this file under **Results**, or
   paste them into the chat.

## Outcomes
- All ticked: continue with U4 proper, then U6 and U5.
- Tiles show but no usable colliders or unreadable meshes: stop. The plan's fallback is terrain-only through the Tile
  channel, which drops buildings and trees, so it needs your decision.
- Direct URL does not load: try Cesium ion's Google asset as a stopgap, and say so; the plan assumed a direct URL.

## Results
Run 2026-10-19 on the pilot's PC: Cesium for Unity 1.26.0, Unity 2022.3.62f3, tiles from the direct Google URL.
- [x] tiles appear (Westminster)
- [x] Google logo and Data Attribution show on screen
- [x] tile GameObjects carry MeshColliders with meshes; all readable (`isReadable` true)
- [x] ray straight down hits a tile collider
- Near the hit: 28 colliders within 100 m, about 58,000 distinct triangles; one tile was 4,056 triangles.
- Found: tile GameObject names contain the full tile URL including the API key. U4 renames them (ViewerKey.Mask).
- Needed Unity built-ins the minimal manifest lacked: unitywebrequest (+texture, www, assetbundle), jsonserialize, terrain, animation.
Outcome: pass. U4 proper, U6 and U5 go ahead.
