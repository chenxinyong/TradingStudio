# 统一行情 API 与 Web/WPF/CLI 接入

- 状态：目标契约，当前仅部分实现
- 日期：2026-12-14
- 适用范围：每日实时采集、金数源历史 Tick 导入、未来回测/Agent/客户端统一读取
- 相关方案：[金数源历史 Tick 导入方案](../plans/JINSHUYUAN_TICK_IMPORT_PLAN.md)

## 1. 目标

把两条数据链路收敛成**一个客户端 API**：

```text
每日 CTP 采集 ──→ live 快照/归档 ─┐
                                  ├─→ 统一行情 API ─→ Web / WPF / CLI / Agent
金数源历史 Tick ─→ history Parquet ┘
```

客户端不直接访问 DuckDB、Parquet、CTP 或供应商文件，只使用：

- HTTP REST：历史 Tick、K 线、合约、覆盖范围、最新快照；
- SignalR：实时行情推送；
- 同一套认证、时间语义、合约 ID、分页和错误模型。

### 当前实现与目标

| 能力 | 当前 | 本文目标 |
|---|---|---|
| 实时推送 | SignalR `/hub/marketdata`，L1 合并快照 | 同一 Hub，可选 `depth=5` |
| 合约/元数据 | `/api/instruments`、`/api/schema`；`/api/v1/instruments` 按交易日读取数据湖 | `/api/v1/instruments`、`/capabilities` |
| K 线 | `/api/bars`、`/api/archive/bars`；`/api/v1/bars` 从数据湖 Tick 按需聚合 | `/api/v1/bars`，统一 `source` 路由 |
| 历史 Tick | `/api/v1/ticks`，统一数据湖 Parquet，五档 + 游标分页 | `/api/v1/ticks`，五档 + 游标分页 |
| 最新快照 | 仅 SignalR | `/api/v1/ticks/latest` |
| 覆盖范围 | `/api/v1/coverage`，目录级 + 单合约 | `/api/v1/coverage` |

> 当前仓库已实现左列；本文的 `/api/v1/*` 是统一后的目标契约，落地时保留旧端点
> 作为兼容别名，避免已有脚本失效。

### 当前实现说明（2026-12-27）

- 已实现 `/api/v1/capabilities`、`/api/v1/instruments`、`/api/v1/coverage`、
  `/api/v1/ticks`、`/api/v1/bars`、`/api/v1/calendar`，历史数据通过
  `MarketDataApi:LakeRoot`（默认 `C:\MarketData\lake`）只读查询统一数据湖；
  `coverage.json` 与 Parquet 分区变更后自动重新加载。`/api/v1/calendar` 读取
  `MarketDataApi:CalendarPath`（默认 `calendars`，Worker 为 `data\calendars`）下的
  年度日历文件。
- `/api/v1/ticks`、`/api/v1/bars` 支持可选 `excludeQualityFlags`（`TickQualityFlags`
  位掩码），聚合或查询前过滤异常行，作为研究/回测的显式质量过滤入口。
- `source=auto` / `history` 按 `MarketDataApi:SourcePriority`（默认
  `jinshuyuan`、`live`）按交易日选择数据源；`source=live` 读取已归档的
  `source=live` 分区，当日尚未归档的盘中数据仍通过 SignalR / 现有会话接口获取。
- `/api/v1/ticks` 支持 `instrumentId` 或 `exchange + symbol`、`tradingDay` 或
  `from/to`、`depth=0/1/5`、`limit <= 5000`、不透明游标分页与 `order=asc/desc`；
  `depth=5` 单次最多跨 1 个交易日。
- `/api/v1/bars` 目前按需从 Tick 聚合 `Minute`、`ThreeMinutes`、`FiveMinutes`、
  `FifteenMinutes`、`ThirtyMinutes`、`Hour`，未物化历史 K 线表。
- `/api/v1/ticks/latest` 读取 `MarketPushService` 进程内最新快照缓存，支持
  `instrumentIds`（最多 `MaxInstrumentsPerLatest`）与 `depth=0/1/5`；独立 API 未连接
  实时行情时返回 `409 data_not_ready`。CTP 适配器现已采集买卖盘口第 2～5 档并作为
  `Depth` 事件进入统一事件流；SignalR `MarketSubscription.Depth` 支持 `1`（默认 L1）
  与 `5`（附加 `bids`/`asks` 五档数组）。
- 当 `source=auto` 或 `live` 查询当前交易日且尚无归档分区时，`/api/v1/ticks` 与
  `/api/v1/bars` 返回 `409 data_not_ready`，提示改用实时快照/SignalR。
- 旧端点说明：`/api/bars` 仍读取会话 DuckDB，`/api/archive/bars` 仍读取旧
  `ParquetArchive`（`archive-catalog.json`），暂未改为统一数据湖的兼容别名；
  新客户端应统一使用 `/api/v1/*`。
- 错误统一返回 RFC 7807 `ProblemDetails`，并带稳定 `code`
  （`invalid_query`、`invalid_cursor`、`instrument_not_found`、`range_too_large`、
  `page_size_exceeded`、`data_not_ready`、`calendar_unavailable` 等）。

