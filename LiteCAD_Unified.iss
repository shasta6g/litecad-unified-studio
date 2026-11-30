[Setup]
AppName=LiteCAD Unified Studio
AppVersion=1.0
DefaultDirName={autopf}\LiteCAD Unified Studio
DefaultGroupName=LiteCAD Unified Studio
OutputDir=installer
OutputBaseFilename=LiteCAD_Unified_Setup
Compression=lzma2
SolidCompression=yes
ArchitecturesInstallIn64BitMode=x64compatible

[Files]
Source: "dist\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\LiteCAD Unified Studio"; Filename: "{app}\LiteCADUnified.exe"
Name: "{autodesktop}\LiteCAD Unified Studio"; Filename: "{app}\LiteCADUnified.exe"

[Run]
Filename: "{app}\LiteCADUnified.exe"; Description: "Launch LiteCAD Unified Studio"; Flags: nowait postinstall skipifsilent
