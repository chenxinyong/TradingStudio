# MarketData Phase 1 Stage 4 实施报告 — MD-03 队列溢出与背压治理

- 日期：2026-12-28
- 分支：`feature/marketdata-reliability-v1`
- 依据：`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（E.5 Stage 4）、V1.0 设计基线附录 I §I.6
- 状态：Stage 4 已完成（采用受控丢弃回退策略；未改存储格式与历史数据）

## 1. 完成内容

| 设计项（附录 I §I.6） | 实现 |
| --- | --- |
| CTP `_ticks` 丢弃健康降级 | `WorkerHealth`：`ctpDropped > 0` 时 `IsHealthy=false`，`degradedReasons` 增加 `ctpDropped`；健康字段保留 `ctpDropped/ctpQueueDepth/ctpQueuePeak` |
| CTP 丢弃缺口记录 | Worker 检测到 shard 丢弃增量时异步写入 `market_data_gaps`（stage=`Ingest`, reason=`CtpQueueFull`, details 含 shard/增量/队列深度/峰值）；`IRawMarketDataStore` 新增兼容默认方法 `RecordGapAsync`，DuckDB 实现插入缺口表 |
| Raw 队列满不触发重连/退出 | `WorkerEventRouter.Route` 在 `RawMarketDataWriter.TryWrite` 失败时不再抛 `IOException`，改为 `RawQueueDrops++` 并继续执行展示/聚合；缺失快照由 MD-02 RawWriter 的缺口超时记录 `MissingSnapshot/IncompleteSnapshot`；Worker 健康循环遇到 `Dropped != 0` 不再抛异常终止，继续运行并保持健康降级（`dropped`） |
| Raw/Bar 丢弃指标接入 | Worker 将 `router.RawQueueDrops` / `router.BarQueueDrops` 计入 `raw.dropped` / `bars.dropped` 指标与健康 |
| Bar 队列受控丢弃 | `MinuteBarWriter.TryWrite` 失败时 Router 只累加 `BarQueueDrops`，不再抛 `IOException`/触发分片重连 |
| 聚合异常隔离 | `WorkerEventRouter` 聚合异常捕获后仅累加 `AggregationErrors`（`router.errors` 指标），不再向上抛到 `ReconnectController` |
| Hub/Push 观测 | 保留并接入 `hub.dropped` 指标；Push 慢客户端断开与 `PushDropped` 逻辑保持 |
| 测试更新 | 原 `KnownIssue_RouterThrowsWhenRawQueueIsFull` 更新为 `RouterIsolatesRawQueueFullWithoutThrowing`，断言 Route 不抛异常且 `RawQueueDrops > 0`、Writer `Dropped > 0` |

## 2. 验证结果

- `dotnet build TradingStudio.sln --configuration Release --no-restore`：**0 警告 0 错误**
- `dotnet test TradingStudio.sln --configuration Release --no-build --no-restore`：**263/263 通过**

## 3. 已知限制与后续项

- **Raw 队列异步背压未实现**：设计附录 I §I.6 的默认方案为 `NormalizedSnapshot` 整组原子入队 + `WriteSnapshotAsync` 异步背压；本阶段采用设计允许的回退策略：保持 `TryWrite` 非阻塞 + 受控丢弃计数 + 健康降级 + MD-02 缺口超时记录。后续如需消除丢弃，需要按设计把 Router/RawWriter 改为快照组异步等待队列（涉及 `ReconnectController` 回调异步化）。
- **Bar 缺口/重建标记**：当前 Bar 丢弃只计数/健康降级，未落库 `market_data_gaps` 逐条记录，也未自动触发重建（可由 Raw 重建，留待 Phase 2 MD-06 完善）。
- **Hub/Push 慢会话测试**：未新增 Hub 慢订阅者/慢 SignalR 客户端故障注入测试；现有 `MarketPushService` 机制保留。
- **D-01 仍未修复**：多档 Depth 共享 `(Sequence, Kind)` 与 Raw 主键冲突仍在，需单独审批 Raw 主键方案。
- **未做真实会话/压测验证**：CTP 队列溢出、Raw/Bar 队列满的故障注入目前以 Router 测试为主，未在真实 Worker 会话中演练。

## 4. 下一步

按计划进入 Stage 5：D-01 防护检查（不修改 Raw 主键）、质量运营验证、真实交易日观察窗口与 Phase 1 收口报告；之后等待人工确认再进入 Phase 2（MD-04/MD-05/MD-06）。
