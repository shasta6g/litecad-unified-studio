# InfiniCAD (LiteCAD Unified Studio)

**[Download Latest Windows x64 Installer (`InfiniCAD_Setup.exe`)](https://github.com/shasta6g/litecad-unified-studio/releases/latest/download/InfiniCAD_Setup.exe)**

A single Windows desktop workspace that brings together three proven open-source engineering tools alongside a built-in STEP-to-Parametric analyzer:

| Tab | Engine | Role | Upstream / Fork | License |
| --- | --- | --- | --- | --- |
| **STEP & Bridge** | LiteCAD Bridge | STEP B-Rep feature analyzer, parametric variables, and 1-click file handoff | Built-in | MIT |
| **3D CAD** | SolidCraft | Parametric 3D sketching, constraints, and feature-timeline modeling | `shasta6g/solidcraft` (fork of `tangency-labs/solidcraft`) | MIT / Apache-2.0 |
| **2D DXF** | LibreCAD | Industrial 2D DXF/DWG drafting and laser/CNC formatting | `shasta6g/LibreCAD` (fork of `LibreCAD/LibreCAD`) | GPL-2.0 |
| **3D Slicer** | OrcaSlicer | Full FDM slicing, tree supports, calibration, and G-code generation | `shasta6g/OrcaSlicer` (fork of `OrcaSlicer/OrcaSlicer`) | AGPL-3.0 |

## Download & Install (Windows 10/11 x64)
1. Download **`InfiniCAD_Setup.exe`** using the Latest Release link at the top of this page.
2. Run **`InfiniCAD_Setup.exe`** to install InfiniCAD and all bundled engines.
3. To uninstall cleanly, use **Uninstall InfiniCAD** from the Start Menu or run `Uninstall_InfiniCAD.ps1`.

## Build Locally on Windows
Requires the .NET 8 SDK and Inno Setup 6:
```powershell
powershell -ExecutionPolicy Bypass -File .\Build_InfiniCAD_Installer.ps1
```
Output: `installer\InfiniCAD_Setup.exe`.
