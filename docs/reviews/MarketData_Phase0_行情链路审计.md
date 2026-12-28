# MarketData 专项整改 Phase 0 — T0-02 行情链路审计

- 审计日期：2026-12-28
- 代码基线：`feature/marketdata-reliability-v1`（`main @ 7b50906` + 未提交的运维脚本日志编码修复）
- 审计方式：按真实代码追踪全链路 + 2026-12-28 真实会话证据；未修改业务代码

## 1. 真实链路（按当前代码修正任务书中的流程图）

```text
[CTP 原生回调线程]
FtdcMdSession.HandleReturn(OnRtnDepthMarketData)
  构造 CtpTickSnapshot（含 Bid/Ask 1~5 档，ReceiveTime=UtcNow）
  TryWrite → FtdcMdSession._ticks Channel（容量 100,000，配置 Wait，实际 TryWrite；满则 _dropped++ 静默）
        │
        ▼
[每个分片一个 ReconnectController.RunAsync 任务]
FtdcMdSession.ReadAsync → CtpMarketDataSession.ReadAsync
  CtpMarketEventNormalizer.TryNormalize
    校验合约映射 / 交易时段 / 交易日 / 按合约 exchangeTime 单调性
    一个快照分配一个全局 sequence（共享 MarketEventSequence）
    生成 Trade +（Quote 若一档非零）+（Depth 2~5 档非零时多个事件）+ InstrumentState
        │
        ▼
[ReconnectController 回调 → MarketDataWorker lambda（分片读循环内同步）]
  记录指标（Trade 计数、eventCount）、Freshness、lastTick/lastReceive
  → WorkerEventRouter.Route(marketEvent)
        ├─ 1) RawMarketDataWriter.TryWrite → _queue（容量 100,000，DropWrite）
        │        失败 → 抛 IOException → 冒泡到 ReconnectController → 整分片重连
        │        ↓（独立后台 Task，单消费者）
        │      RawMarketDataWriter.ConsumeAsync：批量 2,000 或 1s 定时
        │        → DuckDbRawMarketDataStore.WriteRawBatchAsync（_gate → 事务 → Appender → checkpoint → Commit）
        │
        ├─ 2) MarketEventHub.Publish → 每个订阅者 Channel（容量 10,000，Wait 配置，实际 TryWrite；满则 _dropped++）
        │        → InProcessMarketDataConsumer.StreamAsync → MarketPushService.ExecuteAsync（SignalR 推送）
        │        （Publish 返回值被忽略；hub dropped 当前不进 Worker 健康/指标）
        │
        └─ 3) lock(_aggregationGate)（全分片共享）
                 MinuteBarAggregator.TryProcess
                   Trade → 当前/已完成分钟 K 线（迟到修订）
                   InstrumentState → 更新持仓/结算并可能修订上一分钟
                 transition.CompletedBar/RevisedBar → MinuteBarWriter.TryWrite → _queue（容量 10,000，DropWrite）
                   失败 → 抛 IOException → 同上报错/重连
                   ↓（独立后台 Task）
                 MinuteBarWriter.ConsumeAsync：批量 200 或 1s
                   → UpsertMinuteBarsAsync（_gate → 事务 → 逐条 UPSERT）
                   → 若 LiveDerivedRebuild=true：对每个受影响 (instrument, tradingDay)
                        DerivedBarRebuilder.RebuildTradingDayAsync
                          ReadMinuteBarsAsync（全程持 _gate）
                          DerivedBarAggregator.Aggregate
                          ReplaceDerivedBarsAsync（_gate → 事务 DELETE+INSERT）
        │
        ▼
[MarketDataWorker.ExecuteAsync 同一主循环，每 5s]
  检查 StopFilePath → 检查 Writer Failure/Dropped → 指标/健康文件 → 新鲜度/订阅状态
  → 合约宇宙刷新（非交易时段每 30 分钟）
  → 到点（默认 00:30）WorkerArchiveService.ArchiveDayAsync + DailyQualityService
  → Task.Delay(5s)

[会话结束后的运维脚本（Worker 已停止）]
run-marketdata-session.ps1 → lake-cli archive-live
  LiveTickArchiver.ArchiveAsync
    每个合约: DuckDbRawMarketDataStore.ReplayAsync → 按 sequence 合并五档快照
    每个交易所: HistoricalTickParquetStore.WriteAsync（若已存在则整分区读入合并，临时文件 Move 覆盖）
    全部完成: CoverageCatalogStore.UpsertAsync（coverage.json，跨进程锁）
  → check-marketdata.py / collect evidence / session-report / quality-report
```

