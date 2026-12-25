#ifndef AppName
#define AppName "Vantun"
#endif
#ifndef AppVersion
#define AppVersion "1.1.0"
  // Default only: explicit release inputs below retain their original precedence.
  #ifndef DisplayVersion
    #define DisplayVersion AppVersion + "-beta.2"
  #endif
  #ifndef ArtifactVersion
    #define ArtifactVersion DisplayVersion
  #endif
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

#ifndef InstallGuid
  #define InstallGuid "E9222E66-B741-4A77-9F4E-5E863AD2C430"
#endif
#ifndef LauncherPath
  #error "Compile release/Build-CompatLauncher.ps1 and pass /DLauncherPath."
#endif
#ifndef NestedLauncherPath
  #error "Pass /DNestedLauncherPath, the nested compatibility host."
#endif
; Published x64 apphost hashes from Vantun 1.1.0-beta.1 and beta.2, not user configuration.
#ifndef LegacyV2HostHashes
  #define LegacyV2HostHashes "9e40d675dda19321647daf651093f596d35f1dde7d7969a434f3a01b2e59e769|ced6c51b668cc0fbeafb76ac3c0fc51a65bdaab7b0fb988b8c8713d5bda963ba"
#endif
#ifndef LayoutMarkerPath
  #error "Pass the matching /DLayoutMarkerPath generated with the launcher."
#endif
#ifndef LegacyManifestPath
  #define LegacyManifestPath "LegacyFlatHashes.txt"
