namespace TradingStudio.Agents.Abstractions;

public sealed record AgentRunRequest(
    string AgentName,
    string UserMessage,
    string? SessionId = null);

public sealed record AgentRunResult(
    string RunId,
    string AgentName,
    string? SessionId,
    string Output,
    string? ReasoningContent,
    AgentTokenUsage Usage,
    int Steps,
    int ToolCallCount,
    string? Model,
    string? FinishReason);

public enum AgentRunEventKind
{
    Started,
    TextDelta,
    ReasoningDelta,
    ToolStarted,
    ToolCompleted,
    Completed,
    Failed
}

public sealed record AgentRunEvent(
    AgentRunEventKind Kind,
    string RunId,
    string AgentName,
    string? Text = null,
    string? ToolName = null,
    string? ToolCallId = null,
    bool? IsError = null,
    AgentRunResult? Result = null,
    string? Error = null)
{
    public static AgentRunEvent Started(string runId, string agentName) =>
        new(AgentRunEventKind.Started, runId, agentName);

    public static AgentRunEvent Text(string runId, string agentName, string text) =>
        new(AgentRunEventKind.TextDelta, runId, agentName, Text: text);

    public static AgentRunEvent Reasoning(
        string runId,
        string agentName,
        string text) =>
        new(AgentRunEventKind.ReasoningDelta, runId, agentName, Text: text);

    public static AgentRunEvent ToolStarted(
        string runId,
        string agentName,
        string toolName,
        string toolCallId) =>
        new(
            AgentRunEventKind.ToolStarted,
            runId,
            agentName,
            ToolName: toolName,
            ToolCallId: toolCallId);

    public static AgentRunEvent ToolCompleted(
        string runId,
        string agentName,
        string toolName,
        string toolCallId,
        bool isError) =>
        new(
            AgentRunEventKind.ToolCompleted,
            runId,
            agentName,
            ToolName: toolName,
            ToolCallId: toolCallId,
            IsError: isError);

    public static AgentRunEvent Completed(
        string runId,
        string agentName,
        AgentRunResult result) =>
        new(
            AgentRunEventKind.Completed,
            runId,
            agentName,
            Result: result);

    public static AgentRunEvent Failed(
        string runId,
        string agentName,
        string error) =>
        new(
            AgentRunEventKind.Failed,
            runId,
            agentName,
            Error: error);
}

/// <summary>
/// Streams runtime events. The sequence ends after <c>Completed</c>; failures
/// may terminate the sequence with an exception instead. Hosts are responsible
/// for mapping exceptions to transport-level errors.
/// </summary>
public interface IAgentRuntime
{
    IAsyncEnumerable<AgentRunEvent> RunAsync(
        AgentRunRequest request,
        CancellationToken cancellationToken);
}
