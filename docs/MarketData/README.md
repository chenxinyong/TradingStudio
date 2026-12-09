# MarketData 行情数据模块

TradingStudio 的独立行情数据模块。LEAN 和 CTP 特定类型不进入中性抽象、核心、聚合和存储项目。

> 以下命令默认在仓库根目录执行。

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
