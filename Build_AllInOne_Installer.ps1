$ErrorActionPreference = "Stop"
dotnet publish LiteCADUnified.csproj -c Release -r win-x64 --self-contained false -o dist
New-Item -ItemType Directory -Force -Path "dist\engines\orcaslicer","dist\engines\librecad","dist\engines\solidcraft" | Out-Null

function Download-LatestGitHubAsset($repo, $pattern, $destDir) {
    try {
        $headers = @{ "User-Agent" = "LiteCAD-Builder" }
        if ($env:GITHUB_TOKEN) { $headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)" }
        $rel = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers $headers
        $asset = $rel.assets | Where-Object { $_.name -match $pattern } | Select-Object -First 1
        if ($asset) {
            $z = Join-Path $env:TEMP $asset.name
            Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $z -Headers $headers
            if ($z -match "\.zip$") { Expand-Archive -Path $z -DestinationPath $destDir -Force } else { Copy-Item $z $destDir -Force }
            Write-Host "Bundled $($asset.name) -> $destDir"
        } else {
            Write-Host "No matching asset for $repo ($pattern) - continuing"
        }
    } catch {
        Write-Host "Warning: could not fetch $repo ($($_.Exception.Message)) - continuing"
    }
}

Download-LatestGitHubAsset "OrcaSlicer/OrcaSlicer" "Windows.*portable.*\.zip$|Win64.*\.zip$" "dist\engines\orcaslicer"
Download-LatestGitHubAsset "LibreCAD/LibreCAD" "Win.*\.zip$|Portable.*\.zip$|\.exe$" "dist\engines\librecad"
Download-LatestGitHubAsset "tangency-labs/solidcraft" "win.*x64.*\.zip$|windows.*\.zip$|\.exe$" "dist\engines\solidcraft"

$isccCmd = Get-Command iscc -ErrorAction SilentlyContinue
$iscc = if ($isccCmd) { $isccCmd.Source } elseif (Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" } elseif (Test-Path "${env:ProgramFiles}\Inno Setup 6\ISCC.exe") { "${env:ProgramFiles}\Inno Setup 6\ISCC.exe" } else { $null }
if (-not $iscc) { throw "Inno Setup ISCC.exe not found" }
& $iscc "LiteCAD_Unified.iss"
