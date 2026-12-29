<#
Installs one package that lets people choose, for everyone and for one person: without windows, through the setup wizard, and as somebody
without administrator rights. It changes the computer, so it only runs on a build server unless -Force is given. Use a virtual machine.
#>
param([string]$Opkg, [string]$Pictures, [switch]$Force)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\finish.ps1"
if (-not $env:CI -and -not $Force) { throw 'This changes the computer. Run it in a virtual machine with -Force.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing

$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
function Opkg { & $Opkg @args | Out-Host; if ($LASTEXITCODE) { throw "opkg $($args[0]) returned $LASTEXITCODE" } }
function Tell([string]$log) { Get-Content $log -ErrorAction Ignore | Select-String 'return value 3', 'error', 'ALLUSERS', 'MSIINSTALLPERUSER', 'INSTALLFOR' | Select-Object -First 30 | Out-Host }
function Msi([string]$arguments) {
    $code = Finish msiexec "$arguments /qn /l*v `"$work\msi.log`"" "$work\msi.log"
    if ($code -ne 0) { Write-Host "  FAIL  msiexec $arguments returned $code"; $script:failures++; Tell "$work\msi.log" }
}
function Picture([string]$name) {
    if (-not $Pictures) { return }
    New-Item -ItemType Directory -Force $Pictures | Out-Null
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $image.Save((Join-Path $Pictures "$name.png"))
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) 'openpackager-scope-test'
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app" | Out-Null
Set-Location $work
@'
using System.ServiceProcess;
class Probe : ServiceBase { static void Main() { Run(new Probe()); } }
'@ | Set-Content probe.cs
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:app\probe.exe /r:System.ServiceProcess.dll probe.cs
if ($LASTEXITCODE) { throw 'The test program could not be compiled.' }

Write-Host 'Building'
Opkg new both.opkg --name 'Op Both' --manufacturer Contoso --from app --exe probe.exe
$p = Get-Content both.opkg -Raw | ConvertFrom-Json -AsHashtable
$exe = $p.Shortcuts[0].TargetFileId
$p.Msi.Scope = 'Choice'; $p.Msi.Ui = 'Wizard'; $p.Msi.SetupExe = $true
$p.Services = @(@{ Id = 'svc'; Name = 'OpBothSvc'; DisplayName = 'Op Both'; FileId = $exe })
$p.Registry = @(@{ Id = 'r1'; Key = 'Software\OpBothMachine'; Name = 'Name'; Value = 'x' }, @{ Id = 'r2'; Root = 'MachineOrUser'; Key = 'Software\OpBothEither'; Name = 'Name'; Value = 'x' })
$p.Environment = @(@{ Id = 'e1'; Name = 'OPBOTH'; Value = '[INSTALLDIR]'; IsSystem = $true })
$p.FileAssociations = @(@{ Id = 'a1'; Extension = 'opboth'; Description = 'Both'; FileId = $exe })
function Build([string]$name, [string]$version, [bool]$suggestMe) {
    $p.Product.Version = $version; $p.Msi.SuggestPerUser = $suggestMe
    $p | ConvertTo-Json -Depth 20 | Set-Content both.opkg
    Opkg build both.opkg --msi --out "$work\$name"
    (Get-ChildItem "$work\$name\*.msi").FullName
}
$one = Build one '1.0.0' $false | Select-Object -Last 1
$two = Build two '2.0.0' $false | Select-Object -Last 1
$three = Build three '3.0.0' $true | Select-Object -Last 1

$everyone = "$env:ProgramFiles\Op Both\probe.exe"; $me = "$env:LOCALAPPDATA\Programs\Op Both\probe.exe"
$list = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
function Entries { @('HKLM:', 'HKCU:' | ForEach-Object { Get-ItemProperty "$_\$list" -ErrorAction Ignore } | Where-Object { $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -eq 'Op Both' }) }
function ForEveryone([string]$version) {
    Check 'the program is in Program Files' { (Test-Path $everyone) -and -not (Test-Path $me) }
    Check 'the service is there' { Get-Service OpBothSvc -ErrorAction Ignore }
    Check 'the value for the computer is there' { Test-Path HKLM:\SOFTWARE\OpBothMachine }
    Check 'the value for either is with the computer' { (Test-Path HKLM:\SOFTWARE\OpBothEither) -and -not (Test-Path HKCU:\SOFTWARE\OpBothEither) }
    Check 'the file type is with the computer' { Test-Path HKLM:\SOFTWARE\Classes\.opboth }
    Check 'the variable is one of the system' { [Environment]::GetEnvironmentVariable('OPBOTH', 'Machine') -and -not [Environment]::GetEnvironmentVariable('OPBOTH', 'User') }
    Check "it is listed once, as $version" { $e = Entries; $e.Count -eq 1 -and $e[0].DisplayVersion -eq $version -and $e[0].PSPath -like '*LOCAL_MACHINE*' }
}
function ForMe([string]$version) {
    Check 'the program is in the profile' { (Test-Path $me) -and -not (Test-Path $everyone) }
    Check 'there is no service' { -not (Get-Service OpBothSvc -ErrorAction Ignore) }
    Check 'there is no value for the computer' { -not (Test-Path HKLM:\SOFTWARE\OpBothMachine) }
    Check 'the value for either is with the user' { (Test-Path HKCU:\SOFTWARE\OpBothEither) -and -not (Test-Path HKLM:\SOFTWARE\OpBothEither) }
    Check 'the file type is with the user' { (Test-Path HKCU:\SOFTWARE\Classes\.opboth) -and -not (Test-Path HKLM:\SOFTWARE\Classes\.opboth) }
    Check 'the variable is one of the user' { [Environment]::GetEnvironmentVariable('OPBOTH', 'User') -and -not [Environment]::GetEnvironmentVariable('OPBOTH', 'Machine') }
    # Windows lists it for the whole computer when an administrator without account control installs it.
    Check "it is listed once, as $version" { $e = Entries; $e.Count -eq 1 -and $e[0].DisplayVersion -eq $version }
}
function Gone {
    Check 'everything is gone' {
        -not (Test-Path $everyone) -and -not (Test-Path $me) -and -not (Get-Service OpBothSvc -ErrorAction Ignore) -and -not (Test-Path HKLM:\SOFTWARE\OpBothMachine) -and (Entries).Count -eq 0 -and
        -not (Test-Path HKLM:\SOFTWARE\OpBothEither) -and -not (Test-Path HKCU:\SOFTWARE\OpBothEither) -and -not [Environment]::GetEnvironmentVariable('OPBOTH', 'User') -and -not [Environment]::GetEnvironmentVariable('OPBOTH', 'Machine')
    }
}

# Windows Server refuses this unless it is allowed. Windows 10 and 11 always allow it.
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Installer'
New-Item $policy -Force -ErrorAction Ignore | Out-Null; Set-ItemProperty $policy DisableMSI 0 -Type DWord

Write-Host 'Without windows, as suggested: everyone'
Msi "/i `"$one`""; ForEveryone '1.0.0'
Write-Host 'Updating that'
Msi "/i `"$two`""; ForEveryone '2.0.0'
Msi "/x `"$two`""; Gone
Write-Host 'Without windows, told to install for one person'
Msi "/i `"$one`" MSIINSTALLPERUSER=1"; ForMe '1.0.0'
Msi "/i `"$two`" MSIINSTALLPERUSER=1"; ForMe '2.0.0'
Msi "/x `"$two`""; Gone
Write-Host 'A package that suggests one person, told to install for everyone'
Msi "/i `"$three`" ALLUSERS=1"; ForEveryone '3.0.0'
Msi "/x `"$three`""; Gone
Write-Host 'The same as suggested'
Msi "/i `"$three`""; ForMe '3.0.0'
Msi "/x `"$three`""; Gone
Write-Host 'The setup .exe'
$setup = (Get-ChildItem one\*.exe).FullName
Check 'installs for one person' { (Finish $setup '/quiet MSIINSTALLPERUSER=1') -eq 0 }; ForMe '1.0.0'
Check 'removes it' { (Finish $setup '/quiet /uninstall') -eq 0 }; Gone

# ---- The wizard ----
$walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
function Window { foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [System.Windows.Automation.Condition]::TrueCondition)) { if ($w.Current.Name -like 'Op Both*' -and $w.Current.ClassName -like 'Msi*') { return $w } } }
function Find([string]$name) {
    for ($i = 0; $i -lt 60; $i++) {
        if ($w = Window) { foreach ($e in $w.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition)) { if ("$($e.Current.Name)".Replace('&', '') -like $name -and $e.Current.IsEnabled -and -not $e.Current.IsOffscreen) { return $e } } }
        Start-Sleep -Milliseconds 500
    }
    if ($w = Window) { $w.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { "$($_.Current.ControlType.ProgrammaticName) '$($_.Current.Name)'" } | Out-Host }
    throw "There is no '$name'."
}
function Press([string]$name) {
    $e = Find $name; $pattern = $null
    if ($e.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern) -and $e.Current.ControlType -eq [System.Windows.Automation.ControlType]::RadioButton) { $pattern.Select() }
    elseif ($e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke() }
    else { throw "'$name' cannot be pressed." }
    Start-Sleep -Milliseconds 700
}
function Chosen([string]$name) { (Find $name).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected }
function Wizard([string]$msi, [string]$picture, [scriptblock]$choose, [string]$folder, [string]$first, [string]$last) {
    $log = "$work\$picture.log"
    $ui = Start-Process msiexec "/i `"$msi`" /l*v `"$log`"" -PassThru
    $ui.Handle | Out-Null
    try {
        if ($first) { Check "the first page says: $first" { Find "$first*wizard installs*" }; Picture "$picture-welcome" }
        Press 'Next'; Find 'Only me' | Out-Null; Picture "$picture-who"
        & $choose
        Press 'Next'; Find 'Change*' | Out-Null; Picture "$picture-folder"
        $shown = (Window).FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $v = $null; if ($_.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$v)) { $v.Current.Value } }
        Check "the folder page shows $folder" { $shown -contains "$folder\" }
        if ($shown -notcontains "$folder\") { Write-Host "    it shows: $shown" }
        Press 'Next'; Find 'Install' | Out-Null; Picture "$picture-ready"
        if ($last) { Check "the last page says: $last" { Find "$last*" } } else { Check 'the last page mentions no other version' { -not ((Window).FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition) | Where-Object { $_.Current.Name -like '*already installed*' -and -not $_.Current.IsOffscreen }) } }
        Press 'Install'; Press 'Finish'
        Check 'the wizard ends well' { $ui.WaitForExit(120000) -and $ui.ExitCode -eq 0 }
        Get-Content $log | Select-String 'FindRelated', 'OLDPRODUCT', 'ALLUSERS', 'MSIINSTALLPERUSER', 'RemoveExisting' | ForEach-Object { "    LOG $_" } | Out-Host
    }
    catch { Write-Host "  FAIL  $($_.Exception.Message)"; $script:failures++; Picture "$picture-failed"; Tell $log; Stop-Process $ui -Force -ErrorAction Ignore }
}
$inPrograms = Split-Path $everyone; $inProfile = Split-Path $me
Write-Host 'The wizard, only for me'
Wizard $one 'me' { Check 'everyone is suggested' { Chosen 'Everyone*' }; Press 'Only me' } $inProfile; ForMe '1.0.0'
Write-Host 'The wizard, updating it'
Wizard $two 'me-again' { Check 'what is installed is suggested' { Chosen 'Only me' }; Check 'and it says why' { Find 'It is already installed for you*' } } $inProfile '' 'Op Both is already installed. Setup will update it to version 2.0.0.'; ForMe '2.0.0'
Msi "/x `"$two`""; Gone
Write-Host 'The wizard, for everyone, where one person is suggested'
Wizard $three 'everyone' { Check 'one person is suggested' { Chosen 'Only me' }; Press 'Everyone*' } $inPrograms; ForEveryone '3.0.0'
Msi "/x `"$three`""; Gone

