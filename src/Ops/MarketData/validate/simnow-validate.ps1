param(
    [Parameter(Mandatory = $false)]
    [string]$Contract = "rb2701",

    [Parameter(Mandatory = $false)]
    [int]$DurationSeconds = 90,

    [Parameter(Mandatory = $false)]
    [string]$OutputDirectory = "",

    [Parameter(Mandatory = $false)]
    [switch]$AutoDiscover,

    [Parameter(Mandatory = $false)]
    [int]$UniverseRefreshMinutes = 0,

    [Parameter(Mandatory = $false)]
    [int]$MdShards = 0,

    [Parameter(Mandatory = $false)]
    [int]$MaxConsecutiveRejections = 0,

    [Parameter(Mandatory = $false)]
    [string[]]$AutoDiscoverExchanges = @()
)

$ErrorActionPreference = "Stop"

function Get-RequiredEnvironmentVariable {
    param([string]$Name)
    $value = [Environment]::GetEnvironmentVariable($Name)
    if ([string]::IsNullOrWhiteSpace($value)) {
        throw "缺少环境变量 $Name"
    }

    return $value
}

$brokerId = Get-RequiredEnvironmentVariable "SIMNOW_BROKER_ID"
$userId = Get-RequiredEnvironmentVariable "SIMNOW_USER_ID"
$password = Get-RequiredEnvironmentVariable "SIMNOW_PASSWORD"
$mdFront = Get-RequiredEnvironmentVariable "SIMNOW_MD_FRONT"
$tdFront = Get-RequiredEnvironmentVariable "SIMNOW_TD_FRONT"
$appId = [Environment]::GetEnvironmentVariable("SIMNOW_APP_ID")
$authCode = [Environment]::GetEnvironmentVariable("SIMNOW_AUTH_CODE")

$workerProject = Resolve-Path (Join-Path $PSScriptRoot "..\..\..\..\src\Server\MarketData\TradingStudio.MarketData.Worker\TradingStudio.MarketData.Worker.csproj")
$workerExe = Join-Path $PSScriptRoot "..\..\..\..\src\Server\MarketData\TradingStudio.MarketData.Worker\bin\Release\net11.0-windows\win-x64\TradingStudio.MarketData.Worker.exe"
if (-not (Test-Path $workerExe)) {
    Write-Host "Worker 尚未构建，执行 Release 构建……"
    dotnet build $workerProject --configuration Release
    if ($LASTEXITCODE -ne 0) {
        throw "Worker 构建失败。"
    }
}

