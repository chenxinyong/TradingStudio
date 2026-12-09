param(
    [Parameter(Mandatory = $true)]
    [string]$AppDirectory,

    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "MarketDataWorkerVerify",

    [Parameter(Mandatory = $false)]
    [string]$LiveUrl = "http://127.0.0.1:5080/live",

    [Parameter(Mandatory = $false)]
    [switch]$KeepService
)

$ErrorActionPreference = "Stop"
$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "请以管理员身份运行此脚本。"
}

$app = (Resolve-Path $AppDirectory).Path
$exe = Join-Path $app "TradingStudio.MarketData.Worker.exe"
$installer = Join-Path $app "install-service.ps1"
$uninstaller = Join-Path $app "uninstall-service.ps1"
$watchdog = Join-Path $app "watchdog.ps1"
foreach ($path in @($exe, $installer, $uninstaller, $watchdog)) {
    if (-not (Test-Path $path)) {
        throw "缺少文件：$path"
    }
}

$result = [ordered]@{
    ServiceInstalled = $false
    LiveBeforeKill = $null
    StartType = $null
    CrashRestarted = $false
    WatchdogStarted = $false
    PidBeforeKill = $null
    PidAfterRestart = $null
}

function Wait-ForLive {
    param([int]$TimeoutSeconds)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            $response = Invoke-WebRequest `
                -Uri $LiveUrl `
                -TimeoutSec 2 `
                -UseBasicParsing
            if ($response.StatusCode -eq 200) {
                return $true
            }
        }
        catch {
        }

        Start-Sleep -Seconds 1
    }

    return $false
}

function Wait-ForRunning {
    param([int]$TimeoutSeconds)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if ($null -ne $service -and $service.Status -eq "Running") {
            return $true
        }

        Start-Sleep -Seconds 1
    }

    return $false
}

try {
    if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
        throw "服务 $ServiceName 已存在，请先卸载或换一个名称。"
    }

    & $installer -ServiceName $ServiceName -Executable $exe
    if ($LASTEXITCODE -ne 0) {
        throw "安装服务失败。"
    }
    $result.ServiceInstalled = $true

    Start-Service -Name $ServiceName
    if (-not (Wait-ForRunning 60)) {
        throw "服务未在 60 秒内进入 Running。"
    }
    $result.LiveBeforeKill = Wait-ForLive 60
    if (-not $result.LiveBeforeKill) {
        throw "/live 未在 60 秒内返回 200。"
    }

    $query = & sc.exe qc $ServiceName
    $result.StartType = ($query |
        Select-String "START_TYPE").Line.Trim()

    $service = Get-CimInstance Win32_Service `
        -Filter "Name='$ServiceName'"
    $result.PidBeforeKill = [int]$service.ProcessId
    Stop-Process -Id $result.PidBeforeKill -Force

    $deadline = (Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 2
        $current = Get-CimInstance Win32_Service `
            -Filter "Name='$ServiceName'"
        if ($current.State -eq "Running" -and
            [int]$current.ProcessId -ne $result.PidBeforeKill -and
            (Wait-ForLive 5)) {
            $result.PidAfterRestart = [int]$current.ProcessId
            $result.CrashRestarted = $true
            break
        }
    }
    if (-not $result.CrashRestarted) {
        throw "SCM 未在 60 秒内重启服务。"
    }

    Stop-Service -Name $ServiceName -Force
    Start-Sleep -Seconds 2
    $stateDirectory = Join-Path $env:TEMP (
        "marketdata-watchdog-" + [guid]::NewGuid().ToString("N"))
    & $watchdog `
        -ServiceName $ServiceName `
        -LiveUrl $LiveUrl `
        -StateDirectory $stateDirectory `
        -FailureThreshold 1
    if ($LASTEXITCODE -ne 0) {
        throw "看门狗脚本执行失败。"
    }
    $result.WatchdogStarted = Wait-ForRunning 60
    if (-not $result.WatchdogStarted) {
        throw "看门狗未能在 60 秒内启动服务。"
    }

    $result | ConvertTo-Json
    return
}
finally {
    if (-not $KeepService -and $result.ServiceInstalled) {
        try {
            & $uninstaller -ServiceName $ServiceName
        }
        catch {
            Write-Warning "清理服务失败：$($_.Exception.Message)"
        }
    }
}
