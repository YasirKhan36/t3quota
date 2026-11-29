[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$InstallDir = "",
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"

$repo = "YasirKhan36/t3quota"

if ([string]::IsNullOrWhiteSpace($Version) -and -not [string]::IsNullOrWhiteSpace($env:T3QUOTA_VERSION)) {
    $Version = $env:T3QUOTA_VERSION
}
if ([string]::IsNullOrWhiteSpace($InstallDir) -and -not [string]::IsNullOrWhiteSpace($env:T3QUOTA_INSTALL_DIR)) {
    $InstallDir = $env:T3QUOTA_INSTALL_DIR
}
if (-not $NoLaunch -and $env:T3QUOTA_NO_LAUNCH -in @("1", "true", "TRUE")) {
    $NoLaunch = $true
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA "Programs\t3quota"
} elseif (-not [System.IO.Path]::IsPathRooted($InstallDir)) {
    $InstallDir = Join-Path (Get-Location).Path $InstallDir
}

$procArch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
$arch = if ($procArch -ieq "ARM64") { "arm64" } else { "x64" }

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

if ([string]::IsNullOrWhiteSpace($Version)) {
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers @{ "User-Agent" = "t3quota-installer" }
    $tag = $release.tag_name
    if ([string]::IsNullOrWhiteSpace($tag)) {
        throw "Could not determine the latest t3quota release tag."
    }
} else {
    $tag = if ($Version.StartsWith("v")) { $Version } else { "v$Version" }
}

$asset = "t3quota-$tag-windows-$arch.zip"
$baseUrl = "https://github.com/$repo/releases/download/$tag"

$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("t3quota-release-" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

function Stop-RunningT3Quota {
    $procs = Get-Process -Name "t3quota" -ErrorAction SilentlyContinue
    if ($procs) {
        $procs | ForEach-Object {
            try { $_.CloseMainWindow() | Out-Null } catch {}
        }
        Start-Sleep -Milliseconds 400
        $remaining = Get-Process -Name "t3quota" -ErrorAction SilentlyContinue
        if ($remaining) {
            $remaining | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 200
        }
    }
}

function Set-StartMenuShortcut([string]$TargetExe) {
    $shortcutDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
    if (-not (Test-Path $shortcutDir)) {
        New-Item -ItemType Directory -Path $shortcutDir -Force | Out-Null
    }
    $shortcutPath = Join-Path $shortcutDir "t3quota.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $TargetExe
    $shortcut.WorkingDirectory = Split-Path -Parent $TargetExe
    $shortcut.IconLocation = "$TargetExe,0"
    $shortcut.Description = "t3quota - T3 Code quota monitor"
    $shortcut.Save()
}

try {
    $zipFile = Join-Path $stageDir $asset
    $sumsFile = Join-Path $stageDir "SHA256SUMS.txt"

    Write-Host "Downloading $asset..."
    Invoke-WebRequest -Uri "$baseUrl/$asset" -OutFile $zipFile -UseBasicParsing
    Invoke-WebRequest -Uri "$baseUrl/SHA256SUMS.txt" -OutFile $sumsFile -UseBasicParsing

    $expectedSha = $null
    foreach ($line in Get-Content $sumsFile) {
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') {
            if ($Matches[2] -eq $asset) {
                $expectedSha = $Matches[1].ToLowerInvariant()
                break
            }
        }
    }
    if (-not $expectedSha) {
        throw "Checksum for $asset not found in SHA256SUMS.txt."
    }

    $actualSha = (Get-FileHash -Path $zipFile -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actualSha -ne $expectedSha) {
        throw "SHA-256 mismatch for $asset. Expected $expectedSha, got $actualSha."
    }

    $unpackDir = Join-Path $stageDir "unpacked"
    Expand-Archive -Path $zipFile -DestinationPath $unpackDir -Force
    $stagedExe = Join-Path $unpackDir "t3quota.exe"
    if (-not (Test-Path $stagedExe)) {
        throw "Downloaded archive did not contain t3quota.exe."
    }

    Stop-RunningT3Quota
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    $targetExe = Join-Path $InstallDir "t3quota.exe"
    Copy-Item $stagedExe $targetExe -Force
    Set-StartMenuShortcut -TargetExe $targetExe
    Write-Host "Installed $targetExe ($tag)"

    if (-not $NoLaunch) {
        Start-Process -FilePath $targetExe
        Write-Host "Launched $targetExe"
    }
} finally {
    Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
}
