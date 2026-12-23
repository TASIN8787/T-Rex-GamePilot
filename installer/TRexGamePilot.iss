; T-Rex GamePilot — Standard Windows 11 x64 Setup Wizard Script (Inno Setup 6)
; Standard-user per-user installer (PrivilegesRequired=lowest — zero Administrator elevation required).

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0-rc.1"
#endif

#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

#ifndef OutputDirPath
  #define OutputDirPath "..\artifacts\release"
#endif

[Setup]
AppId={{D9C6A4A2-7C8B-4E1E-9C39-51F5D6E3B71A}
AppName=T-Rex GamePilot
AppVersion={#MyAppVersion}
AppVerName=T-Rex GamePilot {#MyAppVersion}
AppPublisher=T-Rex GamePilot Contributors
AppPublisherURL=https://github.com/TASIN8787/T-Rex-GamePilot
AppSupportURL=https://github.com/TASIN8787/T-Rex-GamePilot/issues
AppUpdatesURL=https://github.com/TASIN8787/T-Rex-GamePilot/releases
DefaultDirName={localappdata}\Programs\TRexGamePilot
DefaultGroupName=T-Rex GamePilot
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\src\TRex.GamePilot.App\Assets\TRexAppIcon.ico
UninstallDisplayIcon={app}\TRex.GamePilot.App.exe
UninstallDisplayName=T-Rex GamePilot
OutputDir={#OutputDirPath}
OutputBaseFilename=TRexGamePilot-Setup-{#MyAppVersion}-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
VersionInfoVersion=1.0.0.0
VersionInfoProductName=T-Rex GamePilot
VersionInfoProductVersion=1.0.0.0
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoDescription=T-Rex GamePilot Setup (Windows 11 x64)
VersionInfoCopyright=Copyright (c) 2026 T-Rex GamePilot Contributors

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\T-Rex GamePilot"; Filename: "{app}\TRex.GamePilot.App.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\TRexAppIcon.ico"; Comment: "Free, local-first Windows 11 gaming PC control centre"
Name: "{autodesktop}\T-Rex GamePilot"; Filename: "{app}\TRex.GamePilot.App.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\TRexAppIcon.ico"; Comment: "Free, local-first Windows 11 gaming PC control centre"; Tasks: desktopicon

[Run]
Filename: "{app}\TRex.GamePilot.App.exe"; Description: "{cm:LaunchProgram,T-Rex GamePilot}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: string;
begin
  if CurUninstallStep = usUninstall then
  begin
    // Remove opt-in HKCU Windows startup registration if the user enabled it.
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'TRexGamePilot');
  end
  else if CurUninstallStep = usPostUninstall then
  begin
    // Preserve %LOCALAPPDATA%\TRexGamePilot by default; ask interactively if user wants full removal.
    DataDir := ExpandConstant('{localappdata}\TRexGamePilot');
    if (not UninstallSilent) and DirExists(DataDir) then
    begin
      if MsgBox(
           'Do you also want to delete your local T-Rex GamePilot user data (SQLite database, game profiles, performance sessions, logs, and backups)?' + #13#10 + #13#10 +
           'Location: ' + DataDir + #13#10 + #13#10 +
           'Choose No to preserve your settings and profiles for future installs.',
           mbConfirmation,
           MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;
