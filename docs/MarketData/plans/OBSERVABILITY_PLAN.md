# MarketData 可观测性方案 V1.0

> 历史方案（2026-12-05）：当前实现和接口以 `docs/MarketData/README.md` 与
> `TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md` 为准。

> 主要参考：
> - ChatGPT 分享《推荐日志组件》的分层建议：MEL 统一接口 + Serilog 日志引擎 +
>   OpenTelemetry 可观测性；系统日志、行情日志、审计事件、Tick 数据分开设计。
> - `docs/MarketData/DotNet10_Logging_Observability_Architecture_V1.0.md`：.NET 10 统一日志与
>   可观测性架构规范，包含 EventId 区间、结构化字段、性能约束、测试基准和实施路线。
>
> 本文结合 MarketData 当前已落地的 Serilog/OpenTelemetry 基础，给出下一阶段的完整方案。
>
> 状态（2026-12-05）：V1.1/V1.2/V1.3/V1.4 已完成；V2.0 的
> Prometheus/Grafana/告警/Collector 配置已交付，运行时抓取待部署环境验证。
> SimNow 7×24 环境已验证登录、结算确认、全市场发现（852 个期货）、
> 4 分片 852 个订阅和健康链路；其测试快照时间不在交易时段，归一化拒绝，
> 真实 Tick 归一化待 21:00 夜盘或下一交易时段用第一套环境复测。

---

## 1. 结论

采用 **Microsoft.Extensions.Logging + Serilog + OpenTelemetry**，但不要把三者当替代关系：

| 层 | 组件 | 职责 |
| --- | --- | --- |
| 业务代码层 | Microsoft.Extensions.Logging | 只依赖 `ILogger<T>`，不直接依赖 Serilog |
| 日志处理层 | Serilog | 结构化日志、过滤、路由、异步、文件滚动 |
| 系统监控层 | OpenTelemetry | Metrics、Traces、日志与链路关联、集中观测 |

原则：

1. **不自己造日志引擎**。基础设施交给 Serilog。
2. **业务代码不依赖 Serilog**。保留替换日志实现的能力。
3. **Tick 热路径不逐条写日志、不逐条建 Span**。行情数据走独立管道，指标走 OTel Metrics。
4. **交易审计不能依赖异步日志队列**。审计事件必须独立、可追溯、不可静默丢失。
5. **先分层，再集中化**。先做本地滚动日志和 Prometheus，再上 Collector/Grafana/Loki。

---

## 2. 数据分类（最重要）

| 数据类型 | 方案 | 说明 |
| --- | --- | --- |
| 系统运行日志 | MEL + Serilog → `logs/system/` | 启动、配置、异常、停机、归档 |
| 行情运行日志 | MEL + Serilog → `logs/marketdata/` | 连接、重连、订阅、拒单、数据质量、队列 |
| 交易审计事件 | 独立持久化 | 委托、成交、撤单、风控决策；不能依赖 Serilog Async |
| Tick/快照行情 | Raw DuckDB + Parquet | 当前已实现，是行情事实源；不写普通日志 |
| 指标 | OpenTelemetry Metrics | 队列、速率、延迟、重连、归档耗时 |
| 链路 | OpenTelemetry Traces | 合约发现、启动恢复、分片启动、归档；不覆盖每条 Tick |

**明确禁止：**

- 每条 Tick 写一条 `LogInformation`。
- 每条 Tick 创建一个 `Activity`/Span。
- 把委托、成交、风控决策只写入普通异步日志文件。
- 使用无界队列做日志或审计缓冲。

---

## 3. 当前已落地（2026-12-05）