## 2. 统一原则

1. **一个 Tick 模型**：`MarketTickSnapshotV1`，实时归档和历史导入都落成同一逻辑 schema。
2. **一个合约 ID**：服务端用 `instrumentId`；客户端可用 `exchange + symbol` 查询，
   服务端负责解析，不允许客户端自己拼 ID。
3. **一个时间模型**：
   - `tradingDay`：交易日，夜盘归属下一交易日；
   - `businessDate`：实际日历日期；
   - `exchangeTime`：业务日期 + 交易所时间 + 毫秒，Asia/Shanghai；
   - 查询和分区以 `tradingDay` 为主，展示和跨市场对齐用 `exchangeTime`。
4. **一个数据源字段**：每条 Tick 带 `source`（`jinshuyuan` / `live`）和 `qualityFlags`。
5. **一个分页规则**：不透明 `cursor`，不使用 offset；默认 `limit=1000`，最大 5000。
6. **一个错误模型**：RFC 7807 `ProblemDetails` + 稳定 `code`。
7. **客户端不持有供应商差异**：金数源 CSV 的 44 列、CTP 事件拆分、DuckDB 表结构
   都由服务端消化。

## 3. 数据流

```text
CTP MD
  ↓
Worker / MarketEventHub
  ├─→ market_raw_events（实时事实源，DuckDB）
  ├─→ market_bars_1m / derived（实时 K 线）
  ├─→ MarketPushService（SignalR 最新值/原始流）
  └─→ LiveTickArchiver（收盘后）
         ↓
      history/ticks/source=live/...

金数源 RAR
  ↓
JinshuyuanImport
  ↓
history/ticks/source=jinshuyuan/...

history/ticks/{source=live | source=jinshuyuan}
  ↓
DuckDB read_parquet 视图 / HistoricalTickReader
  ↓
/api/v1/ticks、/api/v1/bars、/api/v1/coverage
```

关键点：**每日采集不是另一套 API**。收盘后把实时事件投影成与历史导入相同的
`MarketTickSnapshotV1`，写入 `source=live` 分区；统一 API 的 `auto` 路由按交易日
选择可用来源。

## 4. 统一 Tick 模型

### 4.1 线协议

```csharp
public sealed record MarketTickSnapshot(
    long InstrumentId,
    DateOnly TradingDay,
    DateOnly BusinessDate,
    DateTimeOffset ExchangeTime,
    DateTimeOffset ReceiveTime,
    long Sequence,
    string Source,
    decimal? LastPrice,
    long Volume,
    decimal? Turnover,
    long? OpenInterest,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? PrevSettlement,
    decimal? Settlement,
    decimal? UpperLimit,
    decimal? LowerLimit,
    decimal? AveragePrice,
    MarketDepthLevel[]? Bids,
    MarketDepthLevel[]? Asks,
    int QualityFlags);

public sealed record MarketDepthLevel(decimal Price, long Size);
```

约定：

- `Bids`/`Asks` 按一档到五档排列；`depth=1` 时长度为 1，`depth=5` 时长度为 5。
- 空档用 `price=0, size=0` 表示，不能省略数组位置。
- `Volume`、`Turnover` 是交易日累计值，不是单笔值。
- `Source` 取值：`jinshuyuan`、`live`。
- `QualityFlags` 与历史导入方案共用位定义；实时 `DataQuality` 映射到同一套位。
- 历史导入的 `ReceiveTime` 等于 `ExchangeTime`；实时数据保留真实接收时间。

### 4.2 为什么不用现有 `MarketTickDto` 直接统一

现有 `MarketTickDto` 是实时推送的 L1 合并快照，只有买一/卖一，没有五档、
`tradingDay`、`businessDate`、`source`。历史 Tick 需要五档和完整时间语义。
统一模型在保留 L1 字段的同时增加可选五档；实时推送可以按 `depth` 只发 L1，
历史查询可以发五档，客户端按需选择。

## 5. API 契约

### 5.1 基础约定

```text
Base URL:  http://127.0.0.1:5080
API 版本:  /api/v1
认证:      X-API-Key: <key>
Scope:     marketdata.read（查询）；marketdata.stream（SignalR）
内容类型:  application/json
时间格式:  ISO 8601，带 +08:00 偏移
```

旧端点 `/api/schema`、`/api/instruments`、`/api/bars`、`/api/archive/bars`
保留为兼容别名；新客户端只用 `/api/v1/*`。

### 5.2 端点总览

| 方法 | 路径 | 用途 | Scope |
|---|---|---|---|
| GET | `/api/v1/capabilities` | 服务时间、数据范围、限制 | read |
| GET | `/api/v1/instruments` | 合约 ID + 数据覆盖 | read |
| GET | `/api/v1/ticks` | 单合约 Tick 分页查询 | read |
| POST | `/api/v1/ticks/query` | 多合约 Tick 查询（可选，Phase 2） | read |
| GET | `/api/v1/ticks/latest` | 最新快照（多合约） | read |
| GET | `/api/v1/bars` | 分钟/派生 K 线 | read |
| GET | `/api/v1/coverage` | 按交易日的覆盖与质量 | read |
| GET | `/api/v1/calendar` | 交易日/交易时段 | read |
| POST | `/api/v1/exports/ticks` | 大数据异步导出（Phase 3） | read/export |
| SignalR | `/hub/marketdata` | 实时推送 | stream |

