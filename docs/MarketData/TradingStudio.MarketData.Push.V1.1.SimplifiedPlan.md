# TradingStudio.MarketData.Push V1.1 简化实施方案

- 文档版本：V1.1
- 状态：当前实施基线
- 上游文档：[TradingStudio.MarketData.Push.V1.0.Design.md](TradingStudio.MarketData.Push.V1.0.Design.md)
- 适用代码：当前 `TradingStudio.sln`
- 当前规模：30～50 个客户端、200 个合约、1,000 Tick/s
- 通信范围：**SignalR over WebSocket（JSON）+ 进程内消费**

> 本文取代 V1.0 差距分析中的 TSMDP 二进制协议、原生 WebSocket、gRPC、SSE 和 MessagePack 方案。V1.0 设计文档保留为长期演进参考；当前只交付本文范围。
>
> **实施状态（2026-12-06）：** Phase B 的 DTO、`MarketPushService`、批量 Hub、队列/背压、Snapshot、限额和测试已完成；行情 gRPC/SSE 已从代码、配置、测试和文档中移除。全量测试与发布验证见提交说明。

---

## 0. 决策摘要

| 决策 | 内容 |
| --- | --- |
| 外部推送 | SignalR Hub `/hub/marketdata`，只启用 WebSocket 传输，JSON 协议 |
| 内部消费 | `IMarketDataConsumer` / `MarketEventHub`，进程内，不跨网络 |
| 历史/元数据 | 保留 HTTP REST（`/api/schema`、`/api/bars`、`/api/archive/bars`） |
| 自定义二进制协议 | **不做**；不设计 TSMDP、固定帧头、96B 记录 |
| gRPC | **暂不做**；现有行情 gRPC 代码已移除 |
| SSE | **不作为目标通道**；现有 `/api/stream` 已移除 |
| MessagePack | **不做**；Vue 和 WPF 统一 JSON |
| 部署 | 单进程：Worker 宿主 API，无 Redis/NATS/Kafka |
| 当前重点 | 批量发送、最新值合并、小队列、Snapshot、订阅限额、压测 |

这里说的“只保留 WebSocket + 进程内”指**实时推送通道**。HTTP REST 仍用于历史行情、合约元数据和健康检查，不属于推送协议。

---

## 1. 目标架构

```text
CTP Worker
   |
   v
MarketEventHub（进程内）
   |
   +--> Raw / Kline / Archive（进程内消费者）
   |
   +--> MarketPushService（单订阅，进程内）
            |
            +--> 每客户端 Latest Slot（latest 模式）
            +--> 每客户端 Raw Batch（raw 模式）
            |
            v
        SignalR /hub/marketdata
        WebSocket only + JSON
           |                 |
           v                 v
        Vue 3              WPF
```

### 1.1 与当前代码的映射

| 能力 | 当前实现 | V1.1 处理 |
| --- | --- | --- |
| 进程内事件 | `MarketEventHub` | 保留 |
| 进程内消费 | `InProcessMarketDataConsumer` | 保留 |
| WebSocket 推送 | `MarketDataHub`（SignalR） | 改为批量 DTO 流，限制 WebSocket |
| SSE | `/api/stream` | 已移除 |
| gRPC | `GrpcMarketDataFeedService` + proto | 已移除 |
| 历史查询 | `/api/bars`、`/api/archive/bars` | 保留 |
| 认证 | API Key | 保留；浏览器继续用 HTTPS + access token |
| 可观测性 | OTel + Serilog `/metrics` | 增加推送队列/批量/丢弃指标 |

---

## 2. 规模测算

| 项目 | 估算 |
| --- | --- |
| 原始输入 | 1,000 Tick/s |
| 200 合约平均 | 5 条/秒/合约 |
| 最坏全订阅扇出 | 30～50 客户端 × 1,000 = 30,000～50,000 条/秒 |
| 100ms 批量 | 每客户端 10 批/秒；全订阅每批约 100 条；总批次数 300～500/秒 |
| 精简 JSON DTO | 约 25～40KB/批；总出向约 8～20MB/s（60～160Mbps） |
| 50 客户端 × 16 批出站队列 | 约 24MB（每批按 30KB 估算） |
| 当前 50 客户端 × 100,000 条 Hub 队列 | 约 1.5GB（按 300B/条，尚未计 Channel/GC） |