- `TradingStudio.MarketData.Observability` 项目：
  - MEL 作为统一接口。
  - Serilog Async + Console + 分流文件：
    `logs/marketdata/`、`logs/ctp/`、`logs/system/`、`logs/system-error/`。
  - 中文级别 `[信息]`、`[警告]`、`[错误]`、`[严重]`。
  - 按天滚动，保留 14 个文件，超过 100MB 额外滚动。
  - `Application`、`Environment`、`Module`、`TraceId`、`SpanId` 已写入日志。
  - `Serilog:MinimumLevel` 已使用 `Default/Override` 对象结构。
  - 关键事件使用 Source Generated `[LoggerMessage]`，EventId 使用
    MarketData 3000-3999 区间；日志输出 `event=3301` 形式。
  - Tick 指标只在 Trade 事件上计数，tag 预计算，避免每事件装箱。
  - Prometheus Counter 使用 `_total` 后缀；新增 `in_session`、队列容量、
    分片期望/连接数 Gauge。
- OpenTelemetry：
  - 自定义 `MarketData` Meter。
  - 自定义 `ActivitySource`：`td-discovery`、`startup-recovery`、`shard-start`、`archive-day`。
  - ASP.NET Core、HttpClient、.NET Runtime 自动仪表化。
  - Prometheus `/metrics`。
  - 可选 OTLP 导出。
- Worker `/health`：健康 200，异常 503。
- 149 个测试通过，Worker 冒烟验证 `/metrics`、`/health`、日志分流和 TraceId 关联。

**当前缺口：**

1. Prometheus/Grafana 看板和告警规则已提供在 `docs/MarketData/observability/`，
   但尚未在安装了 Prometheus 的环境做运行时抓取/告警触发验证。
2. 交易审计模块尚未建立（MarketData 阶段暂无交易事件）。
3. CTP 适配器尚未注入 `ILogger`，`ctp/` 目录目前预留。
4. 启动/归档等低频日志仍使用普通 `LogInformation`，可按需继续迁移到
   `[LoggerMessage]` 并补 EventId。
5. `marketdata_log_queue_dropped` 尚未实现；Serilog Async 队列丢弃只能通过
   SelfLog/自定义 Sink 观察。

---

## 4. 目标日志架构

```text
TradingStudio.MarketData.Worker / TradingStudio.MarketData.Api
        │
        ▼
Microsoft.Extensions.Logging  ILogger<T>
        │
        ▼
Serilog
  ├─ Enrich: Module / MachineName / ThreadId / TraceId / SpanId / Environment
  ├─ Async Console
  ├─ Async File: logs/marketdata/marketdata-yyyyMMdd.log
  ├─ Async File: logs/system/system-yyyyMMdd.log        (Warning+)
  └─ Async File: logs/system/system-error-yyyyMMdd.log  (Error+)
        │
        ▼
OpenTelemetry
  ├─ Metrics → Prometheus /metrics 或 OTLP
  └─ Traces  → OTLP → Collector → Tempo/Jaeger
```

建议目录：

```text
logs/
├── system/
│   ├── system-20261205.log
│   └── system-error-20261205.log
├── marketdata/
│   └── marketdata-20261205.log
├── ctp/
│   └── ctp-20261205.log
├── trading/                 # 未来
├── strategy/                # 未来
├── risk/                    # 未来
├── backtest/                # 未来
└── audit/                   # 未来交易审计
    └── audit-20261205.log
```

**路由规则：**

| 文件 | 内容 | 过滤 |
| --- | --- | --- |
| `marketdata-*.log` | 行情采集运行日志 | `Module=MarketData`，Information+ |
| `ctp-*.log` | CTP 适配器/回调诊断 | `Module=CTP`，Warning+ |
| `system-*.log` | 系统级警告 | Warning+ |
| `system-error-*.log` | 错误与严重 | Error+ |
| `audit-*.log` | 交易审计 | 未来独立实现，不走 Serilog Async |

当前 CTP 适配器还没有注入 `ILogger`，CTP 相关异常由 Worker 记录在
`marketdata` 日志中。V1.1 可给 `TradingStudio.MarketData.Adapters.Ctp` 注入
`ILogger<T>`，把 CTP 回调异常单独路由到 `ctp/`；但不要记录每个 Tick。

