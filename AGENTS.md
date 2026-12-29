# AGENTS.md

Instructions for anyone (human or agent) working in this repo. Read `docs/GLOSSARY.md` first and use its terms in code comments, commits, issues and chat.

## What this is

**Liftoff Earth**: fly your Liftoff drone over Google's photorealistic 3D map. Liftoff keeps simulating the drone; a separate Unity **Viewer** draws the world, shows Liftoff's camera as the goggles, and streams collision meshes back to Liftoff over UDP. See `docs/GLOSSARY.md` sections 1-3.

## Repo map

| Path | What |
|---|---|
| `src/GoogleEarthViewer/` | The Viewer (Unity 2022.3.62f3, Cesium for Unity 1.26.0). Scripts in `Assets/Scripts` |
| `src/LiftoffPassthru/LiftoffSide/` | The Liftoff plugin (BepInEx 5, net472) |
| `src/LiftoffPassthru/Shared/` | Wire protocol and model-file code, compiled into the plugin **and** linked into the Viewer (`Assets/Shared`). Edit here only |
| `build.sh`, `tools/` | macOS build/install wrapper, Windows build/package scripts, local release script (`publish_release.sh`), tests, probes |
| `docs/` | Documentation; start at `docs/README.md` |

## Ground rules

- **Liftoff owns the drone; the Viewer owns the world.** The Viewer never moves the drone. Do not add code that breaks that split.
- **Protocol changes touch both ends.** Any change to `Shared/Wire.cs` layouts bumps `Wire.Version` and updates `docs/DRONE_CONTRACT.md` and the glossary's protocol tier in the same change.
- **Preserve Windows.** Windows build and package paths (`tools/*.ps1`, `Assets/Editor/BuildViewer.cs`) must keep working when changing macOS code. Per-user paths go through `PlatformPaths`.
- **Secrets.** The Google Maps API key never goes in the repo, a scene, project settings, an app bundle, a log, or a screenshot. Use the existing masking (`ViewerKey.Mask`). Do not paste keys into docs or chat.
- **Google terms.** Personal use only. Tiles are not cached to disk except by the opt-in research cache, which must stay off by default. Google's logo and attributions stay visible (except in research-cache mode).
- **Liftoff stays offline.** Never weaken the plugin's refusal to link in multiplayer.
- **Before/after visual comparisons.** For environment, visual quality, shader, post-processing, or graphics screenshots, always wait for the map and 3D tiles to fully load and settle at the same target level of detail in both captures.
- **Implementation delegation.** Use the local Codex CLI with `gpt-6.3-astra` for all implementation work. If already running under `codex exec -m gpt-6.3-astra`, edit directly without a nested call.
- **Do not commit** anything under `Build/`, `Player*.log`, `viewer.json`, key files, `Library/`, or generated Unity output. `.gitignore` covers them; check `git status` before committing.

## Building and testing

- macOS: `./build.sh` (plugin + Viewer). `--install` is opt-in and needs Liftoff closed. See `docs/MACOS_PORT.md` and glossary section 24.
- Windows: `tools/build_viewer.ps1`, `tools/package_liftoff_earth.ps1`. See `README.md` and `SOURCE_BUILD.md`.
- Local GitHub Release: `./tools/publish_release.sh <tag>` (supports `--dry-run`; never bundles BepInEx).
- Fixture tests (no Unity needed): `python3 -B -m unittest tools/test_macos_port.py tools/test_research_tile_cache.py tools/test_publish_release.py`
- Script syntax: `sh -n` / `bash -n` / `zsh -n` on `tools/*.sh` and `build.sh`.
- Whitespace: `git diff --check` and `git diff --check origin/main...HEAD`.
- Liftoff-side protocol tests: `python -I tools/wire_tests.py` (needs a real Liftoff free flight, Viewer closed).
- Viewer end-to-end: **F10** self-test in the Viewer with Liftoff in a free flight.
- Viewer UI tour: run `tools/host_harness.sh` on the physical Mac. Submit `tour`, `viewer+tour`, or `build+tour` on line one and an optional window size on line two. The watcher stages an existing Viewer in a private host cache and replaces that copy after successful build requests. Results go under `Build/.harness/`.

### What you can and cannot claim

The coding VM has **no GPU, no Unity Editor, no Liftoff and no BepInEx runtime**. There, you can read code, run fixture and syntax checks, and run Python tools. You cannot compile the C#, run Unity, or fly.

Use the evidence ladder in glossary section 26 and say which level produced a claim. Write "fixture-tested" or "not compiled here", not "fixed", for anything the VM cannot run. **Verified** means a wire test, self-test or flight on the physical Mac. Do not invent performance numbers or conclude a rendering cause without a controlled A/B.

## Git

- Work on a plain branch for small changes, or a fresh clone for large ones. **Do not use `git worktree`.**
- Do not rewrite or force-push `main`. Do not commit unrelated working-tree changes; stage files by name.
- The shared-folder checkout (`/Volumes/My Shared Files/...` on the VM) can serve stale files for rebuilt apps. Copy a build to local disk before launching it.

## Docs

- User guide: `docs/GOOGLE_EARTH_README.md`. Developer notes: `README.md`, `SOURCE_BUILD.md`, `docs/MACOS_PORT.md`.
- When behaviour or naming changes, update the matching doc and the glossary in the same change. If the glossary and the code disagree, the code wins; fix the glossary.
- New durable documents go in `docs/`; add them to `docs/README.md`. Dated plans go in `docs/plans/`.
