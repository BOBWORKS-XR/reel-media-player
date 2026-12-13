#requires -Version 7.0
# Download only the pinned UCRT64 libraries for local builds. No installer is run.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$runtime = Join-Path $PSScriptRoot 'Runtime'
$base = 'https://repo.msys2.org/mingw/ucrt64'
$libraries = @(
    @{
        Package = 'libaacs-0.12.0-1'
        ArchiveHash = '39e69973ed474e6de857350773834a8e031db5d090ca6bd4f96e19da3c5cc848'
        Source = 'libaacs-0.dll'
        Target = 'libaacs.dll'
        DllHash = 'e9784832608c571c39139483ea23c27c4b109b8a9510c498d27c1df8009ebc73'
    }
    @{
        Package = 'libgcrypt-1.12.5-1'
        ArchiveHash = '43833cd3f842660d4889404953aab0795c8ae364be8d648ac31e11c06238decc'
        Source = 'libgcrypt-20.dll'
        Target = 'libgcrypt-20.dll'
        DllHash = '8e4cdc7b156e8d62a2d53d6b21bc23ceb006c43ebb87526c646a6ac555e314a0'
    }
    @{
        Package = 'libgpg-error-1.62-1'
        ArchiveHash = '7709e98149f27e76fb073b7e10ca786ad51e4d4ab393ba19b23c18cda1a86d06'
        Source = 'libgpg-error-0.dll'
        Target = 'libgpg-error-0.dll'
        DllHash = 'b55d272c7ca8fb63b6084916c0a28db2ead08f6950805e9c0648b6f51c3d2cab'
    }
)

function Assert-ReelDigest([string]$Path, [string]$Expected) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "SHA-256 mismatch for $Path. Refusing to install or overwrite files."
    }
}

$folder = [IO.Directory]::CreateDirectory($runtime)
if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw 'Runtime must be a regular directory.'
}
$missing = foreach ($lib in $libraries) {
    $target = Join-Path $runtime $lib.Target
    if (Test-Path -LiteralPath $target) {
        Assert-ReelDigest $target $lib.DllHash
    } else {
        $lib
    }
}
if ($missing) {
    $tar = (Get-Command tar.exe -CommandType Application | Select-Object -First 1).Source
    $stage = Join-Path $PSScriptRoot ('.reel-optical-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        foreach ($lib in $missing) {
            $package = "mingw-w64-ucrt-x86_64-$($lib.Package)-any.pkg.tar.zst"
            $archive = Join-Path $stage $package
            Write-Output "Fetching $package"
            Invoke-WebRequest -Uri "$base/$package" -OutFile $archive -TimeoutSec 90
            Assert-ReelDigest $archive $lib.ArchiveHash
            $member = "ucrt64/bin/$($lib.Source)"
            & $tar -xf $archive -C $stage $member
            if ($LASTEXITCODE -ne 0) { throw "Cannot extract $member. Use tar.exe with Zstandard support." }
            Assert-ReelDigest (Join-Path $stage $member) $lib.DllHash
        }
        # Stage the entire set before copying. Never replace an existing file.
        foreach ($lib in $missing) {
            $source = Join-Path $stage "ucrt64/bin/$($lib.Source)"
            $target = Join-Path $runtime $lib.Target
            [IO.File]::Copy($source, $target, $false)
            Assert-ReelDigest $target $lib.DllHash
        }
    } finally {
        $temp = Get-Item -LiteralPath $stage -Force
        if ($temp.Parent.FullName -eq $PSScriptRoot -and $temp.Name -match '^\.reel-optical-[0-9a-f]{32}$' -and
            !($temp.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $temp.FullName -Recurse -Force
        }
    }
}
Write-Output 'All three optical libraries in Runtime passed SHA-256 verification.'
