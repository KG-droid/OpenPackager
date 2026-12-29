<#
Makes setup programs, installs and removes them, captures one into a project, and tries packages in several languages. It changes the
computer, so it only runs on a build server unless -Force is given. Use a virtual machine.
#>
param([string]$Opkg, [string]$Pictures, [switch]$Force)
. "$PSScriptRoot\install-common.ps1"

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

Set-Location $PSScriptRoot
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
