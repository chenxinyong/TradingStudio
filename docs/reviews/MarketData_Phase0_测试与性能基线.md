# MarketData 专项整改 Phase 0 — T0-05 测试与性能基线

- 审计日期：2026-12-28
- 代码基线：`feature/marketdata-reliability-v1`（`main @ 7b50906` + 未提交运维脚本修复）
- 测试/基准对象：`TradingStudio.sln`（重点 `src/Server/MarketData`、`src/Tests/Server/MarketData`、`src/Benchmarks/MarketData`）
- 所有数据来自本次实际执行或 `C:\MarketData\validation\20261228-day` 真实会话证据；未测量项明确标注“未测量”，没有用估算数字填充。

## 1. 执行环境

| 项目 | 值 |
| --- | --- |
| 操作系统 | Microsoft Windows 11 家庭版 中文版 10.0.26300 |
| CPU | Intel Core Ultra 7 155H（16 核 / 22 逻辑处理器） |
| 内存 | 31.5 GB |
| .NET SDK | 11.0.101 |
| 解决方案 | `TradingStudio.sln`（MarketData 11 个生产项目、5 个 MarketData 测试项目、1 个基准项目） |
| 基准运行时间 | 2026-12-28（本机，Release，默认 200,000 次操作；raw-writer 50,000、raw-replay 20,000） |
| C 盘剩余空间（审计时） | 约 393.1 GB |

## 2. 构建与测试基线

### 2.1 构建

```text
dotnet restore TradingStudio.sln
→ 所有项目均是最新的，无法还原

dotnet build TradingStudio.sln --configuration Release --no-restore
→ 已成功生成。0 个警告，0 个错误。已用时间 00:00:14.80
```

### 2.2 测试

命令：`dotnet test TradingStudio.sln --configuration Release --no-build --no-restore`

| 测试项目 | 总数 | 通过 | 失败 | 跳过 | 耗时 |
| --- | ---: | ---: | ---: | ---: | ---: |
| `TradingStudio.MarketData.Ctp.Tests` | 151 | 151 | 0 | 0 | 4 s |
| `TradingStudio.MarketData.Api.Tests` | 23 | 23 | 0 | 0 | 4 s |
| `TradingStudio.MarketData.Persistence.DuckDB.Tests` | 16 | 16 | 0 | 0 | 2 s |
| `TradingStudio.MarketData.Archive.Parquet.Tests` | 11 | 11 | 0 | 0 | 2 s |
| `TradingStudio.MarketData.Architecture.Tests` | 5 | 5 | 0 | 0 | 379 ms |
| **MarketData 小计** | **206** | **206** | **0** | **0** | — |
| `TradingStudio.Risk.Tests`（非本次范围） | 11 | 11 | 0 | 0 | 51 ms |
| `TradingStudio.Client.Cli.Tests`（非本次范围） | 18 | 18 | 0 | 0 | 749 ms |
| `TradingStudio.Architecture.Tests`（非本次范围） | 17 | 17 | 0 | 0 | 967 ms |
| **解决方案合计** | **252** | **252** | **0** | **0** | — |

> 历史说明：审计前若干轮中出现过 Ctp 测试偶发时序失败（单跑/全量重跑通过），本次连续运行全部通过。

### 2.3 覆盖的核心功能

- CTP：归一化（含五档 Depth、交易日/时段/乱序拒绝、日历版本）、合约映射、前置环境/池、分片索引、订阅批次执行与超时、重连控制器与退避、ShardReconnectTracker、StaleTickWarningGate、Worker 选项/配置加载/主机端点、Worker 恢复/归档/订阅计划、指标/日志/探针。
- 聚合：分钟 K 线聚合、迟到修订、累计量重置、派生分辨率聚合、从 Raw 重建分钟线、DerivedBarRebuilder、跨交易日/夜盘。
- 存储：DuckDB Raw 写入/重放顺序、checkpoint 重开/不回归、Writer 排空与背压丢弃、分钟线 UPSERT/修订、Replace 区间、派生重建与重建保护其他合约、重建与实时一致性、跳过重复 Raw。
- 归档：Parquet Raw/Bar 往返、Schema 中性、损坏检测、数据湖 Live 分区合并/质量位、Coverage Catalog 并发写/幂等/外部锁等待。
- API/推送：`/api/v1` 历史查询、认证、事件总线、Push 服务、旧 API、归档 bars 读取。

