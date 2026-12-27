<#
Installs packages as SYSTEM that close a program and a service, and that bring fonts and browser extensions, and looks at what they do.
It installs programs, so it only runs on a build server unless -Force is given.
#>
param([string]$Opkg, [string]$Pictures, [switch]$Force)
$ErrorActionPreference = 'Stop'
if (-not $env:CI -and -not $Force) { throw 'This installs programs. Run it in a virtual machine with -Force.' }
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$Opkg = (Resolve-Path $Opkg).Path
$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
function Until([scriptblock]$test, [int]$seconds = 30) {
    for ($end = (Get-Date).AddSeconds($seconds); (Get-Date) -lt $end; Start-Sleep -Milliseconds 300) { if (& $test) { return $true } }
    $false
}
function Picture([string]$name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    New-Item -ItemType Directory -Force $Pictures | Out-Null
    $image.Save((Join-Path $Pictures "extras-$name.png"))
}

$work = 'C:\op-extras-test'
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app" | Out-Null
Set-Location $work
$log = "$work\install.log"
$said = "$work\said.txt"

# A program with a window, that is also a service.
@'
using System; using System.IO; using System.ServiceProcess; using System.Windows.Forms;
class Service : ServiceBase { protected override void OnStart(string[] a) { } }
static class Program {
    [STAThread] static void Main(string[] a) {
        if (a.Length > 0 && a[0] == "service") { ServiceBase.Run(new Service()); return; }
        File.AppendAllText(@"C:\op-extras-test\said.txt", string.Join("+", a) + "\r\n");
        Application.Run(new Form { Text = "Op Victim" });
    }
}
'@ | Set-Content victim.cs
function Compile([string]$version) {
    "[assembly: System.Reflection.AssemblyFileVersion(`"$version`")]" | Set-Content version.cs
    & "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:app\opvictim.exe /r:System.ServiceProcess.dll victim.cs version.cs | Out-Host
    if ($LASTEXITCODE) { throw 'The test program could not be compiled.' }
}
Compile '1.0.0.0'
# The service is on the computer before, as one of another product would be.
Copy-Item app\opvictim.exe opservice.exe
New-Service OpExtrasService "$work\opservice.exe service" -StartupType Automatic | Start-Service

# A copy of a font under a name that no computer has.
$bytes = [System.IO.File]::ReadAllBytes("$env:WINDIR\Fonts\arial.ttf")
$latin = [System.Text.Encoding]::Latin1
$text = $latin.GetString($bytes)
foreach ($encoding in $latin, [System.Text.Encoding]::BigEndianUnicode) { $text = $text.Replace($latin.GetString($encoding.GetBytes('Arial')), $latin.GetString($encoding.GetBytes('Opkgx'))) }
[System.IO.File]::WriteAllBytes("$work\opkgx.ttf", $latin.GetBytes($text))

# An extension without a signature is enough for the package. A browser would not take it.
$manifest = [System.IO.MemoryStream]::new()
$zip = [System.IO.Compression.ZipArchive]::new($manifest, 'Create', $true)
$writer = [System.IO.StreamWriter]::new($zip.CreateEntry('manifest.json').Open()); $writer.Write('{ "manifest_version": 3, "name": "Op Extension", "version": "2.5" }'); $writer.Dispose(); $zip.Dispose()
$fileId = 'abcdefghijklmnopabcdefghijklmnop'
$key = [byte[]](0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF, 0x01, 0x23, 0x45, 0x67, 0x89, 0xAB, 0xCD, 0xEF)
$header = [byte[]](@(0x82, 0xF1, 0x04, 0x12, 0x0A, 0x10) + $key)
[System.IO.File]::WriteAllBytes("$work\op.crx", [byte[]]($latin.GetBytes('Cr24') + [BitConverter]::GetBytes(3) + [BitConverter]::GetBytes($header.Length) + $header + $manifest.ToArray()))
$storeId = 'ddkjiahejlhfcafbddmgiahcphecmpfh'

function New-Package([string]$name, [string]$version, [scriptblock]$change) {
    & $Opkg new "$name.opkg" --name 'Op Extras' --manufacturer Contoso --from app --exe opvictim.exe | Out-Host
    $p = Get-Content "$name.opkg" -Raw | ConvertFrom-Json -AsHashtable
    $p.Msi.UpgradeCode = '{5B0B1A5E-3B0B-4B57-9B0E-0C7D6C1F6E12}'
    $p.Product.Version = $version
    $p.Closing = @(@{ Id = 'p'; Kind = 'Program'; Name = 'opvictim' }, @{ Id = 's'; Kind = 'Service'; Name = 'OpExtrasService' })
    # Waits, so that there is time to look, and fails when it is told to.
    $p.CustomActions = @(@{ Id = 'wait'; Name = 'WaitForTest'; Kind = 'PowerShell'; Condition = 'NOT REMOVE="ALL"'; Target = "for (`$i = 0; `$i -lt 180 -and -not (Test-Path '$work\go.txt'); `$i++) { Start-Sleep -Milliseconds 500 }`nif ((Get-Content '$work\go.txt') -eq 'fail') { throw 'told to' }" })
    & $change $p
    $p.Output.Folder = 'out'; $p.Output.FileName = $name
    $p | ConvertTo-Json -Depth 20 | Set-Content "$name.opkg"
    & $Opkg build "$name.opkg" --msi | Out-Host
    if ($LASTEXITCODE) { throw "opkg build returned $LASTEXITCODE" }
}

function Start-AsSystem([string]$arguments) {
    Remove-Item "$work\exit.txt", "$work\go.txt", $log -ErrorAction Ignore
    "@echo off`r`nmsiexec.exe $arguments /qn /l*v `"$log`"`r`necho %errorlevel%> `"$work\exit.txt`"" | Set-Content "$work\run.cmd" -Encoding ascii
    Register-ScheduledTask OpExtrasTest -Force -Principal (New-ScheduledTaskPrincipal -UserId S-1-5-18 -RunLevel Highest) -Action (New-ScheduledTaskAction -Execute "$work\run.cmd") | Out-Null
    Start-ScheduledTask OpExtrasTest
}
function Go([string]$how = 'on') { $how | Set-Content "$work\go.tmp"; Rename-Item "$work\go.tmp" go.txt }
function Exits([string]$what, [int]$expected) {
    [void](Until { Test-Path "$work\exit.txt" } 120); Start-Sleep -Milliseconds 300
    $code = if (Test-Path "$work\exit.txt") { [int](Get-Content "$work\exit.txt") } else { 'nothing' }
    Check "$what ($code)" { $code -eq $expected }
    if ($code -ne $expected -and (Test-Path $log)) { Get-Content $log | Select-Object -Last 60 | Out-Host }
}
function Victims { @(Get-CimInstance Win32_Process -Filter "Name = 'opvictim.exe'") }
function Closers([string]$part) { @(Get-CimInstance Win32_Process -Filter "Name = 'Closing.exe'" | Where-Object { $_.CommandLine -like "*$part*" }) }
$debugger = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\opvictim.exe'
$tool = 'C:\Program Files (x86)\Common Files\OpenPackager Closing'
$taskName = 'OpenPackager - open programs again'
function Open-Victim([string]$path = "$work\app\opvictim.exe") { Start-Process $path 'a "b c"'; [void](Until { Victims } 15); Start-Sleep 1 }
function Waiting { Until { (Test-Path $log) -and (Get-Content $log | Select-String 'Executing op: CustomActionSchedule\(Action=WaitForTest') } 90 }
function Check-Closed {
    Check 'the installation gets to its middle' { Waiting }
    Check 'the program is closed' { -not (Victims) }
    Check 'it is kept closed' { (Get-ItemProperty $debugger).Debugger -like '*Closing.exe*blocked*' }
    Check 'the service is stopped and disabled' { ($s = Get-Service OpExtrasService).Status -eq 'Stopped' -and $s.StartType -eq 'Disabled' }
    Check 'something watches the installation' { Closers ' watch ' }
    Check 'a task would open it again after a restart' { (Get-ScheduledTask $taskName).Principal.UserId -match 'SYSTEM|S-1-5-18' }
}
function Check-Open([string]$when) {
    Check "$when, programs can be opened" { Until { -not (Test-Path $debugger) } }
    Check "$when, the service runs as before" { Until { ($s = Get-Service OpExtrasService).Status -eq 'Running' -and $s.StartType -eq 'Automatic' } }
    Check "$when, nothing is left" { Until { -not (Test-Path $tool) -and -not (Test-Path HKLM:\SOFTWARE\OpenPackager\Closing) -and -not (Get-ScheduledTask $taskName -ErrorAction Ignore) } }
    Check "$when, Windows does not want a restart for it" { -not ((Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction Ignore).PendingFileRenameOperations -like '*OpenPackager Closing*') }
}
function Installed-Fonts { powershell -NoProfile -Command "Add-Type -AssemblyName System.Drawing; [System.Drawing.Text.InstalledFontCollection]::new().Families.Name" }
$installed = 'C:\Program Files\Op Extras\opvictim.exe'
$chrome = 'HKLM:\SOFTWARE\Policies\Google\Chrome\ExtensionSettings'
$edge = 'HKLM:\SOFTWARE\Policies\Microsoft\Edge\ExtensionSettings'
$fonts = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts'

