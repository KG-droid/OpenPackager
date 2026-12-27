<#
Installs a package with a user warning the way Intune does, as SYSTEM, and answers the message that the signed-in person sees.
It installs programs and scheduled tasks, so it only runs on a build server unless -Force is given.
#>
param([string]$Opkg, [string]$Pictures, [switch]$Force)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\finish.ps1"
if (-not $env:CI -and -not $Force) { throw 'This installs programs. Run it in a virtual machine with -Force.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
$Opkg = (Resolve-Path $Opkg).Path
$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
function Picture([string]$name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    New-Item -ItemType Directory -Force $Pictures | Out-Null
    $image.Save((Join-Path $Pictures "warning-$name.png"))
    # The pictures cannot always be downloaded, so the corner with the message also goes into the log.
    $corner = [System.Drawing.Rectangle]::new([Math]::Max(0, $b.Width - 480), [Math]::Max(0, $b.Height - 440), [Math]::Min(480, $b.Width), [Math]::Min(440, $b.Height))
    $stream = [System.IO.MemoryStream]::new(); $image.Clone($corner, $image.PixelFormat).Save($stream, [System.Drawing.Imaging.ImageFormat]::Png)
    $text = [Convert]::ToBase64String($stream.ToArray())
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host "PICTURE-$name $($text.Substring($i, [Math]::Min(4000, $text.Length - $i)))" }
}

$work = 'C:\op-warning-test'
Remove-Item $work -Recurse -Force -ErrorAction Ignore
New-Item -ItemType Directory "$work\app" | Out-Null
Set-Location $work
Copy-Item "$env:WINDIR\System32\where.exe" 'app\proxy.exe'
$log = "$work\install.log"
$home1 = 'C:\Windows\OpenPackager'

function New-Package([string]$name, [hashtable]$warning) {
    & $Opkg new "$name.opkg" --name 'Op Warning' --manufacturer Contoso --from app --exe proxy.exe | Out-Host
    $p = Get-Content "$name.opkg" -Raw | ConvertFrom-Json -AsHashtable
    $p.Msi.UpgradeCode = '{5B0B1A5E-3B0B-4B57-9B0E-0C7D6C1F6E11}'
    $p.Msi.EmbedCabinets = $false
    $p.Warning.Enabled = $true
    foreach ($key in $warning.Keys) { $p.Warning[$key] = $warning[$key] }
    $p.Properties += @{ Id = 'SERVER'; Name = 'SERVER'; Value = 'none' }
    $p.Registry += @{ Id = 'server'; Key = 'SOFTWARE\OpWarning'; Name = 'Server'; Value = '[SERVER]' }
    $p.Output.Folder = 'out'; $p.Output.FileName = $name
    $p | ConvertTo-Json -Depth 20 | Set-Content "$name.opkg"
    & $Opkg build "$name.opkg" --msi | Out-Host
    if ($LASTEXITCODE) { throw "opkg build returned $LASTEXITCODE" }
    Write-Host ('  {0} is {1:N1} MB' -f $name, ((Get-Item "out\$name.msi").Length / 1MB))
}

# ---- Installing as SYSTEM ---------------------------------------------------------------------------------------------------------
function Start-AsSystem([string]$arguments) {
    Remove-Item "$work\exit.txt", $log -ErrorAction Ignore
    "@echo off`r`nmsiexec.exe $arguments /qn /l*v `"$log`"`r`necho %errorlevel%> `"$work\exit.txt`"" | Set-Content "$work\run.cmd" -Encoding ascii
    Register-ScheduledTask OpWarningTest -Force -Principal (New-ScheduledTaskPrincipal -UserId S-1-5-18 -RunLevel Highest) -Action (New-ScheduledTaskAction -Execute "$work\run.cmd") | Out-Null
    Start-ScheduledTask OpWarningTest
}
function Wait-Exit([int]$seconds = 120) {
    for ($i = 0; $i -lt $seconds * 2; $i++) { if (Test-Path "$work\exit.txt") { Start-Sleep -Milliseconds 300; return [int](Get-Content "$work\exit.txt") }; Start-Sleep -Milliseconds 500 }
    'nothing'
}
function Exits([string]$what, [int]$expected, [int]$seconds = 120) {
    $code = Wait-Exit $seconds
    Check "$what ($code)" { $code -eq $expected }
    if ($code -ne $expected -and (Test-Path $log)) { Get-Content $log | Select-Object -Last 60 | Out-Host }
    if (Test-Path $log) { Get-Content $log | Select-String 'User warning:' | ForEach-Object { "        $($_.Line)" } | Out-Host }
}
function Popups([string]$part) { @(Get-CimInstance Win32_Process -Filter "Name = 'OpenPackager.Popup.exe'" | Where-Object { $_.CommandLine -like "*$part*" }) }
function Owner($process) { (Invoke-CimMethod $process -MethodName GetOwner).User }

