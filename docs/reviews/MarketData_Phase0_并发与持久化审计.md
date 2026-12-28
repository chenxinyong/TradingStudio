# MarketData 专项整改 Phase 0 — T0-03 并发与持久化审计

- 审计日期：2026-12-28
- 代码基线：`feature/marketdata-reliability-v1`（`main @ 7b50906` + 未提交运维脚本修复）
- 审计方式：静态调用关系审计 + 临时程序并发实验（位于 `%TEMP%\md-gate-exp`，不在仓库内）+ 现有 16 个持久化测试复核
- 未修改任何业务代码、数据库或历史数据

## 1. 同步原语清单

| # | 原语 | 位置 | 保护对象 | 持锁/等待范围 | 风险点 |
| --- | --- | --- | --- | --- | --- |
| 1 | `SemaphoreSlim _gate(1,1)` | `DuckDbRawMarketDataStore.cs:24` | 单一 DuckDB 连接/事务 | 整个方法；**ReplayAsync/ReadMinuteBarsAsync/ReadDerivedBarsAsync 在 `yield return` 异步枚举期间持续持有** | 长读阻塞所有写；健康循环读 checkpoint 也被阻塞 |
| 2 | `SemaphoreSlim _sessionGate(1,1)` | `ReconnectController.cs:16` | 会话创建/订阅变更/会话释放 | 连接+订阅期间；`ApplySubscriptionsAsync` 增量订阅/退订期间；finally 释放 | 读循环不持锁；订阅变更与读循环可并发（session 自身线程安全由 TCS/ConcurrentDictionary 提供） |
| 3 | `lock(_subscriptionLock)` | `ReconnectController.cs:15` | `_subscriptions` / `_activeSubscriptions` | 内存短临界区 | 可接受 |
| 4 | `Channel<T>` + `Interlocked _pending` | `RawMarketDataWriter.cs:19-77` | Raw 事件队列 | 生产者 `TryWrite` 非阻塞；消费者单任务 | DropWrite + pending 计数；满即丢并触发上层异常 |
| 5 | `Channel<MarketBar>` + `_pending` | `MinuteBarWriter.cs:19-82` | 分钟线队列 | 同上 | 同上 |
| 6 | `lock(_aggregationGate)` | `WorkerEventRouter.cs:15,40,57,65` | `MinuteBarAggregator`（全部分片共享） | 每条事件处理 + Flush | 所有分片聚合串行化；聚合异常会冒泡触发重连 |
| 7 | `lock(_sync)` | `CtpEventPipeline.cs:11,52,92` | 测试用订阅集合 | 仅测试/未用于生产 | 死代码路径 |
| 8 | `Channel<CtpTickSnapshot> _ticks` | `FtdcMdSession.cs:26,84-89` | CTP 回调快照队列 | 回调 `TryWrite`；读循环消费 | 配置 `Wait`，实际 TryWrite；满即静默丢并 `_dropped++` |
| 9 | `ConcurrentDictionary` + TCS | `FtdcMdSession.cs:27-34` | 订阅/退订确认 | 回调线程完成 TCS；请求线程等待 | 断线时清理并置异常；重连由上层处理 |
| 10 | `ConcurrentDictionary` + per-subscriber Channel | `MarketEventHub.cs:16-66` | 进程内事件分发 | `Publish` TryWrite | 丢弃计数不进入 Worker 健康/指标 |
| 11 | `SemaphoreSlim _gate(1,1)` | `ParquetArchive.cs:29` | `archive-catalog.json` 读改写 | 仅 `UpsertCatalogAsync` 内 | 文件写入/哈希不在锁内；无跨进程锁 |
| 12 | `lock(_gate)` | `MarketPushService.cs:31` | 推送状态/会话字典 | 每个事件/定时 Flush | 推送处理在独立 HostedService |
| 13 | 覆盖 Catalog 锁文件 | `CoverageCatalog.cs:152-187` | `coverage.json` 跨进程读改写 | `FileShare.None` + 60s 超时 | 实现合理；超时抛 `TimeoutException` |
| 14 | `Interlocked`/`Volatile` 健康字段 | `WorkerHealth.cs`、`MarketDataMetrics.cs` | 指标/健康快照 | 无锁 | `state` 仅记录最后更新分片状态，与聚合健康可能不一致 |

