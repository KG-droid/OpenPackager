<#
Installs packages that use one setting after the other and looks at what they do: whether programs start, open files,
run as services and keep what they should keep. Uses a program that writes down how it was started.
It changes the computer, so it only runs on a build server unless -Force is given. Use a virtual machine.
#>
param([string]$Opkg, [switch]$Force)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\finish.ps1"
if (-not $env:CI -and -not $Force) { throw 'This changes the computer. Run it in a virtual machine with -Force.' }

$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
function Opkg { & $Opkg @args | Out-Host; if ($LASTEXITCODE) { throw "opkg $($args[0]) returned $LASTEXITCODE" } }
function Msi([string]$arguments, [int]$expected = 0) {
    $code = Finish msiexec "$arguments /qn /l*v `"$work\msi.log`"" "$work\msi.log"
    if ($code -eq $expected) { return }
    Write-Host "  FAIL  msiexec $arguments returned $code instead of $expected"; $script:failures++
    if ($expected -eq 0) { Get-Content "$work\msi.log" | Select-String 'return value 3', 'error' | Select-Object -First 15 | Out-Host }
}
$log = 'C:\Users\Public\opprobe.txt'
function Said([string]$pattern, [int]$seconds = 20) {
    # Programs that Windows starts take a moment.
    for ($i = 0; $i -lt $seconds * 2; $i++) {
        if ((Test-Path $log) -and ($line = Get-Content $log -ErrorAction Ignore | Where-Object { $_ -like $pattern } | Select-Object -First 1)) { return $line }
        Start-Sleep -Milliseconds 500
    }
}
function Forget { Remove-Item $log -ErrorAction Ignore }

$work = Join-Path ([System.IO.Path]::GetTempPath()) 'openpackager-behaviour-test'
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app" | Out-Null
Set-Location $work
@'
using System; using System.IO; using System.ServiceProcess; using Microsoft.Win32;
class Probe : ServiceBase {
    static void Say(string how, string[] args) {
        object setting = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\OpProbe", "Name", null);
        for (int i = 0; i < 20; i++) try { File.AppendAllText(@"C:\Users\Public\opprobe.txt", how + "|" + string.Join("+", args) + "|" + Environment.CurrentDirectory + "|" + setting + "\r\n"); return; } catch (IOException) { System.Threading.Thread.Sleep(50); }
    }
    protected override void OnStart(string[] args) { Say("service", args); }
    static int Main(string[] args) {
        if (args.Length > 0 && args[0] == "service") { Run(new Probe()); return 0; }
        Say("started", args);
        return args.Length > 0 && args[0] == "fail" ? 5 : 0;
    }
}
'@ | Set-Content probe.cs
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:app\opprobe.exe /r:System.ServiceProcess.dll probe.cs
if ($LASTEXITCODE) { throw 'The test program could not be compiled.' }
foreach ($name in 'config', 'keep', 'secret', 'extra') { "$name one" | Set-Content "$name.txt" }

# ---- MSI ------------------------------------------------------------------------------------------------------------------------
Write-Host 'Building the MSI'
Opkg new probe.opkg --name 'Op Probe' --manufacturer Contoso --from app --exe opprobe.exe
$p = Get-Content probe.opkg -Raw | ConvertFrom-Json -AsHashtable
$exe = $p.Shortcuts[0].TargetFileId
$p.Product.HelpUrl = 'https://example.com/help'
$p.Msi.DisableRemove = $true; $p.Msi.DisableRepair = $true
$p.Features += @{ Id = 'Extra'; Title = 'Extra'; InstallByDefault = $false }
$p.Files = @(
    @{ Id = 'config'; SourcePath = 'config.txt'; DirectoryId = 'INSTALLDIR'; Name = 'config.txt'; NeverOverwrite = $true }
    @{ Id = 'keep'; SourcePath = 'keep.txt'; DirectoryId = 'INSTALLDIR'; Name = 'keep.txt'; KeepOnUninstall = $true }
    @{ Id = 'secret'; SourcePath = 'secret.txt'; DirectoryId = 'INSTALLDIR'; Name = 'secret.txt'; Hidden = $true; ReadOnly = $true }
    @{ Id = 'extra'; SourcePath = 'extra.txt'; DirectoryId = 'INSTALLDIR'; Name = 'extra.txt'; FeatureId = 'Extra' })
$p.Directories += @{ Id = 'Logs'; ParentId = 'INSTALLDIR'; Name = 'Logs'; CreateIfEmpty = $true }
$p.Directories += @{ Id = 'DesktopFolder'; ParentId = 'TARGETDIR'; Name = '.' }
$key = 'SOFTWARE\OpProbe'
$p.Registry = @(
    @{ Id = 'r1'; Key = $key; Name = 'Name'; Value = 'from the msi' }
    @{ Id = 'r2'; Key = $key; Name = 'Expand'; Type = 'ExpandString'; Value = '%SystemRoot%\x' }
    @{ Id = 'r3'; Key = $key; Name = 'Multi'; Type = 'MultiString'; Value = "one`ntwo" }
    @{ Id = 'r4'; Key = $key; Name = 'Number'; Type = 'DWord'; Value = '0x1F' }
    @{ Id = 'r5'; Key = $key; Name = 'Bytes'; Type = 'Binary'; Value = '01 A0 FF' }
    @{ Id = 'r6'; Key = 'SOFTWARE\OpProbeKept'; Name = 'Kept'; Value = 'yes'; KeepOnUninstall = $true }
    @{ Id = 'r7'; Key = $key; Name = 'Found'; Value = '[FOUND]' }
    @{ Id = 'r8'; Key = $key; Name = 'Chosen'; Value = '[CHOSEN]' })
