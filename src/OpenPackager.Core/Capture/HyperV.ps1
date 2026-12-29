# Runs a capture or the test of a package in a virtual machine. The machine needs no network: Windows talks to it directly (PowerShell Direct).
# Passes on the files of the job folder in both directions, and puts the machine back at the end.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$machine = Get-Content "$PSScriptRoot\machine.json" -Raw -Encoding UTF8 | ConvertFrom-Json
$name = $machine.Name
$job = "$PSScriptRoot\Job"
$inside = 'C:\OpenPackager'

function Write-State([string]$text) {
    [IO.File]::WriteAllText("$job\state.new", $text)
    for ($i = 0; ; $i++) { try { Move-Item "$job\state.new" "$job\state.json" -Force; return } catch { if ($i -gt 50) { throw }; Start-Sleep -Milliseconds 100 } }
}
function Say([string]$message, [string]$step = 'Starting') { Write-State (@{ Step = $step; Message = $message } | ConvertTo-Json) }
# Nobody is left to put the machine back when the app was closed.
function Test-Stop { (Test-Path "$job\stop") -or ($machine.App -and -not (Get-Process -Id $machine.App -ErrorAction Ignore)) }
$task = 'OpenPackager' + $machine.Kind

# The machine may be starting, or restarting because the setup asked for it.
$refused = 'The virtual machine did not accept the user name or password.'
$accepted = $false
function Connect([switch]$patient) {
    $until = (Get-Date).AddMinutes(10)
    while ($true) {
        try { $new = New-PSSession -VMName $name -Credential $credential; $script:accepted = $true; return $new }
        catch {
            # What was accepted before is right. Windows can refuse it for a moment while it starts.
            if (-not $patient -and -not $accepted -and "$_ $($_.FullyQualifiedErrorId)" -match 'credential') { throw $refused }
            if (-not $patient -and (Get-Date) -gt $until) { throw "The virtual machine did not answer. Is Windows running in it? $_" }
            if (Test-Stop) { throw 'It was stopped.' }
            Start-Sleep -Seconds 2
        }
    }
}

# Asks the app what to do, which shows the question to the user.
$asked = 0
function Ask-User([string]$question) {
    Remove-Item "$job\answer" -ErrorAction Ignore
    $script:asked++
    Write-State (@{ Step = 'Starting'; Message = 'Waiting for your answer'; Question = $question; Asked = $asked } | ConvertTo-Json)
    while (-not (Test-Path "$job\answer")) { if (Test-Stop) { throw 'It was stopped.' }; Start-Sleep -Milliseconds 300 }
    for ($i = 0; ; $i++) { try { $answer = [IO.File]::ReadAllText("$job\answer").Trim(); break } catch { if ($i -gt 50) { throw }; Start-Sleep -Milliseconds 100 } }
    Say 'Waiting for the virtual machine'
    $answer
}

