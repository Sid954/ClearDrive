# Builds both release downloads for ClearDrive into .\release:
#   ClearDrive-Setup-<version>.exe      Windows installer (Inno Setup 6, per-user, no admin prompt)
#   ClearDrive-Portable-<version>.zip   portable single-file exe + README.txt
#   SHA256SUMS.txt                      hashes of both files
#
# Usage (from anywhere):
#   powershell -ExecutionPolicy Bypass -File packaging\package.ps1
#   powershell -ExecutionPolicy Bypass -File packaging\package.ps1 -Version 1.0.1 -SkipPublish
#   powershell -ExecutionPolicy Bypass -File packaging\package.ps1 -Lite     # framework-dependent exe (needs .NET 8 Desktop Runtime)
#
# Needs: .NET 8 SDK (dotnet), Inno Setup 6 (ISCC.exe in %LOCALAPPDATA%\Programs\Inno Setup 6,
# Program Files (x86)\Inno Setup 6 or Program Files\Inno Setup 6).
# The publish step uses the network (NuGet for single-file runtime packs); the app itself
# only goes online for its opt-in update check against GitHub releases.
param(
    [string]$Version = "1.0.1",
    [switch]$SkipPublish,
    [switch]$Lite
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$dotnet = $null
foreach ($c in @("$env:LOCALAPPDATA\dotnet8\dotnet.exe", (Get-Command dotnet -ErrorAction SilentlyContinue).Source)) {
    if ($c -and (Test-Path $c)) { $dotnet = $c; break }
}
if (-not $dotnet) { throw "dotnet SDK 8 was not found." }
$dotnet = (Resolve-Path $dotnet).Path

$iscc = $null
foreach ($c in @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe")) {
    if ($c -and (Test-Path $c)) { $iscc = $c; break }
}
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) was not found. Install it from https://jrsoftware.org/isdl.php and run this script again." }

$release = Join-Path $root "release"
New-Item -ItemType Directory -Force -Path $release | Out-Null

# 1. Publish the exe the installer and portable zip ship.
$outDir = if ($Lite) { "dist-lite" } else { "dist" }
if (-not $SkipPublish) {
    Write-Host "Publishing ClearDrive $Version ($(if ($Lite) { 'framework-dependent' } else { 'self-contained single file' })) ..."
    $pubArgs = @(
        "publish", "src\ClearDrive.App\ClearDrive.App.csproj",
        "-c", "Release", "-r", "win-x64",
        "--self-contained", $(if ($Lite) { "false" } else { "true" }),
        "-p:PublishSingleFile=true",
        "-p:Version=$Version",
        "-o", $outDir,
        "--source", "https://api.nuget.org/v3/index.json"
    )
    if (-not $Lite) {
        $pubArgs += "-p:IncludeNativeLibrariesForSelfExtract=true"
        $pubArgs += "-p:EnableCompressionInSingleFile=true"
    }
    & $dotnet @pubArgs
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }
    Get-ChildItem (Join-Path $root $outDir) -Filter *.pdb -ErrorAction SilentlyContinue | Remove-Item -Force
}
$exe = Join-Path $root "$outDir\ClearDrive.exe"
if (-not (Test-Path $exe)) { throw "Published exe not found: $exe (run without -SkipPublish first)." }

# 2. Portable zip: top-level ClearDrive-Portable-<version>\ folder with the exe + README.
$portableName = "ClearDrive-Portable-$Version"
$stageRoot = Join-Path $release "_stage"
$stage = Join-Path $stageRoot $portableName
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
Copy-Item $exe (Join-Path $stage "ClearDrive.exe")
Copy-Item (Join-Path $PSScriptRoot "portable-README.txt") (Join-Path $stage "README.txt")
# Replace the version in the README heading so it always matches the zip.
$readme = Join-Path $stage "README.txt"
$text = [regex]::Replace([IO.File]::ReadAllText($readme), '^ClearDrive [0-9.]+', "ClearDrive $Version", 1)
[IO.File]::WriteAllText($readme, $text, (New-Object System.Text.UTF8Encoding($false)))
$zip = Join-Path $release "$portableName.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $stageRoot -Recurse -Force

# 3. Installer.
Write-Host "Compiling installer with Inno Setup ..."
$setup = Join-Path $release "ClearDrive-Setup-$Version.exe"
if (Test-Path $setup) { Remove-Item $setup -Force }
& $iscc "/DMyAppVersion=$Version" "/DMySourceExe=..\$outDir\ClearDrive.exe" (Join-Path $root "installer\ClearDrive.iss") | ForEach-Object { "  $_" }
if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup)) { throw "ISCC failed." }

# 4. Checksums.
$lines = @()
foreach ($f in @($setup, $zip)) {
    $h = (Get-FileHash -Path $f -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines += "$h *$(Split-Path -Leaf $f)"
}
$sums = Join-Path $release "SHA256SUMS.txt"
[IO.File]::WriteAllLines($sums, $lines, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ""
Write-Host "Release files in $release :"
foreach ($f in @($setup, $zip, $sums)) {
    $i = Get-Item $f
    Write-Host ("  {0,-36} {1,10:N0} bytes" -f $i.Name, $i.Length)
}
Get-Content $sums | ForEach-Object { Write-Host "  $_" }
