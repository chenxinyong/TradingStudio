using Serilog.Core;
using Serilog.Events;

namespace TradingStudio.MarketData.Observability;

/// <summary>
/// Serilog 的 MEL 提供程序会把 EventId 写成 StructureValue，
/// 这里提取其中的 Id，输出为简洁的 event=3301。
/// </summary>
public sealed class EventIdEnricher : ILogEventEnricher
{
    public void Enrich(
        LogEvent logEvent,
        ILogEventPropertyFactory propertyFactory)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        ArgumentNullException.ThrowIfNull(propertyFactory);
        if (!logEvent.Properties.TryGetValue("EventId", out var value) ||
            value is not StructureValue structure)
        {
            return;
        }

        foreach (var property in structure.Properties)
        {
            if (property.Name == "Id" &&
                property.Value is ScalarValue { Value: int id })
            {
                logEvent.AddPropertyIfAbsent(
                    propertyFactory.CreateProperty("EventIdCode", id));
                return;
            }
        }
    }
}
