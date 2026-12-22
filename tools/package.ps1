[CmdletBinding()]
param([string]$OutputRoot = (Join-Path $PSScriptRoot '..\artifacts'))

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$manifest = [xml](Get-Content -Raw -LiteralPath (Join-Path $root 'filelist.xml'))
$version = $manifest.contentpackage.modversion
if ($version -notmatch '^[0-9]+(\.[0-9]+){2}$') { throw 'Expected a three-part release version.' }
if ($manifest.contentpackage.HasAttribute('steamworkshopid')) { throw 'Build from source with an unlinked manifest.' }
$archive = Join-Path ([IO.Path]::GetFullPath($OutputRoot)) "QualityUnbound-$version.zip"
if (Test-Path -LiteralPath $archive) { throw 'Use a fresh output directory or move the previous archive.' }

# Rebuild both release assemblies. Test fixtures and reports stay in .work.
& "$PSHOME\pwsh.exe" -NoProfile -File "$PSScriptRoot\build.ps1" -Package
if ($LASTEXITCODE) { throw 'Production build failed.' }
$files = @(
    'Config/SettingsShared.xml'
    'Content/Items/UpgradeKit.xml'
    'Content/Texts/English.xml'
    'LICENSE'
    'ModConfig.xml'
    'bin/Client/QualityUnbound.dll'
    'bin/Server/QualityUnbound.dll'
    'filelist.xml'
)
[void][IO.Directory]::CreateDirectory((Split-Path -Parent $archive))
$temp = $archive + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
try {
    $zip = [IO.Compression.ZipFile]::Open($temp, 'Create')
    try {
        foreach ($name in $files) {
            $path = Join-Path $root $name
            $entry = $zip.CreateEntry("QualityUnbound/$name", [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(1980, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $stream = $entry.Open()
            try { $stream.Write([IO.File]::ReadAllBytes($path)) } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    [IO.File]::Move($temp, $archive)
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
Get-FileHash -LiteralPath $archive -Algorithm SHA256
