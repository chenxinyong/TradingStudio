# MarketData 专项整改 Phase 0 — 审计汇总与整改优先级

- 审计日期：2026-12-28
- 代码基线：`feature/marketdata-reliability-v1`（基于 `main @ 7b50906`；工作区另有尚未提交的 `src/Ops/MarketData/validate/run-marketdata-session.ps1` MD 登录超时统计修复）
- 任务书与执行计划：`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（由原 V1.0 任务书与执行计划合并）
- 执行范围：**仅 Phase 0 审计与基线建立**；未修改业务代码、未修改数据库、未删除/写入历史数据、未进入 Phase 1

## 1. Phase 0 交付物

| 任务 | 报告 | 状态 |
| --- | --- | --- |
| T0-01 项目结构审计 | [MarketData_Phase0_项目结构审计.md](MarketData_Phase0_项目结构审计.md) | 完成 |
| T0-02 行情链路审计 | [MarketData_Phase0_行情链路审计.md](MarketData_Phase0_行情链路审计.md) | 完成 |
| T0-03 并发与持久化审计 | [MarketData_Phase0_并发与持久化审计.md](MarketData_Phase0_并发与持久化审计.md) | 完成 |
| T0-04 数据模型审计 | [MarketData_Phase0_数据模型审计.md](MarketData_Phase0_数据模型审计.md) | 完成 |
| T0-05 测试与性能基线 | [MarketData_Phase0_测试与性能基线.md](MarketData_Phase0_测试与性能基线.md) | 完成 |
| 风险清单与优先级 | 本文件 | 完成 |

## 2. Phase 0 验收清单（对应任务书 5.3）

- [x] 项目结构梳理（11 生产项目 + 5 测试 + 1 基准，依赖关系与边界测试）
- [x] 完整行情链路追踪（按真实代码修正：CTP 回调 → `_ticks` Channel → 归一化 → Router → Raw/Bar Writer → DuckDB → Hub/Push → 归档）
- [x] 并发与持久化审计（同步原语清单、锁范围、临时实验验证、事务与 checkpoint）
- [x] 数据模型审计（事件唯一性、时间语义、序列、成交量差分、交易日/夜盘、版本）
- [x] 现有测试执行（252/252 通过，其中 MarketData 206；0 失败 0 跳过）
- [x] 性能基线建立（合成基准 + 2026-12-28 真实会话证据；未测量项已明确标注）
- [x] 历史问题状态复核（见第 4 节“修复状态区分”）
- [x] 风险分级（见第 3 节）
- [x] 整改优先级确认（2026-12-28 人工确认：现阶段最高优先级为 MarketData 采集稳定性与数据质量；见第 5、11 节）

## 3. 风险登记表

| ID | 风险/缺陷 | 等级 | 证据报告 | Phase 1–3 对应 | 状态 |
| --- | --- | --- | --- | --- | --- |
| R-01 | Replay/Read 异步枚举全程持有 DuckDB 全局 `_gate`，阻塞实时 Raw/Bar 写入；归档/派生重建/API 旧查询可触发 | **P0** | 并发 F-CON-01；行情链路 2.4/2.6 | MD-01 | 仍存在（临时实验已复现阻塞） |
| R-02 | Checkpoint 取批次最大 sequence，不是“连续已持久化”；同快照多事件跨批/多分片交错时可能漏事件且重启无法识别 | **P0** | 并发 F-CON-02；数据模型 D-02 | MD-02 | 仍存在；缺失败用例 |
| R-03 | CTP `_ticks` 队列满静默丢弃（`_dropped` 无监控）；Raw/Bar 队列满丢事件后靠异常→分片重连/Worker 退出，无背压、无缺口记录 | **P0** | 并发 F-CON-03；行情链路 A-01/A-07 | MD-03 | 仍存在 |
| R-04 | Raw 表 PK `(instrument_id,event_sequence,event_kind)` 与同快照多 Depth 事件（同 sequence/kind）冲突；重建去重也会丢 Depth | **P0**（潜在，当前 SimNow 2–5 档=0 未触发） | 数据模型 D-01 | MD-02/MD-06/数据模型修复 | 仍存在；已由代码与真实库只读查询确认 |
| R-05 | 归档文件先 Move 覆盖已有文件、后更新 Catalog，二者非原子；无启动一致性扫描/恢复；内部归档无跨进程锁 | **P0** | 并发 F-CON-05；行情链路 2.6 | MD-04 | 仍存在；无故障注入 |
| R-06 | 归档/质量报告在 Worker 健康主循环内联执行：期间不写健康、不响应 stop、不监控新鲜度；归档异常终止整个 Worker；非周末无数据也推进归档游标 | **P0** | 并发 F-CON-06；行情链路 2.6 | MD-04/MD-07 | 仍存在 |
| R-07 | 实时路径拒绝全部 `exchangeTime < previous` 的乱序/迟到行情，迟到修订实时不可达；迟到修订 volume=0 | **P1** | 数据模型 D-03；行情链路 A-04 | MD-05/MD-06 | 设计/需求冲突，待确认 |
| R-08 | `DataGap` 未使用、`DataQuality` 与 `HasGap` 语义重叠；缺失/丢包无持久化缺口记录 | **P1** | 数据模型 D-06 | MD-02/MD-05 | 仍存在 |
| R-09 | 缺少 `EventId/CorrelationId`；事件唯一性依赖 `(Instrument,Sequence,Kind)`，无内容去重；重连后 Raw 可能重复 | **P1** | 数据模型 D-04 | MD-02/MD-05 | 仍存在 |
| R-10 | `LiveDerivedRebuild=true` 默认值在每次分钟线 flush 重建当日派生线，全市场高负载危险；验证运行靠本地配置关闭 | **P1** | 并发 F-CON-04；项目结构 S-06 | MD-01/MD-06 | 配置隐患（未在真实全市场默认配置下压测） |
| R-11 | 可观测性缺口：无批次提交耗时/失败数、CTP tick 丢弃、hub dropped、聚合延迟、归档分阶段耗时/内存/校验失败、恢复耗时；日志缺少统一字段；健康无组件级状态 | **P1** | 行情链路 A-05/A-06；基线 5 | MD-07 | 仍存在 |
| R-12 | 健康主循环每 5s `GetCheckpointAsync` 也等 `_gate`；旧 `/api/bars` 直接读 Worker DuckDB 竞争 `_gate`；同进程 API `/api/v1` 与采集无 CPU/内存隔离 | **P1** | 并发 F-CON-06/F-CON-07 | MD-01 | 仍存在；无混合负载基线 |
| R-13 | 双归档路径（内部 `ParquetArchive` 与数据湖 `HistoricalTickParquetStore`）语义/格式/Catalog/校验不一致 | **P1** | 项目结构 S-02；并发 F-CON-05 | MD-04 | 设计待明确 |
| R-14 | 生产配置依赖外部本地 `collector.json`/环境变量，仓库默认值与全市场差异大；启动日志未打印 `LiveDerivedRebuild` 等生效开关 | **P1** | 项目结构 S-03/S-06 | MD-07/配置治理 | 仍存在 |
| R-15 | 交易时段外（含 08:55–09:00、20:55–21:00 集合竞价/盘前）快照静默丢弃；跨日夜盘首分钟累计量重置可能标缺口 | **P2** | 数据模型 D-07 | MD-05/MD-06 | 待业务确认 |
| R-16 | `TradeEvent.Quantity=0`、`Direction=Unknown`、`QuoteVolume` 实为成交额增量；`CtpEventPipeline` 未用于生产 | **P2** | 数据模型 D-05；项目结构 S-04 | 清理/文档 | 已知，非紧急 |
| R-17 | 启动恢复仅最近 2 天、整段读入内存逐合约重建；全市场有数据重启耗时/内存未测 | **P1（未验证）** | 行情链路 2.6；基线 4.4 | MD-02/MD-08 | 未测量，需专项验证 |
| R-18 | 归档内存未测：`LiveTickArchiver` 将每交易所当日全部行载入内存并整分区合并；10.6M 行耗 27m47s | **P1** | 基线 4.3 | MD-04/MD-08 | 部分实测（耗时有，内存无） |
| R-19 | 会话报告中文日志漏计（已定位并修复脚本，工作区待提交）；证据采集指标空值/零值不可区分 | **P2** | 基线 5 | 运维脚本修复 | 脚本已修复未提交 |

### 3.1 已修复 / 仍存在 / 未验证的区分

**本次审计前已经修复、不再作为当前缺陷的问题**
- `mdFronts` 多前置配置生效（2026-12-24/12/28 日志确认 3 个前置 `30011/30012/30013`）；
- `run-marketdata-session.ps1` 的 MD 登录超时中文日志漏计（本次工作区已修复并用真实日志验证为 1 次；尚未提交）；
- 2027 交易日历与调度器日历覆盖检查（Phase 0 之外的既有提交）；
- `/api/v1/ticks/latest`、五档推送（Depth=1/5）、`excludeQualityFlags` 等历史 P0 项已由既有提交完成；
- 2020–2023 金数源历史 Tick 导入及 PX405 交易日校验修复已完成（本次审计只读验证了 2026-12-28 实时库，未触碰历史数据）。

**当前仍存在**
- R-01 ~ R-14、R-16、R-18、R-19 中除“尚未触发”的 D-01 外均有当前代码与真实证据支持。

**尚未验证/需专项测试**
- R-04 五档 Depth 写入真实 DuckDB 的失败行为（代码可推导，但当前 SimNow 无 Depth 数据；需临时库单测/集成测试复现）；
- R-07 迟到行情的业务规则（需求文档 vs 当前拒绝策略）；
- R-10 默认 `LiveDerivedRebuild=true` 全市场真实负载影响；
- R-17 有历史数据全市场重启恢复耗时/内存；
- MD-08 故障注入与压力测试全部场景；
- DuckDB.NET 1.3.0 连接/事务/并发访问语义的第三方文档核对（当前代码用单连接+gate 串行化；Phase 1 决策前需核实）。

## 4. 关键修复方向（建议，不在 Phase 0 实施）

### Phase 1（P0）
1. **MD-01 读写隔离**：把归档移出健康主循环；对 `ReplayAsync`/`ReadMinuteBarsAsync`/`ReadDerivedBarsAsync` 改为短临界区分页/快照读，或独立只读连接/只读进程；旧 `/api/bars` 读 Worker DuckDB 增加超时/并发限制或改读独立库；`LiveDerivedRebuild` 全市场默认关闭。
2. **MD-02 持久化确认**：明确 Accepted/Persisted 状态；按快照/连续序列计算 checkpoint；批次失败不推进 checkpoint；持久化未完成序列/缺口；增加失败注入测试。
3. **MD-03 队列与背压**：建立 Channel 清单并统一满队列语义；CTP `_ticks` 丢弃计数接入健康/指标/日志；队列满优先背压或明确降级并记录完整性缺口；增加溢出测试。
4. **数据模型 D-01**：修复多档 Depth 事件唯一标识（事件级键含 Side/Level 或独立 EventId），同步 Raw PK、重建去重、Parquet 排序与测试。

### Phase 2（P1，供确认）
- MD-04 归档状态机（Pending→Writing→FileCommitted→CatalogCommitted→Verified）、临时文件、幂等重跑、启动一致性扫描/恢复、禁止静默覆盖有效文件、归档内存分片流式化；
- MD-05 重连状态机扩展（Authenticated/Resubscribing/CompletenessCheck）、缺口识别与 `DataGap` 持久化；
- MD-06 K 线重建一致性、迟到规则、算法/规则版本、实时与离线重建对比测试。

### Phase 3（P1）
- MD-07 指标/日志/组件级健康（连接、订阅、接入、队列、持久化、聚合、归档）；
- MD-08 故障注入与压力测试矩阵（CTP 断线/登录失败、Channel 满、DuckDB 写失败/读阻塞、进程崩溃、归档写入/Catalog/Hash 失败、重复/乱序/迟到 Tick、大规模归档）。

## 5. 建议整改优先级（供人工确认）

> **人工确认（2026-12-28）**：现阶段最高优先级为**保证 MarketData 实时采集的稳定性与数据质量**。先按任务书完成 Phase 1 的 MD-01、MD-02、MD-03 及质量门禁/可观测性相关修复；Strategy、Trading、Backtest、云端部署、Web/WPF、AI 等后续模块暂缓，需另行人工批准。

1. **P0-1（立即）**：MD-01 锁范围 + 归档移出健康循环 + `LiveDerivedRebuild` 默认关闭；
2. **P0-2**：MD-02 checkpoint 连续性/持久化确认；
3. **P0-3**：MD-03 队列溢出/CTP 丢弃可观测与背压；
4. **P0-4**：D-01 多档 Depth 唯一标识（为未来 5 档源数据做准备）；
5. **P0-5**：MD-04 归档文件/Catalog 一致性状态机与恢复扫描；
6. **P1**：MD-05/MD-06/MD-07/MD-08 与 R-17/R-18 测量。

## 6. 待人工确认的问题

1. 归档主路径是否收敛为数据湖 `source=live`（`LiveTickArchiver`）？Worker 内部 `ParquetArchive`（raw/bars）是否继续保留为二级备份？
2. 实时链路是否需要支持迟到/乱序行情修订，以及集合竞价/盘前快照（08:55–09:00、20:55–21:00）？
3. `LiveDerivedRebuild` 在全市场的默认策略：关闭、仅在收盘/归档时重建，还是保留实时重建？
4. 是否接受 Phase 1 的分阶段提交与回滚方式（每项独立提交、不改历史数据/数据库）？
5. 是否批准按上述优先级进入 Phase 1（先处理 P0-1~P0-3，再处理 D-01/MD-04）？

## 7. 本次审计产生的工作区变更

- 新增 `docs/tasks/MarketData_专项整改任务书_V1.0.md` 与 `MarketData_专项整改执行计划_V1.0.md`（后合并为 V1.1，现并入 `docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` 附录 J）
- 新增 `docs/reviews/` 下 5 份 Phase 0 报告 + 本汇总
- 既有未提交：`src/Ops/MarketData/validate/run-marketdata-session.ps1`（MD 登录超时统计修复）
- 未修改任何业务代码/配置/数据库/历史数据；临时并发实验位于 `%TEMP%\md-gate-exp`，不属于仓库产物
- 新分支：`feature/marketdata-reliability-v1`

## 8. 任务书二次核验（2026-12-28）

按 `docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（原任务书 V1.0）逐项复核 Phase 0：

