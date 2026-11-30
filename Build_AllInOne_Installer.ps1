$ErrorActionPreference = "Stop"
Write-Host "=== LiteCAD Unified Studio — All-in-One Windows Installer Builder ===" -ForegroundColor Cyan

# 1. Publish unified C# WinForms/WebView2 host shell
dotnet publish LiteCADUnified.csproj -c Release -r win-x64 --self-contained false -o dist

# 2. Fetch official portable Windows builds of OrcaSlicer, LibreCAD, and SolidCraft into dist\engines\
New-Item -ItemType Directory -Force -Path "dist\engines\orcaslicer","dist\engines\librecad","dist\engines\solidcraft" | Out-Null

function Download-LatestGitHubZip($repo, $pattern, $destDir) {
    Write-Host "Fetching latest release from github.com/$repo ..." -ForegroundColor Yellow
    $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers @{ "User-Agent" = "LiteCAD-Builder" }
    $asset = $rel.assets | Where-Object { $_.name -match $pattern } | Select-Object -First 1
    if ($asset) {
        $z = Join-Path $env:TEMP $asset.name
        Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $z
        if ($z -match "\.zip$") { Expand-Archive -Path $z -DestinationPath $destDir -Force }
        else { Copy-Item $z $destDir }
        Write-Host "  Bundled $($asset.name) -> $destDir" -ForegroundColor Green
    } else {
        Write-Host "  No matching portable asset found for $repo ($pattern); download manually into $destDir." -ForegroundColor DarkYellow
    }
}

Download-LatestGitHubZip "OrcaSlicer/OrcaSlicer" "Windows.*portable.*\.zip$|Win64.*\.zip$" "dist\engines\orcaslicer"
Download-LatestGitHubZip "LibreCAD/LibreCAD" "Win.*\.zip$|Portable.*\.zip$" "dist\engines\librecad"
Download-LatestGitHubZip "tangency-labs/solidcraft" "win.*x64.*\.zip$|windows.*\.zip$" "dist\engines\solidcraft"

# 3. Compile single installable LiteCAD_Unified_Setup.exe via Inno Setup (if installed)
$iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (Test-Path $iscc) {
    & $iscc "LiteCAD_Unified.iss"
    Write-Host "`nSUCCESS! Single installer ready at: installer\LiteCAD_Unified_Setup.exe" -ForegroundColor Green
} else {
    Write-Host "`nBuilt portable all-in-one folder in .\dist\LiteCADUnified.exe! Install Inno Setup 6 to wrap into LiteCAD_Unified_Setup.exe." -ForegroundColor Yellow
}
