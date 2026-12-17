using System.Globalization;
using TradingStudio.MarketData.Abstractions;

namespace TradingStudio.MarketData.Archive.Parquet;

/// <summary>
/// 将实时采集会话的 Raw 事件按 (instrument, sequence) 合并为统一的
/// 五档快照，写入数据湖 source=live 分区并更新覆盖率清单。
/// </summary>
public sealed class LiveTickArchiver
{
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    private readonly IInstrumentStore _instruments;
    private readonly IRawMarketDataStore _rawStore;
    private readonly HistoricalTickParquetStore _store;

    public LiveTickArchiver(
        IInstrumentStore instruments,
        IRawMarketDataStore rawStore,
        string lakeRoot)
    {
        _instruments = instruments ?? throw new ArgumentNullException(nameof(instruments));
        _rawStore = rawStore ?? throw new ArgumentNullException(nameof(rawStore));
        _store = new HistoricalTickParquetStore(lakeRoot);
    }

    public HistoricalTickParquetStore Store => _store;

    public async ValueTask<IReadOnlyList<CoverageEntry>> ArchiveAsync(
        DateOnly tradingDay,
        DateTimeOffset start,
        DateTimeOffset end,
        string source = "live",
        string? exchangeFilter = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        if (start >= end)
        {
            throw new ArgumentException("归档时间范围必须满足 start < end。");
        }

        var instruments = await _instruments.ReadInstrumentsAsync(
            exchangeFilter,
            product: null,
            symbol: null,
            cancellationToken);
        var byId = instruments.ToDictionary(item => item.Id);
        var entries = new List<CoverageEntry>();
        foreach (var exchangeGroup in instruments
            .GroupBy(item => item.Exchange, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var rows = new List<HistoricalTickRow>();
            foreach (var instrument in exchangeGroup
                .OrderBy(item => item.Id.Value))
            {
                SnapshotAccumulator? current = null;
                await foreach (var record in _rawStore.ReplayAsync(
                    instrument.Id,
                    start,
                    end,
                    cancellationToken))
                {
                    var header = record.Event.Header;
                    if (!byId.TryGetValue(header.Instrument, out var metadata))
                    {
                        throw new InvalidOperationException(
                            $"缺少合约元数据：{header.Instrument.Value}。");
                    }

                    // ReplayAsync 已按 exchange_time, sequence, kind 排序；
                    // 同一快照的 Trade/Quote/Depth/State 共享 sequence。
                    if (current is null || current.Sequence != header.Sequence)
                    {
                        if (current is not null)
                        {
                            rows.Add(current.ToRow(
                                metadata,
                                tradingDay,
                                source));
                        }

                        current = new SnapshotAccumulator(
                            header.Sequence,
                            header.ExchangeTime,
                            header.ReceiveTime);
                    }

                    current.Apply(record.Event);
                }

                if (current is not null)
                {
                    rows.Add(current.ToRow(instrument, tradingDay, source));
                    current = null;
                }
            }

            if (rows.Count == 0)
            {
                continue;
            }

            entries.Add(await _store.WriteAsync(
                source,
                exchangeGroup.Key,
                tradingDay,
                rows,
                cancellationToken));
        }

        if (entries.Count > 0)
        {
            await CoverageCatalogStore.UpsertAsync(
                _store.Root,
                entries,
                cancellationToken);
        }

        return entries;
    }

    private sealed class SnapshotAccumulator
    {
        private readonly decimal?[] _bidPrices = new decimal?[5];
        private readonly long?[] _bidSizes = new long?[5];
        private readonly decimal?[] _askPrices = new decimal?[5];
        private readonly long?[] _askSizes = new long?[5];
        private decimal? _lastPrice;
        private decimal? _turnover;
        private decimal? _openInterest;
        private decimal? _prevSettlement;
        private decimal? _upperLimit;
        private decimal? _lowerLimit;
        private long? _volume;
        private int _qualityFlags;

        public SnapshotAccumulator(
            long sequence,
            DateTimeOffset exchangeTime,
            DateTimeOffset receiveTime)
        {
            Sequence = sequence;
            ExchangeTime = exchangeTime;
            ReceiveTime = receiveTime;
        }

        public long Sequence { get; }

        public DateTimeOffset ExchangeTime { get; }

        public DateTimeOffset ReceiveTime { get; }

        public void Apply(in MarketDataEnvelope marketEvent)
        {
            if (marketEvent.Header.Quality != DataQuality.Complete)
            {
                _qualityFlags |= (int)marketEvent.Header.Quality;
            }

            if (marketEvent.Trade is { } trade)
            {
                _lastPrice = trade.Price;
                _volume = trade.CumulativeVolume;
                _turnover = trade.CumulativeTurnover;
            }

            if (marketEvent.Quote is { } quote)
            {
                _bidPrices[0] = quote.BidPrice;
                _bidSizes[0] = quote.BidSize;
                _askPrices[0] = quote.AskPrice;
                _askSizes[0] = quote.AskSize;
            }

            if (marketEvent.Depth is { } depth)
            {
                var index = depth.Level - 1;
                if (index is >= 0 and < 5)
                {
                    var prices = depth.Side == DepthSide.Bid
                        ? _bidPrices
                        : _askPrices;
                    var sizes = depth.Side == DepthSide.Bid
                        ? _bidSizes
                        : _askSizes;
                    if (depth.Operation == DepthOperation.Delete)
                    {
                        prices[index] = null;
                        sizes[index] = null;
                    }
                    else
                    {
                        prices[index] = depth.Price;
                        sizes[index] = depth.Size;
                    }
                }
            }

            if (marketEvent.State is { } state)
            {
                _openInterest = state.OpenInterest;
                _prevSettlement = state.PreviousSettlement;
                _upperLimit = state.UpperLimit;
                _lowerLimit = state.LowerLimit;
            }
        }

        public HistoricalTickRow ToRow(
            MarketInstrument metadata,
            DateOnly tradingDay,
            string source)
        {
            var businessDate = ExchangeTime
                .ToOffset(ChinaOffset)
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return new HistoricalTickRow
            {
                InstrumentId = metadata.Id.Value,
                TradingDay = tradingDay.ToString(
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture),
                BusinessDate = businessDate,
                Exchange = metadata.Exchange.ToUpperInvariant(),
                Product = metadata.Product.ToUpperInvariant(),
                Symbol = metadata.Symbol.ToUpperInvariant(),
                SourceSymbol = metadata.Symbol,
                Source = source,
                Sequence = Sequence,
                ExchangeTimeUtc = ExchangeTime.UtcDateTime,
                ReceiveTimeUtc = ReceiveTime.UtcDateTime,
                LastPrice = _lastPrice,
                PrevSettlement = _prevSettlement,
                UpperLimit = _upperLimit,
                LowerLimit = _lowerLimit,
                Turnover = _turnover,
                Volume = _volume,
                OpenInterest = _openInterest,
                BidPrice1 = _bidPrices[0],
                BidSize1 = _bidSizes[0],
                BidPrice2 = _bidPrices[1],
                BidSize2 = _bidSizes[1],
                BidPrice3 = _bidPrices[2],
                BidSize3 = _bidSizes[2],
                BidPrice4 = _bidPrices[3],
                BidSize4 = _bidSizes[3],
                BidPrice5 = _bidPrices[4],
                BidSize5 = _bidSizes[4],
                AskPrice1 = _askPrices[0],
                AskSize1 = _askSizes[0],
                AskPrice2 = _askPrices[1],
                AskSize2 = _askSizes[1],
                AskPrice3 = _askPrices[2],
                AskSize3 = _askSizes[2],
                AskPrice4 = _askPrices[3],
                AskSize4 = _askSizes[3],
                AskPrice5 = _askPrices[4],
                AskSize5 = _askSizes[4],
                QualityFlags = _qualityFlags,
                SchemaVersion = HistoricalTickParquetStore.CurrentSchemaVersion
            };
        }
    }
}
