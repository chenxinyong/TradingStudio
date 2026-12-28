# MarketData 行情数据模块

TradingStudio 的独立行情数据模块。LEAN 和 CTP 特定类型不进入中性抽象、核心、聚合和存储项目。

> 以下命令默认在仓库根目录执行。

> MarketData 专项整改背景、Phase 0 审计与 Phase 1 设计见 [V1.0 设计基线附录 J：MarketData 专项整改任务书与执行计划](../architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)、[Phase 0 审计汇总](../reviews/MarketData_Phase0_审计汇总.md) 与 [V1.0 设计基线附录 I：MarketData 数据生命周期与 Phase 1 可靠性设计](../architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)。

## 采集稳定性约定

- `WorkerHealth.IsHealthy` 同时要求：分片连接、无持久化失败、无丢弃、订阅确认完整；交易时段内还要求最后事件接收时间未超过 `StaleTickGraceSeconds`（默认 120 秒），且分钟线从**结束时间**（开始时间 + 1 分钟）起未超过 `BarStaleGraceSeconds`（默认 120 秒），避免整分钟边界瞬时误报 `staleBar`。
- 全局 Tick/Bar 新鲜度时间戳使用单调最大值更新，晚到的旧快照或旧分钟修订 Bar 不得回退健康时间；Tick 存活判断使用 `ReceiveTime`，`lastTickAt` 保留最大交易所时间。
- `health/worker.json` 输出 `inSession`、`lastTickAgeSeconds`、`lastReceiveAgeSeconds`、`lastBarAgeSeconds` 和 `degradedReasons`（`staleTick`、`staleBar`），避免“连接正常但长期无行情/无分钟线”被报告为健康。
- 周期摘要在健康降级时也生成，不再因 `/health != 200` 直接跳过。
- 支持 `MarketData:MdFronts`（或 `SIMNOW_MD_FRONTS`）配置 MD 前置池：分片按偏移分布到不同前置，重连时轮转到下一个前置。
- 自动发现仅在非交易时段刷新合约宇宙；交易时段冻结订阅集合，避免盘中订阅变更与重连叠加。
- 订阅确认使用“部分成功”结果：失败合约局部重试，不因单个批次超时销毁整个分片会话。
- 启动失败（例如盘前 TD 前置未开放）后每 20 秒自动重试，后续尝试复用已创建数据库；整体启动宽限到开盘后 8 分钟，迟到启动额外给 10 分钟。
- 质量检查的 `ReceiveBeforeExchange` 容忍 2 秒交易所/本地时钟偏差；`WARN` 会继续执行实时归档，Session 结果记为 `PASS_WITH_WARNINGS`，仅 `FAIL` 跳过归档。
- 夜盘/日盘的最终质量判断以 `session-report.md` 与 `quality-report.md` 为准；`PASS` 仅表示结构性检查通过，`BarsGap` 比例仍需单独评估。

## 统一数据湖与实时归档

统一数据湖默认布局：

```text
<lake>/
├─ ticks/source=live/exchange=SHFE/trading_day=2026-12-16/ticks.parquet
├─ ticks/source=jinshuyuan/exchange=SHFE/trading_day=2024-01-02/ticks.parquet
└─ catalog/coverage.json
```

实时采集收盘后使用 `TradingStudio.MarketData.Lake.Cli` 归档：

```powershell
dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\TradingStudio.MarketData.Lake.Cli.csproj `
  --configuration Release -- archive-live `
  --database C:\MarketData\validation\20261216-day\data\market.duckdb `
  --lake D:\MarketData\lake `
  --trading-day 2026-12-16 `
  --source live

dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\TradingStudio.MarketData.Lake.Cli.csproj `
  --configuration Release -- coverage --lake D:\MarketData\lake

dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\TradingStudio.MarketData.Lake.Cli.csproj `
  --configuration Release -- verify --lake D:\MarketData\lake
