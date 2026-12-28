; Built by build.ps1. With /DChangedFiles=<list> it becomes the small update, which holds only the files in that list.
; The app downloads it with "Update now", after checking that every other file is already there.
#ifndef AppVersion
  #define AppVersion "1.2.1"
#endif

[Setup]
AppId={{6B0C1D52-8E57-4B0B-9C39-6D5B7C1C1F0A}
AppName=WattCost
AppVersion={#AppVersion}
AppPublisher=Mostafa Qaddora
AppCopyright=Copyright (c) 2026 Mostafa Qaddora
DefaultDirName={autopf}\WattCost
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\artifacts\installer
#ifdef ChangedFiles
OutputBaseFilename=WattCost-{#AppVersion}-update
#else
OutputBaseFilename=WattCost-{#AppVersion}-setup
#endif
SetupIconFile=..\src\WattCost.App\Assets\WattCost.ico
UninstallDisplayIcon={app}\app\WattCost.exe
UninstallDisplayName=WattCost
; Only the start-with-Windows entry of the person who installs it, which is removed again on uninstall.
UsedUserAreasWarning=no
LicenseFile=..\LICENSE
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[CustomMessages]
en.Driver=Installing the PawnIO sensor driver...
ar.Driver=جارٍ تثبيت تعريف الحساسات PawnIO...
en.Service=Starting the measuring service...
ar.Service=جارٍ تشغيل خدمة القياس...
en.OnlyFromApp=This file is only for the Update now button in WattCost. To install WattCost yourself, download the setup file.
ar.OnlyFromApp=هذا الملف مخصص لزر "تحديث الآن" في WattCost فقط. لتثبيت WattCost بنفسك، نزّل ملف setup.
en.KeepData=Keep your recorded electricity use? Choose No to delete it permanently.
ar.KeepData=هل تريد الاحتفاظ بسجل استهلاك الكهرباء؟ اختر "لا" لحذفه نهائيًا.

[Files]
Source: "..\LICENSE"; DestDir: "{app}"
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"
#ifdef ChangedFiles
#include ChangedFiles
#else
Source: "..\artifacts\publish\app\*"; DestDir: "{app}\app"; Flags: recursesubdirs ignoreversion
Source: "..\artifacts\publish\service\*"; DestDir: "{app}\service"; Flags: recursesubdirs ignoreversion
Source: "..\artifacts\PawnIO_setup.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedsDriver
#endif

[Icons]
Name: "{autoprograms}\WattCost"; Filename: "{app}\app\WattCost.exe"

[Run]
#ifndef ChangedFiles
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "{cm:Driver}"; Check: NeedsDriver
#endif
Filename: "{sys}\sc.exe"; Parameters: "create WattCost binPath= ""\""{app}\service\WattCost.Service.exe\"""" start= auto DisplayName= ""WattCost"""; Flags: runhidden; Check: not ServiceExists
Filename: "{sys}\sc.exe"; Parameters: "description WattCost ""Measures this device's power use and electricity cost."""; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "failure WattCost reset= 86400 actions= restart/5000/restart/30000/restart/60000"; Flags: runhidden
; The usual rights of a service, plus start (RP) and stop (WP) for signed-in people (IU), so the app can exit completely.
Filename: "{sys}\sc.exe"; Parameters: "sdset WattCost D:(A;;CCLCSWRPWPDTLOCRRC;;;SY)(A;;CCDCLCSWRPWPDTLOCRSDRCWDWO;;;BA)(A;;CCLCSWRPWPLOCRRC;;;IU)(A;;CCLCSWLOCRRC;;;SU)"; Flags: runhidden
Filename: "{sys}\sc.exe"; Parameters: "start WattCost"; StatusMsg: "{cm:Service}"; Flags: runhidden; BeforeInstall: WaitForFiles
Filename: "{app}\app\WattCost.exe"; Description: "{cm:LaunchProgram,WattCost}"; Flags: postinstall nowait runasoriginaluser skipifsilent
; After "Update now", the app opens again by itself.
Filename: "{app}\app\WattCost.exe"; Flags: nowait runasoriginaluser; Check: FromApp

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/im WattCost.exe"; Flags: runhidden; RunOnceId: "CloseApp"
; Only if it did not close by itself just now.
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im WattCost.exe"; Flags: runhidden; RunOnceId: "EndApp"
Filename: "{sys}\net.exe"; Parameters: "stop WattCost"; Flags: runhidden; RunOnceId: "StopService"
Filename: "{sys}\sc.exe"; Parameters: "delete WattCost"; Flags: runhidden; RunOnceId: "DeleteService"

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "WattCost"; ValueType: none; Flags: uninsdeletevalue

; App settings such as theme and widget position. Without this, a reinstall would think start with Windows was already decided.
[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\WattCost"

[Code]
function NeedsDriver: Boolean;
begin
  Result := not RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\PawnIO');
end;

function FromApp: Boolean;
begin
  Result := ExpandConstant('{param:FROMAPP|0}') = '1';
end;

#ifdef ChangedFiles
function InitializeSetup: Boolean;
begin
  Result := FromApp;
  if not Result then
    SuppressibleMsgBox(CustomMessage('OnlyFromApp'), mbInformation, MB_OK, IDOK);
end;
#endif

function GetCurrentProcessId: Cardinal; external 'GetCurrentProcessId@kernel32.dll stdcall';
function ProcessIdToSessionId(Process: Cardinal; var Session: Cardinal): Boolean; external 'ProcessIdToSessionId@kernel32.dll stdcall';

{ Setup can only ask apps of its own user to close. The app of another signed-in user would keep its files locked. }
procedure CloseForOtherUsers;
var
  Session: Cardinal;
  Code: Integer;
begin
  if ProcessIdToSessionId(GetCurrentProcessId, Session) then
    Exec(ExpandConstant('{sys}\taskkill.exe'), Format('/f /im WattCost.exe /fi "SESSION ne %d"', [Session]), '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ Waits until antivirus programs have checked the new files. A failed first start would repair itself, but only seconds later. }
procedure WaitForFiles;
var
  Attempt, Code: Integer;
begin
  for Attempt := 1 to 5 do
  begin
    if Exec(ExpandConstant('{app}\service\WattCost.Service.exe'), '--check', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
      Exit;
    Sleep(1000);
  end;
end;

function ServiceExists: Boolean;
begin
  Result := RegKeyExists(HKLM, 'SYSTEM\CurrentControlSet\Services\WattCost');
end;

{ The service must let go of its files before an update can replace them. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  CloseForOtherUsers;
  if ServiceExists then
    Exec(ExpandConstant('{sys}\net.exe'), 'stop WattCost', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
end;

{ The driver is left installed because other monitoring programs may be using it. }
procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if (Step = usPostUninstall) and not UninstallSilent then
    if MsgBox(CustomMessage('KeepData'), mbConfirmation, MB_YESNO) = IDNO then
      DelTree(ExpandConstant('{commonappdata}\WattCost'), True, True, True);
end;
