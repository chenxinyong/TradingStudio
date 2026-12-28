<#
.SYNOPSIS
Collects health and metrics evidence from a running MarketData Worker.

.DESCRIPTION
The Worker must already be running. This script does not start, stop, or
reconfigure it. It polls /health and /metrics, stores raw metric snapshots,
appends JSONL samples, detects Worker restarts from process start time or
counter resets, and writes a Markdown summary when it finishes.

Exit codes: 0 PASS, 2 WARN, 1 FAIL.

.EXAMPLE
.\collect-marketdata-evidence.ps1 -DurationMinutes 150 -IntervalSeconds 30 `
  -OutputDirectory C:\MarketData\validation\20261207\evidence\morning

.EXAMPLE
# Use when the Worker is intentionally stopped at the end of the session.
.\collect-marketdata-evidence.ps1 -DurationMinutes 150 -IntervalSeconds 30 `
  -OutputDirectory C:\MarketData\validation\20261207\evidence\session `
  -AllowUnreachableAtEnd
#>
param(
    [Parameter(Mandatory = $false)]
    [string]$BaseUrl = "http://127.0.0.1:5080",

    [Parameter(Mandatory = $false)]
    [int]$DurationMinutes = 120,

    [Parameter(Mandatory = $false)]
    [int]$DurationSeconds = 0,

    [Parameter(Mandatory = $false)]
    [int]$IntervalSeconds = 30,

    [Parameter(Mandatory = $false)]
    [string]$OutputDirectory = "",

    [Parameter(Mandatory = $false)]
    [switch]$AllowUnreachableAtEnd,

    [Parameter(Mandatory = $false)]
    [double]$MinHealthUptimePercent = 90.0,

    [Parameter(Mandatory = $false)]
    [int]$MaxReconnects = 20
)

$ErrorActionPreference = "Stop"
$base = $BaseUrl.TrimEnd("/")
if ($DurationMinutes -le 0) {
    throw "DurationMinutes must be positive."
}
if ($IntervalSeconds -le 0) {
    throw "IntervalSeconds must be positive."
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $PSScriptRoot (
        "..\..\..\..\docs\MarketData\observability\validation\evidence-" +
        (Get-Date -Format "yyyyMMdd-HHmmss"))
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
$metricsDirectory = Join-Path $OutputDirectory "metrics"
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $metricsDirectory -Force | Out-Null

$samplesPath = Join-Path $OutputDirectory "samples.jsonl"
$summaryPath = Join-Path $OutputDirectory "summary.md"
$samples = New-Object System.Collections.Generic.List[object]
$segments = New-Object System.Collections.Generic.List[object]
$segmentStart = $null
$segmentPrevious = $null
$segmentSamples = 0
$startedAt = Get-Date
$duration = if ($DurationSeconds -gt 0) {
    [TimeSpan]::FromSeconds($DurationSeconds)
}
else {
    [TimeSpan]::FromMinutes($DurationMinutes)
}
$deadline = $startedAt.Add($duration)

$metricNames = @(
    "marketdata_ticks_received_total",
    "marketdata_ticks_rejected_total",
    "marketdata_events_received_total",
    "marketdata_reconnects_total",
    "marketdata_raw_written_total",
    "marketdata_raw_dropped_total",
    "marketdata_bars_written_total",
    "marketdata_bars_dropped_total",
    "marketdata_raw_queue_depth",
    "marketdata_bars_queue_depth",
    "marketdata_last_tick_age",
    "marketdata_worker_healthy",
    "marketdata_in_session",
    "marketdata_shards_connected",
    "marketdata_push_connections",
    "marketdata_push_batches_total",
    "marketdata_push_ticks_total",
    "marketdata_push_dropped_total",
    "marketdata_process_start_time",
    "marketdata_ctp_ticks_received_total",
    "marketdata_ctp_ticks_queued_total",
    "marketdata_ctp_ticks_dropped_total",
    "marketdata_ctp_queue_depth",
    "marketdata_ctp_queue_peak",
    "marketdata_raw_queue_peak",
    "marketdata_bars_queue_peak",
    "marketdata_raw_batch_failed_total",
    "marketdata_bars_batch_failed_total",
    "marketdata_hub_dropped_total",
    "marketdata_router_errors_total",
    "marketdata_archive_peak_working_set_bytes"
)

function Get-MetricValue {
    param(
        [string]$MetricsText,
        [string]$Name
    )

    if ([string]::IsNullOrWhiteSpace($MetricsText)) {
        return $null
    }

    $pattern = "^" + [regex]::Escape($Name) +
        "(?:\{[^}]*\})?\s+([0-9.eE+-]+)"
    $sum = 0.0
    $found = $false
    foreach ($line in ($MetricsText -split "`n")) {
        $match = [regex]::Match($line, $pattern)
        if ($match.Success) {
            $sum += [double]$match.Groups[1].Value
            $found = $true
        }
    }

    if ($found) {
        return $sum
    }

    return $null
}

