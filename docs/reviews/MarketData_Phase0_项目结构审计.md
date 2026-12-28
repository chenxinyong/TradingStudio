# MarketData 专项整改 Phase 0 — T0-01 项目结构审计

- 审计日期：2026-12-28
- 代码基线：`feature/marketdata-reliability-v1`（基于 `main @ 7b50906`）；工作区另含尚未提交的 `run-marketdata-session.ps1` 日志编码修复（不涉及 MarketData 业务代码）
- 审计范围：`src/Server/MarketData`、`src/Tests/Server/MarketData`、`src/Benchmarks/MarketData`、Worker 配置与运维脚本
- 审计方式：静态阅读 + 构建/测试验证；未修改任何业务代码、数据库或历史数据

## 1. 结论摘要

1. MarketData 为 11 个生产项目 + 5 个测试项目 + 1 个基准项目，模块边界清晰，架构测试守护“中性内核不依赖 CTP/LEAN”“CTP 类型仅限适配器”。
2. Worker 是组合根：同时托管采集、DuckDB 写入、分钟线聚合、Parquet 归档、HTTP API、SignalR 推送与可观测性；资源与故障域集中在一个进程。
3. 数据持久化存在两套并行的“归档”路径：Worker 内部的 `ParquetArchive`（raw/bars，按合约分区，00:30 定时）与运维触发的数据湖 `LiveTickArchiver`/`HistoricalTickParquetStore`（`source=live`，按交易所/交易日分区）。两者格式、Catalog、生命周期与一致性保障不同，需要在后续设计中明确主次关系。
4. 当前仓库默认 `appsettings.json` 是开发配置（`MdShards=1`、`AutoDiscover=false`、两个示例合约）；全市场生产行为依赖外部本地配置（`collector.json` / `SIMNOW_*` 环境变量）。仓库不能独立复现生产配置，这是配置治理缺口。
5. 存在若干未被生产路径使用或仅测试使用的类型：`CtpEventPipeline`、`CtpMdShardSet`（Worker 不使用后者的会话管理，仅复用其 `GetShardIndex` 静态方法），易让审计/维护者误判真实链路。

## 2. 项目清单

### 2.1 生产项目

| 项目 | 目标框架 | 主要职责 | 直接项目引用（关键） | 文件数/行数 |
| --- | --- | --- | --- | ---: |
| `TradingStudio.MarketData.Abstractions` | `net11.0` | 事件模型、合约/行情契约、存储接口、质量标记 | 无 | 37 / ~550 |
| `TradingStudio.MarketData.Core` | `net11.0` | 事件序列、事件总线、合约目录、ID 生成、交易日历、会话日历、重连控制器 | Abstractions | 13 / ~1,700 |
| `TradingStudio.MarketData.Aggregation` | `net11.0` | 分钟 K 线聚合、派生 K 线聚合、Raw 重建、派生重建 | Abstractions、Core | 6 / ~1,100 |
| `TradingStudio.MarketData.Consumer` | `net11.0` | 进程内消费契约与 `InProcessMarketDataConsumer`（桥接 `MarketEventHub`） | Abstractions、Core | 3 / ~185 |
| `TradingStudio.MarketData.Storage` | `net11.0` | `RawMarketDataWriter`、`MinuteBarWriter`（有界队列 + 批量落库） | Abstractions、Core、Aggregation | 4 / ~435 |
| `TradingStudio.MarketData.Persistence.DuckDB` | `net11.0` | DuckDB Raw/K 线/Raw 查询存储，统一 `SemaphoreSlim` 串行化 | Abstractions、DuckDB.NET | 2 / ~1,420 |
| `TradingStudio.MarketData.Archive.Parquet` | `net11.0` | Worker 内部 Parquet 归档、数据湖 Tick Parquet 存储、Coverage Catalog、`LiveTickArchiver` | Abstractions、Parquet.Net | 9 / ~1,700 |
| `TradingStudio.MarketData.Observability` | `net11.0` | Serilog/OpenTelemetry、指标 `MarketDataMetrics`、日志富化 | 无（仅包） | 9 / ~860 |
| `TradingStudio.MarketData.Adapters.Ctp` | `net11.0` | CTP 会话/多分片/多前置、行情归一化、合约映射、重连订阅批次 | Abstractions、Core、FtdcNet.CTP | 19 / ~2,400 |
| `TradingStudio.MarketData.Api` | `net11.0-windows` | 统一历史 API `/api/v1`、旧 API、SignalR 推送、API Key、最新快照 | Consumer、Core、Archive.Parquet、Observability、Persistence.DuckDB | 28 / ~4,800 |
| `TradingStudio.MarketData.Worker` | `net11.0-windows` | 组合根/Worker 生命周期、订阅计划、健康文件、恢复、归档、质量报告 | 上述全部（除 Abstractions 外的直接引用均包含） | 19 / ~4,100 |

