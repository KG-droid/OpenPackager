<#
Takes a package with everything in it through its whole life on a real computer: installing, repairing, upgrading to a version that leaves
things out, failing halfway and removing. Before and after, it writes down what is on the computer, so nothing left behind goes unnoticed.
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
    $code = Finish msiexec "$arguments /qn /norestart /l*v `"$work\msi.log`"" "$work\msi.log"
    if ($code -eq $expected) { return }
    Write-Host "  FAIL  msiexec $arguments returned $code instead of $expected"; $script:failures++
    Get-Content "$work\msi.log" | Select-String 'return value 3', 'error', 'CAQuiet' | Select-Object -First 15 | Out-Host
}
function Task([string]$name) { Get-ScheduledTask "Op All $name" -ErrorAction Ignore }
function Rule([string]$name) { Get-NetFirewallRule -DisplayName "Op All $name" -ErrorAction Ignore }
function Service([string]$name) { Get-CimInstance Win32_Service -Filter "Name='OpAll$name'" }
function Rules([string]$path) { (Get-Acl $path).Access }
function Drivers { pnputil.exe /enum-drivers | Select-String 'opnull\.inf' }

# What programs can leave behind, one line for each thing.
$everything = [IO.EnumerationOptions]@{ RecurseSubdirectories = $true; IgnoreInaccessible = $true; AttributesToSkip = 'ReparsePoint' }
function Look {
    foreach ($at in $env:ProgramFiles, ${env:ProgramFiles(x86)}, "$env:ProgramData\Microsoft\Windows\Start Menu", "$env:PUBLIC\Desktop", "$env:APPDATA\Microsoft\Windows\Start Menu", "$env:LOCALAPPDATA\Programs") {
        if (Test-Path $at) { foreach ($path in [IO.Directory]::EnumerateFileSystemEntries($at, '*', $everything)) { "file $path" } } }
    foreach ($at in $env:ProgramData, "$env:SystemRoot\Temp", $env:SystemRoot, $env:LOCALAPPDATA) { Get-ChildItem $at -Force -ErrorAction Ignore | Where-Object Name -match 'op.?all|contoso|openpackager|opkg' | ForEach-Object { "file $($_.FullName)" } }
    # Services of a signed-in user end in a number that changes.
    Get-Service -ErrorAction Ignore | Where-Object Name -notmatch '_[0-9a-f]{4,}$' | ForEach-Object { "service $($_.Name)" }
    Get-ScheduledTask | Where-Object TaskPath -notlike '\Microsoft\*' | ForEach-Object { "task $($_.TaskPath)$($_.TaskName)" }
    Get-NetFirewallRule | Where-Object DisplayName -like '*Op All*' | ForEach-Object { "rule $($_.DisplayName)" }
    foreach ($store in 'Root', 'CA', 'TrustedPublisher', 'TrustedPeople', 'My') { Get-ChildItem "Cert:\LocalMachine\$store" | ForEach-Object { "certificate $store $($_.Thumbprint) $($_.Subject)" } }
    Get-LocalUser | ForEach-Object { "user $($_.Name)" }
    Get-LocalGroup | ForEach-Object { "group $($_.Name) $((Get-LocalGroupMember $_.Name -ErrorAction Ignore).Name -join ',')" }
    foreach ($scope in 'Machine', 'User') { $all = [Environment]::GetEnvironmentVariables($scope); foreach ($name in $all.Keys) { "variable $scope $name=$("$($all[$name])".TrimEnd(';'))" } }
    pnputil.exe /enum-drivers | Select-String ':\s+(\S+\.inf)' | ForEach-Object { "driver $($_.Matches[0].Groups[1].Value)" }
    foreach ($key in 'HKLM:\SOFTWARE', 'HKCU:\Software', 'HKLM:\SOFTWARE\Classes', 'HKCU:\Software\Classes', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\Classes\Installer\Products', 'HKLM:\SOFTWARE\Classes\Installer\UpgradeCodes', 'HKLM:\SYSTEM\CurrentControlSet\Services\EventLog\Application') {
        Get-ChildItem $key -ErrorAction Ignore | ForEach-Object { "key $($_.Name)" } }
}
# Windows sets up and updates its own apps in the background. Their files are in folders of their own, and what they
# register for the user names them somewhere, or nobody. What we register has our names or our program in it.
function IsWindows([string]$change) {
    if ($change -match '\\WindowsApps\\(Microsoft|MicrosoftWindows|Windows)\.') { return $true }
    # Firefox comes with the build server, and sets itself up there whenever it likes.
    if ($change -notmatch '^left behind: key HKEY_CURRENT_USER\\Software\\(Classes\\.+|Mozilla)$') { return $false }
    -not ("$($Matches[1]) $(reg.exe query "HKCU\Software\$($Matches[1])" /s 2>&1)" -match 'op.?all|op.?next|contoso|openpackager|opkg')
}
function Same([string]$what, $before) {
    $now = @(Look)
    $changes = @([Linq.Enumerable]::Except([string[]]$now, [string[]]$before) | ForEach-Object { "left behind: $_" } | Where-Object { -not (IsWindows $_) }) + @([Linq.Enumerable]::Except([string[]]$before, [string[]]$now) | ForEach-Object { "missing: $_" } | Where-Object { -not (IsWindows $_) })
    Check $what { $changes.Count -eq 0 }
    $changes | Select-Object -First 25 | ForEach-Object { Write-Host "          $_" }
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) 'openpackager-lifecycle-test'
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app\sub\deep", "$work\driver" | Out-Null
Set-Location $work
'class P { static int Main(string[] a) { return a.Length > 0 && a[0] == "fail" ? 5 : 0; } }' | Set-Content p.cs
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:app\opall.exe p.cs
'one' | Set-Content app\sub\deep\data.txt
'one' | Set-Content app\old.txt
'shared' | Set-Content shared.txt

# A driver without a device. Windows takes it when it trusts who signed its catalog.
$signer = New-SelfSignedCertificate -Type CodeSigningCert -Subject 'CN=Op Driver Test' -CertStoreLocation Cert:\LocalMachine\My
Export-Certificate -Cert $signer -FilePath driver.cer | Out-Null
foreach ($store in 'Root', 'TrustedPublisher') { Import-Certificate -FilePath driver.cer -CertStoreLocation "Cert:\LocalMachine\$store" | Out-Null }
@'
[Version]
Signature = "$WINDOWS NT$"
Class = System
ClassGuid = {4d36e97d-e325-11ce-bfc1-08002be10318}
Provider = %Maker%
CatalogFile = opnull.cat
DriverVer = 01/02/2026,1.0.0.0
PnpLockdown = 1
[Manufacturer]
%Maker% = Models,NTamd64
[Models.NTamd64]
%Name% = Install,ROOT\OPNULL
[Install.NT]
[Install.NT.Services]
AddService = ,2
[Strings]
Maker = "Contoso Test"
Name = "Op null device"
'@ | Set-Content driver\opnull.inf -Encoding ascii
$tools = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$inf2cat = Get-ChildItem $tools -Recurse -Filter inf2cat.exe | Select-Object -Last 1
$signtool = Get-ChildItem $tools -Recurse -Filter signtool.exe | Where-Object FullName -match '\\x64\\' | Select-Object -Last 1
$makecat = Get-ChildItem $tools -Recurse -Filter makecat.exe | Where-Object FullName -match '\\x64\\' | Select-Object -Last 1
Write-Host "inf2cat: $($inf2cat.FullName)"; Write-Host "makecat: $($makecat.FullName)"
if ($inf2cat) { & $inf2cat.FullName /driver:"$work\driver" /os:10_X64 | Out-Host }
elseif ($makecat) {
    "[CatalogHeader]`r`nName=opnull.cat`r`nPublicVersion=0x0000001`r`nEncodingType=0x00010001`r`nCATATTR1=0x10010001:OSAttr:2:10.0`r`nCATATTR2=0x10010001:HWID1:root\opnull`r`n[CatalogFiles]`r`n<hash>opnull.inf=opnull.inf`r`n<hash>opnull.infATTR1=0x10010001:File:opnull.inf`r`n<hash>opnull.infATTR2=0x10010001:OSAttr:2:10.0" | Set-Content driver\opnull.cdf -Encoding ascii
    Push-Location driver; & $makecat.FullName -v opnull.cdf | Out-Host; Remove-Item opnull.cdf; Pop-Location
}
$hasDriver = $false
if (Test-Path driver\opnull.cat) {
    & $signtool.FullName sign /fd SHA256 /sm /s My /sha1 $signer.Thumbprint driver\opnull.cat | Out-Host
    # Whether this computer takes it at all, so that a failure later is the package's.
    $said = pnputil.exe /add-driver "$work\driver\opnull.inf" | Out-String
    $hasDriver = $LASTEXITCODE -in 0, 259, 3010 -and [bool](Drivers)
    if (-not $hasDriver) { Write-Host $said }
    if ($said -match '(oem\d+\.inf)') { pnputil.exe /delete-driver $Matches[1] /uninstall | Out-Host }
}
Check 'the test driver can be used' { $hasDriver }

# ---- The package ----------------------------------------------------------------------------------------------------------------
$five = foreach ($i in 1..5) {
    $c = New-SelfSignedCertificate -Subject "CN=Op All $i" -CertStoreLocation Cert:\LocalMachine\My
    Export-Certificate -Cert $c -FilePath "$work\cert$i.cer" | Out-Null; Remove-Item "Cert:\LocalMachine\My\$($c.Thumbprint)"; $c.Thumbprint
}
# Making a certificate also leaves a copy with the intermediate ones.
Get-ChildItem Cert:\LocalMachine\CA | Where-Object Thumbprint -in $five | Remove-Item

Write-Host 'Building'
Opkg new all.opkg --name 'Op All' --manufacturer Contoso --from app --exe opall.exe
$p = Get-Content all.opkg -Raw | ConvertFrom-Json -AsHashtable
$exe = $p.Shortcuts[0].TargetFileId
$folder = 'C:\Program Files\Op All'; $data = "$env:ProgramData\Op All"
$p.Directories += @{ Id = 'CommonAppDataFolder'; ParentId = 'TARGETDIR'; Name = '.' }, @{ Id = 'DATA'; ParentId = 'CommonAppDataFolder'; Name = 'Op All' }, @{ Id = 'SPOOL'; ParentId = 'DATA'; Name = 'Spool'; CreateIfEmpty = $true },
    @{ Id = 'DesktopFolder'; ParentId = 'TARGETDIR'; Name = '.' }, @{ Id = 'GROUPDIR'; ParentId = 'ProgramMenuFolder'; Name = 'Op All Tools' }
if (-not ($p.Directories | Where-Object Id -eq 'ProgramMenuFolder')) { $p.Directories += @{ Id = 'ProgramMenuFolder'; ParentId = 'TARGETDIR'; Name = '.' } }
$p.Files = @(@{ Id = 'shared'; SourcePath = 'shared.txt'; DirectoryId = 'DATA'; Name = 'shared.txt' })
$p.Registry = @(
    @{ Id = 'r1'; Key = 'SOFTWARE\OpAll'; Name = 'Folder'; Value = '[INSTALLDIR]' }, @{ Id = 'r2'; Key = 'SOFTWARE\OpAll\Old'; Name = 'Old'; Value = 'yes' }
    @{ Id = 'r3'; Root = 'CurrentUser'; Key = 'Software\OpAll'; Name = 'Mine'; Value = 'yes' }, @{ Id = 'r4'; Root = 'ClassesRoot'; Key = 'OpAll.Thing'; Name = ''; Value = 'A thing' }
    @{ Id = 'r5'; Root = 'MachineOrUser'; Key = 'SOFTWARE\OpAllEither'; Name = 'Where'; Value = 'here' }, @{ Id = 'r6'; Key = 'SOFTWARE\OpAll\Empty'; KeyAction = '+' }
    @{ Id = 'r7'; Root = 'CurrentUser'; Key = 'Software\OpAll2\One\Two'; KeyAction = '+' }, @{ Id = 'r8'; Root = 'ClassesRoot'; Key = 'OpAll.Empty'; KeyAction = '+' })
$p.Environment = @(@{ Id = 'v1'; Name = 'OPALL_HOME'; Value = '[INSTALLDIR]' }, @{ Id = 'v2'; Name = 'PATH'; Value = '[INSTALLDIR]'; Action = 'Prepend' }, @{ Id = 'v3'; Name = 'OPALL_OLD'; Value = 'old' })
$p.Shortcuts += @{ Id = 's1'; Name = 'Op All Desk'; DirectoryId = 'DesktopFolder'; TargetFileId = $exe }, @{ Id = 's2'; Name = 'Op All Tool'; DirectoryId = 'GROUPDIR'; TargetFileId = $exe }
$p.Services = @(
    @{ Id = 'w1'; Name = 'OpAllDelayed'; DisplayName = 'Op All Delayed'; FileId = $exe; Start = 'AutomaticDelayed'; Account = 'LocalService'; StartOnInstall = $false; RestartOnFailure = $true }
    @{ Id = 'w2'; Name = 'OpAllNetwork'; DisplayName = 'Op All Network'; FileId = $exe; Start = 'Manual'; Account = 'NetworkService'; StartOnInstall = $false }
    @{ Id = 'w3'; Name = 'OpAllOff'; DisplayName = 'Op All Off'; FileId = $exe; Start = 'Disabled'; StartOnInstall = $false })
$n = 0
$p.ScheduledTasks = @(foreach ($t in @{ Name = 'Daily'; StartTime = '03:15' }, @{ Name = 'Weekly'; Days = 'MON,FRI'; Interval = 2 }, @{ Name = 'Monthly'; Days = '15' }, @{ Name = 'Hourly'; Interval = 6 }, @{ Name = 'Minutes'; Interval = 20 }, @{ Name = 'AtLogon' }, @{ Name = 'AtStartup' }, @{ Name = 'Once'; StartTime = '23:59' }) {
    $n++; $t.Id = "t$n"; $t.Trigger = $t.Name; $t.Name = "Op All $($t.Name)"; $t.FileId = $exe; $t.Arguments = 'run "a b"'; $t.Account = ('System', 'LocalService', 'NetworkService', 'InteractiveUser')[($n - 1) % 4]; $t.HighestPrivileges = $n % 2 -eq 1; $t })
$p.ScheduledTasks += @{ Id = 't9'; Name = 'Op All Command'; CustomCommand = 'C:\Windows\System32\where.exe'; Arguments = 'cmd'; Trigger = 'Daily' }
$stores = 'TrustedRoot', 'IntermediateAuthorities', 'TrustedPublishers', 'TrustedPeople', 'Personal'
$p.Certificates = @(foreach ($i in 1..5) { @{ Id = "c$i"; SourcePath = "cert$i.cer"; Store = $stores[$i - 1] } })
$p.FirewallRules = @(
    @{ Id = 'f1'; Name = 'Op All In'; FileId = $exe; Protocol = 'Tcp'; Ports = '8080,9000-9010'; OnPublic = $true }
    @{ Id = 'f2'; Name = 'Op All Block'; FileId = $exe; Protocol = 'Udp'; Direction = 'Outbound'; Action = 'Block'; Ports = '53'; RemoteAddresses = '10.0.0.0/8' }
    @{ Id = 'f3'; Name = 'Op All Port'; Protocol = 'Tcp'; Ports = '7777' })
$p.Groups = @(@{ Id = 'g1'; Name = 'Op All Team'; Description = 'For the test'; RemoveOnUninstall = $true })
$p.Users = @(@{ Id = 'u1'; Name = 'opalluser'; FullName = 'Op All'; Password = "Aa1!$([guid]::NewGuid().ToString('N').Substring(0, 12))"; Groups = 'Op All Team'; RemoveOnUninstall = $true })
$p.Permissions = @(
    @{ Id = 'p1'; Target = 'Folder'; TargetId = 'SPOOL'; KeepInherited = $true }, @{ Id = 'p2'; Target = 'File'; TargetId = 'shared'; KeepInherited = $false }
    @{ Id = 'p3'; Target = 'RegistryKey'; TargetId = 'r1'; KeepInherited = $true }, @{ Id = 'p4'; Target = 'Service'; TargetId = 'w2'; KeepInherited = $true })
$p.PermissionEntries = @(
    @{ Id = 'e1'; PermissionId = 'p1'; Account = 'BU'; Level = 'Modify' }, @{ Id = 'e2'; PermissionId = 'p1'; Account = '[ComputerName]\opalluser'; Level = 'FullControl' }
    @{ Id = 'e3'; PermissionId = 'p2'; Account = 'SY'; Level = 'FullControl' }, @{ Id = 'e4'; PermissionId = 'p2'; Account = 'BA'; Level = 'FullControl' }, @{ Id = 'e5'; PermissionId = 'p2'; Account = 'BU'; Level = 'Read' }
    @{ Id = 'e6'; PermissionId = 'p3'; Account = 'BU'; Level = 'Write' }, @{ Id = 'e7'; PermissionId = 'p4'; Account = 'IU'; Level = 'ReadAndRun' })
if ($hasDriver) { $p.Drivers = @(@{ Id = 'd1'; InfPath = 'driver\opnull.inf' }) }
$p.Properties = @(@{ Id = 'BREAK'; Name = 'BREAK'; Value = '0'; Secure = $true })
$p.CustomActions = @(
    @{ Id = 'a1'; Name = 'BreakLate'; Kind = 'RunInstalledFile'; Source = $exe; Target = 'fail'; Position = 'Before'; Anchor = 'InstallFinalize'; Condition = 'BREAK = "1" AND NOT REMOVE' }
    @{ Id = 'a2'; Name = 'BreakRemoval'; Kind = 'RunCommand'; Target = '"[SystemFolder]cmd.exe" /c exit 7'; Position = 'Before'; Anchor = 'InstallFinalize'; Condition = 'BREAK = "1" AND REMOVE = "ALL"' })
$p | ConvertTo-Json -Depth 20 | Set-Content all.opkg
Opkg build all.opkg --msi --out "$work\one"

# The next version leaves things out, changes some and brings new ones.
$p.Product.Version = '1.1.0'
Remove-Item app\old.txt; 'two' | Set-Content app\sub\deep\data.txt; 'new' | Set-Content app\new.txt
$p.Registry = @($p.Registry | Where-Object Id -ne 'r2'); $p.Environment = @($p.Environment | Where-Object Id -ne 'v3'); $p.Shortcuts = @($p.Shortcuts | Where-Object Id -ne 's1')
$p.Services = @($p.Services | Where-Object Id -ne 'w3'); $p.Services[0].Start = 'Manual'
$p.ScheduledTasks = @($p.ScheduledTasks | Where-Object Name -ne 'Op All Hourly'); $p.ScheduledTasks[0].StartTime = '05:45'
$p.ScheduledTasks += @{ Id = 't10'; Name = 'Op All New'; FileId = $exe; Trigger = 'Daily' }
$p.Certificates = @($p.Certificates | Where-Object Id -ne 'c4'); $p.FirewallRules = @($p.FirewallRules | Where-Object Id -ne 'f3'); $p.FirewallRules[0].Ports = '8181'
($p.PermissionEntries | Where-Object Id -eq 'e1').Level = 'Read'
$p | ConvertTo-Json -Depth 20 | Set-Content all.opkg
Opkg build all.opkg --msi --out "$work\two"
$one = (Get-ChildItem one\*.msi).FullName; $two = (Get-ChildItem two\*.msi).FullName

function Check-First([string]$when) {
    Check "files ($when)" { (Get-Content "$folder\sub\deep\data.txt") -eq 'one' -and (Test-Path "$folder\old.txt") -and (Test-Path "$data\shared.txt") -and (Test-Path "$data\Spool" -PathType Container) }
    Check "registry ($when)" { (Get-ItemProperty HKLM:\SOFTWARE\OpAll).Folder -eq "$folder\" -and (Get-ItemProperty HKLM:\SOFTWARE\OpAll\Old).Old -eq 'yes' -and (Get-ItemProperty HKCU:\Software\OpAll).Mine -eq 'yes' -and (Get-Item HKLM:\SOFTWARE\Classes\OpAll.Thing).GetValue('') -eq 'A thing' -and (Get-ItemProperty HKLM:\SOFTWARE\OpAllEither).Where -eq 'here' }
    Check "environment ($when)" { [Environment]::GetEnvironmentVariable('OPALL_HOME', 'Machine') -eq "$folder\" -and [Environment]::GetEnvironmentVariable('OPALL_OLD', 'Machine') -eq 'old' -and [Environment]::GetEnvironmentVariable('PATH', 'Machine').StartsWith($folder) }
    Check "shortcuts ($when)" { (Test-Path "$env:PUBLIC\Desktop\Op All Desk.lnk") -and (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Op All Tools\Op All Tool.lnk") }
    $a, $b, $c = (Service Delayed), (Service Network), (Service Off); $have = "$($a.StartMode) $($a.DelayedAutoStart) $($a.StartName) $($b.StartMode) $($b.StartName) $($c.StartMode) $($c.StartName)"
    Check "services ($when): $have" { $have -eq 'Auto True NT AUTHORITY\LocalService Manual NT AUTHORITY\NetworkService Disabled LocalSystem' }
    Check "service restarts after a failure ($when)" { "$(sc.exe qfailure OpAllDelayed)" -match 'RESTART' }
    Check "service permission ($when)" { "$(sc.exe sdshow OpAllNetwork)" -match '\(A;;[A-Z]*RP[A-Z]*;;;IU\)' }
    Check "empty registry keys ($when)" { (Test-Path HKLM:\SOFTWARE\OpAll\Empty) -and (Test-Path HKCU:\Software\OpAll2\One\Two) -and (Test-Path HKLM:\SOFTWARE\Classes\OpAll.Empty) }
    Check "all nine tasks ($when)" { @(Get-ScheduledTask 'Op All *').Count -eq 9 }
    Check "certificates in all stores ($when)" { $i = 0; -not ('Root', 'CA', 'TrustedPublisher', 'TrustedPeople', 'My' | Where-Object { -not (Test-Path "Cert:\LocalMachine\$_\$($five[$i++])") }) }
    Check "firewall rules ($when)" { @(Get-NetFirewallRule -DisplayName 'Op All *').Count -eq 3 }
    Check "user in its group ($when)" { (Get-LocalGroupMember 'Op All Team').Name -like '*\opalluser' }
    Check "permissions ($when)" { (Rules "$data\Spool" | Where-Object { $_.IdentityReference -like '*\opalluser' -and "$($_.FileSystemRights)" -eq 'FullControl' }) -and (Rules "$data\Spool" | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' -and -not $_.IsInherited -and "$($_.FileSystemRights)" -match 'Modify' }) }
    if ($hasDriver) { Check "driver ($when)" { Drivers } }
}
$before = @(Look)
Write-Host "$($before.Count) things on this computer before"

Write-Host 'An installation that fails halfway'
Msi "/i `"$one`" BREAK=1" 1603
Same 'a failed installation leaves nothing' $before

