#!/bin/sh
# macOS/Linux counterpart of setup_viewer_links.ps1.
set -e
root="$(cd "$(dirname "$0")/.." && pwd)"
link="$root/src/GoogleEarthViewer/Assets/Shared"
target="../../LiftoffPassthru/Shared"
resolved="$root/src/LiftoffPassthru/Shared"
if [ -L "$link" ]; then
    [ "$(readlink "$link")" = "$target" ] && [ -d "$link" ] || { echo "Refusing wrong or broken symlink: $link" >&2; exit 1; }
elif [ -e "$link" ]; then
    [ -d "$link" ] && [ ! -L "$link" ] || { echo "Refusing to replace existing path: $link" >&2; exit 1; }
    # A real directory is safe only when it is the shared source itself.
    [ "$(cd "$link" && pwd -P)" = "$(cd "$resolved" && pwd -P)" ] || { echo "Refusing to replace existing directory: $link" >&2; exit 1; }
else
    ln -s "$target" "$link"
fi
echo "Linked: $link"
