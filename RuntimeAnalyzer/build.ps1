[CmdletBinding()]
param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

Write-Host "=======================================================" -ForegroundColor Cyan
Write-Host " Building Runtime Analyzer Extension ($Configuration)" -ForegroundColor Cyan
Write-Host "=======================================================" -ForegroundColor Cyan

$projectFile = Join-Path $PSScriptRoot "RuntimeAnalyzer.csproj"
$distDir = Join-Path $PSScriptRoot "dist"

if (!(Test-Path $distDir)) {
    New-Item -ItemType Directory -Path $distDir -Force | Out-Null
}

Write-Host "Running dotnet build..." -ForegroundColor Yellow
& dotnet build $projectFile -c $Configuration -p:DeployExtension=false

if ($LASTEXITCODE -ne 0) {
    Write-Error "Build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

$vsixOutput = Join-Path $distDir "RuntimeAnalyzer.vsix"
if (Test-Path $vsixOutput) {
    $item = Get-Item $vsixOutput
    $sizeKb = [math]::Round($item.Length / 1KB, 2)
    Write-Host "`n=======================================================" -ForegroundColor Green
    Write-Host " SUCCESS: VSIX packaged successfully!" -ForegroundColor Green
    Write-Host " Output: $($item.FullName)" -ForegroundColor White
    Write-Host " Size:   $sizeKb KB" -ForegroundColor White
    Write-Host " You can double-click this file to install into Visual Studio." -ForegroundColor Cyan
    Write-Host "=======================================================" -ForegroundColor Green
} else {
    Write-Warning "VSIX was built but not found in $distDir. Checking bin/$Configuration/net48..."
    $fallback = Join-Path $PSScriptRoot "bin\$Configuration\net48\RuntimeAnalyzer.vsix"
    if (Test-Path $fallback) {
        Copy-Item $fallback -Destination $vsixOutput -Force
        Write-Host "Copied to: $vsixOutput" -ForegroundColor Green
    }
}
