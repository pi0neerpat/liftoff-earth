# Google Earth viewer: startup geometry flicker

## Current observations

Darby verified the following on the VM:

- Current stable build: the HUD stayed stable at 6 px / 40 loads in London. The normal render still showed large faces after the view reached 100% loaded at 99.8 seconds, at 7 FPS.
- With `-force-gfx-direct`: the same face artifacts remained at 100% loaded after 126.8 seconds, at 6 FPS.
- Current stable build: at 16 px / 4 loads in London, large faces and changing speckled patches remained at 100% loaded. The first full view took 73.2 seconds, at 4 FPS, with a worst frame of 568 ms.

These were different cached sessions under VM constraints, so their load times and frame rates are not a throughput comparison. The render-thread flag is not a fix. The observations do not establish a cause or show that the issue is resolved.

## Controlled architecture A/B

The rebuilt telemetry was checked against runtime GUID `8a8663c3f23b48568b507c5bb04b4c2f`. In that run, the camera's `newGroundY` stayed at `69.346` from 27.3 seconds through beyond 106 seconds while the view reported 100% loaded, yet screenshots continued to flicker. Normal and `-force-gfx-direct` runs flickered; `-force-glcore` failed explicitly because the player shaders were built for Metal only. These observations do not implicate or clear the GPU path.

To compare player architectures, use the same scene, settings, and VM. Build the x86_64/Metal app with `./build.sh --viewer-arch x86_64` and run it through Rosetta. Build the native ARM64/Metal app with `./build.sh --viewer-arch arm64`. A plain `./build.sh` also selects ARM64 when `uname -m` reports `arm64`. ARM64 builds require a Unity Editor with macOS ARM64 build support. See the native ARM64 test result below.

One shared-folder lookup observation also affects how to stage the next VM run. The stable app path resolved through AppleVirtIOFS to the old inode `952638`, matching the latest rollback app. A lowercase app-path alias resolved to fresh inode `1205750`, whose DLL hash was `1c046525…`; the normal-case path had the old DLL hash `bca7…`. The cached player already had the fresh DLL and runtime GUID above. This points to a guest shared-folder lookup cache, not a demonstrated compilation failure. For the next VM run, copy the verified new app to a unique path on the VM's private local disk and launch that copy, avoiding reuse of the shared stable path.

## Source finding and limits

Before Liftoff is linked, `FlightCamera.LateUpdate` places the overview camera from `WorldTiles.GroundAt(0, 0)`. That query returns the highest rendered tile surface beneath the origin, including roofs. The camera is also the view Cesium uses to choose tile detail. On each load the overview takes its initial pose from the first successful ground sample (using its existing fallback height until then), then holds that pose while tiles refine. At 100% view load it samples again and settles once to `ground + 40 m`; a documented 180-second timeout provides a fallback. After settling, it samples at 1 Hz and ignores height changes smaller than 2 m. Resetting this state per load avoids carrying a completed state across a place or preset change. This behavior addresses the observed camera movement during refinement; it does not establish the cause of the geometry artifacts.

The camera does not permanently lock to the first sample: the final resample occurs after full view load (or timeout), reducing the risk of remaining below finer geometry. Stale tile colliders can still affect any ground query during a place transition; the per-load reset guarantees a new final sample after the new load completes rather than reusing the previous load's settled state.

The unlinked overview is the only camera path that samples ground this way. Goggles use Liftoff's reported pose, and the pilot spot uses the launch pad. `GroundAt` filters to active rendered Cesium tile colliders and chooses the highest surface. A surface height at the eye's XZ can help identify low placement, but it is not proof that the camera is geometrically inside a mesh.

Apple Paravirtual Metal/Rosetta remains possible, with no proof. Current observations do not identify the cause. No Unity Editor is available on the VM, so compiling or runtime-verifying these diagnostics there is explicitly blocked.

## Diagnostics enabled by default

Diagnostics are enabled on normal launch. Pass `--no-viewer-diagnostics` to disable them for an A/B timing run. `--viewer-diagnostics` remains accepted for compatibility. For example:

```sh
"Build/Liftoff Google Earth Viewer.app/Contents/MacOS/Liftoff Google Earth Viewer" --no-viewer-diagnostics
```

A host Unity rebuild is required to compile the instrumentation into the app. Each load logs one `ViewerDiagnostics load_start` line with place coordinates and active tile settings, then at most one each of `first_tile`, `first_origin_ground`, and `first_full_view` milestone lines. The full-view line includes recent FPS and worst-frame timing. Overview camera moves retain the compact `ViewerDiagnostics overview_camera_move` diagnostic and now include `reason=initial|settle|resample|timeout`, for example `ViewerDiagnostics overview_camera_move reason=settle elapsed=<s>s ground_from=<m>m ground_to=<m>m view_load=<pct>%`. The values use invariant formatting. No extra ground query is made at the camera eye. Logs do not include keys, session tokens, tile URLs, or collider names. This change affects only the unlinked overview camera; goggles/pilot-spot behavior, tile loading, culling, collision, and presets are unchanged.

Use the move records to check whether changes in sampled height coincide with view-load changes and the visible artifact. Those observations can guide the next controlled investigation; they do not by themselves prove geometric intersection or root cause. Steady-state resamples produce no overview diagnostic line.

## Native ARM64 test result (2026-10-27)

Verified native ARM64 executable and UnityPlayer, runtime GUID `b733d1a60f3e427bba2348d1d6e60998`, running a private VM-local app copy. Persistent changing geometry artifacts remain at 100% view with constant camera height; native ARM64 therefore did not resolve the VM corruption. Temporary Metal API/GPU validation produced no reported assertions but showed a black 3D view, not a usable fix. Physical-Mac control of the same build is requested and pending. No further rebuild is needed for that control. Detailed evidence: local ignored artifact `Build/logs/vm-arm64-findings-20261027.md`.
