using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// A whole connection string entry, <c>ConfigurationManager.ConnectionStrings["X"]</c>, read from configuration again
/// (ADR 0235, #62). <c>configuration-injection</c> and <c>configuration-static-accessor</c> handle
/// <c>.ConnectionString</c> on it; this handles the rest: <c>.ProviderName</c>, <c>.Name</c>, <c>ToString()</c>, a null
/// check, or the entry kept in a variable or passed on.
/// </summary>
/// <remarks>
/// <para>Each <c>ConnectionStrings[name]</c> of <c>ConfigurationManager</c> or <c>WebConfigurationManager</c> becomes
/// <c>ConfiguredConnectionString.Get(name)</c>, a class written into the project's root namespace. It reads
/// <c>ConnectionStrings:name</c> and the provider name <c>webconfig-to-appsettings</c> moved to
/// <c>ConnectionStringProviders:name</c>, through the project's <c>CurrentConfiguration</c> holder (written when it has
/// none; <c>configuration-holder-setup</c> sets it up). As before, it is null when the name is not configured, and a
/// provider name that was never set reads <c>""</c>. <c>System.Configuration.ConfigurationManager</c> (the package)
/// would compile and read nothing: ASP.NET Core does not load web.config.</para>
/// <para>The type <c>ConnectionStringSettings</c>, where a declaration, a parameter, a property, a return, a cast, a
/// <c>new</c> or a type argument names it, becomes <c>ConfiguredConnectionString</c>, qualified with <c>global::</c>.
/// A file that no longer names <c>WebConfigurationManager</c> loses its <c>using System.Web.Configuration;</c>, a
/// namespace .NET 10 does not have.</para>
/// <para>Left: the collection itself (<c>foreach</c> over it, <c>Count</c>), connection strings of a
/// <c>Configuration</c> opened from a file, and a project with another type named <c>ConfiguredConnectionString</c> or
/// <c>CurrentConfiguration</c>, with a note. A project that passes the entry to another project of the solution gets its
/// own type, which that project's does not convert to.</para>
/// </remarks>
public sealed partial class ConnectionStringSettingsCodemod : IProjectCodemod
{
    internal const string TypeName = "ConfiguredConnectionString";
    private const string OldType = "ConnectionStringSettings";

