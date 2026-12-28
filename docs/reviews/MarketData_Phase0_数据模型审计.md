# MarketData 专项整改 Phase 0 — T0-04 数据模型审计

- 审计日期：2026-12-28
- 代码基线：`feature/marketdata-reliability-v1`（`main @ 7b50906` + 未提交运维脚本修复）
- 审计方式：契约/代码静态审计 + 2026-12-28 真实验证库（只读查询）+ 现有归一化/K 线/重建测试对照
- 未修改任何业务数据或历史数据

## 1. 模型清单

| 模型 | 定义位置 | 关键字段 | 用途 |
| --- | --- | --- | --- |
| `MarketEventHeader` | `Abstractions/Events/MarketEventHeader.cs` | Instrument, ExchangeTime, ReceiveTime, Sequence, Kind, Source, Quality | 事件元数据 |
| `MarketDataEnvelope` | `Abstractions/Events/MarketDataEnvelope.cs` | Header + Trade/Quote/Depth/State（四选一） | 归一化事件 |
| `TradeEvent` | `Abstractions/Events/TradeEvent.cs` | Price, Quantity, CumulativeVolume, CumulativeTurnover, Direction | 成交 |
| `QuoteEvent` | `Abstractions/Events/QuoteEvent.cs` | BidPrice, BidSize, AskPrice, AskSize | 一档盘口 |
| `DepthEvent` | `Abstractions/Events/DepthEvent.cs` | Side, Level, Price, Size, Operation | 2–5 档盘口增量 |
| `InstrumentStateEvent` | `Abstractions/Events/InstrumentStateEvent.cs` | OpenInterest, PreviousSettlement, UpperLimit, LowerLimit, TradingStatus | 合约状态 |
| `RawMarketDataRecord` | `Abstractions/Storage/RawMarketDataRecord.cs` | Event, SchemaVersion, WriterVersion, SourceAdapterVersion | Raw 存储封装 |
| `MarketBar` | `Abstractions/Bars/MarketBar.cs` | Resolution, TradingDay, SessionId, Start, End, OHLC, Volume, QuoteVolume, TradeCount, OI, Settlement, IsComplete, IsRegularSession, HasGap, Revision, Quality, SchemaVersion | 分钟/派生 K 线 |
| `DataQuality` | `Abstractions/Quality/DataQuality.cs` | None/Complete/Partial/Recovered/Corrected（Flags） | 事件/K 线质量 |
| `TickQualityFlags` | `Abstractions/Quality/TickQualityFlags.cs` | Auction…InvalidBusinessDate + SourcePartial/Recovered/Corrected（16 位） | 统一数据湖 Tick 质量位 |
| `DataGap` | `Abstractions/Quality/DataGap.cs` | Instrument, Start, End, Reason, IsResolved | **全仓未使用** |
| `HistoricalTickRow` | `Archive.Parquet/HistoricalTickRow.cs` | 46 列快照（五档、成交量额、持仓、结算、买卖停板、时间、质量位、SchemaVersion=1） | 数据湖 Tick 行 |
| SQL Raw 表 | `DuckDbRawMarketDataStore.cs:56-103` | `market_raw_events` PK `(instrument_id,event_sequence,event_kind)`，payload JSON | Worker 原始事件 |
| SQL 分钟线表 | `DuckDbRawMarketDataStore.cs:87-103` 等 | `market_bars_1m` PK `(instrument_id,start_time)` | 分钟 K 线 |
| SQL 派生线表 | 同上 | `market_bars_derived` PK `(instrument_id,resolution,start_time)` | 派生 K 线 |

## 2. 逐项审计结果

### 2.1 事件唯一性

**当前规则**
- 序号由全局 `MarketEventSequence` 分配（`MarketDataWorker.cs:116` 所有分片共享同一实例），每个**快照**调用一次 `Next()`（`CtpMarketEventNormalizer.cs:99`），同一快照的 Trade/Quote/Depth/State 复用同一序号（`:100-103`）。
- Raw SQL 主键为 `(instrument_id, event_sequence, event_kind)`（`DuckDbRawMarketDataStore.cs:70`）；分钟线重建去重键为 `(Instrument, Sequence, Kind)`（`MinuteBarRebuilder.cs:61-68` 附近）；Parquet 归档按 `(ExchangeTime, Sequence, Kind)` 排序；数据湖 `LiveTickArchiver` 按 `Sequence` 聚合为一个快照。

