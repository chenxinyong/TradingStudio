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
    public async Task FailedBatchIsReturnedAndLaterBatchesContinue()
    {
        var executed = new List<int>();
        var batches = new[]
        {
            new[] { 1 },
            new[] { 2 },
            new[] { 3 }
        };

        var failed = await SubscriptionBatchExecutor.ExecuteWithResultAsync(
            batches,
            (batch, _) =>
            {
                executed.Add(batch[0]);
                if (batch[0] == 2)
                {
                    throw new InvalidOperationException("batch failed");
                }

                return Task.CompletedTask;
            },
            TimeSpan.FromMilliseconds(100),
            CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(executed, Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(failed, Is.EqualTo(new[] { 2 }));
        });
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