```

说明：

- 代码已支持采集买卖 1–5 档（CTP 归一化器对 2–5 档非零档位生成 Depth 事件，SignalR 支持 Depth=1/5）；2026-12-28 验证会话中 SimNow 报文 2–5 档实测为 0，实时归档实际仅有 L1 Quote 和 Trade/State 字段；`Open/High/Low/PrevClose/Settlement/AveragePrice` 尚未采集；金数源历史 CSV 的 2–5 档列实测也全为 0，实际同样只有 L1。字段约定、合约身份（`InstrumentId` 不依赖实际到期日）、空值规则与质量位定义见 [统一 Tick 数据契约](tick-contract.md)；统一使用现状、缺口与改进步骤见 [Tick 数据湖统一与 2020–2026 回补：验证报告与改进计划](plans/TICK_LAKE_UNIFICATION_PLAN.md)。
- `catalog/coverage.json` 记录每个 `source/exchange/trading_day` 的 Parquet 路径、行数、大小、SHA256、合约数和时间范围；清单读改写通过 `catalog/coverage.json.lock` 跨进程互斥（60 秒超时），临时文件带进程与随机后缀并原子重命名。
- 每日夜盘/日盘自动采集由 `src/Ops/MarketData/schedule/register-scheduled-tasks.ps1` 注册的 `MarketData-Daily-Night`、`MarketData-Daily-Day` 计划任务驱动，规则与运维说明见 [schedule/README.md](../../src/Ops/MarketData/schedule/README.md)。
- 同一 `source/exchange/trading_day` 重复写入时按 `(InstrumentId, ExchangeTimeUtc, Sequence)` 去重合并，不覆盖已有分区；因此夜盘和日盘两个实时会话可安全写入同一交易日。
- 实时归档按会话 DuckDB 的 `market_raw_events` 投影，原始 DuckDB 仅作为热层和重放源保留，长期以 Parquet 为准。
- `run-marketdata-session.ps1` 在质量结果为 `PASS` 或 `WARN` 时自动执行 `archive-live`，仅 `FAIL` 跳过；默认数据湖为 `C:\MarketData\lake`，可通过 `-LakeRoot`、`-LakeCliPath`、`-SkipArchive` 控制，并支持 `-AttachExistingWorker` 附着到已运行的 Worker。
- 金数源历史导入命令：

```powershell
$env:JINSHUYUAN_PASSWORD = "<vendor-password>"
dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\TradingStudio.MarketData.Lake.Cli.csproj `
  --configuration Release -- import-jinshuyuan `
  --source C:\Works\Datas `
  --lake C:\MarketData\lake `
  --from 2026-01 --to 2026-06 `
  --temp C:\MarketData\tmp\jinshuyuan
```

导入按“归档 → 交易日 → 交易所”写入 `source=jinshuyuan`，跳过“主力连续/次主力连续”等非具体合约文件，并依据 `catalog/coverage.json` 断点续跑。
- 历史 Tick 数据质量检查与报告生成使用 `src/Ops/MarketData/validate/check-jinshuyuan-quality.py`（依赖 Python `duckdb`），输出到数据湖 `reports/` 目录，不提交仓库；统计口径、参数与质量标记说明见 [历史 Tick 数据质量检查报告生成说明](historical-quality-report.md)。
- 统一历史查询 API 已提供 `/api/v1/capabilities`、`/api/v1/instruments`、`/api/v1/coverage`、`/api/v1/ticks`、`/api/v1/bars`、`/api/v1/calendar`，从 `MarketDataApi:LakeRoot`（默认 `C:\MarketData\lake`）读取统一数据湖的 `source=jinshuyuan` / `source=live` Tick 分区；`source=auto` 按交易日优先级路由，`/api/v1/bars` 从 Tick 按需聚合分钟及日内周期，`/api/v1/calendar` 返回交易日与夜盘关闭日；`/api/v1/ticks/latest` 读取进程内最新快照；当日无归档时返回 `409 data_not_ready`；SignalR 支持 `Depth=1/5`；`/api/v1/ticks` 与 `/api/v1/bars` 支持 `excludeQualityFlags` 质量位过滤。契约与当前实现说明见 [统一行情 API 与 Web/WPF/CLI 接入](api/unified-market-data-api.md)。

