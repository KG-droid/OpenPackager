# Makes the real app fail in every way a page can, and checks that it stays open or says goodbye properly.
param([Parameter(Mandatory)] [string] $Probe)
$ErrorActionPreference = 'Stop'
# Build machines have no graphics card.
$env:OPENPACKAGER_SOFTWARE_RENDERING = '1'
$failed = 0
foreach ($mode in 'survive', 'start', 'thread', 'hopeless') {
    Write-Host "`n$mode"
    $output = New-TemporaryFile; $errors = New-TemporaryFile
    $process = Start-Process $Probe $mode -PassThru -NoNewWindow -RedirectStandardOutput $output -RedirectStandardError $errors
    $null = $process.Handle
    if (-not $process.WaitForExit(180000)) { $process.Kill(); Write-Host '  FAIL  it did not end'; $failed++ }
    elseif ($process.ExitCode -ne 0) { Write-Host "  FAIL  exit code $($process.ExitCode)"; $failed++ }
    Get-Content $output, $errors | Out-Host
}
if ($failed) { throw "$failed part(s) failed." }
