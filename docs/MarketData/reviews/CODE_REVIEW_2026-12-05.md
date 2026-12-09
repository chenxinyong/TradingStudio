# MarketData 代码审核报告

> 历史审核记录（2026-12-05）：记录当时的缺陷与修复。后续 V1.1 已移除
> SSE/gRPC，当前接口与实现以 `docs/MarketData/README.md` 和
> `TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md` 为准。

| 项目 | 内容 |
| --- | --- |
| 审核日期 | 2026-12-05 |
| 审核对象 | `src/Server/MarketData/` 独立行情平台（解决方案 `TradingStudio.sln`） |
| 代码基线 | `master` 分支，提交 `6a88f4cb9`（platform）、`d7e20357a`（production worker） |
| 审核范围 | `src/` 约 9,000 行 C#，`src/Tests/` 约 2,500 行，部署脚本、配置、README |
| 审核方式 | 全量静态代码阅读 + Release 全量测试 + 关键运行时行为实测 |
| 测试结果 | 审核时 `73 passed / 0 failed`；修复后 `149 passed / 0 failed` |
| 审核结论 | **架构方向正确，但生产就绪度不足**：存在 4 个阻断级缺陷、10 个重要缺陷，当前不建议直接上生产 |
| 修复进展 | P0-1～P0-4、P1-1～P1-10 已修复，P2 已收尾（P2-4 为性能缓解）；详见第 11 节 |

---

## 1. 执行摘要

MarketData 的分层设计、raw-first 持久化、回放重建、质量标记和 Parquet 校验都做得不错，Architecture.Tests 也强制了 neutral 项目与 CTP/LEAN 的隔离。作为 M11 平台原型，它已经具备完整的数据链路。

但“完成生产行情采集 Worker 编排”这个目标目前没有达成。最核心的问题是三条生产主路径都不可用：

1. **盘中重启会失败**——启动恢复的窗口起点不是整分钟，重建出的第一根 K 线会被替换校验拒绝。
2. **重启/断线重连后写入会失败**——normalizer 的 sequence 每次从 1 开始，与 DuckDB 的 raw 主键冲突。
3. **收到行情后断线会静默停止**——重连控制器在 `attempt = 0` 时调用退避函数抛异常，任务 fault，但 Worker 健康检查发现不了。

在此之上还有派生 K 线锚点漂移、Day K 线完整性错误、周一归档漏数据、交易时段表不完整、DropWrite 静默丢包、API 与 Worker 争用 DuckDB、实时流永远为空等数据正确性和可用性问题。

建议按本报告第 8 节的顺序修复：先修 P0 的 4 项并补回归测试，再处理数据正确性，最后做 API 与 Worker 的进程/数据边界架构决策。

---

## 2. 架构评价

### 2.1 优点

- **依赖方向干净**：`TradingStudio.MarketData.Abstractions` 不依赖任何实现；CTP 类型只出现在 `TradingStudio.MarketData.Adapters.Ctp` 和 SimNow 工具中；`ArchitectureTests` 对此有强制检查。
- **raw-first 设计正确**：先持久化中性事件，再从 raw 回放重建分钟线和派生线；revision、quality、gap、schema version 随数据一起持久化，便于审计和修正。
- **写入路径合理**：CTP 回调只做快照拷贝，归一化和持久化在独立任务中完成；Raw 和 Bar writer 都有有界队列、批次刷盘和停机 drain。
- **DuckDB 使用规范**：批量写入使用 Appender + 事务，分钟线/派生线使用 `ON CONFLICT` upsert，替换操作在事务内完成。
- **Parquet 归档可验证**：按 trading day / resolution / instrument 分区，catalog 记录行数、字节数、SHA-256、writer/schema 版本，并提供全量校验。
- **凭据处理得当**：CTP 密码/授权码不写入仓库，`CtpSettings.ToString()` 做了脱敏，配置按命令行 → 环境变量 → 本地文件分级读取。
- **运维基础具备**：健康文件原子写入，Windows Service 安装/发布脚本齐全。

### 2.2 主要风险

| 风险域 | 说明 |
| --- | --- |
| 生命周期 | 重启、断线重连、启动恢复三条主路径均存在必现或高概率失败 |
| 数据正确性 | 派生 K 线分块、Day 完整性、交易时段、归档窗口存在系统性偏差 |
| 可观测性 | DropWrite 导致丢包计数失真；拒绝快照不影响健康状态 |
| 进程边界 | Worker 与 API 是两个进程，却共享同一个 DuckDB 文件和“进程内”事件 Hub |
| 测试覆盖 | 73 个测试全部通过，但集中在 happy path，未覆盖上述失败模式 |

---

## 3. 问题汇总

| ID | 级别 | 领域 | 问题 | 触发条件 |
| --- | --- | --- | --- | --- |
| P0-1 | 阻断 | 恢复 | 恢复窗口未按分钟对齐，盘中重启失败 | 最近两天有 raw 数据时重启 |
| P0-2 | 阻断 | 持久化 | sequence 重连/重启后从 1 开始，Raw 主键冲突 | 断线重连或 Worker 重启后写首批数据 |
| P0-3 | 阻断 | 重连 | 收到行情后断线，退避函数抛异常，采集静默停止 | 任意一次“有行情后断线” |
| P0-4 | 阻断 | 连接 | MD 登录/订阅无超时，Shard 永久挂起 | 前置不回包或在应答前断开 |
| P1-1 | 重要 | 聚合 | 派生 K 线窗口锚点漂移，产生重叠行 | 盘中持续 flush |
| P1-2 | 重要 | 聚合 | Day K 线不完整也标 complete，同一交易日多行 | 恢复/收盘/窗口不完整时 |
| P1-3 | 重要 | 归档 | 周一凌晨（周五夜盘）漏归档，停机日不补 | 周一归档、Worker 停机跨日 |
| P1-4 | 重要 | 日历 | SHFE 01:00 品种和 CFFEX 日盘时段错误 | 配置 cu/al/zn/IF/IC 等品种 |
| P1-5 | 重要 | 可观测性 | DropWrite 使丢包计数恒为 0，行情静默丢失 | 消费端慢于生产端 |
| P1-6 | 重要 | API | API 与 Worker 同时读写同一 DuckDB，`/api/bars` 失败 | 同机同时运行两个进程 |
| P1-7 | 重要 | API | `/api/stream`、gRPC 订阅空 Hub，永远无事件 | 按文档启动 API + Worker |
| P1-8 | 重要 | 启动 | TD 查询业务错误直接终止 Worker 启动 | CTP 返回非零 ErrorID |
| P1-9 | 重要 | 合约发现 | CZCE 缓存回退可能匹配同品种任意月份 | 缓存中含多个 CZCE 月份合约 |
| P1-10 | 重要 | 健康 | 被拒绝快照不影响健康，也不标记 gap | session/catalog 配置不匹配 |
| P2-1 | 改进 | 资源 | 聚合器已完成 K 线永不清理，内存持续增长 | 长时间连续运行 |
| P2-2 | 改进 | 健康 | `lastBarAt` 在任意 tick 上更新，语义错误 | 持续采集时 |
| P2-3 | 改进 | API | 归档不存在返回 500；每次查询全量校验归档 | 归档未生成/归档变大 |
| P2-4 | 改进 | 性能 | 每次分钟 flush 重建约 2 天全部分辨率 | 品种多、盘中高频 |
| P2-5 | 改进 | 部署 | 服务默认 LocalSystem，凭据环境变量可能读不到 | Windows Service 部署 |

---

## 4. P0 阻断级问题

### P0-1 恢复窗口不是整分钟，盘中重启必失败

**位置**