## 2. 各阶段清单

### 2.1 CTP 回调与适配器队列

| 项目 | 现状 | 证据 |
| --- | --- | --- |
| 回调内容 | 仅 `Conv.P2S<ThostFtdcDepthMarketDataField>`、构造快照（含 5 档）、更新订阅 TCS、写 Channel；无数据库/无锁等待 | `FtdcMdSession.cs:567-628` |
| 队列容量 | 默认 `queueCapacity=100_000`；`CtpMarketDataSession` 未暴露该参数覆盖，Worker 不能配置 | `FtdcMdSession.cs:40`、`CtpMarketDataSession.cs:50-56` |
| 队列模式 | `BoundedChannelFullMode.Wait`，但回调使用 `TryWrite`；满时返回 false 并 `Interlocked.Increment(ref _dropped)` | `FtdcMdSession.cs:84-89`、`619-626` |
| 丢弃计数去向 | `CtpMdMetrics.Dropped` 只在 `GetMetrics()` 中返回；Worker 未调用任何会话 `GetMetrics()`；无指标/健康/日志 | `FtdcMdSession.cs:329-342`；全仓 grep 无 Worker 调用；`CtpMdShardSet` 未被 Worker 使用 |
| 回调线程阻塞 | 未阻塞（TryWrite 非等待） | 同上 |
| 异常处理 | `HandleReturn` 抛异常 → `_ticks.Writer.TryComplete(exception)` → 读循环抛错 → 重连 | `FtdcMdSession.cs:657-670` |
| 断线处理 | `OnFrontDisconnected` 将所有订阅 TCS 置异常并清空，触发 `StateChanged(Disconnected)`；`CtpMarketDataSession` 取消读循环并抛 `IOException` | `FtdcMdSession.cs:390-416`、`CtpMarketDataSession.cs:102-125` |
| 订阅确认 | `SubscribeForAcknowledgmentWithResultAsync` 通过 `SubscriptionBatchExecutor` 按批(100)等待确认；超时/失败返回未确认合约；`ReconnectController` 重试一次(500ms 间隔) | `FtdcMdSession.cs:182-247`、`ReconnectController.cs:207-237` |

**发现 P0（A-01）**：CTP 回调队列溢出（`_ticks` 满）时静默丢弃快照，`_dropped` 不进入健康/指标/日志，也不在快照或后续行上标记缺口。高负载或重连后的突发流量下可能出现不可观测的数据丢失。

**发现 P1（A-02）**：`_ticks` 容量 100,000 硬编码且为 `Wait` 模式 + `TryWrite` 组合，语义上“满即丢”，与配置宣称的 Wait 不一致；应明确为 DropWrite 或暴露配置与指标。

### 2.2 会话读取与归一化

| 项目 | 现状 | 证据 |
| --- | --- | --- |
| 线程模型 | 每个分片一个 `ReconnectController.RunAsync` 异步任务；`await foreach` 串行读取该分片事件 | `ReconnectController.cs:240-340` |
| 归一化 | `CtpMarketEventNormalizer.TryNormalize`：校验合约映射 → 交易时段/交易日 → 单调时间 → 序列 → 4 类事件 | `CtpMarketEventNormalizer.cs:45-107` |
| 交易日校验 | CTP `TradingDay` 必须等于 `SessionCalendar` 解析出的交易日，否则拒绝 | `CtpMarketEventNormalizer.cs:73-86` |
| 乱序校验 | 按合约维护 `_lastExchangeTimes`，`exchangeTime < previous` 拒绝（`OutOfOrder`）；相同时间允许 | `CtpMarketEventNormalizer.cs:88-96` |
| 交易时段外 | `OutOfSession` 在 `CtpMarketDataSession` 中直接 `continue`，不调用 rejected 回调、不计连续拒绝 | `CtpMarketDataSession.cs:137-143` |
| 连续拒绝 | 其他拒绝累计 ≥ `MaxConsecutiveRejections`（默认 100）抛 `InvalidDataException` → 重连 | `CtpMarketDataSession.cs:145-153`、`MarketDataWorker.cs:302-310` |
| 序列 | 每个快照调用一次 `_sequence.Next()`（全局共享可跨分片）；同一快照的 Trade/Quote/Depth/State 复用同一个 sequence | `CtpMarketEventNormalizer.cs:99-103`、`MarketDataWorker.cs:116` |
| 事件数量 | 2026-12-28 真实运行：7,248,018 快照 → 21,744,054 个事件（Trade/Quote/InstrumentState 各 7,248,018；Depth 0） | 对 `20261228-day/data/market.duckdb` 只读查询 |
| 五档 | 归一化器会为一档以外非零档位生成多个 Depth 事件；但 SimNow 2026-12-28 实际报文的 2–5 档全为 0 → 无 Depth 事件 | `CtpMarketEventNormalizer.cs:160-215`；真实库只读查询 |
| 接收时间 | `ReceiveTime = DateTimeOffset.UtcNow`（回调线程内） | `FtdcMdSession.cs:578` |

