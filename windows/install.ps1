[CmdletBinding()]
param(
    [string]$InstallDir = "",
    [ValidateSet("", "win-x64", "win-arm64")]
    [string]$Runtime = "",
    [switch]$FrameworkDependent,
    [switch]$NoLaunch,
    [switch]$Zip,
    [string]$ZipPath = "",
    [switch]$Uninstall
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..")).Path
$buildScript = Join-Path $scriptDir "build.ps1"

if ([string]::IsNullOrWhiteSpace($Runtime)) {
    $arch = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture
    $Runtime = if ($arch -eq [System.Runtime.InteropServices.Architecture]::Arm64) { "win-arm64" } else { "win-x64" }
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA "Programs\t3quota"
} elseif (-not [System.IO.Path]::IsPathRooted($InstallDir)) {
    $InstallDir = Join-Path (Get-Location).Path $InstallDir
}

$shortcutDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$shortcutPath = Join-Path $shortcutDir "t3quota.lnk"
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

function Set-StartMenuShortcut([string]$TargetExe) {
    if (-not (Test-Path $shortcutDir)) {
        New-Item -ItemType Directory -Path $shortcutDir -Force | Out-Null
    }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $TargetExe
    $shortcut.WorkingDirectory = Split-Path -Parent $TargetExe
    $shortcut.IconLocation = "$TargetExe,0"
    $shortcut.Description = "t3quota - T3 Code quota monitor"
    $shortcut.Save()
}

if ($Uninstall) {
    Stop-RunningT3Quota

    if (Test-Path $shortcutPath) {
        Remove-Item $shortcutPath -Force
    }

    if (Test-Path $runKeyPath) {
        Remove-ItemProperty -Path $runKeyPath -Name "t3quota" -ErrorAction SilentlyContinue
    }

    $installedExe = Join-Path $InstallDir "t3quota.exe"
    if (Test-Path $installedExe) {
        Remove-Item $installedExe -Force
        if (-not (Get-ChildItem -Path $InstallDir -Force | Select-Object -First 1)) {
            Remove-Item $InstallDir -Force
        }
        Write-Host "Removed $installedExe"
    } else {
        Write-Host "No installation found at $InstallDir"
    }

    $settingsFile = Join-Path $env:LOCALAPPDATA "t3quota\settings.json"
    Write-Host "To also clear saved preferences, remove: $settingsFile"
    exit 0
}

if ($Zip -or -not [string]::IsNullOrWhiteSpace($ZipPath)) {
    $appProject = Join-Path $scriptDir "src\T3Quota.App\T3Quota.App.csproj"
    [xml]$projXml = Get-Content $appProject
    $version = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($version)) { $version = "1.0.0" }

    if ([string]::IsNullOrWhiteSpace($ZipPath)) {
        $archLabel = if ($Runtime -eq "win-arm64") { "arm64" } else { "x64" }
        $ZipPath = Join-Path $repoRoot ".build\t3quota-$version-windows-$archLabel.zip"
    }

    $buildParams = @{
        Runtime = $Runtime
        Configuration = "Release"
        ZipPath = $ZipPath
    }
    if ($FrameworkDependent) { $buildParams.FrameworkDependent = $true }

    & $buildScript @buildParams
    exit 0
}

$stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("t3quota-stage-" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

try {
    $buildParams = @{
        Runtime = $Runtime
        Configuration = "Release"
        OutputDir = $stageDir
    }
    if ($FrameworkDependent) { $buildParams.FrameworkDependent = $true }

    & $buildScript @buildParams

    Stop-RunningT3Quota
    New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
    $targetExe = Join-Path $InstallDir "t3quota.exe"
    Copy-Item (Join-Path $stageDir "t3quota.exe") $targetExe -Force

    Set-StartMenuShortcut -TargetExe $targetExe
    Write-Host "Installed $targetExe"

    if (-not $NoLaunch) {
        Start-Process -FilePath $targetExe
        Write-Host "Launched $targetExe"
    }
} finally {
    Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
}
