# Fetches the latest official libmpv x64 Windows binary (libmpv-2.dll) into windows/app/Native/
# Requires 7z (or uses built-in Windows tar if supported) - downloads official shinchiro mpv-dev-x86_64 release.

$ErrorActionPreference = "Stop"
$nativeDir = Join-Path $PSScriptRoot "..\app\Native"
New-Item -ItemType Directory -Path $nativeDir -Force | Out-Null

$targetDll = Join-Path $nativeDir "libmpv-2.dll"
if (Test-Path $targetDll) {
    Write-Host "libmpv-2.dll is already present at $targetDll"
    exit 0
}

Write-Host "Querying GitHub API for latest shinchiro/mpv-winbuild-cmake x86_64 dev archive..."
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest" -Headers @{ "User-Agent" = "StreamHub-Builder" }
$asset = $release.assets | Where-Object { $_.name -match "^mpv-dev-x86_64-\d+.*\.7z$" } | Select-Object -First 1

if (-not $asset) {
    throw "Could not find mpv-dev-x86_64 release archive on GitHub."
}

$archivePath = Join-Path $env:TEMP $asset.name
Write-Host "Downloading $($asset.name) ($([math]::Round($asset.size / 1MB, 1)) MB)..."
curl.exe -fL $asset.browser_download_url -o $archivePath

$extractTemp = Join-Path $env:TEMP "mpv-dev-extract"
if (Test-Path $extractTemp) { Remove-Item -Recurse -Force $extractTemp }
New-Item -ItemType Directory -Path $extractTemp -Force | Out-Null

$sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
if ($sevenZip) {
    & 7z e $archivePath "-o$extractTemp" "libmpv-2.dll" -r -y | Out-Null
} else {
    # Fallback: try tar.exe (Windows 11 23H2+ libarchive supports .7z natively!)
    & tar.exe -xf $archivePath -C $extractTemp 2>$null
}

$foundDll = Get-ChildItem -Path $extractTemp -Filter "libmpv-2.dll" -Recurse | Select-Object -First 1
if (-not $foundDll) {
    throw "Extraction succeeded or tar ran, but libmpv-2.dll was not found. Install 7-Zip or extract libmpv-2.dll manually to windows/app/Native/libmpv-2.dll."
}

Copy-Item $foundDll.FullName -Destination $targetDll -Force
Remove-Item $archivePath -Force -ErrorAction SilentlyContinue
Remove-Item $extractTemp -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Successfully installed native libmpv-2.dll to $targetDll!"
