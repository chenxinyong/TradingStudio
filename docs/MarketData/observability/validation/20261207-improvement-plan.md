# 2026-12-07 全市场测试问题改进计划

- 输入：
  - [20261207-log-analysis.md](20261207-log-analysis.md)
  - `C:\MarketData\validation\20261207\fullmarket-summary.md`
  - `C:\MarketData\validation\20261207\quality-report.md`
- 当前生产建议：继续使用 2 合约或活跃合约子集，暂不启用 852 全市场自动订阅。
- 目标：下一轮全市场测试达到 30 分钟无重连、分钟线队列不增长、日线可解释。
- 实施状态（2026-12-07）：P0-1/P0-2/P0-3 和 P1-1～P1-5 已完成；
  全量测试 169 通过；8 分片、852 合约的实盘稳定性验证待下一交易日执行。
- P1 验证记录：
  - Release 构建 0 警告 / 0 错误；
  - 169 项测试通过（架构 5、归档 4、API 12、DuckDB 16、CTP/Worker 132）；
  - 采集器用本地模拟服务验证了重启分段（2 个 segment、识别 1 次重启）
    和 `-AllowUnreachableAtEnd` 的 `PASS_EXPECTED_STOP`；
  - `market_instruments` 写入/过滤查询和 `/api/instruments` 已有自动化测试；
  - 夜盘 2 合约冒烟通过：20,298 Raw 事件、62 根 1min K 线、0 缺口/丢弃；
  - TD 合约查询大小写问题已定位并修复：SHFE `rb2701`/`au2702` 小写可查，
    大写返回 0；查询候选现在同时尝试原始大小写；
  - `start-local-collection.ps1` 新增 `-FullMarket`，默认 8 分片、Batch=50、
    Timeout=60s、Stagger=2000ms、`LiveDerivedRebuild=false`；
  - 优雅停止与 8 分片全市场实盘验证仍需下一交易时段确认。

## 1. 问题清单

| ID | 问题 | 证据 | 影响 | 优先级 |
| --- | --- | --- | --- | ---: |
| P0-1 | 4 个 MD 分片、每片 200+ 合约，订阅超时/断线 | 22 次重连；13 次 15 秒订阅超时；205/223/224 合约 | 全市场行情缺口、质量下降 | P0 |
| P0-2 | 分钟线写入时逐合约重建整个交易日派生线 | 分钟线队列 152→5,999；`MinuteBarWriter` 每次 Flush 重建 | 全市场分钟线积压、日线不完整 | P0 |
| P0-3 | 新鲜度告警不区分休市/会话边界 | 10:30 出现 902 秒误报；全市场 54 次告警 | 告警噪声，掩盖真实缺口 | P0 |
| P1-1 | 订阅计划逐条打印 852 行 | 午餐日志 980 行信息 | 日志难读、磁盘/IO 浪费 | P1 |
| P1-2 | 数据库只有数字 InstrumentId，没有合约映射 | `instruments.csv` 需额外生成 | 数据使用门槛高 | P1 |
| P1-3 | 采集器不识别进程重启和预期停机 | 收盘采集任务退出 1，`WARN_NO_TICKS` 误判 | 收盘总结误报 | P1 |
| P1-4 | 强制停止没有排空/停止日志 | 12:22/14:45/15:06 强制停止 | 数据完整性证据不足 | P1 |
| P1-5 | 重连汇总不足 | 22 组断开/重连/基线重置分散 | 排查成本高 | P1 |
| P2-1 | 派生线不是增量聚合 | 当前为全量重建 | 长期性能瓶颈 | P2 |
| P2-2 | 全市场日线回补工具缺失 | 仅 rb/au 重建 | 全市场日线不可直接用 | P2 |
| P2-3 | 缺少全市场自动降级 | 依赖人工触发 5,999 阈值 | 无人值守风险 | P2 |

## 2. P0 改进方案

### 2.1 P0-1：订阅稳定性

**代码位置**

- [FtdcMdSession.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/FtdcMdSession.cs)：
  - 默认超时 15 秒；
  - 一个 `CancellationTokenSource` 覆盖所有批次（第 169～196 行）；
  - 每批 `SubscriptionBatchSize`，当前 100。
- [CtpMarketDataSession.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/CtpMarketDataSession.cs)：构造函数未暴露订阅超时。
- [WorkerOptions.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerOptions.cs)：只有 `SubscriptionBatchSize`。
- [MarketDataWorker.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs)：分片创建和重连恢复。

**改造**

1. 新增配置：

