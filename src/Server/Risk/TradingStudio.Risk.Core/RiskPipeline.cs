using TradingStudio.Risk.Abstractions;
using TradingStudio.Shared.Contracts.Trading;

namespace TradingStudio.Risk.Core;

/// <summary>
/// 确定性的事前风控管道：依次评估全部规则并记录版本、输入阈值与结论。
/// 所有订单意图在进入交易执行前必须经过本管道。
/// </summary>
public sealed class RiskPipeline : IRiskPipeline
{
    private readonly IOrderApprovalValidator _approvalValidator;
    private readonly IReadOnlyList<IRiskRule> _rules;

    public RiskPipeline(
        IOrderApprovalValidator? approvalValidator = null,
        IEnumerable<IRiskRule>? rules = null)
    {
        _approvalValidator = approvalValidator ?? new OrderApprovalValidator();
        _rules = rules?.ToArray() ?? DefaultRiskRules.Create();
    }

    public RiskDecision Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(context);
        var effectiveLimits = limits ?? new RiskLimits();
        var referencePrice = RiskMath.ResolveReferencePrice(intent, context.Quote) ?? 0m;
        var quantity = intent.Quantity > 0 ? intent.Quantity : 0;
        var multiplier = intent.ContractMultiplier > 0 ? intent.ContractMultiplier : 0m;
        var requiredNotional = referencePrice > 0 && quantity > 0 && multiplier > 0
            ? referencePrice * quantity * multiplier
            : 0m;
        var requiredMargin = requiredNotional * effectiveLimits.DefaultMarginRate;

        var results = new List<RiskRuleResult>(_rules.Count + 1);
        foreach (var rule in _rules)
        {
            results.Add(rule.Evaluate(
                intent,
                context,
                effectiveLimits,
                referencePrice,
                requiredNotional,
                requiredMargin));
        }

        ApprovalValidationResult? approval = null;
        if (effectiveLimits.RequireManualApproval)
        {
            approval = _approvalValidator.Validate(intent, context.Approval, context.Now);
            results.Add(new RiskRuleResult(
                "approval",
                approval.IsValid,
                approval.Reason));
        }

        var failedRule = results
            .Take(_rules.Count)
            .FirstOrDefault(result => !result.Passed);
        if (failedRule is not null)
        {
            return new RiskDecision(
                RiskDecisionOutcome.Rejected,
                effectiveLimits.RuleVersion,
                context.Now,
                failedRule.RuleCode,
                failedRule.Reason,
                requiredMargin,
                requiredNotional,
                results);
        }

        if (approval is not null && !approval.IsValid)
        {
            return new RiskDecision(
                RiskDecisionOutcome.RequiresApproval,
                effectiveLimits.RuleVersion,
                context.Now,
                approval.Code,
                approval.Reason,
                requiredMargin,
                requiredNotional,
                results);
        }

        return new RiskDecision(
            RiskDecisionOutcome.Approved,
            effectiveLimits.RuleVersion,
            context.Now,
            null,
            null,
            requiredMargin,
            requiredNotional,
            results);
    }
}

internal static class RiskMath
{
    public static decimal? ResolveReferencePrice(
        OrderIntent intent,
        MarketQuoteSnapshot? quote)
    {
        if (intent.PriceType == OrderPriceType.Limit)
        {
            return intent.LimitPrice is > 0 ? intent.LimitPrice : null;
        }

        var price = intent.Side == OrderSide.Buy
            ? quote?.AskPrice1 ?? quote?.LastPrice
            : quote?.BidPrice1 ?? quote?.LastPrice;
        return price is > 0 ? price : null;
    }

    public static int CurrentNetPosition(
        IReadOnlyList<PositionSnapshot> positions,
        string symbol)
    {
        var net = 0;
        foreach (var position in positions)
        {
            if (string.Equals(position.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
            {
                net += position.NetQuantity;
            }
        }

        return net;
    }
}
