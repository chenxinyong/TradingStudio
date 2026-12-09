# MarketData 可观测性 Runbook

## 1. 端点与日志

| 项目 | 位置 |
| --- | --- |
| 存活检查 | `GET http://127.0.0.1:5080/live` |
| 健康检查（业务就绪） | `GET http://127.0.0.1:5080/health` |
| Prometheus 指标 | `GET http://127.0.0.1:5080/metrics` |
| 行情查询 API | `GET http://127.0.0.1:5080/api/bars` |
| 合约映射 API | `GET http://127.0.0.1:5080/api/instruments` |
| 实时事件流（SignalR/WebSocket） | `/hub/marketdata`，服务端流 `Stream` |
| 行情日志 | `logs/marketdata/marketdata-yyyyMMdd.log` |
| 系统警告 | `logs/system/system-yyyyMMdd.log` |
| 系统错误 | `logs/system/system-error-yyyyMMdd.log` |
| 健康文件 | `health/worker.json` |

日志头包含 `[Application/Module] event=... trace=... span=...`。关键事件
EventId：3201-3206 连接/重连，3207 TD 登录失败，3208 重连汇总，
3209 停止标记，3301 拒绝行情快照，3901-3903/3905 严重错误，
3904 交易时段无行情告警。

订阅计划在 Information 只输出一行汇总（合约数、分片数、分片分布），
逐合约明细改为 Debug。重连完成时输出断线原因、耗时、合约数和累计次数。
从 2026-12-08 起 `/metrics` 增加 `marketdata_process_start_time`，
采集器用它识别 Worker 重启并开启新的证据分段。

## 2. 告警处置

### MarketDataWorkerUnhealthy

1. `GET /health` 查看当前状态。
2. 看 `system-error` 和 `marketdata` 日志中的 `[错误]`/`[严重]`。
3. 检查 CTP 前置连通性、账号是否被踢、登录是否超时。
4. 检查 DuckDB 磁盘空间和文件锁。

### MarketDataShardsDisconnected

1. 看 `marketdata_shards_connected` / `marketdata_shards_expected`。
2. 搜索日志 `"已断开"`、`"正在重连"`、`"重连"`。
3. 检查对应分片的合约是否仍在交易、前置是否稳定。

### MarketDataNoTicksInSession

1. 确认 `marketdata_in_session=1` 的时段判断正确。
2. 看 `marketdata_last_tick_age` 和 `marketdata_ticks_received_total` 是否停止增长。
3. 搜索 `"拒绝行情快照"`：可能是 session 配置、交易日元数据或合约映射问题。
4. 搜索 `"已连接"`：连接成功但没有 Tick，检查订阅是否确认。

### MarketDataRawDropped / MarketDataBarsDropped

1. 立即查看 `marketdata_raw_queue_depth` / `marketdata_bars_queue_depth`。
2. 看 `system-error` 中的写入失败、DuckDB 错误、磁盘错误。
3. 队列持续高位时，先停止其他 DuckDB 查询，确认磁盘和 IO。
4. 任何丢弃都意味着数据缺失，需要从 raw/上游补数并记录。

### MarketDataFrequentReconnects

1. 看 `marketdata_reconnects_total` 的增长曲线。
2. 搜索 `"正在重连"` 的原因。
3. 检查网络、CTP 前置、登录超时、账号互踢。

### MarketDataRawQueueHigh / MarketDataBarsQueueHigh

1. 看队列深度和容量比值。
2. 检查 DuckDB 写入延迟、派生重建耗时、归档是否与写入抢占 IO。
3. 必要时降低派生重建频率或扩容磁盘。

### MarketDataArchiveSlow

1. 看 `marketdata_archive_duration` P99。
2. 检查归档目录磁盘、Parquet 文件数量、DuckDB 读取压力。
3. 归档失败时，`archive-state.txt` 不推进，重启后会重试同一交易日。

## 3. SimNow 模拟验证

> 凭据只通过环境变量或密钥管理注入，禁止写入仓库、appsettings、日志或脚本。

### 3.0 前置环境选择（重要）

2025-06-19 收盘后 SimNow 调整了前置地址：

| 环境 | 交易前置 | 行情前置 | 服务时段 |
| --- | --- | --- | --- |
| 第一套仿真 | `182.254.243.31:30001` / `30002` / `30003` | `182.254.243.31:30011` / `30012` / `30013` | 与实盘一致：日盘、夜盘 |
| 7×24 开发 | `182.254.243.31:40001` | `182.254.243.31:40011` | 交易日 16:00-次日 09:00；非交易日 16:00-次日 12:00 |