## 2. 关键发现

### F-CON-01 [P0] Replay/Read 异步枚举长期持有 DuckDB 全局 `_gate`

**代码证据**
- `DuckDbRawMarketDataStore` 对全部读写共用一个 `SemaphoreSlim _gate`（`:24`）和一个 `_connection`。
- `ReplayAsync`（`:203-232`）：`await _gate.WaitAsync` 后创建 reader，`while (await reader.ReadAsync) { yield return ...; }`，`finally { _gate.Release(); }`。调用方每 `MoveNextAsync` 之间挂起时，`finally` 尚未执行 → gate 一直被占用。
- `ReadMinuteBarsAsync`（`:452-486`）、`ReadDerivedBarsAsync`（`:624-658`）同样在 `yield return` 期间持锁。
- `WriteRawBatchAsync`（`:147`）、`UpsertMinuteBarsAsync`（`:425`）、`ReplaceDerivedBarsAsync`、`CheckpointAsync` 均需等待同一 gate；健康循环每 5s 调 `GetCheckpointAsync`（`MarketDataWorker.cs:549`）也要等 gate。

**真实调用关系**
- Worker 归档在主循环内执行：`MarketDataWorker.cs:718` → `WorkerArchiveService.ArchiveDayAsync`（`WorkerArchiveService.cs:91-174`）对每个合约调用 `ReplayAsync`（`:111`）、`ReadMinuteBarsAsync`（`:130`）、`ReadDerivedBarsAsync`（`:142`），并逐个 `await foreach` 收集到 List。每个合约读取期间 Raw Writer 的 `WriteRawBatchAsync` 只能等待 gate。
- 同一主循环同时负责健康文件写入、停止标记检查、新鲜度检测；归档执行期间这些动作也全部停摆。
- `MinuteBarWriter` 的派生重建（当 `LiveDerivedRebuild=true`）在每次 flush 后调用 `RebuildTradingDayAsync` → `ReadMinuteBarsAsync`（持 gate）→ `ReplaceDerivedBarsAsync`（等 gate），与 Raw Writer 竞争。
- `WorkerRecoveryService.HydrateAsync`/`RecoverAsync` 在启动阶段调用 Replay（此时 Raw Writer 尚未创建，不构成实时竞争，但全市场两天范围耗时未测）。

**实验验证（可复现，临时程序不在仓库内）**

在 `%TEMP%\md-gate-exp` 建立临时控制台项目引用 `TradingStudio.MarketData.Persistence.DuckDB`：
1. 打开临时 DuckDB，写入 5,000 条连续序列的 Raw 记录；
2. 启动 `ReplayAsync`，`MoveNextAsync` 取到第 1 条后暂停（枚举器保持打开，不 Dispose）；
3. 启动并发 `WriteRawBatchAsync` 写入 1 条新记录；
4. 等待 500ms 检查写任务状态；随后把 Replay 枚举完并释放，再等待写任务。

实测输出：

```text
first replay record after 16 ms; holding enumeration open
after 500ms while replay held: writeCompleted=False
replay drained in 39 ms
write completed after replay released; total write wait ~47 ms (plus 500ms)
```

结论：只要 `ReplayAsync` 枚举未结束，Raw 写入就被完全阻塞；Replay 结束后写入才获得 gate。这是确定性行为，不是推测。

**影响**
- 归档（默认 00:30）与夜盘重叠，且逐合约读取的原始事件规模远大于 5,000 条实验；一旦单个合约 Replay/Read 持续时间较长，Raw 队列会持续累积（容量 100,000）。
- 即使没有归档，`LiveDerivedRebuild=true` 时每次分钟线 flush 都会触发同样的长读，风险更大（2026-12-28 生产验证配置已关闭该项）。
- 2026-12-28 无归档运行时，15 秒采样中 Raw 队列峰值已达 **1,527 / 100,000**（10:02:32 样本，见基线报告）；若触发长时间持锁，队列接近上限的风险不可忽略。
- 健康循环一旦在 `GetCheckpointAsync` 或内联归档中阻塞，`health/worker.json` 停止刷新；`collect-marketdata-evidence.ps1` 与监控会误判 Worker 故障或超时。