> 说明：任务书 3.1 列出的 9 个项目与仓库一致，但实际仓库还包含 `Abstractions`、`Api`、`Consumer`、`Observability` 四个项目；其中 `Api` 与 `Worker` 目标为 `net11.0-windows`，其余为 `net11.0`。

### 2.2 测试与基准项目

| 项目 | 测试数 | 覆盖重点 |
| --- | ---: | --- |
| `TradingStudio.MarketData.Ctp.Tests` | 151 | CTP 归一化、交易日历/会话、重连、订阅批次、分片、Worker 恢复/归档、聚合/重建、指标与日志、配置加载 |
| `TradingStudio.MarketData.Api.Tests` | 23 | `/api/v1` 历史查询、API Key、推送、事件总线、归档服务、旧 API |
| `TradingStudio.MarketData.Persistence.DuckDB.Tests` | 16 | Raw 写入/重放/checkpoint/重建、K 线与派生 K 线、Writer 排空/背压 |
| `TradingStudio.MarketData.Archive.Parquet.Tests` | 11 | Parquet 归档往返/校验、数据湖 Tick 归档、Coverage Catalog 并发 |
| `TradingStudio.MarketData.Architecture.Tests` | 5 | 依赖边界、CTP 类型隔离、合约 ID 冲突 |
| `TradingStudio.MarketData.Benchmarks` | — | 快照入队、分钟聚合、日志、Raw Writer、Raw Replay 基准与性能门禁 |

### 2.3 依赖关系（文本图）

```text
Abstractions
  ├── Core ──┬── Aggregation ── Storage
  │          ├── Consumer
  │          └── Adapters.Ctp ──(FtdcNet.CTP)
  ├── Persistence.DuckDB ──(DuckDB.NET.Data.Full 1.3.0)
  └── Archive.Parquet ──(Parquet.Net 6.1.0)

Worker ──> Abstractions, Core, Aggregation, Storage, Persistence.DuckDB,
           Adapters.Ctp, Archive.Parquet, Observability, Api
Api    ──> Consumer, Core, Archive.Parquet, Observability, Persistence.DuckDB
```

架构测试 `src/Tests/Server/MarketData/TradingStudio.MarketData.Architecture.Tests/ArchitectureTests.cs` 验证：
- 7 个中性项目不引用含 `QuantConnect`/`FtdcNet`/`CTP` 的引用；
- `Core` 只引用 `Abstractions`；
- `using CTP`/`ThostFtdc` 只允许出现在 CTP 适配器、simnow-smoke 与测试中；
- Worker 不直接使用 `CTP` 命名空间。

## 3. Worker 生命周期

`Program.cs`（`TradingStudio.MarketData.Worker/Program.cs`）：
- 使用 `WebApplication.CreateBuilder`，托管 Windows Service（`ServiceName = MarketDataWorker`）；`HostOptions.ShutdownTimeout = 60s`，`BackgroundServiceExceptionBehavior = StopHost`。
- 单例注册：`WorkerHealth`、`DuckDbRawMarketDataStore`（同时作为 `IMinuteBarStore`/`IDerivedBarStore`/`IInstrumentStore`）、`MarketEventHub(10_000)`、`ParquetArchive`、API 服务、Observability；`AddHostedService<MarketDataWorker>()`。
- 进程内 API 与 Push 服务与采集共享同一进程（`AddMarketDataApi` 注册 `InProcessMarketDataConsumer` 与 `MarketPushService`）。

