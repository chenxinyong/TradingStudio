namespace TradingStudio.MarketData.Abstractions;

public readonly record struct ConnectionStateChanged(
    SessionConnectionState State,
    DateTimeOffset Timestamp,
    string? Reason = null,
    int Attempt = 0);
