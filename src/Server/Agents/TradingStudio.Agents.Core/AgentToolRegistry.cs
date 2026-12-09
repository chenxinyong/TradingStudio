using System.Collections.Frozen;
using TradingStudio.Agents.Abstractions;

namespace TradingStudio.Agents.Core;

public sealed class AgentToolRegistry : IAgentToolRegistry
{
    private readonly FrozenDictionary<string, IAgentTool> _tools;

    public AgentToolRegistry(IEnumerable<IAgentTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        var byName = new Dictionary<string, IAgentTool>(StringComparer.Ordinal);
        foreach (var tool in tools)
        {
            ArgumentNullException.ThrowIfNull(tool);
            var name = tool.Definition.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException(
                    "Agent tool definitions must have a non-empty name.",
                    nameof(tools));
            }

            if (!byName.TryAdd(name, tool))
            {
                throw new ArgumentException(
                    $"Duplicate agent tool name '{name}'.",
                    nameof(tools));
            }
        }

        _tools = byName.ToFrozenDictionary(StringComparer.Ordinal);
        Definitions = _tools.Values
            .Select(tool => tool.Definition)
            .OrderBy(definition => definition.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public IReadOnlyList<AgentToolDefinition> Definitions { get; }

    public IAgentTool? Find(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return _tools.GetValueOrDefault(name);
    }
}
