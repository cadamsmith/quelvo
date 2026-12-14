using System.Xml;
using System.Xml.Linq;

namespace Quelvo.Codemods;

/// <summary>One codemod as a pipeline runs it: file by file, or project by project.</summary>
public sealed record CodemodStep(string Name, ICodemod? FileCodemod, IProjectCodemod? ProjectCodemod)
{
    public static CodemodStep Of(ICodemod codemod) => new(codemod.Name, codemod, null);

    public static CodemodStep Of(IProjectCodemod codemod) => new(codemod.Name, null, codemod);
}

/// <summary>A codemod that threw, or that changed something when applied to its own output.</summary>
public sealed record CheckFailure(string Codemod, string Path, string Kind, string Detail)
{
    public const string NotIdempotent = "not-idempotent";
    public const string Threw = "threw";
}

/// <summary>A note a project codemod left for a person to look at, with the project it is about.</summary>
public sealed record CodemodNote(string Codemod, string Project, string Text);

/// <summary>
/// What one codemod did across a tree. <see cref="Applicable"/> counts the files or projects it accepted,
/// <see cref="Changed"/> those it changed. A step that changed nothing tested nothing; reports show it.
/// </summary>
public sealed record StepResult(string Codemod, int Applicable, int Changed, int Notes, IReadOnlyList<CheckFailure> Failures);

/// <summary>One step's output: the tree after it, its counts, the notes it left, and the files it moved (tree paths, in order).</summary>
public sealed record StepRun(SortedDictionary<string, string> Tree, StepResult Result, IReadOnlyList<CodemodNote> Notes)
{
    public IReadOnlyList<(string From, string To)> Moves { get; init; } = [];
}

/// <summary>A whole pipeline's output: the final tree, one result per step, and every note in step order.</summary>
public sealed record PipelineRun(SortedDictionary<string, string> Tree, IReadOnlyList<StepResult> Steps, IReadOnlyList<CodemodNote> Notes)
{
    public IReadOnlyList<CheckFailure> Failures => [.. Steps.SelectMany(s => s.Failures)];

