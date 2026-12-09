<#
.SYNOPSIS
Stops the local Worker, rebuilds minute/derived/day bars, and runs quality checks.

.DESCRIPTION
Intended for use after the 15:00 close. It waits briefly for queues to drain,
requests a graceful stop through the Worker stop file recorded in worker.pid,
falls back to a forced stop only after the timeout, rebuilds the requested
instruments through TradingStudio.MarketData.Rebuild, then runs check-marketdata.py and
writes a final report.

.EXAMPLE
.\finalize-marketdata-day.ps1 `
  -Root C:\MarketData\validation\20261207 `
  -Start 2026-12-07T08:45:00+08:00 `
  -End 2026-12-07T15:10:00+08:00
#>
param(
    [Parameter(Mandatory = $false)]
    [string]$Root = "C:\MarketData\validation\20261207",

    [Parameter(Mandatory = $false)]
    [string]$Start = "2026-12-07T08:45:00+08:00",

    [Parameter(Mandatory = $false)]
    [string]$End = "2026-12-07T15:10:00+08:00",

    [Parameter(Mandatory = $false)]
    [string]$RebuildExe = "C:\Works\TradingStudio\src\Server\Tooling\MarketData\TradingStudio.MarketData.Rebuild\bin\Release\net11.0\win-x64\TradingStudio.MarketData.Rebuild.exe",

    [Parameter(Mandatory = $false)]
    [string]$Checker = "C:\Works\TradingStudio\src\Ops\MarketData\validate\check-marketdata.py",

    [Parameter(Mandatory = $false)]
    [string]$Python = "python",

    [Parameter(Mandatory = $false)]
    [int]$StopTimeoutSeconds = 90,

    [Parameter(Mandatory = $false)]
    [switch]$SkipStop
)

$ErrorActionPreference = "Stop"
$Root = [System.IO.Path]::GetFullPath($Root)
$database = Join-Path $Root "data\market.duckdb"
$pidPath = Join-Path $Root "worker.pid"
$stopPath = Join-Path $Root "worker.stop"
$reportPath = Join-Path $Root "final-report.md"
$dailyPath = Join-Path $Root "daily-bars.md"

if (-not (Test-Path $database)) {
    throw "Database not found: $database"
}
if (-not (Test-Path $RebuildExe)) {
    throw "Rebuild executable not found: $RebuildExe"
}
if (-not (Test-Path $Checker)) {
    throw "Quality checker not found: $Checker"
}

function Get-MetricValue {
    param([string]$MetricsText, [string]$Name)
    if ([string]::IsNullOrWhiteSpace($MetricsText)) {
        return $null
    }
    $pattern = "^" + [regex]::Escape($Name) + "(?:\{[^}]*\})?\s+([0-9.eE+-]+)"
    $sum = 0.0
    $found = $false
    foreach ($line in ($MetricsText -split "`n")) {
        $match = [regex]::Match($line, $pattern)
        if ($match.Success) {
            $sum += [double]$match.Groups[1].Value
            $found = $true
        }
    }
    if ($found) { return $sum }
    return $null
}

