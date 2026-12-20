; FANZI Installer Script — Inno Setup 6+
; Produces: FANZI-Setup-x64.exe
; Requires: Inno Setup 6.x (https://jrsoftware.org/isinfo.php)

#define MyAppName "FANZi by IONITY"
#ifndef MyAppVersion
#define MyAppVersion "7.3.1"
#endif
#define MyAppPublisher "Ionity Global (Pty) Ltd — www.ionity.co.za"
#define MyAppURL "https://www.ionity.co.za"
#define MyAppExeName "Fanzi.FanControl.exe"
#define MyAppDescription "AI Thermal Intelligence, Cooling Safety Guard & Universal RGB"

[Setup]
AppId={{A7E8F2C4-1B3D-4F6E-9A0C-2D5E8F1B3C7A}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
DefaultDirName={autopf}\FANZI
DefaultGroupName=FANZI
DisableWelcomePage=no
DisableDirPage=no
AllowNoIcons=yes
LicenseFile=..\docs\TERMS_AND_CONDITIONS.md
InfoBeforeFile=..\LICENSE
OutputDir=..\publish\installer
OutputBaseFilename=FANZI-Setup-{#MyAppVersion}-x64
SetupIconFile=..\src\Fanzi.FanControl\Assets\fanzi-icon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DisableProgramGroupPage=yes
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startup"; Description: "Start FANZI with Windows"; GroupDescription: "System Integration:"
Name: "quicklaunchicon"; Description: "Pin to taskbar"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "{#MyAppDescription}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; Comment: "{#MyAppDescription}"

[Registry]
; FANZI requires administrator rights, so Windows ignores HKCU\...\Run for it. Remove the
; v2.0 Run value on upgrade; startup is handled by an elevated scheduled task below.
Root: HKCU; Subkey: "SOFTWARE\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "{#MyAppName}"; Flags: deletevalue dontcreatekey

[Run]
; Upgrade with "Start FANZI with Windows" unticked: remove a startup task left by an earlier install.
Filename: "schtasks"; Parameters: "/Delete /F /TN ""FANZI"""; Flags: runhidden; Check: not WizardIsTaskSelected('startup')
Filename: "schtasks"; Parameters: "/Create /F /RL HIGHEST /SC ONLOGON /TN ""FANZI"" /TR ""'{app}\{#MyAppExeName}' --minimized"""; Flags: runhidden; Tasks: startup
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent runascurrentuser

[UninstallRun]
Filename: "schtasks"; Parameters: "/Delete /F /TN ""FANZI"""; Flags: runhidden; RunOnceId: "DeleteFanziStartupTask"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\FANZI"
Type: filesandordirs; Name: "{userappdata}\FANZI"