Write-Host 'The wizard, updating what everyone has'
Msi "/i `"$one`""
$says = 'Op Both 1.0.0 is already installed. Setup will update it to version 2.0.0.'
Wizard $two 'everyone-again' { Check 'what is installed is suggested' { Chosen 'Everyone*' } } $inPrograms $says $says; ForEveryone '2.0.0'
Msi "/x `"$two`""; Gone

Write-Host 'Somebody without administrator rights'
$secret = ConvertTo-SecureString ('Aa1!' + [guid]::NewGuid()) -AsPlainText -Force
New-LocalUser opplain -Password $secret | Out-Null
Add-LocalGroupMember -SID S-1-5-32-545 -Member opplain -ErrorAction Ignore
$public = 'C:\Users\Public\opplain'
try {
    New-Item -ItemType Directory $public -Force | Out-Null
    Copy-Item $one "$public\one.msi"; Copy-Item $setup "$public\setup.exe"
    icacls $public /grant 'opplain:(OI)(CI)M' | Out-Null
    @'
@echo off
rem The account starts with the variables of the one that runs this test.
set TEMP=C:\Users\Public\opplain
set TMP=C:\Users\Public\opplain
msiexec /i C:\Users\Public\opplain\one.msi /qn MSIINSTALLPERUSER=1 /l*v C:\Users\Public\opplain\install.log
echo installed %errorlevel%
if exist "C:\Users\opplain\AppData\Local\Programs\Op Both\probe.exe" echo files there
msiexec /x C:\Users\Public\opplain\one.msi /qn
echo removed %errorlevel%
C:\Users\Public\opplain\setup.exe /quiet MSIINSTALLPERUSER=1
echo setup %errorlevel%
C:\Users\Public\opplain\setup.exe /quiet /uninstall
echo unsetup %errorlevel%
if not exist "C:\Users\opplain\AppData\Local\Programs\Op Both\probe.exe" echo files gone
'@ | Set-Content "$public\run.cmd"
    $run = Start-Process cmd.exe "/c $public\run.cmd > $public\out.txt 2>&1" -Credential ([pscredential]::new('opplain', $secret)) -LoadUserProfile -WorkingDirectory $public -PassThru
    if (-not $run.WaitForExit(240000)) { $run.Kill($true) }
    $said = Get-Content "$public\out.txt" -Raw
    Write-Host $said
    foreach ($line in 'installed 0', 'files there', 'removed 0', 'setup 0', 'unsetup 0', 'files gone') { Check $line { $said -match "(?m)^$line" } }
    if ($said -notmatch 'installed 0') { Tell "$public\install.log" }
}
finally { Remove-LocalUser opplain; Remove-Item $public -Recurse -Force -ErrorAction Ignore }

Set-Location $PSScriptRoot
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