function Get-DeltaValue {
    param($First, $Last)
    if ($null -eq $Last) {
        return 0.0
    }
    # The first sample may only expose process_start_time before counters exist.
    # Treat a missing first counter as a zero baseline.
    if ($null -eq $First) {
        return [double]$Last
    }
    $delta = [double]$Last - [double]$First
    if ($delta -lt 0) {
        return 0.0
    }
    return $delta
}

function Close-Segment {
    param($Start, $End, [int]$Count)
    if ($null -eq $Start -or $null -eq $End) {
        return $null
    }

    $segment = [pscustomobject]@{
        Start = $Start.Time
        End = $End.Time
        Samples = $Count
        Ticks = Get-DeltaValue $Start.Ticks $End.Ticks
        Rejected = Get-DeltaValue $Start.Rejected $End.Rejected
        Reconnects = Get-DeltaValue $Start.Reconnects $End.Reconnects
        RawDropped = Get-DeltaValue $Start.RawDropped $End.RawDropped
        BarsDropped = Get-DeltaValue $Start.BarsDropped $End.BarsDropped
        PushDropped = Get-DeltaValue $Start.PushDropped $End.PushDropped
    }
    $segments.Add($segment)
    return $segment
}

function Get-SegmentSum {
    param([string]$Name)
    $sum = 0.0
    foreach ($segment in $segments) {
        $sum += [double]$segment.$Name
    }
    return $sum
}

