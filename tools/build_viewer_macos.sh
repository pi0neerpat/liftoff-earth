#!/bin/sh
# Build the Metal viewer in a persistent isolated Unity project (x86_64 by default; optional arm64).
set -eu
repo=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd -P)
clean=0
if [ "${1:-}" = --clean-viewer ]; then clean=1; shift; fi
unity=${1:-"/Applications/Unity/Hub/Editor/2022.3.62f3/Unity.app/Contents/MacOS/Unity"}
output=${2:-"$repo/Build/Liftoff Earth.app"}
project_src="$repo/src/GoogleEarthViewer"
shared_src="$repo/src/LiftoffPassthru/Shared"
cache_root="$repo/Build/liftoff-viewer-cache"
project="$cache_root/project"
viewer_arch=${LIFTOFF_VIEWER_ARCH:-x86_64}
case $viewer_arch in
    arm64) expected_arch=arm64 ;;
    x86_64) expected_arch=x86_64 ;;
    *) echo "Unsupported LIFTOFF_VIEWER_ARCH: $viewer_arch (expected arm64 or x86_64)" >&2; exit 2 ;;
esac
key_pattern='AIza[0-9A-Za-z_-]{30,}'
started=$(date +%s)
phase_started=$started
phase() { now=$(date +%s); echo "Timing: $1 $((now - phase_started))s (total $((now - started))s)"; phase_started=$now; }

# Physical path of a path which may not exist yet.
physical_path() {
    d=$1 rest=
    while [ ! -d "$d" ]; do
        [ ! -L "$d" ] || { echo "Refusing symlink path component: $d" >&2; exit 2; }
        b=$(basename -- "$d")
        case $b in .|..) echo "Refusing path with . or .. after a missing directory: $1" >&2; exit 2 ;; esac
        rest="/$b$rest"
        d=$(dirname -- "$d")
    done
    printf '%s%s\n' "$(CDPATH= cd -- "$d" && pwd -P)" "$rest"
}

refuse_if_key_in() {
    status=0
    # Generated Unity caches may be very large and contain package copies. Only authored files are scanned.
    if [ "$2" = "the built app" ]; then
        grep -rlE "$key_pattern" "$1" >/dev/null 2>&1 || status=$?
    else
        grep -rlE --exclude-dir=Library --exclude-dir=Build --exclude-dir=Temp --exclude-dir=Logs --exclude-dir=UserSettings --exclude-dir=obj --exclude-dir=.git "$key_pattern" "$1" >/dev/null 2>&1 || status=$?
    fi
    [ "$status" -eq 1 ] && return 0
    if [ "$status" -eq 0 ]; then
        [ "$2" != "the Unity build log" ] || rm -f "$1"
        echo "Refusing to build: possible Google API key found in $2" >&2
    else echo "Refusing to build: could not scan $2 for API keys" >&2; fi
    exit 2
}

[ -x "$unity" ] || { echo "Unity executable not found or not executable: $unity" >&2; exit 2; }
case $output in *.app) ;; *) echo "Output must be a .app path: $output" >&2; exit 2 ;; esac
[ ! -L "$output" ] || { echo "Refusing symlink output: $output" >&2; exit 2; }
[ ! -L "$repo/Build" ] || { echo "Refusing symlink Build directory: $repo/Build" >&2; exit 2; }
[ ! -L "$cache_root" ] || { echo "Refusing symlink cache: $cache_root" >&2; exit 2; }
out_parent=$(physical_path "$(dirname -- "$output")")
output_physical=$(physical_path "$output")
cache_physical=$(physical_path "$cache_root")
for src in "$project_src" "$shared_src"; do
    src_physical=$(CDPATH= cd -- "$src" && pwd -P)
    case "$out_parent/" in "$src_physical/"*) echo "Refusing output inside source tree: $output" >&2; exit 2 ;; esac
    case "$cache_physical/" in "$src_physical/"*) echo "Refusing cache inside source tree: $cache_root" >&2; exit 2 ;; esac
