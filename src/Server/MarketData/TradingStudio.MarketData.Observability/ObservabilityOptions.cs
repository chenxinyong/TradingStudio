namespace TradingStudio.MarketData.Observability;

public sealed class ObservabilityOptions
{
    /// <summary>
    /// 是否启用 OpenTelemetry 指标/链路导出和 /metrics 端点。
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 部署环境，写入 OpenTelemetry resource。
    /// </summary>
    public string Environment { get; set; } = "Production";

    /// <summary>
    /// OTLP 端点；为空时不导出 OTLP。
    /// </summary>
    public string? OtlpEndpoint { get; set; }
}