---

## 5. 代码改造清单

### 5.1 日志按模块与级别分流

新增 `ModuleEnricher`，按 `SourceContext` 归类：

```csharp
public sealed class ModuleEnricher : ILogEventEnricher
{
    public void Enrich(
        LogEvent logEvent,
        ILogEventPropertyFactory factory)
    {
        var source = logEvent.Properties.TryGetValue(
            "SourceContext",
            out var value)
            ? value.ToString().Trim('"')
            : string.Empty;

        var module = source.StartsWith(
            "TradingStudio.MarketData.Worker",
            StringComparison.Ordinal)
            ? "MarketData"
            : source.StartsWith(
                "TradingStudio.MarketData.Api",
                StringComparison.Ordinal)
                ? "Api"
                : "System";

        logEvent.AddPropertyIfAbsent(
            factory.CreateProperty("Module", module));
    }
}
```

Serilog 子 Logger：

```csharp
loggerConfiguration
    .Enrich.WithProperty("Application", "TradingStudio.MarketData.Worker")
    .Enrich.WithProperty("Environment", environment)
    .Enrich.With(new ModuleEnricher())
    .WriteTo.Async(a => a.Console(outputTemplate: Template))
    .WriteTo.Logger(lc => lc
        .Filter.ByIncludingOnly(e =>
            e.Properties.TryGetValue("Module", out var m) &&
            m.ToString().Contains("MarketData"))
        .WriteTo.Async(a => a.File(
            "logs/marketdata/marketdata-.log",
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 14,
            shared: true,
            outputTemplate: Template)))
    .WriteTo.Logger(lc => lc
        .Filter.ByIncludingOnly(e => e.Level >= LogEventLevel.Warning)
        .WriteTo.Async(a => a.File(
            "logs/system/system-.log",
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 14,
            shared: true,
            outputTemplate: Template)))
    .WriteTo.Logger(lc => lc
        .Filter.ByIncludingOnly(e => e.Level >= LogEventLevel.Error)
        .WriteTo.Async(a => a.File(
            "logs/system/system-error-.log",
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 14,
            shared: true,
            outputTemplate: Template)));
```

### 5.2 日志关联 TraceId/SpanId

```csharp
public sealed class ActivityTraceEnricher : ILogEventEnricher
{
    public void Enrich(
        LogEvent logEvent,
        ILogEventPropertyFactory factory)
    {
        var activity = Activity.Current;
        if (activity is null)
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(
            factory.CreateProperty(
                "TraceId",
                activity.TraceId.ToString()));
        logEvent.AddPropertyIfAbsent(
            factory.CreateProperty(
                "SpanId",
                activity.SpanId.ToString()));
    }
}
```

输出模板：

```text
{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{LevelZh}] [{Application}/{Module}] trace={TraceId} span={SpanId} {SourceContext}: {Message:lj}{NewLine}{Exception}
```

这样在 Loki/Seq/Elastic 中可以直接按 `TraceId` 找到对应链路。

### 5.5 配置方式对齐

参考文档推荐由 Host 装配 Provider/Sink/Exporter，并使用
`AddSerilog + ReadFrom.Configuration + ReadFrom.Services`：

```csharp
builder.Services.AddSerilog((services, loggerConfiguration) =>
{
    loggerConfiguration
        .ReadFrom.Configuration(builder.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.With(new ModuleEnricher())
        .Enrich.With(new ActivityTraceEnricher())
        .Enrich.With(new ChineseLevelEnricher());
});
```

`appsettings.json` 使用标准 Serilog 结构：

```json
"Serilog": {
  "MinimumLevel": {
    "Default": "Information",
    "Override": {
      "Microsoft": "Warning",
      "System": "Warning"
    }
  },
  "Properties": {
    "Application": "TradingStudio.MarketData.Worker",
    "Environment": "Production"
  }
}
```

