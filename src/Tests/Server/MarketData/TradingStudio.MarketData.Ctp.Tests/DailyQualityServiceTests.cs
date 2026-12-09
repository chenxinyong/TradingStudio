using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Core;
using TradingStudio.MarketData.Worker;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class DailyQualityServiceTests
{
    [Test]
    public async Task WritesCoverageReportAndMarksMissingMinutes()
    {
        var tradingDay = new DateOnly(2026, 12, 4);
        var plan = BuildPlan();
        var item = plan[0];
        var calendar = new SessionCalendar(
            item.Definition.TradingSessions,
            ChinaFuturesSessions.TimeZone);
        Assert.That(
            calendar.TryGetTradingDayRange(
                tradingDay,
                out var start,
                out _),
            Is.True);
        var store = new FakeStore(
        [
            new MarketBar(
                item.Definition.Id,
                BarResolution.Minute,
                tradingDay,
                "day",
                start,
                start.AddMinutes(1),
                1m,
                1m,
                1m,
                1m,
                1m,
                0m,
                1,
                null,
                null,
                true,
                true,
                false,
                0,
                DataQuality.Complete,
                1)
        ]);
        var output = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.MarketData.Quality.Tests",
            Guid.NewGuid().ToString("N"));
        var service = new DailyQualityService(
            store,
            NullLogger.Instance,
            output);

        var report = await service.BuildAsync(
            tradingDay,
            plan,
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(report.Instruments, Is.EqualTo(1));
            Assert.That(report.ExpectedMinutes, Is.GreaterThan(0));
            Assert.That(report.BarCount, Is.EqualTo(1));
            Assert.That(report.Coverage, Is.GreaterThan(0));
            Assert.That(report.Coverage, Is.LessThan(1));
            Assert.That(report.Details[0].Status, Is.EqualTo("Partial"));
            Assert.That(
                File.Exists(Path.Combine(output, "20261204.json")),
                Is.True);
        });
        Directory.Delete(output, recursive: true);
    }

    private static IReadOnlyList<SubscriptionPlanItem> BuildPlan()
    {
        var catalog = new InstrumentCatalog();
        return new WorkerSubscriptionPlanner(catalog).BuildUniverse(
        [
            new CtpInstrument(
                "rb2701",
                "SHFE",
                true,
                "Futures",
                1m,
                10,
                new DateOnly(2027, 1, 15))
        ], 1);
    }

    private sealed class FakeStore(
        IReadOnlyList<MarketBar> bars) : IMinuteBarStore
    {
        public ValueTask UpsertMinuteBarsAsync(
            ReadOnlyMemory<MarketBar> barsToWrite,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask ReplaceMinuteBarsAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            ReadOnlyMemory<MarketBar> barsToWrite,
            CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public async IAsyncEnumerable<MarketBar> ReadMinuteBarsAsync(
            InstrumentId instrument,
            DateTimeOffset start,
            DateTimeOffset end,
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            foreach (var bar in bars)
            {
                if (bar.Instrument == instrument &&
                    bar.Start >= start &&
                    bar.Start < end)
                {
                    yield return bar;
                }
            }

            await Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
