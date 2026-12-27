# Starts a program and gives back its exit code. Start-Process -Wait also waits for everything that the program started. Windows Installer
# restarts Explorer when that had a file open, so that would wait for as long as somebody is signed in.
function Finish([string]$program, [string]$arguments, [string]$log = '', [int]$minutes = 10) {
    $process = Start-Process $program $arguments -PassThru
    # Without this, Windows forgets the exit code.
    $process.Handle | Out-Null
    $ended = $process.WaitForExit($minutes * 60000)
    if ($log -and (Test-Path $log)) {
        Select-String $log -Pattern 'RESTART MANAGER: (?!Session)' | Select-Object -First 6 | ForEach-Object { Write-Host "          $($_.Line.Trim())" }
        if (-not $ended) { Get-Content $log -Tail 25 | Out-Host }
    }
    if ($ended) { return $process.ExitCode }
    Write-Host "  $program $arguments did not end in $minutes minutes"
    Get-CimInstance Win32_Process | Where-Object { $_.ParentProcessId -eq $process.Id -or $_.Name -in 'msiexec.exe', 'explorer.exe' } | Select-Object ProcessId, ParentProcessId, Name, CommandLine | Format-List | Out-Host
    $process.Kill($true)
    -1
}
