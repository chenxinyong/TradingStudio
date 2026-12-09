# .NET 10 / C# 统一日志与可观测性架构设计规范

**版本：** V1.0\
**日期：** 2026-12-05\
**适用项目：** TradingStudio、EnterprisePLM 及其他 .NET 10 应用\
**技术组合：** Microsoft.Extensions.Logging + Serilog + OpenTelemetry

> 说明：本文是 .NET 10 时期的通用架构规范，示例项目结构（如 `TradingStudio.Logging.*`）
> 不是当前仓库结构；仓库已升级到 .NET 11 / C# 15，当前模块结构见
> `docs/architecture/overview.md`。

------------------------------------------------------------------------

## 1. 文档目标

本文定义一套适用于现代 .NET 10
应用的统一日志与可观测性架构，明确组件职责、依赖边界、日志分类、结构化字段、性能规范、配置方式、部署建议和实施路线。

核心目标：

1.  业务代码只依赖 .NET 官方日志抽象，避免绑定具体日志实现。
2.  使用 Serilog 提供结构化日志、过滤、文件滚动和多目标输出能力。
3.  使用 OpenTelemetry 建立 Logs、Metrics、Traces 统一可观测性体系。
4.  将普通运行日志、交易审计事件和高频行情数据分离。
5.  在保证可诊断性的同时，控制高性能路径中的 CPU、内存分配和 I/O 开销。

> 重要原则：日志不是交易事实的唯一存储。订单、成交、风控决策等关键业务事实必须进入具备明确持久化、幂等、恢复和审计能力的业务存储或事件管道。

------------------------------------------------------------------------

## 2. 总体结论

推荐采用：

-   **Microsoft.Extensions.Logging（MEL）：** 业务代码统一日志接口。
-   **Serilog：** 主要日志 Provider /
    处理引擎，负责结构化日志、过滤、格式化和输出。
-   **OpenTelemetry：**
    统一可观测性标准，负责指标、链路追踪，以及按需导出日志。

三者职责不同，不是三个互相竞争的日志框架。

  -------------------------------------------------------------------------------------
  组件                           核心职责                       是否直接用于业务代码
  ------------------------------ ------------------------------ -----------------------
  Microsoft.Extensions.Logging   统一日志 API、DI               是
                                 集成、日志级别与类别

  Serilog                        日志事件处理、属性增强、Sink   通常否
                                 输出

  OpenTelemetry                  Logs、Metrics、Traces          通过 API / SDK
                                 标准化采集与导出               或自动埋点
  -------------------------------------------------------------------------------------

建议业务类库依赖
`Microsoft.Extensions.Logging.Abstractions`，由应用宿主负责配置实际
Provider。

------------------------------------------------------------------------

## 3. 架构设计

### 3.1 逻辑架构

``` text
┌──────────────────────────────────────────────────────────────┐
│                       Application / Host                     │
│  WPF / Worker Service / Web API / Console / Backtest         │
└──────────────────────────────┬───────────────────────────────┘
                               │ DI
┌──────────────────────────────▼───────────────────────────────┐
│              Microsoft.Extensions.Logging                    │
│             ILogger<T> / LogLevel / LoggerMessage             │
└──────────────────────────────┬───────────────────────────────┘
                               │ Provider
                 ┌─────────────┴─────────────┐
                 │                           │
┌────────────────▼──────────────┐ ┌──────────▼─────────────────┐
│          Serilog              │ │    OpenTelemetry Logging   │
│  Enrichment / Filtering       │ │    可选的日志导出通道       │
│  Console / File / Seq / Sink  │ │    OTLP Exporter           │
└────────────────┬──────────────┘ └──────────┬─────────────────┘
                 │                           │
                 ▼                           ▼
          本地/集中日志存储             OTel Collector / Backend

┌──────────────────────────────────────────────────────────────┐
│ OpenTelemetry SDK                                             │
│ Traces: ActivitySource / Activity                             │
│ Metrics: Meter / Counter / Histogram                          │
└──────────────────────────────┬───────────────────────────────┘
                               ▼
                      OTel Collector / Backend
```

### 3.2 关键设计原则

-   **接口与实现分离：** 业务代码使用 `ILogger<T>`，不直接调用
    `Serilog.Log`。
-   **宿主负责装配：** Provider、Sink、Exporter、采样和资源属性由 Host
    配置。