**发现（P0，D-01）**：多档 Depth 事件缺少唯一标识。
- `CtpMarketEventNormalizer.AddDepth` 对 Bid/Ask 的 2–5 档（共最多 8 个非零档位）逐档生成 `DepthEvent`，**所有 Depth 事件共享同一个 `Sequence` 和 `Kind=Depth`**（`CtpMarketEventNormalizer.cs:160-215`）。
- 因此 `(instrument_id, event_sequence, event_kind)` 不能唯一标识 Depth 事件；一旦 CTP 提供非零 2–5 档，`WriteRawBatchAsync` 的 Appender 将写入重复主键（预期抛异常/写失败），Raw 链路会中断。
- 旁证：`MinuteBarRebuilder` 按 `(Instrument, Sequence, Kind)` 去重（`MinuteBarRebuilder.cs:61-68`），重建时也会把同一快照的多个 Depth 事件合并成 1 个；`ParquetRawEventRow` 无主键，但排序键 `(ExchangeTime, Sequence, Kind)` 对多个 Depth 相同，顺序依赖稳定排序输入。
- **实测确认当前未触发**：对 `20261228-day/data/market.duckdb` 只读查询：`Trade=7,248,018`、`Quote=7,248,018`、`InstrumentState=7,248,018`、**`Depth=0`**，总事件 21,744,054；说明 SimNow 2026-12-28 报文的 2–5 档均为 0，未生成 Depth 事件，因此该缺陷是“潜在但确定存在”的 P0，启用五档源数据前必须修复。
- 相关测试：`CtpMarketEventNormalizerTests.EmitsDepthEventsForFiveLevels`（`:39` 起）验证会生成 8 个 Depth 事件，但**没有**测试验证这些事件 `(Sequence, Kind)` 是否唯一或能否写入 DuckDB Raw 表。本审计未向生产/历史数据写入任何测试数据；复现可在 Phase 1 用临时 DuckDB 增加单测确认。

**重复事件识别**
- 同一会话内：归一化器按合约维护 `_lastExchangeTimes`，仅当 `exchangeTime < previous` 时拒绝；相同时间戳的重复快照允许进入，并分配新 sequence → Raw 中会保存重复快照（无事件内容哈希去重）。
- 重连后：新会话新建 `CtpMarketEventNormalizer`，`_lastExchangeTimes` 清空；重连前的同一快照可能再次被接收并写入新 sequence（Raw 重复）；`MarketDataWorker` 在 `Reconnecting` 状态时对所有分片合约调用 `router.ResetCumulativeBaseline`（`:382-395`），K 线累计量基线清零并标记缺口，因此 K 线层不会重复累计成交量，但 Raw 重复仍存在。
- `MarketDataEnvelope`/`MarketEventHeader` 没有 `EventId`/`CorrelationId`/`CausationId` 等全局唯一事件 ID；唯一性完全依赖 `(Instrument, Sequence, Kind)`（且受 D-01 影响）。

### 2.2 时间语义

