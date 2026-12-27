<#
Installs OpenPackager with its own setup, talks to the installed assistant and removes both. It changes the computer, so it only runs on a
build server unless -Force is given.
#>
param([string]$Setup, [string]$Pictures, [switch]$Force)
$ErrorActionPreference = 'Stop'
if (-not $env:CI -and -not $Force) { throw 'This changes the computer. Run it in a virtual machine with -Force.' }

$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Picture([string]$path, [string]$name) {
    if (-not $Pictures) { return }
    New-Item -ItemType Directory -Force $Pictures | Out-Null
    $p = Start-Process $path -PassThru
    Start-Sleep 4
    $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen(0, 0, 0, 0, $image.Size)
    $image.Save((Join-Path $Pictures "$name.png"))
    Stop-Process $p -Force -ErrorAction Ignore
}
function Run([string]$path, [string]$arguments) {
    $log = Join-Path $env:TEMP 'own-setup.log'
    $code = (Start-Process $path "$arguments /quiet /log `"$log`"" -PassThru -Wait).ExitCode
    if ($code -notin 0, 3010) { Write-Host "  FAIL  $path $arguments returned $code"; $script:failures++; Get-Content $log -ErrorAction Ignore | Select-String 'return value 3', 'error' | Select-Object -First 20 | Out-Host }
}

$exe = (Get-ChildItem $Setup -Filter 'OpenPackager-*.exe').FullName
$msi = (Get-ChildItem $Setup -Filter 'OpenPackager-Assistant-*.msi').FullName
Get-ChildItem $Setup | ForEach-Object { Write-Host ('{0,14:N0}  {1}' -f $_.Length, $_.Name) }
Check 'every file fits into a GitHub release' { -not (Get-ChildItem $Setup | Where-Object Length -ge 2GB) }
$app = "$env:ProgramFiles\OpenPackager"
$shortcut = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\OpenPackager.lnk"

Write-Host 'Only the app'
Picture $exe 'own-setup-with-model'
$alone = New-Item "$env:TEMP\alone" -ItemType Directory -Force
Copy-Item $exe $alone
Picture (Join-Path $alone (Split-Path $exe -Leaf)) 'own-setup-alone'
Get-Process msiexec -ErrorAction Ignore | Where-Object MainWindowHandle -ne 0 | Stop-Process -Force
# Setup could not clean up after itself when it was stopped for the picture.
Start-Sleep 2
Remove-Item "$env:SystemRoot\Temp\opkg-*" -Recurse -Force -ErrorAction Ignore
Run $exe '/extras=none'
Check 'the app is there' { (Test-Path "$app\OpenPackager.exe") -and (Test-Path "$app\opkg.exe") -and (Test-Path $shortcut) }
Check 'the model is not' { -not (Test-Path "$app\Assistant\*.gguf") }
Check 'opkg is on the path' { [Environment]::GetEnvironmentVariable('PATH', 'Machine') -like "*$app*" }
Check 'projects open with the app' { (Get-Item 'HKLM:\SOFTWARE\Classes\OpenPackager.Project\shell\open\command').GetValue('') -like '*OpenPackager.exe*' }

Write-Host 'With the assistant'
$clock = [Diagnostics.Stopwatch]::StartNew()
Run $exe ''
Write-Host "It took $([int]$clock.Elapsed.TotalSeconds) s"
Check 'the model is there' { (Get-ChildItem "$app\Assistant\granite-*.gguf").Count -eq 3 }
$folder = New-Item "$env:TEMP\words" -ItemType Directory -Force
Copy-Item "$app\opkg.exe" "$folder\words.exe"
$clock.Restart()
$answer = & "$app\opkg.exe" assist $folder "$env:TEMP\words.opkg" --say 'It is called Contoso Words, made by Contoso. MSI only, please.'
$answer | Out-Host
Write-Host "It took $([int]$clock.Elapsed.TotalSeconds) s"
Check 'the installed assistant works without a download' { ($answer -join "`n") -match 'Contoso Words' -and -not (Test-Path "$env:LOCALAPPDATA\OpenPackager\Assistant") }

Write-Host 'Removing both'
Run $exe '/uninstall'
Check 'the app is gone' { -not (Test-Path "$app\OpenPackager.exe") -and -not (Test-Path $shortcut) }
Check 'opkg is off the path' { [Environment]::GetEnvironmentVariable('PATH', 'Machine') -notlike "*$app*" }
Check 'the model stays for the next version' { (Get-ChildItem "$app\Assistant\granite-*.gguf").Count -eq 3 }
$code = (Start-Process msiexec "/x `"$msi`" /qn" -PassThru -Wait).ExitCode
Check "the model can be removed too ($code)" { -not (Test-Path $app) }
$rest = @(Get-ChildItem "$env:SystemRoot\Temp" -Filter 'opkg-*' | ForEach-Object { $_; Get-ChildItem $_ -Force } | ForEach-Object FullName)
Check "setup cleans up $rest" { -not $rest }

if ($failures) { throw "$failures check(s) failed." }
