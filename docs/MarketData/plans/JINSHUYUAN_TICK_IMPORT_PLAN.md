# 金数源历史 Tick 导入方案

- 状态：方案，尚未实现
- 日期：2026-12-14
- 数据源：`C:\Works\Datas`（金数源 `FutAC_TickKZ_CTP_Daily` 月度 RAR）
- 目标：把 2020-01 至 2026-06 的历史 Tick 转成可查询、可回测、可增量更新的列式数据集
- 统一读取契约：[统一行情 API 与 Web/WPF/CLI 接入](../api/unified-market-data-api.md)

## 1. 结论

1. **不要逐行写入现有实时事件表 `market_raw_events`。** 历史 CSV 是“每行一个完整五档快照”，
   实时模型是“一个事件一个变化”。逐行拆成 Quote/Depth/Trade/State 会把约 1,870 亿行快照
   放大成数百亿个事件，存储和查询都不可接受，而且成交量只能由累计量差分近似还原。
2. **新建独立的历史快照层**：`HistoricalTickV1`，以 Parquet 存储，DuckDB 只做查询视图和校验。
3. **先做 2026 年试点，再逐步回补。** 2026-01 至 2026-06 约 566 GB CSV，预计 26–29 GB
   Parquet，单机数小时可完成，足以验证解析、分区、清单、校验和查询链路。
4. **全量 2020–2026 在当前 C: 盘可行但偏紧**：5.249 TB CSV，预计 245–270 GB Parquet；
   C: 当前剩余 535.9 GB，导入后约剩 266–290 GB。更稳妥的是放到外置 1 TB SSD，
   或先导入 2024–2026（约 170–190 GB）。
5. 源 RAR 保持只读、不修改；导入必须支持断点续跑、幂等、按日校验和按日重导。

## 2. 数据盘点

### 2.1 总量

| 项目 | 数值 |
|---|---:|
| 月度 RAR | 78 个，2020-01 至 2026-06 |
| 压缩包大小 | 185.5 GiB（199.2 GB，十进制） |
| 解压后 CSV | 5.249 TB |
| CSV 文件数 | 1,295,303 个 |
| 估算行数 | 约 187 亿行（按实测约 281 B/行） |
| 交易所目录 | `dc`=DCE、`sc`=SHFE、`zc`=CZCE、`ine`=INE、`gfex`=GFEX |
| 缺失市场 | 无 CFFEX（股指/国债），无期权 |

### 2.2 按年

Parquet 估算按实测整日转换压缩比 19.5–21.4 倍给出；价格用 DECIMAL 时取较低值，
用 DOUBLE 时取较高值。

| 年份 | RAR GB | CSV TB | CSV 文件数 | Parquet 估算 GB |
|---|---:|---:|---:|---:|
| 2020 | 20.4 | 0.511 | 175,259 | 24–26 |
| 2021 | 30.8 | 0.748 | 188,102 | 35–38 |
| 2022 | 30.8 | 0.766 | 188,384 | 36–39 |
| 2023 | 31.3 | 0.812 | 195,425 | 38–42 |
| 2024 | 32.2 | 0.856 | 210,046 | 40–44 |
| 2025 | 33.7 | 0.990 | 223,773 | 46–51 |
| 2026 H1 | 20.0 | 0.566 | 114,314 | 26–29 |
| **合计** | **199.2** | **5.249** | **1,295,303** | **245–270** |

### 2.3 单日样本

抽取 `20240102` 全部 853 个 CSV 做整日转换：

| 指标 | 数值 |
|---|---:|
| CSV 大小 | 1.95 GB |
| 行数 | 6,944,751 |
| Parquet（Zstd 3，DOUBLE 价格） | 0.090 GB |
| 压缩比 | 21.4× |
| Python 顺序解析耗时 | 124 秒（约 5.6 万行/秒） |

C# 实现应明显快于 Python；正式全量前仍需用 C# 做一次单日基准。

## 3. CSV 结构与关键语义

### 3.1 格式

