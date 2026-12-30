; SkyPaste for Windows - Inno Setup installer script
; Build: scripts\Build-Windows.ps1, or ISCC after publishing to publish\.

#define MyAppName "SkyPaste"
; Version comes from CI via /DMyAppVersion=<tag>; local default below.
#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif
#define MyAppPublisher "SkyPaste"
#define MyAppExeName "SkyPaste.exe"
#ifndef MyPublishDir
  #define MyPublishDir "..\publish"
#endif

[Setup]
AppId={{7E1F6C42-9A3B-4E52-9C1D-8F0A55B21A07}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
; Per-user install so no admin rights are needed (clipboard apps usually are per-user)
PrivilegesRequired=lowest
OutputDir=..\output
#ifdef DownloadRuntime
OutputBaseFilename=SkyPaste-Setup-{#MyAppVersion}-x64-online
#else
OutputBaseFilename=SkyPaste-Setup-{#MyAppVersion}-x64
#endif
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
SetupIconFile=..\src\SkyPaste\Assets\icon.ico

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"
Name: "chinesetraditional"; MessagesFile: "ChineseTraditional.isl"
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "french"; MessagesFile: "compiler:Languages\French.isl"

[CustomMessages]
english.AutoStart=Launch SkyPaste at sign-in
chinesesimplified.AutoStart=登录时自动启动 SkyPaste
chinesetraditional.AutoStart=登入時自動啟動 SkyPaste
japanese.AutoStart=サインイン時に SkyPaste を起動する
korean.AutoStart=로그인할 때 SkyPaste 자동 시작
french.AutoStart=Lancer SkyPaste à l’ouverture de session

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#MyPublishDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; HKCU Run key for launch at login (mirrors LaunchAtLoginService)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; \
    ValueType: string; ValueName: "SkyPaste"; ValueData: """{app}\{#MyAppExeName}"""; \
    Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--set-launch-at-login=on"; Tasks: autostart; Flags: runhidden
Filename: "{app}\{#MyAppExeName}"; Parameters: "--set-launch-at-login=off"; Tasks: not autostart; Flags: runhidden
Filename: "{app}\{#MyAppExeName}"; Parameters: "--show-panel"; Description: "{cm:LaunchProgram,{#MyAppName}}"; \
    Flags: nowait postinstall skipifsilent

#ifdef DownloadRuntime
[CustomMessages]
english.RuntimeTitle=Microsoft .NET Desktop Runtime
english.RuntimeDescription=Downloading .NET 8 Desktop Runtime (x64) from Microsoft. Windows may ask for administrator permission to install it.
english.RuntimeDownloadFailed=Could not download .NET 8 Desktop Runtime. Check your connection or use the offline SkyPaste installer.
english.RuntimeSignatureFailed=The downloaded .NET installer could not be verified. Check your connection or use the offline SkyPaste installer.
english.RuntimeInstallFailed=.NET 8 Desktop Runtime could not be installed. Allow the Windows permission prompt and try again, or use the offline SkyPaste installer.
english.RuntimeRestartRequired=Restart Windows to finish installing .NET 8 Desktop Runtime, then run SkyPaste Setup again.
chinesesimplified.RuntimeTitle=Microsoft .NET 桌面运行时
chinesesimplified.RuntimeDescription=正在从微软下载 .NET 8 桌面运行时（x64）。安装运行时时，Windows 可能会要求管理员授权。
chinesesimplified.RuntimeDownloadFailed=无法下载 .NET 8 桌面运行时。请检查网络连接，或使用 SkyPaste 离线安装包。
chinesesimplified.RuntimeSignatureFailed=无法验证下载的 .NET 安装程序。请检查网络连接，或使用 SkyPaste 离线安装包。
chinesesimplified.RuntimeInstallFailed=无法安装 .NET 8 桌面运行时。请在 Windows 权限提示中允许安装后重试，或使用 SkyPaste 离线安装包。
chinesesimplified.RuntimeRestartRequired=请重启 Windows 以完成 .NET 8 桌面运行时的安装，然后重新运行 SkyPaste 安装程序。

chinesetraditional.RuntimeTitle=Microsoft .NET 桌面執行階段
chinesetraditional.RuntimeDescription=正在從 Microsoft 下載 .NET 8 桌面執行階段 (x64)。安裝時 Windows 可能會要求系統管理員授權。
chinesetraditional.RuntimeDownloadFailed=無法下載 .NET 8 桌面執行階段。請檢查網路連線或改用 SkyPaste 離線安裝程式。
chinesetraditional.RuntimeSignatureFailed=無法驗證下載的 .NET 安裝程式。請檢查網路連線或改用 SkyPaste 離線安裝程式。
chinesetraditional.RuntimeInstallFailed=無法安裝 .NET 8 桌面執行階段。請在 Windows 權限提示中允許安裝並重試，或改用 SkyPaste 離線安裝程式。
chinesetraditional.RuntimeRestartRequired=請重新啟動 Windows 以完成 .NET 8 桌面執行階段的安裝，然後再次執行 SkyPaste 安裝程式。
japanese.RuntimeTitle=Microsoft .NET デスクトップ ランタイム
japanese.RuntimeDescription=Microsoft から .NET 8 デスクトップ ランタイム (x64) をダウンロードしています。インストール時に管理者権限を求められる場合があります。
japanese.RuntimeDownloadFailed=.NET 8 デスクトップ ランタイムをダウンロードできませんでした。インターネット接続を確認するか、SkyPaste のオフライン版をご利用ください。
japanese.RuntimeSignatureFailed=ダウンロードした .NET インストーラーを検証できませんでした。接続を確認するか、SkyPaste のオフライン版をご利用ください。
japanese.RuntimeInstallFailed=.NET 8 デスクトップ ランタイムをインストールできませんでした。Windows の確認画面で許可して再試行するか、SkyPaste のオフライン版をご利用ください。
japanese.RuntimeRestartRequired=Windows を再起動して .NET 8 デスクトップ ランタイムのインストールを完了し、SkyPaste セットアップを再度実行してください。
korean.RuntimeTitle=Microsoft .NET 데스크톱 런타임
korean.RuntimeDescription=Microsoft에서 .NET 8 데스크톱 런타임(x64)을 다운로드하고 있습니다. 설치 시 Windows에서 관리자 권한을 요청할 수 있습니다.
korean.RuntimeDownloadFailed=.NET 8 데스크톱 런타임을 다운로드할 수 없습니다. 네트워크 연결을 확인하거나 SkyPaste 오프라인 설치 프로그램을 사용하세요.
korean.RuntimeSignatureFailed=다운로드한 .NET 설치 프로그램을 확인할 수 없습니다. 네트워크 연결을 확인하거나 SkyPaste 오프라인 설치 프로그램을 사용하세요.
korean.RuntimeInstallFailed=.NET 8 데스크톱 런타임을 설치할 수 없습니다. Windows 권한 요청을 허용한 후 다시 시도하거나 SkyPaste 오프라인 설치 프로그램을 사용하세요.
korean.RuntimeRestartRequired=Windows를 다시 시작하여 .NET 8 데스크톱 런타임 설치를 완료한 후 SkyPaste 설치 프로그램을 다시 실행하세요.
french.RuntimeTitle=Microsoft .NET Desktop Runtime
french.RuntimeDescription=Téléchargement de .NET 8 Desktop Runtime (x64) depuis Microsoft. Windows peut demander des droits d’administration pour l’installation.
french.RuntimeDownloadFailed=Échec du téléchargement de .NET 8 Desktop Runtime. Vérifiez votre connexion ou utilisez le programme d’installation hors ligne de SkyPaste.
french.RuntimeSignatureFailed=Impossible de vérifier le programme d’installation de .NET téléchargé. Vérifiez votre connexion ou utilisez la version hors ligne de SkyPaste.
french.RuntimeInstallFailed=Impossible d’installer .NET 8 Desktop Runtime. Autorisez l’installation dans Windows et réessayez, ou utilisez le programme d’installation hors ligne de SkyPaste.
french.RuntimeRestartRequired=Redémarrez Windows pour terminer l’installation de .NET 8 Desktop Runtime, puis relancez le programme d’installation de SkyPaste.

[Code]
const
  RuntimeRegistryPath = 'SOFTWARE\dotnet\Setup\InstalledVersions\x64';
  RuntimeDownload = 'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe';
  RuntimeFilename = 'windowsdesktop-runtime-win-x64.exe';

var
  RuntimePage: TDownloadWizardPage;

function HasNet8Framework(const DotNetRoot, Framework, AssemblyName: String): Boolean;
var
  Folder, Version: String;
  Search: TFindRec;
begin
  Result := False;
  Folder := AddBackslash(DotNetRoot) + 'shared\' + Framework + '\';
  if FindFirst(Folder + '8.0.*', Search) then
  begin
    try
      repeat
        Version := Search.Name;
        if (Copy(Version, 1, 4) = '8.0.') and
           (StrToIntDef(Copy(Version, 5, Length(Version)), -1) >= 0) and
           FileExists(Folder + Version + '\' + AssemblyName) then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(Search);
    finally
      FindClose(Search);
    end;
  end;
end;

function HasDesktopRuntime: Boolean;
var
  DotNetRoot: String;
begin
  if not RegQueryStringValue(HKLM32, RuntimeRegistryPath, 'InstallLocation', DotNetRoot) then
    if not RegQueryStringValue(HKLM64, RuntimeRegistryPath, 'InstallLocation', DotNetRoot) then
    begin
      DotNetRoot := ExpandConstant('{commonpf64}\dotnet');
      if IsArm64 then DotNetRoot := DotNetRoot + '\x64';
    end;
  Result := (DotNetRoot <> '') and FileExists(AddBackslash(DotNetRoot) + 'dotnet.exe') and
    HasNet8Framework(DotNetRoot, 'Microsoft.NETCore.App', 'System.Private.CoreLib.dll') and
    HasNet8Framework(DotNetRoot, 'Microsoft.WindowsDesktop.App', 'PresentationFramework.dll');
end;

function VerifyMicrosoftSignature(const Filename: String): Boolean;
var
  PathLiteral, Params: String;
  Code: Integer;
begin
  PathLiteral := Filename;
  StringChangeEx(PathLiteral, '''', '''''', True);
  Params := '-NoProfile -NonInteractive -Command "' +
    '$s = Get-AuthenticodeSignature -LiteralPath ''' + PathLiteral + '''; ' +
    'if (($s.Status -eq ''Valid'') -and ($s.SignerCertificate.Subject -match ' +
    '''(^|,\s*)O=Microsoft Corporation(,|$)'')) { exit 0 }; exit 1"';
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    Params, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
end;

procedure InitializeWizard;
begin
  RuntimePage := CreateDownloadPage(CustomMessage('RuntimeTitle'), CustomMessage('RuntimeDescription'), nil);
  RuntimePage.ShowBaseNameInsteadOfUrl := True;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Installer, Arguments: String;
  Code: Integer;
begin
  Result := '';
  if HasDesktopRuntime then Exit;

  RuntimePage.Clear;
  RuntimePage.Add(RuntimeDownload, RuntimeFilename, '');
  RuntimePage.Show;
  try
    try
      RuntimePage.Download;
    except
      Log(GetExceptionMessage);
      Result := CustomMessage('RuntimeDownloadFailed');
      Exit;
    end;
  finally
    RuntimePage.Hide;
  end;

  Installer := ExpandConstant('{tmp}\') + RuntimeFilename;
  if not VerifyMicrosoftSignature(Installer) then
  begin
    Result := CustomMessage('RuntimeSignatureFailed');
    Exit;
  end;

  Arguments := '/install /passive /norestart';
  if WizardSilent then Arguments := '/install /quiet /norestart';
  if not ShellExec('runas', Installer, Arguments, ExpandConstant('{tmp}'),
        SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then
  begin
    Log(Format('Could not launch the .NET installer (%d)', [Code]));
    Result := CustomMessage('RuntimeInstallFailed');
    Exit;
  end;
  if Code = 3010 then
  begin
    NeedsRestart := True;
    Result := CustomMessage('RuntimeRestartRequired');
    Exit;
  end;
  if (Code <> 0) or not HasDesktopRuntime then
  begin
    Log(Format('.NET installer returned %d', [Code]));
    Result := CustomMessage('RuntimeInstallFailed');
  end;
end;
#endif

