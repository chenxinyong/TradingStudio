namespace TradingStudio.MarketData.Abstractions;

/// <summary>
/// 合约元数据存储，用于把稳定的 InstrumentId 映射回交易所、品种和合约代码。
/// </summary>
public interface IInstrumentStore
{
    ValueTask UpsertInstrumentsAsync(
        IReadOnlyCollection<InstrumentDefinition> instruments,
        CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<MarketInstrument>> ReadInstrumentsAsync(
        string? exchange,
        string? product,
        string? symbol,
        CancellationToken cancellationToken);
}
