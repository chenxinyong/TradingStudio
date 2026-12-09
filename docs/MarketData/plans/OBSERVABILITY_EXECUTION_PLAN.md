# MarketData 可观测性分步执行计划

> 历史执行记录（2026-12-05）：当前实现和接口以 `docs/MarketData/README.md` 与
> `TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md` 为准。

> 依据：`docs/MarketData/DotNet10_Logging_Observability_Architecture_V1.0.md`
> 与 `OBSERVABILITY_PLAN.md`。
>
> 执行约定：每一步都按 **实现 → 编译 → 单元测试 → Worker 冒烟 → 更新报告**
> 的顺序完成；未确认前不提交代码。

## 总览

| 步骤 | 范围 | 主要交付 | 验收标准 | 状态 |
| --- | --- | --- | --- | --- |
| Step 1 | V1.1 日志规范 | 日志分流、Application/Environment/Module、TraceId/SpanId、配置结构对齐 | 日志按模块落盘；日志带 TraceId/SpanId；测试通过 | **已完成** |
| Step 2 | V1.1/V1.2 事件规范 | EventId 区间、`[LoggerMessage]`、关键事件改造 | 关键事件 EventId 稳定；高频路径无新增分配 | **已完成** |
| Step 3 | V1.3/V1.4 指标完善 | `_total` 命名、`in_session`、队列容量、分片连接数 | Prometheus 指标与告警规则一致 | **已完成** |
| Step 4 | V2.0 集中观测 | Prometheus/Grafana 看板、告警、Runbook、Collector 示例 | 健康/无行情/丢包/重连/归档告警可触发 | **已完成（配置）；运行时待部署验证** |
| Step 5 | 测试与收尾 | 性能基准、安全/脱敏测试、最终报告 | 性能与安全检查通过 | **进行中（核心门禁已通过）** |

---

## Step 1：日志分流与 Trace 关联

### 目标

- 日志按 `marketdata/`、`ctp/`、`system/`、`system-error/` 分流。
- 每条日志带 `Application`、`Environment`、`Module`。
- 有活动 Span 时，日志带 `TraceId`、`SpanId`。
- `Serilog:MinimumLevel` 改成参考文档的 `Default/Override` 对象结构。
- 不改变现有业务日志文案。

### 改动文件

- `src/Server/MarketData/TradingStudio.MarketData.Observability/SerilogOptions.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Observability/ObservabilityExtensions.cs`
- 新增 `src/Server/MarketData/TradingStudio.MarketData.Observability/ModuleEnricher.cs`
- 新增 `src/Server/MarketData/TradingStudio.MarketData.Observability/ActivityTraceEnricher.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Worker/appsettings.json`
- `src/Server/MarketData/TradingStudio.MarketData.Api/appsettings.Api.json`
- `src/Tests/Server/MarketData/TradingStudio.MarketData.Ctp.Tests/ObservabilityTests.cs`

### 验收

- `logs/marketdata/marketdata-*.log` 只包含 `Module=MarketData` 的 Information+。
- `logs/ctp/ctp-*.log` 保留给 CTP 模块（当前可能为空）。
- `logs/system/system-*.log` 包含 Warning+；`system-error-*.log` 包含 Error+。
- 输出模板包含 `[{Application}/{Module}] trace={TraceId} span={SpanId}`。
- Worker 冒烟启动日志写入 `marketdata/`，且带 `Application=TradingStudio.MarketData.Worker`。
- 单元测试覆盖模块映射、Trace 属性、文件分流。

### 执行记录

- [x] 方案与参考文档对齐
- [x] 新增 `ModuleEnricher`、`ActivityTraceEnricher`
- [x] 调整 `SerilogOptions`（MinimumLevel 对象、Properties）与 Sink 路由
- [x] 更新 Worker/API appsettings
- [x] 更新测试（模块映射、Trace 属性、文件分流）
- [x] 编译 + 测试 + 冒烟：103 tests passed（Step 1 当时）；`/api/schema` 200；`marketdata/` 日志包含 `[TradingStudio.MarketData.Worker/MarketData]`，TD 发现日志带 `trace=... span=...`
- [x] 更新报告

Step 1 实际落点：

- `logs/marketdata/marketdata-YYYYMMDD.log`：MarketData Information+
- `logs/ctp/ctp-YYYYMMDD.log`：CTP 模块（当前无日志，预留）
- `logs/system/system-YYYYMMDD.log`：Warning+
- `logs/system/system-error-YYYYMMDD.log`：Error+
- 输出模板：`[信息] [Application/Module] trace=... span=... SourceContext: 消息`
- `Serilog:MinimumLevel` 已改为 `{ Default, Override }` 对象结构
- `Serilog:Properties` 支持 `Application`/`Environment`

