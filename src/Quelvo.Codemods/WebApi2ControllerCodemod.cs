using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Turns Web API 2 controllers (<c>: ApiController</c>) into ASP.NET Core controllers (<c>: ControllerBase</c>), keeping
/// each action on the URL and verb Web API gave it (recipe <c>webapi2-to-controllers</c>, ADR 0075).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The base type becomes <c>ControllerBase</c>; <c>using System.Web.Http;</c> becomes
/// <c>using Microsoft.AspNetCore.Mvc;</c>; <c>IHttpActionResult</c> becomes <c>IActionResult</c>; <c>[FromUri]</c>
/// becomes <c>[FromQuery]</c>.</item>
/// <item>Every action gets a verb: its Web API verb attribute, else the verb its name starts with, else
/// <c>[HttpPost]</c>, Web API's default.</item>
/// <item>Routes come from the project's one <c>MapHttpRoute</c> template, when it is <c>prefix/{controller}/{id}</c>:
/// the class gets <c>[Route("prefix/[controller]")]</c>, and an action with an <c>id</c> parameter gets <c>"{id}"</c>
/// (<c>"{id?}"</c> when the parameter is optional) on its verb. In a class that also has attribute-routed actions the
/// whole template goes on each conventional action, so the two do not combine. <c>[RoutePrefix]</c> becomes
/// <c>[Route]</c>.</item>
/// <item>A parameter with no source attribute whose type is a class, record or struct declared in the project gets
/// <c>[FromBody]</c>: Web API read complex types from the body, ASP.NET Core without <c>[ApiController]</c> does not.</item>
/// <item><c>InternalServerError()</c> → <c>StatusCode(500)</c>; <c>StatusCode(HttpStatusCode.X)</c> →
/// <c>StatusCode((int)HttpStatusCode.X)</c>; <c>ResponseMessage(new HttpResponseMessage(HttpStatusCode.X))</c> →
/// <c>NotFound()</c>, <c>Ok()</c>, <c>BadRequest()</c>, <c>NoContent()</c>, <c>Unauthorized()</c> or
/// <c>StatusCode((int)HttpStatusCode.X)</c>.</item>
/// </list>
/// Left with a note, because a guess would compile and then answer differently: no usable route template (none, several,
/// or one with other segments), an action under <c>[RoutePrefix]</c> with no <c>[Route]</c> (Web API reached it only by
/// the conventional route), an action that returns <c>HttpResponseMessage</c> (ASP.NET Core would write the message
/// object as JSON), any other <c>ResponseMessage(...)</c>, a parameter whose type the project does not declare and that
/// is not a simple type, an action with more than one body parameter, and a controller that derives from another
/// project class, and conventional actions that end up on the same verb and route (Web API told them apart by query
/// parameters; ASP.NET Core throws <c>AmbiguousMatchException</c>). A Web API exception filter of the simple shape
/// <see cref="ExceptionFilter"/> reads becomes MVC's (ADR 0115). <c>WebApiConfig</c> is left for the <c>Global.asax</c> work. Syntax only; classes inside inactive
/// <c>#if</c> blocks are not seen.
/// </remarks>
public sealed partial class WebApi2ControllerCodemod : IProjectCodemod
{
    private const string AspNetCoreMvc = "Microsoft.AspNetCore.Mvc";

    private static readonly string[] Verbs = ["Get", "Post", "Put", "Delete", "Patch", "Head", "Options"];

    private static readonly Dictionary<string, string> StatusHelpers = new(StringComparer.Ordinal)
    {
        ["NotFound"] = "NotFound()",
        ["OK"] = "Ok()",
        ["BadRequest"] = "BadRequest()",
        ["NoContent"] = "NoContent()",
        ["Unauthorized"] = "Unauthorized()",
    };

    /// <summary>Types Web API bound from the URL, not the body.</summary>
    private static readonly HashSet<string> SimpleTypes = new(StringComparer.Ordinal)
    {
        "string", "String", "bool", "Boolean", "byte", "Byte", "sbyte", "SByte", "char", "Char", "short", "Int16",
        "ushort", "UInt16", "int", "Int32", "uint", "UInt32", "long", "Int64", "ulong", "UInt64", "float", "Single",
        "double", "Double", "decimal", "Decimal", "Guid", "DateTime", "DateTimeOffset", "TimeSpan", "Uri",
        "CancellationToken",
    };

