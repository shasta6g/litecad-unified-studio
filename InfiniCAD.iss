[Setup]
AppName=InfiniCAD
AppVersion=0.2-beta (Rust)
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
OutputBaseFilename=InfiniCAD_Setup
Compression=lzma2/fast
SolidCompression=no
LZMANumBlockThreads=4
LZMAUseSeparateProcess=yes
ArchitecturesInstallIn64BitMode=x64compatible

[Messages]
SetupWindowTitle=InfiniCAD Setup
WelcomeLabel1=Welcome to InfiniCAD
WelcomeLabel2=Install the unified all-in-one CAD & 3D printing suite on Windows x64:%n%n  •  SolidCraft — Native 3D Parametric CAD%n  •  CADCraft — Native 2D DXF Drafting%n  •  OrcaSlicer — Native 3D Print Slicer%n  •  GridCraft — Native Auto-Updating & Editable BOM%n  •  Pure Rust Host · Liquid Glass Sidebar & Bridge%n%nEverything installs together in one clean step with no extra downloads.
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

procedure InitializeWizard();
var
  DarkMode: Integer;
begin
  // Enable Windows 11 Dark Title Bar for Material 3 / Liquid Glass look
  DarkMode := 1;
  try
    DwmSetWindowAttribute(WizardForm.Handle, 20, DarkMode, SizeOf(DarkMode));
  except
  end;

  // Clean Material 3 Dark Surface Palette (BGR hex) + Segoe UI Typography
  WizardForm.Font.Name := 'Segoe UI';
  WizardForm.Font.Size := 10;
  WizardForm.Font.Color := $00F9F5F1;

  WizardForm.Color := $001B100B;          // #0B101B obsidian glass surface
  WizardForm.MainPanel.Color := $00241711; // #111724 elevated glass header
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
  WizardForm.PageNameLabel.Font.Color := $00F8BD38; // #38BDF8 luminous cyan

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
  WizardForm.FinishedHeadingLabel.Font.Color := $0099D334; // #34D399 emerald
  WizardForm.FinishedLabel.Font.Color := $00E1D5CB;

  WizardForm.RunList.Color := $001B100B;
  WizardForm.RunList.Font.Color := $00F9F5F1;
end;
