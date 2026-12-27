using TradingStudio.Risk.Abstractions;
using TradingStudio.Shared.Contracts.Trading;

namespace TradingStudio.Risk.Core;

/// <summary>
/// 校验人工审批是否与当前订单意图完全绑定且仍在有效期内。
/// 订单变化或审批过期时必须重新审批。
/// </summary>
public sealed class OrderApprovalValidator : IOrderApprovalValidator
{
    public ApprovalValidationResult Validate(
        OrderIntent intent,
        OrderApproval? approval,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(intent);
        if (approval is null)
        {
            return new ApprovalValidationResult(
                false,
                "approval_required",
                "实盘订单需要人工审批。");
        }

        if (!string.Equals(approval.AccountId, intent.AccountId, StringComparison.Ordinal) ||
            !string.Equals(approval.Symbol, intent.Symbol, StringComparison.OrdinalIgnoreCase) ||
            approval.Side != intent.Side ||
            approval.PositionEffect != intent.PositionEffect ||
            approval.Quantity != intent.Quantity ||
            approval.LimitPrice != intent.LimitPrice)
        {
            return new ApprovalValidationResult(
                false,
                "approval_mismatch",
                "审批内容与当前订单意图不一致，需要重新审批。");
        }

        if (approval.ExpiresAt <= now)
        {
            return new ApprovalValidationResult(
                false,
                "approval_expired",
                "审批已过期，需要重新审批。");
        }

        if (approval.ApprovedAt > now)
        {
            return new ApprovalValidationResult(
                false,
                "approval_invalid",
                "审批生效时间晚于当前时间。");
        }

        if (string.IsNullOrWhiteSpace(approval.ApprovedBy))
        {
            return new ApprovalValidationResult(
                false,
                "approval_invalid",
                "审批人不能为空。");
        }

        return new ApprovalValidationResult(true, "approved");
    }
}
