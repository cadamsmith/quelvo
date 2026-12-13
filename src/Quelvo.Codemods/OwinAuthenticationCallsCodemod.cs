using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves OWIN's authentication manager calls, <c>X.GetOwinContext().Authentication.M(...)</c>, to ASP.NET Core's
/// <c>HttpContext</c> extension methods (ADR 0228).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>SignIn(props, identity)</c> → <c>await ctx.SignInAsync(identity.AuthenticationType, new ClaimsPrincipal(identity), props)</c>.
/// OWIN gave the sign-in to the middleware whose type is the identity's, so the scheme is that, not the default.</item>
/// <item><c>AuthenticationResponseGrant = new AuthenticationResponseGrant(new ClaimsPrincipal(identity), props)</c> → the
/// same sign-in.</item>
/// <item><c>SignOut(a, b)</c> → one <c>await ctx.SignOutAsync(a);</c> per type; <c>SignOut()</c> → <c>SignOutAsync()</c>.</item>
/// <item><c>Challenge(props, a)</c> → <c>await ctx.ChallengeAsync(a, props)</c>, one per type.</item>
/// <item><c>Authentication.User</c> → <c>ctx.User</c>.</item>
/// </list>
/// <para><c>X</c> is a context or request <c>AspNetCoreReceivers</c> knows (ADR 0227), or a local set to
/// <c>X.GetOwinContext().Authentication</c>, whose declaration goes once every use is rewritten. A call must be a
/// statement. The method around it must be able to await (ADR 0228): already <c>async</c>; an action of a project
/// controller that nothing in the project calls (ADR 0124); or a <c>void</c> method whose every call in the project is a
/// statement in such a method, which becomes <c>async Task</c> with the interface and abstract members of the same name
/// and their other overrides. Anything else is left with a note. No blocking on a task.</para>
/// <para>In a file it changes, <c>Microsoft.Owin.Security</c> and <c>Microsoft.Owin.Security.Cookies</c> usings become
/// ASP.NET Core's, and <c>CookieAuthenticationDefaults.AuthenticationType</c> becomes <c>.AuthenticationScheme</c>
/// (both are <c>"Cookies"</c>). Registering the middleware (<c>UseCookieAuthentication</c>, ...) is not done here.</para>
/// </remarks>
public sealed partial class OwinAuthenticationCallsCodemod : IProjectCodemod
{
    private const string Authentication = "Microsoft.AspNetCore.Authentication";

    public string Name => "owin-authentication-calls";

