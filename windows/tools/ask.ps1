# Sends one request to the OsmoDive that runs on this PC and prints what it did.
#   powershell -NoProfile -ExecutionPolicy Bypass -File ask.ps1 "open calculator and work out 12 times 12"
# Exit codes: 0 done, 1 not done or failed, 2 OsmoDive not running or busy, 3 no answer in time.
param([Parameter(Mandatory = $true, Position = 0)][string]$Request, [int]$Seconds = 180, [string]$Pipe)
$ErrorActionPreference = 'Stop'
if (-not $Pipe) { $Pipe = "OsmoDive.Ask.$env:USERNAME.$((Get-Process -Id $PID).SessionId)" }
$client = New-Object System.IO.Pipes.NamedPipeClientStream('.', $Pipe, [System.IO.Pipes.PipeDirection]::InOut)
try { $client.Connect(3000) } catch { Write-Output 'OsmoDive is not running. Start it from the Start menu (OsmoDive), then try again.'; exit 2 }
$utf8 = New-Object System.Text.UTF8Encoding($false)
$writer = New-Object System.IO.StreamWriter($client, $utf8); $writer.NewLine = "`n"; $writer.AutoFlush = $true
$reader = New-Object System.IO.StreamReader($client, $utf8)
$writer.WriteLine((@{ ask = $Request } | ConvertTo-Json -Compress))
$deadline = (Get-Date).AddSeconds($Seconds)
while ((Get-Date) -lt $deadline) {
    $task = $reader.ReadLineAsync()
    while (-not $task.Wait(500)) { if ((Get-Date) -ge $deadline) { break } }
    if (-not $task.IsCompleted) { break }
    $line = $task.Result
    if ($null -eq $line) { Write-Output 'OsmoDive closed the connection.'; exit 1 }
    $m = $line | ConvertFrom-Json
    if ($m.question) { Write-Output "QUESTION (the owner answers it in OsmoDive): $($m.question)"; continue }
    if ($m.done) {
        if ($m.busy) { Write-Output "BUSY: $($m.said)"; exit 2 }
        if ($m.ok) { Write-Output "DONE: $($m.said)"; exit 0 } else { Write-Output "NOT DONE: $($m.said)"; exit 1 }
    }
}
Write-Output "No answer within $Seconds seconds. OsmoDive may still be working; its pill shows where it is."
exit 3
