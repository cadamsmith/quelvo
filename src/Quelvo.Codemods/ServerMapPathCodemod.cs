using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Replaces <c>Server.MapPath("~/X")</c> with a path under an injected <c>IWebHostEnvironment</c> (eShop MVC log entry
/// 6, #26 rank 10, ADR 0046). ASP.NET Core has no <c>Server</c> and no <c>HostingEnvironment.MapPath</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>"~"</c> and <c>"~/"</c> → <c>_environment.ContentRootPath</c>: the old application root is the content root.
/// Either one joined to more text is left: whether <c>MapPath</c> and the new root end in a separator can differ. Other trailing slashes are kept.</item>
/// <item><c>"~/App_Data/..."</c> → <c>Path.Combine(_environment.ContentRootPath, "App_Data/...")</c>: IIS never served it,
/// so it never moves to <c>wwwroot</c>.</item>
/// <item><c>"~/X/..."</c> where the project has <c>wwwroot/X</c> and no <c>X</c> at its root →
/// <c>Path.Combine(_environment.WebRootPath, "X/...")</c>.</item>
/// <item><c>"~/X/..."</c> where the project has a <c>wwwroot</c> folder and <c>X</c> stayed at its root →
/// <c>Path.Combine(_environment.ContentRootPath, "X/...")</c>.</item>
/// </list>
/// The receiver may be <c>Server</c>, <c>this.Server</c>, <c>HttpContext.Server</c>, <c>HttpContext.Current.Server</c>
/// or <c>HostingEnvironment</c>. The class gets an <c>IWebHostEnvironment</c> the way <c>configuration-injection</c> gives
/// one an <c>IConfiguration</c> (<see cref="ConstructorInjection"/>), and the file gets
/// <c>using Microsoft.AspNetCore.Hosting;</c> and, unless the project enables implicit usings, <c>using System.IO;</c>.
/// <para>
/// A project codemod because where <c>X</c> lives is a fact about the project, not the file. It expects the static
/// files step (<c>static-files-wwwroot</c>) to have run. Until it has, or when <c>X</c> is in both places or in neither
/// (a folder made at run time), the call is left with a note: guessing would compile and then read the wrong folder.
/// Left alone silently, because they fail to compile and say so: arguments built in place (text joined with <c>+</c>, a
/// method call), calls in views, and calls a constructor parameter does not reach (initializers, and the classes
/// <see cref="ConstructorInjection"/> skips).
/// </para>
/// <para>
/// A path known only at run time (a setting, field, parameter or local) goes through a private static
/// <c>MapVirtualPath</c> helper added to the class, which picks the root from the deployed folders the way the codemod
/// does from the project's. A static method no instance reaches gets the environment as a new first parameter when every
/// reference to it in the project is a <c>Type.Method(...)</c> call from instance code that can be injected (ADR 0091).
/// </para>
/// </remarks>
public sealed class ServerMapPathCodemod : IProjectCodemod
{
    private const string ServiceType = "IWebHostEnvironment";
    private const string ParameterName = "environment";
    private const string HostingNamespace = "Microsoft.AspNetCore.Hosting";
    private const string IoNamespace = "System.IO";
    private const string WebRoot = "wwwroot";

    public string Name => "server-mappath";

    public bool CanApply(ProjectSnapshot project) => project.Files.Any(f => IsSource(f.Key) && Mentions(f.Value));

    private static bool Mentions(string content) =>
        content.Contains("MapPath", StringComparison.Ordinal) || content.Contains("ApplicationPhysicalPath", StringComparison.Ordinal)
        || content.Contains("AppDomainAppPath", StringComparison.Ordinal);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var paths = project.Files.Keys.ToList();
        var implicitUsings = project.ProjectText.Contains("<ImplicitUsings>enable", StringComparison.OrdinalIgnoreCase);
        var notes = new List<string>();

        // Every source file, parsed once: a static method's callers can be in any of them (ADR 0091).
        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => new SourceFile(f.Key, f.Value, CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var calls = new List<MapPathCall>();
        var unstatic = new List<MethodDeclarationSyntax>();

        foreach (var source in sources.Where(s => Mentions(s.Content)))
        {
            var fileCalls = source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(Call)
                .Concat(source.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>().Select(PhysicalPath))
                .OfType<MapPathCall>().ToList();

            // The application root in a method that names a folder now under wwwroot: ContentRootPath would compile and
            // point at a folder that is gone, so the read is left failing to compile, with a note.
            foreach (var call in fileCalls.Where(c => c.Node is MemberAccessExpressionSyntax).ToList())
            {
                if (MovedFolderNames(call.Node, paths) is { Count: > 0 } moved)
                {
                    // A local whose every use names its folder: each use gets its own root (ADR 0109).
                    if (WebRootUses(call.Node, moved, paths) is { } webUses)
                    {
                        call.WebUses = webUses;
                        continue;
                    }

                    fileCalls.Remove(call);
                    notes.Add($"{source.Path}: line {Line(call.Node)}: `{call.Node}` is left: the method also builds paths to "
                              + $"{string.Join(", ", moved.Select(m => $"\"{m}\""))}, which moved under {WebRoot}/. Use "
                              + "IWebHostEnvironment.WebRootPath for those and ContentRootPath for the rest.");
                }
            }

            foreach (var chain in fileCalls.Where(c => c.Class is null).Select(c => StaticChain(c.Node)).OfType<List<MethodDeclarationSyntax>>())
            {
                unstatic.AddRange(chain.Except(unstatic));
            }

            foreach (var call in fileCalls)
            {
                call.Source = source;
                if (call.Class is null && call.Node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } method && unstatic.Contains(method))
                {
                    call.Class = (ClassDeclarationSyntax)method.Parent!;
                }

                call.Root = call.Relative is null ? null : Where(call.Relative, paths);
            }

            calls.AddRange(fileCalls);
        }

        var classFile = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Select(c => (c, s)))
            .ToDictionary(x => x.c, x => x.s);
        var plans = new Dictionary<ClassDeclarationSyntax, InjectionPlan?>();
        InjectionPlan? PlanFor(ClassDeclarationSyntax type)
        {
            if (!plans.TryGetValue(type, out var plan))
            {
                var file = classFile[type];
                plans[type] = plan = ConstructorInjection.Plan(type, file.Content, ConstructorInjection.NewlineOf(file.Content), ServiceType, ParameterName);
            }

            return plan;
        }

        // A static method no instance reaches gets the environment as a parameter, when every caller can pass one (ADR 0091).
        var parameterMethods = new Dictionary<MethodDeclarationSyntax, List<CallSite>>();
        foreach (var call in calls.Where(c => c.Class is null && IsResolvable(c)))
        {
            if (call.Node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
            {
                continue;
            }

            if (!parameterMethods.ContainsKey(method) && StaticCallers(method, call.Node, sources) is { } sites
                && sites.All(site => PlanFor(site.Caller) is not null))
            {
                parameterMethods[method] = sites;
            }

            if (parameterMethods.ContainsKey(method))
            {
                call.ParameterMethod = method;
            }
        }

        foreach (var call in calls)
        {
            // Only where the codemod could have injected: elsewhere the call fails to compile, which says enough.
            if (call.Relative is not null && call.Root is null && call.Class is not null && PlanFor(call.Class) is not null)
            {
                notes.Add($"{call.Source!.Path}: line {Line(call.Node)}: `{call.Node}` is left: the codemod cannot tell whether \"{FirstSegment(call.Relative)}\" "
                          + $"belongs under {WebRoot}/ or the content root. Move static files first (static-files-wwwroot), "
                          + "or replace it with IWebHostEnvironment.WebRootPath or ContentRootPath by hand.");
            }
        }

        // ADR 0126: static code no instance reaches, where the call needed a request anyway, reads the request's environment.
        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var throughRequest = new HashSet<string>(StringComparer.Ordinal);
        var edits = sources.ToDictionary(s => s.Path, _ => new List<(TextSpan Span, string Text)>(), StringComparer.Ordinal);
        var planned = new HashSet<ClassDeclarationSyntax>();
        var helpers = new HashSet<ClassDeclarationSyntax>();
        void Inject(ClassDeclarationSyntax type, InjectionPlan plan)
        {
            if (planned.Add(type))
            {
                edits[classFile[type].Path].AddRange(plan.Edits);
            }
        }

        // A class the project creates with new has no constructor the container fills: a parameter added to it would break
        // each new, so it reads the environment from the holder the app sets at startup (ADR 0171, ADR 0231).
        var created = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            .Select(c => c.Type switch
            {
                QualifiedNameSyntax q => q.Right.Identifier.ValueText,
                IdentifierNameSyntax i => i.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>().ToHashSet(StringComparer.Ordinal);

        foreach (var call in calls.Where(IsResolvable))
        {
            string field;
            ClassDeclarationSyntax type;
            if (call.Class is { } newed && created.Contains(newed.Identifier.ValueText) && PlanFor(newed) is not null)
            {
                field = "CurrentWebHostEnvironment.Value";
                type = newed;
                throughRequest.Add(call.Source!.Path);
                notes.Add($"{call.Source.Path}: line {Line(call.Node)}: `{call.Node}` now reads IWebHostEnvironment from CurrentWebHostEnvironment, "
                          + $"which the app sets at startup (ADR 0171, ADR 0231): the project creates {newed.Identifier.ValueText} with new, "
                          + "so a constructor parameter would break those calls.");
            }
            else if (call.Class is not null && PlanFor(call.Class) is { } plan)
            {
                field = plan.Field;
                type = call.Class;
                if (planned.Add(type))
                {
                    edits[call.Source!.Path].AddRange(plan.Edits);

                    // Every private static method of the chain loses static, the callers with no call of their own too.
                    foreach (var method in unstatic.Where(m => m.Parent == type))
                    {
                        var keyword = method.Modifiers.First(m => m.IsKind(SyntaxKind.StaticKeyword));
                        edits[call.Source!.Path].Add((TextSpan.FromBounds(keyword.SpanStart, keyword.TrailingTrivia.Span.End), ""));
                    }
                }
            }
            else if (call.ParameterMethod is not null)
            {
                field = ParameterName;
                type = (ClassDeclarationSyntax)call.ParameterMethod.Parent!;
            }
            else if (call.Class is null && IsCurrentServer(call.Node) && call.Node.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } owner)
            {
                // HttpContext.Current.Server.MapPath also worked outside a request, in Application_Start: the environment
                // comes from the holder the app sets at startup, not from a request (ADR 0171, ADR 0231).
                field = "CurrentWebHostEnvironment.Value";
                type = owner;
                throughRequest.Add(call.Source!.Path);
                notes.Add($"{call.Source.Path}: line {Line(call.Node)}: `{call.Node}` now reads IWebHostEnvironment from CurrentWebHostEnvironment, "
                          + "which the app sets at startup (ADR 0126, ADR 0231): static code has no instance to inject into.");
            }
            else
            {
                continue;
            }

            edits[call.Source!.Path].Add((call.Node.Span, call.Replacement(field)));
            edits[call.Source!.Path].AddRange(call.WebUses.Select(use => (use.Span, $"{field}.WebRootPath")));
            if (call.Relative is null)
            {
                helpers.Add(type);
            }
        }

        foreach (var (method, sites) in parameterMethods)
        {
            var file = classFile[(ClassDeclarationSyntax)method.Parent!];
            var list = method.ParameterList;
            edits[file.Path].Add((new TextSpan(list.OpenParenToken.Span.End, 0),
                $"{ServiceType} {ParameterName}" + (list.Parameters.Count > 0 ? ", " : "")));
            foreach (var site in sites)
            {
                var plan = PlanFor(site.Caller)!;
                Inject(site.Caller, plan);
                var arguments = site.Invocation.ArgumentList;
                edits[site.Path].Add((new TextSpan(arguments.OpenParenToken.Span.End, 0), plan.Field + (arguments.Arguments.Count > 0 ? ", " : "")));
            }
        }

        foreach (var type in helpers)
        {
            var file = classFile[type];
            edits[file.Path].Add(Helper(type, file.Content));
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var source in sources.Where(s => edits[s.Path].Count > 0))
        {
            var newline = ConstructorInjection.NewlineOf(source.Content);
            var fileEdits = edits[source.Path];
            var namespaces = new List<string> { HostingNamespace };
            if (throughRequest.Contains(source.Path))
            {
                if (source.Root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                    || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
                {
                    namespaces.Add(rootNamespace);
                }
            }

            if (!implicitUsings)
            {
                namespaces.Add(IoNamespace);
                if (helpers.Any(h => classFile[h] == source))
                {
                    namespaces.Add("System");
                }
            }

            if (ConstructorInjection.AddUsings(source.Root, source.Content, newline, [.. namespaces]) is { } usings)
            {
                fileEdits.Add(usings);
            }

            files[source.Path] = ConstructorInjection.ApplyEdits(source.Content, fileEdits);
        }

        if (files.Count > 0 && !IsWebProject(project.ProjectText))
        {
            notes.Add($"{project.ProjectFile}: IWebHostEnvironment needs <FrameworkReference Include=\"Microsoft.AspNetCore.App\" /> "
                      + "in a project that is not Microsoft.NET.Sdk.Web.");
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private sealed record SourceFile(string Path, string Content, SyntaxNode Root);

    /// <summary><c>HttpContext.Current.Server.MapPath(...)</c>: a call that already needed a request.</summary>
    private static bool IsCurrentServer(ExpressionSyntax node) =>
        node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Server", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current" } } } };

    /// <summary>A call to a static method that gets the environment as a parameter, in an instance member of <see cref="Caller"/>.</summary>
    private sealed record CallSite(string Path, InvocationExpressionSyntax Invocation, ClassDeclarationSyntax Caller);

    private const string HelperName = "MapVirtualPath";

    private static string? RightmostName(SyntaxNode node) => node switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => null,
    };

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>A call the codemod can replace: a path known now with a root, or a path known only at run time.</summary>
    private static bool IsResolvable(MapPathCall call) => call.Relative is null || call.Root is not null;

    /// <summary>
    /// The callers of <paramref name="method"/>, a static method no instance reaches, when it can take the environment as a
    /// new first parameter: every reference to it in the project is a call <c>Type.Method(...)</c> from an instance member
    /// of a class. Null otherwise: an overload, an extension or partial method, a method group, a caller in the method's
    /// own class, or a name the new parameter would clash with.
    /// </summary>
    private static List<CallSite>? StaticCallers(MethodDeclarationSyntax method, SyntaxNode call, List<SourceFile> sources)
    {
        if (method.Parent is not ClassDeclarationSyntax type || !method.Modifiers.Any(SyntaxKind.StaticKeyword)
            || method.Modifiers.Any(SyntaxKind.PartialKeyword) || method.Modifiers.Any(SyntaxKind.ExternKeyword)
            || method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true
            || type.Modifiers.Any(SyntaxKind.PartialKeyword) || type.TypeParameterList is not null || type.Parent is TypeDeclarationSyntax
            || method.DescendantTokens().Any(t => t.IsKind(SyntaxKind.IdentifierToken) && t.ValueText == ParameterName)
            || type.Members.OfType<MethodDeclarationSyntax>().Count(m => m.Identifier.ValueText == method.Identifier.ValueText) != 1)
        {
            return null;
        }

        // Nothing between the call and the method may be static (a static lambda or local function).
        if (call.Ancestors().TakeWhile(a => a != method).Any(a => a switch
            {
                LocalFunctionStatementSyntax local => local.Modifiers.Any(SyntaxKind.StaticKeyword),
                AnonymousFunctionExpressionSyntax lambda => lambda.Modifiers.Any(SyntaxKind.StaticKeyword),
                _ => false,
            }))
        {
            return null;
        }

        var name = method.Identifier.ValueText;
        var typeName = type.Identifier.ValueText;
        var sites = new List<CallSite>();
        foreach (var source in sources)
        {
            // using static: a bare call from another class the search below would not see as one.
            if (source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Any(u => u.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) && u.Name is { } used && RightmostName(used) == typeName))
            {
                return null;
            }

            foreach (var reference in source.Root.DescendantNodes().OfType<SimpleNameSyntax>().Where(n => n.Identifier.ValueText == name))
            {
                var inType = reference.Ancestors().Contains(type);
                if (reference.Parent is MemberAccessExpressionSyntax access && access.Name == reference)
                {
                    if (RightmostName(access.Expression) != typeName)
                    {
                        continue; // Another type's member of that name.
                    }

                    if (access.Expression is not IdentifierNameSyntax)
                    {
                        return null; // Ns.Type.Method(...): the codemod keeps to the plain form.
                    }

                    if (inType || access.Parent is not InvocationExpressionSyntax invocation || invocation.Expression != access
                        || ConstructorInjection.InstanceClass(invocation) is not { } caller)
                    {
                        return null;
                    }

                    sites.Add(new CallSite(source.Path, invocation, caller));
                }
                else if (inType && reference != (SyntaxNode)method)
                {
                    return null; // Called, or named, from inside its own class.
                }
            }
        }

        return sites.Count > 0 ? sites : null;
    }

    /// <summary>
    /// The private helper a call with a path known only at run time goes through: what <c>MapPath</c> did with a <c>~</c>
    /// path, deciding the root the way the codemod does from the project's files, but from the deployed folders.
    /// </summary>
    private static (TextSpan Span, string Text) Helper(ClassDeclarationSyntax type, string content)
    {
        var newline = ConstructorInjection.NewlineOf(content);
        var indent = type.Members.Count > 0 ? ConstructorInjection.Indent(content, type.Members[0]) : ConstructorInjection.Indent(content, type) + "    ";
        string[] lines =
        [
            "",
            "/// <summary>",
            "/// Was Server.MapPath for a path known only at run time (ADR 0091): a \"~\" path under the content root, or under the",
            "/// web root when its first folder is there and not in the content root. MapPath also took paths relative to the",
            "/// request; those throw here. Like MapPath, it takes \"\\\" as well as \"/\" (\"~\\App_Data\\x\").",
            "/// </summary>",
            $"private static string {HelperName}({ServiceType} environment, string virtualPath)",
            "{",
            "    var path = virtualPath.Replace('\\\\', '/');",
            "    if (path is \"~\" or \"~/\")",
            "    {",
            "        return environment.ContentRootPath;",
            "    }",
            "",
            "    if (!path.StartsWith(\"~/\", StringComparison.Ordinal))",
            "    {",
            "        throw new ArgumentException($\"Not an app-relative (~/) path: {virtualPath}\", nameof(virtualPath));",
            "    }",
            "",
            "    var relative = path[2..];",
            "    var folder = relative.Split('/')[0];",
            "    var underWebRoot = !folder.Equals(\"App_Data\", StringComparison.OrdinalIgnoreCase)",
            "        && Directory.Exists(Path.Combine(environment.WebRootPath, folder))",
            "        && !Directory.Exists(Path.Combine(environment.ContentRootPath, folder));",
            "    return Path.Combine(underWebRoot ? environment.WebRootPath : environment.ContentRootPath, relative);",
            "}",
        ];
        var text = string.Concat(lines.Select(l => (l.Length == 0 ? "" : indent + l) + newline));
        var close = type.CloseBraceToken;
        var lineStart = content.LastIndexOf('\n', Math.Max(close.SpanStart - 1, 0)) + 1;
        return (new TextSpan(lineStart, 0), text);
    }

    private enum RootKind
    {
        Content,
        Web,
    }

    /// <summary>
    /// A <c>MapPath</c> call with a <c>~</c> literal, or the application root as a property: the path after <c>~/</c>, and
    /// the class it runs in.
    /// </summary>
    private sealed class MapPathCall(ExpressionSyntax node, string? relative, ClassDeclarationSyntax? type, ExpressionSyntax? argument = null)
    {
        public ExpressionSyntax Node { get; } = node;

        /// <summary>The path after <c>~/</c>, or null when the argument is known only at run time (<see cref="Argument"/>).</summary>
        public string? Relative { get; } = relative;

        public ExpressionSyntax? Argument { get; } = argument;

        public ClassDeclarationSyntax? Class { get; set; } = type;

        public RootKind? Root { get; set; }

        public SourceFile? Source { get; set; }

        /// <summary>The static method that gets the environment as a parameter so this call can use it (ADR 0091).</summary>
        public MethodDeclarationSyntax? ParameterMethod { get; set; }

        /// <summary>Uses of the local this root is stored in that name a folder under wwwroot (ADR 0109).</summary>
        public IReadOnlyList<IdentifierNameSyntax> WebUses { get; set; } = [];

        public string Replacement(string field)
        {
            if (Relative is null)
            {
                return $"{HelperName}({field}, {Argument})";
            }

            var rootPath = Root == RootKind.Web ? $"{field}.WebRootPath" : $"{field}.ContentRootPath";

            // In a type with a member named Path (a property, as often as not), Path means that member.
            var path = Node.Ancestors().OfType<TypeDeclarationSyntax>().Any(t => t.Members.Any(m => m switch
            {
                PropertyDeclarationSyntax p => p.Identifier.ValueText == "Path",
                MethodDeclarationSyntax p => p.Identifier.ValueText == "Path",
                FieldDeclarationSyntax f => f.Declaration.Variables.Any(v => v.Identifier.ValueText == "Path"),
                BaseTypeDeclarationSyntax b => b.Identifier.ValueText == "Path",
                _ => false,
            }))
                ? "System.IO.Path"
                : "Path";
            return Relative.Length == 0
                ? rootPath
                : $"{path}.Combine({rootPath}, {SymbolDisplay.FormatLiteral(Relative, quote: true)})";
        }
    }

    private static MapPathCall? Call(InvocationExpressionSyntax node) => node switch
    {
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapPath" } access,
            ArgumentList.Arguments: [{ NameColon: null, Expression: LiteralExpressionSyntax literal }],
        } when literal.IsKind(SyntaxKind.StringLiteralExpression)
               && IsReceiver(access.Expression)
               && Relative(literal.Token.ValueText) is { } relative
               && !(relative.Length == 0 && IsBuiltOn(node))
            => new MapPathCall(node, relative, ConstructorInjection.InstanceClass(node)),

        // A path known only at run time, read from a member (a setting, a field, a parameter), possibly with a literal
        // fallback: not text built in place, whose parts the codemod could have read instead (ADRs 0091, 0105).
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapPath" } access,
            ArgumentList.Arguments: [{ NameColon: null } argument],
        } when IsReadPath(argument.Expression) && IsReceiver(access.Expression) && !IsBuiltOn(node)
               && !argument.Expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Any()
            => new MapPathCall(node, null, ConstructorInjection.InstanceClass(node), argument.Expression),
        _ => null,
    };

    /// <summary>
    /// The private static methods to make instance methods so <paramref name="node"/> can read the injected field: the one
    /// it is in, and every private static method that calls one of those. Null unless all the other references to them are
    /// in instance members of the same class, so dropping <c>static</c> changes nothing for any caller.
    /// </summary>
    private static List<MethodDeclarationSyntax>? StaticChain(SyntaxNode node)
    {
        if (node.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { Parent: ClassDeclarationSyntax type } first
            || type.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            return null;
        }

        // Inside the method, nothing between the node and the method may be static (a static lambda or local function).
        if (node.Ancestors().TakeWhile(a => a != first).Any(a => a switch
            {
                LocalFunctionStatementSyntax local => local.Modifiers.Any(SyntaxKind.StaticKeyword),
                AnonymousFunctionExpressionSyntax lambda => lambda.Modifiers.Any(SyntaxKind.StaticKeyword),
                FieldDeclarationSyntax or AttributeSyntax => true,
                _ => false,
            }))
        {
            return null;
        }

        var chain = new List<MethodDeclarationSyntax>();
        var pending = new Queue<MethodDeclarationSyntax>([first]);
        while (pending.TryDequeue(out var method))
        {
            if (chain.Contains(method))
            {
                continue;
            }

            var name = method.Identifier.ValueText;
            if (!IsPrivateStatic(method) || method.ParameterList.Parameters.FirstOrDefault()?.Modifiers.Any(SyntaxKind.ThisKeyword) == true
                || type.Members.OfType<MethodDeclarationSyntax>().Count(m => m.Identifier.ValueText == name) != 1)
            {
                return null;
            }

            chain.Add(method);
            foreach (var reference in type.DescendantNodes().OfType<SimpleNameSyntax>().Where(n => n.Identifier.ValueText == name))
            {
                if (reference.Parent is MemberAccessExpressionSyntax access && access.Name == reference && access.Expression is not ThisExpressionSyntax)
                {
                    return null; // Type.Method(...) or someone else's member of that name.
                }

                if (ConstructorInjection.InstanceClass(reference) == type)
                {
                    continue;
                }

                if (reference.FirstAncestorOrSelf<MethodDeclarationSyntax>() is { } caller && caller.Parent == type
                    && caller.Modifiers.Any(SyntaxKind.StaticKeyword))
                {
                    pending.Enqueue(caller);
                    continue;
                }

                return null;
            }
        }

        return chain;
    }

    private static bool IsPrivateStatic(MethodDeclarationSyntax method) =>
        method.Modifiers.Any(SyntaxKind.StaticKeyword)
        && !method.Modifiers.Any(m => m.Kind() is SyntaxKind.PublicKeyword or SyntaxKind.InternalKeyword or SyntaxKind.ProtectedKeyword
                                          or SyntaxKind.ExternKeyword or SyntaxKind.PartialKeyword)
        && method.AttributeLists.Count == 0;

    /// <summary>
    /// <c>HostingEnvironment.ApplicationPhysicalPath</c> or <c>HttpRuntime.AppDomainAppPath</c>: the application root, as
    /// <c>MapPath("~/")</c> gave it. Left when joined to more text, for the same reason.
    /// </summary>
    private static MapPathCall? PhysicalPath(MemberAccessExpressionSyntax node) => node switch
    {
        { Name.Identifier.ValueText: "ApplicationPhysicalPath", Expression: var on } when IsHosting(on) && !IsBuiltOn(node)
            => new MapPathCall(node, "", ConstructorInjection.InstanceClass(node)),
        { Name.Identifier.ValueText: "AppDomainAppPath", Expression: var on } when IsRuntime(on) && !IsBuiltOn(node)
            => new MapPathCall(node, "", ConstructorInjection.InstanceClass(node)),
        _ => null,
    };

    private static bool IsHosting(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "HostingEnvironment" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HostingEnvironment" } hosting => IsNamespace(hosting.Expression),
        _ => false,
    };

    private static bool IsRuntime(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "HttpRuntime" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpRuntime" } runtime => IsNamespace(runtime.Expression),
        _ => false,
    };

    /// <summary>String literals in the same method that name a top-level folder now under <c>wwwroot</c>.</summary>
    /// <summary>
    /// When <paramref name="node"/> is the value of a local (<c>var root = ...ApplicationPhysicalPath;</c>) never assigned
    /// again, and every use of the local is <c>Path.Combine(root, "Folder", ...)</c> with a folder whose root the project
    /// says, the uses under wwwroot (every one of the <paramref name="moved"/> folders among them); null otherwise.
    /// </summary>
    private static List<IdentifierNameSyntax>? WebRootUses(SyntaxNode node, List<string> moved, List<string> paths)
    {
        if (node.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
            || declarator.Parent?.Parent is not LocalDeclarationStatementSyntax
            || declarator.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>() is not { } method)
        {
            return null;
        }

        var name = declarator.Identifier.ValueText;
        if (method.DescendantNodes().OfType<VariableDeclaratorSyntax>().Count(v => v.Identifier.ValueText == name) != 1
            || method.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Identifier.ValueText == name))
        {
            return null;
        }

        var web = new List<IdentifierNameSyntax>();
        var webFolders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var use in method.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == name))
        {
            if (use.Parent is MemberAccessExpressionSyntax access && access.Name == use)
            {
                continue;
            }

            if (use.Parent is not ArgumentSyntax { NameColon: null, Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax combine } list } argument
                || list.Arguments.IndexOf(argument) != 0
                || combine.Expression.ToString() is not ("Path.Combine" or "System.IO.Path.Combine")
                || list.Arguments.Count < 2
                || list.Arguments[1].Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } folder)
            {
                return null;
            }

            var segment = FirstSegment(folder.Token.ValueText.Trim('/', '\\').Replace('\\', '/'));
            switch (segment.Length == 0 ? null : Where(segment, paths))
            {
                case RootKind.Web:
                    web.Add(use);
                    webFolders.Add(segment);
                    break;
                case RootKind.Content:
                    break;
                default:
                    return null;
            }
        }

        return web.Count > 0 && moved.All(webFolders.Contains) ? web : null;
    }

    private static List<string> MovedFolderNames(SyntaxNode node, List<string> paths)
    {
        var body = node.FirstAncestorOrSelf<BaseMethodDeclarationSyntax>() as SyntaxNode ?? node.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (body is null)
        {
            return [];
        }

        return [.. body.DescendantNodes().OfType<LiteralExpressionSyntax>()
            .Where(l => l.IsKind(SyntaxKind.StringLiteralExpression))
            .Select(l => l.Token.ValueText.Trim('/', '\\'))
            .Where(v => v.Length > 0 && !v.Contains('/', StringComparison.Ordinal) && !v.Contains('\\', StringComparison.Ordinal)
                        && paths.Any(p => Under(p, $"{WebRoot}/{v}")) && !paths.Any(p => Under(p, v)))
            .Distinct(StringComparer.Ordinal)];
    }

    /// <summary><c>Server</c>, <c>this.Server</c>, <c>HttpContext.Server</c>, <c>HttpContext.Current.Server</c>, <c>HostingEnvironment</c>.</summary>
    /// <summary>
    /// A path read, not built: a name, a member, an indexer (<c>configuration["Key"]</c>), or one of those with
    /// <c>??</c> and a fallback that is itself one or a string literal.
    /// </summary>
    private static bool IsReadPath(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax => true,
        BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce => IsReadPath(coalesce.Left)
            && (IsReadPath(coalesce.Right) || coalesce.Right.IsKind(SyntaxKind.StringLiteralExpression)),
        _ => false,
    };

    private static bool IsReceiver(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "Server" or "HostingEnvironment" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HostingEnvironment" } hosting => IsNamespace(hosting.Expression),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Server" } server => server.Expression switch
        {
            ThisExpressionSyntax => true,
            IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } => true,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var context } => IsHttpContext(context),
            _ => false,
        },
        _ => false,
    };

    private static bool IsHttpContext(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "HttpContext" } qualified => IsNamespace(qualified.Expression),
        _ => false,
    };

    /// <summary>A dotted name such as <c>System.Web.Hosting</c>: a namespace qualifier, not an instance.</summary>
    private static bool IsNamespace(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax or AliasQualifiedNameSyntax => true,
        MemberAccessExpressionSyntax access => IsNamespace(access.Expression),
        _ => false,
    };

    /// <summary>
    /// The part after <c>~/</c>, or null when the path is not app-relative. A trailing slash is kept: <c>MapPath</c>
    /// keeps it too, so <c>MapPath("~/X/") + name</c> still makes a path inside <c>X</c>.
    /// </summary>
    private static string? Relative(string virtualPath)
    {
        if (virtualPath is "~" or "~/")
        {
            return "";
        }

        if (!virtualPath.StartsWith("~/", StringComparison.Ordinal) || virtualPath.Contains('\\', StringComparison.Ordinal))
        {
            return null;
        }

        var relative = virtualPath[2..];
        return relative.Contains("//", StringComparison.Ordinal) || relative.TrimEnd('/').Split('/').Any(s => s is "." or "..") ? null : relative;
    }

    /// <summary>
    /// The call is joined to more text (<c>+</c> or an interpolation hole). For the application root, whether
    /// <c>MapPath</c> and <c>ContentRootPath</c> end in a separator can differ, so that call is left.
    /// </summary>
    private static bool IsBuiltOn(SyntaxNode node) =>
        node.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } or InterpolationSyntax;

    private static string FirstSegment(string relative) => relative.Split('/')[0];

    /// <summary>Which root the path belongs under, from what is in the project, or null when that does not say.</summary>
    private static RootKind? Where(string relative, List<string> paths)
    {
        if (relative.Length == 0)
        {
            return RootKind.Content;
        }

        var segment = FirstSegment(relative);
        if (segment.Equals("App_Data", StringComparison.OrdinalIgnoreCase))
        {
            return RootKind.Content;
        }

        var hasWebRoot = paths.Any(p => p.StartsWith(WebRoot + "/", StringComparison.OrdinalIgnoreCase));
        var inWebRoot = paths.Any(p => Under(p, $"{WebRoot}/{segment}"));
        var atRoot = paths.Any(p => Under(p, segment));
        return (hasWebRoot, inWebRoot, atRoot) switch
        {
            (_, true, false) => RootKind.Web,
            (true, false, true) => RootKind.Content,
            _ => null,
        };
    }

    private static bool Under(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);

    private static bool IsWebProject(string projectText) =>
        projectText.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
        || projectText.Contains("Microsoft.AspNetCore.App", StringComparison.OrdinalIgnoreCase);

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
