using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Core;

public static class InstrumentIdFactory
{
    public static InstrumentId Create(InstrumentKey key)
    {
        var canonical = string.Join(
            "|",
            key.Market.ToUpperInvariant(),
            key.Exchange.ToUpperInvariant(),
            key.Product.ToUpperInvariant(),
            key.Symbol.ToUpperInvariant(),
            ((int)key.SecurityType).ToString(System.Globalization.CultureInfo.InvariantCulture),
            key.Currency.ToUpperInvariant(),
            key.Expiry?.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) ?? "");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        var value = (int)(BinaryPrimitives.ReadUInt32LittleEndian(hash) & 0x7FFF_FFFFU);
        return new InstrumentId(value == 0 ? 1 : value);
    }
}
