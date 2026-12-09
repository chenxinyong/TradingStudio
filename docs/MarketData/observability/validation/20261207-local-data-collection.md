# 2026-12-07 本地行情数据采集与可靠性验证

## 1. 目标与原则

明天先用**最小变量**验证原始行情采集链路，再验证推送和客户端。

顺序：

1. CTP 登录、订阅、健康；
2. 原始 Tick 落 DuckDB；
3. 分钟 K 线生成；
4. SignalR 批量推送；
5. 最后才扩大合约数和客户端数。

第一天的“可靠”定义为：

- Worker 在交易时段保持 `/health=200`；
- `ticks_received` 持续增长；
- `ticks_rejected`、`raw_dropped`、`bars_dropped` 为 0；
- 原始快照无乱序、无缺失 Quote/State；
- 每合约分钟 K 线覆盖率可解释；
- 所有结论都有指标、日志或数据库证据。

不要用 UI 显示效果代替数据可靠性验证；以 Raw/DuckDB 为准。

## 2. 今晚准备

### 2.1 构建与配置

```powershell
dotnet build TradingStudio.sln --configuration Release
dotnet test TradingStudio.sln --configuration Release --no-build
```

CTP 凭据只放环境变量，不写入仓库、脚本、日志或 `appsettings.json`：

```text
SIMNOW_BROKER_ID
SIMNOW_USER_ID
SIMNOW_PASSWORD
SIMNOW_MD_FRONT
SIMNOW_TD_FRONT
SIMNOW_APP_ID
SIMNOW_AUTH_CODE
```

明天是交易日（2026-12-07）。交易时段建议使用第一套仿真前置
`30001/30011`；`40001/40011` 的 7×24 环境在非交易时段可能产生不满足
交易时段校验的快照。

### 2.2 独立目录

```text
C:\MarketData\validation\20261207\
  data\market.duckdb
  data\universe.json
  health\worker.json
  archive\
  quality\
  logs\
  evidence\
```

第一天不要复用生产库；空库更容易验证计数和缺口。

### 2.3 合约选择

第一天只订阅 1～2 个流动性较好的合约，例如主力 `rb`、`au` 合约。
具体合约以当日 TD 发现结果为准，不要使用已过期合约。

```powershell
$env:MARKETDATA_CONTRACTS = "rb2701,au2702"  # 示例，按实际修改
```

第二天再扩大到 5～10 个合约，确认稳定后再开启 `AutoDiscover`。

### 2.4 预检查

- 5080 端口未被旧 Worker 占用；
- 磁盘剩余空间足够（至少 20GB）；
- 系统时间已同步（`w32tm /resync`）；
- `src\Data\Reference\calendars\2026.json` 存在；
- `ApiKey:Enabled=false`（第一天先排除认证变量）；
- 没有旧的 `TradingStudio.MarketData.Worker` / `TradingStudio.MarketData.Api` 进程。

## 3. 明日执行顺序

### 3.0 08:30～08:55 前置选择

第一套仿真 `30001/30011` 主要服务交易时段；08:30 尚未开盘时可能登录失败。
08:30～08:55 可以先用 7×24 环境 `40001/40011` 验证：

- 登录、TD 合约发现；
- MD 订阅和 `/health`；
- 日志和 API 通路。

这一阶段不要用 Tick 数量判断成功：7×24 环境在非交易时段的快照可能被交易时段
校验拒绝。08:55 左右停止该进程，切换到第一套仿真 `30001/30011`，再启动正式
采集；不要同时保留两个 Worker 或两个 TD 会话。

如果 30001/30011 在 08:55 仍无法登录，先在 09:00 开盘后重试，不要为了“早点开始”
而忽略登录/健康错误。

### 3.1 08:45 启动前

1. 设置 CTP 环境变量；
2. 运行一次 90 秒预检（使用临时库，不会占用 5080）：

```powershell
.\src\Ops\MarketData\validate\simnow-validate.ps1 `
  -Contract rb2701 `
  -DurationSeconds 90
```

结果：

- `PASS`：登录、健康、有 Tick、无队列丢弃；
- `NO_TICKS`：登录正常但没有 Tick，检查交易时段/前置；
- `FAIL`：先修复，不进入长时间采集。

### 3.2 09:00 开始采集

