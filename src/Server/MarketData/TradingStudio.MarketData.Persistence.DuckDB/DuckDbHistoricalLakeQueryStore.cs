using System.Data.Common;
using System.Globalization;
using System.Text;
using DuckDB.NET.Data;

namespace TradingStudio.MarketData.Persistence.DuckDB;

public sealed record LakeDepthLevel(decimal Price, long Size);

public sealed record LakeTickCursor(
    string TradingDay,
    long ExchangeMs,
    long InstrumentId,
    long Sequence);

public sealed record LakeTickRow(
    long InstrumentId,
    string Exchange,
    string Product,
    string Symbol,
    string TradingDay,
    string BusinessDate,
    string Source,
    long Sequence,
    long ExchangeMs,
    long ReceiveMs,
    decimal? LastPrice,
    long? Volume,
    decimal? Turnover,
    decimal? OpenInterest,
    decimal? Open,
    decimal? High,
    decimal? Low,
    decimal? PrevClose,
    decimal? PrevSettlement,
    decimal? Settlement,
    decimal? UpperLimit,
    decimal? LowerLimit,
    decimal? AveragePrice,
    IReadOnlyList<LakeDepthLevel> Bids,
    IReadOnlyList<LakeDepthLevel> Asks,
    int QualityFlags,
    int SchemaVersion);

public sealed record LakeInstrumentRow(
    long InstrumentId,
    string Exchange,
    string Product,
    string Symbol,
    string SourceSymbol);

public sealed record LakeCoverageRow(
    string TradingDay,
    string Source,
    string Exchange,
    long TickCount,
    long FirstMs,
    long LastMs,
    int? QualityFlags);

public sealed record LakeBarRow(
    string TradingDay,
    long BucketMs,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    decimal Volume,
    decimal QuoteVolume,
    long TradeCount,
    decimal? OpenInterest,
    decimal? SettlementPrice);

