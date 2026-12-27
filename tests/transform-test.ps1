<#
Installs a package with COM libraries, comments and a restart setting, and moves a transform from one version of a package to the next.
It installs programs, so it only runs on a build server unless -Force is given.
#>
param([string]$Opkg, [switch]$Force)
$ErrorActionPreference = 'Stop'
if (-not $env:CI -and -not $Force) { throw 'This installs programs. Run it in a virtual machine with -Force.' }
$Opkg = (Resolve-Path $Opkg).Path
$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
$work = 'C:\op-transform-test'
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app", "$work\com" | Out-Null
Set-Location $work
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"

@'
using System; using System.Runtime.InteropServices;
[assembly: ComVisible(false)] [assembly: Guid("6E1B4F39-54E8-4A2C-9F61-0B7C2D4E8A11")] [assembly: System.Reflection.AssemblyVersion("1.2.0.0")]
[ComVisible(true), Guid("0F7B1B60-3E26-4C1B-8D5A-6C3E9A2F7D01"), InterfaceType(ComInterfaceType.InterfaceIsDual)] public interface IGreeter { string Greet(string name); }
[ComVisible(true), Guid("5C2D8E14-71AB-4F0E-A3C9-D1E6B8F40272"), ProgId("OpTest.Greeter"), ClassInterface(ClassInterfaceType.None)] public class Greeter : IGreeter { public string Greet(string name) { return "Hello " + name; } }
'@ | Set-Content greeter.cs
& "$framework\csc.exe" /nologo /target:library /out:com\opgreeter.dll greeter.cs | Out-Host
if ($LASTEXITCODE) { throw 'The test library could not be compiled.' }
& "$framework\regasm.exe" /nologo com\opgreeter.dll "/tlb:$work\com\opgreeter.tlb" 2>&1 | Out-Host
& "$framework\regasm.exe" /nologo /u com\opgreeter.dll "/tlb:$work\com\opgreeter.tlb" 2>&1 | Out-Host
# Two native libraries, one for each way to register. The build server has GCC.
@'
#include <windows.h>
#include <stdio.h>
static HMODULE own;
BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID reserved) { (void)reserved; if (reason == DLL_PROCESS_ATTACH) own = module; return TRUE; }
__declspec(dllexport) HRESULT WINAPI DllRegisterServer(void) {
    char path[MAX_PATH]; GetModuleFileNameA(own, path, MAX_PATH);
    return RegSetKeyValueA(HKEY_CLASSES_ROOT, "CLSID\\" ID "\\InprocServer32", NULL, REG_SZ, path, lstrlenA(path) + 1) || RegSetKeyValueA(HKEY_CLASSES_ROOT, "OpTest." NAME "\\CLSID", NULL, REG_SZ, ID, sizeof ID) ? E_FAIL : S_OK;
}
__declspec(dllexport) HRESULT WINAPI DllUnregisterServer(void) { RegDeleteTreeA(HKEY_CLASSES_ROOT, "CLSID\\" ID); RegDeleteTreeA(HKEY_CLASSES_ROOT, "OpTest." NAME); return S_OK; }
'@ | Set-Content native.c
$native = @{ opread = '{A1F6C2D0-3B47-4E15-8D92-5C0E7B1A6F31}'; opself = '{A1F6C2D0-3B47-4E15-8D92-5C0E7B1A6F32}' }
foreach ($name in $native.Keys) {
    "#define ID `"$($native[$name])`"`n#define NAME `"$name`"`n" + (Get-Content native.c -Raw) | Set-Content "$name.c"
    & gcc -shared -static-libgcc -o "com\$name.dll" "$name.c" -ladvapi32 | Out-Host
    if ($LASTEXITCODE) { throw 'The native library could not be compiled.' }
}
Copy-Item "$env:WINDIR\System32\where.exe" app\opapp.exe

