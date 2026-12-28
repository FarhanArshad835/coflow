# Runs Coflow's checks with the real AI on an invisible desktop, never over the owner's screen. From the windows folder:
#   powershell -ExecutionPolicy Bypass -File tests\run\check.ps1 -Check bridge            the browser extension
#   ... -Check video -Case live,whole                                                      watching a video (plays sound)
#   ... -Check video -Case edges                                                           the 16 video edge cases
#   ... -Check traps                                                                       the shop traps, two runs each
#   ... -Check edges | serve | shop -Case 3
#   ... -Check frame                                                                       the frame and Take over around the work window
# Needs Claude Code signed in, Brave (or -Browser), and for video Coflow's speech models (set up in Coflow first).
# Runs that play sound never run side by side: their sound would mix.
param(
    [ValidateSet('bridge', 'video', 'traps', 'edges', 'serve', 'shop', 'frame')][string]$Check = 'bridge',
    [string]$Case = '',
    [int]$Seconds = 900,
    [string]$Browser = "$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\Application\brave.exe",
    [string]$Traps = 'abcdefghijkl',
    [int]$Parallel = 6,
    [string]$Dotnet = 'dotnet'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$out = Join-Path $root 'out\run'; $bin = Join-Path $out 'check-bin'; $hid = Join-Path $out 'hid'
New-Item -ItemType Directory -Force $out | Out-Null
$env:COFLOW_NO_ANALYTICS = '1'
& $Dotnet build (Join-Path $root 'tools\hid') -c Release -o $hid --nologo -v q | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'hid did not build' }
if (Test-Path $bin) { Remove-Item $bin -Recurse -Force }
& $Dotnet publish (Join-Path $root 'tests\Coflow.WindowsCheck') -c Release -r win-x64 --self-contained false -o $bin --nologo -v q | Out-Null
if (-not (Test-Path (Join-Path $bin 'Coflow.WindowsCheck.exe'))) { throw 'the check did not build' }
$exe = Join-Path $bin 'Coflow.WindowsCheck.exe'

function Hidden([string]$name, [string]$line, [int]$limit) {
    $dir = Join-Path $out $name
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    New-Item -ItemType Directory $dir | Out-Null
    $command = "`"$exe`" --out `"$dir`" $line"
    # Windows PowerShell (before 7.3) passes quotes inside an argument as they are, so they are escaped here.
    if ($PSVersionTable.PSVersion -lt [version]'7.3' -or $PSNativeCommandArgumentPassing -eq 'Legacy') { $command = $command -replace '"', '\"' }
    & $Dotnet (Join-Path $hid 'hid.dll') $limit (Join-Path $dir 'run.log') $command | Where-Object { $_ -notmatch ':ERROR:' }
}

