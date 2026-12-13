using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// A Unity container that a method of the global class sets as MVC's resolver, kept on ASP.NET Core through
/// Unity.Microsoft.DependencyInjection (ADR 0229, owner's choice).
/// </summary>
/// <remarks>
/// <para>The method, called as <c>M();</c> from <c>Application_Start</c>, does <c>var c = new UnityContainer();</c> and
/// <c>DependencyResolver.SetResolver(new UnityDependencyResolver(c));</c>. It becomes <c>internal static void M(IUnityContainer c)</c>,
/// without those two statements or its <c>FilterProviders</c> ones. <c>Program.cs</c> hands an empty container to the host
/// before <c>Build()</c> and calls <c>M(unityContainer)</c> after it, in <c>Application_Start</c>'s order (ADR 0178), so
/// the setup that came before it (and the holders it reads) is in place. Unity reads registrations made after the
/// provider is built.</para>
/// <para>Controllers are added as services, so Unity creates them and sets their <c>[Dependency]</c> properties: without
/// that, ASP.NET Core creates them and every such property is null. <c>UnityFilterBuildUp</c> does the same for filter
/// attributes and global filters, on a copy per request, as Unity.Mvc's filter provider did. A global filter resolved
/// from the resolver, <c>GlobalFilters.Filters.Add((T)DependencyResolver.Current.GetService&lt;T&gt;())</c>, becomes
/// <c>options.Filters.Add(new T())</c>.</para>
/// <para>Unity.Mvc's template (<c>UnityMvcActivator</c> started by WebActivatorEx, <c>UnityConfig</c>) and a filter provider that
/// only builds attributes up are deleted, when <c>UnityConfig.RegisterTypes</c> registers nothing. The project's
/// Unity packages move to the versions Unity.Microsoft.DependencyInjection needs.</para>
/// </remarks>
public sealed partial class GlobalAsaxProgramCodemod
{
    internal const string UnityIntegration = "Unity.Microsoft.DependencyInjection";
    internal const string UnityIntegrationVersion = "5.11.5";
    internal const string UnityContainerVersion = "5.11.11";
    internal const string UnityAbstractionsVersion = "5.11.7";
    internal const string FilterBuildUpFile = "UnityFilterBuildUp.cs";

    private sealed record UnitySetup(
        StatementSyntax Call,
        MethodDeclarationSyntax Method,
        List<(TextSpan Span, string Text)> GlobalEdits,
        List<(StatementSyntax Statement, string Filter, string? Namespace)> GlobalFilters,
        List<string> DeletedFiles,
        List<string> Notes);

    private sealed partial class Translation
    {
        private UnitySetup? _unity;

