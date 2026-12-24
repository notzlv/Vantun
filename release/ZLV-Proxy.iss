#ifndef AppName
#define AppName "Vantun"
#endif
#ifndef AppVersion
#define AppVersion "1.0.0"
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
AppVersion={#AppVersion}
AppPublisher=notzlv
AppPublisherURL=https://github.com/notzlv
DefaultDirName={localappdata}\Programs\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.19044
OutputDir={#ReleaseOutput}
OutputBaseFilename={#AppName}-{#AppVersion}-win-x64-Setup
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