    public string Name => "connection-string-settings";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && (f.Value.Contains("ConnectionStrings[", StringComparison.Ordinal)
                                                      || f.Value.Contains(OldType, StringComparison.Ordinal)));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var typePath = ConfigurationStaticAccessorCodemod.Folder(project) + TypeName + ".cs";
        var sources = project.Files.Where(f => IsSource(f.Key) && f.Value.Length > 0)
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var rootNamespace = ConfigurationStaticAccessorCodemod.RootNamespace(project);
        var qualified = $"global::{rootNamespace}.{TypeName}";
        var sites = sources.Select(s => (s.Path, s.Content, s.Root, Edits: Edits(s.Root, qualified).ToList()))
            .Where(s => s.Edits.Count > 0)
            .ToList();
        if (sites.Count == 0)
        {
            return ProjectChanges.None;
        }

        var notes = new List<string>();
        if (sources.Any(s => s.Path != typePath
                             && s.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t => t.Identifier.ValueText == TypeName)))
        {
            notes.Add($"{project.ProjectFile}: the project has its own type named {TypeName}, so ConnectionStrings[name] was left. "
                      + "ASP.NET Core does not read web.config: read the entry from configuration (ADR 0235).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var newline = ConstructorInjection.NewlineOf(sites[0].Content);
        var (holder, newHolder, problem) = ConfigurationStaticAccessorCodemod.EnsureHolder(project, sources.Select(s => s.Root), newline,
            "Connection strings and static code read configuration through it (ADR 0165, ADR 0235)");
        if (holder is null)
        {
            notes.Add($"{project.ProjectFile}: {problem}, so ConnectionStrings[name] was left. "
                      + "ASP.NET Core does not read web.config: read the entry from configuration (ADR 0235).");
            return new ProjectChanges(new Dictionary<string, string?>(), notes);
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (newHolder is { } file)
        {
            files[file.Key] = file.Value;
        }

        if (!project.Files.ContainsKey(typePath))
        {
            files[typePath] = TypeText(rootNamespace, holder, newline);
        }

        foreach (var (path, content, root, edits) in sites)
        {
            var all = edits.ToList();
            if (WebConfigurationUsing().Match(content) is { Success: true } line
                && !root.DescendantNodes().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.ValueText == "WebConfigurationManager"
                                                                                  && !edits.Any(e => e.Span.Contains(n.Span))))
            {
                all.Add((new TextSpan(line.Index, line.Length), ""));
            }

            files[path] = ConstructorInjection.ApplyEdits(content, all);
        }

        return new ProjectChanges(files, notes);
    }

    private static IEnumerable<(TextSpan Span, string Text)> Edits(SyntaxNode root, string qualified)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                // ConfigurationManager.ConnectionStrings[name]
                case ElementAccessExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConnectionStrings" } strings,
                    ArgumentList.Arguments: [var name],
                } access when ConfigurationStaticAccessorCodemod.IsManager(strings.Expression):
                    yield return (access.Span, $"{qualified}.Get({name})");
                    break;

                // System.Configuration.ConnectionStringSettings
                case QualifiedNameSyntax { Right.Identifier.ValueText: OldType } type
                    when type.Left.ToString() is "System.Configuration" or "global::System.Configuration" && IsTypePosition(type):
                    yield return (type.Span, qualified);
                    break;

                case IdentifierNameSyntax { Identifier.ValueText: OldType } type when IsTypePosition(type):
                    yield return (type.Span, qualified);
                    break;
            }
        }
    }

    /// <summary>Where only a type can stand, so a member that happens to be named <c>ConnectionStringSettings</c> is kept.</summary>
    private static bool IsTypePosition(TypeSyntax type) => type.Parent switch
    {
        VariableDeclarationSyntax declaration => declaration.Type == type && declaration.Parent is not null,
        ParameterSyntax parameter => parameter.Type == type,
        PropertyDeclarationSyntax property => property.Type == type,
        MethodDeclarationSyntax method => method.ReturnType == type,
        CastExpressionSyntax cast => cast.Type == type,
        ObjectCreationExpressionSyntax creation => creation.Type == type,
        TypeArgumentListSyntax => true,
        ArrayTypeSyntax array => array.ElementType == type,
        NullableTypeSyntax => true,
        DeclarationPatternSyntax pattern => pattern.Type == type,
        BinaryExpressionSyntax binary => binary.Right == type && binary.Kind() is SyntaxKind.AsExpression or SyntaxKind.IsExpression,
        _ => false,
    };

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[ \t]*using\s+System\.Web\.Configuration\s*;[ \t]*\r?\n", RegexOptions.Multiline)]
    private static partial Regex WebConfigurationUsing();

    private static string TypeText(string rootNamespace, string holder, string newline)
    {
        string[] lines =
        [
            "#nullable disable",
            "using Microsoft.Extensions.Configuration;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            "    /// Was System.Configuration's ConnectionStringSettings, an entry of Web.config's &lt;connectionStrings&gt;, which",
            "    /// ASP.NET Core does not read. Get reads ConnectionStrings:name and ConnectionStringProviders:name (ADR 0235).",
            "    /// </summary>",
            $"    public sealed class {TypeName}",
            "    {",
            $"        public {TypeName}()",
            "        {",
            "        }",
            "",
            $"        public {TypeName}(string name, string connectionString)",
            "            : this(name, connectionString, \"\")",
            "        {",
            "        }",
            "",
            $"        public {TypeName}(string name, string connectionString, string providerName)",
            "        {",
            "            Name = name;",
            "            ConnectionString = connectionString;",
            "            ProviderName = providerName;",
            "        }",
            "",
            "        public string Name { get; set; } = \"\";",
            "",
            "        public string ConnectionString { get; set; } = \"\";",
            "",
            "        /// <summary>\"\" when none was set, as in Web.config.</summary>",
            "        public string ProviderName { get; set; } = \"\";",
            "",
            "        /// <summary>The configured entry, or null when there is none, as ConnectionStrings[name] was.</summary>",
            $"        public static {TypeName} Get(string name)",
            "        {",
            $"            var configuration = {holder}.Value;",
            "            var connectionString = configuration.GetConnectionString(name);",
            "            return connectionString == null",
            "                ? null",
            $"                : new {TypeName}(name, connectionString, configuration[\"{WebConfigToAppSettingsCodemod.JsonProviders}:\" + name] ?? \"\");",
            "        }",
            "",
            "        public override string ToString() => ConnectionString;",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }
}
