using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Gives an EF6 code-first context that <c>ef6-context-configuration</c> cannot move to SQL Server its connection from
/// configuration, with the provider its entry names (ADR 0238). <c>base("name=X")</c> fails on .NET 10: EF6 looks for
/// X in a config file ASP.NET Core does not load.
/// </summary>
/// <remarks>
/// <para>Each <c>: base("name=X")</c> becomes <c>: base(ConfiguredConnection("X"), true)</c>, and the context gets a
/// private static <c>ConfiguredConnection</c> that does what EF6 did with the entry: it reads
/// <c>ConfigurationManager.ConnectionStrings[name]</c>, makes the connection through <c>DbProviderFactories</c> with the
/// entry's provider name (<c>System.Data.SqlClient</c> when none is set), and owns it. When the entry is missing it
/// throws EF6's message. <c>connection-string-settings</c>, which runs next, turns the read into
/// <c>ConfiguredConnectionString.Get(name)</c> (ADR 0235); <c>provider-registrations</c> registers the factories the
/// config registered (ADR 0237). The constructors keep their parameters, so every <c>new</c> of the context and every
/// container registration still compiles.</para>
/// <para>Only the contexts <c>ef6-context-configuration</c> would not move: a partial context, or one whose entry's
/// provider (<c>ConnectionStringProviders:X</c> in <c>appsettings.json</c>, written by <c>webconfig-to-appsettings</c>)
/// is set and is not SQL Server. Otherwise its rules: EF6 classes whose first base type is <c>DbContext</c>, not
/// static or abstract, not generated or database-first, and not the base of another class. Left alone: a context that
/// already has a member named <c>ConfiguredConnection</c>, and one whose closing brace shares a line with other code.</para>
/// </remarks>
public sealed class Ef6ContextConnectionCodemod : IProjectCodemod
{
    internal const string HelperName = "ConfiguredConnection";
    private static readonly string[] SqlServerProviders = ["System.Data.SqlClient", "Microsoft.Data.SqlClient"];

