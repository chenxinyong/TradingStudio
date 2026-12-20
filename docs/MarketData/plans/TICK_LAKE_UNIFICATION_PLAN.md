# Tick 数据湖统一与 2020–2026 回补：验证报告与改进计划

- 状态：验证报告与改进计划（待评审/执行）
- 日期：2026-12-20
- 数据快照时间：2026-12-20 17:39 +08:00
- 检查范围：`C:\MarketData`（`lake`、`import`、`tmp`、`validation`）、源归档 `C:\Works\Datas`、仓库 MarketData 相关代码
- 相关文档：[MarketData 模块说明](../README.md)、[金数源历史 Tick 导入方案](JINSHUYUAN_TICK_IMPORT_PLAN.md)、[统一行情 API 与 Web/WPF/CLI 接入](../api/unified-market-data-api.md)、[运维手册](../observability/runbook.md)
- 说明：本次为只读验证，未修改数据/代码，未停止运行中的导入；仅解压 2020-01-02 样本到系统临时目录验证格式，验证后已删除。

## 1. 结论摘要

目标拆解为四项：

1. **G1 统一使用**：tick 实时收集与历史导入使用同一模型、同一存储、同一读取入口。
2. **G2 全量导入**：导入 2020–2026 全部 tick。
3. **G3 采集稳定**：后续实时 tick 采集连续、自动、少缺口。
4. **G4 一起使用**：实时数据与历史数据可拼接为同一逻辑序列供查询/回测使用。

| 目标 | 结论 | 一句话依据 |
| --- | --- | --- |
| G1 统一存储 | **已达成** | live 与 jinshuyuan 的 Parquet schema 逐列一致，目录、覆盖率清单、`verify` 已统一 |
| G1 统一语义 | **未达成** | 同一合约跨源 `InstrumentId` 仅 32.6% 相同；live 缺 6 个价格字段、空值约定与序号语义不一致 |
| G1 统一读取 | **未达成** | `/api/v1/ticks`、`/api/v1/coverage` 等尚未实现；现有读取器整分区反序列化 |
| G2 2020–2023 | **未开始，可完成** | 源归档 48 个齐全，2020 样本 44 列格式兼容，约 970 个交易日 |
| G2 2024 | **已完成** | 242 个交易日、2,211,858,344 行、14.47 GB |
| G2 2025 | **进行中** | 已导 65 天（至 2025-04-11），剩余约 178 天；当前进程正常推进 |
| G2 2026 H1 | **已完成** | 116 个交易日、1,531,734,356 行、8.48 GB，verify 0 失败 |
| G2 2026 H2 | **无法用现有源完成** | 源归档止于 2026-06；2026-07-01 至 2026-12-16 共 115 个交易日无数据 |
| G3 采集稳定 | **未达成** | 无生效计划任务/服务；每场重连 13–52 次、断线 5–208 秒；12-17 缺早盘 |
| G4 一起使用 | **未达成** | 受 G1 语义、读取层缺失、2026 H2 缺口共同阻塞 |

**判断**：存储层统一方向正确且已落地；2020–2023 与 2025 剩余数据在磁盘和时间上都有条件导完。但“2026 全部”受 2026 H2 无源限制，“稳定采集”和“与历史一起用”还需先完成身份统一、契约 v2、读取 API、live 自动化四类工作。**建议先冻结契约再继续大规模回补，避免 2020–2023 导入后再次返工重写。**

## 2. 验证范围与方法

- 统计 `C:\MarketData\lake\catalog\coverage.json`（2131 条 ticks 分区、426 个唯一交易日、4,381,018,277 行、27.15 GB）。
- 抽查/全量扫描 Parquet：schema 对比、字段空值率、深度档位、重复键、时间与会话覆盖。
- 读取 `C:\MarketData\import\*.log`、`C:\MarketData\validation\*\session-report.md` / `quality-report.md` 与 Worker 日志。
- 解压 2020-01-02 样本（692 个 CSV、约 968 MB）验证 2020 年格式、列数、五档与毫秒字段。
- 阅读 `HistoricalTickRow`、`HistoricalTickParquetStore`、`LiveTickArchiver`、`CoverageCatalog`、`JinshuyuanImporter`、`JinshuyuanCsvParser`、`HistoricalContractResolver`、`CtpSymbolMapper`、`InstrumentIdFactory`、`FtdcMdSession`、`MarketDataEndpoints` 等代码。
- 未执行全量 `verify`（27 GB 且导入持续写入中，避免干扰）；沿用 12-18 的验证结果（`Verified entries=592 failures=0`）与清单一致性检查（无缺失文件、无重复键）。

## 3. 现状盘点

### 3.1 数据湖目录

