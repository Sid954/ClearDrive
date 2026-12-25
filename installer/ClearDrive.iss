; ClearDrive installer (Inno Setup 6).
;
; Per-user install: no administrator prompt. Installs to %LocalAppData%\Programs\ClearDrive,
; creates a Start Menu folder, and optionally a desktop shortcut, a PATH entry (so
; "ClearDrive" works in any terminal) and tray autostart. Uninstalling removes every one of
; those again; settings, history and installer-cache backups in %LocalAppData%\ClearDrive stay.
;
; Build from the repo root with packaging\package.ps1, or directly:
;   ISCC.exe /DMyAppVersion=1.0.0 /DMySourceExe=..\dist\ClearDrive.exe installer\ClearDrive.iss

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif
#ifndef MySourceExe
  #define MySourceExe "..\dist\ClearDrive.exe"
#endif

#define MyAppName "ClearDrive"
#define MyAppPublisher "ClearDrive"
#define MyAppExeName "ClearDrive.exe"
#define MyAppUrl "https://github.com/Sid954/ClearDrive"
; Stable identity so upgrades replace the same install. Do not change between versions.
#define MyAppId "{{B6F4B0E2-7C5A-4D3B-9E61-2F8A9C0D4E55}"
#define MyRunSubKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppUrl}
AppSupportURL={#MyAppUrl}
AppUpdatesURL={#MyAppUrl}/releases
AppComments=Free up space on your C: drive - with an explanation for every category.
VersionInfoVersion={#MyAppVersion}.0
VersionInfoDescription={#MyAppName} Setup
; Per-user only: no elevation, no UAC prompt, default folder %LocalAppData%\Programs\ClearDrive.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\release
OutputBaseFilename=ClearDrive-Setup-{#MyAppVersion}
SetupIconFile=..\src\ClearDrive.App\Assets\ClearDrive.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: checkedonce
Name: "addtopath"; Description: "Add ClearDrive to &PATH (type ""ClearDrive"" in any terminal)"; GroupDescription: "Windows integration:"; Flags: checkedonce
Name: "autostart"; Description: "Start ClearDrive in the &tray when Windows starts (low-space reminders)"; GroupDescription: "Windows integration:"; Flags: checkedonce

[Files]
Source: "{#MySourceExe}"; DestDir: "{app}"; DestName: "{#MyAppExeName}"; Flags: ignoreversion

[Icons]
; Same paths the app's Settings page uses: Programs\ClearDrive\ClearDrive.lnk and Desktop\ClearDrive.lnk.
Name: "{autoprograms}\{#MyAppName}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "ClearDrive"
Name: "{autoprograms}\{#MyAppName}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Comment: "ClearDrive"; Tasks: desktopicon

[Registry]
; Marker read by ClearDrive itself to tell an installed copy from a portable one.
Root: HKCU; Subkey: "Software\ClearDrive"; ValueType: string; ValueName: "InstallLocation"; ValueData: "{app}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\ClearDrive"; ValueType: string; ValueName: "Version"; ValueData: "{#MyAppVersion}"; Flags: uninsdeletekey
; Tray autostart: the same HKCU Run value Settings shows as "Start with Windows".
Root: HKCU; Subkey: "{#MyRunSubKey}"; ValueType: string; ValueName: "ClearDrive"; ValueData: """{app}\{#MyAppExeName}"" --tray"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
; PATH is managed by ClearDrive itself so add/remove use exactly the same code from Settings.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--integrate path"; Tasks: addtopath; Flags: runhidden waituntilterminated; StatusMsg: "Adding ClearDrive to PATH..."
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
; Removes the Run value, the PATH entry and ClearDrive's shortcuts (desktop, Start Menu) — no admin needed.
Filename: "{app}\{#MyAppExeName}"; Parameters: "--unintegrate all"; Flags: runhidden waituntilterminated; RunOnceId: "ClearDriveUnintegrate"

[Code]
function TrimTrailingSlash(const S: string): string;
begin
  Result := S;
  while (Length(Result) > 3) and (Result[Length(Result)] = '\') do
    Delete(Result, Length(Result), 1);
end;

{ Fallback cleanup in case ClearDrive.exe was deleted before the user uninstalled. Mirrors
  Integration.SetUserPath: drop only our own folder, keep the rest of the value untouched. }
procedure RemoveUserPathEntry(const Dir: string);
var
  Raw, Rest, Part, Kept: string;
  P: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', Raw) then Exit;
  Rest := Raw;
  Kept := '';
  while Rest <> '' do
  begin
    P := Pos(';', Rest);
    if P = 0 then
    begin
      Part := Rest;
      Rest := '';
    end
    else
    begin
      Part := Copy(Rest, 1, P - 1);
      Rest := Copy(Rest, P + 1, MaxInt);
    end;
    Part := Trim(Part);
    if (Part <> '') and (CompareText(TrimTrailingSlash(Part), TrimTrailingSlash(Dir)) <> 0) then
    begin
      if Kept <> '' then Kept := Kept + ';';
      Kept := Kept + Part;
    end;
  end;
  if Kept <> Raw then
  begin
    if Kept = '' then
      RegDeleteValue(HKCU, 'Environment', 'Path')
    else
      RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Kept);
  end;
end;

procedure RemoveOwnAutoStart(const Dir: string);
var
  Cmd: string;
begin
  if RegQueryStringValue(HKCU, '{#MyRunSubKey}', 'ClearDrive', Cmd) then
    if Pos(LowerCase(TrimTrailingSlash(Dir)), LowerCase(Cmd)) > 0 then
      RegDeleteValue(HKCU, '{#MyRunSubKey}', 'ClearDrive');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RemoveUserPathEntry(ExpandConstant('{app}'));
    RemoveOwnAutoStart(ExpandConstant('{app}'));
  end;
end;
