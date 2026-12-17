using System.Globalization;
using System.Text;
using TradingStudio.MarketData.Archive.Parquet;

namespace TradingStudio.MarketData.Lake.Cli;

internal static class JinshuyuanCsvParser
{
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    static JinshuyuanCsvParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static IReadOnlyList<HistoricalTickRow> ParseFile(
        string path,
        DateOnly expectedTradingDay,
        ResolvedContract contract,
        string sourceSymbol,
        string source = "jinshuyuan")
    {
        var encoding = Encoding.GetEncoding(54936);
        var rows = new List<HistoricalTickRow>();
        using var reader = new StreamReader(path, encoding);
        var header = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(header))
        {
            throw new InvalidDataException($"空 CSV 文件：{path}");
        }

        var lineNumber = 1;
        DateTimeOffset? previousTime = null;
        long? previousVolume = null;
        decimal? previousTurnover = null;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var fields = line.Split(',');
            if (fields.Length < 44)
            {
                throw new InvalidDataException(
                    $"{path}:{lineNumber} 字段数不足：{fields.Length}。");
            }

            var tradingDay = ParseDate(fields[0]);
            if (tradingDay != expectedTradingDay)
            {
                throw new InvalidDataException(
                    $"{path}:{lineNumber} 交易日 {tradingDay:yyyy-MM-dd} " +
                    $"与预期 {expectedTradingDay:yyyy-MM-dd} 不一致。");
            }

            var businessDate = ParseDate(fields[43]);
            var time = TimeOnly.ParseExact(
                fields[20],
                "HH:mm:ss",
                CultureInfo.InvariantCulture);
            var milliseconds = string.IsNullOrWhiteSpace(fields[21])
                ? 0
                : int.Parse(fields[21], CultureInfo.InvariantCulture);
            if (milliseconds is < 0 or > 999)
            {
                throw new InvalidDataException(
                    $"{path}:{lineNumber} 毫秒非法：{fields[21]}。");
            }

            var exchangeTime = new DateTimeOffset(
                businessDate.ToDateTime(time).AddMilliseconds(milliseconds),
                ChinaOffset);
            var lastPrice = ParseDecimal(fields[4]);
            var bidPrice1 = ParseDecimal(fields[22]);
            var askPrice1 = ParseDecimal(fields[24]);
            var volume = ParseLong(fields[11]);
            var turnover = ParseDecimal(fields[12]);
            var high = ParseDecimal(fields[9]);
            var low = ParseDecimal(fields[10]);
            var upper = ParseDecimal(fields[16]);
            var lower = ParseDecimal(fields[17]);

            var flags = 0;
            if ((time.Hour == 8 || time.Hour == 20) && time.Minute == 59)
            {
                flags |= 1 << 0;
            }

            if (time > new TimeOnly(15, 0, 0) && time < new TimeOnly(18, 0, 0))
            {
                flags |= 1 << 1;
            }

            if (lastPrice is null || lastPrice <= 0)
            {
                flags |= 1 << 2;
            }

            if (bidPrice1 is > 0 && askPrice1 is > 0 && bidPrice1 > askPrice1)
            {
                flags |= 1 << 3;
            }

            var hasAnyDepth = false;
            for (var level = 0; level < 5; level++)
            {
                var index = 22 + level * 4;
                if (ParseLong(fields[index + 1]) is > 0 ||
                    ParseLong(fields[index + 3]) is > 0)
                {
                    hasAnyDepth = true;
                    break;
                }
            }

            if (!hasAnyDepth)
            {
                flags |= 1 << 4;
            }

            if (previousVolume.HasValue && volume.HasValue &&
                volume < previousVolume)
            {
                flags |= 1 << 5;
            }

            if (previousTurnover.HasValue && turnover.HasValue &&
                turnover < previousTurnover)
            {
                flags |= 1 << 6;
            }

            if (previousTime.HasValue && exchangeTime < previousTime.Value)
            {
                flags |= 1 << 7;
            }

            if (lastPrice is > 0 && high is > 0 && low is > 0 &&
                (lastPrice > high || lastPrice < low))
            {
                flags |= 1 << 8;
            }

            if (lastPrice is > 0 &&
                ((upper is > 0 && lastPrice > upper) ||
                 (lower is > 0 && lastPrice < lower)))
            {
                flags |= 1 << 9;
            }

            if ((volume ?? 0) < 0 || (turnover ?? 0) < 0)
            {
                flags |= 1 << 10;
            }

            var row = new HistoricalTickRow
            {
                InstrumentId = contract.InstrumentId.Value,
                TradingDay = tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                BusinessDate = businessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Exchange = contract.Exchange,
                Product = contract.Product,
                Symbol = contract.Symbol,
                SourceSymbol = sourceSymbol,
                Source = source,
                Sequence = lineNumber,
                ExchangeTimeUtc = exchangeTime.UtcDateTime,
                ReceiveTimeUtc = exchangeTime.UtcDateTime,
                LastPrice = lastPrice,
                Open = ParseDecimal(fields[8]),
                High = high,
                Low = low,
                PrevClose = ParseDecimal(fields[6]),
                PrevSettlement = ParseDecimal(fields[5]),
                Settlement = ParseDecimal(fields[15]),
                UpperLimit = upper,
                LowerLimit = lower,
                AveragePrice = ParseDecimal(fields[42]),
                Turnover = turnover,
                Volume = volume,
                OpenInterest = ParseDecimal(fields[13]),
                QualityFlags = flags,
                SchemaVersion = HistoricalTickParquetStore.CurrentSchemaVersion
            };

            row.BidPrice1 = ParseDecimal(fields[22]);
            row.BidSize1 = ParseLong(fields[23]);
            row.AskPrice1 = ParseDecimal(fields[24]);
            row.AskSize1 = ParseLong(fields[25]);
            row.BidPrice2 = ParseDecimal(fields[26]);
            row.BidSize2 = ParseLong(fields[27]);
            row.AskPrice2 = ParseDecimal(fields[28]);
            row.AskSize2 = ParseLong(fields[29]);
            row.BidPrice3 = ParseDecimal(fields[30]);
            row.BidSize3 = ParseLong(fields[31]);
            row.AskPrice3 = ParseDecimal(fields[32]);
            row.AskSize3 = ParseLong(fields[33]);
            row.BidPrice4 = ParseDecimal(fields[34]);
            row.BidSize4 = ParseLong(fields[35]);
            row.AskPrice4 = ParseDecimal(fields[36]);
            row.AskSize4 = ParseLong(fields[37]);
            row.BidPrice5 = ParseDecimal(fields[38]);
            row.BidSize5 = ParseLong(fields[39]);
            row.AskPrice5 = ParseDecimal(fields[40]);
            row.AskSize5 = ParseLong(fields[41]);
            rows.Add(row);
            previousTime = exchangeTime;
            previousVolume = volume;
            previousTurnover = turnover;
        }

        rows.Sort((left, right) =>
        {
            var time = left.ExchangeTimeUtc.CompareTo(right.ExchangeTimeUtc);
            return time != 0 ? time : left.Sequence.CompareTo(right.Sequence);
        });
        for (var index = 0; index < rows.Count; index++)
        {
            rows[index].Sequence = index + 1;
        }

        return rows;
    }

    private static DateOnly ParseDate(string value) =>
        DateOnly.ParseExact(
            value,
            "yyyyMMdd",
            CultureInfo.InvariantCulture);

    private static decimal? ParseDecimal(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static long? ParseLong(string value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
}
