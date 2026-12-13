using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Replaces <c>ConfigurationManager</c> reads with an injected <c>IConfiguration</c> (eShop MVC log entry 16, #26 rank 6,
/// ADR 0042). On ASP.NET Core, <c>ConfigurationManager.AppSettings["X"]</c> still compiles and returns null, so the
/// failure only shows at run time.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>ConfigurationManager.AppSettings["X"]</c> and <c>.AppSettings.Get("X")</c> → <c>configuration["X"]</c>.</item>
/// <item><c>ConfigurationManager.ConnectionStrings["X"].ConnectionString</c> → <c>configuration.GetConnectionString("X")</c>.</item>
/// <item>The class gets a <c>private readonly IConfiguration</c> field (or reuses one it has), its constructor gets an
/// <c>IConfiguration configuration</c> parameter (or a new public constructor is added), and the file gets
/// <c>using Microsoft.Extensions.Configuration;</c>. <c>using System.Configuration;</c> goes when nothing else in the
/// file needs it.</item>
/// </list>
/// The field follows the class's own naming: <c>_configuration</c> if any instance field starts with an underscore or
/// there are none, otherwise <c>configuration</c> (assigned with <c>this.</c>).
/// <para>
/// Left alone, for a person or a later step: reads in static classes and static members (a typed settings wrapper is
/// the usual shape), in field and property initializers and constructor initializers; and every read in a class that
/// is partial, abstract, has a primary constructor, has more than one instance constructor, has a non-public or
/// expression-bodied one, already uses the name <c>configuration</c> or <c>_configuration</c>, or derives from
/// <c>HttpApplication</c> or a Web Forms page, user control or master page (they are rewritten, not injected), or is a
/// test class (a test framework attribute on it or its members: the framework builds it and has no <c>IConfiguration</c>).
/// <c>ConnectionStrings["X"]</c> used for anything but <c>.ConnectionString</c>, and other <c>AppSettings</c> members,
/// are left too. <c>quelvo scan</c> rule QV2007 still finds everything left.
/// </para>
/// Syntax only. Adding a constructor parameter breaks a <c>new</c> of the class or a derived class's constructor at
/// compile time, which is loud; leaving a read in place is the silent failure this codemod exists to remove.
/// </remarks>
public sealed class ConfigurationInjectionCodemod : ICodemod, IProjectCodemod
{
    private const string NewNamespace = "Microsoft.Extensions.Configuration";
    private const string OldNamespace = "System.Configuration";
    private const string ParameterName = "configuration";

    private static readonly HashSet<string> ManagerNames = new(StringComparer.Ordinal) { "ConfigurationManager", "WebConfigurationManager" };

    /// <summary>Types from <c>System.Configuration</c> that keep its using directive in place.</summary>
    private static readonly HashSet<string> OldNamespaceTypes = new(StringComparer.Ordinal)
    {
        "ConfigurationManager", "ConfigurationSection", "ConfigurationSectionGroup", "ConfigurationElement",
        "ConfigurationElementCollection", "ConfigurationProperty", "ConfigurationPropertyAttribute",
        "ConfigurationCollectionAttribute", "ConfigurationErrorsException", "ConnectionStringSettings",
        "ConnectionStringSettingsCollection", "ConfigurationUserLevel", "ExeConfigurationFileMap", "AppSettingsSection",
        "ApplicationSettingsBase", "SettingsBase", "SettingsProperty", "IConfigurationSectionHandler",
    };

    public string Name => "configuration-injection";

    public bool CanApply(CodemodFile file) =>
        file.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        && file.Content.Contains("ConfigurationManager", StringComparison.Ordinal);

    public bool CanApply(ProjectSnapshot project) => project.Files.Any(f => CanApply(new CodemodFile(f.Key, f.Value)));

    /// <summary>
    /// Every file of the project, leaving the classes its code creates with <c>new</c>: a constructor parameter would
    /// break those calls, so <c>configuration-static-accessor</c> reads their configuration through the holder (ADR 0226).
    /// </summary>
    public ProjectChanges Apply(ProjectSnapshot project)
    {
        var constructed = ConstructorInjection.ConstructedWithNew(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content) in project.Files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var file = new CodemodFile(path, content);
            if (CanApply(file) && Apply(file, constructed) is { } changed && changed.Content != content)
            {
                files[path] = changed.Content;
            }
        }

        return files.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, []);
    }

    public CodemodFile Apply(CodemodFile file) => Apply(file, new HashSet<string>(StringComparer.Ordinal));

    private CodemodFile Apply(CodemodFile file, IReadOnlySet<string> constructed)
    {
        if (!CanApply(file))
        {
            return file;
        }

        var content = file.Content;
        var root = CSharpSyntaxTree.ParseText(content).GetRoot();
        var newline = ConstructorInjection.NewlineOf(content);
        var edits = new List<(TextSpan Span, string Text)>();
        var rewritten = new List<SyntaxNode>();

        var reads = root.DescendantNodes().Select(Read).OfType<ConfigRead>().ToList();
        foreach (var group in reads.Where(r => r.Class is not null && !constructed.Contains(r.Class.Identifier.ValueText)).GroupBy(r => r.Class!))
        {
            if (ConstructorInjection.Plan(group.Key, content, newline, "IConfiguration", ParameterName) is not { } plan)
            {
                continue;
            }

            foreach (var read in group)
            {
                edits.Add((read.Node.Span, read.Replacement(plan.Field)));
                rewritten.Add(read.Node);
            }

            edits.AddRange(plan.Edits);
        }

        if (edits.Count == 0)
        {
            return file;
        }

        UsingEdits(root, content, newline, rewritten, edits);

        var result = ConstructorInjection.ApplyEdits(content, edits);
        return result == content ? file : file with { Content = result };
    }

    /// <summary>A rewritable read: the node to replace, its key argument, and the class whose instance it runs in.</summary>
    internal sealed record ConfigRead(SyntaxNode Node, string Key, bool IsConnectionString, ClassDeclarationSyntax? Class)
    {
        public string Replacement(string field) => IsConnectionString ? $"{field}.GetConnectionString({Key})" : $"{field}[{Key}]";
    }

    internal static ConfigRead? Read(SyntaxNode node) => node switch
    {
        // ConfigurationManager.AppSettings["X"]
        ElementAccessExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AppSettings" } settings,
            ArgumentList.Arguments: [var key],
        } when IsManager(settings.Expression) && IsKey(key)
            => new ConfigRead(node, key.Expression.ToString(), false, ConstructorInjection.InstanceClass(node)),

        // ConfigurationManager.AppSettings.Get("X")
        InvocationExpressionSyntax
        {
            Expression: MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "Get",
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AppSettings" } settings,
            },
            ArgumentList.Arguments: [var key],
        } when IsManager(settings.Expression) && IsKey(key)
            => new ConfigRead(node, key.Expression.ToString(), false, ConstructorInjection.InstanceClass(node)),

        // ConfigurationManager.ConnectionStrings["X"].ConnectionString
        MemberAccessExpressionSyntax
        {
            Name.Identifier.ValueText: "ConnectionString",
            Expression: ElementAccessExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConnectionStrings" } strings,
                ArgumentList.Arguments: [var key],
            },
        } when IsManager(strings.Expression) && IsKey(key)
            => new ConfigRead(node, key.Expression.ToString(), true, ConstructorInjection.InstanceClass(node)),

        _ => null,
    };

    private static bool IsManager(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => ManagerNames.Contains(name.Identifier.ValueText),
        MemberAccessExpressionSyntax access => ManagerNames.Contains(access.Name.Identifier.ValueText),
        QualifiedNameSyntax qualified => ManagerNames.Contains(qualified.Right.Identifier.ValueText),
        AliasQualifiedNameSyntax alias => ManagerNames.Contains(alias.Name.Identifier.ValueText),
        _ => false,
    };

    /// <summary>A key, not an index: <c>AppSettings[0]</c> reads by position.</summary>
    private static bool IsKey(ArgumentSyntax argument) =>
        argument.NameColon is null
        && argument.RefKindKeyword.IsKind(SyntaxKind.None)
        && !argument.Expression.IsKind(SyntaxKind.NumericLiteralExpression);

    private static void UsingEdits(SyntaxNode root, string content, string newline, List<SyntaxNode> rewritten, List<(TextSpan, string)> edits)
    {
        var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
            .ToList();
        if (usings.Any(u => u.Name?.ToString() == NewNamespace))
        {
            return;
        }

        var newUsing = $"using {NewNamespace};";
        var old = usings.FirstOrDefault(u => u.Name?.ToString() == OldNamespace);
        if (old is not null)
        {
            var stillNeeded = root.DescendantTokens()
                .Where(t => t.IsKind(SyntaxKind.IdentifierToken) && OldNamespaceTypes.Contains(t.ValueText))
                .Any(t => t.Parent?.FirstAncestorOrSelf<UsingDirectiveSyntax>() is null
                          && !rewritten.Any(r => r.Span.Contains(t.Span)));
            edits.Add(stillNeeded
                ? (new TextSpan(old.Span.End, 0), $"{newline}{ConstructorInjection.Indent(content, old)}{newUsing}")
                : (old.Span, newUsing));
        }
        else if (ConstructorInjection.AddUsings(root, content, newline, NewNamespace) is { } add)
        {
            edits.Add(add);
        }
    }
}
