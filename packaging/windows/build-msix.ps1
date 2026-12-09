<#
.SYNOPSIS
  Packs the store (limited) edition as an unsigned MSIX for the Microsoft Store (the Store signs it). docs/limited-edition.md
.DESCRIPTION
  SourceDir must hold a limited publish: dotnet publish src/Rigvet.App -c Release -r win-x64 -p:RigvetEdition=Limited -o <dir>.
  Stages rigvet.exe, the licence files and installed.txt (settings in %APPDATA%\rigvet), renders the logos from
  packaging/icon/rigvet-256.png, fills in msix/AppxManifest.xml and runs MakeAppx (Windows SDK, or the pinned build tools
  from nuget.org, see sdk-tools.ps1).
  Identity values must match Partner Center; the defaults are placeholders that build and install but can't be uploaded.
.EXAMPLE
  pwsh packaging/windows/build-msix.ps1 -Version 0.4.2 -SourceDir artifacts/win-x64-limited -OutputDir artifacts/msix
#>
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $SourceDir,
    [Parameter(Mandatory)] [string] $OutputDir,
    [string] $IdentityName = 'Rigvet.Rigvet',
    [string] $Publisher = 'CN=Rigvet',
    [string] $PublisherDisplayName = 'Michael Kochetov'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sdk-tools.ps1')

function ConvertTo-XmlText([string] $text) { [Security.SecurityElement]::Escape($text) }

# MSIX versions are four numbers and the Store wants the last one to be 0. Pre-release suffixes are dropped.
$numeric = ($Version -split '-')[0]
if ($numeric -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like X.Y.Z (got '$Version')." }
$msixVersion = "$numeric.0"

$source = (Resolve-Path $SourceDir).Path
$exePath = Join-Path $source 'rigvet.exe'
if (-not (Test-Path $exePath)) { throw "No rigvet.exe in $source." }

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$output = (Resolve-Path $OutputDir).Path
$stage = Join-Path ([IO.Path]::GetTempPath()) "rigvet-msix-stage-$PID"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $stage 'Assets') | Out-Null

try {
    Copy-Item $exePath $stage
    Copy-Item (Join-Path $repo 'LICENSE') (Join-Path $stage 'LICENSE.txt')
    Copy-Item (Join-Path $repo 'THIRD_PARTY.md') $stage
    # Same marker as the installer: settings and history go to %APPDATA%\rigvet, never next to the exe.
    Copy-Item (Join-Path $PSScriptRoot 'installed.txt') $stage

    # Logos from the 256 px icon (same design as the app icon and the website favicon).
    Add-Type -AssemblyName System.Drawing
    $icon = [Drawing.Image]::FromFile((Join-Path $repo 'packaging\icon\rigvet-256.png'))
    try {
        foreach ($logo in @(@('Square44x44Logo.png', 44), @('Square150x150Logo.png', 150), @('StoreLogo.png', 50))) {
            $size = $logo[1]
            $bitmap = New-Object Drawing.Bitmap $size, $size
            $g = [Drawing.Graphics]::FromImage($bitmap)
            $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.Clear([Drawing.Color]::Transparent)
            $g.DrawImage($icon, 0, 0, $size, $size)
            $g.Dispose()
            $bitmap.Save((Join-Path $stage "Assets\$($logo[0])"), [Drawing.Imaging.ImageFormat]::Png)
            $bitmap.Dispose()
        }
    }
    finally { $icon.Dispose() }

    $manifest = Get-Content (Join-Path $PSScriptRoot 'msix\AppxManifest.xml') -Raw
    $manifest = $manifest.Replace('{{IdentityName}}', (ConvertTo-XmlText $IdentityName)).
        Replace('{{Publisher}}', (ConvertTo-XmlText $Publisher)).
        Replace('{{PublisherDisplayName}}', (ConvertTo-XmlText $PublisherDisplayName)).
        Replace('{{Version}}', $msixVersion)
    if ($manifest -match '\{\{') { throw 'Unfilled placeholder in AppxManifest.xml.' }
    Set-Content (Join-Path $stage 'AppxManifest.xml') $manifest -Encoding utf8

    $msix = Join-Path $output "rigvet-$Version-win-x64-store.msix"
    $makeappx = Get-SdkTool makeappx.exe
    & $makeappx pack /o /d $stage /p $msix
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed with exit code $LASTEXITCODE" }
    Write-Host "Built $msix (MSIX version $msixVersion, identity $IdentityName, unsigned: the Store signs it)"
}
finally {
    Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
}