function Write-Summary {
    $last = if ($samples.Count -gt 0) {
        $samples[$samples.Count - 1]
    }
    else {
        $null
    }
    $healthy = @($samples | Where-Object { $_.HealthCode -eq 200 }).Count
    $uptime = if ($samples.Count -gt 0) {
        [Math]::Round(100.0 * $healthy / $samples.Count, 1)
    }
    else {
        0
    }

    $totalTicks = Get-SegmentSum "Ticks"
    $totalRejected = Get-SegmentSum "Rejected"
    $totalReconnects = Get-SegmentSum "Reconnects"
    $totalRawDropped = Get-SegmentSum "RawDropped"
    $totalBarsDropped = Get-SegmentSum "BarsDropped"
    $totalPushDropped = Get-SegmentSum "PushDropped"
    $restartCount = if ($segments.Count -gt 0) {
        $segments.Count - 1
    }
    else {
        0
    }
    function Format-TotalDisplay {
        param([string]$Field, $Value)
        $observed = @($samples | Where-Object { $null -ne $_.$Field }).Count
        if ($observed -eq 0) {
            return "missing"
        }
        return [string]$Value
    }
    $ticksDisplay = Format-TotalDisplay "Ticks" $totalTicks
    $rejectedDisplay = Format-TotalDisplay "Rejected" $totalRejected
    $reconnectsDisplay = Format-TotalDisplay "Reconnects" $totalReconnects
    $rawDroppedDisplay = Format-TotalDisplay "RawDropped" $totalRawDropped
    $barsDroppedDisplay = Format-TotalDisplay "BarsDropped" $totalBarsDropped
    $pushDroppedDisplay = Format-TotalDisplay "PushDropped" $totalPushDropped

    $degradedReasons = New-Object System.Collections.Generic.List[string]
    if ($samples.Count -gt 0 -and $healthy -gt 0 -and
        $uptime -lt $MinHealthUptimePercent) {
        $degradedReasons.Add(
            "health uptime $uptime% below $MinHealthUptimePercent%")
    }
    if ($totalReconnects -gt $MaxReconnects) {
        $degradedReasons.Add(
            "reconnects $totalReconnects exceed $MaxReconnects")
    }

    $dataLoss = ($totalRejected -gt 0 -or
        $totalRawDropped -gt 0 -or
        $totalBarsDropped -gt 0 -or
        $totalPushDropped -gt 0)
    $result = "PASS"
    if ($samples.Count -eq 0 -or $healthy -eq 0) {
        $result = "FAIL"
    }
    elseif ($dataLoss) {
        $result = "FAIL_DATA_LOSS"
    }
    elseif ($totalTicks -le 0) {
        $result = "WARN_NO_TICKS"
    }
    elseif ($degradedReasons.Count -gt 0) {
        $result = "WARN"
    }
    elseif ($null -eq $last -or $last.HealthCode -ne 200) {
        if ($AllowUnreachableAtEnd) {
            $result = "PASS_EXPECTED_STOP"
        }
        else {
            $result = "FAIL_UNREACHABLE"
        }
    }

    $segmentRows = New-Object System.Collections.Generic.List[string]
    $segmentIndex = 1
    foreach ($segment in $segments) {
        $segmentRows.Add((
            "| {0} | {1} | {2} | {3} | {4} | {5} | {6} | {7} | {8} | {9} |" -f
            $segmentIndex,
            $segment.Start,
            $segment.End,
            $segment.Samples,
            $segment.Ticks,
            $segment.Rejected,
            $segment.Reconnects,
            $segment.RawDropped,
            $segment.BarsDropped,
            $segment.PushDropped))
        $segmentIndex++
    }

    if ($segmentRows.Count -eq 0) {
        $segmentRows.Add("| - | - | - | - | - | - | - | - | - | - |")
    }

    $availabilityFields = @(
        "Ticks", "Rejected", "Reconnects", "RawWritten", "RawDropped",
        "BarsWritten", "BarsDropped", "PushDropped", "RawQueueDepth",
        "BarsQueueDepth", "ProcessStartTime", "CtpDropped", "CtpQueueDepth",
        "CtpQueuePeak", "RawQueuePeak", "BarsQueuePeak", "RawBatchFailed",
        "BarsBatchFailed", "HubDropped", "RouterErrors", "ArchivePeakWorkingSetBytes"
    )
    $availabilityRows = New-Object System.Collections.Generic.List[string]
    foreach ($field in $availabilityFields) {
        $present = @($samples | Where-Object { $null -ne $_.$field }).Count
        $missing = $samples.Count - $present
        $presentText = if ($present -eq 0) { "missing" } else { [string]$present }
        $missingText = if ($missing -eq 0) { "0" } else { [string]$missing }
        $availabilityRows.Add(("| {0} | {1} | {2} |" -f $field, $presentText, $missingText))
    }
    if ($availabilityRows.Count -eq 0) {
        $availabilityRows.Add("| - | - | - |")
    }

    $summary = @"
# MarketData Evidence Summary

- Base URL: $base
- Started: $($startedAt.ToString("yyyy-MM-dd HH:mm:ss zzz"))
- Finished: $((Get-Date).ToString("yyyy-MM-dd HH:mm:ss zzz"))
- Samples: $($samples.Count)
- Healthy samples: $healthy
- Health uptime: $uptime%
- Segments: $($segments.Count)
- Restarts detected: $restartCount
- Total ticks: $totalTicks
- Degraded checks: $(if ($degradedReasons.Count -gt 0) { $degradedReasons -join "; " } else { "none" })
- Thresholds: MinHealthUptimePercent=$MinHealthUptimePercent, MaxReconnects=$MaxReconnects
- Data loss detected: $dataLoss
- Result: $result

## Totals

| Metric | Delta |
| --- | ---: |
| Ticks | $ticksDisplay |
| Rejected | $rejectedDisplay |
| Reconnects | $reconnectsDisplay |
| RawDropped | $rawDroppedDisplay |
| BarsDropped | $barsDroppedDisplay |
| PushDropped | $pushDroppedDisplay |

## Metric availability

> 0 与缺失分别表示：数值 0 表示指标已出现且计数为零；`missing` 表示采集期间从未观测到该指标（不再按 0 处理）。

| Metric | Present samples | Missing samples |
| --- | ---: | ---: |
$($availabilityRows -join "`n")

## Segments

| # | Start | End | Samples | Ticks | Rejected | Reconnects | RawDropped | BarsDropped | PushDropped |
| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
$($segmentRows -join "`n")

## Notes

- PASS requires healthy samples, increasing ticks, no rejected/dropped deltas,
  health uptime >= MinHealthUptimePercent, and reconnects <= MaxReconnects.
- FAIL_DATA_LOSS means Rejected/RawDropped/BarsDropped/PushDropped > 0; data loss
  is never downgraded to PASS_WITH_WARNINGS.
- WARN_NO_TICKS is expected outside trading sessions or before the first tick.
- A new segment starts when process start time changes or a cumulative counter decreases.
- With -AllowUnreachableAtEnd, a healthy session that ends while the Worker is stopped yields PASS_EXPECTED_STOP.
- Raw metric snapshots are under the metrics/ directory.
- JSONL samples are in samples.jsonl.
"@

    Set-Content -Path $summaryPath -Value $summary -Encoding UTF8
    Write-Host "Evidence summary: $summaryPath"
    Write-Host "Result: $result"
    return $result
}

