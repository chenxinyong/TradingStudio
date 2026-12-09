# CLI 客户端

计划使用 .NET 11 Console，项目目录建议为 `TradingStudio.Client.Cli/`。

- 用于数据维护、批量导出、健康检查和自动化任务。
- 只引用 `TradingStudio.Shared.Contracts` 和 API 客户端。
- 与 `src/Ops/` 下的运维脚本分离开：CLI 是可发布的客户端，`src/Ops/` 是仓库运维脚本。
- 目标框架使用 `net11.0`，加入解决方案的 `src/Clients` 文件夹。
