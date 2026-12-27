using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Archive.Parquet;
using TradingStudio.MarketData.Consumer;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class HistoricalMarketDataApiTests
{
    private string _lakeRoot = null!;
    private string _calendarRoot = null!;
    private HistoricalApiFactory _factory = null!;
    private HttpClient _client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _lakeRoot = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Api.Tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_lakeRoot);
        await WriteSampleLakeAsync(_lakeRoot);
        _calendarRoot = Path.Combine(_lakeRoot, "calendars");
        Directory.CreateDirectory(_calendarRoot);
        await File.WriteAllTextAsync(
            Path.Combine(_calendarRoot, "2026.json"),
            """
            {
              "schemaVersion": 1,
              "year": 2026,
              "timezone": "Asia/Shanghai",
              "tradingDays": ["2026-06-30", "2026-07-01"],
              "nightSessionClosed": ["2026-07-01"],
              "sources": ["https://example.test/calendar"],
              "reviewedAt": "2026-06-01"
            }
            """);
        _factory = new HistoricalApiFactory(
            _lakeRoot,
            _calendarRoot,
            new FixedTimeProvider(
                new DateTimeOffset(2026, 7, 2, 2, 0, 0, TimeSpan.Zero)));
        _client = _factory.CreateClient();
    }

    [TearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
        if (Directory.Exists(_lakeRoot))
        {
            Directory.Delete(_lakeRoot, recursive: true);
        }
    }

    [Test]
    public async Task CapabilitiesListsSourcesAndLimits()
    {
        var capabilities = await _client.GetFromJsonAsync<CapabilitiesResponse>(
            "/api/v1/capabilities");

        Assert.That(capabilities, Is.Not.Null);
        Assert.That(capabilities!.SchemaVersion, Is.EqualTo(1));
        Assert.That(
            capabilities.Sources.Select(source => source.Name),
            Is.EquivalentTo(new[] { "jinshuyuan", "live" }));
        Assert.That(
            capabilities.Sources.Single(source => source.Name == "jinshuyuan").From,
            Is.EqualTo("2026-06-30"));
        Assert.That(
            capabilities.Sources.Single(source => source.Name == "jinshuyuan").To,
            Is.EqualTo("2026-07-01"));
        Assert.That(capabilities.Resolutions, Does.Contain("Minute"));
        Assert.That(capabilities.Limits.MaxTickPageSize, Is.EqualTo(5000));
    }

    [Test]
    public async Task InstrumentsAndTicksCursorPaginationWork()
    {
        var instruments = await _client.GetFromJsonAsync<MarketInstrumentV1Response[]>(
            "/api/v1/instruments?tradingDay=2026-06-30&source=jinshuyuan" +
            "&exchange=SHFE&product=AG&symbol=AG2702");

        Assert.That(instruments, Has.Length.EqualTo(1));
        Assert.That(instruments![0].InstrumentId, Is.EqualTo(1783237472));
        Assert.That(instruments[0].Symbol, Is.EqualTo("AG2702"));

        var firstPage = await _client.GetFromJsonAsync<MarketTickPageResponse>(
            "/api/v1/ticks?exchange=SHFE&symbol=AG2702&tradingDay=2026-06-30" +
            "&depth=5&limit=2");

        Assert.That(firstPage, Is.Not.Null);
        Assert.That(firstPage!.RequestedSource, Is.EqualTo("auto"));
        Assert.That(firstPage.ResolvedSource, Is.EqualTo("jinshuyuan"));
        Assert.That(firstPage.HasMore, Is.True);
        Assert.That(firstPage.NextCursor, Is.Not.Null);
        Assert.That(firstPage.Ticks, Has.Count.EqualTo(2));
        var firstTick = firstPage.Ticks[0];
        Assert.That(firstTick.Source, Is.EqualTo("jinshuyuan"));
        Assert.That(firstTick.Sequence, Is.EqualTo(1));
        Assert.That(firstTick.LastPrice, Is.EqualTo(14100m));
        Assert.That(firstTick.ExchangeTime.Offset, Is.EqualTo(TimeSpan.FromHours(8)));
        Assert.That(firstTick.ExchangeTime.ToString("yyyy-MM-dd HH:mm:ss"), Is.EqualTo("2026-06-29 21:00:00"));
        Assert.That(firstTick.Bids, Has.Count.EqualTo(5));
        Assert.That(firstTick.Bids[0].Price, Is.EqualTo(14095m));
        Assert.That(firstTick.Bids[0].Size, Is.EqualTo(7));
        Assert.That(firstTick.Asks[0].Price, Is.EqualTo(14101m));
        Assert.That(firstTick.Bids[4].Price, Is.EqualTo(0m));

        var secondPage = await _client.GetFromJsonAsync<MarketTickPageResponse>(
            "/api/v1/ticks?exchange=SHFE&symbol=AG2702&tradingDay=2026-06-30" +
            "&depth=5&limit=10&cursor=" + Uri.EscapeDataString(firstPage.NextCursor!));

        Assert.That(secondPage, Is.Not.Null);
        Assert.That(secondPage!.HasMore, Is.False);
        Assert.That(secondPage.NextCursor, Is.Null);
        Assert.That(secondPage.Ticks, Has.Count.EqualTo(1));
        Assert.That(secondPage.Ticks[0].Sequence, Is.EqualTo(3));
        Assert.That(secondPage.Ticks[0].LastPrice, Is.EqualTo(14120m));
    }

    [Test]
    public async Task ExcludeQualityFlagsFiltersTicksAndBars()
    {
        var filtered = await _client.GetFromJsonAsync<MarketTickPageResponse>(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30" +
            "&depth=5&limit=10&excludeQualityFlags=8");
        Assert.That(filtered, Is.Not.Null);
        Assert.That(
            filtered!.Ticks.Select(tick => tick.Sequence),
            Is.EqualTo(new long[] { 1, 3 }));
        Assert.That(filtered.Ticks.All(tick => (tick.QualityFlags & 8) == 0), Is.True);

        var all = await _client.GetFromJsonAsync<MarketTickPageResponse>(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30&depth=5&limit=10");
        Assert.That(all!.Ticks, Has.Count.EqualTo(3));

        var bars = await _client.GetFromJsonAsync<MarketBarV1ListResponse>(
            "/api/v1/bars?instrumentId=1783237472&tradingDay=2026-06-30" +
            "&resolution=Minute&excludeQualityFlags=8");
        Assert.That(bars, Is.Not.Null);
        Assert.That(bars!.Bars, Has.Count.EqualTo(2));
        Assert.That(bars.Bars[0].TradeCount, Is.EqualTo(1));
        Assert.That(bars.Bars[0].Volume, Is.EqualTo(0m));
        Assert.That(bars.Bars[1].Volume, Is.EqualTo(5m));

        await AssertProblemAsync(
            await _client.GetAsync(
                "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30&excludeQualityFlags=-1"),
            HttpStatusCode.BadRequest,
            "invalid_query");
        await AssertProblemAsync(
            await _client.GetAsync(
                "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30&excludeQualityFlags=524288"),
            HttpStatusCode.BadRequest,
            "invalid_query");
    }

    [Test]
    public async Task BarsAreDerivedFromTicksWithChinaOffset()
    {
        var response = await _client.GetFromJsonAsync<MarketBarV1ListResponse>(
            "/api/v1/bars?exchange=SHFE&symbol=AG2702&tradingDay=2026-06-30" +
            "&resolution=Minute&source=auto");

        Assert.That(response, Is.Not.Null);
        Assert.That(response!.Resolution, Is.EqualTo("Minute"));
        Assert.That(response.ResolvedSource, Is.EqualTo("jinshuyuan"));
        Assert.That(response.Bars, Has.Count.EqualTo(2));
        var first = response.Bars[0];
        Assert.That(first.Open, Is.EqualTo(14100m));
        Assert.That(first.High, Is.EqualTo(14110m));
        Assert.That(first.Low, Is.EqualTo(14100m));
        Assert.That(first.Close, Is.EqualTo(14110m));
        Assert.That(first.Volume, Is.EqualTo(2m));
        Assert.That(first.TradeCount, Is.EqualTo(2));
        Assert.That(first.Start.Offset, Is.EqualTo(TimeSpan.FromHours(8)));
        Assert.That(first.Start.ToString("HH:mm:ss"), Is.EqualTo("21:00:00"));
        var second = response.Bars[1];
        Assert.That(second.Open, Is.EqualTo(14120m));
        Assert.That(second.Close, Is.EqualTo(14120m));
        Assert.That(second.Volume, Is.EqualTo(3m));
    }

    [Test]
    public async Task CoverageSupportsCatalogAndInstrumentQueries()
    {
        var catalog = await _client.GetFromJsonAsync<CoverageResponse>(
            "/api/v1/coverage?from=2026-06-30&to=2026-07-01&source=jinshuyuan");

        Assert.That(catalog, Is.Not.Null);
        Assert.That(catalog!.Days, Has.Count.EqualTo(2));
        Assert.That(catalog.Days[0].TradingDay, Is.EqualTo("2026-06-30"));
        Assert.That(catalog.Days[0].TickCount, Is.EqualTo(3));
        Assert.That(catalog.Days[0].Exchanges, Is.EqualTo(new[] { "SHFE" }));
        Assert.That(catalog.Days[0].QualityFlags, Is.Null);

        var instrument = await _client.GetFromJsonAsync<CoverageResponse>(
            "/api/v1/coverage?exchange=SHFE&symbol=AG2702&from=2026-06-29&to=2026-07-02");

        Assert.That(instrument, Is.Not.Null);
        Assert.That(instrument!.InstrumentId, Is.EqualTo(1783237472));
        Assert.That(instrument.Days, Has.Count.EqualTo(2));
        Assert.That(instrument.Days[0].TickCount, Is.EqualTo(3));
        Assert.That(instrument.Days[0].QualityFlags, Is.EqualTo(8));
    }

    [Test]
    public async Task AutoSourceRoutesArchivedLiveDayToLive()
    {
        var page = await _client.GetFromJsonAsync<MarketTickPageResponse>(
            "/api/v1/ticks?exchange=SHFE&symbol=RB2701&tradingDay=2026-12-28" +
            "&depth=1&limit=10");

        Assert.That(page, Is.Not.Null);
        Assert.That(page!.ResolvedSource, Is.EqualTo("live"));
        Assert.That(page.Ticks, Has.Count.EqualTo(1));
        Assert.That(page.Ticks[0].Source, Is.EqualTo("live"));
        Assert.That(page.Ticks[0].Bids, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task CalendarReturnsTradingDaysAndNightClosures()
    {
        var calendar = await _client.GetFromJsonAsync<TradingCalendarResponse>(
            "/api/v1/calendar?from=2026-06-30&to=2026-07-01");

        Assert.That(calendar, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(calendar!.SchemaVersion, Is.EqualTo(1));
            Assert.That(calendar.Timezone, Is.EqualTo("Asia/Shanghai"));
            Assert.That(calendar.From, Is.EqualTo("2026-06-30"));
            Assert.That(calendar.To, Is.EqualTo("2026-07-01"));
            Assert.That(calendar.CoveredFrom, Is.EqualTo("2026-06-30"));
            Assert.That(calendar.CoveredTo, Is.EqualTo("2026-07-01"));
            Assert.That(
                calendar.TradingDays,
                Is.EqualTo(new[] { "2026-06-30", "2026-07-01" }));
            Assert.That(
                calendar.NightSessionClosed,
                Is.EqualTo(new[] { "2026-07-01" }));
            Assert.That(calendar.Sources, Does.Contain("https://example.test/calendar"));
            Assert.That(calendar.ReviewedAt, Is.EqualTo("2026-06-01"));
        });

        var outOfCoverage = await _client.GetAsync(
            "/api/v1/calendar?from=2027-01-01&to=2027-01-31");
        await AssertProblemAsync(outOfCoverage, HttpStatusCode.BadRequest, "invalid_query");
    }

    [Test]
    public async Task TodayQueryReturnsDataNotReady()
    {
        var ticks = await _client.GetAsync(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-07-02&source=auto");
        await AssertProblemAsync(ticks, HttpStatusCode.Conflict, "data_not_ready");

        var bars = await _client.GetAsync(
            "/api/v1/bars?instrumentId=1783237472&tradingDay=2026-07-02" +
            "&resolution=Minute&source=live");
        await AssertProblemAsync(bars, HttpStatusCode.Conflict, "data_not_ready");

        var explicitHistory = await _client.GetAsync(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-07-02&source=jinshuyuan");
        Assert.That(
            explicitHistory.StatusCode,
            Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task LatestTicksReturnsInMemorySnapshotWithDepth()
    {
        var consumer = new TestConsumer();
        consumer.Instruments.Add(new MarketInstrument(
            new InstrumentId(1783237472),
            "CN",
            "SHFE",
            "AG",
            "AG2702",
            SecurityType.Future,
            "CNY",
            new DateOnly(2026, 7, 15),
            null,
            null,
            DateTimeOffset.UtcNow));
        using var factory = new HistoricalApiFactory(
            _lakeRoot,
            _calendarRoot,
            new FixedTimeProvider(
                new DateTimeOffset(2026, 7, 2, 2, 0, 0, TimeSpan.Zero)),
            consumer);
        using var client = factory.CreateClient();
        var exchangeTime = new DateTimeOffset(
            2026,
            6,
            30,
            21,
            0,
            0,
            TimeSpan.FromHours(8));
        await consumer.PublishAsync(new MarketDataEnvelope(
                Header(exchangeTime, MarketEventKind.Quote),
                new QuoteEvent(14100m, 5, 14101m, 3)));
        await consumer.PublishAsync(new MarketDataEnvelope(
                Header(exchangeTime, MarketEventKind.Trade),
                new TradeEvent(14100m, 1, 100, 1_000_000m, TradeDirection.Unknown)));
        await consumer.PublishAsync(new MarketDataEnvelope(
                Header(exchangeTime, MarketEventKind.Depth),
                new DepthEvent(DepthSide.Bid, 2, 14099m, 7, DepthOperation.Upsert)));
        await consumer.PublishAsync(new MarketDataEnvelope(
                Header(exchangeTime, MarketEventKind.Depth),
                new DepthEvent(DepthSide.Ask, 5, 14105m, 9, DepthOperation.Upsert)));

        MarketLatestTicksResponse? latest = null;
        for (var attempt = 0; attempt < 60 && latest is null; attempt++)
        {
            var response = await client.GetAsync(
                "/api/v1/ticks/latest?instrumentIds=1783237472&depth=5");
            if (response.IsSuccessStatusCode)
            {
                latest = await response.Content.ReadFromJsonAsync<MarketLatestTicksResponse>();
            }
            else
            {
                Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
                await Task.Delay(50);
            }
        }

        Assert.That(latest, Is.Not.Null);
        Assert.That(latest!.Ticks, Has.Count.EqualTo(1));
        var tick = latest.Ticks[0];
        Assert.Multiple(() =>
        {
            Assert.That(latest.TradingDay, Is.EqualTo("2026-07-01"));
            Assert.That(tick.TradingDay, Is.EqualTo("2026-07-01"));
            Assert.That(tick.BusinessDate, Is.EqualTo("2026-06-30"));
            Assert.That(tick.Exchange, Is.EqualTo("SHFE"));
            Assert.That(tick.Product, Is.EqualTo("AG"));
            Assert.That(tick.Symbol, Is.EqualTo("AG2702"));
            Assert.That(tick.Source, Is.EqualTo("live"));
            Assert.That(tick.LastPrice, Is.EqualTo(14100m));
            Assert.That(tick.Volume, Is.EqualTo(100));
            Assert.That(tick.ExchangeTime.Offset, Is.EqualTo(TimeSpan.FromHours(8)));
            Assert.That(tick.Bids, Has.Count.EqualTo(5));
            Assert.That(tick.Asks, Has.Count.EqualTo(5));
            Assert.That(tick.Bids[0].Price, Is.EqualTo(14100m));
            Assert.That(tick.Bids[0].Size, Is.EqualTo(5));
            Assert.That(tick.Bids[1].Price, Is.EqualTo(14099m));
            Assert.That(tick.Bids[1].Size, Is.EqualTo(7));
            Assert.That(tick.Asks[4].Price, Is.EqualTo(14105m));
            Assert.That(tick.Asks[4].Size, Is.EqualTo(9));
        });

        var l1 = await client.GetFromJsonAsync<MarketLatestTicksResponse>(
            "/api/v1/ticks/latest?instrumentIds=1783237472&depth=1");
        Assert.That(l1, Is.Not.Null);
        Assert.That(l1!.Ticks[0].Bids, Has.Count.EqualTo(1));
        Assert.That(l1.Ticks[0].Asks, Has.Count.EqualTo(1));

        var noDepth = await client.GetFromJsonAsync<MarketLatestTicksResponse>(
            "/api/v1/ticks/latest?instrumentIds=1783237472&depth=0");
        Assert.That(noDepth!.Ticks[0].Bids, Is.Empty);

        await AssertProblemAsync(
            await client.GetAsync("/api/v1/ticks/latest?instrumentIds=999&depth=1"),
            HttpStatusCode.Conflict,
            "data_not_ready");
        await AssertProblemAsync(
            await client.GetAsync("/api/v1/ticks/latest?instrumentIds=1783237472&depth=3"),
            HttpStatusCode.BadRequest,
            "invalid_query");
        await AssertProblemAsync(
            await client.GetAsync("/api/v1/ticks/latest"),
            HttpStatusCode.BadRequest,
            "invalid_query");
    }

    [Test]
    public async Task InvalidQueriesReturnStableProblemCodes()
    {
        var invalidDepth = await _client.GetAsync(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30&depth=7");
        await AssertProblemAsync(invalidDepth, HttpStatusCode.BadRequest, "invalid_query");

        var oversized = await _client.GetAsync(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30&limit=5001");
        await AssertProblemAsync(
            oversized,
            HttpStatusCode.RequestEntityTooLarge,
            "page_size_exceeded");

        var missingInstrument = await _client.GetAsync(
            "/api/v1/ticks?exchange=SHFE&symbol=UNKNOWN&tradingDay=2026-06-30");
        await AssertProblemAsync(
            missingInstrument,
            HttpStatusCode.NotFound,
            "instrument_not_found");

        var invalidCursor = await _client.GetAsync(
            "/api/v1/ticks?instrumentId=1783237472&tradingDay=2026-06-30&cursor=bad");
        await AssertProblemAsync(invalidCursor, HttpStatusCode.BadRequest, "invalid_cursor");

        var rangeTooLarge = await _client.GetAsync(
            "/api/v1/ticks?instrumentId=1783237472" +
            "&from=2026-06-29T00:00:00%2B08:00&to=2026-07-02T00:00:00%2B08:00&depth=5");
        await AssertProblemAsync(rangeTooLarge, HttpStatusCode.BadRequest, "range_too_large");
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        string expectedCode)
    {
        Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(body, Does.Contain($"\"code\":\"{expectedCode}\""));
        Assert.That(
            response.Content.Headers.ContentType!.MediaType,
            Is.EqualTo("application/problem+json"));
    }

    private static async Task WriteSampleLakeAsync(string lakeRoot)
    {
        var store = new HistoricalTickParquetStore(lakeRoot);
        var agRows = new List<HistoricalTickRow>
        {
            Tick(
                1783237472,
                "SHFE",
                "AG",
                "AG2702",
                "ag2702",
                "jinshuyuan",
                "2026-06-30",
                "2026-06-29",
                new DateTime(2026, 6, 29, 13, 0, 0, DateTimeKind.Utc),
                1,
                14100m,
                10,
                1000m),
            Tick(
                1783237472,
                "SHFE",
                "AG",
                "AG2702",
                "ag2702",
                "jinshuyuan",
                "2026-06-30",
                "2026-06-29",
                new DateTime(2026, 6, 29, 13, 0, 30, DateTimeKind.Utc),
                2,
                14110m,
                12,
                1200m,
                8),
            Tick(
                1783237472,
                "SHFE",
                "AG",
                "AG2702",
                "ag2702",
                "jinshuyuan",
                "2026-06-30",
                "2026-06-29",
                new DateTime(2026, 6, 29, 13, 1, 0, DateTimeKind.Utc),
                3,
                14120m,
                15,
                1500m)
        };
        var agEntry = await store.WriteAsync(
            "jinshuyuan",
            "SHFE",
            new DateOnly(2026, 6, 30),
            agRows);
        await CoverageCatalogStore.UpsertAsync(lakeRoot, [agEntry]);

        var nextDayRows = new List<HistoricalTickRow>
        {
            Tick(
                1783237472,
                "SHFE",
                "AG",
                "AG2702",
                "ag2702",
                "jinshuyuan",
                "2026-07-01",
                "2026-06-30",
                new DateTime(2026, 6, 30, 13, 0, 0, DateTimeKind.Utc),
                1,
                14130m,
                16,
                1600m)
        };
        var nextDayEntry = await store.WriteAsync(
            "jinshuyuan",
            "SHFE",
            new DateOnly(2026, 7, 1),
            nextDayRows);
        await CoverageCatalogStore.UpsertAsync(lakeRoot, [nextDayEntry]);

        var liveRows = new List<HistoricalTickRow>
        {
            Tick(
                610283847,
                "SHFE",
                "RB",
                "RB2701",
                "RB2701",
                "live",
                "2026-12-28",
                "2026-12-25",
                new DateTime(2026, 12, 25, 13, 0, 0, DateTimeKind.Utc),
                1,
                3960m,
                100,
                100000m)
        };
        var liveEntry = await store.WriteAsync(
            "live",
            "SHFE",
            new DateOnly(2026, 12, 28),
            liveRows);
        await CoverageCatalogStore.UpsertAsync(lakeRoot, [liveEntry]);
    }

    private static HistoricalTickRow Tick(
        long instrumentId,
        string exchange,
        string product,
        string symbol,
        string sourceSymbol,
        string source,
        string tradingDay,
        string businessDate,
        DateTime exchangeTimeUtc,
        long sequence,
        decimal lastPrice,
        long volume,
        decimal turnover,
        int qualityFlags = 0) =>
        new()
        {
            InstrumentId = instrumentId,
            Exchange = exchange,
            Product = product,
            Symbol = symbol,
            SourceSymbol = sourceSymbol,
            Source = source,
            TradingDay = tradingDay,
            BusinessDate = businessDate,
            Sequence = sequence,
            ExchangeTimeUtc = exchangeTimeUtc,
            ReceiveTimeUtc = exchangeTimeUtc,
            LastPrice = lastPrice,
            Open = lastPrice,
            High = lastPrice,
            Low = lastPrice,
            PrevClose = lastPrice,
            PrevSettlement = lastPrice,
            Settlement = 0m,
            UpperLimit = lastPrice * 2m,
            LowerLimit = lastPrice / 2m,
            AveragePrice = lastPrice,
            Turnover = turnover,
            Volume = volume,
            OpenInterest = 100m,
            BidPrice1 = lastPrice - 5m,
            BidSize1 = 7,
            BidPrice2 = lastPrice - 6m,
            BidSize2 = 0,
            AskPrice1 = lastPrice + 1m,
            AskSize1 = 3,
            QualityFlags = qualityFlags,
            SchemaVersion = HistoricalTickParquetStore.CurrentSchemaVersion
        };

    private static MarketEventHeader Header(
        DateTimeOffset exchangeTime,
        MarketEventKind kind) =>
        new(
            new InstrumentId(1783237472),
            exchangeTime,
            exchangeTime.AddMilliseconds(10),
            1,
            kind,
            "live",
            DataQuality.Complete);

    private sealed class TestConsumer : IMarketDataConsumer
    {
        private readonly Channel<MarketDataEnvelope> _events =
            Channel.CreateUnbounded<MarketDataEnvelope>();

        public List<MarketInstrument> Instruments { get; } = [];

        public ValueTask PublishAsync(MarketDataEnvelope marketEvent) =>
            _events.Writer.WriteAsync(marketEvent);

        public ValueTask<MarketDataSchemaInfo> GetSchemaAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MarketDataSchemaInfo(
                1,
                1,
                Enum.GetNames<MarketEventKind>(),
                Enum.GetNames<BarResolution>(),
                ["json"]));

        public async IAsyncEnumerable<MarketDataEnvelope> StreamAsync(
            InstrumentId? instrument,
            MarketEventKind? kind,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await foreach (var marketEvent in _events.Reader.ReadAllAsync(
                cancellationToken))
            {
                yield return marketEvent;
            }
        }

        public ValueTask<IReadOnlyList<MarketBar>> GetBarsAsync(
            InstrumentId instrument,
            BarResolution resolution,
            DateTimeOffset start,
            DateTimeOffset end,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketBar>>([]);

        public ValueTask<IReadOnlyList<MarketInstrument>> GetInstrumentsAsync(
            string? exchange,
            string? product,
            string? symbol,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<MarketInstrument>>(
                Instruments
                    .Where(item =>
                        (exchange is null || item.Exchange.Equals(exchange, StringComparison.OrdinalIgnoreCase)) &&
                        (product is null || item.Product.Equals(product, StringComparison.OrdinalIgnoreCase)) &&
                        (symbol is null || item.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)))
                    .ToArray());
    }

    private sealed class HistoricalApiFactory(
        string lakeRoot,
        string calendarRoot,
        TimeProvider timeProvider,
        IMarketDataConsumer? consumer = null)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.ConfigureServices(services =>
            {
                if (consumer is not null)
                {
                    services.RemoveAll<IMarketDataConsumer>();
                    services.AddSingleton(consumer);
                }

                services.RemoveAll<TimeProvider>();
                services.AddSingleton(timeProvider);
                services.PostConfigure<HistoricalApiOptions>(options =>
                {
                    options.LakeRoot = lakeRoot;
                    options.CalendarPath = calendarRoot;
                    options.SourcePriority = ["jinshuyuan", "live"];
                });
            });
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
