# TradingStudio 仓库说明

> 最后更新：2026-12-09

TradingStudio 是个人量化交易平台，目标是把行情采集、策略、交易、回测、风控、监控、
工具和 AI Agent 放在同一个可审计、可复现的模块化仓库中。

## 1. 项目定位

平台优先解决以下问题：

- **行情基础设施**：CTP 行情接入、原始 Tick 落库、分钟/派生 K 线、Parquet 归档、
  HTTP 查询和 SignalR 实时推送。
- **模块化演进**：Strategy、Trading、Backtest、Risk、Monitoring 和 Agents 按统一边界加入，
  不把供应商 SDK 或数据库实现泄漏到核心层。
- **AI 辅助决策**：市场研究、策略分析、回测解释、风险监控和复盘由 Agent 提供建议，
  但不直接持有账户、不直接下单、不绕过风控。
- **单仓可运维**：源码、测试、静态数据、基准、脚本和文档放在同一仓库，构建与验证可重复。

非目标：

- 不做多租户 SaaS。
- 不让模型直接读写 DuckDB/Parquet 或调用 CTP 交易接口。
- 不在客户端保存模型或交易密钥。
- 不把 AI 输出当作事实、风控结论或自动交易指令。

## 2. 当前状态

| 部分 | 目录 | 状态 |
| --- | --- | --- |
| 行情 MarketData | `src/Server/MarketData/` | 已实现 |
| 产品工具 Tooling | `src/Server/Tooling/MarketData/` | 已实现 |
| AI Agents | `src/Server/Agents/` | Phase 1 骨架，未加入解决方案 |
| 风控 Risk | `src/Server/Risk/` | 基础内核（RiskPipeline、审批校验、预占账本） |
| 策略 / 交易 / 回测 / 监控 | `src/Server/<Module>/` | 预留 |
| CLI 客户端（`tscli`） | `src/Clients/cli/` | 已实现（NativeAOT） |
| Web / WPF 客户端 | `src/Clients/web/`、`src/Clients/desktop/` | 预留 |
| 测试 | `src/Tests/` | 全量测试 250 个通过 |
| 性能门禁 | `src/Benchmarks/MarketData/` | 已接入 CI |
| 运维脚本 | `src/Ops/MarketData/` | 发布、验证、安全检查 |
| 可观测性配置 | `src/Ops/observability/` | Prometheus / Grafana / OTel |

解决方案 [TradingStudio.sln](../TradingStudio.sln) 当前包含 30 个项目：22 个源代码/示例/基准项目
和 8 个测试项目。Agents 骨架项目暂不在解决方案中，不参与构建。

当前质量基线：

- Release 构建：0 警告 / 0 错误。
- 全量测试：250 通过 / 0 失败。
- 性能门禁：退出码 0。

## 3. 快速开始

环境要求：

- Windows 10/11 x64（CTP 和 DuckDB 原生库为 win-x64）。
- .NET 11 SDK；版本由 [global.json](../global.json) 固定为 `11.0.100`。
- CTP 凭据只通过 `SIMNOW_*` 环境变量或命令行传入。
- AI 功能启用时，DeepSeek 密钥只通过服务端 `DEEPSEEK_API_KEY` 提供。

构建与测试：

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

运行 MarketData Worker：

```powershell
$env:SIMNOW_BROKER_ID = "9999"
$env:SIMNOW_USER_ID = "<user>"
$env:SIMNOW_PASSWORD = "<password>"
$env:SIMNOW_MD_FRONT = "tcp://<md-host>:<port>"
$env:SIMNOW_TD_FRONT = "tcp://<td-host>:<port>"
$env:SIMNOW_APP_ID = "simnow_client_test"
$env:SIMNOW_AUTH_CODE = "0000000000000000"

dotnet run --project src/Server/MarketData/TradingStudio.MarketData.Worker
```

Worker 默认监听 `http://127.0.0.1:5080`，提供：

- `GET /health`、`GET /metrics`
- `GET /api/schema`、`GET /api/instruments`
- `GET /api/bars`、`GET /api/archive/bars`
- SignalR `/hub/marketdata`

性能门禁：

```powershell
dotnet run --project src/Benchmarks/MarketData/TradingStudio.MarketData.Benchmarks `
  --configuration Release -- 20000