done
case "$output_physical/" in "$cache_physical/"*) echo "Refusing output inside viewer cache: $output" >&2; exit 2 ;; esac
case "$cache_physical/" in "$output_physical/"*) echo "Refusing viewer cache inside output path: $cache_root" >&2; exit 2 ;; esac
command -v rsync >/dev/null 2>&1 || { echo "rsync is required" >&2; exit 2; }
command -v ditto >/dev/null 2>&1 || { echo "ditto is required on macOS" >&2; exit 2; }
command -v lipo >/dev/null 2>&1 || { echo "lipo is required on macOS (Xcode command line tools)" >&2; exit 2; }

mkdir -p "$out_parent" "$(dirname -- "$cache_root")"
lock="$repo/Build/.liftoff-viewer-build.lock"
owns_lock=0
lock_token=${LIFTOFF_BUILD_LOCK_TOKEN:-}
[ ! -L "$lock" ] || { echo "Refusing symlink build lock: $lock" >&2; exit 2; }
if [ -n "$lock_token" ]; then
    inherited_token=$(sed -n 's/^wrapper:pid=[0-9][0-9]* token=//p' "$lock/owner" 2>/dev/null || true)
    [ -d "$lock" ] && [ ! -L "$lock" ] && [ -f "$lock/owner" ] && [ "$inherited_token" = "$lock_token" ] || { echo "Invalid inherited build lock ownership token; refusing to use lock: $lock" >&2; exit 2; }
else
    if ! mkdir "$lock" 2>/dev/null; then owner_pid=$(sed -n 's/^.*pid=\([0-9][0-9]*\).*$/\1/p' "$lock/owner" 2>/dev/null || true); echo "Another viewer build is active (lock: $lock, owner PID: ${owner_pid:-unknown}). If no build is running, inspect the owner file and manually move/remove this lock directory only after confirming the PID is gone." >&2; exit 2; fi
    owns_lock=1
    printf 'viewer:pid=%s\n' "$$" > "$lock/owner"
fi
stage="$out_parent/.liftoff-viewer-stage-$$.app"
backup=""
[ ! -e "$stage" ] && [ ! -L "$stage" ] || { echo "Refusing existing stage path: $stage" >&2; [ "$owns_lock" -eq 0 ] || rm -rf "$lock"; exit 2; }
cleanup() {
    code=$?
    trap - EXIT
    if [ "$code" -ne 0 ] && [ -n "$backup" ] && [ -d "$backup" ]; then
        if [ -e "$output" ]; then rm -rf "$output"; fi
        if [ ! -e "$output" ]; then mv "$backup" "$output" || echo "Rollback failed; prior app remains at: $backup" >&2; fi
    fi
    rm -rf "$stage"
    if [ "$owns_lock" -eq 1 ] && [ "$(cat "$lock/owner" 2>/dev/null || true)" = "viewer:pid=$$" ]; then rm -rf "$lock"; fi
    exit "$code"
}
trap cleanup EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM

if [ -e "$cache_root" ] && [ ! -d "$cache_root" ]; then echo "Refusing non-directory viewer cache: $cache_root" >&2; exit 2; fi
if [ -e "$project" ] && [ ! -d "$project" ]; then echo "Refusing non-directory cached project: $project" >&2; exit 2; fi
if [ -L "$project" ]; then echo "Refusing symlink cached project: $project" >&2; exit 2; fi
owner="$cache_root/.liftoff-viewer-cache-owner"
if [ -e "$cache_root" ] && [ ! -f "$owner" ]; then echo "Refusing unowned viewer cache: $cache_root. After confirming it contains no valuable Unity state, move it aside manually and rerun the build." >&2; exit 2; fi
if [ -e "$owner" ] && { [ -L "$owner" ] || [ "$(cat "$owner")" != "liftoff-viewer-cache-v1" ]; }; then
    echo "Refusing unrecognized viewer cache marker: $owner" >&2; exit 2
fi
if [ "$clean" -eq 1 ] && [ -e "$cache_root" ]; then rm -rf "$cache_root"; fi
if [ ! -e "$cache_root" ]; then mkdir "$cache_root"; printf '%s\n' liftoff-viewer-cache-v1 > "$owner"; fi
mkdir -p "$project"