        /// <summary>The Unity setup <c>Application_Start</c> calls, or null when there is none this codemod can keep.</summary>
        private UnitySetup? Unity(List<StatementSyntax> statements)
        {
            foreach (var statement in statements)
            {
                if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } call }
                    || (call.Expression switch
                    {
                        IdentifierNameSyntax id => id.Identifier.ValueText,
                        MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax owner, Name: IdentifierNameSyntax name } when owner.Identifier.ValueText == global.Identifier.ValueText => name.Identifier.ValueText,
                        _ => null,
                    }) is not { } methodName)
                {
                    continue;
                }

                var method = global.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == methodName
                    && m.Modifiers.Any(SyntaxKind.StaticKeyword) && m.ParameterList.Parameters.Count == 0 && m.ReturnType.ToString() == "void"
                    && m.TypeParameterList is null && m.Body is not null);
                if (method?.Body is null)
                {
                    continue;
                }

                var top = method.Body.Statements;
                var creation = top.OfType<LocalDeclarationStatementSyntax>().FirstOrDefault(l => l.Declaration.Variables is
                    [{ Initializer.Value: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 } created }] && SimpleName(created.Type) == "UnityContainer");
                if (creation is null)
                {
                    continue;
                }

                var container = creation.Declaration.Variables[0].Identifier.ValueText;
                var resolver = top.OfType<ExpressionStatementSyntax>().FirstOrDefault(s => s.Expression is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetResolver", Expression: var on },
                    ArgumentList.Arguments: [{ Expression: ObjectCreationExpressionSyntax { ArgumentList.Arguments: [{ Expression: IdentifierNameSyntax used }] } dependencyResolver }],
                } && SimpleName(on) == "DependencyResolver" && SimpleName(dependencyResolver.Type) == "UnityDependencyResolver" && used.Identifier.ValueText == container);
                if (resolver is null)
                {
                    continue;
                }

                // The filter provider lines, and the locals only they read.
                var filterLines = top.Where(s => s.ToString().Contains("FilterProviders", StringComparison.Ordinal)).ToList();
                foreach (var local in top.OfType<LocalDeclarationStatementSyntax>().Where(l => l != creation && l.Declaration.Variables.Count == 1))
                {
                    var name = local.Declaration.Variables[0].Identifier.ValueText;
                    var readers = top.Where(s => s != local && s.DescendantNodes().OfType<IdentifierNameSyntax>().Any(i => i.Identifier.ValueText == name)).ToList();
                    if (readers.Count > 0 && readers.All(filterLines.Contains))
                    {
                        filterLines.Add(local);
                    }
                }

                var content = globalSource.Content;
                var header = TextSpan.FromBounds(method.Modifiers.Count > 0 ? method.Modifiers[0].SpanStart : method.ReturnType.SpanStart, method.ParameterList.Span.End);
                var dropped = filterLines.Append(creation).Append(resolver).ToHashSet();
                var edits = new List<(TextSpan Span, string Text)>
                {
                    (header, $"internal static void {methodName}(IUnityContainer {container})"),
                    (TextSpan.FromBounds(method.Body.OpenBraceToken.Span.End, method.Body.CloseBraceToken.SpanStart), Body(content, method.Body, dropped)),
                };
                edits.AddRange(globalSource.Root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                    .Where(u => u.Name?.ToString() is "Unity.AspNet.Mvc" or "Unity.Mvc5" or "Unity.Mvc")
                    .Select(u => (WholeLine(content, u), "")));

                var notes = new List<string>();
                return new UnitySetup(statement, method, edits, UnityGlobalFilters(statements, notes), UnityTemplateFiles(notes), notes);
            }

            return null;
        }

        /// <summary>The body's statements but <paramref name="dropped"/>, keeping one blank line where the original had any.</summary>
        private static string Body(string content, BlockSyntax body, HashSet<StatementSyntax> dropped)
        {
            var newline = ConstructorInjection.NewlineOf(content);
            var kept = body.Statements.Where(s => !dropped.Contains(s)).ToList();
            var text = new System.Text.StringBuilder(newline);
            for (var i = 0; i < kept.Count; i++)
            {
                var lineStart = content.LastIndexOf('\n', Math.Max(kept[i].SpanStart - 1, 0)) + 1;
                var blankBefore = kept[i].GetLeadingTrivia().Count(t => t.IsKind(SyntaxKind.EndOfLineTrivia)) > 0
                                  || body.Statements.IndexOf(kept[i]) > 0 && dropped.Contains(body.Statements[body.Statements.IndexOf(kept[i]) - 1])
                                     && body.Statements[body.Statements.IndexOf(kept[i]) - 1].GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
                if (i > 0 && blankBefore)
                {
                    text.Append(newline);
                }

                text.Append(content[lineStart..kept[i].Span.End]).Append(newline);
            }

            var closeLine = content.LastIndexOf('\n', Math.Max(body.CloseBraceToken.SpanStart - 1, 0)) + 1;
            return text.Append(content[closeLine..body.CloseBraceToken.SpanStart]).ToString();
        }

        /// <summary><c>GlobalFilters.Filters.Add((T)DependencyResolver.Current.GetService&lt;T&gt;())</c> for a project filter <c>new T()</c> can make.</summary>
        private List<(StatementSyntax Statement, string Filter, string? Namespace)> UnityGlobalFilters(List<StatementSyntax> statements, List<string> notes)
        {
            var filters = new List<(StatementSyntax Statement, string Filter, string? Namespace)>();
            foreach (var statement in statements)
            {
                if (statement is ExpressionStatementSyntax
                    {
                        Expression: InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add", Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Filters", Expression: var registry } },
                            ArgumentList.Arguments: [{ Expression: var argument }],
                        },
                    }
                    && SimpleName(registry) == "GlobalFilters"
                    && (argument is CastExpressionSyntax cast ? cast.Expression : argument) is InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax { Identifier.ValueText: "GetService", TypeArgumentList.Arguments: [var type] }, Expression: var resolver },
                    }
                    && resolver.ToString() is "DependencyResolver.Current")
                {
                    var name = SimpleName(type);
                    var declared = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()).Where(c => c.Identifier.ValueText == name).ToList();
                    if (declared is [var filter] && !filter.Modifiers.Any(SyntaxKind.AbstractKeyword)
                        && (filter.Members.OfType<ConstructorDeclarationSyntax>().Where(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword)).ToList() is var constructors)
                        && (constructors.Count == 0 || constructors.Any(c => c.ParameterList.Parameters.Count == 0 && c.Modifiers.Any(SyntaxKind.PublicKeyword))))
                    {
                        filters.Add((statement, $"options.Filters.Add(new {type}()); // its [Dependency] properties are set by UnityFilterBuildUp (ADR 0229)",
                            filter.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString()));
                    }
                    else
                    {
                        notes.Add($"{globalSource.Path}: line {Line(statement)}: the global filter {type} is left: Unity built it, and it has no public "
                                  + "parameterless constructor. Add it in Program.cs as options.Filters.Add<T>() and give it its services by hand (ADR 0229).");
                    }
                }
            }

            return filters;
        }

        /// <summary>
        /// Unity.Mvc's template files and a filter provider that only builds attributes up, when nothing else needs them:
        /// the activator WebActivatorEx starts, <c>UnityConfig</c> when its <c>RegisterTypes</c> registers nothing.
        /// </summary>
        private List<string> UnityTemplateFiles(List<string> notes)
        {
            var deleted = new List<string>();
            var activator = sources.FirstOrDefault(s => s.Content.Contains("PreApplicationStartMethod", StringComparison.Ordinal)
                                                        && s.Content.Contains("UnityDependencyResolver", StringComparison.Ordinal));
            var config = sources.FirstOrDefault(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(c => c.Identifier.ValueText == "UnityConfig"));
            if (activator is not null)
            {
                var registerTypes = config?.Root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == "RegisterTypes");
                if (registerTypes is null || registerTypes.Body is { Statements.Count: 0 })
                {
                    deleted.Add(activator.Path);
                    if (config is not null && config != activator
                        && !sources.Any(s => s != activator && s != config && Regex.IsMatch(s.Content, @"\bUnityConfig\b")))
                    {
                        deleted.Add(config.Path);
                    }
                }
                else
                {
                    notes.Add($"{config!.Path}: UnityConfig.RegisterTypes registers types, and {activator.Path} sets it as the resolver before "
                              + "Application_Start replaces it. Neither runs on ASP.NET Core: move the registrations into the setup Program.cs calls (ADR 0229).");
                }
            }

            foreach (var source in sources)
            {
                var providers = source.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .Where(c => c.BaseList?.Types.FirstOrDefault()?.Type is { } b && SimpleName(b) == "FilterAttributeFilterProvider"
                                && c.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(i => i.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "BuildUp" }))
                    .ToList();
                if (providers is [var provider] && source.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Count() == 1)
                {
                    var name = provider.Identifier.ValueText;
                    if (!sources.Any(s => s != source && s != globalSource && !deleted.Contains(s.Path) && Regex.IsMatch(s.Content, $@"\b{name}\b")))
                    {
                        deleted.Add(source.Path);
                    }
                }
            }

            return deleted;
        }

        /// <summary>The filter provider, the project's packages, the template files gone, and the notes.</summary>
        private void UnityFiles()
        {
            var unity = _unity!;
            var folder = project.ProjectFile.Contains('/', StringComparison.Ordinal) ? project.ProjectFile[..(project.ProjectFile.LastIndexOf('/') + 1)] : "";
            var ns = global.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
            if (!project.Files.ContainsKey(folder + FilterBuildUpFile))
            {
                _files[folder + FilterBuildUpFile] = FilterBuildUpText(ns, ConstructorInjection.NewlineOf(globalSource.Content));
            }

            if (UnityPackages(_files.TryGetValue(project.ProjectFile, out var changed) && changed is not null ? changed : project.ProjectText) is { } packages)
            {
                _files[project.ProjectFile] = packages;
            }

            foreach (var path in unity.DeletedFiles)
            {
                _files[path] = null;
            }

            _notes.AddRange(unity.Notes);
            _notes.Add($"{globalSource.Path}: {unity.Method.Identifier.ValueText} now fills the Unity container Program.cs gives the host, after Build() "
                       + "(ADR 0229). Controllers are added as services and filters built up, so [Dependency] properties are set as before; "
                       + "DependencyResolver.Current elsewhere is not translated.");
        }

        /// <summary>The project file with Unity's ASP.NET Core integration and the Unity versions it needs.</summary>
        private string? UnityPackages(string text)
        {
            if (Regex.IsMatch(text, $@"<PackageReference\s+Include=""{Regex.Escape(UnityIntegration)}""", RegexOptions.IgnoreCase))
            {
                return null;
            }

            var hasContainer = Regex.IsMatch(text, @"<PackageReference\s+Include=""Unity\.Container""", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"(<PackageReference\s+Include=""Unity\.Container""\s+Version="")[^""]*("")", $"${{1}}{UnityContainerVersion}$2", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"(<PackageReference\s+Include=""Unity\.Abstractions""\s+Version="")[^""]*("")", $"${{1}}{UnityAbstractionsVersion}$2", RegexOptions.IgnoreCase);

            // The Unity package carries its own copy of the container: with Unity.Container beside it, it goes; alone, it is replaced.
            text = hasContainer
                ? Regex.Replace(text, @"[ \t]*<PackageReference\s+Include=""Unity""\s+Version=""[^""]*""\s*/>\r?\n", "", RegexOptions.IgnoreCase)
                : Regex.Replace(text, @"<PackageReference\s+Include=""Unity""\s+Version=""[^""]*""", $"<PackageReference Include=\"Unity.Container\" Version=\"{UnityContainerVersion}\"", RegexOptions.IgnoreCase);
            return ProjectFilePackages.WithPackage(text, UnityIntegration, UnityIntegrationVersion);
        }

        /// <summary>The filter provider <c>Program.cs</c> registers, in the global class's namespace.</summary>
        private static string FilterBuildUpText(string? ns, string newline)
        {
            var body = """
                /// <summary>
                /// Sets the [Dependency] properties of filter attributes and global filters from Unity, as Unity.Mvc's filter
                /// provider did, on a copy for each request: the attribute instance is shared, and its services are not (ADR 0229).
                /// </summary>
                internal sealed class UnityFilterBuildUp : IFilterProvider
                {
                    private readonly IUnityContainer container;

                    public UnityFilterBuildUp(IUnityContainer container)
                    {
                        this.container = container;
                    }

                    private static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

                    private static readonly ConcurrentDictionary<Type, bool> Injected = new();

                    public int Order => 0;

                    public void OnProvidersExecuting(FilterProviderContext context)
                    {
                        foreach (var item in context.Results)
                        {
                            if (item.Filter is { } filter && Injected.GetOrAdd(filter.GetType(), HasDependencies))
                            {
                                var copy = Clone.Invoke(filter, null)!;
                                container.BuildUp(copy.GetType(), copy);
                                item.Filter = (IFilterMetadata)copy;
                                item.IsReusable = false;
                            }
                        }
                    }

                    public void OnProvidersExecuted(FilterProviderContext context)
                    {
                    }

                    private static bool HasDependencies(Type type) =>
                        type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                            .Any(p => p.IsDefined(typeof(DependencyAttribute), inherit: true));
                }
                """;
            var usings = "using System;\nusing System.Collections.Concurrent;\nusing System.Linq;\nusing System.Reflection;\nusing Microsoft.AspNetCore.Mvc.Filters;\nusing Unity;\n\n";
            var text = ns is null
                ? usings + body + "\n"
                : usings + $"namespace {ns}\n{{\n" + string.Join("\n", body.Split('\n').Select(l => l.Length == 0 ? l : "    " + l)) + "\n}\n";
            return text.Replace("\n", newline, StringComparison.Ordinal);
        }
    }
}