| 目录 | 状态 |
| --- | --- |
| `lake\ticks\source=jinshuyuan` | 26 GB；2024 全年 + 2025-01-02~04-11 + 2026 H1 |
| `lake\ticks\source=live` | 154 MB；仅 2026-12-17、12-18、12-21 共 16 个分区 |
| `lake\catalog\coverage.json` | 无重复键、无清单外缺失文件；**无会话完整性字段** |
| `lake\reports` | 只有 `jinshuyuan-2026H1-quality-check.md` |
| `tmp\jinshuyuan` | 4.2 GB，当前解压 2025-04-11（已完成） |
| `validation\...` | 12-14 至 12-18 共 11 个会话目录；12-14~12-16 的 live 数据未进入 lake |
| `import\` | 2026 H1 先跑后，12-18 19:17 起跑 2024–2025；日志无 FAILED；期间进程重启 3 次，断点续跑有效，事件日志无 dotnet 崩溃记录 |

### 3.2 历史导入进度（`source=jinshuyuan`）

| 年份 | 已导入交易日 | 行数 | 大小 | 状态 |
| --- | ---: | ---: | ---: | --- |
| 2020–2023 | 0 | — | — | 源归档 48 个齐全（2020-01~2023-12），未开始 |
| 2024 | 242 | 2,211,858,344 | 14.47 GB | 完整，每日 5 交易所齐全 |
| 2025 | 65（01-02~04-11） | 616,814,749 | 4.03 GB | 进行中，日志最后 `17:39:17 2025-04-11 CZCE` |
| 2026 H1 | 116（01-05~06-30） | 1,531,734,356 | 8.48 GB | 完整，对照 2026 日历无缺日 |
| 2026 H2 | 0 | — | — | **无源归档**（C:\Works\Datas 止于 2026-06） |

- 待导：2020–2023 约 970 个交易日 + 2025 剩余约 178 天 ≈ **1148 个交易日**。
- 速率：12-18 19:17 至 12-20 17:39 约 46.4 小时完成约 307 个交易日（约 6.6 天/小时，近期约 10 天/小时），估算连续运行还需 **5–8 天**。
- 容量：C: 剩余 **473.9 GB**；近期约 70 MB/交易日，预计再增 **60–80 GB**，充足。
- 内存：机器 31.5 GB，导入进程 PID 8272 私有内存 **9.69 GB**、工作集 8.77 GB，系统可用 10.6 GB；若与全市场 live Worker 同时运行存在内存压力。
- 兼容性：2020-01-02 全天 692 个 CSV（其中 103 个为“主力连续/次主力连续”，导入器按规则跳过），表头均为 44 列、GB18030、列数无异常；2023-11 归档名小写 `Tickkz`，导入正则忽略大小写可匹配。

### 3.3 实时归档现状（`source=live`）

| 交易日 | 已归档交易所 | 覆盖情况 |
| --- | --- | --- |
| 2026-12-17 | 6 个（含 CFFEX） | **不完整**：缺早盘、夜盘首 13 分钟；CFFEX 仅 135/255 分钟，SHFE 405/555 |
| 2026-12-18 | 6 个 | 完整：SHFE/INE 555、CZCE/DCE 345、GFEX 225、CFFEX 255 分钟 |
| 2026-12-21 | 4 个（CZCE/DCE/INE/SHFE） | 目前仅 2026-12-18 夜盘（SHFE/INE 330、CZCE/DCE 120）；日盘待运行 |

## 4. 逐项验证结果与证据

### 4.1 已做到：存储模型统一

- live 与 jinshuyuan 的 Parquet schema 逐列一致（46 列，`decimal128(28,8)`、`timestamp[ms, tz=UTC]`，元数据 schema_version=1 / writer_version=market-data-lake-1）。
- 路径统一：`ticks/source={source}/exchange={exchange}/trading_day={yyyy-MM-dd}/ticks.parquet`；统一 `coverage.json`、`coverage` / `verify` 命令。
- 同一交易日多会话写入按 `(InstrumentId, ExchangeTimeUtc, Sequence)` 合并去重（live 12-18 的夜盘 + 日盘已验证合并）。
- 时间语义：历史 `BusinessDate` 与 `ExchangeTimeUtc+08` 日期逐行一致（抽查 SHFE/CZCE 2024、2026 共 0 不一致）；live 12-21 周五夜盘归属交易日 2026-12-21 正确。

### 4.2 未达成：跨源合约身份不一致（P0 阻塞）

`HistoricalContractResolver.cs:83` 固定 `expiry = new DateOnly(year, month, 15)`；`CtpSymbolMapper.cs:24-40` 使用 CTP 真实到期日；`InstrumentIdFactory.cs:20` 把 expiry 纳入哈希。

以 live 2026-12-17 与历史 2026-06-30 的同 `(Exchange, Symbol)` 合约对比：

| 交易所 | 重叠合约 | ID 相同 | 相同率 |
| --- | ---: | ---: | ---: |
| CZCE | 101 | 0 | 0% |
| DCE | 119 | 16 | 13.4% |
| GFEX | 24 | 13 | 54.2% |
| INE | 35 | 10 | 28.6% |
| SHFE | 120 | 95 | 79.2% |
| **合计** | **340** | **111** | **32.6%** |

反推验证了根因是到期日：例如 CZCE `CJ2701` live 到期 2027-01-14（ID 11051069），历史为 2027-01-15（ID 653253569）。`Symbol` 规范化本身一致（340/340 可按 `Exchange+Symbol` 关联）。

### 4.3 未达成：字段语义与取值不一致

抽样 live 2026-12-17/18 SHFE 与历史 2026-06-30 SHFE：

| 项目 | 历史 jinshuyuan | live | 影响 |
| --- | --- | --- | --- |
| `Open/High/Low/PrevClose/Settlement/AveragePrice` | 全部有值 | **100% NULL** | `FtdcMdSession.cs:575-595` 只拷贝 17 个字段，`CtpTickSnapshot` 未包含这些列（CTP 原生结构有） |
| `BidPrice2..5/BidSize2..5` 等 | 全为 0/0.0（空档） | 100% NULL | 双方实际都只有 L1；文档“历史保留完整五档”与数据不符 |
| `Turnover` | 0.0 | 6.9%（12-18）/ 8.4%（12-17）NULL | 成交量 0 时 CTP 无效值被转成 NULL |
| `ReceiveTimeUtc` | 等于交易所时间（合成） | 真实接收时间 | 语义未区分说明 |
| `QualityFlags` | 自定义位掩码 | `DataQuality` 枚举按位或 | 两套含义未对齐 |

五档核验数据：扫描 2020-01-02 3,451,976 行、2025-04-10 16,463,651 行、2026-06-30 SHFE/DCE/CZCE 11,683,355 行，2–5 档非零行均为 **0**。`HistoricalTickRow` 有 2–5 档列，但供应商 CSV 中这些列始终为 0。

### 4.4 未达成：唯一键与序号语义不一致

- 历史 `Sequence` 是每合约每日排序后重编号 1..N；live `Sequence` 是分片会话全局序号，**每个 Worker 会话重新计数**。
- live 12-18 SHFE 分区 4,734,198 行中，按 `(InstrumentId, Sequence)` 有 **4,440 组重复**（8,880 行，夜盘/日盘序号撞车，例如 BR2711 的 seq 650395 分别出现在 12-17 21:22:53 与 12-18 09:19:36），时间不同但序号重复。
- CZCE 历史同一秒有两条快照：2024-01-02 CZCE 1,173,778 行仅 766,783 个唯一 `(InstrumentId, ExchangeTimeUtc)`；`MA2405` 26,773 行仅 13,496 个唯一时间。
- 结论：统一查询/去重键需要 `(source, exchange, instrument_id, trading_day, exchange_time, sequence)`；`Sequence` 不能单独作为唯一键或跨会话排序依据。

### 4.5 未达成：统一读取/查询层缺失

- `MarketDataEndpoints.cs` 仅有 `/api/schema`、`/api/instruments`、`/api/bars`、`/api/archive/bars` 和 SignalR `/hub/marketdata`（及 `/openapi/v1.json`）。
- 目标契约中的 `/api/v1/capabilities`、`/api/v1/ticks`、`/api/v1/ticks/latest`、`/api/v1/coverage`、`source=auto` 路由均无实现；代码中检索 `api/v1` 为 0 处。
- 唯一读取实现 `HistoricalTickParquetStore.ReadAsync` 把整个分区反序列化到内存（单文件最多 650 万行），无法支撑 API/回测按合约按时间窗查询。
- 无 `historical_bars_1m` 派生数据、无历史合约元数据（乘数/最小变动价位）落地。
- `src/Tests` 中没有金数源解析器/合约解析器测试，仅有 `LiveTickArchiverTests`。

### 4.6 未达成：live 采集稳定性与自动化

| 会话 | Result | 重连次数 | BarsGap |
| --- | --- | ---: | ---: |
| 20261214-afternoon | PASS | 35 | 2510 |
| 20261214-night | PASS | 13 | 780 |
| 20261215-day | PASS | 52 | 4867 |
| 20261215-night | PASS | 14 | 999 |
| 20261216-day | PASS | 40 | 3941 |
| 20261216-night | FAIL（迟到启动） | 0 | n/a |
| 20261216-night-retry | 修复后重检 PASS，补归档 4,004,023 行 | 7 | 564 |
| 20261217-afternoon | PASS | 17 | 1554 |
| 20261217-night | PASS | 13 | 950 |
| 20261218-day | PASS | 27 | 2784 |
| 20261218-night | PASS | 13 | 1013 |

- 重连原因均为 CTP `4097`（0x1001 网络读失败）/ `8193`，断线 4.6–208 秒；12-18 日盘单场 27 次，最长一次断线 208.1 秒（分片 5，约 112 个合约）。
- 观察样本中队列丢弃 `丢弃=0`、拒绝快照 `Rejected=0`，说明问题在行情源/重连而非本地写入；但重连期间真实丢 tick。
- **本机无 `MarketDataWorker` Windows 服务在运行；计划任务只有 3 个 12-08/12-09 的残留任务，且指向旧路径 `C:\Works\Github\Lean\...`。** 12-14~12-18 各场是手工/临时目录运行，`run-marketdata-session.ps1` 仅在每场结束后调用 `archive-live`，无每日自动调度。
- 12-17 的 live 分区缺早盘（无 2026-12-17 日盘上午会话记录），12-16 夜盘首场失败后重试才补录；`coverage.json` 无会话完整性字段，无法自动识别这类半日分区。
- 竞态风险：导入进程与 live 归档都会对 `coverage.json` 做无锁 `Load → 修改 → Save`，同时运行可能丢条目。
- `archive-live` 不带 `--start/--end` 时默认窗口为前一日 20:45 到交易日 0 点，只覆盖夜盘；脚本显式传参才覆盖日盘，直接调用有漏日盘风险。

### 4.7 2026 H2 缺口

- `C:\Works\Datas` 归档只有 2020-01 至 2026-06（78 个 RAR）。
- 对照 `src/Data/Reference/calendars/2026.json`：2026-07-01 至 2026-12-18 应有 126 个交易日（其中 2026-12-21 尚未到），live 只有 12-17、12-18 以及 12-21 夜盘；**2026-07-01 至 2026-12-16 共 115 个交易日完全无数据**。
- 历史源不含 CFFEX 与期权；2020–2022 也没有 GFEX 目录（GFEX 尚未运营），需作为已知范围边界记录。

### 4.8 文档与实现偏差

- `docs/MarketData/README.md`（统一数据湖章节）写“金数源历史导入保留完整五档”，与实际全为 0 不符；live 章节写“仅合并 L1 Quote 和 Trade/State 字段”，需补充还有 OHLC/结算/均价等字段缺失。
- `docs/MarketData/plans/JINSHUYUAN_TICK_IMPORT_PLAN.md` 顶部仍写“方案，尚未实现”；实际实现位于 `Lake.Cli`（非方案中的 `Import.Jinshuyuan` 项目），2026 H1 实际输出 8.48 GB（远低于方案估算的 26–29 GB），实际导入链路也已从单日 `/tmp` 放大为整所日内存聚合。
- `docs/MarketData/api/unified-market-data-api.md` 已标“当前仅部分实现”，需在报告中同步具体缺口。

## 5. 改进原则

1. **先契约后扩容**：在开始 2020–2023 大规模导入前冻结 `InstrumentId` 规则与 Tick 契约 v2；否则新导数据也要二次重写。
2. **一个身份、一套语义、两个来源**：实时和历史只在 `source`、采集方式、接收时间上不同；字段、空值、序号、质量位、去重键必须一致。
3. **读写分离与流式查询**：写入继续用 Parquet 分区 + coverage；读取走 DuckDB `read_parquet` 按列下推，禁止整分区载入内存。
4. **每阶段可量化验收**：每步给出命令、数据和通过门槛，且测试覆盖 ID 对齐、解析器、合并、并发写清单。
5. **文档随数据同步修正**：README、导入方案、API 契约状态与真实数据一致。

## 6. 分阶段计划与步骤

### 6.0 阶段总览

| 阶段 | 目标 | 预计工期 | 前置依赖 | 与导入任务关系 |
| --- | --- | ---: | --- | --- |
| P0 契约冻结与立即止损 | 定决策、修文档、补锁、保证下一交易日自动采集 | 0.5–1 天 | 决策 1–3 | 当前 2025 导入继续 |
| P1 身份与契约 v2 | 统一 InstrumentId、字段/null/质量位、序号约定、迁移已有 426 个交易日 | 2–3 天 | P0 | 2025 完成后暂缓 2020–2023 |
| P2 统一读取 API | DuckDB reader + `/api/v1/ticks`、`/api/v1/coverage`、`source=auto` | 3–4 天 | P1 | 可与 P3 并行 |
| P3 回补 2020–2025 与 2026 H2 | 完成剩余导入、内存优化、verify/report、采购 2026 H2 | 5–8 天机时 | P1 | 2020–2023 在 P1 后启动 |
| P4 live 稳定与字段补全 | 补 OHLC/结算/均价字段、完整性元数据、部署自动化、治理重连 | 2–4 天 + 5–10 交易日浸泡 | P1 | 可与 P2/P3 并行 |
| P5 派生数据与总验收 | `historical_bars_1m`、事件适配器、端到端验收报告 | 2–3 天 | P2、P4 | 最后执行 |

日历上约 2 周开发与滚动导入并行，另加 10 个交易日 live 浸泡观察。

---

### 6.1 P0：契约冻结与立即止损（2026-12-20 晚 ~ 下一交易日前）

1. **拍板决策**（见第 7 节）：InstrumentId 方案、2026 H2 获取方式、live 字段补齐范围、数据源。
2. **保护当前导入**：PID 8272 持续运行 2025 剩余~178 天（预计约 1 天多完成），不要重启；关注内存（9.7 GB）。若在 2026-12-21 日盘同时运行 Worker 时内存紧张，优先降低 `MdShards`/暂停导入再恢复（导入可按 `coverage.json` 断点续跑）。
3. **修复 `coverage.json` 并发写**：在 `CoverageCatalogStore.UpsertAsync`/`SaveAsync` 增加跨进程互斥（例如命名 Mutex 或 `catalog/coverage.lock` 文件锁 + 重试），补并发写入测试。临时缓解：导入与归档期间避免同时写清单，但不作为长期方案。
4. **恢复每日自动采集**：
   - 清理/替换 12-08、12-09 的旧计划任务（指向旧仓库路径）。
   - 注册基于 `src/Data/Reference/calendars/2026.json` 的交易日任务：夜盘（前一日 20:45 启动，交易日=下一交易日，次日 02:35 停）+ 日盘（08:45–15:16，交易日=当日）；每场复用 `src/Ops/MarketData/validate/run-marketdata-session.ps1`，收盘后自动 `archive-live`。
   - 至少保证 2026-12-21（周一）日盘能自动执行，并把现有 12-21 夜盘数据合并进同一 `trading_day=2026-12-21` 分区。
5. **修正 `archive-live` 默认窗口**：默认改为覆盖完整交易日（前一日 20:45 → 交易日 15:30），或强制要求传 `--start/--end`，避免只归档夜盘。
6. **立即修文档**：修正 `docs/MarketData/README.md` 五档描述、`JINSHUYUAN_TICK_IMPORT_PLAN.md` 状态与偏差、`unified-market-data-api.md` 缺口清单；生成本验证报告索引。

**验收**：下一交易日日盘自动 PASS 并归档、`verify` 通过；coverage 并发测试通过；决策记录写入文档。

---

### 6.2 P1：统一身份与 Tick 契约 v2（2–3 天）

**P1-1 统一合约身份（推荐方案 A：身份与到期解释耦）**

- 修改 `InstrumentKey` / `InstrumentIdFactory`：哈希仅使用 `Market|Exchange|Product|Symbol|SecurityType|Currency`，`Symbol` 已包含规范化的 4 位年月（CZCE 3→4 位按交易日年代还原），`Expiry` 从身份键移出，作为 `InstrumentDefinition` / `MarketInstrument` 的元数据字段保留。
- 同步调整 `InstrumentCatalog` 的键唯一性校验、`CtpSymbolMapper`、`HistoricalContractResolver`、`UniverseRegistry`、与 `/api/instruments` 的 DTO 映射。
- 统一 `Symbol` 规范化边界：包括 CZCE 3 位代码、带字母后缀合约（如 DCE `F` 后缀）、大小写规则；单元测试覆盖 2020/2024/2026 与主要交易所。
- 备选方案 B（使用真实到期规则/CTP 到期日）：需要维护各交易所各品种到期规则和节假日调整表，历史 2020–2023 已到期合约无法从 CTP 获取，不推荐。

**P1-2 定义并落地 Tick 契约 v2**

建议在 `HistoricalTickRow`（schema_version 升为 2）文档化并实现：

| 项目 | v2 约定 |
| --- | --- |
| 空值 | 空档（如无 2–5 档）统一写 NULL；0 表示真实值 0；`Turnover` 无成交时用 NULL 或 0 二者择一并全链路一致 |
| 深度 | 明确历史只有 L1；live 可扩展采集 2–5 档但不承诺历史可回填；文档与数据一致 |
| 价格字段 | live 补齐 `Open/High/Low/PrevClose/Settlement/AveragePrice`（见 P4-1）；历史已有 |
| `ReceiveTimeUtc` | 历史=交易所时间（合成）；live=真实接收时间；在 schema 文档注明 |
| `QualityFlags` | 在 `Abstractions` 定义共享位枚举（如 `TickQualityFlags`）；历史解析器与 live 归档按同一枚举映射 `DataQuality` |
| 序号/唯一键 | 文档约定唯一键 `(source, exchange, instrument_id, trading_day, exchange_time, sequence)`；查询排序 `(exchange_time, sequence)`；不把 `Sequence` 当跨会话唯一键 |
| 会话 | 可选增加 `Session` 列（Night/Morning/Afternoon/Auction/AfterClose），便于完整性与过滤 |
| 覆盖率 | `CoverageEntry` 增加会话完整性/分钟覆盖/状态（见 P4-2） |

**P1-3 迁移已有数据**

- 新增 `Lake.Cli migrate-identity`（或 `rewrite`）子命令：用 DuckDB 读取各分区并改写 `InstrumentId`（按 `Exchange|Product|Symbol` 计算新 ID），同时按 v2 约定把历史空档 0 规范化为 NULL（可选），写出临时文件 → 校验行数/SHA256 → 原子替换 → 更新 `coverage.json`。
- 规模：426 个交易日、4.38B 行、27 GB；预计 1–2 小时重写 + 校验，磁盘剩余足够（建议保留旧分区临时副本直到 verify 通过）。
- 迁移后验证：live 2026-12-17 与历史 2026-06-30 的 340 个重叠合约 ID 100% 相同；全量 `verify` 0 失败。

**P1-4 测试补齐**

- 新增 Jinshuyuan 解析器/合约解析器测试（GB18030、44 列、夜盘业务日期、CZCE 年代还原、重复时间、质量位）。
- 新增 ID 对齐测试（历史 resolver vs CTP mapper 同 symbol 不同 expiry 得到同 ID）。
- 扩展现有 `LiveTickArchiverTests` 覆盖合并、序号冲突、空值约定。

**验收**：新 ID 跨源一致 100%；426 个分区迁移后 verify 全部通过；`dotnet test` 全部通过；文档更新。

---

### 6.3 P2：统一读取与 API（3–4 天）

1. **新增流式历史 Tick 读取器**：放在 `TradingStudio.MarketData.Archive.Parquet` 或新 `TradingStudio.MarketData.Historical`，内部用 DuckDB `read_parquet`（列裁剪 + 行组裁剪），支持按 `exchange/symbol/product/instrumentId/tradingDay/start/end/source` 过滤，按 `(ExchangeTimeUtc, Sequence)` 排序，不透明 cursor 分页（默认 1000、最大 5000）。
2. **DTO**：在 `src/Shared/TradingStudio.Shared.MarketData` 定义线协议 DTO/错误码，保持 `MarketTickSnapshotV1` 同字段结构。
3. **API 端点**（`MarketDataV1Endpoints.cs`，保留旧端点兼容）：
   - `GET /api/v1/capabilities`
   - `GET /api/v1/instruments`
   - `GET /api/v1/coverage?exchange=&symbol=&from=&to=`
   - `GET /api/v1/ticks?exchange=&symbol=&tradingDay=&source=history|live|auto&limit=&cursor=`
   - `GET /api/v1/ticks/latest`（读进程内实时快照缓存）
   - 复用 API Key 认证策略与 OpenAPI；现有 `/api/*` 不删除。
4. **`source=auto` 路由**（`MarketDataQueryRouter`）：优先金数源（完整交易日），无历史时取 live；CFFEX 只有 live；2026-07-01~12-16 返回明确缺口错误（404/409 + 覆盖率原因）。
5. **测试与示例**：查询 `AG2702/2026-06-30`（history）与 `2026-12-18`（live），分页无重复无遗漏，`depth=1` 字段一致；API 契约测试与最小性能验证。

**验收**：`/api/v1/ticks` 能按合约+交易日返回统一结构，`source=auto` 在历史与 live 之间无缝切换；不再整文件反序列化。

---

### 6.4 P3：完成 2020–2025 回补与 2026 H2 决策（5–8 天机时）

1. **2025 收尾**：当前进程完成后执行 `verify` + `coverage`，生成 `C:\MarketData\lake\reports\2025.md`（按交易所/日期的行数、合约数、交易日范围、缺失检查）。
2. **内存优化**：`JinshuyuanImporter` 当前把整所整日所有合约行（`parsedFiles` + `rows`）同时放内存（实测 9.7 GB）。改为逐合约/分块流式写 Parquet row group 或每合约独立临时文件后合并，把峰值内存压到 4 GB 以下；保留断点续跑与原子重命名。
3. **2020–2023 回补**：在 P1 契约 v2 上线后，按年/季度批次执行 `import-jinshuyuan --from 2020-01 --to 2023-12`；每批 verify + 生成报告；观察磁盘与内存；预计输出 60–80 GB，C: 剩余足够。
4. **2026 H2 数据获取**：
   - 向金数源确认/采购 2026-07~2026-12 月度归档；若获取到，按同一链路导入并验证。
   - 若无法获取，在文档与覆盖率中正式登记缺口（2026-07-01~12-16，115 个交易日），后续可用其他供应商或替代数据源补；live 仅从 2026-12-17 起覆盖。
   - 明确 CFFEX/期权与 2020–2022 GFEX 的范围边界。
5. **导入器增加 `report` 子命令**（按年/月/交易所/质量位汇总），每批产出可追溯报告。

**验收**：2020–2026 H1 所有可得交易日分区齐全、verify 0 失败；报告可查；2026 H2 有数据或正式缺口记录。

---

### 6.5 P4：live 字段补全与稳定运行（2–4 天 + 浸泡）

**P4-1 字段补全（CTP 侧）**

- 扩展 `CtpTickSnapshot` 与 `FtdcMdSession.HandleReturn`：加入 `OpenPrice/HighestPrice/LowestPrice/PreClosePrice/SettlementPrice/AveragePrice` 以及 2–5 档（按 v2 约定决定是否落盘；历史 2–5 档为空的事实写进契约）。
- 扩展中性事件（`QuoteEvent`/`InstrumentStateEvent` 或新增行情统计事件）与 `CtpMarketEventNormalizer`；`LiveTickArchiver.SnapshotAccumulator` 映射到 `HistoricalTickRow` 新字段；相关 schema_version/测试同步更新。
- 注意：已归档的 12-17/18/21 live 分区无法补这些字段（原始 DuckDB 未采集），文档标注；后续新分区完整。

**P4-2 完整性元数据与清单并发**

- `LiveTickArchiver` 归档时按 `ChinaFuturesSessions`/交易日历计算每个交易所/品种的期望会话与分钟数，写入 `CoverageEntry` 的完整性字段（如 `complete`、`sessions`、`expectedMinutes`、`activeMinutes`）；`coverage`/`verify` 输出并拒绝把半日分区标为完整。
- 完成 P0 的 `coverage.json` 跨进程锁与并发测试。

**P4-3 自动化部署与告警（消除手工）**

- 发布 Worker（`src/Ops/MarketData/deploy/publish-worker.ps1`），明确采用 Windows 服务（`install-service.ps1` + `install-watchdog.ps1`）还是计划任务；当前无生效服务，必须补齐。
- 新增调度脚本（如 `src/Ops/MarketData/schedule/register-sessions.ps1`）：按交易日历注册夜盘/日盘两个任务，动态解析交易日；任务执行 `run-marketdata-session.ps1`；收盘自动归档 + 自动 verify + 日终汇总。
- 监控告警：`/health`、`/metrics`、导入/归档 exit code、`marketdata_raw_dropped_total`、重连次数、BarsGap；沿用现有 Prometheus/Grafana 与 `write-marketdata-summary.ps1`。清理旧路径任务。

**P4-4 重连治理**

- 统计 4097/8193 的分布（分片、前置、时间），用 `MarketData:MdFronts` 前置池轮转与重连退避调参做对比实验。
- 排查 SimNow 测试前置的限流/会话策略；若测试环境无法稳定，评估使用券商实盘 MD 前置（只读行情）或商业行情源。
- 目标 SLO（建议）：单场队列丢弃 0；重连导致的数据缺口 ≤ 3 秒/次且每场不超过 3 次；或单场断线累计 < 10 秒；`/health` 交易时段内持续 200。
- 连续 10 个交易日自动运行 + 归档 + verify 全部通过后再判定“稳定”。

**验收**：新 live 分区含完整字段与完整性元数据；无人值守连续 10 个交易日 PASS 且自动归档；重连达到 SLO。

---

### 6.6 P5：派生数据与总验收（2–3 天）

1. `historical_bars_1m`：按 `JINSHUYUAN_TICK_IMPORT_PLAN.md` §9.3，用 `ChinaFuturesSessions` 划分 Night/Morning/Afternoon，`LastPrice` 聚合 OHLC，累计量差分得 volume/turnover，`trade_count` 标记未知；排除/标记集合竞价与收盘后快照；按 `source/exchange/trading_day`（或 instrument/day）写 Parquet 并纳入 coverage。
2. `HistoricalTickEventAdapter`：内存中把快照展开为 Quote/Depth/State/Trade 事件，供给现有 `MinuteBarAggregator` 等复用，不落盘。
3. 历史合约元数据目录：从 `symbols.json` 补 `tradingUnit`、`tickSize`、`tickValue`，缺失项记录到 quality 汇总，不伪造。
4. 端到端验收：给定合约+日期跨历史/live 查询；抽样对账（历史 vs 源 CSV、live vs 供应商同交易日重叠核对）；全量 verify；生成最终验收报告并更新文档。

**验收**：可通过统一 API 读取历史/live tick 与 1m K 线；抽样对账一致；全量 verify 通过。

## 7. 需要决策的事项

| # | 决策 | 推荐 | 影响 |
| --- | --- | --- | --- |
| 1 | InstrumentId 方案 | **身份不含 expiry**（expiry 作元数据），一次性迁移已有分区 | 避免 2020–2023 导入后返工；涉及 `InstrumentKey`/`InstrumentIdFactory` 与已有 426 个交易日重写 |
| 2 | 2026 H2 数据 | 向金数源购买/索取 2026-07~12 归档；否则书面接受 2026-07-01~12-16 缺口 | 决定“2020–2026 全部”能否成立 |
| 3 | live 字段范围 | 补齐 OHLC/结算/均价/涨跌停等 CTP 已有字段；2–5 档 live 可采集但历史无法回填，契约按 L1 兼容 | 影响 `CtpTickSnapshot`/事件契约/schema v2 改造量 |
| 4 | 已有 426 天是否重写 | 重写（磁盘/时间允许，一次解决 ID、空值、schema v2） | 约 1–2 小时计算 + 校验；需短暂避免并发读取 |
| 5 | live 行情源 | 先测 SimNow 前置池/重连参数，仍不稳定则评估券商实盘 MD 或商业源 | 决定 G3 稳定性能否达标 |
| 6 | 范围边界 | 确认无 CFFEX/期权、2020–2022 无 GFEX 是否可接受 | 验收标准口径 |

## 8. 总验收标准（对应原始目标）

1. **数据完整**：2020-01 至 2026-12 每个应交易日均存在分区（或已登记为无源缺口），每个交易日应有交易所齐全；`coverage.json` 记录完整性。
2. **校验一致**：全量 `Lake.Cli verify` 0 失败；分区行数/合约数/时间范围/会话覆盖符合清单。
3. **身份统一**：同一 `Exchange+Symbol` 在金数源历史与 live 中的 `InstrumentId` 100% 一致。
4. **语义统一**：两来源 schema 与字段语义一致；空值/质量位/序号/时间约定在文档与代码中一致；live 补齐 OHLC/结算/均价等字段。
5. **可统一读取**：`/api/v1/ticks`、`/api/v1/coverage` 可按合约+交易日读取历史与 live，`source=auto` 无缝切换且分页不重不漏。
6. **稳定采集**：连续 10 个交易日自动执行夜盘+日盘采集与归档，质量 PASS、队列丢弃 0、重连缺口满足 SLO、verify 全部通过。
7. **派生可用**：`historical_bars_1m` 与历史 tick 抽样对账一致，可供给回测/Agent。
8. **文档一致**：README/导入方案/API 状态与本报告结论同步修正；测试覆盖解析器、ID 对齐、归档合并与覆盖清单并发。

## 9. 原始证据位置

- 覆盖率清单：`C:\MarketData\lake\catalog\coverage.json`
- 数据分区：`C:\MarketData\lake\ticks\source=jinshuyuan\...`、`C:\MarketData\lake\ticks\source=live\...`
- 导入日志：`C:\MarketData\import\jinshuyuan-2024-2025*.log`、`jinshuyuan-2026H1*.log`
- 导入脚本：`C:\MarketData\import\run-jinshuyuan-*.ps1`
- 2026 H1 报告：`C:\MarketData\lake\reports\jinshuyuan-2026H1-quality-check.md`
- 会话记录：`C:\MarketData\validation\202612*\session-report.md`、`quality-report.md`、`logs\marketdata\*.log`
- 源归档：`C:\Works\Datas\FutAC_TickKZ_CTP_Daily_*`（78 个 RAR，止于 2026-06）
- 交易日历：`C:\Works\TradingStudio\src\Data\Reference\calendars\2026.json`
- 代码位置：`src\Server\MarketData\TradingStudio.MarketData.Archive.Parquet\`（`HistoricalTickRow.cs`、`HistoricalTickParquetStore.cs`、`LiveTickArchiver.cs`、`CoverageCatalog.cs`）、`src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\`、`src\Server\MarketData\TradingStudio.MarketData.Worker\WorkerArchiveService.cs`、`src\Server\MarketData\TradingStudio.MarketData.Api\Endpoints\MarketDataEndpoints.cs`、`src\Server\MarketData\TradingStudio.MarketData.Adapters.Ctp\FtdcMdSession.cs`、`CtpSymbolMapper.cs`、`src\Server\MarketData\TradingStudio.MarketData.Core\InstrumentIdFactory.cs`

## 10. 复现验证命令

> 导入进程正在占用 Lake CLI 构建输出文件时，直接运行已构建 DLL，不要重新 build 同一配置。

```powershell
# 覆盖率与校验（全量 verify 建议在导入暂停或完成后的只读窗口执行）
dotnet C:\Works\TradingStudio\src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\bin\Release\net11.0\win-x64\TradingStudio.MarketData.Lake.Cli.dll coverage --lake C:\MarketData\lake
dotnet C:\Works\TradingStudio\src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\bin\Release\net11.0\win-x64\TradingStudio.MarketData.Lake.Cli.dll verify --lake C:\MarketData\lake
```

DuckDB 抽样（与本次验证口径一致）：

```sql
-- 1) schema/行数对比：任选 live 与 jinshuyuan 各一文件 DESCRIBE
DESCRIBE SELECT * FROM read_parquet('C:/MarketData/lake/ticks/source=live/exchange=SHFE/trading_day=2026-12-18/ticks.parquet');

-- 2) live 字段空值率
SELECT avg((Open IS NULL)::INT) open_null,
       avg((Settlement IS NULL)::INT) settle_null,
       avg((Turnover IS NULL)::INT) turnover_null,
       avg((BidPrice2 IS NULL)::INT) bid2_null
FROM read_parquet('C:/MarketData/lake/ticks/source=live/exchange=SHFE/trading_day=2026-12-18/ticks.parquet');

-- 3) 历史深度 2-5 档是否为空
SELECT count(*) FILTER (WHERE BidSize2 > 0 OR BidSize3 > 0 OR BidSize4 > 0 OR BidSize5 > 0
                           OR AskSize2 > 0 OR AskSize3 > 0 OR AskSize4 > 0 OR AskSize5 > 0) deep_rows,
       count(*) total
FROM read_parquet('C:/MarketData/lake/ticks/source=jinshuyuan/exchange=SHFE/trading_day=2026-06-30/ticks.parquet');

-- 4) 跨源 InstrumentId 对齐（按 Exchange+Symbol 取一侧去重后对比）
WITH l AS (SELECT DISTINCT Exchange, Symbol, InstrumentId
           FROM read_parquet('C:/MarketData/lake/ticks/source=live/exchange=*/trading_day=2026-12-17/ticks.parquet')),
     h AS (SELECT DISTINCT Exchange, Symbol, InstrumentId
           FROM read_parquet('C:/MarketData/lake/ticks/source=jinshuyuan/exchange=*/trading_day=2026-06-30/ticks.parquet'))
