#ifndef AppName
#define AppName "Vantun"
#endif
#ifndef AppVersion
#define AppVersion "1.0.4"
#endif
#ifndef DisplayVersion
#define DisplayVersion AppVersion
#endif
#ifndef ArtifactVersion
#define ArtifactVersion AppVersion
#endif
#ifndef PublishDir
#define PublishDir "..\publish"
#endif
#ifndef ReleaseOutput
#define ReleaseOutput "..\dist"
#endif

[Setup]
AppId={{E9222E66-B741-4A77-9F4E-5E863AD2C430}
AppName={#AppName}
AppVersion={#DisplayVersion}
AppPublisher=notzlv
AppPublisherURL=https://github.com/notzlv/Vantun
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19044
OutputDir={#ReleaseOutput}
OutputBaseFilename={#AppName}-{#ArtifactVersion}-win-x64-Setup
SetupIconFile=..\Assets\Icons\output.ico
UninstallDisplayIcon={app}\ZLV-Proxy.exe
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
RestartIfNeededByRun=no
AllowCancelDuringInstall=yes
SetupLogging=yes
Uninstallable=yes
VersionInfoVersion={#AppVersion}.0
VersionInfoProductTextVersion={#DisplayVersion}
VersionInfoCompany=notzlv
VersionInfoDescription={#AppName} Installer
VersionInfoProductName={#AppName}

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.log,*.dmp,settings.json,servers.json,subscription-device-id,xray_config.json,xray_config.preview.json,xray_speedtest.json,recent-connections.json"

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\ZLV-Proxy.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\ZLV-Proxy.exe"; WorkingDir: "{app}"; Tasks: desktopicon
[CustomMessages]
english.ClientRunning=Close Vantun and disconnect its VPN before updating or uninstalling. Setup did not close the client or replace any files.
russian.ClientRunning=Закройте Vantun и отключите его VPN перед обновлением или удалением. Установщик не завершал работу клиента и не заменял файлы.
english.CannotCheckClient=Setup could not verify that Vantun is closed. Close the app and retry; no files were replaced.
russian.CannotCheckClient=Не удалось проверить, закрыт ли Vantun. Закройте приложение и повторите попытку; файлы не заменены.

[Code]
// Do not kill or restart a running proxy. Avoid beginning file replacement at all.
function ClientBlockReason(): String;
var
  Locator, Service, Processes, Proc, Exe: Variant;
  I: Integer;
  TargetApp, TargetCore, TargetNew: String;
begin
  Result := '';
  TargetApp := ExpandConstant('{app}\ZLV-Proxy.exe');
  TargetNew := ExpandConstant('{app}\Vantun.exe');
  TargetCore := ExpandConstant('{app}\Assets\engine\xray.exe');
  if not (FileExists(TargetApp) or FileExists(TargetNew) or FileExists(TargetCore)) then Exit;
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    Processes := Service.ExecQuery('SELECT Name, ExecutablePath FROM Win32_Process WHERE Name = ''ZLV-Proxy.exe'' OR Name = ''Vantun.exe'' OR Name = ''xray.exe''');
    for I := 0 to Processes.Count - 1 do
    begin
      Proc := Processes.ItemIndex(I);
      Exe := Proc.ExecutablePath;
      if VarIsNull(Exe) or VarIsEmpty(Exe) then
      begin
        if CompareText(Proc.Name, 'xray.exe') <> 0 then
        begin Result := CustomMessage('ClientRunning'); Exit; end;
      end
      else if (CompareText(Exe, TargetApp) = 0) or (CompareText(Exe, TargetNew) = 0) or (CompareText(Exe, TargetCore) = 0) then
      begin Result := CustomMessage('ClientRunning'); Exit; end;
    end;
  except
    Result := CustomMessage('CannotCheckClient');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := ClientBlockReason();
end;

function InitializeUninstall(): Boolean;
var Reason: String;
begin
  Reason := ClientBlockReason();
  Result := Reason = '';
  if not Result then MsgBox(Reason, mbInformation, MB_OK);
end;