```

发布 Windows Worker：

```powershell
.\src\Ops\MarketData\deploy\publish-worker.ps1
```

## 4. 仓库结构

```text
TradingStudio/
├─ TradingStudio.sln
├─ Directory.Build.props            # net11.0、C# 15、分析器、警告即错误
├─ Directory.Packages.props         # 集中 NuGet 版本
├─ NuGet.config                     # src/Packages + nuget.org
├─ global.json                      # SDK 11.0.100
├─ src/
│  ├─ Shared/                       # 两端共享契约、领域、基础设施
│  ├─ Data/
│  │  └─ Reference/                 # symbols.json、2026 交易日历
│  ├─ Server/
│  │  ├─ MarketData/                # 行情模块
│  │  ├─ Agents/                    # AI Agent 骨架
│  │  ├─ Strategy/ Trading/ Backtest/ Risk/ Monitoring/
│  │  └─ Tooling/MarketData/        # Rebuild、Export.Parquet、SimNowSmoke
│  ├─ Clients/
│  │  ├─ web/                       # Vue 3 + Vite + TypeScript + Naive UI + Lightweight Charts（预留）
│  │  ├─ desktop/                   # WPF（预留）
│  │  └─ cli/                       # CLI（tscli，NativeAOT）
│  ├─ Benchmarks/MarketData/        # 性能门禁
│  ├─ Examples/MarketData/          # NeutralConsumer 示例
│  ├─ Ops/
│  │  ├─ MarketData/                # deploy、security、validate
│  │  └─ observability/             # Prometheus、Grafana、OTel
│  ├─ Packages/                     # FtdcNet.CTP 1.5.0（MIT）
│  └─ Tests/
│     ├─ Server/
│     └─ Clients/
├─ docs/
│  ├─ README.md                     # 文档索引
│  ├─ repository.md                 # 本文件
│  ├─ architecture/
│  └─ MarketData/
└─ .github/workflows/
```

目录约定：

- 服务端模块放 `src/Server/<Module>`，客户端放 `src/Clients/<Client>`。
- 共享契约放 `src/Shared`，不得引用业务模块。
- 测试放 `src/Tests`，镜像服务端/客户端模块。
- 静态数据放 `src/Data/Reference`；运行时数据写入发布目录，不提交。
- 运维脚本放 `src/Ops`；性能门禁放 `src/Benchmarks`；示例放 `src/Examples`。
- 文档放 `docs/`，历史计划、审核和验证记录保留原始结论，路径随仓库布局同步。

## 5. 模块说明

### MarketData

完整的 CTP 行情采集和查询链路：

1. CTP TD 发现合约，生成订阅计划。
2. CTP MD 回调归一化为 Trade、Quote、InstrumentState。
3. 有界 Channel 解耦采集和写入。
4. Raw Tick 写入 DuckDB（事实源）。
5. 聚合分钟线、派生 K 线，写入质量标记。
6. 按交易日、周期和合约归档为 Parquet。
7. Worker 进程内托管 HTTP API 和 SignalR Hub。

关键项目：

- `Abstractions`：契约、标识、日历、质量类型，不依赖供应商。
- `Core`：合约目录、会话、时间与领域逻辑。
- `Aggregation`：分钟线和派生线聚合。
- `Persistence.DuckDB`：DuckDB 存储。
- `Archive.Parquet`：Parquet 归档。
- `Adapters.Ctp`：唯一允许接触 `FtdcNet`/`ThostFtdc` 的项目。
- `Consumer`、`Api`、`Worker`：查询服务、HTTP/SignalR 和宿主。

### Strategy / Trading / Backtest / Risk / Monitoring

当前为预留模块，按 MarketData 的分层模式加入：

- 中性契约与核心逻辑不依赖 CTP、DuckDB 或 UI。
- 供应商实现放入 `*.Adapters.*`。
- 编排项目可以引用多个模块；模块库之间不直接引用实现。

### Agents

AI 是平台的一等能力。设计见 [AI Agent 架构](architecture/ai-agents.md)。

- 角色：MarketResearch、StrategyAnalysis、Backtest、TradingAssistant、
  RiskMonitoring、PostTradeReview。
- 默认提供商：DeepSeek，默认模型 `deepseek-v4-pro`；高频任务使用 `deepseek-flash`。
- 接口：`https://api.deepseek.com` 的 OpenAI 兼容 Chat Completions，SSE 流式输出和
  Function Calling。
- 认证：服务端 `DEEPSEEK_API_KEY`，不进入客户端、仓库、提示词或日志。
- Agent 默认只读或提案；没有 `execute_live`。
- 所有工具调用必须经过白名单、权限、预算、超时和审计。
- 当前仅建立 Abstractions/Core 骨架，DeepSeek Provider、Host API 和 MarketResearchAgent
  仍待实现，暂不参与解决方案构建。

