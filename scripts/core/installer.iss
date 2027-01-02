; musicApp's own installer, which also installs .NET. pack.ps1 passes the names and version.
#ifndef AppId
  #error Build this with pack.ps1
#endif
; The codename is on the second line of VERSION.
#define VersionFile FileOpen(AddBackslash(SourcePath) + "..\..\VERSION")
#expr FileRead(VersionFile)
#define Codename Trim(FileRead(VersionFile))
#expr FileClose(VersionFile)

; WPF -> Windows Desktop bundle, not core-only dotnet-runtime-*.
#define DotNetPrereqVersion "10.0.10"
#define DotNetPrereqFile "windowsdesktop-runtime-" + DotNetPrereqVersion + "-win-" + Arch + ".exe"
#define DotNetPrereqUrl "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/" + DotNetPrereqVersion + "/" + DotNetPrereqFile
#define DotNetPrereqRegArch Arch

[Setup]
AppId={#AppId}
AppName={#AppName}
UninstallDisplayName={#AppName} ({#Arch})
AppVersion={#AppVersion}
DisableDirPage=auto
AppPublisher={#AppPublisher}
AppPublisherURL={#AppURL}
AppSupportURL={#AppURL}
AppUpdatesURL={#AppURL}
DefaultDirName={localappdata}\{#AppName}
UninstallDisplayIcon={app}\{#AppExeName}
#if Arch == "x64"
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#elif Arch == "x86"
ArchitecturesAllowed=x86compatible
#else
ArchitecturesAllowed={#Arch}
ArchitecturesInstallIn64BitMode={#Arch}
#endif
DisableProgramGroupPage=yes
LicenseFile=..\..\LICENSE
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
OutputBaseFilename={#OutputName}
SetupIconFile=..\..\res\icon\musicApp Icon.ico
SolidCompression=yes
WizardStyle=classic dark

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=musicApp v{#AppVersion} ({#Codename}) installer

[CustomMessages]
CreateStartMenuIcon=Create Start Menu shortcut

[Tasks]
Name: "desktopicon"; Description: "Create Desktop shortcut"; GroupDescription: "{cm:AdditionalIcons}"
Name: "startmenuicon"; Description: "{cm:CreateStartMenuIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "dotnetdesktop10"; Description: ".NET 10.0 Desktop Runtime"; GroupDescription: "Install Dependencies"

[Files]
Source: "..\..\publish\build\windows-{#Arch}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(AppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
const
  PBM_SETBKCOLOR  = $0408;
  PBM_SETBARCOLOR = $0409;
  ProgressBarFillColor = $995370;
  ProgressBarBgColor = $2D2D2D;

#include "SetupDotNetPrereq.inc"

procedure InitializeWizard();
begin
  InitDotNetPrereqPages;
  WizardForm.LicenseAcceptedRadio.Checked := True;
  DotNetPrereqDeselectRuntimeTaskIfSatisfied;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  DotNetPrereqOnCurPageChanged(CurPageID);
end;

// Windows can't delete a program while it runs. Uninstalling would leave it behind with no way to remove it.
function IsAppRunning: Boolean;
var
  Exe: TFileStream;
begin
  Result := False;
  if not FileExists(ExpandConstant('{app}\{#AppExeName}')) then
    Exit;
  try
    Exe := TFileStream.Create(ExpandConstant('{app}\{#AppExeName}'), fmOpenReadWrite);
    Exe.Free;
  except
    Result := True;
  end;
end;

function InitializeUninstall: Boolean;
begin
  Result := True;
  while Result and IsAppRunning do
    Result := SuppressibleMsgBox('{#AppName} is still running. Close it, then click OK.', mbError, MB_OKCANCEL, IDCANCEL) = IDOK;
end;
