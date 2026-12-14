#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Published = (Join-Path $PSScriptRoot 'dist\Reader'),
    [string]$Destination = (Join-Path $PSScriptRoot 'dist'),
    [string]$MakeNSIS = 'makensis.exe',
    [string]$Packages = $(if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' })
)
$ErrorActionPreference = 'Stop'
$compiler = (Get-Command $MakeNSIS -CommandType Application).Source
$nsisVersion = & $compiler /VERSION
if ($LASTEXITCODE -or $nsisVersion -notmatch '^v3\.(\d+)' -or [int]$Matches[1] -lt 13) {
    throw 'Build with NSIS 3.13 or a later NSIS 3 release.'
}
$Published = (Get-Item -LiteralPath $Published).FullName
$Destination = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
[xml]$project = Get-Content -LiteralPath "$PSScriptRoot\Reel\Reel.csproj" -Raw
$version = $project.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$exe = Get-Item -LiteralPath "$Published\Reel.exe"
if ($version -notmatch '^\d+\.\d+\.\d+$' -or ($exe.VersionInfo.ProductVersion -split '\+')[0] -ne $version) {
    throw 'The published version must match Reel.csproj.'
}
$name = "Reel-$version-Setup-win-x64.exe"
$output = Join-Path $Destination $name
if ((Test-Path -LiteralPath $output) -or (Test-Path -LiteralPath "$output.sha256")) { throw "Choose a fresh output directory for $name." }
$work = Join-Path $PSScriptRoot ('.build\installer-' + [guid]::NewGuid().ToString('N'))
$stage = Join-Path $work 'files'
[IO.Directory]::CreateDirectory("$stage\Licenses") | Out-Null
[IO.Directory]::CreateDirectory($Destination) | Out-Null

function Copy-Pinned([string]$Relative, [string]$Digest) {
    $target = Join-Path $stage $Relative
    [IO.File]::Copy((Join-Path $Published $Relative), $target)
    if ((Get-FileHash -LiteralPath $target).Hash -ne $Digest) { throw "Unverified file $Relative" }
}
# Same files as Package.ps1 plus the private, verified playback libraries.
[IO.File]::Copy($exe.FullName, "$stage\Reel.exe")
Copy-Pinned 'Reel.TitleReader.dll' '3EDA78AE7207E879FF6957B26514402DBE16445B9E09EAF3863570DA8A5D83ED'
Copy-Pinned 'Licenses\libbluray-1.5.0.tar.xz' 'F676408E91A5D321ABF8B8D4DFDAE36205C297DAB5C54C3EC519639025F474A2'
foreach ($file in Get-ChildItem -LiteralPath "$PSScriptRoot\Legal" -Filter '*.txt' -File) {
    [IO.File]::Copy($file.FullName, (Join-Path "$stage\Licenses" $file.Name))
}
if (!(Test-Path "$stage\Licenses\GPL-3.0.txt") -or !(Test-Path "$stage\Licenses\NOTICE.txt")) { throw 'License files missing' }
Copy-Pinned 'libaacs.dll' 'E9784832608C571C39139483EA23C27C4B109B8A9510C498D27C1DF8009EBC73'
Copy-Pinned 'libgcrypt-20.dll' '8E4CDC7B156E8D62A2D53D6B21BC23CEB006C43EBB87526C646A6AC555E314A0'
Copy-Pinned 'libgpg-error-0.dll' 'B55D272C7CA8FB63B6084916C0A28DB2EAD08F6950805E9C0648B6F51C3D2CAB'

# Mirror DependencyInstaller.ExtractZip. Only read the two packages from locked restore.
function Expand-PlaybackPackage([string]$Relative, [string]$Digest) {
    $stream = [IO.File]::OpenRead((Join-Path $Packages $Relative))
    try {
        if ((Get-FileHash -InputStream $stream).Hash -ne $Digest) { throw "Unverified package $Relative" }
        $stream.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
        try {
            foreach ($entry in $archive.Entries) {
                if (!$entry.Name) { continue }
                if ($entry.FullName -ceq 'lib/net10.0/LibVLCSharp.dll') { $leaf = 'LibVLCSharp.dll' }
                elseif ($entry.FullName -cmatch '^build/x64/(libvlc(core)?\.(dll|lib)|(plugins|lua|hrtfs)/.+)$') {
                    if ($Matches[1] -eq 'plugins/plugins.dat') { continue }
                    $leaf = 'libvlc/win-x64/' + $Matches[1]
                } else { continue }
                $target = [IO.Path]::GetFullPath((Join-Path $stage $leaf))
                if (!$target.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Invalid entry $leaf" }
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target)
            }
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }
}
Expand-PlaybackPackage 'libvlcsharp\3.10.2\libvlcsharp.3.10.2.nupkg' 'A7473E6D7C3595C74D3FB42BB0791053224D07B797ADCEE8C16F00E6F99BB8F9'
Expand-PlaybackPackage 'videolan.libvlc.windows.gpl\3.0.24\videolan.libvlc.windows.gpl.3.0.24.nupkg' '687F83F132D7CBEC3EE41AAC5B1A2C64BEB9873CAA9952B0DECB97ED4B8626F4'
$files = @(Get-ChildItem -LiteralPath $stage -Recurse -File)
if ($files.Count -ne 467 + @(Get-ChildItem -LiteralPath "$stage\Licenses" -File).Count) { throw "Unexpected payload count $($files.Count)" }

# Generate exact uninstall entries. Keep optional tools and user files, even in subfolders.
$remove = @(
    foreach ($item in $files) {
        $path = [IO.Path]::GetRelativePath($stage, $item.FullName)
        if ($path -match '[$"*?]') { throw "Unsupported name $path" }
        'Delete "$INSTDIR\' + $path + '"'
    }
    foreach ($dir in Get-ChildItem -LiteralPath $stage -Recurse -Directory | Sort-Object { $_.FullName.Length } -Descending) {
        'RMDir "$INSTDIR\' + [IO.Path]::GetRelativePath($stage, $dir.FullName) + '"'
    }
)
$remove | Set-Content -LiteralPath "$work\Remove.nsh" -Encoding utf8BOM

# Claim only media formats understood by the file opener. Leave scripts, CD audio
# links, MIDI and extensions shared with programming languages outside this list.
$source = Get-Content -LiteralPath "$PSScriptRoot\Reel\Sources.cs" -Raw
if ($source -cnotmatch 'const string Media\s*=\s*"([a-z0-9 ]+)"') { throw 'Cannot find the media formats.' }
$extensions = $Matches[1].Split(' ') | Where-Object { $_ -notin 'avs','cda','mid','ts' }
if ($extensions -notcontains 'mkv' -or $extensions -notcontains 'mp3') { throw 'Missing core media types' }
$extensions | ForEach-Object { '!insertmacro FileType ' + $_ } | Set-Content "$work\Types.nsh" -Encoding utf8BOM
$kb = [math]::Ceiling(($files | Measure-Object -Property Length -Sum).Sum / 1KB)
& $compiler /V2 /WX "/DWORK=$work" "/DVERSION=$version" "/DKB=$kb" "/DSETUPFILE=$output" "$PSScriptRoot\installer\Reel.nsi"
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $output)) { throw 'NSIS compilation failed' }
$line = (Get-FileHash -LiteralPath $output).Hash.ToLowerInvariant() + '  ' + $name
$line | Set-Content -LiteralPath "$output.sha256" -Encoding ascii
Write-Output $line