**现状判定**：仍存在，未修复。需在 Phase 1 MD-01 中处理：缩短锁临界区、流式分页读取、读路径与写路径隔离（例如只读快照/独立连接/独立查询进程），并用真实规模并发压力测试验证。

---

### F-CON-02 [P0] Checkpoint 语义为“批次最大序列”，不保证连续持久化

**代码证据**
- 全局共享 `MarketEventSequence`（`MarketDataWorker.cs:116`）传给每个分片的 `CtpMarketDataSession`（`:290` 附近），每个快照只取一次序号（`CtpMarketEventNormalizer.cs:99`），同一快照的 Trade/Quote/Depth/State 复用该序号（`:100-103`）。
- `WorkerEventRouter.Route` 逐事件入 Raw Channel，同一快照的事件不保证在同一批（批满 2,000 或 1 秒超时）；多个分片读循环并发向同一 Raw Channel 写入事件，全局序号与到达顺序可能交错。
- `WriteRawBatchAsync` 只取本批 `max(header.Sequence)`（`:187`），调用 `SaveCheckpointCoreAsync(maxSequence)`（`:191`）后 `Commit`（`:192`）。没有检查“小于等于 maxSequence 的所有事件是否均已持久化”。
- 重启加载 checkpoint：`ReadCheckpointCoreAsync` 取 `MAX(checkpoint, MAX(raw event_sequence))`（`:768-786`）；`MarketEventSequence` 从 checkpoint+1 开始（`MarketDataWorker.cs:116`）。
- 缺口模型：`DataGap` 记录类型存在（`Abstractions/Quality/DataGap.cs`）但全仓未使用；没有 Accepted/Persisted 分离状态或未完成快照记录。

**故障场景（代码可推导）**

```text
快照 A: sequence=100，产生 Trade(100), Quote(100), Depth(100), State(100)
Raw 批 1 只包含 Trade(100)（批边界/并发交错），Commit 成功 → checkpoint=100
进程崩溃或批 2 写入失败 → Quote/State(100) 丢失
重启：sequence 从 101 开始；对账/恢复只能看到 MAX(raw)=100，误以为 100 已完整持久化
```

**现有测试覆盖评估**
- `DuckDbRawMarketDataStoreTests` 有 `ReopenedCheckpointCoversAllRawSequences`、`CheckpointDoesNotRegressWhenSequenceRepeats`（`DuckDbRawMarketDataStoreTests.cs:147,174`），但只覆盖单 writer、连续序列、单事件类型的场景；没有覆盖同 sequence 多事件拆分批次、多分片交错、批次失败后 checkpoint 行为。
- 因此现状是“代码与需求 MD-02 明确的连续持久化规则不一致”，且未被现有测试否定；Phase 1 应补充可复现失败用例后再修复。

**修复方向（Phase 1 MD-02）**
- 引入显式快照/批次持久化确认：按 `(instrument, sequence)` 确认整组事件提交后才推进可恢复 checkpoint；
- 或为每个事件分配严格单调的独立序号并在批提交时计算“最大连续已提交序号”；
- 持久化 checkpoint 时记录持久化边界与缺口；启动恢复识别未完成序列并写入 `DataGap`/质量标记。

---

### F-CON-03 [P0] Raw/Bar 队列满与异常处理：丢数据后以 Worker 退出收场，无背压与缺口记录