-   **结构化优先：** 使用命名属性，不依赖拼接后的自然语言文本做查询。
-   **分流处理：** 高频行情、交易审计和普通日志采用不同的数据通道。
-   **可观测性有成本：** Trace、Metric
    标签和日志属性必须控制基数与采集频率。
-   **失败策略明确：** 明确日志队列满、磁盘不可写、Collector
    不可用时的行为。

------------------------------------------------------------------------

## 4. 为什么选择这套组合

### 4.1 Microsoft.Extensions.Logging：统一编程接口

优势：

-   .NET 官方扩展体系的一部分。
-   与 Generic Host、依赖注入、配置和 Options 深度集成。
-   支持 `ILogger<T>` 类别日志。
-   支持日志级别、Scope、EventId 和 Source Generator。
-   类库无需依赖 Serilog、NLog 等具体实现。

业务代码示例：

``` csharp
public sealed class OrderService(
    ILogger<OrderService> logger)
{
    public void Submit(string orderId)
    {
        logger.LogInformation(
            "Submitting order {OrderId}",
            orderId);
    }
}
```

建议类库引用：

``` xml
<PackageReference Include="Microsoft.Extensions.Logging.Abstractions"
                  Version="10.0.0" />
```

版本应根据项目统一的 .NET 10 servicing
版本管理，不要在各项目中随意混用版本。

### 4.2 Serilog：结构化日志处理引擎

Serilog 的主要价值：

-   将日志记录为带属性的事件，而不仅是文本。
-   支持 Console、File、Seq 等输出目标。
-   支持按级别、类别和属性过滤。
-   支持 Enrichment，为事件补充应用名、环境、模块等字段。
-   支持文件按日期滚动、保留策略和异步 Sink。

结构化日志示例：

``` csharp
logger.LogInformation(
    "Order submitted {OrderId} for {InstrumentId} at {Price}",
    orderId,
    instrumentId,
    price);
```

推荐避免：

``` csharp
logger.LogInformation(
    $"Order submitted {orderId} for {instrumentId} at {price}");
```

字符串插值会提前构造文本，丢失结构化属性的优势，并可能在日志级别关闭时仍产生不必要的分配。

### 4.3 OpenTelemetry：统一可观测性标准

OpenTelemetry 关注三个信号：

  信号      回答的问题               常见类型
  --------- ------------------------ ---------------------------
  Logs      发生了什么？             业务日志、异常日志
  Metrics   系统整体状态如何？       Counter、Gauge、Histogram
  Traces    一次操作经过哪些环节？   Activity、Span

价值：

-   使用标准协议和语义约定，减少对单一观测平台的绑定。
-   通过 TraceId / SpanId 关联跨模块、跨进程操作。
-   用 Metrics 观察吞吐、延迟、队列积压和错误率。
-   可以通过 OpenTelemetry Collector 转发到不同后端。

OpenTelemetry 不是 Serilog 的替代品。可根据部署和查询需求，选择 MEL
OpenTelemetry Provider、Serilog OTLP
Sink，或其他受支持的导出路径。避免把同一条日志通过多个 Provider
重复导出。

------------------------------------------------------------------------

## 5. TradingStudio 日志分类

TradingStudio 包含
CTP、行情、策略、交易、风控、回测和数据存储。不能把所有数据都写入一个普通日志文件。

### 5.1 数据分类与处理方式

  --------------------------------------------------------------------------------------------
  数据类别          示例                         推荐通道                 可靠性要求
  ----------------- ---------------------------- ------------------------ --------------------
  系统运行日志      启动、关闭、配置加载         MEL + Serilog            常规

  应用诊断日志      异常、依赖故障               MEL + Serilog            高

  策略诊断日志      信号计算、状态变化           MEL + Serilog            按策略需求

  交易审计事件      委托、撤单、成交、风控拒绝   独立审计管道与持久化     很高

  Tick 行情         CTP 行情回调                 行情数据管道、批量落盘   数据完整性要求

  性能指标          延迟、吞吐、队列长度         OpenTelemetry Metrics    聚合采集

  操作链路          信号到订单的处理链           OpenTelemetry Traces     采样或关键路径记录
  --------------------------------------------------------------------------------------------

### 5.2 推荐目录

