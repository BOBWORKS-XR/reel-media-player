#requires -Version 7.0
# Run only in a clean Windows profile. This exercises the real per-user installer.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Setup,
    [Parameter(Mandatory)][string]$Published
)
$ErrorActionPreference = 'Stop'
$Setup = (Get-Item -LiteralPath $Setup).FullName
$hash = (Get-Content -LiteralPath "$Setup.sha256" -Raw).Split(' ')[0]
if ($hash -ne (Get-FileHash -LiteralPath $Setup).Hash) { throw 'Unexpected installer checksum' }
$dir = Join-Path $env:LOCALAPPDATA 'Programs\Reel'
$player = Join-Path $dir 'Reel.exe'
$arp = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\BOBWORKS-XR.Reel'
$caps = 'Software\BOBWORKS-XR\Reel\Capabilities'
$classes = 'HKCU:\Software\Classes'
$apps = 'HKCU:\Software\RegisteredApplications'
$desktop = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Reel Media Player.lnk'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Reel Media Player.lnk'
$paths = @($dir, $menu, $desktop, $arp, "HKCU:\$caps", "$classes\Applications\Reel.exe")
if (($paths | Where-Object { Test-Path -LiteralPath $_ }) -or
    (Get-ItemProperty -LiteralPath $apps -Name Reel -ErrorAction Ignore) -or
    (Get-Item -Path "$classes\Reel.Media.*" -ErrorAction Ignore)) { throw 'Reel or an existing registration is already present.' }