### 2.4 未覆盖的核心场景（缺口）

| 场景 | 现状 |
| --- | --- |
| CTP 原生回调/真实前置集成 | 无自动化测试；`FtdcMdSession` 无单元测试；SimNow 仅人工/工具验证 |
| CTP tick Channel 满、静默丢弃、连续拒绝触发重连 | 无直接测试；`CtpEventPipeline` 测试不覆盖生产 `FtdcMdSession` 队列 |
| Replay/Read 持锁对并发写入的阻塞 | 本次审计用**临时程序**验证（见并发报告），仓库内无自动化测试 |
| 多分片共享 sequence 下 checkpoint 连续性 | 无测试（现有测试仅单 writer 连续序列） |
| 五档 Depth 写入 DuckDB Raw（PK 冲突） | 无测试；归一化测试只验证事件生成 |
| 进程崩溃/强杀后的恢复与缺口识别 | 无故障注入测试（仅有正常重启/重开测试） |
| DuckDB 提交失败/事务回滚/磁盘满 | 无故障注入测试 |
| 归档文件 Move 后、Catalog 更新前崩溃 | 无故障注入测试；`ParquetArchive` 只测正常往返与损坏校验 |
| 数据湖归档中断恢复 / coverage.json 与 Parquet 不一致扫描 | 无测试 |
| 队列溢出后 Worker 的健康/退出/恢复行为 | 无测试（仅测试 Writer 丢弃计数） |
| Worker 健康主循环被归档/重建阻塞 | 无测试 |
| 真实规模重启恢复耗时/内存 | 无基准；仅本次空库启动 1.5s/0 根的记录 |
| 实时 K 线聚合延迟 P50/P95/P99 | 未埋点，无法从现有指标/证据提取 |
| 归档内存峰值/按交易所耗时 | 未采集（现有仅总耗时） |

## 3. 基准测试基线

命令：`dotnet run --project src/Benchmarks/MarketData/TradingStudio.MarketData.Benchmarks/TradingStudio.MarketData.Benchmarks.csproj --configuration Release -- 200000`

| 基准 | 操作数 | 吞吐量 | P50 | P95 | P99 | P99.9 | 分配/操作 | GC (Gen0/1/2) |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| snapshot-enqueue-struct | 200,000 | 2,079,034/s | 0.300 us | 1.100 us | 2.500 us | 6.700 us | 0.0 B | 0/0/0 |
| snapshot-enqueue-class | 200,000 | 2,948,978/s | 0.200 us | 0.900 us | 2.100 us | 4.700 us | 0.0 B | 0/0/0 |
| snapshot-enqueue-ring | 200,000 | 10,795,639/s | 0.100 us | 0.100 us | 0.100 us | 0.200 us | 0.0 B | 0/0/0 |
| minute-aggregation | 200,000 | 975,014/s | 0.900 us | 1.600 us | 2.100 us | 6.800 us | 32.1 B | 0/0/0 |
| logging-disabled | 200,000 | 23,493,205/s | 0.000 us | 0.100 us | 0.100 us | 0.100 us | 0.0 B | 0/0/0 |
| raw-writer | 50,000 | 39,014/s | 21,499.5 us（21.5 ms/批） | 107,512.5 us（107.5 ms） | 110,223.2 us（110.2 ms） | 110,223.2 us | 0.0 B（不统计 store） | 0/0/0 |
| raw-replay | 20,000 | 108,194/s | — | — | — | — | — | — |

