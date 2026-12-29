# Windows PowerShell 5.1 or later. No changes to the recorder or its logs.
# Example   .\Window.ps1 -At '2025-01-15 18:20:00' -Seconds 120
param([datetimeoffset]$At = [datetimeoffset]::Now, [ValidateRange(10, 900)][int]$Seconds = 120)
$ErrorActionPreference = 'Stop'
$root = 'C:\ProgramData\GameDisplayRecorder'
$lo = $At.AddSeconds(-$Seconds).ToLocalTime()
$hi = $At.AddSeconds($Seconds).ToLocalTime()
$days = @($lo.ToString('yyyyMMdd'), $hi.ToString('yyyyMMdd')) | Select-Object -Unique
function Read-RecorderStream([string]$folder, [string]$kind) {
    foreach ($day in $days) {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root $folder) -Filter "gdr-$kind-$day-*.csv" -File) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
            $stream = [IO.File]::Open($file.FullName, 'Open', 'Read', ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
            try {
                $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::UTF8)
                $header = $reader.ReadLine()
                if (!$header) { continue }
                $left = $lo.ToString('yyyy-MM-ddTHH:mm:ss.fff')
                $right = $hi.ToString('yyyy-MM-ddTHH:mm:ss.fff')
                $rows = [Collections.Generic.List[string]]::new()
                $rows.Add($header)
                while ($null -ne ($line = $reader.ReadLine())) {
                    if ($line.Length -lt 30) { continue }
                    $time = $line.Substring(0, 23)
                    if ([string]::CompareOrdinal($time, $left) -ge 0 -and [string]::CompareOrdinal($time, $right) -le 0) { $rows.Add($line) }
                }
                if ($rows.Count -gt 1) { $rows | ConvertFrom-Csv -Delimiter ';' }
            }
            finally { $stream.Dispose() }
        }
    }
}
$metrics = @(Read-RecorderStream Logs metrics | Sort-Object local_time)
$desk = @(Read-RecorderStream Games desktop | Sort-Object local_time)
$hwinfo = @(Read-RecorderStream Games hwinfo | Sort-Object local_time)
$events = @(Read-RecorderStream Logs events | Where-Object { $_.kind -notin 'watching', 'adapter', 'power_watch' })
$game = @(Read-RecorderStream Games games | Where-Object { $_.kind -in 'UE', 'VodkaCrash', 'compositor', 'display', 'display_power', 'error', 'process', 'previous_sample', 'hwinfo', 'driver_boot', 'prior_driver_boot' -or ($_.kind -eq 'Vodka' -and $_.details -match 'signal|settings|game started|Series [XS]|PS5 Pro') })
$flags = @(Read-RecorderStream Logs incidents) + (Read-RecorderStream Games incidents | Where-Object { $_ })
Write-Output ("Interval {0:yyyy-MM-dd HH:mm:ss zzz}  -  {1:yyyy-MM-dd HH:mm:ss zzz}" -f $lo, $hi)
Write-Output ("System samples {0}    Desktop samples {1}" -f $metrics.Count, $desk.Count)
Write-Output ("HWiNFO records {0}    Complete samples {1}" -f $hwinfo.Count, @($hwinfo | Where-Object status -EQ 'ok').Count)
foreach ($set in @('metrics', 'desk', 'hwinfo')) {
    $data = if ($set -eq 'metrics') { $metrics } elseif ($set -eq 'desk') { $desk } else { $hwinfo }
    if ($data) { Write-Output ("{0}   {1} ... {2}" -f $set, $data[0].local_time, $data[-1].local_time) }
}
function Show-RecorderRange($data, $names) {
    foreach ($field in $names) {
        $vals = foreach ($r in $data) {
            $v = $r.$field
            if ($null -ne $v -and $v -match '^-?\d+(\.\d+)?$') { [double]::Parse($v, [cultureinfo]::InvariantCulture) }
        }
        if ($null -eq $vals) { continue }
        $a = $vals | Measure-Object -Minimum -Maximum
        [pscustomobject]@{Field = $field; Min = $a.Minimum; Max = $a.Maximum; Count = $a.Count }
    }
}
$nvGood = @($metrics | Where-Object {
    $maximumAge = if ($_.game) { 1600 } else { 6500 }
    $_.nvml_rc -eq '0' -and (!$_.gpu_quality -or $_.gpu_quality -in @('ok', 'partial')) -and
        [long]$_.nvml_age_ms -lt $maximumAge
})
$hwGood = @($hwinfo | Where-Object {
    $_.status -in @('ok', 'partial') -and (!$_.gpu_sensors -or $_.gpu_sensors -eq 'reported') -and
        [double]$_.gpu_hotspot_C -gt 0 -and [double]$_.vram_junction_C -gt 0
})
$nodes = @(Read-RecorderStream Logs nodes)
$fast = @(Read-RecorderStream Logs fast)
$session = @(Read-RecorderStream Logs sessions)
Write-Output ("Usable NVML samples {0}    Raw polls {1}    PCI snapshots {2}" -f $nvGood.Count, $fast.Count, $nodes.Count)
$nodes | Select-Object local_time, enum_rc, rtx_state, rtx_problem, rtx_ntstatus, audio_state, root_state, intel_state | Format-Table -AutoSize | Out-String -Width 165
$session | Select-Object local_time, event, game, pid, load_delay_ms, loaded_ms, gpu_quality | Format-Table -AutoSize | Out-String -Width 165
$values = @(Show-RecorderRange $metrics (
    'interval_ms', 'nvml_age_ms', 'nvml_rc', 'fast_age_ms', 'game_gpu_dedicated_MiB',
    'game_gpu_shared_MiB', 'dwm_gpu_dedicated_MiB', 'dwm_private_MiB', 'ram_free_MiB', 'commit_free_MiB',
    'dpc_pct', 'interrupt_pct', 'C_age_ms', 'D_age_ms', 'C_queue',
    'D_queue', 'C_read_avg_ms', 'D_read_avg_ms', 'last_write_ms'
))
$values += @(Show-RecorderRange $nvGood (
    'gpu_C', 'gpu_pct', 'board_W', 'thermal_limit', 'power_brake',
    'replays', 'pcie_lanes', 'vram_used_MiB'
))
$fastGood = @($nvGood | Where-Object { !$_.fast_quality -or $_.fast_quality -in @('ok', 'partial') })
$values += @(Show-RecorderRange $fastGood ('sampled_peak_W', 'fast_n', 'fan0_rpm', 'fan1_rpm'))
$values += @(Show-RecorderRange $desk ('display_age_ms', 'dwm_Hz', 'dwm_api_ms', 'game_reader_age_ms'))
$values += @(Show-RecorderRange $hwGood (
    'gpu_hotspot_C', 'gpu_hotspot_delta_C', 'vram_junction_C', 'pcie_12V', 'gpu_12vhpwr_V',
    'gpu_12vhpwr_W'
))
$values += @(Show-RecorderRange $hwinfo (
    'age_ms', 'board_12V', 'cpu_package_C', 'cpu_max_C', 'cpu_package_W',
    'cpu_fan_rpm', 'cpu_package_throttle', 'cpu_throttled_cores', 'cpu_critical', 'mos_C',
    'cpu_p0_C', 'cpu_p1_C', 'cpu_p2_C', 'cpu_p3_C', 'cpu_p4_C',
    'cpu_p5_C', 'cpu_e6_C', 'cpu_e7_C', 'cpu_e8_C', 'cpu_e9_C',
    'cpu_e10_C', 'cpu_e11_C', 'cpu_e12_C', 'cpu_e13_C'
))
$fast | Where-Object { $_.quality -ne 'ok' } |
    Select-Object -First 30 local_time, quality, elapsed_ms, slowest, slowest_ms, field_rc, core_rc, mask_rc, rpm0_rc, rpm1_rc |
    Format-Table -AutoSize | Out-String -Width 165
$values | Format-Table -AutoSize | Out-String -Width 140
$seen = @{}
foreach ($r in (($events + $game + $flags) | Where-Object { $_ } | Sort-Object local_time)) {
    if ($r.record_id) {
        $k = $r.source + '#' + $r.record_id
        if ($seen.ContainsKey($k)) { continue }
        $seen[$k] = $true
    }
    $text = ([string]$r.details -replace '[\x00-\x1f]', ' ')
    if ($text.Length -gt 270) { $text = $text.Substring(0, 270) }
    Write-Output ("{0} {1} {2} {3}  {4}" -f $r.local_time, $r.kind, $r.source, $r.event_id, $text)
}
