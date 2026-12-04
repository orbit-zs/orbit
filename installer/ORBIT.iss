; Orbit Production Installer (Inno Setup 6)
; Installs User-Space UI + Background Privilege Helper Service (OrbitSvc)
; Cleanly upgrades existing installations and removes services on uninstall.

#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif

#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define MyAppName "ORBIT"
#define MyAppShortName "ORBIT"
#define MyAppPublisher "orbit-zs"
#define MyAppExeName "ORBIT.exe"
#define MyServiceExeName "ORBIT.Service.exe"
#define LegacyName "VpnZapretTray"
#define MyServiceName LegacyName + "Svc"

[Setup]
AppId={{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppShortName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir={#OutputDir}
OutputBaseFilename=ORBIT-Setup-{#MyAppVersion}-win-x64
SetupIconFile=..\app.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
PrivilegesRequired=admin
Uninstallable=ShouldCreateUninstaller
CreateUninstallRegKey=ShouldCreateUninstaller
SetupMutex=ORBIT.Setup.2
CloseApplications=yes
RestartApplications=no
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked; Check: not IsOrbitUpdate
Name: "autostart"; Description: "Запускать ORBIT при входе в Windows (без запроса UAC)"; GroupDescription: "Автозапуск:"; Check: not IsOrbitUpdate
Name: "preparezapret"; Description: "Загрузить и подготовить официальный Zapret (с проверкой SHA-256)"; GroupDescription: "Компоненты:"; Check: ShouldPrepareZapretTask

[Files]
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{tmp}"; DestName: "ORBIT-SetupUI.exe"; Flags: deleteafterinstall
Source: "{#PublishDir}\{#MyServiceExeName}"; DestDir: "{tmp}"; DestName: "ORBIT-SetupHelper.exe"; Flags: deleteafterinstall; AfterInstall: BackupApplication
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; DestName: "{#LegacyName}.exe"; Flags: ignoreversion; Check: CanInstallApplication and HasLegacyExecutable
Source: "{#PublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion; Check: CanInstallApplication
Source: "{#PublishDir}\{#MyServiceExeName}"; DestDir: "{app}"; Flags: ignoreversion; Check: CanInstallApplication; AfterInstall: PrepareHelperAndValidate

[InstallDelete]
; Remove documentation left by older packages; the license is embedded in both executables.
Type: files; Name: "{app}\README.md"; Check: not IsOrbitUpdate
Type: files; Name: "{app}\README.en.md"; Check: not IsOrbitUpdate
Type: files; Name: "{app}\ARCHITECTURE.md"; Check: not IsOrbitUpdate
Type: files; Name: "{app}\CHANGELOG.md"; Check: not IsOrbitUpdate
Type: files; Name: "{app}\LICENSE"; Check: not IsOrbitUpdate
Type: files; Name: "{app}\schemas\settings.schema.json"; Check: not IsOrbitUpdate
Type: dirifempty; Name: "{app}\schemas"; Check: not IsOrbitUpdate

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0; Check: ShouldCreateUninstaller and CanInstallApplication
Name: "{group}\Удалить {#MyAppShortName}"; Filename: "{uninstallexe}"; Check: ShouldCreateUninstaller and CanInstallApplication
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppExeName}"; IconIndex: 0; Tasks: desktopicon; Check: ShouldCreateUninstaller and CanInstallApplication

[Registry]
; Clean User-space autostart (zero UAC prompts since OrbitSvc handles privileged operations)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ORBIT"; ValueData: """{app}\{#MyAppExeName}"" --autostart"; Flags: uninsdeletevalue; Tasks: autostart; Check: not IsOrbitUpdate

[Run]
; Register and start OrbitSvc with automatic SCM failure recovery
; Launch User-Space UI as standard (non-elevated!) user after installation
Filename: "{app}\{#MyAppExeName}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser; Check: CanInstallApplication

[UninstallRun]
; Stop UI and cleanly uninstall background helper service
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM {#MyAppExeName}"; Flags: runhidden; RunOnceId: "StopUI"
Filename: "{app}\{#MyServiceExeName}"; Parameters: "--uninstall"; StatusMsg: "Удаление фоновой службы {#MyServiceName}..."; Flags: runhidden waituntilterminated; RunOnceId: "UninstallSvc"

[Code]
var
  UpdateFailed: Boolean;
  PreviousManagedRoot: String;
  PreviousDisplayVersion: String;
  HadCanonicalUI: Boolean;
  HadCanonicalHelper: Boolean;

function IsPortableUpdate: Boolean;
begin
  Result := ExpandConstant('{param:PORTABLEUPDATE|0}') = '1';
end;

function IsOrbitUpdate: Boolean;
begin
  Result := ExpandConstant('{param:ORBITUPDATE|0}') = '1';
end;

function ShouldCreateUninstaller: Boolean;
begin
  Result := not IsPortableUpdate;
end;

function ManagedRoot: String;
var
  Image: String;
  Candidate: String;
begin
  if PreviousManagedRoot <> '' then begin Result := PreviousManagedRoot; Exit; end;
  Result := ExpandConstant('{autopf}\ORBIT.Managed');
  if RegQueryStringValue(HKLM, 'SYSTEM\CurrentControlSet\Services\{#MyServiceName}', 'ImagePath', Image) then begin
    Candidate := ExtractFileDir(ExtractFileDir(RemoveQuotes(Image)));
    if (CompareText(Candidate, Result) = 0) or (CompareText(Candidate, ExpandConstant('{autopf}\{#LegacyName}.Managed')) = 0) then begin
      Result := Candidate; Exit;
    end;
  end;
  if not DirExists(Result) and DirExists(ExpandConstant('{autopf}\{#LegacyName}.Managed')) then
    Result := ExpandConstant('{autopf}\{#LegacyName}.Managed');
end;

function HasLegacyExecutable: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\{#LegacyName}.exe'));
end;

function ShouldPrepareZapretTask: Boolean;
begin
  Result := not IsOrbitUpdate and not FileExists(ManagedRoot + '\active-zapret.txt');
end;

function CanInstallApplication: Boolean;
begin
  Result := not UpdateFailed;
end;

function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if UpdateFailed then begin
    if PreviousDisplayVersion <> '' then
      RegWriteStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}_is1', 'DisplayVersion', PreviousDisplayVersion);
    Result := 1;
  end;
end;

procedure BackupApplication;
var
  ResultCode: Integer;
  Helper: String;
begin
  Helper := ExpandConstant('{tmp}\ORBIT-SetupHelper.exe');
  PreviousManagedRoot := ManagedRoot;
  HadCanonicalUI := FileExists(ExpandConstant('{app}\{#MyAppExeName}'));
  HadCanonicalHelper := FileExists(ExpandConstant('{app}\{#MyServiceExeName}'));
  RegQueryStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}_is1', 'DisplayVersion', PreviousDisplayVersion);
  if not Exec(Helper, '--backup-helper', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then begin
    UpdateFailed := True;
    Log('Could not back up the protected helper; installation cancelled.');
    Exit;
  end;
  if not Exec(Helper, '--backup-app "' + ExpandConstant('{app}') + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or ((ResultCode <> 0) and (ResultCode <> 2)) then begin
    UpdateFailed := True;
    Log('Could not back up the application; installation cancelled.');
  end;
end;

procedure RestorePreviousHelper;
var
  Previous: AnsiString;
  FileName: String;
  ResultCode: Integer;
begin
  if LoadStringFromFile(ManagedRoot + '\update-previous-helper.txt', Previous) then begin
    FileName := Trim(String(Previous));
    if (FileName <> '') and (ExtractFileName(FileName) = FileName) and (Pos('helper-backup-', FileName) = 1) then
      Exec(ManagedRoot + '\' + FileName, '--install', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  end;
end;

procedure PrepareHelperAndValidate;
var
  ResultCode: Integer;
  Arguments: String;
  Helper: String;
  InstalledDirectory: String;
  Startup: String;
begin
  Helper := ExpandConstant('{tmp}\ORBIT-SetupHelper.exe');
  Arguments := '--install';
  if ShouldPrepareZapretTask and WizardIsTaskSelected('preparezapret') then
    Arguments := '--prepare-zapret';
  try
    if not Exec(Helper, Arguments, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      RaiseException('Не удалось обновить службу ORBIT.');
#ifdef UpdateSmokeFailCheck
    RaiseException('Simulated update verification failure.');
#endif
    if IsOrbitUpdate then begin
      if not Exec(ExpandConstant('{tmp}\ORBIT-SetupUI.exe'), '--check-install', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
        RaiseException('Новая версия ORBIT не прошла проверку запуска и связи со службой.');
    end;
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#LegacyName}', Startup) then begin
      if Pos(Lowercase(ExpandConstant('{app}\{#LegacyName}.exe')), Lowercase(Startup)) > 0 then begin
        StringChangeEx(Startup, '{#LegacyName}.exe', '{#MyAppExeName}', True);
        RegWriteStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'ORBIT', Startup);
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', '{#LegacyName}');
      end;
    end;
    if IsOrbitUpdate and not IsPortableUpdate then begin
      if RegQueryStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}_is1', 'InstallLocation', InstalledDirectory) and
        (CompareText(RemoveBackslashUnlessRoot(InstalledDirectory), RemoveBackslashUnlessRoot(ExpandConstant('{app}'))) = 0) then
        RegWriteStringValue(HKLM, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7F9C4C12-9B2E-4A6D-A4D1-2B9E8C0E7A20}_is1', 'DisplayVersion', '{#MyAppVersion}');
    end;
  except
    UpdateFailed := True;
    Log('Update validation failed: ' + GetExceptionMessage);
    if not Exec(Helper, '--restore-app "' + ManagedRoot + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      Log('Application rollback failed; see the update worker result and backup.');
    RestorePreviousHelper;
    if not HadCanonicalUI then DeleteFile(ExpandConstant('{app}\{#MyAppExeName}'));
    if not HadCanonicalHelper then DeleteFile(ExpandConstant('{app}\{#MyServiceExeName}'));
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#LegacyName}.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

end;
