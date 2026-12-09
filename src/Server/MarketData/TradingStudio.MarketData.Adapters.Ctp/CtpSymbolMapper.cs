using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class CtpSymbolMapper
{
    private readonly InstrumentCatalog _catalog;

    public CtpSymbolMapper(InstrumentCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public InstrumentDefinition Map(CtpInstrument source)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.InstrumentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.ExchangeId);

        var rawSymbol = source.InstrumentId.Trim().ToUpperInvariant();
        var product = GetProduct(rawSymbol);
        var expiry = source.Expiry;
        var symbol = CanonicalSymbol(
            source.ExchangeId,
            rawSymbol,
            product,
            expiry);
        var key = new InstrumentKey(
            "CN",
            source.ExchangeId.Trim().ToUpperInvariant(),
            product,
            symbol,
            SecurityType.Future,
            "CNY",
            expiry);
        var definition = new InstrumentDefinition(
            InstrumentIdFactory.Create(key),
            key,
            source.PriceTick,
            source.VolumeMultiple,
            1,
            null,
            null,
            ChinaFuturesSessions.CreateSessions(source.ExchangeId, product));
        _catalog.GetOrAdd(definition);
        _catalog.AddSupplierMapping(new SupplierInstrumentMapping(
            "CTP",
            source.ExchangeId,
            rawSymbol,
            definition.Id));
        return definition;
    }

    public static string CanonicalSymbol(
        string exchange,
        string instrumentId,
        DateOnly expiry)
    {
        var normalized = instrumentId.Trim().ToUpperInvariant();
        return CanonicalSymbol(
            exchange,
            normalized,
            GetProduct(normalized),
            expiry);
    }

    private static string CanonicalSymbol(
        string exchange,
        string instrumentId,
        string product,
        DateOnly? expiry)
    {
        if (!string.Equals(exchange, "CZCE", StringComparison.OrdinalIgnoreCase) ||
            expiry is null ||
            instrumentId.Length <= product.Length)
        {
            return instrumentId;
        }

        var suffix = instrumentId[product.Length..];
        if (suffix.Length is not 3 and not 4 ||
            !suffix.All(char.IsDigit))
        {
            return instrumentId;
        }

        return product + expiry.Value.ToString("yyMM", CultureInfo.InvariantCulture);
    }

    private static string GetProduct(string instrumentId)
    {
        var length = 0;
        while (length < instrumentId.Length &&
               char.IsLetter(instrumentId[length]))
        {
            length++;
        }

        if (length == 0)
        {
            throw new InvalidOperationException(
                $"合约“{instrumentId}”不包含品种前缀。");
        }

        return instrumentId[..length];
    }
}
