#ifndef PayloadDir
  #define PayloadDir AddBackslash(SourcePath) + "..\obj\installer-payload"
#endif
#define AppExe "AudioSwitcher.exe"
#define AppName "音频输出切换器"
#if !FileExists(AddBackslash(PayloadDir) + "coreclr.dll") || !FileExists(AddBackslash(PayloadDir) + "PresentationFramework.dll")
  #error Publish a self-contained Windows desktop payload before compiling the installer.
#endif
#define AppVersion GetStringFileInfo(AddBackslash(PayloadDir) + AppExe, "ProductVersion")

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
OutputBaseFilename=AudioSwitcher-Setup-{#AppVersion}-win-x64

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: postinstall nowait skipifsilent

[Code]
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
