[CmdletBinding()]
param([Parameter(Mandatory)][string]$Scratch,[Parameter(Mandatory)][string]$Player)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $Scratch).Path
if([IO.DriveInfo]::new($root).DriveType -ne [IO.DriveType]::Fixed){throw 'Use a local fixed drive.'}
$fixture=Join-Path $root 'media'
if((Get-Content -LiteralPath (Join-Path $fixture 'Broken.mp4') -Raw).Trim() -ne 'Reel test fixture: deliberately invalid data.'){
    throw 'Generate the synthetic media first.'
}
foreach($entry in 'Chapters.mkv','UHD.mkv','DVD','BluRay','UHD-BD','Formats'){
    if(!(Test-Path -LiteralPath (Join-Path $fixture $entry))){throw "Missing fixture $entry"}
}
$app=(Resolve-Path -LiteralPath $Player).Path
$source=(Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$build=Join-Path $root 'window-build'
$results=Join-Path $root ("window-results-"+[Guid]::NewGuid().ToString("N"))
$integrated=Join-Path $results 'integrated'
$published=Join-Path $results 'published'
$chrome=Join-Path $results 'fullscreen'
$menus=Join-Path $results 'menus'
dotnet build (Join-Path $source 'Reel\Reel.csproj') --artifacts-path $build -p:ReelQA=true -p:RestoreLockedMode=true -c Release
if($LASTEXITCODE -ne 0){throw 'Test build failed.'}
dotnet build (Join-Path $PSScriptRoot 'Release\Verify.csproj') --artifacts-path $build -c Release
if($LASTEXITCODE -ne 0){throw 'Release checker build failed.'}
Write-Output "Logs and captures in $results"
$launcher=Join-Path $PSScriptRoot 'Isolated.ps1'
& $launcher -Executable (Join-Path $build 'bin\Reel\release_win-x64\Reel.exe') -Arguments @($fixture,$menus,'menus') -TimeoutSeconds 45
Get-Content (Join-Path $menus 'window.log') -Tail 4
& $launcher -Executable (Join-Path $build 'bin\Reel\release_win-x64\Reel.exe') -Arguments @($fixture,$chrome,'chrome') -TimeoutSeconds 55
Get-Content (Join-Path $chrome 'window.log') -Tail 4
& $launcher -Executable (Join-Path $build 'bin\Reel\release_win-x64\Reel.exe') -Arguments @($fixture,$integrated,'all') -TimeoutSeconds 160
Get-Content (Join-Path $integrated 'window.log') -Tail 4
& $launcher -Executable (Join-Path $build 'bin\Verify\release\Reel.Check.exe') -Arguments @($app,$fixture,$published) -TimeoutSeconds 45
Get-Content (Join-Path $published 'release.log') -Tail 4