``` text
logs/
├── system/
│   ├── system-.log
│   └── system-error-.log
├── marketdata/
│   └── marketdata-.log
├── ctp/
│   └── ctp-.log
├── trading/
│   └── trading-.log
├── strategy/
│   └── strategy-.log
├── risk/
│   └── risk-.log
└── backtest/
    └── backtest-.log
```

目录按模块拆分只是初期本地文件方案。若使用 Seq 或集中日志平台，可通过
`Module`、`SourceContext` 等字段过滤，不必为每个模块创建大量 Sink。

### 5.3 交易审计必须独立

以下内容属于业务事实，而不只是诊断信息：

-   委托请求及其关键参数。
-   交易所 / CTP 返回结果。
-   撤单请求与撤单结果。
-   成交回报。
-   风控检查结论及规则版本。
-   人工操作、配置变更和权限操作。

审计设计至少考虑：

1.  事件唯一 ID 与幂等键。
2.  业务时间、接收时间和持久化时间。
3.  关联订单 ID、策略 ID、账户 ID、合约代码。
4.  事件顺序与来源。
5.  持久化确认、失败重试和恢复机制。
6.  权限控制、保留周期和防篡改要求。

普通异步日志队列不能承担审计数据的唯一可靠存储职责。

------------------------------------------------------------------------

## 6. 结构化日志规范

### 6.1 建议统一字段

  字段            含义           示例
  --------------- -------------- -----------------------------------
  Timestamp       事件时间       ISO 8601
  Level           日志级别       Information
  Application     应用名称       TradingStudio
  Environment     环境           Development
  Module          业务模块       Trading
  EventId         稳定事件编号   1001
  SourceContext   日志类别       TradingStudio.Engine.OrderService
  TraceId         链路 ID        W3C TraceId
  SpanId          当前 Span ID   W3C SpanId
  AccountId       账户标识       按安全要求脱敏
  StrategyId      策略标识       Strategy-A
  InstrumentId    合约代码       AU2702
  OrderId         订单标识       内部订单 ID

不是每条日志都必须包含全部字段。只记录对该事件有意义的属性。

### 6.2 日志级别

  级别          使用场景
  ------------- ----------------------------------
  Trace         极细粒度诊断，通常仅临时启用
  Debug         开发调试信息
  Information   正常业务状态变化
  Warning       可恢复异常、异常状态或风险提示
  Error         当前操作失败，需要排查
  Critical      应用或关键子系统无法继续正常运行

不要把正常高频业务事件全部记录为
Information。应根据实际排障价值设定日志粒度。

### 6.3 EventId 规范

建议按模块划分编号区间，例如：

  模块             编号区间
  ------------ ------------
  System         1000--1999
  CTP            2000--2999
  MarketData     3000--3999
  Strategy       4000--4999
  Trading        5000--5999
  Risk           6000--6999
  Storage        7000--7999
  Backtest       8000--8999

编号一经发布尽量保持稳定，不要因文案修改而重新分配。

------------------------------------------------------------------------

## 7. .NET 10 集成实现

### 7.1 推荐 NuGet 包

Serilog 基础包：

``` powershell
dotnet add package Serilog.Extensions.Hosting
dotnet add package Serilog.Settings.Configuration
dotnet add package Serilog.Sinks.Console
dotnet add package Serilog.Sinks.File
```

可选异步输出：

``` powershell
dotnet add package Serilog.Sinks.Async
```

OpenTelemetry：

``` powershell
dotnet add package OpenTelemetry.Extensions.Hosting
dotnet add package OpenTelemetry.Exporter.OpenTelemetryProtocol
dotnet add package OpenTelemetry.Instrumentation.Http
dotnet add package OpenTelemetry.Instrumentation.Runtime
```

如需将 MEL 日志直接导出为 OTLP，再评估并安装对应版本的 OpenTelemetry
logging provider。

> 包版本应统一使用与目标框架兼容、经过测试的稳定版本。不要把示例中的版本号当作永远固定的最新版本。

### 7.2 Host 集成示例

以下示例展示 Serilog 作为 MEL Provider 的基本接入方式：

``` csharp
using Serilog;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog((services, loggerConfiguration) =>
{
    loggerConfiguration
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "TradingStudio")
        .WriteTo.Console()
        .WriteTo.File(
            path: "logs/system/system-.log",
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 30,
            shared: true);
});

var app = builder.Build();

await app.RunAsync();
```

生产环境应进一步配置：

