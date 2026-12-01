#ifndef AppVer
  #define AppVer "v0.2-beta"
#endif

[Setup]
AppId={{7B4E8A19-4F2C-4D9A-9E61-1F8C3B2A9012}
AppName=InfiniCAD
AppVersion={#AppVer}
AppPublisher=InfiniCAD Contributors
DefaultDirName={autopf}\InfiniCAD
DefaultGroupName=InfiniCAD
UninstallDisplayName=InfiniCAD (SolidCraft + CADCraft + OrcaSlicer + GridCraft BOM)
UninstallDisplayIcon={app}\InfiniCAD.exe
SetupIconFile=assets\infinicad.ico
WizardStyle=modern
WizardImageFile=assets\wizard_side.bmp
WizardSmallImageFile=assets\wizard_small.bmp
WizardImageStretch=yes
DisableWelcomePage=no
DisableProgramGroupPage=yes
Uninstallable=yes
OutputDir=installer
OutputBaseFilename=InfiniCAD_{#AppVer}_Setup
Compression=lzma2/fast
SolidCompression=no
LZMANumBlockThreads=4
LZMAUseSeparateProcess=yes
ArchitecturesInstallIn64BitMode=x64compatible

[Messages]
SetupWindowTitle=InfiniCAD Setup
WelcomeLabel1=Welcome to InfiniCAD
WelcomeLabel2=Install the Pure Rust all-in-one CAD, Drafting, Slicing & BOM suite on Windows x64:%n%n  •  SolidCraft — Native 3D Parametric CAD%n  •  CADCraft — Native 2D DXF/DWG Drafting%n  •  OrcaSlicer — Native 3D Print Slicer%n  •  GridCraft — Native Auto-Updating & Editable BOM%n  •  Project Folders with Ledger, Liquid Glass Sidebar & Sticky Notes%n%nAny previous InfiniCAD version is automatically uninstalled first while keeping all your saved projects safe.
FinishedHeadingLabel=InfiniCAD is Ready
FinishedLabel=InfiniCAD and all four native x64 engines (SolidCraft, CADCraft, OrcaSlicer, and GridCraft BOM) have been installed together.%n%nClick Finish to launch InfiniCAD.

[Files]
Source: "dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "Uninstall_InfiniCAD.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\InfiniCAD"; Filename: "{app}\InfiniCAD.exe"; IconFilename: "{app}\assets\infinicad.ico"
Name: "{group}\Uninstall InfiniCAD"; Filename: "{uninstallexe}"
Name: "{autodesktop}\InfiniCAD"; Filename: "{app}\InfiniCAD.exe"; IconFilename: "{app}\assets\infinicad.ico"

[UninstallDelete]
Type: filesandordirs; Name: "{localappdata}\InfiniCAD"
Type: filesandordirs; Name: "{userappdata}\InfiniCAD"
Type: filesandordirs; Name: "{tmp}\InfiniCAD"
Type: filesandordirs; Name: "{app}\InfiniCAD.exe.WebView2"
Type: filesandordirs; Name: "{app}\engines"

[Run]
Filename: "{app}\InfiniCAD.exe"; Description: "Launch InfiniCAD now"; Flags: nowait postinstall skipifsilent

[Code]
function DwmSetWindowAttribute(hwnd: HWND; dwAttribute: DWORD; var pvAttribute: Integer; cbAttribute: DWORD): HRESULT;
  external 'DwmSetWindowAttribute@dwmapi.dll stdcall delayload';

function GetPreviousUninstallString(): String;
var
  Keys: array[0..1] of String;
  I: Integer;
  S: String;
begin
  Result := '';
  // Check both new GUID AppId and legacy "InfiniCAD" AppId from v0.1.x - v0.2.22
  Keys[0] := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7B4E8A19-4F2C-4D9A-9E61-1F8C3B2A9012}_is1';
  Keys[1] := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\InfiniCAD_is1';
  for I := 0 to 1 do
  begin
    if RegQueryStringValue(HKLM, Keys[I], 'UninstallString', S) and (S <> '') then
    begin
      Result := S;
      Exit;
    end;
    if RegQueryStringValue(HKCU, Keys[I], 'UninstallString', S) and (S <> '') then
    begin
      Result := S;
      Exit;
    end;
  end;
end;

procedure CloseRunningInfiniCAD();
var
  ResultCode: Integer;
begin
  Exec('taskkill.exe', '/F /IM InfiniCAD.exe /IM solidcraft.exe /IM cadcraft.exe /IM orca-slicer.exe /IM gridcraft.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  UninstStr: String;
  ResultCode: Integer;
begin
  Result := '';
  CloseRunningInfiniCAD();
  UninstStr := GetPreviousUninstallString();
  if UninstStr <> '' then
  begin
    UninstStr := RemoveQuotes(UninstStr);
    if FileExists(UninstStr) then
    begin
      Exec(UninstStr, '/VERYSILENT /NORESTART /SUPPRESSMSGBOXES', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Sleep(1200);
    end;
  end;
end;

procedure InitializeWizard();
var
  DarkMode: Integer;
begin
  DarkMode := 1;
  try
    DwmSetWindowAttribute(WizardForm.Handle, 20, DarkMode, SizeOf(DarkMode));
  except
  end;

  WizardForm.Font.Name := 'Segoe UI';
  WizardForm.Font.Size := 10;
  WizardForm.Font.Color := $00F9F5F1;

  WizardForm.Color := $001B100B;
  WizardForm.MainPanel.Color := $00241711;
  WizardForm.InnerPage.Color := $001B100B;
  WizardForm.WelcomePage.Color := $001B100B;
  WizardForm.FinishedPage.Color := $001B100B;

  WizardForm.WelcomeLabel1.Font.Name := 'Segoe UI';
  WizardForm.WelcomeLabel1.Font.Size := 16;
  WizardForm.WelcomeLabel1.Font.Style := [fsBold];
  WizardForm.WelcomeLabel1.Font.Color := $00F9F5F1;

  WizardForm.WelcomeLabel2.Font.Name := 'Segoe UI';
  WizardForm.WelcomeLabel2.Font.Size := 10;
  WizardForm.WelcomeLabel2.Font.Color := $00E1D5CB;

  WizardForm.PageNameLabel.Font.Name := 'Segoe UI';
  WizardForm.PageNameLabel.Font.Size := 12;
  WizardForm.PageNameLabel.Font.Style := [fsBold];
  WizardForm.PageNameLabel.Font.Color := $00F8BD38;

  WizardForm.PageDescriptionLabel.Font.Color := $00E1D5CB;
  WizardForm.SelectDirLabel.Font.Color := $00E1D5CB;
  WizardForm.SelectDirBrowseLabel.Font.Color := $00B8A394;
  WizardForm.DiskSpaceLabel.Font.Color := $00F8BD38;

  WizardForm.DirEdit.Color := $002C1E15;
  WizardForm.DirEdit.Font.Color := $00F9F5F1;

  WizardForm.ReadyLabel.Font.Color := $00E1D5CB;
  WizardForm.ReadyMemo.Color := $00241711;
  WizardForm.ReadyMemo.Font.Color := $00F9F5F1;

  WizardForm.StatusLabel.Font.Color := $00F9F5F1;
  WizardForm.FilenameLabel.Font.Color := $00B8A394;

  WizardForm.FinishedHeadingLabel.Font.Name := 'Segoe UI';
  WizardForm.FinishedHeadingLabel.Font.Size := 16;
  WizardForm.FinishedHeadingLabel.Font.Style := [fsBold];
  WizardForm.FinishedHeadingLabel.Font.Color := $0099D334;
  WizardForm.FinishedLabel.Font.Color := $00E1D5CB;

  WizardForm.RunList.Color := $001B100B;
  WizardForm.RunList.Font.Color := $00F9F5F1;
end;
