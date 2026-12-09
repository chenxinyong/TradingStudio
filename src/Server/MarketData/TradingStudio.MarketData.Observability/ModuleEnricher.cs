using Serilog.Core;
using Serilog.Events;

namespace TradingStudio.MarketData.Observability;

/// <summary>
/// 按 SourceContext 归类业务模块，用于日志文件分流。
/// </summary>
public sealed class ModuleEnricher : ILogEventEnricher
{
    public void Enrich(
        LogEvent logEvent,
        ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);
        logEvent.AddPropertyIfAbsent(
            propertyFactory.CreateProperty(
                "Module",
                GetModule(logEvent)));
    }

    public static string GetModule(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        if (logEvent.Properties.TryGetValue("Module", out var moduleValue) &&
            moduleValue is ScalarValue { Value: string module })
        {
            return module;
        }

        var source = GetSourceContext(logEvent);
        if (source.StartsWith(
            "TradingStudio.MarketData.Adapters.Ctp",
            StringComparison.Ordinal))
        {
            return "CTP";
        }

        if (source.StartsWith(
            "TradingStudio.MarketData.Observability",
            StringComparison.Ordinal))
        {
            return "System";
        }

        if (source.StartsWith("TradingStudio.MarketData.", StringComparison.Ordinal))
        {
            return "MarketData";
        }

        if (source.StartsWith("Microsoft.", StringComparison.Ordinal) ||
            source.StartsWith("System.", StringComparison.Ordinal))
        {
            return "System";
        }

        return "Application";
    }

    internal static string GetSourceContext(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("SourceContext", out var value) &&
        value is ScalarValue { Value: string source }
            ? source
            : string.Empty;
}
