#!/bin/sh
# Build the Liftoff BepInEx plugin and stable macOS viewer app. Installation is opt-in.
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd -P)
unity=${UNITY:-/Applications/Unity/Unity.app/Contents/MacOS/Unity}
game_root=${GAME_ROOT:-"$HOME/Library/Application Support/Steam/steamapps/common/Liftoff"}
install=0
clean_viewer=0
viewer_only=0
case $(uname -m 2>/dev/null || echo x86_64) in
    arm64) viewer_arch=arm64 ;;
    *) viewer_arch=x86_64 ;;
esac
rollback_backup=""
rollback_target=""
build_lock=""
build_lock_owner=0
build_lock_token=""

restore_plugin_on_failure() {
    status=$?
    trap - EXIT
    if [ "$status" -ne 0 ] && [ -n "$rollback_backup" ] && { [ -e "$rollback_backup" ] || [ -L "$rollback_backup" ]; }; then
        if [ -e "$rollback_target" ] || [ -L "$rollback_target" ]; then rm -f "$rollback_target"; fi
        if ! mv "$rollback_backup" "$rollback_target"; then echo "Plugin rollback failed; previous DLL remains at: $rollback_backup" >&2; fi
    fi
    if [ "$build_lock_owner" -eq 1 ] && [ "$(cat "$build_lock/owner" 2>/dev/null || true)" = "wrapper:pid=$$ token=$build_lock_token" ]; then rm -rf "$build_lock"; fi
    exit "$status"
}
trap restore_plugin_on_failure EXIT

usage() {
    cat <<'EOF'
Usage: ./build.sh [--unity PATH] [--game-root PATH] [--viewer-arch arm64|x86_64] [--install] [--clean-viewer] [--viewer-only] [--help]

Builds both the net472 Liftoff plugin (DeployLiftoff=false) and the macOS
viewer app at Build/Liftoff Earth.app. No installation occurs
unless --install is supplied. Build logs are written under Build/logs/.
Viewer builds reuse the isolated Unity project and Library cache under Build/;
--clean-viewer removes that cache before rebuilding while preserving the app.
The Viewer defaults to native arm64 on Apple Silicon and x86_64 on Intel.
Use --viewer-arch arm64|x86_64 to override the default.
Use --viewer-only to build only the Viewer without requiring Liftoff or dotnet.

Overrides: UNITY=/path/to/Unity GAME_ROOT=/path/to/Liftoff ./build.sh
Install requires Liftoff to be closed and an existing BepInEx loader.
EOF
}

while [ "$#" -gt 0 ]; do
    case $1 in
        --unity) [ "$#" -ge 2 ] || { echo "--unity needs a path" >&2; exit 2; }; unity=$2; shift 2 ;;
        --game-root) [ "$#" -ge 2 ] || { echo "--game-root needs a path" >&2; exit 2; }; game_root=$2; shift 2 ;;
        --install) install=1; shift ;;
        --viewer-only) viewer_only=1; shift ;;
        --clean-viewer) clean_viewer=1; shift ;;
        --viewer-arch) [ "$#" -ge 2 ] || { echo "--viewer-arch needs arm64 or x86_64" >&2; exit 2; }; viewer_arch=$2; shift 2 ;;
        -h|--help) usage; exit 0 ;;
        *) echo "Unknown option: $1" >&2; usage >&2; exit 2 ;;
    esac
done

case $viewer_arch in arm64|x86_64) ;; *) echo "Unsupported viewer architecture: $viewer_arch (expected arm64 or x86_64)" >&2; exit 2 ;; esac
[ "$viewer_only" -eq 0 ] || [ "$install" -eq 0 ] || { echo "--viewer-only cannot be combined with --install" >&2; exit 2; }

build_lock="$repo/Build/.liftoff-viewer-build.lock"
mkdir -p "$repo/Build"
[ ! -L "$build_lock" ] || { echo "Refusing symlink build lock: $build_lock" >&2; exit 2; }
if ! mkdir "$build_lock" 2>/dev/null; then
    owner_pid=$(sed -n 's/^.*pid=\([0-9][0-9]*\).*$/\1/p' "$build_lock/owner" 2>/dev/null || true)
    echo "Another viewer build is active (lock: $build_lock, owner PID: ${owner_pid:-unknown}). If no build is running, inspect the owner file and manually move/remove this lock directory only after confirming the PID is gone." >&2
    exit 2
fi
build_lock_owner=1
build_lock_token="$$-$(date +%s)"
printf 'wrapper:pid=%s token=%s\n' "$$" "$build_lock_token" > "$build_lock/owner"

logs="$repo/Build/logs"
mkdir -p "$logs"
viewer_log="$logs/viewer-build.log"
unity_log="$logs/unity-player-build.log"
project="$repo/src/LiftoffPassthru/LiftoffSide/LiftoffSide.csproj"
managed="$game_root/Liftoff.app/Contents/Resources/Data/Managed"
bepinex="$game_root/BepInEx"