| 任务书要求 | 核验结果 | 证据/差距 |
| --- | --- | --- |
| T0-01：项目、依赖、核心接口/实现、Worker 生命周期、CTP 会话、DuckDB、Parquet、后台任务、配置、测试覆盖 | 已覆盖 | 见项目结构审计 §2–§9；配置项默认值与生产差异已列明 |
| T0-02：按真实代码追踪 Callback→……→Archive，各阶段输入输出/线程/容量/背压/异常/丢弃/确认/释放/重启恢复 | 基本覆盖 | 见行情链路审计 §1–§3；全局停止/重启恢复已覆盖；Push 会话释放与 Hub 订阅释放仅有代码阅读证据，尚未做运行时故障验证 |
| T0-03：SemaphoreSlim/Lock/Channel/Task/CancellationToken/Connection/Transaction/Async 枚举/读写竞争/Checkpoint 时机/批量提交；重点 ReplayAsync 锁与归档影响 | 已覆盖 | 见并发与持久化审计 §1–§5；含临时程序复现 Replay 阻塞写入、Channel 清单、事务矩阵 |
| T0-04：MarketDataEnvelope/Raw Tick/Sequence/MinuteBar/DerivedBar/TradingDay/Exchange/Symbol/Product/SourceTimestamp/ReceiveTimestamp；9 项确认 | 已覆盖 | 见数据模型审计 §1–§4。说明：仓库没有独立 `DerivedBar` 类型，派生 K 线复用 `MarketBar`+`Resolution`；Raw Tick 对应 `RawMarketDataRecord`/`MarketDataEnvelope` |
| T0-05：测试数量/通过/失败/跳过/覆盖/未覆盖；性能基线 9 项指标；环境与数据规模 | 已覆盖（部分指标未测量，已如实标注） | 252/252 通过（MarketData 206）；基准与 2026-12-28 真实会话证据见基线报告。**仍未测/未埋点**：真实 Raw 批次提交延迟 P50/P95/P99（仅有合成基准）、真实 DuckDB 批次数/耗时、K 线聚合端到端落库延迟（仅有合成计算延迟 P99 2.1us）、归档按合约耗时、归档内存峰值、有数据全市场重启恢复耗时；Phase 1 需先补埋点/测试，不得估算填充 |
| Phase 0 只审计、不改业务代码/数据库/历史数据 | 符合 | 仅新增/更新 `docs/tasks`、`docs/reviews`、`docs/README.md`；工作区原有的 `run-marketdata-session.ps1` 修复是 Phase 0 之前遗留，未混入业务代码 |
| 历史问题状态区分（已修复/仍存在/未验证） | 已覆盖 | 见本文件 §3.1 |
| 风险分级、整改优先级确认 | 已覆盖 | 见 §3 风险登记表、§5 建议优先级；2026-12-28 已人工确认最高优先级为 MarketData 采集稳定性与数据质量（见 §11），具体 Phase 1 设计仍待评审 |
| §10.3 每阶段交付报告模板 | 需补充 | 见本文件 §9（按模板汇总 Phase 0） |
| §11 Git 管理：独立分支、分阶段提交、说明目的/影响 | 部分完成 | 已创建 `feature/marketdata-reliability-v1`；报告尚未提交、未推送；建议先提交 Phase 0 文档，脚本修复单独提交 |
| §12 文档交付清单（最终整改文档） | 部分完成 | MarketData 数据生命周期与 Phase 1 可靠性设计 V1.0 定稿已合并为 V1.0 设计基线**附录 I**（2026-12-28 确定，覆盖 Phase 1 MD-01/MD-02/MD-03；编码前按任务书 §14 完成 G1 实施批准）；`MarketData_归档恢复设计.md`、`MarketData_数据质量与监控设计.md`、`MarketData_运维与故障恢复手册.md` 尚未创建，应在 Phase 2/3 对应设计前补齐 |
| §14 停止条件 | 已识别 | MD-01 改变 DuckDB 访问架构、D-01 改变核心数据模型/Raw 存储主键均触发停止条件 1/2/5，进入 Phase 1 前必须提交设计并等待人工批准 |
| §15 第一阶段启动指令 | 符合 | 只执行 Phase 0；完成即停止，未自行进入 Phase 1 |