**发现 P0（A-03）**：同一快照产生多个 Depth 事件时共享相同 `(Instrument, Sequence, Kind=Depth)`，与 Raw DuckDB 主键 `(instrument_id, event_sequence, event_kind)` 冲突；详见数据模型审计。

**发现 P1（A-04）**：实时链路在归一化阶段直接拒绝所有 `exchangeTime` 小于该合约上一次的行情，导致“迟到行情修订 K 线”在实时链路不可达；详见数据模型与 K 线审计。

### 2.3 Worker 路由（Raw → Hub → 聚合）

| 项目 | 现状 | 证据 |
| --- | --- | --- |
| 调用线程 | `router.Route(marketEvent)` 在分片读循环回调内同步执行（`MarketDataWorker.cs:425`） | `MarketDataWorker.cs:403-426` |
| Raw 入队 | `RawMarketDataWriter.TryWrite`；失败抛 `IOException`（路由 `33-37` 行）→ 冒泡触发整分片重连 | `WorkerEventRouter.cs:31-37` |
| Hub 发布 | `_eventHub.Publish`（`39` 行）；返回 false 时不抛异常，丢弃计数 `DroppedConsumerEvents` 未被 Worker 使用 | `WorkerEventRouter.cs:39,53`、`MarketEventHub.cs:47-66` |
| 聚合 | `lock(_aggregationGate)`（单锁跨全部分片）→ `MinuteBarAggregator.TryProcess` → `WriteBar` | `WorkerEventRouter.cs:40-53` |
| 聚合异常 | `TryProcess` 对未知合约/乱序 trade 抛 `InvalidOperationException`；`WriteBar` 失败抛 `IOException`；均从回调冒泡 → ReconnectController 捕获 → 该分片重连 | `MinuteBarAggregator.cs:22-29,226-228`、`WorkerEventRouter.cs:72-80`、`ReconnectController.cs:298-335` |
| 消费端 | `MarketPushService` 通过 `InProcessMarketDataConsumer.StreamAsync` 订阅 hub；一个 subscriber，容量 10,000 | `MarketPushService.cs:119-138`、`InProcessMarketDataConsumer.cs:37-46` |

**发现 P1（A-05）**：Hub 发布丢弃只增加 `MarketEventHub._dropped`，`WorkerEventRouter.DroppedConsumerEvents` 没有被健康快照或指标采集；推流慢客户端导致的 hub 丢弃在运维侧不可见（只有 `MarketPushService` 自身出站队列丢弃的 `PushDropped` 指标）。

**发现 P1（A-06）**：单个合约的聚合异常或单条事件的 Raw/Bar 队列满会抛异常并触发整个分片的 CTP 重连；错误隔离粒度过粗，可能放大为分片级行情缺失。

### 2.4 Raw Writer → DuckDB

| 项目 | 现状 | 证据 |
| --- | --- | --- |
| Writer 线程 | `RawMarketDataWriter` 构造时 `Task.Run(ConsumeAsync)` 单消费者；`SingleReader=true`、`SingleWriter=false` | `RawMarketDataWriter.cs:47-58,103` |
| 队列容量/模式 | `RawQueueCapacity`（默认 100,000）/ `DropWrite`；`_pending` 计数先行判断 | `RawMarketDataWriter.cs:47-77`、`MarketDataWorker.cs:217-221` |
| 满队列行为 | `TryWrite` 返回 false、`_dropped++`；调用方 Router 抛异常；Worker 健康循环 5s 内看到 `metrics.Dropped != 0` → `QueueDropped` 日志 + 抛 `IOException` → Host 停止 | `RawMarketDataWriter.cs:60-77`、`MarketDataWorker.cs:518-524`、`Program.cs:26-27` |
| 批量提交 | 每 `BatchSize`（默认 2,000）或每 `flushInterval`（默认 1s）调用 `WriteRawBatchAsync`；使用 `_shutdown.Token` | `RawMarketDataWriter.cs:109-195` |
| 失败处理 | 任意异常 → 记录 `_failure` 并 `throw`，消费者任务终止，不再重试；健康循环检测到 `Failure` 后抛错退出 | `RawMarketDataWriter.cs:172-176`、`MarketDataWorker.cs:502-508` |
| 优雅停止 | `DisposeAsync` 完成 channel → `_stop` → 排空队列并 Flush → 返回 | `RawMarketDataWriter.cs:88-101,122-131` |
| 确认语义 | `TryWrite=true` 只表示进入 Channel，不代表 DuckDB 已提交；`Written` 仅在 `FlushAsync` 成功后累加 | `RawMarketDataWriter.cs:60-77,183-190` |

