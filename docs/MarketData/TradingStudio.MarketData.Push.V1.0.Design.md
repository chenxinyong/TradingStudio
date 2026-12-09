# TradingStudio.MarketData.Push V1.0

> 历史设计（V1.0）：当前实现以
> [V1.1 简化方案](TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md) 和
> [MarketData 模块说明](README.md) 为准。

## ASP.NET Core 11 + C# 15 高性能实时行情推送系统设计规范

-   文档版本：V1.0
-   状态：架构设计基线（待工程实现与压测验证）
-   适用项目：TradingStudio.MarketData Platform
-   技术基线：.NET 11、C# 15、ASP.NET Core 11
-   主要数据源：CTP
-   存储：DuckDB
-   客户端：Vue 3、WPF
-   目标规模：20～100 个期货合约、峰值 10 万 Tick/s、1～10 个客户端
-   目标延迟：端到端 P95 30ms、P99 50ms（待实测验收）

> **V1.1 当前实施范围（2026-12-06）**
>
> 当前只实施 **SignalR over WebSocket（JSON）+ 进程内消费**；不实施原生 WebSocket、TSMDP
> 二进制协议、gRPC、SSE、MessagePack。下文第 9 节 TSMDP、第 13 节二进制客户端解码、第 17 节
> 相关阶段仅作为长期演进参考，不作为当前交付范围。当前交付清单见
> [TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md](TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md)。

------------------------------------------------------------------------

## 1. 文档目的与范围

本文定义 TradingStudio
实时行情推送引擎的总体架构、模块边界、数据管道、并发模型、协议、订阅管理、背压、断线恢复、K
线分发、监控和测试要求。

本系统不是简单的 WebSocket
API，而是一个独立的实时行情分发子系统。它需要将 CTP
行情接入、内部事件处理、DuckDB 持久化、K
线合成、策略消费和客户端推送解耦。

### 1.1 设计目标

1.  支持 Tick 高频接收和批量推送。
2.  支持 1m、5m、15m、60m、日线等 K 线实时更新。
3.  支持 Vue 3 和 WPF 客户端统一接入。
4.  同一合约的数据保持可验证的处理顺序。
5.  存储、策略、K 线计算不受客户端网络状况影响。
6.  对慢客户端实施隔离、合并或断开策略。
7.  提供快照与增量恢复机制。
8.  提供可观测指标和可重复的压力测试。

### 1.2 非目标

V1.0 暂不建设： - 多机分布式行情总线； - Kafka、Redis Streams、NATS
等外部消息总线； - 面向公网的超大规模多租户行情 SaaS； -
交易所级微秒撮合或硬实时系统； - 用 WebSocket 代替历史行情 HTTP 查询； -
用客户端推送队列承担原始 Tick 持久化职责。

------------------------------------------------------------------------

## 2. 核心架构决策

  领域             V1.1 当前决策
  ---------------- ----------------------------------------
  网络传输         SignalR over WebSocket（JSON）
  业务通知         共用同一个 Hub；不另建通道
  内部异步通信     `Channel<T>`
  并发模型         按 SymbolId 分区，每分区单 Reader
  行情数据模型     内部标准化结构与网络 DTO 分离
  网络协议         SignalR JSON DTO；不设计自定义二进制
  Tick 推送        批量发送、订阅过滤、可配置刷新窗口
  展示层慢消费者   最新值合并或断开后重同步
  逐笔分析消费者   不允许静默合并或丢弃
  存储             DuckDB 批量写入
  K 线             独立 Aggregator，复用既有 Kline Engine
  恢复             Snapshot + Incremental
  监控             OpenTelemetry + Serilog
  部署             单机 Embedded 起步

### 2.1 关键原则

**行情核心与客户端推送解耦。**

客户端全部断开时，CTP 接收、原始 Tick 持久化、K
线合成和策略处理仍应正常运行。

**不同消费者采用不同可靠性策略。**

-   Storage：不得静默丢失。
-   Kline：必须保证顺序、缺口检测和可重算。
-   Strategy：由策略业务定义完整性要求。
-   UI Push：允许合并中间状态，但必须标记数据状态并保证最终状态可恢复。
-   逐笔回放/逐笔分析：不得使用 Latest-Value 合并策略。

------------------------------------------------------------------------

## 3. 总体架构