/// <summary>
/// 统一数据湖历史 Tick 的只读 DuckDB 查询存储。
/// 每次查询使用独立内存连接读取指定的 Parquet 分区，不修改数据湖。
/// </summary>
public sealed class DuckDbHistoricalLakeQueryStore
{
    public async ValueTask<long?> ResolveInstrumentAsync(
        IReadOnlyList<string> paths,
        string exchange,
        string symbol,
        CancellationToken cancellationToken)
    {
        using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT InstrumentId
            FROM {ParquetSourceSql(paths)}
            WHERE upper(Exchange) = upper($exchange)
              AND upper(Symbol) = upper($symbol)
            LIMIT 1
            """;
        command.Parameters.Add(new DuckDBParameter("exchange", exchange));
        command.Parameters.Add(new DuckDBParameter("symbol", symbol));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is null or DBNull
            ? null
            : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public async ValueTask<IReadOnlyList<LakeInstrumentRow>> QueryInstrumentsAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"""
            SELECT DISTINCT InstrumentId, Exchange, Product, Symbol, SourceSymbol
            FROM {ParquetSourceSql(paths)}
            ORDER BY Exchange, Symbol
            """;
        var rows = new List<LakeInstrumentRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new LakeInstrumentRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? string.Empty : reader.GetString(4)));
        }

        return rows;
    }

    public async ValueTask<IReadOnlyList<LakeTickRow>> QueryTicksAsync(
        IReadOnlyList<string> paths,
        long instrumentId,
        DateOnly? tradingDay,
        long? fromMs,
        long? toMs,
        int depth,
        int limit,
        string order,
        LakeTickCursor? cursor,
        int excludeQualityFlags,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            $"""
            SELECT InstrumentId, Exchange, Product, Symbol, TradingDay, BusinessDate,
                   Source, Sequence, epoch_ms(ExchangeTimeUtc) AS exchange_ms,
                   epoch_ms(ReceiveTimeUtc) AS receive_ms, LastPrice, Volume, Turnover,
                   OpenInterest, Open, High, Low, PrevClose, PrevSettlement, Settlement,
                   UpperLimit, LowerLimit, AveragePrice, QualityFlags, SchemaVersion,
                   BidPrice1, BidSize1, BidPrice2, BidSize2, BidPrice3, BidSize3,
                   BidPrice4, BidSize4, BidPrice5, BidSize5,
                   AskPrice1, AskSize1, AskPrice2, AskSize2, AskPrice3, AskSize3,
                   AskPrice4, AskSize4, AskPrice5, AskSize5
            FROM {ParquetSourceSql(paths)}
            WHERE InstrumentId = $instrument
            """);
        if (tradingDay.HasValue)
        {
            sql.Append(" AND TradingDay = $tradingDay");
        }
        else
        {
            sql.Append(
                " AND epoch_ms(ExchangeTimeUtc) >= $fromMs" +
                " AND epoch_ms(ExchangeTimeUtc) < $toMs");
        }

        if (excludeQualityFlags > 0)
        {
            sql.Append(" AND (QualityFlags & $excludeFlags) = 0");
        }

        if (cursor is not null)
        {
            var comparison = order == "asc" ? ">" : "<";
            sql.Append(
                $" AND (TradingDay, epoch_ms(ExchangeTimeUtc), InstrumentId, Sequence) " +
                $"{comparison} ('{EscapeSqlString(cursor.TradingDay)}', {cursor.ExchangeMs}, " +
                $"{cursor.InstrumentId}, {cursor.Sequence})");
        }

        var direction = order == "asc" ? "ASC" : "DESC";
        sql.Append(
            $" ORDER BY TradingDay {direction}, epoch_ms(ExchangeTimeUtc) {direction}, " +
            $"InstrumentId {direction}, Sequence {direction} LIMIT {limit}");

        using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = sql.ToString();
        command.Parameters.Add(new DuckDBParameter("instrument", instrumentId));
        if (tradingDay.HasValue)
        {
            command.Parameters.Add(new DuckDBParameter(
                "tradingDay",
                tradingDay.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        else
        {
            command.Parameters.Add(new DuckDBParameter("fromMs", fromMs!.Value));
            command.Parameters.Add(new DuckDBParameter("toMs", toMs!.Value));
        }

        if (excludeQualityFlags > 0)
        {
            command.Parameters.Add(new DuckDBParameter(
                "excludeFlags",
                excludeQualityFlags));
        }

        var rows = new List<LakeTickRow>(Math.Min(limit, 256));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new LakeTickRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetInt64(7),
                reader.GetInt64(8),
                reader.GetInt64(9),
                NullableDecimal(reader, 10),
                reader.IsDBNull(11) ? null : reader.GetInt64(11),
                NullableDecimal(reader, 12),
                NullableDecimal(reader, 13),
                NullableDecimal(reader, 14),
                NullableDecimal(reader, 15),
                NullableDecimal(reader, 16),
                NullableDecimal(reader, 17),
                NullableDecimal(reader, 18),
                NullableDecimal(reader, 19),
                NullableDecimal(reader, 20),
                NullableDecimal(reader, 21),
                NullableDecimal(reader, 22),
                ReadDepth(reader, 25, depth),
                ReadDepth(reader, 35, depth),
                reader.GetInt32(23),
                reader.GetInt32(24)));
        }

        return rows;
    }

    public async ValueTask<IReadOnlyList<LakeBarRow>> QueryBarsAsync(
        IReadOnlyList<string> paths,
        long instrumentId,
        DateOnly? tradingDay,
        long? fromMs,
        long? toMs,
        long bucketMs,
        int limit,
        int excludeQualityFlags,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            $"""
            WITH base AS (
                SELECT TradingDay, Sequence, LastPrice, Volume, Turnover,
                       OpenInterest, Settlement,
                       epoch_ms(ExchangeTimeUtc) AS exchange_ms,
                       CAST(floor(CAST(epoch_ms(ExchangeTimeUtc) AS DOUBLE) / {bucketMs})
                            AS BIGINT) * {bucketMs} AS bucket_ms,
                       lag(Volume) OVER (
                           PARTITION BY TradingDay
                           ORDER BY epoch_ms(ExchangeTimeUtc), Sequence) AS prev_volume,
                       lag(Turnover) OVER (
                           PARTITION BY TradingDay
                           ORDER BY epoch_ms(ExchangeTimeUtc), Sequence) AS prev_turnover
                FROM {ParquetSourceSql(paths)}
                WHERE InstrumentId = $instrument
            """);
        if (tradingDay.HasValue)
        {
            sql.Append(" AND TradingDay = $tradingDay");
        }
        else
        {
            sql.Append(
                " AND epoch_ms(ExchangeTimeUtc) >= $fromMs" +
                " AND epoch_ms(ExchangeTimeUtc) < $toMs");
        }

        if (excludeQualityFlags > 0)
        {
            sql.Append(" AND (QualityFlags & $excludeFlags) = 0");
        }

        sql.Append(
            $"""
                ),
                agg AS (
                    SELECT TradingDay, bucket_ms,
                           CAST(COALESCE(arg_min(LastPrice,
                               exchange_ms * 1000000 + Sequence), 0) AS DECIMAL(28,8)) AS open,
                           CAST(COALESCE(max(LastPrice), 0) AS DECIMAL(28,8)) AS high,
                           CAST(COALESCE(min(LastPrice), 0) AS DECIMAL(28,8)) AS low,
                           CAST(COALESCE(arg_max(LastPrice,
                               exchange_ms * 1000000 + Sequence), 0) AS DECIMAL(28,8)) AS close,
                           CAST(COALESCE(sum(CASE WHEN prev_volume IS NULL THEN 0
                               ELSE greatest(Volume - prev_volume, 0) END), 0)
                               AS DECIMAL(28,8)) AS volume,
                           CAST(COALESCE(sum(CASE WHEN prev_turnover IS NULL THEN 0
                               ELSE greatest(Turnover - prev_turnover, 0) END), 0)
                               AS DECIMAL(28,8)) AS turnover,
                           count(*) AS tick_count,
                           arg_max(OpenInterest, exchange_ms * 1000000 + Sequence)
                               AS open_interest,
                           arg_max(Settlement, exchange_ms * 1000000 + Sequence)
                               AS settlement
                    FROM base
                    GROUP BY TradingDay, bucket_ms
                )
                SELECT TradingDay, bucket_ms, open, high, low, close, volume, turnover,
                       tick_count, open_interest, settlement
                FROM agg
                ORDER BY bucket_ms
                LIMIT {limit}
                """);

        using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = sql.ToString();
        command.Parameters.Add(new DuckDBParameter("instrument", instrumentId));
        if (tradingDay.HasValue)
        {
            command.Parameters.Add(new DuckDBParameter(
                "tradingDay",
                tradingDay.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }
        else
        {
            command.Parameters.Add(new DuckDBParameter("fromMs", fromMs!.Value));
            command.Parameters.Add(new DuckDBParameter("toMs", toMs!.Value));
        }

        if (excludeQualityFlags > 0)
        {
            command.Parameters.Add(new DuckDBParameter(
                "excludeFlags",
                excludeQualityFlags));
        }

        var rows = new List<LakeBarRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new LakeBarRow(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.GetDecimal(2),
                reader.GetDecimal(3),
                reader.GetDecimal(4),
                reader.GetDecimal(5),
                reader.GetDecimal(6),
                reader.GetDecimal(7),
                reader.GetInt64(8),
                NullableDecimal(reader, 9),
                NullableDecimal(reader, 10)));
        }

        return rows;
    }

    public async ValueTask<IReadOnlyList<LakeCoverageRow>> QueryInstrumentCoverageAsync(
        IReadOnlyList<string> paths,
        long instrumentId,
        string? exchange,
        CancellationToken cancellationToken)
    {
        var sql = new StringBuilder(
            $"""
            SELECT TradingDay, Source, Exchange, count(*) AS tick_count,
                   min(epoch_ms(ExchangeTimeUtc)) AS first_ms,
                   max(epoch_ms(ExchangeTimeUtc)) AS last_ms,
                   bit_or(QualityFlags) AS quality_flags
            FROM {ParquetSourceSql(paths)}
            WHERE InstrumentId = $instrument
            """);
        if (!string.IsNullOrWhiteSpace(exchange))
        {
            sql.Append(" AND upper(Exchange) = upper($exchange)");
        }

        sql.Append(" GROUP BY TradingDay, Source, Exchange ORDER BY TradingDay, Source");
        using var connection = OpenConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = sql.ToString();
        command.Parameters.Add(new DuckDBParameter("instrument", instrumentId));
        if (!string.IsNullOrWhiteSpace(exchange))
        {
            command.Parameters.Add(new DuckDBParameter("exchange", exchange.Trim()));
        }

        var rows = new List<LakeCoverageRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new LakeCoverageRow(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt64(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                reader.IsDBNull(6)
                    ? null
                    : Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture)));
        }

        return rows;
    }

    private static DuckDBConnection OpenConnection()
    {
        var connection = new DuckDBConnection("DataSource=:memory:");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SET threads = 2;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static string ParquetSourceSql(IReadOnlyList<string> paths) =>
        "read_parquet([" +
        string.Join(", ", paths.Select(path => $"'{EscapeSqlString(path)}'")) +
        "])";

    private static string EscapeSqlString(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);

    private static IReadOnlyList<LakeDepthLevel> ReadDepth(
        DbDataReader reader,
        int startOrdinal,
        int depth)
    {
        if (depth == 0)
        {
            return [];
        }

        var levels = new List<LakeDepthLevel>(depth);
        for (var index = 0; index < depth; index++)
        {
            var priceOrdinal = startOrdinal + index * 2;
            var sizeOrdinal = priceOrdinal + 1;
            var price = NullableDecimal(reader, priceOrdinal) ?? 0m;
            var size = reader.IsDBNull(sizeOrdinal)
                ? 0L
                : Convert.ToInt64(
                    reader.GetValue(sizeOrdinal),
                    CultureInfo.InvariantCulture);
            levels.Add(new LakeDepthLevel(price, size));
        }

        return levels;
    }

    private static decimal? NullableDecimal(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : reader.GetDecimal(ordinal);
}
