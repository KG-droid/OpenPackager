<#
Installs a package with folder junctions and symbolic links, in every situation that a computer can be in before.
It installs programs, so it only runs on a build server unless -Force is given.
#>
param([string]$Opkg, [switch]$Force)
$ErrorActionPreference = 'Stop'
if (-not $env:CI -and -not $Force) { throw 'This installs programs. Run it in a virtual machine with -Force.' }
$Opkg = (Resolve-Path $Opkg).Path
$failures = 0
function Check([string]$what, [scriptblock]$test) {
    $ok = $false
    try { $ok = [bool](& $test) } catch { $what += " ($($_.Exception.Message))" }
    if ($ok) { Write-Host "  ok    $what" } else { Write-Host "  FAIL  $what"; $script:failures++ }
}
$work = 'C:\op-link-test'; $data = 'C:\OpLinkData'; $home2 = 'C:\OpLinkOther'; $app = "$env:ProgramFiles\Op Links"; $shared = "$env:ProgramData\OpLinks"
function Clear-All {
    foreach ($place in "$app\Data", "$app\Share", "$app\Near", "$app\settings.xml", "$home2\Data", "$home2\Share", "$home2\Near", "$home2\settings.xml", "$shared\Redirected", "$env:WINDIR\System32\OpLink") { if (Get-Item $place -Force -ErrorAction Ignore | Where-Object LinkType) { (Get-Item $place -Force).Delete() } }
    Remove-Item $app, $data, $home2, $shared -Recurse -Force -ErrorAction Ignore
}
Remove-Item $work -Recurse -Force -ErrorAction Ignore
Clear-All
New-Item -ItemType Directory "$work\app" | Out-Null
Set-Location $work
Copy-Item "$env:WINDIR\System32\where.exe" app\oplink.exe
'first' | Set-Content app\through.txt

