using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Moves an EF6 database-first (EDMX) model to <c>Microsoft.Data.SqlClient</c> and off <c>Web.config</c>, in the project
/// that holds the model (#77, ADR 0188). The connection strings, which live in the app project, are
/// <c>ef6-edmx-connection-strings</c>' part; setting the holder up at startup is <c>configuration-holder-setup</c>'s.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>In each <c>.edmx</c>, the SSDL's <c>Provider="System.Data.SqlClient"</c> becomes <c>Microsoft.Data.SqlClient</c>.
/// The build embeds the <c>.ssdl</c> from it (ADR 0187).</item>
/// <item>Each database-first context's <c>: base("name=X")</c> becomes
/// <c>: base(global::Root.CurrentConfiguration.Value.GetConnectionString("X"))</c>. The constructor keeps its
/// parameters, so every <c>new</c> of the context and every container registration still compiles. The holder is the
/// one <c>configuration-static-accessor</c> writes (ADR 0165); the project gets one when it has none.</item>
/// <item>The context gets <c>[DbConfigurationType(typeof(MicrosoftSqlDbConfiguration))]</c>, as code-first contexts do
/// (ADR 0043).</item>
/// </list>
/// <para>
/// All or nothing per project: EF6 allows one <c>DbConfiguration</c> per AppDomain, and a model whose SSDL and connection
/// string disagree on the provider fails at its first query. Left with a note: a project that configures EF6 itself, a
/// project with an EDMX model but no database-first context, a model on another provider, and a project whose
/// <c>CurrentConfiguration</c> is not the holder.
/// </para>
/// The context file is generated: regenerating it from the model undoes the change, which the note says.
/// </remarks>
public sealed partial class Ef6EdmxProviderCodemod : IProjectCodemod
{
    internal const string OldProvider = "System.Data.SqlClient";
    internal const string NewProvider = "Microsoft.Data.SqlClient";

