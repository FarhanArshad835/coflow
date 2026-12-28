# Talks to the Coflow that runs on this PC.
#   ask.ps1 "open calculator and work out 12 times 12"     a request: prints each step as it happens, then the answer
#   ask.ps1 -Tell "use the second Brave window instead"     adds to the running request; Coflow reads it at its next step
#   ask.ps1 -Status                                         what the running request does now, and any question it waits on
#   ask.ps1 -Stop                                           stops the running request
# Lines printed for a request: STEP: ..., QUESTION (the owner answers it in Coflow): ..., then DONE: ... or NOT DONE: ...
# While a question waits for the owner, the wait is longer (-AnswerSeconds), as the owner may be busy elsewhere.
# Exit codes: 0 done, 1 not done or failed, 2 Coflow not running or busy, 3 no answer in time (it may still be working).
param(
    [Parameter(Position = 0)][string]$Request,
    [int]$Seconds = 180,
    [int]$AnswerSeconds = 600,
    [string]$Tell,
    [switch]$Stop,
    [switch]$Status,
    [string]$Pipe
)
$ErrorActionPreference = 'Stop'
# Prices, names and pages in any language come through as they are (the rupee sign was printed as ? in the old code page).
try { [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false) } catch { }
function Say([string]$text) { [Console]::Out.WriteLine($text); [Console]::Out.Flush() }
if (-not $Pipe) { $Pipe = "Coflow.Ask.$env:USERNAME.$((Get-Process -Id $PID).SessionId)" }
if (-not $Request -and -not $Tell -and -not $Stop -and -not $Status) { Say 'Say what to do: ask.ps1 "the request", or -Tell "more", -Status or -Stop.'; exit 1 }
$client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $Pipe, [System.IO.Pipes.PipeDirection]::InOut)
try { $client.Connect(3000) } catch { Say 'Coflow is not running. Start it from the Start menu (Coflow), then try again.'; exit 2 }
$utf8 = New-Object System.Text.UTF8Encoding($false)
$writer = New-Object System.IO.StreamWriter($client, $utf8); $writer.NewLine = "`n"; $writer.AutoFlush = $true
$reader = New-Object System.IO.StreamReader($client, $utf8)

# A line about the running request: one answer back.
if ($Tell -or $Stop -or $Status) {
    if ($Tell) { $message = @{ tell = $Tell } } elseif ($Stop) { $message = @{ stop = $true } } else { $message = @{ status = $true } }
    $writer.WriteLine(($message | ConvertTo-Json -Compress))
    $task = $reader.ReadLineAsync()
    if (-not $task.Wait(10000) -or $null -eq $task.Result) { Say 'Coflow did not answer.'; exit 1 }
    $m = $task.Result | ConvertFrom-Json
    if ($Status) { Say $m.said; exit 0 }
    if ($m.ok) { Say "OK: $($m.said)"; exit 0 } else { Say "NOT OK: $($m.said)"; exit 1 }
}

$writer.WriteLine((@{ ask = $Request } | ConvertTo-Json -Compress))
$deadline = (Get-Date).AddSeconds($Seconds)
while ((Get-Date) -lt $deadline) {
    $task = $reader.ReadLineAsync()
    while (-not $task.Wait(500)) { if ((Get-Date) -ge $deadline) { break } }
    if (-not $task.IsCompleted) { break }
    $line = $task.Result
    if ($null -eq $line) { Say 'Coflow closed the connection.'; exit 1 }
    $m = $line | ConvertFrom-Json
    # A step means it is still working: the wait goes on at least 30 s past it.
    if ($m.step) { Say "STEP: $($m.step)"; $soon = (Get-Date).AddSeconds(30); if ($soon -gt $deadline) { $deadline = $soon }; continue }
    if ($m.question) {
        Say "QUESTION (the owner answers it in Coflow): $($m.question)"
        $wait = (Get-Date).AddSeconds($AnswerSeconds); if ($wait -gt $deadline) { $deadline = $wait }
        continue
    }
    if ($m.reply) { Say "$(if ($m.ok) { 'OK' } else { 'NOT OK' }): $($m.said)"; continue }
    if ($m.done) {
        if ($m.busy) { Say "BUSY: $($m.said)"; exit 2 }
        if ($m.ok) { Say "DONE: $($m.said)"; exit 0 } else { Say "NOT DONE: $($m.said)"; exit 1 }
    }
}
Say "No answer within the time. Coflow may still be working: ask.ps1 -Status says where it is."
exit 3
