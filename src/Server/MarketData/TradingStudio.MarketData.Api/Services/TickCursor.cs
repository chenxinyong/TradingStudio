using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TradingStudio.MarketData.Api;

internal sealed record TickCursor(
    [property: JsonPropertyName("o")] string Order,
    [property: JsonPropertyName("i")] long InstrumentId,
    [property: JsonPropertyName("d")] string TradingDay,
    [property: JsonPropertyName("t")] long ExchangeMs,
    [property: JsonPropertyName("s")] long Sequence);

internal static class TickCursorCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static string Encode(TickCursor cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        var json = JsonSerializer.Serialize(cursor, JsonOptions);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static TickCursor Decode(string value)
    {
        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            var padding = normalized.Length % 4;
            if (padding > 0)
            {
                normalized += new string('=', 4 - padding);
            }

            var json = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            var cursor = JsonSerializer.Deserialize<TickCursor>(json, JsonOptions);
            if (cursor is null ||
                cursor.InstrumentId <= 0 ||
                (cursor.Order is not "asc" and not "desc") ||
                cursor.ExchangeMs < 0 ||
                cursor.Sequence < 0 ||
                !DateOnly.TryParseExact(
                    cursor.TradingDay,
                    "yyyy-MM-dd",
                    out _))
            {
                throw new FormatException("游标内容非法。");
            }

            return cursor;
        }
        catch (Exception exception) when (
            exception is FormatException
                or JsonException
                or ArgumentException
                or OverflowException)
        {
            throw new MarketDataApiException(
                StatusCodes.Status400BadRequest,
                "invalid_cursor",
                "游标格式非法或已过期。");
        }
    }
}
