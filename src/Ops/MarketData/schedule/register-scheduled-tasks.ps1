<#
.SYNOPSIS
注册 MarketData 每日夜盘/日盘采集计划任务。

.DESCRIPTION
注册两个以当前用户交互式运行的每日任务：
- MarketData-Daily-Day：每天 08:40 触发，由 run-scheduled-session.ps1 判断是否为交易日。
- MarketData-Daily-Night：每天 20:40 触发，由 run-scheduled-session.ps1 判断夜盘是否开市。
触发时间比 StartAt 早 5 分钟，脚本内部会等待到 08:45 / 20:45。
需要保持 Windows 登录状态和电源开启；休眠唤醒后 StartWhenAvailable 会补跑。

.EXAMPLE
.\register-scheduled-tasks.ps1 -DryRun
.\register-scheduled-tasks.ps1
#>
param(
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
    [string]$DayTaskName = "MarketData-Daily-Day",

    [Parameter(Mandatory = $false)]
    [string]$NightTaskName = "MarketData-Daily-Night",

    [Parameter(Mandatory = $false)]
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"

$dispatcher = Join-Path $Repo "src\Ops\MarketData\schedule\run-scheduled-session.ps1"
if (-not (Test-Path $dispatcher)) {
    throw "Scheduler dispatcher not found: $dispatcher"
}
if (-not (Test-Path (Join-Path $WorkerDirectory "TradingStudio.MarketData.Worker.exe"))) {
    throw "Worker executable not found in: $WorkerDirectory"
}
if (-not (Test-Path $LakeCliPath)) {
    throw "Lake CLI not found: $LakeCliPath"
}
New-Item -ItemType Directory -Path $LogRoot -Force | Out-Null

$userName = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
$principal = New-ScheduledTaskPrincipal `
    -UserId $userName `
    -LogonType Interactive `
    -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet `
    -StartWhenAvailable `
    -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit (New-TimeSpan -Hours 12)

function Register-SessionTask {
    param(
        [string]$TaskName,
        [string]$Mode,
        [int]$Hour,
        [int]$Minute,
        [string]$Description
    )
    $arguments = (
        '-NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass ' +
        '-File "{0}" -Mode {1} -Repo "{2}" -RootBase "{3}" ' +
        '-WorkerDirectory "{4}" -LakeRoot "{5}" -LakeCliPath "{6}" ' +
        '-LogRoot "{7}"'
    ) -f $dispatcher, $Mode, $Repo, $RootBase, $WorkerDirectory, $LakeRoot, $LakeCliPath, $LogRoot
    $action = New-ScheduledTaskAction `
        -Execute "powershell.exe" `
        -Argument $arguments `
        -WorkingDirectory $Repo
    $trigger = New-ScheduledTaskTrigger `
        -Daily `
        -At ([datetime]::Today.AddHours($Hour).AddMinutes($Minute))
    if ($DryRun) {
        Write-Output (
            ("DryRun TaskName={0} User={1} Trigger=Daily {2:00}:{3:00} " +
             "Action=powershell.exe {4}") -f
            $TaskName, $userName, $Hour, $Minute, $arguments)
        return
    }
    $task = Register-ScheduledTask `
        -TaskName $TaskName `
        -Action $action `
        -Trigger $trigger `
        -Principal $principal `
        -Settings $settings `
        -Description $Description `
        -Force
    Write-Output ("Registered {0} state={1} trigger=Daily {2:00}:{3:00}" -f
        $task.TaskName, $task.State, $Hour, $Minute)
}

Register-SessionTask `
    -TaskName $DayTaskName `
    -Mode "Day" `
    -Hour 8 `
    -Minute 40 `
    -Description (
        "TradingStudio MarketData 日盘采集：交易日 08:45 启动 Worker，" +
        "15:16 停止，自动质量检查与实时归档。非交易日自动跳过。")
Register-SessionTask `
    -TaskName $NightTaskName `
    -Mode "Night" `
    -Hour 20 `
    -Minute 40 `
    -Description (
        "TradingStudio MarketData 夜盘采集：交易日 20:45 启动 Worker，" +
        "次日 02:35 停止，自动质量检查与实时归档。休市日自动跳过。")

if (-not $DryRun) {
    Get-ScheduledTask -TaskName $DayTaskName, $NightTaskName |
        Select-Object TaskPath, TaskName, State |
        Format-Table -AutoSize
}
