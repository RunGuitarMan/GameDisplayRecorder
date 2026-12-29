# Fresh install only. Existing tasks, output data and dump policies are never replaced.
[CmdletBinding(SupportsShouldProcess)]
param()

$ErrorActionPreference = 'Stop'
$root = 'C:\ProgramData\GameDisplayRecorder'
$bin = 'C:\Program Files\GameDisplayRecorder'
$exe = Join-Path $bin 'GameDisplayRecorder.exe'
$here = Join-Path (Split-Path -Parent $PSScriptRoot) 'build'
$systemName = 'GameDisplayRecorder'
$gameName = 'GameDisplayRecorder-Games'
$wer = 'HKLM:\SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps\dwm.exe'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$uid = $identity.User.Value
if (!([Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator))) { throw 'Run in an elevated PowerShell session.' }
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $bin) -or (Get-ScheduledTask -TaskName 'GameDisplayRecorder*' -ErrorAction SilentlyContinue) -or (Test-Path -LiteralPath $wer)) { throw 'Pre-existing installation or DWM policy found. No changes made.' }
if (!(Test-Path -LiteralPath "$here\GameDisplayRecorder.exe" -PathType Leaf)) { throw 'Build first' }

if (!$PSCmdlet.ShouldProcess($bin, 'Install GameDisplayRecorder, scheduled tasks and DWM dump policy')) {
    return
}

# The service and interactive process can only write their own log directories.
function New-RecorderDirectory {
    [CmdletBinding(SupportsShouldProcess)]
    param([string] $Path, [string] $Writer)
    if (!$PSCmdlet.ShouldProcess($Path, 'Create a protected recorder directory')) {
        throw 'Installation cancelled.'
    }
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($id in ('S-1-5-18', 'S-1-5-32-544', 'S-1-5-19', $uid, 'S-1-5-90-0')) {
        $rights = if ($id -in 'S-1-5-18', 'S-1-5-32-544') { 'FullControl' } elseif ($id -eq $writer) { 'Modify' } elseif ($id -eq 'S-1-5-90-0') {
            if ($Path -eq $root) { 'Traverse' } else { continue }
        }
        elseif ($id -eq 'S-1-5-19' -and $Path -in "$root\Games", "$root\Dumps") { continue }
        elseif ($id -eq $uid -and $Path -eq "$root\Dumps") { continue }
        else { 'ReadAndExecute' }
        $inherit = if ($rights -eq 'Traverse') { 'None' } else { 'ContainerInherit,ObjectInherit' }
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($id), $rights, $inherit, 'None', 'Allow'))
    }
    $acl.SetOwner([Security.Principal.SecurityIdentifier]::new('S-1-5-32-544'))
    if (Test-Path -LiteralPath $Path) { throw "Already exists $Path" }
    $info = [IO.DirectoryInfo]::new($Path)
    if ($PSVersionTable.PSVersion.Major -ge 7) { [System.IO.FileSystemAclExtensions]::Create($info, $acl) } else { $info.Create($acl) }
    if ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link' }
}
New-RecorderDirectory -Path $bin -Writer ''
New-RecorderDirectory -Path $root -Writer ''
New-RecorderDirectory -Path "$root\Logs" -Writer 'S-1-5-19'
New-RecorderDirectory -Path "$root\Games" -Writer $uid
New-RecorderDirectory -Path "$root\Dumps" -Writer 'S-1-5-90-0'
Copy-Item -LiteralPath "$here\GameDisplayRecorder.exe" -Destination $exe
if ((Get-FileHash -LiteralPath $exe).Hash -ne (Get-FileHash -LiteralPath "$here\GameDisplayRecorder.exe").Hash) { throw 'File mismatch' }
(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash | Set-Content -LiteralPath "$exe.sha256" -Encoding Ascii

$settingsOptions = @{
    StartWhenAvailable = $true
    MultipleInstances = 'IgnoreNew'
    RestartCount = 5
    RestartInterval = New-TimeSpan -Minutes 1
    ExecutionTimeLimit = [TimeSpan]::Zero
    AllowStartIfOnBatteries = $true
    DontStopIfGoingOnBatteries = $true
}
$settings = New-ScheduledTaskSettingsSet @settingsOptions
$boot = New-ScheduledTaskTrigger -AtStartup
$logon = New-ScheduledTaskTrigger -AtLogOn -User $identity.Name
$service = New-ScheduledTaskPrincipal -UserId 'S-1-5-19' -LogonType ServiceAccount -RunLevel Limited
$user = New-ScheduledTaskPrincipal -UserId $uid -LogonType Interactive -RunLevel Limited
$am = New-ScheduledTaskAction -Execute $exe -Argument 'machine' -WorkingDirectory $bin
$ag = New-ScheduledTaskAction -Execute $exe -Argument 'games' -WorkingDirectory $bin

$machineTask = @{
    TaskName = $systemName
    Principal = $service
    Trigger = @($boot, $logon)
    Action = $am
    Settings = $settings
    Description = 'Local GPU, memory, process and Windows graphics and storage diagnostics.'
}
$gameTask = @{
    TaskName = $gameName
    Principal = $user
    Trigger = $logon
    Action = $ag
    Settings = $settings
    Description = 'Local game errors, graphics settings, sensor readings and display mode.'
}
Register-ScheduledTask @machineTask | Out-Null
Register-ScheduledTask @gameTask | Out-Null

# Keep DWM crash dumps separate from the rolling CSV logs.
New-Item -Path $wer -ErrorAction Stop | Out-Null
New-ItemProperty -LiteralPath $wer -Name DumpFolder -Value "$root\Dumps" -PropertyType ExpandString | Out-Null
New-ItemProperty -LiteralPath $wer -Name DumpCount -Value 16 -PropertyType DWord | Out-Null
New-ItemProperty -LiteralPath $wer -Name DumpType -Value 1 -PropertyType DWord | Out-Null
Start-ScheduledTask -TaskName $systemName
Start-ScheduledTask -TaskName $gameName
Get-ScheduledTask -TaskName 'GameDisplayRecorder*' | Select-Object TaskName, State
Get-ItemProperty -LiteralPath $wer | Format-List DumpFolder, DumpCount, DumpType
