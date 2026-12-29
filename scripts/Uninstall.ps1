# Run in Windows PowerShell or PowerShell as an administrator to remove the recorder.
# Diagnostics already saved in C:\ProgramData\GameDisplayRecorder are retained.
$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
if (!([Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))) { throw 'Open PowerShell as Administrator.' }
$exe = 'C:\Program Files\GameDisplayRecorder\GameDisplayRecorder.exe'
$wer = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\dwm.exe'
$jobs = @(Get-ScheduledTask -TaskPath '\' | Where-Object TaskName -In 'GameDisplayRecorder', 'GameDisplayRecorder-Games')
foreach ($job in $jobs) {
    if (@($job.Actions).Count -ne 1 -or $job.Actions[0].Execute -ne $exe -or $job.Actions[0].Arguments -notin 'machine', 'games') { throw 'Task changed. Check manually.' }
}
if (Get-ScheduledTask -TaskPath '\' -TaskName 'GameDisplayRecorder-HWiNFO' -ErrorAction SilentlyContinue) {
    & (Join-Path $PSScriptRoot 'HWiNFO-Integration.ps1') -Remove
}
foreach ($job in $jobs) {
    Disable-ScheduledTask -TaskName $job.TaskName -TaskPath '\' | Out-Null
    Stop-ScheduledTask -TaskName $job.TaskName -TaskPath '\'
    Unregister-ScheduledTask -TaskName $job.TaskName -TaskPath '\' -Confirm:$false
}
if (Test-Path -LiteralPath $wer) {
    $k = Get-Item -LiteralPath $wer
    if ($k.GetValue('DumpFolder') -eq 'C:\ProgramData\GameDisplayRecorder\Dumps' -and $k.GetValue('DumpCount') -eq 16 -and $k.GetValue('DumpType') -eq 1 -and $k.ValueCount -eq 3 -and $k.SubKeyCount -eq 0) {
        Remove-Item -LiteralPath $wer
    }
    else { Write-Warning 'DWM configuration was modified after installation. Kept it unchanged.' }
}
Start-Sleep -Seconds 2
if (Test-Path -LiteralPath $exe) {
    $dir = Get-Item -LiteralPath 'C:\Program Files\GameDisplayRecorder'
    if (($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or ((Get-Item -LiteralPath $exe).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected link. Check manually.' }
    $expected = if (Test-Path -LiteralPath "$exe.sha256" -PathType Leaf) {
        (Get-Content -LiteralPath "$exe.sha256" -TotalCount 1).Trim()
    }
    if ($expected -match '^[A-F0-9]{64}$' -and (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash -eq $expected) {
        Remove-Item -LiteralPath "$exe.sha256"
        Remove-Item -LiteralPath $exe
        if (!(Get-ChildItem -LiteralPath $dir.FullName -Force)) { Remove-Item -LiteralPath $dir.FullName }
    }
    else { Write-Warning 'Executable has changed or was rebuilt. Kept it unchanged.' }
}
'Autostart removed. Existing log files and dumps retained.'
