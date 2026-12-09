using TradingStudio.MarketData.Adapters.Ctp;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class SubscriptionBatchExecutorTests
{
    [Test]
    public async Task TimeoutAppliesToEachBatchIndividually()
    {
        var executed = new List<int>();
        var batches = new[]
        {
            new[] { 1 },
            new[] { 2 }
        };

        await SubscriptionBatchExecutor.ExecuteAsync(
            batches,
            async (batch, cancellationToken) =>
            {
                executed.Add(batch[0]);
                await Task.Delay(40, cancellationToken);
            },
            TimeSpan.FromMilliseconds(60),
            CancellationToken.None);

        Assert.That(executed, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void SlowBatchTimesOut()
    {
        var batches = new[] { new[] { 1 } };

        Assert.ThrowsAsync<TaskCanceledException>(
            () => SubscriptionBatchExecutor.ExecuteAsync(
                batches,
                async (_, cancellationToken) =>
                    await Task.Delay(500, cancellationToken),
                TimeSpan.FromMilliseconds(30),
                CancellationToken.None));
    }

    [Test]
    public void TimeoutStopsRemainingBatches()
    {
        var executed = new List<int>();
        var batches = new[]
        {
            new[] { 1 },
            new[] { 2 }
        };

        Assert.ThrowsAsync<TaskCanceledException>(
            () => SubscriptionBatchExecutor.ExecuteAsync(
                batches,
                async (batch, cancellationToken) =>
                {
                    executed.Add(batch[0]);
                    await Task.Delay(500, cancellationToken);
                },
                TimeSpan.FromMilliseconds(30),
                CancellationToken.None));

        Assert.That(executed, Is.EqualTo(new[] { 1 }));
    }

    [Test]
    public void RejectsNonPositiveTimeout()
    {
        Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => SubscriptionBatchExecutor.ExecuteAsync(
                new[] { new[] { 1 } },
                (_, _) => Task.CompletedTask,
                TimeSpan.Zero,
                CancellationToken.None));
    }
}
