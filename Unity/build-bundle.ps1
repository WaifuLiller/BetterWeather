# Rebuilds the Canopy Rain shader bundle with the game's Unity version and copies it to ..\Assets\canopyrain.bundle.
# Usage: powershell -ExecutionPolicy Bypass -File build-bundle.ps1 [-Unity <path to Unity.exe>]
param([string]$Unity = "C:\Program Files\Unity\Hub\Editor\2022.3.62f2\Editor\Unity.exe")

$ErrorActionPreference = "Stop"
$project = $PSScriptRoot
$log = Join-Path $project "build.log"
if (-not (Test-Path $Unity)) { throw "Unity 2022.3.62f2 not found at $Unity (pass -Unity)." }

$p = Start-Process -FilePath $Unity -Wait -PassThru -NoNewWindow -ArgumentList @(
    "-batchmode", "-nographics", "-quit",
    "-projectPath", "`"$project`"",
    "-executeMethod", "BuildRainBundle.Build",
    "-buildTarget", "StandaloneWindows64",
    "-logFile", "`"$log`"")
if ($p.ExitCode -ne 0) { throw "Unity exited with $($p.ExitCode); see $log" }

$built = Join-Path $project "Build\canopyrain.bundle"
if (-not (Test-Path $built)) { throw "No bundle produced; see $log" }
Copy-Item $built (Join-Path $project "..\Assets\canopyrain.bundle") -Force
Write-Host "Built $built ($((Get-Item $built).Length) bytes) and copied it to Assets\canopyrain.bundle."