## 9. Phase 0 交付报告（按任务书 §10.3 模板）

```text
Phase: Phase 0 — 现状复核与基线建立
完成时间: 2026-12-28
代码基线: feature/marketdata-reliability-v1（基于 main @ 7b50906）+ 工作区未提交运维脚本修复
修改文件: docs/README.md；src/Ops/MarketData/validate/run-marketdata-session.ps1（Phase 0 前遗留，待单独提交）
新增文件: docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md 附录 J；docs/reviews/MarketData_Phase0_*.md（5 份审计 + 汇总）
删除文件: 无
主要问题: R-01 Replay/Read 长期持 DuckDB gate 阻塞写入；R-02 checkpoint 非连续持久化；R-03 CTP/Raw/Bar 队列溢出静默丢弃或触发退出；R-04 多档 Depth 同 sequence/kind 与 Raw PK 冲突（当前 SimNow Depth=0 潜在）；R-05 归档文件/Catalog 非原子；R-06 归档/质量报告阻塞健康主循环且归档游标可能跳过无数据交易日；R-07 实时拒绝迟到行情导致修订不可达；其余 P1/P2 见风险登记表
实施方案: 本轮只审计、未实施业务修复；Phase 1 计划见 §5 及任务书 MD-01~MD-03，先设计后获批实施
测试结果: dotnet test TradingStudio.sln -c Release --no-build：252/252 通过，0 失败 0 跳过（MarketData 206）
构建结果: dotnet restore + dotnet build -c Release：0 警告 0 错误（14.80s）
性能对比: 无历史基线可对比；建立当前基线（基准 + 2026-12-28 真实会话证据），详见测试与性能基线报告；未测项已标注
兼容性分析: 未修改数据模型/存储格式/数据库；新增文档与分支不影响运行代码
剩余风险: 见 §3 风险登记表；未测项（真实批次提交延迟、聚合端到端延迟、归档内存、有数据重启恢复等）需 Phase 1 补测
回滚方式: 仅文档与分支改动，可直接回退文档提交/删除分支；未触及生产数据
是否建议进入下一阶段: 建议在人工确认本报告与修复优先级后进入 Phase 1；先完成 Phase 1 设计文档并获批，再按 MD-01→MD-02→MD-03 小步实施
```

