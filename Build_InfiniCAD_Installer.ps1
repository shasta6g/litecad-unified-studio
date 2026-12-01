$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Write-Host "=== InfiniCAD v0.2-beta (Pure Rust) — All-in-One Windows x64 Builder ===" -ForegroundColor Cyan

if (Test-Path "dist") { Remove-Item -Recurse -Force "dist" }
if (Test-Path "installer") { Remove-Item -Recurse -Force "installer" }

# 1. Compile 100% Pure Rust InfiniCAD Host (Zero .NET!)
Write-Host "Compiling Pure Rust InfiniCAD.exe (cargo build --release)..." -ForegroundColor Cyan
cargo build --release
if ($LASTEXITCODE -ne 0) { throw "cargo build --release failed with exit code $LASTEXITCODE" }

New-Item -ItemType Directory -Force -Path "dist\assets" | Out-Null
Copy-Item "target\release\InfiniCAD.exe" "dist\InfiniCAD.exe" -Force
Copy-Item "assets\*" "dist\assets\" -Recurse -Force

$headers = @{ "User-Agent" = "InfiniCAD-Builder" }
if ($env:GITHUB_TOKEN) { $headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)" }

function Assert-PE64($exePath, $label) {
    if (-not $exePath -or -not (Test-Path $exePath)) { throw "Missing bundled executable for $label" }
    $bytes = [System.IO.File]::ReadAllBytes($exePath)
    $machine = [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 0x3C) + 4)
    if ($machine -ne 0x8664) { throw "$label ($exePath) is not x64 PE (got 0x$($machine.ToString('X4')))" }
    Write-Host "  [OK] $label verified native x64: $exePath" -ForegroundColor Green
}

Assert-PE64 "dist\InfiniCAD.exe" "InfiniCAD (Pure Rust)"

$tmpDir = Join-Path $env:TEMP "InfiniCAD_EngineDownloads"
New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null

# 2. Bundle SolidCraft (Pure Rust 3D CAD)
Write-Host "[1/4] Downloading & bundling native x64 SolidCraft..." -ForegroundColor Yellow
$scRel = Invoke-RestMethod "https://api.github.com/repos/tangency-labs/solidcraft/releases/latest" -Headers $headers
$scAsset = $scRel.assets | Where-Object { $_.name -eq "solidcraft-windows-x64-portable.zip" -or $_.name -match "^solidcraft-.*windows-x64-portable\.zip$" } | Select-Object -First 1
if (-not $scAsset) { throw "SolidCraft x64 portable zip not found" }
$scZip = Join-Path $tmpDir $scAsset.name
Invoke-WebRequest $scAsset.browser_download_url -OutFile $scZip -Headers $headers
$scDest = "dist\engines\solidcraft"
New-Item -ItemType Directory -Force -Path $scDest | Out-Null
& 7z x $scZip "-o$scDest" -y | Out-Null
Remove-Item $scZip -Force
$scExe = Get-ChildItem $scDest -Recurse -Filter "solidcraft.exe" | Where-Object { $_.Name -notmatch "cli" } | Select-Object -First 1 -ExpandProperty FullName
Assert-PE64 $scExe "SolidCraft"

# 3. Bundle CADCraft (Pure Rust 2D CAD)
Write-Host "[2/4] Downloading & bundling native x64 CADCraft..." -ForegroundColor Yellow
$ccRel = Invoke-RestMethod "https://api.github.com/repos/storytold/cadcraft/releases/latest" -Headers $headers
$ccAsset = $ccRel.assets | Where-Object { $_.name -match "^cadcraft-.*windows-x64-portable\.zip$" -or $_.name -eq "cadcraft-windows-x64-portable.zip" } | Select-Object -First 1
if (-not $ccAsset) { throw "CADCraft x64 portable zip not found" }
$ccZip = Join-Path $tmpDir $ccAsset.name
Invoke-WebRequest $ccAsset.browser_download_url -OutFile $ccZip -Headers $headers
$ccDest = "dist\engines\cadcraft"
New-Item -ItemType Directory -Force -Path $ccDest | Out-Null
& 7z x $ccZip "-o$ccDest" -y | Out-Null
Remove-Item $ccZip -Force
$ccExe = Get-ChildItem $ccDest -Recurse -Filter "cadcraft.exe" | Where-Object { $_.Name -notmatch "cli" } | Select-Object -First 1 -ExpandProperty FullName
Assert-PE64 $ccExe "CADCraft"

