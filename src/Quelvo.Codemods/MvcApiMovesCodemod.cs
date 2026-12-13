using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves MVC 5 controller code to the ASP.NET Core names that mean the same thing (eShop MVC log entry 5, #26 rank 5).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>using System.Web.Mvc;</c> → <c>using Microsoft.AspNetCore.Mvc;</c>, plus <c>using Microsoft.AspNetCore.Mvc.Rendering;</c>
/// when the file uses <c>SelectList</c>, <c>SelectListItem</c>, <c>MultiSelectList</c> or <c>SelectListGroup</c>;
/// <c>using System.Web.Mvc.Html;</c> → <c>using Microsoft.AspNetCore.Mvc.Rendering;</c>; with
/// <c>using Microsoft.AspNetCore.Mvc.Filters;</c> too when the file names an action, result or exception filter type
/// (ADR 0117); plus
/// <c>using Microsoft.AspNetCore.Authorization;</c> when the file uses <c>[Authorize]</c> or <c>[AllowAnonymous]</c>,
/// unless it subclasses <c>AuthorizeAttribute</c> or names <c>Users</c> (ADR 0088).</item>
/// <item><c>new HttpStatusCodeResult(HttpStatusCode.X)</c> or <c>(n)</c>: in a controller, <c>BadRequest()</c>,
/// <c>NotFound()</c>, <c>Unauthorized()</c>, <c>NoContent()</c>, <c>Ok()</c>, otherwise <c>StatusCode(...)</c>;
/// elsewhere (filters, helpers, static methods) <c>new StatusCodeResult(...)</c>.</item>
/// <item><c>HttpNotFound()</c> → <c>NotFound()</c>; <c>new HttpNotFoundResult()</c> → <c>new NotFoundResult()</c>, anywhere.</item>
/// <item><c>[Bind(Include = "...")]</c> → <c>[Bind("...")]</c>.</item>
/// <item><c>routeData.GetRequiredString(key)</c> → <c>((string)routeData.Values[key])</c>, on route data: <c>x.RouteData</c>,
/// a name declared <c>RouteData</c> or set from <c>x.RouteData</c>, or a name with <c>routeData</c> in it. MVC 5 threw
/// when the value was missing or empty; this reads null. Left in a file that declares its own <c>GetRequiredString</c>.</item>
/// <item><c>Request.Url.Scheme</c> → <c>Request.Scheme</c>.</item>
/// <item><c>Json(data, JsonRequestBehavior.AllowGet)</c> in a controller → <c>Json(data)</c>: ASP.NET Core answers GET
/// requests with JSON without being asked (ADR 0092). <c>DenyGet</c> is left: MVC 5 refused a GET there, and
/// ASP.NET Core would answer it, so whether to add <c>[HttpPost]</c> is a decision. Left too when the file declares its
/// own <c>Json</c> method.</item>
/// <item><c>DependencyResolver.Current.GetService&lt;T&gt;()</c> (and <c>GetService(typeof(T))</c>, <c>GetServices</c>) in a
/// controller → <c>HttpContext.RequestServices...</c>, with <c>using Microsoft.Extensions.DependencyInjection;</c> for the
/// extension methods (ADR 0112).</item>
/// <item><c>Server.MachineName</c> (a controller's, <c>HttpContext.Server</c>'s or <c>HttpContext.Current.Server</c>'s)
/// → <c>Environment.MachineName</c> (ADR 0105).</item>
/// </list>
/// <c>new HttpStatusCodeResult(code, description)</c> loses the description, which MVC 5 sent as the reason phrase
/// (HTTP/2 has none): ASP.NET Core's <c>StatusCode(code, value)</c> would write it as the body instead (ADR 0104). Kept
/// when the description is not plain text (a call that could do something).
/// Left alone, because ASP.NET Core's nearest overload means something else: <c>HttpNotFound</c> with a status
/// description,
/// <c>[Bind(Exclude = ...)]</c>, and <c>HttpStatusCode.Forbidden</c> as <c>Forbid()</c> (an authentication challenge,
/// not a plain 403). Syntax only: a controller is a class whose base type name ends in "Controller" or "ControllerBase".
/// </remarks>
public sealed class MvcApiMovesCodemod : ICodemod
{
    private const string AspNetCoreMvc = "Microsoft.AspNetCore.Mvc";
    private const string Rendering = "Microsoft.AspNetCore.Mvc.Rendering";
    private const string Authorization = "Microsoft.AspNetCore.Authorization";
    private const string Filters = "Microsoft.AspNetCore.Mvc.Filters";

    /// <summary>MVC 5 filter types whose ASP.NET Core namesakes live in <c>Microsoft.AspNetCore.Mvc.Filters</c> (ADR 0117).</summary>
    private static readonly HashSet<string> FilterTypes = new(StringComparer.Ordinal)
    {
        "ActionFilterAttribute", "IActionFilter", "IResultFilter", "IExceptionFilter",
        "ActionExecutingContext", "ActionExecutedContext", "ResultExecutingContext", "ResultExecutedContext", "ExceptionContext",
    };

    private static readonly Dictionary<string, string> StatusHelpers = new(StringComparer.Ordinal)
    {
        ["BadRequest"] = "BadRequest()",
        ["NotFound"] = "NotFound()",
        ["Unauthorized"] = "Unauthorized()",
        ["NoContent"] = "NoContent()",
        ["OK"] = "Ok()",
    };

    private static readonly HashSet<string> RenderingTypes =
        new(StringComparer.Ordinal) { "SelectList", "SelectListItem", "MultiSelectList", "SelectListGroup" };

    public string Name => "mvc-api-moves";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && (file.Content.Contains("System.Web.Mvc", StringComparison.Ordinal)
            || file.Content.Contains("HttpStatusCodeResult", StringComparison.Ordinal)
            || file.Content.Contains("HttpNotFound", StringComparison.Ordinal)
            || file.Content.Contains("Include", StringComparison.Ordinal)
            || file.Content.Contains(".Url.Scheme", StringComparison.Ordinal)
            || file.Content.Contains("JsonRequestBehavior", StringComparison.Ordinal)
            || file.Content.Contains("Server.MachineName", StringComparison.Ordinal)
            || file.Content.Contains("DependencyResolver.Current", StringComparison.Ordinal)
            || file.Content.Contains(".GetRequiredString(", StringComparison.Ordinal));

    public CodemodFile Apply(CodemodFile file)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var edits = new List<(TextSpan Span, string Text)>();

        UsingEdits(root, content, edits);
        var ownJson = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "Json");
        var ownRequiredString = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "GetRequiredString");
        var serviceExtensions = false;

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case ObjectCreationExpressionSyntax creation when SimpleName(creation.Type) == "HttpStatusCodeResult":
                    if (StatusCodeResult(creation) is { } replacement)
                    {
                        edits.Add((creation.Span, replacement));
                    }

                    break;

                case ObjectCreationExpressionSyntax { ArgumentList: null or { Arguments.Count: 0 }, Initializer: null } notFound
                    when SimpleName(notFound.Type) == "HttpNotFoundResult":
                    edits.Add((notFound.Type.Span, "NotFoundResult"));
                    break;

                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetRequiredString", Expression: var routeData },
                    ArgumentList.Arguments: [{ NameColon: null, RefKindKeyword.RawKind: 0 } key],
                } required when !ownRequiredString && IsRouteData(routeData):
                    edits.Add((required.Span, $"((string){routeData}.Values[{key}])"));
                    break;

                case InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "HttpNotFound" } name, ArgumentList.Arguments.Count: 0 }:
                    edits.Add((name.Span, "NotFound"));
                    break;

                case AttributeSyntax attribute when SimpleName(attribute.Name) is "Bind" or "BindAttribute":
                    if (attribute.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "Include") is { } include
                        && !attribute.ArgumentList.Arguments.Any(a => a.NameEquals?.Name.Identifier.ValueText == "Exclude"))
                    {
                        // `Include = "..."` → `"..."`, moved first because a positional argument must lead.
                        var others = attribute.ArgumentList.Arguments.Where(a => a != include).Select(a => a.ToString());
                        edits.Add((attribute.ArgumentList.Span, $"({string.Join(", ", [include.Expression.ToString(), .. others])})"));
                    }

                    break;

                case InvocationExpressionSyntax
                {
                    Expression: IdentifierNameSyntax { Identifier.ValueText: "Json" }
                        or MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name.Identifier.ValueText: "Json" },
                    ArgumentList.Arguments: [{ NameColon: null } data, { NameColon: null, Expression: MemberAccessExpressionSyntax behavior }],
                } json when !ownJson && behavior.Name.Identifier.ValueText == "AllowGet" && IsJsonRequestBehavior(behavior.Expression)
                            && InControllerInstance(json):
                    edits.Add((TextSpan.FromBounds(data.Span.End, behavior.Span.End), ""));
                    break;

                case MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "Scheme",
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Url" } url,
                } when IsRequest(url.Expression):
                    edits.Add((TextSpan.FromBounds(url.OperatorToken.SpanStart, url.Name.Span.End), ""));
                    break;

                // MVC 5's service locator in a controller: the request's services, Autofac's request scope too (ADR 0112).
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name: var method, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current" } current },
                } when method.Identifier.ValueText is "GetService" or "GetServices"
                       && current.Expression.ToString() is "DependencyResolver" or "System.Web.Mvc.DependencyResolver"
                       && InControllerInstance(node):
                    edits.Add((current.Span, "HttpContext.RequestServices"));
                    serviceExtensions |= method is GenericNameSyntax || method.Identifier.ValueText == "GetServices";
                    break;

                // HttpServerUtility.MachineName was the machine's name (ADR 0105).
                case MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MachineName", Expression: var server } machine when IsServer(server):
                    edits.Add((machine.Span, root.DescendantNodes().OfType<UsingDirectiveSyntax>().Any(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)
                                                                                                         && u.Name?.ToString() == "System")
                        ? "Environment.MachineName"
                        : "System.Environment.MachineName"));
                    break;
            }
        }

        if (serviceExtensions
            && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), "Microsoft.Extensions.DependencyInjection") is { } usings)
        {
            edits.Add(usings);
        }

        if (edits.Count == 0)
        {
            return file;
        }

        var builder = new StringBuilder(content);
        foreach (var (span, text) in edits.OrderByDescending(e => e.Span.Start))
        {
            builder.Remove(span.Start, span.Length).Insert(span.Start, text);
        }

        var result = builder.ToString();
        return result == content ? file : file with { Content = result };
    }

    private static void UsingEdits(SyntaxNode root, string content, List<(TextSpan, string)> edits)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
            .ToList();
        var names = usings.Select(u => u.Name?.ToString()).ToHashSet(StringComparer.Ordinal);
        var needsRendering = root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => RenderingTypes.Contains(i.Identifier.ValueText))
                             || root.DescendantNodes().OfType<GenericNameSyntax>().Any(g => RenderingTypes.Contains(g.Identifier.ValueText));
        var haveMvc = names.Contains(AspNetCoreMvc);
        var haveRendering = names.Contains(Rendering);
        var needsFilters = !names.Contains(Filters)
                           && root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => FilterTypes.Contains(i.Identifier.ValueText) && !(i.Parent is MemberAccessExpressionSyntax member && member.Name == i));
        var needsAuthorization = NeedsAuthorization(root) && !names.Contains(Authorization);

        foreach (var directive in usings)
        {
            switch (directive.Name?.ToString())
            {
                case "System.Web.Mvc":
                    var replacement = haveMvc ? "" : $"using {AspNetCoreMvc};";
                    haveMvc = true;
                    if (needsAuthorization)
                    {
                        replacement += (replacement.Length > 0 ? Newline(content) + Indent(content, directive) : "") + $"using {Authorization};";
                        needsAuthorization = false;
                    }

                    if (needsRendering && !haveRendering)
                    {
                        replacement += (replacement.Length > 0 ? Newline(content) + Indent(content, directive) : "") + $"using {Rendering};";
                        haveRendering = true;
                    }

                    if (needsFilters)
                    {
                        replacement += (replacement.Length > 0 ? Newline(content) + Indent(content, directive) : "") + $"using {Filters};";
                        needsFilters = false;
                    }

                    edits.Add(replacement.Length > 0 ? (directive.Span, replacement) : (WholeLine(content, directive), ""));
                    break;

                case "System.Web.Mvc.Html":
                    if (haveRendering)
                    {
                        edits.Add((WholeLine(content, directive), ""));
                    }
                    else
                    {
                        edits.Add((directive.Span, $"using {Rendering};"));
                        haveRendering = true;
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// <c>[Authorize]</c> or <c>[AllowAnonymous]</c> on the file's code, which ASP.NET Core keeps in
    /// <c>Microsoft.AspNetCore.Authorization</c> (ADR 0088). Not when the file subclasses MVC 5's
    /// <c>AuthorizeAttribute</c> (<c>authorize-attribute-filter</c> makes it an authorization filter, ADR 0125, which
    /// adds the usings it needs; ASP.NET Core's <c>AuthorizeAttribute</c> would only trade one error for others),
    /// nor when an <c>[Authorize]</c> names <c>Users</c>, which ASP.NET Core has no property for.
    /// </summary>
    private static bool NeedsAuthorization(SyntaxNode root)
    {
        var attributes = root.DescendantNodes().OfType<AttributeSyntax>()
            .Where(a => SimpleName(a.Name) is "Authorize" or "AuthorizeAttribute" or "AllowAnonymous" or "AllowAnonymousAttribute")
            .ToList();
        return attributes.Count > 0
               && !attributes.Any(a => a.ArgumentList?.Arguments.Any(x => x.NameEquals?.Name.Identifier.ValueText == "Users") == true)
               && !root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                   .Any(c => c.BaseList?.Types.Any(b => SimpleName(b.Type) == "AuthorizeAttribute") == true);
    }

    /// <summary>The replacement for <c>new HttpStatusCodeResult(...)</c>, or null to leave it.</summary>
    private static string? StatusCodeResult(ObjectCreationExpressionSyntax creation)
    {
        // A status description was the reason phrase, never the body: it goes (ADR 0104), unless working it out could do something.
        if (creation.ArgumentList is not { Arguments: [var argument, ..] } arguments || arguments.Arguments.Count > 2 || creation.Initializer is not null
            || (arguments.Arguments.Count == 2 && !IsPlainText(arguments.Arguments[1].Expression)))
        {
            return null;
        }

        var expression = argument.Expression;
        var member = expression is MemberAccessExpressionSyntax access && SimpleName(access.Expression) == "HttpStatusCode"
            ? access.Name.Identifier.ValueText
            : null;
        var code = member is not null ? $"(int){expression}" : expression.ToString();

        if (!InControllerInstance(creation))
        {
            return $"new StatusCodeResult({code})";
        }

        return member is not null && StatusHelpers.TryGetValue(member, out var helper) ? helper : $"StatusCode({code})";
    }

    /// <summary>Text that working out does nothing else: a literal, an interpolated string, a member (a resource), or <c>string.Format</c>.</summary>
    private static bool IsPlainText(ExpressionSyntax expression) => expression switch
    {
        LiteralExpressionSyntax or InterpolatedStringExpressionSyntax or MemberAccessExpressionSyntax or IdentifierNameSyntax => true,
        InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Format", Expression: var type } }
            => type.ToString() is "string" or "String",
        _ => false,
    };

    /// <summary>
    /// System.Web's <c>HttpServerUtility</c>: <c>HttpContext.Server</c>, <c>HttpContext.Current.Server</c>, or a
    /// controller's own <c>Server</c> (bare or <c>this.Server</c>).
    /// </summary>
    private static bool IsServer(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "Server" } => InControllerInstance(expression),
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Server", Expression: var on } => on switch
        {
            ThisExpressionSyntax => InControllerInstance(expression),
            IdentifierNameSyntax { Identifier.ValueText: "HttpContext" } => true,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Current", Expression: var context } => context.ToString() is "HttpContext" or "System.Web.HttpContext",
            _ => false,
        },
        _ => false,
    };

    /// <summary>Inside a non-static member of a class whose base type looks like a controller.</summary>
    private static bool InControllerInstance(SyntaxNode node)
    {
        var member = node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault(m => m is not ClassDeclarationSyntax);
        if (member is null || member.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            return false;
        }

        return member.Parent is ClassDeclarationSyntax { BaseList.Types: [var first, ..] }
               && SimpleName(first.Type) is var name
               && (name.EndsWith("Controller", StringComparison.Ordinal) || name.EndsWith("ControllerBase", StringComparison.Ordinal));
    }

    /// <summary><c>JsonRequestBehavior</c>, bare or qualified by its namespace.</summary>
    private static bool IsJsonRequestBehavior(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "JsonRequestBehavior" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "JsonRequestBehavior" } qualified => qualified.Expression.ToString() is "System.Web.Mvc" or "global::System.Web.Mvc",
        _ => false,
    };

    private static bool IsRequest(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax { Identifier.ValueText: "Request" } => true,
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Request" } => true,
        _ => false,
    };

    /// <summary>Route data by its shape: <c>x.RouteData</c>, a name declared or set as route data, or named for it.</summary>
    private static bool IsRouteData(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RouteData" } => true,
        IdentifierNameSyntax name when name.Identifier.ValueText.Contains("routedata", StringComparison.OrdinalIgnoreCase) => true,
        IdentifierNameSyntax name => name.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes().Any(n => n switch
        {
            ParameterSyntax p => p.Identifier.ValueText == name.Identifier.ValueText && p.Type is { } t && SimpleName(t) == "RouteData",
            VariableDeclarationSyntax v => v.Variables.Any(d => d.Identifier.ValueText == name.Identifier.ValueText
                && (!v.Type.IsVar && SimpleName(v.Type) == "RouteData"
                    || d.Initializer?.Value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RouteData" })),
            _ => false,
        }) == true,
        _ => false,
    };

    private static string SimpleName(SyntaxNode type) => type switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        _ => type.ToString(),
    };

    private static string Newline(string content) => content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    private static string Indent(string content, SyntaxNode node)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var before = content[lineStart..node.SpanStart];
        return string.IsNullOrWhiteSpace(before) ? before : "";
    }

    /// <summary>The node's whole line, line break included, when nothing else is on it; otherwise just the node.</summary>
    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var start = node.SpanStart - Indent(content, node).Length;
        var end = node.Span.End;
        while (end < content.Length && content[end] is ' ' or '\t')
        {
            end++;
        }

        if (start < node.SpanStart || start == 0 || content[start - 1] == '\n')
        {
            if (end < content.Length && content[end] == '\r')
            {
                end++;
            }

            if (end < content.Length && content[end] == '\n')
            {
                end++;
                return TextSpan.FromBounds(start, end);
            }
        }

        return node.Span;
    }
}