    public string Name => "ef6-edmx-provider";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsModel(f.Key) && SsdlProvider(f.Value) == OldProvider);

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var models = project.Files.Where(f => IsModel(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
        var notes = new List<string>();
        foreach (var (path, text) in models)
        {
            if (SsdlProvider(text) is { } provider and not (OldProvider or NewProvider))
            {
                notes.Add($"{path}: the model's store provider is {provider}, not SQL Server; it was left (ADR 0188).");
            }
        }

        var sources = project.Files.Where(f => Ef6ContextConfigurationCodemod.IsSource(f.Key) && f.Value.Length > 0)
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();

        if (Ef6ContextConfigurationCodemod.OwnConfiguration(project, sources.Select(s => (s.Path, s.Root))) is { } own)
        {
            notes.Add($"{project.ProjectFile}: the project configures EF6 in {own}, so its EDMX models were left. Register "
                      + "Microsoft.Data.SqlClient there (MicrosoftSqlProviderServices), then switch each model's SSDL Provider and "
                      + "connection string's provider= together (ADR 0188).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var contexts = sources
            .Where(s => Ef6ContextConfigurationCodemod.UsesEf6(s.Root))
            .SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Where(Ef6ContextConfigurationCodemod.IsContext)
                .Where(c => Ef6ContextConfigurationCodemod.IsGenerated(s.Root) || Ef6ContextConfigurationCodemod.IsDatabaseFirst(c))
                .Select(c => (s.Path, s.Content, s.Root, Type: c)))
            .ToList();
        if (contexts.Count == 0)
        {
            notes.Add($"{project.ProjectFile}: the project has an EDMX model but no database-first context, so the model was left: "
                      + "the context that loads it needs the Microsoft.Data.SqlClient provider registered too (ADR 0188).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        // The holder the contexts read the connection string through: the project's own, or a new one.
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var (holder, newHolder, problem) = ConfigurationStaticAccessorCodemod.EnsureHolder(project, sources.Select(s => s.Root),
            contexts[0].Content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n",
            "Database-first EF6 contexts read their connection strings through it (ADR 0188)");
        if (holder is null)
        {
            notes.Add($"{project.ProjectFile}: {problem}, so its EDMX models were left (ADR 0188).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        if (newHolder is { } holderFile)
        {
            files[holderFile.Key] = holderFile.Value;
        }

        foreach (var group in contexts.GroupBy(c => c.Path))
        {
            var (path, content, root, _) = group.First();
            var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var edits = new List<(TextSpan Span, string Text)>();
            var needed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, _, _, type) in group)
            {
                foreach (var (argument, key) in NameConstructors(type))
                {
                    edits.Add((argument.Span, $"{holder}.Value.GetConnectionString({SymbolDisplay.FormatLiteral(key, quote: true)})"));
                    needed.Add(Ef6ContextConfigurationCodemod.ConfigurationNamespace);
                }

                if (!Ef6ContextConfigurationCodemod.HasAttribute(type, "DbConfigurationType"))
                {
                    edits.Add((new TextSpan(type.SpanStart, 0),
                        $"{Ef6ContextConfigurationCodemod.Attribute}{newline}{Ef6ContextConfigurationCodemod.Indent(content, type)}"));
                    needed.Add("System.Data.Entity");
                    needed.Add(Ef6ContextConfigurationCodemod.SqlServerNamespace);
                }

                notes.Add($"{path}: {type.Identifier.ValueText} now uses Microsoft.Data.SqlClient and reads its connection string from "
                          + "configuration (ADR 0188). The file is generated: regenerating it from the model undoes this, and the EDMX "
                          + "designer needs System.Data.SqlClient back to open the model.");
            }

            if (edits.Count == 0)
            {
                continue;
            }

            Ef6ContextConfigurationCodemod.UsingEdit(root, content, newline, needed, edits);
            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        foreach (var (path, text) in models)
        {
            if (SsdlProvider(text) == OldProvider && SsdlSchema().Match(text) is { Success: true } schema)
            {
                var element = schema.Value;
                var replaced = ProviderAttribute().Replace(element, $"Provider=\"{NewProvider}\"", 1);
                files[path] = text[..schema.Index] + replaced + text[(schema.Index + schema.Length)..];
            }
        }

        return new ProjectChanges(files, notes);
    }

    /// <summary>The context's constructors with <c>: base("name=X")</c>: the argument and X.</summary>
    internal static IEnumerable<(ArgumentSyntax Argument, string Key)> NameConstructors(ClassDeclarationSyntax type)
    {
        foreach (var constructor in type.Members.OfType<ConstructorDeclarationSyntax>())
        {
            if (!constructor.Modifiers.Any(SyntaxKind.StaticKeyword)
                && constructor.Initializer is { RawKind: (int)SyntaxKind.BaseConstructorInitializer } initializer
                && initializer.ArgumentList.Arguments is [{ NameColon: null, Expression: LiteralExpressionSyntax literal } argument]
                && literal.IsKind(SyntaxKind.StringLiteralExpression)
                && Ef6ContextConfigurationCodemod.Key(literal.Token.ValueText) is { } key)
            {
                yield return (argument, key);
            }
        }
    }

    internal static bool IsModel(string path) => path.EndsWith(".edmx", StringComparison.OrdinalIgnoreCase);

    /// <summary>The SSDL's store provider, or null when the file has no storage schema.</summary>
    internal static string? SsdlProvider(string edmx) =>
        SsdlSchema().Match(edmx) is { Success: true } schema && ProviderAttribute().Match(schema.Value) is { Success: true } provider
            ? provider.Groups["value"].Value
            : null;

    /// <summary>The SSDL's opening <c>Schema</c> element (its namespace ends in <c>/edm/ssdl</c>).</summary>
    [GeneratedRegex(@"<(?:\w+:)?Schema\b[^>]*xmlns=""http://schemas\.microsoft\.com/ado/\d{4}/\d{2}/edm/ssdl""[^>]*>")]
    private static partial Regex SsdlSchema();

    [GeneratedRegex(@"\bProvider=""(?<value>[^""]*)""")]
    private static partial Regex ProviderAttribute();
}
