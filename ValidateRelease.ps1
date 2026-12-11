param(
    [string]$Tag
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
[xml]$project = Get-Content (Join-Path $root 'LevelingBuddy.csproj') -Raw
$version = [string]$project.Project.PropertyGroup.Version
if ($Tag -and ($Tag -replace '^v', '') -ne $version) {
    throw "Release tag '$Tag' does not match project version '$version'."
}

$repository = @(Get-Content (Join-Path $root 'repo.json') -Raw | ConvertFrom-Json)
if ($repository.Count -ne 1 -or $repository[0].InternalName -ne 'LevelingBuddy') {
    throw 'repo.json must contain exactly one LevelingBuddy entry.'
}
$entry = $repository[0]
$packageDirectory = Join-Path $root 'bin\Release\LevelingBuddy'
$manifest = Get-Content (Join-Path $packageDirectory 'LevelingBuddy.json') -Raw | ConvertFrom-Json
if ($manifest.InternalName -ne $entry.InternalName -or
    $manifest.AssemblyVersion -ne "$version.0" -or
    $entry.AssemblyVersion -ne $manifest.AssemblyVersion -or
    $entry.DalamudApiLevel -ne $manifest.DalamudApiLevel) {
    throw 'Release version, internal name, or Dalamud API level does not match the repository feed.'
}
if ($manifest.IconUrl -ne $entry.IconUrl -or
    $manifest.IconUrl -ne 'https://raw.githubusercontent.com/BubbaCodes/LevelingBuddy/main/images/icon.png' -or
    $manifest.RepoUrl -ne $entry.RepoUrl -or
    $entry.RepoUrl -ne 'https://github.com/BubbaCodes/LevelingBuddy') {
    throw 'Release repository or icon URLs are missing or inconsistent.'
}
$download = 'https://github.com/BubbaCodes/LevelingBuddy/releases/latest/download/LevelingBuddy.zip'
foreach ($property in @('DownloadLinkInstall', 'DownloadLinkTesting', 'DownloadLinkUpdate')) {
    if ($entry.$property -ne $download) {
        throw "Incorrect $property in repo.json."
    }
}
if ($entry.IsHide -or $entry.IsTestingExclusive) {
    throw 'The release must be visible and installable through the normal custom repository feed.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$packagePath = Join-Path $packageDirectory 'latest.zip'
$archive = [System.IO.Compression.ZipFile]::OpenRead($packagePath)
try {
    $entries = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    foreach ($required in @('LevelingBuddy.dll', 'LevelingBuddy.json', 'LevelingBuddy.deps.json')) {
        if ($entries -notcontains $required) {
            throw "Release ZIP is missing $required."
        }
    }
    $reader = [System.IO.StreamReader]::new($archive.GetEntry('LevelingBuddy.json').Open())
    try {
        $packedManifest = $reader.ReadToEnd() | ConvertFrom-Json
        if ($packedManifest.AssemblyVersion -ne $manifest.AssemblyVersion -or
            $packedManifest.IconUrl -ne $entry.IconUrl -or
            $packedManifest.InternalName -ne $entry.InternalName -or
            $packedManifest.DalamudApiLevel -ne $entry.DalamudApiLevel) {
            throw 'Manifest inside the release ZIP does not match the repository feed.'
        }
    } finally {
        $reader.Dispose()
    }
} finally {
    $archive.Dispose()
}

$sourceIcon = Get-FileHash (Join-Path $root 'images\icon.png') -Algorithm SHA256
$packagedIcon = Get-FileHash (Join-Path $packageDirectory 'images\icon.png') -Algorithm SHA256
if ($sourceIcon.Hash -ne $packagedIcon.Hash) {
    throw 'Release icon does not match the source icon.'
}
Write-Output "Validated Leveling Buddy $version for Dalamud API $($manifest.DalamudApiLevel)."