function New-Package([string]$name, [string]$version, [scriptblock]$change) {
    & $Opkg new "$name.opkg" --name 'Op Transforms' --manufacturer Contoso --from app --exe opapp.exe | Out-Host
    $p = Get-Content "$name.opkg" -Raw | ConvertFrom-Json -AsHashtable
    $p.Msi.UpgradeCode = '{0D1C9A3E-5B7F-4E62-8C41-7A9B2E6D3F50}'
    $p.Product.Version = $version
    & $change $p
    $p.Output.Folder = 'out'; $p.Output.FileName = $name
    $p | ConvertTo-Json -Depth 20 | Set-Content "$name.opkg"
    & $Opkg build "$name.opkg" --msi | Out-Host
    if ($LASTEXITCODE) { throw "opkg build returned $LASTEXITCODE" }
}
function Msi([string]$arguments, [int]$expected = 0) {
    $code = (Start-Process msiexec.exe "$arguments /qn /l*v `"$work\install.log`"" -Wait -PassThru).ExitCode
    Check "msiexec $arguments gives $expected ($code)" { $code -eq $expected }
    if ($code -ne $expected) { Get-Content "$work\install.log" | Select-Object -Last 60 | Out-Host }
}
function Greets { (powershell -NoProfile -Command "(New-Object -ComObject OpTest.Greeter).Greet('you')" 2>$null) -eq 'Hello you' }
$clsid = 'HKLM:\SOFTWARE\Classes\CLSID\{5C2D8E14-71AB-4F0E-A3C9-D1E6B8F40272}'
function Registered([string]$name) { (Get-ItemProperty "HKLM:\SOFTWARE\Classes\CLSID\$($native[$name])\InprocServer32" -ErrorAction Ignore).'(default)' -eq "$folder\$name.dll" -and (Test-Path "HKLM:\SOFTWARE\Classes\OpTest.$name\CLSID") }
function Traces { @($native.Values | Where-Object { Test-Path "HKLM:\SOFTWARE\Classes\CLSID\$_" }) + @($native.Keys | Where-Object { Test-Path "HKLM:\SOFTWARE\Classes\OpTest.$_" }) }
$typeLib = 'HKLM:\SOFTWARE\Classes\TypeLib\{6E1B4F39-54E8-4A2C-9F61-0B7C2D4E8A11}'
$folder = 'C:\Program Files\Op Transforms'

try {
    Write-Host 'COM libraries, comments and restarts'
    Check 'the class is not there before' { -not (Greets) -and -not (Test-Path $clsid) }
    New-Package 'com' '1.0.0' {
        param($p)
        $p.Product.Comments = 'Asked for by finance'
        $p.Msi.Restart = 'Never'
        $p.Files = @('opgreeter.dll', 'opgreeter.tlb', 'opread.dll', 'opself.dll' | ForEach-Object { @{ Id = $_; SourcePath = "com\$_"; DirectoryId = 'INSTALLDIR'; Name = $_ } })
        $p.ComLibraries = @(@{ Id = 'net'; FileId = 'opgreeter.dll' }, @{ Id = 'tlb'; FileId = 'opgreeter.tlb' }, @{ Id = 'read'; FileId = 'opread.dll' }, @{ Id = 'self'; FileId = 'opself.dll'; Method = 'SelfRegister' })
    }
    Check 'building it registered nothing here' { -not (Test-Path $clsid) -and -not (Test-Path $typeLib) -and -not (Traces) }
    Check 'the tables say never to restart' { (& $Opkg query out\com.msi "SELECT ``Value`` FROM ``Property`` WHERE ``Property`` = 'REBOOT'") -eq 'ReallySuppress' }
    Msi "/i `"$work\out\com.msi`""
    Check 'a program can use the .NET class' { Greets }
    Check 'its registration points into the package' { (Get-ItemProperty "$clsid\InprocServer32").CodeBase -like '*Op Transforms?opgreeter.dll' }
    Check 'the type library is registered' { (Get-ChildItem $typeLib -Recurse | Get-ItemProperty).'(default)' -like "$folder\opgreeter.tlb" }
    Check 'the native library is registered by the package' { Registered 'opread' }
    Check 'the library that registers itself did' { Registered 'opself' }
    $entry = Get-ChildItem HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall | Get-ItemProperty | Where-Object DisplayName -eq 'Op Transforms'
    Check 'the comments are in the list of programs' { $entry.Comments -eq 'Asked for by finance' }
    Msi "/x `"$work\out\com.msi`""
    Check 'nothing of it is left' { -not (Test-Path $clsid) -and -not (Test-Path $typeLib) -and -not (Traces) -and -not (Test-Path $folder) }

    Write-Host 'A transform for the next version'
    $registry = { param($p, [string[]]$names) $p.Registry = @($names | ForEach-Object { @{ Id = "r_$_"; Key = 'Software\OpTransforms'; Name = $_; Value = "[$($_.ToUpper())]" } }) }
    New-Package 'one' '1.0.0' { param($p) & $registry $p @('Server', 'Mode'); $p.Properties = @(@{ Id = 'SERVER'; Name = 'SERVER'; Value = 'vendor-1' }, @{ Id = 'MODE'; Name = 'MODE'; Value = 'normal' }) }
    New-Package 'two' '2.0.0' { param($p) & $registry $p @('Server', 'Mode', 'Channel'); $p.Properties = @(@{ Id = 'SERVER'; Name = 'SERVER'; Value = 'vendor-2' }, @{ Id = 'MODE'; Name = 'MODE'; Value = 'normal' }, @{ Id = 'CHANNEL'; Name = 'CHANNEL'; Value = 'stable' }) }
    & $Opkg set out\one.msi SERVER=ours MODE=managed EXTRA=1 --out "$work\one.mst" | Out-Host
    $said = & $Opkg transform review out\one.msi one.mst out\two.msi --out two.mst
    $said | Out-Host
    Check 'it says what needs a decision, and saves nothing' { $LASTEXITCODE -eq 1 -and ($said -match 'SERVER') -and ($said -match '1 need a decision') -and ($said -match 'CHANNEL') -and -not (Test-Path two.mst) }
    & $Opkg transform review out\one.msi one.mst out\two.msi --out two.mst --keep-mine | Out-Host
    Check 'the new transform is there' { $LASTEXITCODE -eq 0 -and (Test-Path two.mst) }
    Msi "/i `"$work\out\two.msi`" TRANSFORMS=`"$work\two.mst`""
    $values = Get-ItemProperty HKLM:\SOFTWARE\OpTransforms
    Check 'the new version has our values and its own' { $values.Server -eq 'ours' -and $values.Mode -eq 'managed' -and $values.Channel -eq 'stable' }
    Msi "/x `"$work\out\two.msi`""
    & $Opkg transform review out\one.msi one.mst out\two.msi --out new.mst --use-new | Out-Host
    Msi "/i `"$work\out\two.msi`" TRANSFORMS=`"$work\new.mst`""
    Check 'or the values of the new version where both changed them' { ($v = Get-ItemProperty HKLM:\SOFTWARE\OpTransforms).Server -eq 'vendor-2' -and $v.Mode -eq 'managed' }
    Msi "/x `"$work\out\two.msi`""
}
finally { Set-Location C:\ }
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