```json
"MarketData": {
  "MdShards": 8,
  "SubscriptionBatchSize": 50,
  "SubscriptionTimeoutSeconds": 60,
  "SubscriptionBatchStaggerMilliseconds": 2000
}
```

2. `FtdcMdSession` 超时改为**每批独立计时**，而不是整个请求共用一个 15 秒计时器；
3. 每个分片启动订阅时错峰，例如 `shardIndex * 2s`；
4. 重连恢复也使用更小批次和错峰，避免所有分片同时冲击前置；
5. 增加指标/日志：
   - 每批合约数、耗时、成功/超时；
   - 每分片订阅超时次数；
   - 重连后恢复耗时。

**首轮配置建议**

| 参数 | 当前 | 建议 |
| --- | ---: | ---: |
| `MdShards` | 4 | **8** |
| 每片合约数 | 200～224 | 约 100～110 |
| `SubscriptionBatchSize` | 100 | 50 |
| 订阅超时 | 15 秒/全部 | 每批 30～60 秒 |
| 启动错峰 | 无 | 每片 2 秒 |

**验收**

- 852 合约、8 分片，连续 30 分钟无重连；
- 订阅超时为 0；
- 每分片合约数差异不超过 10%；
- 若 SimNow 限制 8 会话，回退到 6 分片或活跃合约子集。

### 2.2 P0-2：分钟线派生重建解耦

**代码位置**

- [MinuteBarWriter.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Storage/MinuteBarWriter.cs) 第 176～213 行：
  - 每次 Flush 对每个合约、每个交易日调用 `RebuildTradingDayAsync`；
  - 全市场每分钟 852 根分钟线时，会触发大量全交易日重建。

**改造**

1. 新增配置：

```json
"MarketData": {
  "LiveDerivedRebuild": false
}
```

2. `LiveDerivedRebuild=false` 时：
   - `MinuteBarWriter` 只写 `market_bars_1m`；
   - 不再在每分钟线批次后重建派生线；
   - 派生线在以下时机生成：
     - 收盘后显式重建；
     - API 查询时按需计算/缓存；
     - 后续增量聚合服务。
3. 2 合约稳定模式可保留 `LiveDerivedRebuild=true`；全市场默认关闭。
4. P2 阶段实现增量派生聚合，替代全量重建。

**验收**

- 852 合约全市场连续 30 分钟，分钟线队列深度 < 1,000 且能回落到 0；
- `marketdata_bars_dropped_total` 保持 0；
- 收盘后 rb/au 以及全市场可按需重建日线。

### 2.3 P0-3：新鲜度告警会话感知

**代码位置**

- [MarketDataWorker.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs) 第 535～554 行；
- [InstrumentFreshnessTracker.cs](../../../../src/Server/MarketData/TradingStudio.MarketData.Worker/InstrumentFreshnessTracker.cs)。

**改造**

1. 记录当前 `SessionId`/会话开始时间；
2. 休市期间不累计 stale 时间；
3. 每个交易节开始后的前 60 秒为宽限期，不触发全局无行情告警；
4. 告警区分：
   - 全局无 Tick；
   - 单个分片无 Tick；
   - 单合约过期；
5. 对同一分片/合约的告警做 1～5 分钟去重。

**验收**

- 10:30、13:30 等开盘边界不再误报 902 秒；
- 重连真实缺口仍能告警；
- 告警数量从 54 条降到可解释的个位数/分片级。

## 3. P1 改进方案

### 3.1 日志降噪

- 订阅计划逐条日志改为 Debug；
- Information 只输出：

```text
订阅计划：852 个合约，4 个分片，分布=[224,205,223,200]。
```

- 重连增加一条汇总：

```text
分片 1 重连完成：reason=8193，合约=205，断线=2.1s，恢复=1.8s。
```

### 3.2 合约映射

- 增加 `market_instruments` 表或 `GET /api/instruments`：
  - `instrument_id`、`symbol`、`exchange`、`product`、`expiry`；
- Worker 启动时把当日 universe 元数据写入数据库；
- 数据查询不再依赖手工生成 `instruments.csv`。

### 3.3 采集器与收盘报告

- 采集器识别 Worker 重启：
  - 计数器下降时开启新 segment；
  - 汇总按 segment 计算，避免跨进程负增量；
- 增加 `-ExpectedStopAt` 或 `-AllowUnreachableAtEnd`：
  - 收盘停止 Worker 后，最后不可达不再判失败；
- 收盘报告直接读取 `quality-report.md` 和 `final-report.md`，不依赖采集器最终健康状态。

### 3.4 优雅停止

- 收盘处理不要直接 `Stop-Process -Force`；
- Worker 增加停止标记日志：
  - `开始排空 Raw/分钟线队列`；
  - `排空完成，停止 CTP`；
