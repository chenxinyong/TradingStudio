using System.Text.Json.Nodes;

namespace TradingStudio.Agents.Abstractions;

/// <summary>
/// Describes a tool exposed to a model. <see cref="Parameters"/> is a JSON Schema
/// object. The permission is enforced by the runtime, not by the model.
/// </summary>
public sealed record AgentToolDefinition(
    string Name,
    string Description,
    JsonObject Parameters,
    AgentPermission Permission);

public sealed record AgentToolInvocation(
    string ToolCallId,
    string ToolName,
    string ArgumentsJson);

public sealed record AgentToolResult(
    string ToolCallId,
    string ToolName,
    bool IsError,
    string Content)
{
    public static AgentToolResult Success(
        AgentToolInvocation invocation,
        string content) =>
        new(invocation.ToolCallId, invocation.ToolName, false, content);

    public static AgentToolResult Error(
        AgentToolInvocation invocation,
        string content) =>
        new(invocation.ToolCallId, invocation.ToolName, true, content);
}

/// <summary>Context passed to every tool invocation.</summary>
public sealed record AgentToolContext(
    string RunId,
    string AgentName,
    AgentPermission GrantedPermission);

public interface IAgentTool
{
    AgentToolDefinition Definition { get; }

    Task<AgentToolResult> InvokeAsync(
        AgentToolInvocation invocation,
        AgentToolContext context,
        CancellationToken cancellationToken);
}

public interface IAgentToolRegistry
{
    IReadOnlyList<AgentToolDefinition> Definitions { get; }

    IAgentTool? Find(string name);
}
