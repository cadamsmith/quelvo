using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

/// <summary>
/// An Autofac container set up in <c>Global.asax.cs</c>, kept on ASP.NET Core through Autofac.Extensions.DependencyInjection
/// (ADR 0079): the registrations, and the startup code that resolved from the container once it was built.
/// </summary>
internal sealed class ContainerSetup
{
    /// <summary>The <c>Application_Start</c> statements this moves: the container call and the calls of <see cref="AfterBuild"/>.</summary>
    public List<StatementSyntax> StartStatements { get; } = [];

    /// <summary>The <c>Global.asax.cs</c> members this moves: the container method, the methods run after it, the field.</summary>
    public List<MemberDeclarationSyntax> Members { get; } = [];

    public required string Method { get; init; }

    /// <summary>The file the container method is in: <c>Global.asax.cs</c>, or a static class's file such as <c>App_Start/AutofacConfig.cs</c>.</summary>
    public required string SourcePath { get; init; }

    /// <summary>
    /// The static class the container method is in when it is not the global class (ADR 0083), with its file: the
    /// method is removed from it, and the file is deleted when nothing else is left in it.
    /// </summary>
    public (ClassDeclarationSyntax Class, string Path, string Content, SyntaxNode Root)? External { get; init; }

    /// <summary>MVC 5 provider registrations dropped because nothing in the project uses them, as code, for a note.</summary>
    public List<string> DroppedProviders { get; } = [];

    public required string Parameter { get; init; }

    /// <summary>The registrations, as the body of <c>ConfigureContainer</c>, unindented. Empty when only controllers were registered.</summary>
    public required string Registrations { get; init; }

    /// <summary>The field the container was kept in, bound again after <c>Build()</c>; null when none is read.</summary>
    public string? Field { get; init; }

    /// <summary>Each method that resolved from the container, by name, with its body unindented.</summary>
    public List<(string Method, string Body)> AfterBuild { get; } = [];

    public SortedSet<string> Usings { get; } = new(StringComparer.Ordinal);
}

public sealed partial class GlobalAsaxProgramCodemod
{
    private const string AutofacCore = "Autofac.Extensions.DependencyInjection";

    /// <summary>Autofac's MVC 5 and Web API 2 features with no ASP.NET Core counterpart: the container method is left.</summary>
    private static readonly HashSet<string> MvcOnlyRegistrations = new(StringComparer.Ordinal)
    {
        "RegisterFilterProvider", "RegisterWebApiFilterProvider", "RegisterModelBinders", "RegisterModelBinderProvider",
        "RegisterWebApiModelBinders", "RegisterWebApiModelBinderProvider", "RegisterSource",
    };

    /// <summary>Calls that may follow <c>RegisterControllers</c>: ASP.NET Core creates controllers per request either way.</summary>
    private static readonly HashSet<string> ControllerLifetimes = new(StringComparer.Ordinal)
    {
        "InstancePerRequest", "InstancePerApiRequest", "InstancePerLifetimeScope", "InstancePerDependency",
    };

    private sealed partial class Translation
    {
        /// <summary>
        /// The Autofac container <c>Application_Start</c> builds, as <see cref="ContainerSetup"/>, or null when there is none
        /// or it cannot be moved (then with a note naming what stopped it, and nothing about it changes).
        /// </summary>
        private ContainerSetup? Container(List<StatementSyntax> statements)
        {
            for (var i = 0; i < statements.Count; i++)
            {
                if (ContainerCall(statements[i]) is not var (method, field, external))
                {
                    continue;
                }

                var problems = new List<string>();
                var setup = ContainerMethod(method, field, external, statements[i], statements.Skip(i + 1).ToList(), problems);
                if (setup is null || problems.Count > 0)
                {
                    _notes.Add($"{external?.Path ?? globalSource.Path}: {method.Identifier.ValueText} is left, because the codemod cannot move the Autofac "
                               + "container to Program.cs: " + string.Join("; ", problems) + ". Keep it through "
                               + $"{AutofacCore} by hand (see the di-container-to-builtin recipe).");
                    return null;
                }

                return setup;
            }

            return InlineContainer(statements);
        }

