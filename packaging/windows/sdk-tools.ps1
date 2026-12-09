<#
.SYNOPSIS
  Dot-source to get Get-SdkTool: finds a Windows SDK tool (makeappx.exe, signtool.exe), x64.
.DESCRIPTION
  Uses an installed Windows SDK when there is one (CI runners have it). Otherwise downloads the pinned
  Microsoft.Windows.SDK.BuildTools package from nuget.org once into %TEMP%, and checks that the tool is signed by Microsoft
  before returning it. Works in Windows PowerShell 5.1 and PowerShell 7.
#>

$script:RigvetBuildToolsVersion = '10.0.28000.3231'

function Get-SdkTool([Parameter(Mandatory)] [string] $Name) {
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    if (Test-Path $kits) {
        $sdk = Get-ChildItem $kits -Directory -Filter '10.*' | Sort-Object { [version]$_.Name } -Descending |
            ForEach-Object { Join-Path $_.FullName "x64\$Name" } | Where-Object { Test-Path $_ } | Select-Object -First 1
        if ($sdk) { return $sdk }
    }

    $version = $script:RigvetBuildToolsVersion
    $cache = Join-Path ([IO.Path]::GetTempPath()) "rigvet-sdk-buildtools-$version"
    $exe = Get-ChildItem $cache -Recurse -Filter $Name -ErrorAction SilentlyContinue | Where-Object { $_.Directory.Name -eq 'x64' } | Select-Object -First 1
    if (-not $exe) {
        Write-Host "Windows SDK not found; downloading Microsoft.Windows.SDK.BuildTools $version from nuget.org"
        New-Item -ItemType Directory -Force $cache | Out-Null
        $zip = Join-Path $cache 'buildtools.zip'
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/microsoft.windows.sdk.buildtools/$version/microsoft.windows.sdk.buildtools.$version.nupkg" -OutFile $zip -UseBasicParsing
        Expand-Archive $zip -DestinationPath $cache -Force
        $exe = Get-ChildItem $cache -Recurse -Filter $Name | Where-Object { $_.Directory.Name -eq 'x64' } | Select-Object -First 1
        if (-not $exe) { throw "$Name not found in Microsoft.Windows.SDK.BuildTools $version." }
    }

    $sig = Get-AuthenticodeSignature $exe.FullName
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "$Name is not signed by Microsoft ($($sig.Status)): $($exe.FullName)"
    }
    return $exe.FullName
}
