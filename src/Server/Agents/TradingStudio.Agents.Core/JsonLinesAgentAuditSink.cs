using System.Text;
using System.Text.Json;
using TradingStudio.Agents.Abstractions;

namespace TradingStudio.Agents.Core;

/// <summary>Appends one JSON object per line to a local audit file.</summary>
public sealed class JsonLinesAgentAuditSink : IAgentAuditSink
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public JsonLinesAgentAuditSink(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public async ValueTask WriteAsync(
        AgentAuditRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var line = JsonSerializer.Serialize(record, JsonOptions);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await File.AppendAllTextAsync(
                _path,
                line + Environment.NewLine,
                Utf8NoBom,
                cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }
}
