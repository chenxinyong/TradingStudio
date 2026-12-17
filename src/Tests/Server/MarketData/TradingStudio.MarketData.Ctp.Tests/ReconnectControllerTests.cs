using TradingStudio.MarketData.Abstractions;
using TradingStudio.MarketData.Core;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class ReconnectControllerTests
{
    [Test]
    public async Task ReconnectsAndRestoresSubscriptions()
    {
        var first = new FakeSession(failAfterConnect: true);
        var second = new FakeSession(failAfterConnect: false);
        var sessions = new Queue<IMarketDataSession>([first, second]);
        var states = new List<ConnectionStateChanged>();
        await using var controller = new ReconnectController(
            () => sessions.Dequeue(),
            new ExponentialBackoff(
                TimeSpan.FromMilliseconds(1),
                TimeSpan.FromMilliseconds(2),
                new Random(1)),
            states.Add);
        controller.AddSubscription("RB2701");

        await controller.StartAsync(CancellationToken.None);
        await first.Connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await second.Connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.StopAsync();

        Assert.Multiple(() =>
        {
            Assert.That(first.Subscriptions, Is.EquivalentTo(["RB2701"]));
            Assert.That(second.Subscriptions, Is.EquivalentTo(["RB2701"]));
            Assert.That(
                states.Count(state =>
                    state.State == SessionConnectionState.Connected),
                Is.EqualTo(2));
            Assert.That(states[^1].State, Is.EqualTo(SessionConnectionState.Stopped));
        });
    }

    [Test]
    public async Task AppliesRuntimeSubscriptionAddsAndRemoves()
    {
        var session = new FakeSession(failAfterConnect: false);
        await using var controller = new ReconnectController(
            () => session,
            new ExponentialBackoff(
                TimeSpan.FromMilliseconds(1),
                TimeSpan.FromMilliseconds(2),
                new Random(1)));
        controller.AddSubscription("RB2701");
        await controller.StartAsync(CancellationToken.None);
        await session.Connected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await controller.ApplySubscriptionsAsync(
            ["RB2701", "M2701"],
            CancellationToken.None);
        await controller.ApplySubscriptionsAsync(
            ["M2701"],
            CancellationToken.None);
        var activeCount = controller.ActiveSubscriptionCount;
        await controller.StopAsync();

        Assert.Multiple(() =>
        {
            Assert.That(
                session.Subscriptions,
                Is.EquivalentTo(["M2701"]));
            Assert.That(session.Unsubscribed, Is.EquivalentTo(["RB2701"]));
            Assert.That(activeCount, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task PartialSubscriptionFailureKeepsSessionConnected()
    {
        var session = new FakeSession(
            failAfterConnect: false,
            failedSubscriptions: ["M2701"]);
        var factoryCalls = 0;
        await using var controller = new ReconnectController(
            () =>
            {
                factoryCalls++;
                return session;
            },
            new ExponentialBackoff(
                TimeSpan.FromMilliseconds(1),
                TimeSpan.FromMilliseconds(2),
                new Random(1)));
        controller.AddSubscription("RB2701");
        controller.AddSubscription("M2701");

        await controller.StartAsync(CancellationToken.None);
        await session.Connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(
            () => controller.ActiveSubscriptionCount == 1,
            TimeSpan.FromSeconds(3));
        var activeCount = controller.ActiveSubscriptionCount;
        await controller.StopAsync();

        Assert.Multiple(() =>
        {
            Assert.That(factoryCalls, Is.EqualTo(1));
            Assert.That(session.Subscriptions, Is.EquivalentTo(["RB2701"]));
            Assert.That(activeCount, Is.EqualTo(1));
        });
    }

    [Test]
    public void ExponentialBackoffIsBounded()
    {
        var backoff = new ExponentialBackoff(
            TimeSpan.FromMilliseconds(10),
            TimeSpan.FromMilliseconds(100),
            new Random(1));

        var delay = backoff.GetDelay(20);

        Assert.That(delay, Is.LessThanOrEqualTo(TimeSpan.FromMilliseconds(120)));
        Assert.That(delay, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(80)));
    }

    [Test]
    public async Task StopDuringBackoffIsSuccessful()
    {
        var session = new FakeSession(failAfterConnect: true);
        await using var controller = new ReconnectController(
            () => session,
            new ExponentialBackoff(
                TimeSpan.FromMinutes(1),
                TimeSpan.FromMinutes(1),
                new Random(1)));
        await controller.StartAsync(CancellationToken.None);
        await session.Connected.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.DoesNotThrowAsync(controller.StopAsync);
    }

    [Test]
    public async Task ReconnectsAfterSessionDeliversEventAndEnds()
    {
        var first = new FakeSession(
            failAfterConnect: true,
            events: [CreateEvent()]);
        var second = new FakeSession(failAfterConnect: false);
        var sessions = new Queue<IMarketDataSession>([first, second]);
        var states = new List<ConnectionStateChanged>();
        await using var controller = new ReconnectController(
            () => sessions.Dequeue(),
            new ExponentialBackoff(
                TimeSpan.FromMilliseconds(1),
                TimeSpan.FromMilliseconds(2),
                new Random(1)),
            states.Add);
        controller.AddSubscription("RB2701");

        await controller.StartAsync(CancellationToken.None);
        await second.Connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.StopAsync();

        Assert.Multiple(() =>
        {
            Assert.That(
                states.Count(state =>
                    state.State == SessionConnectionState.Connected),
                Is.EqualTo(2));
            Assert.That(
                states.Any(state =>
                    state.State == SessionConnectionState.Reconnecting),
                Is.True);
            Assert.That(states[^1].State, Is.EqualTo(SessionConnectionState.Stopped));
        });
    }

    private static MarketDataEnvelope CreateEvent() =>
        new(
            new MarketEventHeader(
                new InstrumentId(1),
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow,
                1,
                MarketEventKind.Trade,
                "test",
                DataQuality.Complete),
            new TradeEvent(1m, 1, 1, 1m, TradeDirection.Unknown));

    private static async Task WaitUntilAsync(
        Func<bool> condition,
        TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!condition())
        {
            await Task.Delay(20, cts.Token);
        }
    }

    private sealed class FakeSession : IMarketDataSession
    {
        private readonly bool _failAfterConnect;
        private readonly IReadOnlyList<MarketDataEnvelope> _events;
        private readonly IReadOnlyCollection<string> _failedSubscriptions;
        private readonly CancellationTokenSource _read = new();

        public FakeSession(
            bool failAfterConnect,
            IReadOnlyList<MarketDataEnvelope>? events = null,
            IReadOnlyCollection<string>? failedSubscriptions = null)
        {
            _failAfterConnect = failAfterConnect;
            _events = events ?? [];
            _failedSubscriptions = failedSubscriptions ?? [];
        }

        public List<string> Subscriptions { get; } = [];

        public List<string> Unsubscribed { get; } = [];

        public TaskCompletionSource Connected { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask ConnectAsync(CancellationToken cancellationToken)
        {
            Connected.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public ValueTask SubscribeAsync(
            string instrumentId,
            CancellationToken cancellationToken)
        {
            if (!Subscriptions.Contains(
                instrumentId,
                StringComparer.OrdinalIgnoreCase))
            {
                Subscriptions.Add(instrumentId);
            }

            if (_failAfterConnect)
            {
                _read.Cancel();
            }

            return ValueTask.CompletedTask;
        }

        public async ValueTask<IReadOnlyList<string>> SubscribeManyWithResultAsync(
            IReadOnlyCollection<string> instrumentIds,
            CancellationToken cancellationToken)
        {
            var failed = new List<string>();
            foreach (var instrumentId in instrumentIds)
            {
                if (_failedSubscriptions.Contains(
                    instrumentId,
                    StringComparer.OrdinalIgnoreCase))
                {
                    failed.Add(instrumentId);
                    continue;
                }

                await SubscribeAsync(instrumentId, cancellationToken);
            }

            return failed;
        }

        public ValueTask UnsubscribeAsync(
            string instrumentId,
            CancellationToken cancellationToken)
        {
            Subscriptions.RemoveAll(id => string.Equals(
                id,
                instrumentId,
                StringComparison.OrdinalIgnoreCase));
            Unsubscribed.Add(instrumentId);
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<MarketDataEnvelope> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _read.Token);
            foreach (var marketEvent in _events)
            {
                yield return marketEvent;
            }

            if (_failAfterConnect)
            {
                await Task.CompletedTask;
                yield break;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, linked.Token);
            yield break;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
