using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a class library on ASP.NET Core's shared framework or a web project (ADR 0227), moves the System.Web request and response members that have an
/// exact ASP.NET Core equivalent, and imports <c>Microsoft.AspNetCore.Http</c> where the file names its types (ADR 0097).
/// </summary>
/// <remarks>
/// <para>Same projects as <c>httpcontext-current-accessor</c> (ADR 0096): <c>Microsoft.NET.Sdk</c> with
/// <c>Microsoft.AspNetCore.App</c>. There, <c>HttpContext</c>, <c>HttpRequest</c> and <c>HttpResponse</c> can only be
/// ASP.NET Core's: .NET 10's <c>System.Web</c> has only <c>HttpUtility</c>. A context is <c>CurrentHttpContext.Value</c>
/// or a parameter or local declared <c>HttpContext</c> or set from it; a request is <c>context.Request</c> or a parameter or
/// local declared <c>HttpRequest</c> or set from one. <c>HttpContextBase</c> (System.Web.Abstractions) and implicitly
/// typed lambda parameters are not. Since ADR 0227, a project MVC controller's own <c>Request</c>, <c>Response</c> and
/// <c>HttpContext</c>, and an MVC context's <c>HttpContext</c>, are too; a Web API controller's are not.</para>
/// <list type="bullet">
/// <item><c>Url</c> → <c>new Uri(request.GetEncodedUrl())</c>; <c>RawUrl</c> → <c>request.GetEncodedPathAndQuery()</c>.</item>
/// <item><c>ApplicationPath</c> → <c>(request.PathBase.HasValue ? request.PathBase.Value : "/")</c>: System.Web gave
/// <c>"/"</c> at the site root, where <c>PathBase</c> is empty.</item>
/// <item><c>QueryString[key]</c> → <c>Query[key]</c>. A <c>Query[key]</c> or <c>Headers[key]</c> read whose value is used
/// as a string (a member called on it, or a <c>var</c>) gets <c>(string)</c>: like <c>NameValueCollection</c>, that is
/// null when missing and comma-joined when repeated.</item>
/// <item><c>UserHostAddress</c> → <c>request.HttpContext.Connection.RemoteIpAddress?.ToString()</c>, with a note: Kestrel
/// can give an IPv4 client as <c>::ffff:a.b.c.d</c>.</item>
/// <item><c>UserAgent</c> → <c>(string)request.Headers["User-Agent"]</c>, and <c>ServerVariables["HTTP_X_Y"]</c> →
/// <c>(string)request.Headers["X-Y"]</c>: both null when the header is missing, as before (ADR 0118). Other server
/// variables are left.</item>
/// <item>Other literal server variables read from a request (ADR 0209): <c>REMOTE_ADDR</c>/<c>REMOTE_HOST</c> →
/// <c>Connection.RemoteIpAddress?.ToString()</c>, <c>LOCAL_ADDR</c> → <c>LocalIpAddress</c>, <c>SERVER_NAME</c> →
/// <c>Host.Host</c>, <c>SERVER_PORT</c> → <c>Connection.LocalPort</c>, <c>HTTPS</c> → <c>"on"</c>/<c>"off"</c>,
/// <c>REQUEST_METHOD</c> → <c>Method</c>, and the <c>*_USER</c> variables → <c>User.Identity?.Name ?? ""</c>. Keys the app
/// computes, and the rest, are left for the agent.</item>
/// <item><c>UserLanguages</c> → the <c>Accept-Language</c> header split as System.Web split it (ADR 0231).</item>
/// <item>MVC's <c>request.IsAjaxRequest()</c> → <c>request.Headers["X-Requested-With"] == "XMLHttpRequest"</c>, as
/// <c>authorize-attribute-filter</c> does. MVC 5 also read the value from the query string and form, which jQuery never
/// sends.</item>
/// <item><c>Response.HeadersWritten</c> → <c>Response.HasStarted</c>.</item>
/// </list>
/// <para>Everything else (other <c>ServerVariables</c>, <c>Form</c> as a collection, <c>Cookies</c>, <c>Redirect(url, false)</c>,
/// ...) is left to fail to compile.</para>
/// </remarks>
public sealed partial class RequestMembersCodemod : IProjectCodemod
{
    private const string AspNetCoreHttp = "Microsoft.AspNetCore.Http";
    private const string Extensions = "Microsoft.AspNetCore.Http.Extensions";

    private static readonly HashSet<string> HttpTypes = new(StringComparer.Ordinal) { "HttpContext", "HttpRequest", "HttpResponse" };

