using NUnit.Framework;
using TradingStudio.Risk.Abstractions;
using TradingStudio.Risk.Core;
using TradingStudio.Shared.Contracts.Trading;

namespace TradingStudio.Risk.Tests;

public sealed class RiskPipelineTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 28, 10, 0, 0, TimeSpan.FromHours(8));

    private readonly RiskPipeline _pipeline = new();

    [Test]
    public void ApprovesOrderWhenAllRulesAndApprovalPass()
    {
        var intent = CreateIntent();
        var decision = _pipeline.Evaluate(
            intent,
            CreateContext(approval: CreateApproval(intent)));

        Assert.That(decision.Outcome, Is.EqualTo(RiskDecisionOutcome.Approved));
        Assert.Multiple(() =>
        {
            Assert.That(decision.Code, Is.Null);
            Assert.That(decision.RuleVersion, Is.EqualTo("risk-v1"));
            Assert.That(decision.RequiredNotional, Is.EqualTo(1_050_000m));
            Assert.That(decision.RequiredMargin, Is.EqualTo(126_000m));
            Assert.That(decision.Rules, Has.Count.EqualTo(14));
            Assert.That(decision.Rules.All(rule => rule.Passed), Is.True);
        });
    }

    [Test]
    public void RequiresApprovalWhenMissingExpiredOrMismatched()
    {
        var intent = CreateIntent();
        var missing = _pipeline.Evaluate(intent, CreateContext());
        Assert.That(missing.Outcome, Is.EqualTo(RiskDecisionOutcome.RequiresApproval));
        Assert.That(missing.Code, Is.EqualTo("approval_required"));

        var expired = _pipeline.Evaluate(
            intent,
            CreateContext(approval: CreateApproval(intent) with
            {
                ExpiresAt = Now.AddSeconds(-1)
            }));
        Assert.That(expired.Outcome, Is.EqualTo(RiskDecisionOutcome.RequiresApproval));
        Assert.That(expired.Code, Is.EqualTo("approval_expired"));

        var mismatched = _pipeline.Evaluate(
            intent,
            CreateContext(approval: CreateApproval(intent) with { Quantity = 6 }));
        Assert.That(mismatched.Outcome, Is.EqualTo(RiskDecisionOutcome.RequiresApproval));
        Assert.That(mismatched.Code, Is.EqualTo("approval_mismatch"));
    }

    [Test]
    public void RejectsStaleQuoteAndOutOfLimitPrice()
    {
        var stale = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(quote: CreateQuote() with { ReceiveTime = Now.AddSeconds(-10) }));
        Assert.That(stale.Outcome, Is.EqualTo(RiskDecisionOutcome.Rejected));
        Assert.That(stale.Code, Is.EqualTo("quote_fresh"));

        var outsideLimit = _pipeline.Evaluate(
            CreateIntent(limitPrice: 16000m),
            CreateContext());
        Assert.That(outsideLimit.Outcome, Is.EqualTo(RiskDecisionOutcome.Rejected));
        Assert.That(outsideLimit.Code, Is.EqualTo("price_valid"));

        var missingQuote = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(noQuote: true));
        Assert.That(missingQuote.Outcome, Is.EqualTo(RiskDecisionOutcome.Rejected));
        Assert.That(missingQuote.Code, Is.EqualTo("quote_fresh"));
    }

    [Test]
    public void RejectsRateLimitDuplicateAndPositionLimit()
    {
        var rateLimited = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(recentOrderCount: 20));
        Assert.That(rateLimited.Code, Is.EqualTo("rate_limit"));

        var duplicate = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(activeOrderIds: new HashSet<string> { "ord-1" }));
        Assert.That(duplicate.Code, Is.EqualTo("duplicate_order"));

        var position = _pipeline.Evaluate(
            CreateIntent(quantity: 5),
            CreateContext(positions: [new PositionSnapshot("AG2702", 4998, 0)]));
        Assert.That(position.Code, Is.EqualTo("position_limit"));
    }

    [Test]
    public void ReduceOnlyRejectsOpenButAllowsClose()
    {
        var open = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(riskState: RiskState.ReduceOnly));
        Assert.That(open.Outcome, Is.EqualTo(RiskDecisionOutcome.Rejected));
        Assert.That(open.Code, Is.EqualTo("risk_state"));

        var close = _pipeline.Evaluate(
            CreateIntent(positionEffect: PositionEffect.Close),
            CreateContext(riskState: RiskState.ReduceOnly),
            new RiskLimits(RequireManualApproval: false));
        Assert.That(close.Outcome, Is.EqualTo(RiskDecisionOutcome.Approved));
    }

    [TestCase(RiskState.Paused)]
    [TestCase(RiskState.EmergencyStop)]
    public void PausedOrEmergencyStopRejectsAllOrders(RiskState state)
    {
        var decision = _pipeline.Evaluate(
            CreateIntent(positionEffect: PositionEffect.Close),
            CreateContext(riskState: state));

        Assert.That(decision.Outcome, Is.EqualTo(RiskDecisionOutcome.Rejected));
        Assert.That(decision.Code, Is.EqualTo("risk_state"));
    }

    [Test]
    public void RejectsInsufficientFundsOrHighMarginUsage()
    {
        var insufficient = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(account: CreateAccount(availableFunds: 100_000m)));
        Assert.That(insufficient.Code, Is.EqualTo("funds"));

        var highUsage = _pipeline.Evaluate(
            CreateIntent(),
            CreateContext(account: CreateAccount(equity: 150_000m)));
        Assert.That(highUsage.Code, Is.EqualTo("funds"));
    }

    [Test]
    public void MarketOrderUsesOppositeSideQuotePrice()
    {
        var buy = _pipeline.Evaluate(
            CreateIntent(priceType: OrderPriceType.Market, limitPrice: null),
            CreateContext(),
            new RiskLimits(RequireManualApproval: false));
        Assert.That(buy.Outcome, Is.EqualTo(RiskDecisionOutcome.Approved));
        Assert.That(buy.RequiredNotional, Is.EqualTo(1_050_075m));

        var sell = _pipeline.Evaluate(
            CreateIntent(
                side: OrderSide.Sell,
                priceType: OrderPriceType.Market,
                limitPrice: null),
            CreateContext(),
            new RiskLimits(RequireManualApproval: false));
        Assert.That(sell.Outcome, Is.EqualTo(RiskDecisionOutcome.Approved));
        Assert.That(sell.RequiredNotional, Is.EqualTo(1_049_925m));
    }

    [Test]
    public void RejectsWhenTradingDisabledClosedOrBadInputs()
    {
        Assert.That(
            _pipeline.Evaluate(CreateIntent(), CreateContext(tradingEnabled: false)).Code,
            Is.EqualTo("trading_enabled"));
        Assert.That(
            _pipeline.Evaluate(CreateIntent(), CreateContext(isTradingSession: false)).Code,
            Is.EqualTo("market_session"));
        Assert.That(
            _pipeline.Evaluate(CreateIntent(quantity: 0), CreateContext()).Code,
            Is.EqualTo("quantity"));
        Assert.That(
            _pipeline.Evaluate(CreateIntent(multiplier: 0m), CreateContext()).Code,
            Is.EqualTo("contract_multiplier"));
    }

    [Test]
    public void LedgerReservesAndReleasesByAccount()
    {
        var ledger = new InMemoryRiskReservationLedger();

        Assert.That(ledger.TryReserve("res-1", "acct-1", 1000m, 9000m, Now), Is.True);
        Assert.That(ledger.TryReserve("res-1", "acct-1", 1000m, 9000m, Now), Is.False);
        Assert.That(ledger.TryReserve("res-2", "acct-1", 500m, 4000m, Now), Is.True);
        Assert.That(ledger.TryReserve("res-3", "acct-2", 700m, 6000m, Now), Is.True);

        var summary = ledger.GetSummary("acct-1");
        Assert.Multiple(() =>
        {
            Assert.That(summary.ReservedMargin, Is.EqualTo(1500m));
            Assert.That(summary.ReservedNotional, Is.EqualTo(13000m));
            Assert.That(summary.ActiveReservations, Is.EqualTo(2));
        });

        Assert.That(ledger.Release("res-1"), Is.True);
        Assert.That(ledger.Release("res-1"), Is.False);
        Assert.That(ledger.GetSummary("acct-1").ReservedMargin, Is.EqualTo(500m));
        Assert.That(ledger.GetSummary("acct-2").ReservedMargin, Is.EqualTo(700m));
    }

    private static OrderIntent CreateIntent(
        string orderId = "ord-1",
        OrderSide side = OrderSide.Buy,
        PositionEffect positionEffect = PositionEffect.Open,
        OrderPriceType priceType = OrderPriceType.Limit,
        decimal? limitPrice = 14000m,
        int quantity = 5,
        decimal multiplier = 15m) =>
        new(
            orderId,
            "acct-1",
            "SHFE",
            "AG",
            "AG2702",
            side,
            positionEffect,
            priceType,
            limitPrice,
            quantity,
            multiplier,
            Now.AddSeconds(-1));

    private static MarketQuoteSnapshot CreateQuote() =>
        new(
            "SHFE",
            "AG",
            "AG2702",
            Now.AddMilliseconds(-500),
            Now.AddMilliseconds(-450),
            14000m,
            13999m,
            14001m,
            15000m,
            13000m);

    private static AccountSnapshot CreateAccount(
        decimal availableFunds = 500_000m,
        decimal marginUsed = 100_000m,
        decimal equity = 1_000_000m) =>
        new("acct-1", 1_000_000m, availableFunds, marginUsed, equity, Now);

    private static OrderApproval CreateApproval(OrderIntent intent) =>
        new(
            "approval-1",
            intent.AccountId,
            intent.Symbol,
            intent.Side,
            intent.PositionEffect,
            intent.Quantity,
            intent.LimitPrice,
            Now.AddMinutes(-1),
            Now.AddMinutes(5),
            "trader");

    private static RiskEvaluationContext CreateContext(
        bool tradingEnabled = true,
        bool isTradingSession = true,
        RiskState riskState = RiskState.Normal,
        MarketQuoteSnapshot? quote = null,
        bool noQuote = false,
        AccountSnapshot? account = null,
        IReadOnlyList<PositionSnapshot>? positions = null,
        int recentOrderCount = 0,
        int pendingOrderCount = 0,
        decimal pendingMargin = 0m,
        decimal pendingNotional = 0m,
        int pendingNetQuantityForInstrument = 0,
        IReadOnlySet<string>? activeOrderIds = null,
        OrderApproval? approval = null) =>
        new(
            Now,
            tradingEnabled,
            isTradingSession,
            riskState,
            noQuote ? null : quote ?? CreateQuote(),
            account ?? CreateAccount(),
            positions ?? [],
            recentOrderCount,
            pendingOrderCount,
            pendingMargin,
            pendingNotional,
            pendingNetQuantityForInstrument,
            activeOrderIds ?? new HashSet<string>(StringComparer.Ordinal),
            approval);
}
