using TradingStudio.Risk.Abstractions;
using TradingStudio.Shared.Contracts.Trading;

namespace TradingStudio.Risk.Core;

public static class DefaultRiskRules
{
    public static IReadOnlyList<IRiskRule> Create() =>
    [
        new TradingEnabledRule(),
        new TradingSessionRule(),
        new RiskStateRule(),
        new QuantityRule(),
        new PriceValidRule(),
        new QuoteFreshRule(),
        new ContractMultiplierRule(),
        new NotionalLimitRule(),
        new RateLimitRule(),
        new PendingOrdersRule(),
        new DuplicateOrderRule(),
        new PositionLimitRule(),
        new FundsRule()
    ];
}

internal sealed class TradingEnabledRule : IRiskRule
{
    public string Code => "trading_enabled";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin) =>
        context.TradingEnabled
            ? new(Code, true)
            : new(Code, false, "账户未启用交易权限。");
}

internal sealed class TradingSessionRule : IRiskRule
{
    public string Code => "market_session";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin) =>
        context.IsTradingSession
            ? new(Code, true)
            : new(Code, false, "当前不在可交易时段。");
}

internal sealed class RiskStateRule : IRiskRule
{
    public string Code => "risk_state";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        if (context.RiskState is RiskState.Paused or RiskState.EmergencyStop)
        {
            return new(Code, false, $"风控状态为 {context.RiskState}，禁止新增风险。");
        }

        if (context.RiskState == RiskState.ReduceOnly &&
            intent.PositionEffect == PositionEffect.Open)
        {
            return new(Code, false, "风控状态为只减仓，禁止开仓订单。");
        }

        return new(Code, true);
    }
}

internal sealed class QuantityRule : IRiskRule
{
    public string Code => "quantity";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        if (intent.Quantity <= 0)
        {
            return new(Code, false, "委托数量必须为正数。");
        }

        if (intent.Quantity > limits.MaxOrderQuantity)
        {
            return new(Code, false, $"委托数量 {intent.Quantity} 超过单笔上限 {limits.MaxOrderQuantity}。");
        }

        return new(Code, true);
    }
}

internal sealed class PriceValidRule : IRiskRule
{
    public string Code => "price_valid";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        if (referencePrice <= 0)
        {
            return new(
                Code,
                false,
                intent.PriceType == OrderPriceType.Limit
                    ? "限价委托必须提供正数限价。"
                    : "无法从行情中解析有效的市价参考价。");
        }

        if (intent.PriceType == OrderPriceType.Limit &&
            context.Quote is { } quote)
        {
            if (quote.LowerLimit is > 0 && referencePrice < quote.LowerLimit)
            {
                return new(Code, false, $"委托价 {referencePrice} 低于跌停价 {quote.LowerLimit}。");
            }

            if (quote.UpperLimit is > 0 && referencePrice > quote.UpperLimit)
            {
                return new(Code, false, $"委托价 {referencePrice} 高于涨停价 {quote.UpperLimit}。");
            }
        }

        return new(Code, true);
    }
}

internal sealed class QuoteFreshRule : IRiskRule
{
    public string Code => "quote_fresh";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        if (context.Quote is not { } quote)
        {
            return new(Code, false, "缺少行情快照，禁止新增风险。");
        }

        if (!string.Equals(quote.Exchange, intent.Exchange, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(quote.Symbol, intent.Symbol, StringComparison.OrdinalIgnoreCase))
        {
            return new(Code, false, "行情快照与委托合约不一致。");
        }

        var age = context.Now - quote.ReceiveTime;
        if (age < TimeSpan.FromSeconds(-5))
        {
            return new(Code, false, "行情接收时间晚于当前时间，时钟或数据异常。");
        }

        if (age > TimeSpan.FromSeconds(limits.QuoteMaxAgeSeconds))
        {
            return new(
                Code,
                false,
                $"行情已过期：距今 {age.TotalSeconds:F1} 秒，超过 {limits.QuoteMaxAgeSeconds} 秒。");
        }

        return new(Code, true);
    }
}

internal sealed class ContractMultiplierRule : IRiskRule
{
    public string Code => "contract_multiplier";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin) =>
        intent.ContractMultiplier > 0
            ? new(Code, true)
            : new(Code, false, "合约乘数必须为正数。");
}

internal sealed class NotionalLimitRule : IRiskRule
{
    public string Code => "notional_limit";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        if (requiredNotional <= 0)
        {
            return new(Code, false, "无法计算委托名义金额。");
        }

        if (requiredNotional > limits.MaxOrderNotional)
        {
            return new(
                Code,
                false,
                $"委托名义金额 {requiredNotional:F2} 超过单笔上限 {limits.MaxOrderNotional:F2}。");
        }

        return new(Code, true);
    }
}

internal sealed class RateLimitRule : IRiskRule
{
    public string Code => "rate_limit";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin) =>
        context.RecentOrderCount < limits.MaxOrdersPerMinute
            ? new(Code, true)
            : new(Code, false, $"最近一分钟委托数 {context.RecentOrderCount} 达到上限 {limits.MaxOrdersPerMinute}。");
}

internal sealed class PendingOrdersRule : IRiskRule
{
    public string Code => "pending_orders";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin) =>
        context.PendingOrderCount < limits.MaxPendingOrders
            ? new(Code, true)
            : new(Code, false, $"在途委托数 {context.PendingOrderCount} 达到上限 {limits.MaxPendingOrders}。");
}

internal sealed class DuplicateOrderRule : IRiskRule
{
    public string Code => "duplicate_order";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        if (string.IsNullOrWhiteSpace(intent.OrderId))
        {
            return new(Code, false, "订单缺少唯一 OrderId。");
        }

        if (context.ActiveOrderIds.Contains(intent.OrderId))
        {
            return new(Code, false, $"订单 {intent.OrderId} 已存在或仍在途，疑似重复委托。");
        }

        return new(Code, true);
    }
}

internal sealed class PositionLimitRule : IRiskRule
{
    public string Code => "position_limit";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        var currentNet = RiskMath.CurrentNetPosition(context.Positions, intent.Symbol);
        var delta = intent.Side == OrderSide.Buy ? intent.Quantity : -intent.Quantity;
        var projected = currentNet + context.PendingNetQuantityForInstrument + delta;
        if (Math.Abs(projected) > limits.MaxPositionQuantity)
        {
            return new(
                Code,
                false,
                $"预计净持仓 {projected} 超过单合约上限 {limits.MaxPositionQuantity}。");
        }

        return new(Code, true);
    }
}

internal sealed class FundsRule : IRiskRule
{
    public string Code => "funds";

    public RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin)
    {
        var account = context.Account;
        if (account.AvailableFunds - context.PendingMargin < requiredMargin)
        {
            return new(Code, false, "可用资金不足以覆盖委托保证金。");
        }

        if (account.Equity <= 0)
        {
            return new(Code, false, "账户权益必须为正数。");
        }

        var projectedUsage = (account.MarginUsed + context.PendingMargin + requiredMargin) / account.Equity;
        if (projectedUsage > limits.MaxMarginUsageRatio)
        {
            return new(
                Code,
                false,
                $"预计保证金占用率 {projectedUsage:P1} 超过上限 {limits.MaxMarginUsageRatio:P0}。");
        }

        return new(Code, true);
    }
}
