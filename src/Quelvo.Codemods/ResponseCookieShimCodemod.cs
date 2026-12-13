using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// <c>Response.Cookies[name]</c> becomes <c>ResponseCookie.For(Response, name)</c>, a project-internal copy of how
/// System.Web's response cookie collection behaved (ADR 0212). ASP.NET Core's <c>IResponseCookies</c> has no indexer.
/// </summary>
/// <remarks>
/// <para>System.Web's indexer got the response's cookie of that name, or added an empty one, and the code then set its
/// <c>Value</c>, <c>Expires</c>, <c>Domain</c> and so on. Setting <c>Expires</c> in the past was how a cookie was
/// deleted. The cookie went out when the headers were sent. The shim does the same: one cookie per name per request,
/// names compared ignoring case, and every cookie it holds is appended when the response starts. Like System.Web's
/// indexer, it never gives null.</para>
/// <para>The receiver is anything named <c>Response</c> (<c>Response</c>, <c>response</c>, <c>context.Response</c>,
/// <c>_httpResponse</c>). Request cookies are left: ASP.NET Core's request indexer exists and gives the value. Any
/// SDK-style project; the class is <c>internal</c>, in the project's root namespace, and files outside it get a
/// <c>using</c>. A project with its own <c>ResponseCookie</c> is left with a note.</para>
/// <para>Accepted differences: no <c>SameSite</c> attribute unless set (ASP.NET Core's default); the expiry is written
/// in ASP.NET Core's date format; a cookie touched after the response has started throws, where System.Web dropped it
/// silently. The cookie's subkeys (<c>Values</c>) are not written: code that uses them fails to compile.</para>
/// </remarks>
public sealed partial class ResponseCookieShimCodemod : IProjectCodemod
{
    private const string Type = "ResponseCookie";
    private const string TypeFile = Type + ".cs";
    private const string Marker = "(ADR 0212)";

    public string Name => "response-cookie-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains(".Cookies[", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var typePath = ConfigurationStaticAccessorCodemod.Folder(project) + TypeFile;
        var ours = project.Files.TryGetValue(typePath, out var existing) && existing.Contains(Marker, StringComparison.Ordinal);
        if (!ours && existing is not null)
        {
            return new ProjectChanges(new Dictionary<string, string?>(), [$"{project.ProjectFile}: Response.Cookies[name] is left: the project already has a file named {TypeFile}."]);
        }

        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Key != typePath && f.Value.Contains(".Cookies[", StringComparison.Ordinal))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var root = CSharpSyntaxTree.ParseText(content).GetRoot();
            if (root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == Type))
            {
                return new ProjectChanges(new Dictionary<string, string?>(), [$"{project.ProjectFile}: Response.Cookies[name] is left: the project already has a type named {Type}."]);
            }

            var edits = root.DescendantNodes().OfType<ElementAccessExpressionSyntax>()
                .Where(e => e.ArgumentList.Arguments.Count == 1
                            && e.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Cookies" } cookies
                            && IsResponse(cookies.Expression))
                .Select(e => (e.Span, $"{Type}.For({((MemberAccessExpressionSyntax)e.Expression).Expression}, {e.ArgumentList.Arguments[0]})"))
                .ToList();
            if (edits.Count == 0)
            {
                continue;
            }

            if ((root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                 || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), rootNamespace) is { } usings)
            {
                edits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        if (files.Count == 0)
        {
            return ProjectChanges.None;
        }

        if (!ours)
        {
            files[typePath] = TypeText(rootNamespace, ConstructorInjection.NewlineOf(project.ProjectText));
        }

        return new ProjectChanges(files, []);
    }

    /// <summary>A name that ends in <c>Response</c>, any case: <c>Response</c>, <c>response</c>, <c>context.Response</c>, <c>_httpResponse</c>.</summary>
    private static bool IsResponse(ExpressionSyntax receiver) => receiver switch
    {
        IdentifierNameSyntax name => ResponseName().IsMatch(name.Identifier.ValueText),
        MemberAccessExpressionSyntax member => ResponseName().IsMatch(member.Name.Identifier.ValueText),
        _ => false,
    };

    private static string TypeText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "",
            "using System;",
            "using System.Collections.Generic;",
            "using System.Threading.Tasks;",
            "using Microsoft.AspNetCore.Http;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            $"    /// Was System.Web's Response.Cookies[name] {Marker}: the response's cookie of that name, added empty if it is",
            "    /// not there yet. Every cookie is appended when the response starts, as System.Web sent them with the headers.",
            "    /// An Expires in the past deletes the cookie in the browser.",
            "    /// </summary>",
            $"    internal sealed class {Type}",
            "    {",
            $"        private const string ItemsKey = \"{rootNamespace}.{Type}\";",
            "",
            $"        private {Type}(string name)",
            "        {",
            "            Name = name;",
            "        }",
            "",
            "        public string Name { get; }",
            "",
            "        public string Value { get; set; } = \"\";",
            "",
            "        /// <summary>DateTime.MinValue, the default, makes a session cookie, as in System.Web.</summary>",
            "        public DateTime Expires { get; set; }",
            "",
            "        public string Domain { get; set; }",
            "",
            "        public string Path { get; set; } = \"/\";",
            "",
            "        public bool Secure { get; set; }",
            "",
            "        public bool HttpOnly { get; set; }",
            "",
            $"        public static {Type} For(HttpResponse response, string name)",
            "        {",
            "            if (response == null)",
            "            {",
            "                throw new ArgumentNullException(nameof(response));",
            "            }",
            "",
            "            var items = response.HttpContext.Items;",
            $"            if (!(items.TryGetValue(ItemsKey, out var held) && held is Dictionary<string, {Type}> cookies))",
            "            {",
            $"                cookies = new Dictionary<string, {Type}>(StringComparer.OrdinalIgnoreCase);",
            "                items[ItemsKey] = cookies;",
            "                response.OnStarting(() =>",
            "                {",
            "                    foreach (var cookie in cookies.Values)",
            "                    {",
            "                        response.Cookies.Append(cookie.Name, cookie.Value ?? \"\", new CookieOptions",
            "                        {",
            "                            Expires = cookie.Expires == DateTime.MinValue ? null : new DateTimeOffset(cookie.Expires),",
            "                            Domain = cookie.Domain,",
            "                            Path = cookie.Path,",
            "                            Secure = cookie.Secure,",
            "                            HttpOnly = cookie.HttpOnly,",
            "                        });",
            "                    }",
            "",
            "                    return Task.CompletedTask;",
            "                });",
            "            }",
            "",
            "            if (!cookies.TryGetValue(name, out var found))",
            "            {",
            $"                found = new {Type}(name);",
            "                cookies[name] = found;",
            "            }",
            "",
            "            return found;",
            "        }",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^_?\w*response$", RegexOptions.IgnoreCase)]
    private static partial Regex ResponseName();
}
