# CLI 客户端（tscli）

`.NET 11 Console` 客户端，项目目录 `TradingStudio.Client.Cli/`，可执行命令名 `tscli`。

- 作为统一历史查询 API `/api/v1/*` 的命令行测试入口，也用于日常查询和导出。
- 只引用 `TradingStudio.Shared.Contracts` 和 `TradingStudio.Client.ApiClient`，不引用任何服务端实现项目，也不直接访问 DuckDB、Parquet 或数据湖。
- 支持 **NativeAOT** 发布（`PublishAot=true`）。
- 完整命令参考、示例、退出码和环境变量见 [docs/cli/README.md](../../../docs/cli/README.md)。

## 快速使用

```powershell
# 发布 NativeAOT 单文件
dotnet publish src\Clients\cli\TradingStudio.Client.Cli `
  --configuration Release -r win-x64 -o publish\tscli

# 连接本地 API
.\publish\tscli\tscli.exe doctor --url http://127.0.0.1:5080
.\publish\tscli\tscli.exe capabilities -o json
.\publish\tscli\tscli.exe instruments --date 2026-06-30 --exchange SHFE --product AG
.\publish\tscli\tscli.exe ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --limit 20
.\publish\tscli\tscli.exe ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --all -f ag2607.csv
.\publish\tscli\tscli.exe bars SHFE:AG2607 --date 2026-06-30 -r 5m
.\publish\tscli\tscli.exe smoke
```

项目已加入 `TradingStudio.sln` 的 `src/Clients` 解决方案文件夹；测试位于 `src/Tests/Clients/TradingStudio.Client.Cli.Tests/`。