- 编码：**GB18030**，无 BOM；不是 UTF-8。
- 逗号分隔，44 列；样本所有行列数一致。
- 一个 CSV = 一个合约、一个交易日。
- 文件名 `<合约>_<交易日>.csv`，例如 `sc\ag2402_20240103.csv`。
- `7z l -slt` 显示 `Solid = -`，可按成员随机解压，不需要整月解压。
- 归档按**交易日所属月份**组织。例如 2024-02-01 的文件在 `202402.rar`，其中夜盘行可能
  属于 2024-01-31 的业务日期；同一交易日的全部行仍在同一个文件内。

### 3.2 列

| 序号 | 列 | 处理 |
|---:|---|---|
| 1 | 交易日 | `trading_day`，DATE |
| 2 | 合约代码 | 源合约代码；规范化后生成 `symbol` |
| 3 | 交易所代码 | 样本为空，忽略，交易所取自目录 |
| 4 | 合约在交易所的代码 | 样本为空，忽略 |
| 5 | 最新价 | `last_price` |
| 6 | 上次结算价 | `prev_settlement` |
| 7 | 昨收盘 | `prev_close` |
| 8 | 昨持仓量 | `prev_open_interest` |
| 9 | 今开盘 | `open` |
| 10 | 最高价 | `high` |
| 11 | 最低价 | `low` |
| 12 | 数量 | 当日累计成交量，`volume` |
| 13 | 成交金额 | 当日累计成交额，`turnover` |
| 14 | 持仓量 | `open_interest` |
| 15 | 今收盘 | `close` |
| 16 | 本次结算价 | `settlement` |
| 17 | 涨停板价 | `upper_limit` |
| 18 | 跌停板价 | `lower_limit` |
| 19 | 昨虚实度 | `prev_virtual_ratio` |
| 20 | 今虚实度 | `curr_virtual_ratio` |
| 21 | 最后修改时间 | `HH:mm:ss`，交易所本地时间 |
| 22 | 最后修改毫秒 | 0–999，样本为 0/500 |
| 23–42 | 申买/申卖一至五价量 | 5 档深度，价格和数量交替 |
| 43 | 当日均价 | `average_price` |
| 44 | 业务日期 | `business_date`，实际日历日期 |

### 3.3 交易日与业务日期

夜盘是理解这份数据的关键：

```text
20240103,ag2402,...,20:59:00.500,...,20240102
20240103,ag2402,...,21:00:00.500,...,20240102
20240103,ag2402,...,02:00:01.000,...,20240103
```

- `交易日` 是 2024-01-03；
- 21:00–23:59 的 `业务日期` 是 2024-01-02；
- 00:00 之后的 `业务日期` 是 2024-01-03；
- 事件时间必须用 **业务日期 + 最后修改时间 + 毫秒**，不能用交易日直接拼时间；
- 分区、回测和完整性统计用 `trading_day`，展示和跨市场对齐用 `exchange_time`。

### 3.4 成交量和成交额

- `数量`、`成交金额` 是**当日累计值**，不是单笔成交量。
- 两个相邻快照的差分才是区间成交量/成交额：
  `volume_delta = volume - lag(volume)`。
- `volume_delta > 0` 表示区间内至少有一笔成交；具体笔数无法从快照还原。
- `volume_delta < 0` 表示换日、重置或坏数据，必须标记，不能静默取绝对值。
- `成交金额 / 数量` 是“价格 × 合约乘数”，不是价格本身；合约乘数需从
  `src/Data/Reference/symbols.json` 补充，缺失时不要伪造。
- `当日均价` 可直接用于校验，但不要把它当作逐笔成交价。

### 3.5 合约代码

- DCE/SHFE/INE/GFEX：4 位 `YYMM`，如 `ag2402`、`lc2601`。
- CZCE：3 位 `YMM`，如 `AP601`、`ZC405`；同一个 3 位代码在不同年代有歧义。
- 规范化规则：按交易日所在年代还原到期年月，再用现有
  `CtpSymbolMapper.CanonicalSymbol` 统一成 4 位 `YYMM`，与实时 `InstrumentKey` 对齐。
- 产品代码取合约前缀字母并转大写；`sc` 目录是 SHFE，不是 INE 的原油 `SC`，必须以目录为准。

### 3.6 其他样本特征

