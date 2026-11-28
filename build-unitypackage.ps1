# Builds dist/FuryPlusPlus-<version>.unitypackage from com.furyplusplus.addon.
# 1. Writes stable .meta files beside the sources (GUID = MD5 of the relative path, so
#    re-exports and manual installs share GUIDs).
# 2. Stages <guid>/{asset,asset.meta,pathname} entries and gzip-tars them.
# 3. Adds an empty placeholder for every script removed from the package in its git history.
#    Importing a .unitypackage never deletes files, so an update imported over an older version
#    would keep old scripts that no longer compile against the new code. A placeholder has the
#    removed script's path and GUID, so the import overwrites the old file with an empty one.

$ErrorActionPreference = 'Stop'

$repo = $PSScriptRoot
$src = Join-Path $repo 'com.furyplusplus.addon'
$tempRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$staging = [System.IO.Path]::GetFullPath(
    (Join-Path $tempRoot 'furyplusplus-unitypackage-staging')
)
if (-not $staging.StartsWith($tempRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Staging path escaped the temporary directory: $staging"
}
$pkgRoot = 'Packages/com.furyplusplus.addon'

$version = (Get-Content (Join-Path $src 'package.json') -Raw | ConvertFrom-Json).version
$dist = Join-Path $repo 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$out = Join-Path $dist "FuryPlusPlus-$version.unitypackage"

function Get-Guid([string]$relPath) {
    $md5 = [System.Security.Cryptography.MD5]::Create()
    $bytes = $md5.ComputeHash([System.Text.Encoding]::UTF8.GetBytes("com.furyplusplus.addon:" + $relPath))
    ($bytes | ForEach-Object { $_.ToString('x2') }) -join ''
}

function Get-MetaBody([string]$relPath, [bool]$isFolder) {
    $guid = Get-Guid $relPath
    # Unity's canonical meta form: trailing space after empty-valued keys, trailing newline.
    # Unity's YAML parser rejects the file otherwise ("Expect ':' between key and value").
    $tail = "  externalObjects: {}`n  userData: `n  assetBundleName: `n  assetBundleVariant: `n"
    if ($isFolder) {
        return "fileFormatVersion: 2`nguid: $guid`nfolderAsset: yes`nDefaultImporter:`n$tail"
    }
    switch -Regex ($relPath) {
        '\.cs$' {
            return "fileFormatVersion: 2`nguid: $guid`nMonoImporter:`n  externalObjects: {}`n  serializedVersion: 2`n  defaultReferences: []`n  executionOrder: 0`n  icon: {instanceID: 0}`n  userData: `n  assetBundleName: `n  assetBundleVariant: `n"
        }
        '\.asmdef$' {
            return "fileFormatVersion: 2`nguid: $guid`nAssemblyDefinitionImporter:`n$tail"
        }
        'package\.json$' {
            return "fileFormatVersion: 2`nguid: $guid`nPackageManifestImporter:`n$tail"
        }
        default {
            return "fileFormatVersion: 2`nguid: $guid`nTextScriptImporter:`n$tail"
        }
    }
}

# Relative paths (forward slashes) of everything in the package. Folders need entries too
# (except the package root itself, which Unity mounts via package.json and has no meta).
$folders = Get-ChildItem $src -Recurse -Directory | ForEach-Object {
    $_.FullName.Substring($src.Length + 1).Replace('\', '/')
} | Sort-Object
$files = Get-ChildItem $src -Recurse -File | Where-Object { $_.Name -notlike '*.meta' } | ForEach-Object {
    $_.FullName.Substring($src.Length + 1).Replace('\', '/')
}

if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
New-Item -ItemType Directory -Force $staging | Out-Null

function Add-Entry([string]$relPath, [bool]$isFolder) {
    $guid = Get-Guid $relPath
    $dir = Join-Path $staging $guid
    New-Item -ItemType Directory -Force $dir | Out-Null

    $meta = Get-MetaBody $relPath $isFolder
    # Write .meta beside the source too, so manual Packages/ copies share the same GUIDs.
    $metaSrcPath = Join-Path $src ($relPath.Replace('/', '\') + '.meta')
    [System.IO.File]::WriteAllText($metaSrcPath, $meta)

    [System.IO.File]::WriteAllText((Join-Path $dir 'pathname'), "$pkgRoot/$relPath")
    [System.IO.File]::WriteAllText((Join-Path $dir 'asset.meta'), $meta)
    if (-not $isFolder) {
        Copy-Item (Join-Path $src ($relPath.Replace('/', '\'))) (Join-Path $dir 'asset')
    }
}

foreach ($f in $folders) { Add-Entry $f $true }
foreach ($f in $files) { Add-Entry $f $false }

# Scripts removed from the package on the released line (HEAD's history) that don't exist now.
$removed = @()
if (Get-Command git -ErrorAction SilentlyContinue) {
    $deleted = git -C $repo log --diff-filter=D --name-only --format= -- com.furyplusplus.addon
    if ($LASTEXITCODE -ne 0) { throw "git log failed with exit code $LASTEXITCODE" }
    $removed = @($deleted | Where-Object { $_ -like 'com.furyplusplus.addon/*.cs' } |
        ForEach-Object { $_.Substring('com.furyplusplus.addon/'.Length) } |
        Where-Object { -not (Test-Path -LiteralPath (Join-Path $src $_.Replace('/', '\'))) } |
        Sort-Object -Unique)
} else {
    Write-Warning 'git not found: the package has no placeholders for removed scripts.'
}

$placeholder = "// Removed from FuryPlusPlus. This empty file replaces the old one when an update is`n" +
    "// imported over an earlier version; it is safe to delete.`n"

# Placeholders exist only in the package, so they never write .meta files beside the sources.
function Add-PackageOnlyEntry([string]$relPath, [bool]$isFolder) {
    $dir = Join-Path $staging (Get-Guid $relPath)
    if (Test-Path $dir) { return }
    New-Item -ItemType Directory -Force $dir | Out-Null
    [System.IO.File]::WriteAllText((Join-Path $dir 'pathname'), "$pkgRoot/$relPath")
    [System.IO.File]::WriteAllText((Join-Path $dir 'asset.meta'), (Get-MetaBody $relPath $isFolder))
    if (-not $isFolder) { [System.IO.File]::WriteAllText((Join-Path $dir 'asset'), $placeholder) }
}

foreach ($f in $removed) {
    # A placeholder whose folder no longer exists needs that folder's entry too.
    $parts = $f.Split('/')
    for ($i = 1; $i -lt $parts.Length; $i++) {
        $folder = ($parts[0..($i - 1)] -join '/')
        if ($folders -notcontains $folder) { Add-PackageOnlyEntry $folder $true }
    }
    Add-PackageOnlyEntry $f $false
}

# Write beside the target first so a failed tar never destroys an existing package.
$partial = "$out.partial"
if (Test-Path $partial) { Remove-Item $partial -Force }
tar -czf $partial -C $staging .
if ($LASTEXITCODE -ne 0) { throw "tar failed with exit code $LASTEXITCODE" }
Move-Item $partial $out -Force

Write-Host "Built: $out"
Write-Host ("Entries: {0} folders, {1} files, {2} placeholders for removed scripts" -f
    $folders.Count, $files.Count, $removed.Count)
