<#
.SYNOPSIS
Starts a local MarketData Worker for a validation data-collection session.

.DESCRIPTION
Reads CTP credentials from SIMNOW_* environment variables, creates a dedicated
validation directory, and starts the published Worker in the foreground.
It never writes credentials to disk or prints their values.

.EXAMPLE
.\start-local-collection.ps1 `
  -WorkerDirectory C:\Works\TradingStudio\publish\worker `
  -OutputRoot C:\MarketData\validation\20261207 `
  -Contracts rb2701,au2702

.EXAMPLE
# Full-market validation defaults: 8 shards, batch 50, timeout 60s,
# stagger 2s, AutoDiscover, LiveDerivedRebuild=false.
.\start-local-collection.ps1 `
  -WorkerDirectory C:\Works\TradingStudio\publish\worker `
  -OutputRoot C:\MarketData\validation\20261208 `
  -FullMarket
#>
param(
    [Parameter(Mandatory = $false)]
    [string]$WorkerDirectory = "",

    [Parameter(Mandatory = $false)]
    [string]$OutputRoot = "C:\MarketData\validation\20261207",

    [Parameter(Mandatory = $false)]
    [string[]]$Contracts = @("rb2701", "au2702"),

    [Parameter(Mandatory = $false)]
    [switch]$AutoDiscover,

    [Parameter(Mandatory = $false)]
    [switch]$FullMarket,

    [Parameter(Mandatory = $false)]
    [int]$MdShards = 0,

    [Parameter(Mandatory = $false)]
    [int]$SubscriptionBatchSize = 0,

    [Parameter(Mandatory = $false)]
    [int]$SubscriptionTimeoutSeconds = 0,

    [Parameter(Mandatory = $false)]
    [int]$SubscriptionBatchStaggerMilliseconds = -1,

    [Parameter(Mandatory = $false)]
    [switch]$DisableLiveDerivedRebuild,

    [Parameter(Mandatory = $false)]
    [switch]$DryRun,

    [Parameter(Mandatory = $false)]
    [switch]$AllowExistingDatabase
)

$ErrorActionPreference = "Stop"

# -File 方式调用时，PowerShell 会把 "rb2701,au2702" 作为单个字符串传入；
# 在脚本内统一拆分，保证交互调用和编排调用行为一致。
$Contracts = @(
    $Contracts |
        ForEach-Object { $_ -split ',' } |
        ForEach-Object { $_.Trim() } |
        Where-Object { $_.Length -gt 0 }
)

$useAutoDiscover = $AutoDiscover.IsPresent -or $FullMarket.IsPresent
if ($FullMarket) {
    if ($MdShards -le 0) { $MdShards = 8 }
    if ($SubscriptionBatchSize -le 0) { $SubscriptionBatchSize = 50 }
    if ($SubscriptionTimeoutSeconds -le 0) { $SubscriptionTimeoutSeconds = 60 }
    if ($SubscriptionBatchStaggerMilliseconds -lt 0) {
        $SubscriptionBatchStaggerMilliseconds = 2000
    }
    $DisableLiveDerivedRebuild = $true
}

if ($MdShards -lt 0) { throw "MdShards must be non-negative." }
if ($SubscriptionBatchSize -lt 0) { throw "SubscriptionBatchSize must be non-negative." }
if ($SubscriptionTimeoutSeconds -lt 0) {
    throw "SubscriptionTimeoutSeconds must be non-negative."
}
if ($SubscriptionBatchStaggerMilliseconds -lt -1) {
    throw "SubscriptionBatchStaggerMilliseconds must be -1 (unset) or non-negative."
}

$repoRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $PSScriptRoot "..\..\..\.."))
if ([string]::IsNullOrWhiteSpace($WorkerDirectory)) {
    $WorkerDirectory = Join-Path $repoRoot "publish\worker"
}
$WorkerDirectory = [System.IO.Path]::GetFullPath($WorkerDirectory)
$workerExe = Join-Path $WorkerDirectory "TradingStudio.MarketData.Worker.exe"
if (-not (Test-Path $workerExe)) {
    throw "Worker executable not found: $workerExe"
}