# 4. Bundle OrcaSlicer (3D Print Slicer)
Write-Host "[3/4] Downloading & bundling native x64 OrcaSlicer..." -ForegroundColor Yellow
$orRel = Invoke-RestMethod "https://api.github.com/repos/OrcaSlicer/OrcaSlicer/releases/latest" -Headers $headers
$orAsset = $orRel.assets | Where-Object { $_.name -match "Windows.*x64.*portable\.zip$" -and $_.name -notmatch "arm64" } | Select-Object -First 1
if (-not $orAsset) { throw "OrcaSlicer x64 portable zip not found" }
$orZip = Join-Path $tmpDir $orAsset.name
Invoke-WebRequest $orAsset.browser_download_url -OutFile $orZip -Headers $headers
$orDest = "dist\engines\orcaslicer"
New-Item -ItemType Directory -Force -Path $orDest | Out-Null
& 7z x $orZip "-o$orDest" -y | Out-Null
Remove-Item $orZip -Force
$orExe = Get-ChildItem $orDest -Recurse -Filter "orca-slicer.exe" | Select-Object -First 1 -ExpandProperty FullName
Assert-PE64 $orExe "OrcaSlicer"

# 5. Bundle GridCraft (Pure Rust Auto-Updating & Editable BOM Spreadsheet)
Write-Host "[4/4] Downloading & bundling native x64 GridCraft (BOM)..." -ForegroundColor Yellow
$gcRel = Invoke-RestMethod "https://api.github.com/repos/storytold/gridcraft/releases/latest" -Headers $headers
$gcAsset = $gcRel.assets | Where-Object { $_.name -match "^gridcraft-.*windows-x64-portable\.zip$" -or $_.name -eq "gridcraft-windows-x64-portable.zip" } | Select-Object -First 1
if (-not $gcAsset) { throw "GridCraft x64 portable zip not found" }
$gcZip = Join-Path $tmpDir $gcAsset.name
Invoke-WebRequest $gcAsset.browser_download_url -OutFile $gcZip -Headers $headers
$gcDest = "dist\engines\gridcraft"
New-Item -ItemType Directory -Force -Path $gcDest | Out-Null
& 7z x $gcZip "-o$gcDest" -y | Out-Null
Remove-Item $gcZip -Force
$gcExe = Get-ChildItem $gcDest -Recurse -Filter "gridcraft.exe" | Where-Object { $_.Name -notmatch "cli" } | Select-Object -First 1 -ExpandProperty FullName
Assert-PE64 $gcExe "GridCraft"

# 6. Compile All-in-One InfiniCAD_Setup.exe via Inno Setup
Write-Host "Compiling All-in-One InfiniCAD_Setup.exe via Inno Setup..." -ForegroundColor Cyan
$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
$iscc = if ($isccCmd) { $isccCmd.Source } elseif (Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" } elseif (Test-Path "${env:ProgramFiles}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles}\Inno Setup 6\ISCC.exe" } else { $null }
if (-not $iscc) { throw "Inno Setup ISCC.exe not found" }
$ver = if ($env:INFINICAD_VERSION) { $env:INFINICAD_VERSION } else { "v0.2-beta" }
& $iscc "/DAppVer=$ver" "InfiniCAD.iss"
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed with exit code $LASTEXITCODE" }
$outExe = "installer\InfiniCAD_${ver}_Setup.exe"
Write-Host ("Built Pure Rust All-in-One ${outExe}: {0:N2} MB" -f ((Get-Item $outExe).Length / 1MB)) -ForegroundColor Green
