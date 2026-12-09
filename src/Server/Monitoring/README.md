# Monitoring（监控模块）

负责平台健康、告警、指标聚合和运行看板。

计划项目：

- `TradingStudio.Monitoring.Abstractions`：健康快照、告警规则、SLO 契约。
- `TradingStudio.Monitoring.Core`：健康聚合、告警求值、运行摘要。
- `TradingStudio.Monitoring.Host`：监控 API/后台任务。

现状：

- MarketData 的日志、指标和链路实现仍在 `TradingStudio.MarketData.Observability`。
- 当第二个业务模块需要统一日志/指标时，将其中的通用部分提取到
  `src/Shared/TradingStudio.Shared.Observability`。
- Prometheus/Grafana/OTel 部署配置放在 `src/Ops/observability/`。