### 5.3 `GET /api/v1/capabilities`

```json
{
  "schemaVersion": 1,
  "serverTime": "2026-12-14T14:30:00+08:00",
  "tradingDay": "2026-12-14",
  "sources": [
    {
      "name": "jinshuyuan",
      "kind": "history",
      "from": "2020-01-02",
      "to": "2026-06-30",
      "tickDepth": 5
    },
    {
      "name": "live",
      "kind": "live",
      "from": "2026-07-01",
      "to": "2026-12-14",
      "tickDepth": 5
    }
  ],
  "resolutions": [
    "Minute",
    "ThreeMinutes",
    "FiveMinutes",
    "FifteenMinutes",
    "ThirtyMinutes",
    "SixtyMinutes"
  ],
  "limits": {
    "maxTickPageSize": 5000,
    "maxInstrumentsPerLatest": 200,
    "maxInstrumentsPerStream": 200
  }
}
```

### 5.4 `GET /api/v1/instruments`

```http
GET /api/v1/instruments?exchange=SHFE&product=AG&symbol=AG2702
```

```json
[
  {
    "instrumentId": 42,
    "exchange": "SHFE",
    "product": "AG",
    "symbol": "AG2702",
    "securityType": "Future",
    "currency": "CNY",
    "expiry": "2027-02-15",
    "coverage": {
      "history": {
        "from": "2020-01-02",
        "to": "2026-06-30",
        "sources": ["jinshuyuan"]
      },
      "live": {
        "from": "2026-07-01",
        "to": "2026-12-14",
        "sources": ["live"]
      }
    }
  }
]
```

`instrumentId` 是后续所有查询的主键；客户端应缓存合约列表，不要每次查询都解析。

### 5.5 `GET /api/v1/ticks`

参数：

| 参数 | 必填 | 说明 |
|---|---|---|
| `instrumentId` | 二选一 | 合约 ID |
| `exchange` + `symbol` | 二选一 | 例如 `SHFE` + `AG2702` |
| `tradingDay` | 二选一 | `yyyy-MM-dd`，按交易日查询 |
| `from` / `to` | 二选一 | 半开区间 `[from, to)`，ISO 8601 |
| `source` | 否 | `auto`（默认）/ `live` / `history` |
| `depth` | 否 | `0`、`1`（默认）、`5` |
| `limit` | 否 | 默认 1000，最大 5000 |
| `cursor` | 否 | 上一页返回的不透明游标 |
| `order` | 否 | `asc`（默认）/ `desc` |
| `excludeQualityFlags` | 否 | `TickQualityFlags` 位掩码（0..524287）；带任一匹配位的 Tick 会被过滤 |

约束：

- `tradingDay` 与 `from/to` 不能同时使用。
- `depth=5` 时单次查询最多跨 1 个交易日；跨日请按交易日分页。
- `source=auto` 按覆盖范围选择来源；返回的每条 Tick 带实际 `source`。
- 无数据返回 `200` + 空数组；未知合约返回 `404` + `instrument_not_found`。
- `excludeQualityFlags` 用于研究/回测时排除异常行，例如 `excludeQualityFlags=8` 排除 `CrossedBook`（`1<<3`）；越界或负数返回 `400 invalid_query`。

示例：

```http
GET /api/v1/ticks?exchange=SHFE&symbol=AG2702&tradingDay=2026-06-30&depth=5&limit=2&order=asc
X-API-Key: <key>
```

```json
{
  "schemaVersion": 1,
  "requestedSource": "auto",
  "resolvedSource": "jinshuyuan",
  "instrumentId": 42,
  "tradingDay": "2026-06-30",
  "nextCursor": "eyJkIjoiMjAyNi0wNi0zMCIsInQiOjE3ODE3MjM2MDA1MDAsInMiOjJ9",
  "hasMore": true,
  "ticks": [
    {
      "instrumentId": 42,
      "tradingDay": "2026-06-30",
      "businessDate": "2026-06-29",
      "exchangeTime": "2026-06-29T21:00:00.500+08:00",
      "receiveTime": "2026-06-29T21:00:00.500+08:00",
      "sequence": 1,
      "source": "jinshuyuan",
      "lastPrice": 6036.0,
      "volume": 560,
      "turnover": 50491785.0,
      "openInterest": 289077,
      "open": 6010.0,
      "high": 6015.0,
      "low": 6010.0,
      "prevSettlement": 6008.0,
      "settlement": 0.0,
      "upperLimit": 6428.0,
      "lowerLimit": 5587.0,
      "averagePrice": 90163.9018,
      "bids": [
        { "price": 6013.0, "size": 73 },
        { "price": 0.0, "size": 0 },
        { "price": 0.0, "size": 0 },
        { "price": 0.0, "size": 0 },
        { "price": 0.0, "size": 0 }
      ],
      "asks": [
        { "price": 6014.0, "size": 37 },
        { "price": 0.0, "size": 0 },
        { "price": 0.0, "size": 0 },
        { "price": 0.0, "size": 0 },
        { "price": 0.0, "size": 0 }
      ],
      "qualityFlags": 0
    }
  ]
}
```