**代码证据**
- `RawMarketDataWriter._queue` 为 `BoundedChannelFullMode.DropWrite`（`:55`）；`TryWrite` 在 `_failure` 或已 Dispose、或 `_pending > capacity`、或 Channel 写失败时 `_dropped++` 并返回 false（`:60-77`）。
- `WorkerEventRouter.Route` 对 `RawMarketDataWriter.TryWrite` 失败抛 `IOException`（`:33-37`）；`MinuteBarWriter.TryWrite` 失败同样在 `:76-80` 抛 `IOException`。该异常从 `MarketDataWorker` 的 `marketEvent` 回调冒泡到 `ReconnectController.RunAsync` 的 `catch (Exception)` → 以连接失败处理并触发整分片重连（`ReconnectController.cs:298-335`）。
- Worker 主循环每 5 秒检查：`metrics.Failure`/`barMetrics.Failure` → 记录日志并 `throw`（`MarketDataWorker.cs:502-516`）；`metrics.Dropped != 0 || barMetrics.Dropped != 0` → `QueueDropped` 日志并 `throw IOException`（`:518-524`）；`BackgroundServiceExceptionBehavior = StopHost`（`Program.cs:26-27`）→ 整个 Worker 退出。
- `FtdcMdSession` 的 `_ticks` 队列满只增加 `_dropped`（`:619-626`），`GetMetrics` 未被 Worker 调用；无健康字段/日志/指标。
- `MarketEventHub.Publish` 满只增加 `_dropped`（`MarketEventHub.cs:58-61`）；`WorkerEventRouter.DroppedConsumerEvents`（`:53`）未被 Worker 使用。

**影响**
- 当前行为不是“背压”，而是“丢事件 → 异常 → 分片重连或 Worker 退出”；
- Worker 退出前已入队的 Raw 事件会通过 `DisposeAsync` 排空（`RawMarketDataWriter.cs:88-101`），但已丢弃事件没有任何持久化缺口记录；
- 丢弃后虽然 `QueueDropped` 日志出现，但依赖人工发现；无法定位哪些合约/时间段不完整；
- CTP 层 tick 队列丢弃完全不可见，属于最高风险的静默丢失点。

**Phase 1 MD-03 建议**
- 建立完整 Channel 清单（见 §3）与统一满队列行为；
- CTP 回调队列满必须计数并进入健康状态，标记相关分片/合约完整性；
- Raw/Bar 队列满时优先停止拉取/降级（背压）而不是直接丢；若必须丢弃，持久化缺口并进入健康降级；
- 增加队列满/恢复的故障注入测试。

---

### F-CON-04 [P1] `MinuteBarWriter` 派生重建路径的锁与 CPU 放大

- 代码：`MinuteBarWriter.cs:183-218`、`DerivedBarRebuilder.cs:33-114`。
- 每次 flush（批次 200 或 1s）后，对每个受影响 `(instrument, tradingDay)` 调用 `RebuildTradingDayAsync`：
  - `ReadMinuteBarsAsync`（持 `_gate` 直到枚举结束）
  - `DerivedBarAggregator.Aggregate`（CPU）
  - 每个分辨率调用 `ReplaceDerivedBarsAsync`（等 `_gate`，DELETE + 逐条 INSERT）
- 全市场 852 合约、每分钟约上百个合约有 bar 输出时，该路径每秒会触发大量整日读取/替换事务；2026-12-28 验证运行通过本地配置 `LiveDerivedRebuild=false` 规避，但仓库默认 `WorkerOptions.LiveDerivedRebuild = true`（`WorkerOptions.cs:91`）且 `appsettings.json:50` 也为 `true`。如按默认配置运行全市场，将极高概率触发 F-CON-01 的阻塞与队列积压。
- 现状：配置隐患，真实影响取决于部署配置；建议将全市场默认改为 `false` 或移出实时路径（收盘/按需重建）。

---

### F-CON-05 [P2] `ParquetArchive` 与数据湖 Catalog 的并发/事务边界

- `ParquetArchive.WritePartitionAsync`（`:189-223`）：
  - 临时文件写入 → `File.Move(tmp, path, true)`（覆盖）→ 计算 SHA256 → `UpsertCatalogAsync`；
  - `_gate` 只保护 catalog JSON 的读改写（`:229-268`），不保护文件与 catalog 的组合；进程间无锁。
  - 若在 Move 后、Catalog 更新前崩溃：新文件已覆盖旧文件，但 catalog 仍是旧 entry（hash/大小不匹配）或没有 entry；`VerifyAsync` 会失败，但启动时无人自动修复/扫描。
