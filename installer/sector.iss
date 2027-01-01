#ifndef MyAppVersion
  #define MyAppVersion "2.0.0"
#endif
#ifndef MyAppExe
  #define MyAppExe "..\target\release\Sector.exe"
#endif
#ifndef MyOutputDir
  #define MyOutputDir "..\target\installer"
#endif

[Setup]
AppId={{7D9E4A12-8C3B-4E1F-9B62-4A2C7F1D8E3A}
AppName=Sector
AppVersion={#MyAppVersion}
AppVerName=Sector {#MyAppVersion}
AppPublisher=GuloLab
AppPublisherURL=https://github.com/GuloLab/Sector
AppSupportURL=https://github.com/GuloLab/Sector/issues
AppUpdatesURL=https://github.com/GuloLab/Sector/releases
DefaultDirName={autopf}\Sector
DefaultGroupName=Sector
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\Sector.App\app.ico
UninstallDisplayIcon={app}\Sector.exe
UninstallDisplayName=Sector
LicenseFile=..\LICENSE
OutputDir={#MyOutputDir}
OutputBaseFilename=Sector-{#MyAppVersion}-win-x64-setup
CloseApplications=no
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"
Name: "german"; MessagesFile: "compiler:Languages\German.isl"
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "portuguese"; MessagesFile: "compiler:Languages\Portuguese.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "arabic"; MessagesFile: "compiler:Languages\Arabic.isl"

[CustomMessages]
english.AutoStartTask=Start Sector automatically with Windows
french.AutoStartTask=Démarrer Sector automatiquement avec Windows
german.AutoStartTask=Sector automatisch mit Windows starten
spanish.AutoStartTask=Iniciar Sector automáticamente con Windows
italian.AutoStartTask=Avvia Sector automaticamente con Windows
portuguese.AutoStartTask=Iniciar o Sector automaticamente com o Windows
russian.AutoStartTask=Запускать Sector автоматически вместе с Windows
arabic.AutoStartTask=تشغيل Sector تلقائيًا مع Windows

[Tasks]
Name: "autostart"; Description: "{cm:AutoStartTask}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#MyAppExe}"; DestDir: "{app}"; DestName: "Sector.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Sector"; Filename: "{app}\Sector.exe"
Name: "{autodesktop}\Sector"; Filename: "{app}\Sector.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Sector"; ValueData: """{app}\Sector.exe"" --startup"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Sector.exe"; Description: "{cm:LaunchProgram,Sector}"; Flags: nowait postinstall skipifsilent

[Code]
procedure StopRunningSector();
var
  ExePath: string;
  ResultCode: Integer;
begin
  ExePath := ExpandConstant('{app}\Sector.exe');
  if FileExists(ExePath) then
  begin
    Exec(ExePath, '--exit', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Sleep(800);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopRunningSector();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  StopRunningSector();
  Result := True;
end;