- `30001/30011` **不是** 7×24 环境。非交易时段连接会收到
  `OnFrontDisconnected`，原因 `4097`（0x1001，网络读失败），或交易前置
  握手一直不返回。
- 非交易时段联调请用 `40001/40011`；但周六 09:00-16:00、周日 12:00-16:00
  等服务窗口之外仍然连不上，这是服务端关闭，不是客户端问题。
- 2026-12-05（周六）10:27 实测：`30001/30011` 的 MD 返回 4097，TD 60 秒
  未收到 `OnFrontConnected`；与第一套环境在非交易时段关闭一致。
- 2026-12-05 17:55 实测 7×24 环境 `40011/40001`：MD/TD 登录成功、TD 结算
  确认成功、`rb2612` 订阅确认、`/health` 返回健康；但 7×24 返回的快照时间为
  `20261203 18:0x`（不在交易时段），归一化拒绝 4 条，结果为 `NO_TICKS`。
  7×24 适合登录/订阅/健康联调，不保证可归一化的实时 Tick；真实 Tick 请在
  21:00 夜盘或下一交易时段用第一套 `30011/30001` 验证。
- 启动日志会打印前置所属环境，例如
  `交易前置 = tcp://182.254.243.31:30001（SimNow 第一套仿真环境（仅交易时段开放））`。

### 3.1 登录与订阅 smoke

盘中验证用第一套环境：

```powershell
$env:SIMNOW_BROKER_ID = "9999"
$env:SIMNOW_USER_ID = "<userId>"
$env:SIMNOW_PASSWORD = "<password>"
$env:SIMNOW_MD_FRONT = "tcp://182.254.243.31:30011"
$env:SIMNOW_TD_FRONT = "tcp://182.254.243.31:30001"
$env:SIMNOW_APP_ID = "simnow_client_test"
$env:SIMNOW_AUTH_CODE = "0000000000000000"

dotnet run --project src\Server\Tooling\MarketData\SimNowSmoke\SimNowSmoke.csproj `
  --configuration Release
```

非盘中验证把前置换成 7×24 环境：

```powershell
$env:SIMNOW_MD_FRONT = "tcp://182.254.243.31:40011"
$env:SIMNOW_TD_FRONT = "tcp://182.254.243.31:40001"
```

smoke 会验证：

- MD/TD 登录；
- 代表性合约查询；
- 订阅确认；
- 至少一个中性事件；
- Raw DuckDB 持久化与 replay；
- 队列丢弃为 0。

输出中的 `MD subscription: OK (...)` 会给出实际合约，下一步使用它。

### 3.2 自动化 Worker 验证

`src/Ops/MarketData/validate/simnow-validate.ps1` 会从环境变量读取凭据，使用临时
DuckDB/归档/日志目录启动 Worker，轮询 `/health` 与 `/metrics`，最后生成
Markdown 报告。

```powershell
$env:SIMNOW_BROKER_ID = "9999"
$env:SIMNOW_USER_ID = "<userId>"
$env:SIMNOW_PASSWORD = "<password>"
$env:SIMNOW_MD_FRONT = "tcp://182.254.243.31:40011"
$env:SIMNOW_TD_FRONT = "tcp://182.254.243.31:40001"
$env:SIMNOW_APP_ID = "simnow_client_test"
$env:SIMNOW_AUTH_CODE = "0000000000000000"

.\src\Ops\MarketData\validate\simnow-validate.ps1 `
  -Contract rb2701 `
  -DurationSeconds 120
