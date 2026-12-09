# MarketData 实时推送与 API Key 认证

本文说明当前 V1.1 的实时数据通道：**SignalR over WebSocket（JSON）+ 进程内消费**。
自定义二进制协议、gRPC 和 SSE 不再作为目标通道。

## 1. 通信模型

| 通道 | 用途 | 状态 |
| --- | --- | --- |
| SignalR `/hub/marketdata` | Tick 实时推送，WebSocket + JSON | 当前唯一实时推送通道 |
| 进程内 `IMarketDataConsumer` / `MarketEventHub` | Worker 内部 Raw、K 线、推送服务 | 不跨网络 |
| HTTP REST | `/api/schema`、`/api/instruments`、`/api/bars`、`/api/archive/bars` | 历史、合约映射与元数据查询，不属于推送 |

服务端默认只允许 WebSocket 传输（`MarketPush:Transports=WebSockets`）。测试环境使用
`WebApplicationFactory` 的 TestServer，可临时改为 LongPolling，仅用于测试。

SignalR 服务端方法：

```csharp
IAsyncEnumerable<MarketPushBatch> Stream(
    MarketSubscription subscription,
    CancellationToken cancellationToken)
```

`MarketSubscription`：

```csharp
public sealed record MarketSubscription(
    int[]? InstrumentIds,
    MarketEventKind? Kind = null,
    MarketPushMode Mode = MarketPushMode.Latest);
```

- `InstrumentIds` 为空表示全部可用合约；单连接最多 200 个。
- `Kind` 为空表示所有事件类型；合并快照按内部包含的事件类型过滤。
- `Mode=Latest`：UI/监控，同一合约同一窗口只保留最新快照。
- `Mode=Raw`：交易辅助，不合并，按批量保留每条快照。

`MarketPushBatch`：

```csharp
public sealed record MarketPushBatch(
    long BatchSequence,
    DateTimeOffset ServerTime,
    bool IsSnapshot,
    MarketTickDto[] Ticks);

public sealed record MarketTickDto(
    int InstrumentId,
    long Sequence,
    long ExchangeTimeUnixMs,
    long ReceiveTimeUnixMs,
    decimal? LastPrice,
    long Volume,
    decimal? Turnover,
    decimal? OpenInterest,
    decimal? BidPrice1,
    long? BidSize1,
    decimal? AskPrice1,
    long? AskSize1,
    int Flags);
```

一条 `MarketTickDto` 对应一次标准化快照，服务端已合并 Trade/Quote/State。
`Volume`、`Turnover` 是交易日累计值。`Flags` 位：

| 位 | 名称 | 含义 |
| ---: | --- | --- |
| 1 | Stale | 数据可能过期 |
| 2 | Corrected | 修订数据 |
| 4 | Coalesced | Latest 模式跳过了中间快照 |
| 8 | Snapshot | 快照记录 |
| 16 | Replay | 补发记录（当前未使用） |

## 2. 认证与授权

### 2.1 API Key 传递方式

服务端按以下顺序读取：

1. `X-API-Key: <key>`（推荐，WPF/服务客户端）。
2. `Authorization: ApiKey <key>`。
3. `Authorization: Bearer <key>`（SignalR .NET 客户端默认 access token 位置）。
4. `access_token=<key>` 查询字符串，仅对 `/hub/marketdata` 生效；浏览器 WebSocket
   无法设置请求头时使用。

缺少 Key 返回 `401` 和 `WWW-Authenticate: ApiKey`；Key 有效但 Scope 不足返回 `403`。

### 2.2 Scope

| Scope | 允许访问 |
| --- | --- |
| `marketdata.read` | `/api/schema`、`/api/instruments`、`/api/bars`、`/api/archive/bars` |
| `marketdata.stream` | `/hub/marketdata`（SignalR 批量流） |

建议查询程序只发 `marketdata.read`，实时客户端只发 `marketdata.stream`。
`/live`、`/health`、`/metrics`、`/openapi/v1.json` 保持匿名，默认只监听
`127.0.0.1`；对外暴露时应在反向代理层限制来源并启用 HTTPS。

### 2.3 默认行为

`ApiKey:Enabled` 默认为 `false`，本地开发和测试无需 Key。生产环境必须开启：

- `ApiKey:Enabled=true` 时至少配置一个带 `Hash` 的 Key，否则启动校验失败；
- 仓库和 `appsettings.json` 只保存 SHA-256 哈希；
- 修改 Key 后重启 Worker/API 生效。

## 3. 配置与密钥生成

```json
"ApiKey": {
  "Enabled": true,
  "HeaderName": "X-API-Key",
  "Keys": [
    {
      "Name": "quant-reader",
      "Hash": "sha256:2f1c...（64 位小写十六进制）",
      "Scopes": [ "marketdata.read" ]
    },
    {
      "Name": "live-trader",
      "Hash": "sha256:9a7e...（64 位小写十六进制）",
      "Scopes": [ "marketdata.read", "marketdata.stream" ]
    }
  ]
},
"MarketPush": {
  "FlushTickMilliseconds": 25,
  "LatestBatchIntervalMilliseconds": 100,
  "RawBatchIntervalMilliseconds": 50,
  "MaxBatchSize": 256,
  "OutboundQueueBatches": 16,
  "MaxInstrumentsPerSubscription": 200,
  "MaxRawQueueLength": 2000,
  "SnapshotMergeWindowMilliseconds": 20,
  "Transports": "WebSockets"
}
```

