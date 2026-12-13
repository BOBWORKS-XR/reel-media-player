[CmdletBinding()]
param(
    [string]$Published = (Join-Path $PSScriptRoot 'dist\Reel'),
    [string]$Destination,
    [switch]$RequireTitleReader
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$exe = Get-Item -LiteralPath (Join-Path $Published 'Reel.exe')
if ($exe.PSIsContainer) { throw 'Expected a published Reel.exe file.' }
$notices = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'Legal') -File -Force |
    Where-Object Extension -eq '.txt' | Sort-Object Name)
if (!$notices.Count) { throw 'No license notices found in the published player.' }

$reader = Join-Path $Published 'Reel.TitleReader.dll'
$source = Join-Path $Published 'Licenses\libbluray-1.5.0.tar.xz'
$includeReader = $RequireTitleReader -or (Test-Path -LiteralPath $reader) -or (Test-Path -LiteralPath $source)
if ($includeReader) {
    if ((Get-FileHash -LiteralPath $reader -Algorithm SHA256).Hash -ne
        '3EDA78AE7207E879FF6957B26514402DBE16445B9E09EAF3863570DA8A5D83ED' -or
        (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ne
        'F676408E91A5D321ABF8B8D4DFDAE36205C297DAB5C54C3EC519639025F474A2') {
        throw 'Use the verified title reader and matching source from Build.ps1 -WithTitleReader.'
    }
}
if (!$Destination) {
    $name = if ($includeReader) { 'Reel-1.4.0-win-x64.zip' } else { 'Reel-1.4.0-basic-win-x64.zip' }
    $Destination = Join-Path $PSScriptRoot "dist\$name"
}
if (!$includeReader -and [IO.Path]::GetFileName($Destination) -eq 'Reel-1.4.0-win-x64.zip') {
    throw 'The Windows release requires Build.ps1 -WithTitleReader.'
}
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$folder = [IO.Path]::GetDirectoryName($Destination)
$sums = Join-Path $folder 'SHA256SUMS.txt'
if ([IO.Path]::GetExtension($Destination) -ne '.zip') { throw 'Choose a .zip destination.' }
foreach ($path in @($Destination, $sums)) {
    if (Test-Path -LiteralPath $path) { throw "File already exists. Choose a fresh destination folder. $path" }
}

$readme = @'
Reel 1.4.0 for Windows x64

Extract the entire ZIP to a writable folder and run Reel\Reel.exe.
On first launch, Reel asks for permission to download five playback
packages. You'll need an internet connection for this step. Keep the
Reel folder together when moving the player. Setup requires a recent Windows
system tar.exe with Zstandard support. Allow 500 MB free during setup.

Press Ctrl+O to open a file, Ctrl+D to open a disc or F for fullscreen.
With the stock title reader, Media > Disc database controls the optional
FindVUK download. Use it only if you own the discs and local law allows it.
Skip keeps your current setup. Availability varies by disc edition.
Ctrl+E opens export options. Optional encoders are separate downloads.
Read the compatibility notes and export guide on the project site.

Project
https://bobworks-xr.github.io/reel-media-player/

Source code and build instructions
https://github.com/BOBWORKS-XR/reel-media-player/releases/tag/v1.4.0

Reel is free software under the GNU General Public License, version 3
or later. See Licenses for the full terms and third-party notices.
'@

[IO.Directory]::CreateDirectory($folder) | Out-Null
# Use an explicit allowlist. The local publish folder also contains playback DLLs.
$zip = [IO.Compression.ZipFile]::Open($Destination, [IO.Compression.ZipArchiveMode]::Create)
try {
    $app = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $exe.FullName, 'Reel/Reel.exe')
    if ($includeReader) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $reader, 'Reel/Reel.TitleReader.dll') | Out-Null
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $source, 'Reel/Licenses/libbluray-1.5.0.tar.xz') | Out-Null
    }
    foreach ($notice in $notices) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $zip, $notice.FullName, "Reel/Licenses/$($notice.Name)") | Out-Null
    }
    $entry = $zip.CreateEntry('Reel/README.txt')
    $entry.LastWriteTime = $app.LastWriteTime
    $writer = [IO.StreamWriter]::new($entry.Open(), [Text.UTF8Encoding]::new($false))
    try { $writer.WriteLine($readme) } finally { $writer.Dispose() }
} finally {
    $zip.Dispose()
}

$hash = Get-FileHash -LiteralPath $Destination -Algorithm SHA256
$line = $hash.Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetFileName($Destination)
$stream = [IO.File]::Open($sums, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try {
    $bytes = [Text.Encoding]::UTF8.GetBytes($line + "`n")
    $stream.Write($bytes, 0, $bytes.Length)
} finally {
    $stream.Dispose()
}
Write-Output $line
