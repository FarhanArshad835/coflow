@echo off
rem Coflow update helper. Started by Coflow with: Update.cmd <pid> "<staging folder>" "<app folder>".
rem It waits up to 60 s for that Coflow to close, copies the new files over the old ones and starts Coflow again.
rem If anything fails it opens the releases page and starts the old copy. ping is the pause: timeout needs a console.
setlocal
set /a n=0
:wait
tasklist /FI "PID eq %1" /NH 2>nul | find /I "Coflow" >nul
if errorlevel 1 goto copy
set /a n+=1
if %n% GEQ 60 goto fail
ping -n 2 127.0.0.1 >nul
goto wait
:copy
rem The browser extension's relay is a Coflow.exe from this folder too, and holds its files open. The browser starts it
rem again within seconds, so each try stops every Coflow.exe of this folder (no other) and copies right after.
set /a k=0
:again
call :stop "%~3"
robocopy "%~2" "%~3" /E /IS /IT /R:1 /W:1 /NFL /NDL /NJH /NJS /NP >nul
if not errorlevel 8 goto copied
set /a k+=1
if %k% GEQ 15 goto fail
goto again
:copied
rem A relay the browser started during the copy may run a mix of old and new files: it stops and comes back from the new.
call :stop "%~3"
start "" "%~3\Coflow.exe"
exit /b 0
:fail
start "" "https://github.com/FarhanArshad835/coflow/releases"
start "" "%~3\Coflow.exe"
exit /b 1
:stop
powershell -NoProfile -ExecutionPolicy Bypass -Command "$f = [IO.Path]::GetFullPath('%~1').TrimEnd('\') + '\'; Get-Process Coflow -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($f, [StringComparison]::OrdinalIgnoreCase) } | ForEach-Object { try { $_.Kill(); [void]$_.WaitForExit(3000) } catch { } }" >nul 2>&1
exit /b 0
