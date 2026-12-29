# Read the last complete rows without starting any process or changing settings.
$ErrorActionPreference = 'Stop'
$root = 'C:\ProgramData\GameDisplayRecorder'
Get-ScheduledTask -TaskPath '\' |
    Where-Object { $_.TaskName -in 'GameDisplayRecorder', 'GameDisplayRecorder-Games', 'GameDisplayRecorder-HWiNFO' } |
    Select-Object TaskName, State | Format-Table -AutoSize

function Get-RecorderSample([string] $Folder, [string] $Kind) {
    $file = Get-ChildItem -LiteralPath (Join-Path $root $Folder) -File -Filter "gdr-$Kind-*.csv" |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if (!$file) { return }
    $header = Get-Content -LiteralPath $file.FullName -Encoding UTF8 -TotalCount 1
    $row = Get-Content -LiteralPath $file.FullName -Encoding UTF8 -Tail 1
    if ($row -and $row -ne $header) {
        @($header, $row) | ConvertFrom-Csv -Delimiter ';'
    }
}

if (!(Test-Path -LiteralPath $root)) { throw 'No log folder. Install the recorder first.' }
$sample = Get-RecorderSample -Folder Logs -Kind metrics
if ($sample) {
    $age = [DateTimeOffset]::Now - [DateTimeOffset]::Parse($sample.local_time)
    if ($age.TotalSeconds -gt 15) { Write-Warning 'No fresh metrics in the last 15 seconds.' }
    $sample | Format-List local_time, game, gpu_quality, nvml_rc, nvml_age_ms, pnp_summary, pnp_age_ms,
        gpu_pct, gpu_C, board_W, limit_W, fast_quality, sampled_peak_W, pcie_gen, pcie_lanes, replays
} else { Write-Warning 'No system samples yet.' }

Get-RecorderSample -Folder Logs -Kind nodes |
    Format-List local_time, rtx_state, rtx_problem, rtx_ntstatus, audio_state, root_state, intel_state
Get-RecorderSample -Folder Games -Kind hwinfo |
    Format-List local_time, status, valid, gpu_sensors, cpu_package_C, cpu_package_throttle, gpu_hotspot_C, vram_junction_C