## 10. 下一步执行建议（等待批准）

> 配套执行计划已合并至 `docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J** 第二部分（含 Stage 0–8、A-01～A-08 补齐项、量化验收阈值、审批门与线上采集变更约束）；第三部分为下一步明确计划。 Phase 1 详细设计见 `docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 I**（V1.0 定稿，2026-12-28 确定；编码前需 G1 实施批准）。

1. **先提交/归档 Phase 0 成果**：在 `feature/marketdata-reliability-v1` 提交审计报告与任务书；既有 `run-marketdata-session.ps1` 修复单独提交，避免混合提交。不推送 `main`。
2. **人工评审**：确认 §6 的 5 个问题（归档主路径、迟到/盘前行情规则、`LiveDerivedRebuild` 策略、分阶段提交方式、Phase 1 优先级），并批准 Phase 1 范围。
3. **Phase 1 先设计后编码**（任务书 §10.2：识别问题→编写整改设计→等待人工确认→最小修改→测试→兼容性→报告→提交）：
   - 先按 V1.0 设计基线**附录 I**（覆盖 Accepted/Persisted、checkpoint、队列背压、MD-01 并发隔离、D-01 边界）完成设计与评审；
   - MD-01 涉及 DuckDB 访问架构调整、D-01 涉及 Raw 主键/核心数据模型，均触发任务书 §14 停止条件，**必须先获人工批准再改代码**；
   - 按 MD-01 → MD-02 → MD-03 顺序，每个整改项独立提交、独立测试/回滚方案；先补真实规模并发压测与故障注入用例，再实施最小修复；
   - 每项完成输出 §10.3 模板整改报告；Phase 1 完成后等待确认再进入 Phase 2（MD-04/MD-05/MD-06）。
4. **不进入 Phase 1 前的边界**：不修改数据库/历史数据、不改生产配置、不引入无法验证依赖、不扩大范围到 Risk/Strategy/Trading/Web 等模块；所有测试使用临时数据库/隔离副本。

## 11. 人工优先级确认记录

- 确认日期：2026-12-28
- 确认内容：**现阶段最高优先级为保证 MarketData 实时采集的稳定性与数据质量**；先对齐相关设计/任务书/审计文档，再推进 MarketData 专项整改 Phase 1（MD-01 读写隔离、MD-02 持久化确认与 checkpoint、MD-03 队列溢出和背压）及质量门禁/可观测性修复。
- 范围约束：Strategy、Trading、Backtest、云端 7×24、Web/WPF、AI 等后续阶段暂缓，需另行批准；不修改历史数据/生产数据库，不扩大整改范围。
- 待确认的具体设计：MD-01 的读写隔离与归档解耦方案、MD-02 的 checkpoint/持久化状态模型、MD-03 的队列满行为与背压策略、D-01 多档 Depth 唯一键方案（涉及 Raw 主键/核心数据模型，按任务书 §14 需先审批设计）。
