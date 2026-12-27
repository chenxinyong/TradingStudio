using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace TradingStudio.Client.Cli;

internal sealed class CliOutput
{
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private readonly string _format;
    private readonly string? _filePath;

    public CliOutput(
        TextWriter stdout,
        TextWriter stderr,
        string format,
        string? filePath,
        bool verbose)
    {
        _stdout = stdout;
        _stderr = stderr;
        _format = format;
        _filePath = filePath;
        Verbose = verbose;
    }

    public string Format => _format;

    public bool Verbose { get; }

    public TextWriter Error => _stderr;

    public async Task WriteTableAsync(
        string[] headers,
        IReadOnlyList<string[]> rows)
    {
        var widths = headers.Select(header => header.Length).ToArray();
        foreach (var row in rows)
        {
            for (var index = 0; index < headers.Length; index++)
            {
                var value = index < row.Length ? row[index] : string.Empty;
                if (value.Length > widths[index])
                {
                    widths[index] = value.Length;
                }
            }
        }

        await using var sink = OpenSink();
        var writer = sink.Writer;
        await writer.WriteLineAsync(BuildTableRow(headers, widths));
        await writer.WriteLineAsync(
            string.Join(
                "  ",
                widths.Select(width => new string('-', width))));
        foreach (var row in rows)
        {
            await writer.WriteLineAsync(BuildTableRow(row, widths));
        }
    }

    public async Task WriteJsonAsync<T>(T value, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        await using var sink = OpenSink();
        var json = SerializePretty(value, typeInfo);
        await sink.Writer.WriteLineAsync(json);
    }

    public async Task WriteRawAsync(string content)
    {
        await using var sink = OpenSink();
        await sink.Writer.WriteAsync(content);
        if (!content.EndsWith('\n'))
        {
            await sink.Writer.WriteLineAsync();
        }
    }

    public async Task WriteCsvAsync(
        string[] headers,
        IReadOnlyList<string[]> rows)
    {
        await using var sink = OpenSink();
        await WriteCsvLineAsync(sink.Writer, headers);
        foreach (var row in rows)
        {
            await WriteCsvLineAsync(sink.Writer, row);
        }
    }

    public async Task WriteJsonLinesAsync<T>(
        IReadOnlyList<T> items,
        JsonTypeInfo<T> typeInfo)
    {
        await using var sink = OpenSink();
        foreach (var item in items)
        {
            await sink.Writer.WriteLineAsync(JsonSerializer.Serialize(item, typeInfo));
        }
    }

    public async Task<StreamingSink> OpenStreamingAsync()
    {
        var sink = OpenSink();
        await Task.CompletedTask;
        return sink;
    }

    public static async Task WriteCsvLineAsync(
        TextWriter writer,
        IReadOnlyList<string> fields)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < fields.Count; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append(EscapeCsv(fields[index]));
        }

        await writer.WriteLineAsync(builder.ToString());
    }

    public static string SerializeCompact<T>(T value, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Serialize(value, typeInfo);

    private StreamingSink OpenSink()
    {
        if (string.IsNullOrWhiteSpace(_filePath))
        {
            return new StreamingSink(_stdout, null);
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(_filePath));
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var writer = new StreamWriter(
            _filePath,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return new StreamingSink(writer, writer);
    }

    private static string BuildTableRow(
        IReadOnlyList<string> values,
        IReadOnlyList<int> widths)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < widths.Count; index++)
        {
            if (index > 0)
            {
                builder.Append("  ");
            }

            var value = index < values.Count ? values[index] : string.Empty;
            builder.Append(value.PadRight(widths[index]));
        }

        return builder.ToString().TrimEnd();
    }

    private static string SerializePretty<T>(T value, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(
            buffer,
            new JsonWriterOptions { Indented = true }))
        {
            JsonSerializer.Serialize(writer, value, typeInfo);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string EscapeCsv(string value)
    {
        if (value.IndexOfAny([',', '"', '\r', '\n']) < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

internal sealed class StreamingSink : IAsyncDisposable
{
    private readonly StreamWriter? _ownedWriter;

    public StreamingSink(TextWriter writer, StreamWriter? ownedWriter)
    {
        Writer = writer;
        _ownedWriter = ownedWriter;
    }

    public TextWriter Writer { get; }

    public async ValueTask DisposeAsync()
    {
        if (_ownedWriter is not null)
        {
            await _ownedWriter.DisposeAsync();
        }
    }
}

internal static class CliFormat
{
    public static string Decimal(decimal? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public static string Long(long? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public static string Int(int? value) =>
        value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    public static string Bool(bool value) => value ? "true" : "false";

    public static string Time(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

    public static string TimeIso(DateTimeOffset value) =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

    public static string ExpandResolution(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "1m" => "Minute",
            "3m" => "ThreeMinutes",
            "5m" => "FiveMinutes",
            "15m" => "FifteenMinutes",
            "30m" => "ThirtyMinutes",
            "60m" or "1h" => "Hour",
            _ => value.Trim()
        };
}