``` text
                    CTP / Other Market Data Sources
                                  |
                                  v
                       MarketData Ingress
              Normalize / SymbolId / Timestamp / Sequence
                                  |
                                  v
                       Partition Router
                    (SymbolId -> Partition)
                                  |
                    +-------------+-------------+
                    |             |             |
                    v             v             v
                Partition 0   Partition 1   Partition N
                Channel<T>    Channel<T>    Channel<T>
                    |             |             |
                    +-------------+-------------+
                                  |
                         Partition Worker
                                  |
                              Event Fan-out
                    +-------------+-------------+
                    |             |             |
                    v             v             v
              Storage Queue  Kline Queue    Push Queue
                    |             |             |
                    v             v             v
               DuckDB Writer  Kline Engine  Push Engine
                                                |
                                      Subscription / Routing
                                                |
                                      Batching / Binary Encode
                                                |
                                      WebSocket Session Manager
                                           /          \
                                          v            v
                                       Vue 3          WPF
```

### 3.1 主要模块职责

  模块                职责                       不应承担
  ------------------- -------------------------- --------------------------------
  Ingress             接收、标准化、打序列号     网络推送、数据库同步写入
  Partition Router    根据 SymbolId 路由         跨分区乱序合并
  Partition Worker    顺序批量消费、事件扇出     等待客户端网络发送
  Storage Worker      批量落 DuckDB、失败恢复    WebSocket 编码
  Kline Engine        按交易日历合成 K 线        了解客户端连接
  Push Engine         订阅路由、批量、背压       原始 Tick 持久化
  WebSocket Gateway   连接、认证、协议收发       行情计算
  Client              解码、状态管理、图表刷新   将网络接收线程阻塞在 UI 绘制上

------------------------------------------------------------------------

## 4. 解决方案与项目结构

建议采用以下项目划分：

``` text
TradingStudio.sln
|
+-- src/
|   +-- TradingStudio.MarketData.Domain/
|   |   +-- Models/
|   |   +-- Events/
|   |   +-- Enumerations/
|   |
|   +-- TradingStudio.MarketData.Abstractions/
|   |   +-- IMarketDataSource.cs
|   |   +-- ITickPublisher.cs
|   |   +-- IMarketDataStore.cs
|   |   +-- IMarketPushService.cs
|   |   +-- IKlineEventPublisher.cs
|   |
|   +-- TradingStudio.MarketData.Core/
|   |   +-- Ingress/
|   |   +-- Pipeline/
|   |   +-- Partitioning/
|   |   +-- Channels/
|   |   +-- Dispatch/
|   |
|   +-- TradingStudio.MarketData.Storage/
|   |   +-- DuckDB/
|   |   +-- TickWriter/
|   |   +-- Recovery/
|   |
|   +-- TradingStudio.MarketData.Aggregation/
|   |   +-- Kline/
|   |   +-- TradingCalendar/
|   |   +-- Correction/
|   |
|   +-- TradingStudio.MarketData.Protocol/
|   |   +-- Binary/
|   |   +-- Messages/
|   |   +-- Encoder/
|   |   +-- Decoder/
|   |
|   +-- TradingStudio.MarketData.Push/
|   |   +-- Gateway/
|   |   +-- Sessions/
|   |   +-- Subscription/
|   |   +-- Routing/
|   |   +-- Batching/
|   |   +-- Backpressure/
|   |   +-- Snapshot/
|   |
|   +-- TradingStudio.MarketData.Api/
|   |   +-- Endpoints/
|   |   +-- WebSocket/
|   |   +-- Health/
|   |   +-- Program.cs
|   |
|   +-- TradingStudio.MarketData.Hosting/
|       +-- DependencyInjection/
|       +-- BackgroundServices/
|
+-- tests/
    +-- TradingStudio.MarketData.UnitTests/
    +-- TradingStudio.MarketData.IntegrationTests/
    +-- TradingStudio.MarketData.PerformanceTests/
    +-- TradingStudio.MarketData.StressTests/
```

### 4.1 依赖方向

-   Domain 不依赖 ASP.NET Core、DuckDB、CTP。
-   Abstractions 定义跨模块契约。
-   Core 依赖 Domain 和 Abstractions。
-   Storage 实现存储抽象。
-   Aggregation 实现 K 线计算。
-   Push 实现行情推送。
-   Api 负责 HTTP/WebSocket 接入。
-   Hosting 组合依赖注入和后台服务。

禁止 Domain 引用 Push、Api 或 Infrastructure。

------------------------------------------------------------------------

## 5. 行情数据模型

### 5.1 内部模型与网络模型分离

内部模型服务于计算和存储；网络模型服务于跨进程传输。不得把 C# struct
的内存布局直接当成网络协议。

建议内部标准化模型：

