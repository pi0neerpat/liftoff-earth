# Makes src/GoogleEarthViewer/Assets/Shared a directory junction to src/LiftoffPassthru/Shared, so the wire code and the
# drone-model reader exist once (plan KTD4). Safe to rerun. A junction needs no admin rights.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$link = Join-Path $root 'src\GoogleEarthViewer\Assets\Shared'
$target = Join-Path $root 'src\LiftoffPassthru\Shared'

if (Test-Path $link) {
    $item = Get-Item $link -Force
    if ($item.LinkType -eq 'Junction' -and ($item.Target -contains $target -or $item.Target -eq $target)) {
        Write-Host "Already linked: $link -> $target"
        return
    }
    throw "$link exists and is not the expected junction; remove it by hand and rerun."
}
New-Item -ItemType Junction -Path $link -Target $target | Out-Null
Write-Host "Linked: $link -> $target"