-   最低日志级别与各类别覆盖级别。
-   文件大小限制与保留策略。
-   敏感字段脱敏。
-   磁盘空间监控。
-   正常关闭时刷新日志缓冲区。
-   多进程文件共享策略。
-   异步队列容量与溢出策略。

### 7.3 appsettings.json 示例

``` json
{
  "Serilog": {
    "Using": [
      "Serilog.Sinks.Console",
      "Serilog.Sinks.File"
    ],
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft": "Warning",
        "System": "Warning"
      }
    },
    "Enrich": [
      "FromLogContext"
    ],
    "Properties": {
      "Application": "TradingStudio"
    }
  }
}
```

配置文件只表达通用配置。生产环境的路径、保留天数、环境名称和敏感信息处理应结合部署环境管理。

### 7.4 业务代码规范

``` csharp
public sealed class OrderService(
    ILogger<OrderService> logger)
{
    public void Submit(string orderId, string instrumentId)
    {
        logger.LogInformation(
            "Submitting order {OrderId} for {InstrumentId}",
            orderId,
            instrumentId);
    }
}
```

禁止在业务类库中直接使用：

``` csharp
Serilog.Log.Information("...");
```

除非是应用启动阶段尚未建立 DI 的特殊引导日志场景。

------------------------------------------------------------------------

## 8. 高性能日志规范

### 8.1 使用 LoggerMessage Source Generator

对于高频或重复调用的日志，优先使用 `[LoggerMessage]`：

``` csharp
internal static partial class TradingLog
{
    [LoggerMessage(
        EventId = 5001,
        Level = LogLevel.Information,
        Message = "Order submitted {OrderId} for {InstrumentId}")]
    public static partial void OrderSubmitted(
        ILogger logger,
        string orderId,
        string instrumentId);

    [LoggerMessage(
        EventId = 5002,
        Level = LogLevel.Error,
        Message = "Order submission failed {OrderId}")]
    public static partial void OrderSubmissionFailed(
        ILogger logger,
        string orderId,
        Exception exception);
}
```

调用：

``` csharp
TradingLog.OrderSubmitted(
    logger,
    orderId,
    instrumentId);
```

优点：

-   减少重复日志模板解析开销。
-   避免不必要的装箱和临时分配。
-   编译期生成实现。
-   便于统一 EventId 和模板。

### 8.2 热路径约束

CTP 行情回调、Tick 分发、策略计算和订单状态回调等热路径应遵守：

-   不在每个 Tick 上创建 Trace Span。
-   不对每个 Tick 进行 JSON 序列化。
-   不执行同步文件或网络 I/O。
-   不使用大量字符串插值。
-   不记录无排障价值的重复日志。
-   不在日志参数中传递大型对象或完整行情快照。
-   对高频状态采用计数器、直方图、抽样或聚合日志。

### 8.3 异步日志队列

异步 Sink 可以减少业务线程等待 I/O 的概率，但不代表零开销或绝对可靠。

必须明确：

  项目       设计要求
  ---------- --------------------------
  队列容量   有界，避免内存无限增长
  队列满     明确阻塞、丢弃或降级策略
  丢弃行为   计数并暴露监控指标
  写入失败   告警并保留可诊断信息
  进程退出   在允许的关闭时间内 Flush
  审计事件   不依赖普通日志异步队列

对于普通诊断日志，可以按级别制定降级策略；对于审计事件，必须使用独立可靠管道。

------------------------------------------------------------------------

## 9. OpenTelemetry 实施规范

### 9.1 Metrics：先做指标

建议先建立低基数、高价值指标：

  指标                              类型               用途
  --------------------------------- ------------------ ------------------
  marketdata_ticks_received_total   Counter            接收 Tick 总量
  trading_orders_submitted_total    Counter            提交订单总量
  trading_orders_failed_total       Counter            订单失败数量
  strategy_evaluation_duration      Histogram          策略计算耗时
  risk_check_duration               Histogram          风控耗时
  marketdata_queue_length           Observable Gauge   行情队列长度
  logging_queue_dropped_total       Counter            日志队列丢弃数量

指标命名应遵循 OpenTelemetry
语义约定和团队命名规范。示例名称仅作为项目内部命名参考。

禁止把 `OrderId`、`TraceId`、账户号、合约代码等高基数字段直接作为 Metric
标签。它们更适合出现在日志或 Trace 属性中。

### 9.2 Traces：追踪关键业务链路

建议建立以下 ActivitySource：