当前实现由 `UseMarketDataSerilog` 在代码中装配 Async/Console/File，并从
`Serilog:Path`、`Serilog:RetentionDays` 读取路径和保留策略。这样类型安全、
Async 嵌套配置简单；但与参考文档的标准 `Serilog` 配置结构不同。
V1.1 建议：

- 保留代码中的 Async Sink 装配，避免 `Serilog.Settings.Configuration`
  对嵌套 Async Sink 的配置兼容问题。
- 把 `MinimumLevel` 改成参考文档的对象结构（Default/Override），
  从配置读取。
- 把 `Application`、`Environment` 作为 `Properties` 或 Enricher 注入。
- 保持 `ReadFrom.Services`，允许后续从 DI 注入 Enricher/Sink。

> 如果希望完全配置化，再迁移到 `ReadFrom.Configuration`；不要让配置错误
> 导致生产环境日志静默丢失。

### 5.6 项目结构

当前 `TradingStudio.MarketData.Observability` 单项目足够：MEL 本身已是成熟抽象，
不必再造一套通用日志接口。

如果未来 TradingStudio 复用，再按参考文档拆分：

```text
TradingStudio.Logging.Abstractions
TradingStudio.Logging.Serilog
TradingStudio.Logging.OpenTelemetry
TradingStudio.Logging.Audit
TradingStudio.Logging.Diagnostics
```

拆分时保持：Abstractions 只放跨项目契约；Serilog 放 Enricher/Sink；
OpenTelemetry 放 Meter/ActivitySource/Exporter；Audit 独立可靠写入；
Diagnostics 统一指标名和 EventId。不要为了分层而过度封装。

### 5.3 使用 LoggerMessage Source Generator

高频/重要事件改用 `[LoggerMessage]`，减少装箱和字符串分配，并固定 EventId。

EventId 按参考文档的模块区间分配，编号一经发布保持稳定：

| 模块 | 编号区间 |
| --- | --- |
| System | 1000-1999 |
| CTP | 2000-2999 |
| MarketData | 3000-3999 |
| Strategy | 4000-4999 |
| Trading | 5000-5999 |
| Risk | 6000-6999 |
| Storage | 7000-7999 |
| Backtest | 8000-8999 |

MarketData 内部再按阶段细分：

| 区间 | 用途 |
| --- | --- |
| 3000-3099 | 启动/停止/配置 |
| 3100-3199 | TD 发现/订阅计划 |
| 3200-3299 | 连接/重连/订阅 |
| 3300-3399 | 数据质量/拒单 |
| 3400-3499 | 归档 |
| 3500-3599 | API |
| 3900-3999 | 严重/未处理异常 |

示例：

```csharp
internal static partial class MarketDataLog
{
    [LoggerMessage(
        EventId = 3201,
        Level = LogLevel.Information,
        Message = "行情分片 {Shard} 已连接（第 {Attempt} 次连接）。")]
    public static partial void ShardConnected(
        ILogger logger,
        int shard,
        int attempt);

    [LoggerMessage(
        EventId = 3301,
        Level = LogLevel.Warning,
        Message = "分片 {Shard} 拒绝行情快照（累计 {Count} 条）：{Reason}")]
    public static partial void SnapshotRejected(
        ILogger logger,
        int shard,
        long count,
        string reason);

    [LoggerMessage(
        EventId = 3901,
        Level = LogLevel.Critical,
        Message = "行情队列发生丢弃：Raw={RawDropped} 条，分钟线={BarDropped} 条，服务即将退出。")]
    public static partial void QueueDropped(
        ILogger logger,
        long rawDropped,
        long barDropped);
}
```

只对启动、连接、拒单、归档、错误等低频/重要路径使用；Tick 路径继续只用指标。

### 5.4 统一结构化字段

参考文档建议的统一字段：