    /// <summary>
    /// Every file the run moved, from its path in the input tree to its path in <see cref="Tree"/>, so the caller can
    /// move the bytes (<c>SourceTree.Write</c>) instead of writing a binary file's empty text.
    /// </summary>
    public IReadOnlyDictionary<string, string> Moves { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Runs codemods over a whole tree held in memory: every file by relative path with '/' separators. An empty string
/// marks a binary file, which file codemods never see. Pure, like the codemods: the caller loads and writes the tree.
/// Each result is applied once more to check it is a fixed point; a codemod that throws on one file is recorded and the
/// run goes on.
/// </summary>
public static class CodemodPipeline
{
    /// <summary>Every codemod, in the order a migration runs them: project format first, then code.</summary>
    public static IReadOnlyList<CodemodStep> Default { get; } =
    [
        CodemodStep.Of(new StaticFilesWwwrootCodemod()),
        CodemodStep.Of(new SdkStyleConversionCodemod()),
        CodemodStep.Of(new PackageMapCodemod()),
        CodemodStep.Of(new UnusedPackageDropCodemod()),
        CodemodStep.Of(new DynamicDataNotMigratedCodemod()), // early, so later codemods see the commented registration (ADR 0224)
        CodemodStep.Of(new TfmBumpCodemod()),
        CodemodStep.Of(new NlsGlobalizationCodemod()),
        CodemodStep.Of(new LangVersionFloorCodemod()),
        CodemodStep.Of(new BinaryFormatterCompatCodemod()),
        CodemodStep.Of(new AspNetCoreFrameworkReferenceCodemod()),
        CodemodStep.Of(new HttpAbstractionsCodemod()),
        CodemodStep.Of(new HttpModuleMiddlewareCodemod()),
        CodemodStep.Of(new HttpContextCurrentAccessorCodemod()),
        CodemodStep.Of(new DependencyResolverCurrentCodemod()),
        CodemodStep.Of(new RequestMembersCodemod()),
        CodemodStep.Of(new HtmlStringCodemod()),
        CodemodStep.Of(new HttpExceptionShimCodemod()),
        CodemodStep.Of(new UrlTokenShimCodemod()),
        CodemodStep.Of(new AzureStorageApmCodemod()),
        CodemodStep.Of(new AzureStorageSyncShimCodemod()),
        CodemodStep.Of(new FormsSignInCodemod()),
        CodemodStep.Of(new OwinAuthenticationCallsCodemod()),
        CodemodStep.Of(new JavaScriptSerializerCodemod()),
        CodemodStep.Of(new HttpRuntimeCacheCodemod()),
        CodemodStep.Of(new SystemWebCachingShimCodemod()),
        CodemodStep.Of(new LogicalCallDataCodemod()),
        CodemodStep.Of(new NamespacePackagesCodemod()),
        CodemodStep.Of(new WcfClientConfigConstructorsCodemod()),
        CodemodStep.Of(new AllowHtmlDropCodemod()),
        CodemodStep.Of(new ElmahRaiseErrorCodemod()),
        CodemodStep.Of(new SessionStateAttributeCodemod()),
        CodemodStep.Of(new PostedFileFormFileCodemod()),
        CodemodStep.Of(new MvcHtmlHelpersCodemod()),
        CodemodStep.Of(new MvcCheckBoxListShimCodemod()),
        CodemodStep.Of(new HtmlTextWriterShimCodemod()),
        CodemodStep.Of(new MvcApiMovesCodemod()),
        CodemodStep.Of(new UrlHelperInterfaceCodemod()),
        CodemodStep.Of(new OutputCacheResponseCacheCodemod()),
        CodemodStep.Of(new HtmlStringWriteToCodemod()),
        CodemodStep.Of(new RequestContextHttpContextCodemod()), // before route-value-dictionary, so it can move the using (ADR 0214)
        CodemodStep.Of(new RouteValueDictionaryCodemod()),
        CodemodStep.Of(new ActionResultExecuteCodemod()),
        CodemodStep.Of(new AuthorizeAttributeFilterCodemod()),
        CodemodStep.Of(new FilterAttributeFilterCodemod()),
        CodemodStep.Of(new FilterContextMembersCodemod()), // after the filters' context types are ASP.NET Core's
        CodemodStep.Of(new ControllerOnExceptionCodemod()),
        CodemodStep.Of(new UrlHelperFactoryCodemod()), // after request-context-httpcontext makes its argument an HttpContext
        CodemodStep.Of(new ClientValidationCodemod()),
        CodemodStep.Of(new WebApi2ControllerCodemod()),
        CodemodStep.Of(new GlobalAsaxProgramCodemod()),
        CodemodStep.Of(new HttpHandlerEndpointCodemod()),
        CodemodStep.Of(new ResponseMembersCodemod()),
        CodemodStep.Of(new ResponseCookieShimCodemod()),
        CodemodStep.Of(new CapturedHttpContextCodemod()),
        CodemodStep.Of(new NonControllerCodemod()),
        CodemodStep.Of(new ActionLinkNamedArgumentsCodemod()),
        CodemodStep.Of(new WebConfigToAppSettingsCodemod()),
        CodemodStep.Of((IProjectCodemod)new ConfigurationInjectionCodemod()),
        CodemodStep.Of(new ConfigurationStaticAccessorCodemod()),
        CodemodStep.Of(new Ef6EdmxProviderCodemod()), // before configuration-package: its holder names IConfiguration (ADR 0188)
        CodemodStep.Of(new SmtpClientSettingsCodemod()), // likewise, and before middleware-holder-setup (ADR 0191)
        CodemodStep.Of(new Ef6ContextConnectionCodemod()), // before connection-string-settings, which rewrites its read (ADR 0238)
        CodemodStep.Of(new ConnectionStringSettingsCodemod()), // likewise (ADR 0235)
        CodemodStep.Of(new MiddlewareHolderSetupCodemod()), // after every holder is written (ADR 0190)
        CodemodStep.Of(new ConfigurationPackageCodemod()),
        CodemodStep.Of(new Ef6ContextConfigurationCodemod()),
        CodemodStep.Of(new Ef6EdmxConnectionStringsCodemod()),
        CodemodStep.Of(new ConfigurationHolderSetupCodemod()),
        CodemodStep.Of(new TestConfigurationCodemod()), // ADR 0237: after every holder is written
        CodemodStep.Of(new ProviderRegistrationsCodemod()), // ADR 0237
        CodemodStep.Of(new ServicesHolderSetupCodemod()),
        CodemodStep.Of(new ViewImportsCodemod()),
        CodemodStep.Of(new WebGridShimCodemod()), // after the views get their _ViewImports.cshtml (ADR 0230)
        CodemodStep.Of(new ToHtmlStringShimCodemod()), // likewise
        CodemodStep.Of(new EnumDropDownListShimCodemod()), // likewise
        CodemodStep.Of(new HtmlHelperFactoryCodemod()), // ADR 0236
        CodemodStep.Of(new PartialAsyncCodemod()),
        CodemodStep.Of(new ConditionalBooleanAttributeCodemod()),
        CodemodStep.Of(new RazorHelperLocalFunctionCodemod()),
        CodemodStep.Of(new RazorCodeBlockVerbatimNamesCodemod()),
        CodemodStep.Of(new ViewRequestMembersCodemod()),
        CodemodStep.Of(new ViewBeginFormCodemod()),
        CodemodStep.Of(new ViewConfigurationCodemod()),
        CodemodStep.Of(new SessionTypedAccessCodemod()),
        CodemodStep.Of(new ServerMapPathCodemod()),
        CodemodStep.Of(new HostingEnvironmentStaticAccessorCodemod()),
        CodemodStep.Of(new SystemWebHostingShimCodemod()), // after the accessor takes MapPath and the paths (ADR 0211)
        CodemodStep.Of(new ChildActionViewComponentCodemod()),
        CodemodStep.Of(new GoneNamespaceUsingsCodemod()),
    ];

    /// <summary>
    /// <see cref="Default"/>, with each of <paramref name="ported"/> (an internal package ported and published at a new
    /// version) moved to that version by <c>package-map</c>, ahead of its default map (ADR 0102).
    /// </summary>
    public static IReadOnlyList<CodemodStep> WithPackages(IReadOnlyList<(string Id, string Version)> ported) =>
        ported.Count == 0
            ? Default
            : [.. Default.Select(step => step.Name == "package-map"
                ? CodemodStep.Of(new PackageMapCodemod([.. ported.Select(p => new PackageMapping([p.Id], p.Id, p.Version)), .. PackageMapCodemod.DefaultMap]))
                : step)];

    /// <summary>Runs <paramref name="steps"/> in order, each on the previous one's output.</summary>
    public static PipelineRun Run(IReadOnlyDictionary<string, string> tree, IReadOnlyList<CodemodStep> steps)
    {
        var current = new SortedDictionary<string, string>(tree.ToDictionary(), StringComparer.Ordinal);
        var results = new List<StepResult>();
        var notes = new List<CodemodNote>();
        var moves = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var step in steps)
        {
            var run = RunStep(current, step);
            current = run.Tree;
            results.Add(run.Result);
            notes.AddRange(run.Notes);
            foreach (var (from, to) in run.Moves)
            {
                // A file moved twice keeps its first origin.
                var origin = moves.FirstOrDefault(m => m.Value == from).Key ?? from;
                moves[origin] = to;
            }
        }

        return new PipelineRun(current, results, notes) { Moves = moves };
    }

    /// <summary>Runs one codemod over every file or project in <paramref name="tree"/> and checks each result is a fixed point.</summary>
    public static StepRun RunStep(IReadOnlyDictionary<string, string> tree, CodemodStep step)
    {
        var next = new SortedDictionary<string, string>(tree.ToDictionary(), StringComparer.Ordinal);
        var failures = new List<CheckFailure>();
        var notes = new List<CodemodNote>();
        var moves = new List<(string From, string To)>();
        int applicable = 0, changed = 0;

        if (step.FileCodemod is { } fileCodemod)
        {
            foreach (var (path, content) in tree)
            {
                if (content.Length == 0)
                {
                    continue;
                }

                try
                {
                    var file = new CodemodFile(path, content);
                    if (!fileCodemod.CanApply(file))
                    {
                        continue;
                    }

                    applicable++;
                    var once = fileCodemod.Apply(file);
                    if (!string.Equals(once.Content, content, StringComparison.Ordinal))
                    {
                        changed++;
                        next[path] = once.Content;
                    }

                    if (fileCodemod.CanApply(once)
                        && fileCodemod.Apply(once) is var twice
                        && !string.Equals(twice.Content, once.Content, StringComparison.Ordinal))
                    {
                        failures.Add(new CheckFailure(step.Name, path, CheckFailure.NotIdempotent, FirstDifference(once.Content, twice.Content)));
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failures.Add(new CheckFailure(step.Name, path, CheckFailure.Threw, $"{ex.GetType().Name}: {ex.Message}"));
                }
            }
        }
        else if (step.ProjectCodemod is { } projectCodemod)
        {
            foreach (var projectPath in tree.Keys.Where(IsProjectFile))
            {
                try
                {
                    // Built from the tree as it stands, so an earlier project's changes are visible to later ones.
                    var snapshot = Snapshot(next, projectPath, out var folder);
                    if (!projectCodemod.CanApply(snapshot))
                    {
                        continue;
                    }

                    applicable++;
                    var changes = projectCodemod.Apply(snapshot);
                    notes.AddRange(changes.Notes.Select(text => new CodemodNote(step.Name, projectPath, text)));
                    if (changes.IsEmpty)
                    {
                        continue;
                    }

                    changed++;
                    foreach (var (from, to) in changes.Moves)
                    {
                        if (next.Remove(folder + from, out var moved))
                        {
                            next[folder + to] = moved;
                            moves.Add((folder + from, folder + to));
                        }
                    }

                    foreach (var (relative, content) in changes.Files)
                    {
                        if (content is null)
                        {
                            next.Remove(folder + relative);
                        }
                        else
                        {
                            next[folder + relative] = content;
                        }
                    }

                    var after = Snapshot(next, projectPath, out _);
                    if (projectCodemod.CanApply(after) && projectCodemod.Apply(after) is { IsEmpty: false } again)
                    {
                        failures.Add(new CheckFailure(
                            step.Name, projectPath, CheckFailure.NotIdempotent,
                            "changed again: " + string.Join(", ", again.Files.Keys.Concat(again.Moves.Keys).Order(StringComparer.Ordinal))));
                    }
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    failures.Add(new CheckFailure(step.Name, projectPath, CheckFailure.Threw, $"{ex.GetType().Name}: {ex.Message}"));
                }
            }
        }

        return new StepRun(next, new StepResult(step.Name, applicable, changed, notes.Count, failures), notes) { Moves = moves };
    }

    public static bool IsProjectFile(string path) =>
        path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase);

    private static ProjectSnapshot Snapshot(IReadOnlyDictionary<string, string> tree, string projectPath, out string folder)
    {
        var snapshot = FolderSnapshot(tree, projectPath, out var own);
        folder = own;
        var referenced = ProjectReferences(snapshot.ProjectText)
            .Select(include => ResolveReference(tree, own, include))
            .OfType<string>()
            .Where(path => !string.Equals(path, projectPath, StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        return referenced.Count == 0
            ? snapshot
            : snapshot with { References = [.. referenced.Select(path => FolderSnapshot(tree, path, out _))] };
    }

    private static ProjectSnapshot FolderSnapshot(IReadOnlyDictionary<string, string> tree, string projectPath, out string folder)
    {
        var slash = projectPath.LastIndexOf('/');
        var prefix = slash < 0 ? "" : projectPath[..(slash + 1)];
        folder = prefix;
        var files = tree
            .Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(kv => kv.Key[prefix.Length..], kv => kv.Value, StringComparer.Ordinal);
        return new ProjectSnapshot(projectPath[prefix.Length..], files);
    }

    /// <summary>The <c>Include</c> of every <c>&lt;ProjectReference&gt;</c> in a project file, as written.</summary>
    private static IEnumerable<string> ProjectReferences(string projectText)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(projectText);
        }
        catch (XmlException)
        {
            yield break;
        }

        foreach (var item in document.Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
        {
            if (item.Attribute("Include")?.Value is { Length: > 0 } include)
            {
                yield return include;
            }
        }
    }

    /// <summary>
    /// The tree path a <c>&lt;ProjectReference Include&gt;</c> written in <paramref name="folder"/> points at, or null when
    /// it leaves the tree, uses an MSBuild property, or names no project in it. Exact case first, then any case, since
    /// Windows projects often differ from the disk in case.
    /// </summary>
    private static string? ResolveReference(IReadOnlyDictionary<string, string> tree, string folder, string include)
    {
        if (include.Contains("$(", StringComparison.Ordinal))
        {
            return null;
        }

        var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in include.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }

        var path = string.Join('/', parts);
        if (tree.ContainsKey(path))
        {
            return path;
        }

        var matches = tree.Keys.Where(k => IsProjectFile(k) && string.Equals(k, path, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>Where two texts first differ, by line, so a failure can be found without diffing by hand.</summary>
    private static string FirstDifference(string once, string twice)
    {
        var a = once.Split('\n');
        var b = twice.Split('\n');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var left = i < a.Length ? a[i].TrimEnd('\r') : "<end>";
            var right = i < b.Length ? b[i].TrimEnd('\r') : "<end>";
            if (!string.Equals(left, right, StringComparison.Ordinal))
            {
                return $"line {i + 1}: \"{Clip(left)}\" became \"{Clip(right)}\"";
            }
        }

        return "line endings or trailing text differ";
    }

    private static string Clip(string line) => line.Length <= 160 ? line.Trim() : line.Trim()[..160] + "…";
}
