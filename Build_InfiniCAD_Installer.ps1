$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Write-Host "=== InfiniCAD v0.1-beta — All-in-One Windows x64 Builder (InfiniCAD + SolidCraft + LibreCAD + OrcaSlicer) ===" -ForegroundColor Cyan

if (Test-Path "dist") { Remove-Item -Recurse -Force "dist" }
if (Test-Path "installer") { Remove-Item -Recurse -Force "installer" }

# 1. Build InfiniCAD Host (win-x64)
dotnet publish InfiniCAD.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist

if (-not (Test-Path "dist\assets\index.html") -and (Test-Path "assets\index.html")) {
    New-Item -ItemType Directory -Force -Path "dist\assets" | Out-Null
    Copy-Item "assets\*" "dist\assets\" -Recurse -Force
}

$headers = @{ "User-Agent" = "InfiniCAD-Builder" }
if ($env:GITHUB_TOKEN) { $headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)" }

function Assert-PE64($exePath, $label) {
    if (-not $exePath -or -not (Test-Path $exePath)) { throw "Missing bundled executable for $label" }
    $bytes = [System.IO.File]::ReadAllBytes($exePath)
    $machine = [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 4)
    if ($machine -ne 0x8664) { throw "$label ($exePath) is not x64 PE (got 0x$($machine.ToString('X4')))" }
    Write-Host "  [OK] $label verified native x64: $exePath" -ForegroundColor Green
}

$tmpDir = Join-Path $env:TEMP "InfiniCAD_EngineDownloads"
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

# 2. Bundle Full Native Windows x64 SolidCraft
Write-Host "[1/3] Downloading & bundling full native x64 SolidCraft..." -ForegroundColor Yellow
$scRel = Invoke-RestMethod "https://api.github.com/repos/tangency-labs/solidcraft/releases/latest" -Headers $headers
$scAsset = $scRel.assets | Where-Object { $_.name -eq "solidcraft-windows-x64-portable.zip" -or $_.name -match "^solidcraft-.*windows-x64-portable\.zip$" } | Select-Object -First 1
if (-not $scAsset) { throw "Could not find SolidCraft Windows x64 portable zip in latest release" }
$scZip = Join-Path $tmpDir $scAsset.name
Invoke-WebRequest $scAsset.browser_download_url -OutFile $scZip -Headers $headers
$scDest = "dist\engines\solidcraft"
New-Item -ItemType Directory -Force -Path $scDest | Out-Null
& 7z x $scZip "-o$scDest" -y | Out-Null
Remove-Item $scZip -Force
$scExe = Get-ChildItem $scDest -Recurse -Filter "solidcraft.exe" | Where-Object { $_.Name -notmatch "cli" } | Select-Object -First 1 -ExpandProperty FullName
Assert-PE64 $scExe "SolidCraft"

# 3. Bundle Full Native Windows x64 LibreCAD
Write-Host "[2/3] Downloading & bundling full native x64 LibreCAD..." -ForegroundColor Yellow
$lcRel = Invoke-RestMethod "https://api.github.com/repos/LibreCAD/LibreCAD/releases/latest" -Headers $headers
$lcAsset = $lcRel.assets | Where-Object { $_.name -match "win64.*msvc\.exe$" } | Select-Object -First 1
if (-not $lcAsset) { $lcAsset = $lcRel.assets | Where-Object { $_.name -match "win64.*\.exe$" } | Select-Object -First 1 }
if (-not $lcAsset) { throw "Could not find LibreCAD win64 installer in latest release" }
$lcInstaller = Join-Path $tmpDir $lcAsset.name
Invoke-WebRequest $lcAsset.browser_download_url -OutFile $lcInstaller -Headers $headers
$lcDest = "dist\engines\librecad"
New-Item -ItemType Directory -Force -Path $lcDest | Out-Null
& 7z x $lcInstaller "-o$lcDest" -y | Out-Null
Remove-Item (Join-Path $lcDest '$PLUGINSDIR') -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item (Join-Path $lcDest 'Uninstall.exe') -Force -ErrorAction SilentlyContinue
$lcExe = Get-ChildItem $lcDest -Recurse -Filter "LibreCAD.exe" | Select-Object -First 1 -ExpandProperty FullName
if (-not $lcExe) {
    $absLcDest = (Resolve-Path $lcDest).Path
    Start-Process -FilePath $lcInstaller -ArgumentList "/S /D=$absLcDest" -Wait
    $lcExe = Get-ChildItem $lcDest -Recurse -Filter "LibreCAD.exe" | Select-Object -First 1 -ExpandProperty FullName
}
Remove-Item $lcInstaller -Force
Assert-PE64 $lcExe "LibreCAD"

# 4. Bundle Full Native Windows x64 OrcaSlicer
Write-Host "[3/3] Downloading & bundling full native x64 OrcaSlicer..." -ForegroundColor Yellow
$orRel = Invoke-RestMethod "https://api.github.com/repos/OrcaSlicer/OrcaSlicer/releases/latest" -Headers $headers
$orAsset = $orRel.assets | Where-Object { $_.name -match "Windows.*x64.*portable\.zip$" -and $_.name -notmatch "arm64" } | Select-Object -First 1
if (-not $orAsset) { throw "Could not find OrcaSlicer Windows x64 portable zip in latest release" }
$orZip = Join-Path $tmpDir $orAsset.name
Invoke-WebRequest $orAsset.browser_download_url -OutFile $orZip -Headers $headers
$orDest = "dist\engines\orcaslicer"
New-Item -ItemType Directory -Force -Path $orDest | Out-Null
& 7z x $orZip "-o$orDest" -y | Out-Null
Remove-Item $orZip -Force
$orExe = Get-ChildItem $orDest -Recurse -Filter "orca-slicer.exe" | Select-Object -First 1 -ExpandProperty FullName
Assert-PE64 $orExe "OrcaSlicer"

# 5. Compile All-in-One InfiniCAD_Setup.exe via Inno Setup
Write-Host "Compiling All-in-One InfiniCAD_Setup.exe via Inno Setup..." -ForegroundColor Cyan
$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
$iscc = if ($isccCmd) { $isccCmd.Source } elseif (Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" } elseif (Test-Path "${env:ProgramFiles}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles}\Inno Setup 6\ISCC.exe" } else { $null }
if (-not $iscc) { throw "Inno Setup ISCC.exe not found" }
& $iscc "InfiniCAD.iss"
Write-Host ("Built All-in-One InfiniCAD_Setup.exe: {0:N2} MB" -f ((Get-Item "installer\InfiniCAD_Setup.exe").Length / 1MB)) -ForegroundColor Green
