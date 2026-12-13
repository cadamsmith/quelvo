using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Quelvo.Core;

namespace Quelvo.Evals;

/// <summary>Compiles what <c>dotnet build</c> skipped. Behind an interface so runner tests need no SDK.</summary>
public interface IHiddenErrorCompiler
{
    /// <param name="buildErrors">The failed build's errors, paths relative to <paramref name="appFolder"/>.</param>
    Task<HiddenCompile> CompileAsync(string appFolder, IReadOnlyList<BuildError> buildErrors, CancellationToken cancellationToken = default);
}

/// <summary>
/// MSBuild skips a project whose reference failed to build, so the eval's errors stop at the first failed layer (ADR 0199).
/// This loads each solution in Roslyn's <see cref="MSBuildWorkspace"/>, where a project reference is the referenced
/// project's compilation, errors and all, and compiles every project behind a failed one. Its errors are a measurement:
/// they never decide whether the entry built. On the failed projects themselves it compares its C# errors with
/// <c>dotnet build</c>'s, so a reader can see how far the two agree.
/// </summary>
/// <remarks>Run after a build, so the projects are restored. Source generators run; analyzers do not.</remarks>
public sealed class RoslynHiddenErrorCompiler : IHiddenErrorCompiler
{
    /// <summary>The properties the eval's builds set (ADRs 0150, 0167), so projects load as they were built.</summary>
    private static readonly Dictionary<string, string> Properties = new(StringComparer.Ordinal)
    {
        ["NuGetAudit"] = "false",
        ["WarningsNotAsErrors"] = "NU1701",
    };

