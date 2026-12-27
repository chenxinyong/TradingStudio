# TradingStudio

TradingStudio 个人量化交易平台：行情采集、策略、交易执行、回测、风控、监控和工具统一在一个模块化单仓中。

## 模块

| 模块 | 目录 | 说明 | 状态 |
| --- | --- | --- | --- |
| 行情 | `src/Server/MarketData/` | CTP 行情采集、DuckDB/Parquet 存储、分钟/派生 K 线、HTTP/SignalR API | 已实现 |
| 策略 | `src/Server/Strategy/` | 信号生成与多策略聚合 | 预留 |
| 交易 | `src/Server/Trading/` | CTP 交易执行、订单与持仓管理 | 预留 |
| 回测 | `src/Server/Backtest/` | 历史回放、模拟撮合与绩效统计 | 预留 |
| 风控 | `src/Server/Risk/` | 硬性风控与可配置风控规则 | 基础内核（RiskPipeline） |
| 监控 | `src/Server/Monitoring/` | 平台健康、告警、指标和运行看板 | 预留 |
| AI Agents | `src/Server/Agents/` | 市场研究、策略分析、交易/回测、风控监控、复盘 Agent（默认 DeepSeek） | Phase 1 骨架 |
| 工具 | `src/Server/Tooling/` | 数据重建、导出、SimNow 诊断等产品工具 | 已实现 |

## 客户端

| 客户端 | 目录 | 技术栈 | 状态 |
| --- | --- | --- | --- |
| Web | `src/Clients/web/` | Vue 3 + Vite + TypeScript + Naive UI + Lightweight Charts | 预留 |
| Desktop | `src/Clients/desktop/` | .NET 11 + WPF | 预留 |
| CLI | `src/Clients/cli/` | .NET 11 Console（NativeAOT，tscli） | 已实现 |

客户端统一通过 `Agents.Host` 接入 AI 能力，不直接持有 DeepSeek API Key，也不直接调用模型 API。

## 目录结构

```text
TradingStudio/
├─ TradingStudio.sln
├─ global.json                      # SDK 11.0.100
├─ Directory.Build.props            # net11.0、C# 15、统一分析器
├─ Directory.Packages.props         # 集中 NuGet 版本
├─ NuGet.config                     # src/Packages 内置包 + nuget.org
├─ src/
│  ├─ Shared/                       # 两端共享契约、领域、基础设施、可观测性
│  ├─ Data/
│  │  └─ Reference/                 # symbols.json、交易日历
│  ├─ Server/
│  │  ├─ MarketData/                # 行情模块
│  │  ├─ Strategy/                  # 策略模块（预留）
│  │  ├─ Trading/                   # 交易模块（预留）
│  │  ├─ Backtest/                  # 回测模块（预留）
│  │  ├─ Risk/                      # 风控模块（基础内核）
│  │  ├─ Monitoring/                # 监控模块（预留）
│  │  ├─ Agents/                    # AI 智能体（规划）
│  │  └─ Tooling/MarketData/        # 重建、导出、SimNow 工具
│  ├─ Clients/
│  │  ├─ web/                       # Vue 3
│  │  ├─ desktop/                   # WPF
│  │  └─ cli/                       # CLI
│  ├─ Benchmarks/MarketData/        # 性能门禁
│  ├─ Examples/MarketData/          # NeutralConsumer 示例
│  ├─ Ops/
│  │  ├─ MarketData/{deploy,security,validate}
│  │  └─ observability/             # Prometheus/Grafana/OTel 配置
│  ├─ Packages/                     # FtdcNet.CTP 1.5.0（MIT）
│  └─ Tests/
│     ├─ Server/
│     │  ├─ MarketData/             # 行情测试
│     │  ├─ Architecture/           # 平台边界测试
│     │  ├─ Agents/                 # Agent 测试与评测（预留）
│     │  ├─ Shared/                 # 共享层测试（预留）
│     │  └─ Integration/            # 跨模块集成测试（预留）
│     └─ Clients/                   # 客户端测试
├─ docs/
│  ├─ architecture/
│  └─ MarketData/
└─ .github/workflows/
```

