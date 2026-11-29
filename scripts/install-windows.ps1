[CmdletBinding()]
param(
    [string]$Version = "",
    [string]$InstallDir = "",
    [switch]$NoLaunch,
    [switch]$Uninstall
)

# Runs in a child scope so `irm | iex` leaves the caller's session untouched.
& {
    $ErrorActionPreference = "Stop"
    $ProgressPreference = "SilentlyContinue"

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

    $targetExe = Join-Path $InstallDir "t3quota.exe"
    $shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\t3quota.lnk"
    $runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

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

    if ($Uninstall) {
        Stop-RunningT3Quota
        if (Test-Path $shortcutPath) {
            Remove-Item $shortcutPath -Force
        }
        if (Test-Path $runKeyPath) {
            Remove-ItemProperty -Path $runKeyPath -Name "t3quota" -ErrorAction SilentlyContinue
        }
        if (Test-Path $targetExe) {
            Remove-Item $targetExe -Force
            if (-not (Get-ChildItem -Path $InstallDir -Force | Select-Object -First 1)) {
                Remove-Item $InstallDir -Force
            }
            Write-Host "Removed $targetExe"
        } else {
            Write-Host "No installation found at $InstallDir"
        }
        Write-Host "To also clear saved preferences, remove: $(Join-Path $env:LOCALAPPDATA 't3quota\settings.json')"
        return
    }

    # Prefer the OS architecture so x64 PowerShell emulated on ARM64 still gets the native build.
    $osArch = try { [string][System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture } catch { "" }
    $procArch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    $arch = if ($osArch -ieq "Arm64" -or $procArch -ieq "ARM64") { "arm64" } else { "x64" }

    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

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
        Copy-Item $stagedExe $targetExe -Force

        New-Item -ItemType Directory -Path (Split-Path -Parent $shortcutPath) -Force | Out-Null
        $shell = New-Object -ComObject WScript.Shell
        $shortcut = $shell.CreateShortcut($shortcutPath)
        $shortcut.TargetPath = $targetExe
        $shortcut.WorkingDirectory = $InstallDir
        $shortcut.IconLocation = "$targetExe,0"
        $shortcut.Description = "t3quota - T3 Code quota monitor"
        $shortcut.Save()
        Write-Host "Installed $targetExe ($tag)"

        if (-not $NoLaunch) {
            Start-Process -FilePath $targetExe
            Write-Host "Launched $targetExe"
        }
    } finally {
        Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
