namespace TradingStudio.Agents.Abstractions;

public sealed record AgentAuditRecord(
    string RunId,
    string AgentName,
    string Model,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    string? SessionId,
    string InputSummary,
    string? OutputSummary,
    int Steps,
    int ToolCallCount,
    IReadOnlyList<string> ToolsUsed,
    AgentTokenUsage Usage,
    bool Succeeded,
    string? Error);

public interface IAgentAuditSink
{
    ValueTask WriteAsync(
        AgentAuditRecord record,
        CancellationToken cancellationToken);
}

public sealed class NullAgentAuditSink : IAgentAuditSink
{
    public static NullAgentAuditSink Instance { get; } = new();

    private NullAgentAuditSink()
    {
    }

    public ValueTask WriteAsync(
        AgentAuditRecord record,
        CancellationToken cancellationToken) =>
        ValueTask.CompletedTask;
}