`MarketDataWorker.ExecuteAsync`（`MarketDataWorker.cs`）：
1. 解析路径、加载交易日历（AutoDiscover 必须成功加载，否则抛异常，`MarketDataWorker.cs:88-92`）。
2. `_store.OpenAsync`；读取 checkpoint；创建全局 `MarketEventSequence(checkpoint ?? 0)`（`MarketDataWorker.cs:115-116`）。
3. 读取 CTP 配置/前置池，TD 合约发现 + 订阅计划 + 持久化合约目录 + 启动恢复（Range = 最近 2 天，`RecoverAsync`、`HydrateAsync`，`185-210`、`242` 行附近）。
4. 启动 `RawMarketDataWriter`（容量 `RawQueueCapacity`、批量 `BatchSize`，`217` 行）与 `MinuteBarWriter`（容量 `BarQueueCapacity`、批量 `BatchSize/10`、`rebuildDerivedBars: LiveDerivedRebuild`，`223-230` 行），创建 `WorkerEventRouter`（`235` 行）。
5. 按分片创建 `ReconnectController` 与 `CtpMarketDataSession`（`280-288` 行），逐个 `StartAsync`。
6. 进入主循环（同 `ExecuteAsync` 后半段）：每 `HealthIntervalSeconds`（默认 5s）检查停止标记文件 → 检查 Raw/Bar Writer 失败/丢弃 → 更新指标/健康快照 → 刷新合约宇宙 → 到 `ArchiveSchedule`（默认 00:30）执行归档 + 日质量报告 → `Task.Delay`。
7. 停止时：`controller.StopAsync/DisposeAsync` → `router.Flush()` → `barWriter.DisposeAsync()` → `writer.DisposeAsync()`；记录排空前后队列与写入/丢弃数。

## 4. CTP 会话与订阅结构

- **前置池**：`CtpMdFrontPool` 接收 `ResolveMdFronts` 的顺序列表，`GetFront(shardIndex, generation)` 轮换；生产本机配置为 3 个前置（`30011/30012/30013`），仓库 `appsettings.json` 不含前置。
- **分片**：Worker 直接按 `0..shardCount-1` 创建 `ReconnectController`，不使用 `CtpMdShardSet` 的会话集合；每个分片共享同一个 `MarketEventSequence` 与 `InstrumentCatalog`。
- **连接/重连**：`ReconnectController.RunAsync` 循环 `sessionFactory → ConnectAsync → SubscribeWithRetryAsync → ReadAsync`；异常后 `Disconnected` 状态、指数退避（初始 2s、最大 60s、稳定 60s 重置进度）；每次重连递增 generation，选择前置池下一个前置。`FtdcMdSession` 登录超时 30s，订阅批次大小 100、单批超时 15s、批次间隔 200ms。
- **回调线程**：`FtdcMdSession` 在 `OnRtnDepthMarketData` 回调里构造 `CtpTickSnapshot` 并 `TryWrite` 到容量 100,000 的 `_ticks` Channel；不执行数据库或阻塞等待。
- **归一化**：`CtpMarketDataSession.ReadAsync` 消费 `_session.ReadAsync`，经 `CtpMarketEventNormalizer` 校验合约映射、交易时段、交易日、按合约 exchangeTime 单调性，然后每个快照生成 Trade/Quote/Depth(2–5 档，如果非零)/InstrumentState 事件。`OutOfSession` 静默跳过，不计入连续拒绝；其他拒绝累计达到 `MaxConsecutiveRejections`（默认 100）触发 `InvalidDataException` → 重连。
- **生产路径未使用**：`CtpEventPipeline` 仅在 `CtpMarketEventNormalizerTests.cs` 使用（`142`、`163` 行）；`CtpMdShardSet` 仅被 `SimNowSmoke` 工具与测试使用，Worker 只用其静态 `GetShardIndex`。

## 5. DuckDB 连接与事务管理