        /// <summary>
        /// A container <c>Application_Start</c> builds in its own body (ADR 0119): from <c>var b = new ContainerBuilder();</c>
        /// through the last statement that names <c>b</c> or what was built from it, read as if they were a container method.
        /// Every statement in between must be one of them. Null when there is no such local, or with a note when it cannot move.
        /// </summary>
        private ContainerSetup? InlineContainer(List<StatementSyntax> statements)
        {
            var first = statements.FindIndex(s => s is LocalDeclarationStatementSyntax
            {
                Declaration.Variables: [{ Initializer.Value: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 } creation }],
            } && SimpleName(creation.Type) == "ContainerBuilder");
            if (first < 0 || statements[first].FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } start)
            {
                return null;
            }

            var names = new HashSet<string>(StringComparer.Ordinal)
            {
                ((LocalDeclarationStatementSyntax)statements[first]).Declaration.Variables[0].Identifier.ValueText,
            };
            var last = first;
            var problems = new List<string>();
            for (var i = first + 1; i < statements.Count; i++)
            {
                if (!names.Any(n => Mentions(statements[i], n)))
                {
                    continue;
                }

                // A local set from the builder or the container is part of the setup too: the container, a resolver.
                if (statements[i] is LocalDeclarationStatementSyntax declaration)
                {
                    names.UnionWith(declaration.Declaration.Variables.Select(v => v.Identifier.ValueText));
                }

                for (var j = last + 1; j < i; j++)
                {
                    problems.Add($"line {Line(statements[j])} `{statements[j].ToString().Split('\n')[0].Trim()}` (it runs between the container's statements)");
                }

                last = i;
            }

            var block = statements.GetRange(first, last - first + 1);
            var setup = problems.Count == 0 ? ContainerMethod(start, null, null, null, [], problems, block) : null;
            if (setup is null || problems.Count > 0)
            {
                _notes.Add($"{globalSource.Path}: the Autofac container Application_Start builds is left, because the codemod cannot move it to "
                           + "Program.cs: " + string.Join("; ", problems) + $". Keep it through {AutofacCore} by hand (see the di-container-to-builtin recipe).");
                return null;
            }

