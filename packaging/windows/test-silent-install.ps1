<#
.SYNOPSIS
  Installs the setup silently for the current user, checks the result, and uninstalls it again.

.DESCRIPTION
  This is what the Microsoft Store does with an EXE installer, so it doubles as the Store readiness check
  (see packaging/windows/STORE.md): the install must need no UI, no admin rights and no network, must not start the app,
  and must register an uninstaller that also works silently. Refuses to run where Rigvet is already installed, so it never
  touches a real installation. Used by ci.yml and release.yml.
.EXAMPLE
  pwsh packaging/windows/test-silent-install.ps1 -Installer artifacts/installer/rigvet-0.4.1-win-x64-setup.exe -Version 0.4.1
#>
param(
    [Parameter(Mandatory)] [string] $Installer,
    [Parameter(Mandatory)] [string] $Version
)

$ErrorActionPreference = 'Stop'

# The same switches go into Partner Center as the installer's silent parameters (STORE.md).
$silentArgs = @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/NOLAUNCH', '/CURRENTUSER')

$appDir = Join-Path $env:LOCALAPPDATA 'Programs\Rigvet'
# Inno Setup's uninstall key: AppId (without the leading brace escape) + "_is1". Must match rigvet.iss.
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7427FDBF-2E9D-45F6-BA6B-24A445CC5175}_is1'

if ((Test-Path $uninstallKey) -or (Test-Path (Join-Path $appDir 'rigvet.exe'))) {
    throw "Rigvet is already installed for this user ($appDir). Uninstall it first; this test does not touch real installations."
}
if (Get-Process rigvet -ErrorAction SilentlyContinue) {
    throw 'rigvet.exe is running. Close it first.'
}

$installer = (Resolve-Path $Installer).Path
$log = Join-Path ([IO.Path]::GetTempPath()) "rigvet-silent-install-$PID.log"

function Assert-That([bool] $condition, [string] $message) {
    if (-not $condition) {
        if (Test-Path $log) { Get-Content $log | Select-Object -Last 40 | Write-Host }
        throw $message
    }
}

Write-Host "Installing: $installer $($silentArgs -join ' ')"
$p = Start-Process $installer -ArgumentList ($silentArgs + "/LOG=`"$log`"") -Wait -PassThru
Assert-That ($p.ExitCode -eq 0) "Silent install failed with exit code $($p.ExitCode)."

try {
    Assert-That (Test-Path (Join-Path $appDir 'rigvet.exe')) "rigvet.exe was not installed to $appDir."
    Assert-That (Test-Path (Join-Path $appDir 'installed.txt')) 'installed.txt is missing (the app would keep settings next to the exe).'
    Assert-That (Test-Path $uninstallKey) 'No Apps & features entry was registered.'
    $entry = Get-ItemProperty $uninstallKey
    Assert-That ($entry.DisplayVersion -eq $Version) "Apps & features shows version '$($entry.DisplayVersion)', expected '$Version'."

    # A Store install must not start the app; give a wrongly started process a moment to show up.
    Start-Sleep -Seconds 3
    $running = Get-Process rigvet -ErrorAction SilentlyContinue
    if ($running) { $running | Stop-Process -Force }
    Assert-That (-not $running) 'The silent install started Rigvet; /NOLAUNCH must prevent that.'
    Write-Host "Installed $Version silently to $appDir, registered, app not started."
}
finally {
    $uninstaller = Join-Path $appDir 'unins000.exe'
    if (Test-Path $uninstaller) {
        Start-Process $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait | Out-Null
        # The uninstaller hands over to a copy of itself in %TEMP% and returns early; wait for the files to go.
        $deadline = (Get-Date).AddSeconds(60)
        while ((Test-Path (Join-Path $appDir 'rigvet.exe')) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }
    }
}

Assert-That (-not (Test-Path (Join-Path $appDir 'rigvet.exe'))) 'Silent uninstall left rigvet.exe behind.'
Assert-That (-not (Test-Path $uninstallKey)) 'Silent uninstall left the Apps & features entry behind.'
Write-Host 'Silent uninstall removed the app and its Apps & features entry.'
