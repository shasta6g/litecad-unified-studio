[Setup]
AppName=InfiniCAD
AppVersion=0.1-beta
AppPublisher=InfiniCAD Contributors
DefaultDirName={autopf}\InfiniCAD
DefaultGroupName=InfiniCAD
UninstallDisplayName=InfiniCAD (SolidCraft + LibreCAD + OrcaSlicer)
UninstallDisplayIcon={app}\InfiniCAD.exe
SetupIconFile=assets\infinicad.ico
Uninstallable=yes
OutputDir=installer
OutputBaseFilename=InfiniCAD_Setup
Compression=lzma2/fast
SolidCompression=no
LZMANumBlockThreads=4
LZMAUseSeparateProcess=yes
ArchitecturesInstallIn64BitMode=x64compatible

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
Filename: "{app}\InfiniCAD.exe"; Description: "Launch InfiniCAD"; Flags: nowait postinstall skipifsilent
