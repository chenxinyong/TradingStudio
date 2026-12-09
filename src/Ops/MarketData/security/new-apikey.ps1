<#
.SYNOPSIS
Generates a MarketData API key, its SHA-256 hash, and an appsettings snippet.

.DESCRIPTION
The random key exists only in memory. The plaintext key is printed once and is
never written to disk, logs, or the repository. Store it in a password manager
or secret store, and put only the hash in appsettings.json or environment
variables.

.PARAMETER Name
Key name used for auditing, for example "risk-reader".

.PARAMETER Scope
read allows schema/history queries, stream allows live streams, full allows both.

.PARAMETER ByteLength
Random key length in bytes. Default 32 (about 43 Base64Url characters).

.EXAMPLE
.\new-apikey.ps1 -Name "quant-reader" -Scope read

.EXAMPLE
$env:MARKETDATA_API_KEY = (.\new-apikey.ps1 -Name "collector" -Scope stream -RawKeyOnly)
#>
[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()]
    [string]$Name = "default",

    [ValidateSet("read", "stream", "full")]
    [string]$Scope = "full",

    [ValidateRange(16, 128)]
    [int]$ByteLength = 32,

    [switch]$RawKeyOnly
)

$ErrorActionPreference = "Stop"

$bytes = New-Object byte[] $ByteLength
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try {
    $rng.GetBytes($bytes)
}
finally {
    $rng.Dispose()
}

# Base64Url avoids '+', '/', and '=' escaping issues in headers and JSON.
$key = [Convert]::ToBase64String($bytes)
$key = $key.Replace("+", "-").Replace("/", "_").TrimEnd([char]"=")

$sha256 = [System.Security.Cryptography.SHA256]::Create()
try {
    $digest = $sha256.ComputeHash(
        [System.Text.Encoding]::UTF8.GetBytes($key))
}
finally {
    $sha256.Dispose()
}
$hash = ($digest | ForEach-Object { $_.ToString("x2") }) -join ""
$hash = "sha256:$hash"

if ($RawKeyOnly) {
    Write-Output $key
    return
}

$scopes = switch ($Scope) {
    "read" { @("marketdata.read") }
    "stream" { @("marketdata.stream") }
    default { @("marketdata.read", "marketdata.stream") }
}
$scopeJson = ($scopes | ForEach-Object { '"' + $_ + '"' }) -join ", "

Write-Host ""
Write-Host "API key (shown once; store it in a secret store now):" -ForegroundColor Yellow
Write-Host "  $key" -ForegroundColor Yellow
Write-Host ""
Write-Host "appsettings.json snippet (hash only, no plaintext key):" -ForegroundColor Cyan
Write-Host @"
"ApiKey": {
  "Enabled": true,
  "HeaderName": "X-API-Key",
  "Keys": [
    {
      "Name": "$Name",
      "Hash": "$hash",
      "Scopes": [ $scopeJson ]
    }
  ]
}
"@
Write-Host ""
Write-Host "Client example:" -ForegroundColor Cyan
Write-Host "  curl.exe -H `"X-API-Key: $key`" http://127.0.0.1:5080/api/schema"
Write-Host ""
Write-Host "Only the hash is stored. Revoke a key by removing its entry and restarting." -ForegroundColor DarkGray
