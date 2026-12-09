using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Core;

public static class ChinaFuturesSessions
{
    public static TimeZoneInfo TimeZone { get; } =
        TimeZoneInfo.CreateCustomTimeZone(
            "China Standard Market Time",
            TimeSpan.FromHours(8),
            "China Standard Market Time",
            "China Standard Market Time");

    public static SessionCalendar Create(
        string exchange,
        string product,
        ITradingCalendar? tradingCalendar = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exchange);
        ArgumentException.ThrowIfNullOrWhiteSpace(product);
        return new SessionCalendar(
            CreateSessions(exchange, product),
            TimeZone,
            tradingCalendar);
    }

    public static TradingSession[] CreateSessions(string exchange, string product)
    {
        exchange = exchange.ToUpperInvariant();
        product = product.ToUpperInvariant();
        var night = GetNightSession(exchange, product);
        var day = CreateDaySessions(exchange, product);
        return night is { } value
            ? [value, .. day]
            : day;
    }

    private static readonly TradingSession[] CommodityDaySessions =
    [
        new("Morning-1", new TimeOnly(9, 0), new TimeOnly(10, 15), false, true),
        new("Morning-2", new TimeOnly(10, 30), new TimeOnly(11, 30), false, true),
        new("Afternoon", new TimeOnly(13, 30), new TimeOnly(15, 0), false, true)
    ];

    private static readonly HashSet<string> DceNoNightProducts =
        new(StringComparer.Ordinal) { "BB", "FB", "JD", "LH", "RR" };

    private static readonly HashSet<string> CzceNoNightProducts =
        new(StringComparer.Ordinal)
        {
            "AP",
            "CJ",
            "JR",
            "LR",
            "PK",
            "PM",
            "RI",
            "RS",
            "SF",
            "SM",
            "UR",
            "WH"
        };

    private static readonly HashSet<string> GfexNightProducts =
        new(StringComparer.Ordinal) { "LC", "PS", "SI" };

    private static readonly HashSet<string> IneNightProducts =
        new(StringComparer.Ordinal) { "BC", "LU", "NR", "SC" };

    private static TradingSession? GetNightSession(string exchange, string product)
    {
        var end = GetNightEnd(exchange, product);
        if (end is null)
        {
            return null;
        }

        return new TradingSession(
            "Night",
            new TimeOnly(21, 0),
            end.Value,
            end.Value < new TimeOnly(21, 0),
            true);
    }

    private static TradingSession[] CreateDaySessions(
        string exchange,
        string product) =>
        exchange == "CFFEX"
            ? CreateCffexDaySessions(product)
            : CommodityDaySessions;

    private static TradingSession[] CreateCffexDaySessions(string product)
    {
        var afternoonEnd = product is "T" or "TF" or "TL" or "TS"
            ? new TimeOnly(15, 15)
            : new TimeOnly(15, 0);
        return
        [
            new("Morning", new TimeOnly(9, 30), new TimeOnly(11, 30), false, true),
            new("Afternoon", new TimeOnly(13, 0), afternoonEnd, false, true)
        ];
    }

    private static TimeOnly? GetNightEnd(string exchange, string product) =>
        exchange switch
        {
            "SHFE" => product switch
            {
                "AU" or "AG" => new TimeOnly(2, 30),
                "AD" or "AL" or "AO" or "CU" or "NI" or "PB" or "SN" or "SS" or "ZN"
                    => new TimeOnly(1, 0),
                _ => new TimeOnly(23, 0)
            },
            "INE" => !IneNightProducts.Contains(product)
                ? null
                : product switch
                {
                    "SC" => new TimeOnly(2, 30),
                    "BC" => new TimeOnly(1, 0),
                    _ => new TimeOnly(23, 0)
                },
            "DCE" => DceNoNightProducts.Contains(product)
                ? null
                : new TimeOnly(23, 0),
            "CZCE" => CzceNoNightProducts.Contains(product)
                ? null
                : new TimeOnly(23, 0),
            "GFEX" => GfexNightProducts.Contains(product)
                ? new TimeOnly(23, 0)
                : null,
            _ => null
        };
}
