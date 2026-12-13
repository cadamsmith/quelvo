using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a class library on ASP.NET Core's shared framework, replaces <c>HttpContext.Current</c> with a static accessor the
/// library owns, so its static API (what consumers call from views and helpers) keeps its shape (ADR 0096).
/// </summary>
/// <remarks>
/// <para>Applies to an SDK-style <c>Microsoft.NET.Sdk</c> project that references <c>Microsoft.AspNetCore.App</c> (ADR
/// 0095). Each <c>HttpContext.Current</c> (or <c>System.Web.HttpContext.Current</c>) becomes
/// <c>CurrentHttpContext.Value</c>, and the project gets <c>CurrentHttpContext.cs</c> in its root namespace: a public
/// static class holding the app's <c>IHttpContextAccessor</c>. <c>Value</c> is the current request, or null outside one,
/// as before; it throws until the app has called <c>Configure</c>, so a missing setup line fails loudly instead of
/// making every request look anonymous. A note says what each consuming app must add to <c>Program.cs</c>.</para>
/// <para>Files outside the root namespace get <c>using</c> it, and files that still name <c>HttpContext</c>,
/// <c>HttpRequest</c> or <c>HttpResponse</c> get <c>using Microsoft.AspNetCore.Http;</c>. Members of the request and
/// response that moved (<c>Url</c>, <c>RawUrl</c>, <c>UserHostAddress</c>, <c>ApplicationPath</c>, ...) are not
/// rewritten here and fail to compile. Left alone: a project that already has a type or file named
/// <c>CurrentHttpContext</c> (with a note), instance code of a web project's controllers and application class, and code reaching <c>HttpContext</c> through
/// a using alias used other than as <c>X.Current</c>, and assignments to <c>HttpContext.Current</c> (a test installing a fake context).</para>
/// <para>In a web project, reads in static code are rewritten (ADR 0113), and since ADR 0228 reads in instance code too,
/// except in controllers and the application class, which have the request already. A web project that references a library with a holder (or one this codemod gives it) uses that
/// holder rather than writing a second of the same name. <c>global-asax-program</c> then adds the setup to the
/// <c>Program.cs</c> it writes (ADR 0113).</para>
/// </remarks>
public sealed partial class HttpContextCurrentAccessorCodemod : IProjectCodemod
{
    private const string Holder = "CurrentHttpContext";
    private const string HolderFile = Holder + ".cs";
    private const string AspNetCoreHttp = "Microsoft.AspNetCore.Http";

    private static readonly HashSet<string> HttpTypes = new(StringComparer.Ordinal) { "HttpContext", "HttpRequest", "HttpResponse" };

    public string Name => "httpcontext-current-accessor";

