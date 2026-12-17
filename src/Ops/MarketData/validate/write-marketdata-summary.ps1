<#
.SYNOPSIS
Writes an interim Markdown summary from an evidence directory and a running Worker.

.EXAMPLE
.\write-marketdata-summary.ps1 `
  -EvidenceDirectory C:\MarketData\validation\20261207\evidence\session `
  -OutputPath C:\MarketData\validation\20261207\summaries\0930.md
#>
param(
    [Parameter(Mandatory = $false)]
    [string]$BaseUrl = "http://127.0.0.1:5080",

    [Parameter(Mandatory = $true)]
    [string]$EvidenceDirectory,

    [Parameter(Mandatory = $false)]
    [string]$OutputPath = ""
)

$ErrorActionPreference = "Stop"
$base = $BaseUrl.TrimEnd("/")
$EvidenceDirectory = [System.IO.Path]::GetFullPath($EvidenceDirectory)
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $EvidenceDirectory (
        "summary-" + (Get-Date -Format "HHmmss") + ".md")
}
$OutputPath = [System.IO.Path]::GetFullPath($OutputPath)
$summaryDirectory = Split-Path $OutputPath
if (-not [string]::IsNullOrWhiteSpace($summaryDirectory)) {
    New-Item -ItemType Directory -Path $summaryDirectory -Force | Out-Null
}

function Get-MetricValue {
    param([string]$MetricsText, [string]$Name)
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

$healthStatus = "unreachable"
$healthCode = 0
try {
    $health = Invoke-WebRequest -Uri "$base/health" -UseBasicParsing -TimeoutSec 3
    $healthCode = [int]$health.StatusCode
    try {
        $healthStatus = ($health.Content | ConvertFrom-Json).status
    }
    catch {
        $healthStatus = "invalid-json"
    }
}
catch {
    if ($null -ne $_.Exception.Response) {
        $healthCode = [int]$_.Exception.Response.StatusCode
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

$samplePath = Join-Path $EvidenceDirectory "samples.jsonl"
$first = $null
$last = $null
if (Test-Path $samplePath) {
    $lines = @(Get-Content $samplePath -ErrorAction SilentlyContinue)
    if ($lines.Count -gt 0) {
        $first = $lines[0] | ConvertFrom-Json
        $last = $lines[$lines.Count - 1] | ConvertFrom-Json
    }
}

$metricNames = @(
    "marketdata_ticks_received_total",
    "marketdata_ticks_rejected_total",
    "marketdata_reconnects_total",
    "marketdata_raw_dropped_total",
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
    "marketdata_process_start_time"
)
$values = @{}
foreach ($name in $metricNames) {
    $values[$name] = Get-MetricValue $metricsText $name
}

$ticksDelta = $null
$rejectedDelta = $null
$rawDroppedDelta = $null
$barsDroppedDelta = $null
$reconnectsDelta = $null
if ($null -ne $first -and $null -ne $last) {
    # Counters are absent from the first samples until the first increment;
    # treat that baseline as zero so the session delta is still meaningful.
    $firstTicks = if ($null -eq $first.Ticks) { 0 } else { $first.Ticks }
    $firstRejected = if ($null -eq $first.Rejected) { 0 } else { $first.Rejected }
    $firstRawDropped = if ($null -eq $first.RawDropped) { 0 } else { $first.RawDropped }
    $firstBarsDropped = if ($null -eq $first.BarsDropped) { 0 } else { $first.BarsDropped }
    $firstReconnects = if ($null -eq $first.Reconnects) { 0 } else { $first.Reconnects }
    if ($null -ne $last.Ticks) {
        $ticksDelta = $last.Ticks - $firstTicks
    }
    if ($null -ne $last.Rejected) {
        $rejectedDelta = $last.Rejected - $firstRejected
    }
    if ($null -ne $last.RawDropped) {
        $rawDroppedDelta = $last.RawDropped - $firstRawDropped
    }
    if ($null -ne $last.BarsDropped) {
        $barsDroppedDelta = $last.BarsDropped - $firstBarsDropped
    }
    if ($null -ne $last.Reconnects) {
        $reconnectsDelta = $last.Reconnects - $firstReconnects
    }
}

$lines = @()
$lines += "# MarketData Interim Summary"
$lines += ""
$lines += "- Time: $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss zzz'))"
$lines += "- Base URL: $base"
$lines += "- Health: $healthStatus ($healthCode)"
$lines += "- Evidence: $EvidenceDirectory"
if ($null -ne $first) {
    $lines += "- First sample: $($first.Time)"
}
if ($null -ne $last) {
    $lines += "- Last sample: $($last.Time)"
}
$lines += ""
$lines += "## Current Metrics"
$lines += ""
$lines += "| Metric | Value |"
$lines += "| --- | ---: |"
foreach ($name in $metricNames) {
    $lines += "| $name | $($values[$name]) |"
}
$lines += ""
$lines += "## Session Deltas"
$lines += ""
$lines += "| Metric | Delta |"
$lines += "| --- | ---: |"
$lines += "| Ticks | $ticksDelta |"
$lines += "| Rejected | $rejectedDelta |"
$lines += "| Reconnects | $reconnectsDelta |"
$lines += "| RawDropped | $rawDroppedDelta |"
$lines += "| BarsDropped | $barsDroppedDelta |"
$lines += ""
$lines += "## Quick Checks"
$lines += ""
if ($healthCode -eq 200) {
    $lines += "- Health 200 and ticks increasing."
}
else {
    $lines += "- Health degraded: $healthStatus ($healthCode)."
}
$lines += "- Rejected/raw/bar drops should be zero."
$lines += "- Queue depths should stay bounded."
$lines += "- SignalR push metrics only move when clients are connected."

Set-Content -Path $OutputPath -Value ($lines -join "`r`n") -Encoding UTF8
Write-Host "Summary: $OutputPath"
Write-Host ((
    "health={0} ticksDelta={1} rejectedDelta={2} rawDroppedDelta={3} " +
    "barsDroppedDelta={4} reconnectsDelta={5}") -f
    $healthStatus,
    $ticksDelta,
    $rejectedDelta,
    $rawDroppedDelta,
    $barsDroppedDelta,
    $reconnectsDelta)
