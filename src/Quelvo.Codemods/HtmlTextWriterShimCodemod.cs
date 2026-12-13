using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Gives code that writes HTML through System.Web's <c>HtmlTextWriter</c> a port of that class, so MVC helpers,
/// renderers and tag builders keep compiling and write the same HTML (ADR 0225).
/// </summary>
/// <remarks>
/// <para>The port is Microsoft's reference source, MIT licensed, with its notice. It has <c>HtmlTextWriterTag</c>,
/// <c>HtmlTextWriterAttribute</c> and the writer, minus styles and the Web Forms layout helpers. The members are
/// virtual where System.Web's were, so subclasses keep their overrides.</para>
/// <para>One copy per chain of projects: a type in each project would make a library's
/// <c>this HtmlTextWriter</c> extension a different type from its caller's. A project that uses the type and has no
/// direct reference that does gets <c>SystemWebUI.cs</c> in <c>{RootNamespace}.SystemWebUI</c>. A project with
/// such references uses the copy of the one the others build on (the one none of them references), so the choice does
/// not depend on which project the pipeline reaches first. A copy two references down, under a reference that does
/// not use the type, is not seen: that project gets its own, and a call that mixes the two fails to compile.</para>
/// <para>In each file that names the types, <c>using System.Web.UI;</c> becomes a using of the shim's namespace, or
/// gets one beside it when the file still names Web Forms types, and <c>System.Web.UI.</c> before a shimmed type
/// becomes <c>global::{namespace}.</c>. Left: a project that declares a type of the same name, and Razor views.</para>
/// </remarks>
public sealed partial class HtmlTextWriterShimCodemod : IProjectCodemod
{
    private const string OldNamespace = "System.Web.UI";
    private const string Folder = "SystemWebUI";
    private const string Marker = "html-text-writer-shim (ADR 0225)";
    private const string TemplateNamespace = "Quelvo.Shims.SystemWebUI";

    internal static readonly HashSet<string> Types = new(StringComparer.Ordinal) { "HtmlTextWriter", "HtmlTextWriterTag", "HtmlTextWriterAttribute" };

    /// <summary>Other System.Web.UI types a file could name; with one of them, <c>using System.Web.UI;</c> stays.</summary>
    private static readonly HashSet<string> WebFormsTypes = new(StringComparer.Ordinal)
    {
        "Page", "Control", "UserControl", "MasterPage", "ScriptManager", "ITemplate", "StateBag", "ClientScriptManager",
        "LiteralControl", "PostBackOptions", "ControlCollection", "IPostBackEventHandler", "IPostBackDataHandler",
        "INamingContainer", "WebResourceAttribute", "DataBinder", "ObjectStateFormatter", "LosFormatter", "HtmlTextWriterStyle",
        "OutputCacheLocation", "Html32TextWriter", "PageParser", "TemplateControl", "IAttributeAccessor", "AttributeCollection",
        "CssStyleCollection", "HtmlControls", "WebControls", "ControlBuilder", "ToolboxDataAttribute", "ParseChildrenAttribute",
        "PersistenceModeAttribute", "PersistenceMode", "ValidationPropertyAttribute", "ThemeableAttribute", "IStateManager",
        "IValidator", "ValidatorCollection", "ClientIDMode", "ViewStateMode", "PageStatePersister", "HiddenFieldPageStatePersister",
    };

