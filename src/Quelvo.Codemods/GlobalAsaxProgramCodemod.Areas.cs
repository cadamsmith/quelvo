using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Quelvo.Codemods;

public sealed partial class GlobalAsaxProgramCodemod
{
    /// <summary>
    /// What <c>AreaRegistration.RegisterAllAreas()</c> set up, as ASP.NET Core needs it (ADR 0086): area routes for
    /// Program.cs, the registration files to delete, and the controllers that get <c>[Area]</c>.
    /// </summary>
    private sealed class AreaSetup
    {
        public List<string> Routes { get; } = [];

        public List<string> Problems { get; } = [];

        /// <summary>Registration files that hold only the registration class.</summary>
        public List<string> Deleted { get; } = [];

        /// <summary>Registration classes in a file that holds more: kept with a note.</summary>
        public List<(string Path, string Class)> Kept { get; } = [];

        /// <summary>Per controller file, where to insert <c>[Area("X")]</c> and for which area.</summary>
        public Dictionary<string, List<(int Position, string Area)>> Controllers { get; } = new(StringComparer.Ordinal);
    }

    private sealed partial class Translation
    {
        /// <summary>
        /// Every <c>AreaRegistration</c> in the project, sorted by path, translated. A registration translates when its
        /// <c>AreaName</c> returns a literal and <c>RegisterArea</c> only calls <c>context.MapRoute</c> with literal arguments
        /// and no <c>namespaces</c>; otherwise <see cref="AreaSetup.Problems"/> says why, and nothing is changed.
        /// </summary>
        private AreaSetup Areas()
        {
            var setup = new AreaSetup();
            var claimed = new HashSet<ClassDeclarationSyntax>();
            var registrations = sources
                .SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                    .Where(c => c.BaseList?.Types.FirstOrDefault()?.Type is { } b && SimpleName(b) == "AreaRegistration")
                    .Select(c => (Source: s, Class: c)))
                .ToList();

            foreach (var (source, type) in registrations)
            {
                var where = $"{source.Path}: {type.Identifier.ValueText}";
                var area = AreaName(type);
                var register = type.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(m => m.Identifier.ValueText == "RegisterArea");
                var ns = type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
                if (area is null)
                {
                    setup.Problems.Add($"{where}: AreaName does not return a string literal");
                    continue;
                }

                if (register is not { Body: { } body, ParameterList.Parameters: [var parameter] })
                {
                    setup.Problems.Add($"{where}: RegisterArea is not a method with a block body and one parameter");
                    continue;
                }

                if (ns is null)
                {
                    setup.Problems.Add($"{where}: the class is in no namespace, so its controllers cannot be told apart");
                    continue;
                }

                if (type.Members.Any(m => m != register && !IsAreaNameProperty(m)))
                {
                    setup.Problems.Add($"{where}: the class has members besides AreaName and RegisterArea");
                    continue;
                }

                foreach (var statement in body.Statements)
                {
                    if (AreaRoute(statement, parameter.Identifier.ValueText, area) is { } route)
                    {
                        setup.Routes.Add(route);
                    }
                    else if (IsAreaWebApiRoute(statement, parameter.Identifier.ValueText) && WebApiRoutesOnControllers())
                    {
                        // Web API ignored areas: the route is on the controllers now, whatever their folder (ADR 0114).
                    }
                    else
                    {
                        var what = statement.ToString().Contains("MapHttpRoute", StringComparison.Ordinal)
                            ? " (a Web API route: put it on the controllers as attribute routes, see the webapi2-to-controllers recipe)"
                            : "";
                        setup.Problems.Add($"{where}: line {Line(statement)} `{statement.ToString().Split('\n')[0].Trim()}`{what}");
                    }
                }

                if (source.Root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>().Count() == 1)
                {
                    setup.Deleted.Add(source.Path);
                }
                else
                {
                    setup.Kept.Add((source.Path, type.Identifier.ValueText));
                }

                AreaControllers(setup, ns, area, claimed);
            }

            return setup;
        }