- **ExchangeTime**：由 CTP `ActionDay`（自然日）+ `UpdateTime`(HH:mm:ss) + `UpdateMillisec` 拼装为 `+08:00` 的 `DateTimeOffset`（`CtpMarketEventNormalizer.cs:271-299`）；拒绝非法日期/时间/毫秒。
- **ReceiveTime**：`CtpTickSnapshot.ReceivedTime = DateTimeOffset.UtcNow`，在 CTP 回调线程赋值（`FtdcMdSession.cs:578`）；与 ExchangeTime 的时区语义不同，持久化到 DuckDB/Parquet 时统一转为 UTC；`LiveTickArchiver` 输出 `ExchangeTimeUtc`/`ReceiveTimeUtc`，`businessDate` 由 ExchangeTime 转 +08 后取日期（`LiveTickArchiver.cs:227-231`）。
- **Sequence**：跨分片共享 `MarketEventSequence`，启动时以 checkpoint 初始化（`MarketDataWorker.cs:116`）；重启后从 checkpoint+1 继续。**不是全序事件序号**（同一快照多事件同号、多事件类型同号），仅保证每个快照递增。
- **乱序判定**：严格按 `ExchangeTime` 与上一交易所时间比较（`<` 拒绝）；同一毫秒/同一时间戳的多个快照允许（`CtpMarketEventNormalizer.cs:88-96`）。
- **边界**：交易时段为 `[start, end)`（`SessionCalendar.TryResolve`）；`OutOfSession` 快照被归一化拒绝并在 `CtpMarketDataSession.ReadAsync` 静默 `continue`（`:137-143`）。2026-12-28 真实 Raw 数据最小 exchange_time 为 `09:00:00.500 +08:00`，最大 `15:14:59.500 +08:00`，未见 08:55–09:00 集合竞价/盘前快照。**风险/待确认（P2）**：集合竞价（08:55–09:00、20:55–21:00）及收盘边界行情会被排除；是否符合研究/回测预期需确认。
- **Clock**：Worker 使用本机 UTC/本地时间；没有可注入 `TimeProvider`（`MarketDataApiExtensions` 注册了 `TimeProvider.System` 但 Worker 核心逻辑直接调用 `DateTimeOffset.UtcNow/Now`），测试中需要真实等待/注入局限。

### 2.3 序列生成规则

- `MarketEventSequence.Next()` 为 `Interlocked.Increment`（`Core/MarketEventSequence.cs:21`）。
- 一个快照一个序号（D-01 已说明）；`CtpNormalizationRejection` 拒绝的快照不消耗序号；`OutOfSession` 不计数。
- Checkpoint 取批内 `max(sequence)`（`DuckDbRawMarketDataStore.cs:187-191`），结合多事件同序号/多分片交错，存在非连续持久化问题（详见并发报告 F-CON-02）。
- 原始 Parquet 归档排序键为 `ExchangeTime → Sequence → Kind`（`ParquetArchive.cs:68-72`）；重放 SQL 排序为 `exchange_time, event_sequence, CASE event_kind`（`DuckDbRawMarketDataStore.cs:218-227`）；两者对同序号多 Depth 的排序不稳定/去重不同。

### 2.4 成交量增量计算规则

`MinuteBarAggregator.InstrumentState`（`MinuteBarAggregator.cs`）：
- `TradeEvent.Quantity` 在归一化时恒为 `0`（`CtpMarketEventNormalizer.cs:128-136`），成交量依赖 `CumulativeVolume` 差分；`CumulativeTurnover` 差分写入 `WorkingBar.QuoteVolume`（字段名为 quote_volume，实际语义是成交额增量，`WorkingBar.Apply` 第 472 行）。`TradeDirection` 恒为 `Unknown`。
- `CalculateCumulativeDelta`（`:325-380`）：
  - 首次观测（`previous == null`）：把当前累计值设为基线，返回增量 **0**；
  - `cumulative < previous`（重置/跨日/重连）：重置基线为当前值，返回增量 **0**，并置 `reset=true` → bar `HasGap=true`；
  - 正常：返回差值并更新基线。
- 启动恢复 `WorkerRecoveryService.HydrateAsync` 会从最近 2 天 Raw 中取最后一条 Trade/State 作为累计量基线（`:121-156`），以减少重启后首笔成交量为 0 的损失；重连时 `ResetCumulativeBaseline` 清空基线并把当前活跃 bar `MarkGap`（`:148-153`），因此断线期间成交量无法精确补齐，只能靠 `HasGap` 标记。
- 迟到修订（`:203-220`）：`lateBar.Apply(..., volume: 0, turnover: 0, ...)` 明确传入 0，`TradeCount++`；即迟到的成交只修正价格 OHLC 与 TradeCount，**不增加 Volume/QuoteVolume**。
- `WorkingBar.ToMarketBar` 第 527 行：`HasGap || Revision > 0 ? DataQuality.Corrected : DataQuality.Complete`；`HasGap` 同时被用于“重连缺口”和“派生不完整”等语义，Quality 与 HasGap 语义重叠。