$runDirectory = Join-Path $env:TEMP ("marketdata-simnow-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $runDirectory | Out-Null
$databasePath = Join-Path $runDirectory "market.duckdb"
$healthPath = Join-Path $runDirectory "health.json"
$archivePath = Join-Path $runDirectory "archive"
$logPath = Join-Path $runDirectory "logs"

$arguments = @(
    "--Serilog:Path=$logPath",
    "--MarketData:DatabasePath=$databasePath",
    "--MarketData:HealthPath=$healthPath",
    "--MarketData:ArchivePath=$archivePath",
    "--MarketData:UniverseRegistryPath=$runDirectory\universe.json",
    "--MarketData:QualityReportPath=$runDirectory\quality",
    "--MarketData:HealthIntervalSeconds=2",
    "--MarketData:ArchiveSchedule=23:59"
)
if ($AutoDiscover) {
    $arguments += "--MarketData:AutoDiscover=true"
    if ($AutoDiscoverExchanges.Count -gt 0) {
        for ($index = 0; $index -lt 6; $index++) {
            $value = if ($index -lt $AutoDiscoverExchanges.Count) {
                $AutoDiscoverExchanges[$index]
            }
            else {
                'NONE'
            }
            $arguments += "--MarketData:AutoDiscoverExchanges:$index=$value"
        }
    }
}
else {
    $arguments += "--MarketData:Instruments:0=$Contract"
    $arguments += "--MarketData:Instruments:1=$Contract"
}
if ($UniverseRefreshMinutes -gt 0) {
    $arguments += "--MarketData:UniverseRefreshMinutes=$UniverseRefreshMinutes"
}
if ($MdShards -gt 0) {
    $arguments += "--MarketData:MdShards=$MdShards"
}
if ($MaxConsecutiveRejections -gt 0) {
    $arguments += "--MarketData:MaxConsecutiveRejections=$MaxConsecutiveRejections"
}

$startInfo = New-Object System.Diagnostics.ProcessStartInfo
$startInfo.FileName = $workerExe
$startInfo.WorkingDirectory = Split-Path $workerExe
$startInfo.UseShellExecute = $false
$startInfo.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
$startInfo.EnvironmentVariables["SIMNOW_BROKER_ID"] = $brokerId
$startInfo.EnvironmentVariables["SIMNOW_USER_ID"] = $userId
$startInfo.EnvironmentVariables["SIMNOW_PASSWORD"] = $password
$startInfo.EnvironmentVariables["SIMNOW_MD_FRONT"] = $mdFront
$startInfo.EnvironmentVariables["SIMNOW_TD_FRONT"] = $tdFront
if (-not [string]::IsNullOrWhiteSpace($appId)) {
    $startInfo.EnvironmentVariables["SIMNOW_APP_ID"] = $appId
}
if (-not [string]::IsNullOrWhiteSpace($authCode)) {
    $startInfo.EnvironmentVariables["SIMNOW_AUTH_CODE"] = $authCode
}

Write-Host "启动 Worker：合约=$Contract，运行目录=$runDirectory"
$process = [System.Diagnostics.Process]::Start($startInfo)
$scriptStopped = $false
$samples = New-Object System.Collections.Generic.List[object]
$sawHealthy = $false
$maxTicks = 0.0
$lastTickAge = $null
$maxRawDropped = 0.0
$maxBarsDropped = 0.0
$maxRejected = 0.0
$deadline = (Get-Date).AddSeconds($DurationSeconds)

try {
    while ((Get-Date) -lt $deadline -and -not $process.HasExited) {
        $health = "unreachable"
        try {
            $response = Invoke-RestMethod `
                -Uri "http://127.0.0.1:5080/health" `
                -TimeoutSec 2 `
                -UseBasicParsing
            $health = $response.status
            if ($health -eq "健康") {
                $sawHealthy = $true
            }
        }
        catch {
            $statusCode = $null
            if ($null -ne $_.Exception.Response) {
                $statusCode = [int]$_.Exception.Response.StatusCode
            }
            if ($statusCode -eq 503) {
                $health = "异常(503)"
            }
        }

        $metricsText = ""
        try {
            $metricsText = (Invoke-WebRequest `
                -Uri "http://127.0.0.1:5080/metrics" `
                -TimeoutSec 2 `
                -UseBasicParsing).Content
        }
        catch {
        }

        $ticks = 0.0
        $age = -1.0
        $inSession = 0
        $shardsConnected = 0
        $rawDropped = 0.0
        $barsDropped = 0.0
        $rejected = 0.0
        if (-not [string]::IsNullOrWhiteSpace($metricsText)) {
            foreach ($line in ($metricsText -split "`n")) {
                $match = [regex]::Match(
                    $line,
                    '^marketdata_ticks_received_total(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $ticks += [double]$match.Groups[1].Value
                }

                $match = [regex]::Match(
                    $line,
                    '^marketdata_last_tick_age(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $age = [double]$match.Groups[1].Value
                }

                $match = [regex]::Match(
                    $line,
                    '^marketdata_in_session(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $inSession = [int][double]$match.Groups[1].Value
                }

                $match = [regex]::Match(
                    $line,
                    '^marketdata_shards_connected(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $shardsConnected = [int][double]$match.Groups[1].Value
                }

                $match = [regex]::Match(
                    $line,
                    '^marketdata_raw_dropped_total(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $rawDropped += [double]$match.Groups[1].Value
                }

                $match = [regex]::Match(
                    $line,
                    '^marketdata_bars_dropped_total(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $barsDropped += [double]$match.Groups[1].Value
                }

                $match = [regex]::Match(
                    $line,
                    '^marketdata_ticks_rejected_total(?:\{[^}]*\})?\s+([0-9.eE+-]+)')
                if ($match.Success) {
                    $rejected += [double]$match.Groups[1].Value
                }
            }
        }

        if ($ticks -gt $maxTicks) {
            $maxTicks = $ticks
        }
        if ($rawDropped -gt $maxRawDropped) {
            $maxRawDropped = $rawDropped
        }
        if ($barsDropped -gt $maxBarsDropped) {
            $maxBarsDropped = $barsDropped
        }
        if ($rejected -gt $maxRejected) {
            $maxRejected = $rejected
        }
        if ($age -ge 0) {
            $lastTickAge = $age
        }

        $samples.Add([pscustomobject]@{
            Time = (Get-Date).ToString("HH:mm:ss")
            Health = $health
            Ticks = $ticks
            LastTickAgeSeconds = $age
            InSession = $inSession
            ShardsConnected = $shardsConnected
            Rejected = $rejected
            RawDropped = $rawDropped
            BarsDropped = $barsDropped
        })
        Start-Sleep -Seconds 2
    }
}
finally {
    if (-not $process.HasExited) {
        $scriptStopped = $true
        Stop-Process -Id $process.Id -Force
        $process.WaitForExit(5000) | Out-Null
    }
}