## 构建与测试

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

## SimNow smoke test

`TradingStudio.MarketData.Adapters.Ctp` uses `FtdcNet.CTP 1.5.0`, which is vendored in
`src/Packages/` because the version is not published on nuget.org.

Credentials are never stored in this repository. The smoke tool reads them in this order:

1. Command-line options.
2. `SIMNOW_*` environment variables.
3. `%LOCALAPPDATA%\FtdcNet.CTP\collector.json`, which remains outside Git.

Run with the current local configuration:

```powershell
dotnet run --project src\Server\Tooling\MarketData\SimNowSmoke\SimNowSmoke.csproj `
  --configuration Release
```

Or provide explicit configuration without writing it to disk:

```powershell
dotnet run --project src\Server\Tooling\MarketData\SimNowSmoke\SimNowSmoke.csproj -- `
  --broker 9999 `
  --user <user> `
  --password <password> `
  --md-front tcp://<md-host>:<port> `
  --td-front tcp://<td-host>:<port> `
  --appid <app-id> `
  --authcode <auth-code>
```

The smoke test is read-only. It verifies MD and TD login, settlement confirmation,
representative future-instrument queries, and one representative market-data subscription.
Using targeted queries avoids SimNow rate limits on repeated full-market queries.

SimNow front selection matters:

| Environment | Trade front | Market front | Service window |
| --- | --- | --- | --- |
| First simulation | `182.254.243.31:30001` | `182.254.243.31:30011` | Trading sessions only |
| 7x24 development | `182.254.243.31:40001` | `182.254.243.31:40011` | Trading day 16:00-09:00; non-trading day 16:00-12:00 |

Using `30001/30011` outside trading hours produces MD reason `4097` and a TD
handshake timeout; it is not a client bug. The 7x24 environment is suitable for
login/subscription/health integration; its test snapshots may carry timestamps
outside the trading session and are rejected by normalization. Validate real
tick normalization with the first environment during the day or night session.
See [runbook.md](observability/runbook.md) for the full
matrix and troubleshooting table.

## Automated Worker validation

`src/Ops/MarketData/validate/simnow-validate.ps1` reads credentials only from `SIMNOW_*`
environment variables, starts the Worker with temporary database/archive/log
paths, polls `/health` and `/metrics`, and writes a Markdown report under
`docs/MarketData/observability/validation/`.

```powershell
$env:SIMNOW_BROKER_ID = "9999"
$env:SIMNOW_USER_ID = "<user>"
$env:SIMNOW_PASSWORD = "<password>"
$env:SIMNOW_MD_FRONT = "tcp://182.254.243.31:40011"
$env:SIMNOW_TD_FRONT = "tcp://182.254.243.31:40001"
$env:SIMNOW_APP_ID = "simnow_client_test"
$env:SIMNOW_AUTH_CODE = "0000000000000000"

.\src\Ops\MarketData\validate\simnow-validate.ps1 -Contract rb2701 -DurationSeconds 120
```

Exit codes: `0` PASS, `2` login/health OK but no ticks, `1` FAIL.

## Full-market auto discovery

Set `MarketData:AutoDiscover=true` to discover all active futures across
SHFE, DCE, CZCE, CFFEX, INE and GFEX. New contracts are subscribed
automatically; expired/inactive contracts are unsubscribed after
`ExpiryGraceDays`. The registry is persisted to
`data/universes/futures.json`, and subscription changes are applied without
restarting the Worker. Set `MdShards` and `SubscriptionBatchSize` to stay
within the broker's MD subscription quota.

