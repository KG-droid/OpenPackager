<#
Uses the app the way a person does, with the mouse and the keyboard, and installs the MSI that comes out.
It needs a desktop that nobody else is using. It installs a program, so it only runs on a build server unless -Force is given.
#>
param([string]$App, [string]$Pictures, [switch]$Force)
$ErrorActionPreference = 'Stop'
if (-not $env:CI -and -not $Force) { throw 'This takes over the mouse and installs a program. Run it in a virtual machine with -Force.' }
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Mouse {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
}
'@
[void][Mouse]::SetProcessDPIAware()
$shots = 0
function Picture {
    if (-not $Pictures) { return }
    New-Item -ItemType Directory -Force $Pictures | Out-Null
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $image.Save((Join-Path $Pictures ('ui-{0:00}.png' -f $script:shots++)))
}
function Texts {
    # A page that changes while it is being read gives an error.
    for ($try = 0; $try -lt 5; $try++) { try { return @(ReadTexts) } catch { Start-Sleep -Milliseconds 300 } }
    ReadTexts
}
function ReadTexts {
    $all = [System.Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id))
    foreach ($window in $all) { foreach ($e in $window.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition)) { try { if ($e.Current.Name -and -not $e.Current.IsOffscreen -and $e.Current.BoundingRectangle.Width -gt 0) { $e.Current } } catch { } } }
}
function Find([string]$name, [scriptblock]$where = { $true }, [int]$seconds = 20) {
    for ($end = (Get-Date).AddSeconds($seconds); (Get-Date) -lt $end; Start-Sleep -Milliseconds 300) {
        $found = @(Texts | Where-Object { $_.Name -eq $name } | Where-Object $where)
        if ($found) { return $found[0].BoundingRectangle }
    }
    Picture
    # The pictures cannot always be downloaded, so put a small one in the log.
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $stream = [System.IO.MemoryStream]::new(); $image.Save($stream, [System.Drawing.Imaging.ImageFormat]::Jpeg)
    $text = [Convert]::ToBase64String($stream.ToArray())
    for ($i = 0; $i -lt $text.Length; $i += 4000) { Write-Host "PICTURE $($text.Substring($i, [Math]::Min(4000, $text.Length - $i)))" }
    Write-Host "Last click at $([System.Windows.Forms.Cursor]::Position)"
    Write-Host "What the app shows: $((Texts | ForEach-Object Name | Select-Object -Unique | Select-Object -First 80) -join ' | ')"
    throw "'$name' is not on the screen."
}
function Click([string]$name, [scriptblock]$where = { $true }, [string]$then = '') {
    # Lists and pages may still be scrolling.
    $r = Find $name $where
    for ($i = 0; $i -lt 20; $i++) { Start-Sleep -Milliseconds 400; $now = Find $name $where; if ($now -eq $r) { break }; $r = $now }
    [void][Mouse]::SetCursorPos([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds 150
    [Mouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); [Mouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 500
    if ($then) { [void](Find $then) }
    Picture
    Write-Host "  ok    $name$(if ($then) { " -> $then" }) ($([int]$r.X),$([int]$r.Y) $([int]$r.Width)x$([int]$r.Height))"
}
function Keys([string]$keys) { [System.Windows.Forms.SendKeys]::SendWait($keys); Start-Sleep -Milliseconds 400 }

Write-Host 'Taking the tour with the mouse'
$process = Start-Process $App -PassThru
try {
    for ($i = 0; $i -lt 60 -and -not $process.MainWindowHandle; $i++) { Start-Sleep 1; $process.Refresh() }
    [void][Mouse]::SetWindowPos($process.MainWindowHandle, [IntPtr]::Zero, 0, 0, 1000, 730, 0x40)
    [void][Mouse]::SetForegroundWindow($process.MainWindowHandle)
    $menu = { $_.BoundingRectangle.X -lt 200 }

    $page = { $_.BoundingRectangle.Y -gt 70 -and $_.BoundingRectangle.X -gt 260 }
    Click 'Take the tour' -then 'Make your first package'
    Click 'New project' -then 'Say what you are packaging'
    Click 'Next' -then 'Press Create project. You can change everything later.'
    Click 'Create project' -then 'One project, two formats'
    Click 'Next' -then 'What gets installed'
    Click 'Files' $menu -then 'Read me.txt'
    Click 'Next' -then 'How people start it'
    Click 'Shortcuts' $menu -then 'Add a shortcut'
    Click 'Add shortcut' -then 'Put it on the desktop'
    Click 'Start Menu' $page
    Click 'Desktop' -then 'What people see'
    Click 'Setup wizard' $menu -then 'Without it, setup only shows its progress. Press Turn on the wizard.'
    Click 'Turn on the wizard' { $_.ControlType.ProgrammaticName -match 'Button' } -then 'Design it'
    Click 'Next' { $_.BoundingRectangle.Y -gt 450 } -then 'Is everything all right?'
    Click 'Next' { $_.BoundingRectangle.X -lt 600 } -then 'Build it'
    Click 'Build' { $_.BoundingRectangle.Y -lt 60 } -then 'Create the packages'
    Click 'Build' { $_.BoundingRectangle.Y -gt 120 -and $_.BoundingRectangle.X -gt 260 } -then 'Your packages are ready'
    Click 'Next' -then 'That was it'
    # The menu has a heading with this name too.
    Click 'Finish' { $_.ControlType.ProgrammaticName -match 'Button' }
    if (@(Texts | Where-Object Name -eq 'That was it')) { [void](Find 'Finish ended the tour' -seconds 1) }

    Write-Host 'Adding a registry value with the keyboard'
    # The menu followed the tour to its end. Turn the wheel until the start is in view.
    [void][Mouse]::SetCursorPos(140, 400)
    for ($i = 0; $i -lt 25; $i++) { [Mouse]::mouse_event(0x800, 0, 0, 120, [UIntPtr]::Zero); Start-Sleep -Milliseconds 40 }
    Click 'Registry' $menu -then 'HKEY_LOCAL_MACHINE'
    Click 'Add value'
    Click 'Text' -then 'New key'
    Keys '^a'; Keys 'SOFTWARE\OpUiTest{ENTER}'
    [void](Find 'OpUiTest')
    Keys 'Where{TAB}{TAB}'
    Keys '{[}INSTALLDIR{]}'
    Picture
    # The build is done when the file changes.
    $msi = "$env:LOCALAPPDATA\OpenPackager\Practice\Packages\Practice App-1.0.0-x64.msi"
    $before = (Get-Item $msi).LastWriteTime
    Keys '{F5}'
    Click 'Build' { $_.BoundingRectangle.Y -gt 120 -and $_.BoundingRectangle.X -gt 260 }
    for ($i = 0; $i -lt 60 -and (Get-Item $msi).LastWriteTime -eq $before; $i++) { Start-Sleep 1 }
    Start-Sleep 3; Picture
}
finally { Stop-Process $process -Force -ErrorAction Ignore }

Write-Host 'Installing what came out'
$failures = 0
function Check([string]$what, [scriptblock]$test) { $ok = $false; try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }; if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ } }
Check 'installs' { (Start-Process msiexec "/i `"$msi`" /qn" -Wait -PassThru).ExitCode -eq 0 }
Check 'program' { Test-Path 'C:\Program Files\Practice App\Practice.exe' }
Check 'shortcut on the desktop' { Test-Path 'C:\Users\Public\Desktop\Practice App.lnk' }
Check 'registry value typed in the app' { (Get-ItemProperty HKLM:\SOFTWARE\OpUiTest).Where -eq 'C:\Program Files\Practice App\' }
Check 'removes' { (Start-Process msiexec "/x `"$msi`" /qn" -Wait -PassThru).ExitCode -eq 0 -and -not (Test-Path 'C:\Program Files\Practice App\Practice.exe') }
if ($failures) { throw "$failures check(s) failed." }
Write-Host 'Everything worked.'