- 一天约 2 个快照/秒（毫秒 0 和 500），不是固定 500 ms 定时切片。
- 样本 `ag2402` 单日 59,311 行；没有完全重复的“时间+毫秒”行。
- 存在 08:59、20:59 的集合竞价/开盘前快照，以及 15:00 之后的收盘后快照；
  默认保留，用质量标记区分，不要直接丢弃。
- 五档不足时价格和数量为 `0.0000`/`0`，表示该档为空。
- 2020 与 2026 的 44 列结构一致，但仍需逐文件校验表头，防止供应商中途变更。

## 4. 为什么不复用实时事件表

现有 `market_raw_events` 的结构是：

```text
(instrument_id, event_sequence, event_kind, exchange_time, payload JSON, ...)
```

一行历史快照如果拆成实时事件，大约是：

```text
1 个 Quote（买一/卖一）
+ 5 个 Depth（五档，每档一个事件）
+ 1 个 InstrumentState（持仓、结算、涨跌停）
+ 1 个 Trade（累计量差分）
= 8–10 个事件/快照
```

按 187 亿行计算，会产生约 1,500–1,900 亿个事件；JSON payload 即使压缩后也会达到
TB 级，且每个快照的原子性被拆散，回测查询需要重新拼装。因此：

- 原始历史数据保留“快照”语义，独立存储；
- 需要实时事件模型的消费者，在**读取时**通过适配器把一条快照展开成事件流；
- 实时采集、实时 DuckDB、历史回测三条链路互不污染。

## 5. 目标数据模型

### 5.1 `HistoricalTickV1`

建议字段（Parquet 列名用 snake_case）：

| 分组 | 字段 | 类型 | 说明 |
|---|---|---|---|
| 标识 | `trading_day` | DATE | 交易日，分区/回测主键 |
| 标识 | `business_date` | DATE | 业务日期，夜盘跨日 |
| 标识 | `exchange` | VARCHAR | DCE/SHFE/CZCE/INE/GFEX |
| 标识 | `product` | VARCHAR | 大写品种代码 |
| 标识 | `instrument_id` | BIGINT | 规范化后的稳定 ID |
| 标识 | `symbol` | VARCHAR | 规范化 4 位合约代码 |
| 标识 | `source_symbol` | VARCHAR | 源文件中的合约代码，保留追溯 |
| 时间 | `exchange_time` | TIMESTAMP(ms) | 业务日期+时间+毫秒，Asia/Shanghai |
| 时间 | `sequence` | BIGINT | 同一合约/交易日内按时间排序的序号 |
| 行情 | `last_price` | DECIMAL(18,4) | 最新价 |
| 行情 | `prev_settlement` | DECIMAL(18,4) | 上次结算价 |
| 行情 | `prev_close` | DECIMAL(18,4) | 昨收盘 |
| 行情 | `prev_open_interest` | BIGINT | 昨持仓量 |
| 行情 | `open` | DECIMAL(18,4) | 今开盘 |
| 行情 | `high` | DECIMAL(18,4) | 最高价 |
| 行情 | `low` | DECIMAL(18,4) | 最低价 |
| 行情 | `volume` | BIGINT | 当日累计成交量 |
| 行情 | `turnover` | DECIMAL(28,4) | 当日累计成交额 |
| 行情 | `open_interest` | BIGINT | 持仓量 |
| 行情 | `close` | DECIMAL(18,4) | 今收盘 |
| 行情 | `settlement` | DECIMAL(18,4) | 本次结算价 |
| 行情 | `upper_limit` | DECIMAL(18,4) | 涨停板价 |
| 行情 | `lower_limit` | DECIMAL(18,4) | 跌停板价 |
| 行情 | `average_price` | DECIMAL(18,4) | 当日均价 |
| 深度 | `bid_price_1..5` | DECIMAL(18,4) | 买一至买五价 |
| 深度 | `bid_size_1..5` | BIGINT | 买一至买五量 |
| 深度 | `ask_price_1..5` | DECIMAL(18,4) | 卖一至卖五价 |
| 深度 | `ask_size_1..5` | BIGINT | 卖一至卖五量 |
| 辅助 | `prev_virtual_ratio` | DECIMAL(18,8) | 昨虚实度 |
| 辅助 | `curr_virtual_ratio` | DECIMAL(18,8) | 今虚实度 |
| 辅助 | `session` | VARCHAR | Night/Morning-1/Morning-2/Afternoon/Auction/AfterClose/Unknown |
| 质量 | `quality_flags` | INT32 | 位掩码，见 5.4 |