The Worker also generates a daily quality report under `quality/YYYYMMDD.json`
with expected minutes, bar coverage, gaps and partial bars. These `data/universes/...`
and `quality/...` paths are runtime outputs under the Worker directory; the repository
only contains static `src/Data/Reference/`. See
[universe.md](observability/universe.md) for
configuration, metrics and the 2026-12-05 validation result (852 futures,
4 shards, 852 active subscriptions).

Static product metadata lives in
[src/Data/Reference/symbols.json](../../src/Data/Reference/symbols.json).
It is reviewed against exchange rules; update policy and known corrections
are documented in [src/Data/Reference/README.md](../../src/Data/Reference/README.md). It is not a substitute
for an exchange trading calendar.

## Instrument catalog and sessions

The neutral `InstrumentCatalog` creates a deterministic integer `InstrumentId` from an
`InstrumentKey`. The CTP adapter retains the front-facing symbol only in a supplier
mapping and canonicalizes CZCE 3-digit contract years when expiry metadata is available.

`ChinaFuturesSessions` supplies the first supported SHFE, DCE, CZCE, INE, and GFEX
schedules. Session matching resolves China market time to regular day sessions, break
periods, night sessions, post-midnight sessions, and the next business trading day.

## Real-time event pipeline

The CTP native callback only copies a fixed depth snapshot into a bounded channel.
`CtpMarketEventNormalizer` converts each snapshot into neutral Trade, Quote, and
InstrumentState envelopes after checking supplier mappings, session membership, trading
day, and event ordering. `CtpEventPipeline` broadcasts the same envelopes to independent
bounded consumer subscriptions and reports consumer drops. `CtpMdShardSet` assigns each
instrument to a stable market-data shard and aggregates queue health metrics.

## Raw DuckDB persistence

`TradingStudio.MarketData.Persistence.DuckDB` stores neutral envelopes as versioned raw events. Each
batch uses DuckDB Appender, updates the durable sequence checkpoint, and can be replayed
in exchange-time/sequence order after reopening. `RawMarketDataWriter` owns a bounded
queue, flushes time- or size-based batches away from the native callback, reports drops,
and drains accepted events during shutdown.

Run the persistence tests with:

```powershell
dotnet test src\Tests\Server\MarketData\TradingStudio.MarketData.Persistence.DuckDB.Tests\TradingStudio.MarketData.Persistence.DuckDB.Tests.csproj `
  --configuration Release
```

## One-minute aggregation

`MinuteBarAggregator` consumes neutral market-data envelopes and maintains independent
per-instrument state. It derives volume and turnover from cumulative CTP-normalized
fields without treating the first snapshot as trade volume, completes bars at the next
event-time minute, and preserves completed bars so late snapshots can produce explicit
revisions. Cumulative resets are represented as gaps and corrected quality rather than
negative volume.

`DuckDbRawMarketDataStore` also implements `IMinuteBarStore`, providing transactional
one-minute upsert and time-range reads from `market_bars_1m`. Trading day, session,
completeness, gap, revision, quality, and schema version are persisted together.

## Rebuild from raw events

`MinuteBarRebuilder` replays an instrument range, orders events by exchange time and
sequence, removes duplicate instrument/sequence/kind records, rebuilds the minute bars,
increments replacement revisions, and atomically replaces only that instrument and
range. Raw events for other instruments and existing bars outside the range are not
modified.

After minute replacement, the rebuild command immediately rebuilds 3m, 5m, 15m, 30m,
1h, and trading-day bars from the persisted one-minute source. A derived row is only
complete when its source range contains a complete bucket; a session-tail bucket is
persisted as partial.

```powershell
dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Rebuild\TradingStudio.MarketData.Rebuild.csproj -- `
  --database C:\data\market.duckdb `
  --exchange SHFE `
  --product RB `
  --symbol RB2701 `
  --expiry 20270115 `
  --start 2026-12-03T21:00:00+08:00 `
  --end 2026-12-04T02:30:00+08:00
```

