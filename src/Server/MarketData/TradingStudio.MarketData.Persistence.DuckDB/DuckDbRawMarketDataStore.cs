using System.Runtime.CompilerServices;
using System.Globalization;
using System.Data.Common;
using System.Text.Json;
using DuckDB.NET.Data;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Persistence.DuckDB;

public sealed class DuckDbRawMarketDataStore :
    IRawMarketDataStore,
    IMinuteBarStore,
    IDerivedBarStore,
    IInstrumentStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private const int ReadPageSize = 2_000;

    private readonly string _databasePath;
    private readonly string _writerVersion;
    private readonly string _sourceAdapterVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DuckDBConnection? _connection;
    private long? _lastCheckpointSequence;
    private long _cachedCheckpointSequence;
    private int _disposed;

    public long LastCheckpointSequence =>
        Interlocked.Read(ref _cachedCheckpointSequence);

    public DuckDbRawMarketDataStore(
        string databasePath,
        string writerVersion = "market-data-1",
        string sourceAdapterVersion = "unknown")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(writerVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceAdapterVersion);
        _databasePath = Path.GetFullPath(databasePath);
        _writerVersion = writerVersion;
        _sourceAdapterVersion = sourceAdapterVersion;
    }

    public async ValueTask OpenAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is not null)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
            _connection = new DuckDBConnection($"Data Source={_databasePath}");
            await _connection.OpenAsync(cancellationToken);
            await ExecuteNonQueryAsync(
                """
                CREATE TABLE IF NOT EXISTS market_raw_events (
                    instrument_id BIGINT NOT NULL,
                    event_sequence BIGINT NOT NULL,
                    event_kind VARCHAR NOT NULL,
                    exchange_time TIMESTAMPTZ NOT NULL,
                    receive_time TIMESTAMPTZ NOT NULL,
                    source VARCHAR NOT NULL,
                    quality INTEGER NOT NULL,
                    schema_version INTEGER NOT NULL,
                    writer_version VARCHAR NOT NULL,
                    source_adapter_version VARCHAR NOT NULL,
                    payload JSON NOT NULL,
                    PRIMARY KEY (instrument_id, event_sequence, event_kind)
                );
                CREATE TABLE IF NOT EXISTS market_checkpoints (
                    checkpoint_name VARCHAR PRIMARY KEY,
                    event_sequence BIGINT NOT NULL,
                    updated_at TIMESTAMPTZ NOT NULL
                );
                CREATE TABLE IF NOT EXISTS market_data_gaps (
                    gap_id VARCHAR PRIMARY KEY,
                    sequence BIGINT,
                    instrument_id BIGINT,
                    stage VARCHAR NOT NULL,
                    reason VARCHAR NOT NULL,
                    detected_at TIMESTAMPTZ NOT NULL,
                    details VARCHAR
                );
                CREATE TABLE IF NOT EXISTS market_instruments (
                    instrument_id BIGINT PRIMARY KEY,
                    market VARCHAR NOT NULL,
                    exchange VARCHAR NOT NULL,
                    product VARCHAR NOT NULL,
                    symbol VARCHAR NOT NULL,
                    security_type VARCHAR NOT NULL,
                    currency VARCHAR NOT NULL,
                    expiry VARCHAR,
                    active_from TIMESTAMPTZ,
                    active_to TIMESTAMPTZ,
                    updated_at TIMESTAMPTZ NOT NULL
                );
                CREATE TABLE IF NOT EXISTS market_bars_1m (
                    instrument_id BIGINT NOT NULL,
                    trading_day VARCHAR NOT NULL,
                    session_id VARCHAR,
                    start_time TIMESTAMPTZ NOT NULL,
                    end_time TIMESTAMPTZ NOT NULL,
                    open DECIMAL(28,8) NOT NULL,
                    high DECIMAL(28,8) NOT NULL,
                    low DECIMAL(28,8) NOT NULL,
                    close DECIMAL(28,8) NOT NULL,
                    volume DECIMAL(28,8) NOT NULL,
                    quote_volume DECIMAL(28,8) NOT NULL,
                    trade_count BIGINT NOT NULL,
                    open_interest DECIMAL(28,8),
                    settlement_price DECIMAL(28,8),
                    is_complete BOOLEAN NOT NULL,
                    is_regular_session BOOLEAN NOT NULL,
                    has_gap BOOLEAN NOT NULL,
                    revision INTEGER NOT NULL,
                    quality INTEGER NOT NULL,
                    schema_version INTEGER NOT NULL,
                    PRIMARY KEY (instrument_id, start_time)
                );
                CREATE TABLE IF NOT EXISTS market_bars_derived (
                    instrument_id BIGINT NOT NULL,
                    resolution VARCHAR NOT NULL,
                    trading_day VARCHAR NOT NULL,
                    session_id VARCHAR,
                    start_time TIMESTAMPTZ NOT NULL,
                    end_time TIMESTAMPTZ NOT NULL,
                    open DECIMAL(28,8) NOT NULL,
                    high DECIMAL(28,8) NOT NULL,
                    low DECIMAL(28,8) NOT NULL,
                    close DECIMAL(28,8) NOT NULL,
                    volume DECIMAL(28,8) NOT NULL,
                    quote_volume DECIMAL(28,8) NOT NULL,
                    trade_count BIGINT NOT NULL,
                    open_interest DECIMAL(28,8),
                    settlement_price DECIMAL(28,8),
                    is_complete BOOLEAN NOT NULL,
                    is_regular_session BOOLEAN NOT NULL,
                    has_gap BOOLEAN NOT NULL,
                    revision INTEGER NOT NULL,
                    quality INTEGER NOT NULL,
                    schema_version INTEGER NOT NULL,
                    PRIMARY KEY (instrument_id, resolution, start_time)
                );
                """,
                cancellationToken);
            _lastCheckpointSequence = await ReadCheckpointCoreAsync(cancellationToken);
            Interlocked.Exchange(
                ref _cachedCheckpointSequence,
                _lastCheckpointSequence ?? 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask WriteRawBatchAsync(
        ReadOnlyMemory<RawMarketDataRecord> events,
        CancellationToken cancellationToken)
    {
        if (events.IsEmpty)
        {
            return;
        }

        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = _connection!.BeginTransaction();
            using var appender = _connection.CreateAppender("market_raw_events");
            long maxSequence = 0;
            foreach (var record in events.Span)
            {
                var header = record.Event.Header;
                var row = appender.CreateRow();
                row.AppendValue((long)header.Instrument.Value)
                    .AppendValue(header.Sequence)
                    .AppendValue(header.Kind.ToString())
                    .AppendValue(header.ExchangeTime.UtcDateTime)
                    .AppendValue(header.ReceiveTime.UtcDateTime)
                    .AppendValue(header.Source)
                    .AppendValue((int)header.Quality)
                    .AppendValue(record.SchemaVersion)
                    .AppendValue(
                        string.IsNullOrWhiteSpace(record.WriterVersion)
                            ? _writerVersion
                            : record.WriterVersion)
                    .AppendValue(
                        string.IsNullOrWhiteSpace(record.SourceAdapterVersion)
                            ? _sourceAdapterVersion
                            : record.SourceAdapterVersion)
                    .AppendValue(JsonSerializer.Serialize(
                        PersistedEnvelope.From(record.Event),
                        SerializerOptions))
                    .EndRow();
                maxSequence = Math.Max(maxSequence, header.Sequence);
            }

            appender.Close();
            await SaveCheckpointCoreAsync(maxSequence, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _lastCheckpointSequence = Math.Max(
                _lastCheckpointSequence ?? 0,
                maxSequence);
            Interlocked.Exchange(
                ref _cachedCheckpointSequence,
                _lastCheckpointSequence ?? 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask RecordGapAsync(
        RawMarketDataGap gap,
        CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var command = _connection!.CreateCommand();
            command.CommandText =
                """
                INSERT OR REPLACE INTO market_data_gaps
                    (gap_id, sequence, instrument_id, stage, reason, detected_at, details)
                VALUES ($gap_id, $sequence, $instrument_id, $stage, $reason, $detected_at, $details);
                """;
            command.Parameters.Add(new DuckDBParameter(
                "gap_id",
                Guid.NewGuid().ToString("N")));
            command.Parameters.Add(new DuckDBParameter(
                "sequence",
                (object?)gap.Sequence ?? DBNull.Value));
            command.Parameters.Add(new DuckDBParameter(
                "instrument_id",
                (object?)gap.Instrument?.Value ?? DBNull.Value));
            command.Parameters.Add(new DuckDBParameter("stage", gap.Stage));
            command.Parameters.Add(new DuckDBParameter("reason", gap.Reason));
            command.Parameters.Add(new DuckDBParameter(
                "detected_at",
                gap.DetectedAt.UtcDateTime));
            command.Parameters.Add(new DuckDBParameter(
                "details",
                (object?)gap.Details ?? DBNull.Value));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask WriteSnapshotBatchAsync(
        RawSnapshotWriteBatch batch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(batch);
        if (batch.Events.Count == 0 && batch.Gaps.Count == 0)
        {
            return;
        }

        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = _connection!.BeginTransaction();
            if (batch.Events.Count > 0)
            {
                using var appender = _connection.CreateAppender("market_raw_events");
                foreach (var record in batch.Events)
                {
                    var header = record.Event.Header;
                    var row = appender.CreateRow();
                    row.AppendValue((long)header.Instrument.Value)
                        .AppendValue(header.Sequence)
                        .AppendValue(header.Kind.ToString())
                        .AppendValue(header.ExchangeTime.UtcDateTime)
                        .AppendValue(header.ReceiveTime.UtcDateTime)
                        .AppendValue(header.Source)
                        .AppendValue((int)header.Quality)
                        .AppendValue(record.SchemaVersion)
                        .AppendValue(
                            string.IsNullOrWhiteSpace(record.WriterVersion)
                                ? _writerVersion
                                : record.WriterVersion)
                        .AppendValue(
                            string.IsNullOrWhiteSpace(record.SourceAdapterVersion)
                                ? _sourceAdapterVersion
                                : record.SourceAdapterVersion)
                        .AppendValue(JsonSerializer.Serialize(
                            PersistedEnvelope.From(record.Event),
                            SerializerOptions))
                        .EndRow();
                }

                appender.Close();
            }

            if (batch.Gaps.Count > 0)
            {
                await using var gapCommand = _connection.CreateCommand();
                gapCommand.Transaction = transaction;
                gapCommand.CommandText =
                    """
                    INSERT OR REPLACE INTO market_data_gaps
                        (gap_id, sequence, instrument_id, stage, reason, detected_at, details)
                    VALUES ($gap_id, $sequence, $instrument_id, $stage, $reason, $detected_at, $details);
                    """;
                foreach (var gap in batch.Gaps)
                {
                    gapCommand.Parameters.Clear();
                    gapCommand.Parameters.Add(new DuckDBParameter(
                        "gap_id",
                        Guid.NewGuid().ToString("N")));
                    gapCommand.Parameters.Add(new DuckDBParameter(
                        "sequence",
                        (object?)gap.Sequence ?? DBNull.Value));
                    gapCommand.Parameters.Add(new DuckDBParameter(
                        "instrument_id",
                        (object?)gap.Instrument?.Value ?? DBNull.Value));
                    gapCommand.Parameters.Add(new DuckDBParameter("stage", gap.Stage));
                    gapCommand.Parameters.Add(new DuckDBParameter("reason", gap.Reason));
                    gapCommand.Parameters.Add(new DuckDBParameter(
                        "detected_at",
                        gap.DetectedAt.UtcDateTime));
                    gapCommand.Parameters.Add(new DuckDBParameter(
                        "details",
                        (object?)gap.Details ?? DBNull.Value));
                    await gapCommand.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            await SaveCheckpointCoreAsync(batch.CheckpointSequence, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            _lastCheckpointSequence = Math.Max(
                _lastCheckpointSequence ?? 0,
                batch.CheckpointSequence);
            Interlocked.Exchange(
                ref _cachedCheckpointSequence,
                _lastCheckpointSequence ?? 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async IAsyncEnumerable<RawMarketDataRecord> ReplayAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        var offset = 0;
        while (true)
        {
            var page = new List<(string Payload, int SchemaVersion, string WriterVersion, string AdapterVersion)>();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await using var command = _connection!.CreateCommand();
                command.CommandText =
                    $"""
                    SELECT payload, schema_version, writer_version, source_adapter_version
                    FROM market_raw_events
                    WHERE instrument_id = $instrument
                      AND exchange_time >= $start
                      AND exchange_time < $end
                    ORDER BY exchange_time, event_sequence,
                        CASE event_kind
                            WHEN 'Trade' THEN 0
                            WHEN 'Quote' THEN 1
                            WHEN 'Depth' THEN 2
                            WHEN 'InstrumentState' THEN 3
                        END
                    LIMIT {ReadPageSize} OFFSET {offset};
                    """;
                command.Parameters.Add(new DuckDBParameter("instrument", instrument.Value));
                command.Parameters.Add(new DuckDBParameter("start", start.UtcDateTime));
                command.Parameters.Add(new DuckDBParameter("end", end.UtcDateTime));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    page.Add((
                        reader.GetString(0),
                        reader.GetInt32(1),
                        reader.GetString(2),
                        reader.GetString(3)));
                }
            }
            finally
            {
                _gate.Release();
            }

            if (page.Count == 0)
            {
                yield break;
            }

            foreach (var row in page)
            {
                var persisted = JsonSerializer.Deserialize<PersistedEnvelope>(
                    row.Payload,
                    SerializerOptions);
                yield return new RawMarketDataRecord(
                    persisted!.ToEnvelope(),
                    row.SchemaVersion,
                    row.WriterVersion,
                    row.AdapterVersion);
            }

            if (page.Count < ReadPageSize)
            {
                yield break;
            }

            offset += page.Count;
        }
    }

    public async ValueTask<long?> GetCheckpointAsync(CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return _lastCheckpointSequence;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask UpsertInstrumentsAsync(
        IReadOnlyCollection<InstrumentDefinition> instruments,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(instruments);
        if (instruments.Count == 0)
        {
            return;
        }

        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var updatedAt = DateTime.UtcNow;
            await using var transaction = _connection!.BeginTransaction();
            foreach (var instrument in instruments
                .GroupBy(item => item.Id)
                .Select(group => group.Last()))
            {
                await using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    """
                    INSERT OR REPLACE INTO market_instruments
                        (instrument_id, market, exchange, product, symbol,
                         security_type, currency, expiry, active_from, active_to,
                         updated_at)
                    VALUES
                        ($instrument, $market, $exchange, $product, $symbol,
                         $security_type, $currency, $expiry, $active_from,
                         $active_to, $updated_at);
                    """;
                var key = instrument.Key;
                command.Parameters.Add(
                    new DuckDBParameter("instrument", instrument.Id.Value));
                command.Parameters.Add(
                    new DuckDBParameter("market", key.Market));
                command.Parameters.Add(
                    new DuckDBParameter("exchange", key.Exchange));
                command.Parameters.Add(
                    new DuckDBParameter("product", key.Product));
                command.Parameters.Add(
                    new DuckDBParameter("symbol", key.Symbol));
                command.Parameters.Add(
                    new DuckDBParameter(
                        "security_type",
                        key.SecurityType.ToString()));
                command.Parameters.Add(
                    new DuckDBParameter("currency", key.Currency));
                command.Parameters.Add(
                    new DuckDBParameter(
                        "expiry",
                        key.Expiry?.ToString("yyyyMMdd") ?? (object)DBNull.Value));
                command.Parameters.Add(
                    new DuckDBParameter(
                        "active_from",
                        instrument.ActiveFrom?.UtcDateTime ?? (object)DBNull.Value));
                command.Parameters.Add(
                    new DuckDBParameter(
                        "active_to",
                        instrument.ActiveTo?.UtcDateTime ?? (object)DBNull.Value));
                command.Parameters.Add(
                    new DuckDBParameter("updated_at", updatedAt));
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask<IReadOnlyList<MarketInstrument>> ReadInstrumentsAsync(
        string? exchange,
        string? product,
        string? symbol,
        CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var command = _connection!.CreateCommand();
            var clauses = new List<string>();
            if (!string.IsNullOrWhiteSpace(exchange))
            {
                clauses.Add("upper(exchange) = $exchange");
                command.Parameters.Add(
                    new DuckDBParameter(
                        "exchange",
                        exchange.Trim().ToUpperInvariant()));
            }

            if (!string.IsNullOrWhiteSpace(product))
            {
                clauses.Add("upper(product) = $product");
                command.Parameters.Add(
                    new DuckDBParameter(
                        "product",
                        product.Trim().ToUpperInvariant()));
            }

            if (!string.IsNullOrWhiteSpace(symbol))
            {
                clauses.Add("upper(symbol) = $symbol");
                command.Parameters.Add(
                    new DuckDBParameter(
                        "symbol",
                        symbol.Trim().ToUpperInvariant()));
            }

            command.CommandText =
                """
                SELECT instrument_id, market, exchange, product, symbol,
                       security_type, currency, expiry, active_from, active_to,
                       updated_at
                FROM market_instruments
                """ +
                (clauses.Count == 0
                    ? string.Empty
                    : " WHERE " + string.Join(" AND ", clauses)) +
                """
                 ORDER BY exchange, product, symbol;
                """;
            var result = new List<MarketInstrument>();
            await using var reader =
                await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var securityType = Enum.TryParse<SecurityType>(
                    reader.GetString(5),
                    ignoreCase: true,
                    out var parsedSecurityType)
                    ? parsedSecurityType
                    : SecurityType.Future;
                result.Add(new MarketInstrument(
                    new InstrumentId(checked((int)reader.GetInt64(0))),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    securityType,
                    reader.GetString(6),
                    ReadDateOnly(reader, 7),
                    ReadTimestamp(reader, 8),
                    ReadTimestamp(reader, 9),
                    ReadTimestamp(reader, 10) ?? DateTimeOffset.MinValue));
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask UpsertMinuteBarsAsync(
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken)
    {
        if (bars.IsEmpty)
        {
            return;
        }

        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = _connection!.BeginTransaction();
            foreach (var bar in bars.ToArray())
            {
                await InsertMinuteBarAsync(bar, transaction, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async IAsyncEnumerable<MarketBar> ReadMinuteBarsAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        var offset = 0;
        while (true)
        {
            var page = new List<MarketBar>();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await using var command = _connection!.CreateCommand();
                command.CommandText =
                    $"""
                    SELECT trading_day, session_id, start_time, end_time,
                           open, high, low, close, volume, quote_volume, trade_count,
                           open_interest, settlement_price, is_complete, is_regular_session,
                           has_gap, revision, quality, schema_version
                    FROM market_bars_1m
                    WHERE instrument_id = $instrument
                      AND start_time >= $start
                      AND start_time < $end
                    ORDER BY start_time
                    LIMIT {ReadPageSize} OFFSET {offset};
                    """;
                command.Parameters.Add(new DuckDBParameter("instrument", instrument.Value));
                command.Parameters.Add(new DuckDBParameter("start", start.UtcDateTime));
                command.Parameters.Add(new DuckDBParameter("end", end.UtcDateTime));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    page.Add(new MarketBar(
                        instrument,
                        BarResolution.Minute,
                        DateOnly.ParseExact(
                            reader.GetString(0),
                            "yyyyMMdd",
                            CultureInfo.InvariantCulture),
                        reader.IsDBNull(1) ? null : reader.GetString(1),
                        new DateTimeOffset(
                            DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc)),
                        new DateTimeOffset(
                            DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)),
                        reader.GetDecimal(4),
                        reader.GetDecimal(5),
                        reader.GetDecimal(6),
                        reader.GetDecimal(7),
                        reader.GetDecimal(8),
                        reader.GetDecimal(9),
                        reader.GetInt64(10),
                        reader.IsDBNull(11) ? null : reader.GetDecimal(11),
                        reader.IsDBNull(12) ? null : reader.GetDecimal(12),
                        reader.GetBoolean(13),
                        reader.GetBoolean(14),
                        reader.GetBoolean(15),
                        reader.GetInt32(16),
                        (DataQuality)reader.GetInt32(17),
                        reader.GetInt32(18)));
                }
            }
            finally
            {
                _gate.Release();
            }

            if (page.Count == 0)
            {
                yield break;
            }

            foreach (var bar in page)
            {
                yield return bar;
            }

            if (page.Count < ReadPageSize)
            {
                yield break;
            }

            offset += page.Count;
        }
    }

    public async ValueTask ReplaceMinuteBarsAsync(
        InstrumentId instrument,
        DateTimeOffset start,
        DateTimeOffset end,
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = _connection!.BeginTransaction();
            await using (var delete = _connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText =
                    """
                    DELETE FROM market_bars_1m
                    WHERE instrument_id = $instrument
                      AND start_time >= $start
                      AND start_time < $end;
                    """;
                delete.Parameters.Add(new DuckDBParameter("instrument", instrument.Value));
                delete.Parameters.Add(new DuckDBParameter("start", start.UtcDateTime));
                delete.Parameters.Add(new DuckDBParameter("end", end.UtcDateTime));
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var bar in bars.ToArray())
            {
                if (bar.Instrument != instrument ||
                    bar.Start < start ||
                    bar.Start >= end)
                {
                    throw new ArgumentException(
                        "替换 K 线必须属于请求的合约和范围。",
                        nameof(bars));
                }

                await InsertMinuteBarAsync(bar, transaction, cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask ReplaceDerivedBarsAsync(
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        ReadOnlyMemory<MarketBar> bars,
        CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using var transaction = _connection!.BeginTransaction();
            await using (var delete = _connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText =
                    """
                    DELETE FROM market_bars_derived
                    WHERE instrument_id = $instrument
                      AND resolution = $resolution
                      AND start_time >= $start
                      AND start_time < $end;
                    """;
                delete.Parameters.Add(new DuckDBParameter("instrument", instrument.Value));
                delete.Parameters.Add(new DuckDBParameter("resolution", resolution.ToString()));
                delete.Parameters.Add(new DuckDBParameter("start", start.UtcDateTime));
                delete.Parameters.Add(new DuckDBParameter("end", end.UtcDateTime));
                await delete.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var bar in bars.ToArray())
            {
                if (bar.Instrument != instrument ||
                    bar.Resolution != resolution ||
                    bar.Start < start ||
                    bar.Start >= end)
                {
                    throw new ArgumentException(
                        "派生 K 线必须匹配请求的合约、分辨率和范围。",
                        nameof(bars));
                }

                await InsertBarAsync(
                    "market_bars_derived",
                    bar,
                    transaction,
                    cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async IAsyncEnumerable<MarketBar> ReadDerivedBarsAsync(
        InstrumentId instrument,
        BarResolution resolution,
        DateTimeOffset start,
        DateTimeOffset end,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        var offset = 0;
        while (true)
        {
            var page = new List<MarketBar>();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await using var command = _connection!.CreateCommand();
                command.CommandText =
                    $"""
                    SELECT trading_day, session_id, start_time, end_time,
                           open, high, low, close, volume, quote_volume, trade_count,
                           open_interest, settlement_price, is_complete, is_regular_session,
                           has_gap, revision, quality, schema_version
                    FROM market_bars_derived
                    WHERE instrument_id = $instrument
                      AND resolution = $resolution
                      AND start_time >= $start
                      AND start_time < $end
                    ORDER BY start_time
                    LIMIT {ReadPageSize} OFFSET {offset};
                    """;
                command.Parameters.Add(new DuckDBParameter("instrument", instrument.Value));
                command.Parameters.Add(new DuckDBParameter("resolution", resolution.ToString()));
                command.Parameters.Add(new DuckDBParameter("start", start.UtcDateTime));
                command.Parameters.Add(new DuckDBParameter("end", end.UtcDateTime));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    page.Add(new MarketBar(
                        instrument,
                        resolution,
                        DateOnly.ParseExact(
                            reader.GetString(0),
                            "yyyyMMdd",
                            CultureInfo.InvariantCulture),
                        reader.IsDBNull(1) ? null : reader.GetString(1),
                        new DateTimeOffset(
                            DateTime.SpecifyKind(reader.GetDateTime(2), DateTimeKind.Utc)),
                        new DateTimeOffset(
                            DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc)),
                        reader.GetDecimal(4),
                        reader.GetDecimal(5),
                        reader.GetDecimal(6),
                        reader.GetDecimal(7),
                        reader.GetDecimal(8),
                        reader.GetDecimal(9),
                        reader.GetInt64(10),
                        reader.IsDBNull(11) ? null : reader.GetDecimal(11),
                        reader.IsDBNull(12) ? null : reader.GetDecimal(12),
                        reader.GetBoolean(13),
                        reader.GetBoolean(14),
                        reader.GetBoolean(15),
                        reader.GetInt32(16),
                        (DataQuality)reader.GetInt32(17),
                        reader.GetInt32(18)));
                }
            }
            finally
            {
                _gate.Release();
            }

            if (page.Count == 0)
            {
                yield break;
            }

            foreach (var bar in page)
            {
                yield return bar;
            }

            if (page.Count < ReadPageSize)
            {
                yield break;
            }

            offset += page.Count;
        }
    }

    public async ValueTask CheckpointAsync(CancellationToken cancellationToken)
    {
        await EnsureOpenAsync(cancellationToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await ExecuteNonQueryAsync("CHECKPOINT;", cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _gate.WaitAsync();
        try
        {
            if (_connection is not null)
            {
                await ExecuteNonQueryAsync("CHECKPOINT;");
                await _connection.CloseAsync();
                await _connection.DisposeAsync();
                _connection = null;
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async ValueTask EnsureOpenAsync(CancellationToken cancellationToken)
    {
        if (_connection is null)
        {
            await OpenAsync(cancellationToken);
        }
    }

    private static DateOnly? ReadDateOnly(DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal)
            ? null
            : DateOnly.ParseExact(
                reader.GetString(ordinal),
                "yyyyMMdd",
                CultureInfo.InvariantCulture);

    private static DateTimeOffset? ReadTimestamp(
        DbDataReader reader,
        int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        return new DateTimeOffset(
            DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc));
    }

    private async ValueTask ExecuteNonQueryAsync(
        string sql,
        CancellationToken cancellationToken = default)
    {
        await using var command = _connection!.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<long?> ReadCheckpointCoreAsync(
        CancellationToken cancellationToken)
    {
        await using var command = _connection!.CreateCommand();
        command.CommandText =
            """
            SELECT MAX(value)
            FROM (
                SELECT event_sequence AS value
                FROM market_checkpoints
                WHERE checkpoint_name = 'raw-events'
                UNION ALL
                SELECT MAX(event_sequence) AS value
                FROM market_raw_events
            );
            """;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is null or DBNull ? null : Convert.ToInt64(result);
    }

    private async ValueTask SaveCheckpointCoreAsync(
        long sequence,
        CancellationToken cancellationToken)
    {
        if (_lastCheckpointSequence.HasValue &&
            sequence <= _lastCheckpointSequence.Value)
        {
            return;
        }

        await using var command = _connection!.CreateCommand();
        command.CommandText =
            """
            INSERT OR REPLACE INTO market_checkpoints
                (checkpoint_name, event_sequence, updated_at)
            VALUES ('raw-events', $sequence, now());
            """;
        command.Parameters.Add(new DuckDBParameter("sequence", sequence));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask InsertMinuteBarAsync(
        MarketBar bar,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (bar.Resolution != BarResolution.Minute)
        {
            throw new ArgumentException(
                $"期望分钟 K 线，但收到 {bar.Resolution}。",
                nameof(bar));
        }

        await InsertBarAsync(
            "market_bars_1m",
            bar,
            transaction,
            cancellationToken);
    }

    private async ValueTask InsertBarAsync(
        string table,
        MarketBar bar,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = _connection!.CreateCommand();
        command.Transaction = transaction;
        var resolutionColumns = table == "market_bars_derived"
            ? "resolution, "
            : string.Empty;
        var resolutionValues = table == "market_bars_derived"
            ? "$resolution, "
            : string.Empty;
        var conflictColumns = table == "market_bars_derived"
            ? "instrument_id, resolution, start_time"
            : "instrument_id, start_time";
        command.CommandText =
            $"""
            INSERT INTO market_bars_1m (
                instrument_id, {resolutionColumns}trading_day, session_id, start_time, end_time,
                open, high, low, close, volume, quote_volume, trade_count,
                open_interest, settlement_price, is_complete, is_regular_session,
                has_gap, revision, quality, schema_version
            )
            VALUES (
                $instrument, {resolutionValues}$tradingDay, $session, $start, $end,
                $open, $high, $low, $close, $volume, $quoteVolume, $tradeCount,
                $openInterest, $settlement, $complete, $regular,
                $gap, $revision, $quality, $schemaVersion
            )
            ON CONFLICT ({conflictColumns}) DO UPDATE SET
                trading_day = EXCLUDED.trading_day,
                session_id = EXCLUDED.session_id,
                end_time = EXCLUDED.end_time,
                open = EXCLUDED.open,
                high = EXCLUDED.high,
                low = EXCLUDED.low,
                close = EXCLUDED.close,
                volume = EXCLUDED.volume,
                quote_volume = EXCLUDED.quote_volume,
                trade_count = EXCLUDED.trade_count,
                open_interest = EXCLUDED.open_interest,
                settlement_price = EXCLUDED.settlement_price,
                is_complete = EXCLUDED.is_complete,
                is_regular_session = EXCLUDED.is_regular_session,
                has_gap = EXCLUDED.has_gap,
                revision = EXCLUDED.revision,
                quality = EXCLUDED.quality,
                schema_version = EXCLUDED.schema_version;
            """;
        command.CommandText = command.CommandText.Replace(
            "market_bars_1m",
            table,
            StringComparison.Ordinal);
        command.Parameters.Add(new DuckDBParameter("instrument", bar.Instrument.Value));
        if (table == "market_bars_derived")
        {
            command.Parameters.Add(new DuckDBParameter(
                "resolution",
                bar.Resolution.ToString()));
        }
        command.Parameters.Add(new DuckDBParameter(
            "tradingDay",
            bar.TradingDay.ToString("yyyyMMdd", CultureInfo.InvariantCulture)));
        command.Parameters.Add(new DuckDBParameter(
            "session",
            (object?)bar.SessionId ?? DBNull.Value));
        command.Parameters.Add(new DuckDBParameter("start", bar.Start.UtcDateTime));
        command.Parameters.Add(new DuckDBParameter("end", bar.End.UtcDateTime));
        command.Parameters.Add(new DuckDBParameter("open", bar.Open));
        command.Parameters.Add(new DuckDBParameter("high", bar.High));
        command.Parameters.Add(new DuckDBParameter("low", bar.Low));
        command.Parameters.Add(new DuckDBParameter("close", bar.Close));
        command.Parameters.Add(new DuckDBParameter("volume", bar.Volume));
        command.Parameters.Add(new DuckDBParameter("quoteVolume", bar.QuoteVolume));
        command.Parameters.Add(new DuckDBParameter("tradeCount", bar.TradeCount));
        command.Parameters.Add(new DuckDBParameter(
            "openInterest",
            (object?)bar.OpenInterest ?? DBNull.Value));
        command.Parameters.Add(new DuckDBParameter(
            "settlement",
            (object?)bar.SettlementPrice ?? DBNull.Value));
        command.Parameters.Add(new DuckDBParameter("complete", bar.IsComplete));
        command.Parameters.Add(new DuckDBParameter("regular", bar.IsRegularSession));
        command.Parameters.Add(new DuckDBParameter("gap", bar.HasGap));
        command.Parameters.Add(new DuckDBParameter("revision", bar.Revision));
        command.Parameters.Add(new DuckDBParameter("quality", (int)bar.Quality));
        command.Parameters.Add(new DuckDBParameter("schemaVersion", bar.SchemaVersion));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record PersistedEnvelope(
        MarketEventHeader Header,
        TradeEvent? Trade,
        QuoteEvent? Quote,
        DepthEvent? Depth,
        InstrumentStateEvent? State)
    {
        public static PersistedEnvelope From(MarketDataEnvelope marketEvent) =>
            new(
                marketEvent.Header,
                marketEvent.Trade,
                marketEvent.Quote,
                marketEvent.Depth,
                marketEvent.State);

        public MarketDataEnvelope ToEnvelope() =>
            Header.Kind switch
            {
                MarketEventKind.Trade => new MarketDataEnvelope(
                    Header,
                    Trade ?? throw new JsonException("缺少 Trade 数据。")),
                MarketEventKind.Quote => new MarketDataEnvelope(
                    Header,
                    Quote ?? throw new JsonException("缺少 Quote 数据。")),
                MarketEventKind.Depth => new MarketDataEnvelope(
                    Header,
                    Depth ?? throw new JsonException("缺少 Depth 数据。")),
                MarketEventKind.InstrumentState => new MarketDataEnvelope(
                    Header,
                    State ?? throw new JsonException("缺少 InstrumentState 数据。")),
                _ => throw new JsonException($"不支持的事件类型：{Header.Kind}。")
            };
    }
}
