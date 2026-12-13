using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Turns a subclass of MVC 5's <c>AuthorizeAttribute</c> that overrides <c>AuthorizeCore</c> and/or
/// <c>HandleUnauthorizedRequest</c> into an <c>Attribute</c> that implements <c>IAuthorizationFilter</c> (ADR 0125).
/// Its overrides stay, as its own methods, and a generated <c>OnAuthorization</c> calls them as MVC 5 did: an
/// <c>[AllowAnonymous]</c> action skips the check, and a refused request goes to <c>HandleUnauthorizedRequest</c>.
/// </summary>
/// <remarks>
/// <para>In the methods: <c>base.AuthorizeCore(c)</c> is "signed in", <c>base.HandleUnauthorizedRequest(f)</c> a
/// challenge on the default scheme, <c>Request.IsAjaxRequest()</c> the <c>X-Requested-With</c> header,
/// <c>ActionDescriptor.ControllerDescriptor.ControllerName</c> and <c>ActionDescriptor.ActionName</c> the
/// <c>ControllerActionDescriptor</c>'s, and <c>new JsonResult { Data = x, JsonRequestBehavior = AllowGet }</c>
/// <c>new JsonResult(x)</c>.</para>
/// <para>A class that overrides <c>OnAuthorization(AuthorizationContext)</c> keeps it as its filter method (ADR 0177):
/// <c>public virtual</c>, taking <c>AuthorizationFilterContext</c>. <c>base.OnAuthorization(c)</c> calls a generated
/// <c>AuthorizeAttributeOnAuthorization</c> that does what MVC 5's did, and <c>HttpUnauthorizedResult</c> (a 401 that
/// sign-in middleware turned into the sign-in redirect) is a <c>ChallengeResult</c>. A subclass in the project that
/// overrides <c>OnAuthorization</c> keeps its override, with the new context type.</para>
/// <para>A class is left, with a note, when it overrides anything else, uses another member of
/// <c>AuthorizeAttribute</c> (<c>Roles</c>, <c>Users</c> it does not declare itself, another <c>base.</c> call), or has a
/// subclass in the project that overrides <c>AuthorizeCore</c> or <c>HandleUnauthorizedRequest</c>, or overrides
/// <c>OnAuthorization</c> when this class does not.</para>
/// </remarks>
public sealed class AuthorizeAttributeFilterCodemod : IProjectCodemod
{
    private const string Base = "AuthorizeAttribute";
    private const string Core = "AuthorizeCore";
    private const string Handle = "HandleUnauthorizedRequest";
    private const string OnAuthorization = "OnAuthorization";
    private const string Generated = "AuthorizeAttributeOnAuthorization";

    public string Name => "authorize-attribute-filter";

    public bool CanApply(ProjectSnapshot project) => project.Files.Any(f => IsSource(f.Key) && f.Value.Contains(Base, StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var parsed = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: f.Value.Contains(Base, StringComparison.Ordinal) ? CSharpSyntaxTree.ParseText(f.Value).GetRoot() : null))
            .ToList();
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        var roots = parsed.Select(f => f.Root ?? CSharpSyntaxTree.ParseText(f.Content).GetRoot()).ToList();
        var converted = new HashSet<string>(StringComparer.Ordinal);
        var plans = new List<(string Path, ClassDeclarationSyntax Type, BaseTypeSyntax BaseType)>();
        foreach (var (path, _, root) in parsed.Where(f => f.Root is not null))
        {
            foreach (var type in root!.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (type.BaseList?.Types.FirstOrDefault(b => SimpleName(b.Type) == Base && b.Type.ToString() is Base or "System.Web.Mvc." + Base) is not { } baseType)
                {
                    continue;
                }

                var name = type.Identifier.ValueText;
                if (Refusal(type, roots) is { } why)
                {
                    notes.Add($"{path}: {name} is left as a subclass of AuthorizeAttribute: {why}. Make it an IAuthorizationFilter by hand "
                              + "(see the forms-auth-to-cookie-auth recipe).");
                    continue;
                }

                converted.Add(name);
                plans.Add((path, type, baseType));
            }
        }

