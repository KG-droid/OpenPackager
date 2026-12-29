# What the install tests share: checking, installing, taking pictures and the project "Contoso Test". Dot-source it.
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
