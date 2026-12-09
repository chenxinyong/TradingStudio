# 可观测性部署配置

| 文件 | 用途 |
| --- | --- |
| `prometheus.yml` | Prometheus 抓取 Worker `/metrics` |
| `alerts.yml` | 健康、无行情、丢包、重连、队列、归档告警 |
| `grafana-dashboard.json` | MarketData Worker 看板 |
| `otel-collector.yml` | OTLP Collector 示例（Prometheus/Tempo/Loki） |

使用说明、告警处置和 SimNow 验证步骤见
[`docs/MarketData/observability/README.md`](../../../docs/MarketData/observability/README.md)
与 [`runbook.md`](../../../docs/MarketData/observability/runbook.md)。
