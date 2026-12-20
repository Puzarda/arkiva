; Arkiva installer (Inno Setup 6)
#define AppName "Arkiva"
#define AppVersion "1.0.0"
#define AppExe "Arkiva.exe"

[Setup]
AppId={{6B7C2E4A-3F1D-4C8E-9A51-2D7E0B9F4A11}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Arkiva
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; Per-user install by default (no admin); the user may choose "for all users" in the dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=Arkiva-Setup-{#AppVersion}
SetupIconFile=..\src\Arkiva\Assets\arkiva.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/ultra64
SolidCompression=yes
LZMANumBlockThreads=8
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes
LicenseFile=License.txt
MinVersion=10.0.17763

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "assoc"; Description: "Открывать архивы (7z, rar, tar, gz, xz и др.) в Arkiva по умолчанию"; GroupDescription: "Интеграция с Windows:"
Name: "contextmenu"; Description: "Пункты в контекстном меню Проводника и «Отправить»"; GroupDescription: "Интеграция с Windows:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "License.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autoprograms}\{#AppName} — интеграция с Windows"; Filename: "{app}\{#AppExe}"; Parameters: "--settings"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
; Registration is per user (HKCU); runasoriginaluser keeps it on the right account when installed elevated.
Filename: "{app}\{#AppExe}"; Parameters: "--register {code:RegisterArgs}"; Flags: runasoriginaluser waituntilterminated; StatusMsg: "Интеграция с Проводником…"
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "ArkivaUnregister"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\Temp\Arkiva"

[Registry]
; Settings the app reads on first --register (whether to install menus / associations).
Root: HKCU; Subkey: "Software\Arkiva"; ValueType: dword; ValueName: "ContextMenu"; ValueData: "1"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Arkiva"; ValueType: dword; ValueName: "ContextMenu"; ValueData: "0"; Tasks: not contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Arkiva"; ValueType: dword; ValueName: "SendTo"; ValueData: "1"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Arkiva"; ValueType: dword; ValueName: "SendTo"; ValueData: "0"; Tasks: not contextmenu

[Code]
function RegisterArgs(Param: String): String;
begin
  if WizardIsTaskSelected('assoc') then Result := '--default' else Result := '';
end;
