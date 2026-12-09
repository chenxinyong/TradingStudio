param(
    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "MarketDataWorker"
)

$ErrorActionPreference = "Stop"
$service = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
if ($null -eq $service) {
    Write-Host "Service '$ServiceName' is not installed."
    return
}

if ($service.State -ne "Stopped") {
    & sc.exe stop $ServiceName
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        Start-Sleep -Seconds 1
        $service = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'"
    } while ($service.State -ne "Stopped" -and [DateTime]::UtcNow -lt $deadline)
}

& sc.exe delete $ServiceName
if ($LASTEXITCODE -ne 0) {
    throw "Service deletion failed with exit code $LASTEXITCODE."
}

Write-Host "Removed $ServiceName."
