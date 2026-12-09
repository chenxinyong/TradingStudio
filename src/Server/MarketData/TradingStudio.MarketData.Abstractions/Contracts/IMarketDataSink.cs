namespace TradingStudio.MarketData.Abstractions;

public interface IMarketDataSink
{
    bool TryWrite(in MarketDataEnvelope envelope);
}
