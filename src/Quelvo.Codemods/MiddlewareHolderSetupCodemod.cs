using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// In a library, a middleware sets up its project's static holders itself, from its constructor (ADR 0190). The
/// holders are <c>CurrentConfiguration</c> (ADR 0165) and <c>CurrentHttpContext</c> (ADR 0096), and each throws until
/// <c>Configure</c> is called.
/// </summary>
/// <remarks>
/// <para>A library that ships as a package (an internal one, ported by itself, ADR 0102) is not in the app's tree when the
/// app is migrated, so neither <c>global-asax-program</c> nor <c>configuration-holder-setup</c> can see its holders. Its
/// middleware, which the app registers from Web.config's module entry (<c>app.UseMiddleware</c>, ADR 0190), is built once
/// when the app starts. ASP.NET Core passes the constructor's extra parameters from the app's services, so the holders
/// are set up before the first request: <c>IConfiguration</c> is always there; <c>IHttpContextAccessor</c> needs
/// <c>AddHttpContextAccessor()</c>, which <c>global-asax-program</c> writes with the module, and the app fails to start
/// without it.</para>
/// <para>Only projects without a <c>Program.cs</c>: an app sets up its own holders there. Only middleware by shape: a
/// constructor whose first parameter is <c>RequestDelegate</c>, and an <c>Invoke</c> or <c>InvokeAsync</c>. A
/// middleware with more than one such constructor, or that already takes the parameter, is left.</para>
/// </remarks>
public sealed class MiddlewareHolderSetupCodemod : IProjectCodemod
{
    private static readonly (string Holder, string Type, string Parameter, string Namespace)[] Holders =
    [
        ("CurrentConfiguration", "IConfiguration", "configuration", "Microsoft.Extensions.Configuration"),
        ("CurrentHttpContext", "IHttpContextAccessor", "httpContextAccessor", "Microsoft.AspNetCore.Http"),
    ];

    public string Name => "middleware-holder-setup";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && !project.Files.ContainsKey(ConfigurationStaticAccessorCodemod.Folder(project) + "Program.cs")
        && project.Files.Any(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.Value.Contains("RequestDelegate", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.Value.Length > 0)
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();

        // The project's holders, qualified: static classes with a Configure method.
        var holders = new List<(string Qualified, string Type, string Parameter, string Namespace)>();
        foreach (var (holder, type, parameter, ns) in Holders)
        {
            var declared = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                .FirstOrDefault(c => c.Identifier.ValueText == holder && c.Modifiers.Any(SyntaxKind.StaticKeyword)
                                     && c.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "Configure"));
            if (declared is not null)
            {
                var qualified = declared.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } n
                    ? $"global::{n.Name}.{holder}"
                    : $"global::{holder}";
                holders.Add((qualified, type, parameter, ns));
            }
        }

        if (holders.Count == 0)
        {
            return ProjectChanges.None;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content, root) in sources)
        {
            var newline = ConstructorInjection.NewlineOf(content);
            var edits = new List<(TextSpan Span, string Text)>();
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                var constructors = type.Members.OfType<ConstructorDeclarationSyntax>()
                    .Where(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword)
                                && c.ParameterList.Parameters.FirstOrDefault()?.Type?.ToString() == "RequestDelegate")
                    .ToList();
                if (constructors is not [{ Body: { } body } constructor]
                    || !type.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText is "Invoke" or "InvokeAsync"))
                {
                    continue;
                }

                var parameters = constructor.ParameterList.Parameters;
                var missing = holders.Where(h => !parameters.Any(p => p.Type?.ToString() == h.Type || p.Identifier.ValueText == h.Parameter)).ToList();
                if (missing.Count == 0)
                {
                    continue;
                }

                edits.Add((new TextSpan(parameters[^1].Span.End, 0), string.Concat(missing.Select(h => $", {h.Type} {h.Parameter}"))));
                var indent = body.Statements.FirstOrDefault() is { } first
                    ? Ef6ContextConfigurationCodemod.Indent(content, first)
                    : Ef6ContextConfigurationCodemod.Indent(content, constructor) + "    ";
                var lines = string.Concat(missing.Select(h => $"{newline}{indent}{h.Qualified}.Configure({h.Parameter});"));
                edits.Add((new TextSpan(body.OpenBraceToken.Span.End, 0),
                    $"{newline}{indent}// Sets up the library's own holders: the app can't see them (ADR 0190).{lines}"));
                needed.UnionWith(missing.Select(h => h.Namespace));
                notes.Add($"{path}: {type.Identifier.ValueText} sets up {string.Join(" and ", missing.Select(h => h.Qualified[(h.Qualified.LastIndexOf('.') + 1)..]))} "
                          + "when the app builds its pipeline (ADR 0190).");
            }

            if (edits.Count == 0)
            {
                continue;
            }

            Ef6ContextConfigurationCodemod.UsingEdit(root, content, newline, needed, edits);
            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }
}