        foreach (var (path, content, root) in parsed.Where(f => f.Root is not null || converted.Any(n => f.Content.Contains(n, StringComparison.Ordinal))))
        {
            var fileRoot = root ?? CSharpSyntaxTree.ParseText(content).GetRoot();
            var edits = new List<(TextSpan Span, string Text)>();
            var descriptor = false;
            var newline = ConstructorInjection.NewlineOf(content);
            foreach (var (_, type, baseType) in plans.Where(p => p.Path == path))
            {
                var name = type.Identifier.ValueText;
                var own = OwnOnAuthorization(type);
                edits.AddRange(Convert(type, baseType, newline, ref descriptor));
                notes.Add(own is null
                    ? $"{path}: {name} is now an authorization filter (ADR 0125): an Attribute and IAuthorizationFilter whose "
                      + "OnAuthorization skips [AllowAnonymous] actions and calls its own AuthorizeCore and HandleUnauthorizedRequest. A "
                      + "request that is not signed in is challenged, so an Ajax request gets a 401 where forms authentication "
                      + "redirected. IsAjaxRequest() now reads only the X-Requested-With header, and a JsonResult is written with "
                      + "the app's JSON options."
                    : $"{path}: {name} is now an authorization filter (ADR 0177): its OnAuthorization takes an AuthorizationFilterContext, "
                      + $"base.OnAuthorization calls {Generated} (skip [AllowAnonymous], else challenge a request that is not signed in), "
                      + "and HttpUnauthorizedResult is a ChallengeResult, so a refused user still goes to sign in; a message passed to it "
                      + "was only the status description and is gone. MVC 5's filter context members that ASP.NET Core lacks "
                      + "(Controller, RequestContext) are left to fail to compile, and properties set by a DI container ([Dependency]) "
                      + "are not set on an attribute: resolve services from filterContext.HttpContext.RequestServices.");
            }

            // A subclass of a converted class that overrides OnAuthorization keeps its override, with the new context type.
            foreach (var type in fileRoot.DescendantNodes().OfType<ClassDeclarationSyntax>()
                         .Where(c => c.BaseList?.Types.FirstOrDefault() is { } first && converted.Contains(SimpleName(first.Type))))
            {
                if (OwnOnAuthorization(type) is { } method)
                {
                    edits.Add((method.ParameterList.Parameters[0].Type!.Span, "AuthorizationFilterContext"));
                    edits.AddRange(BodyEdits(method.Body!, ref descriptor, generated: false));
                    notes.Add($"{path}: {type.Identifier.ValueText} overrides its authorization filter's OnAuthorization, now with an "
                              + "AuthorizationFilterContext (ADR 0177).");
                }
            }

            if (edits.Count == 0)
            {
                continue;
            }

            string[] usings = ["System", "System.Linq", "Microsoft.AspNetCore.Authorization", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Mvc", "Microsoft.AspNetCore.Mvc.Filters"];
            if (ConstructorInjection.AddUsings(fileRoot, content, newline,
                    descriptor ? [.. usings, "Microsoft.AspNetCore.Mvc.Controllers"] : usings) is { } added)
            {
                edits.Add(added);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>The class's <c>override void OnAuthorization(AuthorizationContext)</c> with a body, or null.</summary>
    private static MethodDeclarationSyntax? OwnOnAuthorization(ClassDeclarationSyntax type) =>
        type.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == OnAuthorization
            && m.Modifiers.Any(SyntaxKind.OverrideKeyword) && m.Body is not null && m.ReturnType.ToString() == "void"
            && m.ParameterList.Parameters is [{ Type: { } parameter }] && SimpleName(parameter) == "AuthorizationContext");

    /// <summary>Why the class cannot be converted, or null.</summary>
    private static string? Refusal(ClassDeclarationSyntax type, IEnumerable<SyntaxNode> roots)
    {
        var own = OwnOnAuthorization(type);
        foreach (var member in type.Members)
        {
            if (member is MethodDeclarationSyntax method && method.Modifiers.Any(SyntaxKind.OverrideKeyword))
            {
                if (method == own)
                {
                    continue;
                }

                var expected = method.Identifier.ValueText switch
                {
                    Core => (Return: "bool", Parameter: "HttpContextBase"),
                    Handle => (Return: "void", Parameter: "AuthorizationContext"),
                    _ => default,
                };
                if (expected == default || method.Body is null || method.ReturnType.ToString() != expected.Return
                    || method.ParameterList.Parameters is not [{ Type: { } parameter }]
                    // http-abstractions (ADR 0203) runs first and turns HttpContextBase into HttpContext.
                    || SimpleName(parameter) != expected.Parameter && !(expected.Parameter == "HttpContextBase" && parameter.ToString() is "HttpContext" or "Microsoft.AspNetCore.Http.HttpContext"))
                {
                    return $"it overrides {method.Identifier.ValueText}";
                }
            }
            else if (member is MethodDeclarationSyntax { Identifier.ValueText: OnAuthorization or Generated } || member is PropertyDeclarationSyntax { Modifiers: var modifiers } && modifiers.Any(SyntaxKind.OverrideKeyword))
            {
                return "it declares a member AuthorizeAttribute had";
            }
        }

        // Its own Roles or Users (Bonobo's `public new string Roles`) are its own: they don't use AuthorizeAttribute's.
        var declared = type.Members.SelectMany(m => m switch
        {
            PropertyDeclarationSyntax property => [property.Identifier.ValueText],
            FieldDeclarationSyntax field => field.Declaration.Variables.Select(v => v.Identifier.ValueText),
            _ => [],
        }).ToHashSet(StringComparer.Ordinal);
        if (type.DescendantNodes().OfType<IdentifierNameSyntax>().FirstOrDefault(i => i.Identifier.ValueText is "Roles" or "Users" or "Order" or "TypeId"
                && !declared.Contains(i.Identifier.ValueText)
                && !(i.Parent is MemberAccessExpressionSyntax access && access.Name == i && access.Expression is not BaseExpressionSyntax)) is { } inherited)
        {
            return $"it uses AuthorizeAttribute's {inherited.Identifier.ValueText}";
        }

        if (type.DescendantNodes().OfType<BaseExpressionSyntax>().FirstOrDefault(b => !IsBaseCall(b, Core) && !IsBaseCall(b, Handle)
                && !(own is not null && IsBaseCall(b, OnAuthorization) && b.Ancestors().Contains(own) && b.Parent?.Parent?.Parent is ExpressionStatementSyntax)) is { } other)
        {
            return $"it calls {other.Parent}";
        }

        var name = type.Identifier.ValueText;
        foreach (var subclass in roots.SelectMany(r => r.DescendantNodes().OfType<ClassDeclarationSyntax>())
                     .Where(c => c.BaseList?.Types.Any(b => SimpleName(b.Type) == name) == true))
        {
            var overrides = subclass.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText is Core or Handle or OnAuthorization).ToList();
            // A subclass may override OnAuthorization when this class has its own, which stays virtual (ADR 0177).
            if (overrides.Any(m => m.Identifier.ValueText != OnAuthorization || own is null || m != OwnOnAuthorization(subclass)))
            {
                return "a subclass overrides its authorization";
            }
        }

        return null;
    }

    private static bool IsBaseCall(BaseExpressionSyntax node, string method) =>
        node.Parent is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name, Parent: InvocationExpressionSyntax } && name == method;

