<#
.SYNOPSIS
按交易日历判断并执行一次夜盘或日盘 MarketData 采集，由 Windows 计划任务调用。

.DESCRIPTION
- Day：仅当当天是交易日时执行，输出目录为 <RootBase>\yyyyMMdd-day。
- Night：仅当当天（或凌晨补跑时的前一天）是交易日且夜盘未休市时执行，
  下一交易日为 trading day，输出目录为 <RootBase>\yyyyMMdd-night（开始日期）。
- 调用 run-marketdata-session.ps1 完成 Worker 启动、质量检查、实时归档与报告。
- 所有判断和结果写入 <LogRoot>\scheduler-yyyyMMdd.log。

.EXAMPLE
.\run-scheduled-session.ps1 -Mode Day -DryRun -AsOf 2026-12-21T08:40:00+08:00
.\run-scheduled-session.ps1 -Mode Night -DryRun -AsOf 2026-12-21T20:40:00+08:00
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Day", "Night")]
    [string]$Mode,

    [Parameter(Mandatory = $false)]
    [string]$Repo = "C:\Works\TradingStudio",

    [Parameter(Mandatory = $false)]
    [string]$RootBase = "C:\MarketData\validation",

    [Parameter(Mandatory = $false)]
    [string]$WorkerDirectory = "C:\Works\TradingStudio\publish\worker",

    [Parameter(Mandatory = $false)]
    [string]$LakeRoot = "C:\MarketData\lake",

    [Parameter(Mandatory = $false)]
    [string]$LakeCliPath = "C:\Works\TradingStudio\src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\bin\Release\net11.0\win-x64\TradingStudio.MarketData.Lake.Cli.dll",

    [Parameter(Mandatory = $false)]
    [string]$LogRoot = "C:\MarketData\scheduler\logs",

    [Parameter(Mandatory = $false)]
    [string]$AsOf = "",

    [Parameter(Mandatory = $false)]
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$chinaOffset = [TimeSpan]::FromHours(8)
$now = if ([string]::IsNullOrWhiteSpace($AsOf)) {
    [DateTimeOffset]::UtcNow.ToOffset($chinaOffset)
}
else {
    [DateTimeOffset]::Parse($AsOf).ToOffset($chinaOffset)
}
$today = $now.Date
$logDirectory = $LogRoot
New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
$logPath = Join-Path $logDirectory (
    "scheduler-" + $now.ToString("yyyyMMdd") + ".log")

function Write-Log {
    param([string]$Message)
    $line = "{0} {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
    Add-Content -Path $logPath -Value $line -Encoding UTF8
    Write-Host $line
}

function Get-ChinaTime {
    param(
        [datetime]$Date,
        [int]$Hour,
        [int]$Minute
    )
    $unspecified = [datetime]::new(
        $Date.Year,
        $Date.Month,
        $Date.Day,
        $Hour,
        $Minute,
        0,
        [DateTimeKind]::Unspecified)
    return [DateTimeOffset]::new($unspecified, $chinaOffset)
}

function Format-Time {
    param([DateTimeOffset]$Value)
    return $Value.ToString(
        "yyyy-MM-dd'T'HH:mm:sszzz",
        [System.Globalization.CultureInfo]::InvariantCulture)
}