价格用 DECIMAL 保证精确，代价是比 DOUBLE 大约 9% 的 Parquet 体积；如果最终以研究
吞吐优先，可改 DOUBLE，但必须接受二进制浮点表示误差。

### 5.2 质量位

`quality_flags` 建议：

| 位 | 含义 |
|---:|---|
| 0 | 集合竞价/开盘前 |
| 1 | 收盘后 |
| 2 | 最新价为 0 |
| 3 | 买一 > 卖一（交叉盘） |
| 4 | 五档全空 |
| 5 | 累计成交量回退 |
| 6 | 累计成交额回退 |
| 7 | 时间倒序/重复 |
| 8 | OHLC 不一致 |
| 9 | 价格超出涨跌停 |
| 10 | 数量/金额为负 |
| 11 | 业务日期与交易日不合法 |

坏行默认保留并标记；只有表头错误、字段数错误、无法解析的行才进入拒绝文件。

### 5.3 Parquet 分区与文件布局

```text
historical/ticks/
├─ catalog.json
├─ manifest.jsonl
├─ rejects/
│  └─ 2026-06.jsonl
├─ quality/
│  ├─ summary.json
│  └─ 2026-06-30.json
└─ source=jinshuyuan/
   └─ exchange=DCE/
      └─ trading_day=2024-01-02/
         └─ ticks.parquet
```

- 每个“交易所 + 交易日”一个 Parquet 文件，约 8,000 个文件；实测单日约 90 MB。
- 文件内按 `instrument_id, exchange_time, sequence` 排序，按合约或约 10 万行切 row group。
- row group 的 min/max 统计可让 DuckDB 在按合约查询时跳过无关 row group。
- 压缩用 Zstd level 3；后续可用 level 9 换取更小体积，但先以吞吐为准。
- 文件元数据写入：数据集名、schema 版本、源 RAR、源成员数、导入时间、行数、
  `trading_day` 最小/最大值。
- `catalog.json` 记录数据集级元数据；`manifest.jsonl` 记录每个日分区的状态和校验和。

> 备选布局是按 `exchange/product/trading_day` 再拆小文件，能提高单品种查询剪枝，
> 但文件数会增加到十万级。v1 先用“交易所/日”布局，等真实回测查询基准后再决定是否 compact。

### 5.4 清单与幂等

每个日分区一条 manifest 记录：

```json
{
  "key": "DCE/2024-01-02",
  "archive": "FutAC_TickKZ_CTP_Daily_202401.rar",
  "archiveSize": 2475374978,
  "memberCount": 853,
  "rowCount": 6944751,
  "output": "source=jinshuyuan/exchange=DCE/trading_day=2024-01-02/ticks.parquet",
  "outputBytes": 90123456,
  "outputSha256": "...",
  "schemaVersion": 1,
  "status": "completed",
  "startedAt": "2026-12-14T...",
  "completedAt": "2026-12-14T..."
}
```

规则：

- 输出先写 `.tmp`，校验后原子重命名，再追加 manifest。
- 启动时加载已完成 key；输出存在、manifest 完整、schema 版本一致则跳过。
- `--overwrite` 强制重导；源 RAR 大小/修改时间变化时提示重导受影响月份。
- 每个源成员记录 CRC32（`7z l -slt` 提供），用于追溯；7z 解压本身会校验 CRC。
- 失败重试从“日”粒度开始，不从头扫全部归档。

## 6. 导入流程

### 6.1 命令形态

```text
JinshuyuanImport inventory --source C:\Works\Datas
JinshuyuanImport import    --source C:\Works\Datas --output D:\MarketData\historical\ticks \
                           --from 2026-01 --to 2026-06 \
                           --password-env JINSHUYUAN_PASSWORD \
                           --temp D:\MarketData\tmp --parallelism 2
JinshuyuanImport verify    --output D:\MarketData\historical\ticks
JinshuyuanImport report    --output D:\MarketData\historical\ticks
```