    private static List<(TextSpan Span, string Text)> Convert(ClassDeclarationSyntax type, BaseTypeSyntax baseType, string newline, ref bool descriptor)
    {
        var edits = new List<(TextSpan Span, string Text)> { (baseType.Span, "Attribute, IAuthorizationFilter") };
        var sealedClass = type.Modifiers.Any(SyntaxKind.SealedKeyword);
        var own = OwnOnAuthorization(type);
        var methods = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Modifiers.Any(SyntaxKind.OverrideKeyword) && m != own).ToList();

        // `public new string Roles`: AuthorizeAttribute's Roles is gone, so there is nothing left to hide (CS0109).
        foreach (var property in type.Members.OfType<PropertyDeclarationSyntax>())
        {
            if (property.Modifiers.FirstOrDefault(m => m.IsKind(SyntaxKind.NewKeyword)) is { RawKind: not 0 } hiding)
            {
                edits.Add((TextSpan.FromBounds(hiding.SpanStart, hiding.GetNextToken().SpanStart), ""));
            }
        }

        foreach (var method in methods)
        {
            var modifiers = method.Modifiers;
            var text = sealedClass
                ? string.Join(" ", new[] { "private" }.Concat(modifiers.Where(m => !m.IsKind(SyntaxKind.OverrideKeyword) && !SyntaxFacts.IsAccessibilityModifier(m.Kind())).Select(m => m.Text)))
                : string.Join(" ", modifiers.Select(m => m.IsKind(SyntaxKind.OverrideKeyword) ? "virtual" : m.Text));
            edits.Add((TextSpan.FromBounds(modifiers.First().SpanStart, modifiers.Last().Span.End), text));
            var parameter = method.ParameterList.Parameters[0].Type!;
            edits.Add((parameter.Span, method.Identifier.ValueText == Core ? "HttpContext" : "AuthorizationFilterContext"));
            edits.AddRange(BodyEdits(method.Body!, ref descriptor, generated: false));
        }