$p.Searches = @(@{ Id = 's1'; Property = 'FOUND'; Key = 'SOFTWARE\Microsoft\Windows NT\CurrentVersion'; Name = 'CurrentBuild' })
$p.Environment = @(@{ Id = 'e1'; Name = 'PATH'; Value = '[INSTALLDIR]'; Action = 'Append' }, @{ Id = 'e2'; Name = 'OPPROBE_USER'; Value = 'mine'; IsSystem = $false })
$p.Shortcuts += @{ Id = 'desk'; Name = 'Op Probe Desk'; DirectoryId = 'DesktopFolder'; TargetFileId = $exe; Arguments = 'from-desktop "a b"'; WorkingDirectoryId = 'INSTALLDIR'; Description = 'A tooltip' }
$p.Services = @(@{ Id = 'svc'; Name = 'OpProbeSvc'; DisplayName = 'Op Probe Service'; Description = 'Says hello'; FileId = $exe; Arguments = 'service'; Dependencies = 'EventLog'; RestartOnFailure = $true })
$p.ScheduledTasks = @(@{ Id = 't1'; Name = 'Op Probe Task'; FileId = $exe; Arguments = 'from-task'; Trigger = 'Weekly'; Days = 'TUE'; StartTime = '04:30' })
$p.FileAssociations = @(@{ Id = 'a1'; Extension = 'opprobe'; Description = 'Probe document'; FileId = $exe; Arguments = 'open "%1"' })
$p.Protocols = @(@{ Id = 'l1'; Scheme = 'opprobe'; Description = 'Probe link'; FileId = $exe })
$p.Properties = @(@{ Id = 'BLOCKED'; Name = 'BLOCKED'; Value = '0'; Secure = $true }, @{ Id = 'BREAK'; Name = 'BREAK'; Value = '0'; Secure = $true })
$p.LaunchConditions = @(@{ Id = 'c1'; Condition = 'Installed OR BLOCKED <> "1"'; Message = 'Blocked by the test.' })
$p.CustomActions = @(
    @{ Id = 'a1'; Name = 'ChooseValue'; Kind = 'SetProperty'; Source = 'CHOSEN'; Target = '[ProductName] chosen'; Timing = 'Immediate'; Anchor = 'CostFinalize'; Condition = '' }
    @{ Id = 'a2'; Name = 'RunInstalled'; Kind = 'RunInstalledFile'; Source = $exe; Target = 'from-action' }
    @{ Id = 'a3'; Name = 'RunCarried'; Kind = 'RunEmbeddedExe'; Source = 'app\opprobe.exe'; Target = 'from-carried' }
    @{ Id = 'a4'; Name = 'RunCommand'; Kind = 'RunCommand'; Target = '"[SystemFolder]cmd.exe" /c echo done> "[INSTALLDIR]command.txt"' }
    @{ Id = 'a5'; Name = 'RunRemoval'; Kind = 'RunInstalledFile'; Source = $exe; Target = 'from-removal'; Position = 'Before'; Anchor = 'RemoveFiles'; Condition = 'REMOVE="ALL"' }
    @{ Id = 'a6'; Name = 'BreakLate'; Kind = 'RunInstalledFile'; Source = $exe; Target = 'fail'; Position = 'Before'; Anchor = 'InstallFinalize'; Condition = 'BREAK = "1"' }
    @{ Id = 'a7'; Name = 'StopWithMessage'; Kind = 'ShowError'; Target = 'Stopped by the test.'; Timing = 'Immediate'; Anchor = 'CostFinalize'; Condition = 'BREAK = "2"' })