#endif
[Setup]
AppId={{{#InstallGuid}}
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
UninstallDisplayIcon={app}\app\Vantun.exe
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
; Transitional flat -> nested layout: do not inherit remove-file records pointing at unknown/edited old files.
UninstallLogMode=overwrite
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
Source: "{#PublishDir}\*"; DestDir: "{app}\app"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "ZLV-Proxy.exe,Vantun.exe,Vantun.pri,vantun-layout-v2.txt,vantun-layout-v3.txt,*.pdb,*.log,*.dmp,settings.json,servers.json,subscription-device-id,xray_config.json,xray_config.preview.json,xray_speedtest.json,recent-connections.json"

; Only the public apphost filename changes. It still loads its original managed DLL and PRI.
Source: "{#PublishDir}\ZLV-Proxy.exe"; DestDir: "{app}\app"; DestName: "Vantun.exe"; Flags: ignoreversion
; WinUI resolves the default unpackaged resource index by *process basename*.
; Preserve the original assembly URI/PRI and install an identical branded PRI.
Source: "{#PublishDir}\ZLV-Proxy.pri"; DestDir: "{app}\app"; DestName: "Vantun.pri"; Flags: ignoreversion
Source: "{#NestedLauncherPath}"; DestDir: "{app}\app"; DestName: "ZLV-Proxy.exe"; Flags: ignoreversion
Source: "{#LauncherPath}"; DestDir: "{app}"; DestName: "ZLV-Proxy.exe"; Flags: ignoreversion
Source: "{#LayoutMarkerPath}"; DestDir: "{app}\app"; DestName: "vantun-layout-v3.txt"; Flags: ignoreversion
Source: "{#LegacyManifestPath}"; DestName: "LegacyFlatHashes.txt"; Flags: dontcopy
Source: "{#PublishDir}\README-RU.txt"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PublishDir}\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PublishDir}\UPDATING.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "{#PublishDir}\licenses\*"; DestDir: "{app}\docs\licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{app}\{#AppName}"; Filename: "{app}\app\Vantun.exe"; WorkingDir: "{app}\app"
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\app\Vantun.exe"; WorkingDir: "{app}\app"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\app\Vantun.exe"; WorkingDir: "{app}\app"; Tasks: desktopicon
[CustomMessages]
english.ClientRunning=Close Vantun and disconnect its VPN before updating or uninstalling. Setup did not close the client or replace any files.
russian.ClientRunning=Закройте Vantun и отключите его VPN перед обновлением или удалением. Установщик не завершал работу клиента и не заменял файлы.
english.CannotCheckClient=Setup could not verify that Vantun is closed. Close the app and retry; no files were replaced.
russian.CannotCheckClient=Не удалось проверить, закрыт ли Vantun. Закройте приложение и повторите попытку; файлы не заменены.

english.CannotMigrate=Setup cannot confirm the ownership or safety of the existing Vantun layout. No files were replaced. Choose an empty local installation folder or back up your files before uninstalling the previous version.
russian.CannotMigrate=Установщик не может подтвердить принадлежность или безопасность файлов в выбранной папке. Файлы не заменены. Выберите пустую локальную папку или сохраните нужные файлы перед удалением прежней версии.
english.DifferentFolder=Vantun is registered in another folder. Update that installation, or uninstall it before choosing a different folder.
russian.DifferentFolder=Vantun зарегистрирован в другой папке. Обновите прежнюю установку или сначала удалите её, если хотите выбрать другую папку.
english.ReceiptCleanupFailed=Vantun files were staged, but the old layout marker changed or could not be retired. Close any program holding the previous marker and retry setup. Do not delete personal settings.
russian.ReceiptCleanupFailed=Файлы Vantun уже были подготовлены, но старая запись установки изменилась или занята. Закройте программу, удерживающую эту запись, и повторите установку. Не удаляйте личные настройки.
[Code]
var
  LegacyLines: TArrayOfString;
  MigrateFlat: Boolean;
  V2MarkerBefore: String;
function GetFileAttributesW(FileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

// Refuse links/redirected parents. Never recurse through old/user data to clean it.
function SafeParts(P: String): Boolean;
var A, E: LongWord; Parent: String;
begin
  Result := False;
  if (Length(P) < 3) or (P[2] <> ':') then Exit;
  repeat
    A := GetFileAttributesW(P);
    if A = $FFFFFFFF then begin
      E := DLLGetLastError;
      if (E <> 2) and (E <> 3) then Exit; // absent is OK, unreadable is not
    end else if (A and $400) <> 0 then Exit;
    Parent := ExtractFileDir(P);
    if (Parent = P) or (Length(Parent) < 3) then Break;
    P := Parent;
  until False;
  Result := True;
end;
type
  TNativeFindData = record
    Attr, CreatedLo, CreatedHi, AccessLo, AccessHi, WrittenLo, WrittenHi: LongWord;
    SizeHi, SizeLo, Reserved0, Reserved1: LongWord;
    EntryName: array[0..259] of Char;
    AltName: array[0..13] of Char;
  end;
function OpenExisting(P: String; Access, Share: LongWord; Security: THandle; Disposition, Flags: LongWord; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function NativeClose(H: THandle): Integer;
  external 'CloseHandle@kernel32.dll stdcall';
function NativeSize(H:THandle; var Bytes:Int64):Integer;
  external 'GetFileSizeEx@kernel32.dll stdcall';
function FirstNative(P: String; var D: TNativeFindData): THandle;
  external 'FindFirstFileW@kernel32.dll stdcall';
function NextNative(H: THandle; var D: TNativeFindData): Integer;
  external 'FindNextFileW@kernel32.dll stdcall';
function CloseNative(H: THandle): Integer;
  external 'FindClose@kernel32.dll stdcall';
function SafeDestTree(P: String; Depth: Integer; var N: Integer): Boolean;
var D: TNativeFindData; H: THandle; E,A: LongWord; J: Integer; Name: String;
begin
  Result:=False;
  if (Depth>32) or not SafeParts(P) then Exit;
  A:=GetFileAttributesW(P);
  if A=$FFFFFFFF then begin E:=DLLGetLastError; Result:=(E=2) or (E=3); Exit; end;
  if (A and $10)=0 then Exit;
  H:=FirstNative(P+'\*',D);
  if H=THandle(-1) then begin E:=DLLGetLastError; Result:=(E=2) or (E=18); Exit; end;
  try
    repeat
      Name:=''; for J:=0 to 259 do begin if D.EntryName[J]=#0 then Break; Name:=Name+D.EntryName[J]; end;
      if (Name<>'.') and (Name<>'..') then begin
        N:=N+1; if (N>12000) or ((D.Attr and $400)<>0) then Exit;
        if (D.Attr and $10)<>0 then if not SafeDestTree(P+'\'+Name,Depth+1,N) then Exit;
      end;
      if NextNative(H,D)=0 then begin E:=DLLGetLastError; Result:=E=18; Exit; end;
    until False;
  finally CloseNative(H); end;
end;
function SmallMarker(P: String; var Lines: TArrayOfString): Boolean;
var H:THandle; Bytes:Int64;
begin
  Result:=False; if not SafeParts(P) then Exit;
  // Keep a non-writable/non-replaceable read handle for the complete size check + parse.
  H:=OpenExisting(P,$80000000,1,0,3,$00200000,0); if H=THandle(-1) then Exit;
  try
    if NativeSize(H,Bytes)=0 then Exit;
    if (Bytes<1) or (Bytes>256) then Exit;
    Result:=LoadStringsFromFile(P,Lines);
  finally NativeClose(H); end;
end;
function CanRetireMarker(P:String):Boolean;
var A:LongWord; H:THandle;
begin
  Result:=False; A:=GetFileAttributesW(P);
  if (A=$FFFFFFFF) or ((A and ($400 or $10 or 1))<>0) then Exit;
  // Open with DELETE access to check ACL/sharing; no delete-on-close flag and no mutation.
  H:=OpenExisting(P,$00010000,7,0,3,$00200000,0); if H=THandle(-1) then Exit;
  NativeClose(H); Result:=True;
end;

function SameRegisteredLocation: Boolean;
var K,Root,Prev: String;
begin
  Result:=False;Root:=RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  K:='Software\Microsoft\Windows\CurrentVersion\Uninstall\' + '{' + '{#InstallGuid}' + '}_is1';
  if RegKeyExists(HKCU64,K) then begin
    if not RegQueryStringValue(HKCU64,K,'InstallLocation',Prev) then Exit;
    if CompareText(RemoveBackslashUnlessRoot(Prev),Root)<>0 then Exit;
  end;
  if RegKeyExists(HKCU32,K) then begin
    if not RegQueryStringValue(HKCU32,K,'InstallLocation',Prev) then Exit;
    if CompareText(RemoveBackslashUnlessRoot(Prev),Root)<>0 then Exit;
  end;
  Result:=True;
end;
function IsInstalledHere: Boolean;
var RegPath, Prev, Root: String;
begin
  Result := False; Root := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  RegPath := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + '{' + '{#InstallGuid}' + '}_is1';
  if RegQueryStringValue(HKCU64,RegPath,'InstallLocation',Prev) then
    Result := CompareText(RemoveBackslashUnlessRoot(Prev),Root)=0;
  if not Result then
    if RegQueryStringValue(HKCU32,RegPath,'InstallLocation',Prev) then
      Result := CompareText(RemoveBackslashUnlessRoot(Prev),Root)=0;
end;
function MatchFlatFile(P, HashList: String): Boolean;
var H: String;
begin
  Result := False;
  if not SafeParts(P) or not FileExists(P) then Exit;
  try H := Lowercase(GetSHA256OfFile(P)); except Exit; end;
  Result := (Length(H)=64) and (Pos('|'+H+'|','|'+HashList+'|')>0);
end;
function IsListedRootExe(Root: String): Boolean;
var I, K: Integer; Line: String;
begin
  Result:=False;
  for I:=0 to GetArrayLength(LegacyLines)-1 do begin
    Line:=LegacyLines[I]; K:=Pos('|',Line);
    if (K>1) and (CompareText(Copy(Line,1,K-1),'ZLV-Proxy.exe')=0) then begin
      Result:=MatchFlatFile(Root+'\ZLV-Proxy.exe',Copy(Line,K+1,Length(Line)));Exit;
    end;
  end;
end;
function IsDigest(S: String): Boolean;
var I: Integer;
begin
  Result:=False; if Length(S)<>64 then Exit;
  for I:=1 to 64 do if Pos(S[I],'0123456789abcdef')=0 then Exit;
  Result:=True;
end;
function OwnedNested(Root: String): Boolean;
var Marker: TArrayOfString; P, Legacy, Host, Pri, H: String; I: Integer;
begin
  Result:=False; P:=Root+'\app\vantun-layout-v3.txt'; Legacy:=Root+'\app\vantun-layout-v2.txt';
  if FileExists(P) then begin
    if not SmallMarker(P,Marker) then Exit;
    if GetArrayLength(Marker)<>4 then Exit;
    if Marker[0]<>'VANTUN-INSTALL-LAYOUT-3' then Exit;
    for I:=1 to 3 do if not IsDigest(Marker[I]) then Exit;
    Host:=Root+'\app\Vantun.exe'; Pri:=Root+'\app\Vantun.pri';
    if not SafeParts(Host) or not SafeParts(Pri) or not FileExists(Host) or not FileExists(Pri) then Exit;
    try H:=Lowercase(GetSHA256OfString(AnsiString('apphost-pri:'+Lowercase(GetSHA256OfFile(Host))+':'+Lowercase(GetSHA256OfFile(Pri))))); except Exit; end;
    Result:=MatchFlatFile(Root+'\ZLV-Proxy.exe',Marker[1]) and
      MatchFlatFile(Root+'\app\ZLV-Proxy.exe',Marker[2]) and (H=Marker[3]);
    Exit;
  end;
  if DirExists(P) or FileExists(Root+'\app\Vantun.exe') or DirExists(Root+'\app\Vantun.exe') or
     FileExists(Root+'\app\Vantun.pri') or DirExists(Root+'\app\Vantun.pri') then Exit;
  if not FileExists(Legacy) or not SmallMarker(Legacy,Marker) or not CanRetireMarker(Legacy) then Exit;
  if GetArrayLength(Marker)<>2 then Exit;
  if (Marker[0]<>'VANTUN-INSTALL-LAYOUT-2') or not IsDigest(Marker[1]) then Exit;
  Result:=MatchFlatFile(Root+'\ZLV-Proxy.exe',Marker[1]) and MatchFlatFile(Root+'\app\ZLV-Proxy.exe','{#LegacyV2HostHashes}');
  if Result then V2MarkerBefore:=Lowercase(GetSHA256OfFile(Legacy));
end;
function CheckLayout: Boolean;
var Root: String; N: Integer; Installed, Nested: Boolean;
begin
  Result:=False; MigrateFlat:=False; V2MarkerBefore:=''; Root:=RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if (Length(Root)<=3) or not SafeParts(Root) then Exit;
  N:=0;
  if not SafeDestTree(Root+'\app',0,N) or not SafeDestTree(Root+'\docs',0,N) then Exit;
  if not SafeParts(Root+'\ZLV-Proxy.exe') or not SafeParts(Root+'\{#AppName}.lnk') then Exit;
  if DirExists(Root+'\ZLV-Proxy.exe') or DirExists(Root+'\{#AppName}.lnk') then Exit;
  Installed := IsInstalledHere; Nested := Installed and OwnedNested(Root);
  if Nested then begin Result:=True; Exit; end;
  // Never commandeer an unrecognized app/docs folder or collision with our root shortcut.
  if DirExists(Root+'\app') or FileExists(Root+'\app') or DirExists(Root+'\docs') or FileExists(Root+'\docs') or FileExists(Root+'\{#AppName}.lnk') then Exit;
  if FileExists(Root+'\ZLV-Proxy.exe') then begin
    if not Installed then Exit;
    ExtractTemporaryFile('LegacyFlatHashes.txt');
    if not LoadStringsFromFile(ExpandConstant('{tmp}\LegacyFlatHashes.txt'),LegacyLines) then Exit;
    if not IsListedRootExe(Root) then Exit;
    MigrateFlat:=True;
  end;
  Result:=True;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var I,K: Integer; Root,Line,Rel,P,Parent: String;
begin
  // Only after the new files, shortcuts and uninstall data were installed successfully.
  if CurStep<>ssPostInstall then Exit;
  Root:=RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  // Retire only the exact v2 receipt observed at preflight, and only after v3 is installed.
  P:=Root+'\app\vantun-layout-v2.txt';
  if IsDigest(V2MarkerBefore) then begin
    if not MatchFlatFile(P,V2MarkerBefore) then RaiseException(CustomMessage('ReceiptCleanupFailed'));
    if not DeleteFile(P) then RaiseException(CustomMessage('ReceiptCleanupFailed'));
  end;
  if not MigrateFlat then Exit;
  for I:=0 to GetArrayLength(LegacyLines)-1 do begin
    Line:=LegacyLines[I]; K:=Pos('|',Line);
    if K>1 then begin
      Rel:=Copy(Line,1,K-1);
      if (Pos('..',Rel)=0) and (Pos(':',Rel)=0) and (Rel[1]<>'\') and
         (CompareText(Rel,'ZLV-Proxy.exe')<>0) and (Pos('IMPORT\',Uppercase(Rel))<>1) and
         (Pos('APP\',Uppercase(Rel))<>1) and (Pos('DOCS\',Uppercase(Rel))<>1) then begin
        P:=Root+'\'+Rel;
        if MatchFlatFile(P,Copy(Line,K+1,Length(Line))) then
          if DeleteFile(P) then begin
            Parent:=ExtractFileDir(P);
            while (Length(Parent)>Length(Root)) and (Pos(Uppercase(Root+'\'),Uppercase(Parent))=1) do begin
              if not SafeParts(Parent) then Break;
              if not RemoveDir(Parent) then Break; // only an empty directory
              Parent:=ExtractFileDir(Parent);
            end;
          end;
      end;
    end;
  end;
end;
// Do not kill or restart a running proxy. Avoid beginning file replacement at all.
function ClientBlockReason(): String;
var
  Locator, Service, Processes, Proc, Exe: Variant;
  I: Integer;
  TargetApp, TargetCore, TargetNew, NestedApp, NestedCore, NestedNew: String;
begin
  Result := '';
  TargetApp := ExpandConstant('{app}\ZLV-Proxy.exe');
  TargetNew := ExpandConstant('{app}\Vantun.exe');
  TargetCore := ExpandConstant('{app}\Assets\engine\xray.exe');
  NestedApp := ExpandConstant('{app}\app\ZLV-Proxy.exe');
  NestedNew := ExpandConstant('{app}\app\Vantun.exe');
  NestedCore := ExpandConstant('{app}\app\Assets\engine\xray.exe');
  if not (FileExists(TargetApp) or FileExists(TargetNew) or FileExists(TargetCore) or
          FileExists(NestedApp) or FileExists(NestedNew) or FileExists(NestedCore)) then Exit;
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
        // An inaccessible elevated core cannot be proved unrelated: leave files untouched.
        begin Result := CustomMessage('ClientRunning'); Exit; end;
      end
      else if (CompareText(Exe, TargetApp) = 0) or (CompareText(Exe, TargetNew) = 0) or (CompareText(Exe, TargetCore) = 0) or (CompareText(Exe, NestedApp) = 0) or (CompareText(Exe, NestedNew) = 0) or (CompareText(Exe, NestedCore) = 0) then
      begin Result := CustomMessage('ClientRunning'); Exit; end;
    end;
  except
    Result := CustomMessage('CannotCheckClient');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  if not SameRegisteredLocation then begin Result:=CustomMessage('DifferentFolder'); Exit; end;
  Result := ClientBlockReason();
  if Result = '' then if not CheckLayout then Result := CustomMessage('CannotMigrate');
end;

function InitializeUninstall(): Boolean;
var Reason, Root: String; N: Integer;
begin
  Reason := ClientBlockReason();
  if Reason='' then begin
    Root:=RemoveBackslashUnlessRoot(ExpandConstant('{app}')); N:=0;
    if (Length(Root)<=3) or not SafeParts(Root) or not SafeDestTree(Root+'\app',0,N) or
       not SafeDestTree(Root+'\docs',0,N) then Reason:=CustomMessage('CannotMigrate');
  end;
  Result := Reason = '';
  if not Result then SuppressibleMsgBox(Reason, mbInformation, MB_OK, IDOK);
end;