    public string Name => "aspnetcore-request-members";

    public bool CanApply(ProjectSnapshot project) => Applies(project);

    /// <summary>
    /// Libraries on the shared framework, and web projects (ADR 0227): the projects this
    /// codemod and <c>aspnetcore-response-members</c> (ADR 0170) rewrite.
    /// </summary>
    internal static bool Applies(ProjectSnapshot project) =>
        (LibrarySdk().IsMatch(project.ProjectText) && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase)
         || WebSdk().IsMatch(project.ProjectText))
        && project.Files.Any(f => IsSource(f.Key) && Mentions(project, f.Value));

    /// <summary>The source files to rewrite, in path order.</summary>
    internal static IEnumerable<KeyValuePair<string, string>> Sources(ProjectSnapshot project) =>
        project.Files.Where(f => IsSource(f.Key) && Mentions(project, f.Value)).OrderBy(f => f.Key, StringComparer.Ordinal);

    /// <summary>
    /// A file that may use a request or response: it names the types, a <c>Request</c> or <c>Response</c>, or the static
    /// accessor. In a web project, controllers and MVC contexts count too (ADR 0227).
    /// </summary>
    private static bool Mentions(ProjectSnapshot project, string content) =>
        HttpTypes.Any(t => content.Contains(t, StringComparison.Ordinal))
        || content.Contains("Request", StringComparison.Ordinal) || content.Contains("Response", StringComparison.Ordinal)
        || content.Contains("CurrentHttpContext.Value", StringComparison.Ordinal);

    /// <summary>
    /// <c>request.UserLanguages</c> as System.Web computed it: the <c>Accept-Language</c> header split at each comma, one
    /// space after it skipped, <c>;q=</c> weights kept, in header order; null when the header is missing or empty.
    /// </summary>
    internal static string UserLanguages(string request, SyntaxNode at)
    {
        var declared = at.FirstAncestorOrSelf<MemberDeclarationSyntax>()?.DescendantNodes()
            .Select(n => n switch
            {
                VariableDeclaratorSyntax v => v.Identifier.ValueText,
                ParameterSyntax p => p.Identifier.ValueText,
                SingleVariableDesignationSyntax d => d.Identifier.ValueText,
                _ => null,
            })
            .OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
        var name = new[] { "language", "userLanguage", "acceptedLanguage" }.FirstOrDefault(n => !declared.Contains(n)) ?? "language__";
        return $"(string.IsNullOrEmpty({request}.Headers.AcceptLanguage) ? null : ((string){request}.Headers.AcceptLanguage)!.Split(',')"
               + $".Select({name} => {name}.StartsWith(' ') ? {name}[1..] : {name}).ToArray())";
    }

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        using var controllers = AspNetCoreReceivers.Controllers(project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => f.Value));
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content) in Sources(project))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            var edits = new List<(TextSpan Span, string Text)>();
            var namespaces = new List<string>();

            foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
            {
                var on = access.Expression.ToString();
                switch (access.Name.Identifier.ValueText)
                {
                    case "Url" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, $"new Uri({on}.GetEncodedUrl())"));
                        namespaces.Add(Extensions);
                        namespaces.Add("System");
                        break;
                    case "RawUrl" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, $"{on}.GetEncodedPathAndQuery()"));
                        namespaces.Add(Extensions);
                        break;
                    // System.Web: a user whose identity is authenticated (ADR 0227).
                    case "IsAuthenticated" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, $"({on}.HttpContext.User.Identity?.IsAuthenticated == true)"));
                        break;
                    // System.Web: the client is 127.0.0.1, ::1 or the server's own address.
                    case "IsLocal" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, $"({on}.HttpContext.Connection.RemoteIpAddress is not null && (System.Net.IPAddress.IsLoopback({on}.HttpContext.Connection.RemoteIpAddress) "
                                                + $"|| {on}.HttpContext.Connection.RemoteIpAddress.Equals({on}.HttpContext.Connection.LocalIpAddress)))"));
                        break;
                    case "InputStream" when AspNetCoreReceivers.IsRequest(access.Expression) && !(access.Parent is InvocationExpressionSyntax call0 && call0.Expression == access):
                        edits.Add((access.Name.Span, "Body"));
                        break;
                    case "GetBufferlessInputStream" or "GetBufferedInputStream" when AspNetCoreReceivers.IsRequest(access.Expression)
                                                                                    && access.Parent is InvocationExpressionSyntax stream && stream.Expression == access:
                        edits.Add((stream.Span, $"{on}.Body"));
                        notes.Add($"{path}: line {Line(access)}: {access.Name}() is now Body. Kestrel and IIS limit a request body to about 30 MB "
                                  + "by default; where System.Web's limit was lifted (disableMaxRequestLength, maxRequestLength), set "
                                  + "IHttpMaxRequestBodySizeFeature.MaxRequestBodySize or [DisableRequestSizeLimit] (ADR 0227).");
                        break;
                    case "ApplicationPath" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, $"({on}.PathBase.HasValue ? {on}.PathBase.Value : \"/\")"));
                        break;
                    case "UserHostAddress" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, $"{on}.HttpContext.Connection.RemoteIpAddress?.ToString()"));
                        notes.Add($"{path}: line {Line(access)}: UserHostAddress is now RemoteIpAddress?.ToString(). Kestrel can give an IPv4 "
                                  + "client as ::ffff:a.b.c.d; use RemoteIpAddress.MapToIPv4() where the text is compared or stored.");
                        break;
                    case "UserLanguages" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, UserLanguages(on, access)));
                        namespaces.Add("System");
                        namespaces.Add("System.Linq");
                        break;
                    case "IsAjaxRequest" when access.Parent is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } ajax && ajax.Expression == access
                                              && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((ajax.Span, Wrap(ajax, $"{on}.Headers[\"X-Requested-With\"] == \"XMLHttpRequest\"")));
                        break;
                    case "UserAgent" when NotCalled(access) && AspNetCoreReceivers.IsRequest(access.Expression):
                        edits.Add((access.Span, StringRead(access, $"{on}.Headers[\"User-Agent\"]")));
                        break;
                    case "ServerVariables" when AspNetCoreReceivers.IsRequest(access.Expression)
                                                && access.Parent is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax key }] } variable
                                                && variable.Expression == access && key.IsKind(SyntaxKind.StringLiteralExpression)
                                                && HeaderName(key.Token.ValueText) is { } header:
                        edits.Add((variable.Span, StringRead(variable, $"{on}.Headers[\"{header}\"]")));
                        break;
                    case "ServerVariables" when AspNetCoreReceivers.IsRequest(access.Expression)
                                                && access.Parent is ElementAccessExpressionSyntax { ArgumentList.Arguments: [{ Expression: LiteralExpressionSyntax key }] } variable
                                                && variable.Expression == access && key.IsKind(SyntaxKind.StringLiteralExpression)
                                                && !(variable.Parent is AssignmentExpressionSyntax assigned && assigned.Left == variable)
                                                && ServerVariable(key.Token.ValueText, on) is { } value:
                        edits.Add((variable.Span, value.Contains("??", StringComparison.Ordinal)
                            && variable.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax or BinaryExpressionSyntax ? $"({value})" : value));
                        if (key.Token.ValueText is "REMOTE_ADDR" or "REMOTE_HOST")
                        {
                            notes.Add($"{path}: line {Line(access)}: ServerVariables[\"{key.Token.ValueText}\"] is now RemoteIpAddress?.ToString() (ADR 0209). "
                                      + "Kestrel can give an IPv4 client as ::ffff:a.b.c.d; use RemoteIpAddress.MapToIPv4() where the text is compared or stored.");
                        }

                        break;
                    case "HeadersWritten" when access.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Response" } response
                                               && AspNetCoreReceivers.IsContext(response.Expression):
                        edits.Add((access.Name.Span, "HasStarted"));
                        break;
                    case "QueryString" when AspNetCoreReceivers.IsRequest(access.Expression) && access.Parent is ElementAccessExpressionSyntax query && query.Expression == access:
                        edits.Add(UsedAsString(query) ? (query.Span, AsString(query, $"{on}.Query{query.ArgumentList}")) : (access.Name.Span, "Query"));
                        break;
                    case "Headers" when AspNetCoreReceivers.IsRequest(access.Expression) && access.Parent is ElementAccessExpressionSyntax header && header.Expression == access
                                        && UsedAsString(header):
                        edits.Add((header.Span, AsString(header, header.ToString())));
                        break;
                }
            }

            if (root.DescendantNodes().OfType<IdentifierNameSyntax>()
                .Any(i => HttpTypes.Contains(i.Identifier.ValueText) && i.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null && IsTypePosition(i)))
            {
                namespaces.Add(AspNetCoreHttp);
            }

            if (namespaces.Count > 0
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), [.. namespaces.Distinct()]) is { } usings)
            {
                edits.Add(usings);
            }

            if (edits.Count > 0)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>A collection read whose value is used as a string: a member called on it, or a <c>var</c> initializer.</summary>
    private static bool UsedAsString(ElementAccessExpressionSyntax read) =>
        !(read.Parent is AssignmentExpressionSyntax assignment && assignment.Left == read)
        && (read.Parent is MemberAccessExpressionSyntax member && member.Expression == read
            || read.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Type.IsVar: true } } });

    /// <summary>
    /// The request header an <c>HTTP_</c> server variable carries: <c>HTTP_X_FORWARDED_FOR</c> → <c>X-Forwarded-For</c>
    /// (ADR 0118). Null for any other variable (<c>REMOTE_ADDR</c>, <c>SERVER_NAME</c>, ...), which is left.
    /// </summary>
    private static string? HeaderName(string variable) =>
        variable.StartsWith("HTTP_", StringComparison.Ordinal) && variable.Length > 5 && variable[5..].All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? string.Join("-", variable[5..].Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => w[..1].ToUpperInvariant() + w[1..].ToLowerInvariant()))
            : null;

    /// <summary>
    /// The ASP.NET Core expression for a server variable that isn't a header (ADR 0209), or null to leave it (a key the
    /// app computes, <c>ALL_RAW</c>, <c>APP_POOL_ID</c>, ...). IIS gives <c>""</c>, not null, for an anonymous user.
    /// </summary>
    private static string? ServerVariable(string variable, string request) => variable switch
    {
        "REMOTE_ADDR" or "REMOTE_HOST" => $"{request}.HttpContext.Connection.RemoteIpAddress?.ToString()",
        "LOCAL_ADDR" => $"{request}.HttpContext.Connection.LocalIpAddress?.ToString()",
        "SERVER_NAME" => $"{request}.Host.Host",
        "SERVER_PORT" => $"{request}.HttpContext.Connection.LocalPort.ToString(System.Globalization.CultureInfo.InvariantCulture)",
        "HTTPS" => $"({request}.IsHttps ? \"on\" : \"off\")",
        "REQUEST_METHOD" => $"{request}.Method",
        "AUTH_USER" or "REMOTE_USER" or "LOGON_USER" => $"{request}.HttpContext.User.Identity?.Name ?? \"\"",
        _ => null,
    };

    /// <summary><c>(string)text</c> in place of <paramref name="read"/>, in parentheses when a member is called on it.</summary>
    private static string StringRead(ExpressionSyntax read, string text) =>
        read.Parent is MemberAccessExpressionSyntax or ConditionalAccessExpressionSyntax ? $"((string){text})" : $"(string){text}";

    /// <summary><c>(string)read</c>, in parentheses when a member is called on it.</summary>
    private static string AsString(ElementAccessExpressionSyntax read, string text) =>
        read.Parent is MemberAccessExpressionSyntax ? $"((string){text})" : $"(string){text}";

    /// <summary>
    /// A name used as a type (parameter, variable, cast, return, generic argument), not a member or a value. Not
    /// <c>new HttpContext(...)</c>: System.Web's constructors (a test's fake context) have no ASP.NET Core match.
    /// </summary>
    private static bool IsTypePosition(IdentifierNameSyntax name) =>
        name.Parent is ParameterSyntax or VariableDeclarationSyntax or CastExpressionSyntax or TypeArgumentListSyntax or MethodDeclarationSyntax
            or PropertyDeclarationSyntax or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression or (int)SyntaxKind.IsExpression }
            or DeclarationPatternSyntax or TypePatternSyntax or ArrayTypeSyntax or NullableTypeSyntax;

    /// <summary>A property read, not the target of a call: Web API's <c>Request.IsLocal()</c> is an extension method.</summary>
    /// <summary>A comparison where <paramref name="replaced"/> was, in parentheses unless where it stands needs none.</summary>
    private static string Wrap(ExpressionSyntax replaced, string comparison) =>
        replaced.Parent is ReturnStatementSyntax or IfStatementSyntax or EqualsValueClauseSyntax or ArgumentSyntax or ParenthesizedExpressionSyntax
            or ArrowExpressionClauseSyntax or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression or (int)SyntaxKind.LogicalOrExpression }
            ? comparison
            : $"({comparison})";

    private static bool NotCalled(MemberAccessExpressionSyntax access) =>
        !(access.Parent is InvocationExpressionSyntax call && call.Expression == access);

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk""", RegexOptions.IgnoreCase)]
    private static partial Regex LibrarySdk();

    [GeneratedRegex(@"<Project\s+Sdk\s*=\s*""Microsoft\.NET\.Sdk\.Web""", RegexOptions.IgnoreCase)]
    private static partial Regex WebSdk();
}
