using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Persistence.DuckDB;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Storage;
using SimNowSmoke;

internal static class Program
{
    private static async Task<int> Main()
    {
        try
        {
            var settings = SimNowSettingsSource.Load(Environment.GetCommandLineArgs().Skip(1).ToArray());
            settings.Validate();

            var flowRoot = Path.Combine(
                Path.GetTempPath(),
                "TradingStudio.MarketData.SimNowSmoke",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(flowRoot);

            using var md = new CtpMdShardSet(
                settings,
                Path.Combine(flowRoot, "md"),
                shardCount: 1);
            using var td = new FtdcTdSession(settings, Path.Combine(flowRoot, "td"));

            Console.WriteLine($"MD API: {CTP.FtdcMdAdapter.GetApiVersion()}");
            Console.WriteLine($"TD API: {CTP.FtdcTdAdapter.GetApiVersion()}");

            using var loginTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var mdLoginTask = md.ConnectAsync(loginTimeout.Token).AsTask();
            var tdLoginTask = td.ConnectAsync(loginTimeout.Token).AsTask();
            await Task.WhenAll(mdLoginTask, tdLoginTask);

            var mdLogin = (await mdLoginTask)[0];
            var tdLogin = await tdLoginTask;
            Console.WriteLine(
                $"MD login: OK (tradingDay={mdLogin.TradingDay}, front={mdLogin.FrontId}, session={mdLogin.SessionId})");
            Console.WriteLine(
                $"TD login: OK (tradingDay={tdLogin.TradingDay}, settlementConfirmed={tdLogin.SettlementConfirmed})");

            var instruments = await QueryRepresentativeFuturesAsync(td);
            var catalog = new InstrumentCatalog();
            var mapper = new CtpSymbolMapper(catalog);
            foreach (var instrument in instruments)
            {
                mapper.Map(instrument);
            }

            var exchanges = instruments
                .GroupBy(instrument => instrument.ExchangeId, StringComparer.OrdinalIgnoreCase)
                .Select(group => $"{group.Key}={group.Count()}")
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            Console.WriteLine(
                $"Instrument query: OK (futures={instruments.Count}, catalog={catalog.Count}, " +
                $"{string.Join(", ", exchanges)})");

            var representative = SelectRepresentativeInstrument(instruments);
            if (representative is null)
            {
                Console.Error.WriteLine("No active futures contract was returned.");
                return 1;
            }

            using var subscriptionTimeout =
                new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var representativeDefinition = mapper.Map(representative);
            var normalizer = new CtpMarketEventNormalizer(catalog);
            using var pipeline = new CtpEventPipeline(normalizer);
            using var observerOne = pipeline.Subscribe();
            using var observerTwo = pipeline.Subscribe();
            using var persistenceSubscription = pipeline.Subscribe();
            var databasePath = Path.Combine(flowRoot, "simnow-raw.duckdb");
            await using var rawStore = new DuckDbRawMarketDataStore(
                databasePath,
                sourceAdapterVersion: "FtdcNet.CTP 1.5.0");
            var rawWriter = new RawMarketDataWriter(
                rawStore,
                "FtdcNet.CTP 1.5.0");
            await md.SubscribeForAcknowledgmentAsync(
                representative.InstrumentId,
                subscriptionTimeout.Token);
            Console.WriteLine(
                $"MD subscription confirmed: {representative.InstrumentId} " +
                $"(received={md.GetMetrics().Received})");
            var pump = pipeline.ConsumeAsync(
                md.GetShard(representative.InstrumentId),
                subscriptionTimeout.Token);
            TradingStudio.MarketData.Abstractions.MarketDataEnvelope envelopeOne;
            TradingStudio.MarketData.Abstractions.MarketDataEnvelope envelopeTwo;
            try
            {
                var consumers = Task.WhenAll(
                    observerOne.Reader.ReadAsync(subscriptionTimeout.Token).AsTask(),
                    observerTwo.Reader.ReadAsync(subscriptionTimeout.Token).AsTask());
                var firstCompleted = await Task.WhenAny(consumers, pump);
                if (firstCompleted == pump)
                {
                    await pump;
                    throw new InvalidOperationException(
                        "The market-data event pump completed before publishing an event.");
                }

                var envelopes = await consumers;
                envelopeOne = envelopes[0];
                envelopeTwo = envelopes[1];
            }
            catch (OperationCanceledException exception)
            {
                var timeoutMetrics =
                    md.GetMetrics(normalizer.Normalized, normalizer.Rejected);
                throw new TimeoutException(
                    $"Event normalization timed out: received={timeoutMetrics.Received}, " +
                    $"queued={timeoutMetrics.Queued}, normalized={timeoutMetrics.Normalized}, " +
                    $"rejected={timeoutMetrics.Rejected}, lastError={pipeline.LastError ?? "<none>"}",
                    exception);
            }

            if (envelopeOne != envelopeTwo)
            {
                throw new InvalidOperationException(
                    "Market event consumers received different first envelopes.");
            }

            var persistedEvents = 0;
            for (var index = 0; index < 3; index++)
            {
                var persistedEvent =
                    await persistenceSubscription.Reader.ReadAsync(
                        subscriptionTimeout.Token);
                if (!rawWriter.TryWrite(persistedEvent))
                {
                    throw new InvalidOperationException(
                        "The raw writer rejected an event during the smoke run.");
                }

                persistedEvents++;
            }

            Console.WriteLine(
                $"MD subscription: OK ({representative.InstrumentId} -> " +
                $"{representativeDefinition.Key.Symbol}, events={pipeline.EventsWritten}, " +
                $"rejected={normalizer.Rejected}, dropped={pipeline.Dropped})");
            subscriptionTimeout.Cancel();
            try
            {
                await pump;
            }
            catch (OperationCanceledException)
            {
                // The smoke test stops the observation pump after the first broadcast.
            }

            var metrics = md.GetMetrics(normalizer.Normalized, normalizer.Rejected);
            await rawWriter.DisposeAsync();
            await using var replayStore = new DuckDbRawMarketDataStore(databasePath);
            var replayed = 0;
            await foreach (var record in replayStore.ReplayAsync(
                representativeDefinition.Id,
                DateTimeOffset.MinValue,
                DateTimeOffset.MaxValue,
                CancellationToken.None))
            {
                if (record.SourceAdapterVersion != "FtdcNet.CTP 1.5.0")
                {
                    throw new InvalidOperationException(
                        "Persisted source adapter version did not match.");
                }

                replayed++;
            }

            if (replayed != persistedEvents)
            {
                throw new InvalidOperationException(
                    $"Replay count {replayed} did not match persisted {persistedEvents}.");
            }

            if (metrics.Dropped != 0 ||
                pipeline.Dropped != 0 ||
                rawWriter.GetMetrics().Dropped != 0)
            {
                throw new InvalidOperationException(
                    $"Queue drops detected: snapshot={metrics.Dropped}, " +
                    $"event={pipeline.Dropped}, raw={rawWriter.GetMetrics().Dropped}.");
            }

            Console.WriteLine(
                $"Raw persistence: OK (persisted={persistedEvents}, replayed={replayed}, " +
                $"dropped={rawWriter.GetMetrics().Dropped})");
            return 0;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("SimNow smoke test timed out.");
            return 1;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"SimNow smoke test failed: {exception.Message}");
            return 1;
        }
    }

