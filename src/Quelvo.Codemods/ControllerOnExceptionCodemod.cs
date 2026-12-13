using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Quelvo.Codemods;

/// <summary>
/// Keeps an MVC 5 controller's <c>OnException</c> override working on ASP.NET Core (ADR 0233). ASP.NET Core never calls
/// a controller's own exception handler, but it does call the controller's <c>OnActionExecuted</c>, with the exception
/// an action threw, and the controller's result filter, with the exception its result threw: MVC 5's
/// <c>OnException</c> saw both.
/// </summary>
/// <remarks>
/// <para>For the controller in a project's hierarchy whose <c>OnException(ExceptionContext)</c> overrides MVC's own
/// (its base is <c>Controller</c>):</para>
/// <list type="bullet">
/// <item><c>override</c> → <c>virtual</c> (dropped in a sealed class), so the project's subclasses keep overriding it;
/// <c>base.OnException(c);</c>, which called MVC's empty method, goes.</item>
/// <item>The class implements <c>IAsyncResultFilter</c> and gets, after <c>OnException</c>, an
/// <c>OnActionExecuted</c> override and an <c>OnResultExecutionAsync</c> that hand an unhandled exception to
/// <c>OnException</c> in a new <c>ExceptionContext</c>. When it is marked handled, its result replaces the action's, or
/// is executed in place of the failed result. A result that has already sent bytes cannot be replaced: the exception
/// then goes on, and ASP.NET Core ends the response.</item>
/// </list>
/// <para>Anywhere in the project, <c>protected override void OnActionExecuting(ActionExecutingContext)</c> and
/// <c>OnActionExecuted(ActionExecutedContext)</c> become <c>public override</c>: MVC 5 declared them protected, ASP.NET
/// Core's <c>Controller</c> public, and an override cannot change that (CS0507). The generated <c>OnActionExecuted</c>
/// then overrides a base controller's too.</para>
/// <para>Left with a note: a controller that already declares <c>OnActionExecuted(ActionExecutedContext)</c> or
/// <c>OnResultExecutionAsync</c>. Exception filter attributes (<c>HandleErrorAttribute</c> subclasses) are not
/// controllers and are not touched.</para>
/// </remarks>
public sealed class ControllerOnExceptionCodemod : IProjectCodemod
{
    private const string Interface = "IAsyncResultFilter";

    public string Name => "controller-on-exception";

    public bool CanApply(ProjectSnapshot project) =>
        project.Files.Any(f => IsSource(f.Key) && (f.Value.Contains("override void OnException(", StringComparison.Ordinal)
                                                   || f.Value.Contains("protected override void OnAction", StringComparison.Ordinal)));

