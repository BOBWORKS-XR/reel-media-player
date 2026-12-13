[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Scratch,
    [ValidateSet('files','formats','DVD','BluRay','UHD-BD','extra')]
    [string[]]$Groups = @('files','formats','DVD','BluRay','UHD-BD')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Scratch).Path
if ([IO.DriveInfo]::new($root).DriveType -ne [IO.DriveType]::Fixed) { throw 'Use a local fixed drive.' }
$marker = Join-Path $root 'media\Broken.mp4'
if ((Get-Content -LiteralPath $marker -Raw).Trim() -ne 'Reel test fixture: deliberately invalid data.') {
    throw 'Generate synthetic fixtures first.'
}
$selected = @('files','formats','DVD','BluRay','UHD-BD','extra') | Where-Object { $_ -in $Groups }
if (-not $selected) { throw 'Select at least one group.' }

if ('extra' -in $selected) {
    $extra = Join-Path $root 'media\Extra'
    if (-not (Test-Path -LiteralPath $extra)) { New-Item -ItemType Directory -Path $extra | Out-Null }
    foreach ($row in @(
        @('alac.m4a','','alac'),
        @('dts.mkv','libx264','dca','-strict','-2','-preset','veryfast'),
        @('eac3.mkv','libx264','eac3','-preset','veryfast'),
        @('mpeg2.ts','mpeg2video','ac3'),
        @('theora.ogv','libtheora','libvorbis')
    )) {
        $file = Join-Path $extra $row[0]
        if (Test-Path -LiteralPath $file) { continue }
        $ff = @('-n','-hide_banner','-loglevel','error','-nostdin')
        if ($row[1]) { $ff += @('-f','lavfi','-i','testsrc2=size=320x180:rate=24:duration=5') }
        $ff += @('-f','lavfi','-i','anullsrc=r=48000:cl=stereo:d=5')
        if ($row[1]) { $ff += @('-c:v',$row[1],'-threads:v','2') }
        if ($row.Count -gt 3) { $ff += $row[3..($row.Count-1)] }
        $ff += @('-c:a',$row[2],'-threads:a','1','-t','5',$file)
        ffmpeg @ff
        if ($LASTEXITCODE -ne 0) { throw "Cannot generate $file" }
    }
}

$artifacts = Join-Path $root 'engine-build'
$bin = Join-Path $artifacts 'app'
dotnet build (Join-Path $PSScriptRoot 'Engine.csproj') --configuration Release --artifacts-path $artifacts --output $bin
if ($LASTEXITCODE -ne 0) { throw 'Engine test build failed.' }
$proc = Start-Process -FilePath (Join-Path $bin 'Engine.exe') -ArgumentList $selected -WorkingDirectory $root -WindowStyle Hidden -PassThru
$log = Join-Path $root ("reel-engine-{0}.log" -f $proc.Id)
if (-not $proc.WaitForExit(300000)) {
    $proc.Kill()
    throw "Stopped the timed-out test process. Check $log"
}
if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Encoding UTF8 }
if ($proc.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $log)) { throw "Engine tests failed. Check $log" }
