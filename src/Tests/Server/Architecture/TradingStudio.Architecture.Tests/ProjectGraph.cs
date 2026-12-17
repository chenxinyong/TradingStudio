using System.Xml.Linq;

namespace TradingStudio.Architecture.Tests;

internal sealed record ProjectReference(string Name, string RelativePath);

internal sealed record ProjectInfo(
    string Name,
    string RelativePath,
    IReadOnlyList<ProjectReference> ProjectReferences,
    IReadOnlyList<string> PackageReferences);

internal static class ProjectGraph
{
    public static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "TradingStudio.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Unable to locate the TradingStudio solution root.");
    }

    public static IReadOnlyList<ProjectInfo> Load(string repositoryRoot)
    {
        var sourceRoot = Path.Combine(repositoryRoot, "src");
        return Directory
            .EnumerateFiles(sourceRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => LoadProject(repositoryRoot, path))
            .ToArray();
    }

    public static bool IsBuildOutput(string path)
    {
        var segments = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
        return segments.Any(segment =>
            segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }

    private static ProjectInfo LoadProject(string repositoryRoot, string projectPath)
    {
        var document = XDocument.Load(projectPath);
        var projectDirectory = Path.GetDirectoryName(projectPath)
            ?? throw new InvalidOperationException($"Project path has no directory: {projectPath}");

        var projectReferences = document
            .Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Path.GetFullPath(Path.Combine(
                projectDirectory,
                value!.Replace('\\', Path.DirectorySeparatorChar))))
            .Select(targetPath => new ProjectReference(
                Path.GetFileNameWithoutExtension(targetPath),
                NormalizePath(repositoryRoot, targetPath)))
            .ToArray();

        var packageReferences = document
            .Descendants()
            .Where(element => element.Name.LocalName == "PackageReference")
            .Select(element => element.Attribute("Include")?.Value)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();

        return new ProjectInfo(
            Path.GetFileNameWithoutExtension(projectPath),
            NormalizePath(repositoryRoot, projectPath),
            projectReferences,
            packageReferences);
    }

    private static string NormalizePath(string repositoryRoot, string fullPath) =>
        Path.GetRelativePath(repositoryRoot, fullPath).Replace('\\', '/');
}
