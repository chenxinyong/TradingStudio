using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using TradingStudio.Agents.Abstractions;

namespace TradingStudio.Agents.Core;

/// <summary>
/// Deterministic model/tool loop. Permissions and budgets are enforced here,
/// never by the model or by individual tools.
/// </summary>
public sealed class AgentRuntime : IAgentRuntime
{
    private const int MaxToolResultCharacters = 100_000;

    private readonly IAgentModelClient _modelClient;
    private readonly IAgentDefinitionCatalog _definitions;
    private readonly IAgentToolRegistry _tools;
    private readonly IAgentAuditSink _auditSink;

    public AgentRuntime(
        IAgentModelClient modelClient,
        IAgentDefinitionCatalog definitions,
        IAgentToolRegistry tools,
        IAgentAuditSink? auditSink = null)
    {
        _modelClient = modelClient ??
            throw new ArgumentNullException(nameof(modelClient));
        _definitions = definitions ??
            throw new ArgumentNullException(nameof(definitions));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _auditSink = auditSink ?? NullAgentAuditSink.Instance;
    }

    public async IAsyncEnumerable<AgentRunEvent> RunAsync(
        AgentRunRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.AgentName))
        {
            throw new ArgumentException(
                "Agent name is required.",
                nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.UserMessage))
        {
            throw new ArgumentException(
                "User message is required.",
                nameof(request));
        }

        var definition = _definitions.Find(request.AgentName) ??
            throw new AgentNotFoundException(request.AgentName);
        var runId = $"run_{Guid.NewGuid():N}";
        var startedAt = DateTimeOffset.UtcNow;
        var messages = new List<AgentMessage>
        {
            AgentMessage.System(definition.SystemPrompt),
            AgentMessage.User(request.UserMessage)
        };
        var availableTools = ResolveTools(definition);
        var usage = AgentTokenUsage.Empty;
        var steps = 0;
        var toolCallCount = 0;
        var toolsUsed = new HashSet<string>(StringComparer.Ordinal);
        var succeeded = false;
        AgentRunResult? result = null;

        yield return AgentRunEvent.Started(runId, definition.Name);

        try
        {
            while (true)
            {
                if (steps >= definition.Budget.MaxSteps)
                {
                    throw new AgentBudgetExceededException(
                        $"Agent '{definition.Name}' exceeded the " +
                        $"{definition.Budget.MaxSteps}-step budget.");
                }

                steps++;
                var modelRequest = new AgentModelRequest(
                    definition.Model,
                    messages.ToArray(),
                    availableTools,
                    definition.Budget.MaxOutputTokens,
                    definition.Temperature);

                AgentModelResponse? response = null;
                await foreach (var modelEvent in _modelClient.StreamAsync(
                    modelRequest,
                    cancellationToken))
                {
                    switch (modelEvent.Kind)
                    {
                        case AgentModelEventKind.TextDelta
                            when !string.IsNullOrEmpty(modelEvent.Text):
                            yield return AgentRunEvent.Text(
                                runId,
                                definition.Name,
                                modelEvent.Text);
                            break;

                        case AgentModelEventKind.ReasoningDelta
                            when !string.IsNullOrEmpty(modelEvent.Text):
                            yield return AgentRunEvent.Reasoning(
                                runId,
                                definition.Name,
                                modelEvent.Text);
                            break;

                        case AgentModelEventKind.Completed:
                            response = modelEvent.Response;
                            break;
                    }
                }

                if (response is null)
                {
                    throw new AgentModelException(
                        $"The '{_modelClient.ProviderName}' provider ended " +
                        "without a completed response.");
                }

                usage = usage.Add(response.Usage);
                EnforceTokenBudget(definition, usage);
                messages.Add(response.Message);

                var toolCalls = response.Message.ToolCalls;
                if (toolCalls is null || toolCalls.Count == 0)
                {
                    var output = response.Message.Content ?? string.Empty;
                    result = new AgentRunResult(
                        runId,
                        definition.Name,
                        request.SessionId,
                        output,
                        response.Message.ReasoningContent,
                        usage,
                        steps,
                        toolCallCount,
                        response.Model ?? definition.Model,
                        response.FinishReason);
                    succeeded = true;
                    yield return AgentRunEvent.Completed(
                        runId,
                        definition.Name,
                        result);
                    yield break;
                }

                foreach (var toolCall in toolCalls)
                {
                    if (toolCallCount >= definition.Budget.MaxToolCalls)
                    {
                        throw new AgentBudgetExceededException(
                            $"Agent '{definition.Name}' exceeded the " +
                            $"{definition.Budget.MaxToolCalls}-tool-call budget.");
                    }

                    toolCallCount++;
                    toolsUsed.Add(toolCall.Name);
                    var invocation = new AgentToolInvocation(
                        toolCall.Id,
                        toolCall.Name,
                        toolCall.ArgumentsJson);
                    yield return AgentRunEvent.ToolStarted(
                        runId,
                        definition.Name,
                        toolCall.Name,
                        toolCall.Id);

                    var toolResult = await InvokeToolAsync(
                        definition,
                        availableTools,
                        invocation,
                        runId,
                        cancellationToken);

                    yield return AgentRunEvent.ToolCompleted(
                        runId,
                        definition.Name,
                        toolCall.Name,
                        toolCall.Id,
                        toolResult.IsError);

                    messages.Add(AgentMessage.Tool(
                        Truncate(toolResult.Content, MaxToolResultCharacters),
                        toolCall.Id));
                }
            }
        }
        finally
        {
            var auditRecord = new AgentAuditRecord(
                runId,
                definition.Name,
                result?.Model ?? definition.Model,
                startedAt,
                DateTimeOffset.UtcNow,
                request.SessionId,
                Summarize(request.UserMessage),
                result is null ? null : Summarize(result.Output),
                steps,
                toolCallCount,
                toolsUsed.Order(StringComparer.Ordinal).ToArray(),
                usage,
                succeeded,
                null);

            try
            {
                // Audit writes must not be cancelled just because the caller
                // went away; the record is still valuable for cost and safety.
                await _auditSink.WriteAsync(
                    auditRecord,
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                Trace.TraceError(
                    "Agent audit write failed for run {0}: {1}",
                    runId,
                    exception);
            }
        }
    }

    private async Task<AgentToolResult> InvokeToolAsync(
        AgentDefinition definition,
        IReadOnlyList<AgentToolDefinition> availableTools,
        AgentToolInvocation invocation,
        string runId,
        CancellationToken cancellationToken)
    {
        var tool = _tools.Find(invocation.ToolName);
        if (tool is null)
        {
            return AgentToolResult.Error(
                invocation,
                $"Unknown tool '{invocation.ToolName}'.");
        }

        var isWhitelisted = availableTools.Any(candidate =>
            string.Equals(
                candidate.Name,
                tool.Definition.Name,
                StringComparison.Ordinal));
        if (!isWhitelisted ||
            !AgentPermissionPolicy.IsGranted(
                definition.MaxPermission,
                tool.Definition.Permission))
        {
            return AgentToolResult.Error(
                invocation,
                $"Tool '{invocation.ToolName}' is not permitted for " +
                $"agent '{definition.Name}'.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(
            definition.Budget.ToolTimeoutSeconds));

        try
        {
            var result = await tool.InvokeAsync(
                invocation,
                new AgentToolContext(runId, definition.Name, definition.MaxPermission),
                timeout.Token);
            return result with
            {
                ToolCallId = invocation.ToolCallId,
                ToolName = invocation.ToolName
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AgentToolResult.Error(
                invocation,
                $"Tool '{invocation.ToolName}' timed out after " +
                $"{definition.Budget.ToolTimeoutSeconds} seconds.");
        }
        catch (Exception exception)
        {
            return AgentToolResult.Error(
                invocation,
                $"Tool '{invocation.ToolName}' failed with " +
                $"{exception.GetType().Name}.");
        }
    }

    private IReadOnlyList<AgentToolDefinition> ResolveTools(
        AgentDefinition definition)
    {
        var allowed = new HashSet<string>(
            definition.AllowedTools,
            StringComparer.Ordinal);
        return _tools.Definitions
            .Where(tool =>
                allowed.Contains(tool.Name) &&
                AgentPermissionPolicy.IsGranted(
                    definition.MaxPermission,
                    tool.Permission))
            .ToArray();
    }

    private static void EnforceTokenBudget(
        AgentDefinition definition,
        AgentTokenUsage usage)
    {
        if (usage.InputTokens > definition.Budget.MaxInputTokens)
        {
            throw new AgentBudgetExceededException(
                $"Agent '{definition.Name}' exceeded the " +
                $"{definition.Budget.MaxInputTokens}-input-token budget.");
        }

        if (usage.OutputTokens > definition.Budget.MaxOutputTokens)
        {
            throw new AgentBudgetExceededException(
                $"Agent '{definition.Name}' exceeded the " +
                $"{definition.Budget.MaxOutputTokens}-output-token budget.");
        }
    }

    private static string Summarize(string value, int maxLength = 500)
    {
        var normalized = value.ReplaceLineEndings(" ").Trim();
        return Truncate(normalized, maxLength);
    }

    private static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        var builder = new StringBuilder(maxLength + 1);
        builder.Append(value, 0, maxLength);
        builder.Append('…');
        return builder.ToString();
    }
}
