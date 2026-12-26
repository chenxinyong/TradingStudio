using System.Globalization;
using System.Text;
using TradingStudio.MarketData.Abstractions;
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
        var expectedDayDigits = expectedTradingDay.ToString(
            "yyyyMMdd",
            CultureInfo.InvariantCulture);
        var tradingDayText = expectedTradingDay.ToString(
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture);
        var rows = new List<HistoricalTickRow>();
        using var reader = new StreamReader(path, encoding);
        var header = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(header))
        {
            throw new InvalidDataException($"空 CSV 文件：{path}");
        }

        var fieldStarts = new int[45];
        var fieldLengths = new int[45];
        var lineNumber = 1;
        DateTimeOffset? previousTime = null;
        long? previousVolume = null;
        decimal? previousTurnover = null;
        DateOnly lastBusinessDate = default;
        string? lastBusinessDateText = null;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var lineSpan = line.AsSpan();
            var fieldCount = SplitFields(lineSpan, fieldStarts, fieldLengths);
            if (fieldCount < 44)
            {
                throw new InvalidDataException(
                    $"{path}:{lineNumber} 字段数不足：{fieldCount}。");
            }

            var tradingDayField = GetField(lineSpan, fieldStarts, fieldLengths, 0);
            var businessDateField = GetField(
                lineSpan,
                fieldStarts,
                fieldLengths,
                43);
            var businessDate = ParseDateDigits(businessDateField);
            // 金数源 CZCE PX 等合约的夜盘行会把“交易日”写成自然日
            // （与业务日期一致），例如 PX405_20231018.csv 的夜盘行为 20231017。
            // 文件路径已绑定交易日的归档，因此允许交易日为预期值或业务日期。
            if (!tradingDayField.SequenceEqual(expectedDayDigits.AsSpan()) &&
                !tradingDayField.SequenceEqual(businessDateField))
            {
                var parsedDay = ParseDateDigits(tradingDayField);
                throw new InvalidDataException(
                    $"{path}:{lineNumber} 交易日 " +
                    $"{parsedDay:yyyy-MM-dd} 与预期 " +
                    $"{expectedTradingDay:yyyy-MM-dd} 不一致。");
            }

            if (businessDate != lastBusinessDate)
            {
                lastBusinessDate = businessDate;
                lastBusinessDateText = businessDate.ToString(
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture);
            }

            var timeField = GetField(lineSpan, fieldStarts, fieldLengths, 20);
            if (timeField.Length != 8 ||
                timeField[2] != ':' ||
                timeField[5] != ':')
            {
                throw new FormatException(
                    $"{path}:{lineNumber} 时间格式非法：{timeField.ToString()}。");
            }

            var hour = ParseTwoDigits(timeField[0], timeField[1]);
            var minute = ParseTwoDigits(timeField[3], timeField[4]);
            var second = ParseTwoDigits(timeField[6], timeField[7]);
            var millisecondsField = GetField(lineSpan, fieldStarts, fieldLengths, 21)
                .Trim();
            var milliseconds = millisecondsField.IsEmpty
                ? 0
                : ParseInt(millisecondsField);
            if (milliseconds is < 0 or > 999)
            {
                throw new InvalidDataException(
                    $"{path}:{lineNumber} 毫秒非法：{millisecondsField.ToString()}。");
            }

            var exchangeDateTime = new DateTime(
                businessDate.Year,
                businessDate.Month,
                businessDate.Day,
                hour,
                minute,
                second,
                milliseconds,
                DateTimeKind.Unspecified);
            var exchangeTime = new DateTimeOffset(exchangeDateTime, ChinaOffset);

            var lastPrice = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 4));
            var prevSettlement = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 5));
            var prevClose = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 6));
            var open = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 8));
            var high = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 9));
            var low = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 10));
            var volume = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 11));
            var turnover = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 12));
            var openInterest = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 13));
            var settlement = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 15));
            var upper = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 16));
            var lower = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 17));

            var bidPrice1 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 22));
            var bidSize1 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 23));
            var askPrice1 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 24));
            var askSize1 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 25));
            var bidPrice2 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 26));
            var bidSize2 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 27));
            var askPrice2 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 28));
            var askSize2 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 29));
            var bidPrice3 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 30));
            var bidSize3 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 31));
            var askPrice3 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 32));
            var askSize3 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 33));
            var bidPrice4 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 34));
            var bidSize4 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 35));
            var askPrice4 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 36));
            var askSize4 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 37));
            var bidPrice5 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 38));
            var bidSize5 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 39));
            var askPrice5 = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 40));
            var askSize5 = ParseLong(GetField(lineSpan, fieldStarts, fieldLengths, 41));
            var averagePrice = ParseDecimal(GetField(lineSpan, fieldStarts, fieldLengths, 42));

            var flags = 0;
            if ((hour == 8 || hour == 20) && minute == 59)
            {
                flags |= (int)TickQualityFlags.Auction;
            }

            var afterCloseTime = hour > 15 ||
                (hour == 15 && (minute > 0 || second > 0));
            if (afterCloseTime && hour < 18)
            {
                flags |= (int)TickQualityFlags.AfterClose;
            }

            if (lastPrice is null || lastPrice <= 0)
            {
                flags |= (int)TickQualityFlags.LastPriceZero;
            }

            if (bidPrice1 is > 0 && askPrice1 is > 0 && bidPrice1 > askPrice1)
            {
                flags |= (int)TickQualityFlags.CrossedBook;
            }

            var hasAnyDepth =
                bidSize1 is > 0 || askSize1 is > 0 ||
                bidSize2 is > 0 || askSize2 is > 0 ||
                bidSize3 is > 0 || askSize3 is > 0 ||
                bidSize4 is > 0 || askSize4 is > 0 ||
                bidSize5 is > 0 || askSize5 is > 0;
            if (!hasAnyDepth)
            {
                flags |= (int)TickQualityFlags.EmptyDepth;
            }

            if (previousVolume.HasValue && volume.HasValue &&
                volume < previousVolume)
            {
                flags |= (int)TickQualityFlags.VolumeRollback;
            }

            if (previousTurnover.HasValue && turnover.HasValue &&
                turnover < previousTurnover)
            {
                flags |= (int)TickQualityFlags.TurnoverRollback;
            }

            if (previousTime.HasValue && exchangeTime < previousTime.Value)
            {
                flags |= (int)TickQualityFlags.TimeOutOfOrder;
            }

            if (lastPrice is > 0 && high is > 0 && low is > 0 &&
                (lastPrice > high || lastPrice < low))
            {
                flags |= (int)TickQualityFlags.OhlcInconsistent;
            }

            if (lastPrice is > 0 &&
                ((upper is > 0 && lastPrice > upper) ||
                 (lower is > 0 && lastPrice < lower)))
            {
                flags |= (int)TickQualityFlags.PriceOutOfLimit;
            }

            if ((volume ?? 0) < 0 || (turnover ?? 0) < 0)
            {
                flags |= (int)TickQualityFlags.NegativeQuantity;
            }

            rows.Add(new HistoricalTickRow
            {
                InstrumentId = contract.InstrumentId.Value,
                TradingDay = tradingDayText,
                BusinessDate = lastBusinessDateText!,
                Exchange = contract.Exchange,
                Product = contract.Product,
                Symbol = contract.Symbol,
                SourceSymbol = sourceSymbol,
                Source = source,
                Sequence = lineNumber,
                ExchangeTimeUtc = exchangeTime.UtcDateTime,
                ReceiveTimeUtc = exchangeTime.UtcDateTime,
                LastPrice = lastPrice,
                Open = open,
                High = high,
                Low = low,
                PrevClose = prevClose,
                PrevSettlement = prevSettlement,
                Settlement = settlement,
                UpperLimit = upper,
                LowerLimit = lower,
                AveragePrice = averagePrice,
                Turnover = turnover,
                Volume = volume,
                OpenInterest = openInterest,
                BidPrice1 = bidPrice1,
                BidSize1 = bidSize1,
                AskPrice1 = askPrice1,
                AskSize1 = askSize1,
                BidPrice2 = bidPrice2,
                BidSize2 = bidSize2,
                AskPrice2 = askPrice2,
                AskSize2 = askSize2,
                BidPrice3 = bidPrice3,
                BidSize3 = bidSize3,
                AskPrice3 = askPrice3,
                AskSize3 = askSize3,
                BidPrice4 = bidPrice4,
                BidSize4 = bidSize4,
                AskPrice4 = askPrice4,
                AskSize4 = askSize4,
                BidPrice5 = bidPrice5,
                BidSize5 = bidSize5,
                AskPrice5 = askPrice5,
                AskSize5 = askSize5,
                QualityFlags = flags,
                SchemaVersion = HistoricalTickParquetStore.CurrentSchemaVersion
            });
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

    private static int SplitFields(
        ReadOnlySpan<char> line,
        int[] starts,
        int[] lengths)
    {
        var count = 0;
        var start = 0;
        for (var index = 0; index < line.Length; index++)
        {
            if (line[index] != ',')
            {
                continue;
            }

            starts[count] = start;
            lengths[count] = index - start;
            count++;
            start = index + 1;
            if (count >= starts.Length)
            {
                return count;
            }
        }

        starts[count] = start;
        lengths[count] = line.Length - start;
        return count + 1;
    }

    private static ReadOnlySpan<char> GetField(
        ReadOnlySpan<char> line,
        int[] starts,
        int[] lengths,
        int index) =>
        line.Slice(starts[index], lengths[index]);

    private static DateOnly ParseDateDigits(ReadOnlySpan<char> value)
    {
        if (value.Length != 8)
        {
            throw new FormatException($"日期格式非法：{value.ToString()}。");
        }

        var year =
            ParseDigit(value[0]) * 1000 +
            ParseDigit(value[1]) * 100 +
            ParseDigit(value[2]) * 10 +
            ParseDigit(value[3]);
        var month = ParseDigit(value[4]) * 10 + ParseDigit(value[5]);
        var day = ParseDigit(value[6]) * 10 + ParseDigit(value[7]);
        return new DateOnly(year, month, day);
    }

    private static int ParseTwoDigits(char tens, char ones) =>
        ParseDigit(tens) * 10 + ParseDigit(ones);

    private static int ParseInt(ReadOnlySpan<char> value)
    {
        var result = 0;
        foreach (var character in value)
        {
            result = result * 10 + ParseDigit(character);
        }

        return result;
    }

    private static int ParseDigit(char value)
    {
        if (value is < '0' or > '9')
        {
            throw new FormatException($"数字格式非法：{value}。");
        }

        return value - '0';
    }

    private static decimal? ParseDecimal(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        return value.IsEmpty
            ? null
            : decimal.Parse(
                value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture);
    }

    private static long? ParseLong(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        return value.IsEmpty
            ? null
            : long.Parse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture);
    }
}