### Clients

- Web：Vue 3 + Vite + TypeScript + Naive UI，K 线使用 Lightweight Charts v5，使用 OpenAPI 生成类型。
- Desktop：.NET 11 WPF。
- CLI：.NET 11 Console，NativeAOT，命令 `tscli`，见 [docs/cli/README.md](cli/README.md)。

客户端只引用 `Shared` 契约和 API 客户端，不引用模块内部项目，不直接调用模型 API。

## 6. 数据与存储

- **DuckDB**：实时采集的事实源和查询数据库；单写进程约束。
- **Parquet**：按交易日、周期、合约分区的历史归档。
- **静态参考数据**：`src/Data/Reference/symbols.json` 和 `calendars/2026.json`、`calendars/2027.json`。
- **运行时数据**：DuckDB、Parquet、日志、健康文件、质量报告；默认位于发布目录，
  不提交仓库。
- **Agent 运行时数据**：`src/Data/Agents/` 下的会话、审计、报告和记忆，已被 `.gitignore` 排除。

交易日历必须显式维护，不用“周一到周五减节假日”在运行时推导。2026、2027 年日历已录入；
2028 年日历需在 2027-12-31 前补充，否则调度器会报错退出。

## 7. 安全边界

- CTP 凭据只通过 `SIMNOW_*` 环境变量或命令行传入，不写入 appsettings、脚本或日志。
- API Key 使用哈希配置；客户端通过 `X-API-Key` 或 SignalR access token 传递。
- DeepSeek 密钥只在 Agents.Host 服务端使用。
- Agent 工具输出、新闻、网页和日志均视为不可信数据，不能覆盖系统提示词或权限策略。
- 交易提案必须经过确定性 RiskPipeline 和人工审批；V1 不实现自动实盘。
- 审计记录包含 Agent、模型、工具调用、token、费用和耗时；敏感字段脱敏。

## 8. 工程约定

1. `src/Shared` 不引用业务模块；业务模块可以引用 Shared。
2. 业务模块之间禁止直接 `ProjectReference`；跨模块通过共享契约、事件或 API。
3. `Agents.Abstractions`/`Agents.Core` 不引用业务模块；`Agents.Host` 是组合根。
4. 中性项目不得引用 CTP、DuckDB、Parquet 或 UI 类型，架构测试强制检查。
5. 包版本集中在 `Directory.Packages.props`；编译属性集中在 `Directory.Build.props`。
6. 仓库内置包放 `src/Packages`，由根目录 `NuGet.config` 引用。
7. 运维脚本放 `src/Ops`，产品工具放 `src/Server/Tooling`，两者不混用。
8. 文档变更同步更新相对链接、文档索引、CI 路径和解决方案。

## 9. 质量门禁

- Release 构建 0 警告 / 0 错误。
- 全量测试通过（当前 250 个）。
- 性能门禁退出码 0。
- 架构测试检查中性项目依赖边界、CTP 类型隔离和 Worker 高层 API 约束；平台架构测试检查跨模块引用、Shared/客户端依赖方向和供应商包隔离。
- CI 在 `windows-latest` 上执行 restore、build、test 和 benchmark，见
  [.github/workflows/market-data.yml](../.github/workflows/market-data.yml)。

## 10. 文档

- [文档索引](README.md)
- [测试规范](testing.md)
- [平台架构与模块约定](architecture/overview.md)
- [AI Agent 架构与安全边界](architecture/ai-agents.md)
- [MarketData 模块说明](MarketData/README.md)
- [可观测性部署与运维](MarketData/observability/README.md)
- [SimNow 验证手册](MarketData/observability/runbook.md)
- [迁移记录](../MIGRATION.md)

## 11. 已知限制

- 交易、回测、策略和监控模块尚未实现；风控仅实现事前 `RiskPipeline` 基础内核（规则检查、审批绑定校验、进程内预占账本），尚未接入交易执行与实时/实盘宿主。
- Web、WPF 客户端尚未实现；CLI（`tscli`）已实现历史查询、日历查询与只读冒烟测试，尚不支持实时推送。
- Agents 仅为 Phase 1 骨架，尚未接入解决方案和运行时。
- `symbols.json` 仍是静态参考，不是 Worker 的运行时品种目录。
- 运行时 DuckDB 默认单写进程；不能同时启动两个写同一数据库的 Worker。