``` csharp
public readonly record struct MarketTick(
    int SymbolId,
    ushort ExchangeId,
    int TradingDay,
    long ExchangeTimestamp,
    long ReceiveTimestamp,
    long Sequence,
    long LastPriceScaled,
    long Volume,
    long TurnoverScaled,
    long OpenInterestScaled,
    long BidPrice1Scaled,
    long AskPrice1Scaled,
    int BidVolume1,
    int AskVolume1,
    ushort Flags);
```

字段说明：

  字段                 含义                       设计要求
  -------------------- -------------------------- -----------------------------
  SymbolId             内部合约整数 ID            通过 Instrument Master 映射
  ExchangeId           交易所 ID                  使用稳定枚举或代码表
  TradingDay           交易日                     不等同于自然日
  ExchangeTimestamp    行情源时间                 明确精度和时区语义
  ReceiveTimestamp     本机接收时间               用于链路延迟分析
  Sequence             本地或来源序列号           明确序列号作用域
  LastPriceScaled      定点最新价                 结合合约 PriceScale
  Volume               累计成交量或规范化成交量   必须明确语义
  TurnoverScaled       成交额                     明确定点比例
  OpenInterestScaled   持仓量                     明确定点比例
  Bid/Ask              一档报价                   统一精度
  Flags                数据质量标记               迟到、修正、缺失等

**重要：**CTP 行情字段中常见的 Volume
是累计成交量快照。若计算逐笔增量，必须按合约、交易日维护前值并处理重连、回退、交易日切换和重复快照。不得把每次累计
Volume 当作新增成交量。

### 5.2 定点数设计

价格可用整数定点数降低浮点误差，例如：

-   原始价格 650.25；
-   合约价格精度为 2；
-   内部值 65025；
-   显示时除以 `10^PriceScale`。

PriceScale 必须来自合约元数据，不能对所有期货品种硬编码为 2。

原始 CTP 字段仍应保留在原始数据存储层，以便审计和重新计算。

------------------------------------------------------------------------

## 6. 分区并发模型

### 6.1 分区规则

同一合约的 Tick 必须进入同一个分区，以保持顺序处理。

``` csharp
int partitionId =
    (symbolId & int.MaxValue) % partitionCount;
```

V1.0 初始参数建议：

  参数                                  初始值
  --------------------- ----------------------
  分区数                                     4
  每分区 Channel 容量                   65,536
  每分区 Reader                              1
  Writer                  多个入口回调可能并发
  消费方式                            批量读取
  扩容方式                          压测后调整

以上为起始配置，不是性能结论。必须根据实际 Tick
分布、CPU、队列积压和尾延迟调整。

### 6.2 Channel 策略

建议使用有界 Channel：

``` csharp
var channel = Channel.CreateBounded<MarketTick>(
    new BoundedChannelOptions(capacity)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
```

CTP 原生回调通常是同步回调，不能在回调线程中等待
`WriteAsync`。因此入口应使用 `TryWrite`，失败时必须：

1.  增加入口溢出计数；
2.  触发告警；
3.  记录受影响合约和序列范围；
4.  将系统标记为数据完整性异常；
5.  按设计执行恢复或重新同步。

禁止 `TryWrite` 失败后静默忽略。

### 6.3 消费者扇出

Channel 是竞争消费模型，不是广播模型。不能让 Storage、Kline、Push 三个
Worker 直接读取同一个 Channel，并期望每个 Worker 都收到全部 Tick。

正确方式：

``` text
Partition Channel
       |
       v
Partition Worker
       |
       +----> Storage Queue
       |
       +----> Kline Queue
       |
       +----> Push Queue
```

每个消费者独立队列、独立容量和独立故障策略。

如果 Dispatcher
向下游队列投递失败，必须依据消费者类型采取明确策略，不能在一个同步循环中无限等待所有下游。

### 6.4 消费者可靠性等级

  消费者        是否允许静默丢弃   策略
  ------------- ------------------ -----------------------------------
  Storage       否                 有界队列、故障告警、可靠缓冲/恢复
  Kline         否                 顺序检查、缺口检测、重算
  Strategy      由业务定义         交易策略明确数据完整性要求
  UI Tick       可合并             最新状态覆盖、序列缺口提示
  Tick Replay   否                 保留逐笔顺序和数据完整性

------------------------------------------------------------------------

## 7. DuckDB 持久化设计

### 7.1 独立写入链路

``` text
MarketTick
    |
    v
Storage Queue
    |
    v
Batch Collector
    |
    v
DuckDB Batch Writer
    |
    v
Tick Tables
```