建议子命令：

- `inventory`：只读归档头，输出月份、文件数、压缩/解压大小、CRC 覆盖情况。
- `import`：正式导入，支持 `--from/--to`、`--exchanges`、`--products`、`--instruments`、
  `--max-days`、`--overwrite`、`--dry-run`。
- `verify`：重算输出 SHA256，检查 Parquet footer、行数、manifest 一致性。
- `report`：按交易所/日期/品种汇总行数、质量位、缺失会话、异常样例。
- `sample`：抽取一个合约/交易日到 CSV/JSON，便于人工核对，不进入正式数据集。

密码不放在命令行（进程列表可见），用 `--password-env` 或 `--password-file`；日志中不得输出密码。

### 6.2 单日处理

1. 从 `7z l -slt` 得到该月成员列表，按文件名后缀 `_YYYYMMDD.csv` 分组。
2. 对目标日执行：
   ```text
   7z x -y -p<pwd> -o<temp> <archive> -i!*_YYYYMMDD.csv -r
   ```
   已在 2024-01-02 验证：853 个文件、1.95 GB、退出码 0。
3. 按 `dc/sc/zc/ine/gfex` 分组，组内按合约名排序。
4. 每个 CSV 流式解析，逐行转换、校验、累计质量统计。
5. 每个交易所写一个 `ticks.parquet.tmp`；按合约/行数切 row group。
6. 关闭 writer，计算 SHA256，原子重命名，写 manifest。
7. 删除该日临时目录；失败则保留临时目录并写失败记录。

### 6.3 解析实现

- 使用 `StreamReader` + GB18030（`System.Text.Encoding.CodePages`）。
- 自己实现 RFC4180 逗号解析（支持引号、转义），不要简单 `Split(',')`。
- 全部数值用 `InvariantCulture` 解析；空字段按可空/0 处理并标记。
- 价格用 `decimal.Parse`；成交量/持仓用 `long.Parse`。
- 时间用 `DateOnly` + `TimeOnly` + 毫秒拼成 `DateTimeOffset(+08:00)`。
- 每个文件校验：
  - 表头恰好 44 列且与预期一致；
  - 每行 44 列；
  - `trading_day` 与文件名一致；
  - `business_date` 合法；
  - 时间 00:00:00–23:59:59，毫秒 0–999；
  - 合约代码可解析出品种和到期月。
- 拒绝行写入 `rejects/YYYY-MM.jsonl`，包含源文件、行号、原始行、原因；默认拒绝率阈值 0.01%，
  超过则该文件失败并停止该日。

### 6.4 并行与资源

- 解压是 CPU/磁盘密集操作，先单进程 7z，避免多个 RAR 同时解压把磁盘打满。
- 解析/写 Parquet 可按“日”并行，默认 2 个日任务；每个任务独立临时目录。
- 内存上限按“当前合约行数 + 一个 row group”控制，不把整日 CSV 读入内存。
- 预检磁盘：输出盘至少 `预计输出 × 1.1 + 单日临时峰值 × 2`；不足直接拒绝启动。
- 进度输出：月份、交易日、文件数、行数、字节、行/秒、预计剩余时间。

## 7. 代码落点

建议新增：

```text
src/Server/MarketData/
└─ TradingStudio.MarketData.Import.Jinshuyuan/
   ├─ JinshuyuanArchiveCatalog.cs
   ├─ JinshuyuanCsvParser.cs
   ├─ JinshuyuanTickMapper.cs
   ├─ HistoricalTickSchema.cs
   ├─ HistoricalTickParquetWriter.cs
   ├─ HistoricalTickManifest.cs
   ├─ HistoricalTickQuality.cs
   └─ JinshuyuanImportRunner.cs

src/Server/Tooling/MarketData/JinshuyuanImport/
└─ Program.cs

src/Tests/Server/MarketData/TradingStudio.MarketData.Import.Jinshuyuan.Tests/
├─ JinshuyuanCsvParserTests.cs
├─ ContractCodeTests.cs
├─ TradingDayTests.cs
├─ QualityFlagTests.cs
├─ HistoricalTickParquetTests.cs
└─ ManifestIdempotencyTests.cs
```