$workerExited = $process.HasExited
$workerExitCode = if ($scriptStopped) {
    "运行中被脚本停止"
}
elseif ($workerExited) {
    $process.ExitCode
}
else {
    "未知"
}

$logFile = Get-ChildItem `
    (Join-Path $logPath "marketdata") `
    -Filter "marketdata-*.log" `
    -ErrorAction SilentlyContinue |
    Select-Object -First 1
$logTail = @()
if ($null -ne $logFile) {
    $logTail = Get-Content $logFile.FullName -Tail 80 -Encoding UTF8
}

$healthContent = ""
if (Test-Path $healthPath) {
    $healthContent = Get-Content $healthPath -Raw -Encoding UTF8
}

$logText = $logTail -join "`n"
$runPattern = [regex]::Escape($runDirectory)
$profilePattern = [regex]::Escape($env:USERPROFILE)
$runPlaceholder = '%TEMP%\marketdata-simnow-<run>'
$logText = [regex]::Replace($logText, $runPattern, $runPlaceholder)
$logText = [regex]::Replace($logText, $profilePattern, '%USERPROFILE%')
$healthContent = [regex]::Replace($healthContent, $runPattern, $runPlaceholder)
$healthContent = [regex]::Replace($healthContent, $profilePattern, '%USERPROFILE%')
if (-not [string]::IsNullOrWhiteSpace($userId)) {
    $visible = [Math]::Min(2, $userId.Length)
    $starCount = [Math]::Max(2, $userId.Length - $visible)
    $maskedUser = $userId.Substring(0, $visible) + ('*' * $starCount)
    $logText = $logText.Replace($maskedUser, '<已脱敏用户>')
    $healthContent = $healthContent.Replace($maskedUser, '<已脱敏用户>')
}

$result = "FAIL"
if ($sawHealthy -and $maxTicks -gt 0 -and $maxRawDropped -eq 0 -and $maxBarsDropped -eq 0) {
    $result = "PASS"
}
elseif ($sawHealthy -and $maxTicks -gt 0) {
    $result = "FAIL（检测到队列丢弃）"
}
elseif ($sawHealthy) {
    $result = "NO_TICKS"
}

if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $PSScriptRoot "..\..\..\..\docs\MarketData\observability\validation"
}
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$reportPath = Join-Path $OutputDirectory (
    "simnow-validation-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".md")

$sampleRows = $samples | ForEach-Object {
    "| $($_.Time) | $($_.Health) | $($_.Ticks) | $($_.LastTickAgeSeconds) | " +
    "$($_.InSession) | $($_.ShardsConnected) | $($_.Rejected) | " +
    "$($_.RawDropped) | $($_.BarsDropped) |"
}

$report = @"
# SimNow 验证报告

- 时间：$(Get-Date -Format "yyyy-MM-dd HH:mm:ss zzz")
- 合约：$Contract
- BrokerId：$brokerId
- 行情前置：$mdFront
- 交易前置：$tdFront
- Worker 退出：$workerExitCode
- 最后 Tick 年龄（秒）：$(if ($null -eq $lastTickAge) { "无" } else { $lastTickAge })
- 拒绝快照：$maxRejected
- 结果：**$result**
- 说明：NO_TICKS 表示登录/健康正常，但非交易时段可能没有 Tick；
  FAIL（检测到队列丢弃）表示收到行情但存在数据缺失。若 Ticks=0 且
  Rejected>0，说明快照被交易时段/合约映射校验拒绝，查看日志 event=3301。

## 采样

| 时间 | 健康 | Ticks | LastTickAge(s) | InSession | ShardsConnected | Rejected | RawDropped | BarsDropped |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
$($sampleRows -join "`n")

## 日志尾部

~~~text
$logText
~~~

## 健康文件

~~~json
$healthContent
~~~
"@

Set-Content -Path $reportPath -Value $report -Encoding UTF8
Write-Host "验证结果：$result"
Write-Host "报告：$reportPath"
Write-Host "运行目录：$runDirectory"

if ($result -eq "PASS") {
    exit 0
}
if ($result -eq "NO_TICKS") {
    exit 2
}
exit 1
