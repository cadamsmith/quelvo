using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>
/// Moves the static files an old-style web project published under <c>wwwroot</c>, at the same relative paths so their
/// URLs stay the same (recipe <c>static-files-wwwroot</c>, ADR 0081).
/// </summary>
/// <remarks>
/// <para>Runs before <c>sdk-style-conversion</c>, while the project file still lists its <c>&lt;Content&gt;</c> items: web
/// publish deployed exactly those, so a file on disk that is not one (<c>*.intellisense.js</c>, <c>-vsdoc.js</c>) was never
/// served in production and stays where it is. A <c>Content</c> item moves when it is a browser asset by extension
/// (styles, scripts, source maps, images, fonts), outside <c>Views</c>, <c>App_Data</c>, <c>App_Start</c> and
/// <c>App_Code</c>. Its <c>Include</c> is rewritten to the new path. Items with a wildcard, a <c>Link</c> or a path outside
/// the project are left alone.</para>
/// <para>Other published files IIS would have served (data files such as <c>.csv</c>, <c>.xml</c>, <c>.txt</c>,
/// <c>.html</c>, <c>.zip</c>) stay outside <c>wwwroot</c> with a note: whether the app reads them from disk or browsers
/// fetched them is a decision. Code that builds paths to moved folders (<c>Server.MapPath</c>) is the <c>server-mappath</c>
/// codemod's job, after this one.</para>
/// <para>Skipped: projects that are not web applications, projects that already have a <c>wwwroot</c> folder, and items
/// whose target already exists (with a note).</para>
/// </remarks>
public sealed partial class StaticFilesWwwrootCodemod : IProjectCodemod
{
    private const string WebApplicationGuid = "349c5851-65df-11da-9384-00065b846f21";
    private const string WebRoot = "wwwroot/";

    /// <summary>What browsers fetch: moved.</summary>
    private static readonly HashSet<string> AssetExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".css", ".js", ".map", ".png", ".jpg", ".jpeg", ".gif", ".ico", ".svg", ".webp", ".bmp",
        ".woff", ".woff2", ".ttf", ".eot", ".otf",
    };

    /// <summary>What ASP.NET handled or never served: neither moved nor noted.</summary>
    private static readonly HashSet<string> ServerExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".config", ".cshtml", ".vbhtml", ".aspx", ".ascx", ".master", ".asax", ".ashx", ".asmx", ".svc", ".edmx", ".tt",
        ".datasource", ".pubxml", ".resx", ".settings", ".sitemap", ".browser", ".skin", ".mdf", ".ldf", ".cs", ".vb",
    };

    private static readonly string[] ServerFolders = ["Views/", "App_Data/", "App_Start/", "App_Code/", "App_GlobalResources/", "Properties/"];

    public string Name => "static-files-wwwroot";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectFile.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        && Load(project.ProjectText) is { } root
        && root.Attribute("Sdk") is null
        && root.Descendants().Any(e => e.Name.LocalName == "ProjectTypeGuids" && e.Value.Contains(WebApplicationGuid, StringComparison.OrdinalIgnoreCase))
        && !project.Files.Keys.Any(k => k.StartsWith(WebRoot, StringComparison.OrdinalIgnoreCase));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var text = project.ProjectText;
        var paths = project.Files.Keys.ToDictionary(k => k.ToLowerInvariant(), k => k, StringComparer.Ordinal);
        var moves = new Dictionary<string, string>(StringComparer.Ordinal);
        var kept = new List<string>();
        var notes = new List<string>();
        var edits = new List<(int Index, int Length, string Text)>();
        foreach (Match item in ContentInclude().Matches(text))
        {
            var include = item.Groups["include"];
            var raw = include.Value;
            var relative = raw.Replace('\\', '/');
            if (raw.Contains('*', StringComparison.Ordinal) || raw.Contains("$(", StringComparison.Ordinal) || relative.StartsWith("../", StringComparison.Ordinal)
                || item.Groups["body"].Value.Contains("<Link>", StringComparison.Ordinal)
                || ServerFolders.Any(f => relative.StartsWith(f, StringComparison.OrdinalIgnoreCase))
                || ServerExtensions.Contains(Path.GetExtension(relative)))
            {
                continue;
            }

            if (!AssetExtensions.Contains(Path.GetExtension(relative)))
            {
                kept.Add(relative);
                continue;
            }

            // The casing on disk, which may differ from the project file's (Windows ignores case).
            if (!paths.TryGetValue(relative.ToLowerInvariant(), out var actual))
            {
                continue;
            }

            var target = WebRoot + actual;
            if (paths.ContainsKey(target.ToLowerInvariant()))
            {
                notes.Add($"{actual} is not moved: {target} already exists.");
                continue;
            }

            moves[actual] = target;
            edits.Add((include.Index, include.Length, "wwwroot\\" + raw));
        }

        if (moves.Count == 0)
        {
            return kept.Count == 0 ? ProjectChanges.None : new ProjectChanges(new Dictionary<string, string?>(), KeptNote(kept));
        }

        foreach (var (index, length, replacement) in edits.OrderByDescending(e => e.Index))
        {
            text = text[..index] + replacement + text[(index + length)..];
        }

        var folders = moves.Keys.Select(p => p.Contains('/', StringComparison.Ordinal) ? p[..(p.IndexOf('/', StringComparison.Ordinal) + 1)] : p)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        notes.Add($"Moved {moves.Count} published static file(s) under wwwroot at the same URLs: {string.Join(", ", folders)}. "
                  + "wwwroot is copied by dotnet publish, not dotnet build: run the app from its publish folder.");
        var unpublished = project.Files.Keys.Count(k => AssetExtensions.Contains(Path.GetExtension(k)) && !moves.ContainsKey(k)
                                                        && folders.Any(f => k.StartsWith(f, StringComparison.OrdinalIgnoreCase) && f.EndsWith('/')));
        if (unpublished > 0)
        {
            notes.Add($"{unpublished} file(s) in those folders were never published (not Content items) and stay where they are, "
                      + "unserved as in production; delete them if nothing uses them.");
        }

        notes.AddRange(KeptNote(kept));
        return new ProjectChanges(new Dictionary<string, string?> { [project.ProjectFile] = text }, notes) { Moves = moves };
    }

    private static List<string> KeptNote(List<string> kept) => kept.Count == 0
        ? []
        : [$"Published files IIS served that stay outside wwwroot, so browsers no longer get them: {string.Join(", ", kept.Take(8))}"
           + (kept.Count > 8 ? $" and {kept.Count - 8} more" : "") + ". Move any that browsers fetched under wwwroot; keep those the app reads from disk "
           + "(see the static-files-wwwroot recipe)."];

    private static XElement? Load(string text)
    {
        try
        {
            return XDocument.Parse(text).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>A <c>&lt;Content Include="..."&gt;</c> item, self-closing or with metadata.</summary>
    [GeneratedRegex(@"<Content\s+Include=""(?<include>[^""]+)""\s*(?:/>|>(?<body>.*?)</Content>)", RegexOptions.Singleline)]
    private static partial Regex ContentInclude();
}
