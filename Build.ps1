[CmdletBinding()]
param(
    [string]$Destination=(Join-Path $PSScriptRoot "dist\Reel"),
    [string]$Scratch=(Join-Path $PSScriptRoot ".build"),
    [switch]$WithTitleReader
)
$ErrorActionPreference='Stop'
$project=Join-Path $PSScriptRoot 'Reel\Reel.csproj'
$cache=Join-Path $PSScriptRoot 'tools\Cache\Cache.csproj'
$Destination=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$Scratch=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Scratch)
if((Test-Path -LiteralPath $Destination) -and (Get-ChildItem -LiteralPath $Destination -Force)) {
    throw 'Choose an empty destination to keep existing files intact.'
}
& (Join-Path $PSScriptRoot 'Prepare-Optical.ps1')
if ($WithTitleReader) {
    $native = Join-Path $Scratch ('title-' + [Guid]::NewGuid().ToString('N'))
    $reader = & (Join-Path $PSScriptRoot 'tools\Build-TitleReader.ps1') -Scratch $native
    if ((Get-FileHash -LiteralPath $reader -Algorithm SHA256).Hash -ne
        '3EDA78AE7207E879FF6957B26514402DBE16445B9E09EAF3863570DA8A5D83ED') {
        throw 'Unexpected title reader build. Check the compiler and SDK against the verified build.'
    }
}
foreach($p in @($project,$cache)) {
    dotnet restore $p --artifacts-path $Scratch --locked-mode
    if($LASTEXITCODE -ne 0){throw "Package restore failed for $p"}
}
dotnet publish $project --artifacts-path $Scratch --no-restore -c Release -o $Destination
if($LASTEXITCODE -ne 0){throw 'Publish failed.'}
if ($WithTitleReader) {
    [IO.File]::Copy($reader, (Join-Path $Destination 'Reel.TitleReader.dll'), $false)
    [IO.File]::Copy((Join-Path $native 'libbluray-1.5.0.tar.xz'),
        (Join-Path $Destination 'Licenses\libbluray-1.5.0.tar.xz'), $false)
}
foreach($rel in @('Reel.exe','libaacs.dll','libgcrypt-20.dll','libgpg-error-0.dll','LibVLCSharp.dll','libvlc\win-x64\libvlc.dll',
    'libvlc\win-x64\plugins\access\libdvdread_plugin.dll',
    'libvlc\win-x64\plugins\access\liblibbluray_plugin.dll',
    'libvlc\win-x64\plugins\codec\libavcodec_plugin.dll')) {
    if(!(Test-Path -LiteralPath (Join-Path $Destination $rel))){throw "Missing $rel"}
}
dotnet build $cache --artifacts-path $Scratch --no-restore -c Release
if($LASTEXITCODE -ne 0){throw 'Plugin indexer build failed.'}
dotnet (Join-Path $Scratch 'bin\Cache\release\Cache.dll') $Destination
if($LASTEXITCODE -ne 0){throw 'Plugin index failed.'}
Get-FileHash -LiteralPath (Join-Path $Destination 'Reel.exe') -Algorithm SHA256

