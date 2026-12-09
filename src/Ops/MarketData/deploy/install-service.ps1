param(
    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "MarketDataWorker",

    [Parameter(Mandatory = $false)]
    [string]$Executable = (Join-Path $PSScriptRoot "TradingStudio.MarketData.Worker.exe"),

    [Parameter(Mandatory = $false)]
    [string]$DisplayName = "Market Data Worker"
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $Executable)) {
    throw "Worker executable not found: $Executable"
}

$binary = "`"$(Resolve-Path $Executable)`""
$existing = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    throw "Service '$ServiceName' already exists. Uninstall it before reinstalling."
}

& sc.exe create $ServiceName binPath= $binary start= auto DisplayName= $DisplayName
if ($LASTEXITCODE -ne 0) {
    throw "Service creation failed with exit code $LASTEXITCODE."
}

# 开机自启，并等待 TCP/IP 与 DNS 就绪。
& sc.exe config $ServiceName start= auto
& sc.exe config $ServiceName depend= Tcpip/Dnscache
& sc.exe description $ServiceName "Collects neutral market data and writes DuckDB and Parquet archives."
# SCM 恢复策略：崩溃后 5 秒、10 秒、30 秒重试，24 小时后重置计数。
& sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/10000/restart/30000
if ($LASTEXITCODE -ne 0) {
    throw "Service recovery configuration failed with exit code $LASTEXITCODE."
}

Write-Host "Installed $ServiceName with automatic start and SCM recovery."
Write-Host "Configure CTP machine-level environment variables before starting."
& sc.exe qc $ServiceName