> 示例中的 `instrumentId=42` 只是占位；实际 ID 以 `/api/v1/instruments` 返回为准。
> `exchangeTime` 是 2026-06-29 晚，但 `tradingDay` 是 2026-06-30，这是夜盘的正常语义。

游标翻页：

```http
GET /api/v1/ticks?instrumentId=42&tradingDay=2026-06-30&depth=5&limit=5000&cursor=<nextCursor>
```

### 5.6 `GET /api/v1/ticks/latest`

```http
GET /api/v1/ticks/latest?instrumentIds=42,43&depth=5
```

```json
{
  "serverTime": "2026-12-14T14:30:00.123+08:00",
  "tradingDay": "2026-12-14",
  "ticks": [
    {
      "instrumentId": 42,
      "tradingDay": "2026-12-14",
      "businessDate": "2026-12-14",
      "exchangeTime": "2026-12-14T14:29:59.500+08:00",
      "receiveTime": "2026-12-14T14:29:59.512+08:00",
      "sequence": 918273,
      "source": "live",
      "lastPrice": 6036.0,
      "volume": 148856,
      "turnover": 13416293475.0,
      "openInterest": 289206,
      "bids": [{ "price": 6036.0, "size": 33 }],
      "asks": [{ "price": 6037.0, "size": 10 }],
      "qualityFlags": 0
    }
  ]
}
```

`latest` 读进程内最新快照缓存，不查 Parquet；适合 Web 首屏、WPF 状态栏和 CLI
一次性查询。持续更新请用 SignalR。

实现说明：`instrumentIds` 必填，逗号分隔，最多 `MarketDataApi:MaxInstrumentsPerLatest`（默认 200）个；
`depth=0` 不返回盘口，`depth=1` 返回一档，`depth=5` 返回五档（缺失档位补 `0`）。缓存为空时返回
`409 data_not_ready`。`tradingDay` 优先按合约交易时段与交易日历解析，无法解析时回退为业务日期。

### 5.7 `GET /api/v1/bars`

```http
GET /api/v1/bars?instrumentId=42&resolution=Minute&tradingDay=2026-06-30
```

返回结构与现有 `MarketBarListResponse` 一致，增加：

- `source`：实际来源；
- `requestedSource` / `resolvedSource`；
- `tradingDay` 支持夜盘归属。

历史 Tick 导入后，Phase 4 生成 `historical_bars_1m`；在它完成前，`source=history`
的 bar 请求返回 `409 data_not_ready`，客户端可回退到 `source=live`。

`/api/v1/bars` 支持可选 `excludeQualityFlags`（0..524287），聚合前先过滤带匹配质量位的 Tick，
便于研究视图剔除异常行。

### 5.8 `GET /api/v1/coverage`

```http
GET /api/v1/coverage?instrumentId=42&from=2026-06-01&to=2026-06-30
```

```json
{
  "instrumentId": 42,
  "from": "2026-06-01",
  "to": "2026-06-30",
  "days": [
    {
      "tradingDay": "2026-06-30",
      "source": "jinshuyuan",
      "sessions": ["Night", "Morning-1", "Morning-2", "Afternoon"],
      "firstExchangeTime": "2026-06-29T20:59:00.500+08:00",
      "lastExchangeTime": "2026-06-30T15:00:00.500+08:00",
      "tickCount": 59311,
      "complete": true,
      "qualityFlags": 0
    }
  ]
}
```

`coverage` 是客户端判断“能不能回测/能不能画图”的依据，不要用文件是否存在猜测。

### 5.9 错误模型

```json
{
  "type": "https://httpstatuses.com/400",
  "title": "Invalid tick query",
  "status": 400,
  "detail": "depth=5 单次查询最多跨 1 个交易日。",
  "code": "range_too_large",
  "traceId": "00-..."
}
```

稳定 `code`：

| HTTP | code | 含义 |
|---:|---|---|
| 400 | `invalid_query` | 参数组合非法 |
| 400 | `invalid_cursor` | 游标过期/损坏 |
| 401 | `unauthorized` | 缺少/无效 API Key |
| 403 | `forbidden` | Scope 不足 |
| 404 | `instrument_not_found` | 合约不存在 |
| 404 | `data_not_found` | 范围内无数据 |
| 409 | `data_not_ready` | 历史 bar/当日 Tick 尚未归档 |
| 413 | `page_size_exceeded` | 超过最大分页 |
| 429 | `rate_limited` | 触发限流 |
| 503 | `calendar_unavailable` | 交易日历目录/文件缺失或无效 |
| 503 | `source_unavailable` | 数据源暂不可用 |

### 5.10 `GET /api/v1/calendar`

