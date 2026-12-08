[CmdletBinding()]
param(
    [ValidateSet("", "win-x64", "win-arm64")]
    [string]$Runtime = "",
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [string]$OutputDir = "",
    [switch]$FrameworkDependent,
    [string]$ZipPath = "",
    [string]$InformationalVersion = ""
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = (Resolve-Path (Join-Path $scriptDir "..")).Path
$appProject = Join-Path $scriptDir "src\T3Quota.App\T3Quota.App.csproj"

if ([string]::IsNullOrWhiteSpace($Runtime)) {
    $procArch = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE }
    $Runtime = if ($procArch -ieq "ARM64") { "win-arm64" } else { "win-x64" }
}

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot ".build\windows\$Runtime"
} elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path $OutputDir
}

New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path

$publishArgs = @(
    "publish", $appProject,
    "-c", $Configuration,
    "-r", $Runtime,
    "-o", $OutputDir,
    "-p:PublishSingleFile=true",
    "-p:DebugType=None",
    "-p:DebugSymbols=false"
)

if (-not [string]::IsNullOrWhiteSpace($InformationalVersion)) {
    $publishArgs += @("-p:InformationalVersion=$InformationalVersion")
}

if ($FrameworkDependent) {
    $publishArgs += @("--self-contained", "false")
} else {
    $publishArgs += @(
        "--self-contained", "true",
        "-p:IncludeNativeLibrariesForSelfExtract=true",
        "-p:EnableCompressionInSingleFile=true"
    )
}

Write-Host "Building t3quota ($Runtime, $Configuration)..."
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$exePath = Join-Path $OutputDir "t3quota.exe"
if (-not (Test-Path $exePath)) {
    throw "Expected executable not found at $exePath"
}

Write-Host "Built $exePath"

if (-not [string]::IsNullOrWhiteSpace($ZipPath)) {
    if (-not [System.IO.Path]::IsPathRooted($ZipPath)) {
        $ZipPath = Join-Path (Get-Location).Path $ZipPath
    }
    $zipParent = Split-Path -Parent $ZipPath
    if (-not [string]::IsNullOrWhiteSpace($zipParent)) {
        New-Item -ItemType Directory -Path $zipParent -Force | Out-Null
    }
    if (Test-Path $ZipPath) {
        Remove-Item $ZipPath -Force
    }

    $stageDir = Join-Path ([System.IO.Path]::GetTempPath()) ("t3quota-zip-" + [System.Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $stageDir -Force | Out-Null
    try {
        Copy-Item $exePath (Join-Path $stageDir "t3quota.exe")
        $licensePath = Join-Path $repoRoot "LICENSE"
        if (Test-Path $licensePath) {
            Copy-Item $licensePath (Join-Path $stageDir "LICENSE")
        }
        Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $ZipPath -CompressionLevel Optimal
        Write-Host "Created $ZipPath"
    } finally {
        Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