SELECT count(*) overlap, count(*) FILTER (WHERE l.InstrumentId = h.InstrumentId) same_id
FROM l JOIN h USING (Exchange, Symbol);

-- 5) 检查 live 分区会话分钟覆盖
SELECT Exchange, count(DISTINCT InstrumentId) instruments,
       count(DISTINCT date_trunc('minute', ExchangeTimeUtc)) active_minutes
FROM read_parquet('C:/MarketData/lake/ticks/source=live/exchange=*/trading_day=2026-12-18/ticks.parquet')
GROUP BY Exchange ORDER BY Exchange;
```

日志核对：

```powershell
# 导入进度与失败
Select-String -Path C:\MarketData\import\*.log -Pattern 'FAILED'
Get-Content C:\MarketData\import\jinshuyuan-2024-2025.log -Tail 10
# 会话报告结果与重连
Select-String -Path C:\MarketData\validation\202612*\session-report.md -Pattern 'Result:|Reconnects:|BarsGap'
# 重连明细
Select-String -Path C:\MarketData\validation\20261218-day\logs\marketdata\*.log -Pattern 'event=3208'
```

## 11. 实施记录（2026-12-20）

### P0（已完成）

- `CoverageCatalogStore` 增加 `catalog/coverage.json.lock` 跨进程锁（60 秒超时）、唯一临时文件与原子替换，并补充并发/取消测试。
- 注册 `MarketData-Daily-Day`（08:40 触发，08:45–15:16）与 `MarketData-Daily-Night`（20:40 触发，20:45–次日 02:35）两个交互式计划任务，按 `src/Data/Reference/calendars/*.json` 判断交易日/夜盘休市，自动执行质量检查与 `archive-live`；旧 `MarketData-*-2026120x` 一次性任务已删除。说明见 `src/Ops/MarketData/schedule/README.md`。
- `run-marketdata-session.ps1` 改为加载全部年度日历文件。

### P1（已完成，兼容方案）

实施时采用**不重写 43 亿行历史分区的兼容方案**，见 [统一 Tick 数据契约](../tick-contract.md)：

- **合约身份**：`InstrumentIdFactory` 改为从规范化 `Symbol` 解析 4 位年月并固定合约月 15 日作为规范到期占位，实际到期日只作元数据。既有金数源分区 2988 个抽样 `(Exchange, Product, Symbol)` 与旧 ID 0 差异，因此历史数据无需重写；实时 CTP 映射自动得到相同 `InstrumentId`。
- **契约统一**：新增 `TickQualityFlags` 共享位定义；`JinshuyuanCsvParser` 与 `LiveTickArchiver` 改用同一枚举；live 空档深度 `NULL → 0/0`，无成交时 `Turnover NULL → 0.0`；`CtpMarketEventNormalizer` 允许 0 成交额/持仓；实时质量位不再直接按位或 `DataQuality`。
- **live 迁移**：新增 `Lake.Cli migrate-tick-contract --source live`，重写 16 个 live 分区（20,610,828 行），迁移后 live 与金数源重叠的 399 个 `(Exchange, Symbol)` 的 `InstrumentId` 100% 一致，live 深度空档 NULL 与无成交 Turnover NULL 均为 0。
- **测试**：新增合约身份/历史兼容/质量位映射/分区替换测试，全量 210 项通过。

### 仍待执行

- P2：统一读取 API（`/api/v1/ticks`、`/api/v1/coverage`、`source=auto`）。
- P3：恢复并完成 2025 剩余导入与 2020–2023 回补；获取 2026 H2 源归档。
- P4：live 补齐 OHLC/结算/均价字段、coverage 会话完整性、重连治理与 10 交易日浸泡。