结论：这个规模不需要二进制协议或分布式总线；先修队列和逐 Tick 发送即可。

---

## 3. WebSocket JSON 协议

### 3.1 Hub 方法

```csharp
[Authorize(Policy = ApiKeyPolicies.Stream)]
public sealed class MarketDataHub : Hub
{
    public async IAsyncEnumerable<MarketPushBatch> Stream(
        MarketSubscription subscription,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // 注册会话 -> 发送 Snapshot -> 持续输出批量
    }
}
```

客户端：

```csharp
var subscription = new MarketSubscription(
    InstrumentIds: [42, 43],
    Kind: MarketEventKind.Quote,
    Mode: MarketPushMode.Latest);

await foreach (var batch in connection.StreamAsync<MarketPushBatch>(
    "Stream", subscription, cancellationToken))
{
    // 一次处理一批，不要逐条刷新 UI
}
```

SignalR 只启用 WebSocket：

```csharp
app.MapHub<MarketDataHub>("/hub/marketdata", options =>
{
    options.Transports = HttpTransportType.WebSockets;
});
```

不添加 MessagePack 协议；服务端只注册 JSON 协议。

### 3.2 DTO

```csharp
public enum MarketPushMode : byte
{
    Latest = 0, // UI/监控：同一合约只保留最新值
    Raw = 1     // 交易辅助：不合并，保留每条快照
}

public sealed record MarketSubscription(
    int[] InstrumentIds,
    MarketEventKind? Kind,
    MarketPushMode Mode);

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

约定：

- 一条 `MarketTickDto` 对应一次标准化快照，Trade/Quote/State 在服务端合并；
- `Volume`、`Turnover` 为交易日累计值；
- `Sequence` 是每合约序列，由 `MarketPushService` 分配；
- `BatchSequence` 是每连接批次序号；
- `Flags` 保留位：Stale、Corrected、Coalesced、Snapshot；
- 价格使用 `decimal?`，不引入定点整数协议；
- JSON 使用 camelCase、忽略 null 字段；
- 不使用 `MarketDataEnvelope` 作为网络 DTO，避免把内部结构耦合到客户端。

### 3.3 批量与合并

| 模式 | 行为 | 建议刷新 |
| --- | --- | --- |
| `Latest` | 每合约只保留最新值；同一窗口内多次更新合并 | 100ms（可配 50～200ms） |
| `Raw` | 不合并；按到达顺序批量 | 50ms 或 256 条 |

- 每批最大 256 条；达到上限立即发送；
- 定时刷新 + 下次事件触发兜底；
- `Latest` 模式只发送本窗口发生变化的合约；
- `Raw` 模式队列满时标记缺口并断开/要求重连，不静默丢弃；
- 不做每 Tick 一条消息。

### 3.4 Snapshot 与 reconnect

V1.1 保持简单：

1. 客户端建立流；
2. 服务端注册订阅；
3. 立即发送 `IsSnapshot=true` 的批次，包含所订阅合约的最新快照；
4. 之后发送增量；
5. 断线重连后重新发送快照，不补发历史 Tick。

不在 V1.1 实现逐条环形缓冲补发。交易辅助如果要求缺口恢复，可在后续版本增加每合约 500～1,000 条 RingBuffer。

### 3.5 限制

| 项目 | 限制 |
| --- | --- |
| 单连接合约数 | 200 |
| 单连接流数量 | 1 |
| 每批记录数 | 256 |
| 每客户端出站队列 | 16 批 |
| `Latest` 合并 | 允许 |
| `Raw` 合并 | 不允许 |
| 慢客户端 | `Latest` 丢弃旧批次；`Raw` 标记缺口并断开 |
| 控制消息 | 使用 SignalR 内建机制，不自定义 Ping/Pong |

---

## 4. 差距分析

### G1：每连接 100,000 容量队列

现状：

- [MarketEventHub.cs](../../src/Server/MarketData/TradingStudio.MarketData.Core/MarketEventHub.cs) 为每个订阅创建 Channel；
- Worker 使用 `RawQueueCapacity = 100000`（[appsettings.json:43](../../src/Server/MarketData/TradingStudio.MarketData.Worker/appsettings.json#L43)）；
- 50 个客户端全订阅时潜在内存约 1.5GB。

整改：

- `MarketPushService` 只建立一个内部订阅，容量 10,000；
- 客户端不再直接 `MarketEventHub.Subscribe`；
- 每客户端只保留 16 个批量帧。

### G2：逐 Tick 发送

现状：

- [MarketDataHub.cs](../../src/Server/MarketData/TradingStudio.MarketData.Api/Hubs/MarketDataHub.cs) 每个事件 `yield return` 一次；
- 50 客户端 × 1,000 Tick/s = 50,000 条 WebSocket 消息/秒。

整改：

- 改为 `MarketPushBatch`，50～100ms 一批；
- 消息数降到 300～500 批/秒；
- Vue/WPF 都按批更新状态。

### G3：缺少最新值合并

现状：每个客户端收到每一条 Tick。

整改：

- `Latest` 模式按 `InstrumentId` 覆盖；
- `Raw` 模式保留全部；
- 合并计数写入指标。

### G4：序列与 Snapshot 不完整

现状：

- [MarketEventSequence.cs](../../src/Server/MarketData/TradingStudio.MarketData.Core/MarketEventSequence.cs) 为全局序列；
- 没有每合约序列；
- 没有 Snapshot。

整改：

- `MarketPushService` 维护每合约 `Sequence`；
- 流开始时发送 Snapshot；
- 客户端记录最后 Sequence，用于缺口告警；
- V1.1 不做补发。

### G5：推送与采集未隔离

现状：

- [WorkerEventRouter.cs](../../src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerEventRouter.cs) 在分片线程同步写 Raw、发布 Hub、聚合 K 线。

整改：

- `MarketPushService` 通过自己的有界队列消费；
- 队列满时只影响推送，不阻塞 Raw/K 线；
- 推送入口只用 `TryWrite`。

### G6：没有推送限额和指标

整改：

- 单连接最多 200 合约；
- 单连接 1 个流；
- 指标：批量大小、队列深度、合并数、丢弃数、发送耗时、连接数；
- 不把合约 ID 作为指标标签。

### G7：gRPC 和 SSE 增加维护面

现状：

- `GrpcMarketDataFeedService`、`market_data.proto`、`AddGrpc`、`MapGrpcService`、5081 端口；
- `/api/stream` SSE 端点；
- 文档、测试、示例均引用。

整改：

- 先保留但标记“迁移中”，不再新增客户端；
- WebSocket 批量流验证通过后，按第 6 节清单删除；
- 历史查询保留 HTTP。

### G8：示例和文档仍按多通道描述

整改：

- README、runbook、部署文档、API 认证文档统一为“WebSocket + 进程内”；
- `src/Examples/MarketData/NeutralConsumer` 改为 WebSocket 或纯 HTTP；
- 历史验证报告不改写，标注当时版本。

### G9：.NET 11

- 2026-12-09：全仓已升级到 net11.0 / C# 15；Windows 项目使用 net11.0-windows。
- 版本由 `global.json`、`Directory.Build.props` 和 `Directory.Packages.props` 统一管理。
- 本条保留为历史记录；升级与推送改造分别验证。

---

## 5. 实施计划

### Phase A：冻结与文档

- 确认 SignalR over WebSocket 就是本项目所说的“WebSocket”；
- 确认 HTTP 历史查询保留；
- 确认 gRPC/SSE 已从当前运行时删除；
- 本文与 V1.0 设计文档的状态说明同步。

### Phase B：P0 代码改造

| ID | 任务 | 产出 |
| --- | --- | --- |
| B1 | 新增推送 DTO | `MarketSubscription`、`MarketPushBatch`、`MarketTickDto`、`MarketPushMode` |
| B2 | 新增 `MarketPushService` | 单订阅、每合约序列、Latest/Raw、Snapshot、批量 |
| B3 | 改写 `MarketDataHub.Stream` | 返回 `IAsyncEnumerable<MarketPushBatch>` |
| B4 | 队列与背压 | 10,000 入站、16 批/客户端、慢客户端策略 |
| B5 | 限制与指标 | 200 合约/流、指标、日志 |
| B6 | SignalR 配置 | 仅 WebSocket + JSON，忽略 null |
| B7 | 测试 | 单元 + 集成 + 50 客户端压测 |
| B8 | 文档 | 更新 API/README/runbook/示例 |

### Phase C：移除 gRPC/SSE（已完成）

已按第 6 节清单删除行情 gRPC/SSE 代码、配置、测试和文档引用。
仓库内没有依赖这些端点的外部调用方；如仓库外仍有客户端，需要迁移到
`/hub/marketdata`。

### Phase D：后续可选

- 交易辅助缺口恢复：每合约短时 RingBuffer；
- K 线推送：`KlineClosed`/`KlineCorrected`，`KlineUpdate` 节流；
- 浏览器一次性 WS ticket/Cookie；
- 超过 5,000 客户端或 100,000 条/秒时，再评估原生 WebSocket/二进制协议；
- gRPC 仅在跨语言后端或明确需求时重新引入。

---

## 6. 代码改动清单

### 6.1 新增

| 文件 | 作用 |
| --- | --- |
| `src/Server/MarketData/TradingStudio.MarketData.Consumer/Contracts/MarketPushContracts.cs` | DTO、模式、订阅请求 |
| `src/Server/MarketData/TradingStudio.MarketData.Api/Push/MarketPushOptions.cs` | 批量窗口、队列、限额配置 |
| `src/Server/MarketData/TradingStudio.MarketData.Api/Push/MarketPushService.cs` | 单订阅、会话、合并、批量、Snapshot、指标 |
| `src/Tests/Server/MarketData/TradingStudio.MarketData.Api.Tests/MarketPushServiceTests.cs` | 合并/Raw/Snapshot 测试 |

### 6.2 修改

| 文件 | 改动 |
| --- | --- |
| `src/Server/MarketData/TradingStudio.MarketData.Api/Hubs/MarketDataHub.cs` | 改为批量流，注入 `MarketPushService` |
| `src/Server/MarketData/TradingStudio.MarketData.Api/MarketDataApiExtensions.cs` | 注册 PushService/Options；`MapHub` 仅 WebSocket；移除 `AddGrpc`/`MapGrpcService` |
| `src/Server/MarketData/TradingStudio.MarketData.Consumer/InProcessMarketDataConsumer.cs` | transports 改为 `["json","websocket","parquet"]` |
| `src/Server/MarketData/TradingStudio.MarketData.Api/appsettings.Api.json` | 增加 Push 配置；移除 gRPC 端点 |
| `src/Server/MarketData/TradingStudio.MarketData.Worker/appsettings.json` | 增加 Push 配置；移除 gRPC 端点 |
| `src/Tests/Server/MarketData/TradingStudio.MarketData.Api.Tests/ApiKeyAuthTests.cs` | SSE 测试改为 WebSocket 批量流测试 |
| `src/Tests/Server/MarketData/TradingStudio.MarketData.Api.Tests/MarketDataApiTests.cs` | 移除 SSE/gRPC 断言，补批量流断言 |
| `src/Tests/Server/MarketData/TradingStudio.MarketData.Api.Tests/MarketDataApiFactory.cs` | 适配 PushService |
| `src/Examples/MarketData/NeutralConsumer/Program.cs` | 改为 WebSocket 或纯 HTTP |
| `README.md` | 推送接口改为 SignalR 批量流；移除 gRPC/SSE 说明 |
| `docs/MarketData/api/signalr-authentication.md` | 批量流示例；移除 SSE/gRPC 章节 |
| `docs/MarketData/observability/runbook.md` | 实时流改为 WebSocket；移除 5081 |
| `src/Ops/MarketData/deploy/README.md` | 移除 gRPC 端口和说明 |

### 6.3 删除或停用

| 对象 | 处理 |
| --- | --- |
| `src/Server/MarketData/TradingStudio.MarketData.Api/Services/GrpcMarketDataFeedService.cs` | 删除 |
| `src/Server/MarketData/TradingStudio.MarketData.Api/Protos/market_data.proto` | 删除 |
| `src/Server/MarketData/TradingStudio.MarketData.Api/TradingStudio.MarketData.Api.csproj` 中 Grpc/Protobuf 引用 | 删除 |
| `/api/stream` SSE 端点 | 删除 |
| Kestrel `Grpc` 5081 端点 | 删除 |
| gRPC/SSE 测试 | 删除或改写 |
| `TradingStudio.MarketData.Api` 的 `AddGrpc`/`MapGrpcService` | 删除 |

注意：OpenTelemetry 的 OTLP gRPC 导出与行情 gRPC 无关，不要误删。

---

## 7. 测试与验收

### 7.1 测试

- 单元：
  - Latest 合并；
  - Raw 不合并；
  - Snapshot 先于增量；
  - 每合约序列连续；
  - 队列满策略；
  - 订阅限额；
  - 取消/断开清理。
- 集成：
  - SignalR WebSocket 连接 + API Key；
  - 50 客户端订阅 200 合约；
  - 1,000 Tick/s 持续 60 分钟；
  - 慢客户端隔离；
  - 重连后 Snapshot。
- 删除验证：
  - `/api/stream` 和 gRPC 不再注册；
  - 文档/示例无引用；
  - 全量测试通过。

### 7.2 建议验收阈值

| 指标 | 目标 |
| --- | --- |
| 客户端 | 50 全订阅 200 合约 |
| 输入 | 1,000 Tick/s |
| CPU | 4～8 核机器 < 60% |
| 内存 | 进程 < 500MB |
| Latest P95 | < 100ms |
| Raw P95（50ms 批量） | < 50ms |
| 慢客户端 | 不影响其他客户端 |
| 稳定性 | 60 分钟无无界增长、无未处理异常 |

### 7.3 本次验证（2026-12-06）

- `dotnet build TradingStudio.sln -c Release`：0 警告，0 错误；
- `dotnet test TradingStudio.sln -c Release`：153 通过，0 失败；
- `TradingStudio.MarketData.Api.Tests`：11 通过（含 Latest 合并、Raw 保留、SignalR 认证与批量流）；
- `publish-worker.ps1`：发布成功；
- Kestrel 冒烟：`/api/schema` 200，`/hub/marketdata/negotiate` 200，且只协商出 `WebSockets`；
- 发布配置不再包含 gRPC 端点 `5081`，行情 gRPC/SSE 代码已移除。

---

## 8. 兼容与回滚

1. 批量 WebSocket 流与 gRPC/SSE 移除已在同一版本完成；
2. 仓库内示例、测试和文档已迁移；
3. 仓库外若仍有 SSE/gRPC 调用方，需要改接 `/hub/marketdata`；
4. 历史 HTTP 查询接口保持不变；
5. 回滚时恢复上一提交即可，当前分支保留完整历史。

---

## 9. 待确认事项

| 事项 | 建议 |
| --- | --- |
| “WebSocket”是否接受 SignalR 实现 | 建议接受；底层就是 WebSocket，且已有认证和客户端库 |
| gRPC/SSE 立即删除还是迁移后删除 | 已按简化要求直接移除；外部调用方需迁移 |
| 历史查询是否保留 HTTP | 建议保留；WebSocket 不适合历史数据 |
| 是否需要交易辅助缺口补发 | V1.1 先 Snapshot；有明确需求再加 RingBuffer |
| 是否升级 .NET 11 | 已于 2026-12-09 完成：`net11.0` / C# 15 |