# Keep generated directories in place. --delete removes stale authored files while excludes protect Unity state.
rsync -a --checksum --delete \
    --exclude Library --exclude Build --exclude Logs --exclude Temp --exclude UserSettings \
    --exclude obj --exclude autotest --exclude .vs --exclude '*.log' \
    --exclude google_maps_key.txt --exclude viewer.json --exclude '*.key' --exclude '*.pem' \
    --exclude '*.p12' --exclude '*.mobileprovision' --exclude '.env*' \
    --exclude '/Assets/Shared' \
    "$project_src/" "$project/"
shared="$project/Assets/Shared"
if [ -e "$shared" ] || [ -L "$shared" ]; then
    if [ -L "$shared" ]; then rm "$shared"
    elif [ -d "$shared" ]; then :
    else echo "Refusing unexpected Assets/Shared in cached project" >&2; exit 2
    fi
fi
mkdir -p "$shared"
rsync -a --checksum --delete --delete-excluded --include='*.cs' --include='*.cs.meta' --exclude='*' "$shared_src/" "$shared/"
refuse_if_key_in "$project" "the synchronized viewer project"
phase "sync and key scan"

app="$project/Build/LiftoffViewer-macOS/Liftoff Earth.app"
if [ -e "$app" ] || [ -L "$app" ]; then
    [ ! -L "$app" ] && [ -d "$app" ] || { echo "Refusing unexpected Unity output path: $app" >&2; exit 2; }
    rm -rf "$app"
fi
log=${UNITY_LOG:-"$repo/Build/logs/viewer-unity.log"}
mkdir -p "$(dirname -- "$log")"
if [ -e "$log" ] || [ -L "$log" ]; then
    [ ! -L "$log" ] && [ -f "$log" ] || { echo "Refusing unexpected Unity log path: $log" >&2; exit 2; }
    rm "$log"
fi
echo "Unity build log: $log"
echo "Follow build progress with: tail -f '$log'"
LIFTOFF_VIEWER_ARCH="$viewer_arch" "$unity" -batchmode -quit -buildTarget OSXUniversal -projectPath "$project" \
    -executeMethod LiftoffPassthru.BuildViewer.BuildMacFromCommandLine -logFile "$log"
refuse_if_key_in "$log" "the Unity build log"
grep -E 'macOS viewer build:|error CS|Build completed|Build failed' "$log" || true
[ -d "$app" ] || { echo "Unity did not produce expected app; full log: $log" >&2; exit 1; }
python3 "$repo/tools/set_macos_app_plist.py" "$app/Contents/Info.plist"
# A sealed bundle signature covers Info.plist: re-seal ad hoc so the edit does not invalidate it.
if [ -d "$app/Contents/_CodeSignature" ]; then codesign --force --sign - --preserve-metadata=entitlements,flags,runtime "$app"; fi
phase "Unity"

set -- "$app/Contents/MacOS"/*
[ "$#" -eq 1 ] && [ -f "$1" ] || { echo "Expected one executable in $app/Contents/MacOS" >&2; exit 1; }
archs=$(lipo -archs "$1") || { echo "Could not read the executable architecture: $1" >&2; exit 1; }
[ "$archs" = "$expected_arch" ] || { echo "Expected a $expected_arch-only app, got: $archs" >&2; exit 1; }
refuse_if_key_in "$app" "the built app"
ditto "$app" "$stage"
if [ -e "$output" ]; then
    [ -d "$output" ] && [ ! -L "$output" ] || { echo "Existing output is not a regular app directory: $output" >&2; exit 2; }
    backup="$out_parent/.liftoff-viewer-rollback-$(date +%Y%m%d-%H%M%S)-$$.app"
    mv "$output" "$backup"
fi
if ! mv "$stage" "$output"; then
    [ -z "$backup" ] || mv "$backup" "$output"
    backup=""
    echo "Could not install completed app; prior output restored" >&2
    exit 1
fi
backup=""
phase "validation and replacement"
echo "Built: $output"
