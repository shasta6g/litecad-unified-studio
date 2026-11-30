# LiteCAD Unified Studio

A single Windows desktop workspace that brings together three proven open-source engineering tools alongside a built-in STEP-to-Parametric analyzer:

| Tab | Engine | Role | Upstream / Fork | License |
| --- | --- | --- | --- | --- |
| **STEP & Bridge** | LiteCAD Bridge | STEP B-Rep feature analyzer, parametric variables, and 1-click file handoff | Built-in | MIT |
| **3D CAD** | SolidCraft | Parametric 3D sketching, constraints, and feature-timeline modeling | `shasta6g/solidcraft` (fork of `tangency-labs/solidcraft`) | MIT / Apache-2.0 |
| **2D DXF** | LibreCAD | Industrial 2D DXF/DWG drafting and laser/CNC formatting | `shasta6g/LibreCAD` (fork of `LibreCAD/LibreCAD`) | GPL-2.0 |
| **3D Slicer** | OrcaSlicer | Full FDM slicing, tree supports, calibration, and G-code generation | `shasta6g/OrcaSlicer` (fork of `OrcaSlicer/OrcaSlicer`) | AGPL-3.0 |

## Download & Install (Windows 10/11)
1. Open the **Actions** tab and select the latest green **Build & Test LiteCAD Unified Setup EXE** run.
2. Under **Artifacts**, download **LiteCAD-Unified-Setup-Windows**.
3. Run **`LiteCAD_Unified_Setup.exe`** to install the unified app and all bundled engines.

## Build Locally on Windows
Requires the .NET 8 SDK and Inno Setup 6:
```powershell
powershell -ExecutionPolicy Bypass -File .\Build_AllInOne_Installer.ps1
```
Output: `installer\LiteCAD_Unified_Setup.exe`.
