using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Turns a System.Web <c>IHttpHandler</c> into an endpoint class, and maps it where web.config or an <c>.ashx</c> file
/// did (ADR 0164).
/// </summary>
/// <remarks>
/// <para><b>The class.</b> A non-abstract class whose base list names <c>IHttpHandler</c> and that has one plain
/// <c>void ProcessRequest(HttpContext)</c> (not explicit, virtual, abstract or override):</para>
/// <list type="bullet">
/// <item><c>IHttpHandler</c> and the session markers <c>IRequiresSessionState</c> and <c>IReadOnlySessionState</c> leave
/// the base list. ASP.NET Core has no handler interface; session is a middleware for every endpoint.</item>
/// <item><c>IsReusable</c> goes. It told IIS whether to pool the instance; an endpoint builds its own.</item>
/// <item><c>ProcessRequest</c> becomes <c>public async Task ProcessRequestAsync(HttpContext context)</c>, its body as it
/// was. ASP.NET Core refuses synchronous body writes by default, so the handler has to end up async (the owner's choice).
/// The body's System.Web calls (<c>Response.Write</c>, <c>OutputStream</c>) are left for their own rewrites, and the
/// compiler reports them.</item>
/// </list>
/// <para><b>The mapping.</b> In a project with a <c>Web.config</c> (<c>system.webServer/handlers</c> or
/// <c>system.web/httpHandlers</c>) or <c>.ashx</c> files, each entry whose type is such a class, in this project or one it
/// references, gets <c>app.Map("/path", context =&gt; new T().ProcessRequestAsync(context));</c> before <c>app.Run();</c>
/// in a <c>Program.cs</c> that <c>global-asax-program</c> wrote. That needs an exact path and any verb. A wildcard path
/// (<c>*.js.axd</c>), a verb list, or a project without that <c>Program.cs</c> gets a note with the line to add instead.</para>
/// </remarks>
public sealed partial class HttpHandlerEndpointCodemod : IProjectCodemod
{
    private static readonly HashSet<string> Removed = new(StringComparer.Ordinal) { "IHttpHandler", "IRequiresSessionState", "IReadOnlySessionState" };