## Parquet archive

`TradingStudio.MarketData.Archive.Parquet` writes vendor-neutral Raw and Bar rows with Zstd compression.
Partitions use stable `trading_day`, `resolution`, and `instrument_id` paths. The
`archive-catalog.json` records row count, byte count, SHA-256, writer version, source
adapter version, and schema version for each file. Reading methods reconstruct the
original neutral records, while `VerifyAsync` checks every catalog entry.

Export an instrument range without deleting hot DuckDB data:

```powershell
dotnet run --project src\Server\Tooling\MarketData\TradingStudio.MarketData.Export.Parquet\TradingStudio.MarketData.Export.Parquet.csproj -- `
  --database C:\data\market.duckdb `
  --archive C:\data\archive `
  --exchange SHFE `
  --product RB `
  --symbol RB2701 `
  --expiry 20270115 `
  --trading-day 20261203 `
  --start 2026-12-02T20:00:00+08:00 `
  --end 2026-12-03T16:00:00+08:00
```

## Performance validation

The benchmark executable generates deterministic synthetic CTP-style snapshots and
neutral events, then measures:

- CTP snapshot enqueue on a bounded Channel for `struct` and `class` payloads;
- a value-type SPSC ring comparison;
- one-minute aggregation latency;
- DuckDB batch writer throughput and flush P99;
- Raw-event DuckDB replay throughput;
- producer-thread allocation and GC counts.

Run the default 200,000-operation gates with:

```powershell
dotnet run --project src\Benchmarks\MarketData\TradingStudio.MarketData.Benchmarks `
  --configuration Release
```

The run writes `market-data-benchmarks.json` beside the executable and exits non-zero
when the documented P99, throughput, allocation, or one-second-to-disk gates regress.

## Worker resilience

`ReconnectController` owns session recreation, exponential reconnect backoff, and
subscription restoration. A disconnected feed resets the per-instrument cumulative
volume/turnover baseline and marks the active minute as a gap so reconnect traffic is
never interpreted as volume accumulated during the outage.

`TradingStudio.MarketData.Worker` is a Generic Host and Windows Service. It opens the Raw store
checkpoint before processing, drains the bounded writer during shutdown, and atomically
writes queue, checkpoint, failure, and connection state to
`MarketData:HealthPath`. Install or run the published executable through the host's
Windows Service configuration as `MarketDataWorker`.

## Observability

The Worker and the standalone API use Microsoft.Extensions.Logging as the
abstraction, Serilog for log sinks, and OpenTelemetry for metrics and traces.
Chinese rolling logs are split by module and severity under `logs/`:

- `logs/marketdata/marketdata-yyyyMMdd.log` — MarketData information and above
- `logs/ctp/ctp-yyyyMMdd.log` — CTP module (reserved)
- `logs/system/system-yyyyMMdd.log` — warnings and above
- `logs/system/system-error-yyyyMMdd.log` — errors and above

```json
"Serilog": {
  "Path": "logs",
  "RetentionDays": 14,
  "FileSizeLimitBytes": 104857600,
  "MinimumLevel": {
    "Default": "Information",
    "Override": {
      "Microsoft": "Warning",
      "System": "Warning",
      "Microsoft.Hosting.Lifetime": "Warning"
    }
  },
  "Properties": {
    "Application": "TradingStudio.MarketData.Worker",
    "Environment": "Production"
  }
},
"Observability": {
  "Enabled": true,
  "Environment": "Production",
  "OtlpEndpoint": ""
}
```

Log lines use Chinese levels (`[信息]`, `[警告]`, `[错误]`, `[严重]`), the
`[Application/Module]` header, `event=...` EventIds for source-generated key
events, and `trace=... span=...` when an activity is active. Messages cover startup configuration, TD discovery, subscription plans,
connect/reconnect state, rejected snapshots, queue drops, archive progress, stale
ticks, and shutdown drain statistics. Serilog Async sinks keep the CTP callback
thread free.

