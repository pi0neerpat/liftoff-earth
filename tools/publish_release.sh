#!/usr/bin/env bash
# Package and optionally publish Liftoff Earth release archives via GitHub CLI (`gh`).
# Never bundles BepInEx; runs a fail-closed secret scan before zipping or uploading.
set -euo pipefail

repo_root="$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd -P)"

usage() {
    cat <<'EOF'
Usage: ./tools/publish_release.sh <tag> [options]

Options:
  --repo owner/repo    Target GitHub repository (defaults to `gh repo view`)
  --app PATH           macOS Viewer .app bundle (default: Build/Liftoff Earth.app)
  --dll PATH           Liftoff plugin DLL (default: src/LiftoffPassthru/LiftoffSide/bin/Release/net472/LiftoffPassthru.Liftoff.dll)
  --win-viewer PATH    Windows Viewer directory or .zip (optional)
  --notes FILE         Release notes file passed to `gh release create --notes-file`
  --draft              Create release as a draft
  --dry-run            Stage archives, scan secrets, write SHA256SUMS.txt, and print gh command without uploading
  -h, --help           Show this help
EOF
}

if [ "$#" -lt 1 ]; then
    usage >&2
    exit 2
fi

tag=""
gh_repo=""
app_path="$repo_root/Build/Liftoff Earth.app"
app_explicit=0
dll_path="$repo_root/src/LiftoffPassthru/LiftoffSide/bin/Release/net472/LiftoffPassthru.Liftoff.dll"
win_viewer=""
notes_file=""
draft=0
dry_run=0

while [ "$#" -gt 0 ]; do
    case "$1" in
        -h|--help)
            usage
            exit 0
            ;;
        --repo)
            [ "$#" -ge 2 ] || { echo "Error: --repo requires owner/repo" >&2; exit 2; }
            gh_repo="$2"
            shift 2
            ;;
        --app)
            [ "$#" -ge 2 ] || { echo "Error: --app requires a path" >&2; exit 2; }
            app_path="$2"
            app_explicit=1
            shift 2
            ;;
        --dll)
            [ "$#" -ge 2 ] || { echo "Error: --dll requires a path" >&2; exit 2; }
            dll_path="$2"
            shift 2
            ;;
        --win-viewer)
            [ "$#" -ge 2 ] || { echo "Error: --win-viewer requires a path" >&2; exit 2; }
            win_viewer="$2"
            shift 2
            ;;
        --notes)
            [ "$#" -ge 2 ] || { echo "Error: --notes requires a file path" >&2; exit 2; }
            notes_file="$2"
            shift 2
            ;;
        --draft)
            draft=1
            shift
            ;;
        --dry-run)
            dry_run=1
            shift
            ;;
        --*)
            echo "Error: unknown option: $1" >&2
            usage >&2
            exit 2
            ;;
        *)
            if [ -n "$tag" ]; then
                echo "Error: unexpected extra argument: $1" >&2
                usage >&2
                exit 2
            fi
            tag="$1"
            shift
            ;;
    esac
done

