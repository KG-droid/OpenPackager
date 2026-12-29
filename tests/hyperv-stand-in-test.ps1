# Runs the script that tests a package in Hyper-V with this computer in the place of the virtual machine, because a build server has none.
# Everything is real except the commands that control the machine. The folder comes from "opkg test --prepare".
param([string]$Folder, [string]$Checkpoint, [string]$End, [switch]$Quiet, [switch]$NoPassword)
$ErrorActionPreference = 'Stop'
Copy-Item "$PSScriptRoot\..\src\OpenPackager.Core\Capture\HyperV.ps1" $Folder
New-Item -ItemType Directory "$Folder\Job" -Force | Out-Null
function Write-Json($path, $value) { [IO.File]::WriteAllText($path, (ConvertTo-Json $value -Compress)) }
Write-Json "$Folder\Job\state.json" @{ Step = 'Starting'; Message = '' }
Write-Json "$Folder\machine.json" @{ Kind = 'Test'; Name = 'Test'; Checkpoint = $Checkpoint; Quiet = [bool]$Quiet; Window = $false; App = $PID; Program = 'powershell.exe'; Arguments = '-NoProfile -ExecutionPolicy Bypass -File C:\OpenPackager\Package\Test.ps1' }

function Called($what) { Add-Content "$Folder\calls.txt" $what }
$global:power = 'Off'
function Get-VM { param($Name) [pscustomobject]@{ Name = $Name; State = $global:power } }
function Start-VM { param($Name) $global:power = 'Running'; Called 'Start' }
# Going back to a checkpoint of a running machine leaves it running.
function Stop-VM { param($Name, [switch]$Save) $global:power = 'Saved'; Called 'Save' }
function Checkpoint-VM { param($Name, $SnapshotName) Called 'Checkpoint' }
function Restore-VMSnapshot { param($VMName, $Name, [switch]$Confirm) Called "Restore $Name" }
function Remove-VMSnapshot { param($VMName, $Name) Called "Remove $Name" }
function Get-Credential { param($Message) New-Object pscredential 'user', (ConvertTo-SecureString 'x' -AsPlainText -Force) }
function New-PSSession {
    param($VMName, $Credential)
    if (-not $NoPassword) { return Microsoft.PowerShell.Core\New-PSSession -ComputerName localhost }
    if ($Credential.UserName -eq 'user') { throw 'The credential is invalid.' }
    Microsoft.PowerShell.Core\New-PSSession -ComputerName localhost -Credential $Credential
}
function Start-Process { param($FilePath, $ArgumentList, [switch]$PassThru) Called "Window $FilePath"; [pscustomobject]@{ Id = 0 } }
function Get-VMIntegrationService { param($VMName) [pscustomobject]@{ Id = 'Microsoft:X\6C09BB55-D683-4DA0-8931-C9BF705F6480'; Enabled = $false } }
function Enable-VMIntegrationService { param($Service) Called 'Enable' }
function Disable-VMIntegrationService { param($Service) Called 'Disable' }
function Copy-VMFile {
    param($Name, $SourcePath, $DestinationPath, $FileSource, [switch]$CreateFullPath, [switch]$Force)
    New-Item -ItemType Directory (Split-Path $DestinationPath) -Force | Out-Null
    Copy-Item -LiteralPath $SourcePath $DestinationPath -Force
    # The user opens it.
    if ($DestinationPath -like '*.cmd') { Microsoft.PowerShell.Management\Start-Process $DestinationPath }
}

# What the app does meanwhile.
$app = Start-Job -ArgumentList "$Folder\Job", $End {
    param($job, $end)
    $until = (Get-Date).AddMinutes(4)
    while ((Get-Date) -lt $until) {
        try { $state = [IO.File]::ReadAllText("$job\state.json") | ConvertFrom-Json } catch { $state = $null }
        if ($state -and "$($state.Step) $($state.Message)" -ne $seen) { $seen = "$($state.Step) $($state.Message)"; "$(Get-Date -Format HH:mm:ss) $seen" }
        if ($state.Question -and $state.Asked -ne $answered) { $answered = $state.Asked; "Asked: $($state.Question)"; [IO.File]::WriteAllText("$job\answer", $(if ($answered -eq 1) { 'again' } else { 'myself' })) }
        if ($state.Step -eq 'Failed') { return }
        if ($state.Step -eq 'Done') { Set-Content "$job\$end" ''; return }
        Start-Sleep -Milliseconds 300
    }
    'It took too long.'; Set-Content "$job\stop" ''
}
. "$Folder\HyperV.ps1"
Receive-Job $app -Wait -AutoRemoveJob
