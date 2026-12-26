param(
    [string]$DalamudHome,
    [switch]$SkipTests
)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path -Parent $PSScriptRoot)
if ($DalamudHome) { $env:DALAMUD_HOME = $DalamudHome }
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw "Install the .NET 10 SDK before building."
}
if (-not $SkipTests) {
    dotnet run --project Tests/ForgePath.Tests.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw "Planner tests failed." }
}
dotnet build ForgePath/ForgePath.csproj -c Release -p:Platform=x64
if ($LASTEXITCODE -ne 0) { throw "Plugin compilation failed." }

$package = Get-ChildItem ForgePath/bin -Recurse -File -Filter latest.zip |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $package) { throw "The Dalamud packager did not create latest.zip. Check the build output." }
$manifest = Get-ChildItem ForgePath/bin -Recurse -File -Filter ForgePath.json |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $manifest) { throw "The Dalamud packager did not create ForgePath.json." }
New-Item artifacts -ItemType Directory -Force | Out-Null
Copy-Item $package.FullName artifacts/latest.zip -Force
Copy-Item $manifest.FullName artifacts/ForgePath.json -Force

# Inspect the actual packed binary and manifest. Do not publish source-only archives as plugins.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path artifacts/latest.zip).Path)
try {
    if (-not ($zip.Entries | Where-Object { $_.Name -eq 'ForgePath.dll' })) { throw "Missing ForgePath.dll in package." }
    if (-not ($zip.Entries | Where-Object { $_.Name -eq 'ForgePath.json' })) { throw "Missing ForgePath.json in package." }
} finally { $zip.Dispose() }
Write-Host "Verified plugin package: artifacts/latest.zip"