说明：
- 基准 JSON 输出路径：`src/Benchmarks/MarketData/TradingStudio.MarketData.Benchmarks/bin/Release/net11.0/market-data-benchmarks.json`（bin 目录不提交）。
- `raw-writer` 使用临时 DuckDB、单合约、50,000 条合成 Trade 事件、批大小 2,000、flush 10s；P50/P95/P99 为**每次 DuckDB 批量提交耗时**（由 `TimedRawStore` 测量），共 25 批。吞吐 39,014 events/s 是单线程合成基准值，不代表全市场多分片真实混合负载。
- `raw-replay` 为单合约 20,000 条连续 Trade 事件一次性重放；P50/P95/P99 未实现（结果中为 0），仅吞吐可用。
- 未出现 `PERFORMANCE GATE:` 失败输出；因命令经管道输出，未单独捕获基准进程退出码。门禁阈值见 `PerformanceGate.cs`（例如 snapshot-enqueue-struct P99 ≤ 20us、minute-aggregation P99 ≤ 1000us、raw-writer batch flush P99 ≤ 1000ms）。

## 4. 真实会话性能基线（2026-12-28 日盘，`20261228-day`）

数据来源：`C:\MarketData\validation\20261228-day\evidence\summary.md`、`samples.jsonl`（1,552 个采样，约 15 秒间隔）、`logs/marketdata/marketdata-20261228.log`、`orchestration/session.log`、`archive-console.log`、`session-report.md`、`quality-report.md`；以及对该目录 `data/market.duckdb` 的只读统计。

### 4.1 会话概况

| 指标 | 实测值 |
| --- | --- |
| 会话窗口 | 08:46:04 Worker 启动；08:47:26 健康；09:00 开盘至 15:00/15:15 收市；15:16:00 停止；15:16:08 Worker 退出 |
| 启动到健康 | 约 81 秒（08:46:05–08:47:26）；其中 TD 发现约 18s、恢复+注入约 3s、连接/订阅约 60s |
| 启动恢复 | 空库：恢复范围最近 2 天，`重建 0 根分钟 K 线`，耗时约 1.3s；Hydrate 约 2s；有数据的真实重启耗时**未测量** |
| 分片/订阅 | 8/8 分片；852 合约；3 个前置 |
| 健康采样 | 1,552 个采样，健康 1,521，健康率 **98.0%**；无重启（segments=1） |
| 重连 | 26 次（全部自动恢复）；日志实际 1 次 `MD 登录超时`（14:50:31 分片 3，8 秒后重连完成），但旧版 session-report 误记 0（工作区已修复脚本，见第 5 节） |
| 队列峰值 | Raw **1,527 / 100,000**（10:02:32 采样）；Bars **65 / 10,000**（14:05:05 采样） |
| 丢包 | RawDropped 0、BarsDropped 0、PushDropped 0、Rejected 0（证据汇总） |
| Tick 接收 | 7,248,018 条 |
| Raw 写入 | 21,744,054 条事件（最终排空日志）；DuckDB 文件 3,631,230,976 字节（约 3.38 GiB，含索引/临时空间） |
| 分钟线 | 写入 163,639 条（质量报告 BarsTotal=163,639，BarsComplete=163,639，**BarsGap=2,707**，比例 1.65%） |
| 派生 K 线 | 本次运行 `LiveDerivedRebuild=false`，`market_bars_derived` 行数 0 |
| 事件类型 | Trade=7,248,018、Quote=7,248,018、InstrumentState=7,248,018、Depth=0 |

### 4.2 吞吐与延迟（由 15 秒采样差分计算，非高频直方图）

| 指标 | 中位数 | P95 | 最大值 | 说明 |
| --- | ---: | ---: | ---: | --- |
| Tick 接收速率 | 447.3 条/s | 640.8 条/s | 1,159.1 条/s | 相邻 15s 采样差分，包含开收盘边界；峰值可能被 15s 窗口平滑 |
| Raw 写入速率（`RawWritten` 差分） | 1,334.6 条/s | 1,952.2 条/s | 3,322.0 条/s | 同上；每快照约 3 事件 |
| Bar 写入速率 | 1.5 条/s | 34.6 条/s | 50.5 条/s | flush/重连后批量写造成尖峰 |

### 4.3 归档与质量检查耗时