$calendarPath = Join-Path $repoRoot "src\Data\Reference\calendars"
if (-not (Test-Path $calendarPath)) {
    # 从发布包的 tools\validate 运行时，日历随发布目录发布在 data\calendars。
    $calendarPath = Join-Path $WorkerDirectory "data\calendars"
}
if (-not (Test-Path $calendarPath)) {
    throw "Trading calendar not found: $calendarPath"
}

$OutputRoot = [System.IO.Path]::GetFullPath($OutputRoot)
$dataDirectory = Join-Path $OutputRoot "data"
$healthDirectory = Join-Path $OutputRoot "health"
$archiveDirectory = Join-Path $OutputRoot "archive"
$qualityDirectory = Join-Path $OutputRoot "quality"
$logDirectory = Join-Path $OutputRoot "logs"
$evidenceDirectory = Join-Path $OutputRoot "evidence"
foreach ($directory in @(
    $dataDirectory,
    $healthDirectory,
    $archiveDirectory,
    $qualityDirectory,
    $logDirectory,
    $evidenceDirectory
)) {
    New-Item -ItemType Directory -Path $directory -Force | Out-Null
}

$requiredEnvironment = @(
    "SIMNOW_BROKER_ID",
    "SIMNOW_USER_ID",
    "SIMNOW_PASSWORD",
    "SIMNOW_MD_FRONT",
    "SIMNOW_TD_FRONT"
)
$missing = @()
foreach ($name in $requiredEnvironment) {
    if ([string]::IsNullOrWhiteSpace(
        [Environment]::GetEnvironmentVariable($name))) {
        $missing += $name
    }
}
$localConfiguration = Join-Path $env:LOCALAPPDATA 'FtdcNet.CTP\collector.json'
if ($missing.Count -gt 0 -and -not (Test-Path $localConfiguration)) {
    throw "Missing environment variables: $($missing -join ', ')"
}
if ($missing.Count -gt 0) {
    Write-Host (
        "Environment variables missing ({0}); Worker will use {1}." -f
        ($missing -join ', '),
        $localConfiguration)
}

