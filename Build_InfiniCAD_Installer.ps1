$ErrorActionPreference = "Stop"
Write-Host "=== InfiniCAD v0.1-beta — Slim Crash-Free Windows x64 Builder ===" -ForegroundColor Cyan

if (Test-Path "dist") { Remove-Item -Recurse -Force "dist" }
dotnet publish InfiniCAD.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist

if (-not (Test-Path "dist\assets\index.html") -and (Test-Path "index.html")) {
    New-Item -ItemType Directory -Force -Path "dist\assets" | Out-Null
    Copy-Item "index.html" "dist\assets\index.html" -Force
}

$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
$iscc = if ($isccCmd) { $isccCmd.Source } elseif (Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" } elseif (Test-Path "${env:ProgramFiles}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles}\Inno Setup 6\ISCC.exe" } else { $null }
if (-not $iscc) { throw "Inno Setup ISCC.exe not found" }
& $iscc "InfiniCAD.iss"
Write-Host ("Built InfiniCAD_Setup.exe: {0:N2} MB" -f ((Get-Item "installer\InfiniCAD_Setup.exe").Length / 1MB)) -ForegroundColor Green