- 数据湖路径 `HistoricalTickParquetStore`（`:168-212`）：
  - 临时文件带 PID+Guid（`:168`），`File.Move(temp, path, true)`（`:187`），`finally` 清理临时文件（`:193`）；
  - `LiveTickArchiver.ArchiveAsync` 按交易所逐个写文件（`:106`），全部完成后统一 `CoverageCatalogStore.UpsertAsync`（`:116`）。若中途崩溃/被杀，会留下“文件已更新但 coverage.json 未更新”或部分交易所未写入的中间态；没有启动扫描恢复。
  - Coverage Catalog 跨进程锁（`CoverageCatalog.cs:152-187`）实现正确，测试 `CoverageCatalogTests.ConcurrentWritersPreserveAllEntries` 覆盖；但这只保证 catalog 原子，不保证与 Parquet 文件原子。
- `ParquetArchive.VerifyEntryAsync` 只校验文件存在、大小与 SHA256（`:159-170`），不校验 RowCount/Schema 元数据一致性（Parquet 自定义 metadata 写入后未在 Verify 中读取）。

---

### F-CON-06 [P1] 归档在健康主循环内联执行，健康与停止响应被阻塞

- `MarketDataWorker.ExecuteAsync` 的单个 `while` 循环内顺序执行（`:473-783`）：停止标记检查 → writer 失败/丢弃检查 → metrics/健康 JSON 写入 → 新鲜度/订阅状态 → 宇宙刷新 → 归档 + 质量报告 → `Task.Delay(5s)`。
- 归档分支（`:699-779`）在循环中直接 `await archiveService.ArchiveDayAsync(...)` 与 `DailyQualityService.BuildAsync(...)`；期间不写 `worker.json`、不检查 `StopFilePath`、不更新 `lastTickAge`/健康。
- 同时健康循环每轮 `_store.GetCheckpointAsync`（`:549`）需等待 `_gate`；若 MinuteBarWriter 的派生重建或归档的 Replay 正在持锁，健康循环本身也会阻塞。
- 影响：监控会看到健康文件时间戳停滞；运行 `stop` 标记可能延迟响应；归档异常会通过外层 `catch` 终止整个 Worker（采集中断）。

---

### F-CON-07 [P2] API 与采集同进程资源竞争（当前无隔离）

- `Program.cs` 注册 `AddMarketDataApi` 与 `MarketPushService`，API 托管在 Worker 同一进程（`Program.cs:112-120` 附近）。
- `/api/v1` 历史查询使用 `DuckDbHistoricalLakeQueryStore` 独立内存 DuckDB 连接读取 Parquet（不占 Worker `_gate`），但会与采集共享 CPU/内存/磁盘 IO；`QueryTimeoutSeconds` 默认 20s 仅作用于查询取消，不限制资源占用。
- 旧 `/api/bars` 通过 `InProcessMarketDataConsumer.GetBarsAsync` 直接调用 `DuckDbRawMarketDataStore.ReadMinuteBarsAsync/ReadDerivedBarsAsync`，**会竞争同一 `_gate`**（`InProcessMarketDataConsumer.cs:58-80`、`MarketDataQueryService.cs`）。这是明确的 API→采集反向阻塞路径，当前无并发限制/超时保护（`IMarketDataConsumer.GetBarsAsync` 无超时）。
- 现状：尚未做混合负载基线与压测（列在 Phase 0 T0-05 缺口与 Phase 1 MD-01）。

## 3. Channel 清单（MD-03 基础）

