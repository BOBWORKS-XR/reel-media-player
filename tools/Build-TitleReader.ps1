#requires -Version 7.0
# Build the optional Windows x64 title reader without installing any packages.
# Requires Python 3.12+ and Visual Studio 18 with MSVC 14.51 and C++ CMake tools.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$Scratch)
$ErrorActionPreference = 'Stop'
$Scratch = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Scratch)
if (Test-Path -LiteralPath $Scratch) { throw 'Choose a new -Scratch directory that does not exist.' }

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -version '[18.0,19.0)' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 Microsoft.VisualStudio.Component.VC.CMake.Project -property installationPath
if ($LASTEXITCODE -ne 0 -or !$vs) { throw 'Visual Studio 18 with C++ and CMake tools is required.' }
$ninja = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe'
$compiler = Join-Path $vs 'VC\Tools\MSVC\14.51.36231\bin\Hostx64\x64\cl.exe'
foreach ($file in @($compiler, $ninja)) {
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required Visual Studio tool missing at $file" }
}
$python = (Get-Command python.exe -CommandType Application | Select-Object -First 1).Source
& $python -I -B -S -c 'import sys; sys.exit(sys.version_info < (3, 12))'
if ($LASTEXITCODE -ne 0) { throw 'Python 3.12 or later is required.' }

function Get-ReelSource([string]$Uri, [string]$Expected) {
    $target = Join-Path $Scratch ([IO.Path]::GetFileName($Uri))
    Invoke-WebRequest -Uri $Uri -OutFile $target -MaximumRetryCount 2
    if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $Expected) {
        throw "SHA-256 mismatch for $target"
    }
}

New-Item -ItemType Directory -Path $Scratch | Out-Null
Get-ReelSource 'https://download.videolan.org/pub/videolan/libbluray/1.5.0/libbluray-1.5.0.tar.xz' 'f676408e91a5d321abf8b8d4dfdae36205c297dab5c54c3ec519639025f474a2'
Get-ReelSource 'https://files.pythonhosted.org/packages/57/99/36cd25f9598eef70db97577440a70a360af505f6f01c2338a18d1556079c/meson-1.12.1-py3-none-any.whl' '930bc7542cbd9f57009e182fd014eba48cf1a0180a7b9006d2d32d8f168d8b02'

# The wheel is pure Python. Load it directly from the scratch tree without pip.
@'
import os, sys, tarfile, zipfile
os.chdir(sys.argv[1])
with tarfile.open('libbluray-1.5.0.tar.xz') as source:
    source.extractall(filter='data')
with zipfile.ZipFile('meson-1.12.1-py3-none-any.whl') as wheel:
    wheel.extractall('tools')
'@ | & $python -I -B -S - $Scratch
if ($LASTEXITCODE -ne 0) { throw 'Failed to unpack title reader build inputs.' }
@'
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mesonbuild.mesonmain import main
raise SystemExit(main())
'@ | Set-Content -LiteralPath (Join-Path $Scratch 'tools\meson.py') -Encoding ascii

# Configure the compiler only in the build subprocess. Use the libudfread
# bundled by VideoLAN and prohibit Meson from fetching other sources.
@'
@echo off
call "%REEL_VS%\VC\Auxiliary\Build\vcvars64.bat" -vcvars_ver=14.51.36231 || exit /b 1
"%REEL_PYTHON%" -I -B -S tools\meson.py setup build libbluray-1.5.0 --buildtype=release --default-library=shared --wrap-mode=nodownload --force-fallback-for=libudfread -Dlibxml2=disabled -Dfontconfig=disabled -Dfreetype=disabled -Dbdj_jar=disabled -Denable_tools=false -Dc_link_args=/Brepro || exit /b 1
"%NINJA%" -C build -j 4 || exit /b 1
'@ | Set-Content -LiteralPath (Join-Path $Scratch 'compile.cmd') -Encoding ascii
$start = [Diagnostics.ProcessStartInfo]::new((Join-Path ([Environment]::SystemDirectory) 'cmd.exe'), '/d /c compile.cmd > build.log 2>&1')
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.WorkingDirectory = $Scratch
$start.Environment['REEL_VS'] = $vs
$start.Environment['REEL_PYTHON'] = $python
$start.Environment['NINJA'] = $ninja
$start.Environment['CC'] = 'cl'
$start.Environment['TEMP'] = $Scratch
$start.Environment['TMP'] = $Scratch
$start.Environment['VSCMD_SKIP_SENDTELEMETRY'] = '1'
$process = [Diagnostics.Process]::Start($start)
try {
    $process.WaitForExit()
    if ($process.ExitCode -ne 0) { throw "Title reader build failed. See $Scratch\build.log" }
} finally { $process.Dispose() }
$dll = Join-Path $Scratch 'build\src\bluray-4.dll'
if (!(Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Missing $dll" }
$dll
