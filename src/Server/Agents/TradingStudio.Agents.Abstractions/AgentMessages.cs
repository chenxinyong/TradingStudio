namespace TradingStudio.Agents.Abstractions;

public enum AgentMessageRole
{
    System,
    User,
    Assistant,
    Tool
}

/// <summary>
/// Provider-neutral chat message. <see cref="ReasoningContent"/> is kept so
/// thinking-mode providers can receive their prior reasoning during tool loops;
/// providers decide whether to send it back.
/// </summary>
public sealed record AgentMessage(
    AgentMessageRole Role,
    string? Content = null,
    string? ReasoningContent = null,
    IReadOnlyList<AgentToolCall>? ToolCalls = null,
    string? ToolCallId = null)
{
    public static AgentMessage System(string content) =>
        new(AgentMessageRole.System, content);

    public static AgentMessage User(string content) =>
        new(AgentMessageRole.User, content);

    public static AgentMessage Assistant(
        string? content,
        string? reasoningContent = null,
        IReadOnlyList<AgentToolCall>? toolCalls = null) =>
        new(
            AgentMessageRole.Assistant,
            content,
            reasoningContent,
            toolCalls);

    public static AgentMessage Tool(string content, string toolCallId) =>
        new(AgentMessageRole.Tool, content, ToolCallId: toolCallId);
}

/// <summary>One function call requested by the model.</summary>
public sealed record AgentToolCall(
    string Id,
    string Name,
    string ArgumentsJson);
