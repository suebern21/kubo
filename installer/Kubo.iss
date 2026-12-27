#define MyAppName "Kubo"
#define MyAppVersion "1.4.0"
#define MyAppPublisher "Kubo"
#define MyAppExeName "Kubo.exe"

[Setup]
AppId={{8D6B5E2A-9B3F-4E91-9A7B-4C7D8F2E1A09}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\out
OutputBaseFilename=Kubo_Setup_{#MyAppVersion}
SetupIconFile=..\src\Kubo\Assets\kubo.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--exit"; Flags: runhidden waituntilterminated; RunOnceId: "GracefulExitKubo"
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM Kubo.exe"; Flags: runhidden; RunOnceId: "FallbackKillKubo"

[Code]
const
  RunningMutex = 'Kubo_TaskbarLauncher_SingleInstance';

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode, Attempt: Integer;
begin
  // Versions before 1.1 open Kubo instead of understanding --exit, so only ask a running one and never wait on the call.
  if (CurStep = ssInstall) and CheckForMutexes(RunningMutex) then
  begin
    Exec(ExpandConstant('{app}\{#MyAppExeName}'), '--exit', '', SW_HIDE, ewNoWait, ResultCode);
    for Attempt := 1 to 40 do
    begin
      if not CheckForMutexes(RunningMutex) then
        Break;
      Sleep(200);
    end;
    if CheckForMutexes(RunningMutex) then
    begin
      Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM {#MyAppExeName}', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(500);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Run', 'KuboTaskbar');
  end;
end;
