; Inno Setup 6 script for the Rigvet Windows installer.
;
; Build (after `dotnet publish src/Rigvet.App -c Release -r win-x64 -o artifacts/win-x64`):
;   pwsh packaging/windows/build-installer.ps1 -Version 0.4.2 -SourceDir artifacts/win-x64 -OutputDir artifacts/installer
;   (or ISCC.exe /DAppVersion=0.4.2 /DSourceDir=..\..\artifacts\win-x64 /DOutputDir=..\..\artifacts\installer packaging\windows\rigvet.iss)
; Paths are relative to this script. Output: rigvet-<version>-win-x64-setup.exe

#ifndef AppVersion
  #error Pass the version: /DAppVersion=X.Y.Z
#endif
; Numeric X.Y.Z for the Windows file version (AppVersion may carry a pre-release suffix such as -beta.1).
#ifndef NumericVersion
  #define NumericVersion AppVersion
#endif
#ifndef SourceDir
  #define SourceDir "..\..\artifacts\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\artifacts\installer"
#endif

#define AppName "Rigvet"
#define AppFullName "Rigvet - vet your PC"
#define AppPublisher "Michael Kochetov"
#define AppUrl "https://github.com/rigvet/rigvet"
#define AppExe "rigvet.exe"

[Setup]
; Never change AppId: Windows uses it to recognise upgrades and the uninstaller.
AppId={{7427FDBF-2E9D-45F6-BA6B-24A445CC5175}
AppName={#AppFullName}
AppVersion={#AppVersion}
AppVerName={#AppFullName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
AppCopyright=Copyright (c) 2026 {#AppPublisher}
VersionInfoVersion={#NumericVersion}
VersionInfoProductVersion={#NumericVersion}
VersionInfoDescription={#AppFullName} Setup
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
LicenseFile=..\..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=rigvet-{#AppVersion}-win-x64-setup
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppFullName}
SetupIconFile=..\..\src\Rigvet.App\Assets\rigvet.ico
; The app runs as a normal user, so install per-user by default (no UAC); "all users" is offered as an option.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "..\..\THIRD_PARTY.md"; DestDir: "{app}"; DestName: "THIRD_PARTY.md"; Flags: ignoreversion
; Tells the app it is installed, so settings go to %APPDATA%\rigvet instead of next to the exe.
Source: "installed.txt"; DestDir: "{app}"; Flags: ignoreversion

; Up to 0.3.x the app was called aiodk. An upgrade (same AppId) installs into the previous folder, so remove the old
; exe and shortcuts there; settings are migrated by the app itself (LegacyDataMigration).
[InstallDelete]
Type: files; Name: "{app}\aiodk.exe"
Type: files; Name: "{autoprograms}\aiodk.lnk"
Type: files; Name: "{autodesktop}\aiodk.lnk"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "{#AppFullName}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; In-app update (Rigvet runs this setup with /SILENT after verifying its SHA-256, then exits): start Rigvet again.
; Only silent per-user installs, so admin/system-wide silent deployments never launch the app. /NOLAUNCH turns it off
; for installs that must not start the app (Microsoft Store, test-silent-install.ps1); older updaters don't pass it.
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: WizardSilent and not IsAdminInstallMode and not NoLaunchRequested

[Code]
function NoLaunchRequested: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/NOLAUNCH') = 0 then
    begin
      Result := True;
      Exit;
    end;
end;
