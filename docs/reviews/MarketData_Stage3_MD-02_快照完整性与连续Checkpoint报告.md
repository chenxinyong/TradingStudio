# MarketData Phase 1 Stage 3 实施报告 — MD-02 快照完整性与连续 Checkpoint

- 日期：2026-12-28
- 分支：`feature/marketdata-reliability-v1`
- 依据：`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（E.5 Stage 3）、V1.0 设计基线附录 I §I.4
- 状态：Stage 3 已完成（最小实现，未修改历史数据、现有 Raw 表主键/列或生产配置）

## 1. 完成内容

| 设计项（附录 I §I.4） | 实现 |
| --- | --- |
| `EventIndex/EventCount` 元数据 | `MarketEventHeader` 增加 init 属性 `EventIndex`、`EventCount`（默认 0 表示遗留单事件）；`CtpMarketEventNormalizer.TryNormalize` 为每个快照事件赋值（0..N-1 / N） |
| 快照组完整性 | `RawMarketDataWriter` 按 `(Sequence, EventIndex, EventCount)` 重组快照；只把完整快照送入持久化；不完整快照在缺口超时后记录 `IncompleteSnapshot` 缺口并推进；遗留 `EventCount=0` 事件按单事件快照兼容 |
| 乱序重排与连续 checkpoint | RawWriter 维护 `nextSequence`、`SortedDictionary` 重排窗口、`readyRecords/readyGaps`、缺口计时器（默认 5s，构造参数可测试覆盖）；按 sequence 连续提交，`checkpoint = nextSequence - 1`；批次不拆快照；有更高序号但缺失 `nextSequence` 时超时记 `MissingSnapshot` 缺口后推进 |
| 事务持久化 | `IRawMarketDataStore` 增加默认接口方法 `WriteSnapshotBatchAsync`（旧 mock 兼容回退）；`DuckDbRawMarketDataStore` 新增 `market_data_gaps` 表并在同一事务写入 Raw 事件 + 缺口 + checkpoint；仅 Commit 成功后更新 `_lastCheckpointSequence` 与 `LastCheckpointSequence` 缓存 |
| SchemaVersion 2 | RawWriter 对带快照元数据（`EventCount>0`）的新 Raw 记录写入 `SchemaVersion=2`；遗留事件保持 `SchemaVersion.Current`；读取器按 `EventCount=0` 兼容旧数据/旧库 |
| 测试 | 新增 `RawWriterPersistsCompleteSnapshotsAndRecordsMissingGap`（缺失序号 2 超时记录缺口、checkpoint 推进到 3、Raw 重放 4 条且 SchemaVersion=2）与 `RawWriterOrdersOutOfOrderSnapshotsBeforeAdvancingCheckpoint`（先到 seq2 后到 seq1 连续提交，checkpoint=2）；Stage 1/2 其余测试保持通过 |

## 2. 验证结果

- `dotnet build TradingStudio.sln --configuration Release --no-restore`：**0 警告 0 错误**
- `dotnet test TradingStudio.sln --configuration Release --no-build --no-restore`：**263/263 通过**
  - MarketData：Ctp 153、Api 23、Persistence.DuckDB 23、Archive.Parquet 13、Architecture 5；非 MarketData：Risk 11、Client.Cli 18、Architecture 17

## 3. 已知限制与后续项

- **D-01 未修复**：同一快照多个 Depth 事件仍共享 `(Sequence, Kind)`，Raw 表主键 `(instrument_id, event_sequence, event_kind)` 仍会冲突；Stage 3 未修改 Raw 主键（按设计需单独审批）；Stage 1 的 `KnownIssue_MultipleDepthEventsWithSameSequenceAndKindFailToPersist` 与 `KnownIssue_FiveLevelDepthSharesSequenceAndKind` 保留作为 D-01 复现基线。
- **快照组入队尚未原子化**：当前 Router 仍逐事件 `TryWrite` 到 Raw 队列，由 RawWriter 重组完整快照后原子提交；设计中的 `NormalizedSnapshot` 整组原子入队/单 Channel 写待 Stage 4 或后续优化（不影响完整快照不提交与缺口记录）。
- **缺口表暂无查询 API/健康聚合**：`market_data_gaps` 已落库，但未提供 API/CLI/质量报告查询；`marketdata.raw.reorder.depth` 目前仍为占位 0，未接入真实重排深度。
- **旧直接 store API**：`DuckDbRawMarketDataStore.WriteRawBatchAsync` 保留旧兼容语义（仍取批内 max sequence）；生产路径已使用 `WriteSnapshotBatchAsync`，Stage 1 两个直接 store 的 `KnownIssue_*checkpoint` 测试保留作为 legacy 兼容说明。
- **未测项**：真实全市场规模下的重排窗口/内存/延迟压测尚未执行；M2-T1～T11 中元数据、缺口超时、乱序、旧兼容已测，强制进程崩溃/提交失败注入、多分片并发仍待补充。

## 4. 下一步

进入 Stage 4（MD-03，附录 I §I.6）：CTP `_ticks` 丢弃接入健康降级/DataGap、Raw 快照组异步背压、Bar 受控丢弃不触发重连、Hub/Push 慢订阅者隔离、Router 单合约异常隔离及队列满故障注入测试。