**发现 P0（A-07）**：Raw 队列溢出后的处理是“丢弃 → 抛异常 → 整分片重连/Worker 退出”，不是背压；丢弃事件无持久化缺口记录；CTP tick 队列丢包更是完全静默。且事件从入队到 DuckDB 提交之间没有 Accepted/Persisted 状态区分，重启后只能依赖 checkpoint。

### 2.5 MinuteBarWriter → DuckDB / Derived

| 项目 | 现状 | 证据 |
| --- | --- | --- |
| 线程模型 | 独立 `Task.Run(ConsumeAsync)`；`MinuteBarWriter` 队列容量 `BarQueueCapacity`（默认 10,000），`SingleReader=true`、`SingleWriter=false` | `MinuteBarWriter.cs:47-63,99` |
| 满队列 | `DropWrite` + `_dropped++` + `TryWrite=false` → Router 抛异常 → 同 A-06 | `MinuteBarWriter.cs:58-82`、`WorkerEventRouter.cs:76-80` |
| 批量 | 每 200 条或 1s（`BatchSize/10`、默认 flush 1s） | `MarketDataWorker.cs:223-230`、`MinuteBarWriter.cs:108-181` |
| 去重/排序 | 同一批内按 `(Instrument, Start)` 取最大 `Revision` 后 UPSERT | `MinuteBarWriter.cs:183-190` |
| 派生重建 | 若 `LiveDerivedRebuild=true`：对每个受影响合约按交易日调用 `RebuildTradingDayAsync`；否则按前后一天范围 `RebuildAsync` | `MinuteBarWriter.cs:191-218` |
| 取消与异常 | `UpsertMinuteBarsAsync`/Rebuild 使用 `CancellationToken.None`；异常 → `_failure` 并 throw | `MinuteBarWriter.cs:188,198-214,229-235` |
| 默认风险 | `WorkerOptions.LiveDerivedRebuild = true`；每 1s flush 都会触发每个受影响合约的整交易日分钟线读取 + 派生线全量替换（持 `_gate`）；2026-12-28 生产验证本地配置将其关闭（日志 `LiveDerivedRebuild: false`），仓库默认值对全市场不友好 | `WorkerOptions.cs:91`、`MinuteBarWriter.cs:191-215`、`worker-console-084556.log` |

**发现 P1（A-08）**：Raw 与 Bar 分别由两个独立队列/任务写入同一 DuckDB；Bar 可能先于对应 Raw 提交或 Raw 提交失败而 Bar 已写入，短时间存在“K 线领先于 Raw”的一致性窗口；崩溃后虽可由 `WorkerRecoveryService` 从 Raw 重建部分分钟线（最近 2 天），但无事务一致性保证。

### 2.6 启动恢复、归档与质量报告

- **启动恢复**（`WorkerRecoveryService.cs`）：
  - `RecoverAsync`（`:39-97`）：范围 [now-2d, now]，对计划内每个合约先 `ReplayAsync` 探测是否有 Raw（`:56-62`，`break` 后由 `await foreach` 自动 Dispose 释放 gate），再 `MinuteBarRebuilder.RebuildAsync`（将全部 Raw 读入内存 list 后重放、按 `(Instrument, Sequence, Kind)` 去重、重建后 `ReplaceMinuteBarsAsync`），再读回分钟线得到交易日集合并重建派生线；
  - `HydrateAsync`（`:100-165`）：对每个合约重放 [now-2d, now] 的 Raw，找到 `end` 所在分钟的活跃事件并回放，取最后一条 Trade/State 作为累计量基线；
  - 2026-12-28 真实日志：`启动恢复完成：重建 0 根分钟 K 线`（空库耗时约 1.3s），`活跃分钟恢复完成` 耗时约 2s；有历史数据的全市场重启耗时未测。