    private static CtpInstrument? SelectRepresentativeInstrument(
        IReadOnlyList<CtpInstrument> instruments)
    {
        string[] preferredProducts = ["rb", "cu", "au", "m"];
        return preferredProducts
            .Select(product => instruments.FirstOrDefault(instrument =>
                instrument.IsTrading &&
                instrument.InstrumentId.StartsWith(
                    product,
                    StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(instrument => instrument is not null)
            ?? instruments.FirstOrDefault(instrument => instrument.IsTrading);
    }

    private static async Task<IReadOnlyList<CtpInstrument>> QueryRepresentativeFuturesAsync(
        FtdcTdSession session)
    {
        (string Exchange, string Instrument)[] candidates =
        [
            ("SHFE", "rb2612"),
            ("SHFE", "rb2701"),
            ("SHFE", "au2702"),
            ("DCE", "m2701")
        ];
        foreach (var candidate in candidates)
        {
            try
            {
                using var timeout =
                    new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var result = await session.QueryFuturesAsync(
                    timeout.Token,
                    candidate.Instrument,
                    candidate.Exchange);
                if (result.Count > 0)
                {
                    return result;
                }
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine(
                    $"Instrument query for {candidate.Instrument} timed out; trying next.");
            }
        }

        throw new TimeoutException(
            "No representative instrument query completed.");
    }
}
