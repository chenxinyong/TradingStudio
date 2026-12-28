# MarketData Phase 1 Stage 2 实施报告 — MD-01 DuckDB 读写隔离与并发治理

- 日期：2026-12-28
- 分支：`feature/marketdata-reliability-v1`
- 依据：`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` **附录 J**（E.5 Stage 2）、V1.0 设计基线附录 I §I.5
- 状态：Stage 2 已完成（最小修改；未改 Raw/Bar 表结构、历史数据与生产配置）

## 1. 完成内容

| 设计项（附录 I §I.5） | 实现 |
| --- | --- |
| 分页短锁读取 | `DuckDbRawMarketDataStore` 新增 `ReadPageSize=2000`；`ReplayAsync`、`ReadMinuteBarsAsync`、`ReadDerivedBarsAsync` 每页在 `_gate` 内读取到内存数组后立即释放锁，再向调用方逐条产出；不再跨 `yield return` 长期持锁 |
| 无锁 checkpoint 缓存 | Store 新增 `LastCheckpointSequence`（OpenAsync 加载与每批 Commit 成功后更新）；Worker 健康循环改为读取该内存值，不再 `await GetCheckpointAsync` 等待 `_gate` |
| 归档移出健康主循环 | `MarketDataWorker` 改为通过 `RunArchiveTaskAsync` 后台单飞任务执行归档 + 质量报告：状态写入 `WorkerHealth`（`archiveState/archiveLastError`，失败时 `degradedReasons` 增加 `archiveFailed`）；失败只记录日志/健康/5 分钟重试退避，不终止采集、不推进游标；非周末无数据记录警告且不推进游标；停止时等待后台归档最多 10s |
| 宇宙刷新后台化 | `RefreshUniverseAsync` 从健康主循环移出，改为带 `_universeRefreshInProgress` 单飞保护的后台任务，异常只记录日志 |
| `LiveDerivedRebuild` 默认关闭 | `WorkerOptions` 与 Worker `appsettings.json` 默认值改为 `false`；启动配置日志可见（Stage 2 已有启动摘要） |
| 旧 `/api/bars` 保护 | `InProcessMarketDataConsumer.GetBarsAsync` 增加实例级并发信号量（2 并发）与 10s 超时：等待许可超时或查询超时抛出 `TimeoutException`；分页读取保证持锁时间受控 |
| 文档日志 | 保留 Stage 1 新增的归档阶段耗时/内存与恢复耗时日志；后台归档状态进入 `worker.json` |

## 2. 测试

- 更新 Stage 1 两个复现用例为修复后断言：
  - `PagedReplayEnumerationDoesNotBlockConcurrentRawWrite`：Replay 枚举暂停在页间时并发 Raw 写入在 5s 内完成；
  - `PagedReplayEnumerationDoesNotBlockCheckpointQuery`：Replay 枚举暂停时 `GetCheckpointAsync` 在 5s 内返回。
- 保留 Stage 1 其他 7 个 `KnownIssue_*`（checkpoint 语义、Depth 主键、归档覆盖/目录缺失、Router 队列满、序号缺口、五档 Depth 同序号）作为 Stage 3/4/后续修复前的复现基线。
- 构建：`dotnet build TradingStudio.sln --configuration Release --no-restore` **0 警告 0 错误**。
- 测试：`dotnet test TradingStudio.sln --configuration Release --no-build --no-restore` **261/261 通过**（Ctp 153、Api 23、Persistence.DuckDB 21、Archive.Parquet 13、Architecture 5；Risk 11、Client.Cli 18、Architecture 17）。

## 3. 未完成/留待后续事项

- M1-T8 混合负载压测（并发归档/查询/写入）以及真实规模内存/延迟测量尚未执行；阶段 3 完成后联合验证更合适；
- 旧 `/api/bars` 的并发/超时目前使用常量（2、10s），配置化项留待后续统一配置治理；
- 归档后台任务在真实整日会话中的行为（状态、重试、停止等待）需在下一次采集验证；
- `LiveDerivedRebuild=false` 仅修改仓库默认值，本机外部 `collector.json`/环境变量可覆盖，需在部署验证时核对启动日志生效值；
- 未改 Raw 表结构、checkpoint 算法（MD-02/Stage 3）与队列背压（MD-03/Stage 4）。

## 4. 下一步

进入 Stage 3（MD-02，附录 I §I.4）：`EventIndex/EventCount`、快照组原子入队、有界重排窗口 + 缺口超时、连续 checkpoint 同事务、`market_data_gaps` 表、SchemaVersion 2 兼容；先处理已知 `KnownIssue_*` checkpoint/Depth 用例。