``` text
TradingStudio.MarketData
TradingStudio.Strategy
TradingStudio.Risk
TradingStudio.Trading
TradingStudio.CTP
TradingStudio.Storage
```

重点追踪：

``` text
MarketData Event
    └── Strategy Evaluation
          └── Risk Check
                └── Order Creation
                      └── CTP Submission
```

不要为每个 Tick 无差别创建
Span。可以追踪关键订单链路、抽样策略计算，或对异常和慢操作进行有控制的记录。

### 9.3 Trace 与日志关联

在支持 OpenTelemetry 的日志 Provider 和 Activity
上下文传播配置正确时，可以在日志中关联：

-   TraceId
-   SpanId
-   TraceFlags

这样可以从一次交易链路跳转到对应日志，反过来也可以从日志定位 Trace。

### 9.4 Collector 与后端

推荐生产架构：

``` text
.NET Application
    ├── Logs
    ├── Metrics
    └── Traces
          │
          ▼
OpenTelemetry Collector
    ├── 处理与过滤
    ├── 批量导出
    └── 路由
          │
          ├── Metrics Backend
          ├── Trace Backend
          └── Log Backend
```

初期可先使用本地文件和简单指标导出；当需要多进程统一观测时再部署
Collector 和集中式后端。

------------------------------------------------------------------------

## 10. 安全与合规

日志中禁止直接记录：

-   明文密码、访问令牌、API Key、Secret。
-   完整身份证件号、银行卡号等敏感个人信息。
-   未脱敏的认证请求和完整 HTTP Header。
-   不必要的账户隐私及业务机密。

建议：

1.  统一敏感字段脱敏策略。
2.  对日志文件设置最小访问权限。
3.  配置保留期限和归档策略。
4.  对审计数据设置独立权限与完整性保护。
5.  避免把不可信输入直接作为日志模板。
6.  防止换行符等输入造成日志伪造。
7.  生产环境限制 Debug / Trace 日志开启范围和时间。

------------------------------------------------------------------------

## 11. 监控与故障处理

至少监控以下项目：

-   日志写入错误数。
-   异步日志队列长度及丢弃数。
-   日志文件磁盘占用。
-   Collector 不可用或导出失败。
-   指标导出失败。
-   Trace 采样比例与导出失败。
-   应用关闭时日志 Flush 是否完成。

日志系统本身出现故障时，不应通过同一个已故障的日志通道无限递归记录错误。必要时使用受控的标准错误输出、健康状态或独立告警通道。

------------------------------------------------------------------------

## 12. 测试与性能基准

### 12.1 功能测试

-   日志级别过滤正确。
-   结构化属性名称和值正确。
-   EventId 稳定。
-   异常对象被正确记录。
-   Scope / TraceId 关联正确。
-   文件滚动和保留策略有效。
-   敏感信息脱敏有效。
-   关闭 Host 后缓冲日志按预期 Flush。
-   队列满和 Sink 故障行为符合设计。

### 12.2 BenchmarkDotNet 测试项目

比较以下场景：

1.  无日志调用。
2.  MEL 普通模板日志。
3.  MEL + LoggerMessage。
4.  Serilog 直接调用（仅作为基准对照）。
5.  同步文件 Sink。
6.  异步文件 Sink。
7.  启用 Enrichment。
8.  启用 Trace 关联。
9.  不同日志级别下的关闭路径。

关注指标：

-   Operations / Second。
-   Mean / P95 / P99。
-   Allocated Bytes / Operation。
-   Gen0 / Gen1 GC。
-   CPU 占用。
-   队列积压和丢弃数。
-   磁盘吞吐量。

必须在相同硬件、相同日志模板、相同输出介质和相同负载条件下比较。不要引用脱离测试环境的绝对性能数字。

------------------------------------------------------------------------

## 13. 项目结构建议

建议把可复用日志基础设施独立出来：

``` text
TradingStudio.Logging.sln
│
├── src/
│   ├── TradingStudio.Logging.Abstractions/
│   ├── TradingStudio.Logging.Serilog/
│   ├── TradingStudio.Logging.OpenTelemetry/
│   ├── TradingStudio.Logging.Audit/
│   └── TradingStudio.Logging.Diagnostics/
│
├── tests/
│   ├── TradingStudio.Logging.UnitTests/
│   ├── TradingStudio.Logging.IntegrationTests/
│   └── TradingStudio.Logging.Benchmarks/
│
└── samples/
    ├── WorkerService.Sample/
    └── WebApi.Sample/
```

