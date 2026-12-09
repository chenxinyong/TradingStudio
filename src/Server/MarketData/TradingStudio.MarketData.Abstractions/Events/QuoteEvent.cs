namespace TradingStudio.MarketData.Abstractions;

public readonly record struct QuoteEvent(
    decimal? BidPrice,
    long? BidSize,
    decimal? AskPrice,
    long? AskSize);