| 字段 | 含义 | 示例 |
| --- | --- | --- |
| Timestamp | 事件时间 | ISO 8601 |
| Level | 日志级别 | Information |
| Application | 应用名称 | TradingStudio.MarketData.Worker |
| Environment | 环境 | Production |
| Module | 业务模块 | MarketData / CTP / System |
| EventId | 稳定事件编号 | 3201 |
| SourceContext | 日志类别 | TradingStudio.MarketData.Worker.MarketDataWorker |
| TraceId | 链路 ID | W3C TraceId |
| SpanId | 当前 Span ID | W3C SpanId |
| InstrumentId | 合约代码 | rb2612 |
| Shard | 分片号 | 0 |

不是每条日志都必须包含全部字段，只记录对该事件有意义的属性。
`Application`、`Environment`、`Module` 通过 Serilog Enricher 统一补充。
`TraceId`/`SpanId` 从 `Activity.Current` 读取；没有活动 Span 时留空。
`InstrumentId` 不作为 Metric 标签，只出现在日志/Trace 属性中，避免高基数。

### 5.4 补充告警辅助指标

当前已有：

- `marketdata_worker_healthy`
- `marketdata_last_tick_age`
- `marketdata_raw_queue_depth` / `marketdata_bars_queue_depth`
- `marketdata_ticks_received_total` / `marketdata_ticks_rejected_total`
- `marketdata_raw_written_total` / `marketdata_raw_dropped_total`
- `marketdata_bars_written_total` / `marketdata_bars_dropped_total`
- `marketdata_reconnects_total`
- `marketdata_archive_duration`
- `marketdata_checkpoint`

> OTel instrument 名不带 `_total`，Prometheus exporter 默认给 Counter 追加
> `_total`。当前实现关闭了该后缀（`DisableTotalNameSuffixForCounters = true`）；
> V1.1 建议恢复默认，使指标名与参考文档和 Prometheus 惯例一致。代码中的
> instrument 名保持不变。

建议增加：

| 指标 | 类型 | 用途 |
| --- | --- | --- |
| `marketdata_in_session` | Gauge | 1=当前处于任一交易时段，用于 gate `last_tick_age` 告警 |
| `marketdata_raw_queue_capacity` | Gauge | 队列容量，用于计算使用率 |
| `marketdata_bars_queue_capacity` | Gauge | 同上 |
| `marketdata_shards_expected` | Gauge | 期望分片数 |
| `marketdata_shards_connected` | Gauge | 已连接分片数 |
| `marketdata_log_queue_dropped` | Counter | Serilog Async 队列丢弃（需要自定义 sink 或 SelfLog 解析） |

---

## 6. Prometheus / Grafana / 告警

### 6.1 Prometheus scrape

```yaml
scrape_configs:
  - job_name: marketdata-worker
    metrics_path: /metrics
    static_configs:
      - targets: ["127.0.0.1:5080"]
```

如果 Prometheus 不在同一台机器，需要把 Worker 的 Kestrel 绑定到内网地址，或使用
Prometheus Agent/OTel Collector 做本地抓取后远程写入。

### 6.2 关键看板

| 面板 | 查询 |
| --- | --- |
| Worker 健康 | `marketdata_worker_healthy` |
| 行情事件速率 | `sum(rate(marketdata_ticks_received_total[1m]))` |
| 最后行情延迟 | `marketdata_last_tick_age` |
| Raw 队列深度 | `marketdata_raw_queue_depth` |
| 分钟线队列深度 | `marketdata_bars_queue_depth` |
| 丢弃速率 | `sum(rate(marketdata_raw_dropped_total[5m]))`、`sum(rate(marketdata_bars_dropped_total[5m]))` |
| 重连次数 | `sum(increase(marketdata_reconnects_total[10m]))` |
| 归档 P99 | `histogram_quantile(0.99, sum(rate(marketdata_archive_duration_bucket[1h])) by (le))` |
| 拒单速率 | `sum(rate(marketdata_ticks_rejected_total[5m]))` |

### 6.3 告警规则（建议）