```powershell
dotnet run --project src\Server\MarketData\TradingStudio.MarketData.Worker `
  --configuration Release --no-build -- `
  --MarketData:DatabasePath=C:\MarketData\validation\20261207\data\market.duckdb `
  --MarketData:HealthPath=C:\MarketData\validation\20261207\health\worker.json `
  --MarketData:ArchivePath=C:\MarketData\validation\20261207\archive `
  --MarketData:QualityReportPath=C:\MarketData\validation\20261207\quality `
  --MarketData:StopFilePath=C:\MarketData\validation\20261207\worker.stop `
  --MarketData:UniverseRegistryPath=C:\MarketData\validation\20261207\data\universe.json `
  --MarketData:TradingCalendarPath=C:\Works\TradingStudio\src\Data\Reference\calendars `
  --MarketData:Instruments:0=rb2701 `
  --MarketData:Instruments:1=au2702 `
  --MarketData:AutoDiscover=false `
  --MarketData:ArchiveSchedule=23:59 `
  --Serilog:Path=C:\MarketData\validation\20261207\logs
```

全市场验证可直接使用 `-FullMarket`，脚本会传入 8 分片、Batch=50、
每批超时 60 秒、分片错峰 2 秒、`LiveDerivedRebuild=false` 和
`AutoDiscover=true`：

```powershell
.\src\Ops\MarketData\validate\start-local-collection.ps1 `
  -WorkerDirectory C:\Works\TradingStudio\publish\worker `
  -OutputRoot C:\MarketData\validation\20261208 `
  -FullMarket
```

把示例合约替换为当日实际合约。启动后检查：

```powershell
Invoke-RestMethod http://127.0.0.1:5080/live
Invoke-RestMethod http://127.0.0.1:5080/health
(Invoke-WebRequest http://127.0.0.1:5080/metrics).Content |
  Select-String "marketdata_(ticks_received_total|ticks_rejected_total|reconnects_total|raw_dropped_total|bars_dropped_total|raw_queue_depth|bars_queue_depth|last_tick_age|worker_healthy|in_session|shards_)"

# 合约映射（InstrumentId -> 交易所合约代码）
Invoke-RestMethod "http://127.0.0.1:5080/api/instruments?exchange=SHFE&product=RB"
```

日志应出现：

- `TD 合约发现完成`
- `订阅计划`
- `行情分片 ... 已连接`
- 首次行情写入 / 快照接受日志

### 3.3 09:00～11:30 采集与跟踪

在第二个终端启动证据采集器（不会停止 Worker）：

```powershell
.\src\Ops\MarketData\validate\collect-marketdata-evidence.ps1 `
  -BaseUrl http://127.0.0.1:5080 `
  -DurationMinutes 150 `
  -IntervalSeconds 30 `
  -OutputDirectory C:\MarketData\validation\20261207\evidence\morning
```

如果采集器会运行到 Worker 收盘停止之后，增加
`-AllowUnreachableAtEnd`，否则最后采样不可达会被判为 FAIL：

```powershell
.\src\Ops\MarketData\validate\collect-marketdata-evidence.ps1 `
  -BaseUrl http://127.0.0.1:5080 `
  -DurationMinutes 330 `
  -IntervalSeconds 30 `
  -OutputDirectory C:\MarketData\validation\20261207\evidence\session `
  -AllowUnreachableAtEnd
```

采集器现在会把进程重启识别为新 segment；汇总中的 Ticks/Rejected 等
为各 segment 的累计值，不会因计数器归零出现负增量。

每 30 分钟人工看一次：

- `/health` 是否 200；
- `ticks_received` 是否持续增长；
- `ticks_rejected`、`raw_dropped`、`bars_dropped` 是否为 0；
- `last_tick_age` 是否在合理范围；
- `raw_queue_depth` / `bars_queue_depth` 是否稳定。

### 3.4 11:30 午间检查

- 停止证据采集器；
- 查看 `summary.md`；
- 检查日志 `[警告]` / `[错误]` / `[严重]`；
- 如无异常，13:00 继续；可以复用同一个 Worker 进程。

### 3.5 15:00 收盘后

1. 等待最后一批 Tick 落盘；
2. 创建停止标记，让 Worker 排空队列后退出：

```powershell
Set-Content `
  -Path C:\MarketData\validation\20261207\worker.stop `
  -Value "stop $(Get-Date -Format o)"
```

3. 确认 Worker 进程已退出；若 90 秒内未退出，再强制结束；
4. 运行离线数据质量检查：

```powershell
python src\Ops\MarketData\validate\check-marketdata.py `
  --database C:\MarketData\validation\20261207\data\market.duckdb `
  --start 2026-12-07T08:55:00+08:00 `
  --end 2026-12-07T16:10:00+08:00 `
  --output C:\MarketData\validation\20261207\quality-report.md
```

DuckDB 单写者：检查前停止 Worker；不要用独立 API 同时打开同一个库。

### 3.6 SignalR 验证

原始数据检查通过后，再验证推送：

```powershell
# 订阅全部合约；instrumentId=0 表示全部
dotnet run --project src\Examples\MarketData\NeutralConsumer -- `
  http://127.0.0.1:5080 0