# Windows lets nobody in from outside with an account that has no password. So the user signs in at the machine's screen and opens a file there.
# It makes an administrator for this one time, with a password that only this script knows. It goes away when the machine is put back.
$guests = 'C:\Users\Public'
$helper = ''
$person = ''
$service = $null
function Enter-WithUser {
    $script:helper = "OpenPackager$(Get-Random -Minimum 1000 -Maximum 9999)"
    $password = [guid]::NewGuid().ToString('N').Substring(0, 24) + 'aA1!'
    [IO.File]::WriteAllText("$PSScriptRoot\Connect.ps1", @"
param([switch]`$Elevated)
`$ErrorActionPreference = 'Stop'
if (-not `$Elevated) {
    [IO.File]::WriteAllText("`$PSScriptRoot\user.txt", [Security.Principal.WindowsIdentity]::GetCurrent().Name)
    Start-Process powershell.exe -Verb RunAs -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File ``"`$PSCommandPath``" -Elevated"
    return
}
if (Get-LocalUser '$helper' -ErrorAction Ignore) { return }
New-LocalUser '$helper' -Password (ConvertTo-SecureString '$password' -AsPlainText -Force) -AccountExpires (Get-Date).AddDays(2) -Description 'Made by OpenPackager for one capture or test' | Out-Null
Add-LocalGroupMember -SID S-1-5-32-544 -Member '$helper'
Remove-Item '$guests\Desktop\Connect OpenPackager.cmd', `$PSCommandPath -Force -ErrorAction Ignore
"@)
    [IO.File]::WriteAllText("$PSScriptRoot\Connect OpenPackager.cmd", "@powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"%PUBLIC%\OpenPackager\Connect.ps1`"`r`n")
    try {
        # Its name depends on the language of Windows.
        $guest = Get-VMIntegrationService -VMName $name | Where-Object Id -Match '6C09BB55-D683-4DA0-8931-C9BF705F6480'
        if ($guest -and -not $guest.Enabled) { Enable-VMIntegrationService $guest; $script:service = $guest }
        Say 'Waiting for Windows in the virtual machine'
        $until = (Get-Date).AddMinutes(10)
        while ($true) {
            try {
                Copy-VMFile -Name $name -SourcePath "$PSScriptRoot\Connect.ps1" -DestinationPath "$guests\OpenPackager\Connect.ps1" -FileSource Host -CreateFullPath -Force
                Copy-VMFile -Name $name -SourcePath "$PSScriptRoot\Connect OpenPackager.cmd" -DestinationPath "$guests\Desktop\Connect OpenPackager.cmd" -FileSource Host -CreateFullPath -Force
                break
            }
            catch {
                if (Test-Stop) { throw 'It was stopped.' }
                if ((Get-Date) -gt $until) { throw "No file could be put into the virtual machine. Is Windows running in it? $_" }
                Start-Sleep -Seconds 2
            }
        }
    }
    finally { Remove-Item "$PSScriptRoot\Connect.ps1", "$PSScriptRoot\Connect OpenPackager.cmd" -ErrorAction Ignore }
    $script:credential = New-Object pscredential $helper, (ConvertTo-SecureString $password -AsPlainText -Force)
    Say "Sign in to the virtual machine in its window. Then open 'Connect OpenPackager' on the desktop there. If it does not let you sign in without a password, turn off View > Enhanced session in that window"
    $session = Connect -patient
    $script:person = Invoke-Command -Session $session -ArgumentList $guests { param($guests) [IO.File]::ReadAllText("$guests\OpenPackager\user.txt"); Remove-Item "$guests\OpenPackager" -Recurse -Force -ErrorAction Ignore }
    $session
}

# Shows the machine's screen.
$window = $null
function Show-Machine { if (-not $window) { $script:window = Start-Process vmconnect.exe "localhost `"$name`"" -PassThru } }

# Gets into the machine. A wrong password can be put right.
function Enter-Machine {
    $myself = [bool]$machine.SignInMyself
    while ($true) {
        if ($myself) { Show-Machine; return Enter-WithUser }
        Say 'Waiting for the user name and password of the virtual machine'
        $script:credential = Get-Credential -Message "An administrator of the virtual machine $name"
        $problem = 'No user name and password were given.'
        if ($credential) {
            if ($machine.Window) { Show-Machine }
            Say 'Waiting for the virtual machine'
            try { return Connect } catch { if ("$_" -ne $refused) { throw }; $problem = $refused }
        }
        $myself = (Ask-User $problem) -eq 'myself'
    }
}

function Start-Inside($session) {
    if ($machine.Quiet) {
        # A connection runs one command at a time. The work has one of its own, so that the other one can ask how it is going.
        if ($script:runner) { Remove-PSSession $script:runner -ErrorAction Ignore }
        $script:runner = Connect
        return Invoke-Command -Session $script:runner -AsJob -ArgumentList $machine.Program, $machine.Arguments { param($program, $arguments) Start-Process $program $arguments -Wait -WindowStyle Hidden }
    }
    # On the desktop of the user, where the setup's windows can be seen. It starts when that user signs in, or now.
    Invoke-Command -Session $session -ArgumentList $machine.Program, $machine.Arguments, $task, $person {
        param($program, $arguments, $task, $user)
        if (-not $user) { $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)
        Register-ScheduledTask $task -Force -Action (New-ScheduledTaskAction $program $arguments) -Trigger (New-ScheduledTaskTrigger -AtLogOn -User $user) -Settings $settings -Principal (New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest) | Out-Null
        Start-ScheduledTask $task
    }
}

# Installs the package and leaves it there until the user has tried it.
function Test-Package($session) {
    Say 'Copying the package into the virtual machine'
    Invoke-Command -Session $session -ArgumentList $inside { param($inside) if (Test-Path $inside) { Remove-Item $inside -Recurse -Force }; New-Item -ItemType Directory "$inside\Results" | Out-Null }
    Copy-Item "$PSScriptRoot\Package" $inside -ToSession $session -Recurse -Force
    if ($machine.Quiet -or $person) { Say 'Installing the package in the virtual machine' } else { Say "Installing the package in the virtual machine. Sign in to it as $($credential.UserName) if nobody is signed in" }
    $running = Start-Inside $session
    $ended = $false
    while ($true) {
        if (Test-Stop) { return }
        try {
            $files = @(Invoke-Command -Session $session -ArgumentList "$inside\Results" { param($path) Get-ChildItem $path -Name })
            if ($session.State -ne 'Opened') { throw 'closed' }
        }
        catch {
            Remove-PSSession $session -ErrorAction Ignore
            Start-Sleep -Seconds 5
            $script:session = $session = Connect
            continue
        }
        if ($files -contains 'result.json') { break }
        if ($running -and $running.State -ne 'Running') {
            # The result may have come just now, so look once more before giving up.
            if ($ended) { throw "The installation stopped without a result. The setup may have restarted Windows. $(Receive-Job $running -ErrorAction SilentlyContinue 2>&1 | Out-String)" }
            $ended = $true
        }
        Start-Sleep -Milliseconds 700
    }
    # It would run again at the next sign-in.
    if (-not $machine.Quiet) { Invoke-Command -Session $session -ArgumentList $task { param($task) Unregister-ScheduledTask $task -Confirm:$false } }
    New-Item -ItemType Directory "$PSScriptRoot\Results" -Force | Out-Null
    # The result goes last, because the app reads the log as soon as it is there.
    foreach ($file in @($files | Where-Object { $_ -ne 'result.json' }) + 'result.json') { Copy-Item "$inside\Results\$file" "$PSScriptRoot\Results\$file" -FromSession $session -Force }
    Say '' 'Done'
    while (-not (Test-Stop)) {
        if (Test-Path "$job\keep") {
            $script:restore = $false
            if ($helper) { Invoke-Command -Session $session -ArgumentList $helper { param($helper) Remove-LocalUser $helper } }
            if ($service) { Disable-VMIntegrationService $service }
            return
        }
        Start-Sleep -Milliseconds 500
    }
}

$checkpoint = $machine.Checkpoint
$made = $false
$restore = $false
$session = $null
$runner = $null
try {
    $wasRunning = (Get-VM -Name $name).State -eq 'Running'
    if ($checkpoint) {
        Say "Going back to the checkpoint $checkpoint"
        Restore-VMSnapshot -VMName $name -Name $checkpoint -Confirm:$false
    }
    else {
        $checkpoint = "Before OpenPackager $(Get-Date -Format 'yyyy-MM-dd HH.mm.ss')"
        Say 'Making a checkpoint'
        Checkpoint-VM -Name $name -SnapshotName $checkpoint
        $made = $true
    }
    $restore = $true
    if ((Get-VM -Name $name).State -ne 'Running') { Start-VM -Name $name }

    $session = Enter-Machine
    if ($machine.Kind -eq 'Test') { Test-Package $session; return }
    Say 'Copying the setup into the virtual machine. This can take a few minutes'
    Invoke-Command -Session $session -ArgumentList $inside { param($inside) if (Test-Path $inside) { Remove-Item $inside -Recurse -Force }; New-Item -ItemType Directory $inside | Out-Null }
    foreach ($part in 'Program', 'Job') { Copy-Item "$PSScriptRoot\$part" $inside -ToSession $session -Recurse -Force }
    if (-not $machine.Quiet -and -not $person) { Say "Sign in to the virtual machine as $($credential.UserName) if nobody is signed in" }
    Say 'Starting the capture in the virtual machine'
    $running = Start-Inside $session

    $sent = @{}
    $ended = $false
    $last = ''
    while ($true) {
        if (Test-Stop) { break }
        try {
            foreach ($file in 'finish', 'choice.json') {
                if (-not $sent[$file] -and (Test-Path "$job\$file")) { Copy-Item "$job\$file" "$inside\Job\$file.part" -ToSession $session; Invoke-Command -Session $session -ArgumentList "$inside\Job\$file" { param($path) Move-Item "$path.part" $path -Force }; $sent[$file] = $true }
            }
            $state = Invoke-Command -Session $session -ArgumentList "$inside\Job\state.json" { param($path) try { [IO.File]::ReadAllText($path) } catch { '' } }
            if ($session.State -ne 'Opened' -or ($runner -and $runner.State -ne 'Opened')) { throw 'closed' }
        }
        catch {
            # The setup restarted Windows. The capture picks up where it was.
            Remove-PSSession $session -ErrorAction Ignore
            Start-Sleep -Seconds 5
            $session = Connect
            if ($machine.Quiet) { $running = Start-Inside $session; $ended = $false }
            continue
        }
        if ($state -and $state -ne $last) {
            $step = ($state | ConvertFrom-Json).Step
            if ($step -eq 'Done') { Copy-Item "$inside\Job\project.zip" "$job\project.zip" -FromSession $session -Force }
            if ($step -ne 'Starting') { Write-State $state }
            $last = $state
            if ($step -in 'Done', 'Failed') { break }
        }
        elseif ($running -and $running.State -ne 'Running') {
            # It ended without a word. The last state may have come just now, so look once more before giving up.
            if ($ended) { throw "The capture in the virtual machine stopped. $(Receive-Job $running -ErrorAction SilentlyContinue 2>&1 | Out-String)" }
            $ended = $true
        }
        Start-Sleep -Milliseconds 700
    }
}
catch { Say "$_" 'Failed' }
finally {
    foreach ($open in $session, $runner) { if ($open) { Remove-PSSession $open -ErrorAction Ignore } }
    if ($restore) {
        try {
            if ($window) { Stop-Process -Id $window.Id -ErrorAction Ignore }
            Restore-VMSnapshot -VMName $name -Name $checkpoint -Confirm:$false
            if ($made) { Remove-VMSnapshot -VMName $name -Name $checkpoint }
            # A checkpoint of a running machine can bring it back running.
            $running = (Get-VM -Name $name).State -eq 'Running'
            $wanted = $wasRunning -and -not $machine.TurnOff
            if ($wanted -and -not $running) { Start-VM -Name $name }
            # Saved rather than switched off, so that nothing open in it is lost.
            if ($running -and -not $wanted) { Stop-VM -Name $name -Save }
        }
        catch { "$_" | Set-Content "$PSScriptRoot\restore-error.txt" -Encoding UTF8 }
    }
    try { "$((Get-VM -Name $name).State)" | Set-Content "$PSScriptRoot\machine-state.txt" } catch { }
}
