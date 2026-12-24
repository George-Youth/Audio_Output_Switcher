#ifndef PayloadDir
  #define PayloadDir AddBackslash(SourcePath) + "..\obj\online-payload"
#endif
#define AppExe "AudioSwitcher.exe"
#define AppName "音频输出切换器"
#if FileExists(AddBackslash(PayloadDir) + "coreclr.dll") || FileExists(AddBackslash(PayloadDir) + "hostfxr.dll") || !FileExists(AddBackslash(PayloadDir) + AppExe)
  #error Publish the framework-dependent win-x64 app with Build-Online.ps1 first.
#endif
#define AppVersion GetStringFileInfo(AddBackslash(PayloadDir) + AppExe, "ProductVersion")
; Pin the executable and its digest together. Source: Microsoft's 10.0/releases.json.
#define DesktopVersion "10.0.16"
#define DesktopExe "windowsdesktop-runtime-" + DesktopVersion + "-win-x64.exe"
#define DesktopURL "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/" + DesktopVersion + "/" + DesktopExe
#define DesktopSHA256 "cb64d47d25e65b95d9a33acacabc8742bf432db2cc687e0642765566fc3a3fd3"

[Setup]
AppId={{718D783E-5BF3-466A-9630-BF4A74EB4DCC}
AppName={#AppName}
AppVersion={#AppVersion}
VersionInfoVersion={#GetVersionNumbersString(AddBackslash(PayloadDir) + AppExe)}
VersionInfoDescription={#AppName} 安装程序
DefaultDirName={localappdata}\Programs\AudioSwitcher
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.22000
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
SetupIconFile=..\Assets\AudioSwitcher.ico
UninstallDisplayIcon={app}\{#AppExe}
Compression=lzma2
SolidCompression=yes
OutputDir=..\dist
OutputBaseFilename=AudioSwitcher-Setup-{#AppVersion}-win-x64-online

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
zhcn.RuntimeInfo=需要 .NET 10 桌面运行时 (x64)。如未安装，安装程序将从微软下载约 57 MB，并请求管理员权限安装。
en.RuntimeInfo=Requires .NET 10 Desktop Runtime (x64). If missing, Setup downloads about 57 MB from Microsoft and requests administrator permission to install it.
zhcn.RuntimeDownload=正在下载 .NET 桌面运行时
en.RuntimeDownload=Downloading .NET Desktop Runtime
zhcn.RuntimeInstall=正在安装 .NET 桌面运行时
en.RuntimeInstall=Installing .NET Desktop Runtime
zhcn.RuntimeWait=请允许微软安装程序运行，并等待安装完成。
en.RuntimeWait=Allow the Microsoft installer to run and wait for it to finish.
zhcn.RuntimeCancelled=已取消安装 .NET 桌面运行时。请重试或退出安装。
en.RuntimeCancelled=.NET Desktop Runtime installation was cancelled. Retry or exit Setup.
zhcn.RuntimeFailure=无法完成 .NET 10 桌面运行时 (x64) 的检查或安装。请重试，或从下方地址手动安装后再次运行本安装包。
en.RuntimeFailure=Could not verify or install .NET 10 Desktop Runtime (x64). Retry, or install it from the link below and run Setup again.
zhcn.RuntimeRestart=微软安装程序要求重新启动。请重启 Windows 后再次运行本安装包。
en.RuntimeRestart=The Microsoft installer requires a restart. Restart Windows and run Setup again.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\AudioSwitcher.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\AudioSwitcher.deps.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PayloadDir}\AudioSwitcher.runtimeconfig.json"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: postinstall nowait skipifsilent

[Code]
var
  DownloadPage: TDownloadWizardPage;
  RuntimePage: TOutputMarqueeProgressWizardPage;
  ProbeExtracted: Boolean;

function SetEnvironmentVariable(Name, Value: String): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall setuponly';

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(CustomMessage('RuntimeDownload'), 'Microsoft .NET {#DesktopVersion} (x64)', nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;
  RuntimePage := CreateOutputMarqueeProgressPage(CustomMessage('RuntimeInstall'), CustomMessage('RuntimeWait'));
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo + NewLine + NewLine;
  if MemoTasksInfo <> '' then
    Result := Result + MemoTasksInfo + NewLine + NewLine;
  Result := Result + CustomMessage('RuntimeInfo');
end;

function DesktopRuntimeReady: Boolean;
var
  Previous: String;
  Code: Integer;
begin
  { Let the real x64 host resolve both frameworks, including side-by-side SDK installs. }
  if not ProbeExtracted then begin
    ExtractTemporaryFile('{#AppExe}');
    ExtractTemporaryFile('AudioSwitcher.dll');
    ExtractTemporaryFile('AudioSwitcher.deps.json');
    ExtractTemporaryFile('AudioSwitcher.runtimeconfig.json');
    ProbeExtracted := True;
  end;
  Previous := GetEnv('DOTNET_DISABLE_GUI_ERRORS');
  if not SetEnvironmentVariable('DOTNET_DISABLE_GUI_ERRORS', '1') then
    RaiseException('DOTNET_DISABLE_GUI_ERRORS');
  try
    if not Exec(ExpandConstant('{tmp}\{#AppExe}'), '--check-runtime', ExpandConstant('{tmp}'),
        SW_HIDE, ewWaitUntilTerminated, Code) then
      RaiseException(SysErrorMessage(Code));
  finally
    SetEnvironmentVariable('DOTNET_DISABLE_GUI_ERRORS', Previous);
  end;
  Log(Format('Desktop runtime probe: %d', [Code]));
  { Only install for a missing hostfxr, a missing framework or an incompatible major. }
  case Code of
    0: Result := True;
    -2147450749, -2147450730, 1: Result := False;
  else
    RaiseException(Format('AudioSwitcher --check-runtime: %d', [Code]));
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  RuntimeFile: String;
begin
  Result := '';
  try
    if DesktopRuntimeReady then exit;
    DownloadPage.Clear;
    DownloadPage.Add('{#DesktopURL}', '{#DesktopExe}', '{#DesktopSHA256}');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
      except
        if DownloadPage.AbortedByUser then begin
          Result := CustomMessage('RuntimeCancelled');
          exit;
        end;
        RaiseException(GetExceptionMessage);
      end;
    finally
      DownloadPage.Hide;
    end;

    RuntimeFile := ExpandConstant('{tmp}\{#DesktopExe}');
    RuntimePage.Show;
    try
      RuntimePage.Animate;
      { Keep the application per-user. Only the verified Microsoft installer elevates. }
      if not ShellExec('runas', RuntimeFile, '/install /quiet /norestart',
          ExpandConstant('{tmp}'), SW_SHOWNORMAL, ewWaitUntilTerminated, Code) then begin
        if Code = 1223 then begin
          Result := CustomMessage('RuntimeCancelled');
          exit;
        end;
        RaiseException(SysErrorMessage(Code));
      end;
      Log(Format('Desktop runtime installer: %d', [Code]));
      if Code = 3010 then begin
        NeedsRestart := True;
        Result := CustomMessage('RuntimeRestart');
        exit;
      end;
      if Code <> 0 then
        RaiseException(Format('{#DesktopExe}: %d', [Code]));
      if not DesktopRuntimeReady then
        RaiseException('Microsoft.WindowsDesktop.App 10.0 (x64)');
    finally
      RuntimePage.Hide;
    end;
  except
    Result := CustomMessage('RuntimeFailure') + #13#10 +
      'https://dotnet.microsoft.com/download/dotnet/10.0' + #13#10 + GetExceptionMessage;
    Log(Result);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usPostUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run',
        'AudioOutputSwitcher', Command) then
      if CompareText(Command, '"' + ExpandConstant('{app}\{#AppExe}') + '" --tray') = 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'AudioOutputSwitcher');
end;
