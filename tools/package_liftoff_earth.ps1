# Assembles the shareable package dist\LiftoffEarth-<version>\ from the standalone Windows viewer build and the Liftoff plugin
# (BepInEx is installed separately by the user), then scans every file for leftovers that must not ship: any mention of the
# earlier Valheim version of this project, local user paths, and any Google API key. Run after the viewer build and a Release
# build of the Liftoff plugin.
#
# Build the viewer from a copy of the project at a neutral path (for example C:\build\LiftoffEarth), not from the repo folder:
# Unity embeds the project's full path in the compiled code's debug records, which would carry the repo folder and user names.
param([string]$Version = '0.2.0', [string]$ViewerBuild = '')
$ErrorActionPreference = 'Stop'
$r = Split-Path -Parent $PSScriptRoot
$build   = if ($ViewerBuild) { $ViewerBuild } else { Join-Path $r 'src\GoogleEarthViewer\Build\LiftoffViewer' }
$plugin  = Join-Path $r 'src\LiftoffPassthru\LiftoffSide\bin\Release\net472\LiftoffPassthru.Liftoff.dll'
$readme  = Join-Path $r 'docs\GOOGLE_EARTH_README.md'
$license = Join-Path $r 'LICENSE'
$out     = Join-Path $r "dist\LiftoffEarth-$Version"

foreach ($p in @($build, $plugin, $readme, $license)) { if (-not (Test-Path $p)) { throw "missing: $p" } }
if (Test-Path $out) { Remove-Item -LiteralPath $out -Recurse -Force }

New-Item -ItemType Directory -Path "$out\Viewer", "$out\Liftoff\BepInEx\plugins\LiftoffEarth" -Force | Out-Null
Copy-Item "$build\*" "$out\Viewer" -Recurse -Force
Copy-Item $plugin "$out\Liftoff\BepInEx\plugins\LiftoffEarth\" -Force
Copy-Item $readme "$out\README.md" -Force
Copy-Item $license "$out\LICENSE" -Force

# Leftover scan: ASCII and UTF-16 text, case-insensitive.
function Find-Text([byte[]]$bytes, [string]$text) {
    $a = [Text.Encoding]::ASCII.GetBytes($text.ToLowerInvariant()); $u = [Text.Encoding]::Unicode.GetBytes($text.ToLowerInvariant())
    $low = New-Object byte[] $bytes.Length
    for ($i = 0; $i -lt $bytes.Length; $i++) { $b = $bytes[$i]; if ($b -ge 65 -and $b -le 90) { $b += 32 }; $low[$i] = $b }
    foreach ($pat in @($a, $u)) {
        for ($i = 0; $i -le $low.Length - $pat.Length; $i++) {
            if ($low[$i] -ne $pat[0]) { continue }
            $ok = $true; for ($j = 1; $j -lt $pat.Length; $j++) { if ($low[$i + $j] -ne $pat[$j]) { $ok = $false; break } }
            if ($ok) { return $true }
        }
    }
    return $false
}
$bad = @()
$files = Get-ChildItem $out -Recurse -File
foreach ($f in $files) {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    if (Find-Text $bytes 'alheim') { $bad += "Valheim mention: $($f.FullName.Substring($out.Length + 1))" }
    if (Find-Text $bytes ("\users\" + $env:USERNAME + "\")) { $bad += "your user folder path: $($f.FullName.Substring($out.Length + 1))" }
    $ascii = [Text.Encoding]::ASCII.GetString($bytes)
    if ($ascii -match 'AIza[0-9A-Za-z_\-]{35}') { $bad += "API key: $($f.FullName.Substring($out.Length + 1))" }
}
"package: $out ($($files.Count) files, $([math]::Round(($files | Measure-Object Length -Sum).Sum / 1MB)) MB)"
if ($bad.Count -gt 0) { $bad | ForEach-Object { "LEFTOVER  $_" }; throw "$($bad.Count) leftover(s) found: fix before sharing" }
"scan clean: no Valheim mention, no user paths, no API key in any file"
