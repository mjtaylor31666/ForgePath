param(
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$Tag,
    [string]$Manifest = "artifacts/ForgePath.json"
)
$ErrorActionPreference = 'Stop'
if ($Repository -notmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') { throw "Invalid repository name" }
if (-not (Test-Path $Manifest)) { throw "Build the plugin first." }
$plugin = Get-Content $Manifest -Raw | ConvertFrom-Json -AsHashtable
if ($plugin.InternalName -ne "ForgePath" -or -not $plugin.AssemblyVersion -or -not $plugin.DalamudApiLevel) {
    throw "Missing or invalid Dalamud-generated metadata."
}
if ($Tag -ne "v$($plugin.AssemblyVersion)") { throw "Release tag must match generated AssemblyVersion." }
$base = "https://github.com/$Repository"
$link = "$base/releases/download/$Tag/latest.zip"
$plugin.RepoUrl = $base
$plugin.DownloadLinkInstall = $link
$plugin.DownloadLinkUpdate = $link
$plugin.IsHide = $false
$plugin.IsTestingExclusive = $false
$plugin.DownloadCount = 0
$plugin.LastUpdate = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
# ConvertTo-Json -InputObject preserves the required array even for one plugin.
ConvertTo-Json -InputObject @($plugin) -Depth 20 | Set-Content pluginmaster.json -Encoding utf8