$p | ConvertTo-Json -Depth 20 | Set-Content probe.opkg
Opkg build probe.opkg --msi --out "$work\one"
$one = (Get-ChildItem one\*.msi).FullName
foreach ($name in 'config', 'extra') { "$name two" | Set-Content "$name.txt" }
Opkg build probe.opkg --msi --version 1.1.0 --out "$work\two"
$two = (Get-ChildItem two\*.msi).FullName
$folder = 'C:\Program Files\Op Probe'

Write-Host 'Installations that must not happen'
Forget
Msi "/i `"$one`" BLOCKED=1" 1603
Check 'the requirement says why' { Select-String -Path "$work\msi.log" -Pattern 'Blocked by the test' -Quiet }
Check 'a blocked setup installs nothing' { -not (Test-Path $folder) }
Msi "/i `"$one`" BREAK=2" 1603
Check 'an action can stop setup with a message' { Select-String -Path "$work\msi.log" -Pattern 'Stopped by the test' -Quiet }
Msi "/i `"$one`" BREAK=1" 1603
Check 'the failing action did run' { Said 'started|fail|*' 2 }
Check 'a failed setup leaves no files' { -not (Test-Path "$folder\opprobe.exe") }
Check 'a failed setup leaves no service' { -not (Get-Service OpProbeSvc -ErrorAction Ignore) }
Check 'a failed setup leaves no registry values' { -not (Test-Path "HKLM:\$key") }
Check 'a failed setup leaves PATH alone' { [Environment]::GetEnvironmentVariable('PATH', 'Machine') -notlike '*Op Probe*' }

Write-Host 'What the MSI does'
Forget
$path = [Environment]::GetEnvironmentVariable('PATH', 'Machine')
Msi "/i `"$one`""
$values = Get-Item "HKLM:\$key"
Check 'installed apps has no Uninstall, Change or Repair' { $entry = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object DisplayName -eq 'Op Probe'; $entry.NoRemove -eq 1 -and $entry.NoModify -eq 1 -and $entry.NoRepair -eq 1 }
Check 'expandable text' { $values.GetValueKind('Expand') -eq 'ExpandString' -and $values.GetValue('Expand', '', 'DoNotExpandEnvironmentNames') -eq '%SystemRoot%\x' }
Check 'several lines' { $values.GetValueKind('Multi') -eq 'MultiString' -and ($values.GetValue('Multi') -join ',') -eq 'one,two' }
Check 'number' { $values.GetValue('Number') -eq 31 -and $values.GetValueKind('Number') -eq 'DWord' }
Check 'binary' { ($values.GetValue('Bytes') -join ',') -eq '1,160,255' }
Check 'value found by a search' { $values.GetValue('Found') -eq [string](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuild }
Check 'value set by an action' { $values.GetValue('Chosen') -eq 'Op Probe chosen' }
Check 'PATH gets the folder at its end' { [Environment]::GetEnvironmentVariable('PATH', 'Machine').TrimEnd(';\') -eq "$($path.TrimEnd(';'));$folder" }
Check 'variable of the user' { [Environment]::GetEnvironmentVariable('OPPROBE_USER', 'User') -eq 'mine' }
Check 'hidden and read-only file' { "$((Get-Item "$folder\secret.txt" -Force).Attributes)" -match 'ReadOnly.*Hidden' }
Check 'empty folder' { Test-Path "$folder\Logs" }
Check 'feature that is off stays off' { -not (Test-Path "$folder\extra.txt") }
Check 'action runs an installed program' { Said 'started|from-action|*' 1 }
Check 'action runs a program that is not installed' { Said 'started|from-carried|*' 1 }
Check 'action runs a command' { Test-Path "$folder\command.txt" }
Check 'service was started' { (Get-Service OpProbeSvc).Status -eq 'Running' -and (Said 'service|*' 5) }
Check 'service settings' { $s = Get-CimInstance Win32_Service -Filter "Name='OpProbeSvc'"; "$($s.StartMode) $($s.StartName) $($s.Description)" -eq 'Auto LocalSystem Says hello' -and (Get-Service OpProbeSvc).ServicesDependedOn.Name -contains 'EventLog' }
Check 'service restarts after a failure' { "$(sc.exe qfailure OpProbeSvc)" -match 'RESTART' }
Check 'task runs' { Start-ScheduledTask 'Op Probe Task'; Said 'started|from-task|*' }
Check 'task time' { $t = (Get-ScheduledTask 'Op Probe Task').Triggers[0]; $t.DaysOfWeek -eq 4 -and $t.StartBoundary -like '*T04:30*' }
$desk = 'C:\Users\Public\Desktop\Op Probe Desk.lnk'
Check 'shortcut starts the program with its arguments in its folder' { Invoke-Item $desk; Said "started|from-desktop+a b|$folder*" }
Check 'shortcut tooltip' { (New-Object -ComObject WScript.Shell).CreateShortcut($desk).Description -eq 'A tooltip' }
'x' | Set-Content "$work\a document.opprobe"
Check 'file type opens the program' { Invoke-Item "$work\a document.opprobe"; Said 'started|open+*a document.opprobe|*' }
Check 'link opens the program' { Start-Process 'opprobe:hello'; Said 'started|opprobe:hello*' }
$entry = Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\* | Where-Object DisplayName -eq 'Op Probe'
Check 'entry in installed apps' { "$($entry.Publisher) $($entry.DisplayVersion) $($entry.HelpLink) $($entry.NoModify)" -eq 'Contoso 1.0.0 https://example.com/help 1' }

Write-Host 'Repairing, changing and upgrading'
Remove-Item "$folder\opprobe.exe" -Force -ErrorAction Ignore
if (Test-Path "$folder\opprobe.exe") { Stop-Service OpProbeSvc; Get-Process opprobe -ErrorAction Ignore | Wait-Process -Timeout 20; Remove-Item "$folder\opprobe.exe" -Force }
Remove-ItemProperty "HKLM:\$key" Number
Msi "/fomus `"$one`""
Check 'repair brings back files and values' { (Test-Path "$folder\opprobe.exe") -and (Get-ItemProperty "HKLM:\$key").Number -eq 31 }
Msi "/i `"$one`" ADDLOCAL=Extra"
Check 'a feature can be added later' { Test-Path "$folder\extra.txt" }
'changed by the user' | Set-Content "$folder\config.txt"
Msi "/i `"$two`""
Check 'upgrade replaces the version' { @(Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\* | Where-Object DisplayName -eq 'Op Probe').DisplayVersion -join ',' -eq '1.1.0' }
Check 'upgrade keeps a file that is never replaced' { (Get-Content "$folder\config.txt") -eq 'changed by the user' }
Check 'upgrade keeps the chosen features' { (Get-Content "$folder\extra.txt") -eq 'extra two' }
Check 'service runs after the upgrade' { (Get-Service OpProbeSvc).Status -eq 'Running' }
Msi "/i `"$one`"" 1603
Check 'an older version is refused with a message' { Select-String -Path "$work\msi.log" -Pattern 'A newer version of Op Probe is already installed' -Quiet }
Check 'and leaves the newer one alone' { (Get-Content "$folder\extra.txt") -eq 'extra two' }

Write-Host 'Removing'
Forget
Msi "/x `"$two`""
Check 'action runs before the removal' { Said 'started|from-removal|*' 1 }
Check 'file that is never replaced is gone' { -not (Test-Path "$folder\config.txt") }
Check 'service is gone' { -not (Get-Service OpProbeSvc -ErrorAction Ignore) }
Check 'PATH is as before' { [Environment]::GetEnvironmentVariable('PATH', 'Machine').TrimEnd(';') -eq $path.TrimEnd(';') }
Check 'variable of the user is gone' { -not [Environment]::GetEnvironmentVariable('OPPROBE_USER', 'User') }
Check 'file type and link are gone' { -not (Test-Path HKLM:\SOFTWARE\Classes\.opprobe) -and -not (Test-Path HKLM:\SOFTWARE\Classes\opprobe) }
Check 'shortcut is gone' { -not (Test-Path $desk) }
Check 'file to keep is still there' { (Test-Path "$folder\keep.txt") -and -not (Test-Path "$folder\opprobe.exe") }
Check 'value to keep is still there' { (Get-ItemProperty HKLM:\SOFTWARE\OpProbeKept).Kept -eq 'yes' }
Remove-Item $folder -Recurse -Force -ErrorAction Ignore
Remove-Item HKLM:\SOFTWARE\OpProbeKept -Recurse -ErrorAction Ignore

Write-Host 'Installing for one user'
Opkg new user.opkg --name 'Op User' --manufacturer Contoso --from app --exe opprobe.exe
$u = Get-Content user.opkg -Raw | ConvertFrom-Json -AsHashtable
$u.Msi.Scope = 'PerUser'
# What the app does when this is chosen on the General page.
$u.Directories = @(
    @{ Id = 'LocalAppDataFolder' }, @{ Id = 'programs'; ParentId = 'LocalAppDataFolder'; Name = 'Programs' }
    @{ Id = 'INSTALLDIR'; ParentId = 'programs'; Name = 'Op User' }) + @($u.Directories | Where-Object { $_.Id -notin 'INSTALLDIR', 'LocalAppDataFolder', 'ProgramFiles64Folder', 'ProgramFilesFolder' })
$u | ConvertTo-Json -Depth 20 | Set-Content user.opkg
Opkg build user.opkg --msi --out "$work\user"
$user = (Get-ChildItem user\*.msi).FullName
Msi "/i `"$user`""
# Windows lists it under the user, or for the whole computer when an administrator without account control installs it.
Check 'entry of the user' { 'HKCU:', 'HKLM:' | ForEach-Object { Get-ItemProperty "$_\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*" -ErrorAction Ignore } | Where-Object DisplayName -eq 'Op User' }
Check 'files of the user' { Get-ChildItem "$env:LOCALAPPDATA\Programs" -Recurse -Filter opprobe.exe }
Check 'shortcut of the user' { Get-ChildItem "$env:APPDATA\Microsoft\Windows\Start Menu" -Recurse -Filter 'Op User*' }
Msi "/x `"$user`""
Check 'files of the user are gone' { -not (Get-ChildItem "$env:LOCALAPPDATA\Programs" -Recurse -Filter opprobe.exe -ErrorAction Ignore) }

Write-Host 'Installing for one user without administrator rights'
$policy = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Installer'
$hadPolicy = Test-Path $policy
# Windows Server refuses this unless it is allowed. Windows 10 and 11 always allow it.
$oldValue = (Get-ItemProperty $policy -ErrorAction Ignore).DisableMSI
New-Item $policy -Force -ErrorAction Ignore | Out-Null; Set-ItemProperty $policy DisableMSI 0 -Type DWord
$secretText = ConvertTo-SecureString ('Aa1!' + [guid]::NewGuid()) -AsPlainText -Force
New-LocalUser opplain -Password $secretText | Out-Null
Add-LocalGroupMember -SID S-1-5-32-545 -Member opplain -ErrorAction Ignore
$public = 'C:\Users\Public\opplain'
try {
    New-Item -ItemType Directory $public -Force | Out-Null
    Copy-Item $user "$public\user.msi"
    icacls $public /grant 'opplain:(OI)(CI)M' | Out-Null
    # The profile is named in full, because the account starts with the variables of the one that runs this test.
    $steps = @'
@echo off
msiexec /i C:\Users\Public\opplain\user.msi /qn /l*v C:\Users\Public\opplain\install.log
echo installed %errorlevel%
if exist "C:\Users\opplain\AppData\Local\Programs\Op User\opprobe.exe" echo files there
if exist "C:\Users\opplain\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Op User*" echo shortcut there
reg query HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall /s
reg query HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall /s /f "Op User" /d
msiexec /x C:\Users\Public\opplain\user.msi /qn
echo removed %errorlevel%
if not exist "C:\Users\opplain\AppData\Local\Programs\Op User\opprobe.exe" echo files gone
'@
    $steps | Set-Content "$public\run.cmd"
    $p = Start-Process cmd.exe "/c $public\run.cmd > $public\out.txt 2>&1" -Credential ([pscredential]::new('opplain', $secretText)) -LoadUserProfile -WorkingDirectory $public -PassThru
    if (-not $p.WaitForExit(120000)) { Write-Host '  FAIL  the installation did not end'; $failures++ }
    $said = Get-Content "$public\out.txt" -Raw
    Check 'installs without administrator rights' { $said -match 'installed 0' }
    Check 'its files are in the profile' { $said -match 'files there' }
    Check 'its shortcut is in the profile' { $said -match 'shortcut there' }
    Check 'it is listed for this user' { $said -match 'DisplayName\s+REG_SZ\s+Op User' }
    Check 'removes without administrator rights' { $said -match 'removed 0' -and $said -match 'files gone' }
    Write-Host $said
    if ($said -notmatch 'installed 0') { Get-Content "$public\install.log" -ErrorAction Ignore | Select-String 'return value 3', 'error', 'polic' | Select-Object -First 12 | Out-Host }
}
finally {
    if ($null -ne $oldValue) { Set-ItemProperty $policy DisableMSI $oldValue } elseif ($hadPolicy) { Remove-ItemProperty $policy DisableMSI } else { Remove-Item $policy }
    Remove-LocalUser opplain
    Remove-Item $public -Recurse -Force -ErrorAction Ignore
}

# ---- MSIX -----------------------------------------------------------------------------------------------------------------------
Write-Host 'What the MSIX does'
Import-Module Appx -UseWindowsPowerShell -WarningAction Ignore
$env:OPENPACKAGER_PFX_PASSWORD = 'Test-' + [guid]::NewGuid()
Opkg cert 'CN=Contoso' "$work\test.pfx" --password $env:OPENPACKAGER_PFX_PASSWORD
$trusted = Import-Certificate -FilePath "$work\test.cer" -CertStoreLocation Cert:\LocalMachine\TrustedPeople
Opkg new modern.opkg --name 'Op Modern' --manufacturer Contoso --from app --exe opprobe.exe
$m = Get-Content modern.opkg -Raw | ConvertFrom-Json -AsHashtable
$exe = $m.Shortcuts[0].TargetFileId
$m.Signing = @{ Source = 'PfxFile'; PfxPath = 'test.pfx'; TimestampUrl = '' }
$m.Applications[0].ExecutionAlias = 'opmodern.exe'
$m.Applications[0].RunAtLogon = $true
$m.Applications[0].Arguments = 'from-start'
$m.Registry = @(@{ Id = 'r1'; Key = $key; Name = 'Name'; Value = 'from the msix' })
$m.FileAssociations = @(@{ Id = 'a1'; Extension = 'opmodern'; Description = 'Modern document'; FileId = $exe; Arguments = 'open "%1"' })
$m.Protocols = @(@{ Id = 'l1'; Scheme = 'opmodern'; Description = 'Modern link'; FileId = $exe })
# A copy of a font under a name that no computer has.
$latin = [System.Text.Encoding]::Latin1
$text = $latin.GetString([System.IO.File]::ReadAllBytes("$env:WINDIR\Fonts\arial.ttf"))
foreach ($encoding in $latin, [System.Text.Encoding]::BigEndianUnicode) { $text = $text.Replace($latin.GetString($encoding.GetBytes('Arial')), $latin.GetString($encoding.GetBytes('Opkgy'))) }
[System.IO.File]::WriteAllBytes("$work\opkgy.ttf", $latin.GetBytes($text))
$m.Directories += @{ Id = 'FontsFolder'; ParentId = 'TARGETDIR'; Name = '.' }
$m.Files += @{ Id = 'font'; SourcePath = 'opkgy.ttf'; DirectoryId = 'FontsFolder'; Name = 'opkgy.ttf' }
$m.Services = @(@{ Id = 'svc'; Name = 'OpModernSvc'; DisplayName = 'Op Modern Service'; FileId = $exe; Arguments = 'service' })
$m | ConvertTo-Json -Depth 20 | Set-Content modern.opkg
Opkg build modern.opkg --msix --out "$work\modern"
$msix = (Get-ChildItem modern\*.msix).FullName
Forget
Check 'installs' { Add-AppxPackage -Path $msix -ErrorAction Stop; $true }
$package = Get-AppxPackage | Where-Object Name -like '*OpModern*'
Check 'app starts with its arguments and sees its own registry' { Start-Process explorer.exe "shell:AppsFolder\$($package.PackageFamilyName)!$($m.Applications[0].Id)"; Said 'started|from-start|*|from the msix' }
Check 'the registry stays inside the package' { -not (Test-Path "HKLM:\$key") }
Check 'other programs see its font' {
    for ($i = 0; $i -lt 10; $i++) { if ((powershell -NoProfile -Command 'Add-Type -AssemblyName System.Drawing; [System.Drawing.Text.InstalledFontCollection]::new().Families.Name') -contains 'Opkgy') { return $true }; Start-Sleep 1 }
}
Check 'command name' { & "$env:LOCALAPPDATA\Microsoft\WindowsApps\opmodern.exe" by-name; Said 'started|*by-name|*|from the msix' }
'x' | Set-Content "$work\a document.opmodern"
Check 'file type opens the app' { Invoke-Item "$work\a document.opmodern"; Said 'started|open+*a document.opmodern|*' }
Check 'link opens the app' { Start-Process 'opmodern:hello'; Said 'started|*opmodern:hello*' }
Check 'service runs' { (Get-Service OpModernSvc).Status -eq 'Running' -or $(Start-Service OpModernSvc; (Get-Service OpModernSvc).Status -eq 'Running') }
Check 'service said so' { Said 'service|*' }
Check 'starts at sign-in' { (Get-AppxPackageManifest $package.PackageFullName).OuterXml -match 'windows.startupTask' }
Get-Content $log -ErrorAction Ignore | Out-Host
Check 'uninstalls' { Remove-AppxPackage $package.PackageFullName -ErrorAction Stop; -not (Get-AppxPackage | Where-Object Name -like '*OpModern*') }
Check 'service of the app is gone' { -not (Get-Service OpModernSvc -ErrorAction Ignore) }
Check 'command name is gone' { -not (Test-Path "$env:LOCALAPPDATA\Microsoft\WindowsApps\opmodern.exe") }

# ---- Fixups ---------------------------------------------------------------------------------------------------------------------
Write-Host 'What fixups do for a program that breaks the rules'
New-Item -ItemType Directory "$work\stubborn\lib" | Out-Null
@'
using System; using System.IO; using System.Runtime.InteropServices;
class Stubborn {
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string name);
    [DllImport("advapi32", CharSet = CharSet.Unicode)] static extern int RegOpenKeyExW(IntPtr root, string key, int options, int access, out IntPtr result);
    static string Try(Func<string> what) { try { return what(); } catch (Exception e) { return e.GetType().Name; } }
    static void Main(string[] args) {
        string home = AppDomain.CurrentDomain.BaseDirectory;
        IntPtr key;
        string text = "saved=" + Try(() => { File.AppendAllText(Path.Combine(home, "stubborn.log"), "line"); return File.ReadAllText(Path.Combine(home, "stubborn.log")).Length > 0 ? "yes" : "no"; })
            + "|changed=" + Try(() => { string ini = Path.Combine(home, "stubborn.ini"); File.WriteAllText(ini, "changed"); return File.ReadAllText(ini); })
            + "|folder=" + Environment.CurrentDirectory.TrimEnd('\\').Equals(home.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            + "|library=" + (LoadLibraryW("opstublib.dll") != IntPtr.Zero)
            + "|variable=" + Environment.GetEnvironmentVariable("OP_STUBBORN")
            + "|hidden=" + (RegOpenKeyExW(new IntPtr(unchecked((int)0x80000001)), "Software\\OpStubborn", 0, 0x20019, out key) != 0)
            + "|arguments=" + string.Join("+", args);
        File.AppendAllText(@"C:\Users\Public\opprobe.txt", "stubborn|" + text + "\r\n");
    }
}
'@ | Set-Content stubborn.cs
'public class Nothing { }' | Set-Content nothing.cs
'original' | Set-Content stubborn\stubborn.ini
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
New-Item HKCU:\Software\OpStubborn -Force | Out-Null
foreach ($bits in 64, 32) {
    & $csc /nologo /platform:$(if ($bits -eq 64) { 'x64' } else { 'x86' }) /out:stubborn\stubborn.exe stubborn.cs
    & $csc /nologo /platform:$(if ($bits -eq 64) { 'x64' } else { 'x86' }) /target:library /out:stubborn\lib\opstublib.dll nothing.cs
    if ($LASTEXITCODE) { throw 'The test program could not be compiled.' }
    foreach ($with in $false, $true) {
        Remove-Item stubborn.opkg -ErrorAction Ignore
        Opkg new stubborn.opkg --name "Op Stubborn" --manufacturer Contoso --from stubborn --exe stubborn.exe
        $s = Get-Content stubborn.opkg -Raw | ConvertFrom-Json -AsHashtable
        $s.Signing = @{ Source = 'PfxFile'; PfxPath = 'test.pfx'; TimestampUrl = '' }
        $s.Applications[0].ExecutionAlias = 'opstubborn.exe'
        if ($with) {
            $s.Fixups = @(
                @{ Id = 'f1'; Kind = 'SaveFiles'; Files = '*.log; *.ini' }
                @{ Id = 'f2'; Kind = 'Libraries' }
                @{ Id = 'f3'; Kind = 'Variable'; Name = 'OP_STUBBORN'; Value = 'here' }
                @{ Id = 'f4'; Kind = 'Registry'; Key = 'Software\OpStubborn'; RegistryFix = 'Hide' })
        }
        $s | ConvertTo-Json -Depth 20 | Set-Content stubborn.opkg
        $out = "$work\stubborn-$bits-$with"
        Opkg build stubborn.opkg --msix --out $out
        Forget
        Add-AppxPackage -Path (Get-ChildItem $out\*.msix).FullName -ErrorAction Stop
        $package = Get-AppxPackage | Where-Object Name -like '*OpStubborn*'
        Start-Process explorer.exe "shell:AppsFolder\$($package.PackageFamilyName)!$($s.Applications[0].Id)"
        $line = Said 'stubborn|*'
        Write-Host "    $line"
        if (-not $with) { Check "$bits-bit program cannot save and find things on its own" { $line -like '*saved=Unauth*|folder=False|library=False|variable=|hidden=False|*' } }
        else {
            Check "$bits-bit program saves files" { $line -like '*saved=yes|changed=changed|*' }
            Check "$bits-bit program starts in its folder" { $line -like '*|folder=True|*' }
            Check "$bits-bit program finds its library" { $line -like '*|library=True|*' }
            Check "$bits-bit program has its variable" { $line -like '*|variable=here|*' }
            Check "$bits-bit program does not see the hidden key" { $line -like '*|hidden=True|*' }
            Check "$bits-bit program gets its arguments from the command line" { Forget; & "$env:LOCALAPPDATA\Microsoft\WindowsApps\opstubborn.exe" one two; Said 'stubborn|*saved=yes*|arguments=one+two' }
            Check 'its files are left alone in the package' { (Get-Content (Join-Path $package.InstallLocation 'stubborn.ini')) -eq 'original' }
        }
        Remove-AppxPackage $package.PackageFullName
    }
}
Remove-Item HKCU:\Software\OpStubborn -ErrorAction Ignore
Remove-Item "Cert:\LocalMachine\TrustedPeople\$($trusted.Thumbprint)" -ErrorAction Ignore
Forget

Set-Location $PSScriptRoot
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
