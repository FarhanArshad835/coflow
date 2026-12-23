# Installs or updates Coflow for this Windows user. No administrator rights needed.
#   irm https://raw.githubusercontent.com/FarhanArshad835/coflow/main/windows/install.ps1 | iex
& {
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $repo = 'FarhanArshad835/coflow'
    $dir = Join-Path $env:LOCALAPPDATA 'Programs\Coflow'
    $arm = $env:PROCESSOR_ARCHITECTURE -eq 'ARM64' -or $env:PROCESSOR_ARCHITEW6432 -eq 'ARM64'
    $name = if ($arm) { 'Coflow-win-arm64.zip' } else { 'Coflow-win-x64.zip' }

    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers @{ 'User-Agent' = 'coflow-install' }
    $asset = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
    if (-not $asset) { throw "The release $($release.tag_name) has no $name." }

    $temp = Join-Path ([IO.Path]::GetTempPath()) ('coflow-' + [guid]::NewGuid())
    New-Item -ItemType Directory $temp | Out-Null
    try {
        Write-Host "Downloading Coflow $($release.tag_name) ($([math]::Round($asset.size / 1MB)) MB)"
        $zip = Join-Path $temp $name
        Invoke-WebRequest $asset.browser_download_url -OutFile $zip -UseBasicParsing
        $hash = 'sha256:' + (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($asset.digest -ne $hash) { throw 'The download does not match what GitHub lists. Nothing was installed. Try again.' }
        $new = Join-Path $temp 'new'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $new)
        if (-not (Test-Path (Join-Path $new 'Coflow.exe'))) { throw 'The download is incomplete. Nothing was installed.' }

        # Only the copy in the folder that is about to be replaced.
        $exe = Join-Path $dir 'Coflow.exe'
        Get-Process Coflow -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe } | ForEach-Object { Stop-Process -Id $_.Id -Force; $_.WaitForExit(5000) | Out-Null }
        New-Item -ItemType Directory -Force $dir | Out-Null
        Copy-Item (Join-Path $new '*') $dir -Recurse -Force

        $link = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\Coflow.lnk'))
        $link.TargetPath = $exe; $link.WorkingDirectory = $dir; $link.Save()
        Start-Process $exe
        Write-Host "Coflow $($release.tag_name) is installed and running. Look for it beside the clock, or open it from the Start menu."
        Write-Host 'To let Coflow work inside web pages, add its extension to Brave, Chrome or Edge once: in the tray menu choose "Set up the browser extension".'
        if (Test-Path (Join-Path $env:USERPROFILE '.claude')) { Write-Host 'Claude Code on this PC gets the coflow skill, so it can hand tasks to Coflow.' }

        $claude = (Get-Command claude.exe -ErrorAction SilentlyContinue) -or (Test-Path "$env:USERPROFILE\.local\bin\claude.exe") -or (Get-ChildItem "$env:USERPROFILE\.vscode\extensions" -Filter 'anthropic.claude-code-*' -Directory -ErrorAction SilentlyContinue)
        if (-not $claude) { Write-Host 'One thing is missing: Claude Code. Run  irm https://claude.ai/install.ps1 | iex  and then  claude  once to sign in.' -ForegroundColor Yellow }
    }
    finally { Remove-Item $temp -Recurse -Force -ErrorAction SilentlyContinue }
}