### 2.5 交易日归属与夜盘规则

- `ChinaFuturesSessions`（`Core/ChinaFuturesSessions.cs`）定义品种夜盘结束时间：
  - SHFE：AU/AG 至 02:30；AD/AL/AO/CU/NI/PB/SN/SS/ZN 至 01:00；其余至 23:00；
  - INE：SC 至 02:30，BC 至 01:00，LU/NR 至 23:00，其余无夜盘；
  - DCE：BB/FB/JD/LH/RR 无夜盘，其余至 23:00；
  - CZCE：AP/CJ/JR/LR/PK/PM/RI/RS/SF/SM/UR/WH 无夜盘，其余至 23:00；
  - GFEX：LC/PS/SI 至 23:00，其余无夜盘；
  - 日盘：商品 09:00–10:15、10:30–11:30、13:30–15:00；CFFEX 09:30–11:30、13:00–15:00（T/TF/TL/TS 至 15:15）。
- 交易日归属（`SessionCalendar.GetTradingDay`，`:194-222`）：日盘（非跨午夜且开始时间 < 18:00）归属当日；夜盘（≥18:00 或跨午夜）通过 `ITradingCalendar.NextTradingDay(startDate)` 归属下一交易日；无交易历年历时使用 `NextBusinessDay`（仅跳周末）。
- 夜盘范围（`TryGetTradingDayRangeWithCalendar`，`:123-186`）：夜盘属于下一交易日，范围从前一交易日 21:00 到下一交易日（跨午夜则次日凌晨结束）；若 `IsNightSessionClosed(previousTradingDay)` 为真则跳过夜盘。
- 校验：归一化器要求快照 `TradingDay` 等于 `SessionMatch.TradingDay`（`CtpMarketEventNormalizer.cs:73-86`），不匹配即拒绝。
- 交易日历由 `TradingCalendarLoader` 加载 `data/calendars/*.json`（2026/2027 文件），`TradingCalendar` 对超出覆盖范围抛 `InvalidOperationException`；`TradingCalendarLoader` 在目录不存在/无有效文件时返回 null（仅 AutoDiscover 时 Worker 会抛异常终止，否则退回跳周末的兼容模式）。日历文件存在但未覆盖的日期在运行期可能抛异常（调度脚本已在 Phase 0 之外修正覆盖检查；Worker 运行期遇到跨年需确认）。
- 夜盘/日盘切换：`ResetCumulativeBaseline` 仅在重连时调用，跨交易日/跨交易时段没有额外基线重置；累计成交量在日盘切换到夜盘时 CTP 会从 0 重新计数（`cumulative < previous` 分支处理为 reset+gap），但这段“首笔增量=0”的缺口会标记 `HasGap`，可能造成每个交易日夜盘首分钟被标记缺口（需真实跨日数据验证，当前审计未覆盖）。

### 2.6 数据版本管理

- `Core.SchemaVersion.Current = 1`（`SchemaVersion.cs`）；`ParquetArchive.ArchiveSchemaVersion = 1`；`HistoricalTickParquetStore.CurrentSchemaVersion = 1`；`MarketDataSchemaInfo` 暴露 CoreVersion/ArchiveVersion（`InProcessMarketDataConsumer.GetSchemaAsync` 返回 1/1）。
- Raw Record 携带 `SchemaVersion`、`WriterVersion`、`SourceAdapterVersion`；Parquet 文件带 `market_data.schema_version`/`writer_version` 自定义 metadata；数据湖 Parquet 另带 source/exchange/trading_day metadata。
- 无版本迁移/兼容性测试、无旧版本读取策略、无 Schema 升级脚本；`TickQualityFlags` 与 `DataQuality` 是两套并存的质量位定义（前者用于数据湖 Tick，后者用于实时事件/K 线），映射只存在于 `LiveTickArchiver` 的 `SourcePartial/Recovered/Corrected` 三处（`LiveTickArchiver.cs:155-175`）。
- `DataGap` 模型未使用（无写入/查询路径），无法从系统中查询某合约/时间段的历史缺口记录；现有缺口仅体现在分钟线 `HasGap`/`Quality` 与质量报告 `BarsGap`。

