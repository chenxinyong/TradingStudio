using System.Diagnostics.Metrics;
using TradingStudio.MarketData.Observability;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class MarketDataMetricsTests
{
    [Test]
    public void ReportsPipelineAndSessionGauges()
    {
        var measurements = new Dictionary<string, double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == MarketDataMetrics.MeterName)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>(
            (instrument, value, _, _) =>
                measurements[instrument.Name] = value);
        listener.SetMeasurementEventCallback<long>(
            (instrument, value, _, _) =>
                measurements[instrument.Name] = value);
        listener.SetMeasurementEventCallback<double>(
            (instrument, value, _, _) =>
                measurements[instrument.Name] = value);
        listener.Start();
        using var metrics = new MarketDataMetrics();
        metrics.UpdateConfiguration(1000, 100);
        metrics.UpdatePipeline(
            rawQueueDepth: 10,
            barQueueDepth: 5,
            lastTick: null,
            healthy: true,
            checkpoint: 42,
            inSession: true,
            shardsExpected: 2,
            shardsConnected: 1);
        metrics.UpdateUniverse(
            desired: 100,
            active: 98,
            receiving: 95,
            stale: 3,
            missing: 2,
            maxEventLagSeconds: 1.5);
        metrics.UpdateQuality(0.995);
        metrics.UpdateCtpQueue(3, 7);
        metrics.UpdateWriterPeaks(11, 4);
        metrics.UpdateArchivePeakWorkingSet(1234);
        metrics.UpdateCommitTimes(
            new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero),
            null);
        metrics.UpdateReorderDepth(0);

        listener.RecordObservableInstruments();

        Assert.Multiple(() =>
        {
            Assert.That(
                measurements["marketdata.raw.queue.depth"],
                Is.EqualTo(10));
            Assert.That(
                measurements["marketdata.bars.queue.depth"],
                Is.EqualTo(5));
            Assert.That(
                measurements["marketdata.last_tick.age"],
                Is.EqualTo(-1));
            Assert.That(
                measurements["marketdata.worker.healthy"],
                Is.EqualTo(1));
            Assert.That(
                measurements["marketdata.checkpoint"],
                Is.EqualTo(42));
            Assert.That(
                measurements["marketdata.in_session"],
                Is.EqualTo(1));
            Assert.That(
                measurements["marketdata.raw.queue.capacity"],
                Is.EqualTo(1000));
            Assert.That(
                measurements["marketdata.bars.queue.capacity"],
                Is.EqualTo(100));
            Assert.That(
                measurements["marketdata.shards.expected"],
                Is.EqualTo(2));
            Assert.That(
                measurements["marketdata.shards.connected"],
                Is.EqualTo(1));
            Assert.That(
                measurements["marketdata.subscriptions.desired"],
                Is.EqualTo(100));
            Assert.That(
                measurements["marketdata.subscriptions.active"],
                Is.EqualTo(98));
            Assert.That(
                measurements["marketdata.instruments.receiving"],
                Is.EqualTo(95));
            Assert.That(
                measurements["marketdata.instruments.stale"],
                Is.EqualTo(3));
            Assert.That(
                measurements["marketdata.instruments.missing"],
                Is.EqualTo(2));
            Assert.That(
                measurements["marketdata.event.lag"],
                Is.EqualTo(1.5));
            Assert.That(
                measurements["marketdata.bar.coverage"],
                Is.EqualTo(0.995));
            Assert.That(
                measurements["marketdata.ctp.queue.depth"],
                Is.EqualTo(3));
            Assert.That(
                measurements["marketdata.ctp.queue.peak"],
                Is.EqualTo(7));
            Assert.That(
                measurements["marketdata.raw.queue.peak"],
                Is.EqualTo(11));
            Assert.That(
                measurements["marketdata.bars.queue.peak"],
                Is.EqualTo(4));
            Assert.That(
                measurements["marketdata.archive.peak_working_set.bytes"],
                Is.EqualTo(1234));
            Assert.That(
                measurements["marketdata.raw.last_commit.timestamp_seconds"],
                Is.EqualTo(new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero)
                    .ToUnixTimeSeconds()));
            Assert.That(
                measurements["marketdata.bars.last_commit.timestamp_seconds"],
                Is.EqualTo(0));
            Assert.That(
                measurements["marketdata.raw.reorder.depth"],
                Is.EqualTo(0));
        });
    }
}