try {
    Write-Host "Collecting evidence from $base for $($duration.TotalMinutes) minute(s)..."
    while ((Get-Date) -lt $deadline) {
        $timestamp = Get-Date
        $healthStatus = "unreachable"
        $healthCode = 0
        try {
            $healthResponse = Invoke-WebRequest `
                -Uri "$base/health" `
                -UseBasicParsing `
                -TimeoutSec 3
            $healthCode = [int]$healthResponse.StatusCode
            try {
                $healthStatus = ($healthResponse.Content | ConvertFrom-Json).status
            }
            catch {
                $healthStatus = "invalid-json"
            }
        }
        catch {
            if ($null -ne $_.Exception.Response) {
                $healthCode = [int]$_.Exception.Response.StatusCode
            }
            if ($healthCode -eq 503) {
                $healthStatus = "unhealthy-503"
            }
        }

        $metricsText = ""
        try {
            $metricsText = (Invoke-WebRequest `
                -Uri "$base/metrics" `
                -UseBasicParsing `
                -TimeoutSec 3).Content
        }
        catch {
        }

        if (-not [string]::IsNullOrWhiteSpace($metricsText)) {
            $metricsFile = Join-Path $metricsDirectory (
                "metrics-" + $timestamp.ToString("HHmmss") + ".txt")
            Set-Content -Path $metricsFile -Value $metricsText -Encoding UTF8
        }

        $values = @{}
        foreach ($name in $metricNames) {
            $values[$name] = Get-MetricValue $metricsText $name
        }

        $sample = [pscustomobject]@{
            Time = $timestamp.ToString("yyyy-MM-dd HH:mm:ss")
            HealthStatus = $healthStatus
            HealthCode = $healthCode
            Ticks = $values["marketdata_ticks_received_total"]
            Rejected = $values["marketdata_ticks_rejected_total"]
            Reconnects = $values["marketdata_reconnects_total"]
            RawWritten = $values["marketdata_raw_written_total"]
            RawDropped = $values["marketdata_raw_dropped_total"]
            BarsWritten = $values["marketdata_bars_written_total"]
            BarsDropped = $values["marketdata_bars_dropped_total"]
            RawQueueDepth = $values["marketdata_raw_queue_depth"]
            BarsQueueDepth = $values["marketdata_bars_queue_depth"]
            LastTickAge = $values["marketdata_last_tick_age"]
            WorkerHealthy = $values["marketdata_worker_healthy"]
            InSession = $values["marketdata_in_session"]
            ShardsConnected = $values["marketdata_shards_connected"]
            PushConnections = $values["marketdata_push_connections"]
            PushBatches = $values["marketdata_push_batches_total"]
            PushTicks = $values["marketdata_push_ticks_total"]
            PushDropped = $values["marketdata_push_dropped_total"]
            ProcessStartTime = $values["marketdata_process_start_time"]
            CtpReceived = $values["marketdata_ctp_ticks_received_total"]
            CtpQueued = $values["marketdata_ctp_ticks_queued_total"]
            CtpDropped = $values["marketdata_ctp_ticks_dropped_total"]
            CtpQueueDepth = $values["marketdata_ctp_queue_depth"]
            CtpQueuePeak = $values["marketdata_ctp_queue_peak"]
            RawQueuePeak = $values["marketdata_raw_queue_peak"]
            BarsQueuePeak = $values["marketdata_bars_queue_peak"]
            RawBatchFailed = $values["marketdata_raw_batch_failed_total"]
            BarsBatchFailed = $values["marketdata_bars_batch_failed_total"]
            HubDropped = $values["marketdata_hub_dropped_total"]
            RouterErrors = $values["marketdata_router_errors_total"]
            ArchivePeakWorkingSetBytes = $values["marketdata_archive_peak_working_set_bytes"]
        }

        $hasMetrics = $false
        foreach ($name in @(
            "Ticks",
            "Rejected",
            "Reconnects",
            "RawWritten",
            "BarsWritten",
            "RawDropped",
            "BarsDropped",
            "PushDropped",
            "ProcessStartTime"
        )) {
            if ($null -ne $sample.$name) {
                $hasMetrics = $true
                break
            }
        }

        if ($hasMetrics) {
            $restarted = $false
            if ($null -ne $segmentPrevious) {
                if ($null -ne $segmentPrevious.ProcessStartTime -and
                    $null -ne $sample.ProcessStartTime -and
                    $segmentPrevious.ProcessStartTime -ne
                        $sample.ProcessStartTime) {
                    $restarted = $true
                }
                foreach ($name in @(
                    "Ticks",
                    "Rejected",
                    "Reconnects",
                    "RawWritten",
                    "BarsWritten",
                    "RawDropped",
                    "BarsDropped",
                    "PushDropped"
                )) {
                    $previousValue = $segmentPrevious.$name
                    $currentValue = $sample.$name
                    if ($null -ne $previousValue -and
                        $null -ne $currentValue -and
                        $currentValue -lt $previousValue) {
                        $restarted = $true
                        break
                    }
                }
            }

            if ($restarted -and $null -ne $segmentStart) {
                Close-Segment $segmentStart $segmentPrevious $segmentSamples |
                    Out-Null
                $segmentStart = $null
                $segmentSamples = 0
            }
            if ($null -eq $segmentStart) {
                $segmentStart = $sample
                $segmentSamples = 0
            }
            $segmentSamples++
            $segmentPrevious = $sample
            if ($restarted) {
                Write-Host "Detected Worker restart; starting a new evidence segment."
            }
        }

        $samples.Add($sample)
        Add-Content `
            -Path $samplesPath `
            -Value ($sample | ConvertTo-Json -Compress) `
            -Encoding UTF8

        Write-Host ((
            "{0} health={1} ticks={2} rejected={3} rawDropped={4} " +
            "barsDropped={5} lastTickAge={6}") -f
            $sample.Time,
            $sample.HealthStatus,
            $sample.Ticks,
            $sample.Rejected,
            $sample.RawDropped,
            $sample.BarsDropped,
            $sample.LastTickAge)

        $remaining = ($deadline - (Get-Date)).TotalSeconds
        if ($remaining -le 0) {
            break
        }

        Start-Sleep -Seconds ([Math]::Min(
            $IntervalSeconds,
            [Math]::Max(1, [int]$remaining)))
    }
}
finally {
    if ($null -ne $segmentStart -and $null -ne $segmentPrevious) {
        Close-Segment $segmentStart $segmentPrevious $segmentSamples | Out-Null
    }
    $finalResult = Write-Summary
    if ($finalResult -eq "PASS" -or $finalResult -eq "PASS_EXPECTED_STOP") {
        exit 0
    }
    if ($finalResult -eq "WARN" -or $finalResult -eq "WARN_NO_TICKS") {
        exit 2
    }
    exit 1
}