## 3. 真实数据核对（2026-12-28 日盘验证库，只读）

| 项 | 值 |
| --- | --- |
| 快照数 | 7,248,018（Trade/Quote/InstrumentState 各 7,248,018，Depth 0） |
| 事件总数 | 21,744,054 |
| 最小/最大 ExchangeTime | 2026-12-28 09:00:00.500 +08:00 / 15:14:59.500 +08:00 |
| 分钟线行数 | 163,639（trading_day=20261228） |
| HasGap=true 分钟线 | 2,707 |
| 派生 K 线行数 | **0**（本次验证配置 `LiveDerivedRebuild=false`，见 `worker-console-084556.log`） |
| 事件唯一性 | `(instrument_id,event_sequence,event_kind)` 在 Depth=0 下成立；Depth 非零时预计冲突 |

## 4. 发现汇总

| ID | 发现 | 严重度 | 证据 |
| --- | --- | --- | --- |
| D-01 | 同一快照多个 Depth 事件共享 `(Sequence, Kind)`，与 Raw PK 和重建去重冲突 | P0（潜在，当前模拟源 Depth=0 未触发） | `CtpMarketEventNormalizer.cs:99-103,160-215`；`DuckDbRawMarketDataStore.cs:70`；`MinuteBarRebuilder.cs:61-68`；真实库只读查询 |
| D-02 | Checkpoint 取批内最大 sequence，非连续持久化语义（与 F-CON-02 同一问题） | P0 | `DuckDbRawMarketDataStore.cs:187-191,768-786` |
| D-03 | 实时路径拒绝所有乱序/迟到行情，迟到修订在实时链路不可达；迟到修订 volume=0 | P1 | `CtpMarketEventNormalizer.cs:88-96`；`MinuteBarAggregator.cs:203-220` |
| D-04 | 缺少 `EventId/CorrelationId` 等全局事件标识；重复事件依赖外部内容缺失 | P1（与 V1.0 附录 F.5 对齐项一致） | `Abstractions/Events/MarketEventHeader.cs`；`DuckDbRawMarketDataStore.cs:70` |
| D-05 | `TradeEvent.Quantity` 恒 0、Direction 恒 Unknown、`QuoteVolume` 语义实为成交额增量 | P2 | `CtpMarketEventNormalizer.cs:128-136`；`MinuteBarAggregator.cs:472` |
| D-06 | `DataGap` 未使用，无法查询缺口记录；`DataQuality` 与 `HasGap` 语义重叠 | P1 | `Abstractions/Quality/DataGap.cs`；`MinuteBarAggregator.cs:527` |
| D-07 | 交易时段外（含集合竞价/盘前）快照静默丢弃；跨日夜盘首分钟累计量重置可能标缺口 | P2（需业务确认） | `CtpMarketDataSession.cs:137-143`；`SessionCalendar.cs:194-222`；真实库时间范围 |
| D-08 | 无 Schema 迁移/版本兼容测试；两套质量位并存 | P2 | `SchemaVersion.cs`；`ParquetArchive.cs:13`；`HistoricalTickParquetStore.cs:12` |

## 5. 建议

1. **D-01/D-02** 需在 Phase 1 第一时间以失败用例固定：多档 Depth 唯一键（建议事件级复合键含 `Side/Level` 或事件独立 EventId）、快照级事务/连续 checkpoint。
2. **D-03/D-06** 在 Phase 2 MD-05/MD-06 处理：迟到行情规则、缺口实体 `DataGap`、K 线修订与质量语义统一。
3. **D-07** 与业务确认是否需要采集集合竞价与盘前快照；若需要，调整交易时段定义与测试。
4. **D-04** 与 V1.0 附录 F.5 的 EventId/CorrelationId 设计对齐，避免仅改 MarketData 局部字段导致跨模块不兼容。