function Wait-QueuesDrained {
    for ($attempt = 0; $attempt -lt 24; $attempt++) {
        try {
            $metrics = (Invoke-WebRequest `
                -Uri "http://127.0.0.1:5080/metrics" `
                -UseBasicParsing `
                -TimeoutSec 3).Content
            $raw = Get-MetricValue $metrics "marketdata_raw_queue_depth"
            $bars = Get-MetricValue $metrics "marketdata_bars_queue_depth"
            if ($null -ne $raw -and $null -ne $bars -and
                $raw -le 0 -and $bars -le 0) {
                return "queues drained"
            }
        }
        catch {
        }
        Start-Sleep -Seconds 5
    }
    return "queue drain timeout; stopping anyway"
}

$stopResult = "skipped"
if (-not $SkipStop) {
    $stopResult = "worker pid not found"
    if (Test-Path $pidPath) {
        $workerPid = [int](Get-Content $pidPath -Raw)
        $process = Get-Process -Id $workerPid -ErrorAction SilentlyContinue
        if ($null -ne $process) {
            $stopResult = Wait-QueuesDrained
            Set-Content `
                -Path $stopPath `
                -Value "stop $(Get-Date -Format o)" `
                -Encoding UTF8
            $exited = $process.WaitForExit($StopTimeoutSeconds * 1000)
            if ($exited) {
                Remove-Item $stopPath -Force -ErrorAction SilentlyContinue
                $stopResult = "$stopResult; graceful stop pid $workerPid"
            }
            else {
                Stop-Process -Id $workerPid -Force
                Wait-Process `
                    -Id $workerPid `
                    -Timeout 30 `
                    -ErrorAction SilentlyContinue
                Remove-Item $stopPath -Force -ErrorAction SilentlyContinue
                $stopResult = (
                    "$stopResult; graceful stop timeout " +
                    "($StopTimeoutSeconds s), forced pid $workerPid")
            }
        }
    }
}

$rebuildResults = New-Object System.Collections.Generic.List[object]
$instruments = @(
    @{ Product = "RB"; Symbol = "RB2701"; Expiry = "20270115" },
    @{ Product = "AU"; Symbol = "AU2702"; Expiry = "20270215" }
)
foreach ($instrument in $instruments) {
    $arguments = @(
        "--database", $database,
        "--exchange", "SHFE",
        "--product", $instrument.Product,
        "--symbol", $instrument.Symbol,
        "--expiry", $instrument.Expiry,
        "--start", $Start,
        "--end", $End
    )
    $output = (& $RebuildExe @arguments 2>&1 | Out-String).Trim()
    $code = $LASTEXITCODE
    $rebuildResults.Add([pscustomobject]@{
        Instrument = $instrument.Symbol
        ExitCode = $code
        Output = $output
    })
}

$qualityOutput = (& $Python $Checker `
    --database $database `
    --start $Start `
    --end $End `
    --output (Join-Path $Root "quality-report.md") 2>&1 | Out-String).Trim()
$qualityCode = $LASTEXITCODE

$dailyPython = @'
import duckdb
import sys

connection = duckdb.connect(sys.argv[1], read_only=True)
try:
    rows = connection.execute(
        "SELECT instrument_id, resolution, trading_day, open, high, low, "
        "close, volume, is_complete, has_gap "
        "FROM market_bars_derived "
        "WHERE resolution = 'Day' AND trading_day = ? "
        "ORDER BY instrument_id",
        [sys.argv[2]]).fetchall()
finally:
    connection.close()

print("| InstrumentId | Resolution | TradingDay | Open | High | Low | Close | Volume | Complete | Gap |")
print("| ---: | --- | --- | ---: | ---: | ---: | ---: | ---: | --- | --- |")
for row in rows:
    print("| " + " | ".join(str(value) for value in row) + " |")
'@
$dailyOutput = ($dailyPython | & $Python - $database "20261207" 2>&1 | Out-String).Trim()
Set-Content -Path $dailyPath -Value $dailyOutput -Encoding UTF8

$summaryPath = Join-Path $Root "summaries\1505.md"
$summaryText = ""
if (Test-Path $summaryPath) {
    $summaryText = Get-Content $summaryPath -Raw
}

$rebuildText = ($rebuildResults | ForEach-Object {
    "### $($_.Instrument)`r`n`r`nExitCode: $($_.ExitCode)`r`n`r`n~~~text`r`n$($_.Output)`r`n~~~`r`n"
}) -join "`r`n"

$report = @"
# MarketData 2026-12-07 Final Report

- Generated: $((Get-Date).ToString("yyyy-MM-dd HH:mm:ss zzz"))
- Database: ``$database``
- Range: $Start -> $End
- Worker stop: $stopResult

## 15:05 Summary

$summaryText

## Rebuild

$rebuildText

## Quality Check

Exit code: $qualityCode

~~~text
$qualityOutput
~~~

## Daily Bars

$dailyOutput
"@
Set-Content -Path $reportPath -Value $report -Encoding UTF8

Write-Host "Final report: $reportPath"
Write-Host "Daily bars: $dailyPath"
Write-Host "Quality report: $(Join-Path $Root 'quality-report.md')"
Write-Host "Rebuild exit codes: $(($rebuildResults | ForEach-Object { "$($_.Instrument)=$($_.ExitCode)" }) -join ', ')"
Write-Host "Quality exit code: $qualityCode"