数据契约放在 `TradingStudio.MarketData.Abstractions`：

- `HistoricalTick`（只读 record/struct）
- `HistoricalTickQualityFlags`
- `IHistoricalTickReader`
- `HistoricalTickQuery`

读取实现可放在 `TradingStudio.MarketData.Archive.Parquet` 或新的
`TradingStudio.MarketData.Historical` 库；v1 先复用 `Archive.Parquet` 的 Parquet.Net 依赖，
避免再建一个模块。

## 8. 校验与验收

### 8.1 导入时

- 归档成员数、CSV 文件数、表头/字段数；
- 每文件行数 = 非表头行数 − 拒绝行数；
- 交易日/业务日期/时间范围；
- 重复 `(instrument, exchange_time)`；
- 成交量/成交额回退；
- 买一 > 卖一、五档全空、零价；
- OHLC 与涨跌停；
- 每个交易所/日的首末行抽样与源 CSV 对比。

### 8.2 导入后

- `verify` 重算 Parquet SHA256，与 manifest 比对；
- DuckDB 统计总行数、交易日范围、合约数、各交易所行数；
- 随机抽 20 个文件，逐行对比源 CSV 的关键列（最新价、成交量、五档一档、业务日期）；
- 抽样验证夜盘：`trading_day` 与 `business_date` 跨日正确；
- 质量报告输出每交易所/日的异常率和 Top 异常合约。

### 8.3 验收门槛

- 表头/字段错误：0；
- 无法解析行：< 0.01%；
- 源文件覆盖率：100%（每个 CSV 要么成功，要么有失败记录，不能静默漏掉）；
- 抽样对账：100% 一致；
- `verify` 全部通过；
- 单日 C# 导入吞吐达到可接受值（目标 ≥ 20 万行/秒/进程，实测后定）。

## 9. 与回测/实时链路的集成

### 9.1 直接读取

统一 API 的 `/api/v1/ticks` 直接读取本方案产出的 Parquet；每日采集在收盘后写
`source=live`，API 的 `auto` 路由按交易日选择 `jinshuyuan` 或 `live`，客户端不需要
知道数据来自哪个导入链路。完整契约见
[统一行情 API 与 Web/WPF/CLI 接入](../api/unified-market-data-api.md)。

回测引擎优先直接消费 `HistoricalTick`：

- 事件驱动：按 `exchange_time, sequence` 逐快照回放；
- 需要成交时用 `volume_delta`/`turnover_delta` 生成区间成交；
- 需要盘口时直接用五档字段。

### 9.2 兼容实时模型

提供 `HistoricalTickEventAdapter`，在读取时把一条快照展开成：

```text
QuoteEvent（买一/卖一）
DepthEvent × 5（每档一个）
InstrumentStateEvent
TradeEvent（累计量差分 > 0 时）
```

该适配器只存在于内存/流式管道，不落盘，供现有 `MinuteBarBuilder`、
`RawMarketDataWriter` 等复用。

### 9.3 一分钟 K 线

v1 先只导 Tick；第二阶段增加 `historical_bars_1m`：

- 用 `ChinaFuturesSessions` 划分 Night/Morning-1/Morning-2/Afternoon；
- open/high/low/close 来自快照 `last_price`；
- volume = 当前分钟末累计量 − 上一分钟末累计量（首分钟用当日首快照前值）；
- turnover 同理；
- trade_count 无法从快照还原，写 0/unknown，不能伪造；
- 单独 Parquet 数据集，按 `instrument_id/trading_day` 分区，便于 bar 回测。

### 9.4 合约元数据

用 `src/Data/Reference/symbols.json` 补充：

- `tickSize`、`tradingUnit`（合约乘数）、`tickValue`；
- 缺失品种记录到 `quality/summary.json`，不阻断 Tick 导入；
- 到期月由合约代码解析，CZCE 3 位代码按交易日年代还原；
- 规范化 `symbol` 与实时 `InstrumentKey` 一致，便于和实时 DuckDB/Parquet 对齐。

## 10. 存储与范围选择