# ---- Answering --------------------------------------------------------------------------------------------------------------------
$automation = [System.Windows.Automation.AutomationElement]
function Element([string]$name, [int]$seconds = 60) {
    for ($end = (Get-Date).AddSeconds($seconds); (Get-Date) -lt $end; Start-Sleep -Milliseconds 300) {
        foreach ($popup in Popups '--show') {
            $window = $automation::RootElement.FindFirst('Children', [System.Windows.Automation.PropertyCondition]::new($automation::ProcessIdProperty, [int]$popup.ProcessId))
            if ($window -and ($found = $window.FindFirst('Descendants', [System.Windows.Automation.PropertyCondition]::new($automation::NameProperty, $name)))) { return $found }
        }
        if (Test-Path "$work\exit.txt") { break }
    }
    Picture 'missing'
    throw "The message does not show '$name'."
}
function Press([string]$name) { (Element $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep -Milliseconds 700 }

$installed = 'C:\Program Files\Op Warning\proxy.exe'
try {
    New-Package 'ask' @{ Message = '[b][ProductName][/b] changes the proxy, which [color=#D13438][i]ends calls[/i][/color].'; Action = 'Upgrade'; Icon = 'Network'; WaitForCalls = $true; Programs = 'notepad.exe'; OnlyWhenRunning = $false; ClosePrograms = $true }
    New-Package 'quiet' @{ Programs = 'notepad.exe'; OnlyWhenRunning = $true }
    New-Package 'stop' @{ Minutes = 1; WhenTimeIsUp = 'Stop' }
    $ask = "/i `"$work\out\ask.msi`" SERVER=`"proxy one`""

    Write-Host 'Delaying it'
    Start-Process notepad
    Start-AsSystem $ask
    Check 'the message appears' { Element 'Later' }
    Start-Sleep 2; Picture 'question'
    Check 'it runs as the person' { (Owner (Popups '--show')[0]) -eq $env:USERNAME }
    Check 'the decision runs as SYSTEM' { (Owner (Popups '--decide')[0]) -eq 'SYSTEM' }
    Check 'nothing is installed yet' { -not (Test-Path $installed) }
    Press 'Later'
    Picture 'picker'
    Press 'Delay'
    Exits 'setup says that the person stopped it' 1602
    Check 'still nothing installed' { -not (Test-Path $installed) }
    $task = Get-ScheduledTask -TaskPath '\OpenPackager\' -ErrorAction Ignore
    Check 'the command line is kept' { Get-Content $log | Select-String 'Kept from the command line: SERVER$' }
    Check 'a task runs it later today' { ([datetime]$task.Triggers[0].StartBoundary)-gt (Get-Date) -and ([datetime]$task.Triggers[0].StartBoundary).Date -eq (Get-Date).Date }
    $kept = @(Get-ChildItem $home1 -Recurse -Filter ask.msi)
    Check 'the package is kept with its cabinet' { $kept.Count -eq 1 -and (Get-ChildItem $kept[0].DirectoryName -Filter *.cab) }
    Check 'people cannot read what was kept' { -not ((Get-Acl $kept[0].FullName).Access | Where-Object { $_.IdentityReference -notmatch 'SYSTEM|Administrators' }) }
    Check 'nor change the program that runs as SYSTEM' { -not ((Get-Acl "$($kept[0].DirectoryName)\..\app\OpenPackager.Popup.exe").Access | Where-Object { $_.IdentityReference -match 'Users|Everyone|Authenticated' -and $_.FileSystemRights -match 'Write|Modify|FullControl' }) }

    Write-Host 'Trying again before the time'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Start-AsSystem $ask
    Exits 'stops again' 1602
    Check "without asking ($([int]$clock.Elapsed.TotalSeconds) s)" { (Get-Content $log | Select-String 'has been delayed until') }

    Write-Host 'The next day'
    # As if a day has gone by, and the original is gone, as it is with Intune.
    Rename-Item out away
    $state = (Get-ChildItem $home1 -Recurse -Filter state.json)[0].FullName
    $s = Get-Content $state -Raw | ConvertFrom-Json
    # Exactly one day of the calendar, also shortly after midnight.
    $s.FirstShown = ([datetime]$s.FirstShown).AddDays(-1).ToString('yyyy-MM-ddTHH:mm:ss')
    $s.NotBefore = (Get-Date).AddMinutes(-1).ToString('yyyy-MM-ddTHH:mm:ss')
    $s | ConvertTo-Json | Set-Content $state
    Remove-Item "$work\exit.txt"
    $task | Start-ScheduledTask
    Check 'the message appears again' { Element 'Continue' }
    Check 'and cannot be delayed on the next day' { Element 'This cannot be delayed any more.' 5 }
    Press 'Continue'
    for ($i = 0; $i -lt 120 -and -not ((Test-Path $installed) -and -not (Test-Path $home1)); $i++) { Start-Sleep 1 }
    Check 'it is installed' { Test-Path $installed }
    Check 'with the command line of the first time' { (Get-ItemProperty HKLM:\SOFTWARE\OpWarning).Server -eq 'proxy one' }
    Check 'the program is closed' { -not (Get-Process notepad -ErrorAction Ignore) }
    if (-not (Test-Path $installed)) { Get-ChildItem C:\Windows\Logs\OpenPackager\*.log | ForEach-Object { Get-Content $_ | Select-Object -Last 80 | Out-Host } }
    Check 'the task is gone' { -not (Get-ScheduledTask -TaskPath '\OpenPackager\' -ErrorAction Ignore) }
    Check 'what was kept is gone' { -not (Test-Path $home1) }
    Get-ChildItem C:\Windows\Logs\OpenPackager\*.log | ForEach-Object { Get-Content $_ | Select-String 'User warning:' } | ForEach-Object { "        $($_.Line)" } | Out-Host
    Get-ChildItem $home1 -Recurse -ErrorAction Ignore | ForEach-Object FullName | Out-Host
    Rename-Item away out

    Write-Host 'Removing it'
    Start-AsSystem "/x `"$work\out\ask.msi`""
    Exits 'nobody is asked' 0

    Write-Host 'Only when a program is running'
    Start-AsSystem "/i `"$work\out\quiet.msi`""
    Exits 'installs without asking' 0
    Start-AsSystem "/x `"$work\out\quiet.msi`""
    [void](Wait-Exit)

    Write-Host 'Nobody answers'
    Start-AsSystem "/i `"$work\out\stop.msi`""
    Exits 'stops after a minute' 1602 150
    Check 'no task is left' { -not (Get-ScheduledTask -TaskPath '\OpenPackager\' -ErrorAction Ignore) }

    Write-Host 'Installing by hand'
    $code = Finish msiexec "/i `"$work\out\stop.msi`" /qn /l*v `"$log`"" $log
    Check "an administrator is not asked ($code)" { $code -eq 0 -and (Test-Path $installed) }
    Finish msiexec "/x `"$work\out\stop.msi`" /qn" | Out-Null
}
finally {
    Unregister-ScheduledTask OpWarningTest -Confirm:$false -ErrorAction Ignore
    Set-Location C:\
}
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
