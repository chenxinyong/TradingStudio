# PostToolUse hook: 对刚编辑的 C# 文件运行 dotnet format（仅格式化，不阻塞工具调用）。
# 从 stdin 读取 Claude Code 传入的 JSON，提取 tool_input.file_path。
$ErrorActionPreference = 'Stop'

try {
    $raw = [Console]::In.ReadToEnd()
    if ([string]::IsNullOrWhiteSpace($raw)) { exit 0 }
    $payload = $raw | ConvertFrom-Json
    $path = $payload.tool_input.file_path
    if ([string]::IsNullOrWhiteSpace($path)) { exit 0 }
    if ($path -notmatch '\.cs$') { exit 0 }
    if (-not (Test-Path -LiteralPath $path)) { exit 0 }

    $root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    $sln = Join-Path $root 'TradingStudio.sln'
    if (-not (Test-Path -LiteralPath $sln)) { exit 0 }

    & dotnet format $sln --include $path --no-restore --verbosity quiet | Out-Null
}
catch {
    # 格式化失败不阻断编辑；构建/测试阶段仍会发现格式或分析器问题。
    Write-Output "format-changed: $($_.Exception.Message)"
}
exit 0