`DuckDbRawMarketDataStore`（`DuckDbRawMarketDataStore.cs`）：
- **单一连接 + 单一 `SemaphoreSlim(1,1) _gate`**（`:24`），所有读写方法（`OpenAsync`、`WriteRawBatchAsync:147`、`ReplayAsync:203`、`UpsertMinuteBarsAsync:425`、`ReadMinuteBarsAsync:452`、`ReplaceDerivedBarsAsync`/`ReadDerivedBarsAsync:624`、`CheckpointAsync:691` 等）均通过该 gate 串行访问同一 `DuckDBConnection`。
- 表结构：`market_raw_events`（PK `(instrument_id, event_sequence, event_kind)`，`:70`）、`market_checkpoints`、`market_instruments`、`market_bars_1m`（PK `(instrument_id, start_time)`）、`market_bars_derived`（PK `(instrument_id, resolution, start_time)`）。
- Raw 写入：`WriteRawBatchAsync` 在一个事务内用 Appender 写入全部事件，计算 `maxSequence` 并写 checkpoint，然后 `CommitAsync`（`:187-192`）；`_lastCheckpointSequence` 在提交后才更新。重启时 `ReadCheckpointCoreAsync` 取 checkpoint 表与 `MAX(market_raw_events.event_sequence)` 的较大值（`:768-786`）。
- K 线写入：`UpsertMinuteBarsAsync` 每批一个事务、逐条执行 `INSERT ... ON CONFLICT DO UPDATE`；`ReplaceMinuteBarsAsync`/`ReplaceDerivedBarsAsync` 为删除区间 + 插入，单事务。
- 序列化存储的锁语义问题（详见并发审计与汇总）：`ReplayAsync`、`ReadMinuteBarsAsync`、`ReadDerivedBarsAsync` 在 `yield return` 期间持续持有 `_gate`，会阻塞 Raw/Bar 写入。

`DuckDbHistoricalLakeQueryStore`（`Persistence.DuckDB`，供 `/api/v1` 历史查询）：
- 每次查询新建独立内存 DuckDB 连接读取数据湖 Parquet（`DuckDbHistoricalLakeQueryStore.cs:73` 注释与 `OpenConnection`），不共享 Worker 的 DuckDB 连接/gate。
- 与 Worker 同进程运行，CPU/内存与文件 IO 无隔离；`HistoricalMarketDataQueryService` 的查询超时由配置 `QueryTimeoutSeconds` 控制（默认 20s）。

## 6. Parquet 文件管理

两套独立实现：

1. **Worker 内部归档 `ParquetArchive`**
   - 路径：`raw/trading_day=yyyy-MM-dd/instrument_id=<id>/data-v1.parquet`、`bars/trading_day=.../resolution=<R>/instrument_id=<id>/data-v1.parquet`。
   - `WritePartitionAsync`：写 `<path>.tmp` → `File.Move(tmp, path, overwrite:true)` → 计算 SHA256/大小 → `UpsertCatalogAsync` 更新 `archive-catalog.json`（整文件读改写，进程内 `_gate` 串行）。Catalog 写入与文件提交不是同一事务。
   - 归档入口 `WorkerArchiveService.ArchiveDayAsync`（由 Worker 主循环调用，`MarketDataWorker.cs:718`）：对每个合约 `ReplayAsync` 取 Raw → `WriteRawAsync`；读取分钟线/派生线 → `WriteBarsAsync`；最后逐条 `VerifyEntryAsync`。
   - 归档游标：`archive-state.txt`（`WorkerArchiveService.cs:51-78`），在 `ArchiveDayAsync` 返回后写游标（`MarketDataWorker.cs:760-763`）；非周末日期即使 `partitionCount == 0` 也推进游标（`772-777` 行）。
