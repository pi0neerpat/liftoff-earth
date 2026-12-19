#!/bin/sh
# Install only the managed plugin DLL outside the signed game bundle. BepInEx itself is installed separately.
set -eu
if [ "$#" -ne 2 ]; then
    echo "Usage: $0 <LiftoffPassthru.Liftoff.dll> <directory containing Liftoff.app>" >&2
    exit 2
fi
plugin=$1
game_root=$2
[ -f "$plugin" ] || { echo "Plugin DLL not found: $plugin" >&2; exit 2; }
[ -d "$game_root/Liftoff.app" ] || { echo "Expected Liftoff.app in game root: $game_root" >&2; exit 2; }
[ -f "$game_root/BepInEx/core/BepInEx.dll" ] || { echo "BepInEx is not installed in game root: $game_root" >&2; exit 2; }
dest="$game_root/BepInEx/plugins/LiftoffPassthru"
# A symlinked plugin folder or DLL could redirect the copy elsewhere, including into the signed app bundle.
for p in "$game_root/BepInEx/plugins" "$dest"; do
    [ ! -L "$p" ] || { echo "Refusing symlinked plugin path: $p" >&2; exit 2; }
done
mkdir -p "$dest"
target="$dest/LiftoffPassthru.Liftoff.dll"
[ ! -e "$target" ] && [ ! -L "$target" ] || { echo "Refusing to overwrite existing plugin; back it up outside BepInEx/plugins first: $target" >&2; exit 2; }
tmp="$dest/.LiftoffPassthru.Liftoff.dll.$$"
[ ! -e "$tmp" ] && [ ! -L "$tmp" ] || { echo "Temporary install path already exists: $tmp" >&2; exit 2; }
trap 'rm -f "$tmp"' EXIT
trap 'exit 129' HUP
trap 'exit 130' INT
trap 'exit 143' TERM
cp "$plugin" "$tmp"
[ ! -e "$target" ] && [ ! -L "$target" ] || { echo "Install target appeared during copy: $target" >&2; exit 2; }
mv "$tmp" "$target"
trap - EXIT HUP INT TERM
echo "Installed plugin: $dest/LiftoffPassthru.Liftoff.dll"