try {
    New-Package 'one' '1.0.0' {
        param($p)
        $p.Directories += @{ Id = 'FontsFolder'; ParentId = 'TARGETDIR'; Name = '.' }
        $p.Files += @{ Id = 'font'; SourcePath = 'opkgx.ttf'; DirectoryId = 'FontsFolder'; Name = 'opkgx.ttf' }
        $p.BrowserExtensions = @(@{ Id = 'store'; Name = 'Store'; ExtensionId = $storeId; Source = 'ChromeWebStore'; InChrome = $true; InEdge = $true }, @{ Id = 'file'; Name = 'File'; ExtensionId = $fileId; Source = 'File'; SourcePath = 'op.crx'; InChrome = $true; InEdge = $true })
    }
    Compile '2.0.0.0'
    New-Package 'two' '2.0.0' { param($p) }
    New-Package 'asks' '3.0.0' { param($p) $p.CustomActions = @(); $p.Warning.Enabled = $true; $p.Warning.OnlyWhenRunning = $true; $p.Warning.Minutes = 1; $p.Warning.WhenTimeIsUp = 'Continue' }

    Write-Host 'Installing while the program is open'
    Open-Victim
    Check 'the program is open' { Victims }
    Start-AsSystem "/i `"$work\out\one.msi`""
    Check-Closed
    Remove-Item $said
    Start-Process "$work\app\opvictim.exe" 'later "x y"'
    Check 'opening it shows a message' { Until { Closers ' blocked ' } 15 }
    Start-Sleep 2; Picture 'blocked'
    Check 'and does not open it' { -not (Victims) -and -not (Test-Path $said) }
    Go
    Exits 'it is installed' 0
    Check 'the program opens by itself, with what it was given' { (Until { Test-Path $said }) -and (Get-Content $said) -eq 'later+x y' }
    Check-Open 'afterwards'

    Write-Host 'Fonts and extensions'
    Check 'the font is there' { Test-Path "$env:WINDIR\Fonts\opkgx.ttf" }
    Check 'and registered' { (Get-Item $fonts).Property -like 'Opkgx*' }
    Check 'programs see it' { (Installed-Fonts) -contains 'Opkgx' }
    foreach ($browser in $chrome, $edge) {
        Check "$($browser.Split('\')[4]) is told about the store" { ($v = (Get-ItemProperty $browser).$storeId | ConvertFrom-Json).installation_mode -eq 'force_installed' -and $v.update_url -eq 'https://clients2.google.com/service/update2/crx' }
        Check "$($browser.Split('\')[4]) is told about the file" {
            $v = (Get-ItemProperty $browser).$fileId | ConvertFrom-Json
            $list = [xml](Get-Content ([Uri]$v.update_url).LocalPath -Raw)
            $list.gupdate.app.appid -eq $fileId -and $list.gupdate.app.updatecheck.version -eq '2.5' -and (Get-FileHash ([Uri]$list.gupdate.app.updatecheck.codebase).LocalPath).Hash -eq (Get-FileHash "$work\op.crx").Hash
        }
    }
    $program = "$env:ProgramFiles\Google\Chrome\Application\chrome.exe"
    $browserRun = Start-Process $program "--user-data-dir=$work\profile --no-first-run --no-default-browser-check about:blank" -PassThru
    Check 'Chrome installs the extension by itself' { Until { Test-Path "$work\profile\Default\Extensions\$storeId" } 90 }
    # Chrome's own processes of this profile only.
    Get-CimInstance Win32_Process -Filter "Name = 'chrome.exe'" | Where-Object { $_.ProcessId -eq $browserRun.Id -or $_.CommandLine -like "*$work\profile*" } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction Ignore }

    Write-Host 'An upgrade that fails'
    Victims | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
    Open-Victim $installed
    Start-AsSystem "/i `"$work\out\two.msi`""
    Check-Closed
    Go 'fail'
    Exits 'it fails' 1603
    Check-Open 'after it'
    Check 'the old version is back' { (Get-Item $installed).VersionInfo.FileVersion -eq '1.0.0.0' }
    Check 'with its font and extensions' { (Get-Item $fonts).Property -like 'Opkgx*' -and (Get-ItemProperty $chrome).$storeId -and (Get-ItemProperty $chrome).$fileId }

    Write-Host 'An installation that is cut off'
    Open-Victim $installed
    Start-AsSystem "/i `"$work\out\two.msi`""
    Check-Closed
    Get-Process msiexec | Stop-Process -Force
    Check-Open 'when Windows Installer was ended'
    Go
    [void](Until { Test-Path "$work\exit.txt" })

    Write-Host 'An upgrade of a program that is open'
    Open-Victim $installed
    Start-AsSystem "/i `"$work\out\two.msi`""
    Check-Closed
    Go
    Exits 'it needs no restart' 0
    Check 'the new version is there' { (Get-Item $installed).VersionInfo.FileVersion -eq '2.0.0.0' }
    Check-Open 'after it'
    Check 'the font of the old version is gone' { -not ((Get-Item $fonts).Property -like 'Opkgx*') -and -not ((Installed-Fonts) -contains 'Opkgx') }
    Check 'and so are its extensions' { -not (Test-Path $chrome) -and -not (Test-Path $edge) -and -not (Test-Path 'C:\Program Files\Op Extras\Browser extensions') }

    Write-Host 'With the user warning'
    Open-Victim $installed
    Start-AsSystem "/i `"$work\out\asks.msi`""
    Check 'people are asked, because the program is open' { Until { Get-CimInstance Win32_Process -Filter "Name = 'OpenPackager.Popup.exe'" | Where-Object { $_.CommandLine -like '*--show*' } } 60 }
    Start-Sleep 3; Picture 'asks'
    Check 'until then it stays open' { Victims }
    Exits 'it installs when the time is up' 0
    Check 'the program was closed' { -not (Victims) }
    Check-Open 'after it'

    Write-Host 'Removing it'
    Open-Victim $installed
    Start-AsSystem "/x `"$work\out\asks.msi`""
    Exits 'nobody is asked' 0
    Check 'the program was closed and is gone' { -not (Victims) -and -not (Test-Path $installed) }
    Check-Open 'after it'
}
finally {
    Unregister-ScheduledTask OpExtrasTest -Confirm:$false -ErrorAction Ignore
    Stop-Service OpExtrasService -ErrorAction Ignore
    sc.exe delete OpExtrasService | Out-Null
    Set-Location C:\
}
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
