<#
Installs and removes real packages. It creates accounts, services, tasks and trusted certificates, so it only runs on a
build server unless -Force is given. Use a virtual machine.
#>
param([string]$Opkg, [string]$App, [string]$Pictures, [string]$Model, [switch]$Force)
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
function Msi([string]$arguments) {
    $log = Join-Path $work 'msi.log'
    $code = Finish msiexec "$arguments /qn /l*v `"$log`"" $log
    if ($code -notin 0, 3010) {
        # Run the script that failed once more, against a key of its own, to see what it says.
        New-Item HKLM:\SOFTWARE\ContosoTest -Force | Out-Null
        $text = Get-Content $log -Raw
        if ($text -match '(?s)Note: 1: 1722 2: (\w+) 3:.*? 4: ("[^"]+powershell\.exe".*?)\s*\r?\nMSI') { Write-Host "Running $($Matches[1]) again"; Set-Content "$work\again.cmd" $Matches[2].Replace('%', '%%'); cmd /c "$work\again.cmd" 2>&1 | Out-Host }
        Remove-Item HKLM:\SOFTWARE\ContosoTest -Recurse
 Write-Host "  FAIL  msiexec $arguments returned $code"; $script:failures++; Get-Content $log | Select-String 'return value 3', 'error', 'CAQuiet' | Select-Object -First 25 | Out-Host }
}
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Picture([string]$name) {
    if (-not $Pictures) { return }
    New-Item -ItemType Directory -Force $Pictures | Out-Null
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $image.Save((Join-Path $Pictures "$name.png"))
}

$work = Join-Path ([System.IO.Path]::GetTempPath()) "openpackager-install-test"
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app" | Out-Null
Set-Location $work
Copy-Item $Opkg app\contoso.exe
'hello' | Set-Content app\readme.txt

Write-Host 'Building'
$env:OPENPACKAGER_PFX_PASSWORD = 'Test-' + [guid]::NewGuid()
Opkg new test.opkg --name 'Contoso Test' --manufacturer Contoso --from app --exe contoso.exe
Opkg cert 'CN=Contoso' "$work\test.pfx" --password $env:OPENPACKAGER_PFX_PASSWORD
Opkg tools install
Opkg cert 'CN=Contoso Payload' "$work\payload.pfx" --password $env:OPENPACKAGER_PFX_PASSWORD
$cer = "$work\test.cer"
$thumbprint = (Get-PfxCertificate -FilePath $cer).Thumbprint
$payload = (Get-PfxCertificate -FilePath "$work\payload.cer").Thumbprint

$p = Get-Content test.opkg -Raw | ConvertFrom-Json -AsHashtable
$exe = $p.Shortcuts[0].TargetFileId
$p.Signing = @{ Source = 'PfxFile'; PfxPath = 'test.pfx'; TimestampUrl = '' }
$p.Msi.Ui = 'Wizard'
$p.Registry = @(@{ Id = 'r1'; Key = 'SOFTWARE\ContosoTest'; Name = 'Path'; Value = '[INSTALLDIR]' }, @{ Id = 'r2'; Key = 'SOFTWARE\ContosoTest'; Name = 'Mode'; Value = '[MODE]' })
$p.Properties = @(@{ Id = 'MODE'; Name = 'MODE'; Value = 'standard'; Secure = $true }, @{ Id = 'USERPASSWORD'; Name = 'USERPASSWORD'; Value = ''; Secure = $true; Hidden = $true })
$p.Environment = @(@{ Id = 'e1'; Name = 'CONTOSO_TEST'; Value = '[INSTALLDIR]' })
$p.Services = @(@{ Id = 'svc'; Name = 'ContosoTestSvc'; DisplayName = 'Contoso Test Service'; FileId = $exe; StartOnInstall = $false; Start = 'Manual' })
$p.ScheduledTasks = @(@{ Id = 't1'; Name = 'Contoso Test Task'; FileId = $exe; Arguments = 'help "a b"' })
$p.FirewallRules = @(@{ Id = 'f1'; Name = 'Contoso Test Rule'; FileId = $exe; Ports = '8443, 9000-9010'; RemoteAddresses = 'LocalSubnet' }, @{ Id = 'f2'; Name = 'Contoso Test Out'; FileId = $exe; Direction = 'Outbound'; Protocol = 'Udp'; OnPublic = $true })
$p.Certificates = @(@{ Id = 'c1'; SourcePath = 'payload.cer'; Store = 'TrustedPeople' })
$p.Groups = @(@{ Id = 'g1'; Name = 'Contoso Testers'; RemoveOnUninstall = $true })
$p.Users = @(@{ Id = 'u1'; Name = 'contosotest'; Password = '[USERPASSWORD]'; Groups = 'Contoso Testers'; RemoveOnUninstall = $true })
$p.CustomActions = @(@{ Id = 'a0'; Name = 'ChooseText'; Kind = 'PowerShell'; Timing = 'Immediate'; Anchor = 'CostFinalize'; Target = "Write-Output 'said by the script'`nSet-MsiProperty CHOSENTEXT (`"from {0}`" -f (Get-MsiProperty ProductName))" }, @{ Id = 'a2'; Name = 'WriteChosen'; Kind = 'PowerShell'; Target = 'Set-Content -LiteralPath "[INSTALLDIR]chosen.txt" -Value "[CHOSENTEXT]"'; Anchor = 'InstallFiles' }, @{ Id = 'a1'; Name = 'WriteMarker'; Kind = 'PowerShell'; Target = "[string]`$text = @('from script')[0]`nSet-Content -LiteralPath `"[INSTALLDIR]marker.txt`" -Value `$text"; Anchor = 'InstallFiles' })
$readme = 'Readme'
$p.Files = @(@{ Id = $readme; SourcePath = 'app\readme.txt'; DirectoryId = 'INSTALLDIR'; Name = 'readme.txt' })
$p.Permissions = @(
    @{ Id = 'p1'; Target = 'Folder'; TargetId = 'INSTALLDIR' }, @{ Id = 'p2'; Target = 'File'; TargetId = $readme; KeepInherited = $false }
    @{ Id = 'p3'; Target = 'RegistryKey'; TargetId = 'r1' }, @{ Id = 'p4'; Target = 'Service'; TargetId = 'svc' })
$p.PermissionEntries = @(
    @{ Id = 'e1'; PermissionId = 'p1'; Account = 'BU'; Level = 'Modify' }, @{ Id = 'e2'; PermissionId = 'p2'; Account = '[ComputerName]\Contoso Testers'; Level = 'Read' }
    @{ Id = 'e3'; PermissionId = 'p3'; Account = 'BU'; Level = 'Modify' }, @{ Id = 'e4'; PermissionId = 'p4'; Account = 'IU'; Level = 'ReadAndRun' }
    @{ Id = 'e5'; PermissionId = 'p3'; Account = 'Contoso Testers'; Level = 'Read' }, @{ Id = 'e6'; PermissionId = 'p4'; Account = 'Contoso Testers'; Level = 'Read' }
    @{ Id = 'e7'; PermissionId = 'p1'; Account = '[ComputerName]\Contoso Testers'; Level = 'Write'; Deny = $true })
$p.SetupPages = @($p.SetupPages[0..3]) + @{ Id = 'Ask'; Kind = 'Questions'; Title = 'A few questions'; Text = 'Tell setup how to configure [ProductName].' } + @($p.SetupPages[4..6])
$p.SetupQuestions = @(
    @{ Id = 'q1'; PageId = 'Ask'; Kind = 'TextBox'; Label = 'Server name (R&D)'; Property = 'SERVER'; DefaultValue = 'localhost'; IsRequired = $true }
    @{ Id = 'q2'; PageId = 'Ask'; Kind = 'CheckBox'; Label = 'Check for updates automatically'; Property = 'UPDATES'; IsChecked = $true }
    @{ Id = 'q3'; PageId = 'Ask'; Kind = 'RadioButtons'; Label = 'Edition'; Property = 'EDITION'; Choices = "Standard | std`nProfessional | pro" }
    @{ Id = 'q4'; PageId = 'Ask'; Kind = 'DropDown'; Label = 'Region'; Property = 'REGION'; Choices = "Europe`nAsia"; DefaultValue = 'Asia' })
$p.SetupDesign.RunFileId = $exe
$p.Directories += @{ Id = 'StartupFolder'; ParentId = 'TARGETDIR'; Name = '.' }
$p.Shortcuts += @{ Id = 'startup'; Name = 'Contoso Test at sign-in'; DirectoryId = 'StartupFolder'; TargetFileId = $exe }
$p.Shortcuts += @{ Id = 'web'; Name = 'Contoso Web'; DirectoryId = $p.Shortcuts[0].DirectoryId; CustomTarget = 'https://example.com/help' }
$logo = [System.Drawing.Bitmap]::new(512, 512)
[System.Drawing.Graphics]::FromImage($logo).Clear([System.Drawing.Color]::OrangeRed)
$logo.Save("$work\logo.png")
$p.Msix.LogoPath = 'logo.png'
$p.Registry += @{ Id = 'r3'; Key = 'SOFTWARE\ContosoTest'; Name = 'Answers'; Value = '[SERVER]|[UPDATES]|[EDITION]|[REGION]' }
$p | ConvertTo-Json -Depth 20 | Set-Content test.opkg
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

Write-Host 'Installing with a setup program'
$s = Get-Content test.opkg -Raw | ConvertFrom-Json -AsHashtable
$s.Product.Name = 'Contoso Setup'; $s.Product.Id = "$([guid]::NewGuid())".ToUpper(); $s.Msi.UpgradeCode = [guid]::NewGuid().ToString('B').ToUpper(); $s.Msi.Ui = 'None'
$s.Msix.IdentityName = 'Contoso.Setup'; $s.CustomActions = @(); $s.LaunchConditions = @()
$s.Registry = @(@{ Id = 'r1'; Key = 'SOFTWARE\ContosoSetup'; Name = 'Name'; Value = '[NAME]' }); $s.Properties = @(@{ Id = 'NAME'; Name = 'NAME'; Value = ''; Secure = $true })
foreach ($list in 'Services', 'Users', 'ScheduledTasks', 'Certificates', 'FirewallRules', 'Permissions', 'Environment', 'IniFiles', 'FileEdits') { if ($s.ContainsKey($list)) { $s[$list] = @() } }
Copy-Item "$env:SystemRoot\System32\cmd.exe" need.exe
$there = @{ Id = 'there'; Name = 'Windows'; Check = 'File'; Location = '%SystemRoot%\System32\kernel32.dll'; MinVersion = '10.0'; Source = 'Include'; SourcePath = 'need.exe'; Arguments = '/c exit 9'; SuccessCodes = '0' }
$need = @{ Id = 'need'; Name = 'Contoso Need'; Check = 'Registry'; Location = 'SOFTWARE\ContosoNeed'; ValueName = 'Version'; MinVersion = '2.10'; Source = 'Include'; SourcePath = 'need.exe'; Arguments = '/c reg add HKLM\SOFTWARE\ContosoNeed /v Version /d 2.9.%RANDOM% /f'; SuccessCodes = '0' }
# Not looked for where it is, so that it is always downloaded and its signature checked.
$download = @{ Id = 'download'; Name = 'Visual C++'; Check = 'Registry'; Location = 'SOFTWARE\ContosoMissing'; Source = 'Download'; Url = 'https://aka.ms/vs/17/release/vc_redist.x64.exe'; Signer = 'Microsoft Corporation'; Arguments = '/install /quiet /norestart'; SuccessCodes = '0,1638' }
function Setup([string]$name, $prerequisites) {
    $s.Prerequisites = @($prerequisites); $s.Output = @{ Folder = "$work\$name" }
    ConvertTo-Json $s -Depth 20 | Set-Content "$name.opkg"
    Opkg build "$name.opkg" --msi
    (Get-ChildItem "$work\$name" -Filter *.exe).FullName
}
function Start-Setup([string]$path, [string]$arguments) { Finish $path $arguments }
$setup = Setup 'setup' @($there, $need, $download)
Check 'setup program is signed' { (Get-AuthenticodeSignature $setup).SignerCertificate.Subject -eq 'CN=Contoso' }
$code = Start-Setup $setup "/quiet /norestart /log `"$work\setup.log`" `"NAME=A b`""
Check "setup returned 0 or 3010 ($code)" { $code -in 0, 3010 }
Check 'prerequisite was installed' { (Get-ItemProperty HKLM:\SOFTWARE\ContosoNeed).Version -like '2.9.*' }
Check 'property reached the MSI' { (Get-ItemProperty HKLM:\SOFTWARE\ContosoSetup).Name -eq 'A b' }
Check 'setup wrote a log' { (Get-Item "$work\setup.log").Length -gt 1000 }
$code = Start-Setup $setup '/uninstall /quiet'
Check "setup removed the program ($code)" { $code -in 0, 3010 -and -not (Test-Path HKLM:\SOFTWARE\ContosoSetup) }
# A virus scanner can hold the unpacked MSI for a while after setup is done with it.
$scanner = Start-Job {
    $file = $null
    for ($end = (Get-Date).AddMinutes(2); -not $file -and (Get-Date) -lt $end; Start-Sleep -Milliseconds 20) {
        $msi = Get-ChildItem "$env:SystemRoot\Temp\opkg-*\*.msi" -ErrorAction Ignore | Select-Object -First 1
        if ($msi) { try { $file = [IO.File]::Open($msi.FullName, 'Open', 'Read', 'Read') } catch { } }
    }
    if (-not $file) { return 'nothing to hold' }
    while (-not (Test-Path HKLM:\SOFTWARE\ContosoSetup) -and (Get-Date) -lt $end) { Start-Sleep -Milliseconds 100 }
    Start-Sleep 5
    $file.Dispose()
    'held'
}
Start-Sleep 3
$code = Start-Setup $setup '/quiet'
$held = Receive-Job $scanner -Wait -AutoRemoveJob
$rest = @(Get-ChildItem "$env:SystemRoot\Temp" -Filter 'opkg-*' | ForEach-Object { $_; Get-ChildItem $_ -Force } | ForEach-Object FullName)
Check "setup cleans up after a scanner ($code, $held) $rest" { $code -in 0, 3010 -and $held -eq 'held' -and -not $rest }
Start-Setup $setup '/uninstall /quiet' | Out-Null

Write-Host 'Capturing a setup program'
# The build server has hundreds of thousands of files of development tools.
$skip = @('C:\hostedtoolcache', 'C:\Android', 'C:\Program Files (x86)\Android', 'C:\Program Files (x86)\Microsoft Visual Studio', 'C:\Program Files\Microsoft Visual Studio', 'C:\Program Files (x86)\Windows Kits', 'C:\Miniconda', 'C:\msys64', 'C:\vcpkg', 'C:\rtools45', 'C:\Strawberry', 'C:\SeleniumWebDrivers', 'C:\ghcup', 'C:\ProgramData\chocolatey', 'C:\Program Files\Azure Cosmos DB Emulator', 'C:\Program Files\Git', 'C:\Program Files\dotnet') | Where-Object { Test-Path $_ }
Get-ChildItem C:\ -Directory | ForEach-Object Name | Join-String -Separator ', ' | Write-Host
$skips = @($skip | ForEach-Object { '--skip', $_ })
Opkg capture run $setup "$work\captured" --args '/quiet /norestart NAME=captured' @skips
Start-Setup $setup '/uninstall /quiet' | Out-Null
$c = Get-Content "$work\captured\Contoso Setup.opkg" -Raw | ConvertFrom-Json -AsHashtable
Check 'capture found the program' { $c.Product.Name -eq 'Contoso Setup' -and $c.Product.Manufacturer -eq 'Contoso' -and ($c.Files | Where-Object Name -eq 'contoso.exe') }
Check 'capture found the settings' { ($c.Registry | Where-Object { $_.Key -eq 'SOFTWARE\ContosoSetup' -and $_.Name -eq 'Name' }).Value -eq 'captured' }
Check 'capture found the shortcut' { $c.Shortcuts | Where-Object { $_.TargetFileId -in $c.Files.Id } }
Check 'capture found the web shortcut' { $c.Shortcuts | Where-Object CustomTarget -like 'http*' }
Opkg build "$work\captured\Contoso Setup.opkg" --msi --out "$work\recaptured" --no-sign
$again = (Get-ChildItem "$work\recaptured\*.msi").FullName
Msi "/i `"$again`""
Check 'captured package installs' { (Test-Path 'C:\Program Files\Contoso Test\contoso.exe') -and (Get-ItemProperty HKLM:\SOFTWARE\ContosoSetup).Name -eq 'captured' }
Msi "/x `"$again`""

Write-Host 'Capturing in a virtual machine (this computer stands in for it)'
Enable-PSRemoting -Force -SkipNetworkProfileCheck | Out-Null
$machine = "$work\machine"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$PSScriptRoot\hyperv-stand-in.ps1" $Opkg $setup $machine (($skip | ForEach-Object { "--skip '$_'" -replace "'", '"""' }) -join ' ') | Out-Host
$state = Get-Content "$machine\Job\state.json" -Raw | ConvertFrom-Json
Check 'the machine hands over the project' { $state.Step -eq 'Done' -and (Test-Path "$machine\Job\project.zip") }
Check 'the machine goes back to its checkpoint' { (Get-Content "$machine\calls.txt") -join ',' -eq 'Restore Clean,Start,Restore Clean,Save' -and (Get-Content "$machine\machine-state.txt") -eq 'Saved' }
if ($state.Step -ne 'Done') { $state | ConvertTo-Json -Depth 3 | Out-Host }
if (Test-Path "$machine\Job\project.zip") { Expand-Archive "$machine\Job\project.zip" "$machine\result" }
Check 'the project has the program' { Test-Path "$machine\result\App\contoso.exe" }
Start-Setup $setup '/uninstall /quiet' | Out-Null

Write-Host 'Testing packages in a virtual machine (this computer stands in for it)'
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

Write-Host 'Several languages in one MSI'
$c.Msi.Language = 1031; $c.Msi.Ui = 'Wizard'; $c.SetupLanguages = @(@{ Id = 'en'; Code = 1033 }, @{ Id = 'fr'; Code = 1036 })
$c | ConvertTo-Json -Depth 20 | Set-Content "$work\captured\languages.opkg"
Opkg build "$work\captured\languages.opkg" --msi --out "$work\languages" --no-sign
$many = (Get-ChildItem "$work\languages\*.msi").FullName
function Language { (Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\* | Where-Object DisplayName -eq 'Contoso Setup').Language }
Msi "/i `"$many`""
Check "Windows picks the user's language" { (Get-UICulture).LCID -ne 1033 -or (Language) -eq 1033 }
Msi "/x `"$many`""
Msi "/i `"$many`" TRANSFORMS=:1036"
# Windows adds the language of the user first and the chosen one after it, so the log has the one that counts.
$chosen = (Select-String "$work\msi.log" -Pattern 'Property\(S\): ProductLanguage = (\d+)' | Select-Object -Last 1).Matches.Groups[1].Value
Check "another language can be chosen ($chosen)" { $chosen -eq '1036' }
Msi "/x `"$many`""
$download.Signer = 'Somebody Else'
$setup = Setup 'untrusted' $download
Check 'download with another signature is refused' { (Start-Setup $setup '/quiet') -eq 1603 -and -not (Test-Path HKLM:\SOFTWARE\ContosoSetup) }
$download.Signer = ''; $download.Sha256 = '0' * 64
$setup = Setup 'changed' $download
Check 'download with other contents is refused' { (Start-Setup $setup '/quiet') -eq 1603 }
$rest = @(Get-ChildItem "$env:SystemRoot\Temp" -Filter 'opkg-*' | ForEach-Object { $_; Get-ChildItem $_ -Force } | ForEach-Object FullName)
Check "setup cleans up $rest" { -not $rest }
$p1 = Start-Process $setup -PassThru; Start-Sleep 3; Picture 'setup-exe'; Stop-Process $p1 -ErrorAction Ignore
Remove-Item HKLM:\SOFTWARE\ContosoNeed -Recurse -ErrorAction Ignore

Write-Host 'Packaging assistant'
$clock = [Diagnostics.Stopwatch]::StartNew()
# With the model file at hand, only the program that runs it is downloaded.
$which = if ($Model) { '--model', $Model } else { '--download' }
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
