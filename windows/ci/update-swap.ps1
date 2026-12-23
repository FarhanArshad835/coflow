# Runs the real update swap on a Windows runner, the way the app does it after Update.
# An "installed" copy (in a folder with a space and an ampersand) runs; the release zip is unpacked to staging with one
# changed file; Update.cmd starts, must wait while Coflow runs, then copy the new files over and start Coflow again.
param([string]$Zip = "out/release/Coflow-win-x64.zip", [string]$Out = "out/win-x64")
$ErrorActionPreference = "Stop"
$root = Join-Path $env:RUNNER_TEMP "update swap"
$installed = Join-Path $root "Osmo Dive & Co"
$update = Join-Path $root "update"
$staging = Join-Path $update "staging"
New-Item -ItemType Directory -Force -Path $installed, $update | Out-Null
Copy-Item -Recurse (Join-Path $Out "*") $installed
Expand-Archive -Path $Zip -DestinationPath $staging -Force
if (-not (Test-Path (Join-Path $staging "Coflow.exe"))) { throw "The release zip has no Coflow.exe at its top" }
if (-not (Test-Path (Join-Path $staging "Update.cmd"))) { throw "The release zip has no Update.cmd" }
"old" | Set-Content (Join-Path $installed "swap-marker.txt")
"new" | Set-Content (Join-Path $staging "swap-marker.txt")
$helper = Join-Path $update "Update.cmd"
Copy-Item (Join-Path $installed "Update.cmd") $helper

$exe = Join-Path $installed "Coflow.exe"
$app = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 8
if ($app.HasExited) { throw "The installed copy did not start" }
# The same command line UpdateStage.HelperArguments builds.
$cmdline = "/d /s /c `"`"$helper`" $($app.Id) `"$staging`" `"$installed`"`""
$swap = Start-Process -FilePath "cmd.exe" -ArgumentList $cmdline -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 4
if ($swap.HasExited) { throw "Update.cmd did not wait for Coflow to close (exit $($swap.ExitCode))" }
if ((Get-Content (Join-Path $installed "swap-marker.txt")) -ne "old") { throw "Files changed while Coflow still ran" }
Stop-Process -Id $app.Id -Force
if (-not $swap.WaitForExit(60000)) { throw "Update.cmd did not finish within 60 s" }
if ($swap.ExitCode -ne 0) { throw "Update.cmd failed (exit $($swap.ExitCode))" }
if ((Get-Content (Join-Path $installed "swap-marker.txt")) -ne "new") { throw "The new files were not copied over" }
Start-Sleep -Seconds 5
$again = Get-Process -Name Coflow -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }
if (-not $again) { throw "Coflow did not start again after the swap" }
$again | Stop-Process -Force
"Update swap passed"