```http
GET /api/v1/calendar?from=2026-12-01&to=2027-01-31
```

```json
{
  "schemaVersion": 1,
  "timezone": "Asia/Shanghai",
  "from": "2026-12-01",
  "to": "2027-01-31",
  "coveredFrom": "2025-12-31",
  "coveredTo": "2027-12-31",
  "tradingDays": ["2026-12-01", "..."],
  "nightSessionClosed": ["2026-12-31"],
  "sources": ["https://www.shfe.cn/services/calenderandholidays/holiday/"],
  "reviewedAt": "2026-12-27"
}
```

- `from`/`to` 省略时返回已加载日历的完整覆盖范围；只提供一端时默认按该年 1 月 1 日
  或 12 月 31 日补齐。
- 请求范围超出已加载日历覆盖范围返回 `400 invalid_query`；单次最多 800 天，
  超过返回 `400 range_too_large`；日历目录缺失或文件无效返回 `503 calendar_unavailable`。
- `nightSessionClosed` 的日期是夜盘开始日（当晚无夜盘），与 `src/Data/Reference/calendars/README.md` 一致。

## 6. 数据源路由

### 6.1 `source` 语义

| 值 | 行为 |
|---|---|
| `history` | 只读历史 Parquet（金数源导入 + 已归档 live） |
| `live` | 只读实时 DuckDB/最新快照缓存 |
| `auto` | 按 `coverage` 和交易日自动选择 |

### 6.2 `auto` 规则

1. 先确定请求的 `tradingDay`（夜盘按交易日，不按自然日）。
2. 如果该交易日有 `jinshuyuan` 覆盖 → 用 `source=jinshuyuan`。
3. 否则如果有 `live` 归档 → 用 `source=live`。
4. 否则如果该交易日是当前交易日 → 用实时缓存/DuckDB；全量 Tick 历史未就绪时
   返回 `409 data_not_ready`，客户端改用 `/ticks/latest` + SignalR。
5. 范围跨多个交易日时，按日选择来源；响应 `resolvedSource="mixed"`，每条 Tick
   自带 `source`，游标包含来源和交易日。

优先级可配置：

```json
"MarketDataApi": {
  "SourcePriority": ["jinshuyuan", "live"],
  "MaxTickPageSize": 5000,
  "MaxDepthFiveRangeDays": 1,
  "QueryTimeoutSeconds": 10
}
```

### 6.3 覆盖边界示例

```text
2020-01-02 ────────────── 2026-06-30   2026-07-01 ────── 今天
       jinshuyuan 历史导入                  live 每日归档
                                        今天：实时缓存 + SignalR
```

- 查询 `2026-06-30` → `jinshuyuan`
- 查询 `2026-07-15` → `live`
- 查询今天 → `live`（latest/SignalR）
- 查询 `2026-06-01..2026-07-31` → 按日混合，`resolvedSource="mixed"`

## 7. 每日采集如何接入

新增 `LiveTickArchiver`（Phase 2）：

1. 收盘后（复用 Worker `ArchiveSchedule`）按交易日读取 `market_raw_events`。
2. 按 `(instrument, exchangeTime)` 分组合并 Trade/Quote/Depth/State，投影成
   `MarketTickSnapshotV1`。
3. 写入 `history/ticks/source=live/exchange=.../trading_day=.../ticks.parquet`。
4. 更新 `coverage` 目录；如果同一天已有 `jinshuyuan`，标记 `superseded`，默认不覆盖。
5. API 的 `auto` 路由立即可见，不需要改客户端。

这样“每天采集”与“历史导入”最终落到同一个查询模型：

```text
source=jinshuyuan → 历史补全
source=live       → 每日持续增量
```

当前交易日的盘中 Tick：

- 首选 `/api/v1/ticks/latest` + SignalR；
- 如果需要盘中历史 Tick 曲线，Phase 3 增加 `market_tick_snapshots` 实时表，
  与收盘归档同 schema；在此之前，盘中 Tick 历史返回 `409 data_not_ready`，
  不要让客户端去读 DuckDB。

## 8. Web（Vue 3 + TypeScript）示例

### 8.1 开发环境代理

浏览器同源访问，避免 CORS 和把 Key 写进前端包：

```ts
// vite.config.ts
import { defineConfig } from "vite";
import vue from "@vitejs/plugin-vue";

export default defineConfig({
  plugins: [vue()],
  server: {
    proxy: {
      "/api": {
        target: "http://127.0.0.1:5080",
        changeOrigin: true
      },
      "/hub": {
        target: "http://127.0.0.1:5080",
        changeOrigin: true,
        ws: true
      }
    }
  }
});
```

### 8.2 类型与 REST 客户端

类型由 OpenAPI 生成，不手工复制 DTO：

```bash
npx openapi-typescript http://127.0.0.1:5080/openapi/v1.json \
  -o src/api/market-data-schema.d.ts
```

