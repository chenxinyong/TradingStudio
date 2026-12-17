namespace TradingStudio.MarketData.Adapters.Ctp;

internal static class SubscriptionBatchExecutor
{
    public static async Task ExecuteAsync<T>(
        IEnumerable<T[]> batches,
        Func<T[], CancellationToken, Task> execute,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        TimeSpan? batchDelay = null)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(execute);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                "订阅超时时间必须大于 0。");
        }

        var delay = batchDelay ?? TimeSpan.Zero;
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(batchDelay),
                "订阅批次间隔不能为负数。");
        }

        var batchList = batches as IReadOnlyList<T[]> ?? batches.ToArray();
        for (var index = 0; index < batchList.Count; index++)
        {
            var batch = batchList[index];
            // 每批单独计时，避免一个慢批次耗尽所有批次的等待时间。
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutCts.Token);
            await execute(batch, linked.Token).WaitAsync(linked.Token);
            if (index < batchList.Count - 1 && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }
        }
    }

    /// <summary>
    /// 每批独立执行和计时；单批超时或失败时记录该批合约并继续后续批次，
    /// 由调用方决定局部重试，不再直接销毁整个会话。
    /// </summary>
    public static async Task<IReadOnlyList<T>> ExecuteWithResultAsync<T>(
        IEnumerable<T[]> batches,
        Func<T[], CancellationToken, Task> execute,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        TimeSpan? batchDelay = null)
    {
        ArgumentNullException.ThrowIfNull(batches);
        ArgumentNullException.ThrowIfNull(execute);
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                "订阅超时时间必须大于 0。");
        }

        var delay = batchDelay ?? TimeSpan.Zero;
        if (delay < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(batchDelay),
                "订阅批次间隔不能为负数。");
        }

        var failed = new List<T>();
        var batchList = batches as IReadOnlyList<T[]> ?? batches.ToArray();
        for (var index = 0; index < batchList.Count; index++)
        {
            var batch = batchList[index];
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutCts.Token);
            try
            {
                await execute(batch, linked.Token).WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (
                !cancellationToken.IsCancellationRequested)
            {
                failed.AddRange(batch);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException ||
                !cancellationToken.IsCancellationRequested)
            {
                failed.AddRange(batch);
            }

            if (index < batchList.Count - 1 && delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, cancellationToken);
            }
        }

        return failed;
    }
}
