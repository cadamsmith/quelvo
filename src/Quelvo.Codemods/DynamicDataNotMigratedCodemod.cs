using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// ASP.NET Dynamic Data is not migrated (ADR 0224): ASP.NET Core has nothing like it. This keeps a project's Dynamic Data
/// folder (<see cref="DynamicDataFolders"/>) out of the build, so the rest of the project can compile, and says so.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The project file gets <c>Compile</c>, <c>Content</c> and <c>None</c> removes for the folder. The files stay where they
/// are, as the spec for whoever rebuilds the admin: they are not deleted.</item>
/// <item>In the project's other C# files, a <c>using</c> of a namespace declared only inside the folder goes, and a statement
/// that calls a type declared only there (<c>DynamicDataManager.Register(routes, ...)</c>) becomes a comment, with a note.
/// Any other use of those types is left to fail to compile, with a note.</item>
/// <item>Its packages are dropped by <c>package-map</c>; a Dynamic Data registration in <c>Global.asax</c> (the Visual Studio
/// template's place for it) is left to fail, since no eval app has one.</item>
/// </list>
/// </remarks>
public sealed class DynamicDataNotMigratedCodemod : IProjectCodemod
{
    private const string Marker = "// Quelvo: not migrated, ASP.NET Dynamic Data (ADR 0224): ";

    public string Name => "dynamic-data-not-migrated";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("<Project Sdk=", StringComparison.Ordinal) && DynamicDataFolders.Find(project.Files.Keys).Count > 0;

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folders = DynamicDataFolders.Find(project.Files.Keys);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();

        var missing = folders.Where(f => !project.ProjectText.Contains($"<Compile Remove=\"{MsBuild(f)}**\" />", StringComparison.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0)
        {
            files[project.ProjectFile] = Excluded(project.ProjectText, missing);
            foreach (var folder in missing)
            {
                var inside = project.Files.Keys.Where(p => DynamicDataFolders.Contains([folder], p)).ToList();
                notes.Add($"{(folder.Length == 0 ? "the project folder" : folder)}: ASP.NET Dynamic Data is not migrated (ADR 0224): ASP.NET Core has no "
                          + $"Dynamic Data. Its {Count(inside, ".aspx", "page")} and {Count(inside, ".ascx", "user control")} are kept out of the build "
                          + "as the spec for a rebuilt admin (scaffolded Razor Pages or an admin library); the routes it registered no longer exist.");
            }
        }

        var trees = project.Files
            .Where(f => f.Key.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && f.Value.Length > 0)
            .ToDictionary(f => f.Key, f => CSharpSyntaxTree.ParseText(f.Value).GetRoot(), StringComparer.Ordinal);
        var insideTrees = trees.Where(t => DynamicDataFolders.Contains(folders, t.Key)).Select(t => t.Value).ToList();
        var outsideTrees = trees.Where(t => !DynamicDataFolders.Contains(folders, t.Key)).ToList();
        var namespaces = Declared(insideTrees, Namespaces);
        namespaces.ExceptWith(Declared([.. outsideTrees.Select(t => t.Value)], Namespaces));
        var outsideTypes = Declared([.. outsideTrees.Select(t => t.Value)], r => Types(r).Select(t => t.Name));
        var typesByNamespace = insideTrees.SelectMany(Types).Where(t => !outsideTypes.Contains(t.Name))
            .GroupBy(t => t.Namespace, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Name).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

        foreach (var (path, root) in outsideTrees.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var content = project.Files[path];
            var edits = new List<(TextSpan Span, string Text)>();

            // Only the types this file can see by their simple name: from a namespace it imports or one it is in.
            var visible = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Where(u => u.Alias is null && u.Name is not null).Select(u => u.Name!.ToString())
                .Concat(Namespaces(root).SelectMany(Enclosing))
                .Where(typesByNamespace.ContainsKey)
                .SelectMany(n => typesByNamespace[n])
                .ToHashSet(StringComparer.Ordinal);
            foreach (var directive in root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                         .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None) && u.Name is { } n && namespaces.Contains(n.ToString())))
            {
                edits.Add((TextSpan.FromBounds(LineStart(content, directive.SpanStart), directive.FullSpan.End), ""));
            }

