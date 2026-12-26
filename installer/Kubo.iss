#define MyAppName "Kubo"
#define MyAppVersion "1.3.0"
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
procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode, Attempt: Integer;
  ExePath: String;
begin
  if CurStep = ssInstall then
  begin
    ExePath := ExpandConstant('{app}\{#MyAppExeName}');
    if FileExists(ExePath) then
    begin
      Exec(ExePath, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      for Attempt := 1 to 40 do
      begin
        if not CheckForMutexes('Kubo_TaskbarLauncher_SingleInstance') then
          Break;
        Sleep(200);
      end;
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