不得在 CTP 回调或 WebSocket 发送循环中同步执行数据库写入。

### 7.2 初始批量参数

  参数                            初始值
  -------------- -----------------------
  批次记录数                       5,000
  最大等待时间                     100ms
  写入者                    单写入者起步
  写入方式                      批量事务
  文件组织         按交易日/数据分区规划
  失败处理              重试、隔离、告警

实际批量大小、事务策略和文件组织方式应以所使用 DuckDB .NET Provider
的能力和压测结果为准。

### 7.3 存储可靠性

如果要求进程崩溃后仍可恢复尚未写入 DuckDB 的 Tick，仅依赖内存 Channel
不够。需要设计额外的本地 WAL/落盘缓冲，或明确 CTP
重连后可恢复的数据边界。

DuckDB
的单写入者模型应作为初始设计基线。避免多个后台线程无协调地并发写入同一个数据库连接。

------------------------------------------------------------------------

## 8. Push Engine 设计

Push Engine 分为：

1.  Subscription Manager；
2.  Market Data Router；
3.  Tick Batcher；
4.  Kline Publisher；
5.  JSON Batch Serializer；
6.  WebSocket Session Manager；
7.  Backpressure Controller；
8.  Snapshot/Resync Service。

### 8.1 订阅索引

维护双向索引：

``` csharp
ConcurrentDictionary<
    int,
    ConcurrentDictionary<Guid, ClientSession>>
    _symbolSubscribers;

ConcurrentDictionary<
    Guid,
    ConcurrentDictionary<int, byte>>
    _clientSubscriptions;
```

用途：

-   SymbolId -\> 订阅客户端：快速路由；
-   ClientId -\> 订阅合约：快速取消订阅和断线清理。

订阅和取消订阅必须幂等。客户端断线时必须清理会话和全部订阅。

### 8.2 ClientSession

每个客户端拥有独立发送队列和唯一发送循环。

``` csharp
public sealed class ClientSession
{
    public required Guid ClientId { get; init; }
    public required WebSocket Socket { get; init; }

    public Channel<PushFrame> OutboundQueue { get; } =
        Channel.CreateBounded<PushFrame>(
            new BoundedChannelOptions(256)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait
            });
}
```

生产实现还必须包含：

-   认证主体和权限；
-   连接状态；
-   连接时间；
-   最后心跳时间；
-   发送和接收取消令牌；
-   关闭原因；
-   队列积压指标；
-   慢客户端策略；
-   资源释放和订阅清理。

同一 WebSocket
连接应使用单一发送循环，避免多个并发发送调用。接收循环与发送循环分别管理，并统一处理关闭握手和取消。

### 8.3 慢客户端策略

  数据类型       队列满时策略
  -------------- ------------------------------
  UI 最新 Tick   按 SymbolId 合并最新值
  逐笔 Tick      不合并；缺口后要求恢复或断开
  KlineUpdate    同合约、同周期合并最新状态
  KlineClosed    不得静默丢弃
  Snapshot       必须完整发送或重新请求
  告警           使用独立可靠业务通道

建议为 UI Tick 使用
LatestValueSlot：在一个刷新窗口内，同一合约只保留最新状态。该策略只适用于行情展示，不适用于逐笔分析、回放和策略输入。

------------------------------------------------------------------------

## 9. WebSocket 通信协议：TSMDP

> **V1.1 不实施本节。** 当前网络协议是 SignalR JSON DTO，见
> [V1.1 SimplifiedPlan](TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md) 第 3 节。
> TSMDP 保留为未来需要原生二进制通道时的参考。

协议名称：TradingStudio MarketData Protocol（TSMDP）。

### 9.1 消息类型

  类型           用途            方向
  -------------- --------------- -------------------
  Hello          建立协议会话    Client -\> Server
  Welcome        服务端确认      Server -\> Client
  Subscribe      订阅合约/周期   Client -\> Server
  Unsubscribe    取消订阅        Client -\> Server
  SubscribeAck   订阅结果        Server -\> Client
  TickBatch      Tick 批量数据   Server -\> Client
  KlineUpdate    当前 K 线更新   Server -\> Client
  KlineClosed    K 线结束        Server -\> Client
  Snapshot       最新状态快照    Server -\> Client
  Resync         请求恢复        Client -\> Server
  Ping/Pong      心跳            双向
  Error          错误通知        Server -\> Client

控制消息 V1.0 可先使用
JSON，行情数据使用二进制。控制协议也应带版本号和长度限制。

### 9.2 固定消息头

