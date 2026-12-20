using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Core;

public static class InstrumentIdFactory
{
    public static InstrumentId Create(InstrumentKey key)
    {
        var expiry = ResolveCanonicalExpiry(key);
        var canonical = string.Join(
            "|",
            key.Market.ToUpperInvariant(),
            key.Exchange.ToUpperInvariant(),
            key.Product.ToUpperInvariant(),
            key.Symbol.ToUpperInvariant(),
            ((int)key.SecurityType).ToString(CultureInfo.InvariantCulture),
            key.Currency.ToUpperInvariant(),
            expiry?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        var value = (int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) & 0x7FFF_FFFFU);
        return new InstrumentId(value == 0 ? 1 : value);
    }

    /// <summary>
    /// 合约身份只依赖规范合约代码，不依赖交易所实际到期日（不同来源对到期日
    /// 的给出方式不同）。能从 Symbol 解析 4 位年月时固定使用合约月 15 日作为
    /// 规范到期占位，与既有金数源历史分区保持一致；无法解析时才回退到 Expiry。
    /// </summary>
    private static DateOnly? ResolveCanonicalExpiry(InstrumentKey key) =>
        TryParseSymbolExpiry(key.Symbol, out var expiry)
            ? expiry
            : key.Expiry;

    private static bool TryParseSymbolExpiry(string? symbol, out DateOnly expiry)
    {
        expiry = default;
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return false;
        }

        var normalized = symbol.Trim().ToUpperInvariant();
        var index = 0;
        while (index < normalized.Length &&
               normalized[index] is >= 'A' and <= 'Z')
        {
            index++;
        }

        var digitStart = index;
        while (index < normalized.Length &&
               normalized[index] is >= '0' and <= '9')
        {
            index++;
        }

        if (index - digitStart < 4)
        {
            return false;
        }

        var year = 2000 +
            ((normalized[digitStart] - '0') * 10) +
            (normalized[digitStart + 1] - '0');
        var month =
            ((normalized[digitStart + 2] - '0') * 10) +
            (normalized[digitStart + 3] - '0');
        if (month is < 1 or > 12)
        {
            return false;
        }

        expiry = new DateOnly(year, month, 15);
        return true;
    }
}