switch ($Check) {
    'bridge' { Hidden 'bridge' "--bridge `"$Browser`" --case $(if ($Case) { $Case } else { 'all' })" $Seconds }
    'video' {
        $sounds = Join-Path $out 'sounds'
        if (-not (Test-Path (Join-Path $sounds 'distract.wav'))) { & (Join-Path $PSScriptRoot 'make-sounds.ps1') -Out $sounds }
        $env:COFLOW_TEST_TRACK = Join-Path $sounds 'track.wav'; $env:COFLOW_TEST_DISTRACT = Join-Path $sounds 'distract.wav'
        Hidden 'video' "--video `"$Browser`" --case $(if ($Case) { $Case } else { 'all' })" $Seconds
    }
    'frame' { Hidden 'frame' "--frame `"$Browser`"" 150 }
    'edges' { Hidden 'edges' "--edges `"$Browser`"" 300 }
    'shop' { Hidden "shop-$Case" "--shop `"$Browser`" --case $(if ($Case) { $Case } else { '1' })" 150 }
    'traps' {
        # Each trap alone on its own invisible desktop, twice, a few at a time; then graded by score.py.
        $runs = foreach ($id in $Traps.ToCharArray()) { foreach ($rep in 'a', 'b') { "$id$rep" } }
        $dir = Join-Path $out 'traps'; if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }; New-Item -ItemType Directory $dir | Out-Null
        $going = @()
        foreach ($run in $runs) {
            while (@($going | Where-Object { -not $_.HasExited }).Count -ge $Parallel) { Start-Sleep -Milliseconds 500 }
            $line = "`"$(Join-Path $hid 'hid.dll')`" 150 `"$dir\$run.log`" `"\`"$exe\`" --out \`"$dir\d$run\`" --shop \`"$Browser\`" --case aware$($run[0])`""
            $going += Start-Process $Dotnet -ArgumentList $line -RedirectStandardOutput "$dir\out-$run.txt" -NoNewWindow -PassThru
        }
        $going | ForEach-Object { $_.WaitForExit() }
        $all = Join-Path $dir 'all.txt'
        Get-Content "$dir\out-*.txt" | Where-Object { $_ -notmatch ':ERROR:' } | Set-Content $all
        python (Join-Path $PSScriptRoot 'score.py') $all
    }
    'serve' {
        # The ask channel, as the skill uses it: a request in a shop window, a second one while it runs, the asking program's window.
        $dir = Join-Path $out 'serve'; if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }; New-Item -ItemType Directory $dir | Out-Null
        $pipe = "Coflow.Ask.test$(Get-Random)"
        $server = Start-Process $Dotnet -ArgumentList "`"$(Join-Path $hid 'hid.dll')`" 420 `"$dir\serve.log`" `"\`"$exe\`" --out \`"$dir\`" --serve $pipe --browser \`"$Browser\`" --seconds 410`"" -NoNewWindow -PassThru -RedirectStandardOutput "$dir\hid-out.txt"
        for ($n = 0; $n -lt 60 -and -not ((Test-Path "$dir\serve.log") -and (Select-String -Path "$dir\serve.log" -Pattern READY -Quiet)); $n++) { Start-Sleep 1 }
        $ask = Join-Path $root 'tools\ask.ps1'
        $first = Start-Job { param($a, $p) & powershell -NoProfile -ExecutionPolicy Bypass -File $a -Pipe $p 'in the Brave window with the shop, add the blue mug to the cart and tell me the total' } -ArgumentList $ask, $pipe
        Start-Sleep 3
        & powershell -NoProfile -ExecutionPolicy Bypass -File $ask -Pipe $pipe 'what time is it'
        Receive-Job $first -Wait
        & powershell -NoProfile -ExecutionPolicy Bypass -File $ask -Pipe $pipe 'switch to the Character Map window and type hi there'
        # Live: the steps come as they happen; while the request runs, its status, then an addition it must act on.
        '== live: a request, its status, and an addition while it runs'
        $live = Start-Job { param($a, $p) & powershell -NoProfile -ExecutionPolicy Bypass -File $a -Pipe $p 'in the Brave window with the shop, open the Deals tab, add Wool socks to the cart, then tell me what the cart holds' } -ArgumentList $ask, $pipe
        Start-Sleep 6
        & powershell -NoProfile -ExecutionPolicy Bypass -File $ask -Pipe $pipe -Status
        & powershell -NoProfile -ExecutionPolicy Bypass -File $ask -Pipe $pipe -Tell 'also add the Cotton bag from the Deals tab, then tell me what the cart holds'
        Receive-Job $live -Wait
        # A question on the pill that nobody answers: it waits past the old 30 s, the status shows it, and the program stops it.
        '== live: a question that waits for the owner, then stopped by the program'
        $q = Start-Job { param($a, $p) & powershell -NoProfile -ExecutionPolicy Bypass -File $a -Pipe $p 'in the Brave window with the shop, open the Cart tab and press Remove Wool socks' } -ArgumentList $ask, $pipe
        Start-Sleep 50
        & powershell -NoProfile -ExecutionPolicy Bypass -File $ask -Pipe $pipe -Status
        & powershell -NoProfile -ExecutionPolicy Bypass -File $ask -Pipe $pipe -Stop
        Receive-Job $q -Wait
        New-Item -ItemType File "$dir\stop" | Out-Null
        $server.WaitForExit()
        Get-Content "$dir\hid-out.txt" | Where-Object { $_ -match 'READY|END' }
    }
}