    private static readonly Lazy<string> Template = new(() =>
    {
        using var stream = typeof(HtmlTextWriterShimCodemod).Assembly.GetManifestResourceStream("Quelvo.Codemods.Shims.SystemWebUI.txt")
                           ?? throw new InvalidOperationException("The HtmlTextWriter shim resource is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    });

    public string Name => "html-text-writer-shim";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal) && Uses(project);

    /// <summary>A C# file of the project, other than a copy of the shim, names one of the types.</summary>
    internal static bool Uses(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("HtmlTextWriter", StringComparison.Ordinal)
                               && !f.Value.Contains(Marker, StringComparison.Ordinal)
                               && NamesTypes(CSharpSyntaxTree.ParseText(f.Value).GetRoot()));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var shimPath = ConfigurationStaticAccessorCodemod.Folder(project) + Folder + ".cs";
        var parsed = project.Files
            .Where(f => IsSource(f.Key) && f.Key != shimPath && f.Value.Contains("HtmlTextWriter", StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        if (parsed.Any(f => f.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => Types.Contains(t.Identifier.ValueText)))
            || (project.Files.TryGetValue(shimPath, out var existing) && !existing.Contains(Marker, StringComparison.Ordinal)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: HtmlTextWriter is left: the project already declares one of its types, or a file named {Folder}.cs."]);
        }

        var owner = Owner(project);
        var shimNamespace = $"{ConfigurationStaticAccessorCodemod.RootNamespace(owner)}.{Folder}";
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? newline = null;
        foreach (var (path, content, root) in parsed.Where(f => NamesTypes(f.Root)))
        {
            if (Rewrite(content, root, shimNamespace) is { } rewritten)
            {
                files[path] = rewritten;
            }

            newline ??= ConstructorInjection.NewlineOf(content);
        }

        if (ReferenceEquals(owner, project) && existing is null && newline is not null)
        {
            files[shimPath] = Template.Value.Replace(TemplateNamespace, shimNamespace, StringComparison.Ordinal).ReplaceLineEndings(newline!);
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    /// <summary>
    /// The project whose copy this one uses: itself when no direct reference uses the types, else the reference the
    /// other users build on (none of them references it), earliest by file name when there are several.
    /// </summary>
    private static ProjectSnapshot Owner(ProjectSnapshot project)
    {
        var users = project.References.Where(Uses).ToList();
        if (users.Count == 0)
        {
            return project;
        }

        // The one the others build on references none of them.
        var names = users.Select(u => FileName(u.ProjectFile)).ToHashSet(StringComparer.Ordinal);
        var ordered = users.OrderBy(u => FileName(u.ProjectFile), StringComparer.Ordinal).ToList();
        return ordered.FirstOrDefault(u => !ProjectReferenceNames(u.ProjectText).Any(names.Contains)) ?? ordered[0];
    }

    private static HashSet<string> ProjectReferenceNames(string projectText) =>
        [.. ProjectReference().Matches(projectText).Select(m => FileName(m.Groups[1].Value))];

    private static string FileName(string path) =>
        path.Replace('\\', '/')[(path.Replace('\\', '/').LastIndexOf('/') + 1)..].ToLowerInvariant();

    /// <summary>The file with its usings and qualified names pointed at the shim, or null when nothing changes.</summary>
    private static string? Rewrite(string content, SyntaxNode root, string shimNamespace)
    {
        var edits = new List<(TextSpan Span, string Text)>();
        foreach (var qualified in root.DescendantNodes().OfType<QualifiedNameSyntax>().Cast<SyntaxNode>()
                     .Concat(root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
                     .Where(n => Unqualified(n) == OldNamespace && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                                 && n.Parent switch
                                 {
                                     QualifiedNameSyntax q => Types.Contains(q.Right.Identifier.ValueText),
                                     MemberAccessExpressionSyntax m => Types.Contains(m.Name.Identifier.ValueText),
                                     _ => false,
                                 }))
        {
            edits.Add((qualified.Span, $"global::{shimNamespace}"));
        }

        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)).ToList();
        var hasShim = usings.Any(u => u.Name?.ToString() == shimNamespace);
        var bare = root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Any(n => Types.Contains(n.Identifier.ValueText) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                      && !(n.Parent is QualifiedNameSyntax q && q.Right == n) && !(n.Parent is MemberAccessExpressionSyntax m && m.Name == n));
        if (!hasShim && bare)
        {
            var webForms = root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => WebFormsTypes.Contains(n.Identifier.ValueText)
                                                                                          && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null);
            if (usings.FirstOrDefault(u => u.Name?.ToString() == OldNamespace) is { } old && !webForms)
            {
                edits.Add((old.Name!.Span, shimNamespace));
            }
            else if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), shimNamespace) is { } added)
            {
                edits.Add(added);
            }
        }

        return edits.Count == 0 ? null : ConstructorInjection.ApplyEdits(content, edits);
    }

    /// <summary>The file names one of the types outside its <c>using</c> directives.</summary>
    private static bool NamesTypes(SyntaxNode root) =>
        root.DescendantNodes().OfType<IdentifierNameSyntax>()
            .Any(n => Types.Contains(n.Identifier.ValueText) && n.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null);

    private static string Unqualified(SyntaxNode node) =>
        node.ToString().StartsWith("global::", StringComparison.Ordinal) ? node.ToString()["global::".Length..] : node.ToString();

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<ProjectReference\s+Include\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex ProjectReference();
}
