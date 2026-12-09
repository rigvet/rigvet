<#
.SYNOPSIS
  Builds the Inno Setup installer from a published rigvet.exe. Used by ci.yml and release.yml, and runnable locally.
.EXAMPLE
  pwsh packaging/windows/build-installer.ps1 -Version 0.4.1 -SourceDir artifacts/win-x64 -OutputDir artifacts/installer
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $SourceDir,
    [Parameter(Mandatory)] [string] $OutputDir
)

$ErrorActionPreference = 'Stop'

$candidates = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    if (-not $env:CI) { throw "Inno Setup 6 not found. Install it from https://jrsoftware.org/isdl.php" }
    choco install innosetup -y --no-progress
    if ($LASTEXITCODE -ne 0) { throw "choco install innosetup failed with exit code $LASTEXITCODE" }
    $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
}

$source = (Resolve-Path $SourceDir).Path
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$output = (Resolve-Path $OutputDir).Path
$numeric = ($Version -split '-')[0]
$script = Join-Path $PSScriptRoot 'rigvet.iss'

& $iscc /Q "/DAppVersion=$Version" "/DNumericVersion=$numeric" "/DSourceDir=$source" "/DOutputDir=$output" $script
if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }

$setup = Join-Path $output "rigvet-$Version-win-x64-setup.exe"
if (-not (Test-Path $setup)) { throw "Expected $setup" }
Write-Host "Built $setup"