---

## Step 2：EventId 与 LoggerMessage

### 目标

- 按参考文档模块区间定义 EventId，MarketData 使用 3000-3999。
- 启动、TD 发现、连接/重连、拒单、归档、严重错误改用 `[LoggerMessage]`。
- 保留结构化属性，不改变排障字段。

### 改动文件

- 新增 `src/Server/MarketData/TradingStudio.MarketData.Worker/Logging/MarketDataLog.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerHealth.cs`（如需要）
- `src/Tests/Server/MarketData/TradingStudio.MarketData.Ctp.Tests` 增加 EventId/LoggerMessage 测试

### 验收

- 关键日志 EventId 固定且不随文案变化。
- 同一事件在日志中可看到 EventId。
- 高频 Tick 路径没有新增日志调用或 Span。
- 全量测试通过。

### 执行记录

- [x] 新增 `MarketDataLog`（Source Generated `[LoggerMessage]`）
- [x] EventId 使用 MarketData 区间：3201-3207、3301、3901-3905
- [x] 连接/重连/拒单/队列丢弃/写入失败/未处理异常改用 `[LoggerMessage]`
- [x] 新增 `EventIdEnricher`，日志输出 `event=3301`
- [x] 指标 tag 预计算，Tick 指标只在 Trade 事件上 `Add`，避免每条快照 3 次计数
- [x] `ModuleEnricher` 改为 `ScalarValue` 模式匹配，过滤器路径无字符串分配
- [x] 新增 `MarketDataLogTests`，校验 EventId 和级别
- [x] 全量测试：105 passed
- [x] 性能门禁：benchmark exit 0；minute-aggregation 659k ops/s、P99 3.4 µs；
  raw-writer P99 189 ms，均在门禁范围内

### 性能约束（Step 2 起作为硬要求）

- Tick 路径：不写 Serilog、不创建 Activity、不做 LINQ、不做 JSON 序列化。
- 指标：`Counter.Add` 只在 Trade 事件上调用一次；tag 在分片启动时预计算，避免每事件装箱。
- 日志：关键重复事件使用 `[LoggerMessage]`；拒单日志首次 + 每 100 条限流。
- Enricher：`ModuleEnricher` 过滤器路径使用 `ScalarValue` 模式匹配，不分配字符串。
- Serilog Async：有界队列、`blockWhenFull: false`，慢磁盘不阻塞行情线程。
- 生命周期 Span 只覆盖 TD 发现、启动恢复、分片启动、归档，不覆盖 Tick。

---

## Step 3：指标命名与告警辅助指标

### 目标

- 恢复 Prometheus Counter 的 `_total` 后缀，与参考文档一致。
- 增加 `marketdata_in_session`、`marketdata_raw_queue_capacity`、
  `marketdata_bars_queue_capacity`、`marketdata_shards_expected`、
  `marketdata_shards_connected`。
- 更新告警表达式和文档。

### 改动文件

- `src/Server/MarketData/TradingStudio.MarketData.Observability/MarketDataMetrics.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Observability/ObservabilityExtensions.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs`
- `src/Server/MarketData/TradingStudio.MarketData.Worker/WorkerHealth.cs`
- 文档与测试

### 验收

- `/metrics` 中出现 `_total` Counter 和新增 Gauge。
- 告警表达式与指标名一致。
- 全量测试通过。

### 执行记录

- [x] 恢复 Prometheus Counter `_total` 默认后缀
- [x] 新增 `marketdata_in_session` Gauge
- [x] 新增 `marketdata_raw_queue_capacity` / `marketdata_bars_queue_capacity` Gauge
- [x] 新增 `marketdata_shards_expected` / `marketdata_shards_connected` Gauge
- [x] Worker 每 5 秒健康循环更新这些 Gauge，不进入 Tick 热路径
- [x] `MarketDataMetricsTests` 用 `MeterListener` 验证全部 Gauge
- [x] 全量测试：106 passed（Step 3 当时）
- [x] Worker 冒烟 `/metrics` 已出现 `marketdata_in_session`、容量、分片 Gauge；
  未完成 TD 发现时值为 0，符合预期
