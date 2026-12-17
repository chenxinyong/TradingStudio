namespace TradingStudio.Architecture.Tests;

internal static class PlatformArchitectureRules
{
    public static IReadOnlyList<string> FindCrossModuleReferences(IEnumerable<ProjectInfo> projects)
    {
        var violations = new List<string>();
        foreach (var project in projects)
        {
            var module = GetBusinessModule(project.RelativePath);
            if (module is null || IsCompositionHost(project.Name))
            {
                continue;
            }

            foreach (var reference in project.ProjectReferences)
            {
                var targetModule = GetBusinessModule(reference.RelativePath);
                if (targetModule is not null &&
                    !string.Equals(targetModule, module, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(
                        $"{project.Name} ({module}) 不得引用 {reference.Name} ({targetModule})；" +
                        "跨模块协作请通过共享契约、事件或 API，编排放在 *.Host 项目。");
                }
            }
        }

        return violations;
    }

    public static IReadOnlyList<string> FindSharedProjectViolations(IEnumerable<ProjectInfo> projects) =>
        projects
            .Where(project => IsUnder(project.RelativePath, "src/Shared/"))
            .SelectMany(project => project.ProjectReferences
                .Where(reference => !IsUnder(reference.RelativePath, "src/Shared/"))
                .Select(reference =>
                    $"{project.Name} 位于 src/Shared，不得引用 {reference.Name} ({reference.RelativePath})。"))
            .ToArray();

    public static IReadOnlyList<string> FindClientProjectViolations(IEnumerable<ProjectInfo> projects) =>
        projects
            .Where(project => IsUnder(project.RelativePath, "src/Clients/"))
            .SelectMany(project => project.ProjectReferences
                .Where(reference => !IsAllowedClientReference(reference))
                .Select(reference =>
                    $"{project.Name} 位于 src/Clients，只能引用 TradingStudio.Shared.Contracts 或 " +
                    $"src/Clients 下的项目，不得引用 {reference.Name} ({reference.RelativePath})。"))
            .ToArray();

    public static IReadOnlyList<string> FindAgentsLibraryViolations(IEnumerable<ProjectInfo> projects) =>
        projects
            .Where(project =>
                IsUnder(project.RelativePath, "src/Server/Agents/") &&
                (project.Name.Equals("TradingStudio.Agents.Abstractions", StringComparison.Ordinal) ||
                 project.Name.Equals("TradingStudio.Agents.Core", StringComparison.Ordinal)))
            .SelectMany(project => project.ProjectReferences
                .Where(reference =>
                    !IsUnder(reference.RelativePath, "src/Server/Agents/") &&
                    !IsUnder(reference.RelativePath, "src/Shared/"))
                .Select(reference =>
                    $"{project.Name} 不得引用业务模块项目 {reference.Name} ({reference.RelativePath})；" +
                    "Agents.Host 是组合根。"))
            .ToArray();

    public static IReadOnlyList<string> FindAgentStorageAndCtpViolations(IEnumerable<ProjectInfo> projects) =>
        projects
            .Where(project => IsUnder(project.RelativePath, "src/Server/Agents/"))
            .SelectMany(project =>
            {
                var violations = new List<string>();
                foreach (var reference in project.ProjectReferences)
                {
                    if (IsVendorImplementationProject(reference.Name))
                    {
                        violations.Add($"{project.Name} 不得引用供应商实现项目 {reference.Name}。");
                    }
                }

                foreach (var package in project.PackageReferences)
                {
                    if (TryGetVendorProvider(package, out _))
                    {
                        violations.Add($"{project.Name} 不得直接引用供应商包 {package}。");
                    }
                }

                return violations;
            })
            .ToArray();

    public static IReadOnlyList<string> FindVendorPackageViolations(IEnumerable<ProjectInfo> projects)
    {
        var violations = new List<string>();
        foreach (var project in projects)
        {
            foreach (var package in project.PackageReferences)
            {
                if (TryGetVendorProvider(package, out var provider) &&
                    !IsOwningProject(project.Name, provider))
                {
                    violations.Add(
                        $"{project.Name} 引用了供应商包 {package}；" +
                        $"{provider} 包只能出现在对应适配器/存储项目中。");
                }
            }
        }

        return violations;
    }

    public static string? GetBusinessModule(string relativePath)
    {
        const string serverPrefix = "src/Server/";
        if (!IsUnder(relativePath, serverPrefix))
        {
            return null;
        }

        var remainder = relativePath[serverPrefix.Length..];
        var separatorIndex = remainder.IndexOf('/');
        if (separatorIndex <= 0)
        {
            return null;
        }

        var module = remainder[..separatorIndex];
        return module.Equals("Tooling", StringComparison.OrdinalIgnoreCase) ? null : module;
    }

    public static bool IsCompositionHost(string projectName) =>
        projectName.EndsWith(".Host", StringComparison.OrdinalIgnoreCase);

    public static bool IsUnder(string relativePath, string prefix) =>
        relativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    public static bool TryGetVendorProvider(string packageName, out string provider)
    {
        if (packageName.StartsWith("FtdcNet", StringComparison.OrdinalIgnoreCase))
        {
            provider = "CTP";
            return true;
        }

        if (packageName.StartsWith("DuckDB", StringComparison.OrdinalIgnoreCase))
        {
            provider = "DuckDB";
            return true;
        }

        if (packageName.StartsWith("Parquet", StringComparison.OrdinalIgnoreCase))
        {
            provider = "Parquet";
            return true;
        }

        provider = string.Empty;
        return false;
    }

    public static bool IsOwningProject(string projectName, string provider) => provider switch
    {
        "CTP" => projectName.EndsWith(".Adapters.Ctp", StringComparison.OrdinalIgnoreCase),
        "DuckDB" => projectName.EndsWith(".Persistence.DuckDB", StringComparison.OrdinalIgnoreCase),
        "Parquet" => projectName.EndsWith(".Archive.Parquet", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static bool IsAllowedClientReference(ProjectReference reference) =>
        IsUnder(reference.RelativePath, "src/Clients/") ||
        reference.Name.Equals("TradingStudio.Shared.Contracts", StringComparison.OrdinalIgnoreCase);

    private static bool IsVendorImplementationProject(string projectName) =>
        projectName.Contains(".Adapters.Ctp", StringComparison.OrdinalIgnoreCase) ||
        projectName.Contains(".Persistence.DuckDB", StringComparison.OrdinalIgnoreCase) ||
        projectName.Contains(".Archive.Parquet", StringComparison.OrdinalIgnoreCase);
}