- 最终脚本优先优雅停止，超时才强制。

## 4. P2 改进方案

1. **增量派生聚合**
   - 维护每合约/周期当前 Bar；
   - 分钟线完成时只更新受影响周期；
   - 不再全量重建整个交易日。

2. **全市场日线回补**
   - 增加按 universe 批量 rebuild 工具；
   - 支持 `--trading-day`、交易所/产品过滤、并行度；
   - 收盘后统一生成日线并输出覆盖率。

3. **自动降级**
   - 分钟线队列 > 2,000 持续 1 分钟：暂停派生重建/降低订阅；
   - 分片重连 > 5 次/10 分钟：降低该分片合约数或告警；
   - 自动回退到活跃合约子集，而不是等人工发现 5,999。

## 5. 分阶段执行计划

### Phase 0：立即（下一交易日前）

- 生产保持 2 合约或活跃合约子集；
- 不启用 852 全市场；
- 把本次日志、质量报告、全市场总结归档；
- 在 `appsettings.json` 增加 P0 配置项骨架。

### Phase 1：P0 代码与验证

1. 订阅超时/批次/错峰改造；
2. `LiveDerivedRebuild` 开关；
3. 新鲜度告警会话感知；
4. 单元测试 + 2 合约回归；
5. 8 分片、852 合约、30 分钟稳定性测试；
6. 发布 `v0.2.0-rc.3`。

### Phase 2：P1 可观测性与易用性（已完成）

1. 日志降噪和重连汇总：
   - 订阅计划 Information 只保留一行汇总，逐合约明细改为 Debug；
   - 重连完成输出原因、断线耗时、合约数和累计次数（EventId 3208）。
2. `market_instruments`/`/api/instruments`：
   - Worker 启动和宇宙刷新时写入合约映射；
   - `GET /api/instruments?exchange=&product=&symbol=` 查询。
3. 采集器重启感知与收盘报告修正：
   - 通过 `marketdata_process_start_time` 或累计计数器回退识别重启；
   - 汇总按 segment 累计，新增 `-AllowUnreachableAtEnd`。
4. 优雅停止：
   - Worker 轮询 `MarketData:StopFilePath`，排空 Raw/分钟线队列后退出；
   - `finalize-marketdata-day.ps1` 优先优雅停止，超时才强制结束。

### Phase 3：P2 性能与无人值守

1. 增量派生聚合；
2. 全市场日线批量重建；
3. 自动降级和告警；
4. 60 分钟全市场 + 30～50 客户端压测。

## 6. 验证矩阵

| 场景 | 配置 | 通过标准 |
| --- | --- | --- |
| 2 合约基线 | 1 分片，2 合约，LiveDerivedRebuild=true | 30 分钟无重连、队列 0、日线可重建 |
| 8 分片全市场 | 8 分片，852 合约，Batch=50，Timeout=60s | 30 分钟无重连、订阅超时 0 |
| 分钟线压力 | 8 分片，LiveDerivedRebuild=false | 队列 <1,000 且回落到 0，无丢弃 |
| 重连恢复 | 人为断开一个分片 | 恢复后订阅完整、缺口可量化 |
| 休市边界 | 10:15/11:30/13:30/15:00 | 无 902 秒误报 |
| 收盘重建 | rb/au + 全市场 | 日线/质量报告生成，缺口有标记 |

## 7. 风险与回退

| 风险 | 控制 |
| --- | --- |
| SimNow 不允许 8 个 MD 会话 | 回退 6 分片或活跃合约子集 |
| 订阅超时加长导致重连变慢 | 每批独立超时 + 指标，不用全局无限等待 |
| 关闭实时派生线导致 API 派生查询为空 | 保留 2 合约实时派生；全市场按需重建/查询 |
| 全市场日线仍不完整 | 明确标记 `has_gap`，生产只使用完整数据 |
| 自动降级误杀 | 分级阈值、冷却时间、人工开关 |

## 8. 交付物

- `v0.2.0-rc.3` 代码与测试；
- 8 分片全市场 30/60 分钟验证报告；
- 更新后的日志、质量报告、使用说明；
- `market_instruments` 映射与 API；
- 最终改进后的 `fullmarket-summary.md`。

## 9. 建议的第一批提交

1. `feat(ctp): 支持每批订阅超时和分片错峰`
2. `perf(storage): 解耦分钟线与派生线实时重建`
3. `fix(worker): 新鲜度告警按交易会话计算`
4. `chore(observability): 订阅计划与重连日志汇总`
5. `feat(api): 提供合约代码与 InstrumentId 映射`
