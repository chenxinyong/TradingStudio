# 客户端

TradingStudio 的三个客户端统一放在 `src/Clients/`，只通过 HTTP、SignalR 和共享契约访问后端，
不引用任何业务模块的实现项目。

| 客户端 | 目录 | 技术栈 | 主要用途 |
| --- | --- | --- | --- |
| Web | `src/Clients/web/` | Vue 3 + Vite + TypeScript + Naive UI + Lightweight Charts | 行情看板、监控、策略与回测结果展示 |
| Desktop | `src/Clients/desktop/` | .NET 11 + WPF | 交易终端、盘口与委托管理 |
| CLI | `src/Clients/cli/` | .NET 11 Console | 数据维护、脚本化操作、自动化任务 |

约定：

- C# 客户端只引用 `TradingStudio.Shared.Contracts` 和 API 客户端；需要共享 DTO 时先放到
  `src/Shared/`，不要在客户端复制类型。
- Vue 通过 OpenAPI 生成 TypeScript 类型，接口契约以服务端为准。
- WPF/CLI 项目加入 `TradingStudio.sln` 的 `src/Clients` 解决方案文件夹；Vue 使用独立构建和 CI。
- 客户端不直接访问 DuckDB、Parquet 或 CTP 适配器。