    private static readonly HashSet<string> SourceAttributes = new(StringComparer.Ordinal)
    {
        "FromBody", "FromUri", "FromQuery", "FromRoute", "FromForm", "FromHeader", "FromServices", "ModelBinder",
    };

    [GeneratedRegex(@"\{[^}?]*(\??)\}")]
    private static partial Regex RouteParameter();

    public string Name => "webapi2-controllers";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key)
                               && (f.Value.Contains("ApiController", StringComparison.Ordinal) || f.Value.Contains(WebApiFilters, StringComparison.Ordinal)));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();

        // A project may have its own class named ApiController (an MVC base class): then only the qualified name counts.
        var ownApiController = sources.Any(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
            .Any(c => c.Identifier.ValueText == "ApiController"));
        var controllers = sources
            .SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                .Where(c => IsApiController(c, s.Root, ownApiController)).Select(c => (s.Path, Class: c)))
            .ToList();
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content, root) in sources)
        {
            if (ExceptionFilter(path, content, root, notes) is { } filter && filter != content)
            {
                files[path] = filter;
            }
        }

        if (controllers.Count == 0)
        {
            return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
        }

        var types = DeclaredTypes(sources.Select(s => s.Root));
        var (templates, templateProblem) = WebApiRoutes.Read(sources.Select(s => s.Root));
        var controllerNames = controllers.Select(c => c.Class.Identifier.ValueText).ToHashSet(StringComparer.Ordinal);

        foreach (var (path, content, root) in sources)
        {
            var classes = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Where(c => IsApiController(c, root, ownApiController)).ToList();

            // A class built on one of these controllers is not rewritten; say so, since its actions lose their routes.
            foreach (var derived in root.DescendantNodes().OfType<ClassDeclarationSyntax>()
                         .Where(c => BaseTypeName(c) is { } b && controllerNames.Contains(b)))
            {
                notes.Add($"{path}: line {Line(derived)}: {derived.Identifier.ValueText} derives from {BaseTypeName(derived)}, which is now a "
                          + "ControllerBase; give its actions verbs and routes by hand (see the webapi2-to-controllers recipe).");
            }

            if (classes.Count == 0)
            {
                continue;
            }

            var rewriter = new FileRewriter(path, content, templates, templateProblem, types, notes);
            rewriter.Usings(root);
            foreach (var type in classes)
            {
                rewriter.Controller(type);
            }

            var result = rewriter.Result();
            if (result != content)
            {
                files[path] = result;
            }
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    /// <summary>Names of the classes, records, structs and enums the project declares: what decides body or URL binding.</summary>
    private static (HashSet<string> Complex, HashSet<string> Enums) DeclaredTypes(IEnumerable<SyntaxNode> roots)
    {
        var complex = new HashSet<string>(StringComparer.Ordinal);
        var enums = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in roots.SelectMany(r => r.DescendantNodes()))
        {
            switch (node)
            {
                case EnumDeclarationSyntax e:
                    enums.Add(e.Identifier.ValueText);
                    break;
                case ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax:
                    complex.Add(((TypeDeclarationSyntax)node).Identifier.ValueText);
                    break;
            }
        }

        return (complex, enums);
    }

    /// <summary>
    /// Derives from Web API's <c>ApiController</c>: written <c>System.Web.Http.ApiController</c>, or <c>ApiController</c> in a
    /// file with <c>using System.Web.Http;</c> in a project that declares no <c>ApiController</c> of its own.
    /// </summary>
    private static bool IsApiController(ClassDeclarationSyntax type, SyntaxNode root, bool ownApiController)
    {
        if (type.BaseList?.Types.FirstOrDefault()?.Type is not { } baseType || SimpleName(baseType) != "ApiController")
        {
            return false;
        }

        if (baseType is QualifiedNameSyntax qualified)
        {
            return qualified.Left.ToString().Replace("global::", "", StringComparison.Ordinal) == "System.Web.Http";
        }

        return !ownApiController && root.DescendantNodes().OfType<UsingDirectiveSyntax>()
            .Any(u => u.Alias is null && u.Name?.ToString() == "System.Web.Http");
    }

    private static string? BaseTypeName(ClassDeclarationSyntax type) =>
        type.BaseList?.Types.FirstOrDefault() is { } first ? SimpleName(first.Type) : null;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static string SimpleName(SyntaxNode node) => node switch
    {
        QualifiedNameSyntax qualified => SimpleName(qualified.Right),
        AliasQualifiedNameSyntax alias => SimpleName(alias.Name),
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
        _ => node.ToString(),
    };

    private static string AttributeName(AttributeSyntax attribute)
    {
        var name = SimpleName(attribute.Name);
        return name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    private static IEnumerable<AttributeSyntax> Attributes(SyntaxList<AttributeListSyntax> lists) => lists.SelectMany(l => l.Attributes);

    private static bool Has(SyntaxList<AttributeListSyntax> lists, string name) => Attributes(lists).Any(a => AttributeName(a) == name);

    /// <summary>Collects the edits for one file, then applies them from the end so earlier spans stay valid.</summary>
    private sealed class FileRewriter(
        string path,
        string content,
        IReadOnlyList<WebApiRoutes.Template>? templates,
        string? templateProblem,
        (HashSet<string> Complex, HashSet<string> Enums) types,
        List<string> notes)
    {
        private readonly List<(TextSpan Span, string Text)> _edits = [];
        private readonly string _newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        public void Usings(SyntaxNode root)
        {
            var usings = root.DescendantNodes().OfType<UsingDirectiveSyntax>()
                .Where(u => u.Alias is null && u.StaticKeyword.IsKind(SyntaxKind.None))
                .ToList();
            var haveMvc = usings.Any(u => u.Name?.ToString() == AspNetCoreMvc);
            foreach (var directive in usings.Where(u => u.Name?.ToString() == "System.Web.Http"))
            {
                _edits.Add(haveMvc ? (WholeLine(directive), "") : (directive.Name!.Span, AspNetCoreMvc));
                haveMvc = true;
            }
        }

        public void Controller(ClassDeclarationSyntax type)
        {
            _edits.Add((type.BaseList!.Types[0].Type.Span, "ControllerBase"));

            foreach (var name in type.DescendantNodes().OfType<IdentifierNameSyntax>().Where(i => i.Identifier.ValueText == "IHttpActionResult"))
            {
                _edits.Add((name.Span, "IActionResult"));
            }

            foreach (var attribute in type.DescendantNodes().OfType<AttributeSyntax>())
            {
                if (AttributeName(attribute) == "FromUri")
                {
                    _edits.Add((attribute.Name.Span, "FromQuery"));
                }
            }

            var actions = type.Members.OfType<MethodDeclarationSyntax>().Where(IsAction).ToList();
            var routePrefix = Attributes(type.AttributeLists).FirstOrDefault(a => AttributeName(a) == "RoutePrefix");
            var hasClassRoute = Has(type.AttributeLists, "Route");
            var anyActionRoute = actions.Any(a => Has(a.AttributeLists, "Route"));

            // Where conventional actions get their URL: the class, each action, or nowhere (with a note).
            var mode = routePrefix is not null || hasClassRoute ? RouteMode.Prefixed
                : templates is null ? RouteMode.Unknown
                : templates is [{ Action: false }] && !anyActionRoute ? RouteMode.Class
                : RouteMode.PerAction;

            if (routePrefix is not null)
            {
                _edits.Add((routePrefix.Name.Span, "Route"));
            }

            var conventional = actions.Where(a => !Has(a.AttributeLists, "Route")).ToList();
            if (mode == RouteMode.Class)
            {
                _edits.Add(InsertAbove(type, [$"[Route(\"{Join(templates![0].Prefix, "[controller]")}\")]"]));
            }
            else if (mode == RouteMode.Unknown && conventional.Count > 0)
            {
                notes.Add($"{path}: line {Line(type)}: {type.Identifier.ValueText} gets no routes: {templateProblem}. "
                          + "Give the class a [Route] by hand.");
            }

            var unreachable = mode == RouteMode.PerAction ? Unreachable(type, conventional) : [];
            var routed = actions
                .SelectMany(action => Action(type, action, mode, Has(action.AttributeLists, "Route"), unreachable).Select(key => (action, key)))
                .ToList();

            // Web API told these apart by the query parameters a request sent; ASP.NET Core routing ignores the query.
            foreach (var clash in routed.GroupBy(r => r.key).Where(g => g.Select(r => r.action).Distinct().Count() > 1))
            {
                var names = clash.Select(r => r.action.Identifier.ValueText).Distinct().ToList();
                notes.Add($"{path}: line {Line(clash.First().action)}: {type.Identifier.ValueText} actions {string.Join(", ", names)} all answer "
                          + $"{clash.Key.Verb.ToUpperInvariant()} at the same route. Web API chose between them by the query parameters a request "
                          + "sent; ASP.NET Core routing ignores the query and throws AmbiguousMatchException. Give each its own route by hand: "
                          + "that changes its URL.");
            }

            foreach (var invocation in type.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                Result(invocation);
            }
        }

        /// <summary>
        /// The (action, template) pairs Web API could never select: on a template without <c>{action}</c>, two or more
        /// actions that answer a verb and take the same parameters from the URL made every such request Web API's
        /// "multiple actions" error (ADR 0114). They get no route from that template, with a note.
        /// </summary>
        private HashSet<(MethodDeclarationSyntax, WebApiRoutes.Template)> Unreachable(ClassDeclarationSyntax type, List<MethodDeclarationSyntax> conventional)
        {
            var result = new HashSet<(MethodDeclarationSyntax, WebApiRoutes.Template)>();
            foreach (var template in templates!.Where(t => !t.Action))
            {
                var keys = conventional.ToDictionary(a => a, a => VerbsOf(a).Select(v => (Verb: v, Parameters: UrlParameters(a))).ToList());
                var tied = conventional
                    .Where(a => keys[a].All(k => conventional.Any(b => b != a && keys[b].Contains(k))))
                    .ToList();
                if (tied.Count == 0)
                {
                    continue;
                }

                foreach (var action in tied)
                {
                    result.Add((action, template));
                }

                notes.Add($"{path}: line {Line(type)}: {type.Identifier.ValueText} actions {string.Join(", ", tied.Select(a => a.Identifier.ValueText))} "
                          + $"answered \"{template}\" only with Web API's \"multiple actions\" error, since each shares its verb and URL parameters "
                          + "with another: they get no route from that template.");
            }

            return result;
        }

        /// <summary>The verbs an action answers: its verb attributes, else the verb its name starts with, else POST.</summary>
        private static List<string> VerbsOf(MethodDeclarationSyntax action)
        {
            var verbs = new List<string>();
            foreach (var attribute in Attributes(action.AttributeLists))
            {
                var name = AttributeName(attribute);
                if (name == "AcceptVerbs")
                {
                    verbs.AddRange(attribute.ArgumentList?.Arguments.Select(a => a.Expression).OfType<LiteralExpressionSyntax>()
                        .Select(l => l.Token.ValueText.ToLowerInvariant()) ?? []);
                }
                else if (name.StartsWith("Http", StringComparison.Ordinal) && Verbs.Contains(name[4..]))
                {
                    verbs.Add(name[4..].ToLowerInvariant());
                }
            }

            return verbs.Count > 0 ? verbs
                : [(Verbs.FirstOrDefault(v => action.Identifier.ValueText.StartsWith(v, StringComparison.OrdinalIgnoreCase)) ?? "Post").ToLowerInvariant()];
        }

        /// <summary>The names of the parameters Web API read from the URL (route or query), sorted, for telling actions apart.</summary>
        private string UrlParameters(MethodDeclarationSyntax action) => string.Join(",", action.ParameterList.Parameters
            .Where(p => !Has(p.AttributeLists, "FromBody")
                        && (Attributes(p.AttributeLists).Any(a => SourceAttributes.Contains(AttributeName(a)))
                            || p.Type is null
                            || !types.Complex.Contains(p.Type is NullableTypeSyntax n ? SimpleName(n.ElementType) : SimpleName(p.Type))))
            .Select(p => p.Identifier.ValueText.ToLowerInvariant())
            .Order(StringComparer.Ordinal));

        /// <summary>Rewrites one action. Returns the (verb, route) pairs it answers by convention, to find actions that clash.</summary>
        private List<(string Verb, string Route)> Action(
            ClassDeclarationSyntax type, MethodDeclarationSyntax action, RouteMode mode, bool attributeRouted,
            HashSet<(MethodDeclarationSyntax, WebApiRoutes.Template)> unreachable)
        {
            var name = $"{type.Identifier.ValueText}.{action.Identifier.ValueText}";
            if (ReturnsResponseMessage(action.ReturnType))
            {
                notes.Add($"{path}: line {Line(action)}: {name} returns HttpResponseMessage, which ASP.NET Core writes as a JSON object, "
                          + "not as the response. Return an IActionResult (status, headers, content type and body) by hand.");
            }

            if (mode == RouteMode.Prefixed && !attributeRouted)
            {
                notes.Add($"{path}: line {Line(action)}: {name} has no [Route] under the class route, so Web API reached it only by the "
                          + "convention route; on ASP.NET Core it answers at the class route. Give it the URL it had by hand.");
            }

            var idParameter = action.ParameterList.Parameters.FirstOrDefault(p =>
                string.Equals(p.Identifier.ValueText, "id", StringComparison.OrdinalIgnoreCase) && !Has(p.AttributeLists, "FromBody"));
            var segment = idParameter is null ? null
                : "{" + idParameter.Identifier.ValueText + (idParameter.Default is not null || idParameter.Type is NullableTypeSyntax ? "?" : "") + "}";
            List<string> routes = attributeRouted ? [] : mode switch
            {
                RouteMode.Class => templates![0].Id && segment is not null ? [segment] : [],
                RouteMode.PerAction => [.. templates!.Where(t => !unreachable.Contains((action, t)))
                    .Select(t => Join(Join(Join(t.Prefix, "[controller]"), t.Action ? "[action]" : null), t.Id ? segment : null))],
                _ => [],
            };

            var verbAttributes = Attributes(action.AttributeLists)
                .Where(a => AttributeName(a) is var n && (n == "AcceptVerbs" || (n.StartsWith("Http", StringComparison.Ordinal) && Verbs.Contains(n[4..]))))
                .ToList();
            var verbs = new List<string>();
            if (verbAttributes.Count == 0)
            {
                var verb = Verbs.FirstOrDefault(v => action.Identifier.ValueText.StartsWith(v, StringComparison.OrdinalIgnoreCase)) ?? "Post";
                verbs.Add(verb);
                _edits.Add(InsertAbove(action, routes.Count == 0 ? [$"[Http{verb}]"] : [.. routes.Select(t => $"[Http{verb}(\"{t}\")]")]));
            }
            else if (routes.Count > 1)
            {
                // One attribute per template, on its own line when the attribute had its list to itself.
                foreach (var attribute in verbAttributes)
                {
                    var copies = routes.Select(t => WithTemplate(attribute, t)).ToList();
                    if (copies.Any(c => c is null))
                    {
                        continue;
                    }

                    if (attribute.Parent is AttributeListSyntax { Attributes.Count: 1 } list)
                    {
                        var lineStart = content.LastIndexOf('\n', Math.Max(list.SpanStart - 1, 0)) + 1;
                        var indent = content[lineStart..list.SpanStart];
                        _edits.Add((list.Span, string.Join(_newline + (string.IsNullOrWhiteSpace(indent) ? indent : ""), copies.Select(c => $"[{c}]"))));
                    }
                    else
                    {
                        _edits.Add((attribute.Span, string.Join(", ", copies)));
                    }
                }
            }
            else if (routes is [var template])
            {
                foreach (var attribute in verbAttributes)
                {
                    if (AttributeName(attribute) == "AcceptVerbs")
                    {
                        if (attribute.ArgumentList is { } list && !list.Arguments.Any(a => a.NameEquals is not null))
                        {
                            _edits.Add((new TextSpan(list.CloseParenToken.SpanStart, 0), $", Route = \"{template}\""));
                        }
                    }
                    else if (attribute.ArgumentList is null || attribute.ArgumentList.Arguments.Count == 0)
                    {
                        _edits.Add((TextSpan.FromBounds(attribute.Name.Span.End, attribute.Span.End), $"(\"{template}\")"));
                    }
                }
            }

            Parameters(action, name);

            if (attributeRouted || mode is not (RouteMode.Class or RouteMode.PerAction))
            {
                return [];
            }

            foreach (var attribute in verbAttributes)
            {
                verbs.AddRange(AttributeName(attribute) == "AcceptVerbs"
                    ? attribute.ArgumentList?.Arguments.Select(a => a.Expression).OfType<LiteralExpressionSyntax>().Select(l => l.Token.ValueText) ?? []
                    : [AttributeName(attribute)[4..]]);
            }

            return [.. verbs.Select(v => v.ToLowerInvariant()).Distinct()
                .SelectMany(v => (routes.Count == 0 ? [""] : routes)
                    .Select(t => (v, RouteParameter().Replace(t.Replace("[action]", ActionName(action), StringComparison.Ordinal).ToLowerInvariant(), "{$1}"))))];
        }

        /// <summary>Adds <c>[FromBody]</c> where Web API read the body and ASP.NET Core would not, or notes what it cannot tell.</summary>
        private void Parameters(MethodDeclarationSyntax action, string name)
        {
            var unbound = action.ParameterList.Parameters
                .Where(p => p.Type is not null && !Attributes(p.AttributeLists).Any(a => SourceAttributes.Contains(AttributeName(a))))
                .ToList();
            var body = new List<ParameterSyntax>();
            foreach (var parameter in unbound)
            {
                var type = parameter.Type is NullableTypeSyntax nullable ? nullable.ElementType : parameter.Type!;
                var typeName = type is PredefinedTypeSyntax predefined ? predefined.Keyword.ValueText : SimpleName(type);
                if (type is ArrayTypeSyntax or GenericNameSyntax || (type is QualifiedNameSyntax { Right: GenericNameSyntax }))
                {
                    notes.Add($"{path}: line {Line(parameter)}: {name} parameter {parameter.Identifier.ValueText} ({parameter.Type}) was read from "
                              + "the body by Web API; ASP.NET Core reads it from the query. Add [FromBody] or [FromQuery] by hand.");
                }
                else if (SimpleTypes.Contains(typeName) || types.Enums.Contains(typeName))
                {
                }
                else if (types.Complex.Contains(typeName))
                {
                    body.Add(parameter);
                }
                else
                {
                    notes.Add($"{path}: line {Line(parameter)}: {name} parameter {parameter.Identifier.ValueText} has type {parameter.Type}, which "
                              + "the project does not declare: if Web API read it from the body, add [FromBody].");
                }
            }

            if (body.Count > 1)
            {
                notes.Add($"{path}: line {Line(action)}: {name} has {body.Count} parameters Web API would read from the body; "
                          + "only one can be. Choose the binding by hand.");
                return;
            }

            foreach (var parameter in body)
            {
                var start = parameter.Modifiers.Count > 0 ? parameter.Modifiers[0].SpanStart : parameter.Type!.SpanStart;
                _edits.Add((new TextSpan(start, 0), "[FromBody] "));
            }
        }

        private void Result(InvocationExpressionSyntax invocation)
        {
            if (invocation.Expression is not IdentifierNameSyntax { Identifier.ValueText: var method } name || !InInstanceMember(invocation))
            {
                return;
            }

            var arguments = invocation.ArgumentList.Arguments;
            switch (method)
            {
                case "InternalServerError" when arguments.Count == 0:
                    _edits.Add((invocation.Span, "StatusCode(500)"));
                    break;

                case "StatusCode" when arguments is [var code] && StatusMember(code.Expression) is not null:
                    _edits.Add((code.Expression.Span, $"(int){code.Expression}"));
                    break;

                case "ResponseMessage":
                    if (arguments is [{ Expression: ObjectCreationExpressionSyntax { ArgumentList.Arguments: [var status], Initializer: null } creation }]
                        && SimpleName(creation.Type) == "HttpResponseMessage"
                        && StatusMember(status.Expression) is { } member)
                    {
                        _edits.Add((invocation.Span, StatusHelpers.TryGetValue(member, out var helper) ? helper : $"StatusCode((int){status.Expression})"));
                    }
                    else
                    {
                        notes.Add($"{path}: line {Line(invocation)}: `{name}(...)` is left: write the status, headers and body it sent "
                                  + "as an IActionResult by hand.");
                    }

                    break;
            }
        }

        public string Result()
        {
            var builder = new StringBuilder(content);
            foreach (var (span, text) in _edits.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.Length))
            {
                builder.Remove(span.Start, span.Length).Insert(span.Start, text);
            }

            return builder.ToString();
        }

        private static string? StatusMember(ExpressionSyntax expression) =>
            expression is MemberAccessExpressionSyntax access && SimpleName(access.Expression) == "HttpStatusCode"
                ? access.Name.Identifier.ValueText
                : null;

        private static bool ReturnsResponseMessage(TypeSyntax type) => type switch
        {
            GenericNameSyntax { Identifier.ValueText: "Task", TypeArgumentList.Arguments: [var inner] } => ReturnsResponseMessage(inner),
            _ => SimpleName(type) == "HttpResponseMessage",
        };

        private static bool IsAction(MethodDeclarationSyntax method) =>
            method.Modifiers.Any(SyntaxKind.PublicKeyword)
            && !method.Modifiers.Any(SyntaxKind.StaticKeyword)
            && !method.Modifiers.Any(SyntaxKind.OverrideKeyword)
            && method.TypeParameterList is null
            && !Has(method.AttributeLists, "NonAction");

        private static bool InInstanceMember(SyntaxNode node) =>
            node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault(m => m is not ClassDeclarationSyntax) is { } member
            && !member.Modifiers.Any(SyntaxKind.StaticKeyword)
            && !node.Ancestors().Any(a => a is LocalFunctionStatementSyntax { Modifiers: var m } && m.Any(SyntaxKind.StaticKeyword));

        private static string Join(string left, string? right) =>
            string.IsNullOrEmpty(right) ? left : string.IsNullOrEmpty(left) ? right : $"{left}/{right}";

        /// <summary>The name <c>{action}</c> matched: <c>[ActionName("x")]</c>'s, else the method's.</summary>
        private static string ActionName(MethodDeclarationSyntax action) =>
            Attributes(action.AttributeLists).FirstOrDefault(a => AttributeName(a) == "ActionName")?.ArgumentList?.Arguments.FirstOrDefault()?.Expression
                is LiteralExpressionSyntax { Token.ValueText: var name }
                ? name
                : action.Identifier.ValueText;

        /// <summary>The verb attribute with a route template: <c>HttpGet("t")</c>, or <c>AcceptVerbs("GET", Route = "t")</c>.</summary>
        private static string? WithTemplate(AttributeSyntax attribute, string template)
        {
            if (AttributeName(attribute) == "AcceptVerbs")
            {
                return attribute.ArgumentList is { } list && !list.Arguments.Any(a => a.NameEquals is not null)
                    ? $"{attribute.Name}({string.Join(", ", list.Arguments)}, Route = \"{template}\")"
                    : null;
            }

            return attribute.ArgumentList is null || attribute.ArgumentList.Arguments.Count == 0 ? $"{attribute.Name}(\"{template}\")" : null;
        }

        /// <summary>New attributes, each on its own line above the member's modifiers (after its attributes and doc comment).</summary>
        private (TextSpan, string) InsertAbove(MemberDeclarationSyntax member, IReadOnlyList<string> attributes)
        {
            var first = member.Modifiers.Count > 0 ? member.Modifiers[0]
                : member is ClassDeclarationSyntax c ? c.Keyword
                : member.GetFirstToken();
            var lineStart = content.LastIndexOf('\n', Math.Max(first.SpanStart - 1, 0)) + 1;
            var before = content[lineStart..first.SpanStart];
            return string.IsNullOrWhiteSpace(before)
                ? (new TextSpan(first.SpanStart, 0), string.Concat(attributes.Select(a => a + _newline + before)))
                : (new TextSpan(first.SpanStart, 0), string.Join(" ", attributes) + " ");
        }

        /// <summary>The node's whole line, line break included, when nothing else is on it; otherwise just the node.</summary>
        private TextSpan WholeLine(SyntaxNode node)
        {
            var lineStart = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
            if (!string.IsNullOrWhiteSpace(content[lineStart..node.SpanStart]))
            {
                return node.Span;
            }

            var end = node.Span.End;
            while (end < content.Length && content[end] is ' ' or '\t' or '\r')
            {
                end++;
            }

            return end < content.Length && content[end] == '\n' ? TextSpan.FromBounds(lineStart, end + 1) : node.Span;
        }
    }

    private enum RouteMode
    {
        /// <summary>The class gets <c>[Route("prefix/[controller]")]</c>; actions get <c>{id}</c>.</summary>
        Class,

        /// <summary>The class has attribute-routed actions, so each conventional action gets the whole template.</summary>
        PerAction,

        /// <summary>The class already has a route (<c>[RoutePrefix]</c> or <c>[Route]</c>); conventional actions are noted.</summary>
        Prefixed,

        /// <summary>No usable template: verbs only, and a note.</summary>
        Unknown,
    }
}
