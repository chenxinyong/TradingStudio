<#
.SYNOPSIS
Runs a full-market MarketData session with Worker, evidence collector,
web dashboard, periodic summaries, graceful stop, and final reports.

.DESCRIPTION
Designed for Windows Task Scheduler. The script waits until StartAt, starts
the rc.6 Worker with -FullMarket, starts the evidence collector, writes
periodic summaries, requests a graceful stop at StopAt, runs the quality
checker, and writes session-report.md.

.EXAMPLE
.\run-marketdata-session.ps1 -Mode Night `
  -Root C:\MarketData\validation\20261208-night `
  -StartAt 2026-12-08T20:55:00+08:00 `
  -MarketOpenAt 2026-12-08T21:00:00+08:00 `
  -StopAt 2026-12-09T02:35:00+08:00 `
  -QualityStart 2026-12-08T20:55:00+08:00 `
  -QualityEnd 2026-12-09T02:40:00+08:00 `
  -CollectMinutes 345
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Night", "Day")]
    [string]$Mode,

    [Parameter(Mandatory = $true)]
    [string]$Root,

    [Parameter(Mandatory = $true)]
    [string]$StartAt,

    [Parameter(Mandatory = $true)]
    [string]$MarketOpenAt,

    [Parameter(Mandatory = $true)]
    [string]$StopAt,

    [Parameter(Mandatory = $true)]
    [string]$QualityStart,

    [Parameter(Mandatory = $true)]
    [string]$QualityEnd,

    [Parameter(Mandatory = $true)]
    [int]$CollectMinutes,

    [Parameter(Mandatory = $false)]
    [string]$WorkerDirectory =
        "C:\Works\TradingStudio\publish\worker",

    [Parameter(Mandatory = $false)]
    [string]$Repo = "C:\Works\TradingStudio",

    [Parameter(Mandatory = $false)]
    [int]$DashboardPort = 8090,

    [Parameter(Mandatory = $false)]
    [string]$LakeRoot = "C:\MarketData\lake",

    [Parameter(Mandatory = $false)]
    [string]$LakeCliPath = "",

    [Parameter(Mandatory = $false)]
    [switch]$SkipArchive,

    [Parameter(Mandatory = $false)]
    [switch]$AttachExistingWorker,

    [Parameter(Mandatory = $false)]
    [double]$MinHealthUptimePercent = 90.0,

    [Parameter(Mandatory = $false)]
    [int]$MaxReconnects = 20,

    [Parameter(Mandatory = $false)]
    [double]$MaxBarsGapRatio = 0.05,

    [Parameter(Mandatory = $false)]
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$Root = [System.IO.Path]::GetFullPath($Root)
$orchestrationDirectory = Join-Path $Root "orchestration"
$summariesDirectory = Join-Path $Root "summaries"
$evidenceDirectory = Join-Path $Root "evidence"
New-Item -ItemType Directory -Path $orchestrationDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $summariesDirectory -Force | Out-Null

$logPath = Join-Path $orchestrationDirectory "session.log"
$reportPath = Join-Path $Root "session-report.md"
$stopPath = Join-Path $Root "worker.stop"
$pidPath = Join-Path $Root "worker.pid"
$databasePath = Join-Path $Root "data\market.duckdb"
$healthPath = Join-Path $Root "health\worker.json"
$collectorSummary = Join-Path $evidenceDirectory "summary.md"
$qualityReport = Join-Path $Root "quality-report.md"

if ([string]::IsNullOrWhiteSpace($LakeCliPath)) {
    $LakeCliPath = Join-Path $Repo "src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\bin\Release\net11.0\win-x64\TradingStudio.MarketData.Lake.Cli.dll"
}
$startScript = Join-Path $Repo "src\Ops\MarketData\validate\start-local-collection.ps1"
$collectorScript = Join-Path $Repo "src\Ops\MarketData\validate\collect-marketdata-evidence.ps1"
$summaryScript = Join-Path $Repo "src\Ops\MarketData\validate\write-marketdata-summary.ps1"
$checkerScript = Join-Path $Repo "src\Ops\MarketData\validate\check-marketdata.py"
$dashboardScript = "C:\MarketData\validation\webmon\dashboard.py"

function Write-Log {
    param([string]$Message)
    $line = "{0} {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    Add-Content -Path $logPath -Value $line -Encoding UTF8
    Write-Host $line
}

function Wait-Until {
    param([string]$IsoTimestamp)
    $target = [DateTimeOffset]::Parse($IsoTimestamp)
    while ([DateTimeOffset]::Now -lt $target) {
        $remaining = ($target - [DateTimeOffset]::Now).TotalSeconds
        if ($remaining -gt 30) {
            Start-Sleep -Seconds 30
        }
        elseif ($remaining -gt 0) {
            Start-Sleep -Milliseconds ([int]([Math]::Min(
                1000,
                [Math]::Max(100, $remaining * 1000))))
        }
    }
}

function Test-Port {
    param([int]$Port)
    $listener = Get-NetTCPConnection `
        -LocalPort $Port `
        -State Listen `
        -ErrorAction SilentlyContinue
    return $null -ne $listener
}