    public bool CanApply(ProjectSnapshot project) =>
        (WebSdk().IsMatch(project.ProjectText)
         || LibrarySdk().IsMatch(project.ProjectText) && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase))
        && project.Files.Any(f => IsSource(f.Key) && MentionsCurrent(f.Value));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        // In a web project, controllers and the application class keep their own context (ADR 0113, ADR 0228).
        var web = WebSdk().IsMatch(project.ProjectText);
        var folder = project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";
        var holderPath = folder + HolderFile;
        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
        var parsed = sources.Where(f => MentionsCurrent(f.Value))
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .Select(f => (f.Path, f.Content, f.Root, Aliases: Aliases(f.Root)))
            .Select(f => (f.Path, f.Content, f.Root, f.Aliases, Reads: Reads(f.Root, f.Aliases.Names, web, IsGlobalAsax(f.Path))
                // ADR 0126: what only a Debug build compiles, read as it sees it.
                .Concat(DebugOnly(f.Content, f.Root) is { } debug
                    ? Reads(debug.Root, f.Aliases.Names, web, IsGlobalAsax(f.Path)).Where(r => debug.Inactive.Any(i => i.Contains(r.Span)))
                    : [])
                .ToList()))
            .Where(f => f.Reads.Count > 0)
            .ToList();
        if (parsed.Count == 0)
        {
            return ProjectChanges.None;
        }

        if (project.Files.ContainsKey(holderPath)
            || sources.Any(f => f.Key != holderPath && f.Value.Contains("class " + Holder, StringComparison.Ordinal)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: HttpContext.Current is left: the project already has a {Holder}, the name the codemod gives its accessor."]);
        }

        // A library this project references has, or gets, a holder: share it, so the app configures one, not two of one name.
        var shared = web ? project.References.Select(SharedHolderNamespace).OfType<string>().FirstOrDefault() : null;
        var rootNamespace = shared ?? RootNamespace(project);
        var holders = web ? project.References.Select(SharedHolderNamespace).OfType<string>().Append(rootNamespace).ToHashSet(StringComparer.Ordinal) : [rootNamespace];
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content, root, aliases, reads) in parsed)
        {
            var edits = new List<(TextSpan Span, string Text)>();
            var environment = false;

            // A file that sees another library's holder too (a using, or its own namespace) names this one in full.
            var qualified = Visible(root, holders).Any(h => h != rootNamespace);
            var holderName = qualified ? $"global::{rootNamespace}.{Holder}" : Holder;
            foreach (var read in reads)
            {
                if (DebuggingRead(read) is not { } debugging)
                {
                    edits.Add((read.Span, $"{holderName}.Value"));
                }
                else if (DebuggingEnabled(project, $"{holderName}.Value") is { Expression: { } expression })
                {
                    // ADR 0126: <compilation debug> per environment; ASP.NET Core has no IsDebuggingEnabled.
                    edits.Add((debugging.Span, expression));
                    environment |= expression.Contains("IWebHostEnvironment", StringComparison.Ordinal);
                }
                else
                {
                    notes.Add($"{path}: line {read.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: HttpContext.Current.IsDebuggingEnabled "
                              + $"is left: {DebuggingEnabled(project, Holder).Problem}. Read the environment (IWebHostEnvironment) instead.");
                    edits.Add((read.Span, $"{holderName}.Value"));
                }
            }

            // An alias to System.Web.HttpContext goes (ADR 0118). What this codemod leaves through it (a .Server read, an
            // assignment, instance code in a web project) is spelled HttpContext.Current again, the shape the later codemods read.
            foreach (var directive in aliases.Directives)
            {
                edits.Add((WholeLine(content, directive), ""));
            }

            edits.AddRange(root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
                .Where(m => m.Expression is IdentifierNameSyntax name && aliases.Names.Contains(name.Identifier.ValueText) && !reads.Contains(m))
                .Select(m => (m.Expression.Span, "HttpContext")));
            var namespaces = new List<string>();
            if (!qualified
                && (root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                    || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal))))
            {
                namespaces.Add(rootNamespace);
            }

            if (root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => HttpTypes.Contains(i.Identifier.ValueText) && !reads.Any(r => r.Span.Contains(i.Span)) && i.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null))
            {
                namespaces.Add(AspNetCoreHttp);
            }

            if (environment)
            {
                namespaces.AddRange(["Microsoft.AspNetCore.Hosting", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting"]);
            }

            if (namespaces.Count > 0 && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces]) is { } usings)
            {
                edits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        var newline = ConstructorInjection.NewlineOf(project.ProjectText);
        if (shared is null)
        {
            files[holderPath] = HolderText(rootNamespace, newline);
        }

        if (web)
        {
            return new ProjectChanges(files,
            [
                .. notes,
                $"{project.ProjectFile}: HttpContext.Current outside controllers ({string.Join(", ", parsed.Select(f => f.Path))}) now reads "
                + $"{rootNamespace}.{Holder}.Value, which throws until Program.cs calls builder.Services.AddHttpContextAccessor(); and, after "
                + $"builder.Build(), {rootNamespace}.{Holder}.Configure(app.Services.GetRequiredService<IHttpContextAccessor>());. "
                + "global-asax-program adds both when it writes Program.cs (ADR 0113).",
            ]);
        }

        return new ProjectChanges(files,
        [
            .. notes,
            $"{project.ProjectFile}: HttpContext.Current now reads {rootNamespace}.{Holder}.Value, which throws until each app that uses "
            + "this library calls it once at startup: builder.Services.AddHttpContextAccessor(); and, after builder.Build(), "
            + $"{rootNamespace}.{Holder}.Configure(app.Services.GetRequiredService<IHttpContextAccessor>()); (ADR 0096).",
        ]);
    }

    /// <summary>
    /// The namespace of the holder a referenced library has, or gets from this codemod: its <c>CurrentHttpContext.cs</c>,
    /// or a library this codemod applies to. Null for anything else.
    /// </summary>
    private string? SharedHolderNamespace(ProjectSnapshot reference)
    {
        var folder = reference.ProjectFile.Contains('/', StringComparison.Ordinal) ? reference.ProjectFile[..(reference.ProjectFile.LastIndexOf('/') + 1)] : "";
        if (reference.Files.TryGetValue(folder + HolderFile, out var holder))
        {
            return HolderNamespace().Match(holder) is { Success: true } match && holder.Contains($"public static class {Holder}", StringComparison.Ordinal)
                ? match.Groups["name"].Value
                : null;
        }

        return !WebSdk().IsMatch(reference.ProjectText) && CanApply(reference)
               && !reference.Files.Any(f => IsSource(f.Key) && f.Value.Contains("class " + Holder, StringComparison.Ordinal))
            ? RootNamespace(reference)
            : null;
    }

    /// <summary>
    /// <c>HttpContext.Current.Server</c> and <c>.Cache</c>: <c>server-mappath</c>, <c>mvc-api-moves</c> and
    /// <c>httpruntime-cache-to-memorycache</c> translate those as they are, and a web project gets their translations.
    /// </summary>
    private static bool LaterCodemodsRead(MemberAccessExpressionSyntax read) => read.Parent switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Server" or "Cache" } next => next.Expression == read,
        ConditionalAccessExpressionSyntax conditional when conditional.Expression == read => FirstBinding(conditional.WhenNotNull) is "Server" or "Cache",
        _ => false,
    };

    /// <summary>The member a conditional access binds first: <c>Cache</c> in <c>?.Cache[k]</c> or <c>?.Cache.Get(k)</c>.</summary>
    private static string? FirstBinding(ExpressionSyntax whenNotNull) => whenNotNull switch
    {
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        MemberAccessExpressionSyntax access => FirstBinding(access.Expression),
        InvocationExpressionSyntax invocation => FirstBinding(invocation.Expression),
        ElementAccessExpressionSyntax element => FirstBinding(element.Expression),
        ConditionalAccessExpressionSyntax inner => FirstBinding(inner.Expression),
        _ => null,
    };

    /// <summary>The holder namespaces a file sees by short name: its usings, and the namespaces it is declared in.</summary>
    private static IEnumerable<string> Visible(SyntaxNode root, IReadOnlySet<string> holders)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)).Select(u => u.Name?.ToString() ?? "");
        var enclosing = root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString())
            .SelectMany(n => holders.Where(h => n == h || n.StartsWith(h + ".", StringComparison.Ordinal)));
        return usings.Where(holders.Contains).Concat(enclosing).Distinct(StringComparer.Ordinal);
    }

    /// <summary><c>Global.asax.cs</c>: <c>global-asax-program</c> translates its instance code, helper classes included.</summary>
    private static bool IsGlobalAsax(string path) => path.EndsWith("Global.asax.cs", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<MemberAccessExpressionSyntax> Reads(SyntaxNode root, IReadOnlySet<string> aliases, bool web, bool globalAsax) =>
        root.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where(r => IsCurrent(r, aliases) && !IsAssigned(r) && (!web || (InStaticCode(r) || !globalAsax && !HasOwnContext(r)) && !LaterCodemodsRead(r)));

    /// <summary>
    /// Instance code of a class that has the request without the holder: a controller (its <c>HttpContext</c>) or the
    /// application class (<c>global-asax-program</c> translates its events). Other instance code reads the holder too
    /// (ADR 0228): nothing injects an accessor into it.
    /// </summary>
    private static bool HasOwnContext(SyntaxNode node) =>
        node.FirstAncestorOrSelf<ClassDeclarationSyntax>()?.BaseList?.Types.FirstOrDefault()?.Type is { } baseType
        && (baseType is QualifiedNameSyntax q ? q.Right.Identifier.ValueText : baseType is SimpleNameSyntax n ? n.Identifier.ValueText : "") is var name
        && (name.EndsWith("Controller", StringComparison.Ordinal) || name.EndsWith("ControllerBase", StringComparison.Ordinal) || name == "HttpApplication");

    /// <summary>In a static member, or anywhere in a static class: code no instance of the app's services reaches.</summary>
    private static bool InStaticCode(SyntaxNode node) =>
        node.Ancestors().OfType<MemberDeclarationSyntax>().Any(m => m.Modifiers.Any(SyntaxKind.StaticKeyword));

    /// <summary>Set, not read: a test that installs a fake context. The holder has no setter, so this is left.</summary>
    private static bool IsAssigned(ExpressionSyntax node) =>
        node.Parent is AssignmentExpressionSyntax assignment && assignment.Left == node;

    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', node.Span.End);
        return TextSpan.FromBounds(start, end < 0 ? content.Length : end + 1);
    }

    /// <summary>A file that reads <c>HttpContext.Current</c>, or may through an alias to <c>System.Web.HttpContext</c>.</summary>
    private static bool MentionsCurrent(string content) =>
        content.Contains("HttpContext.Current", StringComparison.Ordinal) || content.Contains("System.Web.HttpContext;", StringComparison.Ordinal);

    /// <summary>
    /// <c>using X = System.Web.HttpContext;</c> directives whose name is used only as <c>X.Current</c> (ADR 0118). An alias
    /// used any other way (a type, <c>X.Items</c>) is not one: the file is left as it is.
    /// </summary>
    private static (List<UsingDirectiveSyntax> Directives, HashSet<string> Names) Aliases(SyntaxNode root)
    {
        var directives = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is not null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name?.ToString() is "System.Web.HttpContext" or "global::System.Web.HttpContext")
            .Where(u => root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Where(i => i.Identifier.ValueText == u.Alias!.Name.Identifier.ValueText && i.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null)
                .All(i => i.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current" } current && current.Expression == i))
            .ToList();
        return (directives, directives.Select(u => u.Alias!.Name.Identifier.ValueText).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary><c>HttpContext.Current</c>, <c>System.Web.HttpContext.Current</c>, or <c>X.Current</c> for an alias <c>X</c>.</summary>
    private static bool IsCurrent(MemberAccessExpressionSyntax node, IReadOnlySet<string> aliases) => node switch
    {
        { Name.Identifier.ValueText: "Current", Expression: IdentifierNameSyntax alias } when aliases.Contains(alias.Identifier.ValueText) => true,
        { Name.Identifier.ValueText: "Current", Expression: IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } } => true,
        { Name.Identifier.ValueText: "Current", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext", Expression: var ns } }
            => ns.ToString() is "System.Web" or "global::System.Web",
        _ => false,
    };

    private static string RootNamespace(ProjectSnapshot project)
    {
        if (RootNamespaceElement().Match(project.ProjectText) is { Success: true } match)
        {
            return match.Groups["value"].Value.Trim();
        }

        var name = project.ProjectFile[(project.ProjectFile.LastIndexOf('/') + 1)..];
        return name[..name.LastIndexOf('.')];
    }

    private static string HolderText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "using System;",
            "using Microsoft.AspNetCore.Http;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            "    /// Was HttpContext.Current (ADR 0096): the current request, or null outside one. The app sets the accessor once at",
            "    /// startup, after builder.Services.AddHttpContextAccessor(), with",
            "    /// Configure(app.Services.GetRequiredService&lt;IHttpContextAccessor&gt;()).",
            "    /// </summary>",
            $"    public static class {Holder}",
            "    {",
            "        private static IHttpContextAccessor accessor;",
            "",
            "        public static void Configure(IHttpContextAccessor httpContextAccessor)",
            "        {",
            "            accessor = httpContextAccessor ?? throw new ArgumentNullException(nameof(httpContextAccessor));",
            "        }",
            "",
            "        public static HttpContext Value",
            "        {",
            "            get",
            "            {",
            "                if (accessor == null)",
            "                {",
            $"                    throw new InvalidOperationException(\"Call {Holder}.Configure(IHttpContextAccessor) once at startup, in Program.cs.\");",
            "                }",
            "",
            "                return accessor.HttpContext;",
            "            }",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk\.Web""", RegexOptions.IgnoreCase)]
    private static partial Regex WebSdk();

    [GeneratedRegex(@"^namespace\s+(?<name>[\w.]+)", RegexOptions.Multiline)]
    private static partial Regex HolderNamespace();

    [GeneratedRegex(@"<RootNamespace>(?<value>[^<]+)</RootNamespace>")]
    private static partial Regex RootNamespaceElement();
}