try {
    $calendarDirectory = Join-Path $Repo "src\Data\Reference\calendars"
    if (-not (Test-Path $calendarDirectory)) {
        throw "Trading calendar directory not found: $calendarDirectory"
    }

    $tradingDays = New-Object 'System.Collections.Generic.HashSet[string]'
    $nightClosed = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($calendarFile in Get-ChildItem `
        -Path $calendarDirectory `
        -Filter "*.json" `
        -File) {
        $calendar = [System.IO.File]::ReadAllText(
            $calendarFile.FullName,
            [System.Text.Encoding]::UTF8) | ConvertFrom-Json
        foreach ($tradingDay in @($calendar.tradingDays)) {
            if ($null -ne $tradingDay) {
                [void]$tradingDays.Add([string]$tradingDay)
            }
        }
        foreach ($closedDay in @($calendar.nightSessionClosed)) {
            if ($null -ne $closedDay) {
                [void]$nightClosed.Add([string]$closedDay)
            }
        }
    }
    if ($tradingDays.Count -eq 0) {
        throw "No trading days found in $calendarDirectory"
    }

    $sortedDays = @($tradingDays | Sort-Object)
    $sessionDate = $null
    $tradingDay = $null
    $startAt = $null
    $marketOpenAt = $null
    $stopAt = $null
    $qualityStart = $null
    $qualityEnd = $null

    if ($Mode -eq "Day") {
        $sessionDate = $today
        $sessionDateText = $sessionDate.ToString("yyyy-MM-dd")
        if ($sessionDateText -lt $sortedDays[0] -or
            $sessionDateText -gt $sortedDays[-1]) {
            Write-Log (
                ("error Mode=Day asOf={0}: {1} is outside trading calendar " +
                 "coverage [{2}..{3}]; add the missing calendar file.") -f
                (Format-Time $now),
                $sessionDateText,
                $sortedDays[0],
                $sortedDays[-1])
            exit 1
        }
        if (-not $tradingDays.Contains($sessionDateText)) {
            Write-Log (
                "skip Mode=Day asOf={0}: {1} is not a trading day." -f
                (Format-Time $now), $sessionDateText)
            exit 0
        }
        $tradingDay = $sessionDateText
        $startAt = Get-ChinaTime $sessionDate 8 45
        $marketOpenAt = Get-ChinaTime $sessionDate 9 0
        $stopAt = Get-ChinaTime $sessionDate 15 16
        $qualityStart = Get-ChinaTime $sessionDate 8 40
        $qualityEnd = Get-ChinaTime $sessionDate 15 20
    }
    else {
        # 计划任务在 20:40 触发；若凌晨补跑（00:00-11:59），归属前一晚的夜盘。
        $eveningDate = if ($now.Hour -lt 12) {
            $today.AddDays(-1)
        }
        else {
            $today
        }
        $eveningText = $eveningDate.ToString("yyyy-MM-dd")
        if ($eveningText -lt $sortedDays[0] -or
            $eveningText -gt $sortedDays[-1]) {
            Write-Log (
                ("error Mode=Night asOf={0}: {1} is outside trading calendar " +
                 "coverage [{2}..{3}]; add the missing calendar file.") -f
                (Format-Time $now),
                $eveningText,
                $sortedDays[0],
                $sortedDays[-1])
            exit 1
        }
        if (-not $tradingDays.Contains($eveningText)) {
            Write-Log (
                "skip Mode=Night asOf={0}: {1} is not a trading day." -f
                (Format-Time $now), $eveningText)
            exit 0
        }
        if ($nightClosed.Contains($eveningText)) {
            Write-Log (
                "skip Mode=Night asOf={0}: night session closed on {1}." -f
                (Format-Time $now), $eveningText)
            exit 0
        }
        $nextTradingDay = $null
        foreach ($candidate in $sortedDays) {
            if ([string]::CompareOrdinal($candidate, $eveningText) -gt 0) {
                $nextTradingDay = $candidate
                break
            }
        }
        if ($null -eq $nextTradingDay) {
            Write-Log (
                ("error Mode=Night asOf={0}: no next trading day after {1} " +
                 "(trading calendar is not extended yet).") -f
                (Format-Time $now), $eveningText)
            exit 1
        }
        $sessionDate = $eveningDate
        $tradingDay = $nextTradingDay
        $startAt = Get-ChinaTime $eveningDate 20 45
        $marketOpenAt = Get-ChinaTime $eveningDate 21 0
        $stopAt = Get-ChinaTime $eveningDate.AddDays(1) 2 35
        $qualityStart = Get-ChinaTime $eveningDate 20 45
        $qualityEnd = Get-ChinaTime $eveningDate.AddDays(1) 2 40
    }

    if ($now -ge $stopAt) {
        Write-Log (
            "skip Mode={0} asOf={1}: session window already ended at {2}." -f
            $Mode, (Format-Time $now), (Format-Time $stopAt))
        exit 0
    }

    $collectMinutes = [int][Math]::Round(($stopAt - $startAt).TotalMinutes)
    $root = Join-Path $RootBase (
        $sessionDate.ToString("yyyyMMdd") + "-" + $Mode.ToLowerInvariant())
    $runner = Join-Path $Repo "src\Ops\MarketData\validate\run-marketdata-session.ps1"
    if (-not (Test-Path $runner)) {
        throw "Session runner not found: $runner"
    }

    $startText = Format-Time $startAt
    $openText = Format-Time $marketOpenAt
    $stopText = Format-Time $stopAt
    $qualityStartText = Format-Time $qualityStart
    $qualityEndText = Format-Time $qualityEnd
    Write-Log (
        ("run Mode={0} asOf={1} root={2} tradingDay={3} " +
         "start={4} open={5} stop={6} quality=[{7},{8}) collectMinutes={9}") -f
        $Mode,
        (Format-Time $now),
        $root,
        $tradingDay,
        $startText,
        $openText,
        $stopText,
        $qualityStartText,
        $qualityEndText,
        $collectMinutes)

    if ($DryRun) {
        Write-Output (
            ("DryRun Mode={0} Root={1} TradingDay={2} StartAt={3} " +
             "MarketOpenAt={4} StopAt={5} QualityStart={6} QualityEnd={7} " +
             "CollectMinutes={8} LakeRoot={9} WorkerDirectory={10} " +
             "LakeCliPath={11}") -f
            $Mode,
            $root,
            $tradingDay,
            $startText,
            $openText,
            $stopText,
            $qualityStartText,
            $qualityEndText,
            $collectMinutes,
            $LakeRoot,
            $WorkerDirectory,
            $LakeCliPath)
        exit 0
    }

    if (-not (Test-Path $LakeCliPath)) {
        throw ("Lake CLI not found: {0}" -f $LakeCliPath)
    }

    $lockPath = Join-Path $root "orchestration\orchestrator.lock"
    if (Test-Path $lockPath) {
        try {
            $probe = [System.IO.File]::Open(
                $lockPath,
                [System.IO.FileMode]::Open,
                [System.IO.FileAccess]::ReadWrite,
                [System.IO.FileShare]::None)
            $probe.Dispose()
        }
        catch [System.IO.IOException] {
            Write-Log (
                "skip Mode={0} asOf={1}: another session orchestrator is " +
                "already running for root={2}." -f
                $Mode, (Format-Time $now), $root)
            exit 0
        }
    }

    $exitCode = 0
    try {
        & $runner `
            -Mode $Mode `
            -Root $root `
            -StartAt $startText `
            -MarketOpenAt $openText `
            -StopAt $stopText `
            -QualityStart $qualityStartText `
            -QualityEnd $qualityEndText `
            -CollectMinutes $collectMinutes `
            -WorkerDirectory $WorkerDirectory `
            -Repo $Repo `
            -LakeRoot $LakeRoot `
            -LakeCliPath $LakeCliPath
        if ($null -ne $LASTEXITCODE) {
            $exitCode = [int]$LASTEXITCODE
        }
    }
    catch {
        $exitCode = 1
        Write-Log (
            "session runner failed Mode={0} root={1}: {2}" -f
            $Mode, $root, $_.Exception.Message)
    }

    $reportResult = "missing"
    $reportPath = Join-Path $root "session-report.md"
    if (Test-Path $reportPath) {
        $reportText = Get-Content -Path $reportPath -Raw -Encoding UTF8
        $match = [regex]::Match($reportText, "(?m)^- Result: (.+)$")
        if ($match.Success) {
            $reportResult = $match.Groups[1].Value.Trim()
        }
    }

    Write-Log (
        "finish Mode={0} root={1} exit={2} result={3}" -f
        $Mode, $root, $exitCode, $reportResult)
    if ($exitCode -ne 0) {
        exit $exitCode
    }
    if ($reportResult -eq "PASS") {
        exit 0
    }
    if ($reportResult -like "PASS*") {
        Write-Log (
            "warn Mode={0} root={1}: result={2}; inspect session-report.md." -f
            $Mode, $root, $reportResult)
        exit 2
    }
    exit 1
}
catch {
    Write-Log ("fatal Mode={0}: {1}" -f $Mode, $_.Exception.Message)
    exit 1
}