- [ ] 真实前置下验证非零值（2026-12-05 17:55 7×24 登录/订阅/健康已通过；
      但测试快照不在交易时段，归一化拒绝 4 条，待 21:00 夜盘或下一交易时段
      用第一套 `30011/30001` 复测）

---

## Step 4：Prometheus / Grafana / 告警 / Collector

### 目标

- 提供 Prometheus scrape 配置。
- 提供 Grafana 看板 JSON 或面板查询清单。
- 提供告警规则与 Runbook。
- 提供 OTel Collector 示例配置（OTLP → Prometheus/Tempo/Loki）。

### 交付

- `src/Ops/observability/prometheus.yml`
- `src/Ops/observability/alerts.yml`
- `src/Ops/observability/grafana-dashboard.json`
- `src/Ops/observability/otel-collector.yml`
- `docs/MarketData/observability/runbook.md`

### 验收

- 本地 Prometheus 能抓取 `/metrics`。
- 告警规则可加载。
- Runbook 覆盖健康、无行情、丢包、重连、归档失败。

### 执行记录

- [x] `prometheus.yml`：抓取 Worker `/metrics`
- [x] `alerts.yml`：健康、无行情、丢包、重连、队列、归档告警
- [x] `grafana-dashboard.json`：健康、交易时段、分片、速率、延迟、队列、丢弃、归档面板
- [x] `otel-collector.yml`：OTLP → Prometheus/Tempo/Loki 示例
- [x] `runbook.md`：告警处置、SimNow 模拟验证、安全要求
- [x] JSON/YAML 已通过 Python 解析校验
- [x] 新增 `src/Ops/MarketData/validate/simnow-validate.ps1`：环境变量注入、自动启动 Worker、
      轮询 `/health` 与 `/metrics`、生成 Markdown 验证报告、PASS/NO_TICKS/FAIL 退出码
- [x] 新增 `CtpFrontEnvironment`、TD 断开原因、TD 登录超时 EventId 3207
- [x] Worker 致命失败后进程退出码 1（Windows SCM 可触发恢复）
- [x] 全量测试：149 passed（Ctp 119）
- [ ] 本地 Prometheus 实际抓取与告警规则加载（当前机器未安装 Prometheus，
      留待部署环境验证）

---

## Step 5：性能与安全收尾

### 目标

- BenchmarkDotNet 对比：无日志、MEL 模板、LoggerMessage、同步/异步文件、
  Enrichment、Trace 关联、级别关闭路径。
- 安全测试：密码/AuthCode 不落日志、UserId/AppId 脱敏、日志注入防护。
- 更新 `CODE_REVIEW` 与 `OBSERVABILITY_PLAN` 的最终状态。

### 验收

- Benchmark 结果归档，未出现明显回归。
- 安全检查通过。
- 文档与代码一致。

### 执行记录

- [x] 沿用现有自定义 `BenchmarkRunner`（不额外引入 BenchmarkDotNet），
      新增 `logging-disabled` 场景：Debug `[LoggerMessage]` 在
      `IsEnabled=false` 时零分配
- [x] 基准结果：logging-disabled 14.3M ops/s、0 B/op；minute-aggregation
      P99 3.1 µs；raw-writer P99 140.8 ms；所有门禁通过；完整结果见
      `docs/MarketData/observability/benchmarks.md`
- [x] 安全：`CtpSettings.ToString` 隐藏 Password/AuthCode、脱敏 UserId/AppId；
      `CtpFrontEnvironment` 只输出环境信息
- [x] 全量测试：149 passed
- [ ] BenchmarkDotNet 完整矩阵（当前自定义门禁已覆盖核心热路径，可选）

### 全市场自动订阅与质量报告（2026-12-05）

- [x] Phase 1：按交易所全市场发现、注册表、差异日志
- [x] Phase 2：运行中批量订阅/退订、重连恢复、4 分片
- [x] Phase 3：订阅/接收/stale/missing/延迟/覆盖率指标与告警
- [x] Phase 4：每日质量报告 `quality/YYYYMMDD.json`
- [x] SimNow 7×24 实测：852 个期货、852 active、健康、0 重连；
      7×24 测试快照不在交易时段，`NO_TICKS`
- [ ] 真实 Tick 验证：21:00 夜盘或下一交易时段用第一套 `30011/30001`

---

## 执行顺序

1. 完成 Step 1，跑全量测试和 Worker 冒烟。
2. 确认后进入 Step 2；Step 2 完成后再做 Step 3。
3. Step 4 的看板/告警依赖 Step 3 的指标，放在 Step 3 之后。
4. Step 5 最后做，作为交付前收口。