function Test-Healthy {
    try {
        $response = Invoke-WebRequest `
            -Uri "http://127.0.0.1:5080/health" `
            -UseBasicParsing `
            -TimeoutSec 3
        return $response.StatusCode -eq 200
    }
    catch {
        return $false
    }
}

function Wait-ForHealthy {
    param(
        [DateTimeOffset]$Deadline,
        [System.Diagnostics.Process]$Launcher
    )
    while ([DateTimeOffset]::Now -lt $Deadline) {
        if (Test-Healthy) {
            return $true
        }
        if ($null -ne $Launcher -and $Launcher.HasExited) {
            Write-Log "Worker launcher exited before health became ready."
            return $false
        }
        Start-Sleep -Seconds 5
    }
    return $false
}

function Start-WorkerLauncher {
    param([switch]$AllowExistingDatabase)
    Remove-Item $stopPath -Force -ErrorAction SilentlyContinue
    Remove-Item $pidPath -Force -ErrorAction SilentlyContinue
    $out = Join-Path $orchestrationDirectory (
        "worker-console-" + (Get-Date -Format "HHmmss") + ".log")
    $err = Join-Path $orchestrationDirectory (
        "worker-console-" + (Get-Date -Format "HHmmss") + "-error.log")
    $launcherArgs = @(
        "-NoProfile",
        "-ExecutionPolicy", "Bypass",
        "-File", $startScript,
        "-WorkerDirectory", $WorkerDirectory,
        "-OutputRoot", $Root,
        "-FullMarket"
    )
    if ($AllowExistingDatabase) {
        $launcherArgs += "-AllowExistingDatabase"
    }
    $launcher = Start-Process `
        -FilePath powershell.exe `
        -ArgumentList $launcherArgs `
        -WindowStyle Hidden `
        -RedirectStandardOutput $out `
        -RedirectStandardError $err `
        -PassThru
    Write-Log "Worker launcher pid=$($launcher.Id)"
    return $launcher
}

function Stop-WorkerGracefully {
    $workerPid = 0
    if (Test-Path $pidPath) {
        $workerPid = [int](Get-Content $pidPath -Raw)
    }
    if ($workerPid -le 0) {
        Get-Process TradingStudio.MarketData.Worker -ErrorAction SilentlyContinue |
            ForEach-Object { $workerPid = $_.Id }
    }
    if ($workerPid -le 0) {
        Write-Log "Worker pid not found; creating stop marker only."
        Set-Content -Path $stopPath -Value "stop $(Get-Date -Format o)" -Encoding UTF8
        return
    }

    Write-Log "Requesting graceful stop for pid $workerPid."
    Set-Content -Path $stopPath -Value "stop $(Get-Date -Format o)" -Encoding UTF8
    Wait-Process -Id $workerPid -Timeout 180 -ErrorAction SilentlyContinue
    $remaining = Get-Process -Id $workerPid -ErrorAction SilentlyContinue
    if ($null -ne $remaining) {
        Write-Log "Graceful stop timed out; forcing pid $workerPid."
        Stop-Process -Id $workerPid -Force -ErrorAction SilentlyContinue
    }
    else {
        Write-Log "Worker pid $workerPid exited."
    }
    Remove-Item $stopPath -Force -ErrorAction SilentlyContinue
}

function Start-Dashboard {
    if (Test-Port $DashboardPort) {
        Write-Log "Dashboard already listening on $DashboardPort."
        return
    }
    if (-not (Test-Path $dashboardScript)) {
        Write-Log "Dashboard script not found; skipping dashboard."
        return
    }
    $dashboardOut = Join-Path $orchestrationDirectory "dashboard-console.log"
    $dashboardErr = Join-Path $orchestrationDirectory "dashboard-error.log"
    $dashboard = Start-Process `
        -FilePath python `
        -ArgumentList @(
            "-I",
            $dashboardScript,
            "http://127.0.0.1:5080",
            "$DashboardPort") `
        -WindowStyle Hidden `
        -RedirectStandardOutput $dashboardOut `
        -RedirectStandardError $dashboardErr `
        -PassThru
    Set-Content `
        -Path "C:\MarketData\validation\webmon\dashboard.pid" `
        -Value $dashboard.Id `
        -Encoding ASCII
    Write-Log "Dashboard pid=$($dashboard.Id) http://127.0.0.1:$DashboardPort/"
}

function Start-Collector {
    $collectorOut = Join-Path $orchestrationDirectory "collector-console.log"
    $collectorErr = Join-Path $orchestrationDirectory "collector-error.log"
    $collectorArgs = @(
        "-NoProfile",
        "-ExecutionPolicy", "Bypass",
        "-File", $collectorScript,
        "-BaseUrl", "http://127.0.0.1:5080",
        "-DurationMinutes", "$CollectMinutes",
        "-IntervalSeconds", "15",
        "-OutputDirectory", $evidenceDirectory,
        "-AllowUnreachableAtEnd",
        "-MinHealthUptimePercent", "$MinHealthUptimePercent",
        "-MaxReconnects", "$MaxReconnects"
    )
    $collector = Start-Process `
        -FilePath powershell.exe `
        -ArgumentList $collectorArgs `
        -WindowStyle Hidden `
        -RedirectStandardOutput $collectorOut `
        -RedirectStandardError $collectorErr `
        -PassThru
    Write-Log "Collector pid=$($collector.Id), duration=$CollectMinutes min."
    return $collector
}

function Write-PeriodicSummary {
    $name = "summary-" + (Get-Date -Format "HHmmss") + ".md"
    $path = Join-Path $summariesDirectory $name
    try {
        & $summaryScript `
            -EvidenceDirectory $evidenceDirectory `
            -OutputPath $path | Out-Null
        Write-Log "Periodic summary: $path"
    }
    catch {
        Write-Log "Periodic summary failed: $($_.Exception.Message)"
    }
}

function Get-SummaryResult {
    if (-not (Test-Path $collectorSummary)) {
        return "missing"
    }
    $text = Get-Content $collectorSummary -Raw
    $match = [regex]::Match($text, "(?m)^- Result: (.+)$")
    if ($match.Success) {
        return $match.Groups[1].Value.Trim()
    }
    return "unknown"
}

function Get-QualityValue {
    param([string]$Name)
    if (-not (Test-Path $qualityReport)) {
        return "n/a"
    }
    $text = Get-Content $qualityReport -Raw
    $pattern = "\|\s*" + [regex]::Escape($Name) + "\s*\|\s*([^|]+?)\s*\|"
    $match = [regex]::Match($text, $pattern)
    if ($match.Success) {
        return $match.Groups[1].Value.Trim()
    }
    return "n/a"
}

function Get-QualityResult {
    if (-not (Test-Path $qualityReport)) {
        return "n/a"
    }
    $text = Get-Content $qualityReport -Raw
    $match = [regex]::Match(
        $text,
        "(?ms)^## Result\s*\r?\n+\s*\*\*(PASS|WARN|FAIL)\*\*")
    if ($match.Success) {
        return $match.Groups[1].Value
    }
    return "n/a"
}

function Get-LogCount {
    param([string]$Pattern)
    $logDirectory = Join-Path $Root "logs\marketdata"
    if (-not (Test-Path $logDirectory)) {
        return 0
    }
    $count = 0
    Get-ChildItem $logDirectory -Filter "*.log" -File -ErrorAction SilentlyContinue |
        ForEach-Object {
            # 显式按 UTF-8 读取，避免 Windows PowerShell 5.1 默认按 ANSI 解码导致中文匹配失效。
            $text = [System.IO.File]::ReadAllText($_.FullName, [System.Text.Encoding]::UTF8)
            $count += [regex]::Matches($text, $Pattern).Count
        }
    return $count
}

function Get-EvidenceValue {
    param([string]$Pattern)
    if (-not (Test-Path $collectorSummary)) {
        return $null
    }
    $text = Get-Content $collectorSummary -Raw
    $match = [regex]::Match($text, $Pattern)
    if ($match.Success) {
        return $match.Groups[1].Value.Trim()
    }
    return $null
}

function Write-SessionReport {
    $summaryResult = Get-SummaryResult
    $qualityExit = $script:qualityExitCode
    $qualityResult = Get-QualityResult
    $archiveExit = $script:archiveExitCode
    $health = $null
    if (Test-Path $healthPath) {
        try {
            $health = Get-Content $healthPath -Raw | ConvertFrom-Json
        }
        catch {
            $health = $null
        }
    }
    $warnings = New-Object System.Collections.Generic.List[string]
    $healthUptimeText = Get-EvidenceValue '(?m)^- Health uptime:\s*([0-9.]+)%'
    $healthUptime = if ($null -ne $healthUptimeText) {
        [double]$healthUptimeText
    } else {
        $null
    }
    $reconnectsText = Get-EvidenceValue '(?m)^\|\s*Reconnects\s*\|\s*([0-9]+)\s*\|'
    $reconnects = if ($null -ne $reconnectsText) {
        [int]$reconnectsText
    } else {
        $null
    }
    # 只统计断开行，避免重连完成行对同一次超时重复计数。
    $loginTimeouts = Get-LogCount "已断开.*MD 登录超时"
    [double]$barsTotalValue = 0
    [double]$barsGapValue = 0
    $barsGapRatio = $null
    $barsTotalText = Get-QualityValue "BarsTotal"
    $barsGapText = Get-QualityValue "BarsGap"
    if ([double]::TryParse($barsTotalText, [ref]$barsTotalValue) -and
        [double]::TryParse($barsGapText, [ref]$barsGapValue) -and
        $barsTotalValue -gt 0) {
        $barsGapRatio = $barsGapValue / $barsTotalValue
    }

    if ($summaryResult -eq "WARN") {
        $warnings.Add("Collector evidence result is WARN.")
    }
    if ($summaryResult -eq "FAIL_DATA_LOSS") {
        $warnings.Add("Collector evidence result is FAIL_DATA_LOSS (data loss detected).")
    }
    if ($null -ne $healthUptime -and
        $healthUptime -lt $MinHealthUptimePercent) {
        $warnings.Add((
            "Health uptime {0}% below {1}%." -f
            $healthUptime, $MinHealthUptimePercent))
    }
    if ($null -ne $reconnects -and $reconnects -gt $MaxReconnects) {
        $warnings.Add((
            "Reconnects {0} exceed {1}." -f $reconnects, $MaxReconnects))
    }
    if ($loginTimeouts -gt 0) {
        $warnings.Add(("MD login timeouts: {0}." -f $loginTimeouts))
    }
    if ($null -ne $barsGapRatio -and
        $barsGapRatio -gt $MaxBarsGapRatio) {
        $warnings.Add((
            "BarsGap ratio {0:P2} exceeds {1:P0}." -f
            $barsGapRatio, $MaxBarsGapRatio))
    }

    $archiveOk = ($archiveExit -eq 0) -or $SkipArchive
    $collectorOk = $summaryResult -in @(
        "PASS",
        "PASS_EXPECTED_STOP",
        "WARN"
    )
    $result = "FAIL"
    if ($collectorOk -and $archiveOk) {
        if ($qualityResult -eq "PASS") {
            $result = if ($warnings.Count -gt 0) {
                "PASS_WITH_WARNINGS"
            } else {
                "PASS"
            }
        }
        elseif ($qualityResult -eq "WARN") {
            $result = "PASS_WITH_WARNINGS"
            if ($warnings.Count -eq 0) {
                $warnings.Add("Quality result is WARN.")
            }
        }
    }
    $warningsText = if ($warnings.Count -gt 0) {
        ($warnings | ForEach-Object { "- $_" }) -join "`n"
    } else {
        "- none"
    }
    $healthUptimeDisplay = if ($null -ne $healthUptime) {
        "$healthUptime%"
    } else {
        "n/a"
    }
    $reconnectsDisplay = if ($null -ne $reconnects) {
        "$reconnects"
    } else {
        "n/a"
    }
    $barsGapRatioDisplay = if ($null -ne $barsGapRatio) {
        "{0:P2}" -f $barsGapRatio
    } else {
        "n/a"
    }

    $healthText = "n/a"
    if ($null -ne $health) {
        $healthText = @"
- Desired subscriptions: $($health.desiredSubscriptions)
- Active subscriptions: $($health.activeSubscriptions)
- Receiving instruments: $($health.receivingInstruments)
- Stale instruments: $($health.staleInstruments)
- Missing instruments: $($health.missingInstruments)
- Reconnects: $($health.reconnects)
- Rejected snapshots: $($health.rejectedSnapshots)
- Raw queue depth: $($health.rawQueueDepth)
- Bar queue depth: $($health.barQueueDepth)
- Last bar: $($health.lastBarAt)
"@
    }

    $report = @"
# MarketData Session Report

- Mode: $Mode
- Root: $Root
- Worker: $WorkerDirectory
- StartAt: $StartAt
- StopAt: $StopAt
- Collector result: $summaryResult
- Collector exit: $script:collectorExitCode
- Quality exit: $qualityExit
- Quality result: $qualityResult
- Archive exit: $script:archiveExitCode
- Health uptime: $healthUptimeDisplay
- Reconnects: $reconnectsDisplay
- MD login timeouts: $loginTimeouts
- BarsGap ratio: $barsGapRatioDisplay
- Thresholds: MinHealthUptimePercent=$MinHealthUptimePercent, MaxReconnects=$MaxReconnects, MaxBarsGapRatio=$MaxBarsGapRatio
- Result: $result

## Quality

| Check | Value |
| --- | ---: |
| Events | $(Get-QualityValue "Events") |
| Snapshots | $(Get-QualityValue "Snapshots") |
| Instruments | $(Get-QualityValue "Instruments") |
| MissingQuote | $(Get-QualityValue "MissingQuote") |
| MissingState | $(Get-QualityValue "MissingState") |
| OutOfOrder | $(Get-QualityValue "OutOfOrder") |
| BarsTotal | $(Get-QualityValue "BarsTotal") |
| BarsComplete | $(Get-QualityValue "BarsComplete") |
| BarsGap | $(Get-QualityValue "BarsGap") |

## Warnings

$warningsText

## Worker health snapshot

$healthText

## Log checks

| Pattern | Count |
| --- | ---: |
| Subscription plan | n/a |
| Subscription detail | n/a |
| Contract cache fallback | n/a |
| Reconnect completed | $(Get-LogCount "event=3208") |
| Stop marker | $(Get-LogCount "event=3209") |
| Drain start | n/a |
| Minute bar drain | n/a |
| Raw drain | n/a |

## Artifacts

- Collector summary: $collectorSummary
- Quality report: $qualityReport
- Worker log directory: $(Join-Path $Root "logs\marketdata")
- Orchestration log: $logPath
- Database: $databasePath
"@
    Set-Content -Path $reportPath -Value $report -Encoding UTF8
    Write-Log "Session report: $reportPath (result=$result)"
}

function Resolve-TradingDay {
    param([string]$SessionMode, [string]$SessionStartAt)
    $startDate = ([DateTimeOffset]::Parse($SessionStartAt)).Date
    $calendarDirectory = Join-Path $Repo "src\Data\Reference\calendars"
    if (-not (Test-Path $calendarDirectory)) {
        throw "Trading calendar directory not found: $calendarDirectory"
    }
    $days = @()
    foreach ($calendarFile in Get-ChildItem `
        -Path $calendarDirectory `
        -Filter "*.json" `
        -File) {
        $calendar = [System.IO.File]::ReadAllText(
            $calendarFile.FullName,
            [System.Text.Encoding]::UTF8) | ConvertFrom-Json
        foreach ($tradingDay in @($calendar.tradingDays)) {
            $days += [datetime]::ParseExact(
                [string]$tradingDay,
                "yyyy-MM-dd",
                [System.Globalization.CultureInfo]::InvariantCulture)
        }
    }
    if ($days.Count -eq 0) {
        throw "No trading days found in $calendarDirectory."
    }
    if ($SessionMode -eq "Day") {
        $found = @($days | Where-Object { $_.Date -eq $startDate } | Select-Object -First 1)
    }
    else {
        $found = @($days | Where-Object { $_.Date -gt $startDate } | Sort-Object | Select-Object -First 1)
    }
    if ($found.Count -eq 0) {
        throw "Cannot resolve trading day for $SessionMode session starting $SessionStartAt."
    }
    return $found[0].ToString("yyyy-MM-dd")
}

function Invoke-LiveArchive {
    if ($SkipArchive) {
        Write-Log "Live archive skipped by -SkipArchive."
        return 0
    }
    if (-not (Test-Path $LakeCliPath)) {
        Write-Log "Live archive failed: Lake CLI not found: $LakeCliPath"
        return 1
    }
    try {
        $tradingDay = Resolve-TradingDay $Mode $StartAt
        New-Item -ItemType Directory -Path $LakeRoot -Force | Out-Null
        $archiveStart = ([DateTimeOffset]::Parse($StartAt)).AddMinutes(-5).ToString("O")
        $archiveEnd = ([DateTimeOffset]::Parse($StopAt)).AddMinutes(10).ToString("O")
        $archiveOutput = (& dotnet $LakeCliPath archive-live `
            --database $databasePath `
            --lake $LakeRoot `
            --trading-day $tradingDay `
            --source live `
            --start $archiveStart `
            --end $archiveEnd 2>&1 | Out-String).Trim()
        $archiveExit = $LASTEXITCODE
        Set-Content `
            -Path (Join-Path $orchestrationDirectory "archive-console.log") `
            -Value $archiveOutput `
            -Encoding UTF8
        Write-Log "Live archive tradingDay=$tradingDay exit code=$archiveExit"
        if ($archiveExit -ne 0) {
            Write-Log "Live archive failed: $archiveOutput"
        }
        return $archiveExit
    }
    catch {
        Write-Log "Live archive failed: $($_.Exception.Message)"
        return 1
    }
}

$script:collectorExitCode = $null
$script:qualityExitCode = $null
$script:archiveExitCode = $null
$script:sessionLock = $null
$launcher = $null
$collector = $null
$failure = $null

if (-not $DryRun) {
    $lockPath = Join-Path $orchestrationDirectory "orchestrator.lock"
    try {
        $script:sessionLock = [System.IO.File]::Open(
            $lockPath,
            [System.IO.FileMode]::OpenOrCreate,
            [System.IO.FileAccess]::ReadWrite,
            [System.IO.FileShare]::None)
        $lockText = [System.Text.Encoding]::UTF8.GetBytes(
            "pid=$PID started=$(Get-Date -Format o)")
        $script:sessionLock.SetLength(0)
        $script:sessionLock.Write($lockText, 0, $lockText.Length)
        $script:sessionLock.Flush()
    }
    catch [System.IO.IOException] {
        Write-Log "Another session orchestrator is already running for Root=$Root; exiting."
        exit 0
    }
}

try {
    Write-Log "Session orchestration started: Mode=$Mode Root=$Root"
    Write-Log "StartAt=$StartAt MarketOpenAt=$MarketOpenAt StopAt=$StopAt"
    Write-Log "Worker=$WorkerDirectory FullMarket=true"

    if ($DryRun) {
        Write-Log "DryRun: configuration validated; no Worker started."
        Write-Log (
            "Full-market defaults: MdShards=8, Batch=50, Timeout=60s, " +
            "Stagger=2000ms, LiveDerivedRebuild=false, AutoDiscover=true")
        exit 0
    }

    if (-not (Test-Path (Join-Path $WorkerDirectory "TradingStudio.MarketData.Worker.exe"))) {
        throw "Worker executable not found: $WorkerDirectory"
    }

    Start-Dashboard
    Wait-Until $StartAt

    $start = [DateTimeOffset]::Parse($StartAt)
    $marketOpen = [DateTimeOffset]::Parse($MarketOpenAt)
    if ($AttachExistingWorker) {
        Write-Log "Attaching to existing Worker; skipping Worker start."
        $launcher = $null
        $attachDeadline = [DateTimeOffset]::Now.AddMinutes(15)
        if (-not (Wait-ForHealthy $attachDeadline $null)) {
            throw "Existing Worker did not become healthy by $($attachDeadline.ToString('HH:mm:ss'))."
        }
    }
    else {
        if (Test-Port 5080) {
            throw "Worker port 5080 is already listening; another MarketData Worker may be running."
        }
        $startupDeadline = $marketOpen.AddMinutes(8)
        if ([DateTimeOffset]::Now -gt $startupDeadline) {
            $startupDeadline = [DateTimeOffset]::Now.AddMinutes(10)
        }

        $attempt = 0
        $healthy = $false
        while (-not $healthy) {
            $attempt++
            if ($attempt -gt 1) {
                Write-Log "Worker start retry attempt $attempt."
            }
            if ($attempt -eq 1) {
                $launcher = Start-WorkerLauncher
            }
            else {
                $launcher = Start-WorkerLauncher -AllowExistingDatabase
            }

            if (Wait-ForHealthy $startupDeadline $launcher) {
                $healthy = $true
                break
            }
            if ([DateTimeOffset]::Now -ge $startupDeadline) {
                break
            }

            Write-Log "Worker start attempt $attempt exited before healthy; retrying."
            Get-Process TradingStudio.MarketData.Worker -ErrorAction SilentlyContinue |
                Stop-Process -Force -ErrorAction SilentlyContinue
            if ($null -ne $launcher -and -not $launcher.HasExited) {
                Stop-Process -Id $launcher.Id -Force -ErrorAction SilentlyContinue
            }
            $remaining = ($startupDeadline - [DateTimeOffset]::Now).TotalSeconds
            $retryDelay = [int][Math]::Min(20, [Math]::Max(1, $remaining))
            Start-Sleep -Seconds $retryDelay
        }
        if (-not $healthy) {
            throw "Worker did not become healthy by $($startupDeadline.ToString('HH:mm:ss'))."
        }
    }
    Write-Log "Worker is healthy."

    $collector = Start-Collector
    $nextSummary = [DateTimeOffset]::Now.AddMinutes(30)
    $stopTime = [DateTimeOffset]::Parse($StopAt)

    while ([DateTimeOffset]::Now -lt $stopTime) {
        $remaining = ($stopTime - [DateTimeOffset]::Now).TotalSeconds
        $sleepSeconds = [int][Math]::Min(60, [Math]::Max(1, $remaining))
        Start-Sleep -Seconds $sleepSeconds
        if ([DateTimeOffset]::Now -ge $nextSummary) {
            Write-PeriodicSummary
            $nextSummary = [DateTimeOffset]::Now.AddMinutes(30)
        }
    }

    Stop-WorkerGracefully

    if ($null -ne $collector) {
        if (-not $collector.WaitForExit(900000)) {
            Write-Log "Collector did not exit; stopping it."
            Stop-Process -Id $collector.Id -Force -ErrorAction SilentlyContinue
        }
        $collector.Refresh()
        $script:collectorExitCode = $collector.ExitCode
        $summaryResult = Get-SummaryResult
        if ($summaryResult -eq "PASS" -or
            $summaryResult -eq "PASS_EXPECTED_STOP") {
            $script:collectorExitCode = 0
        }
        elseif ($summaryResult -eq "WARN" -or
                $summaryResult -eq "WARN_NO_TICKS") {
            $script:collectorExitCode = 2
        }
        elseif ($null -eq $script:collectorExitCode) {
            $script:collectorExitCode = 1
        }
        Write-Log (
            "Collector exit code=$script:collectorExitCode " +
            "(summary=$summaryResult)")
    }

    if (Test-Path $databasePath) {
        $qualityOutput = (& python $checkerScript `
            --database $databasePath `
            --start $QualityStart `
            --end $QualityEnd `
            --output $qualityReport 2>&1 | Out-String).Trim()
        $script:qualityExitCode = $LASTEXITCODE
        Set-Content `
            -Path (Join-Path $orchestrationDirectory "quality-console.log") `
            -Value $qualityOutput `
            -Encoding UTF8
        Write-Log (
            "Quality checker exit code=$script:qualityExitCode " +
            "result=$(Get-QualityResult)")
    }
    else {
        Write-Log "Database not found; skipping quality checker."
        $script:qualityExitCode = 1
    }

    $qualityResult = Get-QualityResult
    if ($qualityResult -eq "PASS" -or $qualityResult -eq "WARN") {
        $script:archiveExitCode = Invoke-LiveArchive
    }
    else {
        $script:archiveExitCode = 1
        Write-Log "Live archive skipped because quality result=$qualityResult."
    }

    Write-SessionReport
}
catch {
    $failure = $_
    Write-Log "FAILED: $($_.Exception.Message)"
    try {
        Stop-WorkerGracefully
    }
    catch {
        Write-Log "Cleanup stop failed: $($_.Exception.Message)"
    }
    if ($null -ne $collector -and -not $collector.HasExited) {
        Stop-Process -Id $collector.Id -Force -ErrorAction SilentlyContinue
    }
    Write-SessionReport
}
finally {
    if ($null -ne $launcher -and -not $launcher.HasExited) {
        Write-Log "Launcher still running; waiting briefly."
        $launcher.WaitForExit(30000) | Out-Null
        if (-not $launcher.HasExited) {
            Stop-Process -Id $launcher.Id -Force -ErrorAction SilentlyContinue
        }
    }
    if ($null -ne $script:sessionLock) {
        $script:sessionLock.Dispose()
        $script:sessionLock = $null
    }
    Write-Log "Session orchestration finished."
}

if ($null -ne $failure) {
    exit 1
}
exit 0