2. **数据湖归档 `HistoricalTickParquetStore` + `LiveTickArchiver`**
   - 路径：`ticks/source={source}/exchange={EX}/trading_day={yyyy-MM-dd}/ticks.parquet`；每行是合并后的五档快照（`HistoricalTickRow`，46 列，`SchemaVersion=1`）。
   - `WriteAsync`：若目标已存在则先读入并合并，以 `(InstrumentId, ExchangeTimeUtc, Sequence)` 去重，再整体写临时文件（`{path}.{pid}.{guid}.tmp`）并 `File.Move(temp, path, true)`；`finally` 清理残留临时文件。
   - `LiveTickArchiver.ArchiveAsync` 按交易所循环归档，全部交易所完成后调用 `CoverageCatalogStore.UpsertAsync` 更新 `catalog/coverage.json`；Coverage Catalog 使用跨进程锁文件（`coverage.json.lock`，60s 超时，`FileShare.None`）。
   - 运维脚本 `run-marketdata-session.ps1` 在 Worker 停止后调用 `lake-cli archive-live --start StopAt-5min --end StopAt+10min`（`594-624` 行）；2026-12-28 该步骤耗时约 27 分 47 秒（见测试与性能基线）。

## 7. 后台任务与定时任务

| 任务 | 位置 | 触发 | 用途/备注 |
| --- | --- | --- | --- |
| Worker 健康/主循环 | `MarketDataWorker.cs:473-783` | 每 5s（`HealthIntervalSeconds`） | 停止标记检查、Writer 失败/丢弃检查、健康快照、指标、新鲜度、归档/质量报告 |
| 合约宇宙刷新 | `MarketDataWorker.cs` `RefreshUniverseAsync` | AutoDiscover 且非交易时段，每 30 分钟 | 更新订阅计划；订阅变更异步应用 |
| 启动恢复 | `WorkerRecoveryService.RecoverAsync/HydrateAsync` | Worker 启动 | 最近 2 天 Raw 重建分钟线/派生线并注入活跃分钟累计基线 |
| 内部归档 + 日质量报告 | `MarketDataWorker.cs:686-780` | 每天 `ArchiveSchedule`（默认 00:30） | 在健康主循环内联执行；归档后生成质量 JSON 到 `QualityReportPath` |
| 数据湖归档/质量检查/会话报告 | `src/Ops/MarketData/validate/run-marketdata-session.ps1` | 会话结束后 | 调 Lake CLI `archive-live`、`check-marketdata.py`，生成周期摘要、证据、session-report |
| 周期摘要 | 运维采集脚本（`collect-marketdata-evidence.ps1` / scheduler） | 每 30 分钟 | 读取 `/metrics`、健康、证据写 `summaries/` |
| 调度器 | `src/Ops/MarketData/schedule/run-scheduled-session.ps1` | Windows 计划任务 08:40（日盘）/20:40（夜盘） | 交易日历判断、调用会话编排脚本 |

## 8. 配置项与默认值

`appsettings.json`（仓库默认，开发/最小配置）：

| 配置 | 默认值 | 说明/风险 |
| --- | --- | --- |
| `MarketData:DatabasePath` | `data\market-data.duckdb` | 相对 `AppContext.BaseDirectory` |
| `MarketData:HealthPath` | `health\worker.json` | 原子写临时文件 + 替换 |
| `MarketData:MdShards` | `1` | 仓库默认非全市场；生产通过本地配置覆盖 |
| `MarketData:Instruments` | `["rb2612","au2612"]` | 示例合约 |
| `MarketData:AutoDiscover` | `false` | 生产开启后必须提供交易日历 |
| `MarketData:RawQueueCapacity` / `BarQueueCapacity` | `100000` / `10000` | Channel `DropWrite`，满即丢 |
| `MarketData:BatchSize` | `2000`（分钟线批量 `BatchSize/10 = 200`） | Raw Writer 批量；Bar Writer 批量 |
| `MarketData:LiveDerivedRebuild` | `true` | **每次分钟线 flush 后重建每个受影响合约当日派生线**；全市场高负载风险（2026-12-28 验证运行本地覆盖为 `false`，见 `worker-console-084556.log`） |
| `MarketData:HealthIntervalSeconds` | `5` | 健康循环周期 |
| `MarketData:StaleTickGraceSeconds` / `BarStaleGraceSeconds` | `120` / `120` | 健康新鲜度阈值 |
| `MarketData:ReconnectInitialMilliseconds` / `MaximumMilliseconds` / `StableResetSeconds` | `2000` / `60000` / `60` | 指数退避 |
| `MarketData:SubscriptionBatchSize` / `TimeoutSeconds` / `BatchIntervalMilliseconds` | `100` / `15` / `200` | 订阅确认 |
| `MarketData:ArchiveSchedule` | `00:30` | 在健康主循环内联执行归档 |
| `MarketData:ArchivePath` | `archive` | 内部 Parquet 归档根目录 |
| `MarketDataApi:LakeRoot` | `C:\MarketData\lake` | 历史 API 数据湖 |
| `MarketData:AllowContractCacheFallback` | `true` | 合约缓存回退 |
| `Serilog:Path` / `RetentionDays` | `logs` / `14` | 日志滚动 100MB/文件 |
| `ApiKey:Enabled` | `false` | 本地 API 默认无认证；仅绑定 `http://127.0.0.1:5080` |
| `MarketPush:*` | `FlushTick=25ms`、`LatestBatchInterval=100ms`、`RawBatchInterval=50ms`、`OutboundQueueBatches=16`、`MaxRawQueueLength=2000` | 推送合并与队列 |