建议消息头为 20 Bytes：

  字段                 长度 说明
  --------------- --------- -----------------
  Magic             4 Bytes 协议标识
  Version            1 Byte 协议版本
  MessageType        1 Byte 消息类型
  Flags             2 Bytes 压缩/校验等标志
  Sequence          8 Bytes 连接消息序号
  PayloadLength     4 Bytes Payload 长度

注意：连接消息序号和合约行情序列号是不同概念，必须分别维护。

### 9.3 Tick Record

V1.0 可采用固定长度记录，例如 68 Bytes：

  字段           类型                    长度
  -------------- --------------------- ------
  SymbolId       int32                      4
  Timestamp      int64                      8
  Sequence       int64                      8
  LastPrice      double/int64 scaled        8
  Volume         int64                      8
  OpenInterest   double/int64 scaled        8
  BidPrice1      double/int64 scaled        8
  AskPrice1      double/int64 scaled        8
  BidVolume1     int32                      4
  AskVolume1     int32                      4
  合计                                     68

最终协议字段必须与内部标准化模型、客户端实现共同冻结。推荐价格字段使用明确的定点整数和合约精度元数据，避免网络协议中的隐含浮点精度问题。

### 9.4 协议要求

-   明确小端或大端，V1.0 建议固定小端；
-   明确最大 Payload 长度；
-   明确单个 WebSocket Message 的最大 Tick 数；
-   明确字段偏移和长度；
-   版本不兼容时返回协议错误；
-   解码前校验 Magic、Version、Type、Length；
-   对客户端输入实施大小限制和速率限制；
-   协议必须提供跨语言测试向量；
-   不得依赖 C# struct 的默认内存布局。

### 9.5 批量发送参数

初始建议：

  参数                                        初始值
  --------------------- ----------------------------
  最大 Tick 条数/批次                            512
  批量刷新窗口                               5～10ms
  单消息最大尺寸                        需配置并限制
  每连接发送循环                                   1
  缓冲区                  ArrayPool 或专用复用缓冲区

批量触发条件：达到数量上限立即发送，或刷新窗口到期发送当前批次。参数需通过压测调优。

------------------------------------------------------------------------

## 10. 快照与断线恢复

仅有 WebSocket 自动重连不等于数据恢复。V1.0 必须实现 Snapshot +
Incremental。

### 10.1 首次订阅流程

1.  客户端发送 Subscribe。
2.  服务端校验认证和合约订阅权限。
3.  服务端建立订阅，并开始缓冲该客户端的增量消息。
4.  服务端读取该合约当前快照及快照对应的行情序列号。
5.  服务端发送 Snapshot。
6.  服务端发送快照序列号之后缓冲的增量。
7.  切换为正常实时推送。

这样可以避免"先取快照、后建立订阅"造成的竞态缺口。

若缓冲区溢出，服务端应重新获取快照，不得假定数据连续。

### 10.2 断线重连

客户端重连后提交最后处理的合约序列号：

-   若服务端短期环形缓冲区仍保留缺失数据：补发增量；
-   若数据已过期：发送最新 Snapshot；
-   若发现序列缺口：标记客户端数据状态为不完整，直到恢复完成；
-   若无法确认连续性：不得静默标记为正常。

内存环形缓冲区只用于短时恢复，不是历史数据库。长期历史查询使用 HTTP API
和 DuckDB 数据服务。

------------------------------------------------------------------------

## 11. K 线推送设计

Tick 与 K 线使用相同的行情内核，但使用独立的计算和推送队列。

### 11.1 K 线事件类型

``` csharp
public enum KlineEventType : byte
{
    Update = 1,
    Closed = 2,
    Corrected = 3
}
```

-   Update：当前未完成 Bar 发生变化；
-   Closed：Bar 按交易日历正式结束；
-   Corrected：迟到数据或数据修复导致历史 Bar 被修正。

### 11.2 周期

V1.0 目标支持：

-   1m；
-   5m；
-   15m；
-   60m；
-   日线；
-   后续按需求扩展周线、月线。

### 11.3 期货交易日历

K 线边界不能简单按自然分钟或自然日切割。必须处理：

-   交易日；
-   夜盘；
-   跨午夜归属；
-   午间休市；
-   交易所时段差异；
-   节假日；
-   合约交易日历；
-   夏令时或特殊交易安排（如适用）。

Kline Engine 不应依赖 WebSocket。Push Engine 只订阅 Kline Event
并进行路由。

### 11.4 前端更新

前端应区分： - 当前 Bar 增量更新； - 已完成 Bar； - 历史 Bar 修正。

