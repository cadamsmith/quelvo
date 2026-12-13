using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Reads configuration in static code through a static <c>IConfiguration</c> holder the app sets at startup (ADR 0165),
/// as <c>httpcontext-current-accessor</c> does for the request (ADR 0096). <c>configuration-injection</c> (ADR 0042)
/// injects <c>IConfiguration</c> into instances and leaves static code, which has no constructor to take it.
/// </summary>
/// <remarks>
/// <para>In static code (a static member, or any member of a static class), and in an instance field's or
/// auto-property's initializer (ADR 0176), and in a class the project creates with <c>new</c> (ADR 0226), these reads of <c>ConfigurationManager</c>
/// or <c>WebConfigurationManager</c> are rewritten:</para>
/// <list type="bullet">
/// <item><c>AppSettings[key]</c> and <c>AppSettings.Get(key)</c> → <c>CurrentConfiguration.Value[key]</c>;</item>
/// <item><c>ConnectionStrings[name].ConnectionString</c> → <c>CurrentConfiguration.Value.GetConnectionString(name)</c>.</item>
/// </list>
/// <para>Pointing them at <c>System.Configuration.ConfigurationManager</c> instead would compile and return null: ASP.NET
/// Core doesn't read web.config. The project gets <c>CurrentConfiguration.cs</c> in its root namespace. Its <c>Value</c>
/// throws until <c>Configure</c> is called, so a missing setup line fails loudly. A <c>Program.cs</c> written by
/// <c>global-asax-program</c> gets <c>Configure(app.Configuration)</c> after <c>Build()</c>; other apps get a note with
/// the line. Runs before <c>configuration-package</c>, which gives a library the abstractions package for the holder.</para>
/// <para>Left: reads in other instance code (<c>configuration-injection</c>'s, or a person's), other members (<c>GetSection</c>,
/// <c>OpenWebConfiguration</c>, custom sections), and a project that already has a type named <c>CurrentConfiguration</c>.</para>
/// </remarks>
public sealed partial class ConfigurationStaticAccessorCodemod : IProjectCodemod
{
    internal const string Holder = "CurrentConfiguration";
    private static readonly HashSet<string> Managers = new(StringComparer.Ordinal) { "ConfigurationManager", "WebConfigurationManager" };

    public string Name => "configuration-static-accessor";