[ -n "$tag" ] || { echo "Error: release <tag> is required" >&2; usage >&2; exit 2; }
case "$tag" in
    */*|*..*|*' '*)
        echo "Error: invalid tag name: $tag" >&2
        exit 2
        ;;
esac

if [ -n "$notes_file" ] && [ ! -f "$notes_file" ]; then
    echo "Error: --notes file not found: $notes_file" >&2
    exit 2
fi

license_file="$repo_root/LICENSE"
readme_file="$repo_root/README.md"
[ -f "$license_file" ] || { echo "Error: missing LICENSE at $license_file" >&2; exit 2; }
[ -f "$readme_file" ] || { echo "Error: missing README.md at $readme_file" >&2; exit 2; }

has_dll=0
[ -f "$dll_path" ] && has_dll=1

has_app=0
if [ -d "$app_path" ]; then
    has_app=1
elif [ "$app_explicit" -eq 1 ]; then
    echo "Error: macOS app bundle not found at: $app_path" >&2
    exit 2
fi

has_win=0
if [ -n "$win_viewer" ]; then
    if [ -d "$win_viewer" ] || [ -f "$win_viewer" ]; then
        has_win=1
    else
        echo "Error: Windows viewer path not found: $win_viewer" >&2
        exit 2
    fi
fi

if [ "$has_app" -eq 0 ] && [ "$has_win" -eq 0 ]; then
    echo "Note: macOS viewer bundle not found at '$app_path'. Run './build.sh' first or pass '--app PATH' / '--win-viewer PATH'." >&2
fi

if [ "$has_dll" -eq 0 ] && [ "$has_app" -eq 0 ] && [ "$has_win" -eq 0 ]; then
    echo "Error: nothing to release — neither plugin DLL ('$dll_path'), macOS app ('$app_path'), nor --win-viewer exists." >&2
    exit 1
fi

stage_root="$repo_root/dist/release-$tag"
work_dir="$stage_root/.staging"
rm -rf "$stage_root"
mkdir -p "$stage_root" "$work_dir"
trap 'rm -rf "$work_dir"' EXIT

# Fail-closed secret scanner across staged files (text, config, plists, and small files).
scan_secrets() {
    local target="$1"
    python3 - "$target" <<'PY'
import os
import re
import sys

root = sys.argv[1]
patterns = [
    ("Google API key", re.compile(rb"AIza[0-9A-Za-z_-]{20,}")),
    ("private key block", re.compile(rb"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----")),
]
text_exts = {
    ".txt", ".md", ".json", ".xml", ".plist", ".cfg", ".ini", ".conf",
    ".yaml", ".yml", ".sh", ".ps1", ".bat", ".cs", ".py", ".log", ".env",
}
hits = []
if os.path.isfile(root):
    paths = [root]
else:
    paths = []
    for dirpath, _, filenames in os.walk(root):
        for name in filenames:
            paths.append(os.path.join(dirpath, name))

for path in paths:
    if os.path.islink(path):
        continue
    try:
        size = os.path.getsize(path)
    except OSError as exc:
        print(f"Error: cannot stat staged file {path}: {exc}", file=sys.stderr)
        sys.exit(2)
    ext = os.path.splitext(path)[1].lower()
    if ext not in text_exts and size > 4 * 1024 * 1024:
        continue
    try:
        with open(path, "rb") as fh:
            data = fh.read()
    except OSError as exc:
        print(f"Error: cannot read staged file {path}: {exc}", file=sys.stderr)
        sys.exit(2)
    for label, rx in patterns:
        if rx.search(data):
            hits.append((label, path))

if hits:
    for label, path in hits:
        print(f"SECURITY SCAN FAILED: possible {label} found in {path}", file=sys.stderr)
    sys.exit(2)
PY
}

detect_macos_arch() {
    local bundle="$1"
    local macos_dir="$bundle/Contents/MacOS"
    local detected=""
    if [ -d "$macos_dir" ] && command -v lipo >/dev/null 2>&1; then
        local first_bin
        first_bin="$(find "$macos_dir" -maxdepth 1 -type f | head -n 1 || true)"
        if [ -n "$first_bin" ]; then
            detected="$(lipo -archs "$first_bin" 2>/dev/null || true)"
        fi
    fi
    if [ -z "$detected" ]; then
        detected="$(uname -m)"
    fi
    echo "$detected" | tr ' ' '-'
}

assets=()

# 1. Plugin archive (strictly no BepInEx loader files)
if [ "$has_dll" -eq 1 ]; then
    plugin_stage="$work_dir/plugin"
    plugin_dir="$plugin_stage/BepInEx/plugins/LiftoffEarth"
    mkdir -p "$plugin_dir"
    cp "$dll_path" "$plugin_dir/LiftoffPassthru.Liftoff.dll"
    cp "$license_file" "$plugin_stage/LICENSE"
    cp "$readme_file" "$plugin_stage/README.md"

    scan_secrets "$plugin_stage"

    plugin_zip="$stage_root/LiftoffEarth-${tag}-plugin.zip"
    (cd "$plugin_stage" && zip -qr "$plugin_zip" BepInEx LICENSE README.md)
    assets+=("$plugin_zip")
fi

# 2. macOS Viewer archive
if [ "$has_app" -eq 1 ]; then
    mac_stage="$work_dir/macos"
    mkdir -p "$mac_stage"
    app_name="$(basename "$app_path")"
    ditto "$app_path" "$mac_stage/$app_name"
    cp "$license_file" "$mac_stage/LICENSE"
    cp "$readme_file" "$mac_stage/README.md"

    scan_secrets "$mac_stage"

    arch="$(detect_macos_arch "$mac_stage/$app_name")"
    mac_zip="$stage_root/LiftoffEarth-${tag}-viewer-macos-${arch}.zip"
    if command -v ditto >/dev/null 2>&1; then
        ditto -c -k --sequesterRsrc "$mac_stage" "$mac_zip"
    else
        (cd "$mac_stage" && zip -qr "$mac_zip" .)
    fi
    assets+=("$mac_zip")
fi

# 3. Windows Viewer archive
if [ "$has_win" -eq 1 ]; then
    win_zip="$stage_root/LiftoffEarth-${tag}-viewer-windows-x64.zip"
    if [ -d "$win_viewer" ]; then
        win_stage="$work_dir/windows"
        mkdir -p "$win_stage"
        cp -R "$win_viewer"/. "$win_stage/"
        cp "$license_file" "$win_stage/LICENSE"
        cp "$readme_file" "$win_stage/README.md"
        scan_secrets "$win_stage"
        (cd "$win_stage" && zip -qr "$win_zip" .)
    else
        case "$win_viewer" in
            *.zip)
                win_unpack="$work_dir/win_unpack"
                mkdir -p "$win_unpack"
                unzip -qo "$win_viewer" -d "$win_unpack"
                scan_secrets "$win_unpack"
                cp "$win_viewer" "$win_zip"
                ;;
            *)
                echo "Error: --win-viewer file must be a directory or .zip: $win_viewer" >&2
                exit 2
                ;;
        esac
    fi
    assets+=("$win_zip")
fi

# 4. SHA256 checksums
sums_file="$stage_root/SHA256SUMS.txt"
(
    cd "$stage_root"
    for asset in "${assets[@]}"; do
        base="$(basename "$asset")"
        shasum -a 256 "$base"
    done
) > "$sums_file"
assets+=("$sums_file")

# Build gh release command
gh_args=(release create "$tag")
for asset in "${assets[@]}"; do
    gh_args+=("$asset")
done
gh_args+=(--title "Liftoff Earth $tag")
if [ -n "$gh_repo" ]; then
    gh_args+=(--repo "$gh_repo")
fi
if [ -n "$notes_file" ]; then
    gh_args+=(--notes-file "$notes_file")
else
    gh_args+=(--generate-notes)
fi
if [ "$draft" -eq 1 ]; then
    gh_args+=(--draft)
fi

if [ "$dry_run" -eq 1 ]; then
    echo "Dry run complete. Staged assets in: $stage_root"
    for asset in "${assets[@]}"; do
        size="$(wc -c < "$asset" | tr -d ' ')"
        echo "  - $(basename "$asset") (${size} bytes)"
    done
    echo "--- SHA256SUMS.txt ---"
    cat "$sums_file"
    echo "--- Command ---"
    printf 'gh'
    for a in "${gh_args[@]}"; do
        printf ' %q' "$a"
    done
    printf '\n'
    exit 0
fi

command -v gh >/dev/null 2>&1 || { echo "Error: GitHub CLI ('gh') is not installed." >&2; exit 1; }
gh auth status >/dev/null 2>&1 || { echo "Error: 'gh' is not authenticated. Run 'gh auth login' first." >&2; exit 1; }

if [ -z "$gh_repo" ]; then
    gh_repo="$(gh repo view --json nameWithOwner --jq .nameWithOwner 2>/dev/null || true)"
    [ -n "$gh_repo" ] || { echo "Error: could not determine GitHub repository; pass --repo owner/repo." >&2; exit 1; }
    gh_args+=(--repo "$gh_repo")
fi

if gh release view "$tag" --repo "$gh_repo" >/dev/null 2>&1; then
    echo "Release $tag already exists in $gh_repo; uploading assets with --clobber..."
    gh release upload "$tag" "${assets[@]}" --repo "$gh_repo" --clobber
else
    gh "${gh_args[@]}"
fi
