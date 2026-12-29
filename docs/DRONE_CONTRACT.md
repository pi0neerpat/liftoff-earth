# Bridge contract: Liftoff ⇄ Viewer

Route: **live passthrough (state exchange) + runtime geometry transfer.** Liftoff (the guest) keeps simulating the
real drone: its motor/prop/battery model, flight controller, rates, PIDs, prop wash, ground effect, damage and
the user's own radio setup. The Viewer draws the drone, mirrors Liftoff's camera, and streams world collision meshes to Liftoff. References to Valheim describe the legacy peer.

Why not a reimplementation: the flight model is spread over obfuscated classes (per-prop `AddForceAtPosition`
with battery sag, damage, ground and ceiling effect; `ZetaFlightControllerSettings` + per-axis controllers;
100 Hz physics with Liftoff's own inertia and centre of mass). A rewrite would be an approximation; running
Liftoff is exact by construction.

## 1. Ownership

| Thing | Owner | Notes |
| --- | --- | --- |
| Drone physics, flight controller, crashes, prop damage, respawn | Liftoff | The Viewer never moves the drone |
| Controls | Liftoff (Rewired, the user's own bindings/calibration/rates) | read in the background while the goggles heartbeat is fresh |
| Ground and objects around the drone | Viewer | streamed to Liftoff as mesh colliders |
| Liftoff's own level geometry | — | colliders and renderers disabled while linked, restored on unlink |
| Camera while goggles are on | Liftoff's active camera pose + FOV, applied to the Viewer camera | FPV, LOS or chase: whatever Liftoff shows |
| Drone model | exported from the live Liftoff drone to `models/<hash>` in the shared per-user data folder | the exact build being flown |
| Player while goggles are on | Valheim: hidden, ghost mode, attached to the drone (zones stream around the drone) | goggles off teleports back to the pilot spot |

## 2. Units and axes

Both Unity: metres, left-handed, Y up. No axis conversion. One translation per link:

```
L = V - padV + padL      padV = Viewer launch spot (ground point chosen at link)
                         padL = first Liftoff DroneSpawnPoint plus the launch spot lift
```

The lift is `clamp(padV.y + 500, 1500, 15000)` metres upward. Binary world positions travel as Viewer-space doubles. Liftoff adds the fixed offset `padL - padV` to Viewer positions for the drone and colliders, then subtracts it for each Pose. A portal leaves this offset unchanged.

## 3. Channels (UDP, 127.0.0.1 only; the Viewer listens on 47630, Liftoff on 47631)

Header: `u32 magic "LPT1"`, `u16 version`, `u8 type`, `u32 seq`, `f64 sendTime` (sender's monotonic clock in seconds). The Viewer checks Pose order in sender time before converting to its own clock.
The wire protocol remains at `Wire.Version = 2`. Version 1 peers reject packets because of the widened Objects part fields. The Viewer shows its app version, `v0.2.3`, in a bottom-right badge that moves above the hotkeys box on Pause.

| Type | Direction | Rate | Payload | Late / lost |
| --- | --- | --- | --- | --- |
| `Status` 1 | L → V | 1 Hz | `u8 state (0 menu, 1 flight, 2 linked)`, `string text` | log + on-screen |
| `Model` 2 | L → V | 1 Hz once exported | `u32 hash, string dir, i32 nodes` | The Viewer loads the folder once per hash |
| `Pose` 3 | L → V | after each physics step for FPV, once per render frame for external views | `u32 hash, u8 flags, f64×3 pos, quat rot, v3 vel, v3 angVel, v3 camPos (drone-local), quat camRot (drone-local), f32 vFov, f32 near, i32 camMask, u8 nRpm, nRpm×f32, u16 nDyn, nDyn×(u16 node, v3 lpos, quat lrot, u8 bits 1=active 2=renderer)`, optionally followed by `u8 hasSticks, f32 throttle, f32 yaw, f32 pitch, f32 roll`. An absent trailer means no stick telemetry. Older peers ignore trailing bytes. `Version` remains 2. | interpolated `ViewDelay` behind, extrapolated ≤0.25 s, >1 s = link lost |
| `NeedMesh` 4 | L → V | 2 Hz while missing | `i32 n, n×u32 key` | The Viewer resends those meshes |
| `Link` 10 | V → L | on key | `f64×3 padV, f32 yaw`, optional trailing `u8 groundGate` (absent = 0) | resend by pressing again |
| `Unlink` 11 | V → L | on key / quit | — | |
| `Goggles` 12 | V → L | 10 Hz while on | `u8 on` | expires after 2 s without a heartbeat |
| `Settings` 13 | V → L | on change + 0.5 Hz | `i32 n, n×(string key, string value)` (invariant culture) | last value stays |
| `Tile` 14 | V → L | as needed | `i32 tx, i32 tz, f32 size, i32 n, u8 exact, f32 water, n²×f32 height (Valheim y, row-major z then x)` | Liftoff keeps tiles until 3× the ground radius away |
| `Objects` 15 | V → L | 10 Hz | `u32 frame, i32 part, i32 parts, f64×3 centre, f32 radius, i32 n, n×entry` | objects inside a complete frame's sphere and not listed are removed; a **negative radius** means the frame lists every object the host has, so every unlisted object is removed wherever it is (Google tiles: big coarse tiles have pivots far from the drone) |
| `MeshBlob` 16 | V → L | on request | `u32 key, i32 total, i32 offset, bytes` | re-requested by `NeedMesh` |
| `Reset` 17 | V → L | on request | — | drone respawns on the pad and the Viewer starts its next Objects frame and Ground report there |
| `Ground` 18 | V → L | 5 Hz while the ground gate is on | `u8 state (0 missing, 1 ready)` | 2 s or older counts as missing |

Two on-demand `Settings` keys carry pipe-delimited commands with a changing integer sequence and finite, culture-invariant numbers. Liftoff consumes each command and ignores repeats of the last payload for that key on the current link.

- `SetPad` takes `<seq>|<x>|<y>|<z>|<yaw>`. Liftoff immediately respawns on the new Viewer-space pad with the supplied yaw in degrees, keeps the streamed colliders, and uses that pad for future `Reset` messages.
- `PortalTeleport` takes `<seq>|<x>|<y>|<z>|<dqx>|<dqy>|<dqz>|<dqw>`. Its sequence increases per link. Liftoff ignores duplicates and older sequences. While linked, spawned and unpaused, Liftoff moves the drone to the Viewer-space exit on the next physics step and applies the normalized delta quaternion to its orientation, linear velocity and angular velocity. A zero or tiny delta acts as identity. The launch pad stays in place.

The Viewer streams colliders around the requested exit and withholds `FloorY` until a spawned Pose returns. Liftoff discards the entrance floor and ignores floor samples while the move is pending and for 0.4 s afterward. After applying the move, Liftoff toggles `PortalPhase` once and sends the new value in each Pose. The Viewer clears interpolation history on a phase change at any distance. It waits up to 0.30 s for confirmation before resuming ordinary Pose reception. A timeout alone earns no gate credit.

The Liftoff plugin still accepts `SetPad`. When `LinkRequested` is true, the Viewer's `SetPadAndReset` relinks via `Wire.Link` so older plugins work and the ground gate can wait for terrain at the new pad.

Object entry: `i32 id, u8 shape (1 box 2 sphere 3 capsule 4 mesh), u8 category, u8 flags (1 dynamic, 2 convex),
f64×3 pos, quat rot, v3 scale, v3 center, v3 size|radius,height,dir, u32 meshKey`.
Categories: 0 other, 1 tree, 2 rock, 3 wood, 4 stone, 5 metal, 6 creature, 7 vehicle.

Pose flags use bits `1` for linked, `2` for goggles, `4` for spawned, `8` for camera mode available, `16` for an external camera and `32` for `PortalPhase`. Bit `16` applies when bit `8` is set. Older peers ignore the extra bits. A current Viewer receiving a Pose without bit `8` infers an external camera when the relative offset exceeds 0.35 m. The byte layout stays at version 2.

## 4. Semantics that are easy to get wrong

| Value | Meaning | Source |
| --- | --- | --- |
| Pose pos/rot | The drone root in Viewer space. FPV samples the rigidbody after physics. External views sample the rendered root with the live camera. | `WaitForFixedUpdate` for FPV, `LateUpdate` for external views |
| camPos/camRot | The camera position and rotation relative to the drone root. FPV uses a rigid mount. A nearby unparented camera sampled while moving supplies its rotation and a provisional position capped at 0.20 m until a parented or nearby still sample calibrates the mount. External views use the live relative pose. | active camera |
| vFov | Unity **vertical** FOV of that camera (Liftoff's fisheye post effect is not reproduced) | live camera |
| Tile height | Valheim `Heightmap.GetHeight` (includes terraforming); `WorldGenerator` base height where the zone isn't loaded (`exact = 0`) | Valheim |
| Water | with `WaterIsSolid` the tile height is raised to the water level, so the sea is a crash surface | config |
| Collision material | each object gets a `DroneObjectCollider` with a Liftoff `DroneCollisionMaterial` chosen by category; tiles copy the level terrain's `DroneTerrainCollider` | Liftoff assets |
| FPV-hidden parts | The Viewer hides camera optics only when their bounds contain the FPV eye or intersect the first 0.06 m of its view ray. External views keep the full exported aircraft visible, subject to its active part and propeller states. The wire still carries `camMask` for older peers. | exported optics and sampled camera pose |
| Props | `PropellerPart` nodes (every build); rpm from the `Propeller` module on the same object (flight only). The host spins the prop node about its local Y at min(rpm, `PropRpmCap`) and fades the transparent `PropellerBlur` child with rpm. The blur exports with a base alpha of 1 so an idle sample can still animate. | Liftoff classes + inferred look |
| Part colours | `Amplify/DroneRecolorable*` tints `_MainTex` through `_ColorMask` R/G/B with `_CustomColor1..3`, baked into the exported PNG with an **inferred** formula. `Amplify/DroneRecolorableNew` exports a neutral tint to preserve the baked colours. The Viewer uses texture alpha for textured cutouts whose source tint alpha would clip the whole part. | material properties |

The Viewer uses one interpolated sample to position both the drone proxy and its camera. FPV transforms the sampled rigid mount by that drone pose. External samples are reconstructed in Viewer space before interpolation. During Pause and until a fresh goggles acknowledgment on resume, the Viewer keeps the last rendered positions and FPV culling.

The model folder hash covers the bytes of `model.bin` (including geometry and material properties) and the named PNG files. The model file layout is unchanged. Liftoff bakes skinned renderers, exports the highest-detail LOD with an active renderer in each enabled group, and reads GPU mesh buffers when CPU geometry is unavailable.

## 5. Lifecycle

1. Liftoff runs **offline** in a free flight with the Skyeliner drone. The bridge refuses to link in multiplayer.
2. Valheim: link key → pad at the ground in front of the player; Liftoff exports the drone model, hides its level,
   moves its spawn points to the pad and respawns the drone once the pad's tiles have arrived.
3. Goggles key → FPV. Liftoff now reads input in the background (Rewired flag + `Application.isFocused` checks in
   Liftoff's input layer patched to read true while the heartbeat is fresh).
4. Goggles key again → player back at the pilot spot. Unlink key or quitting either game restores Liftoff's level.

### Ground gate (hosts whose world streams in slowly)

A host that sets `groundGate` in `Link` promises to send `Ground` messages. Liftoff then:

- does not respawn the drone on the pad until a `Ground` ready arrives (no 10 s timeout, unlike the default);
- starts the drone 1.5 m above the pad and holds it before takeoff while launch hold is active or the latest `Ground`
  report is missing, unready, or at least 2 s old.
- releases launch hold when the pilot raises the throttle (mean propeller rpm passes 3000) or the Settings key `ForceLaunch`
  changes. Once either starts the flight, missing or stale ground reports no longer freeze the drone. A reset
  (`Reset`, or PageUp in the Viewer) re-arms launch hold.

A host that sends no trailing byte (Valheim) keeps the original behaviour: spawn once the pad's height tile has arrived or after 10 s.
Used by the Google Earth viewer (docs/plans/2026-10-19-1519-feat-liftoff-google-earth-passthrough-plan.md): photogrammetry tiles
arrive over the network, so "ground exists under the drone" is a fact only the host knows.
