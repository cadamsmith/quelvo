using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// In a class library on ASP.NET Core's shared framework, or a web project (ADR 0231), gives the project its own <c>HttpException</c>, with
/// System.Web's constructors and <c>GetHttpCode()</c>, so throw and catch sites keep compiling (ADR 0099).
/// </summary>
/// <remarks>
/// <para>ASP.NET Core has no exact match. <c>BadHttpRequestException</c> takes <c>(message, statusCode)</c>, has no
/// parameterless constructor, and means "bad request". As with <c>CurrentHttpContext</c> (ADR 0096), the library keeps
/// its public shape. The class is not sealed, because libraries derive from it. A note says what changed: on ASP.NET
/// Core, an unhandled <c>HttpException(403)</c> is a 500 unless the app maps it.</para>
/// <para>Same projects as <c>httpcontext-current-accessor</c> (<c>Microsoft.NET.Sdk</c> with <c>Microsoft.AspNetCore.App</c>),
/// but not test projects: they reference the library under test, often in the same root namespace, and a second
/// <c>HttpException</c> would conflict with it. Files outside the root namespace get <c>using</c> it. Left alone: a
/// project that declares its own <c>HttpException</c> (with a note), and the members the class does not have
/// (<c>GetHtmlErrorMessage</c>, <c>WebEventCode</c>, ...), which fail to compile.</para>
/// </remarks>
public sealed partial class HttpExceptionShimCodemod : IProjectCodemod
{
    private const string Type = "HttpException";
    private const string TypeFile = Type + ".cs";
    private const string Marker = "(ADR 0099)";

    public string Name => "httpexception-shim";

    public bool CanApply(ProjectSnapshot project) =>
        (LibrarySdk().IsMatch(project.ProjectText) && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase)
         // A web project uses a referenced project's HttpException, ours or its own: a second one would conflict (ADR 0231).
         || WebSdk().IsMatch(project.ProjectText) && !project.References.Any(r => r.Files.Any(f => IsSource(f.Key) && f.Value.Contains(Type, StringComparison.Ordinal))))
        && !TestPackage().IsMatch(project.ProjectText)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains(Type, StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";
        var typePath = folder + TypeFile;
        var ours = project.Files.TryGetValue(typePath, out var existing) && existing.Contains(Marker, StringComparison.Ordinal);
        var parsed = project.Files
            .Where(f => IsSource(f.Key) && f.Key != typePath && f.Value.Contains(Type, StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        if (parsed.Any(f => f.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == Type))
            || (!ours && existing is not null))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: HttpException is left: the project already declares a type or file of that name."]);
        }

        var users = parsed.Where(f => f.Root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(IsTypeUse)).ToList();
        if (users.Count == 0)
        {
            return ProjectChanges.None;
        }

        var rootNamespace = RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content, root) in users)
        {
            if ((root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                 || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
                && ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), rootNamespace) is { } usings)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, [usings]);
            }
        }

        if (ours)
        {
            return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
        }

        files[typePath] = TypeText(rootNamespace, ConstructorInjection.NewlineOf(project.ProjectText));
        return new ProjectChanges(files,
        [
            $"{project.ProjectFile}: HttpException is now {rootNamespace}.{Type}, the library's own (ADR 0099). ASP.NET Core does not turn "
            + "an unhandled one into its status code: an HttpException(403) is a 500 unless each app maps it, for example with "
            + $"app.UseExceptionHandler(new ExceptionHandlerOptions {{ StatusCodeSelector = e => e is {rootNamespace}.{Type} h ? h.GetHttpCode() : 500, ... }}).",
        ]);
    }

    /// <summary>A web project, or a class library on ASP.NET Core's shared framework, that is not a test project.</summary>
    internal static bool OnAspNetCore(ProjectSnapshot project) =>
        (LibrarySdk().IsMatch(project.ProjectText) && project.ProjectText.Contains("\"Microsoft.AspNetCore.App\"", StringComparison.OrdinalIgnoreCase)
         || WebSdk().IsMatch(project.ProjectText))
        && !TestPackage().IsMatch(project.ProjectText);

    /// <summary><c>HttpException</c> as a name, not as a member after a dot or in a using.</summary>
    private static bool IsTypeUse(IdentifierNameSyntax name) =>
        name.Identifier.ValueText == Type
        && name.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
        && !(name.Parent is MemberAccessExpressionSyntax access && access.Name == name)
        && !(name.Parent is QualifiedNameSyntax qualified && qualified.Right == name);

    private static string RootNamespace(ProjectSnapshot project)
    {
        if (RootNamespaceElement().Match(project.ProjectText) is { Success: true } match)
        {
            return match.Groups["value"].Value.Trim();
        }

        var name = project.ProjectFile[(project.ProjectFile.LastIndexOf('/') + 1)..];
        return name[..name.LastIndexOf('.')];
    }

    private static string TypeText(string rootNamespace, string newline)
    {
        string[] lines =
        [
            "using System;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            $"    /// Was System.Web.HttpException {Marker}: an error that carries an HTTP status code. ASP.NET Core does not set the",
            "    /// response status from it; the app maps it, for example in ExceptionHandlerOptions.StatusCodeSelector.",
            "    /// </summary>",
            $"    public class {Type} : Exception",
            "    {",
            "        private readonly int httpCode;",
            "",
            $"        public {Type}()",
            "        {",
            "        }",
            "",
            $"        public {Type}(string message)",
            "            : base(message)",
            "        {",
            "        }",
            "",
            $"        public {Type}(string message, Exception innerException)",
            "            : base(message, innerException)",
            "        {",
            "        }",
            "",
            $"        public {Type}(int httpCode, string message)",
            "            : base(message)",
            "        {",
            "            this.httpCode = httpCode;",
            "        }",
            "",
            $"        public {Type}(int httpCode, string message, Exception innerException)",
            "            : base(message, innerException)",
            "        {",
            "            this.httpCode = httpCode;",
            "        }",
            "",
            "        /// <summary>The status code, or 500 when none was given.</summary>",
            "        public int GetHttpCode() => httpCode != 0 ? httpCode : 500;",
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

    [GeneratedRegex(@"<PackageReference\s+Include\s*=\s*""(Microsoft\.NET\.Test\.Sdk|xunit[^""]*|NUnit[^""]*|MSTest[^""]*)""", RegexOptions.IgnoreCase)]
    private static partial Regex TestPackage();

    [GeneratedRegex(@"<RootNamespace>(?<value>[^<]+)</RootNamespace>")]
    private static partial Regex RootNamespaceElement();
}
