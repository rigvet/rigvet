<#
.SYNOPSIS
  Installs the store MSIX, runs its self-test, and removes it again. Needs administrator rights (CI runners have them).
.DESCRIPTION
  The release MSIX is unsigned (the Store signs it), and Windows only installs signed packages. So this signs a copy with a
  throwaway self-signed certificate (subject = the package publisher), trusts it in LocalMachine\TrustedPeople, installs the
  copy, checks the payload, runs the packaged rigvet.exe --self-test (must print "edition: Limited" and pass), then
  uninstalls and removes the certificate. The MSIX that gets published is never touched.
  Refuses to run where a package with the same identity is already installed. Runs in Windows PowerShell 5.1 (Appx module).
.EXAMPLE
  powershell -File packaging/windows/test-msix.ps1 -Msix artifacts/msix/rigvet-0.4.2-win-x64-store.msix
#>
param(
    [Parameter(Mandatory)] [string] $Msix,
    [string] $Publisher = 'CN=Rigvet'
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'sdk-tools.ps1')

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'test-msix.ps1 needs administrator rights (to trust its throwaway certificate). CI runs it.'
}

$source = (Resolve-Path $Msix).Path
$work = Join-Path ([IO.Path]::GetTempPath()) "rigvet-msix-test-$PID"
New-Item -ItemType Directory -Force $work | Out-Null
$signed = Join-Path $work (Split-Path $source -Leaf)
Copy-Item $source $signed

# The identity name, read from the package itself.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($signed)
try {
    $reader = New-Object IO.StreamReader ($zip.GetEntry('AppxManifest.xml').Open())
    [xml]$manifest = $reader.ReadToEnd()
    $reader.Dispose()
}
finally { $zip.Dispose() }
$identity = $manifest.Package.Identity.Name
if ($manifest.Package.Identity.Publisher -ne $Publisher) {
    throw "Package publisher '$($manifest.Package.Identity.Publisher)' is not '$Publisher'; pass -Publisher."
}
if (Get-AppxPackage -Name $identity) { throw "A package named $identity is already installed; this test does not touch it." }

$cert = $null
$trusted = $null
$installed = $null
try {
    $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $Publisher -CertStoreLocation Cert:\CurrentUser\My `
        -KeyUsage DigitalSignature -FriendlyName 'Rigvet MSIX test (temporary)' -NotAfter (Get-Date).AddDays(1) `
        -TextExtension @('2.5.29.19={text}')
    $cer = Join-Path $work 'test.cer'
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null
    $trusted = Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople

    $signtool = Get-SdkTool signtool.exe
    & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /s My $signed
    if ($LASTEXITCODE -ne 0) { throw "signtool failed with exit code $LASTEXITCODE" }

    Add-AppxPackage -Path $signed
    $installed = Get-AppxPackage -Name $identity
    if (-not $installed) { throw 'The package did not install.' }
    Write-Host "Installed $($installed.PackageFullName) to $($installed.InstallLocation)"

    foreach ($file in 'rigvet.exe', 'installed.txt', 'LICENSE.txt', 'Assets\Square44x44Logo.png', 'Assets\Square150x150Logo.png', 'Assets\StoreLogo.png') {
        if (-not (Test-Path (Join-Path $installed.InstallLocation $file))) { throw "The package has no $file." }
    }

    $report = Join-Path $work 'self-test.txt'
    $p = Start-Process (Join-Path $installed.InstallLocation 'rigvet.exe') -ArgumentList '--self-test', "`"$report`"" -Wait -PassThru
    if (Test-Path $report) { Get-Content $report | Write-Host }
    if ($p.ExitCode -ne 0) { throw "The packaged self-test failed (exit code $($p.ExitCode))." }
    if (-not (Select-String -Path $report -SimpleMatch 'edition: Limited' -Quiet)) { throw 'The package does not contain the limited edition.' }
    Write-Host 'MSIX installs, contains the limited edition and passes its self-test.'
}
finally {
    if ($installed) { Remove-AppxPackage -Package $installed.PackageFullName }
    if ($trusted) { Remove-Item "Cert:\LocalMachine\TrustedPeople\$($trusted.Thumbprint)" -ErrorAction SilentlyContinue }
    if ($cert) { Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

if (Get-AppxPackage -Name $identity) { throw 'The package was not removed.' }
