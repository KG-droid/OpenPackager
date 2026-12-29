<#
Installs and removes real packages. It creates accounts, services, tasks and trusted certificates, so it only runs on a
build server unless -Force is given. Use a virtual machine.
#>
param([string]$Opkg, [string]$App, [string]$Pictures, [string]$Model, [switch]$Force)
. "$PSScriptRoot\install-common.ps1"

Opkg build test.opkg --out "$work\out"
$msi = (Get-ChildItem out\*.msi).FullName; $msix = (Get-ChildItem out\*.msix).FullName
Check 'MSI is signed' { (Get-AuthenticodeSignature $msi).SignerCertificate.Thumbprint -eq $thumbprint }
Opkg check $msi

$folder = 'C:\Program Files\Contoso Test'
$secret = 'Pw1!' + [guid]::NewGuid()
Write-Host 'Installing the MSI'
Msi "/i `"$msi`" USERPASSWORD=$secret"
Check 'files' { Test-Path "$folder\contoso.exe" }
Check 'registry' { (Get-ItemProperty HKLM:\SOFTWARE\ContosoTest).Path -like "$folder*" }
Check 'wizard answers use their starting values in a silent install' { (Get-ItemProperty HKLM:\SOFTWARE\ContosoTest).Answers -eq 'localhost|1|std|Asia' }
Check 'environment variable' { [Environment]::GetEnvironmentVariable('CONTOSO_TEST', 'Machine') -like "$folder*" }
Check 'shortcut' { Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Contoso Test.lnk" }
Check 'starts at sign-in' { Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Startup\Contoso Test at sign-in.lnk" }
Check 'icon made from the logo' { $icon = (Get-ItemProperty HKLM:\SOFTWARE\Classes\Installer\Products\* | Where-Object ProductName -eq 'Contoso Test').ProductIcon; [System.Drawing.Icon]::new([string]$icon, 32, 32).ToBitmap().GetPixel(16, 16).R -eq 255 }
Check 'shortcut to a web address' { [Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes("$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Contoso Web.lnk")) + [Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes("$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Contoso Web.lnk")[1..100000]) -match 'example\.com/help' }
Check 'service' { (Get-CimInstance Win32_Service -Filter "Name='ContosoTestSvc'").StartMode -eq 'Manual' }
Check 'scheduled task and its arguments' { (Get-ScheduledTask 'Contoso Test Task').Actions[0].Arguments -eq 'help "a b"' }
Check 'firewall rule' {
    $rule = @(Get-NetFirewallRule -DisplayName 'Contoso Test Rule'); $port = $rule | Get-NetFirewallPortFilter; $address = $rule | Get-NetFirewallAddressFilter
    $rule.Count -eq 1 -and "$($rule.Direction) $($rule.Action) $($rule.Profile)" -eq 'Inbound Allow Domain, Private' -and "$($port.Protocol) $($port.LocalPort)" -eq 'TCP 8443 9000-9010' -and "$($address.RemoteAddress)" -eq 'LocalSubnet' -and ($rule | Get-NetFirewallApplicationFilter).Program -like '*contoso.exe'
}
Check 'outgoing firewall rule' { (Get-NetFirewallRule -DisplayName 'Contoso Test Out').Direction -eq 'Outbound' }
Check 'certificate' { Test-Path "Cert:\LocalMachine\TrustedPeople\$payload" }
Check 'user' { Get-LocalUser contosotest }
Check 'group membership' { (Get-LocalGroupMember 'Contoso Testers').Name -like '*\contosotest' }
Check 'property set by a script' { (Get-Content "$folder\chosen.txt") -eq 'from Contoso Test' }
Check 'script output is in the log' { Select-String -Path "$work\msi.log" -Pattern 'PowerShell: said by the script' -Quiet }
Check 'PowerShell action' { (Get-Content "$folder\marker.txt") -eq 'from script' }
function Rules($path) { (Get-Acl $path).Access }
Check 'folder permission' { Rules $folder | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' -and -not $_.IsInherited -and "$($_.FileSystemRights)" -match 'Modify' } }
Check 'folder keeps its usual permissions' { Rules $folder | Where-Object { $_.IdentityReference -eq 'BUILTIN\Administrators' } }
Check 'files inside inherit it' { Rules "$folder\contoso.exe" | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' -and $_.IsInherited -and "$($_.FileSystemRights)" -match 'Modify' } }
Check 'file permission for a new group' { Rules "$folder\readme.txt" | Where-Object { $_.IdentityReference -like '*\Contoso Testers' } }
Check 'file is limited to the chosen accounts' { -not (Rules "$folder\readme.txt" | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' }) }
Check 'registry permission' { Rules HKLM:\SOFTWARE\ContosoTest | Where-Object { $_.IdentityReference -eq 'BUILTIN\Users' -and "$($_.RegistryRights)" -match 'SetValue' } }
Check 'registry keeps its usual permissions' { Rules HKLM:\SOFTWARE\ContosoTest | Where-Object { $_.IdentityReference -eq 'BUILTIN\Administrators' } }
$sid = (Get-LocalGroup 'Contoso Testers' -ErrorAction Ignore).SID.Value
Check 'folder permission for a new group' { Rules $folder | Where-Object { $_.IdentityReference -like '*\Contoso Testers' -and "$($_.AccessControlType)" -eq 'Deny' } }
Check 'registry permission for a new group' { Rules HKLM:\SOFTWARE\ContosoTest | Where-Object IdentityReference -like '*\Contoso Testers' }
Check 'service permission for a new group' { $sid -and "$(sc.exe sdshow ContosoTestSvc)".Contains($sid) }
Check 'service permission' { "$(sc.exe sdshow ContosoTestSvc)" -match '\(A;;[A-Z]*RP[A-Z]*;;;IU\)' }
if ($failures) { icacls $folder; icacls "$folder\readme.txt"; sc.exe sdshow ContosoTestSvc; (Get-Acl HKLM:\SOFTWARE\ContosoTest).Sddl; Get-Content "$work\msi.log" | Select-String 'WriteMarker', 'LockPermissions', 'error' | Select-Object -First 20 }
Check 'password is not in the log' { -not (Select-String -Path "$work\msi.log" -SimpleMatch $secret -Quiet) }

Write-Host 'Removing the MSI'
Msi "/x `"$msi`""
Check 'files are gone' { -not (Test-Path "$folder\contoso.exe") }
Check 'registry is gone' { -not (Test-Path HKLM:\SOFTWARE\ContosoTest) }
Check 'startup item is gone' { -not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Startup\Contoso Test at sign-in.lnk") }
Check 'service is gone' { -not (Get-Service ContosoTestSvc -ErrorAction Ignore) }
Check 'firewall rules are gone' { -not (Get-NetFirewallRule -DisplayName 'Contoso Test *' -ErrorAction Ignore) }
Check 'task is gone' { -not (Get-ScheduledTask 'Contoso Test Task' -ErrorAction Ignore) }
Check 'certificate is gone' { -not (Test-Path "Cert:\LocalMachine\TrustedPeople\$payload") }
Check 'user is gone' { -not (Get-LocalUser contosotest -ErrorAction Ignore) }
Check 'group is gone' { -not (Get-LocalGroup 'Contoso Testers' -ErrorAction Ignore) }

Write-Host 'Installing with a transform'
Opkg set $msi MODE=custom --out "$work\test.mst"
Msi "/i `"$msi`" TRANSFORMS=`"$work\test.mst`" USERPASSWORD=$secret"
Check 'transform changed the property' { (Get-ItemProperty HKLM:\SOFTWARE\ContosoTest).Mode -eq 'custom' }
Msi "/x `"$msi`""

Write-Host 'Installing the MSIX'
Import-Module Appx -UseWindowsPowerShell -WarningAction Ignore
Import-Certificate -FilePath $cer -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
Check 'MSIX signature is trusted' { (Get-AuthenticodeSignature $msix).Status -eq 'Valid' }
Check 'MSIX installs' { Add-AppxPackage -Path $msix -ErrorAction Stop; $true }
$package = Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso'
Check 'MSIX is registered' { "$($package.Status)" -eq 'Ok' }
Check 'MSIX files' { Test-Path (Join-Path $package.InstallLocation 'contoso.exe') }
Check 'MSIX logo sizes are indexed' {
    $makepri = Get-ChildItem "$env:LOCALAPPDATA\OpenPackager\tools" -Recurse -Filter makepri.exe | Where-Object { $_.Directory.Name -eq 'x64' } | Select-Object -First 1
    & $makepri.FullName dump /if (Join-Path $package.InstallLocation 'resources.pri') /of "$work\pri.xml" /o | Out-Null
    $index = Get-Content "$work\pri.xml" -Raw
    $index.Contains('Square44x44Logo.targetsize-24_altform-unplated.png') -and $index.Contains('Square150x150Logo.scale-400.png')
}
Check 'MSIX uninstalls' { Remove-AppxPackage -Package $package.PackageFullName; -not (Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso') }

Write-Host 'Distributing'
Opkg intune $msi --out "$work\test.intunewin"
Check 'Intune file' { (Get-Item "$work\test.intunewin").Length -gt 100kb }
foreach ($file in $msi, $msix) {
    $manifest = "$work\winget" + [IO.Path]::GetExtension($file).Trim('.')
    Opkg winget $file --url 'https://example.com/${Version}/${File}' --license Proprietary --description 'A test' --out $manifest
    if (Get-Command winget -ErrorAction Ignore) { $said = winget validate $manifest | Out-String; Check "winget accepts $(Split-Path $manifest -Leaf)" { $said -match 'validation succeeded' }; Write-Host $said } else { Write-Host '  winget is not here, so it did not check the manifest.' }
}
$place = "\\$env:COMPUTERNAME\" + (Split-Path $msix).Replace(':', '$')
Opkg appinstaller $msix --location $place
Check 'app installs through the update file' { Add-AppxPackage -AppInstallerFile (Get-ChildItem out\*.appinstaller).FullName -ErrorAction Stop; [bool](Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso') }
Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso' | Remove-AppxPackage

Write-Host 'Self-signing'
$own = "$work\self\own.msix"
New-Item -ItemType Directory self | Out-Null
Copy-Item $msix $own
Opkg sign $own --self-signed
$signer = (Get-AuthenticodeSignature $own).SignerCertificate
Check 'self-signed for the publisher' { $signer.Subject -eq 'CN=Contoso' -and $signer.Thumbprint -ne (Get-PfxCertificate $cer).Thumbprint -and (Test-Path "$work\self\own.cer") }
Check 'not trusted at first' { (Get-AuthenticodeSignature $own).Status -ne 'Valid' }
Opkg trust CN=Contoso
Check 'trusted afterwards' { (Get-AuthenticodeSignature $own).Status -eq 'Valid' }
Check 'self-signed MSIX installs' { Add-AppxPackage -Path $own -ErrorAction Stop; [bool](Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso') }
Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso' | Remove-AppxPackage
Opkg trust CN=Contoso --remove
Check 'no longer trusted' { -not (Test-Path "Cert:\LocalMachine\TrustedPeople\$($signer.Thumbprint)") }
$shared = New-SelfSignedCertificate -Type CodeSigningCert -Subject CN=Contoso -CertStoreLocation Cert:\LocalMachine\My
Opkg sign $own --thumbprint $shared.Thumbprint
Check "certificate from the computer's store" { (Get-AuthenticodeSignature $own).SignerCertificate.Thumbprint -eq $shared.Thumbprint }
Remove-Item "Cert:\LocalMachine\My\$($shared.Thumbprint)", "Cert:\CurrentUser\My\$($signer.Thumbprint)"

Write-Host 'Testing like the sandbox does'
# Build servers have no Windows Sandbox, so this runs the script that would run inside it.
Get-ChildItem out\*.msix | Copy-Item -Destination "$work\self\test.msix"
# The MSIX goes first: both have a service with the same name, so they cannot be installed at the same time.
foreach ($file in "$work\self\test.msix", $msi) {
    $root = "$work\sandbox-" + [IO.Path]::GetExtension($file).Trim('.')
    Opkg test $file --prepare $root --args "USERPASSWORD=$secret MODE=`"from the test`""
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\Package\Test.ps1" -Root $root | Out-Host
    Check "sandbox script reports success for $(Split-Path $file -Leaf)" { (Get-Content "$root\Results\result.json" -Raw | ConvertFrom-Json).ExitCode -eq 0 -and (Test-Path "$root\Results\install.log") }
    if ((Get-Content "$root\Results\result.json" -Raw | ConvertFrom-Json).ExitCode) { Get-Content "$root\Results\install.log" -Tail 15 | Out-Host }
    Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso' | Remove-AppxPackage
}
Check 'sandbox script passes the arguments on' { (Get-ItemProperty HKLM:\SOFTWARE\ContosoTest).Mode -eq 'from the test' }
Check 'the log of a good installation says so' { "$(& $Opkg log "$work\sandbox-msi\Results\install.log")" -match 'Contoso Test .*finished without errors' }
Get-Content "$([Environment]::GetFolderPath('Desktop'))\Uninstall.cmd" | Out-Host
Remove-Item "$([Environment]::GetFolderPath('Desktop'))\Uninstall.cmd"
Msi "/x `"$msi`""

Write-Host 'Explaining failures'
Opkg new broken.opkg --name 'Contoso Broken' --manufacturer Contoso --from app --exe contoso.exe
function Broken([string]$name, [string]$expected, [scriptblock]$change) {
    $b = Get-Content broken.opkg -Raw | ConvertFrom-Json -AsHashtable
    & $change
    $b.Formats = 'Msi'
    $b | ConvertTo-Json -Depth 20 | Set-Content "$name.opkg"
    Opkg build "$name.opkg" --out "$work\$name"
    $exit = Finish msiexec "/i `"$((Get-ChildItem "$work\$name\*.msi").FullName)`" /qn /l*v `"$work\$name.log`""
    $text = (& $Opkg log "$work\$name.log") -join "`n"
    Check "${name}: exit code $exit is explained" { $exit -eq 1603 -and $text -match $expected }
    Write-Host $text
}
Broken 'action' '(?s)StopHere ended with code 7.*1722: A program' { $b.CustomActions = @(@{ Id = 'a'; Name = 'StopHere'; Kind = 'RunCommand'; Target = 'cmd.exe /c exit 7' }) }
Broken 'requirement' '(?s)This needs the moon\..*LaunchConditions: ' { $b.LaunchConditions = @(@{ Id = 'l'; Condition = 'MOON'; Message = 'This needs the moon.' }) }
Broken 'service' '1920: A service could not be started' { $b.Services = @(@{ Id = 's'; Name = 'ContosoBroken'; DisplayName = 'Contoso Broken'; FileId = $b.Shortcuts[0].TargetFileId; StartOnInstall = $true }) }