            var commented = new List<StatementSyntax>();
            foreach (var statement in root.DescendantNodes().OfType<ExpressionStatementSyntax>()
                         .Where(s => s.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access }
                                     && Leftmost(access) is IdentifierNameSyntax receiver && visible.Contains(receiver.Identifier.ValueText)))
            {
                if (!OwnLinesInBlock(content, statement))
                {
                    // A braceless if/else/loop body, or a line shared with other code: a comment would silently change
                    // what runs, where leaving the call fails to compile (its type is out of the build).
                    notes.Add($"{path}: line {Line(statement)}: `{OneLine(statement.ToString())}` registers the Dynamic Data admin, which is not "
                              + "migrated (ADR 0224). It is left to fail to compile: it is not alone on its lines in a block, so commenting it out "
                              + "could change what else runs. Remove it by hand.");
                    commented.Add(statement);
                    continue;
                }

                var start = LineStart(content, statement.SpanStart);
                var indent = content[start..statement.SpanStart];
                edits.Add((TextSpan.FromBounds(start, statement.Span.End), indent + Marker + OneLine(statement.ToString())));
                notes.Add($"{path}: line {Line(statement)}: `{OneLine(statement.ToString())}` is commented out: it registered the Dynamic Data "
                          + "admin, which is not migrated (ADR 0224). Any setting that only switched it on now does nothing.");
                commented.Add(statement);
            }

            foreach (var use in root.DescendantNodes().OfType<IdentifierNameSyntax>()
                         .Where(i => visible.Contains(i.Identifier.ValueText) && i.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                                     && !commented.Any(s => s.Span.Contains(i.Span)))
                         .GroupBy(i => Line(i)))
            {
                notes.Add($"{path}: line {use.Key}: still uses {use.First().Identifier.ValueText}, from the Dynamic Data folder that is out of the "
                          + "build (ADR 0224). Remove the use, or rebuild what it did.");
            }

            if (edits.Count > 0)
            {
                files[path] = ConstructorInjection.ApplyEdits(content, edits);
            }
        }

        return new ProjectChanges(files, notes);
    }

    /// <summary>The project file with an item group that keeps <paramref name="folders"/> out of the build, before its last <c>&lt;/Project&gt;</c>.</summary>
    private static string Excluded(string projectText, IReadOnlyList<string> folders)
    {
        var newline = ConstructorInjection.NewlineOf(projectText);
        var group = new StringBuilder();
        group.Append("  <ItemGroup>").Append(newline)
            .Append("    <!-- ASP.NET Dynamic Data is not migrated (ADR 0224): kept as the spec for a rebuilt admin, out of the build. -->").Append(newline);
        foreach (var folder in folders)
        {
            var glob = MsBuild(folder) + "**";
            group.Append($"    <Compile Remove=\"{glob}\" />").Append(newline)
                .Append($"    <Content Remove=\"{glob}\" />").Append(newline)
                .Append($"    <None Remove=\"{glob}\" />").Append(newline);
        }

        group.Append("  </ItemGroup>").Append(newline).Append(newline);
        var end = projectText.LastIndexOf("</Project>", StringComparison.Ordinal);
        return projectText.Insert(end, group.ToString());
    }

    /// <summary>A folder as MSBuild writes it in a glob: backslashes, with a trailing one ("" for the project folder).</summary>
    private static string MsBuild(string folder) => folder.Length == 0 ? "" : folder.Replace('/', '\\') + "\\";

    private static string Count(List<string> paths, string extension, string noun)
    {
        var count = paths.Count(p => p.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        return $"{count} {extension} {noun}{(count == 1 ? "" : "s")}";
    }

    private static HashSet<string> Declared(IReadOnlyList<SyntaxNode> roots, Func<SyntaxNode, IEnumerable<string>> names) =>
        new(roots.SelectMany(names), StringComparer.Ordinal);

    private static IEnumerable<string> Namespaces(SyntaxNode root) =>
        root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().Select(n => n.Name.ToString());

    /// <summary>Each type declared in <paramref name="root"/>, with the namespace it is declared in ("" for none).</summary>
    private static IEnumerable<(string Namespace, string Name)> Types(SyntaxNode root) =>
        root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()
            .Select(t => (string.Join(".", t.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name.ToString())), t.Identifier.ValueText));

    /// <summary><c>A.B.C</c>, <c>A.B</c> and <c>A</c>: the namespaces code in <c>A.B.C</c> sees without a using.</summary>
    private static IEnumerable<string> Enclosing(string ns)
    {
        for (var name = ns; name.Length > 0; name = name.LastIndexOf('.') is var dot and > 0 ? name[..dot] : "")
        {
            yield return name;
        }
    }

    /// <summary>The receiver a member-access chain starts from: <c>A</c> in <c>A.B.C</c>.</summary>
    private static ExpressionSyntax Leftmost(MemberAccessExpressionSyntax access)
    {
        ExpressionSyntax expression = access;
        while (expression is MemberAccessExpressionSyntax member)
        {
            expression = member.Expression;
        }

        return expression;
    }

    /// <summary>
    /// Whether <paramref name="statement"/> is in a block or switch section and alone on its lines (only whitespace before
    /// it, and only whitespace or a comment after it), so a line comment over it removes nothing else.
    /// </summary>
    private static bool OwnLinesInBlock(string content, StatementSyntax statement)
    {
        if (statement.Parent is not (BlockSyntax or SwitchSectionSyntax))
        {
            return false;
        }

        var start = LineStart(content, statement.SpanStart);
        if (start != 0 && content[start - 1] != '\n' || start != statement.SpanStart && content[start..statement.SpanStart].Trim().Length > 0)
        {
            return false;
        }

        var end = content.IndexOf('\n', statement.Span.End);
        var rest = content[statement.Span.End..(end < 0 ? content.Length : end)].Trim();
        return rest.Length == 0 || rest.StartsWith("//", StringComparison.Ordinal);
    }

    /// <summary>The start of the line <paramref name="position"/> is on, when only whitespace comes before it there.</summary>
    private static int LineStart(string content, int position)
    {
        var start = position;
        while (start > 0 && content[start - 1] is ' ' or '\t')
        {
            start--;
        }

        return start == 0 || content[start - 1] == '\n' ? start : position;
    }

    private static string OneLine(string text) => string.Join(" ", text.Split((char[])['\r', '\n', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries));

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}
