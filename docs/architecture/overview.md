# TradingStudio 架构与模块约定

## 目标

TradingStudio 是个人量化交易平台。代码、静态数据、运维脚本、性能门禁和示例统一
收拢在 `src/` 下，测试放在 `src/Tests/`，文档放在 `docs/`；模块之间只通过中性的抽象
和进程内接口协作，不直接引用其他模块的供应商适配器。

## 技术栈

- 全仓统一 `net11.0` / C# 15；Windows 项目使用 `net11.0-windows`。
- SDK 版本由根目录 `global.json` 固定；包版本集中放在 `Directory.Packages.props`。
- 公共编译属性放在 `Directory.Build.props`：可空引用、分析器、确定性构建、警告即错误。
- AI 默认提供商为 DeepSeek，使用 OpenAI 兼容 Chat Completions；模型、工具白名单和
  预算按 Agent 定义配置。
- Web 客户端使用 Vue 3 + Vite + TypeScript + Naive UI；K 线等金融时序图表使用
  TradingView Lightweight Charts v5，界面需保留其署名链接。

## 目录约定

```text
src/Shared/TradingStudio.Shared.*                 两端共享契约，不引用业务模块
src/Data/Reference/                               跨模块静态数据（symbols、日历）
src/Data/<Module>/                                模块专属静态数据（可选）
src/Server/<Module>/TradingStudio.<Module>.*      服务端业务模块
src/Server/Tooling/                               服务端产品工具
src/Clients/web/                                  Vue 3 + Vite + TypeScript + Naive UI + Lightweight Charts
src/Clients/desktop/TradingStudio.Client.Wpf      .NET 11 WPF
src/Clients/cli/TradingStudio.Client.Cli          .NET 11 CLI
src/Benchmarks/<Module>/                          性能门禁
src/Examples/<Module>/                            最小示例
src/Ops/<Module>/                                 部署、验证、安全等运维脚本
src/Ops/observability/                            Prometheus/Grafana/OTel 配置
src/Packages/                                     仓库内置 NuGet 包（FtdcNet.CTP）
src/Tests/Server/<Module>/                            服务端模块测试
src/Tests/Server/Architecture/                        平台级模块边界测试
src/Tests/Server/Agents/                              Agent 运行时、权限和评测
src/Tests/Server/Integration/                         跨模块集成测试
src/Tests/Clients/                                    客户端测试
docs/<Module>/                                    设计、API、运维和审核文档
```

业务模块：`MarketData`（行情）、`Strategy`（策略）、`Trading`（交易）、`Backtest`（回测）、
`Risk`（风控）、`Monitoring`（监控）、`Agents`（AI 智能体）、`Tooling`（工具）。当前已落地
`MarketData`、`Tooling/MarketData` 与 `Risk.Abstractions`/`Risk.Core` 事前风控基础内核；
`Agents` 已建立 Phase 1 骨架，但尚未加入 `TradingStudio.sln` 或参与构建；其余模块按同一模式加入，未实现前不创建空项目。
Agent 的职责、工具权限和审批边界见 [AI Agent 架构](ai-agents.md)。

## 分层与依赖方向

MarketData 的分层是后续模块的参考：

| 项目 | 直接依赖 |
| --- | --- |
| `Abstractions` | 无 |
| `Core` | `Abstractions` |
| `Aggregation` | `Abstractions`、`Core` |
| `Storage` | `Abstractions`、`Core`、`Aggregation` |
| `Persistence.DuckDB` | `Abstractions` |
| `Archive.Parquet` | `Abstractions` |
| `Consumer` | `Abstractions`、`Core` |
| `Adapters.Ctp` | `Abstractions`、`Core`、`FtdcNet.CTP` |
| `Observability` | 无业务项目依赖 |
| `Api` | `Consumer`、`Core`、`Archive.Parquet`、`Observability`、`Persistence.DuckDB` |
| `Worker` | `Abstractions`、`Core`、`Aggregation`、`Storage`、`Persistence.DuckDB`、`Archive.Parquet`、`Adapters.Ctp`、`Observability`、`Api` |

约束：

1. `TradingStudio.MarketData.Abstractions` 不依赖 LEAN、CTP 或具体数据库。
2. `Core` 只引用 `Abstractions`。
3. `FtdcNet` / `ThostFtdc` 类型只允许出现在 `Adapters.Ctp` 和 SimNow 工具中。
4. Worker 只使用 CTP 适配器的高层接口，不直接接触原生回调类型。
5. 可观测性通过 `Observability` 项目横切接入，业务代码只依赖
   `Microsoft.Extensions.Logging` 和 `System.Diagnostics.Metrics`。