| 步骤 | 实测/证据 | 备注 |
| --- | --- | --- |
| 质量检查（`check-marketdata.py`） | `session.log`: 15:18:29 collector 退出，15:18:43 quality exit 0 | 约 14 秒；Result=PASS |
| 数据湖 live 归档（`lake-cli archive-live`） | 15:18:43 后开始，15:46:30 退出 | **约 27 分 47 秒**；6 个交易所分区、10,645,413 行、85,221,521 字节（约 81.3 MiB）；含读取 Worker DuckDB 全部合约 Raw + 合并已存在的周五夜盘分区（3,397,395 行）+ 写 6 个 Parquet |
| 归档内存峰值 | **未测量**（证据未采集进程工作集） | 需在 Phase 1/2 增加测量；`LiveTickArchiver` 将每个交易所当日全部行载入内存，`HistoricalTickParquetStore.WriteAsync` 还会读入已有整分区合并 |
| 内部 `ParquetArchive` 归档（00:30 定时） | 2026-12-28 日盘验证会话未触发（Worker 15:16 已停止） | 无真实全天运行数据；测试覆盖往返/校验 |
| Worker 内 `DailyQualityService` | 未在本次日盘会话执行（需 00:30 归档分支） | 有单元测试；真实耗时为 0（未触发） |

### 4.4 重启恢复

| 项 | 实测 |
| --- | --- |
| 空库启动恢复 | 约 1.3 秒（08:46:22.27–08:46:23.57），重建 0 根分钟 K 线 |
| 活跃分钟注入 | 约 2 秒（08:46:23.57–08:46:25.58） |
| 有历史数据的全市场重启恢复时间 | **未测量**（需要在隔离副本/测试环境验证，不在生产数据上做破坏性试验） |

## 5. 测试与证据质量问题（本次审计发现）

1. **会话报告 MD 登录超时漏计**：`run-marketdata-session.ps1` 原有 `Select-String -Pattern "MD 登录超时"` 在 Windows PowerShell 5.1 下按 ANSI 解码 UTF-8 中文日志，匹配恒为 0；且原关键字在“断开行”和“重连完成行”各出现一次，即使编码正确也会重复计数。工作区已修改（显式 UTF-8 读取、仅匹配 `已断开.*MD 登录超时`），用 2026-12-28 真实日志验证得到正确值 1。该修改尚未提交，属于本次 Phase 0 之外的既有修复。
2. **指标空值与零值不可区分**：`collect-marketdata-evidence.ps1` 对未观测到的 OTel 计数器输出空（如降采样摘要中 Rejected/RawDropped/BarsDropped 为空），而计数为零与指标缺失在报告里无法严格区分；建议导出端显式将不存在视为 0 或补充 `metric_present` 标记。
3. **缺少延迟直方图**：无 Raw 批次提交耗时、K 线聚合延迟、健康循环延迟、归档分阶段耗时的指标/日志；当前只能依赖 15s 采样差分，精度不足。
4. **无故障注入/压测报告**：MD-08 所需场景（队列满、DuckDB 写失败、归档 Move 后崩溃、Catalog 失败、Hash 失败、进程强杀恢复等）当前均无自动化测试或实测记录。

## 6. 基线结论

- 正确性基线：当前解决方案 0 警告 0 错误，MarketData 206 个测试全部通过；2026-12-28 日盘真实采集 7.25M Tick、21.74M Raw 事件、无丢弃，队列峰值远低于容量但已有明显增长（Raw 1,527 / Bar 65）。
- 性能基线：合成基准下快照入队/聚合/日志路径均满足现有性能门禁；Raw Writer 合成吞吐约 39k events/s，真实全市场平均约 1.3k events/s（峰值 3.3k events/s）；live 归档 10.6M 行耗时约 28 分钟，内存未测。
- 主要缺口：并发读写隔离、checkpoint 连续性、队列溢出治理、归档一致性、迟到/多档数据模型、可观测性指标与故障注入测试（详见其余审计报告及 Phase 0 汇总）。
- 建议进入 Phase 1 前先由人工确认本基线报告与问题定级，尤其是 D-01（多档 Depth 唯一键）与 F-CON-01/F-CON-02/F-CON-03 的修复方案。
