using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves EF6 code-first contexts off <c>Web.config</c> (eShop MVC log entries 17 and 18, #26 rank 7, ADR 0043).
/// On ASP.NET Core, <c>base("name=X")</c> fails on first use (no connection string named 'X' in the config file), and
/// a context with no <c>DbConfiguration</c> quietly runs on the deprecated <c>System.Data.SqlClient</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A constructor with <c>: base("name=X")</c> gets an <c>IConfiguration configuration</c> parameter and calls
/// <c>: base(configuration.GetConnectionString("X"))</c>. A constructor that already takes an <c>IConfiguration</c>
/// uses that parameter.</item>
/// <item>The context gets <c>[DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]</c>, which moves EF6 to
/// <c>Microsoft.Data.SqlClient</c> through <c>Microsoft.EntityFramework.SqlServer</c>.</item>
/// <item>Missing usings are added: <c>Microsoft.Extensions.Configuration</c>, <c>System.Data.Entity</c>,
/// <c>System.Data.Entity.SqlServer</c>.</item>
/// </list>
/// <para>
/// A project codemod because the attribute is only safe when nothing else in the project configures EF6: EF6 allows
/// one <c>DbConfiguration</c> per AppDomain. The project has its own when a class derives from <c>DbConfiguration</c>,
/// code calls <c>DbConfiguration.SetConfiguration</c>, a context names another type in <c>DbConfigurationType</c>, or a
/// config file sets <c>codeConfigurationType</c>. Then the constructors are still rewritten and a note says to add the
/// provider to that configuration.
/// </para>
/// <para>
/// Only EF6 classes (the file uses <c>System.Data.Entity</c>, not <c>Microsoft.EntityFrameworkCore</c>) whose first
/// base type is <c>DbContext</c>, that are not partial, static or abstract, and that no other class in the project
/// derives from. Left alone with a note: database-first (EDMX) contexts, recognised by an <c>&lt;auto-generated&gt;</c>
/// file header or an <c>OnModelCreating</c> that throws <c>UnintentionalCodeFirstException</c>, because their provider
/// switch also needs the SSDL and the EntityClient connection string changed; and base contexts. Left alone silently:
/// <c>base("X")</c> without <c>name=</c> (it can mean a database name), any other base argument, <c>this(...)</c>, and
/// the whole class when a constructor would need a parameter named <c>configuration</c> that another parameter already
/// uses, or another constructor already takes an <c>IConfiguration</c>.
/// </para>
/// Syntax only. The changed constructor breaks every <c>new</c> of the context at compile time, which is loud.
/// </remarks>
public sealed class Ef6ContextConfigurationCodemod : IProjectCodemod
{
    private const string ParameterName = "configuration";
    internal const string ConfigurationNamespace = "Microsoft.Extensions.Configuration";
    private const string EntityNamespace = "System.Data.Entity";
    internal const string SqlServerNamespace = "System.Data.Entity.SqlServer";
    private const string ProviderConfiguration = "MicrosoftSqlDbConfiguration";
    internal const string Attribute = $"[DbConfigurationType(typeof({ProviderConfiguration}))]";

    public string Name => "ef6-context-configuration";

    public bool CanApply(ProjectSnapshot project) => project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("DbContext", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        // Parse every source file once: the base-class and own-configuration checks look across the project.
        var sources = project.Files.Where(f => IsSource(f.Key) && f.Value.Length > 0)
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var classes = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()).ToList();
        var bases = classes.SelectMany(c => c.BaseList?.Types.Take(1) ?? []).Select(t => SimpleName(t.Type)).ToHashSet(StringComparer.Ordinal);
        var ownConfiguration = OwnConfiguration(project, sources.Select(s => (s.Path, s.Root)));

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content, root) in sources)
        {
            if (!UsesEf6(root))
            {
                continue;
            }

            var contexts = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(IsContext).ToList();
            if (contexts.Count == 0)
            {
                continue;
            }

            var generated = IsGenerated(root);
            var targets = new List<ClassDeclarationSyntax>();
            foreach (var type in contexts)
            {
                var name = type.Identifier.ValueText;
                if (generated || IsDatabaseFirst(type))
                {
                    // ef6-edmx-provider moves these (ADR 0188); one it left still reads web.config.
                    if (Ef6EdmxProviderCodemod.NameConstructors(type).Any())
                    {
                        notes.Add($"{path}: {name} is a database-first (EDMX) context. Switch it to Microsoft.Data.SqlClient by hand: "
                                  + "the SSDL Provider, the EntityClient connection string's provider=, and the connection string's source (ADR 0043, ADR 0188).");
                    }
                }
                else if (bases.Contains(name))
                {
                    notes.Add($"{path}: {name} is a base class of other contexts, so it was left alone; move its subclasses off "
                              + "Web.config by hand (ADR 0043).");
                }
                else if (IsRewritable(type))
                {
                    targets.Add(type);
                }
            }

            if (Rewrite(content, root, targets, addAttribute: ownConfiguration is null) is { } result)
            {
                files[path] = result;
                if (ownConfiguration is not null && targets.Any(t => !HasAttribute(t, "DbConfigurationType")))
                {
                    notes.Add($"{path}: the project configures EF6 in {ownConfiguration}, so no DbConfigurationType was added. "
                              + "Register Microsoft.Data.SqlClient there (MicrosoftSqlProviderServices, ADR 0043).");
                }
            }
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    internal static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>The file's new text, or null when nothing changes.</summary>
    private static string? Rewrite(string content, SyntaxNode root, List<ClassDeclarationSyntax> targets, bool addAttribute)
    {
        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edits = new List<(TextSpan Span, string Text)>();
        var needed = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in targets)
        {
            var constructorEdits = ConstructorEdits(type).ToList();
            if (constructorEdits.Any(e => e is null))
            {
                continue; // a constructor it cannot rewrite safely: leave the whole class
            }

            edits.AddRange(constructorEdits.SelectMany(e => e!));
            if (constructorEdits.Any(e => e!.Count > 1))
            {
                needed.Add(ConfigurationNamespace);
            }

            if (addAttribute && !HasAttribute(type, "DbConfigurationType"))
            {
                edits.Add((new TextSpan(type.SpanStart, 0), $"{Attribute}{newline}{Indent(content, type)}"));
                needed.Add(EntityNamespace);
                needed.Add(SqlServerNamespace);
            }
        }

        if (edits.Count == 0)
        {
            return null;
        }

        UsingEdit(root, content, newline, needed, edits);

        var builder = new StringBuilder(content);
        foreach (var (span, text) in edits.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.Length))
        {
            builder.Remove(span.Start, span.Length).Insert(span.Start, text);
        }

        var result = builder.ToString();
        return result == content ? null : result;
    }

    /// <summary>Where the project already configures EF6 (a file path), or null when it does not.</summary>
    internal static string? OwnConfiguration(ProjectSnapshot project, IEnumerable<(string Path, SyntaxNode Root)> sources)
    {
        foreach (var (path, root) in sources)
        {
            var nodes = root.DescendantNodes().ToList();
            if (nodes.OfType<ClassDeclarationSyntax>().Any(c => c.BaseList?.Types.FirstOrDefault() is { } first
                                                               && SimpleName(first.Type).EndsWith("DbConfiguration", StringComparison.Ordinal))
                || nodes.OfType<MemberAccessExpressionSyntax>().Any(m => m.Name.Identifier.ValueText == "SetConfiguration"
                                                                         && SimpleName(m.Expression) == "DbConfiguration")
                || nodes.OfType<AttributeSyntax>().Any(a => SimpleName(a.Name) is "DbConfigurationType" or "DbConfigurationTypeAttribute"
                                                           && a.ArgumentList?.Arguments is [{ Expression: TypeOfExpressionSyntax t }]
                                                           && SimpleName(t.Type) != ProviderConfiguration))
            {
                return path;
            }
        }

        return project.Files.Keys
            .Where(p => p.EndsWith(".config", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault(p => project.Files[p].Contains("codeConfigurationType", StringComparison.Ordinal));
    }

    /// <summary>EF6, not EF Core: the file imports or names <c>System.Data.Entity</c> and does not import EF Core.</summary>
    internal static bool UsesEf6(SyntaxNode root)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>().Select(u => u.Name?.ToString() ?? "").ToList();
        return !usings.Any(u => u.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal))
               && (usings.Contains(EntityNamespace)
                   || root.DescendantNodes().OfType<QualifiedNameSyntax>().Any(q => q.ToString() == $"{EntityNamespace}.DbContext"));
    }

    /// <summary>The file carries the generated-code marker that EF's database-first templates write.</summary>
    internal static bool IsGenerated(SyntaxNode root) =>
        root.GetLeadingTrivia().Any(t => (t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia))
                                         && t.ToString().Contains("<auto-generated", StringComparison.OrdinalIgnoreCase));

    internal static bool IsContext(ClassDeclarationSyntax type) =>
        type.BaseList?.Types.FirstOrDefault() is { Type: not GenericNameSyntax } first && SimpleName(first.Type) == "DbContext";

    internal static bool IsDatabaseFirst(ClassDeclarationSyntax type) =>
        type.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(o => SimpleName(o.Type) == "UnintentionalCodeFirstException");

    private static bool IsRewritable(ClassDeclarationSyntax type) =>
        !type.Modifiers.Any(SyntaxKind.PartialKeyword)
        && !type.Modifiers.Any(SyntaxKind.StaticKeyword)
        && !type.Modifiers.Any(SyntaxKind.AbstractKeyword)
        && type.ParameterList is null
        // ef6-context-connection gave it its configured provider (ADR 0238).
        && !Ef6ContextConnectionCodemod.HasHelper(type);

    internal static bool HasAttribute(ClassDeclarationSyntax type, string name) =>
        type.AttributeLists.SelectMany(l => l.Attributes).Select(a => SimpleName(a.Name))
            .Any(n => n == name || n == name + "Attribute");

    /// <summary>
    /// Per constructor with <c>: base("name=X")</c>: its edits (more than one when a parameter is added), or null when
    /// it cannot be rewritten safely.
    /// </summary>
    private static IEnumerable<List<(TextSpan Span, string Text)>?> ConstructorEdits(ClassDeclarationSyntax type)
    {
        foreach (var constructor in type.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (constructor.Modifiers.Any(SyntaxKind.StaticKeyword)
                || constructor.Initializer is not { RawKind: (int)SyntaxKind.BaseConstructorInitializer } initializer
                || initializer.ArgumentList.Arguments is not [{ NameColon: null, Expression: LiteralExpressionSyntax literal } argument]
                || !literal.IsKind(SyntaxKind.StringLiteralExpression)
                || Key(literal.Token.ValueText) is not { } key)
            {
                continue;
            }

            var parameters = constructor.ParameterList.Parameters;
            var existing = parameters.FirstOrDefault(p => p.Type is not null && SimpleName(p.Type) == "IConfiguration");
            // A parameter named "configuration" of another type, or a second constructor that already takes an
            // IConfiguration (adding one here could give two constructors the same signature).
            if (existing is null
                && (parameters.Any(p => p.Identifier.ValueText == ParameterName)
                    || type.Members.OfType<ConstructorDeclarationSyntax>().Any(c => c != constructor && c.ParameterList.Parameters
                        .Any(p => p.Type is not null && SimpleName(p.Type) == "IConfiguration"))))
            {
                yield return null;
                continue;
            }

            var name = existing?.Identifier.ValueText ?? ParameterName;
            var edits = new List<(TextSpan, string)>
            {
                (argument.Span, $"{name}.GetConnectionString({SymbolDisplay.FormatLiteral(key, quote: true)})"),
            };
            if (existing is null)
            {
                var parameter = $"IConfiguration {ParameterName}";
                edits.Add(parameters.Count == 0
                    ? (new TextSpan(constructor.ParameterList.CloseParenToken.SpanStart, 0), parameter)
                    : (new TextSpan(parameters[^1].Span.End, 0), $", {parameter}"));
            }

            yield return edits;
        }
    }

    /// <summary>The connection string name in <c>name=X</c>, or null for any other argument.</summary>
    internal static string? Key(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.StartsWith("name", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var rest = trimmed["name".Length..].TrimStart();
        if (!rest.StartsWith('='))
        {
            return null;
        }

        var key = rest[1..].Trim();
        return key.Length == 0 || key.Contains(';', StringComparison.Ordinal) || key.Contains('=', StringComparison.Ordinal) ? null : key;
    }

    internal static void UsingEdit(SyntaxNode root, string content, string newline, HashSet<string> needed, List<(TextSpan, string)> edits)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
            .ToList();
        var missing = needed.Where(n => !usings.Any(u => u.Name?.ToString() == n)).Order(StringComparer.Ordinal).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        if (usings.Count > 0)
        {
            var last = usings.Where(u => u.Parent == usings[0].Parent).Last();
            var indent = Indent(content, last);
            edits.Add((new TextSpan(last.Span.End, 0), string.Concat(missing.Select(n => $"{newline}{indent}using {n};"))));
        }
        else if (root.ChildNodes().FirstOrDefault(n => n is MemberDeclarationSyntax) is { } member)
        {
            edits.Add((new TextSpan(member.FullSpan.Start, 0), string.Concat(missing.Select(n => $"using {n};{newline}")) + newline));
        }
    }

    internal static string SimpleName(SyntaxNode node) => node switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        MemberAccessExpressionSyntax access => SimpleName(access.Name),
        GenericNameSyntax generic => generic.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => node.ToString(),
    };

    /// <summary>The whitespace before the node on its line, or "" when something else comes first.</summary>
    internal static string Indent(string content, SyntaxNode node)
    {
        var lineStart = node.SpanStart == 0 ? 0 : content.LastIndexOf('\n', node.SpanStart - 1) + 1;
        var before = content[lineStart..node.SpanStart];
        return string.IsNullOrWhiteSpace(before) ? before : "";
    }
}