| 方案 | CSV | Parquet 估算 | 时间估算 | 适用 |
|---|---:|---:|---:|---|
| 2026 H1 试点 | 0.566 TB | 26–29 GB | 2–4 小时 | 先验证全链路，推荐 |
| 2024–2026 | 2.412 TB | 170–190 GB | 约 1–2 天 | 覆盖近期策略 |
| 2022–2026 | 3.991 TB | 280–310 GB | 约 2 天 | 中等历史 |
| 全量 2020–2026 | 5.249 TB | 245–270 GB | 约 1–3 天 | 完整研究 |

说明：

- 时间为单机估算，取决于 RAR 解压速度、C# 解析吞吐、磁盘和 CPU；正式全量前先跑单日基准。
- C: 当前剩余 535.9 GB；全量 Parquet 导入后约剩 266–290 GB，未计派生 K 线和索引。
- 源 RAR 已占用约 185.5 GiB；如果移到外置盘，C: 会更宽裕。
- 若放外置盘，目标目录不要放在 OneDrive 同步目录；建议 `D:\MarketData\historical\ticks`。
- 不建议把 187 亿行 Tick 放进 DuckDB 单表；DuckDB 只做 Parquet 视图和校验。

## 11. 风险与处理

| 风险 | 处理 |
|---|---|
| GB18030 编码/表头变化 | 每文件校验表头；注册 CodePages；不以扩展名判断编码 |
| 夜盘跨日 | 用业务日期拼事件时间；交易日单独分区 |
| CZCE 3 位合约年代歧义 | 按交易日年代还原，单元测试覆盖 2020/2024/2026 |
| 累计量回退/坏行 | 质量位标记，不静默修正；拒绝率超阈值失败 |
| 归档被替换/补发 | 记录 RAR 大小/修改时间/成员 CRC；变化时提示重导 |
| 磁盘不足 | 启动前预检；按日清理临时目录；支持外置输出 |
| 7z 密码泄露 | 只用环境变量/密码文件；日志脱敏 |
| 归档路径不可信 | 只允许解压到临时根目录下；校验成员相对路径，拒绝 `..`/绝对路径 |
| 导入中断 | 日级 manifest + 原子重命名 + 断点续跑 |
| 无 CFFEX/期权 | 文档明确边界；后续另购数据或单独接入 |
| 无逐笔成交笔数 | 不伪造 trade_count；回测按区间成交量建模 |

## 12. 实施阶段

### Phase 0：解析与基准（0.5–1 天）

- `inventory` 子命令；
- GB18030/44 列解析器 + 单元测试；
- 交易日/业务日期/合约代码规范化测试；
- 用 2024-01-02 或 2026-06 单日做 C# 吞吐和压缩基准。

### Phase 1：单月闭环（1–2 天）

- 选 2026-06（103 GB CSV）或更小的 2026-02（66.8 GB）；
- 完成解压→解析→Parquet→manifest→verify→report；
- 抽样对账，确认夜盘和 CZCE 合约；
- 产出质量报告。

### Phase 2：2026 H1 回补（数小时）

- 导入 2026-01 至 2026-06；
- 建立 DuckDB `historical_ticks` 视图；
- 用 2–3 个品种做查询/回放性能测试。

### Phase 3：2024–2025 / 全量（1–3 天）

- 按月份增量导入；
- 每批 verify + report；
- 根据磁盘和查询性能决定是否 compact 或转外置盘。

### Phase 4：派生数据与回测接入

- `historical_bars_1m`；
- `HistoricalTickEventAdapter`；
- `historical_instruments` 目录（含乘数/最小变动价位）；
- 回测引擎 Tick/Bar 两种读取模式。

## 13. 需要确认的决策

1. **导入范围**：建议先 2026 H1 试点，再决定 2024–2026 或全量。
2. **目标磁盘**：C: 可直接做全量但剩余约 266–290 GB；更稳妥是外置 1 TB SSD。
3. **价格类型**：DECIMAL 精确、体积约多 9%；DOUBLE 更小。建议 DECIMAL。
4. **是否同阶段生成 1 分钟 K 线**：建议先 Tick，K 线放 Phase 4。
5. **是否保留全部快照**：建议保留；如空间紧张，可只保留毫秒 0 的快照（减半），但会损失盘口细节。
