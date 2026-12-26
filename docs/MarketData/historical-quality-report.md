# 历史 Tick 数据质量检查报告生成说明

本文说明如何使用 `check-jinshuyuan-quality.py` 对统一数据湖中的金数源历史 Tick
进行全量质量检查并生成 Markdown 综合报告。生成的质量报告属于运行时数据，输出到
数据湖 `reports/` 目录，不提交到仓库。

## 1. 输入与前置条件

- 数据湖目录：默认 `C:\MarketData\lake`，包含：
  - `catalog/coverage.json`：覆盖率清单；
  - `ticks/source=jinshuyuan/exchange=*/trading_day=*/ticks.parquet`：历史 Tick 分区。
- Python 3.11+，并安装 `duckdb`：

```powershell
python -m pip install duckdb
```

- 可选：Lake CLI `verify` 输出日志。脚本只解析日志结果，不主动执行哈希校验；
  建议先运行全量校验，再通过 `--verify-log` 传入日志：

```powershell
dotnet C:\Works\TradingStudio\publish\lake-cli\TradingStudio.MarketData.Lake.Cli.dll `
  verify --lake C:\MarketData\lake | Tee-Object C:\MarketData\import\jinshuyuan-verify.log
```

## 2. 生成报告

在仓库根目录执行：

```powershell
python src\Ops\MarketData\validate\check-jinshuyuan-quality.py `
  --lake C:\MarketData\lake `
  --source jinshuyuan `
  --verify-log C:\MarketData\import\jinshuyuan-verify.log `
  --output C:\MarketData\lake\reports\jinshuyuan-quality-report.md
