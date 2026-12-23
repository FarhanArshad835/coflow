# Installs or updates OsmoDive for this Windows user. No administrator rights needed.
#   irm https://raw.githubusercontent.com/FarhanArshad835/osmodive/main/windows/install.ps1 | iex
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $repo = 'FarhanArshad835/osmodive'
    $dir = Join-Path $env:LOCALAPPDATA 'Programs\OsmoDive'
    $arm = $env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64'
    $name = if ($arm) { 'OsmoDive-win-arm64.zip' } else { 'OsmoDive-win-x64.zip' }

    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers @{ 'User-Agent' = 'osmodive-install' }
    $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (-not $asset) { throw "The release $($release.tag_name) has no $name." }

    $temp = Join-Path ([IO.Path]::GetTempPath()) ('osmodive-' + [guid]::NewGuid())
    New-Item -ItemType Directory $temp | Out-Null
    try {
        Write-Host "Downloading OsmoDive $($release.tag_name) ($([math]::Round($asset.size / 1MB)) MB)"
        $zip = Join-Path $temp $name
        Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
        $hash = 'sha256:' + (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($asset.digest -ne $hash) { throw 'The download does not match what GitHub lists. Nothing was installed. Try again.' }
        $new = Join-Path $temp 'new'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $new)
        if (-not (Test-Path (Join-Path $new 'OsmoDive.exe'))) { throw 'The download is incomplete. Nothing was installed.' }

        # Only the copy in the folder that is about to be replaced.
        $exe = Join-Path $dir 'OsmoDive.exe'
        Get-Process OsmoDive -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(5000) | Out-Null }
        New-Item -ItemType Directory -Force $dir | Out-Null
        Copy-Item (Join-Path $new '*') $dir -Recurse -Force

        $link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\OsmoDive.lnk'))
        $link.TargetPath = $exe; $link.WorkingDirectory = $dir; $link.Save()
        Start-Process $exe
        Write-Host "OsmoDive $($release.tag_name) is installed and running. Look for it beside the clock, or open it from the Start menu."

        $claude = (Get-Command claude.exe -ErrorAction SilentlyContinue) -or (Test-Path "$env:USERPROFILE\.local\bin\claude.exe") -or (Get-ChildItem "$env:USERPROFILE\.vscode\extensions" -Filter 'anthropic.claude-code-*' -Directory -ErrorAction SilentlyContinue)
        if (-not $claude) { Write-Host 'One thing is missing: Claude Code. Run  irm https://claude.ai/install.ps1 | iex  and then  claude  once to sign in.' -ForegroundColor Yellow }
    }
    finally { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }
}
