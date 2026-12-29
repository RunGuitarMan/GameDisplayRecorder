# Optional module for this specific MSI Z690-A, 14600K and RTX 4070 Ti.
# With no arguments this script only verifies settings.
[CmdletBinding()]param([switch]$Remove, [switch]$Install)
$ErrorActionPreference = 'Stop'
if ($Install -and $Remove) { throw 'Choose one action' }
$jobName = 'GameDisplayRecorder-HWiNFO'
$hw = 'C:\Program Files\HWiNFO64\HWiNFO64.EXE'
$ini = Join-Path (Split-Path $hw) 'HWiNFO64.INI'
$sens = 'HKCU:\Software\HWiNFO64\Sensors'
$uid = [Security.Principal.WindowsIdentity]::GetCurrent()
$job = Get-ScheduledTask -TaskPath '\' -TaskName $jobName -ErrorAction SilentlyContinue
$map = @(Import-Csv -LiteralPath (Join-Path $PSScriptRoot 'Sensors.csv') -Delimiter ';')
if ($map.Count -ne 43) { throw 'Invalid sensor list' }
$options = @('SensorsOnly=1', 'OpenSensors=1', 'MinimalizeSensors=1', 'MinimalizeMainWnd=1', 'ShowWelcomeAndProgress=0')
$match = 0
for ($j = 0; $j -lt $map.Count; $j++) {
    $x = $map[$j]
    if ([int]$x.index -ne $j -or $x.group -notmatch '^(F0000400_0|F0002A00_0|F7006687_0|E0002000_20)$' -or $x.field -notmatch '^(Temp|Volt|Fan|Other|Power)[0-9]+$') { throw 'Sensor definition mismatch' }
    $k = Get-Item -LiteralPath "$sens\$($x.group)\$($x.field)" -ErrorAction SilentlyContinue
    if ($k -and $k.GetValue('VSBidx', -1) -eq $j -and $k.GetValue('InVSB', 0) -eq 1) { $match++ }
}
if (!$Remove -and !$Install) {
    [pscustomobject]@{Matched = $match; Task = $job.State; Executable = $job.Actions.Execute }
    return
}
if (!([Security.Principal.WindowsPrincipal]::new($uid).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))) { throw 'Open Windows PowerShell as Administrator.' }
if ($job -and (@($job.Actions).Count -ne 1 -or $job.Actions[0].Execute -ne $hw -or $job.Actions[0].Arguments -or $job.Description -notlike 'HWiNFO64 sensors in the tray for GameDisplayRecorder.*')) { throw 'HWiNFO task modified, check manually.' }
if ($Remove -and !$job) { return }
if ($Install -and $job) { throw 'Already installed' }
foreach ($p in @($ini, (Split-Path $hw), $hw)) {
    if ((Test-Path -LiteralPath $p) -and ((Get-Item -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected link' }
}
if ($Remove) {
    if ($job.State -eq 'Running') {
        $procs = @(Get-Process HWiNFO64 -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $hw -and $_.SessionId -eq (Get-Process -Id $PID).SessionId })
        if ($procs.Count -eq 1) {
            & "$env:windir\system32\taskkill.exe" /pid $procs[0].Id | Out-Null
            $null = $procs[0].WaitForExit(6000)
        }
    }
    if (Get-Process HWiNFO64 -ErrorAction SilentlyContinue) { throw 'Please close HWiNFO normally and repeat to preserve your settings.' }
    Unregister-ScheduledTask -TaskPath '\' -TaskName $jobName -Confirm:$false
    if ($match -eq 43) {
        $reports = @(Get-ChildItem -LiteralPath $sens -Recurse | Where-Object { $_.GetValue('InVSB', 0) -eq 1 })
        foreach ($x in $map) {
            $sub = "$sens\$($x.group)\$($x.field)"
            Remove-ItemProperty -LiteralPath $sub -Name 'VSBidx', 'InVSB'
        }
        if ($reports.Count -eq 43 -and (Get-Item $sens).GetValue('EnableVSB', 0) -eq 1) { Remove-ItemProperty -LiteralPath $sens -Name EnableVSB }
    }
    else { Write-Warning 'Sensor assignments changed, preserved user settings.' }
    if (Test-Path -LiteralPath $ini) {
        $bytes = [IO.File]::ReadAllBytes($ini)
        $single = [Text.Encoding]::GetEncoding(28591)
        $txt = $single.GetString($bytes)
        foreach ($entry in $options) { $txt = [regex]::Replace($txt, '(?m)^' + [regex]::Escape($entry) + '\r?\n', '') }
        [IO.File]::WriteAllBytes($ini, $single.GetBytes($txt))
    }
    'HWiNFO recorder integration removed. HWiNFO application retained.'
    return
}
if (Get-Process HWiNFO64 -ErrorAction SilentlyContinue) { throw 'Close HWiNFO before installation' }
if (!(Test-Path -LiteralPath $ini) -or !(Test-Path -LiteralPath $sens)) { throw 'Initialize HWiNFO on this PC before use' }
if ((Get-Item $sens).GetValueNames() -contains 'EnableVSB' -or $match -or @(Get-ChildItem $sens -Recurse | Where-Object { $_.GetValueNames() -contains 'InVSB' -or $_.GetValueNames() -contains 'VSBidx' }).Count) { throw 'Existing Gadget configuration left alone' }
$iniText = [IO.File]::ReadAllText($ini)
if ($iniText -notmatch '^\[Settings\]' -or $iniText -match '(?m)^(SensorsOnly|OpenSensors|MinimalizeSensors|MinimalizeMainWnd|ShowWelcomeAndProgress)=' -or $iniText -match '[^\u0000-\u007f]' -or ([regex]::Matches($iniText, '(?m)^\[')).Count -ne 1) { throw 'Unexpected settings file, check manually' }
$signature = Get-AuthenticodeSignature -FilePath $hw
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN="REALiX, s.r.o."') { throw 'Cannot validate HWiNFO publisher' }
foreach ($x in $map) {
    $group = "$sens\$($x.group)"
    $sub = "$group\$($x.field)"
    foreach ($path in $group, $sub) { if (!(Test-Path -LiteralPath $path)) { New-Item -Path $path | Out-Null } }
    New-ItemProperty -LiteralPath $sub -Name 'VSBidx' -PropertyType DWord -Value ([int]$x.index) | Out-Null
    New-ItemProperty -LiteralPath $sub -Name 'InVSB' -PropertyType DWord -Value 1 | Out-Null
}
New-ItemProperty -LiteralPath $sens -Name 'EnableVSB' -PropertyType DWord -Value 1 | Out-Null
if (!(Test-Path -LiteralPath 'HKCU:\Software\HWiNFO64\VSB')) { New-Item -Path 'HKCU:\Software\HWiNFO64\VSB' | Out-Null }
[IO.File]::WriteAllText($ini, ($iniText.TrimEnd() + "`r`n" + ($options -join "`r`n") + "`r`n"), [Text.Encoding]::ASCII)
$identity = $uid
$setting = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $identity.Name
$who = New-ScheduledTaskPrincipal -UserId $identity.User.Value -LogonType Interactive -RunLevel Highest
$act = New-ScheduledTaskAction -Execute $hw -WorkingDirectory (Split-Path $hw)
Register-ScheduledTask -TaskName $jobName -TaskPath '\' -Principal $who -Settings $setting -Action $act -Trigger $trigger -Description 'HWiNFO64 sensors in the tray for GameDisplayRecorder. Local Gadget output, 43 readings.' | Out-Null
Start-ScheduledTask -TaskName $jobName -TaskPath '\'