    public async Task<HiddenCompile> CompileAsync(string appFolder, IReadOnlyList<BuildError> buildErrors, CancellationToken cancellationToken = default)
    {
        // A multi-targeted project's errors name it as "P.csproj::TargetFramework=net10.0"; the workspace names the file.
        buildErrors = [.. buildErrors.Select(e => e.Project is { } p && p.Contains("::", StringComparison.Ordinal) ? e with { Project = p[..p.IndexOf("::", StringComparison.Ordinal)] } : e)];
        var failed = buildErrors.Select(e => e.Project).OfType<string>().Where(IsProjectFile).ToHashSet(StringComparer.Ordinal);
        var hiddenErrors = new HashSet<BuildError>();
        var hiddenProjects = new HashSet<string>(StringComparer.Ordinal);
        var checkedErrors = buildErrors.Where(e => e.Project is { } p && failed.Contains(p) && e.Code.StartsWith("CS", StringComparison.Ordinal)).ToHashSet();
        var found = new HashSet<BuildError>();
        var notLoaded = new SortedSet<string>(StringComparer.Ordinal);
        var testProjects = new HashSet<string>(StringComparer.Ordinal);
        var systemWebErrors = new Dictionary<BuildError, string>();
        var unreferencedErrors = new Dictionary<BuildError, string>();

        // Each project once, in the first solution that has it failed or hidden (#59). Where an error could sit on either
        // of two equal declarations (CS0102 in two views' '<invalid-global-code>'), csc picks one by the order it binds
        // them, which changes from one compilation to the next: compiled again for a second solution, the same error
        // could come back at the other place and count twice.
        var compiled = new HashSet<string>(StringComparer.Ordinal);

        foreach (var solutionPath in DotnetBuilder.Solutions(appFolder).Select(s => Path.Combine(appFolder, s)))
        {
            using var workspace = MSBuildWorkspace.Create(Properties);
            Solution solution;
            try
            {
                solution = await workspace.OpenSolutionAsync(solutionPath, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                notLoaded.Add($"{Relative(appFolder, solutionPath)}: {ex.Message}");
                continue;
            }

            // The workspace reports MSBuild's warnings as failures too, so a project counts as not loaded only when the
            // solution lists it and the workspace has no project for it.
            var loaded = solution.Projects.Select(p => p.FilePath).OfType<string>().Select(Path.GetFullPath).ToHashSet(StringComparer.Ordinal);
            foreach (var listed in ListedProjects(solutionPath).Where(p => !loaded.Contains(p) && File.Exists(p)))
            {
                var path = Relative(appFolder, listed);
                var why = workspace.Diagnostics.FirstOrDefault(d => d.Kind == WorkspaceDiagnosticKind.Failure && d.Message.Contains(listed, StringComparison.Ordinal))?.Message;
                notLoaded.Add(why is null ? path : $"{path}: {why}");
            }

            var byPath = solution.Projects.Where(p => p.FilePath is not null)
                .GroupBy(p => Relative(appFolder, p.FilePath!))
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var graph = solution.GetProjectDependencyGraph();
            foreach (var (path, projects) in byPath)
            {
                var isFailed = failed.Contains(path);
                var isHidden = !isFailed && projects.Any(p => graph.GetProjectsThatThisProjectTransitivelyDependsOn(p.Id)
                    .Select(solution.GetProject).Any(d => d?.FilePath is { } dependency && failed.Contains(Relative(appFolder, dependency))));
                if (!isFailed && !isHidden || !compiled.Add(path))
                {
                    continue;
                }

                if (IsTest(Path.Combine(appFolder, path)))
                {
                    testProjects.Add(path);
                }

                var errors = new HashSet<BuildError>();
                foreach (var project in projects)
                {
                    if (await project.GetCompilationAsync(cancellationToken).ConfigureAwait(false) is not { } compilation)
                    {
                        continue;
                    }

                    var diagnostics = compilation.GetDiagnostics(cancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
                    foreach (var diagnostic in diagnostics)
                    {
                        errors.Add(ToError(appFolder, path, diagnostic));
                    }

                    var through = diagnostics.Where(d => d.Id is "CS7069" or "CS0012").ToList();
                    if (through.Count > 0 && !diagnostics.Any(d => d.Id == "CS0518"))
                    {
                        // Counted once per error, as the errors are: a project with several target frameworks compiles twice.
                        foreach (var diagnostic in through)
                        {
                            var error = ToError(appFolder, path, diagnostic);
                            var traced = diagnostic.Id == "CS7069" ? systemWebErrors : unreferencedErrors;
                            if (!traced.ContainsKey(error))
                            {
                                // CS0012 names the assembly it needs (ADR 0213); CS7069 always needs System.Web.
                                var needs = diagnostic.Id == "CS7069" ? "System.Web" : NeededAssembly(diagnostic.GetMessage());
                                traced[error] = Through(appFolder, compilation, diagnostic, needs);
                            }
                        }
                    }
                }

                // No core library: a project still on .NET Framework, whose reference assemblies aren't on this machine
                // (MSB3644 in the build). Every type would be an error, so it is listed, not counted.
                if (errors.Any(e => e.Code == "CS0518"))
                {
                    notLoaded.Add($"{path}: no framework reference assemblies here (CS0518)");
                    continue;
                }

                if (isHidden)
                {
                    hiddenProjects.Add(path);
                    hiddenErrors.UnionWith(errors);
                }
                else
                {
                    found.UnionWith(errors.Where(e => e.Code.StartsWith("CS", StringComparison.Ordinal)));
                }
            }
        }

        var matched = checkedErrors.Count(found.Contains);
        // csc stops before method bodies once a project has declaration errors; their errors count as hidden too.
        var extra = found.Where(e => !checkedErrors.Contains(e)).ToList();
        hiddenErrors.UnionWith(extra);
        return new HiddenCompile(
            hiddenProjects.Count,
            [.. hiddenErrors.GroupBy(e => (e.Code, e.Message))
                .Select(g => new HiddenErrorGroup(g.Key.Code, g.Key.Message, g.Count(), g.Count(e => e.Project is { } p && testProjects.Contains(p))))
                .OrderByDescending(g => g.Count).ThenBy(g => g.Code, StringComparer.Ordinal).ThenBy(g => g.Message, StringComparer.Ordinal)],
            checkedErrors.Count,
            matched,
            extra.Count)
        {
            NotLoaded = [.. notLoaded],
            SystemWebReferences = [.. systemWebErrors.GroupBy(p => p.Value, StringComparer.Ordinal).Select(g => new SystemWebReference(g.Key, g.Count()))
                .OrderByDescending(r => r.Errors).ThenBy(r => r.Reference, StringComparer.Ordinal)],
            UnreferencedAssemblyReferences = [.. unreferencedErrors.GroupBy(p => p.Value, StringComparer.Ordinal).Select(g => new SystemWebReference(g.Key, g.Count()))
                .OrderByDescending(r => r.Errors).ThenBy(r => r.Reference, StringComparer.Ordinal)],
        };
    }

    /// <summary>
    /// The reference a CS7069 ("claims it is defined in 'System.Web'") or a CS0012 ("defined in an assembly that is not
    /// referenced") comes through: the assembly of the member the code uses, whose signature names a type from
    /// <paramref name="needs"/>. A package or <c>lib/</c> assembly by file name, a project by name.
    /// </summary>
    private static string Through(string appFolder, Compilation compilation, Diagnostic diagnostic, string needs)
    {
        if (diagnostic.Location.SourceTree is not { } tree)
        {
            return "unknown";
        }

        var model = compilation.GetSemanticModel(tree);
        var start = tree.GetRoot().FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
        // The error sits on the code that needs the type; the member that names it is there or in the same statement.
        var scope = start.AncestorsAndSelf().FirstOrDefault(n => n is Microsoft.CodeAnalysis.CSharp.Syntax.StatementSyntax
            or Microsoft.CodeAnalysis.CSharp.Syntax.MemberDeclarationSyntax) ?? start;
        var candidates = start.AncestorsAndSelf().TakeWhile(n => n != scope.Parent).Concat(scope.DescendantNodes());
        foreach (var node in candidates)
        {
            var info = model.GetSymbolInfo(node);
            // Overload resolution also weighs extension methods it doesn't pick: Url.Action("x") binds to ASP.NET Core's,
            // after checking an imported Action(this UrlHelper, ...) whose parameters name System.Web types.
            var extensions = node is Microsoft.CodeAnalysis.CSharp.Syntax.MemberAccessExpressionSyntax access
                && model.GetTypeInfo(access.Expression).Type is { } receiver
                    ? model.LookupSymbols(access.SpanStart, receiver, access.Name.Identifier.ValueText, includeReducedExtensionMethods: true)
                        .OfType<IMethodSymbol>().Where(m => (m.ReducedFrom ?? m).Parameters.Any(p => p.Type.TypeKind == TypeKind.Error))
                    : [];
            foreach (var symbol in info.CandidateSymbols.Prepend(info.Symbol).Append(model.GetTypeInfo(node).Type).Concat(extensions))
            {
                if (((symbol as IMethodSymbol)?.ReducedFrom ?? symbol)?.ContainingAssembly is not { } assembly
                    || SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly)
                    || !assembly.Modules.Any(m => m.ReferencedAssemblies.Any(a => a.Name == needs)))
                {
                    continue;
                }

                foreach (var reference in compilation.References)
                {
                    if (SymbolEqualityComparer.Default.Equals(compilation.GetAssemblyOrModuleSymbol(reference), assembly))
                    {
                        return reference switch
                        {
                            CompilationReference => $"project {assembly.Name}",
                            PortableExecutableReference { FilePath: { } file } => $"{Path.GetFileName(file)} ({PackageOrFolder(appFolder, file)})",
                            _ => assembly.Name,
                        };
                    }
                }

                return assembly.Name;
            }
        }

        return "unknown";
    }

    /// <summary>The assembly a CS0012 asks for: "You must add a reference to assembly 'System.Web.Mvc, Version=...'".</summary>
    public static string NeededAssembly(string message)
    {
        var match = System.Text.RegularExpressions.Regex.Match(message, @"reference to assembly '([^',]+)");
        return match.Success ? match.Groups[1].Value : "";
    }

    /// <summary>The package id for a file in the NuGet cache, else the file's folder relative to the app.</summary>
    private static string PackageOrFolder(string appFolder, string file)
    {
        var full = Path.GetFullPath(file);
        var app = Path.GetFullPath(appFolder) + Path.DirectorySeparatorChar;
        if (full.StartsWith(app, StringComparison.Ordinal))
        {
            return Path.GetDirectoryName(Path.GetRelativePath(appFolder, full))!.Replace('\\', '/');
        }

        // ~/.nuget/packages/<id>/<version>/lib/<tfm>/X.dll
        var parts = full.Split(Path.DirectorySeparatorChar);
        var lib = Array.LastIndexOf(parts, "lib");
        return lib >= 2 ? $"package {parts[lib - 2]}" : "outside the app";
    }

    /// <summary>The C# projects a <c>.sln</c> or <c>.slnx</c> lists, as full paths.</summary>
    public static IReadOnlyList<string> ListedProjects(string solutionPath)
    {
        var folder = Path.GetDirectoryName(solutionPath)!;
        var pattern = solutionPath.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
            ? @"Path=""([^""]+\.csproj)"""
            : @"""([^""]+\.csproj)""";
        return [.. System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(solutionPath), pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(m => Path.GetFullPath(Path.Combine(folder, m.Groups[1].Value.Replace('\\', '/'))))
            .Distinct(StringComparer.Ordinal)];
    }

    private static BuildError ToError(string appFolder, string project, Diagnostic diagnostic)
    {
        var span = diagnostic.Location.GetMappedLineSpan();
        var file = diagnostic.Location.IsInSource && !string.IsNullOrEmpty(span.Path) ? Relative(appFolder, span.Path) : null;
        return new BuildError(diagnostic.Id, project, file, file is null ? null : span.StartLinePosition.Line + 1,
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    /// <summary>A test project: a test framework package or <c>IsTestProject</c>, or a name like <c>App.Tests</c> or <c>App.Facts</c> (MSTest v1 has neither).</summary>
    private static bool IsTest(string projectFile)
    {
        var name = Path.GetFileNameWithoutExtension(projectFile);
        return System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|\.)(Tests?|Facts|Specs|UnitTests?|IntegrationTests?)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || (File.Exists(projectFile) && TestProjects.IsTestProject(File.ReadAllText(projectFile)));
    }

    private static bool IsProjectFile(string path) => path.EndsWith("proj", StringComparison.OrdinalIgnoreCase);

    private static string Relative(string appFolder, string path) =>
        Path.GetRelativePath(appFolder, Path.GetFullPath(path)).Replace('\\', '/');
}
