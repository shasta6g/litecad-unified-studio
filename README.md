# LiteCAD Unified Studio — Single All-in-One Windows Installer

Bundles **four live workspaces inside ONE single Windows application window** (`LiteCADUnified.exe`, using Win32 `SetParent` window docking + WebView2):
1. **LiteCAD Studio** (STEP-to-Parametric Feature Analyzer, FilletXpert, Drag Trim, `.sldprt`/`.sldasm`/VBA export)
2. **SolidCraft** (native Rust 3D parametric CAD embedded in Tab 2)
3. **LibreCAD** (native 2D AutoCAD DXF engine embedded in Tab 3)
4. **OrcaSlicer** (native 3D printer slicer embedded in Tab 4)

## Build the Single `LiteCAD_Unified_Setup.exe` (Zero Local Setup)
1. Push this unzipped folder to a GitHub repository.
2. Open **Actions → Build All-in-One LiteCAD Unified Setup EXE**.
3. Download **`LiteCAD_Unified_Setup.exe`** from the workflow artifacts and run it on Windows.

## Or Build Locally on Windows
Run `powershell -ExecutionPolicy Bypass -File .\Build_AllInOne_Installer.ps1` (requires .NET 8 SDK + Inno Setup 6).