    public ProjectChanges Apply(ProjectSnapshot project)
    {
        if (!CanApply(project))
        {
            return ProjectChanges.None;
        }

        var sources = project.Files.Where(f => IsSource(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => (Path: f.Key, Content: f.Value, Root: CSharpSyntaxTree.ParseText(f.Value).GetRoot()))
            .ToList();
        var classes = sources.SelectMany(s => s.Root.DescendantNodes().OfType<ClassDeclarationSyntax>()).ToList();
        var byName = classes.GroupBy(c => c.Identifier.ValueText, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        ClassDeclarationSyntax? ProjectBase(ClassDeclarationSyntax type) =>
            type.BaseList?.Types.FirstOrDefault()?.Type is { } baseType && byName.TryGetValue(SimpleName(baseType), out var found) && found != type ? found : null;

        // The class whose OnException overrides MVC's own: its base is Controller, through project classes that do not declare one.
        bool OverridesMvcs(ClassDeclarationSyntax type)
        {
            var seen = new HashSet<ClassDeclarationSyntax>();
            for (var at = type; seen.Add(at);)
            {
                if (ProjectBase(at) is not { } next)
                {
                    return at.BaseList?.Types.FirstOrDefault()?.Type is { } baseType && SimpleName(baseType) == "Controller";
                }

                // Overriding or, once this codemod ran, virtual: the subclass's override is the project's own.
                if (next.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText == "OnException" && m.ParameterList.Parameters is [{ Type: { } t }] && SimpleName(t) == "ExceptionContext"))
                {
                    return false;
                }

                at = next;
            }

            return false;
        }

        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        var notes = new List<string>();
        foreach (var (path, content, root) in sources)
        {
            var newline = ConstructorInjection.NewlineOf(content);
            var edits = new List<(TextSpan Span, string Text)>();

            // MVC 5's controller hooks were protected; ASP.NET Core's Controller declares them public (CS0507 otherwise).
            foreach (var hook in root.DescendantNodes().OfType<MethodDeclarationSyntax>().Where(IsProtectedActionHook))
            {
                edits.Add((hook.Modifiers.First(m => m.IsKind(SyntaxKind.ProtectedKeyword)).Span, "public"));
            }

            foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
            {
                if (type.Members.OfType<MethodDeclarationSyntax>().FirstOrDefault(IsOnException) is not { } method || !OverridesMvcs(type))
                {
                    continue;
                }

                if (type.Members.OfType<MethodDeclarationSyntax>().Any(m => m.Identifier.ValueText is "OnActionExecuted" or "OnResultExecutionAsync")
                    || type.BaseList!.Types.Any(t => SimpleName(t.Type) == Interface))
                {
                    notes.Add($"{path}: line {Line(method)}: {type.Identifier.ValueText}.OnException is left: ASP.NET Core does not call a controller's "
                              + "own exception handler, and the class already declares OnActionExecuted or a result filter to call it from (ADR 0233).");
                    continue;
                }

                var overrideKeyword = method.Modifiers.First(m => m.IsKind(SyntaxKind.OverrideKeyword));
                edits.Add(type.Modifiers.Any(SyntaxKind.SealedKeyword)
                    ? (TextSpan.FromBounds(overrideKeyword.SpanStart, overrideKeyword.TrailingTrivia.Span.End), "")
                    : (overrideKeyword.Span, "virtual"));
                foreach (var call in method.DescendantNodes().OfType<ExpressionStatementSyntax>().Where(IsBaseCall))
                {
                    edits.Add((WholeLine(content, call), ""));
                }

                var indent = ConstructorInjection.Indent(content, method);
                edits.Add((new TextSpan(method.Span.End, 0), Members(indent, newline)));
                edits.Add((new TextSpan(type.BaseList.Types.Last().Span.End, 0), $", {Interface}"));
                notes.Add($"{path}: line {Line(method)}: {type.Identifier.ValueText}.OnException now runs from OnActionExecuted and the controller's "
                          + "result filter, for errors its actions and their results throw, as in MVC 5 (ADR 0233). A result that has already sent "
                          + "bytes cannot be replaced by the handler's.");
            }

            if (edits.Count == 0)
            {
                continue;
            }

            if (edits.Any(e => e.Text.Contains(Interface, StringComparison.Ordinal))
                && ConstructorInjection.AddUsings(root, content, newline, "System.Threading.Tasks", "Microsoft.AspNetCore.Mvc.Filters") is { } usings)
            {
                edits.Add(usings);
            }

            files[path] = ConstructorInjection.ApplyEdits(content, edits);
        }

        return files.Count == 0 && notes.Count == 0 ? ProjectChanges.None : new ProjectChanges(files, notes);
    }

    private static string Members(string indent, string newline)
    {
        string[] lines =
        [
            "",
            "",
            "/// <summary>Was part of MVC 5's OnException: an exception an action threw (ADR 0233).</summary>",
            "public override void OnActionExecuted(ActionExecutedContext context)",
            "{",
            "    base.OnActionExecuted(context);",
            "    if (context.Exception is { } exception && !context.ExceptionHandled)",
            "    {",
            "        var handling = new ExceptionContext(context, context.Filters) { Exception = exception };",
            "        OnException(handling);",
            "        if (handling.ExceptionHandled)",
            "        {",
            "            context.ExceptionHandled = true;",
            "            context.Result = handling.Result;",
            "        }",
            "    }",
            "}",
            "",
            "/// <summary>Was part of MVC 5's OnException: an exception a result threw, before it sent anything (ADR 0233).</summary>",
            "public async Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)",
            "{",
            "    var executed = await next();",
            "    if (executed.Exception is { } exception && !executed.ExceptionHandled)",
            "    {",
            "        var handling = new ExceptionContext(context, context.Filters) { Exception = exception };",
            "        OnException(handling);",
            "        if (handling.ExceptionHandled && !context.HttpContext.Response.HasStarted)",
            "        {",
            "            executed.ExceptionHandled = true;",
            "            if (handling.Result is { } result)",
            "            {",
            "                await result.ExecuteResultAsync(context);",
            "            }",
            "        }",
            "    }",
            "}",
        ];
        return string.Concat(lines.Select((l, i) => i == 0 ? "" : newline + (l.Length == 0 ? "" : indent + l)));
    }

    /// <summary><c>protected override void OnActionExecuting(ActionExecutingContext)</c>, or <c>OnActionExecuted</c>'s.</summary>
    private static bool IsProtectedActionHook(MethodDeclarationSyntax method) =>
        method is
        {
            Identifier.ValueText: "OnActionExecuting" or "OnActionExecuted",
            ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword },
            ParameterList.Parameters: [{ Type: { } type }],
            Modifiers: [{ RawKind: (int)SyntaxKind.ProtectedKeyword }, { RawKind: (int)SyntaxKind.OverrideKeyword }],
        }
        && SimpleName(type) == method.Identifier.ValueText.Replace("OnAction", "Action", StringComparison.Ordinal) + "Context";

    private static bool IsOnException(MethodDeclarationSyntax method) =>
        method is
        {
            Identifier.ValueText: "OnException",
            ReturnType: PredefinedTypeSyntax { Keyword.RawKind: (int)SyntaxKind.VoidKeyword },
            ParameterList.Parameters: [{ Type: { } type }],
        }
        && method.Modifiers.Any(SyntaxKind.OverrideKeyword)
        && SimpleName(type) == "ExceptionContext";

    private static bool IsBaseCall(ExpressionStatementSyntax statement) =>
        statement.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.ValueText: "OnException" } }
        && statement.Parent is BlockSyntax;

    /// <summary>The statement's line, from its indentation through its line ending.</summary>
    private static TextSpan WholeLine(string content, SyntaxNode node)
    {
        var start = content.LastIndexOf('\n', Math.Max(node.SpanStart - 1, 0)) + 1;
        var end = content.IndexOf('\n', node.Span.End);
        return TextSpan.FromBounds(start, end < 0 ? content.Length : end + 1);
    }

    private static int Line(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static bool IsSource(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);

    private static string SimpleName(TypeSyntax type) => type switch
    {
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => type.ToString(),
    };
}
