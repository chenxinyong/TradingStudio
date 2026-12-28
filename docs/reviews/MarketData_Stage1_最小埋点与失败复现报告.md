# MarketData Phase 1 Stage 1 实施报告 — 最小埋点与失败复现

- 日期：2026-12-28
- 分支：`feature/marketdata-reliability-v1`
- 依据：`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（P1 / E.5 Stage 1）、V1.0 设计基线附录 I（MD-01/MD-02/MD-03）
- 状态：Stage 1 已完成（仅埋点、日志、质量门禁与失败复现测试；未修改存储格式、Raw 主键、业务数据语义）

## 1. 完成内容

### 1.1 A-01 最小可观测性埋点

| 领域 | 新增/接入内容 | 代码位置 |
| --- | --- | --- |
| CTP 接入队列 | `FtdcMdSession` 维护 `PeakQueueDepth`、`LastDroppedTime`；`CtpMarketDataSession.GetMetrics()` 暴露 Received/Queued/Dropped/Normalized/Rejected/QueueDepth/PeakQueueDepth | `Adapters.Ctp/FtdcMdSession.cs`、`CtpMdMetrics.cs`、`CtpMarketDataSession.cs`、`CtpMdShardSet.cs` |
| CTP 指标/健康/日志 | 新增计数器 `marketdata.ctp.ticks.received/queued/dropped`（按 shard 标签）、Gauge `marketdata.ctp.queue.depth/peak`；`worker.json` 增加 `ctpDropped/ctpQueueDepth/ctpQueuePeak`；丢弃增量限频 WARN 日志 | `Observability/MarketDataMetrics.cs`、`Worker/MarketDataWorker.cs`、`Worker/WorkerHealth.cs` |
| Raw/Bar 队列与提交 | Writer 维护 `PeakQueueDepth`、`FailedBatches`、`LastCommitMilliseconds`、`TotalCommitMilliseconds`、`LastCommitAt`；新增 Histogram `marketdata.raw.batch.commit.duration`、`marketdata.bars.batch.commit.duration`，Counter `marketdata.raw.batch.failed`、`marketdata.bars.batch.failed`，Gauge `marketdata.raw.queue.peak`、`marketdata.bars.queue.peak` | `Storage/RawMarketDataWriter*.cs`、`Storage/MinuteBarWriter.cs`、`Observability/MarketDataMetrics.cs`、`Worker/MarketDataWorker.cs` |
| Hub / Router | `WorkerEventRouter` 增加聚合异常计数；Worker 轮询 Hub 丢弃数与 Router 异常数，新增 Counter `marketdata.hub.dropped`、`marketdata.router.errors`；`worker.json` 增加 `rawQueuePeak/barQueuePeak/hubDropped/routerErrors` | `Worker/WorkerEventRouter.cs`、`Worker/MarketDataWorker.cs`、`Worker/WorkerHealth.cs` |
| 归档/恢复 | 新增 Histogram `marketdata.recovery.duration`（Recover/Hydrate）、Gauge `marketdata.archive.peak_working_set.bytes`；`WorkerArchiveService` 记录 raw读/raw写/bars读/bars写/校验阶段耗时，Worker 归档日志输出总耗时、分区、峰值工作集与各阶段耗时 | `Worker/WorkerArchiveService.cs`、`Worker/MarketDataWorker.cs`、`Observability/MarketDataMetrics.cs` |
| 证据脚本 | `collect-marketdata-evidence.ps1` 采集新增指标；摘要增加 `Metric availability` 表，区分 `0` 与 `missing`（从未观测到）；记录阈值参数 | `src/Ops/MarketData/validate/collect-marketdata-evidence.ps1` |

> Stage 1 不改变原始采集/持久化语义：新增字段均为指标、健康 JSON 附加字段、日志与后台统计；未动 Raw/Bar 表结构、checkpoint 算法、队列模式或重连策略（这些属于 Stage 2–4）。

### 1.2 A-02 质量门禁修复

- `collect-marketdata-evidence.ps1`：
  - `Rejected/RawDropped/BarsDropped/PushDropped > 0` 判定为 **`FAIL_DATA_LOSS`**（退出码 1），不再降级为 `WARN`；数据丢失不会被会话报告记为 `PASS_WITH_WARNINGS`；
  - 健康率/重连类降级仍为 `WARN`；阈值参数（`MinHealthUptimePercent`、`MaxReconnects`）写入证据摘要；
  - 摘要新增 `Metric availability`（`missing` 与 `0` 分开）；说明区补充 `FAIL_DATA_LOSS` 含义。
- `run-marketdata-session.ps1`：
  - 对 `FAIL_DATA_LOSS` 记录明确警告并使 Session 结果保持 `FAIL`（`collectorOk` 不包含该结果）；
  - `session-report.md` 增加 `Thresholds` 行，记录 `MinHealthUptimePercent`、`MaxReconnects`、`MaxBarsGapRatio`；
  - 结合上一提交 `277b708`，MD 登录超时中文日志按 UTF-8 + 断开行正确计数。
- 两个 PowerShell 脚本已用 Windows PowerShell 5.1 语法解析验证通过。

### 1.3 Stage 1 失败复现测试（先复现、不修业务逻辑）

新增 9 个 `KnownIssue_*` 用例，稳定复现 Phase 0 确认的缺陷；Stage 2–4 修复时需同步更新为修复后断言：

| 测试 | 位置 | 复现的缺陷 |
| --- | --- | --- |
| `KnownIssue_ReplayEnumerationBlocksConcurrentRawWrite` | `DuckDbRawMarketDataStoreTests.cs` | ReplayAsync 枚举暂停期间持 `_gate`，并发 `WriteRawBatchAsync` 被阻塞；Replay 结束后写入才完成 |
| `KnownIssue_GetCheckpointWaitsBehindReplayEnumeration` | 同上 | 健康循环调用的 `GetCheckpointAsync` 同样等待 `_gate` |
| `KnownIssue_CheckpointAdvancesToBatchMaxSequenceWithoutSnapshotCompleteness` | 同上 | 仅写入某快照的部分事件（sequence=2）checkpoint 即推进到 2，重启后仍为 2 |
| `KnownIssue_MultipleDepthEventsWithSameSequenceAndKindFailToPersist` | 同上 | 同一快照多个 Depth 事件共享 `(Sequence, Kind=Depth)`，DuckDB 报 `PRIMARY KEY or UNIQUE constraint violation: duplicate key "10, 7, Depth"`（D-01 实证） |
| `KnownIssue_RewritingPartitionSilentlyOverwritesExistingArchive` | `ParquetArchiveTests.cs` | 同交易日重复归档直接覆盖已有有效 Parquet 文件（MD-04 待改为状态机/幂等策略） |
| `KnownIssue_FiveLevelDepthSharesSequenceAndKind` | `CtpMarketEventNormalizerTests.cs` | 五档 Depth 归一化输出的多个 Depth 事件序列号与 Kind 相同 |
| `KnownIssue_CheckpointAdvancesOverMissingSequenceGap` | `DuckDbRawMarketDataStoreTests.cs` | 序号 1、3 写入后 checkpoint 直接推进到 3，未识别缺失序号 2 |
| `KnownIssue_RouterThrowsWhenRawQueueIsFull` | `WorkerRecoveryArchiveTests.cs` | Raw 队列满时 `WorkerEventRouter.Route` 抛 `IOException`（会冒泡到分片重连） |
| `KnownIssue_MissingCatalogIsNotRecoveredFromExistingFiles` | `ParquetArchiveTests.cs` | Parquet 文件存在但 `archive-catalog.json` 丢失时无启动扫描/恢复 |

已扩展 `MarketDataMetricsTests` 验证新增 CTP/队列峰值/归档工作集 Gauge 可读取。

## 2. 验证结果

- `dotnet build TradingStudio.sln --configuration Release --no-restore`：**0 警告 0 错误**
- `dotnet test TradingStudio.sln --configuration Release --no-build --no-restore`：**261/261 通过**（原 252 + 新增 9 个复现测试）
  - MarketData 测试：Ctp 153、Api 23、Persistence.DuckDB 21、Archive.Parquet 13、Architecture 5；非 MarketData：Risk 11、Client.Cli 18、Architecture 17
- PowerShell 5.1 语法检查：`collect-marketdata-evidence.ps1`、`run-marketdata-session.ps1` 均 OK

## 3. 未做/留待后续 Stage

- 未实现 MD-01（分页短锁、健康循环缓存 checkpoint、归档后台任务、`LiveDerivedRebuild` 默认值、旧 `/api/bars` 保护）→ Stage 2；
- 未实现 MD-02（EventIndex/EventCount、快照组、重排窗口、连续 checkpoint、`market_data_gaps`、SchemaVersion 2）→ Stage 3；
- 未实现 MD-03（CTP 丢弃健康降级/缺口、Raw 异步背压、Bar 受控丢弃、Hub/Push/Router 治理）→ Stage 4；
- `marketdata.ctp.ticks.dropped` 等新指标当前仅暴露/告警，尚未改变 `IsHealthy` 判定（Stage 4 生效）；
- `marketdata.raw.reorder.depth` 占位为 0，待 Stage 3（MD-02）引入重排窗口后接入真实值；
- 需要在真实/临时会话中进一步验证新指标在 Prometheus `/metrics` 与证据摘要中的命名与采集结果（已通过 MeterListener 单测与脚本语法检查，尚未启动实际 Worker 采集会话验证）。

## 4. 下一步建议

按计划进入 **Stage 2（MD-01，附录 I §I.5）**：先基于 Stage 1 的复现测试改造分页短锁读取、健康主循环内存 checkpoint、归档后台任务、`LiveDerivedRebuild=false` 与旧 `/api/bars` 保护；实现时同步把上述 `KnownIssue_*` 用例更新为修复后期望。
