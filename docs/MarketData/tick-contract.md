# 统一 Tick 数据契约

- 状态：生效
- 日期：2026-12-20
- 适用范围：`source=jinshuyuan` 历史导入、`source=live` 实时归档、数据湖查询与回测读取
- 相关文档：[MarketData 模块说明](README.md)、[金数源历史 Tick 导入方案](plans/JINSHUYUAN_TICK_IMPORT_PLAN.md)、[Tick 数据湖统一与 2020–2026 回补：验证报告与改进计划](plans/TICK_LAKE_UNIFICATION_PLAN.md)、[统一行情 API 与 Web/WPF/CLI 接入](api/unified-market-data-api.md)

本契约解决验证报告中的 P1 问题：**实时与历史使用同一合约身份、同一字段语义、同一唯一键约定**。物理 Parquet schema 未增删列，因此 `SchemaVersion` 保持为 1，既有 2026 H1/2024/2025 金数源分区无需重写；`source=live` 既有 16 个分区已通过迁移命令归一化。

## 1. 存储与物理 Schema

- 分区路径：`ticks/source={source}/exchange={exchange}/trading_day={yyyy-MM-dd}/ticks.parquet`
- 行模型：`HistoricalTickRow`（46 列，`decimal128(28,8)`、`timestamp[ms, tz=UTC]`、Zstd 压缩），历史导入与实时归档共用。
- 元数据：`market_data.schema_version=1`、`market_data.writer_version=market-data-lake-1`、`market_data.source`、`market_data.exchange`、`market_data.trading_day`。
- 覆盖率清单：`catalog/coverage.json`，读改写由 `catalog/coverage.json.lock` 跨进程互斥（60 秒超时），临时文件带进程与随机后缀并原子重命名。

## 2. 合约身份（InstrumentId）

`InstrumentId` 由 `InstrumentIdFactory.Create(InstrumentKey)` 计算，哈希输入为：

```text
Market | Exchange | Product | Symbol | SecurityType | Currency | CanonicalExpiry
```

- `Market="CN"`、`SecurityType=Future(1)`、`Currency="CNY"`。
- `CanonicalExpiry` **从规范化后的 `Symbol` 解析**：跳过开头的字母前缀，取之后连续 4 位数字作为 `YYMM`，固定取合约月 15 日；例如 `RB2701 → 2027-01-15`、`MA2701 → 2027-01-15`。
- `Symbol` 无法解析出 4 位年月时才回退使用 `InstrumentKey.Expiry`。
- **交易所实际到期日不参与身份计算**：实时 CTP 给出的 `ExpireDate`（如 `CJ2701` 为 2027-01-14）只作为元数据，不改变 `InstrumentId`。
- `Symbol` 统一大写；CZCE 3 位合约代码按合约到期年月规范化为 4 位（`MA701 → MA2701`）；原始代码保留在 `SourceSymbol`。

兼容性：

- 既有金数源历史分区全部符合该规则（抽样 2988 个 `(Exchange, Product, Symbol)` 与既有 `InstrumentId` 0 差异），无需重写。
- 实时归档从本契约起使用相同规则；既有 live 分区通过 `migrate-tick-contract` 重写为新 `InstrumentId`。

## 3. 字段语义

### 3.1 时间

| 字段 | 约定 |
| --- | --- |
| `TradingDay` | 交易日（夜盘归属下一交易日），分区、回测主键；`yyyy-MM-dd` |
| `BusinessDate` | 业务日历日期（夜盘 21:00–23:59 为前一自然日）；与 `ExchangeTimeUtc+08` 日期一致 |
| `ExchangeTimeUtc` | `BusinessDate + 交易所本地时间 + 毫秒`（Asia/Shanghai）换算 UTC，精度毫秒 |
| `ReceiveTimeUtc` | `live` 为真实接收时间；`jinshuyuan` 与 `ExchangeTimeUtc` 相同（合成值，非真实接收） |

### 3.2 行情字段与空值约定