不得每收到一个 Tick 就重新加载全部历史 K 线。图表只更新当前 Bar
或追加已完成 Bar。

------------------------------------------------------------------------

## 12. API 与 WebSocket 接口规划

建议接口：

  接口                     方法                用途
  ------------------------ ------------------- --------------
  `/hub/marketdata`        SignalR/WebSocket   实时行情连接（V1.1）
  `/api/market/symbols`    GET                 合约元数据
  `/api/market/snapshot`   GET                 最新行情快照
  `/api/market/klines`     GET                 历史 K 线
  `/api/market/status`     GET                 行情服务状态
  `/health/live`           GET                 进程存活
  `/health/ready`          GET                 关键依赖就绪

V1.1 使用 SignalR Hub `/hub/marketdata`，不引入原生 `/ws/market` 端点。历史数据查询
与实时推送分离。HTTP API 应支持时间范围、周期、合约、分页或合理的最大返回条数限制。

### 12.1 认证与授权

V1.1 当前使用 API Key；浏览器在同源 HTTPS 下通过 SignalR `accessTokenFactory`
传递，WPF 使用 `X-API-Key` 请求头。Identity/JWT 作为后续演进，不在当前范围。

-   使用现有 API Key 体系；后续可升级 Identity/JWT；
-   WebSocket Upgrade 前完成认证；
-   校验客户端是否有权订阅指定合约；
-   限制单客户端订阅合约数；
-   限制消息长度和控制消息频率；
-   记录连接、订阅、取消订阅和异常断开审计；
-   浏览器环境避免把长期凭据放在 URL 查询字符串中；
-   根据部署环境配置 TLS/WSS。

------------------------------------------------------------------------

## 13. Vue 3 与 WPF 客户端设计

### 13.1 客户端统一职责

``` text
WebSocket Transport
       |
       v
Protocol Decoder
       |
       v
Sequence Validator
       |
       v
Market State Store
       |
       +----> Tick View
       |
       +----> Kline Chart
       |
       +----> Watchlist
```

### 13.2 Vue 3

建议封装：

``` text
src/
  market-data/
    transport/
      WebSocketClient.ts
    protocol/
      BinaryDecoder.ts
      MessageTypes.ts
    subscription/
      SubscriptionManager.ts
    state/
      marketStore.ts
    recovery/
      ResyncManager.ts
```

要求：

-   网络接收与图表渲染解耦；
-   合并 UI 更新，避免每条 Tick 触发一次完整响应式刷新；
-   维护每合约最后处理的 Sequence；
-   断线后自动重连；
-   重连后执行 Resync；
-   对超大消息和非法协议数据进行拒绝处理。

### 13.3 WPF

建议封装：

``` text
TradingStudio.MarketData.Client/
  Transport/
  Protocol/
  Subscription/
  State/
  Recovery/
```

使用单独接收循环和解码流程，不要在网络线程直接更新 UI。通过 Dispatcher
或专用状态通知机制批量刷新界面。

------------------------------------------------------------------------

## 14. 性能与可观测性

### 14.1 必须监控的指标

  指标                                            说明
  ----------------------------------------------- --------------------
  `marketdata_ingress_ticks_total`                接收 Tick 总数
  `marketdata_ingress_rate`                       Tick/s
  `marketdata_partition_queue_depth`              分区队列深度
  `marketdata_partition_enqueue_failures_total`   入口投递失败数
  `marketdata_storage_queue_depth`                存储队列深度
  `marketdata_storage_failures_total`             存储失败数
  `marketdata_push_queue_depth`                   推送队列深度
  `marketdata_push_dropped_total`                 UI 推送合并/丢弃数
  `marketdata_ws_connections`                     WebSocket 连接数
  `marketdata_ws_bytes_sent_total`                网络发送字节数
  `marketdata_ws_messages_sent_total`             发送消息数
  `marketdata_sequence_gaps_total`                序列缺口数
  `marketdata_e2e_latency`                        端到端延迟分布
  `process_gc_allocated_bytes_total`              分配量
  GC 次数与暂停时间                               GC 压力

合约 ID
不宜直接作为高基数指标标签；可在日志或专门诊断事件中记录具体合约，避免监控系统指标基数失控。

### 14.2 延迟定义

必须区分以下时间点：

-   T1：CTP 回调进入本机；
-   T2：Ingress 标准化完成；
-   T3：分区 Worker 处理完成；
-   T4：二进制编码完成；
-   T5：WebSocket SendAsync 完成；
-   T6：客户端收到完整消息并解码完成。

