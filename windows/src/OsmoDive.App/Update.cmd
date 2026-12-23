@echo off
rem OsmoDive update helper. Started by OsmoDive with: Update.cmd <pid> "<staging folder>" "<app folder>".
rem It waits up to 60 s for that OsmoDive to close, copies the new files over the old ones and starts OsmoDive again.
rem If anything fails it opens the releases page and starts the old copy. ping is the pause: timeout needs a console.
setlocal
set /a n=0
:wait
tasklist /FI "PID eq %1" /NH 2>nul | find /I "OsmoDive" >nul
if errorlevel 1 goto copy
set /a n+=1
if %n% GEQ 60 goto fail
ping -n 2 127.0.0.1 >nul
goto wait
:copy
robocopy "%~2" "%~3" /E /IS /IT /R:10 /W:1 /NFL /NDL /NJH /NJS /NP >nul
if errorlevel 8 goto fail
start "" "%~3\OsmoDive.exe"
exit /b 0
:fail
start "" "https://github.com/FarhanArshad835/osmodive/releases"
start "" "%~3\OsmoDive.exe"
exit /b 1