    public string Name => "ef6-context-connection";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => Ef6ContextConfigurationCodemod.IsSource(f.Key)
                                  && f.Value.Contains("DbContext", StringComparison.Ordinal)
                                  && f.Value.Contains("name", StringComparison.OrdinalIgnoreCase));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => Ef6ContextConfigurationCodemod.IsSource(f.Key) && f.Value.Length > 0)
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var bases = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            .SelectMany(c => c.BaseList?.Types.Take(1) ?? [])
            .Select(t => Ef6ContextConfigurationCodemod.SimpleName(t.Type))
            .ToHashSet(StringComparer.Ordinal);
        var providers = Providers(project);

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content, root) in sources)
        {
            if (!Ef6ContextConfigurationCodemod.UsesEf6(root) || Ef6ContextConfigurationCodemod.IsGenerated(root))
            {
                continue;
            }

            var targets = root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Where(type => IsTarget(type, content, bases, providers))
                .ToList();
            if (Rewrite(content, root, targets) is { } result)
            {
                files[path] = result;
            }
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    /// <summary>The context moves here when ef6-context-configuration would not move it to SQL Server.</summary>
    private static bool IsTarget(ClassDeclarationSyntax type, string content, HashSet<string> bases, Dictionary<string, string> providers)
    {
        if (!Ef6ContextConfigurationCodemod.IsContext(type)
            || Ef6ContextConfigurationCodemod.IsDatabaseFirst(type)
            || type.Modifiers.Any(SyntaxKind.StaticKeyword)
            || type.Modifiers.Any(SyntaxKind.AbstractKeyword)
            || type.ParameterList is not null
            || bases.Contains(type.Identifier.ValueText)
            || HasHelper(type)
            || !OwnLine(content, type.CloseBraceToken))
        {
            return false;
        }

        var keys = Ef6EdmxProviderCodemod.NameConstructors(type).Select(c => c.Key).ToList();
        return keys.Count > 0
               && (type.Modifiers.Any(SyntaxKind.PartialKeyword)
                   || keys.Any(k => providers.TryGetValue(k, out var provider) && !SqlServerProviders.Contains(provider, StringComparer.OrdinalIgnoreCase)));
    }

    /// <summary>The class has a member named like the helper: this codemod's own, or one it must not clash with.</summary>
    internal static bool HasHelper(ClassDeclarationSyntax type) =>
        type.Members.Any(m => m switch
        {
            MethodDeclarationSyntax method => method.Identifier.ValueText == HelperName,
            PropertyDeclarationSyntax property => property.Identifier.ValueText == HelperName,
            FieldDeclarationSyntax field => field.Declaration.Variables.Any(v => v.Identifier.ValueText == HelperName),
            _ => false,
        });

    private static string? Rewrite(string content, SyntaxNode root, List<ClassDeclarationSyntax> targets)
    {
        if (targets.Count == 0)
        {
            return null;
        }

        var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var edits = new List<(TextSpan Span, string Text)>();
        foreach (var type in targets)
        {
            foreach (var (argument, key) in Ef6EdmxProviderCodemod.NameConstructors(type))
            {
                edits.Add((argument.Span, $"{HelperName}({SymbolDisplay.FormatLiteral(key, quote: true)}), true"));
            }

            var indent = Ef6ContextConfigurationCodemod.Indent(content, type) + "    ";
            var lineStart = content.LastIndexOf('\n', type.CloseBraceToken.SpanStart - 1) + 1;
            edits.Add((new TextSpan(lineStart, 0), Helper(indent, newline)));
        }

        Ef6ContextConfigurationCodemod.UsingEdit(root, content, newline, ["System", "System.Data.Common"], edits);

        var builder = new StringBuilder(content);
        foreach (var (span, text) in edits.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.Length))
        {
            builder.Remove(span.Start, span.Length).Insert(span.Start, text);
        }

        return builder.ToString();
    }

    private static string Helper(string indent, string newline)
    {
        string[] lines =
        [
            "",
            "/// <summary>",
            "/// Was base(\"name=X\") (ADR 0238): EF6 read the entry from Web.config, which ASP.NET Core does not load, and made",
            "/// the connection with the entry's provider. The same, from configuration; the context owns the connection.",
            "/// </summary>",
            $"private static DbConnection {HelperName}(string name)",
            "{",
            "    var entry = System.Configuration.ConfigurationManager.ConnectionStrings[name]",
            "        ?? throw new InvalidOperationException($\"No connection string named '{name}' could be found in the application config file.\");",
            "    var provider = string.IsNullOrEmpty(entry.ProviderName) ? \"System.Data.SqlClient\" : entry.ProviderName;",
            "    var connection = DbProviderFactories.GetFactory(provider).CreateConnection()!;",
            "    connection.ConnectionString = entry.ConnectionString;",
            "    return connection;",
            "}",
        ];
        return string.Concat(lines.Select(l => (l.Length == 0 ? "" : indent + l) + newline));
    }

    /// <summary>Nothing but whitespace before the token on its line.</summary>
    private static bool OwnLine(string content, SyntaxToken token)
    {
        var lineStart = content.LastIndexOf('\n', Math.Max(token.SpanStart - 1, 0)) + 1;
        return string.IsNullOrWhiteSpace(content[lineStart..token.SpanStart]) && token.SpanStart > 0;
    }

    /// <summary>appsettings.json's <c>ConnectionStringProviders</c>: connection string name to provider, names in any case.</summary>
    private static Dictionary<string, string> Providers(ProjectSnapshot project)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = project.Files.FirstOrDefault(f => string.Equals(f.Key, "appsettings.json", StringComparison.OrdinalIgnoreCase));
        if (file.Value is not { Length: > 0 } text)
        {
            return result;
        }

        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.EnumerateObject().FirstOrDefault(p => p.NameEquals("ConnectionStringProviders")) is { Value.ValueKind: JsonValueKind.Object } section)
            {
                foreach (var entry in section.Value.EnumerateObject().Where(e => e.Value.ValueKind == JsonValueKind.String))
                {
                    result[entry.Name] = entry.Value.GetString()!;
                }
            }
        }
        catch (JsonException)
        {
        }

        return result;
    }
}
