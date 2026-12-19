# Documentation index

Start with the **[glossary](GLOSSARY.md)**: it fixes the names used everywhere else.

## For pilots
- [GOOGLE_EARTH_README.md](GOOGLE_EARTH_README.md): install, API key, controls, troubleshooting.

## For developers
- [GLOSSARY.md](GLOSSARY.md): shared vocabulary in four tiers (concepts, bridge protocol, Viewer internals, build and test).
- [DRONE_CONTRACT.md](DRONE_CONTRACT.md): the bridge protocol (ownership, units, messages, ground gate). Partly stale; see glossary section 15.
- [MACOS_PORT.md](MACOS_PORT.md): macOS build, BepInEx loader, install, review history, open risks.
- [../SOURCE_BUILD.md](../SOURCE_BUILD.md): repo layout, versions, build commands, and release script.
- [../AGENTS.md](../AGENTS.md): rules for contributors and coding agents.
- [../LICENSE](../LICENSE): GNU General Public License v3.0.
- [../design-board/index.html](../design-board/index.html): interactive multi-agent UI Design Board (Claude, GPT-6.3-Astra, Gemini), base component library, onboarding walkthrough, and Liftoff Earth icon options.

## Investigations and notes
- [GOOGLE_EARTH_FLICKER_DIAGNOSIS.md](GOOGLE_EARTH_FLICKER_DIAGNOSIS.md): VM rendering-artifact investigation.
- [SNAPSHOT_HANDOFF.md](SNAPSHOT_HANDOFF.md): limits of the snapshot-to-main tileset handoff.
- [U4_SPIKE.md](U4_SPIKE.md): the Google tiles collider spike and its result.

## Plans
- [plans/](plans/): dated plans. The original is `2026-10-19-1519-feat-liftoff-google-earth-passthrough-plan.md` (units U1-U7, decisions KTD1-KTD7, requirements R1-R10).

## Conventions
- New durable documents go here and get a line in this index.
- Dated plans go in `plans/` named `YYYY-MM-DD-<topic>.md`.
- Update the glossary whenever a term is added, renamed or retired.
