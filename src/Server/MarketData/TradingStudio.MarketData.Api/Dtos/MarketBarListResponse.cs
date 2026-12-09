namespace TradingStudio.MarketData.Api;

/// <summary>Represents a paged historical bar response.</summary>
public sealed record MarketBarListResponse(
    int InstrumentId,
    string Resolution,
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<MarketBarResponse> Bars);
