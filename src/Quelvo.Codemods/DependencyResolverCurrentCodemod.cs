using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// MVC's service locator, <c>DependencyResolver.Current.GetService&lt;T&gt;()</c>, reads a holder of the app's services,
/// <c>CurrentServices.Value</c> (ADR 0229): the request's services in a request, the app's root services outside one
/// (startup, a background job, a database migration).
/// </summary>
/// <remarks>
/// <para><c>GetService&lt;T&gt;()</c>, <c>GetService(type)</c>, <c>GetServices&lt;T&gt;()</c> and <c>GetServices(type)</c> keep
/// their names and meaning: <c>Microsoft.Extensions.DependencyInjection</c>'s extensions return null, or an empty list,
/// for a service nothing registered, as MVC's resolver did. Only in a file that imports <c>System.Web.Mvc</c> or names
/// <c>System.Web.Mvc.DependencyResolver</c>, so it is MVC's resolver, not Web API's. <c>Global.asax.cs</c> is
/// <c>global-asax-program</c>'s. <c>services-holder-setup</c> configures the holder in <c>Program.cs</c>.</para>
/// </remarks>
public sealed class DependencyResolverCurrentCodemod : IProjectCodemod
{
    internal const string Holder = "CurrentServices";

    private static readonly HashSet<string> Methods = new(StringComparer.Ordinal) { "GetService", "GetServices" };

    public string Name => "dependency-resolver-current";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("<Project Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsCandidate(f.Key, f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = ConfigurationStaticAccessorCodemod.Folder(project);
        if (project.Files.ContainsKey(folder + Holder + ".cs")
            || project.Files.Any(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.Value.Contains("class " + Holder, StringComparison.Ordinal)
                                      && !f.Value.Contains("(ADR 0229)", StringComparison.Ordinal)))
        {
            return ProjectChanges.None;
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content) in project.Files.Where(f => IsCandidate(f.Key, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var mvc = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias is null && u.Name?.ToString() == "System.Web.Mvc");
            var edits = root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Where(a => Methods.Contains(a.Name.Identifier.ValueText) && a.Parent is InvocationExpressionSyntax call && call.Expression == a
                            && a.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current" } current
                            && current.Expression.ToString() is var resolver
                            && (resolver == "System.Web.Mvc.DependencyResolver" || mvc && resolver == "DependencyResolver"))
                .Select(a => (a.Expression.Span, $"{Holder}.Value"))
                .ToList();
            if (edits.Count == 0)
            {
                continue;
            }

            var namespaces = new List<string> { "Microsoft.Extensions.DependencyInjection" };
            if (root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                || ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal))
            {
                namespaces.Add(rootNamespace);
            }

            if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces]) is { } usings)
            {
                edits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count == 0)
        {
            return ProjectChanges.None;
        }

        files[folder + Holder + ".cs"] = HolderText(rootNamespace, ConstructorInjection.NewlineOf(files.Values.First()!));
        return new ProjectChanges(files,
        [
            $"{project.ProjectFile}: DependencyResolver.Current now reads {rootNamespace}.{Holder}.Value ({string.Join(", ", files.Keys.Where(k => !k.EndsWith(Holder + ".cs", StringComparison.Ordinal)))}), "
            + $"which throws until the app calls {rootNamespace}.{Holder}.Configure(app.Services); after builder.Build(). "
            + "services-holder-setup adds it to a Program.cs global-asax-program wrote (ADR 0229).",
        ]);
    }

    private static bool IsCandidate(string path, string content) =>
        path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("Global.asax.cs", StringComparison.OrdinalIgnoreCase)
        && content.Contains("DependencyResolver.Current", StringComparison.Ordinal);

    public static string HolderText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "using System;",
            "using Microsoft.AspNetCore.Http;",
            "using Microsoft.Extensions.DependencyInjection;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            "    /// Was MVC's DependencyResolver.Current (ADR 0229): the request's services in a request, the app's root services",
            "    /// outside one. The app sets it once, after builder.Build(), with Configure(app.Services).",
            "    /// </summary>",
            $"    public static class {Holder}",
            "    {",
            "        private static IServiceProvider root;",
            "        private static IHttpContextAccessor accessor;",
            "",
            "        public static void Configure(IServiceProvider services)",
            "        {",
            "            root = services;",
            "            accessor = services.GetService<IHttpContextAccessor>();",
            "        }",
            "",
            "        public static IServiceProvider Value =>",
            "            accessor?.HttpContext?.RequestServices ?? root",
            $"            ?? throw new InvalidOperationException(\"{Holder} is not set up: call {Holder}.Configure(app.Services) after builder.Build() (ADR 0229).\");",
            "    }",
            "}",
            "",
        ];
        return string.Join(newline, lines);
    }
}