        var core = methods.Any(m => m.Identifier.ValueText == Core);
        var handle = methods.Any(m => m.Identifier.ValueText == Handle);
        if (own is not null)
        {
            var modifiers = own.Modifiers;
            edits.Add((TextSpan.FromBounds(modifiers.First().SpanStart, modifiers.Last().Span.End), sealedClass ? "public" : "public virtual"));
            edits.Add((own.ParameterList.Parameters[0].Type!.Span, "AuthorizationFilterContext"));
            edits.AddRange(BodyEdits(own.Body!, ref descriptor, generated: true));
            if (!own.Body!.DescendantNodes().OfType<BaseExpressionSyntax>().Any(b => IsBaseCall(b, OnAuthorization)))
            {
                return edits;
            }

            // What base.OnAuthorization did, after the method (ADR 0177).
            var ownIndent = Indent(own);
            string[] baseLines =
            [
                "",
                "/// <summary>What MVC 5's AuthorizeAttribute.OnAuthorization did (ADR 0177).</summary>",
                $"{(sealedClass ? "private" : "protected")} void {Generated}(AuthorizationFilterContext filterContext)",
                "{",
                "    if (filterContext.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())",
                "    {",
                "        return;",
                "    }",
                "",
                core ? "    if (!AuthorizeCore(filterContext.HttpContext))" : "    if (filterContext.HttpContext.User.Identity?.IsAuthenticated != true)",
                "    {",
                handle ? "        HandleUnauthorizedRequest(filterContext);" : "        filterContext.Result = new ChallengeResult();",
                "    }",
                "}",
            ];
            edits.Add((new TextSpan(own.Span.End, 0), string.Concat(baseLines.Select(l => newline + (l.Length == 0 ? "" : ownIndent + l)))));
            return edits;
        }

