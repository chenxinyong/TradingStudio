using TradingStudio.MarketData.Adapters.Ctp;
using Microsoft.Extensions.Logging;

namespace TradingStudio.MarketData.Worker;

/// <summary>
/// 按交易所查询全部期货合约，并过滤出当前可交易、未到期的合约。
/// CTP 查询有流控，交易所之间至少间隔 1 秒。
/// </summary>
public sealed class UniverseDiscoveryService
{
    private static readonly TimeSpan ExchangeQueryTimeout =
        TimeSpan.FromMinutes(2);

    private static readonly string[] DefaultExchanges =
    [
        "SHFE",
        "DCE",
        "CZCE",
        "CFFEX",
        "INE",
        "GFEX"
    ];

    private readonly WorkerOptions _options;
    private readonly ILogger _logger;

    public UniverseDiscoveryService(
        WorkerOptions options,
        ILogger logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask<IReadOnlyList<CtpInstrument>> DiscoverAsync(
        FtdcTdSession session,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var configuredExchanges =
            _options.AutoDiscoverExchanges.Length > 0
                ? _options.AutoDiscoverExchanges
                : DefaultExchanges;
        var exchanges = configuredExchanges
            .Select(exchange => exchange.Trim().ToUpperInvariant())
            .Where(exchange => exchange.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var discovered = new List<CtpInstrument>();
        for (var index = 0; index < exchanges.Length; index++)
        {
            var exchange = exchanges[index];
            using var timeout =
                CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken);
            timeout.CancelAfter(ExchangeQueryTimeout);
            IReadOnlyList<CtpInstrument> contracts;
            try
            {
                contracts = await session.QueryFuturesAsync(
                    timeout.Token,
                    instrumentId: null,
                    exchangeId: exchange);
            }
            catch (OperationCanceledException)
                when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"查询交易所 {exchange} 全部合约超时" +
                    $"（{ExchangeQueryTimeout}）。");
            }

            _logger.LogInformation(
                "全市场发现：交易所 {Exchange} 返回 {Count} 个期货合约。",
                exchange,
                contracts.Count);
            discovered.AddRange(contracts);
            if (index < exchanges.Length - 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
        }

        return Filter(discovered, DateOnly.FromDateTime(DateTime.Now));
    }

    public IReadOnlyList<CtpInstrument> Filter(
        IEnumerable<CtpInstrument> contracts,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        var minimumExpiry = today.AddDays(-_options.ExpiryGraceDays);
        var unique = new Dictionary<string, CtpInstrument>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var contract in contracts)
        {
            if (!contract.IsTrading ||
                !contract.Expiry.HasValue ||
                contract.Expiry.Value < minimumExpiry ||
                string.IsNullOrWhiteSpace(contract.InstrumentId) ||
                string.IsNullOrWhiteSpace(contract.ExchangeId) ||
                !string.Equals(
                    contract.ProductClass,
                    "Futures",
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var key = $"{contract.ExchangeId}|{contract.InstrumentId}";
            unique.TryAdd(key, contract);
        }

        var filtered = unique.Values
            .OrderBy(contract => contract.ExchangeId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(contract => contract.InstrumentId, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (filtered.Length > _options.MaxInstruments)
        {
            throw new InvalidOperationException(
                $"全市场发现得到 {filtered.Length} 个合约，超过上限 " +
                $"{_options.MaxInstruments}；请提高 MaxInstruments 或缩小交易所范围。");
        }

        _logger.LogInformation(
            "全市场发现完成：可交易期货 {Count} 个，到期宽限 {Days} 天。",
            filtered.Length,
            _options.ExpiryGraceDays);
        return filtered;
    }
}
