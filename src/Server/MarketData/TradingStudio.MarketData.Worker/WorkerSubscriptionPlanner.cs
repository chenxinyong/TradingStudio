using System.Globalization;
using TradingStudio.MarketData.Adapters.Ctp;
using TradingStudio.MarketData.Core;

namespace TradingStudio.MarketData.Worker;

public sealed class WorkerSubscriptionPlanner
{
    private readonly CtpSymbolMapper _mapper;

    public WorkerSubscriptionPlanner(InstrumentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        _mapper = new CtpSymbolMapper(catalog);
    }

    public IReadOnlyList<SubscriptionPlanItem> Build(
        IReadOnlyCollection<string> requested,
        IReadOnlyCollection<CtpInstrument> discovered,
        int shardCount)
    {
        if (shardCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(shardCount));
        }

        var normalized = requested
            .Select(instrument => instrument.Trim())
            .Where(instrument => instrument.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalized.Length == 0)
        {
            throw new InvalidOperationException(
                "订阅计划至少需要一个合约。");
        }

        var result = new List<SubscriptionPlanItem>(normalized.Length);
        foreach (var requestedInstrument in normalized)
        {
            var matches = discovered
                .Where(contract => Matches(requestedInstrument, contract))
                .ToArray();
            if (matches.Length == 0)
            {
                throw new InvalidOperationException(
                    $"未找到配置的合约“{requestedInstrument}”。");
            }

            if (matches.Length > 1)
            {
                throw new InvalidOperationException(
                    $"配置的合约“{requestedInstrument}”存在多个匹配。");
            }

            var contract = matches[0];
            if (!contract.IsTrading)
            {
                throw new InvalidOperationException(
                    $"配置的合约“{requestedInstrument}”不在交易状态。");
            }

            var definition = _mapper.Map(contract);
            result.Add(new SubscriptionPlanItem(
                contract,
                definition,
                CtpMdShardSet.GetShardIndex(
                    contract.InstrumentId,
                    shardCount)));
        }

        return result;
    }

    public IReadOnlyList<SubscriptionPlanItem> BuildUniverse(
        IReadOnlyCollection<CtpInstrument> contracts,
        int shardCount)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        if (shardCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(shardCount));
        }

        var result = new List<SubscriptionPlanItem>(contracts.Count);
        foreach (var contract in contracts
            .Where(contract =>
                contract.IsTrading &&
                contract.Expiry.HasValue)
            .OrderBy(
                contract => contract.ExchangeId,
                StringComparer.OrdinalIgnoreCase)
            .ThenBy(
                contract => contract.InstrumentId,
                StringComparer.OrdinalIgnoreCase))
        {
            var definition = _mapper.Map(contract);
            result.Add(new SubscriptionPlanItem(
                contract,
                definition,
                CtpMdShardSet.GetShardIndex(
                    contract.InstrumentId,
                    shardCount)));
        }

        if (result.Count == 0)
        {
            throw new InvalidOperationException(
                "全市场发现没有可交易的期货合约。");
        }

        return result;
    }

    public static bool Matches(
        string requestedInstrument,
        CtpInstrument contract)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedInstrument);
        var requested = requestedInstrument.Trim().ToUpperInvariant();
        var actual = contract.InstrumentId.Trim().ToUpperInvariant();
        if (!contract.Expiry.HasValue ||
            !string.Equals(
                contract.ExchangeId,
                "CZCE",
                StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(
                requested,
                actual,
                StringComparison.OrdinalIgnoreCase);
        }

        var requestedProduct = ProductPrefix(requested);
        var actualProduct = ProductPrefix(actual);
        if (!string.Equals(
            requestedProduct,
            actualProduct,
            StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var suffix = requested[requestedProduct.Length..];
        if (suffix.Length is not (3 or 4) ||
            !suffix.All(char.IsDigit))
        {
            return false;
        }

        int month;
        int year;
        if (suffix.Length == 4)
        {
            year = 2000 + int.Parse(
                suffix[..2],
                CultureInfo.InvariantCulture);
            month = int.Parse(
                suffix[2..],
                CultureInfo.InvariantCulture);
        }
        else
        {
            month = int.Parse(
                suffix[1..],
                CultureInfo.InvariantCulture);
            var candidateYear = contract.Expiry.Value.Year;
            year = candidateYear / 10 * 10 + (suffix[0] - '0');
            if (year < candidateYear - 5)
            {
                year += 10;
            }
            else if (year > candidateYear + 4)
            {
                year -= 10;
            }
        }

        return month is >= 1 and <= 12 &&
            contract.Expiry.Value.Month == month &&
            contract.Expiry.Value.Year == year;
    }

    private static string ProductPrefix(string instrument)
    {
        var length = 0;
        while (length < instrument.Length &&
               char.IsLetter(instrument[length]))
        {
            length++;
        }

        return length == 0 ? instrument : instrument[..length];
    }
}
