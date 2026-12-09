namespace TradingStudio.MarketData.Abstractions;

public interface IBarAggregator
{
    bool TryProcess(in MarketDataEnvelope marketEvent, out BarTransition transition);
}