function New-Package([string]$name, [string]$version, [scriptblock]$change) {
    & $Opkg new "$name.opkg" --name 'Op Links' --manufacturer Contoso --from app --exe oplink.exe | Out-Host
    $p = Get-Content "$name.opkg" -Raw | ConvertFrom-Json -AsHashtable
    $p.Msi.UpgradeCode = '{3A0F5C11-8D27-4F0B-9C52-61B4E7D2A980}'
    $p.Product.Version = $version
    $link = { param($id, $kind, $folder, $name, $target, $more = @{}) (@{ Id = $id; Kind = $kind; DirectoryId = $folder; Name = $name; Target = $target; CreateTarget = $true; RemoveOnUninstall = $true } + $more) }
    $p.Directories += @{ Id = 'CommonAppDataFolder'; ParentId = 'TARGETDIR'; Name = '' }, @{ Id = 'SharedDir'; ParentId = 'CommonAppDataFolder'; Name = 'OpLinks' }, @{ Id = 'System64Folder'; ParentId = 'TARGETDIR'; Name = '' }, @{ Id = 'DataDir'; ParentId = 'INSTALLDIR'; Name = 'Data' }
    $p.Properties += @{ Id = 'DATAROOT'; Name = 'DATAROOT'; Value = $data; Secure = $true }
    $p.Links = @(
        (& $link 'Data' 'Junction' 'INSTALLDIR' 'Data' '[DATAROOT]\[ProductName]')
        (& $link 'Share' 'FolderLink' 'INSTALLDIR' 'Share' '\\localhost\C$\Windows' @{ CreateTarget = $false })
        (& $link 'Near' 'FolderLink' 'INSTALLDIR' 'Near' '.\Data')
        (& $link 'File' 'FileLink' 'INSTALLDIR' 'settings.xml' '[INSTALLDIR]oplink.exe')
        (& $link 'Inner' 'Junction' 'SharedDir' 'Redirected' '[INSTALLDIR]')
        (& $link 'System' 'Junction' 'System64Folder' 'OpLink' "$data\System")
    )
    # A file of the package that is installed through the junction.
    foreach ($f in $p.Files) { if ($f.Name -eq 'through.txt') { $f.DirectoryId = 'DataDir' } }
    & $change $p
    $p.Output.Folder = 'out'; $p.Output.FileName = $name
    $p | ConvertTo-Json -Depth 20 | Set-Content "$name.opkg"
    & $Opkg build "$name.opkg" --msi | Out-Host
    if ($LASTEXITCODE) { throw "opkg build returned $LASTEXITCODE" }
    (Get-ChildItem "out\$name*.msi" | Select-Object -First 1).FullName
}
$run = 0
function Msi([string]$arguments) { $script:run++; $script:log = "$work\run$run.log"; (Start-Process msiexec -ArgumentList "$arguments /qn /l*v `"$log`"" -Wait -PassThru).ExitCode }
function Leads([string]$path, [string]$type, [string]$target) {
    $item = Get-Item $path -Force -ErrorAction Stop
    $ok = $item.LinkType -eq $type -and "$($item.Target)".TrimEnd('\') -eq $target
    if (-not $ok) { Write-Host "        $path is '$($item.LinkType)' to '$($item.Target)'" }
    $ok
}
function Gone([string]$path) { -not (Get-Item $path -Force -ErrorAction Ignore) }
function Show-Links { Select-String $log -Pattern 'Links:|link|OpenPackagerLinks.*Return' | Select-Object -Last 25 | ForEach-Object { Write-Host "        $($_.Line)" } }

$one = @(New-Package 'one' '1.0.0' { })[-1]
$two = @(New-Package 'two' '2.0.0' { param($p) $p.Links[0].Target = '[DATAROOT]\Second'; $p.Links = @($p.Links | Where-Object { $_.Id -ne 'File' }) })[-1]
$keep = @(New-Package 'keep' '1.0.0' { param($p) foreach ($l in $p.Links) { $l.KeepExisting = $true; $l.RemoveOnUninstall = $l.Id -ne 'Near' } })[-1]
$broken = @(New-Package 'broken' '1.0.0' { param($p) $p.CustomActions += @{ Id = 'Fail'; Name = 'Fail'; Kind = 'RunCommand'; Source = 'INSTALLDIR'; Target = 'cmd.exe /c exit 5'; Timing = 'Deferred'; Position = 'After'; Anchor = 'InstallFiles'; Condition = 'NOT Installed' } })[-1]

Write-Host 'A clean computer'
$code = Msi "/i `"$one`""
Check "installs ($code)" { $code -eq 0 }
if ($code) { Show-Links }
Check 'the junction leads to a folder that was made' { Leads "$app\Data" 'Junction' "$data\Op Links" }
Check 'a file of the package went through it' { Test-Path "$data\Op Links\through.txt" }
Check 'the link to a share' { Leads "$app\Share" 'SymbolicLink' '\\localhost\C$\Windows' }
Check 'the relative link' { (Leads "$app\Near" 'SymbolicLink' '.\Data') -and (Test-Path "$app\Near\through.txt") }
Check 'the link to a file' { (Leads "$app\settings.xml" 'SymbolicLink' "$app\oplink.exe") -and (Get-FileHash "$app\settings.xml").Hash -eq (Get-FileHash "$app\oplink.exe").Hash }
Check 'the junction in another folder' { Leads "$shared\Redirected" 'Junction' $app }
Check 'the junction in the real System32' { Leads "$env:WINDIR\System32\OpLink" 'Junction' "$data\System" }

Write-Host 'Repair'
(Get-Item "$app\Data" -Force).Delete()
'kept' | Set-Content "$data\Op Links\user.txt"
$code = Msi "/fa `"$one`""
Check "repairs ($code)" { $code -eq 0 }
Check 'the junction is back' { Leads "$app\Data" 'Junction' "$data\Op Links" }
Check "the user's file is still there" { (Get-Content "$app\Data\user.txt") -eq 'kept' }

Write-Host 'Upgrade to a version that leads somewhere else'
$code = Msi "/i `"$two`""
Check "upgrades ($code)" { $code -eq 0 }
if ($code) { Show-Links }
Check 'the junction leads to the new folder' { Leads "$app\Data" 'Junction' "$data\Second" }
Check "the user's file in the old folder stayed" { Test-Path "$data\Op Links\user.txt" }
Check 'the link that the new version no longer has is gone' { Gone "$app\settings.xml" }

Write-Host 'Uninstall'
'kept' | Set-Content "$data\Second\user.txt"
$code = Msi "/x `"$two`""
Check "uninstalls ($code)" { $code -eq 0 }
Check 'all links are gone' { (Gone "$app\Data") -and (Gone "$app\Share") -and (Gone "$app\Near") -and (Gone "$shared\Redirected") -and (Gone "$env:WINDIR\System32\OpLink") }
Check 'the folders of the package are gone' { (Gone $app) -and (Gone $shared) }
Check 'what the links led to is still there' { (Test-Path "$data\Second\user.txt") -and (Test-Path "$env:WINDIR\explorer.exe") }
Check 'except the files of the package' { Gone "$data\Second\through.txt" }
if (-not (Gone $app)) { Get-ChildItem $app -Recurse -Force | Out-Host; Show-Links }

Write-Host 'Another folder, chosen during the installation'
Clear-All
$code = Msi "/i `"$one`" INSTALLDIR=$home2 DATAROOT=$data\Custom"
Check "installs ($code)" { $code -eq 0 }
Check 'the links are in that folder' { (Leads "$home2\Data" 'Junction' "$data\Custom\Op Links") -and (Leads "$home2\settings.xml" 'SymbolicLink' "$home2\oplink.exe") -and (Leads "$shared\Redirected" 'Junction' $home2) }
$code = Msi "/x `"$one`""
Check "an uninstall that does not know the folder finds them ($code)" { $code -eq 0 -and (Gone "$home2\Data") -and (Gone "$home2\settings.xml") -and (Gone $home2) }
if (-not (Gone $home2)) { Show-Links }

Write-Host 'Something is there already'
Clear-All
New-Item -ItemType Directory "$app\Data", "$data\Old" | Out-Null
'mine' | Set-Content "$app\Data\mine.txt"
$code = Msi "/i `"$one`""
Check "a folder with files stops it ($code)" { $code -eq 1603 -and (Select-String $log -Pattern 'folder with files in it' -Quiet) }
Check 'and the files stay' { (Get-Content "$app\Data\mine.txt") -eq 'mine' }
Check 'and nothing else is left behind' { (Gone "$app\oplink.exe") -and (Gone "$app\settings.xml") -and (Gone "$app\Near") -and (Gone "$shared\Redirected") }
$code = Msi "/i `"$keep`""
Check "it goes on when that is allowed ($code)" { $code -eq 0 -and (Get-Content "$app\Data\mine.txt") -eq 'mine' -and (Gone "$data\Op Links\through.txt") -and (Leads "$app\Near" 'SymbolicLink' '.\Data') }
$code = Msi "/x `"$keep`""
Check "the uninstall leaves the folder and the link that should stay ($code)" { $code -eq 0 -and (Get-Content "$app\Data\mine.txt") -eq 'mine' -and (Leads "$app\Near" 'SymbolicLink' '.\Data') }
Clear-All
New-Item -ItemType Directory "$app\Data\Empty", "$data\Old" | Out-Null
'old' | Set-Content "$data\Old\old.txt"
New-Item -ItemType Junction -Path "$shared\Redirected" -Target "$data\Old" -Force | Out-Null
$code = Msi "/i `"$one`""
Check "empty folders and older links are replaced ($code)" { $code -eq 0 -and (Leads "$app\Data" 'Junction' "$data\Op Links") -and (Leads "$shared\Redirected" 'Junction' $app) }
Check 'and what the older link led to is still there' { (Get-Content "$data\Old\old.txt") -eq 'old' }
Msi "/x `"$one`"" | Out-Null

Write-Host 'An installation that fails later'
Clear-All
New-Item -ItemType Directory "$data\Old" | Out-Null
'old' | Set-Content "$data\Old\old.txt"
New-Item -ItemType Junction -Path "$shared\Redirected" -Target "$data\Old" -Force | Out-Null
$code = Msi "/i `"$broken`""
Check "fails ($code)" { $code -eq 1603 }
Check 'after the links were made' { Select-String $log -Pattern 'Links: .* leads to' -Quiet }
Check 'the older link is back' { (Leads "$shared\Redirected" 'Junction' "$data\Old") -and (Get-Content "$shared\Redirected\old.txt") -eq 'old' }
Check 'the new links are gone' { (Gone "$app\Data") -and (Gone "$app\settings.xml") -and (Gone "$env:WINDIR\System32\OpLink") }
if (-not (Gone $app)) { Get-ChildItem $app -Recurse -Force | Out-Host; Show-Links }

Clear-All
Set-Location C:\
if ($failures) { throw "$failures checks failed." }
Write-Host 'Everything worked.'
