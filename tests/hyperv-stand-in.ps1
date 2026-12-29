# Runs the Hyper-V capture script with this computer in the place of the virtual machine, because a build server has none.
# Everything is real except the commands that control the machine.
param([string]$Opkg, [string]$Setup, [string]$Folder, [string]$Skip)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory "$Folder\Program", "$Folder\Job\Setup" | Out-Null
Copy-Item $Opkg "$Folder\Program\opkg.exe"
Copy-Item $Setup "$Folder\Job\Setup\setup.exe"
Copy-Item "$PSScriptRoot\..\src\OpenPackager.Core\Capture\HyperV.ps1" $Folder
function Write-Json($path, $value) { [IO.File]::WriteAllText($path, (ConvertTo-Json $value -Compress)) }
Write-Json "$Folder\Job\task.json" @{ Setup = 'setup.exe'; Arguments = '/quiet /norestart NAME=machine' }
Write-Json "$Folder\Job\state.json" @{ Step = 'Starting'; Message = '' }
Write-Json "$Folder\machine.json" @{ Name = 'Test'; Checkpoint = 'Clean'; Quiet = $true; Program = 'C:\OpenPackager\Program\opkg.exe'; Arguments = "capture guest C:\OpenPackager\Job $Skip" }

function Called($what) { Add-Content "$Folder\calls.txt" $what }
$global:power = 'Off'
function Get-VM { param($Name) [pscustomobject]@{ Name = $Name; State = $global:power } }
function Start-VM { param($Name) $global:power = 'Running'; Called 'Start' }
# Not called $state, because the script has one of its own.
# Going back to a checkpoint of a running machine leaves it running.
function Stop-VM { param($Name, [switch]$Save) $global:power = 'Saved'; Called 'Save' }
function Restore-VMSnapshot { param($VMName, $Name, [switch]$Confirm) Called "Restore $Name" }
function Get-Credential { param($Message) New-Object pscredential 'user', (ConvertTo-SecureString 'x' -AsPlainText -Force) }
function New-PSSession { param($VMName, $Credential) Microsoft.PowerShell.Core\New-PSSession -ComputerName localhost }

# What the app does meanwhile.
$app = Start-Job -ArgumentList "$Folder\Job" {
    param($job)
    $until = (Get-Date).AddMinutes(8)
    while ((Get-Date) -lt $until) {
        try { $state = [IO.File]::ReadAllText("$job\state.json") | ConvertFrom-Json } catch { $state = $null }
        if ($state -and "$($state.Step) $($state.Message)" -ne $seen) { $seen = "$($state.Step) $($state.Message)"; "$(Get-Date -Format HH:mm:ss) $seen" }
        if ($state.Step -eq 'Installing' -and $null -ne $state.SetupCode) { "Setup ended with $($state.SetupCode)"; Set-Content "$job\finish" '' }
        if ($state.Step -eq 'Review' -and -not (Test-Path "$job\choice.json")) { $state.Groups | ForEach-Object { "$($_.Name) ($($_.Items.Count))" }; [IO.File]::WriteAllText("$job\choice.json", '[' + ((@($state.Groups) | ForEach-Object { 'true' }) -join ',') + ']') }
        if ($state.Step -in 'Done', 'Failed') { return }
        Start-Sleep -Milliseconds 300
    }
    Set-Content "$job\stop" ''
}
. "$Folder\HyperV.ps1"
Receive-Job $app -Wait -AutoRemoveJob
