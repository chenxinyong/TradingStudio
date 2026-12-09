# MarketData 迁移记录

## 来源

| 项目 | 内容 |
| --- | --- |
| 源目录 | `C:\Works\Github\Lean\MarketData` |
| 源仓库 | `https://github.com/chenxinyong/Lean` |
| 源分支 | `feat/marketdata-p0-stability` |
| 源提交 | `efd42eaf3df3b6be6002ea312bf71abafb345721` |
| 提交时间 | 2026-12-09 20:02:05 +08:00 |
| 迁移日期 | 2026-12-09 |
| Git 历史 | 未导入，源仓库保留完整历史；本仓库以迁移提交为起点 |

## 目标结构

| 原位置 | 新位置 |
| --- | --- |
| `MarketData/src/MarketData.*` | `src/Server/MarketData/TradingStudio.MarketData.*` |
| `MarketData/tests/MarketData.*` | `src/Tests/Server/MarketData/TradingStudio.MarketData.*` |
| `MarketData/tools/{deploy,security,validate}` | `src/Ops/MarketData/*` |
| `MarketData/tools/{rebuild,export-parquet,simnow-smoke}` | `src/Server/Tooling/MarketData/*` |
| `MarketData/benchmarks/MarketData.Benchmarks` | `src/Benchmarks/MarketData/TradingStudio.MarketData.Benchmarks` |
| `MarketData/examples/NeutralConsumer` | `src/Examples/MarketData/NeutralConsumer` |
| `MarketData/data/*` | `src/Data/Reference/*` |
| `MarketData/docs/*` | `docs/MarketData/*` |
| `MarketData/README.md` | `docs/MarketData/README.md` |
| `MarketData/CODE_REVIEW_2026-12-05.md` | `docs/MarketData/reviews/CODE_REVIEW_2026-12-05.md` |
| `MarketData/OBSERVABILITY_*.md` | `docs/MarketData/plans/OBSERVABILITY_*.md` |
| `MarketData/MarketData.sln` | `TradingStudio.sln`（重新生成） |

## 主要变更

1. 项目名、程序集名、命名空间统一加 `TradingStudio.` 前缀，例如 `MarketData.Core` → `TradingStudio.MarketData.Core`。
2. 所有项目按模块归入 `src/Server/MarketData/`、`src/Tests/Server/MarketData/` 等目录，为 Strategy、Trading、Backtest、Risk、Monitoring、Tooling 模块预留同级位置。
3. csproj 的 `ProjectReference`、`symbols.json`/`calendars` 链接、部署与验证脚本路径、文档链接全部按新布局重写。
4. 根目录新增统一的 `Directory.Build.props`、`NuGet.config`、`.gitignore` 和 README。
5. `FtdcNet.CTP 1.5.0`（MIT）放入 `src/Packages/`，`NuGet.config` 使用相对路径，GitHub Actions 不再依赖 `C:\Works\LocalNuGet`。
6. `ArchitectureTests` 改为从 `TradingStudio.sln` 定位 `src/Server/MarketData`，继续强制中性项目不依赖 LEAN/CTP。
7. CI 迁移到本仓库 `.github/workflows/market-data.yml`，路径触发器改为各模块目录。
8. Serilog `Application` 和 OTel `ActivitySource` 名称更新为 `TradingStudio.MarketData.*`；日志和追踪查询需使用新名称。
9. 2026-12-09 平台结构优化：服务端模块收拢到 `src/Server/`，客户端收拢到 `src/Clients/`，跨端契约放 `src/Shared/`；运维脚本移入 `src/Ops/MarketData/`，产品工具移入 `src/Server/Tooling/MarketData/`，静态数据移入 `src/Data/Reference/`；性能门禁移到 `src/Benchmarks/`，示例移到 `src/Examples/`，内置 NuGet 包移到 `src/Packages/`；测试目录镜像为 `src/Tests/Server/` 与 `src/Tests/Clients/`。
10. 2026-12-09 技术栈升级：全仓目标框架升级到 `net11.0`，Windows 项目使用 `net11.0-windows`，语言版本固定 C# 15；新增 `global.json` 和 `Directory.Packages.props`，ASP.NET/Extensions 包升级到 11.0.1。

## 迁移基线

在源目录执行 Release 构建与全量测试：

- 构建：0 警告 / 0 错误
- 测试：170 通过 / 0 失败
  - Architecture 5
  - Archive.Parquet 4
  - Persistence.DuckDB 16
  - Api 12
  - Ctp 133

迁移后在本仓库重新执行同一组构建与测试，结果如下。

## 迁移后验证（2026-12-09）

| 检查 | 结果 |
| --- | --- |
| 技术栈 | `net11.0` / C# 15；Windows 项目 `net11.0-windows`；SDK 11.0.100 |
| Release 构建 | 0 警告 / 0 错误 |
| 全量测试 | 170 通过 / 0 失败（Architecture 5、Parquet 4、DuckDB 16、Api 12、Ctp 133） |
| 性能门禁（20,000 ops，.NET 11） | 退出码 0 |
| `src/Ops/MarketData/deploy/publish-worker.ps1` | 发布成功；包含 Worker/Api 可执行文件、CTP/DuckDB 原生库、`data/` 与 `tools/` |
| 仓库内 NuGet 包 | `FtdcNet.CTP 1.5.0` 在独立空缓存目录中成功从 `src/Packages/` 还原 |
| 迁移完整性 | 源 250 个受控文件全部映射到新路径，21 个项目全部纳入 `TradingStudio.sln` |

## 保留的运行时标识

为避免破坏现有配置、监控、API Key 和部署，以下运行时标识保持原值：

- 配置节 `MarketData`（例如 `--MarketData:DatabasePath`）
- Prometheus 指标前缀 `marketdata_`
- `Meter` 名称 `MarketData`（Prometheus 指标因此仍为 `marketdata_*`）
- API Key scopes：`marketdata.read`、`marketdata.stream`
- Windows 服务名 `MarketDataWorker` 及其部署脚本参数
- 数据库、日志、归档、健康文件的默认相对路径
- 日志分流目录 `logs/marketdata`、`logs/ctp`、`logs/system`

## 已知后续事项

- 2027 年交易日历需在 2026-12-31 前补充到 `src/Data/Reference/calendars/`。
- `FtdcNet.CTP` 采用仓库内置 nupkg；升级版本时同步替换 `src/Packages/` 中的包并更新版本引用。
- 运行时数据库、日志、归档和健康文件默认位于发布目录下的相对路径，不在仓库内生成。
- 文档中的历史验证报告保留当时环境与路径，仅做迁移后的路径修正。
