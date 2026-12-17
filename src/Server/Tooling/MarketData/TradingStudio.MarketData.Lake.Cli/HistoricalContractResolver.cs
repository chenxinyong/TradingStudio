using System.Globalization;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Lake.Cli;

internal sealed record ResolvedContract(
    InstrumentId InstrumentId,
    string Exchange,
    string Product,
    string Symbol,
    DateOnly Expiry);

internal static class HistoricalContractResolver
{
    public static ResolvedContract Resolve(
        string exchange,
        string sourceSymbol,
        DateOnly tradingDay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exchange);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceSymbol);
        var normalizedExchange = exchange.Trim().ToUpperInvariant();
        var normalized = sourceSymbol.Trim().ToUpperInvariant();
        var productLength = normalized
            .TakeWhile(character => character is >= 'A' and <= 'Z')
            .Count();
        if (productLength == 0 || productLength == normalized.Length)
        {
            throw new FormatException($"无法解析合约代码：{sourceSymbol}。");
        }

        var product = normalized[..productLength];
        var remainder = normalized[productLength..];
        var digitLength = remainder
            .TakeWhile(char.IsAsciiDigit)
            .Count();
        var suffix = remainder[..digitLength];
        var alphaSuffix = remainder[digitLength..];
        if (digitLength == 0 || !alphaSuffix.All(char.IsAsciiLetter))
        {
            throw new FormatException($"无法解析合约月份：{sourceSymbol}。");
        }

        int year;
        int month;
        if (normalizedExchange == "CZCE" && suffix.Length == 3)
        {
            var decade = (tradingDay.Year / 10) * 10;
            year = decade + (suffix[0] - '0');
            if (year < tradingDay.Year - 1)
            {
                year += 10;
            }
            else if (year > tradingDay.Year + 9)
            {
                year -= 10;
            }

            month = int.Parse(
                suffix.AsSpan(1, 2),
                CultureInfo.InvariantCulture);
        }
        else if (suffix.Length == 4)
        {
            year = 2000 + int.Parse(
                suffix.AsSpan(0, 2),
                CultureInfo.InvariantCulture);
            month = int.Parse(
                suffix.AsSpan(2, 2),
                CultureInfo.InvariantCulture);
        }
        else
        {
            throw new FormatException($"不支持的合约月份格式：{sourceSymbol}。");
        }

        if (month is < 1 or > 12)
        {
            throw new FormatException($"非法合约月份：{sourceSymbol}。");
        }

        var expiry = new DateOnly(year, month, 15);
        var symbol = normalizedExchange == "CZCE"
            ? product + expiry.ToString("yyMM", CultureInfo.InvariantCulture) + alphaSuffix
            : normalized;
        var key = new InstrumentKey(
            "CN",
            normalizedExchange,
            product,
            symbol,
            SecurityType.Future,
            "CNY",
            expiry);
        return new ResolvedContract(
            InstrumentIdFactory.Create(key),
            normalizedExchange,
            product,
            symbol,
            expiry);
    }
}
