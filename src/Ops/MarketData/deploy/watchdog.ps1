param(
    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "MarketDataWorker",

    [Parameter(Mandatory = $false)]
    [string]$LiveUrl = "http://127.0.0.1:5080/live",

    [Parameter(Mandatory = $false)]
    [string]$StateDirectory = (Join-Path $env:ProgramData "MarketDataWorker"),

    [Parameter(Mandatory = $false)]
    [int]$FailureThreshold = 3,

    [Parameter(Mandatory = $false)]
    [string]$MaintenanceFile = ""
)

$ErrorActionPreference = "Stop"
if (-not [string]::IsNullOrWhiteSpace($MaintenanceFile) -and
    (Test-Path $MaintenanceFile)) {
    exit 0
}

New-Item -ItemType Directory -Path $StateDirectory -Force | Out-Null
$statePath = Join-Path $StateDirectory "watchdog-state.json"

function Read-FailureCount {
    if (-not (Test-Path $statePath)) {
        return 0
    }

    try {
        $state = Get-Content $statePath -Raw -Encoding UTF8 |
            ConvertFrom-Json
        return [int]$state.failures
    }
    catch {
        return 0
    }
}

function Write-FailureCount([int]$count) {
    @{
        failures = $count
        updatedAt = (Get-Date).ToString("O")
    } | ConvertTo-Json | Set-Content $statePath -Encoding UTF8
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($null -eq $service) {
    Write-Error "Service $ServiceName not found."
    exit 2
}

$failures = Read-FailureCount
$live = $false
if ($service.Status -eq "Running") {
    try {
        $response = Invoke-WebRequest `
            -Uri $LiveUrl `
            -TimeoutSec 5 `
            -UseBasicParsing
        $live = $response.StatusCode -eq 200
    }
    catch {
        $live = $false
    }
}

if ($live) {
    if ($failures -ne 0) {
        Write-FailureCount 0
    }
    exit 0
}

$failures++
Write-FailureCount $failures
if ($failures -lt $FailureThreshold) {
    exit 1
}

if ($service.Status -eq "Running") {
    Restart-Service -Name $ServiceName -Force
}
else {
    Start-Service -Name $ServiceName
}

Write-FailureCount 0
exit 0
