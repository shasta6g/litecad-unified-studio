<#
.SYNOPSIS
  Cleanly uninstalls InfiniCAD, stops running processes, removes shortcuts, WebView2 cache, and temp files.
#>
$ErrorActionPreference = "SilentlyContinue"
Write-Host "=== Uninstalling InfiniCAD ===" -ForegroundColor Cyan

# 1. Stop InfiniCAD and any embedded engine processes launched from InfiniCAD's folder
foreach ($procName in @("InfiniCAD", "LiteCADUnified")) {
    Get-Process -Name $procName -ErrorAction SilentlyContinue | Stop-Process -Force
}

# 2. Run Inno Setup uninstaller silently if installed in Program Files or LocalAppData
$installDirs = @(
    "${env:ProgramFiles}\InfiniCAD",
    "${env:ProgramFiles(x86)}\InfiniCAD",
    "${env:LOCALAPPDATA}\Programs\InfiniCAD",
    $PSScriptRoot
) | Select-Object -Unique

foreach ($dir in $installDirs) {
    $unins = Join-Path $dir "unins000.exe"
    if (Test-Path $unins) {
        Write-Host "Running Windows uninstaller: $unins" -ForegroundColor Yellow
        Start-Process -FilePath $unins -ArgumentList "/VERYSILENT /NORESTART" -Wait
    }
}

# 3. Clean up remaining cache, WebView2 profile, temp exports, and shortcuts
$cleanupPaths = @(
    "${env:LOCALAPPDATA}\InfiniCAD",
    "${env:APPDATA}\InfiniCAD",
    "${env:TEMP}\InfiniCAD",
    "${env:TEMP}\LiteCADUnified",
    "${env:USERPROFILE}\Desktop\InfiniCAD.lnk",
    "${env:PUBLIC}\Desktop\InfiniCAD.lnk"
)
foreach ($p in $cleanupPaths) {
    if (Test-Path $p) {
        Remove-Item -Path $p -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "Removed $p" -ForegroundColor DarkGray
    }
}

Write-Host "InfiniCAD has been completely removed." -ForegroundColor Green
