using System.Text.Json.Serialization;

namespace TradingStudio.Client.Cli;

public sealed record SourceSummary(
    string Name,
    string Kind,
    string From,
    string To,
    long Partitions,
    long Rows);

public sealed record DoctorReport(
    string BaseUrl,
    string HealthStatus,
    bool Healthy,
    string? Error,
    int SourceCount,
    IReadOnlyList<SourceSummary> Sources);

public sealed record SmokeCheckResult(
    string Name,
    bool Passed,
    string Detail,
    double ElapsedMilliseconds);

public sealed record SmokeReport(
    string BaseUrl,
    bool Passed,
    int PassedCount,
    int FailedCount,
    double TotalElapsedMilliseconds,
    IReadOnlyList<SmokeCheckResult> Checks);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DoctorReport))]
[JsonSerializable(typeof(SmokeReport))]
[JsonSerializable(typeof(SmokeCheckResult))]
[JsonSerializable(typeof(SourceSummary))]
[JsonSerializable(typeof(SourceSummary[]))]
public sealed partial class CliJsonContext : JsonSerializerContext
{
}