        var first = type.Members.FirstOrDefault();
        var indent = first is null ? Indent(type) + "    " : Indent(first);
        var anchor = LineStart((SyntaxNode?)methods.FirstOrDefault() ?? (SyntaxNode?)first ?? type.CloseBraceToken.Parent!, first is null ? type.CloseBraceToken.SpanStart : null);
        string[] lines =
        [
            "public void OnAuthorization(AuthorizationFilterContext filterContext)",
            "{",
            "    // As MVC 5's AuthorizeAttribute did (ADR 0125): [AllowAnonymous] skips the check; a refused request is handled.",
            "    if (filterContext.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())",
            "    {",
            "        return;",
            "    }",
            "",
            core ? "    if (!AuthorizeCore(filterContext.HttpContext))" : "    if (filterContext.HttpContext.User.Identity?.IsAuthenticated != true)",
            "    {",
            handle ? "        HandleUnauthorizedRequest(filterContext);" : "        filterContext.Result = new ChallengeResult();",
            "    }",
            "}",
        ];
        var generated = string.Concat(lines.Select(l => (l.Length == 0 ? "" : indent + l) + newline));
        var leading = first is null ? "" : newline;
        edits.Add((new TextSpan(anchor, 0), first is null ? generated : generated + leading));
        return edits;
    }

    /// <param name="generated">Whether <c>base.OnAuthorization(c);</c> calls the generated method (the class's own
    /// <c>OnAuthorization</c>), not the converted parent's virtual one (a subclass's).</param>
    private static List<(TextSpan Span, string Text)> BodyEdits(BlockSyntax body, ref bool descriptor, bool generated)
    {
        var edits = new List<(TextSpan Span, string Text)>();
        foreach (var node in body.DescendantNodes())
        {
            switch (node)
            {
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.ValueText: OnAuthorization } access }
                    when generated:
                    edits.Add((access.Span, Generated));
                    break;
                // A 401 that forms authentication or OWIN cookies turned into the sign-in redirect: the challenge does the same.
                case ObjectCreationExpressionSyntax { Type: var created } unauthorized when SimpleName(created) == "HttpUnauthorizedResult":
                    edits.Add((unauthorized.Span, "new ChallengeResult()"));
                    break;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression, Right: TypeSyntax checkedType } when SimpleName(checkedType) == "HttpUnauthorizedResult":
                    edits.Add((checkedType.Span, "ChallengeResult"));
                    break;
                // base.AuthorizeCore(c): MVC 5 checked the user was signed in (and Roles/Users, which this class does not set).
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.ValueText: Core }, ArgumentList.Arguments: [var context] } call:
                    edits.Add((call.Span, Wrap(call, $"{context}.User.Identity?.IsAuthenticated == true")));
                    break;
                case ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.ValueText: Handle }, ArgumentList.Arguments: [var filter] } } statement:
                    edits.Add((statement.Span, $"{filter}.Result = new ChallengeResult();"));
                    break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsAjaxRequest", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request" } request }, ArgumentList.Arguments.Count: 0 } ajax:
                    edits.Add((ajax.Span, Wrap(ajax, $"{request}.Headers[\"X-Requested-With\"] == \"XMLHttpRequest\"")));
                    break;
                case MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "ControllerName",
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ControllerDescriptor", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionDescriptor" } actionDescriptor },
                } controllerName:
                    edits.Add((controllerName.Span, $"((ControllerActionDescriptor){actionDescriptor}).ControllerName"));
                    descriptor = true;
                    break;
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionName", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ActionDescriptor" } actionDescriptor } actionName:
                    edits.Add((actionName.Span, $"((ControllerActionDescriptor){actionDescriptor}).ActionName"));
                    descriptor = true;
                    break;
                case ObjectCreationExpressionSyntax { Type: var created, ArgumentList: null or { Arguments.Count: 0 }, Initializer.Expressions: var assignments } json
                    when SimpleName(created) == "JsonResult" && JsonData(assignments) is { } data:
                    edits.Add((json.Span, $"new JsonResult({data})"));
                    break;
            }
        }

        // An edit inside another's span (a JsonResult inside an Ajax branch is not; a descriptor inside base.AuthorizeCore could be) is dropped.
        return [.. edits.Where(e => !edits.Any(o => o != e && o.Span.Contains(e.Span)))];
    }

    /// <summary>The <c>Data</c> of <c>{ Data = x, JsonRequestBehavior = JsonRequestBehavior.AllowGet }</c>, in either order.</summary>
    private static ExpressionSyntax? JsonData(SeparatedSyntaxList<ExpressionSyntax> assignments)
    {
        if (assignments.Count != 2 || assignments.Any(a => a is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax }))
        {
            return null;
        }

        var pairs = assignments.Cast<AssignmentExpressionSyntax>().ToDictionary(a => ((IdentifierNameSyntax)a.Left).Identifier.ValueText, a => a.Right);
        return pairs.TryGetValue("Data", out var data) && pairs.TryGetValue("JsonRequestBehavior", out var behavior)
               && behavior is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AllowGet", Expression: var owner } && SimpleName(owner) == "JsonRequestBehavior"
            ? data
            : null;
    }

    /// <summary>A comparison in parentheses unless where it stands needs none.</summary>
    private static string Wrap(ExpressionSyntax replaced, string comparison) =>
        replaced.Parent is ReturnStatementSyntax or IfStatementSyntax or EqualsValueClauseSyntax or ArgumentSyntax or ParenthesizedExpressionSyntax
            or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression }
            ? comparison
            : $"({comparison})";

    /// <summary>The start of the line <paramref name="node"/>'s comments, attributes or first token are on, or of <paramref name="at"/>'s line.</summary>
    private static int LineStart(SyntaxNode node, int? at)
    {
        var start = at ?? node.GetLeadingTrivia().FirstOrDefault(t => !t.IsKind(SyntaxKind.WhitespaceTrivia) && !t.IsKind(SyntaxKind.EndOfLineTrivia)) switch
        {
            { RawKind: 0 } => node.SpanStart,
            var comment => comment.SpanStart,
        };
        var text = node.SyntaxTree.GetText();
        return text.Lines.GetLineFromPosition(start).Start;
    }

    private static string Indent(SyntaxNode node)
    {
        var whitespace = node.GetLeadingTrivia().LastOrDefault(t => t.IsKind(SyntaxKind.WhitespaceTrivia));
        return whitespace.IsKind(SyntaxKind.WhitespaceTrivia) ? whitespace.ToString() : "";
    }

    private static string SimpleName(SyntaxNode type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
}