if [ "$viewer_only" -eq 0 ]; then
    plugin_log="$logs/liftoff-plugin-build.log"
    command -v dotnet >/dev/null 2>&1 || { echo "Missing prerequisite: dotnet SDK (net472 reference assemblies required). See $plugin_log" >&2; exit 2; }
    command -v sh >/dev/null 2>&1 || { echo "Missing prerequisite: sh" >&2; exit 2; }
    for tool in rsync ditto lipo; do command -v "$tool" >/dev/null 2>&1 || { echo "Missing macOS build prerequisite: $tool (install Xcode command line tools where applicable)" >&2; exit 2; }; done
    [ "$install" -eq 0 ] || command -v pgrep >/dev/null 2>&1 || { echo "Missing prerequisite for --install: pgrep" >&2; exit 2; }
    [ -f "$project" ] || { echo "Missing Liftoff plugin project: $project" >&2; exit 2; }
    [ -d "$managed" ] || { echo "Missing game Managed assemblies: $managed (check GAME_ROOT and Liftoff.app layout)" >&2; exit 2; }
    [ -f "$bepinex/core/BepInEx.dll" ] || { echo "Missing BepInEx/core/BepInEx.dll: install compatible BepInEx 5 first" >&2; exit 2; }
    [ -x "$unity" ] || { echo "Unity Editor not executable: $unity (install Unity 2022.3.62f3 or set UNITY)" >&2; exit 2; }

    echo "Building Liftoff plugin; log: $plugin_log"
    if ! dotnet build -c Release "$project" -p:LiftoffDir="$game_root" -p:LiftoffManagedDir="$managed" \
        -p:LiftoffBepInExDir="$bepinex" -p:DeployLiftoff=false >"$plugin_log" 2>&1; then
        echo "Plugin build failed; inspect: $plugin_log" >&2
        tail -n 40 "$plugin_log" >&2 || true
        exit 1
    fi
    echo "Plugin build complete: $repo/src/LiftoffPassthru/LiftoffSide/bin/Release/net472/LiftoffPassthru.Liftoff.dll"
fi

echo "Building viewer; log: $viewer_log"
clean_arg=
[ "$clean_viewer" -eq 0 ] || clean_arg=--clean-viewer
if ! LIFTOFF_VIEWER_ARCH="$viewer_arch" LIFTOFF_BUILD_LOCK_TOKEN="$build_lock_token" UNITY_LOG="$unity_log" sh "$repo/tools/build_viewer_macos.sh" $clean_arg "$unity" "$repo/Build/Liftoff Earth.app" >"$viewer_log" 2>&1; then
    echo "Viewer build failed; inspect: $viewer_log" >&2
    tail -n 40 "$viewer_log" >&2 || true
    exit 1
fi
cat "$viewer_log"
echo "Unity player log: $unity_log"
if [ "$viewer_only" -eq 1 ]; then echo "Viewer build succeeded."; fi

if [ "$install" -eq 1 ]; then
    if pgrep -x Liftoff >/dev/null 2>&1; then
        echo "Close Liftoff before installing the plugin; build outputs are ready" >&2
        exit 2
    fi
    dll="$repo/src/LiftoffPassthru/LiftoffSide/bin/Release/net472/LiftoffPassthru.Liftoff.dll"
    installed="$bepinex/plugins/LiftoffPassthru/LiftoffPassthru.Liftoff.dll"
    if [ -e "$installed" ] || [ -L "$installed" ]; then
        backups="$game_root/plugin-backups"
        [ ! -L "$bepinex/plugins" ] && [ ! -L "$bepinex/plugins/LiftoffPassthru" ] || { echo "Refusing symlinked BepInEx plugin path" >&2; exit 2; }
        [ ! -L "$backups" ] || { echo "Refusing symlinked plugin backup directory: $backups" >&2; exit 2; }
        mkdir -p "$backups"
        backup="$backups/LiftoffPassthru.Liftoff.$(date +%Y%m%d-%H%M%S)-$$.dll"
        rollback_backup=$backup
        rollback_target=$installed
        mv "$installed" "$backup"
        if ! sh "$repo/tools/install_plugin_macos.sh" "$dll" "$game_root"; then
            echo "Install failed; previous plugin restored. See $plugin_log" >&2
            exit 1
        fi
        echo "Previous plugin backed up outside BepInEx/plugins: $backup"
        rollback_backup=""
        rollback_target=""
    else
        sh "$repo/tools/install_plugin_macos.sh" "$dll" "$game_root"
    fi
fi
if [ "$viewer_only" -eq 0 ]; then echo "Both builds succeeded. Installation: $([ "$install" -eq 1 ] && echo requested || echo skipped)"; fi