$listener = Get-NetTCPConnection `
    -LocalPort 5080 `
    -State Listen `
    -ErrorAction SilentlyContinue
if ($null -ne $listener) {
    throw "Port 5080 is already in use. Stop the existing Worker first."
}

$pidPath = Join-Path $OutputRoot "worker.pid"
$stopPath = Join-Path $OutputRoot "worker.stop"
Remove-Item $stopPath -Force -ErrorAction SilentlyContinue

$databasePath = Join-Path $dataDirectory "market.duckdb"
if ((Test-Path $databasePath) -and -not $AllowExistingDatabase) {
    throw "Database already exists: $databasePath. Use a new OutputRoot or -AllowExistingDatabase."
}

if (-not $useAutoDiscover -and $Contracts.Count -eq 0) {
    throw "Specify at least one contract or use -AutoDiscover/-FullMarket."
}

$arguments = @(
    "--MarketData:DatabasePath=$databasePath",
    "--MarketData:HealthPath=$(Join-Path $healthDirectory 'worker.json')",
    "--MarketData:ArchivePath=$archiveDirectory",
    "--MarketData:QualityReportPath=$qualityDirectory",
    "--MarketData:StopFilePath=$stopPath",
    "--MarketData:UniverseRegistryPath=$(Join-Path $dataDirectory 'universe.json')",
    "--MarketData:TradingCalendarPath=$calendarPath",
    "--MarketData:HealthIntervalSeconds=5",
    "--MarketData:ArchiveSchedule=23:59",
    "--Serilog:Path=$logDirectory"
)

if ($MdShards -gt 0) {
    $arguments += "--MarketData:MdShards=$MdShards"
}
if ($SubscriptionBatchSize -gt 0) {
    $arguments += "--MarketData:SubscriptionBatchSize=$SubscriptionBatchSize"
}
if ($SubscriptionTimeoutSeconds -gt 0) {
    $arguments += "--MarketData:SubscriptionTimeoutSeconds=$SubscriptionTimeoutSeconds"
}
if ($SubscriptionBatchStaggerMilliseconds -ge 0) {
    $arguments += (
        "--MarketData:SubscriptionBatchStaggerMilliseconds=" +
        $SubscriptionBatchStaggerMilliseconds)
}
if ($DisableLiveDerivedRebuild) {
    $arguments += "--MarketData:LiveDerivedRebuild=false"
}

if ($useAutoDiscover) {
    $arguments += "--MarketData:AutoDiscover=true"
}
else {
    $arguments += "--MarketData:AutoDiscover=false"
    for ($index = 0; $index -lt $Contracts.Count; $index++) {
        $arguments += "--MarketData:Instruments:$index=$($Contracts[$index])"
    }
}

Write-Host "Worker: $workerExe"
Write-Host "Output: $OutputRoot"
Write-Host "Database: $databasePath"
if ($useAutoDiscover) {
    Write-Host "Contracts: AutoDiscover"
}
else {
    Write-Host "Contracts: $($Contracts -join ', ')"
}
Write-Host "Logs: $logDirectory"
if ($MdShards -gt 0) { Write-Host "MdShards: $MdShards" }
if ($SubscriptionBatchSize -gt 0) {
    Write-Host "SubscriptionBatchSize: $SubscriptionBatchSize"
}
if ($SubscriptionTimeoutSeconds -gt 0) {
    Write-Host "SubscriptionTimeoutSeconds: $SubscriptionTimeoutSeconds"
}
if ($SubscriptionBatchStaggerMilliseconds -ge 0) {
    Write-Host (
        "SubscriptionBatchStaggerMilliseconds: " +
        $SubscriptionBatchStaggerMilliseconds)
}
if ($DisableLiveDerivedRebuild) {
    Write-Host "LiveDerivedRebuild: false"
}
Write-Host "PID file: $pidPath"
Write-Host "Stop file: $stopPath"
Write-Host ""
$collector = Join-Path $PSScriptRoot "collect-marketdata-evidence.ps1"
Write-Host "In another terminal, collect evidence with:"
Write-Host (
    "  & `"$collector`" -DurationMinutes 150 -IntervalSeconds 30 " +
    "-OutputDirectory `"$evidenceDirectory`"")
Write-Host ""
Write-Host (
    "To stop gracefully, create the stop file: " +
    "Set-Content -Path `"$stopPath`" -Value 'stop'")
Write-Host ""

$argumentList = $arguments | ForEach-Object {
    if ($_ -match '\s') {
        '"{0}"' -f $_
    }
    else {
        $_
    }
}

if ($DryRun) {
    Write-Host ""
    Write-Host "Dry run arguments:"
    foreach ($argument in $arguments) {
        Write-Host "  $argument"
    }
    exit 0
}

$worker = $null
Push-Location $WorkerDirectory
try {
    $worker = Start-Process `
        -FilePath $workerExe `
        -ArgumentList $argumentList `
        -WorkingDirectory $WorkerDirectory `
        -NoNewWindow `
        -PassThru
    Set-Content -Path $pidPath -Value $worker.Id -Encoding ASCII
    try {
        $worker.WaitForExit()
        exit $worker.ExitCode
    }
    finally {
        Remove-Item $pidPath -Force -ErrorAction SilentlyContinue
    }
}
finally {
    if ($null -ne $worker -and -not $worker.HasExited) {
        Set-Content `
            -Path $stopPath `
            -Value "stop on script exit $(Get-Date -Format o)" `
            -Encoding UTF8
        $worker.WaitForExit(30000) | Out-Null
        if (-not $worker.HasExited) {
            Stop-Process -Id $worker.Id -Force -ErrorAction SilentlyContinue
        }
    }
    Pop-Location
}