生成随机 Key、哈希和配置片段：

```powershell
.\src\Ops\MarketData\security\new-apikey.ps1 -Name "quant-reader" -Scope read
```

脚本只在内存中生成随机值，明文 Key 仅打印一次，不写磁盘。将明文保存到密码
管理器，将 `Hash` 放入配置。

## 4. 客户端接入

### 4.1 .NET SignalR 客户端

```csharp
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Consumer;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;

var connection = new HubConnectionBuilder()
    .WithUrl("https://marketdata.example.com/hub/marketdata", options =>
    {
        options.Headers["X-API-Key"] = apiKey;
        options.Transports = HttpTransportType.WebSockets;
    })
    .WithAutomaticReconnect()
    .Build();

await connection.StartAsync();

var subscription = new MarketSubscription(
    [42, 43],
    MarketEventKind.Quote,
    MarketPushMode.Latest);

await foreach (var batch in connection.StreamAsync<MarketPushBatch>(
    "Stream",
    subscription,
    cancellationToken))
{
    foreach (var tick in batch.Ticks)
    {
        Console.WriteLine(
            $"{tick.InstrumentId} seq={tick.Sequence} " +
            $"bid={tick.BidPrice1} ask={tick.AskPrice1}");
    }
}
```

- 客户端和服务端都使用 SignalR JSON 协议；不引入 MessagePack 或自定义二进制。
- `WithAutomaticReconnect()` 只负责重连；重连后重新调用 `Stream`，服务端会先发快照。
- 连接建立后的第一个批次通常是 `IsSnapshot=true` 的当前快照。

### 4.2 浏览器 JavaScript

```html
<script src="https://cdn.jsdelivr.net/npm/@microsoft/signalr@10.0.0/dist/browser/signalr.min.js"></script>
<script>
const connection = new signalR.HubConnectionBuilder()
    .withUrl("/hub/marketdata", {
        accessTokenFactory: () => apiKey,
        transport: signalR.HttpTransportType.WebSockets
    })
    .withAutomaticReconnect()
    .build();

await connection.start();

const subscription = connection
    .stream("Stream", {
        instrumentIds: [42, 43],
        kind: "Quote",
        mode: "Latest"
    })
    .subscribe({
        next: (batch) => {
            for (const tick of batch.ticks) {
                console.log(tick.instrumentId, tick.sequence,
                            tick.bidPrice1, tick.askPrice1);
            }
        },
        complete: () => console.log("stream completed"),
        error: (error) => console.error(error)
    });

// subscription.dispose();
</script>
```

浏览器 WebSocket 不能设置自定义请求头，`accessTokenFactory` 会把 Key 放入
`access_token` 查询参数。**生产环境必须使用 HTTPS**，并确保反向代理不把完整
查询字符串写入访问日志。

### 4.3 历史数据

历史 K 线、合约元数据和归档查询仍使用 HTTP：

```powershell
curl.exe -H "X-API-Key: $env:MARKETDATA_API_KEY" `
  "http://127.0.0.1:5080/api/bars?instrumentId=42&resolution=Minute&start=2026-12-03T00:00:00Z&end=2026-12-04T00:00:00Z"

# 合约映射：用 API 返回的 instrumentId 再查询 K 线
Invoke-RestMethod `
  -Uri "http://127.0.0.1:5080/api/instruments?exchange=SHFE&product=RB" `
  -Headers @{ "X-API-Key" = $env:MARKETDATA_API_KEY }
```

## 5. 批量、快照与背压

- `Latest`：每 100ms 刷新一次，只发送窗口内变化的合约；同一合约多次更新合并，
  并标记 `Coalesced`。
- `Raw`：每 50ms 或达到 256 条发送；不合并，不静默丢弃。
- 每客户端出站队列 16 个批量帧；慢客户端不影响其他连接。
- 首次订阅发送 `IsSnapshot=true` 快照，之后发送增量。
- 当前 V1.1 不做逐条 RingBuffer 补发；重连后以新快照恢复。
- 单连接最多 200 个合约、1 个流；超限返回明确错误。

## 6. 运维与安全

- 只存哈希，不保存明文 Key；泄露后删除对应条目并重启。
- 按调用方最小授权：查询与实时流使用不同 Key。
- 公网/跨主机访问必须启用 TLS；浏览器查询字符串 Key 只能走 HTTPS。
- 支持同时配置多个 Key，先加新 Key 再删旧 Key 完成轮换。
- 不把合约 ID 作为 Prometheus 标签，避免高基数。
- 实时推送不承担交易指令可靠性；交易辅助应将 WS 数据视为参考，关键状态通过
  HTTP/业务系统二次确认。

## 7. 验证

API 测试覆盖：

1. 缺少 Key 访问 `/api/schema` 返回 `401` 和 `WWW-Authenticate: ApiKey`；
2. 只有 `marketdata.read` 的 Key 可以查询，SignalR negotiate 返回 `403`；
3. 有效 Key 通过 SignalR 建立连接并收到 `MarketPushBatch`；
4. Latest 模式合并 Trade/Quote/State；
5. Raw 模式保留每条快照。

```powershell
dotnet test src\Tests\Server\MarketData\TradingStudio.MarketData.Api.Tests\TradingStudio.MarketData.Api.Tests.csproj `
  --configuration Release
```