```

退出码：

- `0`：PASS，健康且收到 Tick。
- `2`：NO_TICKS，登录/健康正常，但采样期间没有 Tick。
- `1`：FAIL，登录、健康或指标检查失败。

报告中的“Worker 退出”字段是 Worker 进程自身的退出码；致命失败后
Worker 返回 `1`，Windows SCM/容器可据此触发恢复。

报告默认写到
`docs/MarketData/observability/validation/simnow-validation-yyyyMMdd-HHmmss.md`，
不包含密码或 AuthCode。

### 3.3 手工 Worker 端到端验证

```powershell
$contract = "rb2701"   # 以 smoke 输出为准
$temp = Join-Path $env:TEMP ("marketdata-simnow-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $temp | Out-Null

dotnet run --project src\Server\MarketData\TradingStudio.MarketData.Worker `
  --configuration Release `
  -- `
  --MarketData:Instruments:0 $contract `
  --MarketData:Instruments:1 $contract `
  --MarketData:DatabasePath="$temp\market.duckdb" `
  --MarketData:HealthPath="$temp\health.json" `
  --MarketData:ArchivePath="$temp\archive" `
  --MarketData:StopFilePath="$temp\worker.stop" `
  --Serilog:Path="$temp\logs" `
  --MarketData:HealthIntervalSeconds=2 `
  --MarketData:ArchiveSchedule=23:59
```

优雅停止时创建停止标记，Worker 会先排空 Raw/分钟线队列再退出：

```powershell
Set-Content -Path "$temp\worker.stop" -Value "stop"
```

查询合约映射：

```powershell
Invoke-RestMethod "http://127.0.0.1:5080/api/instruments?exchange=SHFE&product=RB"
```

验证：

```powershell
Invoke-RestMethod http://127.0.0.1:5080/health
(Invoke-RestMethod http://127.0.0.1:5080/metrics) |
  Select-String "marketdata_(worker_healthy|in_session|last_tick_age|ticks_received_total|shards_)"
# ApiKey:Enabled=true 时先设置 $env:MARKETDATA_API_KEY
dotnet run --project src\Examples\MarketData\NeutralConsumer -- `
  http://127.0.0.1:5080 42
Get-Content "$temp\logs\marketdata\marketdata-*.log" -Tail 100
```

验收标准：

- 日志出现 `TD 合约发现完成`、`订阅计划`、`行情分片 ... 已连接`。
- `/health` 返回 200 且 `"status":"健康"`。
- `marketdata_worker_healthy=1`。
- `marketdata_in_session=1`（交易时段内）。
- `marketdata_last_tick_age` 为较小值或持续下降。
- `marketdata_ticks_received_total` 持续增长。
- SignalR 客户端能收到 `MarketPushBatch`（首个批次 `IsSnapshot=true`，之后为增量）。
- `marketdata_raw_dropped_total`、`marketdata_bars_dropped_total` 不增长。
- 日志没有 `[错误]`/`[严重]`；`拒绝行情快照` 不持续增长。

> SimNow 在非交易时段可能不推送 Tick。若登录/订阅成功但
> `marketdata_last_tick_age=-1`，请在日盘或夜盘时段重试。

### 3.4 常见失败

| 现象 | 优先检查 |
| --- | --- |
| MD 日志 `CTP 行情前置已断开：原因=4097` | 是否非交易时段用了 30011；前置是否关闭；是否应改用 40011 |
| TD 日志 `event=3207`、`TD 登录超时（60 秒）` | 前置地址/端口；SimNow 服务窗口；账号是否被其他客户端占用 |
| `NO_TICKS`，`/health` 正常 | 合约是否活跃；是否在交易时段；`拒绝行情快照` 是否增长 |
| 日志 `TD 未返回合约 rb2701，改用本地合约缓存` | CTP InstrumentID 区分大小写：SHFE 常用小写 `rb2701`，大写 `RB2701` 查询返回 0；启动脚本/Worker 候选会同时尝试大小写 |
| `FAIL`，`/health` 一直 503 | 看 `system-error` 与 `marketdata` 日志中的第一个异常 |
| Worker 退出码 `1` | 表示致命失败（TD 超时、队列丢弃、写入失败）；按日志 `event=3905` 排查 |
| `marketdata_raw_dropped_total` 增长 | DuckDB 写入、磁盘 IO、队列容量；这是数据缺失，必须补数 |

### 3.5 全市场自动订阅

开启 `MarketData:AutoDiscover=true` 后：

- Worker 启动和每 `UniverseRefreshMinutes` 自动查询六个交易所的全部期货。
- 新合约自动订阅，到期/停牌合约在 `ExpiryGraceDays` 后自动退订。
- 注册表：`data/universes/futures.json`；删除该文件会按下一次全量发现重建。
- 全市场约 850 个合约，建议 `MdShards=4`，单批订阅 100 个。
- `/health` 检查 `desiredSubscriptions` 与 `activeSubscriptions`；两者不等时
  健康为异常。
- 详细配置、指标和实测结果见 `universe.md`。

### 3.6 每日质量报告

归档完成后生成 `quality/YYYYMMDD.json`，包含每个合约的期望分钟数、
实际 bar 数、缺失分钟、`has_gap`、部分质量数量和状态。

- `marketdata_bar_coverage` 是最近一次质量报告的覆盖率。
- 覆盖率低于 99.5% 触发 `MarketDataBarCoverageLow`。
- 交易日历从 `data/calendars/*.json` 加载，已覆盖 2026 年节假日和夜盘
  关闭日；2027 年日历需在 2026 年底前补充。

## 4. 安全

- CTP 密码、AuthCode 只通过环境变量/密钥管理注入。
- 日志已脱敏，但不要把凭据放进命令行参数或仓库文件。
- 日志目录最小权限；归档目录单独权限。
- 审计数据（未来交易模块）独立存储，不复用 Serilog Async。
