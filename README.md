# InfiniCAD (v0.x Beta)

A single Windows x64 desktop workspace combining three open-source engineering engines with a built-in STEP-to-Parametric analyzer.

## Download (Windows 10/11 x64)
- **[Download Latest `InfiniCAD_Setup.exe`](https://github.com/shasta6g/litecad-unified-studio/releases/latest)** — direct 1-click download from GitHub Releases (no account or Actions digging required).

## Included Engines & Forks
| Tab | Engine | Role | Fork / Upstream | License |
| --- | --- | --- | --- | --- |
| **InfiniCAD** | Built-in Bridge | STEP B-Rep feature analyzer, parametric variables & 1-click engine handoff | Built-in | MIT |
| **SolidCraft** | SolidCraft | Parametric 3D sketching, constraints & feature-timeline modeling | `shasta6g/solidcraft` (`tangency-labs/solidcraft`) | MIT / Apache-2.0 |
| **LibreCAD** | LibreCAD | 2D DXF/DWG drafting & laser/CNC formatting | `shasta6g/LibreCAD` (`LibreCAD/LibreCAD`) | GPL-2.0 |
| **OrcaSlicer** | OrcaSlicer | FDM 3D slicing, tree supports, calibration & G-code generation | `shasta6g/OrcaSlicer` (`OrcaSlicer/OrcaSlicer`) | AGPL-3.0 |

## Uninstall
Use Windows **Settings → Apps → InfiniCAD → Uninstall**, the **Uninstall InfiniCAD** Start Menu shortcut, or run `Uninstall_InfiniCAD.ps1` in the install folder to cleanly remove the app, cache, and shortcuts.

## Build Locally on Windows
```powershell
powershell -ExecutionPolicy Bypass -File .\Build_InfiniCAD_Installer.ps1
```
