$ErrorActionPreference = "SilentlyContinue"
foreach ($p in @("InfiniCAD", "LiteCADUnified")) { Get-Process -Name $p -ErrorAction SilentlyContinue | Stop-Process -Force }
foreach ($dir in @("${env:ProgramFiles}\InfiniCAD", "${env:ProgramFiles(x86)}\InfiniCAD", "${env:LOCALAPPDATA}\Programs\InfiniCAD", $PSScriptRoot) | Select-Object -Unique) {
    $u = Join-Path $dir "unins000.exe"
    if (Test-Path $u) { Start-Process -FilePath $u -ArgumentList "/VERYSILENT /NORESTART" -Wait }
}
foreach ($c in @("${env:LOCALAPPDATA}\InfiniCAD", "${env:APPDATA}\InfiniCAD", "${env:TEMP}\InfiniCAD", "${env:TEMP}\LiteCADUnified", "${env:USERPROFILE}\Desktop\InfiniCAD.lnk", "${env:PUBLIC}\Desktop\InfiniCAD.lnk")) {
    if (Test-Path $c) { Remove-Item -Path $c -Recurse -Force -ErrorAction SilentlyContinue }
}
Write-Host "InfiniCAD completely uninstalled." -ForegroundColor Green