    public string Name => "http-handler-endpoint";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("IHttpHandler", StringComparison.Ordinal))
        || Mappings(project).Any();

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();

        foreach (var (path, content) in project.Files.Where(f => IsSource(f.Key) && f.Value.Contains("IHttpHandler", StringComparison.Ordinal))
                     .OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (Convert(content) is { } converted)
            {
                files[path] = converted.Content;
                notes.AddRange(converted.Classes.Select(c =>
                    $"{path}: {c} is an endpoint class now (ADR 0164): ProcessRequestAsync(HttpContext), mapped with app.Map. "
                    + "Its body's System.Web calls (Response.Write, OutputStream, ...) still need their async ASP.NET Core forms."));
            }
        }

        MapEndpoints(project, files, notes);
        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>The file with each handler class converted, and the converted classes' names; null when none is.</summary>
    private static (string Content, List<string> Classes)? Convert(string content)
    {
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var text = SourceText.From(content);
        var edits = new List<(TextSpan Span, string Text)>();
        var classes = new List<string>();
        foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (Handler(type) is not { } process)
            {
                continue;
            }

            // The base list without the handler interfaces; the colon too when nothing is left.
            var bases = type.BaseList!;
            var kept = bases.Types.Where(b => !Removed.Contains(LastName(b.Type))).ToList();
            if (kept.Count == 0)
            {
                var before = bases.GetFirstToken().GetPreviousToken();
                edits.Add((TextSpan.FromBounds(before.Span.End, bases.Span.End), ""));
            }
            else
            {
                edits.Add((TextSpan.FromBounds(bases.Types.First().SpanStart, bases.Types.Last().Span.End), string.Join(", ", kept.Select(k => k.ToString()))));
            }

            foreach (var reusable in type.Members.OfType<PropertyDeclarationSyntax>().Where(p => p.Identifier.ValueText == "IsReusable"))
            {
                edits.Add((LinesOf(reusable, text), ""));
            }

            edits.Add((process.ReturnType.Span, "async Task"));
            // An implicit IHttpHandler.ProcessRequest is public already.
            edits.Add((process.Identifier.Span, "ProcessRequestAsync"));

            classes.Add(type.Identifier.ValueText);
        }

        if (classes.Count == 0)
        {
            return null;
        }

        if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), "System.Threading.Tasks", "Microsoft.AspNetCore.Http") is { } usings)
        {
            edits.Add(usings);
        }

        return (ConstructorInjection.ApplyEdits(content, edits), classes);
    }

    /// <summary>The class's <c>ProcessRequest</c> when the class is a handler this codemod converts; otherwise null.</summary>
    private static MethodDeclarationSyntax? Handler(ClassDeclarationSyntax type)
    {
        if (type.BaseList is null || !type.BaseList.Types.Any(b => LastName(b.Type) == "IHttpHandler")
            || type.Modifiers.Any(SyntaxKind.AbstractKeyword) || type.Modifiers.Any(SyntaxKind.StaticKeyword))
        {
            return null;
        }

        var process = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == "ProcessRequest").ToList();
        return process is [{ ExplicitInterfaceSpecifier: null, ParameterList.Parameters.Count: 1, Body: not null } method]
               && method.ReturnType is PredefinedTypeSyntax { Keyword.ValueText: "void" }
               && !method.Modifiers.Any(m => m.IsKind(SyntaxKind.VirtualKeyword) || m.IsKind(SyntaxKind.AbstractKeyword)
                                             || m.IsKind(SyntaxKind.OverrideKeyword) || m.IsKind(SyntaxKind.StaticKeyword) || m.IsKind(SyntaxKind.AsyncKeyword))
            ? method
            : null;
    }

    private static void MapEndpoints(ProjectSnapshot project, Dictionary<string, string?> files, List<string> notes)
    {
        // web.config often lists a handler in both system.web (classic) and system.webServer (integrated): once is enough.
        var mappings = Mappings(project).DistinctBy(m => (m.Path.ToLowerInvariant(), m.Type)).ToList();
        if (mappings.Count == 0)
        {
            return;
        }

        var endpoints = new[] { project }.Concat(project.References)
            .SelectMany(p => p.Files.Where(f => IsSource(f.Key)))
            .SelectMany(f => EndpointClasses(f.Value))
            .ToHashSet(StringComparer.Ordinal);
        var programPath = project.Files.Keys.FirstOrDefault(k => k == Folder(project) + "Program.cs");
        var program = programPath is null ? null : files.TryGetValue(programPath, out var changed) ? changed : project.Files[programPath];
        var generated = program?.StartsWith(GlobalAsaxProgramCodemod.Header, StringComparison.Ordinal) == true;
        var lines = new List<string>();
        foreach (var (source, path, verb, type) in mappings)
        {
            if (!endpoints.Contains(type))
            {
                continue;
            }

            var route = "/" + path.TrimStart('~', '/');
            var line = $"app.Map({SymbolDisplay.FormatLiteral(route, quote: true)}, context => new {type}().ProcessRequestAsync(context));";
            if (program?.Contains(line, StringComparison.Ordinal) == true)
            {
                continue;
            }

            var exact = !path.Contains('*', StringComparison.Ordinal) && verb is "*" or "";
            if (generated && exact)
            {
                lines.Add(line);
            }
            else
            {
                var why = !exact ? (verb is "*" or "" ? $"the path {path} is a wildcard; write the route pattern you mean" : $"it answered only {verb}; use app.MapMethods")
                                 : "add it to Program.cs before app.Run()";
                notes.Add($"{source}: {path} was handled by {type}: {line} ({why}, ADR 0164).");
            }
        }

        if (lines.Count > 0 && program is not null)
        {
            var newline = program.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var run = program.LastIndexOf("app.Run();", StringComparison.Ordinal);
            if (run < 0)
            {
                notes.AddRange(lines.Select(l => $"{programPath}: add {l} (ADR 0164)."));
                return;
            }

            var block = "// Were IHttpHandlers mapped in web.config (ADR 0164)." + newline + string.Join(newline, lines) + newline + newline;
            files[programPath!] = program[..run] + block + program[run..];
        }
    }

    /// <summary>Handler mappings: web.config entries and <c>.ashx</c> files, as (where, path, verb, type's full name).</summary>
    private static IEnumerable<(string Source, string Path, string Verb, string Type)> Mappings(ProjectSnapshot project)
    {
        var folder = Folder(project);
        var config = project.Files.Keys.FirstOrDefault(k => string.Equals(k, folder + "Web.config", StringComparison.OrdinalIgnoreCase));
        if (config is not null && Parse(project.Files[config]) is { } root)
        {
            var entries = root.Descendants()
                .Where(e => e.Name.LocalName == "add"
                            && e.Parent?.Name.LocalName is "handlers" or "httpHandlers"
                            && e.Parent.Parent?.Name.LocalName is "system.webServer" or "system.web");
            foreach (var entry in entries)
            {
                if (entry.Attribute("path")?.Value is { Length: > 0 } path && entry.Attribute("type")?.Value is { Length: > 0 } type)
                {
                    yield return (config, path.Trim(), (entry.Attribute("verb")?.Value ?? "*").Trim(), type.Split(',')[0].Trim());
                }
            }
        }

        foreach (var (path, content) in project.Files.Where(f => f.Key.EndsWith(".ashx", StringComparison.OrdinalIgnoreCase)))
        {
            if (WebHandlerClass().Match(content) is { Success: true } match)
            {
                yield return (path, path[folder.Length..], "*", match.Groups["type"].Value.Trim());
            }
        }
    }

    /// <summary>Full names of the classes in a file that are handlers, or endpoint classes this codemod made.</summary>
    private static IEnumerable<string> EndpointClasses(string content)
    {
        if (!content.Contains("ProcessRequest", StringComparison.Ordinal))
        {
            yield break;
        }

        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            var endpoint = Handler(type) is not null
                           || type.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "ProcessRequestAsync"
                                                                                       && m.ParameterList.Parameters.Count == 1);
            if (endpoint)
            {
                var ns = type.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>()?.Name.ToString();
                yield return ns is null ? type.Identifier.ValueText : ns + "." + type.Identifier.ValueText;
            }
        }
    }

    /// <summary>The member's lines, from its own comments (directives before them stay, ADR 0163), and the blank line after it.</summary>
    private static TextSpan LinesOf(MemberDeclarationSyntax member, SourceText text)
    {
        var first = text.Lines.GetLineFromPosition(MemberTrivia.CommentStart(member));
        var last = text.Lines.GetLineFromPosition(member.Span.End);
        var end = last.EndIncludingLineBreak;
        if (last.LineNumber + 1 < text.Lines.Count && string.IsNullOrWhiteSpace(text.Lines[last.LineNumber + 1].ToString()))
        {
            end = text.Lines[last.LineNumber + 1].EndIncludingLineBreak;
        }

        return TextSpan.FromBounds(first.Start, end);
    }

    private static string LastName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => "",
    };

    private static XElement? Parse(string xml)
    {
        try
        {
            return XDocument.Parse(xml).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string Folder(ProjectSnapshot project) =>
        project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<%@\s*WebHandler\b[^%]*\bClass\s*=\s*""(?<type>[^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex WebHandlerClass();
}