        /// <summary>
        /// The controllers MVC 5 found for an area: its registration's namespace or one below it (the route's
        /// <c>namespaces</c> was <c>Namespace.*</c>, without fallback). ASP.NET Core finds them by <c>[Area]</c>.
        /// </summary>
        private void AreaControllers(AreaSetup setup, string ns, string area, HashSet<ClassDeclarationSyntax> claimed)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in sources)
            {
                foreach (var controller in source.Root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    var controllerNs = controller.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault()?.Name.ToString();
                    // A Web API controller (a ControllerBase now) was never in an area: Web API ignored them (ADR 0114).
                    if (!controller.Identifier.ValueText.EndsWith("Controller", StringComparison.Ordinal)
                        || controller.Modifiers.Any(SyntaxKind.AbstractKeyword)
                        || controller.BaseList?.Types.FirstOrDefault()?.Type is { } controllerBase && SimpleName(controllerBase) == "ControllerBase"
                        || controllerNs is null
                        || !(controllerNs == ns || controllerNs.StartsWith(ns + ".", StringComparison.Ordinal))
                        || !claimed.Add(controller))
                    {
                        continue;
                    }

                    var attributes = controller.AttributeLists.SelectMany(l => l.Attributes).Select(a => SimpleName(a.Name)).ToList();
                    if (attributes.Any(a => a is "RouteArea" or "RouteAreaAttribute"))
                    {
                        setup.Problems.Add($"{source.Path}: {controller.Identifier.ValueText} has [RouteArea]; attribute-routed areas are not translated");
                        continue;
                    }

                    // A partial class gets the attribute once.
                    if (attributes.Any(a => a is "Area" or "AreaAttribute") || !seen.Add($"{controllerNs}.{controller.Identifier.ValueText}"))
                    {
                        continue;
                    }

                    if (!setup.Controllers.TryGetValue(source.Path, out var inserts))
                    {
                        setup.Controllers[source.Path] = inserts = [];
                    }

                    inserts.Add((controller.SpanStart, area));
                }
            }
        }

        /// <summary>Writes <c>[Area("X")]</c> on each area controller and deletes the registration files.</summary>
        private void ApplyAreas(AreaSetup setup)
        {
            foreach (var path in setup.Deleted)
            {
                _files[path] = null;
            }

            foreach (var (path, type) in setup.Kept)
            {
                _notes.Add($"{path}: {type}'s routes are now in Program.cs; the file holds more, so it is kept. Delete the class by hand.");
            }

            foreach (var (path, inserts) in setup.Controllers)
            {
                if (_files.ContainsKey(path))
                {
                    _notes.Add($"{path}: add [Area] to its controllers by hand; the codemod already changed the file.");
                    continue;
                }

                var content = sources.First(s => s.Path == path).Content;
                var newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                foreach (var (position, area) in inserts.OrderByDescending(i => i.Position))
                {
                    var lineStart = content.LastIndexOf('\n', Math.Max(position - 1, 0)) + 1;
                    var indent = content[lineStart..position];
                    if (!string.IsNullOrWhiteSpace(indent))
                    {
                        indent = "";
                    }

                    content = content.Insert(position, $"[Area({Quote(area)})]{newline}{indent}");
                }

                _files[path] = content;
            }
        }

        /// <summary><c>context.MapRoute(...)</c> in <c>RegisterArea</c> as <c>app.MapAreaControllerRoute</c>, or null.</summary>
        private static string? AreaRoute(StatementSyntax statement, string parameter, string area) =>
            statement is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapRoute", Expression: IdentifierNameSyntax target },
                } call,
            } && target.Identifier.ValueText == parameter
                ? MapRoute(call, uniqueControllers: false, area)
                : null;

        /// <summary><c>context.Routes.MapHttpRoute(...)</c>.</summary>
        private static bool IsAreaWebApiRoute(StatementSyntax statement, string parameter) =>
            statement is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name.Identifier.ValueText: "MapHttpRoute",
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Routes", Expression: IdentifierNameSyntax target },
                    },
                },
            } && target.Identifier.ValueText == parameter;

        private static bool IsAreaNameProperty(MemberDeclarationSyntax member) =>
            member is PropertyDeclarationSyntax { Identifier.ValueText: "AreaName" };

        /// <summary>The literal <c>AreaName</c> returns: <c>=> "X"</c>, <c>get => "X";</c> or <c>get { return "X"; }</c>.</summary>
        private static string? AreaName(ClassDeclarationSyntax type)
        {
            var property = type.Members.OfType<PropertyDeclarationSyntax>().FirstOrDefault(IsAreaNameProperty);
            ExpressionSyntax? value = property switch
            {
                { ExpressionBody.Expression: var e } => e,
                { AccessorList.Accessors: [{ Keyword.ValueText: "get" } getter] } => getter switch
                {
                    { ExpressionBody.Expression: var e } => e,
                    { Body.Statements: [ReturnStatementSyntax { Expression: var e }] } => e,
                    _ => null,
                },
                _ => null,
            };
            return value is null ? null : Literal(value);
        }
    }
}