职责建议：

  项目            职责
  --------------- --------------------------------------------------
  Abstractions    仅放确实需要跨项目共享的契约，不重复封装 ILogger
  Serilog         Serilog 配置、Enricher、Sink 装配
  OpenTelemetry   Meter、ActivitySource、Exporter 配置
  Audit           审计事件模型、可靠写入接口和持久化实现
  Diagnostics     统一指标名、事件 ID、诊断辅助工具

注意：不要为了分层而过度封装。`ILogger<T>`
本身已经是成熟抽象，除非有明确的业务需求，不必再造一套通用日志接口。

------------------------------------------------------------------------

## 14. 分阶段实施路线

  阶段   内容                            交付结果
  ------ ------------------------------- ------------------------
  V1.0   MEL + Serilog                   统一日志接口与本地输出
  V1.1   结构化字段、EventId、日志分类   日志规范
  V1.2   LoggerMessage、热路径约束       高性能日志实现
  V1.3   OpenTelemetry Metrics           运行指标监控
  V1.4   ActivitySource、Trace 关联      关键链路追踪
  V1.5   审计事件独立管道                交易审计可靠性
  V2.0   Collector 与集中式观测平台      多进程统一可观测性

建议先完成 V1.0--V1.2，确保基础日志可靠、可查询、性能可控，再逐步增加
OpenTelemetry 能力。

------------------------------------------------------------------------

## 15. TradingStudio 与 EnterprisePLM 的应用建议

  项目/模块               推荐方案
  ----------------------- -----------------------------------------------
  TradingStudio Core      依赖 MEL Abstractions
  CTP Gateway             MEL + LoggerMessage；关键回调避免重日志
  MarketData              MEL 记录状态；Tick 走独立数据管道
  Strategy Engine         MEL + 关键链路 Trace + 计算耗时 Metric
  Trading Engine          MEL + 独立交易审计
  Risk Engine             MEL + 风控决策审计 + 延迟指标
  Backtest                MEL；按回测任务隔离日志上下文
  WPF                     MEL + Serilog；界面展示通过独立日志订阅模型
  EnterprisePLM Web/API   MEL + Serilog + OpenTelemetry
  Hangfire Jobs           MEL + Serilog；记录 JobId、任务类型和执行结果

------------------------------------------------------------------------

## 16. 最终技术决策

建议正式采用以下技术边界：

1.  **所有业务代码统一使用 `Microsoft.Extensions.Logging.ILogger<T>`。**
2.  **Serilog 作为主要日志 Provider 和本地结构化日志处理引擎。**
3.  **OpenTelemetry 负责 Metrics、Traces，以及按需统一导出 Logs。**
4.  **Tick 行情不作为普通日志处理。**
5.  **委托、成交、撤单、风控决策等关键事件进入独立审计管道。**
6.  **高频路径优先使用 LoggerMessage、聚合指标和受控采样。**
7.  **所有异步队列必须有容量、溢出、失败和关闭策略。**
8.  **先建立稳定的本地日志能力，再建设集中式可观测平台。**

这套方案能够在不让业务代码绑定具体日志实现的前提下，提供结构化日志、性能诊断和跨模块链路追踪能力，并为
TradingStudio 后续多进程或分布式演进保留空间。

------------------------------------------------------------------------

## 17. 官方参考资料

-   Microsoft .NET
    Logging：<https://learn.microsoft.com/dotnet/core/extensions/logging>
-   Microsoft Logging Source
    Generation：<https://learn.microsoft.com/dotnet/core/extensions/logging/source-generation>
-   Serilog：<https://serilog.net/>
-   Serilog GitHub：<https://github.com/serilog/serilog>
-   OpenTelemetry
    .NET：<https://opentelemetry.io/docs/languages/dotnet/>
-   OpenTelemetry .NET
    Logs：<https://opentelemetry.io/docs/languages/dotnet/logs/>
-   OpenTelemetry .NET
    Metrics：<https://opentelemetry.io/docs/languages/dotnet/metrics/>
-   OpenTelemetry .NET
    Traces：<https://opentelemetry.io/docs/languages/dotnet/traces/>
-   OpenTelemetry Collector：<https://opentelemetry.io/docs/collector/>
-   Seq：<https://datalust.co/seq>