凭据加载：`WorkerOptionsLoader` 按 `配置 → 环境变量（SIMNOW_* / SIMNOW_MD_FRONTS 等）→ 本地 %LOCALAPPDATA%\FtdcNet.CTP\collector.json` 读取；密码/AuthCode 不在仓库中；`CtpSettings.ToString()` 对密码/AuthCode 脱敏。审计中未打印本地配置内容。

## 9. 测试项目覆盖范围

见 `MarketData_Phase0_测试与性能基线.md`。结构层面确认：
- 有专门架构边界测试，但只覆盖 csproj 引用与 `using CTP` 文本；不覆盖“Worker 不直接依赖 Api 内的 Push 实现”、“Persistence 只允许被 API/Worker 引用”等更强边界。
- 无脚本测试（`src/Ops/MarketData/**/*.ps1`、`check-marketdata.py` 无自动化测试；本次审计期间已发现并修复的 `session-report` 中文日志漏计即为该类缺陷）。
- 无 CTP 原生回调/真实前置集成测试；`FtdcMdSession` 本身无单元测试。

## 10. 结构层面发现与建议

| ID | 发现 | 严重度 | 建议（Phase 1 及以后） |
| --- | --- | --- | --- |
| S-01 | Worker 同时承担采集、DuckDB 写入、归档、API 历史查询与 SignalR 推送；归档/查询在进程内无资源隔离 | P1 | Phase 1 先量化混合负载基线；不稳定时按 V1.0 计划拆分只读查询/API 进程 |
| S-02 | 两套 Parquet 归档并存（内部 `ParquetArchive` 与数据湖 `HistoricalTickParquetStore`），Catalog/校验/游标语义不同 | P1 | 明确主归档路径与职责边界；至少统一“文件提交 → Catalog → 校验”状态模型 |
| S-03 | 生产配置外部化（本地 `collector.json`+环境变量），仓库默认值与生产差异大 | P1 | 提供无凭据的配置模板/校验工具，并在启动日志中记录非敏感配置摘要（已有部分） |
| S-04 | `CtpEventPipeline` 未被生产使用；`CtpMdShardSet` 仅工具使用 | P2 | 标注/清理或纳入实际路径，避免误读；不作为 Phase 1 优先项 |
| S-05 | 归档在健康主循环内联执行，`ArchiveSchedule=00:30` 与夜盘重叠 | P0 | Phase 1 将归档移出健康循环或限制锁持有范围（见并发审计 MD-01/07） |
| S-06 | `LiveDerivedRebuild=true` 默认值会在每次分钟线 flush 后全量重建当日派生线 | P1 | 全市场配置默认关闭或改为收盘/按需重建，并在启动日志打印生效值（配置摘要需补充） |

## 11. 复核结论

- 项目结构清晰，符合仓库约定（`src/Server/<Module>/TradingStudio.<Module>.*`），模块边界测试通过。
- 主要结构风险集中在 Worker 单进程承担全部职责、两套归档并存、配置外部化和归档/派生重建的默认行为。
- 本报告只做结构审计，具体并发/持久化、链路、数据模型与基线见其余四份 Phase 0 报告。