| Channel | 容量/模式 | 生产者 | 消费者 | 满时行为 | 监控/健康 | 退出/取消 |
| --- | --- | --- | --- | --- | --- | --- |
| `FtdcMdSession._ticks` | 100,000 / `Wait`（实际 `TryWrite`） | CTP 回调线程（每分片） | `CtpMarketDataSession.ReadAsync` | `_dropped++`，静默丢快照 | **无**（GetMetrics 未接入） | `Dispose` → `TryComplete`；断线读循环取消 |
| `MarketEventHub` 每订阅者 | 10,000 / `Wait`（实际 `TryWrite`） | 分片读循环 → Router | `InProcessMarketDataConsumer.StreamAsync`（MarketPushService） | `_dropped++`（未进健康/指标） | 仅内部字段 `DroppedConsumerEvents` 未使用 | `Dispose` 完成所有订阅 channel |
| `RawMarketDataWriter._queue` | `RawQueueCapacity`（默认 100,000）/ `DropWrite` | 分片读循环 → Router（多线程） | Raw Writer 单消费者任务 | `_dropped++`、TryWrite=false → Router 抛 IOException → 重连/Worker 退出 | `rawQueueDepth`、`rawDropped` 指标/健康；5s 轮询发现 | `DisposeAsync` 完成并排空 |
| `MinuteBarWriter._queue` | `BarQueueCapacity`（默认 10,000）/ `DropWrite` | 分片读循环 → Router（`_aggregationGate` 内） | Bar Writer 单消费者任务 | `_dropped++` → Router 抛 IOException → 重连/Worker 退出 | `barsQueueDepth`、`barsDropped` 指标/健康；5s 轮询发现 | `DisposeAsync` 完成并排空 |
| `MarketPushSession.Outbound` | `OutboundQueueBatches`（默认 16）/ `Wait`（实际 `TryWrite`） | `MarketPushService` 主循环/FlushLoop | SignalR 推送读端 | Raw 模式移除会话；Latest 模式 `PushDropped++` | `PushDropped` 计数器；连接断开日志 | 会话失败完成 channel |
| `MarketPushSession.Raw`（队列） | `MaxRawQueueLength`（默认 2000），软件溢出 | `Process(marketEvent)` | `TryTakeBatch` | `Overflowed=true` → 会话失败断开 | 无直接指标（依赖 PushDropped） | 移除会话 |
| `CtpEventPipeline` per subscription | 10,000 / `DropWrite`（`consumerCapacity` 默认 10,000） | `TryProcess`（仅测试） | 测试读取 | `_dropped++` | 无（非生产路径） | `Dispose` 完成 |

## 4. 事务与持久化语义

| 操作 | 事务范围 | 失败行为 | 重复执行 |
| --- | --- | --- | --- |
| `WriteRawBatchAsync` | Appender 全部事件 + `market_checkpoints` 写入 + Commit（`:147-198`） | 失败抛出；Raw Writer 终止，`_failure` 置位；调用方/健康循环退出 | 重放重试会因 PK 冲突失败，除非先核对 checkpoint/raw |
| `UpsertMinuteBarsAsync` | 单事务逐条 UPSERT（`:425-446`） | 抛出 → Bar Writer `_failure` → Worker 退出 | 幂等（按 instrument+start_time 冲突更新） |
| `ReplaceMinuteBarsAsync` | 单事务 DELETE 区间 + 插入（`:516-559`） | 抛出 | 幂等（整体替换） |
| `ReplaceDerivedBarsAsync` | 单事务 DELETE `(instrument,resolution,range)` + 插入（`:566-617`） | 抛出 | 幂等 |
| `ParquetArchive.WritePartitionAsync` | 文件 Move + 哈希 + Catalog JSON 三阶段，无原子事务 | 中途失败导致文件/Catalog 不一致 | 重跑覆盖（`overwrite:true`）可能掩盖旧有效文件 |
| `LiveTickArchiver.ArchiveAsync` | 每个交易所文件独立 Move；最终 Catalog 文件锁更新 | 中途失败导致部分分区更新但 catalog 未更新 | 分区写入合并幂等（按 key 覆盖）；catalog 重跑修正 |

## 5. 结论与建议

1. **P0（MD-01）**：先隔离/缩短 DuckDB 读路径持锁范围；把归档移出健康主循环；禁止同进程 API `/api/bars` 与采集写竞争同一 gate 的无超时读；建立 Replay/Archive 并发压力测试（用真实规模样本）。
2. **P0（MD-02）**：修正 checkpoint 连续持久化语义；增加 Accepted/Persisted 状态与未完成快照恢复；补充失败场景测试。
3. **P0（MD-03）**：统一 Channel 满行为为可观测背压/降级；把 `FtdcMdSession._dropped`、Hub dropped、队列峰值纳入指标/健康；为队列溢出增加故障注入测试。
4. **P1**：`LiveDerivedRebuild` 全市场默认关闭或移出实时路径；归档文件/Catalog 状态机与启动一致性扫描（Phase 2 MD-04）。
5. 本报告中的实验与代码证据均基于当前分支真实代码；未执行会改变生产数据/历史数据的操作。