$source = Get-Content -LiteralPath "$PSScriptRoot\..\..\Reel\Sources.cs" -Raw
if ($source -cnotmatch 'const string Media\s*=\s*"([a-z0-9 ]+)"') { throw 'Missing supported formats' }
$all = $Matches[1].Split(' ')
$types = @($all | Where-Object { $_ -notin 'avs','cda','mid','ts' })
function Read-Defaults {
    foreach ($ext in $all) {
        $key = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.$ext\UserChoice"
        $choice = Get-ItemProperty -LiteralPath $key -Name ProgId -ErrorAction Ignore
        $entry = Get-Item -LiteralPath "$classes\.$ext" -ErrorAction Ignore
        "$ext|$($choice.ProgId)|$(if ($entry) { $entry.GetValue('') })"
    }
}
function Test-Condition($ok, [string]$reason) { if (!$ok) { throw $reason } }
function Invoke-Job([string]$path, [string]$options) {
    $proc = Start-Process -FilePath $path -ArgumentList $options -WindowStyle Hidden -PassThru -Wait
    Test-Condition ($proc.ExitCode -eq 0) "Installer returned $($proc.ExitCode)"
}
$before = @(Read-Defaults)
if (!('ReelInstallerShell' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
public static class ReelInstallerShell {
    [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int AssocQueryStringW(uint flags, uint what, string id, string verb, StringBuilder value, ref uint n);
    public static string Executable(string id) {
        var buffer = new StringBuilder(1024);
        uint n=(uint)buffer.Capacity;
        // ASSOCF_INIT_FIXED_PROGID | ASSOCF_INIT_FOR_FILE, ASSOCSTR_EXECUTABLE
        int hr=AssocQueryStringW(0x2800,2,id,"open",buffer,ref n);
        if(hr!=0) throw new System.Exception($"Shell lookup for {id} failed: {hr:X8}");
        return buffer.ToString();
    }
}
'@
}
$command = '"'+$player+'" "%1"'
$shell = New-Object -ComObject WScript.Shell
$probe = Join-Path $dir ('keep-'+[guid]::NewGuid().ToString('N')+'.txt')
$uninstall = Join-Path $dir 'Uninstall.exe'
$createdProbe = $false
try {
    Invoke-Job $Setup '/S'
    Test-Condition (!(Test-Path -LiteralPath $desktop)) 'Unexpected desktop shortcut'
    Test-Condition ($shell.CreateShortcut($menu).TargetPath -eq $player) 'Start menu target'
    Test-Condition ((Get-ItemPropertyValue $apps Reel) -eq $caps) 'Not registered for Default apps'
    Test-Condition ((Get-ItemPropertyValue $arp InstallLocation) -eq $dir) 'Installed apps entry'
    Test-Condition ((Get-ItemPropertyValue $arp UninstallString) -eq ('"'+$uninstall+'"')) 'Uninstall command'
    $expected = @(Get-ChildItem -LiteralPath $Published -Recurse -File | Where-Object Name -ne 'plugins.dat')
    $base = (Get-Item -LiteralPath $Published).FullName
    foreach ($file in $expected) {
        $name = [IO.Path]::GetRelativePath($base,$file.FullName)
        Test-Condition ((Get-FileHash -LiteralPath (Join-Path $dir $name)).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) "Content differs for $name"
    }
    $installed = @(Get-ChildItem -LiteralPath $dir -File -Recurse -Force)
    Test-Condition ($installed.Count -eq $expected.Count+1) 'Unexpected files in setup'
    Write-Output "PASS $($expected.Count) release files, Start menu, uninstall command and Default apps entry"
    $associations = Get-Item -LiteralPath "HKCU:\$caps\FileAssociations"
    Test-Condition ($associations.ValueCount -eq $types.Count) 'Wrong association count'
    foreach ($ext in $types) {
        $id = "Reel.Media.$ext"
        Test-Condition ($associations.GetValue(".$ext") -eq $id) "Missing .$ext"
        Test-Condition ((Get-Item -LiteralPath "$classes\$id\shell\open\command").GetValue('') -ceq $command) "Command for $id"
        Test-Condition ([ReelInstallerShell]::Executable($id) -eq $player) "Windows Shell could not resolve $id"
        Test-Condition ((Get-Item -LiteralPath "$classes\.$ext\OpenWithProgids").GetValueNames() -contains $id) "Open with for $ext"
        Test-Condition ((Get-Item -LiteralPath "$classes\Applications\Reel.exe\SupportedTypes").GetValueNames() -contains ".$ext") "Supported types for .$ext"
    }
    Test-Condition (!(Compare-Object $before @(Read-Defaults))) 'Changed existing media defaults'
    Write-Output "PASS all $($types.Count) commands, Shell lookups and Open with entries, defaults unchanged"
    [IO.File]::WriteAllText($probe, 'Unrelated data')
    $createdProbe = $true
    Invoke-Job $Setup '/S /Desktop'
    Test-Condition ($shell.CreateShortcut($desktop).TargetPath -eq $player) 'Desktop target'
    Test-Condition ([IO.File]::ReadAllText($probe) -ceq 'Unrelated data') 'Reinstall changed unrelated file'
    Write-Output 'PASS reinstall and desktop shortcut'
} finally {
    if ((Test-Path -LiteralPath $uninstall) -and (Get-ItemPropertyValue $arp InstallLocation -ErrorAction Ignore) -eq $dir) {
        Invoke-Job $uninstall '/S'
        if (Test-Path -LiteralPath $probe) {
            Test-Condition ([IO.File]::ReadAllText($probe) -ceq 'Unrelated data') 'Uninstall changed test file'
            Remove-Item -LiteralPath $probe
            if (!(Get-ChildItem -LiteralPath $dir -Force)) { [IO.Directory]::Delete($dir, $false) }
        } elseif ($createdProbe) { throw 'Uninstall removed the unrelated file' }
    }
}
foreach ($p in $paths) { Test-Condition (!(Test-Path -LiteralPath $p)) "Left behind $p" }
Test-Condition (!(Get-ItemProperty -LiteralPath $apps -Name Reel -ErrorAction Ignore)) 'Registration remains'
foreach ($ext in $types) {
    Test-Condition (!(Test-Path -LiteralPath "$classes\Reel.Media.$ext")) "Left behind .$ext"
    $open = Get-Item -LiteralPath "$classes\.$ext\OpenWithProgids" -ErrorAction Ignore
    Test-Condition (!$open -or $open.GetValueNames() -notcontains "Reel.Media.$ext") "Left Open with for .$ext"
}
Test-Condition (!(Compare-Object $before @(Read-Defaults))) 'Changed default on uninstall'
Write-Output 'PASS uninstall, unrelated file preserved, registry and shortcuts cleaned, defaults unchanged'
