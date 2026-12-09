param(
    [Parameter(Mandatory = $false)]
    [string]$TaskName = "MarketDataWorkerWatchdog",

    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "MarketDataWorker",

    [Parameter(Mandatory = $false)]
    [string]$ScriptPath = (Join-Path $PSScriptRoot "watchdog.ps1"),

    [Parameter(Mandatory = $false)]
    [int]$IntervalMinutes = 1
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $ScriptPath)) {
    throw "Watchdog script not found: $ScriptPath"
}

$action = New-ScheduledTaskAction `
    -Execute "powershell.exe" `
    -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$ScriptPath`" -ServiceName $ServiceName"
$trigger = New-ScheduledTaskTrigger `
    -Once `
    -At (Get-Date).AddMinutes(1) `
    -RepetitionInterval (New-TimeSpan -Minutes $IntervalMinutes)
$principal = New-ScheduledTaskPrincipal `
    -UserId "SYSTEM" `
    -LogonType ServiceAccount `
    -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet `
    -StartWhenAvailable `
    -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit (New-TimeSpan -Minutes 2)

Register-ScheduledTask `
    -TaskName $TaskName `
    -Action $action `
    -Trigger $trigger `
    -Principal $principal `
    -Settings $settings `
    -Description "Restarts MarketDataWorker when /live is unavailable." `
    -Force | Out-Null

Write-Host "Installed scheduled task $TaskName (every $IntervalMinutes minute(s))."
Write-Host "Uninstall: Unregister-ScheduledTask -TaskName $TaskName -Confirm:`$false"