            return setup;
        }

        /// <summary>
        /// <c>M();</c> or <c>field = M();</c> calling a parameterless method of the global class that builds a container, or
        /// <c>Type.M();</c> calling one of a static class that only <c>Application_Start</c> calls (ADR 0083).
        /// </summary>
        private (MethodDeclarationSyntax Method, string? Field, Source? External)? ContainerCall(StatementSyntax statement)
        {
            if (statement is ExpressionStatementSyntax
                {
                    Expression: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: var typeName }, Name: IdentifierNameSyntax { Identifier.ValueText: var methodName } },
                        ArgumentList.Arguments.Count: 0,
                    },
                })
            {
                return StaticContainerMethod(typeName, methodName) is var (staticMethod, source) ? (staticMethod, null, source) : null;
            }

            var (invocation, field) = statement switch
            {
                ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call } => (call, null),
                ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { RawKind: (int)SyntaxKind.SimpleAssignmentExpression, Left: var left, Right: InvocationExpressionSyntax call } }
                    => (call, left switch
                    {
                        IdentifierNameSyntax target => target.Identifier.ValueText,
                        MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax, Name: var member } => member.Identifier.ValueText,
                        _ => "",
                    }),
                _ => ((InvocationExpressionSyntax?)null, (string?)null),
            };
            if (invocation is not { Expression: IdentifierNameSyntax { Identifier.ValueText: var name }, ArgumentList.Arguments.Count: 0 })
            {
                return null;
            }

            var method = OwnMethod(name);
            return method is not null && BuildsContainer(method) ? (method, field, null) : null;
        }

        private static bool BuildsContainer(MethodDeclarationSyntax method) =>
            method.DescendantNodes().OfType<ObjectCreationExpressionSyntax>().Any(c => SimpleName(c.Type) == "ContainerBuilder");

        /// <summary>
        /// <c>Type.Method</c> when <c>Type</c> is one static class in the project, <c>Method</c> its only method of that name,
        /// parameterless and building a container, and nothing but this one call in the project calls it.
        /// </summary>
        private (MethodDeclarationSyntax Method, Source Source)? StaticContainerMethod(string typeName, string methodName)
        {
            var types = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .Where(c => c.Identifier.ValueText == typeName).Select(c => (Class: c, Source: s)))
                .ToList();
            if (types is not [var (type, source)] || !type.Modifiers.Any(SyntaxKind.StaticKeyword) || type.Modifiers.Any(SyntaxKind.PartialKeyword)
                || type.Parent is not BaseNamespaceDeclarationSyntax and not CompilationUnitSyntax || source == globalSource)
            {
                return null;
            }

            var methods = type.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == methodName).ToList();
            if (methods is not [{ ParameterList.Parameters.Count: 0, TypeParameterList: null } method] || !BuildsContainer(method))
            {
                return null;
            }

            var calls = sources.Sum(s => s.Root.DescendantNodes().OfType<IdentifierNameSyntax>().Count(n => n.Identifier.ValueText == methodName
                && n.Parent is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: var on } } && on == typeName));
            return calls == 1 ? (method, source) : null;
        }

        private MethodDeclarationSyntax? OwnMethod(string name)
        {
            var methods = global.Members.OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.ValueText == name).ToList();
            return methods is [{ ParameterList.Parameters.Count: 0, TypeParameterList: null } only] ? only : null;
        }

        private ContainerSetup? ContainerMethod(
            MethodDeclarationSyntax method, string? field, Source? external, StatementSyntax? call, List<StatementSyntax> later, List<string> problems,
            List<StatementSyntax>? inline = null)
        {
            var owner = (ClassDeclarationSyntax)method.Parent!;
            if (!project.ProjectText.Contains(AutofacCore, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"the project has no {AutofacCore} package");
            }

            if (field == "")
            {
                problems.Add("the container is stored somewhere other than a field of " + global.Identifier.ValueText);
            }

            var fieldDeclaration = field is null ? null : global.Members.OfType<FieldDeclarationSyntax>()
                .FirstOrDefault(f => f.Declaration.Variables.Any(v => v.Identifier.ValueText == field));
            if (field is not null && field != "" && fieldDeclaration is not { Declaration.Variables.Count: 1 })
            {
                problems.Add($"{field} is not a field declared on its own");
            }

            if (method.Body is null)
            {
                problems.Add("an expression-bodied method");
                return null;
            }

            var body = inline ?? method.Body.Statements.ToList();
            var builderName = body.OfType<LocalDeclarationStatementSyntax>()
                .Select(d => d.Declaration.Variables is [{ Initializer.Value: ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 0 } creation } variable]
                                 && SimpleName(creation.Type) == "ContainerBuilder" ? variable.Identifier.ValueText : null)
                .FirstOrDefault(n => n is not null);
            if (builderName is null)
            {
                problems.Add("no `var builder = new ContainerBuilder();` of its own");
                return null;
            }

            var parameter = builderName is "builder" or "app" ? "containerBuilder" : builderName;
            var setupDropped = new List<string>();
            string? containerName = null;
            var resolvers = new HashSet<string>(StringComparer.Ordinal);
            var kept = new List<StatementSyntax>();
            var dropped = new List<StatementSyntax>();
            foreach (var statement in body)
            {
                var line = $"line {Line(statement)} `{statement.ToString().Split('\n')[0].Trim()}`";
                switch (statement)
                {
                    case LocalDeclarationStatementSyntax { Declaration.Variables: [{ Identifier.ValueText: var local }] } when local == builderName:
                        dropped.Add(statement);
                        continue;
                    case LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: InvocationExpressionSyntax build } variable] }
                        when IsBuild(build, builderName):
                        containerName = variable.Identifier.ValueText;
                        dropped.Add(statement);
                        continue;
                    case ReturnStatementSyntax { Expression: var returned }:
                        if (returned is IdentifierNameSyntax { Identifier.ValueText: var r } && r == containerName
                            || returned is InvocationExpressionSyntax b && IsBuild(b, builderName))
                        {
                            dropped.Add(statement);
                        }
                        else
                        {
                            problems.Add(line);
                        }

                        continue;
                }

                if (Resolver(statement, containerName, builderName, resolvers))
                {
                    dropped.Add(statement);
                    continue;
                }

                if (Mentions(statement, containerName) || resolvers.Any(r => Mentions(statement, r)))
                {
                    problems.Add(line + " (it uses the built container)");
                    continue;
                }

                if (BuilderCall(statement, builderName) is { } registration)
                {
                    if (registration.Method is "RegisterControllers" or "RegisterApiControllers")
                    {
                        if (registration.Chained.All(ControllerLifetimes.Contains))
                        {
                            dropped.Add(statement);
                        }
                        else
                        {
                            problems.Add(line + " (ASP.NET Core creates controllers, not Autofac)");
                        }

                        continue;
                    }

                    if (UnusedProvider(registration.Method, statement, builderName) is { } why)
                    {
                        dropped.Add(statement);
                        setupDropped.Add($"{registration.Method}() ({why})");
                        continue;
                    }

                    if (MvcOnlyRegistrations.Contains(registration.Method)
                        || statement.DescendantNodes().OfType<SimpleNameSyntax>().Any(n => n.Identifier.ValueText == "AutofacWebTypesModule"))
                    {
                        problems.Add(line + " (an MVC 5 or Web API 2 integration with no ASP.NET Core counterpart)");
                        continue;
                    }
                }

                kept.Add(statement);
            }

            // Locals only the dropped statements read, such as the assembly passed to RegisterControllers.
            kept.RemoveAll(s => s is LocalDeclarationStatementSyntax declaration
                               && declaration.Declaration.Variables.All(v => !kept.Any(k => k != s && Mentions(k, v.Identifier.ValueText)))
                               && declaration.Declaration.Variables.Any(v => dropped.Any(d => Mentions(d, v.Identifier.ValueText))));

            foreach (var statement in kept)
            {
                MovableCode(statement, [], problems, owner: owner);
                foreach (var tagged in statement.DescendantNodes().OfType<InvocationExpressionSyntax>()
                             .Where(c => IsInstancePerRequest(c) && c.ArgumentList.Arguments.Count > 0))
                {
                    problems.Add($"line {Line(tagged)} `{tagged}` (a tagged request scope, which ASP.NET Core does not create)");
                }
            }

            var setup = new ContainerSetup
            {
                Method = method.Identifier.ValueText,
                SourcePath = external?.Path ?? globalSource.Path,
                External = external is null ? null : (owner, external.Path, external.Content, external.Root),
                Parameter = parameter,
                Registrations = Moved(kept, builderName, parameter),
                Field = field,
            };
            setup.DroppedProviders.AddRange(setupDropped);
            if (inline is not null)
            {
                setup.StartStatements.AddRange(inline);
            }
            else
            {
                if (external is null)
                {
                    setup.Members.Add(method);
                }

                setup.StartStatements.Add(call!);
            }

            // The startup code that resolved from the container: run once it is built, after Build() in Program.cs.
            if (field is not null && fieldDeclaration is not null)
            {
                foreach (var statement in later)
                {
                    if (statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: var name }, ArgumentList.Arguments.Count: 0 } }
                        && OwnMethod(name) is { } next && next != method && Mentions(next, field))
                    {
                        AfterBuildMethod(next, field, problems, setup);
                        setup.StartStatements.Add(statement);
                        setup.Members.Add(next);
                    }
                }

                var start = call!.FirstAncestorOrSelf<MethodDeclarationSyntax>();
                var elsewhere = global.Members.Except(setup.Members)
                    .Where(m => m != fieldDeclaration && (m == start
                        ? start.Body!.Statements.Except(setup.StartStatements).Any(s => Mentions(s, field))
                        : Mentions(m, field)))
                    .ToList();
                if (elsewhere.Count > 0)
                {
                    problems.Add($"{field} is also read by {string.Join(", ", elsewhere.Select(Describe))}");
                }

                setup.Members.Add(fieldDeclaration);
            }

            if (problems.Count > 0)
            {
                return setup;
            }

            var file = (CompilationUnitSyntax)(external?.Root ?? globalSource.Root);
            foreach (var directive in file.Usings.Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None)))
            {
                var name = directive.Name?.ToString() ?? "";
                if (!name.StartsWith("System.Web", StringComparison.Ordinal) && !name.StartsWith("Autofac.Integration", StringComparison.Ordinal)
                    && name is not "System.Configuration" and not "Microsoft.Owin" && !name.StartsWith("Microsoft.Owin.", StringComparison.Ordinal))
                {
                    setup.Usings.Add(name);
                }
            }

            setup.Usings.UnionWith(["Autofac", AutofacCore]);
            foreach (var ns in new[] { global, owner }.Select(c => c.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()).OfType<BaseNamespaceDeclarationSyntax>())
            {
                setup.Usings.Add(ns.Name.ToString());
            }

            return setup;
        }

        private void AfterBuildMethod(MethodDeclarationSyntax method, string field, List<string> problems, ContainerSetup setup)
        {
            var name = method.Identifier.ValueText;
            if (method.Body is null || method.ReturnType.ToString() != "void" || method.Modifiers.Any(SyntaxKind.AsyncKeyword))
            {
                problems.Add($"{name} resolves from the container but is not a plain void method");
                return;
            }

            foreach (var use in method.Body.DescendantNodes().OfType<IdentifierNameSyntax>().Where(n => n.Identifier.ValueText == field && !IsMemberName(n)))
            {
                if (use.Parent is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var member } || !member.StartsWith("Resolve", StringComparison.Ordinal))
                {
                    problems.Add($"{name}: line {Line(use)} uses {field} for more than resolving a service");
                }
            }

            var statements = method.Body.Statements.ToList();
            foreach (var statement in statements)
            {
                MovableCode(statement, [field], problems, name + ": ");
            }

            setup.AfterBuild.Add((name, Moved(statements, null, null)));
        }

        /// <summary>
        /// Checks that a statement can run in Program.cs: no <c>this</c>, no other member of the global class, no local named
        /// <c>builder</c> or <c>app</c> (Program.cs's own), and no <c>ConfigurationManager</c> beyond the reads it rewrites.
        /// </summary>
        private void MovableCode(StatementSyntax statement, HashSet<string> allowed, List<string> problems, string prefix = "", ClassDeclarationSyntax? owner = null)
        {
            var line = $"{prefix}line {Line(statement)} `{statement.ToString().Split('\n')[0].Trim()}`";
            var members = global.Members.Concat(owner?.Members ?? []).SelectMany(MemberNames).ToHashSet(StringComparer.Ordinal);
            if (statement.DescendantNodesAndSelf().Any(n => n is ThisExpressionSyntax or BaseExpressionSyntax))
            {
                problems.Add(line + " (it uses this)");
            }
            else if (statement.DescendantNodes().OfType<IdentifierNameSyntax>()
                         .FirstOrDefault(n => !IsMemberName(n) && members.Contains(n.Identifier.ValueText) && !allowed.Contains(n.Identifier.ValueText)) is { } member)
            {
                problems.Add(line + $" (it uses {member.Identifier.ValueText}, which stays in {(owner?.Members.SelectMany(MemberNames).Contains(member.Identifier.ValueText) == true ? owner : global).Identifier.ValueText})");
            }
            else if (statement.DescendantNodesAndSelf().OfType<VariableDeclaratorSyntax>().Any(v => v.Identifier.ValueText is "builder" or "app")
                     || statement.DescendantNodes().OfType<ParameterSyntax>().Any(p => p.Identifier.ValueText is "builder" or "app"))
            {
                problems.Add(line + " (it declares builder or app, which Program.cs uses)");
            }
            else if (statement.DescendantNodes().Where(n => ConfigurationInjectionCodemod.Read(n) is not null).ToList() is var reads
                     && statement.DescendantNodes().OfType<IdentifierNameSyntax>()
                         .Any(n => n.Identifier.ValueText is "ConfigurationManager" or "WebConfigurationManager" && !reads.Any(r => r.Span.Contains(n.Span))))
            {
                problems.Add(line + " (a ConfigurationManager read other than a literal key)");
            }
        }

        private static IEnumerable<string> MemberNames(MemberDeclarationSyntax member) => member switch
        {
            MethodDeclarationSyntax m => [m.Identifier.ValueText],
            FieldDeclarationSyntax f => f.Declaration.Variables.Select(v => v.Identifier.ValueText),
            PropertyDeclarationSyntax p => [p.Identifier.ValueText],
            EventFieldDeclarationSyntax e => e.Declaration.Variables.Select(v => v.Identifier.ValueText),
            _ => [],
        };

        /// <summary>
        /// The statements as Program.cs code, unindented: the container builder renamed to the lambda parameter, and
        /// <c>ConfigurationManager</c> reads made <c>builder.Configuration</c> reads (appsettings.json keeps the keys at the root).
        /// </summary>
        private static string Moved(List<StatementSyntax> statements, string? builderName, string? parameter)
        {
            var text = new StringBuilder();
            foreach (var statement in statements)
            {
                var rewritten = statement.ReplaceNodes(
                    statement.DescendantNodes().Where(n => ConfigurationInjectionCodemod.Read(n) is not null
                                                           || (builderName is not null && n is IdentifierNameSyntax id && id.Identifier.ValueText == builderName && !IsMemberName(id))
                                                           || (n is IdentifierNameSyntax { Parent: MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax request } } && IsInstancePerRequest(request)
                                                               && request.ArgumentList.Arguments.Count == 0 && ((MemberAccessExpressionSyntax)n.Parent).Name == n)),
                    (original, _) =>
                    {
                        // Each ASP.NET Core request has its own lifetime scope, untagged: InstancePerRequest() throws there (ADR 0083).
                        var replacement = original is IdentifierNameSyntax { Identifier.ValueText: "InstancePerRequest" or "InstancePerApiRequest" } && original.Parent is MemberAccessExpressionSyntax
                            ? "InstancePerLifetimeScope"
                            : ConfigurationInjectionCodemod.Read(original) is { } read
                            ? read.Replacement("builder.Configuration")
                            : parameter!;
                        return (original is IdentifierNameSyntax && replacement == "InstancePerLifetimeScope"
                            ? SyntaxFactory.IdentifierName(replacement)
                            : SyntaxFactory.ParseExpression(replacement)).WithTriviaFrom(original);
                    });
                text.Append(rewritten.ToFullString());
            }

            var lines = text.ToString().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
            {
                lines.RemoveAt(0);
            }

            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.RemoveAt(lines.Count - 1);
            }

            var indent = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
            return string.Join("\n", lines.Select(l => string.IsNullOrWhiteSpace(l) ? "" : l[indent..].TrimEnd()));
        }

        private static bool IsInstancePerRequest(InvocationExpressionSyntax call) =>
            call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "InstancePerRequest" or "InstancePerApiRequest" };

        /// <summary>
        /// Why an MVC 5 provider registration does nothing in this project, so it can be dropped (ADR 0083); null when it may
        /// do something. Model binders: none in the project. The filter provider: no filters registered through Autofac and
        /// no filter attribute with a service-typed property to inject.
        /// </summary>
        private string? UnusedProvider(string method, StatementSyntax statement, string builderName)
        {
            var roots = sources.Select(s => s.Root)
                .Concat(project.References.SelectMany(r => r.Files.Where(f => IsSource(f.Key)).Select(f => CSharpSyntaxTree.ParseText(f.Value).GetRoot())))
                .ToList();
            bool Calls(Func<string, bool> name) => roots.Any(r => r.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Any(c => c.Expression is MemberAccessExpressionSyntax access && name(access.Name.Identifier.ValueText)));
            var binders = roots.Any(r => r.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Any(t =>
                t.BaseList?.Types.Any(b => SimpleName(b.Type) is "IModelBinder" or "DefaultModelBinder") == true
                || t.AttributeLists.SelectMany(l => l.Attributes).Any(a => SimpleName(a.Name) is "ModelBinderType" or "ModelBinderTypeAttribute")));
            switch (method)
            {
                case "RegisterModelBinders":
                    var own = BuilderCall(statement, builderName) is { Chained.Count: 0 }
                              && statement.DescendantNodes().OfType<InvocationExpressionSyntax>().First().ArgumentList.Arguments is [var assembly]
                              && assembly.Expression switch
                              {
                                  MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Assembly", Expression: TypeOfExpressionSyntax of }
                                      => SimpleName(of.Type) == global.Identifier.ValueText,
                                  InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetExecutingAssembly" }, ArgumentList.Arguments.Count: 0 } => true,
                                  _ => false,
                              };
                    return own && !binders ? "the project has no model binders" : null;
                case "RegisterModelBinderProvider":
                    return BuilderCall(statement, builderName) is { Chained.Count: 0 } && !binders && !Calls(n => n == "AsModelBinderForTypes")
                        ? "the project has no model binders" : null;
                case "RegisterFilterProvider":
                    var registered = roots.SelectMany(r => r.DescendantNodes().OfType<GenericNameSyntax>())
                        .Where(g => g.Identifier.ValueText is "RegisterType" or "As" && g.TypeArgumentList.Arguments.Count == 1)
                        .Select(g => SimpleName(g.TypeArgumentList.Arguments[0]))
                        .ToHashSet(StringComparer.Ordinal);
                    var injected = roots.SelectMany(r => r.DescendantNodes().OfType<ClassDeclarationSyntax>())
                        .Where(c => c.BaseList?.Types.Any(b => SimpleName(b.Type).EndsWith("Attribute", StringComparison.Ordinal)) == true)
                        .SelectMany(c => c.Members.OfType<PropertyDeclarationSyntax>())
                        .Any(p => p.Modifiers.Any(SyntaxKind.PublicKeyword) && p.AccessorList?.Accessors.Any(a => a.IsKind(SyntaxKind.SetAccessorDeclaration)) == true
                                  && (registered.Contains(SimpleName(p.Type)) || SimpleName(p.Type) is [ 'I', var second, .. ] && char.IsUpper(second)));
                    return BuilderCall(statement, builderName) is { Chained.Count: 0 }
                           && !Calls(n => n.StartsWith("As", StringComparison.Ordinal) && n.Contains("Filter", StringComparison.Ordinal)) && !injected
                        ? "no filter is registered with Autofac or has a service property to inject" : null;
                default:
                    return null;
            }
        }

        private static bool IsBuild(InvocationExpressionSyntax call, string builderName) =>
            call is { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build", Expression: IdentifierNameSyntax target }, ArgumentList.Arguments.Count: 0 }
            && target.Identifier.ValueText == builderName;

        /// <summary>
        /// Hands the container to MVC 5 or Web API 2, which ASP.NET Core does itself: <c>DependencyResolver.SetResolver(new
        /// AutofacDependencyResolver(c))</c> (or <c>builder.Build()</c> for <c>c</c>), <c>var r = new AutofacWebApiDependencyResolver(c)</c>, and
        /// <c>X.Configuration.DependencyResolver = r</c>.
        /// </summary>
        private static bool Resolver(StatementSyntax statement, string? container, string builderName, HashSet<string> resolvers)
        {
            bool IsNewResolver(ExpressionSyntax? e) =>
                e is ObjectCreationExpressionSyntax { ArgumentList.Arguments: [{ Expression: var arg }] } creation
                && SimpleName(creation.Type) is "AutofacDependencyResolver" or "AutofacWebApiDependencyResolver"
                && (arg is IdentifierNameSyntax name && name.Identifier.ValueText == container
                    || arg is InvocationExpressionSyntax build && IsBuild(build, builderName));

            switch (statement)
            {
                case ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SetResolver", Expression: var on }, ArgumentList.Arguments: [var argument] } }
                    when SimpleName(on) == "DependencyResolver" && IsNewResolver(argument.Expression):
                    return true;
                case LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: var value } variable] } when IsNewResolver(value):
                    resolvers.Add(variable.Identifier.ValueText);
                    return true;
                case ExpressionStatementSyntax { Expression: AssignmentExpressionSyntax { Left: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DependencyResolver", Expression: var target }, Right: var right } }
                    when SimpleName(target) == "Configuration"
                         && (IsNewResolver(right) || right is IdentifierNameSyntax r && resolvers.Contains(r.Identifier.ValueText)):
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>A statement that is one call chain on the container builder: the first method, and the ones chained after it.</summary>
        private static (string Method, List<string> Chained)? BuilderCall(StatementSyntax statement, string builderName)
        {
            if (statement is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax call })
            {
                return null;
            }

            var names = new List<string>();
            ExpressionSyntax current = call;
            while (current is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access })
            {
                names.Insert(0, access.Name.Identifier.ValueText);
                current = access.Expression;
            }

            return current is IdentifierNameSyntax root && root.Identifier.ValueText == builderName && names.Count > 0
                ? (names[0], names.Skip(1).ToList())
                : null;
        }

        private static bool Mentions(SyntaxNode node, string? name) =>
            name is not null && node.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Any(n => n.Identifier.ValueText == name && !IsMemberName(n));

        /// <summary>The <c>X</c> in <c>a.X</c>: a member of something else, not a local or a member of this class.</summary>
        private static bool IsMemberName(IdentifierNameSyntax name) =>
            name.Parent is MemberAccessExpressionSyntax access && access.Name == name && access.Expression is not ThisExpressionSyntax
            || name.Parent is MemberBindingExpressionSyntax
            || name.Parent is NameColonSyntax or NameEqualsSyntax;

        /// <summary>Program.cs lines that set up the container, before <c>builder.Build()</c>.</summary>
        private static string ContainerRegistration(ContainerSetup setup, string globalPath)
        {
            var text = new StringBuilder();
            text.AppendLine($"// Was {setup.Method}() in {setup.SourcePath}: Autofac stays, through its ASP.NET Core integration (ADR 0079).");
            text.AppendLine("builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());");
            if (setup.Registrations.Length > 0)
            {
                text.AppendLine($"builder.Host.ConfigureContainer<ContainerBuilder>({setup.Parameter} =>");
                text.AppendLine("{");
                text.AppendLine(Indented(setup.Registrations));
                text.AppendLine("});");
            }

            return text.ToString();
        }

        /// <summary>Program.cs lines that run the startup code that needed the container, right after <c>builder.Build()</c>.</summary>
        private static string AfterBuildCode(ContainerSetup setup, string globalPath)
        {
            if (setup.AfterBuild.Count == 0)
            {
                return "";
            }

            var text = new StringBuilder();
            text.AppendLine($"// Was the {setup.Field} field, holding the container Application_Start built: its root scope resolves the same services.");
            text.AppendLine($"var {setup.Field} = app.Services.GetAutofacRoot();");
            foreach (var (method, body) in setup.AfterBuild)
            {
                text.AppendLine();
                text.AppendLine($"// Was {method}() in {globalPath}, run by Application_Start.");
                text.AppendLine("{");
                text.AppendLine(Indented(body));
                text.AppendLine("}");
            }

            return text.ToString();
        }

        private static string Indented(string code) =>
            string.Join("\n", code.Split('\n').Select(l => l.Length == 0 ? "" : "    " + l));

        /// <summary>
        /// A container method moved out of a static class (ADR 0083): the file is deleted when the class was its only type
        /// and the method its only member; otherwise only the method goes.
        /// </summary>
        private void ExternalContainer(ContainerSetup setup)
        {
            if (setup.External is not var (type, path, content, root))
            {
                return;
            }

            var method = type.Members.OfType<MethodDeclarationSyntax>().First(m => m.Identifier.ValueText == setup.Method);
            if (type.Members.Count == 1 && root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Count() == 1)
            {
                _files[path] = null;
                return;
            }

            var span = MemberSpan(content, method);
            _files[path] = WithoutDeadUsings(content.Remove(span.Start, span.Length));
        }

        /// <summary>Notes for a moved container: <c>InstancePerRequest</c> left anywhere in the project throws on ASP.NET Core.</summary>
        private void ContainerNotes(ContainerSetup setup)
        {
            if (setup.DroppedProviders.Count > 0)
            {
                _notes.Add($"{setup.SourcePath}: dropped {string.Join(", ", setup.DroppedProviders)}: MVC 5 integrations with nothing to do "
                           + "in this project. A model binder or an injected filter added later needs ASP.NET Core's own (ADR 0083).");
            }

            var movedMethod = setup.External?.Class.Members.OfType<MethodDeclarationSyntax>().First(m => m.Identifier.ValueText == setup.Method);
            foreach (var source in sources)
            {
                foreach (var call in source.Root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                             .Where(c => c.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "InstancePerRequest" or "InstancePerApiRequest" })
                             .Where(c => source.Path != globalSource.Path || !setup.Members.Concat<SyntaxNode>(setup.StartStatements).Any(m => m.Span.Contains(c.Span)))
                             .Where(c => movedMethod is null || source.Path != setup.SourcePath || !movedMethod.Span.Contains(c.Span)))
                {
                    _notes.Add($"{source.Path}: line {Line(call)}: InstancePerRequest() throws on ASP.NET Core (no scope is tagged "
                               + "AutofacWebRequest there). Use InstancePerLifetimeScope(): each request has its own lifetime scope.");
                }
            }
        }

        /// <summary>
        /// A member with its comments and line break; with the blank line after it too when there is none before it (it
        /// came right after the class's brace or another member), so the spacing around it stays as it was.
        /// </summary>
        private static Microsoft.CodeAnalysis.Text.TextSpan MemberSpan(string content, MemberDeclarationSyntax member)
        {
            // Directives before the member's comments stay (ADR 0163).
            var span = MemberTrivia.WithoutDirectives(member);
            if (span != member.FullSpan || member.GetLeadingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia)))
            {
                return span;
            }

            var end = span.End;
            while (end < content.Length && content[end] is ' ' or '\t' or '\r')
            {
                end++;
            }

            return end < content.Length && content[end] == '\n'
                ? Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(span.Start, end + 1)
                : span;
        }

        /// <summary>Drops the usings of namespaces gone on .NET 10 that nothing in the file needs any more.</summary>
        private static string WithoutDeadUsings(string content) => GoneNamespaceUsingsCodemod.WithoutDeadUsings(content);
    }
}