Write-Host 'Installing'
Msi "/i `"$one`""
Check-First 'installed'
Check 'times and days of the tasks' {
    $trigger = { param($name) (Task $name).Triggers[0] }
    ((& $trigger Daily).StartBoundary -like '*T03:15*') -and (& $trigger Weekly).DaysOfWeek -eq 34 -and (& $trigger Weekly).WeeksInterval -eq 2 -and ([xml](Export-ScheduledTask 'Op All Monthly')).Task.Triggers.CalendarTrigger.ScheduleByMonth.DaysOfMonth.Day -eq '15' -and
    (& $trigger Hourly).Repetition.Interval -eq 'PT6H' -and (& $trigger Minutes).Repetition.Interval -eq 'PT20M' -and (& $trigger AtLogon).CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' -and (& $trigger AtStartup).CimClass.CimClassName -eq 'MSFT_TaskBootTrigger' -and (& $trigger Once).StartBoundary -like '*T23:59*' }
Check 'accounts of the tasks' { "$((Task Daily).Principal.UserId) $((Task Weekly).Principal.UserId) $((Task Monthly).Principal.UserId) $((Task Hourly).Principal.UserId)" -eq "SYSTEM LOCAL SERVICE NETWORK SERVICE $env:USERNAME" }
Check 'rights of the tasks' { "$((Task Daily).Principal.RunLevel) $((Task Weekly).Principal.RunLevel)" -eq 'Highest Limited' }
Check 'a task starts its program with its arguments' { $a = (Task Daily).Actions[0]; $a.Execute.Trim('"') -eq "$folder\opall.exe" -and $a.Arguments -eq 'run "a b"' }
Check 'ports, addresses and networks of the rules' { $a, $b = (Rule In), (Rule Block)
    (($a | Get-NetFirewallPortFilter).LocalPort -join ',') -eq '8080,9000-9010' -and "$($a.Profile)" -match 'Public|Any' -and "$($b.Action) $($b.Direction)" -eq 'Block Outbound' -and ($b | Get-NetFirewallAddressFilter).RemoteAddress -match '^10\.0\.0\.0' -and ($b | Get-NetFirewallPortFilter).RemotePort -eq '53' -and ($a | Get-NetFirewallApplicationFilter).Program -eq "$folder\opall.exe" }
Check 'file only for the chosen accounts' { $r = @(Rules "$data\shared.txt"); $r.Count -eq 3 -and -not ($r | Where-Object IsInherited) -and "$(($r | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' }).FileSystemRights)" -notmatch 'Write|Modify' }
Check 'registry permission' { Rules HKLM:\SOFTWARE\OpAll | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' -and "$($_.RegistryRights)" -match 'SetValue|WriteKey' } }

Write-Host 'Repairing what somebody broke'
Unregister-ScheduledTask 'Op All Daily' -Confirm:$false; Rule In | Remove-NetFirewallRule; Remove-Item "$env:PUBLIC\Desktop\Op All Desk.lnk", "$folder\old.txt"; Remove-Item HKLM:\SOFTWARE\OpAll\Old -Recurse
sc.exe delete OpAllNetwork | Out-Null; Remove-Item "Cert:\LocalMachine\TrustedPeople\$($five[3])"; icacls "$data\Spool" /reset | Out-Null
Msi "/famus `"$one`""
Check-First 'repaired'