The Worker hosts the API in-process and exposes:

- `GET /health` — 200 when healthy, 503 otherwise.
- `GET /metrics` — Prometheus metrics for ticks received/rejected, reconnects,
  raw/minute-bar written/dropped, archive duration, queue depth, last-tick age,
  worker health, checkpoint, plus ASP.NET Core, HttpClient, and .NET runtime
  metrics.

Set `Observability:OtlpEndpoint` (for example `http://127.0.0.1:4317`) to export
metrics and traces to an OpenTelemetry Collector over gRPC OTLP. Custom traces
cover `td-discovery`, `startup-recovery`, `shard-start`, and `archive-day`.

## Production Worker

The worker now performs the complete CTP collection lifecycle:

```text
TD discovery
→ InstrumentCatalog and subscription plan
→ MD shard connection and subscription
→ neutral Trade/Quote/State events
→ Raw DuckDB Writer + Minute/Derived Bar Writers + Event Hub
→ startup recovery
→ scheduled Parquet archive
```

Run directly with the configured instrument list and external CTP secrets:

```powershell
dotnet run --project src\Server\MarketData\TradingStudio.MarketData.Worker `
  --configuration Release `
  -- `
  --MarketData:Instruments:0 rb2612 `
  --MarketData:Instruments:1 au2612
```

The health file reports MD connection state, active instruments, queue depths,
checkpoint, written/dropped events, reconnect count, rejected snapshots, last tick,
last completed bar, and last archived trading day.

For a production Windows package:

```powershell
powershell -ExecutionPolicy Bypass `
  -File src\Ops\MarketData\deploy\publish-worker.ps1
```

The service installation and credential guidance are in
[src/Ops/MarketData/deploy/README.md](../../src/Ops/MarketData/deploy/README.md).

## Consumer interfaces

`TradingStudio.MarketData.Consumer` exposes in-process streams, schema metadata, and historical bar
queries without LEAN or CTP types. The production Worker hosts `TradingStudio.MarketData.Api` in the
same process, sharing the live DuckDB connection and event hub; the endpoints below are
available on the Worker's Kestrel endpoint (default `127.0.0.1:5080`).
The standalone `TradingStudio.MarketData.Api` remains available for offline databases and archive-only
queries, but must not open the same live DuckDB file as the Worker.

`TradingStudio.MarketData.Api` provides:

- `/api/schema`
- `/api/instruments` 合约映射查询
- `/hub/marketdata` SignalR hub over WebSocket with JSON batches; the
  server-to-client `Stream` method supports instrument, event-kind, and
  `Latest`/`Raw` mode filters
- `/api/bars` DuckDB-backed minute or derived history
- `/api/archive/bars` verified Parquet archive history
- `/openapi/v1.json`

Real-time push is SignalR only; there is no SSE or gRPC market-data endpoint.
When `ApiKey:Enabled=true`, the schema, instruments, history, and SignalR endpoints require an API
key. Keys are stored as SHA-256 hashes and carry either `marketdata.read` or
`marketdata.stream` scope. Generate a key and configuration snippet with
`src/Ops/MarketData/security/new-apikey.ps1`. See
[signalr-authentication.md](api/signalr-authentication.md) for
configuration, batch DTOs, client samples, scopes, and security guidance. The default
`Enabled=false` keeps local development anonymous; production must enable it.

The neutral console example in
[NeutralConsumer](../../src/Examples/MarketData/NeutralConsumer)
uses only HTTP and SignalR JSON, and can be run without referencing MarketData or LEAN
assemblies.

Run the focused CTP catalog, session, and pipeline tests with:

```powershell
dotnet test src\Tests\Server\MarketData\TradingStudio.MarketData.Ctp.Tests\TradingStudio.MarketData.Ctp.Tests.csproj `
  --configuration Release
```