## 技术栈

- .NET 11 / C# 15；Windows 项目使用 `net11.0-windows`。
- `global.json` 固定 SDK `11.0.100`，`rollForward: latestFeature`。
- `Directory.Packages.props` 集中管理 NuGet 版本。
- `Directory.Build.props` 统一可空引用、分析器、确定性构建和警告即错误。
- Vue 3 + Vite + TypeScript + Naive UI，K 线使用 TradingView Lightweight Charts v5；WPF 与 CLI 使用 .NET 11。
- CTP 通过 `FtdcNet.CTP 1.5.0`（MIT，内置在 `src/Packages/`）。
- AI 默认接入 DeepSeek（OpenAI 兼容 Chat Completions），默认模型 `deepseek-v4-pro`；
  密钥只从服务端 `DEEPSEEK_API_KEY` 读取。

## 环境要求

- Windows 10/11 x64（CTP 与 DuckDB 原生库为 win-x64）
- .NET 11 SDK
- CTP 凭据只通过 `SIMNOW_*` 环境变量或命令行传入，不写入仓库
- DeepSeek 密钥只通过服务端 `DEEPSEEK_API_KEY` 环境变量提供，不进入客户端或仓库

## 构建与测试

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

当前基线：.NET 11 Release 构建 0 警告 / 0 错误，252 个测试通过。

## 运行 Worker

```powershell
$env:SIMNOW_BROKER_ID = "9999"
$env:SIMNOW_USER_ID = "<user>"
$env:SIMNOW_PASSWORD = "<password>"
$env:SIMNOW_MD_FRONT = "tcp://182.254.243.31:40011"
$env:SIMNOW_TD_FRONT = "tcp://182.254.243.31:40001"
$env:SIMNOW_APP_ID = "simnow_client_test"
$env:SIMNOW_AUTH_CODE = "0000000000000000"

dotnet run --project src/Server/MarketData/TradingStudio.MarketData.Worker
```

Worker 默认在 `http://127.0.0.1:5080` 提供 `/health`、`/metrics`、`/api/schema`、`/api/instruments`、`/api/bars`、`/api/archive/bars`、统一历史查询 `/api/v1/*`（capabilities、calendar、instruments、coverage、ticks、bars）和 SignalR `/hub/marketdata`。

发布 Windows 包：

```powershell
.\src\Ops\MarketData\deploy\publish-worker.ps1
```

## 依赖规则

- 服务端模块放 `src/Server/<Module>`，客户端放 `src/Clients/<Client>`，两端共享契约放 `src/Shared/`。
- 静态参考数据放 `src/Data/Reference/`；仓库内置 NuGet 包放 `src/Packages/`；测试放 `src/Tests/`；运行时数据库、日志、归档和质量报告写入发布目录，不提交到仓库。
- `src/Shared` 不引用任何业务模块；业务模块可以引用 Shared。
- 业务模块之间不直接引用实现，跨模块通过共享契约、进程内事件或 API。
- `Agents.Core`/`Agents.Abstractions` 不引用业务模块；`Agents.Host` 作为组合根注册工具。
- Agent 不直接访问 DuckDB/Parquet/CTP，默认只读或提案；实盘下单必须经过 RiskPipeline 和人工审批。
- WPF/CLI 只引用共享契约和 API 客户端，不引用模块内部项目。
- Vue 使用 OpenAPI 生成类型，不手工复制 DTO。
- 运维脚本放 `src/Ops/`，性能门禁放 `src/Benchmarks/`，示例放 `src/Examples/`；产品工具放 `src/Server/Tooling/`。

## 文档

- [文档索引](docs/README.md)
- [仓库说明](docs/repository.md)
- [平台架构与模块约定](docs/architecture/overview.md)
- [AI Agent 架构与安全边界](docs/architecture/ai-agents.md)
- [MarketData 模块说明](docs/MarketData/README.md)
- [实时推送 V1.1 简化方案](docs/MarketData/TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md)
- [可观测性部署与运维](docs/MarketData/observability/README.md)
- [SimNow 验证手册](docs/MarketData/observability/runbook.md)
- [迁移记录](MIGRATION.md)