```

验收：

- 首个 `MarketPushBatch.IsSnapshot=true`；
- 后续批次有增量；
- `latest` 模式下同一合约不会每 Tick 触发一次 UI 更新；
- 断开重连后重新收到快照。

## 4. 数据可靠性检查

### 4.1 指标

| 指标 | 目标 |
| --- | --- |
| `/health` | 交易时段内 200 |
| `marketdata_ticks_received_total` | 持续增长 |
| `marketdata_ticks_rejected_total` | 0，或可解释 |
| `marketdata_reconnects_total` | 0 |
| `marketdata_raw_dropped_total` | 0 |
| `marketdata_bars_dropped_total` | 0 |
| `marketdata_raw_queue_depth` | 稳定，不持续逼近容量 |
| `marketdata_bars_queue_depth` | 稳定 |
| `marketdata_last_tick_age` | 交易时段内保持较小值 |
| `marketdata_shards_connected` | 等于预期分片数 |
| `marketdata_push_dropped_total` | 0（无客户端或轻负载时） |

### 4.2 DuckDB

`check-marketdata.py` 会检查：

- 指定时间范围内的事件数、快照数、合约数；
- 每个快照是否缺少 Quote/InstrumentState；
- 每合约快照序列是否乱序；
- `receive_time` 是否明显早于 `exchange_time`；
- 分钟 K 线总数、完整数、缺口数；
- 每合约的首末时间和快照数。

重点关注：

- 快照数 > 0；
- 乱序 = 0；
- 缺失 Quote/State 可解释（例如合约无报价）；
- K 线完整率与交易时段匹配，开盘/收盘边界允许部分 Bar。

### 4.3 日志

搜索：

```powershell
Select-String -Path C:\MarketData\validation\20261207\logs\marketdata\*.log `
  -Pattern "\[警告\]|\[错误\]|\[严重\]|拒绝行情快照|已断开|正在重连|队列"
```

任何 `[错误]` / `[严重]` 都要记录到反馈表。

## 5. 反馈跟踪

每次采集建立一份记录：

```text
C:\MarketData\validation\20261207\
  report.md
  evidence\morning\summary.md
  evidence\afternoon\summary.md
  quality-report.md
```

`report.md` 模板：

```markdown
# 2026-12-07 行情采集记录

- Git commit：
- 机器/CPU/内存：
- .NET 版本：
- CTP 前置：30001/30011
- 合约：
- 交易时段：
- 开始/结束时间：

## 指标

| 指标 | 开始 | 结束 | 增量 |
| --- | ---: | ---: | ---: |
| ticks_received | | | |
| ticks_rejected | | | |
| reconnects | | | |
| raw_dropped | | | |
| bars_dropped | | | |

## 数据质量

- 快照数：
- 合约数：
- 缺失 Quote：
- 缺失 State：
- 乱序：
- K 线完整率：
- 结论：PASS / WARN / FAIL

## 问题与反馈

| 时间 | 现象 | 证据（日志/指标/SQL） | 处理 | 状态 |
| --- | --- | --- | --- | --- |
| | | | | |

## 结论与下一步

-
```

## 6. 失败处理

| 现象 | 优先检查 |
| --- | --- |
| `/health` 503 | CTP 连接、交易前置、交易日历、分片连接状态 |
| 有健康但无 Tick | 是否交易时段、合约是否活跃、是否用了 7×24 前置 |
| `ticks_rejected` 增长 | 交易时段/交易日不匹配、合约映射、日志 `拒绝行情快照` |
| `raw_dropped` 增长 | DuckDB 写入慢、队列容量、磁盘；减少合约/分片 |
| `bars_dropped` 增长 | K 线写入慢、批大小、磁盘 |
| `reconnects` 增长 | 网络/前置/账号被踢；看 CTP 日志 |
| SignalR 无数据 | 合约 ID 是否正确、API Key scope、是否只协商 WebSocket |
| DuckDB 打不开 | 是否已有 Worker/API 以读写方式打开同一个库 |

## 7. 分阶段推进

| 阶段 | 内容 | 进入下一阶段条件 |
| --- | --- | --- |
| Day 1 上午 | 1～2 个合约，原始采集 | health 稳定、无丢弃、能查到 Raw |
| Day 1 下午 | 同合约，验证 K 线和 SignalR | K 线覆盖可解释、推送可收到快照/增量 |
| Day 2 | 5～10 个合约 | 无丢弃、CPU/内存稳定 |
| Day 3 | `AutoDiscover=true` | 全市场订阅稳定、质量报告正常 |
| Day 4+ | 30～50 客户端压测 | 推送队列、CPU、P95 达标 |

第一天只回答一个问题：**原始行情是否可靠、完整、可解释**。不要同时扩大合约数和客户端数。