端到端延迟以 T6 - T1
计算。跨机器测量需要时钟同步；同时保留服务端单机阶段耗时，避免时钟偏差误导结论。

### 14.3 优化技术

按测量结果逐步引入：

-   `Span<T>` / `ReadOnlySpan<T>`；
-   `Memory<T>`；
-   `ArrayPool<T>`；
-   `ValueTask<T>`（仅在确实有收益时）；
-   批量处理；
-   固定字段二进制协议；
-   预分配或复用缓冲区；
-   减少 LINQ、装箱和临时对象；
-   避免不必要的 `Task.Run`；
-   BenchmarkDotNet；
-   dotnet-counters、dotnet-trace、OpenTelemetry。

不要为了"零分配"牺牲可维护性。先建立基准，再对热点路径优化。

------------------------------------------------------------------------

## 15. 初始容量与参数配置

针对当前目标规模，建议从以下配置开始压测：

  参数                   初始配置 说明
  ------------------- ----------- ----------------
  合约数量                    100 测试目标
  Tick 输入             100,000/s 峰值测试目标
  客户端数                     10 测试目标
  Partition 数                  4 可调
  Partition Channel        65,536 每分区
  Push 队列                256 帧 每客户端起始值
  Tick Batch               512 条 最大条数
  刷新窗口                5～10ms 可调
  DuckDB Batch           5,000 条 起始值
  DuckDB 最大等待           100ms 起始值
  稳定性测试              60 分钟 最低一轮

这些参数是实验起点，不是已经验证的容量承诺。应通过实际硬件、CTP
数据分布、客户端订阅模式和磁盘性能验证。

### 15.1 网络带宽估算

假设每 Tick 载荷 68 Bytes，100,000 Tick/s：

-   单客户端原始 Tick 载荷约 6.8 MB/s；
-   约 54.4 Mbps；
-   10 个客户端全部订阅时约 544 Mbps；
-   尚未计入协议头、WebSocket、TCP/IP 和 TLS 开销。

因此必须实施合约订阅过滤、展示合并和带宽监控。

------------------------------------------------------------------------

## 16. 测试与验收

### 16.1 单元测试

-   SymbolId 分区映射；
-   同合约顺序；
-   Tick 编码/解码一致性；
-   非法协议头；
-   长度越界；
-   Sequence Gap 检测；
-   订阅幂等；
-   取消订阅；
-   客户端断开清理；
-   Latest-Value 合并；
-   K 线交易日历边界。

### 16.2 集成测试

-   WebSocket 连接与认证；
-   Subscribe / Unsubscribe；
-   TickBatch 收发；
-   KlineUpdate / KlineClosed；
-   Snapshot；
-   Resync；
-   慢客户端隔离；
-   DuckDB 批量写入；
-   服务重启；
-   断线与重连。

### 16.3 压力测试

  场景                  目标
  --------------------- ---------------------------
  纯 Ingress            100,000 Tick/s
  Ingress + Partition   100,000 Tick/s
  Ingress + Storage     验证持续落盘
  Ingress + Kline       验证计算正确性
  Ingress + Push        10 客户端并发
  全链路                所有模块同时运行
  慢客户端              验证队列隔离
  断线重连              验证 Snapshot/Incremental
  稳定性                连续运行 60 分钟

### 16.4 建议验收目标

  指标                           目标
  ------------------ ----------------
  输入吞吐             100,000 Tick/s
  客户端                           10
  合约                            100
  端到端 P50                 \<= 10ms
  端到端 P95                 \<= 30ms
  端到端 P99                 \<= 50ms
  Storage 静默丢失                  0
  Kline 静默缺口                    0
  UI 合并/丢弃               必须计数
  稳定运行                    60 分钟

上述均为目标值。正式验收应记录硬件、操作系统、网络、数据分布、订阅比例、压测工具和测试报告。不得将设计目标描述为已达到的性能。

------------------------------------------------------------------------

## 17. 分阶段实施计划

### Phase 1：Domain、Ingress、Partition

交付： - 标准化 Tick 模型； - SymbolId 映射； - 分区路由； - 有界
Channel； - 入口失败监控； - 分区顺序测试。

验收：同合约顺序正确，入口队列溢出可观测。

### Phase 2：Event Pipeline 与消费者隔离

交付： - Partition Worker； - Storage/Kline/Push 独立队列； -
批量消费； - 消费者积压监控； - 故障隔离策略。

验收：一个消费者变慢不导致其他消费者无界阻塞。

### Phase 3：WebSocket Gateway