| 字段 | 约定 |
| --- | --- |
| `LastPrice`、`Volume`、`Turnover`、`OpenInterest`、各价格/涨跌停/结算字段 | 数值；`Volume`/`Turnover` 为当日累计值 |
| `Open/High/Low/PrevClose/Settlement/AveragePrice` | 金数源有值；live 目前在 P4 之前为 `NULL`（原始 CTP 快照尚未采集这些列） |
| 五档 `BidPrice1..5/BidSize1..5/AskPrice1..5/AskSize1..5` | **空档统一写 `0` 价 / `0` 量（不是 NULL）**；无报价快照（集合竞价/涨跌停无对手价）一档同样为 `0/0` |
| 五档实际内容 | 金数源 CSV 2–5 档实测全为 0，即实际只有 L1；live 目前也只采集 L1；2–5 档列保留给未来扩展 |
| `Turnover` | 无成交（`Volume=0`）时为 `0.0`；仅源数据不可用时允许 `NULL` |
| `OpenInterest` | 允许 `NULL` 表示源数据不可用（live CTP 偶发无效值，约 1%）；其余为数值 |

### 3.3 QualityFlags

`QualityFlags` 使用 `TradingStudio.MarketData.Abstractions.TickQualityFlags` 位定义，历史解析与实时归档共用：

| 位 | 枚举 | 含义 |
|---:|---|---|
| 0 | `Auction` | 集合竞价/开盘前快照（08:59/20:59 等） |
| 1 | `AfterClose` | 收盘后快照（15:00 后至 18:00 前） |
| 2 | `LastPriceZero` | 最新价缺失或 ≤ 0 |
| 3 | `CrossedBook` | 买一 > 卖一 |
| 4 | `EmptyDepth` | 五档无任何挂单 |
| 5 | `VolumeRollback` | 累计成交量回退 |
| 6 | `TurnoverRollback` | 累计成交额回退 |
| 7 | `TimeOutOfOrder` | 时间倒序 |
| 8 | `OhlcInconsistent` | 最新价超出当日最高/最低 |
| 9 | `PriceOutOfLimit` | 最新价超出涨跌停 |
| 10 | `NegativeQuantity` | 数量/金额为负 |
| 11 | `InvalidBusinessDate` | 业务日期非法（保留） |
| 16 | `SourcePartial` | 源事件质量为 `DataQuality.Partial` |
| 17 | `SourceRecovered` | 源事件质量为 `DataQuality.Recovered` |
| 18 | `SourceCorrected` | 源事件质量为 `DataQuality.Corrected` |

实时归档不再把 `DataQuality` 枚举值直接按位或进 `QualityFlags`。

### 3.4 序号与唯一键

- 快照唯一键：`(Source, Exchange, InstrumentId, TradingDay, ExchangeTimeUtc, Sequence)`。
- `Sequence` **不是跨来源/跨会话全局唯一**：
  - 金数源历史按“合约 + 交易日”排序后从 1 递增编号；
  - live 使用分片会话全局序号，每个 Worker 会话重新计数，夜盘与日盘合并后同一 `(InstrumentId, Sequence)` 可能在两个不同时间重复。
  - CZCE 历史数据同一秒存在两条快照，`ExchangeTimeUtc` 相同，只能靠 `Sequence` 区分。
- 查询/回放排序统一使用 `(ExchangeTimeUtc, Sequence)`，去重必须包含时间与来源。

## 4. 已知来源差异与边界

- 金数源无 CFFEX、无期权；2020–2022 无 GFEX；归档止于 2026-06（2026 H2 尚缺 115 个交易日源数据）。
- live 归档可覆盖 CFFEX，但受会话时间窗口影响可能缺失半日（`coverage.json` 暂无完整性字段，见 P4）。
- live 的 `Open/High/Low/PrevClose/Settlement/AveragePrice` 待 P4 扩展 CTP 快照采集；五档 2–5 档是否在 live 捕获也在 P4 决定，历史无法回填。

## 5. 迁移命令

```powershell
# 预览（不写文件）
dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli `
  --configuration Release -- migrate-tick-contract --lake C:\MarketData\lake --source live --dry-run

# 执行；可重复运行（幂等）
dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli `
  --configuration Release -- migrate-tick-contract --lake C:\MarketData\lake --source live
```

迁移内容：按本契约重算 `InstrumentId`；空档深度价格/数量 `NULL → 0/0`；`Volume=0` 时 `Turnover NULL → 0.0`；写临时文件校验后原子替换并更新 `coverage.json`。金数源历史分区已符合契约，迁移时不会产生变更。