```yaml
groups:
  - name: marketdata
    rules:
      - alert: MarketDataWorkerUnhealthy
        expr: marketdata_worker_healthy == 0
        for: 1m
        labels: { severity: critical }
        annotations:
          summary: "行情采集 Worker 不健康"

      - alert: MarketDataNoTicksInSession
        expr: >
          marketdata_in_session == 1
          and marketdata_last_tick_age > 60
        for: 2m
        labels: { severity: critical }
        annotations:
          summary: "交易时段内 60 秒无行情"

      - alert: MarketDataRawDropped
        expr: increase(marketdata_raw_dropped_total[5m]) > 0
        labels: { severity: critical }
        annotations:
          summary: "Raw 行情队列发生丢弃"

      - alert: MarketDataBarsDropped
        expr: increase(marketdata_bars_dropped_total[5m]) > 0
        labels: { severity: critical }
        annotations:
          summary: "分钟线队列发生丢弃"

      - alert: MarketDataFrequentReconnects
        expr: increase(marketdata_reconnects_total[10m]) > 3
        labels: { severity: warning }
        annotations:
          summary: "10 分钟内重连超过 3 次"

      - alert: MarketDataRawQueueHigh
        expr: >
          marketdata_raw_queue_depth
          / marketdata_raw_queue_capacity > 0.5
        for: 5m
        labels: { severity: warning }
        annotations:
          summary: "Raw 队列使用率超过 50%"
```

### 6.4 日志平台

- 本地排查：Serilog 滚动文件。
- 集中检索：Loki / Seq / Elasticsearch 任选其一。
- 关联方式：日志中的 `TraceId` 对应 OTel Trace。
- 保留策略：运行日志 14 天；审计日志按合规要求长期保留。
- 查询示例（Loki）：
  ```logql
  {app="TradingStudio.MarketData.Worker"} |= "拒绝行情快照"
  {app="TradingStudio.MarketData.Worker"} | json | TraceId="..."
  ```

---

## 7. 分阶段实施

按参考文档的阶段划分，当前实现已经在 V1.3/V1.4 有基础，但 V1.1/V1.2
的日志规范仍需补齐：

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| V1.0 | MEL + Serilog：统一接口与本地输出 | 已完成 |
| V1.1 | 结构化字段、EventId、日志分类（system/marketdata/ctp） | 已完成基础 |
| V1.2 | LoggerMessage Source Generator、热路径约束 | 已完成关键事件 |
| V1.3 | OpenTelemetry Metrics | 已完成基础 |
| V1.4 | ActivitySource、Trace 关联 | 已完成基础 |
| V1.5 | 审计事件独立管道 | 未来交易阶段 |
| V2.0 | Collector 与集中式观测平台 | 后续 |

下一步进入 Step 3：恢复 `_total` 指标命名，补 `in_session`/容量/分片连接数
指标；然后做 Step 4 的看板/告警/Collector。

---

## 8. 性能与可靠性约束

1. **Tick 路径零日志、零 Span**：只更新 Metrics；拒单日志按首次/每 100 条限流。
2. **Serilog Async 必须有界**：默认队列 10,000；溢出策略明确；SelfLog 输出到 stderr；建议增加队列丢弃指标。
3. **日志级别纪律**：生产默认 Information；高频模块可单独调到 Warning。
4. **审计独立**：未来交易审计使用同步/事务性持久化，不复用 Serilog Async。
5. **高基数控制**：指标 tag 只使用 `shard`，不按 instrument 打 tag；合约维度在 Collector 侧聚合。
6. **敏感信息**：密码、AuthCode 不落日志；UserId/AppId 脱敏；日志文件权限限制。
7. **Trace 采样**：高流量环境对 `TradingStudio.MarketData.Worker` 设置采样率；低频生命周期 Span 保持 100%。
8. **文件权限与磁盘**：服务账户对 `logs/` 有写权限；监控磁盘使用；保留策略与压缩。

### 8.1 功能测试