    public bool CanApply(ProjectSnapshot project) =>
        (WebSdk().IsMatch(project.ProjectText)
         || LibrarySdk().IsMatch(project.ProjectText) && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase))
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("GetOwinContext()", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => new Source(f.Key, f.Value, CSharpSyntaxTree.ParseText(f.Value).GetRoot())).ToList();
        using var controllers = AspNetCoreReceivers.Controllers(sources.Select(s => s.Content));
        var notes = new List<string>();
        var plan = new AsyncPlan(sources);
        var sites = new List<Site>();
        foreach (var source in sources.Where(s => s.Content.Contains("GetOwinContext()", StringComparison.Ordinal)))
        {
            sites.AddRange(Sites(source, notes));
        }

        // A method that cannot await keeps its calls, all of them.
        var awaiting = sites.Where(s => s.Awaits).Select(s => s.Method).Distinct().ToList();
        var blocked = new HashSet<MethodDeclarationSyntax>();
        foreach (var method in awaiting)
        {
            var why = "";
            if (method is null || !plan.TryAdd(method, out why))
            {
                blocked.Add(method!);
                foreach (var site in sites.Where(s => s.Method == method && s.Awaits))
                {
                    notes.Add($"{site.Source.Path}: line {Line(site.Node)}: OWIN Authentication.{site.Member} is left: "
                              + (method is null ? "it is not in a method" : why) + ". ASP.NET Core's is async; await it (ADR 0228).");
                }
            }
        }

        var kept = sites.Where(s => !(s.Awaits && (s.Method is null || blocked.Contains(s.Method)))).ToList();
        var edits = sources.ToDictionary(s => s.Path, _ => new List<(TextSpan Span, string Text)>(), StringComparer.Ordinal);
        foreach (var site in kept)
        {
            edits[site.Source.Path].Add((site.Node.Span, site.Text.Replace("CookieAuthenticationDefaults.AuthenticationType", "CookieAuthenticationDefaults.AuthenticationScheme", StringComparison.Ordinal)));
        }

        // A local set to the manager goes when all of its uses are rewritten.
        foreach (var group in kept.Where(s => s.Local is not null).GroupBy(s => s.Local!))
        {
            var source = group.First().Source;
            var uses = Uses(group.Key);
            if (uses.All(u => group.Any(s => s.Node.Span.Contains(u.Span))))
            {
                edits[source.Path].Add((WholeLines(source.Content, group.Key.FirstAncestorOrSelf<LocalDeclarationStatementSyntax>()!), ""));
            }
        }

        plan.AddEdits(edits);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var list = edits[source.Path];
            if (list.Count == 0)
            {
                continue;
            }

            var newline = ConstructorInjection.NewlineOf(source.Content);
            var namespaces = new List<string>();
            var hasSites = kept.Any(s => s.Source == source);
            if (hasSites)
            {
                SwapUsings(source, list, namespaces);
                if (kept.Any(s => s.Source == source && s.Text.Contains("ClaimsPrincipal", StringComparison.Ordinal)))
                {
                    namespaces.Add("System.Security.Claims");
                }
            }

            if (plan.UsesTask(source))
            {
                namespaces.Add("System.Threading.Tasks");
            }

            if (ConstructorInjection.AddUsings(source.Root, source.Content, newline, [.. namespaces.Distinct()]) is { } usings)
            {
                list.Add(usings);
            }

            files[source.Path] = ConstructorInjection.ApplyEdits(source.Content, list);
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>
    /// OWIN's security usings become ASP.NET Core's; the cookie constant follows. A file that still registers OWIN
    /// middleware (an <c>IAppBuilder</c>, <c>Use…Authentication</c>, <c>SetDefaultSignInAsAuthenticationType</c>) keeps
    /// OWIN's usings for that code, gets ASP.NET Core's beside them for the extension methods, and aliases the names both
    /// have that the file uses, so they mean ASP.NET Core's.
    /// </summary>
    private static void SwapUsings(Source source, List<(TextSpan Span, string Text)> edits, List<string> namespaces)
    {
        var usings = source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)).ToList();
        var names = usings.Select(u => u.Name?.ToString()).ToHashSet(StringComparer.Ordinal);
        if (RegistersOwinMiddleware(source.Root) && names.Any(n => n is "Microsoft.Owin.Security" or "Microsoft.Owin.Security.Cookies"))
        {
            namespaces.Add(Authentication);
            var identifiers = source.Root.DescendantTokens().Where(t => t.IsKind(SyntaxKind.IdentifierToken)).Select(t => t.ValueText).ToHashSet(StringComparer.Ordinal);
            var aliases = new (string Name, string Type)[]
            {
                ("AuthenticationProperties", Authentication + ".AuthenticationProperties"),
                ("CookieAuthenticationDefaults", Authentication + ".Cookies.CookieAuthenticationDefaults"),
            };
            var last = usings.Last();
            var newline = ConstructorInjection.NewlineOf(source.Content);
            var added = string.Concat(aliases
                .Where(a => identifiers.Contains(a.Name)
                            && !source.Root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias?.Name.Identifier.ValueText == a.Name))
                .Select(a => $"{newline}using {a.Name} = {a.Type};"));
            if (added.Length > 0)
            {
                edits.Add((new TextSpan(last.Span.End, 0), added));
            }

            RenameCookieConstant(source, edits);
            return;
        }

        foreach (var u in usings)
        {
            var replacement = u.Name?.ToString() switch
            {
                "Microsoft.Owin.Security" => Authentication,
                "Microsoft.Owin.Security.Cookies" => Authentication + ".Cookies",
                _ => null,
            };
            if (replacement is not null)
            {
                edits.Add((u.Name!.Span, replacement));
                names.Add(replacement);
            }
        }

        RenameCookieConstant(source, edits);
        if (!names.Contains(Authentication))
        {
            namespaces.Add(Authentication);
        }
    }

    private static void RenameCookieConstant(Source source, List<(TextSpan Span, string Text)> edits)
    {
        foreach (var access in source.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (access is { Name.Identifier.ValueText: "AuthenticationType", Expression: IdentifierNameSyntax { Identifier.ValueText: "CookieAuthenticationDefaults" } }
                && !edits.Any(e => e.Span.Contains(access.Span)))
            {
                edits.Add((access.Name.Span, "AuthenticationScheme"));
            }
        }
    }

    /// <summary>The file registers OWIN middleware: it names <c>IAppBuilder</c> or calls a <c>Use…Authentication</c> or <c>SetDefaultSignInAsAuthenticationType</c>.</summary>
    private static bool RegistersOwinMiddleware(SyntaxNode root) =>
        root.DescendantNodes().Any(n => n switch
        {
            IdentifierNameSyntax { Identifier.ValueText: "IAppBuilder" } => true,
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax m } =>
                m.Name.Identifier.ValueText is "SetDefaultSignInAsAuthenticationType"
                || m.Name.Identifier.ValueText.StartsWith("Use", StringComparison.Ordinal) && m.Name.Identifier.ValueText.EndsWith("Authentication", StringComparison.Ordinal),
            _ => false,
        });

    /// <summary>The rewritable uses of the authentication manager in <paramref name="source"/>.</summary>
    private static IEnumerable<Site> Sites(Source source, List<string> notes)
    {
        foreach (var access in source.Root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (Manager(access.Expression) is not var (context, local))
            {
                continue;
            }

            var member = access.Name.Identifier.ValueText;
            var method = access.FirstAncestorOrSelf<MethodDeclarationSyntax>();
            if (member == "User")
            {
                if (access.Parent is AssignmentExpressionSyntax assigned && assigned.Left == access)
                {
                    continue;
                }

                yield return new Site(source, access, $"{context}.User", member, false, method, local);
                continue;
            }

            if (member == "AuthenticationResponseGrant"
                && access.Parent is AssignmentExpressionSyntax { Parent: ExpressionStatementSyntax grantStatement } grant && grant.Left == access
                && grant.Right is ObjectCreationExpressionSyntax { Type: var grantType, ArgumentList.Arguments: [var principal, var grantProps] }
                && grantType.ToString().EndsWith("AuthenticationResponseGrant", StringComparison.Ordinal)
                && Identity(principal.Expression) is { } grantIdentity)
            {
                yield return new Site(source, grantStatement,
                    $"await {context}.SignInAsync({grantIdentity}.AuthenticationType, new ClaimsPrincipal({grantIdentity}), {grantProps});", member, true, method, local);
                continue;
            }

            if (access.Parent is not InvocationExpressionSyntax { Parent: ExpressionStatementSyntax statement } call || call.Expression != access)
            {
                continue;
            }

            var args = call.ArgumentList.Arguments.Select(a => a.Expression).ToList();
            var indent = Indent(source.Content, statement);
            var newline = ConstructorInjection.NewlineOf(source.Content);
            string? text = member switch
            {
                "SignIn" when args is [var props, IdentifierNameSyntax identity] =>
                    $"await {context}.SignInAsync({identity}.AuthenticationType, new ClaimsPrincipal({identity}), {props});",
                "SignIn" when args is [IdentifierNameSyntax identity] =>
                    $"await {context}.SignInAsync({identity}.AuthenticationType, new ClaimsPrincipal({identity}));",
                "SignOut" when args.Count == 0 => $"await {context}.SignOutAsync();",
                "SignOut" when args.All(IsSchemeName) =>
                    string.Join(newline + indent, args.Select(a => $"await {context}.SignOutAsync({a});")),
                "Challenge" when args.Count >= 2 && IsProperties(args[0], call) && args.Skip(1).All(IsSchemeName) =>
                    string.Join(newline + indent, args.Skip(1).Select(a => $"await {context}.ChallengeAsync({a}, {args[0]});")),
                "Challenge" when args.Count >= 1 && args.All(IsSchemeName) && !IsProperties(args[0], call) =>
                    string.Join(newline + indent, args.Select(a => $"await {context}.ChallengeAsync({a});")),
                _ => null,
            };
            if (text is null)
            {
                if (member is "SignIn" or "SignOut" or "Challenge")
                {
                    notes.Add($"{source.Path}: line {Line(call)}: OWIN Authentication.{member} is left: its arguments are not a shape "
                              + "owin-authentication-calls knows (ADR 0228).");
                }

                continue;
            }

            yield return new Site(source, statement, text, member, true, method, local);
        }
    }

    /// <summary>
    /// The context expression for <c>X.GetOwinContext().Authentication</c>, or for a local set to it, with that local's
    /// declarator; null when <paramref name="expression"/> is neither or <c>X</c> is not a known context or request.
    /// </summary>
    internal static (string Context, VariableDeclaratorSyntax? Local)? Manager(ExpressionSyntax expression)
    {
        if (expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Authentication" } authentication
            && Context(authentication.Expression) is { } direct)
        {
            return (direct, null);
        }

        if (expression is IdentifierNameSyntax name
            && name.FirstAncestorOrSelf<MemberDeclarationSyntax>() is { } member
            && member.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .FirstOrDefault(d => d.Identifier.ValueText == name.Identifier.ValueText) is { Initializer.Value: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Authentication" } value } local
            && local.Parent?.Parent is LocalDeclarationStatementSyntax
            && Context(value.Expression) is { } viaLocal)
        {
            return (viaLocal, local);
        }

        return null;
    }

    /// <summary>The ASP.NET Core context for <c>X.GetOwinContext()</c>: X itself, or a request's <c>HttpContext</c>.</summary>
    private static string? Context(ExpressionSyntax expression) =>
        expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetOwinContext" } get, ArgumentList.Arguments.Count: 0 }
            ? AspNetCoreReceivers.IsContext(get.Expression) ? get.Expression.ToString()
            : AspNetCoreReceivers.IsRequest(get.Expression) ? $"{get.Expression}.HttpContext"
            : null
            : null;

    /// <summary>The identity in <c>new ClaimsPrincipal(identity)</c>, or a bare identity: a name, so it is read once more safely.</summary>
    private static string? Identity(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => name.ToString(),
        ObjectCreationExpressionSyntax { Type: var type, ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax identity }] }
            when type.ToString().EndsWith("ClaimsPrincipal", StringComparison.Ordinal) => identity.ToString(),
        _ => null,
    };

    /// <summary>A scheme name: a string literal, a constant-looking member (<c>X.AuthenticationType</c>), or a name.</summary>
    private static bool IsSchemeName(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } or MemberAccessExpressionSyntax or IdentifierNameSyntax;

    /// <summary><c>new AuthenticationProperties...</c>, or a name the member declares or sets as one.</summary>
    private static bool IsProperties(ExpressionSyntax expression, SyntaxNode at) => expression switch
    {
        ObjectCreationExpressionSyntax creation => creation.Type.ToString().EndsWith("AuthenticationProperties", StringComparison.Ordinal),
        IdentifierNameSyntax name => at.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().Any(n => n switch
        {
            ParameterSyntax p => p.Identifier.ValueText == name.Identifier.ValueText && p.Type?.ToString().EndsWith("AuthenticationProperties", StringComparison.Ordinal) == true,
            VariableDeclarationSyntax v => v.Variables.Any(d => d.Identifier.ValueText == name.Identifier.ValueText)
                                           && (v.Type.ToString().EndsWith("AuthenticationProperties", StringComparison.Ordinal)
                                               || v.Type.IsVar && v.Variables.Any(d => d.Identifier.ValueText == name.Identifier.ValueText
                                                   && d.Initializer?.Value is ObjectCreationExpressionSyntax c && c.Type.ToString().EndsWith("AuthenticationProperties", StringComparison.Ordinal))),
            _ => false,
        }) == true,
        _ => false,
    };

    private static IEnumerable<IdentifierNameSyntax> Uses(VariableDeclaratorSyntax local) =>
        local.FirstAncestorOrSelf<MemberDeclarationSyntax>()!.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(i => i.Identifier.ValueText == local.Identifier.ValueText);

    internal static TextSpan WholeLines(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', node.Span.End);
        end = end < 0 ? content.Length : end + 1;
        return string.IsNullOrWhiteSpace(content[start..node.SpanStart]) && string.IsNullOrWhiteSpace(content[node.Span.End..end])
            ? TextSpan.FromBounds(start, end)
            : node.Span;
    }

    private static string Indent(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var text = content[start..node.SpanStart];
        return string.IsNullOrWhiteSpace(text) ? text : "";
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    internal sealed record Source(string Path, string Content, SyntaxNode Root);

    private sealed record Site(Source Source, SyntaxNode Node, string Text, string Member, bool Awaits, MethodDeclarationSyntax? Method, VariableDeclaratorSyntax? Local);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk\.Web""", RegexOptions.IgnoreCase)]
    private static partial Regex WebSdk();
}
