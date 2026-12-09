namespace TradingStudio.Agents.Abstractions;

/// <summary>
/// Capability level granted to an agent. Levels are ordered from least to most
/// privileged. <see cref="ExecuteLive"/> is reserved and is never granted by the
/// Phase 1 runtime.
/// </summary>
public enum AgentPermission
{
    Read = 0,
    Propose = 1,
    ExecuteSandboxed = 2,
    ExecuteLive = 3
}

public static class AgentPermissionPolicy
{
    /// <summary>
    /// Returns true only when <paramref name="granted"/> covers
    /// <paramref name="required"/> and the call does not request live execution.
    /// </summary>
    public static bool IsGranted(
        AgentPermission granted,
        AgentPermission required)
    {
        return required != AgentPermission.ExecuteLive && required <= granted;
    }

    public static string ToWireName(this AgentPermission permission) =>
        permission switch
        {
            AgentPermission.Read => "read",
            AgentPermission.Propose => "propose",
            AgentPermission.ExecuteSandboxed => "execute_sandboxed",
            AgentPermission.ExecuteLive => "execute_live",
            _ => throw new ArgumentOutOfRangeException(
                nameof(permission),
                permission,
                "Unknown agent permission.")
        };

    public static AgentPermission ParseWireName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Replace("_", string.Empty, StringComparison.Ordinal);
        if (!Enum.TryParse<AgentPermission>(
                normalized,
                ignoreCase: true,
                out var permission) ||
            !Enum.IsDefined(permission))
        {
            throw new ArgumentException(
                $"Unknown agent permission '{value}'.",
                nameof(value));
        }

        return permission;
    }
}