```ts
// src/api/marketData.ts
import type { components } from "./market-data-schema";

export type MarketTickSnapshot =
  components["schemas"]["MarketTickSnapshot"];
export type MarketTickPage =
  components["schemas"]["MarketTickPage"];

const apiKey = import.meta.env.VITE_MARKETDATA_API_KEY;

function headers(): HeadersInit {
  return apiKey ? { "X-API-Key": apiKey } : {};
}

export async function getTicks(params: {
  instrumentId: number;
  tradingDay: string;
  depth?: 1 | 5;
  limit?: number;
  cursor?: string;
  signal?: AbortSignal;
}): Promise<MarketTickPage> {
  const query = new URLSearchParams({
    instrumentId: String(params.instrumentId),
    tradingDay: params.tradingDay,
    depth: String(params.depth ?? 5),
    limit: String(params.limit ?? 1000)
  });
  if (params.cursor) {
    query.set("cursor", params.cursor);
  }

  const response = await fetch(`/api/v1/ticks?${query}`, {
    headers: headers(),
    signal: params.signal
  });
  if (!response.ok) {
    const problem = await response.json();
    throw new Error(`${problem.code}: ${problem.detail}`);
  }
  return response.json();
}

export async function getLatest(instrumentIds: number[]) {
  const query = new URLSearchParams({
    instrumentIds: instrumentIds.join(","),
    depth: "5"
  });
  const response = await fetch(`/api/v1/ticks/latest?${query}`, {
    headers: headers()
  });
  if (!response.ok) {
    throw new Error(await response.text());
  }
  return response.json();
}
```

> 生产环境不要把长期 API Key 放进 `VITE_*`。推荐由同源 BFF/反向代理持有 Key，
> 浏览器只访问同源 `/api`；本地开发才用 `.env.local` 临时 Key，且不提交仓库。

### 8.3 Vue 组件：历史 + 实时

```vue
<script setup lang="ts">
import { onMounted, onUnmounted, ref } from "vue";
import {
  HubConnectionBuilder,
  type HubConnection,
  type HubConnectionState
} from "@microsoft/signalr";
import { getLatest, getTicks, type MarketTickSnapshot } from "@/api/marketData";

const ticks = ref<MarketTickSnapshot[]>([]);
const latest = ref<MarketTickSnapshot | null>(null);
let connection: HubConnection | null = null;
let subscription: { dispose(): void } | null = null;

onMounted(async () => {
  const page = await getTicks({
    instrumentId: 42,
    tradingDay: "2026-06-30",
    depth: 5,
    limit: 200
  });
  ticks.value = page.ticks;

  const snapshot = await getLatest([42]);
  latest.value = snapshot.ticks[0] ?? null;

  connection = new HubConnectionBuilder()
    .withUrl("/hub/marketdata", {
      accessTokenFactory: () => import.meta.env.VITE_MARKETDATA_API_KEY ?? ""
    })
    .withAutomaticReconnect()
    .build();

  await connection.start();

  subscription = connection
    .stream("Stream", {
      instrumentIds: [42],
      mode: "Latest",
      depthLevels: 5
    })
    .subscribe({
      next: (batch) => {
        for (const tick of batch.ticks) {
          latest.value = tick;
        }
      },
      error: (error) => console.error("marketdata stream", error)
    });
});

onUnmounted(async () => {
  subscription?.dispose();
  await connection?.stop();
});
</script>

<template>
  <div>
    <p v-if="latest">
      {{ latest.instrumentId }} 最新 {{ latest.lastPrice }}
      买一 {{ latest.bids?.[0]?.price }} / 卖一 {{ latest.asks?.[0]?.price }}
    </p>
    <ul>
      <li v-for="tick in ticks" :key="tick.sequence">
        {{ tick.exchangeTime }} {{ tick.lastPrice }} {{ tick.volume }}
      </li>
    </ul>
  </div>
</template>
```

## 9. WPF（.NET 11）示例

### 9.1 共享客户端

WPF 和 CLI 共用一个 C# 客户端，不各自复制 HTTP/SignalR 逻辑：

