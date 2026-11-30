$ErrorActionPreference = "Stop"
dotnet publish InfiniCAD.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o dist
New-Item -ItemType Directory -Force -Path "dist\engines\orcaslicer","dist\engines\librecad","dist\engines\solidcraft" | Out-Null
function Download-LatestGitHubAsset($repo, $pattern, $destDir) {
    try {
        $headers = @{ "User-Agent" = "InfiniCAD-Builder" }
        if ($env:GITHUB_TOKEN) { $headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)" }
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers $headers
        $asset = $rel.assets | Where-Object { $_.name -match $pattern -and $_.name -notmatch "arm64|aarch64|mac|darwin|linux|appimage|dmg|deb|rpm" } | Select-Object -First 1
        if ($asset) {
            $z = Join-Path $env:TEMP $asset.name
            Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $z -Headers $headers
            if ($z -match "\.zip$") { Expand-Archive -Path $z -DestinationPath $destDir -Force } else { Copy-Item $z $destDir -Force }
            Remove-Item $z -Force -ErrorAction SilentlyContinue
        }
    } catch { Write-Host "Warning: $repo ($($_.Exception.Message))" }
}
Download-LatestGitHubAsset "OrcaSlicer/OrcaSlicer" "Windows.*Win64.*\.zip$|Win64.*portable.*\.zip$|Windows.*portable.*\.zip$" "dist\engines\orcaslicer"
Download-LatestGitHubAsset "LibreCAD/LibreCAD" "Win.*\.zip$|Portable.*\.zip$" "dist\engines\librecad"
Download-LatestGitHubAsset "tangency-labs/solidcraft" "win.*x64.*\.zip$|x86_64.*windows.*\.zip$|windows.*\.zip$" "dist\engines\solidcraft"
Get-ChildItem -Path "dist" -Recurse -Include *.pdb,*.map,*.lib,*.exp,*.ilk -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue
Get-ChildItem -Path "dist\engines" -Recurse -Directory -Include "doc","docs","examples","samples","tests" -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Get-ChildItem -Path "dist\engines" -Recurse -Directory -Name "i18n" -ErrorAction SilentlyContinue | ForEach-Object {
    $d = Join-Path "dist\engines" $_
    Get-ChildItem -Path $d -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -notmatch "^en" } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
$iscc = if ($isccCmd) { $isccCmd.Source } elseif (Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" } elseif (Test-Path "${env:ProgramFiles}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles}\Inno Setup 6\ISCC.exe" } else { $null }
if (-not $iscc) { throw "ISCC.exe not found" }
& $iscc "InfiniCAD.iss"
