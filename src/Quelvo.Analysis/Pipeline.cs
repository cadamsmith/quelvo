using Quelvo.Core;

namespace Quelvo.Analysis;

/// <summary>Mutable state shared by the analyzers of one scan.</summary>
public sealed class AnalysisContext(string rootPath)
{
    public string RootPath { get; } = Path.GetFullPath(rootPath);

    public List<string> Solutions { get; } = [];

    public List<ProjectInfo> Projects { get; } = [];

    public List<Finding> Findings { get; } = [];

    public List<ActionInfo> Actions { get; } = [];

    public string Relative(string fullPath) =>
        Path.GetRelativePath(RootPath, fullPath).Replace('\\', '/');

    public string Absolute(string relativePath) => Path.Combine(RootPath, relativePath);

    /// <summary>
    /// Enumerates files under the root, skipping build output and tool folders. The pattern ignores case on every OS:
    /// Windows apps name files freely (<c>Site.Master</c>, <c>Index.ASPX</c>) and Linux would otherwise miss them.
    /// </summary>
    public IEnumerable<string> EnumerateFiles(string directory, string pattern)
    {
        if (!Directory.Exists(directory))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(directory, pattern, AllFilesIgnoringCase))
        {
            var segments = Path.GetRelativePath(directory, file).Split(Path.DirectorySeparatorChar);
            if (!segments.Any(s => IgnoredDirectories.Contains(s)))
            {
                yield return file;
            }
        }
    }

    private static readonly EnumerationOptions AllFilesIgnoringCase = new()
    {
        RecurseSubdirectories = true,
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Win32, // as SearchOption.AllDirectories matched: only the casing changes
        AttributesToSkip = FileAttributes.None,
        IgnoreInaccessible = false,
    };

    private static readonly HashSet<string> IgnoredDirectories =
        new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "packages", "node_modules", ".git", ".vs" };
}

/// <summary>One step of the analysis pipeline. Analyzers run in order and may read earlier results.</summary>
public interface IAnalyzer
{
    string Name { get; }

    void Analyze(AnalysisContext context);
}

public sealed class ScanPipeline(IReadOnlyList<IAnalyzer> analyzers)
{
    public static ScanPipeline CreateDefault() => new(
    [
        new ProjectInventoryAnalyzer(),
        new PackageAnalyzer(),
        new LegacyPatternAnalyzer(),
        new LegacyFileAnalyzer(),
        new WebConfigAnalyzer(),
        new ProjectSizeAnalyzer(),
        new ActionListAnalyzer(),
        new BlockerRanker(),
    ]);

    public ScanResult Run(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            throw new DirectoryNotFoundException($"Scan path not found: {rootPath}");
        }

        var context = new AnalysisContext(rootPath);
        foreach (var analyzer in analyzers)
        {
            analyzer.Analyze(context);
        }

        return new ScanResult(
            new Inventory(context.RootPath, [.. context.Solutions], [.. context.Projects]),
            [.. context.Findings])
        {
            Actions = [.. context.Actions],
            Effort = EffortEstimator.Estimate(context.Projects, context.Findings),
        };
    }
}
