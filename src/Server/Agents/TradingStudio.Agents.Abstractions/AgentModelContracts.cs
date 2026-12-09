namespace TradingStudio.Agents.Abstractions;

public sealed record AgentModelRequest(
    string Model,
    IReadOnlyList<AgentMessage> Messages,
    IReadOnlyList<AgentToolDefinition> Tools,
    int? MaxOutputTokens = null,
    double? Temperature = null);

public sealed record AgentTokenUsage(
    int InputTokens = 0,
    int OutputTokens = 0)
{
    public static AgentTokenUsage Empty { get; } = new();

    public int TotalTokens => InputTokens + OutputTokens;

    public AgentTokenUsage Add(AgentTokenUsage other) =>
        new(InputTokens + other.InputTokens, OutputTokens + other.OutputTokens);
}

public sealed record AgentModelResponse(
    AgentMessage Message,
    string? FinishReason,
    AgentTokenUsage Usage,
    string? Model = null,
    string? ResponseId = null);

public enum AgentModelEventKind
{
    TextDelta,
    ReasoningDelta,
    Completed
}

public sealed record AgentModelStreamEvent(
    AgentModelEventKind Kind,
    string? Text = null,
    AgentModelResponse? Response = null)
{
    public static AgentModelStreamEvent TextDelta(string text) =>
        new(AgentModelEventKind.TextDelta, text);

    public static AgentModelStreamEvent ReasoningDelta(string text) =>
        new(AgentModelEventKind.ReasoningDelta, text);

    public static AgentModelStreamEvent Completed(AgentModelResponse response) =>
        new(AgentModelEventKind.Completed, Response: response);
}

public interface IAgentModelClient
{
    string ProviderName { get; }

    IAsyncEnumerable<AgentModelStreamEvent> StreamAsync(
        AgentModelRequest request,
        CancellationToken cancellationToken);
}