以上第 1～4 条由
[`ArchitectureTests`](../../src/Tests/Server/MarketData/TradingStudio.MarketData.Architecture.Tests/ArchitectureTests.cs)
强制检查。

## 平台模块规则

1. `src/Shared` 只能被业务模块引用，不能反向引用业务模块。
2. 业务模块之间禁止直接 `ProjectReference`；跨模块类型放入 `Shared.Contracts`，
   运行时通过进程内事件或 API 协作。
3. `Backtest.Host`、`Trading.Host`、`Agents.Host` 等编排型项目可以引用多个模块；
   模块库本身保持隔离。
4. `Agents.Core`/`Agents.Abstractions` 不引用业务模块；`Agents.Host` 只通过公共 API/工具注册协作。
5. Agent 默认只读或提案；不直接访问 DuckDB/Parquet/CTP，实盘必须经 RiskPipeline 和人工审批。
6. `clients` 只引用 `Shared.Contracts` 和 API 客户端，不引用模块实现。
7. `src/Ops/` 不参与 .NET 编译；产品级工具放 `src/Server/Tooling/`。
8. 新增模块时同步更新 `src/Tests/Server/Architecture` 的平台边界断言。
9. 仓库内置 NuGet 包放 `src/Packages/`，通过根目录 `NuGet.config` 引用，不在模块内复制。

以上平台规则中可静态检查的部分由
[`PlatformArchitectureTests`](../../src/Tests/Server/Architecture/TradingStudio.Architecture.Tests/PlatformArchitectureTests.cs)
强制检查。

## MarketData 数据流

```text
CTP TD 合约发现
    ↓
订阅计划（分片、合约目录、交易日历）
    ↓
CTP MD 原生回调（含买卖 1~5 档快照）
    ↓
有界 Channel（FtdcMdSession._ticks）
    ↓
CtpMarketDataSession + CtpMarketEventNormalizer（Trade / Quote / Depth / InstrumentState）
    ↓
WorkerEventRouter
    ├─→ RawMarketDataWriter → DuckDB（market_raw_events，事实源）
    │                               ↓
    │                         MinuteBarAggregator
    │                               ↓
    │                         分钟线 / 派生线 / 质量标记 → Parquet 归档
    └─→ MarketEventHub → MarketPushService（Latest / Raw 批量、Snapshot、背压）
                               ↓
                         SignalR /hub/marketdata（WebSocket + JSON）
```

HTTP 接口负责 `/api/v1/*` 历史查询（capabilities/calendar/instruments/coverage/ticks/bars/ticks/latest）及旧端点；实时推送只使用
SignalR（`Depth=1/5`）。Worker 进程内托管 API，避免两个进程同时打开同一个 DuckDB 文件。

**当前阶段优先级（2026-12-28）**：最高优先级是保证 MarketData 实时采集稳定性与数据质量；
先完成 MarketData 专项整改 Phase 0 评审与 Phase 1（MD-01/MD-02/MD-03 及质量门禁、可观测性）修复，
其余模块后续阶段暂缓。详见 [V1.0 设计基线附录 F](TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
、[Phase 0 审计汇总](../reviews/MarketData_Phase0_审计汇总.md) 与 [V1.0 设计基线附录 I（MarketData 数据生命周期与 Phase 1 可靠性设计）](TradingStudio_Quant_Execution_Engine_V1.0_Design.md)。

## 质量门禁

- `dotnet build TradingStudio.sln -c Release`：0 警告、0 错误。
- `dotnet test TradingStudio.sln -c Release`：全量测试通过（当前 252 个）。
- `src/Benchmarks/MarketData`：性能门禁退出码 0。
- CI 在 `windows-latest` 上执行上述步骤，见
  [`.github/workflows/market-data.yml`](../../.github/workflows/market-data.yml)。

## 新增模块步骤

1. 服务端模块在 `src/Server/<Module>/` 下创建 `TradingStudio.<Module>.*` 项目，并加入
   `TradingStudio.sln` 的 `src/Server` 解决方案文件夹。
2. 客户端在 `src/Clients/<Client>/` 下创建项目，并加入 `src/Clients` 解决方案文件夹。
3. 服务端测试放 `src/Tests/Server/<Module>/`；客户端测试放 `src/Tests/Clients/`；
   运维脚本放 `src/Ops/<Module>/`；性能门禁放 `src/Benchmarks/<Module>/`；
   示例放 `src/Examples/<Module>/`。
4. 如需静态数据，共享数据放 `src/Data/Reference/`，模块专属静态数据放
   `src/Data/<Module>/`；运行时数据仍写入发布目录，不提交。文档放到 `docs/<Module>/`。
5. 模块持有的供应商 SDK 必须封装在 `*.Adapters.*` 项目中。
6. 在测试中增加架构断言，防止中性项目反向依赖适配器或 UI。