交付： - WebSocket 连接； - 认证与授权； - ClientSession； -
单发送循环； - Subscribe/Unsubscribe； - 双向订阅索引； - 断开清理。

验收：连接生命周期和订阅路由正确。

### Phase 4：TSMDP Binary Protocol 与 Batcher

交付： - 协议规范； - 编码/解码； - TickBatch； - 刷新窗口； - ArrayPool
缓冲区； - 跨语言测试向量。

验收：编码解码一致，非法输入被拒绝。

### Phase 5：Snapshot、Resync、Kline

交付： - 快照版本； - 增量缓冲； - 断线补发； - 缓冲溢出重置； -
KlineUpdate/KlineClosed/Corrected； - 交易日历集成。

验收：客户端恢复后状态与服务端一致，缺口可检测。

### Phase 6：Vue 3、WPF 与性能验证

交付： - Vue 3 客户端； - WPF 客户端； - 图表增量刷新； -
BenchmarkDotNet； - 全链路压力测试； - 60 分钟稳定性报告。

验收：满足经过实际环境确认的性能目标。

------------------------------------------------------------------------

## 18. 风险与必须提前解决的问题

  --------------------------------------------------------------------------------
  风险                    影响                    控制措施
  ----------------------- ----------------------- --------------------------------
  CTP 回调线程阻塞        行情接收延迟或丢失      回调只做轻量标准化和非阻塞投递

  Channel 溢出            数据缺口                计数、告警、恢复设计

  下游消费者变慢          队列持续增长            独立有界队列和负载策略

  DuckDB 写入失败         原始数据不完整          本地可靠缓冲、故障告警

  客户端慢消费            内存增长                每连接独立队列、合并或断开

  Snapshot 竞态           快照与增量间缺口        先订阅缓冲，再取快照

  夜盘 K 线边界错误       K 线错误                交易所交易日历

  累计 Volume 误用        成交量重复累计          计算增量并处理重置

  网络序列化分配过多      GC 和延迟升高           批量二进制、缓冲复用

  跨机器时钟偏差          延迟统计失真            时钟同步和阶段耗时拆分
  --------------------------------------------------------------------------------

------------------------------------------------------------------------

## 19. V1.0 最终决策摘要

> **V1.1 覆盖说明：** 当前实施以第 2 节表格和
> [V1.1 SimplifiedPlan](TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md) 为准：
> 使用 SignalR over WebSocket + JSON，不实施原生 WebSocket、二进制协议、gRPC、SSE；
> 断线恢复先采用 Snapshot，不做增量补发。以下为 V1.0 长期演进参考。

1.  采用原生 WebSocket 作为高频行情网络通道。
2.  SignalR 保留给业务通知，不作为唯一 Tick 通道。
3.  内部采用 Channel`<T>`{=html} 和按 SymbolId 分区的单 Reader 模型。
4.  Storage、Kline、Push 使用独立消费队列。
5.  Tick 使用版本化二进制协议和批量发送。
6.  每个客户端使用独立发送队列和唯一发送循环。
7.  UI 展示允许最新值合并，逐笔分析不允许合并。
8.  断线恢复采用 Snapshot + Incremental。
9.  DuckDB 独立批量写入，不能受 WebSocket 影响。
10. K 线合成复用独立 Aggregator 和期货交易日历。
11. V1.0 单机部署，不提前引入分布式消息中间件。
12. 所有性能数字必须通过真实压测验证。

## 20. 开发前需要冻结的接口与参数

开始生成完整源码前，需进一步冻结：

-   CTP 原始字段到标准化模型的映射；
-   SymbolId 和合约元数据管理方式；
-   Sequence 的作用域和重置规则；
-   DuckDB 表结构、批量写入和故障恢复机制；
-   TSMDP 每个字段的最终类型、偏移和版本；
-   UI Tick 与逐笔 Tick 的订阅模式；
-   Snapshot 的一致性边界；
-   客户端身份认证与合约授权；
-   K 线交易日历接口；
-   目标部署机器的 CPU、内存、磁盘和网络条件。

在这些接口冻结并完成 Phase 1～2
的验证前，不建议一次性生成并投入使用全部生产代码。

------------------------------------------------------------------------

**文档结论：**

TradingStudio.MarketData.Push 应作为 TradingStudio.MarketData Platform
的独立实时分发子系统建设。其核心不是某一种网络协议，而是"分区事件管道 +
消费者隔离 + 订阅路由 + 批量二进制传输 + 背压控制 +
快照恢复"的完整工程体系。