/// <summary>
/// Sets up, in a <c>Program.cs</c> written by <c>global-asax-program</c>, every <c>CurrentServices</c> holder the app or a
/// project it references has: <c>Configure(app.Services)</c> after <c>Build()</c>, and the HTTP context accessor it reads
/// the request's services through (ADR 0229).
/// </summary>
public sealed class ServicesHolderSetupCodemod : IProjectCodemod
{
    public string Name => "services-holder-setup";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.TryGetValue(ConfigurationStaticAccessorCodemod.Folder(project) + "Program.cs", out var program)
        && program.StartsWith(GlobalAsaxProgramCodemod.Header, StringComparison.Ordinal)
        && project.Files.Concat(project.References.SelectMany(r => r.Files)).Any(IsHolderFile);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var programPath = ConfigurationStaticAccessorCodemod.Folder(project) + "Program.cs";
        var program = project.Files[programPath];
        var missing = project.Files.Concat(project.References.SelectMany(r => r.Files))
            .Where(IsHolderFile)
            .SelectMany(f => Holders(f.Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Where(h => !program.Contains($"{h}.Configure(", StringComparison.Ordinal))
            .ToList();
        if (missing.Count == 0 || ConfigurationStaticAccessorCodemod.BuildLine().Match(program) is not { Success: true } build)
        {
            return ProjectChanges.None;
        }

        var newline = program.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var after = newline + "// Code that used MVC's DependencyResolver.Current reads the app's services through it (ADR 0229)."
                    + string.Concat(missing.Select(h => $"{newline}{h}.Configure(app.Services);"));
        var text = program[..(build.Index + build.Length)] + after + program[(build.Index + build.Length)..];
        if (!text.Contains("AddHttpContextAccessor()", StringComparison.Ordinal))
        {
            var at = text.IndexOf("var app = builder.Build();", StringComparison.Ordinal);
            text = text[..at] + "// CurrentServices reads the request's services through it (ADR 0229)." + newline
                   + "builder.Services.AddHttpContextAccessor();" + newline + newline + text[at..];
        }

        return new ProjectChanges(new Dictionary<string, string?>(StringComparer.Ordinal) { [programPath] = text }, []);
    }

    /// <summary>The services holders the file declares, as <c>global::Ns.CurrentServices</c>.</summary>
    internal static IEnumerable<string> Holders(string text) =>
        CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Where(c => c.Identifier.ValueText == DependencyResolverCurrentCodemod.Holder && c.Modifiers.Any(SyntaxKind.StaticKeyword))
            .Select(c => c.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } ns
                ? $"global::{ns.Name}.{DependencyResolverCurrentCodemod.Holder}"
                : $"global::{DependencyResolverCurrentCodemod.Holder}");

    internal static bool IsHolderFile(KeyValuePair<string, string> file) =>
        file.Key.EndsWith(DependencyResolverCurrentCodemod.Holder + ".cs", StringComparison.Ordinal)
        && file.Value.Contains("public static class " + DependencyResolverCurrentCodemod.Holder, StringComparison.Ordinal)
        && file.Value.Contains("(ADR 0229)", StringComparison.Ordinal);
}