```

常用参数：

| 参数 | 说明 |
| --- | --- |
| `--lake` | 数据湖根目录，默认 `C:\MarketData\lake` |
| `--source` | 数据源，默认 `jinshuyuan` |
| `--output` | 报告路径；省略时输出到 `<lake>/reports/<source>-quality-<时间戳>.md` |
| `--verify-log` | Lake CLI `verify` 日志路径；解析 `Verified entries=... failures=...` |
| `--years` | 只检查指定年份（逗号分隔），例如 `--years 2026`；默认全部 |
| `--threads` | DuckDB 线程数，默认 `min(8, CPU 核数)` |
| `--memory-limit` | DuckDB 内存上限，默认 `10GB` |
| `--sample-months` | 每年 1 分钟聚合完整性抽样月份，默认 `06,12`，无数据的月份自动跳过 |
| `--sample-dates` | 追加到主键/Sequence 抽样检查的交易日，逗号分隔（默认取每年最后一个交易日） |
| `--skip-time-scan` | 跳过耗时的全量时间异常扫描（未来日期行、同自然日晚间残余行等） |
| `--drilldown` | 额外统计主要异常标记的集中品种与交易日（耗时较长） |

耗时参考（2020–2026 H1，约 1,571 个交易日、135.96 亿行、84 GiB）：

- `QualityFlags` 分组扫描：约 1–2 分钟；
- 一致性全量扫描（空值/日期/时间等）：约 8–12 分钟；
- 全量时间异常扫描：约 15–20 分钟（可用 `--skip-time-scan` 跳过）；
- 抽样日主键/Sequence 检查、抽样月 1 分钟聚合：约 1–2 分钟；
- `--drilldown` 视磁盘和标记分布额外增加数分钟。

脚本会按年输出进度到标准错误；完整生成需预留足够磁盘/内存并避免与全量导入并发。

## 3. 报告包含的内容

1. **总体结论**：交易日、分区、行数、字节数、无标记占比、结构性标记与需关注异常行占比。
2. **覆盖率与结构完整性**：分年交易日/分区/行数/大小/日均行数/合约数/品种数；
   每日交易所齐全度、GFEX 起始日期、每日行数范围、超过 4 天的交易日间隔（法定休市）。
3. **一致性与主键检查**：SchemaVersion、关键字段空值、`TradingDay` 与分区一致、
   `BusinessDate` 与 `TradingDay` 关系、`ReceiveTimeUtc`/`ExchangeTimeUtc`、
   行情时间未来行/过期业务日期行、同自然日晚间残余行；抽样交易日的重复主键与
   `Sequence` 连续性。
4. **QualityFlags 分析**：全部标记位全量命中与占比、Top 组合、分交易所统计；
   可选 `--drilldown` 的异常集中品种/日期。
5. **1 分钟聚合完整性**：抽样月份的合约-日数、分钟桶数、活跃分钟 P10/中位数及
   `<60`、`60–199`、`≥200` 分钟合约日分布。
6. **使用建议与复现命令**。

## 4. 质量标记口径

质量位定义与统一 Tick 数据契约一致，见 [统一 Tick 数据契约](tick-contract.md) 与
`TickQualityFlags`：

| 标记 | 位值 | 含义与处理建议 |
| --- | ---: | --- |
| Auction | 1 | 08:59/20:59 集合竞价快照，属正常时段特征 |
| AfterClose | 2 | 15:00–18:00 收盘后快照，属结构性数据 |
| LastPriceZero | 4 | 最新价为 0，价格计算需剔除 |
| CrossedBook | 8 | 买一价高于卖一价，源头盘口异常，建议过滤或核验 |
| EmptyDepth | 16 | 五档量全为 0（盘前/低流动性常见），建议标记为稀疏而非直接删除 |
| VolumeRollback | 32 | 累计成交量回落，量差分需重建基线 |
| TurnoverRollback | 64 | 累计成交额回落，源头快照微修正，额差分需跳过或重建基线 |
| TimeOutOfOrder | 128 | 源文件时间乱序；入库后已排序并重编 Sequence |
| OhlcInconsistent | 256 | 最新价超出当日最高/最低价，建议由 Tick `LastPrice` 重建 K 线 |
| PriceOutOfLimit | 512 | 最新价超出涨跌停价，核对源头涨跌停/昨结字段后过滤 |
| NegativeQuantity | 1024 | 数量为负，属异常行 |
| InvalidBusinessDate | 2048 | 业务日期非法，属异常行 |
| SourcePartial / SourceRecovered / SourceCorrected | 65536 / 131072 / 262144 | 源数据完整性/恢复/修正标记；历史金数源完整归档通常为 0 |

报告中的“硬异常行”指命中上述 `LastPriceZero`、`CrossedBook`、`TurnoverRollback`、
`TimeOutOfOrder`、`OhlcInconsistent`、`PriceOutOfLimit`、`NegativeQuantity`、
`InvalidBusinessDate` 任一标记的行；“结构性/时段标记”为 `Auction`、`AfterClose`、
`EmptyDepth`。

> 一行可同时命中多个标记，因此各标记命中行数相加不等于“带任意标记行数”。

## 5. 已知源头特性与使用注意

- **同自然日晚间残余行**：少数历史文件中，DCE `L/PP/V` 等 F 后缀合约会把
  归属下一交易日的夜盘行写入当日 `trading_day` 分区（`ExchangeTimeUtc` 本地日期等于
  `trading_day` 且 21:00–23:00），与下一交易日文件中的正式夜盘行重复或归属错误。
  构建交易日/夜盘聚合时建议过滤这些行，或按合约交易时段重新归属。
- **夜盘归属**：`TradingDay` 为交易日，`BusinessDate` 为行情自然日；夜盘可能跨自然日，
  `BusinessDate` 早于 `TradingDay` 属于正常语义，不应误判为异常。
- **1 分钟 K 线重建**：数据湖只存 Tick 快照；OHLC 可由 `LastPrice` 聚合，
  `Volume`/`Turnover` 为累计值，需要相邻快照差分并在回退、重连、夜盘/日盘切换边界
  重建基线。活跃分钟 `<60` 的合约日多为新上市、临近到期、远月或低流动性合约，
  应标记为稀疏/不可用，不宜当作缺口。
- **报告不入库**：输出报告与中间扫描结果（如需要）留在运行环境目录，例如
  `C:\MarketData\lake\reports\`，不要提交到仓库。