- **归档**（`WorkerArchiveService.cs:91-174`，Worker 内联于健康循环 `MarketDataWorker.cs:718`）：
  - 对每个合约：`ReplayAsync` 全量读入 `List<RawMarketDataRecord>` → `ParquetArchive.WriteRawAsync`；再 `ReadMinuteBarsAsync` + 各派生分辨率 `ReadDerivedBarsAsync` → `WriteBarsAsync`；
  - 最后统一 `VerifyEntryAsync` 校验文件存在、字节数、SHA256；任何失败抛异常，Worker 停止；
  - 游标 `archive-state.txt` 在 `ArchiveDayAsync` 返回后由健康循环写入；非周末 `partitionCount == 0` 也会推进游标（`MarketDataWorker.cs:760-777`）；
  - 若归档调度时刻为 00:30，与夜盘（21:00–23:00/01:00/02:30）重叠：归档在健康主循环内联执行，期间不更新健康文件、不检查 stop 文件、不采集新鲜度；且 Replay/Read 持 `_gate` 会阻塞 Raw Writer（详见并发审计）。
- **数据湖归档（会话结束后）**（`LiveTickArchiver.cs`）：
  - 对每个交易所的每个合约 `ReplayAsync`，按 `Sequence` 将同一快照事件合并为 `HistoricalTickRow`；按交易所 `HistoricalTickParquetStore.WriteAsync`（已有分区会读入合并、整体覆盖写）；全部完成后写 `coverage.json`；
  - 2026-12-28 真实：`archive-live` 输出 `tradingDay=2026-12-28 rows=10,645,413 entries=6`；`session.log` 显示 15:18:43 质量检查结束后开始，15:46:30 退出，耗时约 27m47s（详见基线报告）。

## 3. 全链路生命周期语义现状

| 阶段 | 当前语义 | 是否持久化确认 | 缺口 |
| --- | --- | --- | --- |
| CTP callback 收到快照 | `_received++`，尝试入 `_ticks` | 否 | 队列满静默 `_dropped`，不暴露 |
| 归一化成功 | 分配全局 sequence，产生事件 | 否 | `OutOfSession` 静默跳过；`OutOfOrder` 丢弃 |
| 进入 Raw Channel（`TryWrite=true`） | `_enqueued++`（相当于 Accepted） | 否 | 无持久化保证；`WriteRawBatchAsync` 提交前进程崩溃即丢失 |
| `WriteRawBatchAsync` 事务 Commit | `_written += batch.Count`；checkpoint=max(sequence) | 是（事务内） | checkpoint 非连续持久化语义；未覆盖同 sequence 全部事件；见并发/数据模型审计 |
| 分钟线 UPSERT 成功 | `_written += latest.Length` | 是（独立事务） | 与 Raw 不同事务，可能领先/失败 |
| 派生 K 线生成 | `ReplaceDerivedBarsAsync` 成功 | 是（独立事务） | 默认 `LiveDerivedRebuild=true` 开销大；仅重算当日 |
| Parquet 归档文件 Move 成功 | 文件存在 | 半确认 | 到 catalog 更新之间无事务；可能文件/目录不一致 |
| 归档校验通过 | `VerifyEntryAsync` | 是 | 仅在当次归档末尾校验；无启动扫描/失败恢复 |

## 4. 结论与 Phase 1 对应项

1. 生产链路已确认能在全市场实盘仿真中运行（2026-12-28：7.25M ticks，Raw 21.74M 事件，队列峰值 Raw 1,527/100,000、Bar 65/10,000，无丢弃，健康率 98%）。
2. 但可靠性风险集中在 **队列满处理（A-01/A-07）、checkpoint 语义（A-03 相关/并发报告）、锁持有范围（并发报告）、归档一致性（归档报告）、迟到/乱序与多档数据模型（数据模型报告）、可观测性缺口（链路与基线报告）**。
3. 对应 Phase 1：MD-01（锁/读写隔离）、MD-02（状态与持久化确认）、MD-03（Channel 清单与背压）；Phase 2 对应 MD-04（归档一致性/恢复）、MD-05（重连缺口识别）、MD-06（K 线重建/迟到修订）。
4. 本阶段不修改业务代码；建议按“先补可观测性与失败注入测试，再小步修改队列/锁语义”的顺序推进。
