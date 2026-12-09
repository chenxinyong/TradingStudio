using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace TradingStudio.MarketData.Observability;

/// <summary>
/// 把当前 Activity 的 TraceId/SpanId 写入日志，便于日志与链路关联。
/// </summary>
public sealed class ActivityTraceEnricher : ILogEventEnricher
{
    public void Enrich(
        LogEvent logEvent,
        ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);
        var activity = Activity.Current;
        if (activity is null)
        {
            return;
        }

        logEvent.AddPropertyIfAbsent(
            propertyFactory.CreateProperty(
                "TraceId",
                activity.TraceId.ToString()));
        logEvent.AddPropertyIfAbsent(
            propertyFactory.CreateProperty(
                "SpanId",
                activity.SpanId.ToString()));
    }
}
