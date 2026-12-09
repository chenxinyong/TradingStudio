# 全市场自动订阅与数据质量

本文对应 Phase 1-4：合约宇宙自动发现、运行中增删订阅、接收监控、每日质量报告。

## 1. 开启全市场自动发现

在 `src/Server/MarketData/TradingStudio.MarketData.Worker/appsettings.json` 的 `MarketData` 节配置：

```json
{
  "AutoDiscover": true,
  "AutoDiscoverExchanges": ["SHFE", "DCE", "CZCE", "CFFEX", "INE", "GFEX"],
  "UniverseRefreshMinutes": 30,
  "ExpiryGraceDays": 1,
  "MaxInstruments": 2000,
  "SubscriptionBatchSize": 100,
  "MaxConsecutiveRejections": 100,
  "UniverseRegistryPath": "data/universes/futures.json",
  "QualityReportPath": "quality",
  "MdShards": 4
}
```

- `AutoDiscover=false` 时仍使用 `Instruments` 手工列表；两种模式可并存，手工模式不受影响。
- `MaxInstruments` 是防误配置上限，超过会启动失败，不会静默截断。
- 全市场约 850 个期货合约时，建议 `MdShards=4`，按稳定哈希分散到 4 个 MD 会话。
- `SubscriptionBatchSize` 控制单次 CTP 订阅/退订批次（默认 100）。

## 2. 启动与刷新流程

```text
TD 登录
  → 按交易所查询全部期货（InstrumentID 为空）
  → 过滤：Futures、IsTrading、未过期（含宽限）
  → 与 universe.json 比较
  → 新合约：映射目录、分配分片、批量订阅
  → 到期/停牌：宽限后批量退订
  → 写回 universe.json
```

- 六个交易所依次查询，交易所之间间隔 1 秒，符合 CTP 查询流控。
- 单个交易所查询失败时，本次刷新不应用该交易所的差异；不会把其他交易所全部退订。
- 启动时如果全量查询失败但有 `universe.json`，使用上一次注册表继续启动。
- `UniverseRefreshMinutes` 到期后在主循环中刷新；也可以重启 Worker 强制刷新。
- 新合约分配使用 `CtpMdShardSet.GetShardIndex` 的稳定 FNV 哈希，已有合约不会因新增而换分片。
- 到期合约在 `ExpiryGraceDays` 后从活跃集合移除；Raw/K 线/归档历史保留。

## 3. 监控指标

新增指标：

| 指标 | 含义 |
| --- | --- |
| `marketdata_subscriptions_desired` | 期望订阅数 |
| `marketdata_subscriptions_active` | 已确认订阅数 |
| `marketdata_instruments_receiving` | 近期收到事件的合约数 |
| `marketdata_instruments_stale` | 交易时段内超过 60 秒未更新的合约数 |
| `marketdata_instruments_missing` | 从未收到事件的合约数 |
| `marketdata_event_lag` | 最大“接收时间 - 交易所时间” |
| `marketdata_events_received_total` | 归一化后事件总数（Trade/Quote/State） |
| `marketdata_bar_coverage` | 最近一次每日质量报告的分钟覆盖率 |

`/health` 和 `health.json` 同时增加：

```json
{
  "desiredSubscriptions": 852,
  "activeSubscriptions": 852,
  "receivingInstruments": 0,
  "staleInstruments": 0,
  "missingInstruments": 0
}
```

`IsHealthy` 要求 `activeSubscriptions >= desiredSubscriptions`、所有分片连接、无写入丢弃。

告警新增：

- 订阅数不足
- 交易时段内存在 stale 合约
- 超过 5% 合约从未收到事件
- 接收延迟 > 5 秒
- 最近交易日覆盖率 < 99.5%

## 4. 每日质量报告

归档完成后（默认 00:30）生成：

```text
quality/20261205.json
```

内容按合约记录：

- `expectedMinutes`：按 `ChinaFuturesSessions` 计算的当日应有多少分钟
- `barCount`：实际 1 分钟 bar 数
- `missingMinutes`：缺失分钟
- `gapBars`：`has_gap=true` 的 bar 数
- `partialBars`：`quality != Complete` 的 bar 数
- `status`：`Complete / Partial / Missing`

顶层汇总 `coverage = barCount / expectedMinutes`，并写入
`marketdata_bar_coverage`。Worker 从 `data/calendars/*.json` 加载显式交易日
和夜盘关闭日；2026 年数据已录入。2027 年日历必须在 2026 年底前补充，否则
跨年夜的交易日解析会失败。

## 5. 实施状态

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| Phase 1 | 全市场发现、注册表、差异日志 | 已完成 |
| Phase 2 | 动态订阅增删、批量、重连恢复 | 已完成 |
| Phase 3 | 订阅/接收/延迟/覆盖率指标与告警 | 已完成 |
| Phase 4 | 每日质量报告、归档校验 | 已完成（单元验证） |
| Phase 5 | SimNow 7×24 与真实 Tick 验证 | 7×24 登录/全市场/订阅通过；真实 Tick 待 21:00 夜盘或下一交易时段 |

## 6. 实测结果（2026-12-05 18:30）

使用 SimNow 7×24 `40001/40011`：

- TD 全市场查询成功：SHFE 238、DCE 232、CZCE 243、CFFEX 28、INE 63、
  GFEX 48，共 **852 个可交易期货**。
- 注册表生成 `universe.json`，差异为新增 852。
- 4 个 MD 分片连接成功，`activeSubscriptions=852`、`desired=852`，
  `/health` 健康，重连 0。
- 7×24 返回的是 `20261203 18:xx` 的测试快照，不在交易时段，归一化拒绝，
  因此 `receivingInstruments=0`、`Ticks=0`，结果为 `NO_TICKS`。
  登录/订阅/健康链路已验证，真实 Tick 需 21:00 夜盘或下一交易时段用
  第一套 `30011/30001` 验证。
- 运行中刷新：1 分钟刷新已在采集窗口内触发，但 852 合约全量查询未在
  本次 180 秒窗口内完成；批量增删订阅由 `ReconnectControllerTests` 覆盖。
- 报告：`validation/simnow-validation-20261205-185116.md`。
