# Builds the standalone viewer from a COPY of the project at a neutral path, so the compiled code's debug records do not carry the
# repo folder or user name. Unity must not have the project open. Then run tools\package_liftoff_earth.ps1 -ViewerBuild <printed path>.
#   powershell -ExecutionPolicy Bypass -File tools\build_viewer.ps1 [-Unity <Unity.exe>] [-Work C:\build\LiftoffEarth]
param(
    [string]$Unity = 'C:\Program Files\Unity\Hub\Editor\2022.3.62f3\Editor\Unity.exe',
    [string]$Work = 'C:\build\LiftoffEarth'
)
$ErrorActionPreference = 'Stop'
$r = Split-Path -Parent $PSScriptRoot
$src = Join-Path $r 'src'
if (-not (Test-Path $Unity)) { throw "Unity not found: $Unity (pass -Unity)" }
if (Get-Process Unity -ErrorAction SilentlyContinue) { throw "Close the Unity editor first: it holds the project open." }

# The scene must not carry a key; the build uses a generated empty scene either way.
$scene = Join-Path $src 'GoogleEarthViewer\Assets\unityproject.unity'
if ((Test-Path $scene) -and ([IO.File]::ReadAllText($scene) -match 'AIza[0-9A-Za-z_\-]{30,}')) { throw "An API key is saved in $scene : blank it before building." }

# Fresh copy of the project (no caches or outputs), with the shared wire code as real files instead of the junction.
$proj = $Work
if (Test-Path $proj) { Remove-Item -LiteralPath $proj -Recurse -Force }
New-Item -ItemType Directory -Path $proj -Force | Out-Null
robocopy (Join-Path $src 'GoogleEarthViewer') $proj /E /XJ /XD Library Build Logs Temp UserSettings obj autotest .vs /XF build.log /NFL /NDL /NJH /NJS /NP | Out-Null
New-Item -ItemType Directory -Path "$proj\Assets\Shared" -Force | Out-Null
Copy-Item (Join-Path $src 'LiftoffPassthru\Shared\*.cs'), (Join-Path $src 'LiftoffPassthru\Shared\*.meta') "$proj\Assets\Shared" -Force

$log = Join-Path (Split-Path $proj -Parent) 'build.log'
if (Test-Path $log) { Remove-Item $log -Force }
$sw = [Diagnostics.Stopwatch]::StartNew()
$p = Start-Process -FilePath $Unity -ArgumentList '-batchmode', '-quit', '-projectPath', $proj, '-executeMethod', 'LiftoffPassthru.BuildViewer.BuildFromCommandLine', '-logFile', $log -PassThru -Wait
"Unity exit code $($p.ExitCode) after $([int]$sw.Elapsed.TotalSeconds) s"
Select-String -Path $log -Pattern 'Viewer build:|Always-included shader|error CS' | ForEach-Object { $_.Line.Trim() }
$exe = Join-Path $proj 'Build\LiftoffViewer\LiftoffViewer.exe'
if ($p.ExitCode -ne 0 -or -not (Test-Path $exe)) { throw "Build failed: see $log" }
"Built: $(Split-Path $exe -Parent)"