- 日志级别过滤正确（Information/Warning/Error/Critical）。
- 结构化属性名称和值正确；`Application`、`Environment`、`Module` 存在。
- EventId 稳定，不因文案修改而重新分配。
- 异常对象被正确记录。
- Scope / `TraceId` / `SpanId` 关联正确。
- 文件滚动、保留策略和大小切分有效。
- 敏感信息脱敏有效（密码、AuthCode、UserId、AppId）。
- 关闭 Host 后缓冲日志按预期 Flush。
- 队列满、磁盘不可写、Sink 故障行为符合设计；SelfLog 有记录。

### 8.2 BenchmarkDotNet

参考文档要求比较以下场景：

1. 无日志调用。
2. MEL 普通模板日志。
3. MEL + `[LoggerMessage]`。
4. Serilog 直接调用（仅基准对照）。
5. 同步文件 Sink。
6. 异步文件 Sink。
7. 启用 Enrichment。
8. 启用 Trace 关联。
9. 不同日志级别下的关闭路径（`IsEnabled=false`）。

关注指标：

- Operations/s、Mean/P95/P99。
- Allocated Bytes/Operation、Gen0/Gen1 GC、CPU。
- 队列积压和丢弃数、磁盘吞吐。

必须在相同硬件、模板、输出介质和负载下比较，不引用脱离环境的绝对数字。

### 8.3 安全与合规

- 禁止记录明文密码、令牌、API Key、Secret。
- 身份证、银行卡等敏感个人信息不落日志。
- 统一脱敏策略；日志文件最小权限。
- 不可信输入不作为日志模板；防止换行符造成日志伪造。
- 生产环境限制 Debug/Trace 的开启范围和时间。
- 审计数据独立权限、保留周期和完整性保护。
- 日志系统自身故障时，使用受控 stderr/健康状态/独立告警，不在同一日志通道递归记录错误。

---

## 9. 与参考建议的对应关系

| 参考建议 | 本方案 |
| --- | --- |
| MEL 作为统一接口 | 业务代码只依赖 `ILogger<T>` |
| Serilog 作为日志引擎 | Async + Console + File，结构化、滚动、路由 |
| OpenTelemetry 负责可观测性 | Metrics + Traces + 日志 TraceId 关联 |
| 系统/行情/交易/策略/风控/回测分开 | MarketData 阶段先分 `system/`、`marketdata/`、`ctp/`；交易审计预留 `audit/` |
| Tick 不逐条写日志 | Tick 只进 Raw DuckDB/指标，不进 Serilog |
| 审计不依赖异步日志 | 交易审计独立持久化（未来阶段） |
| LoggerMessage Source Generator | V1.2 对关键事件改造 |
| EventId 模块区间 | 按参考文档：System 1000、CTP 2000、MarketData 3000、Trading 5000 等 |
| 统一结构化字段 | Application、Environment、Module、EventId、TraceId、SpanId 等 |
| 分阶段实施 | V1.0 → V2.0；当前已提前完成 V1.3/V1.4 基础，先补 V1.1/V1.2 规范 |

---

## 10. 下一步

建议先做 **V1.1 + V1.2 的规范补齐**：

1. Serilog 日志分流：`marketdata/`、`ctp/`、`system/`、`system-error/`。
2. 增加 `ModuleEnricher`、`ActivityTraceEnricher`，注入
   `Application`/`Environment`，模板加入 `TraceId`/`SpanId`。
3. 按参考文档的模块区间定义 EventId（MarketData 3000-3999）。
4. 关键事件改用 `[LoggerMessage]`；Tick 路径保持零日志、零 Span。
5. 增加 `marketdata_in_session`、队列容量、分片连接数指标。
6. 补日志分流、Trace 关联、LoggerMessage、脱敏、Flush 的测试。
7. 更新部署文档、排查手册和 Prometheus/Grafana 看板。

完成 V1.1/V1.2 后，再进入 V1.3/V1.4 的指标/链路完善和 V2.0 的
Collector、集中式日志与告警平台。
