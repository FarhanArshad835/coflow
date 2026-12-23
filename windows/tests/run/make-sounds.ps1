# Makes the sounds of the video checks with the voices of Windows: the test video's track (sentences at fixed times,
# 62 seconds) and another program's voice for the distraction case. Writes only into the folder given.
param([Parameter(Mandatory = $true)][string]$Out)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
New-Item -ItemType Directory -Force $Out | Out-Null
$rate = 22050
$format = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo($rate, [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen, [System.Speech.AudioFormat.AudioChannel]::Mono)
function Speak([string]$text, [bool]$ssml) {
    $s = New-Object System.Speech.Synthesis.SpeechSynthesizer
    $m = New-Object System.IO.MemoryStream
    $s.SetOutputToAudioStream($m, $format)
    if ($ssml) { $s.SpeakSsml($text) } else { $s.Speak($text) }
    $s.Dispose(); return ,$m.ToArray()
}
function Wav([string]$path, [byte[]]$pcm) {
    $w = New-Object System.IO.BinaryWriter([System.IO.File]::Create($path))
    $w.Write([Text.Encoding]::ASCII.GetBytes('RIFF')); $w.Write([int](36 + $pcm.Length)); $w.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
    $w.Write([int]16); $w.Write([int16]1); $w.Write([int16]1); $w.Write([int]$rate); $w.Write([int]($rate * 2)); $w.Write([int16]2); $w.Write([int16]16)
    $w.Write([Text.Encoding]::ASCII.GetBytes('data')); $w.Write([int]$pcm.Length); $w.Write($pcm); $w.Close()
}
# The same sentences and times as VideoCheck.Lines.
$lines = @(@(2, 'Welcome to the fruit stand video.'), @(8, 'First, the apples. They cost forty rupees.'), @(19, 'The secret code word is lantern.'),
           @(31, 'Next, the bananas, sixty rupees a dozen.'), @(44, 'Finally, the cherries, a hundred and ten rupees a box.'),
           @(53, 'The total for all three is two hundred and ten rupees. Thanks for watching.'))
$all = New-Object byte[] (62 * $rate * 2)
foreach ($l in $lines) { $pcm = Speak $l[1] $false; $at = $l[0] * $rate * 2; [Array]::Copy($pcm, 0, $all, $at, [Math]::Min($pcm.Length, $all.Length - $at)) }
Wav (Join-Path $Out 'track.wav') $all
$voice = '<speak version="1.0" xmlns="http://www.w3.org/2001/10/synthesis" xml:lang="en-US">Hello, this is the radio. The code word is window. Lunch is at noon today. <break time="2s"/> The weather is sunny. <break time="3s"/> Remember, the code word is window. <break time="4s"/> Traffic is light on the main road. <break time="3s"/></speak>'
Wav (Join-Path $Out 'distract.wav') (Speak $voice $true)
Write-Host "made track.wav and distract.wav in $Out"