Write-Host 'An upgrade that fails halfway'
$first = @(Look)
Msi "/i `"$two`" BREAK=1" 1603
Same 'the first version is back completely' $first
Check-First 'after the failed upgrade'

Write-Host 'Upgrading'
Msi "/i `"$two`""
Check 'one version is left' { @(Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\* | Where-Object DisplayName -eq 'Op All').DisplayVersion -eq '1.1.0' }
Check 'files: changed, new and dropped' { (Get-Content "$folder\sub\deep\data.txt") -eq 'two' -and (Test-Path "$folder\new.txt") -and -not (Test-Path "$folder\old.txt") }
Check 'dropped value, variable and shortcut' { -not (Test-Path HKLM:\SOFTWARE\OpAll\Old) -and -not [Environment]::GetEnvironmentVariable('OPALL_OLD', 'Machine') -and -not (Test-Path "$env:PUBLIC\Desktop\Op All Desk.lnk") }
Check 'services: changed and dropped' { (Service Delayed).StartMode -eq 'Manual' -and (Service Network) -and -not (Service Off) }
Check 'tasks: changed, new and dropped' { (Task Daily).Triggers[0].StartBoundary -like '*T05:45*' -and (Task New) -and -not (Task Hourly) -and @(Get-ScheduledTask 'Op All *').Count -eq 9 }
Check 'certificates: kept and dropped' { (Test-Path "Cert:\LocalMachine\Root\$($five[0])") -and -not (Test-Path "Cert:\LocalMachine\TrustedPeople\$($five[3])") }
Check 'firewall: changed and dropped' { @(Rule In).Count -eq 1 -and (Rule In | Get-NetFirewallPortFilter).LocalPort -eq '8181' -and -not (Rule Port) }
Check 'permissions: changed' { -not (Rules "$data\Spool" | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' -and -not $_.IsInherited -and "$($_.FileSystemRights)" -match 'Modify' }) }
Check 'user is still there' { (Get-LocalGroupMember 'Op All Team').Name -like '*\opalluser' }
Check 'folder is on PATH once' { @([Environment]::GetEnvironmentVariable('PATH', 'Machine') -split ';' | Where-Object { $_ -like "$folder*" }).Count -eq 1 }
if ($hasDriver) { Check 'driver is still there' { Drivers } }

Write-Host 'A removal that fails halfway'
$second = @(Look)
Msi "/x `"$two`" BREAK=1" 1603
Same 'everything is back' $second

Write-Host 'Removing'
# Somebody has cleaned up a little by hand, and people have used the program.
Unregister-ScheduledTask 'Op All New' -Confirm:$false; Rule Block | Remove-NetFirewallRule
Msi "/x `"$two`""
Same 'nothing is left behind' $before

# ---- MSIX -----------------------------------------------------------------------------------------------------------------------
Write-Host 'Updating an MSIX'
Opkg new modern.opkg --name 'Op Next' --manufacturer Contoso --from app --exe opall.exe
$env:OPENPACKAGER_PFX_PASSWORD = 'Test-' + [guid]::NewGuid()
Opkg cert 'CN=Contoso' "$work\modern.pfx" --password $env:OPENPACKAGER_PFX_PASSWORD
Import-Certificate -FilePath modern.cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
$m = Get-Content modern.opkg -Raw | ConvertFrom-Json -AsHashtable
$m.Msix.Publisher = 'CN=Contoso'; $m.Signing = @{ Source = 'PfxFile'; PfxPath = 'modern.pfx'; TimestampUrl = '' }
$m | ConvertTo-Json -Depth 20 | Set-Content modern.opkg
$before = @(Look)
function Next { Get-AppxPackage | Where-Object { $_.Publisher -eq 'CN=Contoso' -and $_.Name -like '*OpNext*' } }
Opkg build modern.opkg --msix --version 1.0.0 --out "$work\m1"
Remove-Item app\new.txt; 'three' | Set-Content app\sub\deep\data.txt; 'later' | Set-Content app\later.txt
Opkg build modern.opkg --msix --version 1.1.0 --out "$work\m2"
$m1 = (Get-ChildItem m1\*.msix).FullName; $m2 = (Get-ChildItem m2\*.msix).FullName
Add-AppxPackage $m1
$state = "$env:LOCALAPPDATA\Packages\$((Next).PackageFamilyName)\LocalState"
Check 'the first version' { (Next).Version -eq '1.0.0.0' -and (Test-Path "$((Next).InstallLocation)\new.txt") -or (Get-ChildItem (Next).InstallLocation -Recurse -Filter new.txt) }
New-Item -ItemType Directory $state -Force | Out-Null; 'mine' | Set-Content "$state\settings.txt"
Add-AppxPackage $m2
Check 'the update replaces it' { @(Next).Count -eq 1 -and (Next).Version -eq '1.1.0.0' }
Check 'files: changed, new and dropped' { $at = (Next).InstallLocation; (Get-ChildItem $at -Recurse -Filter later.txt) -and -not (Get-ChildItem $at -Recurse -Filter new.txt) -and (Get-Content (Get-ChildItem $at -Recurse -Filter data.txt).FullName) -eq 'three' }
Check 'what the user made is kept' { (Get-Content "$state\settings.txt") -eq 'mine' }
Check 'an older version is refused' { try { Add-AppxPackage $m1 -ErrorAction Stop; $false } catch { (Next).Version -eq '1.1.0.0' } }
Next | Remove-AppxPackage
Check 'its data is gone' { for ($i = 0; $i -lt 20 -and (Test-Path $state); $i++) { Start-Sleep 1 }; -not (Next) -and -not (Test-Path $state) }
Same 'the MSIX leaves nothing behind' $before

if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