```csharp
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR.Client;

public sealed class MarketDataClient : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HttpClient _http;
    private readonly HubConnection _hub;

    public MarketDataClient(string baseUrl, string apiKey)
    {
        _http = new HttpClient
        {
            BaseAddress = new Uri(baseUrl)
        };
        _http.DefaultRequestHeaders.Add("X-API-Key", apiKey);

        _hub = new HubConnectionBuilder()
            .WithUrl($"{baseUrl}/hub/marketdata", options =>
            {
                options.Headers["X-API-Key"] = apiKey;
                options.Transports =
                    Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets;
            })
            .WithAutomaticReconnect()
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.Converters.Add(
                    new JsonStringEnumConverter());
            })
            .Build();
    }

    public async Task<MarketTickPage> GetTicksAsync(
        long instrumentId,
        DateOnly tradingDay,
        int depth = 5,
        int limit = 5000,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        var url =
            $"/api/v1/ticks?instrumentId={instrumentId}" +
            $"&tradingDay={tradingDay:yyyy-MM-dd}" +
            $"&depth={depth}&limit={limit}";
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            url += $"&cursor={Uri.EscapeDataString(cursor)}";
        }

        return await _http.GetFromJsonAsync<MarketTickPage>(
                url,
                JsonOptions,
                cancellationToken)
            ?? throw new InvalidOperationException("Empty tick response.");
    }

    public async Task<MarketLatestResponse> GetLatestAsync(
        IReadOnlyCollection<long> instrumentIds,
        int depth = 5,
        CancellationToken cancellationToken = default)
    {
        var ids = string.Join(',', instrumentIds);
        return await _http.GetFromJsonAsync<MarketLatestResponse>(
                $"/api/v1/ticks/latest?instrumentIds={ids}&depth={depth}",
                JsonOptions,
                cancellationToken)
            ?? throw new InvalidOperationException("Empty latest response.");
    }

    public async IAsyncEnumerable<MarketPushBatch> StreamAsync(
        IReadOnlyCollection<int> instrumentIds,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken cancellationToken)
    {
        if (_hub.State == HubConnectionState.Disconnected)
        {
            await _hub.StartAsync(cancellationToken);
        }

        var subscription = new MarketSubscription(
            instrumentIds.ToArray(),
            Kind: null,
            Mode: MarketPushMode.Latest,
            DepthLevels: 5);

        await foreach (var batch in _hub.StreamAsync<MarketPushBatch>(
            "Stream",
            subscription,
            cancellationToken))
        {
            yield return batch;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync();
        _http.Dispose();
    }
}
```

> `MarketTickPage`、`MarketLatestResponse`、`MarketSubscription`、`MarketPushBatch`
> 应来自 `TradingStudio.Shared.MarketData`，由服务端和客户端共同引用；不要在
> WPF/CLI 里手写一份 DTO。

### 9.2 WPF 窗口绑定

```csharp
using System.Collections.ObjectModel;
using System.Windows;

public partial class MainWindow : Window
{
    private readonly MarketDataClient _client =
        new("http://127.0.0.1:5080", Environment.GetEnvironmentVariable("MARKETDATA_API_KEY")!);
    private readonly CancellationTokenSource _cts = new();

    public ObservableCollection<MarketTickSnapshot> Ticks { get; } = [];
    public MarketTickSnapshot? Latest { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        Loaded += OnLoaded;
        Closed += (_, _) => _cts.Cancel();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var page = await _client.GetTicksAsync(
            42,
            new DateOnly(2026, 6, 30),
            depth: 5,
            limit: 200,
            cancellationToken: _cts.Token);

        foreach (var tick in page.Ticks)
        {
            Ticks.Add(tick);
        }

        _ = Task.Run(StreamAsync);
    }

    private async Task StreamAsync()
    {
        await foreach (var batch in _client.StreamAsync([42], _cts.Token))
        {
            await Dispatcher.InvokeAsync(() =>
            {
                foreach (var tick in batch.Ticks)
                {
                    Latest = tick;
                }
            });
        }
    }
}
```

要点：

- 所有集合更新回到 `Dispatcher`；
- 窗口关闭取消 `CancellationToken`，`await foreach` 结束并释放 Hub；
- `WithAutomaticReconnect()` 只负责重连，重连后重新调用 `StreamAsync`，服务端会先发快照；
- API Key 从 Windows Credential Manager/环境变量读取，不写进 XAML 或源码。

## 10. CLI 示例

### 10.1 PowerShell / curl

```powershell
$base = "http://127.0.0.1:5080"
$headers = @{ "X-API-Key" = $env:MARKETDATA_API_KEY }

# 1. 解析合约
$inst = Invoke-RestMethod -Headers $headers `
  "$base/api/v1/instruments?exchange=SHFE&product=AG&symbol=AG2702"
$id = $inst[0].instrumentId

# 2. 查一个交易日的五档 Tick
$page = Invoke-RestMethod -Headers $headers `
  "$base/api/v1/ticks?instrumentId=$id&tradingDay=2026-06-30&depth=5&limit=5000"
$page.ticks | Export-Csv .\ag2702-20260630.csv -NoTypeInformation

# 3. 最新快照
Invoke-RestMethod -Headers $headers `
  "$base/api/v1/ticks/latest?instrumentIds=$id&depth=5"

# 4. 覆盖范围
Invoke-RestMethod -Headers $headers `
  "$base/api/v1/coverage?instrumentId=$id&from=2026-06-01&to=2026-06-30"
```

游标翻页：

```powershell
$cursor = $null
do {
  $url = "$base/api/v1/ticks?instrumentId=$id&tradingDay=2026-06-30&depth=5&limit=5000"
  if ($cursor) {
    $url += "&cursor=$([uri]::EscapeDataString($cursor))"
  }
  $page = Invoke-RestMethod -Headers $headers $url
  $page.ticks | Export-Csv .\ag2702-20260630.csv -Append -NoTypeInformation
  $cursor = $page.nextCursor
} while ($page.hasMore)
```

```bash
KEY="$MARKETDATA_API_KEY"
curl -s -H "X-API-Key: $KEY" \
  "http://127.0.0.1:5080/api/v1/ticks?exchange=SHFE&symbol=AG2702&tradingDay=2026-06-30&depth=5&limit=2" \
  | jq '.ticks[] | {exchangeTime, lastPrice, volume, bid1: .bids[0], ask1: .asks[0]}'
```