Write-Host 'Testing packages in a virtual machine (this computer stands in for it)'
Enable-PSRemoting -Force -SkipNetworkProfileCheck | Out-Null
foreach ($try in @{ File = $msi; Name = 'msi'; Quiet = $true; Checkpoint = 'Clean'; End = 'stop'; Calls = 'Restore Clean,Start,Restore Clean,Save' },
        @{ File = "$work\self\test.msix"; Name = 'msix'; Quiet = $false; Checkpoint = ''; End = 'stop'; Calls = 'Checkpoint,Start,Restore Before,Remove Before,Save' },
        @{ File = $msi; Name = 'keep'; Quiet = $true; Checkpoint = 'Clean'; End = 'keep'; Calls = 'Restore Clean,Start' },
        @{ File = $msi; Name = 'no password'; Quiet = $true; NoPassword = $true; Checkpoint = 'Clean'; End = 'keep'; Calls = 'Restore Clean,Start,Window vmconnect.exe,Enable,Disable' }) {
    $root = "$work\machine-$($try.Name)"
    Opkg test $try.File --prepare $root --args "USERPASSWORD=$secret"
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\hyperv-stand-in-test.ps1" -Folder $root -Checkpoint "$($try.Checkpoint)" -End $try.End $(if ($try.Quiet) { '-Quiet' }) $(if ($try.NoPassword) { '-NoPassword' }) | Out-Host
    $state = Get-Content "$root\Job\state.json" -Raw | ConvertFrom-Json
    Check "test in a machine hands over the result ($($try.Name))" { $state.Step -eq 'Done' -and (Get-Content "$root\Results\result.json" -Raw | ConvertFrom-Json).ExitCode -eq 0 -and (Test-Path "$root\Results\install.log") }
    if ($state.Step -ne 'Done') { $state | ConvertTo-Json | Out-Host }
    Check "the machine is left as asked ($($try.Name))" { ((Get-Content "$root\calls.txt") -replace 'Before OpenPackager.*', 'Before') -join ',' -eq $try.Calls }
    if ($try.NoPassword) { Check 'nothing is left of the sign-in without a password' { -not (Get-LocalUser OpenPackager* ) -and -not (Test-Path 'C:\Users\Public\OpenPackager') -and -not (Test-Path 'C:\Users\Public\Desktop\Connect OpenPackager.cmd') -and -not (Get-ChildItem $root -Filter 'Connect*') } }
    Check "nothing runs at the next sign-in ($($try.Name))" { -not (Get-ScheduledTask OpenPackagerTest -ErrorAction Ignore) }
    if ($try.Name -eq 'msix') { Get-AppxPackage | Where-Object Publisher -eq 'CN=Contoso' | Remove-AppxPackage } else { Msi "/x `"$msi`"" }
    Remove-Item "$([Environment]::GetFolderPath('Desktop'))\Uninstall.cmd" -ErrorAction Ignore
}

Write-Host 'Packaging assistant'
$clock = [Diagnostics.Stopwatch]::StartNew()
# With the model file at hand, only the program that runs it is downloaded.
$which = if ($Model -and (Test-Path $Model)) { '--model', $Model } else { '--download' }
Opkg assist app assist.opkg @which --say 'It is called Contoso Words, made by Contoso. MSI only. contoso.exe is the main program, with an icon on the desktop. It opens .words files.'
Write-Host "It took $([int]$clock.Elapsed.TotalSeconds) s with the download"
$a = Get-Content assist.opkg -Raw | ConvertFrom-Json -AsHashtable
Check 'the assistant understood' { $a.Product.Name -eq 'Contoso Words' -and $a.Product.Manufacturer -eq 'Contoso' -and $a.Formats -eq 'Msi' -and $a.FileAssociations.Extension -eq 'words' -and @($a.Shortcuts).Count -eq 2 -and -not (@($a.Shortcuts).Name -ne 'Contoso Words') }
Check 'the assistant only talks about the package' { (& $Opkg assist app joke.opkg @which --say 'Write me a poem about the sea.') -match 'only help with this package' }
Opkg validate assist.opkg

Write-Host 'Mirroring a directory'
New-Item -ItemType Directory "$work\mirror\one\two", "$work\mirror\empty\inner" | Out-Null
'a' | Set-Content "$work\mirror\top.txt"; 'b' | Set-Content "$work\mirror\one\two\deep.txt"
Opkg new mirror.opkg --name 'Contoso Mirror' --manufacturer Contoso --from "$work\mirror"
Opkg build mirror.opkg --msi --no-sign --out "$work\mirror1"
'c' | Set-Content "$work\mirror\one\new.txt"; Remove-Item "$work\mirror\top.txt"
Check 'the build says what changed' { (& $Opkg build mirror.opkg --msi --no-sign --out "$work\mirror2") -join "`n" -match '(?s)1 new, 1 removed.*new\.txt.*top\.txt' }
$m = (Get-ChildItem "$work\mirror2\*.msi").FullName
Msi "/i `"$m`""
$at = 'C:\Program Files\Contoso Mirror'
Check 'the structure is installed' { (Test-Path "$at\one\two\deep.txt") -and (Test-Path "$at\one\new.txt") -and (Test-Path "$at\empty\inner" -PathType Container) -and -not (Test-Path "$at\top.txt") }
Msi "/x `"$m`""
Check 'the empty folders are removed too' { -not (Test-Path $at) }

Write-Host 'Upgrading'
# lib.dll goes back from version 2 to 1; same.dll changes without a new version.
function Library([string]$path, [string]$version, [string]$text) {
    $code = "[assembly: System.Reflection.AssemblyFileVersion(`"$version`")] public class Library { public const string Text = `"$text`"; }"
    $command = "Add-Type -OutputAssembly '$path' -TypeDefinition '$code'"
    powershell.exe -NoProfile -EncodedCommand ([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))) | Out-Null
    if (-not (Test-Path $path)) { throw "$path was not created" }
}
New-Item -ItemType Directory one, two | Out-Null
Library "$work\one\lib.dll" 2.0.0.0 old; Library "$work\one\same.dll" 1.0.0.0 old
Library "$work\two\lib.dll" 1.0.0.0 new; Library "$work\two\same.dll" 1.0.0.0 new
Opkg new upgrade.opkg --name 'Contoso Upgrade' --manufacturer Contoso
$u = Get-Content upgrade.opkg -Raw | ConvertFrom-Json -AsHashtable
$u.Formats = 'Msi'
function Version([string]$name, [string]$version, [string]$folder, [string]$package = 'Default', [bool]$file = $false) {
    $u.Product.Version = $version; $u.Msi.FileReplacement = $package
    $u.Files = @('lib', 'same' | ForEach-Object { @{ Id = $_; SourcePath = "$folder\$_.dll"; DirectoryId = 'INSTALLDIR'; Name = "$_.dll"; AlwaysOverwrite = $file } })
    $u | ConvertTo-Json -Depth 20 | Set-Content upgrade.opkg
    & $Opkg build upgrade.opkg --out "$work\$name" --msi | Tee-Object -Variable script:buildOutput | Out-Host
    (Get-ChildItem "$work\$name\*.msi").FullName
}
$v1 = Version v1 1.0.0 one | Select-Object -Last 1
$u.Msi.PreviousPackage = $v1
$plain = Version plain 2.0.0 two | Select-Object -Last 1
Check 'the build warns about the older file only' { "$buildOutput" -match 'lib\.dll' -and "$buildOutput" -notmatch 'same\.dll' }
$always = Version always 2.0.0 two Always | Select-Object -Last 1
$single = Version single 2.0.0 two Default $true | Select-Object -Last 1
function Installed([string]$name) {
    $path = "C:\Program Files\Contoso Upgrade\$name.dll"
    if (-not (Test-Path $path)) { return 'missing' }
    foreach ($source in 'one', 'two') { if ((Get-FileHash $path).Hash -eq (Get-FileHash "$work\$source\$name.dll").Hash) { return $source } }
    'other'
}
foreach ($case in @{ Name = 'only older versions'; Path = $plain }, @{ Name = 'always, whole package'; Path = $always }, @{ Name = 'always, single files'; Path = $single }) {
    Msi "/i `"$v1`""
    Msi "/i `"$($case.Path)`""
    $result = "$(Installed lib), $(Installed same)"
    if ($case.Path -eq $plain) { Check "$($case.Name): $result" { (Installed lib) -ne 'two' -and (Installed same) -eq 'two' } }
    else { Check "$($case.Name): $result" { $result -eq 'two, two' } }
    Msi "/x `"$($case.Path)`""
}

if ($Pictures) {
    $ui = Start-Process msiexec "/i `"$msi`"" -PassThru
    Start-Sleep 8; Picture 'wizard-1'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($i in 2..4) { [void]$shell.AppActivate('Contoso Test Setup'); Start-Sleep 1; $shell.SendKeys('{ENTER}'); Start-Sleep 2; Picture "wizard-$i" }
    Stop-Process $ui -Force
    $window = Start-Process $App "`"$work\test.opkg`"" -PassThru
    Start-Sleep 12; Picture 'app'
    Check 'app is running' { -not $window.HasExited }
    Stop-Process $window -Force -ErrorAction Ignore
}
Set-Location $PSScriptRoot
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