    public bool CanApply(ProjectSnapshot project) =>
        project.ProjectText.Contains("Sdk=", StringComparison.Ordinal)
        && project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("ConfigurationManager", StringComparison.Ordinal));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var folder = Folder(project);
        var holderPath = folder + Holder + ".cs";
        var constructed = ConstructorInjection.ConstructedWithNew(project);
        var sources = project.Files.Where(f => IsSource(f.Key) && f.Value.Contains("ConfigurationManager", StringComparison.Ordinal))
            .OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .Select(f => (f.Path, f.Content, f.Root, Reads: Reads(f.Root, constructed).ToList()))
            .Where(f => f.Reads.Count > 0)
            .ToList();
        if (sources.Count == 0)
        {
            return ProjectChanges.None;
        }

        if (project.Files.ContainsKey(holderPath) || project.Files.Any(f => IsSource(f.Key) && f.Value.Contains("class " + Holder, StringComparison.Ordinal)))
        {
            return new ProjectChanges(new Dictionary<string, string?>(),
                [$"{project.ProjectFile}: configuration reads in static code are left: the project already has a {Holder}."]);
        }

        var rootNamespace = RootNamespace(project);
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (path, content, root, reads) in sources)
        {
            var edits = reads.Select(r => (r.Span, r.Text)).ToList();
            if (root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString() is not { } ns
                || (ns != rootNamespace && !ns.StartsWith(rootNamespace + ".", StringComparison.Ordinal)))
            {
                if (ConstructorInjection.AddUsings(root, content, ConstructorInjection.NewlineOf(content), rootNamespace) is { } usings)
                {
                    edits.Add(usings);
                }
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        var newline = ConstructorInjection.NewlineOf(sources[0].Content);
        files[holderPath] = HolderText(rootNamespace, newline);

        var notes = new List<string>();
        var setup = $"global::{rootNamespace}.{Holder}.Configure(app.Configuration);";
        var programPath = folder + "Program.cs";
        if (project.Files.TryGetValue(programPath, out var program) && program.StartsWith(GlobalAsaxProgramCodemod.Header, StringComparison.Ordinal)
            && BuildLine().Match(program) is { Success: true } build)
        {
            var programNewline = program.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            files[programPath] = program[..(build.Index + build.Length)] + programNewline + "// Static code reads configuration through it (ADR 0165)."
                                 + programNewline + setup + program[(build.Index + build.Length)..];
        }
        else
        {
            notes.Add($"{project.ProjectFile}: static code reads configuration through {rootNamespace}.{Holder} now (ADR 0165). "
                      + $"Each app that runs this code adds, right after builder.Build(): {setup}");
        }

        return new ProjectChanges(files, notes);
    }

    /// <summary>The reads in static code, each with its replacement.</summary>
    private static IEnumerable<(TextSpan Span, string Text)> Reads(SyntaxNode root, IReadOnlySet<string> constructed)
    {
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                // X.AppSettings[key]
                case ElementAccessExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AppSettings" } settings } access
                    when IsManager(settings.Expression) && access.ArgumentList.Arguments.Count == 1 && HolderScope(access, constructed):
                    yield return (access.Span, $"{Holder}.Value[{access.ArgumentList.Arguments[0]}]");
                    break;

                // X.AppSettings.Get(key)
                case InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "Get",
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AppSettings" } settings,
                    },
                    ArgumentList.Arguments.Count: 1,
                } call when IsManager(settings.Expression) && HolderScope(call, constructed):
                    yield return (call.Span, $"{Holder}.Value[{call.ArgumentList.Arguments[0]}]");
                    break;

                // X.ConnectionStrings[name].ConnectionString
                case MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "ConnectionString",
                    Expression: ElementAccessExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ConnectionStrings" } strings,
                    } element,
                } read when IsManager(strings.Expression) && element.ArgumentList.Arguments.Count == 1 && HolderScope(read, constructed):
                    yield return (read.Span, $"{Holder}.Value.GetConnectionString({element.ArgumentList.Arguments[0]})");
                    break;
            }
        }
    }

    /// <summary><c>ConfigurationManager</c> or <c>WebConfigurationManager</c>, simple or qualified.</summary>
    internal static bool IsManager(ExpressionSyntax expression) => expression switch
    {
        IdentifierNameSyntax name => Managers.Contains(name.Identifier.ValueText),
        MemberAccessExpressionSyntax member => Managers.Contains(member.Name.Identifier.ValueText)
                                               && member.Expression.ToString() is "System.Configuration" or "System.Web.Configuration",
        _ => false,
    };

    /// <summary>
    /// Where the holder is the only way in: static code, an instance field's or auto-property's initializer (ADR 0176), or
    /// any member of an attribute class (ADR 0183).
    /// An initializer runs before the constructor and cannot use instance members, so an injected
    /// <c>IConfiguration</c> cannot reach it either, and <c>configuration-injection</c> leaves it.
    /// </summary>
    private static bool HolderScope(SyntaxNode node, IReadOnlySet<string> constructed) =>
        InStaticCode(node) || InInitializer(node)
        // ADR 0226: a class the code creates with new keeps its constructors, so configuration-injection leaves it.
        || ConstructorInjection.InConstructedClass(node, constructed)
        // ADR 0183: an attribute is built by the runtime, so it cannot be given IConfiguration either.
        || node.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault() is { } type && ConstructorInjection.IsAttributeClass(type);

    private static bool InInitializer(SyntaxNode node) =>
        node.Ancestors().OfType<EqualsValueClauseSyntax>().FirstOrDefault() is { } initializer
        && initializer.Parent switch
        {
            VariableDeclaratorSyntax declarator => declarator.Parent?.Parent is FieldDeclarationSyntax,
            PropertyDeclarationSyntax => true,
            _ => false,
        };

    /// <summary>Inside a static member, or a member of a static class.</summary>
    internal static bool InStaticCode(SyntaxNode node)
    {
        var member = node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault(m => m is not BaseTypeDeclarationSyntax);
        if (member is null)
        {
            return false;
        }

        var modifiers = member switch
        {
            BaseMethodDeclarationSyntax method => method.Modifiers,
            BasePropertyDeclarationSyntax property => property.Modifiers,
            BaseFieldDeclarationSyntax field => field.Modifiers,
            _ => default,
        };
        return modifiers.Any(SyntaxKind.StaticKeyword)
               || member.Parent is ClassDeclarationSyntax type && type.Modifiers.Any(SyntaxKind.StaticKeyword);
    }

    internal static string HolderText(string rootNamespace, string newline, string? purpose = null)
    {
        string[] lines =
        [
            "using System;",
            "using Microsoft.Extensions.Configuration;",
            "",
            $"namespace {rootNamespace}",
            "{",
            "    /// <summary>",
            $"    /// {purpose ?? "Was ConfigurationManager in static code (ADR 0165)"}: the app's configuration, set once at startup with",
            "    /// Configure(app.Configuration).",
            "    /// </summary>",
            $"    public static class {Holder}",
            "    {",
            "        private static IConfiguration configuration;",
            "",
            "        public static void Configure(IConfiguration value)",
            "        {",
            "            configuration = value ?? throw new ArgumentNullException(nameof(value));",
            "        }",
            "",
            "        public static IConfiguration Value =>",
            $"            configuration ?? throw new InvalidOperationException(\"Call {Holder}.Configure(app.Configuration) once at startup, in Program.cs.\");",
            "    }",
            "}",
        ];
        return string.Join(newline, lines) + newline;
    }

    /// <summary>
    /// The project's configuration holder for code that needs one (ADR 0188, 0191): its own, qualified with
    /// <c>global::</c>, or a new one to write. Null with a problem when another type has the holder's name.
    /// </summary>
    internal static (string? Qualified, KeyValuePair<string, string>? NewFile, string? Problem) EnsureHolder(
        ProjectSnapshot project, IEnumerable<SyntaxNode> roots, string newline, string purpose)
    {
        var types = roots.SelectMany(r => r.DescendantNodes().OfType<BaseTypeDeclarationSyntax>()).Where(t => t.Identifier.ValueText == Holder).ToList();
        if (types.OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Modifiers.Any(SyntaxKind.StaticKeyword)
                && c.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "Configure")) is { } existing)
        {
            return (existing.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault() is { } ns
                ? $"global::{ns.Name}.{Holder}"
                : $"global::{Holder}", null, null);
        }

        if (types.Count > 0)
        {
            return (null, null, $"the project has its own type named {Holder}");
        }

        var rootNamespace = RootNamespace(project);
        return ($"global::{rootNamespace}.{Holder}",
            KeyValuePair.Create(Folder(project) + Holder + ".cs", HolderText(rootNamespace, newline, purpose)), null);
    }

    internal static string RootNamespace(ProjectSnapshot project)
    {
        if (RootNamespaceElement().Match(project.ProjectText) is { Success: true } match)
        {
            return match.Groups["value"].Value.Trim();
        }

        var name = project.ProjectFile[(project.ProjectFile.LastIndexOf('/') + 1)..];
        return name[..name.LastIndexOf('.')];
    }

    internal static string Folder(ProjectSnapshot project) =>
        project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<RootNamespace>(?<value>[^<]+)</RootNamespace>")]
    private static partial Regex RootNamespaceElement();

    [GeneratedRegex(@"var\s+app\s*=\s*builder\.Build\(\);")]
    internal static partial Regex BuildLine();
}
