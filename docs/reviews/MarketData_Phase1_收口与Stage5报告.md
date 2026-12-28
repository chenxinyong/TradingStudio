# MarketData Phase 1 收口与 Stage 5 实施报告

- 日期：2026-12-28
- 分支：`feature/marketdata-reliability-v1`
- 依据：`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（P5 / E.5 Stage 5）、V1.0 设计基线附录 I
- 状态：Stage 1–5 代码与文档完成；**Phase 1 代码收口完成，真实交易日观察窗口待部署后执行（G3 条件项）**

## 1. Stage 5 完成内容

### 1.1 D-01 防护检查（不修改 Raw 主键）
- `CtpNormalizationRejection` 新增 `DepthEventKeyConflict`。
- `CtpMarketEventNormalizer` 在分配 Sequence 之前统计快照 2–5 档非零档位；当存在多个 Depth 档位时拒绝整个快照并计数（`Rejected++`），错误信息明确提示 D-01 防护，不再产生同 `(Sequence, Kind=Depth)` 的多事件写入 Raw 主键冲突。
- 测试：原 `EmitsDepthEventsForFiveLevels` / `KnownIssue_FiveLevelDepthSharesSequenceAndKind` 更新为 `RejectsMultiLevelDepthSnapshotDuringD01Protection`，验证多档快照被拒绝、事件为空；不修改现有 Raw 表主键/列。

### 1.2 质量运营验证
- `collect-marketdata-evidence.ps1` 与 `run-marketdata-session.ps1` 已用 Windows PowerShell 5.1 语法解析通过；
- 数据丢失类判定 `FAIL_DATA_LOSS`、阈值参数写入证据摘要与 `session-report.md`、MD 登录超时按 UTF-8 + 断开行计数、证据 Totals 对未观测指标输出 `missing` 与 `0` 区分；这些在 Stage 1 实现并保留；
- **尚未**部署新代码到真实采集会话做首个交易日的端到端证据采集验证（见第 3 节）。

### 1.3 Phase 1 收口报告（按任务书 §10.3 模板）

```text
Phase: Phase 1（MD-01 / MD-02 / MD-03）+ Stage 1–5
完成时间: 2026-12-28（代码与自测完成；真实交易日观察待执行）
代码基线: feature/marketdata-reliability-v1（基于 main @ 7b50906）
修改文件:
  src/Server/MarketData/Abstractions/{Events/MarketEventHeader.cs,Contracts/IRawMarketDataStore.cs,Storage/RawSnapshotWriteBatch.cs}
  src/Server/MarketData/Adapters.Ctp/{CtpMdMetrics.cs,CtpMarketDataSession.cs,CtpMdShardSet.cs,FtdcMdSession.cs,CtpMarketEventNormalizer.cs,CtpNormalizationRejection.cs}
  src/Server/MarketData/Storage/{RawMarketDataWriter.cs,RawMarketDataWriterMetrics.cs,MinuteBarWriter.cs}
  src/Server/MarketData/Observability/MarketDataMetrics.cs
  src/Server/MarketData/Consumer/InProcessMarketDataConsumer.cs
  src/Server/MarketData/Persistence.DuckDB/DuckDbRawMarketDataStore.cs
  src/Server/MarketData/Worker/{MarketDataWorker.cs,WorkerEventRouter.cs,WorkerHealth.cs,WorkerArchiveService.cs,WorkerOptions.cs,appsettings.json}
  src/Ops/MarketData/validate/{collect-marketdata-evidence.ps1,run-marketdata-session.ps1}
  src/Tests/Server/MarketData/{Persistence.DuckDB.Tests,Archive.Parquet.Tests,Ctp.Tests}（新增/更新测试）
  docs/reviews/MarketData_Stage1..4/MarketData_Phase1_收口*、docs/README.md
新增文件: RawSnapshotWriteBatch.cs、Stage1–4 与 Phase 1 收口报告
删除文件: 无业务文件删除（文档合并已在前序提交删除旧任务书/执行计划）
主要问题: R-01 锁阻塞、R-02 checkpoint 非连续、R-03 队列溢出、R-04 D-01 潜在主键冲突、R-06 归档阻塞健康循环、R-11 可观测性不足
实施方案:
  - Stage 1 最小埋点/质量门禁分级/9 个失败复现测试
  - Stage 2 MD-01 分页短锁、缓存 checkpoint、归档与宇宙刷新后台化、LiveDerivedRebuild 默认 false、旧 API 保护
  - Stage 3 MD-02 EventIndex/EventCount、RawWriter 快照重组/重排/缺口超时/连续 checkpoint、market_data_gaps、SchemaVersion 2
  - Stage 4 MD-03 CTP 丢弃健康降级+缺口、Raw/Bar 满队列不重连改为计数/降级、聚合异常隔离、Hub/Router 指标
  - Stage 5 D-01 防护检查、质量脚本验证、收口报告
