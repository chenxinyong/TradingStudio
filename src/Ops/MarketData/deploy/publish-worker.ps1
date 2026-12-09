param(
    [Parameter(Mandatory = $false)]
    [string]$Output = "publish\worker",

    [Parameter(Mandatory = $false)]
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..\..")
$project = Join-Path $repositoryRoot "src\Server\MarketData\TradingStudio.MarketData.Worker\TradingStudio.MarketData.Worker.csproj"
$destination = if ([System.IO.Path]::IsPathRooted($Output)) {
    [System.IO.Path]::GetFullPath($Output)
} else {
    [System.IO.Path]::GetFullPath(
        (Join-Path $repositoryRoot $Output))
}

dotnet publish $project `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained false `
    --output $destination

Copy-Item (Join-Path $PSScriptRoot "install-service.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "uninstall-service.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "watchdog.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "install-watchdog.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "verify-single-node.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "README.md") $destination -Force
$securityDestination = Join-Path $destination "tools\security"
New-Item -ItemType Directory -Force -Path $securityDestination | Out-Null
Copy-Item `
    (Join-Path $PSScriptRoot "..\security\new-apikey.ps1") `
    $securityDestination `
    -Force
$validateDestination = Join-Path $destination "tools\validate"
New-Item -ItemType Directory -Force -Path $validateDestination | Out-Null
Copy-Item `
    (Join-Path $PSScriptRoot "..\validate\start-local-collection.ps1") `
    $validateDestination `
    -Force
Copy-Item `
    (Join-Path $PSScriptRoot "..\validate\collect-marketdata-evidence.ps1") `
    $validateDestination `
    -Force
Copy-Item `
    (Join-Path $PSScriptRoot "..\validate\check-marketdata.py") `
    $validateDestination `
    -Force
Copy-Item `
    (Join-Path $PSScriptRoot "..\validate\write-marketdata-summary.ps1") `
    $validateDestination `
    -Force
Copy-Item `
    (Join-Path $PSScriptRoot "..\validate\finalize-marketdata-day.ps1") `
    $validateDestination `
    -Force
$commit = "unknown"
try {
    $commit = (& git -C $repositoryRoot rev-parse --short HEAD)
}
catch {
}
$versionText = @"
TradingStudio.MarketData Worker
Commit: $commit
Built: $(Get-Date -Format "yyyy-MM-dd HH:mm:ss zzz")
Runtime: .NET 11 / win-x64
Push: SignalR over WebSocket, JSON batches
"@
Set-Content `
    -Path (Join-Path $destination "VERSION.txt") `
    -Value $versionText `
    -Encoding UTF8
Write-Host "Worker published to $destination"
