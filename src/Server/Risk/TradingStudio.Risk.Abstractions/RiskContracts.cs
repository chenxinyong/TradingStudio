using TradingStudio.Shared.Contracts.Trading;

namespace TradingStudio.Risk.Abstractions;

public enum RiskState
{
    Normal,
    Warning,
    ReduceOnly,
    Paused,
    EmergencyStop
}

public enum RiskDecisionOutcome
{
    Approved,
    RequiresApproval,
    Rejected
}

/// <summary>风控限额与规则版本。规则调整后应提升 RuleVersion 以便审计追溯。</summary>
public sealed record RiskLimits(
    string RuleVersion = "risk-v1",
    int MaxOrderQuantity = 1000,
    decimal MaxOrderNotional = 10_000_000m,
    decimal MaxPositionQuantity = 5000m,
    decimal MaxMarginUsageRatio = 0.8m,
    int MaxOrdersPerMinute = 20,
    int MaxPendingOrders = 50,
    int QuoteMaxAgeSeconds = 5,
    decimal DefaultMarginRate = 0.12m,
    bool RequireManualApproval = true);

/// <summary>一次风控评估的完整输入，包含账户、持仓、在途占用与行情。</summary>
public sealed record RiskEvaluationContext(
    DateTimeOffset Now,
    bool TradingEnabled,
    bool IsTradingSession,
    RiskState RiskState,
    MarketQuoteSnapshot? Quote,
    AccountSnapshot Account,
    IReadOnlyList<PositionSnapshot> Positions,
    int RecentOrderCount,
    int PendingOrderCount,
    decimal PendingMargin,
    decimal PendingNotional,
    int PendingNetQuantityForInstrument,
    IReadOnlySet<string> ActiveOrderIds,
    OrderApproval? Approval = null);

/// <summary>人工审批记录；绑定账户、合约、方向、开平、数量、价格与有效期。</summary>
public sealed record OrderApproval(
    string ApprovalId,
    string AccountId,
    string Symbol,
    OrderSide Side,
    PositionEffect PositionEffect,
    int Quantity,
    decimal? LimitPrice,
    DateTimeOffset ApprovedAt,
    DateTimeOffset ExpiresAt,
    string ApprovedBy);

public sealed record RiskRuleResult(
    string RuleCode,
    bool Passed,
    string? Reason = null);

public sealed record RiskDecision(
    RiskDecisionOutcome Outcome,
    string RuleVersion,
    DateTimeOffset EvaluatedAt,
    string? Code,
    string? Reason,
    decimal RequiredMargin,
    decimal RequiredNotional,
    IReadOnlyList<RiskRuleResult> Rules);

public sealed record ApprovalValidationResult(
    bool IsValid,
    string Code,
    string? Reason = null);

/// <summary>单条风控规则。所有规则都会执行并记录结果，不会在第一条失败时短路。</summary>
public interface IRiskRule
{
    string Code { get; }

    RiskRuleResult Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits limits,
        decimal referencePrice,
        decimal requiredNotional,
        decimal requiredMargin);
}

/// <summary>订单意图进入交易执行前必须经过的风控管道。</summary>
public interface IRiskPipeline
{
    RiskDecision Evaluate(
        OrderIntent intent,
        RiskEvaluationContext context,
        RiskLimits? limits = null);
}

public interface IOrderApprovalValidator
{
    ApprovalValidationResult Validate(
        OrderIntent intent,
        OrderApproval? approval,
        DateTimeOffset now);
}

public sealed record RiskReservationSummary(
    decimal ReservedMargin,
    decimal ReservedNotional,
    int ActiveReservations);

/// <summary>在途订单额度预占；成交或撤单确认后由调用方释放/转为实际占用。</summary>
public interface IRiskReservationLedger
{
    bool TryReserve(
        string reservationId,
        string accountId,
        decimal margin,
        decimal notional,
        DateTimeOffset now);

    bool Release(string reservationId);

    RiskReservationSummary GetSummary(string accountId);
}
