namespace TradingStudio.Agents.Abstractions;

/// <summary>
/// Versioned agent configuration. The system prompt is loaded from the
/// definitions directory and is not supplied by clients.
/// </summary>
public sealed record AgentDefinition(
    string Name,
    string DisplayName,
    string Description,
    string Model,
    string SystemPrompt,
    IReadOnlyList<string> AllowedTools,
    AgentPermission MaxPermission,
    AgentBudget Budget,
    double? Temperature = null);

public sealed record AgentBudget(
    int MaxSteps = 8,
    int MaxToolCalls = 32,
    int MaxInputTokens = 200_000,
    int MaxOutputTokens = 16_000,
    int ToolTimeoutSeconds = 30);

public interface IAgentDefinitionCatalog
{
    IReadOnlyList<AgentDefinition> Definitions { get; }

    AgentDefinition? Find(string name);
}