### 10.2 未来 CLI 命令形态

CLI 使用同一个 C# 客户端库，不直接读 DuckDB/Parquet：

```text
tradingstudio marketdata ticks \
  --symbol AG2702 --trading-day 2026-06-30 --depth 5 --format csv --output ag2702.csv

tradingstudio marketdata latest --symbol AG2702 --depth 5

tradingstudio marketdata stream --symbol AG2702 --mode latest --depth 5

tradingstudio marketdata coverage --symbol AG2702 --from 2026-06-01 --to 2026-06-30
```

返回码约定：

- `0` 成功；
- `2` 参数错误；
- `3` 认证失败；
- `4` 无数据；
- `5` 服务端/网络错误。

## 11. 三类客户端支持矩阵

| 能力 | Web (Vue) | WPF | CLI |
|---|---|---|---|
| REST 历史 Tick | `fetch` / OpenAPI 类型 | `HttpClient` | `HttpClient` / `curl` |
| 实时推送 | `@microsoft/signalr` | SignalR .NET | 可选 |
| 最新快照 | `/ticks/latest` 或 SignalR | `/ticks/latest` 或 SignalR | `/ticks/latest` |
| 认证 | 同源 BFF/短期令牌 | `X-API-Key` | `X-API-Key` 环境变量 |
| 大导出 | 异步导出/下载 | 异步导出/下载 | 异步导出/CSV |
| 类型来源 | OpenAPI 生成 | Shared Contracts | Shared Contracts |
| 线程/UI | Vue 响应式 | Dispatcher | 控制台 |

## 12. 服务端落地位置

```text
src/Shared/TradingStudio.Shared.MarketData/       # 线协议 DTO、枚举、错误码
src/Server/MarketData/
├─ TradingStudio.MarketData.Api/
│  ├─ Endpoints/MarketDataV1Endpoints.cs
│  ├─ Services/MarketDataQueryRouter.cs          # auto/history/live 路由
│  ├─ Services/HistoricalTickQueryService.cs     # Parquet/DuckDB
│  ├─ Services/LiveSnapshotService.cs            # 最新快照缓存
│  └─ Dtos/                                      # 仅服务端内部 DTO
├─ TradingStudio.MarketData.Historical/          # 历史 Tick 读取器
└─ TradingStudio.MarketData.Worker/
   └─ LiveTickArchiver.cs                        # 收盘后 source=live 归档
src/Clients/shared/TradingStudio.Client.MarketData/  # WPF/CLI 共用客户端
```

约束：

- `Api` 不直接引用 CTP 适配器；
- 客户端不引用 `Persistence.DuckDB`、`Archive.Parquet`、`Consumer`；
- 回测/Agent 服务端可直接引用 `Historical` 读取器，但必须使用同一个
  `MarketTickSnapshotV1` 契约；
- Web 类型从 OpenAPI 生成，WPF/CLI 从 Shared Contracts 引用，避免两套 DTO 漂移。

## 13. 实施顺序

### Phase 1：统一契约 + 历史查询

- 建立 `TradingStudio.Shared.MarketData` DTO；
- 增加 `/api/v1/capabilities`、`/instruments`、`/ticks`、`/coverage`；
- `/ticks` 先只支持 `source=history`，读取金数源 Parquet；
- 保留旧 `/api/*`；
- OpenAPI 生成 Web 类型；
- 用 AG2702/2026-06-30 做端到端示例。

### Phase 2：每日归档 + auto 路由

- 增加 `LiveTickArchiver`，收盘后写 `source=live`；
- 增加 `/ticks/latest` 和 `source=auto`；
- WPF/CLI 共用客户端库；
- Web 用 SignalR + REST 组合。

### Phase 3：盘中 Tick 历史 + 导出

- `market_tick_snapshots` 或实时快照表；
- `/api/v1/exports/ticks` 异步导出；
- 回测/Agent 批量读取接口；
- 限流、审计、指标。

### Phase 4：性能与治理

- 按品种/日期 compact Parquet；
- 查询缓存；
- 数据版本/修订；
- 客户端 SDK 发布与兼容性测试。

## 14. 验收标准

1. Web、WPF、CLI 使用同一个 Base URL 和同一套 `/api/v1` 契约；
2. 同一个合约/交易日，`source=history` 与 `source=live` 返回相同字段结构；
3. 夜盘 `tradingDay` 与 `exchangeTime` 正确，客户端不需要自己判断跨日；
4. 分页无重复/无遗漏，`cursor` 可跨进程重启使用；
5. `depth=1` 与 `depth=5` 字段一致，空档位置不丢失；
6. `auto` 在金数源覆盖日和 live 归档日之间无缝切换；
7. Web 不在生产包中暴露长期 API Key；
8. WPF UI 线程不因推送阻塞；
9. CLI 能完成“解析合约 → 分页拉取 → CSV 导出”闭环；
10. OpenAPI、Shared Contracts、服务端 DTO 三者一致，CI 有契约测试。