测试结果: dotnet test TradingStudio.sln -c Release --no-build --no-restore：262/262 通过
构建结果: dotnet build TradingStudio.sln -c Release --no-restore：0 警告 0 错误
性能对比: 未完成真实规模混合负载/压测（M1-T8 等），已记录为观察窗口前置或 Phase 2 前补测项
兼容性分析: 未修改现有 Raw 表主键/列与历史数据；新增 market_data_gaps 表与 EventIndex/EventCount 可选字段，新 Raw 记录 SchemaVersion=2，兼容 EventCount=0 旧记录；旧 /api/bars 保留并加并发/超时保护
剩余风险: 见第 3 节
回滚方式: 分支内按 Stage 提交（0c2c66c、36ccf50、bc84401、973d0c9、本阶段提交）独立回滚；保留旧发布目录/配置；不触碰历史数据
是否建议进入下一阶段: 代码完成，建议先完成 1–2 个真实交易日部署观察（G3）后再进入 Phase 2
```

## 2. Phase 1 提交记录

| 提交 | 内容 |
| --- | --- |
| `b4e5949` | 文档合并、设计定稿为 V1.0 附录 I 与任务书/执行计划 V1.1 |
| `277b708` | 修复会话报告 MD 登录超时统计漏计 |
| `0c2c66c` | Stage 1 最小埋点、质量门禁与 9 个失败复现测试 |
| `36ccf50` | Stage 2 MD-01 读写隔离与健康循环解耦 |
| `bc84401` | Stage 3 MD-02 快照完整性与连续 checkpoint |
| `973d0c9` | Stage 4 MD-03 队列溢出与错误隔离 |
| 本次提交 | Stage 5 D-01 防护检查与 Phase 1 收口报告 |

## 3. 遗留风险与 Phase 1 关闭条件

1. **真实交易日观察窗口（G3 条件项）**：按执行计划 E.4.3，需部署新版本后观察 1–2 个完整交易日（日盘+夜盘），核对无数据丢失类事件、健康率 ≥98%、重连/MD 超时计数准确、归档校验通过、session-report/quality-report 与日志一致。当前仅完成代码与测试，尚未部署执行；**Phase 1 代码收口，运营验收待该窗口完成后正式关闭**。
2. **Raw 异步背压未实现**：MD-03 采用受控丢弃回退（计数 + 健康降级 + MD-02 缺口超时），尚未实现设计中的 `NormalizedSnapshot` 整组原子入队/异步等待；若真实观察出现 RawDropped，应优先补做。
3. **D-01 多档 Depth**：当前对多档 Depth 快照采取拒绝防护（`DepthEventKeyConflict`），若未来 CTP 源提供多档数据会导致这些快照被拒绝而非写入，需另行审批 Raw 主键/事件键方案后实施真正支持。
4. **混合负载压测/M1-T8**：真实规模（并发归档+查询+写入）压测未完成，归档后台任务与旧 API 保护的真实会话表现需在观察窗口验证。
5. **资产/指标细节**：`market_data_gaps` 尚无查询 API/报告；`raw.reorder.depth` 仍为占位 0；旧 `WriteRawBatchAsync` 直接调用保留 legacy checkpoint 语义（Worker 已改用新快照批次接口）；既有 `KnownIssue_*`（Depth 主键直写、归档覆盖/目录缺失、旧直接 store checkpoint）为后续 Phase 2/3 基线。
6. **部署注意**：`LiveDerivedRebuild=false` 仅在仓库默认值生效，本机外部 `collector.json`/环境变量可覆盖，部署时需核对启动日志实际生效值；不直接推送 `main`，发布遵循执行计划 E.7。

## 4. 建议

- 不要直接进入 Phase 2；先按 E.7 在收盘后部署本分支版本，完成 1–2 个交易日观察窗口并输出观察记录，G3 确认后再启动 Phase 2（MD-04/MD-05/MD-06）。
- 观察期间重点：`ctpDropped`、`raw/bars.dropped`、`archiveState/archiveLastError`、`raw/bars.last_commit.timestamp_seconds`、健康率、重连、MD 登录超时、session-report 与归档校验。
