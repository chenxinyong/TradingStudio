using NUnit.Framework;

namespace TradingStudio.Architecture.Tests;

public sealed class PlatformArchitectureTests
{
    [Test]
    public void RepositoryGraphContainsExpectedProjects()
    {
        var projectNames = LoadProjects().Select(project => project.Name).ToArray();

        Assert.That(projectNames, Has.Member("TradingStudio.MarketData.Worker"));
        Assert.That(projectNames, Has.Member("TradingStudio.MarketData.Adapters.Ctp"));
        Assert.That(projectNames, Has.Member("TradingStudio.Agents.Host"));
        Assert.That(projectNames, Has.Member("TradingStudio.Risk.Core"));
    }

    [Test]
    public void BusinessModulesDoNotReferenceEachOther()
    {
        var violations = PlatformArchitectureRules.FindCrossModuleReferences(LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void SharedProjectsOnlyReferenceSharedProjects()
    {
        var violations = PlatformArchitectureRules.FindSharedProjectViolations(LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void ClientProjectsOnlyReferenceSharedContractsOrClientProjects()
    {
        var violations = PlatformArchitectureRules.FindClientProjectViolations(LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void AgentsLibrariesDoNotReferenceOtherBusinessModules()
    {
        var violations = PlatformArchitectureRules.FindAgentsLibraryViolations(LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void AgentProjectsDoNotReferenceStorageOrBrokerImplementations()
    {
        var violations = PlatformArchitectureRules.FindAgentStorageAndCtpViolations(LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void VendorSdkPackagesStayInOwningProjects()
    {
        var violations = PlatformArchitectureRules.FindVendorPackageViolations(LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void VendorSdkImportsStayInOwningProjects()
    {
        var repositoryRoot = ProjectGraph.FindRepositoryRoot();
        var violations = FindVendorImportViolations(repositoryRoot, LoadProjects());

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void CrossModuleRuleReportsDirectReference()
    {
        var source = Project(
            "TradingStudio.Strategy.Core",
            "src/Server/Strategy",
            [Reference("TradingStudio.MarketData.Core", "src/Server/MarketData")]);

        var violations = PlatformArchitectureRules.FindCrossModuleReferences([source]);

        Assert.That(violations, Has.Count.EqualTo(1), Format(violations));
    }

    [Test]
    public void CrossModuleRuleAllowsCompositionHost()
    {
        var host = Project(
            "TradingStudio.Agents.Host",
            "src/Server/Agents",
            [
                Reference("TradingStudio.Agents.Core", "src/Server/Agents"),
                Reference("TradingStudio.MarketData.Core", "src/Server/MarketData")
            ]);

        var violations = PlatformArchitectureRules.FindCrossModuleReferences([host]);

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void SharedRuleReportsExternalReference()
    {
        var shared = Project(
            "TradingStudio.Shared.Contracts",
            "src/Shared",
            [Reference("TradingStudio.MarketData.Core", "src/Server/MarketData")]);

        var violations = PlatformArchitectureRules.FindSharedProjectViolations([shared]);

        Assert.That(violations, Has.Count.EqualTo(1), Format(violations));
    }

    [Test]
    public void ClientRuleReportsServerModuleReference()
    {
        var client = Project(
            "TradingStudio.Client.Wpf",
            "src/Clients/desktop",
            [Reference("TradingStudio.MarketData.Api", "src/Server/MarketData")]);

        var violations = PlatformArchitectureRules.FindClientProjectViolations([client]);

        Assert.That(violations, Has.Count.EqualTo(1), Format(violations));
    }

    [Test]
    public void ClientRuleAllowsSharedContractsAndClientProjects()
    {
        var client = Project(
            "TradingStudio.Client.Cli",
            "src/Clients/cli",
            [
                Reference("TradingStudio.Shared.Contracts", "src/Shared"),
                Reference("TradingStudio.Client.ApiClient", "src/Clients/shared")
            ]);

        var violations = PlatformArchitectureRules.FindClientProjectViolations([client]);

        Assert.That(violations, Is.Empty, Format(violations));
    }

    [Test]
    public void AgentsLibraryRuleReportsBusinessModuleReference()
    {
        var core = Project(
            "TradingStudio.Agents.Core",
            "src/Server/Agents",
            [Reference("TradingStudio.MarketData.Core", "src/Server/MarketData")]);

        var violations = PlatformArchitectureRules.FindAgentsLibraryViolations([core]);

        Assert.That(violations, Has.Count.EqualTo(1), Format(violations));
    }

    [Test]
    public void AgentStorageRuleReportsVendorImplementationAndPackage()
    {
        var host = Project(
            "TradingStudio.Agents.Host",
            "src/Server/Agents",
            [Reference("TradingStudio.MarketData.Persistence.DuckDB", "src/Server/MarketData")],
            ["FtdcNet.CTP"]);

        var violations = PlatformArchitectureRules.FindAgentStorageAndCtpViolations([host]);

        Assert.That(violations, Has.Count.EqualTo(2), Format(violations));
    }

    [Test]
    public void VendorPackageRuleReportsMisplacedPackage()
    {
        var core = Project(
            "TradingStudio.MarketData.Core",
            "src/Server/MarketData",
            packages: ["DuckDB.NET.Data.Full"]);

        var violations = PlatformArchitectureRules.FindVendorPackageViolations([core]);

        Assert.That(violations, Has.Count.EqualTo(1), Format(violations));
    }

    [Test]
    public void VendorPackageRuleAllowsOwningProject()
    {
        var persistence = Project(
            "TradingStudio.MarketData.Persistence.DuckDB",
            "src/Server/MarketData",
            packages: ["DuckDB.NET.Data.Full"]);

        var violations = PlatformArchitectureRules.FindVendorPackageViolations([persistence]);

        Assert.That(violations, Is.Empty, Format(violations));
    }

    private static IReadOnlyList<ProjectInfo> LoadProjects() =>
        ProjectGraph.Load(ProjectGraph.FindRepositoryRoot());

    private static string Format(IReadOnlyList<string> violations) =>
        string.Join(Environment.NewLine, violations);

    private static ProjectInfo Project(
        string name,
        string relativeDirectory,
        ProjectReference[]? references = null,
        string[]? packages = null) =>
        new(
            name,
            $"{relativeDirectory}/{name}/{name}.csproj",
            references ?? [],
            packages ?? []);

    private static ProjectReference Reference(string name, string relativeDirectory) =>
        new(name, $"{relativeDirectory}/{name}/{name}.csproj");

    private static IReadOnlyList<string> FindVendorImportViolations(
        string repositoryRoot,
        IReadOnlyList<ProjectInfo> projects)
    {
        var projectsByDirectory = projects.ToDictionary(
            project => Path.GetDirectoryName(Path.Combine(
                repositoryRoot,
                project.RelativePath.Replace('/', Path.DirectorySeparatorChar)))!,
            project => project,
            StringComparer.OrdinalIgnoreCase);

        var violations = new List<string>();
        var sourceRoot = Path.Combine(repositoryRoot, "src");
        foreach (var file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (ProjectGraph.IsBuildOutput(file))
            {
                continue;
            }

            var relativePath = Path.GetRelativePath(repositoryRoot, file).Replace('\\', '/');
            if (PlatformArchitectureRules.IsUnder(relativePath, "src/Tests/"))
            {
                continue;
            }

            var owner = FindOwningProject(file, projectsByDirectory);
            if (owner is null)
            {
                continue;
            }

            foreach (var line in File.ReadLines(file))
            {
                var provider = DetectVendorProvider(line);
                if (provider is null || PlatformArchitectureRules.IsOwningProject(owner.Name, provider))
                {
                    continue;
                }

                violations.Add(
                    $"{relativePath} 位于 {owner.Name}，使用了 {provider} 供应商类型；" +
                    "只允许出现在对应适配器/存储项目中。");
                break;
            }
        }

        return violations;
    }

    private static ProjectInfo? FindOwningProject(
        string filePath,
        IReadOnlyDictionary<string, ProjectInfo> projectsByDirectory)
    {
        var directory = Path.GetDirectoryName(filePath);
        while (directory is not null)
        {
            if (projectsByDirectory.TryGetValue(directory, out var project))
            {
                return project;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return null;
    }

    private static string? DetectVendorProvider(string line)
    {
        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("using CTP;", StringComparison.Ordinal) ||
            line.Contains("ThostFtdc", StringComparison.Ordinal))
        {
            return "CTP";
        }

        if (trimmed.StartsWith("using DuckDB", StringComparison.Ordinal))
        {
            return "DuckDB";
        }

        if (trimmed.StartsWith("using Parquet", StringComparison.Ordinal))
        {
            return "Parquet";
        }

        return null;
    }
}