- [MarketDataWorker.cs:70](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L70)、[MarketDataWorker.cs:98](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L98)
- [MinuteBarAggregator.cs:185-192](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/MinuteBarAggregator.cs#L185-L192)
- [MinuteBarRebuilder.cs:105-110](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/MinuteBarRebuilder.cs#L105-L110)
- [DuckDbRawMarketDataStore.cs:371-377](../../../src/Server/MarketData/TradingStudio.MarketData.Persistence.DuckDB/DuckDbRawMarketDataStore.cs#L371-L377)

**机制**

启动恢复调用 `RecoverAsync(plan, DateTimeOffset.Now.AddDays(-2), DateTimeOffset.Now.AddMinutes(1), ...)`，起点带秒和毫秒。`MinuteBarAggregator` 把第一笔成交归到整分钟，因此重建出的第一根 bar 的 `Start` 会早于恢复起点。随后 `ReplaceMinuteBarsAsync` 在事务内校验：

```csharp
if (bar.Instrument != instrument ||
    bar.Start < start ||
    bar.Start >= end)
{
    throw new ArgumentException(
        "Replacement bars must belong to the requested instrument and range.",
        nameof(bars));
}
```

**影响**

只要最近两天有 raw 数据，盘中重启时第一根重建 bar 的 `Start`（例如 10:31:00）就早于 `start`（例如 10:31:42），恢复流程抛 `ArgumentException`，`ExecuteAsync` 退出，Windows Service 启动失败。该问题是确定性的，不是低概率竞态。

**修复建议**

- 恢复和替换前把 `start` floor 到分钟；更稳妥的是按 session 起点或交易日边界对齐。
- 对 `end` 做同样的边界处理，避免把当前未完成的分钟标记为 complete。
- 增加回归测试：`start = 2026-12-03T10:31:42+08:00`，raw 中含 `10:31:43` 的成交。

---

### P0-2 sequence 重连/重启后从 1 开始，Raw 主键冲突

**位置**

- [CtpMarketEventNormalizer.cs:12](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/CtpMarketEventNormalizer.cs#L12)、[CtpMarketEventNormalizer.cs:81](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/CtpMarketEventNormalizer.cs#L81)
- [CtpMarketDataSession.cs:37-39](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/CtpMarketDataSession.cs#L37-L39)
- [MarketDataWorker.cs:117-131](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L117-L131)
- [DuckDbRawMarketDataStore.cs:69](../../../src/Server/MarketData/TradingStudio.MarketData.Persistence.DuckDB/DuckDbRawMarketDataStore.cs#L69)、[:133-185](../../../src/Server/MarketData/TradingStudio.MarketData.Persistence.DuckDB/DuckDbRawMarketDataStore.cs#L133-L185)

**机制**

`CtpMarketEventNormalizer` 的 `_sequence` 从 0 开始，第一笔快照 `Interlocked.Increment` 后得到 1。每次重连都会通过 `() => new CtpMarketDataSession(...)` 创建新会话，而 `CtpMarketDataSession` 在构造函数里 `new CtpMarketEventNormalizer(...)`，所以每个连接生命周期都重新从 1 开始编号。

Raw 表主键是：

```sql
PRIMARY KEY (instrument_id, event_sequence, event_kind)
```

写入使用 DuckDB Appender，不做去重，也不校验已有 sequence。Worker 启动时虽然读取了 checkpoint，但只用于健康文件展示，没有回填给 normalizer。

**影响**

- **断线重连后首个 1 秒批次**：同一 `instrument_id`、`event_sequence`、`event_kind` 与上一会话重复，Appender.Close/Commit 抛主键冲突；`RawMarketDataWriter` 记录 failure，Worker 主循环检测到后退出（[MarketDataWorker.cs:188](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L188)）。
- **Worker 重启后**：同样复用 1..N，重启后的首次写入失败。P0-1 会先在恢复阶段失败，因此两个问题会叠加。
- **多 shard**：每个 shard 有独立 normalizer，都会从 1 开始；由于主键包含 `instrument_id`，跨 shard 的同 sequence 不冲突，但全局 checkpoint 的语义已经不成立。

**附带问题：checkpoint 可能回退**

`SaveCheckpointCoreAsync` 在 `sequence <= _lastCheckpointSequence` 时跳过写库，但调用方随后无条件把 `_lastCheckpointSequence` 设为本次 `maxSequence`：

```csharp
appender.Close();
await SaveCheckpointCoreAsync(maxSequence, cancellationToken);
await transaction.CommitAsync(cancellationToken);
_lastCheckpointSequence = maxSequence;
```

假设上次持久化 checkpoint 为 100000，重启后新序列为 1..500：第一批跳过写库，但内存 watermark 被降为 500；下一批 1000 > 500，于是把持久化 checkpoint 覆盖成 1000。当前 checkpoint 只用于健康展示，但这个值已经不可信，未来若用于断点续采会直接出错。

**修复建议**

- 用持久化 checkpoint 播种 sequence，并由所有 shard 共享一个进程级单调生成器；或把 sequence 改为 `(session_epoch, local_sequence)` 并纳入主键。
- 让 Raw 写入具备幂等语义（例如 `INSERT OR IGNORE` 仅用于完全相同的重复记录），但不能吞掉重启后的新行情。
- 修正 checkpoint 更新逻辑：只有实际写库成功后才能更新内存 watermark，且 watermark 不得降低。
- 增加回归测试：两个 normalizer 生命周期写同一个 DuckDB 文件；raw 中已有 sequence 1..N 后重启再写。

---

### P0-3 收到行情后断线，重连控制器自己崩溃

**位置**

- [ReconnectController.cs:100-104](../../../src/Server/MarketData/TradingStudio.MarketData.Core/ReconnectController.cs#L100-L104)
- [ReconnectController.cs:130-138](../../../src/Server/MarketData/TradingStudio.MarketData.Core/ReconnectController.cs#L130-L138)
- [ExponentialBackoff.cs:29-34](../../../src/Server/MarketData/TradingStudio.MarketData.Core/ExponentialBackoff.cs#L29-L34)

**机制**

```csharp
await foreach (var marketEvent in _session.ReadAsync(cancellationToken))
{
    _marketEvent?.Invoke(marketEvent);
    attempt = 0;
}
```

每收到一条行情就把 `attempt` 归零。会话结束或断开后进入 catch，记录 `Disconnected`，然后：

```csharp
await Task.Delay(_backoff.GetDelay(attempt), cancellationToken);
```

`GetDelay(0)` 抛 `ArgumentOutOfRangeException`。该调用不在只捕获 `OperationCanceledException` 的 try 内，`RunAsync` 直接 fault。

**影响**

- 任意一次“有行情后断线”都会让该 shard 的重连任务永久停止；Worker 主循环没有检查 controller task，健康文件仍可能显示旧状态，采集静默中断。
- 停机时 `StopAsync` 会 await faulted task，把异常包装成 `Worker cleanup failed`（[MarketDataWorker.cs:329-340](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L329-L340)）。
- 因为 `attempt` 被重置，下一次连接状态是 `Connecting` 而不是 `Reconnecting`，[MarketDataWorker.cs:149-156](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L149-L156) 的累计成交量基线重置不会执行；重连后第一根分钟 K 线的 volume 会异常。

**修复建议**

- 不要用 `attempt = 0` 表示“连接成功”；单独维护 `hasConnected` / `lastConnectedAt`，或至少在退避时使用 `Math.Max(1, attempt)`。
- 连接状态从 `Reconnecting` 进入时保留累计基线重置语义。
- 增加回归测试：session 先 yield 一条 event 再结束，验证控制器继续重连且不 fault。

---

### P0-4 MD 登录/订阅没有超时，Shard 永久挂起

**位置**

- [FtdcMdSession.cs:71](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs#L71)
- [FtdcMdSession.cs:109](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs#L109)
- [FtdcMdSession.cs:191-202](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs#L191-L202)
- [FtdcMdSession.cs:221-224](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs#L221-L224)

**机制**

```csharp
_adapter.Init();
return await _login.Task.WaitAsync(cancellationToken);
```

`ConnectAsync` 只等待登录 TCS，而调用方 `ReconnectController` 传入的是服务 stop token，没有超时。前置断开事件 `OnFrontDisconnected` 只触发状态回调和读侧 cancellation，不会 fault `_login` 或订阅 TCS。订阅路径同理：

```csharp
await subscribed.Task.WaitAsync(cancellationToken);
```

如果 CTP 返回订阅错误但 `Param == IntPtr.Zero`，代码计算出的 `instrumentId` 为空字符串，`_subscriptions.TryGetValue` 失败后直接 return，TCS 永远不会完成。

**影响**

MD 前置接受 TCP 连接但不返回登录应答、或在应答前断开时，`ReconnectController.RunAsync` 卡在 `ConnectAsync`，不会进入 `Disconnected`/退避，Shard 永远停在 `Connecting`。Worker 进程活着、健康文件可能显示 Connecting，但没有任何数据。订阅阶段同理。

**修复建议**

- 登录和订阅都加超时（stop token + timeout linked token），超时后 fault 对应 TCS 并进入重连。
- `OnFrontDisconnected` 中 fault `_login` 和所有 pending subscription TCS。
- 处理 `OnRspSubMarketData` 的 `Param == IntPtr.Zero` 错误分支，按请求顺序或额外的请求 ID 映射完成 TCS。

---

## 5. P1 重要问题

### P1-1 派生 K 线窗口锚点漂移，产生大量重叠行

**位置**

- [MinuteBarWriter.cs:171-180](../../../src/Server/MarketData/TradingStudio.MarketData.Storage/MinuteBarWriter.cs#L171-L180)
- [DerivedBarAggregator.cs:61-85](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/DerivedBarAggregator.cs#L61-L85)
- [DuckDbRawMarketDataStore.cs:404-420](../../../src/Server/MarketData/TradingStudio.MarketData.Persistence.DuckDB/DuckDbRawMarketDataStore.cs#L404-L420)

**机制**

每次分钟线 flush：

```csharp
var start = instrumentGroup.Min(bar => bar.Start).AddDays(-1);
var end = instrumentGroup.Max(bar => bar.End).AddDays(1);
await _derivedRebuilder.RebuildAsync(instrumentGroup.Key, start, end, ...);
```

`start` 是“本轮最早完成的分钟线 - 1 天”，即一个盘中时刻。`DerivedBarAggregator.AggregateIntraday` 以输入范围里的第一根分钟线作为分块锚点：

```csharp
if (current is null)
{
    current = [];
    nextAllowedStart = bar.Start;
}
```

`ReplaceDerivedBarsAsync` 只删除 `start_time >= start AND start_time < end` 的派生行。

**影响**

下一次 flush 的 `start` 前移一分钟，分块锚点随之偏移，上一轮生成的、起点早于新 `start` 的派生行不会被删除。3m/5m/15m/30m/1h 会逐步累积重叠 bucket；Day 线则会每轮生成一根起点不同的截断行。盘中运行越久，数据污染越严重。

**修复建议**

- 派生分块按 session 起点（或固定时钟边界）锚定，而不是按输入范围的第一根 bar。
- 替换时按“完整受影响交易日/会话”删除，而不是只删 `[start, end)`。
- 或者更简单：每次按 `(instrument, trading_day)` 全量重算该交易日的派生线。
- 增加回归测试：连续两次 flush，验证 5m 行数不增长、bucket 起点稳定。

---

### P1-2 Day K 线不完整也标 complete，同一交易日可能多行

**位置**

- [DerivedBarAggregator.cs:43-48](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/DerivedBarAggregator.cs#L43-L48)
- [DerivedBarAggregator.cs:102](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/DerivedBarAggregator.cs#L102)、[:128](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/DerivedBarAggregator.cs#L128)
- [DerivedBarAggregator.cs:112-118](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/DerivedBarAggregator.cs#L112-L118)

**机制**

```csharp
foreach (var dayGroup in ordered.GroupBy(bar => (bar.Instrument, bar.TradingDay)))
{
    result.Add(Combine(dayGroup, BarResolution.Day));
}
```

`Combine` 的 `expectedLength` 默认是 `true`，完整性判断为：

```csharp
expectedLength && values.All(bar => bar.IsComplete)
```

只要范围内的分钟线都是 complete，哪怕只覆盖半个交易日，Day 线也会被标记为 `IsComplete=true`。Day 线的 `Start` 取范围内第一根分钟线的起点，而不是交易日/夜盘起点。

**影响**

- 盘中恢复或按窗口重建时，会生成一根“完整”的半天 Day 线。
- 旧的完整 Day 行起点更早，不会被 `ReplaceDerivedBarsAsync` 删除，同一交易日出现多行 Day 数据。
- 下游按 `trading_day` 查询时会拿到多根互相矛盾的日线。

**修复建议**

- Day 线完整性按“覆盖该交易日所有 session”判断，而不是只看分钟内 `IsComplete`。
- Day 线替换按 `(instrument, trading_day)` 维度删除。
- 修正 [DerivedBarAggregator.cs:117](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/DerivedBarAggregator.cs#L117) 的无效三元表达式：

```csharp
resolution == BarResolution.Day ? first.Start : first.Start
```

两个分支完全相同，疑似原意是 `values.Min(bar => bar.Start)` 或 session 起点。

---

### P1-3 Parquet 归档漏掉周一凌晨（周五夜盘），且不补归档

**位置**

- [WorkerArchiveService.cs:41-48](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerArchiveService.cs#L41-L48)
- [MarketDataWorker.cs:217-236](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L217-L236)
- [SessionCalendar.cs:69-72](../../../src/Server/MarketData/TradingStudio.MarketData.Core/SessionCalendar.cs#L69-L72)

**机制**

归档窗口固定为：

```csharp
var start = new DateTimeOffset(
    tradingDay.AddDays(-1).ToDateTime(new TimeOnly(20, 0), DateTimeKind.Unspecified),
    TimeSpan.FromHours(8));
var end = new DateTimeOffset(
    tradingDay.ToDateTime(new TimeOnly(16, 0), DateTimeKind.Unspecified),
    TimeSpan.FromHours(8));
```

周一的夜盘属于周五 21:00 - 周六 02:30，`SessionCalendar` 会把周五夜盘归到周一交易日，但归档窗口从周日 20:00 开始，完全覆盖不到周五夜盘。分钟线和派生线也按同一窗口读取。

Worker 只归档 `localNow.Date.AddDays(-1)`，且 `archivedThrough` 只保存在内存；停机错过的交易日不会补归档。空分区不设置 `archivedThrough`，周末候选日会按健康检查周期反复重试。

**影响**

- 每个周一的 Parquet 分区都缺少周五夜盘 raw、分钟线和派生线。
- Worker 停机跨过某交易日后，该交易日永远不会被归档。
- 周末空分区每 5 秒重试一次，产生无意义 I/O 和日志。

**修复建议**

- 归档窗口起点按“上一个交易日 20:00”计算，而不是 `tradingDay - 1`。
- 持久化 `archivedThrough` 游标，启动时扫描缺失交易日并补归档。
- 空分区也推进游标，避免反复重试。
- 增加回归测试：周五夜盘 + 周一日盘，验证周一分区包含完整数据。

---

### P1-4 交易日历不完整：SHFE 01:00 品种和 CFFEX 时段错误

**位置**

- [ChinaFuturesSessions.cs:41-43](../../../src/Server/MarketData/TradingStudio.MarketData.Core/ChinaFuturesSessions.cs#L41-L43)、[:52-57](../../../src/Server/MarketData/TradingStudio.MarketData.Core/ChinaFuturesSessions.cs#L52-L57)、[:77-78](../../../src/Server/MarketData/TradingStudio.MarketData.Core/ChinaFuturesSessions.cs#L77-L78)
- [CtpMarketEventNormalizer.cs:48-55](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/CtpMarketEventNormalizer.cs#L48-L55)

**机制**

当前实现把所有夜盘统一成 23:00 结束，只有 `AU/AG/SC/LU/BC` 延到 02:30；日盘统一为 09:00-10:15 / 10:30-11:30 / 13:30-15:00。

与实际市场不符的部分：

| 交易所/品种 | 实际时段 | 当前代码 |
| --- | --- | --- |
| SHFE cu/al/zn/pb/ni/sn/ss/ao | 夜盘 21:00-01:00 | 23:00 结束 |
| INE BC | 夜盘 21:00-01:00 | 02:30 结束 |
| CFFEX IF/IC/IH/IM | 09:30-11:30 / 13:00-15:00 | 09:00-10:15 / 10:30-11:30 / 13:30-15:00 |
| CFFEX 国债 | 09:30-11:30 / 13:00-15:15 | 同上 |

**影响**

上述品种的有效 tick 会被 normalizer 判定为 “outside configured sessions” 并拒绝。由于拒绝路径不标记 gap、不影响健康（见 P1-10），表现为“Worker 健康但分钟线长期为空”。

**修复建议**

- 改为按交易所/品种维护 session 表，至少补齐 01:00 组和 CFFEX 日盘。
- 对未支持的品种在启动时直接报配置错误，而不是静默丢弃 tick。
- 增加测试覆盖每个交易所的代表品种。

---

### P1-5 DropWrite 让丢包计数恒为 0，行情静默丢失

**位置**

- [FtdcMdSession.cs:45-50](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs#L45-L50)、[:317-324](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs#L317-L324)
- [MarketEventHub.cs:31-37](../../../src/Server/MarketData/TradingStudio.MarketData.Core/MarketEventHub.cs#L31-L37)、[:58-66](../../../src/Server/MarketData/TradingStudio.MarketData.Core/MarketEventHub.cs#L58-L66)
- [WorkerEventRouter.cs:37-41](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerEventRouter.cs#L37-L41)

**机制**

`BoundedChannelFullMode.DropWrite` 的语义是“队列满时丢弃正在写入的项”。实测（当前机器 .NET SDK 11.0.100 / 运行时 11.0.0）：

```text
write 1: True
write 2: True
write 3 (full): True
write 4 (full): True
reader got: [1, 2]
```

即队列满时 `TryWrite` 仍返回 `true`，但数据已被丢弃。因此：

```csharp
if (_ticks.Writer.TryWrite(snapshot))
{
    Interlocked.Increment(ref _queued);
}
else
{
    Interlocked.Increment(ref _dropped);
}
```

`_dropped` 永远为 0，`_queued` 跟着 `_received` 一起增长。`MarketEventHub.Publish` 同理永远返回 `true`，WorkerEventRouter 的 IOException 防护、健康文件的 dropped 字段、SimNow smoke 的 `Dropped == 0` 断言全部失效。

**影响**

CTP 回调线程生产速度超过消费者时，tick 被静默丢弃；Worker 仍报告 healthy。对于行情采集系统，这是最危险的一类故障：数据已经缺失，但没有留下任何可观测证据。

**修复建议**

- 沿用 `RawMarketDataWriter` 的做法：先用 `Interlocked` pending 计数做容量预检，再 `TryWrite`。
- 或改用 `BoundedChannelFullMode.Wait`，在回调线程外异步等待；但不要阻塞 CTP native 回调线程。
- 至少保证丢弃时 `Dropped` 计数可见，并纳入健康判定。

---

### P1-6 API 与 Worker 同时打开同一个 DuckDB，`/api/bars` 必失败

**位置**

- [TradingStudio.MarketData.Api/Program.cs:21-31](../../../src/Server/MarketData/TradingStudio.MarketData.Api/Program.cs#L21-L31)
- [TradingStudio.MarketData.Api/appsettings.Api.json:3](../../../src/Server/MarketData/TradingStudio.MarketData.Api/appsettings.Api.json#L3)
- [TradingStudio.MarketData.Worker/appsettings.json:3](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/appsettings.json#L3)
- [MarketDataWorker.cs:45](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L45)

**机制**

API 注册的单例直接以 read-write 打开数据库：

```csharp
builder.Services.AddSingleton<DuckDbRawMarketDataStore>(provider =>
{
    var options = ...;
    return new DuckDbRawMarketDataStore(options.DatabasePath);
});
```

Worker 也以 read-write 持有同一个 `data/market-data.duckdb`。DuckDB 的文件锁不允许两个进程同时读写同一数据库文件；第二个进程首次查询会抛 “File is already open”。

**影响**

按 README 的同机部署，Worker 先启动则 `/api/bars` 首次查询 500；API 先启动则 Worker 启动失败。仅把 API 改成 read-only 也不够，因为写进程持有文件锁时只读进程同样会被拒绝。

**修复建议**

- 首选：把 API 放入 Worker 进程内宿主（ASP.NET Core + `BackgroundService`），共享同一个 store 和 hub。
- 或者：Worker 定期导出只读副本/快照供 API 查询，或引入独立的查询服务/消息队列。
- 在两个 appsettings 中使用不同数据库路径只能缓解启动冲突，不能提供实时数据。

---

### P1-7 `/api/stream` 和 gRPC 永远收不到事件

**位置**

- [TradingStudio.MarketData.Api/Program.cs:20](../../../src/Server/MarketData/TradingStudio.MarketData.Api/Program.cs#L20)
- [InProcessMarketDataConsumer.cs:32-42](../../../src/Server/MarketData/TradingStudio.MarketData.Consumer/InProcessMarketDataConsumer.cs#L32-L42)
- [MarketDataWorker.cs:88](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L88)
- [WorkerEventRouter.cs:37](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerEventRouter.cs#L37)

**机制**

`InProcessMarketDataConsumer.StreamAsync` 订阅的是注入的 `MarketEventHub`。API 进程中注册的是 `AddSingleton<MarketEventHub>()`，但没有任何代码向它 publish。唯一调用 `MarketEventHub.Publish` 的地方是 Worker 进程里的 `WorkerEventRouter`，使用的是 Worker 自己 `new` 的 Hub。

**影响**

SSE 请求会先写入 200 响应头，然后一直阻塞；gRPC `StreamEvents` 同样没有事件。API 测试通过是因为 `MarketDataApiFactory` 把 `IMarketDataConsumer` 替换成了会主动 yield 事件的 fake。

**修复建议**

- 统一宿主：在 Worker 进程内托管 API，共享 Hub 和 store。
- 或通过命名管道/gRPC/消息队列把 Worker 的事件转发给 API。
- 如果短期不实现，README 应明确标注 streaming 在分离部署下不可用。

---

### P1-8 TD 查询业务错误会直接终止 Worker 启动

**位置**

- [MarketDataWorker.cs:445-497](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L445-L497)
- [FtdcTdSession.cs:230-235](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcTdSession.cs#L230-L235)

**机制**

`QueryContractWithRetryAsync` 只捕获超时：

```csharp
catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
{
    _logger.LogWarning(...);
}
```

但 TD 查询返回非零 CTP ErrorID 时，`CompleteInstrumentResponse` 会把 TCS 置为异常：

```csharp
query.TrySetException(new InvalidOperationException(
    $"Instrument query failed: {arguments.RspInfo.GetMessage()}"));
```

`InvalidOperationException` 不在 catch 范围内，会逃出 `DiscoverSubscriptionPlanAsync`，终止 `ExecuteAsync`，也走不到 `AllowContractCacheFallback` 的缓存兜底。

**影响**

SimNow/柜台返回一次瞬时限流或“查询未就绪”，Worker 就退出，而不是重试或使用本地合约缓存。对于无人值守服务，这会直接导致停机。

**修复建议**

- 把 CTP 业务错误纳入重试/兜底路径，而不是只处理超时。
- 明确哪些错误可重试、哪些应快速失败；对可重试错误记录响应码和消息。

---

### P1-9 CZCE 合约缓存回退可能订阅错月份

**位置**

- [WorkerSubscriptionPlanner.cs:86-95](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerSubscriptionPlanner.cs#L86-L95)
- [MarketDataWorker.cs:416-419](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L416-L419)

**机制**

```csharp
return string.Equals(
    CtpSymbolMapper.CanonicalSymbol(
        contract.ExchangeId, contract.InstrumentId, contract.Expiry.Value),
    CtpSymbolMapper.CanonicalSymbol(
        contract.ExchangeId, requestedInstrument, contract.Expiry.Value),
    StringComparison.OrdinalIgnoreCase);
```

对 CZCE，`CanonicalSymbol` 会把任意 3/4 位后缀统一改写成 `product + candidateExpiry.yyMM`。请求符号自身的年月被丢弃，因此 `SA2605` 与同品种任意月份合约都能匹配。

缓存兜底又使用：

```csharp
match = cached.FirstOrDefault(instrument =>
    WorkerSubscriptionPlanner.Matches(requested, instrument));
```

没有 `Build` 中的歧义检查，最终可能选中缓存里的第一个 SA 合约（例如 SA705），而不是请求的 SA2605。

**影响**

系统会静默订阅并持久化错误的合约月份；下游使用的 instrument id 与配置意图不一致，且日志只有一条泛化的 “using validated local contract cache”。

**修复建议**

- 单独解析请求中的年月，与候选合约的 `Expiry` 比较，而不是用候选 expiry 反向规范化请求。
- 缓存回退也要求唯一匹配，多个匹配时报歧义错误。

---

### P1-10 被拒绝的快照不影响健康，也不标记 gap

**位置**

- [CtpMarketDataSession.cs:82-87](../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/CtpMarketDataSession.cs#L82-L87)
- [MarketDataWorker.cs:124-130](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L124-L130)
- [WorkerHealth.cs:98-100](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerHealth.cs#L98-L100)

**机制**

归一化失败时：

```csharp
if (!_normalizer.TryNormalize(reader.Current, events, out var error))
{
    _rejectedSnapshot?.Invoke(error ?? "The snapshot was rejected.");
    continue;
}
```

Worker 的回调只做：

```csharp
_health.IncrementRejectedSnapshot();
_logger.LogWarning(...);
```

`WorkerHealth` 的 `healthy` 判断只检查连接、failure 和 dropped，不检查 rejected，也不在聚合器上标记 gap。

**影响**

如果 session 表或 catalog 配错导致整类 tick 被拒，Worker 仍报告 `healthy: true`，分钟线为空，质量标记也不反映缺失。这与 P1-4 叠加时尤其危险。

**修复建议**

- 连续拒绝超过阈值（例如 100 条或 10 秒）时让会话失败并重连。
- 至少把 rejected 纳入健康判定，并把当前活跃分钟标记为 gap。
- 记录拒绝原因的分类统计，便于定位 session/catalog 配置问题。

---

## 6. P2 改进项

### P2-1 聚合器已完成 K 线永不清理

**位置**：[MinuteBarAggregator.cs:118](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/MinuteBarAggregator.cs#L118)、[:228](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/MinuteBarAggregator.cs#L228)、[:295](../../../src/Server/MarketData/TradingStudio.MarketData.Aggregation/MinuteBarAggregator.cs#L295)

`_completed` 用于处理晚到 tick 的 revision，只增不删。晚到 revision 实际只需要最近几分钟的数据。50 个品种连续运行一个月，`_completed` 会积累几十万个 `WorkingBar`，RSS 持续上涨，与 README 中“Worker RSS 稳定”的验收目标冲突。

**建议**：按时间/条数裁剪（例如保留最近 2 个交易日），或使用有界 LRU。

### P2-2 `lastBarAt` 语义错误

**位置**：[MarketDataWorker.cs:164-169](../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs#L164-L169)

```csharp
if (_barWriter.GetMetrics().Written > 0)
{
    Interlocked.Exchange(ref lastBarTicks, marketEvent.Header.ExchangeTime.UtcTicks);
}
```

只要 writer 曾经写过任意一根 bar，后续每个 tick 都会刷新 `lastBarAt`。健康文件里的 “last bar” 实际上是最后一个 tick 的时间，无法用于判断分钟线是否仍在产出。

**建议**：由 `MinuteBarWriter` 在实际写入 bar 时记录最后一根 bar 的时间/起点，health 直接读取该值。

### P2-3 归档 API 的错误码与校验成本

**位置**：[MarketDataArchiveService.cs:29-30](../../../src/Server/MarketData/TradingStudio.MarketData.Api/Services/MarketDataArchiveService.cs#L29-L30)、[ApiExceptionHandler.cs:13-16](../../../src/Server/MarketData/TradingStudio.MarketData.Api/Middleware/ApiExceptionHandler.cs#L13-L16)、[ParquetArchive.cs:154-176](../../../src/Server/MarketData/TradingStudio.MarketData.Archive.Parquet/ParquetArchive.cs#L154-L176)

- 归档文件不存在时 `ReadCatalogAsync` 抛 `FileNotFoundException`，异常处理器只识别 `ArgumentException`/`InvalidOperationException`/`KeyNotFoundException`，最终返回 500 而不是 404。
- `VerifyAsync` 每次请求都读取并 SHA-256 校验所有归档文件；归档变大后 `/api/archive/bars` 的延迟会线性增长。

**建议**：把 catalog 不存在映射为 404；校验结果按文件大小/修改时间缓存，或只校验本次请求的分区。

### P2-4 派生重建 I/O 放大

**位置**：[MinuteBarWriter.cs:171-180](../../../src/Server/MarketData/TradingStudio.MarketData.Storage/MinuteBarWriter.cs#L171-L180)

每次分钟线 flush 都按品种读取约 2 天分钟线，并重算全部分辨率（3m/5m/15m/30m/1h/Day）。品种多、盘中频繁 flush 时，DuckDB 读写会被显著放大。

**建议**：只重算受影响的交易日/会话，或增量更新最后一个 bucket。

### P2-5 部署脚本的服务账户与凭据读取

**位置**：[install-service.ps1:23-29](../../../src/Ops/MarketData/deploy/install-service.ps1#L23-L29)

`sc.exe create` 没有指定 `obj=`，服务默认以 LocalSystem 运行。README 又建议通过环境变量提供 CTP 凭据；LocalSystem 读取的是机器级环境变量，管理员用户下设置的“用户级”变量不会生效。

**建议**：显式指定低权限服务账户，或明确要求设置机器级环境变量并在文档中给出验证命令。

---

## 7. 做得好的地方

- `TradingStudio.MarketData.Architecture.Tests` 强制 neutral 项目不引用 `QuantConnect`、`FtdcNet`、`CTP`，Worker 不直接使用 `ThostFtdc*` 类型。
- Raw 事件、分钟线、派生线都带 schema version、revision、quality、gap，具备可审计性。
- DuckDB 写入使用事务和 Appender；分钟线/派生线使用 `ON CONFLICT` upsert。
- Parquet catalog 记录 row count、byte count、SHA-256、writer/source/schema version，`VerifyAsync` 可全量校验。
- `CtpSettings.ToString()` 对 UserId/AppId 脱敏，Password/AuthCode 直接 `[REDACTED]`；仓库内没有凭据。
- Raw 和 Bar writer 的队列容量预检、批次刷盘、停机 drain 逻辑是正确的（问题只出在两个未做预检的 DropWrite channel 上）。

---

## 8. 建议修复计划

| 阶段 | 内容 | 目标 | 相对工作量 |
| --- | --- | --- | --- |
| 阶段 1 | P0-1 ~ P0-4 | 让 Worker 能安全重启、重连、启动恢复 | M |
| 阶段 2 | P1-4、P1-5、P1-8、P1-9、P1-10 | 消除有效 tick 丢失和错误合约订阅 | M |
| 阶段 3 | P1-1、P1-2、P1-3 | 修正派生 K 线和归档的数据正确性 | L |
| 阶段 4 | P1-6、P1-7 | 决定 API/Worker 的进程与数据边界 | L（架构决策） |
| 阶段 5 | P2-1 ~ P2-5 | 资源、健康语义、性能和部署加固 | S-M |

**建议先做阶段 1**，因为当前状态下一次夜盘都跑不完整，后续数据正确性修复也无法在真实运行中验证。

---

## 9. 测试覆盖缺口

现有 73 个测试全部通过，但缺少以下失败模式：

1. 跨 normalizer 生命周期的 Raw 写入（重启 / 断线重连）——对应 P0-2。
2. Session 先 yield 一条 event 再结束——对应 P0-3。
3. 带秒/毫秒的 recovery start——对应 P0-1。
4. 连续两次派生 flush，验证 bucket 不重叠——对应 P1-1。
5. 完整交易日 vs 半日窗口的 Day 完整性——对应 P1-2。
6. 周五夜盘 + 周一日盘的归档分区——对应 P1-3。
7. API 与真实 DuckDB/Worker 的集成测试——对应 P1-6。
8. 真实 publisher 下的 SSE/gRPC 流测试——对应 P1-7。
9. TD 返回业务错误时的重试/缓存兜底——对应 P1-8。
10. CZCE 多月份缓存回退的唯一性——对应 P1-9。
11. 长时间运行的聚合器内存上界——对应 P2-1。

---

## 10. 审核方法与验证边界

**已执行**

- 全量阅读 `src/Server/MarketData`、`src/Tests/Server/MarketData`、部署脚本、配置和 README。
- 执行 `dotnet test TradingStudio.sln --configuration Release`，结果 73 passed / 0 failed。
- 实测 `BoundedChannelFullMode.DropWrite` 的 `TryWrite` 返回值与丢弃行为（.NET SDK 11.0.100 / 运行时 11.0.0）。
- 逐条核对子代理审核结果与源码，剔除/修正了不准确的描述。

**未覆盖**

- 未连接真实 CTP/SimNow 前置做在线验证；P0-4、P1-4 的交易时段结论基于 CTP 公开规则和代码静态分析。
- 未做长时间稳定性、压力和故障注入测试；P2-1 的内存增长为静态推断，未实测 RSS 曲线。
- DuckDB 多进程文件锁行为基于 DuckDB 已知限制和现有代码路径分析，未在本机启动两个进程复现。

---

## 附录：复现命令

```powershell
# 全量构建与测试
dotnet test TradingStudio.sln --configuration Release

# 单独运行 CTP/聚合相关测试
dotnet test src\Tests\Server\MarketData\TradingStudio.MarketData.Ctp.Tests\TradingStudio.MarketData.Ctp.Tests.csproj `
  --configuration Release

# DropWrite 行为验证（.NET 10+）
# 创建控制台项目后运行：
dotnet run --configuration Release
```

DropWrite 验证代码：

```csharp
using System.Threading.Channels;

var channel = Channel.CreateBounded<int>(new BoundedChannelOptions(2)
{
    FullMode = BoundedChannelFullMode.DropWrite,
    SingleReader = true,
    SingleWriter = false
});

Console.WriteLine($"write 1: {channel.Writer.TryWrite(1)}");
Console.WriteLine($"write 2: {channel.Writer.TryWrite(2)}");
Console.WriteLine($"write 3 (full): {channel.Writer.TryWrite(3)}");
Console.WriteLine($"write 4 (full): {channel.Writer.TryWrite(4)}");

while (channel.Reader.TryRead(out var value))
{
    Console.WriteLine($"read: {value}");
}
```

预期输出（空队列消费前）：

```text
write 1: True
write 2: True
write 3 (full): True
write 4 (full): True
read: 1
read: 2
```

---

## 11. 修复进展（2026-12-05）

### 11.1 回归结果

- `dotnet test TradingStudio.sln --configuration Release`：**149 passed / 0 failed**（Architecture 5、Parquet 4、DuckDB 14、Api 7、Ctp 119）。
- Worker 宿主冒烟测试：使用临时 DuckDB 路径和占位 CTP 配置启动 `TradingStudio.MarketData.Worker.exe`，Kestrel 正常监听 `127.0.0.1:5080`；`GET /api/schema` 返回 200，`GET /api/bars` 返回 200（与 Worker 共享同一 DuckDB），`GET /api/stream` 返回 200 `text/event-stream` 并保持连接。
- Worker 宿主集成测试：`WorkerHostSharesEventHubWithApiConsumer` 验证 Worker 进程内的 API 消费者与 Worker 使用同一个 `MarketEventHub` singleton。
- 性能门禁：`dotnet run --project src/Benchmarks/MarketData/TradingStudio.MarketData.Benchmarks --configuration Release` 退出码 0；minute-aggregation 约 671k ops/s、P99 3.9 µs，raw-writer P99 约 164 ms（在门禁范围内）。
- 新增回归测试覆盖：非整分钟恢复、跨 normalizer 生命周期的共享序列、checkpoint 不倒退、收到行情后断线重连、会话对齐的派生 bucket、Day 完整性、周一归档、产品交易时段、CZCE 月份匹配、Hub 丢包计数、归档 404、Worker 宿主共享 Hub、Serilog 中文文件日志、Observability DI、模块映射、TraceId/SpanId、日志文件分流、`[LoggerMessage]` EventId。
- 性能门禁：benchmark exit 0；minute-aggregation 659k ops/s、P99 3.4 µs；raw-writer P99 189 ms，均在门禁内。
- 日志热路径门禁（2026-12-05 复跑）：`logging-disabled` 14.3M ops/s、0 B/op；minute-aggregation P99 3.1 µs；raw-writer P99 140.8 ms；全部门禁通过。完整结果见 `docs/MarketData/observability/benchmarks.md`。
- 失败退出码：TD 登录超时后 Host 正常停止，Worker 进程退出码为 1，便于 Windows SCM/容器触发恢复；本地不可达前置 75 秒复测日志出现 `event=3207` 与明确中文原因。
- 全市场自动订阅（2026-12-05 18:30）：SimNow 7×24 全量查询 SHFE 238、DCE 232、CZCE 243、CFFEX 28、INE 63、GFEX 48，共 **852 个可交易期货**；4 个 MD 分片全部连接，`desiredSubscriptions=852`、`activeSubscriptions=852`，`/health` 健康、`reconnects=0`。7×24 测试快照时间不在交易时段，全部被归一化拒绝，因此 `Ticks=0`、`NO_TICKS`；真实 Tick 待 21:00 夜盘或下一交易时段用第一套环境验证。
- 接收监控新增 `subscriptions.desired/active`、`instruments.receiving/stale/missing`、`event.lag`、`events.received`、`bar.coverage`；`health.json` 同步增加对应字段。
- 每日质量报告：归档后生成 `quality/YYYYMMDD.json`，按 `ChinaFuturesSessions` 计算期望分钟、实际 bar、缺失、`has_gap`、部分质量与覆盖率；单元测试使用真实 SHFE session 验证。详见 `docs/MarketData/observability/universe.md`。
- 中文日志/监控冒烟：Worker 启动后实际生成 `marketdata-20261205.log`；`GET /metrics` 返回 Prometheus 指标（含 `marketdata_worker_healthy` 等中文 HELP）；`GET /health` 在未连接时返回 503 + 中文 JSON。
- SimNow 验证（2026-12-05）：10:27 第一套 `30001/30011` 处于非交易时段，MD 返回 4097、TD 60 秒未收到 `OnFrontConnected`，不是客户端逻辑故障。17:55 改用 7×24 `40001/40011`：MD/TD 登录成功、TD 结算确认成功、`rb2612` 订阅确认、`/health` 健康；但 7×24 返回的测试快照时间为 `20261203 18:0x`，不在交易时段，归一化拒绝 4 条，结果 `NO_TICKS`。真实 Tick 归一化待 21:00 夜盘或下一交易时段用第一套环境复测。详见 `docs/MarketData/observability/validation/simnow-validation-20261205-1027.md` 和 `simnow-validation-20261205-175904.md`。

### 11.2 修复清单

| ID | 状态 | 主要改动 | 验证 |
| --- | --- | --- | --- |
| P0-1 | 已修复 | 新增 `MarketTime.FloorToMinute`；恢复范围在 `WorkerRecoveryService`、`MinuteBarRebuilder`、`DerivedBarRebuilder` 内对齐到整分钟；Worker 恢复结束时间改为 `Now`，当前分钟交给 Hydrate | `RecoversWhenStartFallsInsideAMinute` |
| P0-2 | 已修复 | 新增共享 `MarketEventSequence`，Worker 用持久化 checkpoint 播种；checkpoint 读取改为 `MAX(checkpoint, MAX(raw sequence))`；写入成功后单调更新，不再回退 | `SharedSequenceContinuesAcrossNormalizerLifetimes`、`ReopenedCheckpointCoversAllRawSequences`、`CheckpointDoesNotRegressWhenSequenceRepeats` |
| P0-3 | 已修复 | 连接成功时重置 attempt，收到行情不再归零；退避使用 `Math.Max(1, attempt)`；重连状态由 `hasConnected` 决定，确保累计基线重置 | `ReconnectsAfterSessionDeliversEventAndEnds` |
| P0-4 | 已修复 | MD 登录/订阅增加超时；前置断开时 fault `_login` 和所有 pending 订阅 TCS；订阅错误且 `Param == IntPtr.Zero` 时 fault 全部 pending | 代码审查；无 native CTP 自动化测试 |
| P1-1 | 已修复 | 派生 bucket 按 session 起点对齐；同一 bucket 的缺分钟合并为一根 partial bar；按完整交易日重建，替换整日派生行 | `AlignsBucketsToSessionStartWhenRangeStartsMidSession`、`RebuildsWholeTradingDayFromStableSessionStart` |
| P1-2 | 已修复 | Day 线 Start/End 固定为交易日范围；完整性要求覆盖所有 session 且首末 bar 对齐 session 边界；不完整时 `HasGap=true`、`Quality=Partial` | `MarksDayCompleteOnlyWhenEverySessionIsCovered` |
| P1-3 | 已修复 | 归档范围按品种 `SessionCalendar.TryGetTradingDayRange` 计算；归档游标持久化到 `archive-state.txt`；支持停机后逐日补归档；跳过周末 | `ArchivesMondayIncludingFridayNightSession`、`PersistsArchivedThroughCursor` |
| P1-4 | 已修复 | 按品种维护夜盘结束时间（SHFE 01:00 组、INE BC 01:00、AU/AG/SC/LU 02:30）；补齐 CFFEX 09:30-11:30 / 13:00-15:00（国债 15:15）；DCE/CZCE/GFEX 无夜盘品种表 | `ResolvesProductSpecificSessions`、`ExcludesIneContainerFreightNightSession` |
| P1-5 | 已修复 | `FtdcMdSession` 和 `MarketEventHub` 改用 `BoundedChannelFullMode.Wait`，`TryWrite=false` 时正确计数；Hub 丢包不再让 Worker 失败（live 流为 best-effort，raw 持久化仍是事实源） | `ReportsDropsWhenSubscriberQueueIsFull`、`ReportsConsumerDrops` |
| P1-6 | 已修复 | Worker 进程内托管 API，共享同一个 `DuckDbRawMarketDataStore`；不再有第二个进程抢 DuckDB 文件锁 | Worker 冒烟：`/api/bars` 200 |
| P1-7 | 已修复 | Worker 进程内托管 API，`InProcessMarketDataConsumer` 与 `WorkerEventRouter` 共享同一个 `MarketEventHub` singleton | `WorkerHostSharesEventHubWithApiConsumer`；Worker 冒烟：`/api/schema`、`/api/stream` 200 |
| P1-8 | 已修复 | `QueryContractWithRetryAsync` 捕获 CTP 业务异常并重试，耗尽后走合约缓存兜底 | 代码审查；无 native CTP 自动化测试 |
| P1-9 | 已修复 | CZCE 匹配解析请求自身的 `YYMM/YMM`，按候选 expiry 消歧十年；缓存兜底要求唯一匹配 | `MatchesCzceContractOnlyForTheRequestedMonth` |
| P1-10 | 已修复 | 连续 100 条归一化失败使会话抛出 `InvalidDataException`，触发重连和累计基线/gap 重置；`rejectedSnapshots` 保留在健康文件中 | 代码审查；无 native CTP 自动化测试 |
| P2-1 | 已修复 | `MinuteBarAggregator` 的 `_completed` 保留最近 2 个交易日，超期裁剪 | 代码审查 |
| P2-2 | 已修复 | `MinuteBarWriter` 暴露 `LastWrittenBarStart`，健康文件使用真实最后一根写入的 bar 起点 | 代码审查 |
| P2-3 | 已修复 | 归档不存在时映射为 404；新增 `VerifyEntryAsync`，归档写入和 `/api/archive/bars` 只校验本次分区；全量 `VerifyAsync` 保留给维护/测试 | `MissingArchiveIsReportedAsNotFound`、归档测试 |
| P2-4 | 已缓解 | 派生重建从“每次 flush 读约 2 天并全分辨率重算”改为“按交易日重建”，窗口有界，但仍是每个交易日的周期性全量重算 | 测试覆盖正确性；benchmark 门禁通过 |
| P2-5 | 已更新文档 | 部署文档说明 Worker 内置 API、ASP.NET Core Runtime 要求、机器级环境变量/服务账户注意事项 | 文档审查 |

### 11.3 后续建议

1. **接入 SimNow 做端到端验证**：P0-4、P1-8、P1-10 依赖 native CTP 回调。2026-12-05 首次尝试因 SimNow 第一套环境在非交易时段关闭（MD 4097、TD 握手超时）未完成；已加入 TD 断开原因/超时 EventId 3207、前置环境提示和 `src/Ops/MarketData/validate/simnow-validate.ps1`，待在 7×24 环境窗口（40001/40011）或下一交易时段复测。
2. **定期全量归档校验**：请求路径已改为只校验目标分区；建议增加一个离线/定时任务定期运行 `ParquetArchive.VerifyAsync`，并把结果写入健康文件或指标，避免归档损坏长期不可见。
3. **独立 API 的定位**：Worker 已内置 API。若仍需独立 API，应明确它只读离线数据库/归档，或引入单独的只读副本/查询服务，不能与 Worker 同时打开同一个 DuckDB。
4. **长稳与性能**：重跑 benchmarks，重点观察 50+ 品种、连续多日运行时的 RSS、派生重建耗时和 DuckDB 队列深度。
5. **节假日日历**：已加入 `TradingCalendar` 和 2026 年显式交易日/夜盘关闭日，`SessionCalendar` 支持节假日、长假和节前夜盘关闭；2027 年日历需在 2026 年底前补充。`symbols.json` 尚未成为运行时品种目录，代码仍有硬编码品种表。

---

## 12. 日志跟踪与系统监控（2026-12-05 新增）

### 12.1 技术栈

- **Microsoft.Extensions.Logging（MEL）**：业务代码统一依赖 `ILogger<T>`，不直接依赖 Serilog。
- **Serilog**：日志实现，使用 Async + Console + 分流 File sink；按天滚动、保留天数、中文级别、结构化属性、Application/Module/TraceId 关联。
- **OpenTelemetry**：指标和链路；Prometheus `/metrics`、可选 OTLP 导出、ASP.NET Core/HttpClient/Runtime 自动仪表化、自定义 `MarketData` 指标和 `ActivitySource`。
- Worker 与内置 API 共用同一进程的日志和 OTel 管道；独立 `TradingStudio.MarketData.Api.exe` 也有自己的管道。

### 12.2 Serilog 配置

```json
"Serilog": {
  "Path": "logs",
  "RetentionDays": 14,
  "FileSizeLimitBytes": 104857600,
  "MinimumLevel": {
    "Default": "Information",
    "Override": {
      "Microsoft": "Warning",
      "System": "Warning",
      "Microsoft.Hosting.Lifetime": "Warning"
    }
  },
  "Properties": {
    "Application": "TradingStudio.MarketData.Worker",
    "Environment": "Production"
  }
},
"Observability": {
  "Enabled": true,
  "Environment": "Production",
  "OtlpEndpoint": ""
}
```

- `Serilog:Path` 为相对路径时按程序目录解析。
- 日志按模块分流：
  - `logs/marketdata/marketdata-yyyyMMdd.log`：MarketData Information+
  - `logs/ctp/ctp-yyyyMMdd.log`：CTP 模块（当前预留）
  - `logs/system/system-yyyyMMdd.log`：Warning+
  - `logs/system/system-error-yyyyMMdd.log`：Error+
- `MinimumLevel` 使用 `Default/Override` 对象结构；`Microsoft`、`System`、`Microsoft.Hosting.Lifetime` 默认压到 `Warning`。
- `Properties` 注入 `Application`、`Environment`；`Module` 由 `ModuleEnricher` 按 `SourceContext` 计算。
- 关键事件使用 Source Generated `[LoggerMessage]`，EventId 使用 MarketData
  3000-3999 区间；`EventIdEnricher` 输出 `event=3301` 形式。
- 输出模板包含中文级别、应用/模块、EventId 和 TraceId/SpanId：

```text
2026-12-05 10:08:05.754 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event=3201 trace=b26598f5... span=83af18e0... TradingStudio.MarketData.Worker.MarketDataWorker: 行情分片 0 已连接（第 1 次连接）。
```

- 有活动 Span 时自动带 `TraceId`/`SpanId`；没有活动 Span 时留空。
- 日志通过 `WriteTo.Async` 写入，`blockWhenFull: false`，不阻塞 CTP 回调线程。
- 日志不包含密码、AuthCode；`CtpSettings.ToString()` 已脱敏。

### 12.3 指标与链路

**Prometheus 端点**：`GET /metrics`（Worker 内置 API 和独立 API 都提供）。

| 指标 | 类型 | 含义 |
| --- | --- | --- |
| `marketdata_ticks_received_total` | Counter | 接收的 Tick（Trade）数（tag: `shard`） |
| `marketdata_ticks_rejected_total` | Counter | 拒绝的行情快照数（tag: `shard`） |
| `marketdata_reconnects_total` | Counter | 分片重连次数（tag: `shard`） |
| `marketdata_raw_written_total` | Counter | Raw 事件写入数 |
| `marketdata_raw_dropped_total` | Counter | Raw 队列丢弃数 |
| `marketdata_bars_written_total` | Counter | 分钟线写入数 |
| `marketdata_bars_dropped_total` | Counter | 分钟线队列丢弃数 |
| `marketdata_archive_duration` | Histogram | 单交易日归档耗时（秒，tag: `trading.day`） |
| `marketdata_raw_queue_depth` / `marketdata_bars_queue_depth` | Gauge | 写入队列深度 |
| `marketdata_raw_queue_capacity` / `marketdata_bars_queue_capacity` | Gauge | 队列容量 |
| `marketdata_last_tick_age` | Gauge | 最后一条行情距今秒数，-1 表示尚未收到 |
| `marketdata_worker_healthy` | Gauge | 1=健康，0=异常 |
| `marketdata_in_session` | Gauge | 1=处于交易时段 |
| `marketdata_shards_expected` / `marketdata_shards_connected` | Gauge | 期望/已连接分片数 |
| `marketdata_checkpoint` | Gauge | Raw 持久化 checkpoint |

> OTel instrument 名不带 `_total`，上表是 Prometheus 导出后的名称；
> Counter 由 exporter 自动追加 `_total`。同时自动采集 ASP.NET Core、
> HttpClient、.NET Runtime 的指标。

**链路**：自定义 `ActivitySource` 名称 `TradingStudio.MarketData.Worker`，包含：

- `td-discovery`：TD 登录与合约发现
- `startup-recovery`：启动恢复
- `shard-start`：行情分片启动
- `archive-day`：单交易日归档

ASP.NET Core 请求和 HttpClient 调用自动生成 Span。

**OTLP**：配置 `Observability:OtlpEndpoint`（例如 `http://127.0.0.1:4317`）后，指标和链路通过 gRPC OTLP 导出到 Collector；为空时只暴露 Prometheus `/metrics`。

**健康检查**：

- Worker `GET /health`：健康返回 200 + `{"status":"健康"}`，异常返回 503 + `{"status":"异常"}`。
- 独立 API `GET /health`：返回 200。
- Worker 仍写 `health/worker.json`，供文件级监控使用。

### 12.4 发布后排查建议

1. 先看 `logs/system/system-error-<日期>.log` 的 `[严重]`、`[错误]`，再看 `logs/system/system-<日期>.log` 的 `[警告]`；行情运行日志在 `logs/marketdata/marketdata-<日期>.log`。
2. 看 `GET /health` 是否 503；再看 `marketdata_worker_healthy`、`marketdata_last_tick_age`、`marketdata_raw_queue_depth`。
3. 搜索日志 `"行情采集服务启动"` 确认启动参数；搜索 `"订阅计划"` 确认实际订阅的 CTP 合约和到期日。
4. 搜索 `"已断开"`、`"正在重连"`、`"拒绝行情快照"` 判断连接/数据质量问题。
5. 搜索 `"交易时段内已"` 判断是否有连接但无行情。
6. 搜索 `"归档"` 确认归档游标；搜索 `"队列已排空"` 确认停机是否丢数据。
7. 有 OTel Collector 时，按 `service.name=TradingStudio.MarketData.Worker`、`deployment.environment` 过滤指标和链路。

### 12.5 已知限制

- CTP 库自身返回的错误码/错误消息通常是英文，日志会在中文上下文中原样附带，便于对照 CTP 文档。
- Prometheus ASP.NET Core exporter 目前使用 `1.21.0-beta.1`；如生产环境对 beta 包敏感，可只启用 OTLP，或等待稳定版。
- Serilog Async sink 在队列满时丢弃日志；Serilog SelfLog 输出到 `stderr`。
- 指标 tag 只使用 `shard`，避免 instrument 维度导致高基数；如需按合约监控，建议在 Collector 侧做聚合。
- `Observability:Enabled=false` 时不启动 OTel 管道，但 `MarketDataMetrics` 仍注册，业务代码无需分支。
