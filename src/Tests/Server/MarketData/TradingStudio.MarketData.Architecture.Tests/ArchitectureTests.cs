using System.Xml.Linq;
using NUnit.Framework;

namespace TradingStudio.MarketData.Architecture.Tests;

public sealed class ArchitectureTests
{
    private static readonly string[] NeutralProjects =
    [
        "TradingStudio.MarketData.Abstractions",
        "TradingStudio.MarketData.Core",
        "TradingStudio.MarketData.Aggregation",
        "TradingStudio.MarketData.Consumer",
        "TradingStudio.MarketData.Storage",
        "TradingStudio.MarketData.Archive.Parquet",
        "TradingStudio.MarketData.Persistence.DuckDB"
    ];

    [Test]
    public void NeutralProjectsDoNotReferenceLeanOrCtp()
    {
        var sourceRoot = FindMarketDataRoot();
        var forbiddenReferences = new[] { "QuantConnect", "FtdcNet", "CTP" };

        foreach (var project in NeutralProjects)
        {
            var projectPath = Path.Combine(sourceRoot, project, $"{project}.csproj");
            var document = XDocument.Load(projectPath);
            var references = document
                .Descendants()
                .Where(element =>
                    element.Name.LocalName is "ProjectReference" or "PackageReference")
                .Select(element => element.Attribute("Include")?.Value)
                .Where(reference => reference is not null)
                .Cast<string>();

            Assert.That(
                references.Where(reference =>
                    forbiddenReferences.Any(forbidden =>
                        reference.Contains(forbidden, StringComparison.OrdinalIgnoreCase))),
                Is.Empty,
                $"{project} must remain independent from LEAN and CTP.");
        }
    }

    [Test]
    public void CoreOnlyReferencesAbstractions()
    {
        var coreProject = Path.Combine(
            FindMarketDataRoot(),
            "TradingStudio.MarketData.Core",
            "TradingStudio.MarketData.Core.csproj");
        var document = XDocument.Load(coreProject);
        var projectReferences = document
            .Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .Select(element => Path.GetFileNameWithoutExtension(element.Attribute("Include")!.Value));

        Assert.That(projectReferences, Is.EquivalentTo(["TradingStudio.MarketData.Abstractions"]));
    }

    [Test]
    public void CtpTypesAreLimitedToTheAdapterAndItsTool()
    {
        var marketDataRoot = FindMarketDataRoot();
        var violations = Directory
            .EnumerateFiles(marketDataRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
                !path.Contains(
                    $"{Path.DirectorySeparatorChar}TradingStudio.MarketData.Adapters.Ctp{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(
                    $"{Path.DirectorySeparatorChar}simnow-smoke{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(
                    $"{Path.DirectorySeparatorChar}Tests{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(
                    $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase) &&
                File.ReadLines(path).Any(line =>
                    line.Contains("using CTP;", StringComparison.Ordinal) ||
                    line.Contains("ThostFtdc", StringComparison.Ordinal)))
            .ToArray();

        Assert.That(violations, Is.Empty);
    }

    [Test]
    public void WorkerUsesOnlyHighLevelCtpAdapterApi()
    {
        var marketDataRoot = FindMarketDataRoot();
        var workerFiles = Directory.EnumerateFiles(
            Path.Combine(
                marketDataRoot,
                "TradingStudio.MarketData.Worker"),
            "*.cs",
            SearchOption.AllDirectories);

        Assert.That(
            workerFiles
                .Where(path => File.ReadLines(path).Any(line =>
                    line.Contains("using CTP;", StringComparison.Ordinal) ||
                    line.Contains("ThostFtdc", StringComparison.Ordinal)))
                .ToArray(),
            Is.Empty);
    }

    [Test]
    public void CatalogRejectsConflictingInstrumentIdentifiers()
    {
        var catalog = new Core.InstrumentCatalog();
        var key = new Abstractions.InstrumentKey(
            "CN",
            "SHFE",
            "RB",
            "rb2510",
            Abstractions.SecurityType.Future,
            "CNY",
            new DateOnly(2025, 10, 31));

        var definition = new Abstractions.InstrumentDefinition(
            new Abstractions.InstrumentId(1),
            key,
            1m,
            10m,
            1,
            null,
            null,
            []);
        catalog.AddOrUpdate(definition);

        Assert.Throws<InvalidOperationException>(() =>
            catalog.AddOrUpdate(definition with { Id = new Abstractions.InstrumentId(2) }));
    }

    private static string FindMarketDataRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TradingStudio.sln")))
            {
                return Path.Combine(
                    directory.FullName,
                    "src",
                    "Server",
                    "MarketData");
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate the TradingStudio solution root.");
    }
}
